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
    [DllImport(Dll)] private static extern int RimeGetOption(IntPtr id, string option);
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
    private static string[] MenuTexts(IntPtr id, bool verbose = true, int normalSlots = 0, int rewrites = -1)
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
            int actual = 0;
            for (int i = 0; i < items.Length; i++)
            {
                var p = IntPtr.Add(menu.Candidates, i * Marshal.SizeOf(typeof(Candidate)));
                var candidate = (Candidate)Marshal.PtrToStructure(p, typeof(Candidate));
                items[i] = Read(candidate.Text);
                string note = Read(candidate.Note);
                if (note.Contains("替写")) actual++;
                if (i < normalSlots) Require(!note.Contains("替写"), "Rewrite in a normal slot: " + items[i]);
                if (verbose) Console.WriteLine("{0}  {1}  {2}", i + 1, items[i], note);
            }
            Require(rewrites < 0 || actual == rewrites,
                    "Expected " + rewrites + " rewrites, saw " + actual + " in " + string.Join(", ", items));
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
        const int Caps = 2, Num = 16, Backspace = 0xff08, Escape = 0xff1b;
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
    private const int Return = 0xff0d, Escape = 0xff1b, Tab = 0xff09, Back = 0xff08, Shift = 1;
    private static void SegmentKey(IntPtr id, int key, string expected = "", int mask = 0)
    {
        bool handled = RimeProcessKey(id, key, mask) != 0;
        string text = TakeCommit(id);
        Require(handled == (key != Return && key != 0xff8d) && text == expected,
                "Segment key " + key + " mask " + mask + ": handled=" + handled + ", expected '" + expected + "', got '" + text + "'.");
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
        SegmentKey(id, '1' + slot);  // Explicit selection in a draft does not commit yet.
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
    // Each Space commits at most one piece. A physical Return must be passed
    // through to the host; reopening game chat may or may not deliver another.
    private static void CheckPieces(IntPtr id, int firstKey, bool reopen, params string[] pieces)
    {
        CheckPieces(id, firstKey, reopen, Return, 0, pieces);
        CheckIdleSpace(id);
    }
    private static void CheckPieces(IntPtr id, int firstKey, bool reopen, int enter, int mask, params string[] pieces)
    {
        for (int i = 0; i < pieces.Length; i++)
        {
            if (i > 0 && reopen) SegmentKey(id, enter, "", mask);
            SegmentKey(id, i == 0 ? firstKey : ' ', pieces[i], mask);
            Require(MenuTexts(id, false).Length == 0, "Candidate menu left open after " + pieces[i]);
            if (i + 1 < pieces.Length) SegmentKey(id, ' ', "", mask); // A held key must not skip a piece.
            SegmentKey(id, enter, "", mask);
        }
    }
    private static void ShiftEvent(IntPtr id, int key, bool down)
    {
        RimeProcessKey(id, key, down ? 0 : 0x40000000);
        Require(TakeCommit(id) == "", "Shift alone committed text.");
    }
    private static void CheckAllChat(IntPtr id, string path)
    {
        const int Left = 0xffe1, Right = 0xffe2, Num = 16, Caps = 2;
        const string data = "MATOU1\nT\t你好世界\tnihaoshijie\nW\t你好世界\t您好朋友\t您\t好\t朋\t友\n";
        var utf8 = new UTF8Encoding(false);
        File.WriteAllText(path, data, utf8);
        RimeSetProperty(id, "client_app", "League of Legends.exe");
        foreach (int side in new[] { Left, Right })
        {
            int mask = side == Left ? Shift : Shift | Num | Caps;
            int enter = side == Left ? Return : 0xff8d;
            ShiftEvent(id, side, true);
            SegmentKey(id, enter, "", mask);  // open all-chat before typing
            ShiftEvent(id, side, false);
            Spell(id, "nihaoshijie");
            if (side == Right) Pick(id, "您好朋友");
            ShiftEvent(id, side, true);
            CheckPieces(id, ' ', side == Left, enter, mask, "您", "好", "朋", "友");
            ShiftEvent(id, side, false);
            CheckIdleSpace(id);

            // No intervening Enter to disambiguate Shift+Space from a Shift tap.
            Spell(id, "nihaoshijie");
            SegmentKey(id, ' ', "您");
            SegmentKey(id, Return);
            foreach (string piece in new[] { "好", "朋", "友" })
            {
                ShiftEvent(id, side, true);
                SegmentKey(id, ' ', piece, Shift);
                RimeProcessKey(id, ' ', 0x40000000 | Shift);
                ShiftEvent(id, side, false);
                Require(RimeGetOption(id, "ascii_mode") == 0 && RimeGetOption(id, "full_shape") == 0,
                        "Shift+Space toggled English or full width.");
                SegmentKey(id, Return);
            }
            ShiftEvent(id, side, true);
            ShiftEvent(id, side, false);
            Require(RimeGetOption(id, "ascii_mode") != 0, "A plain Shift tap stopped switching language.");
            ShiftEvent(id, side, true);
            ShiftEvent(id, side, false);
            Require(RimeGetOption(id, "ascii_mode") == 0, "Could not switch back to Chinese.");
        }
        Spell(id, "nihaoshijie");
        SegmentKey(id, ' ', "您");
        ShiftEvent(id, Left, true);
        SegmentKey(id, Return, "", Shift);
        SegmentKey(id, Return, "", Shift);
        SegmentKey(id, ' ', "好", Shift);
        ShiftEvent(id, Left, false);
        SegmentKey(id, Return);
        SegmentKey(id, Return);
        SegmentKey(id, ' ', "朋");
        SegmentKey(id, Escape);
        CheckIdleSpace(id);
        Spell(id, "nihaoshijie");
        CheckPieces(id, ' ', true, "您", "好", "朋", "友");
        Console.WriteLine("PASS held left/right Shift, main/keypad Enter, repeats, Shift release and team chat");

        // An intervening English keystroke must still discard a pending queue.
        Spell(id, "nihaoshijie");
        SegmentKey(id, ' ', "您");
        SegmentKey(id, Return);
        RimeSetOption(id, "ascii_mode", 1);
        RimeProcessKey(id, 'a', 0);
        TakeCommit(id);
        RimeSetOption(id, "ascii_mode", 0);
        CheckIdleSpace(id);

        // Keep native Shift+Space outside the game and when auto mode is off.
        RimeSetProperty(id, "client_app", "notepad.exe");
        Spell(id, "nihaoshijie");
        SegmentKey(id, ' ', "你好世界", Shift);
        CheckIdleSpace(id);
        RimeSetProperty(id, "client_app", "League of Legends.exe");
        File.WriteAllText(path, data + "A\t0\n", utf8);
        Spell(id, "nihaoshijie");
        SegmentKey(id, ' ', "你好世界", Shift);
        Spell(id, "nihaoshijie");
        Pick(id, "您好朋友");
        SegmentKey(id, Tab, "您");
        SegmentKey(id, Return, "", Shift);
        SegmentKey(id, ' ', "好", Shift);
        SegmentKey(id, Escape);
        CheckIdleSpace(id);
        Console.WriteLine("PASS ASCII interruption, native Notepad Shift+Space, auto opt-out and manual Tab queue");

        File.WriteAllText(path, data + "K\tnext\tF5\nK\tcancel\tShift+Space\n", utf8);
        Spell(id, "nihaoshijie");
        SegmentKey(id, ' ', "您");
        SegmentKey(id, Return, "", Shift);
        SegmentKey(id, 0xffc2, "好");
        SegmentKey(id, Return, "", Shift);
        SegmentKey(id, ' ', "", Shift);
        CheckIdleSpace(id);
        File.WriteAllText(path, data + "K\tcancel\tShift+Enter\n", utf8);
        Spell(id, "nihaoshijie");
        SegmentKey(id, ' ', "您");
        Require(RimeProcessKey(id, Return, Shift) != 0 && TakeCommit(id) == "", "Shift+Enter binding lost.");
        CheckIdleSpace(id);
        Console.WriteLine("PASS custom next and explicit Shift+Space and Shift+Enter cancellation");
    }
    private static void PressAndRelease(IntPtr id, int key, string expected, int mask = 0, bool repeat = false)
    {
        SegmentKey(id, key, expected, mask);
        if (repeat) SegmentKey(id, key, "", mask); // key-down repeated before release
        RimeProcessKey(id, key, 0x40000000 | mask);
        Require(TakeCommit(id) == "" && MenuTexts(id, false).Length == 0,
                "Key left extra text or a candidate menu for " + key);
    }
    private static void CheckQuickInput(IntPtr id, string path)
    {
        const string game = "League of Legends.exe";
        const string terms = "MATOU1\nT\t你好\tnihao\nW\t你好\t您好\t您\t好\n";
        const int Left = 0xffe1, Num = 16, Ctrl = 4, Alt = 8;
        var utf8 = new UTF8Encoding(false);
        RimeSetProperty(id, "client_app", game);
        File.WriteAllText(path, terms + "Q\t1\t下路没闪\t等我\t一起抓\nQ\t2\t集合\nQ\t3\t守住\n" +
                          "Q\t4\t开龙\nQ\t5\t推中\nQ\t6\t撤退\n", utf8);
        // No pinyin keystroke between saving the bindings and using them.
        foreach (int mask in new[] { 0, Shift, Shift | Num })
        {
            int key = mask == (Shift | Num) ? '!' : '1';
            if (mask != 0) ShiftEvent(id, Left, true);
            SegmentKey(id, Return, "", mask);
            PressAndRelease(id, key, "下路没闪", mask, true);
            SegmentKey(id, ' ', "", mask);  // sending is still manual
            SegmentKey(id, Return, "", mask);
            SegmentKey(id, Return, "", mask);
            PressAndRelease(id, '2', "", mask); // cannot replace an unfinished queue
            SegmentKey(id, ' ', "等我", mask);
            SegmentKey(id, Return, "", mask);
            SegmentKey(id, ' ', "一起抓", mask); // host consumed the reopen key
            SegmentKey(id, Return, "", mask);
            if (mask != 0) ShiftEvent(id, Left, false);
            CheckIdleSpace(id);
        }
        PressAndRelease(id, '2', "集合", 0, true);
        int number = '2';
        foreach (var phrase in new[] { "集合", "守住", "开龙", "推中", "撤退" })
            PressAndRelease(id, number++, phrase);
        CheckIdleSpace(id);
        PressAndRelease(id, '1', "下路没闪");
        SegmentKey(id, Escape);
        CheckIdleSpace(id);
        Console.WriteLine("PASS quick inputs 1-6, one press per release, team/all chat, queue and Enter passthrough");

        // Bind all six slots at once. Page navigation and learning can change
        // the order, so compare each commit to the currently visible row.
        for (int i = 0; i < 6; ++i)
        {
            Spell(id, "shi");
            if (i % 2 != 0) SegmentKey(id, 0xff56);
            var rows = MenuTexts(id, false, 6);
            Require(rows.Length == 6, "Missing numbered candidates.");
            // The last spelling key can come up after the selection digit
            // goes down. Holding that digit must not trigger quick input.
            SegmentKey(id, '1' + i, rows[i]);
            if (i % 2 == 0) RimeProcessKey(id, 'i', 0x40000000);
            PressAndRelease(id, '1' + i, "");
        }
        Spell(id, "shi");
        SegmentKey(id, 0xffb2, MenuTexts(id, false, 6)[1]); // keypad candidate 2
        Spell(id, "nihao");
        Pick(id, "您好");
        CheckPieces(id, ' ', true, "您", "好");
        Spell(id, "nihao");
        Pick(id, "你");
        Pick(id, "好");
        CheckPieces(id, Tab, false, "你", "好");
        Spell(id, "nihao");
        CheckPieces(id, ' ', true, "您", "好");
        Console.WriteLine("PASS bound digits retain numbered selection, paging, prefix picks, Tab and automatic Space");

        foreach (string literal in new[] { "7123456", "A16" })
        {
            Spell(id, literal);
            SegmentKey(id, ' ', literal);
        }
        CheckLiteralKey(id, 0xffb1, Num, "1");
        CheckLiteralKey(id, 0xffb2, Num, "12");
        SegmentKey(id, ' ', "12");
        foreach (string app in new[] { "notepad.exe", "LeagueClientUx.exe", "other.exe" })
        {
            RimeSetProperty(id, "client_app", app);
            CheckLiteralKey(id, '1', 0, "1");
            SegmentKey(id, ' ', "1");
        }
        RimeSetProperty(id, "client_app", game);
        RimeSetOption(id, "ascii_mode", 1);
        bool handled = RimeProcessKey(id, '1', 0) != 0;
        Require(TakeCommit(id) == (handled ? "1" : ""), "Quick input triggered in English mode.");
        RimeSetOption(id, "ascii_mode", 0);
        Console.WriteLine("PASS literal numbers, keypad and ASCII, Notepad and lobby isolation with six quick bindings");

        File.WriteAllText(path, terms + "A\t0\nN\t6\nQ\tF5\t先等\t再上\nQ\tF12\t回城\n" +
                          "Q\tCtrl+J\t准备\nQ\tAlt+2\t进攻\nQ\t0\t防守\nQ\t9\t靠近\n", utf8);
        PressAndRelease(id, 0xffc2, "先等");
        SegmentKey(id, Return);
        SegmentKey(id, ' ', "再上");
        PressAndRelease(id, 0xffc9, "回城");
        PressAndRelease(id, 'j', "准备", Ctrl);
        PressAndRelease(id, '2', "进攻", Alt);
        PressAndRelease(id, '0', "防守");
        PressAndRelease(id, '9', "靠近", Shift);
        CheckLiteralKey(id, '1', 0, "1");
        SegmentKey(id, Escape);
        File.WriteAllText(path, terms, utf8);
        CheckLiteralKey(id, '9', 0, "9");
        SegmentKey(id, ' ', "9");
        Console.WriteLine("PASS live quick-key reassignment and removal, F5/F12, Ctrl+letter, Alt+digit, Shift+digit");
#if RECOMMENDED
        // Use the editor's JSON format and real exporter. Saving again must
        // not change the remaining pieces of an already displayed queue.
        var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
        var data = serializer.Deserialize<Dictionary<string, object>>(Matou.ProfileCodec.Initial(false));
        data["quick"] = Enumerable.Range(1, 6).Select(i => new {
            key = i.ToString(), text = i == 1 ? "集合开龙" : "", cuts = i == 1 ? new[] { 2 } : new int[0]
        }).ToArray();
        File.WriteAllText(path, Matou.ProfileCodec.Export(serializer.Serialize(data)), utf8);
        PressAndRelease(id, '1', "集合");
        File.WriteAllText(path, terms, utf8);
        SegmentKey(id, Return);
        SegmentKey(id, ' ', "开龙");
        CheckLiteralKey(id, '1', 0, "1");
        SegmentKey(id, Escape);
        Console.WriteLine("PASS quick profile JSON to TSV to Rime, binding removed while queue in progress");
#endif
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
            if (i == 1) // Only original words: Space keeps the usual whole commit.
            {
                SegmentKey(id, ' ', "下路没闪");
                CheckIdleSpace(id);
            }
            else CheckPieces(id, i == 5 ? Tab : ' ', false, expected[i], "没闪");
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
        CheckPieces(id, ' ', false, "下路", "没", "⚡");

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
        CheckPieces(id, ' ', false, "BOT", "插眼");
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
    private static void CheckRatios(IntPtr id, string path)
    {
        var utf8 = new UTF8Encoding(false);
        const string rows = "T\t你好\tnihao\nW\t你好\t改甲\t改\t甲\nW\t你好\t改乙\n" +
                            "W\t你好\t改丙\nW\t你好\t改丁\nW\t你好\t改戊\nW\t你好\t改己\n" +
                            "T\t你\tni\nW\t你\t分甲\nW\t你\t分乙\nW\t你\t分丙\nW\t你\t分丁\nW\t你\t分戊\n" +
                            "W\tABCD\tXYZM\tXY\tZM\nW\tABCD\tXYZQ\n";
        foreach (string client in new[] { "notepad.exe", "League of Legends.exe", "other.exe" })
        {
            RimeSetProperty(id, "client_app", client);
            bool segments = client != "other.exe";
            var order = segments ? new[] { "改甲", "分甲", "改乙", "分乙", "改丙" }
                                 : new[] { "改甲", "改乙", "改丙", "改丁", "改戊" };
            for (int n = 1; n <= 6; n++)
            {
                File.WriteAllText(path, "MATOU1\nN\t" + n + "\n" + rows, utf8);
                Spell(id, "nihao");
                var items = MenuTexts(id, false, n, 6 - n);
                Require(items.Length == 6 && items[0] == "你好" && items.Skip(n).SequenceEqual(order.Take(6 - n)),
                        client + " N=" + n + ": " + string.Join(", ", items));
                if (n < 6)
                {
                    SegmentKey(id, '1' + n, segments ? "" : "改甲");
                    if (segments) CheckPieces(id, ' ', false, "改", "甲");
                }
                else SegmentKey(id, '1', "你好");
                Spell(id, "nihao");
                if (segments && n < 6) CheckPieces(id, ' ', false, "改", "甲");
                else SegmentKey(id, ' ', "你好");
                Spell(id, "ni");
                var first = MenuTexts(id, false, n, 6 - n);
                SegmentKey(id, 0xff56);
                var next = MenuTexts(id, false, 6, 0);
                Require(first.Concat(next).Distinct().Count() == first.Length + next.Length,
                        "Repeated single character or rewrite across pages.");
                SegmentKey(id, Escape);
                foreach (var code in new[] { "ABCD", "abcd" })
                {
                    Spell(id, code);
                    var letters = MenuTexts(id, false, code == "ABCD" ? Math.Min(n, 2) : n, Math.Min(6 - n, 2));
                    Require(letters[0] == "ABCD" && letters.Distinct().Count() == letters.Length, "Duplicate alias.");
                    SegmentKey(id, Escape);
                }
            }
            File.WriteAllText(path, "MATOU1\nN\t1\nT\t你好\tnihao\nW\t你好\t改甲\nW\t你好\t改乙\n", utf8);
            Spell(id, "nihao");
            var sparse = MenuTexts(id, false, 1, 2);
            Require(sparse.Take(3).SequenceEqual(new[] { "你好", "改甲", "改乙" }) &&
                    sparse.Length == 6 && sparse.Distinct().Count() == 6, "Ordinary backfill failed.");
            SegmentKey(id, Escape);
        }
        Console.WriteLine("PASS 1+5 through 6+0, rewrite caps, sparse lists, paging, presets and aliases in three clients");
    }
    private static void CheckAutoSpace(IntPtr id, string path)
    {
        var utf8 = new UTF8Encoding(false);
        const string rows = "T\t你好\tnihao\nW\t你好\t您好\t您\t好\nW\t你好\t问好\n" +
                            "T\t再见\tzaijian\nW\t再见\t回头见\n";
        RimeSetProperty(id, "client_app", "League of Legends.exe");
        // Tutorial: a single letter offers the saved phrase. Enter stays with the chat.
        foreach (bool rewrite in new[] { false, true })
        {
            File.WriteAllText(path, "MATOU1\nT\t下路没闪\ta\n" +
                (rewrite ? "W\t下路没闪\t下路没有闪现\n" : ""), utf8);
            Spell(id, "a");
            var menu = MenuTexts(id, false);
            Require(menu.Length > 0 && menu[0] == "下路没闪" &&
                    (!rewrite || (menu.Length > 2 && menu[2] == "下路没有闪现")), "Wrong tutorial alias order.");
            SegmentKey(id, '1', "下路没闪");
            SegmentKey(id, Return);
            Spell(id, "a");
            SegmentKey(id, ' ', rewrite ? "下路没有闪现" : "下路没闪");
            SegmentKey(id, Return);
        }
        Console.WriteLine("PASS single-letter tutorial alias, optional rewrite and manual send");

        File.WriteAllText(path, "MATOU1\nA\t1\n" + rows, utf8);
        Spell(id, "zaijian");
        SegmentKey(id, ' ', "回头见"); // One piece needs neither a queue nor a confirmation.
        CheckIdleSpace(id);

        Spell(id, "nihao");
        Require(MenuTexts(id, false).Take(4).SequenceEqual(new[] { "你好", "你", "您好", "问好" }),
                "Unexpected Space test candidate order.");
        CheckPieces(id, ' ', true, "您", "好");
        Spell(id, "nihao");
        SegmentKey(id, 0xff54);
        SegmentKey(id, 0xff52);
        SegmentKey(id, ' ', "你好"); // Going back to the first row is an explicit selection.
        Spell(id, "nihao");
        CheckPieces(id, ' ', true, "您", "好"); // No stale manual override.
        Spell(id, "nihao");
        SegmentKey(id, '1', "你好");
        Spell(id, "nihao");
        for (int i = 0; i < 3; ++i) SegmentKey(id, 0xff54); // Explicitly highlight 4, not the first rewrite.
        SegmentKey(id, ' ', "问好");
        CheckIdleSpace(id);
        Spell(id, "nihao");
        SegmentKey(id, 0xff54); // Select the ordinary prefix, preserving the second syllable.
        SegmentKey(id, ' ');
        Pick(id, "好");
        SegmentKey(id, ' ', "你好");
        CheckIdleSpace(id);

        File.WriteAllText(path, "MATOU1\nA\t0\n" + rows, utf8);
        Spell(id, "nihao");
        SegmentKey(id, ' ', "你好");
        Spell(id, "nihao");
        SegmentKey(id, '3');
        SegmentKey(id, ' ', "您好");
        CheckIdleSpace(id);
        Spell(id, "nihao");
        SegmentKey(id, '3');
        CheckPieces(id, Tab, true, "您", "好");
        Console.WriteLine("PASS automatic Space, single-piece rewrite, manual selection priority and opt-out");

        // Only the middle word has a preset. Keep each untouched span once.
        File.WriteAllText(path, "MATOU1\n" + rows + "T\t先说你好呀\txianshuonihaoya\nW\t好\t赞\n", utf8);
        Spell(id, "xianshuonihaoya");
        Require(MenuTexts(id, false).Contains("先说您好呀"), "No combined rewrite for the middle word.");
        CheckPieces(id, ' ', true, "先说", "您", "好", "呀");
        Spell(id, "xianshuonihaoya");
        SegmentKey(id, ' ', "先说");
        SegmentKey(id, Return);
        SegmentKey(id, Escape);
        CheckIdleSpace(id);

        // Selecting an ordinary prefix does not discard it when the remaining
        // word has a rewrite. Undoing that rewrite must restore normal Space.
        Spell(id, "nihao");
        Pick(id, "你");
        CheckPieces(id, ' ', false, "你", "赞");
        Spell(id, "nihao");
        Pick(id, "你");
        SegmentKey(id, ' ', "你", Shift); // Shift+Space after selecting a prefix
        SegmentKey(id, Return, "", Shift);
        SegmentKey(id, ' ', "赞", Shift);
        CheckIdleSpace(id);
        Spell(id, "nihao");
        Pick(id, "你");
        Pick(id, "赞");
        SegmentKey(id, Back);
        Pick(id, "好");
        SegmentKey(id, ' ', "你好");
        CheckIdleSpace(id);
        Console.WriteLine("PASS nested preset, unchanged surrounding text, cancel and undo to ordinary Space");
        // A single rewrite slot must still offer the full result, not just "您好".
        File.WriteAllText(path, "MATOU1\nN\t5\nT\t你好世界\tnihaoshijie\n" + rows +
            "W\t世界\t朋友\t朋\t友\n", utf8);
        Spell(id, "nihaoshijie");
        Require(MenuTexts(id, false).Contains("您好朋友"), "Complete result was crowded out by a prefix.");
        CheckPieces(id, ' ', true, "您", "好", "朋", "友");
    }
#if RECOMMENDED
    private static void CheckSingleRecommendation(IntPtr id)
    {
        RimeSetProperty(id, "client_app", "League of Legends.exe");
        const string spelling = "nijialirenshentijiankang", rewrite = "你+里人身体健康";
        Spell(id, spelling);
        var items = MenuTexts(id, true, 2, 1);
        Require(items.Length == 6 && items[0] == "你家里人身体健康" && items[2] == rewrite &&
                items.Distinct().Count() == 6, "Wrong recommended rule: " + string.Join(", ", items));
        SegmentKey(id, '1', items[0]);
        foreach (var app in new[] { "League of Legends.exe", "notepad.exe" })
        {
            RimeSetProperty(id, "client_app", app);
            bool reopen = app != "notepad.exe";
            Spell(id, spelling);
            CheckPieces(id, ' ', reopen, "你", "+", "里人", "身体健康");
            foreach (int key in new[] { (int)' ', Tab })
            {
                Spell(id, spelling);
                SegmentKey(id, '3');
                Require(MenuTexts(id, false).SequenceEqual(new[] { rewrite }), "Missing four-piece confirmation.");
                CheckPieces(id, key, reopen, "你", "+", "里人", "身体健康");
            }
            Spell(id, spelling);
            SegmentKey(id, '3');
            SegmentKey(id, Return, rewrite);
            Spell(id, spelling);
            SegmentKey(id, ' ', "你");
            SegmentKey(id, Escape);
            CheckIdleSpace(id);
        }
        Console.WriteLine("PASS direct Space, 3+Space, 3+Tab, whole Return and Escape in game and Notepad");
        Spell(id, "xialumeishan");
        MenuTexts(id, false, 6, 0);
        SegmentKey(id, Escape);
        RimeSetProperty(id, "client_app", "");
    }
#endif
    private static void CheckPersonalProfile(IntPtr id, string directory)
    {
        // Run only in the isolated profile created by RunRimeTest.ps1. Never
        // overwrite a pre-existing snapshot, even if called with the wrong path.
        var parent = Directory.GetParent(directory);
        Require(parent != null && parent.Name.StartsWith("rime-test-", StringComparison.Ordinal),
                "Personal profile tests require an isolated Rime test folder.");
        var path = Path.Combine(directory, "matou-user.tsv");
        var utf8 = new UTF8Encoding(false);
        const string user =
            "MATOU1\nT\t你妈\tnima\nW\t你妈\t糙米M\t糙\t米\tM\nW\t你妈\t原样二\n" +
            "W\tABCD\tXYZM\tXY\tZM\nW\tABCD\tXYZM\tX\tYZM\nT\t特殊词\tnihaowawa\nW\t特殊词\t星光之旅\n" +
            "W\t你\t自订前缀\t自订\t前缀\nW\t妈\t其他\n";
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        using (var writer = new StreamWriter(file, utf8)) writer.Write(user);

        RimeSetProperty(id, "client_app", "notepad.exe");
        Spell(id, "nima");
        var initial = MenuTexts(id, true, 2);
        Require(initial.Take(5).SequenceEqual(new[] { "你妈", "你", "糙米M", "自订前缀", "原样二" }),
                "Custom order, segmentation or two normal slots missing.");
        SegmentKey(id, '3');
        Require(MenuTexts(id, false).SequenceEqual(new[] { "糙米M" }), "Preset did not enter confirmation.");
        SegmentKey(id, Back);
        Require(MenuTexts(id, false).SequenceEqual(initial), "Preset undo did not restore the entire choice.");
        SegmentKey(id, '3');
        SegmentKey(id, Tab, "糙");
        SegmentKey(id, Return);
        SegmentKey(id, ' ', "米");
        SegmentKey(id, Return);
        SegmentKey(id, ' ', "M");
        CheckIdleSpace(id);

        Spell(id, "nima");
        SegmentKey(id, '4');
        Pick(id, "妈");
        SegmentKey(id, Tab, "自订");
        SegmentKey(id, Return);
        SegmentKey(id, ' ', "前缀");
        SegmentKey(id, Return);
        SegmentKey(id, ' ', "妈");
        Spell(id, "nihaowawa");
        Require(MenuTexts(id, false)[0] == "特殊词", "Custom pinyin was not promoted.");
        SegmentKey(id, '1', "特殊词");
        foreach (string code in new[] { "abcd", "ABCD" })
        {
            Spell(id, code);
            Require(MenuTexts(id, false).Take(3).SequenceEqual(new[] { "ABCD", "abcd", "XYZM" }),
                    "Literal alias missing for " + code);
            SegmentKey(id, '3');
            SegmentKey(id, Return, "XYZM");
        }

        // Output boundaries alone do not create implicit character mappings.
        File.WriteAllText(path, "MATOU1\nW\tABCD\tXYZX\tXYZ\tX\n", utf8);
        Spell(id, "ABCD");
        SegmentKey(id, '3');
        SegmentKey(id, Tab, "XYZ");
        SegmentKey(id, Return);
        SegmentKey(id, ' ', "X");
        Spell(id, "D");
        Require(!MenuTexts(id, false).Contains("X"), "A cut created an unwanted D -> X entry.");
        SegmentKey(id, Escape);
        File.WriteAllText(path, user + "W\tD\tX\n", utf8);
        Spell(id, "D");
        Require(MenuTexts(id, false).Take(3).SequenceEqual(new[] { "D", "d", "X" }),
                "The explicitly paired D -> X was not offered.");
        SegmentKey(id, '3', "X");
        Console.WriteLine("PASS XYZ|X preset independent of an explicit D -> X mapping");

        // Saving while a menu is open must not reinterpret a visible number.
        Spell(id, "nima");
        File.WriteAllText(path, user + "P\t你妈\n", utf8);
        var other = RimeCreateSession();
        try
        {
            Require(other != IntPtr.Zero && RimeSelectSchema(other, "mafu") != 0, "No second session.");
            RimeSetProperty(other, "client_app", "League of Legends.exe");
            Spell(other, "nima");
            Require(!MenuTexts(other, false, 6).Contains("糙米M"), "The new session did not see the saved profile.");
            SegmentKey(other, Escape);
        }
        finally { if (other != IntPtr.Zero) RimeDestroySession(other); }
        SegmentKey(id, '3');
        CheckPieces(id, ' ', false, "糙", "米", "M");
        Spell(id, "nima");
        var protectedMenu = MenuTexts(id, false, 6);
        Require(!protectedMenu.Contains("糙米M") && !protectedMenu.Contains("自订前缀"),
                "A protected phrase leaked a custom rewrite.");
        SegmentKey(id, Escape);

        // A malformed edit keeps the previous valid configuration, never stock rules.
        File.WriteAllText(path, "MATOU1\nW\t你妈\t错误切分\t缺\t字\n", utf8);
        Spell(id, "nima");
        Require(MenuTexts(id, false, 6).SequenceEqual(protectedMenu), "Invalid edit replaced a valid snapshot.");
        SegmentKey(id, Escape);
        File.WriteAllText(path, "MATOU1\n", utf8);
        Spell(id, "xialumeishan");
        var empty = MenuTexts(id, false, 6);
        Require(empty[0] != "下路没闪" && !empty.Contains("下路没⚡"),
                "An empty profile resurrected a bundled phrase or rule.");
        SegmentKey(id, Escape);
        Spell(id, "nihaowawa");
        Require(!MenuTexts(id, false).Contains("特殊词"), "Removed custom term still active.");
        SegmentKey(id, Escape);

        File.WriteAllText(path, user + "K\tsend\tEnter\nK\tsplit\tCtrl+Shift+J\nK\tcommit\tF1\n" +
                          "K\tundo\tAlt+2\nK\tcancel\tF3\nK\tnext\tF5\n", utf8);
        Spell(id, "abcd");
        SegmentKey(id, '3');
        Require(RimeProcessKey(id, '2', 8) != 0 && TakeCommit(id) == "" &&
                MenuTexts(id, false)[0] == "ABCD", "Custom undo failed.");
        SegmentKey(id, '3');
        SegmentKey(id, 0xffc0); // F3
        Require(MenuTexts(id, false).Length == 0, "Custom cancel failed.");
        Spell(id, "abcd");
        SegmentKey(id, '3');
        SegmentKey(id, 0xffbe, "XYZM"); // F1
        Spell(id, "abcd");
        SegmentKey(id, '3');
        RimeProcessKey(id, 0xffe3, 0); // modifier-only Control and Shift events must not cancel the queue
        RimeProcessKey(id, 0xffe1, 4);
        Require(RimeProcessKey(id, 'j', 5) != 0 && TakeCommit(id) == "XY", "Ctrl+Shift+J failed.");
        SegmentKey(id, Return);
        SegmentKey(id, ' ');
        SegmentKey(id, 0xffc2, "ZM"); // F5 (F4 belongs to Weasel's scheme switcher)
        RimeSetProperty(id, "client_app", "other.exe");
        Spell(id, "abcd");
        SegmentKey(id, '3', "XYZM");
        Require(MenuTexts(id, false).Length == 0, "A preset opened outside supported clients.");
        Console.WriteLine("PASS personal terms, ordered rewrites, preset pieces, custom keys, protection and hot reload");
        CheckAutoSpace(id, path);
        CheckAllChat(id, path);
        CheckQuickInput(id, path);
        CheckRatios(id, path);
#if RECOMMENDED
        // Keep the editor's JSON and backup separate from the synthetic test
        // profile. Publish just its runtime file into this disposable session.
        string recommended = Path.Combine(parent.FullName, "recommended-user");
        new Matou.ProfileStore(recommended).Initialize(true);
        File.Copy(Path.Combine(recommended, "matou-user.tsv"), path, true);
        CheckSingleRecommendation(id);
        RimeSetProperty(id, "client_app", "League of Legends.exe");
        foreach (string raw in new[] { "shi", "caozuo", "shijie", "mingtian", "chongkai" })
        {
            Spell(id, raw);
            var first = MenuTexts(id, false, 6);
            Require(first.Length == 6 && first.Distinct().Count() == 6, "Bad first page for " + raw);
            SegmentKey(id, 0xff56);
            var next = MenuTexts(id, false, 6);
            Require(next.Length > 0 && first.Concat(next).Distinct().Count() == 6 + next.Length,
                    "Duplicate or missing choices on next page for " + raw);
            SegmentKey(id, Escape);
        }
        Console.WriteLine("PASS single recommendation: ProfileStore -> TSV -> Rime, paging and deduplication");
#if SINGLE_ONLY
        CheckPinyinLearning(id, path);
#endif
#endif
    }
#if SINGLE_ONLY
    private static void CheckPinyinLearning(IntPtr id, string path)
    {
        const string game = "League of Legends.exe";
        RimeSetProperty(id, "client_app", game);
        Spell(id, "daji");
        var original = MenuTexts(id, false);
        Require(original[0] != "大忌" && original.Contains("大忌"), "Need an unlearned homophone");
        SegmentKey(id, '1' + Array.IndexOf(original, "大忌"), "大忌");
        foreach (string client in new[] { game, "notepad.exe", "other.exe" })
        {
            RimeSetProperty(id, "client_app", client);
            Spell(id, "daji");
            Require(MenuTexts(id, false)[0] == "大忌", "Pinyin promotion failed in " + client);
            SegmentKey(id, ' ', "大忌");
        }
        // Pin a different first candidate and use the second rewrite repeatedly.
        // Removing the manual rules should reveal the same learned homophone.
        byte[] snapshot = File.ReadAllBytes(path);
        try
        {
            File.WriteAllText(path, "MATOU1\nT\t大吉\tdaji\nW\t大吉\t大计\nW\t大吉\t打击\n", new UTF8Encoding(false));
            RimeSetProperty(id, "client_app", game);
            for (int i = 0; i < 4; ++i)
            {
                Spell(id, "daji");
                var names = MenuTexts(id, false, 2, 2);
                Require(names[0] == "大吉" && names[2] == "大计" && names[3] == "打击", "Manual priority changed");
                if (i == 0) SegmentKey(id, '1', "大吉");
                else SegmentKey(id, '4', "打击");
            }
        }
        finally { File.WriteAllBytes(path, snapshot); }
        Spell(id, "daji");
        Require(MenuTexts(id, false)[0] == "大忌", "Manual terms or rewrites overrode learned pinyin");
        SegmentKey(id, Escape);
        Console.WriteLine("PASS ordinary pinyin promotion across clients and stable manual terms/rewrites");
    }
#endif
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
#if SINGLE_ONLY
            if (args[3] == "--verify-learning")
            {
                Require(Directory.Exists(Path.Combine(args[1], "mafu_pinyin.userdb")), "Missing private pinyin database");
                RimeSetProperty(id, "client_app", "League of Legends.exe");
                Spell(id, "daji");
                Require(MenuTexts(id, false)[0] == "大忌", "Pinyin learning lost after redeployment");
                SegmentKey(id, Escape);
                Console.WriteLine("PASS private pinyin history after schema redeployment and engine restart");
                return 0;
            }
#endif
            if (current == "mafu")
            {
                CheckLiterals(id);
#if SINGLE_ONLY
                CheckSingleRecommendation(id);
#else
                CheckSegments(id);
#endif
            }
            for (int i = 4; i < args.Length; i++) Check(id, args[i], int.Parse(args[3]), current == "mafu");
            if (current == "mafu") CheckPersonalProfile(id, args[1]);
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
