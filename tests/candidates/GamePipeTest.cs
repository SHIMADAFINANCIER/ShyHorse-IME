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
    static SegmentProgress progress;
    static void OnProgress(SegmentProgress sample)
    {
        lock (Sync)
        {
            received++;
            progress = sample;
            Monitor.PulseAll(Sync);
        }
    }
    // Progress and menu packets arrive independently. Earlier prefixes can also
    // produce previews, so wait for the expected text as well as the phase.
    static void ExpectProgress(string phase, int index = 0, string text = "")
    {
        var sw = Stopwatch.StartNew();
        lock (Sync)
        {
            while (true)
            {
                if (phase == null ? progress == null :
                    progress != null && progress.Phase == phase && progress.Index == index &&
                    progress.Total == 2 && progress.Text.Contains(text)) return;
                if (sw.ElapsedMilliseconds >= 1800)
                    throw new Exception("Expected " + (phase ?? "clear") + " " + index + " " + text +
                        ", got " + (progress == null ? "clear" :
                        progress.Phase + " " + progress.Index + "/" + progress.Total + " " + progress.Text));
                Monitor.Wait(Sync, 30);
            }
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
        lock (Sync) Require(received == 0, "An excluded client or disabled filter produced pipe traffic.");
    }
    static void PickFirst(int trigger)
    {
        TypeFixture("xialumeishan", true);
        ExpectProgress("preview", 1, "没闪");
        Press(trigger);
        Require(TakeCommit() == "", "Entering segmented selection committed the phrase.");
        ExpectProgress("pick", 1, "下路");
        var first = CheckMenu("First segment");
        Require(first.Length > 1 && first[0] == "下路" && first[1] == "下鹿", "Wrong first segment choices.");
        Press('2');
        Require(TakeCommit() == "", "First choice was committed before the last selection.");
        ExpectProgress("pick", 2, "没闪");
        var second = CheckMenu("Second segment");
        Require(second.Length > 1 && second[0] == "没闪", "Wrong second segment choices.");
    }

    static void CheckSegments()
    {
        const int Return = 0xff0d, Tab = 0xff09, Escape = 0xff1b, Backspace = 0xff08;
        PickFirst('8');
        Press(' ');
        Require(TakeCommit() == "下鹿", "Expected only the selected first segment.");
        Require(CheckMenu("Selection complete").Length == 0, "Segment menu remained open.");
        ExpectProgress("sent", 1, "下鹿");
        Require(RimeProcessKey(session, Return, 0) == 0 && TakeCommit() == "",
                "Enter should pass through without a commit.");
        ExpectProgress("ready", 2, "没闪");
        // The game can reopen chat without delivering another Return to Rime.
        Press(' ');
        Require(TakeCommit() == "没闪", "Space did not retrieve the remaining segment.");
        ExpectProgress("done", 2, "没闪");
        Require(CheckMenu("After last segment").Length == 0, "Space opened a spurious candidate.");
        RimeProcessKey(session, Return, 0);
        Require(TakeCommit() == "", "A completed queue replayed input.");
        Console.WriteLine("PASS preview, per-segment selection, Enter passthrough and Space retrieval");

        PickFirst(Tab);
        Press(Backspace);
        ExpectProgress("pick", 1, "下路");
        Require(TakeCommit() == "" && CheckMenu("Previous part").First() == "下路", "Backspace did not rewind.");
        Press(Backspace);
        ExpectProgress("preview", 1, "没闪");
        Require(TakeCommit() == "" && CheckMenu("Full phrase").First() == "下路没闪", "Missing original phrase.");
        Press('8');
        ExpectProgress("pick", 1, "下路");
        Press(Escape);
        Require(TakeCommit() == "", "Escape committed a partial selection.");
        Require(CheckMenu("Cancelled selection").Length == 0, "Escape left a segment menu.");
        ExpectProgress(null);

        PickFirst('8');
        Press(' ');
        Require(TakeCommit() == "下鹿", "Missing first segment before cancellation.");
        Require(RimeProcessKey(session, Return, 0) == 0, "Enter was consumed.");
        ExpectProgress("ready", 2, "没闪");
        RimeProcessKey(session, Escape, 0);
        ExpectProgress(null);
        Require(TakeCommit() == "", "Escape committed a queued segment.");
        RimeProcessKey(session, ' ', 0);
        var afterCancel = TakeCommit();
        Require(afterCancel == "" || afterCancel == " ", "Stale segment after Escape.");

        for (int index = 1; index <= 7; index++)
        {
            var menu = TypeFixture("a", true);
            Require(menu.Length >= index, "Missing pinyin candidate " + index);
            Choose(menu, index);
            CheckMenu("Ordinary numeric selection");
        }
        Console.WriteLine("PASS Tab entry, Backspace, Escape during selection and retrieval, normal keys 1-7");
    }
    static void Run(string channel, bool enabled)
    {
        RimeSetProperty(session, "client_type", "tsf");
        var pipe = new CandidatePipe(channel, OnMenu, OnProgress);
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
            CheckSegments();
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
