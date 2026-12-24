-- Combine substitutions by style without feeding replacements back into the matcher.
local sounds = {['同音']=true, ['近音']=true, ['换调']=true, ['谐音']=true}
local styles = {
  sounds,
  {['表情']=true, ['颜文字']=true, ['字符画']=true},
  {['混写']=true, ['数字']=true, ['符号']=true},
  {['拆字']=true, ['形近']=true},
  {['字母']=true, ['数字']=true}
}

local function offerCombinations(codes, hits, assemble, result, automatic)
  -- All offsets refer to unmodified input. Assemble complete replacements
  -- only once; a symbol produced by one rule never triggers another.
  local function combine(limit, style)
    local edits, label = {}, nil
    for _, hit in ipairs(hits) do
      if hits[1].row.rank < 3 and hit.row.rank >= 3 then break end
      for _, v in ipairs(hit.row) do
        if not style or (style == 'examples' and v[3]) or (type(style) == 'table' and style[v[2]]) then
          edits[#edits+1] = {at=hit.at, size=hit.size, value=v[1]}
          if not label then label = v[2]
          elseif label ~= v[2] then
            label = (sounds[label] and sounds[v[2]]) and '谐音' or '混写'
          end
          break
        end
      end
      if #edits == limit then break end
    end
    if #edits == 0 then return end
    table.sort(edits, function(a, b) return a.at < b.at end)
    assemble(edits, label)
  end

  local limit = math.min(4, 1 + math.floor(#codes / 5))
  -- Keep the legacy variants' diversity, but combine all explicit personal
  -- matches for the default action, even in a short phrase with several hits.
  if automatic and hits[1].row.rank == 0 and #hits > limit then combine(#hits) end
  combine(4, 'examples')
  for _, style in ipairs(styles) do
    combine(limit, style)
    if #result == 6 then return result end
  end
  combine(limit)
  for n = 1, 6 do
    for _, hit in ipairs(hits) do
      local v = hit.row[n]
      if v then assemble({{at=hit.at, size=hit.size, value=v[1]}}, v[2]) end
      if #result == 6 then return result end
    end
  end
end
