'use strict';
// Run with node tests/settings/LibraryMergeTest.js. Load the actual WebView
// script as a classic script, without adding a module dependency to settings.
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { join } = require('node:path');
const { runInThisContext } = require('node:vm');
const path = join(__dirname, '../../src/settings/LibraryMerge.js');
const plan = runInThisContext(readFileSync(path, 'utf8') + '\nplanLibraryMerge;', { filename: path });
const freeze = value => {
  if (value && typeof value === 'object') {
    Object.freeze(value);
    for (const child of Object.values(value)) freeze(child);
  }
  return value;
};
const choice = (text, enabled = false, cuts = [], grid = null) => ({ text, enabled, cuts, grid });
const row = (group, word, py = '', items = [], protect = false) => ({ group, word, py, items, protected: protect });
const groups = freeze([2, 3, 4, 7, 8, 9].map(id => ({ id, name: id === 2 ? '推荐词库' : '词库' + id })));
const counts = p => [p.added, p.combined, p.duplicates, p.total];
const target = row(2, '集合', '', [choice('快来')]);
const original = freeze([
  row(7, '集合', 'jihe', [choice('来集合', true, [1]), choice('快来')]),
  row(4, '集合', 'other', [], true),
  row(3, '视野'),
  target,
  row(3, '集合', 'jihe', [{ text: '快来', cuts: [], enabled: false }]),
  row(2, '后撤'),
  row(7, '视野', 'shiye', [choice('边草')]),
  row(9, '视野', 'shiye'),
  row(9, '信号', '', [], true)
]);
const sources = freeze([9, 7, 3, 8, 3]);
const p = plan(groups, original, 2, sources);
assert.deepEqual(counts(p), [2, 2, 2, 4]);
assert.deepEqual(p.removed, [3, 7, 8, 9]);
assert.deepEqual(p.remaining, []);
assert.deepEqual(p.conflicts, []);
assert.deepEqual(p.groups, [groups[0], groups[2]]);
assert.equal(p.groups[0], groups[0]); // Do not replace, rename or renumber even the legacy recommendation group.
assert.equal(p.records[0], original[1]);
assert.deepEqual(p.records, [
  original[1], row(2, '视野', 'shiye', [choice('边草')]),
  row(2, '集合', 'jihe', [choice('快来'), choice('来集合', true, [1])]),
  original[5], row(2, '信号', '', [], true)
]);
assert.deepEqual(plan(groups, original, 2, [3, 7, 8, 9]), p);

const first = choice('再开', false, [1], [['开', '开', 1, 1], [null, '再', null, 0]]);
const alternate = choice('再开', true, [], [['重', '再', 0, 0]]);
const mixed = freeze([
  row(7, '重开', 'zhongkai', [alternate, choice('再来一次')], true),
  row(7, '可以合并', 'keyi'),
  row(9, '重开', 'chongkai', [choice('重来')]),
  row(4, '重开', 'other'),
  row(3, '重开', 'chongkai', [first]),
  row(2, '重开', 'chongkai', [first]),
  row(3, '新词', '', [choice('先到')], true),
  row(7, '新词', 'xinci', [choice('补充')]),
  row(9, '新词', 'xinc', [choice('先到')], true)
]);
const safe = plan(groups, mixed, 2, sources);
assert.deepEqual(counts(safe), [1, 0, 0, 2]);
assert.deepEqual(safe.records, mixed.map((r, i) => i === 1 ? { ...r, group: 2 } : r));
assert.deepEqual(safe.removed, [8]);
assert.deepEqual(safe.remaining, [3, 7, 9]);
assert.equal(safe.conflicts.length, 2);
assert.deepEqual(safe.conflicts[0].rows, [mixed[5], mixed[0], mixed[2], mixed[4]]);
assert.deepEqual(safe.conflicts[0].reasons, [
  '拼音不同', '保护词状态不同', '相同替写的分段开关不同', '相同替写的分段位置不同', '相同替写的配对格不同'
]);
assert.deepEqual(safe.conflicts[0].result,
  row(2, '重开', 'chongkai', [first, choice('再来一次'), choice('重来')]));
assert.deepEqual(safe.conflicts[1].rows, mixed.slice(6));
assert.deepEqual(safe.conflicts[1].result, row(2, '新词', 'xinci', [choice('先到'), choice('补充')], true));
assert.deepEqual(plan(groups, mixed, 2, sources, 'false'), safe);
const priority = plan(groups, mixed, 2, sources, true);
assert.deepEqual(priority.conflicts, safe.conflicts);
assert.deepEqual(counts(priority), [2, 3, 2, 3]);
assert.deepEqual(priority.remaining, []);
assert.deepEqual(priority.removed, [3, 7, 8, 9]);
assert.deepEqual(priority.records, [
  row(2, '可以合并', 'keyi'), mixed[3], safe.conflicts[0].result, safe.conflicts[1].result
]);

// Each disagreement alone must block the whole word, even disabled cuts,
// and even a position-only change between repeated substrings.
const base = choice('等等', false, [1], [['等', '等', 0, 0]]);
for (const other of [
  { ...base, cuts: [] }, { ...base, enabled: true },
  { ...base, grid: [['等', '等', 0, 1]] }, { ...base, grid: null }
]) {
  const rows = [row(2, '等下', '', [base]), row(3, '等下', '', [other])];
  const hold = plan(groups, rows, 2, [3]);
  assert.deepEqual(hold.records, rows);
  assert.equal(hold.conflicts[0].reasons.length, 1);
  assert.deepEqual(counts(plan(groups, rows, 2, [3], true)), [0, 0, 1, 1]);
}
const noop = plan(groups, original, 2, []);
assert.deepEqual(noop, { groups, records: original, added: 0, combined: 0, duplicates: 0,
  conflicts: [], removed: [], remaining: [], total: 2 });
assert.deepEqual(plan(groups, [], 2, [7, 3]).removed, [3, 7]);
for (const id of [0, 73, -1, '2', null, 2.5, NaN, 2147483648]) {
  assert.throws(() => plan(groups, original, id, [3]), RangeError);
  assert.throws(() => plan(groups, original, 2, [id]), RangeError);
}
assert.throws(() => plan(groups, original, 2, [2]), RangeError);
assert.throws(() => plan(groups, original, 2, null), RangeError);
assert.throws(() => plan(groups, [row(99, '孤立词条')], 2, []), RangeError);

const many = Array.from({ length: 12000 }, (_, i) => row(3, '原词' + i));
const bulk = plan(groups, many.concat(many.map(r => ({ ...r, group: 9, py: 'ci' }))), 2, [3, 9]);
assert.deepEqual(counts(bulk), [12000, 12000, 0, 12000]);
assert.equal(bulk.records[11999].word, '原词11999');
console.log('PASS dictionary merge, order, decisions, conflicts, empty groups, validation and 24000-row merge');
