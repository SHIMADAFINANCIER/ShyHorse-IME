using System;
using System.Collections.Generic;
using System.IO;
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
    private static string[] MenuTexts(IntPtr id)
    {
        var ctx = new Context { Size = Marshal.SizeOf(typeof(Context)) - sizeof(int) };
        Require(RimeGetContext(id, ref ctx) != 0, "Missing engine context.");
        try
        {
            Console.WriteLine("Preedit: " + Read(ctx.Composition.Preedit));
            var menu = ctx.Menu;
            var items = new string[menu.Count];
            for (int i = 0; i < items.Length; i++)
            {
                var p = IntPtr.Add(menu.Candidates, i * Marshal.SizeOf(typeof(Candidate)));
                var candidate = (Candidate)Marshal.PtrToStructure(p, typeof(Candidate));
                items[i] = Read(candidate.Text);
                Console.WriteLine("{0}  {1}  {2}", i + 1, items[i], Read(candidate.Note));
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
            Require(items.Length >= 2 && items[0] == "下路没闪" && items[1] == "下鹿没闪",
                    "Mafu original and variant missing from first two positions.");
        Require(index >= 1 && index <= 9 && index <= items.Length, "Candidate index not available.");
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
