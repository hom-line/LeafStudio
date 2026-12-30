using System.Text.Json;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.Index;

namespace DuplexScanPDF.Notes.UI;

/// <summary>Everything the notes screens need from the outside world, so tests can point it at throw-away folders.
/// Data lives under <c>%LOCALAPPDATA%\DuplexScanPDF\notes</c> (or <c>DSP_NOTES_DATA</c>): roots, index cache, thumbnails.
/// The user's notes are only read here (N1 has no editing).</summary>
public sealed class NotesEnvironment
{
    public required string DataDirectory { get; init; }
    public required EngineHost Engine { get; init; }
    public IRecordingProbe Recordings { get; init; } = new TestNotesRecordingProbe();
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;
    /// <summary>LN1 M7 A: watch the notes folders and rescan when another program changes a note.</summary>
    public bool WatchFolders { get; init; } = true;
    /// <summary>LN1 M7 A: how long the folders must stay quiet before the rescan (1 second).</summary>
    public TimeSpan WatchQuiet { get; init; } = Markdown.MdWatcher.DefaultQuiet;
    /// <summary>test_notes' roots file, read once (read only) when this program has no roots file yet.</summary>
    public string? LegacyRootsFile { get; init; }
    /// <summary>S4.6e (D224 A): test_notes' recording folder of a note, only read (a .tnpack packs the recordings).</summary>
    public Func<Guid, string> AudioDirectory { get; init; } = TestNotes.DocumentCore.AudioTimelineSidecarStore.DefaultDirectory;
    /// <summary>S4.6e (D225 A): test_notes' 文字核對 file of a note, only read (the starting point when Leaf has none).</summary>
    public Func<Guid, string> LegacyReviewPath { get; init; } = TestNotes.DocumentCore.NoteEnrichmentStore.DefaultPath;
    /// <summary>S4.6e: Leaf's own 文字核對 files.</summary>
    public string ReviewDirectory => Path.Combine(DataDirectory, "enrichment_v1");
    public Exchange.ExchangePaths ExchangePaths => new()
    {
        ReviewDirectory = ReviewDirectory, LegacyReviewPath = LegacyReviewPath, AudioDirectory = AudioDirectory,
        LeafAudioDirectory = LeafAudioDirectory,
    };
    /// <summary>S4.6d1 (D231 A): Leaf's own recordings, &lt;data&gt;\audio\&lt;DocumentId N&gt;\ (test_notes' format).</summary>
    public string LeafAudioDirectory(Guid documentId) => Path.Combine(DataDirectory, "audio", documentId.ToString("N"));
    /// <summary>D235 A: recordings that failed the check, kept apart (&lt;data&gt;\audio_unverified\&lt;DocumentId N&gt;\; never listed).</summary>
    public string LeafUnverifiedAudioDirectory(Guid documentId) => Path.Combine(DataDirectory, "audio_unverified", documentId.ToString("N"));
    /// <summary>S4.6d2 (D237 A): Leaf's own names, recycle marks and quarantine copies of recordings.</summary>
    public DuplexScanPDF.Notes.Audio.AudioSessionRoots LeafSessionRoots => DuplexScanPDF.Notes.Audio.AudioSessionRoots.Leaf(DataDirectory);
    /// <summary>S4.6d2 (D238 A): test_notes' names and recycle marks, only read (tests point it at throw-away folders).</summary>
    public DuplexScanPDF.Notes.Audio.AudioSessionRoots LegacySessionRoots { get; init; } = DuplexScanPDF.Notes.Audio.AudioSessionRoots.TestNotes();
    /// <summary>S4.6d1 (D230 A, D232 A): the microphone, the player and the clock (tests give fakes).</summary>
    public Audio.IAudioDevices Audio { get; init; } = new Audio.MciAudioDevices();
    /// <summary>S4.6d1 (D233 A): 「不再詢問」 for the first-recording question.</summary>
    public string AudioConsentPath => Path.Combine(DataDirectory, "audio_consent.json");
    public string DefaultRoot { get; init; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "test_notes");

    public string IndexPath => Path.Combine(DataDirectory, "index.json");
    public string RootsPath => Path.Combine(DataDirectory, "roots.json");
    public string ThumbnailDirectory => Path.Combine(DataDirectory, "thumbs");
    /// <summary>NC-D6: folders the "匯入 PDF" list shows.</summary>
    public string PdfSourcesPath => Path.Combine(DataDirectory, "pdf_sources.json");
    /// <summary>N3 / NC-D4: restore points (copies of notes before the notes centre changed them).</summary>
    public string RestoreDirectory => Path.Combine(DataDirectory, "restore");
    /// <summary>LN4: the versions of Markdown notes (beside the restore points; never in a notes folder).</summary>
    public string HistoryDirectory => Path.Combine(DataDirectory, "history");

    /// <summary>S6.20 (R5 A): %LOCALAPPDATA%\Leaf Studio (was \DuplexScanPDF); the old name when the program's first-run
    /// copy failed (Dsp.Core's DataFolders.UseOldLocalSwitch, read here by name).</summary>
    public static string LocalFolderName =>
        AppContext.TryGetSwitch("LeafStudio.UseOldLocalFolder", out bool old) && old ? "DuplexScanPDF" : "Leaf Studio";

    public static NotesEnvironment Default()
    {
        string data = Environment.GetEnvironmentVariable("DSP_NOTES_DATA") is { Length: > 0 } d && Path.IsPathFullyQualified(d)
            ? d
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LocalFolderName, "notes");
        return new NotesEnvironment
        {
            DataDirectory = data,
            Engine = EngineHost.Locate(Path.Combine(data, "engine-ws")),
            // S4.6d1: a note has a recording in test_notes' folder or in Leaf's own
            Recordings = new AnyRecordingProbe(new TestNotesRecordingProbe(),
                new TestNotesRecordingProbe(id => Path.Combine(data, "audio", id.ToString("N")))),
            LegacyRootsFile = Path.Combine(TestNotes.DocumentCore.AppDataRoots.Local, "test_notes", "notes_center_roots.json"),
        };
    }

    // ------------------------------------------------------------ roots
    private sealed class RootsFile
    {
        public int Version { get; set; } = 1;
        public List<string> Roots { get; set; } = [];
    }

    /// <summary>Own roots file; first run imports test_notes' list (read only) or uses Documents\test_notes.</summary>
    public IReadOnlyList<string> LoadRoots()
    {
        foreach (string? file in new[] { RootsPath, LegacyRootsFile })
        {
            if (file is null || !File.Exists(file)) continue;
            try
            {
                var parsed = JsonSerializer.Deserialize<RootsFile>(File.ReadAllBytes(file));
                if (parsed is { Version: 1, Roots: not null } && Validate(parsed.Roots) is { } ok) return ok;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return [DefaultRoot];
    }

    public void SaveRoots(IReadOnlyList<string> roots)
    {
        var ok = Validate(roots) ?? throw new InvalidDataException("Invalid or duplicate folder.");
        Directory.CreateDirectory(DataDirectory);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new RootsFile { Roots = [.. ok] }, new JsonSerializerOptions { WriteIndented = true });
        string tmp = RootsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            if (File.Exists(RootsPath)) File.Replace(tmp, RootsPath, RootsPath + ".bak");
            else File.Move(tmp, RootsPath);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    internal static IReadOnlyList<string>? Validate(IEnumerable<string> roots)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string r in roots)
        {
            if (string.IsNullOrWhiteSpace(r) || r.Length > 1000 || !Path.IsPathFullyQualified(r)) return null;
            string full = Path.GetFullPath(r).TrimEnd(Path.DirectorySeparatorChar);
            if (!seen.Add(full)) return null;
            list.Add(full);
        }
        return list.Count <= NotesIndexer.MaxRoots ? list : null;
    }
}

/// <summary>S4.6d1: a recording in any of the folders.</summary>
public sealed class AnyRecordingProbe(params IRecordingProbe[] probes) : IRecordingProbe
{
    public bool HasRecording(Guid documentId) => probes.Any(p => p.HasRecording(documentId));
}

/// <summary>One shared DspEngine Worker for the screens, started on first use (PDF thumbnails), closed at exit.
/// When the engine is missing or does not match engine.lock.json, <see cref="Problem"/> says why and PDF
/// pictures show a placeholder; notes still open (the engine is only needed for PDF pages).</summary>
public sealed class EngineHost : IDisposable
{
    private readonly object _lock = new();
    private readonly string? _worker, _lockFile, _sessionBase;
    private IPdfEngine? _engine;
    private bool _tried;

    public EngineHost(string? worker, string? lockFile, string? sessionBase)
    {
        _worker = worker; _lockFile = lockFile; _sessionBase = sessionBase;
    }

    public string? Problem { get; private set; }

    public (string Worker, string Lock)? InstalledFiles =>
        _worker is not null && _lockFile is not null && File.Exists(_worker) ? (_worker, _lockFile) : null;

    public EngineCheck? LastCheck => (_engine as DspEngineWorker)?.Check;
    public bool HasEngine => _engine is not null;
    public bool WorkerHealthy => (_engine as DspEngineWorker)?.IsHealthy == true;

    public string? CheckConnection()
    {
        try
        {
            if (Get() is not DspEngineWorker worker) return Problem ?? "ENGINE_UNAVAILABLE";
            worker.CheckConnection();
            return null;
        }
        catch (EngineException ex) { return ex.Code + " " + ex.Detail; }
    }

    /// <summary>Tests: an engine that is already there (a fake). Disposed with the host when it is IDisposable.</summary>
    public static EngineHost FromEngine(IPdfEngine engine) => new(null, null, null) { _engine = engine, _tried = true };

    /// <summary>DSP_ENGINE_WORKER / DSP_ENGINE_LOCK, else engine\bin and engine\engine.lock.json of the
    /// DuplexScanPDF folder above this program.</summary>
    public static EngineHost Locate(string sessionBase)
    {
        string? worker = Environment.GetEnvironmentVariable("DSP_ENGINE_WORKER");
        string? lockFile = Environment.GetEnvironmentVariable("DSP_ENGINE_LOCK");
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null && (worker is null || lockFile is null); d = d.Parent)
        {
            string l = Path.Combine(d.FullName, "engine", "engine.lock.json");
            if (!File.Exists(l)) continue;
            lockFile ??= l;
            worker ??= Path.Combine(d.FullName, "engine", "bin", EngineLock.WorkerExe);
        }
        return new EngineHost(worker, lockFile, sessionBase);
    }

    public IPdfEngine? Get()
    {
        lock (_lock)
        {
            if (_engine is not null || _tried) return _engine;
            _tried = true;
            if (_worker is null || _lockFile is null) { Problem = "ENGINE_NOT_FOUND"; return null; }
            try { _engine = new DspEngineWorker(_worker, _lockFile, _sessionBase); }
            catch (EngineException ex) { Problem = ex.Code; }
            return _engine;
        }
    }

    public void Dispose()
    {
        lock (_lock) { (_engine as IDisposable)?.Dispose(); _engine = null; }
    }
}
