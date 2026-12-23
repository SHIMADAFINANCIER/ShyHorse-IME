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
    static CandidateMenu Plain(string spelling, params string[] choices)
    {
        var rows = Array.ConvertAll(choices, s => new CandidateRow("N", s, ""));
        return new CandidateMenu(spelling, rows);
    }

    static void PreviewMenus()
    {
        var sample = PanelContext.Sample;
        var plain = Plain("shi", "是", "时", "事", "市", "试", "十");
        var legacy = Plain("", "一", "二", "三", "四", "五", "六", "七");
        var longMenu = new CandidateMenu(new string('a', 512), new[] {
            new CandidateRow("W", new string('闪', 1536), ""),
            new CandidateRow("P", "下路", new string('a', 512)),
            new CandidateRow("S", "下🦌", "mei shan"),
            new CandidateRow("R", "下路没⚡", "")
        });
        Require(sample.Rows.Length == 6 && sample.Spelling.Length > 0 &&
                string.Concat(Array.ConvertAll(sample.Rows, r => r.Kind)) == "WPFSFS",
                "sample should contain two originals and four interleaved rewrites");
        for (int i = 0; i < sample.Rows.Length; i++)
            Require(sample.Rows[i].Tail == (i % 2 == 1 ? "mei shan" : ""), "unexpected spelling tail");
        foreach (var size in new[] { new Size(200,360), new Size(1280,720), new Size(1920,1080), new Size(3840,2160) })
        using (var panel = GameCandidateWindow.Preview(size.Width, size.Height, 0, sample))
        using (var normal = GameCandidateWindow.Preview(size.Width, size.Height, 4, plain))
        using (var old = GameCandidateWindow.Preview(size.Width, size.Height, 6, legacy))
        using (var wide = GameCandidateWindow.Preview(size.Width, size.Height, 2, longMenu))
        {
            // The seven- and six-row plain pages differ by one row; the
            // mixed six-row menu adds just a single one-third-row divider.
            int rowHeight = old.Height - normal.Height;
            Require(rowHeight > 0 && panel.Height - normal.Height == rowHeight / 3,
                    "expected only one divider for mixed rewrites and none for native input");
            int splitY = rowHeight * 5 / 4 + rowHeight / 8 + 2 * rowHeight + rowHeight / 6;
            Color split = panel.GetPixel(panel.Width / 2, splitY);
            Require(split.R > split.G && split.G > split.B, "missing gold line after two ordinary choices");
            Require(panel.GetPixel(0,0).A == 0 && panel.GetPixel(panel.Width/2, 4).A == 255, "corner cutout");
            Require(wide.Width <= Math.Max(180, size.Width * 2 / 5) && wide.Height < panel.Height,
                    "long menu overshot the display limit");
        }
        Console.WriteLine("PASS 2+4 mixed, ungrouped, previous-version and long candidate previews");
    }
    static string[] Readout(string packet)
    {
        var progress = SegmentProgress.Parse(packet);
        Require(progress != null, "rejected sample " + packet);
        return PanelContext.Readout(progress);
    }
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
            PreviewMenus();
            var stages = new[] {
                Readout("P\tpick\t1\t2\twangwei\t我是"),
                Readout("P\tpick\t2\t3\twei\t我是 ｜ 王"),
                Readout("P\tconfirm\t3\t3\t我是 ｜ 王 ｜ 伟\t我是王伟"),
                Readout("P\tsent\t1\t3\t我是\t王"),
                Readout("P\tready\t2\t3\t王\t"),
                Readout("P\tdone\t3\t3\t伟\t")
            };
            Require(stages[0][0] == "已选 1 段" && stages[0][1] == "我是" && stages[0][2].Contains("wangwei"),
                    "selection does not show the selected prefix and remainder");
            Require(stages[2][1] == "我是 ｜ 王 ｜ 伟" && stages[2][2].Contains("Enter 整句") &&
                    stages[2][2].Contains("Tab 分段") && stages[2][3].Contains("退格") && stages[2][3].Contains("Esc"),
                    "confirmation instructions");
            Require(SegmentProgress.Parse("P\tpreview\t1\t2\t旧版\t") == null &&
                    SegmentProgress.Parse("P\tconfirm\t1\t3\t不完整\t") == null &&
                    SegmentProgress.Parse("P\tpick\t32\t33\t超长\t内容") == null, "invalid packet accepted");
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
                panel.Present(area,2,PanelContext.Sample);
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
                int painted = panel.PaintCount;
                var sample = PanelContext.Sample;
                var copy = Array.ConvertAll(sample.Rows, r => new CandidateRow(r.Kind, r.Text, r.Tail));
                panel.Present(area,2,new CandidateMenu(sample.Spelling, copy));
                RefreshWindow();
                Require(panel.PaintCount == painted, "identical menu was repainted");
                copy[3] = new CandidateRow("S", copy[3].Text, "mei");
                panel.Present(area,2,new CandidateMenu(sample.Spelling, copy));
                RefreshWindow();
                Require(panel.PaintCount > painted, "remaining spelling update was ignored");
                painted = panel.PaintCount;
                panel.Present(area,2,new CandidateMenu("xia lu mei", copy));
                RefreshWindow();
                Require(panel.PaintCount > painted, "header spelling update was ignored");
                using (var progress = new GameCandidateWindow())
                {
                    Require(!progress.Displayed, "ordinary candidates should be shown alone");
                    panel.Present(area,0,Plain("wang wei", "王伟", "王维", "王", "往"));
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
                    panel.Dismiss();
                    progress.PresentProgress(area, stages[2]);
                    RefreshWindow();
                    Require(!panel.Displayed && progress.Displayed && Bounds(progress.Handle) == box, "confirmation replaces menu");
                    Require(!progress.EverActivated && first == GetForegroundWindow(), "progress panel stole focus");
                    Console.WriteLine("PASS independent progress display, caching, refresh, hide and focus retention");
                }
                panel.Present(area,0,Plain("yi qi da long", "一起打龙", "1起打龙", "一起打🐉"));
                RefreshWindow();
                Require(Bounds(handle).Height < bounds.Height && Bounds(handle).Location == bounds.Location, "incorrect paging");
                panel.Present(area,-1,null);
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
