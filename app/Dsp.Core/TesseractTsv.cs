using System.Globalization;
using System.Text;

namespace DuplexScanPDF.Dsp;

/// <summary>The line aggregation performed by ocr_multilang.parse_tesseract_tsv.</summary>
internal static class TesseractTsv
{
    private sealed record Word(int X, int Y, int Width, int Height, string Text, double Confidence);

    internal static IReadOnlyList<OcrLine> Parse(string tsv, double minConfidence = 0.45)
    {
        var groups = new Dictionary<(string?, string?, string?, string?), List<Word>>();
        using var reader = new StringReader(tsv.TrimStart('\ufeff'));
        string? header = reader.ReadLine();
        if (header is null) return [];
        var columns = header.Split('\t');
        var names = columns.Select((name, index) => (name, index))
            .ToDictionary(item => item.name, item => item.index, StringComparer.Ordinal);
        string? Field(string[] fields, string name) =>
            names.TryGetValue(name, out int index) && index < fields.Length ? fields[index] : null;

        string? row;
        while ((row = reader.ReadLine()) is not null)
        {
            var fields = row.Split('\t');
            if (!int.TryParse(Field(fields, "level"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int level) || level != 5)
                continue;
            string word = (Field(fields, "text") ?? "").Trim();
            if (!double.TryParse(Field(fields, "conf") is { Length: > 0 } raw ? raw : "-1",
                    NumberStyles.Float, CultureInfo.InvariantCulture, out double rawConfidence)) continue;
            double confidence = rawConfidence / 100.0;
            if (word.Length == 0 || !(minConfidence <= confidence && confidence <= 1)) continue;
            if (!int.TryParse(Field(fields, "left"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
                !int.TryParse(Field(fields, "top"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) ||
                !int.TryParse(Field(fields, "width"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int width) ||
                !int.TryParse(Field(fields, "height"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int height) ||
                width <= 0 || height <= 0) continue;
            var key = (Field(fields, "page_num"), Field(fields, "block_num"),
                Field(fields, "par_num"), Field(fields, "line_num"));
            if (!groups.TryGetValue(key, out var words)) groups.Add(key, words = []);
            words.Add(new Word(x, y, width, height, word, confidence));
        }

        var lines = new List<OcrLine>();
        foreach (var words in groups.Values)
        {
            // LINQ's OrderBy is stable, matching Python list.sort for equal x coordinates.
            var sorted = words.OrderBy(word => word.X).ToArray();
            int left = sorted.Min(word => word.X), top = sorted.Min(word => word.Y);
            int right = sorted.Max(word => word.X + word.Width), bottom = sorted.Max(word => word.Y + word.Height);
            var text = new StringBuilder();
            string previous = "";
            double weighted = 0;
            int weightTotal = 0;
            foreach (var word in sorted)
            {
                if (previous.Length > 0 && !(IsCjk(previous) && IsCjk(word.Text))) text.Append(' ');
                text.Append(word.Text);
                previous = word.Text;
                int weight = Math.Max(1, word.Text.EnumerateRunes().Count());
                weighted += word.Confidence * weight;
                weightTotal += weight;
            }
            double confidence = weighted / weightTotal;
            lines.Add(new OcrLine(text.ToString(), [left, right, right, left], [top, top, bottom, bottom], confidence));
        }
        return lines.OrderBy(line => line.Y.Min()).ThenBy(line => line.X.Min()).ToArray();
    }

    private static bool IsCjk(string value)
    {
        if (value.Length == 0) return false;
        foreach (var rune in value.EnumerateRunes())
        {
            int n = rune.Value;
            if (!((n >= 0x3400 && n <= 0x9fff) || (n >= 0x3040 && n <= 0x30ff) ||
                  (n >= 0xac00 && n <= 0xd7af))) return false;
        }
        return true;
    }
}
