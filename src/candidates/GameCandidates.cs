using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: AssemblyTitle("马头输入法 · 游戏候选窗")]
[assembly: AssemblyProduct("马头输入法")]

namespace Matou
{
    // No keyboard hook. The IME supplies menu and progress snapshots.
    // The tray utility checks foreground identity and bounds before displaying them.
    internal static class GameCandidates
    {
        internal static readonly string Release = ReleaseNumber();

        static string ReleaseNumber()
        {
            var version = typeof(GameCandidates).Assembly.GetName().Version;
            return version.ToString(version.Build > 0 ? 3 : 2) + " 正式版";
        }

        static string Id(string part)
        {
            using (var identity = WindowsIdentity.GetCurrent())
                return @"Local\Matou.Candidates." + part + "." + identity.User.Value;
        }

        static string ReadChannel()
        {
            string path = Path.Combine(ProfileStore.RimeDirectory, "mafu-installed.json");
            if (!File.Exists(path)) return null;
            var data = new JavaScriptSerializer { MaxJsonLength=16384, RecursionLimit=4 }
                .Deserialize<Dictionary<string,object>>(File.ReadAllText(path));
            return (string)data["channel"];
        }

        static int Signal(string mode)
        {
            EventWaitHandle existing;
            // Setup can launch the guide just as the tray instance takes the
            // mutex, before it has created its command events.
            int retries = mode == "--tutorial" ? 40 : 0;
            while (!EventWaitHandle.TryOpenExisting(Id("ready"), out existing))
            {
                if (retries-- == 0) return mode == "--stop" ? 0 : 3;
                Thread.Sleep(50);
            }
            using (existing)
            {
                if (mode == "--check") return existing.WaitOne(1000) ? 0 : 3;
                EventWaitHandle signal;
                if (!EventWaitHandle.TryOpenExisting(Id(mode.Substring(2)), out signal)) return 3;
                using (signal) signal.Set();
            }
            if (mode == "--stop")
            {
                Mutex instance;
                if (Mutex.TryOpenExisting(Id("active"), out instance))
                    using (instance)
                    {
                        try { if (!instance.WaitOne(4000)) return 4; }
                        catch (AbandonedMutexException) { }
                        instance.ReleaseMutex();
                    }
            }
            return 0;
        }

        internal static void ConfirmTutorial()
        {
            EventWaitHandle shown;
            if (EventWaitHandle.TryOpenExisting(Id("tutorial-shown"), out shown))
                using (shown) shown.Set();
        }

        [STAThread]
        static int Main(string[] args)
        {
            string mode = args.Length == 0 ? "" : args[0];
            try
            {
                if (mode == "--init-profile")
                {
                    if (args.Length != 2 || (args[1] != "recommended" && args[1] != "empty"))
                    {
                        Console.Error.WriteLine("--init-profile requires recommended or empty.");
                        return 2;
                    }
                    new ProfileStore().Initialize(args[1] == "recommended");
                    return 0;
                }
                if (args.Length > 1) return 2;
                if (mode == "--remove-profile")
                {
                    new ProfileStore().Remove();
                    return 0;
                }
                if (mode == "--stop" || mode == "--check") return Signal(mode);
                bool tool = mode == "--settings" || mode == "--tutorial";
                if (mode != "" && mode != "--demo" && !tool) return 2;
                bool first;
                using (var mutex = new Mutex(true, Id("active"), out first))
                {
                    if (!first) return mode == "" ? 0 : Signal(mode);
                    try
                    {
                        Application.EnableVisualStyles();
                        Application.SetCompatibleTextRenderingDefault(false);
                        string key = ReadChannel();
                        if (key == null && !tool) throw new FileNotFoundException("未找到候选通道配置。");
                        using (var stop = new EventWaitHandle(false, EventResetMode.AutoReset, Id("stop")))
                        using (var demo = new EventWaitHandle(mode == "--demo", EventResetMode.AutoReset, Id("demo")))
                        using (var settings = new EventWaitHandle(mode == "--settings", EventResetMode.AutoReset, Id("settings")))
                        using (var tutorial = new EventWaitHandle(mode == "--tutorial", EventResetMode.AutoReset, Id("tutorial")))
                        using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Id("ready")))
                        using (var app = new PanelContext(key, stop, demo, settings, tutorial))
                        {
                            ready.Set();
                            try { Application.Run(app); }
                            finally { ready.Reset(); }
                        }
                    }
                    finally { mutex.ReleaseMutex(); }
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                if (mode == "--demo" || mode == "--settings" || mode == "--tutorial")
                    MessageBox.Show("启动马头输入法失败。\r\n" + ex.Message, "马头输入法", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 5;
            }
        }
    }

    // These values are read on the UI thread at startup and after a save.
    // Never deserialize the dictionary in the pipe callback or on each keystroke.
    internal sealed class CandidateOptions
    {
        internal const int DefaultNormalCount = 2;
        internal const string SpaceKey = "空格";
        internal int NormalCount = DefaultNormalCount;
        internal bool AutoSegment = true;
        internal bool CanAutoSegment
        {
            get { return AutoSegment && NormalCount < CandidateMenu.MaxRows && Keys[3] != SpaceKey && Keys[4] != SpaceKey; }
        }
        internal readonly bool[] General = { true, true, true, true };
        internal readonly string[] Keys = { "Enter", "空格", "Tab", "退格", "Esc", "空格" };
        internal int X = 3, Y = 53;
        internal string ConfirmActions { get { return Keys[0] + " 整句       " + Keys[2] + " 分段"; } }
        internal string AutoConfirmActions { get { return SpaceKey + " 填入首段       " + Keys[0] + " 整句"; } }
        internal string CancelHint { get { return Keys[3] + "撤销   " + Keys[4] + " 取消"; } }

        static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = ProfileCodec.MaxBytes, RecursionLimit = 24 };
        }

        // Always merge a tray toggle with the most recently saved dictionary.
        internal static void SaveSwitch(ProfileStore store, int index, bool value, Action<string, string> saved = null)
        {
            var serializer = Serializer();
            var before = store.Load();
            var data = serializer.Deserialize<Dictionary<string, object>>(before);
            var flags = (System.Collections.IList)data["general"];
            flags[index] = value;
            var after = serializer.Serialize(data);
            store.Save(after, before);
            if (saved != null) saved(before, after);
        }

        static int Percent(Dictionary<string,object> anchor, string key, int fallback)
        {
            object value;
            if (!anchor.TryGetValue(key, out value)) return fallback;
            double percent = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
            return (int)Math.Round(Math.Max(0, Math.Min(100, percent)));
        }

        internal static CandidateOptions Parse(string json)
        {
            var data = Serializer().Deserialize<Dictionary<string,object>>(json);
            var options = new CandidateOptions();
            object value;
            if (data.TryGetValue("normalCount", out value) && value is int &&
                (int)value >= 1 && (int)value <= CandidateMenu.MaxRows)
                options.NormalCount = (int)value;
            if (data.TryGetValue("autoSegment", out value) && value is bool)
                options.AutoSegment = (bool)value;
            if (data.TryGetValue("general", out value) && value is System.Collections.IList)
            {
                var flags = (System.Collections.IList)value;
                for (int i = 0; i < Math.Min(flags.Count, options.General.Length); ++i)
                    if (flags[i] is bool) options.General[i] = (bool)flags[i];
            }
            if (data.TryGetValue("anchor", out value) && value is Dictionary<string,object>)
            {
                var at = (Dictionary<string,object>)value;
                options.X = Percent(at, "x", options.X);
                options.Y = Percent(at, "y", options.Y);
            }
            if (data.TryGetValue("keys", out value) && value is System.Collections.IList)
            {
                var keys = (System.Collections.IList)value;
                for (int i = 0; i < Math.Min(keys.Count, options.Keys.Length); ++i)
                {
                    var name = keys[i] as string;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    options.Keys[i] = name.Replace("Space", SpaceKey).Replace("Backspace", "退格").Replace("Escape", "Esc");
                }
            }
            return options;
        }
    }

    // Keep the normal WinForms menu, focus and keyboard behaviour. Draw only
    // the palette and glyphs, and leave Windows high-contrast mode untouched.
    internal sealed class TrayRenderer : ToolStripRenderer
    {
        static readonly Color Ink = Color.FromArgb(4, 20, 30), Gold = Color.FromArgb(220, 190, 128);
        static readonly Color Edge = Color.FromArgb(156, 127, 74), Rule = Color.FromArgb(58, 70, 68);
        readonly Icon horse;

        TrayRenderer(Icon icon) { horse = icon; }

        internal static void Apply(ContextMenuStrip menu, Icon icon)
        {
            if (SystemInformation.HighContrast) return;
            menu.Renderer = new TrayRenderer(icon);
            menu.ShowImageMargin = false;
            menu.BackColor = Ink;
            menu.ForeColor = Color.FromArgb(238, 232, 215);
            menu.Items.Insert(0, new ToolStripMenuItem("马头输入法") { ForeColor = Gold, Enabled = false });
            menu.Items.Insert(1, new ToolStripSeparator());
            int em = menu.Font.Height;
            int width = Math.Max(14 * em, 5 * em + TextRenderer.MeasureText(menu.Items[0].Text, menu.Font).Width +
                TextRenderer.MeasureText(GameCandidates.Release, menu.Font).Width);
            foreach (ToolStripItem item in menu.Items)
            {
                if (item is ToolStripSeparator) continue;
                item.AutoSize = false;
                item.Size = new Size(width - 2, 2 * em + 4);
            }
            // Avoid the default extra column for keyboard shortcuts.
            menu.AutoSize = false;
            menu.MinimumSize = new Size(width, 0);
            menu.Size = new Size(width, menu.GetPreferredSize(Size.Empty).Height);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (var pen = new Pen(Edge))
                e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2, inset = e.Item.Font.Height / 2;
            using (var pen = new Pen(Rule))
                e.Graphics.DrawLine(pen, inset, y, e.Item.Width - inset, y);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var color = e.Item.Selected ? Color.FromArgb(10, 48, 60) : Ink;
            using (var brush = new SolidBrush(color))
                e.Graphics.FillRectangle(brush, 1, 0, e.Item.Width - 2, e.Item.Height);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            int em = e.TextFont.Height, mid = e.Item.Height / 2;
            var rect = new Rectangle(3 * em, 0, e.Item.Width - 4 * em, e.Item.Height);
            const TextFormatFlags format = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                                           TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, rect, e.TextColor, format);
            if (e.Item == e.ToolStrip.Items[0])
            {
                int size = em * 3 / 2;
                e.Graphics.DrawIcon(horse, new Rectangle(em * 3 / 4, mid - size / 2, size, size));
                TextRenderer.DrawText(e.Graphics, GameCandidates.Release, e.TextFont, rect, Gold, format | TextFormatFlags.Right);
                return;
            }
            var item = e.Item as ToolStripMenuItem;
            if (item == null) return;
            int d = Math.Max(4, em * 2 / 5), x = em * 3 / 2;
            using (var pen = new Pen(Gold, Math.Max(1f, em / 13f)))
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                if (item.CheckOnClick)
                {
                    e.Graphics.DrawRectangle(pen, x - d, mid - d, 2 * d, 2 * d);
                    if (item.Checked)
                        e.Graphics.DrawLines(pen, new[] { new Point(x - d + 2, mid), new Point(x - 1, mid + d / 2),
                            new Point(x + d - 1, mid - d / 2) });
                }
                else if (item.Name == "settings")
                {
                    for (int i = 0; i < 8; ++i)
                    {
                        double angle = i * Math.PI / 4;
                        float dx = (float)(Math.Cos(angle) * d), dy = (float)(Math.Sin(angle) * d);
                        e.Graphics.DrawLine(pen, x + dx * .72f, mid + dy * .72f, x + dx, mid + dy);
                    }
                    e.Graphics.DrawEllipse(pen, x - d * .72f, mid - d * .72f, d * 1.44f, d * 1.44f);
                    e.Graphics.DrawEllipse(pen, x - d * .24f, mid - d * .24f, d * .48f, d * .48f);
                }
                else if (item.Name == "tutorial")
                {
                    // Open book.
                    e.Graphics.DrawLines(pen, new[] {
                        new Point(x, mid - d / 2), new Point(x - d, mid - d),
                        new Point(x - d, mid + d / 2), new Point(x, mid + d),
                        new Point(x + d, mid + d / 2), new Point(x + d, mid - d),
                        new Point(x, mid - d / 2)
                    });
                    e.Graphics.DrawLine(pen, x, mid - d / 2, x, mid + d);
                }
                else if (item.Name == "updates")
                {
                    e.Graphics.DrawArc(pen, x - d, mid - d, 2 * d, 2 * d, 0, 285);
                    e.Graphics.DrawLines(pen, new[] { new Point(x - d / 3, mid - d / 2),
                        new Point(x + d / 3, mid - d), new Point(x - d / 4, mid - d * 3 / 2) });
                }
                else if (item == e.ToolStrip.Items[e.ToolStrip.Items.Count - 1])
                {
                    e.Graphics.DrawArc(pen, x - d, mid - d, 2 * d, 2 * d, -60, 300);
                    e.Graphics.DrawLine(pen, x, mid - d - 1, x, mid);
                }
                else
                {
                    e.Graphics.DrawRectangle(pen, x - d, mid - d, 2 * d, d + d / 2);
                    e.Graphics.DrawLine(pen, x, mid + d / 2, x, mid + d);
                    e.Graphics.DrawLine(pen, x - d / 2, mid + d, x + d / 2, mid + d);
                }
            }
        }
    }

    internal sealed class PanelContext : ApplicationContext
    {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref Point origin);
        [StructLayout(LayoutKind.Sequential)]
        struct Rect { public int Left, Top, Right, Bottom; }

        readonly GameCandidateWindow panel = new GameCandidateWindow();
        readonly GameCandidateWindow progress = new GameCandidateWindow();
        readonly Control dispatcher = new Control();
        readonly CandidatePipe channel;
        readonly NotifyIcon tray;
        readonly ReleaseUpdates updates;
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly Icon icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer();
        readonly EventWaitHandle stop, demo, settings, tutorial;
        readonly ToolStripMenuItem enabled = new ToolStripMenuItem("显示对局候选") { CheckOnClick = true };
        readonly ToolStripMenuItem segments = new ToolStripMenuItem("显示分段进度") { CheckOnClick = true };
        SettingsForm settingsForm, tutorialForm;
        CandidateOptions options = new CandidateOptions();
        readonly object gate = new object();
        readonly Stopwatch menuAge = new Stopwatch(), progressAge = new Stopwatch();
        int progressLifetime;
        bool queued, preview, gameActive, menuChanged, progressChanged;
        SegmentProgress latestProgress;
        IntPtr checkedWindow;
        int checkedPid;
        volatile bool disposed;
        int latestSelection;
        CandidateMenu latest;
        IntPtr target;
        Rectangle previewArea;
        internal static readonly CandidateMenu Sample = SampleFor(CandidateOptions.DefaultNormalCount);

        // Share one preview with the tray and Settings. Only one rewrite is
        // available; the remaining slots still display normal selections.
        internal static CandidateMenu SampleFor(int normalCount, bool autoSegment = true)
        {
            const string original = "你家里人身体健康";
            const string spelling = "ni jia li ren shen ti jian kang";
            string[] syllables = spelling.Split(' ');
            // Native 0.18.0 choices captured in the isolated game pipe test.
            // Their remaining spelling can start inside a syllable ("ni ji").
            var rows = new List<CandidateRow> {
                new CandidateRow("W", original, ""),
                new CandidateRow("P", "你家", "li ren shen ti jian kang"),
                new CandidateRow("N", "你家里", "ren shen ti jian kang"),
                new CandidateRow("N", "倪家", "li ren shen ti jian kang"),
                new CandidateRow("N", "匿迹", "a li ren shen ti jian kang"),
                new CandidateRow("N", "你既", "a li ren shen ti jian kang")
            };
            rows.RemoveRange(normalCount, rows.Count - normalCount);
            if (normalCount < CandidateMenu.MaxRows) rows.Add(new CandidateRow("F", "你+里人身体健康", ""));
            foreach (int n in new[] { 2, 1, 3, 4 })
            {
                if (rows.Count == CandidateMenu.MaxRows) break;
                string prefix = original.Substring(0, n);
                if (!rows.Exists(row => row.Text == prefix))
                    rows.Add(new CandidateRow("P", prefix, string.Join(" ", syllables, n, syllables.Length - n)));
            }
            if (autoSegment && normalCount < CandidateMenu.MaxRows)
                return new CandidateMenu(spelling, rows.ToArray(), 4, "你｜+｜里人｜身体健康", true);
            return new CandidateMenu(spelling, rows.ToArray());
        }

        internal static void AddSettingsCommands(ContextMenuStrip menu, Action openSettings, Action openTutorial)
        {
            menu.Items.Add("设置…", null, delegate { openSettings(); }).Name = "settings";
            menu.Items.Add("新手教程", null, delegate { openTutorial(); }).Name = "tutorial";
        }

        internal PanelContext(string key, EventWaitHandle stop, EventWaitHandle demo, EventWaitHandle settings,
                              EventWaitHandle tutorial)
        {
            this.stop = stop;
            this.demo = demo;
            this.settings = settings;
            this.tutorial = tutorial;
            // Create a dispatcher target without ever showing a blank form.
            var handle = dispatcher.Handle;
            if (key != null)
            {
                channel = new CandidatePipe(key, OnMenu, OnProgress);
                channel.Start();
                ReloadOptions();
            }
            AddSettingsCommands(menu, OpenSettings, OpenTutorial);
            menu.Items.Add("预览候选窗", null, delegate { ShowDemo(); });
            // Assigning Checked during a reload must never save the profile.
            enabled.Click += delegate { SaveSwitch(0, enabled.Checked); };
            menu.Items.Add(enabled);
            segments.Click += delegate { SaveSwitch(1, segments.Checked); };
            menu.Items.Add(segments);
            tray = new NotifyIcon { Icon=icon, ContextMenuStrip=menu, Text="马头输入法 · " + GameCandidates.Release };
            if (key != null) updates = new ReleaseUpdates(menu, tray, delegate {
                Rectangle area;
                return tutorialForm != null || TryGameBounds(out area);
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出候选窗", null, delegate { RequestExit(); });
            TrayRenderer.Apply(menu, icon);
            tray.Visible = key != null;
            tray.MouseClick += delegate(object sender, MouseEventArgs args) { if (args.Button == MouseButtons.Left) ShowDemo(); };
            clock.Interval = 250;
            clock.Tick += Tick;
            clock.Start();
        }

        void ReloadOptions()
        {
            try { options = CandidateOptions.Parse(new ProfileStore().Load()); }
            catch (Exception ex)
            {
                // A broken profile must not prevent opening Settings to repair it.
                Trace.WriteLine(ex.Message);
            }
            enabled.Checked = options.General[0];
            segments.Checked = options.General[1];
            panel.Options = progress.Options = CandidatePreview.Options = options;
            if (preview) ShowDemo();
            else
            {
                if (!enabled.Checked) HideMenu();
                if (!segments.Checked) HideProgress();
            }
        }

        void SaveSwitch(int index, bool value)
        {
            try
            {
                CandidateOptions.SaveSwitch(new ProfileStore(), index, value, (before, after) => {
                    ReloadOptions();
                    if (settingsForm != null && !settingsForm.IsDisposed)
                        settingsForm.SyncGeneral((bool[])options.General.Clone(), before, after);
                });
            }
            catch (Exception ex)
            {
                enabled.Checked = options.General[0];
                segments.Checked = options.General[1];
                MessageBox.Show("无法保存候选窗设置。\r\n" + ex.Message, "马头输入法", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        void RequestExit()
        {
            // Let the editor's unsaved-changes prompt cancel an exit request.
            if (settingsForm != null && !settingsForm.IsDisposed)
            {
                settingsForm.Close();
                if (settingsForm != null && !settingsForm.IsDisposed) return;
            }
            ExitThread();
        }

        void OpenSettings()
        {
            if (channel == null && settingsForm == null) ReloadOptions();
            OpenTool(false);
        }

        void OpenTutorial() { OpenTool(true); }

        void PresentTutorial()
        {
            var form = tutorialForm;
            if (form == null || form.IsDisposed) return;
            if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
            // A hidden tray process may inherit SW_HIDE for its first window.
            if (!IsWindowVisible(form.Handle)) ShowWindow(form.Handle, 5); // SW_SHOW
            form.BringToFront();
            form.Activate();
            if (form.TutorialReady && IsWindowVisible(form.Handle) && !IsIconic(form.Handle))
                GameCandidates.ConfirmTutorial();
        }

        void ReleaseTool(SettingsForm form)
        {
            if (form == settingsForm) settingsForm = null;
            if (form == tutorialForm) tutorialForm = null;
            if (channel == null && settingsForm == null && tutorialForm == null && !disposed) ExitThread();
        }

        // Keep the practice session independent even while an editor has an
        // unsaved draft. Each entry point reuses only its own window.
        void OpenTool(bool guide)
        {
            var current = guide ? tutorialForm : settingsForm;
            SettingsForm form = null;
            try
            {
                if (current != null && !current.IsDisposed)
                {
                    if (guide && !current.TutorialFailed) { PresentTutorial(); return; }
                    if (!guide)
                    {
                        if (current.WindowState == FormWindowState.Minimized)
                            current.WindowState = FormWindowState.Normal;
                        current.Activate();
                        return;
                    }
                    // Replace a failed browser without closing the last window
                    // of a standalone session before the new form is created.
                    current.FormClosed -= ReleaseClosedTool;
                    tutorialForm = null;
                    current.Close();
                }
                form = guide ? new SettingsForm(null, true) : new SettingsForm(ReloadOptions);
                if (guide)
                {
                    tutorialForm = form;
                    form.TutorialShown += PresentTutorial;
                }
                else settingsForm = form;
                form.FormClosed += ReleaseClosedTool;
                form.Show();
                if (guide) PresentTutorial();
            }
            catch (Exception ex)
            {
                string title = guide ? "新手教程" : "设置";
                MessageBox.Show("无法打开" + title + "。\r\n" + ex.Message, "马头输入法", MessageBoxButtons.OK, MessageBoxIcon.Error);
                if (form != null) form.Dispose();
                ReleaseTool(form);
            }
        }

        void ReleaseClosedTool(object sender, FormClosedEventArgs e)
        {
            ReleaseTool((SettingsForm)sender);
        }

        // Coalesce the latest state of each surface independently. For example,
        // the final menu hide and first progress update may reach the same tick.
        void OnMenu(int index, CandidateMenu page)
        {
            lock (gate)
            {
                if (disposed) return;
                latestSelection = index; latest = page;
                menuChanged = true;
                PostDisplay();
            }
        }

        void OnProgress(SegmentProgress value)
        {
            lock (gate)
            {
                if (disposed) return;
                latestProgress = value;
                progressChanged = true;
                PostDisplay();
            }
        }

        void PostDisplay()
        {
            if (queued) return;
            queued = true;
            try { dispatcher.BeginInvoke(new Action(DisplayLatest)); }
            catch (InvalidOperationException) { queued = false; }
        }

        void DisplayLatest()
        {
            if (disposed) return;
            int selected;
            CandidateMenu page;
            bool updateMenu, updateProgress;
            SegmentProgress state;
            lock (gate)
            {
                selected = latestSelection; page = latest;
                state = latestProgress;
                updateMenu = menuChanged;
                updateProgress = progressChanged;
                queued = menuChanged = progressChanged = false;
                latest = null; latestProgress = null;
            }
            bool renderMenu = updateMenu && options.General[0] && selected >= 0 && page != null;
            bool renderProgress = updateProgress && options.General[1] && state != null;
            // Confirmation replaces the menu. Don't wait for the subsequent
            // hide packet if these updates are dispatched on different ticks.
            if (updateProgress && state != null && state.IsConfirmation)
            {
                renderMenu = false;
                updateMenu = true;
            }
            if (!renderMenu && !renderProgress)
            {
                if (preview) return;
                if (updateMenu) HideMenu();
                if (updateProgress) HideProgress();
                ResetTimerIfIdle();
                return;
            }
            Rectangle area;
            if (!TryGameBounds(out area)) { if (!preview) HideAll(); return; }
            if (preview || (target != IntPtr.Zero && target != checkedWindow)) HideAll();
            target = checkedWindow;
            clock.Interval = 75;
            if (renderMenu)
            {
                menuAge.Restart();
                panel.Present(area, selected, page);
            }
            else if (updateMenu) HideMenu();
            if (renderProgress)
            {
                progressLifetime = state.Phase == "done" ? 1500 : 60000;
                progressAge.Restart();
                progress.PresentProgress(area, Readout(state, options));
            }
            else if (updateProgress) HideProgress();
            ResetTimerIfIdle();
        }

        bool TryGameBounds(out Rectangle bounds)
        {
            bounds = Rectangle.Empty;
            IntPtr hwnd = GetForegroundWindow();
            int pid;
            if (hwnd == IntPtr.Zero || GetWindowThreadProcessId(hwnd, out pid) == 0 || IsIconic(hwnd))
                return false;
            if (checkedWindow != hwnd || checkedPid != pid)
            {
                try
                {
                    using (var app = Process.GetProcessById(pid))
                        gameActive = IsMatch(app.ProcessName);
                }
                catch (ArgumentException) { return false; }
                catch (InvalidOperationException) { return false; }
                catch (System.ComponentModel.Win32Exception) { return false; }
                checkedWindow = hwnd;
                checkedPid = pid;
            }
            if (!gameActive) return false;
            Rect area; var origin = new Point();
            if (!GetClientRect(hwnd, out area) || !ClientToScreen(hwnd, ref origin) || GetForegroundWindow() != hwnd)
                return false;
            bounds = new Rectangle(origin.X, origin.Y, area.Right-area.Left, area.Bottom-area.Top);
            return true;
        }

        internal static string[] Readout(SegmentProgress state, CandidateOptions preferences = null)
        {
            var config = preferences ?? new CandidateOptions();
            string position = "   " + state.Index + " / " + state.Total;
            switch (state.Phase)
            {
                case "pick":
                    return new[] { "已选 " + state.Index + " 段", state.Detail,
                        config.General[3] ? "剩余   " + state.Text : "", config.CancelHint };
                case "confirm":
                    return new[] { "待确认   " + state.Total + " 段", state.Text,
                        config.ConfirmActions, config.CancelHint };
                case "autoConfirm":
                    return new[] { "待确认   " + state.Total + " 段", state.Text,
                        config.AutoConfirmActions, config.CancelHint };
                case "sent":
                    return new[] { "已上屏" + position, "当前   " + state.Text,
                        "下一段   " + state.Detail, "回车发送   " + config.Keys[4] + " 取消" };
                case "ready":
                    return new[] { "等待提取" + position, "下一段   " + state.Text,
                        "剩余   " + (state.Total - state.Index + 1) + " 段",
                        "打开聊天后按" + config.Keys[5] + "   " + config.Keys[4] + " 取消" };
                case "done":
                    return new[] { "已上屏" + position, "最后一段   " + state.Text,
                        "剩余   0 段", "按回车发送" };
                default:
                    throw new ArgumentException("未知的分段进度。");
            }
        }

        internal static bool IsMatch(string processName)
        {
            return string.Equals(processName, "League of Legends", StringComparison.OrdinalIgnoreCase);
        }
        void ShowDemo()
        {
            if (disposed) return;
            HideAll();
            preview = true;
            menuAge.Restart();
            previewArea = Screen.FromPoint(Cursor.Position).WorkingArea;
            panel.Present(previewArea, 0, SampleFor(options.NormalCount, options.CanAutoSegment));
        }
        void HideMenu()
        {
            menuAge.Reset();
            if (panel.Displayed) panel.Dismiss();
        }
        void HideProgress()
        {
            progressAge.Reset();
            if (progress.Displayed) progress.Dismiss();
        }
        void ResetTimerIfIdle()
        {
            if (panel.Displayed || progress.Displayed) return;
            target = IntPtr.Zero;
            if (clock.Interval != 250) clock.Interval = 250;
        }
        void HideAll()
        {
            preview = false;
            HideMenu();
            HideProgress();
            ResetTimerIfIdle();
        }
        void Tick(object sender, EventArgs args)
        {
            if (stop.WaitOne(0)) { RequestExit(); return; }
            if (tutorial.WaitOne(0)) { OpenTutorial(); return; }
            if (settings.WaitOne(0)) { OpenSettings(); return; }
            if (demo.WaitOne(0)) { ShowDemo(); return; }
            if (preview)
            {
                if (menuAge.ElapsedMilliseconds >= 4000) HideAll();
                else if (options.General[1] && menuAge.ElapsedMilliseconds >= 2000 && panel.Displayed)
                {
                    panel.Dismiss();
                    string text = options.NormalCount < CandidateMenu.MaxRows ? "你｜+｜里人｜身体健康" : "你家里人｜身体健康";
                    progress.PresentProgress(previewArea, options.CanAutoSegment
                        ? Readout(SegmentProgress.Parse("P\tsent\t1\t4\t你\t+"), options)
                        : new[] { "预览 · 待确认", text, options.ConfirmActions, options.CancelHint });
                }
                return;
            }
            if (target == IntPtr.Zero) return;
            if (GetForegroundWindow() != target || IsIconic(target)) { HideAll(); return; }
            if (menuAge.ElapsedMilliseconds >= 30000) HideMenu();
            if (progressAge.IsRunning && progressAge.ElapsedMilliseconds >= progressLifetime) HideProgress();
            ResetTimerIfIdle();
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                disposed = true;
                clock.Stop(); clock.Dispose();
                if (updates != null) updates.Dispose();
                if (channel != null) channel.Dispose();
                if (settingsForm != null) settingsForm.Dispose();
                if (tutorialForm != null) tutorialForm.Dispose();
                tray.Visible = false;
                tray.Dispose(); menu.Dispose(); icon.Dispose(); panel.Dispose(); progress.Dispose(); dispatcher.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
