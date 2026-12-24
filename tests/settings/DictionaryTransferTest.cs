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
