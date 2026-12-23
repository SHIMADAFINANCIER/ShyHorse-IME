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
    // The tray utility only checks foreground identity and bounds.
    internal static class GameCandidates
    {
        static string Id(string part)
        {
            using (var identity = WindowsIdentity.GetCurrent())
                return @"Local\Matou.Candidates." + part + "." + identity.User.Value;
        }

        static string ReadChannel()
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Rime", "mafu-installed.json");
            var data = new JavaScriptSerializer { MaxJsonLength=16384, RecursionLimit=4 }
                .Deserialize<Dictionary<string,object>>(File.ReadAllText(path));
            return (string)data["channel"];
        }

        static int Signal(string mode)
        {
            EventWaitHandle existing;
            if (!EventWaitHandle.TryOpenExisting(Id("ready"), out existing))
                return mode == "--stop" ? 0 : 3;
            using (existing)
            {
                if (mode == "--check") return existing.WaitOne(1000) ? 0 : 3;
                EventWaitHandle signal;
                if (!EventWaitHandle.TryOpenExisting(Id(mode == "--stop" ? "stop" : "demo"), out signal)) return 3;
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

        [STAThread]
        static int Main(string[] args)
        {
            string mode = args.Length == 0 ? "" : args[0];
            try
            {
                if (mode == "--stop" || mode == "--check") return Signal(mode);
                if (mode != "" && mode != "--demo") return 2;
                bool first;
                using (var mutex = new Mutex(true, Id("active"), out first))
                {
                    if (!first) return mode == "--demo" ? Signal(mode) : 0;
                    try
                    {
                        Application.EnableVisualStyles();
                        Application.SetCompatibleTextRenderingDefault(false);
                        using (var stop = new EventWaitHandle(false, EventResetMode.AutoReset, Id("stop")))
                        using (var demo = new EventWaitHandle(mode == "--demo", EventResetMode.AutoReset, Id("demo")))
                        using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Id("ready")))
                        using (var app = new PanelContext(ReadChannel(), stop, demo))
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
            catch (Exception)
            {
                if (mode == "--demo") MessageBox.Show("候选窗未能启动，请重新运行马头输入法安装程序修复。", "马头输入法");
                return 5;
            }
        }
    }

    internal sealed class PanelContext : ApplicationContext
    {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref Point origin);
        [StructLayout(LayoutKind.Sequential)]
        struct Rect { public int Left, Top, Right, Bottom; }

        readonly GameCandidateWindow panel = new GameCandidateWindow();
        readonly GameCandidateWindow progress = new GameCandidateWindow();
        readonly Control dispatcher = new Control();
        readonly CandidatePipe channel;
        readonly NotifyIcon tray;
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly Icon icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer();
        readonly EventWaitHandle stop, demo;
        readonly object gate = new object();
        readonly Stopwatch menuAge = new Stopwatch(), progressAge = new Stopwatch();
        int progressLifetime;
        bool queued, preview, paused, gameActive, menuChanged, progressChanged;
        bool showProgress = true;
        SegmentProgress latestProgress;
        IntPtr checkedWindow;
        int checkedPid;
        volatile bool disposed;
        int latestSelection;
        string[] latest;
        IntPtr target;
        Rectangle previewArea;
        static readonly string[] Sample = { "下路没闪", "下鹿没闪", "下路", "下鹿", "下", "下路没", "夏路" };

        internal PanelContext(string key, EventWaitHandle stop, EventWaitHandle demo)
        {
            this.stop = stop;
            this.demo = demo;
            // Create a dispatcher target without ever showing a blank form.
            var handle = dispatcher.Handle;
            channel = new CandidatePipe(key, OnMenu, OnProgress);
            channel.Start();
            menu.Items.Add("预览候选窗", null, delegate { ShowDemo(); });
            var enabled = new ToolStripMenuItem("显示对局候选") { Checked = true, CheckOnClick = true };
            enabled.CheckedChanged += delegate {
                paused = !enabled.Checked;
                if (preview) HideAll();
                else if (paused) HideMenu();
            };
            menu.Items.Add(enabled);
            var segments = new ToolStripMenuItem("显示分段进度") { Checked = true, CheckOnClick = true };
            segments.CheckedChanged += delegate {
                showProgress = segments.Checked;
                if (!showProgress) HideProgress();
            };
            menu.Items.Add(segments);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出候选窗", null, delegate { ExitThread(); });
            tray = new NotifyIcon { Icon=icon, ContextMenuStrip=menu, Text="马头输入法 · 0.5", Visible=true };
            tray.MouseClick += delegate(object sender, MouseEventArgs args) { if (args.Button == MouseButtons.Left) ShowDemo(); };
            clock.Interval = 250;
            clock.Tick += Tick;
            clock.Start();
        }

        // Coalesce the latest state of each surface independently. For example,
        // the final menu hide and first progress update may reach the same tick.
        void OnMenu(int index, string[] rows)
        {
            lock (gate)
            {
                if (disposed) return;
                latestSelection = index; latest = rows;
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
            string[] rows;
            bool updateMenu, updateProgress;
            SegmentProgress state;
            lock (gate)
            {
                selected = latestSelection; rows = latest;
                state = latestProgress;
                updateMenu = menuChanged;
                updateProgress = progressChanged;
                queued = menuChanged = progressChanged = false;
                latest = null; latestProgress = null;
            }
            bool renderMenu = updateMenu && !paused && selected >= 0 && rows != null && rows.Length > 0;
            bool renderProgress = updateProgress && showProgress && state != null;
            // Confirmation replaces the menu. Don't wait for the subsequent
            // hide packet if these updates are dispatched on different ticks.
            if (updateProgress && state != null && state.Phase == "confirm")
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
                panel.Present(area, selected, rows);
            }
            else if (updateMenu) HideMenu();
            if (renderProgress)
            {
                progressLifetime = state.Phase == "done" ? 1500 : 60000;
                progressAge.Restart();
                progress.PresentProgress(area, Readout(state));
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

        internal static string[] Readout(SegmentProgress state)
        {
            string position = "   " + state.Index + " / " + state.Total;
            switch (state.Phase)
            {
                case "pick":
                    return new[] { "已选 " + state.Index + " 段", state.Detail,
                        "剩余   " + state.Text, "退格撤销   Esc 取消" };
                case "confirm":
                    return new[] { "待确认   " + state.Total + " 段", state.Text,
                        GameCandidateWindow.ConfirmActions, "退格撤销   Esc 取消" };
                case "sent":
                    return new[] { "已上屏" + position, "当前   " + state.Text,
                        "下一段   " + state.Detail, "回车发送   Esc 取消" };
                case "ready":
                    return new[] { "等待提取" + position, "下一段   " + state.Text,
                        "剩余   " + (state.Total - state.Index + 1) + " 段", "打开聊天后按空格   Esc 取消" };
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
            panel.Present(previewArea, 2, Sample);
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
            if (stop.WaitOne(0)) { ExitThread(); return; }
            if (demo.WaitOne(0)) { ShowDemo(); return; }
            if (preview)
            {
                if (menuAge.ElapsedMilliseconds >= 4000) HideAll();
                else if (showProgress && menuAge.ElapsedMilliseconds >= 2000 && panel.Displayed)
                {
                    panel.Dismiss();
                    progress.PresentProgress(previewArea, new[] { "预览 · 待确认", "下路｜没闪",
                        GameCandidateWindow.ConfirmActions, "退格撤销   Esc 取消" });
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
                channel.Dispose();
                tray.Visible = false;
                tray.Dispose(); menu.Dispose(); icon.Dispose(); panel.Dispose(); progress.Dispose(); dispatcher.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
