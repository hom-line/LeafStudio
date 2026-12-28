using Avalonia.Media.Imaging;
using DuplexScanPDF.Imaging;

namespace DuplexScanPDF.Shell.UI.Restore;

internal enum RestoreConfirmationKind { Delete, Geometry, Clear }
internal sealed record RestoreConfirmation(RestoreConfirmationKind Kind, string Document, bool HasHistory);

public sealed partial class RestoreViewModel
{
    private bool _retouchWork, _previewRefreshPending, _away, _asking;
    private long _selectionVersion;

    public RestoreRetouchBudget RetouchBudget { get; } = new();
    internal Func<RestoreConfirmation, Task<bool>>? Confirm { get; set; }
    internal Action<CancellationToken>? BeforeRetouchCommit { get; set; }

    private string DocumentName(RestoreDoc doc) => $"{doc.Source.Name} — {F("restore.doc", doc.Number)}";

    private async Task Ask(RestoreConfirmation question, Func<Task> accept)
    {
        if (_asking || Confirm is null) return;
        _asking = true;
        long selection = _selectionVersion;
        try
        {
            if (await Confirm(question) && !_disposed && !_away && selection == _selectionVersion)
                await accept();
        }
        finally { _asking = false; }
    }

    private void ChangeSelection(RestoreSource? source, RestoreDoc? doc)
    {
        if (doc != SelectedDoc || source != SelectedSource)
        {
            ResetBackgroundTarget();
            _selectionVersion++;
            if (_retouchWork) Cancel();
            CancelRecognition();
            if (SelectedDoc is { } old)
            {
                DropDraft(old);
                DropPreview(old);
            }
            SelectedSource = source;
            SelectedDoc = doc;
        }
    }

    internal void Enter()
    {
        _away = false;
        EnsureRetouchPreview();
    }

    internal void Leave()
    {
        _away = true;
        ResetBackgroundTarget();
        CloseCamera();
        _selectionVersion++;
        if (_retouchWork) Cancel();
        CancelRecognition();
        if (SelectedDoc is not { } doc) return;
        DropDraft(doc);
        DropPreview(doc);
    }

    private static long PreviewBytes(RestoreDoc doc) => doc.RetouchPreview is { } bmp
        ? 8L * bmp.PixelSize.Width * bmp.PixelSize.Height + 256 : 0;

    private void DropPreview(RestoreDoc doc)
    {
        RetouchBudget.ReplaceResident(PreviewBytes(doc), 0);
        doc.RetouchPreview?.Dispose();
        doc.RetouchPreview = null;
    }

    private void DropDraft(RestoreDoc doc)
    {
        if (doc.Retouch.Draft.Count == 0) return;
        doc.Retouch.Draft.Clear();
        doc.Retouch.Draft.Capacity = 0;
        RetouchBudget.ReplaceResident(RestoreRetouchState.PendingBytes, 0);
    }

    private void ForgetRetouch(RestoreDoc doc)
    {
        DropDraft(doc);
        DropPreview(doc);
        RetouchBudget.ReplaceResident(doc.Retouch.History.Bytes, 0);
        doc.Retouch.History = RetouchHistory.Empty;
        doc.ResultChanged();
    }

    public bool AddRegion(RepairRect region)
    {
        if (Busy || View != RestoreViewKind.Result) return false;
        if (SelectedDoc is not { UpToDate: true, Result: { } image } doc)
        {
            Status = T("restore.retouch.correctFirst");
            return false;
        }
        var rect = RegionRepair.Normalize(region, image.Width, image.Height);
        var draft = doc.Retouch.Draft;
        if (rect.Width < RegionRepair.MinSide || rect.Height < RegionRepair.MinSide)
        {
            Tell(RepairOutcome.TooSmall);
            return false;
        }
        RepairRect[] regions = [.. draft, rect];
        if (draft.Count >= RegionRepair.MaxRects || !FitsRegions(RetouchHistory.Empty, regions, image))
        {
            Tell(RepairOutcome.OverLimit);
            return false;
        }
        if (draft.Count == 0 && !RetouchBudget.ReplaceResident(0, RestoreRetouchState.PendingBytes))
        {
            Status = T("restore.err.RESTORE_MEMORY_LIMIT");
            return false;
        }
        draft.Add(rect);
        Status = F("restore.retouch.count", draft.Count);
        return true;
    }

    public void RemoveRegion(int index)
    {
        if (Busy || SelectedDoc is not { } doc || (uint)index >= doc.Retouch.Draft.Count) return;
        if (doc.Retouch.Draft.Count == 1) DropDraft(doc);
        else doc.Retouch.Draft.RemoveAt(index);
        Status = F("restore.retouch.count", doc.Retouch.Draft.Count);
    }

    public void ClearPending()
    {
        if (SelectedDoc is not { } doc || doc.Retouch.Draft.Count == 0) return;
        if (_retouchWork) Cancel();
        DropDraft(doc);
        Status = F("restore.retouch.count", 0);
    }

    internal bool CheckExportReady()
    {
        if (SelectedDoc?.Retouch.Draft.Count is not > 0) return true;
        Status = T("restore.retouch.pendingFirst");
        return false;
    }

    internal bool CheckRegionTool()
    {
        if (SelectedDoc?.UpToDate == true) return true;
        Status = T("restore.retouch.correctFirst");
        return false;
    }

    public Task ApplyRemoval()
    {
        if (Busy || SelectedDoc is not { UpToDate: true, Result: { } image } doc || doc.Retouch.Draft.Count == 0)
            return Task.CompletedTask;
        var history = doc.Retouch.History;
        if (history.Cursor >= RestoreRetouchState.BatchLimit)
        {
            Status = T("restore.retouch.historyLimit");
            return Task.CompletedTask;
        }
        var regions = doc.Retouch.Draft.ToArray();
        var light = doc.Light;
        return RunChange(doc, "restore.retouch.applying", (replacingBytes, cancel) =>
        {
            if (!FitsRegions(history, regions, image, cancel))
                return new Change(RepairOutcome.OverLimit);
            RepairResult repair;
            using (RetouchBudget.Reserve(SolverWorkBytes(regions))) repair = MakeRepair(image, history, regions, light, cancel);
            if (repair.Outcome != RepairOutcome.Applied) return new Change(repair.Outcome);
            var next = history.Append(new(regions, repair.Patches));
            return PrepareChange(image, next, replacingBytes, next.Batches[^1].Bytes, cancel);
        }, (target, change) =>
        {
            DropDraft(target);
            Status = F("restore.retouch.applied", regions.Length);
        });
    }

    public Task UndoRemoval() => MoveHistory(-1);
    public Task RedoRemoval() => MoveHistory(1);

    private Task MoveHistory(int step)
    {
        if (Busy || SelectedDoc is not { UpToDate: true, Result: { } image } doc) return Task.CompletedTask;
        var history = doc.Retouch.History;
        if (step < 0 ? !history.CanUndo : !history.CanRedo) return Task.CompletedTask;
        return RunChange(doc, "restore.retouch.applying",
            (replacingBytes, cancel) => PrepareChange(image, history with { Cursor = history.Cursor + step }, replacingBytes, 0, cancel),
            (_, _) => Status = T(step < 0 ? "restore.retouch.undone" : "restore.retouch.redone"));
    }

    public Task ClearApplied()
    {
        if (Busy || SelectedDoc is not { } doc || !doc.Retouch.HasHistory) return Task.CompletedTask;
        return Ask(new(RestoreConfirmationKind.Clear, DocumentName(doc), true), () =>
        {
            if (SelectedDoc == doc && !Busy)
            {
                DropPreview(doc);
                RetouchBudget.ReplaceResident(doc.Retouch.History.Bytes, 0);
                doc.Retouch.History = RetouchHistory.Empty;
                doc.ResultChanged();
                Status = T("restore.retouch.cleared");
                Raise(nameof(SelectedDoc));
            }
            return Task.CompletedTask;
        });
    }

    private Task Relight(RestoreDoc doc, LightMode mode, int clearStrength)
    {
        var previous = doc.Retouch.History;
        var geometry = doc.Geometry!;
        return RunChange(doc, "restore.status.processing", (replacingBytes, cancel) =>
        {
            var image = Lighting.Repair(geometry, mode, cancel, clearStrength);
            var held = new List<IDisposable>();
            try
            {
                var rebuilt = RetouchHistory.Empty;
                foreach (var b in previous.Batches)
                {
                    RepairResult result;
                    using (RetouchBudget.Reserve(SolverWorkBytes(b.Regions)))
                        result = MakeRepair(image, rebuilt, b.Regions, mode, cancel, keepIdentical: true);
                    if (result.Outcome != RepairOutcome.Applied) return new Change(result.Outcome);
                    var newBatch = new RetouchBatch(b.Regions, result.Patches);
                    held.Add(RetouchBudget.Reserve(newBatch.Bytes));
                    rebuilt = rebuilt.Append(newBatch);
                }
                rebuilt = rebuilt with { Cursor = previous.Cursor, Base = previous.Base };
                var change = PrepareChange(image, rebuilt, replacingBytes, 0, cancel);
                change.Held.AddRange(held);
                held.Clear();
                try
                {
                    change.LightImage = image;
                    change.LightBitmap = PreviewOf(image).Bitmap;
                    return change;
                }
                catch { change.Dispose(); throw; }
            }
            finally { foreach (var lease in held) lease.Dispose(); }
        }, (target, change) =>
        {
            target.BaseResultBitmap?.Dispose();
            target.BaseResultBitmap = change.LightBitmap;
            change.LightBitmap = null;
            target.Result = change.LightImage;
            target.Light = mode;
            target.ResultLight = mode;
            target.ClearStrength = _defaultClearStrength = clearStrength;
            _defaultLight = mode;
            if (View == RestoreViewKind.Frame) View = RestoreViewKind.Result;
            Status = T("restore.status.done");
            DocsChanged?.Invoke();
        });
    }

    private static bool FitsRegions(RetouchHistory history, RepairRect[] regions, RgbaImage image, CancellationToken cancel = default) =>
        RegionRepair.Fits(RestoreComposite.UnionArea(history, regions, cancel: cancel), image) ||
        RegionRepair.Fits(RestoreComposite.UnionArea(history, regions, image, cancel), image);

    internal static long SolverWorkBytes(RepairRect[] regions)
    {
        long area = RestoreComposite.UnionArea(RetouchHistory.Empty, regions);
        int width = regions.Max(r => r.Width);
        // The application adds a composite wrapper, comparison callback and a reusable RGBA row.
        return RegionRepair.EstimateWorkingBytes(regions.Length, width, area) + 4L * width + 256;
    }

    private static RepairResult MakeRepair(RgbaImage image, RetouchHistory history, RepairRect[] regions,
        LightMode light, CancellationToken cancel, bool keepIdentical = false)
    {
        var composite = new RestoreComposite(image, history);
        byte[]? comparisonRow = null;
        Func<RepairPatch, bool>? differs = keepIdentical ? _ => true :
            composite.IsPatched ? p => composite.Differs(p, comparisonRow ??= new byte[4 * regions.Max(r => r.Width)], cancel) : null;
        return RegionRepair.Repair(image, regions, composite.IsPatched ? composite.Contains : null,
            light == LightMode.BlackWhite, cancel, differs);
    }

    private sealed class Change(RepairOutcome outcome = RepairOutcome.Applied) : IDisposable
    {
        public RepairOutcome Outcome { get; } = outcome;
        public RetouchHistory? History;
        public Bitmap? Preview;
        public Bitmap? LightBitmap;
        public RgbaImage? LightImage;
        public long PreviewBytes;
        public List<IDisposable> Held { get; } = [];
        public void Dispose()
        {
            Preview?.Dispose();
            LightBitmap?.Dispose();
            foreach (var lease in Held) lease.Dispose();
        }
    }

    private Change PrepareChange(RgbaImage image, RetouchHistory history, long replacingBytes, long candidateBytes,
        CancellationToken cancel)
    {
        var change = new Change { History = history };
        try
        {
            if (candidateBytes > 0) change.Held.Add(RetouchBudget.Reserve(candidateBytes));
            if (history.Cursor != 0)
            {
                var composite = new RestoreComposite(image, history);
                long available = RestoreRetouchBudget.ResidentLimit - RetouchBudget.Usage.Resident
                    + replacingBytes - history.Bytes;
                int side = PreviewSide;
                while (side > 256 && composite.PreviewBytes(side) > available) side /= 2;
                if (composite.PreviewBytes(side) > available) throw new RestoreBudgetException();
                change.PreviewBytes = composite.PreviewBytes(side);
                change.Held.Add(RetouchBudget.Reserve(change.PreviewBytes));
                change.Preview = composite.Preview(cancel, side);
            }
            return change;
        }
        catch { change.Dispose(); throw; }
    }

    private bool Install(RestoreDoc doc, Change change)
    {
        var next = change.History!;
        long oldBytes = doc.Retouch.History.Bytes + PreviewBytes(doc);
        if (!RetouchBudget.ReplaceResident(oldBytes, next.Bytes + change.PreviewBytes))
        {
            Status = T("restore.err.RESTORE_MEMORY_LIMIT");
            return false;
        }
        doc.RetouchPreview?.Dispose();
        doc.RetouchPreview = change.Preview;
        change.Preview = null;
        doc.Retouch.History = next;
        return true;
    }

    private Task RunChange(RestoreDoc doc, string status, Func<long, CancellationToken, Change> work, Action<RestoreDoc, Change> accept)
    {
        long selection = _selectionVersion;
        long version = doc.Retouch.Version;
        long replacingBytes = doc.Retouch.History.Bytes + PreviewBytes(doc);
        return Background(status, cancel =>
        {
            var change = work(replacingBytes, cancel);
            try
            {
                if (change.Outcome == RepairOutcome.Applied) BeforeRetouchCommit?.Invoke(cancel);
                return change;
            }
            catch { change.Dispose(); throw; }
        }, change =>
        {
            if (_selectionVersion != selection || SelectedDoc != doc || doc.Retouch.Version != version) return;
            if (change.Outcome != RepairOutcome.Applied) { Tell(change.Outcome); return; }
            if (!Install(doc, change)) return;
            doc.ResultChanged();
            accept(doc, change);
        }, retouch: true);
    }

    private void EnsureRetouchPreview()
    {
        _previewRefreshPending = false;
        if (_disposed || _away || View == RestoreViewKind.Frame ||
            SelectedDoc is not { UpToDate: true, Result: { } image, RetouchPreview: null } doc ||
            doc.Retouch.History.Cursor == 0) return;
        if (Busy) { _previewRefreshPending = true; return; }
        var history = doc.Retouch.History;
        long selection = _selectionVersion, version = doc.Retouch.Version;
        long replacingBytes = history.Bytes;
        _ = Background("restore.retouch.applying", cancel => PrepareChange(image, history, replacingBytes, 0, cancel), change =>
        {
            if (_selectionVersion == selection && doc.Retouch.Version == version && Install(doc, change))
                Raise(nameof(SelectedDoc));
        }, retouch: true, announce: false);
    }

    private void Tell(RepairOutcome outcome) => Status = T(outcome switch
    {
        RepairOutcome.TooSmall => "restore.retouch.tooSmall",
        RepairOutcome.OverLimit => "restore.retouch.overLimit",
        RepairOutcome.TooFewSamples => "restore.retouch.samples",
        RepairOutcome.QualityRejected => "restore.retouch.quality",
        RepairOutcome.Cancelled => "restore.status.cancelled",
        _ => "restore.retouch.noChange",
    });
}
