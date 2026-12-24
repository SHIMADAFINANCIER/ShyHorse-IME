-- ExportRime.ps1 places the local functions from match, combine and spelling above this entry point.
-- Only dictionary data is kept across calls. Text and candidates stay local.
local function generate(text, dict, automatic)
  dict = dict or builtin
  local result = {}
  if type(text) ~= 'string' or text == '' or not utf8.len(text) then return result end
  local seen = {[text]=true}
  local function add(s, label, parts)
    if #result < 6 and not seen[s] then
      seen[s] = true
      result[#result+1] = {text=s, label=label, parts=parts}
    end
  end

  local presets = dict.presets or {}
  local exact = dict.words[text]
  if exact then
    for _, v in ipairs(exact) do add(v[1], v[2], presets[text] and presets[text][v[1]]) end
    if #exact == 0 or #result == 6 then return result end
  end

  local pos, codes = {}, {}
  for p, cp in utf8.codes(text) do
    pos[#pos+1], codes[#codes+1] = p, cp
  end
  pos[#pos+1] = #text + 1
  local hits, protected = scan(text, pos, codes, dict)

  local function replace(at, size, value, label)
    add(text:sub(1, pos[at]-1) .. value .. text:sub(pos[at+size]), label)
  end

  -- Only actual dictionary edits create boundaries. Keep every unchanged span,
  -- and use the original offsets even if a replacement changes the length.
  local function assemble(edits, label)
    local parts, from = {}, 1
    for _, edit in ipairs(edits) do
      local start, after = pos[edit.at], pos[edit.at + edit.size]
      if from < start then parts[#parts+1] = text:sub(from, start - 1) end
      local options = presets[text:sub(start, after - 1)]
      local pieces = options and options[edit.value]
      if pieces then
        for _, piece in ipairs(pieces) do parts[#parts+1] = piece end
      else
        parts[#parts+1] = edit.value
      end
      from = after
    end
    if from <= #text then parts[#parts+1] = text:sub(from) end
    add(table.concat(parts), label, parts)
  end
  if #hits > 0 and not exact then
    offerCombinations(codes, hits, assemble, result, automatic)
  end
  offerSpelling(codes, protected, replace, result)
  return result
end

return generate
