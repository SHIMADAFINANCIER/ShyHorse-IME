-- ExportRime prepends this module to mafu_filter.lua. Only the processor
-- environment owns the choices and queue. No client-wide pending text.
local generate = require('mafu_engine')
local lexicon = require('mafu_data')
local accepted, noop = 1, 2

-- Reuse the same game terms and protected expressions as ordinary input.
-- Keep unmatched runs together, and preserve the original byte order.
local function split_words(text)
  local n = utf8.len(text)
  if not n or n < 2 or n > 96 then return end
  local pos, parts = {}, {}
  for at, cp in utf8.codes(text) do
    if cp < 0x3400 or (cp > 0x9fff and cp < 0x20000) or cp > 0x323af then return end
    pos[#pos+1] = at
  end
  pos[n+1] = #text + 1
  local function slice(i, j) return text:sub(pos[i], pos[j]-1) end
  local i, from = 1, 1
  while i <= n do
    local match
    for k = math.min(3, n-i+1), 1, -1 do
      local value = slice(i, i+k)
      if lexicon.words[value] or lexicon.terms[value] then match = value; break end
    end
    if match then
      if i > from then parts[#parts+1] = slice(from, i) end
      parts[#parts+1] = match
      i = i + utf8.len(match)
      from = i
    else
      i = i + 1
    end
  end
  if from <= n then parts[#parts+1] = slice(from, n+1) end
  if #parts == 1 then
    if n < 3 or lexicon.words[text] or lexicon.terms[text] then return end
    parts = {slice(1, 3), slice(3, n+1)}
  end
  if #parts <= 32 then return parts end
end

local function plan(ctx)
  local raw = ctx.input
  if raw == '' or ctx.caret_pos ~= #raw or not raw:match("^[a-z']+$") or
      ctx.composition:empty() then return end
  local seg = ctx.composition:back()
  if not seg or seg.start ~= 0 then return end
  local first = seg:get_candidate_at(0)
  if not first or first._end ~= #raw then return end
  return split_words(first.text)
end

-- The property is session-local and present only while picking. This keeps
-- the native menu, keyboard selections and the game's mirrored menu identical.
local function part_menu(ctx)
  local part = ctx:get_property('mafu_part')
  if not part or part == '' then return false end
  local function offer(value, note)
    local c = Candidate('mafu_part', 0, #ctx.input, value, note)
    c.preedit = part
    yield(c)
  end
  offer(part, '  原文')
  for _, item in ipairs(generate(part)) do offer(item.text, '  ' .. item.label) end
  return true
end

local function change_part(ctx, part)
  ctx:set_property('mafu_part', part or '')
  ctx:refresh_non_confirmed_composition()
end

local function stop_flow(env, ctx)
  local flow = env.flow
  env.flow = nil
  if flow and flow.phase == 'pick' then ctx:set_property('mafu_part', '') end
  env.report()
end

local function pick(env, ctx)
  local f = env.flow
  change_part(ctx, f.parts[f.index])
  env.report('pick', f.index, #f.parts, f.parts[f.index], table.concat(f.chosen, ' ｜ '))
end

local function submit_piece(env)
  local f = env.flow
  local index, count = f.index, #f.chosen
  local value = f.chosen[index]
  local last = index == count
  f.phase = last and 'done' or 'sent'
  f.time = os.time()
  env.engine:commit_text(value)
  env.report(f.phase, index, count, value, f.chosen[index+1])
  if last then env.flow = nil end
end

local function choose(env, ctx, code)
  local f = env.flow
  if code == 0xff08 then
    if f.index == 1 then
      stop_flow(env, ctx)
      change_part(ctx, nil)
    else
      f.index = f.index - 1
      f.chosen[f.index] = nil
      pick(env, ctx)
    end
    return accepted
  end
  -- Up/Down use Rime's own highlighted row. Do not let Return prematurely
  -- commit the entire spelling, or cursor keys delete the unfinished task.
  if code == 0xff52 or code == 0xff54 then return noop end
  if code == 0xff0d or code == 0xff8d or code == 0xff09 or
      (code >= 0xff50 and code <= 0xff57) then return accepted end
  local seg = ctx.composition:back()
  local num = code == 32 and (seg.selected_index + 1) or code - 48
  if num >= 0 and num <= 9 then
    local c = num >= 1 and num <= 7 and seg and seg:get_candidate_at(num-1)
    if not c or c.type ~= 'mafu_part' then return accepted end
    f.chosen[f.index] = c.text
    if f.index < #f.parts then
      f.index = f.index + 1
      pick(env, ctx)
    else
      f.phase, f.index = 'sent', 1
      ctx:set_property('mafu_part', '')
      ctx:clear()
      submit_piece(env)
    end
    return accepted
  end
  -- A new spelling replaces the unfinished task. Never fall through to the
  -- standard editor with a stale per-part menu.
  stop_flow(env, ctx)
  ctx:clear()
  return noop
end

local function process_segments(key, env, app)
  local ctx = env.engine.context
  local f = env.flow
  local eligible = app == 'league of legends.exe' or app == 'notepad.exe'
  if f and (f.app ~= app or ctx:get_option('ascii_mode') or
      (f.phase ~= 'pick' and (ctx:is_composing() or os.difftime(os.time(), f.time) >= 60))) then
    stop_flow(env, ctx)
    if f.phase == 'pick' then ctx:clear() end
    f = nil
  end
  if not eligible or ctx:get_option('ascii_mode') then return noop end
  local code, mask = key.keycode, key.modifier
  if code >= 0xffb0 and code <= 0xffb9 then code = code - 0xffb0 + 48 end
  if f and code == 0xff1b then
    stop_flow(env, ctx)
    if f.phase == 'pick' then ctx:clear() end
    return accepted
  end
  if mask ~= 0 and mask ~= 2 and mask ~= 16 and mask ~= 18 then
    if f then
      stop_flow(env, ctx)
      if f.phase == 'pick' then ctx:clear() end
    end
    return noop
  end
  if not f then
    if code ~= 56 and code ~= 0xff09 then return noop end
    local parts = plan(ctx)
    if not parts then return noop end
    env.flow = {phase='pick', app=app, index=1, parts=parts, chosen={}, raw=ctx.input}
    pick(env, ctx)
    return accepted
  end
  if f.phase == 'pick' then return choose(env, ctx, code) end
  if code == 0xff0d or code == 0xff8d then
    if f.phase == 'sent' then
      f.phase, f.index, f.time = 'ready', f.index + 1, os.time()
      env.report('ready', f.index, #f.parts, f.chosen[f.index])
    end
    return noop  -- the application alone handles Return
  end
  if code == 32 then
    if f.phase == 'ready' then submit_piece(env) end
    return accepted  -- do not skip another piece on key repeat
  end
  stop_flow(env, ctx)
  return noop
end
