using DuplexScanPDF.Collection;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Repair;

namespace DuplexScanPDF.Shell.UI.Edit;

/// <summary>State of mode ③ "content editing" (S4_3A_EDIT_SPEC 0, 4). It works on the SAME document as ① and ②
/// (D72): sources, output and export are <see cref="Shared"/>'s; shapes, pictures, their style and the selected
/// object are <see cref="Repair"/>'s (② and ③ use one set of tools). This view model adds turning pages, the brush
/// (pen, pencil, highlighter, mosaic), text objects and layers. Every change is one undo step of the shared document.
/// Written by Claude (logic over the tested core); the page (EditPage) is the implementing branch's.</summary>
public sealed partial class EditViewModel : ViewModelBase, IDisposable
{
    /// <summary>The tools: "select" (move, resize, turn objects) or a brush kind.</summary>
    public static readonly IReadOnlyList<string> Tools = ["select", "pen", "pencil", "highlighter", "mosaic"];

    /// <summary>Text families offered (the Tk version's list; system fonts only).</summary>
    public static readonly IReadOnlyList<string> FontFamilies = ["Microsoft JhengHei", "Microsoft YaHei", "Arial", "Consolas", "SimSun"];

    private readonly Func<string, string> _t;
    private readonly Dictionary<string, BrushSettings> _brushes = new(StringComparer.Ordinal)
    {
        ["pen"] = BrushSettings.Default("pen"),
        ["pencil"] = BrushSettings.Default("pencil"),
        ["highlighter"] = BrushSettings.Default("highlighter"),
        ["mosaic"] = BrushSettings.Default("mosaic"),
    };
    private List<string> _selectedPages = [];
    private string _tool = "select";
    private string _status = "";
    private bool _mosaicNoticeShown;
    private string? _recognitionPageUid;

    public EditViewModel(CollectionViewModel shared, RepairViewModel repair, Func<string, string> text)
    {
        Shared = shared;
        Repair = repair;
        _t = text;
        _recognitionPageUid = CurrentPage?.Uid;
        Document.Changed += OnDocumentChanged;
        InitSmartInk();
        OnOcrDocumentChanged();
    }

    public CollectionViewModel Shared { get; }
    public RepairViewModel Repair { get; }
    public DocumentModel Document => Shared.Document;
    /// <summary>S4.3b: the PDF tools of this mode (set by the shell; null without one, e.g. in a test that builds the
    /// view model alone).</summary>
    public PdfToolsViewModel? PdfTools { get; internal set; }

    // ---- pages
    /// <summary>Uids of the selected pages (document order); selecting makes the first one current.</summary>
    public IReadOnlyList<string> SelectedPages => _selectedPages;

    public void SelectPages(IReadOnlyList<string> uids)
    {
        var filter = uids.ToHashSet(StringComparer.Ordinal);
        _selectedPages = Document.Pages.Where(p => filter.Contains(p.Uid)).Select(p => p.Uid).ToList();
        Raise(nameof(SelectedPages));
        if (_selectedPages.Count > 0)
            Document.SetCurrentPage(Document.Pages.ToList().FindIndex(p => p.Uid == _selectedPages[0]) + 1);
    }

    /// <summary>The current page, or null when the document has no pages.</summary>
    public PageItem? CurrentPage => Document.Pages.Count == 0 ? null : Document.Pages[Document.CurrentPage - 1];

    /// <summary>What the turn buttons act on: the selected pages, or the current page when none is selected.</summary>
    public IReadOnlyList<string> TurnTargets => _selectedPages.Count > 0 ? _selectedPages : CurrentPage is { } p ? [p.Uid] : [];

    /// <summary>Turn (90 = clockwise, 270 = counter-clockwise) or mirror ("h", "v") <see cref="TurnTargets"/>, with
    /// their objects; one undo step. Returns the number of pages turned.</summary>
    public int TurnPages(int rotate, string? mirror = null)
    {
        int n = Document.Transform(TurnTargets, rotate, mirror);
        if (n > 0) Status = string.Format(_t("edit.turned"), n);
        return n;
    }

    // ---- brush
    public string Tool => _tool;

    /// <summary>"select" or a brush kind; Esc on the page goes back to "select".</summary>
    public void SetTool(string tool)
    {
        if (!Tools.Contains(tool)) throw new CollectionException("BAD_ARGUMENT", "tool");
        if (_tool == tool) return;
        _tool = tool;
        if (tool != "select")
        {
            MarqueeMode = false;
            CancelEditRepair();
        }
        Raise(nameof(Tool));
        Raise(nameof(Brush));
    }

    /// <summary>The settings of the current brush (the pen's while the tool is "select"); each brush keeps its own.</summary>
    public BrushSettings Brush => _brushes[_tool == "select" ? "pen" : _tool];

    private void Change(Func<BrushSettings, BrushSettings> change)
    {
        string kind = _tool == "select" ? "pen" : _tool;
        _brushes[kind] = change(_brushes[kind]);
        Raise(nameof(Brush));
    }

    public void SetBrushColor(string colour) => Change(b => b with { Color = colour });
    public void SetBrushWidth(double width) => Change(b => b with { Width = Math.Clamp(double.IsFinite(width) ? width : b.Width, 0.2, 24.0) });
    public void SetBrushOpacity(int opacity) => Change(b => b with { Opacity = Math.Clamp(opacity, 0, 100) });
    public void SetBrushMode(bool straight) => Change(b => b with { Mode = straight ? "straight" : "free" });
    /// <summary><see cref="InkOps.SmoothOff"/>, <see cref="InkOps.SmoothNormal"/> or <see cref="InkOps.SmoothStrong"/>.</summary>
    public void SetSmoothing(double strength) => Change(b => b with { Smoothing = Math.Clamp(strength, 0, 1) });
    /// <summary>Simulated (mouse) or real (stylus) pressure for free pen and pencil strokes; on by default.</summary>
    public void SetPressure(bool on) => Change(b => b with { Pressure = on });
    public void SetMosaicStrength(int strength) => Change(b => b with { MosaicStrength = Math.Clamp(strength, 1, 3) });

    /// <summary>A recorder for a stroke that starts at (<paramref name="x"/>, <paramref name="y"/>) (page fractions)
    /// on a page shown at <paramref name="pageWidth"/> x <paramref name="pageHeight"/> pixels.</summary>
    public StrokeRecorder BeginStroke(double x, double y, double timeMs, double pageWidth, double pageHeight, double? stylusPressure = null) =>
        new(x, y, timeMs, pageWidth, pageHeight, Brush.Mode == "straight", stylusPressure);

    /// <summary>Raised the first time a mosaic is made in this session: the page must say that a mosaic only covers
    /// what is under it on screen; the text under it stays in the PDF (S4_3A_EDIT_SPEC E-D2, 5).</summary>
    public event Action? MosaicNotice;

    public bool MosaicNoticeShown => _mosaicNoticeShown;

    /// <summary>The finished stroke becomes an object on the current page (one undo step); its id, or null when it has
    /// no points or the tool is "select". <paramref name="renderWidth"/> x <paramref name="renderHeight"/>: the page
    /// picture's pixels (smoothing works on them, as the Tk version's).
    /// S4.14a (_annot_brush_save, _annot_group_record): the object gets InkStartedMs (Clock() minus the last sample's
    /// time) and InkFinishedMs (Clock()); a free pen or pencil stroke with AutoGroup on joins the previous such stroke's
    /// group when it still exists and InkGroups.ShouldJoin(previous, this, ReferencePageSize(render size), GroupPauseMs),
    /// else gets a new id (Guid "N"); in the same undo step. Any other stroke makes the next one start a new group.</summary>
    public string? EndStroke(StrokeRecorder stroke, double renderWidth, double renderHeight)
    {
        if (_tool == "select" || CurrentPage is not { } page) return null;
        var made = InkOps.Stroke(Guid.NewGuid().ToString("N"), page.Uid, Brush, stroke.Samples, renderWidth, renderHeight);
        if (made is null) return null;
        made = Grouped(made, stroke, renderWidth, renderHeight);
        Document.AddObject(made);
        AnnounceGroup(made);
        if (made.Kind == "mosaic" && !_mosaicNoticeShown)
        {
            _mosaicNoticeShown = true;
            Raise(nameof(MosaicNoticeShown));
            Status = _t("edit.mosaic_notice");
            MosaicNotice?.Invoke();
        }
        return made.Id;
    }

    // ---- text
    /// <summary>A text object in the middle of the current page (one undo step): the box fits the text at
    /// <paramref name="size"/> (Helvetica widths as an estimate, at least 10% of the page width); <paramref name="cover"/>
    /// gives it a white background that hides what is under it (E-D4: also for a new text). Its id, or null for empty
    /// text or no page.</summary>
    public string? AddText(string text, string family, int size, string colour, bool cover)
    {
        if (string.IsNullOrWhiteSpace(text) || CurrentPage is not { } page) return null;
        var (w, h) = TextBox(text, size);
        var o = new PageObject(Guid.NewGuid().ToString("N"), page.Uid, "text", X: 0.5, Y: 0.5, W: w, H: h, Text: text,
            FontFamily: FontFamilies.Contains(family) ? family : FontFamilies[0], FontSize: size, TextColor: colour,
            Background: cover ? "#FFFFFF" : "");
        Document.AddObject(o);
        Repair.SelectObject(o.Id);
        return o.Id;
    }

    /// <summary>Changes a text object's text, font, size, colour and cover (one undo step); false when there is no such text.</summary>
    public bool EditText(string id, string text, string family, int size, string colour, bool cover)
    {
        if (string.IsNullOrWhiteSpace(text) || Document.Objects.FirstOrDefault(o => o.Id == id && o.Kind == "text") is not { } o) return false;
        var (w, h) = TextBox(text, size);
        Document.UpdateObject(o with
        {
            Text = text, FontFamily = FontFamilies.Contains(family) ? family : o.FontFamily, FontSize = size, TextColor = colour,
            Background = cover ? "#FFFFFF" : "", W = Math.Max(o.W, w), H = Math.Max(o.H, h),
        });
        return true;
    }

    /// <summary>A box (page fractions of a 595 x 842 page) for the text at the size: lines x 1.3 x size high, the
    /// longest line wide (CJK characters counted as one em).</summary>
    private static (double W, double H) TextBox(string text, int size)
    {
        var lines = text.Split('\n');
        double em = Math.Clamp(size, 6, 144);
        double longest = lines.Max(l => l.Sum(c => c is >= ' ' and <= '~' ? TextOps.HelveticaWidth(c.ToString(), em) : em));
        return (Math.Clamp((longest + em) / 595.0, 0.1, 1.0), Math.Clamp(lines.Length * em * 1.3 / 842.0 + 0.01, 0.03, 1.0));
    }

    // ---- layers
    /// <summary>The selected object (② and ③ share it) to the "front", "back", one "up" or one "down" among the
    /// current page's objects; one undo step; false when nothing moves.</summary>
    public bool Reorder(string operation)
    {
        if (Repair.SelectedObject is not { } id || CurrentPage is not { } page) return false;
        return Document.Reorder(page.Uid, [id], operation);
    }

    // ---- history (shared)
    public bool CanUndo => Document.CanUndo;
    public bool CanRedo => Document.CanRedo;
    public void Undo() => Document.Undo();
    public void Redo() => Document.Redo();
    public void Reset() => Document.Reset();

    public string Status
    {
        get => _status;
        private set
        {
            _statusRevision++;
            Set(ref _status, value);
        }
    }

    public void Dispose()
    {
        _ocrDisposed = true;
        CancelEditRepair();
        CancelRecognition();
        Document.Changed -= OnDocumentChanged;
        Repair.PropertyChanged -= OnRepairChanged;
    }

    private void OnDocumentChanged()
    {
        string? uid = CurrentPage?.Uid;
        if (_recognitionPageUid != uid)
        {
            _recognitionPageUid = uid;
            ClearMarquee();
        }
        OnOcrDocumentChanged();
        var pageUids = Document.Pages.Select(p => p.Uid).ToHashSet(StringComparer.Ordinal);
        if (_selectedPages.RemoveAll(u => !pageUids.Contains(u)) > 0) Raise(nameof(SelectedPages));
        Raise(nameof(CanUndo));
        Raise(nameof(CanRedo));
        Raise(nameof(CurrentPage));
        Raise(nameof(TurnTargets));
        PruneSelection();
        if (Shared.Patches is { Count: > 0 }) Shared.CollectPatches();
    }
}
