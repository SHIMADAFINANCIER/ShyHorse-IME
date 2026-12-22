using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Matou
{
    // Bare, nonactivating popup: never invoke Form.Show, set the active window,
    // or route the game's keyboard through a Forms focus manager.
    internal sealed class GameCandidateWindow : NativeWindow, IDisposable
    {
        private const int NoActivate = 0x08000000, ToolWindow = 0x80;
        private const int Transparent = 0x20, Layered = 0x80000;
        private const int FrameRadius = 12;
        private Bitmap frame;
        private string[] lastRows;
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
            lastRows = null;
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
        // Font and row heights are in device pixels. Scale with both the
        // display and DPI, capping the panel at 7 x 34 + 52 px at 1440p.
        private static int RowHeight(int height, float dpi)
        {
            double cap = Math.Max(24, Math.Min(58, 34 + (height - 1440) / 64.0));
            return (int)Math.Round(Math.Min(cap, Math.Max(height / 44.0, 28 * dpi / 96.0)));
        }

        private bool Unchanged(Rectangle bounds, int index, string[] rows, int rowHeight)
        {
            if (frame == null || bounds != lastBounds || index != lastIndex ||
                rowHeight != lastHeight || lastRows.Length != Math.Min(7, rows.Length)) return false;
            for (int i = 0; i < lastRows.Length; i++)
                if (!string.Equals(lastRows[i], rows[i], StringComparison.Ordinal)) return false;
            return true;
        }

        internal void Present(Rectangle gameBounds, int selected, string[] rows)
        {
            if (Handle == IntPtr.Zero) return;
            if (rows == null || rows.Length == 0 || gameBounds.Width < 200 || gameBounds.Height < 360)
            {
                Dismiss();
                return;
            }
            int h;
            using (var g = Graphics.FromHwnd(Handle)) h = RowHeight(gameBounds.Height, g.DpiY);
            if (Unchanged(gameBounds, selected, rows, h)) return;
            var snapshot = new string[Math.Min(rows.Length, 7)];
            Array.Copy(rows, snapshot, snapshot.Length);
            var next = Render(gameBounds.Width, h, selected, snapshot);
            Forget();
            frame = next;
            lastRows = snapshot;
            lastIndex = selected;
            lastBounds = gameBounds;
            lastHeight = h;

            // Keep the lower-left chat area clear and anchor the first row so
            // that shorter menus do not jump down as the syllables change.
            int x = gameBounds.Left + Math.Min(gameBounds.Width - frame.Width, gameBounds.Width / 38);
            int y = gameBounds.Top + Math.Max(0, gameBounds.Height * 63 / 100 - PanelHeight(h, 7));
            var target = new Rectangle(x, y, frame.Width, frame.Height);
            using (var shape = Round(new RectangleF(0, 0, target.Width, target.Height), Radius(h)))
            using (var mask = new Region(shape))
            using (var dc = Graphics.FromHwnd(Handle))
            {
                IntPtr region = mask.GetHrgn(dc);
                if (SetWindowRgn(Handle, region, false) == 0) DeleteObject(region);
            }
            Displayed = SetWindowPos(Handle, new IntPtr(-1), x, y, target.Width, target.Height,
                0x0010 | 0x0040 | 0x0200); // NOACTIVATE | SHOWWINDOW | NOOWNERZORDER
            if (Displayed) InvalidateRect(Handle, IntPtr.Zero, false);
            else Forget();
        }
        private static float Radius(int h) { return FrameRadius * h / 32f; }
        private static int PanelHeight(int h, int count) { return h * count + h * 3 / 2; }
        private static GraphicsPath Round(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2;
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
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

        internal static Bitmap Preview(int screenWidth, int screenHeight, int selected, string[] rows)
        {
            if (rows == null || rows.Length == 0) return new Bitmap(1, 1);
            return Render(screenWidth, RowHeight(screenHeight, 96f), selected, rows);
        }

        private static Bitmap Render(int screenWidth, int h, int selected, string[] rows)
        {
            int count = Math.Min(7, rows.Length);
            int textSize = (int)Math.Round(h * .585);
            int small = (int)Math.Round(h * .45);
            int pad = (int)Math.Round(h * .46);
            int key = (int)Math.Round(h * .69);
            int header = h * 5 / 4;
            int textLeft = pad + key + h / 3;
            int limit = Math.Min(Math.Max(150, screenWidth - 18), Math.Max(180, Math.Min(screenWidth * 2 / 5, textSize * 32)));
            string[] lines = new string[count];
            for (int i = 0; i < count; i++)
                lines[i] = (rows[i] ?? "").Replace('\r',' ').Replace('\n',' ').Replace('\t',' ');

            using (var font = new Font("Microsoft YaHei UI", textSize, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var title = new Font("Microsoft YaHei UI", small, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var hint = new Font("Microsoft YaHei UI", small - 1, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var digits = new Font("Segoe UI Semibold", small, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var line = new StringFormat { LineAlignment = StringAlignment.Center,
                    FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
            using (var center = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Center })
            using (var right = new StringFormat { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Far })
            {
                int width = h * 7;
                using (var sample = new Bitmap(1, 1))
                using (var measure = Graphics.FromImage(sample))
                {
                    measure.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    foreach (var s in lines)
                        width = Math.Max(width, textLeft + TextRenderer.MeasureText(measure, s, font,
                            new Size(32767, h), Format).Width + pad + 3);
                }
                width = Math.Min(width, limit);
                int height = PanelHeight(h, count);
                var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bitmap))
                using (var body = Round(new RectangleF(.55f, .55f, width - 1.1f, height - 1.1f), Radius(h)))
                using (var back = new SolidBrush(Color.FromArgb(23, 24, 31)))
                using (var stroke = new Pen(Color.FromArgb(83, 80, 84)))
                using (var soft = new SolidBrush(Color.FromArgb(183, 187, 203)))
                using (var light = new SolidBrush(Color.FromArgb(244, 245, 250)))
                using (var focus = new SolidBrush(Color.FromArgb(75, 50, 34)))
                using (var amber = new SolidBrush(Color.FromArgb(255, 180, 101)))
                using (var activeText = new SolidBrush(Color.FromArgb(255, 222, 183)))
                using (var badge = new SolidBrush(Color.FromArgb(49, 51, 65)))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.FillPath(back, body);
                    g.DrawPath(stroke, body);
                    int iconSize = h * 3 / 4;
                    if (Horse.Value != null)
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(Horse.Value, new Rectangle(pad, (header - iconSize) / 2, iconSize, iconSize));
                    }
                    g.DrawString("马头输入法", title, light, new RectangleF(textLeft, 0, width - textLeft, header), line);
                    if (width >= h * 7)
                        g.DrawString("数字选词", hint, soft, new RectangleF(0, 0, width - pad, header), right);
                    for (int i = 0; i < count; i++)
                    {
                        bool current = i == selected;
                        int y = header + i * h;
                        int inset = h / 5;
                        if (current)
                            using (var active = Round(new RectangleF(inset, y, width - 2 * inset, h), h * .23f))
                                g.FillPath(focus, active);
                        var box = new RectangleF(pad, y + (h - key) / 2, key, key);
                        using (var num = Round(box, key * .25f)) g.FillPath(current ? amber : badge, num);
                        g.DrawString((i + 1).ToString(), digits, current ? back : soft, box, center);
                        // GDI's font linking also renders Segoe UI Emoji in a
                        // CJK line, where GDI+ DrawString can show empty boxes.
                        TextRenderer.DrawText(g, lines[i], font,
                            new Rectangle(textLeft + 2, y, width - textLeft - pad, h),
                            current ? activeText.Color : light.Color, Format);
                    }
                }
                return bitmap;
            }
        }
    }
}
