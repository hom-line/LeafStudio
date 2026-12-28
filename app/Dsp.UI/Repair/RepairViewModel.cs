using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Collection;

namespace DuplexScanPDF.Shell.UI.Repair;

/// <summary>State of mode ② "fill gaps and edit". It works on the SAME document as mode ① (D72): the sources, the
/// order options, the output settings and the export are <see cref="Shared"/>'s; this view model adds the
/// supplement folder, the selections, the page operations, the objects and undo / redo.
/// Everything slow runs off the UI thread; tasks finish on the UI thread and never throw (failures end in
/// <see cref="Status"/>). Sources, supplement files and picture files are only read.</summary>
public sealed class RepairViewModel : ViewModelBase, IDisposable
{
    private readonly Func<string, string> _t;
    private readonly Func<string?> _engineProblem;
    private readonly string? _settingsFile;

    private string _supplementFolder = "";
    private List<string> _selectedPages = [];
    private List<string> _selectedSupplement = [];
    private string? _selectedObject;

    private PageObject _style = new("", "", "shape", "rect", "", 0, 0, 0, 0, 0, "#000000", "", 2, "solid", 100, null);

    private bool _busy;
    private string _status = "";

    /// <param name="shared">mode ①'s view model: its <see cref="CollectionViewModel.Document"/> is the document</param>
    /// <param name="settingsFile">where the supplement folder is remembered (JSON, written through a temporary
    /// file); null = not remembered</param>
    /// <param name="algo">the algorithm service (TIFF), or null when it is not running</param>
    public RepairViewModel(CollectionViewModel shared, Func<string, string> text, Func<IPdfEngine?> engine, Func<string?> engineProblem,
        Func<AlgoHost?> algo, string? settingsFile)
    {
        Shared = shared;
        EngineSource = engine;
        AlgoSource = algo;
        _t = text;
        _engineProblem = engineProblem;
        _settingsFile = settingsFile;

        Document.Changed += OnDocumentChanged;
        LoadSettings();
    }

    /// <summary>What the page's canvas uses to draw PDF pages and decode pictures.</summary>
    public Func<IPdfEngine?> EngineSource { get; }
    public Func<AlgoHost?> AlgoSource { get; }

    public CollectionViewModel Shared { get; }
    public DocumentModel Document => Shared.Document;

    // ---- supplement
    public string SupplementFolder => _supplementFolder;

    /// <summary>Lists the folder's supported files (natural order, every PDF page its own item, origin
    /// "supplement") and makes them the document's supplement pages (DocumentModel.SetSupplement: not an undo
    /// step). Choosing a folder always lists all of it, as the Tk version does. An empty or missing folder gives an
    /// empty list and a Status that says so.</summary>
    public async Task SetSupplementFolder(string folder)
    {
        _supplementFolder = folder ?? "";
        SaveSettings();
        Raise(nameof(SupplementFolder));

        if (string.IsNullOrEmpty(_supplementFolder) || !Directory.Exists(_supplementFolder))
        {
            Document.SetSupplement([]);
            Status = _t("repair.status.empty_folder");
            return;
        }

        string dir = _supplementFolder;
        long revision = Document.Revision;
        var eng = EngineSource();

        try
        {
            Busy = true;
            var pages = await Task.Run(() =>
            {
                var files = SourceList.ListSupportedFiles(dir, "");
                if (files.Count == 0) return [];
                return SourceList.ExpandSources(files, eng ?? DummyEngine.Instance, "supplement");
            });

            if (Document.Revision != revision || _supplementFolder != dir) return;
            Document.SetSupplement(pages);
            if (pages.Count == 0)
            {
                Status = _t("repair.status.empty_folder");
            }
            else
            {
                Status = "";
            }
        }
        catch (Exception ex)
        {
            Diagnostics.Record(ex);
            if (Document.Revision != revision || _supplementFolder != dir) return;
            Document.SetSupplement([]);
            Status = _t("error.read");
        }
        finally
        {
            Busy = false;
        }
    }

    // ---- selection
    /// <summary>Uids of the selected document pages (document order). Selecting pages makes the first one the
    /// current page.</summary>
    public IReadOnlyList<string> SelectedPages => _selectedPages;

    public void SelectPages(IReadOnlyList<string> uids)
    {
        var filter = uids.ToHashSet(StringComparer.Ordinal);
        _selectedPages = Document.Pages.Where(p => filter.Contains(p.Uid)).Select(p => p.Uid).ToList();
        Raise(nameof(SelectedPages));

        if (_selectedPages.Count > 0)
        {
            string first = _selectedPages[0];
            int idx = Document.Pages.Select((p, i) => (p, i)).First(t => t.p.Uid == first).i;
            Document.SetCurrentPage(idx + 1);
        }
    }

    public IReadOnlyList<string> SelectedSupplement => _selectedSupplement;

    public void SelectSupplement(IReadOnlyList<string> uids)
    {
        var filter = uids.ToHashSet(StringComparer.Ordinal);
        _selectedSupplement = Document.Supplement.Where(p => filter.Contains(p.Uid)).Select(p => p.Uid).ToList();
        Raise(nameof(SelectedSupplement));
    }

    /// <summary>Id of the selected object on the current page, or null.</summary>
    public string? SelectedObject => _selectedObject;

    public void SelectObject(string? id)
    {
        if (_selectedObject != id)
        {
            _selectedObject = id;
            Raise(nameof(SelectedObject));
            if (id is not null && Document.Objects.FirstOrDefault(o => o.Id == id) is { } obj)
            {
                _style = _style with
                {
                    Stroke = obj.Stroke,
                    Fill = obj.Fill,
                    StrokeWidth = obj.StrokeWidth,
                    StrokeStyle = obj.StrokeStyle,
                    Opacity = obj.Opacity
                };
                Raise(nameof(Style));
            }
        }
    }

    // ---- page operations (each one undo step; see DocumentModel)
    public void MovePages(IReadOnlyList<string> uids, int slot)
    {
        var moved = uids.ToList();
        Document.Move(moved, slot);
        SelectPages(moved);          // the moved pages stay selected (and the first is the current page)
    }

    /// <summary>Inserts the selected supplement pages at <paramref name="slot"/> and clears that selection.</summary>
    public void InsertSupplement(int slot)
    {
        if (_selectedSupplement.Count == 0) return;
        var inserted = _selectedSupplement.ToList();
        if (Document.InsertSupplement(inserted, slot))
        {
            _selectedSupplement.Clear();
            Raise(nameof(SelectedSupplement));
            SelectPages(inserted);   // the inserted pages become the selection, as copies do
        }
    }

    /// <summary>The accessible way: after the current page (slot = current page number).</summary>
    public void InsertSupplementAfterCurrent()
    {
        InsertSupplement(Document.CurrentPage);
    }

    /// <summary>Deletes the selected pages. Refused (Status says why: repair.status.keep_one) when it would leave none.</summary>
    public void DeleteSelected()
    {
        if (_selectedPages.Count == 0) return;
        try
        {
            Document.Delete(_selectedPages);
            _selectedPages.Clear();
            Raise(nameof(SelectedPages));
        }
        catch (CollectionException ex) when (ex.Code == "KEEP_ONE_PAGE")
        {
            Status = _t("repair.status.keep_one");
        }
    }

    /// <summary>Duplicates the selected pages; the copies become the selection.</summary>
    public void DuplicateSelected()
    {
        if (_selectedPages.Count == 0) return;
        var newUids = Document.Duplicate(_selectedPages);
        SelectPages(newUids);
    }

    // ---- objects on the current page
    /// <summary>The style the next shape gets, and what the style setters change on the selected object.</summary>
    public PageObject Style => _style;

    public void SetStroke(string colour)
    {
        _style = _style with { Stroke = colour ?? "" };
        Raise(nameof(Style));
        UpdateSelectedObjectStyle(o => o with { Stroke = colour ?? "" });
    }

    public void SetFill(string colour)
    {
        _style = _style with { Fill = colour ?? "" };
        Raise(nameof(Style));
        UpdateSelectedObjectStyle(o => o with { Fill = colour ?? "" });
    }

    public void SetStrokeWidth(double width)
    {
        _style = _style with { StrokeWidth = width };
        Raise(nameof(Style));
        UpdateSelectedObjectStyle(o => o with { StrokeWidth = width });
    }

    public void SetStrokeStyle(string style)
    {
        _style = _style with { StrokeStyle = style ?? "solid" };
        Raise(nameof(Style));
        UpdateSelectedObjectStyle(o => o with { StrokeStyle = style ?? "solid" });
    }

    public void SetOpacity(int opacity)
    {
        _style = _style with { Opacity = opacity };
        Raise(nameof(Style));
        UpdateSelectedObjectStyle(o => o with { Opacity = opacity });
    }

    private void UpdateSelectedObjectStyle(Func<PageObject, PageObject> modify)
    {
        if (_selectedObject is not null && Document.Objects.FirstOrDefault(o => o.Id == _selectedObject) is { } current)
        {
            var updated = modify(current);
            Document.UpdateObject(updated);
        }
    }

    /// <summary>Adds a shape with the current style on the current page and selects it. Returns its id
    /// (null, with Status, when there is no page).</summary>
    public string? AddShape(string shape, double x, double y, double w, double h, IReadOnlyList<ObjectPoint>? points = null)
    {
        if (Document.Pages.Count == 0)
        {
            Status = _t("repair.status.no_page");
            return null;
        }
        int cur = Math.Clamp(Document.CurrentPage, 1, Document.Pages.Count);
        var page = Document.Pages[cur - 1];
        string id = Guid.NewGuid().ToString("N");
        var obj = Style with
        {
            Id = id,
            PageUid = page.Uid,
            Kind = "shape",
            Shape = shape,
            X = x,
            Y = y,
            W = w,
            H = h,
            Points = points,
            Angle = 0
        };
        Document.AddObject(obj);
        SelectObject(id);
        return id;
    }

    /// <summary>Adds a picture in the middle of the current page (its box keeps the picture's proportions and is at
    /// most 40% of the page wide and high) and selects it. The file is checked in the background as a source
    /// picture is; a file that is not a usable picture gives null and a Status that says why.</summary>
    public async Task<string?> AddPicture(string path, Func<bool>? isViewCurrent = null)
    {
        if (Document.Pages.Count == 0)
        {
            Status = _t("repair.status.no_page");
            return null;
        }
        int cur = Math.Clamp(Document.CurrentPage, 1, Document.Pages.Count);
        var page = Document.Pages[cur - 1];
        long revision = Document.Revision;

        var host = AlgoSource();
        var eng = EngineSource();

        try
        {
            Busy = true;
            var (boxW, boxH) = await Task.Run(() =>
            {
                AlgoOps? ops = host is not null ? new AlgoOps(host) : null;
                var picFacts = ImageFactsReader.Read(path, ops);

                double pageW_pt, pageH_pt;
                if (page.Kind == "pdf")
                {
                    if (eng is null) throw new CollectionException("NO_ENGINE");
                    var facts = eng.Inspect(page.Path);
                    var ps = facts.PageSizes[page.PdfPage];
                    bool swap = (page.PageRotation % 180 + 180) % 180 == 90;
                    pageW_pt = swap ? ps.Height : ps.Width;
                    pageH_pt = swap ? ps.Width : ps.Height;
                }
                else
                {
                    var pageFacts = ImageFactsReader.Read(page.Path, ops);
                    bool swap = (page.PageRotation % 180 + 180) % 180 == 90;
                    pageW_pt = swap ? pageFacts.HeightPt : pageFacts.WidthPt;
                    pageH_pt = swap ? pageFacts.WidthPt : pageFacts.HeightPt;
                }

                double rw = picFacts.WidthPt / pageW_pt;
                double rh = picFacts.HeightPt / pageH_pt;
                double maxR = Math.Max(rw, rh);
                if (maxR <= 0) maxR = 1.0;
                double k = 0.4 / maxR;
                return (rw * k, rh * k);
            });

            if (Document.Revision != revision || isViewCurrent?.Invoke() == false) return null;
            string id = Guid.NewGuid().ToString("N");
            var obj = new PageObject(
                Id: id,
                PageUid: page.Uid,
                Kind: "image",
                Shape: "",
                Path: Path.GetFullPath(path),
                X: 0.5,
                Y: 0.5,
                W: boxW,
                H: boxH,
                Angle: 0,
                Stroke: "",
                Fill: "",
                StrokeWidth: 0,
                StrokeStyle: "solid",
                Opacity: 100,
                Points: null
            );

            Document.AddObject(obj);
            SelectObject(id);
            return id;
        }
        catch (Exception ex)
        {
            string errKey = "collection.err." + (ex is CollectionException ce ? ce.Code : "IMAGE_DATA_INVALID");
            string msg = _t(errKey);
            Diagnostics.Record(ex);
            if (Document.Revision != revision || isViewCurrent?.Invoke() == false) return null;
            if (string.IsNullOrEmpty(msg) || msg == errKey) msg = _t("error.read");
            Status = msg;
            return null;
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>A gesture on the canvas ended: store the object's new place, size or angle (one undo step).</summary>
    public void UpdateObject(PageObject changed)
    {
        Document.UpdateObject(changed);
    }

    public void RemoveSelectedObject()
    {
        if (_selectedObject is not null)
        {
            string id = _selectedObject;
            Document.RemoveObject(id);
            SelectObject(null);
        }
    }

    // ---- history
    public bool CanUndo => Document.CanUndo;
    public bool CanRedo => Document.CanRedo;

    public void Undo() => Document.Undo();
    public void Redo() => Document.Redo();
    public void Reset() => Document.Reset();

    // ---- state
    public bool Busy { get => _busy; private set => Set(ref _busy, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }

    public void Dispose()
    {
        Document.Changed -= OnDocumentChanged;
    }

    private void OnDocumentChanged()
    {
        Raise(nameof(CanUndo));
        Raise(nameof(CanRedo));

        var pageUids = Document.Pages.Select(p => p.Uid).ToHashSet(StringComparer.Ordinal);
        if (_selectedPages.RemoveAll(u => !pageUids.Contains(u)) > 0)
        {
            Raise(nameof(SelectedPages));
        }

        var suppUids = Document.Supplement.Select(p => p.Uid).ToHashSet(StringComparer.Ordinal);
        if (_selectedSupplement.RemoveAll(u => !suppUids.Contains(u)) > 0)
        {
            Raise(nameof(SelectedSupplement));
        }

        // the selected object must exist and be on the current page (styles and Remove act on it)
        string? current = Document.Pages.Count > 0 ? Document.Pages[Math.Clamp(Document.CurrentPage, 1, Document.Pages.Count) - 1].Uid : null;
        if (_selectedObject is not null && !Document.Objects.Any(o => o.Id == _selectedObject && o.PageUid == current))
        {
            _selectedObject = null;
            Raise(nameof(SelectedObject));
        }
    }

    private void LoadSettings()
    {
        if (string.IsNullOrEmpty(_settingsFile) || !File.Exists(_settingsFile)) return;
        try
        {
            string json = File.ReadAllText(_settingsFile);
            var node = JsonNode.Parse(json);
            if (node?["SupplementFolder"]?.GetValue<string>() is { } f)
            {
                _supplementFolder = f;
                if (Directory.Exists(f))
                {
                    _ = SetSupplementFolder(f);
                }
            }
        }
        catch { }
    }

    private void SaveSettings()
    {
        if (string.IsNullOrEmpty(_settingsFile)) return;
        try
        {
            string? dir = Path.GetDirectoryName(_settingsFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var node = new JsonObject { ["SupplementFolder"] = _supplementFolder };
            string json = node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            string tmp = _settingsFile + ".tmp." + Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp, json);
            File.Move(tmp, _settingsFile, overwrite: true);
        }
        catch { }
    }

    private sealed class DummyEngine : IPdfEngine
    {
        public static readonly DummyEngine Instance = new();
        public PdfFacts Inspect(string pdfPath) => throw new EngineException("ENGINE_NOT_FOUND");
        public RenderedPage Render(string pdfPath, int page, int width, int height) => throw new EngineException("ENGINE_NOT_FOUND");
    }
}
