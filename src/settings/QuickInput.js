// Work on one independent binding at a time. Picking a phrase copies its
// current wording and cuts; later changes in either editor stay local.
'use strict';
function createQuickInput({ home, getProfile, leave, updateForm, persist, info,
  letters, missingList, keyName, displayKey, mk, btn, small }) {
  const find = name => home.querySelector('.quick-' + name);
  const page = find('page'), list = find('list'), text = find('text'), library = find('library');
  const change = find('change'), recorder = find('record'), error = find('error');
  const apply = find('save'), remove = find('remove'), issue = find('issue');
  const fire = find('fire'), enter = find('enter'), next = find('next'), arena = find('arena');
  const idle = '试打仅在本页模拟，不会发送到游戏。';
  const fresh = () => Array.from({length: 6}, (_, i) => ({ key: String(i + 1), text: '', cuts: [] }));
  let saved, active = 0, draft, pieces, choices;
  let allChat = true, phase, step, messages, timer;

  function open() {
    const profile = getProfile();
    saved = profile.quick ?? fresh();
    choices = [];
    library.options.length = 1;
    const protectedWords = new Set(profile.records.filter(r => r.protected).map(r => r.word));
    const groups = new Map(profile.groups.map(g => [g.id, g.name]));
    function offer(label, value, cuts) {
      library.add(new Option(label, String(choices.length)));
      choices.push({text: value, cuts});
    }
    for (const r of profile.records) {
      const prefix = groups.get(r.group) + ' · ' + r.word;
      offer(prefix + '（原词）', r.word, []);
      if (protectedWords.has(r.word)) continue;
      for (const item of r.items) {
        const cuts = item.enabled ? item.cuts : [];
        const label = split(item.text, cuts).join('｜');
        offer(prefix + ' → ' + label, item.text, cuts);
      }
    }
    library.disabled = !choices.length;
    library.options[0].textContent = choices.length ? '从词库选取' : '词库暂无内容';
    choose(active);
  }

  function choose(index) {
    active = index;
    const slot = saved[index];
    draft = {...slot, cuts: slot.cuts.slice()};
    text.value = slot.text;
    listen(false);
    refresh();
  }

  function drawList() {
    find('count').textContent = saved.filter(s => s.text).length + ' / 6 已绑定';
    list.replaceChildren(...saved.map((slot, i) => {
      const current = active === i;
      const value = current ? draft : slot;
      const b = btn('', () => {
        if (i !== active) leave(() => choose(i));
      }, 'quick-slot', value.key + ' ' + (value.text || '未绑定'));
      b.classList.toggle('empty', !value.text);
      b.setAttribute('aria-pressed', String(current));
      const desc = mk('span');
      desc.append(mk('strong', '', value.text || '未绑定'));
      if (value.text) desc.append(small(value.cuts.length ? (value.cuts.length + 1) + ' 段' : '整句'));
      b.append(mk('kbd', '', value.key), desc);
      b.title = b.getAttribute('aria-label');
      return b;
    }));
  }

  function split(value, cuts) {
    if (!value) return [];
    const chars = letters(value);
    return [...cuts, chars.length].map((end, i) => chars.slice(i ? cuts[i - 1] : 0, end).join(''));
  }

  function drawCuts() {
    const chars = letters(draft.text), area = find('cuts');
    area.replaceChildren();
    if (!chars.length) area.append(small('填写内容后，点击字间的圆点分段。'));
    chars.forEach((c, i) => {
      const pair = mk('span', 'quick-pair');
      pair.append(mk('span', 'quick-glyph', c === ' ' ? '␣' : c));
      if (i + 1 < chars.length) {
        const cut = i + 1, on = draft.cuts.includes(cut);
        const b = btn('', () => {
          draft.cuts = on ? draft.cuts.filter(n => n !== cut) : [...draft.cuts, cut].sort((a,b) => a-b);
          refresh();
          area.querySelectorAll('button')[i].focus({preventScroll:true});
        }, 'quick-cut', '第' + cut + '个字后' + (on ? '合并' : '分段'));
        b.setAttribute('aria-pressed', String(on));
        pair.append(b);
      }
      area.append(pair);
    });
    find('each').disabled = chars.length < 2 || chars.length === pieces.length;
    find('whole').disabled = pieces.length < 2;
  }

  function keyConflict(key) {
    if (saved.some((s, i) => i !== active && s.key === key)) return key + ' 已在其他位置使用，请换一个键。';
    if (getProfile().keys.includes(key)) return key + ' 已用于分段操作，请换一个键。';
    return '';
  }

  function refresh() {
    disarm();
    const prev = saved[active];
    const changed = draft.key !== prev.key || draft.text !== prev.text || draft.cuts.join() !== prev.cuts.join();
    pieces = split(draft.text, draft.cuts);
    const bad = missingList(draft.text);
    const problem = keyConflict(draft.key) || (bad.length ? '对局字体缺少「' + bad.join('、') + '」，请更换文字。' :
      pieces.some(p => !p.trim()) ? '分段不能只包含空白，请先合并。' : '');
    issue.hidden = !problem;
    issue.textContent = problem;
    text.setAttribute('aria-invalid', String(!!bad.length));
    apply.disabled = !!problem || !changed || (!draft.text && !!prev.text);
    remove.disabled = !prev.text;
    find('key').textContent = draft.key;
    drawList();
    drawCuts();
    restart();
    updateForm(changed);
    if (!changed) info(idle);
    else if (!draft.text && prev.text) info('要取消已有内容，请点「解除绑定」。');
  }

  function save(after) {
    if (apply.disabled) return;
    store(draft, '已保存', after);
  }
  apply.onclick = () => save();
  function store(slot, message, after) {
    const quick = saved.slice();
    quick[active] = slot;
    persist({quick}, () => {
      saved = quick;
      choose(active);
      info('✓ ' + message + ' · ' + slot.key, true);
      if (after) after();
    });
  }

  function disarm() {
    clearTimeout(timer);
    remove.classList.remove('confirm-delete');
    remove.textContent = '解除绑定';
  }
  remove.onclick = () => {
    if (remove.classList.contains('confirm-delete')) {
      disarm();
      store({key: saved[active].key, text: '', cuts: []}, '已解除绑定');
      return;
    }
    remove.classList.add('confirm-delete');
    remove.textContent = '确认解除？';
    timer = setTimeout(disarm, 5000);
  };
  remove.onblur = disarm;
  remove.onkeydown = e => {
    if (e.key === 'Escape') disarm();
    if (e.repeat && (e.key === 'Enter' || e.key === ' ')) e.preventDefault();
  };

  text.oninput = () => {
    if (draft.text === text.value) return;
    draft.text = text.value;
    draft.cuts = [];
    refresh();
  };
  library.onchange = () => {
    const item = choices[library.selectedIndex - 1];
    if (!item) return;
    text.value = draft.text = item.text;
    draft.cuts = item.cuts.slice();
    library.selectedIndex = 0;
    refresh();
    info('已复制文字和分段，保存绑定不会改动原词库。');
  };
  find('each').onclick = () => {
    draft.cuts = letters(draft.text).slice(1).map((_, i) => i+1);
    refresh();
  };
  find('whole').onclick = () => { draft.cuts = []; refresh(); };

  function listen(on) {
    recorder.hidden = !on;
    change.setAttribute('aria-expanded', String(on));
    change.textContent = on ? '取消改键' : '改键';
    error.textContent = '';
    if (on) change.focus();
  }
  function bind(key) {
    if (!/^(?:[0-9]|F(?:[5-9]|1[0-2])|(?:Ctrl|Alt)\+[A-Z0-9])$/.test(key)) {
      error.textContent = '请换用单个主键盘数字、F5～F12 或 Ctrl / Alt 组合键。';
      return;
    }
    error.textContent = keyConflict(key);
    if (error.textContent) return;
    draft.key = key;
    listen(false);
    refresh();
  }
  change.onclick = () => listen(recorder.hidden);
  change.onblur = e => { if (!recorder.contains(e.relatedTarget)) listen(false); };
  find('stop').onclick = () => listen(false);
  recorder.onfocusout = e => {
    if (e.relatedTarget !== change && !recorder.contains(e.relatedTarget)) listen(false);
  };
  change.onkeydown = e => {
    if (recorder.hidden || e.key === 'Tab') return;
    e.preventDefault();
    e.stopPropagation();
    if (e.key === 'Escape') return listen(false);
    if (e.repeat || e.isComposing || e.metaKey || ['Shift','Control','Alt'].includes(e.key)) return;
    bind(e.code.startsWith('Numpad') ? '' : keyName(e));
  };
  for (const k of ['1','2','3','4','5','6','7','8','9','0','F6','F7','Ctrl+1','Alt+2']) {
    const preset = btn(k, () => bind(k));
    preset.onmousedown = e => e.preventDefault();
    find('presets').append(preset);
  }

  // The local simulator never sends keystrokes to the host or game.
  function restart() {
    phase = 'open';
    step = 0;
    messages = [];
    drawTrial();
  }
  function drawTrial() {
    const hasText = pieces.length > 0 && issue.hidden;
    const done = phase === 'done', closed = phase === 'closed', filled = phase === 'filled';
    const channel = allChat ? '所有人' : '队伍', send = allChat ? 'Shift + Enter' : 'Enter';
    const take = displayKey(getProfile().keys[5]);
    const order = find('order'), log = find('history'), output = find('output');
    order.replaceChildren(small('上屏顺序'));
    if (!pieces.length) order.append(small('—'));
    pieces.forEach((p, i) => {
      if (i) order.append(mk('span', 'quick-arrow', '→'));
      order.append(mk('span', 'quick-piece' + (i === step ? ' live' : ''), p));
    });
    find('team').setAttribute('aria-pressed', String(!allChat));
    find('all').setAttribute('aria-pressed', String(allChat));
    log.replaceChildren();
    if (!messages.length) log.append(small(hasText ? send + ' 已打开' + channel + '聊天' : '填写内容后即可模拟试打'));
    if (messages.length > 2) log.append(small('已发送 ' + messages.length + ' 段'));
    for (const m of messages.slice(-2)) {
      const line = mk('div');
      line.append(mk('span', '', '[' + m.channel + '] 我  '), document.createTextNode(m.text));
      log.append(line);
    }
    find('channel').textContent = done ? '已完成' : closed ? '聊天已关闭' : channel;
    output.textContent = !hasText ? '暂无可试打内容' : done ? '已模拟发送 ' + step + ' 段' :
      closed ? '按 ' + send + ' 重新打开聊天' : filled ? pieces[step] :
      phase === 'ready' ? '按 ' + take + ' 填入第 ' + (step + 1) + ' 段' :
      '按 ' + draft.key + (pieces.length === 1 ? ' 填入整句' : ' 填入第一段');
    output.classList.toggle('placeholder', !filled);
    function action(b, key, label, enabled) {
      b.replaceChildren(mk('kbd', '', key), mk('span', '', label));
      b.disabled = !enabled || !hasText;
      b.classList.toggle('next', !b.disabled);
    }
    action(fire, draft.key, done ? '再试一次' : pieces.length === 1 ? '填整句' : '填首段', phase === 'open' || done);
    action(enter, send, closed ? '打开聊天' : '发送', closed || filled);
    action(next, take, '下一段', phase === 'ready');
  }
  function simulate(b) {
    if (b.disabled) return;
    if (b === fire || b === next) {
      if (phase === 'done') restart();
      phase = 'filled';
    } else if (phase === 'closed') phase = 'ready';
    else {
      messages.push({channel: allChat ? '所有人' : '队伍', text: pieces[step++]});
      phase = step === pieces.length ? 'done' : 'closed';
    }
    drawTrial();
    arena.focus({preventScroll:true});
  }
  arena.tabIndex = 0;
  arena.setAttribute('aria-label', '按当前触发键进行本地试打');
  for (const b of [fire, enter, next]) b.onclick = () => simulate(b);
  find('again').onclick = () => { restart(); arena.focus({preventScroll:true}); };
  find('team').onclick = () => { allChat = false; drawTrial(); };
  find('all').onclick = () => { allChat = true; drawTrial(); };
  home.addEventListener('keydown', e => {
    if (page.hidden || home.hidden || e.isComposing || e.metaKey || !recorder.hidden ||
        (!page.contains(e.target) && e.target.dataset.page !== 'quick') || e.target === text || e.target === library ||
        /^Numpad[0-9]$/.test(e.code)) return;
    const k = keyName(e), keys = getProfile().keys;
    const start = phase === 'open' || phase === 'done';
    const shifted = e.shiftKey && !e.ctrlKey && !e.altKey;
    let action;
    if (start) {
      const shortcut = shifted && /^Digit[0-9]$/.test(e.code) ? e.code.slice(-1) : k;
      if (shortcut === draft.key) action = fire;
      else {
        const index = saved.findIndex((s, i) => i !== active && s.text && s.key === shortcut);
        if (index < 0) return;
        e.preventDefault();
        if (!e.repeat) leave(() => { choose(index); simulate(fire); });
        return;
      }
    }
    else if (!start && k === keys[4]) { e.preventDefault(); restart(); return; }
    else if (!start && (k === 'Enter' || k === 'Shift+Enter')) action = enter;
    else if (!start && (k === keys[5] || (k === 'Shift+Space' && keys[5] === 'Space'))) action = next;
    if (action) {
      e.preventDefault();
      if (!e.repeat) simulate(action);
    }
  });
  return { open, save, canSave: () => !apply.disabled };
}
