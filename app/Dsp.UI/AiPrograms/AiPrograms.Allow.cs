extern alias leafcore;

using Avalonia.Threading;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

/// <summary>What the small window asks about (S6.82c spec 9.1).</summary>
public enum AiAllowKind
{
    /// <summary>The AI task manager may look at the AI programs that run.</summary>
    Manager,
    /// <summary>The person turns AI access on for the first time.</summary>
    Access,
    /// <summary>A program asks for it while it is off.</summary>
    Program,
    /// <summary>S6.83 (H3 A): a paired program asks for a Leaf project.</summary>
    Project,
    /// <summary>S6.83b (I1 A): a paired program asks to propose changes in one of its folders.</summary>
    Folder,
}

public enum AiAllowAnswer
{
    No,
    Yes,
    /// <summary>不要再問這個程式.</summary>
    Never,
}

/// <summary>S6.82c (G1, G2 A; spec 9): the small window 允許／取消 decides, and the settings follow. The bell while AI access is off:
/// a program can only ask. After a no it is not asked about again for 10 minutes; one window at a time for all.</summary>
public sealed partial class AiPrograms
{
    public static readonly TimeSpan QuietTime = TimeSpan.FromMinutes(10);
    /// <summary>For all programs together in <see cref="QuietTime"/>: one that changes its name cannot go on asking.</summary>
    public const int MostAsked = 3;

    private readonly object _ringing = new();
    private readonly Dictionary<string, DateTimeOffset> _quiet = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DateTimeOffset> _askedAt = [];
    private readonly CancellationTokenSource _ending = new();
    private AiBell? _bell;
    private bool _started, _asking;
    private volatile string? _ringer, _pairing;
    private bool? _managerOn;

    internal TimeProvider Clock { get; init; } = TimeProvider.System;
    internal TimeSpan AllowTime { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Shows the small window: what it is about, the program's name (<see cref="AiAllowKind.Program"/>). The view sets it; tests
    /// give their own. None: nothing is allowed.</summary>
    public Func<AiAllowKind, string, CancellationToken, Task<AiAllowAnswer>>? AskAllow { get; set; }

    /// <summary>S6.83 (H3 A): the small window for a project: the program's name, the project's, whether it asked to edit. The answer, and
    /// whether 可以提修改 was chosen. The view sets it; tests give their own.</summary>
    public Func<string, string, bool, CancellationToken, Task<(AiAllowAnswer Answer, bool Edit)>>? AskProjectAllow { get; set; }

    /// <summary>A setting could not be written.</summary>
    public event Action? CouldNotSave;

    /// <summary>The names of the programs that wait for the person now.</summary>
    public IReadOnlyList<string> Waiting => [.. new[] { _ringer, _pairing }.OfType<string>()];

    public bool ManagerOn => _managerOn ??= Available && _settings.LoadAiManager();
    public bool BellOn => _settings.LoadAiBell();
    public IReadOnlyList<string> NeverAsk => _settings.LoadAiNeverAsk();

    /// <summary>On the window's thread, one at a time; null: another one is being asked.</summary>
    private async Task<AiAllowAnswer?> Allow(AiAllowKind kind, string name)
    {
        if (_asking || _disposed) return null;
        if (AskAllow is not { } ask) return AiAllowAnswer.No;
        _asking = true;
        try
        {
            using var late = CancellationTokenSource.CreateLinkedTokenSource(_ending.Token);
            if (kind == AiAllowKind.Program) late.CancelAfter(AllowTime);
            try { return await ask(kind, name, late.Token); }
            catch (OperationCanceledException) { return AiAllowAnswer.No; }
        }
        finally { _asking = false; }
    }

    private bool Saved(Action save)
    {
        try
        {
            save();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            CouldNotSave?.Invoke();
            return false;
        }
        finally { Raise(); }
    }

    /// <summary>The AI task manager: asked at the first use, and again after 取消. True: it may look.</summary>
    public async Task<bool> TurnManagerOn()
    {
        if (!Available || _disposed) return false;
        if (ManagerOn) return true;
        if (await Allow(AiAllowKind.Manager, "") != AiAllowAnswer.Yes || _disposed)
        {
            Raise();          // the settings page's switch goes back
            return false;
        }
        return SetManager(true);
    }

    public bool SetManager(bool on) => Saved(() =>
    {
        _settings.SaveAiManager(on);
        _managerOn = on;
    });

    /// <summary>The person turns AI access on: asked the first time only.</summary>
    public async Task<bool> TurnOn()
    {
        if (!Available || _disposed) return false;
        if (On) return true;
        if (!_settings.LoadAiProgramsAllowed() && (await Allow(AiAllowKind.Access, "") != AiAllowAnswer.Yes || _disposed))
        {
            Raise();
            return false;
        }
        return AccessOn();
    }

    private bool AccessOn() => Saved(() =>
    {
        SetOn(true);          // first: when this cannot be saved, the person is asked again the next time
        _settings.SaveAiProgramsAllowed();
    });

    public bool TurnOff() => !On || Saved(() => SetOn(false));

    /// <summary>設定: whether a program may ask while AI access is off.</summary>
    public bool SetBell(bool on) => Saved(() =>
    {
        _settings.SaveAiBell(on);
        Bell();
    });

    /// <summary>設定: 再問: the program may ask again.</summary>
    public bool AskAgain(string name) => Saved(() =>
    {
        _settings.SaveAiNeverAsk(NeverAsk.Where(n => !string.Equals(n, name, StringComparison.OrdinalIgnoreCase)));
        lock (_ringing) _quiet.Remove(name);
    });

    // ------------------------------------------------------------------ the bell

    /// <summary>The bell is there only while Leaf Studio is open, AI access is off and the person has not turned the bell off.</summary>
    private void Bell()
    {
        if (!OperatingSystem.IsWindows()) return;
        bool wanted = _started && !_disposed && Available && !On && BellOn;
        if (wanted && _bell is null)
        {
            _bell = new AiBell(_pipe!, Ring);
            _bell.Start();
        }
        else if (!wanted && _bell is { } bell)
        {
            _bell = null;
            bell.Dispose();
        }
    }

    /// <summary>A program rang (not on the window's thread). It can only make the small window come up; the answer here says nothing
    /// but off, waiting or refused.</summary>
    internal AiBellAnswer Ring(string name, bool ask)
    {
        lock (_ringing)
        {
            if (_disposed || On || !BellOn) return AiBellAnswer.Off;
            var now = Clock.GetUtcNow();
            if (string.Equals(_ringer, name, StringComparison.OrdinalIgnoreCase)) return AiBellAnswer.Waiting;
            foreach (string gone in _quiet.Where(q => q.Value <= now).Select(q => q.Key).ToList()) _quiet.Remove(gone);
            if (_quiet.ContainsKey(name) || NeverAsk.Contains(name, StringComparer.OrdinalIgnoreCase)) return AiBellAnswer.Refused;
            if (!ask || _ringer is not null || _asking || AskAllow is null) return AiBellAnswer.Off;
            _askedAt.RemoveAll(t => now - t >= QuietTime);
            if (_askedAt.Count >= MostAsked) return AiBellAnswer.Refused;
            _askedAt.Add(now);
            _ringer = name;
        }
        Dispatcher.UIThread.Post(() => _ = AskFor(name));
        return AiBellAnswer.Waiting;
    }

    private async Task AskFor(string name)
    {
        Raise();
        AiAllowAnswer? answer = AiAllowAnswer.No;
        try
        {
            answer = await Allow(AiAllowKind.Program, name);
            if (_disposed) return;
            if (answer == AiAllowAnswer.Yes && !On) AccessOn();          // the pairing code and the folders still follow
            if (answer == AiAllowAnswer.Never) Saved(() => _settings.SaveAiNeverAsk([.. NeverAsk, name]));
        }
        finally
        {
            lock (_ringing)
            {
                // null: the person was being asked something else, so this program was not answered
                if (answer is AiAllowAnswer.No or AiAllowAnswer.Never) _quiet[name] = Clock.GetUtcNow() + QuietTime;
                _ringer = null;
            }
            Raise();
        }
    }

    // ------------------------------------------------------------------ S6.83: a program asks for a project (H3 A)

    /// <summary>leaf_request_project (not on the window's thread): answers at once. The small window comes up when it may; the same rules as the
    /// bell: one window at a time, 10 minutes of quiet after 取消 (for this program and this project), 不要再問這個程式, at most
    /// <see cref="MostAsked"/> in 10 minutes for all.</summary>
    internal (string Text, bool Error) AskProject(Guid pairing, string name, string project, bool edit)
    {
        var desk = ProjectDesk();
        if (desk is null) return ("The person has no Leaf projects yet.", true);
        var found = desk.Named(pairing, project);
        if (found.Count == 0) return ("Leaf Studio has no project named \u201C" + project + "\u201D. Ask the person for its exact name.", true);
        if (found.Count > 1) return ("Several projects are named \u201C" + project + "\u201D. Ask the person to give you the right one in Leaf Studio's AI task manager (專案).", true);
        var p = found[0];
        var have = AiProjectDesk.AccessOf(p);
        if (have == AiProjectAccess.Edit || have == AiProjectAccess.Read && !edit)
            return ("You have it already: project \u201C" + p.Name + "\u201D, id " + p.Id.Value.ToString("D") + ", access " + (have == AiProjectAccess.Edit ? "edit" : "read") + ". Call leaf_projects.", false);
        string quiet = name + "\n" + p.Id.Value.ToString("N");
        lock (_ringing)
        {
            var now = Clock.GetUtcNow();
            foreach (string gone in _quiet.Where(q => q.Value <= now).Select(q => q.Key).ToList()) _quiet.Remove(gone);
            if (NeverAsk.Contains(name, StringComparer.OrdinalIgnoreCase)) return ("The person asked Leaf Studio not to ask them for you again.", true);
            if (_quiet.ContainsKey(quiet)) return ("The person said no a little while ago. Do not ask again for now.", true);
            if (_disposed || _ringer is not null || _asking || AskProjectAllow is null) return ("The person is being asked something else. Try again in a minute.", true);
            _askedAt.RemoveAll(t => now - t >= QuietTime);
            if (_askedAt.Count >= MostAsked) return ("Leaf Studio has asked the person too often. Try again later.", true);
            _askedAt.Add(now);
            _ringer = name;
        }
        Dispatcher.UIThread.Post(() => _ = AskProjectFor(pairing, name, p, edit, quiet));
        return ("Leaf Studio asked the person to give you project \u201C" + p.Name + "\u201D (" + (edit ? "edit" : "read") + "). Only they can allow it. Call leaf_projects in a minute to see.", false);
    }

    private async Task AskProjectFor(Guid pairing, string name, BridgeProject p, bool edit, string quiet)
    {
        Raise();
        var answer = AiAllowAnswer.No;
        try
        {
            if (_asking || _disposed || AskProjectAllow is not { } ask) return;
            _asking = true;
            bool chosenEdit;
            try
            {
                using var late = CancellationTokenSource.CreateLinkedTokenSource(_ending.Token);
                late.CancelAfter(AllowTime);
                try { (answer, chosenEdit) = await ask(name, p.Name, edit, late.Token); }
                catch (OperationCanceledException) { (answer, chosenEdit) = (AiAllowAnswer.No, false); }
            }
            finally { _asking = false; }
            if (_disposed) return;
            // the pairing may have been revoked while the person read the window
            if (answer == AiAllowAnswer.Yes && Pairings.Any(x => x.Id == pairing))
                await SetProject(pairing, p.Id, chosenEdit ? AiProjectAccess.Edit : AiProjectAccess.Read);
            if (answer == AiAllowAnswer.Never) Saved(() => _settings.SaveAiNeverAsk([.. NeverAsk, name]));
        }
        finally
        {
            lock (_ringing)
            {
                if (answer is AiAllowAnswer.No or AiAllowAnswer.Never) _quiet[quiet] = Clock.GetUtcNow() + QuietTime;
                _ringer = null;
            }
            Raise();
        }
    }

    // ------------------------------------------------------------------ S6.83: the Leaf projects of the AI programs

    private readonly object _deskGate = new();
    private AiProjectDesk? _desk;

    /// <summary>Where the projects' database is (the one the 專案 page opens). Null: AI programs get no projects.</summary>
    public string? LeafBase { get; init; }

    /// <summary>The words of a file of a project, as Leaf Studio's search reads them (null: files are not read).</summary>
    public Func<leafcore::Leaf.Workspace.ContentItem, CancellationToken, FileText?>? ReadText { get; set; }

    public Func<leafcore::Leaf.Search.TextCache?>? Texts { get; set; }

    /// <summary>A program added a draft, a proposal or an artifact (on the window's thread): the 專案 page looks again.</summary>
    public event Action? Wrote;

    /// <summary>The last 撤銷配對's end of the program's grants (tests wait for it).</summary>
    internal Task Revoking { get; private set; } = Task.CompletedTask;

    /// <summary>The projects' database for the AI programs, opened the first time it is needed (not on the window's thread); null while there is
    /// none (it is never made here).</summary>
    internal AiProjectDesk? ProjectDesk()
    {
        lock (_deskGate)
        {
            if (_disposed) return null;
            if (_desk is not null) return _desk;
            if (LeafBase is not { } leaf || !File.Exists(Path.Combine(leaf, "catalog", "leaf.sqlite"))) return null;
            var opened = Explorer.ExplorerProjects.Open(() => BridgeStore.Open(leaf, null, ShellServices.PageTools));
            if (!opened.Ok) return null;
            _desk = new AiProjectDesk(opened.Value, (f, c) => ReadText?.Invoke(f, c), () => Texts?.Invoke(), Clock);
            _desk.Wrote += () => Dispatcher.UIThread.Post(() =>
            {
                if (_disposed) return;
                Wrote?.Invoke();
                Raise();
            });
            return _desk;
        }
    }

    /// <summary>Every project, with what the program may do in each; null when it cannot be read.</summary>
    internal Task<IReadOnlyList<BridgeProject>?> ProjectsOf(Guid pairing) => Task.Run(() =>
        ProjectDesk() is { } d ? d.Projects(pairing) is { Ok: true } r ? r.Value : null : (IReadOnlyList<BridgeProject>?)[]);

    /// <summary>不給／唯讀／可以提修改 (and 延長). False: it could not be changed.</summary>
    internal async Task<bool> SetProject(Guid pairing, ProjectId project, AiProjectAccess access)
    {
        try { return await Task.Run(() => ProjectDesk()?.Set(pairing, project, access).Ok == true); }
        finally { Raise(); }
    }

    /// <summary>For the AI task manager's rows: each pairing's projects and what waits. Not on the window's thread.</summary>
    private Dictionary<Guid, AiProjectsOf>? ProjectsForRows(IReadOnlyList<AiPairing> pairings)
    {
        if (pairings.Count == 0) return null;
        var desk = ProjectDesk();
        var files = Files?.All() ?? [];          // S6.83b: the changes of files that wait too
        var all = new Dictionary<Guid, AiProjectsOf>();
        foreach (var p in pairings)
        {
            int waits = files.Count(f => f.Pairing == p.Id && f.State == AiProposalState.Waiting);
            if (desk?.Projects(p.Id) is { Ok: true } projects)
                all[p.Id] = new AiProjectsOf([.. projects.Value.Select(x => (x, a: AiProjectDesk.AccessOf(x))).Where(x => x.a != AiProjectAccess.None)
                    .Where(x => x.x.Until is not null || !projects.Value.Any(up => up.Depth < x.x.Depth && AiProjectDesk.AccessOf(up) != AiProjectAccess.None))
                    .Select(x => new AiProjectLine(x.x.Name, x.a, x.x.Until))], desk.Waiting(p.Id), waits)
                {
                    Names = projects.Value.GroupBy(x => x.Id.ToString()).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase),
                };
            else if (waits > 0) all[p.Id] = AiProjectsOf.None with { Files = waits };
        }
        return all;
    }

    // ------------------------------------------------------------------ what the AI task manager and its icon show

    /// <summary>A paired program reads now, or did in the last 3 seconds.</summary>
    public bool Reading => OperatingSystem.IsWindows() && _host is { } h && (h.Running > 0 || h.LastCalls.Values.Any(t => (DateTimeOffset.UtcNow - t).Duration() < TimeSpan.FromSeconds(3)));

    /// <summary>The rows of the AI task manager from what the computer showed. Not on the window's thread (it reads the record).</summary>
    internal AiManagerRows Rows(AiSeen seen)
    {
        IReadOnlyDictionary<Guid, DateTimeOffset> last = new Dictionary<Guid, DateTimeOffset>();
        IReadOnlyList<(Guid, int)> processes = [];
        AiLinkDay today;
        if (OperatingSystem.IsWindows() && _host is { } h) (last, processes, today) = (h.LastCalls, h.Processes, h.Today());
        else today = _folder is null ? new(new Dictionary<string, AiLinkUse>(), false) : (_store ??= new AiLinkStore(_folder)).Today(DateTimeOffset.UtcNow);
        var pairings = Pairings;
        return AiManagerRows.Of(seen, pairings, Connected, processes, last, today, Waiting, DateTimeOffset.UtcNow, _belonged, ProjectsForRows(pairings));
    }

    /// <summary>Which program each pairing was last connected from, while Leaf Studio is open.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, string> _belonged = new();

    private AiLinkStore? _store;
}
