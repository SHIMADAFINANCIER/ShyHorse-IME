using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace Matou
{
    // The tray owns this form. Only opening Settings creates a browser.
    // The document, styles, script and logo all come from this assembly.
    internal sealed class SettingsForm : Form
    {
        const string Address = "https://matou.invalid/settings";
        const string LogoAddress = "https://matou.invalid/assets/ShyHorse.png";
        const string MenuAddress = "https://matou.invalid/menu.png";
        const string LibraryAddress = "https://matou.invalid/tutorial-library.png";
        const string NewEntryAddress = "https://matou.invalid/tutorial-new.png";
        const string PinyinAddress = "https://matou.invalid/tutorial-pinyin.png";
        const string LaughAddress = "https://matou.invalid/laugh.png";
        const string SupportHorseAddress = "https://matou.invalid/shyhorse.gif";
        const string AlipayAddress = "https://matou.invalid/alipay.jpg";
        const string WeChatAddress = "https://matou.invalid/wechat.jpg";
        readonly bool tutorial;
        readonly WebView2 browser = new WebView2();
        readonly Label status = new Label();
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024, RecursionLimit = 24 };
        readonly ProfileStore store;
        readonly Action changed;
        readonly string cache;
        // Only explicit library actions use the native STA clipboard. Tests
        // supply a private text buffer and never change the desktop clipboard.
        internal Func<string> ReadLibraryText = () => Clipboard.GetText(TextDataFormat.UnicodeText);
        internal Action<string> WriteLibraryText = text => Clipboard.SetText(text, TextDataFormat.UnicodeText);
        internal CloudClient Cloud = new CloudClient(Encoding.UTF8.GetString(Resource("CloudBaseUrl.txt")).Trim());
        CancellationTokenSource cloudRequest;
        object[] squareEntries = new object[0];
        DictionaryTransfer.SquarePlan importPlan;
        string importTicket;
        bool dirty, loaded;
        string displayedProfile;
        internal bool TutorialReady { get; private set; }
        internal bool TutorialFailed { get; private set; }
        internal event Action TutorialShown;

        internal SettingsForm(Action changed, bool tutorial = false) : this(changed, tutorial ? null : new ProfileStore(),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MatouInput", "WebView2"), tutorial) { }

        // Tests supply both directories so even WebView2 never touches a live user's profile.
        internal SettingsForm(Action changed, ProfileStore store, string cache, bool tutorial = false)
        {
            this.tutorial = tutorial;
            this.store = tutorial ? null : store;
            this.changed = changed;
            this.cache = cache;
            Text = tutorial ? "马头输入法 · 新手教程" : "马头输入法 · 设置";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            BackColor = Color.FromArgb(4, 20, 30);
            ForeColor = Color.FromArgb(240, 225, 198);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            var work = Screen.FromPoint(Cursor.Position).WorkingArea;
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
            {
                float scale = g.DpiX / 96f;
                int w = Math.Min(work.Width, (int)(1030 * scale));
                int h = Math.Min(work.Height, (int)(818 * scale));
                MinimumSize = new Size(Math.Min(w, 420), Math.Min(h, 360));
                Size = new Size(w, h);
            }
            status.Dock = browser.Dock = DockStyle.Fill;
            status.TextAlign = ContentAlignment.MiddleCenter;
            status.Text = tutorial ? "正在加载新手教程…" : "正在加载设置…";
            browser.DefaultBackgroundColor = BackColor;
            browser.AllowExternalDrop = false;
            Controls.Add(browser);
            Controls.Add(status);
            status.BringToFront();
        }

        static byte[] Resource(string name)
        {
            using (var input = typeof(SettingsForm).Assembly.GetManifestResourceStream(name))
            using (var output = new MemoryStream())
            {
                if (input == null) throw new FileNotFoundException("安装包缺少设置资源。", name);
                input.CopyTo(output);
                return output.ToArray();
            }
        }

        byte[] Page()
        {
            string css = Encoding.UTF8.GetString(Resource("Settings.css"));
            if (!tutorial) css += "\n" + Encoding.UTF8.GetString(Resource("Cloud.css"));
            if (!tutorial) css += "\n" + Encoding.UTF8.GetString(Resource("MergeDialog.css"));
            if (tutorial) css += "\n" + Encoding.UTF8.GetString(Resource("Tutorial.css"));
            string html = Encoding.UTF8.GetString(Resource("Settings.html"))
                .Replace("/*SETTINGS_CSS*/", css)
                .Replace("/*TUTORIAL_JS*/", tutorial ? Encoding.UTF8.GetString(Resource("Tutorial.js")) : "")
                .Replace("/*QUICK_INPUT_JS*/", Encoding.UTF8.GetString(Resource("QuickInput.js")))
                .Replace("/*CLOUD_JS*/", tutorial ? "" : Encoding.UTF8.GetString(Resource("Cloud.js")))
                .Replace("/*MERGE_JS*/", tutorial ? "" : Encoding.UTF8.GetString(Resource("LibraryMerge.js"))
                    + "\n" + Encoding.UTF8.GetString(Resource("MergeDialog.js")))
                .Replace("/*SETTINGS_JS*/", Encoding.UTF8.GetString(Resource("Settings.js")));
            return Encoding.UTF8.GetBytes(html);
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                var env = await CoreWebView2Environment.CreateAsync(null, cache);
                if (IsDisposed) return;
                await browser.EnsureCoreWebView2Async(env);
                if (IsDisposed) return;
                var web = browser.CoreWebView2;
                var prefs = web.Settings;
                prefs.AreHostObjectsAllowed = prefs.AreDevToolsEnabled = prefs.IsStatusBarEnabled = false;
                prefs.IsPasswordAutosaveEnabled = prefs.IsGeneralAutofillEnabled = false;
                prefs.AreBrowserAcceleratorKeysEnabled = prefs.IsSwipeNavigationEnabled = false;
                prefs.AreDefaultContextMenusEnabled = prefs.AreDefaultScriptDialogsEnabled = false;
                // No HTTP server, filesystem origin or DOM access to the native host.
                // Intercept every request, including subresources, before network I/O.
                var page = Page();
                var logo = Resource("ShyHorse.png");
                var supportHorse = new Lazy<byte[]>(() => Resource("shyhorse.gif"));
                web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                    CoreWebView2WebResourceRequestSourceKinds.All);
                web.WebResourceRequested += delegate(object sender, CoreWebView2WebResourceRequestedEventArgs args) {
                    bool document = args.Request.Uri == Address && args.Request.Method == "GET" &&
                                    args.ResourceContext == CoreWebView2WebResourceContext.Document;
                    byte[] image = null;
                    string mime = document ? "text/html; charset=utf-8" : "image/png";
                    if (args.Request.Method == "GET" && args.ResourceContext == CoreWebView2WebResourceContext.Image)
                    {
                        if (args.Request.Uri == LogoAddress) image = logo;
                        else if (tutorial && args.Request.Uri == MenuAddress) image = Resource("TutorialMenu.png");
                        else if (tutorial && args.Request.Uri == LibraryAddress) image = Resource("TutorialLibrary.png");
                        else if (tutorial && args.Request.Uri == NewEntryAddress) image = Resource("TutorialNew.png");
                        else if (tutorial && args.Request.Uri == PinyinAddress) image = Resource("TutorialPinyin.png");
                        else if (tutorial && args.Request.Uri == LaughAddress) image = Resource("ShyHorseLaugh.png");
                        else if (!tutorial && args.Request.Uri == SupportHorseAddress)
                        {
                            image = supportHorse.Value;
                            mime = "image/gif";
                        }
                        else if (!tutorial && (args.Request.Uri == AlipayAddress || args.Request.Uri == WeChatAddress))
                        {
                            image = Resource(args.Request.Uri == AlipayAddress ? "Alipay.jpg" : "WeChat.jpg");
                            mime = "image/jpeg";
                        }
                    }
                    if (document || image != null)
                    {
                        var stream = new MemoryStream(image ?? page, false);
                        args.Response = env.CreateWebResourceResponse(stream, 200, "OK",
                            "Content-Type: " + mime + "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
                    }
                    else args.Response = env.CreateWebResourceResponse(null, 403, "Forbidden", "");
                };
                web.NavigationStarting += (s,a) => a.Cancel = a.Uri != Address || loaded;
                web.NewWindowRequested += (s,a) => a.Handled = true;
                web.DownloadStarting += (s,a) => a.Cancel = true;
                web.PermissionRequested += (s,a) => a.State = CoreWebView2PermissionState.Deny;
                web.NavigationCompleted += delegate(object sender, CoreWebView2NavigationCompletedEventArgs args) {
                    if (!args.IsSuccess && !loaded) Fail(tutorial ? "教程未能载入，请关闭后重试。" : "设置页面未能载入，请关闭后重试。");
                };
                web.WebMessageReceived += MessageReceived;
                web.Navigate(Address);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                Fail("请安装 Microsoft Edge WebView2 运行时，再打开" + (tutorial ? "新手教程。" : "设置。"));
            }
            catch (Exception ex) { Fail((tutorial ? "无法加载新手教程。" : "无法加载设置。") + "\r\n" + ex.Message); }
        }

        void Fail(string message)
        {
            if (IsDisposed) return;
            if (tutorial) TutorialFailed = true;
            status.Text = message;
            status.Visible = true;
            status.BringToFront();
        }

        internal void SyncGeneral(bool[] values, string before, string after)
        {
            if (displayedProfile == before) displayedProfile = after;
            if (loaded && !IsDisposed) Reply(new { type = "general", general = values });
        }

        // Use typed messages for operations, and let ProfileStore validate the
        // entire data model before either the JSON or Rime snapshot is replaced.
        sealed class Request
        {
            public string type { get; set; }
            public string requestId { get; set; }
            public int page { get; set; }
            public string query { get; set; }
            public string sort { get; set; }
            public string[] ids { get; set; }
            public string newName { get; set; }
            public string ticket { get; set; }
            public string word { get; set; }
            public object selection { get; set; }
            public int? groupId { get; set; }
            public bool value { get; set; }
            public object profile { get; set; }
            public string id { get; set; }
            public string raw { get; set; }
            public string[] texts { get; set; }
            public string[] labels { get; set; }
            public int selected { get; set; }
            public int autoCount { get; set; }
            public string autoPreview { get; set; }
            public bool allowOriginal { get; set; }
            public string phase { get; set; }
            public int? index { get; set; }
            public int total { get; set; }
            public string text { get; set; }
            public string detail { get; set; }
        }

        void Reply(object response)
        {
            browser.CoreWebView2.PostWebMessageAsJson(json.Serialize(response));
        }

        // Only entries validated on the last displayed page are eligible for
        // import. The WebView chooses IDs, never the content or the statistics.
        object[] SelectedEntries(string[] ids)
        {
            if (ids == null || ids.Length < 1 || ids.Length > 10 || ids.Distinct().Count() != ids.Length)
                throw new InvalidDataException("请选择本页要导入的方案。");
            var rows = squareEntries.Cast<Fields>().Where(row => ids.Contains((string)row["id"])).ToArray();
            if (rows.Length != ids.Length) throw new InvalidDataException("词条已变化，请刷新后重新选择。");
            return rows;
        }

        void ClearPreview()
        {
            importPlan = null;
            importTicket = null;
        }

        async Task CloudMessage(Request request)
        {
            if (tutorial || String.IsNullOrEmpty(request.requestId) || request.requestId.Length > 80) return;
            if (cloudRequest != null) cloudRequest.Cancel();
            ClearPreview();
            using (var current = new CancellationTokenSource())
            {
                cloudRequest = current;
                object data = null;
                string error = null;
                try
                {
                    if (request.type == "cloudList")
                    {
                        squareEntries = new object[0];
                        var result = await Cloud.ListAsync(request.page, request.query, request.sort, current.Token);
                        current.Token.ThrowIfCancellationRequested();
                        squareEntries = (object[])result["items"];
                        data = result;
                    }
                    else
                    {
                        var snapshot = await Task.Run(() => store.Load(), current.Token);
                        current.Token.ThrowIfCancellationRequested();
                        if (displayedProfile != snapshot)
                            throw new InvalidDataException("本机词库或设置已更改，请重新打开设置后再操作。");
                        if (request.type == "cloudUpload")
                        {
                            var selection = request.selection == null ? null : json.Serialize(request.selection);
                            data = await Cloud.UploadAsync(snapshot, request.groupId, request.word, selection, current.Token);
                        }
                        else
                        {
                            var rows = SelectedEntries(request.ids);
                            var plan = await Task.Run(() => DictionaryTransfer.SquarePreview(snapshot, rows,
                                request.groupId ?? -1, request.newName), current.Token);
                            current.Token.ThrowIfCancellationRequested();
                            if (displayedProfile != snapshot)
                                throw new InvalidDataException("本机词库或设置已更改，请重新预览。");
                            if (plan.ids.Length != 0)
                            {
                                importPlan = plan;
                                importTicket = Guid.NewGuid().ToString("N");
                            }
                            data = new { ticket = importTicket, plan.groupId, plan.name, plan.ids, plan.duplicates,
                                plan.conflicts, plan.extraNames, plan.hasProtected };
                        }
                    }
                }
                catch (InvalidDataException ex) { error = ex.Message; }
                catch (OperationCanceledException) { error = "云端请求超时，请稍后重试。"; }
                catch (Exception) { error = "词条广场操作失败，请检查连接或重新打开设置。"; }
                finally { if (cloudRequest == current) cloudRequest = null; }
                if (!current.IsCancellationRequested && !IsDisposed && !Disposing && !browser.IsDisposed)
                    Reply(new { type = "cloudResult", request.requestId, action = request.type, data, error });
            }
        }

        async Task CommitSquare(string ticket)
        {
            if (tutorial) return;
            if (importPlan == null || ticket != importTicket)
                throw new InvalidDataException("预览已过期，请重新选择词条。");
            var plan = importPlan;
            ClearPreview();
            // Merge just the dictionary into the current native snapshot. A tray
            // toggle while the preview was open must not be rolled back.
            var profile = (Fields)json.DeserializeObject(displayedProfile);
            profile["groups"] = plan.groups;
            profile["records"] = plan.records;
            string next = json.Serialize(profile);
            store.Save(next, displayedProfile);
            displayedProfile = next;
            dirty = false;
            // The ticket is consumed exactly once. Only the successfully saved
            // IDs are sent, using the same event ID for any network retry.
            var report = Cloud.CountAsync(ticket, plan.ids, CancellationToken.None);
            Reply(new { type = "saved", ticket, plan.groups, plan.records });
            if (changed != null) changed();
            try { await report; }
            catch (Exception)
            {
                if (!IsDisposed && !Disposing && !browser.IsDisposed)
                    Reply(new { type = "cloudCountError", ticket });
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && cloudRequest != null) cloudRequest.Cancel();
            base.Dispose(disposing);
        }

        async void MessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs args)
        {
            if (IsDisposed || args.Source != Address || browser.CoreWebView2.Source != Address) return;
            Request request = null;
            try
            {
                request = json.Deserialize<Request>(args.WebMessageAsJson);
                if (request == null || (!loaded && request.type != "load")) return;
                switch (request.type)
                {
                    case "load":
                        if (loaded) return;
                        if (tutorial)
                            Reply(new { type = "profile", tutorial = true, glyphs = json.DeserializeObject(ProfileCodec.Glyphs) });
                        else
                        {
                            displayedProfile = store.Load();
                            Reply(new { type = "profile", profile = json.DeserializeObject(displayedProfile),
                                        glyphs = json.DeserializeObject(store.Glyphs()) });
                        }
                        loaded = true;
                        status.Hide();
                        browser.Focus();
                        break;
                    case "tutorialReady":
                        if (tutorial && !TutorialReady && !TutorialFailed)
                        {
                            TutorialReady = true;
                            if (TutorialShown != null) TutorialShown();
                        }
                        break;
                    case "closeTutorial":
                        if (tutorial) BeginInvoke(new Action(Close));
                        break;
                    case "cloudList":
                    case "cloudPreview":
                    case "cloudUpload":
                        await CloudMessage(request);
                        break;
                    case "cloudCommit":
                        await CommitSquare(request.ticket);
                        break;
                    case "exportLibrary":
                        if (tutorial) return;
                        if (!request.groupId.HasValue || request.groupId.Value < 0)
                            throw new InvalidDataException("请先选择词库。");
                        var text = DictionaryTransfer.Export(store.Load(), request.groupId.Value);
                        WriteLibraryText(text);
                        Reply(new { type = "libraryCopied" });
                        break;
                    case "previewLibrary":
                        if (tutorial) return;
                        var plan = DictionaryTransfer.Preview(store.Load(), ReadLibraryText());
                        Reply(new { type = "libraryPreview", plan });
                        break;
                    case "save":
                        if (tutorial) return;
                        ClearPreview();
                        var next = json.Serialize(request.profile);
                        store.Save(next, displayedProfile);
                        displayedProfile = next;
                        dirty = false;
                        Reply(new { type = "saved" });
                        if (changed != null) changed();
                        break;
                    case "dirty": dirty = !tutorial && request.value; break;
                    case "preview":
                    case "sample":
                    case "progress":
                        var png = Render(request);
                        Reply(new { type = "preview", id = request.id,
                            image = "data:image/png;base64," + Convert.ToBase64String(png) });
                        break;
                }
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing || browser.IsDisposed) return;
                if (!loaded) Fail("无法读取个人词库，原文件已保留。\r\n" + ex.Message);
                else if (request != null && (request.type == "previewLibrary" || request.type == "exportLibrary"))
                    Reply(new { type = "error", message = ex is ExternalException
                        ? "剪贴板暂时被占用，请稍后重试。"
                        : ex is InvalidDataException ? ex.Message : "词库传输失败，请检查复制的内容后重试。" });
                else if (request != null && (request.type == "preview" || request.type == "progress" || request.type == "sample"))
                    Reply(new { type = "preview", id = request.id, image = "" });
                else Reply(new { type = "error", message = ex.Message });
            }
        }

        static byte[] Render(Request r)
        {
            if (r.type == "sample") return CandidatePreview.RenderSample();
            if (r.type == "progress")
            {
                string packet = string.Join("\t", "P", r.phase, r.index.ToString(), r.total.ToString(), r.text, r.detail);
                if (SegmentProgress.Parse(packet) == null) throw new InvalidDataException("无效分段。");
                return CandidatePreview.RenderProgress(packet);
            }
            if (r.raw == null || r.raw.Length > 512 || r.texts == null || r.texts.Length > 6 ||
                r.labels == null || r.labels.Length != r.texts.Length || r.selected < 0 || r.selected >= r.texts.Length ||
                r.autoCount < 0 || r.autoCount > 48 ||
                (r.autoCount > 0 && (String.IsNullOrEmpty(r.autoPreview) || r.autoPreview.Length > 1536)) ||
                Array.Exists(r.texts, t => t == null || t.Length > 512) ||
                Array.Exists(r.labels, l => l == null || l.Length > 32))
                throw new InvalidDataException("无效候选。");
            return CandidatePreview.Render(r.raw, r.texts, r.labels, r.selected, r.autoCount,
                r.autoCount > 0 ? r.autoPreview : "", r.allowOriginal);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (dirty && e.CloseReason == CloseReason.UserClosing &&
                MessageBox.Show(this, "有未保存的修改，确定放弃并关闭设置吗？", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                e.Cancel = true;
            base.OnFormClosing(e);
        }
    }
}
