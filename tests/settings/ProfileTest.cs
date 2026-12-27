using System;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace Matou
{
    // Real embedded data, isolated storage. No registry changes, live Rime or game process.
    internal static class ProfileTest
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            Console.WriteLine("PASS " + label);
        }

        static void Reject(Action operation, string label)
        {
            try { operation(); }
            catch (InvalidDataException) { Check(true, label); return; }
            catch (IOException) { Check(true, label); return; }
            throw new Exception("Unexpected success: " + label);
        }

        static string Fixture()
        {
            return new JavaScriptSerializer().Serialize(new {
                version=1, groups=new[] { new { id=1, name="我的词库" } },
                records=new object[] {
                    new {
                        word="ABCD", group=1, py="", @protected=false,
                        items=new object[] {
                            new { text="XYZM", cuts=new[] {2,3}, enabled=true,
                                grid=new[] { new object[] {"AB", "", 0, null}, new object[] {"D","M",3,3}, new object[] {null,"Z",null,2} } },
                            new { text="④口□", cuts=new[] {1}, enabled=false, grid=(object)null }
                        }
                    },
                    new { word="D", group=1, py="", @protected=false, items=new[] {
                        new { text="M", cuts=new int[0], enabled=true, grid=(object)null } } },
                    new { word="操作", group=1, py="caozuo", @protected=true, items=new[] {
                        new { text="曹作", cuts=new int[0], enabled=false, grid=(object)null } } }
                },
                keys=new[] {"Enter","Space","Ctrl+Shift+J","Backspace","Escape","F5"},
                general=new[] {true,false,false,true}, anchor=new { x=6.25, y=100 }
            });
        }

        static void Run(string folder)
        {
            var store = new ProfileStore(folder);
            string json = Path.Combine(folder,"matou-profile.json"), backup = json + ".bak",
                runtime = Path.Combine(folder,"matou-user.tsv");
            var ranges = new JavaScriptSerializer().Deserialize<int[][]>(store.Glyphs());
            Check(ranges.Sum(pair => 1 + pair[1] - pair[0]) == 21993, "CN HUD cmap coverage");
            store.Initialize(true);
            var text = File.ReadAllText(runtime);
            var lines = text.Split('\n');
            Check(lines.Count(x => x.StartsWith("T\t")) == 1 && !lines.Any(x => x.StartsWith("P\t")) &&
                lines.Count(x => x.StartsWith("W\t")) == 1 && lines.Contains("T\t你家里人身体健康\tnijialirenshentijiankang") &&
                lines.Contains("W\t你家里人身体健康\t你+里人身体健康\t你\t+\t里人\t身体健康"),
                "one recommended phrase with four preset segments");
            Check(lines.Contains("N\t2") && store.Load().Contains("\"normalCount\":2"), "normal candidates default to two");
            Check(store.Load().Contains("\"autoSegment\":true") && !text.Contains("\nA\t"),
                "automatic segmentation enabled by default without changing legacy snapshot format");

            string fixture = Fixture();
            string original = ProfileCodec.Export(fixture);
            string disabled = fixture.Insert(1, "\"autoSegment\":false,");
            string enabled = fixture.Insert(1, "\"autoSegment\":true,");
            Check(original == ProfileCodec.Export(enabled) && !original.Contains("\nA\t"),
                "missing autoSegment behaves like true");
            store.Save(disabled);
            store.Initialize(true);
            string off = File.ReadAllText(runtime);
            Reject(() => store.Save(enabled, fixture), "stale import snapshot refused while saving");
            Check(store.Load() == disabled && off == original.Replace("N\t2\n", "N\t2\nA\t0\n"),
                "disabled autoSegment survives upgrade without changing words, cuts or keys");
            foreach (string invalid in new[] { "null", "0", "1", "\"false\"", "[]", "{}" })
                Reject(() => store.Save(fixture.Insert(1, "\"autoSegment\":" + invalid + ",")), "invalid autoSegment: " + invalid);
            Check(File.ReadAllText(json) == disabled && File.ReadAllText(runtime) == off,
                "invalid autoSegment leaves both snapshots intact");
            store.Save(enabled, disabled);
            Check(File.ReadAllText(runtime) == original && File.ReadAllText(backup) == disabled,
                "re-enabling autoSegment removes only its runtime override");
            foreach (int count in Enumerable.Range(1,6))
            {
                store.Save(fixture.Insert(1, "\"normalCount\":" + count + ","));
                Check(File.ReadAllText(runtime).Contains("\nN\t" + count + "\n"), "normal candidate count: " + count);
            }
            foreach (string invalid in new[] { "0", "7", "3.5", "\"3\"", "null", "true" })
                Reject(() => store.Save(fixture.Insert(1, "\"normalCount\":" + invalid + ",")), "invalid normal count: " + invalid);
            store.Save(fixture);
            store.Initialize(true);
            store.Initialize(false);
            text = File.ReadAllText(runtime);
            Check(store.Load() == fixture && !text.Contains("你家里人身体健康") && text.StartsWith("MATOU1\nN\t2\n") &&
                File.ReadAllBytes(runtime)[0] == 'M' && !text.Contains("\r"), "upgrade retains edits/deletions, no BOM/CR");
            Check(text.Contains("T\tABCD\tabcd\nW\tABCD\tXYZM\tXY\tZ\tM\nW\tABCD\t④口□\n") &&
                text.Contains("T\tD\td\nW\tD\tM\n") && text.Contains("T\t操作\tcaozuo\nP\t操作\n") && !text.Contains("曹作"),
                "uppercase matching, split toggle, partial pairs and protected word");
            Check(text.Contains("K\tsplit\tCtrl+Shift+J\n") && text.Contains("K\tnext\tF5\n"), "custom shortcuts");

            foreach (string bad in new[] { "⚡", "🐉", "④\uFE0F", "A\\tB", "X\\nY" })
                Reject(() => store.Save(fixture.Replace("④口□",bad)), "unsupported or multiline text: " + bad);
            foreach (string key in new[] { "F4","Alt+F4","Shift+J","Enter","Ctrl+Shift+J","F15" })
                Reject(() => store.Save(fixture.Replace("F5",key)), "invalid or conflicting key: " + key);
            Reject(() => store.Save(fixture.Replace("[2,3]","[2,2]")), "repeated boundary");
            Reject(() => store.Save(fixture.Replace("我的词库","测试⚡")), "unsupported library name");
            Reject(() => store.Save(fixture.Replace("XYZM","XY M").Replace("\"Z\",null,2","\" \",null,2")), "blank segment");
            Reject(() => store.Save(fixture.Replace("caozuo","cao-zuo")), "invalid pinyin");
            Reject(() => store.Save(fixture.Replace("6.25","-1")), "invalid position");
            Reject(() => store.Save(fixture.Replace("\"D\",\"M\",3","\"D\",\"M\",0")), "invalid pairing");
            Check(File.ReadAllText(json) == fixture && File.ReadAllText(runtime) == text, "failed validation never replaces files");

            string next = fixture.Replace("F5","Space");
            using (File.Open(runtime, FileMode.Open, FileAccess.Read, FileShare.Read))
                Reject(() => store.Save(next), "locked snapshot blocks save");
            Check(store.Load() == fixture && File.ReadAllText(runtime) == text, "failed snapshot swap rolls back JSON");
            store.Save(next);
            Check(File.ReadAllText(backup) == fixture && store.Load() == next, "rotate previous profile; next may share commit");
            File.Delete(runtime);
            Check(store.Load() == next && File.ReadAllText(runtime).Contains("K\tnext\tSpace\n"), "missing runtime snapshot repaired");
            File.WriteAllText(json, "{");
            Check(store.Load() == fixture && File.ReadAllText(json) == fixture && File.ReadAllText(runtime) == text,
                "backup recovery rebuilds runtime");
            File.WriteAllText(json, fixture.Replace("\"version\":1","\"version\":2"));
            try { store.Initialize(true); throw new Exception("downgrade must fail"); }
            catch (NotSupportedException) { Check(File.ReadAllText(json).Contains("\"version\":2"), "future schema preserved"); }
            File.WriteAllText(json, "{\"unrelated\":true}");
            try { store.Load(); throw new Exception("unrelated file must not be overwritten"); }
            catch (NotSupportedException) { Check(File.ReadAllText(json).Contains("unrelated"), "foreign JSON preserved"); }
            File.WriteAllText(json, fixture);
            File.WriteAllText(runtime, "foreign");
            Reject(() => store.Remove(), "refuse unrelated files");
            Check(File.Exists(backup) && File.Exists(json), "validate all files before removal");
            File.WriteAllText(runtime, text);
            var other = Path.Combine(folder, "other.txt");
            File.WriteAllText(other,"keep");
            store.Remove();
            Check(Directory.GetFiles(folder).Single() == other, "explicit removal only touches owned data");
            store.Initialize(false);
            store.Initialize(true);
            Check(!File.ReadAllText(runtime).Contains("W\t") && !store.Load().Contains("推荐词库"), "optional recommendation remains off");
        }

        static void QuickBindings(string folder)
        {
            var codec = new JavaScriptSerializer();
            var store = new ProfileStore(folder);
            string legacy = Fixture(), before = ProfileCodec.Export(legacy);
            store.Save(legacy);
            store.Initialize(false);
            Check(store.Load() == legacy && !before.Contains("\nQ\t"), "upgrade keeps profiles without quick bindings");

            var profile = (Fields)codec.DeserializeObject(legacy);
            var slots = Enumerable.Range(1, 6).Select(i => new Fields {
                {"key", i.ToString()}, {"text", ""}, {"cuts", new int[0]}
            }).ToArray();
            profile["quick"] = slots;
            Check(ProfileCodec.Export(codec.Serialize(profile)) == before, "empty quick slots leave all keys and terms unchanged");
            slots[0]["text"] = "下路没闪等我一起抓";
            slots[0]["cuts"] = new[] {4,6};
            slots[1]["key"] = "Ctrl+A";
            slots[1]["text"] = "集合";
            slots[2]["key"] = "Alt+0";
            slots[2]["text"] = "007";
            slots[3]["key"] = "F12";
            slots[3]["text"] = new string('好', 48);
            slots[3]["cuts"] = Enumerable.Range(1, 47).ToArray();
            slots[4]["key"] = "F5"; // Empty slot must not steal the existing Next binding.
            string saved = codec.Serialize(profile);
            store.Save(saved);
            store.Initialize(true);
            string runtime = Path.Combine(folder, "matou-user.tsv");
            string lines = "Q\t1\t下路没闪\t等我\t一起抓\nQ\tCtrl+A\t集合\nQ\tAlt+0\t007\nQ\tF12" +
                String.Concat(Enumerable.Repeat("\t好", 48)) + "\n";
            string expected = before.Insert(before.IndexOf("T\tABCD", StringComparison.Ordinal), lines);
            Check(store.Load() == saved && File.ReadAllText(runtime) == expected, "quick slot order, one or 48 parts and custom keys");
            Check(DictionaryTransfer.Export(saved, 0) == DictionaryTransfer.Export(legacy, 0),
                "quick keys and private messages excluded from dictionary sharing");

            Action reject = () => store.Save(codec.Serialize(profile));
            foreach (var bad in new object[] { null, new object[0], slots.Take(5).ToArray(), slots.Concat(slots).ToArray() })
            {
                profile["quick"] = bad;
                Reject(reject, "invalid quick slot count or type");
            }
            profile["quick"] = slots;
            foreach (string bad in new[] { "6", "F5", "12", "F4", "F13", "A", "Ctrl+a", "Shift+3", "Ctrl+Alt+1", "Ctrl+F8", "1\n" })
            {
                slots[0]["key"] = bad;
                Reject(reject, "invalid, duplicate or conflicting quick key " + bad.Trim());
            }
            slots[0]["key"] = "1";
            foreach (object cuts in new object[] { null, new[] {0}, new[] {9}, new[] {4,4}, new[] {6,4}, new[] {"4"} })
            {
                slots[0]["cuts"] = cuts;
                Reject(reject, "invalid quick cuts " + codec.Serialize(cuts));
            }
            slots[0]["cuts"] = new[] {1,2};
            slots[0]["text"] = "下 路";
            Reject(reject, "blank quick segment");
            slots[0]["text"] = "";
            Reject(reject, "unbound quick slot with cuts");
            slots[0]["cuts"] = new int[0];
            foreach (string bad in new[] { " ", "⚡", "a\nb", "a\tb", "a\0b", new string('好',49) })
            {
                slots[0]["text"] = bad;
                Reject(reject, "invalid quick text " + codec.Serialize(bad));
            }
            Check(store.Load() == saved && File.ReadAllText(runtime) == expected,
                "invalid quick binding leaves saved settings and engine snapshot untouched");
            slots[0]["text"] = "";
            store.Save(codec.Serialize(profile));
            Check(File.ReadAllText(runtime) == expected.Replace("Q\t1\t下路没闪\t等我\t一起抓\n", ""),
                "clearing one binding preserves all other data");
        }

        // An optional argument supplies the actual pre-upgrade export. Never
        // package the old dictionary with the settings program or tests.
        static void Migration(string folder, string legacyExport)
        {
            var serializer = new JavaScriptSerializer();
            var store = new ProfileStore(folder);
            var root = (Fields)serializer.DeserializeObject(ProfileCodec.Initial(true));
            string json = Path.Combine(folder, "matou-profile.json");
            var original = ((object[])root["records"])[0];
            var earlier = new {
                word="你家里人身体健康", group=2, py="nijialirenshentijiankang", @protected=false,
                items=new[] { new { text="你加里仁身体健康", cuts=new int[0], enabled=false, grid=(object)null } }
            };
            var extra = new { word="保留", group=2, py="baoliu", @protected=false, items=new object[0] };
            root["records"] = new object[] { extra, earlier };
            root["normalCount"] = 4;
            root["autoSegment"] = false;
            var prior = serializer.Serialize(root);
            store.Save(prior);
            Check(store.Load() == prior, "ordinary reads do not change the previous example");
            store.Initialize(false);
            root["records"] = new object[] { extra, original };
            var revised = serializer.Serialize(root);
            Check(store.Load() == revised, "update only the old example and retain ordering and settings");
            store.Initialize(true);
            Check(store.Load() == revised && File.ReadAllText(json + ".bak") == prior,
                "repeat upgrade preserves previous example backup");
            var merged = prior.Replace("\"name\":\"推荐词库\"", "\"name\":\"推荐词库\",\"merged\":true");
            store.Save(merged);
            store.Initialize(true);
            Check(merged != prior && store.Load() == merged && !DictionaryTransfer.Export(merged, 2).Contains("\"merged\""),
                "merged library survives migration without sharing local metadata");
            foreach (var edit in new[] {
                prior.Replace("你加里仁身体健康","你家里人很健康"),
                prior.Replace("\"cuts\":[]","\"cuts\":[4]").Replace("\"enabled\":false","\"enabled\":true"),
                prior.Replace("推荐词库","我的示例")
            })
            {
                store.Save(edit);
                store.Initialize(true);
                Check(store.Load() == edit, "keep a personalized previous example or renamed library");
            }
            root.Remove("normalCount");
            root["records"] = new object[0];
            var empty = serializer.Serialize(root);
            store.Save(empty);
            store.Initialize(true);
            Check(store.Load() == empty, "do not repopulate an emptied recommendation group");

            // Even 536 rows in the original group are insufficient without an exact match.
            root["records"] = Enumerable.Range(1,536).Select(n => new {
                word="词条"+n, py="", group=2, @protected=true, items=new object[0]
            }).ToArray();
            string unrelated = serializer.Serialize(root);
            store.Save(unrelated);
            store.Initialize(true);
            Check(store.Load() == unrelated, "preserve 536 unrelated user rows");
            if (legacyExport == null) return;

            var legacy = (object[])serializer.DeserializeObject(File.ReadAllText(legacyExport));
            Check(legacy.Length == 536, "legacy export size");
            root["records"] = legacy;
            var old = serializer.Serialize(root);
            store.Save(old);
            Check(store.Load() == old, "loading does not migrate");
            store.Initialize(true);
            string migrated = store.Load();
            var updated = (Fields)serializer.DeserializeObject(migrated);
            Check((int)updated["normalCount"] == 2 &&
                serializer.Serialize(updated["records"]) == serializer.Serialize(new[] { original }),
                "complete preview dictionary migrates to a single default");
            store.Initialize(true);
            Check(store.Load() == migrated && File.ReadAllText(json + ".bak") == old, "migration runs once and preserves backup");

            var changed = (Fields)legacy[0];
            string py = (string)changed["py"];
            changed["py"] = "edited";
            string edited = serializer.Serialize(root);
            store.Save(edited);
            store.Initialize(true);
            Check(store.Load() == edited, "one spelling edit preserves the whole old library");
            changed["py"] = py;
            var choices = legacy.Cast<Fields>().Select(r => (object[])r["items"]).First(a => a.Length > 1);
            Array.Reverse(choices);
            edited = serializer.Serialize(root);
            store.Save(edited);
            store.Initialize(true);
            Check(store.Load() == edited, "user-defined rewrite priorities preserved");
            Array.Reverse(choices);
            var choice = (Fields)choices[0];
            choice["enabled"] = true;
            edited = serializer.Serialize(root);
            store.Save(edited);
            store.Initialize(true);
            Check(store.Load() == edited, "segmentation preference changes preserved");
            choice["enabled"] = false;
            root["records"] = legacy.Skip(1).ToArray();
            string deleted = serializer.Serialize(root);
            store.Save(deleted);
            store.Initialize(true);
            Check(store.Load() == deleted, "one deletion prevents migration");
            root["groups"] = ((object[])root["groups"]).Concat(new[] { new { id=3, name="第三个词库" } }).ToArray();
            root["normalCount"] = 5;
            var custom = new[] { 1, 2, 3 }.Select(id => new {
                word="自建"+id, py="", group=id, @protected=true, items=new object[0]
            }).Cast<object>().ToArray();
            root["records"] = legacy.Take(7).Concat(custom).Concat(legacy.Skip(7)).ToArray();
            store.Save(serializer.Serialize(root));
            store.Initialize(false);
            var result = (Fields)serializer.DeserializeObject(store.Load());
            Check((int)result["normalCount"] == 5 && ((object[])result["groups"]).Length == 3 &&
                serializer.Serialize(result["records"]) == serializer.Serialize(new[] { original }.Concat(custom).ToArray()),
                "migration keeps personal additions, extra groups and display preferences");
            ((Fields)original)["py"] = "custom";
            root["records"] = legacy.Concat(new[] { original }).ToArray();
            store.Save(serializer.Serialize(root));
            store.Initialize(true);
            result = (Fields)serializer.DeserializeObject(store.Load());
            Check(serializer.Serialize(result["records"]) == serializer.Serialize(new[] { original }),
                "a user-defined phrase wins a name collision");
        }

        public static void Main(string[] args)
        {
            string folder = Path.Combine(Path.GetTempPath(), "MatouProfileTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                Run(folder);
                QuickBindings(Path.Combine(folder, "quick"));
                DictionaryTransferTest.Run();
                Migration(Path.Combine(folder, "upgrade"), args.Length == 0 ? null : args[0]);
            }
            finally { Directory.Delete(folder, true); }
        }
    }
}
