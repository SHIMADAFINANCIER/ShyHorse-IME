-- Fallback for unmatched characters. Explicit pinyin overrides GB2312 initials.
local data = require('mafu_data')
local spell, initials = {}, {}
for letter, chars in pairs(data.initials) do
  for _, cp in utf8.codes(chars) do initials[cp] = letter end
end
for syllable, chars in pairs(data.pinyin) do
  for _, cp in utf8.codes(chars) do
    spell[cp] = syllable
    initials[cp] = syllable:sub(1, 1):upper()
  end
end

local function offerSpelling(codes, protected, replace, result)
  -- Keep real word choices ahead of generic pinyin hints. Do not split
  -- punctuation, ASCII, emoji or their variation selectors.
  if #result < 3 then
    for i, cp in ipairs(codes) do
      if not protected[i] and initials[cp] then
        if spell[cp] then replace(i, 1, spell[cp], '拼音') end
        local next_initial = initials[codes[i+1]]
        if next_initial and not protected[i+1] then
          replace(i, 2, initials[cp] .. next_initial, '首字母')
        end
        replace(i, 1, initials[cp], '首字母')
        if #result >= 4 then break end
      end
    end
  end
end
