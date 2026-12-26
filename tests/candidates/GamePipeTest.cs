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
    static int received, progressShown, selected = -1;
    static string[] rows = new string[0];
    static CandidateMenu page;
    static SegmentProgress progress;
    static void OnProgress(SegmentProgress sample)
    {
        lock (Sync)
        {
            received++;
            progress = sample;
            if (sample != null) progressShown++;
            Monitor.PulseAll(Sync);
        }
    }
    // Menu and progress packets arrive independently. Match the full state
    // so a stale selection cannot satisfy a later check.
    static void ExpectProgress(string phase, int index = 0, string text = "", string detail = null, int total = 2)
    {
        var sw = Stopwatch.StartNew();
        lock (Sync)
        {
            while (true)
            {
                if (phase == null ? progress == null :
                    progress != null && progress.Phase == phase && progress.Index == index &&
                    progress.Total == total && progress.Text == text &&
                    (detail == null || progress.Detail == detail)) return;
                if (sw.ElapsedMilliseconds >= 1800)
                    throw new Exception("Expected " + (phase ?? "clear") + " " + index + " " + text +
                        ", got " + (progress == null ? "clear" :
                        progress.Phase + " " + progress.Index + "/" + progress.Total + " " +
                        progress.Text + " [" + progress.Detail + "]"));
                Monitor.Wait(Sync, 30);
            }
        }
    }
    static void OnMenu(int index, CandidateMenu data)
    {
        lock (Sync)
        {
            received++;
            selected = index;
            page = data;
            rows = data == null ? new string[0] : data.Rows.Select(r => r.Text).ToArray();
            Monitor.PulseAll(Sync);
        }
    }
    static string[] CheckMenu(string label, string spelling = null)
    {
        int index;
        string[] expected = Native(out index);
        WaitForMenu(label, index, expected, spelling);
        return expected;
    }
    static void WaitForMenu(string label, int index, string[] expected, string spelling = null)
    {
        var sw = Stopwatch.StartNew();
        lock (Sync)
        {
            // Consecutive prefixes can have identical candidates. Wait for the
            // requested spelling too before checking that page's metadata.
            while (selected != index || rows == null || !rows.SequenceEqual(expected) ||
                   (spelling != null && (page == null || page.Spelling != spelling)))
            {
                Require(sw.ElapsedMilliseconds < 1400,
                    label + ": unexpected panel menu, wanted " + expected.Length +
                    " rows / " + index + ", got " + (rows == null ? -1 : rows.Length) + " / " + selected +
                    (spelling == null ? "" : ", wanted " + spelling + ", got " + (page == null ? "" : page.Spelling)));
                Monitor.Wait(Sync, 30);
            }
        }
    }
    static string TakeCommit()
    {
        var cm = new Commit { Size = Marshal.SizeOf(typeof(Commit)) - sizeof(int) };
        if (RimeGetCommit(session, ref cm) == 0) return "";
        try { return Read(cm.Text); }
        finally { RimeFreeCommit(ref cm); }
    }
    static void Press(int key, int mask = 0)
    {
        Require(RimeProcessKey(session, key, mask) != 0, "Unhandled synthetic key " + key + " mask " + mask);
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
        Require(menu.Length <= 6, "A candidate page must have at most six rows.");
        if (phrase == "xialumeishan" && compare)
        {
            RequireMixed(menu);
            RequireMetadata("xia lu mei shan", "WPFSFS", "mei shan");
        }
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
    static void RequireMixed(string[] menu)
    {
        Require(menu.SequenceEqual(new[] { "下路没闪", "下路", "下路没⚡", "下鹿", "下鹿没闪", "夏路" }),
            "Unexpected 2+4 menu: " + string.Join(", ", menu));
    }
    static void RequireMetadata(string spelling, string kinds, string remaining)
    {
        lock (Sync)
        {
            Require(page.Spelling == spelling, "Unexpected spelling: " + page.Spelling);
            string actual = string.Concat(page.Rows.Select(r => r.Kind));
            Require(actual == kinds, "Unexpected row types: " + actual + " instead of " + kinds);
            foreach (var row in page.Rows)
            {
                bool prefix = row.Kind == "P" || row.Kind == "S";
                Require(row.Tail == (prefix ? remaining : ""), "Wrong remaining spelling for " + row.Text);
            }
        }
    }
    static void Pick(string[] menu, string word)
    {
        int i = Array.IndexOf(menu, word);
        Require(i >= 0 && i < 6, "Candidate unavailable: " + word + " in " + string.Join(", ", menu));
        Press('1' + i);
        Require(TakeCommit() == "", "Premature commit when selecting " + word);
    }
    static void ConfirmPhrase()
    {
        var first = TypeFixture("xialumeishan", true);
        RequireMixed(first);
        ExpectProgress(null);
        Pick(first, "下鹿");
        ExpectProgress("pick", 1, "meishan", "下鹿");
        Pick(CheckMenu("Remaining spelling"), "没闪");
        ExpectProgress("autoConfirm", 2, "下鹿｜没闪", "下鹿没闪");
        // Confirmation replaces the game menu, even if the native preedit still exists.
        WaitForMenu("Confirmation", -1, new string[0]);
    }

    static void CheckSegments()
    {
        const int Return = 0xff0d, Tab = 0xff09, Escape = 0xff1b, Backspace = 0xff08;
        foreach (int i in new[] { 1, 3, 5 })
        {
            var menu = TypeFixture("xialumeishan", true);
            RequireMixed(menu);
            Choose(menu, i);
            Require(CheckMenu("Whole selection").Length == 0, "Complete candidate left a menu.");
            ExpectProgress(null);
        }
        // Neither of 0.4's shortcuts may start selection before a prefix is chosen.
        foreach (int key in new[] { (int)'8', Tab })
        {
            TypeFixture("xialumeishan", true);
            RimeProcessKey(session, key, 0);
            CheckMenu("Before prefix selection");
            Require(TakeCommit() == "", "Shortcut unexpectedly committed before a prefix was chosen.");
            RimeClearComposition(session);
            CheckMenu("Clear initial spelling");
        }
        lock (Sync) Require(progressShown == 0, "Progress appeared before a prefix was chosen.");
        // Select by text: the ranker may interleave whole and partial rewrites.
        foreach (var pair in new[] {
            new { Prefix = "下路", Ending = "没闪" },
            new { Prefix = "下鹿", Ending = "没⚡" },
            new { Prefix = "夏路", Ending = "梅闪" }
        })
        {
            var menu = TypeFixture("xialumeishan", true);
            Pick(menu, pair.Prefix);
            ExpectProgress("pick", 1, "meishan", pair.Prefix);
            var rest = CheckMenu("After prefix " + pair.Prefix);
            Require(rest.SequenceEqual(new[] { "没闪", "没", "没⚡", "梅", "梅闪", "莓" }),
                    "Unexpected remaining menu: " + string.Join(", ", rest));
            RequireMetadata(pair.Prefix + " mei shan", "WPRSRS", "shan");
            Pick(rest, pair.Ending);
            bool rewritten = pair.Prefix != "下路" || pair.Ending != "没闪";
            ExpectProgress(rewritten ? "autoConfirm" : "confirm", 2,
                pair.Prefix + "｜" + pair.Ending, pair.Prefix + pair.Ending);
            if (rewritten)
                CheckQueue(new[] { pair.Prefix, pair.Ending }, ' ');
            else
            {
                Press(' ');
                Require(TakeCommit() == pair.Prefix + pair.Ending, "Space changed an all-normal selection.");
                ExpectProgress(null);
            }
            CheckMenu("Confirmed via Space");
        }
        Console.WriteLine("PASS 2+4 mixed display metadata, whole keys 1/3/5 and prefix keys 2/4/6");
        ConfirmPhrase();
        Require(RimeProcessKey(session, Return, 0) == 0 && TakeCommit() == "下鹿没闪",
                "Enter should release the entire selection and pass through.");
        ExpectProgress(null);
        Require(CheckMenu("Whole Return").Length == 0, "Menu remained after Enter.");
        Console.WriteLine("PASS direct whole candidates, mixed prefixes and confirmed whole Return");

        ConfirmPhrase();
        Press(Tab);
        Require(TakeCommit() == "下鹿", "Tab should commit only the chosen first segment.");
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
        Console.WriteLine("PASS Tab after confirmation, Enter passthrough and Space retrieval");

        ConfirmPhrase();
        Press(Backspace);
        ExpectProgress("pick", 1, "meishan", "下鹿");
        Require(TakeCommit() == "" && CheckMenu("Undo last choice").Contains("没闪"), "Undo did not restore suffix.");
        Press(Backspace);
        ExpectProgress(null);
        var full = CheckMenu("Undo prefix");
        Require(TakeCommit() == "" && full.First() == "下路没闪", "Missing original phrase.");
        RequireMixed(full);
        Pick(full, "下鹿");
        ExpectProgress("pick", 1, "meishan", "下鹿");
        Press(Escape);
        Require(TakeCommit() == "", "Escape committed a partial selection.");
        Require(CheckMenu("Cancelled selection").Length == 0, "Escape left a segment menu.");
        ExpectProgress(null);

        ConfirmPhrase();
        Press(Escape);
        Require(TakeCommit() == "", "Escape committed the confirmation.");
        ExpectProgress(null);
        Require(CheckMenu("Cancelled confirmation").Length == 0, "Confirmation was not cleared.");

        ConfirmPhrase();
        Press(Tab);
        Require(TakeCommit() == "下鹿", "Missing first segment before cancellation.");
        Require(RimeProcessKey(session, Return, 0) == 0, "Enter was consumed.");
        ExpectProgress("ready", 2, "没闪");
        RimeProcessKey(session, Escape, 0);
        ExpectProgress(null);
        Require(TakeCommit() == "", "Escape committed a queued segment.");
        RimeProcessKey(session, ' ', 0);
        var afterCancel = TakeCommit();
        Require(afterCancel == "" || afterCancel == " ", "Stale segment after Escape.");

        for (int index = 1; index <= 6; index++)
        {
            var menu = TypeFixture("a", true);
            Require(menu.Length >= index, "Missing pinyin candidate " + index);
            lock (Sync) Require(page.Rows.All(r => r.Kind == "N"), "Unnecessary groups on a plain page.");
            Choose(menu, index);
            CheckMenu("Ordinary numeric selection");
        }
        Console.WriteLine("PASS Backspace, Escape during selection, confirmation and retrieval, normal keys 1-6");
    }
    static void CheckPackets()
    {
        int index;
        const string sample = "V\t0\txia lu\tW\t下路\t";
        var rich = CandidateMenu.Parse(sample, out index);
        Require(rich != null && index == 0 && rich.Spelling == "xia lu" &&
                rich.Rows[0].Kind == "W" && rich.Rows[0].Tail == "", "Empty final tail was dropped.");
        Require(rich.AutoCount == 0, "Legacy menu suggested an automatic split.");
        const string automatic = "A\t0\txia lu\t2\t下｜鹿\t1\tW\t下路\t\tF\t下鹿\t";
        var preview = CandidateMenu.Parse(automatic, out index);
        Require(preview != null && index == 0 && preview.AutoCount == 2 && preview.AllowOriginal &&
                preview.AutoPreview == "下｜鹿" && preview.Rows.Length == 2 && preview.Rows[1].Text == "下鹿",
                "Invalid automatic menu or candidate offset.");
        var mixed = CandidateMenu.Parse(automatic.Replace("\t1\tW", "\t0\tW"), out index);
        Require(mixed != null && !mixed.AllowOriginal, "Original shortcut exposed after a partial choice.");
        var confirm = SegmentProgress.Parse("P\tautoConfirm\t2\t2\t下｜鹿\t下鹿");
        Require(confirm != null && confirm.Phase == "autoConfirm" && confirm.Index == 2 &&
                SegmentProgress.Parse("P\tautoConfirm\t1\t2\t下｜鹿\t下鹿") == null,
                "Invalid automatic confirmation phase or index.");
        var old = CandidateMenu.Parse("M\t6\t一\t二\t三\t四\t五\t六\t七", out index);
        Require(old != null && index == 6 && old.Rows.Length == 7 &&
                old.Rows.All(r => r.Kind == "N" && r.Tail == ""), "Incompatible legacy menu.");
        foreach (string invalid in new[] {
            "V\t0\txia", "V\t1\txia\tW\t下\t", "V\t0\txia\tW\t下", "V\t0\txia\tZ\t下\t",
            "V\t0\txia\tN\t\t", "V\t0\txia\tS\t下\tlu\u2028", "V\t0\txia\r\tW\t下\t",
            sample + new string('a', 513), "V\t0\t" + new string('a', 513) + "\tN\t下\t",
            "V\t0\txia\tN\t" + new string('a', 1537) + "\t",
            sample + string.Concat(Enumerable.Repeat("\tN\t下\t", 6)), sample + "\t",
            automatic.Replace("\t2\t", "\t49\t"), automatic.Replace("\t1\tW", "\t2\tW"),
            automatic.Replace("下｜鹿", ""), automatic.Replace("下｜鹿", "下\r鹿"),
            automatic.Substring(0, automatic.Length-1)
        })
            Require(CandidateMenu.Parse(invalid, out index) == null, "Accepted malformed menu.");
        Console.WriteLine("PASS bounded rich packets, empty tail, legacy fallback and invalid data");
    }
    static void CheckQueue(string[] parts, int firstKey, int mask = 0)
    {
        const int Return = 0xff0d;
        for (int i = 0; i < parts.Length; ++i)
        {
            int key = i == 0 ? firstKey : ' ';
            Press(key, mask);
            Require(TakeCommit() == parts[i], "Segment " + (i+1) + " did not match the preview: " + parts[i]);
            RimeProcessKey(session, key, 0x40000000 | mask);
            Require(TakeCommit() == "", "Key release committed extra text.");
            bool last = i+1 == parts.Length;
            ExpectProgress(last ? "done" : "sent", i+1, parts[i], last ? "" : parts[i+1], parts.Length);
            Require(CheckMenu("Segment submitted").Length == 0, "Menu remained after a segment.");
            Require(RimeProcessKey(session, Return, mask) == 0 && TakeCommit() == "",
                "Sending a segment should pass Enter through without extra text.");
            if (last) break;
            ExpectProgress("ready", i+2, parts[i+1], "", parts.Length);
            Require(RimeProcessKey(session, Return, mask) == 0 && TakeCommit() == "",
                "Reopening chat should not insert the next segment.");
        }
    }

    static void CheckNormalCounts(string channel, string user)
    {
        const string source = "你家里人身体健康", rewrite = "你+里人身体健康";
        const string raw = "nijialirenshentijiankang";
        var parts = new[] { "你", "+", "里人", "身体健康" };
        string preview = string.Join("｜", parts);
        const string entry = "T\t" + source + "\t" + raw + "\nW\t" + source + "\t" + rewrite;
        var file = Path.Combine(user, "matou-user.tsv");
        Require(!File.Exists(file), "Expected an isolated, empty user profile.");
        RimeSetProperty(session, "client_type", "tsf");
        RimeSetProperty(session, "client_app", "league of legends.exe");
        using (var pipe = new CandidatePipe(channel, OnMenu, OnProgress))
        {
            pipe.Start();
            // Inspect the release without a profile, an old profile with no
            // preference, and every supported quota in the same live session.
            for (int mode = -1; mode <= 6; ++mode)
            {
                int count = mode <= 0 ? 2 : mode;
                if (mode >= 0)
                {
                    string pref = mode == 0 ? "" : "N\t" + count + "\n";
                    File.WriteAllText(file, "MATOU1\n" + pref + entry + "\n", new UTF8Encoding(false));
                }
                string[] menu = TypeFixture(raw, false);
                CheckMenu("Configured ordinary quota " + mode, "ni jia li ren shen ti jian kang");
                lock (Sync)
                {
                    Require(menu.Length == 6 && menu[0] == source && menu.Distinct().Count() == 6,
                        "Missing normal fallback or unexpected duplicate");
                    for (int i = 0; i < menu.Length; ++i)
                    {
                        var row = page.Rows[i];
                        Require(i == count ? row.Kind == "F" && row.Text == rewrite :
                            row.Kind == "N" || row.Kind == "P" || row.Kind == "W",
                            "Incorrect rewrite position for quota " + count);
                    }
                }
                if (mode == -1)
                {
                    string[] displayed;
                    lock (Sync)
                    {
                        Require(page.AutoCount == 4 && page.AutoPreview == preview && page.AllowOriginal,
                            "Missing default Space preview or original shortcut.");
                        displayed = page.AutoPreview.Split('｜');
                    }
                    // The first Space must submit the advertised first part, even
                    // though the original sentence is still the highlighted row.
                    CheckQueue(displayed, ' ');
                    // Hold Shift across both the send and reopen events for every piece.
                    const int ShiftL = 0xffe1, Shift = 1, Release = 0x40000000;
                    TypeFixture(raw, true);
                    RimeProcessKey(session, ShiftL, 0);
                    CheckQueue(displayed, ' ', Shift);
                    RimeProcessKey(session, ShiftL, Release);
                    Require(TakeCommit() == "", "Releasing Shift inserted text.");
                    Console.WriteLine("PASS held Shift: all-chat Enter passthrough, Space and four-piece panel progress");
                    Choose(TypeFixture(raw, true), 1);
                    Require(CheckMenu("Original selection").Length == 0, "Original left a queued segment.");
                    foreach (int key in new[] { (int)' ', 0xff09 })
                    {
                        Pick(TypeFixture(raw, true), rewrite);
                        ExpectProgress("autoConfirm", 4, preview, rewrite, 4);
                        WaitForMenu("Selected rewrite", -1, new string[0]);
                        CheckQueue(parts, key);
                    }
                    Console.WriteLine("PASS direct Space matches preview, 1 original, 3+Space, 3+Tab and manual sends");
                }
                else if (count < 6)
                    // A personal profile can override the same rewrite without any cuts.
                    Choose(menu, count + 1);
                else Press(0xff1b);
                Require(CheckMenu("Closed configured menu").Length == 0 && TakeCommit() == "",
                    "Unexpected extra commit after closing configured menu");
            }
            // Use exactly the same preset for each toggle to rule out a missing
            // dictionary or empty segmentation as the reason for normal Space.
            foreach (string pref in new[] { "A\t0\n", "N\t6\n", "" })
            {
                File.WriteAllText(file, "MATOU1\n" + pref + entry + "\t" + string.Join("\t", parts) + "\n",
                    new UTF8Encoding(false));
                string[] menu = TypeFixture(raw, true);
                Require(menu[0] == source && menu.Contains(rewrite) == (pref != "N\t6\n"),
                    "Toggle incorrectly changed rewrite visibility.");
                if (pref.Length == 0)
                {
                    lock (Sync) Require(page.AutoCount == 4 && page.AutoPreview == preview && page.AllowOriginal,
                        "A profile without the new preference should default to auto.");
                    CheckQueue(parts, ' ');
                    continue;
                }
                lock (Sync) Require(page.AutoCount == 0 && string.IsNullOrEmpty(page.AutoPreview),
                    "Disabled automatic segmentation left a preview.");
                Press(' ');
                Require(TakeCommit() == source && CheckMenu("Normal Space").Length == 0,
                    "Normal Space must commit the original when auto is off or the quota is 6+0.");
                if (pref == "A\t0\n")
                {
                    Pick(TypeFixture(raw, true), rewrite);
                    ExpectProgress("confirm", 4, preview, rewrite, 4);
                    Press(' ');
                    Require(TakeCommit() == rewrite && CheckMenu("Manual whole commit").Length == 0,
                        "Disabled auto must retain the old selected-rewrite Space behavior.");
                    ExpectProgress(null);
                }
            }
            Console.WriteLine("PASS disabled auto, 6+0 and old profile with preset segments");

            // Quick input bypasses the candidate menu, but uses the same progress packets.
            File.WriteAllText(file, "MATOU1\nQ\t1\t下路没闪\t等我\t一起抓\nQ\t2\t集合\n", new UTF8Encoding(false));
            CheckQueue(new[] { "下路没闪", "等我", "一起抓" }, '1');
            CheckQueue(new[] { "集合" }, '2');
            CheckQueue(new[] { "下路没闪", "等我", "一起抓" }, '!', 1);
            Console.WriteLine("PASS quick-key single and multipart progress in team and all chat without a menu");
        }
        Console.WriteLine("PASS release and old-profile defaults, normal quotas 1-6, fallback and rewrite positions");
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
                var menu = TypeFixture("xialumeishan", false);
                RequireMixed(menu);
                Choose(menu, 3);
                CheckLiteral("A1", false, false);
                NoEvents();
                Console.WriteLine("PASS disabled channel: no events, native selection still works");
                return;
            }
            foreach (var app in new[] { "", "notepad.exe", "LeagueClientUx.exe", "otherleague of legends.exe" })
            {
                RimeSetProperty(session, "client_app", app);
                RimeProcessKey(session, 0xff0d, 0);
                var menu = TypeFixture("xialumeishan", false);
                if (app == "notepad.exe") RequireMixed(menu);
                else Require(menu.Length >= 3 && menu[0] == "下路没闪" && menu[2] == "下路没⚡",
                             "Unexpected ordinary candidate order for " + app);
                Choose(menu, app == "notepad.exe" ? 1 : 3);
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
            Choose(TypeFixture("xialumeishan", true), 1);
            Require(CheckMenu("Committed").Length == 0, "Menu remained after commit.");
            TypeFixture("biesongcaolichayan", true);
            RimeClearComposition(session);
            Require(CheckMenu("Cleared").Length == 0, "Menu remained after clearing.");
            Console.WriteLine("PASS Unicode commit, hide and subsequent composition");
            // The reader may exit during composition, not just between words.
            TypeFixture("xia", true);
        }
        finally { pipe.Dispose(); }
        Choose(TypeFixture("lumeishan", false), 3);
        Choose(TypeFixture("xialumeishan", false), 5);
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
            CheckPackets();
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
            if (args[3] == "profile") CheckNormalCounts(args[2], args[1]);
            else Run(args[2], args[3] == "enabled");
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
