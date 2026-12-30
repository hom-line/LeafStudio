extern alias leafcore;

using System.Text.Json.Nodes;
using Avalonia.Threading;
using DuplexScanPDF.Dsp;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Sync;

/// <summary>S6.83u (G2 A): what the other side holds: the sync file (settings and statistics), its history items, notes, conversations;
/// S6.83v: whether there is handwriting memory.</summary>
public sealed record RemoteCounts(bool SyncFile, int History, int Notes, int Chats, bool Handwriting = false, int Projects = 0);

/// <summary>A finished sync: the report, or the error code (and its detail) when it did not finish.</summary>
/// <param name="Notes">S6.83s: what the notes sync did (null: notes not synced this time).</param>
/// <param name="NotesWait">S6.83s (N8 A): both sides have notes and none were synced yet: the person is asked first.</param>
/// <param name="Chats">S6.83t: what the Leaf Chat sync did.</param>
/// <param name="Handwriting">S6.83v: what the handwriting sync did (its <see cref="HandwritingReport.ClearWait"/>: the person is asked first).</param>
public sealed record SyncOutcome(SyncReport? Report, string? Code, string Detail, bool Quiet, NotesReport? Notes = null, bool NotesWait = false, NotesReport? Chats = null,
    HandwritingReport? Handwriting = null, ProjectsReport? Projects = null);

/// <summary>S4.15 (D195-D199 A): account_ui's state and background work, without windows. Sync is off until the user
/// chooses a way and agrees (<see cref="Start"/>). Files are shared with the Tk version (D196 A):
/// <c>sync_settings.json</c>, <c>google_token.bin</c>, <c>google_oauth_client.json</c> in the Tk data folder. Every
/// sync runs on a background thread; <see cref="Finished"/> is raised on the UI thread. Automatic syncs (D199 A): 3 s
/// after start (<see cref="Startup"/>) and 4 s after an export or a history change (<see cref="AfterChange"/>), quiet.</summary>
public sealed class AccountSync : IDisposable
{
    public const int DebounceMs = 4000, StartupMs = 3000;

    private readonly ShellViewModel _shell;
    private readonly Records.AppRecords _records;
    private readonly Func<HttpMessageHandler>? _handler;
    private CancellationTokenSource? _wait;
    private bool _running, _disposed, _stopping;
    /// <summary>The sync in the background (Stop waits for it, so its save cannot turn sync back on).</summary>
    private Task? _current;
    private string? _arrivedLanguage;

    internal AccountSync(ShellViewModel shell, Records.AppRecords records, string dataDir, ShellServices services)
    {
        _shell = shell;
        _records = records;
        DataDir = dataDir;
        _handler = services.SyncHttp;
        OpenBrowser = services.SyncOpenBrowser ?? GoogleSync.OpenInBrowser;
        ProgramDir = services.SyncProgramDir;
        Tokens = services.SyncTokenStore?.Invoke(Path.Combine(dataDir, GoogleSync.TokenFile)) ?? new DpapiTokenStore(Path.Combine(dataDir, GoogleSync.TokenFile));
        Core = new SyncCore(dataDir)
        {
            // D196 A: Leaf's interface language is its own setting; one from another computer reaches it too
            ReadLanguage = () => services.Settings.LoadLanguageChoice(),
            ApplyLanguage = lang => _arrivedLanguage = lang,
            ExtraSettingsFiles = [services.Settings.SettingsPath],
        };
        Settings = new SyncSettings(Path.Combine(dataDir, "sync_settings.json"));
        // S6.83s: the notes centre's folders and 文字核對 files
        var env = services.Notes;
        Notes = new NotesSync(dataDir)
        {
            Roots = env.LoadRoots,
            ReviewDir = env.ReviewDirectory,
            Documents = services.SyncDocuments ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            AddRoot = root =>
            {
                var roots = env.LoadRoots();
                if (!roots.Contains(root, StringComparer.OrdinalIgnoreCase)) env.SaveRoots([.. roots, root]);
            },
        };
        Chats = ChatSync.Create(dataDir, services.ChatData, date => string.Format(shell.T("sync.chats.copy"), date));          // S6.83t
        Handwriting = new HandwritingSync(dataDir, dataDir);          // S6.83v: the glyphsense_* files are in this same folder (D184, D196)
        // S6.83w: the 專案 page's projects, in the same folder it uses (no catalog is made unless projects came from another computer)
        string? leafBase = services.LeafBase, temp = services.TempRoot;
        Projects = new ProjectsSync(dataDir)
        {
            Open = create => leafBase is null || !create && !File.Exists(Path.Combine(leafBase, "catalog", "leaf.sqlite")) ? null
                : Explorer.ExplorerProjects.Open(() => WorkspaceService.Open(leafBase, temp)),
            CopyTitle = (title, at) =>
            {
                string date = DateTimeOffset.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t)
                    ? t.ToLocalTime().ToString("yyyy-MM-dd HHmm", System.Globalization.CultureInfo.InvariantCulture) : at;
                string tail = string.Format(shell.T("sync.chats.copy"), date);
                return (title.Length + tail.Length > leafcore::Leaf.Blocks.NoteStore.MaxTitle ? title[..Math.Max(1, leafcore::Leaf.Blocks.NoteStore.MaxTitle - tail.Length)] : title) + tail;
            },
        };
    }

    /// <summary>S6.83w: the 專案 page's projects.</summary>
    public ProjectsSync Projects { get; }

    /// <summary>S6.83v: the handwriting memory.</summary>
    public HandwritingSync Handwriting { get; }

    /// <summary>S6.83s: the notes sync.</summary>
    public NotesSync Notes { get; }

    /// <summary>S6.83t: Leaf Chat's conversations.</summary>
    public NotesSync Chats { get; }

    /// <summary>The notes open in this program now (read on the UI thread before a sync).</summary>
    private Func<string, NoteOpen> OpenNow(bool chats = false)
    {
        var open = chats ? _shell.OpenChats() : _shell.OpenNotes();
        return path => open.TryGetValue(Path.GetFullPath(path), out var state) ? state : NoteOpen.Closed;
    }

    /// <summary>The notes files of a provider (or of the one a peek keeps).</summary>
    private static ISyncFiles? FilesOf(ISyncProvider provider) => (provider is HeldProvider h ? h.Inner : provider) as ISyncFiles;

    public string DataDir { get; }
    public SyncCore Core { get; }
    public ITokenStore Tokens { get; }
    public Func<string, bool> OpenBrowser { get; }
    public string? ProgramDir { get; }
    /// <summary>The settings as last read (<see cref="Reload"/> reads the file again, e.g. after the Tk version changed it).</summary>
    public SyncSettings Settings { get; private set; }
    public bool Running => _running;
    /// <summary>Delays of the automatic syncs (tests shorten them).</summary>
    public int DebounceDelayMs { get; set; } = DebounceMs;
    public int StartupDelayMs { get; set; } = StartupMs;

    /// <summary>Raised on the UI thread when a sync ended.</summary>
    public event Action<SyncOutcome>? Finished;
    /// <summary>Raised on the UI thread when the settings changed (started, stopped, synced).</summary>
    public event Action? Changed;

    public void Reload() => Settings = new SyncSettings(Settings.FilePath);

    private string T(string key) => _shell.T(key);

    /// <summary>_sync_status_text.</summary>
    public string StatusText()
    {
        var s = Settings;
        if (s.Provider == "none") return T("sync.status.off");
        string where = s.Provider == "folder" ? s.Folder : s.Account.Length > 0 ? s.Account : T("sync.provider.google");
        return string.Format(T("sync.status"), T("sync.provider." + s.Provider) + " - " + where);
    }

    /// <summary>_sync_last_text.</summary>
    public string LastText()
    {
        var s = Settings;
        if (s.LastError.Length > 0) return string.Format(T("sync.last.failed"), Message(s.LastError, withDetail: false));
        if (s.LastSync > 0) return string.Format(T("sync.last"), AppStore.Iso(s.LastSync));
        return T("sync.not_yet");
    }

    /// <summary>sync_message: the text of a code (and the detail on a new line).</summary>
    public string Message(string code, string detail = "", bool withDetail = true)
    {
        string key = "sync.code." + code;
        string text = T(key);
        if (text == key) text = code.Length > 0 && !SyncCore.Messages.ContainsKey(code) && code != "ERROR" ? code : T("sync.failed");
        return withDetail && detail.Length > 0 ? text + "\n" + detail : text;
    }

    /// <summary>The never-synced list, joined as Tk joins it ("、").</summary>
    public string NeverText() => string.Join("、", Enumerable.Range(0, SyncCore.NeverSynced.Count).Select(i => T("sync.never." + i)));

    // ------------------------------------------------------------------ providers
    /// <summary>The client (DSP_GOOGLE_CLIENT, the data folder, the program folder) or null.</summary>
    public GoogleClient? FindClient()
    {
        try { return GoogleSync.FindClient(DataDir, ProgramDir).Client; }
        catch (SyncError) { return null; }
    }

    /// <summary>_sync_provider (NOT_CONFIGURED / GOOGLE_CLIENT_MISSING as SyncError).</summary>
    public ISyncProvider Provider(out IDisposable? http)
    {
        http = null;
        var s = Settings;
        switch (s.Provider)
        {
            case "folder": return new FolderProvider(s.Folder);
            case "google":
                var client = GoogleSync.FindClient(DataDir, ProgramDir).Client;
                var h = GoogleSync.Http(_handler);
                http = h;
                return new GoogleDriveProvider(client, Tokens, h);
            default: throw new SyncError("NOT_CONFIGURED");
        }
    }

    /// <summary>_sync_folder_setup's checks: null when the folder can be used, else the text to show.</summary>
    public string? CheckFolder(string folder)
    {
        if (!Directory.Exists(folder)) return Message("FOLDER_MISSING");
        if (SamePath(folder, DataDir)) return T("sync.folder.own");
        return null;
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    // ------------------------------------------------------------------ consent
    /// <summary>The contents window's save: the categories; <paramref name="start"/> = the consent's 同意: the folder
    /// becomes the provider (Google only after a sign-in), consent_at and no error. UI thread (then
    /// <see cref="Changed"/> and, for a plain save while on, a quiet sync).</summary>
    public void SaveContents(IReadOnlyDictionary<string, bool> categories, bool start, string? folderProvider = null)
    {
        WriteContents(categories, start, folderProvider);
        ContentsSaved(start);
    }

    /// <summary>The file part of <see cref="SaveContents"/> (any thread; raises nothing).</summary>
    public void WriteContents(IReadOnlyDictionary<string, bool> categories, bool start, string? folderProvider = null)
    {
        SyncSettings.Edit(Settings.FilePath, s =>
        {
            foreach (var (k, v) in categories) s.Categories[k] = v;
            if (start)
            {
                if (folderProvider is not null) { s.Provider = "folder"; s.Folder = folderProvider; s.Account = ""; }
                s.ConsentAt = AppStore.UnixNow();
                s.LastError = "";
            }
        });
    }

    /// <summary>The UI part of <see cref="SaveContents"/> (UI thread).</summary>
    public void ContentsSaved(bool start)
    {
        Reload();
        Changed?.Invoke();
        if (!start && Settings.Provider != "none") AfterChange();
    }

    /// <summary>After a sign-in: the token kept (DPAPI; else memory only, and the warning returned), provider google,
    /// the e-mail shown.</summary>
    public string? SignedIn(JsonObject token)
    {
        string? warn = null;
        try { Tokens.Save(token); }
        catch (SyncError e) { warn = Message(e.Code, e.Detail); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warn = Message("TOKEN_STORE_UNAVAILABLE"); }
        string account = token["email"] is JsonValue v && v.TryGetValue(out string? email) ? email : "";
        SyncSettings.Edit(Settings.FilePath, s => (s.Provider, s.Account) = ("google", account));
        Reload();
        Changed?.Invoke();
        return warn;
    }

    /// <summary>google_sync.sign_in in the background.</summary>
    public Task<JsonObject> SignIn(GoogleClient client, CancellationToken cancel) =>
        Task.Run(() =>
        {
            using var http = GoogleSync.Http(_handler);
            return GoogleSync.SignIn(client, http, OpenBrowser, GoogleSync.LoginTimeout, cancel);
        }, CancellationToken.None);

    // ------------------------------------------------------------------ running a sync
    /// <summary>_sync_now: false when sync is off or one is running. The result arrives through <see cref="Finished"/>
    /// (and the returned task).</summary>
    /// <summary>S6.83s (N8 A): the first notes sync, the way the person chose (the rest as usual).</summary>
    public Task<SyncOutcome?> SyncNotesFirst(SyncStart how)
    {
        string backup = BackupFolder(DateTime.Now);
        LastBackup = how == SyncStart.Merge ? null : backup;
        return Run((provider, settings) => Core.SyncOnce(provider, settings, _records.History, _records.Stats, statusOnly: true), quiet: false, how, backup);
    }

    public Task<SyncOutcome?> SyncNow(bool quiet) =>
        Run((provider, settings) => Core.SyncOnce(provider, settings, _records.History, _records.Stats, statusOnly: true), quiet);

    /// <summary>S6.83v (H4 A): the answer to 「另一台電腦清除了手寫記憶，這台也要清除嗎？」 (true: 清除, this computer's files backed up first;
    /// false: 保留, they go up again), then the sync as usual.</summary>
    public Task<SyncOutcome?> SyncHandwritingClear(bool clear)
    {
        string backup = BackupFolder(DateTime.Now);
        LastBackup = clear ? backup : null;
        return Run((provider, settings) => Core.SyncOnce(provider, settings, _records.History, _records.Stats, statusOnly: true), quiet: false, null, backup,
            clear ? HandwritingClear.Clear : HandwritingClear.Keep);
    }

    /// <summary>S6.83r (S4 A): what the other side holds, before the first sync after 訪客模式 (read in the background: the person
    /// just signed in or chose the folder). The code of what went wrong instead.</summary>
    public Task<(SyncPeek? Peek, string? Code, string Detail)> Peek()
    {
        Reload();
        var settings = Settings;
        Release();
        return Task.Run(() =>
        {
            IDisposable? http = null;
            try
            {
                var provider = Provider(out http);
                var remote = provider.Read();
                var peek = Core.Peek(new HeldProvider(provider, remote), settings, _records.History);
                if (Notes.Load().On && provider is ISyncFiles files) peek = peek with { Notes = Notes.Peek(files) };          // S6.83s
                if (Chats.Load().On && provider is ISyncFiles chatFiles) peek = peek with { Chats = Chats.Peek(chatFiles) };          // S6.83t
                if (Projects.Load().On && provider is ISyncFiles projectFiles) peek = peek with { Projects = Projects.Peek(projectFiles) };          // S6.83w
                // the first sync goes on with this very read (one read, then the write: the same requests as a plain sync)
                lock (_heldGate) (_held, _heldHttp) = (new HeldProvider(provider, remote), http);
                http = null;
                return ((SyncPeek?)peek, (string?)null, "");
            }
            catch (SyncError e) { return (null, e.Code, e.Detail); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException or ArgumentException) { return (null, "ERROR", e.GetType().Name); }
            finally { http?.Dispose(); }
        });
    }

    /// <summary>S6.83u (G2 A): what the other side holds, for 刪除雲端上的 Leaf 資料 to say (read in the background: the person pressed it).
    /// The code of what went wrong instead.</summary>
    public Task<(RemoteCounts? Counts, string? Code, string Detail)> CountRemote()
    {
        Reload();
        return Task.Run(() =>
        {
            IDisposable? http = null;
            try
            {
                var provider = Provider(out http);
                var remote = provider.Read();
                int history = (remote?["history"]?["items"] as JsonArray)?.Count ?? 0;
                int notes = 0, chats = 0, projects = 0;
                bool handwriting = false;
                if (provider is ISyncFiles files)
                {
                    notes = Notes.RemoteCount(files);
                    chats = Chats.RemoteCount(files);
                    handwriting = HandwritingSync.RemoteHas(files);          // S6.83v
                    projects = ProjectsSync.RemoteCount(files);          // S6.83w
                }
                return ((RemoteCounts?)new RemoteCounts(remote is not null, history, notes, chats, handwriting, projects), (string?)null, "");
            }
            catch (SyncError e) { return (null, e.Code, e.Detail); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException or ArgumentException) { return (null, "ERROR", e.GetType().Name); }
            finally { http?.Dispose(); }
        });
    }

    private readonly object _heldGate = new();
    private HeldProvider? _held;
    private IDisposable? _heldHttp;

    /// <summary>The read of <see cref="Peek"/> not used (取消): its connection closed.</summary>
    public void Release()
    {
        lock (_heldGate)
        {
            _heldHttp?.Dispose();
            (_held, _heldHttp) = (null, null);
        }
    }

    /// <summary>A provider whose first read is the one already made.</summary>
    private sealed class HeldProvider(ISyncProvider inner, JsonObject? remote) : ISyncProvider
    {
        private bool _read;
        public ISyncProvider Inner => inner;
        public string Name => inner.Name;
        public JsonObject? Read()
        {
            if (_read) return inner.Read();
            _read = true;
            return remote;
        }
        public void Write(JsonObject payload) => inner.Write(payload);
        public void DeleteRemote() => inner.DeleteRemote();
    }

    /// <summary>S6.83r: where 只用雲端的 / 只用這台的 put what they replace (never deleted): the data folder's <c>_to_delete\sync-time</c>.</summary>
    public string BackupFolder(DateTime now) => Path.Combine(DataDir, "_to_delete", "sync-" + now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The backup of the last first sync that replaced something (tests, the message).</summary>
    public string? LastBackup { get; private set; }

    /// <summary>S6.83r (S4 A): the first sync after 訪客模式, the way the person chose.</summary>
    public Task<SyncOutcome?> SyncFirst(SyncStart how)
    {
        string backup = BackupFolder(DateTime.Now);
        LastBackup = how == SyncStart.Merge ? null : backup;
        return Run((provider, settings) => Core.SyncFirst(provider, settings, _records.History, _records.Stats, how, backup), quiet: false, how, backup);
    }

    /// <summary>S6.83r: true while the person chooses how the first sync goes: no automatic sync meanwhile (it would merge without asking).</summary>
    public bool Choosing { get; set; }

    private Task<SyncOutcome?> Run(Func<ISyncProvider, SyncSettings, SyncReport> sync, bool quiet, SyncStart? notesHow = null, string? notesBackup = null,
        HandwritingClear handwriting = HandwritingClear.Ask)
    {
        if (quiet && Choosing) return Task.FromResult<SyncOutcome?>(null);
        Reload();
        if (Settings.Provider == "none" || _running || _disposed || _stopping) return Task.FromResult<SyncOutcome?>(null);
        _running = true;
        Changed?.Invoke();          // ACCOUNT_MENU A2: the account row shows 正在同步
        var settings = Settings;
        string beforeLang = _shell.LanguageChoice;
        Notes.Open = OpenNow();
        Chats.Open = OpenNow(chats: true);
        var unsavedProjects = _shell.UnsavedProjectNotes();          // S6.83w (P6 A)
        Projects.Unsaved = () => unsavedProjects;
        string backupNotes = Path.Combine(notesBackup ?? BackupFolder(DateTime.Now), "notes");
        _arrivedLanguage = null;
        var task = Task.Run(() =>
        {
            IDisposable? http = null;
            try
            {
                ISyncProvider provider;
                lock (_heldGate)
                {
                    if (_held is { } held) (provider, http, _held, _heldHttp) = (held, _heldHttp, null, null);
                    else provider = Provider(out http);
                }
                var report = sync(provider, settings);
                // S6.83s: then the notes, when ticked (N8 A: a first one with notes on both sides waits for the person)
                bool wait = false;
                NotesReport? Kind(NotesSync kind, string backup)
                {
                    if (!kind.Load().On || FilesOf(provider) is not { } files) return null;
                    bool ask = !kind.Load().Started && NotesSync.NeedsAsk(kind.Peek(files));
                    if (notesHow is null && ask) { wait = true; return null; }
                    // the choice is only for what is on both sides (only one side has any: they are simply put together)
                    return kind.Sync(files, backup, ask ? notesHow ?? SyncStart.Merge : SyncStart.Merge);
                }
                var notes = Kind(Notes, backupNotes);
                var chats = Kind(Chats, Path.Combine(Path.GetDirectoryName(backupNotes)!, "chats"));          // S6.83t (C7 A: the same question)
                if (chats is not null) DuplexScanPDF.Shell.UI.HomeChat.HomeChatViewModel.RaiseMemoryChanged();          // S6.LH4: the memory may have come too
                // S6.83v (H6 A: no question, row by row; H4 A: another computer's 清除 is asked about first)
                var hw = Handwriting.Load().On && FilesOf(provider) is { } hwFiles
                    ? Handwriting.Sync(hwFiles, Path.GetDirectoryName(backupNotes)!, handwriting) : null;
                // S6.83w (P7 A: a first one with projects on both sides waits for the person, like the notes)
                ProjectsReport? projects = null;
                if (Projects.Load().On && FilesOf(provider) is { } pFiles)
                {
                    bool askProjects = !Projects.Load().Started && Projects.Peek(pFiles).NeedsAsk;
                    if (notesHow is null && askProjects) wait = true;
                    else projects = Projects.Sync(pFiles, askProjects ? notesHow ?? SyncStart.Merge : null, Path.GetDirectoryName(backupNotes)!);
                }
                return new SyncOutcome(report, null, "", quiet, notes, wait, chats, hw, projects);
            }
            catch (SyncError e) { return new SyncOutcome(null, e.Code, e.Detail, quiet); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException or ArgumentException or NotSupportedException or FormatException)
            {
                return new SyncOutcome(null, "ERROR", e.GetType().Name, quiet);
            }
            finally { http?.Dispose(); }
        }).ContinueWith(t =>
        {
            // anything unexpected still ends the sync (and says so) instead of leaving it running
            var outcome = t.IsCompletedSuccessfully ? t.Result
                : new SyncOutcome(null, "ERROR", t.Exception?.GetBaseException().GetType().Name + ": " + t.Exception?.GetBaseException().Message, quiet);
            Dispatcher.UIThread.Post(() => Finish(outcome, beforeLang));
            return (SyncOutcome?)outcome;
        }, TaskScheduler.Default);
        _current = task;
        return task;
    }

    private void Finish(SyncOutcome outcome, string beforeLang)
    {
        _running = false;
        if (_disposed) return;
        if (outcome.Code is { } code)
        {
            Reload();
            Settings.LastError = code;
            try { Settings.SaveStatus(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        else
        {
            Reload();
            if (outcome.Report!.Changed.Contains("settings") && _arrivedLanguage is { } lang && lang != beforeLang)
                _shell.SetLanguage(lang);
            if (outcome.Report.Changed.Contains("history")) _records.RaiseHistoryChanged();
            if (outcome.Notes is { } n && n.Wrote) _shell.NotesArrived();          // S6.83s; R3 check fix: joined too
            if (outcome.Chats is { } c && c.Wrote) _shell.ChatsArrived(c);          // S6.83t; R3 check fix: joined too (the computer that joined)
            if (outcome.Projects is { } pr && pr.Projects + pr.Notes + pr.Files + pr.Copies + pr.PutAway > 0) _shell.ProjectsArrived();          // S6.83w
        }
        Changed?.Invoke();
        Finished?.Invoke(outcome);
    }

    /// <summary>_sync_after_change: one quiet sync a few seconds after an export or a history change.</summary>
    public void AfterChange() => Schedule(DebounceDelayMs);

    /// <summary>_sync_startup: one quiet sync shortly after start, only when sync is on.</summary>
    public void Startup() => Schedule(StartupDelayMs);

    /// <summary>Waits with Task.Delay on the UI thread (a DispatcherTimer would do, but the headless test platform
    /// does not run those); a newer request replaces a waiting one.</summary>
    private async void Schedule(int ms)
    {
        if (_disposed || Settings.Provider == "none") return;
        _wait?.Cancel();
        var wait = _wait = new CancellationTokenSource();
        try { await Task.Delay(ms, wait.Token); }
        catch (TaskCanceledException) { return; }
        if (!ReferenceEquals(_wait, wait) || _disposed) return;
        _wait = null;
        // ACCOUNT_MENU A7: a change made while a sync runs is not lost: the sync waits for that one to end
        if (_running) { Schedule(ms); return; }
        _ = SyncNow(quiet: true);
    }

    /// <summary>Whether an automatic sync is waiting (tests).</summary>
    public bool Scheduled => _wait is not null;

    // ------------------------------------------------------------------ stop
    /// <summary>_sync_stop with an answer (true = also delete the sync file, false = keep it): Google revokes the token
    /// and deletes the local token. Returns the steps that did not finish. Runs in the background.</summary>
    public Task<IReadOnlyList<string>> Stop(bool deleteRemote)
    {
        Reload();
        var s = Settings;
        if (s.Provider == "none") return Task.FromResult<IReadOnlyList<string>>([]);
        _wait?.Cancel();
        _wait = null;
        _stopping = true;
        string provider = s.Provider;
        var running = _current;
        return Task.Run(() =>
        {
            var errors = new List<string>();
            // a sync still running saves its settings at the end: let it finish first (SyncNow's task never faults)
            running?.Wait();
            IDisposable? http = null;
            try
            {
                var p = Provider(out http);
                // S6.83u (G2 A): every Leaf file there (notes, conversations, ...), whatever this computer syncs
                if (deleteRemote && p is ISyncFiles files) files.RemoveAll();
                if (p is GoogleDriveProvider g) errors.AddRange(g.Disconnect(deleteRemote));
                else if (deleteRemote) p.DeleteRemote();
            }
            catch (SyncError e) { errors.Add(e.Code); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { errors.Add(e.GetType().Name); }
            finally { http?.Dispose(); }
            if (provider == "google")
            {
                try { Tokens.Delete(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors.Add("TOKEN_DELETE:" + e.GetType().Name); }
            }
            try { Notes.Forget(); Chats.Forget(); Handwriting.Forget(); Projects.Forget(); }          // S6.83s, S6.83t, S6.83v: signing in again is a first sync of them again
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors.Add("NOTES_STATE:" + e.GetType().Name); }
            try { new SyncSettings(s.FilePath) { Provider = "none", Account = "", LastError = "" }.Save(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors.Add("SETTINGS_SAVE:" + e.GetType().Name); }
            Dispatcher.UIThread.Post(() =>
            {
                _stopping = false;
                Settings = new SyncSettings(s.FilePath);
                Changed?.Invoke();
            });
            return (IReadOnlyList<string>)errors;
        });
    }

    public void Dispose()
    {
        Release();
        _disposed = true;
        _wait?.Cancel();
        _wait = null;
    }
}
