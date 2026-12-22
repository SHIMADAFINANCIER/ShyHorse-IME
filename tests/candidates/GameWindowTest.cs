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
            var stages = new[] {
                new[] { "可分 3 段", "下路 ｜ 没闪 ｜ 了", "按 8 或 Tab 逐段选择", "数字 1–7 照常选整句" },
                new[] { "逐段选词   2 / 3", "当前    没闪", "已选    下鹿", "数字选词   空格原文   Esc 取消" },
                new[] { "已上屏   1 / 3", "当前    下鹿", "下一段   没闪", "回车发送   Esc 取消" },
                new[] { "等待提取   2 / 3", "下一段   没闪", "剩余   2 段", "打开聊天后按空格   Esc 取消" },
                new[] { "已完成   3 / 3", "当前    了", "剩余   0 段", "回车发送" },
                new[] { "已超时", "分段任务已清空", "", "重新输入拼音" }
            };
            foreach (var screen in new[] { new Size(1280, 720), new Size(1920, 1080) })
            {
                Size firstSize = Size.Empty;
                foreach (var stage in stages)
                using (var image = GameCandidateWindow.PreviewProgress(screen.Width, screen.Height, stage))
                {
                    if (firstSize.IsEmpty) firstSize = image.Size;
                    Require(image.Size == firstSize && image.Width >= 240 && image.Height >= 96 &&
                            image.Height < screen.Height / 4, "unexpected progress panel size");
                }
            }
            Console.WriteLine("PASS stable progress layout across six states at 720p and 1080p");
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
                using (var progress = new GameCandidateWindow())
                {
                    progress.PresentProgress(area, stages[0]);
                    RefreshWindow();
                    var box = Bounds(progress.Handle);
                    Require(progress.Displayed && IsWindowVisible(progress.Handle) && area.Contains(box), "progress placement");
                    Require(!box.IntersectsWith(bounds), "progress panel obscures candidates");
                    Require((GetStyle(progress.Handle, -20) & flags) == flags, "progress window styles");
                    Require(WindowFromPoint(new Point(box.Left+30,box.Top+20)) != progress.Handle, "progress mouse hit");
                    int previous = progress.PaintCount;
                    progress.PresentProgress(area, (string[])stages[0].Clone());
                    RefreshWindow();
                    Require(previous > 0 && progress.PaintCount == previous, "unchanged progress repainted");
                    progress.PresentProgress(area, stages[1]);
                    RefreshWindow();
                    Require(progress.PaintCount > previous && Bounds(progress.Handle) == box, "progress refresh or layout");
                    progress.PresentProgress(area, new string[0]);
                    RefreshWindow();
                    Require(!progress.Displayed && !IsWindowVisible(progress.Handle) && panel.Displayed, "independent hide");
                    Require(!progress.EverActivated && first == GetForegroundWindow(), "progress panel stole focus");
                    Console.WriteLine("PASS independent progress display, caching, refresh, hide and focus retention");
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
