using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Media.Imaging;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Workspace;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.UI.Report;

/// <summary>pdf_security_gate.check("preview", …) (capability C0): deny by default; a PDF whose inspection failed
/// → INSPECTION_FAILED, one that needs a password → ENCRYPTED_NEEDS_PASSWORD. Encryption without a password,
/// signatures and form fields are allowed (C0 only shows the page). Reasons are the Tk version's Chinese messages
/// (MESSAGES), checked against tools/s412_reference.py; the screen shows ShellText "report.gate.*" instead.</summary>
public static class PreviewGate
{
    public static TextCopyGate.Decision Check(IEnumerable<TextCopyGate.Source> sources)
    {
        var reasons = new List<string>();
        string code = "OK";
        foreach (var s in sources)
        {
            if (s.Kind != "pdf") continue;
            string name = Path.GetFileName(s.Path), next = "", message = "";
            if (s.Error.Length > 0) { next = "INSPECTION_FAILED"; message = $"無法檢查此 PDF 的安全屬性，為安全起見停止：{name}（{s.Error}）"; }
            else if (s.NeedsPassword) { next = "ENCRYPTED_NEEDS_PASSWORD"; message = $"此 PDF 需要開啟密碼；DuplexScanPDF 不處理加密文件：{name}"; }
            if (next.Length == 0) continue;
            if (code == "OK") code = next;
            reasons.Add(message);
        }
        return new(code == "OK", code, reasons, []);
    }
}

/// <summary>What the ⑤ report page gets from the shell (tests replace parts of it through ShellServices.Report).</summary>
public sealed class ReportServices
{
    public required Func<string, string> Text { get; init; }
    public Func<IPdfEngine?> Engine { get; init; } = () => null;
    public Func<string?> EngineProblem { get; init; } = () => null;
    /// <summary>The pages ① holds now (with their rotation and mirroring), or null when ① has none.</summary>
    public Func<IReadOnlyList<PageItem>?> CollectionPages { get; init; } = () => null;
    public Func<bool> IsEnglish { get; init; } = () => false;
    /// <summary>A monotonic clock for the presentation timer (the Tk version's time.monotonic); tests set their own.</summary>
    public Func<TimeSpan> Clock { get; init; } = () => Stopwatch.GetElapsedTime(0);
    /// <summary>Draws one page so that its longest side is about the given pixels; null = the engine's render for a PDF
    /// page and the picture checks of ThumbnailCache for a picture. Called on a worker thread; null result = cannot
    /// draw (the screen says ShellText "report.render.fail").</summary>
    public Func<PageItem, int, Bitmap?>? RenderPage { get; init; }
    internal Func<AlgoHost?> ImageAlgo { get; init; } = () => null;
}

/// <summary>One page of the presentation: a source page, or a temporary blank page (modes_core.BLANK) when
/// <see cref="Page"/> is null. A blank page is never a file.</summary>
public sealed record ReportSlide(PageItem? Page)
{
    public bool IsBlank => Page is null;
}

/// <summary>S4.12 ⑤ 報告／書寫 (modes_ui._open_report_workspace). Opening a source (files or ① 's pages) runs the
/// preview gate and the page list on a worker thread, then starts the presentation (<see cref="Presenting"/>). While
/// presenting, the ink lives only in <see cref="Ink"/>; nothing is saved anywhere, no file is written, and
/// <see cref="Close"/> clears it. The sources are only ever read. Property changes come on the UI thread.
/// Ink points are stored as fractions of the drawn page (D163), widths and the eraser radius stay in screen pixels.
/// Contract and bodies by Claude (D166 B).</summary>
public sealed class ReportViewModel : ViewModelBase, IDisposable
{
    public const string Pen = "pen", Laser = "laser", Eraser = "eraser";

    private readonly ThumbnailCache _thumbnails;
    private List<ReportSlide> _slides = [];
    private List<double> _aspects = [];
    private TempInk _ink = new();
    private bool _busy, _presenting, _disposed, _drawing;
    private string _status = "", _tool = Pen, _colour = TempInk.Red, _timer = "00:00";
    private double _width = TempInk.Thin;
    private int _index;
    private Point? _laser;
    private TimeSpan _started;

    public ReportViewModel(ReportServices services)
    {
        Services = services;
        _thumbnails = new ThumbnailCache(services.Engine, services.ImageAlgo);
    }

    public ReportServices Services { get; }

    /// <summary>The page thumbnails of the strip (memory only).</summary>
    internal ThumbnailCache Thumbnails => _thumbnails;

    public bool Busy
    {
        get => _busy;
        private set { if (Set(ref _busy, value)) Raise(nameof(CanOpenFromCollection)); }
    }
    /// <summary>S6.32 (N3 A): how many times a presentation was opened.</summary>
    public int Finished { get; private set; }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool CanOpenFromCollection => !Busy && !_disposed && Services.CollectionPages() is { Count: > 0 };

    public Task<bool> OpenSources(IReadOnlyList<string> paths, Func<bool>? isViewCurrent = null)
    {
        if (Busy || Presenting || paths.Count == 0) return Task.FromResult(false);
        var files = paths.Select(Path.GetFullPath).ToArray();
        return Open(engine => SourceList.ExpandSources(files, engine), files.Where(IsPdf).ToArray(), isViewCurrent);
    }

    public Task<bool> OpenFromCollection(Func<bool>? isViewCurrent = null)
    {
        if (Busy || Presenting || Services.CollectionPages() is not { Count: > 0 } pages) return Task.FromResult(false);
        var list = pages.ToList();
        return Open(_ => list, list.Where(p => p.Kind == "pdf").Select(p => p.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), isViewCurrent);
    }

    private static bool IsPdf(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>The gate on <paramref name="pdfs"/>, then the pages, on a worker thread; the presentation starts on the
    /// UI thread. Busy is set before the first await.</summary>
    private async Task<bool> Open(Func<IPdfEngine, IReadOnlyList<PageItem>> pages, IReadOnlyList<string> pdfs, Func<bool>? isViewCurrent)
    {
        Busy = true;
        Status = "";
        try
        {
            var result = await Task.Run<(IReadOnlyList<PageItem>? Pages, string Message, List<double> Aspects)>(() =>
            {
                // pictures alone need no PDF engine (they are decoded directly); PDFs do
                var engine = Services.Engine();
                if (engine is null && pdfs.Count > 0)
                    return (null, string.Format(CultureInfo.InvariantCulture, T("report.open.fail"), Services.EngineProblem() ?? "ENGINE_NOT_FOUND"), []);
                engine ??= NoEngine.Instance;
                try
                {
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var facts = pdfs.Where(seen.Add).Select(p => ExportGate.Inspect(engine, p)).ToList();
                    var decision = PreviewGate.Check(facts);
                    if (!decision.Allow)
                    {
                        var first = facts.First(f => f.Kind == "pdf" && (f.Error.Length > 0 || f.NeedsPassword));
                        string key = first.Error.Length > 0 ? "report.gate.inspect" : "report.gate.password";
                        return (null, string.Format(CultureInfo.InvariantCulture, T(key), Path.GetFileName(first.Path)), []);
                    }
                    var list = pages(engine);
                    return list.Count == 0 ? (null, T("report.none"), []) : (list, "", Aspects(list, engine));
                }
                catch (CollectionException ex) when (ex.Code == "ENCRYPTED_NEEDS_PASSWORD")
                {
                    return (null, string.Format(CultureInfo.InvariantCulture, T("report.gate.password"), ex.Detail), []);
                }
                catch (Exception ex) when (ex is CollectionException or EngineException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    Diagnostics.Record(ex);
                    return (null, T("error.read"), []);
                }
            });
            if (_disposed || isViewCurrent?.Invoke() == false) return false;
            if (result.Pages is null)
            {
                Status = result.Message;
                return false;
            }
            Finished++;
            Start(result.Pages, result.Aspects);
            return true;
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Stands in for a missing engine when only pictures are opened (never asked about a PDF then).</summary>
    private sealed class NoEngine : IPdfEngine
    {
        public static readonly NoEngine Instance = new();
        public PdfFacts Inspect(string pdfPath) => throw new EngineException("ENGINE_NOT_FOUND");
        public RenderedPage Render(string pdfPath, int page, int width, int height) => throw new EngineException("ENGINE_NOT_FOUND");
    }

    /// <summary>A4 portrait: a blank page, and any page whose size cannot be read.</summary>
    internal const double A4 = 595.0 / 842.0;

    /// <summary>Width / height of each page as shown (the page's rotation applied), read before anything is drawn so
    /// the ink's fractions never depend on when a picture arrives. Worker thread.</summary>
    private List<double> Aspects(IReadOnlyList<PageItem> pages, IPdfEngine engine)
    {
        var pdfs = new Dictionary<string, PdfFacts?>(StringComparer.OrdinalIgnoreCase);
        var list = new List<double>(pages.Count);
        foreach (var page in pages)
        {
            double w = 0, h = 0;
            try
            {
                if (page.Kind == "pdf")
                {
                    if (!pdfs.TryGetValue(page.Path, out var facts)) pdfs[page.Path] = facts = engine.Inspect(page.Path);
                    if (facts is not null && page.PdfPage >= 0 && page.PdfPage < facts.PageSizes.Count)
                        (w, h) = (facts.PageSizes[page.PdfPage].Width, facts.PageSizes[page.PdfPage].Height);
                }
                else
                {
                    var algo = Services.ImageAlgo() is { } host ? new AlgoOps(host) : null;
                    var image = ImageFactsReader.Read(page.Path, algo);
                    (w, h) = (image.WidthPt, image.HeightPt);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                (w, h) = (0, 0);
            }
            if ((page.PageRotation % 180 + 180) % 180 == 90) (w, h) = (h, w);
            list.Add(w > 0 && h > 0 ? w / h : A4);
        }
        return list;
    }

    /// <summary>Width / height of page <paramref name="index"/> as shown.</summary>
    internal double AspectOf(int index) => index >= 0 && index < _aspects.Count ? _aspects[index] : A4;

    private void Start(IReadOnlyList<PageItem> pages, List<double> aspects)
    {
        _slides = pages.Select(p => new ReportSlide(p)).ToList();
        _aspects = aspects;
        _ink = new TempInk();
        _index = 0;
        _tool = Pen;
        _colour = TempInk.Red;
        _width = TempInk.Thin;
        _laser = null;
        _drawing = false;
        _started = Services.Clock();
        _timer = TempInk.FormatTimer(0);
        _presenting = true;
        RaiseAll();
    }

    // ---------------------------------------------------------------- the presentation
    public bool Presenting => _presenting;
    public IReadOnlyList<ReportSlide> Slides => _slides;
    public int Index => _index;

    public void Jump(int n)
    {
        if (_slides.Count == 0) return;
        int to = Math.Max(0, Math.Min(_slides.Count - 1, n));
        _drawing = false;
        if (to == _index) return;
        _index = to;
        Raise(nameof(Index));
        Raise(nameof(PageText));
        InkChanged?.Invoke();
    }

    public void Go(int delta) => Jump(_index + delta);

    public string Tool => _tool;
    public string Colour => _colour;
    public double Width => _width;

    public void SetColour(string colour)
    {
        _colour = colour;
        SetTool(Pen);
        Raise(nameof(Colour));
    }

    public void SetWidth(bool thick)
    {
        _width = thick ? TempInk.Thick : TempInk.Thin;
        SetTool(Pen);
        Raise(nameof(Width));
        Raise(nameof(ToolText));
    }

    public void ToggleTool(string tool)
    {
        if (tool is not (Laser or Eraser)) { SetTool(Pen); return; }
        SetTool(_tool == tool ? Pen : tool);
    }

    private void SetTool(string tool)
    {
        _drawing = false;
        if (tool != Laser) SetLaser(null);
        if (_tool == tool) return;
        _tool = tool;
        Raise(nameof(Tool));
        Raise(nameof(ToolText));
    }

    private void SetLaser(Point? at)
    {
        if (_laser == at) return;
        _laser = at;
        Raise(nameof(LaserAt));
    }

    public TempInk Ink => _ink;

    private static bool Inside(Point at, Size page) =>
        page.Width > 0 && page.Height > 0 && at.X >= 0 && at.Y >= 0 && at.X <= page.Width && at.Y <= page.Height;

    public void PointerDown(Point at, Size page, bool eraserTip = false)
    {
        _drawing = false;
        if (!_presenting || !Inside(at, page)) return;
        if (eraserTip || _tool == Eraser)
        {
            Erase(at, page);
            return;
        }
        if (_tool == Laser)
        {
            SetLaser(new Point(at.X / page.Width, at.Y / page.Height));
            return;
        }
        _ink.Start(_index, at.X / page.Width, at.Y / page.Height, _colour, _width);
        _drawing = true;
        InkChanged?.Invoke();
    }

    public void PointerMove(Point at, Size page, bool pressed, bool eraserTip = false)
    {
        if (!_presenting) return;
        if (_tool == Laser && !eraserTip)
        {
            SetLaser(Inside(at, page) ? new Point(at.X / page.Width, at.Y / page.Height) : null);
            return;
        }
        if (!pressed || !Inside(at, page)) return;
        if (eraserTip || _tool == Eraser)
        {
            Erase(at, page);
            return;
        }
        if (!_drawing) return;
        _ink.Extend(_index, at.X / page.Width, at.Y / page.Height);
        InkChanged?.Invoke();
    }

    private void Erase(Point at, Size page)
    {
        if (_ink.EraseAt(_index, at.X, at.Y, TempInk.EraseRadius, page.Width, page.Height)) InkChanged?.Invoke();
    }

    public void PointerUp() => _drawing = false;

    public void PointerLeave()
    {
        _drawing = false;
        SetLaser(null);
    }

    public Point? LaserAt => _laser;

    public void Undo()
    {
        if (!_presenting) return;
        _ink.Undo(_index);
        InkChanged?.Invoke();
    }

    public void ClearPage()
    {
        if (!_presenting) return;
        _ink.Clear(_index);
        InkChanged?.Invoke();
    }

    public void InsertBlank()
    {
        if (!_presenting) return;
        int at = _index + 1;
        _ink.InsertPage(at);
        _slides.Insert(at, new ReportSlide(null));
        _aspects.Insert(at, A4);
        Raise(nameof(Slides));
        _index = -1;
        Jump(at);
    }

    public string PageText => _slides.Count == 0 ? "" : string.Format(CultureInfo.InvariantCulture, T("report.page"), _index + 1, _slides.Count);

    public string ToolText => _tool switch
    {
        Laser => T("report.tool.laser"),
        Eraser => T("report.tool.eraser"),
        _ => T(_width == TempInk.Thin ? "report.tool.pen.thin" : "report.tool.pen.thick"),
    };

    public string TimerText => _timer;

    public void Tick()
    {
        if (!_presenting) return;
        Set(ref _timer, TempInk.FormatTimer((Services.Clock() - _started).TotalSeconds), nameof(TimerText));
    }

    public event Action? InkChanged;

    public void Close()
    {
        if (!_presenting && _slides.Count == 0) return;
        _ink.Clear();
        _slides = [];
        _aspects = [];
        _index = 0;
        _laser = null;
        _drawing = false;
        _presenting = false;
        RaiseAll();
        InkChanged?.Invoke();
    }

    /// <summary>Draws a page so its longest side is about <paramref name="side"/> pixels: the drawing on a worker
    /// thread, the bitmap made on the calling (UI) thread. Null when it cannot be drawn.</summary>
    internal async Task<Bitmap?> RenderAsync(PageItem page, int side, Func<bool> stillWanted)
    {
        try
        {
            if (Services.RenderPage is { } render) return await Task.Run(() => stillWanted() ? render(page, side) : null);
            var raw = await Task.Run(() => PagePixels.FromPage(page, side, Services.Engine, Services.ImageAlgo, upscale: true));
            return raw is null || _disposed || !stillWanted() ? null : PagePixels.ToBitmap(raw);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ink.Clear();
        _slides = [];
        _presenting = false;
        _thumbnails.Dispose();
    }

    private string T(string key) => Services.Text(key);
}
