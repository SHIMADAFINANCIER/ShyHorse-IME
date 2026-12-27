using System;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace Matou
{
    // Text-only fixtures. No system clipboard, registry or user files.
    internal static class DictionaryTransferTest
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        static void Check(bool ok, string label)
        {
            if (!ok) throw new Exception("Dictionary transfer: " + label);
        }

        static void Reject(string profile, string text)
        {
            try { DictionaryTransfer.Preview(profile, text); }
            catch (InvalidDataException) { return; }
            catch (NotSupportedException) { return; }
            throw new Exception("Dictionary transfer accepted malformed clipboard content");
        }

        static Fields SquareRow(int id, string word, string py, bool protect, object choice = null)
        {
            return (Fields)Json.DeserializeObject(Json.Serialize(new {
                id = id.ToString("x24"), word, py, @protected = protect,
                items = choice == null ? new object[0] : new[] { choice },
                imports = id, createdAt = "2026-12-27T10:00:00Z"
            }));
        }

        static void RejectSquare(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Invalid square import accepted");
        }

        static string Merge(string profile, DictionaryTransfer.SquarePlan plan)
        {
            var local = (Fields)Json.DeserializeObject(profile);
            local["groups"] = plan.groups;
            local["records"] = plan.records;
            return Json.Serialize(local);
        }

        static void Square(string profile)
        {
            string empty = ProfileCodec.Initial(false);
            var old = SquareRow(1, "你家里人身体健康", "nijialirenshentijiankang", false,
                new { text="你加里仁身体健康", enabled=false, cuts=new int[0], grid=(object)null });
            var oldPlan = DictionaryTransfer.SquarePreview(empty, new[] { old }, 0, "推荐词库");
            var imported = Merge(empty, oldPlan);
            Check(oldPlan.groupId != 2 && ProfileCodec.MigrateRecommended(imported) == imported,
                "imported library changed on upgrade");
            var recommended = (Fields)Json.DeserializeObject(ProfileCodec.Initial(true));
            recommended["records"] = new object[0];
            string cleared = Json.Serialize(recommended);
            var direct = DictionaryTransfer.SquarePreview(cleared, new[] { old }, 2, null);
            string curated = Merge(cleared, direct);
            Check(direct.groupId == 2 && ProfileCodec.MigrateRecommended(curated) == curated &&
                !DictionaryTransfer.Export(curated, 2).Contains("\"merged\""),
                "import into the existing recommendation group must survive a later upgrade");

            // Repeated substrings cannot identify their own positions. The
            // four explicit offsets must survive independently of the cuts.
            string sentence = String.Concat(Enumerable.Repeat("出门先看地图", 8));
            string text = String.Concat(Enumerable.Repeat("开局先看小图", 8));
            var repeated = Enumerable.Range(0, 4).Select(n => new object[] {
                sentence.Substring(n * 12, 12), text.Substring(n * 12, 12), n * 12, n * 12
            }).ToArray();
            var full = SquareRow(1, sentence, "a", false,
                new { text, enabled=true, cuts=new[] {1, 12, 24, 36}, grid=repeated });
            var longPlan = DictionaryTransfer.SquarePreview(empty, new[] { full }, 1, null);
            var saved = Merge(empty, longPlan);
            var publicText = DictionaryTransfer.CloudExport(saved, 1, sentence,
                Json.Serialize(new { name="我的词库", records=longPlan.records }));
            Check(longPlan.records.Length == 1 && publicText.Contains(Json.Serialize(repeated)) &&
                publicText.Contains("[1,12,24,36]") && !publicText.Contains("我的词库") &&
                DictionaryTransfer.Export(saved, 1).Contains(Json.Serialize(repeated)),
                "48-character sentence split into words or repeated grid offsets lost");

            var local = (Fields)Json.DeserializeObject(profile);
            var original = (Fields)((object[])local["records"])[0];
            var items = (object[])original["items"];
            string word = (string)original["word"], py = (string)original["py"];
            var review = Json.Serialize(new { name="我的词库", records=new[] { original } });
            int count;
            var upload = DictionaryTransfer.CloudExport(profile, 1, word, review, out count);
            var doc = (Fields)Json.DeserializeObject(upload);
            Check(count == 2 && ((object[])doc["records"]).Length == 1 && upload.Contains("词条广场") &&
                !upload.Contains("我的词库") && !upload.Contains("保护词库") && !upload.Contains("操作") &&
                !upload.Contains("keys"), "one complete record, two schemes, no local metadata");
            RejectSquare(() => DictionaryTransfer.CloudExport(profile, 1, word, review.Replace("我的词库", "已改名")));
            var added = new { text="愿你身体健康", enabled=true, cuts=new[] {2,4}, grid=new[] {
                new object[] { "身体","身体",4,2 }, new object[] { "健康","健康",6,4 },
                new object[] { null,"愿你",null,0 }, new object[] { "你","",0,null }
            } };
            var entries = new[] {
                SquareRow(1, word, py, false, items[1]), SquareRow(2, word, py, false, added),
                SquareRow(3, "操作", "caozuo", true), SquareRow(4, word, py, false, added),
                SquareRow(5, "下路 集合", "xialujihe", false)
            };
            var cached = Json.Serialize(entries);
            var merged = DictionaryTransfer.SquarePreview(profile, entries, 1, null);
            Check(merged.groupId == 1 && merged.groups.Length == 2 && merged.records.Length == 3 &&
                merged.ids.SequenceEqual(new[] { 2, 5 }.Select(id => id.ToString("x24"))) &&
                merged.duplicates == 3 && merged.conflicts == 0 && !merged.hasProtected &&
                Json.Serialize(entries) == cached, "cross-group and intra-page duplicate tracking");
            var choices = (object[])((Fields)merged.records[0])["items"];
            Check(choices.Length == 3 && Json.Serialize(choices.Take(2)) == Json.Serialize(items) &&
                Json.Serialize(((Fields)choices[2])["grid"]) == Json.Serialize(added.grid) &&
                (string)((Fields)merged.records[2])["word"] == "下路 集合", "append, grid offsets and literal spaces");
            var result = Merge(profile, merged);
            Check(ProfileCodec.Export(result).Contains("W\t你家里人身体健康\t愿你身体健康\t愿你\t身体\t健康\n") &&
                !result.Contains("createdAt") && !result.Contains("imports"), "no server metadata or implicit subwords");
            var confirmation = Json.Serialize(new { name="我的词库", records=new[] { merged.records[0] } });
            string single = DictionaryTransfer.CloudExport(result, 1, word, confirmation, out count);
            Check(count == 3 && !single.Contains("下路 集合"), "single upload does not include other rows in the same group");
            Console.WriteLine("PASS square privacy, exact selection, complete schemes, duplicate credit and append order");

            var pairing = new[] { new object[] { "你","您",0,0 }, new object[] { "好","好",1,1 } };
            var rewrite = new { text="您好", enabled=true, cuts=new[] {1}, grid=pairing };
            var mixed = new[] {
                SquareRow(1, "你好", "nihao", false, rewrite),
                SquareRow(2, "你好", "nihao", false, new { text="您好", enabled=false, cuts=new[] {1}, grid=pairing }),
                SquareRow(3, "你好", "nihao", false, new { text="您好", enabled=true, cuts=new int[0], grid=pairing }),
                SquareRow(4, "你好", "nihao", false, new { text="您好", enabled=true, cuts=new[] {1}, grid=(object)null }),
                SquareRow(5, "你好", "nhao", false, rewrite),
                SquareRow(6, "你好", "nhao", false, new { text="您好呀", enabled=false, cuts=new[] {1}, grid=pairing }),
                SquareRow(7, "你好", "nihao", true), SquareRow(8, "你好", "nihao", false),
                SquareRow(9, "你好", "nhao", false, rewrite), SquareRow(10, "再见", "zaijian", false)
            };
            var conflict = DictionaryTransfer.SquarePreview(empty, mixed, 0, " 我的词库 ");
            Check(conflict.name == "我的词库 (2)" && conflict.groupId == 3 && conflict.hasProtected &&
                conflict.extraNames.Length == 6 && conflict.extraNames[0] == "我的词库 (3)" &&
                conflict.conflicts == 7 && conflict.duplicates == 1 && conflict.ids.Length == 9 &&
                conflict.groups.Length == 8 && conflict.records.Length == 8 &&
                ((object[])((Fields)conflict.records[4])["items"]).Length == 2, "lossless conflict grouping");
            var repeat = DictionaryTransfer.SquarePreview(Merge(empty, conflict), mixed, 0, "不用创建");
            Check(repeat.ids.Length == 0 && repeat.duplicates == 10 && repeat.conflicts == 0 &&
                repeat.groups.Length == 8 && !repeat.hasProtected, "all schemes survive without creating an empty group");
            var collision = DictionaryTransfer.SquarePreview(Merge(empty, conflict),
                new[] { SquareRow(14, "你好", "nihao", true, rewrite) }, conflict.groupId, null);
            Check(collision.ids.Length == 1 && collision.hasProtected && collision.conflicts == 1 &&
                collision.extraNames.Length == 1 && collision.groups.Length == 9,
                "incompatible existing target remains untouched");
            Console.WriteLine("PASS square conflicts preserve pinyin, protected and plain terms, cuts, grids and enabled flags");

            RejectSquare(() => DictionaryTransfer.SquarePreview(empty, mixed, -1, null));
            RejectSquare(() => DictionaryTransfer.SquarePreview(empty, mixed, 0, "全部词库"));
            RejectSquare(() => DictionaryTransfer.SquarePreview(empty, mixed, 0, " "));
            RejectSquare(() => DictionaryTransfer.SquarePreview(empty, new object[0], 1, null));
            RejectSquare(() => DictionaryTransfer.SquarePreview(empty, mixed.Concat(mixed).ToArray(), 1, null));
            RejectSquare(() => DictionaryTransfer.SquarePreview(empty, new[] { old, old }, 1, null));
            RejectSquare(() => DictionaryTransfer.ValidateSquareEntry(SquareRow(1, "你好", "ni3", false)));
            RejectSquare(() => DictionaryTransfer.ValidateSquareEntry(SquareRow(1, "你好", "ni", false,
                new { text="您好", enabled=true, cuts=new[] {2}, grid=pairing })));
            RejectSquare(() => DictionaryTransfer.ValidateSquareEntry(SquareRow(1, "你好", "ni", false,
                new { text="您好", enabled=true, cuts=new[] {1}, grid=pairing, hidden="invalid" })));
            mixed[0]["items"] = new[] { ((object[])mixed[0]["items"])[0], ((object[])mixed[1]["items"])[0] };
            RejectSquare(() => DictionaryTransfer.ValidateSquareEntry(mixed[0]));
            old.Add("group", 1);
            RejectSquare(() => DictionaryTransfer.ValidateSquareEntry(old));
            Console.WriteLine("PASS square target selection, page bounds and strict entry validation");
        }

        internal static void Run()
        {
            var cells = new[] {
                new object[] { "你", "你", 0, 0 }, new object[] { "家", "+", 1, 1 },
                new object[] { "里人", "里人", 2, 2 }, new object[] { "身体健康", "身体健康", 4, 4 }
            };
            var source = Json.Serialize(new {
                version=1, keys=new[] { "Enter","Space","Ctrl+Shift+J","Backspace","Escape","F5" },
                general=new[] { true,false,false,true }, anchor=new { x=38, y=94 }, normalCount=5, autoSegment=false,
                groups=new[] { new { id=1, name="我的词库" }, new { id=9, name="保护词库" } },
                records=new object[] {
                    new { group=1, word="你家里人身体健康", py="nijialirenshentijiankang", @protected=false,
                        items=new object[] {
                            new { text="你+里人身体健康", enabled=true, cuts=new[] {1,2,4}, grid=cells },
                            new { text="身体健康", enabled=false, cuts=new[] {2}, grid=(object)null }
                        }
                    },
                    new { group=9, word="操作", py="caozuo", @protected=true, items=new object[0] }
                }
            });
            var single = (Fields)Json.DeserializeObject(DictionaryTransfer.Export(source, 9));
            Check((string)single["format"] == "ShyHorse-IME.Dictionary" && (int)single["version"] == 1 &&
                single.Count == 4 && ((object[])single["groups"]).Length == 1 &&
                (string)((Fields)((object[])single["records"]).Single())["word"] == "操作", "scope or settings leak");

            string empty = ProfileCodec.Initial(false);
            Square(source);
            string all = DictionaryTransfer.Export(source, 0);
            var plan = DictionaryTransfer.Preview(empty, all);
            Check(plan.total == 2 && plan.duplicates == 0 && plan.conflicts == 0 &&
                plan.groups.Length == 2 && plan.records.Length == 2, "multi-library counts");
            var local = (Fields)Json.DeserializeObject(empty);
            local["groups"] = ((object[])local["groups"]).Concat(plan.groups).ToArray();
            local["records"] = plan.records;
            string merged = Json.Serialize(local);
            string engine = ProfileCodec.Export(merged);
            var renamed = (Fields)plan.groups[0];
            Check((string)renamed["name"] != "我的词库" && (int)renamed["id"] != 1 &&
                (int)((Fields)plan.records[0])["group"] == (int)renamed["id"], "name or id collision");
            Check(engine.StartsWith(ProfileCodec.Export(empty), StringComparison.Ordinal) &&
                engine.Contains("T\t你家里人身体健康\tnijialirenshentijiankang\n" +
                    "W\t你家里人身体健康\t你+里人身体健康\t你\t+\t里人\t身体健康\nW\t你家里人身体健康\t身体健康\n") &&
                engine.Contains("T\t操作\tcaozuo\nP\t操作\n"), "priority, pinyin, protected words or local preferences");
            var choices = ((object[])((Fields)plan.records[0])["items"]).Cast<Fields>().ToArray();
            Check(Json.Serialize(choices[0]["grid"]) == Json.Serialize(cells) &&
                !(bool)choices[1]["enabled"] && Json.Serialize(choices[1]["cuts"]) == "[2]", "grid or disabled cuts");
            var repeat = DictionaryTransfer.Preview(merged, all);
            Check(repeat.duplicates == 2 && repeat.records.Length == 0 && repeat.groups.Length == 0, "repeat import");
            choices[0]["cuts"] = new[] { 2, 4 };
            var mixed = DictionaryTransfer.Preview(Json.Serialize(local), all);
            Check(mixed.duplicates == 1 && mixed.conflicts == 1 && mixed.groups.Length == 1 &&
                mixed.records.Length == 1, "changed cuts mistaken for an identical entry");

            Reject(empty, "普通聊天文本");
            Reject(empty, source);
            Reject(empty, all.Substring(0, all.Length / 2));
            var invalid = (Fields)Json.DeserializeObject(all);
            invalid["version"] = 2;
            Reject(empty, Json.Serialize(invalid));
            invalid["version"] = 1;
            ((Fields)((object[])invalid["records"])[1])["py"] = "cao-zuo";
            Reject(empty, Json.Serialize(invalid));
            Console.WriteLine("PASS dictionary sharing, remapping, cuts, grid, priority, duplicate/conflict detection and validation");
        }
    }
}
