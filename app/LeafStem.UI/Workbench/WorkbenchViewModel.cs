using Avalonia.Collections;
using Avalonia.Controls;
using AvaloniaEdit.Document;
using LeafStem.Core.Security;
using LeafStem.Engine.CodeIntel;
using LeafStem.Engine.History;
using LeafStem.Orchestrator.Workspace;
using LeafStem.UI.Controls;

namespace LeafStem.UI.Workbench;

/// <summary>What the workbench needs from the main program.</summary>
public sealed class WorkbenchServices
{
    /// <summary>The stem folder; null: nothing is kept.</summary>
    public string? DataFolder { get; init; }
    /// <summary>Opens a file with Windows' program for it, or shows a folder.</summary>
    public required Action<string> OpenInSystem { get; init; }
    /// <summary>A kind of file that Windows only shows (a picture, PDF, Office file). For all others, which might be run, the workbench
    /// only opens the folder.</summary>
    public Func<string, bool> OpensSafely { get; init; } = _ => false;
    /// <summary>Shows Markdown; never loads or runs anything in it.</summary>
    public Func<string, Control>? Markdown { get; init; }
    /// <summary>Asks for a folder; null: cancelled. Null here: the system's window.</summary>
    public Func<Task<string?>>? PickFolder { get; init; }
    public Func<Task<string?>>? PickFile { get; init; }
    /// <summary>S6.64 (G7 A): opens the second window, or shows it; null in the second window itself.</summary>
    public Action? OpenWindow { get; init; }
    /// <summary>S6.64: what was not saved when the program ended is offered here; only in the main window, so that it is not asked twice.</summary>
    public bool OffersRecovery { get; init; } = true;
    /// <summary>S6.64: the last folders, the same in both windows; null: its own.</summary>
    public WorkbenchSettings? Settings { get; init; }
    /// <summary>S6.72 (K2 A): 允許執行程式, shared with Leaf Chat; null: nothing ever runs.</summary>
    public RunSwitch? Run { get; init; }
    /// <summary>S6.74 (T6 A): puts the text in Leaf Chat's box, not sent; null: there is none.</summary>
    public Action<string>? AskChat { get; init; }
    /// <summary>S6.81 (V2 A): the PDF engine of its PDF viewer, made when a PDF is first shown, one for this 工作台; null: none.</summary>
    public Func<IPdfSource?>? Pdf { get; init; }
    /// <summary>S6.81 (M1 A): a player of one sound or video file (WebView2 in Leaf Studio's window); null: none here.</summary>
    public Func<string, IMediaPlayer?>? Media { get; init; }
    /// <summary>S6.83b: the changes AI programs proposed; null: none are shown.</summary>
    public IAiProposals? AiProposals { get; init; }
}

public enum FolderState { Closed, Opening, Open, Unreadable }

/// <summary>A row of the file tree.</summary>
public sealed class TreeRow(FolderEntry entry, int depth)
{
    public FolderEntry Entry { get; } = entry;
    public int Depth { get; } = depth;
    public FolderState State { get; internal set; }
    /// <summary>The row on the screen, so that it can be drawn again.</summary>
    internal Action? Redraw { get; set; }
}

/// <summary>What changed, for the page.</summary>
public enum WorkbenchChange { Folder, Tabs, Document, Colours, Message, Dirty, Ask, Compare, Columns, Terminal, Git, Tests, Problems, Proposals }

/// <summary>S6.61: the workbench's state: the folder, its tree, the open files. This part only reads; what writes is in .Edit and .Items. Used on the interface thread; reading,
/// colouring and folding are done beside it.</summary>
public sealed partial class WorkbenchViewModel : IDisposable
{
    private readonly WorkbenchServices _services;
    private static readonly ReadOnlySourceGuard _guard = new();          // one for the program: no folder of the person's may be written past HumanWorkspaceFileService
    private readonly DocumentTabStateManager _tabs = new(_guard);
    private readonly List<string> _openedFiles = [];
    private readonly CancellationTokenSource _ending = new();
    private int _tree, _opening;          // a newer number: what an older reading found is not used

    public WorkbenchViewModel(Func<string, string> t, WorkbenchServices services)
    {
        T = t;
        _services = services;
        Settings = services.Settings ?? new WorkbenchSettings(services.DataFolder);
        ShowAll = Settings.ShowAll;
        Search = new FolderSearchState(t);
        if (services.Run is { } run) run.Changed += OnRunChanged;          // S6.72
        if (services.DataFolder is { } data) _person = new HumanWorkspaceFileService(_guard, _history = new LocalHistoryService(WorkbenchStorage.HistoryIn(data)));
        if (services.AiProposals is { } ai) ai.Changed += OnProposals;          // S6.83b
    }

    public Func<string, string> T { get; }
    public WorkbenchServices Services => _services;
    public WorkbenchSettings Settings { get; }
    /// <summary>S6.63: the search in all files of the folder, and what is shown at the left.</summary>
    public FolderSearchState Search { get; }
    public WorkbenchPane Pane { get; set; }
    /// <summary>S6.64: 全部顯示 of this window; the saved one is what a new window begins with.</summary>
    public bool ShowAll { get; private set; }
    public string? Root { get; private set; }
    public AvaloniaList<TreeRow> Rows { get; } = [];
    public IReadOnlyList<DocumentTab> Tabs => _tabs.Tabs;
    public DocumentTab? Active => _tabs.ActiveTab;
    /// <summary>Said under the toolbar: what could not be done.</summary>
    public string Message { get; private set; } = "";
    /// <summary>Files opened last, the newest first (only while the program runs).</summary>
    public IReadOnlyList<string> OpenedFiles => _openedFiles;
    internal int Working { get; private set; }

    public event Action<WorkbenchChange>? Changed;

    private void Raise(WorkbenchChange what)
    {
        Changed?.Invoke(what);
        GitNotice(what);          // S6.73
        TestsNotice(what);          // S6.74
        LspNotice(what);          // S6.75
    }

    public void Say(string message)
    {
        if (Message == message) return;
        Message = message;
        Raise(WorkbenchChange.Message);
    }

    private string Say(string key, string name) => string.Format(System.Globalization.CultureInfo.InvariantCulture, T(key), name);

    /// <summary>Counts what is going on, for the tests; an error in it is shown, not thrown into the program.</summary>
    private async Task Work(Func<Task> what)
    {
        Working++;
        try { await what(); }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { Say(e.Message); }
        finally { Working--; }
    }

    // ------------------------------------------------------------------ the folder
    public Task OpenFolder(string path) => Work(async () =>
    {
        Say("");
        string folder = Path.GetFullPath(path);
        int mine = ++_opening;
        bool all = ShowAll;
        var rows = await Task.Run(() => Build(folder, [], all));
        if (mine != _opening) return;
        if (rows is null)
        {
            Say(Say("workbench.folder.unreadable", folder));
            return;
        }
        if (!await Settle(() => Tabs.Where(t => !WorkbenchFile.In(t.FullPath, folder))) || mine != _opening) return;          // S6.62: what is not saved
        _tree++;
        if (!string.Equals(Root, folder, StringComparison.OrdinalIgnoreCase)) EndRuns();          // S6.72: another folder (also after none)
        Root = folder;
        Rows.Clear();
        Rows.AddRange(rows);
        // the files of the folder before are closed; one that was opened alone and is in this folder stays
        foreach (var tab in Tabs.Where(t => !WorkbenchFile.In(t.FullPath, folder)).ToList()) Drop(tab);
        Settings.Opened(folder);
        Watch(folder);
        Search.Folder(folder);
        Raise(WorkbenchChange.Folder);
        Raise(WorkbenchChange.Tabs);
        Raise(WorkbenchChange.Document);
        LookAtProposals();          // S6.83b
        if (all != ShowAll) _ = RefreshTree();
    });

    private bool Drop(DocumentTab tab)
    {
        tab.Reading++;          // what is still being read for it is not used
        tab.Painting++;
        bool closed = _tabs.Close(tab);
        if (closed) Gone(tab);
        if (closed) LspClosed(tab);          // S6.75
        if (closed) NotebookDropped(tab);          // S6.79: its Python ends
        if (tab.Dirty) KeepSoon();
        return closed;
    }

    public Task CloseFolder() => Work(async () =>
    {
        int mine = ++_opening;
        if (!await Settle(() => Tabs.Where(t => WorkbenchFile.In(t.FullPath, Root))) || mine != _opening) return;
        _tree++;
        string? was = Root;
        EndRuns();          // S6.72
        Root = null;
        Rows.Clear();
        Watch(null);
        Search.Folder(null);
        foreach (var tab in Tabs.Where(t => WorkbenchFile.In(t.FullPath, was)).ToList()) Drop(tab);
        Say("");
        Raise(WorkbenchChange.Folder);
        LookAtProposals();          // S6.83b
        Raise(WorkbenchChange.Tabs);
        Raise(WorkbenchChange.Document);
    });

    /// <summary>What is typed and not saved is looked in as it is typed.</summary>
    public void SearchFolder(FolderQuestion question)
    {
        if (Root is not { } root) return;
        Search.Start(root, ShowAll, question, Tabs.Where(t => t is { Dirty: true, Document: not null }).ToDictionary(t => t.FullPath, t => t.Document!.CreateSnapshot(), StringComparer.OrdinalIgnoreCase));
    }

    public Task SetShowAll(bool all)
    {
        ShowAll = Settings.ShowAll = all;
        return RefreshTree();
    }

    /// <summary>Opens or closes a folder of the tree. A link is not opened.</summary>
    public Task Toggle(TreeRow row) => Work(async () =>
    {
        if (!row.Entry.IsFolder || row.Entry.IsLink || row.State == FolderState.Opening) return;
        int at = Rows.IndexOf(row);
        if (at < 0) return;
        if (row.State == FolderState.Open)
        {
            _tree++;
            int n = at + 1;
            while (n < Rows.Count && Rows[n].Depth > row.Depth) n++;
            if (n > at + 1) Rows.RemoveRange(at + 1, n - at - 1);
            row.State = FolderState.Closed;
            row.Redraw?.Invoke();
            return;
        }
        row.State = FolderState.Opening;
        row.Redraw?.Invoke();
        bool all = ShowAll;
        var inner = await Task.Run(() => FolderReader.Read(row.Entry.Path, all, _ending.Token));
        row.State = inner is null ? FolderState.Unreadable : FolderState.Open;
        row.Redraw?.Invoke();
        at = Rows.IndexOf(row);          // the tree may have been read again meanwhile
        if (at < 0 || inner is null) return;
        _tree++;
        Rows.InsertRange(at + 1, inner.Select(e => new TreeRow(e, row.Depth + 1)));
    });

    /// <summary>Reads the open folders again.</summary>
    public Task RefreshTree() => Work(async () =>
    {
        _refreshAgain = true;
        if (_refreshing) return;          // the one that is going on reads once more
        _refreshing = true;
        try { await ReadTreeAgain(); }
        finally { _refreshing = false; }
    });

    private bool _refreshing, _refreshAgain;
    /// <summary>Folders to open with the next reading: something was made in them, or they have another name.</summary>
    private readonly List<string> _alsoOpen = [];

    private async Task ReadTreeAgain()
    {
        while (_refreshAgain && Root is { } root)
        {
            _refreshAgain = false;
            int mine = ++_tree;
            var open = Rows.Where(r => r.State == FolderState.Open).Select(r => r.Entry.Path).Concat(_alsoOpen).ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool all = ShowAll;
            var rows = await Task.Run(() => Build(root, open, all));
            if (mine != _tree)          // something was opened or closed meanwhile
            {
                if (Rows.Any(r => r.State == FolderState.Opening)) await Task.Delay(50);
                _refreshAgain = true;
                continue;
            }
            _alsoOpen.Clear();
            if (rows is null) Say(Say("workbench.folder.unreadable", root));
            rows ??= [];
            if (rows.Count == Rows.Count && rows.Zip(Rows).All(p => p.First.Entry == p.Second.Entry && p.First.Depth == p.Second.Depth && p.First.State == p.Second.State)) continue;
            Rows.Clear();
            Rows.AddRange(rows);
            Raise(WorkbenchChange.Folder);
        }
    }

    private List<TreeRow>? Build(string folder, HashSet<string> open, bool all)
    {
        var rows = new List<TreeRow>();
        bool Add(string path, int depth)
        {
            if (FolderReader.Read(path, all, _ending.Token) is not { } entries) return false;
            foreach (var entry in entries)
            {
                var row = new TreeRow(entry, depth);
                rows.Add(row);
                if (entry is { IsFolder: true, IsLink: false } && open.Contains(entry.Path)) row.State = Add(entry.Path, depth + 1) ? FolderState.Open : FolderState.Unreadable;
            }
            return true;
        }
        return Add(folder, 0) ? rows : null;
    }

    // ------------------------------------------------------------------ the files
    public Task OpenFile(string path) => Work(async () =>
    {
        Say("");
        var tab = _tabs.OpenOrSelect(Path.GetFullPath(path));
        _openedFiles.RemoveAll(p => p.Equals(tab.FullPath, StringComparison.OrdinalIgnoreCase));
        _openedFiles.Insert(0, tab.FullPath);
        if (_openedFiles.Count > 30) _openedFiles.RemoveAt(30);
        Raise(WorkbenchChange.Tabs);
        Raise(WorkbenchChange.Document);
        if (tab.File is null || tab.File.Text is null) await Read(tab);
        else await CheckFiles();
        if (tab.Told) await CheckFiles();          // it was changed while it was read
    });

    public void Select(DocumentTab tab)
    {
        if (ReferenceEquals(tab, Active)) return;
        _tabs.Select(tab);
        Raise(WorkbenchChange.Tabs);
        Raise(WorkbenchChange.Document);
        _ = CheckFiles();
    }

    public Task Close(DocumentTab tab) => Work(async () =>
    {
        if (!await Settle(() => [tab]) || !Drop(tab)) return;
        Raise(WorkbenchChange.Tabs);
        Raise(WorkbenchChange.Document);
    });

    public void SetPreview(DocumentTab tab, bool on)
    {
        tab.Preview = on;
        Raise(WorkbenchChange.Document);
    }

    private async Task Read(DocumentTab tab)
    {
        int mine = ++tab.Reading;
        tab.Told = false;
        var file = await Task.Run(() => WorkbenchFile.ReadAsync(tab.FullPath, _ending.Token));
        if (mine != tab.Reading) return;
        if (tab.Dirty)
        {
            ReadBesideEdits(tab, file);
            return;
        }
        if (tab.File?.Text is { } before)
        {
            (tab.Gone, tab.Old) = (file.Look == FileLook.Missing, file.Look == FileLook.Unreadable);
            if (file.Look is FileLook.Missing or FileLook.Unreadable)          // what was read stays
            {
                Raise(WorkbenchChange.Document);
                return;
            }
            if (file.Text == before && file.Look == tab.File.Look)          // the colours that are being made stay right
            {
                tab.File = file;
                Raise(WorkbenchChange.Document);
                return;
            }
        }
        tab.Gone = tab.Old = false;
        await Put(tab, file, mine);
    }

    /// <summary>The file takes the place of what the tab shows. Nothing typed is lost, only what was there at <paramref name="lose"/>.</summary>
    private async Task Put(DocumentTab tab, WorkbenchFile file, int mine, ITextSourceVersion? lose = null)
    {
        if (file.Text is not { } text)
        {
            if (mine != tab.Reading) return;
            if (tab.Dirty && !Same(tab, lose))
            {
                ReadBesideEdits(tab, file);
                return;
            }
            (tab.File, tab.Outside, tab.Document, tab.Colours, tab.Folds, tab.Editing) = (file, null, null, SyntaxSpans.Empty, [], false);
            Raise(WorkbenchChange.Document);
            return;
        }
        var document = await Task.Run(() =>
        {
            var made = new TextDocument(text) { FileName = tab.FullPath };
            made.UndoStack.ClearAll();
            made.SetOwnerThread(null);
            return made;
        });
        if (mine != tab.Reading) return;
        if (tab.Dirty && !Same(tab, lose))          // typed meanwhile
        {
            tab.Told = _checkAgain = true;
            return;
        }
        document.SetOwnerThread(Thread.CurrentThread);
        bool was = tab.Dirty;
        (tab.File, tab.Outside, tab.Document, tab.Colours, tab.Folds) = (file, null, document, SyntaxSpans.Empty, []);
        tab.Painting++;
        Follow(tab, document);
        if (tab.Editing && EditProblem(tab) is not null) tab.Editing = false;
        Raise(WorkbenchChange.Document);
        if (was)
        {
            Raise(WorkbenchChange.Dirty);
            KeepSoon();
        }
        if (file.Look != FileLook.Full) return;
        await Paint(tab, document, text);
    }

    private async Task Paint(DocumentTab tab, TextDocument document, string text)
    {
        int painting = tab.Painting;
        if (ReferenceEquals(tab.Document, document)) LspText(tab, text);          // S6.75: the server and the built-in analysis see it
        // two steps, so that the colours do not wait for the folding
        var colours = await Task.Run(() => LightweightSyntaxHighlighter.Spans(text, tab.FullPath));
        if (!ReferenceEquals(tab.Document, document) || tab.Painting != painting) return;
        tab.Colours = colours;
        if (Shown(tab)) Raise(WorkbenchChange.Colours);
        var folds = await Task.Run(() => CodeFoldingEngine.ComputeFoldableRegions(text, Path.GetExtension(tab.FullPath)));
        if (!ReferenceEquals(tab.Document, document) || tab.Painting != painting) return;
        tab.Folds = folds;
        if (Shown(tab)) Raise(WorkbenchChange.Colours);
    }

    public void Dispose()
    {
        if (_ending.IsCancellationRequested) return;
        EndRecovery();
        Search.Dispose();
        DisposeRunner();          // S6.72: what the 終端機 runs ends with the 工作台
        _gitScope.Cancel();          // S6.73: and git of this window
        StopTests();          // S6.74: and its tests
        _testsScope.Cancel();
        LspEnd();          // S6.75: and its language servers
        _pdfClosed = true;
        if (_pdf is { IsValueCreated: true, Value: { } pdf }) pdf.Dispose();          // S6.81: it stops its engine off this thread          // S6.81: and its PDF engine
        if (_services.Run is { } run) run.Changed -= OnRunChanged;
        if (_services.AiProposals is { } ai) ai.Changed -= OnProposals;          // S6.83b
        Asking?.Answer(Asking.Choices.Count - 1);
        _ending.Cancel();
        _opening++;
        _tree++;
        foreach (var tab in Tabs) tab.Reading++;
        var old = _watcher;
        _watcher = null;
        if (old is not null) _ = Task.Run(old.Dispose);          // a network folder can take long to answer
    }
}
