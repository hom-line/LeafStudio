extern alias leafcore;

using System.Text.Json.Nodes;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.UI.Projects;

internal enum CompareKind { Same, Changed, Added, Removed, Moved }

/// <summary>One line of the comparison. <see cref="Count"/>: how many blocks next to each other did not change (Same).
/// <see cref="First"/>: the first line of its block.</summary>
internal sealed record CompareRow(CompareKind Kind, string Old, string New, int Count, bool First);

/// <summary>S6.35 (Q4 A): 原來 and 改成, side by side, with what is removed. Below a block's text stands what
/// the text does not show (bold, where a quote is from…), so that two sides that differ never look the same. Nothing is cut off: a long block becomes several lines, and the list builds only those it shows.</summary>
internal static class ProposalCompare
{
    public const int MaxChars = 400, MaxLines = 12;

    public static IReadOnlyList<CompareRow> Rows(BlockDocument old, BlockDocument now, Func<string, string> t)
    {
        var at = old.Blocks.Select((b, i) => (b.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var kept = now.Blocks.Select(b => b.Id).ToHashSet();
        var rows = new List<CompareRow>();
        int same = 0, next = 0, furthest = -1;
        void Flush()
        {
            if (same > 0) rows.Add(new CompareRow(CompareKind.Same, "", "", same, true));
            same = 0;
        }
        void Add(CompareKind kind, NoteBlock? a, NoteBlock? b)
        {
            Flush();
            var (x, y) = (Full(a, b, t), Full(b, a, t));
            // a difference the words do not say (a space at the end): the blocks as they are stored
            if (kind == CompareKind.Changed && x == y) (x, y) = (Stored(a!), Stored(b!));
            var left = Parts(x);
            var right = Parts(y);
            for (int i = 0; i < Math.Max(1, Math.Max(left.Count, right.Count)); i++)
                rows.Add(new CompareRow(kind, left.ElementAtOrDefault(i) ?? "", right.ElementAtOrDefault(i) ?? "", 0, i == 0));
        }
        void Gone(int until)
        {
            for (; next < until; next++)
                if (!kept.Contains(old.Blocks[next].Id)) Add(CompareKind.Removed, old.Blocks[next], null);
        }
        foreach (var b in now.Blocks)
        {
            if (!at.TryGetValue(b.Id, out int i))
            {
                Add(CompareKind.Added, null, b);
                continue;
            }
            Gone(i);
            var was = old.Blocks[i];
            if (DocumentJson.BlockJson(was) != DocumentJson.BlockJson(b)) Add(CompareKind.Changed, was, b);
            else if (i < furthest) Add(CompareKind.Moved, was, b);
            else same++;
            furthest = Math.Max(furthest, i);
        }
        Gone(old.Blocks.Count);
        Flush();
        return rows;
    }

    private static readonly string[] Seen = ["text", "items", "rows", "level", "ordered", "latex", "alt"];

    /// <summary>The block's text, then what is not in it and not the same in <paramref name="other"/>. A block without text (a sound, a
    /// task card, one of a newer version): as it is stored.</summary>
    private static string Full(NoteBlock? block, NoteBlock? other, Func<string, string> t)
    {
        if (block is null) return "";
        string text = block.IsUnknown ? "" : BridgeStore.Markdown(new BlockDocument([block])).TrimEnd();
        if (text.Length == 0) return Stored(block);
        var more = new List<string>();
        foreach (var (key, value) in block.Data)
        {
            if (Seen.Contains(key) || value is null || value is JsonArray { Count: 0 } || other is { IsUnknown: false } && JsonNode.DeepEquals(value, other.Data[key])) continue;
            more.Add(key == "marks" && value is JsonArray marks ? string.Join("、", marks.Select(m => Mark(block, m!, t))) : key + ": " + Plain(value));
        }
        if (block.ProvenanceRefs is { Count: > 0 } refs && !(other?.ProvenanceRefs ?? []).SequenceEqual(refs)) more.Add(t("projects.note.compare.source") + " " + string.Join("、", refs));
        return more.Count == 0 ? text : text + "\n〔" + string.Join("；", more) + "〕";
    }

    private static string Stored(NoteBlock block) => JsonNode.Parse(DocumentJson.BlockJson(block))!.ToJsonString(Readable);

    private static string Plain(JsonNode value) => value is JsonValue v && v.TryGetValue<string>(out var s) ? s : value.ToJsonString(Readable);

    private static readonly System.Text.Json.JsonSerializerOptions Readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Mark(NoteBlock block, JsonNode mark, Func<string, string> t)
    {
        string kind = (string?)mark["kind"] ?? "", on = (string?)(mark["item"] is { } i ? block.Data["items"]?[(int)i] : block.Data["text"]) ?? "";
        int start = Math.Clamp((int?)mark["start"] ?? 0, 0, on.Length), end = Math.Clamp((int?)mark["end"] ?? 0, start, on.Length);
        return t("projects.note.compare.mark." + kind) + "「" + on[start..end] + "」";
    }

    internal static List<string> Parts(string text)
    {
        var parts = new List<string>();
        for (int at = 0; at < text.Length;)
        {
            int end = at, lines = 0, line = -1;
            while (end < text.Length && end - at < MaxChars && lines < MaxLines)
                if (text[end++] == '\n') (lines, line) = (lines + 1, end);
            if (end < text.Length && lines < MaxLines && line > at) end = line;             // whole lines, where there are some
            if (end < text.Length && char.IsHighSurrogate(text[end - 1]) && end - at > 1) end--;
            parts.Add(text[at..end].TrimEnd('\n', '\r'));
            at = end;
        }
        return parts;
    }
}
