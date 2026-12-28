extern alias leafcore;

using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;
using leafcore::Leaf.Bridge;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Chat;

/// <summary>S6.34 (H1-H6 A): the window's side of the bridge to Leaf Chat: the switch, the pairing, the projects' permissions, what
/// the window shows, and opening a page when the person is not busy. While it is off there is no pipe, and nothing is opened
/// for it. The properties and <see cref="Changed"/> are the UI thread's.</summary>
public sealed partial class ChatBridge : IDisposable
{
    public static readonly TimeSpan Soon = TimeSpan.FromDays(3);
    /// <summary>The pairing's file in the settings folder.</summary>
    public const string PairingFile = "chat_bridge.bin";

    private readonly ShellViewModel _vm;
    private readonly ShellServices _services;
    private readonly SemaphoreSlim _turn = new(1);
    private readonly Timer _tick;
    private BridgeStore? _store;
    private BridgeHost? _host;
    private TaskCompletionSource<bool>? _answer;
    private bool? _on;
    private long _tidied, _looked;
    private string _reviews = "";
    private volatile bool _disposed;

    internal ChatBridge(ShellViewModel vm, ShellServices services)
    {
        (_vm, _services) = (vm, services);
        // a pool timer: the code's two minutes, and once an hour what is too old
        _tick = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
        vm.Prefs.Changed += UiChanged;
        vm.LanguageChanged += UiChanged;
    }

    public event Action? Changed;

    [SupportedOSPlatformGuard("windows")]
    private static bool Windows => OperatingSystem.IsWindows();

    /// <summary>There is a Leaf folder and a pipe name.</summary>
    public bool Available => _services is { LeafBase: not null, ChatPipe: not null } && Windows;
    /// <summary>The switch.</summary>
    public bool On => _on ??= Available && _services.Settings.LoadChatBridge() == true;
    /// <summary>It was turned on at least once: the 紀錄 page then shows what Leaf Chat did.</summary>
    public bool Used => Available && _services.Settings.LoadChatBridge() is not null;
    public bool Busy { get; private set; }
    /// <summary>Why it does not work (a text), or null.</summary>
    public string? Error { get; private set; }
    public int Connected => Windows ? _host?.Connected ?? 0 : 0;
    public ClientInfo? PairedWith => Windows ? _host?.Paired?.Client : null;
    /// <summary>The code to type in Leaf Chat, while it can be used.</summary>
    public string? Code { get; private set; }
    /// <summary>The program that asks to connect, until the person answers.</summary>
    public ClientInfo? Asking { get; private set; }
    public IReadOnlyList<BridgeProject> Projects { get; private set; } = [];
    /// <summary>The projects whose 30 days end within three days.</summary>
    public IReadOnlyList<BridgeProject> Ending => [.. Projects.Where(p => p.Until is { } t && t - DateTimeOffset.UtcNow < Soon)];

    /// <summary>The view's part (tests give their own): the person works at something now; the selected text of the open note.</summary>
    internal Func<bool>? PersonBusy { get; set; }
    internal Func<(Guid Block, int Start, int End, string Text)?>? Selection { get; set; }
    /// <summary>The settings page shows this section.</summary>
    internal event Action? Requested;

    public void ShowSettings()
    {
        _vm.Navigate(ShellViewModel.SettingsKey);
        Requested?.Invoke();
    }

    private string T(string key) => _vm.T(key);

    private void Raise()
    {
        if (!_disposed) Changed?.Invoke();
    }

    private void Post(Action a) => Dispatcher.UIThread.Post(() => { if (!_disposed) a(); });

    // ------------------------------------------------------------------ on and off (H1 A)

    /// <summary>The program started.</summary>
    internal void Startup()
    {
        if (On) _ = TurnOn();
        else if (Used) _ = Task.Run(() => WithStore(s => s.Tidy()));
    }

    /// <summary>Off: everybody is cut off at once; the pairing and the permissions stay.</summary>
    public async Task SetOn(bool on)
    {
        if (_disposed || !Available || on == On) return;
        try { _services.Settings.SaveChatBridge(on); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Record(e, fileSystemOperation: true);
            _vm.Say(T("error.write"));
            // turning it off works all the same, until the next start
            if (on)
            {
                Raise();
                return;
            }
        }
        _on = on;
        if (on) await TurnOn();
        else await TurnOff();
    }

    private async Task TurnOn()
    {
        Busy = true;
        Error = null;
        Raise();
        await _turn.WaitAsync();
        try
        {
            if (_disposed || !On || _host is not null) return;
            string leaf = _services.LeafBase!, pipe = _services.ChatPipe!;
            BridgeHost? host = null;
            var opened = await Task.Run(() =>
            {
                ClearToolFolders(leaf);
                var store = Explorer.ExplorerProjects.Open(() => BridgeStore.Open(leaf, null, ShellServices.PageTools));
                if (Windows && store.Ok) host = new BridgeHost(store.Value, new Port(this), Pairings(), pipe, uploads: Uploads(leaf));
                return store;
            });
            if (!opened.Ok)
            {
                Error = string.Format(CultureInfo.InvariantCulture, T("chat.error.open"), opened.Failure!.Error.Code);
                return;
            }
            if (_disposed || !On || host is null || !Windows)
            {
                opened.Value.Dispose();
                return;
            }
            (_store, _host, _tidied) = (opened.Value, host, 0);
            host.Changed += () => Post(() => HostChanged(host));
            host.Wrote += () => Post(() =>
            {
                _ = Recount();
                _ = _vm.Projects?.ChatWrote();
            });
            host.Ended += (request, status, error) => Post(() => RequestEnded(request, status, error));
            host.Start();
            _tick.Change(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }
        finally
        {
            _turn.Release();
            Busy = false;
            Raise();
        }
        await Reload();
    }

    private async Task TurnOff()
    {
        Answer(false);
        ForgetTranslation();
        var (host, store) = (_host, _store);
        (_host, _store, Code, Error, Projects) = (null, null, null, null, []);
        _tick.Change(Timeout.Infinite, Timeout.Infinite);
        Raise();
        var ended = Task.Run(() => End(host, store));      // at once, whatever else goes on
        await _turn.WaitAsync();                           // the next 開 waits for the old pipe
        try { await ended; }
        finally { _turn.Release(); }
    }

    private static void End(BridgeHost? host, BridgeStore? store)
    {
        if (Windows) host?.Dispose();
        store?.Dispose();
    }

    private void HostChanged(BridgeHost host)
    {
        if (_host != host || !Windows) return;
        Error = host.State switch { BridgeState.InUse => T("chat.error.in_use"), BridgeState.Failed => T("chat.error.pipe"), _ => null };
        if (!host.PairingOpen) Code = null;
        Raise();
    }

    private void Tick()
    {
        if (_disposed || !Windows || _host is not { } host || _store is not { } store) return;
        if (Code is not null && !host.PairingOpen) Post(() => HostChanged(host));
        long now = Environment.TickCount64;
        if (now - _looked >= 5000)
        {
            // S6.36 (K5 A): an extraction's results come without a call of Leaf Chat
            _looked = now;
            try
            {
                if (store.Reviews() is { Ok: true } r && Interlocked.Exchange(ref _reviews, r.Value) != r.Value) Post(() => _ = Recount());
            }
            catch (ObjectDisposedException) { return; }
        }
        if (_tidied != 0 && now - _tidied < 3_600_000) return;
        _tidied = now;
        try { store.Tidy(); }
        catch (ObjectDisposedException) { return; }
        Post(() => _ = Reload());
    }

    // ------------------------------------------------------------------ pairing (H2 A)

    /// <summary>S6.38 (U2 A): beside the projects folder (%LOCALAPPDATA%\Leaf Studio\bridge-uploads); what was left there goes now. Null when it
    /// cannot be made: Leaf Chat then cannot send pictures and PDFs.</summary>
    private static ChatUploads? Uploads(string leaf)
    {
        try { return new ChatUploads(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(leaf))!, UploadFolder), ChatPictures.Decodes); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Record(e, fileSystemOperation: true);
            return null;
        }
    }

    internal const string UploadFolder = "bridge-uploads";

    private IPairingStore Pairings() => _services.ChatPairing?.Invoke() ?? new PairingStore(Path.Combine(_services.Settings.DataDirectory, PairingFile));

    public void BeginPairing()
    {
        if (_host is not { } host || !Windows || Asking is not null) return;
        Code = host.BeginPairing();
        Raise();
    }

    public void EndPairing()
    {
        if (Windows) _host?.EndPairing();
        Code = null;
        Raise();
    }

    /// <summary>允許 or 不允許.</summary>
    public void Answer(bool yes) => _answer?.TrySetResult(yes);

    private async Task<bool> Ask(ClientInfo client, CancellationToken cancel)
    {
        if (_disposed || !On || Asking is not null) return false;
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = cancel.Register(() => answer.TrySetResult(false));
        (_answer, Asking, Code) = (answer, client, null);
        await Reload();              // how many projects it would see
        try { return await answer.Task && !_disposed; }
        finally
        {
            (_answer, Asking) = (null, null);
            Raise();
        }
    }

    /// <summary>What the other program says it is (the contract takes only a few names and plain version numbers).</summary>
    public static string NameOf(ClientInfo client) => client.Name + " " + client.Version;

    // ------------------------------------------------------------------ permissions (H3 A)

    /// <summary>Reads the projects again.</summary>
    public async Task Reload()
    {
        if (_store is { } store)
        {
            var all = await Try(() => store.Projects());
            if (all.Ok && _store == store) Projects = all.Value;
        }
        Raise();
        if (_store is not null) await Recount();
    }

    private static Task<Result<T>> Try<T>(Func<Result<T>> call) => Task.Run(() =>
    {
        try { return call(); }
        catch (ObjectDisposedException) { return Result<T>.Fail(LeafErrors.RegistryNotFound, "closed"); }       // turned off meanwhile
    });

    private async Task Change(Func<BridgeStore, Result<bool>> change)
    {
        if (_store is not { } store) return;
        var done = await Try(() => change(store));
        if (!done.Ok && _store == store) _vm.Say(string.Format(CultureInfo.InvariantCulture, T("chat.error.change"), done.Failure!.Error.Code));
        await Reload();
    }

    public Task SetRead(ProjectId project, bool on) => Change(s => s.SetRead(project, on));
    public Task SetWrite(ProjectId project, bool on) => Change(s => s.SetWrite(project, on));
    public Task SetCloud(ProjectId project, bool on) => Change(s => s.SetCloud(project, on));

    /// <summary>延長 30 天, for every project that ends soon.</summary>
    public Task Renew()
    {
        var ending = Ending;
        return Change(s =>
        {
            foreach (var p in ending)
                if (s.SetRead(p.Id, true) is { Ok: false } failed) return failed;
            return Result<bool>.Success(true);
        });
    }

    /// <summary>The projects below one, which are opened with it.</summary>
    public IReadOnlyList<BridgeProject> Below(BridgeProject project)
    {
        int at = Projects.ToList().FindIndex(p => p.Id == project.Id);
        return at < 0 ? [] : [.. Projects.Skip(at + 1).TakeWhile(p => p.Depth > project.Depth)];
    }

    /// <summary>全部撤銷, also while it is off.</summary>
    public async Task RevokeAll()
    {
        if (_disposed || !Available) return;
        Answer(false);
        ForgetTranslation();
        Code = null;
        bool ok;
        await _turn.WaitAsync();         // not while it is being turned on with the old pairing
        try
        {
            var host = _host;
            ok = await Task.Run(() =>
            {
                if (host is not null && Windows && host.RevokeAll()) return true;
                // off, or turned off meanwhile
                bool done = WithStore(s => s.RevokeAll());
                try { Pairings().Delete(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { done = false; }
                return done;
            });
        }
        finally { _turn.Release(); }
        if (_disposed) return;
        _vm.Say(T(ok ? "chat.revoked" : "chat.revoke_failed"));
        await Reload();
    }

    // ------------------------------------------------------------------ what waits for the person (S6.35 Q3, Q4 A)

    private int _count;

    /// <summary>The drafts, proposals, artifacts and extractions to decide, and the drafts and artifacts of the last 30 days that were not kept; null: they cannot be read.</summary>
    public IReadOnlyList<BridgeWaiting>? Waiting { get; private set; } = [];
    /// <summary>How many wait, for the label.</summary>
    public int ToDecide => Waiting?.Count(w => !w.Archived) ?? 0;

    /// <summary>Reads them again, also while it is off.</summary>
    public async Task Recount()
    {
        int turn = ++_count;
        IReadOnlyList<BridgeWaiting>? rows = [];
        bool ok = await Task.Run(() => Again(s =>
        {
            var all = s.Waiting();
            if (all.Ok) rows = all.Value;
            return all;
        }));
        if (_disposed || turn != _count) return;            // a later one knows better
        Waiting = ok ? rows : null;
        Raise();
    }

    /// <summary>Once more when the open store was closed meanwhile (停止).</summary>
    private bool Again<T>(Func<BridgeStore, Result<T>> call)
    {
        var had = _store;
        return WithStore(call) || had is not null && had != _store && !_disposed && WithStore(call);
    }

    /// <summary>Something was decided on the 專案 page.</summary>
    internal void PersonDecided()
    {
        if (On && !_disposed) _ = Recount();
    }

    /// <summary>The note, with the proposal beside it; the artifact's text; the extraction's results.</summary>
    public void Show(BridgeWaiting w)
    {
        if (w.Artifact is { } artifact) _vm.ShowProjectItem(w.Project.Value, "artifact.view", artifact);
        else if (w.Run is { } run) _vm.ShowProjectItem(w.Project.Value, "run", run);
        else _vm.ShowProjectItem(w.Project.Value, "note", w.Note.Value, w.Proposal);
    }

    /// <summary>取回: the draft or the artifact waits again.</summary>
    public async Task Restore(BridgeWaiting w)
    {
        if (!await Task.Run(() => Again(s => w.Artifact is { } a ? s.Restore(new ArtifactId(a)) : s.Restore(w.Note)))) _vm.Say(T("chat.waiting.restore_failed"));
        await Recount();
        _ = _vm.Projects?.ChatWrote();
    }

    /// <summary>S6.36 (K5 A): the page's database, opened with its local worker when it was not yet, makes the snapshot.</summary>
    private async Task<Result<ArtifactId>> Snapshot(ProjectId project, SourceId source, CancellationToken cancel)
    {
        var service = await Dispatcher.UIThread.InvokeAsync(() => _disposed || !On ? Task.FromResult<WorkspaceService?>(null) : _vm.OpenProjects());
        if (service is null) return Result<ArtifactId>.Fail(LeafErrors.ToolUnavailable, "closed");
        return await Try(() => service.Extraction.PrepareForChat(project, source, cancel) is var made && made.Ok ? Result<ArtifactId>.Success(made.Value.Id) : Result<ArtifactId>.Fail(made.Failure!));
    }

    // ------------------------------------------------------------------ the record (H6 A)

    /// <summary>For the 紀錄 page, the newest first; null: it cannot be read.</summary>
    public Task<IReadOnlyList<BridgeLogRow>?> Log() => Task.Run(() =>
    {
        IReadOnlyList<BridgeLogRow>? rows = [];
        bool ok = WithStore(s =>
        {
            s.Tidy();
            var log = s.Log(500);
            if (log.Ok) rows = log.Value;
            return log;
        });
        return ok ? rows : null;
    });

    /// <summary>S6.39 (S5 A): the Skills Leaf Chat sees in a project, away from the window; null: they cannot be read now.</summary>
    public Task<ChatSkillList?> Skills(ProjectId project) => Task.Run(() =>
    {
        ChatSkillList? found = null;
        bool ok = WithStore(s =>
        {
            var r = s.Skills(project);
            if (r.Ok) found = r.Value;
            return r;
        });
        return ok ? found : null;
    });

    // ------------------------------------------------------------------ the terminal's folder (S6.40)

    /// <summary>S6.40 (W2 A): 在終端機開啟 is shown: the bridge is on, Leaf Chat is paired, and it may read this project now.</summary>
    public bool CanOffer(ProjectId project) => Windows && On && PairedWith is not null && Projects.Any(p => p.Id == project && p.Readable);

    /// <summary>S6.40 (W4 A): the paired Leaf Chat is connected now.</summary>
    public bool OfferReachable => Connected > 0;

    /// <summary>S6.40: the folder checked, away from the window; nothing is sent.</summary>
    public Task<WorkdirOffer> CheckWorkdir(ProjectId project, RootId root, string relative) => OnHost(project, root, relative, send: false);

    /// <summary>S6.40 (W3 A): after 交給 Leaf Chat.</summary>
    public Task<WorkdirOffer> OfferWorkdir(ProjectId project, RootId root, string relative) => OnHost(project, root, relative, send: true);

    private Task<WorkdirOffer> OnHost(ProjectId project, RootId root, string relative, bool send)
    {
        var none = new WorkdirOffer(WorkdirResult.NotConnected);
        if (!Windows || _host is not { } host) return Task.FromResult(none);
        return Task.Run(async () =>
        {
            if (!Windows) return none;
            try { return send ? await host.OfferWorkdir(project, root, relative).ConfigureAwait(false) : host.CheckWorkdir(project, root, relative); }
            catch (ObjectDisposedException) { return none; }          // turned off meanwhile
        });
    }

    /// <summary>With the open store, or while it is off with one for this call; a database that does not exist is not made.</summary>
    private bool WithStore<T>(Func<BridgeStore, Result<T>> call)
    {
        try
        {
            if (_store is { } open) return call(open).Ok;
            string leaf = _services.LeafBase!;
            if (!File.Exists(Path.Combine(leaf, "catalog", "leaf.sqlite"))) return true;
            var opened = Explorer.ExplorerProjects.Open(() => BridgeStore.Open(leaf, null, ShellServices.PageTools));
            if (!opened.Ok) return false;
            using var store = opened.Value;
            return call(store).Ok;
        }
        catch (ObjectDisposedException) { return false; }
    }

    // ------------------------------------------------------------------ what the window shows, and opening a page (H4, H5 A)

    private void UiChanged()
    {
        if (Connected > 0 && Windows) _host?.UiChanged(View());
    }

    private StudioView View()
    {
        var theme = Application.Current?.ActualThemeVariant;
        Guid? project = null, note = null;
        SelectedText? selected = null;
        bool dirty = false;
        if (_vm.CurrentKey == ShellViewModel.ProjectsKey && _vm.Projects is { Project: { } p } page)
        {
            project = p.Id.Value;
            if (page.Tab == 2 && page.OpenNote is { } open)
            {
                (note, dirty) = (open.Id.Value, page.NoteDirty);
                if (Selection?.Invoke() is { } s) selected = new SelectedText(s.Block, s.Start, s.End, s.Text);
            }
        }
        return new StudioView(_vm.CurrentKey, _vm.CurrentItem.Label, project, note, dirty, selected, theme == ThemeVariant.Dark, _vm.Language == ShellText.Zh ? "zh-Hant-TW" : UiLanguages.Find(_vm.Language)?.V10Code ?? "en",
            _vm.Prefs.LargeText, LeafColors.For(theme, _vm.Prefs.Palette).ToDictionary(c => Kebab(c.Key), c => $"#{c.Value.R:X2}{c.Value.G:X2}{c.Value.B:X2}"));
    }

    private static string Kebab(string token) =>
        string.Concat(token.Select((c, i) => char.IsUpper(c) ? (i == 0 ? "" : "-") + char.ToLowerInvariant(c) : c.ToString()));

    /// <summary>Something is not saved, or work goes on. Only looks (AllNotesViewModel.HoldsOpen would end the pen's stroke).</summary>
    private bool WorkGoesOn() =>
        _vm.Collection?.Busy == true || _vm.Repair?.Busy == true || _vm.Edit?.PdfTools?.Busy == true || _vm.Report?.Busy == true
        || _vm.Restore is { } r && (r.Busy || r.BackgroundRemovalInProgress) || _vm.Translate is { } t && (t.Busy || t.HasUnsaved)
        || _vm.Projects is { } p && (p.Busy || p.NoteDirty || p.AudioPlaying || p.AskingArchive is not null || p.AskingLaunch || p.ExtractAsking != DuplexScanPDF.Shell.UI.Projects.ExtractAsk.None
            || p.AskingCancelSource is not null || p.WorkdirAsking || p.AskingWorker || p.Asking != DuplexScanPDF.Shell.UI.Projects.FlowAsk.None || p.ConfirmingWritable || p.Renaming
            || p.FilesIfMade is { } f && Holds(f))
        || _vm.Explorer is { } e && Holds(e)
        || _vm.EditorHolds          // S6.62
        || _vm.Notes is { } n && (n.Import is { IsBusy: true } || n.Exchange is { IsBusy: true }
            || n.Detail is { } d && (d.IsRecording || d.HasUnsavedInk || d.IsEditing || d.IsSaving || d.InkEditor is { IsSaving: true }));

    /// <summary>S6.41 (after agy's review): 檔案總管 copies or moves, or asks something in the page.</summary>
    private static bool Holds(Explorer.ExplorerViewModel e) => e.Working > 0 || e.AskingDelete is not null || e.AskingConflict is not null || e.AskingGrant is not null
        || e.AskingRun is not null || e.Renaming is not null || e.AskingSource is not null || e.AskingUnsource is not null;

    private bool Open(string page, Guid? project, string? kind, Guid item, string name)
    {
        if (_disposed || !On || Asking is not null || Pending is not null || Code is not null || WorkGoesOn() || PersonBusy?.Invoke() != false) return false;
        if (project is { } id) _vm.ShowProjectItem(id, kind, item);
        else _vm.Navigate(page);
        _vm.Say(string.Format(CultureInfo.InvariantCulture, T("chat.opened"), name.Length > 0 ? name : _vm.CurrentItem.Label));
        return true;
    }

    private sealed class Port(ChatBridge chat) : IStudioPort
    {
        public Task<StudioView> View(CancellationToken cancel) => Dispatcher.UIThread.InvokeAsync(chat.View, DispatcherPriority.Background, cancel).GetTask();

        public Task<bool> Open(string page, Guid? project, string? kind, Guid item, string name, CancellationToken cancel) =>
            Dispatcher.UIThread.InvokeAsync(() => chat.Open(page, project, kind, item, name), DispatcherPriority.Background, cancel).GetTask();

        public FileText? Read(ContentItem file, CancellationToken cancel) => chat._vm.Texts?.ReadText(file, cancel) is { } t ? new FileText(t.Text, t.Whole) : null;

        public leafcore::Leaf.Search.TextCache? Texts => chat._vm.Texts is { On: true } texts ? texts.Cache : null;

        public Task<Result<ArtifactId>> Snapshot(ProjectId project, SourceId source, CancellationToken cancel) => chat.Snapshot(project, source, cancel);

        public Task<Result<FolderListing>> Files(ProjectId project, RootId root, string folder, CancellationToken cancel) => chat.Ask(s => s.ChatFiles.List(project, root, folder));

        public Task<Result<IReadOnlyList<ChatFileStep>>> Plan(ProjectId project, IReadOnlyList<ChatFileAsk> asks, CancellationToken cancel) => chat.Ask(s => s.ChatFiles.Plan(project, asks));

        public Task<Result<ChatExport>> PlanExport(ProjectId project, NoteId note, string format, RootId root, string subfolder, CancellationToken cancel) =>
            chat.Ask(s => s.ChatFiles.PlanExport(project, note, format, root, subfolder));

        public Task<bool> Confirm(ChatRequest request, CancellationToken cancel) => chat.Confirm(request, cancel);

        public Task<Result<ChatCarried>> Carry(ChatRequest request, Func<bool> still) => chat.Carry(request, still);

        public Task<bool> Ask(ClientInfo client, CancellationToken cancel) => Dispatcher.UIThread.InvokeAsync(() => chat.Ask(client, cancel));

        public Task<TranslateAnswer> PrepareTranslation(ProjectId project, ContentItem source, Guid caller, CancellationToken cancel) => chat.PrepareTranslation(project, source, caller, cancel);

        public Task<TranslateState> TranslationState(ProjectId project, Guid caller, CancellationToken cancel) => chat.TranslationState(project, caller, cancel);

        public Task<Result<Stream>> RemoveBackground(ProjectId project, SourceId source, CancellationToken cancel) => chat.RemoveBackground(project, source, cancel);

        public Task<Result<Stream>> MergePdf(ProjectId project, IReadOnlyList<SourceId> sources, CancellationToken cancel) => chat.MergePdf(project, sources, cancel);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _vm.Prefs.Changed -= UiChanged;
        _vm.LanguageChanged -= UiChanged;
        _tick.Dispose();
        Answer(false);
        var (host, store) = (_host, _store);
        (_host, _store) = (null, null);
        // closing the window does not wait for a long search
        if (store is not null) Task.Run(() => End(host, store)).Wait(TimeSpan.FromSeconds(1));
    }
}

/// <summary>The pairing in a file of its own, encrypted by Windows for this user. Google's sign-in is another file, which is
/// neither read nor changed here.</summary>
internal sealed class PairingStore(string path) : IPairingStore
{
    public Pairing? Load()
    {
        try
        {
            if (new DpapiTokenStore(path).Load() is not { } o || Convert.FromBase64String((string)o["key"]!) is not { Length: 32 } key) return null;
            return new Pairing(Guid.Parse((string)o["id"]!), key, new ClientInfo((string)o["name"]!, (string)o["version"]!, (string)o["host"]!),
                DateTimeOffset.Parse((string)o["at"]!, CultureInfo.InvariantCulture));
        }
        catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException) { return null; }
    }

    public void Save(Pairing pairing)
    {
        try
        {
            new DpapiTokenStore(path).Save(new JsonObject
            {
                ["id"] = pairing.Id.ToString("D"), ["key"] = Convert.ToBase64String(pairing.Key), ["name"] = pairing.Client.Name, ["version"] = pairing.Client.Version,
                ["host"] = pairing.Client.HostKind, ["at"] = pairing.At.ToString("O", CultureInfo.InvariantCulture),
            });
        }
        catch (Exception e) when (e is SyncError or System.Security.Cryptography.CryptographicException) { throw new IOException("The pairing cannot be kept.", e); }
    }

    public void Delete() => new DpapiTokenStore(path).Delete();
}
