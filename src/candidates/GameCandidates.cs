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
    // No keyboard hook. The IME supplies menu snapshots and coarse diagnostic
    // categories; the tray utility only checks foreground identity and bounds.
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
        readonly GameCandidateWindow diagnostic = new GameCandidateWindow();
        readonly Control dispatcher = new Control();
        readonly CandidatePipe channel;
        readonly NotifyIcon tray;
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly Icon icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer();
        readonly EventWaitHandle stop, demo;
        readonly object gate = new object();
        readonly Stopwatch watch = new Stopwatch();
        bool queued, preview, paused;
        bool showDiagnostic = true, gameActive;
        volatile DiagnosticSample latestSample;
        IntPtr checkedWindow;
        int checkedPid;
        volatile bool disposed;
        int latestSelection;
        string[] latest;
        IntPtr target;
        static readonly string[] Sample = { "下路没闪", "下鹿没闪", "下路没⚡", "下鹿没⚡", "下路眉山", "下路", "狭路" };

        internal PanelContext(string key, EventWaitHandle stop, EventWaitHandle demo)
        {
            this.stop = stop;
            this.demo = demo;
            // Create a dispatcher target without ever showing a blank form.
            var handle = dispatcher.Handle;
            channel = new CandidatePipe(key, OnMenu, OnDiagnostic);
            channel.Start();
            menu.Items.Add("预览候选窗", null, delegate { ShowDemo(); });
            var enabled = new ToolStripMenuItem("显示对局候选") { Checked = true, CheckOnClick = true };
            enabled.CheckedChanged += delegate { paused = !enabled.Checked; HidePanel(); };
            menu.Items.Add(enabled);
            var diagnostics = new ToolStripMenuItem("显示对局诊断  0.3.1") { Checked = true, CheckOnClick = true };
            diagnostics.CheckedChanged += delegate {
                showDiagnostic = diagnostics.Checked;
                if (!showDiagnostic) diagnostic.Dismiss();
            };
            menu.Items.Add(diagnostics);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出候选窗", null, delegate { ExitThread(); });
            tray = new NotifyIcon { Icon=icon, ContextMenuStrip=menu, Text="马头输入法 · 0.3.1 诊断版", Visible=true };
            tray.MouseClick += delegate(object sender, MouseEventArgs args) { if (args.Button == MouseButtons.Left) ShowDemo(); };
            clock.Interval = 250;
            clock.Tick += Tick;
            clock.Start();
        }

        // Never let a slow screen backlog old strings. Queue one callback
        // and replace its payload when several updates arrive in a burst.
        void OnMenu(int index, string[] rows)
        {
            if (disposed) return;
            lock (gate)
            {
                latestSelection = index; latest = rows;
                if (queued) return;
                queued = true;
            }
            try { dispatcher.BeginInvoke(new Action(DisplayLatest)); }
            catch (InvalidOperationException) { }
        }

        void DisplayLatest()
        {
            if (disposed) return;
            int selected;
            string[] rows;
            lock (gate)
            {
                selected = latestSelection; rows = latest;
                queued = false; latest = null;
            }
            if (selected < 0 || rows == null || paused) { if (!preview) HidePanel(); return; }
            Rectangle area;
            if (!TryGameBounds(out area)) { HidePanel(); return; }
            target = checkedWindow; preview = false;
            clock.Interval = 75;
            watch.Restart();
            panel.Present(area, selected, rows);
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

        void OnDiagnostic(DiagnosticSample sample)
        {
            latestSample = sample;
        }

        static readonly Dictionary<string,string> KeyNames = new Dictionary<string,string> {
            {"enter","Enter"}, {"keypad","小键盘回车"}, {"letter","字母"}, {"digit","数字"},
            {"escape","Esc"}, {"space","空格"}, {"backspace","退格"}, {"other","其他"}
        };
        internal static string[] Readout(DiagnosticSample sample)
        {
            if (sample == null) return new[] {
                "Enter   —", "等待 Rime 按键", "会话   —   ·   组合未知", "测试缓存   未建立"
            };
            return new[] {
                "Enter   " + sample.EnterCount + " 次",
                "最近按键   " + KeyNames[sample.Key],
                "会话   " + sample.Session + (sample.Composing ? "   ·   组合中" : "   ·   未组合"),
                "测试缓存   ABC   ·   " + (sample.Retained ? "已保留" : "新建")
            };
        }

        internal static bool IsMatch(string processName)
        {
            return string.Equals(processName, "League of Legends", StringComparison.OrdinalIgnoreCase);
        }
        void ShowDemo()
        {
            if (disposed) return;
            target = IntPtr.Zero; preview = true;
            watch.Restart();
            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            panel.Present(area, 1, Sample);
            if (showDiagnostic)
                diagnostic.PresentDiagnostic(area, new[] { "Enter   —    预览", "仅演示位置", "请进入游戏对局", "正式计数从按键开始" });
        }
        void HidePanel()
        {
            if (preview) diagnostic.Dismiss();
            watch.Reset(); preview = false;
            target = IntPtr.Zero;
            if (panel.Displayed) panel.Dismiss();
            if (clock.Interval != 250) clock.Interval = 250;
        }
        void Tick(object sender, EventArgs args)
        {
            if (stop.WaitOne(0)) { ExitThread(); return; }
            if (demo.WaitOne(0)) { ShowDemo(); return; }
            if (preview) { if (watch.ElapsedMilliseconds > 4000) HidePanel(); return; }
            if (target != IntPtr.Zero && (GetForegroundWindow() != target || IsIconic(target) ||
                watch.ElapsedMilliseconds > 30000)) HidePanel();
            // The panel must also be visible when an opening Enter never reaches Rime.
            if (!showDiagnostic) return;
            Rectangle bounds;
            if (!TryGameBounds(out bounds))
            {
                if (diagnostic.Displayed) diagnostic.Dismiss();
                latestSample = null;
                return;
            }
            diagnostic.PresentDiagnostic(bounds, Readout(latestSample));
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                disposed = true;
                clock.Stop(); clock.Dispose();
                channel.Dispose();
                tray.Visible = false;
                tray.Dispose(); menu.Dispose(); icon.Dispose(); panel.Dispose(); diagnostic.Dispose(); dispatcher.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
