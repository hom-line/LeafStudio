using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp.Handwriting;

namespace DuplexScanPDF.Dsp;

/// <summary>One candidate as the Tk board lists it: <paramref name="Display"/> is "text · source · 相似度 0.87" (the
/// board's list line), <paramref name="DisplayEn"/> the same in the Tk window's English (the candidate itself is
/// never translated). <paramref name="Score"/> is GlyphSense's similarity, not a probability.</summary>
public sealed record HwCandidate(string Text, string Source, double? Score, string Display, string DisplayEn);

/// <summary>HandwritingDialog.recognize's answer: <paramref name="Engine"/> gs01 | v7910 | v799 | v798; the note and
/// the status line (Chinese and English); <paramref name="LineToken"/> names the line analysis the service keeps for
/// learning a confirmed line's characters (null when there is none: single-character mode).</summary>
public sealed record HwRecognition(string Engine, IReadOnlyList<HwCandidate> Candidates, string Note, string NoteEn,
    string Status, string StatusEn, string? LineToken);

/// <summary>The board's switches, as the Tk board's defaults. Mode: single | line | auto (單字／多字／自動);
/// Scope: auto | zh-TW | bilingual | digits | letters | uppercase | lowercase.</summary>
public sealed record HwOptions(string Mode = "single", string Scope = "auto", bool Memory = true, bool V799 = true,
    bool V7910 = true, bool Gs01 = true, bool Imitated = true, bool Steady = true, bool Guides = true)
{
    public static readonly IReadOnlyList<string> Modes = ["single", "line", "auto"];
    public static readonly IReadOnlyList<string> Scopes = ["auto", "zh-TW", "bilingual", "digits", "letters", "uppercase", "lowercase"];
}

public sealed record HwMemoryStatus(bool Enabled, int Glyphs, int Phrases, bool SteadyInput, bool HandfontInsert);
public sealed record HwImitated(string Added, string Ready, string Own, string None);
/// <summary>One stroke of 「我的標準字體」 text: centre and size in page fractions, points local to that box (as ink).</summary>
public sealed record HwFontStroke(double X, double Y, double W, double H, IReadOnlyList<(double X, double Y)> Points);
/// <summary><paramref name="Missing"/>: characters without a template (then nothing is drawn: the board asks).</summary>
public sealed record HwFont(string Missing, IReadOnlyList<HwFontStroke> Strokes);
public sealed record HwCapture(IReadOnlyList<IReadOnlyList<(double X, double Y)>> Strokes, int CanvasWidth, int CanvasHeight,
    string Label, bool LabelConfirmed, bool Rebased);

/// <summary>S4.14b (S4_14_SMART_INK_SPEC 2.2; D183, D184, D190-D192): the handwriting service's commands, typed.
/// <paramref name="host"/> is the second service (<see cref="AlgoHost.HandwritingProfile"/>, 1.5 GiB).
/// S5.1e1 keeps recognition and author-bank operations there while memory and test captures use native files.
/// Board ink is a list of strokes of normalised (x, y) in 0..1 of the board (HandwritingPad.snapshot); the canvas is
/// the board in pixels. Test-ink files are staged in Leaf's temporary folder (the user's file is only
/// read, and written only where the user chose to export). Errors are <see cref="AlgoException"/> codes:
/// BAD_ARGUMENT, PATH_NOT_ALLOWED, CAPTURE_INVALID, HANDFONT_UNAVAILABLE, ALGO_DEPENDENCY_MISSING, WORKER_TIMEOUT, ...</summary>
public sealed class HandwritingOps(AlgoHost host)
{
    public const int BoardWidth = 760, BoardHeight = 245;            // handwriting_dialog: tk.Canvas(width=760, height=245)
    public static readonly TimeSpan RecognizeTimeout = TimeSpan.FromSeconds(180);
    private readonly object _lock = new();

    /// <summary>D184: the folder whose DuplexScanPDF subfolder holds the Tk version's memory files: the APPDATA
    /// environment variable, as dsp_core.paths reads it (null when it is blank: the board then has no recognition).</summary>
    public static string? UserDataFolder()
    {
        string v = (Environment.GetEnvironmentVariable("APPDATA") ?? "").Trim();
        return v.Length > 0 && Path.IsPathFullyQualified(v) ? v : null;
    }

    public HwRecognition Recognize(IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, int canvasWidth, int canvasHeight,
        HwOptions options, TimeSpan? timeout = null)
    {
        // S5.1e2: GlyphSense runs in C# (Dsp.Core/Handwriting) with the Python service's answers (E4).
        lock (_lock)
        {
            return Native(() =>
            {
                CheckStrokes(strokes);
                CheckCanvas(canvasWidth, canvasHeight);
                if (options is null || !HwOptions.Modes.Contains(options.Mode) || !HwOptions.Scopes.Contains(options.Scope))
                    throw new AlgoException("BAD_ARGUMENT");
                var store = Store();
                return Timed(() => HandwritingNative.Recognize(store, host.UserData, strokes, (canvasWidth, canvasHeight), options),
                    timeout ?? RecognizeTimeout);
            });
        }
    }

    /// <summary>「校正並記憶」 / confirm with one character: the ink is remembered under <paramref name="label"/> (1-32 characters).
    /// False when the memory is off.</summary>
    public bool RememberGlyph(IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, string label)
    {
        lock (_lock)
        {
            return Native(() =>
            {
                CheckText(label, 1, 300);
                CheckStrokes(strokes);
                return Store().RememberGlyph(strokes, label.Trim());
            });
        }
    }

    /// <summary>A confirmed phrase (2-300 characters); with the <paramref name="lineToken"/> of this ink's recognition and
    /// the ink itself, its Hanzi are also learned (_learn_line). Returns whether the phrase was saved and the characters learned.</summary>
    public (bool Saved, string Learned) RememberPhrase(string text, string? lineToken = null,
        IReadOnlyList<IReadOnlyList<(double X, double Y)>>? strokes = null, int canvasWidth = BoardWidth, int canvasHeight = BoardHeight)
    {
        lock (_lock)
        {
            return Native(() =>
            {
                CheckText(text, 2, 300);
                var store = Store();
                bool saved = store.RememberPhrase(text);
                // _learn_line: the phrase is saved first; a bad ink argument still fails the command afterwards
                if (lineToken is null || !store.Enabled()) return (saved, "");
                var analysis = HandwritingNative.Line(lineToken);
                if (analysis is null) return (saved, "");
                if (strokes is null) throw new AlgoException("BAD_ARGUMENT");
                CheckStrokes(strokes);
                CheckCanvas(canvasWidth, canvasHeight);
                return (saved, HandwritingNative.LearnLine(store, analysis, text, strokes, (canvasWidth, canvasHeight)));
            });
        }
    }

    public HwMemoryStatus Status()
    {
        lock (_lock)
        {
            return Native(() =>
            {
                var store = Store();
                return new HwMemoryStatus(store.Enabled(), store.GlyphCount(), store.PhraseCount(),
                    store.BoardSetting("steady_input"), store.BoardSetting("handfont_insert"));
            });
        }
    }

    public bool SetEnabled(bool enabled)
    {
        lock (_lock)
        {
            return Native(() =>
            {
                return Store().SetEnabled(enabled);
            });
        }
    }
    /// <summary>「清除本機筆跡記憶…」 after the board asked: glyph samples, imitated characters and confirmed characters. The glyph count.</summary>
    public int Clear()
    {
        lock (_lock)
        {
            return Native(() =>
            {
                var store = Store();
                int count = store.ClearGlyphs();
                ConfirmedStore.Forget();
                AuthorBank.ClearShared();
                HandFont.Forget();
                NoteCleared(store.Root, HandwritingSync.GlyphKinds);          // S6.83v (H4 A)
                return count;
            });
        }
    }
    public IReadOnlyList<string> Predict(string prefix)
    {
        lock (_lock)
        {
            return Native(() =>
            {
                CheckText(prefix, 1, 300);
                return Store().Predict(prefix);
            });
        }
    }
    public int ClearPhrases()
    {
        lock (_lock)
        {
            return Native(() =>
            {
                var store = Store();
                int count = store.ClearPhrases();
                NoteCleared(store.Root, HandwritingSync.PhraseKinds);          // S6.83v (H4 A)
                return count;
            });
        }
    }

    /// <summary>S6.83v (H4 A): 清除 goes to the other computer as a question at the next handwriting sync (the sync's state is in this folder).</summary>
    private static void NoteCleared(string root, IReadOnlyList<string> kinds)
    {
        try { new HandwritingSync(root, root).NoteCleared(kinds); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public HwImitated AddImitated(string text)
    {
        lock (_lock)
        {
            return Native(() =>
            {
                CheckText(text, 1, 3000);
                var result = HandwritingNative.AddImitated(Store(), text);
                HandFont.Forget();
                return result;
            });
        }
    }

    /// <summary>The board's remembered choices: <c>steady_input</c> (防手抖) and <c>handfont_insert</c> (以我的標準字體插入).</summary>
    public bool SaveSetting(string key, bool value)
    {
        lock (_lock)
        {
            return Native(() =>
            {
                if (key is not ("steady_input" or "handfont_insert")) throw new AlgoException("BAD_ARGUMENT");
                return Store().SaveBoardSetting(key, value);
            });
        }
    }

    /// <summary>Builds the template banks (the board's warm-up thread); true when the author bank is there.</summary>
    public bool Warm(TimeSpan? timeout = null)
    {
        lock (_lock)
        {
            return Native(() =>
            {
                var store = Store();
                return Timed(() => HandwritingNative.Warm(store), timeout ?? RecognizeTimeout);
            });
        }
    }

    public HwFont Font(string text, int fontSize, double pageWidthPx, double pageHeightPx)
    {
        lock (_lock)
        {
            return Native(() =>
            {
                CheckText(text, 1, 300);
                if (fontSize is < 6 or > 144 || !(pageWidthPx >= 1 && pageWidthPx <= 100000) ||
                    !(pageHeightPx >= 1 && pageHeightPx <= 100000)) throw new AlgoException("BAD_ARGUMENT");
                try { return Timed(() => HandFont.Create(text, fontSize, pageWidthPx, pageHeightPx), RecognizeTimeout); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or
                    InvalidDataException or KeyNotFoundException or InvalidOperationException or ArgumentException)
                { throw new AlgoException("HANDFONT_UNAVAILABLE"); }
            });
        }
    }

    /// <summary>JSON numeric boundary used by the service command: reject bool and fractional font sizes.</summary>
    public HwFont Font(string text, object fontSize, object pageWidthPx, object pageHeightPx)
    {
        if (fontSize is not int and not long || pageWidthPx is bool || pageHeightPx is bool ||
            pageWidthPx is not (int or long or float or double or decimal) ||
            pageHeightPx is not (int or long or float or double or decimal)) throw new AlgoException("BAD_ARGUMENT");
        long size = Convert.ToInt64(fontSize);
        if (size is < 6 or > 144) throw new AlgoException("BAD_ARGUMENT");
        return Font(text, (int)size, Convert.ToDouble(pageWidthPx), Convert.ToDouble(pageHeightPx));
    }

    /// <summary>「匯出測試筆跡…」: the capture JSON is made in Leaf's temp folder and copied to <paramref name="destination"/>
    /// (the file the user chose in the save dialog, which already asked about replacing it).</summary>
    public void ExportCapture(IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes, int canvasWidth, int canvasHeight,
        string label, bool confirmed, string destination)
    {
        lock (_lock)
        {
            Native(() =>
            {
                string staging = Path.Combine(Path.GetTempPath(), "leaf-hw-" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    byte[] data = HandwritingCaptureStore.Export(strokes, canvasWidth, canvasHeight, label, confirmed);
                    File.WriteAllBytes(staging, data);
                    byte[] staged = File.ReadAllBytes(staging);
                    string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
                    if (data.LongLength != staged.LongLength ||
                        !string.Equals(sha, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(staged)), StringComparison.Ordinal))
                        throw new AlgoException("OUTPUT_CHANGED");
                    File.WriteAllBytes(destination, staged);
                }
                finally { File.Delete(staging); }
                return true;
            });
        }
    }

    /// <summary>「載入測試筆跡…」: a copy of <paramref name="source"/> goes to Leaf's temp folder; the strokes come back rebased
    /// to this board (rebase_strokes) with the file's label (only when it says the label was confirmed).</summary>
    public HwCapture ImportCapture(string source, int canvasWidth = BoardWidth, int canvasHeight = BoardHeight)
    {
        lock (_lock)
        {
            return Native(() =>
            {
                var info = new FileInfo(Path.GetFullPath(source));
                if (!info.Exists) throw new AlgoException("SOURCE_NOT_FOUND");
                if (info.Length > 8_000_000) throw new AlgoException("CAPTURE_INVALID");   // glyphsense_capture_v793.MAX_CAPTURE_BYTES
                if (canvasWidth is < 80 or > 8000 || canvasHeight is < 80 or > 8000)
                    throw new AlgoException("BAD_ARGUMENT");
                string staging = Path.Combine(Path.GetTempPath(), "leaf-hw-" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    File.Copy(info.FullName, staging);
                    return HandwritingCaptureStore.Import(staging, canvasWidth, canvasHeight);
                }
                finally { File.Delete(staging); }
            });
        }
    }

    // ------------------------------------------------------------------
    /// <summary>The service's command timeout for C# work: WORKER_TIMEOUT when the body is not done in time (the work
    /// cannot be stopped; it finishes in the background and its answer is dropped).</summary>
    private static T Timed<T>(Func<T> body, TimeSpan timeout)
    {
        var task = Task.Run(body);
        try
        {
            if (!task.Wait(timeout)) throw new AlgoException("WORKER_TIMEOUT");
        }
        catch (AggregateException error) when (error.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
        }
        return task.Result;
    }

    private static void CheckCanvas(int width, int height)
    {
        if (width is < 80 or > 8000 || height is < 80 or > 8000) throw new AlgoException("BAD_ARGUMENT");
    }

    private T Native<T>(Func<T> body) => host.Exclusive(body, CancellationToken.None);

    private HandwritingMemoryStore Store() => new(host.UserData is { } data
        ? DataFolders.Roaming(data)
        : DataFolders.Profile(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

    private static void CheckText(string text, int min, int max)
    {
        if (text is null || text.EnumerateRunes().Count() < min || text.EnumerateRunes().Count() > max || text.Contains('\0'))
            throw new AlgoException("BAD_ARGUMENT");
    }

    private static void CheckStrokes(IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes)
    {
        if (strokes is null || strokes.Count is < 1 or > 256) throw new AlgoException("BAD_ARGUMENT");
        foreach (var path in strokes)
        {
            if (path is null || path.Count is < 1 or > 5000) throw new AlgoException("BAD_ARGUMENT");
            foreach (var (x, y) in path)
                if (!(x >= 0 && x <= 1 && y >= 0 && y <= 1)) throw new AlgoException("BAD_ARGUMENT");
        }
    }

    /// <summary>Board ink as the service expects it: [[[x, y], ...], ...].</summary>
    public static JsonArray Ink(IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes)
    {
        var a = new JsonArray();
        foreach (var s in strokes)
        {
            var pts = new JsonArray();
            foreach (var (x, y) in s) pts.Add(new JsonArray(x, y));
            a.Add(pts);
        }
        return a;
    }
}
