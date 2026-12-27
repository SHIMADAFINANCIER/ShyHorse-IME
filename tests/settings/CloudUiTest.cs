using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using Fields = System.Collections.Generic.Dictionary<string, object>;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Matou
{
    // Without arguments the complete WebView2 test runs offline. The two
    // explicit loopback modes share no files, clipboard or tray with the IME.
    internal static class CloudUiTest
    {
        static readonly string Root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cloud-ui-" + Guid.NewGuid().ToString("N"));
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        static readonly ProfileStore Store = new ProfileStore(Root);
        static readonly Service Api = new Service();
        static WebView2 page;
        static int saves, clipboard;

        static object Phrase(int group, string word, string py, bool protect, params object[] items)
        {
            return new { group, word, py, @protected = protect, items };
        }

        static object Rewrite(string text, int[] cuts, params object[][] grid)
        {
            return new { text, enabled = cuts.Length > 0, cuts, grid = grid.Length == 0 ? null : grid };
        }

        static string LocalData()
        {
            var profile = Json.Deserialize<Dictionary<string, object>>(ProfileCodec.Initial(false));
            profile["groups"] = new[] { new { id = 7, name = "我的词库" }, new { id = 9, name = "推荐词库" }, new { id = 12, name = "野区沟通" } };
            profile["records"] = new[] {
                Phrase(7, "下路没闪等我一起抓", "xialumeishandengwoyiqizhua", false,
                    Rewrite("下路没有闪现等我来抓", new[] { 2, 6, 8 }, new object[] { "下路", "下路", 0, 0 },
                        new object[] { "没闪", "没有闪现", 2, 2 }, new object[] { "等我", "等我", 4, 6 },
                        new object[] { "一起抓", "来抓", 6, 8 }),
                    Rewrite("下路闪现已交", new int[0])),
                Phrase(7, "小心草丛", "xiaoxincaocong", false),
                Phrase(7, "下路", "xialu", false, Rewrite("双人路", new int[0])),
                Phrase(9, "中路集合", "zhonglujihe", false),
                Phrase(12, "河道有眼", "hdy", false)
            };
            profile["quick"] = Enumerable.Range(1, 6).Select(i =>
                new { key = i.ToString(), text = i == 1 ? "私人快捷内容" : "", cuts = new int[0] }).ToArray();
            return Json.Serialize(profile);
        }

        const string Original = "准备接团先看位置", Spelling = "zhunbeijietuanxiankanweizhi";
        static readonly object[] Remote = {
            Phrase(1, Original, Spelling, false,
                Rewrite("准备团战先看站位", new[] { 2, 4, 6 }, new object[] { "准备", "准备", 0, 0 },
                    new object[] { "接团", "团战", 2, 2 }, new object[] { "先看", "先看", 4, 4 },
                    new object[] { "位置", "站位", 6, 6 })),
            Phrase(1, "等我到", "dengwodao", false,
                Rewrite("等我到了再打", new[] { 4 }, new object[] { "等我到", "等我到了", 0, 0 },
                    new object[] { null, "再打", null, 4 }),
                Rewrite("等我先手", new[] { 2 })),
            Phrase(1, "大龙", "dalong", true),
            Phrase(1, "河道有眼", "hedaoyouyan", false),
            Phrase(1, "中路小心", "zhongluxiaoxin", false, Rewrite("中路注意", new[] { 2 })),
            Phrase(1, "先推线", "xiantuixian", false, Rewrite("推完再回", new[] { 2 })),
            Phrase(1, "上路没闪", "shanglumeishan", false, Rewrite("上路没闪现", new[] { 2 },
                new object[] { "上路", "上路", 0, 0 }, new object[] { "没闪", "没闪现", 2, 2 })),
            Phrase(1, "下路集合", "xialujihe", false, Rewrite("下路集结", new int[0])),
            Phrase(1, "守住高地", "shouzhugaodi", false, Rewrite("高地防守", new[] { 2 })),
            Phrase(1, "下一波等我", "xiayibodengwo", false, Rewrite("等我一起打", new[] { 2 })),
            Phrase(1, "先回城", "xianhuicheng", false, Rewrite("回城补给", new[] { 2 }))
        };

        static Fields[] Rows(Fields fields, string key)
        {
            return ((object[])fields[key]).Cast<Fields>().ToArray();
        }

        static string Id(int number) { return number.ToString("x24"); }

        sealed class Service : HttpMessageHandler
        {
            internal readonly List<string> Uploads = new List<string>();
            internal readonly ConcurrentQueue<string[]> Reports = new ConcurrentQueue<string[]>();
            internal int Requests;
            internal bool FailNext, RejectReport;
            internal string Query;
            const string Path = "/api/v1/entries";

            static HttpResponseMessage Reply(object result, HttpStatusCode status = HttpStatusCode.OK)
            {
                return new HttpResponseMessage(status) {
                    Content = new StringContent(new JavaScriptSerializer().Serialize(result), Encoding.UTF8, "application/json")
                };
            }

            // Simulate two pages. One source word has two independent rewrites.
            static IEnumerable<Fields> Entries()
            {
                var json = new JavaScriptSerializer();
                int i = 0;
                foreach (object phrase in Remote)
                {
                    var row = (Fields)json.DeserializeObject(json.Serialize(phrase));
                    foreach (var item in Rows(row, "items").DefaultIfEmpty())
                    {
                        ++i;
                        var entry = new Fields {
                            { "word", row["word"] }, { "py", row["py"] }, { "protected", row["protected"] },
                            { "items", item == null ? new object[0] : new object[] { item } },
                            { "id", Id(i) }, { "imports", 93 - i * 7 }, { "createdAt", "2026-12-" + (10+i) + "T08:00:00Z" }
                        };
                        if (i == 12) entry["word"] = "<b>回城</b>";
                        yield return entry;
                    }
                }
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
            {
                ++Requests;
                if (FailNext)
                {
                    FailNext = false;
                    return Reply(new { message = "稍后重试" }, HttpStatusCode.ServiceUnavailable);
                }
                string path = req.RequestUri.AbsolutePath;
                if (path == Path && req.Method == HttpMethod.Post)
                {
                    Uploads.Add(await req.Content.ReadAsStringAsync());
                    return Reply(Uploads.Count == 1 ? new { added = 2, duplicates = 0 } : new { added = 2, duplicates = 2 });
                }
                if (path == Path + "/imports" && req.Method == HttpMethod.Post)
                {
                    var body = (Fields)new JavaScriptSerializer().DeserializeObject(await req.Content.ReadAsStringAsync());
                    string[] ids = ((object[])body["ids"]).Cast<string>().ToArray();
                    Reports.Enqueue(ids);
                    Check(body.Count == 2 && Regex.IsMatch((string)body["eventId"], @"\A[0-9a-f]{32}\z"), "Unexpected count fields");
                    if (RejectReport) return Reply(new { message = "本次统计未同步" }, HttpStatusCode.Conflict);
                    return Reply(new { counted = ids.Length });
                }
                if (path == Path && req.Method == HttpMethod.Get)
                {
                    Query = Uri.UnescapeDataString(req.RequestUri.Query);
                    int current = Query.Contains("page=2") ? 2 : 1;
                    var rows = Entries();
                    if (Query.Contains("sort=new")) rows = rows.Reverse();
                    if (Query.Contains("q=等我到")) rows = rows.Where(row => (string)row["word"] == "等我到");
                    var items = rows.Skip((current - 1) * 10).Take(10).ToArray();
                    return Reply(new { items, page = current, hasMore = rows.Count() > current * 10 });
                }
                throw new Exception("Unexpected route: " + path);
            }
        }

        static void Check(bool ok, string cause)
        {
            if (!ok) throw new Exception(cause);
        }

        static Task<string> Eval(string js)
        {
            return page.ExecuteScriptAsync("(()=>{const q=s=>document.querySelector(s), all=s=>[...document.querySelectorAll(s)]," +
                "click=s=>q(s).click(), set=(s,v)=>{const n=q(s);n.value=v;n.dispatchEvent(new Event(n.tagName==='SELECT'?'change':'input',{bubbles:true}))};" +
                js + "})()");
        }

        static async Task Wait(string condition)
        {
            for (int i = 0; i < 120; ++i)
            {
                if (page.CoreWebView2 != null && await Eval("return !!(" + condition + ")") == "true") return;
                await Task.Delay(75);
            }
            string detail = page.CoreWebView2 == null ? "" : await Eval("return document.body.innerText.slice(-900)");
            throw new Exception("Timeout: " + condition + " / " + page.Parent.Controls.OfType<Label>().Single().Text + " / " + detail);
        }

        static async Task Snapshot(string name)
        {
            await Task.Delay(160);
            using (var file = File.Create(Path.Combine(Root, name + ".png")))
                await page.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
        }

        static async Task Publish()
        {
            await Eval("click('.cloud-confirm');click('.cloud-confirm')");
            await Wait("q('.cloud-status').dataset.kind==='success' || q('.cloud-status').dataset.kind==='error'");
            Check(await Eval("return q('.cloud-status').dataset.kind==='success'") == "true",
                "Upload failed: " + await Eval("return q('.cloud-status').innerText"));
        }

        static async Task Upload()
        {
            await Wait("q('.cloud-upload') && q('.cloud-open')?.textContent.includes('词条广场') && !q('#shy-dict-studio').inert");
            await Snapshot("library");
            await Eval("click('.cloud-upload')");
            await Wait("q('.cloud-dialog:modal .cloud-word')?.value==='0' && !q('.cloud-confirm').disabled && " +
                "q('.cloud-dialog').innerText.includes('公开') && q('.cloud-dialog').innerText.includes('下路没闪等我一起抓')");
            await Snapshot("upload");
            await Eval("click('.cloud-close')");
            await Wait("!q('.cloud-dialog[open]')");
            Check(Api.Requests == 0, "Unprompted network request");
            await Eval("click('.cloud-upload')");
            await Publish();
            Check(Api.Uploads.Count == 1, "Duplicate POST after double-click");
            var single = Rows((Fields)Json.DeserializeObject(Api.Uploads[0]), "records");
            Check(single.Length == 1 && Rows(single[0], "items").Length == 2, "Single selection included derived words or lost rewrites");
            await Eval("set('.cloud-word','all')");
            await Wait("!q('.cloud-confirm').disabled && q('.cloud-dialog').innerText.includes('小心草丛')");
            await Publish();
            Check(Api.Uploads.Count == 2 && Rows((Fields)Json.DeserializeObject(Api.Uploads[1]), "records").Length == 3,
                "Whole-library scope failed");
            foreach (string doc in Api.Uploads)
            {
                Check(doc.Contains("下路没有闪现等我来抓") && doc.Contains("xialumeishandengwoyiqizhua") &&
                    doc.Contains("[2,6,8]") && doc.Contains("[\"没闪\",\"没有闪现\",2,2]") && doc.Contains("词条广场") &&
                    !new[] { "私人快捷内容", "中路集合", "推荐词库", "我的词库", "quick", "anchor", "keys", "uploader" }.Any(doc.Contains),
                    "Upload omitted public data or leaked a private field");
            }
            await Eval("click('.cloud-close')");
            await Wait("!q('.cloud-dialog[open]')");
            Console.WriteLine("PASS upload selection, multiple alternatives, no derived words, double-click guard and privacy");
        }

        static async Task Browse(SettingsForm form)
        {
            Api.FailNext = true;
            await Eval("click('.cloud-open')");
            await Wait("q('.cloud-retry')?.getClientRects().length && !q('.cloud-import')");
            await Eval("click('.cloud-retry')");
            await Wait("all('.cloud-import').length===10 && q('.cloud-target').value==='7' && q('.cloud-imports').innerText.includes('86')");
            Check(Api.Query.Contains("sort=hot"), "Default order was not popularity");
            await Wait(@"q('.cloud-py').textContent.includes('zhunbeijietuanxiankanweizhi') &&
                q('.cloud-grid .cloud-green') && q('.cloud-grid .cloud-red') &&
                ['准备','接团','团战','先看','位置','站位'].every(t=>q('.cloud-grid').textContent.includes(t)) &&
                q('.cloud-cuts').textContent.includes('准备│团战│先看│站位')");
            await Snapshot("square");
            var full = form.Size;
            form.ClientSize = new Size(420, 560);
            await Wait("innerWidth < 500 && q('.cloud-dialog').scrollWidth <= q('.cloud-dialog').clientWidth + 1");
            await Snapshot("compact");
            form.Size = full;
            await Wait("innerWidth > 760");
            await Eval("click('.cloud-next')");
            await Wait("all('.cloud-import').length===2 && all('.cloud-entry')[1].textContent.includes('<b>回城</b>')");
            await Eval("click('.cloud-prev')");
            await Wait("all('.cloud-import').length===10 && q('.cloud-entry').innerText.includes('准备接团')");
            await Eval("click('.cloud-new')");
            await Wait("q('.cloud-entry')?.textContent.includes('<b>回城</b>')");
            Check(Api.Query.Contains("sort=new"), "Missing latest sort");
            await Eval("set('.cloud-query','等我到');click('.cloud-search')");
            await Wait("all('.cloud-entry').length===2 && all('.cloud-entry').every(n=>n.innerText.includes('等我到'))");
            Check(Api.Query.Contains("q=等我到"), "Missing Unicode query");
            await Eval("click('.cloud-close')");
            await Wait("!q('.cloud-dialog[open]')");
            Console.WriteLine("PASS error recovery, compact layout, full grid, pinyin, cuts, counters, paging, sorting, escaping and search");
        }

        static async Task OpenSquare()
        {
            await Eval("click('.cloud-open')");
            await Wait("q('.cloud-dialog:modal')?.getAttribute('aria-busy')==='false' && q('.cloud-entry[data-id]')");
        }

        static async Task Confirm()
        {
            await Wait("q('.cloud-preview:modal .gold-btn')");
            await Eval("click('.cloud-preview .gold-btn')");
            await Wait("!q('.cloud-dialog[open]') && !q('#shy-dict-studio').inert && q('.lib-notice').innerText.includes('已导入')");
        }

        static async Task ClosePreview()
        {
            await Eval("click('.cloud-preview button')");
            await Wait("!q('.cloud-preview[open]') && q('.cloud-dialog:modal')");
        }

        static async Task Reports(int count, params int[] expected)
        {
            for (int i = 0; i < 60 && Api.Reports.Count < count; i++) await Task.Delay(50);
            var sent = Api.Reports.ToArray();
            Check(sent.Length == count && sent.Last().OrderBy(x=>x).SequenceEqual(expected.Select(Id)),
                "Wrong import count or reported IDs");
        }

        static async Task Import()
        {
            await OpenSquare();
            await Eval("set('.cloud-target','12');click('.cloud-import')");
            await Wait("q('.cloud-preview:modal .gold-btn') && q('.cloud-preview').innerText.includes('野区沟通')");
            await ClosePreview();
            Check(saves == 0 && Api.Reports.IsEmpty, "Cancellation caused a write");
            await Eval("click('.cloud-import')");
            await Confirm();
            await Reports(1, 1);
            string one = Store.Load();
            Check(saves == 1 && one.Contains("私人快捷内容") && !one.Contains("等我到") &&
                DictionaryTransfer.Export(one, 12).Contains("[\"位置\",\"站位\",6,6]") &&
                ProfileCodec.Export(one).Contains("W\t准备接团先看位置\t准备团战先看站位\t准备\t团战\t先看\t站位\n"),
                "Single entry, original preference, grid or segments did not survive import");
            await Eval("click('.lib-groups [aria-label=野区沟通]');click('.lib-words [aria-label=准备接团先看位置]');click('.vrow .lib-actions button')");
            await Wait("all('.cell .target').map(n=>n.textContent).join('｜')==='准备｜准备｜接团｜团战｜先看｜先看｜位置｜站位' && " +
                "q('[data-enable]').checked && all('.cut[aria-pressed=true]').length===3 && q('.screen img')?.naturalWidth>100");
            await Snapshot("editor");
            await Eval("click('.back-home');click('.lib-groups [aria-label=我的词库]')");
            await OpenSquare();
            await Wait("q('.cloud-target').value==='12'");
            await Eval("click('.cloud-import')");
            await Wait("q('.cloud-preview:modal')?.innerText.includes('全部重复') && !q('.cloud-preview .gold-btn')");
            await ClosePreview();
            await Eval("click('.cloud-all')");
            await Wait("all('.cloud-check:checked').length===10 && !q('.cloud-batch').disabled");
            await Snapshot("batch");
            await Eval("click('.cloud-batch')");
            await Wait(@"q('.cloud-preview:modal .gold-btn') && q('.cloud-preview').innerText.includes('保护词') &&
                q('.cloud-preview').innerText.includes('冲突') &&
                all('.cloud-preview .transfer-counts strong').map(n=>n.textContent).join(',')==='10,9,1' &&
                q('.cloud-plan-detail').textContent.includes('准备│团战│先看│站位')");
            await Snapshot("import");
            Check(saves == 1 && Store.Load() == one && Api.Reports.Count == 1, "Preview, duplicates or cancellation caused a write");
            await Confirm();
            await Reports(2, Enumerable.Range(2, 9).ToArray());
            string combined = ProfileCodec.Export(new ProfileStore(Root).Load());
            Check(saves == 2 && combined.Contains("P\t大龙\n") && combined.Contains("T\t河道有眼\thedaoyouyan\n") &&
                combined.Contains("T\t河道有眼\thdy\n") && combined.Contains("W\t等我到\t等我先手") &&
                combined.Contains("W\t等我到\t等我到了再打") && combined == File.ReadAllText(Path.Combine(Root, "matou-user.tsv")),
                "Missing protected record, alternate rewrite or conflict copy");
            await Eval("click('.lib-acts button')");
            await Wait("q('.lib-notice')?.innerText.includes('已撤销')");
            // Object properties can be reordered by WebView2 after undo.
            Check(saves == 3 && DictionaryTransfer.Export(Store.Load(), 0) == DictionaryTransfer.Export(one, 0) &&
                ProfileCodec.Export(Store.Load()) == ProfileCodec.Export(one) && clipboard == 0, "Undo or clipboard isolation failed");

            await OpenSquare();
            await Eval("set('.cloud-target','0');set('.cloud-name','对局收藏');all('.cloud-import')[1].click()");
            Api.RejectReport = true;
            await Confirm();
            await Reports(3, 2);
            await Wait("q('.lib-notice').innerText.includes('统计未同步')");
            Api.RejectReport = false;
            var profile = (Fields)Json.DeserializeObject(Store.Load());
            int target = (int)Rows(profile, "groups").Single(g => (string)g["name"] == "对局收藏")["id"];
            Check(target != 2 && DictionaryTransfer.Export(Store.Load(), target).Contains("等我到了再打"), "New library failed");
            await OpenSquare();
            await Wait("q('.cloud-target').value==='" + target + "'");
            await Eval("all('.cloud-import')[2].click()");
            await Wait("q('.cloud-preview:modal .gold-btn')");
            // Another writer changes the profile after preview. The ticket must
            // fail safely and must not increment any server-side count.
            string changed = Store.Load() + " ";
            Store.Save(changed);
            await Eval("click('.cloud-preview .gold-btn')");
            await Wait("!q('#shy-dict-studio').inert && q('.lib-notice').innerText.includes('更改')");
            await Task.Delay(200);
            Check(saves == 4 && Store.Load() == changed && Api.Reports.Count == 3 && clipboard == 0,
                "Rejected save was counted or overwrote a concurrent change");
            Console.WriteLine("PASS single/batch import, remembered target, new library, conflict, undo and counts only after successful saves");
        }

        static SettingsForm Window(ProfileStore store, string cache, CloudClient cloud, bool interactive)
        {
            var form = new SettingsForm(delegate { ++saves; }, store, Path.Combine(Root, cache));
            form.Cloud = cloud;
            string buffer = "";
            form.ReadLibraryText = () => { ++clipboard; return buffer; };
            form.WriteLibraryText = text => { ++clipboard; buffer = text; };
            if (interactive)
                form.Text = "马头输入法 · 词条广场本机体验（示例词库与剪贴板均独立，不影响已安装的输入法）";
            else
            {
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.ClientSize = new Size(1014, 779);
                form.Location = new Point(-8000, -8000);
            }
            return form;
        }

        static string SenderData()
        {
            var profile = Json.Deserialize<Dictionary<string, object>>(ProfileCodec.Initial(false));
            profile["groups"] = new[] { new { id = 1, name = "团战配合" } };
            profile["records"] = Remote;
            return Json.Serialize(profile);
        }

        static string Key(Fields row, Fields item)
        {
            return Json.Serialize(new[] { row["word"], row["py"], row["protected"],
                item == null ? null : new[] { item["text"], item["enabled"], item["cuts"], item["grid"] } });
        }

        static async Task<HashSet<string>> Catalog(CloudClient cloud)
        {
            var keys = new HashSet<string>();
            for (int number = 1; number <= 10; number++)
            {
                var result = await cloud.ListAsync(number, "", "new", CancellationToken.None);
                foreach (var row in Rows(result, "items"))
                    Check(keys.Add(Key(row, Rows(row, "items").SingleOrDefault())), "Duplicate public plan");
                if (!(bool)result["hasMore"]) return keys;
            }
            throw new Exception("Use an isolated API with fewer than 100 sample entries.");
        }

        static async Task<long> Counter(CloudClient cloud)
        {
            var result = await cloud.ListAsync(1, Spelling, "hot", CancellationToken.None);
            return Convert.ToInt64(Rows(result, "items").Single(r => (string)r["word"] == Original)["imports"]);
        }

        static async Task RoundTrip(CloudClient cloud)
        {
            var expected = await Catalog(cloud);
            var source = Rows((Fields)Json.DeserializeObject(Store.Load()), "records");
            await Wait("q('.cloud-upload') && !q('#shy-dict-studio').inert");
            await Eval("click('.cloud-upload')");
            await Wait("all('.cloud-entry').length===1 && q('.cloud-cuts')?.textContent==='准备│团战│先看│站位'");
            await Publish();
            expected.Add(Key(source[0], Rows(source[0], "items").Single()));
            Check(expected.SetEquals(await Catalog(cloud)), "Single upload changed its grid, cuts or created derived words");
            await Eval("set('.cloud-word','all')");
            await Wait("q('.cloud-confirm').innerText.includes('12 个方案') && !q('.cloud-confirm').disabled");
            await Publish();
            foreach (var record in source)
                foreach (var item in Rows(record, "items").DefaultIfEmpty()) expected.Add(Key(record, item));
            Check(expected.SetEquals(await Catalog(cloud)), "Whole upload did not produce exactly the complete plans");
            await Snapshot("published");

            // The independent receiver has no local words. Only this one
            // complete plan may reach its JSON, TSV and server import counter.
            long initial = await Counter(cloud);
            string folder = Path.Combine(Root, "receiver");
            var receiver = new ProfileStore(folder);
            receiver.Initialize(false);
            var sender = page;
            using (var form = Window(receiver, "receiver-web", cloud, false))
            try
            {
                page = form.Controls.OfType<WebView2>().Single();
                form.Show();
                await Wait("q('.cloud-open') && !q('#shy-dict-studio').inert && !q('.lib-detail h3')");
                await OpenSquare();
                await Eval("set('.cloud-query','" + Spelling + "');click('.cloud-search')");
                await Wait("all('.cloud-import').length===1 && q('.cloud-cuts')?.textContent==='准备│团战│先看│站位'");
                await Snapshot("download");
                await Eval("click('.cloud-import')");
                await Wait("q('.cloud-preview:modal .gold-btn')");
                await ClosePreview();
                Check(saves == 0 && initial == await Counter(cloud), "Cancelled preview counted");
                await Eval("click('.cloud-import')");
                await Confirm();
                string saved = new ProfileStore(folder).Load();
                var record = Rows((Fields)Json.DeserializeObject(saved), "records").Single();
                Check(saves == 1 && clipboard == 0 && Key(record, Rows(record, "items").Single()) ==
                    Key(source[0], Rows(source[0], "items").Single()) &&
                    ProfileCodec.Export(saved) == File.ReadAllText(Path.Combine(folder, "matou-user.tsv")),
                    "Round-trip changed the full sentence, grid, cuts or runtime dictionary");
                await Snapshot("received");
                for (int i = 0; i < 20 && await Counter(cloud) == initial; ++i) await Task.Delay(100);
                Check(await Counter(cloud) == initial + 1, "Expected exactly one import");
                await OpenSquare();
                await Eval("set('.cloud-query','" + Spelling + "');click('.cloud-search')");
                await Wait("all('.cloud-import').length===1 && q('.cloud-imports').innerText.includes('" + (initial + 1) + " 次')");
                await Eval("click('.cloud-import')");
                await Wait("q('.cloud-preview:modal')?.innerText.includes('全部重复') && !q('.cloud-preview .gold-btn')");
                await ClosePreview();
                Check(saves == 1 && await Counter(cloud) == initial + 1, "Duplicate counted");
                await Eval("set('.cloud-query','上路没闪');click('.cloud-search')");
                await Wait("all('.cloud-import').length===1 && q('.cloud-entry').innerText.includes('上路没闪')");
                var before = await cloud.ListAsync(1, "上路没闪", "hot", CancellationToken.None);
                await Eval("click('.cloud-import')");
                await Wait("q('.cloud-preview:modal .gold-btn')");
                receiver.Save(saved + " ");
                await Eval("click('.cloud-preview .gold-btn')");
                await Wait("q('.lib-notice').innerText.includes('更改') && !q('#shy-dict-studio').inert");
                await Task.Delay(200);
                var after = await cloud.ListAsync(1, "上路没闪", "hot", CancellationToken.None);
                Check(saves == 1 && receiver.Load() == saved + " " &&
                    Object.Equals(Rows(before, "items").Single()["imports"], Rows(after, "items").Single()["imports"]),
                    "Stale save overwrote the profile or incremented the count");
                Console.WriteLine("PASS loopback API, 12 complete plans, two WebViews, exact four-pair import and counts after successful saves only");
            }
            finally { page = sender; }
        }

        [STAThread]
        static int Main(string[] args)
        {
            bool local = args.Length != 0, preview = local && args[0] == "--preview";
            if (local && (args.Length != 2 || (!preview && args[0] != "--roundtrip") ||
                !Regex.IsMatch(args[1], @"\Ahttp://127\.0\.0\.1:[1-9][0-9]{0,4}/?\z") || !Uri.IsWellFormedUriString(args[1], UriKind.Absolute)))
            {
                Console.Error.WriteLine("Usage: CloudUiTest.exe [--preview|--roundtrip http://127.0.0.1:<port>]");
                return 2;
            }
            Application.EnableVisualStyles();
            Console.WriteLine("Isolated WebView2 test directory: " + Root);
            Store.Save(local && !preview ? SenderData() : LocalData());
            string before = Store.Load();
            int result = 1;
            HttpMessageHandler transport = local ? (HttpMessageHandler)new HttpClientHandler {
                UseProxy = false, AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
            } : Api;
            using (var client = new HttpClient(transport) {
                Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = DictionaryTransfer.CloudBytes })
            using (var form = Window(Store, "web", new CloudClient(local ? args[1] : "https://cloud-test.invalid", client), preview))
            {
                page = form.Controls.OfType<WebView2>().Single();
                if (preview)
                {
                    // Only the isolated desktop preview starts in the square.
                    // Installed settings always start offline.
                    form.Shown += async delegate {
                        try
                        {
                            await Wait("q('.cloud-open') && !q('#shy-dict-studio').inert");
                            await Eval("if (!q('dialog[open]') && !q('.lib-home').hidden) click('.cloud-open')");
                            await Wait("q('.cloud-entry[data-id]')");
                            Console.WriteLine("PREVIEW_READY");
                        }
                        catch (Exception)
                        {
                            if (!form.IsDisposed) Console.WriteLine("可在词库管理中重新打开词条广场。");
                        }
                    };
                    Application.Run(form);
                    return 0;
                }
                form.Shown += async delegate {
                    try
                    {
                        if (local) await RoundTrip(form.Cloud);
                        else
                        {
                            await Upload();
                            await Browse(form);
                            Check(Store.Load() == before && saves == 0, "Browsing altered local data");
                            await Import();
                        }
                        result = 0;
                    }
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
