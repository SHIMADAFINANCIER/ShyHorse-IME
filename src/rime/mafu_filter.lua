-- Runs inside Rime's ordinary translation pipeline, before any text is committed.
-- Never expand a partial match as though it represented the whole pinyin input.
local generate = require('mafu_engine')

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

-- The game can suppress TSF's candidate UI even in borderless mode. Mirror
-- only Rime's *current menu*, never raw key events, to a per-installation
-- local pipe. All commits, selection and paging remain entirely in Rime.
local channel = '__MATOU_PIPE_KEY__'
local pipe = [[\\.\pipe\Matou.Candidates.]] .. channel
local function disconnect(env)
  local f = env.game_writer
  env.game_writer = nil
  if f then
    pcall(function() f:write('C\n') end)
    pcall(function() f:close() end)
  end
end

local function update(env, ctx)
  local app = (ctx:get_property('client_app') or ''):lower():match('[^/\\]+$')
  if app ~= 'league of legends.exe' or ctx.composition:empty() then
    disconnect(env)
    return
  end
  local seg = ctx.composition:back()
  if not seg then disconnect(env); return end
  if not env.game_writer then
    -- A missing reader is normal when the user exits the tray application.
    local f = io.open(pipe, 'wb')
    if not f then return end
    f:setvbuf('no')
    env.game_writer = f
  end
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
  if #cells <= 2 then disconnect(env); return end
  if not env.game_writer:write(table.concat(cells, '\t') .. '\n') then disconnect(env) end
end

local function init(env)
  if #channel ~= 32 or not channel:match('^[0-9a-f]+$') then return end
  env.page_size = math.min(7, math.max(1, env.engine.schema.config:get_int('menu/page_size') or 7))
  env.menu_subscription = env.engine.context.update_notifier:connect(function(ctx)
    if not pcall(update, env, ctx) then disconnect(env) end
  end)
end

local function fini(env)
  if env.menu_subscription then env.menu_subscription:disconnect() end
  disconnect(env)
end

return {init=init, func=filter, fini=fini}
