using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShyHorse.Cloud;

// A strict subset of DictionaryTransfer v1. No settings, identities or free-form metadata.
internal sealed record DictionaryDocument(string Format, int Version, DictionaryDocument.Library[] Groups,
    DictionaryDocument.Entry[] Records)
{
    internal sealed record Library(int Id, string Name);
    internal sealed record Entry(int Group, string Word, string Py, bool Protected, Choice[] Items);
    internal sealed record Choice(string Text, bool Enabled, int[] Cuts, GridCell[]? Grid);
    [JsonConverter(typeof(GridCellConverter))]
    internal readonly record struct GridCell(string? Word, string? Text, int? WordOffset, int? TextOffset);

    // Bound the cell structure while reading. A dense grid must not allocate a
    // separate JsonDocument per scalar, especially on a small Lighthouse VM.
    private sealed class GridCellConverter : JsonConverter<GridCell>
    {
        public override GridCell Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException();
            var cell = new GridCell(Text(ref reader), Text(ref reader), Offset(ref reader), Offset(ref reader));
            if (!reader.Read() || reader.TokenType != JsonTokenType.EndArray) throw new JsonException();
            return cell;
        }

        private static string? Text(ref Utf8JsonReader reader)
        {
            if (!reader.Read() || reader.TokenType is not (JsonTokenType.Null or JsonTokenType.String))
                throw new JsonException();
            return reader.GetString();
        }

        private static int? Offset(ref Utf8JsonReader reader)
        {
            if (!reader.Read()) throw new JsonException();
            if (reader.TokenType == JsonTokenType.Null) return null;
            if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out int value)) throw new JsonException();
            return value;
        }

        public override void Write(Utf8JsonWriter writer, GridCell cell, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            writer.WriteStringValue(cell.Word);
            writer.WriteStringValue(cell.Text);
            if (cell.WordOffset is int a) writer.WriteNumberValue(a); else writer.WriteNullValue();
            if (cell.TextOffset is int b) writer.WriteNumberValue(b); else writer.WriteNullValue();
            writer.WriteEndArray();
        }
    }
    internal sealed record Plan(string Word, string Py, bool Protected, Choice[] Items);
    internal sealed record Import(string EventId, string[] Ids);

    internal const int MaxBytes = 2 * 1024 * 1024;
    internal const int MaxImportBytes = 4096;
    private static readonly bool[] Supported = LoadGlyphs();
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 12,
        // Serialized documents are returned as application/json with nosniff, never as HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static async Task<T> ReadAsync<T>(Stream body, CancellationToken ct) where T : class
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(body, Options, ct)
                ?? throw new InvalidDataException("请上传完整数据。");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException("数据格式无效，请检查字段和数据类型。");
        }
    }

    internal static async Task<Import> ReadImportAsync(Stream body, CancellationToken ct)
    {
        var report = await ReadAsync<Import>(body, ct);
        static bool Hex(string? s, int size) => s?.Length == size && s.All(char.IsAsciiHexDigitLower);
        Check(Hex(report.EventId, 32) && report.Ids.Length is >= 1 and <= 10 &&
            report.Ids.All(id => Hex(id, 24)) && report.Ids.Distinct().Count() == report.Ids.Length,
            "请提交有效事件和 1～10 个不重复的方案。");
        Array.Sort(report.Ids, StringComparer.Ordinal);
        return report;
    }

    internal static async Task<IEnumerable<SquareEntry>> ReadEntriesAsync(Stream body, CancellationToken ct)
    {
        var doc = await ReadAsync<DictionaryDocument>(body, ct);
        // Validate the entire batch before writing any record. A malformed final
        // cell must not turn an unsuccessful upload into a partial publication.
        doc.Validate();
        return doc.Split();
    }

    private IEnumerable<SquareEntry> Split()
    {
        var createdAt = DateTime.UtcNow;
        // Descending ObjectId order breaks timestamp ties. Allocate in reverse
        // to preserve source order within a single upload.
        for (int i = Records.Length - 1; i >= 0; --i)
        {
            var row = Records[i];
            for (int j = Math.Max(0, row.Items.Length - 1); j >= 0; --j)
            {
                // Only complete alternatives form plans. Never derive words
                // from grid cells, offsets or commit boundaries.
                Choice[] items = row.Items.Length == 0 ? [] : [row.Items[j]];
                var plan = new Plan(row.Word, row.Py, row.Protected, items);
                var json = JsonSerializer.SerializeToUtf8Bytes(plan, Options);
                yield return new SquareEntry
                {
                    CreatedAt = createdAt,
                    Document = Encoding.UTF8.GetString(json),
                    Digest = Convert.ToHexString(SHA256.HashData(json)),
                    Search = (row.Word + "\n" + row.Py + "\n" + items.FirstOrDefault()?.Text).ToLowerInvariant()
                };
            }
        }
    }

    internal static Plan ParsePlan(string json) => JsonSerializer.Deserialize<Plan>(json, Options)!;

    private static bool[] LoadGlyphs()
    {
        using var stream = typeof(DictionaryDocument).Assembly.GetManifestResourceStream("glyphs.json")
            ?? throw new InvalidDataException("缺少对局字体范围。");
        var supported = new bool[65536];
        foreach (var range in JsonSerializer.Deserialize<int[][]>(stream)!)
            Array.Fill(supported, true, range[0], range[1] - range[0] + 1);
        return supported;
    }

    private static void Check([DoesNotReturnIf(false)] bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    private static void CheckText(string text)
    {
        Check(!string.IsNullOrWhiteSpace(text) && text.Length <= 48 && text.All(c => Supported[c]),
            "原词和替写需为 1～48 字，且词库名和词条须使用对局支持的文字。");
    }

    private void Validate()
    {
        Check(Format == "ShyHorse-IME.Dictionary" && Version == 1, "不支持的词库格式或版本。");
        Check(Groups is [{ Id: 1 }], "请一次上传一个词库。");
        var name = Groups[0].Name;
        CheckText(name);
        Check(name.Length <= 16 && name.Trim() != "全部词库", "请检查词库名称。");
        Check(Records.Length is >= 1 and <= 2000, "每次限上传 1～2000 个词条。");
        var words = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Records)
        {
            Check(entry is { Group: 1 }, "词条缺失或词库编号无效。");
            CheckText(entry.Word);
            Check(words.Add(entry.Word), "词库中原词重复。");
            Check(entry.Py.Length <= 64 && entry.Py.All(c => c is >= 'a' and <= 'z'),
                "拼音限 64 个小写英文字母。");
            Check(entry.Items.Length <= 32, "每条原词最多支持 32 个替写结果。");
            var seen = new HashSet<string>(StringComparer.Ordinal) { entry.Word };
            foreach (var choice in entry.Items)
            {
                Check(choice is not null, "请检查替写结果。");
                CheckText(choice.Text);
                Check(seen.Add(choice.Text), "替写结果与原词相同或重复。");
                int previous = 0;
                foreach (int cut in choice.Cuts)
                {
                    Check(cut > previous && cut < choice.Text.Length, "分段位置不正确。");
                    if (choice.Enabled) Check(!choice.Text.AsSpan(previous, cut - previous).IsWhiteSpace(), "请合并空白段。");
                    previous = cut;
                }
                if (choice.Enabled) Check(!choice.Text.AsSpan(previous).IsWhiteSpace(), "请合并空白段。");
                CheckGrid(entry.Word, choice);
            }
        }
    }

    // Grid columns are independent of the cuts used when committing text.
    // Null offsets and one-sided cells are meaningful, including repeated substrings.
    private static void CheckGrid(string word, Choice choice)
    {
        if (choice.Grid is null) return;
        Check(choice.Grid.Length <= 48, "配对格过多。");
        const string invalid = "配对格内容或起点与词条不符。";
        foreach (var cell in choice.Grid)
        {
            CheckPart(word, cell.Word, cell.WordOffset);
            CheckPart(choice.Text, cell.Text, cell.TextOffset);
        }
        static void CheckPart(string full, string? part, int? offset)
        {
            if (offset is int pos)
                Check(!string.IsNullOrEmpty(part) && pos >= 0 && pos <= full.Length - part.Length &&
                    full.AsSpan(pos, part.Length).SequenceEqual(part), invalid);
            else
                Check(string.IsNullOrEmpty(part) || full.Contains(part, StringComparison.Ordinal), invalid);
        }
    }
}
