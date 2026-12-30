using System.Collections.ObjectModel;
using Avalonia.Threading;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Links;
using DuplexScanPDF.Notes.Markdown;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>One frontmatter field in the properties panel (E7 A): a simple value or a list can be changed or removed;
/// anything else shows its text only.</summary>
public sealed class MdPropertyRow : NotesViewModelBase
{
    private string _value;
    public MdPropertyRow(MdField field, Action<MdPropertyRow> apply, Action<MdPropertyRow> remove)
    {
        Key = field.Key;
        IsList = field.IsList;
        CanEdit = field.IsList || field.IsSimpleScalar;
        Original = field.IsList ? string.Join(", ", field.Values) : field.Values.Count > 0 ? field.Values[0] : "";
        if (!CanEdit)
        {
            string first = field.Raw.Split('\n')[0];
            int colon = first.IndexOf(':', StringComparison.Ordinal);
            string rest = colon >= 0 ? first[(colon + 1)..].Trim() : "";
            Original = field.Values.Count > 0 ? string.Join("、", field.Values) : rest.Length > 0 ? rest : "…";
        }
        _value = Original;
        ApplyCommand = new RelayCommand(() => apply(this), () => CanEdit && IsChanged);
        RemoveCommand = new RelayCommand(() => remove(this), () => CanEdit);
    }
    public string Key { get; }
    public bool IsList { get; }
    public bool CanEdit { get; }
    public bool IsReadOnly => !CanEdit;
    public string Original { get; }
    public string Value { get => _value; set { if (Set(ref _value, value ?? "")) { Raise(nameof(IsChanged)); ApplyCommand.NotifyCanExecuteChanged(); } } }
    public bool IsChanged => !string.Equals(_value.Trim(), Original, StringComparison.Ordinal);
    public RelayCommand ApplyCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public string KeyText => Key + (IsList ? Tx("md.prop.list") : "");
    /// <summary>A list's values: split at commas (or 、).</summary>
    public IReadOnlyList<string> Values => _value.Split([',', '、', '，'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>LN2: a Markdown note's page. Reading (E3 A) shows the note laid out; 編輯 / Ctrl+E opens the source
/// editor; Ctrl+E there shows the typed text laid out and back. 儲存 / Ctrl+S goes through
/// <see cref="MdNoteFiles.SaveText"/> (E2 A); a changed title renames the file and, when other notes link to it, asks
/// to update them (E11 A). Task boxes (E4 A) and properties (E7 A) write one change at a time.</summary>
public sealed partial class NoteDetailViewModel
{
    private string _mdText = "", _mdEdit = "";
    private bool _mdPreview, _mdBusy, _mdOutside, _deleteAsking;
    private int _readingVersion;
    private Guid? _reopenId;
    private MdRenameResult? _mdRename;
    private Action? _afterLeave;
    private MdCompletion? _completion;

    /// <summary>The note's text as read (it matched the scan).</summary>
    public string MdText => _mdText;
    /// <summary>The source editor's text.</summary>
    public string MdEditText
    {
        get => _mdEdit;
        set { if (Set(ref _mdEdit, value ?? "")) { Raise(nameof(HasUnsavedMd)); if (_mdPreview) BumpReading(); } }
    }
    /// <summary>The typed text (or title) is not saved yet: leaving asks first.</summary>
    public bool HasUnsavedMd => Entry.IsMarkdownNote && _editing &&
        (!string.Equals(_mdEdit, _mdText, StringComparison.Ordinal) || !string.Equals(WikiLinks.NormalizeTitle(EditTitle), WikiLinks.NormalizeTitle(_originalTitle), StringComparison.Ordinal));
    public bool IsMdPreview { get => _mdPreview; private set { if (Set(ref _mdPreview, value)) { MdRaise(); BumpReading(); } } }
    public bool IsMdSource => Entry.IsMarkdownNote && _editing && !_mdPreview && !_editLoading;
    public bool IsMdReading => Entry.IsMarkdownNote && !_loading && _problem is null && (!_editing || _mdPreview);
    /// <summary>What the reading view lays out: the typed text while editing, else the file's.</summary>
    public string ReadingText => _editing ? _mdEdit : _mdText;
    /// <summary>Changes whenever <see cref="ReadingText"/> should be laid out again.</summary>
    public int ReadingVersion => _readingVersion;
    public bool IsMdBusy { get => _mdBusy; private set { if (Set(ref _mdBusy, value)) MdCommands(); } }
    /// <summary>E2 risk: another program changed the note while it was being edited.</summary>
    public bool ChangedOutside { get => _mdOutside; private set { if (Set(ref _mdOutside, value)) Raise(nameof(ChangedOutsideText)); } }
    public string ChangedOutsideText => _mdOutside ? Tx("md.changed_outside") : "";
    public bool CanOpenInWorkbench => Entry.IsMarkdownNote && _owner.OpenInWorkbench is not null;
    public bool ShowInkButton => !Entry.IsMarkdownNote && IsViewing;
    public bool ShowMdTools => Entry.IsMarkdownNote && IsViewing && !IsWindowCopy;
    public bool ShowMdEditTools => Entry.IsMarkdownNote && _editing;
    public string PreviewButtonKey => _mdPreview ? "md.mode.source" : "md.mode.reading";
    /// <summary>The source editor's list (E5 A).</summary>
    public MdCompletion Completion => _completion ??= new MdCompletion(() => _owner.Entries, () => Entry, k => Tx(k)) { Language = Language };
    /// <summary>Asks the source editor to put text at its cursor (a template).</summary>
    public event Action<string>? InsertRequested;
    public event Action? ReadingChanged;

    public RelayCommand ToggleMdModeCommand => _toggleMode ??= new RelayCommand(ToggleMdMode, () => Entry.IsMarkdownNote && !IsWindowCopy);
    public RelayCommand OpenInWorkbenchCommand => _openBench ??= new RelayCommand(() => { if (_owner.OpenInWorkbench is { } open) _ = open(Entry.Path); }, () => CanOpenInWorkbench);
    public RelayCommand DeleteMdCommand => _delete ??= new RelayCommand(() => DeleteAsking = true, () => Entry.IsMarkdownNote && !_editing && !_mdBusy && !IsWindowCopy);
    public RelayCommand ConfirmDeleteCommand => _confirmDelete ??= new RelayCommand(() => _ = DeleteMdAsync(), () => !_mdBusy);
    public RelayCommand CancelDeleteCommand => _cancelDelete ??= new RelayCommand(() => DeleteAsking = false);
    public RelayCommand InsertTemplateCommand => _insertTemplate ??= new RelayCommand(() => _owner.OpenTemplates(this), () => Entry.IsMarkdownNote && _editing);
    public RelayCommand LeaveSaveCommand => _leaveSave ??= new RelayCommand(() => _ = LeaveAnswerAsync(save: true));
    public RelayCommand LeaveDiscardCommand => _leaveDiscard ??= new RelayCommand(() => _ = LeaveAnswerAsync(save: false));
    public RelayCommand LeaveCancelCommand => _leaveCancel ??= new RelayCommand(() => IsLeaveAsking = false);
    public RelayCommand AddPropertyCommand => _addProperty ??= new RelayCommand(() => _ = AddPropertyAsync(), () => !_editing && !_mdBusy && NewPropertyKey.Trim().Length > 0);
    public RelayCommand LinkMentionsCommand => _linkMentions ??= new RelayCommand(() => _ = LinkMentionsAsync(), () => Mentions.Any(m => m.IsChecked) && !_mdBusy && !_editing);
    private RelayCommand? _toggleMode, _openBench, _delete, _confirmDelete, _cancelDelete, _insertTemplate, _leaveSave, _leaveDiscard, _leaveCancel, _addProperty, _linkMentions;

    private void MdRaise()
    {
        Raise(nameof(IsMdSource)); Raise(nameof(IsMdReading)); Raise(nameof(ReadingText)); Raise(nameof(HasUnsavedMd));
        Raise(nameof(ShowInkButton)); Raise(nameof(ShowMdTools)); Raise(nameof(ShowMdEditTools)); Raise(nameof(PreviewButtonKey));
        MdCommands();
    }

    private void MdCommands()
    {
        _toggleMode?.NotifyCanExecuteChanged(); _delete?.NotifyCanExecuteChanged(); _confirmDelete?.NotifyCanExecuteChanged();
        _insertTemplate?.NotifyCanExecuteChanged(); _addProperty?.NotifyCanExecuteChanged(); _linkMentions?.NotifyCanExecuteChanged();
        foreach (var r in MdPropertyRows) { r.ApplyCommand.NotifyCanExecuteChanged(); r.RemoveCommand.NotifyCanExecuteChanged(); }
    }

    private void BumpReading() { _readingVersion++; Raise(nameof(ReadingVersion)); Raise(nameof(ReadingText)); ReadingChanged?.Invoke(); }

    /// <summary>E3 A: Ctrl+E. Reading: start editing. Editing: the typed text laid out, and back.</summary>
    public void ToggleMdMode()
    {
        if (!Entry.IsMarkdownNote || IsWindowCopy) return;
        if (!_editing) { if (CanEdit) _ = BeginMdEditAsync(); return; }
        Completion.Close();
        IsMdPreview = !_mdPreview;
    }

    // ------------------------------------------------------------ loading (LN1's reader, plus the text and the rows)
    private void MdLoaded(MdDocument doc)
    {
        _mdText = doc.Text;
        MdPropertyRows.Clear();
        foreach (var f in doc.Frontmatter.Fields) MdPropertyRows.Add(new MdPropertyRow(f, row => _ = ApplyPropertyAsync(row), row => _ = RemovePropertyAsync(row)) { Language = Language });
        Raise(nameof(HasMdPropertyRows));
        BumpReading();
        MdRaise();
    }

    public ObservableCollection<MdPropertyRow> MdPropertyRows { get; } = [];
    public bool HasMdPropertyRows => MdPropertyRows.Count > 0;
    private string _newKey = "", _newValue = "";
    public string NewPropertyKey { get => _newKey; set { if (Set(ref _newKey, value ?? "")) _addProperty?.NotifyCanExecuteChanged(); } }
    public string NewPropertyValue { get => _newValue; set => Set(ref _newValue, value ?? ""); }

    // ------------------------------------------------------------ E2 A: edit, save, cancel
    private TaskCompletionSource? _editWhenLoaded;

    /// <summary>LN3 (T3 A): the document line (from 0) the editor puts its cursor on when it opens (a task of 待辦).</summary>
    public int? GoToLine { get; set; }

    /// <summary>Open the editor once the note has loaded (a note just made: today's note, one from a template).</summary>
    public Task EditWhenLoadedAsync()
    {
        if (!_loading) return BeginMdEditAsync();
        _editWhenLoaded ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return _editWhenLoaded.Task;
    }

    private void MdEditIfAsked()
    {
        if (_editWhenLoaded is not { } asked) return;
        _editWhenLoaded = null;
        _ = BeginMdEditAsync().ContinueWith(_ => asked.TrySetResult(), TaskScheduler.Default);
    }

    public async Task BeginMdEditAsync()
    {
        if (!CanEdit || !Entry.IsMarkdownNote) return;
        IsEditing = true;
        IsEditLoading = true;
        EditMessage = "";
        try
        {
            string text = await Task.Run(() =>
            {
                byte[] bytes = SafeRead(Entry.Path);
                if (!string.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), Entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("NOTE_CHANGED_SINCE_SCAN");
                if (!MdParser.TryDecode(bytes, out string t, out _)) throw new InvalidDataException("MD_NOT_UTF8");
                return t;
            });
            _mdText = text;
            _originalTitle = Entry.Title;
            EditTitle = Entry.Title;
            _mdEdit = text;
            Raise(nameof(MdEditText));
            IsMdPreview = false;
            ChangedOutside = false;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            IsEditing = false;
            if (ex.Message == "NOTE_CHANGED_SINCE_SCAN") SetEditMessage("detail.edit.changed"); else SetEditMessage("detail.edit.failed", ErrorLabel(ex, "error.write"));
        }
        finally { IsEditLoading = false; MdRaise(); }
    }

    private void MdCancel()
    {
        _mdEdit = _mdText;
        Raise(nameof(MdEditText));
        _mdPreview = false;
        ChangedOutside = false;
        _completion?.Close();
        BumpReading();
        MdRaise();
    }

    /// <param name="renameOthers">null: ask first when the title changed and other notes link to it.</param>
    public async Task SaveMdAsync(bool? renameOthers)
    {
        if (!_editing || _saving || !Entry.IsMarkdownNote) return;
        string title = WikiLinks.NormalizeTitle(EditTitle);
        if (title.Length == 0) { SetEditMessage("detail.title.empty"); return; }
        bool titleChanged = !string.Equals(title, WikiLinks.NormalizeTitle(_originalTitle), StringComparison.Ordinal);
        bool textChanged = !string.Equals(_mdEdit, _mdText, StringComparison.Ordinal);
        if (!titleChanged && !textChanged) { CancelEdit(); SetNotice("detail.save.unchanged"); return; }
        RenamePlan? plan = null;
        if (titleChanged)
        {
            plan = RenamePlanner.Plan(_owner.Entries, Entry.DocumentId, title);
            if (plan.Problems.Contains("NEW_TITLE_TAKEN")) { SetEditMessage("detail.title.taken", title); return; }
            if (plan.Problems.Contains("NEW_TITLE_NOT_LINKABLE")) { SetEditMessage("detail.title.unusable"); return; }
            if (plan.Problems.Contains("NEW_TITLE_NOT_FILE")) { SetEditMessage("md.title.not_file"); return; }
            if (plan.Problems.Contains("NEW_FILE_EXISTS")) { SetEditMessage("md.title.file_exists", title); return; }
            if (renameOthers is null && plan.Notes.Count > 0)
            {
                Rename = new RenameDialogViewModel(plan, all => _ = SaveMdAsync(all), () => Rename = null, () => _ = RestoreAsync(), CloseRenameAfterDone) { Language = Language };
                return;
            }
            if (renameOthers != true) plan = plan with { Notes = [] };
        }
        IsSaving = true;
        SetEditMessage("detail.save.saving");
        var store = new RestorePointStore(_env.RestoreDirectory);
        var entries = _owner.Entries;
        var dialog = Rename;
        if (dialog is not null) dialog.IsBusy = true;
        var progress = new Progress<int>(n => { if (dialog is not null) dialog.Progress = n; });
        string text = _mdEdit;
        NoteWriteResult result;
        MdRenameResult? renamed = null;
        try
        {
            if (plan is not null)
            {
                renamed = await Task.Run(() => MdRenameApplier.Apply(store, plan, entries, Entry, textChanged ? text : null, progress));
                result = renamed.Result;
            }
            else result = await Task.Run(() => MdNoteFiles.SaveText(store, Entry, text));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            string zh = DuplexScanPDF.Dsp.ShellText.Get(DuplexScanPDF.Dsp.ShellText.Zh, "error.write");
            result = new NoteWriteResult(null, [], [zh]) { RefusedText = [NoteMessage.Of("detail.restore_point.failed", zh, DuplexScanPDF.Dsp.ShellText.Get(DuplexScanPDF.Dsp.ShellText.Lang(true), "error.write"))] };
        }
        IsSaving = false;
        _lastPoint = result.Point;
        _mdRename = renamed;
        _owner.LastSave = result;
        Guid id = renamed?.NewPath is { } np ? NotesIndexer.MarkdownId(np) : Entry.DocumentId;
        _reopenId = id;
        int excess = 0;
        try { excess = store.Excess().Count; } catch (IOException) { } catch (UnauthorizedAccessException) { }
        if (dialog is not null)
        {
            dialog.IsBusy = false;
            dialog.SetOutcome(result, excess, store.Root);
            dialog.CanRestore = result.Point is not null && result.Written > 0;
            dialog.IsDone = true;
            _owner.RaiseSaveFinished(result);
            return;
        }
        if (result.Items.FirstOrDefault(i => i.Status == "SAVED_AS_CONFLICT_COPY") is { } copy)
        {
            // the file changed elsewhere: it is left as it is; what was typed is in the copy beside it
            _mdText = _mdEdit;
            IsEditing = false;
            MdRaise();
            await _owner.ReopenAfterSaveAsync(id, Tx("detail.rename.conflict_copy", Path.GetFileName(copy.ConflictCopyPath ?? copy.Path)), result);
            return;
        }
        if (result.Completed)
        {
            _mdText = _mdEdit;
            IsEditing = false;
            string keep = excess > 0 ? Tx("detail.restore_point.excess", RestorePointStore.Keep, excess, store.Root) : "";
            if (result.Items.FirstOrDefault(i => i.Status == "SAVED_OTHER_VERSION_AS_COPY") is { } other)
            {
                string copyName = Path.GetFileName(other.ConflictCopyPath ?? other.Path);
                await _owner.ReopenAfterSaveAsync(id, Tx("detail.save.other_version", copyName), result);
                _owner.Detail?.SetSavedNotice(copyName, result.Point?.Directory, excess, store);
                return;
            }
            await _owner.ReopenAfterSaveAsync(id, Tx("detail.save.done", result.Point?.Directory) + keep, result);
            _owner.Detail?.SetSavedNotice(null, result.Point?.Directory, excess, store);
            return;
        }
        SetEditResult(result);
        _owner.RaiseSaveFinished(result);
    }

    // ------------------------------------------------------------ E2 A: leaving with typed text not saved
    private bool _leaveAsking;
    public bool IsLeaveAsking { get => _leaveAsking; private set => Set(ref _leaveAsking, value); }

    /// <summary>Called by the notes centre before it leaves this page. False: it waits for 儲存／不儲存／取消.</summary>
    internal bool MayLeave(Action then)
    {
        if (!HasUnsavedMd) return true;
        _afterLeave = then;
        IsLeaveAsking = true;
        return false;
    }

    private async Task LeaveAnswerAsync(bool save)
    {
        IsLeaveAsking = false;
        var then = _afterLeave;
        _afterLeave = null;
        if (save)
        {
            var before = _owner.Detail;
            await SaveMdAsync(renameOthers: false);
            if (_owner.Detail is { HasUnsavedMd: true } || (_owner.Detail == before && before?.IsEditing == true)) return;          // not saved: stay
        }
        else CancelEdit();
        then?.Invoke();
    }

    // ------------------------------------------------------------ E4 A: a task box, E7 A: properties
    /// <summary>The reading view's task box on document line <paramref name="line"/>.</summary>
    public void ToggleTask(int line)
    {
        if (!Entry.IsMarkdownNote || IsWindowCopy) return;
        if (_editing)
        {
            if (MdEdits.ToggleTask(_mdEdit, line) is { } changed) MdEditText = changed;
            return;
        }
        if (MdEdits.TaskState(_mdText, line) is null) return;
        _ = WriteMdAsync(MdEdits.ToggleTaskJob(Entry, line), "task: " + Path.GetFileName(Entry.Path), "md.task.saved");
    }

    private Task ApplyPropertyAsync(MdPropertyRow row) =>
        WriteMdAsync(row.IsList ? MdEdits.SetListJob(Entry, row.Key, row.Values) : MdEdits.SetFieldJob(Entry, row.Key, row.Value.Trim()),
            "property: " + Path.GetFileName(Entry.Path), "md.prop.saved");

    private Task RemovePropertyAsync(MdPropertyRow row) =>
        WriteMdAsync(MdEdits.RemoveFieldJob(Entry, row.Key), "property: " + Path.GetFileName(Entry.Path), "md.prop.removed");

    private Task AddPropertyAsync()
    {
        string key = NewPropertyKey.Trim(), value = NewPropertyValue.Trim();
        if (key.Length == 0 || key.IndexOfAny([':', '#', '\n', '\r', '[', ']', '{', '}', ',']) >= 0) { SetNotice("md.prop.bad_key"); return Task.CompletedTask; }
        if (MdPropertyRows.Any(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase))) { SetNotice("md.prop.exists", key); return Task.CompletedTask; }
        bool list = key is "tags" or "aliases" or "tag" or "alias" or "cssclasses";
        var job = list ? MdEdits.SetListJob(Entry, key, value.Split([',', '、', '，'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                       : MdEdits.SetFieldJob(Entry, key, value);
        return WriteMdAsync(job, "property: " + Path.GetFileName(Entry.Path), "md.prop.saved");
    }

    /// <summary>One change through <see cref="MdNoteWriter"/> (its own restore point), then the page from the new scan.</summary>
    private async Task WriteMdAsync(MdTextJob job, string reason, string doneKey)
    {
        if (_mdBusy) return;
        IsMdBusy = true;
        NoteWriteResult r;
        var store = new RestorePointStore(_env.RestoreDirectory);
        try { r = await Task.Run(() => MdNoteWriter.Apply(store, reason, [job])); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            r = new NoteWriteResult(null, [new NoteWriteItem(Entry.Path, Entry.Title, "FAILED", ex.Message)], []);
        }
        IsMdBusy = false;
        _owner.LastSave = r;
        if (r.Completed && r.Written > 0) { await _owner.ReopenAfterSaveAsync(Entry.DocumentId, Tx(doneKey), r); return; }
        if (r.Completed) { SetNotice("detail.save.unchanged"); _owner.RaiseSaveFinished(r); return; }
        Notice = string.Join("\n", RenameDialogViewModel.Describe(r, Language));
        _owner.RaiseSaveFinished(r);
    }

    // ------------------------------------------------------------ E11 A: 未連結提及 → 轉成連結
    private async Task LinkMentionsAsync()
    {
        var chosen = Mentions.Where(m => m.IsChecked && m.Mention is not null).Select(m => m.Mention!).ToList();
        if (chosen.Count == 0 || _mdBusy) return;
        IsMdBusy = true;
        var store = new RestorePointStore(_env.RestoreDirectory);
        string title = WikiLinks.NormalizeTitle(Entry.Title);
        NoteWriteResult r;
        try { r = await Task.Run(() => MentionLinks.Apply(store, title, chosen)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            r = new NoteWriteResult(null, [], [ex.Message]);
        }
        IsMdBusy = false;
        _lastPoint = r.Point;
        _owner.LastSave = r;
        string message = string.Join("\n", RenameDialogViewModel.Describe(r, Language));
        await _owner.ReopenAfterSaveAsync(Entry.DocumentId, r.Completed ? TxCount("md.mentions.linked", r.Written) : message, r, stayIfMissing: true);
    }

    // ------------------------------------------------------------ E12 A: 刪除 → _to_delete
    public bool DeleteAsking { get => _deleteAsking; private set { if (Set(ref _deleteAsking, value)) Raise(nameof(DeleteQuestion)); } }
    public string DeleteQuestion => Backlinks.Count == 0 ? Tx("md.delete.ask", Path.GetFileName(Entry.Path))
        : Tx("md.delete.ask_linked", Path.GetFileName(Entry.Path), string.Join("、", Backlinks.Select(b => b.Title).Distinct().Take(10)));

    private async Task DeleteMdAsync()
    {
        DeleteAsking = false;
        IsMdBusy = true;
        string root = _owner.RootOf(Entry.Path);
        var now = _env.Now().LocalDateTime;
        var (path, problem) = await Task.Run(() => MdNoteFiles.MoveToDeleted(Entry, root, now));
        IsMdBusy = false;
        if (path is null) { Notice = TxMessage(problem); return; }
        await _owner.AfterMdDeletedAsync(Entry, path);
    }

    // ------------------------------------------------------------ the reading view's links
    /// <summary>A [[link]] of the reading view: the note it names (title, alias or path below the folder), or "建立「X」.md？".</summary>
    public void OpenMdLink(string target)
    {
        var found = ResolveLink(target);
        if (found is { } e) _owner.OpenEntry(e);
        else PendingCreate = WikiLinks.NormalizeTitle(target);
    }

    internal NoteIndexEntry? ResolveLink(string target)
    {
        string t = WikiLinks.NormalizeTitle(target.Replace('\\', '/'));
        var notes = _owner.Entries.Where(e => e.IsLinkedNote).ToList();
        if (t.Contains('/'))
            return notes.FirstOrDefault(e => e.IsMarkdownNote && (string.Equals(e.RelativeKey, t, StringComparison.OrdinalIgnoreCase) || e.RelativeKey.EndsWith("/" + t, StringComparison.OrdinalIgnoreCase)));
        return notes.FirstOrDefault(e => WikiLinks.TitleComparer.Equals(WikiLinks.NormalizeTitle(e.Title), t))
            ?? notes.FirstOrDefault(e => e.Aliases.Any(a => WikiLinks.TitleComparer.Equals(a, t)));
    }

    /// <summary>E4 A: <c>![[note]]</c>: that note's title and text (a .md's body, a .tnote's page texts), one level only.
    /// Runs off the screen thread.</summary>
    public (string Title, string? Text, NoteIndexEntry? Entry) LoadEmbed(string target)
    {
        var e = ResolveLink(target);
        if (e is null) return (target, null, null);
        try
        {
            if (e.IsMarkdownNote) return (e.Title, MdParser.Load(e.Path).Body, e);
            return (e.Title, NoteSearch.SearchableText(TestNotes.DocumentCore.NoteArchive.Load(e.Path).Document), e);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException) { return (e.Title, null, e); }
    }

    /// <summary>E4 A: where a picture of this note is (null: not found, or from the web, which is never loaded).</summary>
    public string? PicturePath(string target) => MdAttachments.Resolve(_owner.RootOf(Entry.Path), Entry.Path, target);

    /// <summary>E4 A: a #tag of the reading view: back to the notes, searching for it.</summary>
    public void OpenTag(string tag) => _owner.SearchTag(tag);

    /// <summary>E6 A: a picture pasted into the source editor: saved into Attachments\, its embed goes in at the cursor.</summary>
    public async Task<string?> SavePastedPictureAsync(byte[] png)
    {
        string root = _owner.RootOf(Entry.Path);
        var now = _env.Now();
        var saved = await Task.Run(() => MdAttachments.SaveBytes(root, png, ".png", now));
        if (!saved.Ok) { EditMessage = TxMessage(saved.Problem); return null; }
        return saved.Embed;
    }

    /// <summary>E6 A: picture files dropped on the source editor: copied into Attachments\ (never moved).</summary>
    public async Task<string?> SaveDroppedPicturesAsync(IReadOnlyList<string> files)
    {
        string root = _owner.RootOf(Entry.Path);
        var results = await Task.Run(() => files.Take(20).Select(f => MdAttachments.CopyFile(root, f)).ToList());
        var bad = results.Where(r => !r.Ok && r.Problem is not null).Select(r => TxMessage(r.Problem!)).ToList();
        if (bad.Count > 0) EditMessage = string.Join("\n", bad);
        var embeds = results.Where(r => r.Ok).Select(r => r.Embed!).ToList();
        return embeds.Count == 0 ? null : string.Join("\n", embeds);
    }

    /// <summary>A template chosen while editing: its text (variables filled) goes in at the cursor.</summary>
    internal void InsertAtCursor(string text) => InsertRequested?.Invoke(text);

    /// <summary>The watcher found this note changed by another program.</summary>
    internal void NoteChangedOutside() { if (_editing) ChangedOutside = true; }
}
