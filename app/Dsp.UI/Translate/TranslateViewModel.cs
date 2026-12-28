using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Restore;
using DuplexScanPDF.Shell.UI.Workspace;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.UI.Translate;

// S4.11 part C contract (Claude, 2026-11-20). The signatures, names and doc comments in this file are the contract the
// tests T102/T103 use; the implementing branch fills the bodies (and may add private members) but does not change a
// public signature. Behaviour = translate_ui.py (the Tk window), laid out as spec section 2.

/// <summary>The six outputs of translate_ui.export / export_note / export_pdf, in the order the export segment shows them.</summary>
public enum TranslateOutput { Markdown, Text, Pdf, Mirror, Work, Note }

/// <summary>translate_ui.load_engine_settings / save_engine_settings: <c>translate_engine.json</c> in the shell's data
/// directory. Kind "manual" (type or paste) or "local" (an OpenAI-compatible model on this computer). A missing or
/// unreadable file gives the defaults; unknown kinds and languages fall back to the defaults like the Tk version.</summary>
public sealed record TranslateEngineSettings(string Kind = TranslateEngineSettings.Manual, string Url = LocalChatEngine.DefaultEndpoint,
    string Model = "", string TargetLang = "zh-TW", bool Grow = false)
{
    public const string Manual = "manual", Local = "local", FileName = "translate_engine.json";

    public static TranslateEngineSettings Load(string dataDirectory)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(Path.Combine(dataDirectory, FileName))) is JsonObject data)
            {
                string Value(string key, string fallback) =>
                    data[key]?.ToString() is { Length: > 0 } value ? value : fallback;
                string kind = Value("kind", Manual);
                string lang = Value("target_lang", "zh-TW");
                bool grow = data["grow"]?.GetValueKind() switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.Number => double.TryParse(data["grow"]!.ToJsonString(),
                        System.Globalization.CultureInfo.InvariantCulture, out double n) && n != 0,
                    JsonValueKind.String => data["grow"]!.ToString().Length > 0,
                    JsonValueKind.Array => data["grow"]!.AsArray().Count > 0,
                    JsonValueKind.Object => data["grow"]!.AsObject().Count > 0,
                    _ => false,
                };
                return new(kind == Local ? Local : Manual, Value("url", LocalChatEngine.DefaultEndpoint),
                    Value("model", ""), Languages.Codes.Contains(lang) ? lang : "zh-TW", grow);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    /// <summary>Writes the file (UTF-8, with <c>"uploaded": false</c> as the Tk version). A local URL that
    /// <see cref="LocalChatEngine.CheckLocalUrl"/> refuses throws its <see cref="ModelEngineException"/> and writes nothing.</summary>
    public void Save(string dataDirectory)
    {
        if (Kind == Local) LocalChatEngine.CheckLocalUrl(Url);
        var data = new JsonObject
        {
            ["kind"] = Kind, ["url"] = Url, ["model"] = Model, ["target_lang"] = TargetLang,
            ["grow"] = Grow, ["uploaded"] = false,
        };
        Directory.CreateDirectory(dataDirectory);
        TranslateFiles.WriteText(Path.Combine(dataDirectory, FileName), data.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true, IndentSize = 1,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }));
    }
}

/// <summary>What the translate page needs from outside. The shell fills it (<see cref="ShellServices.Translate"/> lets a
/// test replace parts); every member may be called from a worker thread except <see cref="Text"/>.</summary>
public sealed class TranslateServices
{
    public required Func<string, string> Text { get; init; }
    public required string DataDirectory { get; init; }
    public Func<IPdfEngine?> Engine { get; init; } = () => null;
    public Func<string?> EngineProblem { get; init; } = () => null;
    /// <summary>The engine's text-spans reply of one page (0-based); null = <c>Engine() as DspEngineWorker</c>'s TextSpans.</summary>
    public Func<string, int, JsonObject>? TextSpans { get; init; }
    /// <summary>OCR of one PNG (the algorithm service). Null, or an <see cref="InvalidOperationException"/> from the
    /// call, when the service is not running: "辨識這一頁" then says so (ShellText "translate.ocr.none") and changes nothing.</summary>
    public Func<byte[], OcrResult>? Ocr { get; init; }
    /// <summary>The pages ① holds now (with their rotation and mirroring), or null when ① has none.</summary>
    public Func<IReadOnlyList<PageItem>?> CollectionPages { get; init; } = () => null;
    /// <summary>The translation engine for these settings: manual = null; local = a <see cref="LocalChatEngine"/>.</summary>
    public Func<TranslateEngineSettings, ITranslateEngine?> MakeEngine { get; init; } =
        s => s.Kind == TranslateEngineSettings.Local ? new LocalChatEngine(s.Url, s.Model) : null;
    /// <summary>Models offered by the endpoint ("測試連線"); throws <see cref="ModelEngineException"/> like LocalChatEngine.Models.</summary>
    public Func<TranslateEngineSettings, IReadOnlyList<string>> ListModels { get; init; } = s => new LocalChatEngine(s.Url, s.Model, 10).Models();
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;
    /// <summary>The interface is in English (file name suffixes and fixed texts follow tr()).</summary>
    public Func<bool> IsEnglish { get; init; } = () => false;
    /// <summary>Reserved: where the layout fonts are (TextStyle's fontsFolder). Not used yet: TranslatedPdf.Preview and
    /// Export take no TextStyle, so they always use the default lookup (Codex report and Copilot review, S4.11 C). The
    /// shell never sets it.</summary>
    public string? FontsFolder { get; init; }
    internal Func<AlgoHost?> ImageAlgo { get; init; } = () => null;
}

/// <summary>One paragraph row of the current page: the source (read only) and its translation (editable).</summary>
public sealed record TranslateRow(int Index, Block Block, string Source, string Translation, IReadOnlyList<string> Issues, bool Continued);

/// <summary>S4.11 ④ 全文翻譯 (translate_ui._translate_window). One work at a time. Every slow step (reading the text
/// layer, OCR, translating, preview, export, files, the engine) runs on a worker thread and can be stopped where the
/// Tk version can; the UI thread only applies finished results. One operation at a time (<see cref="Busy"/>), except
/// <see cref="Stop"/>. Each background call sets <see cref="Busy"/> (and <see cref="Translating"/>) before it first
/// awaits, so they are true when the call returns its task; WorkChanged / property changes come on the UI thread.
/// The files the user chose are only ever read; every output is a new file.</summary>
public sealed class TranslateViewModel : ViewModelBase, IDisposable
{
    private sealed record OpenedWork(TranslationWork Work, IReadOnlyList<string> Changed,
        IReadOnlyDictionary<string, PageItem>? CollectionPages = null);
    private sealed record BlockUpdate(int Page, string Id, string Text, string Status, List<string> Issues);
    private sealed record Exported(string Path, JsonObject? Report, bool SourceChanged = false);
    private sealed record PreviewDetails(JsonObject Report, bool Frames, bool Placeholders);
    private sealed class OperationError(string key, params object?[] args) : Exception(key)
    {
        public string Key { get; } = key;
        public object?[] Args { get; } = args;
    }
    private sealed class GateError(string key, TextCopyGate.Decision decision, IReadOnlyList<TextCopyGate.Source> facts)
        : Exception(decision.Code)
    {
        public string Key { get; } = key;
        public TextCopyGate.Decision Decision { get; } = decision;
        public IReadOnlyList<TextCopyGate.Source> Facts { get; } = facts;
    }

    private readonly TranslateServices _services;
    private TranslationWork? _work;
    private string? _workPath;
    private int _pageIndex;
    private bool _busy, _translating, _disposed;
    private Func<string> _status = () => "";
    private TranslateEngineSettings _engineSettings = new();
    private IReadOnlyList<string> _changedSources = [], _lastExport = [];
    private IReadOnlyDictionary<string, PageItem>? _collectionPages;
    private Bitmap? _previewImage;
    private PreviewDetails? _previewDetails;
    private CancellationTokenSource? _translation;

    /// <summary>Longest side of the page pictures handed to OCR and to the scan-page layout (pixels).</summary>
    public const int RenderSide = 2000;

    public TranslateViewModel(TranslateServices services)
    {
        _services = services;
        _ = Run(() => TranslateEngineSettings.Load(services.DataDirectory), ApplySettings, "translate.settings.failed");
    }

    public TranslateServices Services => _services;
    public TranslationWork? Work => _work;
    /// <summary>The work file it was opened from or last saved to, else null.</summary>
    public string? WorkPath => _workPath;
    /// <summary>Title for the header (the work's title), "" with no work.</summary>
    public string DocumentName => Work?.Title ?? "";
    public int PageIndex => _pageIndex;
    public PageWork? CurrentPage => Work is { } work && PageIndex < work.Pages.Count ? work.Pages[PageIndex] : null;
    /// <summary>The current page's translatable paragraphs, in order.</summary>
    public IReadOnlyList<TranslateRow> Rows => CurrentPage?.Translatable().Select((b, i) =>
        new TranslateRow(i, b, b.Text, b.Translation, b.Issues, b.Cont.Length != 0)).ToArray() ?? [];
    /// <summary>translate_ui.page_info for the current page (paragraphs, origin, issues, continuations).</summary>
    public string PageInfo
    {
        get
        {
            if (CurrentPage is not { } page) return "";
            var (done, total) = page.Progress();
            var rows = Rows;
            var flagged = rows.Where(r => r.Issues.Count > 0).ToArray();
            string separator = T("punct.semi");
            string info = T("translate.info", T("translate.page.n", PageIndex + 1), total, done,
                T("translate.origin." + page.Origin));
            if (flagged.Length > 0)
                info += "\n" + string.Join(separator, flagged.Take(6).Select(r =>
                    T("translate.issue", r.Index + 1, IssueText(r.Issues)))) + (flagged.Length > 6 ? "…" : "");
            var links = rows.Where(r => r.Continued).Select(r => r.Index + 1).ToArray();
            if (links.Length > 0)
                info += "\n" + T("translate.info.links", string.Join(T("punct.list"), links));
            return info;
        }
    }
    /// <summary>Per page: '∅' no paragraphs, '⚠' a paragraph has issues, '✓' all translated, '·' otherwise (refresh_list).</summary>
    public IReadOnlyList<char> PageMarks => Work?.Pages.Select(page =>
    {
        var (done, total) = page.Progress();
        return total == 0 ? '∅' : page.Blocks.Any(b => b.Translatable && b.Issues.Count > 0) ? '⚠'
            : done == total ? '✓' : '·';
    }).ToArray() ?? [];
    /// <summary>"38／120 段" (header progress); "" with no work.</summary>
    public string ProgressText => Work?.Progress() is { } count ? T("translate.progress", count.Done, count.Total) : "";
    public bool Busy => _busy;
    /// <summary>S6.32 (N3 A): how many times opening, OCR, translating or an export ended well (not stopped).</summary>
    public int Finished { get; private set; }
    /// <summary>True while a translation runs (the header shows "停止" in place of the two translate buttons).</summary>
    public bool Translating => _translating;
    public string Status => _status();
    public string TargetLang => Work?.TargetLang ?? EngineSettings.TargetLang;
    public TranslateEngineSettings EngineSettings => _engineSettings;
    /// <summary>The glossary as "原文 = 譯名" lines (translate_ui._translate_glossary_dialog).</summary>
    public string GlossaryText => Work is { } work
        ? string.Join("\n", work.Glossary.Select(pair => $"{pair.Key} = {pair.Value}")) : "";
    /// <summary>True when the translations changed since the last work save or .md export (TranslationWork.Dirty).</summary>
    public bool HasUnsaved => Work?.Dirty == true;
    /// <summary>The changed or missing sources found when the work was opened (exporting PDFs is then refused).</summary>
    public IReadOnlyList<string> ChangedSources => _changedSources;
    /// <summary>The last preview, or null.</summary>
    public Bitmap? PreviewImage => _previewImage;
    /// <summary>translate_ui.calibration_text of the last preview.</summary>
    public string PreviewInfo => _previewDetails is { } detail
        ? JoinReport(detail.Report, 6, detail.Frames ? T("translate.preview.frames") : "",
            detail.Placeholders ? T("translate.preview.placeholders") : "") : "";
    /// <summary>Files written by the last export.</summary>
    public IReadOnlyList<string> LastExport => _lastExport;
    /// <summary>Raised on the UI thread after the work, the page, the rows or the marks change.</summary>
    public event Action? WorkChanged;

    // ------------------------------------------------------------------ opening (replaces the current work; the page asks first when HasUnsaved)
    /// <summary>PDFs and pictures (expand_sources order: each PDF's pages, each picture). The text_copy gate runs on the
    /// PDFs first (ExportGate.Inspect + TextCopyGate.Check); a denied gate opens nothing and the status says why. Then,
    /// in the background, each PDF page's text spans → Paragraphs.SpansToDict → Translator.BuildWork (picture pages
    /// have no text until "辨識這一頁"). Target language from the engine settings.</summary>
    public Task OpenSources(IReadOnlyList<string> paths)
    {
        if (Busy || paths.Count == 0) return Task.CompletedTask;
        string lang = EngineSettings.TargetLang;
        SetStatus("translate.loading");
        return Run(() =>
        {
            var files = paths.Select(Path.GetFullPath).ToArray();
            var engine = CheckTextGate(files.Where(TranslateFiles.IsPdf));
            var pages = SourceList.ExpandSources(files, engine!);
            return Build(pages, lang, engine);
        }, result => ApplyOpened(result, null), "translate.open.failed");
    }
    /// <summary>A <c>.dsptr.json</c> (TranslationWork.FromJson); the gate on its PDF sources; ChangedSources filled.
    /// An unreadable file opens nothing and the status says "無法讀取工作檔：…".</summary>
    public Task OpenWork(string path)
    {
        if (Busy || string.IsNullOrWhiteSpace(path)) return Task.CompletedTask;
        SetStatus("translate.loading");
        return Run(() =>
        {
            TranslationWork work;
            try { work = TranslationWork.FromJson(File.ReadAllText(path)); }
            catch (FormatException) { throw new OperationError("translate.work.format"); }
            CheckTextGate(work.Sources.Select(s => s.Key).Concat(work.Pages.Where(p => p.Kind == "pdf").Select(p => p.Path))
                .Where(path => TranslateFiles.IsPdf(path) && !IsMissing(path)));
            if (!Languages.Codes.Contains(work.TargetLang)) work.TargetLang = "zh-TW";
            // The PDF exporter compares the recorded strings to upper-case hex.
            for (int i = 0; i < work.Sources.Count; i++)
                work.Sources[i] = new(work.Sources[i].Key, work.Sources[i].Value.ToUpperInvariant());
            return new OpenedWork(work, work.ChangedSources(Translator.Sha256File));
        }, result => ApplyOpened(result, path), "translate.work.bad");
    }
    /// <summary>① 's current pages (rotation and mirroring kept), same steps as <see cref="OpenSources"/>.</summary>
    public Task OpenFromCollection()
    {
        if (Busy || Services.CollectionPages() is not { Count: > 0 } pages) return Task.CompletedTask;
        string lang = EngineSettings.TargetLang;
        SetStatus("translate.loading");
        return Run(() =>
        {
            var engine = CheckTextGate(pages.Where(p => p.Kind == "pdf").Select(p => p.Path));
            return Build(pages, lang, engine) with
            {
                CollectionPages = pages.ToDictionary(p => p.Uid, StringComparer.Ordinal),
            };
        }, result => ApplyOpened(result, null), "translate.open.failed");
    }
    public bool CanOpenFromCollection => Services.CollectionPages() is { Count: > 0 };

    // ------------------------------------------------------------------ pages and editing (UI thread, instant)
    public void Select(int pageIndex)
    {
        if (Work is not { } work || pageIndex < 0 || pageIndex >= work.Pages.Count || pageIndex == PageIndex) return;
        _pageIndex = pageIndex;
        ClosePreview();
        NotifyWork();
    }
    /// <summary>Sets one paragraph's translation (row index on the current page); marks the work Dirty when it changed.</summary>
    public void SetTranslation(int rowIndex, string text) => EditTranslation(rowIndex, text, trim: true);
    /// <summary>Changes the work's target language and saves it in the engine settings (on_lang).</summary>
    public void SetTargetLang(string code)
    {
        if (Busy || !Languages.Codes.Contains(code) || code == TargetLang) return;
        var work = Work;
        _ = SaveSettingsInBackground(EngineSettings with { TargetLang = code }, () =>
        {
            if (work is not null) work.TargetLang = code;
            ClosePreview();
            NotifyWork();
        });
    }
    /// <summary>Checks and saves the engine settings (translate_ui save): a refused URL leaves everything unchanged and
    /// puts the ENGINE_MESSAGES text in <see cref="Status"/>; returns whether it was saved.</summary>
    public bool SaveEngine(TranslateEngineSettings settings)
    {
        if (Busy || _disposed) return false;
        try
        {
            ApplySettings(PersistSettings(settings));
            SetStatus("translate.engine.saved");
            return true;
        }
        catch (Exception ex)
        {
            ReportError(ex, "translate.settings.failed");
            return false;
        }
    }
    /// <summary>"測試連線" in the background: the models offered, or the reason in <see cref="Status"/> (empty list).</summary>
    public async Task<IReadOnlyList<string>> TestEngine(TranslateEngineSettings settings)
    {
        if (Busy) return [];
        IReadOnlyList<string> models = [];
        SetStatus("translate.engine.connecting");
        await Run(() =>
        {
            LocalChatEngine.CheckLocalUrl(settings.Url);
            return Services.ListModels(settings);
        }, result =>
        {
            models = result;
            SetStatus("translate.engine.models", result.Count);
        }, "translate.engine.failed");
        return models;
    }
    /// <summary>Checks.ParseGlossary of the text into the work's glossary; Dirty when it changed.</summary>
    public void SetGlossary(string text)
    {
        if (Busy || Work is not { } work) return;
        var glossary = Checks.ParseGlossary(text);
        if (!work.Glossary.SequenceEqual(glossary))
        {
            work.Glossary = glossary;
            work.Dirty = true;
            Raise(nameof(GlossaryText));
            Raise(nameof(HasUnsaved));
        }
        SetStatus("translate.glossary.saved", glossary.Count);
    }

    // ------------------------------------------------------------------ background work
    /// <summary>D159 B: OCR of the current page (rendered at most <see cref="RenderSide"/> px) through
    /// <see cref="TranslateServices.Ocr"/>, Paragraphs.BlocksFromOcr into the page (origin "ocr"), continuations linked
    /// again. Without the service the status says so and nothing changes.</summary>
    public Task OcrThisPage()
    {
        if (Busy || Work is not { } work || CurrentPage is not { } page) return Task.CompletedTask;
        if (Services.Ocr is not { } recognize)
        {
            SetStatus("translate.ocr.none");
            return Task.CompletedTask;
        }
        int pageNo = PageIndex + 1;
        return Run(() =>
        {
            using var png = new MemoryStream();
            ImageIo.EncodePng(RenderPage(page, page.Kind == "pdf" ? RequireEngine() : null), png);
            OcrResult ocr;
            try { ocr = recognize(png.ToArray()); }
            catch (InvalidOperationException) { throw new OperationError("translate.ocr.none"); }
            var boxes = new JsonArray();
            foreach (var line in ocr.Lines)
            {
                if (line.X.Count < 4 || line.Y.Count < 4) continue;
                var box = new JsonArray();
                for (int i = 0; i < 4; i++) box.Add(new JsonArray(line.X[i], line.Y[i]));
                boxes.Add(new JsonObject { ["text"] = line.Text, ["box"] = box });
            }
            var blocks = Paragraphs.BlocksFromOcr(new JsonObject
            {
                ["width"] = ocr.Width, ["height"] = ocr.Height, ["blocks"] = boxes,
            }, pageNo);
            // Compute links off-thread. Substituting the OCR result can change links across page boundaries.
            var copy = CopyWork(work);
            copy.Pages[pageNo - 1].Blocks = blocks;
            copy.Pages[pageNo - 1].Origin = "ocr";
            copy.Pages[pageNo - 1].Width = ocr.Width;
            copy.Pages[pageNo - 1].Height = ocr.Height;
            Translator.LinkContinuations(copy);
            return (Ocr: ocr, Blocks: blocks, Links: copy.Pages.Select(p => p.Blocks.Select(b => b.Cont).ToArray()).ToArray());
        }, result =>
        {
            page.Origin = "ocr";
            page.Width = result.Ocr.Width;
            page.Height = result.Ocr.Height;
            page.Blocks = result.Blocks;
            page.Obstacles = [];
            for (int i = 0; i < work.Pages.Count; i++)
                for (int j = 0; j < work.Pages[i].Blocks.Count; j++)
                    work.Pages[i].Blocks[j].Cont = result.Links[i][j];
            work.Dirty = true;
            ClosePreview();
            Finished++;
            SetStatus("translate.ocr.done", page.Translatable().Count);
            NotifyWork();
        }, "translate.ocr.failed");
    }
    /// <summary>"翻譯全部": Translator.TranslateWork from the first page with the engine of the settings (manual: the
    /// status says to choose an engine). Rows and marks update as paragraphs finish.</summary>
    public Task TranslateAll() => StartTranslation(null);
    /// <summary>"先翻這一頁": the same, starting at the current page (Translator.TranslateWork firstPage).</summary>
    public Task TranslateThisPage() => StartTranslation(PageIndex);
    /// <summary>Stops the running translation after the paragraph in progress; the task of TranslateAll ends soon after.</summary>
    public void Stop() => _translation?.Cancel();
    /// <summary>The current page's layout preview (TranslatedPdf.Preview; placeholders = Translator.WithPlaceholders,
    /// not saved). Layout <see cref="PageLayout.Translated"/> or <see cref="PageLayout.Mirror"/>.</summary>
    public Task Preview(string layout = PageLayout.Translated, bool frames = true, bool placeholders = false)
    {
        if (Busy || Work is not { } work || CurrentPage is not { } page) return Task.CompletedTask;
        int index = PageIndex;
        bool grow = EngineSettings.Grow;
        return Run(() =>
        {
            var engine = RequireEngine();
            var source = placeholders ? Translator.WithPlaceholders(work) : work;
            var (image, report) = TranslatedPdf.Preview(source, index, engine, layout,
                p => RenderPage(p, engine), allowGrow: grow, frames: frames);
            using var png = new MemoryStream();
            ImageIo.EncodePng(image, png);
            png.Position = 0;
            return (Image: new Bitmap(png), Report: report);
        }, result =>
        {
            if (!ReferenceEquals(CurrentPage, page))
            {
                result.Image.Dispose();
                return;
            }
            ClosePreview();
            _previewDetails = new(result.Report, frames, placeholders);
            _previewImage = result.Image;
            Raise(nameof(PreviewInfo));
            Raise(nameof(PreviewImage));
            SetStatus(() => "");
        }, "translate.preview.failed", discard: result => result.Image.Dispose());
    }
    /// <summary>translate_ui ask_save's initial name, in the folder of the first source: work title + suffix + ext
    /// (<c>_翻譯工作稿.md</c>, <c>_譯文.txt</c>, <c>_翻譯.pdf</c>, <c>_翻譯對照.pdf</c>, <c>.dsptr.json</c>, <c>.dspnote.zip</c>;
    /// the suffix in English when <see cref="TranslateServices.IsEnglish"/>, as tr() does).</summary>
    public string SuggestedPath(TranslateOutput kind)
    {
        if (Work is not { } work) return "";
        string stem = work.Title;
        foreach (char invalid in Path.GetInvalidFileNameChars()) stem = stem.Replace(invalid, '_');
        string suffix = kind is TranslateOutput.Work or TranslateOutput.Note ? "" : T("translate.suffix." + TranslatePage.Names.OutputKey(kind));
        string file = stem + suffix + TranslateFiles.Extension(kind);
        string? folder = work.Sources.Count > 0 ? Path.GetDirectoryName(work.Sources[0].Key) : null;
        return string.IsNullOrEmpty(folder) ? file : Path.Combine(folder, file);
    }
    /// <summary>Writes one output in the background, as translate_ui export: a path equal to a source is refused
    /// ("不能覆蓋來源文件。"); .md / .txt / work are written through a temporary file and replace the chosen path (the
    /// save picker already asked); the work and note extensions are enforced; PDFs check changed sources and the
    /// export_new gate first, then a free name (free_output_name) when the path exists, TranslatedPdf.Export with
    /// EngineSources and the grow setting, and a warning when a source changed during the export; the note package a
    /// free name and TranslatedPdf.ExportNotePackage. .md and the work file clear Dirty; the work file sets WorkPath.
    /// The status carries the Tk message (已匯出… / the reason).</summary>
    public Task Export(TranslateOutput kind, string path)
    {
        if (Busy || Work is not { } work || string.IsNullOrWhiteSpace(path)) return Task.CompletedTask;
        bool grow = EngineSettings.Grow;
        _lastExport = [];
        Raise(nameof(LastExport));
        return Run(() => WriteExport(work, kind, path, grow), result =>
        {
            Finished++;
            _lastExport = [result.Path];
            Raise(nameof(LastExport));
            if (kind == TranslateOutput.Work)
            {
                _workPath = result.Path;
                Raise(nameof(WorkPath));
            }
            if (kind is TranslateOutput.Markdown or TranslateOutput.Work)
            {
                work.Dirty = false;
                Raise(nameof(HasUnsaved));
            }
            var report = result.Report;
            SetStatus(() => kind switch
            {
                TranslateOutput.Work => T("translate.export.work.done", result.Path),
                TranslateOutput.Note => T("translate.export.note.done", Count(report, "pages"), result.Path),
                TranslateOutput.Pdf or TranslateOutput.Mirror => T("translate.export.pdf.done", Count(report, "pages"), result.Path)
                    + "\n" + JoinReport(report!, 8, result.SourceChanged ? T("translate.export.during") : ""),
                _ => T("translate.export.done", result.Path),
            });
            // S4.13a: translate_ui export_and_record: pages only for the two PDFs (the layout report's count)
            ExportDone?.Invoke(kind, result.Path, kind is TranslateOutput.Pdf or TranslateOutput.Mirror ? Count(report, "pages") : 0, work.Sources.Count);
        }, "translate.export.failed");
    }

    /// <summary>S4.13a spec 2.2: told (UI thread) after an export succeeded: (kind, path, pages, sources). The shell
    /// records every kind but the work file.</summary>
    public Action<TranslateOutput, string, int, int>? ExportDone { get; set; }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        ClosePreview();
    }

    internal string IssueText(IReadOnlyList<string> issues) =>
        string.Join(T("punct.list"), issues.Select(issue => Services.IsEnglish()
            ? Lookup("translate.issue." + issue, issue) : Checks.IssueZh.GetValueOrDefault(issue, issue)));

    internal void ReportPickerError(Exception error) => ReportError(error, "translate.picker.failed");

    internal void EditTranslation(int rowIndex, string text, bool trim)
    {
        if (Busy || Work is not { } work || CurrentPage is not { } page) return;
        var rows = page.Translatable();
        if (rowIndex < 0 || rowIndex >= rows.Count) return;
        text = text.ReplaceLineEndings("\n");
        if (trim) text = text.Trim();
        var block = rows[rowIndex];
        if (block.Translation == text) return;
        block.Translation = text;
        block.Status = string.IsNullOrWhiteSpace(text) ? "todo" : "done";
        block.Issues = [];
        work.Dirty = true;
        NotifyWork();
    }

    internal Task SaveSettingsInBackground(TranslateEngineSettings settings, Action? then = null) =>
        Run(() => PersistSettings(settings), value =>
        {
            ApplySettings(value);
            if (then is not null) then();
            else SetStatus("translate.engine.saved");
        }, "translate.settings.failed");

    internal void ClosePreview()
    {
        if (_previewImage is null) return;
        var bitmap = _previewImage;
        _previewImage = null;
        _previewDetails = null;
        Raise(nameof(PreviewImage));
        Raise(nameof(PreviewInfo));
        bitmap.Dispose();
    }

    private TranslateEngineSettings PersistSettings(TranslateEngineSettings settings)
    {
        settings = settings with { Url = settings.Url.Trim(), Model = settings.Model.Trim() };
        settings.Save(Services.DataDirectory);
        return settings;
    }

    private void ApplySettings(TranslateEngineSettings settings)
    {
        _engineSettings = settings;
        Raise(nameof(EngineSettings));
        Raise(nameof(TargetLang));
    }

    private Task StartTranslation(int? firstPage)
    {
        if (Busy || _disposed || Work is not { Pages.Count: > 0 } work) return Task.CompletedTask;
        var settings = EngineSettings;
        if (settings.Kind != TranslateEngineSettings.Local)
        {
            SetStatus("translate.manual");
            return Task.CompletedTask;
        }

        var stop = new CancellationTokenSource();
        _translation = stop;
        var pending = new ConcurrentQueue<BlockUpdate>();
        void Flush()
        {
            if (_disposed) return;
            bool changed = false;
            while (pending.TryDequeue(out var update))
            {
                var block = work.Pages[update.Page].Blocks.First(b => b.Id == update.Id);
                block.Translation = update.Text;
                block.Status = update.Status;
                block.Issues = update.Issues;
                changed = true;
            }
            if (!changed) return;
            work.Dirty = true;
            NotifyWork();
            var (done, total) = work.Progress();
            SetStatus("translate.running", done, total);
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        timer.Tick += (_, _) => Flush();
        var progress = work.Progress();
        SetStatus("translate.running", progress.Done, progress.Total);
        timer.Start();
        return Run(() =>
        {
            LocalChatEngine.CheckLocalUrl(settings.Url);
            var engine = Services.MakeEngine(settings) ?? throw new OperationError("translate.manual");
            var copy = CopyWork(work);
            return Translator.TranslateWork(copy, engine, firstPage, () => stop.IsCancellationRequested,
                (index, block) => pending.Enqueue(new(index, block.Id, block.Translation, block.Status, [.. block.Issues])));
        }, result =>
        {
            if (stop.IsCancellationRequested) SetStatus("translate.stopped", result.Done);
            else
            {
                Finished++;
                SetStatus("translate.finished", result.Done, result.Flagged);
            }
        }, "translate.engine.failed", translating: true, beforeCompletion: () =>
        {
            timer.Stop();
            Flush();
            _translation = null;
            stop.Dispose();
        });
    }

    private static TranslationWork CopyWork(TranslationWork work) =>
        TranslationWork.FromJson(work.ToJson(DateTimeOffset.UnixEpoch));

    private OpenedWork Build(IReadOnlyList<PageItem> pages, string lang, IPdfEngine? engine)
    {
        if (pages.Count == 0) throw new OperationError("translate.open.empty");
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var readSpans = Services.TextSpans;
        if (readSpans is null && engine is DspEngineWorker worker) readSpans = worker.TextSpans;
        var sources = new List<PageSource>(pages.Count);
        foreach (var page in pages)
        {
            if (!hashes.TryGetValue(page.Path, out string? sha)) hashes[page.Path] = sha = Translator.Sha256File(page.Path);
            JsonObject? dict = null;
            double width = 0, height = 0;
            if (page.Kind == "pdf")
            {
                if (readSpans is null) throw new OperationError("translate.noengine", Services.EngineProblem());
                var reply = readSpans(page.Path, page.PdfPage);
                dict = Paragraphs.SpansToDict(reply);
                width = Number(reply, "width");
                height = Number(reply, "height");
            }
            sources.Add(new PageSource(page.Uid, page.Path, sha, page.Kind, page.PdfPage, dict, width, height,
                Rotation: page.PageRotation / 90, Mirrored: page.MirrorH || page.MirrorV));
        }
        var (work, _) = Translator.BuildWork(Path.GetFileNameWithoutExtension(pages[0].Path), lang, sources);
        return new(work, []);
    }

    private IPdfEngine? CheckTextGate(IEnumerable<string> paths)
    {
        var pdfs = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (pdfs.Length == 0) return null;
        var engine = RequireEngine();
        var facts = pdfs.Select(path => ExportGate.Inspect(engine, path)).ToArray();
        var gate = TextCopyGate.Check(facts);
        if (!gate.Allow)
        {
            throw new GateError("translate.gate.denied", gate, facts);
        }
        return engine;
    }

    private IPdfEngine RequireEngine() =>
        Services.Engine() ?? throw new OperationError("translate.noengine", Services.EngineProblem());

    private static bool IsMissing(string path)
    {
        try { File.GetAttributes(path); }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        return false;
    }

    private string GateReasons(TextCopyGate.Decision gate, IEnumerable<TextCopyGate.Source> facts)
    {
        if (!Services.IsEnglish()) return string.Join("\n", gate.Reasons);
        var reasons = facts.Select(f => (
            Key: f.Error.Length > 0 ? "inspect" : f.NeedsPassword ? "password" : f.Encrypted ? "encrypted" : f.Signatures > 0 ? "signed" : "",
            File: Path.GetFileName(f.Path)));
        if (gate.Code != "SIGNED_DOCUMENT") reasons = reasons.Where(r => r.Key != "signed");
        return string.Join("\n", reasons.Where(r => r.Key.Length > 0).Select(r => T("translate.gate." + r.Key, r.File)));
    }

    private void ApplyOpened(OpenedWork result, string? path)
    {
        Finished++;
        ClosePreview();
        _work = result.Work;
        _workPath = path;
        _collectionPages = result.CollectionPages;
        _changedSources = result.Changed;
        _lastExport = [];
        _pageIndex = 0;
        if (result.Changed.Count > 0) SetStatus("translate.work.changed", string.Join("\n", result.Changed));
        else SetStatus("translate.loaded", Work!.Pages.Count, Work.Progress().Total);
        Raise(nameof(Work));
        Raise(nameof(WorkPath));
        Raise(nameof(ChangedSources));
        Raise(nameof(LastExport));
        Raise(nameof(DocumentName));
        Raise(nameof(TargetLang));
        Raise(nameof(GlossaryText));
        NotifyWork();
    }

    private RgbaImage RenderPage(PageWork page, IPdfEngine? engine)
    {
        var raw = PagePixels.FromPage(GetPageItem(page), RenderSide, () => engine, Services.ImageAlgo)
            ?? throw new OperationError("translate.render.failed", Path.GetFileName(page.Path));
        var rgba = new RgbaImage(raw.Width, raw.Height);
        for (int i = 0; i < raw.Pixels.Length; i += 4)
        {
            int alpha = raw.Pixels[i + 3];
            rgba.Data[i] = Unpremultiply(raw.Pixels[i + 2], alpha);
            rgba.Data[i + 1] = Unpremultiply(raw.Pixels[i + 1], alpha);
            rgba.Data[i + 2] = Unpremultiply(raw.Pixels[i], alpha);
            rgba.Data[i + 3] = (byte)alpha;
        }
        return rgba;
    }

    internal PageItem GetPageItem(PageWork page) => _collectionPages?.GetValueOrDefault(page.PageId) ??
        new PageItem(page.PageId, page.Kind, page.Path, page.PdfPage, PageRotation: page.Rotation * 90, MirrorH: page.Mirrored);

    private static byte Unpremultiply(byte value, int alpha) =>
        alpha is 0 or 255 ? value : (byte)Math.Min(255, (value * 255 + alpha / 2) / alpha);

    private Exported WriteExport(TranslationWork work, TranslateOutput kind, string path, bool grow)
    {
        path = Path.GetFullPath(path);
        CheckOutputPath(work, path);
        if (kind is TranslateOutput.Work or TranslateOutput.Note)
        {
            path = TranslateFiles.EnsureCompoundExtension(path, kind);
            CheckOutputPath(work, path);
        }
        if (kind is TranslateOutput.Pdf or TranslateOutput.Mirror)
        {
            var changed = work.ChangedSources(Translator.Sha256File);
            if (changed.Count > 0) throw new OperationError("translate.export.changed", string.Join("\n", changed));
            var engine = RequireEngine();
            var facts = work.Sources.Select(s => ExportGate.Inspect(engine, s.Key)).ToArray();
            var gate = ExportGate.Check(facts);
            if (!gate.Allow) throw new GateError("translate.export.failed", gate, facts);
            path = TranslateFiles.FreeName(path);
            CheckOutputPath(work, path);
            try
            {
                var report = TranslateFiles.StageNew(path, staging => TranslatedPdf.Export(work, staging, engine,
                    kind == TranslateOutput.Mirror ? PageLayout.Mirror : PageLayout.Translated,
                    p => RenderPage(p, engine), grow, new EngineSources(engine)));
                return new(path, report, work.ChangedSources(Translator.Sha256File).Count > 0);
            }
            catch (TranslatePdfException ex) when (ex.Code == "SOURCES_CHANGED")
            {
                throw new OperationError("translate.export.changed", string.Join("\n", work.ChangedSources(Translator.Sha256File)));
            }
            catch (TranslatePdfException ex) when (ex.Code == "GATE_DENIED")
            {
                throw new OperationError("translate.export.failed", Services.IsEnglish() ? ex.Code : ex.Detail);
            }
        }
        if (kind == TranslateOutput.Note)
        {
            path = TranslateFiles.FreeName(path);
            CheckOutputPath(work, path);
            var engine = work.Pages.Any(p => p.Kind == "pdf") ? RequireEngine() : null;
            var report = TranslateFiles.StageNew(path, staging =>
                TranslatedPdf.ExportNotePackage(work, staging, Services.Now(), p => RenderPage(p, engine)));
            return new(path, report);
        }
        string output = kind switch
        {
            TranslateOutput.Markdown => work.ToMarkdown(Services.Now()),
            TranslateOutput.Work => work.ToJson(Services.Now()),
            _ => work.ToText(),
        };
        TranslateFiles.WriteText(path, output);
        return new(path, null);
    }

    private static void CheckOutputPath(TranslationWork work, string path)
    {
        if (work.Sources.Select(s => s.Key).Concat(work.Pages.Select(p => p.Path))
            .Any(source => string.Equals(Path.GetFullPath(source), path, StringComparison.OrdinalIgnoreCase)))
            throw new OperationError("translate.export.source");
    }

    private string JoinReport(JsonObject report, int maxNotes, params string[] extra)
    {
        var text = new List<string> { Calibration(report) };
        text.AddRange(extra.Where(s => s.Length > 0));
        if (report["notes"] is JsonArray notes)
            text.AddRange(notes.Take(maxNotes).Select(note => LayoutNote(note?.ToString() ?? "")));
        return string.Join("\n", text);
    }

    private string LayoutNote(string note)
    {
        if (!Services.IsEnglish()) return note;
        // The layout contract reports legacy Tk strings. Localize the fixed notes in the display only.
        var patterns = new (string Key, string Pattern)[]
        {
            ("font", @"^找不到 (.+) 字型：字寬用估計值，譯文圖片可能缺字$"),
            ("overflow", @"^(.+)：譯文太長，最小字級 (.+) pt 仍超出原段落$"),
            ("small", @"^(.+)：字級只有 (.+) pt，建議縮短譯文$"),
            ("rotated", @"^第 (\d+) 頁已旋轉或鏡像：這版只放原頁，譯文請看工作稿$"),
        };
        foreach (var (key, pattern) in patterns)
        {
            var match = Regex.Match(note, pattern);
            if (match.Success)
                return T("translate.layoutnote." + key, match.Groups.Values.Skip(1).Select(g => (object?)g.Value).ToArray());
        }
        return T("translate.layoutnote.other");
    }

    private string Calibration(JsonObject report)
    {
        int placed = Count(report, "placed");
        if (placed == 0) return T("translate.calibration.empty");
        var parts = new List<string>
        {
            T("translate.calibration.placed", placed),
            T("translate.calibration.exact", Count(report, "exact")),
        };
        if (Count(report, "scaled") is int scaled && scaled > 0)
            parts.Add(T("translate.calibration.scaled", scaled, Number(report, "min_scale") * 100));
        if (Count(report, "overflow") is int overflow && overflow > 0)
            parts.Add(T("translate.calibration.overflow", overflow));
        if (Count(report, "moved") is int moved && moved > 0)
            parts.Add(T("translate.calibration.moved", moved));
        return string.Join(T("punct.semi"), parts) + T("punct.end");
    }

    private static int Count(JsonObject? json, string key) => (int)Number(json, key);
    private static double Number(JsonObject? json, string key) => json?[key]?.Deserialize<double>() ?? 0;

    private async Task Run<T>(Func<T> process, Action<T> apply, string errorKey, bool translating = false,
        Action? beforeCompletion = null, Action<T>? discard = null)
    {
        if (Busy || _disposed) return;
        Set(ref _translating, translating, nameof(Translating));
        Set(ref _busy, true, nameof(Busy));
        T result = default!;
        Exception? error = null;
        try { result = await Task.Run(process).ConfigureAwait(false); }
        catch (Exception ex) { error = ex; }
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            try
            {
                beforeCompletion?.Invoke();
                if (_disposed)
                {
                    if (error is null) discard?.Invoke(result);
                }
                else if (error is null) apply(result);
                else ReportError(error, errorKey);
            }
            finally
            {
                Set(ref _translating, false, nameof(Translating));
                Set(ref _busy, false, nameof(Busy));
            }
        });
    }

    private void ReportError(Exception error, string errorKey)
    {
        Diagnostics.Record(error);
        SetStatus(() => error switch
        {
            OperationError op => T(op.Key, op.Args),
            GateError gate => T(gate.Key, GateReasons(gate.Decision, gate.Facts)),
            ModelEngineException model => Lookup("translate.engine." + model.Code, T(errorKey, model.Code)),
            _ => T("error.operation"),
        });
    }

    private void NotifyWork()
    {
        Raise(nameof(PageIndex));
        Raise(nameof(CurrentPage));
        Raise(nameof(Rows));
        Raise(nameof(PageInfo));
        Raise(nameof(PageMarks));
        Raise(nameof(ProgressText));
        Raise(nameof(HasUnsaved));
        WorkChanged?.Invoke();
    }

    private void SetStatus(string key, params object?[] args) => SetStatus(() => T(key, args));
    private void SetStatus(Func<string> message) => Set(ref _status, message, nameof(Status));
    private string T(string key, params object?[] args) => args.Length == 0
        ? Services.Text(key) : string.Format(Services.Text(key), args);
    private string Lookup(string key, string fallback) => T(key) is string text && text != key ? text : fallback;
}
