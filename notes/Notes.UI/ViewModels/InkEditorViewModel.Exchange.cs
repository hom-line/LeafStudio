using System.Globalization;
using DuplexScanPDF.Notes.Exchange;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>S4.6e (D222 A, D226 A): 匯出與備份 — test_notes' 匯出格式中心 (R5-G, apart from PDF, which is S4.6c's 匯出 PDF)
/// and 可攜備份 (R5-E) in one panel — and 文字核對 (R5-BC). Like test_notes, everything works on the saved file: the
/// exports refuse while there are unsaved changes, and 文字核對 reads the saved note. The work is the vendored
/// test_notes code through <see cref="NoteExchange"/>; the reports are test_notes' words. Nothing is replaced.</summary>
public sealed partial class InkEditorViewModel
{
    private bool _exchangeOpen, _exchangeBusy, _askingRestore, _askingSwap;
    private string _exchangeReport = "";
    private string? _exchangeReportKey;
    private string? _restorePackage, _restoreFolder;
    private OfflineSnapshotExchange.Plan? _swapPlan;
    private UiText? _swapSummary;

    /// <summary>The view's pickers: a save dialog (suggested name, extension), a folder dialog (title key) and an
    /// open dialog for a .tnpack. Each gives the chosen local path or null.</summary>
    public Func<string, string, Task<string?>>? PickSaveFile { get; set; }
    public Func<string, Task<string?>>? PickFolder { get; set; }
    public Func<Task<string?>>? PickPackage { get; set; }

    public bool ExchangeOpen { get => _exchangeOpen; private set => Set(ref _exchangeOpen, value); }

    public bool ExchangeBusy
    {
        get => _exchangeBusy;
        private set { if (Set(ref _exchangeBusy, value)) Raise(nameof(ExchangeIdle)); }
    }

    public bool ExchangeIdle => !_exchangeBusy && !_askingRestore && !_askingSwap;

    /// <summary>The panel's report line (test_notes' report text block).</summary>
    public string ExchangeReport => _exchangeReportKey is { } key ? Tx(key) : _exchangeReport;

    private void SetExchangeReport(string text = "", string? key = null)
    {
        _exchangeReport = text;
        _exchangeReportKey = key;
        Raise(nameof(ExchangeReport));
    }

    public bool AskingRestore
    {
        get => _askingRestore;
        private set { if (Set(ref _askingRestore, value)) Raise(nameof(ExchangeIdle)); }
    }

    public bool AskingSwap
    {
        get => _askingSwap;
        private set { if (Set(ref _askingSwap, value)) { Raise(nameof(ExchangeIdle)); Raise(nameof(SwapQuestion)); } }
    }

    public string RestoreQuestion => Tx("ink.xchg.restore_ask");
    public string SwapQuestion => Tx("ink.xchg.swap_ask", Translate(_swapSummary));

    private ExchangePaths Paths => _env.ExchangePaths;

    private void OpenExchange()
    {
        if (_session is null || _gesture || _exporting) return;
        CommitTyping();
        EndTextEdit();
        AskingRestore = AskingSwap = false;
        SetExchangeReport();
        ExchangeOpen = true;
    }

    private void CloseExchange()
    {
        if (_exchangeBusy) return;
        AskingRestore = AskingSwap = false;
        ExchangeOpen = false;
    }

    /// <summary>The saved note, or null with test_notes' refusal shown (unsaved changes).</summary>
    private (string Path, Guid Id)? Saved()
    {
        if (_session is null) return null;
        if (IsRecordingActive) { SetExchangeReport(key: "ink.audio.export_wait"); return null; }
        if (_session.HasChanges) { SetExchangeReport(key: "ink.xchg.unsaved"); return null; }
        return (Entry.Path, _session.Document.Id);
    }

    private string BaseName()
    {
        string title = string.IsNullOrWhiteSpace(Entry.Title) ? "test_notes_export" : Entry.Title.Trim();
        foreach (char c in Path.GetInvalidFileNameChars()) title = title.Replace(c, '_');
        return title.Length > 80 ? title[..80] : title;
    }

    private async Task Work(Func<string> work)
    {
        ExchangeBusy = true;
        SetExchangeReport(key: "ink.xchg.running");
        try { SetExchangeReport(await Task.Run(work)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
                                       or ArgumentException or NotSupportedException or System.Text.Json.JsonException)
        { SetExchangeReport(Tx("ink.xchg.failed", ErrorLabel(ex))); }
        finally { ExchangeBusy = false; }
    }

    /// <summary>One format of the 匯出格式中心: tnote, tnpack, txt, md or vault (tests call it with the target).</summary>
    public async Task ExportFormatAsync(string format, string? target = null)
    {
        if (_exchangeBusy || Saved() is not { } note) return;
        var paths = Paths;
        if (format == "vault")
        {
            target ??= PickFolder is null ? null : await PickFolder("ink.xchg.pick_vault");
            if (target is null) return;
            await Work(() =>
            {
                var r = NoteExchange.ExportVault(note.Path, note.Id, target, paths);
                return Tx("ink.xchg.done_vault", r.DirectoryPath, r.PageCount, r.LinkCount, r.ImageCount, r.OmittedNonTextElements);
            });
            return;
        }
        var kind = format switch
        {
            "tnote" => NoteExportFormat.Tnote, "tnpack" => NoteExportFormat.Tnpack, "txt" => NoteExportFormat.Txt,
            "md" => NoteExportFormat.Markdown, _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
        string ext = "." + format;
        target ??= PickSaveFile is null ? null : await PickSaveFile(BaseName() + ext, ext);
        if (target is null) return;
        await Work(() =>
        {
            string made = NoteExchange.Export(note.Path, note.Id, kind, target, paths);
            if (kind != NoteExportFormat.Tnpack) return Tx("ink.xchg.done_file", made);
            var info = PortableNotebookPackage.Inspect(made);
            return Tx("ink.xchg.done_tnpack", info.Title, info.PageCount, info.Manifest.Recordings.Count, info.PackageSha256);
        });
    }

    /// <summary>可攜備份: inspect, restore, publish, list, swap (test_notes PortableNotebook_Click). Tests pass the
    /// package and folders; the screen asks for them.</summary>
    public async Task PortableAsync(string action, string? package = null, string? folder = null, string? second = null)
    {
        if (_exchangeBusy || Saved() is not { } note) return;
        async Task<string?> Package() => package ?? (PickPackage is null ? null : await PickPackage());
        async Task<string?> Folder(string key) => PickFolder is null ? null : await PickFolder(key);
        switch (action)
        {
            case "inspect":
                if (await Package() is not { } p1) return;
                await Work(() =>
                {
                    var info = PortableNotebookPackage.Inspect(p1);
                    return Tx("ink.xchg.inspected", info.Title, info.PageCount, info.Manifest.Recordings.Count, info.Manifest.DocumentId, info.PackageSha256);
                });
                return;
            case "restore":
                if (await Package() is not { } p2) return;
                if ((folder ?? await Folder("ink.xchg.pick_folder")) is not { } f2) return;
                _restorePackage = p2; _restoreFolder = f2;
                AskingRestore = true;
                return;
            case "publish":
                if (await Package() is not { } p3) return;
                if ((folder ?? await Folder("ink.xchg.pick_folder")) is not { } f3) return;
                await Work(() => Tx("ink.xchg.published", PortableNotebookPackage.PublishImmutableSnapshot(p3, f3)));
                return;
            case "list":
                if ((folder ?? await Folder("ink.xchg.pick_folder")) is not { } f4) return;
                await Work(() =>
                {
                    var stored = NoteExchange.LoadSaved(note.Path, note.Id).Document;
                    var snapshots = PortableNotebookPackage.ListVerifiedSnapshots(f4, stored.Id);
                    return snapshots.Count == 0 ? Tx("ink.xchg.none") : Tx("ink.xchg.versions", snapshots.Count, string.Join("\n", snapshots.Select(x =>
                        x.Manifest.CreatedUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture) + " | " + x.PackageSha256[..16])));
                });
                return;
            case "swap":
                if ((folder ?? await Folder("ink.xchg.pick_folder")) is not { } first) return;
                if ((second ?? await Folder("ink.xchg.pick_folder2")) is not { } other) return;
                ExchangeBusy = true;
                try
                {
                    var stored = await Task.Run(() => NoteExchange.LoadSaved(note.Path, note.Id).Document);
                    var plan = await Task.Run(() => OfflineSnapshotExchange.Preview(first, other, stored.Id));
                    _swapPlan = plan;
                    _swapSummary = new("ink.xchg.swap_summary", stored.Id, plan.ToLeft, plan.ToRight, plan.OnBoth.Length);
                    SetExchangeReport();
                    AskingSwap = true;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
                                               or InvalidOperationException or NotSupportedException)
                { SetExchangeReport(Tx("ink.xchg.failed", ErrorLabel(ex))); }
                finally { ExchangeBusy = false; }
                return;
        }
    }

    /// <summary>The answer to 隔離還原確認 (是 restores to the new folder; 否 writes nothing).</summary>
    public async Task AnswerRestoreAsync(bool yes)
    {
        if (!_askingRestore) return;
        AskingRestore = false;
        string? package = _restorePackage, folder = _restoreFolder;
        _restorePackage = _restoreFolder = null;
        if (!yes || package is null || folder is null) return;
        await Work(() => Tx("ink.xchg.restored", PortableNotebookPackage.RestoreToNewDirectory(package, folder)));
    }

    /// <summary>The answer to 離線版本交換預覽 (是 exchanges what the preview showed; 否 only reports the preview).</summary>
    public async Task AnswerSwapAsync(bool yes)
    {
        if (!_askingSwap) return;
        AskingSwap = false;
        var plan = _swapPlan;
        _swapPlan = null;
        if (plan is null) return;
        if (!yes) { SetExchangeReport(Tx("ink.xchg.swap_preview_only", Translate(_swapSummary))); return; }
        await Work(() =>
        {
            var done = OfflineSnapshotExchange.Apply(plan, explicitlyConfirmed: true);
            return Tx("ink.xchg.swapped", done.CopiedToLeft, done.CopiedToRight);
        });
    }

    // ------------------------------------------------------------------ 文字核對
    private bool _reviewOpen, _reviewChecked;
    private int _reviewChoice;
    private string _reviewInput = "", _reviewQuery = "";
    private UiText? _reviewStatus;
    private bool _reviewFromTestNotes;
    private LoadedNote? _reviewNote;
    private IReadOnlyList<ReviewSource> _reviewSources = [];
    private NoteEnrichmentIndex? _reviewState;
    private IReadOnlyList<ReviewedSearchHit> _reviewHits = [];
    private int _reviewHit = -1;

    public bool ReviewOpen { get => _reviewOpen; private set => Set(ref _reviewOpen, value); }
    public IReadOnlyList<string> ReviewChoices => _reviewNote is { } note
        ? _reviewSources.Select(s => Tx(s.SourceType == "pdf" ? "ink.review.pdf" : "ink.review.image",
            note.Document.Pages[s.PageNumber].Name, s.AssetId[..8])).ToList()
        : [];
    public int ReviewChoice { get => _reviewChoice; set { if (!_relabeling) Set(ref _reviewChoice, value); } }
    public string ReviewInput { get => _reviewInput; set => Set(ref _reviewInput, value ?? ""); }
    public bool ReviewChecked { get => _reviewChecked; set => Set(ref _reviewChecked, value); }
    public string ReviewQuery { get => _reviewQuery; set => Set(ref _reviewQuery, value ?? ""); }
    public string ReviewStatus => Translate(_reviewStatus)
        + (_reviewStatus?.Key == "ink.review.hint" && _reviewFromTestNotes ? "\n" + Tx("ink.review.from_test_notes") : "");
    private void SetReviewStatus(UiText text) => Set(ref _reviewStatus, text, nameof(ReviewStatus));
    public IReadOnlyList<string> ReviewHits => _reviewHits.Select(h => h.Preview).ToList();
    public int ReviewHit { get => _reviewHit; set { if (!_relabeling) Set(ref _reviewHit, value); } }

    /// <summary>Opens 文字核對 on the saved note (test_notes ReviewedText_Click); shows why when it cannot.</summary>
    public void OpenReview()
    {
        if (_session is null || _gesture || _exporting) return;
        CommitTyping();
        EndTextEdit();
        try
        {
            var loaded = NoteExchange.LoadSaved(Entry.Path, _session.Document.Id);
            var sources = NoteExchange.ReviewSources(loaded.Document);
            if (sources.Count == 0)
            {
                SetMessage("ink.review.open_failed", Tx("ink.review.none"));
                return;
            }
            var state = NoteExchange.LoadReview(loaded.Document, Paths);
            _reviewNote = loaded;
            _reviewSources = sources;
            _reviewState = state.Index;
            Raise(nameof(ReviewChoices));
            ReviewChoice = 0;
            ReviewInput = "";
            ReviewChecked = false;
            ReviewQuery = "";
            _reviewHits = [];
            Raise(nameof(ReviewHits));
            _reviewFromTestNotes = state.FromTestNotes;
            SetReviewStatus(new("ink.review.hint"));
            ReviewOpen = true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
                                       or ArgumentException or System.Text.Json.JsonException)
        {
            SetMessage("ink.review.open_failed", ErrorLabel(ex));
        }
    }

    public void CloseReview()
    {
        ReviewOpen = false;
        _reviewNote = null;
        _reviewState = null;
    }

    /// <summary>儲存候選／核對文字.</summary>
    public void SaveReview()
    {
        if (_reviewNote is null || _reviewState is null || _reviewChoice < 0 || _reviewChoice >= _reviewSources.Count) return;
        var doc = _reviewNote.Document;
        var source = _reviewSources[_reviewChoice];
        try
        {
            if (!_reviewNote.Assets.ContainsKey(source.AssetId)) throw new InvalidDataException(Tx("ink.review.missing_source"));
            var candidate = NoteEnrichmentStore.AddText(_reviewState, doc, source.PageId, source.AssetId, source.SourceType, _reviewInput);
            if (_reviewChecked) NoteEnrichmentStore.VerifyText(_reviewState, doc, candidate.Id);
            _reviewState = NoteExchange.SaveReview(doc, _reviewState, Paths);
            SetReviewStatus(new(_reviewChecked ? "ink.review.saved_verified" : "ink.review.saved_candidate"));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
                                       or ArgumentException or System.Text.Json.JsonException)
        {
            SetReviewStatus(new("ink.review.save_failed", ErrorLabel(ex)));
            try { _reviewState = NoteExchange.LoadReview(doc, Paths).Index; }
            catch (Exception again) when (again is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { _reviewState = null; }
        }
    }

    /// <summary>搜尋已核對文字.</summary>
    public void SearchReview()
    {
        if (_reviewNote is null || _reviewState is null) return;
        try
        {
            _reviewHits = NoteEnrichmentStore.SearchVerified(_reviewState, _reviewNote.Document, _reviewQuery);
            SetReviewStatus(new("ink.review.search_note"));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException)
        {
            _reviewHits = [];
            SetReviewStatus(new("ink.review.search_failed", ErrorLabel(ex)));
        }
        ReviewHit = -1;
        Raise(nameof(ReviewHits));
    }

    /// <summary>A search result: go to its page (test_notes' double click) and close 文字核對.</summary>
    public void GoToReviewHit()
    {
        if (_session is null || _reviewHit < 0 || _reviewHit >= _reviewHits.Count) return;
        Guid pageId = _reviewHits[_reviewHit].PageId;
        int index = _session.Document.Pages.FindIndex(p => p.Id == pageId);
        if (index < 0) return;
        CloseReview();
        GoTo(index);
    }
}
