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
    // The display never receives keystrokes. Its only inputs are candidate
    // labels emitted by this user's Rime schema and the foreground bounds.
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
        volatile bool disposed;
        int latestSelection;
        string[] latest;
        IntPtr target;
        int targetPid;
        static readonly string[] Sample = { "下路没闪", "下鹿没闪", "下路没⚡", "下鹿没⚡", "下路眉山", "下路", "狭路" };

        internal PanelContext(string key, EventWaitHandle stop, EventWaitHandle demo)
        {
            this.stop = stop;
            this.demo = demo;
            // Create a dispatcher target without ever showing a blank form.
            var handle = dispatcher.Handle;
            channel = new CandidatePipe(key, OnMenu);
            channel.Start();
            menu.Items.Add("预览候选窗", null, delegate { ShowDemo(); });
            var enabled = new ToolStripMenuItem("显示对局候选") { Checked = true, CheckOnClick = true };
            enabled.CheckedChanged += delegate { paused = !enabled.Checked; HidePanel(); };
            menu.Items.Add(enabled);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出候选窗", null, delegate { ExitThread(); });
            tray = new NotifyIcon { Icon=icon, ContextMenuStrip=menu, Text="马头输入法 · 游戏候选窗", Visible=true };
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
            IntPtr hwnd = GetForegroundWindow();
            int pid;
            if (hwnd == IntPtr.Zero || GetWindowThreadProcessId(hwnd, out pid) == 0 || IsIconic(hwnd))
            { HidePanel(); return; }
            if (target != hwnd || pid != targetPid)
            {
                try
                {
                    using (var app = Process.GetProcessById(pid))
                        if (!IsMatch(app.ProcessName)) { HidePanel(); return; }
                }
                catch (ArgumentException) { HidePanel(); return; }
                catch (InvalidOperationException) { HidePanel(); return; }
                catch (System.ComponentModel.Win32Exception) { HidePanel(); return; }
            }
            Rect area; var origin = new Point();
            if (!GetClientRect(hwnd, out area) || !ClientToScreen(hwnd, ref origin) || GetForegroundWindow() != hwnd)
            { HidePanel(); return; }
            target = hwnd; targetPid = pid; preview = false;
            clock.Interval = 75;
            watch.Restart();
            panel.Present(new Rectangle(origin.X, origin.Y, area.Right-area.Left, area.Bottom-area.Top), selected, rows);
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
            panel.Present(Screen.FromPoint(Cursor.Position).WorkingArea, 1, Sample);
        }
        void HidePanel()
        {
            watch.Reset(); preview = false;
            target = IntPtr.Zero; targetPid = 0;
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
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                disposed = true;
                clock.Stop(); clock.Dispose();
                channel.Dispose();
                tray.Visible = false;
                tray.Dispose(); menu.Dispose(); icon.Dispose(); panel.Dispose(); dispatcher.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
