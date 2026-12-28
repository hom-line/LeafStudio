using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Imaging.Camera;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Shell.UI.Restore;

public enum RestoreViewKind { Frame, Result, Compare }
public enum RestoreOutput { Png, Jpeg, PdfAll, PdfEach }

/// <summary>One picture (a photo, or one page of an imported PDF) and the documents found in it.</summary>
public sealed class RestoreSource
{
    internal RestoreSource(string name, string stem, RgbaImage image, Bitmap preview, double previewScale, bool cameraPhoto = false)
    {
        Name = name; Stem = stem; Image = image; Preview = preview; PreviewScale = previewScale;
        IsCameraPhoto = cameraPhoto;
    }

    /// <summary>What the list shows (file name, or "file.pdf — page 2").</summary>
    public string Name { get; }
    /// <summary>Start of the output names: <c>&lt;Stem&gt;_doc&lt;n&gt;</c>.</summary>
    public string Stem { get; }
    /// <summary>The picture upright (EXIF applied), full size; only ever read.</summary>
    public RgbaImage Image { get; }
    /// <summary>A copy at most <see cref="RestoreViewModel.PreviewSide"/> px on its longer side, for the screen.</summary>
    public Bitmap Preview { get; }
    /// <summary>Picture pixels per preview pixel.</summary>
    public double PreviewScale { get; }
    internal bool IsCameraPhoto { get; }
    public List<RestoreDoc> Docs { get; } = [];
    /// <summary>True when automatic detection found nothing and the box is the whole picture.</summary>
    public bool NoneFound { get; internal set; }
}

/// <summary>One document inside a picture: its four corners (picture pixels, the order the user sees) and, once
/// straightened, the result.</summary>
public sealed class RestoreDoc
{
    internal RestoreDoc(RestoreSource source, Quad corners, double confidence, LightMode light,
        int clearStrength = Lighting.DefaultClearStrength, bool needsCornerConfirmation = false)
    {
        Source = source; Corners = corners; Confidence = confidence; Light = light;
        ClearStrength = clearStrength;
        NeedsCornerConfirmation = needsCornerConfirmation;
    }

    public RestoreSource Source { get; }
    public Quad Corners { get; internal set; }
    public double Confidence { get; }
    public bool NeedsCornerConfirmation { get; internal set; }
    public LightMode Light { get; internal set; }
    public int ClearStrength { get; internal set; }
    /// <summary>Straightened, colours as photographed (the "before" of the comparison).</summary>
    public RgbaImage? Geometry { get; internal set; }
    /// <summary>Straightened and light-repaired base for the preview and export composites.</summary>
    public RgbaImage? Result { get; internal set; }
    public Bitmap? GeometryBitmap { get; internal set; }
    internal Bitmap? BaseResultBitmap { get; set; }
    internal Bitmap? RetouchPreview { get; set; }
    public Bitmap? ResultBitmap => Retouch.History.Cursor == 0 ? BaseResultBitmap : RetouchPreview;
    public RestoreRetouchState Retouch { get; } = new();
    internal RestoreTextResult? TextResult { get; set; }
    internal void ResultChanged()
    {
        Retouch.Version++;
        TextResult = null;
    }
    internal Quad? GeometryCorners;
    internal LightMode? ResultLight;
    /// <summary>The result belongs to the current corners and light mode.</summary>
    public bool UpToDate => Result is not null && GeometryCorners == Corners && ResultLight == Light;
    public int Number => Source.Docs.IndexOf(this) + 1;
}

/// <summary>S4.8a ⑥ 修復調整 (S4_8A_RESTORE_SPEC 3/5): pictures in, documents found, corners adjusted, straightened,
/// light repaired, compared, exported. Every slow step (decode, detection, warping, light, files, the engine) runs
/// on a worker thread and can be cancelled; only the finished results are applied on the UI thread. One operation
/// at a time (<see cref="Busy"/>). The pictures the user chose are only ever read.</summary>
public sealed partial class RestoreViewModel : ViewModelBase, IDisposable
{
    public const int PreviewSide = 1600;
    /// <summary>Imported PDF pages are rendered at this resolution (spec 3).</summary>
    public const double PdfImportDpi = 200;
    public const int MaxPdfPages = 30;

    private readonly Func<string, string> _t;
    private readonly Func<IPdfEngine?> _engine;
    private readonly Func<string?> _engineProblem;
    private RestoreSource? _source;
    private RestoreDoc? _doc;
    private RestoreViewKind _view = RestoreViewKind.Frame;
    private bool _busy;
    private string _status = "";
    private long _statusRevision;
    private LightMode _defaultLight = LightMode.Auto;
    private int _defaultClearStrength = Lighting.DefaultClearStrength;
    private CancellationTokenSource? _cancel;
    private bool _disposed;

    public RestoreViewModel(Func<string, string> text, Func<IPdfEngine?> engine, Func<string?> engineProblem,
        ICamera? camera = null, string? cameraTempRoot = null)
    {
        _t = text; _engine = engine; _engineProblem = engineProblem;
        _camera = camera ?? new NoCamera();
        _cameraTempRoot = cameraTempRoot;
        _status = _t("restore.empty");
    }

    public List<RestoreSource> Sources { get; } = [];
    public RestoreSource? SelectedSource { get => _source; private set => Set(ref _source, value); }
    public RestoreDoc? SelectedDoc { get => _doc; private set => Set(ref _doc, value); }
    public RestoreViewKind View { get => _view; private set => Set(ref _view, value); }
    public bool Busy { get => _busy; private set => Set(ref _busy, value); }
    public string Status
    {
        get => _status;
        private set
        {
            _status = value;
            _statusRevision++;
            Raise(nameof(Status));
        }
    }
    public LightMode DefaultLight => _defaultLight;
    internal int DefaultClearStrength => _defaultClearStrength;
    /// <summary>S4.8b text extraction (spec 2.2): set by the shell, or a fake in tests; null hides extraction.</summary>
    public IRestoreOcr? Ocr { get; set; }
    /// <summary>Files written by the last export.</summary>
    public IReadOnlyList<string> LastExport { get; private set; } = [];
    /// <summary>Raised after documents or corners change (the editor redraws, the list is rebuilt).</summary>
    public event Action? DocsChanged;

    private string T(string key) => _t(key);
    private string F(string key, params object[] args) => string.Format(System.Globalization.CultureInfo.InvariantCulture, _t(key), args);

    // ------------------------------------------------------------------ selection and editing (UI thread, instant)
    public void Select(RestoreSource source)
    {
        SelectBackgroundTarget(sourceRow: true);
        ChangeSelection(source, source.Docs.FirstOrDefault());
        SetView(RestoreViewKind.Frame);
    }

    public void Select(RestoreDoc doc)
    {
        SelectBackgroundTarget(sourceRow: false);
        ChangeSelection(doc.Source, doc);
        if (!doc.UpToDate && View != RestoreViewKind.Frame) SetView(RestoreViewKind.Frame);
        else EnsureRetouchPreview();
    }

    public void SetView(RestoreViewKind view)
    {
        ResetBackgroundTarget();
        if (view == View) return;
        ClearPending();
        View = view;
        EnsureRetouchPreview();
    }

    /// <summary>A new box in the middle of the selected picture (inset 15%).</summary>
    public void AddBox()
    {
        if (Busy || SelectedSource is not { } s) return;
        double w = s.Image.Width, h = s.Image.Height;
        var doc = new RestoreDoc(s, new Quad(new(0.15 * w, 0.15 * h), new(0.85 * w, 0.15 * h), new(0.85 * w, 0.85 * h), new(0.15 * w, 0.85 * h)), 0, _defaultLight, _defaultClearStrength);
        s.Docs.Add(doc);
        ChangeSelection(s, doc);
        SetView(RestoreViewKind.Frame);
        DocsChanged?.Invoke();
    }

    public void Delete(RestoreDoc doc)
    {
        if (Busy || !doc.Source.Docs.Contains(doc)) return;
        _ = Ask(new(RestoreConfirmationKind.Delete, DocumentName(doc), doc.Retouch.HasHistory),
            () => { DeleteConfirmed(doc); return Task.CompletedTask; });
    }

    private void DeleteConfirmed(RestoreDoc doc)
    {
        var s = doc.Source;
        int i = s.Docs.IndexOf(doc);
        if (Busy || i < 0) return;
        ForgetRetouch(doc);
        doc.GeometryBitmap?.Dispose();
        doc.BaseResultBitmap?.Dispose();
        s.Docs.RemoveAt(i);
        if (SelectedDoc == doc) ChangeSelection(s, s.Docs.Count == 0 ? null : s.Docs[Math.Min(i, s.Docs.Count - 1)]);
        SetView(RestoreViewKind.Frame);
        DocsChanged?.Invoke();
    }

    /// <summary>Moves corner <paramref name="index"/> (0 top-left, 1 top-right, 2 bottom-right, 3 bottom-left) to
    /// <paramref name="p"/> (picture pixels, kept inside the picture). The order is not tidied up: a box whose
    /// corners cross stays crossed, and is refused when straightening.</summary>
    public void MoveCorner(RestoreDoc doc, int index, Pt p)
    {
        if (Busy || index is < 0 or > 3 || !doc.Source.Docs.Contains(doc)) return;
        var c = doc.Corners.Corners;
        var point = new Pt(Math.Clamp(p.X, 0, doc.Source.Image.Width), Math.Clamp(p.Y, 0, doc.Source.Image.Height));
        if (c[index] == point) return;
        c[index] = point;
        var original = doc.Corners;
        void Move()
        {
            if (Busy || doc.Corners != original || !doc.Source.Docs.Contains(doc)) return;
            ForgetRetouch(doc);
            doc.Corners = Quad.FromCorners(c);
            doc.NeedsCornerConfirmation = false;
            if (SelectedDoc == doc) SetView(RestoreViewKind.Frame);
            DocsChanged?.Invoke();
        }
        if (doc.Retouch.HasHistory)
            _ = Ask(new(RestoreConfirmationKind.Geometry, DocumentName(doc), true), () => { Move(); return Task.CompletedTask; });
        else Move();
    }

    public void Cancel() => CancelCurrent();

    internal bool CancelCurrent()
    {
        if (CancelRecognition()) return true;
        if (_cancel is null) return false;
        if (CameraOpening && !_cameraPhotoIo.IsCompleted) return CloseCamera();
        _cancel.Cancel();
        return true;
    }

    // ------------------------------------------------------------------ background operations
    /// <summary>Runs <paramref name="work"/> on a worker thread, then <paramref name="apply"/> on the UI thread.
    /// The returned task completes after <paramref name="apply"/> (or the failure message).</summary>
    private Task Background<TR>(string statusKey, Func<CancellationToken, TR> work, Action<TR> apply,
        bool acceptAfterCancel = false, bool retouch = false, bool announce = true)
    {
        if (Busy || _disposed) return Task.CompletedTask;
        var cts = new CancellationTokenSource();
        _cancel = cts;
        _retouchWork = retouch;
        Busy = true;
        if (announce) Status = T(statusKey);
        var done = new TaskCompletionSource();
        Task.Run(() => work(cts.Token)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var inner = t.Exception?.InnerException;
                if (_disposed || _cancel != cts) return;
                if (t.IsCanceled || inner is OperationCanceledException || !acceptAfterCancel && cts.IsCancellationRequested)
                    Status = T("restore.status.cancelled");
                else if (inner is AlgoException { Code: "BG_MODEL_MISSING" })
                {
                    BackgroundModelReady = false;
                    Status = Explain(inner);
                }
                else if (inner is AlgoException { Code: "BG_MEMORY_LOW" }) Status = Explain(inner);
                else if (inner is RestoreBudgetException) Status = Explain(inner);
                else if (inner is not null) Status = T("restore.status.failed") + Explain(inner);
                else apply(t.Result);
            }
            finally
            {
                if (t.IsCompletedSuccessfully && t.Result is IDisposable disposable) disposable.Dispose();
                if (_cancel == cts) _cancel = null;
                _retouchWork = false;
                cts.Dispose();
                Busy = false;
                done.TrySetResult();
                if (_previewRefreshPending) EnsureRetouchPreview();
            }
        }), TaskScheduler.Default);
        return done.Task;
    }

    internal static string Describe(Exception ex) => ex switch
    {
        ImageReadException r => r.Code,
        ImageTooLargeException => "IMAGE_TOO_LARGE",
        RestoreBudgetException => "RESTORE_MEMORY_LIMIT",
        EngineException e => e.Code,
        AlgoException a => a.Code,
        UnauthorizedAccessException => "ACCESS_DENIED",
        IOException => "IO_ERROR",
        _ => ex.GetType().Name,
    };

    /// <summary>The failure in words when there is a text for its code (for example "not a JPEG, PNG or WebP
    /// picture"), otherwise the code itself.</summary>
    internal string Explain(Exception ex)
    {
        Diagnostics.Record(ex);
        string code = Describe(ex), key = "restore.err." + code, text = T(key);
        return text == key ? T("error.operation") : text;
    }

    private sealed record Loaded(string Name, string Stem, RgbaImage Image, Bitmap Preview, double Scale, IReadOnlyList<DetectedDocument> Found);

    internal Func<RgbaImage, CancellationToken, IReadOnlyList<DetectedDocument>> DetectImportedDocuments { get; set; } = DocumentDetector.Detect;

    /// <summary>Reads JPEG / PNG / WebP pictures and finds the documents in each. A picture that cannot be read is named in
    /// the status line; the others are still added.</summary>
    public Task AddImages(IReadOnlyList<string> paths) => AddImages(paths, null);

    private Task AddImages(IReadOnlyList<string> paths, CameraImport? capture) => Background("restore.status.loading", cancel =>
    {
        var loaded = new List<Loaded>();
        var failed = new List<string>();
        bool reusedOutline = false;
        try
        {
            var photo = capture?.Photo.GetAwaiter().GetResult();
            // Closing or cancelling the preview does not cancel saving its photo.
            var importCancel = photo is null ? cancel : CancellationToken.None;
            foreach (string requestedPath in paths)
            {
                string path = requestedPath;
                importCancel.ThrowIfCancellationRequested();
                try
                {
                    if (capture is not null && photo is not null)
                    {
                        Directory.CreateDirectory(capture.Folder);
                        path = SaveCameraPhoto(path, file => EncodeCameraPhoto(photo.Frame.Image, file));
                    }
                    var img = ImageIo.Decode(path);
                    var prepared = Prepare(Path.GetFileName(path), Path.GetFileNameWithoutExtension(path), img, importCancel, photo?.Documents);
                    if (prepared.Found.Count == 0 && photo?.VisibleOutline is { } outline)
                    {
                        prepared = prepared with { Found = CameraOutlineForImage(outline, img) };
                        reusedOutline = true;
                    }
                    if (photo?.ConfirmCorners == true)
                        prepared = prepared with { Found = prepared.Found.Count == 0
                            ? [new(DocumentDetector.FullFrame(img.Width, img.Height), 0) { Guess = true }]
                            : [.. prepared.Found.Select(doc => doc with { Guess = true })] };
                    loaded.Add(prepared);
                }
                catch (Exception ex) when (ex is ImageReadException or ImageTooLargeException or IOException or UnauthorizedAccessException)
                {
                    failed.Add($"{Path.GetFileName(path)} ({Explain(ex)})");
                }
            }
            return (loaded, failed, photo, reusedOutline);
        }
        finally { capture?.FinishedIo.TrySetResult(); }
    }, r =>
    {
        string? prefix = null;
        if (r.photo is { } photo && r.loaded.Count > 0)
        {
            if (photo.Automatic && capture is not null)
            {
                capture.Run.Auto.Saved();
                capture.Run.AutoFlash = Stopwatch.GetTimestamp();
                prefix = F("restore.camera.autoCaptured", capture.Run.Auto.Count);
                if (CameraAutoAtLimit) prefix += " " + T("restore.camera.autoLimit");
                CameraChanged?.Invoke();
            }
            else prefix = T(photo.Fallback ? "restore.camera.captureFallback" : "restore.camera.captured");
            if (photo.PreviewError is { } code) prefix += " " + T("restore.camera." + code);
            if (r.reusedOutline) prefix += " " + T("restore.camera.reusedOutline");
            if (_cameraRun is null && photo.PreviewError is null) prefix += " " + T("restore.camera.closed");
        }
        AddLoaded(r.loaded, r.failed, prefix,
            announce: capture is null || _cameraRun == capture.Run || _cameraRun is null && !_away,
            cameraPhoto: capture is not null);
    }, acceptAfterCancel: capture is not null, announce: capture is null);

    internal static string SaveCameraPhoto(string path, Action<Stream> write)
    {
        string temporary = SafeOutput.TempName(path);
        string stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        string extension = Path.GetExtension(path);
        try
        {
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                write(file);
            for (int number = 1; ; number++)
            {
                string destination = number == 1 ? path : FormattableString.Invariant($"{stem}-{number}{extension}");
                try
                {
                    File.Move(temporary, destination, overwrite: false);
                    return destination;
                }
                catch (IOException) when (File.Exists(destination)) { } // Another photo already took this name.
            }
        }
        catch
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Each page of a PDF (at most <see cref="MaxPdfPages"/>) rendered by the engine at 200 dpi, as pictures.</summary>
    public Task ImportPdf(string path) => Background("restore.status.loading", cancel =>
    {
        var engine = _engine() ?? throw new EngineException(_engineProblem() ?? "ENGINE_NOT_FOUND");
        var facts = engine.Inspect(path);
        if (facts.NeedsPassword) throw new EngineException("PDF_PASSWORD");
        string name = Path.GetFileName(path), stem = Path.GetFileNameWithoutExtension(path);
        var loaded = new List<Loaded>();
        int pages = Math.Min(facts.Pages, MaxPdfPages);
        for (int i = 0; i < pages; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var size = facts.PageSizes[i];
            double k = PdfImportDpi / 72;
            double w = Math.Max(1, size.Width * k), h = Math.Max(1, size.Height * k);
            if (w * h > DspEngineWorker.PagePixels) { double s = Math.Sqrt(DspEngineWorker.PagePixels / (w * h)); w *= s; h *= s; }
            var page = engine.Render(path, i, (int)w, (int)h);
            var img = new RgbaImage(page.Width, page.Height);
            for (int y = 0; y < page.Height; y++)
            for (int x = 0; x < page.Width; x++)
            {
                int si = y * page.Stride + x * 4, di = (y * page.Width + x) * 4;
                img.Data[di] = page.Bgra[si + 2]; img.Data[di + 1] = page.Bgra[si + 1]; img.Data[di + 2] = page.Bgra[si]; img.Data[di + 3] = 255;
            }
            loaded.Add(Prepare($"{name} — {F("restore.page", i + 1)}", $"{stem}_p{i + 1}", img, cancel));
        }
        return (loaded, facts.Pages > MaxPdfPages);
    }, r => AddLoaded(r.loaded, [], r.Item2 ? F("restore.status.toomany", MaxPdfPages) : null));

    private Loaded Prepare(string name, string stem, RgbaImage img, CancellationToken cancel,
        IReadOnlyList<DetectedDocument>? known = null)
    {
        var found = known ?? DetectImportedDocuments(img, cancel);
        var (preview, scale) = PreviewOf(img);
        return new(name, stem, img, preview, scale, found);
    }

    private void AddLoaded(List<Loaded> loaded, List<string> failed, string? note, bool announce = true, bool cameraPhoto = false)
    {
        RestoreSource? first = null;
        foreach (var l in loaded)
        {
            var s = new RestoreSource(l.Name, l.Stem, l.Image, l.Preview, l.Scale, cameraPhoto);
            SetDetectedDocuments(s, l.Found);
            Sources.Add(s);
            first ??= s;
        }
        if (first is not null) Select(first);
        var parts = new List<string>();
        if (loaded.Count > 0)
        {
            var outlines = loaded.SelectMany(l => l.Found).ToArray();
            parts.Add(DetectionStatus(outlines, loaded.Any(l => l.Found.Count == 0)));
        }
        if (failed.Count > 0) parts.Add(T("restore.status.failed") + string.Join("、", failed));
        if (note is not null) parts.Add(note);
        if (announce) Status = string.Join(" ", parts);
        DocsChanged?.Invoke();
    }

    private void SetDetectedDocuments(RestoreSource source, IReadOnlyList<DetectedDocument> found)
    {
        source.NoneFound = found.Count == 0;
        if (source.NoneFound)
            source.Docs.Add(new RestoreDoc(source, DocumentDetector.FullFrame(source.Image.Width, source.Image.Height),
                0, _defaultLight, _defaultClearStrength));
        else foreach (var doc in found)
            source.Docs.Add(new RestoreDoc(source, doc.Corners, doc.Confidence, _defaultLight, _defaultClearStrength, doc.Guess || doc.Cut));
    }

    private string DetectionStatus(IReadOnlyList<DetectedDocument> found, bool noneFound)
    {
        var parts = new List<string>();
        int confirmed = found.Count(doc => !doc.Guess && !doc.Cut);
        if (confirmed > 0) parts.Add(F("restore.status.found", confirmed));
        if (confirmed < found.Count) parts.Add(T("restore.outline.possible"));
        if (noneFound) parts.Add(T(found.Count > 0 ? "restore.status.someMissing" : "restore.status.none"));
        return string.Join(" ", parts);
    }

    /// <summary>Finds the documents of the selected picture again (its boxes are replaced).</summary>
    public Task DetectAgain()
    {
        if (Busy || SelectedSource is not { } s) return Task.CompletedTask;
        if (s.Docs.Any(d => d.Retouch.HasHistory))
            return Ask(new(RestoreConfirmationKind.Geometry, s.Name, true), () => DetectConfirmed(s));
        return DetectConfirmed(s);
    }

    private Task DetectConfirmed(RestoreSource s)
    {
        return Background("restore.status.detecting", cancel => DocumentDetector.Detect(s.Image, cancel), found =>
        {
            foreach (var d in s.Docs)
            {
                ForgetRetouch(d);
                d.GeometryBitmap?.Dispose();
                d.BaseResultBitmap?.Dispose();
            }
            s.Docs.Clear();
            SetDetectedDocuments(s, found);
            ChangeSelection(s, s.Docs[0]);
            SetView(RestoreViewKind.Frame);
            Status = DetectionStatus(found, s.NoneFound);
            DocsChanged?.Invoke();
        });
    }

    private sealed record Job(RestoreDoc Doc, Quad Corners, LightMode Light, int ClearStrength, RgbaImage? Geometry, Quad? GeometryCorners);
    private sealed record Done(RestoreDoc Doc, Quad Corners, LightMode Light, RgbaImage Geometry, RgbaImage Result, Bitmap GeometryBitmap, Bitmap ResultBitmap);

    private List<Job> Jobs(IEnumerable<RestoreDoc> docs) =>
        [.. docs.Where(d => !d.UpToDate).Select(d => new Job(d, d.Corners, d.Light, d.ClearStrength, d.Geometry, d.GeometryCorners))];

    /// <summary>Straightens (and light-repairs) every document whose result is missing or out of date. Boxes whose
    /// corners cross are left out and named in the status line.</summary>
    public Task Rectify()
    {
        if (Busy || _disposed) return Task.CompletedTask;
        var jobs = Jobs(Sources.SelectMany(s => s.Docs));
        if (jobs.Count == 0)
        {
            if (ConfirmRectifiedCorners()) DocsChanged?.Invoke();
            if (SelectedDoc?.UpToDate == true) View = RestoreViewKind.Result;
            return Task.CompletedTask;
        }
        return Background("restore.status.processing", cancel => Process(jobs, cancel),
            r => ApplyDone(r.done, r.crossed, T("restore.status.done"), confirmCorners: true));
    }

    private static (List<Done> done, int crossed) Process(List<Job> jobs, CancellationToken cancel)
    {
        var done = new List<Done>();
        int crossed = 0;
        foreach (var j in jobs)
        {
            cancel.ThrowIfCancellationRequested();
            if (!j.Corners.IsConvex) { crossed++; continue; }
            var geometry = j.Geometry is not null && j.GeometryCorners == j.Corners ? j.Geometry :
                StraightenSource(j.Doc.Source, j.Corners, cancel);
            var result = Lighting.Repair(geometry, j.Light, cancel, j.ClearStrength);
            done.Add(new(j.Doc, j.Corners, j.Light, geometry, result, PreviewOf(geometry).Bitmap, PreviewOf(result).Bitmap));
        }
        return (done, crossed);
    }

    private static RgbaImage StraightenSource(RestoreSource source, Quad corners, CancellationToken cancel)
    {
        var image = source.Image;
        // An entire imported image is already flat. Its original pixels give retouch an exact coordinate space.
        if (!source.IsCameraPhoto && corners == DocumentDetector.FullFrame(image.Width, image.Height))
            return image.Clone();
        return Perspective.Straighten(image, corners, cancel);
    }

    private void ApplyDone(List<Done> done, int crossed, string okText, bool confirmCorners = false)
    {
        foreach (var d in done)
        {
            if (d.Doc.Corners != d.Corners || d.Doc.Light != d.Light || !d.Doc.Source.Docs.Contains(d.Doc)) continue;
            d.Doc.Geometry = d.Geometry; d.Doc.GeometryCorners = d.Corners;
            d.Doc.Result = d.Result; d.Doc.ResultLight = d.Light;
            d.Doc.GeometryBitmap?.Dispose();
            d.Doc.BaseResultBitmap?.Dispose();
            d.Doc.GeometryBitmap = d.GeometryBitmap; d.Doc.BaseResultBitmap = d.ResultBitmap;
            d.Doc.ResultChanged();
        }
        if (confirmCorners) ConfirmRectifiedCorners();
        Status = crossed > 0 ? T("restore.status.crossed") : okText;
        if (SelectedDoc?.UpToDate == true) View = View == RestoreViewKind.Compare ? RestoreViewKind.Compare : RestoreViewKind.Result;
        DocsChanged?.Invoke();
    }

    private bool ConfirmRectifiedCorners()
    {
        bool changed = false;
        foreach (var doc in Sources.SelectMany(s => s.Docs).Where(d => d.UpToDate && d.NeedsCornerConfirmation))
        {
            doc.NeedsCornerConfirmation = false;
            changed = true;
        }
        return changed;
    }

    /// <summary>Light mode for the selected document (and the default for documents found later); re-done at once
    /// when the document is already straightened.</summary>
    public Task SetLight(LightMode mode) => SetLight(mode, SelectedDoc?.ClearStrength ?? _defaultClearStrength);

    internal Task SetClearStrength(int strength) => SetLight(LightMode.Clear, Math.Clamp(strength, 0, 100));

    private Task SetLight(LightMode mode, int clearStrength)
    {
        if (Busy) return Task.CompletedTask;
        if (SelectedDoc is not { } doc)
        {
            _defaultLight = mode;
            _defaultClearStrength = clearStrength;
            DocsChanged?.Invoke();
            return Task.CompletedTask;
        }
        if (doc.Light == mode && doc.ClearStrength == clearStrength) return Task.CompletedTask;
        if (doc.Geometry is null || doc.GeometryCorners != doc.Corners)
        {
            _defaultLight = doc.Light = mode;
            _defaultClearStrength = doc.ClearStrength = clearStrength;
            DocsChanged?.Invoke();
            return Task.CompletedTask;
        }
        return Relight(doc, mode, clearStrength);
    }

    /// <summary>Outputs the result references captured at the start. Each successful publication is kept even
    /// when a subsequent file is cancelled or fails.</summary>
    public Task Export(string folder, RestoreOutput output)
    {
        if (Busy || !CheckExportReady()) return Task.CompletedTask;
        var all = Sources.SelectMany(s => s.Docs).ToList();
        if (all.Count == 0) { Status = T("restore.status.nodocs"); return Task.CompletedTask; }
        var jobs = Jobs(all);
        var order = Sources.Select(s => (s.Stem, Docs: s.Docs.Select(d => (Doc: d, Snapshot:
            d.UpToDate ? new RestoreComposite(d.Result!, d.Retouch.History) : null)).ToArray())).ToArray();
        var write = WriteExportImage;
        var published = AfterExportPublication;
        return Background("restore.status.exporting", cancel =>
        {
            List<Done> done = [];
            int crossed = 0;
            var files = new List<string>();
            Exception? failure = null;
            try
            {
                (done, crossed) = Process(jobs, cancel);
                var fresh = done.ToDictionary(d => d.Doc, d => d.Result);
                RestoreComposite? ResultOf(RestoreDoc d, RestoreComposite? capture) =>
                    capture ?? (fresh.TryGetValue(d, out var result) ? new(result, RetouchHistory.Empty) : null);
                var groups = order.Select(g => (g.Stem, Images: g.Docs.Select(d => ResultOf(d.Doc, d.Snapshot))
                    .OfType<RestoreComposite>().ToArray())).Where(g => g.Images.Length > 0).ToArray();
                if (groups.Length == 0) throw new IOException(crossed > 0 ? "BOX_CORNERS_CROSS" : "NOTHING_TO_EXPORT");
                void Saved(string path)
                {
                    files.Add(path);
                    published?.Invoke(path);
                }

                switch (output)
                {
                    case RestoreOutput.Png or RestoreOutput.Jpeg:
                        var format = output == RestoreOutput.Png ? ExportFormat.Png : ExportFormat.Jpeg;
                        foreach (var (stem, images) in groups)
                        for (int i = 0; i < images.Length; i++)
                            Saved(RestoreExport.SaveImage(images[i], folder, $"{stem}_doc{i + 1}", format, RetouchBudget, cancel, write));
                        break;
                    case RestoreOutput.PdfAll:
                    case RestoreOutput.PdfEach:
                        cancel.ThrowIfCancellationRequested();
                        var engine = _engine() ?? throw new EngineException(_engineProblem() ?? "ENGINE_NOT_FOUND");
                        if (output == RestoreOutput.PdfAll)
                            Saved(RestoreExport.SavePdf(engine, groups.SelectMany(g => g.Images).ToArray(),
                                folder, groups[0].Stem + "_restored", RetouchBudget, cancel));
                        else
                            foreach (var (stem, images) in groups)
                                Saved(RestoreExport.SavePdf(engine, images, folder, stem + "_restored", RetouchBudget, cancel));
                        break;
                }
            }
            catch (Exception ex) { failure = ex; }
            return (done, crossed, files, failure);
        }, r =>
        {
            ExportedFiles = r.files;
            ExportInterruption = r.failure switch
            {
                null => null,
                OperationCanceledException => T("restore.status.cancelled"),
                _ => Explain(r.failure),
            };
            if (r.failure is null) LastExport = r.files;
            string status = r.failure switch
            {
                null => F("restore.status.exported", r.files.Count, folder),
                OperationCanceledException => F("restore.retouch.exportCancelled", r.files.Count),
                _ => F("restore.retouch.exportFailed", r.files.Count, ExportInterruption!),
            };
            if (r.crossed > 0) status += " " + T("restore.status.crossed");
            ApplyDone(r.done, 0, status);
            Raise(nameof(ExportedFiles));
        }, acceptAfterCancel: true);
    }

    internal Action<RestoreComposite, Stream, ExportFormat, CancellationToken>? WriteExportImage { get; set; }
    internal Action<string>? AfterExportPublication { get; set; }

    /// <summary>Publication list for the latest attempt, including an interrupted attempt.</summary>
    public IReadOnlyList<string> ExportedFiles { get; private set; } = [];
    public string? ExportInterruption { get; private set; }

    // ------------------------------------------------------------------ bitmaps
    /// <summary>A screen copy at most <see cref="PreviewSide"/> px, and picture pixels per copy pixel.</summary>
    internal static (Bitmap Bitmap, double Scale) PreviewOf(RgbaImage img)
    {
        double scale = 1;
        var small = img;
        if (Math.Max(img.Width, img.Height) > PreviewSide) small = img.Reduce(PreviewSide, out scale);
        var bmp = new WriteableBitmap(new PixelSize(small.Width, small.Height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        using (var fb = bmp.Lock())
        {
            int row = small.Width * 4;
            for (int y = 0; y < small.Height; y++) Marshal.Copy(small.Data, y * row, fb.Address + y * fb.RowBytes, row);
        }
        return (bmp, scale);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        BackgroundEdit = null;
        _cancel?.Cancel();
        DisposeCamera();
        _recognition?.BeforeSend.Cancel();
        foreach (var source in Sources)
        {
            source.Preview.Dispose();
            foreach (var doc in source.Docs)
            {
                ForgetRetouch(doc);
                doc.GeometryBitmap?.Dispose();
                doc.BaseResultBitmap?.Dispose();
            }
        }
    }
}
