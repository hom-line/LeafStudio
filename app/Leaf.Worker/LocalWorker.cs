using System.Diagnostics;
using Leaf.Agents;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Search;
using Leaf.Tasks;
using Leaf.Tools;

namespace Leaf.Worker;

/// <summary>What the worker is doing: stopped (not started, stopped, or the database could not be opened), idle
/// (nothing it may take), or working on a task.</summary>
public enum WorkerState { Stopped, Idle, Working }

/// <summary>A snapshot for the 專案 page (B8 A). <see cref="Engine"/> is null when the engine was found and matches
/// its lock file, otherwise the check's code in lower case. <see cref="LastError"/> is the last failure's error code
/// (a <see cref="LeafError"/> code), with its detail and time.</summary>
public sealed record WorkerStatus(WorkerState State, string? Engine, TaskId? Task, string? Tool, string? LastError, string? LastErrorDetail,
    DateTimeOffset? LastErrorAt, int Completed, int Failed, DateTimeOffset? LastSweep);

/// <summary>The worker's timing (B5 A) and the resource classes it takes (B4 A).</summary>
public sealed record WorkerOptions
{
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan SweepEvery { get; init; } = TimeSpan.FromSeconds(60);
    public IReadOnlyList<string> ResourceClasses { get; init; } = ["cpu", "io"];

    /// <summary>The clock of the worker's own registry (tests share one with their world).</summary>
    public TimeProvider? Clock { get; init; }

    /// <summary>Asked at the start and at each sweep: null when the engine is usable, otherwise why not.</summary>
    public Func<string?>? EngineCheck { get; init; }
}

/// <summary>S6.13 (B2-B5, B7 A; ADR-0032): the local worker. <see cref="Start"/> opens its own connection to the Leaf
/// database on a background thread and loops: sweep expired leases every minute, claim the next READY task this
/// service worker may take (only projects where it has Edit: the person turned it on), run it, and wait two seconds
/// when there is nothing. A workflow node runs through <see cref="Orchestrator.RunNode"/> under the project's role
/// <see cref="RoleName"/>; any other task step by step through <see cref="ToolBus.RunStep"/>. Every check is the
/// core's. A result never completes itself when it has no output or must be reviewed: it waits in NEEDS_REVIEW. A
/// cancel asked for stops it before the next step. An exception fails that task (TOOL_FAILED) and the loop goes on.
/// <see cref="Stop"/> asks it to stop and waits; a task it was in the middle of is found again by a later sweep.</summary>
public sealed class LocalWorker : IDisposable
{
    /// <summary>B3 A: the fixed service identity.</summary>
    public static readonly ActorContext Identity = new("local-worker", ActorType.ServiceWorker);

    /// <summary>B3 A: the role a project gives the worker when the person turns it on.</summary>
    public const string RoleName = "local-worker";

    /// <summary>The task type workflow nodes are submitted with (S6.8).</summary>
    public const string WorkflowTaskType = "workflow";

    private readonly object _gate = new();
    private readonly string _baseFolder;
    private readonly ToolCatalog _catalog;
    private readonly WorkerOptions _options;
    private readonly CancellationTokenSource _stop = new();
    private readonly AutoResetEvent _wake = new(false);
    private Thread? _thread;
    private ProjectRegistry? _reg;
    private ArtifactStore _art = null!;
    private TaskStore _tasks = null!;
    private ToolBus _bus = null!;
    private Orchestrator _orch = null!;
    private readonly Stopwatch _sinceSweep = new();
    private bool _swept;

    private WorkerState _state = WorkerState.Stopped;
    private string? _engine;
    private TaskId? _task;
    private string? _tool;
    private string? _lastError, _lastDetail;
    private DateTimeOffset? _lastErrorAt, _lastSweep;
    private int _completed, _failed;

    private LocalWorker(string baseFolder, ToolCatalog catalog, WorkerOptions options)
    {
        _baseFolder = baseFolder;
        _catalog = catalog;
        _options = options;
    }

    private DateTimeOffset Now => (_options.Clock ?? TimeProvider.System).GetUtcNow();

    public string DatabasePath => Path.Combine(_baseFolder, "catalog", "leaf.sqlite");

    /// <summary>A worker for the Leaf folder <paramref name="baseFolder"/> (the same one the 專案 page opened) with
    /// its own <paramref name="catalog"/>. Nothing is opened yet.</summary>
    public static Result<LocalWorker> Create(string baseFolder, ToolCatalog catalog, WorkerOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(baseFolder) || !Path.IsPathFullyQualified(baseFolder) || baseFolder.StartsWith(@"\\", StringComparison.Ordinal))
            return Result<LocalWorker>.Fail(LeafErrors.RootInvalid, "base_folder");
        if (catalog is null) return Result<LocalWorker>.Fail(LeafErrors.ToolInvalid, "catalog");
        return Result<LocalWorker>.Success(new LocalWorker(Path.GetFullPath(baseFolder).TrimEnd('\\'), catalog, options ?? new WorkerOptions()));
    }

    /// <summary>Starts the background thread (once). The database is opened there, never on the caller's thread.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_thread is not null) return;
            _thread = new Thread(Loop) { IsBackground = true, Name = "leaf-local-worker" };
            _thread.Start();
        }
    }

    /// <summary>Wakes the loop now instead of at the next poll (for example after the person turned it on).</summary>
    public void Nudge() => _wake.Set();

    /// <summary>Asks the worker to stop and waits at most <paramref name="wait"/>. True when it stopped; the connection
    /// is closed then. A step still running keeps its lease until it expires (the thread is a background thread).</summary>
    public bool Stop(TimeSpan wait)
    {
        Thread? t;
        lock (_gate) t = _thread;
        _stop.Cancel();
        _wake.Set();
        if (t is not null && !t.Join(wait)) return false;
        lock (_gate)
        {
            _reg?.Dispose();
            _reg = null;
            _state = WorkerState.Stopped;
            _task = null;
            _tool = null;
        }
        return true;
    }

    public void Dispose() => Stop(TimeSpan.FromSeconds(5));

    public WorkerStatus Status
    {
        get
        {
            lock (_gate)
                return new WorkerStatus(_state, _engine, _task, _tool, _lastError, _lastDetail, _lastErrorAt, _completed, _failed, _lastSweep);
        }
    }

    /// <summary>Tests: called with each task before it runs (to make the worker itself throw).</summary>
    internal Action<TaskInfo>? Probe { get; set; }

    public bool Running
    {
        get { lock (_gate) return _thread is { IsAlive: true }; }
    }

    // ------------------------------------------------------------------ the loop

    private void Loop()
    {
        var opened = Open();
        if (!opened.Ok)
        {
            Error(opened.Failure!);
            return;
        }
        while (!_stop.IsCancellationRequested)
        {
            bool took;
            try { took = Tick(); }
            catch (Exception e)
            {
                Error(new Failure(LeafErrors.ToolFailed, "exception:" + e.GetType().Name));
                took = false;
            }
            if (!took && !_stop.IsCancellationRequested) WaitHandle.WaitAny([_wake, _stop.Token.WaitHandle], _options.Poll);
        }
    }

    /// <summary>Opens the worker's own stores on the calling thread (the loop's).</summary>
    internal Result<bool> Open()
    {
        var reg = ProjectRegistry.Open(DatabasePath, _options.Clock);
        if (!reg.Ok) return Result<bool>.Fail(reg.Failure!);
        var r = reg.Value;
        var art = ArtifactStore.Create(r, _baseFolder);
        var tasks = art.Ok ? TaskStore.Create(r, art.Value) : Result<TaskStore>.Fail(art.Failure!);
        var notes = tasks.Ok ? NoteStore.Create(r, art.Value, tasks.Value) : Result<NoteStore>.Fail(tasks.Failure!);
        var search = notes.Ok ? SearchIndex.Create(r) : Result<SearchIndex>.Fail(notes.Failure!);
        var bus = search.Ok ? ToolBus.Create(r, art.Value, tasks.Value, notes.Value, search.Value, _catalog, Path.Combine(_baseFolder, "work"))
            : Result<ToolBus>.Fail(search.Failure!);
        var orch = bus.Ok ? Orchestrator.Create(r, art.Value, tasks.Value, bus.Value) : Result<Orchestrator>.Fail(bus.Failure!);
        if (!orch.Ok)
        {
            r.Dispose();
            return Result<bool>.Fail(orch.Failure!);
        }
        lock (_gate)
        {
            _reg = r;
            _art = art.Value;
            _tasks = tasks.Value;
            _bus = bus.Value;
            _orch = orch.Value;
            _state = WorkerState.Idle;
        }
        return Result<bool>.Success(true);
    }

    /// <summary>One turn: a sweep when one is due, then at most one task. True when a task was taken.</summary>
    internal bool Tick()
    {
        if (!_swept || _sinceSweep.Elapsed >= _options.SweepEvery) SweepNow();
        if (_stop.IsCancellationRequested) return false;
        var claimed = _tasks.ClaimNext(Identity, _options.ResourceClasses);
        if (!claimed.Ok)
        {
            Error(claimed.Failure!);
            return false;
        }
        if (claimed.Value is not { } lease) return false;
        Process(lease);
        return true;
    }

    /// <summary>Sweeps the leases that ran out in the projects the worker may edit, and checks the engine again.</summary>
    internal void SweepNow()
    {
        _swept = true;
        _sinceSweep.Restart();
        var swept = _tasks.Sweep(Identity);
        if (!swept.Ok) Error(swept.Failure!);
        string? engine = null;
        try { engine = _options.EngineCheck?.Invoke(); }
        catch (Exception e) { engine = "exception:" + e.GetType().Name.ToLowerInvariant(); }
        lock (_gate)
        {
            _engine = engine;
            _lastSweep = Now;
        }
    }

    /// <summary>Runs one claimed task to its end, or to a cancel, or to a stop between steps.</summary>
    internal void Process(Lease lease)
    {
        try
        {
            var task = _tasks.GetTask(Identity, lease.Task);
            if (!task.Ok)
            {
                FailTask(lease, task.Failure!);
                return;
            }
            Probe?.Invoke(task.Value);
            if (task.Value.TaskType == WorkflowTaskType) RunNode(lease, task.Value);
            else RunSteps(lease);
        }
        catch (Exception e)
        {
            FailTask(lease, new Failure(LeafErrors.ToolFailed, "exception:" + e.GetType().Name));
        }
        finally
        {
            Set(WorkerState.Idle, null, null);
        }
    }

    private void RunNode(Lease lease, TaskInfo task)
    {
        var steps = _tasks.GetSteps(Identity, lease.Task);
        Set(WorkerState.Working, lease.Task, steps.Ok && steps.Value.Count > 0 ? steps.Value[0].ToolId : null);
        var role = Role(task.ProjectId);
        var run = _orch.RunNode(Identity, lease, role, CancellationToken.None);
        if (!run.Ok)
        {
            FailTask(lease, run.Failure!);
            return;
        }
        Ended(run.Value.Task, run.Value.Failure);
    }

    private void RunSteps(Lease lease)
    {
        while (true)
        {
            var steps = _tasks.GetSteps(Identity, lease.Task);
            if (!steps.Ok)
            {
                FailTask(lease, steps.Failure!);
                return;
            }
            var next = steps.Value.Where(s => !s.Done).OrderBy(s => s.Sequence).FirstOrDefault();
            if (next is null)
            {
                Finish(lease, steps.Value);
                return;
            }
            var beat = _tasks.Heartbeat(Identity, lease);
            if (!beat.Ok)
            {
                Error(beat.Failure!);
                return;
            }
            if (beat.Value.CancelRequested)
            {
                var cancelled = _tasks.Move(Identity, lease, TaskState.Cancelled);
                if (!cancelled.Ok) Error(cancelled.Failure!);
                return;
            }
            // Asked to stop between steps: leave the task; its lease runs out and a later sweep finds it (B5 A).
            if (_stop.IsCancellationRequested) return;
            Set(WorkerState.Working, lease.Task, next.ToolId);
            var run = _bus.RunStep(Identity, lease, next.Sequence, CancellationToken.None);
            if (!run.Ok)
            {
                FailTask(lease, run.Failure!);
                return;
            }
            if (run.Value.Outcome is not ("succeeded" or "cached"))
            {
                // A cancel asked for while the step ran: the bus kept nothing and left the task to its holder.
                if (_tasks.GetTask(Identity, lease.Task) is { Ok: true, Value.State: TaskState.CancelRequested })
                {
                    var cancelled = _tasks.Move(Identity, lease, TaskState.Cancelled);
                    if (!cancelled.Ok) Error(cancelled.Failure!);
                    return;
                }
                Ended(run.Value.Task, run.Value.Failure);
                return;
            }
        }
    }

    /// <summary>Every step is done: VERIFYING, then COMPLETED with the outputs as evidence, or NEEDS_REVIEW when there
    /// is no output or an output must be reviewed (B4, B7 A: never completed by itself then).</summary>
    private void Finish(Lease lease, IReadOnlyList<StepInfo> steps)
    {
        var outputs = steps.SelectMany(s => s.Outputs).Distinct().Take(TaskStore.MaxEvidence).ToList();
        bool review = outputs.Count == 0;
        foreach (var o in outputs)
        {
            var a = _art.GetArtifact(Identity, o);
            if (!a.Ok || a.Value.State is not (ArtifactState.Ready or ArtifactState.Approved)) review = true;
        }
        var verifying = _tasks.Move(Identity, lease, TaskState.Verifying);
        if (!verifying.Ok)
        {
            Error(verifying.Failure!);
            return;
        }
        var end = review ? _tasks.Move(Identity, lease, TaskState.NeedsReview) : _tasks.Move(Identity, lease, TaskState.Completed, outputs);
        if (!end.Ok)
        {
            FailTask(lease, end.Failure!);
            return;
        }
        Ended(end.Value, null);
    }

    /// <summary>The newest enabled role of the switch in the project (<see cref="RoleName"/>, or <c>local-worker-N</c>
    /// once it was made again: a role's name stays taken after it is disabled, S6.14), or none (the orchestrator then
    /// refuses the node: AGENT_PROFILE_DENIED).</summary>
    private Guid? Role(ProjectId project)
    {
        var list = _orch.ListProfiles(Identity, project);
        if (!list.Ok) return null;
        return list.Value.Where(p => IsRoleName(p.Name) && !p.Disabled).OrderByDescending(p => p.CreatedAt).Select(p => (Guid?)p.Id).FirstOrDefault();
    }

    /// <summary><see cref="RoleName"/> or <see cref="RoleName"/>-N (the same rule as Leaf.Workspace's WorkerSwitch).</summary>
    public static bool IsRoleName(string? name) =>
        name == RoleName || (name is not null && name.Length > RoleName.Length + 1 && name.StartsWith(RoleName + "-", StringComparison.Ordinal)
                             && name[(RoleName.Length + 1)..].All(char.IsAsciiDigit));

    private void Ended(TaskInfo? task, Failure? failure)
    {
        if (failure is not null) Error(failure);
        lock (_gate)
        {
            if (task?.State == TaskState.Completed) _completed++;
            else if (task?.State == TaskState.Failed) _failed++;
        }
    }

    /// <summary>Fails the task (when the worker still holds it) with <paramref name="failure"/>'s code, and records it.</summary>
    private void FailTask(Lease lease, Failure failure)
    {
        Error(failure);
        try
        {
            var moved = _tasks.Move(Identity, lease, TaskState.Failed, error: failure.Error);
            if (moved.Ok) lock (_gate) _failed++;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Error(new Failure(LeafErrors.ToolFailed, "exception:" + e.GetType().Name));
        }
    }

    private void Error(Failure failure)
    {
        lock (_gate)
        {
            _lastError = failure.Code;
            _lastDetail = failure.Detail;
            _lastErrorAt = Now;
        }
    }

    private void Set(WorkerState state, TaskId? task, string? tool)
    {
        lock (_gate)
        {
            _state = state;
            _task = task;
            _tool = tool;
        }
    }
}
