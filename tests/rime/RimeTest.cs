using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

// The public C ABI of the Weasel engine. Header and console sample:
// https://github.com/rime/librime/blob/master/src/rime_api.h
internal static class RimeTest
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Traits
    {
        public int Size;
        public IntPtr Shared, User, Name, Code, Version, App, Modules;
        public int LogLevel;
        public IntPtr LogDir, Prebuilt, Staging;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Composition { public int Length, Cursor, Start, End; public IntPtr Preedit; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Menu
    {
        public int PageSize, Page, Last, Highlight, Count;
        public IntPtr Candidates, SelectKeys;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Candidate { public IntPtr Text, Note, Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Context
    {
        public int Size;
        public Composition Composition;
        public Menu Menu;
        public IntPtr Preview, Labels;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Commit { public int Size; public IntPtr Text; }

    private const string Dll = "rime.dll";
    [DllImport(Dll)] private static extern void RimeSetup(ref Traits traits);
    [DllImport(Dll)] private static extern void RimeInitialize(IntPtr traits);
    [DllImport(Dll)] private static extern int RimeStartMaintenance(int fullCheck);
    [DllImport(Dll)] private static extern void RimeJoinMaintenanceThread();
    [DllImport(Dll)] private static extern IntPtr RimeCreateSession();
    [DllImport(Dll)] private static extern int RimeSelectSchema(IntPtr id, string schema);
    [DllImport(Dll)] private static extern int RimeGetCurrentSchema(IntPtr id, byte[] schema, UIntPtr size);
    [DllImport(Dll)] private static extern int RimeProcessKey(IntPtr id, int key, int mask);
    [DllImport(Dll)] private static extern void RimeSetOption(IntPtr id, string option, int enabled);
    [DllImport(Dll)] private static extern void RimeSetProperty(IntPtr id, string key, string value);
    [DllImport(Dll)] private static extern int RimeGetContext(IntPtr id, ref Context context);
    [DllImport(Dll)] private static extern int RimeFreeContext(ref Context context);
    [DllImport(Dll)] private static extern int RimeGetCommit(IntPtr id, ref Commit commit);
    [DllImport(Dll)] private static extern int RimeFreeCommit(ref Commit commit);
    [DllImport(Dll)] private static extern int RimeDestroySession(IntPtr id);
    [DllImport(Dll)] private static extern void RimeFinalize();

    private static readonly List<IntPtr> NativeStrings = new List<IntPtr>();
    private static IntPtr Utf8(string s)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(s + '\0');
        IntPtr p = Marshal.AllocHGlobal(bytes.Length);
        NativeStrings.Add(p);
        Marshal.Copy(bytes, 0, p, bytes.Length);
        return p;
    }
    private static string Read(IntPtr p)
    {
        if (p == IntPtr.Zero) return "";
        int size = 0;
        while (Marshal.ReadByte(p, size) != 0) size++;
        var bytes = new byte[size];
        Marshal.Copy(p, bytes, 0, size);
        return Encoding.UTF8.GetString(bytes);
    }
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
    private static string[] MenuTexts(IntPtr id, bool verbose = true, int normalSlots = 0)
    {
        var ctx = new Context { Size = Marshal.SizeOf(typeof(Context)) - sizeof(int) };
        Require(RimeGetContext(id, ref ctx) != 0, "Missing engine context.");
        try
        {
            if (verbose) Console.WriteLine("Preedit: " + Read(ctx.Composition.Preedit));
            var menu = ctx.Menu;
            Require(menu.Count == 0 || (menu.PageSize == 6 && menu.Count <= 6),
                    "Unexpected candidate count or page size: " + menu.Count + "/" + menu.PageSize);
            var items = new string[menu.Count];
            for (int i = 0; i < items.Length; i++)
            {
                var p = IntPtr.Add(menu.Candidates, i * Marshal.SizeOf(typeof(Candidate)));
                var candidate = (Candidate)Marshal.PtrToStructure(p, typeof(Candidate));
                items[i] = Read(candidate.Text);
                string note = Read(candidate.Note);
                if (i < normalSlots) Require(!note.Contains("替写"), "Rewrite in a normal slot: " + items[i]);
                if (verbose) Console.WriteLine("{0}  {1}  {2}", i + 1, items[i], note);
            }
            return items;
        }
        finally { RimeFreeContext(ref ctx); }
    }
    private static string TakeCommit(IntPtr id)
    {
        var result = new Commit { Size = Marshal.SizeOf(typeof(Commit)) - sizeof(int) };
        if (RimeGetCommit(id, ref result) == 0) return "";
        try { return Read(result.Text); }
        finally { RimeFreeCommit(ref result); }
    }
    private static void CheckLiteralKey(IntPtr id, int key, int mask, string expected)
    {
        Require(RimeProcessKey(id, key, mask) != 0, "Literal key not consumed: " + key);
        Require(TakeCommit(id) == "", "Unexpected early commit for: " + expected);
        var items = MenuTexts(id, false);
        Require(expected.Length == 0 ? items.Length == 0 : items.Length > 0 && items[0] == expected,
                "Expected first candidate '" + expected + "', got: " + string.Join(", ", items));
    }
    private static void CheckLiterals(IntPtr id)
    {
        const int Shift = 1, Caps = 2, Num = 16, Backspace = 0xff08, Escape = 0xff1b;
        var cases = new List<string> { "007", "ABC", "A1B2", "20A", "12.3" };
        foreach (char c in "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ") cases.Add(c.ToString());
        foreach (string input in cases)
        {
            for (int i = 0; i < input.Length; i++)
                CheckLiteralKey(id, input[i], 0, input.Substring(0, i + 1));
            Require(RimeProcessKey(id, ' ', 0) != 0 && TakeCommit(id) == input,
                    "Space did not commit original text: " + input);
            Require(MenuTexts(id, false).Length == 0, "Menu left open after committing " + input);
        }
        CheckLiteralKey(id, 'A', Shift, "A");
        CheckLiteralKey(id, '1', 0, "A1");
        CheckLiteralKey(id, Backspace, 0, "A");
        CheckLiteralKey(id, Backspace, 0, "");
        CheckLiteralKey(id, '9', 0, "9");
        CheckLiteralKey(id, Escape, 0, "");

        // Shift and Caps Lock frontends can pass either the uppercase letter or its base key.
        CheckLiteralKey(id, 'a', Shift, "A");
        CheckLiteralKey(id, 'B', Caps, "AB");
        CheckLiteralKey(id, 'c', Caps, "ABC");
        CheckLiteralKey(id, Backspace, Caps, "AB");
        Require(RimeProcessKey(id, ' ', Caps) != 0 && TakeCommit(id) == "AB", "Caps Lock commit failed.");
        CheckLiteralKey(id, 'A', Caps, "A");
        CheckLiteralKey(id, Escape, Caps, "");
        for (int i = 0; i < 10; i++)
            CheckLiteralKey(id, 0xffb0 + i, Num, "0123456789".Substring(0, i + 1));
        CheckLiteralKey(id, 0xffae, Num, "0123456789.");
        CheckLiteralKey(id, 0xffb5, Num, "0123456789.5");
        Require(RimeProcessKey(id, 0xff8d, Num) != 0 && TakeCommit(id) == "0123456789.5",
                "Keypad Enter did not commit all digits.");
        Require(RimeProcessKey(id, 'a', 0) != 0, "Lowercase pinyin failed.");
        var pinyin = MenuTexts(id, false);
        Require(pinyin.Length >= 2 && pinyin[0] != "a" && RimeProcessKey(id, 0xffb2, 0) != 0 &&
                TakeCommit(id) == pinyin[1], "Keypad 2 must still select candidate 2 in pinyin.");

        foreach (int mask in new[] { 4, 8, 0x40000000 })  // Ctrl, Alt, key release
        {
            foreach (int key in new[] { (int)'1', 'A', 0xffb1 })
                RimeProcessKey(id, key, mask);
            Require(MenuTexts(id, false).Length == 0 && TakeCommit(id) == "", "Shortcut started input.");
        }

        RimeSetOption(id, "ascii_mode", 1);
        try
        {
            foreach (char c in "A1")
            {
                bool handled = RimeProcessKey(id, c, 0) != 0;
                Require(TakeCommit(id) == (handled ? c.ToString() : "") && MenuTexts(id, false).Length == 0,
                        "ASCII mode did not pass through or directly commit " + c);
            }
        }
        finally { RimeSetOption(id, "ascii_mode", 0); }
        Console.WriteLine("PASS A-Z, 0-9, mixed text, editing, Caps Lock, keypad, shortcuts and ASCII mode");
    }
    private const int Return = 0xff0d, Escape = 0xff1b, Tab = 0xff09, Back = 0xff08;
    private static void SegmentKey(IntPtr id, int key, string expected = "")
    {
        bool handled = RimeProcessKey(id, key, 0) != 0;
        string text = TakeCommit(id);
        Require(handled == (key != Return) && text == expected,
                "Segment key " + key + ": handled=" + handled + ", expected '" + expected + "', got '" + text + "'.");
    }
    private static void Spell(IntPtr id, string spelling)
    {
        foreach (char c in spelling) SegmentKey(id, c);
    }
    private static void Pick(IntPtr id, string text)
    {
        var items = MenuTexts(id, false);
        int slot = Array.IndexOf(items, text);
        Require(slot >= 0 && slot < 6, "Missing '" + text + "' in: " + string.Join(", ", items));
        SegmentKey(id, '1' + slot);  // Even the final choice waits for Enter or Tab.
    }
    private static void PrepareSegments(IntPtr id)
    {
        Spell(id, "xialumeishan");
        Pick(id, "下路");
        Pick(id, "没");
        Pick(id, "闪");
        SegmentKey(id, Tab, "下路");
        Require(MenuTexts(id, false).Length == 0, "Menu not closed after Tab.");
        SegmentKey(id, ' ');  // No advance until Return, even on repeated Space.
        SegmentKey(id, Return);
    }
    private static void CheckIdleSpace(IntPtr id)
    {
        bool handled = RimeProcessKey(id, ' ', 0) != 0;
        Require(TakeCommit(id) == (handled ? " " : "") && MenuTexts(id, false).Length == 0,
                "Unexpected pending segment or swallowed Space.");
    }
    private static void CheckLayout(IntPtr id, string client)
    {
        RimeSetProperty(id, "client_app", client);
        var expected = new[] { "下路没闪", "下路", "下路没⚡", "下鹿", "下鹿没闪", "夏路" };
        for (int i = 0; i < expected.Length; i++)
        {
            Spell(id, "xialumeishan");
            var items = MenuTexts(id, i == 0, 2);
            Require(items.SequenceEqual(expected),
                    client + ": wrong 2+4 layout: " + string.Join(", ", items));
            if (i == 0 || i == 2 || i == 4)
            {
                SegmentKey(id, '1' + i, expected[i]);
                Require(MenuTexts(id, false).Length == 0, "Whole selection left a draft.");
                continue;
            }
            // The same spelling boundary must work at each mixed prefix position.
            SegmentKey(id, '1' + i);
            var tail = MenuTexts(id, false, 2);
            Require(tail.SequenceEqual(new[] { "没闪", "没", "没⚡", "梅", "梅闪", "莓" }),
                    "Wrong remainder after " + expected[i] + ": " + string.Join(", ", tail));
            SegmentKey(id, '7');
            Require(MenuTexts(id, false).SequenceEqual(tail), "Unused key 7 changed the pending menu.");
            SegmentKey(id, '1');
            if (i == 5)
            {
                SegmentKey(id, Tab, expected[i]);
                SegmentKey(id, Return);
                SegmentKey(id, ' ', "没闪");
            }
            else SegmentKey(id, ' ', expected[i] + "没闪");
            CheckIdleSpace(id);
        }
        // Keep both normal slots on the last single syllable as well.
        Spell(id, "shan");
        string nativeShan = MenuTexts(id, false, 2).First(text => text != "闪");
        SegmentKey(id, Escape);
        Spell(id, "xialumeishan");
        SegmentKey(id, '2');
        SegmentKey(id, '2');
        var last = MenuTexts(id, false, 2);
        Require(last.Length >= 4 && last[0] == "闪" && last[1] == nativeShan &&
                last[2] == "门人" && last[3] == "⚡", "Bad final syllable layout: " + string.Join(", ", last));
        SegmentKey(id, '4');
        SegmentKey(id, ' ', "下路没⚡");

        Spell(id, "nizhencai");
        var second = MenuTexts(id, false, 2);
        Require(second.SequenceEqual(new[] { "你真菜", "你", "你真采", "尼", "泥", "亻尔" }),
                "Bad nizhencai layout: " + string.Join(", ", second));
        SegmentKey(id, '6');
        SegmentKey(id, '1');
        SegmentKey(id, Return, "亻尔真菜");
        CheckIdleSpace(id);
        // Four strong entries of either kind can take the entire rewrite block.
        Spell(id, "xialuchayan");
        var partials = MenuTexts(id, false, 2);
        Require(partials.SequenceEqual(new[] { "下路插眼", "下路", "下鹿", "夏路", "BOT", "⬇️路" }),
                "Expected four prefix choices: " + string.Join(", ", partials));
        SegmentKey(id, '5');
        Pick(id, "插眼");
        SegmentKey(id, ' ', "BOT插眼");
        Spell(id, "xialu");
        var wholes = MenuTexts(id, false, 2);
        Require(wholes.SequenceEqual(new[] { "下路", "下", "下鹿", "夏路", "⬇️路", "下🦌" }),
                "Expected four complete choices: " + string.Join(", ", wholes));
        SegmentKey(id, '6', "下🦌");
        CheckIdleSpace(id);
        Console.WriteLine("PASS {0}: two originals and variable rewrite mixes (2+2, 1+3, 0+4, 4+0)", client);
    }
    private static void CheckDailyInput(IntPtr id)
    {
        Spell(id, "shi");
        var first = MenuTexts(id, false, 6);
        Require(first.Length == 6 && new HashSet<string>(first).Count == 6,
                "Expected six distinct everyday candidates.");
        SegmentKey(id, 0xff56); // Page Down
        var second = MenuTexts(id, false, 6);
        Require(second.Length == 6 && second[0] != first[0], "Page Down did not advance.");
        SegmentKey(id, '6', second[5]);
        Console.WriteLine("PASS daily input, paging and sixth choice on page two");
    }
    private static void CheckSegments(IntPtr id)
    {
        CheckLayout(id, "League of Legends.exe");
        CheckLayout(id, "notepad.exe");
        CheckDailyInput(id);

        Spell(id, "xialumeishan");
        Pick(id, "下鹿");
        Pick(id, "没闪");
        SegmentKey(id, Back);
        Require(Array.IndexOf(MenuTexts(id, false), "没闪") >= 0, "Undo did not restore the last selection.");
        SegmentKey(id, Back);
        Pick(id, "下路");
        Pick(id, "没闪");
        SegmentKey(id, Return, "下路没闪");
        CheckIdleSpace(id);

        Spell(id, "xialumeishan");
        Pick(id, "下鹿");
        Pick(id, "没闪");
        SegmentKey(id, Return, "下鹿没闪");
        CheckIdleSpace(id);

        // Only the requested prefix is fixed. The rest may vary with dictionary ranking.
        Spell(id, "wo'shi'wang'wei");
        Pick(id, "我是");
        var suffix = MenuTexts(id, false);
        Require(suffix.Length > 0 && !suffix[0].StartsWith("我是"), "Prefix did not advance the spelling.");
        Pick(id, suffix[0]);
        SegmentKey(id, Escape);
        CheckIdleSpace(id);
        // A prefix can also be chosen before the spelling is complete.
        Spell(id, "woshiw");
        Pick(id, "我是");
        Spell(id, "angwei");
        Pick(id, "王伟");
        SegmentKey(id, ' ', "我是王伟"); // Commit only, no Return.
        CheckIdleSpace(id);
        Spell(id, "xialumeishan");
        Pick(id, "下路");
        Pick(id, "没闪");
        Require(RimeProcessKey(id, 0xff8d, 0) == 0 && TakeCommit(id) == "下路没闪" &&
                TakeCommit(id) == "" && MenuTexts(id, false).Length == 0, "Keypad Enter or duplicate commit.");
        CheckIdleSpace(id);
        Console.WriteLine("PASS mixed menu, prefix selection, undo, cancel, whole commit and Return passthrough");

        PrepareSegments(id);
        var other = RimeCreateSession();
        try
        {
            Require(other != IntPtr.Zero && RimeSelectSchema(other, "mafu") != 0, "Second session unavailable.");
            RimeSetProperty(other, "client_app", "notepad.exe");
            CheckIdleSpace(other);
            PrepareSegments(other);
            SegmentKey(other, Escape);
            CheckIdleSpace(other);
        }
        finally { if (other != IntPtr.Zero) RimeDestroySession(other); }

        // Reopening chat may deliver no key to Rime. The next event is Space.
        SegmentKey(id, ' ', "没");
        SegmentKey(id, ' ');
        SegmentKey(id, Return);
        SegmentKey(id, ' ', "闪");
        SegmentKey(id, Return);
        CheckIdleSpace(id);

        PrepareSegments(id);
        Check(id, "xialumeishan", 3, true);
        CheckIdleSpace(id);
        PrepareSegments(id);
        RimeSetProperty(id, "client_app", "other.exe");
        CheckIdleSpace(id);
        CheckDailyInput(id);
        Check(id, "xialumeishan", 3, true);
        RimeSetProperty(id, "client_app", "notepad.exe");
        CheckIdleSpace(id);
        RimeSetProperty(id, "client_app", "");
        Console.WriteLine("PASS manual segments without a pipe, repeated Space, cancellation, client and session isolation");
    }
    private static void Check(IntPtr id, string pinyin, int index, bool mafu)
    {
        Console.WriteLine("Keys: " + pinyin);
        foreach (var c in pinyin)
        {
            Require(c < 128 && RimeProcessKey(id, c, 0) != 0, "Key not consumed: " + c);
            Require(TakeCommit(id).Length == 0, "Unexpected commit before selection.");
        }
        var items = MenuTexts(id);
        // A disabled Lua filter can leave a functional, but ordinary, Pinyin menu.
        // Assert both the original and its known variant in the default smoke test.
        if (mafu && pinyin == "xialumeishan")
            Require(items.Length == 6 && items[0] == "下路没闪" && items[2] == "下路没⚡",
                    "Mafu original and whole rewrite missing from positions 1 and 3.");
        Require(index >= 1 && index <= items.Length, "Candidate index not available.");
        Require(RimeProcessKey(id, '0' + index, 0) != 0, "Selection key not consumed.");
        string text = TakeCommit(id);
        Console.WriteLine("Commit[{0}]: {1}", index, text);
        Require(text.Length != 0 && text == items[index - 1], "Selection did not commit the complete candidate.");
    }
    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var id = IntPtr.Zero;
        bool initialized = false;
        try
        {
            var traits = new Traits {
                Size = Marshal.SizeOf(typeof(Traits)) - sizeof(int),
                Shared = Utf8(args[0]), User = Utf8(args[1]), Name = Utf8("Mafu test"),
                Code = Utf8("mafu-test"), Version = Utf8("1.0"), App = Utf8("rime.mafu-test"),
                LogLevel = 2, LogDir = Utf8("")
            };
            RimeSetup(ref traits);
            RimeInitialize(IntPtr.Zero);
            initialized = true;
            if (RimeStartMaintenance(1) != 0) RimeJoinMaintenanceThread();
            Require(File.Exists(Path.Combine(args[1], "build", args[2] + ".schema.yaml")), "Compiled schema missing.");
            id = RimeCreateSession();
            Require(id != IntPtr.Zero, "No session.");
            Require(RimeSelectSchema(id, args[2]) != 0, "Schema selection failed.");
            var schema = new byte[128];
            Require(RimeGetCurrentSchema(id, schema, (UIntPtr)schema.Length) != 0, "Missing schema.");
            string current = Encoding.UTF8.GetString(schema).TrimEnd('\0');
            Require(current == args[2], "Wrong schema: " + current);
            Console.WriteLine("Schema: " + current);
            if (current == "mafu")
            {
                CheckLiterals(id);
                CheckSegments(id);
            }
            for (int i = 4; i < args.Length; i++) Check(id, args[i], int.Parse(args[3]), current == "mafu");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            if (id != IntPtr.Zero) RimeDestroySession(id);
            if (initialized) RimeFinalize();
            foreach (var p in NativeStrings) Marshal.FreeHGlobal(p);
        }
    }
}
