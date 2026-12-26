-- Prepended by ExportRime.ps1. The settings editor replaces this UTF-8 data
-- file atomically. Never run it as Lua, even for a single rewritten phrase.
local bundled = require('mafu_data')
local defaults = {send='Enter', commit='Space', split='Tab', undo='Backspace', cancel='Escape', next='Space'}
local key_codes = {Enter=0xff0d, Space=32, Tab=0xff09, Backspace=0xff08, Escape=0xff1b}
local modifiers = {Shift=1, Ctrl=4, Alt=8}
for n = 1, 12 do key_codes['F'..n] = 0xffbd + n end

local function binding(text)
  local mask = 0
  while text:find('+', 1, true) do
    local name, tail = text:match('^([^+]+)%+(.+)$')
    local bit = modifiers[name]
    if not bit or mask % (2 * bit) >= bit then return end
    mask, text = mask + bit, tail
  end
  local code = key_codes[text]
  if not code and mask >= 4 and text:match('^[A-Z0-9]$') then code = text:byte() end
  if code then return mask * 65536 + code end
end

-- Standalone digits belong only to quick input. Do not make them legal
-- shortcuts for undo, next, etc. while a composition is being selected.
local function quick_binding(name)
  if name:match('^[0-9]$') then return name:byte() end
  if name:match('^F[5-9]$') or name:match('^F1[0-2]$') or
     name:match('^Ctrl%+[A-Z0-9]$') or name:match('^Alt%+[A-Z0-9]$') then
    return binding(name)
  end
end

local function configure_keys(dict)
  local used = {}
  dict.keys = {}
  for action, fallback in pairs(defaults) do
    local name = dict.names[action] or fallback
    local code = binding(name)
    if not code or dict.quick[code] or (action == 'send' and name ~= 'Enter') then return false end
    if action ~= 'next' then
      if used[code] then return false end
      used[code] = true
    end
    dict.keys[action] = code
    dict.names[action] = name
  end
  return dict.keys.next == dict.keys.commit or not used[dict.keys.next]
end
bundled.names = {}
bundled.quick = {}
bundled.normal = 2
bundled.autoSegment = true
configure_keys(bundled)

local function key_id(code, mask)
  if code >= 97 and code <= 122 then code = code - 32 end
  -- Some clients pass the shifted character for Ctrl+Shift+digit.
  if code < 128 and code >= 32 and mask % 2 == 1 then
    local digit = (')!@#$%^&*('):find(string.char(code), 1, true)
    if digit then code = 47 + digit end
  end
  if code == 0xff8d then code = 0xff0d end
  if code == 0xfe20 then code = 0xff09 end -- ISO_Left_Tab
  return (mask % 2 + math.floor(mask / 4) % 4 * 4) * 65536 + code
end

local function new_profile()
  return {normal=2, autoSegment=true, names={}, quick={}, words={}, terms={}, whole={}, splits={}, phrases={}, presets={}}
end

local function add_term(dict, source, spelling)
  local terms = dict.phrases[spelling] or {}
  for _, value in ipairs(terms) do if value == source then return end end
  terms[#terms+1] = source
  dict.phrases[spelling] = terms
  if utf8.len(source) <= 3 then dict.terms[source] = true end
end

local function parse_profile(data)
  if not data:match('^MATOU1\r?\n') or not utf8.len(data) or data:find('[%z\1-\8\11\12\14-\31\127]') then return end
  local dict, seen, quick_count = new_profile(), {}, 0
  for line in (data:sub(data:find('\n') + 1)..'\n'):gmatch('([^\n]*)\n') do
    line = line:gsub('\r$', '')
    if line ~= '' then
      if line:find('\r') then return end
      local cells = {}
      for cell in (line..'\t'):gmatch('([^\t]*)\t') do
        if #cells >= 51 or cell == '' or #cell > 512 then return end
        cells[#cells+1] = cell
      end
      local kind, key, value = cells[1], cells[2], cells[3]
      if not key or utf8.len(key) > 64 then return end
      if kind == 'N' and #cells == 2 and key:match('^[1-6]$') then
        dict.normal = tonumber(key)
      elseif kind == 'A' and #cells == 2 and key:match('^[01]$') and not seen.autoSegment then
        seen.autoSegment = true
        dict.autoSegment = key == '1'
      elseif kind == 'T' and #cells == 3 and value:match('^[a-z]+$') then
        add_term(dict, key, value)
      elseif kind == 'W' and value and utf8.len(value) <= 64 then
        local entry = dict.words[key] or {rank=0}
        -- Different libraries can provide the same spelling and result.
        -- Keep the first one's segmentation, including an unsplit choice.
        local pair = key..'\0'..value
        if entry.rank == 0 and not seen[pair] then
          seen[pair] = true
          entry[#entry+1] = {value, '自定义'}
          dict.words[key] = entry
          if key:match('^[A-Z]+$') then add_term(dict, key, key:lower()) end
          if #cells > 3 then
            if #cells == 4 or table.concat(cells, '', 4) ~= value then return end
            local parts = {}
            for i = 4, #cells do parts[#parts+1] = cells[i] end
            dict.presets[key] = dict.presets[key] or {}
            dict.presets[key][value] = parts
          end
        end
      elseif kind == 'P' and #cells == 2 then
        dict.words[key] = {rank=2}
        dict.presets[key] = nil
      elseif kind == 'K' and #cells == 3 and defaults[key] then
        dict.names[key] = value
      elseif kind == 'Q' and value then
        local id = quick_binding(key)
        if not id or dict.quick[id] or quick_count >= 6 or utf8.len(table.concat(cells, '', 3)) > 48 then return end
        local pieces = {}
        for i = 3, #cells do
          if not cells[i]:find('%S') then return end
          pieces[#pieces+1] = cells[i]
        end
        dict.quick[id] = pieces
        quick_count = quick_count + 1
      else
        return
      end
    end
  end
  if configure_keys(dict) then return dict end
end

-- Keep active compositions pinned to their snapshot. A different session
-- picking up a settings change must not reinterpret this session's menu.
local snapshots, serial = {}, 0
local cached_data, cached_profile
local function load_profile()
  local file, _, errno = io.open(rime_api.get_user_data_dir()..'/matou-user.tsv', 'rb')
  if not file and errno == 2 then return bundled end
  if file then
    local size = file:seek('end')
    local data
    if size and size <= 8388608 and file:seek('set') then data = file:read(size) end
    file:close()
    if data and #data == size then
      if data == cached_data then return cached_profile end
      local dict = parse_profile(data)
      if dict then
        cached_data, cached_profile = data, dict
        return dict
      end
    end
  end
  -- An unreadable snapshot should not re-enable removed stock rules.
  if not cached_profile then
    cached_profile = new_profile()
    configure_keys(cached_profile)
  end
  return cached_profile
end

local function refresh_profile(env)
  if not env.profile_id then
    serial = serial + 1
    env.profile_id = tostring(serial)
    env.engine.context:set_property('mafu_profile', env.profile_id)
  end
  snapshots[env.profile_id] = load_profile()
end

local function profile(ctx)
  return snapshots[ctx:get_property('mafu_profile')] or bundled
end

-- Delegate to the original read-only translator only when no personal
-- snapshot exists. In particular an empty MATOU1 list is intentional.
local function phrases(input, seg, env)
  if not seg:has_tag('abc') then return end
  local dict = profile(env.engine.context)
  if dict == bundled then
    env.stable = env.stable or Component.Translator(env.engine, 'custom_phrase', 'table_translator@custom_phrase')
    local t = env.stable:query(input, seg)
    if t then for cand in t:iter() do yield(cand) end end
    return
  end
  local terms = dict.phrases[(input:gsub("'", ''))]
  if not terms then return end
  for i, text in ipairs(terms) do
    local c = Candidate('mafu_term', seg.start, seg._end, text, '')
    c.quality = 100 + 1 / i
    c.preedit = input
    yield(c)
  end
end
