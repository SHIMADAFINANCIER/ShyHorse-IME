// Build a preview and the exact profile patch for confirmation. Input rows
// come from ProfileCodec, which enforces one entry per (group, word).
function planLibraryMerge(groups, records, targetId, sourceIds, prefer = false) {
  const ids = new Set(groups.map(g => g.id));
  if (!Array.isArray(sourceIds) || ids.size !== groups.length ||
      groups.some(g => !Number.isInteger(g.id) || g.id <= 0 || g.id > 2147483647) ||
      !ids.has(targetId))
    throw new RangeError('请选择有效的目标词库和来源词库。');
  const sources = new Set(sourceIds);
  for (const id of sources)
    if (id === targetId || !ids.has(id)) throw new RangeError('来源词库不存在或与目标词库相同。');

  const targets = new Map(), byWord = new Map();
  for (const row of records) {
    if (!ids.has(row.group)) throw new RangeError('词条所属的词库不存在，请重新打开设置。');
    if (row.group === targetId) targets.set(row.word, row);
    if (!sources.has(row.group)) continue;
    if (!byWord.has(row.word)) byWord.set(row.word, []);
    byWord.get(row.word).push(row);
  }

  let added = 0, combined = 0, duplicates = 0;
  const conflicts = [], keep = new Set(), resolved = new Map();
  for (const [word, incoming] of byWord) {
    // Use record order, independent of the order in which boxes were ticked.
    const target = targets.get(word), first = target || incoming[0];
    const choices = new Map(first.items.map(item => [item.text, item]));
    const reasons = new Set();
    const start = target ? 0 : 1;
    let py = first.py, enriched = 0;
    for (let i = start; i < incoming.length; i++) {
      const row = incoming[i], oldPy = py, oldSize = choices.size;
      if (py && row.py && row.py !== py) reasons.add('拼音不同');
      if (!py) py = row.py;
      if (row.protected !== first.protected) reasons.add('保护词状态不同');
      for (const item of row.items) {
        const prior = choices.get(item.text);
        if (!prior) {
          choices.set(item.text, item);
          continue;
        }
        if (prior.enabled !== item.enabled) reasons.add('相同替写的分段开关不同');
        if (JSON.stringify(prior.cuts) !== JSON.stringify(item.cuts)) reasons.add('相同替写的分段位置不同');
        if (JSON.stringify(prior.grid ?? null) !== JSON.stringify(item.grid ?? null))
          reasons.add('相同替写的配对格不同');
      }
      if (py !== oldPy || choices.size !== oldSize) enriched++;
    }

    const result = { ...first, group: targetId, py, items: [...choices.values()] };
    if (reasons.size) {
      conflicts.push({ word, reasons: [...reasons], rows: target ? [target, ...incoming] : incoming, result });
      // Withhold the entire word, including compatible rows from other
      // libraries. No source is consumed until its conflict is resolved.
      if (prefer !== true) {
        for (const row of incoming) keep.add(row.group);
        continue;
      }
    }
    resolved.set(word, { first, result });
    added += start;
    combined += enriched;
    duplicates += incoming.length - start - enriched;
  }

  // Replace the target in its original slot, or the earliest source if the
  // word is new. Entries from unselected libraries never move past each other.
  const merged = [];
  for (const row of records) {
    const match = resolved.get(row.word);
    if (!match || (row.group !== targetId && !sources.has(row.group))) merged.push(row);
    else if (row === match.first) merged.push(match.result);
  }
  const removed = [], remaining = [];
  const retained = groups.filter(g => {
    if (!sources.has(g.id)) return true;
    const retain = keep.has(g.id);
    (retain ? remaining : removed).push(g.id);
    return retain;
  });
  return { groups: retained, records: merged, added, combined, duplicates, conflicts,
    removed, remaining, total: targets.size + added };
}
