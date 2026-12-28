using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DuplexScanPDF.Dsp;

/// <summary>GlyphSense V7.93 portable capture JSON and size-preserving board rebase.</summary>
internal static class HandwritingCaptureStore
{
    private const string Schema = "duplexscanpdf.glyphsense.ink-sample.v1";
    private const int MaxBytes = 8_000_000;

    internal static byte[] Export(IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes,
        int width, int height, string label, bool confirmed)
    {
        var paths = ValidateGeometry(strokes, width, height);
        if (label is null || label.EnumerateRunes().Count() > 300) throw new AlgoException("BAD_ARGUMENT");
        confirmed = confirmed && label.Trim().Length > 0;
        var board = new object?[] { width, height };
        var raw = PythonJson.Dumps(new Dictionary<string, object?>
        {
            ["strokes"] = paths, ["canvas_size"] = board,
        }, sortKeys: true, compact: true);
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
        var capture = new Dictionary<string, object?>
        {
            ["schema"] = Schema,
            ["app_version"] = "V0.10.1",
            ["captured_at_utc"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.ffffff+00:00"),
            ["provenance"] = "user_explicit_local_export",
            ["coordinate_system"] = "normalized_canvas_0_to_1",
            ["canvas_size"] = board,
            ["strokes"] = paths,
            ["ink_sha256"] = digest,
            ["label"] = confirmed ? label.Trim() : "",
            ["label_confirmed"] = confirmed,
            ["pressure_source"] = "not_recorded",
            ["pdf_contents_included"] = false,
            ["uploaded"] = false,
        };
        string payload = PythonJson.Dumps(capture, indent: 2) + "\n";
        byte[] bytes = Encoding.UTF8.GetBytes(payload.Replace("\n", "\r\n"));
        if (bytes.Length > MaxBytes) throw new AlgoException("BAD_ARGUMENT");
        return bytes;
    }

    internal static HwCapture Import(string source, int targetWidth, int targetHeight)
    {
        if (!File.Exists(source)) throw new AlgoException("SOURCE_NOT_FOUND");
        if (new FileInfo(source).Length > MaxBytes) throw new AlgoException("CAPTURE_INVALID");
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(source, new UTF8Encoding(false, true)));
            var data = doc.RootElement;
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("schema", out var schema) ||
                schema.ValueKind != JsonValueKind.String || schema.GetString() != Schema)
                throw new AlgoException("CAPTURE_INVALID");
            var board = data.GetProperty("canvas_size");
            if (board.ValueKind != JsonValueKind.Array || board.GetArrayLength() != 2 ||
                !board[0].TryGetInt32(out int width) || !board[1].TryGetInt32(out int height) ||
                width is < 80 or > 8000 || height is < 80 or > 8000 ||
                targetWidth is < 80 or > 8000 || targetHeight is < 80 or > 8000)
                throw new AlgoException("CAPTURE_INVALID");
            var ink = data.GetProperty("strokes");
            if (ink.ValueKind != JsonValueKind.Array || ink.GetArrayLength() is < 1 or > 256)
                throw new AlgoException("CAPTURE_INVALID");
            var strokes = new List<IReadOnlyList<(double X, double Y)>>();
            foreach (var path in ink.EnumerateArray())
            {
                if (path.ValueKind != JsonValueKind.Array || path.GetArrayLength() is < 1 or > 5000)
                    throw new AlgoException("CAPTURE_INVALID");
                var points = new List<(double X, double Y)>();
                foreach (var point in path.EnumerateArray())
                {
                    if (point.ValueKind != JsonValueKind.Array || point.GetArrayLength() != 2)
                        throw new AlgoException("CAPTURE_INVALID");
                    double x = Number(point[0]), y = Number(point[1]);
                    if (!double.IsFinite(x) || !double.IsFinite(y) || x < 0 || x > 1 || y < 0 || y > 1)
                        throw new AlgoException("CAPTURE_INVALID");
                    points.Add((Math.Round(x, 8, MidpointRounding.ToEven), Math.Round(y, 8, MidpointRounding.ToEven)));
                }
                strokes.Add(points);
            }
            string label = "";
            if (data.TryGetProperty("label", out var labelNode))
            {
                if (labelNode.ValueKind != JsonValueKind.String) throw new AlgoException("CAPTURE_INVALID");
                label = labelNode.GetString()!;
            }
            if (label.EnumerateRunes().Count() > 300) throw new AlgoException("CAPTURE_INVALID");
            bool confirmed = data.TryGetProperty("label_confirmed", out var flag) && flag.ValueKind == JsonValueKind.True;
            double scale = Math.Min(1, Math.Min((double)targetWidth / width, (double)targetHeight / height));
            var rebased = strokes.Select(path => (IReadOnlyList<(double X, double Y)>)path.Select(point =>
                (Math.Clamp(.5 + (point.X - .5) * width * scale / targetWidth, 0, 1),
                 Math.Clamp(.5 + (point.Y - .5) * height * scale / targetHeight, 0, 1))).ToList()).ToList();
            return new HwCapture(rebased, width, height, confirmed ? label : "", confirmed,
                width != targetWidth || height != targetHeight);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or
            FormatException or InvalidOperationException or KeyNotFoundException)
        { throw new AlgoException("CAPTURE_INVALID"); }
    }

    private static double Number(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.String => double.Parse(value.GetString()!, System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new AlgoException("CAPTURE_INVALID"),
    };

    private static List<object?> ValidateGeometry(IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes,
        int width, int height)
    {
        if (width is < 80 or > 8000 || height is < 80 or > 8000 || strokes.Count is < 1 or > 256)
            throw new AlgoException("BAD_ARGUMENT");
        var paths = new List<object?>();
        foreach (var stroke in strokes)
        {
            if (stroke.Count is < 1 or > 5000) throw new AlgoException("BAD_ARGUMENT");
            var points = new List<object?>();
            foreach (var (x, y) in stroke)
            {
                if (!double.IsFinite(x) || !double.IsFinite(y) || x < 0 || x > 1 || y < 0 || y > 1)
                    throw new AlgoException("BAD_ARGUMENT");
                points.Add(new object?[] { Math.Round(x, 8, MidpointRounding.ToEven),
                    Math.Round(y, 8, MidpointRounding.ToEven) });
            }
            paths.Add(points);
        }
        return paths;
    }
}
