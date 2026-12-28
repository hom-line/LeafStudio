using System.Globalization;
using System.Text;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S5.3b (user 2026-11-30, U10 A): the OCR Python tests (tests/test_ocr_locate_v080.py,
/// tests/test_ocr_multilang.py) ported to Leaf's C# (OcrSettings, TesseractTsv), same inputs and the same checks. The
/// Python modules they tested left the repository; each row is in _handoff/S5_3B_PYTHON_MAP.json (leaf_test).</summary>
internal static partial class Program
{
    /// <summary>A comma-joined list of numbers ("R" format), for comparing double lists and boxes.</summary>
    private static string S53bNums(IEnumerable<double> values) =>
        string.Join(",", values.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));

    /// <summary>The environment of test_ocr_locate_v080._env (folders under <paramref name="tmp"/>, the two Tesseract
    /// variables blank), with <paramref name="extra"/> on top; the lookup the C# search takes.</summary>
    private static Func<string, string?> S53bEnv(string tmp, params (string Key, string Value)[] extra)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["APPDATA"] = Path.Combine(tmp, "roaming"), ["LOCALAPPDATA"] = Path.Combine(tmp, "local"),
            ["ProgramFiles"] = Path.Combine(tmp, "pf"), ["ProgramFiles(x86)"] = Path.Combine(tmp, "pf86"),
            ["ProgramW6432"] = Path.Combine(tmp, "pf64"), ["TESSERACT_CMD"] = "", ["DUPLEX_TESSERACT_EXE"] = "",
            ["PATH"] = Path.Combine(tmp, "empty"),
        };
        foreach (var (key, value) in extra) env[key] = value;
        return key => env.TryGetValue(key, out string? value) ? value : null;
    }

    private static string S53bFakeExe(string folder)
    {
        Directory.CreateDirectory(folder);
        string exe = Path.Combine(folder, "tesseract.exe");
        File.WriteAllBytes(exe, "x"u8.ToArray());
        return exe;
    }

    /// <summary>T301: tests/test_ocr_locate_v080.py (page OCR and the handwriting board find the same Tesseract) and the
    /// TSV part of tests/test_ocr_multilang.py, on OcrSettings.LocateTesseract / TesseractCandidates and
    /// TesseractTsv.Parse. The data folder is the Tk version's %APPDATA%\DuplexScanPDF (here a temporary folder).</summary>
    private static void T301OcrLocate()
    {
        // test_stale_explicit_path_falls_back_to_detection
        {
            string tmp = NewDir("t301-stale");
            string real = S53bFakeExe(Path.Combine(tmp, "tools"));
            string data = Path.Combine(tmp, "roaming", DataFolders.Name);
            var env = S53bEnv(tmp, ("TESSERACT_CMD", real));
            Eq(real, OcrSettings.LocateTesseract("/usr/bin/tesseract-moved", data, env, _ => null), "a stale explicit path falls back to TESSERACT_CMD");
            // the Python fallback=False case: Leaf has no switch for it (OcrSettings.LocateTesseract always falls back)
        }

        // test_valid_explicit_path_wins
        {
            string tmp = NewDir("t301-valid");
            string a = S53bFakeExe(Path.Combine(tmp, "a")), b = S53bFakeExe(Path.Combine(tmp, "b"));
            string data = Path.Combine(tmp, "roaming", DataFolders.Name);
            Eq(a, OcrSettings.LocateTesseract(a, data, S53bEnv(tmp, ("TESSERACT_CMD", b)), _ => null), "an existing explicit path wins over TESSERACT_CMD");
        }

        // test_handwriting_board_selection_is_shared
        {
            string tmp = NewDir("t301-shared");
            string exe = S53bFakeExe(Path.Combine(tmp, "chosen"));
            string data = Path.Combine(tmp, "roaming", DataFolders.Name);
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "handwriting_ocr.json"),
                "{\"tesseract_exe\": " + System.Text.Json.JsonSerializer.Serialize(exe) + "}", new UTF8Encoding(false));
            Eq(exe, OcrSettings.LocateTesseract("", data, S53bEnv(tmp), _ => null), "handwriting_ocr.json tesseract_exe is found by page OCR");
        }

        // test_per_user_install_found_on_windows
        {
            string tmp = NewDir("t301-per-user");
            var found = OcrSettings.TesseractCandidates(Path.Combine(tmp, "roaming", DataFolders.Name),
                S53bEnv(tmp, ("LOCALAPPDATA", @"C:\Users\me\AppData\Local")), _ => null, windows: true);
            True(found.Contains(@"C:\Users\me\AppData\Local\Programs\Tesseract-OCR\tesseract.exe"), "per-user Programs install is a candidate");
            True(found.Contains(@"C:\Users\me\AppData\Local\Tesseract-OCR\tesseract.exe"), "LOCALAPPDATA install is a candidate");
        }

        // test_handwriting_engine_uses_shared_search (the settings_v0_6.json tesseract_path half; Leaf's handwriting
        // board has no Tesseract engine, so the search it shares is OcrSettings.LocateTesseract itself)
        {
            string tmp = NewDir("t301-page");
            string exe = S53bFakeExe(Path.Combine(tmp, "page"));
            string data = Path.Combine(tmp, "roaming", DataFolders.Name);
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "settings_v0_6.json"),
                "{\"tesseract_path\": " + System.Text.Json.JsonSerializer.Serialize(exe) + "}", new UTF8Encoding(false));
            Eq(exe, OcrSettings.LocateTesseract("", data, S53bEnv(tmp), _ => null), "settings_v0_6.json tesseract_path is found");
        }

        // test_ocr_multilang (module level): TSV grouping, threshold, unicode
        {
            string tab = "\t";
            string sample = string.Join("\n",
                string.Join(tab, "level", "page_num", "block_num", "par_num", "line_num", "word_num", "left", "top", "width", "height", "conf", "text"),
                string.Join(tab, "5", "1", "1", "1", "1", "1", "5", "10", "38", "22", "92", "Hello"),
                string.Join(tab, "5", "1", "1", "1", "1", "2", "50", "10", "44", "22", "94", "world"),
                string.Join(tab, "5", "1", "1", "1", "2", "1", "5", "48", "21", "22", "30", "noise"),
                string.Join(tab, "5", "1", "1", "1", "3", "1", "5", "85", "24", "25", "99", "繁"),
                string.Join(tab, "5", "1", "1", "1", "3", "2", "30", "85", "24", "25", "98", "體")) + "\n";
            var blocks = TesseractTsv.Parse(sample, 0.45);
            Eq(2, blocks.Count, "two lines above the threshold");
            Eq("Hello world", blocks[0].Text, "Latin words joined with a space");
            Eq("繁體", blocks[1].Text, "CJK words joined without a space");
            True(blocks[0].Confidence > 0.9, "line confidence " + blocks[0].Confidence);
            True(OcrSettings.Presets.Count >= 10, "at least 10 language presets");
        }
    }
}
