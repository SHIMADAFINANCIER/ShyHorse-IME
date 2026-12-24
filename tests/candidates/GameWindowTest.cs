using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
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
        var plain = Plain("shi", "是", "时", "事", "市", "试", "十");
        var legacy = Plain("", "一", "二", "三", "四", "五", "六", "七");
        var longMenu = new CandidateMenu(new string('a', 512), new[] {
            new CandidateRow("W", new string('家', 1536), ""),
            new CandidateRow("P", "你家", new string('a', 512)),
            new CandidateRow("S", "你+", "li ren shen ti jian kang"),
            new CandidateRow("R", "你+里人身体健康", "")
        });
        Require(CandidateOptions.Parse("{}").NormalCount == 2 && PanelContext.Sample.Rows[2].Kind == "F",
            "the old profile must keep the default two normal choices");
        foreach (var size in new[] { new Size(200,360), new Size(1280,720), new Size(1920,1080), new Size(3840,2160) })
        using (var normal = GameCandidateWindow.Preview(size.Width, size.Height, 4, plain))
        using (var old = GameCandidateWindow.Preview(size.Width, size.Height, 6, legacy))
        using (var wide = GameCandidateWindow.Preview(size.Width, size.Height, 2, longMenu))
        {
            // The seven- and six-row plain pages differ by one row.
            int rowHeight = old.Height - normal.Height;
            Require(rowHeight > 0, "legacy page size");
            Require(wide.Width <= Math.Max(180, size.Width * 2 / 5) && wide.Height < normal.Height,
                    "long menu overshot the display limit");
            for (int n = 1; n <= 6; ++n)
            {
                var options = CandidateOptions.Parse("{\"normalCount\":" + n + "}");
                var sample = PanelContext.SampleFor(options.NormalCount, options.CanAutoSegment);
                Require(sample.Rows.Length == 6 && sample.Spelling == "ni jia li ren shen ti jian kang" &&
                    sample.Rows[0].Text == "你家里人身体健康", "wrong sample");
                for (int i = 1; i < sample.Rows.Length; ++i)
                {
                    var row = sample.Rows[i];
                    Require(i == n ? row.Kind == "F" && row.Text == "你+里人身体健康" && row.Tail == "" :
                        (row.Kind == "P" || row.Kind == "N") && row.Tail != "" && sample.Spelling.EndsWith(row.Tail),
                        "incorrect rewrite or fallback at normalCount=" + n + ", index=" + i);
                }
                using (var panel = GameCandidateWindow.Preview(size.Width, size.Height, n - 1, sample, options))
                {
                    Require(panel.Height - normal.Height == (n == 6 ? 0 : rowHeight / 3 + rowHeight * 3),
                        "expected a divider and three preview rows only when rewrites exist");
                    using (var manual = GameCandidateWindow.Preview(size.Width, size.Height, n - 1,
                        PanelContext.SampleFor(n, false), options))
                        Require(manual.Height - normal.Height == (n == 6 ? 0 : rowHeight / 3),
                            "manual menu must retain its original height");
                    if (n < 6)
                    {
                        int splitY = rowHeight * 5 / 4 + rowHeight / 8 + n * rowHeight + rowHeight / 6;
                        Color split = panel.GetPixel(panel.Width / 2, splitY);
                        Require(split.R > split.G && split.G > split.B, "wrong gold line at normalCount=" + n);
                    }
                    Require(panel.GetPixel(0,0).A == 0 && panel.GetPixel(panel.Width/2, 4).A == 255, "corner cutout");
                    Require(panel.Width <= size.Width, "sample exceeds game width");
                }
            }
        }
        Console.WriteLine("PASS normal slots 1-6, single recommended rewrite, fallback rows, divider, legacy and long pages");
    }
    static string[] Readout(string packet)
    {
        var progress = SegmentProgress.Parse(packet);
        Require(progress != null, "rejected sample " + packet);
        return PanelContext.Readout(progress);
    }
    static void Automatic()
    {
        Require(CandidateOptions.Parse("{}").CanAutoSegment &&
                !CandidateOptions.Parse(@"{""autoSegment"":false}").CanAutoSegment &&
                !CandidateOptions.Parse(@"{""normalCount"":6}").CanAutoSegment,
                "incorrect automatic default, disabled override or 6+0");
        var config = new CandidateOptions();
        config.Keys[3] = CandidateOptions.SpaceKey;
        Require(!config.CanAutoSegment, "automatic preview cannot take the undo binding");
        config.Keys[3] = "退格";
        config.Keys[4] = CandidateOptions.SpaceKey;
        Require(!config.CanAutoSegment, "automatic preview cannot take the cancel binding");
        int index;
        const string packet = "A\t0\tni jia\t2\t你｜+\t1\tW\t你家\t\tF\t你+\t";
        var page = CandidateMenu.Parse(packet, out index);
        Require(page != null && index == 0 && page.AutoCount == 2 && page.AutoPreview == "你｜+" &&
            page.AllowOriginal && page.Rows.Length == 2 && page.Rows[1].Kind == "F", "automatic menu metadata");
        foreach (var invalid in new [] { packet.Replace("\t2\t", "\t49\t"), packet.Replace("\t2\t","\t0\t"),
            packet.Replace("你｜+", ""), packet.Replace("你｜+", new string('字',1537)),
            packet.Replace("\t1\tW", "\t2\tW"), packet.Replace("你｜+", "你\r+"), "A\t0\tx\t1\t+" })
            Require(CandidateMenu.Parse(invalid, out index) == null && index == -1, "invalid automatic packet");
        var manual = CandidateMenu.Parse("V\t1\tni jia\tW\t你家\t\tF\t你+\t", out index);
        Require(manual != null && index == 1 && manual.AutoCount == 0 && !manual.AllowOriginal &&
            manual.AutoPreview == "", "manual selection retained automatic metadata");
        var single = CandidateMenu.Parse("A\t0\tjia\t1\t+\t0\tW\t家\t\tF\t+\t", out index);
        Require(single != null && single.AutoCount == 1 && !single.AllowOriginal, "single automatic replacement");
        var wide = new CandidateMenu("jia", page.Rows, 48, new string('字', 1536), false);
        using (var original = GameCandidateWindow.Preview(1920, 1080, 0, manual))
        using (var automatic = GameCandidateWindow.Preview(1920, 1080, 0, page))
        using (var one = GameCandidateWindow.Preview(1920, 1080, 0, single))
        using (var longPreview = GameCandidateWindow.Preview(1920, 1080, 0, wide))
        using (var png = new MemoryStream(CandidatePreview.Render(page.Spelling,
            new[]{"你家","你+"}, new[]{"正常整句","整句替写"}, 0, 2, "你｜+", true)))
        using (var browser = Image.FromStream(png))
        {
            Require(automatic.Height == original.Height + 84 && one.Height == automatic.Height &&
                browser.Size == automatic.Size, "WebView hit areas or automatic menu height");
            Require(longPreview.Width <= 17 * 28 && longPreview.Height == automatic.Height, "preview text overflow");
        }
        var state = SegmentProgress.Parse("P\tautoConfirm\t2\t2\t你｜+\t你+");
        Require(state != null && state.IsConfirmation && SegmentProgress.Parse("P\tautoConfirm\t1\t2\t你\t") == null,
            "autoConfirm must follow confirmation rules");
        var lines = PanelContext.Readout(state);
        Require(lines[2].Contains("空格 填入首段") && lines[2].Contains("Enter 整句"), "wrong autoConfirm hint");
        Console.WriteLine("PASS automatic/disabled modes, single and mixed previews, original choice and confirmation");
    }
    static void Layout(Size screen)
    {
        var area = new Rectangle(-screen.Width + 57, -28, screen.Width, screen.Height);
        var config = new CandidateOptions();
        using (var menu = GameCandidateWindow.Preview(screen.Width, screen.Height, 0, PanelContext.Sample))
        using (var info = GameCandidateWindow.PreviewProgress(screen.Width, screen.Height, Readout("P\tpick\t1\t2\txia\t下")))
        using (var shortPage = GameCandidateWindow.Preview(screen.Width, screen.Height, 0, Plain("xia", "下")))
        {
            int h = info.Height / 6;
            foreach (int x in new[] { 0, 3, 50, 97, 100 })
            for (int y = 0; y <= 100; ++y)
            {
                config.X = x;
                config.Y = y;
                var panel = GameCandidateWindow.Place(area, menu.Size, h, false, config);
                var progress = GameCandidateWindow.Place(area, info.Size, h, true, config);
                var shortBox = GameCandidateWindow.Place(area, shortPage.Size, h, false, config);
                Require(area.Contains(panel) && area.Contains(progress) && !panel.IntersectsWith(progress),
                    "invalid configured position " + panel + " / " + progress + " inside " + area);
                Require(shortBox.Top == panel.Top, "selection jumped after page shrank");
                if (x == 0) Require(panel.Left == area.Left, "left anchor");
                if (x == 100) Require(panel.Right == area.Right, "right anchor");
                if (y == 0) Require(panel.Top == area.Top, "top anchor");
                if (y == 100) Require(panel.Bottom == area.Bottom, "bottom anchor");
            }
        }
    }

    static void Settings()
    {
        var config = CandidateOptions.Parse(@"{""general"":[false,true,false,false],""anchor"":{""x"":89,""y"":7},
          ""keys"":[""Enter"",""Ctrl+Space"",""F9"",""F7"",""Shift+Escape"",""F8""]}");
        Require(config.X == 89 && config.Y == 7 && !config.General[0] && config.General[1] &&
            !config.General[2] && !config.General[3], "saved options");
        Require(config.Keys[1] == "Ctrl+空格" && config.Keys[4] == "Shift+Esc", "localized key labels");
        string confirm = "P\tconfirm\t4\t4\t你｜+｜里人｜身体健康\t你+里人身体健康";
        var lines = PanelContext.Readout(SegmentProgress.Parse(confirm), config);
        Require(lines[2].Contains("F9 分段") && lines[3].Contains("F7撤销") && lines[3].Contains("Shift+Esc"),
            "configured confirm keys");
        Require(PanelContext.Readout(SegmentProgress.Parse("P\tready\t2\t4\t+\t"), config)[3].Contains("F8"),
            "configured next key");
        Require(PanelContext.Readout(SegmentProgress.Parse("P\tpick\t3\t4\tshen ti jian kang\t你｜+｜里人"), config)[2] == "",
            "hide remaining spelling in progress");
        string[] texts = { "你家里人身体健康", "你+里人身体健康" }, labels = { "正常整句", "整句替写" };
        var expected = CandidatePreview.Render(PanelContext.Sample.Spelling, texts, labels, 1);
        var classic = CandidatePreview.RenderProgress(confirm);
        CandidatePreview.Options = config;
        try
        {
            var actual = CandidatePreview.Render(PanelContext.Sample.Spelling, texts, labels, 1);
            var progress = CandidatePreview.RenderProgress(confirm);
            Require(Convert.ToBase64String(expected) != Convert.ToBase64String(actual), "rewrite highlighting unchanged");
            Require(Convert.ToBase64String(classic) != Convert.ToBase64String(progress), "progress key labels unchanged");
            using (var stream = new MemoryStream(actual))
            using (var image = Image.FromStream(stream))
            using (var source = GameCandidateWindow.Preview(1920, 1080, 1, new CandidateMenu(PanelContext.Sample.Spelling, new[] {
                new CandidateRow("W", texts[0], ""), new CandidateRow("F", texts[1], "")
            }), config))
                Require(image.RawFormat.Guid == System.Drawing.Imaging.ImageFormat.Png.Guid &&
                    image.Size == source.Size, "settings PNG was not rendered by the native preview");
            for (int count = 1; count <= 6; ++count)
            {
                config.NormalCount = count;
                using (var bitmap = GameCandidateWindow.Preview(1920, 1080, 0, PanelContext.SampleFor(count, config.CanAutoSegment), config))
                using (var stream = new MemoryStream())
                {
                    bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                    Require(Convert.ToBase64String(CandidatePreview.RenderSample()) == Convert.ToBase64String(stream.ToArray()),
                        "position preview ignored the saved quota");
                }
            }
        }
        finally { CandidatePreview.Options = new CandidateOptions(); }
        foreach (var screen in new[] { new Size(200,360), new Size(640,360), new Size(1280,720),
            new Size(1920,1080), new Size(3440,1440), new Size(3840,2160) }) Layout(screen);
        Console.WriteLine("PASS custom keys, preview images and two independent panels at percentage anchors");
    }

    static void TrayCommands()
    {
        int editor = 0, guide = 0;
        using (var menu = new ContextMenuStrip())
        {
            PanelContext.AddSettingsCommands(menu, delegate { ++editor; }, delegate { ++guide; });
            Require(menu.Items[0].Name == "settings" && menu.Items[1].Name == "tutorial" &&
                menu.Items[1].Text == "新手教程", "tutorial must follow Settings in the tray");
            menu.Items["tutorial"].PerformClick();
            Require(editor == 0 && guide == 1, "tutorial opens the regular editor");
            menu.Items["settings"].PerformClick();
            Require(editor == 1 && guide == 1, "Settings opens the tutorial");
        }
        Console.WriteLine("PASS independent tray commands for Settings and Tutorial");
    }

    static void TraySwitches()
    {
        string dir = Path.Combine(Path.GetTempPath(), "MatouWindowTest-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        try
        {
            store.Initialize(false);
            var json = new System.Web.Script.Serialization.JavaScriptSerializer();
            var profile = json.Deserialize<System.Collections.Generic.Dictionary<string,object>>(store.Load());
            profile["normalCount"] = 5;
            store.Save(json.Serialize(profile));
            string before = store.Load();
            CandidateOptions.SaveSwitch(store, 0, false);
            CandidateOptions.SaveSwitch(store, 1, false);
            var config = CandidateOptions.Parse(store.Load());
            Require(!config.General[0] && !config.General[1] && config.General[2] && config.General[3] && config.NormalCount == 5,
                "tray toggles not persisted");
            CandidateOptions.SaveSwitch(store, 0, true);
            CandidateOptions.SaveSwitch(store, 1, true);
            Require(store.Load() == before, "tray toggles changed another setting");
        }
        finally
        {
            store.Remove();
            if (Directory.Exists(dir)) Directory.Delete(dir);
        }
        Console.WriteLine("PASS tray switches round-trip in an isolated Rime directory");
    }
    static void RefreshWindow()
    {
        var clock = Stopwatch.StartNew();
        do { Application.DoEvents(); Thread.Sleep(12); } while (clock.ElapsedMilliseconds < 240);
    }
    [STAThread]
    static int Main(string[] args)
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
            Automatic();
            Settings();
            TrayCommands();
            TraySwitches();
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
                    SegmentProgress.Parse("P\tpick\t48\t49\t超长\t内容") == null, "invalid packet accepted");
            Require(SegmentProgress.Parse("P\tpick\t47\t48\t最后\t内容") != null, "48-segment packet rejected");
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
            if (args.Length == 1 && args[0] == "--offscreen") return 0;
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
                panel.Present(area,2,new CandidateMenu(sample.Spelling, copy, sample.AutoCount, sample.AutoPreview, sample.AllowOriginal));
                RefreshWindow();
                Require(panel.PaintCount == painted, "identical menu was repainted");
                panel.Present(area,2,new CandidateMenu(sample.Spelling, copy));
                RefreshWindow();
                Require(panel.PaintCount > painted && Bounds(handle).Height < bounds.Height, "stale automatic preview");
                painted = panel.PaintCount;
                copy[3] = new CandidateRow(copy[3].Kind, copy[3].Text, "jia");
                panel.Present(area,2,new CandidateMenu(sample.Spelling, copy));
                RefreshWindow();
                Require(panel.PaintCount > painted, "remaining spelling update was ignored");
                painted = panel.PaintCount;
                panel.Present(area,2,new CandidateMenu("ni jia li ren", copy));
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
                panel.Present(area,0,Plain("jian kang", "健康", "建康", "建"));
                RefreshWindow();
                var resized = Bounds(handle);
                // A long header makes the first page wider. The horizontal
                // anchor is a fraction of the travel left after each resize.
                Require(resized.Height < bounds.Height && resized.Top == bounds.Top &&
                    resized.Left == area.Left + (area.Width - resized.Width) * panel.Options.X / 100, "incorrect paging");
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
