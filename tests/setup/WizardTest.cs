using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading;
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

    static void Capture(WizardForm form, string page)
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
        // PerformClick skips buttons on hidden windows. Trigger only our local
        // Click handler without showing a dialog or sending any system input.
        typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(button, new object[] { EventArgs.Empty });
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
                last.Opacity == 1 && WelcomeMotion.At(15000).Pose == 0, "Exactly two laughs then a still logo");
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
            Click(form, "下一步");
            Require(form.Page == WizardForm.Step.Options, "Animation blocked navigation");
        }
        Console.WriteLine("PASS left-to-center fade, two nods, final badge and immediate navigation");
    }

    static void Journey(bool remove, bool upgrade)
    {
        string prefix = remove ? "remove" : upgrade ? "upgrade" : "install";
        using (var release = new ManualResetEventSlim())
        using (var form = new WizardForm(remove))
        {
            int runs = 0;
            form.Initialize(remove || upgrade ? "0.6" : "", true, upgrade, true, "");
            form.Apply = delegate(WizardOptions choices, Action<int,string> progress) {
                Interlocked.Increment(ref runs);
                progress(47, "正在检查输入法…");
                Require(release.Wait(5000), "UI did not acknowledge progress");
            };
            if (!remove)
            {
                Require(form.Page == WizardForm.Step.Welcome, "missing welcome");
                Capture(form, prefix + "-welcome");
                Click(form, "下一步");
            }
            Require(form.Page == WizardForm.Step.Options, "missing options");
            Capture(form, prefix + "-options");
            if (remove)
            {
                var erase = Find<CheckBox>(form, "同时删除个人词库和设置");
                var host = Find<CheckBox>(form, "同时卸载小狼毫");
                Require(!erase.Checked && !host.Checked && host.Enabled, "removal must be opt-in");
                erase.Checked = true;
                Require(form.Choices.Erase && !form.Choices.RemoveHost, "unrelated uninstall option changed");
                host.Checked = true;
            }
            else if (!upgrade)
            {
                var pack = Find<CheckBox>(form, "安装推荐词库");
                var startup = Find<CheckBox>(form, "登录 Windows 时启动对局候选窗");
                Require(pack.Checked && startup.Checked, "fresh defaults");
                pack.Checked = false;
                startup.Checked = false;
            }
            else Require(Find<Label>(form, "版本") != null && Find<CheckBox>(form, "安装推荐词库") == null,
                "upgrade imported defaults");
            Click(form, "下一步");
            Require(form.Page == WizardForm.Step.Confirm, "missing confirmation");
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
                Capture(form, prefix + "-working");
            }
            finally { release.Set(); }
            Wait(form);
            Require(runs == 1 && form.Page == WizardForm.Step.Done && form.ExitCode == 0, "worker completion");
            Capture(form, prefix + "-done");
        }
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
            Click(form, "下一步");
            Require(!Find<CheckBox>(form, "安装推荐词库").Enabled &&
                !form.Choices.Recommended, "reinstall would overwrite personal words");
            Click(form, "下一步");
            Require(Find<Label>(form, "下载并安装 0.18.0") != null, "missing host was not disclosed");
            form.Apply = delegate { throw new InvalidOperationException("模拟失败"); };
            Click(form, "开始安装");
            Wait(form);
            Require(form.Page == WizardForm.Step.Error && form.ExitCode != 0 &&
                Find<Label>(form, "模拟失败") != null, "failed operation reported success");
            Capture(form, "failure");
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
    static void CheckEmbeddedFiles(string path)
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
                    "Install-Mafu.ps1", "Uninstall.exe", @"installer\MatouCandidates.exe",
                    @"installer\MafuControl.exe", @"installer\MafuControl32.exe", @"installer\WebView2Loader.dll",
                    @"installer\Microsoft.Web.WebView2.Core.dll", @"installer\Microsoft.Web.WebView2.WinForms.dll",
                    @"rime\mafu.schema.yaml", @"rime\lua\mafu_filter.lua", @"source\tools\Package.ps1"
                }) Require(File.Exists(Path.Combine(root, file)), "Missing embedded component " + file);
                foreach (var name in new[] { "matou-profile.json", "matou-user.tsv", "*.cmd" })
                    Require(Directory.GetFiles(root, name, SearchOption.AllDirectories).Length == 0, "Unexpected package entry " + name);
                Require(!Directory.Exists(Path.Combine(root,@"source\lexicon\variants")) &&
                        !Directory.Exists(Path.Combine(root,@"source\lexicon\phrases")),
                        "Unexpected legacy dictionary inside the installer");
                foreach (var file in new[] { path, Path.Combine(root,"Uninstall.exe"), Path.Combine(root,@"installer\MatouCandidates.exe") })
                {
                    var app = Assembly.Load(File.ReadAllBytes(file));
                    var assembly = typeof(WizardTest).Assembly;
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
        Console.WriteLine("PASS setup extraction, component versions, matching logos and cleanup");
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--verify-package")
            {
                CheckEmbeddedFiles(args[1]);
                return 0;
            }
            if (args.Length >= 1) snapshots = Path.GetFullPath(args[0]);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Animation(args.Length == 2 && args[1] == "--frames");
            Journey(false, false);
            Journey(false, true);
            Journey(true, false);
            Safeguards();
            Package("installer/马头输入法.txt", false);
            Package("nested/../invalid.txt", true);
            Package("invalid:stream", true);
            Console.WriteLine("PASS wizard flows, selected options, shared host, retained data, failures and payload isolation");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
