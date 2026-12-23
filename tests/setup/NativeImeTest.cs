using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// Exercise the installed TSF provider on this disposable form's own thread.
// No global setting changes. Keep the clipboard inaccessible to the control.
internal static class NativeImeTest
{
    [ComImport, Guid("71C6E74C-0F28-11D8-A82A-00065B84435C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IProfileMgr
    {
        [PreserveSig] int Activate(uint kind, ushort lang, ref Guid cls, ref Guid profile, IntPtr hkl, uint options);
        void Deactivate();
        void GetProfile();
        void EnumProfiles();
        void ReleaseInputProcessor();
        void RegisterProfile();
        void UnregisterProfile();
        [PreserveSig] int GetActiveProfile(ref Guid category, out Profile profile);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Profile
    {
        public uint kind;
        public ushort lang;
        public Guid cls, profile, category;
        public IntPtr sub;
        public uint caps;
        public IntPtr layout;
        public uint flags;
    }
    sealed class NoPasteBox : TextBox
    {
        public int PasteCount, ImeCount;
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x302) { PasteCount++; return; } // WM_PASTE
            if (m.Msg == 0x10F) ImeCount++; // WM_IME_COMPOSITION
            base.WndProc(ref m);
        }
    }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint key, uint kind);
    static Guid keyboard = new Guid("34745C63-B2F0-4784-8B67-5E12C8701A31");
    static Guid weasel = new Guid("A3F4CDED-B1E9-41EE-9CA6-7B4D0DE6CB0A");
    static Guid langId = new Guid("EBBDEC02-3DE0-4695-971B-80D9BB6C871E");

    static void Pump(int ms)
    {
        var t = Stopwatch.StartNew();
        do { Application.DoEvents(); Thread.Sleep(6); } while (t.ElapsedMilliseconds < ms);
    }
    static void Hit(Form win, TextBox box, char key)
    {
        if (GetForegroundWindow() != win.Handle || !box.Focused || Control.ModifierKeys != Keys.None)
            throw new Exception("Test window does not have exclusive input focus.");
        byte code = (byte)char.ToUpperInvariant(key);
        byte scan = (byte)MapVirtualKey(code, 0);
        keybd_event(code, scan, 0, UIntPtr.Zero);
        keybd_event(code, scan, 2, UIntPtr.Zero);
        Pump(63);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        var form = new Form { Text = "马头输入法 · Windows 输入法测试", Width = 510, Height = 130,
                            StartPosition = FormStartPosition.CenterScreen };
        var box = new NoPasteBox { Dock = DockStyle.Fill, ShortcutsEnabled = false, Multiline = true };
        form.Controls.Add(box);
        var oldLanguage = InputLanguage.CurrentInputLanguage;
        IProfileMgr mgr = null;
        Profile previous = new Profile();
        bool changed = false;
        try
        {
            form.Show(); form.Activate(); SetForegroundWindow(form.Handle); box.Focus(); Pump(300);
            mgr = (IProfileMgr)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("33C53A50-F456-4884-B049-85FD643ECFED")));
            if (mgr.GetActiveProfile(ref keyboard, out previous) != 0) throw new Exception("Cannot identify previous profile.");
            if (previous.lang != 0x0804)
            {
                foreach (InputLanguage lang in InputLanguage.InstalledInputLanguages)
                    if (lang.Culture.LCID == 0x0804) { InputLanguage.CurrentInputLanguage = lang; break; }
                Pump(250);
            }
            int hr = mgr.Activate(1, 0x0804, ref weasel, ref langId, IntPtr.Zero, 0);
            if (hr != 0) throw new Exception("Weasel activation: 0x" + hr.ToString("X"));
            changed = true;
            Pump(780);
            Profile active;
            if (mgr.GetActiveProfile(ref keyboard, out active) != 0 || active.cls != weasel || active.profile != langId)
                throw new Exception("Mafu is not the current profile on the test form.");
            Console.WriteLine("PASS Windows activated 马头输入法 " + active.profile + " on the test window.");
            uint clip = GetClipboardSequenceNumber();
            const string phrase = "你家里人身体健康", rewrite = "你加里仁身体健康";
            const string spelling = "nijialirenshentijiankang";
            if (args.Length == 1 && args[0] == "-manual")
            {
                var timer = Stopwatch.StartNew();
                while (timer.Elapsed.TotalSeconds < 210 && form.Visible && box.Text != rewrite) Pump(50);
                if (box.Text != rewrite || box.PasteCount != 0 || box.ImeCount == 0)
                    throw new Exception("Manual composition was not completed.");
                Console.WriteLine("PASS " + rewrite + ", paste blocked, IME messages=" + box.ImeCount);
                return 0;
            }
            // Requires the initial one-entry recommendation and default 2+4 layout.
            string[] expect = {phrase, rewrite};
            int[] number = {1, 3};
            for (int i = 0; i < expect.Length; i++)
            {
                box.Clear();
                foreach (char c in spelling) Hit(form, box, c);
                Pump(200);
                Hit(form, box, (char)('0' + number[i])); Pump(300);
                if (box.Text != expect[i]) throw new Exception("Unexpected selection #" + number[i] +
                    " (length " + box.Text.Length + ", ASCII spelling " + box.Text.StartsWith(spelling) + ")");
                Console.WriteLine("PASS " + spelling + " + " + number[i] + " -> " + expect[i]);
            }
            if (clip != GetClipboardSequenceNumber() || box.PasteCount != 0) throw new Exception("Clipboard changed or paste received.");
            Console.WriteLine("PASS no paste and unchanged clipboard. IME messages: " + box.ImeCount);
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
        finally
        {
            if (InputLanguage.CurrentInputLanguage.Handle != oldLanguage.Handle)
                InputLanguage.CurrentInputLanguage = oldLanguage;
            if (changed && previous.kind == 1)
                mgr.Activate(1,previous.lang,ref previous.cls,ref previous.profile,IntPtr.Zero,0);
            Pump(160);
            form.Dispose();
        }
    }
}
