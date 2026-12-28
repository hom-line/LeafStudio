extern alias leafcore;

using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.11 (E2-E8 A): the block note editor in the 專案 page's 筆記 tab. One row per block: what kind it is, its
/// editor (or what it shows, for the kinds only shown), and its commands. The rows are built again only when the
/// blocks are added, removed, moved or replaced; typing changes the block in place. A long note builds its first
/// <see cref="Batch"/> rows, and more when scrolled near the end.</summary>
public sealed class NoteEditorView : UserControl
{
    public const int Batch = 200;

    public static class Names
    {
        public const string Editor = "ProjectsNoteEditor", Head = "ProjectsNoteHead", BackToNotes = "ProjectsNoteBackToNotes", Lock = "ProjectsNoteLock", Save = "ProjectsNoteSave",
            Undo = "ProjectsNoteUndo", Redo = "ProjectsNoteRedo", Pin = "ProjectsNotePin", Unpin = "ProjectsNoteUnpin", History = "ProjectsNoteHistory",
            Proposals = "ProjectsNoteProposals", AddFirst = "ProjectsNoteAddFirst", Blocks = "ProjectsNoteBlocks", Scroll = "ProjectsNoteScroll",
            AskPanel = "ProjectsNoteAsk", AskText = "ProjectsNoteAskText", AskSave = "ProjectsNoteAskSave", AskDiscard = "ProjectsNoteAskDiscard",
            AskStay = "ProjectsNoteAskStay", ConflictReload = "ProjectsNoteConflictReload", ConflictCopy = "ProjectsNoteConflictCopy",
            MarksSave = "ProjectsNoteMarksSave", MarksCancel = "ProjectsNoteMarksCancel", SidePanel = "ProjectsNoteSide", SideList = "ProjectsNoteSideList",
            SideView = "ProjectsNoteSideView", Restore = "ProjectsNoteRestore", Accept = "ProjectsNoteAccept", RejectProposal = "ProjectsNoteRejectProposal",
            CloseSide = "ProjectsNoteCloseSide", ImagePanel = "ProjectsNoteImagePanel", ImageList = "ProjectsNoteImageList", ImageAlt = "ProjectsNoteImageAlt",
            ImageGo = "ProjectsNoteImageGo", ImageCancel = "ProjectsNoteImageCancel", None = "ProjectsNoteNone",
            // S6.15 (K6 A)
            LinkPanel = "ProjectsNoteLinkPanel", LinkText = "ProjectsNoteLinkText", LinkQuery = "ProjectsNoteLinkQuery", LinkList = "ProjectsNoteLinkList",
            LinkGo = "ProjectsNoteLinkGo", LinkCancel = "ProjectsNoteLinkCancel", Backlinks = "ProjectsNoteBacklinks", Rename = "ProjectsNoteRename",
            RenamePanel = "ProjectsNoteRenamePanel", RenameText = "ProjectsNoteRenameText", RenameGo = "ProjectsNoteRenameGo", RenameCancel = "ProjectsNoteRenameCancel",
            // S6.16 (U9 A)
            ImportPanel = "ProjectsNoteImportPanel", ImportList = "ProjectsNoteImportList", ImportSummary = "ProjectsNoteImportSummary",
            ImportAlt = "ProjectsNoteImportAlt", ImportGo = "ProjectsNoteImportGo", ImportCancel = "ProjectsNoteImportCancel",
            Draft = "ProjectsNoteDraft", DraftWho = "ProjectsNoteDraftWho", Keep = "ProjectsNoteDraftKeep", Refuse = "ProjectsNoteDraftRefuse", Compare = "ProjectsNoteCompare",   // S6.35 (Q3, Q4 A)
            ImportSheet = "ProjectsNoteImportSheet";   // S6.17 (O8 A)

        /// <summary>S6.15: 反向連結 item k.</summary>
        public static string Backlink(int k) => "ProjectsNoteBacklink" + k.ToString(CultureInfo.InvariantCulture);

        /// <summary>Block i's row, and its parts: Block(i) + "Text", "Copy", "CopyAs", "Up", "Down", "Remove", "Add", "Level",
        /// "Ordered", "Cite", "Language", "Guess", "Tsv", "Picture", "AddRow", "RemoveRow", "AddCol", "RemoveCol",
        /// "Col" + c, "Cell" + r + "_" + c; S6.15: "LinkTo", "Link" + k, "Unlink" + k; S6.19: "Play", "Pause", "Seek", "Time",
        /// "Speed", "ClipStart", "ClipEnd", "ClipClear", "OpenAudio", "Stamp" + k.</summary>
        public static string Block(int i) => "ProjectsNoteBlock" + i.ToString(CultureInfo.InvariantCulture);
    }

    private readonly ProjectsViewModel _vm;
    private readonly ListBox _compare;
    private readonly WrapPanel _draftPanel;
    private readonly TextBlock _draftWho;
    private readonly Func<string, string> _t;
    private readonly UiPrefs? _prefs;
    private readonly bool _english;
    private readonly TextBlock _head, _lock, _none, _askText, _sideView, _linkText, _importSummary;
    private (string Note, bool Pinned)? _pinShown;
    private readonly LeafButton _back, _save, _undo, _redo, _pin, _unpin, _history, _proposals, _askSave, _askDiscard, _askStay, _conflictReload, _conflictCopy,
        _marksSave, _marksCancel, _restore, _accept, _rejectProposal, _closeSide, _imageGo, _imageCancel, _linkGo, _linkCancel, _rename, _renameGo, _renameCancel, _importGo, _importCancel;
    private readonly ComboBox _addFirst;
    private readonly StackPanel _blocks;
    private readonly ScrollViewer _scroll;
    private readonly Control _askPanel, _sidePanel, _imagePanel, _body, _linkPanel, _renamePanel, _importPanel;
    private readonly ListBox _sideList, _imageList, _linkList, _importList;
    private readonly ComboBox _importSheet;
    private readonly TextBox _imageAlt, _linkQuery, _renameText, _importAlt;
    private readonly WrapPanel _backlinks;
    private readonly Dictionary<EditBlock, TextBox> _texts = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<EditBlock, Image> _pictures = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<EditBlock, TextBlock> _links = new(ReferenceEqualityComparer.Instance);          // S6.83h (H11 A)
    private readonly Dictionary<EditBlock, AudioRow> _audio = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<EditBlock, (WrapPanel Bar, string Name, List<long> Shown)> _stamps = new(ReferenceEqualityComparer.Instance);
    private bool _audioSync;

    /// <summary>S6.19: an audio row's controls, moved as the file plays (the rows are not built again).</summary>
    private sealed record AudioRow(int Index, EditBlock Block, TextBlock Line, LeafButton Play, LeafButton Pause, Slider Seek, TextBlock Time,
        ComboBox Speed, LeafButton ClipStart, LeafButton ClipEnd, LeafButton ClipClear, LeafButton Open);
    private int _built = -1, _shown;
    private bool _building;

    public NoteEditorView(ProjectsViewModel vm, Func<string, string> text, UiPrefs? prefs, bool english)
    {
        _vm = vm;
        _t = text;
        _prefs = prefs;
        _english = english;
        Name = Names.Editor;

        _head = RecordsUi.Label(Names.Head, "", LeafMetrics.Body);
        _head.FontWeight = FontWeight.SemiBold;
        _head.TextWrapping = TextWrapping.Wrap;
        _lock = RecordsUi.Label(Names.Lock, "", LeafMetrics.Small, wrap: true, token: "Warn");
        _back = Btn(Names.BackToNotes, "projects.note.back_to_notes", LeafButtonKind.Secondary, () => { _vm.BackToNotes?.Invoke(); return Task.CompletedTask; });
        _save = Btn(Names.Save, "projects.note.save", LeafButtonKind.Primary, () => _vm.SaveNote());
        _undo = Btn(Names.Undo, "projects.note.undo", LeafButtonKind.Icon, () => { _vm.Undo(); return Task.CompletedTask; }, glyph: "undo");
        _redo = Btn(Names.Redo, "projects.note.redo", LeafButtonKind.Icon, () => { _vm.Redo(); return Task.CompletedTask; }, glyph: "redo");
        _pin = Btn(Names.Pin, "projects.note.pin", LeafButtonKind.Icon, () => _vm.PinNote(), glyph: "pin");
        _unpin = Btn(Names.Unpin, "projects.note.unpin", LeafButtonKind.Icon, () => _vm.UnpinNote(), glyph: "unpin");
        _history = Btn(Names.History, "projects.note.history", LeafButtonKind.Icon, () => _vm.ShowHistory(), glyph: "history");
        _proposals = Btn(Names.Proposals, "projects.note.proposals", LeafButtonKind.Icon, () => _vm.ShowProposals(), glyph: "annotation");
        _addFirst = AddMenu(Names.AddFirst, -1, T("projects.note.add_first"));

        _askText = RecordsUi.Label(Names.AskText, "", LeafMetrics.Small, wrap: true, token: "Warn");
        _askSave = Btn(Names.AskSave, "projects.note.ask.save", LeafButtonKind.Primary, () => _vm.AnswerUnsaved(0));
        _askDiscard = Btn(Names.AskDiscard, "projects.note.ask.discard", LeafButtonKind.Secondary, () => _vm.AnswerUnsaved(1));
        _askStay = Btn(Names.AskStay, "projects.note.ask.stay", LeafButtonKind.Secondary, () => _vm.AnswerUnsaved(2));
        _conflictReload = Btn(Names.ConflictReload, "projects.note.conflict.reload", LeafButtonKind.Secondary, () => _vm.ResolveNoteConflict(reload: true));
        _conflictCopy = Btn(Names.ConflictCopy, "projects.note.conflict.copy", LeafButtonKind.Primary, () => _vm.ResolveNoteConflict(reload: false));
        _marksSave = Btn(Names.MarksSave, "projects.note.marks.save", LeafButtonKind.Primary, () => _vm.SaveNote());
        _marksCancel = Btn(Names.MarksCancel, "projects.note.marks.cancel", LeafButtonKind.Secondary, () => { _vm.CancelAsk(); return Task.CompletedTask; });
        _askPanel = Stack(_askText, RecordsUi.Wrap(_askSave, _askDiscard, _askStay, _conflictReload, _conflictCopy, _marksSave, _marksCancel));
        _askPanel.Name = Names.AskPanel;

        _sideList = new ListBox { Name = Names.SideList, MaxHeight = 160, SelectionMode = SelectionMode.Single };
        AutomationProperties.SetName(_sideList, T("projects.note.side"));
        _sideList.SelectionChanged += (_, _) =>
        {
            if (_building) return;
            switch ((_sideList.SelectedItem as ListBoxItem)?.Tag)
            {
                case RevisionInfo r: _ = _vm.ViewRevision(r.Number); break;
                case ProposalInfo p: _ = _vm.ViewProposal(p); break;
            }
        };
        _sideView = RecordsUi.Label(Names.SideView, "", LeafMetrics.Small, wrap: true);
        _restore = Btn(Names.Restore, "projects.note.restore", LeafButtonKind.Primary, () => _vm.RestoreRevision());
        _accept = Btn(Names.Accept, "projects.note.accept", LeafButtonKind.Primary, () => _vm.AcceptProposal());
        _rejectProposal = Btn(Names.RejectProposal, "projects.note.reject", LeafButtonKind.Secondary, () => _vm.RejectProposal());
        _closeSide = Btn(Names.CloseSide, "projects.note.close_side", LeafButtonKind.Secondary, () => { _vm.CloseHistory(); return Task.CompletedTask; });
        // S6.35 (Q4 A): a list, because only the lines in view are built
        _compare = new ListBox { Name = Names.Compare, MaxHeight = 320, ItemTemplate = new FuncDataTemplate<CompareRow>((r, _) => CompareLine(r)) };
        AutomationProperties.SetName(_compare, T("projects.note.compare"));
        _sidePanel = Stack(_sideList, new ScrollViewer { Content = _sideView, MaxHeight = 200 }, _compare, RecordsUi.Wrap(_restore, _accept, _rejectProposal, _closeSide));
        _sidePanel.Name = Names.SidePanel;
        _draftWho = RecordsUi.Label(Names.DraftWho, "", LeafMetrics.Small, wrap: true);
        _draftPanel = RecordsUi.Wrap(_draftWho,
            Btn(Names.Keep, "projects.note.draft.keep", LeafButtonKind.Primary, () => _vm.PinNote()), Btn(Names.Refuse, "projects.note.draft.refuse", LeafButtonKind.Secondary, () => _vm.RefuseDraft()));
        _draftPanel.Name = Names.Draft;

        _imageList = new ListBox { Name = Names.ImageList, MaxHeight = 140, SelectionMode = SelectionMode.Single,
            ItemTemplate = new FuncDataTemplate<FileEntry>((f, _) => new TextBlock { Text = f?.Name ?? "" }) };
        AutomationProperties.SetName(_imageList, T("projects.note.image.list"));
        _imageAlt = new TextBox { Name = Names.ImageAlt, PlaceholderText = T("projects.note.image.alt"), MaxLength = 1000, MinWidth = 160 };
        AutomationProperties.SetName(_imageAlt, T("projects.note.image.alt"));
        _imageGo = Btn(Names.ImageGo, "projects.note.image.go", LeafButtonKind.Primary, () => _vm.InsertImage(_imageList.SelectedItem as FileEntry, _imageAlt.Text ?? ""));
        _imageCancel = Btn(Names.ImageCancel, "projects.note.image.cancel", LeafButtonKind.Secondary, () => { _vm.CancelInsertImage(); return Task.CompletedTask; });
        _imagePanel = Stack(RecordsUi.Label("", T("projects.note.image.pick"), LeafMetrics.Small, wrap: true), _imageList, RecordsUi.Wrap(_imageAlt, _imageGo, _imageCancel));
        _imagePanel.Name = Names.ImagePanel;

        // S6.15 (K6 A): 連結到筆記… chooses a note of the project
        _linkText = RecordsUi.Label(Names.LinkText, "", LeafMetrics.Small, wrap: true);
        _linkQuery = new TextBox { Name = Names.LinkQuery, PlaceholderText = T("projects.note.link.query"), MaxLength = 200, MinWidth = 160 };
        AutomationProperties.SetName(_linkQuery, T("projects.note.link.query"));
        _linkQuery.TextChanged += (_, _) => { if (!_building && _vm.LinkingAt is not null) _ = _vm.SearchLinks(_linkQuery.Text); };
        _linkList = new ListBox { Name = Names.LinkList, MaxHeight = 160, SelectionMode = SelectionMode.Single,
            ItemTemplate = new FuncDataTemplate<NoteInfo>((x, _) => new TextBlock { Text = x?.Title ?? "" }) };
        AutomationProperties.SetName(_linkList, T("projects.note.link.list"));
        _linkGo = Btn(Names.LinkGo, "projects.note.link.go", LeafButtonKind.Primary, () => { _vm.ConfirmLink(_linkList.SelectedItem as NoteInfo); return Task.CompletedTask; });
        _linkCancel = Btn(Names.LinkCancel, "projects.note.link.cancel", LeafButtonKind.Secondary, () => { _vm.CancelLink(); return Task.CompletedTask; });
        _linkPanel = Stack(_linkText, _linkQuery, _linkList, RecordsUi.Wrap(_linkGo, _linkCancel));
        _linkPanel.Name = Names.LinkPanel;
        // 重新命名 (K5 A)
        _rename = Btn(Names.Rename, "projects.note.rename", LeafButtonKind.Icon, () => { _vm.StartRename(); return Task.CompletedTask; }, glyph: "pen");
        _renameText = new TextBox { Name = Names.RenameText, PlaceholderText = T("projects.note.rename.text"), MaxLength = NoteStore.MaxTitle, MinWidth = 200 };
        AutomationProperties.SetName(_renameText, T("projects.note.rename.text"));
        _renameGo = Btn(Names.RenameGo, "projects.note.rename.go", LeafButtonKind.Primary, () => _vm.ConfirmRename(_renameText.Text));
        _renameCancel = Btn(Names.RenameCancel, "projects.note.rename.cancel", LeafButtonKind.Secondary, () => { _vm.CancelRename(); return Task.CompletedTask; });
        _renamePanel = RecordsUi.Wrap(_renameText, _renameGo, _renameCancel);
        _renamePanel.Name = Names.RenamePanel;
        // S6.16 (U9 A): 插入檔案… chooses a file of the folder open in 檔案, shows what it becomes, then 插入
        _importList = new ListBox { Name = Names.ImportList, MaxHeight = 160, SelectionMode = SelectionMode.Single,
            ItemTemplate = new FuncDataTemplate<FileEntry>((x, _) => new TextBlock { Text = x?.Name ?? "" }) };
        AutomationProperties.SetName(_importList, T("projects.import.list"));
        _importList.SelectionChanged += (_, _) => { if (!_building && _vm.ImportingAt is not null) _ = _vm.PreviewImport(_importList.SelectedItem as FileEntry); };
        _importSummary = RecordsUi.Label(Names.ImportSummary, "", LeafMetrics.Small, wrap: true);
        // S6.17 (O4, O8 A): which sheet of an Excel file; changing it reads the file again
        _importSheet = new ComboBox { Name = Names.ImportSheet, MinWidth = 160 };
        AutomationProperties.SetName(_importSheet, T("projects.import.sheet"));
        _importSheet.SelectionChanged += (_, _) =>
        {
            if (_building || _vm.ImportShown is not { Kind: ImportKind.Excel } x || _importSheet.SelectedIndex < 0 || _importSheet.SelectedIndex == x.Sheet) return;
            _ = _vm.PreviewImport(x.File, _importSheet.SelectedIndex);
        };
        _importAlt = new TextBox { Name = Names.ImportAlt, PlaceholderText = T("projects.import.alt"), MaxLength = 1000, MinWidth = 160 };
        AutomationProperties.SetName(_importAlt, T("projects.import.alt"));
        _importGo = Btn(Names.ImportGo, "projects.import.go", LeafButtonKind.Primary, () => _vm.ConfirmImport(_importAlt.Text));
        _importCancel = Btn(Names.ImportCancel, "projects.import.cancel", LeafButtonKind.Secondary, () => { _vm.CancelImport(); return Task.CompletedTask; });
        _importPanel = Stack(RecordsUi.Label("", T("projects.import.pick"), LeafMetrics.Small, wrap: true), _importList, _importSheet, _importSummary,
            RecordsUi.Wrap(_importAlt, _importGo, _importCancel));
        _importPanel.Name = Names.ImportPanel;
        // 反向連結
        _backlinks = new WrapPanel { Name = Names.Backlinks, Orientation = Orientation.Horizontal };
        AutomationProperties.SetName(_backlinks, T("projects.note.backlinks"));

        _blocks = new StackPanel { Name = Names.Blocks, Spacing = 8 };
        _scroll = new ScrollViewer { Name = Names.Scroll, Content = _blocks };
        _scroll.ScrollChanged += (_, _) =>
        {
            if (_shown < _vm.NoteBlocks.Count && _scroll.Offset.Y + _scroll.Viewport.Height >= _scroll.Extent.Height - 400) BuildMore();
        };
        _none = RecordsUi.Label(Names.None, T("projects.note.none"), LeafMetrics.Small, wrap: true, token: "Muted");

        var bar = RecordsUi.Wrap(_back, _save, _undo, _redo, _pin, _unpin, _history, _proposals, _rename, _addFirst);
        _body = Rows("Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto,*", _head, _lock, _draftPanel, bar, _renamePanel, _askPanel, _sidePanel, _imagePanel, _importPanel, _linkPanel, _backlinks, _scroll);
        var root = new Panel();
        root.Children.Add(_none);
        root.Children.Add(_body);
        Content = root;
        // Ctrl+S saves; the text boxes keep their own Ctrl+Z (block-level 復原 is the button)
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control) && !e.KeyModifiers.HasFlag(KeyModifiers.Alt)) { _ = _vm.SaveNote(); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _vm.NoteEdited += SyncHead;
        _vm.AudioChanged += SyncAudio;
        Sync();
    }

    /// <summary>How many rows are built (tests).</summary>
    public int BuiltRows => _shown;

    // ------------------------------------------------------------------ showing the state

    public void Sync()
    {
        var note = _vm.OpenNote;
        _none.IsVisible = note is null;
        _body.IsVisible = note is not null;
        _back.IsVisible = _vm.CanGoBackToNotes;
        if (_built != _vm.NoteStructure) Build();
        SyncHead();
        SyncPanels();
    }

    private void SyncHead()
    {
        var note = _vm.OpenNote;
        if (note is null) return;
        string life = T("projects.note.life." + note.Lifecycle.ToString().ToLowerInvariant());
        _head.Text = note.Title + "  ·  " + life + (note.GeneratedBy is { } g ? " (" + _vm.Maker(g) + ")" : "") + "  ·  r" + note.Revision.ToString(CultureInfo.InvariantCulture)
                     + (note.ExpiresAt is { } end ? "  ·  " + string.Format(CultureInfo.InvariantCulture, T("projects.note.ends"), end.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : "")
                     + (_vm.NoteDirty ? "  ·  " + T("projects.note.unsaved") : "");
        var locked = _vm.NoteLock;
        _lock.Text = _vm.ProjectArchived ? T("projects.archived.note") : locked == NoteLock.None ? "" : T(locked == NoteLock.Archived ? "projects.note.lock.archived" : "projects.note.lock.kind");
        _lock.IsVisible = _vm.ProjectArchived || locked != NoteLock.None;
        _draftPanel.IsVisible = _vm.ChatDraft;
        // S6.83 check: Leaf Chat's draft or an AI program's, by its name
        if (_vm.ChatDraft && note.GeneratedBy is { } by)
            _draftWho.Text = string.Format(CultureInfo.InvariantCulture, T("projects.note.draft"), by == leafcore::Leaf.Workspace.Extraction.LeafChat.ActorId ? "Leaf Chat" : _vm.Maker(by));
        bool edit = _vm.NoteEditable, busy = _vm.Busy;
        _save.IsEnabled = edit && _vm.NoteDirty;
        _undo.IsEnabled = edit && _vm.CanUndo;
        _redo.IsEnabled = edit && _vm.CanRedo;
        bool pinned = note.Lifecycle is Lifecycle.Pinned or Lifecycle.ProjectKnowledge;
        _pin.IsVisible = edit && !pinned;
        _unpin.IsVisible = edit && pinned;
        // S6.32 (N4 A): pressed in this note, not another note opened
        if (edit && _pinShown == (note.Id.ToString(), !pinned)) (pinned ? _unpin : _pin).FadeIcon();
        _pinShown = (note.Id.ToString(), pinned);
        _pin.IsEnabled = _unpin.IsEnabled = !_vm.NoteDirty;
        _addFirst.IsVisible = edit;
        _rename.IsVisible = edit;
        foreach (var (b, image) in _pictures) image.Source = b.Picture;
        foreach (var (b, label) in _links) label.Text = b.SourceLabel ?? "";
        SyncAudio();
        _ = busy;
    }

    private void SyncPanels()
    {
        var ask = _vm.Ask;
        _askPanel.IsVisible = ask != NoteAsk.None;
        _askText.Text = ask switch
        {
            NoteAsk.Unsaved => T("projects.note.ask.unsaved"),
            NoteAsk.Conflict => string.Format(CultureInfo.InvariantCulture, T("projects.note.conflict.text"), _vm.ConflictRevision,
                _vm.ConflictChanges.Count, string.Join("、", _vm.ConflictChanges.Select(c => BlockLabel(c.BlockId) + " " + T("projects.note.change." + c.Kind.ToString().ToLowerInvariant())))),
            NoteAsk.MarksLost => string.Format(CultureInfo.InvariantCulture, T("projects.note.marks.text"),
                string.Join("、", _vm.MarksLostAt.Select(i => (i + 1).ToString(CultureInfo.InvariantCulture)))),
            _ => "",
        };
        _askSave.IsVisible = _askDiscard.IsVisible = _askStay.IsVisible = ask == NoteAsk.Unsaved;
        _conflictReload.IsVisible = _conflictCopy.IsVisible = ask == NoteAsk.Conflict;
        _marksSave.IsVisible = _marksCancel.IsVisible = ask == NoteAsk.MarksLost;

        bool history = _vm.NoteHistory is not null, proposals = _vm.NoteProposals is not null;
        _sidePanel.IsVisible = history || proposals;
        _building = true;
        try
        {
            var items = new List<ListBoxItem>();
            int selected = -1;
            if (history)
                foreach (var r in _vm.NoteHistory!)
                {
                    if (r.Number == _vm.ViewingRevision) selected = items.Count;
                    items.Add(SideItem("r" + r.Number.ToString(CultureInfo.InvariantCulture) + "  " + r.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                        + "  " + r.AuthorId + (r.ProposedBy is { } pb ? " ← " + pb : "") + "  " + r.Reason, r, items.Count));
                }
            if (proposals)
                foreach (var p in _vm.NoteProposals!)
                {
                    if (p.Id == _vm.ViewingProposal?.Id) selected = items.Count;
                    items.Add(SideItem(string.Format(CultureInfo.InvariantCulture, T("projects.note.proposal"), p.ProposedBy, p.BaseRevision), p, items.Count));
                }
            if (items.Count == 0) items.Add(SideItem(T(history ? "projects.note.history.none" : "projects.note.proposals.none"), null, 0));
            _sideList.ItemsSource = items;
            _sideList.SelectedIndex = selected;
        }
        finally { _building = false; }
        var doc = history ? _vm.ViewingDocument : null;
        var rows = proposals && _vm.ViewingProposal is not null ? _vm.ViewingCompare : [];
        _compare.IsVisible = rows.Count > 0;
        if (!ReferenceEquals(_compare.ItemsSource, rows)) _compare.ItemsSource = rows;
        _sideView.Text = rows.Count > 0 ? Compared(rows) : doc is null ? "" : string.Join("\n", doc.Blocks.Select(b => (_vm.ViewingChanged.Contains(b.Id) ? "● " : "   ") + Summary(b)));
        _restore.IsVisible = history && _vm.ViewingRevision is not null && _vm.NoteEditable;
        _restore.IsEnabled = _vm.ViewingRevision != _vm.OpenNote?.Revision;
        _accept.IsVisible = _rejectProposal.IsVisible = !_vm.ProjectArchived && proposals && _vm.ViewingProposal is not null;
        _accept.IsEnabled = !_vm.ProposalOutdated;

        _imagePanel.IsVisible = _vm.InsertingImageAt is not null;
        if (_vm.InsertingImageAt is not null)
        {
            var keep = _imageList.SelectedItem as FileEntry;
            var files = _vm.ImageFiles;
            _imageList.ItemsSource = files;
            _imageList.SelectedItem = files.FirstOrDefault(f => f.RelativePath == keep?.RelativePath);
        }
        else _imageAlt.Text = "";

        SyncLinks();
        SyncImport();
    }

    private void SyncImport()
    {
        _importPanel.IsVisible = _vm.ImportingAt is not null;
        if (_vm.ImportingAt is null)
        {
            // closed: the next 插入檔案… starts with nothing picked (picking the same file again must read it again)
            _importAlt.Text = "";
            _building = true;
            try { _importList.SelectedItem = null; }
            finally { _building = false; }
            return;
        }
        var keep = _importList.SelectedItem as FileEntry;
        var files = _vm.ImportFiles;
        _building = true;
        try
        {
            _importList.ItemsSource = files;
            _importList.SelectedItem = files.FirstOrDefault(f => f.RelativePath == keep?.RelativePath);
        }
        finally { _building = false; }
        _importSummary.Text = _vm.ImportSummary;
        var shown = _vm.ImportShown;
        _importSheet.IsVisible = shown is { Kind: ImportKind.Excel, Sheets.Count: > 0 };
        if (shown is { Kind: ImportKind.Excel, Sheets: { } sheets })
        {
            _building = true;
            try
            {
                if (!(_importSheet.ItemsSource is IReadOnlyList<string> had && had.SequenceEqual(sheets))) _importSheet.ItemsSource = sheets.ToList();
                _importSheet.SelectedIndex = shown.Sheet;
            }
            finally { _building = false; }
        }
        _importAlt.IsVisible = _vm.ImportShown?.Kind is ImportKind.Svg or ImportKind.Image;
        _importGo.IsEnabled = _vm.ImportShown is not null && !_vm.Busy;
    }

    // ------------------------------------------------------------------ links (S6.15 K5, K6 A)

    private (int, int, int)? _linkShown;
    private IReadOnlyList<BacklinkInfo>? _backShown;

    private void SyncLinks()
    {
        var at = _vm.LinkingAt;
        _linkPanel.IsVisible = at is not null;
        if (at is { } a)
        {
            if (_linkShown != a)
            {
                _linkShown = a;
                _building = true;
                try { _linkQuery.Text = ""; }
                finally { _building = false; }
            }
            string text = a.Block < _vm.NoteBlocks.Count ? _vm.NoteBlocks[a.Block].Text : "";
            string span = a.End <= text.Length ? text[a.Start..a.End] : "";
            var choices = _vm.LinkChoices;
            _linkText.Text = choices.Count == 0 && string.IsNullOrEmpty(_linkQuery.Text) ? T("projects.note.link.empty")
                : string.Format(CultureInfo.InvariantCulture, T("projects.note.link.pick"), span.Length > 40 ? span[..40] + "…" : span);
            var keep = _linkList.SelectedItem as NoteInfo;
            _linkList.ItemsSource = choices;
            _linkList.SelectedItem = choices.FirstOrDefault(c => c.Id == keep?.Id);
        }
        else _linkShown = null;

        _renamePanel.IsVisible = _vm.Renaming;
        if (!_vm.Renaming) _renameText.Text = _vm.OpenNote?.Title ?? "";

        if (!ReferenceEquals(_backShown, _vm.Backlinks))
        {
            _backShown = _vm.Backlinks;
            _backlinks.Children.Clear();
            _backlinks.Children.Add(RecordsUi.Label("", T("projects.note.backlinks"), LeafMetrics.Small, token: "Muted"));
            if (_vm.Backlinks.Count == 0) _backlinks.Children.Add(RecordsUi.Label("", T("projects.note.backlinks.none"), LeafMetrics.Small, token: "Muted"));
            for (int k = 0; k < _vm.Backlinks.Count; k++)
            {
                var back = _vm.Backlinks[k];
                _backlinks.Children.Add(Btn(Names.Backlink(k), back.Title, LeafButtonKind.Secondary, () => _vm.OpenLinked(back.Note), raw: true));
            }
        }
    }

    /// <summary>A block's links (K6 A): one button per link that opens the note (grey when archived or missing), with
    /// 移除連結 next to it; and 連結到筆記…, on the text selected in the block's box.</summary>
    private Control? LinkBar(string n, int i, EditBlock b, bool edit)
    {
        if (!b.Editable || !NoteEditing.LinkKinds.Contains(b.Kind) || b.Links.Count == 0) return null;
        var bar = RecordsUi.Wrap();
        for (int k = 0; k < b.Links.Count; k++)
        {
            var link = b.Links[k];
            int index = k;
            var target = _vm.LinkTargets.TryGetValue(link.Note, out var t) ? t : null;
            string title = target?.State switch
            {
                LinkState.Missing => T("projects.note.link.missing"),
                LinkState.Archived => string.Format(CultureInfo.InvariantCulture, T("projects.note.link.archived"), target.Title),
                _ => target?.Title ?? "…",
            };
            var open = RowBtn(n + "Link" + k.ToString(CultureInfo.InvariantCulture), "", i, LeafButtonKind.Secondary, () => _vm.OpenLinked(link.Note),
                text: string.Format(CultureInfo.InvariantCulture, T("projects.note.link.chip"), _vm.LinkText(i, link), title));
            open.IsEnabled = target?.State != LinkState.Missing;
            open.Opacity = target?.State is LinkState.Ok or null ? 1 : 0.6;
            bar.Children.Add(open);
            if (edit)
                bar.Children.Add(RowBtn(n + "Unlink" + k.ToString(CultureInfo.InvariantCulture), "projects.note.unlink", i, LeafButtonKind.Secondary,
                    () => { _vm.RemoveLink(i, index); return Task.CompletedTask; }));
        }
        return bar;
    }

    /// <summary>連結到筆記… (K6 A), on the text selected in the block's box; made with the row's other commands.</summary>
    private LeafButton? LinkTo(string n, int i, EditBlock b, bool edit) =>
        !edit || !b.Editable || !NoteEditing.LinkKinds.Contains(b.Kind) ? null
            : RowBtn(n + "LinkTo", "projects.note.link_to", i, LeafButtonKind.Secondary, () =>
                _texts.TryGetValue(b, out var box) ? _vm.StartLink(i, box.SelectionStart, box.SelectionEnd) : _vm.StartLink(i, 0, 0));

    private ListBoxItem SideItem(string text, object? tag, int index)
    {
        var item = new ListBoxItem { Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis }, Tag = tag, Name = Names.SideList + "Row" + index.ToString(CultureInfo.InvariantCulture) };
        AutomationProperties.SetName(item, text);
        return item;
    }

    private string BlockLabel(Guid id)
    {
        int i = _vm.NoteBlocks.FindIndex(b => b.Original?.Id == id);
        return i >= 0 ? string.Format(CultureInfo.InvariantCulture, T("projects.note.block_n"), i + 1) : T("projects.note.block_other");
    }

    /// <summary>How much a proposal changes, and whether it can still be accepted.</summary>
    private string Compared(IReadOnlyList<CompareRow> rows)
    {
        int N(CompareKind k) => rows.Count(r => r.First && r.Kind == k);
        return "● " + string.Format(CultureInfo.InvariantCulture, T("projects.note.compare.sum"), N(CompareKind.Changed), N(CompareKind.Added), N(CompareKind.Removed), N(CompareKind.Moved))
               + (_vm.ProposalOutdated ? "\n" + T("projects.note.proposal.outdated") : "");
    }

    private Control CompareLine(CompareRow? r)
    {
        if (r is null) return new TextBlock();
        if (r.Kind == CompareKind.Same)
            return RecordsUi.Label("", string.Format(CultureInfo.InvariantCulture, T("projects.note.compare.same"), r.Count), LeafMetrics.Small, token: "Muted");
        Control Side(string key, string text, bool gone)
        {
            var label = RecordsUi.Label("", text.Length > 0 ? text : r.First ? T("projects.note.compare.nothing") : "", LeafMetrics.Small, wrap: true, token: text.Length == 0 ? "Muted" : "Text");
            if (gone) label.TextDecorations = TextDecorations.Strikethrough;
            return r.First ? Stack(RecordsUi.Label("", T(key), LeafMetrics.Small, token: "Muted"), label) : label;
        }
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("64,*,*"), ColumnSpacing = 12 };
        var what = RecordsUi.Label("", r.First ? T("projects.note.compare." + r.Kind.ToString().ToLowerInvariant()) : "", LeafMetrics.Small, wrap: true, token: "Warn");
        Control a = Side("projects.note.compare.old", r.Old, r.Kind == CompareKind.Removed), b = Side("projects.note.compare.new", r.New, false);
        Grid.SetColumn(a, 1);
        Grid.SetColumn(b, 2);
        line.Children.AddRange([what, a, b]);
        return line;
    }

    private string Summary(NoteBlock b)
    {
        string kind = KindName(b.Kind, b.IsUnknown);
        string text = b.IsUnknown ? "" : b.Kind switch
        {
            "list" => string.Join(" / ", (b.Data["items"]?.AsArray() ?? []).Select(n => n?.GetValue<string>() ?? "")),
            "table" => string.Format(CultureInfo.InvariantCulture, T("projects.note.table.size"), b.Data["rows"]?.AsArray().Count ?? 0, b.Data["columns"]?.AsArray().Count ?? 0),
            "formula" => NoteEditing.Text(b, "latex"),
            "image" => NoteEditing.Text(b, "alt"),
            _ => NoteEditing.Text(b, "text"),
        };
        if (text.Length > 120) text = text[..120] + "…";
        return kind + "  " + text.Replace('\n', ' ');
    }

    private string KindName(string kind, bool unknown) => unknown ? T("projects.note.kind.unknown")
        : T("projects.note.kind." + kind) is var k && !k.StartsWith("projects.", StringComparison.Ordinal) ? k : kind;

    // ------------------------------------------------------------------ the rows

    private void Build()
    {
        _built = _vm.NoteStructure;
        _blocks.Children.Clear();
        _pictures.Clear();
        _links.Clear();
        _texts.Clear();
        _audio.Clear();
        _stamps.Clear();
        _shown = 0;
        BuildMore();
    }

    private void BuildMore()
    {
        int end = Math.Min(_vm.NoteBlocks.Count, _shown + Batch);
        _building = true;
        try
        {
            for (int i = _shown; i < end; i++) _blocks.Children.Add(Row(i, _vm.NoteBlocks[i]));
        }
        finally { _building = false; }
        _shown = end;
    }

    /// <summary>Shows the rows not built yet (tests; scrolling near the end does it too).</summary>
    public void ShowAll()
    {
        while (_shown < _vm.NoteBlocks.Count) BuildMore();
    }

    private Control Row(int i, EditBlock b)
    {
        string n = Names.Block(i);
        bool edit = _vm.NoteEditable;
        // S6.19: an audio block is not typed in, but its clip is edited (A6 A)
        bool editable = b.Editable || b is { Kind: "audio", Original.IsUnknown: false };
        var kind = RecordsUi.Label("", KindName(b.Kind, b.Original?.IsUnknown == true) + (editable || !edit ? "" : "  " + T("projects.note.shown_only")), LeafMetrics.Small, token: "Muted");
        var tools = RecordsUi.Wrap(kind);
        // S6.14 (J7 A): a block that came from a source shows 來源
        if (_vm.HasProvenance(i))
            tools.Children.Add(RowBtn(n + "Source", "projects.prov.button", i, LeafButtonKind.Secondary, () => { _vm.ShowProvenance(i); return Task.CompletedTask; }));
        var editor = Editor(n, b, edit && editable);
        var links = LinkBar(n, i, b, edit);
        var row = new Border
        {
            Name = n, Padding = new Thickness(8), CornerRadius = new CornerRadius(LeafMetrics.RowRadius), BorderThickness = new Thickness(1),
            Child = links is null ? Stack(tools, editor) : Stack(tools, editor, links), Focusable = true, Background = Brushes.Transparent,
        };
        row[!Border.BorderBrushProperty] = Leaf.Res("Border");
        AutomationProperties.SetName(row, string.Format(CultureInfo.InvariantCulture, T("projects.note.block_n"), i + 1));
        // the row's commands: made at once for the first rows, for the others when the row is pointed at or focused
        // (a long note's 200 rows with seven commands each would hold the window too long, S6.11 E3 A)
        int first = tools.Children.Count;   // the kind, and 來源 when the block has a source (S6.14)
        void Commands()
        {
            if (tools.Children.Count > first) return;
            var copy = RowBtn(n + "Copy", "projects.note.copy", i, LeafButtonKind.Icon, () => _vm.CopyBlock(i), glyph: "duplicate");
            var copyAs = CopyMenu(n + "CopyAs", i, b);
            var up = RowBtn(n + "Up", "projects.note.up", i, LeafButtonKind.Icon, () => { _vm.MoveBlock(i, -1); return Task.CompletedTask; }, glyph: "up");
            var down = RowBtn(n + "Down", "projects.note.down", i, LeafButtonKind.Icon, () => { _vm.MoveBlock(i, +1); return Task.CompletedTask; }, glyph: "down");
            var remove = RowBtn(n + "Remove", "projects.note.remove", i, LeafButtonKind.Icon, () => { _vm.RemoveBlock(i); return Task.CompletedTask; }, glyph: "delete");
            var add = AddMenu(n + "Add", i, string.Format(CultureInfo.InvariantCulture, T("projects.note.add_after"), i + 1));
            up.IsEnabled = i > 0;
            down.IsEnabled = i < _vm.NoteBlocks.Count - 1;
            up.IsVisible = down.IsVisible = remove.IsVisible = add.IsVisible = edit;
            tools.Children.AddRange([copy, copyAs, up, down, remove, add]);
            if (LinkTo(n, i, b, edit) is { } linkTo) tools.Children.Add(linkTo);
        }
        if (i < EagerCommands) Commands();
        else
        {
            row.PointerEntered += (_, _) => Commands();
            row.AddHandler(GotFocusEvent, (_, _) => Commands());
        }
        return row;
    }

    /// <summary>How many rows get their commands when built; the later ones when pointed at or focused.</summary>
    public const int EagerCommands = 40;

    private Control Editor(string n, EditBlock b, bool edit)
    {
        switch (b.Kind)
        {
            case "paragraph" when b.Editable:
            {
                var box = Box(n + "Text", b, b.Text, edit, multi: true, (x, v) => x.SetText(v), "projects.note.kind.paragraph");
                // S6.19 (A6 A): the times written in the text ([1:05]) play the note's first audio from there
                var stamps = new WrapPanel { Orientation = Orientation.Horizontal };
                _stamps[b] = (stamps, n, []);
                FillStamps(b);
                return Stack(box, stamps);
            }
            case "heading" when b.Editable:
            {
                var level = new ComboBox { Name = n + "Level", ItemsSource = Enumerable.Range(1, 6).Select(l => "H" + l.ToString(CultureInfo.InvariantCulture)).ToList(),
                    SelectedIndex = Math.Clamp(b.Level, 1, 6) - 1, IsEnabled = edit, MinWidth = 70 };
                AutomationProperties.SetName(level, Named("projects.note.level", n));
                level.SelectionChanged += (_, _) => { if (!_building && level.SelectedIndex >= 0) _vm.Touched(b, () => b.Level = level.SelectedIndex + 1); };
                var text = Box(n + "Text", b, b.Text, edit, multi: false, (x, v) => x.SetText(v), "projects.note.kind.heading");
                text[!TextBlock.FontSizeProperty] = LeafType.Of(18 - b.Level);
                text.FontWeight = FontWeight.SemiBold;
                return Stack(level, text);
            }
            case "list" when b.Editable:
            {
                var ordered = RecordsUi.Check(n + "Ordered", T("projects.note.ordered"));
                ordered.IsChecked = b.Ordered;
                ordered.IsEnabled = edit;
                AutomationProperties.SetName(ordered, Named("projects.note.ordered", n));
                ordered.IsCheckedChanged += (_, _) => { if (!_building) _vm.Touched(b, () => b.Ordered = ordered.IsChecked == true); };
                return Stack(ordered, Box(n + "Text", b, b.Text, edit, multi: true, (x, v) => x.SetText(v), "projects.note.list.items"));
            }
            case "quote" when b.Editable:
                return Stack(Box(n + "Text", b, b.Text, edit, multi: true, (x, v) => x.SetText(v), "projects.note.kind.quote"),
                    Box(n + "Cite", b, b.Cite, edit, multi: false, (x, v) => x.Cite = v, "projects.note.cite"));
            case "code" when b.Editable:
            {
                // S6.83k (K8 A): the workbench's editor (line numbers, Tab, colours); the language is picked from the
                // box's list and shown at its top right (it was a box to type in and a 「猜是…」 line)
                var code = new LeafStem.UI.Workbench.CodeBox(b.Text, b.Language ?? "", edit, T, () => _prefs?.CodeAutoDetect ?? true) { Name = n + "Text" };
                AutomationProperties.SetName(code, Named("projects.note.kind.code", n + "Text"));
                code.BodyChanged += () => { if (!_building && edit && code.Body != b.Text) _vm.Touched(b, () => b.Text = code.Body); };
                code.TagChanged += () => { if (!_building && edit) _vm.Touched(b, () => b.Language = code.LanguageTag); };
                return code;
            }
            case "table" when b.Editable:
                return Table(n, b, edit);
            case "svg" when b.Original is { IsUnknown: false } svg:
            {
                // S6.16 (U7 A; the user agreed to the SVG package): the picture drawn by Svg.Skia, its description,
                // 複製為 SVG 原始碼 and opening it in the system's program
                string alt = NoteEditing.Text(svg, "alt");
                var picture = new Image { Name = n + "Picture", Stretch = Stretch.Uniform, MaxWidth = ProjectsViewModel.PreviewWidth, MaxHeight = 360,
                    HorizontalAlignment = HorizontalAlignment.Left, Source = b.Picture };
                AutomationProperties.SetName(picture, alt.Length > 0 ? alt : Named("projects.import.svg_picture", n));
                _pictures[b] = picture;
                var label = RecordsUi.Label(n + "Text", string.Format(CultureInfo.InvariantCulture, T("projects.import.svg_block"), alt)
                    + (b.PictureError is { } err ? "  " + err : ""), LeafMetrics.Small, wrap: true, token: b.PictureError is null ? "Muted" : "Warn");
                var open = RowBtn(n + "OpenSvg", "projects.import.open_svg", Index(n), LeafButtonKind.Secondary, () => _vm.OpenBlockArtifact(Index(n)));
                return Stack(picture, label, open);
            }
            case "audio" when b.Original is { IsUnknown: false }:
                return AudioEditor(n, b, edit);
            case "source_embed" when b.Original is { IsUnknown: false }:
            {
                // S6.83h (H11 A): a file of the project: its name and where it is, opened in Leaf
                var label = RecordsUi.Label(n + "Text", b.SourceLabel ?? "", LeafMetrics.Small, wrap: true);
                _links[b] = label;
                var open = RowBtn(n + "OpenLink", "projects.note.file.open", Index(n), LeafButtonKind.Secondary, () => _vm.OpenBlockSource(Index(n)));
                return Stack(RecordsUi.WithIcon("open", label), open);
            }
            case "image":
            {
                var image = new Image { Name = n + "Picture", Stretch = Stretch.Uniform, MaxWidth = ProjectsViewModel.PreviewWidth, MaxHeight = 360,
                    HorizontalAlignment = HorizontalAlignment.Left, Source = b.Picture };
                string alt = b.Original is { } o ? NoteEditing.Text(o, "alt") : "";
                AutomationProperties.SetName(image, alt.Length > 0 ? alt : Named("projects.note.kind.image", n));
                _pictures[b] = image;
                var caption = RecordsUi.Label("", alt + (b.PictureError is { } err ? "  " + err : ""), LeafMetrics.Small, wrap: true, token: b.PictureError is null ? "Muted" : "Warn");
                return Stack(image, caption);
            }
            default:
            {
                var shown = RecordsUi.Label(n + "Text", b.Original is { } o2 ? ShownText(o2) : "", LeafMetrics.Small, wrap: true);
                shown.FontFamily = new FontFamily("Consolas, Microsoft JhengHei UI, monospace");
                shown.FlowDirection = Avalonia.Media.FlowDirection.LeftToRight;   // S6.58 (L4 A): code keeps its direction
                return shown;
            }
        }
    }

    /// <summary>A kind this stage shows only: its own text, a table's first rows, or that it cannot be shown (E1 A).</summary>
    // ------------------------------------------------------------------ audio (S6.19 A5, A6 A)

    private Control AudioEditor(string n, EditBlock b, bool edit)
    {
        int i = Index(n);
        var line = RecordsUi.Label(n + "Text", "", LeafMetrics.Small, wrap: true);
        var play = RowBtn(n + "Play", "projects.audio.play", i, LeafButtonKind.Primary, () => _vm.PlayAudio(i));
        var pause = RowBtn(n + "Pause", "projects.audio.pause", i, LeafButtonKind.Secondary, () => _vm.PauseAudio());
        var seek = new Slider { Name = n + "Seek", Minimum = 0, Maximum = 1, Value = 0, MinWidth = 240, MaxWidth = 520, IsEnabled = false };
        AutomationProperties.SetName(seek, Named("projects.audio.seek", n));
        seek.PropertyChanged += (_, e) =>
        {
            if (e.Property != Avalonia.Controls.Primitives.RangeBase.ValueProperty || _audioSync || _building) return;
            _ = _vm.SeekAudio(i, (long)seek.Value);
        };
        var time = RecordsUi.Label(n + "Time", "", LeafMetrics.Small, token: "Muted");
        var speed = new ComboBox { Name = n + "Speed", MinWidth = 80,
            ItemsSource = ProjectsViewModel.AudioSpeeds.Select(ProjectsViewModel.SpeedText).ToList() };
        AutomationProperties.SetName(speed, Named("projects.audio.speed", n));
        speed.SelectionChanged += (_, _) =>
        {
            if (_audioSync || _building || speed.SelectedIndex < 0) return;
            _ = _vm.SetAudioSpeed(ProjectsViewModel.AudioSpeeds[speed.SelectedIndex]);
        };
        var start = RowBtn(n + "ClipStart", "projects.audio.clip_start", i, LeafButtonKind.Secondary, () => { _vm.SetClipStart(i); return Task.CompletedTask; });
        var end = RowBtn(n + "ClipEnd", "projects.audio.clip_end", i, LeafButtonKind.Secondary, () => { _vm.SetClipEnd(i); return Task.CompletedTask; });
        var clear = RowBtn(n + "ClipClear", "projects.audio.clip_clear", i, LeafButtonKind.Secondary, () => { _vm.ClearClip(i); return Task.CompletedTask; });
        start.IsVisible = end.IsVisible = clear.IsVisible = edit;
        var open = RowBtn(n + "OpenAudio", "projects.audio.open", i, LeafButtonKind.Secondary, () => _vm.OpenBlockArtifact(i));
        _audio[b] = new AudioRow(i, b, line, play, pause, seek, time, speed, start, end, clear, open);
        SyncAudioRow(_audio[b]);
        return Stack(line, RecordsUi.Wrap(play, pause, seek, time, speed), RecordsUi.Wrap(start, end, clear, open));
    }

    private void SyncAudio()
    {
        foreach (var row in _audio.Values) SyncAudioRow(row);
    }

    private void SyncAudioRow(AudioRow r)
    {
        var b = r.Block;
        bool current = _vm.AudioIndex == r.Index && _vm.AudioBlock is not null;
        r.Line.Text = ProjectsViewModel.AudioLine(b) + (b.AudioError is { } err ? "  " + err : "");
        r.Play.IsVisible = !(current && _vm.AudioPlaying);
        r.Play.IsEnabled = b.AudioPlayable && !_vm.Busy;
        r.Pause.IsVisible = current && _vm.AudioPlaying;
        r.Open.IsVisible = !b.AudioPlayable && b.AudioLabel is not null;
        long length = current && _vm.AudioLength > 0 ? _vm.AudioLength : b.AudioLengthMs;
        long position = current ? _vm.AudioPosition : 0;
        _audioSync = true;
        try
        {
            r.Seek.Maximum = Math.Max(1, length);
            r.Seek.Value = Math.Clamp(position, 0, Math.Max(1, length));
            r.Seek.IsEnabled = current;
            int s = ProjectsViewModel.AudioSpeeds.ToList().IndexOf(_vm.AudioSpeed);
            if (r.Speed.SelectedIndex != s) r.Speed.SelectedIndex = s;
            r.Speed.IsEnabled = b.AudioPlayable;
        }
        finally { _audioSync = false; }
        r.Time.Text = ProjectsViewModel.Clock(position) + " / " + ProjectsViewModel.Clock(length);
        bool edit = _vm.NoteEditable;
        r.ClipStart.IsEnabled = r.ClipEnd.IsEnabled = edit && current;
        var clip = b.Original is { } o ? leafcore::Leaf.Tools.AudioText.Clip(o) : (null, null);
        r.ClipClear.IsEnabled = edit && (clip.Start is not null || clip.End is not null);
    }

    /// <summary>One button per time written in the paragraph, when the note has audio (the bar is filled again only
    /// when the times change).</summary>
    private void FillStamps(EditBlock b)
    {
        if (!_stamps.TryGetValue(b, out var s)) return;
        var times = _vm.HasAudio ? ProjectsViewModel.TimesIn(b) : [];
        var ms = times.Select(t => t.Milliseconds).ToList();
        if (ms.SequenceEqual(s.Shown) && s.Bar.Children.Count == ms.Count) { s.Bar.IsVisible = ms.Count > 0; return; }
        _stamps[b] = (s.Bar, s.Name, ms);
        s.Bar.Children.Clear();
        int i = Index(s.Name);
        for (int k = 0; k < ms.Count; k++)
        {
            long at = ms[k];
            s.Bar.Children.Add(RowBtn(s.Name + "Stamp" + k.ToString(CultureInfo.InvariantCulture), "", i, LeafButtonKind.Secondary, () => _vm.JumpToTime(at),
                text: string.Format(CultureInfo.InvariantCulture, T("projects.audio.stamp"), ProjectsViewModel.Clock(at))));
        }
        s.Bar.IsVisible = ms.Count > 0;
    }

    private string ShownText(NoteBlock b)
    {
        if (b.IsUnknown) return T("projects.note.unknown");
        switch (b.Kind)
        {
            case "formula": return NoteEditing.Text(b, "latex");
            case "table":
            {
                var e = new EditBlock { Kind = "table", Editable = true, Columns = (b.Data["columns"]?.AsArray() ?? []).Select(c => c?["name"]?.GetValue<string>() ?? "").ToList(),
                    Cells = (b.Data["rows"]?.AsArray() ?? []).Take(20).Select(r => (r?.AsArray() ?? []).Select(c => c?.GetValue<string>() ?? "").ToList()).ToList() };
                return string.Format(CultureInfo.InvariantCulture, T("projects.note.table.size"), b.Data["rows"]?.AsArray().Count ?? 0, e.Columns.Count) + "  " + T("projects.note.table.big")
                       + "\n" + e.Tsv;
            }
            case "graph":
                return string.Join("\n", (b.Data["nodes"]?.AsArray() ?? []).Select(x => "• " + (x?["label"]?.GetValue<string>() ?? "")));
            default:
                return BlockCopy.CopyAs(b, CopyFormat.PlainText) is { Ok: true } t ? t.Value : T("projects.note.shown_only");
        }
    }

    private Control Table(string n, EditBlock b, bool edit)
    {
        var buttons = RecordsUi.Wrap(
            RowBtn(n + "AddRow", "projects.note.table.add_row", -1, LeafButtonKind.Secondary, () => { _vm.TableRows(Index(n), +1); return Task.CompletedTask; }, n),
            RowBtn(n + "RemoveRow", "projects.note.table.remove_row", -1, LeafButtonKind.Secondary, () => { _vm.TableRows(Index(n), -1); return Task.CompletedTask; }, n),
            RowBtn(n + "AddCol", "projects.note.table.add_col", -1, LeafButtonKind.Secondary, () => { _vm.TableColumns(Index(n), +1); return Task.CompletedTask; }, n),
            RowBtn(n + "RemoveCol", "projects.note.table.remove_col", -1, LeafButtonKind.Secondary, () => { _vm.TableColumns(Index(n), -1); return Task.CompletedTask; }, n));
        buttons.IsVisible = edit;
        if (!b.AsGrid)
        {
            // a bigger table: tab-separated text, one row per line (the first line is the column names)
            var tsv = Box(n + "Tsv", b, b.Tsv, edit, multi: true, (x, v) => x.SetTsv(v), "projects.note.table.tsv");
            tsv.AcceptsTab = true;
            tsv.MaxHeight = 400;
            tsv.FontFamily = new FontFamily("Consolas, Microsoft JhengHei UI, monospace");
            tsv.FlowDirection = Avalonia.Media.FlowDirection.LeftToRight;   // S6.58 (L4 A): code keeps its direction
            return Stack(RecordsUi.Label("", T("projects.note.table.tsv_hint"), LeafMetrics.Small, wrap: true, token: "Muted"), tsv, buttons);
        }
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("Auto", b.Columns.Count))) };
        grid.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", b.Cells.Count + 1)));
        for (int c = 0; c < b.Columns.Count; c++)
        {
            int col = c;
            var head = Box(n + "Col" + c.ToString(CultureInfo.InvariantCulture), b, b.Columns[c], edit, multi: false, (x, v) => x.Columns[col] = v, "projects.note.table.column");
            head.FontWeight = FontWeight.SemiBold;
            head.MinWidth = 90;
            Grid.SetColumn(head, c);
            grid.Children.Add(head);
            for (int r = 0; r < b.Cells.Count; r++)
            {
                int row = r;
                var cell = Box(n + "Cell" + r.ToString(CultureInfo.InvariantCulture) + "_" + c.ToString(CultureInfo.InvariantCulture), b, b.Cells[r][c], edit, multi: false,
                    (x, v) => x.Cells[row][col] = v, "projects.note.table.cell");
                cell.MinWidth = 90;
                Grid.SetColumn(cell, c);
                Grid.SetRow(cell, r + 1);
                grid.Children.Add(cell);
            }
        }
        return Stack(new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }, buttons);
    }

    /// <summary>S6.34 (H4 A): the text selected in the open note (a new block has no ID yet), for Leaf Chat.</summary>
    internal (Guid Block, int Start, int End, string Text)? SelectedText()
    {
        foreach (var (block, box) in _texts)
            if (box.SelectedText is { Length: > 0 } text)
                return (block.Original?.Id ?? Guid.Empty, Math.Min(box.SelectionStart, box.SelectionEnd), Math.Max(box.SelectionStart, box.SelectionEnd), text);
        return null;
    }

    /// <summary>Only one block has a selection: the one that was last worked in.</summary>
    protected override void OnGotFocus(Avalonia.Input.FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (e.Source is TextBox now)
            foreach (var box in _texts.Values) if (box != now) box.ClearSelection();
    }

    /// <summary>The row index from a row's name (rows are numbered when built; a table's buttons are built with it).</summary>
    private static int Index(string rowName) => int.Parse(rowName["ProjectsNoteBlock".Length..], CultureInfo.InvariantCulture);

    private string GuessText(EditBlock b)
    {
        var g = ProjectsViewModel.CodeGuess(b);
        return string.Format(CultureInfo.InvariantCulture, T("projects.note.guess"), g.Language,
            T("projects.note.guess." + g.Source.ToString().ToLowerInvariant()), Math.Round(g.Confidence * 100));
    }

    private TextBox Box(string name, EditBlock b, string text, bool edit, bool multi, Action<EditBlock, string> set, string labelKey)
    {
        var box = new TextBox { Name = name, Text = text, IsReadOnly = !edit, AcceptsReturn = multi, TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap, MinWidth = 160 };
        AutomationProperties.SetName(box, Named(labelKey, name));
        if (name.EndsWith("Text", StringComparison.Ordinal))
        {
            _texts[b] = box;
            // S6.34 (H4 A): what is selected stays selected, and seen, while the person goes to Leaf Chat's window
            box.ClearSelectionOnLostFocus = false;
        }
        // TextChanged also comes once the box is shown, with the text it was built with: only a real change counts
        string last = text;
        box.TextChanged += (_, _) =>
        {
            string now = box.Text ?? "";
            if (_building || box.IsReadOnly || now == last) return;
            last = now;
            _vm.Touched(b, () => set(b, now));
            FillStamps(b);
        };
        return box;
    }

    /// <summary>An accessible name with the block's number, so the rows' controls are told apart.</summary>
    private string Named(string key, string name)
    {
        string rest = name["ProjectsNoteBlock".Length..];
        string digits = new(rest.TakeWhile(char.IsDigit).ToArray());
        string suffix = rest[digits.Length..];
        return string.Format(CultureInfo.InvariantCulture, T("projects.note.block_part"), int.Parse(digits, CultureInfo.InvariantCulture) + 1, T(key))
               + (suffix.StartsWith("Cell", StringComparison.Ordinal) || suffix.StartsWith("Col", StringComparison.Ordinal) ? " " + suffix : "");
    }

    private ComboBox AddMenu(string name, int index, string label)
    {
        var menu = new ComboBox { Name = name, PlaceholderText = label, MinWidth = 120 };
        AutomationProperties.SetName(menu, label);
        // the items are made when the menu is opened (a long note has one menu per row)
        menu.DropDownOpened += (_, _) => menu.ItemsSource ??= NoteEditing.EditableKinds.Concat(["image", "file"])
            .Select(k => new ComboBoxItem { Content = k == "file" ? T("projects.import.menu") : KindName(k, false), Tag = k, Name = name + "_" + k }).ToList();
        menu.SelectionChanged += (_, _) =>
        {
            if (_building || (menu.SelectedItem as ComboBoxItem)?.Tag is not string kind) return;
            menu.SelectedIndex = -1;
            if (kind == "image") _ = _vm.StartInsertImage(index);
            else if (kind == "file") _ = _vm.StartImport(index);
            else _vm.AddBlock(index, kind);
        };
        return menu;
    }

    private ComboBox CopyMenu(string name, int index, EditBlock b)
    {
        string label = string.Format(CultureInfo.InvariantCulture, T("projects.note.copy_as"), index + 1);
        var menu = new ComboBox { Name = name, PlaceholderText = T("projects.note.copy_as.short"), MinWidth = 110 };
        AutomationProperties.SetName(menu, label);
        // the formats are read when the menu is opened, from the block as it is then
        menu.DropDownOpened += (_, _) =>
        {
            if (menu.ItemsSource is not null) return;
            var formats = ProjectsViewModel.CopyFormats(b);
            menu.ItemsSource = formats.Select(f =>
            {
                var item = new ComboBoxItem
                {
                    Content = T("projects.note.format." + f.Format.ToString().ToLowerInvariant()) + (f.Enabled ? "" : "  (" + T("projects.note.format.later") + ")"),
                    Tag = f.Format, IsEnabled = f.Enabled, Name = name + "_" + f.Format,
                };
                if (!f.Enabled && f.Reason is { } why) ToolTip.SetTip(item, why);
                return item;
            }).ToList();
        };
        menu.DropDownClosed += (_, _) => { if (!_building) menu.ItemsSource = null; };
        menu.SelectionChanged += (_, _) =>
        {
            if (_building || (menu.SelectedItem as ComboBoxItem)?.Tag is not CopyFormat f) return;
            menu.SelectedIndex = -1;
            _ = _vm.CopyBlock(index, f);
        };
        return menu;
    }

    // ------------------------------------------------------------------ helpers

    private LeafButton Btn(string name, string key, LeafButtonKind kind, Func<Task> action, bool raw = false, string? glyph = null) =>
        RecordsUi.Button(name, raw ? key : T(key), kind, _prefs, _english, () => _ = action(), glyph: glyph);

    /// <summary>A row's button: its accessible name says which block (several rows have the same command).</summary>
    private LeafButton RowBtn(string name, string key, int index, LeafButtonKind kind, Func<Task> action, string? rowName = null, string? text = null, string? glyph = null)
    {
        var b = Btn(name, text ?? key, kind, action, raw: text is not null, glyph);
        string label = text ?? T(key);
        AutomationProperties.SetName(b, index >= 0
            ? string.Format(CultureInfo.InvariantCulture, T("projects.note.block_part"), index + 1, label)
            : Named(key, rowName!));
        return b;
    }

    private static StackPanel Stack(params Control[] children)
    {
        var s = new StackPanel { Spacing = 6 };
        foreach (var c in children) s.Children.Add(c);
        return s;
    }

    private static Grid Rows(string rows, params Control[] children)
    {
        var g = new Grid { RowDefinitions = new RowDefinitions(rows), RowSpacing = 6 };
        for (int i = 0; i < children.Length; i++)
        {
            Grid.SetRow(children[i], i);
            g.Children.Add(children[i]);
        }
        return g;
    }

    private string T(string key) => _t(key);
}
