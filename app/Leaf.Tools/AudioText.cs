using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Blocks;

namespace Leaf.Tools;

/// <summary>A time in a note's text (S6.19 A6 A): where <c>[m:ss]</c> sits in the text and the time it names.</summary>
public sealed record AudioStamp(int Start, int End, long Milliseconds);

/// <summary>S6.19 (A6, A8 A, ADR-0038): how an audio block reads as text. Pure: the clip comes from the block, the
/// file's name and length (the label) from the caller.</summary>
public static partial class AudioText
{
    /// <summary>12:34, or 1:02:03 from an hour on.</summary>
    public static string Clock(long milliseconds)
    {
        long s = Math.Max(0, milliseconds) / 1000;
        return s >= 3600
            ? string.Create(CultureInfo.InvariantCulture, $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{s / 60}:{s % 60:00}");
    }

    /// <summary>The artifact an audio block names, or null.</summary>
    public static Guid? ArtifactOf(NoteBlock block)
    {
        if (block is not { IsUnknown: false, Kind: "audio" }) return null;
        var r = BlockKinds.References(block).FirstOrDefault(x => x.Kind == "artifact");
        return r.Kind == "artifact" && r.Id != Guid.Empty ? r.Id : null;
    }

    /// <summary>The block's clip: start_ms and end_ms when set (S6.5's audio fields).</summary>
    public static (long? Start, long? End) Clip(NoteBlock block)
    {
        static long? Ms(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var l) ? l : n is JsonValue w && w.TryGetValue<int>(out var i) ? i : null;
        return block is null || block.IsUnknown ? (null, null) : (Ms(block.Data["start_ms"]), Ms(block.Data["end_ms"]));
    }

    /// <summary>The file's name and length, as an export names the audio: 「會議.mp3，長度 12:34」.</summary>
    public static string Label(string fileName, long? durationMs) =>
        durationMs is { } d && d > 0 ? fileName + "，長度 " + Clock(d) : fileName;

    /// <summary>One line for the audio block (A8 A): 〔音訊：會議.mp3，長度 12:34，片段 1:00～2:30〕. Without a label (the
    /// file cannot be seen) only 〔音訊〕 and the clip.</summary>
    public static string Line(NoteBlock block, string? label)
    {
        var (start, end) = Clip(block);
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(label)) parts.Add(label.Trim());
        if (start is not null || end is not null)
            parts.Add("片段 " + Clock(start ?? 0) + "～" + (end is { } e ? Clock(e) : "結束"));
        return parts.Count == 0 ? "〔音訊〕" : "〔音訊：" + string.Join("，", parts) + "〕";
    }

    /// <summary>The times written in <paramref name="text"/> as [m:ss], [mm:ss] or [h:mm:ss] (minutes and seconds 00-59,
    /// at most 99 hours). Only read: the text is not changed.</summary>
    public static IReadOnlyList<AudioStamp> Stamps(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var list = new List<AudioStamp>();
        foreach (Match m in StampPattern().Matches(text))
        {
            int h = m.Groups["h"].Success ? int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture) : 0;
            int min = int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture), sec = int.Parse(m.Groups["s"].Value, CultureInfo.InvariantCulture);
            if (min > 59 || sec > 59) continue;
            list.Add(new AudioStamp(m.Index, m.Index + m.Length, ((h * 60L + min) * 60 + sec) * 1000));
            if (list.Count >= MaxStamps) break;
        }
        return list;
    }

    /// <summary>At most this many times are read from one block (the page shows one button each).</summary>
    public const int MaxStamps = 50;

    [GeneratedRegex(@"\[(?:(?<h>\d{1,2}):(?=\d{2}:))?(?<m>\d{1,2}):(?<s>\d{2})\]", RegexOptions.CultureInvariant)]
    private static partial Regex StampPattern();
}
