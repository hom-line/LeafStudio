using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.History;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>LN4 (H3, H5 A): 版本歷史 on a Markdown note's page, and 復原 after a version was put back.</summary>
public sealed partial class NoteDetailViewModel
{
    private HistoryViewModel? _history;
    private RestorePoint? _historyUndo;
    private RelayCommand? _openHistory, _undoHistory;

    public bool ShowMdHistory => Entry.IsMarkdownNote && !IsWindowCopy && _problem is null;
    public HistoryViewModel? History
    {
        get => _history;
        private set { if (Set(ref _history, value)) Raise(nameof(IsHistoryOpen)); }
    }
    public bool IsHistoryOpen => _history is not null;
    public RelayCommand OpenHistoryCommand => _openHistory ??= new RelayCommand(() => { if (IsHistoryOpen) CloseHistory(); else OpenHistory(); }, () => ShowMdHistory);

    /// <summary>H5 A: the restore point of the version just put back (復原 puts the text before it back).</summary>
    public bool HasHistoryUndo => _historyUndo is not null;
    public RelayCommand UndoHistoryCommand => _undoHistory ??= new RelayCommand(() => LastHistoryWork = UndoHistoryAsync(), () => _historyUndo is not null && !_mdBusy);
    /// <summary>Tests wait for it.</summary>
    public Task LastHistoryWork { get; private set; } = Task.CompletedTask;

    public HistoryViewModel OpenHistory()
    {
        if (_history is { } open) return open;
        var vm = new HistoryViewModel(this, _owner, new NoteHistory(_env.HistoryDirectory)) { Language = Language };
        History = vm;
        _ = vm.ReloadAsync();
        return vm;
    }

    public void CloseHistory() => History = null;

    internal void SetHistoryUndo(RestorePoint? point)
    {
        _historyUndo = point;
        Raise(nameof(HasHistoryUndo));
        UndoHistoryCommand.NotifyCanExecuteChanged();
    }

    private async Task UndoHistoryAsync()
    {
        if (_historyUndo is not { } point) return;
        SetHistoryUndo(null);
        var results = await _owner.RestoreAsync(point);
        bool ok = results.Count > 0 && results.All(r => r.Status is "RESTORED" or "NOT_NEEDED");
        await _owner.ReopenAfterSaveAsync(Entry.DocumentId, Tx(ok ? "history.undone" : "history.undo_failed"), null, stayIfMissing: true);
    }
}
