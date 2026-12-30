extern alias leafcore;

using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Threading;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Sync;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Repair;
using DuplexScanPDF.Shell.UI.Workspace;
using DuplexScanPDF.Shell.UI.Restore;
using DuplexScanPDF.Shell.UI.Report;
using DuplexScanPDF.Shell.UI.Translate;

namespace DuplexScanPDF.Shell.UI;

/// <summary>One entry of the navigation bar: home, the five modes, the shell-only modes (S4.8a: restore), notes,
/// settings (S4_0_SHELL_SPEC 4.1).</summary>
public sealed record NavItem(string Key, string Label, string Symbol, ShellMode? Mode);

/// <summary>The one window's state: which page is shown, the interface language, the notes page (made on first
/// visit, then kept), the about page's engine and algorithm-service status.</summary>
public sealed class ShellViewModel : ViewModelBase, IDisposable
{
    public const string Home = "home", NotesKey = "notes", SettingsKey = "settings", RestoreKey = "restore", CollectionKey = "collection", RepairKey = "repair", EditKey = "edit", TranslateKey = "translate", ReportKey = "report",
        HistoryKey = "history", HelpKey = "help", ProjectsKey = "projects", ExplorerKey = "explorer", WorkspaceKey = "workspace", WorkbenchKey = "workbench";
    private readonly ShellServices _services;
    private string _current = Home, _language, _choice, _settingsMessage = "", _algoStatus = "", _engineStatus = "";
    private bool _splash;
    private AlgoHost? _algo;
    private CancellationTokenSource? _algoCancel;
    private readonly object _gate = new();
    private bool _disposed;
    private readonly SemaphoreSlim _presentHandoffs = new(1);

    public ShellViewModel(ShellServices services)
    {
        _services = services;
        _algo = new AlgoHost(null, services.AlgoSessionBase);
        _choice = services.Settings.LoadLanguageChoice();
        _language = ShellText.Resolve(_choice);
        ShellText.Active = _language;   // S6.58: for code that only knows "Chinese or not"
        global::DuplexScanPDF.Shell.UI.Design.UiFonts.Current = _language;
        _splash = services.Settings.LoadSplash();
        Prefs = new Design.UiPrefs(services.Settings, services.ReducedMotion) { Language = _language };
        Nav = BuildNav();
        NavigateCommand = new RelayCommand(k => Navigate(k as string ?? Home));
        _algoStatus = T("about.algo.builtin");
        _engineStatus = "…";
        DocInfo = new(services.Notes.Engine.Get, services.Trust ?? (() =>
            DuplexScanPDF.Collection.TrustStore.Default(services.TkDataDir ?? services.Settings.DataDirectory)));
        var componentEnv = new Components.ComponentEnvironment
        {
            DataDir = services.TkDataDir ?? "",
            LocateEngine = () => services.Notes.Engine.InstalledFiles,
            LastEngineCheck = () => services.Notes.Engine.LastCheck ?? (_engineCode is { } code ? new EngineCheck(code, "", "", "") : null),
            EngineHealthy = () => services.Notes.Engine.WorkerHealthy,
            EngineHandshake = services.Notes.Engine.CheckConnection,
            AlgoState = () => ("ALGO_BUILT_IN", ""),
            AlgoVersion = () => "",
            AlgoPing = () => null,
            Which = FindOnPath,
            Windows = OperatingSystem.IsWindows(),
            GlyphBankPath = FindGlyphBank(),
            GoogleClientPaths = services.TkDataDir is { } tk ? GoogleClientPaths(tk) : [],
            RunProcess = OcrSettings.RunTesseract,
        };
        Components = new(services.Components?.Invoke(componentEnv) ?? componentEnv);
        // S6.83p (U1-U4 A): 自動更新, off until the person turns it on and agrees
        if (services.UpdateData is { } updates)
        {
            Updates = new Update.AutoUpdater(updates, AppInfo.ProductVersion, services.UpdateWeb ?? (() => new HomeChat.WebAccess()), services.UpdateClock,
                services.UpdateKey ?? AppInfo.UpdatePublicKey, services.UpdateDefaultUrl);
            if (services.UpdateStartDelay is { } first) _ = LookForUpdates(Updates, first, services.UpdateLookEvery, _updateCancel.Token);
            // S6.83q (Q1-Q12 A): installing, going back; what LeafUpdate did last time is said once
            Installer = new Update.UpdateInstaller(Updates, services.UpdateApp ?? AppContext.BaseDirectory, updates, services.UpdateLaunch, T, () => UiLanguages.IsRtl(Language));
            UpdateMessage = Installer.TakeResult();
        }
        // S4.15: account and sync (off until the user turns it on); files shared with the Tk version (D196 A)
        if (services.Records is { } records && services.TkDataDir is { Length: > 0 } syncData)
        {
            Sync = new AccountSync(this, records, syncData, services);
            records.SyncWorthy += Sync.AfterChange;
        }
    }

    /// <summary>S4.15: account and sync (null without records or a Tk data folder).</summary>
    public AccountSync? Sync { get; }

    /// <summary>Every page. The navigation bar shows <see cref="Bar"/>.</summary>
    public IReadOnlyList<NavItem> Nav { get; private set; }

    /// <summary>S6.26 (U2, U4 A): the bar entries that hold more than one page, shown as tabs under the bar.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> TabPages = new Dictionary<string, IReadOnlyList<string>>
    {
        [WorkspaceKey] = [ExplorerKey, ProjectsKey, NotesKey, HistoryKey],
        [SettingsKey] = [SettingsKey, HelpKey],
    };

    /// <summary>S6.28 (P1 A): the files view and the project view share the tab 檔案和專案.</summary>
    public static string TabOf(string page) => page == ProjectsKey ? ExplorerKey : page;

    /// <summary>The tabs of a bar entry, by the key of their (first) page.</summary>
    public static IReadOnlyList<string> Tabs(string barKey) => TabPages[barKey].Where(p => TabOf(p) == p).ToList();

    public string TabLabel(string tab) => tab == ExplorerKey ? T("nav.files") : Nav.First(n => n.Key == tab).Label;

    /// <summary>A tab was chosen: 檔案和專案 shows the view used last in it.</summary>
    public void OpenTab(string tab)
    {
        if (TabOf(CurrentKey) != tab) Navigate(tab == ExplorerKey ? _filesView : tab);
    }

    private string _filesView = ExplorerKey;

    /// <summary>S6.26 (U1 A): the navigation bar: home, 工作區, 工作台 (S6.61), the six modes, settings.</summary>
    public IReadOnlyList<NavItem> Bar =>
    [
        Nav.First(n => n.Key == Home), new(WorkspaceKey, T("nav.workspace"), "▤", null), Nav.First(n => n.Key == WorkbenchKey),
        .. Nav.Where(n => n.Mode is not null), Nav.First(n => n.Key == SettingsKey),
    ];

    /// <summary>The bar entry a page belongs to.</summary>
    public static string BarKeyOf(string page) => TabPages.FirstOrDefault(g => g.Value.Contains(page)).Key ?? page;

    private string? _workspacePage;

    /// <summary>S6.26 (U3 A): the workspace page used last; at first 檔案總管, which makes no project database.</summary>
    public string WorkspacePage => _workspacePage ??=
        _services.Settings.LoadWorkspacePage() is { } saved && TabPages[WorkspaceKey].Contains(saved) ? saved : ExplorerKey;

    private void RememberWorkspacePage(string key)
    {
        if (BarKeyOf(key) != WorkspaceKey || key == WorkspacePage) return;
        _workspacePage = key;
        try { _services.Settings.SaveWorkspacePage(key); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diagnostics.Record(ex, fileSystemOperation: true); }
    }
    /// <summary>S4.10 R1: appearance, interface animation and text labels (settings page).</summary>
    public Design.UiPrefs Prefs { get; }
    public RelayCommand NavigateCommand { get; }
    public string Language { get => _language; private set => Set(ref _language, value); }
    public string LanguageChoice => _choice;
    public bool LanguageFromEnvironment => ShellText.EnvChoice() is not null;
    public string CurrentKey { get => _current; private set => Set(ref _current, value); }
    public NavItem CurrentItem => Nav.First(n => n.Key == _current);
    public string SettingsMessage { get => _settingsMessage; private set => Set(ref _settingsMessage, value); }
    public string AlgoStatus { get => _algoStatus; private set => Set(ref _algoStatus, value); }
    public string EngineStatus { get => _engineStatus; private set => Set(ref _engineStatus, value); }
    /// <summary>S4.0b: the settings page's start-up animation choice.</summary>
    public bool SplashEnabled => _splash;
    /// <summary>S4.0b: whether this start shows the animation (allowed by the head and switched on in settings).</summary>
    public bool ShowSplashAtStart => _services.SplashAllowed && _splash;
    public bool ReducedMotion => _services.ReducedMotion();
    /// <summary>S4.0b: how long the start-up animation was shown (ms), once it has ended; null before or without one.</summary>
    public double? SplashShownMs { get; private set; }
    public string? IconPath => _services.IconPath;
    public static string Version =>
        typeof(ShellViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0";

    /// <summary>The embedded notes page, made the first time the notes entry is opened (T8: no index scan at start-up).</summary>
    public Control? NotesView { get; private set; }
    public AllNotesViewModel? Notes { get; private set; }

    /// <summary>S6.83s (N7 A): the note open in the notes centre: with changes not saved (editing, or ink) it waits for the next sync.</summary>
    internal IReadOnlyDictionary<string, DuplexScanPDF.Dsp.NoteOpen> OpenNotes()
    {
        var open = new Dictionary<string, DuplexScanPDF.Dsp.NoteOpen>(StringComparer.OrdinalIgnoreCase);
        if (Notes?.Detail is { } d)
            try { open[Path.GetFullPath(d.Entry.Path)] = d.IsEditing || d.HasUnsavedInk ? DuplexScanPDF.Dsp.NoteOpen.Unsaved : DuplexScanPDF.Dsp.NoteOpen.Open; }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { }
        OpenFiles.Into(OpenFiles.NotesKind, open);          // S6.83u (W1, W2 A): notes in windows of their own, and any other part that says so
        return open;
    }

    /// <summary>S6.83u (W2 A): what each part of the program has open, told by that part.</summary>
    internal OpenFiles OpenFiles { get; } = new();

    /// <summary>S6.83t (C4 A): the conversation Leaf Chat shows: while it answers it waits for the next sync; shown, it is never written over.</summary>
    internal IReadOnlyDictionary<string, DuplexScanPDF.Dsp.NoteOpen> OpenChats()
    {
        var open = new Dictionary<string, DuplexScanPDF.Dsp.NoteOpen>(StringComparer.OrdinalIgnoreCase);
        if (_homeChat is { } chat && _services.ChatData is { } folder)
            open[Path.GetFullPath(Path.Combine(folder, chat.Id.ToString("D") + ".json"))] = chat.SyncState();          // CHAT_RISKS R3 (Q1 A)
        return open;
    }

    /// <summary>S6.83t: conversations came from another computer: Leaf Chat reads its list again.</summary>
    internal void ChatsArrived(DuplexScanPDF.Dsp.NotesReport? report = null) => _homeChat?.Arrived(report?.ConflictFrom ?? []);          // CHAT_RISKS R3 (Q2 A): the conversation shown is read again too

    /// <summary>S6.83w (P6 A): the project note open in the 專案 page with changes not saved waits for the next sync.</summary>
    internal ISet<Guid> UnsavedProjectNotes()
    {
        var set = new HashSet<Guid>();
        if (Projects is { NoteDirty: true, OpenNote: { } note }) set.Add(note.Id.Value);
        return set;
    }

    /// <summary>S6.83w (P6 A): projects came from another computer: the 專案 page and the open note (when nothing is changed there) look again.</summary>
    internal async void ProjectsArrived()
    {
        if (Projects is not { IsOpen: true } vm) return;
        await vm.Refresh();
        if (vm.OpenNote is { } open) await vm.NoteChangedElsewhere(open.Id.Value);
    }

    /// <summary>S6.83s: notes came from another computer: the notes centre looks again.</summary>
    internal async void NotesArrived()
    {
        if (Notes is { } vm) await vm.LoadAsync();
        OpenFiles.Arrived(OpenFiles.NotesKind);          // S6.83u (W1 A): a note in a window of its own reads it again
    }
    /// <summary>S4.8a: the ⑥ restore page's state, made the first time the page is opened, then kept.</summary>
    public RestoreViewModel? Restore { get; private set; }
    /// <summary>S4.1: the ① collection page's state, made the first time the page is opened, then kept.</summary>
    public CollectionViewModel? Collection { get; private set; }
    /// <summary>S4.2: the ② fill-gaps-and-edit page's state; it works on <see cref="Collection"/>'s document (D72).</summary>
    public RepairViewModel? Repair { get; private set; }
    /// <summary>S4.3a: mode ③, made on the first visit (with ① and ② behind it: one document, D72).</summary>
    public Edit.EditViewModel? Edit { get; private set; }
    /// <summary>S4.11: the ④ translate page's state, made the first time the page is opened, then kept.</summary>
    public TranslateViewModel? Translate { get; private set; }
    /// <summary>S4.12: the ⑤ report page's state, made the first time the page is opened, then kept.</summary>
    public ReportViewModel? Report { get; private set; }
    /// <summary>S4.13a: the history page's state, made the first time the page is opened, then kept.</summary>
    public Records.HistoryViewModel? History { get; private set; }
    /// <summary>S6.9: the 專案 page's state, made on its first visit (the database opens when the page is shown).</summary>
    public Projects.ProjectsViewModel? Projects { get; private set; }
    /// <summary>S6.21 (E1 A): the 檔案總管 page's state (made on first visit).</summary>
    public Explorer.ExplorerViewModel? Explorer { get; private set; }

    /// <summary>S6.61: 工作台, made the first time its page is opened.</summary>
    public LeafStem.UI.Workbench.WorkbenchViewModel? Workbench { get; private set; }

    /// <summary>S6.62: it asks something or writes a file. What is only typed there stays where it is, so nobody has to wait for it.</summary>
    public bool EditorHolds => Workbench?.Holds == true || SecondHolds?.Invoke() == true;

    /// <summary>S6.64: the second window asks something or writes a file.</summary>
    public Func<bool>? SecondHolds { get; set; }

    /// <summary>S6.62: what it keeps, for 設定; null: nothing is kept.</summary>
    internal LeafStem.UI.Workbench.WorkbenchStorage? WorkbenchStorage => _services.StemData is { } data ? new(data) : null;

    /// <summary>S6.64 (G7 A): the view opens the second window.</summary>
    public Action? OpenWorkbenchWindow { get; set; }

    /// <summary>S6.64: the 工作台 of the second window: its own folder and tabs, the same last folders, and it does not offer what was lost.</summary>
    public LeafStem.UI.Workbench.WorkbenchViewModel SecondWorkbench() => NewWorkbench(second: true);

    /// <summary>S6.83g (G1 A): the 工作台 of one more window; each window has its own PDF engine folder (engine-wb2, engine-wb3…).</summary>
    public LeafStem.UI.Workbench.WorkbenchViewModel SecondWorkbench(int number) => NewWorkbench(second: true, engine: number == 2 ? null : "engine-wb" + number.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>S6.83g (G1 A): the 檔案總管 of one more window (its own folder and history; 快速存取, permissions and views are shared).</summary>
    internal Explorer.ExplorerViewModel NewExplorerWindow() => new(T, NewExplorerServices(null));

    /// <summary>S6.83g (G1 A): the 歷史 of one more window.</summary>
    internal Records.HistoryViewModel NewHistoryWindow() => new(_services.Records, T, _services.OpenInSystem);

    /// <summary>S6.82b (E2 A): the 工作台 of 快速編輯 (a window of its own process): no second window, no recovery, no Leaf Chat;
    /// its PDF engine in a folder of this process.</summary>
    public LeafStem.UI.Workbench.WorkbenchViewModel QuickWorkbench() => NewWorkbench(second: true, quick: true);

    /// <summary>S6.82b: --open-in-workbench (快速編輯's 「在 Leaf 工作台打開」): the 工作台 with that file.</summary>
    public async Task OpenOnStart(string file)
    {
        Navigate(WorkbenchKey);
        if (Workbench is { } bench) await bench.OpenFile(file);
    }

    private LeafStem.UI.Workbench.RunSwitch? _runSwitch;
    private bool _runWas;

    /// <summary>S6.72 (K2 A): 允許執行程式 of the 工作台 is Leaf Chat's 允許執行命令和 MCP 伺服器; LeafStem's programs (StemProcess) follow it.</summary>
    internal LeafStem.UI.Workbench.RunSwitch RunSwitch
    {
        get
        {
            if (_runSwitch is not null) return _runSwitch;
            _runSwitch = new LeafStem.UI.Workbench.RunSwitch(() => HomeChat.Commands.Allowed, async on =>
            {
                bool saved = await HomeChat.AllowCommands(on);
                SyncRun();
                await _runSetting;          // on: StemProcess lets the command start
                return saved;
            });
            return _runSwitch;
        }
    }

    private void SyncRun()
    {
        if (_homeChat is null) return;
        bool on = _homeChat.Commands.Allowed;
        if (_runSynced && on == _runWas) return;
        (_runSynced, _runWas) = (true, on);
        // off: every program of LeafStem ends, and waiting for them can take seconds: beside the interface, in order
        if (!on) LeafStem.Engine.Processes.StemProcess.Refuse();          // S6.75: nothing starts while the others are being ended
        _runSetting = _runSetting.ContinueWith(_ => LeafStem.Engine.Processes.StemProcess.Allowed = on, TaskScheduler.Default);
        _runSwitch?.Raise(on);
    }

    private bool _runSynced;
    private Task _runSetting = Task.CompletedTask;

    /// <summary>For the tests: StemProcess has followed the switch.</summary>
    internal Task RunSet => _runSetting;

    private LeafStem.UI.Workbench.WorkbenchViewModel NewWorkbench(bool second = false, bool quick = false, string? engine = null) => new(T, new LeafStem.UI.Workbench.WorkbenchServices
    {
        Run = RunSwitch,
        DataFolder = _services.StemData, OpenInSystem = _services.OpenInSystem, PickFolder = _services.PickWorkbenchFolder, PickFile = _services.PickWorkbenchFile,
        OpenWindow = quick ? null : () => OpenWorkbenchWindow?.Invoke(),          // S6.83g (G1 A): from every window
        OffersRecovery = !second, Settings = second ? Workbench?.Settings : null,
        OpensSafely = path => UI.Explorer.ExplorerKinds.OfExtension(Path.GetExtension(path)) is UI.Explorer.ExplorerKind.Pdf or UI.Explorer.ExplorerKind.Image
            or UI.Explorer.ExplorerKind.Audio or UI.Explorer.ExplorerKind.Office or UI.Explorer.ExplorerKind.Note
            || LeafStem.UI.Workbench.FileViewers.KindOf(path) == LeafStem.UI.Workbench.ViewerKind.Media,          // S6.81: video too (mkv ... in its own program)
        Markdown = text => UI.HomeChat.MarkdownView.Render(text, T),
        AskChat = quick ? null : AskChat,          // S6.74
        Pdf = () => (quick ? WorkbenchEngine("engine-quick-" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)) : engine is not null ? WorkbenchEngine(engine) : WorkbenchEngine(second)) is { } pdfEngine
            ? new WorkbenchPdf(pdfEngine) : null,          // S6.81
        Media = path => FilePlayers.Factory?.Invoke(path) is { } player ? new WorkbenchPlayer(player) : null,
        AiProposals = quick ? null : _aiFiles,          // S6.83b
    });

    /// <summary>S6.81: the PDF engine of a 工作台 (one for each window); null when it is not installed or not as its lock says.</summary>
    private IPdfEngine? WorkbenchEngine(bool second) => WorkbenchEngine(second ? "engine-wb2" : "engine-wb");

    /// <summary>S6.82: the PDF engine for what AI programs read (its own folder; one reading at a time, ShellAiDesk).</summary>
    internal LeafStem.UI.Workbench.IPdfSource? AiPdf() => WorkbenchEngine("engine-ai") is { } engine ? new WorkbenchPdf(engine) : null;

    private IPdfEngine? WorkbenchEngine(string folder)
    {
        if (_services.WorkbenchEngine is { } made) return made();
        if (_services.Notes.Engine.InstalledFiles is not { } f) return null;
        try { return new DspEngineWorker(f.Worker, f.Lock, Path.Combine(_services.LeafBase ?? _services.TempRoot, folder)) { TrustUnchanged = true }; }
        catch (EngineException) { return null; }
    }

    /// <summary>S6.74 (T6 A): 問 Leaf Chat of 測試: the home page, with the text in Leaf Chat's box (not sent).</summary>
    public event Action? ChatAsked;

    internal void AskChat(string text)
    {
        HomeChat.Offer(text);
        Navigate(Home);
        ChatAsked?.Invoke();          // the main window comes forward (the 工作台 may be another window)
    }
    private Explorer.ExplorerProjects? _explorerProjects;
    private Explorer.QuickAccessStore? _quick;
    private Explorer.ExplorerPlaces? _places;
    private string? _explorerData;

    /// <summary>S6.21: the 檔案總管's folder (the services' one, or a new folder under the temp folder in tests).</summary>
    internal string ExplorerData => _explorerData ??= _services.ExplorerData
        ?? Path.Combine(_services.TempRoot, "LeafStudio-explorer-" + Guid.NewGuid().ToString("N"));

    internal Explorer.ExplorerPlaces ExplorerPlaces => _places ??= _services.ExplorerPlaces
        ?? global::DuplexScanPDF.Shell.UI.Explorer.ExplorerPlaces.ForThisPc(DuplexScanPDF.Dsp.DataFolders.AppData(),
            DuplexScanPDF.Dsp.DataFolders.LocalAppData());

    /// <summary>S6.21 (E3 A): 快速存取's record, shared by the 檔案總管 and the modes (最近使用的檔案: files opened or
    /// loaded in Leaf Studio).</summary>
    internal Explorer.QuickAccessStore Quick => _quick ??= new Explorer.QuickAccessStore(ExplorerData,
        [ExplorerPlaces.Desktop, ExplorerPlaces.Downloads, ExplorerPlaces.Documents, ExplorerPlaces.Pictures]);

    /// <summary>S6.21 (E5 A): the 大圖示 thumbnails and the preview use the shell's thumbnail cache.</summary>
    internal ThumbnailCache ExplorerThumbnails() => _thumbnails ??= new ThumbnailCache(() => _services.Notes.Engine.Get(), () => _algo);

    /// <summary>S6.21 (E4 A): 用 Leaf Studio 開啟: a PDF to ①②③ (loaded as 最近 does), ④ or ⑤; a picture to ⑥ or
    /// ①; a picture or a sound to the notes' import list.</summary>
    public void OpenFromExplorer(string where, string path)
    {
        switch (where)
        {
            case CollectionKey or RepairKey or EditKey: StartFrom(where, path); break;
            case TranslateKey:
                Navigate(TranslateKey);
                _ = Translate?.OpenSources([path]);
                break;
            case ReportKey: _ = PresentFile(path); break;
            case RestoreKey:
                Navigate(RestoreKey);
                _ = Restore?.AddImages([path]);
                break;
            case NotesKey: GiveToNotes(path); break;
        }
    }

    /// <summary>S6.23 (H1, H2 A): the 專案 page on a project, with a search hit of the 檔案總管 (null: its 檔案 tab, in the
    /// folder open in the 檔案總管 when it is the project's).</summary>
    private void OpenProjectFromExplorer(Guid project, Explorer.ExplorerHit? hit)
    {
        Projects ??= NewProjects();
        Projects.ShowNext(project, hit?.Kind, hit?.ItemId ?? Guid.Empty, hit is null ? Explorer?.Folder : null);
        Navigate(ProjectsKey);
    }

    /// <summary>VW1 (C9 A): 在畫布中顯示: the 專案 page on the project's 畫布, with the card of <paramref name="path"/>.</summary>
    private void ShowInCanvas(Guid project, string path)
    {
        Projects ??= NewProjects();
        Navigate(ProjectsKey);
        _ = Projects.ShowInCanvasOf(project, path);
    }

    /// <summary>S6.29 (F4 A): a 文件筆記 of 所有筆記, in its project's editor.</summary>
    private void OpenProjectNote(Guid project, Guid note)
    {
        Projects ??= NewProjects();
        Projects.ShowNext(project, "note", note, fromNotes: true);
        Navigate(ProjectsKey);
    }

    /// <summary>S6.28 (P3 A): the project view went outside its project: the files view, there.</summary>
    private void LeaveProject(string? folder, string? select)
    {
        Navigate(ExplorerKey);
        _ = select is null ? Explorer!.Go(folder) : Explorer!.GoSelect(folder, select);
    }

    /// <summary>新增… was pressed in the files view (the 專案 page opens its commands).</summary>
    public event Action? NewProjectRequested;

    private Design.SectionStore? _sections;

    /// <summary>S6.28 (P2 A): the folded sections, of both views.</summary>
    private Design.SectionStore Sections => _sections ??= new Design.SectionStore(_services.Settings.LoadProjectsSections(), sections =>
    {
        try { _services.Settings.SaveProjectsSections(sections); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diagnostics.Record(ex, fileSystemOperation: true); }
    });

    private Explorer.GrantStore? _grants;
    private Explorer.ViewModeStore? _views;
    private Explorer.ExplorerOptionsStore? _options;

    /// <summary>S6.83h (H7 A): the view opens a 檔案總管 window at a folder.</summary>
    public Action<string>? NewExplorerWindowAt { get; set; }

    /// <summary>S6.83h (H10 A): the files are attached in Leaf Chat (its own rules: how many, how big, text read), a line goes in its box;
    /// nothing is sent. What could not be attached comes back with why.</summary>
    private async Task<IReadOnlyList<(string Path, string Problem)>> AskAiAbout(IReadOnlyList<string> files)
    {
        var problems = new List<(string, string)>();
        foreach (string f in files)
            if (await HomeChat.Attach(f) is { } problem) problems.Add((f, problem));
        if (problems.Count < files.Count) AskChat(T("explorer.ask_ai.text"));
        return problems;
    }
    private readonly Explorer.ExplorerHeld _held = new();
    private readonly Explorer.ExplorerHistory _fileHistory = new();
    private readonly Explorer.ProjectWatchers _projectWatchers = new();
    private Explorer.FileIdKeeper? _fileIds;

    /// <summary>VW0a (W1-W5 A): the projects' file IDs, followed while a project's folders are watched.</summary>
    internal Explorer.FileIdKeeper FileIds => _fileIds ??= new Explorer.FileIdKeeper(ProjectFiles, _projectWatchers);

    private Preview.PreviewService? _previews;

    /// <summary>VW0b (W9, W10 A): the 檔案總管's pictures, made in the background and kept (on disk only for project files, B1 A).</summary>
    internal Preview.PreviewService Previews => _previews ??= new Preview.PreviewService(_services.PreviewData, () => _services.Notes.Engine.Get(), () => _algo,
        new Preview.ThumbsHelper(Path.Combine(_services.TempRoot, "LeafStudio-thumbs-" + Environment.ProcessId)));

    /// <summary>The services of the files view, and (with <paramref name="project"/>) of the project view's 檔案 tab. Both
    /// share every record.</summary>
    private Explorer.ExplorerServices NewExplorerServices(Projects.ProjectsViewModel? project) => new()
    {
        DataFolder = ExplorerData,
        Places = ExplorerPlaces,
        RecycleBin = _services.RecycleBin ?? new Explorer.WindowsRecycleBin(),
        OpenInSystem = _services.OpenInSystem,
        OpenWith = OpenFromExplorer,
        OpenInEditor = p => _ = OpenOnStart(p),          // S6.83e (Q1 A)
        EditorViews = p => LeafStem.UI.Workbench.FileViewers.KindOf(p) switch
        {
            LeafStem.UI.Workbench.ViewerKind.Image or LeafStem.UI.Workbench.ViewerKind.Pdf => true,
            LeafStem.UI.Workbench.ViewerKind.Media => LeafStem.UI.Workbench.FileViewers.Playable(p),
            _ => false,
        },
        OpenFolderInEditor = p =>
        {
            Navigate(WorkbenchKey);
            if (Workbench is { } bench) _ = bench.OpenFolder(p);
        },
        Projects = ProjectFiles,
        OpenProject = project is null ? OpenProjectFromExplorer : (id, hit) => _ = project.ShowNow(id, hit?.Kind, hit?.ItemId ?? Guid.Empty),
        Clipboard = _services.FileClipboard,
        ShellNew = _services.ShellNew,
        FileIcon = OperatingSystem.IsWindows() && _services.ShellNew is not null ? global::DuplexScanPDF.Shell.UI.Explorer.ExplorerIcons.ForExtension : null,
        Quick = Quick,
        Grants = _grants ??= new Explorer.GrantStore(ExplorerData),
        Views = _views ??= new Explorer.ViewModeStore(ExplorerData),
        Options = _options ??= new Explorer.ExplorerOptionsStore(ExplorerData),          // S6.83h (H5 A): one set for every window
        History = _fileHistory,          // VW0a (W6 A): one 復原 list for every window
        Watchers = _projectWatchers,          // VW0a (W3 A)
        FileIds = FileIds,          // VW0a (W1-W5 A)
        Previews = Previews,          // VW0b (W9 A, B3 A)
        ShowInCanvas = ShowInCanvas,          // VW1 (C9 A)
        CanvasOn = () => Prefs.CanvasPreview,
        OpenInNewWindow = p => NewExplorerWindowAt?.Invoke(p),          // S6.83h (H7 A)
        OpenTerminalAt = p =>          // S6.83h (H9 A): the 工作台 with the folder, its terminal open
        {
            Navigate(WorkbenchKey);
            if (Workbench is { } bench)
            {
                _ = bench.OpenFolder(p);
                bench.ShowTerminal(true);
            }
        },
        AskAi = AskAiAbout,          // S6.83h (H10 A)
        NoteChanged = id => _ = Projects?.NoteChangedElsewhere(id),          // S6.83h check: the open note shows the new link
        Sections = Sections,
        Held = _held,
        Leave = project is null ? null : LeaveProject,
        NewProject = project is not null ? null : () =>
        {
            Navigate(ProjectsKey);
            NewProjectRequested?.Invoke();
        },
        ShowArchived = project is not null ? null : on => { if (Projects is { } p) _ = p.SetShowArchived(on); },
    };

    private Projects.ProjectsViewModel NewProjects() => new(T, _services.LeafBase, _services.TempRoot, _services.OpenInSystem)
    {
        CreateWorker = _services.LocalWorker,
        Opened = (kind, project, item) => Quick.NoteItem(kind, project, item),
        MoreTools = ShellServices.PageTools,
        BackToNotes = () => Navigate(NotesKey),
        Decided = () => Chat.PersonDecided(),
        AiProgramName = id => Ai?.Pairings.FirstOrDefault(p => p.Id == id)?.Name,
        Chat = Chat,
        Sections = Sections,
        CreateFiles = p => new Explorer.ExplorerViewModel(T, NewExplorerServices(p)),
        CanvasWatchers = _projectWatchers,          // VW1 (spec 3)
        CanvasFileIds = FileIds,
        DeleteLog = Path.Combine(ExplorerData, "operations.jsonl"),
    };

    /// <summary>S4.13a: the shell's records (null = none; see <see cref="ShellServices.Records"/>).</summary>
    public Records.AppRecords? Records => _services.Records;
    /// <summary>S4.13a: raised (UI thread) with the reason when a record made the support prompt due (spec 2.8).</summary>
    public event Action<string>? SupportPromptRequested;
    internal void RaiseSupportPrompt(string reason) => SupportPromptRequested?.Invoke(reason);

    /// <summary>S4.13a: opens a file or folder with Windows' default program (<see cref="ShellServices.OpenInSystem"/>).</summary>
    internal Action<string> OpenInSystem => _services.OpenInSystem;
    /// <summary>V1.0.0 (D2 A): opens a web page in the system browser (<see cref="ShellServices.OpenWebPage"/>).</summary>
    internal Func<string, bool> OpenWebPage => _services.OpenWebPage;

    /// <summary>S4.13a spec 2.7: the engine's status code for the diagnostics (null = OK); only a code, never a message
    /// that could hold a path.</summary>
    internal string? EngineCode()
    {
        string? code;
        try { code = _services.EngineStatus(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { code = "ENGINE_PROBLEM"; }
        return code is null ? null : Codes.IsMatch(code) ? code : "ENGINE_PROBLEM";
    }

    /// <summary>S4.13a spec 2.7: the Python service's state as a code (null = running).</summary>
    internal string? AlgoCode() => null;

    private static readonly System.Text.RegularExpressions.Regex Codes = new("^[A-Z0-9_]{1,64}$");

    /// <summary>S4.13a spec 2.2: the modes call this (through the callback the shell gives them) when sources were
    /// loaded or an export finished; records it and raises <see cref="SupportPromptRequested"/> when due. Nothing
    /// happens without <see cref="Records"/>. Contract by Claude; the body is the implementing branch's.</summary>
    public void Record(Records.ActivityRecord record)
    {
        // S6.21 (E3 A): a loaded or exported file is one of 快速存取's 最近使用的檔案
        if (record.Path.Length > 0 && Path.IsPathFullyQualified(record.Path) && File.Exists(record.Path)) Quick.NoteFile(record.Path);
        if (_services.Records is not { } records) return;
        if (records.Record(record) is { } reason) RaiseSupportPrompt(reason);
    }

    /// <summary>S4.13a: 最近 開啟 and 歷史 用它重新開始: opens <paramref name="mode"/> ("collection", "repair" or "edit")
    /// with <paramref name="path"/> filled in and loaded, as the Tk version's enter_mode + input_path_var + _commit_input.
    /// Contract by Claude; the body is the implementing branch's.</summary>
    public void StartFrom(string mode, string path)
    {
        if (mode is not (CollectionKey or RepairKey or EditKey) || string.IsNullOrWhiteSpace(path)) return;
        Navigate(mode);
        if (Collection is not { } c) return;
        _ = Directory.Exists(path) ? c.SetFolder(path) : c.OpenFile(path);
    }

    /// <summary>S4.13a: 最近 報告: opens ⑤ with <paramref name="path"/> (the preview gate runs as usual). Contract by
    /// Claude; the body is the implementing branch's.</summary>
    public Task<bool> PresentFile(string path)
    {
        Navigate(ReportKey);
        return Report is { } r ? r.OpenSources([path]) : Task.FromResult(false);
    }

    /// <summary>S4.13b (spec 2.4, D177 A): 最近 → 交給筆記: opens 筆記 with the notes centre's import list and
    /// <paramref name="path"/> pre-selected (AllNotesViewModel.OpenImport(preselect)). Contract by Claude; the body is
    /// the implementer's.</summary>
    public void GiveToNotes(string path)
    {
        Navigate(NotesKey);
        // S6.30: the import list would close a note that is not saved or is being recorded
        if (Notes?.HoldsOpen() == true) Notice?.Invoke(T("search.held"));
        else Notes?.OpenImport(path);
    }

    // ------------------------------------------------------------------ S6.30: 搜尋全部 and 最近

    /// <summary>S6.63: what the person can do on every page; the window fills it. No chat, tool or bridge code may use it: it can also save files.</summary>
    internal Design.LeafActions Actions { get; } = new();

    /// <summary>A short notice for the bottom of the window.</summary>
    public event Action<string>? Notice;

    private Search.SearchViewModel? _search;
    private Projects.ProjectNotes? _projectNotes;

    private Explorer.ExplorerProjects ProjectFiles => _explorerProjects ??= new Explorer.ExplorerProjects(_services.LeafBase, _services.TempRoot);
    private Projects.ProjectNotes DocumentNotes => _projectNotes ??= new Projects.ProjectNotes(ProjectFiles, T, OpenProjectNote);

    /// <summary>搜尋全部 (G1 A), made when it is first needed. It also reads 最近 for the home page.</summary>
    public Search.SearchViewModel Search => _search ??= new Search.SearchViewModel(new Search.GlobalSearch(ProjectFiles, DocumentNotes,
        new HandwrittenSearch(_services.Notes), _services.Notes, Quick, _services.Records?.History)
        { Texts = Texts }, OpenFound) { InCanvas = SearchInCanvas };

    /// <summary>VW2a (D5 A): Ctrl+Enter in 搜尋全部: a file in a project folder on that project's 畫布 (only with 實驗功能 on).</summary>
    private bool SearchInCanvas(global::DuplexScanPDF.Shell.UI.Search.FoundItem item)
    {
        if (!Prefs.CanvasPreview || item.Path is not { Length: > 0 } path
            || item.Kind is not (global::DuplexScanPDF.Shell.UI.Search.FoundKind.File or global::DuplexScanPDF.Shell.UI.Search.FoundKind.Source or global::DuplexScanPDF.Shell.UI.Search.FoundKind.Artifact)) return false;
        Guid? project = item.Project != Guid.Empty ? item.Project : ProjectFiles.ProjectOf(path)?.Id;
        if (project is not { } id) return false;
        ShowInCanvas(id, path);
        return true;
    }

    private Search.ContentReader? _texts;
    private bool? _searchText;

    /// <summary>S6.33 (F2, F3 A): reads the text inside the projects' files for 搜尋全部, with an engine of its own so that the
    /// pages never wait for it. Null without a Leaf folder.</summary>
    internal Search.ContentReader? Texts => _texts ??= _services.LeafBase is not { } leaf ? null : new Search.ContentReader(leaf, ProjectFiles.Service,
        _services.SearchEngine ?? (() => _services.Notes.Engine.InstalledFiles is { } f ? new DspEngineWorker(f.Worker, f.Lock, Path.Combine(leaf, "engine-ws")) : null),
        () => SearchText);

    /// <summary>S6.33 (F3 A): the settings page's 搜尋檔案內容.</summary>
    public bool SearchText => _searchText ??= _services.Settings.LoadSearchText();

    /// <summary>Off: the reading stops and what was kept is deleted.</summary>
    public async Task SetSearchText(bool on)
    {
        if (on == SearchText) return;
        _searchText = on;
        _services.Settings.SaveSearchText(on);
        if (!on && Texts is { } texts && !await Task.Run(texts.TurnOff)) Notice?.Invoke(T("settings.search.kept"));
    }

    /// <summary>G4 A: goes to where it is. A file is selected in its folder, not opened.</summary>
    public void OpenFound(Search.FoundItem item)
    {
        switch (item.Kind)
        {
            case global::DuplexScanPDF.Shell.UI.Search.FoundKind.Handwritten: _ = OpenHandwritten(item.Path!); break;
            case global::DuplexScanPDF.Shell.UI.Search.FoundKind.File: ShowFile(item.Path!); break;
            case global::DuplexScanPDF.Shell.UI.Search.FoundKind.Command: Actions.Run(item.Command!); break;
            case var kind:
                string? what = kind switch
                {
                    global::DuplexScanPDF.Shell.UI.Search.FoundKind.Project => null,
                    global::DuplexScanPDF.Shell.UI.Search.FoundKind.Document => "note",
                    global::DuplexScanPDF.Shell.UI.Search.FoundKind.Source => "source",
                    _ => "artifact",
                };
                ShowProjectItem(item.Project, what, item.Item);
                break;
        }
    }

    /// <summary>The 專案 page on a project (null: no item), or on a "note", "artifact" or "source" in it.</summary>
    internal void ShowProjectItem(Guid project, string? kind, Guid item, Guid? proposal = null)
    {
        Projects ??= NewProjects();
        if (CurrentKey == ProjectsKey) _ = Projects.ShowNow(project, kind, item, proposal);
        else
        {
            Projects.ShowNext(project, kind, item, proposal: proposal);
            Navigate(ProjectsKey);
        }
    }

    /// <summary>S6.36 (K5 A): the 專案 page's database and local worker, without going to the page.</summary>
    internal Task<leafcore::Leaf.Workspace.WorkspaceService?> OpenProjects() => (Projects ??= NewProjects()).EnsureOpen();

    internal void Say(string text) => Notice?.Invoke(text);

    private Chat.ChatBridge? _chat;

    /// <summary>S6.34 (H1 A): the bridge to Leaf Chat (off until the person turns it on).</summary>
    public Chat.ChatBridge Chat => _chat ??= new Chat.ChatBridge(this, _services);

    /// <summary>S6.82: 設定 → AI 程式; the view makes it (it knows the windows), null until then and in builders.</summary>
    internal AiPrograms.AiPrograms? Ai
    {
        get => _ai;
        set
        {
            _ai = value;
            _aiFiles.Source = value;          // S6.83b: the 工作台 windows see its changes of files
        }
    }

    private AiPrograms.AiPrograms? _ai;
    private readonly AiFilesRelay _aiFiles = new();

    /// <summary>S6.83b: the AI programs' changes of files for every 工作台 window, also those made before <see cref="Ai"/> is.</summary>
    private sealed class AiFilesRelay : LeafStem.UI.Workbench.IAiProposals
    {
        private AiPrograms.AiPrograms? _source;
        public event Action? Changed;

        public AiPrograms.AiPrograms? Source
        {
            get => _source;
            set
            {
                if (_source?.Files is { } old) old.Changed -= Tell;
                _source = value;
                if (value?.Files is { } now) now.Changed += Tell;
                Tell();
            }
        }

        private void Tell() => Changed?.Invoke();

        public IReadOnlyList<LeafStem.UI.Workbench.AiProposal> Waiting(string root) =>
            [.. (_source?.Files?.Waiting(root) ?? []).Select(p => new LeafStem.UI.Workbench.AiProposal(p.Id, p.Program, p.Path, p.BaseStamp, p.Why, p.Made))];

        public string? Text(Guid id) => _source?.Files?.Text(id);
        public bool Accepted(Guid id) => _source?.DecideFile(id, leafcore::Leaf.Bridge.AiProposalState.Accepted, null) == true;
        public bool Refused(Guid id) => _source?.DecideFile(id, leafcore::Leaf.Bridge.AiProposalState.Refused, null) == true;
        public void Void(Guid id, string why) => _source?.DecideFile(id, leafcore::Leaf.Bridge.AiProposalState.Void, why);
        public void Written(Guid id, string stamp) => _source?.Files?.SetWritten(id, stamp);          // S6.LH5
    }

    private HomeChat.HomeChatViewModel? _homeChat;
    /// <summary>S6.42 (Z1 A): Leaf Chat on the home page; made the first time it is shown.</summary>
    /// <summary>S6.66: ends a voice conversation, if there is one (nothing is made for it).</summary>
    public void EndTalk() => _homeChat?.StopTalk();

    public HomeChat.HomeChatViewModel HomeChat
    {
        get
        {
            if (_homeChat is not null) return _homeChat;
            _homeChat = new HomeChat.HomeChatViewModel(
                () => _services.ChatRuntime?.Invoke(_services.ChatData), _services.ChatData is { } data ? new HomeChat.ChatHistory(data) : null, _services.ChatData)
            {
                ModelsFolder = _services.ChatModels ?? DuplexScanPDF.Shell.UI.HomeChat.LlamaRuntime.LocateModels(),
                Tools = new Chat.ChatBridgeTools(this),
                Workbench = new Chat.ShellChatWorkbench(this),          // S6.LH5
                Words = T,
            };
            // S6.72 (K2 A): from the start LeafStem's programs follow 允許執行命令和 MCP 伺服器
            _homeChat.Changed += _ => SyncRun();
            SyncRun();
            // ACCOUNT_MENU A7 (user: 「聊天筆記也自動」): a conversation written here syncs a few seconds later, when sync is on
            _homeChat.SavedHere += () => Sync?.AfterChange();
            return _homeChat;
        }
    }

    /// <summary>最近 → 開啟 on the home page: a PDF in ③ as before, another file with Windows' program for it; a program is
    /// not run but shown in its folder.</summary>
    public void OpenRecentFile(string path)
    {
        if (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) StartFrom(EditKey, path);
        else if (global::DuplexScanPDF.Shell.UI.Explorer.ExplorerKinds.IsProgram(path)) ShowFile(path);
        else
        {
            try
            {
                OpenInSystem(path);
                Quick.NoteFile(path);
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { Notice?.Invoke(T("explorer.error.open")); }
        }
    }

    private async Task OpenHandwritten(string path)
    {
        Navigate(NotesKey);
        var done = await Notes!.OpenPathAsync(path);
        if (_disposed || CurrentKey != NotesKey) return;
        if (done == NoteOpening.Held) Notice?.Invoke(T("search.held"));
        // a note that is in none of the notes folders
        else if (done == NoteOpening.Missing) ShowFile(path);
    }

    private void ShowFile(string path)
    {
        Navigate(ExplorerKey);
        // nothing left over from before may hide it
        Explorer!.SetFilter(global::DuplexScanPDF.Shell.UI.Explorer.ExplorerFilter.All);
        Explorer.SetSearch("");
        _ = global::DuplexScanPDF.Shell.UI.Explorer.ExplorerPaths.Local(path) is { } local && File.Exists(local)
            ? Explorer.GoSelect(Path.GetDirectoryName(local), local) : Explorer.Go(path);
    }

    /// <summary>S4.13b (spec 2.4, D178 B): <c>--present &lt;handoff.json&gt;</c> from test_notes. Validates the request
    /// with NotesHandoff.ValidateRequest(from_test_notes, request, {"present_pdf"}, {max_pdf_bytes: 1 GiB}); a valid one
    /// opens ⑤ with the PDF (PresentFile; the preview gate runs as usual) and writes SUCCESS (or REJECTED / FAILED when
    /// ⑤ refuses it); an invalid one writes its status and code and opens nothing. Like _present_handoff, no result is
    /// written when the request could not be identified or the code is E_REPLAY. Never runs anything named in the
    /// file. Returns the result code ("OK", an E_ code). Contract by Claude; the body is the implementer's.</summary>
    public async Task<string> PresentHandoff(string requestPath)
    {
        if (_services.TkDataDir is not { } data) return "E_NOT_FOUND";
        await _presentHandoffs.WaitAsync();
        try
        {
            string inbox = NotesHandoff.FromDir(data);
            var check = await Task.Run(() => NotesHandoff.ValidateRequest(inbox, requestPath, new HashSet<string> { "present_pdf" },
                new Dictionary<string, long> { ["max_pdf_bytes"] = NotesBridge.MaxPdfBytes },
                DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds())));
            if (check.Code == "E_REPLAY" || check is { Code: "E_PATH" or "E_REPARSE", Request: null }) return check.Code;

            string id = TkJson.String(check.Request?["handoff_id"]);
            if (id.Length == 0 && check.Code == "E_SCHEMA")
            {
                string name = Path.GetFileName(requestPath);
                if (name.EndsWith(".handoff.json", StringComparison.Ordinal)) id = name[..^".handoff.json".Length];
            }
            if (!NotesHandoff.IsId(id)) return check.Code;
            if (check.Code == "OK")
            {
                string pdf = Path.Combine(inbox, TkJson.String(check.Request?["file"]?["name"]));
                if (!await PresentFile(pdf)) check = check with { Status = "FAILED", Code = "E_PDF_INVALID" };
            }
            else if (check.Code == "E_HASH_MISMATCH") check = check with { Status = "REJECTED" };
            try
            {
                await Task.Run(() => NotesHandoff.WriteJsonAtomic(NotesHandoff.ResultPath(inbox, id),
                    NotesHandoff.MakeResult(id, check.Status, check.Code, check.Detail, Version, DateTimeOffset.UtcNow)));
            }
            catch (IOException) when (File.Exists(NotesHandoff.ResultPath(inbox, id))) { return "E_REPLAY"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "E_INTERNAL"; }
            return check.Code;
        }
        finally { _presentHandoffs.Release(); }
    }

    /// <summary>S4.13b: 文件資訊 for ①②③ and ⑤ (one cache per shell; made with the shared engine).</summary>
    public DuplexScanPDF.Collection.DocInfoCache DocInfo { get; }

    /// <summary>S4.13b (spec 2.2): the components card's checks.</summary>
    public Components.ComponentCenter Components { get; }

    internal ShellServices Services => _services;

    /// <summary>S6.20 (R5 A): the notice about the first-run copy (null: nothing was copied and nothing failed). A failed
    /// copy says why and that this run uses the old folders; a done copy names the new folder.</summary>
    public string? MigrationMessage => MigrationText(_services.Migration, T);

    internal static string? MigrationText(IReadOnlyList<FolderMigration> done, Func<string, string> t)
    {
        var failed = done.Where(m => m.Outcome == "failed").ToList();
        if (failed.Count > 0)
            return string.Format(t("migration.failed"), string.Join("; ", failed.Select(m => m.Target + ": " + m.Error)));
        var copied = done.Where(m => m.Outcome == "copied").ToList();
        return copied.Count > 0 ? string.Format(t("migration.copied"), string.Join(", ", copied.Select(m => m.Target))) : null;
    }
    internal event Action? ComponentsRequested;

    internal void ShowComponents()
    {
        Navigate(SettingsKey);
        ComponentsRequested?.Invoke();
    }

    internal void OpenDocumentTool(string tool, string path)
    {
        Navigate(EditKey);
        Edit?.PdfTools?.RequestOpen(tool, path);
    }

    internal void ShowReportDocumentTool(Window owner, string tool, string path)
    {
        EnsureWorkspaces(EditKey);
        if (Edit?.PdfTools is not { } tools) return;
        var panel = new Edit.PdfToolsPanel(tools, T);
        panel.Frame.AnimationsEnabled = () => Prefs.AnimationsEnabled;
        var window = new Window
        {
            Title = T("pdftools.title." + tool), Width = 580, Height = 620, MinWidth = 580, MinHeight = 420,
            Content = panel, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            RequestedThemeVariant = owner.ActualThemeVariant,
        };
        panel.PropertyChanged += (_, e) =>
        {
            if (e.Property == Avalonia.Visual.IsVisibleProperty && !panel.IsVisible) window.Close();
        };
        window.KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape) return;
            e.Handled = true;
            window.Close();
        };
        _ = window.ShowDialog(owner);
        _ = panel.Open(tool, path);
    }

    private string? _engineCode;
    internal string? DocumentEngineProblem
    {
        get
        {
            var host = _services.Notes.Engine;
            if (host.HasEngine) return null;
            return host.Problem ?? _engineCode ?? (host.InstalledFiles is null ? "ENGINE_NOT_FOUND" : null);
        }
    }

    internal HandoffPdf ReadHandoffPdf(string path)
    {
        var host = _services.Notes.Engine;
        var engine = host.Get() ?? throw new NotesHandoffException("ENGINE_UNAVAILABLE", host.Problem ?? "");
        try
        {
            var facts = engine.Inspect(path);
            return new(facts.NeedsPassword, facts.Pages, facts.PageSizes.Select(p => (p.Width, p.Height)).ToArray());
        }
        catch (EngineException ex) when (ex.Code.StartsWith("ENGINE_", StringComparison.Ordinal) || ex.Code.StartsWith("WORKER_", StringComparison.Ordinal)
            || ex.Code.StartsWith("IPC_", StringComparison.Ordinal))
        {
            throw new NotesHandoffException("ENGINE_UNAVAILABLE", ex.Code);
        }
    }

    private static string? FindOnPath(string program) => (Environment.GetEnvironmentVariable("PATH") ?? "")
        .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Select(p => Path.Combine(p.Trim('"'), OperatingSystem.IsWindows() ? program + ".exe" : program)).FirstOrDefault(File.Exists);

    private static string? FindGlyphBank()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string file = Path.Combine(dir.FullName, "glyphsense_data", "author_templates_gs01.json");
            if (File.Exists(file)) return file;
            if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md"))) break;
        }
        return null;
    }

    private static IReadOnlyList<string> GoogleClientPaths(string root)
    {
        const string name = "google_oauth_client.json";
        var paths = new List<string>();
        if (Environment.GetEnvironmentVariable("DSP_GOOGLE_CLIENT")?.Trim() is { Length: > 0 } client) paths.Add(client);
        paths.Add(Path.Combine(root, name));
        paths.Add(Path.Combine(AppContext.BaseDirectory, name));
        paths.Add(Path.Combine(AppContext.BaseDirectory, "assets", name));
        return paths;
    }

    /// <summary>S4.2: thumbnails shared by ① and ② (memory only), made the first time either page is opened.</summary>
    public ThumbnailCache? ThumbnailCacheOrNull => Thumbnails;
    public ThumbnailCache Thumbnails { get => _thumbnails!; private set => _thumbnails = value; }
    private ThumbnailCache? _thumbnails;
    public int NotesCreated { get; private set; }
    public AlgoHost? Algo => _algo;
    public double? LastPingMs { get; private set; }
    /// <summary>Raised when the language changes, so the view rebuilds its texts (the notes page is kept).</summary>
    public event Action? LanguageChanged;
    public event Action<double?>? AlgoChecked;

    public string T(string key) => ShellText.Get(_language, key);

    private List<NavItem> BuildNav()
    {
        var items = new List<NavItem> { new(Home, T("nav.home"), "⌂", null) };
        items.AddRange(ModeCatalog.All.Select(m => new NavItem(m.Id, m.TitleFor(_language), m.Symbol, m)));
        items.Add(new(NotesKey, T("nav.notes"), "▦", null));
        // S6.21 (E1 A): 檔案總管 next to the notes
        items.Add(new(ExplorerKey, T("nav.explorer"), "◫", null));
        items.Add(new(WorkbenchKey, T("nav.workbench"), "‹›", null));   // S6.61
        // S6.9 (W1 A; the user chose its place after the notes, 2026-11-30)
        items.Add(new(ProjectsKey, T("nav.projects"), "▤", null));
        // S4.13a (D169 A): between the notes and the settings
        items.Add(new(HistoryKey, T("nav.history"), "◷", null));
        items.Add(new(HelpKey, T("nav.help"), "?", null));
        items.Add(new(SettingsKey, T("nav.settings"), "⚙", null));
        return items;
    }

    /// <summary>Shows a page; <see cref="WorkspaceKey"/> is the workspace page used last. S6.69 (spec 2.4, K4 A): the page left is one 上一頁
    /// goes back to.</summary>
    public void Navigate(string key)
    {
        string from = CurrentKey;
        Show(key);
        if (CurrentKey == from || _moving) return;
        _back.Add(from);
        if (_back.Count > MaxHistory) _back.RemoveAt(0);
        _forward.Clear();
        Raise(nameof(CanGoBack));
        Raise(nameof(CanGoForward));
    }

    /// <summary>S6.69 (K4 A): how many pages 上一頁 remembers (in memory only; gone when Leaf Studio closes).</summary>
    public const int MaxHistory = 50;

    private readonly List<string> _back = [], _forward = [];
    private bool _moving;

    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;

    /// <summary>上一頁: the page shown before this one (one that cannot be shown now is passed over).</summary>
    public void GoBack() => Move(_back, _forward);

    /// <summary>下一頁: the page 上一頁 left.</summary>
    public void GoForward() => Move(_forward, _back);

    private void Move(List<string> from, List<string> to)
    {
        string here = CurrentKey;
        _moving = true;
        try
        {
            while (from.Count > 0 && CurrentKey == here)
            {
                string key = from[^1];
                from.RemoveAt(from.Count - 1);
                Show(key);
            }
        }
        finally { _moving = false; }
        if (CurrentKey != here)
        {
            to.Add(here);
            if (to.Count > MaxHistory) to.RemoveAt(0);
        }
        Raise(nameof(CanGoBack));
        Raise(nameof(CanGoForward));
    }

    /// <summary>S6.83j J8: the graph's 在新視窗開啟 (the view opens the window).</summary>
    public Action<DuplexScanPDF.Notes.Index.NoteIndexEntry>? NoteWindowRequested { get; set; }

    private void Show(string key)
    {
        if (key == WorkspaceKey) key = WorkspacePage;
        if (Nav.All(n => n.Key != key)) return;
        if (key == NotesKey && Notes is null)
        {
            var (view, vm) = _services.CreateNotes(_services.Notes);
            // S4.10 R5: the notes screens use the shell's interface preferences (animations, text labels)
            if (view is DuplexScanPDF.Notes.UI.Views.MainView main) main.Prefs = Prefs;
            NotesView = view;
            Notes = vm;
            vm.OpenInNewWindow = entry => NoteWindowRequested?.Invoke(entry);          // S6.83j J8
            vm.OpenInWorkbench = path => OpenOnStart(path);          // LN2 (E1 A): 在工作台打開
            // S6.29 (F1 A): the projects' 文件筆記 are in the same list
            vm.ProjectNotes = DocumentNotes;
            // S6.30 (G5 A): an opened note or board is one of 最近
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AllNotesViewModel.Detail) && vm.Detail is { } open) Quick.NoteFile(open.Entry.Path);
            };
            vm.CanvasOpened += board => Quick.NoteFile(board.Path);
            // ACCOUNT_MENU A7 (user: 「聊天筆記也自動」): a note saved, made or restored here syncs a few seconds later, when sync is on
            vm.SaveFinished += r => { if (r.Written > 0) Sync?.AfterChange(); };
            vm.NoteCreated += _ => Sync?.AfterChange();
            vm.RestoreFinished += _ => Sync?.AfterChange();
            NotesCreated++;
        }
        if (key == TranslateKey) EnsureTranslate();
        if (key == ReportKey && Report is null)
        {
            var services = new ReportServices
            {
                Text = T,
                Engine = () => _services.Notes.Engine.Get(),
                EngineProblem = () => _services.Notes.Engine.Problem,
                CollectionPages = () => Collection is { Pages.Count: > 0 } c ? c.Pages.ToList() : null,
                IsEnglish = () => ShellText.EnglishBase(Language),
                ImageAlgo = () => _algo,
            };
            Report = new ReportViewModel(_services.Report?.Invoke(services) ?? services);
        }
        if (key == ProjectsKey)
            Projects ??= NewProjects();
        if (key == ExplorerKey)
        {
            Explorer ??= new Explorer.ExplorerViewModel(T, NewExplorerServices(null));
            if (Projects is { TreeRead: true } p) _explorerProjects!.ShowArchived = p.ShowArchived;
        }
        if (TabOf(key) == ExplorerKey) _filesView = key;
        if (key == WorkbenchKey) Workbench ??= NewWorkbench();
        if (key == HistoryKey)
            History ??= new Records.HistoryViewModel(_services.Records, T, _services.OpenInSystem);
        if (key == RestoreKey)
        {
            Restore ??= new RestoreViewModel(T, () => _services.Notes.Engine.Get(), () => _services.Notes.Engine.Problem,
                _services.Camera?.Invoke() ?? RestoreViewModel.SystemCamera(),
                _services.RestoreCameraTempRoot ?? Path.Combine(_services.TempRoot, "DuplexScanPDF-restore"))
            { BackgroundService = _services.RestoreBackground };
            // S4.8b spec 2.2: ⑥ reaches OCR only through this contract (the Tesseract path stays inside the shell)
            Restore.Ocr ??= new ShellRestoreOcr(() => _algo, () => _services.Settings.LoadOcrPreset(),
                Components.TesseractPath, Components.OcrLanguages);
        }
        EnsureWorkspaces(key);
        if (key == SettingsKey) SettingsMessage = "";
        RememberWorkspacePage(key);
        if (CurrentKey != Home) _lastPage = CurrentKey;
        // S6.83l (K12 A): leaving the notes centre leaves its new note too (saved if something was typed)
        if (CurrentKey == NotesKey && key != NotesKey && Notes is { IsDraftOpen: true } notes) _ = LeaveDraftAsync(notes);
        CurrentKey = key;
        Raise(nameof(CurrentItem));
    }

    /// <summary>S6.83l (K12 A): a new note that could not be saved is shown again, with the reason.</summary>
    private async Task LeaveDraftAsync(AllNotesViewModel notes)
    {
        if (!await notes.LeaveDraftAsync()) Navigate(NotesKey);
    }

    /// <summary>S6.83l (K10 A): Ctrl+Shift+M and 指令: the notes centre with a blank note.</summary>
    public void StartNewNote()
    {
        Navigate(NotesKey);
        Notes?.StartDraft();
    }

    private string? _lastPage;

    /// <summary>S6.43 (spec 4.5): the page used before the home page, for 附加目前頁面: an open note's title and text (Markdown), or
    /// only the page's name. Null when there was none.</summary>
    public HomeChat.ChatAttachment? PageAttachment()
    {
        string? key = CurrentKey != Home ? CurrentKey : _lastPage;
        if (key is null || Nav.FirstOrDefault(n => n.Key == key) is not { } item) return null;
        if (key == ProjectsKey && Projects is { Tab: 2, OpenNote: { } note })
            return new HomeChat.ChatAttachment(note.Title.Length > 0 ? note.Title : item.Label, "note", leafcore::Leaf.Bridge.BridgeStore.Markdown(note.Document));
        return new HomeChat.ChatAttachment(item.Label, "page", "");
    }

    /// <summary>④'s view-model, made the first time (S6.41: also for Leaf Chat, before the page is shown).</summary>
    internal TranslateViewModel EnsureTranslate()
    {
        if (Translate is not null) return Translate;
        var services = new TranslateServices
        {
            Text = T,
            DataDirectory = _services.Settings.DataDirectory,
            Engine = () => _services.Notes.Engine.Get(),
            EngineProblem = () => _services.Notes.Engine.Problem,
            Ocr = png => _algo is { } a ? new AlgoOps(a).Ocr(png) : throw new InvalidOperationException("ALGO_NOT_RUNNING"),
            ImageAlgo = () => _algo,
            CollectionPages = () => Collection is { Pages.Count: > 0 } c ? c.Pages.ToList() : null,
            IsEnglish = () => ShellText.EnglishBase(Language),
        };
        Translate = new TranslateViewModel(_services.Translate?.Invoke(services) ?? services);
        // S4.13a spec 2.2: every export but the work file; the prompt only after the two PDFs
        Translate.ExportDone = (kind, path, pages, sources) =>
        {
            if (kind != TranslateOutput.Work)
                Record(new Records.ActivityRecord("translate", path, pages, sources, TranslateKey, kind is TranslateOutput.Pdf or TranslateOutput.Mirror));
        };
        return Translate;
    }

    private void EnsureWorkspaces(string key)
    {
        if (key is CollectionKey or RepairKey or EditKey)
        {
            Collection ??= new CollectionViewModel(T, () => _services.Notes.Engine.Get(), () => _services.Notes.Engine.Problem,
                () => _algo, Path.Combine(_services.Settings.DataDirectory, "collection.json"))
            {
                IsEnglish = () => ShellText.EnglishBase(Language),
            };
            // S4.3c2 (C-D4 A): ① "簽署這個檔…" goes to ③ and opens the signing panel on the exported file
            Collection.OpenSign = SignFile;
            Collection.OcrLanguages ??= () => OcrSettings.Find(_services.Settings.LoadOcrPreset())!.Languages!;
            // S4.8b2 (D251 A): background-repair patches live in a new folder under the temp folder for this session
            Collection.Patches ??= new DuplexScanPDF.Collection.PatchStore(
                DuplexScanPDF.Notes.OwnedTempFolders.NewPath(Path.Combine(_services.TempRoot, "DuplexScanPDF-patches")));
            Collection.MissingOcrPacks ??= languages => (_algo?.ActiveTesseractPath ?? Components.TesseractPath()) is { } exe
                ? OcrSettings.MissingLanguages(languages, Components.OcrLanguages(exe)) : [];
            // S4.13a spec 2.2: ①②③ loads and exports, with the page shown at that moment as the mode
            Collection.Activity ??= (kind, path, pages, sources, mode) => Record(new Records.ActivityRecord(kind, path, pages, sources, mode.Length > 0 ? mode : CurrentKey));
            Collection.ActivityMode ??= () => CurrentKey;
            _thumbnails ??= new ThumbnailCache(() => _services.Notes.Engine.Get(), () => _algo);
        }
        if (key is RepairKey or EditKey)
            Repair ??= new RepairViewModel(Collection!, T, () => _services.Notes.Engine.Get(), () => _services.Notes.Engine.Problem,
                () => _algo, Path.Combine(_services.Settings.DataDirectory, "repair.json"));
        if (key == EditKey && Edit is null)
        {
            Edit = new Edit.EditViewModel(Collection!, Repair!, T);
            // S4.3b: ③'s PDF tools (engine WM commands on the original PDF)
            Edit.PdfTools = new Edit.PdfToolsViewModel(Edit, T, () => Language, () => _services.Notes.Engine.Get(), () => _services.Notes.Engine.Problem)
            {
                // with its own data folder (DSP_SHELL_DATA: a test kit) the PDF tools' reports stay there too; otherwise
                // %APPDATA%\DuplexScanPDF\wm_reports as the Tk version
                ReportFolder = Environment.GetEnvironmentVariable("DSP_SHELL_DATA") is { Length: > 0 } d && Path.IsPathFullyQualified(d)
                    ? Path.Combine(d, "wm_reports") : null,
                // S4.3c2: the trusted roots likewise (%APPDATA%\DuplexScanPDF\trust, shared with the Tk version)
                TrustFolder = Environment.GetEnvironmentVariable("DSP_SHELL_DATA") is { Length: > 0 } t && Path.IsPathFullyQualified(t)
                    ? Path.Combine(t, "trust") : null,
            };
            // S4.14b: recognition (the first service, the OCR preset of S4.13b, the handwriting service of D192)
            Edit.RecognitionAlgo = () => _algo;
            Edit.OcrPreset = () => _services.Settings.LoadOcrPreset();
            // S4.8b2: ③'s page OCR uses ⑥'s contract and the one global preset (D194 A)
            Edit.PageOcr ??= new ShellRestoreOcr(() => _algo, () => _services.Settings.LoadOcrPreset(),
                Components.TesseractPath, Components.OcrLanguages);
            Edit.HandwritingService = HandwritingService;
        }
    }

    /// <summary>S4.3c2: shows ③ with its signing panel on <paramref name="pdf"/> (① "簽署這個檔…").</summary>
    public void SignFile(string pdf)
    {
        Navigate(EditKey);
        Edit?.PdfTools?.RequestOpen(global::DuplexScanPDF.Shell.UI.Edit.PdfToolsViewModel.Sign, pdf);
    }

    public void SetLanguage(string choice)
    {
        if (ShellText.NormalizeChoice(choice) is not { } known) return;
        choice = known;   // S6.58: "en" is English
        try
        {
            _services.Settings.SaveLanguageChoice(choice);
            _choice = choice;
            Language = ShellText.Resolve(choice);
            ShellText.Active = Language;
            global::DuplexScanPDF.Shell.UI.Design.UiFonts.Current = Language;
            Prefs.Language = Language;   // S4.10 R6: the notes centre re-labels in place
            Nav = BuildNav();
            Raise(nameof(Nav));
            Raise(nameof(LanguageChoice));
            Raise(nameof(CurrentItem));
            RefreshAlgoText();
            LanguageChanged?.Invoke();
            SettingsMessage = T("settings.language.saved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Record(ex, fileSystemOperation: true);
            SettingsMessage = T("error.write");
        }
    }

    public void SetSplash(bool on)
    {
        try
        {
            _services.Settings.SaveSplash(on);
            _splash = on;
            Raise(nameof(SplashEnabled));
            SettingsMessage = T("settings.language.saved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Record(ex, fileSystemOperation: true);
            SettingsMessage = T("error.write");
        }
    }

    internal void SplashEnded(double ms) => SplashShownMs = ms;

    // ------------------------------------------------------------------ background: engine status, algorithm service
    internal Task CleanTempFolders() => Task.Run(() =>
    {
        DuplexScanPDF.Notes.OwnedTempFolders.Clean(
            _services.RestoreCameraTempRoot ?? Path.Combine(_services.TempRoot, "DuplexScanPDF-restore"));
        DuplexScanPDF.Notes.OwnedTempFolders.Clean(Path.Combine(_services.TempRoot, "DuplexScanPDF-patches"));
        DuplexScanPDF.Notes.OwnedTempFolders.Clean(Path.Combine(_services.Notes.DataDirectory, "tmp"), "pdf-export-");
    });

    /// <summary>After <see cref="ShellServices.AlgoStartDelay"/>, off the UI thread: check the engine files, locate and
    /// start the algorithm service, ping it once. Results come back on the UI thread.</summary>
    public void StartBackground()
    {
        Chat.Startup();
        Ai?.Startup();          // S6.82
        if (_services.AlgoStartDelay is not { } delay || _algoCancel is not null) return;
        _algoCancel = new CancellationTokenSource();
        var token = _algoCancel.Token;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(delay, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            string? engine = EngineCode();
            Post(() =>
            {
                _engineCode = engine;
                EngineStatus = engine is null ? T("about.engine.ok") : engine == "ENGINE_NOT_FOUND" ? T("about.engine.missing") : T("about.engine.bad") + engine;
            });
            if (token.IsCancellationRequested) return;
            if (_disposed) return;
            Post(() => { RefreshAlgoText(); AlgoChecked?.Invoke(null); });
        }, token);
    }

    // ------------------------------------------------------------------ S4.14b: the handwriting service (D192)
    private AlgoHost? _handwriting;
    private Task<HandwritingOps>? _handwritingStart;

    /// <summary>The second background service (profile "handwriting", 1.5 GiB, one process, the GlyphSense memory in
    /// <see cref="ShellServices.HandwritingUserData"/>): started on first use, off the UI thread, and kept until the shell
    /// closes. A failed start is retried on the next call. The task fails with an AlgoException: HANDWRITING_DATA_MISSING,
    /// ALGO_NOT_INSTALLED, or the start's code. Written by Claude.</summary>
    public Task<HandwritingOps> HandwritingService(CancellationToken cancel = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_handwritingStart is { IsFaulted: false, IsCanceled: false } running) return running.WaitAsync(cancel);
            _handwritingStart = Task.Run(() =>
            {
                string? data = _services.HandwritingUserData();
                if (data is null || !Path.IsPathFullyQualified(data)) throw new AlgoException("HANDWRITING_DATA_MISSING");
                AlgoHost host;
                lock (_gate)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    host = _handwriting ??= new AlgoHost(null, Path.Combine(_services.AlgoSessionBase, "hw"), HandwritingOps.RecognizeTimeout,
                        profile: AlgoHost.HandwritingProfile, userData: data);
                }
                return new HandwritingOps(host);
            }, CancellationToken.None);
            return _handwritingStart.WaitAsync(cancel);
        }
    }

    /// <summary>The component card's GlyphSense 設定 (D190 A): shows ③ and opens its handwriting board (memory switch
    /// and clear are there, as Tk). Written by Claude.</summary>
    public void OpenHandwriting()
    {
        Navigate(EditKey);
        Edit?.RequestHandwriting();
    }

    /// <summary>The handwriting service when it already runs (tests; T126), else null.</summary>
    public AlgoHost? HandwritingHost => _handwriting;

    private void RefreshAlgoText()
    {
        AlgoStatus = T("about.algo.builtin");
    }

    private void Post(Action a)
    {
        if (_disposed) return;
        Dispatcher.UIThread.Post(() => { if (!_disposed) a(); });
    }

    /// <summary>V1.0.1 (U5 A): work that goes on now: an export, OCR, removing a background, translating, a project's run,
    /// copying in 檔案總管, an import, a recording or a save, a notebook cell, Leaf Chat answering, a download of 自動更新.
    /// Only running work: what is not saved is saved before the update (ShellView).</summary>
    public bool WorkRuns() =>
        Collection?.Busy == true || Repair?.Busy == true || Edit?.PdfTools?.Busy == true || Report?.Busy == true
        || Restore is { } r && (r.Busy || r.BackgroundRemovalInProgress) || Translate?.Busy == true || Projects?.Busy == true
        || Explorer is { Working: > 0 } || Workbench?.Busy == true || _chat?.Busy == true || Updates?.Busy == true
        || Notes is { } n && (n.Import is { IsBusy: true } || n.Exchange is { IsBusy: true }
            || n.Detail is { } d && (d.IsRecording || d.IsSaving || d.InkEditor is { IsSaving: true }))
        || MoreWork?.Invoke() == true;

    /// <summary>Other work that counts for <see cref="WorkRuns"/> (the tests).</summary>
    public Func<bool>? MoreWork { get; set; }

    /// <summary>S6.83p: 自動更新 (null: not given, the tests that do not use it).</summary>
    public Update.AutoUpdater? Updates { get; }
    private readonly CancellationTokenSource _updateCancel = new();
    /// <summary>S6.83q: 立即安裝, 關閉後安裝, 回到上一版 (null without 自動更新).</summary>
    public Update.UpdateInstaller? Installer { get; }
    /// <summary>S6.83q: what LeafUpdate did last time (said once at the start), or null.</summary>
    public string? UpdateMessage { get; }
    /// <summary>S6.83q: the request to start once the window has closed (立即安裝, 回到上一版), or null.</summary>
    public DuplexScanPDF.Update.UpdateRequest? LeaveWith { get; set; }
    /// <summary>What was started when the window closed (tests).</summary>
    internal DuplexScanPDF.Update.UpdateRequest? Launched { get; private set; }

    /// <summary>S6.83q: the main window has closed (nothing was left unsaved, or the person chose so). A normal end does not count
    /// against a new version (Q9 A); 立即安裝 / 回到上一版, or 關閉後安裝 (U5 A), start LeafUpdate now.</summary>
    public void WindowClosed()
    {
        if (_services.UpdateData is { } state) DuplexScanPDF.Update.UpdateHealth.Ended(state, AppInfo.ProductVersion);
        if (Installer is not { } installer || Updates is not { } up) return;
        var request = LeaveWith;
        LeaveWith = null;
        if (request is null && up.InstallOnClose && installer.WhyNotInstall() is null) request = installer.Install(restart: false);
        if (request is null) return;
        Launched = request;
        if (!installer.Launch(request)) up.SetInstallOnClose(false);
    }

    /// <summary>S6.83q (Q9 A): the main window stayed: the new version works.</summary>
    public void UpdateHealthy()
    {
        if (_services.UpdateData is { } state) DuplexScanPDF.Update.UpdateHealth.Healthy(state, AppInfo.ProductVersion);
    }

    /// <summary>How many times the background has looked (tests).</summary>
    internal int UpdateLooks { get; private set; }

    /// <summary>S6.83p (U1 A): the background looks after <paramref name="first"/>, then every <paramref name="every"/>; it checks only when
    /// <see cref="Update.AutoUpdater.Due"/> (on, agreed, an address, a day gone by): otherwise nothing goes out.</summary>
    private async Task LookForUpdates(Update.AutoUpdater up, TimeSpan first, TimeSpan every, CancellationToken cancel)
    {
        try
        {
            await Task.Delay(first, cancel);
            while (!cancel.IsCancellationRequested)
            {
                UpdateLooks++;
                try { await up.Tick(cancel); up.Poke(); }
                catch (Exception e) when (e is not OperationCanceledException) { }          // a check that failed says so on the card; the loop goes on
                await Task.Delay(every, cancel);
            }
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        _updateCancel.Cancel();
        _chat?.Dispose();
        Ai?.Dispose();          // S6.82: every program cut off; a docked window goes back
        _homeChat?.Dispose();
        _search?.Dispose();
        _texts?.Dispose();
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _algoCancel?.Cancel();
        _algo?.Dispose();
        _handwriting?.Dispose();
        Notes?.Dispose();
        Restore?.Dispose();
        Translate?.Dispose();
        Report?.Dispose();
        Projects?.Dispose();
        _fileIds?.Dispose();
        _previews?.Dispose();
        _projectWatchers.Dispose();          // VW0a
        Explorer?.Dispose();
        Workbench?.Dispose();
        _explorerProjects?.Dispose();
        Edit?.Dispose();
        Repair?.Dispose();
        Collection?.Dispose();
        Collection?.Patches?.Dispose();
        _thumbnails?.Dispose();
        if (Sync is { } sync)
        {
            if (_services.Records is { } r) r.SyncWorthy -= sync.AfterChange;
            sync.Dispose();
        }
    }
}
