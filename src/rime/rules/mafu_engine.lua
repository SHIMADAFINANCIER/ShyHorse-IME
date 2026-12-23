-- ExportRime.ps1 places the local functions from match, combine and spelling above this entry point.
-- Only dictionary data is kept across calls. Text and candidates stay local.
local function generate(text, dict)
  dict = dict or builtin
  local result = {}
  if type(text) ~= 'string' or text == '' or not utf8.len(text) then return result end
  local seen = {[text]=true}
  local function add(s, label)
    if #result < 6 and not seen[s] then
      seen[s] = true
      result[#result+1] = {text=s, label=label}
    end
  end

  local exact = dict.words[text]
  if exact then
    for _, v in ipairs(exact) do add(v[1], v[2]) end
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

  if #hits > 0 and not exact then
    offerCombinations(text, pos, codes, hits, add, replace, result)
  end
  offerSpelling(codes, protected, replace, result)
  return result
end

return generate
