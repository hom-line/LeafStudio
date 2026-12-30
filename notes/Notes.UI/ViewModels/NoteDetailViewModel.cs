using System.Collections.ObjectModel;
using Avalonia.Threading;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Links;
using DuplexScanPDF.Notes.Markdown;
using DuplexScanPDF.Notes.UI.Preview;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.UI.ViewModels;

public sealed class DetailPage : NotesViewModelBase
{
    private PagePreviewModel? _preview;
    public required int Number { get; init; }
    public required string Name { get; init; }
    public required string FlowText { get; init; }
    public required double AspectHeight { get; init; }   // preview height for a 320 px wide page
    public string Heading => Name.Length > 0 ? Tx("detail.page.named", Number, Name) : Tx("detail.page.number", Number);
    public bool HasFlowText => FlowText.Length > 0;
    public PagePreviewModel? Preview { get => _preview; set => Set(ref _preview, value); }
}

public sealed class LinkItem(string title, string context, NoteIndexEntry? target, bool ambiguous = false) : NotesViewModelBase
{
    public string Title { get; } = title;
    public string Context { get; } = context;
    public NoteIndexEntry? Target { get; } = target;
    public bool Ambiguous { get; } = ambiguous;
    public bool IsResolved => Target is not null;
    /// <summary>A link to a title no note has: clicking asks whether to create it.</summary>
    public bool IsUnresolved => Target is null && !Ambiguous;
    public bool CanClick => !Ambiguous;
    public string Tip => IsUnresolved ? Tx("detail.link.create.tip") : Context;
    private bool _checked;
    /// <summary>LN2 (E11 A): an unlinked mention, ticked for 轉成連結.</summary>
    public UnlinkedMention? Mention { get; init; }
    public bool IsMention => Mention is not null;
    public bool IsChecked { get => _checked; set { if (Set(ref _checked, value)) CheckedChanged?.Invoke(); } }
    internal Action? CheckedChanged { get; set; }
    public string Display => IsResolved ? Title
        : Ambiguous ? Tx("detail.link.ambiguous", Title)
        : Tx("detail.link.missing", Title);
}

/// <summary>One note (N1 ⑥): pages, backlinks, links. The file must still match the SHA-256 recorded by the scan;
/// otherwise nothing is shown except the reason. N3 (NC-D13 A): "編輯文字" edits only the title and each page's
/// continuous text, with <c>[[</c> suggestions; saving goes through <see cref="NoteTextWriter"/> (restore point,
/// read-back check) and a changed title offers to update the other notes' links (NC-D4).</summary>
public sealed partial class NoteDetailViewModel : NotesViewModelBase, IDisposable
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly AllNotesViewModel _owner;
    private readonly NotesEnvironment _env;
    private readonly ThumbnailCache _thumbs;
    private InkEditorViewModel? _ink;
    private string? _problem;
    private bool _loading = true;
    private bool _editing, _saving, _editLoading;
    private string _editTitle = "", _originalTitle = "", _editMessage = "", _notice = "";
    private IReadOnlyList<string> _originalFlows = [];
    private RenameDialogViewModel? _rename;
    private string? _pendingCreate;
    private Notes.Edit.RestorePoint? _lastPoint;
    private NoteTextSnapshot? _editSnapshot;
    private string? _problemKey, _editMessageKey, _noticeKey;
    private object?[] _problemArgs = [], _editMessageArgs = [], _noticeArgs = [];
    private NoteMessage? _editCoreMessage, _noticeCoreMessage;
    private NoteWriteResult? _editResult;
    private (string? CopyName, string? RestorePath, int Excess, int Keep, string StoreRoot)? _savedNotice;

    public NoteDetailViewModel(NoteIndexEntry entry, AllNotesViewModel owner, NotesEnvironment env, ThumbnailCache thumbs, Action? closeWindow = null)
    {
        IsWindowCopy = closeWindow is not null;
        Entry = entry;
        _owner = owner;
        _env = env;
        OpenLinkCommand = new RelayCommand(p =>
        {
            if (p is LinkItem { Target: { } t }) owner.OpenEntry(t);
            else if (p is LinkItem { IsUnresolved: true } u) PendingCreate = u.Title;
            else if (p is LinkItem { Mention: { } m }) owner.OpenEntry(m.Source);
        });
        EditCommand = new RelayCommand(() => _ = entry.IsMarkdownNote ? BeginMdEditAsync() : BeginEditAsync(), () => CanEdit);
        _thumbs = thumbs;
        EditInkCommand = new RelayCommand(() => OpenInk(0), () => CanEdit && _ink is null && !entry.IsMarkdownNote);
        CancelEditCommand = new RelayCommand(CancelEdit, () => _editing && !_saving);
        SaveCommand = new RelayCommand(() => _ = entry.IsMarkdownNote ? SaveMdAsync(null) : SaveAsync(null), () => _editing && !_saving && !_editLoading);
        CreatePendingCommand = new RelayCommand(() => _ = CreatePendingAsync());
        CancelPendingCommand = new RelayCommand(() => PendingCreate = null);
        BackCommand = closeWindow is null ? owner.CloseDetailCommand : new RelayCommand(closeWindow);          // S6.83j J8: a window of its own closes
        ShowInGraphCommand = new RelayCommand(() => owner.OpenGraph(entry.DocumentId), () => entry.IsLinkedNote);
        FindMentionsCommand = new RelayCommand(() => _ = FindMentionsAsync(), () => entry.IsLinkedNote && !_findingMentions);
        if (!entry.IsLinkedNote)
        {
            _loading = false;
            if (entry.Status.StartsWith("INVALID", StringComparison.Ordinal)) SetProblem("detail.problem.invalid", entry.Status["INVALID: ".Length..]);
            else if (entry.Kind == ".tncanvas") SetProblem("detail.problem.board");
            else SetProblem("detail.problem.listed");
            return;
        }
        var graph = owner.BuildGraph();
        foreach (var b in graph.Backlinks(entry.DocumentId))
            Backlinks.Add(new LinkItem(b.Source.Title, b.Context, owner.Entries.FirstOrDefault(e => e.IsLinkedNote && e.DocumentId == b.Source.Id)) { Language = Language });
        foreach (var e in graph.Edges.Where(e => e.From == entry.DocumentId))
            OutLinks.Add(new LinkItem(e.Label, e.Context, owner.Entries.FirstOrDefault(x => x.IsLinkedNote && x.DocumentId == e.To)) { Language = Language });
        foreach (var u in graph.Unresolved.Where(u => u.From == entry.DocumentId))
            OutLinks.Add(new LinkItem(u.Target, u.Context, null) { Language = Language });
        var titleCounts = owner.Entries.Where(x => x.IsLinkedNote)
            .GroupBy(x => WikiLinks.NormalizeTitle(x.Title), WikiLinks.TitleComparer)
            .ToDictionary(g => g.Key, g => g.ToList(), WikiLinks.TitleComparer);
        var shownAmbiguous = new HashSet<string>(WikiLinks.TitleComparer);
        foreach (var link in entry.Links)
        {
            if (!titleCounts.TryGetValue(link.Target, out var same) || same.Count < 2) continue;
            if (same.Count(x => WikiLinks.MatchesShortId(x.DocumentId, link.IdPrefix)) == 1) continue;
            if (shownAmbiguous.Add(link.Target)) OutLinks.Add(new LinkItem(link.Target, link.Context, null, ambiguous: true) { Language = Language });
        }
        if (entry.IsMarkdownNote) { LoadMarkdown(entry); return; }
        var token = _cancel.Token;
        string temp = Path.Combine(env.DataDirectory, "tmp");
        _ = Task.Run(() =>
        {
            try
            {
                var loaded = NoteFiles.LoadVerified(entry);
                var pages = loaded.Document.Pages.Select((p, i) => new DetailPage
                {
                    Number = i + 1, Name = p.Name ?? "", FlowText = p.FlowText ?? "",
                    AspectHeight = p.Width > 0 ? Math.Round(320 * p.Height / p.Width) : 450,
                    Language = Language,
                }).ToList();
                Dispatcher.UIThread.Post(() => { foreach (var p in pages) Pages.Add(p); Loading = false; LoadedChanged(); });
                bool needsEngine = loaded.Document.Pages.Any(p => p.PdfBackground is not null);
                var engine = needsEngine ? env.Engine.Get() : null;
                for (int i = 0; i < pages.Count && !token.IsCancellationRequested; i++)
                {
                    var model = PagePreviewModel.Build(loaded, i, engine, env.Engine.Problem, thumbs, temp, pixelBox: 640);
                    var page = pages[i];
                    Dispatcher.UIThread.Post(() => page.Preview = model);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Dispatcher.UIThread.Post(() => { if (ex.Message == "NOTE_CHANGED_SINCE_SCAN") SetProblem("detail.problem.changed"); else SetProblem("detail.problem.open_failed", ErrorLabel(ex, "error.read")); Loading = false; LoadedChanged(); });
            }
        }, token).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    // ------------------------------------------------------------ LN1: a Markdown note (read only)
    private string _mdBody = "";
    private int _mdWords;
    public bool IsMarkdown => Entry.IsMarkdownNote;
    public string MdBody { get => _mdBody; private set { if (Set(ref _mdBody, value)) Raise(nameof(HasMdBody)); } }
    public bool HasMdBody => _mdBody.Length > 0;
    public ObservableCollection<string> MdProperties { get; } = [];
    public bool HasMdProperties => MdProperties.Count > 0;
    public string MdPropertiesHeading => Tx("detail.md.properties");
    public string MdTagsText => Entry.Tags.Count == 0 ? "" : Tx("detail.md.tags", string.Join(" ", Entry.Tags.Select(t => "#" + t)));
    public bool HasMdTags => Entry.Tags.Count > 0;

    private void LoadMarkdown(NoteIndexEntry entry)
    {
        var token = _cancel.Token;
        _ = Task.Run(() =>
        {
            try
            {
                byte[] bytes = SafeRead(entry.Path);
                if (!string.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("NOTE_CHANGED_SINCE_SCAN");
                var doc = MdParser.Load(bytes);
                var props = doc.Frontmatter.Fields.Select(f => f.Key + "：" + (f.Values.Count > 0 ? string.Join("、", f.Values) : RawValue(f))).ToList();
                Dispatcher.UIThread.Post(() =>
                {
                    if (token.IsCancellationRequested) return;
                    foreach (string p in props) MdProperties.Add(p);
                    _mdWords = doc.Words;
                    MdBody = doc.Body.Trim('\r', '\n');
                    MdLoaded(doc);
                    Raise(nameof(HasMdProperties)); Raise(nameof(InfoText));
                    Loading = false; LoadedChanged();
                });
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Dispatcher.UIThread.Post(() => { if (ex.Message == "NOTE_CHANGED_SINCE_SCAN") SetProblem("detail.problem.changed"); else SetProblem("detail.problem.open_failed", ErrorLabel(ex, "error.read")); Loading = false; LoadedChanged(); });
            }
        }, token).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    /// <summary>A key this reader does not split into values (a nested map): what follows its colon, or … for more lines.</summary>
    private static string RawValue(MdField f)
    {
        string first = f.Raw.Split('\n')[0];
        int colon = first.IndexOf(':', StringComparison.Ordinal);
        string rest = colon >= 0 ? first[(colon + 1)..].Trim() : "";
        return rest.Length > 0 ? rest : "…";
    }

    private static byte[] SafeRead(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MdParser.MaxBytes) throw new InvalidDataException("MD_TOO_LARGE");
        return File.ReadAllBytes(path);
    }

    // ------------------------------------------------------------ LN1: 未連結提及 (found when asked: it reads every note)
    private bool _findingMentions, _mentionsSearched;
    public RelayCommand FindMentionsCommand { get; }
    public ObservableCollection<LinkItem> Mentions { get; } = [];
    public bool IsFindingMentions { get => _findingMentions; private set { if (Set(ref _findingMentions, value)) { Raise(nameof(MentionsHeading)); FindMentionsCommand.NotifyCanExecuteChanged(); } } }
    public bool MentionsSearched { get => _mentionsSearched; private set { if (Set(ref _mentionsSearched, value)) { Raise(nameof(HasNoMentions)); Raise(nameof(MentionsHeading)); Raise(nameof(ShowMentionsHint)); } } }
    public bool CanFindMentions => Entry.IsLinkedNote;
    public bool HasNoMentions => _mentionsSearched && Mentions.Count == 0;
    /// <summary>LN2 (E11 A): there are mentions to tick and turn into links.</summary>
    public bool HasMentions => Mentions.Count > 0 && !IsWindowCopy;
    public bool ShowMentionsHint => Entry.IsLinkedNote && !_mentionsSearched;
    public string MentionsHeading => _mentionsSearched ? TxCount("detail.mentions.heading", Mentions.Count) : Tx("detail.mentions.title");
    public string MentionsHint => Tx(_findingMentions ? "detail.mentions.searching" : "detail.mentions.hint");
    /// <summary>Tests wait for this.</summary>
    internal Task? MentionsTask { get; private set; }

    private Task FindMentionsAsync()
    {
        if (_findingMentions || !Entry.IsLinkedNote) return Task.CompletedTask;
        IsFindingMentions = true; Raise(nameof(MentionsHint));
        var entries = _owner.Entries.ToList();
        var token = _cancel.Token;
        var target = Entry;
        MentionsTask = Task.Run(() =>
        {
            IReadOnlyList<UnlinkedMention> found;
            try { found = UnlinkedMentions.Find(LinkGraph.Build(entries, int.MaxValue), entries, target, null, token); }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidDataException) { found = []; }
            Dispatcher.UIThread.Post(() =>
            {
                if (token.IsCancellationRequested) return;
                Mentions.Clear();
                foreach (var m in found) { var item = new LinkItem(m.Source.Title, m.Context, m.Source) { Language = Language, Mention = m }; item.CheckedChanged = () => LinkMentionsCommand.NotifyCanExecuteChanged(); Mentions.Add(item); }
                IsFindingMentions = false; MentionsSearched = true;
                Raise(nameof(HasNoMentions)); Raise(nameof(HasMentions)); Raise(nameof(MentionsHeading)); Raise(nameof(MentionsHint));
            });
        }, token);
        return MentionsTask;
    }

    public NoteIndexEntry Entry { get; }
    public string Title => Entry.Title.Length > 0 ? Entry.Title : Tx("card.title.empty");
    public string InfoText => Entry.IsMarkdownNote ? TxCount("detail.info.md", _mdWords, NotesText.Time(Language, Entry.ModifiedUtc, DateTimeOffset.Now)) : TxCount("detail.info.pages", Entry.Pages, NotesText.Time(Language, Entry.ModifiedUtc, DateTimeOffset.Now)) +
                              (Entry.HasRecording ? Tx("detail.info.recording") : "") + (Entry.HasPdf ? Tx("detail.info.pdf") : "");
    public string PathText => Entry.Path;
    public string ReadOnlyNote => Tx(Entry.IsMarkdownNote ? "detail.read_only.md" : "detail.read_only");
    public ObservableCollection<DetailPage> Pages { get; } = [];
    public ObservableCollection<LinkItem> Backlinks { get; } = [];
    public ObservableCollection<LinkItem> OutLinks { get; } = [];
    public bool HasBacklinks => Backlinks.Count > 0;
    public bool HasOutLinks => OutLinks.Count > 0;
    public string BacklinksHeading => TxCount("detail.backlinks.heading", Backlinks.Count);
    public string OutLinksHeading => TxCount("detail.outlinks.heading", OutLinks.Count);
    public RelayCommand OpenLinkCommand { get; }
    public RelayCommand BackCommand { get; }
    /// <summary>N4: the relationship graph around this note.</summary>
    public RelayCommand ShowInGraphCommand { get; }

    public string? Problem { get => _problemKey is null ? _problem : Tx(_problemKey, _problemArgs); private set { _problemKey = null; if (Set(ref _problem, value)) Raise(nameof(HasProblem)); } }
    public bool HasProblem => _problem is not null;
    public bool Loading { get => _loading; private set { if (Set(ref _loading, value)) MdRaise(); } }

    public void Dispose() => _cancel.Cancel();

    private void SetProblem(string key, params object?[] args) { _problemKey = key; _problemArgs = args; _problem = Tx(key, args); Raise(nameof(Problem)); Raise(nameof(HasProblem)); }

    protected override void OnLanguageChanged()
    {
        foreach (var page in Pages) page.Language = Language;
        foreach (var page in EditPages) page.Language = Language;
        foreach (var link in Backlinks.Concat(OutLinks).Concat(Mentions)) link.Language = Language;
        foreach (var row in MdPropertyRows) row.Language = Language;
        if (_completion is not null) _completion.Language = Language;
        if (Rename is not null) Rename.Language = Language;
        if (InkEditor is not null) InkEditor.Language = Language;
        if (History is not null) History.Language = Language;          // LN4
    }

    // ------------------------------------------------------------ N3: edit title and text
    public RelayCommand EditCommand { get; }

    /// <summary>S4.6a (D207 A): 編輯手寫 switches the note page to handwriting.</summary>
    public RelayCommand EditInkCommand { get; }
    public InkEditorViewModel? InkEditor { get => _ink; private set { if (Set(ref _ink, value)) { Raise(nameof(HasInkEditor)); Commands(); } } }
    public bool HasInkEditor => _ink is not null;
    /// <summary>The handwriting editor has ink not saved yet (closing Leaf asks first).</summary>
    public bool HasUnsavedInk => _ink?.HasUnsaved == true;
    /// <summary>S4.6d1: a recording is open in the handwriting editor (closing Leaf stops and saves it first).</summary>
    public bool IsRecording => _ink?.IsRecordingActive == true;
    public Task<bool> StopRecordingAsync() => _ink?.StopRecordingAsync() ?? Task.FromResult(false);

    /// <summary>Opens the handwriting editor on a page (0-based).</summary>
    public void OpenInk(int page)
    {
        if (!CanEdit || _ink is not null) return;
        InkEditor = new InkEditorViewModel(Entry, _env, _thumbs, page, Language, async (id, notice, result) =>
        {
            InkEditor = null;
            if (result is not null && result.Written > 0) await _owner.ReopenAfterSaveAsync(id, notice, result);
        });
    }
    public RelayCommand CancelEditCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand CreatePendingCommand { get; }
    public RelayCommand CancelPendingCommand { get; }
    public ObservableCollection<EditPageViewModel> EditPages { get; } = [];
    public bool CanEdit => (Entry.IsVerifiedNote || Entry.IsMarkdownNote) && !_loading && _problem is null && !_editing && !IsWindowCopy;

    /// <summary>S6.83j J8 在新視窗開啟: a note in a window of its own is for reading (edit it in the notes centre).</summary>
    public bool IsWindowCopy { get; }
    public bool IsEditing { get => _editing; private set { if (Set(ref _editing, value)) { Raise(nameof(IsViewing)); Raise(nameof(CanEdit)); Commands(); MdRaise(); } } }
    public bool IsViewing => !_editing;
    public bool IsSaving { get => _saving; private set { if (Set(ref _saving, value)) Commands(); } }
    public bool IsEditLoading { get => _editLoading; private set { if (Set(ref _editLoading, value)) { Commands(); MdRaise(); } } }
    public string EditTitle { get => _editTitle; set => Set(ref _editTitle, value ?? ""); }
    public string EditMessage { get => _editCoreMessage is not null ? TxMessage(_editCoreMessage) : _editResult is not null ? string.Join("\n", RenameDialogViewModel.Describe(_editResult, Language)) : _editMessageKey is null ? _editMessage : Tx(_editMessageKey, _editMessageArgs); set { _editCoreMessage = null; _editResult = null; _editMessageKey = null; if (Set(ref _editMessage, value)) Raise(nameof(HasEditMessage)); } }
    public bool HasEditMessage => _editMessage.Length > 0;
    /// <summary>Shown at the top after a save (the page is reopened from the rescanned index).</summary>
    public string Notice { get => _noticeCoreMessage is not null ? TxMessage(_noticeCoreMessage) : _savedNotice is { } s ?
        (s.CopyName is null ? Tx("detail.save.done", s.RestorePath) + (s.Excess > 0 ? Tx("detail.restore_point.excess", s.Keep, s.Excess, s.StoreRoot) : "") : Tx("detail.save.other_version", s.CopyName)) :
        _noticeKey is null ? _notice : Tx(_noticeKey, _noticeArgs); set { _noticeCoreMessage = null; _savedNotice = null; _noticeKey = null; if (Set(ref _notice, value)) Raise(nameof(HasNotice)); } }
    private void SetEditMessage(string key, params object?[] args) { _editCoreMessage = null; _editResult = null; _editMessageKey = key; _editMessageArgs = args; _editMessage = Tx(key, args); Raise(nameof(EditMessage)); Raise(nameof(HasEditMessage)); }
    private void SetNotice(string key, params object?[] args) { _noticeCoreMessage = null; _savedNotice = null; _noticeKey = key; _noticeArgs = args; _notice = Tx(key, args); Raise(nameof(Notice)); Raise(nameof(HasNotice)); }
    private void SetCoreMessage(NoteMessage? message, string fallback)
    {
        if (_editing) { EditMessage = fallback; _editCoreMessage = message; }
        else { Notice = fallback; _noticeCoreMessage = message; }
    }
    private void SetEditResult(NoteWriteResult result) { EditMessage = string.Join("\n", RenameDialogViewModel.Describe(result, Language)); _editResult = result; }
    private void SetSavedNotice(string? copyName, string? restorePath, int excess, RestorePointStore store)
    {
        _savedNotice = (copyName, restorePath, excess, RestorePointStore.Keep, store.Root);
        _notice = Notice;
        Raise(nameof(Notice)); Raise(nameof(HasNotice));
    }
    public bool HasNotice => _notice.Length > 0;
    public RenameDialogViewModel? Rename { get => _rename; private set { if (Set(ref _rename, value)) Raise(nameof(IsRenameOpen)); } }
    public bool IsRenameOpen => _rename is not null;
    public string? PendingCreate { get => _pendingCreate; set { if (Set(ref _pendingCreate, value)) { Raise(nameof(HasPendingCreate)); Raise(nameof(PendingCreateText)); } } }
    public bool HasPendingCreate => _pendingCreate is not null;
    public string PendingCreateText => Entry.IsMarkdownNote ? Tx("md.create_prompt", _pendingCreate, Path.GetFileName(_owner.ImportTargetFolder))
        : Tx("detail.create_prompt", _pendingCreate, Path.GetFileName(_owner.ImportTargetFolder));

    private void Commands()
    {
        EditCommand.NotifyCanExecuteChanged(); EditInkCommand.NotifyCanExecuteChanged(); CancelEditCommand.NotifyCanExecuteChanged(); SaveCommand.NotifyCanExecuteChanged();
    }

    private void LoadedChanged() { Raise(nameof(CanEdit)); Commands(); MdEditIfAsked(); }

    /// <summary>Read title and text again from the file (it must still match the scan), then show the edit boxes.</summary>
    public async Task BeginEditAsync()
    {
        if (!CanEdit) return;
        IsEditing = true;
        IsEditLoading = true;
        EditMessage = "";
        try
        {
            var snapshot = await Task.Run(() => FlowTextEditor.ReadSnapshot(Entry));
            var title = snapshot.Document.Title;
            var flows = snapshot.Document.Pages.Select(p => p.FlowText ?? "").ToList();
            _editSnapshot = snapshot;
            _originalTitle = title; _originalFlows = flows;
            EditTitle = title;
            EditPages.Clear();
            for (int i = 0; i < flows.Count; i++)
            {
                string name = i < Pages.Count ? Pages[i].Name : "";
                EditPages.Add(new EditPageViewModel(i + 1, name, flows[i], Suggest, Chosen) { Language = Language });
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            IsEditing = false;
            if (ex.Message == "NOTE_CHANGED_SINCE_SCAN") SetEditMessage("detail.edit.changed"); else SetEditMessage("detail.edit.failed", ErrorLabel(ex, "error.write"));
        }
        finally { IsEditLoading = false; }
    }

    private void CancelEdit()
    {
        IsEditing = false;
        EditPages.Clear();
        EditMessage = "";
        Rename = null;
        _editSnapshot = null;
        if (Entry.IsMarkdownNote) MdCancel();
    }

    /// <summary>The <c>[[</c> list: up to 8 titles (not this note); a shared title inserts the NC-D3 short ID;
    /// a typed title no note has offers "建立新筆記「…」".</summary>
    internal IReadOnlyList<CompletionItem> Suggest(string typed)
    {
        var found = TitleSuggestions.Find(_owner.Entries.Where(e => e.DocumentId != Entry.DocumentId), typed, 8);
        var items = new List<CompletionItem>();
        foreach (var s in found)
        {
            string? withId = s.Ambiguous ? WikiLinks.Format(s.Title, null, s.DocumentId) : null;
            items.Add(new CompletionItem
            {
                LabelValue = s.Title,
                HintKey = s.Ambiguous ? "detail.suggest.same_title" : null,
                HintArgs = s.Ambiguous ? [WikiLinks.ShortId(s.DocumentId), Path.GetFileName(s.Path)] : [],
                Insert = withId ?? WikiLinks.Format(s.Title)!,
                Language = Language,
            });
        }
        string q = WikiLinks.NormalizeTitle(typed);
        if (q.Length > 0 && WikiLinks.IsLinkableTitle(q) &&
            !_owner.Entries.Any(e => e.IsVerifiedNote && WikiLinks.TitleComparer.Equals(WikiLinks.NormalizeTitle(e.Title), q)))
            items.Add(new CompletionItem { LabelKey = "detail.suggest.create", LabelArgs = [q], HintKey = "detail.suggest.folder", HintArgs = [Path.GetFileName(_owner.ImportTargetFolder)], Insert = WikiLinks.Format(q)!, CreateTitle = q, Language = Language });
        return items;
    }

    private void Chosen(CompletionItem item)
    {
        if (item.CreateTitle is { } t) _ = CreateNoteAsync(t);
    }

    private async Task CreatePendingAsync()
    {
        if (_pendingCreate is not { } title) return;
        PendingCreate = null;
        await CreateNoteAsync(title);
    }

    /// <summary>A new empty note with this title (never overwrites; " (2)" when the name is taken), then a rescan.</summary>
    public async Task CreateNoteAsync(string title)
    {
        string folder = _owner.ImportTargetFolder;
        bool md = Entry.IsMarkdownNote;          // LN2 (E10 A): a link of a Markdown note makes a Markdown note
        var r = await Task.Run(() => md ? Markdown.MdNoteFiles.Create(folder, title, "") : NewNote.Create(folder, title));
        SetCoreMessage(r.Text, TxMessage(r.Text, r.Message));
        if (r.Path is not null) await _owner.RescanAsync();
        _owner.RaiseNoteCreated(r);
    }

    /// <param name="renameOthers">null: ask first when the title changed and other notes link to it.</param>
    public async Task SaveAsync(bool? renameOthers)
    {
        if (!_editing || _saving) return;
        string title = WikiLinks.NormalizeTitle(EditTitle);
        var flows = EditPages.Select(p => p.Text).ToList();
        if (title.Length == 0) { SetEditMessage("detail.title.empty"); return; }
        bool titleChanged = !string.Equals(title, WikiLinks.NormalizeTitle(_originalTitle), StringComparison.Ordinal);
        if (!titleChanged && flows.Select(f => f.Replace("\r\n", "\n")).SequenceEqual(_originalFlows))
        {
            CancelEdit();
            SetNotice("detail.save.unchanged");
            return;
        }
        RenamePlan? plan = null;
        if (titleChanged)
        {
            plan = RenamePlanner.Plan(_owner.Entries, Entry.DocumentId, title);
            if (plan.Problems.Contains("NEW_TITLE_TAKEN")) { SetEditMessage("detail.title.taken", title); return; }
            if (plan.Problems.Contains("NEW_TITLE_NOT_LINKABLE")) { SetEditMessage("detail.title.unusable"); return; }
            if (renameOthers is null && plan.Notes.Count > 0)
            {
                Rename = new RenameDialogViewModel(plan, all => _ = SaveAsync(all), () => Rename = null, () => _ = RestoreAsync(), CloseRenameAfterDone) { Language = Language };
                return;
            }
        }
        IsSaving = true;
        SetEditMessage("detail.save.saving");
        var store = new RestorePointStore(_env.RestoreDirectory);
        var job = FlowTextEditor.Job(Entry, title, flows, _editSnapshot);
        var entries = _owner.Entries;
        var dialog = Rename;
        if (dialog is not null) dialog.IsBusy = true;
        var progress = new Progress<int>(n => { if (dialog is not null) dialog.Progress = n; });
        NoteWriteResult result;
        try
        {
            result = await Task.Run(() => renameOthers == true && plan is not null
                ? RenameApplier.Apply(store, plan, entries, job, progress)
                : NoteTextWriter.Apply(store, "edit: " + Path.GetFileName(Entry.Path), [job], progress));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            string zh = DuplexScanPDF.Dsp.ShellText.Get(DuplexScanPDF.Dsp.ShellText.Zh, "error.write");
            result = new NoteWriteResult(null, [], [zh])
            { RefusedText = [NoteMessage.Of("detail.restore_point.failed", zh, DuplexScanPDF.Dsp.ShellText.Get(DuplexScanPDF.Dsp.ShellText.Lang(true), "error.write"))] };   // S6.58: the current language's words
        }
        IsSaving = false;
        _lastPoint = result.Point;
        _owner.LastSave = result;
        int excess = 0;
        try { excess = store.Excess().Count; } catch (IOException) { } catch (UnauthorizedAccessException) { }
        string keep = excess > 0 ? Tx("detail.restore_point.excess", RestorePointStore.Keep, excess, store.Root) : "";
        if (dialog is not null)
        {
            dialog.IsBusy = false;
            dialog.SetOutcome(result, excess, store.Root);
            dialog.CanRestore = result.Point is not null && result.Written > 0;
            dialog.IsDone = true;
            _owner.RaiseSaveFinished(result);
            return;
        }
        if (result.Completed)
        {
            if (result.Items.FirstOrDefault(i => i.Status == "SAVED_OTHER_VERSION_AS_COPY") is { } bItem)
            {
                string copyName = Path.GetFileName(bItem.ConflictCopyPath ?? bItem.Path);
                await _owner.ReopenAfterSaveAsync(Entry.DocumentId, Tx("detail.save.other_version", copyName), result);
                _owner.Detail?.SetSavedNotice(copyName, result.Point?.Directory, excess, store);
                return;
            }
            await _owner.ReopenAfterSaveAsync(Entry.DocumentId, Tx("detail.save.done", result.Point?.Directory) + keep, result);
            _owner.Detail?.SetSavedNotice(null, result.Point?.Directory, excess, store);
            return;
        }
        SetEditResult(result);
        _owner.RaiseSaveFinished(result);
    }

    private void CloseRenameAfterDone()
    {
        bool ok = _rename is { HadBlockingFailure: false };
        string message = _rename?.Message ?? "";
        Rename = null;
        _ = _owner.ReopenAfterSaveAsync(_reopenId ?? Entry.DocumentId, message, null, stayIfMissing: !ok);
    }

    /// <summary>Put the files of the last save back from its restore point (only files still as written).</summary>
    internal static string DescribeRestoreResults(IReadOnlyList<RestoreResult> results, string lang = DuplexScanPDF.Dsp.ShellText.Zh)
    {
        int restoredCount = results.Count(r => r.Status is "RESTORED" or "RESTORED_WITH_CONFLICT");
        string text = NotesText.Count(lang, "detail.restore.count", restoredCount);
        var conflicts = results
            .Where(r => !string.IsNullOrEmpty(r.ConflictCopyPath) || r.Status == "RESTORED_WITH_CONFLICT")
            .Select(r =>
            {
                string copyName = !string.IsNullOrEmpty(r.ConflictCopyPath)
                    ? Path.GetFileName(r.ConflictCopyPath)
                    : NotesText.Get(lang, "detail.restore.conflict_copy");
                return NotesText.Format(lang, "detail.restore.other_version", copyName);
            })
            .ToList();
        if (conflicts.Count > 0) text += NotesText.Get(lang, "detail.restore.separator") + string.Join(NotesText.Get(lang, "detail.restore.separator"), conflicts);

        var refused = results.Where(r => r.Status == "REFUSED").ToList();
        if (refused.Count > 0)
            text += NotesText.Get(lang, "detail.restore.refused") + string.Join(NotesText.Get(lang, "detail.restore.list_separator"), refused.Select(r => NotesText.Format(lang, "detail.restore.item", Path.GetFileName(r.Path), r.Why)));

        var failed = results.Where(r => r.Status == "FAILED").ToList();
        if (failed.Count > 0)
            text += NotesText.Get(lang, "detail.restore.failed") + string.Join(NotesText.Get(lang, "detail.restore.list_separator"), failed.Select(r => NotesText.Format(lang, "detail.restore.item", Path.GetFileName(r.Path), r.Why)));
        return text;
    }

    public async Task RestoreAsync()
    {
        if (_lastPoint is not { } point) return;
        var store = new RestorePointStore(_env.RestoreDirectory);
        var dialog = Rename;
        if (dialog is not null) dialog.IsBusy = true;
        IReadOnlyList<RestoreResult> results;
        try { results = await Task.Run(() => store.Restore(point)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { results = [new RestoreResult(point.Directory, "REFUSED", ErrorLabel(ex, "error.write"))]; }
        if (_mdRename is { } renamed) { await Task.Run(() => MdRenameApplier.UndoName(renamed)); _reopenId = Entry.DocumentId; }
        string text = DescribeRestoreResults(results, Language);
        if (dialog is not null)
        {
            dialog.IsBusy = false;
            dialog.SetRestoreResults(results);
            dialog.CanRestore = false;
        }
        else EditMessage = text;
        await _owner.RescanAsync();
        _owner.RaiseRestoreFinished(results);
    }
}
