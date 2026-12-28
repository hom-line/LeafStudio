using System.Buffers.Binary;
using System.Text.Json.Nodes;
using System.Text;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging.Enhance;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static int FakeTesseract(string gates, string[] arguments)
    {
        Directory.CreateDirectory(gates);
        var args = arguments.Skip(2).ToArray();
        string kind = args.Contains("--list-langs") ? "list" :
            Arg(args, "--psm") == "0" ? "osd" : "ocr";
        string language = Arg(args, "-l") ?? "";
        string psm = Arg(args, "--psm") ?? "";
        string size = kind == "ocr" && args.Length > 0 ? FakePngSize(args[0]) : "";
        File.AppendAllText(Path.Combine(gates, "calls.log"), $"{kind}|{language}|{psm}|{Environment.ProcessId}|{size}\n", Encoding.UTF8);
        string marker = Path.Combine(gates, "mark-" + size);
        if (size.Length > 0 && File.Exists(marker))
            File.WriteAllText(Path.Combine(gates, File.ReadAllText(marker)), "received", Encoding.UTF8);
        if (WorkerJob.CurrentLimits() is { } limits)
            File.WriteAllText(Path.Combine(gates, "job-" + Environment.ProcessId + ".txt"),
                $"{limits.Flags}|{limits.Processes}|{limits.MemoryBytes}", Encoding.UTF8);
        File.WriteAllText(Path.Combine(gates, kind + "-entered"), language, Encoding.UTF8);
        if (File.Exists(Path.Combine(gates, "hold-" + kind)))
        {
            var waiting = System.Diagnostics.Stopwatch.StartNew();
            while (!File.Exists(Path.Combine(gates, kind + "-release")))
            {
                if (waiting.Elapsed > TimeSpan.FromSeconds(30)) return 4;
                Thread.Sleep(10);
            }
        }
        if (kind == "list")
        {
            Console.WriteLine("List of available languages in fake tessdata:");
            Console.WriteLine(File.Exists(Path.Combine(gates, "languages.txt"))
                ? File.ReadAllText(Path.Combine(gates, "languages.txt")) : "chi_tra\neng\nosd");
            return 0;
        }
        if (kind == "osd")
        {
            Console.WriteLine(File.Exists(Path.Combine(gates, "osd.txt"))
                ? File.ReadAllText(Path.Combine(gates, "osd.txt")) : "Script: Latin\nScript confidence: 10.0");
            return 0;
        }
        if (args.Length < 2) return 2;
        string tsv = File.Exists(Path.Combine(gates, "response.tsv"))
            ? File.ReadAllText(Path.Combine(gates, "response.tsv"))
            : "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n";
        File.WriteAllText(args[1] + ".tsv", tsv, Encoding.UTF8);
        return 0;
    }

    private static void FakeOcrAnswer(string gates) => File.WriteAllText(Path.Combine(gates, "response.tsv"),
        "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n" +
        "5\t1\t1\t1\t1\t1\t20\t20\t100\t30\t95\trestore\n");

    private static int FakeOcrCalls(string gates) => File.Exists(Path.Combine(gates, "calls.log"))
        ? File.ReadAllLines(Path.Combine(gates, "calls.log")).Count(line => line.StartsWith("ocr|", StringComparison.Ordinal)) : 0;

    private static int FakeOcrCalls(string gates, string size) => File.Exists(Path.Combine(gates, "calls.log"))
        ? File.ReadAllLines(Path.Combine(gates, "calls.log")).Count(line =>
            line.StartsWith("ocr|", StringComparison.Ordinal) && line.EndsWith("|" + size, StringComparison.Ordinal)) : 0;

    private static string FakePngSize(string path)
    {
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[24];
        file.ReadExactly(header);
        return BinaryPrimitives.ReadInt32BigEndian(header[16..20]) + "x" +
            BinaryPrimitives.ReadInt32BigEndian(header[20..24]);
    }

    private static int NativeOcrStagedFiles()
    {
        string root = Path.Combine(DataFolders.Projects(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.GetTempPath()), "ocr");
        return Directory.Exists(root) ? Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length : 0;
    }

    private static void T199TesseractTsv()
    {
        string dir = Path.Combine(_repo, "app", "Shell.Tests", "Samples", "s51b");
        foreach (string name in new[] { "english", "mixed", "table" })
        {
            string tsv = File.ReadAllText(Path.Combine(dir, name + ".tsv"));
            var answers = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, name + ".json")))!;
            foreach (double threshold in new[] { 0.25, 0.45 })
            {
                var expected = answers[threshold.ToString(System.Globalization.CultureInfo.InvariantCulture)]!.AsArray();
                var actual = TesseractTsv.Parse(tsv, threshold);
                Eq(expected.Count, actual.Count, $"{name}/{threshold}: line count");
                for (int i = 0; i < actual.Count; i++)
                {
                    var line = actual[i];
                    var answer = expected[i]!;
                    Eq((string)answer["text"]!, line.Text, $"{name}/{threshold} line {i}: text");
                    var box = answer["box"]!.AsArray();
                    for (int corner = 0; corner < 4; corner++)
                    {
                        Eq((double)box[corner]![0]!, line.X[corner], $"{name}/{threshold} line {i}: x{corner}");
                        Eq((double)box[corner]![1]!, line.Y[corner], $"{name}/{threshold} line {i}: y{corner}");
                    }
                    Eq((string)answer["confidence_bits"]!, Convert.ToHexString(BitConverter.GetBytes(line.Confidence).Reverse().ToArray()).ToLowerInvariant(),
                        $"{name}/{threshold} line {i}: confidence bits");
                }
            }
        }
    }

    private static void T200OcrPng()
    {
        string dir = Path.Combine(_repo, "app", "Shell.Tests", "Samples", "s51b");
        string output = NewDir("ocr-png");
        var pillow = JsonNode.Parse(File.ReadAllText(Path.Combine(S53aRef("t200"), "pillow.json")))!;
        foreach (string name in new[] { "english", "mixed", "table", "rgb_dpi", "rgba", "gray", "gray_alpha", "palette", "bilevel", "gray16" })
        {
            string source = Path.Combine(dir, name + ".png");
            string actual = Path.Combine(output, name + ".png");
            File.WriteAllBytes(actual, PillowOcrPng.Resave(File.ReadAllBytes(source)));
            var original = PngImageFacts(File.ReadAllBytes(source));
            var resaved = PngImageFacts(File.ReadAllBytes(actual));
            Eq((string)pillow[name]!["mode"]!, resaved.Mode, name + " Pillow mode");
            Eq((int)pillow[name]!["size"]![0]!, resaved.Width, name + " Pillow width");
            Eq((int)pillow[name]!["size"]![1]!, resaved.Height, name + " Pillow height");
            True(original.ImageChunks.AsSpan().SequenceEqual(resaved.ImageChunks), name + " decoded pixels and mode unchanged");
            True(!resaved.HasPhysicalResolution, name + " pHYs removed");
        }
    }

    private static (byte[] ImageChunks, bool HasPhysicalResolution, string Mode, int Width, int Height) PngImageFacts(byte[] png)
    {
        using var image = new MemoryStream();
        bool physical = false;
        string mode = "";
        int width = 0, height = 0;
        for (int at = 8; at + 12 <= png.Length;)
        {
            int size = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at, 4)));
            string type = Encoding.ASCII.GetString(png, at + 4, 4);
            if (type == "IHDR")
            {
                width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at + 8, 4)));
                height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at + 12, 4)));
                mode = (png[at + 16], png[at + 17]) switch
                {
                    (8, 2) => "RGB", (8, 6) => "RGBA", (8, 0) => "L", (8, 4) => "LA",
                    (8, 3) => "P", (1, 0) => "1", (16, 0) => "I;16", _ => "unknown",
                };
            }
            if (type == "pHYs") physical = true;
            if (type is "IHDR" or "PLTE" or "tRNS" or "IDAT" or "IEND") image.Write(png, at, size + 12);
            at += size + 12;
            if (type == "IEND") break;
        }
        return (image.ToArray(), physical, mode, width, height);
    }

    private static void T201TesseractRunner()
    {
        string dir = Path.Combine(_repo, "app", "Shell.Tests", "Samples", "s51b");
        string exe = Environment.GetEnvironmentVariable("TESSERACT_CMD")
            ?? @"C:\Program Files\Tesseract-OCR\tesseract.exe";
        var runner = new TesseractRunner(exe, NewDir("ocr-runner"));
        True(runner.ListLanguages().Contains("eng"), "Tesseract lists eng");
        byte[] png = PillowOcrPng.Resave(File.ReadAllBytes(Path.Combine(dir, "english.png")));
        string expected = File.ReadAllText(Path.Combine(dir, "english.tsv"));
        Eq(expected.Replace("\r\n", "\n", StringComparison.Ordinal),
            runner.Recognize(png, "eng", 3).Replace("\r\n", "\n", StringComparison.Ordinal),
            "real Tesseract TSV rows from isolated Job Object");
    }

    private static void T202NativeOcrParity()
    {
        string dir = Path.Combine(_repo, "app", "Shell.Tests", "Samples", "s51b");
        string exe = Environment.GetEnvironmentVariable("TESSERACT_CMD")
            ?? @"C:\Program Files\Tesseract-OCR\tesseract.exe";
        using var host = new PythonService(null, NewDir("native-ocr-host"));
        var ocr = new AlgoOps(host);
        string answerFile = Path.Combine(TkRefS51b(), "answers.json");
        var reference = JsonNode.Parse(File.ReadAllText(answerFile))!;
        foreach (string name in new[] { "english", "mixed", "table", "rotated" })
        {
            var expected = reference[name]!;
            var actual = ocr.Ocr(File.ReadAllBytes(Path.Combine(dir, name + ".png")),
                name == "mixed" ? "chi_tra+eng" : "eng", layout: name == "table" ? "column" : null,
                tesseractPath: exe);
            Eq((int)expected["width"]!, actual.Width, name + " width");
            Eq((int)expected["height"]!, actual.Height, name + " height");
            var lines = expected["lines"]!.AsArray();
            Eq(lines.Count, actual.Lines.Count, name + " line count");
            for (int i = 0; i < lines.Count; i++) SameLine(lines[i]!, actual.Lines[i], $"{name} line {i}");
        }
        foreach (var (name, source, preset) in new[]
        {
            ("region_english", "english", "英文 English"),
            ("region_mixed", "mixed", "繁體中文＋英文"),
            ("region_auto", "mixed", "自動分析文字系統（實驗／Tesseract）"),
        })
        {
            var expected = reference[name]!;
            var actual = ocr.OcrRegionLines(File.ReadAllBytes(Path.Combine(dir, source + ".png")),
                (0.5, 0.5, 0.95, 0.95), preset, tesseractPath: exe);
            Eq((string)expected["text"]!, actual.Text, name + " text");
            Eq((string)expected["languages"]!, actual.Languages, name + " languages");
            var expectedLines = expected["lines"]!.AsArray();
            Eq(expectedLines.Count, actual.Lines.Count, name + " line count");
            var crop = expected["crop"]!.AsArray();
            var image = expected["image"]!.AsArray();
            for (int i = 0; i < expectedLines.Count; i++)
            {
                var line = expectedLines[i]!;
                Eq((string)line["text"]!, actual.Lines[i].Text, $"{name} line {i} text");
                SameBits((double)line["confidence"]!, actual.Lines[i].Confidence, $"{name} line {i} confidence");
                var box = line["box"]!.AsArray();
                for (int c = 0; c < 4; c++)
                {
                    double x = ((double)crop[0]! + (double)box[c]![0]!) / (double)image[0]!;
                    double y = ((double)crop[1]! + (double)box[c]![1]!) / (double)image[1]!;
                    SameBits(x, actual.Lines[i].Corners![c].X, $"{name} line {i} x{c}");
                    SameBits(y, actual.Lines[i].Corners![c].Y, $"{name} line {i} y{c}");
                }
            }
        }
        var small = Throws<AlgoException>(() => ocr.OcrRegionLines(
            File.ReadAllBytes(Path.Combine(dir, "english.png")), (0.5, 0.5, 0.001, 0.001), "英文 English",
            tesseractPath: exe), "small region");
        Eq((string)reference["region_small"]!["code"]!, small.Code, "small region code");
        Eq(0, host.SentCommands.Count, "OCR and region never send Python service commands");
    }

    private static void SameLine(JsonNode expected, OcrLine actual, string what)
    {
        Eq((string)expected["text"]!, actual.Text, what + " text");
        SameBits((double)expected["confidence"]!, actual.Confidence, what + " confidence");
        var box = expected["box"]!.AsArray();
        for (int c = 0; c < 4; c++)
        {
            Eq((double)box[c]![0]!, actual.X[c], what + $" x{c}");
            Eq((double)box[c]![1]!, actual.Y[c], what + $" y{c}");
        }
    }

    private static void SameBits(double expected, double actual, string what) =>
        Eq(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(actual), what + " bits");

    /// <summary>S5.1t (T6 A): the Tk program's OCR answers on the s51b samples (frozen in tests/reference/s51b).</summary>
    private static string TkRefS51b() => TkRef("s51b", root => RunReferencePython("--ocr-answers", Path.Combine(root, "answers.json")));

    private static void RunReferencePython(params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("LEAF_TEST_PYTHON") ?? Python())
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        start.ArgumentList.Add(Path.Combine(_repo, "tools", "s51b_reference.py"));
        foreach (string arg in args) start.ArgumentList.Add(arg);
        if (TkLive) start.Environment["LEAF_TK_ROOT"] = TkRoot();   // --compare-png needs no Tk code
        start.Environment["APPDATA"] = Path.Combine(_repo, "tmp", "appdata");
        start.Environment["LOCALAPPDATA"] = Path.Combine(_repo, "tmp", "localappdata");
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        start.Environment["TESSERACT_CMD"] = Environment.GetEnvironmentVariable("TESSERACT_CMD")
            ?? @"C:\Program Files\Tesseract-OCR\tesseract.exe";
        using var process = System.Diagnostics.Process.Start(start)!;
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Eq(0, process.ExitCode, string.Join(" ", args) + ": " + stderr);
    }
}
