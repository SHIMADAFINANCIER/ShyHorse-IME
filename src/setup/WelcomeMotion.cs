using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace Mafu.Setup
{
    // Pose 0 is the original badge. The four drawn in-betweens move the
    // muzzle, eyes and jaw to the low-camera laughing pose (5) and back.
    // Only the two nods repeat. The entrance and slogan use the full elapsed time.
    internal sealed class WelcomeMotion : IDisposable
    {
        internal const int Entrance = 640, Beat = 680, Duration = Entrance + 2 * Beat;
        internal const int Pause = 1600, Cycle = 2 * Beat + Pause;
        internal const string LeftLine = "马虽羞涩", RightLine = "言语犀利";
        const int Rise = 88;
        readonly Bitmap[] poses = new Bitmap[6];

        // Let the horse clear the left margin. Matching rows on both sides
        // share a clock, with a slight top-to-bottom delay between characters.
        internal static float SloganProgress(long milliseconds, int row)
        {
            double t = Math.Max(0, Math.Min(1, (milliseconds - 400 - row * 64) / 780.0));
            return (float)(t * t * (3 - 2 * t));
        }

        internal struct Frame
        {
            internal int Pose;
            internal double Left, Drop;
            internal float Opacity;
        }

        static int CycleTime(long milliseconds)
        {
            return (int)((milliseconds - Entrance) % Cycle);
        }

        // Let the timer sleep after the resting pose has been painted.
        internal static int PauseRemaining(long milliseconds)
        {
            if (milliseconds < Duration) return 0;
            int phase = CycleTime(milliseconds);
            return phase < 2 * Beat ? 0 : Cycle - phase;
        }

        internal static Frame At(long milliseconds)
        {
            if (milliseconds < Entrance)
            {
                double t = Math.Max(0, milliseconds) / (double)Entrance;
                double fade = Math.Min(1, t / .81);
                return new Frame {
                    Left = -.82 * Math.Pow(1 - t * t, 3),
                    Opacity = (float)(fade * fade * (3 - 2 * fade))
                };
            }
            int phase = CycleTime(milliseconds);
            if (phase >= 2 * Beat) return new Frame { Opacity = 1 };
            int local = phase % Beat;
            // Anticipation, a quick laugh, a held peak, then a softer return.
            double lift = local < Rise ? 0 : local < 300 ? (local - Rise) / (300.0 - Rise) :
                          local < 378 ? 1 : Math.Max(0, (612.0 - local) / (612 - 378));
            double dip = Math.Sin(2 * Math.PI * (local + 135) / Beat);
            return new Frame {
                Pose = (int)Math.Round(5 * lift),
                Drop = .029 * dip * Math.Min(1, local / 85.0) * Math.Min(1, (Beat - local) / 95.0),
                Opacity = 1
            };
        }

        internal WelcomeMotion(Bitmap original, int size)
        {
            try
            {
                poses[0] = Scale(original, size, 0, 0, original.Width);
                Load("ShyHorseNod.png", 2, 1, size);
                Load("ShyHorseLaugh.png", 1, 5, size);
            }
            catch { Dispose(); throw; }
        }

        void Load(string resource, int columns, int first, int side)
        {
            using (Stream stream = typeof(WelcomeMotion).Assembly.GetManifestResourceStream(resource))
            using (Image image = Image.FromStream(stream))
            {
                if (image.Width != image.Height || image.Width % columns != 0)
                    throw new InvalidDataException(resource);
                int cell = image.Width / columns;
                for (int i = 0; i < columns * columns; ++i)
                    poses[first + i] = Scale(image, side, (i % columns) * cell, (i / columns) * cell, cell);
            }
        }

        // Rasterize once per window at its actual DPI. Timer ticks only blit one pose.
        static Bitmap Scale(Image source, int size, int x, int y, int cell)
        {
            var result = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(result))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(source, new Rectangle(0, 0, size, size), x, y, cell, cell, GraphicsUnit.Pixel);
            }
            return result;
        }

        internal void Paint(Graphics g, Rectangle bounds, long milliseconds)
        {
            Frame frame = At(milliseconds);
            if (frame.Opacity <= 0) return;
            bounds.Offset((int)Math.Round(bounds.Width * frame.Left), (int)Math.Round(bounds.Height * frame.Drop));
            Bitmap image = poses[frame.Pose];
            if (frame.Opacity >= 1)
            {
                g.DrawImageUnscaled(image, bounds.Location);
                return;
            }
            using (var effect = new ImageAttributes())
            {
                effect.SetColorMatrix(new ColorMatrix { Matrix33 = frame.Opacity });
                g.DrawImage(image, bounds, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, effect);
            }
        }

        public void Dispose()
        {
            foreach (var image in poses) if (image != null) image.Dispose();
        }
    }
}
