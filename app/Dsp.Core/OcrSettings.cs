using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Dsp;

// S4.13b (spec 2.3, D176 A): OCR language presets and the Tesseract location. Contract written by Claude; bodies are
// the implementer's (D181 A). Checked by Shell.Tests T115 / T116 against tools/s413b_reference.py.

/// <summary>One entry of ocr_multilang.LANGUAGE_PRESETS: the Tk label (also the saved key), the English label,
/// the backend ("auto", "rapid" or "tesseract") and the Tesseract language packs (null for auto and rapid).</summary>
public sealed record OcrPreset(string Label, string LabelEn, string Backend, string? Languages)
{
    /// <summary>S6.59 (M3 A): the label in the interface language (the saved key stays <see cref="Label"/>).</summary>
    public string Shown(bool english) => ShellText.Pick(english, Label, LabelEn);
}

/// <summary>ocr_multilang's presets and Tesseract search, the C# version. The Tesseract location is shared with the
/// Tk version (D176 A): %APPDATA%\DuplexScanPDF\settings_v0_6.json "tesseract_path" (and, read only,
/// handwriting_ocr.json "tesseract_exe"). The preset choice is Leaf's own (ShellSettings).</summary>
public static class OcrSettings
{
    /// <summary>S6.59 (M3 A): the preset labels, for the language files.</summary>
    public static IEnumerable<(string Zh, string En)> Phrases() => Presets.Select(p => (p.Label, p.LabelEn));

    /// <summary>ocr_multilang.DEFAULT_PRESET.</summary>
    public const string DefaultPreset = "繁體中文（快速／RapidOCR）";

    /// <summary>The preset Leaf uses while none was chosen, or when the chosen one cannot run in Leaf: Leaf's
    /// algorithm service runs Tesseract only (algo_ops.ocr), so the Tk default (RapidOCR) is not available.</summary>
    public const string LeafDefaultPreset = "繁體中文＋英文";

    /// <summary>ocr_multilang.LANGUAGE_PRESETS, the same 17 entries in the same order (labels exactly the Tk ones,
    /// and English labels the Tk version's i18n tr; checked by T116).</summary>
    public static readonly IReadOnlyList<OcrPreset> Presets =
    [
        new("自動分析文字系統（實驗／Tesseract）", "Detect the writing system automatically (experimental / Tesseract)", "auto", null),
        new("繁體中文（快速／RapidOCR）", "Traditional Chinese (fast / RapidOCR)", "rapid", null),
        new("繁體中文（Tesseract）", "Traditional Chinese (Tesseract)", "tesseract", "chi_tra"),
        new("繁體中文＋英文", "Traditional Chinese + English", "tesseract", "chi_tra+eng"),
        new("簡體中文", "Simplified Chinese", "tesseract", "chi_sim"),
        new("英文 English", "English", "tesseract", "eng"),
        new("日文 日本語", "Japanese 日本語", "tesseract", "jpn"),
        new("韓文 한국어", "Korean 한국어", "tesseract", "kor"),
        new("法文 Français", "French Français", "tesseract", "fra"),
        new("德文 Deutsch", "German Deutsch", "tesseract", "deu"),
        new("西班牙文 Español", "Spanish Español", "tesseract", "spa"),
        new("葡萄牙文 Português", "Portuguese Português", "tesseract", "por"),
        new("義大利文 Italiano", "Italian Italiano", "tesseract", "ita"),
        new("越南文 Tiếng Việt", "Vietnamese Tiếng Việt", "tesseract", "vie"),
        new("泰文 ไทย", "Thai ไทย", "tesseract", "tha"),
        new("俄文 Русский", "Russian Русский", "tesseract", "rus"),
        new("阿拉伯文 العربية", "Arabic العربية", "tesseract", "ara"),
    ];

    /// <summary>The preset with this Tk label, or null.</summary>
    public static OcrPreset? Find(string? label) => Presets.FirstOrDefault(p => p.Label == label);

    /// <summary>Whether Leaf can run the preset: Tesseract presets only ("auto" and "rapid" need the Tk version's
    /// script detection and RapidOCR, which Leaf's algorithm service does not have).</summary>
    public static bool RunsInLeaf(OcrPreset preset) => preset.Backend == "tesseract";

    /// <summary>ocr_multilang._saved_tesseract_paths: settings_v0_6.json "tesseract_path" then handwriting_ocr.json
    /// "tesseract_exe" in <paramref name="dataDir"/>; blank, missing, unreadable or non-string values skipped; each
    /// value trimmed and stripped of quotes.</summary>
    public static IReadOnlyList<string> SavedTesseractPaths(string dataDir)
    {
        var paths = new List<string>();
        foreach (var (file, key) in new[] { ("settings_v0_6.json", "tesseract_path"), ("handwriting_ocr.json", "tesseract_exe") })
        {
            try
            {
                if (TkJson.Read(Path.Combine(dataDir, file)) is JsonObject settings
                    && settings[key] is JsonValue value && value.TryGetValue(out string? path) && !string.IsNullOrWhiteSpace(path))
                    paths.Add(Clean(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or DecoderFallbackException) { }
        }
        return paths;
    }

    /// <summary>ocr_multilang.tesseract_candidates, the same order and de-duplication: TESSERACT_CMD,
    /// DUPLEX_TESSERACT_EXE (trimmed, quotes stripped), the saved paths, <paramref name="which"/>("tesseract"), then
    /// on Windows ProgramFiles / ProgramFiles(x86) / ProgramW6432 / LOCALAPPDATA \Tesseract-OCR\tesseract.exe,
    /// LOCALAPPDATA\Programs\Tesseract-OCR\tesseract.exe and the two fixed Program Files paths.
    /// <paramref name="env"/> reads an environment variable (null = unset).</summary>
    public static IReadOnlyList<string> TesseractCandidates(string dataDir, Func<string, string?> env, Func<string, string?> which, bool windows = true)
    {
        var paths = new List<string?> { env("TESSERACT_CMD"), Clean(env("DUPLEX_TESSERACT_EXE") ?? "") };
        paths.AddRange(SavedTesseractPaths(dataDir));
        paths.Add(which("tesseract"));
        if (windows)
        {
            foreach (string key in new[] { "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "LOCALAPPDATA" })
                if (env(key) is { Length: > 0 } root) paths.Add(root.TrimEnd('\\', '/') + @"\Tesseract-OCR\tesseract.exe");
            if (env("LOCALAPPDATA") is { Length: > 0 } local) paths.Add(local.TrimEnd('\\', '/') + @"\Programs\Tesseract-OCR\tesseract.exe");
            paths.Add(@"C:\Program Files\Tesseract-OCR\tesseract.exe");
            paths.Add(@"C:\Program Files (x86)\Tesseract-OCR\tesseract.exe");
        }
        return paths.OfType<string>().Where(p => p.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>ocr_multilang.locate_tesseract: an existing explicit path first, then the first candidate that is a
    /// file; null when none.</summary>
    public static string? LocateTesseract(string explicitPath, string dataDir, Func<string, string?> env, Func<string, string?> which, bool windows = true)
    {
        string path = Clean(explicitPath);
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
        return File.Exists(path) ? path : TesseractCandidates(dataDir, env, which, windows).FirstOrDefault(File.Exists);
    }

    /// <summary>Saves the chosen tesseract.exe as settings_v0_6.json "tesseract_path" in <paramref name="dataDir"/>:
    /// reads the file first and keeps every other key and value (the Tk version owns that file); a missing file is
    /// created with only this key; written to a .tmp and moved over. An unreadable (broken) file is not overwritten:
    /// <see cref="IOException"/>.</summary>
    public static void SaveTesseractPath(string dataDir, string exe)
    {
        string path = Path.Combine(dataDir, "settings_v0_6.json");
        lock (TkJson.SettingsLock)
        {
            JsonObject settings;
            try { settings = TkJson.Read(path) as JsonObject ?? throw new IOException("Invalid Tesseract settings."); }
            catch (FileNotFoundException) { settings = new(); }
            catch (DirectoryNotFoundException) { settings = new(); }
            catch (Exception ex) when (ex is JsonException or DecoderFallbackException or UnauthorizedAccessException)
            {
                throw new IOException("Invalid Tesseract settings.", ex);
            }
            settings["tesseract_path"] = exe;
            TkJson.Write(path, TkJson.Format(settings, 1), overwrite: true);
        }
    }

    /// <summary>ocr_multilang.available_tesseract_languages: runs "<paramref name="exe"/> --list-langs" (no shell, no
    /// window, at most <paramref name="timeout"/>, killed after), returns the installed language codes: every trimmed
    /// line of standard output + "\n" + standard error that is not empty, does not start with "List of available" or
    /// "Warning:" and has no space. A non-zero exit, a time-out or a start failure → <see cref="InvalidOperationException"/>.
    /// <paramref name="run"/> (exe, arguments, timeout) → (exit code, stdout + "\n" + stderr) replaces the real
    /// process start (tests; the components card passes ComponentEnvironment.RunProcess).</summary>
    public static IReadOnlySet<string> ListLanguages(string exe, TimeSpan timeout,
        Func<string, IReadOnlyList<string>, TimeSpan, (int Exit, string Output)>? run = null)
    {
        (int exit, string output) result;
        try { result = (run ?? RunTesseract)(exe, ["--list-langs"], timeout); }
        catch (Exception ex) { throw new InvalidOperationException("無法讀取 Tesseract 語言模型", ex); }
        if (result.exit != 0) throw new InvalidOperationException("無法讀取 Tesseract 語言模型");
        return result.output.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
            .Where(s => !s.StartsWith("List of available", StringComparison.Ordinal) && !s.StartsWith("Warning:", StringComparison.Ordinal))
            .Select(s => s.Trim()).Where(s => s.Length != 0 && !s.Contains(' ')).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The language packs of <paramref name="languages"/> ("chi_tra+eng") that are not in
    /// <paramref name="installed"/>, in order.</summary>
    public static IReadOnlyList<string> MissingLanguages(string languages, IReadOnlySet<string> installed) =>
        languages.Split('+', StringSplitOptions.RemoveEmptyEntries).Where(language => !installed.Contains(language)).ToArray();

    private static string Clean(string path) => path.Trim().Trim('"');

    internal static (int Exit, string Output) RunTesseract(string exe, IReadOnlyList<string> arguments, TimeSpan timeout)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Tesseract did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException();
        }
        return (process.ExitCode, output.GetAwaiter().GetResult() + "\n" + error.GetAwaiter().GetResult());
    }
}
