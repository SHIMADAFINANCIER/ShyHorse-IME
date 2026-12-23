using System;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class MakeIcon
{
    static BitmapSource LoadPng(string path)
    {
        using (var input = File.OpenRead(path))
            return new PngBitmapDecoder(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
    }

    [STAThread]
    static void Main(string[] args)
    {
        ImageSource logo, small;
        if (args.Length == 2)
        {
            // legacy/clipboard still builds its icon from a single XAML drawing.
            using (var input = File.OpenRead(args[0])) logo = (DrawingImage)XamlReader.Load(input);
            small = logo;
        }
        else if (args.Length == 3)
        {
            logo = LoadPng(args[0]);
            small = LoadPng(args[1]);
        }
        else throw new ArgumentException("Usage: MakeIcon main.png small.png output.ico | MakeIcon logo.xaml output.ico");

        int[] sizes = {16, 20, 24, 32, 40, 48, 64, 128, 256};
        using (var output = new BinaryWriter(File.Create(args[args.Length - 1])))
        {
            output.Write((short)0);
            output.Write((short)1);
            output.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            foreach (int size in sizes)
            {
                var v = new DrawingVisual();
                RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality);
                // The game panel decodes the 48px PNG from this same ICO.
                using (var ctx = v.RenderOpen()) ctx.DrawImage(size <= 64 ? small : logo, new Rect(0, 0, size, size));
                var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(v);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bmp));
                using (var ms = new MemoryStream())
                {
                    png.Save(ms);
                    output.Write((byte)(size % 256));
                    output.Write((byte)(size % 256));
                    output.Write((short)0);
                    output.Write((short)1);
                    output.Write((short)32);
                    output.Write((int)ms.Length);
                    output.Write(offset);
                    long resume = output.BaseStream.Position;
                    output.BaseStream.Seek(offset, SeekOrigin.Begin);
                    output.Write(ms.ToArray());
                    offset += (int)ms.Length;
                    output.BaseStream.Seek(resume, SeekOrigin.Begin);
                }
            }
        }
    }
}
