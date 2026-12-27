using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Mafu.Setup;

// Off-screen wizard tests. Never instantiate WizardBackend or launch a script.
internal static class WizardTest
{
    static string snapshots;
    static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }

    static void Realize(Control control)
    {
        // WM_PRINT needs native handles for child controls on a hidden form.
        Require(control.Handle != IntPtr.Zero, "Missing control handle");
        foreach (Control child in control.Controls) Realize(child);
    }

    static void Capture(Form form, string page)
    {
        if (snapshots == null) return;
        Realize(form);
        using (var bitmap = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            bitmap.Save(Path.Combine(snapshots, page + ".png"), ImageFormat.Png);
        }
    }

    static T Find<T>(Control parent, string text) where T : Control
    {
        foreach (Control c in parent.Controls)
        {
            if (c is T && c.Text == text) return (T)c;
            var match = Find<T>(c, text);
            if (match != null) return match;
        }
        return null;
    }

    static void Click(WizardForm form, string caption)
    {
        var button = Find<Button>(form, caption);
        Require(button != null && button.Enabled, "Missing button " + caption);
        InvokeClick(button);
    }

    static void InvokeClick(Button button)
    {
        // PerformClick skips buttons on hidden windows. Trigger only our local
        // Click handler without showing a dialog or sending any system input.
        typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(button, new object[] { EventArgs.Empty });
    }

    const string ConsentText = "我已阅读、理解并同意";
    const string NoticeLink = "《使用须知与免责声明》";
    const string TutorialText = "完成后打开新手教程";

    static bool NoticeContains(Panel viewport, string fragment)
    {
        foreach (Control item in viewport.Controls)
            if (item is Label && item.Text.Contains(fragment)) return true;
        return false;
    }

    static void CheckConsentLayout(WizardForm form, CheckBox check, LinkLabel link)
    {
        var cancel = Find<Button>(form, "取消");
        Require(cancel != null && form.CancelButton == cancel && cancel.Enabled, "welcome must allow cancellation");
        foreach (Control child in form.Controls)
            Require(!(child is Label) || !child.Text.StartsWith("重要提示"), "unexpected welcome warning");
        Require(check.AccessibleDescription.Contains("查看全文"), "missing instructions for opening the terms");
        Require(form.ClientRectangle.Contains(check.Bounds) && form.ClientRectangle.Contains(link.Bounds) &&
            check.Right <= link.Left && check.Top < link.Bottom && link.Top < check.Bottom &&
            link.Right <= cancel.Left, "consent or terms link overlaps another control");
        // Match Choice.OnPaint's indicator inset and single-line label at the current scale.
        int side = (int)Math.Round(17.0 * form.ClientSize.Width / 664);
        var caption = TextRenderer.MeasureText(check.Text, check.Font, Size.Empty,
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        var notice = TextRenderer.MeasureText(link.Text, link.Font);
        Require(caption.Width + side * 5 / 3 <= check.ClientSize.Width && caption.Height <= check.ClientSize.Height,
            "consent text is clipped");
        Require(notice.Width <= link.ClientSize.Width && notice.Height <= link.ClientSize.Height,
            "terms link is clipped");
    }

    static void CheckConsentGate(WizardForm form, CheckBox check, Button next, bool agreed)
    {
        Require(form.Page == WizardForm.Step.Welcome && check.Checked == agreed && next.Enabled == agreed &&
            form.AcceptButton == (agreed ? next : null), "consent state disagrees with navigation or Enter");
        if (agreed) return;
        InvokeClick(next);
        Require(form.Page == WizardForm.Step.Welcome && !check.Checked && !next.Enabled && form.AcceptButton == null,
            "unchecked navigation bypassed the notice");
    }

    static void Acknowledge(WizardForm form, string prefix)
    {
        var check = Find<CheckBox>(form, ConsentText);
        var link = Find<LinkLabel>(form, NoticeLink);
        var next = Find<Button>(form, "下一步");
        Require(check != null && check.Enabled && check.TabStop && check.AccessibleName == ConsentText + NoticeLink &&
            link != null && link.Enabled && link.TabStop && next != null, "missing consent, terms link or next button");
        CheckConsentLayout(form, check, link);
        CheckConsentGate(form, check, next, false);
        if (prefix != null)
        {
            using (var dialog = form.CreateNoticeDialog())
            {
                var title = Find<Label>(dialog, "使用规范");
                var last = Find<Label>(dialog, "担保与责任");
                Require(title != null && last != null && Find<Label>(dialog, "用途与立场") != null &&
                    Find<Label>(dialog, "责任限制") != null &&
                    Find<Label>(dialog, "兼容性与封号风险") != null && dialog.CancelButton != null,
                    "incomplete notice or missing close action");
                var viewport = (Panel)title.Parent;
                Require(Find<Label>(dialog, "责任限制").Top < viewport.Height &&
                    viewport.AccessibleDescription.Contains("在适用法律允许的最大范围内"),
                    "liability clause must be prominent and accessible");
                Require(NoticeContains(viewport, "法律规定不得免除或限制的责任") &&
                    NoticeContains(viewport, "虚拟财产损失") &&
                    NoticeContains(viewport, "在适用法律允许的最大范围内") &&
                    NoticeContains(viewport, "由用户依法自行承担"), "missing responsibility or liability terms");
                Realize(dialog);
                // A hidden viewport needs CreateControl(ignoreVisible: true), not
                // just a handle, before WinForms honors AutoScrollPosition.
                typeof(Control).GetMethod("CreateControl", BindingFlags.NonPublic | BindingFlags.Instance,
                    null, new[] { typeof(bool) }, null).Invoke(viewport, new object[] { true });
                Capture(dialog, prefix + "-notice");
                var press = typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic);
                press.Invoke(dialog.ActiveControl, new object[] { new KeyEventArgs(Keys.PageDown) });
                Require(viewport.AutoScrollPosition.Y < 0, "Page Down did not scroll the terms");
                press.Invoke(dialog.ActiveControl, new object[] { new KeyEventArgs(Keys.End) });
                foreach (Control item in viewport.Controls)
                    if (item is Label)
                        Require(item.Left >= 0 && item.Right <= viewport.ClientSize.Width &&
                            item.Bottom <= viewport.ClientSize.Height, "unreachable notice text: " + item.Text);
                Capture(dialog, prefix + "-notice-end");
                press.Invoke(dialog.ActiveControl, new object[] { new KeyEventArgs(Keys.Home) });
                Require(title.Top == 0, "cannot return to the start of the notice");
            }
            CheckConsentGate(form, check, next, false);
        }
        check.Checked = true;
        CheckConsentGate(form, check, next, true);
        check.Checked = false;
        CheckConsentGate(form, check, next, false);
        check.Checked = true;
        CheckConsentGate(form, check, next, true);
        if (prefix != null) Capture(form, prefix + "-acknowledged");
    }

    static void Wait(WizardForm form)
    {
        var watch = Stopwatch.StartNew();
        while (form.Page == WizardForm.Step.Working && watch.ElapsedMilliseconds < 5000)
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Require(form.Page != WizardForm.Step.Working, "background step did not finish");
    }

    static void Animation(bool exportFrames)
    {
        Require(WelcomeMotion.LeftLine == "马虽羞涩" && WelcomeMotion.RightLine == "言语犀利",
            "welcome slogan or column order changed");
        for (int row = 0; row < WelcomeMotion.LeftLine.Length; row++)
        {
            float prior = 0;
            for (int t = 0; t <= WelcomeMotion.Duration; t += 10)
            {
                float progress = WelcomeMotion.SloganProgress(t, row);
                Require(progress >= prior && progress <= 1, "slogan must move and fade in without reversing");
                if (progress > 0) Require(WelcomeMotion.At(t).Left > -.25, "slogan starts before the horse clears it");
                prior = progress;
            }
            float half = WelcomeMotion.SloganProgress(850, row);
            Require(half > 0 && half < 1 && prior == 1 && WelcomeMotion.SloganProgress(15000, row) == 1,
                "slogan must fade gradually and hold the final pose");
        }
        Console.WriteLine("PASS welcome slogan, entrance timing, monotonic fade and stationary final columns");
        int peaks = 0, previous = 0;
        var last = WelcomeMotion.At(0);
        Require(last.Left < -.8 && last.Opacity == 0, "Welcome must enter from the left");
        for (int t = 1; t <= WelcomeMotion.Duration; t++)
        {
            var current = WelcomeMotion.At(t);
            Require(current.Left >= last.Left && current.Opacity >= last.Opacity, "Welcome should move right and fade in");
            Require(Math.Abs(current.Pose - previous) <= 1, "Missing intermediate pose");
            if (previous != 5 && current.Pose == 5) ++peaks;
            previous = current.Pose;
            last = current;
        }
        Require(peaks == 2 && last.Left == 0 && last.Drop == 0 && last.Pose == 0 &&
                last.Opacity == 1 && WelcomeMotion.PauseRemaining(WelcomeMotion.Duration) == WelcomeMotion.Pause,
                "First two laughs must end in a pause");
        for (int cycle = 1; cycle <= 3; ++cycle)
        {
            long start = WelcomeMotion.Entrance + cycle * WelcomeMotion.Cycle;
            Require(WelcomeMotion.At(start-1).Pose == 0 && WelcomeMotion.PauseRemaining(start-1) == 1 &&
                    WelcomeMotion.PauseRemaining(start) == 0, "Incorrect loop boundary");
            for (int t=0; t < WelcomeMotion.Cycle; t+=10)
            {
                var f = WelcomeMotion.At(start+t);
                var baseline = WelcomeMotion.At(WelcomeMotion.Entrance+t);
                Require(f.Opacity == 1 && f.Left == 0 && f.Pose == baseline.Pose && f.Drop == baseline.Drop,
                    "Laugh must loop in place without replaying the entrance");
            }
        }
        long now = 0;
        using (var form = new WizardForm(false, delegate { return now; }))
        {
            form.Initialize("", true, false, false, "");
            if (exportFrames)
            {
                for (now = 0; now <= WelcomeMotion.Duration; now += 40)
                    Capture(form, "motion-" + (now / 40).ToString("D3"));
            }
            now = WelcomeMotion.Entrance + 330;
            Capture(form, "install-laugh");
            now += WelcomeMotion.Cycle;
            Capture(form, "install-laugh-repeat");
            Acknowledge(form, null);
            Click(form, "下一步");
            Require(form.Page == WizardForm.Step.Options, "Animation blocked navigation");
        }
        Console.WriteLine("PASS single entrance, looping two nods, pause and immediate navigation");
    }

    static void Journey(bool remove, bool upgrade)
    {
        string prefix = remove ? "remove" : upgrade ? "upgrade" : "install";
        using (var release = new ManualResetEventSlim())
        using (var form = new WizardForm(remove))
        {
            int runs = 0, tutorials = 0;
            form.Initialize(remove || upgrade ? "0.6" : "", true, upgrade, true, "");
            form.OpenTutorial = delegate { ++tutorials; return Task.FromResult(true); };
            form.Apply = delegate(WizardOptions choices, Action<int,string> progress) {
                Interlocked.Increment(ref runs);
                progress(47, "正在检查输入法…");
                Require(release.Wait(5000), "UI did not acknowledge progress");
            };
            if (!remove)
            {
                Require(form.Page == WizardForm.Step.Welcome, "missing welcome");
                Require(form.AccessibleDescription == "马虽羞涩，言语犀利", "missing accessible slogan");
                Capture(form, prefix + "-welcome");
                Acknowledge(form, prefix);
                Click(form, "下一步");
                Require(form.Page == WizardForm.Step.Options, "consent did not unlock " + prefix);
                Click(form, "上一步");
                var check = Find<CheckBox>(form, ConsentText);
                var next = Find<Button>(form, "下一步");
                CheckConsentGate(form, check, next, true);
                check.Checked = false;
                CheckConsentGate(form, check, next, false);
                check.Checked = true;
                CheckConsentGate(form, check, next, true);
                Click(form, "下一步");
                Console.WriteLine("PASS " + prefix + " notice contents, consent layout, opt-in, withdrawal and back navigation");
            }
            else Require(Find<CheckBox>(form, ConsentText) == null && Find<LinkLabel>(form, NoticeLink) == null,
                "uninstall must not require consent");
            Require(form.Page == WizardForm.Step.Options, "missing options");
            Require(form.AccessibleDescription == "", "slogan escaped the welcome page");
            Capture(form, prefix + "-options");
            if (remove)
            {
                var erase = Find<CheckBox>(form, "同时删除个人词库和设置");
                var host = Find<CheckBox>(form, "同时卸载小狼毫");
                Require(!erase.Checked && !host.Checked && host.Enabled, "removal must be opt-in");
                Require(erase.AccessibleDescription.Contains("保留普通拼音学习记录"), "missing learning data notice");
                erase.Checked = true;
                Require(form.Choices.Erase && !form.Choices.RemoveHost, "unrelated uninstall option changed");
                host.Checked = true;
            }
            else if (!upgrade)
            {
                var pack = Find<CheckBox>(form, "安装推荐词库");
                var startup = Find<CheckBox>(form, "登录 Windows 时启动对局候选窗");
                Require(pack.Checked && startup.Checked, "fresh defaults");
                Require(startup.AccessibleDescription.StartsWith("推荐") &&
                        startup.AccessibleDescription.Contains("影响对局候选窗的正常使用") &&
                        !pack.AccessibleDescription.StartsWith("推荐"), "startup recommendation missing or misplaced");
                pack.Checked = false;
                startup.Checked = false;
            }
            else Require(Find<Label>(form, "版本") != null && Find<CheckBox>(form, "安装推荐词库") == null,
                "upgrade imported defaults");
            Click(form, "下一步");
            Require(form.Page == WizardForm.Step.Confirm, "missing confirmation");
            if (!remove) Require(Find<Label>(form, "复用现有版本") != null, "existing Weasel was not reused");
            Capture(form, prefix + "-confirm");
            Click(form, "上一步");
            if (remove) Require(form.Choices.Erase && form.Choices.RemoveHost, "lost removal settings");
            else if (!upgrade) Require(!form.Choices.Recommended && !form.Choices.Startup, "lost install settings");
            Click(form, "下一步");
            Require(runs == 0, "operation started before confirmation");
            Click(form, remove ? "卸载并删除" : upgrade ? "开始升级" : "开始安装");
            try
            {
                var watch = Stopwatch.StartNew();
                while (Find<Label>(form, "正在检查输入法…") == null && watch.ElapsedMilliseconds < 3500)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Require(form.Page == WizardForm.Step.Working && Find<Label>(form, "正在检查输入法…") != null,
                    "progress notification missing");
                Require((Find<Label>(form, "如弹出权限请求，请核对程序名称后点击「确定」或「是」。") != null) == !remove,
                    "authorization note missing or on wrong page");
                Capture(form, prefix + "-working");
            }
            finally { release.Set(); }
            Wait(form);
            Require(runs == 1 && form.Page == WizardForm.Step.Done && form.ExitCode == 0, "worker completion");
            var tutorial = Find<CheckBox>(form, TutorialText);
            Require(tutorials == 0 && form.CancelButton == null, "only Finish may launch the tutorial");
            if (remove) Require(tutorial == null, "tutorial offered after removal");
            else Require(tutorial != null && tutorial.Checked == !upgrade && tutorial.Enabled && tutorial.TabStop &&
                tutorial.AccessibleDescription == "推荐" &&
                form.ClientRectangle.Contains(tutorial.Bounds) && tutorial.Right < Find<Button>(form, "完成").Left,
                "incorrect tutorial option or default");
            Capture(form, prefix + "-done");
            Click(form, "完成");
            Require(tutorials == (!remove && !upgrade ? 1 : 0), "incorrect default launch after " + prefix);
        }
    }

    static void TutorialChoices()
    {
        foreach (string action in new[] { "skip", "opt-in", "close", "escape", "elevated", "launch-error", "upgrade-error" })
        using (var form = new WizardForm(false))
        {
            bool upgrade = action == "opt-in" || action == "upgrade-error";
            int opened = 0;
            form.Initialize(upgrade ? "0.7" : "", true, false, false, "");
            if (action != "elevated") form.OpenTutorial = delegate {
                ++opened;
                if (action == "launch-error" && opened == 1) throw new InvalidOperationException();
                return Task.FromResult(true);
            };
            form.Apply = delegate {
                if (action == "upgrade-error") throw new InvalidOperationException("模拟升级失败");
            };
            Acknowledge(form, null);
            Click(form, "下一步");
            Click(form, "下一步");
            Require(Find<CheckBox>(form, TutorialText) == null, "tutorial offered before success");
            Click(form, upgrade ? "开始升级" : "开始安装");
            Wait(form);
            var option = Find<CheckBox>(form, TutorialText);
            if (action == "upgrade-error")
            {
                Require(form.Page == WizardForm.Step.Error && option == null, "tutorial offered after failed upgrade");
                Click(form, "关闭");
            }
            else
            {
                Require(form.Page == WizardForm.Step.Done && opened == 0, "tutorial started early");
                if (action == "elevated")
                {
                    Require(option == null, "elevated tutorial launch");
                    Capture(form, "install-manual-tutorial");
                }
                if (action == "skip" || action == "opt-in") option.Checked = action == "opt-in";
                if (action == "close") form.Close();
                else if (action == "escape")
                    typeof(WizardForm).GetMethod("ProcessDialogKey", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(form, new object[] { Keys.Escape });
                else Click(form, "完成");
                if (action == "launch-error")
                {
                    Require(form.Page == WizardForm.Step.Done && form.ExitCode == 0 &&
                        option.Enabled && Find<Button>(form, "重试") != null, "tutorial failure changed installation status");
                    Capture(form, "tutorial-unavailable");
                    option.Checked = false;
                    Require(Find<Button>(form, "完成") != null, "cannot bypass a failed tutorial");
                    option.Checked = true;
                    Click(form, "重试");
                }
            }
            Require(opened == (action == "launch-error" ? 2 : action == "opt-in" ? 1 : 0), "wrong launch count: " + action);
        }
        using (var form = new WizardForm(false))
        {
            var acknowledgement = new TaskCompletionSource<bool>();
            form.Initialize("", true, false, false, "");
            form.OpenTutorial = () => acknowledgement.Task;
            form.Apply = delegate { };
            Acknowledge(form, null);
            Click(form, "下一步");
            Click(form, "下一步");
            Click(form, "开始安装");
            Wait(form);
            Click(form, "完成");
            Require(!form.IsDisposed && !Find<Button>(form, "正在打开…").Enabled,
                "wizard closed before tutorial acknowledgement");
            acknowledgement.SetResult(true);
            Application.DoEvents();
            Require(form.IsDisposed, "wizard stayed open after tutorial acknowledgement");
        }
        Console.WriteLine("PASS tutorial defaults, opt-in/out, close, Escape, elevated fallback, acknowledgement and retry");
    }

    static void Safeguards()
    {
        using (var form = new WizardForm(true))
        {
            form.Initialize("0.6", true, true, false, "小狼毫由其他用户使用。");
            Require(!Find<CheckBox>(form, "同时卸载小狼毫").Enabled &&
                !form.Choices.RemoveHost && !form.Choices.Erase, "shared host was removable");
            Capture(form, "remove-shared");
            Click(form, "下一步");
            Require(Find<Label>(form, "全部保留") != null, "personal data not retained by default");
        }
        using (var form = new WizardForm(false))
        {
            form.Initialize("", false, true, false, "");
            Acknowledge(form, null);
            Click(form, "下一步");
            Require(!Find<CheckBox>(form, "安装推荐词库").Enabled &&
                !form.Choices.Recommended, "reinstall would overwrite personal words");
            Require(Find<Label>(form, "未检测到小狼毫。将校验并安装内置的小狼毫 0.18.0，无需联网。") != null,
                "offline Weasel installation not disclosed");
            Capture(form, "offline-options");
            Click(form, "下一步");
            Require(Find<Label>(form, "离线安装内置版本 0.18.0") != null, "missing offline confirmation");
            Capture(form, "offline-confirm");
            int tutorials = 0;
            form.OpenTutorial = delegate { ++tutorials; return Task.FromResult(true); };
            form.Apply = delegate { throw new InvalidOperationException("模拟失败"); };
            Click(form, "开始安装");
            Wait(form);
            Require(form.Page == WizardForm.Step.Error && form.ExitCode != 0 &&
                Find<Label>(form, "模拟失败") != null, "failed operation reported success");
            Capture(form, "failure");
            Require(Find<CheckBox>(form, TutorialText) == null, "tutorial offered after failed installation");
            Click(form, "关闭");
            Require(tutorials == 0, "tutorial launched after failed installation");
        }
    }

    static void Package(string extra, bool reject)
    {
        using (var stream = new MemoryStream())
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                zip.CreateEntry("Install-Mafu.ps1");
                zip.CreateEntry(extra);
            }
            stream.Position = 0;
            string root = null;
            bool invalid = false;
            try
            {
                WizardPayload.WithFiles(stream, folder => {
                    root = folder;
                    Require(File.Exists(Path.Combine(folder, extra)), "archive file missing");
                });
            }
            catch (InvalidDataException) { invalid = true; }
            Require(invalid == reject && (reject ? root == null : root != null && !Directory.Exists(root)),
                "unexpected extraction or temporary cleanup");
        }
    }

    // Verify the exact executable produced for distribution without invoking its entry point.
    static void CheckEmbeddedFiles(string path, string expectedCloud)
    {
        var installer = Assembly.Load(File.ReadAllBytes(path));
        foreach (string name in new[] { "ShyHorseNod.png", "ShyHorseLaugh.png" })
            Require(installer.GetManifestResourceInfo(name) != null, "Missing welcome animation " + name);
        string stage = null;
        using (var payload = installer.GetManifestResourceStream("payload.zip"))
        {
            WizardPayload.WithFiles(payload, root => {
                stage = root;
                foreach (var file in new[] {
                    "Install-Mafu.ps1", "Uninstall.exe", @"installer\MatouCandidates.exe", @"installer\Get-WeaselInstaller.ps1",
                    @"installer\MafuControl.exe", @"installer\MafuControl32.exe", @"installer\WebView2Loader.dll",
                    @"installer\Microsoft.Web.WebView2.Core.dll", @"installer\Microsoft.Web.WebView2.WinForms.dll",
                    @"rime\mafu.schema.yaml", @"rime\lua\mafu_filter.lua", @"source\tools\Package.ps1"
                }) Require(File.Exists(Path.Combine(root, file)), "Missing embedded component " + file);
                string weasel = Path.Combine(root, @"installer\weasel-0.18.0.0-installer.exe");
                Require(File.Exists(weasel), "Missing offline Weasel installer");
                using (var file = File.OpenRead(weasel))
                using (var hash = System.Security.Cryptography.SHA256.Create())
                    Require(BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "") ==
                        "F2EEBDC008DF4516A3392FB581885974A1AF4A66AEF8609BBDC9F7910B9943A8",
                        "Offline Weasel installer checksum mismatch");
                foreach (string file in new[] { "Install-Mafu.ps1", @"installer\Get-WeaselInstaller.ps1" })
                {
                    string script = File.ReadAllText(Path.Combine(root, file));
                    foreach (string download in new[] { "Invoke-WebRequest", "Invoke-RestMethod", "github.com" })
                        Require(script.IndexOf(download, StringComparison.OrdinalIgnoreCase) < 0,
                            "Unexpected download in " + file + ": " + download);
                }
                foreach (var name in new[] { "matou-profile.json", "matou-user.tsv", "*.cmd", ".env", "*.key", "images.tar" })
                    Require(Directory.GetFiles(root, name, SearchOption.AllDirectories).Length == 0, "Unexpected package entry " + name);
                Require(!Directory.Exists(Path.Combine(root,@"source\lexicon\variants")) &&
                        !Directory.Exists(Path.Combine(root,@"source\lexicon\phrases")),
                        "Unexpected legacy dictionary inside the installer");
                foreach (var file in new[] { path, Path.Combine(root,"Uninstall.exe"), Path.Combine(root,@"installer\MatouCandidates.exe") })
                {
                    var app = Assembly.Load(File.ReadAllBytes(file));
                    var assembly = typeof(WizardTest).Assembly;
                    if (Path.GetFileName(file) == "MatouCandidates.exe")
                    {
                        foreach (var resource in new[] { "Cloud.js", "Cloud.css", "CloudBaseUrl.txt" })
                            Require(app.GetManifestResourceInfo(resource) != null, "Missing cloud resource " + resource);
                        using (var origin = new StreamReader(app.GetManifestResourceStream("CloudBaseUrl.txt")))
                        {
                            var actual = origin.ReadToEnd().Trim();
                            Require(expectedCloud == null || actual == expectedCloud, "Cloud origin mismatch");
                            Console.WriteLine("PASS embedded cloud origin: " + (actual == "" ? "not configured" : actual));
                        }
                    }
                    Require(app.GetName().Version == assembly.GetName().Version, "Version mismatch in " + file);
                    foreach (var name in new[] { "ShyHorse.png", "Mafu.ico" })
                    using (var original = assembly.GetManifestResourceStream(name))
                    using (var embedded = app.GetManifestResourceStream(name))
                    using (var hash = System.Security.Cryptography.SHA256.Create())
                    {
                        Require(original != null && embedded != null &&
                            BitConverter.ToString(hash.ComputeHash(original)) == BitConverter.ToString(hash.ComputeHash(embedded)),
                            "Mismatched branding in " + file);
                    }
                }
            });
        }
        Require(stage != null && !Directory.Exists(stage), "Installer staging directory was not cleaned up.");
        Console.WriteLine("PASS setup extraction, offline Weasel checksum, component versions, matching logos and cleanup");
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if ((args.Length == 2 || args.Length == 3) && args[0] == "--verify-package")
            {
                CheckEmbeddedFiles(args[1], args.Length == 3 ? File.ReadAllText(args[2]).Trim() : null);
                return 0;
            }
            if (args.Length >= 1) snapshots = Path.GetFullPath(args[0]);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // Use the same UI synchronization context as the installer, including
            // across windows that are closed while awaiting tutorial startup.
            Exception failure = null;
            EventHandler run = null;
            run = delegate {
                Application.Idle -= run;
                try
                {
                    Animation(args.Length == 2 && args[1] == "--frames");
                    Journey(false, false);
                    Journey(false, true);
                    Journey(true, false);
                    TutorialChoices();
                    Safeguards();
                }
                catch (Exception ex) { failure = ex; }
                finally { Application.ExitThread(); }
            };
            Application.Idle += run;
            Application.Run();
            if (failure != null) throw new InvalidOperationException("Wizard UI check failed", failure);
            Package("installer/马头输入法.txt", false);
            Package("nested/../invalid.txt", true);
            Package("invalid:stream", true);
            Console.WriteLine("PASS wizard flows, selected options, shared host, retained data, failures and payload isolation");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
