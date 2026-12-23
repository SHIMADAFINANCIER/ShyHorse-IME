using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("马服输入法")]
[assembly: AssemblyProduct("马服输入法")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace Mafu
{
    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            try
            {
                bool primary;
                using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset,
                           @"Local\Mafu.Input.Show.93D85B86", out primary))
                {
                    if (!primary) { signal.Set(); return; }
                    var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    using (var controller = new InputPanel())
                    {
                        var window = controller.Window;
                        app.MainWindow = window;
                        window.SourceInitialized += delegate { controller.Connect(); };
                        window.Loaded += delegate { controller.BeginTyping(); };
                        var wait = ThreadPool.RegisterWaitForSingleObject(signal, delegate
                        {
                            if (!app.Dispatcher.HasShutdownStarted)
                                app.Dispatcher.BeginInvoke(new Action(controller.OpenStandalone));
                        }, null, Timeout.Infinite, false);
                        try { app.Run(window); }
                        finally { wait.Unregister(null); }
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法运行马服输入法。\n" + ex.GetBaseException().Message,
                    "马服输入法", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    // An ordinary WPF editor. No IME registration, game APIs or keyboard hooks.
    internal sealed class InputPanel : IDisposable
    {
        const string CopyIcon = "M5,5 H15 V16 H5 Z M2,12 H1 V1 H11 V2";
        const string PasteIcon = "M10,2 H15 V9 H1 M5,5 L1,9 5,13";
        const string CheckIcon = "M1,8 L6,13 15,3";
        static readonly Geometry Copy = Geometry.Parse(CopyIcon);
        static readonly Geometry Paste = Geometry.Parse(PasteIcon);
        static readonly Geometry Check = Geometry.Parse(CheckIcon);

        internal Window Window { get; private set; }
        private readonly VariantEngine engine;
        private readonly TextBox input;
        private readonly ItemsControl rows;
        private readonly DispatcherTimer flash;
        private readonly List<Row> choices = new List<Row>();
        private Forms.NotifyIcon tray;
        private Forms.ContextMenuStrip menu;
        private System.Drawing.Icon trayIcon;
        private WindowBridge bridge;
        private int batch;
        private bool busy, help, disposed;
        private string statusMessage;
        private Geometry statusIcon;

        public sealed class Row
        {
            public string Text { get; set; }
            public string Label { get; set; }
            public int Index { get; set; }
            public int Number { get { return Index + 1; } }
            public string Id { get { return "Choice" + Number; } }
            public TextBlock Preview { get; set; }
            public Geometry Glyph { get; set; }
            public string Action { get; set; }
        }

        static Stream Resource(string name)
        {
            var res = typeof(InputPanel).Assembly.GetManifestResourceStream(name);
            if (res == null) throw new InvalidOperationException("缺少内置资源 " + name);
            return res;
        }

        T El<T>(string name) where T : FrameworkElement { return (T)Window.FindName(name); }
        void Visible(string name, bool show)
        {
            El<FrameworkElement>(name).Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
        bool Target { get { return bridge != null && bridge.HasTarget; } }
        bool HasHotkey { get { return bridge == null || bridge.HotkeyRegistered; } }
        string KeyName { get { return bridge == null ? "M" : bridge.KeyName; } }

        public InputPanel()
        {
            engine = new VariantEngine();
            using (var xml = Resource("Main.xaml")) Window = (Window)XamlReader.Load(xml);
            using (var png = Resource("ShyHorse.png"))
                Window.Icon = El<Image>("Logo").Source = System.Windows.Media.Imaging.BitmapFrame.Create(
                    png, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            input = El<TextBox>("Input");
            rows = El<ItemsControl>("Rows");
            flash = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
            flash.Tick += delegate { ClearMessage(); Footer(); };
            AddExample("下路没闪，等一下打龙", "下鹿没闪，等1下打龙", "M11,1 L3,10 H9 L7,18 L16,7 H10 Z", "#C1B5FF");
            AddExample("别送，草里插眼", "别宋，草里插目艮", "M1,9 Q9,-3 18,9 Q9,21 1,9 Z M12,9 A3,3 0 1 1 6,9 A3,3 0 1 1 12,9", "#77D7BE");
            AddExample("这波打得好，牛逼", "这波打得好，牛批", "M9,1 L11,7 17,9 11,11 9,17 7,11 1,9 7,7 Z", "#E9BC83");

            El<Button>("HelpButton").Click += delegate { ShowHelp(!help); };
            El<Button>("BackButton").Click += delegate { ShowHelp(false); };
            El<Button>("TrayButton").Click += delegate { HidePanel(); };
            El<Button>("ExitButton").Click += delegate { Window.Close(); };
            El<Button>("ClearButton").Click += delegate { input.Clear(); BeginTyping(); };
            El<Button>("NextButton").Click += delegate { Next(); };
            El<Grid>("Header").MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (e.LeftButton == MouseButtonState.Pressed && !busy) Window.DragMove();
            };
            rows.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnChoice));
            input.TextChanged += delegate { if (!busy) { batch = 0; RenderRows(); } };
            DataObject.AddPastingHandler(input, OnPaste);
            Window.PreviewKeyDown += Keys;
            Window.Activated += delegate { if (!busy && !disposed) { Footer(); BeginTyping(); } };
            Window.Deactivated += delegate
            {
                if (disposed || busy) return;
                if (bridge != null) bridge.ClearTarget();
                Window.Topmost = false;
                RenderRows();
            };
            Window.SizeChanged += delegate { KeepOnScreen(); };
            Window.Closed += delegate { Dispose(); };
            ResizeForScreen();
            RenderRows();
        }

        void AddExample(string phrase, string preview, string path, string color)
        {
            var button = new Button { Style = (Style)Window.FindResource("Example"), ToolTip = "将原句填入输入框" };
            var grid = new Grid();
            foreach (double width in new double[] {34, 193, 42, 0, 18})
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
            grid.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(path),
                Stroke = (Brush)new BrushConverter().ConvertFrom(color), StrokeThickness = 1.6,
                StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left });
            var values = new[] { phrase, "→", preview, "↖" };
            for (int i = 0; i < values.Length; i++)
            {
                var t = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Text = values[i],
                    FontSize = i % 2 == 0 ? 14 : 17, TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = i == 0 ? Brushes.White : (Brush)Window.FindResource("Dim") };
                Grid.SetColumn(t, i + 1);
                grid.Children.Add(t);
            }
            button.Content = grid;
            button.Click += delegate { input.Text = phrase; input.CaretIndex = phrase.Length; BeginTyping(); };
            El<StackPanel>("Examples").Children.Add(button);
        }

        static string OneLine(string s)
        {
            return System.Text.RegularExpressions.Regex.Replace(s, @"[\p{Cc}\u2028\u2029]+", " ");
        }
        void OnPaste(object sender, DataObjectPastingEventArgs args)
        {
            args.CancelCommand();
            if (!args.DataObject.GetDataPresent(DataFormats.UnicodeText)) return;
            var s = OneLine(args.DataObject.GetData(DataFormats.UnicodeText) as string ?? "");
            int pos = input.SelectionStart;
            int space = input.MaxLength - input.Text.Length + input.SelectionLength;
            if (s.Length > space)
            {
                if (space > 0 && char.IsHighSurrogate(s[space - 1])) space--;
                s = s.Substring(0, space);
            }
            if (s.Length > 0)
            {
                input.SelectedText = s;
                input.CaretIndex = pos + s.Length;
            }
        }

        public void Connect()
        {
            bridge = new WindowBridge(Window, FromHotkey);
            var hint = El<TextBlock>("HelpHotkey");
            hint.Text = HasHotkey ? hint.Text.Replace("Ctrl + Alt + M", "Ctrl + Alt + " + KeyName) :
                "快捷键被占用。可以直接使用小窗，点击候选后回到聊天框按 Ctrl + V。";
            trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(typeof(InputPanel).Assembly.Location);
            menu = new Forms.ContextMenuStrip();
            menu.Items.Add("打开马服输入法", null, delegate { OpenStandalone(); });
            menu.Items.Add("使用说明", null, delegate { OpenStandalone(); ShowHelp(true); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { Window.Close(); });
            tray = new Forms.NotifyIcon { Text = HasHotkey ? "马服输入法   Ctrl + Alt + " + KeyName : "马服输入法",
                                          Icon = trayIcon, ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += delegate(object sender, Forms.MouseEventArgs args)
            {
                if (args.Button == Forms.MouseButtons.Left) OpenStandalone();
            };
            Footer();
        }

        public void BeginTyping()
        {
            if (!input.IsVisible || !Window.IsActive || help || busy) return;
            input.Focus();
            Keyboard.Focus(input);
        }

        void FromHotkey()
        {
            if (busy || disposed) return;
            if (Window.IsActive && Window.IsVisible) { HidePanel(); return; }
            // A fresh shortcut does not reuse the previous sentence as a candidate.
            input.Clear();
            ShowPanel(true);
        }

        public void OpenStandalone()
        {
            if (busy || disposed) return;
            bridge.ClearTarget();
            ShowPanel(false);
        }

        void ShowPanel(bool fromHotkey)
        {
            if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
            ShowHelp(false);
            ResizeForScreen();
            if (fromHotkey) CenterOnCurrentDisplay();
            if (!Window.IsVisible) Window.Show();
            Window.Topmost = true;
            Window.Activate();
            Window.Topmost = fromHotkey && Window.IsActive;
            BeginTyping();
            input.SelectAll();
            Window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(BeginTyping));
        }

        void HidePanel()
        {
            if (bridge == null || busy) return;
            ShowHelp(false);
            bridge.Cancel();
            Window.Topmost = false;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        Rect Display(bool foreground)
        {
            var handle = foreground ? GetForegroundWindow() : new WindowInteropHelper(Window).Handle;
            if (handle == IntPtr.Zero) return SystemParameters.WorkArea;
            var area = Forms.Screen.FromHandle(handle).WorkingArea;
            var src = PresentationSource.FromVisual(Window);
            if (src == null || src.CompositionTarget == null) return SystemParameters.WorkArea;
            var rect = new Rect(area.Left, area.Top, area.Width, area.Height);
            rect.Transform(src.CompositionTarget.TransformFromDevice);
            return rect;
        }
        void ResizeForScreen()
        {
            var bounds = Display(true);
            Window.Width = Math.Min(bounds.Width, 636);
            El<ScrollViewer>("Scroller").MaxHeight = Math.Min(411, Math.Max(96, bounds.Height - 298));
        }
        void CenterOnCurrentDisplay()
        {
            var bounds = Display(true);
            Window.Left = bounds.Left + (bounds.Width - Window.Width) / 2;
            Window.Top = bounds.Top + Math.Max(0, (bounds.Height - 535) / 2);
        }
        void KeepOnScreen()
        {
            if (!Window.IsVisible || disposed) return;
            var bounds = Display(false);
            if (Window.Top + Window.ActualHeight > bounds.Bottom)
                Window.Top = Math.Max(bounds.Top, bounds.Bottom - Window.ActualHeight);
        }

        void ShowHelp(bool show)
        {
            help = show;
            Visible("Help", show);
            Visible("InputBorder", !show);
            if (!show) { RenderRows(); BeginTyping(); }
            else
            {
                Visible("Welcome", false);
                Visible("Results", false);
                ClearMessage();
                Footer();
            }
            El<ScrollViewer>("Scroller").ScrollToTop();
        }

        void Keys(object sender, KeyEventArgs args)
        {
            if (args.Handled || args.Key == Key.ImeProcessed || args.Key == Key.DeadCharProcessed) return;
            if (busy) { args.Handled = true; return; }
            if (args.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (help) ShowHelp(false); else HidePanel();
            }
            else if (args.Key == Key.F1) ShowHelp(!help);
            else if (!help && Keyboard.Modifiers == ModifierKeys.Control)
            {
                int number = (int)args.Key - (int)Key.D0;
                if (args.Key >= Key.NumPad1 && args.Key <= Key.NumPad6)
                    number = (int)args.Key - (int)Key.NumPad0;
                if (args.Key == Key.R) Next();
                else if (number >= 1 && number <= choices.Count) Select(number - 1);
                else return;
            }
            else return;
            args.Handled = true;
        }

        void Next()
        {
            if (busy || help || engine.LastTotal <= 6) return;
            batch = batch == int.MaxValue ? 0 : batch + 1;
            RenderRows();
            BeginTyping();
        }

        void RenderRows()
        {
            if (disposed || help) return;
            ClearMessage();
            string original = OneLine(input.Text).Trim();
            bool empty = original.Length == 0;
            Visible("Placeholder", input.Text.Length == 0);
            Visible("ClearButton", input.Text.Length > 0);
            El<TextBlock>("Counter").Text = input.Text.Length + " / " + input.MaxLength;
            Visible("Welcome", empty);
            Visible("Results", !empty);
            rows.ItemsSource = null;
            choices.Clear();
            if (!empty)
            {
                var generated = engine.Generate(original, batch);
                bool paste = Target;
                foreach (Candidate choice in generated)
                    AddRow(choice.Text, choice.Label, paste);
                bool unchanged = choices.Count == 0;
                if (unchanged) AddRow(original, "原句", paste);
                rows.ItemsSource = choices;
                El<TextBlock>("ResultTitle").Text = unchanged ? "保留原句" : "候选写法";
                El<TextBlock>("ResultHint").Text = unchanged ? "没有合适的替换" :
                    (paste ? "点选粘贴，回车由你发送" : "点选复制");
                Visible("NextButton", engine.LastTotal > 6);
            }
            El<ScrollViewer>("Scroller").ScrollToTop();
            Footer();
        }
        void AddRow(string text, string label, bool paste)
        {
            choices.Add(new Row { Text = text, Label = label, Index = choices.Count, Glyph = paste ? Paste : Copy,
                Preview = Highlight(input.Text, text),
                Action = (paste ? "粘贴到原窗口" : "复制") + "    Ctrl + " + (choices.Count + 1) });
        }

        static List<string> Elements(string s)
        {
            var result = new List<string>();
            var chars = StringInfo.GetTextElementEnumerator(s);
            while (chars.MoveNext()) result.Add(chars.GetTextElement());
            return result;
        }
        // Match the common subsequence so split glyphs and longer replacements
        // do not cause the rest of a sentence to be highlighted.
        static TextBlock Highlight(string original, string changed)
        {
            var a = Elements(original);
            var b = Elements(changed);
            int[,] longest = new int[a.Count + 1, b.Count + 1];
            for (int i = 1; i <= a.Count; i++)
                for (int j = 1; j <= b.Count; j++)
                    longest[i, j] = a[i-1] == b[j-1] ? 1 + longest[i-1, j-1]
                        : Math.Max(longest[i-1, j], longest[i, j-1]);
            var originalPart = new bool[b.Count];
            for (int i = a.Count, j = b.Count; i > 0 && j > 0; )
            {
                if (a[i-1] == b[j-1]) { originalPart[--j] = true; i--; }
                else if (longest[i-1, j] > longest[i, j-1]) i--;
                else j--;
            }
            var block = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 24, FontSize = 16,
                Foreground = new SolidColorBrush(Color.FromRgb(238,239,251)) };
            for (int i = 0; i < b.Count; )
            {
                int start = i++;
                while (i < b.Count && originalPart[start] == originalPart[i]) i++;
                var run = new Run(string.Concat(b.GetRange(start, i-start)));
                if (!originalPart[start]) run.Foreground = new SolidColorBrush(Color.FromRgb(128,228,202));
                block.Inlines.Add(run);
            }
            return block;
        }
        void OnChoice(object sender, RoutedEventArgs e)
        {
            var button = e.OriginalSource as Button;
            if (button != null && button.Tag is int) Select((int)button.Tag);
        }
        void Select(int index)
        {
            if (busy || help || index < 0 || index >= choices.Count || bridge == null) return;
            busy = true;
            input.IsReadOnly = true;
            bool paste = Target;
            bridge.Commit(choices[index].Text, paste, delegate(bool sent, string status)
            {
                busy = false;
                input.IsReadOnly = false;
                if (disposed) return;
                if (!Window.IsVisible)
                {
                    Window.Topmost = false;
                    if (!sent) tray.ShowBalloonTip(3000, "马服输入法", status, Forms.ToolTipIcon.Info);
                    input.Clear();
                    return;
                }
                if (paste && !Target) RenderRows();
                bool copied = status.StartsWith("已复制");
                statusMessage = status == "已复制" ? "已复制第 " + (index + 1) + " 条，按 Ctrl + V 粘贴" : status;
                statusIcon = copied ? Check : Copy;
                flash.Stop(); flash.Start();
                Footer();
                BeginTyping();
            });
        }

        void ClearMessage()
        {
            flash.Stop();
            statusMessage = null;
        }
        void Footer()
        {
            if (disposed) return;
            bool paste = Target;
            bool select = choices.Count > 0 && !help;
            string target = paste ? "粘贴至 " + bridge.TargetName : "仅复制";
            if (!paste && HasHotkey && !select) target += "  ·  先打开游戏聊天框，再按右侧快捷键";
            if (!HasHotkey) target = "快捷键被占用，点选后请手动粘贴";
            var status = El<TextBlock>("Status");
            status.MaxWidth = Math.Max(80, Window.Width - 280);
            status.Text = statusMessage ?? target;
            status.ToolTip = status.Text;
            El<System.Windows.Shapes.Path>("ModeGlyph").Data = statusMessage == null ? (paste ? Paste : Copy) : statusIcon;
            Visible("Keys", HasHotkey || select);
            Visible("AltKey", !select);
            Visible("Plus", !select);
            El<TextBlock>("KeyText").Text = select ? (choices.Count == 1 ? "1" : "1–" + choices.Count) : KeyName;
            El<TextBlock>("KeyHint").Text = select ? "选词" : "唤起";
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            flash.Stop();
            if (bridge != null) bridge.Dispose();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (menu != null) menu.Dispose();
            if (trayIcon != null) trayIcon.Dispose();
        }
    }
}
