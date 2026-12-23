// Guide the real editor and its local chat renderer. This window has no profile store.
'use strict';
function createTutorial({shell, start, selectRange, showCandidates, hit, close}) {
  const example = [['你', '家', '里人', '身体健康'], ['你', '+', '里人', '身体健康']];
  const spelling = 'nijialirenshentijiankang';
  const guide = document.getElementById('tutorial-template').content.firstElementChild.cloneNode(true);
  shell.append(guide);
  guide.querySelector('.guide-actions').before(shell.querySelector('.lib-editor'));
  const q = s => guide.querySelector(s), all = s => Array.from(guide.querySelectorAll(s));
  const from = q('[data-from]'), to = q('[data-to]'), expand = q('[data-expand]');
  const follow = q('[data-follow]'), save = q('.save'), chat = q('.chat input');
  q('.cuts').inert = true;
  const task = q('.guide-task'), helper = q('[data-fill]'), finish = q('.guide-actions');
  let phase = '', expected = '', typed = '';
  const atChat = () => guide.dataset.mode === 'chat';

  function step(mode) {
    if (guide.dataset.mode === mode) return;
    guide.dataset.mode = mode;
    const index = mode === 'intro' ? 0 : mode === 'chat' ? 2 : 1;
    all('.guide-steps li').forEach((li, i) => {
      li.classList.toggle('current', i === index);
      if (i === index) li.setAttribute('aria-current', 'step');
      else li.removeAttribute('aria-current');
    });
    task.hidden = index === 0;
    q('.guide-intro').hidden = index !== 0;
    q('.guide-example').hidden = mode !== 'text';
    window.scrollTo(0, 0);
  }

  function instruct(title, note, action, handler) {
    q('.guide-instruction h2').textContent = title;
    q('.guide-note').textContent = note;
    helper.hidden = !action;
    helper.onclick = handler || null;
    if (action) helper.textContent = action;
  }

  function focusTarget(el) {
    el.classList.add('guide-target');
  }
  function clearTargets() {
    all('.guide-target,.guide-source').forEach(el => el.classList.remove('guide-target','guide-source'));
  }
  function fillText() {
    from.value = example[0].join('');
    to.value = example[1].join('');
    to.dispatchEvent(new Event('input', { bubbles: true }));
    expand.focus();
  }
  function guideEntry(editing, cols, parts) {
    if (atChat()) return;
    clearTargets();
    save.disabled = true;
    if (editing) {
      step('text');
      const missing = [from, to].find((el, i) => el.value.trim() !== example[i].join(''));
      expand.disabled = !!missing;
      q('.meta-bottom small').textContent = '这里是练习词库，不会修改你的个人词条。';
      focusTarget(missing || expand);
      instruct(missing ? '照着示例填写原词和替写' : '点击「配对、分段与试打」',
        missing ? '把「家」换成半角加号 +，可以按 Shift 和 = 输入。' : '接下来把替写分成四段。',
        missing ? '填入示例' : '', fillText);
      q('[data-py]').value = spelling;
      return;
    }
    step('grid');
    follow.disabled = true;
    const rows = all('.adjust > div');
    const sizes = rows.map((row, side) => {
      const count = cols.filter(col => col[side] !== null).length;
      row.querySelector('[data-add]').disabled = count >= 4;
      row.querySelector('[data-less]').disabled = count <= 1;
      return count;
    });
    const short = sizes.findIndex(n => n < 4);
    if (short >= 0) {
      focusTarget(rows[short].querySelector('[data-add]'));
      instruct('点 ＋ 把两排都加到 4 格', '上排放原词，下排放替写。每一列对应一段。');
      return;
    }
    for (const [row, words] of example.entries()) {
      const col = words.findIndex((text, i) => cols[i][row] !== text);
      if (col < 0) continue;
      const word = words[col], lo = words.slice(0, col).join('').length, hi = lo + word.length - 1;
      all('.letters')[row].querySelectorAll('button').forEach((el,i) => {
        el.classList.toggle('guide-source', i >= lo && i <= hi);
      });
      const cell = q('.cell[data-row="'+row+'"][data-col="'+col+'"]');
      focusTarget(cell);
      const goal = '第 ' + (col + 1) + ' 个' + (row ? '红格' : '绿格');
      instruct('把「' + word + '」拖入' + goal,
        word.length > 1 ? '横向选中这几个字，按住鼠标向下拖。也可以先点「选中这段」，再点亮起的格子。' :
          '按住亮起的字向下拖，或依次点击这个字和目标格。', word.length > 1 ? '选中这段' : '',
        () => { selectRange(row, lo, hi); cell.querySelector('.target').focus(); });
      return;
    }
    follow.disabled = false;
    const ready = parts.join('|') === example[1].join('|');
    save.disabled = !ready;
    focusTarget(ready ? save : follow);
    instruct(ready ? '点击「保存」，去模拟对局试一试' : '点击「按红格切分」',
      ready ? '本次只保存到练习词库，关掉教程后自动清除。' : '每个红格里的文字会作为一段上屏。');
  }

  // Before selection, use a local spelling buffer so the system IME never sends
  // composition keys to a real game. Afterwards the normal trial state machine
  // handles the actual candidate, segment boundaries and manually sent messages.
  function practice() {
    clearTargets();
    step('chat');
    phase = 'start';
    expected = 'Enter';
    typed = '';
    finish.hidden = true;
    q('[data-skip]').hidden = false;
    q('.sent').replaceChildren();
    const plan = document.createElement('div');
    plan.className = 'guide-plan';
    plan.textContent = example[1].join(' ｜ ');
    q('.screen').replaceChildren(plan);
    q('[data-replay]').hidden = false;
    q('.keys').hidden = false;
    q('.chat').hidden = false;
    q('.chat').classList.add('closed');
    q('.arena h3').textContent = '模拟对局聊天';
    chat.readOnly = true;
    chat.value = '';
    chat.placeholder = '按 Enter 打开聊天框';
    instruct('按 Enter 打开聊天框', '刚才保存的词条只在这里练习，不会发送到游戏。');
    configureKeys();
    chat.focus({preventScroll:true});
  }
  function configureKeys() {
    const options = phase === 'menu' ? ['1','2','3'] : ['Tab','Space','Enter'];
    all('.keys button').forEach((b,i) => {
      const k = options[i];
      b.dataset.key = k;
      b.querySelector('kbd').textContent = k === 'Space' ? '空格' : k;
      b.disabled = k !== expected;
      b.classList.toggle('suggest', !b.disabled);
      b.querySelector('small').textContent = phase === 'menu' ? ['原句','短词','选择替写'][i] :
        ['填入首段','填入下一段',phase === 'piece' ? '发送本段' : '打开聊天'][i];
      b.onclick = () => { if (expected === k) act(k); };
    });
    all('.zone').forEach(b => b.disabled = phase === 'menu' ?
      b.getAttribute('aria-label') !== '选择' + example[1].join('') : b.getAttribute('aria-label') !== '分段上屏');
  }
  function enterSpelling(value) {
    typed = value;
    chat.value = value;
    if (typed === spelling) {
      showCandidates();
      return;
    }
    chat.placeholder = spelling;
    const matches = spelling.startsWith(value);
    instruct(matches ? '输入拼音  ' + spelling : '检查刚才输入的拼音',
      matches ? '试着打出「你家里人身体健康」，也可以一键填入。' : '用退格键修改，或点「填入拼音」重新填写。',
      '填入拼音', () => enterSpelling(spelling));
    chat.focus({preventScroll:true});
  }
  function act(key) {
    if (phase === 'start') {
      phase = 'spelling';
      expected = '';
      q('.chat').classList.remove('closed');
      q('.keys').hidden = true;
      enterSpelling('');
    } else hit(key);
  }
  function promptChat(next, index, parts) {
    phase = next;
    chat.readOnly = true;
    q('.keys').hidden = false;
    const current = parts[index];
    const prompts = {
      menu: ['3', '按 3 选择「' + example[1].join('') + '」', '选择标有「整句替写」的候选项。'],
      confirm: ['Tab', '按 Tab 填入第一段「你」', '选好替写后，先按 Tab 开始分段。'],
      piece: ['Enter', '按 Enter 发送「' + current + '」', '第 ' + (index + 1) + ' 段，共 ' + parts.length + ' 段。'],
      closed: ['Enter', '再按 Enter 打开聊天框', '接下来要发送「' + current + '」。'],
      opened: ['Space', '按空格填入「' + current + '」', '不用重新输入拼音。']
    };
    if (phase === 'complete') {
      expected = '';
      instruct('恭喜，你已经学会使用马头输入法！', 'Tab 开始分段。之后每一段都用 Enter 打开聊天、空格填入、Enter 发送。');
      q('.chat').hidden = q('.keys').hidden = q('[data-skip]').hidden = true;
      q('[data-replay]').hidden = true;
      finish.hidden = false;
      const horse = new Image();
      horse.src = 'https://matou.invalid/laugh.png';
      horse.alt = '笑着的马头';
      horse.className = 'guide-laugh';
      q('.screen').replaceChildren(horse);
      return;
    }
    const [key, title, note] = prompts[phase];
    expected = key;
    instruct(title, note);
    configureKeys();
  }
  document.addEventListener('keydown', e => {
    if (e.isComposing || e.ctrlKey || e.altKey || e.metaKey) return;
    if (e.key === 'Escape') { e.preventDefault(); close(); return; }
    if (!atChat() || phase === 'complete') return;
    if (e.target.closest?.('button') && ['Enter',' '].includes(e.key)) return;
    const k = e.key === ' ' ? 'Space' : e.key;
    if (k === 'Tab' && (expected !== 'Tab' || e.shiftKey)) return;
    if (phase === 'spelling' && (/^[a-z]$/i.test(k) || k === 'Backspace')) {
      e.preventDefault();
      enterSpelling(k === 'Backspace' ? typed.slice(0,-1) : (typed+k.toLowerCase()).slice(0,48));
    } else if (['Enter','Space','Tab','Backspace','ArrowUp','ArrowDown'].includes(k) || /^[1-6]$/.test(k)) {
      e.preventDefault();
      e.stopImmediatePropagation();
      if (!e.repeat && k === expected) act(k);
    }
  }, true);
  q('[data-begin]').onclick = start;
  q('[data-skip]').onclick = q('[data-finish]').onclick = close;
  q('[data-restart]').onclick = q('[data-replay]').onclick = practice;
  step('intro');
  q('[data-begin]').focus({preventScroll:true});
  return { guideEntry, practice, promptChat, get chatting() {return atChat();}, accepts: k => atChat() && expected === k };
}
