using System.Text.Json.Nodes;
using DuplexScanPDF.Imaging.Enhance;
using DuplexScanPDF.Imaging.Tiff;

namespace DuplexScanPDF.Dsp;

/// <summary>One recognised text line: the four corners (pixels of the picture sent), as ocr_multilang's blocks.</summary>
public sealed record OcrLine(string Text, IReadOnlyList<double> X, IReadOnlyList<double> Y, double Confidence);
public sealed record OcrResult(int Width, int Height, IReadOnlyList<OcrLine> Lines);

/// <summary>S4.8b2: one line of a region OCR reply; <see cref="Corners"/> are page fractions of the picture sent
/// (top-left, top-right, bottom-right, bottom-left), or null when the service gave no usable box.</summary>
public sealed record RegionOcrLine(string Text, double Confidence, IReadOnlyList<(double X, double Y)>? Corners);

/// <summary>S4.8b2: a region OCR reply: the joined text, the Tesseract languages used, and the lines.</summary>
public sealed record RegionOcrReply(string Text, string Languages, IReadOnlyList<RegionOcrLine> Lines)
{
    /// <summary>Reads the service's reply. Boxes are crop pixels; with the crop offset and the picture size they become
    /// page fractions. Non-finite or empty boxes, or a reply without <c>crop</c>/<c>image</c> (an older service), give
    /// <c>Corners == null</c>.</summary>
    public static RegionOcrReply Parse(JsonObject r)
    {
        double[]? crop = Numbers(r["crop"] as JsonArray, 4), size = Numbers(r["image"] as JsonArray, 2);
        bool placeable = crop is not null && size is not null && size[0] > 0 && size[1] > 0;
        var lines = new List<RegionOcrLine>();
        foreach (var node in r["lines"] as JsonArray ?? [])
        {
            IReadOnlyList<(double X, double Y)>? corners = null;
            if (placeable && node?["box"] is JsonArray box && box.Count == 4)
            {
                var pts = new List<(double X, double Y)>(4);
                foreach (var p in box)
                {
                    if (Numbers(p as JsonArray, 2) is not { } xy) { pts.Clear(); break; }
                    pts.Add(((crop![0] + xy[0]) / size![0], (crop[1] + xy[1]) / size[1]));
                }
                if (pts.Count == 4 && pts.Max(p => p.X) > pts.Min(p => p.X) && pts.Max(p => p.Y) > pts.Min(p => p.Y)) corners = pts;
            }
            lines.Add(new RegionOcrLine((string?)node?["text"] ?? "", (double?)node?["confidence"] ?? 0, corners));
        }
        return new RegionOcrReply((string?)r["text"] ?? "", (string?)r["languages"] ?? "", lines);
    }

    private static double[]? Numbers(JsonArray? a, int count)
    {
        if (a is null || a.Count != count) return null;
        var v = new double[count];
        for (int i = 0; i < count; i++)
        {
            if (a[i] is not JsonValue j || !j.TryGetValue(out double d) || !double.IsFinite(d)) return null;
            v[i] = d;
        }
        return v;
    }
}

/// <summary>A picture the service decoded (image-load): raw pixels as displayed (EXIF orientation applied),
/// <paramref name="Kind"/> "bgr" or "bgra" (the engine's pdf-build item kinds), and the facts export_plan.image_page_info
/// gives: stored size, orientation, page size in points, and whether the Tk export would place the file as is.</summary>
public sealed record LoadedImage(string Kind, byte[] Pixels, int Width, int Height, int Orientation,
    int StoredWidth, int StoredHeight, double PageWidth, double PageHeight, bool Jpeg);

/// <summary>S4.1 (S4_1_COLLECTION_SPEC 3.2; D67, D68): the algorithm service's file commands, typed.
/// Inputs are copied into the running service's work folder under a random name (the user's file is only read),
/// outputs are read back from there, and everything put there is removed afterwards.
/// Errors are <see cref="AlgoException"/> codes: OCR_UNAVAILABLE, OCR_LANGUAGE_MISSING, OCR_FAILED,
/// IMAGE_DATA_INVALID, IMAGE_PIXEL_LIMIT, ALGO_DEPENDENCY_MISSING, ALGO_NOT_INSTALLED, WORKER_TIMEOUT, ...</summary>
public sealed class AlgoOps(AlgoHost host)
{
    public const string DefaultLanguages = "chi_tra+eng";
    public const long InputLimit = 512L * 1024 * 1024;
    public static readonly IReadOnlyList<string> Levels = ["light", "standard", "high"];
    private readonly object _lock = new();
    private static readonly object OcrGate = new();

    /// <summary>Tesseract on a PNG; lines with a confidence of at least 0.45, top to bottom.</summary>
    /// <remarks>S4.8b spec 2.2: <paramref name="beforeSend"/> drops a request that is still waiting (for this instance
    /// or for the shared service); see <see cref="AlgoHost.Call(string, JsonObject?, TimeSpan?, CancellationToken)"/>.
    /// The picture copied into the work folder is removed either way.</remarks>
    /// <param name="layout">null or <c>"auto"</c>: Tesseract psm 3, the Tk page layout. <c>"column"</c>: psm 4, for
    /// ③'s page OCR only (S4.8b2, user decision 2026-11-24: psm 3 drops whole lines inside ruled tables).</param>
    public OcrResult Ocr(byte[] png, string languages = DefaultLanguages, TimeSpan? timeout = null, CancellationToken beforeSend = default,
        string? layout = null, string? tesseractPath = null)
    {
        lock (_lock)
        {
            return host.Exclusive(() =>
            {
                lock (OcrGate)
                {
                    beforeSend.ThrowIfCancellationRequested();
                    return new NativeOcr(ResolveTesseract(tesseractPath)).Recognize(png, languages, layout, timeout, beforeSend);
                }
            }, beforeSend);
        }
    }

    /// <summary>S4.14b: 「局部 OCR 辨識…」 (annotation_editor._annot_region_ocr): the service crops <paramref name="box"/>
    /// (centre x, y and width, height as page fractions, the marquee) out of <paramref name="pagePng"/> (the page picture:
    /// the source at most 2600 px on its long side with the page rotation, as _annot_source_image + transform_pil) and
    /// reads it with the S4.13b OCR <paramref name="preset"/> (an ocr_multilang.LANGUAGE_PRESETS name), min_conf 0.25.
    /// The lines' text joined by spaces and the Tesseract languages used. REGION_TOO_SMALL under 5 px.</summary>
    public (string Text, string Languages) OcrRegion(byte[] pagePng, (double X, double Y, double W, double H) box, string preset,
        TimeSpan? timeout = null, string? tesseractPath = null)
    {
        var r = OcrRegionLines(pagePng, box, preset, timeout, tesseractPath: tesseractPath);
        return (r.Text, r.Languages);
    }

    /// <summary>S4.8b2 (S4_8B2_SPEC 2.2, D247 A): <see cref="OcrRegion"/> with every line's corners as page fractions
    /// (of <paramref name="pagePng"/>), so ③ can align new text to what was read. A line without a usable box has
    /// <c>Corners == null</c> (keep the marquee). <paramref name="beforeSend"/> as in <see cref="Ocr"/>: a request
    /// cancelled while it waits sends nothing; once sent it runs to its reply or timeout.</summary>
    public RegionOcrReply OcrRegionLines(byte[] pagePng, (double X, double Y, double W, double H) box, string preset,
        TimeSpan? timeout = null, CancellationToken beforeSend = default, string? tesseractPath = null)
    {
        lock (_lock)
        {
            return host.Exclusive(() =>
            {
                lock (OcrGate)
                {
                    beforeSend.ThrowIfCancellationRequested();
                    return new NativeOcr(ResolveTesseract(tesseractPath)).RecognizeRegion(pagePng, box, preset, timeout, beforeSend);
                }
            }, beforeSend);
        }
    }

    private static string ResolveTesseract(string? explicitPath)
    {
        string candidate = explicitPath ?? Environment.GetEnvironmentVariable("TESSERACT_CMD") ?? "";
        string appData = Environment.GetEnvironmentVariable("APPDATA") ?? "";
        string dataDir = DataFolders.Roaming(appData);
        string? exe = OcrSettings.LocateTesseract(candidate, dataDir,
            Environment.GetEnvironmentVariable, _ => null);
        return exe ?? throw new AlgoException("OCR_UNAVAILABLE");
    }

    /// <summary>S4.14b: the formula dialog's 「自動辨識」 with the 舊版 OCR engine (D186: the AI model is not installed):
    /// <paramref name="strokes"/> are the selected ink objects as Tk Annotation fields (FormulaOps.TkInk), the answer
    /// the dialog's guess ("" = none) and whether a fraction structure was found. The dialog still puts the guess
    /// through FormulaOps.Review and asks before replacing anything.</summary>
    public (string Guess, bool Detected) FormulaPropose(IEnumerable<JsonObject> strokes, TimeSpan? timeout = null,
        string? tesseractPath = null)
    {
        lock (_lock)
        {
            return host.Exclusive(() =>
            {
                lock (OcrGate)
                {
                    var ink = FormulaInkInput.Parse(strokes);
                    if (tesseractPath is not null && !File.Exists(tesseractPath))
                        throw new AlgoException("OCR_UNAVAILABLE");
                    string executable = ResolveTesseract(tesseractPath);
                    try { return new NativeFormula(executable).Propose(ink, timeout); }
                    catch (AlgoException) { throw; }
                    catch (ArgumentException) { throw new AlgoException("BAD_ARGUMENT"); }
                    catch (Exception) { throw new AlgoException("OCR_FAILED"); }
                }
            }, CancellationToken.None);
        }
    }

    /// <summary>The export's image enhancement on a picture file (EXIF orientation applied): the JPEG
    /// export_quality.enhance_source_image makes for a page of <paramref name="widthPt"/> x <paramref name="heightPt"/> points.</summary>
    public byte[] Enhance(string sourcePath, double widthPt, double heightPt, string level, TimeSpan? timeout = null)
    {
        lock (_lock)
        {
            ValidateEnhanceArguments(widthPt, heightPt, level);
            var file = LocalImageFile(sourcePath);
            try { return PillowEnhancePipeline.Run(PillowImageReader.Read(file.FullName), widthPt, heightPt, level); }
            catch (ImagePixelLimitException) { throw new AlgoException("IMAGE_PIXEL_LIMIT"); }
            catch (Exception ex) when (ex is not AlgoException) { throw new AlgoException("IMAGE_DATA_INVALID"); }
        }
    }

    /// <summary>As <see cref="Enhance(string, double, double, string, TimeSpan?)"/> for a picture in memory (a rendered PDF page as PNG).</summary>
    public byte[] Enhance(byte[] png, double widthPt, double heightPt, string level, TimeSpan? timeout = null)
    {
        lock (_lock)
        {
            ValidateEnhanceArguments(widthPt, heightPt, level);
            if (png is null) throw new AlgoException("BAD_ARGUMENT");
            if (png.LongLength > InputLimit) throw new AlgoException("INPUT_BUDGET");
            try { return PillowEnhancePipeline.Run(PillowImageReader.Decode(png), widthPt, heightPt, level); }
            catch (ImagePixelLimitException) { throw new AlgoException("IMAGE_PIXEL_LIMIT"); }
            catch (Exception ex) when (ex is not AlgoException) { throw new AlgoException("IMAGE_DATA_INVALID"); }
        }
    }

    private static void ValidateEnhanceArguments(double widthPt, double heightPt, string level)
    {
        if (!Levels.Contains(level) || !double.IsFinite(widthPt) || !double.IsFinite(heightPt) ||
            widthPt < 1 || widthPt > 14400 || heightPt < 1 || heightPt > 14400)
            throw new AlgoException("BAD_ARGUMENT");
    }

    private static FileInfo LocalImageFile(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) throw new AlgoException("BAD_ARGUMENT");
        FileInfo file;
        try { file = new FileInfo(Path.GetFullPath(sourcePath)); }
        catch (Exception) { throw new AlgoException("BAD_ARGUMENT"); }
        if (!file.Exists) throw new AlgoException("SOURCE_NOT_FOUND");
        try { if (file.Length > InputLimit) throw new AlgoException("INPUT_BUDGET"); }
        catch (AlgoException) { throw; }
        catch (Exception) { throw new AlgoException("IMAGE_DATA_INVALID"); }
        return file;
    }

    /// <summary>Decodes the first frame of a picture as the Tk export's image page.</summary>
    public LoadedImage ImageLoad(string sourcePath, TimeSpan? timeout = null)
    {
        lock (_lock)
        {
            var file = LocalImageFile(sourcePath);
            try
            {
                var image = PillowPageReader.Load(file.FullName);
                return new LoadedImage(image.Kind, image.Pixels, image.Width, image.Height, image.Orientation,
                    image.StoredWidth, image.StoredHeight, image.PageWidth, image.PageHeight, image.Jpeg);
            }
            catch (ImagePixelLimitException) { throw new AlgoException("IMAGE_PIXEL_LIMIT"); }
            catch (Exception ex) when (ex is not AlgoException) { throw new AlgoException("IMAGE_DATA_INVALID"); }
        }
    }

    // ------------------------------------------------------------------ the work folder
    private string Root()
    {
        return host.EnsureWorkRoot();
    }

    private static string NewName(string extension) => "f-" + Guid.NewGuid().ToString("N") + extension;

    private string Put(byte[] data, string extension, List<string> made)
    {
        string name = NewName(extension);
        made.Add(name);
        using var f = new FileStream(Path.Combine(Root(), name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        f.Write(data);
        return name;
    }

    private string Copy(string sourcePath, List<string> made)
    {
        var info = new FileInfo(Path.GetFullPath(sourcePath));
        if (!info.Exists) throw new AlgoException("SOURCE_NOT_FOUND");
        if (info.Length > InputLimit) throw new AlgoException("INPUT_BUDGET");
        string ext = info.Extension.ToLowerInvariant();
        if (ext.Length is < 2 or > 6 || !ext.Skip(1).All(char.IsAsciiLetterOrDigit)) ext = ".bin";
        string name = NewName(ext);
        made.Add(name);
        using var src = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var dst = new FileStream(Path.Combine(Root(), name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        src.CopyTo(dst, 1024 * 1024);
        return name;
    }

    /// <summary>Reads an output back; its size and SHA-256 must be what the service reported.</summary>
    private byte[] Take(string name, JsonObject reply)
    {
        string path = host.WorkFile(name);
        byte[] data = File.ReadAllBytes(path);
        string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
        if (data.LongLength != ((long?)reply["size"] ?? -1) || !string.Equals(sha, (string?)reply["sha256"], StringComparison.OrdinalIgnoreCase))
            throw new AlgoException("OUTPUT_CHANGED");
        return data;
    }

    private void Remove(List<string> names)
    {
        if (host.SessionRoot is not { } root) return;
        foreach (string name in names)
        {
            try { File.Delete(Path.Combine(root, name)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
