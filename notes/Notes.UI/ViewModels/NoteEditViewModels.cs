using System.Collections.ObjectModel;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Links;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>One line of the <c>[[</c> list: an existing note (<see cref="Insert"/> is its link text, with the NC-D3
/// short ID when the title is shared) or "建立新筆記「…」" (<see cref="CreateTitle"/>).</summary>
public sealed class CompletionItem : NotesViewModelBase
{
    private bool _selected;
    public string LabelValue { get; init; } = "";
    public string? LabelKey { get; init; }
    public object?[] LabelArgs { get; init; } = [];
    public string Label => LabelKey is null ? LabelValue : Tx(LabelKey, LabelArgs);
    public string Hint => HintKey is null ? "" : Tx(HintKey, HintArgs);
    public string? HintKey { get; init; }
    public object?[] HintArgs { get; init; } = [];
    public required string Insert { get; init; }
    public string? CreateTitle { get; init; }
    public bool HasHint => Hint.Length > 0;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
}

/// <summary>The continuous text (FlowText) of one page in edit mode, with its <c>[[</c> suggestions.</summary>
public sealed partial class EditPageViewModel : NotesViewModelBase
{
    private string _text;
    private bool _open;
    private int _selected;
    private int _start = -1, _end = -1;
    private readonly Func<string, IReadOnlyList<CompletionItem>> _suggest;
    private readonly Action<CompletionItem> _chosen;

    public EditPageViewModel(int number, string name, string text, Func<string, IReadOnlyList<CompletionItem>> suggest, Action<CompletionItem> chosen)
    {
        Number = number; Name = name; _text = text; _suggest = suggest; _chosen = chosen;
        ChooseCommand = new RelayCommand(p => { if (p is CompletionItem c) Accept(c); });
        Rebuild();          // S6.83k (K5 A)
    }

    public int Number { get; }
    public string Name { get; }
    public string Heading => Name.Length > 0 ? Tx("detail.page.named", Number, Name) : Tx("detail.page.number", Number);
    public string Text
    {
        get => _text;
        set
        {
            string old = _text;
            if (!Set(ref _text, value ?? "")) return;
            Changed?.Invoke();
            if (!_composingParts) TextEdited(old, _text);          // S6.83k (K5 A)
        }
    }
    public ObservableCollection<CompletionItem> Suggestions { get; } = [];
    public bool IsCompletionOpen { get => _open; private set => Set(ref _open, value); }
    public string Query { get; private set; } = "";
    public RelayCommand ChooseCommand { get; }
    public event Action? Changed;
    /// <summary>Raised after a suggestion is inserted: where the caret should go.</summary>
    public event Action<int>? CaretRequested;
    /// <summary>When the list last opened or changed (Stopwatch ticks), for the link-edit timing.</summary>
    public long LastSuggestTicks { get; private set; }

    /// <summary>Called by the text box whenever text or caret move. Opens the list when the caret is inside an
    /// unclosed <c>[[…</c> on the same line (at most 100 characters, no brackets or '|').</summary>
    public void UpdateCompletion(string text, int caret)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        int s = text.LastIndexOf("[[", Math.Max(0, caret - 1), StringComparison.Ordinal);
        if (caret < 2 || s < 0 || s + 2 > caret) { Close(); return; }
        string q = text[(s + 2)..caret];
        if (q.Length > WikiLinks.MaxTitleLength || q.IndexOfAny(['[', ']', '|', '\r', '\n']) >= 0) { Close(); return; }
        int end = caret;
        if (text.AsSpan(caret).StartsWith("]]")) end = caret + 2;
        if (IsCompletionOpen && q == Query && s == _start) { _end = end; return; }
        _start = s; _end = end; Query = q;
        Suggestions.Clear();
        foreach (var item in _suggest(q)) Suggestions.Add(item);
        _selected = 0;
        Mark();
        IsCompletionOpen = Suggestions.Count > 0;
        LastSuggestTicks = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    public void Close() { IsCompletionOpen = false; _start = -1; }


    public void Move(int delta)
    {
        if (Suggestions.Count == 0) return;
        _selected = (_selected + delta + Suggestions.Count) % Suggestions.Count;
        Mark();
    }

    public CompletionItem? Selected => IsCompletionOpen && _selected < Suggestions.Count ? Suggestions[_selected] : null;

    private void Mark() { for (int i = 0; i < Suggestions.Count; i++) Suggestions[i].IsSelected = i == _selected; }

    /// <summary>Replace the typed <c>[[…</c> (and a following <c>]]</c>) with the item's link text.</summary>
    public void Accept(CompletionItem item)
    {
        if (_start < 0 || _start > _text.Length || _end > _text.Length) { Close(); return; }
        string next = _text[.._start] + item.Insert + _text[_end..];
        int caret = _start + item.Insert.Length;
        Close();
        Text = next;
        CaretRequested?.Invoke(caret);
        _chosen(item);
    }
}

public sealed class RenameRow(string title, string path, int links) : NotesViewModelBase
{
    public string Title { get; } = title;
    public string Path { get; } = path;
    public int Links { get; } = links;
    public string Display => TxCount("detail.rename.row", Links, Title);
}

/// <summary>NC-D4: "其他 n 篇也一起改？" — the list of notes whose <c>[[old title]]</c> would change, then a progress
/// bar while they are written, then what was done and not done, with a way back through the restore point.</summary>
public sealed class RenameDialogViewModel : NotesViewModelBase
{
    private bool _busy, _done, _canRestore;
    private int _progress;
    private string _message = "";
    private NoteWriteResult? _outcome;
    private IReadOnlyList<RestoreResult>? _restoreResults;
    private int _excess;
    private string _storeRoot = "";

    public RenameDialogViewModel(RenamePlan plan, Action<bool> save, Action cancel, Action restore, Action close)
    {
        Plan = plan;
        Rows = plan.Notes.Select(n => new RenameRow(n.Title, n.Path, n.Links) { Language = Language }).ToList();
        AllCommand = new RelayCommand(() => save(true), () => !_busy && !_done && plan.CanApply);
        OnlyThisCommand = new RelayCommand(() => save(false), () => !_busy && !_done);
        CancelCommand = new RelayCommand(cancel, () => !_busy && !_done);
        RestoreCommand = new RelayCommand(restore, () => !_busy && _canRestore);
        CloseCommand = new RelayCommand(close, () => !_busy && _done);
        _message = plan.Problems.Contains("OLD_TITLE_AMBIGUOUS")
            ? NotesText.Format(Language, "detail.rename.ambiguous", plan.OldTitle)
            : NotesText.Get(Language, "detail.rename.backup_first");
        _messageKey = plan.Problems.Contains("OLD_TITLE_AMBIGUOUS") ? "detail.rename.ambiguous" : "detail.rename.backup_first";
        _messageArgs = plan.Problems.Contains("OLD_TITLE_AMBIGUOUS") ? [plan.OldTitle] : [];
    }

    public RenamePlan Plan { get; }
    public string Heading => TxCount("detail.rename.heading", Rows.Count);
    public string Explain => Tx("detail.rename.explain", Plan.OldTitle, Plan.NewTitle);
    public IReadOnlyList<RenameRow> Rows { get; }
    public RelayCommand AllCommand { get; }
    public RelayCommand OnlyThisCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand RestoreCommand { get; }
    public RelayCommand CloseCommand { get; }
    public ObservableCollection<string> ResultLines { get; } = [];
    public int ProgressMax => Rows.Count + 1;
    public int Progress { get => _progress; set => Set(ref _progress, value); }
    private string? _messageKey;
    private object?[] _messageArgs = [];
    public string Message { get => _restoreResults is not null ? NoteDetailViewModel.DescribeRestoreResults(_restoreResults, Language) :
        _outcome is { } result ? (result.Completed ? TxCount("detail.rename.completed", result.Written) : Tx("detail.rename.incomplete")) +
        (result.Point is not null ? Tx("detail.restore_point.path", result.Point.Directory) : "") +
        (_excess > 0 ? Tx("detail.restore_point.excess", RestorePointStore.Keep, _excess, _storeRoot) : "") :
        _messageKey is null ? _message : Tx(_messageKey, _messageArgs); set { _outcome = null; _restoreResults = null; _messageKey = null; Set(ref _message, value); } }
    public bool IsBusy { get => _busy; set { if (Set(ref _busy, value)) Refresh(); } }
    public bool IsDone { get => _done; set { if (Set(ref _done, value)) { Refresh(); Raise(nameof(IsAsking)); } } }
    public bool IsAsking => !_done;
    public bool CanRestore { get => _canRestore; set { if (Set(ref _canRestore, value)) Refresh(); } }
    public bool HadBlockingFailure => _outcome is { } result &&
        (result.Refused.Count > 0 || result.Items.Any(i => i.Status == "FAILED"));

    private void Refresh()
    {
        AllCommand.NotifyCanExecuteChanged(); OnlyThisCommand.NotifyCanExecuteChanged(); CancelCommand.NotifyCanExecuteChanged();
        RestoreCommand.NotifyCanExecuteChanged(); CloseCommand.NotifyCanExecuteChanged();
    }

    protected override void OnLanguageChanged()
    {
        foreach (var row in Rows) row.Language = Language;
        if (_outcome is not null || _restoreResults is not null) RefreshResultLines();
    }

    internal void SetOutcome(NoteWriteResult result, int excess, string storeRoot)
    {
        _outcome = result; _restoreResults = null; _excess = excess; _storeRoot = storeRoot;
        RefreshResultLines(); Raise(nameof(Message));
    }

    internal void SetRestoreResults(IReadOnlyList<RestoreResult> results)
    {
        _restoreResults = results;
        RefreshResultLines(); Raise(nameof(Message));
    }

    private void RefreshResultLines()
    {
        ResultLines.Clear();
        if (_outcome is not null) foreach (var line in Describe(_outcome, Language)) ResultLines.Add(line);
        if (_restoreResults is not null) ResultLines.Add(NoteDetailViewModel.DescribeRestoreResults(_restoreResults, Language));
    }

    internal static IEnumerable<string> Describe(NoteWriteResult r, string lang = DuplexScanPDF.Dsp.ShellText.Zh)
    {
        for (int n = 0; n < r.Refused.Count; n++)
        {
            string why = n < r.RefusedText.Count ? NotesText.Message(lang, r.RefusedText[n], r.Refused[n]) : r.Refused[n];
            yield return NotesText.Format(lang, "detail.rename.refused", why);
        }
        foreach (var i in r.Items)
            yield return i.Status switch
            {
                "WRITTEN" => NotesText.Format(lang, "detail.rename.written", i.Title),
                "UNCHANGED" => NotesText.Format(lang, "detail.rename.unchanged", i.Title),
                "SAVED_AS_CONFLICT_COPY" => NotesText.Format(lang, "detail.rename.conflict_copy", System.IO.Path.GetFileName(i.ConflictCopyPath ?? i.Path)),
                "SAVED_OTHER_VERSION_AS_COPY" => NotesText.Format(lang, "detail.save.other_version", System.IO.Path.GetFileName(i.ConflictCopyPath ?? i.Path)),
                "SKIPPED_CONFLICT" => NotesText.Format(lang, "detail.rename.skipped", i.Title),
                "FAILED" => NotesText.Format(lang, "detail.rename.failed", i.Title, i.Error),
                _ => NotesText.Format(lang, "detail.rename.not_changed", i.Title),
            };
    }
}
