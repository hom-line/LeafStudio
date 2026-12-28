using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.14b T123: the recognition commands against the Tk version (spec `_handoff/S4_14_SMART_INK_SPEC_zh_TW.md`
/// 2.2 and 4; D183, D184, D190-D192). Written by Claude with the service side (algo/handwriting_ops.py, algo/ink_ops.py,
/// AlgoHost's handwriting profile, HandwritingOps, AlgoOps.OcrRegion / FormulaPropose); the implementing branch does
/// not change this file. The Tk answers come from tools/s414b_reference.py: the real Tk handwriting board in a hidden
/// window, Tk's handfont / capture / formula / OCR functions, run with APPDATA, LOCALAPPDATA, TEMP and TMP inside its own
/// throw-away folder (it refuses otherwise). The services here get their own throw-away user-data folder, so nothing
/// touches the user's real %APPDATA%\DuplexScanPDF.</summary>
internal static partial class Program
{
    private static JsonObject? _ref414b;
    private static string _dir414b = "";

    /// <summary>tools/s414b_reference.py's answers (made once per run; about 30 s).</summary>
    private static JsonObject Ref414b()
    {
        if (_ref414b is not null) return _ref414b;
        string root = TkRef("s414b", root =>
        {
        string a = Path.Combine(root, "env", "appdata"), l = Path.Combine(root, "env", "local"), t = Path.Combine(root, "env", "temp");
        foreach (string d in new[] { a, l, t }) Directory.CreateDirectory(d);
        var psi = new ProcessStartInfo(Python()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = TkRoot() };
        foreach (string arg in Py413b([Path.Combine(TkRoot(), "tools", "s414b_reference.py"), root])) psi.ArgumentList.Add(arg);
        Isolate413b(psi);
        psi.Environment["APPDATA"] = a;
        psi.Environment["LOCALAPPDATA"] = l;
        psi.Environment["TEMP"] = t;
        psi.Environment["TMP"] = t;
        psi.Environment["DS_REAL_APPDATA"] = a;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        string err = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(600_000)) { p.Kill(true); throw new TimeoutException("s414b_reference.py"); }
        True(p.ExitCode == 0, "tools/s414b_reference.py made the reference: " + (stdout.Result + err).Trim());
        });
        string a = Path.Combine(root, "env", "appdata");
        _dir414b = root;
        _ref414b = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "reference.json"), Encoding.UTF8))!.AsObject();
        string data = (string)_ref414b["data_dir"]!;
        True(Path.GetFullPath(data).StartsWith(Path.GetFullPath(a), StringComparison.OrdinalIgnoreCase), "the reference's Tk data folder is inside its APPDATA: " + data);
        return _ref414b;
    }

    private static List<IReadOnlyList<(double X, double Y)>> BoardInk(JsonNode? strokes) =>
        (strokes as JsonArray ?? []).Select(s => (IReadOnlyList<(double, double)>)(s as JsonArray ?? [])
            .Select(p => ((double)p![0]!, (double)p[1]!)).ToList()).ToList();

    private static HwOptions Options414b(JsonNode? o) => new(
        (string)o!["Mode"]!, (string)o["Scope"]!, (bool)o["Memory"]!, (bool)o["V799"]!, (bool)o["V7910"]!, (bool)o["Gs01"]!,
        (bool)o["Imitated"]!, (bool)o["Steady"]!, (bool)o["Guides"]!);

    /// <summary>The service's recognition equals the Tk board's: the list lines (Chinese and English), the candidate
    /// values, the status line (Chinese and English) and whether a line analysis was kept.</summary>
    private static void SameRecognition(JsonNode tk, HwRecognition got, string what)
    {
        var values = (tk["values"] as JsonArray)!.Select(v => (string)v!).ToList();
        Eq(string.Join("|", values), string.Join("|", got.Candidates.Where(c => c.Text.Length > 0).Select(c => c.Text)), what + ": candidates");
        Eq(string.Join("\n", (tk["display"] as JsonArray)!.Select(v => (string)v!)), string.Join("\n", got.Candidates.Select(c => c.Display)), what + ": list lines");
        Eq(string.Join("\n", (tk["display_en"] as JsonArray)!.Select(v => (string)v!)), string.Join("\n", got.Candidates.Select(c => c.DisplayEn)), what + ": English list lines");
        Eq((string)tk["status"]!, got.Status, what + ": status line");
        Eq((string)tk["status_en"]!, got.StatusEn, what + ": English status line");
        Eq((bool)tk["line_analysis"]!, got.LineToken is not null, what + ": line analysis kept");
    }

    private static PythonService HandwritingHost(string userData) =>
        new(FakeAlgoCommand(), NewDir("hw-session"),
            TimeSpan.FromSeconds(60), profile: AlgoHost.HandwritingProfile, userData: userData);

    /// <summary>T123 (spec 4): the handwriting service's five commands and the two Tesseract commands give the Tk answers
    /// on the same synthetic ink and pictures; the memory is written only in the user-data folder the shell names;
    /// paths cannot leave the work folder; each service refuses the other's commands before sending.</summary>
    private static void T123RecognitionService()
    {
        var reference = Ref414b();
        var board = (reference["board"] as JsonArray)!;
        int bw = (int)board[0]!, bh = (int)board[1]!;
        Eq($"{HandwritingOps.BoardWidth}x{HandwritingOps.BoardHeight}", $"{bw}x{bh}", "board size = the Tk board's canvas");

        string userData = NewDir("hw-user");
        using var host = HandwritingHost(userData);
        var hw = new HandwritingOps(host);
        Eq(AlgoHost.HandwritingCommands.Count, host.Allowed.Count, "the handwriting host sends its own list");
        Eq("IPC_COMMAND_REFUSED", Code(() => host.Call("ocr", [])), "the handwriting host refuses ocr before sending");
        True(!host.SentCommands.Contains("ocr"), "ocr was never sent");
        True(hw.Warm(), "the author template bank loads (warm-up)");
        True(host.Handshake is null, "warm-up did not start a Python process");
        Eq(0, host.SentCommands.Count, "warm-up sent no Python commands");

        // ---- recognitions (same order as the reference: the memory is still empty)
        var sw = Stopwatch.StartNew();
        int n = 0;
        foreach (var c in (reference["recognize"] as JsonArray)!)
        {
            string name = (string)c!["name"]!;
            var got = hw.Recognize(BoardInk(c["strokes"]), bw, bh, Options414b(c["options"]));
            SameRecognition(c, got, name);
            n++;
        }
        Measurements["t123_recognitions"] = n;
        Measurements["t123_recognize_mean_s"] = Math.Round(sw.Elapsed.TotalSeconds / Math.Max(1, n), 2);

        // ---- memory: a glyph, then the same ink again; a phrase recognised as a line, remembered with its characters
        var mem = reference["memory"]!;
        var glyph = mem["glyph"]!;
        var gInk = BoardInk(glyph["strokes"]);
        Eq((bool)glyph["saved"]!, hw.RememberGlyph(gInk, (string)glyph["label"]!), "glyph remembered");
        SameRecognition(glyph["after"]!, hw.Recognize(gInk, bw, bh, Options414b(glyph["after"]!["options"])), "after remembering Z");
        Eq((int)glyph["count"]!, hw.Status().Glyphs, "one glyph sample");
        var phrase = mem["phrase"]!;
        var pInk = BoardInk(phrase["strokes"]);
        var line = hw.Recognize(pInk, bw, bh, Options414b(phrase["line"]!["options"]));
        SameRecognition(phrase["line"]!, line, "phrase line");
        var (saved, learned) = hw.RememberPhrase((string)phrase["text"]!, line.LineToken, pInk, bw, bh);
        Eq((bool)phrase["saved"]!, saved, "phrase saved");
        Eq((string)phrase["learned"]!, string.Concat(learned.Order()), "characters learned from the confirmed line");
        Eq(string.Join("|", (phrase["predict"] as JsonArray)!.Select(v => (string)v!)), string.Join("|", hw.Predict("你")), "phrase prediction");
        var files = Directory.GetFiles(Path.Combine(userData, DataFolders.Name)).Select(Path.GetFileName).Order().ToList();
        Eq("glyphsense_confirmed_templates.json,glyphsense_phrases_v797.sqlite3,glyphsense_v79.sqlite3", string.Join(",", files),
            "the Tk memory files, in <user data>\\Leaf Studio only (S6.20; was DuplexScanPDF)");
        Eq(DataFolders.Name, string.Join(",", Directory.GetFileSystemEntries(userData).Select(Path.GetFileName)), "nothing else in the user-data folder");
        True(host.SessionRoot is null || Directory.GetFileSystemEntries(host.SessionRoot).Length == 0, "no work folder, or it is left empty");

        // ---- 以我的標準字體插入
        foreach (var f in (reference["font"] as JsonArray)!)
        {
            var page = (f!["page"] as JsonArray)!;
            var got = hw.Font((string)f["text"]!, (int)f["size"]!, (double)page[0]!, (double)page[1]!);
            string what = "handfont " + (string)f["text"]!;
            Eq((string)f["missing"]!, got.Missing, what + ": missing");
            var tkStrokes = (f["strokes"] as JsonArray)!;
            Eq(tkStrokes.Count, got.Strokes.Count, what + ": strokes");
            for (int i = 0; i < tkStrokes.Count; i++)
            {
                var s = tkStrokes[i]!;
                var g = got.Strokes[i];
                True(Math.Abs((double)s["x"]! - g.X) < 1e-12 && Math.Abs((double)s["y"]! - g.Y) < 1e-12
                     && Math.Abs((double)s["w"]! - g.W) < 1e-12 && Math.Abs((double)s["h"]! - g.H) < 1e-12, what + ": box " + i);
                var pts = (s["points"] as JsonArray)!;
                Eq(pts.Count, g.Points.Count, what + ": points " + i);
                for (int k = 0; k < pts.Count; k++)
                    True(Math.Abs((double)pts[k]![0]! - g.Points[k].X) < 1e-12 && Math.Abs((double)pts[k]![1]! - g.Points[k].Y) < 1e-12, what + ": point");
            }
        }

        // ---- test ink export / import
        var cap = reference["capture"]!;
        string capDir = NewDir("hw-capture");
        string capFile = Path.Combine(capDir, "ink.json");
        hw.ExportCapture(BoardInk(cap["strokes"]), bw, bh, (string)cap["label"]!, (bool)cap["confirmed"]!, capFile);
        var json = JsonNode.Parse(File.ReadAllText(capFile, Encoding.UTF8))!.AsObject();
        json.Remove("captured_at_utc");
        Eq(cap["json"]!.ToJsonString(), json.ToJsonString(), "capture JSON = glyphsense_capture_v793's (time stamp left out)");
        var imported = hw.ImportCapture(capFile, 380, 245);
        Eq("760x245|A|True|True", $"{imported.CanvasWidth}x{imported.CanvasHeight}|{imported.Label}|{imported.LabelConfirmed}|{imported.Rebased}", "capture import");
        var tkImport = BoardInk(cap["import_380"]);
        Eq(tkImport.Count, imported.Strokes.Count, "rebased strokes");
        for (int i = 0; i < tkImport.Count; i++)
            for (int k = 0; k < tkImport[i].Count; k++)
                True(Math.Abs(tkImport[i][k].X - imported.Strokes[i][k].X) < 1e-12 && Math.Abs(tkImport[i][k].Y - imported.Strokes[i][k].Y) < 1e-12, "rebase_strokes");
        File.WriteAllText(Path.Combine(capDir, "bad.json"), "{\"schema\": \"x\"}");
        Eq("CAPTURE_INVALID", Code(() => hw.ImportCapture(Path.Combine(capDir, "bad.json"))), "a file that is not test ink");
        Eq("BAD_ARGUMENT", Code(() => hw.RememberGlyph([[(2.0, 0.0)]], "x")), "ink outside the board");
        True(host.SessionRoot is null || Directory.GetFileSystemEntries(host.SessionRoot).Length == 0, "no work folder, or it is left empty after the files");

        // ---- the first service: region OCR and formula proposal (Tesseract)
        using var first = new PythonService(FakeAlgoCommand(), NewDir("hw-first"), processes: AlgoHost.ProcessesWithOcr);
        var ops = new AlgoOps(first);
        Eq("IPC_COMMAND_REFUSED", Code(() => first.Call("handwriting", [])), "the first service refuses handwriting before sending");
        if (!(bool)reference["tesseract"]!) throw new InvalidOperationException("BLOCKED_DEPENDENCY: Tesseract is not installed (not a pass)");
        Measurements["t123_tesseract"] = "RUN";
        byte[] pagePng = File.ReadAllBytes(Path.Combine(_dir414b, "fixture", "page.png"));
        foreach (var r in (reference["region"] as JsonArray)!)
        {
            var b = (r!["box"] as JsonArray)!;
            var box = ((double)b[0]!, (double)b[1]!, (double)b[2]!, (double)b[3]!);
            string name = (string)r["name"]!;
            if (r["code"] is { } code) Eq((string)code!, Code(() => ops.OcrRegion(pagePng, box, (string)r["preset"]!)), "region " + name);
            else Eq((string)r["text"]!, ops.OcrRegion(pagePng, box, (string)r["preset"]!).Text, "region " + name);
        }
        Eq("OCR_UNAVAILABLE", Code(() => ops.OcrRegion(pagePng, (0.5, 0.5, 0.5, 0.5), "繁體中文（快速／RapidOCR）")), "RapidOCR preset (greyed in Leaf)");
        Eq("BAD_ARGUMENT", Code(() => ops.OcrRegion(pagePng, (0.5, 0.5, 0.5, 0.5), "no such preset")), "unknown preset");
        foreach (var f in (reference["formula"] as JsonArray)!)
        {
            var strokes = (f!["strokes"] as JsonArray)!.Select(s => s!.AsObject()).ToList();
            var (guess, detected) = ops.FormulaPropose(strokes);
            Eq($"{(string)f["guess"]!}|{(bool)f["detected"]!}", $"{guess}|{detected}", "formula " + (string)f["name"]!);
        }
        var objs = (reference["formula"]![0]!["strokes"] as JsonArray)!.Select((s, i) => new PageObject("i" + i, "p", "ink",
            X: (double)s!["x"]!, Y: (double)s["y"]!, W: (double)s["w"]!, H: (double)s["h"]!, StrokeWidth: (double)s["stroke_width"]!,
            Points: (s["points"] as JsonArray)!.Select(p => new ObjectPoint((double)p![0]!, (double)p[1]!)).ToList())).ToList();
        Eq($"{(string)reference["formula"]![0]!["guess"]!}|True", $"{ops.FormulaPropose(objs.Select(FormulaOps.TkInk)).Guess}|True",
            "formula from PageObjects through FormulaOps.TkInk");
        string ocrRoot = Path.Combine(DataFolders.Projects(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.GetTempPath()), "ocr");
        True(first.SentCommands.Count == 0 && first.ProcessId is null && first.SessionRoot is null &&
            first.State != AlgoState.Running &&
            (!Directory.Exists(ocrRoot) || !Directory.EnumerateFileSystemEntries(ocrRoot).Any()),
            "no command sent to the first service, service never started, OCR staging empty");
    }
}
