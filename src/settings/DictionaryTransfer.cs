using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace Matou
{
    // A shared document is data only. Neither the user's full profile nor the
    // lossy runtime TSV is a portable dictionary.
    internal static class DictionaryTransfer
    {
        const string Format = "ShyHorse-IME.Dictionary";
        const string Invalid = "剪贴板中没有完整的马头词库，请复制导出的全部文字。";
        internal const int CloudBytes = 2 * 1024 * 1024;
        internal const int CloudRecords = 2000;
        const string SquareName = "词条广场";
        const string InvalidSquare = "广场词条内容不完整或格式不正确，请刷新后重试。";

        internal sealed class Plan
        {
            public object[] groups, records, details;
            public int total, duplicates, conflicts;
        }

        // Unlike a clipboard plan, a square import can extend an existing row.
        // Keep the entire validated result in the host until the user confirms.
        internal sealed class SquarePlan
        {
            public object[] groups, records;
            public string[] ids, extraNames;
            public int groupId, duplicates, conflicts;
            public string name;
            public bool hasProtected;
        }

        static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = ProfileCodec.MaxBytes, RecursionLimit = 16 };
        }

        static Fields Read(string text, bool shared, string invalid = Invalid)
        {
            if (String.IsNullOrWhiteSpace(text)) throw new InvalidDataException(invalid);
            if (text.Length > ProfileCodec.MaxBytes || ProfileCodec.Utf8.GetByteCount(text) > ProfileCodec.MaxBytes)
                throw new InvalidDataException("词库超过 8 MB，请分开导出各个词库。");
            Fields root;
            try { root = Serializer().DeserializeObject(text.Trim().TrimStart('\uFEFF')) as Fields; }
            catch (ArgumentException) { throw new InvalidDataException(invalid); }
            catch (InvalidOperationException) { throw new InvalidDataException(invalid); }
            object value;
            if (root == null || (shared && (!root.TryGetValue("format", out value) || !Format.Equals(value))))
                throw new InvalidDataException(invalid);
            if (!root.TryGetValue("version", out value) || !Object.Equals(value, 1))
                throw new InvalidDataException("无法识别词库版本，请检查导出内容或更新输入法。");
            // Reuse the editor's glyph, grid offset, cut, duplicate and ID checks.
            ProfileCodec.WriteDictionary(root, new StringBuilder());
            return root;
        }

        static IEnumerable<Fields> Rows(Fields root, string name)
        {
            return ((object[])root[name]).Cast<Fields>();
        }

        // Always project onto the public fields, including at nested levels.
        // A canonical order also makes duplicate detection independent of JSON key order.
        static Fields Choice(Fields item)
        {
            return new Fields {
                {"text", item["text"]}, {"enabled", item["enabled"]}, {"cuts", item["cuts"]},
                {"grid", item.ContainsKey("grid") ? item["grid"] : null}
            };
        }

        static Fields Entry(Fields r, int group)
        {
            return new Fields {
                {"group", group}, {"word", r["word"]}, {"py", r["py"]},
                {"protected", r["protected"]}, {"items", Rows(r, "items").Select(Choice).ToArray()}
            };
        }

        internal static string Export(string profileJson, int groupId)
        {
            var root = Read(profileJson, false);
            var groups = Rows(root, "groups").Where(g => groupId == 0 || (int)g["id"] == groupId)
                .Select(g => new { id = (int)g["id"], name = (string)g["name"] }).ToArray();
            if (groups.Length == 0) throw new InvalidDataException("请重新选择要导出的词库。");
            var records = Rows(root, "records").Where(r => groupId == 0 || (int)r["group"] == groupId)
                .Select(r => Entry(r, (int)r["group"])).ToArray();
            if (records.Length == 0) throw new InvalidDataException("所选词库是空的，请先添加词条。");
            var text = Serializer().Serialize(new { format = Format, version = 1, groups, records });
            if (ProfileCodec.Utf8.GetByteCount(text) > ProfileCodec.MaxBytes)
                throw new InvalidDataException("导出内容超过 8 MB，请分开导出各个词库。");
            return text;
        }

        // Check the real library name and selected records locally. Only the
        // public fields and a constant placeholder group leave the machine.
        internal static string CloudExport(string profileJson, int? groupId, string word, string selectionJson)
        {
            int count;
            return CloudExport(profileJson, groupId, word, selectionJson, out count);
        }

        internal static string CloudExport(string profileJson, int? groupId, string word, string selectionJson,
            out int schemeCount)
        {
            const string changed = "所选内容已变更，请重新打开设置并核对后再上传。";
            const string large = "广场每次最多上传 2000 条原词、2 MB，每条最多 32 个替写，请分开上传。";
            if (!(groupId > 0) || (word != null && String.IsNullOrWhiteSpace(word)))
                throw new InvalidDataException("请选择一个词库或单条原词。");
            var local = Read(profileJson, false, changed);
            var group = Rows(local, "groups").SingleOrDefault(g => (int)g["id"] == groupId);
            if (group == null) throw new InvalidDataException(changed);
            var records = Rows(local, "records").Where(r => (int)r["group"] == groupId &&
                (word == null || (string)r["word"] == word)).Take(CloudRecords + 1).Select(r => Entry(r, 1)).ToArray();
            if (records.Length == 0) throw new InvalidDataException("未找到可上传的词条。");
            if (records.Length > CloudRecords || records.Any(r => Rows(r, "items").Count() > 32))
                throw new InvalidDataException(large);

            var json = Serializer();
            var name = (string)group["name"];
            var groups = new[] { new { id = 1, name = SquareName } };
            string document = json.Serialize(new { format = Format, version = 1, groups, records });
            if (ProfileCodec.Utf8.GetByteCount(document) > CloudBytes) throw new InvalidDataException(large);
            if (String.IsNullOrEmpty(selectionJson) || selectionJson.Length > ProfileCodec.MaxBytes)
                throw new InvalidDataException(changed);
            var selected = json.DeserializeObject(selectionJson) as Fields;
            object source;
            if (selected == null || !selected.TryGetValue("name", out source) || !name.Equals(source))
                throw new InvalidDataException(changed);
            selected["groups"] = new object[] { group };
            ProfileCodec.WriteDictionary(selected, new StringBuilder());
            var reviewed = Rows(selected, "records").Select(r => Entry(r, 1)).ToArray();
            if (document != json.Serialize(new { format = Format, version = 1, groups, records = reviewed }))
                throw new InvalidDataException(changed);
            schemeCount = records.Sum(r => Math.Max(1, ((object[])r["items"]).Length));
            return document;
        }

        // CloudClient checks the id, timestamp and count. Validate the content
        // with the same rules as the editor before it reaches the WebView.
        internal static void ValidateSquareEntry(Fields entry)
        {
            object value;
            if (entry == null || entry.Count != 7 || !entry.ContainsKey("id") || !entry.ContainsKey("imports") ||
                !entry.ContainsKey("createdAt") || !entry.TryGetValue("items", out value) || !(value is object[]) ||
                ((object[])value).Length > 1) throw new InvalidDataException(InvalidSquare);
            foreach (var item in (object[])value)
            {
                var choice = item as Fields;
                if (choice == null || choice.Count != 4 || !choice.ContainsKey("grid"))
                    throw new InvalidDataException(InvalidSquare);
            }
            var row = new Fields(entry);
            row["group"] = 1;
            CheckSquareRows(SquareName, new object[] { row });
        }

        static void CheckSquareRows(string name, object[] records)
        {
            var group = new Fields { {"id", 1}, {"name", name} };
            ProfileCodec.WriteDictionary(new Fields {
                {"groups", new object[] { group }}, {"records", records}
            }, new StringBuilder());
        }

        // One complete rewrite is one scheme. A plain word is a scheme in its
        // own right. Neither the paired substrings nor cuts create new words.
        static string SchemeKey(JavaScriptSerializer json, Fields row, Fields choice)
        {
            object grid = null;
            if (choice != null) choice.TryGetValue("grid", out grid);
            return json.Serialize(new object[] {
                row["word"], row["py"], row["protected"],
                choice == null ? null : new object[] { choice["text"], choice["enabled"], choice["cuts"], grid }
            });
        }

        // A local row has only one spelling/protection flag and cannot hold
        // two sets of cuts for the same text. Keep incompatible schemes apart.
        static bool CanAppend(Fields row, Fields incoming, Fields choice)
        {
            return choice != null && Object.Equals(row["py"], incoming["py"]) &&
                Object.Equals(row["protected"], incoming["protected"]) &&
                ((object[])row["items"]).Length != 0 &&
                !Rows(row, "items").Any(item => Object.Equals(item["text"], choice["text"]));
        }

        internal static SquarePlan SquarePreview(string profileJson, object[] entries, int targetId, string newName)
        {
            if (entries == null || entries.Length < 1 || entries.Length > 10)
                throw new InvalidDataException("请在当前页选择 1～10 条方案。");
            var words = new HashSet<string>(StringComparer.Ordinal);
            var selected = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in entries)
            {
                var entry = value as Fields;
                ValidateSquareEntry(entry);
                var id = entry["id"] as string;
                if (id == null || !System.Text.RegularExpressions.Regex.IsMatch(id, @"\A[0-9a-f]{24}\z") ||
                    !selected.Add(id)) throw new InvalidDataException(InvalidSquare);
                words.Add((string)entry["word"]);
            }
            var local = Read(profileJson, false);
            var groups = Rows(local, "groups").ToList();
            var records = Rows(local, "records").ToList();
            var group = groups.FirstOrDefault(g => (int)g["id"] == targetId);
            if (targetId != 0 && group == null) throw new InvalidDataException("请重新选择目标词库。");
            string requested = (group == null ? newName ?? "" : (string)group["name"]).Trim();
            if (targetId == 0) CheckSquareRows(requested, new object[0]);
            var plan = new SquarePlan { groupId = targetId, name = requested };
            var occupied = new HashSet<int>(groups.Select(g => (int)g["id"])) { 2 };
            var names = new HashSet<string>(groups.Select(g => ((string)g["name"]).Trim()), StringComparer.Ordinal);
            var extras = new List<string>();
            var added = new List<string>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var json = Serializer();
            var index = new Dictionary<Tuple<int,string>, Fields>();
            foreach (var row in records)
            {
                string word = (string)row["word"];
                if (!words.Contains(word)) continue;
                foreach (var item in Rows(row, "items").DefaultIfEmpty())
                    keys.Add(SchemeKey(json, row, item));
                if ((int)row["group"] == targetId) index.Add(Tuple.Create(targetId, word), row);
            }

            // Try the chosen group first, then reuse compatible overflow groups
            // from this preview. Never change another pre-existing library.
            var destinations = new List<int>();
            if (targetId != 0) destinations.Add(targetId);
            int next = 1;
            foreach (Fields entry in entries)
            {
                var choice = Rows(entry, "items").SingleOrDefault();
                if (!keys.Add(SchemeKey(json, entry, choice))) { ++plan.duplicates; continue; }
                string word = (string)entry["word"];
                for (int slot = 0; ; ++slot)
                {
                    if (slot == destinations.Count)
                    {
                        while (!occupied.Add(next)) ++next;
                        string name = NewName(requested, names);
                        groups.Add(new Fields { {"id", next}, {"name", name} });
                        destinations.Add(next);
                        if (slot == 0) { plan.groupId = next; plan.name = name; }
                        else extras.Add(name);
                    }
                    int id = destinations[slot];
                    var key = Tuple.Create(id, word);
                    Fields row;
                    if (index.TryGetValue(key, out row))
                    {
                        if (!CanAppend(row, entry, choice)) continue;
                        row["items"] = ((object[])row["items"]).Concat(new[] { Choice(choice) }).ToArray();
                    }
                    else
                    {
                        row = Entry(entry, id);
                        index.Add(key, row);
                        records.Add(row);
                    }
                    if (slot != 0) ++plan.conflicts;
                    // A user-selected recommendation library may now contain
                    // the old stock example by choice. Keep it across upgrades.
                    else if (id == 2) group["merged"] = true;
                    break;
                }
                added.Add((string)entry["id"]);
                plan.hasProtected |= (bool)entry["protected"];
            }
            plan.ids = added.ToArray();
            plan.extraNames = extras.ToArray();
            plan.groups = groups.ToArray();
            plan.records = records.ToArray();
            local["groups"] = plan.groups;
            local["records"] = plan.records;
            try { ProfileCodec.Export(json.Serialize(local)); }
            catch (InvalidOperationException) { throw new InvalidDataException("合并后词库超过 8 MB，请减少导入数量。"); }
            return plan;
        }

        static string NewName(string source, HashSet<string> used)
        {
            string name = source.Trim();
            for (int n = 2; !used.Add(name); ++n)
            {
                string suffix = " (" + n + ")";
                name = source.Substring(0, Math.Min(16 - suffix.Length, source.Length)).TrimEnd() + suffix;
            }
            return name;
        }

        internal static Plan Preview(string profileJson, string clipboard)
        {
            return CreatePlan(profileJson, Read(clipboard, true));
        }

        static Plan CreatePlan(string profileJson, Fields imported)
        {
            var local = Read(profileJson, false);
            var json = Serializer();
            var existing = Rows(local, "records").ToArray();
            var words = new HashSet<string>(existing.Select(r => (string)r["word"]), StringComparer.Ordinal);
            var entries = new HashSet<string>(existing.Select(r => json.Serialize(Entry(r, 0))), StringComparer.Ordinal);
            var ids = new HashSet<int>(Rows(local, "groups").Select(g => (int)g["id"]));
            // ProfileCodec recognizes the legacy stock recommendation at id 2.
            // Never let that upgrade rule replace a user's imported example.
            ids.Add(2);
            var names = new HashSet<string>(Rows(local, "groups").Select(g => ((string)g["name"]).Trim()), StringComparer.Ordinal);
            var plan = new Plan();
            var added = new List<Fields>();
            var groups = new List<Fields>();
            var details = new List<object>();
            var map = new Dictionary<int,int>();
            var incoming = Rows(imported, "records").ToArray();
            var unique = incoming.Where(r => !entries.Contains(json.Serialize(Entry(r, 0)))).ToArray();
            plan.total = incoming.Length;
            plan.duplicates = incoming.Length - unique.Length;
            plan.conflicts = unique.Count(r => words.Contains((string)r["word"]));
            var totals = incoming.ToLookup(r => (int)r["group"]);
            var counts = unique.ToLookup(r => (int)r["group"]);
            int next = 1;
            foreach (var g in Rows(imported, "groups"))
            {
                int id = (int)g["id"];
                string source = (string)g["name"], name = source;
                int count = counts[id].Count();
                if (count > 0)
                {
                    while (!ids.Add(next)) ++next;
                    name = NewName(source, names);
                    groups.Add(new Fields { {"id", next}, {"name", name} });
                    map.Add(id, next);
                }
                details.Add(new { source, name, total = totals[id].Count(), count });
            }
            // The original cross-library order matters for the first matching rewrite.
            foreach (var row in unique) added.Add(Entry(row, map[(int)row["group"]]));
            plan.groups = groups.ToArray();
            plan.records = added.ToArray();
            plan.details = details.ToArray();
            if (added.Count > 0)
            {
                local["groups"] = Rows(local, "groups").Concat(groups).ToArray();
                local["records"] = existing.Concat(added).ToArray();
                ProfileCodec.Export(json.Serialize(local));
            }
            return plan;
        }
    }
}
