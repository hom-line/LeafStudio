extern alias leafcore;

using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Records;
using DuplexScanPDF.Shell.UI.Workspace;
using leafcore::Leaf.Agents;
using leafcore::Leaf.Artifacts;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Search;
using leafcore::Leaf.Tasks;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.9 (W1 A): the 專案 page. S6.28 (P1-P3 A): it is the project view of 檔案和專案. Left: the 檔案總管's places,
/// with the project tree and its commands among them. Middle: the open project's folders (檔案: the 檔案總管), its sources and artifacts, its block notes (read only). Right: its tasks (state straight from the store),
/// the opened task's steps, attempts and events with the actions a person may take, its workflow runs and handoffs.
/// Messages show in the page, never in a blocking Windows box. Nothing here makes a task or runs a tool.</summary>
public sealed class ProjectsPage : UserControl
{
    public static class Names
    {
        /// <summary>S6.36 (K3, K4 A): an artifact of Leaf Chat.</summary>
        public const string Viewer = "ProjectsChatArtifact", ViewerText = "ProjectsChatArtifactText", ViewerKeep = "ProjectsChatArtifactKeep", ViewerRefuse = "ProjectsChatArtifactRefuse",
            ViewerOpen = "ProjectsChatArtifactOpen", ViewerClose = "ProjectsChatArtifactClose", ViewerAsk = "ProjectsChatArtifactAsk", ViewerYes = "ProjectsChatArtifactYes", ViewerNo = "ProjectsChatArtifactNo",
            ViewerPicture = "ProjectsChatArtifactPicture";
        public const string Page = "ProjectsPage", Error = "ProjectsError", Message = "ProjectsMessage", NameBox = "ProjectsName",
            NewWorkspace = "ProjectsNewWorkspace", NewProject = "ProjectsNewProject", NewSub = "ProjectsNewSub", Rename = "ProjectsRename",
            ShowArchived = "ProjectsShowArchived", Tree = "ProjectsTree", MoveChoices = "ProjectsMoveChoices", Move = "ProjectsMove",
            Archive = "ProjectsArchive", Unarchive = "ProjectsUnarchive", Members = "ProjectsMembers", Title = "ProjectsTitle", Overview = "ProjectsOverview",
            TabFiles = "ProjectsTabFiles", TabSources = "ProjectsTabSources", TabNotes = "ProjectsTabNotes",
            Roots = "ProjectsRoots", AddFolder = "ProjectsAddFolder", Unlinked = "ProjectsUnlinked", LinkFolder = "ProjectsLinkFolder", Sources = "ProjectsSources", OpenSource = "ProjectsOpenSource",
            CancelSource = "ProjectsCancelSource", CancelSourcePanel = "ProjectsCancelSourcePanel", CancelSourceText = "ProjectsCancelSourceText",
            CancelSourceYes = "ProjectsCancelSourceYes", CancelSourceNo = "ProjectsCancelSourceNo",
            Notes = "ProjectsNotes", Tasks = "ProjectsTasks", Detail = "ProjectsDetail", Cancel = "ProjectsCancel", Retry = "ProjectsRetry",
            Approve = "ProjectsApprove", Reject = "ProjectsReject", Runs = "ProjectsRuns", Handoffs = "ProjectsHandoffs",
            CancelHandoff = "ProjectsCancelHandoff", Empty = "ProjectsEmpty";
        // S6.25 (C3, C4 A)
        public const string ArchivedNote = "ProjectsArchivedNote", ArchivePanel = "ProjectsArchivePanel", ArchiveText = "ProjectsArchiveText",
            ArchiveYes = "ProjectsArchiveYes", ArchiveNo = "ProjectsArchiveNo";
        /// <summary>S6.40 (W2, W3 A): 在終端機開啟, its question, and what became of it.</summary>
        public const string Workdir = "ProjectsWorkdir", WorkdirNote = "ProjectsWorkdirNote", WorkdirPanel = "ProjectsWorkdirPanel", WorkdirText = "ProjectsWorkdirText",
            WorkdirYes = "ProjectsWorkdirYes", WorkdirNo = "ProjectsWorkdirNo";
        // S6.10 (X2-X9 A)
        public const string ReadOnlyMark = "ProjectsReadOnly", MakeWritable = "ProjectsMakeWritable", MakeReadOnly = "ProjectsMakeReadOnly",
            ConfirmPanel = "ProjectsConfirmPanel", ConfirmWritable = "ProjectsConfirmWritable", CancelWritable = "ProjectsCancelWritable",
            SearchBox = "ProjectsSearchBox", SearchGo = "ProjectsSearchGo",
            SearchClear = "ProjectsSearchClear", SearchResults = "ProjectsSearchResults", SearchCount = "ProjectsSearchCount", SearchMore = "ProjectsSearchMore",
            Operations = "ProjectsOperations";
        // S6.11 (E2 A)
        public const string NoteTitle = "ProjectsNoteTitle", NewNote = "ProjectsNewNote";
        // S6.12 (G2 A)
        public const string TabFlows = "ProjectsTabFlows";
        public const string TabCanvas = "ProjectsTabCanvas";          // canvas preview (P1 A)
        // S6.13 (B8 A)
        public const string Worker = "ProjectsWorker", WorkerSwitch = "ProjectsWorkerSwitch", WorkerNote = "ProjectsWorkerNote",
            WorkerConfirm = "ProjectsWorkerConfirm", WorkerConfirmText = "ProjectsWorkerConfirmText", WorkerYes = "ProjectsWorkerYes",
            WorkerNo = "ProjectsWorkerNo";
        // S6.27 (V2-V4 A)
        public const string Rail = "ProjectsRail", AskBox = "ProjectsAskBox", New = "ProjectsNew", More = "ProjectsMore",
            SectionTasks = "ProjectsSectionTasks", SectionRuns = "ProjectsSectionRuns", SectionHandoffs = "ProjectsSectionHandoffs",
            SectionOps = "ProjectsSectionOps";
        // S6.28 (P3 A)
        public const string SectionPreview = "ProjectsSectionPreview";
        /// <summary>A section's 顯示更多.</summary>
        public static string ShowMore(string section) => section + "More";
        /// <summary>Row i of a list: its list's name + "Row" + i.</summary>
        public static string Row(string list, int i) => list + "Row" + i.ToString(CultureInfo.InvariantCulture);
    }

    private readonly Func<string, string> _t;
    private readonly TextBlock _error, _message, _title, _overview, _members, _detail, _empty;
    private readonly TextBox _name;
    private readonly CheckBox _showArchived;
    private readonly UiPrefs? _prefs;
    private readonly bool _english;
    private readonly StatusMemory _taskStates, _runStates;
    private readonly ListBox _tree, _sources, _notes, _tasks, _runs, _handoffs;
    private readonly ComboBox _move, _roots;
    private readonly StackPanel _unlinked = new() { Name = Names.Unlinked, Spacing = 4, IsVisible = false };          // S6.83w (P3 A)
    private IReadOnlyList<UnlinkedRootInfo>? _unlinkedShown;
    private readonly RadioButton _tabFiles, _tabSources, _tabNotes, _tabFlows, _tabCanvas;
    private readonly ProjectCanvasView _canvas;
    private readonly LeafButton _newWorkspace, _newProject, _newSub, _rename, _moveButton, _archive, _unarchive,
        _addFolder, _openSource, _cancelSource, _cancel, _retry, _approve, _reject, _cancelHandoff;
    private readonly Control _filesPane, _sourcesPane, _notesPane, _treeSection, _middle, _right;
    // S6.28 (P3 A): the 檔案 tab, and where its questions and its rail are
    private readonly ExplorerPage _explorer;
    private readonly Panel _explorerAsk, _explorerRail;
    private readonly Control _searchRow;
    private readonly TextBox _searchBox;
    private readonly TextBlock _readOnlyMark, _searchCount;
    private readonly ListBox _searchResults, _operations;
    private readonly LeafButton _makeWritable, _makeReadOnly, _confirmYes, _confirmNo, _searchGo, _searchClear, _searchMore;
    private readonly Control _confirmPanel, _searchPanel, _workdirPanel;
    private readonly LeafButton _workdir;
    private readonly TextBlock _workdirNote, _workdirText;
    private readonly TextBox _noteTitle;
    private readonly LeafButton _newNote;
    private readonly NoteEditorView _editor;
    private readonly WorkflowView _flows;
    private readonly ExtractPanels _extractPanels;
    private readonly TextBlock _workerLine, _workerNote, _workerConfirmText;
    private readonly CheckBox _workerSwitch;
    private readonly LeafButton _workerYes, _workerNo;
    private readonly Control _workerConfirm;
    private readonly Control _cancelSourcePanel;
    private readonly TextBlock _archivedNote, _archiveText;
    private readonly Control _archivePanel;
    private readonly TextBlock _cancelSourceText;
    // S6.27: the commands of the tree open here, not in a menu; the details column's sections; the action rail
    private readonly LeafButton _new, _more;
    private readonly Control _newPanel, _morePanel, _sourcesAsk;
    private readonly Border _askBox, _rail;
    private readonly LeafSection _previewSection, _taskSection, _runSection, _handoffSection, _opsSection;
    private readonly LeafButton _moreRuns, _moreHandoffs, _moreOps;
    private readonly HashSet<string> _all = [];
    private bool _newOpen, _moreOpen;
    private readonly Panel _panes;
    private readonly ChatArtifactView _viewer;
    private ProjectId? _shownProject;
    private bool _updating;

    /// <summary>S6.27 (V2 A): a section lists this many at first (the tasks: all, so that none waiting for you is hidden).</summary>
    public const int FirstItems = 5;

    public ProjectsPage(ProjectsViewModel vm, Func<string, string> text, UiPrefs? prefs = null, bool english = false, Func<ThumbnailCache?>? thumbnails = null)
    {
        ViewModel = vm;
        _t = text;
        _prefs = prefs;
        _english = english;
        Name = Names.Page;
        PickFolder = DefaultPickFolder;

        // ---- left: the tree, among the 檔案總管's places (S6.28, P2 A)
        _name = new TextBox { Name = Names.NameBox, PlaceholderText = T("projects.name"), MaxLength = 200 };
        AutomationProperties.SetName(_name, T("projects.name"));
        _newWorkspace = Btn(Names.NewWorkspace, "projects.new.workspace", LeafButtonKind.Secondary, prefs, english, () => vm.CreateWorkspace(_name.Text ?? ""));
        _newProject = Btn(Names.NewProject, "projects.new.project", LeafButtonKind.Secondary, prefs, english, () => vm.CreateProject(_name.Text ?? "", sub: false));
        _newSub = Btn(Names.NewSub, "projects.new.sub", LeafButtonKind.Secondary, prefs, english, () => vm.CreateProject(_name.Text ?? "", sub: true));
        _rename = Btn(Names.Rename, "projects.rename", LeafButtonKind.Secondary, prefs, english, () => vm.Rename(_name.Text ?? ""));
        _showArchived = RecordsUi.Check(Names.ShowArchived, T("projects.show_archived"));
        _showArchived.IsCheckedChanged += (_, _) => { if (!_updating) _ = vm.SetShowArchived(_showArchived.IsChecked == true); };
        _tree = List(Names.Tree, "projects.heading", r => r is TreeRow row ? TreeCell(row) : new TextBlock());
        _tree.SelectionChanged += (_, _) => { if (!_updating) _ = vm.Select(Item(_tree) as TreeRow); };
        _move = new ComboBox { Name = Names.MoveChoices, MinWidth = 140, ItemTemplate = new FuncDataTemplate<MoveChoice>((c, _) => new TextBlock { Text = c?.Text ?? "" }) };
        AutomationProperties.SetName(_move, T("projects.move.target"));
        _moveButton = Btn(Names.Move, "projects.move", LeafButtonKind.Secondary, prefs, english, () => vm.MoveTo(_move.SelectedItem as MoveChoice));
        _archive = Btn(Names.Archive, "projects.archive", LeafButtonKind.Secondary, prefs, english, () => vm.ToggleArchive());
        _unarchive = Btn(Names.Unarchive, "projects.unarchive", LeafButtonKind.Secondary, prefs, english, () => vm.ToggleArchive());
        _members = RecordsUi.Label(Names.Members, "", LeafMetrics.Small, wrap: true, token: "Muted");
        // S6.27 (V4 A): 新增… and 更多… show the name box and their commands
        _new = Btn(Names.New, "projects.new", LeafButtonKind.Secondary, prefs, english, () => OpenCommands(add: true));
        _more = Btn(Names.More, "projects.more", LeafButtonKind.Secondary, prefs, english, () => OpenCommands(add: false));
        _newPanel = RecordsUi.Wrap(_newWorkspace, _newProject, _newSub);
        _morePanel = Stack(RecordsUi.Wrap(_rename, _archive, _unarchive), RecordsUi.Wrap(_move, _moveButton));
        _treeSection = Stack(_tree, RecordsUi.Wrap(_new, _more), _name, _newPanel, _morePanel, _showArchived);
        _explorer = new ExplorerPage(vm.Files, prefs, english, thumbnails, _treeSection);
        _archivedNote = RecordsUi.Label(Names.ArchivedNote, T("projects.archived.note"), LeafMetrics.Small, wrap: true, token: "Warn");
        _archiveText = RecordsUi.Label(Names.ArchiveText, "", LeafMetrics.Small, wrap: true, token: "Warn");
        _archivePanel = Stack(_archiveText, RecordsUi.Wrap(
            Btn(Names.ArchiveYes, "projects.archive", LeafButtonKind.Primary, prefs, english, () => vm.ConfirmArchive(true)),
            Btn(Names.ArchiveNo, "projects.archive.no", LeafButtonKind.Secondary, prefs, english, () => vm.ConfirmArchive(false))));
        _archivePanel.Name = Names.ArchivePanel;
        var leftGrid = Rows("*,Auto,Auto", _explorer.NavPane, _archivedNote, _members);

        // ---- middle: the project's folders, sources and notes
        _title = RecordsUi.Label(Names.Title, "", 17);
        _title.FontWeight = FontWeight.SemiBold;
        _overview = RecordsUi.Label(Names.Overview, "", LeafMetrics.Small, token: "Muted");
        _tabFiles = Tab(Names.TabFiles, "projects.tab.files", 0);
        _tabSources = Tab(Names.TabSources, "projects.tab.sources", 1);
        _tabNotes = Tab(Names.TabNotes, "projects.tab.notes", 2);
        _tabFlows = Tab(Names.TabFlows, "projects.tab.flows", ProjectsViewModel.FlowsTab);
        _tabCanvas = Tab(Names.TabCanvas, "projects.tab.canvas", ProjectsViewModel.CanvasTab);          // VW1 C1 A: after 檔案, only when 實驗功能 has it on
        _roots = new ComboBox { Name = Names.Roots, MinWidth = 200, ItemTemplate = new FuncDataTemplate<RootInfo>((r, _) => new TextBlock { Text = r?.Path ?? "" }) };
        AutomationProperties.SetName(_roots, T("projects.roots"));
        _roots.SelectionChanged += (_, _) => { if (!_updating && _roots.SelectedItem is RootInfo r) _ = vm.ChooseRoot(r); };
        _addFolder = Btn(Names.AddFolder, "projects.add_folder", LeafButtonKind.Secondary, prefs, english, async () =>
        {
            var current = ViewContinuation.Capture(this);
            if (await PickFolder() is { } path && current()) await vm.AddFolder(path);
        });
        // S6.10: folder access (X2 A)
        _readOnlyMark = RecordsUi.Label(Names.ReadOnlyMark, "", LeafMetrics.Small, token: "Muted");
        _makeWritable = Btn(Names.MakeWritable, "projects.writable.ask", LeafButtonKind.Secondary, prefs, english, () => vm.AskWritable());
        _makeReadOnly = Btn(Names.MakeReadOnly, "projects.writable.back", LeafButtonKind.Secondary, prefs, english, () => vm.MakeReadOnly());
        _confirmYes = Btn(Names.ConfirmWritable, "projects.writable.yes", LeafButtonKind.Primary, prefs, english, () => vm.ConfirmWritable(true));
        _confirmNo = Btn(Names.CancelWritable, "projects.writable.no", LeafButtonKind.Secondary, prefs, english, () => vm.ConfirmWritable(false));
        _confirmPanel = Stack(RecordsUi.Label("", T("projects.writable.confirm"), LeafMetrics.Small, wrap: true, token: "Warn"), RecordsUi.Wrap(_confirmYes, _confirmNo));
        _confirmPanel.Name = Names.ConfirmPanel;
        // S6.40 (W2-W4 A): 在終端機開啟, only when Leaf Chat may read this project
        _workdir = Btn(Names.Workdir, "projects.workdir", LeafButtonKind.Secondary, prefs, english, () => vm.AskWorkdir());
        _workdirNote = RecordsUi.Label(Names.WorkdirNote, "", LeafMetrics.Small, wrap: true, token: "Muted");
        _workdirText = RecordsUi.Label(Names.WorkdirText, "", LeafMetrics.Small, wrap: true, token: "Warn");
        _workdirPanel = Stack(_workdirText, RecordsUi.Wrap(
            Btn(Names.WorkdirYes, "projects.workdir.yes", LeafButtonKind.Primary, prefs, english, () => vm.ConfirmWorkdir(true)),
            Btn(Names.WorkdirNo, "projects.workdir.no", LeafButtonKind.Secondary, prefs, english, () => vm.ConfirmWorkdir(false))));
        _workdirPanel.Name = Names.WorkdirPanel;
        _filesPane = Rows("Auto,Auto,Auto,*", RecordsUi.Wrap(_roots, _addFolder, _readOnlyMark, _makeWritable, _makeReadOnly, _workdir), _unlinked, _workdirNote, _explorer);
        _sources = List(Names.Sources, "projects.tab.sources", o => SourceCell(o));
        _sources.DoubleTapped += (_, _) => _ = OpenSelectedSource();
        _openSource = Btn(Names.OpenSource, "projects.open", LeafButtonKind.Secondary, prefs, english, OpenSelectedSource);
        // S6.14 (J5 A): 擷取文字… under the list
        _extractPanels = new ExtractPanels(vm, text, prefs, english, () => Item(_sources) as SourceRow);
        // S6.24 (N4 A): 取消登記, asked once
        _cancelSource = Btn(Names.CancelSource, "projects.unsource", LeafButtonKind.Secondary, prefs, english, () => vm.AskCancelSource(Item(_sources) as SourceRow));
        _cancelSourceText = RecordsUi.Label(Names.CancelSourceText, "", LeafMetrics.Small, wrap: true, token: "Warn");
        _cancelSourcePanel = Stack(_cancelSourceText, RecordsUi.Wrap(
            Btn(Names.CancelSourceYes, "projects.unsource.yes", LeafButtonKind.Primary, prefs, english, () => vm.ConfirmCancelSource(true)),
            Btn(Names.CancelSourceNo, "projects.unsource.no", LeafButtonKind.Secondary, prefs, english, () => vm.ConfirmCancelSource(false))));
        _cancelSourcePanel.Name = Names.CancelSourcePanel;
        _sources.SelectionChanged += (_, _) =>
        {
            if (_updating) return;
            _cancelSource.IsEnabled = Item(_sources) is SourceRow && !vm.ProjectArchived;
            SyncRail();
        };
        _sourcesPane = Card(_sources);
        _sourcesAsk = Stack(_cancelSourcePanel, _extractPanels.ExtractDialog);
        _notes = List(Names.Notes, "projects.tab.notes", o => o is NoteInfo n ? NoteCell(n) : new TextBlock());
        // S6.11 (E2 A): the notes on the left, the open note's editor on the right
        _notes.SelectionChanged += (_, _) => { if (!_updating) _ = vm.OpenNoteAsync(Item(_notes) as NoteInfo); };
        _noteTitle = new TextBox { Name = Names.NoteTitle, PlaceholderText = T("projects.note.title"), MaxLength = 200, MinWidth = 120 };
        AutomationProperties.SetName(_noteTitle, T("projects.note.title"));
        _newNote = Btn(Names.NewNote, "projects.note.new", LeafButtonKind.Secondary, prefs, english, async () =>
        {
            await vm.NewNote(_noteTitle.Text ?? "");
            if (vm.OpenNote is not null) _noteTitle.Text = "";
        });
        _editor = new NoteEditorView(vm, text, prefs, english);
        var noteList = Rows("Auto,*", RecordsUi.Wrap(_noteTitle, _newNote), Card(_notes));
        var notesGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*"), ColumnSpacing = 8 };
        Grid.SetColumn(noteList, 0);
        // S6.14 (J7, J8 A): 匯出… and 來源 under the editor
        var editorColumn = Rows("*,Auto", _editor, _extractPanels.Note);
        Grid.SetColumn(editorColumn, 1);
        notesGrid.Children.Add(noteList);
        notesGrid.Children.Add(editorColumn);
        _notesPane = notesGrid;
        _panes = new Panel();
        var panes = _panes;
        _viewer = new ChatArtifactView(vm, text, prefs, english);
        panes.Children.Add(_filesPane);
        panes.Children.Add(_sourcesPane);
        panes.Children.Add(_notesPane);
        // S6.12 (G2 A): the 工作流程 tab
        _flows = new WorkflowView(vm, text, prefs, english);
        // S6.14 (J6 A): an extraction run's pages above the run
        panes.Children.Add(Rows("Auto,*", _extractPanels.Results, _flows));
        _canvas = new ProjectCanvasView(vm, text, prefs, english);          // VW1 (C1 A): replaces the preview
        panes.Children.Add(_canvas);
        // S6.10: 搜尋 (X7 A)
        _searchBox = new TextBox { Name = Names.SearchBox, PlaceholderText = T("projects.search"), MaxLength = 200, MinWidth = 200 };
        AutomationProperties.SetName(_searchBox, T("projects.search"));
        _searchBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { _ = vm.Search(_searchBox.Text ?? ""); e.Handled = true; } };
        _searchGo = Btn(Names.SearchGo, "projects.search.go", LeafButtonKind.Secondary, prefs, english, () => vm.Search(_searchBox.Text ?? ""));
        _searchClear = Btn(Names.SearchClear, "projects.search.clear", LeafButtonKind.Secondary, prefs, english, () => { vm.ClearSearch(); return Task.CompletedTask; });
        _searchCount = RecordsUi.Label(Names.SearchCount, "", LeafMetrics.Small, token: "Muted");
        _searchResults = List(Names.SearchResults, "projects.search.results", o => o is SearchHit h ? HitCell(h) : new TextBlock());
        _searchResults.SelectionChanged += (_, _) => { if (!_updating) _ = vm.OpenHit(Item(_searchResults) as SearchHit); };
        _searchResults.MaxHeight = 170;
        _searchMore = Btn(Names.SearchMore, "projects.search.more", LeafButtonKind.Secondary, prefs, english, () => vm.SearchMore());
        _searchPanel = Stack(_searchCount, _searchResults, RecordsUi.Wrap(_searchMore));
        _searchRow = RecordsUi.Wrap(_searchBox, _searchGo, _searchClear);
        _overview.VerticalAlignment = VerticalAlignment.Bottom;
        _overview.TextTrimming = _title.TextTrimming = TextTrimming.CharacterEllipsis;
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
        Grid.SetColumn(_overview, 1);
        head.Children.Add(_title);
        head.Children.Add(_overview);
        _middle = Rows("Auto,Auto,Auto,Auto,*", head, LeafSegments.Group(_tabFiles, _tabCanvas, _tabSources, _tabNotes, _tabFlows), _searchRow, _searchPanel, new Panel { Children = { panes, _viewer } });

        // ---- right: the local worker (S6.13 B8 A), tasks, runs, handoffs
        _workerLine = RecordsUi.Label(Names.Worker, "", LeafMetrics.Small, wrap: true, token: "Muted");
        _workerSwitch = RecordsUi.Check(Names.WorkerSwitch, T("projects.worker.switch"));
        _workerSwitch.IsCheckedChanged += (_, _) =>
        {
            if (_updating) return;
            if (_workerSwitch.IsChecked == true) _ = vm.AskWorkerOn();
            else _ = vm.WorkerOff();
        };
        _workerNote = RecordsUi.Label(Names.WorkerNote, "", LeafMetrics.Small, wrap: true, token: "Muted");
        _workerConfirmText = RecordsUi.Label(Names.WorkerConfirmText, "", LeafMetrics.Small, wrap: true, token: "Warn");
        _workerYes = Btn(Names.WorkerYes, "projects.worker.yes", LeafButtonKind.Primary, prefs, english, () => vm.ConfirmWorkerOn());
        _workerNo = Btn(Names.WorkerNo, "projects.worker.no", LeafButtonKind.Secondary, prefs, english, () =>
        {
            vm.CancelWorkerAsk();
            return Task.CompletedTask;
        });
        _workerConfirm = Stack(_workerConfirmText, RecordsUi.Wrap(_workerYes, _workerNo));
        _workerConfirm.Name = Names.WorkerConfirm;
        // S6.27 (V2 A): the worker's line, switch and question stay above the sections
        var workerBox = Stack(_workerLine, _workerSwitch, _workerNote, _workerConfirm);
        _tasks = List(Names.Tasks, "projects.tasks", o => o is TaskInfo t ? TaskCell(t) : new TextBlock());
        _taskStates = new StatusMemory(_tasks);
        _tasks.SelectionChanged += (_, _) => { if (!_updating) _ = vm.SelectTask(Item(_tasks) as TaskInfo); };
        _detail = RecordsUi.Label(Names.Detail, "", LeafMetrics.Small, wrap: true);
        var detailScroll = new ScrollViewer { Content = _detail, MaxHeight = 220 };
        _cancel = Btn(Names.Cancel, "projects.task.cancel", LeafButtonKind.Secondary, prefs, english, () => vm.CancelTask());
        _retry = Btn(Names.Retry, "projects.task.retry", LeafButtonKind.Secondary, prefs, english, () => vm.RetryTask());
        _approve = Btn(Names.Approve, "projects.task.approve", LeafButtonKind.Primary, prefs, english, () => vm.Review(approve: true));
        _reject = Btn(Names.Reject, "projects.task.reject", LeafButtonKind.Secondary, prefs, english, () => vm.Review(approve: false));
        _runs = List(Names.Runs, "projects.runs", o => o is RunInfo r ? RunCell(r) : new TextBlock());
        // S6.12 (G2 A): a run or a handoff opens in the 工作流程 tab
        _runStates = new StatusMemory(_runs);
        _runs.SelectionChanged += (_, _) => { if (!_updating && Item(_runs) is RunInfo r) _ = vm.OpenRun(r); };
        _handoffs = List(Names.Handoffs, "projects.handoffs", o => o is HandoffInfo h ? HandoffCell(h) : new TextBlock());
        _cancelHandoff = Btn(Names.CancelHandoff, "projects.handoff.cancel", LeafButtonKind.Secondary, prefs, english, () =>
            Item(_handoffs) is HandoffInfo h ? vm.CancelHandoff(h) : Task.CompletedTask);
        _handoffs.SelectionChanged += (_, _) =>
        {
            if (_updating) return;
            Sync();
            if (Item(_handoffs) is HandoffInfo h) _ = vm.OpenHandoff(h);
        };
        _operations = List(Names.Operations, "projects.ops", o => o is FileOperationInfo op ? OperationCell(op) : new TextBlock());
        LeafButton MoreOf(string section) => Btn(Names.ShowMore(section), "projects.section.more", LeafButtonKind.Secondary, prefs, english, () =>
        {
            _all.Add(section);
            Sync();
            return Task.CompletedTask;
        });
        _moreRuns = MoreOf(Names.SectionRuns);
        _moreHandoffs = MoreOf(Names.SectionHandoffs);
        _moreOps = MoreOf(Names.SectionOps);
        // the column scrolls; an update that keeps a selection must not move it
        foreach (var list in new[] { _tasks, _runs, _handoffs, _operations }) list.AutoScrollToSelectedItem = false;
        _tasks.MaxHeight = 420;   // keeps a long task list virtual
        _taskSection = Section(Names.SectionTasks, "projects.tasks", Card(_tasks), detailScroll, RecordsUi.Wrap(_cancel, _retry, _approve, _reject));
        _runSection = Section(Names.SectionRuns, "projects.runs", Card(_runs), _moreRuns);
        _handoffSection = Section(Names.SectionHandoffs, "projects.handoffs", Card(_handoffs), RecordsUi.Wrap(_moreHandoffs, _cancelHandoff));
        _opsSection = Section(Names.SectionOps, "projects.ops", Card(_operations), _moreOps);
        _previewSection = Section(Names.SectionPreview, "projects.preview", _explorer.PreviewBody);
        _right = Rows("Auto,*", workerBox, new ScrollViewer { Content = Stack(_previewSection, _taskSection, _runSection, _handoffSection, _opsSection) });

        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions(ExplorerPage.NavWidth.ToString(CultureInfo.InvariantCulture) + ",*,300"), ColumnSpacing = 8 };
        columns.SizeChanged += (_, e) => columns.ColumnDefinitions[2].Width = new GridLength(e.NewSize.Width < 1000 ? 230 : 300);
        Grid.SetColumn(leftGrid, 0);
        Grid.SetColumn(_middle, 1);
        Grid.SetColumn(_right, 2);
        columns.Children.Add(leftGrid);
        columns.Children.Add(_middle);
        columns.Children.Add(_right);
        _error = RecordsUi.Label(Names.Error, "", LeafMetrics.Body, wrap: true, token: "Warn");
        _message = RecordsUi.Label(Names.Message, "", LeafMetrics.Small, wrap: true, token: "Muted");
        _empty = RecordsUi.Label(Names.Empty, T("projects.empty"), LeafMetrics.Small, wrap: true, token: "Muted");
        // S6.27 (V3 A): the questions, then the action rail (only what works now)
        _askBox = new Border
        {
            Name = Names.AskBox, CornerRadius = new CornerRadius(LeafMetrics.ButtonRadius), Padding = new Thickness(12, 8), BorderThickness = new Thickness(1),
            Child = Stack(_archivePanel, _confirmPanel, _workdirPanel, _sourcesAsk),
        };
        _askBox[!Border.BackgroundProperty] = Leaf.Res("Card");
        _askBox[!Border.BorderBrushProperty] = Leaf.Res("Border");
        _rail = RecordsUi.RailPill(Names.Rail, T("projects.rail"), _openSource, _cancelSource, _extractPanels.ExtractButton);
        _explorerAsk = new Panel { Children = { _explorer.Questions } };
        _explorerRail = new Panel { Children = { _explorer.Rail } };
        Content = Rows("Auto,*,Auto,Auto,Auto,Auto,Auto,Auto", _error, columns, _message, _empty, _askBox, _explorerAsk, _rail, _explorerRail);
        if (Content is Grid g) g.Margin = new Thickness(12, 6, 12, 10);
        Sync();
    }

    public ProjectsViewModel ViewModel { get; }

    /// <summary>Asks for a folder (加資料夾); tests replace it. Default: the system folder picker.</summary>
    public Func<Task<string?>> PickFolder { get; set; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // S6.11 E8 A: the system clipboard, unless a test gave its own
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            ViewModel.CopyText ??= new Func<string, Task>(text => clipboard.SetTextAsync(text));
            ViewModel.CopyImage ??= new Func<byte[], Task>(async bytes =>
            {
                using var ms = new MemoryStream(bytes);
                using var bitmap = new Bitmap(ms);
                await clipboard.SetBitmapAsync(bitmap);
            });
        }
        ViewModel.Changed += Sync;
        if (_prefs is { } on) on.Changed += Sync;          // 實驗功能 turned on or off
        ViewModel.Files.Changed += SyncPreview;
        if (ViewModel.Chat is { } chat) chat.Changed += Sync;          // S6.40: paired, connected, allowed
        _ = ViewModel.Activate();
        Sync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ViewModel.Changed -= Sync;
        if (_prefs is { } on) on.Changed -= Sync;
        ViewModel.Files.Changed -= SyncPreview;
        if (ViewModel.Chat is { } chat) chat.Changed -= Sync;
        ViewModel.Deactivate();
    }

    // ------------------------------------------------------------------ showing the state

    private void Sync()
    {
        _updating = true;
        try
        {
            var vm = ViewModel;
            _error.Text = vm.Error ?? "";
            _error.IsVisible = vm.Error is not null;
            _treeSection.IsEnabled = _middle.IsEnabled = _right.IsEnabled = vm.IsOpen;
            _message.Text = vm.Message;
            _message.IsVisible = vm.Message.Length > 0;
            _empty.IsVisible = vm.IsOpen && vm.TreeRead && vm.Rows.Count == 0;
            _showArchived.IsChecked = vm.ShowArchived;
            SetItems(_tree, vm.Rows, vm.Selected);
            _move.ItemsSource = vm.MoveChoices;
            _move.SelectedIndex = -1;
            var p = vm.Project;
            _newProject.IsEnabled = vm.Selected is not null;
            bool change = p is not null && !vm.ProjectArchived;   // S6.25 (C3 A): an archived project can only be looked at
            _newSub.IsEnabled = _rename.IsEnabled = _move.IsEnabled = _moveButton.IsEnabled = change;
            _archivedNote.IsVisible = vm.ProjectArchived;
            if (p?.Id != _shownProject)   // the name typed for one project is not for another
            {
                _shownProject = p?.Id;
                if (_moreOpen) _name.Text = "";
                _moreOpen = false;
                _all.Clear();
            }
            if (_empty.IsVisible) _newOpen = true;
            SyncCommands();
            _archivePanel.IsVisible = vm.AskingArchive is not null;
            _archiveText.Text = vm.ArchiveText;
            _archive.IsVisible = p is null || !p.Archived;
            _unarchive.IsVisible = p is { Archived: true };
            _archive.IsEnabled = p is not null && vm.AskingArchive is null;

            var c = vm.Content;
            _title.Text = p?.Name ?? (vm.Selected is { } ws ? ws.Text : T("projects.none"));
            _overview.Text = c is null ? "" : string.Format(CultureInfo.InvariantCulture, T("projects.overview"),
                c.Overview.VisibleSubprojects, c.Roots.Count, c.Sources.Count, c.Artifacts.Count, c.Notes.Count);
            _members.Text = p is null ? "" : T("projects.members.note");
            _tabFiles.IsChecked = vm.Tab == 0;
            _tabSources.IsChecked = vm.Tab == 1;
            _tabNotes.IsChecked = vm.Tab == 2;
            _filesPane.IsVisible = vm.Tab == 0;
            _panes.IsVisible = !vm.ShowsViewed;
            _viewer.Sync();
            _sourcesPane.IsVisible = vm.Tab == 1;
            _notesPane.IsVisible = vm.Tab == 2;
            _tabFlows.IsChecked = vm.Tab == ProjectsViewModel.FlowsTab;
            _flows.IsVisible = vm.Tab == ProjectsViewModel.FlowsTab;
            foreach (Control b in new Control[] { _tabFiles, _tabSources, _tabNotes, _tabFlows, _tabCanvas }) b.IsEnabled = p is not null;
            bool canvasOn = _prefs?.CanvasPreview == true;
            _tabCanvas.IsVisible = canvasOn;
            _tabCanvas.IsChecked = vm.Tab == ProjectsViewModel.CanvasTab;
            _canvas.IsVisible = canvasOn && vm.Tab == ProjectsViewModel.CanvasTab;
            if (!canvasOn && vm.Tab == ProjectsViewModel.CanvasTab) Avalonia.Threading.Dispatcher.UIThread.Post(() => vm.SetTab(0));          // turned off: back to 檔案
            _addFolder.IsEnabled = change;

            ShowUnlinked(vm, c?.Unlinked ?? [], change);
            _roots.ItemsSource = c?.Roots ?? [];
            _roots.SelectedItem = vm.Root;
            _roots.IsVisible = c?.Roots.Count > 1;
            _explorer.IsVisible = vm.Root is not null;
            SyncFiles(vm);
            var sourceItems = new List<object>();
            if (c is not null)
            {
                sourceItems.AddRange(c.Sources);
                sourceItems.AddRange(c.Artifacts);
            }
            var keepSource = Item(_sources);
            _sources.ItemsSource = sourceItems.Select((o, i) => new Indexed(i, o)).ToList();
            _sources.SelectedIndex = keepSource is null ? -1 : sourceItems.FindIndex(o => Same(o, keepSource));
            _cancelSource.IsEnabled = change && Item(_sources) is SourceRow;
            _cancelSourcePanel.IsVisible = vm.AskingCancelSource is not null;
            _cancelSourceText.Text = vm.CancelSourceText;
            var notes = c?.Notes ?? [];
            _notes.ItemsSource = notes.Select((n, i) => new Indexed(i, n)).ToList();
            _notes.SelectedIndex = vm.OpenNote is { } open ? notes.ToList().FindIndex(n => n.Id == open.Id) : -1;
            _newNote.IsEnabled = change;
            _editor.Sync();

            var work = vm.Work;
            _taskStates.Set(_tasks, (work?.Tasks ?? []).Select(t => (t.Id.ToString(), WorkStatus.Of(t.State))));
            SetItems(_tasks, (IReadOnlyList<TaskInfo>?)work?.Tasks ?? [], work?.Tasks.FirstOrDefault(t => t.Id == vm.Detail?.Task.Id));
            _detail.Text = vm.Detail is { } d ? DetailText(d) : T("projects.task.none");
            _cancel.IsEnabled = vm.CanCancel;
            _retry.IsEnabled = vm.CanRetry;
            _approve.IsEnabled = vm.CanApprove;
            _reject.IsEnabled = vm.CanReview;
            _cancel.IsVisible = vm.CanCancel;
            _retry.IsVisible = vm.CanRetry;
            _approve.IsVisible = _reject.IsVisible = vm.CanReview;
            var runs = work?.Runs ?? [];
            _runStates.Set(_runs, runs.Select(r => (r.Id.ToString(), WorkStatus.Of(r))));
            _runs.ItemsSource = First(Names.SectionRuns, runs, _moreRuns);
            var keepHandoff = Item(_handoffs) as HandoffInfo;
            var handoffs = work?.Handoffs ?? [];
            var shownHandoffs = First(Names.SectionHandoffs, handoffs, _moreHandoffs);
            _handoffs.ItemsSource = shownHandoffs;
            int hi = keepHandoff is null ? -1 : handoffs.ToList().FindIndex(h => h.Id == keepHandoff.Id);
            if (hi >= shownHandoffs.Count) hi = -1;
            _handoffs.SelectedIndex = hi;
            _cancelHandoff.IsEnabled = _cancelHandoff.IsVisible = hi >= 0 && handoffs[hi].State == "open";
            SyncSections(work?.Tasks ?? [], runs.Count, handoffs);
            if (_flows.IsVisible) _flows.Sync();
            if (_canvas.IsVisible) _canvas.Sync();
            _extractPanels.Sync();
            _workerLine.Text = vm.WorkerLine;
            _workerSwitch.IsChecked = vm.AskingWorker || vm.WorkerHere is { Enabled: true };
            _workerSwitch.IsEnabled = change && vm.WorkerHere is not null && !vm.AskingWorker;
            _workerNote.Text = vm.WorkerSwitchNote;
            _workerNote.IsVisible = _workerNote.Text.Length > 0;
            _workerConfirm.IsVisible = vm.AskingWorker;
            _workerConfirmText.Text = vm.AskingWorker ? vm.WorkerConfirmText : "";
            ShowHighlight(vm);
            SyncRail();
            SyncPreview();
        }
        finally { _updating = false; }
    }

    // ------------------------------------------------------------------ S6.27: commands, sections, rail

    /// <summary>新增… or 更多… was pressed: opens it (closing the other), or closes it. 更多… starts with the project's name.</summary>
    private Task OpenCommands(bool add)
    {
        bool open = add ? !_newOpen : !_moreOpen;
        _newOpen = add && open;
        _moreOpen = !add && open;
        _name.Text = _moreOpen ? ViewModel.Project?.Name ?? "" : "";
        Sync();
        if (open) _name.Focus();
        return Task.CompletedTask;
    }

    private void SyncCommands()
    {
        _more.IsVisible = ViewModel.Project is not null;
        _newPanel.IsVisible = _newOpen;
        _morePanel.IsVisible = _moreOpen;
        _name.IsVisible = _newOpen || _moreOpen;
    }

    private LeafSection Section(string name, string key, params Control[] body)
    {
        var section = new LeafSection(name, T(key), T("projects.section.open"), T("projects.section.closed"), body);
        section.Toggled += open => ViewModel.SetSection(name, open);
        return section;
    }

    private List<Indexed> First<T>(string section, IReadOnlyList<T> items, LeafButton more) where T : class
    {
        bool cut = items.Count > FirstItems && !_all.Contains(section);
        more.IsVisible = cut;
        return items.Take(cut ? FirstItems : items.Count).Select((x, i) => new Indexed(i, x)).ToList();
    }

    private void SyncSections(IReadOnlyList<TaskInfo> tasks, int runs, IReadOnlyList<HandoffInfo> handoffs)
    {
        string Count(int n) => string.Format(CultureInfo.InvariantCulture, T("projects.section.count"), n);
        string With(int n, string key, int m) => Count(n) + (m > 0 ? string.Format(CultureInfo.InvariantCulture, T(key), m) : "");
        void Set(LeafSection section, int n, bool auto, string summary) =>
            section.Show(n > 0, ViewModel.Sections.IsOpen(section.Name!, auto), n == 0 ? T("projects.section.none") : summary);
        Set(_taskSection, tasks.Count, true, With(tasks.Count, "projects.section.review", tasks.Count(t => t.State == TaskState.NeedsReview)));
        Set(_runSection, runs, true, Count(runs));
        Set(_handoffSection, handoffs.Count, true, With(handoffs.Count, "projects.section.waiting", handoffs.Count(h => h.State == "open")));
        var ops = ViewModel.Operations;
        Set(_opsSection, ops.Count, false, ops.Count == 0 ? "" : T("projects.op." + ops[0].Action) + "  " + ops[0].At.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture));
    }

    /// <summary>S6.28 (P3 A): the preview is the first details section. 內容 opens it.</summary>
    private void SyncPreview()
    {
        var files = ViewModel.Files;
        bool any = ViewModel.Project is not null && ViewModel.Root is not null && ViewModel.Tab == 0;
        bool open = ViewModel.Sections.IsOpen(Names.SectionPreview) || files.PropertiesText is not null;
        _previewSection.IsVisible = any;
        _previewSection.Show(any, open, files.Selected.Count == 1 ? files.Selected[0].Name : "");
        files.SetPreview(any && open);
    }

    /// <summary>新增… was pressed in the files view: its commands are open when the page is shown.</summary>
    public void OpenNew()
    {
        if (!_newOpen) _ = OpenCommands(add: true);
    }

    /// <summary>The 檔案 tab (tests).</summary>
    public ExplorerPage Explorer => _explorer;

    /// <summary>The rail shows only what works now for the open tab; 擷取文字… stays on the sources tab and asks for a PDF.</summary>
    private void SyncRail()
    {
        var vm = ViewModel;
        bool files = vm.Project is not null && vm.Tab == 0, sources = vm.Project is not null && vm.Tab == 1 && !vm.ShowsViewed;
        _explorerAsk.IsVisible = _explorerRail.IsVisible = files && vm.Root is not null;
        _openSource.IsVisible = sources && Item(_sources) is not null;
        _cancelSource.IsVisible = sources && _cancelSource.IsEnabled;
        _extractPanels.ExtractButton.IsVisible = sources && _extractPanels.ExtractButton.IsEnabled;
        _rail.IsVisible = ((Panel)_rail.Child!).Children.Any(c => c.IsVisible);
        _confirmPanel.IsVisible = files && vm.ConfirmingWritable;
        _workdirPanel.IsVisible = files && vm.WorkdirAsking;
        _sourcesAsk.IsVisible = sources && (_cancelSourcePanel.IsVisible || _extractPanels.ExtractDialog.IsVisible);
        _askBox.IsVisible = _archivePanel.IsVisible || _confirmPanel.IsVisible || _workdirPanel.IsVisible || _sourcesAsk.IsVisible;
    }

    private static bool Same(object a, object b) => (a, b) switch
    {
        (SourceRow x, SourceRow y) => x.Source.Id == y.Source.Id,
        (ArtifactInfo x, ArtifactInfo y) => x.Id == y.Id,
        _ => false,
    };

    /// <summary>A list's rows, wrapped with their index (for their names), keeping the selection by value.</summary>
    private void SetItems<T>(ListBox list, IReadOnlyList<T> items, T? selected) where T : class
    {
        list.ItemsSource = items.Select((x, i) => new Indexed(i, x)).ToList();
        int index = -1;
        if (selected is not null)
            for (int i = 0; i < items.Count; i++)
                if (Equals(items[i], selected)) { index = i; break; }
        list.SelectedIndex = index;
    }

    private string DetailText(TaskDetail d)
    {
        var t = d.Task;
        var lines = new List<string>
        {
            string.Format(CultureInfo.InvariantCulture, T("projects.task.head"), t.TaskType, ViewModel.StateText(t.State), t.AttemptNumber, t.MaxAttempts),
        };
        if (t.ErrorCode is { } code) lines.Add(string.Format(CultureInfo.InvariantCulture, T("projects.task.error"), code));
        lines.Add(T("projects.task.steps"));
        foreach (var s in d.Steps)
            lines.Add("  " + s.Sequence.ToString(CultureInfo.InvariantCulture) + ". " + s.ToolId + "  " + T(s.Done ? "projects.step.done" : "projects.step.pending")
                      + (s.Outputs.Count > 0 ? "  (" + s.Outputs.Count.ToString(CultureInfo.InvariantCulture) + ")" : ""));
        lines.Add(T("projects.task.attempts"));
        foreach (var a in d.Attempts)
            lines.Add("  #" + a.Number.ToString(CultureInfo.InvariantCulture) + "  " + a.WorkerId + "  " + (a.Outcome ?? T("projects.attempt.open")) + (a.ErrorCode is { } e ? "  " + e : ""));
        lines.Add(T("projects.task.events"));
        foreach (var ev in d.Events)
            lines.Add("  " + ev.At.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + ev.Kind
                      + (ev.NewState is { } ns ? " → " + ViewModel.StateText(ns) : "") + "  " + ev.ActorId);
        if (t.State == TaskState.NeedsReview)
            lines.Add(string.Format(CultureInfo.InvariantCulture, T("projects.task.evidence"), ViewModel.ReviewEvidence));
        return string.Join("\n", lines);
    }

    /// <summary>S6.10: folder access, the search results and the record.</summary>
    private void SyncFiles(ProjectsViewModel vm)
    {
        bool hasRoot = vm.Root is not null, writableRoot = vm.Root is { Access: RootAccess.ReadWrite };
        _readOnlyMark.Text = !hasRoot ? "" : T(writableRoot ? "projects.writable.mark" : "projects.readonly");
        _makeWritable.IsVisible = hasRoot && !writableRoot;
        _makeReadOnly.IsVisible = writableRoot;
        _makeReadOnly.IsEnabled = !vm.ProjectArchived;
        _makeWritable.IsEnabled = !vm.ConfirmingWritable && !vm.ProjectArchived;
        // S6.40
        _workdir.IsVisible = vm.ShowsWorkdir;
        _workdir.IsEnabled = !vm.WorkdirAsking && !vm.WorkdirBusy;
        _workdirNote.Text = vm.WorkdirNote;
        _workdirNote.IsVisible = vm.ShowsWorkdir && vm.WorkdirNote.Length > 0;
        _workdirText.Text = vm.WorkdirAsk is { } path ? string.Format(CultureInfo.InvariantCulture, T("projects.workdir.confirm"), path) : "";
        var results = vm.SearchResults;
        // S6.28 (P3 A): the 檔案 tab has the 檔案總管's search box, which searches the project too
        _searchRow.IsVisible = vm.Tab != 0;
        _searchPanel.IsVisible = results is not null && vm.Tab != 0;
        _searchClear.IsEnabled = results is not null;
        _searchCount.Text = results is null ? "" : string.Format(CultureInfo.InvariantCulture, T("projects.search.count"), results.Total,
            results.Hits.Count == 0 ? 0 : vm.SearchOffset + 1, vm.SearchOffset + results.Hits.Count);
        _searchResults.ItemsSource = (results?.Hits ?? []).Select((h, i) => new Indexed(i, h)).ToList();
        _searchResults.SelectedIndex = -1;
        _searchMore.IsEnabled = vm.HasMoreResults;
        if (vm.SearchResults is null && _searchBox.Text is { Length: > 0 } && vm.SearchQuery.Length == 0 && !_searchBox.IsFocused) _searchBox.Text = "";
        _operations.ItemsSource = First(Names.SectionOps, vm.Operations, _moreOps);
    }

    /// <summary>A search hit's item, selected in its list (after the lists are filled).</summary>
    private void ShowHighlight(ProjectsViewModel vm)
    {
        if (vm.Highlight is { } id)
        {
            var sourceItems = _sources.ItemsSource?.OfType<Indexed>().ToList() ?? [];
            int si = sourceItems.FindIndex(x => x.Item is SourceRow sr ? sr.Source.Id.Value == id : x.Item is ArtifactInfo a && a.Id.Value == id);
            if (si >= 0) _sources.SelectedIndex = si;
            var noteItems = _notes.ItemsSource?.OfType<Indexed>().ToList() ?? [];
            int ni = noteItems.FindIndex(x => x.Item is NoteInfo n && n.Id.Value == id);
            if (ni >= 0) _notes.SelectedIndex = ni;
            vm.HighlightShown();
        }
    }

    private Control HitCell(SearchHit h)
    {
        string kind = T(h.Kind switch { SearchKind.Note => "projects.kind.note", SearchKind.Artifact => "projects.kind.artifact", _ => "projects.kind.source" });
        return Line(kind + "  " + h.Title + (h.Stale ? T("projects.stale") : ""), h.Snippet, h.Stale);
    }

    private Control OperationCell(FileOperationInfo op)
    {
        // VW0a (W7 A): a change made on the 專案畫布 says so; the 檔案總管's and this page's do not
        string action = T("projects.op." + op.Action) + (op.Detail?.StartsWith(LeafFileChanges.ByCanvas, StringComparison.Ordinal) == true ? T("projects.op.by.canvas") : "");
        string what = op.Action == "root_access" ? T(op.Detail == "read_write" ? "projects.writable.mark" : "projects.readonly")
            : op.Path + (op.TargetPath is { } t ? " → " + t : "");
        // S6.27 (V6 A): words; the code is in the tooltip
        bool failed = op.Result is not ("ok" or "skipped");
        string result = op.Result == "ok" ? T("projects.step.done") : failed ? string.Format(CultureInfo.InvariantCulture, T("projects.op.failed"), action, WhyText(op.Result)) : T("projects.conflict.skip");
        var cell = Line(action + "  " + what, op.At.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + result, failed);
        cell = RecordsUi.WithStatus(new StatusIcon(WorkStatus.Operation(op.Result), _prefs), cell, action + "  " + what + ", " + result);
        if (failed) ToolTip.SetTip(cell, result + "\n" + op.Result);
        return cell;
    }

    /// <summary>Why a file operation did not work, from its recorded code (the 檔案總管's words, or this page's).</summary>
    private string WhyText(string code)
    {
        foreach (string key in new[] { "projects.op.why.", "explorer.code." })
            if (T(key + code.ToLowerInvariant()) is var text && text != key + code.ToLowerInvariant()) return text;
        return T("projects.op.why.other");
    }

    // ------------------------------------------------------------------ cells

    private sealed record Indexed(int Index, object Item);

    private static object? Item(ListBox list) => (list.SelectedItem as Indexed)?.Item;

    private RadioButton Tab(string name, string key, int index)
    {
        var radio = new RadioButton { Name = name, Content = T(key), GroupName = "ProjectsTabs" };
        radio.IsCheckedChanged += (_, _) => { if (!_updating && radio.IsChecked == true) ViewModel.SetTab(index); };
        return radio;
    }

    private ListBox List(string name, string labelKey, Func<object, Control> cell)
    {
        var list = new ListBox
        {
            Name = name, SelectionMode = SelectionMode.Single,
            ItemTemplate = new FuncDataTemplate<Indexed>((x, _) =>
            {
                if (x is null) return new TextBlock();
                var c = cell(x.Item);
                c.Name = Names.Row(name, x.Index);
                return c;
            }, supportsRecycling: false),
        };
        list[!ListBox.BackgroundProperty] = Leaf.Res("Card");
        AutomationProperties.SetName(list, T(labelKey));
        return list;
    }

    private Control TreeCell(TreeRow row)
    {
        var text = RecordsUi.Label("", row.Text, LeafMetrics.Small, token: row.Project?.Archived == true ? "Muted" : "Text");
        if (row.Project is null) text.FontWeight = FontWeight.SemiBold;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        var cell = RecordsUi.WithIcon(row.Project is null ? "project-group" : "projects", text);
        cell.Margin = new Thickness(row.Depth * 14, 0, 0, 0);
        AutomationProperties.SetName(cell, row.Text);
        return cell;
    }

    private Control SourceCell(object o) => o switch
    {
        SourceRow s => Line(T("projects.kind.source") + "  " + s.Source.RelativePath,
            "v" + s.Source.Version.ToString(CultureInfo.InvariantCulture) + "  " + s.Source.MediaType + "  " + s.Source.Sha256[..12], path: true),
        ArtifactInfo a => Line(T("projects.kind.artifact") + "  " + a.FileName + (a.Stale ? T("projects.stale") : "") + (a.State == ArtifactState.Failed ? T("projects.failed") : ""),
            "v" + a.Version.ToString(CultureInfo.InvariantCulture) + "  " + a.MediaType + "  " + T("projects.artifact." + ArtifactKey(a.State)) + "  " + a.Sha256[..12],
            a.Stale || a.State == ArtifactState.Failed),
        _ => new TextBlock(),
    };

    private static string ArtifactKey(ArtifactState s) => s switch
    {
        ArtifactState.Staged => "staged", ArtifactState.Ready => "ready", ArtifactState.ReviewRequired => "review", ArtifactState.Approved => "approved", _ => "failed",
    };

    private Control NoteCell(NoteInfo n) =>
        Line(n.Title, T("projects.note.life." + n.Lifecycle.ToString().ToLowerInvariant()) + "  r" + n.Revision.ToString(CultureInfo.InvariantCulture)
                      + (n.Archived ? T("projects.archived.mark") : ""));

    /// <summary>The note editor (tests).</summary>
    public NoteEditorView Editor => _editor;

    /// <summary>The 工作流程 tab (tests).</summary>
    public WorkflowView Flows => _flows;
    public ProjectCanvasView CanvasView => _canvas;

    /// <summary>The S6.14 panels (tests).</summary>
    public ExtractPanels Extract => _extractPanels;

    private Control TaskCell(TaskInfo t)
    {
        string key = ProjectsViewModel.StateKey(t.State);
        var cell = Line(t.TaskType, ViewModel.StateText(t.State) + "  " + t.ProgressDone.ToString(CultureInfo.InvariantCulture) + "/"
                        + t.ProgressTotal.ToString(CultureInfo.InvariantCulture), t.State is TaskState.Failed or TaskState.NeedsReview or TaskState.Blocked);
        cell = RecordsUi.WithStatus(new StatusIcon(WorkStatus.Of(t.State), _prefs, _taskStates.Change(t.Id.ToString())), cell, t.TaskType + ", " + ViewModel.StateText(t.State));
        cell.Tag = key;
        return cell;
    }

    private Control RunCell(RunInfo r)
    {
        string state = T("projects.run.state." + r.State) is var s && s.StartsWith("projects.", StringComparison.Ordinal) ? r.State : s;
        return RecordsUi.WithStatus(new StatusIcon(WorkStatus.Of(r), _prefs, _runStates.Change(r.Id.ToString())), Line(state,
            string.Join("  ", r.Nodes.Select(n => n.NodeId + ":" + (T("projects.node." + n.Status) is var ns && ns.StartsWith("projects.", StringComparison.Ordinal) ? n.Status : ns)))), state);
    }

    private Control HandoffCell(HandoffInfo h) =>
        Line(T("projects.handoff.state." + h.State) is var s && s.StartsWith("projects.", StringComparison.Ordinal) ? h.State : s,
            h.From + " → " + (h.To ?? T("projects.handoff.anyone")) + (h.Reason is { } why ? "  " + why : "") + "  "
            + string.Format(CultureInfo.InvariantCulture, T("projects.handoff.counts"), h.Packet.CompletedSteps.Count, h.Packet.RemainingSteps.Count));

    /// <summary>Two lines. <paramref name="path"/>: the first one ends in a file name, which stays when it is too long (S6.31, D3 A).</summary>
    private static Control Line(string main, string sub, bool warn = false, bool path = false)
    {
        var a = RecordsUi.Label("", main, LeafMetrics.Small, token: warn ? "Warn" : "Text");
        a.FontWeight = FontWeight.SemiBold;
        a.TextTrimming = path ? TextTrimming.LeadingCharacterEllipsis : TextTrimming.CharacterEllipsis;
        var b = RecordsUi.Label("", sub, LeafMetrics.Small, token: "Muted");
        b.TextTrimming = TextTrimming.CharacterEllipsis;
        var panel = new StackPanel { Spacing = 1, Background = Brushes.Transparent };
        panel.Children.Add(a);
        panel.Children.Add(b);
        AutomationProperties.SetName(panel, main);
        if (path) ToolTip.SetTip(panel, main);
        return panel;
    }

    // ------------------------------------------------------------------ layout helpers

    private static Control Card(Control child, double minHeight = 0) =>
        new Border { CornerRadius = new CornerRadius(LeafMetrics.RowRadius), ClipToBounds = true, Child = child, MinHeight = minHeight };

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

    /// <summary>S6.83w (P3 A): 還沒連結的資料夾: each folder from another computer by its name, with 連結資料夾….</summary>
    private void ShowUnlinked(ProjectsViewModel vm, IReadOnlyList<UnlinkedRootInfo> list, bool change)
    {
        _unlinked.IsVisible = list.Count > 0;
        if (ReferenceEquals(list, _unlinkedShown) || _unlinkedShown is { } was && was.SequenceEqual(list))
        {
            foreach (var b in _unlinked.Children.OfType<Panel>().SelectMany(p => p.Children.OfType<LeafButton>())) b.IsEnabled = change;
            return;
        }
        _unlinkedShown = list;
        _unlinked.Children.Clear();
        if (list.Count == 0) return;
        _unlinked.Children.Add(RecordsUi.Label("", T("projects.unlinked.heading"), LeafMetrics.Small, wrap: true, token: "Muted"));
        for (int i = 0; i < list.Count; i++)
        {
            var root = list[i];
            var link = Btn(Names.LinkFolder + "_" + i.ToString(CultureInfo.InvariantCulture), "projects.unlinked.link", LeafButtonKind.Secondary, _prefs, _english, async () =>
            {
                var current = ViewContinuation.Capture(this);
                if (await PickFolder() is { } path && current()) await vm.LinkFolder(root.Id, path);
            });
            link.IsEnabled = change;
            _unlinked.Children.Add(RecordsUi.Wrap(RecordsUi.Label(Names.Unlinked + "_" + i.ToString(CultureInfo.InvariantCulture),
                string.Format(CultureInfo.InvariantCulture, T("projects.unlinked.item"), root.Name), wrap: true), link));
        }
    }

    private LeafButton Btn(string name, string key, LeafButtonKind kind, UiPrefs? prefs, bool english, Func<Task> action) =>
        RecordsUi.Button(name, T(key), kind, prefs, english, () => _ = action());

    private Task OpenSelectedSource() => Item(_sources) switch
    {
        SourceRow s => ViewModel.OpenSource(s),
        ArtifactInfo a => ViewModel.OpenArtifact(a),
        _ => Task.CompletedTask,
    };

    private async Task<string?> DefaultPickFolder()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return null;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("projects.add_folder"), AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private string T(string key) => _t(key);
}
