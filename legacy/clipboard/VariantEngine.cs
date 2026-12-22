using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Mafu
{
    public sealed class Candidate
    {
        public string Text { get; private set; }
        public string Label { get; private set; }
        internal Candidate(string text, string label) { Text = text; Label = label; }
    }

    // Keep the original text immutable. Every candidate is a set of edits at
    // offsets in the original, so symbols in a replacement never get re-parsed.
    public sealed class VariantEngine
    {
        public int EntryCount { get; private set; }
        public int LastTotal { get; private set; }

        private sealed class Lexicon { public Entry[] entries { get; set; } }
        private sealed class Entry
        {
            public string source { get; set; }
            public Variant[] variants { get; set; }
        }
        private sealed class Variant
        {
            public string text { get; set; }
            public string method { get; set; }
            public string origin { get; set; }
        }

        private sealed class Rule
        {
            public string Source;
            public int Priority;
            public List<Variant> Choices = new List<Variant>();
        }

        private sealed class Match
        {
            public int Position;
            public Rule Rule;
        }

        private readonly Dictionary<char, List<Rule>> index = new Dictionary<char, List<Rule>>();
        private readonly Dictionary<char, string> spelling = new Dictionary<char, string>();
        private readonly List<KeyValuePair<int, string>> initials = new List<KeyValuePair<int, string>>();

        public VariantEngine() : this(ReadResource("lexicon.json")) { }

        public VariantEngine(string lexiconJson)
        {
            var lexicon = new JavaScriptSerializer().Deserialize<Lexicon>(lexiconJson);
            if (lexicon == null || lexicon.entries == null)
                throw new ArgumentException("词表缺少 entries 数组。");
            var loaded = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in lexicon.entries)
            {
                if (row == null || row.variants == null || string.IsNullOrWhiteSpace(row.source)) continue;
                foreach (var v in row.variants)
                {
                    if (v == null || !Valid(v.text) || row.source == v.text || !Valid(row.source)) continue;
                    if (!Valid(v.method) || v.method.Length > 5 || v.method.Length < 2) v.method = "替写";
                    Add(row.source, v, v.origin == "用户原例" ? 0 : (row.source.Length > 1 ? 1 : 3));
                    loaded.Add(row.source);
                }
            }
            EntryCount = loaded.Count;
            if (EntryCount == 0) throw new ArgumentException("词表里没有有效的候选写法。");
            AddGameWords();
            foreach (var rules in index.Values)
                rules.Sort((a, b) => b.Source.Length.CompareTo(a.Source.Length));
        }

        private static bool Valid(string s)
        {
            return !string.IsNullOrWhiteSpace(s) && !s.Any(char.IsControl);
        }

        private void Add(string source, Variant v, int priority)
        {
            List<Rule> rules;
            if (!index.TryGetValue(source[0], out rules))
                index[source[0]] = rules = new List<Rule>();
            var rule = rules.Find(r => r.Source == source);
            if (rule == null)
            {
                rule = new Rule { Source = source, Priority = priority };
                rules.Add(rule);
            }
            rule.Priority = Math.Min(rule.Priority, priority);
            if (v != null && source != v.text && !rule.Choices.Any(c => c.text == v.text))
                rule.Choices.Add(v);
        }

        private static string ReadResource(string name)
        {
            var stream = typeof(VariantEngine).Assembly.GetManifestResourceStream(name);
            if (stream == null) throw new InvalidOperationException("缺少内置词表 " + name);
            using (var reader = new StreamReader(stream, new UTF8Encoding(false, true)))
                return reader.ReadToEnd();
        }

        private static IEnumerable<string[]> ReadRows(string name, int columns)
        {
            foreach (string line in ReadResource(name).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = line.Split('\t');
                if (fields.Length != columns || fields.Any(field => !Valid(field)))
                    throw new InvalidDataException("词表行格式有误 " + name + " " + line);
                yield return fields;
            }
        }

        private void AddGameWords()
        {
            foreach (var row in ReadRows("protected.txt", 1))
                Add(row[0], null, 2);
            foreach (var row in ReadRows("variants.tsv", 3))
            {
                string method = row[0], source = row[1];
                foreach (string value in row[2].Split('/'))
                    Add(source, new Variant { method = method, text = value }, source.Length > 1 ? 2 : 4);
            }
            foreach (var row in ReadRows("pinyin.tsv", 2))
                foreach (char c in row[1]) spelling[c] = row[0];
            foreach (var row in ReadRows("initials.tsv", 2))
            {
                int start;
                if (row[0].Length != 1 || !int.TryParse(row[1], out start) ||
                    (initials.Count > 0 && start <= initials[initials.Count - 1].Key))
                    throw new InvalidDataException("首字母表的区位码应按升序排列。");
                initials.Add(new KeyValuePair<int, string>(start, row[0]));
            }
        }

        private List<Match> Scan(string input)
        {
            var matches = new List<Match>();
            for (int i = 0; i < input.Length; i++)
            {
                List<Rule> rules;
                if (!index.TryGetValue(input[i], out rules)) continue;
                foreach (var rule in rules)
                {
                    int n = rule.Source.Length;
                    if (i + n > input.Length || string.CompareOrdinal(input, i, rule.Source, 0, n) != 0) continue;
                    if (rule.Choices.Count != 0) matches.Add(new Match { Position = i, Rule = rule });
                    i += n - 1;
                    break;
                }
            }
            return matches.OrderBy(m => m.Rule.Priority).ThenByDescending(m => m.Rule.Source.Length).ToList();
        }

        private sealed class Pool
        {
            public readonly List<Candidate> Rows = new List<Candidate>();
            private readonly HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            private readonly string input;
            public Pool(string source)
            {
                input = source;
                seen.Add(source);
            }
            public void Offer(string text, string label)
            {
                if (Rows.Count < 36 && seen.Add(text)) Rows.Add(new Candidate(text, label));
            }
            public void Combine(List<Match> matches, int limit, Func<Rule, Variant> select)
            {
                var selected = new List<KeyValuePair<Match, Variant>>();
                string label = null;
                foreach (var m in matches)
                {
                    var v = select(m.Rule);
                    if (v == null) continue;
                    if (label == null) label = v.method;
                    else if (label != v.method)
                        label = IsSound(label) && IsSound(v.method) ? "谐音" : "混写";
                    selected.Add(new KeyValuePair<Match, Variant>(m, v));
                    if (selected.Count >= limit) break;
                }
                if (selected.Count == 0) return;
                var result = new StringBuilder(input);
                foreach (var item in selected.OrderByDescending(k => k.Key.Position))
                    result.Remove(item.Key.Position, item.Key.Rule.Source.Length)
                          .Insert(item.Key.Position, item.Value.text);
                Offer(result.ToString(), label);
            }
            private static bool IsSound(string method)
            {
                return method == "同音" || method == "换调" || method == "近音" || method == "谐音";
            }
        }

        public List<Candidate> Generate(string input, int batch)
        {
            LastTotal = 0;
            if (string.IsNullOrWhiteSpace(input)) return new List<Candidate>();
            var pool = new Pool(input);
            var matches = Scan(input);
            if (matches.Count > 0)
            {
                var main = matches[0].Rule;
                if (main.Source == input)
                    foreach (var v in main.Choices) pool.Offer(v.text, v.method);
                // Prefer recognizable phrases over scattered single characters.
                // A few changes are easier to read than converting every word.
                int limit = Math.Min(4, 1 + input.Length / 5);
                var focused = matches.Where(m => m.Rule.Priority < 3).ToList();
                if (focused.Count == 0) focused = matches;
                pool.Combine(focused, 4, r => r.Choices.Find(v => v.origin == "用户原例"));
                foreach (var style in new[] { "同音 换调 近音", "表情 字符画 颜文字", "混写 数字 符号", "拆字 形近", "字母 数字" })
                {
                    var methods = style.Split(' ');
                    pool.Combine(focused, limit, r => r.Choices.Find(v => methods.Contains(v.method)));
                }
                pool.Combine(focused, limit, r => r.Choices[0]);
                for (int i = 0; i < 6; ++i)
                {
                    foreach (var match in matches.Take(8))
                    {
                        if (match.Rule.Choices.Count <= i) continue;
                        var v = match.Rule.Choices[i];
                        pool.Offer(input.Remove(match.Position, match.Rule.Source.Length).Insert(match.Position, v.text), v.method);
                    }
                    pool.Combine(matches, limit, r => r.Choices[i % r.Choices.Count]);
                }
            }
            OfferSpelling(input, pool);
            LastTotal = pool.Rows.Count;
            var result = new List<Candidate>();
            int start = LastTotal > 6 ? (int)((long)Math.Max(0, batch) * 6 % LastTotal) : 0;
            for (int i = 0; i < Math.Min(6, LastTotal); i++) result.Add(pool.Rows[(start + i) % LastTotal]);
            return result;
        }

        // GB2312 level-one ideographs are sorted by pinyin. For a less common
        // character use just its initial, never a guessed full pronunciation.
        private static readonly Encoding Gbk = Encoding.GetEncoding(936);

        private string Initial(char c)
        {
            string full;
            if (spelling.TryGetValue(c, out full)) return char.ToUpperInvariant(full[0]).ToString();
            var bytes = Gbk.GetBytes(c.ToString());
            if (bytes.Length != 2 || bytes[1] < 161 || bytes[1] > 254) return null;
            int code = (bytes[0] - 160) * 100 + bytes[1] - 160;
            if (code >= 5600) return null;
            for (int i = initials.Count - 1; i >= 0; --i)
                if (code >= initials[i].Key) return initials[i].Value;
            return null;
        }

        private void OfferSpelling(string input, Pool pool)
        {
            int count = 0;
            for (int i = 0; i < input.Length && count < 5; ++i)
            {
                char ch = input[i];
                if (ch < '一' || ch > '鿿') continue;
                string initial = Initial(ch);
                if (initial == null) continue;
                string pinyin;
                if (spelling.TryGetValue(ch, out pinyin))
                    pool.Offer(input.Remove(i, 1).Insert(i, pinyin), "拼音");
                if (i + 1 < input.Length && input[i + 1] >= '一' && input[i + 1] <= '鿿')
                {
                    string next = Initial(input[i + 1]);
                    if (next != null)
                        pool.Offer(input.Remove(i, 2).Insert(i, initial + next), "首字母");
                }
                pool.Offer(input.Remove(i, 1).Insert(i, initial), "首字母");
                count++;
            }
        }
    }
}
