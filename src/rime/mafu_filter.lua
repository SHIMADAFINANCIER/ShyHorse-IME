-- Runs inside Rime's ordinary translation pipeline, before any text is committed.
-- Never expand a partial match as though it represented the whole pinyin input.
-- Segment helpers (including generate) are prepended by tools/ExportRime.ps1.

-- Limit verbatim candidates to these two recognizer tags. A global
-- echo_translator would also change the order of ordinary pinyin results.
local function literal(input, seg)
  if seg:has_tag('uppercase') or seg:has_tag('mafu_number') then
    yield(Candidate('mafu_literal', seg.start, seg._end, input, ''))
  end
end

local shift, caps, num = 0x01, 0x02, 0x10
local editing = { [0x20]=true, [0xff08]=true, [0xff0d]=true, [0xff1b]=true }
local redispatching = false

local function literal_key(key, env)
  local code, mask = key.keycode, key.modifier
  -- Some clients supply the base letter plus its modifier instead of 'A'..'Z'.
  -- Leave releases, shortcuts and Shift+Caps Lock alone.
  local upper = code >= 97 and code <= 122 and
      (mask == shift or mask == caps or mask == shift + num or mask == caps + num)
  if not upper and mask ~= 0 and mask ~= caps and mask ~= num and mask ~= caps + num then return noop end
  local ctx = env.engine.context
  if ctx:get_option('ascii_mode') then return noop end
  if upper then
    ctx:push_input(string.char(code):upper())
    return accepted
  end

  -- KP_0 through KP_9 are different keysyms. Leave pinyin selection to Luna.
  if code >= 0xffb0 and code <= 0xffb9 and
      (ctx.input == '' or ctx.input:match('^[A-Z0-9]')) then
    ctx:push_input(tostring(code - 0xffb0))
    return accepted
  end
  if code == 0xffae and ctx.input:match('^[0-9]') then  -- KP_Decimal
    ctx:push_input('.')
    return accepted
  end

  -- Some frontends include lock bits on Space, Backspace, Return and Escape.
  -- Let Rime handle that same key with the lock flags cleared, at most once.
  local keypad_enter = code == 0xff8d and ctx.input:match('^[A-Z0-9]')
  if (keypad_enter or (mask ~= 0 and editing[code])) and ctx:is_composing() then
    redispatching = true
    local ok, handled = pcall(function()
      return env.engine:process_key(KeyEvent(keypad_enter and 0xff0d or code, 0))
    end)
    redispatching = false
    if ok and handled then return accepted end
  end
  return noop
end

local function filter(input, env)
  local context = env.engine.context
  local raw = context.input
  local lexicon = profile(context)
  local pinyin = raw:match("^[a-z']+$") and not context:get_option('ascii_mode')
  local alias = raw:match('^[a-zA-Z]+$') and lexicon.words[raw:upper()]
  if (pinyin and supported(client(context))) or
      (alias and #alias > 0 and not context:get_option('ascii_mode')) then
    mixed_menu(input, context, raw, lexicon)
    return
  end
  -- Other apps use Rime's native selection, without a pending segment queue.
  -- Apply the same quota to whole rewrites, even on a sparse native menu.
  local first, added, count = nil, {}, 0
  local function add_rewrites()
    if not first or lexicon.normal == 6 or not pinyin or first.start ~= 0 or first._end ~= #raw or
       first.type == 'punct' or first.type == 'reverse_lookup' or
       not (han_length(first.text) or lexicon.words[first.text]) then return end
    local remaining = 6 - lexicon.normal
    for _, row in ipairs(ranked_rewrites(lexicon, first.text, nil, false)) do
      if remaining == 0 then break end
      if not added[row.text] then
        local rewrite = Candidate('mafu_rewrite', 0, #raw, row.text, '  整句替写')
        rewrite.preedit = first.preedit
        added[row.text] = true
        yield(rewrite)
        remaining = remaining - 1
      end
    end
  end
  for cand in input:iter() do
    if not first then first = cand end
    if not added[cand.text] then
      added[cand.text] = true
      yield(cand)
      count = count + 1
      if count == lexicon.normal then add_rewrites() end
    end
  end
  if count < lexicon.normal then add_rewrites() end
end

-- The progress panel uses the same private channel as the normal game menu.
local channel = '__MATOU_PIPE_KEY__'
local pipe = [[\\.\pipe\Matou.Candidates.]] .. channel
local function disconnect(env)
  local f = env.game_writer
  env.game_writer = nil
  env.progress = nil
  env.menu_visible = false
  if f then
    pcall(function() f:write('C\n') end)
    pcall(function() f:close() end)
  end
end

local function packet(env, line)
  if not env.game_writer then
    -- A missing reader is normal when the user exits the tray application.
    local f = io.open(pipe, 'wb')
    if not f then return false end
    f:setvbuf('no')
    env.game_writer = f
  end
  if env.game_writer:write(line .. '\n') then return true end
  disconnect(env)
  return false
end

local function hide_menu(env)
  if env.menu_visible then packet(env, 'H') end
  env.menu_visible = false
end

local function report(env, phase, index, total, text, detail)
  if not env.panel then return end
  if not phase then
    if env.progress then packet(env, 'X') end
    env.progress = nil
    return
  end
  if client(env.engine.context) ~= 'league of legends.exe' then return end
  local line = table.concat({'P', phase, index, total, text, detail or ''}, '\t')
  if packet(env, line) then env.progress = phase end
end

local kinds = {mafu_whole='W', mafu_last='S', mafu_rewrite='F', mafu_rest='R'}
local function field(s, limit)
  s = s:gsub('%c', ' ')
  if #s <= limit then return s end
  return s:sub(1, utf8.offset(s, 0, limit - 2) - 1) .. '…'
end

local function update(env, ctx)
  if env.manual_raw ~= ctx.input or ctx.composition:empty() then env.manual_raw = nil end
  if env.rebuilding then return end
  local f = env.flow
  if f and (f.phase == 'pick' or f.phase == 'confirm') and
      (ctx.input ~= f.raw or ctx.composition:empty()) then
    stop_flow(env, ctx)
  end
  if not env.panel then return end
  if client(ctx) ~= 'league of legends.exe' then disconnect(env); return end
  if env.flow and env.flow.phase == 'confirm' then hide_menu(env); return end
  if not env.flow and env.progress and ctx:is_composing() then report(env) end
  if ctx.composition:empty() then hide_menu(env); return end
  local seg = ctx.composition:back()
  if not seg then hide_menu(env); return end
  local size = env.page_size
  local offset = seg.selected_index % size
  local base = seg.selected_index - offset
  local first = seg:get_candidate_at(0)
  if not first then hide_menu(env); return end
  local spelling = first.preedit or ''
  if spelling == '' then spelling = ctx.input end
  local header = spelling
  local history = ctx:get_property('mafu_head') or ''
  if history ~= '' and spelling:sub(1, #history) == history then
    header = history .. ' ' .. spelling:sub(#history+1)
  end
  local cells = {'V', tostring(offset), field(header, 512)}
  local queue = space_plan(env, ctx, seg)
  if queue then
    cells[1] = 'A'
    cells[4], cells[5], cells[6] = tostring(#queue), field(table.concat(queue, '｜'), 1536), history == '' and '1' or '0'
  end
  for i = base, base + size - 1 do
    local candidate = seg:get_candidate_at(i)
    if not candidate then break end
    local kind, tail = kinds[candidate.type] or 'N', ''
    if candidate.type:match('^mafu_prefix_') then kind = 'P' end
    if candidate.type:match('^mafu_split_') then kind = 'S' end
    if candidate._end < #ctx.input then
      local head = candidate.preedit or ''
      tail = ctx.input:sub(candidate._end + 1):gsub("^'+", '')
      if head ~= '' and spelling:sub(1, #head) == head then
        local spaced_tail = spelling:sub(#head + 1):gsub("^[%s']+", '')
        if spaced_tail:gsub("[%s']", '') == tail:gsub("'", '') then tail = spaced_tail end
      end
    end
    cells[#cells+1] = kind
    cells[#cells+1] = field(candidate.text, 1536)
    cells[#cells+1] = field(tail, 512)
  end
  if #cells <= 3 then hide_menu(env); return end
  env.menu_visible = packet(env, table.concat(cells, '\t'))
end

local function segments(key, env)
  if redispatching then return noop end
  if key:release() then
    if env.quick_down and env.quick_down == quick_base(key.keycode) then env.quick_down = nil end
    return noop
  end
  local ctx = env.engine.context
  local ok, result = pcall(process_segments, key, env, client(ctx))
  if ok and result == noop and not ctx:is_composing() and not env.flow and
      ((key.keycode >= 65 and key.keycode <= 90) or (key.keycode >= 97 and key.keycode <= 122)) then
    refresh_profile(env)
  end
  if ok then return result end
  -- An unavailable optional panel must never trap users in selection mode.
  local picking = env.flow and (env.flow.phase == 'pick' or env.flow.phase == 'confirm')
  env.flow, env.rebuilding = nil, false
  disconnect(env)
  if picking then
    clear_draft(ctx)
    ctx:clear()
    return accepted
  end
  return noop
end

local function init(env)
  refresh_profile(env)
  env.panel = #channel == 32 and channel:match('^[0-9a-f]+$') ~= nil
  env.page_size = math.min(6, math.max(1, env.engine.schema.config:get_int('menu/page_size') or 6))
  env.report = function(...) if not pcall(report, env, ...) then disconnect(env) end end
  env.menu_subscription = env.engine.context.update_notifier:connect(function(ctx)
    if not pcall(update, env, ctx) then disconnect(env) end
  end)
  -- In English mode ascii_composer can finish a key before segments sees
  -- it. Drop pending text at the switch so it cannot resurface on Space.
  env.mode_subscription = env.engine.context.option_update_notifier:connect(function(ctx, name)
    if name == 'ascii_mode' and env.flow and ctx:get_option(name) then stop_flow(env, ctx) end
  end)
end

local function fini(env)
  if env.profile_id then snapshots[env.profile_id] = nil end
  if env.menu_subscription then env.menu_subscription:disconnect() end
  if env.mode_subscription then env.mode_subscription:disconnect() end
  env.flow, env.report = nil, nil
  disconnect(env)
end

return {func=filter, phrases=phrases, literal=literal, literal_key=literal_key,
        segments={init=init, func=segments, fini=fini}}
