using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace Matou
{
    // Exercise the actual WebView, native validation, profile and Rime snapshot.
    // All paths are fresh and all dictionary data is synthetic.
    internal static class MergeUiTest
    {
        static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "merge-ui-" + Guid.NewGuid().ToString("N"));
        static readonly string Runtime = Path.Combine(Root, "matou-user.tsv");
        static readonly ProfileStore Store = new ProfileStore(Root);
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        static WebView2 page;
        static int saves;

        static object Phrase(int group, string word, string py, bool protect, params object[] items)
        {
            return new { group, word, py, @protected = protect, items };
        }

        static object Rewrite(string text, int[] cuts, params object[][] grid)
        {
            return new { text, cuts, enabled = cuts.Length > 0, grid = grid.Length == 0 ? null : grid };
        }

        static string Fixture()
        {
            var data = (Fields)Json.DeserializeObject(ProfileCodec.Initial(false));
            data["groups"] = new[] {
                new { id = 7, name = "我的词库" }, new { id = 21, name = "团战配合" },
                new { id = 34, name = "峡谷支援" }, new { id = 2, name = "推荐词库" }
            };
            var first = Rewrite("注意站位", new[] { 2 });
            data["records"] = new[] {
                Phrase(7, "准备接团", "zhunbeijietuan", false, first, Rewrite("先看站位", new int[0])),
                Phrase(7, "中路集合", "zhonglujihe", false),
                Phrase(7, "重开", "chongkai", false),
                Phrase(7, "大龙", "dalong", false),
                Phrase(7, "等我到了", "dengwodaole", false, Rewrite("等我到了再打", new[] { 4 },
                    new object[] { "等我到了", "等我到了", 0, 0 }, new object[] { null, "再打", null, 4 })),
                Phrase(21, "准备接团", "zhunbeijietuan", false, first, Rewrite("准备团战", new[] { 2 },
                    new object[] { "准备", "准备", 0, 0 }, new object[] { "接团", "团战", 2, 2 })),
                Phrase(21, "中路集合", "zhonglujihe", false),
                Phrase(21, "河道有眼", "hedaoyouyan", false),
                Phrase(34, "准备接团", "zhunbeijietuan", false, Rewrite("等我先手", new[] { 2 })),
                Phrase(34, "下路支援", "xialuzhiyuan", false),
                Phrase(34, "重开", "zhongkai", false),
                Phrase(34, "大龙", "dalong", true),
                Phrase(34, "等我到了", "dengwodaole", false, Rewrite("等我到了再打", new[] { 2, 4 },
                    new object[] { "等我", "等我", 0, 0 }, new object[] { "到了", "到了", 2, 2 },
                    new object[] { null, "再打", null, 4 })),
                // Exact previous recommendation. An upgrade must not replace it
                // once the user has explicitly merged into this library.
                Phrase(2, "你家里人身体健康", "nijialirenshentijiankang", false,
                    Rewrite("你加里仁身体健康", new int[0]))
            };
            data["quick"] = Enumerable.Range(1, 6).Select(i =>
                new { key = i.ToString(), text = i == 1 ? "敌人消失" : "", cuts = i == 1 ? new[] { 2 } : new int[0] }).ToArray();
            return Json.Serialize(data);
        }

        static void Check(bool ok, string cause)
        {
            if (!ok) throw new Exception(cause);
        }

        static Task<string> Eval(string js)
        {
            return page.ExecuteScriptAsync("(()=>{const q=s=>document.querySelector(s), all=s=>[...document.querySelectorAll(s)]," +
                "click=s=>q(s).click(), source=id=>all('.merge-sources input[type=checkbox]').find(n=>+n.value===id)," +
                "target=id=>{const t=q('.merge-target');t.value=id;t.dispatchEvent(new Event('change',{bubbles:true}))};" +
                js + "})()");
        }

        static async Task Wait(string condition)
        {
            for (int i = 0; i < 120; ++i)
            {
                if (page.CoreWebView2 != null && await Eval("return !!(" + condition + ")") == "true") return;
                await Task.Delay(75);
            }
            var status = page.Parent.Controls.OfType<Label>().Single().Text;
            var info = page.CoreWebView2 == null ? "" : await Eval("return document.body.innerText.slice(-800)");
            throw new Exception("Timeout: " + condition + " / " + status + " / " + info);
        }

        static async Task Snapshot(string name)
        {
            await Task.Delay(160);
            using (var file = File.Create(Path.Combine(Root, name + ".png")))
                await page.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
        }

        static Fields[] Rows(Fields data, string key)
        {
            return ((object[])data[key]).Cast<Fields>().ToArray();
        }

        static Fields Row(Fields data, int group, string word)
        {
            return Rows(data, "records").Single(r => (int)r["group"] == group && (string)r["word"] == word);
        }

        // WebView2 can reorder JSON object keys. Array order is significant.
        static bool Same(object left, object right)
        {
            var a = left as Fields;
            var b = right as Fields;
            if (a != null && b != null)
                return a.Count == b.Count && a.Keys.All(k => b.ContainsKey(k) && Same(a[k], b[k]));
            var first = left as object[];
            var second = right as object[];
            if (first != null && second != null)
                return first.Length == second.Length && first.Zip(second, Same).All(value => value);
            return Object.Equals(left, right);
        }

        static void CheckMerge(string baseline, bool prefer, bool all)
        {
            string saved = new ProfileStore(Root).Load();
            var before = (Fields)Json.DeserializeObject(baseline);
            var current = (Fields)Json.DeserializeObject(saved);
            var groups = Rows(current, "groups").Select(g => (int)g["id"]).OrderBy(id => id);
            Check(groups.SequenceEqual(all ? new[] { 7 } : prefer ? new[] { 2, 7 } : new[] { 2, 7, 34 }),
                "Wrong source libraries removed or retained");
            foreach (var key in before.Keys.Where(k => k != "records" && k != "groups"))
                Check(Same(before[key], current[key]), "Unrelated setting changed: " + key);
            if (!all) Check(DictionaryTransfer.Export(baseline, 2) == DictionaryTransfer.Export(saved, 2),
                "Unselected library changed");

            var records = Rows(current, "records");
            Check(records.Length == (prefer ? 8 : 11) &&
                records.Count(r => (int)r["group"] == 7) == (all ? 8 : 7), "Duplicate or missing word");
            Check((string)Row(current, 7, "河道有眼")["py"] == "hedaoyouyan" &&
                (string)Row(current, 7, "下路支援")["py"] == "xialuzhiyuan", "Missing nonconflicting source record");
            if (all) Row(current, 7, "你家里人身体健康");
            foreach (var word in new[] { "中路集合", "重开", "大龙", "等我到了" })
            {
                Check(Same(Row(current, 7, word), Row(before, 7, word)),
                    "Target was overwritten: " + word);
                if (!prefer && word != "中路集合")
                    Check(Same(Row(current, 34, word), Row(before, 34, word)),
                        "Conflicting source was changed: " + word);
            }
            var choices = Rows(Row(current, 7, "准备接团"), "items");
            var expected = Rows(Row(before, 7, "准备接团"), "items")
                .Concat(Rows(Row(before, 21, "准备接团"), "items").Skip(1))
                .Concat(Rows(Row(before, 34, "准备接团"), "items")).ToArray();
            Check(Same(choices, expected), "Wrong rewrite priority, grid, cuts or duplicate");
            string tsv = File.ReadAllText(Runtime);
            Check(tsv == ProfileCodec.Export(saved) && tsv.Contains("W\t准备接团\t准备团战\t准备\t团战\n") &&
                tsv.Contains("Q\t1\t敌人\t消失\n"), "Saved profile and Rime snapshot diverged");
        }

        static async Task Open()
        {
            await Eval("click('.lib-groups [aria-label=我的词库]');click('.merge-group')");
            await Wait("q('.merge-dialog:modal') && q('.merge-target').value==='7' && !source(7) && " +
                "all('.merge-sources input:checked').length===0 && q('.merge-confirm').disabled && !q('.merge-prefer').checked");
        }

        static async Task SelectSources()
        {
            await Eval("source(21).click();source(34).click()");
            await Wait(@"!q('.merge-confirm').disabled && q('.merge-total').textContent==='5 → 7 个原词' &&
                ['added','combined','duplicates'].map(k=>q('.merge-'+k).textContent).join(',')==='2,2,1' &&
                ['重开','大龙','等我到了'].every(s=>q('.merge-conflicts')?.innerText.includes(s))");
        }

        static async Task Confirm(int writes)
        {
            await Eval("click('.merge-confirm')");
            await Wait("!q('.merge-dialog[open]') && !q('#shy-dict-studio').inert && q('.lib-acts button')?.innerText==='撤销'");
            Check(saves == writes, "Unexpected save count after merge");
        }

        static async Task Undo(string initial, int writes)
        {
            await Eval("click('.lib-acts button')");
            await Wait("!q('#shy-dict-studio').inert && q('.lib-notice').innerText.includes('已撤销')");
            Check(saves == writes && Same(Json.DeserializeObject(Store.Load()), Json.DeserializeObject(initial)) &&
                File.ReadAllText(Runtime) == ProfileCodec.Export(initial),
                "Undo did not restore the exact pre-merge profile and snapshot");
        }

        static async Task Exercise(SettingsForm form)
        {
            string initial = Store.Load();
            Check(ProfileCodec.MigrateRecommended(initial) != initial, "Migration fixture does not match the previous default");
            await Wait("q('.merge-group') && !q('#shy-dict-studio').inert");
            await Snapshot("entry");
            await Open();
            await Eval("target(21)");
            await Wait("!source(21) && source(7) && source(34) && source(2)");
            await Eval("target(7);click('.merge-all')");
            await Wait("all('.merge-sources input:checked').length===3");
            await Eval("click('.merge-all')");
            await Wait("q('.merge-confirm').disabled && !q('.merge-sources input:checked')");
            await SelectSources();
            await Snapshot("preview");
            await Eval("click('.merge-list summary')");
            await Wait(@"all('.merge-version small').map(n=>n.innerText.split(' ')[0]).join(',')==='chongkai,zhongkai,chongkai'");
            await Snapshot("pinyin");
            await Eval("click('.merge-list summary')");
            await Eval("all('.merge-list summary').find(el=>el.innerText.includes('等我到了')).click()");
            await Wait(@"all('details[open] .merge-version').length===3 && all('.merge-grid').length===3 &&
                all('.merge-phrase').map(el=>el.textContent).join(',')==='等我到了 │ 再打,等我 │ 到了 │ 再打,等我到了 │ 再打'");
            await Eval("q('.merge-list details[open] .merge-version').scrollIntoView({block:'start'})");
            await Snapshot("compare");
            await Eval("click('.merge-prefer');source(34).click()");
            await Wait("q('.merge-conflicts').hidden && !q('.merge-prefer').checked && q('.merge-added').textContent==='1'");
            await Eval("source(34).click()");
            var full = form.ClientSize;
            form.ClientSize = new Size(420, 550);
            await Wait("innerWidth<=440 && q('.merge-dialog').scrollWidth<=q('.merge-dialog').clientWidth+1 && " +
                "q('.merge-confirm').offsetWidth && q('.merge-cancel').offsetWidth");
            await Snapshot("compact");
            await Eval("click('.merge-cancel')");
            await Wait("!q('.merge-dialog[open]')");
            Check(saves == 0 && Store.Load() == initial && File.ReadAllText(Runtime) == ProfileCodec.Export(initial),
                "Preview or cancellation wrote to the profile");
            form.ClientSize = full;
            await Wait("innerWidth>850");
            Console.WriteLine("PASS target exclusion, select all/none, live conflict preview, compact layout and cancel");

            await Open();
            await SelectSources();
            await Confirm(1);
            CheckMerge(initial, false, false);
            await Snapshot("merged");
            await Undo(initial, 2);
            Console.WriteLine("PASS multi-library merge, retained conflicts, deduplication, rewrite order, grid, cuts, quick slots, untouched library and undo");

            await Open();
            await SelectSources();
            await Eval("click('.merge-prefer')");
            await Wait("q('.merge-prefer').checked && !q('.merge-confirm').disabled");
            await Snapshot("prefer");
            await Confirm(3);
            CheckMerge(initial, true, false);
            await Undo(initial, 4);
            await Open();
            await Eval("click('.merge-all');click('.merge-prefer')");
            await Wait("all('.merge-sources input:checked').length===3 && q('.merge-prefer').checked");
            await Confirm(5);
            CheckMerge(initial, true, true);
            await Wait("!q('.merge-group') || q('.merge-group').disabled");
            await Undo(initial, 6);
            Console.WriteLine("PASS target pinyin, protection and cuts priority, single-library guard and undo");

            await Open();
            await Eval("target(2);source(21).click()");
            await Wait("q('.merge-target').value==='2' && !q('.merge-confirm').disabled");
            await Confirm(7);
            string custom = Store.Load();
            var recommendation = Rows((Fields)Json.DeserializeObject(custom), "groups").Single(g => (int)g["id"] == 2);
            Check(true.Equals(recommendation["merged"]) && !DictionaryTransfer.Export(custom, 2).Contains("\"merged\""),
                "Missing local marker or leaked internal field");
            Store.Initialize(true);
            Check(Store.Load() == custom, "Upgrade replaced a merged recommendation");
            await Undo(initial, 8);
            Console.WriteLine("PASS merged recommendation survives upgrade and marker is not shared");
        }

        [STAThread]
        static int Main(string[] args)
        {
            bool preview = args.Length == 1 && args[0] == "--preview";
            if (args.Length != 0 && !preview)
            {
                Console.Error.WriteLine("Usage: MergeUiTest.exe [--preview]");
                return 2;
            }
            Application.EnableVisualStyles();
            Console.WriteLine("Isolated merge test directory: " + Root);
            Store.Save(Fixture());
            int result = 1;
            using (var form = new SettingsForm(delegate { ++saves; }, Store, Path.Combine(Root, "web")))
            {
                form.Cloud = new CloudClient("");
                if (preview)
                {
                    string buffer = "";
                    form.Text = "马头输入法 · 合并词库本机体验（示例词库与剪贴板独立，云端未连接）";
                    form.ReadLibraryText = () => buffer;
                    form.WriteLibraryText = text => { buffer = text; };
                    Application.Run(form);
                    return 0;
                }
                form.ReadLibraryText = () => { throw new Exception("Unexpected clipboard read"); };
                form.WriteLibraryText = text => { throw new Exception("Unexpected clipboard write"); };
                page = form.Controls.OfType<WebView2>().Single();
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.ClientSize = new Size(1014, 779);
                form.Location = new Point(-8000, -8000);
                form.Shown += async delegate {
                    try { await Exercise(form); result = 0; }
                    catch (Exception ex) { Console.Error.WriteLine(ex); }
                    try { if (result != 0 && page.CoreWebView2 != null) await Snapshot("failed"); }
                    finally { form.Dispose(); Application.ExitThread(); }
                };
                Application.Run(form);
            }
            return result;
        }
    }
}
