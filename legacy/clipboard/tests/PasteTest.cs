using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

// Optional foreground integration test. Its only windows are a disposable
// text box and our own test build. Avoid running alongside an existing copy.
internal static class PasteTest
{
    // Back up standard text and its rich formats only in process memory.
    // Never inspect the contents or write any clipboard data to disk.
    sealed class ClipboardBackup : IDisposable
    {
        [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] static extern bool CloseClipboard();
        [DllImport("user32.dll")] static extern bool EmptyClipboard();
        [DllImport("user32.dll")] static extern uint EnumClipboardFormats(uint fmt);
        [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint fmt);
        [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint fmt, IntPtr data);
        [DllImport("ole32.dll")] static extern IntPtr OleDuplicateData(IntPtr source, ushort format, uint flags);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr handle);
        [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr handle);
        [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
        readonly List<KeyValuePair<uint,IntPtr>> formats = new List<KeyValuePair<uint,IntPtr>>();
        IntPtr owner;
        uint start, ours;
        bool ready;
        void Open()
        {
            for (int i=0;i<20;i++) { if (OpenClipboard(owner)) return; Thread.Sleep(30); }
            throw new Exception("Clipboard busy.");
        }
        public void Capture(IntPtr hwnd)
        {
            owner = hwnd;
            Open();
            try
            {
                for (uint f=EnumClipboardFormats(0); f!=0; f=EnumClipboardFormats(f))
                {
                    if (f != 1 && f != 7 && f != 13 && f != 16 && f < 0xC000)
                        throw new Exception("Unsupported clipboard format.");
                    var data = GetClipboardData(f);
                    if (data == IntPtr.Zero || GlobalSize(data) == UIntPtr.Zero)
                        throw new Exception("Unsupported clipboard data.");
                    var copy = OleDuplicateData(data, (ushort)f, 2);
                    if (copy == IntPtr.Zero) throw new Exception("Unable to preserve clipboard.");
                    formats.Add(new KeyValuePair<uint,IntPtr>(f,copy));
                }
                start = GetClipboardSequenceNumber();
                ready = true;
            }
            finally { CloseClipboard(); }
        }
        public void CheckBeforeWrite()
        {
            if (GetClipboardSequenceNumber() != (ours == 0 ? start : ours))
                throw new Exception("Clipboard changed externally. Stopping.");
        }
        public void NoteWrite(string expected)
        {
            if (!ready) return;
            uint sequence = GetClipboardSequenceNumber();
            if (sequence != start && Clipboard.GetText() == expected) ours = sequence;
        }
        public void Dispose()
        {
            try
            {
                if (ours == 0) return;
                Open();
                try
                {
                    if (GetClipboardSequenceNumber() != ours) return;
                    if (!EmptyClipboard()) throw new Exception("Restore failed.");
                    for(int i=0;i<formats.Count;i++)
                    {
                        var pair = formats[i];
                        if (SetClipboardData(pair.Key, pair.Value) == IntPtr.Zero)
                            throw new Exception("Failed to restore a clipboard format.");
                        formats[i] = new KeyValuePair<uint,IntPtr>(pair.Key, IntPtr.Zero);
                    }
                    Console.WriteLine("Restored all prior clipboard formats.");
                }
                finally { CloseClipboard(); }
            }
            finally { foreach (var pair in formats) if (pair.Value != IntPtr.Zero) GlobalFree(pair.Value); }
        }
    }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    static AutomationElement root;
    static IntPtr editor;
    static string chord;
    static void Pump(int ms)
    {
        var sw = Stopwatch.StartNew();
        do { Application.DoEvents(); Thread.Sleep(12); } while (sw.ElapsedMilliseconds < ms);
    }
    static void Until(Func<bool> pass, string label, int timeout = 3500)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeout)
        {
            Pump(30);
            if (pass()) return;
        }
        throw new Exception("Timeout: " + label);
    }
    static AutomationElement Get(string id)
    {
        var item = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
        if (item == null) throw new Exception("Missing UI element: " + id);
        return item;
    }
    static void Click(string id)
    {
        ((InvokePattern)Get(id).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Pump(140);
    }
    static void Send(IntPtr window, string keys)
    {
        if (GetForegroundWindow() != window) throw new Exception("Unexpected foreground. Cancelled test.");
        SendKeys.SendWait(keys);
        Pump(150);
    }
    static void TypeSample(string value)
    {
        ((ValuePattern)Get("Input").GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
        Pump(120);
    }
    static void Summon(Form host, TextBox input)
    {
        host.Activate();
        SetForegroundWindow(host.Handle);
        input.Focus();
        Until(() => GetForegroundWindow() == host.Handle && input.Focused, "test host activation");
        Send(host.Handle, chord);
        Until(() => GetForegroundWindow() == editor, "hotkey activation");
        Pump(160);
        if (!Get("Status").Current.Name.Contains("PasteTest"))
            throw new Exception("The test target was not captured.");
        if (!Get("Input").Current.HasKeyboardFocus) throw new Exception("No caret in the input.");
    }

    [STAThread]
    static int Main()
    {
        var host = new Form { Text = "马服输入法 · 临时测试框", Width = 440, Height = 110 };
        var input = new TextBox { Dock = DockStyle.Top, Multiline = true, Height = 60 };
        host.Controls.Add(input);
        Process app = null;
        var backup = new ClipboardBackup();
        string written = null;
        try
        {
            host.Show();
            Pump(180);
            app = Process.Start(new ProcessStartInfo(@".build\Mafu.exe") { UseShellExecute = false });
            Until(() => { app.Refresh(); editor = app.MainWindowHandle; return editor != IntPtr.Zero; }, "first launch", 7000);
            Pump(460);
            root = AutomationElement.FromHandle(editor);
            if (Get("Status").Current.Name.Contains("占用")) throw new Exception("All shortcuts unavailable.");
            string letter = Get("KeyText").Current.Name;
            if (letter.Length != 1 || !"MJKUY".Contains(letter)) throw new Exception("Unexpected key name.");
            Console.WriteLine("Registered Ctrl+Alt+" + letter);
            chord = "^%" + letter.ToLowerInvariant();
            TypeSample("下路没闪，等一下打龙");
            string initial = Get("Choice1").Current.Name;
            Click("NextButton");
            if (initial == Get("Choice1").Current.Name) throw new Exception("Failed to rotate choices.");
            written = Get("Choice1").Current.Name;
            backup.Capture(host.Handle);
            backup.CheckBeforeWrite();
            Click("Choice1");
            Until(() => Clipboard.GetText() == written, "copy candidate");
            backup.NoteWrite(written);
            if (input.Text.Length != 0 || !IsWindowVisible(editor)) throw new Exception("Unexpected standalone paste.");
            Console.WriteLine("PASS standalone generation, refresh and click to copy.");
            Click("TrayButton");
            Until(() => !IsWindowVisible(editor), "tray");
            Summon(host, input);
            TypeSample("别送，草里插眼");
            written = Get("Choice1").Current.Name;
            backup.CheckBeforeWrite();
            Click("Choice1");
            Until(() => input.Text == written, "click paste into test box");
            backup.NoteWrite(written);
            Console.WriteLine("PASS hotkey from tray and click paste.");
            input.Clear();
            Summon(host, input);
            TypeSample("下路没闪，等一下打龙");
            written = Get("Choice2").Current.Name;
            backup.CheckBeforeWrite();
            Send(editor, "^2");
            Until(() => input.Text == written, "keyboard paste into test box");
            backup.NoteWrite(written);
            if (input.Lines.Length != 1 || written.IndexOfAny(new[]{'\r','\n'}) >= 0)
                throw new Exception("Unexpected newline.");
            Console.WriteLine("PASS Ctrl+2, Unicode paste, no Enter.");
            Summon(host, input);
            Send(editor, "{ESC}");
            Until(() => !IsWindowVisible(editor) && GetForegroundWindow() == host.Handle, "cancel");
            if (input.Text != written) throw new Exception("Cancel changed the text.");
            Console.WriteLine("PASS Esc returned with no paste.");
            Summon(host, input);
            SetForegroundWindow(host.Handle);
            Until(() => GetForegroundWindow() == host.Handle, "change focus");
            SetForegroundWindow(editor);
            Until(() => GetForegroundWindow() == editor, "back to editor");
            if (!Get("Status").Current.Name.Contains("仅复制")) throw new Exception("Stale target after activation.");
            Console.WriteLine("PASS target forgotten after focus loss.");
            Click("ExitButton");
            Until(() => app.HasExited, "normal exit");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            if (app != null && !app.HasExited)
            {
                app.Refresh();
                app.CloseMainWindow();
                if (!app.WaitForExit(1000)) app.Kill();
            }
            if (!string.IsNullOrEmpty(written)) backup.NoteWrite(written);
            backup.Dispose();
            host.Dispose();
        }
    }
}
