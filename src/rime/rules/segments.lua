-- ExportRime prepends this file to mafu_filter.lua. One Lua processor
-- environment per Rime session owns the draft, undo history and pending queue.
local generate = require('mafu_engine')
local lexicon = require('mafu_data')
local rejected, accepted, noop = 0, 1, 2
local function client(ctx)
  return (ctx:get_property('client_app') or ''):lower():match('[^/\\]+$')
end

local function supported(app)
  return app == 'league of legends.exe' or app == 'notepad.exe'
end

local function han_length(text)
  local count = 0
  for _, cp in utf8.codes(text) do
    if cp < 0x3400 or (cp > 0x9fff and cp < 0x20000) or cp > 0x323af then return end
    count = count + 1
  end
  if count > 0 and count <= 96 then return count end
end

-- Use Rime's own syllable cuts. A custom-phrase preedit can be unsegmented,
-- so also consider other full-length translations of the same spelling.
local function syllable_cuts(preedit, raw, count)
  if not preedit or preedit:gsub("[%s']", '') ~= raw:gsub("'", '') then return end
  local cuts, at = {}, 1
  for syllable in preedit:gmatch('[a-z]+') do
    local _, last = raw:find(syllable, at, true)
    if not last then return end
    at = last + 1
    while raw:sub(at, at) == "'" do at = at + 1 end
    cuts[#cuts+1] = at - 1
  end
  if #cuts == count and at == #raw + 1 then return cuts end
end

local function unicode_prefix(text, length)
  return text:sub(1, utf8.offset(text, length + 1) - 1)
end

-- A sentence assembled by Luna often has just one complete translation.
-- Look up one more reading of the final two syllables, using the same local
-- dictionary. This is optional on hosts without the Lua component API.
local function second_reading(env, source, raw, cuts, n)
  if not cuts or n < 3 or not Component then return end
  local suffix = raw:sub(cuts[n-2]+1)
  if #suffix < 3 then return end
  if not env.lookup then
    env.lookup = Component.Translator(env.engine, 'translator', 'script_translator')
  end
  local segment = Segment(0, #suffix)
  segment.tags = Set({'abc'})
  local translation = env.lookup:query(suffix, segment)
  if not translation then return end
  local prefix = unicode_prefix(source, n-2)
  local simplified = env.engine.context:get_option('zh_hans')
  local examined = 0
  for c in translation:iter() do
    if c._end < #suffix or examined >= 6 then break end
    examined = examined + 1
    if han_length(c.text) == 2 then
      local text = c.text
      if simplified then
        env.converter = env.converter or Opencc('t2s.json')
        text = env.converter:convert(text)
      end
      if prefix .. text ~= source then return prefix .. text end
    end
  end
end

-- Put up to two whole phrases first, then prefixes of different lengths.
-- The candidate end is a raw spelling offset, never the replacement's length.
local function mixed_menu(input, ctx, raw, env)
  local completed = ctx:get_property('mafu_confirm') or ''
  if completed ~= '' then
    local c = Candidate('mafu_confirm', 0, #raw, completed, '  Enter 整句  Tab 分段')
    c.preedit = completed
    yield(c)
    return
  end

  local history = ctx:get_property('mafu_head') or ''
  local hint = ctx:get_property('mafu_tail') or ''
  local seen, pool, full, cuts, length, source = {}, {}, {}, nil, nil, nil
  local function emit(text, finish, kind, label, display)
    if seen[text] then return false end
    seen[text] = true
    local c = Candidate(kind, 0, finish, text, label or '')
    -- Rime appends any unconsumed spelling to the highlighted prefix.
    if display then c.preedit = history .. (finish < #raw and raw:sub(1, finish) or display) end
    yield(c)
    return true
  end

  -- Bounded look-ahead; stream all remaining native candidates for paging.
  local step, stream, cursor = input:iter()
  local function next_candidate()
    cursor = step(stream, cursor)
    return cursor
  end
  for i = 1, 36 do
    local c = next_candidate()
    if not c then break end
    pool[i] = c
    if i == 1 then
      if c.start ~= 0 or c._end ~= #raw or c.type == 'reverse_lookup' or
         c.type == 'punct' then break end
      source = hint ~= '' and hint or c.text
      length = han_length(source)
      if not length or length == 1 then break end
    end
    if c.start == 0 and c._end == #raw then
      full[#full+1] = c
      cuts = cuts or syllable_cuts(c.preedit, raw, length)
    elseif cuts and c._end == cuts[1] and i >= 16 then
      break
    end
  end
  if length and (length > 1 or history ~= '' or (#raw > 1 and lexicon.words[source])) then
    local display = pool[1].preedit
    if not display or display == '' then display = raw end
    local variants = generate(source)
    emit(source, #raw, 'mafu_whole', '  整句', display)
    local second
    if lexicon.words[source] and variants[1] then second = variants[1].text end
    if not second then
      for _, c in ipairs(full) do
        if c.text ~= source and han_length(c.text) == length then second = c.text; break end
      end
    end
    if not second and length > 2 then
      local ok, answer = pcall(second_reading, env, source, raw, cuts, length)
      if ok then second = answer end
    end
    if not second and variants[1] and han_length(variants[1].text) then second = variants[1].text end
    if second then emit(second, #raw, 'mafu_whole', '  整句', display) end

    -- Fall back to exact native prefix boundaries where a syllable spelling
    -- differs from the raw keys (abbreviations, spelling corrections, etc.).
    cuts = cuts or {}
    local native = {}
    for _, c in ipairs(pool) do
      if c.start == 0 and c._end < #raw then
        local n = han_length(c.text)
        if n and n < length then
          if not cuts[n] and c.text == unicode_prefix(source, n) then cuts[n] = c._end end
          native[#native+1] = {text=c.text, finish=c._end, n=n}
        end
      end
    end
    local function offer_prefix(n, text, finish)
      if not finish or finish <= 0 or finish >= #raw then return end
      emit(text, finish, 'mafu_prefix_' .. n, '  短词', display)
    end
    local preferred
    for n = math.min(3, length-1), 2, -1 do
      local term = unicode_prefix(source, n)
      if cuts[n] and (lexicon.terms[term] or lexicon.words[term]) then
        preferred = n
        break
      end
    end
    preferred = preferred or (length > 2 and cuts[2] and 2) or 1
    local word = unicode_prefix(source, preferred)
    local alts = lexicon.words[word] or {}
    offer_prefix(preferred, word, cuts[preferred])
    if alts[1] then offer_prefix(preferred, alts[1][1], cuts[preferred]) end
    if preferred ~= 1 then offer_prefix(1, unicode_prefix(source, 1), cuts[1]) end
    if length == 4 then
      local n = length - 1
      offer_prefix(n, unicode_prefix(source, n), cuts[n])
    end
    if alts[2] then offer_prefix(preferred, alts[2][1], cuts[preferred]) end
    for _, c in ipairs(native) do
      if cuts[c.n] == c.finish then offer_prefix(c.n, c.text, c.finish) end
    end
    for i = 3, #alts do offer_prefix(preferred, alts[i][1], cuts[preferred]) end
    for n = 1, math.min(length-1, 12) do
      offer_prefix(n, unicode_prefix(source, n), cuts[n])
    end
    for _, item in ipairs(variants) do
      emit(item.text, #raw, 'mafu_whole', '  ' .. item.label, display)
    end
  end
  local function native_candidate(c)
    if not seen[c.text] then
      seen[c.text] = true
      yield(c)
    end
  end
  for _, c in ipairs(pool) do native_candidate(c) end
  for c in next_candidate do native_candidate(c) end
end

local function clear_draft(ctx)
  ctx:set_property('mafu_head', '')
  ctx:set_property('mafu_tail', '')
  ctx:set_property('mafu_confirm', '')
end

local function stop_flow(env, ctx)
  local f = env.flow
  env.flow = nil
  if f and (f.phase == 'pick' or f.phase == 'confirm') then clear_draft(ctx) end
  env.report()
end

-- Rebuild with the remaining spelling. No prefix is committed to the client
-- on this path. Undo restores the actual spelling, including apostrophes.
local function display_choice(env, ctx, raw, hint)
  local f = env.flow
  local count = #f.chosen
  f.phase = raw and 'pick' or 'confirm'
  f.raw = raw or ctx.input
  f.time = os.time()
  env.rebuilding = true
  clear_draft(ctx)
  local joined = table.concat(f.chosen)
  if raw then
    ctx:set_property('mafu_head', joined)
    ctx:set_property('mafu_tail', hint or '')
    ctx.input = raw
  else
    ctx:set_property('mafu_confirm', joined)
  end
  env.rebuilding = false
  ctx:refresh_non_confirmed_composition()
  local divided = table.concat(f.chosen, '｜')
  if count == 0 then
    stop_flow(env, ctx)
  elseif raw then
    env.report('pick', count, count+1, raw, divided)
  else
    env.report('confirm', count, count, divided, joined)
  end
end

local function take_choice(env, ctx, app, code)
  local seg = not ctx.composition:empty() and ctx.composition:back()
  if not seg or seg.start ~= 0 then return noop end
  local index = seg.selected_index
  if code ~= 32 then index = index - index % env.page_size + code-49 end
  local c = seg:get_candidate_at(index)
  local f = env.flow
  if not c then return f and accepted or noop end
  local raw = ctx.input
  local rest = raw:sub(c._end + 1):gsub("^'+", '')
  if not f and rest == '' then return noop end  -- ordinary whole-sentence path
  local first = seg:get_candidate_at(0)
  if not f then
    if not first or first.type ~= 'mafu_whole' then return noop end
    f = { app=app, chosen={}, history={} }
    env.flow = f
  end
  if #f.chosen >= 31 and rest ~= '' then return accepted end
  local n = #f.chosen + 1
  f.history[n] = {raw=raw, hint=ctx:get_property('mafu_tail')}
  f.chosen[n] = c.text
  local suffix
  if rest ~= '' then
    local cut = tonumber(c.type:match('^mafu_prefix_(%d+)$'))
    if cut and first then
      local p = utf8.offset(first.text, cut+1)
      if p then suffix = first.text:sub(p) end
    end
  end
  display_choice(env, ctx, rest ~= '' and rest or nil, suffix)
  return accepted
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

local function is_return(code)
  return code == 0xff0d or code == 0xff8d
end

local function pending_key(env, ctx, code)
  local f = env.flow
  if is_return(code) then
    if f.phase == 'sent' then
      f.phase, f.index, f.time = 'ready', f.index + 1, os.time()
      env.report('ready', f.index, #f.chosen, f.chosen[f.index])
    end
    return noop
  end
  if code == 32 then
    if f.phase == 'ready' then submit_piece(env) end
    return accepted
  end
  stop_flow(env, ctx)
  return noop
end

local function confirm_key(env, ctx, code)
  local f = env.flow
  if code == 0xff09 then
    f.phase, f.index, f.history = 'sent', 1, nil
    clear_draft(ctx)
    ctx:clear()
    submit_piece(env)
    return accepted
  end
  if is_return(code) or (code >= 32 and code <= 126) then
    local whole = table.concat(f.chosen)
    stop_flow(env, ctx)
    ctx:clear()
    env.engine:commit_text(whole)
    -- kRejected passes the user's actual Return through. Space is a
    -- commit-only alternative on clients with asynchronous text updates.
    if is_return(code) then return rejected end
    if code == 32 then return accepted end
    return noop  -- keep typing after the confirmed phrase
  end
  return accepted
end

local function process_segments(key, env, app)
  local ctx, f = env.engine.context, env.flow
  local enabled = supported(app) and not ctx:get_option('ascii_mode')
  local code, mask = key.keycode, key.modifier
  if code >= 0xffb0 and code <= 0xffb9 then code = code - 0xffb0 + 48 end
  local modified = mask ~= 0 and mask ~= 2 and mask ~= 16 and mask ~= 18
  if f then
    local draft = f.phase == 'pick' or f.phase == 'confirm'
    local age = os.difftime(os.time(), f.time)
    if not enabled or f.app ~= app or code == 0xff1b or modified or age >= 60 or age < 0 or
       (not draft and ctx:is_composing()) then
      stop_flow(env, ctx)
      if draft then ctx:clear() end
      if code == 0xff1b and f.app == app then return accepted end
      return noop
    end
    if not draft then return pending_key(env, ctx, code) end
    if code == 0xff08 then
      local prev = table.remove(f.history)
      table.remove(f.chosen)
      display_choice(env, ctx, prev.raw, prev.hint)
      return accepted
    end
    if f.phase == 'confirm' then return confirm_key(env, ctx, code) end
    if is_return(code) or code == 0xff09 then return accepted end
    if code == 56 or code == 57 or code == 48 then return accepted end
    if (code >= 97 and code <= 122) or code == 39 then
      -- The user may finish typing the tail after picking an early word.
      -- Undo should keep the added letters, not bring back a stale prediction.
      local letter = string.char(code)
      for _, old in ipairs(f.history) do
        old.raw, old.hint = old.raw .. letter, nil
      end
      display_choice(env, ctx, f.raw .. letter)
      return accepted
    end
  end
  if not enabled or modified or not ctx:is_composing() then return noop end
  if code == 32 or (code >= 49 and code <= 55) then return take_choice(env, ctx, app, code) end
  if f and code ~= 0xff52 and code ~= 0xff54 and code ~= 0xff55 and code ~= 0xff56 and
      code ~= 45 and code ~= 61 then
    stop_flow(env, ctx)
    ctx:clear()
  end
  return noop
end
