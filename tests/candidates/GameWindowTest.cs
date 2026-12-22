using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Matou;

// Standalone GUI test of this project's own form. No mouse or keyboard input.
internal static class GameWindowTest
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int X,Y,R,B; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    static Rectangle Bounds(IntPtr hwnd)
    {
        Rect r;
        if (!GetWindowRect(hwnd, out r)) throw new Exception("window unavailable");
        return Rectangle.FromLTRB(r.X,r.Y,r.R,r.B);
    }
    [DllImport("user32.dll", EntryPoint="GetWindowLongW")] static extern int GetStyle(IntPtr window,int index);
    static void Require(bool yes, string why) { if (!yes) throw new Exception(why); }
    static void RefreshWindow()
    {
        var clock = Stopwatch.StartNew();
        do { Application.DoEvents(); Thread.Sleep(12); } while (clock.ElapsedMilliseconds < 240);
    }
    [STAThread]
    static int Main()
    {
        var watchdog = new System.Threading.Timer(delegate {
            Console.Error.WriteLine("Window test exceeded its eight-second budget."); Environment.Exit(2);
        }, null, 8000, Timeout.Infinite);
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Require(PanelContext.IsMatch("League of Legends"), "game process");
            Require(!PanelContext.IsMatch("LeagueClientUx") && !PanelContext.IsMatch("Other"), "process scope");
            using (var panel = new GameCandidateWindow())
            {
                Console.WriteLine("Created display surface.");
                var area = Screen.PrimaryScreen.WorkingArea;
                var handle = panel.Handle;
                RefreshWindow();
                var first = GetForegroundWindow();
                Console.WriteLine("Displaying IME sample.");
                panel.Present(area,1,new []{"下路没闪","下鹿没闪","下路没⚡","下鹿没⚡","下路眉山","下路","狭路"});
                RefreshWindow();
                Require(panel.Displayed && IsWindowVisible(panel.Handle), "not visible");
                var bounds = Bounds(handle);
                Require(area.Contains(bounds) && bounds.Bottom <= area.Top + area.Height * 0.66,"window outside intended region");
                Console.WriteLine("PASS shown in work area " + bounds);
                const int flags = 0x08000000 | 0x20 | 0x8 | 0x80000;
                Require((GetStyle(panel.Handle, -20) & flags) == flags, "missing noactivate, transparent, topmost or layered style");
                Require(WindowFromPoint(new Point(bounds.Left+40,bounds.Top+40)) != panel.Handle, "mouse hit");
                Require(!panel.EverActivated && GetForegroundWindow() != handle, "panel activation = " + panel.EverActivated + ", foreground = " + (GetForegroundWindow() == handle));
                Require(first == GetForegroundWindow(), "another window became active during the test");
                Require((GetStyle(handle, -16) & 0x08000000) != 0, "window input not disabled");
                Require(panel.PaintCount > 0 && panel.PaintCount < 80, "unexpected redraw count: " + panel.PaintCount);
                Console.WriteLine("Paint count: " + panel.PaintCount);
                Console.WriteLine("PASS topmost, no mouse hit and no focus change");
                using (var diag = new GameCandidateWindow())
                {
                    var rows = new[] { "Enter   —", "等待 Rime 按键", "会话   —   ·   组合未知", "测试缓存   未建立" };
                    diag.PresentDiagnostic(area, rows);
                    RefreshWindow();
                    var box = Bounds(diag.Handle);
                    Require(diag.Displayed && IsWindowVisible(diag.Handle) && area.Contains(box), "diagnostic placement");
                    Require(!box.IntersectsWith(bounds), "diagnostics obscure candidates");
                    Require((GetStyle(diag.Handle, -20) & flags) == flags, "diagnostic window styles");
                    Require(WindowFromPoint(new Point(box.Left+30,box.Top+20)) != diag.Handle, "diagnostic mouse hit");
                    int previous = diag.PaintCount;
                    diag.PresentDiagnostic(area, (string[])rows.Clone());
                    RefreshWindow();
                    Require(previous > 0 && diag.PaintCount == previous, "unchanged diagnostics repainted");
                    rows[0] = "Enter   12 次";
                    rows[1] = "最近按键   小键盘回车";
                    rows[2] = "会话   123456   ·   组合中";
                    rows[3] = "测试缓存   ABC   ·   已保留";
                    diag.PresentDiagnostic(area, rows);
                    RefreshWindow();
                    Require(diag.PaintCount > previous && Bounds(diag.Handle) == box, "diagnostic refresh or layout");
                    diag.Dismiss();
                    RefreshWindow();
                    Require(!diag.Displayed && !IsWindowVisible(diag.Handle) && panel.Displayed, "independent hide");
                    Require(!diag.EverActivated && first == GetForegroundWindow(), "diagnostic stole focus");
                    Console.WriteLine("PASS independent diagnostic display, caching, refresh, hide and focus retention");
                }
                panel.Present(area,0,new[]{"一起打龙", "1起打龙", "一起打🐉"});
                RefreshWindow();
                Require(Bounds(handle).Height < bounds.Height && Bounds(handle).Location == bounds.Location, "incorrect paging");
                panel.Present(area,-1,new string[0]);
                RefreshWindow();
                Require(!panel.Displayed && !IsWindowVisible(panel.Handle) && first == GetForegroundWindow() && !panel.EverActivated,"hide");
                Console.WriteLine("PASS resize, hide and focus retention");
            }
            return 0;
        }
        catch(Exception e) { Console.Error.WriteLine(e.Message); return 1; }
        finally { watchdog.Dispose(); }
    }
}
