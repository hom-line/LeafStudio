using System.Text.Json;
using Avalonia.Threading;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Restore;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.UI.Edit;

internal readonly record struct OcrBounds(double Left, double Top, double Right, double Bottom)
{
    public (double X, double Y, double W, double H) Centered =>
        ((Left + Right) / 2, (Top + Bottom) / 2, Right - Left, Bottom - Top);

    public bool Intersects(OcrBounds other) =>
        Left < other.Right && Right > other.Left && Top < other.Bottom && Bottom > other.Top;

    public OcrBounds Union(OcrBounds other) => new(Math.Min(Left, other.Left), Math.Min(Top, other.Top),
        Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));
}

internal sealed record EditOcrLine(string Text, double Confidence, IReadOnlyList<(double X, double Y)> Corners)
{
    public OcrBounds Bounds => new(Corners.Min(p => p.X), Corners.Min(p => p.Y), Corners.Max(p => p.X), Corners.Max(p => p.Y));
}

internal sealed record RegionTextDraft(string PageUid, string Version, long Selection, OcrPreset? Preset,
    string Text, IReadOnlyList<EditOcrLine> Lines)
{
    public OcrBounds? SuggestedPosition => Lines.Count == 0 ? null
        : Lines.Select(line => line.Bounds).Aggregate((bounds, line) => bounds.Union(line));
}

public sealed partial class EditViewModel
{
    private sealed record PageRecognition(string Version, OcrPreset Preset, OcrResult Result, IReadOnlyList<EditOcrLine> Lines,
        bool RetainForCorrection = false);

    private sealed class Recognition(long number, PageItem page,
        (double X, double Y, double W, double H)? box, long? selection)
    {
        public long Number { get; } = number;
        public PageItem Page { get; } = page;
        public string? Version { get; set; }
        public IReadOnlyList<PageObject> Patches { get; init; } = [];
        public (double X, double Y, double W, double H)? Box { get; } = box;
        public long? Selection { get; } = selection;
        public CancellationTokenSource BeforeSend { get; } = new();
        public long StartStatusRevision { get; set; }
        public long CancelStatusRevision { get; set; }
    }

    private sealed record RecognitionReply(OcrPreset? Preset = null, OcrResult? Page = null, RegionOcrReply? Region = null,
        string? Code = null, IReadOnlyList<string>? Missing = null);

    private readonly record struct OcrSourceStamp(long Length, long Modified);
    private static readonly OcrSourceStamp MissingOcrSource = new(-1, 0);
    private const int PageOcrSide = 2000;
    private const int PageOcrRetrySide = 1600;
    /// <summary>Tesseract psm 4 for ③'s page OCR (user decision 2026-11-24): psm 3 drops whole lines inside ruled
    /// tables (T174). Copied text of a two-column page may interleave; search positions are unaffected.</summary>
    internal const string PageOcrLayout = "column";
    private const int RegionOcrSide = 2600;
    internal static readonly TimeSpan RegionReplyTimeout = TimeSpan.FromSeconds(150);
    // Current content, the shared undo/redo window and the initial state set the per-page cache size.
    private const int RecognitionVersionLimit = DocumentModel.HistoryLimit + 2;
    private readonly Dictionary<string, List<PageRecognition>> _pageRecognitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Version, string Reason)> _ocrSkips = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (long Revision, OcrSourceStamp Stamp)> _ocrSources = new(StringComparer.Ordinal);
    private PageItem? _ocrLoadedPage;
    private long _ocrSourceRevision;
    private Recognition? _recognition;
    private OcrPreset? _currentOcrPreset;
    private long _requestNumber, _selectionRevision, _statusRevision, _presetRevision;
    private bool _showOcrOverlay = true, _checkingOcrEligibility, _ocrDisposed;
    private EditOcrLine? _selectedOcrLine;
    private OcrResult? _displayedFixedResult;
    private IReadOnlyList<EditOcrLine> _displayedFixedLines = [];

    internal Action<OcrPageImage, Stream, int, CancellationToken>? WriteRecognitionPng { get; set; }
    internal Action? RecognitionCommitQueued { get; set; }
    internal Func<AlgoHost, byte[], (double, double, double, double), string, TimeSpan, CancellationToken, RegionOcrReply>
        SendRegionRecognition { get; set; } = (host, png, box, preset, timeout, cancel) =>
            new AlgoOps(host).OcrRegionLines(png, box, preset, timeout, cancel);

    internal event Action<string>? OcrStatusAnnounced;
    internal OcrPreset CurrentOcrPreset => _currentOcrPreset ?? OcrSettings.Find(OcrSettings.LeafDefaultPreset)!;
    internal bool RecognitionActive => _recognition is { BeforeSend.IsCancellationRequested: false };
    internal bool RegionRecognitionActive => RecognitionActive && _recognition!.Selection.HasValue;
    private bool OcrIdle => !_ocrDisposed && _recognition is null && !_checkingOcrEligibility && _repairJob is null;
    internal bool CanRecognize => OcrIdle && PageOcr is not null && CurrentPage is not null;
    internal bool CanRecognizeRegion => OcrIdle && RecognitionAlgo is not null && RegionTextInfo() is not null;
    internal bool ShowOcrOverlay { get => _showOcrOverlay; set => Set(ref _showOcrOverlay, value); }

    private PageRecognition? CurrentRecognition => CurrentPage is { } page ? RecognitionFor(page.Uid, ContentVersion(page)) : null;

    private PageRecognition? RecognitionFor(string uid, string version) =>
        _pageRecognitions.TryGetValue(uid, out var versions)
            ? versions.Find(result => result.Version == version && result.Preset == CurrentOcrPreset) : null;

    private void RememberRecognition(string uid, PageRecognition recognition)
    {
        if (!_pageRecognitions.TryGetValue(uid, out var versions))
            _pageRecognitions[uid] = versions = [];
        int index = versions.FindIndex(result => result.Version == recognition.Version);
        if (index >= 0)
        {
            if (versions[index].RetainForCorrection) recognition = recognition with { RetainForCorrection = true };
            versions.RemoveAt(index);
        }
        versions.Add(recognition);
        if (versions.Count > RecognitionVersionLimit) versions.RemoveAt(0);
    }

    internal IReadOnlyList<EditOcrLine> VisibleOcrLines
    {
        get
        {
            if (CurrentPage is not { } page) return [];
            if (CurrentRecognition is { Lines.Count: > 0 } recognized) return WithCorrectedLines(page, recognized.Lines);
            var fixedResult = CurrentLayer?.Result;
            if (!ReferenceEquals(_displayedFixedResult, fixedResult))
            {
                _displayedFixedResult = fixedResult;
                _displayedFixedLines = fixedResult is null ? [] : PageLines(fixedResult);
            }
            return WithCorrectedLines(page, _displayedFixedLines);
        }
    }
    internal EditOcrLine? SelectedOcrLine => VisibleOcrLines.Contains(_selectedOcrLine) ? _selectedOcrLine : null;
    internal bool CanApplyOcrLine => OcrIdle && SelectedOcrLine is not null;
    internal bool CanAcceptOcr => OcrIdle && CurrentPage is { } page && CurrentRecognition is { } recognized &&
        SearchableRecognition(page.Uid, recognized.Result) is { Lines.Count: > 0 } searchable &&
        (CurrentLayer is not { } fixedLayer || !SameSearchText(fixedLayer.Result, searchable));
    internal bool CanRemovePageOcr => OcrIdle && CurrentPage is { } page &&
        (Document.OcrLayers.ContainsKey(page.Uid) || _ocrSkips.ContainsKey(page.Uid));
    private PageOcrLayer? CurrentLayer => CurrentPage is { } page &&
        Document.OcrLayers.TryGetValue(page.Uid, out var layer) && MatchesLayer(page, layer, CurrentOcrPreset) ? layer : null;
    internal IReadOnlyList<OcrLine> AcceptedOcrLines => CurrentLayer?.Result.Lines ?? [];

    private static OcrSourceStamp ReadOcrSource(string path)
    {
        try
        {
            var source = new FileInfo(path);
            return source.Exists ? new(source.Length, source.LastWriteTimeUtc.Ticks) : MissingOcrSource;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return MissingOcrSource;
        }
    }

    private OcrSourceStamp CachedOcrSource(string path) =>
        _ocrSources.TryGetValue(path, out var source) ? source.Stamp : MissingOcrSource;

    private string ContentVersion(PageItem page) => ContentVersion(page, CachedOcrSource(page.Path), PagePatches(page.Uid));

    private string OcrEligibilityVersion(PageItem page) => ContentVersion(page, CachedOcrSource(page.Path), []);

    private static string ContentVersion(PageItem page, OcrSourceStamp source, IReadOnlyList<PageObject> patches) => JsonSerializer.Serialize(new
    {
        page.Path, page.Kind, page.PdfPage, page.PageRotation, page.MirrorH, page.MirrorV,
        source.Length, source.Modified,
        CommittedRepairs = patches.Select(p => new { p.PatchAsset, p.X, p.Y, p.W, p.H, p.Angle, p.Opacity }).ToArray(),
    });

    private async Task RefreshOcrSources(IEnumerable<string> paths)
    {
        var unique = paths.Distinct(StringComparer.Ordinal).ToArray();
        if (unique.Length == 0) return;
        long revision = ++_ocrSourceRevision;
        var stamps = await Task.Run(() => unique.Select(path => (Path: path, Stamp: ReadOcrSource(path))).ToArray());
        if (_ocrDisposed) return;
        bool changed = false;
        foreach (var (path, stamp) in stamps)
            changed |= CacheOcrSource(path, stamp, revision);
        if (changed) RefreshOcrContentState();
    }

    private bool CacheOcrSource(string path, OcrSourceStamp stamp, long revision)
    {
        if (_ocrSources.TryGetValue(path, out var previous) && previous.Revision > revision) return false;
        bool changed = CachedOcrSource(path) != stamp;
        _ocrSources[path] = (revision, stamp);
        return changed;
    }

    private bool MatchesLayer(PageItem page, PageOcrLayer layer, OcrPreset preset) =>
        layer.ContentVersion == ContentVersion(page) && layer.Languages == preset.Languages;

    private static bool SameSearchText(OcrResult a, OcrResult b) => ReferenceEquals(a, b) ||
        a.Width == b.Width && a.Height == b.Height && a.Lines.Count == b.Lines.Count &&
        a.Lines.Zip(b.Lines).All(pair => pair.First.Text == pair.Second.Text &&
            pair.First.X.SequenceEqual(pair.Second.X) && pair.First.Y.SequenceEqual(pair.Second.Y));

    private OcrPreset ReadOcrPreset()
    {
        var preset = OcrSettings.Find(PageOcr?.DefaultPreset ?? OcrPreset?.Invoke());
        return preset is { Languages: not null } ? preset : OcrSettings.Find(OcrSettings.LeafDefaultPreset)!;
    }

    internal async Task<bool> RefreshOcrPreset()
    {
        long revision = ++_presetRevision;
        try
        {
            var preset = await Task.Run(ReadOcrPreset);
            if (_ocrDisposed || revision != _presetRevision) return false;
            UpdateOcrPreset(preset);
            return true;
        }
        catch (Exception)
        {
            if (!_ocrDisposed && revision == _presetRevision) ReportOcrStatus(_t("edit.ocr.failed"));
            return false;
        }
    }

    private void UpdateOcrPreset(OcrPreset preset)
    {
        if (_currentOcrPreset == preset) return;
        if (_currentOcrPreset is not null && _recognition is not null) CancelRecognition();
        if (_currentOcrPreset is not null && _repairJob?.Draft.Preset is not null) CancelEditRepair();
        _currentOcrPreset = preset;
        Raise(nameof(CurrentOcrPreset));
        RaiseOcrState();
    }

    private void RaiseOcrState()
    {
        Raise(nameof(RecognitionActive));
        Raise(nameof(EditRepairActive));
        Raise(nameof(CanRecognize));
        Raise(nameof(CanRecognizeRegion));
        Raise(nameof(VisibleOcrLines));
        Raise(nameof(SelectedOcrLine));
        Raise(nameof(CanApplyOcrLine));
        Raise(nameof(AcceptedOcrLines));
        Raise(nameof(CanAcceptOcr));
        Raise(nameof(CanRemovePageOcr));
    }

    internal void SelectOcrLine(EditOcrLine? line)
    {
        if (_selectedOcrLine == line) return;
        _selectedOcrLine = line is not null && VisibleOcrLines.Contains(line) ? line : null;
        Raise(nameof(SelectedOcrLine));
        Raise(nameof(CanApplyOcrLine));
    }

    private void OnOcrDocumentChanged()
    {
        var page = CurrentPage;
        if (!ReferenceEquals(_ocrLoadedPage, page))
        {
            _ocrLoadedPage = page;
            if (page is not null) _ = RefreshOcrSources([page.Path]);
        }
        RefreshOcrContentState();
    }

    private void RefreshOcrContentState()
    {
        if (_repairJob is { } repair && !RepairDraftCurrent(repair.Draft)) CancelEditRepair();
        if (_recognition is { } job && !IsCurrentPage(job.Page.Uid, job.Version ?? ContentVersion(job.Page)))
            CancelRecognition();
        if (_pageRecognitions.Count > 0 || _ocrSkips.Count > 0)
        {
            var pages = Document.Pages.ToDictionary(page => page.Uid, StringComparer.Ordinal);
            foreach (var (uid, versions) in _pageRecognitions.ToArray())
            {
                if (pages.TryGetValue(uid, out var page))
                {
                    string version = ContentVersion(page);
                    // Ordinary OCR still expires on content changes. Only a successful correction keeps both versions.
                    versions.RemoveAll(result => !result.RetainForCorrection && result.Version != version);
                    if (versions.Count > 0) continue;
                }
                _pageRecognitions.Remove(uid);
            }
            foreach (var (uid, skip) in _ocrSkips.ToArray())
            {
                if (!pages.TryGetValue(uid, out var page) || OcrEligibilityVersion(page) != skip.Version)
                    _ocrSkips.Remove(uid);
            }
        }
        RaiseOcrState();
    }

    private bool IsCurrentPage(string uid, string version) =>
        CurrentPage is { } page && page.Uid == uid && ContentVersion(page) == version;

    internal void CompleteOcrMarquee(double x0, double y0, double x1, double y1, bool append = false)
    {
        if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1)) return;
        var area = (Left: Math.Clamp(Math.Min(x0, x1), 0, 1), Top: Math.Clamp(Math.Min(y0, y1), 0, 1),
            Right: Math.Clamp(Math.Max(x0, x1), 0, 1), Bottom: Math.Clamp(Math.Max(y0, y1), 0, 1));
        int selected = SelectInRect(area.Left, area.Top, area.Right, area.Bottom, append);
        // Object selection keeps its original threshold. OCR checks the rounded crop in input pixels.
        if (selected < 0 && CurrentPage is { } page && area.Right > area.Left && area.Bottom > area.Top)
            SetMarquee(area, page.Uid);
    }

    internal RegionTextDraft? MakeRegionDraft()
    {
        if (CurrentPage is not { } page || MarqueeArea is not { } area || MarqueePageUid != page.Uid) return null;
        var bounds = new OcrBounds(area.Left, area.Top, area.Right, area.Bottom);
        var lines = VisibleOcrLines.Where(line => line.Bounds.Intersects(bounds)).ToArray();
        return new(page.Uid, ContentVersion(page), _selectionRevision, lines.Length > 0 ? CurrentOcrPreset : null,
            string.Join(" ", lines.Select(line => line.Text)), lines);
    }

    internal bool IsCurrentDraft(RegionTextDraft draft) => IsCurrentPage(draft.PageUid, draft.Version) &&
        draft.Selection == _selectionRevision && (draft.Preset is null || draft.Preset == CurrentOcrPreset);

    internal Task RecognizePage() => CanRecognize ? RunRecognition(null, CancellationToken.None) : Task.CompletedTask;

    public Task<RegionOcrResult> OcrRegion(CancellationToken cancel) => RegionTextInfo() is not { } box
        ? Task.FromResult(new RegionOcrResult(null, "REGION_TOO_SMALL"))
        : !OcrIdle || cancel.IsCancellationRequested ? Task.FromResult(new RegionOcrResult(null, "CANCELLED")) : RunRecognition(box, cancel);

    private async Task<RegionOcrResult> RunRecognition((double X, double Y, double W, double H)? box, CancellationToken external)
    {
        if (CurrentPage is not { } page) return new(null, "PAGE_IMAGE_UNAVAILABLE");
        var job = new Recognition(++_requestNumber, page, box, box.HasValue ? _selectionRevision : null) { Patches = PagePatches(page.Uid) };
        using var patchHold = Shared.Patches?.Hold(job.Patches.Select(p => p.PatchAsset));
        _recognition = job;
        using var registration = external.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (_recognition == job) CancelRecognition();
        }));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(job.BeforeSend.Token, external);
        ReportOcrStatus(_t(box.HasValue ? "edit.region.working" : CurrentRecognition is not null ? "edit.ocr.rerunning" : "edit.ocr.running"));
        job.StartStatusRevision = _statusRevision;
        RaiseOcrState();

        long revision = ++_ocrSourceRevision;
        var queued = RecognitionCommitQueued;
        var (reply, version, latestSource) = await Task.Run(() =>
        {
            var source = ReadOcrSource(page.Path);
            string version = ContentVersion(page, source, job.Patches);
            Dispatcher.UIThread.Post(() =>
            {
                if (_ocrDisposed || _recognition != job) return;
                job.Version = version;
                if (CacheOcrSource(page.Path, source, revision)) RefreshOcrContentState();
            });
            var result = Recognize(job, linked.Token);
            return (result, version, ReadOcrSource(page.Path));
        }).ConfigureAwait(false);
        var committed = Dispatcher.UIThread.InvokeAsync(() =>
        {
            bool sourceChanged = !_ocrDisposed && CacheOcrSource(page.Path, latestSource, revision);
            var result = CommitRecognition(job, reply, version,
                external.IsCancellationRequested || version != ContentVersion(page, latestSource, job.Patches));
            if (sourceChanged) RefreshOcrContentState();
            patchHold?.Dispose();
            if (job.Patches.Count > 0) Shared.CollectPatches();
            return result;
        });
        queued?.Invoke();
        return await committed;
    }

    private RecognitionReply Recognize(Recognition job, CancellationToken cancel)
    {
        OcrPreset? preset = null;
        var ocr = PageOcr;
        try
        {
            cancel.ThrowIfCancellationRequested();
            preset = ReadOcrPreset();
            var host = job.Box.HasValue ? RecognitionAlgo?.Invoke() : null;
            if (job.Box.HasValue && host is null || !job.Box.HasValue && ocr is null) return new(preset, Code: "ALGO_NOT_RUNNING");
            var budget = new OcrImageBudget();
            byte[] png;
            try { png = PrepareOcrPng(job, host, job.Box.HasValue ? RegionOcrSide : PageOcrSide, budget, cancel); }
            catch (OcrImageLimitException) when (!job.Box.HasValue)
            {
                png = PrepareOcrPng(job, host, PageOcrRetrySide, budget, cancel);
            }
            cancel.ThrowIfCancellationRequested();
            RecognitionReply reply = job.Box is { } box
                ? new(preset, Region: SendRegionRecognition(host!, png, box, preset.Label, RegionReplyTimeout, cancel))
                : new(preset, Page: ocr!.Recognize(png, preset.Languages!, cancel, PageOcrLayout));
            cancel.ThrowIfCancellationRequested();
            var current = ReadOcrPreset();
            return current == preset ? reply : new(current, Code: "STALE");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return new(preset, Code: "CANCELLED"); }
        catch (OcrImageLimitException) { return new(preset, Code: "OCR_IMAGE_LIMIT"); }
        catch (AlgoException ex)
        {
            IReadOnlyList<string>? missing = null;
            if (ex.Code == "OCR_LANGUAGE_MISSING" && preset?.Languages is { } languages && !cancel.IsCancellationRequested)
            {
                try { missing = ocr?.MissingLanguages(languages); }
                catch (Exception) { }
            }
            return new(preset, Code: ex.Code, Missing: missing);
        }
        catch (CollectionException ex) { return new(preset, Code: ex.Code); }
        catch (Exception) { return new(preset, Code: "OCR_FAILED"); }
    }

    private byte[] PrepareOcrPng(Recognition job, AlgoHost? host, int side, OcrImageBudget budget, CancellationToken cancel)
    {
        // Release the decoded page before copying the bounded PNG into its send buffer.
        MemoryStream output;
        using (var image = PagePixels.ComposeForOcr(job.Page, side, job.Box.HasValue, Shared.GetEngine,
            () => host ?? Shared.GetAlgo(), budget, cancel, job.Patches))
        {
            if (job.Box is { } box && !HasOcrCrop(box, image.Width, image.Height))
                throw new CollectionException("REGION_TOO_SMALL");
            output = new OcrPngBuffer(image.PngCapacity);
            try { (WriteRecognitionPng ?? PagePixels.EncodeOcrPng)(image, output, side, cancel); }
            catch { output.Dispose(); throw; }
        }
        using (output)
        {
            cancel.ThrowIfCancellationRequested();
            int pngBytes = output.Capacity + (int)output.Length;
            budget.Record(pngBytes, pngBytes);
            return output.ToArray();
        }
    }

    internal static bool HasOcrCrop((double X, double Y, double W, double H) box, int width, int height)
    {
        static int Edge(double fraction, int size) => (int)Math.Round(Math.Clamp(fraction, 0, 1) * size);
        return Edge(box.X + box.W / 2, width) - Edge(box.X - box.W / 2, width) >= 5 &&
            Edge(box.Y + box.H / 2, height) - Edge(box.Y - box.H / 2, height) >= 5;
    }

    internal bool CancelRecognition()
    {
        if (!RecognitionActive) return false;
        var job = _recognition!;
        job.BeforeSend.Cancel();
        job.CancelStatusRevision = _statusRevision + 1;
        ReportOcrStatus(_t("edit.ocr.cancel_waiting"));
        RaiseOcrState();
        return true;
    }

    private RegionOcrResult CommitRecognition(Recognition job, RecognitionReply reply, string version, bool externalCancelled)
    {
        if (_recognition != job) return new(null, "CANCELLED");
        _recognition = null;
        bool cancelled = job.BeforeSend.IsCancellationRequested || externalCancelled || reply.Code == "CANCELLED";
        job.BeforeSend.Dispose();
        if (_ocrDisposed) return new(null, "CANCELLED");
        if (cancelled || job.Number != _requestNumber || !IsCurrentPage(job.Page.Uid, version) ||
            job.Selection is { } selection && selection != _selectionRevision)
        {
            long expected = job.CancelStatusRevision == 0 ? job.StartStatusRevision : job.CancelStatusRevision;
            if (_statusRevision == expected)
                ReportOcrStatus(_t("edit.ocr.cancelled"));
            RaiseOcrState();
            return new(null, "CANCELLED");
        }
        if (reply.Preset is { } preset) UpdateOcrPreset(preset);
        if (reply.Code is { } code)
        {
            ReportOcrStatus(DescribeOcrFailure(code, reply.Preset?.Languages, reply.Missing));
            RaiseOcrState();
            return new(null, code);
        }
        if (reply.Region is { } region)
        {
            if (region.Languages.Length > 0 && region.Languages != CurrentOcrPreset.Languages)
            {
                ReportOcrStatus(_t("edit.ocr.stale"));
                RaiseOcrState();
                return new(null, "STALE");
            }
            var recognized = region.Lines.Where(line => !string.IsNullOrWhiteSpace(line.Text) && line.Confidence >= 0.25).ToArray();
            var usable = recognized.Select(line => NormalizeLine(line.Text, line.Confidence, line.Corners, clip: false))
                .OfType<EditOcrLine>();
            var selectionBox = job.Box!.Value;
            var bounds = new OcrBounds(selectionBox.X - selectionBox.W / 2, selectionBox.Y - selectionBox.H / 2,
                selectionBox.X + selectionBox.W / 2, selectionBox.Y + selectionBox.H / 2);
            var (safeLines, partial) = FilterCorrections(job.Page.Uid, usable.Where(line => line.Bounds.Intersects(bounds)).ToArray());
            var lines = WithCorrectedLines(job.Page, safeLines, bounds);
            string value = region.Lines.Count == 0 ? region.Text.Trim() : string.Join(" ", recognized.Select(line => line.Text.Trim()));
            ReportOcrStatus(partial ? _t("edit.ocr.stale") : value.Length == 0 ? EmptyOcrStatus() : lines.Count == 0 ? _t("edit.ocr.no_position")
                : string.Format(_t("edit.ocr.result"), lines.Count, CurrentOcrPreset.Languages));
            RaiseOcrState();
            return value.Length == 0 ? new(null, "OCR_EMPTY") : new(value, null)
            {
                Draft = new(job.Page.Uid, version, job.Selection!.Value, CurrentOcrPreset, value, lines),
            };
        }
        if (reply.Page is { } result)
        {
            var (lines, partial) = FilterCorrections(job.Page.Uid, PageLines(result));
            var safeResult = new OcrResult(result.Width, result.Height, Array.AsReadOnly(lines.Select(line => new OcrLine(
                line.Text, Array.AsReadOnly(line.Corners.Select(point => point.X * result.Width).ToArray()),
                Array.AsReadOnly(line.Corners.Select(point => point.Y * result.Height).ToArray()), line.Confidence)).ToArray()));
            RememberRecognition(job.Page.Uid, new(version, CurrentOcrPreset, safeResult, lines));
            _selectedOcrLine = null;
            ReportOcrStatus(partial ? _t("edit.ocr.stale") : lines.Count == 0 ? EmptyOcrStatus()
                : string.Format(_t("edit.ocr.result"), lines.Count, CurrentOcrPreset.Languages));
        }
        RaiseOcrState();
        return new(null, null);
    }

    internal static IReadOnlyList<EditOcrLine> PageLines(OcrResult result)
    {
        if (result.Width < 1 || result.Height < 1) return [];
        return Array.AsReadOnly(result.Lines.Where(line => !string.IsNullOrWhiteSpace(line.Text) && line.X.Count == 4 && line.Y.Count == 4)
            .Select(line => NormalizeLine(line.Text, line.Confidence,
                line.X.Zip(line.Y, (x, y) => (x / result.Width, y / result.Height)).ToArray(), clip: true))
            .OfType<EditOcrLine>().ToArray());
    }

    private static EditOcrLine? NormalizeLine(string value, double confidence, IReadOnlyList<(double X, double Y)>? points, bool clip)
    {
        if (points?.Count != 4 || points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) return null;
        if (!clip && points.Any(p => p.X is < 0 or > 1 || p.Y is < 0 or > 1)) return null;
        var corners = points.Select(p => (X: Math.Clamp(p.X, 0, 1), Y: Math.Clamp(p.Y, 0, 1))).ToArray();
        double twiceArea = 0;
        for (int i = 0; i < corners.Length; i++)
        {
            var a = corners[i];
            var b = corners[(i + 1) % corners.Length];
            twiceArea += a.X * b.Y - a.Y * b.X;
        }
        return twiceArea != 0 ? new(value.Trim(), confidence, Array.AsReadOnly(corners)) : null;
    }

    private string EmptyOcrStatus() => _t("edit.ocr.empty") + " " + string.Format(_t("edit.ocr.language"), CurrentOcrPreset.Languages);

    private string DescribeOcrFailure(string code, string? languages, IReadOnlyList<string>? missing) => code switch
    {
        "OCR_LANGUAGE_MISSING" => missing is { Count: > 0 }
            ? string.Format(_t("edit.ocr.missing"), string.Join(", ", missing))
            : string.Format(_t("edit.ocr.check_languages"), languages ?? CurrentOcrPreset.Languages),
        "REGION_TOO_SMALL" => _t("edit.ocr.small_region"),
        "PAGE_IMAGE_UNAVAILABLE" => _t("edit.ocr.no_image"),
        "ALGO_NOT_RUNNING" or "ALGO_NOT_INSTALLED" or "ALGO_DEPENDENCY_MISSING" => _t("edit.ocr.no_service"),
        "OCR_UNAVAILABLE" => _t("edit.ocr.no_tesseract"),
        "WORKER_TIMEOUT" => _t("edit.ocr.timeout"),
        "OCR_IMAGE_LIMIT" => _t("edit.ocr.limit"),
        "STALE" => _t("edit.ocr.stale"),
        _ => _t("edit.ocr.failed"),
    };

    private void ReportOcrStatus(string message)
    {
        Status = message;
        OcrStatusAnnounced?.Invoke(message);
    }

    internal async Task AcceptPageOcr()
    {
        if (!CanAcceptOcr || CurrentPage is not { } page || CurrentRecognition is not { } recognized) return;
        _checkingOcrEligibility = true;
        RaiseOcrState();
        try
        {
            string? reason = await Task.Run(() => SearchLayerRefusal(page));
            await RefreshOcrSources([page.Path]);
            if (!await RefreshOcrPreset() || _ocrDisposed || !IsCurrentPage(page.Uid, recognized.Version) || CurrentRecognition != recognized)
                return;
            if (reason is not null)
            {
                _ocrSkips[page.Uid] = (OcrEligibilityVersion(page), reason);
                ReportOcrStatus(_t(reason));
            }
            else
            {
                _ocrSkips.Remove(page.Uid);
                Document.SetOcrLayer(new(page.Uid, recognized.Version, recognized.Preset.Languages!,
                    SearchableRecognition(page.Uid, recognized.Result)));
                ReportOcrStatus(_t("edit.ocr.accepted"));
            }
        }
        finally
        {
            _checkingOcrEligibility = false;
            RaiseOcrState();
        }
    }

    private string? SearchLayerRefusal(PageItem page)
    {
        if (page.Kind != "pdf") return null;
        try
        {
            if (Shared.GetEngine() is not { } engine) return "edit.ocr.unverified";
            string pdfText = engine.PageText(page.Path, page.PdfPage);
            int textObjects = engine.PageObjects(page.Path, page.PdfPage).TextObjects;
            if (!string.IsNullOrWhiteSpace(pdfText) || textObjects > 0) return "edit.ocr.has_text";
            return textObjects == 0 ? null : "edit.ocr.unverified";
        }
        catch (Exception) { return "edit.ocr.unverified"; }
    }

    internal void RemovePageOcr()
    {
        if (!CanRemovePageOcr || CurrentPage is not { } page) return;
        _ocrSkips.Remove(page.Uid);
        Document.RemoveOcrLayer(page.Uid);
        RaiseOcrState();
    }

    internal async Task ExportEditedDocument()
    {
        if (Shared.Busy) return;
        var previousExport = Shared.LastExport;
        var pages = Document.Pages.ToArray();
        var layers = Document.OcrLayers.Values.ToArray();
        var refusals = new Dictionary<string, (string Version, string Reason)>(_ocrSkips, StringComparer.Ordinal);
        var checkedPages = pages.Where(page => Document.OcrLayers.ContainsKey(page.Uid) || refusals.ContainsKey(page.Uid)).ToArray();
        bool presetRead = layers.Length == 0 || await RefreshOcrPreset();
        await RefreshOcrSources(checkedPages.Select(page => page.Path));
        if (_ocrDisposed || Shared.Busy) return;
        if (!presetRead || !pages.SequenceEqual(Document.Pages) || !layers.SequenceEqual(Document.OcrLayers.Values) ||
            checkedPages.Any(page => Document.OcrLayers.TryGetValue(page.Uid, out var layer) &&
                !MatchesLayer(page, layer, CurrentOcrPreset)))
        {
            ReportOcrStatus(_t("edit.ocr.export_stale"));
            return;
        }
        bool usesImmediateOcr = Shared.SearchableOcr;
        var refusalVersions = checkedPages.ToDictionary(page => page.Uid, OcrEligibilityVersion, StringComparer.Ordinal);
        await Shared.Export();
        if (Shared.LastExport is not { } exported || ReferenceEquals(previousExport, exported)) return;

        var skipped = exported.Metrics.SkippedOcrPages.ToHashSet(StringComparer.Ordinal);
        var summary = pages.Select((page, i) =>
        {
            string? reason = skipped.Contains(page.Uid) ? "edit.ocr.has_text"
                : !usesImmediateOcr && refusals.TryGetValue(page.Uid, out var refusal) && refusal.Version == refusalVersions[page.Uid]
                    ? refusal.Reason : null;
            return reason is null ? null : string.Format(_t("edit.ocr.skipped_page"), i + 1, _t(reason));
        }).OfType<string>().ToArray();
        if (summary.Length > 0) ReportOcrStatus(string.Format(_t("edit.ocr.export_skipped"), string.Join(" / ", summary)));
    }
}
