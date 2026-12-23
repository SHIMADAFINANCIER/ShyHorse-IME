-- After exporting the Rime files, run lua tests/rime/RimeEngine.lua from the project root.
package.path = './.build/package/rime/lua/?.lua'
local generate = require('mafu_engine')
local data = require('mafu_data')

local function check(text, expected, minimum)
  local seen, rows = {}, generate(text)
  assert(#rows <= 6 and #rows >= (minimum or 0), 'wrong count for ' .. text)
  for i, row in ipairs(rows) do
    assert(row.text ~= '' and row.text ~= text and not seen[row.text], 'bad candidate for ' .. text)
    assert(utf8.len(row.text) and utf8.len(row.label) >= 2)
    seen[row.text] = i
  end
  if expected then assert(seen[expected], 'missing ' .. expected) end
  return rows
end

-- Release exports contain the single starter rule. The historical regression
-- corpus is exported only on an explicit ExportRime.ps1 -LegacyFixtures run.
if data.words['你家里人身体健康'] then
  for key in pairs(data.words) do assert(key == '你家里人身体健康', 'unexpected bundled rule: ' .. key) end
  local source, rewrite = '你家里人身体健康', '你+里人身体健康'
  assert(check(source, rewrite, 1)[1].text == rewrite)
  assert(table.concat(data.presets[source][rewrite], '｜') == '你｜+｜里人｜身体健康')
  print('Single-rule release engine test passed.')
  return
end

local examples = {
  ['屌']='8==D', ['鸡巴']='8==D', ['逼']='(i)',
  ['你妈']='你蟆', ['家里死完了']='+里4丸了'
}
for sample, first in pairs(examples) do
  assert(check(sample, first, 3)[1].text == first)
end
check('下路没闪，等一下打龙', '下路没⚡，等一下打🐉', 5)
check('别送，草里插眼', '别送，🌿里插👁️', 4)
check('这波打得好，牛逼', '这波打得好，🐮B', 4)
check('奶妈去草里插眼', '奶妈去🌿里插👁️', 4)
check('你好世界', '泥好世界', 3)
check('晨曦微露', nil, 2)
check('ABC/🐉你好👩‍🚀', 'ABC/🐉泥好👩‍🚀')
check(('队友！'):rep(60), nil, 2)
for _, s in ipairs({'', 'LOL 123!?🐴', '操作', '逼闪', '逼团', '逼近', '逼团操作', string.char(255)}) do
  assert(#generate(s) == 0, 'unexpected rewrite for ' .. s)
end
for _, row in ipairs(check('先逼闪再逼团', nil, 2)) do
  assert(row.text:find('逼闪', 1, true) and row.text:find('逼团', 1, true))
end
for source, word in pairs(data.words) do
  local rows = check(source)
  if #word == 0 then
    assert(#rows == 0)
  else
    for i = 1, math.min(6, #word) do
      assert(rows[i].text == word[i][1] and rows[i].label == word[i][2], 'changed priority: ' .. source)
    end
  end
end
print('Rime engine tests passed.')
