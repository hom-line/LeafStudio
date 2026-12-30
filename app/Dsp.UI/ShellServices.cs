extern alias leafcore;

using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging.Camera;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Notes.UI.ViewModels;
using leafcore::Leaf.Tools;
using leafcore::Leaf.Tools.Engine;
using leafcore::Leaf.Tools.Ocr;
using leafcore::Leaf.Worker;

namespace DuplexScanPDF.Shell.UI;

/// <summary>Everything the shell needs from the outside world, so tests can point it at throw-away folders and fakes.</summary>
public sealed class ShellServices
{
    public required NotesEnvironment Notes { get; init; }
    public required ShellSettings Settings { get; init; }
    /// <summary>Root for Restore camera captures; null uses the application's folder under the system temp directory.</summary>
    public string? RestoreCameraTempRoot { get; init; }
    /// <summary>System temp root for private Leaf work folders. Tests can supply an isolated directory.</summary>
    internal string TempRoot { get; init; } = Path.GetTempPath();
    /// <summary>Camera provider for Restore. Null uses the Windows camera backend when available.</summary>
    public Func<ICamera>? Camera { get; init; }
    /// <summary>Program and arguments of the algorithm service (null = not installed). Called off the UI thread.</summary>
    public Func<IReadOnlyList<string>?> LocateAlgo { get; init; } = () => null;
    /// <summary>Where the service's work folders go.</summary>
    public required string AlgoSessionBase { get; init; }
    /// <summary>Local bg model directory and work directories. Tests may inject a complete background service.</summary>
    internal Restore.RestoreBackgroundService? RestoreBackground { get; init; }
    /// <summary>S4.11: lets a test replace parts of what the ④ translate page gets (text spans, OCR, the translation
    /// engine); null = as the shell makes them.</summary>
    public Func<Translate.TranslateServices, Translate.TranslateServices>? Translate { get; init; }
    /// <summary>S4.12: lets a test replace parts of what the ⑤ report page gets (the clock, page drawing); null = as the
    /// shell makes them.</summary>
    public Func<Report.ReportServices, Report.ReportServices>? Report { get; init; }
    /// <summary>S4.13a: history, usage statistics and the first-launch notice (spec 2.1-2.9). Null = none of them:
    /// nothing is recorded, the home page shows no 最近 row content, no notice and no support prompt (the tests that
    /// do not ask for them, and builders). <see cref="Default"/> uses <see cref="Records.AppRecords.Default"/>.</summary>
    public Records.AppRecords? Records { get; init; }
    /// <summary>S4.13a: opens one of the user's own files or folders with Windows' default program (歷史 開啟,
    /// 開啟所在資料夾, 說明 folders). Tests replace it and only look at the path.</summary>
    public Action<string> OpenInSystem { get; init; } = DefaultOpenInSystem;
    /// <summary>S4.13a: puts text on the clipboard (複製診斷資訊, 意見回饋 複製內容); null = the window's clipboard.</summary>
    public Func<string, Task>? CopyText { get; init; }
    /// <summary>S4.13a: where 意見回饋 儲存草稿 writes; null = a save dialog.</summary>
    public Func<Task<string?>>? PickFeedbackFile { get; init; }
    /// <summary>How long after the window opens the service is started (S4_0_SHELL_SPEC 4.5: 2 s); null = never.</summary>
    public TimeSpan? AlgoStartDelay { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan AlgoTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Builds the notes page (tests count the calls: T8).</summary>
    public Func<NotesEnvironment, (Control View, AllNotesViewModel ViewModel)> CreateNotes { get; init; } = NotesModule.Create;
    /// <summary>Engine status for the about page: null when found and matching engine.lock.json, else a code.
    /// Called off the UI thread.</summary>
    public Func<string?> EngineStatus { get; init; } = DefaultEngineStatus;
    /// <summary>S4.13b: the Tk version's data folder, %APPDATA%\DuplexScanPDF (Default sets it): settings_v0_6.json
    /// "tesseract_path", handwriting_ocr.json, test_notes_bridge.json, sync_settings.json, google_oauth_client.json,
    /// to_test_notes and from_test_notes. Null (tests that do not set it): none of these is read or written — the
    /// components show their not-set-up state, 交給 test_notes and --present are unavailable, the OCR location cannot
    /// be saved. Contract (Claude).</summary>
    public string? TkDataDir { get; init; }

    /// <summary>S6.9 (W2 A): the Leaf folder of the 專案 page (its database is catalog\leaf.sqlite under it), opened the
    /// first time the page is shown. Null = none (the page says so and opens nothing): the tests that do not give one
    /// never reach the real folder.</summary>
    public string? LeafBase { get; init; }
    /// <summary>S6.34 (H1 A): the pipe's name for Leaf Chat. Null = Leaf Chat cannot be turned on (the tests that do not give one).</summary>
    public string? ChatPipe { get; init; }
    /// <summary>S6.82 (K8 A): the window dock's real-window self-test (Leaf Studio.exe --dock-selftest), through here so that the program
    /// does not name the 工作台's parts.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static void DockSelfTest(Window other, Window leaf, double seconds, Action<JsonObject> done) =>
        LeafStem.UI.Companion.DockSelfTest.Start(other, leaf, seconds, done);

    /// <summary>S6.82 (K5 A): the AI programs' pipe and their folder (pairings, keys, record, pins). Null = 設定 → AI 程式 cannot be
    /// turned on (the tests that do not give them).</summary>
    public string? AiPipe { get; init; }
    public string? AiData { get; init; }
    /// <summary>S6.82b (E5 A): where the AI programs' own settings are (~ and %APPDATA% as they read them). Null = 登記 is not
    /// offered (the tests that do not give them). A test kit has its own unless DSP_AI_HOME says.</summary>
    public string? AiHome { get; init; }
    public string? AiAppData { get; init; }
    /// <summary>S6.34 (H2 A): where the pairing is kept (tests). Null = encrypted by Windows, in the settings folder.</summary>
    internal Func<leafcore::Leaf.Bridge.IPairingStore>? ChatPairing { get; init; }
    /// <summary>S6.42 (Z6 A): where the home page's conversations are kept: %LOCALAPPDATA%\Leaf Studio\chat, or the test kit's.
    /// Null = none is kept (the tests that do not give one).</summary>
    public string? ChatData { get; init; }
    /// <summary>S6.44 (agy #11): the models folder Leaf Chat lists (null: models next to the program); tests give an empty one.</summary>
    public string? ChatModels { get; init; }
    /// <summary>S6.42 (Z3 A): makes what runs the model (tests give a fake one). Null = none: the chat bar says so.</summary>
    public Func<string?, UI.HomeChat.IChatRuntime?>? ChatRuntime { get; init; }
    /// <summary>S6.33: makes the engine that reads PDF text for 搜尋全部 (tests give a fake one). Null = an engine of its own from the
    /// installed files.</summary>
    public Func<IPdfEngine?>? SearchEngine { get; init; }
    /// <summary>S6.81 (V2 A): makes the engine of the 工作台's PDF viewer (tests give the real one of the repository). Null = an engine of
    /// its own from the installed files, which copies a PDF once while it stays as it was.</summary>
    public Func<IPdfEngine?>? WorkbenchEngine { get; init; }
    /// <summary>S6.21 (E2, E3 A): the 檔案總管's own folder (allowed folders, 快速存取, views, its record):
    /// %LOCALAPPDATA%\Leaf Studio\explorer, or the test kit's. Null = a new folder under <see cref="TempRoot"/> (tests
    /// that do not give one never reach the real folder).</summary>
    public string? ExplorerData { get; init; }

    /// <summary>VW0b (W9, B1 A): the preview cache, %LOCALAPPDATA%\Leaf Studio\cache\preview, or the test kit's. Null = the
    /// pictures are kept in memory only (tests that do not give one never write a cache).</summary>
    public string? PreviewData { get; init; }
    /// <summary>S6.61: the 工作台's own folder (the last folders): %LOCALAPPDATA%\Leaf Studio\stem, or the test kit's. Made with the first
    /// thing kept. Null = nothing is kept (the tests that do not give one).</summary>
    public string? StemData { get; init; }
    /// <summary>S6.83p (U1-U4 A): 自動更新's folder (update.json, the downloads): %LOCALAPPDATA%\Leaf Studio\updates, or the test kit's.
    /// Null = no 自動更新 (the tests that do not give one).</summary>
    public string? UpdateData { get; init; }
    /// <summary>S6.83p: the guarded web access for 自動更新 (tests: one over a fake handler; nothing goes out). Null = <see cref="UI.HomeChat.WebAccess"/>.</summary>
    public Func<UI.HomeChat.WebAccess>? UpdateWeb { get; init; }
    /// <summary>S6.83p: the time for 自動更新 (tests: a fake clock).</summary>
    public Func<DateTimeOffset> UpdateClock { get; init; } = () => DateTimeOffset.Now;
    /// <summary>S6.83p (U4 A): the release key the version list's signature is checked with. Null = <see cref="AppInfo.UpdatePublicKey"/>.</summary>
    public string? UpdateKey { get; init; }
    /// <summary>V1.0.0 (R9 A): the version list's address when the person has typed none (<see cref="AppInfo.UpdateUrl"/> in the program; tests: none).</summary>
    public string? UpdateDefaultUrl { get; init; }
    /// <summary>S6.83p: when the background first looks (then every hour; it checks only when a day has gone by). Null: never (tests).</summary>
    public TimeSpan? UpdateStartDelay { get; init; }
    /// <summary>S6.83p: how often the background looks after that (it checks only once a day).</summary>
    public TimeSpan UpdateLookEvery { get; init; } = TimeSpan.FromHours(1);
    /// <summary>S6.83q: the program folder LeafUpdate changes (where Leaf Studio.exe is). Null = <see cref="AppContext.BaseDirectory"/>.
    /// Only a packaged folder (install-kind.json, version.json, MANIFEST.json) is ever changed.</summary>
    public string? UpdateApp { get; init; }
    /// <summary>S6.83q (Q3 A): starts LeafUpdate.exe with a request (tests: records it; nothing runs). Null = <see cref="UI.Update.UpdateInstaller.LaunchReal"/>.</summary>
    public Func<DuplexScanPDF.Update.UpdateRequest, bool>? UpdateLaunch { get; init; }
    /// <summary>S6.83q (Q9 A): how long the main window has to stay for a new version to count as working.</summary>
    public TimeSpan UpdateHealthyAfter { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>S6.83p/q: %LOCALAPPDATA%\Leaf Studio\updates, or the test kit's own folder.</summary>
    public static string UpdateFolder() => DataFolders.Kit() is { } kit ? Path.Combine(kit, "updates")
        : Path.Combine(DataFolders.Local(DataFolders.LocalAppData()), "updates");
    /// <summary>S6.61: the 工作台 asks for a folder or a file; null = cancelled. Null here = the system's window.</summary>
    public Func<Task<string?>>? PickWorkbenchFolder { get; init; }
    public Func<Task<string?>>? PickWorkbenchFile { get; init; }
    /// <summary>S6.21: the folders the 檔案總管 knows (null = this computer's).</summary>
    public UI.Explorer.ExplorerPlaces? ExplorerPlaces { get; init; }
    /// <summary>S6.21 (E4 A): where 刪除 sends things (null = Windows' 資源回收筒; tests give their own).</summary>
    public UI.Explorer.IRecycleBin? RecycleBin { get; init; }
    /// <summary>S6.23 (H3 A): Windows' clipboard for the 檔案總管 (null in tests: never the person's clipboard).</summary>
    public UI.Explorer.IFileClipboard? FileClipboard { get; init; }
    /// <summary>S6.83f (F2 A): Windows' 新增 list, read only (null: the 檔案總管's own kinds only).</summary>
    public UI.Explorer.IShellNewRegistry? ShellNew { get; init; }
    /// <summary>S6.13 (B2 A): makes the local worker for the Leaf folder, started when the 專案 page first opens the
    /// database and stopped when the program closes. Null = no worker (the tests that do not ask for one; the page's
    /// line then says it is not started). <see cref="Default"/> gives <see cref="DefaultLocalWorker"/>.</summary>
    public Func<string, LocalWorker?>? LocalWorker { get; init; }
    /// <summary>S4.13b: changes the components' environment after the shell made it (tests: count process starts,
    /// replace the engine handshake). Contract (Claude).</summary>
    public Func<Components.ComponentEnvironment, Components.ComponentEnvironment>? Components { get; init; }
    /// <summary>S4.13b: the trust store 文件資訊's signature line uses (null = DuplexScanPDF.Collection.TrustStore.Default()).
    /// Contract (Claude).</summary>
    public Func<DuplexScanPDF.Collection.TrustStore>? Trust { get; init; }
    /// <summary>S4.13b: starts test_notes for 交給 test_notes (exe, arguments; no shell, its own folder as the working
    /// folder); throws when it cannot start. Null = Process.Start. Contract (Claude).</summary>
    public Action<string, IReadOnlyList<string>>? LaunchTestNotes { get; init; }
    /// <summary>S4.13b: the 設定 buttons of the OCR and test_notes rows: asks for a program (the argument is the file
    /// name wanted, "tesseract.exe" or "test_notes.exe"); null = cancelled. Null here = the system file picker.
    /// 交給 test_notes picks its PDF with <see cref="PickPdf"/>. Contract (Claude).</summary>
    public Func<string, Task<string?>>? PickExecutable { get; init; }
    /// <summary>S4.13b: 交給 test_notes asks for the PDF; null = cancelled. Null here = the system file picker.</summary>
    public Func<Task<string?>>? PickPdf { get; init; }
    /// <summary>S4.14b (D184): the folder whose DuplexScanPDF sub-folder holds the GlyphSense memory, passed to the
    /// handwriting service at start (the Tk version's %APPDATA%). Null = not available (the board then works for typing
    /// only). Contract (Claude).</summary>
    public Func<string?> HandwritingUserData { get; init; } = HandwritingOps.UserDataFolder;
    /// <summary>S4.14b: the handwriting board's 載入／匯出測試筆跡 ask for a .json file: (save, suggested file name) →
    /// the path, or null = cancelled. Null here = the system file pickers. Contract (Claude).</summary>
    public Func<bool, string, Task<string?>>? PickInkFile { get; init; }
    /// <summary>S4.15: the HTTP handler of Google sync (tests give a fake one; nothing then reaches the network). Null =
    /// GoogleSync.DefaultHttp (no redirects followed). Contract (Claude).</summary>
    public Func<HttpMessageHandler>? SyncHttp { get; init; }
    /// <summary>V1.0.0 (D2 A): opens the support page in the system browser, after the person pressed 打開 (tests give a fake one).</summary>
    public Func<string, bool> OpenWebPage { get; init; } = GoogleSync.OpenInBrowser;
    /// <summary>S4.15: opens Google's sign-in page (tests give a fake browser). Null = the system browser.</summary>
    public Func<string, bool>? SyncOpenBrowser { get; init; }
    /// <summary>S4.15: where the Google token is kept, given the token file's path. Null = DPAPI (as Tk).</summary>
    public Func<string, ITokenStore>? SyncTokenStore { get; init; }
    /// <summary>S4.15: the program folder searched for google_oauth_client.json (and its assets folder). Null = the
    /// folder of the program.</summary>
    public string? SyncProgramDir { get; init; }
    /// <summary>S6.83s: where a notes folder this computer does not have goes (tests: a throw-away folder; default Documents).</summary>
    public string? SyncDocuments { get; init; }
    /// <summary>S4.15: 使用同步資料夾 asks for a folder (the argument is the folder to start in, or null); null =
    /// cancelled. Null here = the system folder picker.</summary>
    public Func<string?, Task<string?>>? PickSyncFolder { get; init; }
    /// <summary>S4.15: 選擇用戶端檔案 asks for the client JSON; null = cancelled. Null here = the system file picker.</summary>
    public Func<Task<string?>>? PickGoogleClient { get; init; }
    /// <summary>S4.0b: whether the start-up animation may play at all (Default: unless DSP_SHELL_SPLASH=0). The
    /// settings page's on / off choice applies on top. False here for tests and builders that do not ask for it.</summary>
    public bool SplashAllowed { get; init; }
    /// <summary>S4.0b: true when Windows' animation effects are off (the head asks the OS); the splash then shows the
    /// still mark only.</summary>
    public Func<bool> ReducedMotion { get; init; } = () => false;
    /// <summary>S4.0b: the window icon file (leaf.ico next to the program), or null.</summary>
    public string? IconPath { get; init; }
    /// <summary>S6.20 (R5 A): what the first-run copy to the Leaf Studio folders did (empty: nothing was tried).</summary>
    public IReadOnlyList<FolderMigration> Migration { get; init; } = [];

    public const string SplashEnv = "DSP_SHELL_SPLASH";

    public static ShellServices Default(Func<bool>? reducedMotion = null, string? iconPath = null, IReadOnlyList<FolderMigration>? migration = null)
    {
        var notes = NotesEnvironment.Default();
        string? kit = DataFolders.Kit();   // S6.71 (I2 A): not a full path throws, never the person's folders
        string bgWork = Path.Combine(Path.GetTempPath(), DataFolders.Name, "bg");
        return new ShellServices
        {
            SplashAllowed = Environment.GetEnvironmentVariable(SplashEnv)?.Trim() != "0",
            Migration = migration ?? [],
            ReducedMotion = reducedMotion ?? (() => false),
            IconPath = iconPath,
            Notes = notes,
            Settings = ShellSettings.Default(),
            AlgoSessionBase = kit is not null
                ? Path.Combine(kit, "algo-ws")
                : Path.Combine(DataFolders.Local(DataFolders.LocalAppData()), "algo-ws"),
            RestoreBackground = new(new BgModel(BgModel.LocateDirectory()),
                Path.Combine(bgWork, "work"), () => null),
            // S4.13a: with its own data folder (DSP_SHELL_DATA: a test kit, the smoke runs) the history, statistics
            // and notice stay there too; otherwise %APPDATA%\Leaf Studio (S6.20; was %APPDATA%\DuplexScanPDF, D168 A)
            Records = kit is not null
                ? new UI.Records.AppRecords(kit)
                : UI.Records.AppRecords.Default(),
            TkDataDir = kit ?? AppStore.DefaultDataDir(),
            // S6.9 (W2 A): %LOCALAPPDATA%\Leaf Studio\projects (S6.20; was %LOCALAPPDATA%\Leaf), or the test kit's own folder
            LeafBase = kit is not null ? Path.Combine(kit, "leaf") : DefaultLeafBase(),
            // S6.34: a test kit has a pipe of its own, never the person's
            ChatPipe = !OperatingSystem.IsWindows() ? null : leafcore::Leaf.Bridge.BridgeHost.PipeName() + (kit is null ? ""
                : ".kit-" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(kit.ToUpperInvariant())))[..8]),
            // S6.82: a test kit has a pipe and a folder of its own, never the person's
            AiPipe = !OperatingSystem.IsWindows() ? null : UI.AiPrograms.AiPrograms.PipeFor(kit),
            AiData = UI.AiPrograms.AiPrograms.FolderFor(kit),
            AiHome = kit is not null && !DataFolders.AiHomeIsKit ? Path.Combine(kit, "ai-home") : DataFolders.AiHome(),          // S6.82b
            AiAppData = kit is not null && !DataFolders.AiHomeIsKit && (Environment.GetEnvironmentVariable("APPDATA") ?? "").Trim().Length == 0
                ? Path.Combine(kit, "ai-home", "AppData", "Roaming") : DataFolders.AppData(),
            // S6.42 (Z3, Z6 A): conversations in %LOCALAPPDATA%\Leaf Studio\chat, or the test kit's own folder
            ChatData = kit is not null ? Path.Combine(kit, "chat")
                : Path.Combine(DataFolders.Local(DataFolders.LocalAppData()), "chat"),
            ChatRuntime = data => new UI.HomeChat.LlamaRuntime(UI.HomeChat.LlamaRuntime.LocateModels(), data ?? Path.GetTempPath(), null,
                () => UI.HomeChat.ChatRuntimeOptions.From(UI.HomeChat.ChatPrefs.Load(data).WithModelsIn(UI.HomeChat.LlamaRuntime.LocateModels()))),
            // S6.21 (E2, E3 A): %LOCALAPPDATA%\Leaf Studio\explorer, or the test kit's own folder
            FileClipboard = new UI.Explorer.WindowsFileClipboard(),
            ShellNew = OperatingSystem.IsWindows() ? new UI.Explorer.WindowsShellNewRegistry() : null,
            ExplorerData = kit is not null ? Path.Combine(kit, "explorer")
                : Path.Combine(DataFolders.Local(DataFolders.LocalAppData()), "explorer"),
            PreviewData = kit is not null ? Path.Combine(kit, "cache", "preview")          // VW0b (W9, B1 A)
                : Path.Combine(DataFolders.Local(DataFolders.LocalAppData()), "cache", "preview"),
            StemData = kit is not null ? Path.Combine(kit, "stem")
                : Path.Combine(DataFolders.Local(DataFolders.LocalAppData()), "stem"),
            // S6.83p: %LOCALAPPDATA%\Leaf Studio\updates, or the test kit's own folder; off until the person turns it on
            UpdateData = UpdateFolder(),
            UpdateStartDelay = TimeSpan.FromMinutes(1),
            UpdateDefaultUrl = AppInfo.UpdateUrl,
            ExplorerPlaces = UI.Explorer.ExplorerPlaces.ForThisPc(DataFolders.AppData(),
                DataFolders.LocalAppData(), kit is not null ? [kit] : null),
            LocalWorker = DefaultLocalWorker,
            Trust = kit is null ? () => DuplexScanPDF.Collection.TrustStore.Default() : () => new DuplexScanPDF.Collection.TrustStore(Path.Combine(kit, "trust")),
            LaunchTestNotes = StartTestNotes,
            PickExecutable = file => PickFromMainWindow(file == "tesseract.exe" ? "ocr.pick.title" : "handoff.pick.exe", file),
            PickPdf = () => PickFromMainWindow("handoff.pick.title", "*.pdf"),
        };
    }

    /// <summary>S6.13 (B2, B6 A): the worker with the standard tools; the engine's check is shown on its line.</summary>
    public static LocalWorker? DefaultLocalWorker(string leafBase)
    {
        var made = leafcore::Leaf.Worker.LocalWorker.Create(leafBase, WorkerCatalog(leafBase), new WorkerOptions
        {
            EngineCheck = () => DefaultEngineStatus()?.ToLowerInvariant(),
        });
        return made.Ok ? made.Value : null;
    }

    /// <summary>The worker's own tool catalog (each bus needs its own): the standard tools with the real engine tool
    /// (B6 A: found as the 關於 page finds it, checked against engine.lock.json on every run; its sessions under the Leaf
    /// folder's engine-ws).</summary>
    internal static ToolCatalog WorkerCatalog(string leafBase)
    {
        var catalog = StandardTools.Catalog(EngineTool.Locate(Path.Combine(leafBase, "engine-ws")));
        // S6.14 (J3, J4 A): leaf.ocr with the Tesseract the OCR settings find (none: every OCR node is TOOL_UNAVAILABLE)
        OcrTool.Register(catalog, DefaultTesseract());
        return catalog;
    }

    /// <summary>S6.14: the page's own catalog also knows leaf.ocr, so that an OCR plan is accepted (the page never runs it).</summary>
    public static void PageTools(ToolCatalog catalog) => OcrTool.Register(catalog, null);

    /// <summary>Tesseract as page OCR finds it (TESSERACT_CMD, the saved setting, the usual folders); only read.</summary>
    private static string? DefaultTesseract() =>
        OcrSettings.LocateTesseract(Environment.GetEnvironmentVariable("TESSERACT_CMD") ?? "", AppStore.DefaultDataDir(), Environment.GetEnvironmentVariable, _ => null);

    /// <summary>%LOCALAPPDATA%\Leaf Studio\projects (S6.20 R5 A; was %LOCALAPPDATA%\Leaf, S6.2 Y3, S6.3 Z3).</summary>
    private static string DefaultLeafBase() =>
        DataFolders.Projects(DataFolders.LocalAppData());

    internal static void StartTestNotes(string exe, IReadOnlyList<string> arguments)
    {
        string full = Path.GetFullPath(exe);
        var start = new ProcessStartInfo(full) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(full)! };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("test_notes did not start.");
    }

    private static Task<string?> PickFromMainWindow(string key, string pattern) =>
        PickFile((Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow,
            ShellApp.Shell?.T(key) ?? ShellText.Get(ShellText.Zh, key), pattern);

    internal static async Task<string?> PickFile(TopLevel? window, string title, string pattern)
    {
        if (window?.StorageProvider is not { CanOpen: true } picker) return null;
        var files = await picker.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = false, FileTypeFilter = [new FilePickerFileType(pattern) { Patterns = [pattern] }],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    /// <summary>history_ui / community_ui.open_in_system: Explorer or the file's default program.</summary>
    public static void DefaultOpenInSystem(string path)
    {
        using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    /// <summary>As EngineHost.Locate: DSP_ENGINE_WORKER / DSP_ENGINE_LOCK, else engine\bin and engine\engine.lock.json
    /// above this program; checked against the lock file (read only, nothing is started).</summary>
    public static string? DefaultEngineStatus()
    {
        string? worker = Environment.GetEnvironmentVariable("DSP_ENGINE_WORKER");
        string? lockFile = Environment.GetEnvironmentVariable("DSP_ENGINE_LOCK");
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null && (worker is null || lockFile is null); d = d.Parent)
        {
            string l = Path.Combine(d.FullName, "engine", "engine.lock.json");
            if (!File.Exists(l)) continue;
            lockFile ??= l;
            worker ??= Path.Combine(d.FullName, "engine", "bin", EngineLock.WorkerExe);
        }
        if (worker is null || lockFile is null || !File.Exists(worker)) return "ENGINE_NOT_FOUND";
        try
        {
            var check = EngineLock.Check(worker, lockFile);
            return check.Verified ? null : check.Code;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "ENGINE_UNREADABLE"; }
    }
}

/// <summary>S6.67: Leaf Stem's rules for Leaf Chat's title bar and node rail (LeafStem.Engine.Chat.ConversationNavigatorLogic). Only words and numbers
/// pass; nothing of the workbench.</summary>
internal static class ChatNavigatorRules
{
    public static string Title(string title) => LeafStem.Engine.Chat.ConversationNavigatorLogic.NormalizeTitle(title);

    public static string Preview(string text) => LeafStem.Engine.Chat.ConversationNavigatorLogic.FormatTurnPreview(text);

    /// <summary>The questions (1-based) whose dots are shown, when <paramref name="current"/> (0-based) is the one at the top.</summary>
    public static IReadOnlyList<int> Shown(int questions, int current) =>
        [.. LeafStem.Engine.Chat.ConversationNavigatorLogic.SelectVisibleNodes(
            [.. Enumerable.Range(0, questions).Select(n => new LeafStem.Engine.Chat.ConversationTurnNode(n + 1, questions, "", "", "", n == current))]).Select(n => n.TurnIndex)];

    public static (bool Up, bool Down) Arrows(double extent, double viewport, double offset, bool over) =>
        LeafStem.Engine.Chat.ConversationNavigatorLogic.ComputeScrollArrows(extent, viewport, offset, over, isWheelRecentlyActive: false) is var a ? (a.ShowUp, a.ShowDown) : default;

    /// <summary>The question (1-based) before or after <paramref name="current"/> (1-based).</summary>
    public static int Next(int current, int questions, bool up) => LeafStem.Engine.Chat.ConversationNavigatorLogic.ComputeNextTargetTurn(current, questions, up, jumpToExtreme: false);
}

/// <summary>S6.81 (M1 A): a player of one sound or video file (Leaf Studio's window gives one: the WebView2 Windows has). Neutral, so
/// that the window's program needs not know where it is shown.</summary>
public interface IFilePlayer : IDisposable
{
    Control View { get; }
    /// <summary>A text key: it cannot play the file, or there is no web view after all.</summary>
    event Action<string>? Problem;
}

/// <summary>S6.81: the players of sound and video files; null: none here (said not playable here).</summary>
public static class FilePlayers
{
    public static Func<string, IFilePlayer?>? Factory { get; set; }
}

/// <summary>S6.81: a player as the 工作台 asks for one.</summary>
internal sealed class WorkbenchPlayer(IFilePlayer player) : LeafStem.UI.Workbench.IMediaPlayer
{
    public Control View => player.View;
    public event Action<string>? Problem { add => player.Problem += value; remove => player.Problem -= value; }
    public void Dispose() => player.Dispose();
}

/// <summary>S6.81 (V2 A): the 工作台's PDF viewer on the PDF engine (DspEngine). Only reading commands: inspect, render, text, text-spans,
/// outline. Its own engine (it never waits for another page's), which copies a PDF once and draws from the copy while the file's size
/// and time stay (DspEngineWorker.TrustUnchanged). The engine's problems become a reason to show (its code in it).
/// Closed (its window closed): nothing more is sent to the engine, and the engine is stopped off the window's thread (a page being
/// drawn may hold it for a while).</summary>
internal sealed class WorkbenchPdf(IPdfEngine engine) : LeafStem.UI.Workbench.IPdfSource
{
    private readonly object _gate = new();
    private bool _closed;

    public LeafStem.UI.Workbench.PdfViewFacts Open(string path) => Ask(() =>
    {
        var facts = engine.Inspect(path);
        if (facts.NeedsPassword) return new LeafStem.UI.Workbench.PdfViewFacts(0, [], true);
        var sizes = facts.PageSizes.Select(s =>
        {
            double w = s.Crop is { Width: > 0, Height: > 0 } c ? c.Width : s.Width, h = s.Crop is { Width: > 0, Height: > 0 } d ? d.Height : s.Height;
            return (((s.Rotation % 360) + 360) % 180 == 90) ? new LeafStem.UI.Workbench.PdfSize(h, w) : new LeafStem.UI.Workbench.PdfSize(w, h);
        }).ToList();
        return new LeafStem.UI.Workbench.PdfViewFacts(facts.Pages, sizes, false);
    });

    public LeafStem.UI.Workbench.PdfPicture Render(string path, int page, int width, int height) => Ask(() =>
    {
        var r = engine.Render(path, page, width, height);
        return new LeafStem.UI.Workbench.PdfPicture(r.Width, r.Height, r.Stride, r.Bgra);
    });

    public string Text(string path, int page) => Ask(() => engine.PageText(path, page));

    /// <summary>The engine's spans (their boxes in points from the page's top left, on the page as shown) as parts of the page.</summary>
    public IReadOnlyList<LeafStem.UI.Workbench.PdfRun> Runs(string path, int page) => Ask<IReadOnlyList<LeafStem.UI.Workbench.PdfRun>>(() =>
    {
        if (engine is not DspEngineWorker worker) return [];
        var reply = worker.TextSpans(path, page);
        double width = Num(reply["width"]), height = Num(reply["height"]);
        if (width <= 0 || height <= 0) return [];
        var runs = new List<LeafStem.UI.Workbench.PdfRun>();
        foreach (var span in reply["spans"] as JsonArray ?? [])
        {
            if (span?["bbox"] is not JsonArray { Count: 4 } box) continue;
            double x0 = Num(box[0]), y0 = Num(box[1]), x1 = Num(box[2]), y1 = Num(box[3]);
            runs.Add(new LeafStem.UI.Workbench.PdfRun((string?)span["text"] ?? "", x0 / width, y0 / height, Math.Max(0, x1 - x0) / width, Math.Max(0, y1 - y0) / height));
        }
        return runs;
    });

    /// <summary>The engine numbers a bookmark's page from 1 (T727); here from 0, and -1 for one that goes nowhere.</summary>
    public IReadOnlyList<LeafStem.UI.Workbench.PdfMark> Outline(string path) => Ask<IReadOnlyList<LeafStem.UI.Workbench.PdfMark>>(() =>
        DocFactsRules.Outline(engine.Outline(path)).Select(b => new LeafStem.UI.Workbench.PdfMark(b.Level, b.Title, b.Page >= 1 ? b.Page - 1 : -1)).ToList());

    public void Dispose()
    {
        _closed = true;
        _ = Task.Run(() =>
        {
            lock (_gate) (engine as IDisposable)?.Dispose();
        });
    }

    private static double Num(JsonNode? n) => n is JsonValue v && v.TryGetValue(out double d) ? d : 0;

    private T Ask<T>(Func<T> ask)
    {
        try
        {
            lock (_gate)
            {
                if (_closed) throw new LeafStem.UI.Workbench.ViewerProblem("workbench.pdf.noengine");
                return ask();
            }
        }
        catch (EngineException e) when (e.Code == "INPUT_BUDGET") { throw new LeafStem.UI.Workbench.ViewerProblem("workbench.view.toolarge", "1 GB"); }
        catch (EngineException e) when (e.Code.Contains("PASSWORD", StringComparison.Ordinal)) { throw new LeafStem.UI.Workbench.ViewerProblem("workbench.pdf.password"); }
        catch (EngineException e) when (e.Code.StartsWith("ENGINE_", StringComparison.Ordinal)) { throw new LeafStem.UI.Workbench.ViewerProblem("workbench.pdf.noengine"); }
        catch (EngineException e) { throw new LeafStem.UI.Workbench.ViewerProblem("workbench.pdf.failed", e.Code); }
    }
}

/// <summary>S6.82: what the AI programs get from the 工作台 (both windows), its viewers, and the window dock. Made by the shell view, which
/// knows the windows.</summary>
internal sealed class ShellAiDesk(
    Func<LeafStem.UI.Workbench.WorkbenchViewModel?> main,
    Func<LeafStem.UI.Workbench.WorkbenchPage?> mainPage,
    Func<IReadOnlyList<LeafStem.UI.Workbench.WorkbenchWindow>> second,
    Func<string, Task<bool>> showInMain,
    Func<LeafStem.UI.Workbench.IPdfSource?> pdf,
    Func<string, string> t,
    Func<nint> leafWindow,
    string? pinsFile,
    string? stemData = null) : UI.AiPrograms.IAiDesk
{
    private readonly object _gate = new();
    private LeafStem.Engine.Companion.WindowDock? _dock;
    private LeafStem.Engine.Companion.AiAppFinder? _finder;
    private Dictionary<string, LeafStem.Engine.Companion.AiApp> _seen = [];

    public event Action? DockChanged;

    public string? Docked => OperatingSystem.IsWindows() && _dock is { Docked: true } d ? d.TargetName : null;

    public IReadOnlyList<string> Folders()
    {
        var all = new List<string>();
        void Add(string? f)
        {
            if (f is { Length: > 0 } && Path.IsPathFullyQualified(f) && !all.Contains(f, StringComparer.OrdinalIgnoreCase)) all.Add(Path.TrimEndingDirectorySeparator(f));
        }
        Add(main()?.Root);
        foreach (var w in second()) Add(w.Vm.Root);          // S6.83g: every other window of the 工作台
        // Codex review: the recent folders also before the 工作台 was opened in this session
        foreach (string f in main()?.Settings.Recent ?? (stemData is null ? [] : new LeafStem.UI.Workbench.WorkbenchSettings(stemData).Recent)) Add(f);
        return all;
    }

    private readonly SemaphoreSlim _reading = new(1, 1);

    /// <summary>One at a time: the PDF engine for AI programs has one folder.</summary>
    public Task<string?> Summary(string path, CancellationToken cancel) => Task.Run(async () =>
    {
        await _reading.WaitAsync(cancel);
        try { return LeafStem.UI.Companion.AiReading.Summary(path, t, pdf, cancel); }
        finally { _reading.Release(); }
    }, cancel);

    public Task<string?> Outline(string path, CancellationToken cancel) => Task.Run(() => LeafStem.UI.Companion.AiReading.Outline(path, cancel), cancel);

    public Task<string> Git(string folder, bool diff, Func<string, bool> may, CancellationToken cancel) => Task.Run(() => LeafStem.UI.Companion.AiReading.Git(folder, diff, may, cancel), cancel);

    public IReadOnlyList<leafcore::Leaf.Bridge.AiWindowNow> Now()
    {
        var list = new List<leafcore::Leaf.Bridge.AiWindowNow>();
        if (main() is { } m && (m.Root is not null || m.Active is not null))
        {
            var lines = mainPage()?.ChosenLines;
            list.Add(new("main window", m.Root, m.Active?.FullPath, lines?.First, lines?.Last));
        }
        int n = 1;
        foreach (var w in second())
        {
            n++;
            if (w.Vm.Root is null && w.Vm.Active is null) continue;
            var lines = w.Page.ChosenLines;
            list.Add(new(n == 2 ? "second workbench window" : "workbench window " + n.ToString(System.Globalization.CultureInfo.InvariantCulture), w.Vm.Root, w.Vm.Active?.FullPath, lines?.First, lines?.Last));
        }
        return list;
    }

    public async Task<bool> Show(string path)
    {
        if (second().FirstOrDefault(b => b.Vm.Root is { } root && LeafStem.UI.Workbench.WorkbenchFile.In(path, root)) is { } w
            && !(main()?.Root is { } mr && LeafStem.UI.Workbench.WorkbenchFile.In(path, mr)))
        {
            await w.Vm.OpenFile(path);
            w.Activate();
            return w.Vm.Active?.FullPath is { } a && string.Equals(a, path, StringComparison.OrdinalIgnoreCase);
        }
        return await showInMain(path);
    }

    private LeafStem.Engine.Companion.AiAppFinder? Finder()
    {
        if (!OperatingSystem.IsWindows() || pinsFile is null) return null;
        lock (_gate)
        {
            if (_finder is not null) return _finder;
            Directory.CreateDirectory(Path.GetDirectoryName(pinsFile)!);
            return _finder = new LeafStem.Engine.Companion.AiAppFinder(pinsFile, ThisComputer());
        }
    }

    /// <summary>Where AI programs are looked for on this computer (only reading: the open windows, folders, the installed-program list, the
    /// Start menu's shortcuts).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static LeafStem.Engine.Companion.AiAppPlaces ThisComputer()
    {
        static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        return new(LeafStem.Engine.Companion.AiAppFinder.OpenWindows,
            [.. new[] { DataFolders.KnownLocalAppData(), F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86), F(Environment.SpecialFolder.UserProfile) }.Where(r => r.Length > 0)],
            LeafStem.Engine.Companion.AiAppFinder.InstalledPrograms,
            () => LeafStem.Engine.Companion.AiAppFinder.StartMenu([.. new[] { F(Environment.SpecialFolder.Programs), F(Environment.SpecialFolder.CommonPrograms) }.Where(r => r.Length > 0)]));
    }

    public IReadOnlyList<UI.AiPrograms.AiAppRow> Apps()
    {
        if (Finder() is not { } finder) return [];
        var found = finder.Find();
        lock (_gate) _seen = found.GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First());
        return [.. found.Select(a => new UI.AiPrograms.AiAppRow(a.Id, a.Name, a.Exe, a.Running, a.Pinned))];
    }

    // S6.82c: the AI task manager
    private LeafStem.Engine.Companion.AiProcessList? _processes;
    private IReadOnlyList<LeafStem.Engine.Companion.AiApp> _apps = [];
    private IReadOnlyDictionary<string, string> _clis = new Dictionary<string, string>();
    private readonly object _looking = new();

    public UI.AiPrograms.AiSeen Programs(bool again)
    {
        if (!OperatingSystem.IsWindows() || Finder() is not { } finder) return UI.AiPrograms.AiSeen.Nothing;
        lock (_looking)
        {
            if (_processes is null)
            {
                _processes = new(LeafStem.Engine.Companion.AiProcessReader.ThisComputer(), Environment.ProcessId, File.Exists);
                again = true;
            }
            if (again)
            {
                _apps = finder.Find();
                _clis = _processes.Installed((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
            var look = _processes.Look(_apps, _clis);
            // one that was started after the last look on the disk: its window is wanted for 停靠
            if (!again && look.Programs.Any(p => !p.Cli && p.Running && _apps.FirstOrDefault(a => a.Id == p.Id) is not { Running: true })) _apps = finder.Find();
            lock (_gate) _seen = _apps.GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First());
            return new([.. look.Programs.Select(p => new UI.AiPrograms.AiSeenProgram(p.Id, p.Name, p.Cli, p.Mine, p.Exe, p.Count, p.Cpu, p.Memory, p.Started, p.Unreadable, p.PairNames,
                _apps.FirstOrDefault(a => a.Id == p.Id) is { } a ? new UI.AiPrograms.AiAppRow(a.Id, a.Name, a.Exe, a.Running, a.Pinned) : null))], look.OwnerOf);
        }
    }

    public void Pin(string exe, string name) => Finder()?.Pin(exe, name);

    public void Unpin(string id) => Finder()?.Unpin(id);

    public async Task<bool> Dock(UI.AiPrograms.AiAppRow row, CancellationToken cancel)
    {
        if (!OperatingSystem.IsWindows()) return false;
        LeafStem.Engine.Companion.AiApp? app;
        lock (_gate) _seen.TryGetValue(row.Id, out app);
        if (app is null) return false;
        nint target = await LeafStem.Engine.Companion.WindowDock.Open(app, exe =>
        {
            using (Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" })) { }
        }, TimeSpan.FromSeconds(12), cancel);
        nint leaf = leafWindow();
        if (target == 0 || leaf == 0) return false;
        if (_dock is null)
        {
            _dock = new LeafStem.Engine.Companion.WindowDock();
            _dock.Ended += _ => Avalonia.Threading.Dispatcher.UIThread.Post(() => DockChanged?.Invoke());
        }
        bool ok = _dock.Dock(target, app.Name, leaf);
        DockChanged?.Invoke();
        return ok;
    }

    public void Undock()
    {
        if (!OperatingSystem.IsWindows() || _dock is not { } dock) return;
        dock.Undock();
        DockChanged?.Invoke();
    }
}
