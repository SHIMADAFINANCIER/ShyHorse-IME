using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Matou
{
    // Browser previews use the same bitmaps as the native popup, without
    // creating any window, opening a pipe or sending input to the game.
    internal static class CandidatePreview
    {
        internal static CandidateOptions Options = new CandidateOptions();

        static string Kind(string label)
        {
            switch (label)
            {
                case "W": case "正常整句": case "正常输入": return "W";
                case "P": case "正常短词": return "P";
                case "F": case "整句替写": return "F";
                case "S": case "分段替写": return "S";
                case "R": case "余段替写": return "R";
                default: return "N";
            }
        }

        static byte[] Encode(Bitmap image)
        {
            using (image)
            using (var stream = new MemoryStream())
            {
                image.Save(stream, ImageFormat.Png);
                return stream.ToArray();
            }
        }

        internal static byte[] Render(string raw, string[] texts, string[] labels, int selected,
            int autoCount = 0, string autoPreview = "", bool allowOriginal = false)
        {
            var rows = new CandidateRow[texts.Length];
            for (int i = 0; i < rows.Length; ++i) rows[i] = new CandidateRow(Kind(labels[i]), texts[i], "");
            var page = new CandidateMenu(raw, rows, autoCount, autoPreview, allowOriginal);
            return Encode(GameCandidateWindow.Preview(1920, 1080, selected, page, Options));
        }

        internal static byte[] RenderSample()
        {
            return Encode(GameCandidateWindow.Preview(1920, 1080, 0,
                PanelContext.SampleFor(Options.NormalCount, Options.CanAutoSegment), Options));
        }

        internal static byte[] RenderProgress(string packet)
        {
            var state = SegmentProgress.Parse(packet);
            if (state == null) throw new InvalidDataException("无效的分段预览。");
            return Encode(GameCandidateWindow.PreviewProgress(1920, 1080, PanelContext.Readout(state, Options), Options));
        }
    }

    // Bare, nonactivating popup: never invoke Form.Show, set the active window,
    // or route the game's keyboard through a Forms focus manager.
    internal sealed class GameCandidateWindow : NativeWindow, IDisposable
    {
        private const int NoActivate = 0x08000000, ToolWindow = 0x80;
        private const int Transparent = 0x20, Layered = 0x80000;
        // Six rows in 0.6. Legacy plain-text packets may contain seven.
        private const int LegacyLimit = 7;
        private static readonly Color Gold = Color.FromArgb(227, 194, 127);
        private static readonly Color Rule = Color.FromArgb(169, 134, 70);
        private static readonly Color Changed = Color.FromArgb(255, 210, 122);
        private static readonly Color Paper = Color.FromArgb(238, 232, 215);
        private static readonly Color Muted = Color.FromArgb(187, 197, 194);
        private static readonly Color Cyan = Color.FromArgb(8, 200, 203);
        internal CandidateOptions Options = new CandidateOptions();
        private CandidateOptions lastOptions;
        private Bitmap frame;
        private CandidateMenu lastMenu;
        private string[] lastProgress;
        private Rectangle lastBounds;
        private int lastIndex, lastHeight;
        internal bool Displayed { get; private set; }
        internal bool EverActivated { get; private set; }
        internal int PaintCount { get; private set; }

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")]
        private static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte opacity, uint flags);
        [DllImport("user32.dll")]
        private static extern bool InvalidateRect(IntPtr window, IntPtr rect, bool erase);
        [StructLayout(LayoutKind.Sequential, Size=72)]
        private struct PaintStruct { public IntPtr Hdc; }
        [DllImport("user32.dll")]
        private static extern IntPtr BeginPaint(IntPtr window, out PaintStruct paint);
        [DllImport("user32.dll")]
        private static extern bool EndPaint(IntPtr window, ref PaintStruct paint);
        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr window, IntPtr rgn, bool redraw);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);

        internal GameCandidateWindow()
        {
            CreateHandle(new CreateParams {
                Caption = "马头输入法 · 游戏候选",
                Style = unchecked((int)0x88000000), // WS_POPUP | WS_DISABLED
                ExStyle = NoActivate | ToolWindow | Transparent | Layered | 8, // TOPMOST
                Width = 1, Height = 1
            });
            SetLayeredWindowAttributes(Handle, 0, 255, 2);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084) { m.Result = new IntPtr(-1); return; } // HTTRANSPARENT
            if (m.Msg == 0x0021) { m.Result = new IntPtr(3); return; }  // MA_NOACTIVATE
            if (m.Msg == 0x0014) { m.Result = new IntPtr(1); return; }  // WM_ERASEBKGND
            if (m.Msg == 0x0006 && (m.WParam.ToInt64() & 0xffff) != 0) EverActivated = true;
            if (m.Msg == 0x000F)
            {
                PaintStruct paint;
                IntPtr hdc = BeginPaint(m.HWnd, out paint);
                try
                {
                    if (frame != null && hdc != IntPtr.Zero)
                    {
                        using (var graphics = Graphics.FromHdc(hdc)) graphics.DrawImageUnscaled(frame, 0, 0);
                        PaintCount++;
                    }
                }
                finally { EndPaint(m.HWnd, ref paint); }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        private void Forget()
        {
            lastMenu = null;
            lastProgress = null;
            if (frame != null) { frame.Dispose(); frame = null; }
        }
        public void Dispose()
        {
            Forget();
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
        internal void Dismiss()
        {
            if (Displayed && Handle != IntPtr.Zero)
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0080 | 0x0010 | 0x0007);
            Displayed = false;
            Forget();
        }
        // Allow a six-row menu, three-line automatic preview and progress panel.
        private static int RowHeight(int width, int height, float dpi)
        {
            double cap = Math.Max(24, Math.Min(58, 34 + (height - 1440) / 64.0));
            return Math.Max(18, Math.Min(Math.Min(width / 9, height / 18),
                (int)Math.Round(Math.Min(cap, Math.Max(height / 44.0, 28 * dpi / 96.0)))));
        }

        private bool Unchanged(CandidateMenu menu, string[] progress)
        {
            if (progress != null)
            {
                if (lastProgress == null) return false;
                for (int i = 0; i < progress.Length; i++)
                    if (lastProgress[i] != progress[i]) return false;
                return true;
            }
            if (lastMenu == null || lastMenu.Spelling != menu.Spelling ||
                lastMenu.AutoCount != menu.AutoCount || lastMenu.AutoPreview != menu.AutoPreview ||
                lastMenu.AllowOriginal != menu.AllowOriginal ||
                lastMenu.Rows.Length != menu.Rows.Length) return false;
            for (int i = 0; i < menu.Rows.Length; i++)
            {
                CandidateRow a = lastMenu.Rows[i], b = menu.Rows[i];
                if (a.Text != b.Text || a.Kind != b.Kind || a.Tail != b.Tail) return false;
            }
            return true;
        }

        internal void Present(Rectangle gameBounds, int selected, CandidateMenu menu)
        {
            PresentCore(gameBounds, selected, menu, null);
        }

        internal void PresentProgress(Rectangle gameBounds, string[] rows)
        {
            PresentCore(gameBounds, -2, null, rows);
        }

        private void PresentCore(Rectangle gameBounds, int selected, CandidateMenu menu, string[] progress)
        {
            if (Handle == IntPtr.Zero) return;
            if (gameBounds.Width < 200 || gameBounds.Height < 360 ||
                (progress != null ? progress.Length != 4 :
                    menu == null || menu.Rows.Length == 0 || menu.Rows.Length > LegacyLimit))
            {
                Dismiss();
                return;
            }
            int h;
            using (var g = Graphics.FromHwnd(Handle)) h = RowHeight(gameBounds.Width, gameBounds.Height, g.DpiY);
            if (frame != null && Options == lastOptions && lastBounds == gameBounds && selected == lastIndex &&
                h == lastHeight && Unchanged(menu, progress)) return;
            Bitmap next = progress != null ? RenderProgress(gameBounds.Width, h, progress, Options)
                                           : Render(gameBounds.Width, h, selected, menu, Options);
            Forget();
            frame = next;
            if (menu != null) lastMenu = new CandidateMenu(menu.Spelling, (CandidateRow[])menu.Rows.Clone(),
                menu.AutoCount, menu.AutoPreview, menu.AllowOriginal);
            if (progress != null) lastProgress = (string[])progress.Clone();
            lastIndex = selected;
            lastBounds = gameBounds;
            lastHeight = h;
            lastOptions = Options;
            var target = Place(gameBounds, frame.Size, h, progress != null, Options);
            using (var shape = Corners(0, target.Width, target.Height, h))
            using (var mask = new Region(shape))
            using (var dc = Graphics.FromHwnd(Handle))
            {
                IntPtr region = mask.GetHrgn(dc);
                if (SetWindowRgn(Handle, region, false) == 0) DeleteObject(region);
            }
            Displayed = SetWindowPos(Handle, new IntPtr(-1), target.X, target.Y, target.Width, target.Height,
                0x0010 | 0x0040 | 0x0200); // NOACTIVATE | SHOWWINDOW | NOOWNERZORDER
            if (Displayed) InvalidateRect(Handle, IntPtr.Zero, false);
            else Forget();
        }

        // Percentages describe travel within the game client, not the desktop.
        // Reserve a six-row menu even as typing narrows the current page. The
        // progress and candidate windows can be notified in either order.
        internal static Rectangle Place(Rectangle bounds, Size image, int h, bool progress, CandidateOptions options)
        {
            int gap = h / 3;
            int fullHeight = h * 5 / 4 + 2 * (h / 8) + 6 * h + gap;
            // Keep the top stable when a match appears or a manual choice hides it.
            if (options.CanAutoSegment) fullHeight += 3 * h;
            int x = (bounds.Width - image.Width) * options.X / 100;
            int y = (bounds.Height - fullHeight) * options.Y / 100;
            int above = 6 * h + gap;
            // Leave room for a possible seventh row from an older IME session.
            int below = y + fullHeight + (options.CanAutoSegment ? 0 : h) + gap;
            if (y < above && below + 6 * h > bounds.Height) y = above;
            if (progress) y = y >= above ? y - above : below;
            y = Math.Max(0, Math.Min(bounds.Height - image.Height, y));
            return new Rectangle(bounds.Left + x, bounds.Top + y, image.Width, image.Height);
        }

        private static GraphicsPath Corners(float inset, int w, int height, int h)
        {
            float cut = Math.Max(4, h * .22f), r = w - inset, b = height - inset;
            var path = new GraphicsPath();
            path.AddPolygon(new[] {
                new PointF(cut, inset), new PointF(r - cut, inset), new PointF(r, cut),
                new PointF(r, b - cut), new PointF(r - cut, b), new PointF(cut, b),
                new PointF(inset, b - cut), new PointF(inset, cut)
            });
            return path;
        }

        // The same multi-resolution ICO is used by the Windows switcher. Its
        // images are PNGs; legacy Icon.ToBitmap misreads many PNG-backed ICOs.
        private static Bitmap EmbeddedHorse()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Mafu.ico"))
            {
                if (stream == null) return null;
                using (var reader = new BinaryReader(stream))
                {
                    stream.Position = 4;
                    int count = reader.ReadUInt16();
                    for (int i = 0; i < count; i++)
                    {
                        stream.Position = 6 + i * 16;
                        if (reader.ReadByte() != 48) continue;
                        stream.Position += 7;
                        int size = reader.ReadInt32(), offset = reader.ReadInt32();
                        stream.Position = offset;
                        using (var png = new MemoryStream(reader.ReadBytes(size)))
                        using (var image = Image.FromStream(png)) return new Bitmap(image);
                    }
                }
            }
            return null;
        }
        private static readonly Lazy<Bitmap> Horse = new Lazy<Bitmap>(EmbeddedHorse);
        private const TextFormatFlags Format = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

        internal static Bitmap Preview(int screenWidth, int screenHeight, int selected, CandidateMenu menu,
            CandidateOptions options = null)
        {
            if (menu == null || menu.Rows.Length == 0 || menu.Rows.Length > LegacyLimit) return new Bitmap(1, 1);
            return Render(screenWidth, RowHeight(screenWidth, screenHeight, 96f), selected, menu, options ?? new CandidateOptions());
        }

        internal static Bitmap PreviewProgress(int screenWidth, int screenHeight, string[] rows, CandidateOptions options = null)
        {
            if (rows == null || rows.Length != 4) return new Bitmap(1, 1);
            return RenderProgress(screenWidth, RowHeight(screenWidth, screenHeight, 96f), rows, options ?? new CandidateOptions());
        }

        private static Font Face(int h, double scale, bool bold)
        {
            return new Font("Microsoft YaHei UI", Math.Max(11, (int)Math.Round(h * scale)),
                bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }

        private static int Measure(Graphics g, string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextRenderer.MeasureText(g, text, font, new Size(32767, 1024),
                Format & ~TextFormatFlags.EndEllipsis).Width;
        }

        private static void Write(Graphics g, string text, Font font, Rectangle rect, Color color,
            TextFormatFlags align = TextFormatFlags.Left)
        {
            if (rect.Width > 0 && !string.IsNullOrEmpty(text))
                TextRenderer.DrawText(g, text, font, rect, color, Format | align);
        }

        // Both surfaces share their clipped corners, outline, horse and header.
        private static void Panel(Graphics g, int width, int height, int h, string heading, string status, bool spelling)
        {
            int header = h * 5 / 4, pad = h * 2 / 5, icon = h * 3 / 4;
            var bounds = new Rectangle(0, 0, width, height);
            using (var body = Corners(.5f, width, height, h))
            using (var background = new LinearGradientBrush(bounds, Color.FromArgb(7,30,42), Color.FromArgb(4,19,29), 60f))
            using (var chrome = new LinearGradientBrush(bounds, Color.FromArgb(10,36,48), Color.FromArgb(7,28,40), 0f))
            using (var edge = new LinearGradientBrush(bounds, Color.FromArgb(195,159,96), Color.FromArgb(123,99,57), 45f))
            using (var border = new Pen(edge))
            using (var separator = new Pen(Color.FromArgb(54,73,68)))
            using (var title = Face(h, .49, true))
            using (var hint = Face(h, .4, false))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(background, body);
                g.SetClip(body);
                g.FillRectangle(chrome, 0, 0, width, header);
                g.ResetClip();
                g.DrawPath(border, body);
                g.DrawLine(separator, 1, header, width - 2, header);
                int left = pad;
                if (Horse.Value != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(Horse.Value, new Rectangle(pad, (header - icon) / 2, icon, icon));
                    left += icon + h / 4;
                }
                int end = width - pad - Measure(g, status, hint);
                Write(g, status, hint, new Rectangle(end, 0, width - pad - end, header), Gold, TextFormatFlags.Right);
                int space = end - left - h / 3;
                Write(g, heading, title, new Rectangle(left, 0, space, header), Gold);
                int length = Measure(g, heading, title);
                if (spelling && length + 3 < space)
                    using (var pen = new Pen(Cyan))
                        g.DrawLine(pen, left + length + 2, header / 2 - h / 4, left + length + 2, header / 2 + h / 4);
            }
        }

        private static void Selection(Graphics g, Rectangle rect, int h)
        {
            using (var fill = new LinearGradientBrush(rect, Color.FromArgb(8,64,79), Color.FromArgb(9,40,52), 0f))
            using (var accent = new SolidBrush(Cyan))
            {
                g.FillRectangle(fill, rect);
                g.FillRectangle(accent, rect.Left, rect.Top, Math.Max(2, h / 13), rect.Height);
            }
        }

        private static Bitmap RenderProgress(int screenWidth, int h, string[] rows, CandidateOptions options)
        {
            int width = Math.Min(screenWidth - 12, h * 11);
            int pad = h * 2 / 5, header = h * 5 / 4, footer = h * 5, height = h * 6;
            int length = width - 2 * pad;
            bool automatic = rows[2] == options.AutoConfirmActions;
            bool confirm = automatic || rows[2] == options.ConfirmActions;
            var image = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(image))
            using (var main = Face(h, .58, true))
            using (var text = Face(h, .46, false))
            using (var hint = Face(h, .41, false))
            using (var line = new Pen(Rule))
            {
                Panel(g, width, height, h, rows[0], "分段", false);
                if (confirm)
                {
                    Write(g, rows[1], main, new Rectangle(pad, header, length, h), Paper, TextFormatFlags.HorizontalCenter);
                    string[] keys = { options.Keys[2], options.Keys[1], options.Keys[0] };
                    string[] actions = { "分段上屏", "整句上屏", "整句上屏并回车" };
                    int active = 0;
                    if (automatic)
                    {
                        if (keys[0] != CandidateOptions.SpaceKey)
                        {
                            active = 1;
                            keys[1] = CandidateOptions.SpaceKey;
                        }
                        actions[active] = "填入首段";
                    }
                    int keyWidth = h * 8 / 5;
                    foreach (string label in keys) keyWidth = Math.Max(keyWidth, Measure(g, label, hint) + h / 3);
                    keyWidth = Math.Min(keyWidth, length / 2);
                    using (var fill = new SolidBrush(Color.FromArgb(12,38,50)))
                    for (int i = 0; i < keys.Length; i++)
                    {
                        int y = header + h + i * h * 9 / 10;
                        var rect = new Rectangle(pad, y, length, h * 4 / 5);
                        if (i == active) Selection(g, rect, h); else g.FillRectangle(fill, rect);
                        var key = new Rectangle(pad + h / 4, y + h / 10, keyWidth, rect.Height - h / 5);
                        g.DrawRectangle(line, key);
                        Write(g, keys[i], hint, key, Gold, TextFormatFlags.HorizontalCenter);
                        int start = key.Right + h / 4;
                        Write(g, actions[i], text, new Rectangle(start, y, rect.Right - start, rect.Height), Paper);
                    }
                }
                else
                {
                    string[] words = (rows[0] ?? "").Split(new[] { ' ', '/' }, StringSplitOptions.RemoveEmptyEntries);
                    int at, total;
                    if (words.Length >= 2 && rows[0].Contains("/") &&
                        int.TryParse(words[words.Length - 2], out at) && int.TryParse(words[words.Length - 1], out total) &&
                        at > 0 && at <= total)
                        using (var fill = new SolidBrush(Cyan))
                            g.FillRectangle(fill, pad, header, length * at / total, Math.Max(2, h / 12));
                    Write(g, rows[1], main, new Rectangle(pad, header + h / 2, length, h * 3 / 2), Paper);
                    Write(g, rows[2], text, new Rectangle(pad, header + h * 2, length, h), Gold);
                }
                g.DrawLine(line, pad, footer, width - pad, footer);
                Write(g, rows[3], hint, new Rectangle(pad, footer, length, h), Muted);
            }
            return image;
        }

        private static string Label(string kind, bool continuing)
        {
            switch (kind)
            {
                case "W": return continuing ? "正常输入" : "正常整句";
                case "P": return "正常短词";
                case "S": return "分段替写";
                case "F": return "整句替写";
                case "R": return "余段替写";
                default: return "";
            }
        }

        // Compare text elements, not UTF-16 units. An emoji, its variation
        // selector or a combining mark must not be split by the gold overlay.
        private static void WriteChoice(Graphics g, string text, string source, Font font,
            Rectangle rect, Color ink, int measured)
        {
            if (source == null || text == source || measured > rect.Width)
            {
                Write(g, text, font, rect, source == null || text == source ? ink : Changed);
                return;
            }
            int[] a = StringInfo.ParseCombiningCharacters(text);
            int[] b = StringInfo.ParseCombiningCharacters(source);
            int start = 0;
            bool same = false;
            for (int i = 0; i < a.Length; i++)
            {
                int end = i + 1 == a.Length ? text.Length : a[i+1];
                int len = end - a[i];
                bool equal = i < b.Length && len == (i + 1 == b.Length ? source.Length : b[i+1]) - b[i] &&
                    string.CompareOrdinal(text, a[i], source, b[i], len) == 0;
                if (i > 0 && equal != same)
                {
                    string run = text.Substring(start, a[i] - start);
                    Write(g, run, font, rect, same ? ink : Changed);
                    int used = Measure(g, run, font);
                    rect.X += used;
                    rect.Width -= used;
                    start = a[i];
                }
                same = equal;
            }
            Write(g, text.Substring(start), font, rect, same ? ink : Changed);
        }

        private static bool IsRewrite(CandidateRow row)
        {
            return row.Kind == "S" || row.Kind == "F" || row.Kind == "R";
        }

        // Only the engine can decide whether Space still has an automatic target.
        // Keep these three rows below the existing candidate hit areas.
        private static void AutomaticPreview(Graphics g, int width, int y, int h, CandidateMenu menu)
        {
            int pad = h * 2 / 5, length = width - 2 * pad;
            bool segmented = menu.AutoCount > 1;
            using (var text = Face(h, .54, true))
            using (var hint = Face(h, .43, false))
            using (var section = new SolidBrush(Color.FromArgb(9,36,47)))
            using (var line = new Pen(Rule))
            {
                g.FillRectangle(section, 1, y, width - 2, h * 2);
                g.DrawLine(line, pad, y, width - pad, y);
                Write(g, segmented ? "自动分段 · 共 " + menu.AutoCount + " 段" : "自动替写 · 整句",
                    hint, new Rectangle(pad, y, length, h), Gold);
                Write(g, menu.AutoPreview, text, new Rectangle(pad, y + h, length, h), Paper);
                var action = new Rectangle(pad, y + 2 * h, length, h);
                Write(g, CandidateOptions.SpaceKey + (segmented ? "  填入首段" : "  填入替写"),
                    hint, action, Color.FromArgb(111,232,223));
                if (menu.AllowOriginal) Write(g, "1  选原句", hint, action, Muted, TextFormatFlags.Right);
            }
        }

        private static Bitmap Render(int screenWidth, int h, int selected, CandidateMenu menu, CandidateOptions options)
        {
            CandidateRow[] rows = menu.Rows;
            // R consumes the rest of a draft. On the last syllable there
            // are only segment choices, all with an empty spelling tail.
            bool continuing = Array.Exists(rows, r => r.Kind == "R" ||
                (r.Kind == "S" && string.IsNullOrEmpty(r.Tail)));
            int pad = h * 2 / 5, left = h * 7 / 5, header = h * 5 / 4;
            int limit = Math.Min(Math.Max(150, screenWidth - 18), Math.Max(180, Math.Min(screenWidth * 2 / 5, h * 17)));
            string original = null, prefix = null;
            // Trust the actual first rewrite, including when fewer normal
            // candidates are available or ordinary rows fill unused slots.
            int split = Array.FindIndex(rows, IsRewrite);
            var heading = string.IsNullOrEmpty(menu.Spelling) ? "马头输入法" : menu.Spelling;
            using (var font = Face(h, .54, false))
            using (var active = Face(h, .54, true))
            using (var hint = Face(h, .38, false))
            using (var digits = new Font("Georgia", Math.Max(12, (float)Math.Round(h * .46)), GraphicsUnit.Pixel))
            using (var pen = new Pen(Rule))
            {
                int width = h * 10;
                using (var sample = new Bitmap(1, 1))
                using (var measure = Graphics.FromImage(sample))
                {
                    width = Math.Max(width, Measure(measure, heading, active) + h * 3);
                    if (menu.AutoCount > 0)
                        width = Math.Max(width, Measure(measure, menu.AutoPreview, active) + 2 * pad);
                    for (int i = 0; i < rows.Length; i++)
                    {
                        CandidateRow row = rows[i];
                        if (row.Kind == "W" && original == null) original = row.Text;
                        if (row.Kind == "P" && prefix == null) prefix = row.Text;
                        int extra = Measure(measure, Label(row.Kind, continuing), hint);
                        if (options.General[3]) extra += Measure(measure, row.Tail, hint);
                        width = Math.Max(width, left + h + Measure(measure, row.Text, active) + extra);
                    }
                }
                width = Math.Min(width, limit);
                int inset = h / 8, gap = split > 0 ? h / 3 : 0;
                int baseHeight = header + 2 * inset + rows.Length * h + gap;
                int height = baseHeight + (menu.AutoCount > 0 ? 3 * h : 0);
                var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bitmap))
                {
                    Panel(g, width, height, h, heading, "中", !string.IsNullOrEmpty(menu.Spelling));
                    int y = header + inset;
                    for (int i = 0; i < rows.Length; i++, y += h)
                    {
                        CandidateRow row = rows[i];
                        if (i == split && gap > 0)
                        {
                            g.DrawLine(pen, pad, y + gap / 2, width - pad, y + gap / 2);
                            y += gap;
                        }
                        bool current = i == selected;
                        int cx = h * 3 / 4, cy = y + h / 2, radius = h / 3;
                        if (current)
                        {
                            Selection(g, new Rectangle(inset, y, width - 2 * inset, h), h);
                            g.DrawPolygon(pen, new[] { new Point(cx, cy - radius), new Point(cx + radius, cy),
                                new Point(cx, cy + radius), new Point(cx - radius, cy) });
                        }
                        Write(g, (i + 1).ToString(), digits, new Rectangle(cx - h / 2, y, h, h), Gold, TextFormatFlags.HorizontalCenter);
                        string label = Label(row.Kind, continuing);
                        int tagWidth = Measure(g, label, hint);
                        int end = width - pad;
                        bool segment = row.Kind == "S", rewrite = IsRewrite(row);
                        if (tagWidth > 0)
                        {
                            Write(g, label, hint, new Rectangle(end - tagWidth, y, tagWidth, h),
                                rewrite ? Gold : Muted, TextFormatFlags.Right);
                            end -= tagWidth + h / 4;
                        }
                        // DrawText supports the system's CJK and emoji font linking.
                        Font face = current ? active : font;
                        int length = Measure(g, row.Text, face);
                        string baseline = segment ? prefix : original;
                        WriteChoice(g, row.Text, rewrite && options.General[2] ? baseline ?? "" : null, face,
                            new Rectangle(left, y, end - left, h), current ? Color.FromArgb(255,244,223) : Paper, length);
                        int tail = left + length + h / 4;
                        if (options.General[3] && end - tail >= h)
                            Write(g, row.Tail, hint, new Rectangle(tail, y, end - tail, h), Color.FromArgb(145,165,170));
                    }
                    if (menu.AutoCount > 0) AutomaticPreview(g, width, baseHeight, h, menu);
                }
                return bitmap;
            }
        }
    }
}
