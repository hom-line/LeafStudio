using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Blocks;
using Leaf.Contracts;

namespace Leaf.Workspace;

public sealed record ImportNote(string Code, int Count);

public sealed record ImportStats(int Headings, int Paragraphs, int Lists, int Quotes, int Code, int Tables);

public sealed record ImportResult(IReadOnlyList<NoteBlock> Blocks, ImportStats Stats, IReadOnlyList<ImportNote> Notes);

public static partial class FileImport
{
    public const int MaxTextBytes = 2 << 20;

    public static Result<string> Decode(byte[] bytes)
    {
        if (bytes is null) return Result<string>.Fail(LeafErrors.FieldMissing, "bytes");
        if (bytes.Length > MaxTextBytes) return Result<string>.Fail(LeafErrors.ArtifactFormat, "too_large");
        ReadOnlySpan<byte> input = bytes;
        Encoding encoding = new UTF8Encoding(false, true);
        if (input.StartsWith(new byte[] { 0xff, 0xfe }))
        {
            encoding = new UnicodeEncoding(false, false, true);
            input = input[2..];
        }
        else if (input.StartsWith(new byte[] { 0xfe, 0xff }))
        {
            encoding = new UnicodeEncoding(true, false, true);
            input = input[2..];
        }
        else if (input.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) input = input[3..];

        try
        {
            string text = encoding.GetString(input);
            return text.Contains('\0')
                ? Result<string>.Fail(LeafErrors.ArtifactFormat, "not_text")
                : Result<string>.Success(Normalize(text));
        }
        catch (DecoderFallbackException)
        {
            return Result<string>.Fail(LeafErrors.ArtifactFormat, "not_utf8");
        }
    }

    public static Result<ImportResult> Text(string text) =>
        text is null ? Result<ImportResult>.Fail(LeafErrors.FieldMissing, "text") : ReadMarkdown(text, recognizeMarkup: false);

    public static Result<ImportResult> Markdown(string text) =>
        text is null ? Result<ImportResult>.Fail(LeafErrors.FieldMissing, "text") : ReadMarkdown(text, recognizeMarkup: true);

    private static Result<ImportResult> ReadMarkdown(string text, bool recognizeMarkup)
    {
        var import = new Import();
        string[] lines = Normalize(text).Split('\n');
        int index = 0;
        while (index < lines.Length && import.Failure is null)
        {
            string line = lines[index];
            if (string.IsNullOrWhiteSpace(line))
            {
                index++;
                continue;
            }

            if (recognizeMarkup && IsFence(line) is { } fence)
                ReadCode(import, lines, ref index, fence);
            else if (recognizeMarkup && TryHeading(line, out int level, out string heading))
            {
                import.Add("heading", new JsonObject { ["level"] = level, ["text"] = heading });
                index++;
            }
            else if (recognizeMarkup && line.StartsWith('>'))
                ReadQuote(import, lines, ref index);
            else if (recognizeMarkup && IsTable(lines, index))
                ReadMarkdownTable(import, lines, ref index);
            else if (recognizeMarkup && ListItem().Match(line) is { Success: true } item)
                ReadList(import, lines, ref index, item.Groups["number"].Success);
            else
            {
                int start = index++;
                while (index < lines.Length && !string.IsNullOrWhiteSpace(lines[index])
                    && (!recognizeMarkup || !StartsBlock(lines, index))) index++;
                AddParagraphs(import, string.Join('\n', lines, start, index - start));
            }
        }
        return import.Finish();
    }

    [GeneratedRegex(@"^(?<level>#{1,6})\s+(?<text>.*)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^[ \t]{0,3}(?<marker>`{3,}|~{3,})(?<language>.*)$")]
    private static partial Regex Fence();

    [GeneratedRegex(@"^(?<indent>[ \t]*)(?:[-*+]|(?<number>[0-9]+)[.)])[ \t](?<text>.*)$")]
    private static partial Regex ListItem();

    /// <summary>An opening fence: a backtick fence's info string has no backtick (```a``` is text, agy's review).</summary>
    private static Match? IsFence(string line)
    {
        var m = Fence().Match(line);
        if (!m.Success) return null;
        return m.Groups["marker"].Value[0] == '`' && m.Groups["language"].Value.Contains('`') ? null : m;
    }

    /// <summary>A closing run of # is removed only after a space (# C# keeps its #, agy's review).</summary>
    private static bool TryHeading(string line, out int level, out string text)
    {
        Match match = Heading().Match(line);
        level = match.Groups["level"].Length;
        text = match.Groups["text"].Value.TrimEnd();
        if (text.All(c => c == '#')) text = "";
        else
        {
            // closing hashes after a space; by hand, because a pattern is slow on very many spaces (S6.35)
            string open = text.TrimEnd('#');
            if (open.Length < text.Length && open[^1] is (' ' or '\t')) text = open;
        }
        text = text.Trim();
        return match.Success && text.Length is > 0 and <= 1000;
    }

    private static bool StartsBlock(string[] lines, int index)
    {
        string line = lines[index];
        return IsFence(line) is not null || TryHeading(line, out _, out _) || line.StartsWith('>')
            || IsTable(lines, index) || ListItem().IsMatch(line);
    }

    private static void ReadCode(Import import, string[] lines, ref int index, Match fence)
    {
        string marker = fence.Groups["marker"].Value;
        string language = fence.Groups["language"].Value.Trim().ToLowerInvariant();
        int start = ++index;
        while (index < lines.Length && !ClosesFence(lines[index], marker)) index++;
        string code = string.Join('\n', lines, start, index - start);
        if (index < lines.Length) index++;
        if (language.Length != 0 && BlockKinds.Validate(NoteBlock.Of("code", new JsonObject { ["text"] = "", ["language"] = language })) is not null)
            language = "";
        // S6.16 (Claude): code longer than a block holds is split like a paragraph, each part with the language
        foreach (string part in Chunks(code))
        {
            var data = new JsonObject { ["text"] = part };
            if (language.Length != 0) data["language"] = language;
            import.Add("code", data);
        }
    }

    private static bool ClosesFence(string line, string marker)
    {
        string trimmed = line.Trim();
        return trimmed.Length >= marker.Length && trimmed.All(character => character == marker[0]);
    }

    private static void ReadQuote(Import import, string[] lines, ref int index)
    {
        var quote = new List<string>();
        while (index < lines.Length && lines[index].StartsWith('>'))
        {
            string line = lines[index++];
            quote.Add(line.StartsWith("> ", StringComparison.Ordinal) ? line[2..] : line[1..]);
        }
        foreach (string part in Chunks(string.Join('\n', quote)))
            import.Add("quote", new JsonObject { ["text"] = part });
    }

    private static void ReadList(Import import, string[] lines, ref int index, bool ordered)
    {
        var items = new List<StringBuilder>();
        while (index < lines.Length && !string.IsNullOrWhiteSpace(lines[index]))
        {
            string line = lines[index];
            Match item = ListItem().Match(line);
            if (item.Success)
            {
                bool nested = item.Groups["indent"].Length > 0;
                if (!nested && item.Groups["number"].Success != ordered) break;
                if (nested) import.Count("nested_list_flattened");
                items.Add(new StringBuilder(item.Groups["text"].Value));
            }
            else if (char.IsWhiteSpace(line[0]))
                items[^1].Append(' ').Append(line.TrimStart());
            else break;
            index++;
        }
        // S6.16 (Claude): a list longer than a block holds becomes several lists
        foreach (var chunk in items.Chunk(BlockKinds.MaxListItems))
            import.Add("list", new JsonObject
            {
                ["ordered"] = ordered,
                ["items"] = new JsonArray([.. chunk.Select(item => JsonValue.Create(item.ToString()))]),
            });
    }

    private static void AddParagraphs(Import import, string text)
    {
        foreach (string part in Chunks(text))
        {
            if (import.Failure is not null) return;
            import.Add("paragraph", new JsonObject { ["text"] = part });
        }
    }

    /// <summary>The text in parts of at most <see cref="BlockKinds.MaxText"/> characters: cut after the last line
    /// break before the limit, or at the limit (never inside a surrogate pair).</summary>
    internal static IEnumerable<string> Chunks(string text)
    {
        int start = 0;
        while (text.Length - start > BlockKinds.MaxText)
        {
            int length = BlockKinds.MaxText;
            int newline = text.LastIndexOf('\n', start + length - 1, length);
            if (newline > start) length = newline - start + 1;
            else length = SafeLength(text, start, length);
            yield return text.Substring(start, length);
            start += length;
        }
        yield return text[start..];
    }

    internal static int SafeLength(string text, int start, int length) =>
        start + length < text.Length && char.IsHighSurrogate(text[start + length - 1])
            && char.IsLowSurrogate(text[start + length]) ? length - 1 : length;

    private static bool IsTable(string[] lines, int index) =>
        index + 1 < lines.Length && HasPipe(lines[index]) && HasPipe(lines[index + 1])
        && MarkdownCells(lines[index + 1]).All(cell =>
            cell.Contains('-') && cell.All(c => c is '-' or ':' || char.IsWhiteSpace(c)));

    private static bool HasPipe(string line)
    {
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '\\' && i + 1 < line.Length && line[i + 1] == '|') i++;
            else if (line[i] == '|') return true;
        }
        return false;
    }

    private static string[] MarkdownCells(string line)
    {
        line = line.Trim();
        var cells = new List<string>();
        var cell = new StringBuilder();
        int start = line.StartsWith('|') ? 1 : 0;
        bool trailingPipe = false;
        for (int i = start; i < line.Length; i++)
        {
            trailingPipe = line[i] == '|';
            if (trailingPipe)
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else if (line[i] == '\\' && i + 1 < line.Length && line[i + 1] == '|')
                cell.Append(line[++i]);
            else cell.Append(line[i]);
        }
        if (!trailingPipe) cells.Add(cell.ToString().Trim());
        return [.. cells];
    }

    private static void ReadMarkdownTable(Import import, string[] lines, ref int index)
    {
        string[] header = MarkdownCells(lines[index]);
        index += 2;
        int start = index;
        while (index < lines.Length && HasPipe(lines[index])) index++;
        AddTable(import, header, lines.Skip(start).Take(index - start).Select(MarkdownCells),
            "table_cells_padded", "table_cells_cut");
    }

    public static Result<ImportResult> Csv(string text)
    {
        if (text is null) return Result<ImportResult>.Fail(LeafErrors.FieldMissing, "text");
        var import = new Import();
        text = Normalize(text);
        if (text.StartsWith('\ufeff')) text = text[1..];
        if (string.IsNullOrWhiteSpace(text)) return import.Finish();

        char delimiter = ChooseDelimiter(text);
        using var records = CsvRecords(text, delimiter).GetEnumerator();
        if (records.MoveNext())
        {
            if (records.Current is { } header)
                AddTable(import, header, RemainingRecords(records), "rows_padded", "rows_cut");
            else import.Invalid("invalid_csv");
        }
        return import.Finish();
    }

    private static IEnumerable<string[]?> RemainingRecords(IEnumerator<string[]?> records)
    {
        while (records.MoveNext()) yield return records.Current;
    }

    private static char ChooseDelimiter(string text)
    {
        char[] delimiters = [',', ';', '\t'];
        int[] counts = new int[delimiters.Length];
        bool quoted = false;
        bool atFieldStart = true;
        foreach (char c in text.AsSpan().TrimStart('\n'))
        {
            if (c == '"' && (quoted || atFieldStart))
            {
                quoted = !quoted;
                // A quote immediately after closing may be an escaped quote.
                atFieldStart = true;
                continue;
            }
            if (quoted) continue;
            if (c == '\n') break;
            int index = Array.IndexOf(delimiters, c);
            atFieldStart = index >= 0;
            if (atFieldStart) counts[index]++;
        }
        int max = counts.Max();
        return counts.Count(n => n == max) > 1 ? ',' : delimiters[Array.IndexOf(counts, max)];
    }

    private static IEnumerable<string[]?> CsvRecords(string text, char delimiter)
    {
        int position = 0;
        while (position < text.Length)
        {
            if (text[position] == '\n')
            {
                position++;
                continue;
            }

            var fields = new List<string>();
            do
            {
                string? field = ReadField(text, delimiter, ref position);
                if (field is null)
                {
                    yield return null;
                    yield break;
                }
                fields.Add(field);
                if (position == text.Length || text[position++] == '\n') break;
            } while (true);
            yield return [.. fields];
        }
    }

    private static string? ReadField(string text, char delimiter, ref int position)
    {
        if (position < text.Length && text[position] == '"')
        {
            var value = new StringBuilder();
            position++;
            while (position < text.Length)
            {
                char c = text[position++];
                if (c == '"')
                {
                    if (position == text.Length || text[position] == delimiter || text[position] == '\n')
                        return value.ToString();
                    if (text[position++] != '"') return null;
                }
                value.Append(c);
            }
            return null;
        }

        int start = position;
        while (position < text.Length && text[position] != delimiter && text[position] != '\n')
            if (text[position++] == '"') return null;
        return text[start..position];
    }

    private static void AddTable(Import import, string[] header, IEnumerable<string[]?> records,
        string padded, string cut)
    {
        if (header.Length > BlockKinds.MaxTableColumns)
        {
            import.Invalid("too_many_columns");
            return;
        }

        var columns = new JsonArray();
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < header.Length; i++)
        {
            string name = header[i];
            if (string.IsNullOrWhiteSpace(name))
            {
                name = ColumnName(i);
                import.Count("column_names_filled");
            }

            name = TruncateName(name, 200);
            string unique = name;
            for (int number = 2; !names.Add(unique); number++)
            {
                string suffix = " (" + number.ToString(CultureInfo.InvariantCulture) + ")";
                unique = TruncateName(name, 200 - suffix.Length) + suffix;
            }
            if (unique != name) import.Count("column_names_renamed");
            columns.Add(new JsonObject { ["name"] = unique });
        }

        var rows = new JsonArray();
        foreach (string[]? record in records)
        {
            string? error = record switch
            {
                null => "invalid_csv",
                { Length: > BlockKinds.MaxTableColumns } => "too_many_columns",
                _ when rows.Count == BlockKinds.MaxTableRows => "too_many_rows",
                _ when record.Any(cell => cell.Length > BlockKinds.MaxCell) => "cell_too_long",
                _ => null,
            };
            if (error is not null)
            {
                import.Invalid(error);
                return;
            }

            if (record!.Length < header.Length) import.Count(padded);
            if (record.Length > header.Length) import.Count(cut);
            var cells = new JsonArray();
            for (int i = 0; i < header.Length; i++) cells.Add(i < record.Length ? record[i] : "");
            rows.Add(cells);
        }
        import.Add("table", new JsonObject { ["columns"] = columns, ["rows"] = rows });
    }

    internal static string TruncateName(string name, int limit) =>
        name.Length <= limit ? name : name[..SafeLength(name, 0, limit)];

    internal static string ColumnName(int index) =>
        (index < 26 ? "" : ((char)('A' + index / 26 - 1)).ToString()) + (char)('A' + index % 26);

    private static string Normalize(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private sealed class Import
    {
        private readonly List<NoteBlock> _blocks = [];
        private readonly Dictionary<string, int> _notes = new(StringComparer.Ordinal);

        public Failure? Failure { get; private set; }

        public void Count(string code) => _notes[code] = _notes.GetValueOrDefault(code) + 1;

        public void Invalid(string detail) => Failure = new Failure(LeafErrors.ArtifactFormat, detail);

        public void Add(string kind, JsonObject data)
        {
            if (_blocks.Count == DocumentJson.MaxBlocks)
            {
                Failure = new Failure(LeafErrors.NoteTooLarge, "blocks");
                return;
            }

            var block = NoteBlock.Of(kind, data);
            Failure = BlockKinds.Validate(block);
            if (Failure is null) _blocks.Add(block);
        }

        public Result<ImportResult> Finish()
        {
            if (Failure is { } failure) return Result<ImportResult>.Fail(failure.Error, failure.Detail);
            if (Encoding.UTF8.GetByteCount(DocumentJson.Write(new BlockDocument(_blocks))) > DocumentJson.MaxBytes)
                return Result<ImportResult>.Fail(LeafErrors.NoteTooLarge, "bytes");

            int Total(string kind) => _blocks.Count(block => block.Kind == kind);

            var stats = new ImportStats(Total("heading"), Total("paragraph"), Total("list"),
                Total("quote"), Total("code"), Total("table"));
            return Result<ImportResult>.Success(new ImportResult(_blocks.AsReadOnly(), stats,
                _notes.Select(note => new ImportNote(note.Key, note.Value)).ToArray()));
        }
    }
}
