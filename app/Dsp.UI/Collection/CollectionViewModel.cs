using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Shell.UI.Collection;

public enum CollectionOrder { Duplex, Direct }

/// <summary>State of mode ① "collection to PDF": where the sources come from, the page list in output order, the
/// output settings and the export. Kept by the shell while the page is rebuilt (language change).
/// Everything slow (reading folders, asking the engine for page counts, exporting) runs off the UI thread; the
/// returned tasks finish on the UI thread after the properties are updated. Failures never throw out of a task:
/// they end in <see cref="Status"/> (text from ShellText, with the file name when there is one).
/// Sources are only read; the output never replaces a file.</summary>
public sealed class CollectionViewModel : ViewModelBase, IDisposable
{
    private readonly Func<string, string> _t;
    private readonly Func<IPdfEngine?> _engine;
    private readonly Func<string?> _engineProblem;
    private readonly Func<AlgoHost?> _algo;
    private readonly string? _settingsFile;
    private readonly DocumentModel _document = new();

    private string _sourceFolder = "";
    private string _prefix = "";
    private CollectionOrder _order = CollectionOrder.Duplex;
    private bool _allowOdd = false;
    /// <summary>The last load refused an odd page count in duplex order (dsp_core.pages.duplex_reorder). As in the
    /// Tk version this is decided when the order is built from the sources: pages inserted, duplicated or deleted
    /// afterwards (mode ②) do not make the document unexportable.</summary>
    private bool _oddRefused;
    private IReadOnlyList<string> _sourceFiles = [];

    private string _detection = "";

    private string _outputFolder = "";
    private string _outputName = "";
    private string _quality = "off";
    private bool _rasterScans = false;
    private bool _searchableOcr = false;

    private bool _busy = false;
    private string _status = "";
    private (int Done, int Total) _progress = (0, 0);
    private ExportResult? _lastExport = null;
    private WatermarkConfig _watermark = new();
    private HeaderFooterConfig _headerFooter = HeaderFooterConfig.Off;

    private CancellationTokenSource? _cancel;
    private bool _disposed;

    public CollectionViewModel(Func<string, string> text, Func<IPdfEngine?> engine, Func<string?> engineProblem,
        Func<AlgoHost?> algo, string? settingsFile)
    {
        _t = text;
        _engine = engine;
        _engineProblem = engineProblem;
        _algo = algo;
        _settingsFile = settingsFile;

        _document.Changed += OnDocumentChanged;

        string defName = _t("collection.default.filename");
        if (string.IsNullOrWhiteSpace(defName)) defName = "合集.pdf";
        if (!defName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) defName += ".pdf";
        _outputName = defName;

        UpdateDetection(0, 0, false);
        LoadSettings();
    }

    private void OnDocumentChanged()
    {
        UpdateDetection(_sourceFiles.Count, _document.Pages.Count, _oddRefused);
        Raise(nameof(Pages));
        Raise(nameof(ManualOrder));
        Raise(nameof(CanExport));
        Raise(nameof(SelectedIndex));
        PagesChanged?.Invoke();
    }

    // ---- sources
    public string SourceFolder { get => _sourceFolder; private set => Set(ref _sourceFolder, value); }
    public string Prefix { get => _prefix; private set => Set(ref _prefix, value); }
    public CollectionOrder Order { get => _order; private set => Set(ref _order, value); }
    public bool AllowOdd { get => _allowOdd; private set => Set(ref _allowOdd, value); }
    public IReadOnlyList<string> SourceFiles { get => _sourceFiles; private set => Set(ref _sourceFiles, value); }

    // ---- pages
    public IReadOnlyList<PageItem> Pages => _document.Pages;
    public bool ManualOrder => _document.CanUndo;
    public int SelectedIndex => _document.Pages.Count == 0 ? -1 : _document.CurrentPage - 1;
    /// <summary>Made from the counts each time it is read: the page is rebuilt on a language change and reads it again.</summary>
    public string Detection
    {
        get
        {
            if (_detectCounts is not { } c) return _detection;
            string summary = string.Format(System.Globalization.CultureInfo.InvariantCulture, _t("collection.detect.summary"), c.Sources, c.Pages);
            return c.OddRefused ? summary + " " + _t("collection.status.odd") : summary;
        }
        private set => Set(ref _detection, value);
    }
    private (int Sources, int Pages, bool OddRefused)? _detectCounts;
    private string? _reloadNote;

    // ---- output
    public string OutputFolder { get => _outputFolder; private set => Set(ref _outputFolder, value); }
    public string OutputName { get => _outputName; private set => Set(ref _outputName, value); }
    public string Quality { get => _quality; private set => Set(ref _quality, value); }
    public bool RasterScans { get => _rasterScans; private set => Set(ref _rasterScans, value); }
    public bool SearchableOcr { get => _searchableOcr; private set => Set(ref _searchableOcr, value); }

    // ---- state
    public bool Busy
    {
        get => _busy;
        private set { if (Set(ref _busy, value)) Raise(nameof(CanSignExport)); }
    }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public (int Done, int Total) Progress { get => _progress; private set => Set(ref _progress, value); }
    public bool CanExport =>
        !Busy &&
        Pages.Count > 0 &&
        !string.IsNullOrWhiteSpace(OutputFolder) &&
        !string.IsNullOrWhiteSpace(OutputName) &&
        !_oddRefused;

    public ExportResult? LastExport
    {
        get => _lastExport;
        private set { if (Set(ref _lastExport, value)) Raise(nameof(CanSignExport)); }
    }

    /// <summary>S4.3c2 (C-D4 A): "簽署這個檔…" next to the export message opens ③'s signing panel on the file just
    /// exported. Set by the shell; null where there is no ③ (then the button is hidden).</summary>
    public Action<string>? OpenSign { get; set; }
    /// <summary>Whether "簽署這個檔…" can be used: something was exported, the file is still there, nothing is running.</summary>
    public bool CanSignExport => OpenSign is not null && !Busy && LastExport is { } e && File.Exists(e.Path);
    /// <summary>"簽署這個檔…": opens the signing panel on <see cref="LastExport"/>.</summary>
    public void SignExport()
    {
        if (CanSignExport) OpenSign!(LastExport!.Path);
    }

    // ---- S4.3c1: watermark and header / footer (S4_3C_WM_SIGN_SPEC 3.1, 3.2, 4; C-D2 A, C-D3 A)
    /// <summary>The watermark setting as stored. <see cref="WatermarkConfig.ImagePath"/> "" means the built-in Leaf
    /// picture (<see cref="BuiltInWatermark"/>, D88), as the Tk version's "" means its built-in logo.</summary>
    public WatermarkConfig Watermark { get => _watermark; private set { if (Set(ref _watermark, value)) Raise(nameof(WatermarkSummary)); } }
    /// <summary>The header / footer setting as stored (normalized).</summary>
    public HeaderFooterConfig HeaderFooter { get => _headerFooter; private set { if (Set(ref _headerFooter, value)) Raise(nameof(HeaderFooterSummary)); } }
    /// <summary>The built-in watermark picture (D88): Assets\watermark-leaf.png next to the program.</summary>
    public string BuiltInWatermark { get; set; } = Path.Combine(AppContext.BaseDirectory, "Assets", "watermark-leaf.png");
    /// <summary>The shell's language is English (the header / footer summary uses the Tk version's English labels).</summary>
    public Func<bool> IsEnglish { get; set; } = () => false;

    /// <summary>The watermark as the export and the preview use it: the built-in picture filled in.</summary>
    public WatermarkConfig WatermarkForExport => Watermark.ImagePath.Length == 0 ? Watermark with { ImagePath = BuiltInWatermark } : Watermark;

    /// <summary>The export area's watermark line: "未啟用" when off, else picture, colour, opacity, angle and size.
    /// Made each time it is read (the page is rebuilt on a language change).</summary>
    public string WatermarkSummary
    {
        get
        {
            var w = Watermark;
            if (!w.Enabled) return _t("wm.summary.off");
            string source = w.ImagePath.Length == 0 ? _t("wm.builtin") : Path.GetFileName(w.ImagePath);
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, _t("wm.summary"), source,
                _t("wm.color." + w.ColorMode), w.Opacity, w.Angle, w.SizePercent);
        }
    }

    /// <summary>header_footer_ui._hf_refresh: the summary, or "no text yet" when it is on without any text.</summary>
    public string HeaderFooterSummary
    {
        get
        {
            var h = HeaderFooter;
            if (h.Enabled && h.Texts.Count == 0) return _t("hf.no_text");
            return DuplexScanPDF.Collection.HeaderFooter.Summary(h, IsEnglish());
        }
    }

    /// <summary>Stores the watermark setting (normalized) and saves the settings file.</summary>
    public void SetWatermark(WatermarkConfig config)
    {
        Watermark = (config ?? new WatermarkConfig()).Normalized();
        SaveSettings();
    }

    public void SetWatermarkEnabled(bool on) => SetWatermark(Watermark with { Enabled = on });

    /// <summary>Stores the header / footer setting (normalized) and saves the settings file.</summary>
    public void SetHeaderFooter(HeaderFooterConfig config)
    {
        HeaderFooter = (config ?? HeaderFooterConfig.Off).Normalized();
        SaveSettings();
    }

    public void SetHeaderFooterEnabled(bool on) => SetHeaderFooter(HeaderFooter with { Enabled = on });

    /// <summary>header_footer_ui collect(): the setting the dialog's OK makes, or an error text (size or margin out
    /// of range, as the Tk version's warning). Enabled when any place has text. Nothing is stored.</summary>
    public (HeaderFooterConfig? Config, string Error) MakeHeaderFooter(IReadOnlyDictionary<string, string> texts, double size,
        double margin, bool skipFirst, string pages)
    {
        if (!(double.IsFinite(size) && double.IsFinite(margin)))
            return (null, _t("hf.err.numbers"));
        if (size < DuplexScanPDF.Collection.HeaderFooter.MinSize || size > DuplexScanPDF.Collection.HeaderFooter.MaxSize
            || margin < DuplexScanPDF.Collection.HeaderFooter.MinMargin || margin > DuplexScanPDF.Collection.HeaderFooter.MaxMargin)
            return (null, _t("hf.err.range"));
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (place, text) in texts ?? new Dictionary<string, string>())
            if (!string.IsNullOrWhiteSpace(text)) kept[place] = text;
        string key = DuplexScanPDF.Collection.HeaderFooter.PageSets.Contains(pages) ? pages : "all";
        return (new HeaderFooterConfig(kept.Count > 0, kept, size, margin, skipFirst, key).Normalized(), "");
    }

    /// <summary>The settings panels' preview (C-D3): page <paramref name="index"/> (0-based) with
    /// <paramref name="watermark"/> (its "" picture is the built-in one) and <paramref name="headerFooter"/>, longest
    /// side <paramref name="maxSide"/> pixels. Drawn off the UI thread; finishes on it. Never throws: a page that
    /// cannot be drawn gives (null, reason); a missing watermark picture gives the export's message.</summary>
    public Task<(Avalonia.Media.Imaging.Bitmap? Picture, string Problem)> Preview(int index, WatermarkConfig watermark,
        HeaderFooterConfig headerFooter, int maxSide = 900)
    {
        if (index < 0 || index >= Pages.Count)
            return Task.FromResult<(Avalonia.Media.Imaging.Bitmap?, string)>((null, _t("collection.preview.empty")));
        var page = Pages[index];
        int total = Pages.Count;
        var wm = (watermark ?? new WatermarkConfig()).Normalized();
        if (wm.ImagePath.Length == 0) wm = wm with { ImagePath = BuiltInWatermark };
        var hf = (headerFooter ?? HeaderFooterConfig.Off).Normalized();
        string fileName = OutputName;
        var done = new TaskCompletionSource<(Avalonia.Media.Imaging.Bitmap?, string)>();
        Task.Run(() =>
        {
            DuplexScanPDF.Shell.UI.Workspace.RawPixels? raw = null;
            string problem = "";
            try
            {
                raw = DuplexScanPDF.Shell.UI.Workspace.PagePixels.FromPage(page, maxSide, _engine, _algo);
                if (raw is null)
                {
                    problem = _t("collection.preview.unsupported");
                }
                else
                {
                    var eng = _engine() ?? throw new EngineException("ENGINE_NOT_FOUND");
                    var host = _algo();
                    var (w, h) = ExportPreview.DisplayedSize(page, eng, host is null ? null : new AlgoOps(host));
                    using var bmp = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(raw.Width, raw.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul));
                    System.Runtime.InteropServices.Marshal.Copy(raw.Pixels, 0, bmp.GetPixels(), raw.Pixels.Length);
                    using var drawn = ExportPreview.Draw(bmp, w, h, wm, hf, index + 1, total, fileName, "");
                    using var premul = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(drawn.Width, drawn.Height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul));
                    using (var canvas = new SkiaSharp.SKCanvas(premul))
                    {
                        canvas.Clear(SkiaSharp.SKColors.Transparent);
                        canvas.DrawBitmap(drawn, 0, 0);
                    }
                    var px = new byte[premul.Width * premul.Height * 4];
                    System.Runtime.InteropServices.Marshal.Copy(premul.GetPixels(), px, 0, px.Length);
                    raw = new DuplexScanPDF.Shell.UI.Workspace.RawPixels(px, premul.Width, premul.Height);
                }
            }
            catch (Exception ex)
            {
                raw = null;
                problem = Explain(ex);
            }
            Dispatcher.UIThread.Post(() =>
            {
                Avalonia.Media.Imaging.Bitmap? picture = null;
                try
                {
                    if (raw is not null) picture = DuplexScanPDF.Shell.UI.Workspace.PagePixels.ToBitmap(raw);
                }
                catch (Exception ex)
                {
                    problem = Explain(ex);
                }
                done.TrySetResult((picture, problem));
            });
        });
        return done.Task;
    }

    public event Action? PagesChanged;

    /// <summary>S4.2 (D72): the document modes ① and ② share. <see cref="Pages"/> is its page list; MoveUp, MoveDown
    /// and Remove go through it (so they are undo steps); reloading the sources calls its Load; the export takes
    /// its pages and its objects; <see cref="ManualOrder"/> is true when it has anything to undo.</summary>
    public DuplexScanPDF.Collection.DocumentModel Document => _document;

    /// <summary>S4.13a spec 2.2: told (UI thread) when the user loaded sources (<see cref="SetFolder"/>, <see
    /// cref="AddFiles"/>, <see cref="OpenFile"/>) and when an export finished: (kind "open" / "export", path, pages,
    /// sources). The shell records them; reloads caused by the prefix, the order or the odd switch are not told.</summary>
    public Action<string, string, int, int, string>? Activity { get; set; }

    /// <summary>S4.13a: the mode (①②③ key) a record carries, read when the work starts, so navigating away before
    /// it finishes does not change it (Copilot review). Empty when not set.</summary>
    public Func<string>? ActivityMode { get; set; }

    /// <summary>S4.13b (D176 A): the Tesseract languages of the searchable layer, read when an export starts (the
    /// shell gives the chosen OCR preset's; null = AlgoOps.DefaultLanguages). Goes into ExportOptions.OcrLanguages.
    /// Contract (Claude).</summary>
    public Func<string>? OcrLanguages { get; set; }
    internal Func<string, IReadOnlyList<string>>? MissingOcrPacks { get; set; }

    /// <summary>S4.8b2 (D251 A, spec 2.5): the session's background-repair patches (set by the shell, or a test with
    /// its own folder); null: ③ offers no repair. An export holds the patches of its snapshot until it ends; this
    /// view model collects unreferenced ones after an export and after a new document is loaded. ③ calls
    /// <see cref="CollectPatches"/> after its own commits. Contract (Claude).</summary>
    public PatchStore? Patches { get; set; }

    /// <summary>S4.8b2: forgets and deletes the patches no longer referenced by the document, its history or a read
    /// in progress (<see cref="PatchStore.Collect"/>). Nothing when there is no store.</summary>
    public void CollectPatches() => Patches?.Collect(_document.ReferencedPatchAssets());

    private string ModeNow() => ActivityMode?.Invoke() ?? "";

    // ---- actions
    public async Task SetFolder(string folder)
    {
        string mode = ModeNow();
        SourceFolder = folder ?? "";
        SaveSettings();
        await ReloadSourcesAsync();
        ReportOpen(SourceFolder, mode);
    }

    /// <summary>S4.13a: starts over with one file (③ from 最近 or 歷史, as the Tk version's input path for 內容編輯).</summary>
    public async Task OpenFile(string path)
    {
        string mode = ModeNow();
        string full = Path.GetFullPath(path);
        SourceFolder = "";
        SaveSettings();
        _reloadNote = null;
        await ReloadSourcesInternalAsync([full]);
        ReportOpen(full, mode);
    }

    private void ReportOpen(string path, string mode)
    {
        if (_disposed || string.IsNullOrEmpty(path) || _sourceFiles.Count == 0) return;
        Activity?.Invoke("open", path, _document.Pages.Count, _sourceFiles.Count, mode);
    }

    public async Task AddFiles(IReadOnlyList<string> paths)
    {
        string mode = ModeNow();
        SourceFolder = "";
        SaveSettings();
        var supported = new List<string>();
        var unsupported = new List<string>();
        foreach (var p in paths)
        {
            string ext = Path.GetExtension(p).ToLowerInvariant();
            if (SourceList.SupportedInputs.Contains(ext))
            {
                supported.Add(Path.GetFullPath(p));
            }
            else
            {
                unsupported.Add(Path.GetFileName(p));
            }
        }

        // shown once the list is rebuilt (rebuilding clears the previous message)
        _reloadNote = unsupported.Count > 0 ? _t("collection.status.failed") + string.Join("、", unsupported) : null;

        var all = _sourceFiles.Concat(supported).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        all.Sort(NaturalComparer.Instance);
        await ReloadSourcesInternalAsync(all);
        // one file: that file; several: the first one's folder (S4.13a dispatch 1.4)
        if (supported.Count > 0)
            ReportOpen(supported.Count == 1 ? supported[0] : Path.GetDirectoryName(supported[0]) ?? supported[0], mode);
    }

    public Task SetPrefix(string prefix)
    {
        Prefix = prefix ?? "";
        SaveSettings();
        return ReloadSourcesAsync();
    }

    public Task SetOrder(CollectionOrder order)
    {
        Order = order;
        SaveSettings();
        return ReloadSourcesAsync();
    }

    public Task SetAllowOdd(bool allow)
    {
        AllowOdd = allow;
        SaveSettings();
        return ReloadSourcesAsync();
    }

    public void Select(int index)
    {
        if (index < 0 || index >= _document.Pages.Count)
        {
            return;
        }
        _document.SetCurrentPage(index + 1);
    }

    public void MoveUp(int index)
    {
        if (Busy || index <= 0 || index >= _document.Pages.Count) return;
        string uid = _document.Pages[index].Uid;
        _document.Move([uid], index - 1);
    }

    public void MoveDown(int index)
    {
        if (Busy || index < 0 || index >= _document.Pages.Count - 1) return;
        string uid = _document.Pages[index].Uid;
        _document.Move([uid], index + 2);
    }

    public void Remove(int index)
    {
        if (Busy || index < 0 || index >= _document.Pages.Count) return;
        string uid = _document.Pages[index].Uid;
        try
        {
            _document.Delete([uid]);
        }
        catch (CollectionException ex) when (ex.Code == "KEEP_ONE_PAGE")
        {
            Status = _t("repair.status.keep_one");
        }
    }

    public void SetOutput(string folder, string name)
    {
        OutputFolder = folder ?? "";
        string clean = SourceList.SanitizeFileName(name ?? "");
        if (clean.Length > 0 && !clean.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            clean += ".pdf";
        }
        OutputName = clean;
        SaveSettings();
        Raise(nameof(CanExport));
    }

    public void SetQuality(string quality)
    {
        Quality = quality ?? "off";
    }

    public void SetRasterScans(bool on)
    {
        RasterScans = on;
    }

    public void SetSearchableOcr(bool on)
    {
        SearchableOcr = on;
    }

    public Task Export()
    {
        string exportMode = ModeNow();
        if (!CanExport)
        {
            if (_oddRefused)
            {
                Status = _t("collection.status.odd");
            }
            return Task.CompletedTask;
        }

        if (Busy || _disposed) return Task.CompletedTask;

        var eng = _engine();
        if (eng is null)
        {
            Status = _engineProblem() ?? _t("collection.status.noengine");
            return Task.CompletedTask;
        }

        var host = _algo();
        AlgoOps? ops = host is not null ? new AlgoOps(host) : null;
        IOcrEngine? ocr = ops is not null ? new AlgoOcr(ops) : null;

        if (SearchableOcr && ocr is null)
        {
            Status = _t("collection.err.ALGO_NOT_INSTALLED");
            return Task.CompletedTask;
        }
        if (Quality != "off" && ops is null)
        {
            Status = _t("collection.err.ALGO_NOT_INSTALLED");
            return Task.CompletedTask;
        }

        string target = Path.Combine(OutputFolder, OutputName);
        string actualOutput;
        try
        {
            actualOutput = SourceList.FreeOutputName(target);
        }
        catch (Exception ex)
        {
            Status = Explain(ex);
            return Task.CompletedTask;
        }

        var pagesSnapshot = _document.Pages.ToList();
        var objectsSnapshot = _document.Objects.ToList();
        // S4.8b2: the patches this snapshot draws stay on disk until the export ends, whatever the history does
        var patchHold = Patches?.Hold(objectsSnapshot.Where(o => o.IsPatch).Select(o => o.PatchAsset));
        // S4.8b2 (D247 A): pages whose OCR the user checked in ③ get those lines, never a new recognition
        var acceptedOcr = _document.OcrLayers.Count == 0 ? null
            : _document.OcrLayers.ToDictionary(kv => kv.Key, kv => kv.Value.Result, StringComparer.Ordinal);
        // S4.3c1: the watermark (built-in picture filled in) and the header / footer; {fileName} is the output's
        // name, {date} the day of the export (spec 3.2)
        var options = new ExportOptions(Quality, RasterScans, SearchableOcr, OcrLanguages: OcrLanguages?.Invoke() ?? AlgoOps.DefaultLanguages,
            AcceptedOcr: acceptedOcr)
        {
            Watermark = Watermark.Active ? WatermarkForExport : null,
            HeaderFooter = HeaderFooter.Active ? HeaderFooter : null,
            FileName = Path.GetFileName(actualOutput),
            Date = DuplexScanPDF.Collection.HeaderFooter.Today(),
        };

        var cts = new CancellationTokenSource();
        _cancel = cts;
        Busy = true;
        Status = _t("collection.status.exporting");
        Progress = (0, pagesSnapshot.Count);
        Raise(nameof(CanExport));

        var done = new TaskCompletionSource();
        Task.Run(() =>
        {
            // as dsp_core.export: the output folder is made when it is not there yet
            if (Path.GetDirectoryName(actualOutput) is { Length: > 0 } outputFolder) Directory.CreateDirectory(outputFolder);
            var exporter = new CollectionExporter(eng, ops, ocr);
            try
            {
                return exporter.Export(
                    pagesSnapshot,
                    objectsSnapshot,
                    options,
                    actualOutput,
                    progress: (doneCount, totalCount) =>
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (!cts.IsCancellationRequested) Progress = (doneCount, totalCount);
                        });
                    },
                    cancel: cts.Token);
            }
            catch (AlgoException ex) when (ex.Code == "OCR_LANGUAGE_MISSING")
            {
                IReadOnlyList<string>? missing = null;
                try { missing = MissingOcrPacks?.Invoke(options.OcrLanguages); }
                catch (InvalidOperationException) { }
                throw new CollectionException(ex.Code, missing is { Count: > 0 }
                    ? string.Join(", ", missing) : options.OcrLanguages.Replace("+", ", "));
            }
        }, cts.Token).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (_disposed) return;
                var inner = t.Exception?.InnerException;
                if (t.IsCanceled || inner is OperationCanceledException)
                {
                    Status = _t("collection.status.cancelled");
                }
                else if (inner is not null)
                {
                    Status = Explain(inner);
                }
                else if (t.Result is not null)
                {
                    LastExport = t.Result;
                    Status = string.Format(System.Globalization.CultureInfo.InvariantCulture, _t("collection.status.exported"), Path.GetFileName(t.Result.Path), t.Result.Pages);
                    Activity?.Invoke("export", t.Result.Path, t.Result.Pages, _sourceFiles.Count, exportMode);
                }
            }
            finally
            {
                Progress = (0, 0);
                Busy = false;
                if (_cancel == cts) _cancel = null;
                cts.Dispose();
                patchHold?.Dispose();
                if (!_disposed) CollectPatches();
                Raise(nameof(CanExport));
                done.TrySetResult();
            }
        }), TaskScheduler.Default);

        return done.Task;
    }

    public void Cancel() => _cancel?.Cancel();

    public void Dispose()
    {
        _disposed = true;
        _cancel?.Cancel();
    }

    private sealed record ReloadResult(IReadOnlyList<string> Files, IReadOnlyList<PageItem> Pages, bool IsOddRefused);

    private Task ReloadSourcesAsync()
    {
        if (string.IsNullOrEmpty(_sourceFolder) || !Directory.Exists(_sourceFolder))
        {
            return ReloadSourcesInternalAsync([]);
        }
        return ReloadSourcesInternalAsync(null);
    }

    private Task ReloadSourcesInternalAsync(IReadOnlyList<string>? explicitFiles)
    {
        string folder = _sourceFolder;
        string prefix = _prefix;
        CollectionOrder order = _order;
        bool allowOdd = _allowOdd;

        return Background(cancel =>
        {
            cancel.ThrowIfCancellationRequested();
            IReadOnlyList<string> files;
            if (explicitFiles is not null)
            {
                if (prefix.Length > 0)
                {
                    files = explicitFiles.Where(f => Path.GetFileNameWithoutExtension(f).StartsWith(prefix, StringComparison.Ordinal)).ToList();
                }
                else
                {
                    files = explicitFiles;
                }
            }
            else if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            {
                files = SourceList.ListSupportedFiles(folder, prefix);
            }
            else
            {
                files = [];
            }

            cancel.ThrowIfCancellationRequested();
            if (files.Count == 0)
            {
                return new ReloadResult(files, [], false);
            }

            var eng = _engine();
            if (files.Any(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)))
            {
                if (eng is null)
                {
                    throw new EngineException(_engineProblem() ?? "ENGINE_NOT_FOUND");
                }
            }

            var directPages = SourceList.ExpandSources(files, eng ?? DummyEngine.Instance);
            cancel.ThrowIfCancellationRequested();

            IReadOnlyList<PageItem> pages;
            bool isOddRefused = false;

            if (order == CollectionOrder.Direct)
            {
                pages = directPages;
            }
            else
            {
                if (directPages.Count % 2 != 0 && !allowOdd)
                {
                    pages = directPages;
                    isOddRefused = true;
                }
                else
                {
                    pages = SourceList.DuplexReorder(directPages, allowOdd);
                }
            }

            return new ReloadResult(files, pages, isOddRefused);
        }, result =>
        {
            SourceFiles = result.Files;
            _oddRefused = result.IsOddRefused;
            _document.Load(result.Pages, _document.Supplement);
            CollectPatches();
            UpdateDetection(result.Files.Count, _document.Pages.Count, result.IsOddRefused);
            Status = result.Files.Count == 0 ? _t("collection.status.empty") : _reloadNote ?? "";
            _reloadNote = null;
        });
    }

    private Task Background<TR>(Func<CancellationToken, TR> work, Action<TR> apply)
    {
        if (Busy || _disposed) return Task.CompletedTask;
        var cts = new CancellationTokenSource();
        _cancel = cts;
        Busy = true;
        Raise(nameof(CanExport));
        var done = new TaskCompletionSource();
        Task.Run(() => work(cts.Token), cts.Token).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (_disposed) return;
                var inner = t.Exception?.InnerException;
                if (t.IsCanceled || inner is OperationCanceledException)
                {
                    Status = _t("collection.status.cancelled");
                }
                else if (inner is not null)
                {
                    Status = Explain(inner);
                }
                else
                {
                    apply(t.Result);
                }
            }
            finally
            {
                Busy = false;
                if (_cancel == cts) _cancel = null;
                cts.Dispose();
                Raise(nameof(CanExport));
                done.TrySetResult();
            }
        }), TaskScheduler.Default);
        return done.Task;
    }

    private void UpdateDetection(int sourceCount, int pageCount, bool isDuplexOddRefused)
    {
        _detectCounts = (sourceCount, pageCount, isDuplexOddRefused);
        string summary = string.Format(System.Globalization.CultureInfo.InvariantCulture, _t("collection.detect.summary"), sourceCount, pageCount);
        if (isDuplexOddRefused)
        {
            Detection = summary + " " + _t("collection.status.odd");
        }
        else
        {
            Detection = summary;
        }
    }

    private string Explain(Exception ex)
    {
        Diagnostics.Record(ex);
        if (ex is CollectionException { Code: "OCR_LANGUAGE_MISSING", Detail.Length: > 0 } ocr)
            return string.Format(_t("ocr.missing"), ocr.Detail);
        string code = ex switch
        {
            CollectionException c => c.Code,
            EngineException e => e.Code,
            AlgoException a => a.Code,
            UnauthorizedAccessException => "ACCESS_DENIED",
            FileNotFoundException => "SOURCE_NOT_FOUND",
            IOException => "IO_ERROR",
            _ => "",
        };
        string key = "collection.err." + code;
        string text = _t(key);
        string message = text != key ? text : _t("error.operation");
        if (ex is CollectionException { Detail.Length: > 0 } ce)
        {
            return $"{ce.Detail}：{message}";
        }
        return message;
    }

    private void LoadSettings()
    {
        if (string.IsNullOrWhiteSpace(_settingsFile) || !File.Exists(_settingsFile)) return;
        try
        {
            string json = File.ReadAllText(_settingsFile);
            var node = JsonNode.Parse(json);
            if (node is null) return;
            string? folder = (string?)node["SourceFolder"];
            string? prefix = (string?)node["Prefix"];
            string? order = (string?)node["Order"];
            bool? allowOdd = (bool?)node["AllowOdd"];
            string? outFolder = (string?)node["OutputFolder"];

            if (!string.IsNullOrEmpty(folder)) _sourceFolder = folder;
            if (prefix is not null) _prefix = prefix;
            if (order is not null && Enum.TryParse<CollectionOrder>(order, out var o)) _order = o;
            if (allowOdd.HasValue) _allowOdd = allowOdd.Value;
            if (!string.IsNullOrEmpty(outFolder)) _outputFolder = outFolder;
            // S4.3c1: kept with the shell's other ① settings (C-D3); a broken entry falls back to the defaults
            if (node["Watermark"] is JsonObject wm)
            {
                try
                {
                    _watermark = new WatermarkConfig(
                        wm["Enabled"]?.GetValue<bool>() ?? false, (string?)wm["ImagePath"] ?? "", (string?)wm["ColorMode"] ?? "color",
                        (int?)wm["Opacity"] ?? WatermarkConfig.DefaultOpacity, (int?)wm["Angle"] ?? 0,
                        (int?)wm["SizePercent"] ?? WatermarkConfig.DefaultSize).Normalized();
                }
                catch
                {
                    _watermark = new WatermarkConfig();
                }
            }
            if (node["HeaderFooter"] is JsonObject hf)
            {
                try { _headerFooter = DuplexScanPDF.Collection.HeaderFooter.FromJson(hf); }
                catch { _headerFooter = HeaderFooterConfig.Off; }
            }

            if (!string.IsNullOrEmpty(_sourceFolder) && Directory.Exists(_sourceFolder))
            {
                _ = ReloadSourcesAsync();
            }
        }
        catch
        {
            // 檔案壞掉或不存在：用預設值，不丟例外
        }
    }

    private void SaveSettings()
    {
        if (string.IsNullOrWhiteSpace(_settingsFile)) return;
        try
        {
            var dir = Path.GetDirectoryName(_settingsFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var node = new JsonObject
            {
                ["SourceFolder"] = SourceFolder,
                ["Prefix"] = Prefix,
                ["Order"] = Order.ToString(),
                ["AllowOdd"] = AllowOdd,
                ["OutputFolder"] = OutputFolder,
                ["Watermark"] = new JsonObject
                {
                    ["Enabled"] = Watermark.Enabled, ["ImagePath"] = Watermark.ImagePath, ["ColorMode"] = Watermark.ColorMode,
                    ["Opacity"] = Watermark.Opacity, ["Angle"] = Watermark.Angle, ["SizePercent"] = Watermark.SizePercent,
                },
                ["HeaderFooter"] = DuplexScanPDF.Collection.HeaderFooter.ToJson(HeaderFooter),
            };

            string json = node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            string tmp = _settingsFile + ".tmp." + Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp, json);
            File.Move(tmp, _settingsFile, overwrite: true);
        }
        catch
        {
            // 不丟例外
        }
    }

    internal IPdfEngine? GetEngine() => _engine();
    internal AlgoHost? GetAlgo() => _algo();

    private sealed class DummyEngine : IPdfEngine
    {
        public static readonly DummyEngine Instance = new();
        public PdfFacts Inspect(string pdfPath) => throw new EngineException("ENGINE_NOT_FOUND");
        public RenderedPage Render(string pdfPath, int page, int width, int height) => throw new EngineException("ENGINE_NOT_FOUND");
    }
}
