(() => {
  'use strict';
  const bridge = window.chrome?.webview;
  const segmenter = new Intl.Segmenter('zh-CN', { granularity: 'grapheme' });
  const letters = text => Array.from(segmenter.segment(text), g => g.segment);
  const glyphs = new Set();
  const slotsPerPage = 6;
  const defaults = {
    normalCount: 2,
    autoSegment: true,
    keys: ['Enter', 'Space', 'Tab', 'Backspace', 'Escape', 'Space'],
    general: [true, true, true, true],
    anchor: { x: 3, y: 53 }
  };
  const displayKey = value => value.replace('Space', '空格').replace('Escape', 'Esc');
  const keyName = e => {
    const base = e.key === ' ' ? 'Space' :
      /^(Key[A-Z]|Digit[0-9])$/.test(e.code) ? e.code.slice(-1) : e.key;
    return [e.ctrlKey && 'Ctrl', e.shiftKey && 'Shift', e.altKey && 'Alt', base]
      .filter(Boolean).join('+');
  };
  const item = text => ({ text, cuts: [], grid: null, enabled: false });
  const defaultMsg = '词库默认保存在本机。只有确认上传的内容会公开分享。';
  const origin = defaults.anchor;
  let profile, records = [], groupList = [], pending = null;
  let tutorial, openTutorial, quick, cloud;
  let anchor, positionDraft, lastPage = 'library', preferenceDraft, normalDraft, autoDraft;
  let changed = false, formDirty = false, editorDirty = false;
  let previewSeq = 0;
  const previews = new Map();
  // 预览只交给本地宿主绘制。新请求取代同一区域的旧图。

  function previewImage(area, message, img) {
    const id = String(++previewSeq);
    previews.set(area, { id, img });
    bridge.postMessage({ ...message, id });
  }

  function hasChanges() {
    if (page === 'position') {
      return anchor.x !== positionDraft.x || anchor.y !== positionDraft.y;
    }
    if (page === 'keys' || page === 'general') {
      return (page === 'general' && (normalDraft !== profile.normalCount || autoDraft !== profile.autoSegment)) ||
        preferenceDraft.some((value, i) => value !== profile[page][i]);
    }
    return !!revision || editorDirty || formDirty;
  }

  function notifyChanges() {
    const value = !!pending || hasChanges();
    if (changed !== value) {
      changed = value;
      bridge.postMessage({ type: 'dirty', value });
    }
  }
  // 写盘成功前不改已加载的数据。失败后保留编辑表单和排序草稿，允许直接重试。

  function persist(patch, onSaved, ticket = null) {
    if (pending)
      return;
    pending = { profile: { ...profile, ...patch }, onSaved, ticket };
    shell.inert = true;
    notifyChanges();
    showStatus('正在保存…');
    try {
      bridge.postMessage(ticket ? { type: 'cloudCommit', ticket } : { type: 'save', profile: pending.profile });
    }
    catch {
      fail('保存请求未能发送，请重试。');
    }
  }

  function showStatus(message) {
    if (editor.hidden)
      info(message);
    else
      find('.message').textContent = message;
  }

  function fail(message) {
    sharing = null;
    pending = null;
    shell.inert = !profile;
    showStatus(message || '未能保存设置。');
    notifyChanges();
  }

  function attach(data) {
    profile = { ...data, normalCount: data.normalCount ?? defaults.normalCount,
      autoSegment: data.autoSegment ?? defaults.autoSegment };
    records = data.records;
    groupList = data.groups;
    anchor = data.anchor;
  }

  function receive({ data }) {
    if (data.type === 'preview') {
      for (const [area, target] of previews) {
        if (target.id !== data.id)
          continue;
        previews.delete(area);
          if (!target.img.isConnected) continue;
          if (data.image?.startsWith('data:image/png;base64,')) {
            target.img.src = data.image;
          } else if (area === 'position') {
            target.img.remove();
          } else {
            target.img.closest('.snap').replaceWith(div('resultText','候选预览暂不可用，可继续使用下方按键试打。'));
          }
      }
    }
    else if (data.type === 'profile' && !profile) {
      for (const [lo, hi] of data.glyphs) {
        for (let n = lo; n <= hi; n++)
          glyphs.add(n);
      }
      shell.inert = false;
      if (data.tutorial) {
        // A separate window with a disposable practice dictionary, even on a fresh install.
        attach({ ...defaults, groups: [{ id: 1, name: '练习词库' }], records: [] });
        openTutorial();
        requestAnimationFrame(() => requestAnimationFrame(() => {
          if (document.querySelector('#guide')?.getClientRects().length)
            bridge.postMessage({ type: 'tutorialReady' });
        }));
      } else {
        attach(data.profile);
        cloud = createCloudLibrary({ home, bridge, mk, div, btn, small, matches, commitSquare });
        switchPage('library');
      }
    }
    else if (data.type === 'cloudResult')
      cloud?.receive(data);
    else if (data.type === 'cloudCountError' && data.ticket === status.dataset.importTicket) {
      status.textContent += ' · 导入已保存，统计未同步';
    }
    else if (data.type === 'general' && profile) {
      // 托盘只接管前两项，不覆盖用户正在编辑的另两项。
      for (let i = 0; i < 2; i++) {
        if (page === 'general')
          preferenceDraft[i] = data.general[i];
        profile.general[i] = data.general[i];
        if (pending)
          pending.profile.general[i] = data.general[i];
      }
      if (page === 'general')
        otherPage();
      notifyChanges();
    }
    else if (data.type === 'saved' && pending) {
      const result = pending;
      if (result.ticket) {
        if (result.ticket !== data.ticket) return;
        result.profile.groups = data.groups;
        result.profile.records = data.records;
      }
      pending = null;
      shell.inert = false;
      attach(result.profile);
      formDirty = editorDirty = false;
      info('✓ 已保存', true);
      result.onSaved();
      notifyChanges();
    }
    else if (data.type === 'libraryCopied' && sharing === 'exportLibrary') {
      sharing = null;
      shell.inert = false;
      info('✓ 已复制「' + groupName(gid) + '」到剪贴板，可直接粘贴分享。', true);
    }
    else if (data.type === 'libraryPreview' && sharing === 'previewLibrary') {
      sharing = null;
      shell.inert = false;
      info();
      previewLibrary(data.plan);
    }
    else if (data.type === 'error')
      fail(data.message);
  }

  function saved(message, undoPatch, restore) {
    info('✓ 已保存 · ' + message, true);
    if (undoPatch)
      acts.append(btn('撤销', () => persist(undoPatch, () => {
        restore();
        render();
        info('✓ 已保存 · 修改已撤销', true);
      })));
  }

  function leave(fn) {
    if (pending)
      return;
    const discard = () => {
      revision = null;
      formDirty = false;
      groupEdit = null;
      meta = false;
      info();
      fn();
      notifyChanges();
    };
    if (!hasChanges())
      return discard();
    info('有未保存的修改。');
    acts.append(btn('留在本页', () => info()), btn('放弃修改', discard));
    if (revision)
      acts.append(btn('保存并继续', () => saveOrder(discard), 'gold-btn'));
    else if (page === 'quick' && quick.canSave())
      acts.append(btn('保存并继续', () => quick.save(discard), 'gold-btn'));
  }

  function updateForm(changed) {
    formDirty = changed;
    info(changed ? '尚未保存。' : defaultMsg);
    notifyChanges();
  }
  const shell = document.getElementById('shy-dict-studio');
  const find = s => shell.querySelector(s), many = s => Array.from(shell.querySelectorAll(s));
  const home = find('.lib-frame'), lib = find('.lib-home'), editor = find('.lib-editor'), other = find('.lib-other');
  const search = find('.find'), left = find('.lib-groups'), middle = find('.lib-words'), right = find('.lib-detail'), status = find('.lib-notice'), acts = find('.lib-acts');
  const mk = (tag, cls, text) => {
    const n = document.createElement(tag);
    if (cls)
      n.className = cls;
    if (text !== undefined)
      n.textContent = text;
    return n;
  };
  const div = (cls, text) => mk('div', cls, text);
  const small = t => mk('small', '', t);

  function btn(t, fn, cls = '', label = '') {
    const b = mk('button', cls, t);
    b.type = 'button';
    b.onclick = fn;
    if (label)
      b.setAttribute('aria-label', label);
    return b;
  }

  function field(label, start = '', placeholder = '') {
    const wrap = mk('label', '', label), i = mk('input');
    i.type = 'text';
    i.autocomplete = 'off';
    i.spellcheck = false;
    i.maxLength = 48;
    i.value = start;
    i.placeholder = placeholder;
    i.setAttribute('aria-label', label);
    wrap.append(i);
    return [wrap, i];
  }

  function toggle(label, value) {
    const wrap = mk('label', 'lib-flag'), i = mk('input');
    i.type = 'checkbox';
    i.checked = value;
    wrap.append(i, document.createTextNode(label));
    return [wrap, i];
  }
  const missing = cluster => {
    const base = [...cluster];
    return !base.length || base.some(c => !glyphs.has(c.codePointAt(0)));
  };
  const gameText = t => letters(t).map(c => missing(c) ? '□' : c).join('');

  function missingList(...text) {
    return [...new Set(text.flatMap(letters).filter(missing))];
  }

  function showCoverage(target, rows, bad, action) {
    target.replaceChildren();
    target.hidden = !rows.length;
    for (const [caption, text] of rows) {
      const row = div('hud-line', caption), term = mk('span');
      for (const c of letters(text)) {
        if (missing(c)) {
          const box = mk('b', 'missing-box', '□');
          box.setAttribute('aria-label', '缺字 ' + c);
          term.append(box);
        }
        else
          term.append(document.createTextNode(c));
      }
      row.append(term);
      target.append(row);
    }
    if (bad.length)
      target.append(div('hud-error', '⚠ 对局字体缺少 ' + bad.join('、') + '，' + action));
  }
  let selected = records[0], gid = 0, filter = 0, page = 'library', tiny = shell.clientWidth <= 610, revision = null, highlight = null, groupEdit = null, meta = false, context = null, launch;
  const labels = ['全部', '替写词', '常用词', '保护词'];
  const groupName = id => id === 0 ? '全部词库' : groupList.find(g => g.id === id)?.name || '我的词库';
  const groupRows = id => records.filter(r => !id || r.group === id);
  const fits = (r, i) => i === 0 || i === 1 && r.items.length > 0 || i === 2 && !!r.py || i === 3 && r.protected;
  const matches = (r, raw) => [r.word, r.py, ...r.items.map(o => o.text)].some(v => v.toLowerCase().includes(raw.toLowerCase().trim()));

  function filtered() {
    return groupRows(gid).filter(r => fits(r, filter) && matches(r, search.value));
  }

  function info(t = defaultMsg, positive = false) {
    delete status.dataset.importTicket;
    acts.replaceChildren();
    status.textContent = t;
    status.classList.toggle('positive', positive);
  }

  // Only the same, still-mounted button can confirm its own deletion.
  let armedDelete = null;
  function cancelDelete() {
    if (!armedDelete) return;
    const { button, text, label, timer } = armedDelete;
    clearTimeout(timer);
    armedDelete = null;
    button.classList.remove('confirm-delete');
    button.textContent = text;
    button.setAttribute('aria-label', label);
  }

  function deleteButton(text, description, remove, label = text) {
    const button = btn(text, () => {
      if (pending || !button.isConnected) return;
      if (hasChanges()) {
        cancelDelete();
        return leave(render);
      }
      const confirmed = armedDelete?.button === button && performance.now() < armedDelete.until;
      cancelDelete();
      if (confirmed) return leave(remove);
      button.classList.add('confirm-delete');
      button.textContent = '确认删除？';
      button.setAttribute('aria-label', '确认删除？' + description);
      armedDelete = { button, text, label, until: performance.now() + 5000, timer: setTimeout(cancelDelete, 5000) };
    }, 'discard', label);
    button.title = description;
    button.onblur = () => { if (armedDelete?.button === button) cancelDelete(); };
    button.onkeydown = e => {
      if (e.repeat && (e.key === 'Enter' || e.key === ' ')) e.preventDefault();
    };
    return button;
  }

  function cancelOutside(e) {
    if (armedDelete && !armedDelete.button.contains(e.target)) cancelDelete();
  }
  document.addEventListener('pointerdown', cancelOutside, true);
  document.addEventListener('click', cancelOutside, true);
  document.addEventListener('keydown', e => { if (e.key === 'Escape') cancelDelete(); }, true);
  window.addEventListener('blur', cancelDelete);

  function choose(r) {
    leave(() => {
      selected = r;
      meta = false;
      highlight = null;
      groupEdit = null;
      info();
      render();
    });
  }

  function selectGroup(id) {
    leave(() => {
      gid = id;
      filter = 0;
      selected = null;
      search.value = '';
      meta = false;
      highlight = null;
      groupEdit = null;
      info();
      render();
    });
  }

  function groupForm(rename) {
    const form = div('lib-form');
    const [l, name] = field(rename ? '重命名词库' : '词库名称', rename ? groupName(gid) : '', '输入名称');
    name.maxLength = 16;
    const warning = div('char-alert');
    warning.setAttribute('role', 'alert');

    function checkName() {
      const bad = missingList(name.value);
      showCoverage(warning, bad.length ? [['预览', name.value]] : [], bad, rename ? '无法保存' : '无法创建');
      name.setAttribute('aria-invalid', String(!!bad.length));
      a.lastChild.disabled = !!bad.length;
      return !bad.length;
    }

    function commit() {
      if (!checkName())
        return;
      const v = name.value.trim();
      if (!v || v === '全部词库' || groupList.some(g => g.name === v && (!rename || g.id !== gid))) {
        info('请填写不重复的词库名称。');
        return;
      }
      let id = gid;
      if (!rename) {
        id = 1;
        // Reserve the legacy recommendation ID during manual creation as well.
        while (id === 2 || groupList.some(g => g.id === id))
          id++;
      }
      const groups = rename
        ? groupList.map(g => g.id === gid ? { ...g, name: v } : g)
        : [...groupList, { id, name: v }];
      persist({ groups }, () => {
        selectGroup(id);
        saved(rename ? '词库名称已修改' : '已创建「' + v + '」，可直接添加词条');
      });
    }
    const cancel = () => {
      groupEdit = null;
      updateForm(false);
      groups();
    };
    name.onkeydown = e => {
      if (e.isComposing)
        return;
      if (e.key === 'Enter')
        commit();
      if (e.key === 'Escape')
        cancel();
    };
    const a = div('lib-inline');
    a.append(btn('取消', cancel), btn(rename ? '保存' : '创建', commit, 'gold-btn'));
    form.append(l, warning, a);
    left.append(form);
    name.oninput = () => {
      checkName();
      updateForm(name.value !== (rename ? groupName(gid) : ''));
    };
    checkName();
  }

  let sharing = null;
  function transfer(type) {
    if (tutorial || pending || sharing) return;
    sharing = type;
    shell.inert = true;
    info(type === 'exportLibrary' ? '正在复制词库…' : '正在检查剪贴板中的词库…');
    try {
      bridge.postMessage({ type, groupId: gid });
    } catch {
      fail('未能访问剪贴板，请重试。');
    }
  }

  function transferDialog(title, content, action, confirm) {
    const dialog = mk('dialog', 'lib-transfer');
    const heading = mk('h3', '', title);
    heading.id = 'transfer-title';
    dialog.setAttribute('aria-labelledby', heading.id);
    const buttons = div('lib-inline');
    const cancel = btn(confirm ? '取消' : '关闭', () => dialog.close());
    buttons.append(cancel);
    if (confirm) buttons.append(btn(action, () => {
      dialog.close();
      confirm();
    }, 'gold-btn'));
    dialog.append(heading, content, buttons);
    dialog.onclose = () => dialog.remove();
    home.append(dialog);
    dialog.showModal();
    cancel.focus();
  }

  function commitSquare(plan) {
    if (pending || tutorial || !plan.ticket || !plan.ids.length) return;
    const old = { groups: groupList, records };
    const previous = { gid, selected, filter, search: search.value };
    persist({}, () => {
      cloud.imported(plan.groupId);
      // If everything conflicted, show the actual new copy instead of an
      // unchanged destination, while keeping the user's next target intact.
      const firstCopy = plan.conflicts === plan.ids.length
        ? groupList.find(g => g.name === plan.extraNames[0]) : null;
      selectGroup(firstCopy?.id ?? plan.groupId);
      const extra = plan.conflicts ? '，其中 ' + plan.conflicts + ' 条另存到「' + plan.extraNames[0] +
        '」' + (plan.extraNames.length > 1 ? '等词库' : '') : '';
      saved('已导入 ' + plan.ids.length + ' 条方案，跳过 ' + plan.duplicates + ' 条重复' + extra, old, () => {
        gid = previous.gid;
        selected = previous.selected;
        filter = previous.filter;
        search.value = previous.search;
        highlight = null;
      });
      status.dataset.importTicket = plan.ticket;
    }, plan.ticket);
  }

  function previewLibrary(plan) {
    const box = div('transfer-body');
    const counts = div('transfer-counts');
    for (const [label, n] of [['原词', plan.total], ['新增', plan.records.length], ['重复跳过', plan.duplicates]]) {
      const entry = div('');
      entry.append(small(label), mk('strong', '', n));
      counts.append(entry);
    }
    const list = div('transfer-list');
    for (const item of plan.details) {
      const row = div('lib-row');
      row.append(mk('span', '', item.name === item.source ? item.name : item.source + ' → ' + item.name),
        small(item.count ? '新增 ' + item.count + ' / ' + item.total : item.total ? '全部重复' : '空词库'));
      list.append(row);
    }
    box.append(counts, list);
    if (!plan.records.length) {
      box.append(div('', '没有需要导入的新词条。'));
      transferDialog('导入词库', box);
      return;
    }
    box.append(div('', '将新建 ' + plan.groups.length + ' 个词库，不覆盖已有词库。'));
    if (plan.conflicts)
      box.append(div('transfer-warning', '新增中有 ' + plan.conflicts + ' 条原词相同、内容不同，将分别保留。保护词会影响所有词库。'));
    else if (plan.records.some(record => record.protected))
      box.append(div('transfer-warning', '含保护词。导入后，所有词库中的这些原词都将保留原文。'));
    transferDialog('导入词库', box, '确认导入', () => {
      // Apply the previewed copy only. A later change on the clipboard cannot
      // substitute another library between the preview and confirmation.
      const old = { groups: groupList, records };
      const previous = { gid, selected, filter, search: search.value };
      persist({ groups: groupList.concat(plan.groups), records: records.concat(plan.records) }, () => {
        selectGroup(plan.groups[0].id);
        saved('已导入 ' + plan.records.length + ' 个原词，跳过 ' + plan.duplicates + ' 个重复项', old, () => {
          gid = previous.gid;
          selected = previous.selected;
          filter = previous.filter;
          search.value = previous.search;
          highlight = null;
        });
      });
    });
  }

  function shareLibrary(exporting) {
    if (sharing) return;
    leave(() => {
      render();
      if (!exporting) return transfer('previewLibrary');
      if (gid) return transfer('exportLibrary');
      transferDialog('导出全部词库？', div('transfer-body',
        '将复制全部 ' + groupList.length + ' 个词库中的 ' + records.length +
        ' 个原词和对应替写，不含快捷键及个人设置。只想分享一个词库，请先在左侧选中它。'),
        '复制全部', () => transfer('exportLibrary'));
    });
  }

  function mergeLibraries() {
    if (tutorial || pending || sharing || groupList.length < 2) return;
    leave(() => {
      render();
      openMergeDialog({ home, groups: groupList, records, gid, mk, div, small }, (plan, target) => {
        const old = { groups: groupList, records };
        const previous = { gid, selected, filter, search: search.value };
        // A merged recommendation library is user curated, even if a word
        // happens to match one of the old bundled examples exactly.
        const groups = target === 2
          ? plan.groups.map(g => g.id === 2 ? { ...g, merged: true } : g) : plan.groups;
        persist({ groups, records: plan.records }, () => {
          selectGroup(target);
          const kept = plan.remaining.length ? '，' + plan.remaining.length + ' 本保留冲突词条' : '';
          saved('已合并到「' + groupName(target) + '」，共 ' + plan.total + ' 个原词' + kept, old, () => {
            gid = previous.gid;
            selected = previous.selected;
            filter = previous.filter;
            search.value = previous.search;
            highlight = null;
          });
        });
      });
    });
  }

  function groups() {
    const title = div('group-heading');
    title.append(div('label', '词库'));
    if (!tutorial) {
      const merge = btn('合并词库', mergeLibraries, 'merge-group');
      merge.disabled = groupList.length < 2;
      merge.title = merge.disabled ? '至少需要两个词库' : '将多个本机词库合并到一个词库';
      merge.setAttribute('aria-haspopup', 'dialog');
      title.append(merge);
    }
    left.replaceChildren(title);
    const counts = new Map();
    for (const r of records) counts.set(r.group, (counts.get(r.group) || 0) + 1);
    for (const g of [{ id: 0, name: '全部词库' }, ...groupList]) {
      const b = btn('', () => selectGroup(g.id), 'index-item', g.name);
      b.append(mk('span', '', g.name), small(g.id ? counts.get(g.id) || 0 : records.length));
      b.setAttribute('aria-pressed', String(gid === g.id));
      left.append(b);
    }
    if (groupEdit !== null) {
      groupForm(groupEdit);
      return;
    }

    function start(rename) {
      leave(() => {
        groupEdit = rename;
        meta = false;
        render();
        const name = left.querySelector('input');
        name.focus();
        if (rename) name.select();
      });
    }
    const rename = btn('重命名词库', () => start(true), 'rename-group');
    rename.disabled = !gid;
    rename.title = gid ? '重命名「' + groupName(gid) + '」' : '请先选择一个具体词库';
    left.append(btn('＋ 新建词库', () => start(false), 'create-group'), rename);
    const share = div('library-share');
    const read = btn('导入', () => shareLibrary(false), 'import-library', '从剪贴板导入词库');
    const copy = btn('导出', () => shareLibrary(true), 'export-library', '将词库导出到剪贴板');
    read.title = '从 Windows 剪贴板读取词库并预览';
    copy.title = '将「' + groupName(gid) + '」复制到 Windows 剪贴板';
    share.append(read, copy);
    left.append(share);
    if (cloud) left.append(cloud.buttons(upload => leave(() => {
      render();
      cloud.open(upload, groupList, records, gid, selected);
    })));
    if (gid) {
      const a = div('group-actions');
      const id = gid;
      const note = groupList.length > 1 ? '' : '删除后将新建空的「我的词库」。';
      a.append(deleteButton('删除库',
        '删除「' + groupName(id) + '」及其中 ' + groupRows(id).length + ' 个原词和对应替写。' + note, () => {
          const old = { groups: groupList, records };
          const remaining = groupList.filter(g => g.id !== id);
          persist({
            groups: remaining.length ? remaining : [{ id: 1, name: '我的词库' }],
            records: records.filter(r => r.group !== id)
          }, () => {
            selectGroup(0);
            saved('词库已删除', old, () => {
              gid = id;
              selected = null;
            });
          });
        }));
      left.append(a);
    }
  }

  function words() {
    const rows = filtered(), size = 9;
    if (!rows.includes(selected))
      selected = rows[0] || null;
    const pg = Math.max(0, Math.floor(rows.indexOf(selected) / size)), slice = rows.slice(pg * size, (pg + 1) * size);
    const count = Math.ceil(rows.length / size);
    middle.replaceChildren(div('label', '原词 · ' + rows.length));
    if (!rows.length) {
      middle.append(div('empty', '暂无匹配项'));
      return;
    }
    if (tiny) {
      const input = mk('select');
      input.setAttribute('aria-label', '选择原词');
      slice.forEach((r, i) => input.add(new Option(r.word, i, false, r === selected)));
      input.onchange = () => choose(slice[+input.value]);
      middle.append(input);
    }
    else {
      for (const r of slice) {
        const b = btn('', () => choose(r), 'index-item', r.word);
        b.append(mk('span', '', r.word), small(r.protected ? '保护' : r.items.length || ''));
        b.setAttribute('aria-pressed', String(selected === r));
        middle.append(b);
      }
    }
    const pager = div('lib-row pager');
    const prev = btn('‹', () => choose(rows[(pg - 1) * size]), '', '上一页'), next = btn('›', () => choose(rows[(pg + 1) * size]), '', '下一页');
    prev.disabled = pg === 0;
    next.disabled = pg + 1 >= count;
    pager.append(prev, small((pg + 1) + ' / ' + count), next);
    middle.append(pager);
  }

  function render() {
    cancelDelete();
    search.dataset.before = search.value;
    groups();
    words();
    detail();
    many('.filters button').forEach((b, i) => b.setAttribute('aria-pressed', String(filter === i)));
  }

  function order(r, o, delta) {
    if (groupEdit !== null)
      return leave(() => {
        groups();
        order(r, o, delta);
      });
    if (!revision)
      revision = r.items.slice();
    const i = revision.indexOf(o);
    revision.splice(i, 1);
    revision.splice(i + delta, 0, o);
    highlight = o;
    if (revision.every((v, j) => v === r.items[j]))
      revision = null;
    info(revision ? '已调整「' + r.word + '」的替写顺序，记得保存。' : defaultMsg);
    notifyChanges();
    detail();
  }

  function saveOrder(next) {
    if (!revision)
      return;
    const r = selected, items = revision, index = records.indexOf(r);
    const updated = records.map(x => x === r ? { ...r, items } : x);
    persist({ records: updated }, () => {
      // 继续编辑时，已有按钮仍引用原词对象，保持其身份。
      r.items = items;
      records[index] = r;
      revision = null;
      detail();
      saved('「' + r.word + '」的替写顺序');
      if (typeof next === 'function')
        next();
    });
  }

  function removeWord(r) {
    const old = { records };
    persist({ records: records.filter(x => x !== r) }, () => {
      selected = null;
      render();
      saved('已删除原词和对应替写', old, () => { selected = r; });
    });
  }

  function removeResult(r, o) {
    const old = { records };
    const next = { ...r, items: r.items.filter(x => x !== o) };
    persist({ records: records.map(x => x === r ? next : x) }, () => {
      reveal(next);
      saved('已删除一条替写', old, () => { selected = r; });
    });
  }

  function detail() {
    const r = selected;
    right.replaceChildren();
    if (meta) {
      metaForm(r);
      return;
    }
    if (!r) {
      const t = div('empty', search.value ? '没有找到这个词，可直接添加。' : '这个词库里还没有符合条件的词条。');
      right.append(t, btn('＋ 新增词条', () => launch(null, null, false), 'gold-btn'));
      return;
    }
    const top = div('lib-row'), name = div('original'), tools = div('lib-inline');
    name.append(mk('h3', '', r.word), small(r.py));
    tools.append(btn('编辑原词', () => leave(() => {
      meta = true;
      info();
      render();
    })), deleteButton('删除原词', '删除原词「' + r.word + '」和对应的 ' + r.items.length + ' 条替写。', () => removeWord(r)));
    top.append(name, tools);
    const tags = [groupName(r.group)];
    if (r.py)
      tags.push('常用词');
    if (r.protected)
      tags.push('已保护');
    const title = div('lib-row lib-subtitle'), add = btn('＋ 添加替写', () => leave(() => launch(r, null, false)));
    title.append(mk('h4', '', '替写结果 · ' + r.items.length), add);
    add.disabled = r.protected;
    right.append(top, div('lib-meta', tags.join('　/　')), title);
    if (r.protected || !r.items.length) {
      right.append(div('empty', r.protected ? '保护词保留原文。可在「编辑原词」中解除保护。' : '还没有替写。点「添加替写」，直接为这个原词设置替写和分段。'));
      return;
    }
    const head = div('vrow head');
    ['#', '替写词与分段', '顺序', '操作'].forEach(s => head.append(mk('span', '', s)));
    right.append(head);
    (revision || r.items).forEach((o, i) => {
      const row = div('vrow' + (o === highlight ? ' current' : ''));
      const term = mk('span', 'word');
      letters(o.text).forEach((c, j) => {
        if (o.enabled && o.cuts.includes(j))
          term.append(mk('i', '', '│'));
        term.append(document.createTextNode(c));
      });
      const arr = div('lib-arrows'), actions = div('lib-actions');
      for (const d of [-1, 1]) {
        const b = btn(d === 1 ? '↓' : '↑', () => order(r, o, d), '', (d === 1 ? '下移' : '上移') + o.text);
        b.disabled = i + d < 0 || i + d >= r.items.length;
        arr.append(b);
      }
      const edit = btn('编辑与分段', () => leave(() => launch(r, o, false)), 'edit-segments', '编辑与分段「' + o.text + '」');
      const trial = btn('试打', () => leave(() => launch(r, o, true)), '', '试打' + o.text);
      actions.append(edit, trial, deleteButton('删除', '只删除「' + o.text + '」和它的分段，保留原词「' + r.word + '」。',
        () => removeResult(r, o), '删除' + o.text));
      row.append(mk('span', 'index', i + 1), term, arr, actions);
      right.append(row);
    });
    const sort = div('lib-row sortbar'), apply = btn('保存顺序', saveOrder, 'gold-btn');
    apply.disabled = !revision;
    sort.append(small('同一原词下，越靠前的替写越优先。'), apply);
    right.append(sort);
  }

  function metaForm(r) {
    const f = div('lib-form'), [word, w] = field('原词', r.word), [py, p] = field('常用词拼音（选填）', r.py, '输入完整拼音'), [prot, ch] = toggle('设为保护词', r.protected);
    const protection = div('protect-option');
    const help = find('#new-protect-help').cloneNode(true);
    help.id = 'edit-protect-help';
    ch.setAttribute('aria-describedby', help.id);
    protection.append(prot, help);
    const warning = div('char-alert');
    warning.setAttribute('role', 'alert');
    const checkWord = () => {
      const bad = missingList(w.value);
      showCoverage(warning, bad.length ? [['局内预览', w.value]] : [], bad, '无法保存');
      tools.lastChild.disabled = !!bad.length;
      w.setAttribute('aria-invalid', String(!!bad.length));
    };
    const tools = div('lib-inline');
    tools.append(btn('取消', () => {
      meta = false;
      updateForm(false);
      detail();
    }), btn('保存', () => {
      const v = w.value.trim(), s = p.value.trim().replace(/\s/g, '').toLowerCase();
      if (missingList(v).length) {
        checkWord();
        return;
      }
      if (!v || records.some(x => x !== r && x.word === v && x.group === r.group)) {
        info('请使用当前词库内不重复的原词。');
        return;
      }
      if (s && !/^[a-z]+$/.test(s)) {
        info('拼音请使用英文字母。');
        return;
      }
      const next = { ...r, word: v, py: s, protected: ch.checked };
      if (v !== r.word)
        next.items = r.items.map(o => ({ ...o, grid: null }));
      persist({ records: records.map(row => row === r ? next : row) }, () => {
        reveal(next);
        saved('已更新「' + v + '」');
      });
    }, 'gold-btn'));
    p.maxLength = 64;
    f.append(mk('h3', '', '编辑原词'), word, warning, py, protection, tools);
    right.append(f);
    f.oninput = () => {
      checkWord();
      updateForm(w.value !== r.word || p.value !== r.py || ch.checked !== r.protected);
    };
    checkWord();
  }

  function reveal(r) {
    if (gid && r.group !== gid)
      gid = r.group;
    if (!fits(r, filter))
      filter = 0;
    if (!matches(r, search.value))
      search.value = '';
    selected = r;
    groupEdit = null;
    meta = false;
    revision = null;
    render();
  }
  labels.forEach((t, i) => find('.filters').append(btn(t, () => leave(() => {
    filter = i;
    selected = null;
    highlight = null;
    meta = false;
    info();
    render();
  }))));
  find('.new-word').onclick = () => leave(() => launch(null, null, false));
  search.oninput = () => {
    if (revision || formDirty) {
      search.value = search.dataset.before || '';
      info('请先保存或取消当前修改。');
      return;
    }
    search.dataset.before = search.value;
    groupEdit = null;
    meta = false;
    info();
    render();
  };

  function positionPage() {
    const head = div('lib-row pos-head'), stage = div('pos-stage'), cand = div('pos-candidate');
    const title = div('lib-inline');
    title.append(mk('h3', '', '对局候选窗'), small('拖动候选窗，或点击画面定位'));
    head.append(title, btn('恢复默认', () => moveTo(origin.x, origin.y), 'pos-restore'));
    stage.setAttribute('aria-label', '对局画面位置预览');
    stage.append(div('hud-chat', '聊天框'));
    // 与托盘预览共用六项原生候选窗，空词库也能定位，不展示个人词条。
    const image = mk('img');
    image.alt = '候选窗，可拖动';
    image.draggable = false;
    image.onerror = () => image.remove();
    image.onload = () => {
      cand.style.width = (100 * image.naturalWidth / 1920) + '%';
      cand.style.height = (100 * image.naturalHeight / 1080) + '%';
    };
    cand.append(image);
    previewImage('position', {type: 'sample'}, image);
    stage.append(cand);
    const fields = div('pos-fields'), controls = [];
    for (const [key, label] of [['x', '左右'], ['y', '上下']]) {
      const l = mk('label', 'pos-field'), t = mk('span', '', label), i = mk('input'), value = mk('output');
      i.type = 'range';
      i.min = '0';
      i.max = '100';
      i.step = '1';
      i.setAttribute('aria-label', label + '位置');
      i.oninput = () => moveTo(key === 'x' ? +i.value : positionDraft.x, key === 'y' ? +i.value : positionDraft.y);
      controls.push([i, value, key]);
      l.append(t, i, value);
      fields.append(l);
    }
    const buttons = div('lib-row pos-save'), picks = div('lib-inline');
    const places = [['左上', 3, 4], ['左侧', 3, 53], ['左下', 3, 82], ['右上', 97, 4], ['右下', 97, 82]];
    places.forEach(([t, x, y]) => picks.append(btn(t, () => moveTo(x, y))));
    const saveButton = btn('保存位置', () => {
      persist({ anchor: positionDraft }, () => {
        saved('候选窗位置');
        draw();
      });
    }, 'gold-btn');
    buttons.append(picks, saveButton);

    function draw() {
      const { x, y } = positionDraft;
      cand.style.left = x + '%';
      cand.style.top = y + '%';
      cand.style.transform = 'translate(-' + x + '%,-' + y + '%)';
      controls.forEach(([i, value, key]) => {
        i.value = positionDraft[key];
        value.textContent = i.value + '%';
      });
      places.forEach(([, a, b], j) => picks.children[j].setAttribute('aria-pressed', String(x === a && y === b)));
      saveButton.disabled = x === anchor.x && y === anchor.y;
    }

    function moveTo(x, y) {
      const clamp = n => Math.max(0, Math.min(100, Math.round(n)));
      positionDraft = { x: clamp(x), y: clamp(y) };
      notifyChanges();
      draw();
      info(saveButton.disabled ? defaultMsg : '位置已调整，尚未保存。');
    }
    let pointer = null;

    function track(e) {
      if (!pointer || pointer.id !== e.pointerId)
        return;
      const r = stage.getBoundingClientRect(), s = cand.getBoundingClientRect();
      moveTo((e.clientX - r.left - pointer.x) * 100 / (r.width - s.width), (e.clientY - r.top - pointer.y) * 100 / (r.height - s.height));
    }
    stage.onpointerdown = e => {
      if (e.button !== 0 || !e.isPrimary)
        return;
      const r = cand.getBoundingClientRect();
      pointer = { id: e.pointerId, x: e.target === cand ? e.clientX - r.left : r.width / 2, y: e.target === cand ? e.clientY - r.top : r.height / 2 };
      e.preventDefault();
      stage.setPointerCapture(e.pointerId);
      stage.classList.add('dragging');
      track(e);
    };
    stage.onpointermove = track;
    stage.onpointerup = stage.onpointercancel = stage.onlostpointercapture = () => {
      pointer = null;
      stage.classList.remove('dragging');
    };
    other.append(head, stage, fields, buttons);
    draw();
    if (!saveButton.disabled)
      info('位置已调整，尚未保存。');
  }

  function supportPage() {
    function picture(name, alt) {
      const img = mk('img');
      img.src = 'https://matou.invalid/' + name;
      img.alt = alt;
      img.draggable = false;
      return img;
    }
    const area = div('support-body'), horses = div('support-horses');
    horses.setAttribute('aria-hidden', 'true');
    for (let i = 0; i < 4; ++i)
      horses.append(picture('shyhorse.gif', ''));

    const center = div('support-center'), codes = div('support-codes');
    for (const [name, label] of [['alipay', '支付宝'], ['wechat', '微信']]) {
      const code = mk('figure', 'support-code ' + name);
      code.append(mk('figcaption', '', label), picture(name + '.jpg', label + '收款二维码'));
      codes.append(code);
    }
    center.append(mk('h3', '', '感谢你支持马头输入法'), codes,
      btn('返回设置', () => switchPage(lastPage), 'gold-btn'));
    area.append(horses, center, horses.cloneNode(true));
    other.append(area);
  }

  function candidateRatio(refresh) {
    const panel = document.getElementById('candidate-ratio').content.firstElementChild.cloneNode(true);
    const slider = panel.querySelector('input');
    const output = panel.querySelector('output');
    const help = panel.querySelector('#ratio-help');
    const slots = panel.querySelector('.candidate-slots');
    const positions = Array.from({ length: slotsPerPage }, (_, i) => {
      const cell = mk('span');
      cell.append(mk('b', '', i + 1), document.createTextNode(''));
      slots.append(cell);
      return cell;
    });

    function draw() {
      const left = slotsPerPage - normalDraft;
      output.replaceChildren(mk('b', '', '普通 ' + normalDraft + ' 项'), '　/　',
        mk('b', '', '替写最多 ' + left + ' 项'));
      slider.setAttribute('aria-valuetext', output.textContent);
      positions.forEach((cell, i) => {
        cell.classList.toggle('rewrite', i >= normalDraft);
        cell.lastChild.textContent = i < normalDraft ? '普通' : '替写';
      });
      help.textContent = left
        ? '普通候选排在前面。替写不足时，剩余位置由普通候选补足。'
        : '只显示普通候选。已保存的替写仍可在词库中编辑和试打。';
    }
    slider.value = normalDraft;
    slider.oninput = () => {
      normalDraft = slider.valueAsNumber;
      draw();
      refresh();
    };
    draw();
    return panel;
  }

  function otherPage() {
    other.replaceChildren();
    other.classList.toggle('on-position', page === 'position');
    other.classList.toggle('on-support', page === 'support');
    other.classList.toggle('on-general', page === 'general');
    if (page === 'position')
      return positionPage();
    if (page === 'support')
      return supportPage();
    const hot = page === 'keys', values = preferenceDraft;
    const titles = hot ? ['整句上屏并回车', '只上屏整句', '分段上屏', '撤回上一次选择', '取消分段', '提取下一段'] : ['显示对局候选', '显示分段进度', '标出替写字', '显示剩余拼音'];
    const top = div('lib-row');
    top.append(mk('h3', '', hot ? '快捷键' : '综合设置'), btn('恢复默认', () => {
      preferenceDraft = [...defaults[page]];
      if (!hot) {
        normalDraft = defaults.normalCount;
        autoDraft = defaults.autoSegment;
      }
      otherPage();
      notifyChanges();
      info(changed ? '已恢复默认值，尚未保存。' : defaultMsg);
    }));
    other.append(top);
    const apply = btn('保存', () => {
      const patch = { [page]: values.slice() };
      if (!hot) {
        patch.normalCount = normalDraft;
        patch.autoSegment = autoDraft;
      }
      persist(patch, () => {
        saved(hot ? '快捷键' : '综合设置');
        otherPage();
      });
    }, 'gold-btn');

    function refresh() {
      notifyChanges();
      info(changed ? '设置未保存。' : defaultMsg);
      apply.disabled = !changed;
    }
    const rows = hot ? other : div('general-toggles');
    if (!hot) other.append(candidateRatio(refresh), rows);
    titles.forEach((s, i) => {
      const line = div('lib-toggle');
      if (!hot) {
        const [label, c] = toggle(s, values[i]);
        c.onchange = () => {
          values[i] = c.checked;
          refresh();
        };
        line.append(label);
      }
      else {
        const k = btn(displayKey(values[i]), () => {
          k.focus();
          k.classList.add('listening');
          k.textContent = '请按新键';
          k.onblur = () => {
            k.classList.remove('listening');
            k.textContent = displayKey(values[i]);
            k.onkeydown = null;
          };
          k.onkeydown = e => {
            if (e.isComposing || e.metaKey)
              return;
            e.preventDefault();
            if (['Shift', 'Control', 'Alt'].includes(e.key))
              return;
            const key = keyName(e);
            const base = key.split('+').pop();
            const valid = /^(Enter|Space|Tab|Backspace|Escape|F[1-9]|F1[0-2])$/.test(base)
              || ((e.ctrlKey || e.altKey) && /^[A-Z0-9]$/.test(base));
            if (key === 'F4' || key === 'Alt+F4')
              info('该快捷键已被输入法或系统使用。');
            else if (!valid)
              info('请使用功能键，字母和数字需要搭配 Ctrl 或 Alt。');
            else if (profile.quick?.some(slot => slot.text && slot.key === key))
              info('该按键已用于快速输入，请先解除绑定或换一个按键。');
            else if (values.some((v, j) => key === v && i !== j &&
              !((i === 5 && j === 1) || (i === 1 && j === 5)))) {
              info('快捷键冲突，请换一个按键。');
            }
            else {
              values[i] = key;
              refresh();
            }
            k.blur();
          };
        }, 'lib-key', '设置' + s);
        k.disabled = i === 0;
        line.append(mk('span', '', s), k);
      }
      rows.append(line);
    });
    if (!hot) {
      const line = div('lib-toggle');
      const [label, checkbox] = toggle('命中替写时自动分段', autoDraft);
      checkbox.dataset.autoSegment = '';
      checkbox.onchange = () => {
        autoDraft = checkbox.checked;
        refresh();
      };
      line.append(label);
      rows.append(line);
    } else
      other.append(div('lib-remark', 'Enter 固定用于回车。“只上屏整句”和“提取下一段”可共用一个按键。'));
    const end = div('lib-cta');
    end.append(apply);
    apply.disabled = !hasChanges();
    other.append(end);
    if (!hot)
      other.append(div('general-slogan', '马虽羞涩，言语犀利'));
  }

  function switchPage(p) {
    if (p === 'support' && page !== 'support')
      lastPage = page;
    page = p;
    many('[data-page]').forEach(b => b.setAttribute('aria-pressed', String(b.dataset.page === p)));
    lib.hidden = p !== 'library';
    other.hidden = p === 'library' || p === 'quick';
    find('.quick-page').hidden = find('.quick-actions').hidden = p !== 'quick';
    if (p === 'keys' || p === 'general')
      preferenceDraft = [...profile[p]];
    if (p === 'general') {
      normalDraft = profile.normalCount;
      autoDraft = profile.autoSegment;
    }
    if (p === 'position')
      positionDraft = { ...anchor };
    info();
    if (p === 'quick') {
      quick ??= createQuickInput({ home, getProfile: () => profile, leave, updateForm, persist, info,
        letters, missingList, keyName, displayKey, mk, btn, small });
      quick.open();
    }
    else if (lib.hidden)
      otherPage();
    else
      render();
  }
  many('[data-page]').forEach(b => b.onclick = () => leave(() => {
    switchPage(b.dataset.page);
  }));
  // 致谢只覆盖当前页面，不触发切页时的保存或放弃提示。
  const credits = find('#credits');
  find('[aria-controls="credits"]').onclick = () => credits.showModal();
  credits.querySelector('button').onclick = () => credits.close();
  const mq = new ResizeObserver(() => {
    const v = shell.clientWidth <= 610;
    if (v !== tiny) {
      tiny = v;
      words();
    }
  });
  mq.observe(shell);
  const savedNotice = saved;
  (() => {
    const root = document.getElementById('studio-pair');
    const q = s => root.querySelector(s), all = s => [...root.querySelectorAll(s)];
    const pane = q('.mp'), grid = q('.slots'), ghost = q('.ghost'), enabled = q('[data-enable]'), hint = q('.hint'), save = q('.save'), notice = q('.message');
    const captions = ['原词', '替写'], colors = ['green', 'red'];
    const chars = text => Array.from(segmenter.segment(text), a => a.segment);
    let source, letters, cols, sel, gesture, editing, undo, breaks, phase, step, parts = [], messages;
    const make = mk;

    function button(text, name, cls, click) {
      const b = make('button', cls, text);
      b.type = 'button';
      b.setAttribute('aria-label', name);
      if (click)
        b.onclick = click;
      return b;
    }

    function say(text, error = false) {
      hint.classList.toggle('bad', error);
      hint.textContent = text;
    }

    function selected() {
      return sel ? letters[sel.side].slice(sel.lo, sel.hi + 1).join('') : '';
    }

    function mark() {
      all('.letters button').forEach(b => {
        const i = +b.dataset.index;
        b.setAttribute('aria-pressed', String(!!sel && sel.side === +b.dataset.side && i >= sel.lo && i <= sel.hi));
      });
    }

    function selectRange(side, a, b) {
      sel = { side, lo: Math.min(a, b), hi: Math.max(a, b) };
      mark();
      say('已选「' + selected() + '」，拖入或点击' + (side ? '下排红格' : '上排绿格'));
    }

    function drawWords() {
      letters = source.map(chars);
      all('.letters').forEach((box, side) => {
        box.replaceChildren();
        box.hidden = editing;
        box.classList.toggle('long', letters[side].length > 6);
        letters[side].forEach((c, i) => {
          const b = button(c === ' ' ? '␣' : c, captions[side] + '第' + (i + 1) + '个字符 ' + c, '', e => {
            if (e.detail !== 0)
              return;
            const start = sel && sel.side === side ? sel.lo : i;
            selectRange(side, start, i);
          });
          b.dataset.index = i;
          b.dataset.side = side;
          b.onpointerdown = e => begin(e, side, i, null);
          box.append(b);
        });
      });
      mark();
      q('[data-change]').textContent = '编辑文字';
    }

    function keep() {
      undo.push({ cols: cols.map(c => c.slice()), breaks: breaks.slice(), enabled: enabled.checked });
      if (undo.length > 40)
        undo.shift();
    }

    function size(side) {
      return cols.filter(c => c[side] !== null).length;
    }

    function field(side, i) {
      const text = cols[i][side];
      if (text === null)
        return make('div', 'empty-slot');
      const cell = make('div', 'cell ' + colors[side] + (text ? '' : ' empty'));
      cell.dataset.row = side;
      cell.dataset.col = i;
      const b = button(text || '拖入这里', captions[side] + '格 ' + (i + 1) + ' ' + (text || '空'), 'target', () => {
        if (editing || gesture)
          return;
        if (sel)
          place({ side: sel.side, text: selected(), from: null }, side, i);
        else
          say('先在上方选字，或拖动已填的格子换位。');
      });
      if (text)
        b.onpointerdown = e => begin(e, side, null, i);
      cell.append(b, make('span', 'num', i + 1));
      if (text)
        cell.append(button('×', '清除第' + (i + 1) + '列' + captions[side], 'remove', () => {
          keep();
          cols[i][side] = '';
          cols[i][side + 2] = null;
          drawGrid();
          say('已清除，可撤销。');
        }));
      return cell;
    }

    function drawGrid() {
      grid.replaceChildren();
      cols.forEach((pair, i) => {
        const col = make('div', 'column');
        col.append(field(0, i), field(1, i));
        grid.append(col);
      });
      if (!cols.length)
        grid.append(make('small', '', '未设置独立词条，可直接在下方分段。'));
      all('.adjust>div').forEach((row, s) => {
        row.querySelector('span').textContent = size(s) + ' 格';
        row.querySelector('[data-less]').disabled = editing || !size(s);
        row.querySelector('[data-add]').disabled = editing || size(s) >= 48;
      });
      q('[data-clear]').disabled = editing || !cols.some(([a, b]) => a || b);
      grid.inert = editing;
      q('.lower').inert = editing;
      preview();
    }

    function validPairs() {
      const seen = new Set(), pairs = [];
      for (const [a, b] of cols) {
        const key = JSON.stringify([a, b]);
        if (!a?.trim() || !b?.trim() || a === b || seen.has(key))
          continue;
        seen.add(key);
        pairs.push([a, b]);
      }
      return pairs;
    }

    function preview() {
      const pairs = validPairs(), box = q('.matches');
      box.replaceChildren();
      for (const [a, b] of pairs) {
        const item = make('span', 'map');
        item.append(make('b', '', a), make('i', '', '→'), make('em', '', b));
        box.append(item);
      }
      if (!pairs.length)
        box.append(make('small', '', '暂无配对，不影响分段上屏'));
      const n = cols.filter(([a, b]) => !!a !== !!b).length;
      q('.count').textContent = n ? n + ' 个单边格不入库' : pairs.length + ' 组';
      q('[data-follow]').disabled = !cols.some(c => c[1]);
      q('[data-back]').disabled = editing || !undo.length;
      const leak = parts.some(t => !t.trim()) || parts.join('') !== source[1];
      notice.textContent = leak ? '请合并空白段。' :
        pairs.length + ' 条配对 · ' + (parts.length > 1 ? parts.length + ' 段上屏' : '整句上屏');
      save.disabled = editing || leak;
      guardEntry();
      trackEditor();
    }

    function currentParts() {
      const out = [''];
      letters[1].forEach((ch, i) => {
        if (enabled.checked && breaks.includes(i))
          out.push('');
        out[out.length - 1] += ch;
      });
      return out;
    }

    function drawSegments() {
      const area = q('.cuts'), seq = q('.pieces');
      area.replaceChildren();
      seq.replaceChildren();
      parts = currentParts();
      letters[1].forEach((c, i) => {
        const token = make('div', 'token');
        token.append(make('span', '', c === ' ' ? '␣' : c));
        if (i + 1 < letters[1].length) {
          const on = enabled.checked && breaks.includes(i + 1);
          const b = button(on ? '│' : '·', '第' + (i + 1) + '个字后' + (on ? '合并' : '分段'), 'cut', () => {
            keep();
            if (!enabled.checked)
              breaks = [];
            enabled.checked = true;
            if (on)
              breaks = breaks.filter(n => n !== i + 1);
            else {
              breaks.push(i + 1);
              breaks.sort((a, b) => a - b);
            }
            drawSegments();
          });
          b.setAttribute('aria-pressed', String(on));
          token.append(b);
        }
        area.append(token);
      });
      q('.numParts').textContent = parts.length === 1 ? '整句上屏' : parts.length + ' 段';
      q('[data-all]').disabled = parts.length === letters[1].length;
      q('[data-none]').disabled = parts.length === 1;
      resetTrial();
      preview();
    }

    function useRed() {
      const boundaries = new Set(), text = letters[1];
      for (const row of cols) {
        if (!row[1])
          continue;
        const n = chars(row[1]).length, start = row[3];
        if (!Number.isInteger(start) || text.slice(start, start + n).join('') !== row[1])
          continue;
        if (start > 0)
          boundaries.add(start);
        if (start + n < text.length)
          boundaries.add(start + n);
      }
      keep();
      enabled.checked = true;
      breaks = [...boundaries].sort((a, b) => a - b);
      drawSegments();
      say('已按红格位置切分，格外文字原样保留。');
    }
    const input = q('.chat input'), screen = q('.screen'), keys = all('.keys button');
    let pick = 1, buffer = '', wholeOnly = false;
    let trialRows = [], rewriteNumber = 0;
    const spelling = () => pinyin.value.trim().replace(/\s/g, '').toLowerCase() || source[0];
    // 方向键改选普通项时，空格始终选当前项。也不抢用户自定义的撤回或取消键。
    const autoPick = () => profile.autoSegment && rewriteNumber > 0 && pick === rewriteNumber &&
      profile.keys[3] !== 'Space' && profile.keys[4] !== 'Space';

    // 设置页没有连接实时拼音引擎。只试当前这条替写，普通项取自原词、
    // 已保存的同音词和原词前缀。候选不足时保持原样，不重复填充。
    function prepareTrialRows() {
      const [original, target] = source;
      const normal = [];
      const seen = new Set([target]);
      function offer(text, label) {
        if (!text || seen.has(text) || normal.length === slotsPerPage) return;
        seen.add(text);
        normal.push({text, label});
      }

      offer(original, '正常整句');
      const han = /^\p{Script=Han}+$/u.test(original);
      if (/^[A-Z]+$/.test(original)) offer(original.toLowerCase(), '正常输入');
      if (han && original.length > 1) {
        let length = Math.min(original.length - 1, 3);
        for (; length > 0; length--) {
          const prefix = original.slice(0, length);
          if (records.some(r => r.word === prefix)) break;
        }
        offer(original.slice(0, length || 2), '正常短词');
      }
      const py = spelling();
      if (/^[a-z]+$/.test(py)) {
        for (const record of records) {
          if (record.py === py) offer(record.word, '正常输入');
          if (normal.length === slotsPerPage) break;
        }
      }
      if (han) {
        for (let i = 1; i < original.length && normal.length < slotsPerPage; i++)
          offer(original.slice(0, i), '正常短词');
      }
      trialRows = normal.slice(0, profile.normalCount);
      rewriteNumber = 0;
      if (profile.normalCount < slotsPerPage)
        rewriteNumber = trialRows.push({text:target, label:'整句替写'});
      trialRows.push(...normal.slice(profile.normalCount, slotsPerPage - 1));
    }

    function resetTrial() {
      phase = 'menu';
      prepareTrialRows();
      pick = rewriteNumber || 1;
      step = 0;
      messages = [];
      buffer = source[0];
      wholeOnly = false;
      drawTrial();
    }

    function focusChat() {
      input.focus({ preventScroll: true });
      if (phase === 'menu' && !tutorial)
        input.select();
    }

    function hit(k) {
      press(k);
      focusChat();
    }

    function drawTrial() {
      if (tutorial && !tutorial.chatting) return;
      const total = parts.length, partsText = parts.join('｜'), n = step + 1;
      const seq = q('.pieces'), sent = q('.sent');
      screen.replaceChildren();
      seq.replaceChildren();
      sent.replaceChildren();
      const showProgress = !wholeOnly && ['piece', 'closed', 'opened', 'complete'].includes(phase);
      parts.forEach((v, i) => {
        const sentAlready = showProgress && i < messages.length;
        const now = showProgress && i === step && phase !== 'complete';
        const row = make('div', 'part' + (sentAlready ? ' done' : now ? ' active' : ''));
        let desc = sentAlready ? '已发送' : now ? (phase === 'piece' ? '输入框中' : '等待提取') : (phase === 'confirm' && i === 0) ? '等待上屏' : '';
        if (wholeOnly)
          desc = phase === 'complete' ? '整句已发' : '已合并';
        row.append(make('small', '', i + 1), make('span', '', v), make('small', '', desc));
        seq.append(row);
      });
      seq.classList.toggle('many', parts.length > 5);
      const [send, commit, split, , , next] = profile.keys;
      function setKeys(labels, recommended, bindings = [split, commit, send]) {
        keys.forEach((b, i) => {
          b.disabled = !labels[i];
          b.dataset.key = bindings[i];
          b.classList.toggle('suggest', i === recommended);
          b.querySelector('kbd').textContent = displayKey(bindings[i]);
          b.querySelector('small').textContent = labels[i] || '—';
        });
      }
      function showFrame(packet, desc, actions = []) {
        const mount = make('div', 'snap'), img = make('img');
        img.alt = desc;
        img.draggable = false;
        mount.append(img);
        actions.forEach(([start, height, k, label]) => {
          const overlay = button('', label, 'zone', () => hit(k));
          overlay.style.top = start + '%';
          overlay.style.height = height + '%';
          mount.append(overlay);
        });
        screen.append(mount);
        previewImage('trial', packet, img);
      }
      const shut = phase === 'closed' || phase === 'complete';
      q('.chat').classList.toggle('closed', shut);
      input.readOnly = shut || phase === 'confirm';
      input.placeholder = phase === 'confirm' ? '待确认，尚未上屏' :
        phase === 'closed' ? '按 Enter 打开聊天框' :
          phase === 'complete' ? '本次试打结束' :
            phase === 'opened' ? '按' + displayKey(next) + '提取下一段' : '输入原词试打';
      input.value = phase === 'confirm' ? '' : phase === 'whole' || phase === 'piece' ? gameText(buffer) : buffer;
      q('.trial-normal-only').hidden = !!rewriteNumber || phase !== 'menu';
      if (phase === 'menu') {
        // 与 GameCandidateWindow.Render 的 1920×1080 预览行高和金色分隔线对齐。
        const auto = autoPick();
        const gap = rewriteNumber ? 9 : 0;
        const height = 35 + 6 + 28 * trialRows.length + gap + (auto ? 84 : 0);
        const zones = trialRows.map(({text}, i) => {
          const y = 35 + 3 + 28 * i + (i + 1 >= rewriteNumber ? gap : 0);
          return [y * 100 / height, 28 * 100 / height, String(i + 1), '选择' + text];
        });
        const texts = trialRows.map(row => row.text);
        const packet = { type: 'preview', raw: spelling(), texts, labels: trialRows.map(row => row.label), selected: pick - 1 };
        if (auto)
          Object.assign(packet, { autoCount: total, autoPreview: partsText, allowOriginal: true });
        showFrame(packet, texts.join('、'), zones);
        if (rewriteNumber) {
          const spaceLabel = auto ? (total > 1 ? '填入首段' : '填入替写') :
            (pick === rewriteNumber ? '选中替写' : '选中普通词');
          setKeys(['选原词', spaceLabel, '选替写'], 1, ['1', 'Space', String(rewriteNumber)]);
        } else {
          const several = trialRows.length > 1;
          setKeys([several ? '上一项' : '', '选中普通词', several ? '下一项' : ''],
            1, ['ArrowUp', 'Space', 'ArrowDown']);
        }
      }
      else if (phase === 'confirm') {
        const auto = autoPick() && split !== 'Space';
        showFrame({
          type: 'progress', phase: auto ? 'autoConfirm' : 'confirm', index: total, total, text: partsText, detail: source[1]
        }, '待确认 ' + partsText, [
          [36, 16, split, '分段上屏'], [52, 15, auto ? 'Space' : commit, auto ? '填入首段' : '整句上屏'], [67, 15, send, '整句并回车']
        ]);
        if (auto)
          setKeys(['分段上屏', '填入首段', '整句发送'], 1, [split, 'Space', send]);
        else
          setKeys(['上屏首段', '整句上屏', '整句发送'], 0);
      }
      else if (phase === 'piece') {
        showFrame({
          type: 'progress', phase: n === total ? 'done' : 'sent', index: n, total, text: buffer, detail: parts[n] || ''
        }, '第 ' + n + ' 段已上屏 ' + buffer);
        setKeys(['', '', '发送本段'], 2);
      }
      else if (phase === 'opened' || phase === 'closed') {
        showFrame({
          type: 'progress', phase: 'ready', index: n, total, text: parts[step], detail: ''
        }, '等待提取第 ' + n + ' 段 ' + parts[step]);
        if (phase === 'closed')
          setKeys(['', '', '打开聊天'], 2);
        else
          setKeys(['', '提取本段', ''], 1, [split, next, send]);
      }
      else if (phase === 'complete') {
        screen.append(make('div', 'resultText', '试打完成 · ' + messages.length + ' 条模拟消息'));
        setKeys(['', '', '再试一次'], 2);
      }
      else if (phase === 'whole') {
        screen.append(make('div', 'resultText', '整句已上屏，按 Enter 模拟发送'));
        setKeys(['', '', '发送整句'], 2);
      }
      else {
        screen.append(make('div', 'resultText', '输入「' + source[0] + '」试选'));
        setKeys(['', '', buffer ? '发送' : ''], 2);
      }
      for (const text of messages) {
        const item = make('div', '');
        item.append(make('small', '', '[队伍]'), make('span', '', gameText(text)));
        sent.append(item);
      }
      sent.classList.toggle('complete', phase === 'complete');
      sent.hidden = !messages.length;
      if (tutorial) tutorial.promptChat(phase, step, parts);
    }

    function pickResult(alt) {
      wholeOnly = !alt || parts.length === 1;
      phase = wholeOnly ? 'whole' : 'confirm';
      buffer = alt ? source[1] : trialRows[pick - 1].text;
    }

    function firstPiece() {
      phase = 'piece';
      step = 0;
      buffer = parts[0];
    }

    q('[data-try-rewrite]').onclick = () => {
      pickResult(true);
      drawTrial();
      focusChat();
    };

    function press(k) {
      if (editing || (tutorial && !tutorial.accepts(k)))
        return;
      const [send, commit, split, undoKey, cancel, next] = profile.keys;
      if (k === cancel && phase !== 'menu') {
        resetTrial();
        return;
      }
      if (phase === 'menu') {
        if (k === 'ArrowUp' || k === 'ArrowDown') {
          const delta = k === 'ArrowUp' ? -1 : 1;
          pick = (pick - 1 + delta + trialRows.length) % trialRows.length + 1;
        } else if (k === 'Space' || (/^[1-6]$/.test(k) && +k <= trialRows.length)) {
          if (k !== 'Space') pick = +k;
          pickResult(pick === rewriteNumber);
          if (k === 'Space' && autoPick() && !wholeOnly) firstPiece();
        } else return;
      }
      else if (phase === 'confirm') {
        if (k === undoKey) {
          resetTrial();
          return;
        }
        if (k === split || (k === 'Space' && autoPick()))
          firstPiece();
        else if (k === commit || k === send) {
          wholeOnly = true;
          if (k === send) {
            messages.push(source[1]);
            phase = 'complete';
            buffer = '';
          }
          else {
            phase = 'whole';
            buffer = source[1];
          }
        }
        else
          return;
      }
      else if (phase === 'piece' && k === send) {
        messages.push(buffer);
        buffer = '';
        step++;
        phase = step < parts.length ? 'closed' : 'complete';
      }
      else if (phase === 'closed' && k === send)
        phase = 'opened';
      else if (phase === 'opened' && k === next) {
        buffer = parts[step];
        phase = 'piece';
      }
      else if ((phase === 'whole' || phase === 'typing') && k === send && buffer) {
        messages.push(buffer);
        buffer = '';
        phase = 'complete';
      }
      else if (phase === 'complete' && k === send) {
        resetTrial();
        return;
      }
      else
        return;
      drawTrial();
    }
    keys.forEach(b => b.onclick = () => hit(b.dataset.key));
    input.onkeydown = e => {
      if (editing || e.isComposing || e.metaKey)
        return;
      const k = keyName(e);
      const active = keys.some(b => b.dataset.key === k && !b.disabled);
      if (!active && k !== profile.keys[4] &&
        !(phase === 'menu' && (['ArrowDown', 'ArrowUp'].includes(k) || /^[1-6]$/.test(k))) &&
        !(phase === 'confirm' && (k === profile.keys[3] || k === profile.keys[1])))
        return;
      e.preventDefault();
      if (!e.repeat)
        press(k);
    };
    input.oninput = e => {
      if (e.isComposing)
        return;
      const caret = input.selectionStart;
      buffer = input.value;
      if (buffer === source[0] || buffer === spelling().replace(/ /g, '')) {
        phase = 'menu';
        pick = rewriteNumber || 1;
      }
      else {
        phase = 'typing';
        wholeOnly = false;
      }
      step = 0;
      messages = [];
      drawTrial();
      input.setSelectionRange(caret, caret);
    };
    input.oncompositionend = () => input.oninput({ isComposing: false });
    q('[data-replay]').onclick = () => {
      resetTrial();
      focusChat();
    };
    q('[data-follow]').onclick = useRed;
    q('[data-all]').onclick = () => {
      keep();
      enabled.checked = true;
      breaks = letters[1].slice(1).map((_, n) => n + 1);
      drawSegments();
    };
    q('[data-none]').onclick = () => {
      keep();
      breaks = [];
      drawSegments();
    };
    enabled.onchange = () => {
      keep();
      undo[undo.length - 1].enabled = !enabled.checked;
      drawSegments();
    };

    function place(part, side, i) {
      if (part.side !== side) {
        say('颜色不匹配。原词进绿格，替写词进红格。', true);
        return;
      }
      if (part.from === i)
        return;
      keep();
      const start = part.from === null ? sel.lo : cols[part.from][side + 2];
      if (part.from !== null) {
        cols[part.from][side] = cols[i][side];
        cols[part.from][side + 2] = cols[i][side + 2];
      }
      cols[i][side] = part.text;
      cols[i][side + 2] = start;
      sel = null;
      mark();
      drawGrid();
      say(side === 1 ? '红格已调整，可点「按红格切分」套用。' : '已调整原词格，分段保持不变。');
    }

    function begin(e, side, i, from) {
      if (!e.isPrimary || e.button !== 0 || editing || gesture)
        return;
      e.preventDefault();
      const inside = from === null && sel && sel.side === side && sel.lo <= i && i <= sel.hi;
      gesture = { id: e.pointerId, side, anchor: i, from, x: e.clientX, y: e.clientY, moved: false, drag: false, inside: !!inside, edge: i };
      if (from === null && !inside)
        selectRange(side, i, i);
      pane.setPointerCapture(e.pointerId);
    }

    function clearHover() {
      all('.cell.over,.cell.wrong').forEach(b => b.classList.remove('over', 'wrong'));
    }

    function move(e) {
      const g = gesture;
      if (!g || e.pointerId !== g.id)
        return;
      const x = e.clientX, y = e.clientY;
      if (Math.hypot(x - g.x, y - g.y) < 4 && !g.moved)
        return;
      g.moved = true;
      const under = document.elementFromPoint(x, y);
      if (!g.drag && g.from === null) {
        const src = all('.letters')[g.side], rect = src.getBoundingClientRect();
        // A diagonal trip to a slot must not shrink the highlighted range
        // when the pointer passes over the previous letter on its way down.
        const leaving = Math.abs(y - g.y) > 7 && src.offsetHeight < 68;
        if (!leaving && y >= rect.top - 3 && y <= rect.bottom + 3) {
          if (x >= rect.left && x <= rect.right) {
            const hit = under?.closest('.letters button');
            if (hit && +hit.dataset.side === g.side && +hit.dataset.index !== g.edge) {
              g.edge = +hit.dataset.index;
              if (!g.inside || g.edge < sel.lo || g.edge > sel.hi) {
                g.inside = false;
                selectRange(g.side, g.anchor, g.edge);
              }
            }
          }
          return;
        }
      }
      if (!g.drag) {
        g.drag = true;
        g.text = g.from === null ? selected() : cols[g.from][g.side];
        ghost.className = 'ghost ' + colors[g.side];
        ghost.textContent = g.text;
        ghost.hidden = false;
      }
      const rect = pane.getBoundingClientRect();
      ghost.style.left = Math.max(0, Math.min(rect.width - ghost.offsetWidth - 4, x - rect.left + 10)) + 'px';
      ghost.style.top = Math.max(0, Math.min(rect.height - ghost.offsetHeight - 4, y - rect.top - 36)) + 'px';
      clearHover();
      const cell = under?.closest('.cell');
      if (cell && grid.contains(cell))
        cell.classList.add(+cell.dataset.row === g.side ? 'over' : 'wrong');
    }

    function end(e, cancel = false) {
      const g = gesture;
      if (!g || e.pointerId !== g.id)
        return;
      if (!cancel)
        move(e);
      gesture = null;
      ghost.hidden = true;
      clearHover();
      if (pane.hasPointerCapture(g.id))
        pane.releasePointerCapture(g.id);
      if (cancel)
        return;
      const cell = document.elementFromPoint(e.clientX, e.clientY)?.closest('.cell');
      if (g.drag) {
        if (cell && grid.contains(cell))
          place(g, +cell.dataset.row, +cell.dataset.col);
        else
          say('没有放入格子，内容未改变。');
      }
      else if (g.from !== null && sel)
        place({ side: sel.side, text: selected(), from: null }, g.side, g.from);
      else if (!g.moved && g.from === null)
        selectRange(g.side, g.anchor, g.anchor);
    }
    pane.addEventListener('pointermove', move);
    pane.addEventListener('pointerup', e => end(e));
    pane.addEventListener('pointercancel', e => end(e, true));
    pane.addEventListener('lostpointercapture', e => end(e, true));
    all('[data-add]').forEach((b, s) => b.onclick = () => {
      keep();
      const i = size(s);
      if (!cols[i])
        cols.push([null, null, null, null]);
      cols[i][s] = '';
      drawGrid();
      say('仅增加了一个' + captions[s] + '格，另一行保持不变。');
    });
    all('[data-less]').forEach((b, s) => b.onclick = () => {
      keep();
      const i = size(s) - 1;
      cols[i][s] = null;
      cols[i][s + 2] = null;
      if (cols[i][1 - s] === null)
        cols.pop();
      drawGrid();
      say('仅移除了末尾的' + captions[s] + '格，可撤销。');
    });
    q('[data-clear]').onclick = () => {
      keep();
      cols = cols.map(([a, b]) => [a === null ? null : '', b === null ? null : '', null, null]);
      drawGrid();
      say('上面的词条已清空，下方仍可分段试打。');
    };
    q('[data-back]').onclick = () => {
      const prev = undo.pop();
      if (!prev)
        return;
      cols = prev.cols;
      breaks = prev.breaks;
      enabled.checked = prev.enabled;
      drawGrid();
      drawSegments();
      say('已撤销上一步。');
    };
    const newForm = q('.new-entry'), from = q('[data-from]'), to = q('[data-to]'), group = q('.group-select'), pinyin = q('[data-py]'), protect = q('[data-protected]'), expand = q('[data-expand]'), exit = q('.draft-exit');

    function trackEditor() {
      if (tutorial) {
        tutorial.guideEntry(editing, cols, parts);
        return;
      }
      editorDirty = !!context.baseline && signature() !== context.baseline;
      notifyChanges();
    }

    function guardEntry() {
      const a = missingList(from.value), b = protect.checked ? [] : missingList(to.value), bad = [...new Set([...a, ...b])];
      const hint = q('.entry-issue');
      from.setAttribute('aria-invalid', String(!!a.length));
      to.setAttribute('aria-invalid', String(!!b.length));
      const rows = [], alt = protect.checked ? '' : to.value;
      if (a.length || (editing && !alt && from.value))
        rows.push([alt ? '原词预览' : '局内预览', from.value]);
      if (alt && (editing || b.length))
        rows.push([rows.length ? '替写预览' : '局内预览', alt]);
      showCoverage(hint, rows, bad, context.o ? '修改后才能保存' : '无法添加');
      if (bad.length)
        save.disabled = true;
      return !!bad.length;
    }

    function updateInputs() {
      to.disabled = protect.checked;
      const filled = !!(from.value.trim() && to.value.trim() && !protect.checked);
      expand.disabled = !filled;
      q('.meta-bottom small').textContent = protect.checked ? '已保护的原词保留原文。' : filled ? '可直接保存整句，也可在本页设置分段。' : '有替写时可在本页配对和试打。';
      const requiresRewrite = !!context.r || (!protect.checked && !pinyin.value.trim());
      save.disabled = !from.value.trim() || (requiresRewrite && !to.value.trim());
      const missing = guardEntry();
      if (missing) {
        expand.disabled = true;
        q('.meta-bottom small').textContent = '请修改下方标出的字符。';
      }
      if (missing) notice.textContent = '含对局字体缺少的字符，暂不能保存。';
      else if (save.disabled) notice.textContent = context.r ? '请填写替写结果。' : '请填写原词，再添加替写、拼音或勾选保护词。';
      else notice.textContent = '保存后写入个人词库。';
      exit.hidden = true;
      trackEditor();
    }

    function setWordMode(isEditing) {
      editing = isEditing;
      q('main').hidden = editing;
      newForm.hidden = !editing;
      q('[data-change]').hidden = editing;
      q('.meta-extra').hidden = !!context.r;
      from.readOnly = !!context.r;
      group.disabled = !!context.r;
      q('header h2').textContent = context.o ? '编辑替写' : context.r ? '添加替写' : '新增词条';
      q('.where').textContent = groupName(+group.value);
      if (editing)
        updateInputs();
      else {
        window.scrollTo(0, 0);
        drawWords();
        drawGrid();
        drawSegments();
        say('拖入同色格可建立独立词条，也可以直接在下方分段。');
      }
    }

    function applyText() {
      const words = [from.value.trim(), to.value.trim()];
      if (!words[0] || !words[1] || protect.checked)
        return false;
      if (words[0] === words[1]) {
        notice.textContent = '原词和替写结果不能相同。';
        return false;
      }
      if (words[0] !== source[0] || words[1] !== source[1]) {
        cols = [['', '', null, null]];
        breaks = [];
        enabled.checked = true;
        undo = [];
        sel = null;
      }
      source = words;
      return true;
    }

    function signature() {
      return JSON.stringify([from.value, to.value, group.value, pinyin.value, protect.checked, enabled.checked, breaks, cols]);
    }
    launch = (r, o, go) => {
      context = { r, o, baseline: null };
      groupEdit = null;
      meta = false;
      revision = null;
      exit.hidden = true;
      const list = groupList;
      group.replaceChildren();
      list.forEach(g => group.add(new Option(g.name, g.id)));
      group.value = String(r?.group || gid || groupList[0].id);
      from.value = r?.word || (/^[\u3400-\u9fff]+$/.test(search.value) ? search.value : '');
      to.value = o?.text || '';
      pinyin.value = r?.py || '';
      protect.checked = !r && filter === 3;
      source = [from.value, to.value];
      cols = o?.grid ? o.grid.map(c => c.slice()) : [['', '', null, null]];
      undo = [];
      sel = null;
      gesture = null;
      breaks = o?.cuts.slice() || [];
      enabled.checked = o ? o.enabled : true;
      q('header h2').textContent = o ? '编辑替写' : r ? '添加替写' : '新增词条';
      home.hidden = true;
      editor.hidden = false;
      window.scrollTo(0, 0);
      setWordMode(!o);
      context.baseline = signature();
      if (go) {
        q('header h2').textContent = '试打替写';
        focusChat();
      }
      else if (!o)
        (r ? to : from).focus({ preventScroll: true });
    };
    [from, to, pinyin, protect, group].forEach(x => x.oninput = () => {
      if (!editing && [from, to, protect].includes(x))
        setWordMode(true);
      if (editing)
        updateInputs();
      else
        trackEditor();
    });
    q('[data-change]').onclick = () => {
      setWordMode(true);
      to.focus({ preventScroll: true });
    };
    expand.onclick = () => {
      if (applyText())
        setWordMode(false);
    };

    function closePage() {
      editorDirty = false;
      context = null;
      previews.delete('trial');
      screen.replaceChildren();
      editor.hidden = true;
      home.hidden = false;
      exit.hidden = true;
      editing = false;
      notifyChanges();
    }

    function abandon() {
      closePage();
      render();
      info('已返回词库，未更改词条。');
    }
    q('.back-home').onclick = () => {
      if (context.baseline === signature()) {
        abandon();
        return;
      }
      exit.hidden = false;
      notice.textContent = '有未保存的修改。';
    };
    q('[data-stay]').onclick = () => {
      exit.hidden = true;
      if (editing)
        updateInputs();
      else
        preview();
    };
    q('[data-abandon]').onclick = abandon;

    function storeEntry() {
      if (tutorial) {
        if (!save.disabled && !editing) tutorial.savedEntry();
        return;
      }
      const { r, o } = context;
      const a = from.value.trim(), b = protect.checked ? '' : to.value.trim(), p = pinyin.value.toLowerCase().replace(/\s/g, ''), id = +group.value;
      const error = t => {
        notice.classList.remove('ok');
        notice.textContent = t;
      };
      if (guardEntry())
        return;
      if (r && !b) return error('请填写替写结果。');
      if (!a || !b && !p && !protect.checked)
        return error('填写原词，再填替写或拼音，或勾选保护词。');
      if (p && !/^[a-z]+$/.test(p))
        return error('拼音请使用英文字母。');
      if (b === a)
        return error('原词和替写结果不能相同。');
      if (!r && records.some(e => e.word === a && e.group === id))
        return error('同一词库已有此原词，请返回后选中它，点击「添加替写」。');
      if (b && r?.items.some(x => x !== o && x.text === b))
        return error('已有相同替写，修改后再保存。');
      if (b && !applyText())
        return;
      const parent = r ? { ...r, items: r.items.slice() } : { word: a, group: id, py: p, protected: protect.checked, items: [] };
      const owned = parent.group;
      const prior = o?.grid || [];
      const pairs = b ? validPairs().filter(([key, target]) => (key !== a || target !== b) && !prior.some(pair => pair[0] === key && pair[1] === target)) : [];
      if (pairs.some(([x, y]) => missingList(x, y).length))
        return error('配对含有局内缺字，无法添加。');
      if (b && enabled.checked && breaks.length) {
        const split = chars(b);
        const indexes = [0, ...breaks, split.length];
        if (indexes.slice(1).some((last, i) => !split.slice(indexes[i], last).join('').trim())) {
          return error('请先合并空白段。');
        }
      }
      let result = null, added = 0;
      const updated = r ? records.map(row => row === r ? parent : row) : [parent, ...records];
      if (b) {
        result = { text: b, cuts: breaks.slice(), grid: cols.map(c => c.slice()), enabled: enabled.checked };
        if (o)
          parent.items.splice(parent.items.indexOf(o), 1, result);
        else
          parent.items.push(result);
        // 完整同列配对新增独立词条，已存在的词条保留原来的分段和顺序。
        for (const [key, target] of pairs) {
          let index = updated.findIndex(x => x.group === owned && x.word === key);
          if (index === -1) {
            index = updated.push({ word: key, py: '', group: owned, protected: false, items: [] }) - 1;
          }
          const dest = updated[index];
          if (dest.protected || dest.items.some(v => v.text === target))
            continue;
          if (dest === parent)
            dest.items.push(item(target));
          else
            updated[index] = { ...dest, items: [...dest.items, item(target)] };
          added++;
        }
      }
      persist({ records: updated }, () => {
        highlight = result;
        closePage();
        reveal(parent);
        savedNotice('「' + a + '」' + (added ? '，新增 ' + added + ' 条独立配对' : ''));
      });
    }
    save.onclick = storeEntry;
    openTutorial = () => {
      home.hidden = true;
      tutorial = createTutorial({
        shell, selectRange, hit, close: () => bridge.postMessage({ type: 'closeTutorial' }),
        start: () => launch(null, null, false),
        showCandidates: () => {
          resetTrial();
          input.value = spelling();
          focusChat();
        }
      });
    };
    for (const x of [from, to, pinyin])
      x.onkeydown = e => {
        if (!e.isComposing && e.key === 'Enter' && !save.disabled)
          storeEntry();
      };
    shell.addEventListener('keydown', e => {
      if (tutorial || e.key !== 'Escape' || e.isComposing || editor.hidden || e.target === input)
        return;
      if (!exit.hidden)
        q('[data-stay]').click();
      else
        q('.back-home').click();
    });
  })();
  if (!bridge) {
    info('请从马头输入法托盘菜单打开设置。');
    return;
  }
  bridge.addEventListener('message', receive);
  bridge.postMessage({ type: 'load' });
})();
