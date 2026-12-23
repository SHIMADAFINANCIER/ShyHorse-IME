-- Longest match, protected phrases and candidate priority.
local builtin = require('mafu_data')
local function word_lengths(words)
  local longest = {}
  for key in pairs(words) do
    local first = utf8.codepoint(key)
    longest[first] = math.max(longest[first] or 0, utf8.len(key))
  end
  return longest
end

-- Greedy longest match. A word with no choices protects every character
-- inside it, including from the spelling fallback.
local function scan(text, pos, codes, dict)
  dict.longest = dict.longest or word_lengths(dict.words)
  local words, longest = dict.words, dict.longest
  local hits, protected, i = {}, {}, 1
  while i <= #codes do
    local step = 1
    local max = math.min(longest[codes[i]] or 0, #codes - i + 1)
    for n = max, 1, -1 do
      local row = words[text:sub(pos[i], pos[i+n]-1)]
      if row then
        if #row == 0 then
          for j = i, i+n-1 do protected[j] = true end
        else
          hits[#hits+1] = {at=i, size=n, row=row}
        end
        step = n
        break
      end
    end
    i = i + step
  end
  table.sort(hits, function(a, b)
    if a.row.rank ~= b.row.rank then return a.row.rank < b.row.rank end
    if a.size ~= b.size then return a.size > b.size end
    return a.at < b.at
  end)
  return hits, protected
end
