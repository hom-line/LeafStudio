using System.Buffers.Binary;
using System.Text.RegularExpressions;
using DuplexScanPDF.Imaging.Enhance;

namespace DuplexScanPDF.Dsp;

/// <summary>The C# equivalent of algo_ops.ocr and ink_ops.ocr_region.</summary>
internal sealed class NativeOcr(string executable, string? workBase = null)
{
    private readonly TesseractRunner _runner = new(executable, workBase);
    private static readonly Regex LanguagesPattern = new(@"\A[A-Za-z_]{2,16}(\+[A-Za-z_]{2,16}){0,7}\z", RegexOptions.CultureInvariant);

    internal OcrResult Recognize(byte[] png, string languages = AlgoOps.DefaultLanguages, string? layout = null,
        TimeSpan? timeout = null, CancellationToken beforeRun = default)
    {
        if (png is null || !LanguagesPattern.IsMatch(languages) || layout is not (null or "auto" or "column"))
            throw new AlgoException("BAD_ARGUMENT");
        if (png.LongLength > AlgoOps.InputLimit) throw new AlgoException("INPUT_BUDGET");
        CheckLanguages(languages);
        beforeRun.ThrowIfCancellationRequested();
        try
        {
            var image = PillowOcrPng.Resave(png);
            (int width, int height) = Size(image);
            string tsv = _runner.Recognize(image, languages, layout == "column" ? 4 : 3, timeout);
            return new OcrResult(width, height, TesseractTsv.Parse(tsv));
        }
        catch (OperationCanceledException) { throw; }
        catch (AlgoException) { throw; }
        catch (ImagePixelLimitException) { throw new AlgoException("IMAGE_PIXEL_LIMIT"); }
        catch (Exception) { throw new AlgoException("OCR_FAILED"); }
    }

    internal RegionOcrReply RecognizeRegion(byte[] png, (double X, double Y, double W, double H) box, string preset,
        TimeSpan? timeout = null, CancellationToken beforeRun = default)
    {
        if (png is null || png.LongLength > AlgoOps.InputLimit) throw new AlgoException("BAD_ARGUMENT");
        if (!double.IsFinite(box.X) || !double.IsFinite(box.Y) || !double.IsFinite(box.W) || !double.IsFinite(box.H) ||
            OcrSettings.Find(preset) is not { } selected) throw new AlgoException("BAD_ARGUMENT");
        if (selected.Backend == "rapid") throw new AlgoException("OCR_UNAVAILABLE");
        try
        {
            (int imageWidth, int imageHeight) = Size(png);
            var crop = PillowOcrCrop.Crop(png, box);
            if (crop.Width < 5 || crop.Height < 5) throw new AlgoException("REGION_TOO_SMALL");
            string languages = selected.Backend == "auto" ? ChooseLanguage(crop.Png) : selected.Languages!;
            CheckLanguages(languages);
            beforeRun.ThrowIfCancellationRequested();
            var lines = TesseractTsv.Parse(_runner.Recognize(crop.Png, languages, 3, timeout), 0.25);
            var placed = lines.Select(line => new RegionOcrLine(line.Text, line.Confidence,
                Enumerable.Range(0, 4).Select(i => ((crop.Left + line.X[i]) / imageWidth, (crop.Top + line.Y[i]) / imageHeight)).ToArray())).ToArray();
            return new RegionOcrReply(string.Join(" ", lines.Select(line => line.Text)), languages, placed);
        }
        catch (OperationCanceledException) { throw; }
        catch (AlgoException) { throw; }
        catch (ImagePixelLimitException) { throw new AlgoException("IMAGE_PIXEL_LIMIT"); }
        catch (Exception) { throw new AlgoException("OCR_FAILED"); }
    }

    private void CheckLanguages(string languages)
    {
        var installed = _runner.ListLanguages();
        if (OcrSettings.MissingLanguages(languages, installed).Count > 0)
            throw new AlgoException("OCR_LANGUAGE_MISSING");
    }

    private string ChooseLanguage(byte[] png)
    {
        var installed = _runner.ListLanguages();
        string raw = _runner.DetectScript(png).ToLowerInvariant();
        string script = Regex.Match(raw, @"script:\s*([a-z_]+)").Groups[1].Value;
        string confidenceText = Regex.Match(raw, @"script confidence:\s*([0-9.]+)").Groups[1].Value;
        double confidence = double.TryParse(confidenceText, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double parsed) ? parsed : 0;
        if (confidence < 7) script = "unknown";
        string wanted = script switch
        {
            "han" or "hant" => "chi_tra+eng", "hans" => "chi_sim+eng", "japanese" => "jpn+eng",
            "hangul" or "korean" => "kor+eng", "latin" => "eng", "cyrillic" => "rus+eng",
            "arabic" => "ara+eng", "thai" => "tha+eng", _ => "chi_tra+eng",
        };
        var selected = wanted.Split('+').Where(installed.Contains).ToArray();
        if (selected.Length == 0) selected = new[] { "eng", "chi_tra", "jpn" }.Where(installed.Contains).Take(1).ToArray();
        if (selected.Length == 0) throw new AlgoException("OCR_FAILED");
        return string.Join('+', selected);
    }

    private static (int Width, int Height) Size(byte[] png)
    {
        if (png.Length < 33 || !png.AsSpan().StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]))
            throw new InvalidDataException("PNG header");
        int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
        int height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
        if (width <= 0 || height <= 0) throw new InvalidDataException("PNG size");
        if ((long)width * height > 100_000_000) throw new ImagePixelLimitException();
        return (width, height);
    }
}
