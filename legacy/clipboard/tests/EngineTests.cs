using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Mafu;

public static class EngineTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static List<Candidate> Check(VariantEngine engine, string input, int batch)
    {
        List<Candidate> page = engine.Generate(input, batch);
        Require(page.Count <= 6 && engine.LastTotal >= page.Count, "Page count: " + input);
        Require(page.All(c => c.Label.Length >= 2 && c.Label.Length <= 5 && c.Text != input), "Bad item: " + input);
        Require(page.Select(c => c.Text).Distinct(StringComparer.Ordinal).Count() == page.Count, "Duplicates: " + input);
        var utf8 = new UTF8Encoding(false, true);
        foreach (var c in page) utf8.GetByteCount(c.Text);
        return page;
    }

    public static void Main(string[] args)
    {
        var engine = args.Length == 0 ? new VariantEngine()
            : new VariantEngine(File.ReadAllText(args[0], Encoding.UTF8));
        Require(engine.EntryCount >= 60, "Did not load the full lexicon");
        Require(Check(engine, "上路", 0).First().Text == "上鹿", "Supplemental variants out of order");
        Require(Check(engine, "我", 0).Any(c => c.Text == "wo"), "Missing pinyin mapping");
        Require(Check(engine, "木", 0).Any(c => c.Text == "M"), "Missing GB2312 initial");
        foreach (var sample in new Dictionary<string, string> {
            { "你妈", "你蟆" }, { "家里死完了", "+里4丸了" }, { "鸡巴", "8==D" },
            { "屌", "8==D" }, { "逼", "(i)" }, { "下路没闪", "下鹿没⚡" }
        })
            Require(Check(engine, sample.Key, 0).Any(v => v.Text == sample.Value), "Missing example: " + sample.Key);

        foreach (string sample in new[] {
            "下路没闪，等一下打龙", "别送，草里插眼", "这波打得好，牛逼",
            "奶妈去草里插眼", "等对面开团，咱们反打", "你好世界", "先逼闪再逼团",
            "R闪！上路没闪，30秒后开龙🎉", "英雄联盟", "猥琐发育，别浪", "这把我们能赢",
            "一起去打野", "给你叠爽了", "你无敌了", "好好打，别挂机", "一二三四五六七八九十"
        })
        {
            var first = Check(engine, sample, 0);
            Require(first.Count >= 3, "Too few suggestions: " + sample);
            Console.WriteLine(sample + " (" + engine.LastTotal + ") " +
                string.Join(" | ", first.Select(v => v.Label + " " + v.Text)));
            var second = Check(engine, sample, 1);
            if (engine.LastTotal > 6)
                Require(second.Any(c => !first.Any(d => d.Text == c.Text)), "Unchanged on refresh: " + sample);
            Require(Check(engine, sample, 0).Select(v => v.Text).SequenceEqual(first.Select(v => v.Text)), "Unstable order");
        }
        foreach (var empty in new[] { null, "", "  ", "🍄🐉🎤", "  3.14 / ADC  " })
            Require(Check(engine, empty, 0).Count == 0 && engine.LastTotal == 0, "Expected no substitutions");
        const string prefix = "AD 2026 🐉⚡ ！", suffix = "，!? Q+R 👩‍🚀";
        foreach (var c in Check(engine, prefix + "草里插眼" + suffix, int.MaxValue))
            Require(c.Text.StartsWith(prefix, StringComparison.Ordinal) && c.Text.EndsWith(suffix, StringComparison.Ordinal),
                "Unexpected change outside Chinese text");
        foreach (var c in Check(engine, "逼闪逼团操作", 0))
            Require(!c.Text.Contains("(i)"), "Ignored tactical context");
        Check(engine, new string('送', 180), -10);
        for (int ch = 0x4e00; ch <= 0x9fff; ch += 7)
            Check(engine, ((char)ch).ToString(), ch);
        Console.WriteLine("Engine tests passed.");
    }
}
