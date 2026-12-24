using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace Matou
{
    // A clipboard document is data only. Neither the user's full profile nor the
    // lossy runtime TSV is a portable dictionary.
    internal static class DictionaryTransfer
    {
        const string Format = "ShyHorse-IME.Dictionary";
        const string Invalid = "剪贴板中没有完整的马头词库，请复制导出的全部文字。";

        internal sealed class Plan
        {
            public object[] groups, records, details;
            public int total, duplicates, conflicts;
        }

        static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = ProfileCodec.MaxBytes, RecursionLimit = 16 };
        }

        static Fields Read(string text, bool clipboard)
        {
            if (String.IsNullOrWhiteSpace(text)) throw new InvalidDataException(Invalid);
            if (text.Length > ProfileCodec.MaxBytes || ProfileCodec.Utf8.GetByteCount(text) > ProfileCodec.MaxBytes)
                throw new InvalidDataException("词库超过 8 MB，请分开导出各个词库。");
            Fields root;
            try { root = Serializer().DeserializeObject(text.Trim().TrimStart('\uFEFF')) as Fields; }
            catch (ArgumentException) { throw new InvalidDataException(Invalid); }
            catch (InvalidOperationException) { throw new InvalidDataException(Invalid); }
            object value;
            if (root == null || (clipboard && (!root.TryGetValue("format", out value) || !Format.Equals(value))))
                throw new InvalidDataException(Invalid);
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
        static Fields Entry(Fields r, int group)
        {
            var items = Rows(r, "items").Select(item => new Fields {
                {"text", item["text"]}, {"enabled", item["enabled"]}, {"cuts", item["cuts"]},
                {"grid", item.ContainsKey("grid") ? item["grid"] : null}
            }).ToArray();
            return new Fields {
                {"group", group}, {"word", r["word"]}, {"py", r["py"]},
                {"protected", r["protected"]}, {"items", items}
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
            var imported = Read(clipboard, true);
            var local = Read(profileJson, false);
            var json = Serializer();
            var existing = Rows(local, "records").ToArray();
            var words = new HashSet<string>(existing.Select(r => (string)r["word"]), StringComparer.Ordinal);
            var entries = new HashSet<string>(existing.Select(r => json.Serialize(Entry(r, 0))), StringComparer.Ordinal);
            var ids = new HashSet<int>(Rows(local, "groups").Select(g => (int)g["id"]));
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
