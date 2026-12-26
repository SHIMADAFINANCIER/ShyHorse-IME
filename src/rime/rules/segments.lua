-- ExportRime prepends this file to mafu_filter.lua. One Lua processor
-- environment per Rime session owns the draft, undo history and pending queue.
local generate = require('mafu_engine')
local rejected, accepted, noop = 0, 1, 2
local function client(ctx)
  return (ctx:get_property('client_app') or ''):lower():match('[^/\\]+$')
end

local function supported(app)
  return app == 'league of legends.exe' or app == 'notepad.exe'
end

local function auto_enabled(dict)
  return dict.autoSegment and dict.normal < 6 and dict.keys.undo ~= 32 and dict.keys.cancel ~= 32
end

local function han_length(text)
  local count = 0
  for _, cp in utf8.codes(text) do
    if cp < 0x3400 or (cp > 0x9fff and cp < 0x20000) or cp > 0x323af then return end
    count = count + 1
  end
  if count > 0 and count <= 96 then return count end
end

-- Use Rime's own syllable cuts. A custom-phrase preedit can be unsegmented,
-- so also consider other full-length translations of the same spelling.
local function syllable_cuts(preedit, raw, count)
  if not preedit or preedit:gsub("[%s']", '') ~= raw:gsub("'", '') then return end
  local cuts, at = {}, 1
  for syllable in preedit:gmatch('[a-z]+') do
    local _, last = raw:find(syllable, at, true)
    if not last then return end
    at = last + 1
    while raw:sub(at, at) == "'" do at = at + 1 end
    cuts[#cuts+1] = at - 1
  end
  if #cuts == count and at == #raw + 1 then return cuts end
end

local function unicode_prefix(text, length)
  return text:sub(1, utf8.offset(text, length + 1) - 1)
end

-- All rewrite slots compete on the same scale. Start at the dictionary
-- priority, demote successive choices by one, and break ties in insertion
-- order (whole first). A missing kind never reserves a slot.
local function ranked_rewrites(lexicon, source, word, last, automatic)
  if lexicon.normal == 6 then return {} end
  local whole = lexicon.words[source]
  if not last and utf8.len(source) == 1 and (not whole or whole.rank >= 4) then
    return {} -- e.g. the low-priority 是 -> 4 rule must not reorder shi
  end

  local rows = {}
  local function add_choices(partial, preferred, entries, rank)
    local used, priority = {}, 0
    local function add(text)
      if used[text] or text == source or text == word then return end
      used[text] = true
      rows[#rows+1] = {text=text, partial=partial, priority=priority, order=#rows+1}
      priority = priority + 1
    end
    for _, text in ipairs(preferred or {}) do add(text) end
    priority = math.max(priority, rank)
    for _, text in ipairs(entries) do add(text) end
  end

  if not last then
    local texts = {}
    for _, v in ipairs(generate(source, lexicon, automatic)) do
      if v.label ~= '拼音' and v.label ~= '首字母' then texts[#texts+1] = v.text end
    end
    -- Respect protected expressions and leave ordinary typing alone.
    if #texts == 0 then return rows end
    -- Combinations made from component words follow direct dictionary hits.
    add_choices(false, lexicon.whole[source], texts, whole and whole.rank or 6)
  end
  if word or last then
    local prefix = word or source
    local entry = lexicon.words[prefix]
    if not entry or #entry > 0 then
      local texts = {}
      for _, v in ipairs(entry or {}) do texts[#texts+1] = v[1] end
      add_choices(true, lexicon.splits[prefix], texts, entry and entry.rank or 6)
    end
  end
  table.sort(rows, function(a, b)
    if a.priority ~= b.priority then return a.priority < b.priority end
    return a.order < b.order
  end)
  return rows
end

-- Use the spelling offsets supplied by Rime, even if the selected word has
-- fewer/more characters than its source (e.g. 下路 -> BOT).
local function spaced(raw, cuts, n)
  local syllables, start = {}, 1
  for i = 1, n do
    if not cuts[i] then return raw:sub(1, cuts[n]) end
    syllables[i] = raw:sub(start, cuts[i]):gsub("'", '')
    start = cuts[i] + 1
  end
  return table.concat(syllables, ' ')
end

local function mixed_menu(input, ctx, raw, lexicon)
  local completed = ctx:get_property('mafu_confirm') or ''
  if completed ~= '' then
    local split = ctx:get_property('mafu_auto_confirm') == '1' and '空格' or lexicon.names.split
    local c = Candidate('mafu_confirm', 0, #raw, completed, '  Enter 整句  '..split..' 分段')
    c.preedit = completed
    yield(c)
    return
  end

  local history = ctx:get_property('mafu_head') or ''
  local hint = ctx:get_property('mafu_tail') or ''
  local pool, cuts, length, source, choices = {}
  local step, stream, cursor = input:iter()
  local function next_candidate()
    cursor = step(stream, cursor)
    return cursor
  end
  -- Custom phrases sometimes lack spaces. Look for an equivalent preedit
  -- from Luna before falling back to exact native prefix boundaries.
  for i = 1, 36 do
    local c = next_candidate()
    if not c then break end
    pool[i] = c
    if i == 1 then
      if c.start ~= 0 or c._end ~= #raw or c.type == 'reverse_lookup' or c.type == 'punct' then break end
      source = hint ~= '' and hint or c.text
      length = han_length(source)
      -- Literal codes such as ABCD are atomic even though their display
      -- length is four. Never infer pinyin cuts inside an English code.
      if not length and lexicon.words[source] then length = 1 end
      if not length then break end
      if length == 1 then
        choices = ranked_rewrites(lexicon, source, nil, history ~= '')
        if history == '' and #choices == 0 and not source:match('^[A-Z]+$') then break end
      end
    end
    if c.start == 0 and c._end == #raw then
      cuts = cuts or syllable_cuts(c.preedit, raw, length)
    elseif cuts and c._end == cuts[1] and i >= 16 then
      break
    end
  end

  local seen, count = {}, 0
  local function native(c)
    if not seen[c.text] then
      seen[c.text] = true
      count = count + 1
      yield(c)
    end
  end
  if length and (length > 1 or history ~= '' or #choices > 0 or source:match('^[A-Z]+$')) then
    cuts = cuts or {}
    cuts[length] = #raw
    for _, c in ipairs(pool) do
      if c.start == 0 and c._end < #raw then
        local n = han_length(c.text)
        if n and n < length and not cuts[n] and c.text == unicode_prefix(source, n) then
          cuts[n] = c._end
        end
      end
    end
    local function emit(text, n, kind, label)
      if not text or seen[text] or not cuts[n] then return end
      seen[text] = true
      count = count + 1
      -- Keep the original Rime phrase behind the first full pinyin choice so
      -- committing it still trains the user dictionary. Never wrap a rewrite,
      -- a manual alias or a synthetic choice from a segmented draft.
      if kind == 'mafu_whole' and history == '' and hint == '' then
        local original = pool[1]
        local t = original:get_genuine().type
        if t == 'phrase' or t == 'user_phrase' or t == 'sentence' then
          yield(ShadowCandidate(original, kind, text, '  ' .. label))
          return
        end
      end
      local c = Candidate(kind, 0, cuts[n], text, '  ' .. label)
      c.preedit = history .. spaced(raw, cuts, n)
      yield(c)
    end
    -- Prefer a known game term. Otherwise allow an ordinary two-syllable
    -- selection, or the first syllable when it has its own alternatives.
    local prefix
    for n = math.min(3, length-1), 1, -1 do
      local term = unicode_prefix(source, n)
      if cuts[n] and (lexicon.terms[term] or lexicon.words[term] or lexicon.splits[term]) then
        prefix = n
        break
      end
    end
    if not prefix and length > 2 and cuts[2] then prefix = 2 end
    if not prefix and length > 1 and cuts[1] then prefix = 1 end
    local word = prefix and unicode_prefix(source, prefix)
    emit(source, length, 'mafu_whole', history ~= '' and '正常输入' or '正常整句')
    local function offer_second()
      if prefix then
        emit(word, prefix, 'mafu_prefix_' .. prefix, '正常短词')
      elseif source:match('^[A-Z]+$') then
        emit(raw:lower(), length, 'mafu_original', '正常输入')
      end
    end
    local normal = lexicon.normal
    if normal > 1 then
      offer_second()
      -- Preserve native order for extra original slots. Reading a candidate
      -- here also marks it seen when the rest of the page streams below.
      for _, c in ipairs(pool) do
        if count >= normal then break end
        native(c)
      end
    end
    if normal < 6 then
      -- Literal input may have fewer originals than requested. The rewrite
      -- quota is still a ceiling, not a requirement to fill the entire menu.
      local limit = count + 6 - normal
      local ranked = choices or ranked_rewrites(lexicon, source, word, false, auto_enabled(lexicon))
      local complete
      if prefix and not lexicon.splits[word] and auto_enabled(lexicon) then
        -- With e.g. five ordinary slots, prefix variants must not crowd out
        -- the only whole result that Space can safely use. Explicitly pinned
        -- prefix menus keep their authored order.
        for _, row in ipairs(ranked) do
          if not row.partial and not seen[row.text] then complete = row; break end
        end
      end
      for _, row in ipairs(ranked) do
        if count >= limit then break end
        if complete and not seen[complete.text] and count == limit - 1 then row = complete end
        if row.partial then
          local kind = prefix and 'mafu_split_' .. prefix or 'mafu_last'
          emit(row.text, prefix or length, kind, '分段替写')
        elseif history == '' then
          emit(row.text, length, 'mafu_rewrite', '整句替写')
        else
          emit(row.text, length, 'mafu_rest', '余段替写')
        end
      end
    end
    if normal == 1 then offer_second() end
    -- Keep additional normal segment boundaries accessible on later pages.
    for n = 1, math.min(length-1, 12) do
      if cuts[n] then emit(unicode_prefix(source, n), n, 'mafu_prefix_' .. n, '正常短词') end
    end
  end
  for _, c in ipairs(pool) do native(c) end
  for c in next_candidate do native(c) end
end

local function clear_draft(ctx)
  ctx:set_property('mafu_head', '')
  ctx:set_property('mafu_tail', '')
  ctx:set_property('mafu_confirm', '')
  ctx:set_property('mafu_auto_confirm', '')
end

local function stop_flow(env, ctx)
  local f = env.flow
  env.flow = nil
  if f and (f.phase == 'pick' or f.phase == 'confirm') then clear_draft(ctx) end
  env.report()
end

-- Rebuild with the remaining spelling. No prefix is committed to the client
-- on this path. Undo restores the actual spelling, including apostrophes.
local function display_choice(env, ctx, raw, hint)
  local f = env.flow
  local count = #f.chosen
  f.phase = raw and 'pick' or 'confirm'
  f.raw = raw or ctx.input
  f.time = os.time()
  env.rebuilding = true
  clear_draft(ctx)
  local joined = table.concat(f.chosen)
  local automatic = not raw and f.rewritten and auto_enabled(profile(ctx))
  if raw then
    ctx:set_property('mafu_head', joined)
    ctx:set_property('mafu_tail', hint or '')
    ctx.input = raw
  else
    ctx:set_property('mafu_confirm', joined)
    if automatic then ctx:set_property('mafu_auto_confirm', '1') end
  end
  env.rebuilding = false
  ctx:refresh_non_confirmed_composition()
  local divided = table.concat(f.chosen, '｜')
  if count == 0 then
    stop_flow(env, ctx)
  elseif raw then
    env.report('pick', count, count+1, raw, divided)
  else
    env.report(automatic and 'autoConfirm' or 'confirm', count, count, divided, joined)
  end
end

local function is_rewrite(c)
  return c.type == 'mafu_rewrite' or c.type == 'mafu_rest' or c.type == 'mafu_last'
      or c.type:match('^mafu_split_') ~= nil
end

-- Shared by the menu and Space. Only a visible, complete candidate may claim
-- the remaining spelling. A manual highlight overrides the default choice.
local function space_plan(env, ctx, seg)
  local dict, raw, f = profile(ctx), ctx.input, env.flow
  if not auto_enabled(dict) or not supported(client(ctx)) or ctx:get_option('ascii_mode') or
     seg.start ~= 0 or seg.selected_index >= env.page_size or (f and f.phase ~= 'pick') then return end
  local first = seg:get_candidate_at(0)
  if not first or first.type ~= 'mafu_whole' or first._end ~= #raw then return end
  local selected = seg.selected_index
  local manual = selected ~= 0 or env.manual_raw == raw
  local choice
  for i = selected, manual and selected or env.page_size - 1 do
    local c = seg:get_candidate_at(i)
    if not c then break end
    if is_rewrite(c) and c._end == #raw then choice = c; break end
  end
  -- Keep a manually chosen rewrite even when the rest is ordinary text.
  if not choice and f and f.rewritten then
    local ordinary = seg:get_candidate_at(selected)
    if ordinary and ordinary._end == #raw then choice = ordinary end
  end
  if not choice then return end
  local source, pieces = first.text
  if is_rewrite(choice) then
    pieces = dict.presets[source] and dict.presets[source][choice.text]
    if not pieces and not dict.words[source] then
      for _, row in ipairs(generate(source, dict, true)) do
        if row.text == choice.text then pieces = row.parts; break end
      end
    end
  end
  local queue = {}
  if f then for _, text in ipairs(f.chosen) do queue[#queue+1] = text end end
  for _, text in ipairs(pieces or {choice.text}) do queue[#queue+1] = text end
  if #queue <= 48 then return queue end
end

local function take_choice(env, ctx, app, code)
  local seg = not ctx.composition:empty() and ctx.composition:back()
  if not seg or seg.start ~= 0 then return noop end
  local index = seg.selected_index
  if code ~= 32 then index = index - index % env.page_size + code-49 end
  local c = seg:get_candidate_at(index)
  local f = env.flow
  if not c then return f and accepted or noop end
  local raw = ctx.input
  local rest = raw:sub(c._end + 1):gsub("^'+", '')
  local first = seg:get_candidate_at(0)
  if not first then return noop end
  local cut = tonumber(c.type:match('^mafu_prefix_(%d+)$') or c.type:match('^mafu_split_(%d+)$'))
  local source = cut and unicode_prefix(first.text, cut) or first.text
  local presets = supported(app) and profile(ctx).presets
  local pieces
  if presets and presets[source] and is_rewrite(c) then
    pieces = presets[source][c.text]
  end
  if not f and rest == '' and not pieces then
    if raw:match('^[A-Z]+$') and first.type == 'mafu_whole' then
      -- The stock uppercase recognizer would append the selection digit.
      local text = c.text
      ctx:clear()
      env.engine:commit_text(text)
      return accepted
    end
    return noop
  end
  pieces = pieces or {c.text}
  local total = (f and #f.chosen or 0) + #pieces + (rest ~= '' and 1 or 0)
  if total > 48 then return accepted end
  if not f then
    if first.type ~= 'mafu_whole' then return noop end
    f = { app=app, chosen={}, history={} }
    env.flow = f
  end
  -- One selection is one undo operation, even if it contains many pieces.
  f.history[#f.history+1] = {raw=raw, hint=ctx:get_property('mafu_tail'), before=#f.chosen, rewritten=f.rewritten}
  f.rewritten = f.rewritten or is_rewrite(c)
  for _, text in ipairs(pieces) do f.chosen[#f.chosen+1] = text end
  local suffix
  if rest ~= '' and cut then
    local p = utf8.offset(first.text, cut+1)
    if p then suffix = first.text:sub(p) end
  end
  display_choice(env, ctx, rest ~= '' and rest or nil, suffix)
  return accepted
end

local function submit_piece(env)
  local f = env.flow
  local index, count = f.index, #f.chosen
  local value = f.chosen[index]
  local last = index == count
  f.phase = last and 'done' or 'sent'
  f.time = os.time()
  env.engine:commit_text(value)
  env.report(f.phase, index, count, value, f.chosen[index+1])
  if last then env.flow = nil end
end

local function start_queue(env, ctx, app, pieces)
  env.flow = {app=app, chosen=pieces, phase='sent', index=1}
  clear_draft(ctx)
  ctx:clear()
  submit_piece(env)
  return accepted
end

local function is_return(code)
  return code == 0xff0d or code == 0xff8d
end

local function pending_key(env, ctx, code, action, keys)
  local f = env.flow
  if action == keys.send then
    if f.phase == 'sent' then
      f.phase, f.index, f.time = 'ready', f.index + 1, os.time()
      env.report('ready', f.index, #f.chosen, f.chosen[f.index])
    end
    return noop
  end
  if action == keys.next then
    if f.phase == 'ready' then submit_piece(env) end
    return accepted
  end
  if code == 32 then return accepted end
  stop_flow(env, ctx)
  return noop
end

local function confirm_key(env, ctx, code, action, keys)
  local f = env.flow
  if action == keys.split or (action == 32 and f.rewritten and auto_enabled(profile(ctx))) then
    return start_queue(env, ctx, f.app, f.chosen)
  end
  if action == keys.next and action ~= keys.commit then return accepted end
  if action == keys.send or action == keys.commit or (code > 32 and code <= 126) then
    local whole = table.concat(f.chosen)
    stop_flow(env, ctx)
    ctx:clear()
    env.engine:commit_text(whole)
    -- Only the real Return key is passed on. Commit never simulates a key.
    if action == keys.send then return rejected end
    if action == keys.commit then return accepted end
    return noop  -- keep typing after the confirmed phrase
  end
  return accepted
end

local function locks_only(mask)
  return mask == 0 or mask == 2 or mask == 16 or mask == 18
end

-- Key releases may arrive after the modifier itself was released. Normalize
-- '!' and '1' to the same physical key, and 'j' and 'J' likewise.
local function quick_base(code)
  return key_id(code, modifiers.Shift) % 65536
end

-- Match the physical number row before KP_0..KP_9 are folded into digits.
local function quick_id(code, mask)
  if locks_only(mask) then
    if (code >= 48 and code <= 57) or (code >= key_codes.F5 and code <= key_codes.F12) then return code end
  elseif locks_only(mask - modifiers.Shift) then
    local digit = quick_base(code)
    if digit >= 48 and digit <= 57 then return digit end
  elseif locks_only(mask - modifiers.Ctrl) or locks_only(mask - modifiers.Alt) then
    if (code >= 48 and code <= 57) or (code >= 65 and code <= 90) or (code >= 97 and code <= 122) then
      return key_id(code, mask)
    end
  end
end

-- Match the two all-chat chords locally. Never rewrite the physical key:
-- the game still needs the Shift bit on both send and reopen.
local function all_chat_key(ctx, f, code, mask)
  if (code ~= 32 and not is_return(code)) or not locks_only(mask - modifiers.Shift) then return false end
  local dict, action = profile(ctx), key_id(code, mask)
  for _, bound in pairs(dict.keys) do
    if action == bound then return false end  -- explicit shortcuts take precedence
  end
  if f and (f.phase == 'sent' or f.phase == 'ready') then return true end
  return code == 32 and auto_enabled(dict) and (not f or f.phase == 'pick' or f.rewritten)
end

local function process_segments(key, env, app)
  local ctx, f = env.engine.context, env.flow
  local enabled = supported(app) and not ctx:get_option('ascii_mode')
  local code, mask = key.keycode, key.modifier
  local game = enabled and app == 'league of legends.exe'
  local id = game and quick_id(code, mask)
  -- A number may be the first key after editing the profile. Never reload
  -- in the middle of a candidate menu or an existing queue.
  if id and not f and not ctx:is_composing() then refresh_profile(env) end
  local quick = id and profile(ctx).quick[id]
  if quick then
    -- Remember selection digits too: a held '1' must not type the shortcut
    -- immediately after choosing candidate 1. Expire a missing key-up.
    local now = os.clock()
    local base = quick_base(code)
    local held = env.quick_down == base and now - env.quick_time < 1.25
    env.quick_down, env.quick_time = base, now
    if ctx:is_composing() then
      quick = nil
    elseif not f then
      if held then return accepted end
      return start_queue(env, ctx, app, quick)
    end
  elseif code < 0xffe1 or code > 0xffee then
    env.quick_down = nil
  end
  if code >= 0xffb0 and code <= 0xffb9 then code = code - 0xffb0 + 48 end
  local all_chat = game and all_chat_key(ctx, f, code, mask)
  if all_chat then mask = 0 end
  local modified = not locks_only(mask)
  if enabled and ctx:is_composing() and (code == 0xff52 or code == 0xff54 or
      code == 0xff55 or code == 0xff56 or code == 45 or code == 61) then
    env.manual_raw = ctx.input
  end
  if f then
    local keys, action = profile(ctx).keys, key_id(code, mask)
    -- Modifier key-down events arrive before a Ctrl/Shift/Alt binding.
    if code >= 0xffe1 and code <= 0xffee then return noop end
    local draft = f.phase == 'pick' or f.phase == 'confirm'
    local age = os.difftime(os.time(), f.time)
    local binding = action == keys.undo or action == keys.commit or action == keys.split or action == keys.next
    if not enabled or f.app ~= app or action == keys.cancel or (modified and not binding and not quick) or age >= 60 or age < 0 or
       (not draft and ctx:is_composing()) then
      stop_flow(env, ctx)
      if draft then ctx:clear() end
      if action == keys.cancel and f.app == app then return accepted end
      return noop
    end
    -- Another quick key must not replace, advance or cancel the pending queue.
    if quick and not draft and not binding then return accepted end
    if not draft then return pending_key(env, ctx, code, action, keys) end
    if action == keys.undo then
      local prev = table.remove(f.history)
      while #f.chosen > prev.before do table.remove(f.chosen) end
      f.rewritten = prev.rewritten
      display_choice(env, ctx, prev.raw, prev.hint)
      return accepted
    end
    if f.phase == 'confirm' then return confirm_key(env, ctx, code, action, keys) end
    if code == 0xff08 or code == 0xff1b or modified then return accepted end
    if is_return(code) or code == 0xff09 then return accepted end
    if code == 48 or (code > 48 + env.page_size and code <= 57) then return accepted end
    if (code >= 97 and code <= 122) or code == 39 then
      -- The user may finish typing the tail after picking an early word.
      -- Undo should keep the added letters, not bring back a stale prediction.
      local letter = string.char(code)
      for _, old in ipairs(f.history) do
        old.raw, old.hint = old.raw .. letter, nil
      end
      display_choice(env, ctx, f.raw .. letter)
      return accepted
    end
  end
  if modified or not ctx:is_composing() then return noop end
  if not enabled and not (ctx.input:match('^[A-Z]+$') and profile(ctx).words[ctx.input]) then return noop end
  if code == 32 and enabled and not ctx.composition:empty() then
    local seg = ctx.composition:back()
    local queue = seg and space_plan(env, ctx, seg)
    if queue then return start_queue(env, ctx, app, queue) end
  end
  if all_chat then return noop end  -- no advertised rewrite: keep native Shift+Space
  if code == 32 or (code >= 49 and code <= 48 + env.page_size) then return take_choice(env, ctx, app, code) end
  if f and code ~= 0xff52 and code ~= 0xff54 and code ~= 0xff55 and code ~= 0xff56 and
      code ~= 45 and code ~= 61 then
    stop_flow(env, ctx)
    ctx:clear()
  end
  return noop
end
