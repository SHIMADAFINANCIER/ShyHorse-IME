// The dialog only builds a local patch. Confirmation passes the same plan
// that produced the visible counts to the editor's guarded save/undo flow.
function openMergeDialog({ home, groups, records, gid, mk, div, small }, commit) {
  const dialog = home.querySelector('#merge-template').content.firstElementChild.cloneNode(true);
  const find = suffix => dialog.querySelector('.merge-' + suffix);
  const target = find('target'), sources = find('sources'), prefer = find('prefer');
  const all = find('all'), confirm = find('confirm'), conflicts = find('conflicts');
  const names = new Map(groups.map(g => [g.id, g.name]));
  const count = new Map(groups.map(g => [g.id, 0]));
  for (const row of records) count.set(row.group, count.get(row.group) + 1);
  const selected = new Set();
  let plan, page = 0;
  for (const g of groups) target.add(new Option(g.name + '　' + count.get(g.id) + ' 条', g.id));
  target.value = String(gid || groups[0].id);

  function renderSources() {
    selected.delete(+target.value);
    sources.replaceChildren();
    for (const g of groups) {
      if (g.id === +target.value) continue;
      const label = mk('label'), box = mk('input');
      box.type = 'checkbox';
      box.value = String(g.id);
      box.checked = selected.has(g.id);
      label.append(box, mk('span', '', g.name), small(count.get(g.id) + ' 条'));
      sources.append(label);
    }
    preview();
  }

  // Keep the stored cuts visible even for an inactive preset. Grid and cuts
  // describe different things, so show both when comparing conflicting rows.
  function version(row, title) {
    const el = div('merge-version');
    el.append(mk('strong', '', title), small((row.py || '未设拼音') + (row.protected ? ' · 保护词' : ' · 不保护')));
    for (const item of row.items) {
      const ends = [...item.cuts, item.text.length];
      const text = ends.map((end, i) => item.text.slice(i ? ends[i - 1] : 0, end)).join(' │ ');
      const choices = div('merge-choices');
      choices.append(div('merge-phrase', text + (item.enabled ? '' : '（分段关闭）')));
      if (item.grid?.length) {
        const grid = div('merge-grid');
        for (const [word, replacement, left, right] of item.grid) {
          const cell = div('');
          cell.append(mk('span', '', word || '—'), mk('span', '', replacement || '—'));
          cell.title = '原词起点 ' + (left == null ? '未指定' : left + 1) +
            ' · 替写起点 ' + (right == null ? '未指定' : right + 1);
          grid.append(cell);
        }
        choices.append(grid);
      }
      el.append(choices);
    }
    return el;
  }

  function showConflicts() {
    const list = find('list'), size = 5, pages = Math.ceil(plan.conflicts.length / size);
    list.replaceChildren();
    find('warning').textContent = plan.conflicts.length + ' 个原词有冲突';
    find('pages').hidden = pages < 2;
    find('page').textContent = (page + 1) + ' / ' + pages;
    find('back').disabled = page === 0;
    find('next').disabled = page + 1 >= pages;
    for (const { word, reasons, rows, result } of plan.conflicts.slice(page * size, (page + 1) * size)) {
      const entry = mk('details'), caption = mk('summary');
      caption.append(mk('strong', '', word), small(reasons.map(s => s.replace('相同替写的', '')).join('、')));
      entry.append(caption);
      entry.ontoggle = () => {
        if (!entry.open || entry.childElementCount > 1) return;
        for (const row of rows)
          entry.append(version(row, names.get(row.group) + (row.group === +target.value ? '（目标）' : '')));
        entry.append(version(result, '采用目标优先后的结果'));
      };
      list.append(entry);
    }
    list.scrollTop = 0;
  }

  function preview(reset = true) {
    // Consent for a conflict only applies to the currently visible selection.
    if (reset) { prefer.checked = false; page = 0; }
    const id = +target.value;
    confirm.disabled = true;
    plan = planLibraryMerge(groups, records, id, [...selected], prefer.checked);
    const { added, combined, duplicates, removed, remaining, total } = plan;
    all.textContent = selected.size === groups.length - 1 ? '取消全选' : '全选';
    find('total').textContent = count.get(id) + ' → ' + total + ' 个原词';
    find('added').textContent = added;
    find('combined').textContent = combined;
    find('duplicates').textContent = duplicates;
    find('duplicates').previousElementSibling.textContent = prefer.checked ? '未采用' : '重复跳过';
    conflicts.hidden = !plan.conflicts.length;
    if (!conflicts.hidden) {
      if (reset) showConflicts();
      find('explain').textContent = prefer.checked
        ? '保留所有不同替写。冲突设置以目标库为准，缺少时按原顺序取第一份。其余冲突设置将舍弃。'
        : '冲突词条留在各自的原库，其余正常合并。点击原词可对比设置。';
    }
    const result = find('result');
    result.replaceChildren();
    if (!selected.size) {
      result.append(div('', '勾选一本或多本词库，预览合并结果。'),
        small('同一原词的不同替写会合在一起，目标词库里的替写排在前面。'));
    } else {
      const summary = div('');
      summary.append('将 ', mk('b', '', selected.size + ' 本词库'), ' 并入「' + names.get(id) + '」');
      result.append(summary);
      if (removed.length)
        result.append(small('合并后移除空库「' + removed.map(i => names.get(i)).join('」「') + '」。'));
      if (remaining.length)
        result.append(small('「' + remaining.map(i => names.get(i)).join('」「') + '」会保留冲突词条。'));
    }
    confirm.disabled = !(removed.length || added || combined || duplicates);
    find('status').textContent = selected.size && confirm.disabled ? '所选词条均有冲突，暂时没有可合并的内容。'
      : '仅整理本机词库。保存后可在底栏撤销。';
  }

  target.onchange = () => { renderSources(); sources.scrollTop = 0; };
  sources.onchange = event => {
    const box = event.target;
    if (box.checked) selected.add(+box.value);
    else selected.delete(+box.value);
    preview();
  };
  all.onclick = () => {
    if (selected.size === groups.length - 1) selected.clear();
    else for (const g of groups) if (g.id !== +target.value) selected.add(g.id);
    renderSources();
  };
  prefer.onchange = () => preview(false);
  find('back').onclick = () => { page--; showConflicts(); };
  find('next').onclick = () => { page++; showConflicts(); };
  find('cancel').onclick = find('close').onclick = () => dialog.close();
  confirm.onclick = () => {
    if (!dialog.open || confirm.disabled) return;
    dialog.close();
    commit(plan, +target.value);
  };
  dialog.onclose = () => {
    dialog.remove();
    home.querySelector('.merge-group')?.focus({ preventScroll: true });
  };
  renderSources();
  home.append(dialog);
  dialog.showModal();
  target.focus();
}
