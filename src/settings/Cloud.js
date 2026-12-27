// The host keeps the current result set, performs local merges and validates
// uploads. Only the selected IDs are needed for a local import preview.
'use strict';
function createCloudLibrary({ home, bridge, mk, div, btn, small, commitSquare }) {
  const find = name => home.querySelector('.cloud-' + name);
  const dialog = find('dialog'), reader = find('reader'), status = find('status');
  const query = find('query'), group = find('group'), word = find('word'), confirm = find('confirm');
  const target = find('target'), newName = find('name'), all = find('all'), batch = find('batch');
  const prev = find('prev'), next = find('next'), pager = find('pager'), caption = find('caption');
  const hot = find('hot'), latest = find('new');
  const hint = '每个方案含完整原词及对应替写。导入前会检查重复和冲突。';
  const privacy = '所选方案将立即公开，不含本地词库名。请勿上传个人信息。';
  let sequence = 0, active, lastGroup, selection, localGroups, localRecords;
  let sort, entries = [], firstIndex = 1;

  function icon(upload) {
    const ns = 'http://www.w3.org/2000/svg';
    const svg = document.createElementNS(ns, 'svg'), path = document.createElementNS(ns, 'path');
    svg.setAttribute('viewBox', '0 0 32 28');
    svg.setAttribute('aria-hidden', 'true');
    path.setAttribute('d', upload
      ? 'M10 22H7a6 6 0 0 1-1-11.9A10 10 0 0 1 25 9a6.5 6.5 0 0 1 0 13h-3M16 26V11m-5 5 5-5 5 5'
      : 'M8 21H7a6 6 0 0 1-1-11.9A10 10 0 0 1 25 8a6.5 6.5 0 1 1 0 13h-1M8 14q4-1.5 8 1 4-2.5 8-1v11q-4-1.5-8 1-4-2.5-8-1zM16 15v11');
    svg.append(path);
    return svg;
  }

  function buttons(open) {
    const area = div('cloud-actions');
    for (const upload of [true, false]) {
      const button = btn(upload ? '上传' : '词条广场', () => open(upload),
        upload ? 'cloud-upload' : 'cloud-open');
      button.prepend(icon(upload));
      button.setAttribute('aria-haspopup', 'dialog');
      button.setAttribute('aria-controls', dialog.id);
      button.title = upload ? '选择要公开分享的词条或整本词库' : '浏览并导入公开词条';
      area.append(button);
    }
    return area;
  }

  function notice(message, kind = '') {
    status.textContent = message;
    status.dataset.kind = kind;
  }

  function lock(value) {
    dialog.setAttribute('aria-busy', String(value));
    for (const area of [find('picker'), find('toolbar'), find('sort'), find('searchbar'), reader, pager])
      area.inert = value;
    if (!confirm.hidden) confirm.disabled = value;
  }

  function send(type, fields, message, done, fail = null) {
    if (!dialog.open || active) return;
    const requestId = 'cloud-' + (++sequence);
    active = { requestId, type, done, fail };
    notice(message);
    lock(true);
    try {
      bridge.postMessage({ type, requestId, ...fields });
    } catch {
      receive({ action: type, requestId, error: '请求未能发送，请稍后重试。' });
    }
  }

  function receive({ requestId, action, data, error }) {
    if (!dialog.open || !active || active.requestId !== requestId || active.type !== action) return;
    const { done, fail } = active;
    active = null;
    lock(false);
    if (error) {
      notice(error, 'error');
      fail?.();
    } else {
      done(data);
    }
  }

  function blank(message, retry) {
    const empty = div('cloud-blank');
    empty.append(icon(false), div('', message));
    if (retry) empty.append(btn('重试', retry, 'cloud-retry'));
    reader.replaceChildren(empty);
  }

  function pageControls(page, more, turn, total) {
    pager.hidden = !more && page === 1 && total != null;
    prev.disabled = page <= 1;
    next.disabled = !more;
    prev.onclick = () => turn(page - 1);
    next.onclick = () => turn(page + 1);
    find('page').textContent = total ? page + ' / ' + total : '第 ' + page + ' 页';
  }

  function load(page, keyword, order) {
    if (active) return;
    sort = order;
    hot.setAttribute('aria-pressed', String(sort === 'hot'));
    latest.setAttribute('aria-pressed', String(sort === 'new'));
    entries = [];
    pager.hidden = true;
    blank('正在读取词条广场…');
    checked();
    send('cloudList', { page, query: keyword, sort }, '正在获取词条…', data => {
      pageControls(page, data.hasMore, p => load(p, keyword, sort));
      entries = data.items;
      if (!entries.length) {
        blank(keyword ? '没有找到匹配的词条，换个关键词试试。' : '这里还没有公开词条。');
        notice('可在本地词库页点「上传」分享词条。');
        return;
      }
      firstIndex = (page - 1) * 10 + 1;
      reader.replaceChildren(...entries.map((r, i) => card(r, firstIndex + i)));
      reader.scrollTop = 0;
      checked();
      notice(hint);
    }, () => blank('未能读取词条广场', () => load(page, keyword, sort)));
  }

  function checked() {
    const count = reader.querySelectorAll('.cloud-check:checked').length;
    all.disabled = !entries.length;
    all.checked = count > 0 && count === entries.length;
    all.indeterminate = count > 0 && !all.checked;
    batch.disabled = !count;
    batch.textContent = count ? '导入所选（' + count + '）' : '导入所选';
  }

  all.onchange = () => {
    for (const box of reader.querySelectorAll('.cloud-check')) box.checked = all.checked;
    checked();
  };
  batch.onclick = () => {
    const ids = [...reader.querySelectorAll('.cloud-check:checked')].map(box => box.value);
    if (ids.length) preview(ids);
  };

  function preview(ids) {
    const groupId = +target.value, name = groupId ? '' : newName.value.trim();
    if (!groupId && (!name || name === '全部词库')) {
      newName.focus();
      return notice('请填写有效的新词库名称。', 'error');
    }
    send('cloudPreview', { ids, groupId, newName: name }, '正在检查重复和冲突…', plan => {
      notice(hint);
      const review = mk('dialog', 'lib-transfer cloud-preview');
      const title = mk('h3', '', '导入预览');
      title.id = 'cloud-preview-title';
      review.setAttribute('aria-labelledby', title.id);
      const body = div('transfer-body'), counts = div('transfer-counts'), rows = div('transfer-list');
      for (const [text, count] of [['已选方案', ids.length], ['新增', plan.ids.length], ['重复跳过', plan.duplicates]]) {
        const counter = div('');
        counter.append(small(text), mk('strong', '', count));
        counts.append(counter);
      }
      body.append(counts);
      if (plan.ids.length)
        body.append(div('cloud-plan-name', (groupId ? '目标词库' : '新建并导入到') + '「' + plan.name + '」'));
      else
        body.append(div('', '全部重复，未修改本机词库。'));
      for (const [i, entry] of entries.entries()) {
        if (!ids.includes(entry.id)) continue;
        const row = div('lib-row'), text = div('cloud-plan-entry');
        text.append(mk('span', '', entry.word));
        if (entry.items.length) text.append(mk('span', '', ' → ' + entry.items[0].text));
        const item = entry.items[0];
        const detail = [entry.py, entry.protected ? '保护词' : '', item?.cuts.length ?
          (item.enabled ? '分段' : '已存分隔') + ' · ' + parts(item).join('│') : ''].filter(Boolean);
        if (detail.length) text.append(mk('small', 'cloud-plan-detail', detail.join('　')));
        row.append(small(String(firstIndex + i).padStart(2, '0')), text, small(plan.ids.includes(entry.id) ? '新增' : '重复跳过'));
        rows.append(row);
      }
      body.append(rows);
      if (plan.conflicts) {
        const destinations = plan.extraNames.map(name => '「' + name + '」').join('、');
        body.append(div('transfer-warning', '其中 ' + plan.conflicts + ' 个方案与已有内容冲突，将另存到' +
          destinations + '，保留原有设置。'));
      }
      if (plan.hasProtected)
        body.append(div('transfer-warning', '含保护词。导入后，所有词库中的这些原词都将保留原文。'));
      const actions = div('lib-inline');
      const cancel = btn(plan.ids.length ? '取消' : '关闭', () => review.close());
      actions.append(cancel);
      if (plan.ids.length) {
        actions.append(btn('确认导入', () => {
          if (!review.open) return;
          review.close();
          dialog.close();
          commitSquare(plan);
        }, 'gold-btn'));
      }
      review.append(title, body, actions);
      review.onclose = () => review.remove();
      home.append(review);
      review.showModal();
      cancel.focus();
    });
  }

  function card(record, index) {
    const entry = mk('article', 'cloud-entry'), head = div('cloud-entry-head');
    if (record.id) {
      entry.dataset.id = record.id;
      const check = mk('input', 'cloud-check');
      check.type = 'checkbox';
      check.value = record.id;
      check.setAttribute('aria-label', '选择方案 ' + index + '「' + record.word + '」');
      check.onchange = checked;
      head.append(check);
    }
    head.append(mk('span', 'cloud-index', String(index).padStart(2, '0')),
      mk('span', 'cloud-py', '拼音 · ' + (record.py || '未设置')));
    if (record.protected) head.append(mk('span', 'cloud-badge', '保护词'));
    if (record.id) {
      head.append(mk('small', 'cloud-date', record.createdAt.slice(0, 10)),
        mk('span', 'cloud-imports', '已导入 ' + record.imports + ' 次'),
        btn('导入', () => preview([record.id]), 'cloud-import', '导入方案 ' + index + '「' + record.word + '」'));
    }
    entry.append(head, choice(record));
    return entry;
  }

  function parts(item) {
    const starts = [0, ...item.cuts];
    return starts.map((start, i) => item.text.slice(start, starts[i + 1]));
  }

  function choice(record) {
    const item = record.items[0];
    const block = div('cloud-choice');
    const words = div('cloud-words');
    const original = div('cloud-green');
    original.append(small('原词'), mk('strong', '', record.word));
    const rewrite = div('cloud-red');
    rewrite.append(small('替写词'), mk('strong', '', item ? item.text : '无'));
    words.append(original, rewrite);
    block.append(words);
    if (!item) {
      block.append(small(record.protected ? '保护词保留原文，对所有词库生效。' : '仅收录原词。'));
      return block;
    }
    if (item.grid?.length) {
      const grid = div('cloud-grid');
      item.grid.forEach((pair, i) => {
        const col = div('cloud-column');
        for (const side of [0, 1]) {
          const cell = div(side ? 'cloud-red' : 'cloud-green');
          if (pair[side] === null) cell.classList.add('cloud-absent');
          else {
            cell.append(small(i + 1), mk('span', '', pair[side] || '—'));
            if (!pair[side]) cell.classList.add('cloud-unpaired');
          }
          col.append(cell);
        }
        grid.append(col);
      });
      block.append(grid);
    }
    const row = div('cloud-segments'), cuts = div('cloud-cuts');
    const active = !record.protected && item.enabled;
    const labelText = record.protected ? '保护中 · 不替写' :
      !item.enabled ? '分段已关闭' : item.cuts.length ? item.cuts.length + 1 + ' 段上屏' : '整句上屏';
    row.append(small(labelText));
    if (item.cuts.length) {
      for (const part of parts(item)) {
        if (cuts.childElementCount) cuts.append(mk('i', '', '│'));
        cuts.append(mk('span', '', part));
      }
      if (!active) {
        row.classList.add('cloud-inactive');
        row.append(small('已存分隔'));
      }
      row.append(cuts);
    }
    block.append(row);
    return block;
  }

  function chooseGroup(selected) {
    const rows = localRecords.filter(r => r.group === +group.value);
    word.replaceChildren(new Option('整本词库（' + rows.length + ' 个原词）', 'all'));
    rows.forEach((r, i) => word.add(new Option('单条 · ' + r.word, i)));
    word.disabled = !rows.length;
    word.value = rows.length ? String(Math.max(0, rows.indexOf(selected))) : 'all';
    chooseWord();
  }

  function chooseWord() {
    const name = localGroups.find(g => g.id === +group.value).name;
    const rows = localRecords.filter(r => r.group === +group.value);
    const records = word.value === 'all' ? rows : [rows[+word.value]];
    selection = { name, records };
    if (!records.length) {
      caption.hidden = pager.hidden = true;
      blank('这个词库还没有词条。');
      notice('请先添加词条或选择其他词库。');
      confirm.textContent = '确认公开上传';
      confirm.disabled = true;
      return;
    }
    // Display the exact unit published in the square. Never expand the grid,
    // cuts or paired substrings into more records. The host receives only the
    // original selected records, as its local confirmation snapshot.
    const plans = records.flatMap(r => (r.items.length ? r.items : [null]).map(item => ({
      word: r.word, py: r.py, protected: r.protected, items: item ? [item] : []
    })));
    const size = 5;
    const draw = page => {
      const start = (page - 1) * size;
      reader.replaceChildren(...plans.slice(start, start + size).map((p, i) => card(p, start + i + 1)));
      reader.scrollTop = 0;
      pageControls(page, start + size < plans.length, draw, Math.ceil(plans.length / size));
    };
    draw(1);
    caption.hidden = false;
    caption.replaceChildren(mk('strong', '', '上传预览'), small(records.length + ' 个原词 · ' + plans.length + ' 个完整方案'));
    const scope = word.value === 'all'
      ? '整库包含已独立保存的短词。每种替写连同完整原词发布，红绿格和分段不会拆成词条。'
      : '只上传此原词的完整方案。每种替写单独发布，红绿格和分段不会拆成词条。';
    caption.append(small(scope));
    confirm.textContent = '确认公开上传 ' + plans.length + ' 个方案';
    const tooMany = records.length > 2000 || records.some(r => r.items.length > 32);
    confirm.disabled = tooMany;
    if (tooMany) notice('一次最多上传 2000 个原词，每个原词最多 32 种替写。请缩小上传范围。', 'error');
    else notice(privacy);
  }

  confirm.onclick = () => {
    const fields = { groupId: +group.value, selection };
    if (word.value !== 'all') fields.word = selection.records[0].word;
    send('cloudUpload', fields, '正在上传… 关闭窗口后上传仍可能完成。', result => {
      notice('已发布 ' + result.added + ' 个方案，跳过 ' + result.duplicates + ' 个重复方案。', 'success');
      confirm.disabled = true;
    });
  };

  function open(upload, groups, records, gid, selected) {
    active = null;
    lock(false);
    dialog.classList.toggle('cloud-local', upload);
    home.querySelector('#cloud-title').replaceChildren(icon(upload),
      document.createTextNode(upload ? '上传到词条广场' : '词条广场'));
    find('searchbar').hidden = find('toolbar').hidden = find('sort').hidden = upload;
    find('picker').hidden = confirm.hidden = caption.hidden = !upload;
    dialog.showModal();
    if (upload) {
      localGroups = groups;
      localRecords = records;
      group.replaceChildren(...groups.map(g => new Option(g.name, g.id)));
      group.value = String(gid || selected?.group || groups[0].id);
      chooseGroup(selected);
      word.focus();
    } else {
      const destination = groups.find(g => g.id === lastGroup) ||
        groups.find(g => g.name === '我的词库') ||
        groups.find(g => g.id !== 2 && g.name !== '推荐词库');
      target.replaceChildren(...groups.map(g => new Option(g.name, g.id)), new Option('＋ 新建词库', 0));
      target.value = String(destination?.id || 0);
      newName.hidden = !!destination;
      newName.value = destination ? '' : '我的词库';
      query.value = '';
      load(1, '', 'hot');
    }
  }

  function imported(groupId) {
    lastGroup = groupId;
  }

  group.onchange = () => chooseGroup();
  word.onchange = chooseWord;
  target.onchange = () => {
    newName.hidden = target.value !== '0';
    if (!newName.hidden) newName.focus();
    if (entries.length) notice(hint);
  };
  hot.onclick = () => load(1, query.value.trim(), 'hot');
  latest.onclick = () => load(1, query.value.trim(), 'new');
  find('search').onclick = () => load(1, query.value.trim(), sort);
  find('refresh').onclick = () => load(1, query.value.trim(), sort);
  query.onkeydown = e => {
    if (e.key === 'Enter' && !e.isComposing) find('search').click();
  };
  find('close').onclick = () => dialog.close();
  dialog.onclose = () => {
    if (dialog.open) return;
    active = localGroups = localRecords = selection = null;
    entries = [];
    prev.onclick = next.onclick = null;
    for (const area of [reader, caption, group, word, target]) area.replaceChildren();
    home.querySelector('.' + (dialog.classList.contains('cloud-local') ? 'cloud-upload' : 'cloud-open'))?.focus();
  };
  return { buttons, open, receive, imported };
}
