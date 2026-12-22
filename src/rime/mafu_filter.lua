-- Runs inside Rime's ordinary translation pipeline, before any text is committed.
-- Never expand a partial match as though it represented the whole pinyin input.
local generate = require('mafu_engine')

-- Limit verbatim candidates to these two recognizer tags. A global
-- echo_translator would also change the order of ordinary pinyin results.
local function literal(input, seg)
  if seg:has_tag('uppercase') or seg:has_tag('mafu_number') then
    yield(Candidate('mafu_literal', seg.start, seg._end, input, ''))
  end
end

local accepted, noop = 1, 2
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
  local first, added = true, {}
  local context = env.engine.context
  local raw = context.input
  for cand in input:iter() do
    local text = cand.text
    -- Identical words from the game phrase table and the built-in dictionary
    -- should not use two slots. Partial matches still have to remain selectable.
    if not added[text] or cand._end ~= #raw then
      if cand._end == #raw then added[text] = true end
      yield(cand)
    end
    if first and text ~= '' and cand._end == #raw and
       cand.type ~= 'punct' and cand.type ~= 'reverse_lookup' and
       #raw >= 2 and raw:match("^[a-z']+$") then
      local ok, variants = pcall(generate, text)
      if ok then
        for _, item in ipairs(variants) do
          local variant = Candidate('mafu', cand.start, cand._end, item.text, '  ' .. item.label)
          variant.preedit = cand.preedit
          added[item.text] = true
          yield(variant)
        end
      end
    end
    first = false
  end
end

-- The normal menu and the diagnostic snapshot share a per-installation pipe.
-- No raw keys or chat text are included in diagnostic packets.
local channel = '__MATOU_PIPE_KEY__'
local pipe = [[\\.\pipe\Matou.Candidates.]] .. channel
local function in_game(ctx)
  local app = (ctx:get_property('client_app') or ''):lower():match('[^/\\]+$')
  return app == 'league of legends.exe'
end

local function disconnect(env)
  local f = env.game_writer
  env.game_writer = nil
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

local function snapshot(env, ctx)
  env.composing = ctx:is_composing()
  return packet(env, table.concat({'D', env.session, env.enters, env.last_key,
    env.composing and '1' or '0', env.retained and '1' or '0'}, '\t'))
end

local function update(env, ctx)
  if not in_game(ctx) then disconnect(env); return end
  -- A key reaches the processor before the editor updates the composition.
  -- Send a state correction without incrementing any key counters.
  if env.last_key and env.composing ~= ctx:is_composing() then snapshot(env, ctx) end
  if ctx.composition:empty() then hide_menu(env); return end
  local seg = ctx.composition:back()
  if not seg then hide_menu(env); return end
  local size = env.page_size
  local offset = seg.selected_index % size
  local base = seg.selected_index - offset
  local cells = {'M', tostring(offset)}
  for i = base, base + size - 1 do
    local candidate = seg:get_candidate_at(i)
    if not candidate then break end
    local text = candidate.text:gsub('%c', ' ')
    if #text > 1536 then text = text:sub(1, utf8.offset(text, 0, 1533)-1) .. '…' end
    cells[#cells+1] = text
  end
  if #cells <= 2 then hide_menu(env); return end
  env.menu_visible = packet(env, table.concat(cells, '\t'))
end

-- An opaque label for this processor lifetime, not the game's chat window ID.
local serial = (os.time() + math.floor(os.clock() * 1000)) % 900000
local names = { [0xff0d]='enter', [0xff8d]='keypad', [0xff1b]='escape',
                [0xff08]='backspace', [0x20]='space' }

local function observe(key, env)
  local ctx = env.engine.context
  if not in_game(ctx) then disconnect(env); return end
  local code = key.keycode
  local name = names[code]
  if not name then
    if (code >= 65 and code <= 90) or (code >= 97 and code <= 122) then name = 'letter'
    elseif (code >= 48 and code <= 57) or (code >= 0xffb0 and code <= 0xffb9) then name = 'digit'
    else name = 'other' end
  end
  if name == 'enter' or name == 'keypad' then env.enters = env.enters + 1 end
  env.last_key = name
  env.retained = env.marker == 'ABC'
  if not env.retained then env.marker = 'ABC' end
  snapshot(env, ctx)
end

local function diagnostics(key, env)
  if env.session and not redispatching and not key:release() then
    if not pcall(observe, key, env) then disconnect(env) end
  end
  return noop
end

local function init(env)
  if #channel ~= 32 or not channel:match('^[0-9a-f]+$') then return end
  serial = (serial + 1) % 900000
  env.session = 100000 + serial
  env.enters = 0
  env.page_size = math.min(7, math.max(1, env.engine.schema.config:get_int('menu/page_size') or 7))
  env.menu_subscription = env.engine.context.update_notifier:connect(function(ctx)
    if not pcall(update, env, ctx) then disconnect(env) end
  end)
end

local function fini(env)
  if env.menu_subscription then env.menu_subscription:disconnect() end
  disconnect(env)
end

return {func=filter, literal=literal, literal_key=literal_key,
        diagnostics={init=init, func=diagnostics, fini=fini}}
