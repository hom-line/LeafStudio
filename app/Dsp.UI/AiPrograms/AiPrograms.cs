extern alias leafcore;

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using DuplexScanPDF.Dsp;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

/// <summary>A program on this computer that can be docked beside (and maybe connected), as the settings page lists it.</summary>
public sealed record AiAppRow(string Id, string Name, string Exe, bool Running, bool Pinned);

/// <summary>S6.82c: a program as the computer sees it (LeafStem's AiProgramFacts). <see cref="App"/>: when Leaf can dock beside it.</summary>
public sealed record AiSeenProgram(string Id, string Name, bool Cli, bool Mine, string Exe, int Count, double? Cpu, long? Memory, DateTimeOffset? Started, bool Unreadable,
    IReadOnlyList<string> PairNames, AiAppRow? App);

/// <summary>S6.82c: one look at the computer. <see cref="OwnerOf"/>: the id of the program that started a process, or null.</summary>
public sealed record AiSeen(IReadOnlyList<AiSeenProgram> Programs, Func<int, string?> OwnerOf)
{
    public static readonly AiSeen Nothing = new([], _ => null);
}

/// <summary>S6.82: what the shell gives the AI programs (ShellServices makes it from the 工作台 and the window dock).</summary>
public interface IAiDesk
{
    /// <summary>The folders the person may give: opened in the 工作台 now or lately.</summary>
    IReadOnlyList<string> Folders();
    Task<string?> Summary(string path, CancellationToken cancel);
    Task<string?> Outline(string path, CancellationToken cancel);
    Task<string> Git(string folder, bool diff, Func<string, bool> may, CancellationToken cancel);
    /// <summary>On the window's thread.</summary>
    IReadOnlyList<AiWindowNow> Now();
    /// <summary>On the window's thread.</summary>
    Task<bool> Show(string path);

    /// <summary>Off the window's thread.</summary>
    IReadOnlyList<AiAppRow> Apps();

    /// <summary>S6.82c: the AI programs, running or not. Off the window's thread, one at a time. <paramref name="again"/>: look on the
    /// disk again for what is installed (slow).</summary>
    AiSeen Programs(bool again) => AiSeen.Nothing;

    void Pin(string exe, string name);
    void Unpin(string id);
    /// <summary>Docks Leaf beside the program (starting it when it does not run: the person pressed). False: no window came.</summary>
    Task<bool> Dock(AiAppRow app, CancellationToken cancel);
    void Undock();
    /// <summary>The name of the program Leaf is docked beside, or null.</summary>
    string? Docked { get; }
    event Action? DockChanged;
}

/// <summary>S6.82 (K4, K5 A; plan D1-D5 A): 設定 → AI 程式. The switch (off at first), the pairings and their folders, the record, the
/// programs found. The pipe, the checks and the record are Leaf.Bridge's <see cref="AiLinkHost"/>; this only starts and stops it and
/// asks the person.</summary>
public sealed partial class AiPrograms : IDisposable
{
    private readonly ShellSettings _settings;
    private readonly string? _folder, _pipe;
    private readonly IReadOnlyList<string> _forbidden;
    private AiLinkHost? _host;
    private bool? _on;
    private bool _disposed;

    public AiPrograms(ShellSettings settings, string? folder, string? pipe, IAiDesk? desk, IReadOnlyList<string> forbidden)
    {
        (_settings, _folder, _pipe, Desk, _forbidden) = (settings, folder, pipe, desk, forbidden);
        if (desk is not null) desk.DockChanged += Raise;
        if (folder is not null)
        {
            Files = new AiFileProposalStore(Path.Combine(folder, "proposals"));          // S6.83b
            Files.Changed += Raise;
        }
    }

    public IAiDesk? Desk { get; }

    /// <summary>S6.LH5: the folders never read (Leaf Chat's 工作台 tools keep them too).</summary>
    public IReadOnlyList<string> ForbiddenFolders => _forbidden;

    /// <summary>The pipe's name for the AI programs: a test kit has its own, never the person's.</summary>
    public static string PipeFor(string? kit) => (OperatingSystem.IsWindows() ? AiLinkContract.PipeName() : "leaf-studio.ai") + (kit is null ? ""
        : ".kit-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(kit.ToUpperInvariant())))[..8]);

    /// <summary>Where the pairings, the keys and the record are kept.</summary>
    public static string FolderFor(string? kit) => kit is not null ? Path.Combine(kit, "ai-link") : Path.Combine(DataFolders.Local(DataFolders.LocalAppData()), "ai-link");

    /// <summary>Folders never read even inside a given one: all of %APPDATA%, Leaf Studio's own folders (and the old ones), the test kit's.</summary>
    public static IReadOnlyList<string> Forbidden(string? kit)
    {
        var all = new List<string>();
        foreach (string app in new[] { DataFolders.AppData(), DataFolders.KnownAppData() })
            if (app.Length > 0) all.AddRange([app, DataFolders.Roaming(app)]);
        foreach (string local in new[] { DataFolders.LocalAppData(), DataFolders.KnownLocalAppData() })
            if (local.Length > 0) all.AddRange([DataFolders.Local(local), Path.Combine(local, "Leaf Studio"), Path.Combine(local, "DuplexScanPDF"), Path.Combine(local, "Leaf")]);
        if (kit is not null) all.Add(kit);
        return [.. all.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    [SupportedOSPlatformGuard("windows")]
    public bool Available => _folder is not null && _pipe is not null && Desk is not null && OperatingSystem.IsWindows() && DpapiTokenStore.Available();

    public bool On => _on ??= Available && _settings.LoadAiPrograms();

    public BridgeState State => OperatingSystem.IsWindows() && _host is { } h ? h.State : BridgeState.Off;
    public IReadOnlyList<AiPairing> Pairings => OperatingSystem.IsWindows() && _host is { } h ? h.Pairings : (_folder is null ? [] : new AiLinkStore(_folder).Load());
    public IReadOnlySet<Guid> Connected => OperatingSystem.IsWindows() && _host is { } h ? h.Connected : new HashSet<Guid>();
    public IReadOnlyList<string> Recent(int most) => OperatingSystem.IsWindows() && _host is { } h ? h.Recent(most) : (_folder is null ? [] : new AiLinkStore(_folder).Recent(most));

    /// <summary>On the window's thread.</summary>
    public event Action? Changed;

    /// <summary>Asks the person: the program's name, the code, the folders that may be given. The chosen folders, or null. The view sets
    /// it (a dialog); tests give their own. None: every program is refused.</summary>
    public Func<string, string, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<string>?>>? AskPerson { get; set; }

    private int _raising;

    /// <summary>Many calls in a row make one refresh (Codex review).</summary>
    private void Raise()
    {
        if (Interlocked.Exchange(ref _raising, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _raising, 0);
            if (!_disposed) Changed?.Invoke();
        }, DispatcherPriority.Background);
    }

    /// <summary>The program started.</summary>
    public void Startup()
    {
        _started = true;
        if (On && OperatingSystem.IsWindows()) Start();
        Bell();
    }

    /// <summary>Off: every program is cut off at once; the pairings stay.</summary>
    public void SetOn(bool on)
    {
        if (_disposed || !Available || on == On) return;
        _settings.SaveAiPrograms(on);          // IOException goes to the caller: it says so, the switch stays
        _on = on;
        if (on && OperatingSystem.IsWindows()) Start();
        else Stop();
        Bell();
        Raise();
    }

    [SupportedOSPlatform("windows")]
    private void Start()
    {
        if (_host is not null || !Available) return;
        Directory.CreateDirectory(_folder!);
        _host = new AiLinkHost(new AiLinkStore(_folder!), new Secrets(Path.Combine(_folder!, "keys")), new Port(this), _pipe!, _forbidden)
        {
            StillOn = _settings.LoadAiPrograms,
            Projects = ProjectDesk,
            Files = Files,
        };
        _host.Changed += Raise;
        _host.Start();
    }

    private void Stop()
    {
        if (_host is not { } host || !OperatingSystem.IsWindows()) return;
        _host = null;
        host.Changed -= Raise;
        host.Dispose();
    }

    public void SetFolders(Guid id, IReadOnlyList<string> folders)
    {
        try
        {
            if (OperatingSystem.IsWindows() && _host is { } host) host.SetScope(id, new AiScope(folders));
            else if (_folder is not null)
            {
                var store = new AiLinkStore(_folder);
                // S6.83b: 可以提修改 stays for the folders it keeps; its changes in the others become void
                store.Save([.. store.Load().Select(p => p.Id == id ? p with { Scope = new AiScope(folders)
                    { Edit = p.Scope.Edit.Where(e => folders.Contains(e.Key, StringComparer.OrdinalIgnoreCase)).ToDictionary(e => e.Key, e => e.Value, StringComparer.OrdinalIgnoreCase) } } : p)]);
                Files?.Void(f => f.Pairing == id && !folders.Contains(f.Folder, StringComparer.OrdinalIgnoreCase), "the folder was taken back", Clock.GetUtcNow());
            }
        }
        finally { Raise(); }
    }

    public void Disconnect(Guid id)
    {
        if (OperatingSystem.IsWindows()) _host?.Disconnect(id);
    }

    /// <summary>S6.83 (H6 A): 暫停／繼續; saved, so it holds after a new start.</summary>
    public void SetPaused(Guid id, bool paused)
    {
        try
        {
            if (OperatingSystem.IsWindows() && _host is { } host) host.SetPaused(id, paused);
            else if (_folder is not null)
            {
                var store = new AiLinkStore(_folder);
                store.Save([.. store.Load().Select(p => p.Id == id ? p with { Paused = paused } : p)]);
            }
        }
        finally { Raise(); }
    }

    public void Revoke(Guid id)
    {
        // S6.83: its grants in every project end too (off the window's thread: the database may have to be opened)
        Revoking = Task.Run(() => ProjectDesk()?.RevokeAll(id));
        try
        {
            if (OperatingSystem.IsWindows() && _host is { } host) host.Revoke(id);
            else if (_folder is not null && OperatingSystem.IsWindows())
            {
                new Secrets(Path.Combine(_folder, "keys")).Delete(id);
                var store = new AiLinkStore(_folder);
                store.Save([.. store.Load().Where(p => p.Id != id)]);
                Files?.Void(f => f.Pairing == id, "the pairing was revoked", Clock.GetUtcNow());
            }
        }
        finally { Raise(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ending.Cancel();
        Bell();
        Stop();
        // Copilot review: a 撤銷配對 still taking the grants back finishes before the projects' database is closed
        try { Revoking.Wait(TimeSpan.FromSeconds(10)); }
        catch (AggregateException) { }
        lock (_deskGate)
        {
            _desk?.Dispose();
            _desk = null;
        }
        if (Desk is not null)
        {
            Desk.DockChanged -= Raise;
            Desk.Undock();
        }
    }

    /// <summary>Each program's key, encrypted by Windows for this account, one file per pairing.</summary>
    [SupportedOSPlatform("windows")]
    private sealed class Secrets(string folder) : IAiSecrets
    {
        private DpapiTokenStore Of(Guid id) => new(Path.Combine(folder, id.ToString("N") + ".json"));

        public byte[]? Load(Guid id)
        {
            try { return Of(id).Load() is { } o && (string?)o["key"] is { } k ? Convert.FromBase64String(k) : null; }
            catch (Exception e) when (e is FormatException or CryptographicException or IOException or SyncError) { return null; }
        }

        public void Save(Guid id, byte[] key)
        {
            Directory.CreateDirectory(folder);
            Of(id).Save(new JsonObject { ["key"] = Convert.ToBase64String(key) });
        }

        public void Delete(Guid id) => Of(id).Delete();
    }

    private sealed class Port(AiPrograms owner) : IAiLinkPort
    {
        private IAiDesk Desk => owner.Desk!;

        public async Task<AiScope?> Ask(string name, string code, CancellationToken cancel)
        {
            if (owner.AskPerson is not { } ask) return null;
            var chosen = await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var folders = Desk.Folders();
                owner._pairing = name;          // S6.82c: 等你確認
                owner.Raise();
                try { return await ask(name, code, folders, cancel); }
                finally
                {
                    owner._pairing = null;
                    owner.Raise();
                }
            }).ConfigureAwait(false);
            return chosen is null ? null : new AiScope(chosen);
        }

        public IReadOnlyList<string> Folders() => Dispatcher.UIThread.Invoke(() => Desk.Folders());

        public Task<string?> Summary(string path, CancellationToken cancel) => Desk.Summary(path, cancel);

        public Task<string?> Outline(string path, CancellationToken cancel) => Desk.Outline(path, cancel);

        public Task<string> Git(string folder, bool diff, Func<string, bool> may, CancellationToken cancel) => Desk.Git(folder, diff, may, cancel);

        public Task<IReadOnlyList<AiWindowNow>> Now(CancellationToken cancel) => Dispatcher.UIThread.InvokeAsync(() => Desk.Now(), DispatcherPriority.Background, cancel).GetTask();

        public async Task<bool> Show(string path, CancellationToken cancel) =>
            await (await Dispatcher.UIThread.InvokeAsync(() => cancel.IsCancellationRequested ? Task.FromResult(false) : Desk.Show(path), DispatcherPriority.Background, cancel)).ConfigureAwait(false);

        public Task<(string Text, bool Error)> AskProject(Guid pairing, string name, string project, bool edit, CancellationToken cancel) =>
            Task.FromResult(owner.AskProject(pairing, name, project, edit));

        public Task<(string Text, bool Error)> AskFolderEdit(Guid pairing, string name, string folder, CancellationToken cancel) =>
            Task.FromResult(owner.AskFolder(pairing, name, folder));
    }
}
