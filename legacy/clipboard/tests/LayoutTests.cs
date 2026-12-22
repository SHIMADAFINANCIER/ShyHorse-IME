using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Mafu;

internal static class LayoutTests
{
    static void Snapshot(Window window, string id, string sentence, int expectedMinimum)
    {
        var input = (TextBox)window.FindName("Input");
        input.Text = sentence;
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(window.Width, double.PositiveInfinity));
        content.Arrange(new Rect(0, 0, window.Width, content.DesiredSize.Height));
        content.UpdateLayout();
        var rows = (ItemsControl)window.FindName("Rows");
        var labels = rows.Items.Cast<InputPanel.Row>().ToList();
        if (labels.Count < expectedMinimum || labels.Count > 6 ||
            labels.Select(r => r.Text).Distinct().Count() != labels.Count)
            throw new Exception("Invalid choices for " + sentence);
        if (content.ActualHeight > SystemParameters.WorkArea.Height)
            throw new Exception("Content exceeds the screen height.");
        foreach (var row in labels)
            Console.WriteLine("{0}  {1}", row.Label, row.Text.Substring(0, Math.Min(90,row.Text.Length)));
        var bmp = new RenderTargetBitmap((int)window.Width, (int)content.ActualHeight + 32,
                                         96, 96, PixelFormats.Pbgra32);
        bmp.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using (var output = File.Create(".build/" + id + ".png")) encoder.Save(output);
        Console.WriteLine("{0} ({1}x{2})", id, bmp.PixelWidth, bmp.PixelHeight);
    }

    [STAThread]
    static int Main()
    {
        try
        {
            var app = new Application();
            using (var editor = new InputPanel())
            {
                var w = editor.Window;
                Snapshot(w,"start","",0);
                Snapshot(w,"results","下路没闪，等一下打龙",4);
                Snapshot(w,"long",string.Concat(Enumerable.Repeat("下路没闪，等一下打龙",18)),4);
                Snapshot(w,"other","nice 123",1);
                Snapshot(w,"help-sample","这波打得好，牛逼",4);
                Snapshot(w,"mixed","家里死完了",4);
                Snapshot(w,"blind","今晚我们一起吃火锅吧",3);
            }
            app.Shutdown();
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
