using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Matou;

// Runs a private librime session. No game process, live keystrokes or real
// user dictionaries are involved. Public C ABI: librime/src/rime_api.h.
internal static class GamePipeTest
{
    [StructLayout(LayoutKind.Sequential)]
    struct Traits
    {
        public int Size;
        public IntPtr Shared, User, Name, Code, Version, App, Modules;
        public int LogLevel;
        public IntPtr LogDir, Prebuilt, Staging;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Composition { public int Length, Cursor, Start, End; public IntPtr Preedit; }
    [StructLayout(LayoutKind.Sequential)]
    struct Menu
    {
        public int Size, Page, Last, Highlight, Count;
        public IntPtr Candidates, Keys;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Candidate { public IntPtr Text, Note, Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    struct Context
    {
        public int Size;
        public Composition Composition;
        public Menu Menu;
        public IntPtr Preview, Labels;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Commit { public int Size; public IntPtr Text; }

    private const string Dll = "rime.dll";
    [DllImport(Dll)] static extern void RimeSetup(ref Traits traits);
    [DllImport(Dll)] static extern void RimeInitialize(IntPtr traits);
    [DllImport(Dll)] static extern int RimeStartMaintenance(int fullCheck);
    [DllImport(Dll)] static extern void RimeJoinMaintenanceThread();
    [DllImport(Dll)] static extern IntPtr RimeCreateSession();
    [DllImport(Dll)] static extern int RimeSelectSchema(IntPtr id, string schema);
    [DllImport(Dll)] static extern void RimeSetProperty(IntPtr id, string key, string value);
    [DllImport(Dll)] static extern int RimeProcessKey(IntPtr id, int key, int mask);
    [DllImport(Dll)] static extern int RimeGetContext(IntPtr id, ref Context context);
    [DllImport(Dll)] static extern int RimeFreeContext(ref Context context);
    [DllImport(Dll)] static extern int RimeGetCommit(IntPtr id, ref Commit commit);
    [DllImport(Dll)] static extern int RimeFreeCommit(ref Commit commit);
    [DllImport(Dll)] static extern void RimeClearComposition(IntPtr id);
    [DllImport(Dll)] static extern int RimeDestroySession(IntPtr id);
    [DllImport(Dll)] static extern void RimeFinalize();

    static readonly List<IntPtr> Strings = new List<IntPtr>();
    static IntPtr Utf8(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text + '\0');
        IntPtr value = Marshal.AllocHGlobal(bytes.Length);
        Strings.Add(value);
        Marshal.Copy(bytes, 0, value, bytes.Length);
        return value;
    }
    static string Read(IntPtr p)
    {
        if (p == IntPtr.Zero) return "";
        int length = 0;
        while (Marshal.ReadByte(p, length) != 0) length++;
        var bytes = new byte[length];
        Marshal.Copy(p, bytes, 0, length);
        return Encoding.UTF8.GetString(bytes);
    }
    static void Require(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    // The active page exposed by RimeGetContext is the reference. Read native
    // memory only on the test thread, and copy pipe events under a separate lock.
    static string[] Native(out int highlight)
    {
        var ctx = new Context { Size = Marshal.SizeOf(typeof(Context)) - sizeof(int) };
        Require(RimeGetContext(session, ref ctx) != 0, "No engine context.");
        try
        {
            var menu = ctx.Menu;
            var values = new string[menu.Count];
            highlight = menu.Count == 0 ? -1 : menu.Highlight;
            for (int i = 0; i < menu.Count; ++i)
            {
                var p = IntPtr.Add(menu.Candidates, i * Marshal.SizeOf(typeof(Candidate)));
                values[i] = Read(((Candidate)Marshal.PtrToStructure(p, typeof(Candidate))).Text);
            }
            return values;
        }
        finally { RimeFreeContext(ref ctx); }
    }
    static IntPtr session;
    static readonly object Sync = new object();
    static int received, selected = -1;
    static string[] rows = new string[0];
    static int samples;
    static DiagnosticSample last;
    static void OnDiagnostic(DiagnosticSample sample)
    {
        lock (Sync)
        {
            samples++;
            last = sample;
            Monitor.PulseAll(Sync);
        }
    }
    // Never run native code while holding the lock used by the pipe reader.
    // A key can produce both an initial observation and a composition update.
    static int ExpectSample(string key, int enters, bool composing, bool retained)
    {
        var sw = Stopwatch.StartNew();
        lock (Sync)
        {
            while (samples == 0 || last.Key != key || last.EnterCount != enters ||
                   last.Composing != composing || last.Retained != retained)
            {
                if (sw.ElapsedMilliseconds >= 1800)
                    throw new Exception("Expected diagnostic " + key + "/" + enters + "/" + composing +
                        "/" + retained + ", received " + (samples == 0 ? "none" :
                        last.Key + "/" + last.EnterCount + "/" + last.Composing + "/" + last.Retained));
                Monitor.Wait(Sync, 30);
            }
            return last.Session;
        }
    }
    static void OnMenu(int index, string[] data)
    {
        lock (Sync)
        {
            received++;
            selected = index;
            rows = data == null ? null : data.ToArray();
            Monitor.PulseAll(Sync);
        }
    }
    static string[] CheckMenu(string label)
    {
        int index;
        string[] expected = Native(out index);
        var sw = Stopwatch.StartNew();
        lock (Sync)
        {
            while (selected != index || rows == null || !rows.SequenceEqual(expected))
            {
                Require(sw.ElapsedMilliseconds < 1400,
                    label + ": latest event did not match RimeGetContext, wanted " + expected.Length +
                    " rows / " + index + ", got " + (rows == null ? -1 : rows.Length) + " / " + selected);
                Monitor.Wait(Sync, 30);
            }
        }
        return expected;
    }
    static string TakeCommit()
    {
        var cm = new Commit { Size = Marshal.SizeOf(typeof(Commit)) - sizeof(int) };
        if (RimeGetCommit(session, ref cm) == 0) return "";
        try { return Read(cm.Text); }
        finally { RimeFreeCommit(ref cm); }
    }
    static void Press(int key)
    {
        Require(RimeProcessKey(session, key, 0) != 0, "Unhandled synthetic key " + key);
    }
    static string[] TypeFixture(string phrase, bool compare)
    {
        foreach (char c in phrase)
        {
            Press(c);
            Require(TakeCommit().Length == 0, "Committed before a selection.");
            if (compare) CheckMenu("Incremental spelling");
        }
        int unused;
        var menu = Native(out unused);
        if (phrase == "xialumeishan")
            Require(menu.Length == 7 && menu[0] == "下路没闪" && menu[1] == "下鹿没闪" && menu[2] == "下路没⚡",
                "The fixture did not load the expected Mafu menu.");
        return menu;
    }
    static void Choose(string[] menu, int number)
    {
        Press('0' + number);
        Require(TakeCommit() == menu[number - 1], "Wrong candidate committed.");
    }
    static void CheckLiteral(string text, bool compare, bool cancel)
    {
        var menu = TypeFixture(text, compare);
        Require(menu.Length > 0 && menu[0] == text, "Missing literal candidate for " + text);
        Press(cancel ? 0xff1b : ' ');
        Require(TakeCommit() == (cancel ? "" : text), "Unexpected literal commit for " + text);
        if (compare) Require(CheckMenu("Closed " + text).Length == 0, "Literal menu remained open.");
    }
    static void NoEvents()
    {
        Thread.Sleep(120);
        lock (Sync) Require(received == 0 && samples == 0, "An excluded client or disabled filter produced pipe traffic.");
    }
    static void CheckDiagnostics()
    {
        const int Return = 0xff0d, KeypadEnter = 0xff8d, Escape = 0xff1b, Release = 0x40000000, Caps = 2;
        Require(RimeProcessKey(session, Return, 0) == 0 && TakeCommit() == "",
                "Idle Enter must pass through without submitting text.");
        int first = ExpectSample("enter", 1, false, false);
        Require(CheckMenu("Idle Enter").Length == 0, "Idle Enter created a candidate.");
        RimeProcessKey(session, Return, Release);
        Press('a');
        Require(ExpectSample("letter", 1, true, true) == first, "Enter release changed counter or session.");
        Require(CheckMenu("Key after Enter").Length > 0, "Diagnostics suppressed pinyin.");
        Press(Escape);
        Require(ExpectSample("escape", 1, false, true) == first && TakeCommit() == "",
                "Escape lost the session or committed text.");
        Require(CheckMenu("Cancel diagnostic").Length == 0, "Escape did not hide candidates.");

        // A lock-modified Return is redispatched within Rime. Count it exactly once.
        Require(RimeProcessKey(session, 'A', Caps) != 0, "Caps Lock letter not consumed.");
        ExpectSample("letter", 1, true, true);
        Require(RimeProcessKey(session, Return, Caps) != 0 && TakeCommit() == "A",
                "Diagnostic observer interfered with Caps Lock Return.");
        Require(ExpectSample("enter", 2, false, true) == first, "Session changed on commit.");
        Require(RimeProcessKey(session, KeypadEnter, 0) == 0 && TakeCommit() == "",
                "Idle keypad Enter must also pass through.");
        Require(ExpectSample("keypad", 3, false, true) == first, "Keypad Enter changed session.");

        var original = session;
        var second = RimeCreateSession();
        Require(second != IntPtr.Zero && second != original, "Second session unavailable.");
        try
        {
            session = second;
            Require(RimeSelectSchema(second, "mafu") != 0, "Second schema selection failed.");
            RimeSetProperty(second, "client_type", "tsf");
            RimeSetProperty(second, "client_app", "league of legends.exe");
            Press('7');
            Require(ExpectSample("digit", 0, true, false) != first, "New session reused a diagnostic ID.");
            Press(Escape);
            ExpectSample("escape", 0, false, true);
            Require(CheckMenu("Second session").Length == 0 && TakeCommit() == "", "Second session not cleared.");
        }
        finally
        {
            session = original;
            RimeDestroySession(second);
        }
        Press('a');
        Require(ExpectSample("letter", 3, true, true) == first, "Original session's test cache changed.");
        Press(Escape);
        ExpectSample("escape", 3, false, true);
        Require(CheckMenu("Resume first session").Length == 0 && TakeCommit() == "", "Session restore failed.");
        Console.WriteLine("PASS idle Enter, release, composition, Caps Lock, keypad, cache and session isolation");
    }
    static void Run(string channel, bool enabled)
    {
        RimeSetProperty(session, "client_type", "tsf");
        var pipe = new CandidatePipe(channel, OnMenu, OnDiagnostic);
        try
        {
            pipe.Start();
            if (!enabled)
            {
                RimeSetProperty(session, "client_app", "league of legends.exe");
                RimeProcessKey(session, 0xff0d, 0);
                Choose(TypeFixture("xialumeishan", false), 2);
                CheckLiteral("A1", false, false);
                NoEvents();
                Console.WriteLine("PASS disabled channel: no events, native selection still works");
                return;
            }
            foreach (var app in new[] { "", "notepad.exe", "LeagueClientUx.exe", "otherleague of legends.exe" })
            {
                RimeSetProperty(session, "client_app", app);
                RimeProcessKey(session, 0xff0d, 0);
                Choose(TypeFixture("xialumeishan", false), 2);
            }
            NoEvents();
            Console.WriteLine("PASS no events from desktop apps, unknown apps or the client lobby");
            RimeSetProperty(session, "client_app", @"C:\Demo\Game\League of Legends.exe");
            CheckDiagnostics();
            var page = TypeFixture("xialumeishan", true);
            Press(0xff54); CheckMenu("Down");
            Require(selected == 1, "Down did not change selection.");
            Press(0xff52); CheckMenu("Up");
            Require(selected == 0, "Up did not restore selection.");
            Press(0xff56); Require(!CheckMenu("PageDown").SequenceEqual(page), "Page did not change.");
            Press(0xff55); Require(CheckMenu("PageUp").SequenceEqual(page), "Original page missing.");
            Press(0xff1b);
            Require(CheckMenu("Esc").Length == 0 && TakeCommit().Length == 0, "Escape did not cancel.");
            Console.WriteLine("PASS order, highlighting, paging and Escape match the native engine");
            RimeSetProperty(session, "client_app", "league of legends.exe");
            CheckLiteral("A", true, false);
            CheckLiteral("ABC", true, true);
            CheckLiteral("1", true, true);
            CheckLiteral("123", true, false);
            CheckLiteral("A1", true, false);
            Console.WriteLine("PASS uppercase, digits and mixed literal candidates, Space and Escape");
            Choose(TypeFixture("xialumeishan", true), 3);
            Require(CheckMenu("Committed").Length == 0, "Menu remained after commit.");
            TypeFixture("biesongcaolichayan", true);
            RimeClearComposition(session);
            Require(CheckMenu("Cleared").Length == 0, "Menu remained after clearing.");
            Console.WriteLine("PASS Unicode commit, hide and subsequent composition");
            // The reader may exit during composition, not just between words.
            TypeFixture("xia", true);
        }
        finally { pipe.Dispose(); }
        Choose(TypeFixture("lumeishan", false), 2);
        Choose(TypeFixture("xialumeishan", false), 2);
        Console.WriteLine("PASS native selection after reader exit and with no listener");
    }
    public static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        bool initialized = false;
        // A broken reader must fail the isolated test instead of hanging the build.
        var watchdog = new Timer(_ => { Console.Error.WriteLine("Game menu test timed out."); Environment.Exit(2); },
                                 null, 60000, Timeout.Infinite);
        try
        {
            var traits = new Traits {
                Size = Marshal.SizeOf(typeof(Traits)) - sizeof(int), Shared = Utf8(args[0]), User = Utf8(args[1]),
                Name = Utf8("Mafu menu test"), Code = Utf8("mafu-test"), Version = Utf8("1.0"),
                App = Utf8("rime.mafu-test"), LogLevel = 2, LogDir = Utf8("")
            };
            RimeSetup(ref traits);
            RimeInitialize(IntPtr.Zero);
            initialized = true;
            if (RimeStartMaintenance(1) != 0) RimeJoinMaintenanceThread();
            session = RimeCreateSession();
            Require(session != IntPtr.Zero && RimeSelectSchema(session, "mafu") != 0, "Mafu schema unavailable.");
            Run(args[2], args[3] == "enabled");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        finally
        {
            if (session != IntPtr.Zero) RimeDestroySession(session);
            if (initialized) RimeFinalize();
            foreach (var p in Strings) Marshal.FreeHGlobal(p);
            watchdog.Dispose();
        }
    }
}
