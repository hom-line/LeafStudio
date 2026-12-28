using System.Security.Cryptography;
using Avalonia.Threading;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Shell.UI.Restore;
using DuplexScanPDF.Shell.UI.Workspace;
using SkiaSharp;

namespace DuplexScanPDF.Shell.UI.Edit;

internal enum EditCover { Repair, White, None }

internal sealed record EditRepairDraft(PageItem Page, string Version, long Selection, OcrPreset? Preset,
    OcrBounds Bounds, IReadOnlyList<EditOcrLine> OtherLines, OcrCorrection? Correction = null, PageObject? Previous = null,
    bool RegionText = false);

internal sealed class EditRepairPreview(PageObject? patch, RawPixels? picture, PageObject? text, bool warn, IDisposable? hold) : IDisposable
{
    internal PageObject? Patch { get; } = patch;
    internal RawPixels? Picture { get; private set; } = picture;
    internal PageObject? Text { get; } = text;
    internal bool Warn { get; } = warn;
    internal RawPixels? TakePicture()
    {
        var result = Picture;
        Picture = null;
        return result;
    }
    public void Dispose()
    {
        Picture = null;
        hold?.Dispose();
    }
}

public sealed partial class EditViewModel
{
    internal const int DefaultCorrectionSize = 20;
    internal const string DefaultCorrectionFamily = "Microsoft JhengHei", DefaultCorrectionColor = "#000000";
    internal const long RepairWorkLimit = 64L * 1024 * 1024;
    private sealed class RepairJob(EditRepairDraft draft)
    {
        internal EditRepairDraft Draft { get; } = draft;
        internal CancellationTokenSource Cancel { get; } = new();
        internal long WaitingRevision { get; set; }
    }

    private RepairJob? _repairJob;
    internal Action<CancellationToken>? RepairCandidateReady { get; set; }
    internal long EditRepairPeakBytes { get; private set; }
    internal long ActiveRepairWorkBytes => Interlocked.Read(ref _activeRepairWorkBytes);
    private long _activeRepairWorkBytes;
    internal bool EditRepairIdle => _repairJob is null;
    internal bool CanPreviewRepair => OcrIdle;
    internal bool EditRepairActive => _repairJob is { Cancel.IsCancellationRequested: false };
    internal bool CanRepairSelection => OcrIdle && Shared.Patches is not null && SelectionBounds() is not null;
    internal bool HasPatchStore => Shared.Patches is not null;

    internal async Task<bool> RepairExportNeedsNotice()
    {
        var edited = Document.Objects.Where(o => o.IsPatch || o.Correction is not null).Select(o => o.PageUid).ToHashSet();
        var pages = Document.Pages.Where(p => p.Kind == "pdf" && edited.Contains(p.Uid)).ToArray();
        return pages.Length != 0 && await Task.Run(() => pages.Any(p => SearchLayerRefusal(p) is not null));
    }

    private OcrBounds? SelectionBounds() => CurrentPage?.Uid == MarqueePageUid && MarqueeArea is { } b
        ? new(b.Left, b.Top, b.Right, b.Bottom) : null;

    private PageObject[] PagePatches(string uid) => Document.Objects.Where(o => o.PageUid == uid && o.IsPatch).ToArray();

    internal EditRepairDraft? DraftRepairSelection() => CanRepairSelection && CurrentPage is { } page && SelectionBounds() is { } bounds
        ? new(page, ContentVersion(page), _selectionRevision, null, bounds, []) : null;

    internal async Task<EditRepairDraft?> PrepareRepairSelection()
    {
        if (DraftRepairSelection() is not { } draft) return null;
        if (CachedOcrSource(draft.Page.Path) != MissingOcrSource) return draft;
        await RefreshOcrSources([draft.Page.Path]);
        return _selectionRevision == draft.Selection && CurrentPage == draft.Page ? DraftRepairSelection() : null;
    }

    internal Task RefreshRepairSource(EditRepairDraft draft) => RefreshOcrSources([draft.Page.Path]);

    internal EditRepairDraft? DraftRegionRepair(RegionTextDraft draft, bool align)
    {
        if (!OcrIdle || !HasPatchStore || !IsCurrentDraft(draft) || CurrentPage is not { } page ||
            (align ? draft.SuggestedPosition : SelectionBounds()) is not { } bounds) return null;
        return new(page, ContentVersion(page), _selectionRevision, draft.Preset, bounds, [], RegionText: true);
    }

    internal EditRepairDraft? DraftCorrection(bool selection, RegionTextDraft? local = null, EditOcrLine? localLine = null)
    {
        if (!OcrIdle || CurrentPage is not { } page) return null;
        if (local is not null && !IsCurrentDraft(local)) return RefuseDraft("edit.ocr.stale");
        var lines = local?.Lines ?? VisibleOcrLines;
        var hits = selection && SelectionBounds() is { } area ? lines.Where(l => l.Bounds.Intersects(area)).ToArray() : [];
        if (selection && hits.Length != 1)
            return RefuseDraft(hits.Length > 1 ? "edit.repair.one_line"
                : Document.OcrLayers.ContainsKey(page.Uid) && CurrentLayer is null ? "edit.ocr.stale" : "edit.ocr.no_position");
        var target = localLine ?? (selection ? hits[0] : SelectedOcrLine);
        if (target is null) return RefuseDraft("edit.ocr.no_position");
        if (string.IsNullOrWhiteSpace(target.Text)) return RefuseDraft("edit.ocr.empty");

        var bounds = target.Bounds;
        var match = CorrectionsOn(page.Uid).FirstOrDefault(o =>
            o.Correction!.LineKey == LineKey(target) || CorrectionBounds(o.Correction) == bounds);
        var correction = match?.Correction ?? new(LineKey(target), target.Text, bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        var neighbors = lines.Concat(VisibleOcrLines).Where(l => l.Bounds != bounds).Distinct().ToArray();
        return new(page, ContentVersion(page), _selectionRevision, CurrentOcrPreset, bounds, neighbors, correction, match);
    }

    private EditRepairDraft? RefuseDraft(string key)
    {
        ReportOcrStatus(_t(key));
        return null;
    }

    private static string LineKey(EditOcrLine line)
    {
        var b = line.Bounds;
        return FormattableString.Invariant($"{b.Left:R}|{b.Top:R}|{b.Right:R}|{b.Bottom:R}|{line.Text}");
    }

    private static OcrBounds CorrectionBounds(OcrCorrection c) => new(c.Left, c.Top, c.Right, c.Bottom);

    private IEnumerable<PageObject> CorrectionsOn(string uid) =>
        Document.Objects.Where(o => o.PageUid == uid && o.Kind == "text" && o.Correction is not null);

    private bool RepairDraftCurrent(EditRepairDraft draft) => !_ocrDisposed &&
        IsCurrentPage(draft.Page.Uid, draft.Version) && draft.Selection == _selectionRevision &&
        (draft.Preset is null || draft.Preset == CurrentOcrPreset) &&
        (draft.Previous is null || Document.Objects.Contains(draft.Previous));

    internal bool IsRepairDraftCurrent(EditRepairDraft draft) => RepairDraftCurrent(draft);

    internal bool CancelEditRepair()
    {
        if (!EditRepairActive) return false;
        var job = _repairJob!;
        job.Cancel.Cancel();
        job.WaitingRevision = _statusRevision + 1;
        if (!_ocrDisposed) ReportOcrStatus(_t("edit.repair.cancel_waiting"));
        RaiseOcrState();
        return true;
    }

    internal async Task<EditRepairPreview?> PreviewEditRepair(EditRepairDraft draft, EditCover cover, string replacement = "",
        int size = DefaultCorrectionSize, string family = DefaultCorrectionFamily, string color = DefaultCorrectionColor)
    {
        if (!OcrIdle || !RepairDraftCurrent(draft)) return null;
        var previous = draft.Previous;
        var c = draft.Correction;
        var (x, y, w, h) = draft.Bounds.Centered;
        PageObject? text = c is null && !draft.RegionText ? null : new(previous?.Id ?? Guid.NewGuid().ToString("N"),
            draft.Page.Uid, "text", X: x, Y: y, W: w, H: h, Text: replacement.Trim(), FontSize: size,
            FontFamily: family, TextColor: color, Background: cover == EditCover.White ? "#FFFFFF" : "") { Correction = c };
        if (text is not null)
        {
            if (string.IsNullOrWhiteSpace(text.Text)) return RejectRepair("edit.repair.empty");
            if (text.Text.Length > PageObject.MaxTextLength || c is not null && text.Text.IndexOfAny(['\r', '\n']) >= 0)
                return RejectRepair("edit.repair.one_line");
            bool oldPatch = c is not null && PagePatches(draft.Page.Uid).Any(p => p.Correction?.LineKey == c.LineKey);
            if ((previous is null && text.Text == c?.OriginalText && cover == EditCover.None &&
                    size == DefaultCorrectionSize && family == DefaultCorrectionFamily && color == DefaultCorrectionColor) ||
                (previous is not null && previous.Text == text.Text && previous.FontSize == size &&
                    previous.FontFamily == family && previous.TextColor == color && previous.Background == text.Background &&
                    oldPatch == (cover == EditCover.Repair)))
                return RejectRepair("edit.repair.no_change");
        }

        var store = Shared.Patches;
        if (cover == EditCover.Repair && store is null) return null;
        var patches = PagePatches(draft.Page.Uid).Where(p => c is null || p.Correction?.LineKey != c.LineKey).ToArray();
        var refs = Document.ReferencedPatchAssets();
        using var inputHold = store?.Hold(patches.Select(p => p.PatchAsset));
        var sourceStamp = CachedOcrSource(draft.Page.Path);
        var hook = RepairCandidateReady;
        var job = new RepairJob(draft);
        _repairJob = job;
        ReportOcrStatus(_t("edit.repair.working"));
        RaiseOcrState();
        EditRepairPreview? preview = null;
        string? error = null;
        long peak = 0;
        void Reserve(long bytes)
        {
            if (bytes > RepairWorkLimit) throw new CollectionException("REPAIR_LIMIT");
            peak = Math.Max(peak, bytes);
            Interlocked.Exchange(ref _activeRepairWorkBytes, peak);
        }
        try
        {
            preview = await Task.Run(() => MakeRepairPreview(job, cover, text, patches, refs, store, hook, sourceStamp, Reserve))
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (job.Cancel.IsCancellationRequested) { }
        catch (OcrImageLimitException) { error = "REPAIR_LIMIT"; }
        catch (CollectionException ex) { error = ex.Code; }
        catch (Exception) { error = "PAGE_IMAGE_UNAVAILABLE"; }
        finally { Interlocked.Exchange(ref _activeRepairWorkBytes, 0); }

        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _repairJob = null;
            bool cancelled = job.Cancel.IsCancellationRequested;
            job.Cancel.Dispose();
            EditRepairPeakBytes = peak;
            if (cancelled || !RepairDraftCurrent(draft) || _ocrDisposed)
            {
                preview?.Dispose();
                preview = null;
                if (!_ocrDisposed && _statusRevision == job.WaitingRevision) ReportOcrStatus(_t("edit.repair.cancelled"));
            }
            else if (error is not null)
                ReportOcrStatus(_t(RepairError(error, text is not null)));
            else if (preview is not null)
                ReportOcrStatus(_t("edit.repair.preview"));
            inputHold?.Dispose();
            Shared.CollectPatches();
            RaiseOcrState();
            return preview;
        });
    }

    private EditRepairPreview? RejectRepair(string key)
    {
        ReportOcrStatus(_t(key));
        return null;
    }

    private static string RepairError(string code, bool withText) => code switch
    {
        "PATCH_LIMIT" => "edit.repair.patch_limit",
        "REPAIR_LIMIT" => "edit.ocr.limit",
        "TooSmall" => "edit.ocr.small_region",
        "NoChange" => "edit.repair.no_change",
        "TooFewSamples" or "QualityRejected" => withText ? "edit.repair.fallback" : "edit.repair.rejected",
        "OVERLAP" or "TEXT_FIT" => "edit.repair.fit",
        "STALE" => "edit.ocr.stale",
        _ => "edit.ocr.no_image",
    };

    private EditRepairPreview MakeRepairPreview(RepairJob job, EditCover cover, PageObject? text, PageObject[] patches,
        IReadOnlySet<string> referenced, PatchStore? store, Action<CancellationToken>? hook, OcrSourceStamp stamp, Action<long> reserve)
    {
        var cancel = job.Cancel.Token;
        var draft = job.Draft;
        var page = draft.Page;
        if (ReadOcrSource(page.Path) != stamp) throw new CollectionException("STALE");
        bool warn = SearchLayerRefusal(page) is not null;
        cancel.ThrowIfCancellationRequested();
        int width, height;
        RepairRect rect;
        // The bounded source decoder can downsample PNGs before allocating a full page.
        long patchBytes = 0;
        using (var image = PagePixels.ComposeForOcr(page, RegionOcrSide, page.Kind == "pdf", Shared.GetEngine,
                   Shared.GetAlgo, new OcrImageBudget(), cancel))
        {
            width = image.Width;
            height = image.Height;
            var b = draft.Bounds;
            rect = PagePatchRows.Project(b.Left, b.Top, b.Right, b.Bottom, width, height);
            if (text is not null && draft.Correction is not null)
            {
                var physical = PhysicalSizeForCorrection(page);
                var ink = TextInkBounds(text, physical.Width, physical.Height);
                if (!FitsCorrectionInk(b, ink, width, height) || draft.OtherLines.Any(line => ink.Intersects(line.Bounds)))
                    throw new CollectionException("TEXT_FIT");
            }
            if (cover != EditCover.None && draft.OtherLines.Any(line => draft.Bounds.Intersects(line.Bounds) ||
                (cover == EditCover.Repair && PixelBounds(rect, width, height).Intersects(line.Bounds))))
                throw new CollectionException("OVERLAP");
            if (cover != EditCover.Repair)
            {
                if (ReadOcrSource(page.Path) != stamp) throw new CollectionException("STALE");
                return new(null, null, text, warn, null);
            }

            long area = (long)rect.Width * rect.Height;
            if (rect.Width < RegionRepair.MinSide || rect.Height < RegionRepair.MinSide) throw new CollectionException("TooSmall");
            long pageBytes = 4L * width * height;
            reserve(image.SourceWorkBytes + pageBytes);
            using (var layers = new PagePatchRows(patches, width, height, bytes =>
            {
                patchBytes = bytes;
                reserve(image.SourceWorkBytes + pageBytes + bytes);
            }, cancel))
            {
                var repairSource = image.ReadRepairImage(layers, cancel);
                reserve(image.SourceWorkBytes + pageBytes + patchBytes +
                    RegionRepair.EstimateWorkingBytes(1, rect.Width, area));
                var result = RegionRepair.Repair(repairSource, [rect], layers.Covers, false, cancel);
                cancel.ThrowIfCancellationRequested();
                if (result.Outcome != RepairOutcome.Applied) throw new CollectionException(result.Outcome.ToString());
                return StoreRepair(result.Patches.Single(), draft, width, height, text, warn, store!, referenced, hook,
                    stamp, cancel, bytes => reserve(image.SourceWorkBytes + pageBytes + patchBytes + area * 5 + bytes));
            }
        }
    }

    private static EditRepairPreview StoreRepair(RepairPatch patch, EditRepairDraft draft, int width, int height, PageObject? text,
        bool warn, PatchStore store, IReadOnlySet<string> referenced, Action<CancellationToken>? hook, OcrSourceStamp stamp,
        CancellationToken cancel, Action<long> reserve)
    {
        var rect = PadPatch(patch, width, height);
        long pixels = (long)rect.Width * rect.Height;
        // The local BGRA, preview bitmap, and native/managed PNG buffers are bounded before encoding.
        reserve(20 * pixels + OcrPageImage.RowWorkspace);
        var picture = RepairPatchPicture.Make(patch, rect);
        if (!RepairPatchPicture.HasInk(picture)) throw new CollectionException("NoChange");
        byte[] png = RepairPatchPicture.Encode(picture);
        hook?.Invoke(cancel);
        cancel.ThrowIfCancellationRequested();
        if (ReadOcrSource(draft.Page.Path) != stamp) throw new CollectionException("STALE");
        string id = Convert.ToHexString(SHA256.HashData(png));
        if (store.Find(id) is null && !store.Fits(referenced, [(picture.Width, picture.Height, 0)]))
            throw new CollectionException("PATCH_LIMIT");
        var hold = store.Hold([id]);
        try
        {
            var asset = store.Put(png, picture.Width, picture.Height, referenced);
            var (x, y, w, h) = PixelBounds(rect, width, height).Centered;
            var obj = new PageObject(Guid.NewGuid().ToString("N"), draft.Page.Uid, "image", Path: asset.Path,
                X: x, Y: y, W: w, H: h) { PatchAsset = asset.Id, Correction = draft.Correction };
            return new(obj, picture, text, warn, hold);
        }
        catch
        {
            hold.Dispose();
            throw;
        }
    }

    private static RepairRect PadPatch(RepairPatch patch, int width, int height)
    {
        // PageObject.Clamped has a fractional minimum. Transparent padding keeps 3 px repairs at their true position.
        int w = Math.Max(patch.Width, (int)Math.Ceiling(.006 * width));
        int h = Math.Max(patch.Height, (int)Math.Ceiling(.006 * height));
        return new(Math.Clamp(patch.X - (w - patch.Width) / 2, 0, width - w),
            Math.Clamp(patch.Y - (h - patch.Height) / 2, 0, height - h), w, h);
    }

    private static OcrBounds PixelBounds(RepairRect rect, int width, int height) =>
        new(rect.X / (double)width, rect.Y / (double)height, (rect.X + rect.Width) / (double)width, (rect.Y + rect.Height) / (double)height);

    private (double Width, double Height) PhysicalSizeForCorrection(PageItem page)
    {
        if (page.Kind == "pdf")
            return ExportPreview.DisplayedSize(page, Shared.GetEngine() ?? throw new CollectionException("PAGE_IMAGE_UNAVAILABLE"), null);
        var host = Shared.GetAlgo();
        var facts = ImageFactsReader.Read(page.Path, host is null ? null : new(host));
        return ((page.PageRotation % 180) + 180) % 180 == 90
            ? (facts.HeightPt, facts.WidthPt) : (facts.WidthPt, facts.HeightPt);
    }

    internal static OcrBounds TextInkBounds(PageObject text, double width, double height)
    {
        var o = text.Clamped();
        double w = o.W * width, h = o.H * height;
        double left = o.X * width - w / 2, top = o.Y * height - h / 2;
        if (TextOps.IsNative(o) && TextOps.For(o, width, height) is not null)
        {
            double size = TextOps.Size(o, width, height);
            using var face = SKTypeface.FromFamilyName("Helvetica") ?? TextOps.Typeface("Arial", o.Text);
            using var font = new SKFont(face, (float)size);
            font.MeasureText(o.Text, out SKRect ink);
            double x = left + w * .018, y = top + Math.Max(size * .98, h * .07);
            double advance = TextOps.HelveticaWidth(o.Text, size);
            return new((x + Math.Min(0, ink.Left)) / width, (y + ink.Top) / height,
                (x + Math.Max(ink.Right, advance)) / width, (y + ink.Bottom) / height);
        }

        double scale = TextOps.OverlayScale(width, height);
        int pw = Math.Max(1, (int)(width * scale)), ph = Math.Max(1, (int)(height * scale));
        int bw = Math.Max(6, (int)(o.W * pw)), bh = Math.Max(6, (int)(o.H * ph));
        using var typeface = TextOps.Typeface(o.FontFamily, o.Text);
        using var stampFont = new SKFont(typeface, Math.Max(6, (int)(o.FontSize * Math.Min(pw, ph) / 650.0)))
            { Edging = SKFontEdging.Antialias };
        stampFont.MeasureText(o.Text, out var box);
        double stampX = Math.Round(o.X * pw - bw / 2.0) + Math.Max(1, bw * .018);
        double stampY = Math.Round(o.Y * ph - bh / 2.0) + Math.Max(1, bh * .01) - stampFont.Metrics.Ascent;
        return new((stampX + box.Left) / pw, (stampY + box.Top) / ph, (stampX + box.Right) / pw, (stampY + box.Bottom) / ph);
    }

    internal static bool FitsCorrectionInk(OcrBounds box, OcrBounds ink, int width, int height) =>
        (box.Left - ink.Left) * width <= 1.000000001 && (ink.Right - box.Right) * width <= 1.000000001 &&
        (box.Top - ink.Top) * height <= 1.000000001 && (ink.Bottom - box.Bottom) * height <= 1.000000001;

    internal bool ApplyEditRepair(EditRepairDraft draft, EditRepairPreview preview)
    {
        if (!OcrIdle || !RepairDraftCurrent(draft)) return false;
        var refs = Document.ReferencedPatchAssets();
        if (preview.Patch is not null && (Shared.Patches is not { } store ||
            store.Find(preview.Patch.PatchAsset) is null || !store.Fits(refs, [])))
        {
            ReportOcrStatus(_t("edit.repair.patch_limit"));
            return false;
        }

        string uid = draft.Page.Uid;
        var c = draft.Correction;
        var oldPatches = c is null ? [] : PagePatches(uid).Where(o => o.Correction?.LineKey == c.LineKey).ToArray();
        var remove = oldPatches.Select(o => o.Id).ToArray();
        var add = new List<PageObject>();
        var update = new List<PageObject>();
        if (preview.Patch is { } patch) add.Add(patch);
        if (preview.Text is { } text) (draft.Previous is null ? add : update).Add(text);

        var resultingPatches = PagePatches(uid).Where(o => !remove.Contains(o.Id)).Concat(add.Where(o => o.IsPatch)).ToArray();
        string version = ContentVersion(draft.Page, CachedOcrSource(draft.Page.Path), resultingPatches);
        PageOcrLayer[] layers = [];
        if (c is not null && CurrentLayer is { } layer)
            layers = [layer with { ContentVersion = version, Result = WithoutCorrection(layer.Result, c) }];

        var recognition = CurrentRecognition;
        bool changed = Document.Apply(remove, update, add, layers, []);
        if (changed)
        {
            if (c is not null && recognition is not null && recognition.Version != version)
            {
                RememberRecognition(uid, recognition with { RetainForCorrection = true });
                // Other line positions stay valid because the edit was tested against them.
                var updated = RecognitionFor(uid, version) ?? new(version, recognition.Preset,
                    WithoutCorrection(recognition.Result, c),
                    recognition.Lines.Where(line => !line.Bounds.Intersects(CorrectionBounds(c))).ToArray());
                RememberRecognition(uid, updated with { RetainForCorrection = true });
                RaiseOcrState();
            }
            if (draft.RegionText) ClearMarquee();
            ReportOcrStatus(_t(c is null && !draft.RegionText ? "edit.repair.applied" : "edit.ocr.apply"));
        }
        Shared.CollectPatches();
        return changed;
    }

    private static OcrResult WithoutCorrection(OcrResult result, OcrCorrection correction)
    {
        var b = CorrectionBounds(correction);
        return result with
        {
            Lines = result.Lines.Where(line => !PageLines(result with { Lines = [line] }).Any(l => l.Bounds.Intersects(b))).ToArray(),
        };
    }

    private static bool Contains(OcrBounds outer, OcrBounds inner) =>
        outer.Left <= inner.Left && outer.Top <= inner.Top && outer.Right >= inner.Right && outer.Bottom >= inner.Bottom;

    private (IReadOnlyList<EditOcrLine> Search, bool Partial) FilterCorrections(string uid, IReadOnlyList<EditOcrLine> lines)
    {
        var corrections = CorrectionsOn(uid).Select(o => o.Correction!).ToArray();
        if (corrections.Length == 0) return (lines, false);
        bool partial = false;
        var kept = new List<EditOcrLine>();
        foreach (var line in lines)
        {
            var overlaps = corrections.Where(c => CorrectionBounds(c).Intersects(line.Bounds)).ToArray();
            if (overlaps.Length == 0) kept.Add(line);
            else if (!overlaps.Any(c => c.LineKey == LineKey(line) || Contains(CorrectionBounds(c), line.Bounds))) partial = true;
        }
        return (kept.ToArray(), partial);
    }

    private OcrResult SearchableRecognition(string uid, OcrResult result)
    {
        foreach (var obj in CorrectionsOn(uid)) result = WithoutCorrection(result, obj.Correction!);
        return result;
    }

    private IReadOnlyList<EditOcrLine> WithCorrectedLines(PageItem page, IReadOnlyList<EditOcrLine> lines, OcrBounds? selection = null)
    {
        var corrections = CorrectionsOn(page.Uid).Where(o => selection is null || CorrectionBounds(o.Correction!).Intersects(selection.Value)).ToArray();
        if (corrections.Length == 0) return lines;
        if (selection is null && ReferenceEquals(_correctionInput, lines) && _displayedCorrections.SequenceEqual(corrections))
            return _correctionLines;
        IReadOnlyList<EditOcrLine> result = [.. lines.Where(l => !corrections.Any(o => CorrectionBounds(o.Correction!).Intersects(l.Bounds))),
            .. corrections.Select(o =>
            {
                var b = CorrectionBounds(o.Correction!);
                return new EditOcrLine(o.Text, 1, [(b.Left, b.Top), (b.Right, b.Top), (b.Right, b.Bottom), (b.Left, b.Bottom)]);
            })];
        if (selection is null)
        {
            _correctionInput = lines;
            _displayedCorrections = corrections;
            _correctionLines = result;
        }
        return result;
    }

    private IReadOnlyList<EditOcrLine>? _correctionInput;
    private PageObject[] _displayedCorrections = [];
    private IReadOnlyList<EditOcrLine> _correctionLines = [];
}
