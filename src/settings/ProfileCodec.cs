using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace Matou
{
    // The editor and the input engine consume different views of the same data.
    // Only validated lines, never expressions or generated Lua, reach the engine.
    internal static class ProfileCodec
    {
        internal const int MaxBytes = 8 * 1024 * 1024;
        internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        internal static readonly string Glyphs = Resource("glyphs.json");
        static readonly bool[] supported = ReadRanges();
        static readonly string[] actions = { "send", "commit", "split", "undo", "cancel", "next" };

        static string Resource(string name)
        {
            using (var stream = typeof(ProfileCodec).Assembly.GetManifestResourceStream(name))
            {
                if (stream == null) throw new InvalidDataException("缺少词库资源 " + name);
                using (var reader = new StreamReader(stream, Utf8)) return reader.ReadToEnd();
            }
        }

        static bool[] ReadRanges()
        {
            var result = new bool[65536];
            foreach (var pair in new JavaScriptSerializer().Deserialize<int[][]>(Glyphs))
                for (int i = pair[0]; i <= pair[1]; ++i) result[i] = true;
            return result;
        }

        internal static string Initial(bool recommended)
        {
            var groups = new[] { new { id=1, name="我的词库" }, new { id=2, name="推荐词库" } };
            var serializer = new JavaScriptSerializer { MaxJsonLength = MaxBytes };
            return serializer.Serialize(new {
                version = 1,
                normalCount = 2,
                autoSegment = true,
                groups = recommended ? groups : new[] { groups[0] },
                records = recommended ? serializer.DeserializeObject(Resource("recommended.json")) : new object[0],
                keys = new[] { "Enter", "Space", "Tab", "Backspace", "Escape", "Space" },
                general = new[] { true, true, true, true },
                anchor = new { x=3, y=53 }
            });
        }

        // Old 0.7 preview shipped 536 entries. Each four-byte SHA-256 prefix
        // locates a possible stock row among user additions. Only the full
        // digest of the complete, sorted set authorizes replacement. No copy
        // of the retired stock dictionary is embedded in a new installation.
        const string OldDigest = "oHf0u3nXFQQSePMd/ASUn7Rc+CqMExe2QmLDmh9BsqE=";
        const string OldIndex =
            "B4pbw4tvp7AIDZR/n1uCWXWRAeWrlqUrYZ/rmtg3658NO73fHgwpI9pVOB+cy/JHL8kEvOSVHcVjaJxiDgxl0vdZf/w+GyDUC2EmshQO" +
            "enOmvQ20mqrb4pKkapHV0bo/jKpkbNOnMuo2cfC/F17KxaUpUOquz2/tQmoIoFOwDYM12UrguzAjJafr5H3AP0a0Q9anSgfRdcXokc0u" +
            "T8XLmKNmdrHj4pauYROdYCWCPr5L6yWZQIzMbfFacRDYE8PeZkPbTTpwtcFtRKjWePszjl4xTVDkoJeWE7tDECoyUswYJL9NeuJEn4zx" +
            "jFSPYysl35eJcRnKn3YeY+clI3Li4msrAZWP/seWVVSxg92oGOejphQAEc/l+ag5iqtEuqzIYsq2ZRXWAis+JOqG+doZMBjAyPtcBu0v" +
            "/XJ6goqTHXab+2AKbdkdUed1phV1qlgPdfd5pfskTj5SDSCiZPwoPo1JhpkBDDY9ZkA3p25Qbvzr79EKJfWqa7xx6CiMH4M6OtEUdLL2" +
            "K9FiGpuTUPnD6mZDHh/6pQ1uKOmt9BbgoJStXA1HNG75Xdooe6qrW+EtQtcuxg+1SfI7nziWUoqohCbUQ5crdsEPe5QQ04damCDg7XXs" +
            "FFyNwcmU5fp8NL4l+eAwZ9JNsN4Cg4iXQjnINYj4JUCG3uVcZymJTAaytlU7KF+Dl3toD09SfxtJXje0+VgqTLa0qgJW2gtVV4K2Kv8d" +
            "Tog42daRrGV7IAlL5YoyCMLxqYAeNkNgLxmEkLtCECnMFnBwhB+LVMT4RgPrLvGxKgXlMxXfWl3NiTbA+f56WFQTzozNL7MhSjSLjwEK" +
            "VpTUNwxdDl89ZGDUNyM5r9XljyX1qE+JjP1b+LytLhWBuLHFNb4b7UAvJmCoZjeIZKvdmdGy471HfKBY8pWaAW2SkOtLM8idy6tWgWCV" +
            "jd2ya/rPUA1hMf+XIvKVQeGUPyFkrYUGnoo99Oe7Tf9MPfFUjLH8VGZjcR7xQnNSIT5rrf5kmyvo6a9XZcmiNefWdN6ue7RKf14m5ObM" +
            "DZvf1JnInSTpLfbbym2yg0/Nb/b/w0mw2Am91TjGV2pbGTWNZKi9LwQ+pAg/CKTyE5FErWqAVSNp2950FLXgWYRPxXQdf3cqG/gPzb0g" +
            "BakT7eUbqWTeN4oky53VC9/56DzUC3+Z/nSM+P0HmGdcvslAZIYqvGP7lprMsdClPTriEK9Xt5Rw7kIG9cPFKYLYxRFLfImaKXE6ev2q" +
            "AkkydM/8V1VPiG3Qf5+tY0KgXNLAagR1i22tUWF1hSEFIfeCDkNrGD5ToZcvP8KT3M9tjc0WShf/sQoBRbEwJyWmE3qmn95l5+SSSpP/" +
            "3gN6vBxb4bW4MDunSmu/qrCt3Jjc4EgeMVwKVFAlIS1Y/Nt2JMkisi+nWbgGxBfb0Ms5Y4Zw2vyf8R6j1cNrzhG5iPnavO6cG1NaD19C" +
            "AQ9cb4aQSxzJaUM1BtTN85bQHTME2wG1knbN6zx34IbYB5mNoWiW7HxCZXf4DWEkPqaLTTXFkQZd4BzwD2zu9+RMpa6WIgqipTPme+qT" +
            "pUHuG8UXGtB9jH21AKu8qwhU5UlH1wCpA7K0j/O9UFav17u9kKctF28d3/ZPgJEuaS9xN4m9xl3uSadSu5yyL7WnrlKPa4dZ7EK5Glvx" +
            "ZFnSV1a7qgRWzj+JKsiGENfYaa6QKk8xvnTSw9S13HGC9WPIC6SYSfIuclxxO8VU3lIa7tsRRptXPwSyMyHe4glE0mvIH/+qHPzmYJTM" +
            "EEbVpjwl1StMiAUbOXv5MhUwR2jutiwxG3XUTWoZ8xJZYVwXgLSFMYnEbnU2T2g1853BbAE1IU8d3f1rNKFIoGUK+uNdzxGzKNbfOgez" +
            "EfvzIjEY8mVOxLJ/S0FsPjH5hCIK5qea6WMUhO/CkQmVvOhq4qW4mXKI1DQIzE93Aq3QiNVNod35ARA+p3p7k1C3VyhcPgYC+LgXp4aY" +
            "m4rDwX/65fap08H2fUbdBIL58jStTdzoqNh2MPQHhEvQG75u3JqAqaCNFjjFRBI8KFqt7CXFW9Jd7LKrWtR7AWzq2g4DPt2i0FXiBf3a" +
            "DcUNuajm91XTEQ5XQr0NYIcaN/9OtBO3AYw45KmwUVCxtBC4vI/AFfL8Z0I2lkqraGU+jf4f55FZIXbZgQGD3cEoyOKZ+MwgkbKPfrjo" +
            "yREITMQH0tb59O6kqvLwQnG/IVE5JH2gO4U8LZgyAdL1TMKaGGuEsDkBW2JBBZTsgbZztXpkK7zLz/b5CVhDiZj8GyOy4BIa184Ru22q" +
            "xCZ1kqcIGdQUUU+FqzPhIh0sQPY1n1xwimha7t+ezdoEXXLas6wAHQlo4bswSlDETx/EgA4WjQndbL9GHtPOoV95T9ugnS8OCU/5iAwB" +
            "YAXBXBLhJLM3YrN3eOGMnaTAnpFWvsxSh2MVP0ZM/UJLCHtwHrsnSYbXZWlcizcoim3CaREXFtN+pd+q3xJaFyy8GCi7860JJMJQlLkA" +
            "b3qJ/JeiJfwYOtKf9VPzSXgCqKmPQXNL9xF5wbwv/+iOHpHAYB87yXr7WC+5DTzM4iPc4/rW+eZW0y7jjXc0vM+cQvqQALK3I9neaYco" +
            "sSZIpCmONGHszru4SKWEQ0EE8taTixem6x9ZZpZaKVAZAh8qoijU/VgwWkTeY9NJv/XUw1ldxgPGKVtnNlKNFXZYCy4U3wNVMkntefNU" +
            "J2/BwDidLTosZnvCagtpTyl8cxzSEEDDIVhjuyFlctXPmYyTOW4MLlV6q2TttQ+4YzS5Wn36zf1qoMTMrhkPygxL3LbgaHTlj6lllQLk" +
            "6izr9JzpgfN2TFb3MuPghlpMpBENZ8uIp5A75Q7PsvB22Q1WEBE=";

        // UTF-8 TSV: word, spelling, protection (0/1), then choices in priority
        // order. There were no cuts or saved grids. Any edit must be preserved.
        static string OldLine(Fields row)
        {
            if (row.Count != 5 || (int)row["group"] != 2) return null;
            var line = new StringBuilder((string)row["word"]).Append('\t').Append(row["py"])
                .Append((bool)row["protected"] ? "\t1" : "\t0");
            foreach (Fields item in (object[])row["items"])
            {
                if (item.Count != 4 || !item.ContainsKey("grid") || item["grid"] != null ||
                    (bool)item["enabled"] || ((object[])item["cuts"]).Length != 0) return null;
                line.Append('\t').Append(item["text"]);
            }
            return line.ToString();
        }

        // Called exclusively from Initialize, after Export has validated the
        // profile. Loading or saving settings never triggers this migration.
        internal static string MigrateRecommended(string json)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength=MaxBytes, RecursionLimit=16 };
            var root = (Fields)serializer.DeserializeObject(json);
            var records = (object[])root["records"];
            if (!((object[])root["groups"]).Cast<Fields>().Any(g =>
                (int)g["id"] == 2 && (string)g["name"] == "推荐词库" &&
                !(g.ContainsKey("merged") && true.Equals(g["merged"])))) return json;

            // Replace only the untouched, unsegmented example from the prior 0.7
            // installer. OldLine rejects changes to the grid, breaks or priority.
            const string previous = "你家里人身体健康\tnijialirenshentijiankang\t0\t你加里仁身体健康";
            int sample = Array.FindIndex(records, r => OldLine((Fields)r) == previous);
            if (sample >= 0)
            {
                var defaults = (object[])serializer.DeserializeObject(Resource("recommended.json"));
                var replacement = defaults.Cast<Fields>().FirstOrDefault(r =>
                    (string)r["word"] == (string)((Fields)records[sample])["word"]);
                if (replacement == null) return json;
                records[sample] = replacement;
                return serializer.Serialize(root);
            }
            if (records.Length < 536) return json;
            var bytes = Convert.FromBase64String(OldIndex);
            var index = new HashSet<uint>();
            for (int i=0; i<bytes.Length; i+=4) index.Add(BitConverter.ToUInt32(bytes, i));
            var stock = new HashSet<object>();
            var lines = new List<string>();
            using (var sha = SHA256.Create())
            {
                foreach (Fields row in records)
                {
                    var line = OldLine(row);
                    if (line == null || !index.Contains(BitConverter.ToUInt32(sha.ComputeHash(Utf8.GetBytes(line)), 0))) continue;
                    stock.Add(row);
                    lines.Add(line);
                }
                if (stock.Count != 536) return json;
                lines.Sort(StringComparer.Ordinal);
                var digest = sha.ComputeHash(Utf8.GetBytes(String.Join("\n", lines)));
                if (Convert.ToBase64String(digest) != OldDigest) return json;
            }

            int position = Array.FindIndex(records, stock.Contains);
            var keep = records.Where(row => !stock.Contains(row)).Cast<Fields>().ToList();
            var names = new HashSet<string>(keep.Where(r => (int)r["group"] == 2).Select(r => (string)r["word"]));
            var recommended = (object[])serializer.DeserializeObject(Resource("recommended.json"));
            keep.InsertRange(position, recommended.Cast<Fields>().Where(r => !names.Contains((string)r["word"])));
            root["records"] = keep;
            if (!root.ContainsKey("normalCount")) root["normalCount"] = 2;
            return serializer.Serialize(root);
        }

        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidDataException(message);
        }

        static T Value<T>(Fields row, string key)
        {
            object value;
            if (row == null || !row.TryGetValue(key, out value) || !(value is T))
                throw new InvalidDataException("配置缺少有效的 " + key + " 字段。");
            return (T)value;
        }

        static void ValidateText(string value)
        {
            Check(!String.IsNullOrWhiteSpace(value) && value.Length <= 48, "原词和替写结果需为 1～48 个字。");
            var letters = StringInfo.GetTextElementEnumerator(value);
            while (letters.MoveNext())
            {
                string character = letters.GetTextElement();
                foreach (char c in character)
                    if (!supported[c]) throw new InvalidDataException("对局字体缺少「" + character + "」，无法添加。");
            }
        }

        static void CheckKeys(object[] keys, StringBuilder output)
        {
            Check(keys.Length == actions.Length && keys[0] as string == "Enter", "发送键必须为 Enter。");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i=0; i<keys.Length; ++i)
            {
                var key = keys[i] as string;
                Check(key != "F4" && key != "Alt+F4", "F4 和 Alt+F4 已被小狼毫或系统占用。");
                Check(key != null && key.Length <= 32 &&
                    Regex.IsMatch(key, @"\A(Ctrl\+)?(Shift\+)?(Alt\+)?(Enter|Space|Tab|Backspace|Escape|F(?:[1-9]|1[0-2])|[A-Z0-9])\z") &&
                    (!Regex.IsMatch(key, @"(^|\+)[A-Z0-9]\z") || key.Contains("Ctrl+") || key.Contains("Alt+")),
                    "快捷键不可用，字母和数字需搭配 Ctrl 或 Alt。");
                Check(seen.Add(key) || (i == 5 && key == (string)keys[1]), "快捷键重复，请重新设置。");
                output.Append("K\t").Append(actions[i]).Append('\t').Append(key).Append('\n');
            }
        }

        static void CheckGrid(object grid, string word, string text)
        {
            if (grid == null) return;
            var cells = grid as object[];
            Check(cells != null && cells.Length <= 48, "配对格数量不正确。");
            foreach (var value in cells)
            {
                var pair = value as object[];
                Check(pair != null && pair.Length == 4, "配对格格式不正确。");
                for (int i=0; i<2; ++i)
                {
                    var full = i == 0 ? word : text;
                    var part = pair[i] as string;
                    var start = pair[i+2];
                    Check(pair[i] == null || part != null, "配对格内容不正确。");
                    if (String.IsNullOrEmpty(part))
                        Check(start == null, "空配对格不能设置起点。");
                    else if (start == null)
                        Check(full.Contains(part), "配对内容与词条不符。");
                    else
                        Check(start is int && (int)start >= 0 && (int)start <= full.Length - part.Length &&
                            String.CompareOrdinal(full, (int)start, part, 0, part.Length) == 0, "配对格位置不正确。");
                }
            }
        }

        static void WriteChoice(Fields item, string word, bool protect, HashSet<string> choices, StringBuilder output)
        {
            var text = Value<string>(item, "text");
            ValidateText(text);
            Check(text != word && choices.Add(text), "替写结果与原词相同或已存在。");
            var cuts = Value<object[]>(item, "cuts");
            bool split = Value<bool>(item, "enabled") && cuts.Length > 0;
            object grid;
            if (item.TryGetValue("grid", out grid)) CheckGrid(grid, word, text);

            if (!protect) output.Append("W\t").Append(word).Append('\t').Append(text);
            WriteSegments(output, text, cuts, split, protect);
            if (!protect) output.Append('\n');
        }

        // Quick bindings belong to this profile, not to any shared dictionary.
        // Unassigned slots reserve no key in the engine.
        static void WriteQuick(object[] slots, object[] keys, StringBuilder output)
        {
            Check(slots.Length == 6, "快速输入需保留 6 个按键位置。");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in slots)
            {
                var slot = value as Fields;
                string key = Value<string>(slot, "key"), text = Value<string>(slot, "text");
                var cuts = Value<object[]>(slot, "cuts");
                Check(Regex.IsMatch(key, @"\A(?:[0-9]|F(?:[5-9]|1[0-2])|(?:Ctrl|Alt)\+[A-Z0-9])\z"),
                    "快速输入可用单个数字、F5～F12 或 Ctrl、Alt 加字母或数字。");
                Check(seen.Add(key), "快速输入按键重复，请修改 " + key + "。");
                if (text.Length == 0)
                {
                    Check(cuts.Length == 0, "空白绑定不能设置分段。");
                    continue;
                }
                Check(!keys.Contains(key), key + " 已绑定到分段快捷键，请换一个按键。");
                Check(text.Length <= 48 && !String.IsNullOrWhiteSpace(text) && !text.Any(Char.IsControl),
                    "快速输入内容需为 1～48 个字，不能包含换行或控制字符。");
                ValidateText(text);
                output.Append("Q\t").Append(key);
                WriteSegments(output, text, cuts, true, false);
                output.Append('\n');
            }
        }

        static void WriteSegments(StringBuilder output, string text, object[] cuts, bool split, bool protect)
        {
            // All accepted HUD code points are BMP characters without combining
            // sequences. Thus editor grapheme positions are also UTF-16 offsets.
            int last = 0;
            foreach (var point in cuts)
            {
                Check(point is int && (int)point > last && (int)point < text.Length, "分段位置不正确。");
                if (split) WriteSegment(output, text, last, (int)point, protect);
                last = (int)point;
            }
            if (split) WriteSegment(output, text, last, text.Length, protect);
        }

        static void WriteSegment(StringBuilder output, string text, int start, int end, bool protect)
        {
            string part = text.Substring(start, end - start);
            Check(!String.IsNullOrWhiteSpace(part), "请先合并空白段。");
            if (!protect) output.Append('\t').Append(part);
        }

        internal static void WriteDictionary(Fields root, StringBuilder output)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var groups = new Dictionary<int, HashSet<string>>();
            foreach (var value in Value<object[]>(root, "groups"))
            {
                var group = value as Fields;
                int id = Value<int>(group, "id");
                string name = Value<string>(group, "name");
                Check(id > 0 && !groups.ContainsKey(id) && !String.IsNullOrWhiteSpace(name) &&
                    name.Length <= 16 && name.Trim() != "全部词库" && names.Add(name.Trim()), "词库名称或编号有误。");
                ValidateText(name);
                groups.Add(id, new HashSet<string>(StringComparer.Ordinal));
            }
            Check(groups.Count != 0, "至少需要一个词库。");
            foreach (var value in Value<object[]>(root, "records"))
            {
                var row = value as Fields;
                string word = Value<string>(row, "word"), py = Value<string>(row, "py");
                int id = Value<int>(row, "group");
                bool protect = Value<bool>(row, "protected");
                ValidateText(word);
                Check(groups.ContainsKey(id) && groups[id].Add(word), "词库不存在或同一词库已有此原词。");
                Check(Regex.IsMatch(py, @"\A[a-z]{0,64}\z"), "拼音请使用不超过 64 个小写英文字母。");
                if (py.Length == 0 && Regex.IsMatch(word, @"\A[A-Z]+\z")) py = word.ToLowerInvariant();
                if (py.Length != 0) output.Append("T\t").Append(word).Append('\t').Append(py).Append('\n');
                if (protect) output.Append("P\t").Append(word).Append('\n');
                var choices = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in Value<object[]>(row, "items"))
                    WriteChoice(item as Fields, word, protect, choices, output);
            }
        }

        static bool Percent(object n)
        {
            if (!(n is int || n is decimal || n is double)) return false;
            double value = Convert.ToDouble(n, CultureInfo.InvariantCulture);
            return value >= 0 && value <= 100;
        }

        internal static string Export(string json)
        {
            Fields root;
            Check(!String.IsNullOrEmpty(json) && Utf8.GetByteCount(json) <= MaxBytes, "配置为空或超过 8 MB。");
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength=MaxBytes, RecursionLimit=16 };
                root = serializer.DeserializeObject(json) as Fields;
            }
            catch (ArgumentException ex) { throw new InvalidDataException("配置格式不正确。", ex); }
            catch (InvalidOperationException ex) { throw new InvalidDataException("配置格式不正确。", ex); }
            if (root == null || !root.ContainsKey("version") || !root.ContainsKey("records") || !root.ContainsKey("groups"))
                throw new NotSupportedException("同名文件不属于马头输入法，已保留原文件。");
            if (Value<int>(root, "version") != 1) throw new NotSupportedException("该版本的个人配置无法读取，已保留原文件。");
            var anchor = Value<Fields>(root, "anchor");
            Check(Percent(Value<object>(anchor, "x")) && Percent(Value<object>(anchor, "y")), "候选窗位置超出范围。");
            var general = Value<object[]>(root, "general");
            Check(general.Length == 4 && Array.TrueForAll(general, x => x is bool), "综合设置格式不正确。");
            var output = new StringBuilder("MATOU1\n");
            int normal = root.ContainsKey("normalCount") ? Value<int>(root, "normalCount") : 2;
            Check(normal >= 1 && normal <= 6, "普通候选数需为 1～6 的整数。");
            output.Append("N\t").Append(normal).Append('\n');
            // Legacy profiles and snapshots omit this flag and default to enabled.
            if (root.ContainsKey("autoSegment") && !Value<bool>(root, "autoSegment"))
                output.Append("A\t0\n");
            var keys = Value<object[]>(root, "keys");
            CheckKeys(keys, output);
            if (root.ContainsKey("quick")) WriteQuick(Value<object[]>(root, "quick"), keys, output);
            WriteDictionary(root, output);
            string tsv = output.ToString();
            Check(Utf8.GetByteCount(tsv) <= MaxBytes, "词库超过 8 MB。");
            return tsv;
        }
    }
}
