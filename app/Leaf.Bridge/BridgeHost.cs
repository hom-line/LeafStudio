using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Workspace;

namespace Leaf.Bridge;

/// <summary>Off; listening; another Leaf Studio has the pipe (tried again by itself); the pipe cannot be made.</summary>
public enum BridgeState { Off, Listening, InUse, Failed }

/// <summary>S6.40: what became of handing a folder to Leaf Chat. <see cref="Path"/>: the folder as checked; <see cref="Error"/>: why not.</summary>
public enum WorkdirResult { Ready, Sent, NotConnected, Refused }

public sealed record WorkdirOffer(WorkdirResult Result, string? Path = null, string? Error = null);

/// <summary>S6.34 (H1, H2 A): the named pipe and what is said on it: JSON-RPC 2.0, one message a line. Only this Windows user
/// on this computer can open the pipe. A connection can do nothing before it has proved the one pairing (or made it, with
/// the code the person reads from the window and the person's yes). It exists only while the switch is on.</summary>
[SupportedOSPlatform("windows")]
public sealed class BridgeHost : IDisposable
{
    public const int MaxConnections = 4, MaxCodeTries = 5, MaxPerMinute = 60, MaxAtOnce = 4, MaxWritesPerMinute = 20;

    private readonly BridgeStore _store;
    private readonly IStudioPort _port;
    private readonly IPairingStore _pairings;
    private readonly BridgeActions _actions;
    private readonly TimeProvider _clock;
    private readonly string _pipe;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(MaxConnections);
    private readonly ConcurrentDictionary<Connection, bool> _open = new();
    private readonly object _gate = new();
    private readonly Queue<DateTimeOffset> _calls = new(), _writes = new();
    // agy S6.45 #11: Leaf Studio's own Leaf Chat has its own limits (a busy program outside does not stop it, nor the other way)
    private readonly Queue<DateTimeOffset> _localCalls = new(), _localWrites = new();
    private readonly Dictionary<Guid, (string Hmac, JsonObject Result)> _shown = [];
    private readonly Queue<Guid> _shownOrder = new();
    private Pending? _ask;
    private Task _asking = Task.CompletedTask;
    private Pairing? _pairing;
    private string? _code;
    private DateTimeOffset _codeUntil;
    private int _codeTries, _revoked;
    private Task? _loop;
    private readonly ChatUploads? _uploads;
    private readonly Dictionary<ProjectId, Queue<DateTimeOffset>> _uploadStarts = [];
    private readonly Pairing _local;
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<JsonObject>> _localWaits = new();

    /// <summary>S6.45 (U1 A): the pairing of the Leaf Chat inside Leaf Studio, in the record. It is never saved and needs no code:
    /// it is this program itself.</summary>
    public static readonly Guid LocalPairingId = Guid.Parse("6c656166-6368-4174-8000-696e73696465");
    public static readonly ClientInfo LocalClient = new("Leaf Studio Leaf Chat", "1", "in-app");

    /// <summary><paramref name="uploads"/> (S6.38): where pictures and PDFs wait; without it there are no uploads. The host owns it.</summary>
    public BridgeHost(BridgeStore store, IStudioPort port, IPairingStore pairings, string pipe, TimeProvider? clock = null, ChatUploads? uploads = null)
    {
        (_store, _port, _pairings, _pipe, _clock, _uploads) = (store, port, pairings, pipe, clock ?? TimeProvider.System, uploads);
        _actions = new BridgeActions(store, port, uploads);
        _pairing = pairings.Load();
        _local = new Pairing(LocalPairingId, RandomNumberGenerator.GetBytes(32), LocalClient, _clock.GetUtcNow());
    }

    /// <summary>How long a connection may stay without a hello, and then without a pairing; how long the person has to
    /// answer (tests make them shorter).</summary>
    internal TimeSpan HelloTime { get; init; } = TimeSpan.FromSeconds(10);
    internal TimeSpan PairTime { get; init; } = TimeSpan.FromMinutes(2);
    /// <summary>S6.37 (Y4 A): how long a request waits for the person.</summary>
    internal TimeSpan ConfirmTime { get; init; } = TimeSpan.FromMinutes(10);
    internal TimeSpan RetryTime { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>S6.38 (U5 A): uploads Leaf Chat may begin in one project within 24 hours; how often waiting uploads are looked at.</summary>
    internal int DayUploads { get; set; } = 50;
    internal TimeSpan ExpireEvery { get; init; } = TimeSpan.FromSeconds(30);

    public BridgeState State { get; private set; }
    /// <summary>Something the window shows changed (any thread).</summary>
    public event Action? Changed;
    /// <summary>S6.35: Leaf Chat added, took back or cancelled something (any thread).</summary>
    public event Action? Wrote;
    /// <summary>S6.37: a request the person was asked came to its end: its status and its error (any thread).</summary>
    public event Action<ChatRequest, string, string?>? Ended;
    public int Connected => _open.Keys.Count(c => c.Paired is not null);
    public Pairing? Paired { get { lock (_gate) return _pairing; } }

    /// <summary>leaf-studio.bridge. and 16 letters of the SHA-256 of this Windows user's SID.</summary>
    public static string PipeName()
    {
        using var me = WindowsIdentity.GetCurrent();
        return "leaf-studio.bridge." + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(me.User!.Value)))[..16];
    }

    // ------------------------------------------------------------------ the pipe

    public void Start()
    {
        if (_loop is not null) return;
        _loop = Task.Run(Listen);
        if (_uploads is { } uploads) _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    await Task.Delay(ExpireEvery, _clock, _stop.Token).ConfigureAwait(false);
                    uploads.Expire();
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    /// <summary>Ends every connection and the pipe. Waits at most two seconds.</summary>
    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        DropAll("shutdown");
        _stop.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(1)); }
        catch (AggregateException) { }
        foreach (var c in _open.Keys) c.Close();
        // a request that waits ends at once and is recorded; a long copy is not waited for
        Task asking;
        lock (_gate) asking = _asking;
        try { asking.Wait(TimeSpan.FromSeconds(1)); }
        catch (AggregateException) { }
        _uploads?.Dispose();
        Set(BridgeState.Off);
    }

    /// <summary>This user only, and nobody who comes over the network, not even this user.</summary>
    internal static PipeSecurity Security()
    {
        using var me = WindowsIdentity.GetCurrent();
        var s = new PipeSecurity();
        s.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        s.AddAccessRule(new PipeAccessRule(me.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return s;
    }

    private async Task Listen()
    {
        bool first = true;
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            bool slot = false;
            try
            {
                await _slots.WaitAsync(_stop.Token).ConfigureAwait(false);
                slot = true;
                pipe = NamedPipeServerStreamAcl.Create(_pipe, PipeDirection.InOut, MaxConnections, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : 0), 64 * 1024, 64 * 1024, Security());
                first = false;
                Set(BridgeState.Listening);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                var c = new Connection(this, pipe);
                _open[c] = true;
                pipe = null;
                slot = false;
                _ = Task.Run(async () =>
                {
                    try { await c.Run(_stop.Token).ConfigureAwait(false); }
                    finally
                    {
                        c.Close();
                        _open.TryRemove(c, out bool _);
                        _slots.Release();
                        Changed?.Invoke();
                    }
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // the name is taken (another Leaf Studio), or a client left while it was connecting
                if (pipe is null) Set(e is UnauthorizedAccessException ? BridgeState.InUse : BridgeState.Failed);
                try { await Task.Delay(pipe is null ? RetryTime : TimeSpan.FromMilliseconds(50), _stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
            finally
            {
                if (pipe is not null) await pipe.DisposeAsync().ConfigureAwait(false);
                if (slot) _slots.Release();
            }
        }
    }

    private void Set(BridgeState state)
    {
        if (State == state) return;
        State = state;
        Changed?.Invoke();
    }

    private void DropAll(string reason, Connection? except = null)
    {
        var bye = new JsonObject { ["reason"] = reason };
        var sends = _open.Keys.Where(c => c != except && c.Paired is not null).Select(c => c.Leave((JsonObject)bye.DeepClone())).ToArray();
        try { Task.WaitAll(sends, TimeSpan.FromMilliseconds(500)); }
        catch (AggregateException) { }
        foreach (var c in _open.Keys) if (c != except) c.Close();
    }

    /// <summary>event.ui.changed, after the theme or the language changed.</summary>
    public void UiChanged(StudioView view)
    {
        var ui = BridgeActions.Ui(view);
        ui["tokens"] = new JsonObject(view.Tokens.Select(t => KeyValuePair.Create(t.Key, (JsonNode?)t.Value)));
        foreach (var c in _open.Keys.Where(c => c.Paired is not null)) _ = c.Event("event.ui.changed", (JsonObject)ui.DeepClone());
    }

    // ------------------------------------------------------------------ the terminal's folder (S6.40)

    /// <summary>S6.40 (W1, W2 A): checks a folder of a project for <see cref="OfferWorkdir"/> and sends nothing: <see cref="WorkdirResult.Ready"/>
    /// with its full path, or why it cannot be handed over. Reads folders: not on the window's thread.</summary>
    public WorkdirOffer CheckWorkdir(ProjectId project, RootId root, string relative) => Prepare(project, root, relative, out _, out _);

    /// <summary>S6.40 (W1-W5 A): the person pressed 在終端機開啟 and agreed: the folder's full path goes to the paired Leaf Chat that is
    /// connected now, as event.workdir.offered, and nowhere else. Not connected: nothing is sent and nothing waits (W4 A). Checked again
    /// here, and recorded without the full path (W5 A). Leaf Chat cannot ask for it: there is no action for it.</summary>
    public async Task<WorkdirOffer> OfferWorkdir(ProjectId project, RootId root, string relative)
    {
        var ready = Prepare(project, root, relative, out var folder, out var info);
        if (ready.Result != WorkdirResult.Ready) return ready;
        var pairing = Paired;
        var to = pairing is null ? [] : _open.Keys.Where(c => ReferenceEquals(c.Paired, pairing)).ToList();
        if (pairing is null || to.Count == 0 || _stop.IsCancellationRequested) return new WorkdirOffer(WorkdirResult.NotConnected);
        var offer = Guid.CreateVersion7();
        var value = new JsonObject
        {
            ["offerId"] = offer.ToString("D"), ["projectId"] = LeafIds.Format(project), ["rootId"] = LeafIds.Format(root), ["relativePath"] = folder!.Relative,
            ["path"] = folder.Path, ["access"] = info!.Access == RootAccess.ReadWrite ? "read_write" : "read", ["offeredAt"] = Cut.Iso(_clock.GetUtcNow()),
        };
        if (BridgeContract.CheckEvent(BridgeContract.WorkdirOffered, value) is not null) return new WorkdirOffer(WorkdirResult.Refused, Error: BridgeFault.Schema);
        // the record has where in the project, never the full path
        string targets = BridgeContract.Text(new JsonArray("root:" + LeafIds.Format(root) + "/" + folder.Relative));
        var row = _store.Begin(new BridgeStore.ActionStart(offer, pairing.Id, LeafIds.Format(project), BridgeContract.WorkdirOffer,
            Hmac(pairing, BridgeContract.WorkdirOffer + "\n" + LeafIds.Format(project) + "\n" + targets), targets, "-", false, true));
        if (!row.Ok) return new WorkdirOffer(WorkdirResult.Refused, Error: BridgeFault.Audit);
        // after agy's review: the record may have waited for the database; the pairing, the permission and the folder once more, now
        var again = Prepare(project, root, relative, out var still, out _);
        to = [.. to.Where(c => ReferenceEquals(c.Paired, pairing))];
        if (!Open(pairing) || to.Count == 0 || again.Result != WorkdirResult.Ready || still!.Path != folder.Path)
        {
            var why = again.Result == WorkdirResult.Refused ? again.Error! : BridgeFault.Revoked;
            _store.End(row.Value, "denied", why);
            return again.Result == WorkdirResult.Refused ? again : new WorkdirOffer(WorkdirResult.NotConnected);
        }
        // the first connection that takes it is enough: one that does not read does not hold the answer up (after agy's review)
        var sends = to.Select(c => c.Event(BridgeContract.WorkdirOffered, (JsonObject)value.DeepClone())).ToList();
        bool sent = false;
        while (!sent && sends.Count > 0)
        {
            var done = await Task.WhenAny(sends).ConfigureAwait(false);
            sends.Remove(done);
            sent = done.Result;
        }
        _store.End(row.Value, sent ? "succeeded" : "failed", sent ? null : BridgeFault.Failed);
        return sent ? new WorkdirOffer(WorkdirResult.Sent, folder.Path) : new WorkdirOffer(WorkdirResult.NotConnected);
    }

    private WorkdirOffer Prepare(ProjectId project, RootId root, string relative, out ChatWorkdirFolder? folder, out RootInfo? info)
    {
        (folder, info) = (null, null);
        if (_stop.IsCancellationRequested || Paired is null) return new WorkdirOffer(WorkdirResult.NotConnected);
        // a project Leaf Chat may read now (W2 A); its folders as the registry checks them (no link on the way)
        var (allowed, fault) = _store.Project(project, cloud: false);
        if (allowed is null) return new WorkdirOffer(WorkdirResult.Refused, Error: fault!.Code);
        var roots = _store.CheckedRoots(project);
        if (!roots.Ok) return new WorkdirOffer(WorkdirResult.Refused, Error: roots.Failure!.Code);
        if (roots.Value.FirstOrDefault(r => r.Id == root) is not { } at) return new WorkdirOffer(WorkdirResult.Refused, Error: LeafErrors.RegistryNotFound.Code);
        var checkedFolder = ChatWorkdir.Check(at, relative);
        if (!checkedFolder.Ok) return new WorkdirOffer(WorkdirResult.Refused, Error: checkedFolder.Failure!.Code);
        (folder, info) = (checkedFolder.Value, at);
        return new WorkdirOffer(WorkdirResult.Ready, folder.Path);
    }

    // ------------------------------------------------------------------ pairing (H2 A)

    /// <summary>Six digits for two minutes; a new call makes a new code.</summary>
    public string BeginPairing()
    {
        lock (_gate)
        {
            _codeUntil = _clock.GetUtcNow() + TimeSpan.FromMinutes(2);
            _codeTries = 0;
            return _code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    public void EndPairing()
    {
        lock (_gate) _code = null;
    }

    /// <summary>The code can still be used.</summary>
    public bool PairingOpen { get { lock (_gate) return _code is not null && _clock.GetUtcNow() < _codeUntil; } }

    /// <summary>全部撤銷: the pairing is gone, every project is closed, and everyone connected is cut off. False: something could
    /// not be written (nobody is connected any more all the same).</summary>
    public bool RevokeAll()
    {
        lock (_gate)
        {
            _revoked++;
            _pairing = null;
            _code = null;
            _shown.Clear();
            _shownOrder.Clear();
        }
        DropAll("user");
        bool ok = _store.RevokeAll().Ok;
        try { _pairings.Delete(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ok = false; }
        Changed?.Invoke();
        return ok;
    }

    private bool TakeCode(string code)
    {
        lock (_gate)
        {
            if (_code is null || _clock.GetUtcNow() >= _codeUntil) return false;
            bool right = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(code), Encoding.ASCII.GetBytes(_code));
            if (right || ++_codeTries >= MaxCodeTries) _code = null;        // used once, or given up
            if (right) return true;
        }
        Changed?.Invoke();
        return false;
    }

    /// <summary>It may still write: not after 停止 either.</summary>
    private bool Open(Pairing p) => !_stop.IsCancellationRequested && Live(p);

    /// <summary>The pairing of the program outside, or (S6.45) Leaf Studio's own Leaf Chat.</summary>
    private bool Live(Pairing? p) => ReferenceEquals(p, _local) || IsCurrent(p);

    private bool IsCurrent(Pairing? p) => p is not null && ReferenceEquals(Paired, p);

    private bool Rate(Queue<DateTimeOffset>? which = null) => Count(which ?? _calls, which is not null && which != _calls);

    private bool Rate(Pairing pairing, bool writes) => ReferenceEquals(pairing, _local) ? Count(writes ? _localWrites : _localCalls, writes) : Rate(writes ? _writes : null);

    private bool Count(Queue<DateTimeOffset> calls, bool writes)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            while (calls.TryPeek(out var old) && now - old >= TimeSpan.FromMinutes(1)) calls.Dequeue();
            if (calls.Count >= (writes ? MaxWritesPerMinute : MaxPerMinute)) return false;
            calls.Enqueue(now);
            return true;
        }
    }

    // ------------------------------------------------------------------ one action

    private static JsonObject Answer(string invocation, string action, string status, string summary, JsonObject? output = null, BridgeFault? fault = null)
    {
        var o = new JsonObject { ["invocationId"] = invocation, ["status"] = status, ["risk"] = BridgeContract.Risk(action), ["summary"] = summary };
        if (output is not null) o["output"] = output;
        if (fault is not null) o["error"] = fault.Json();
        return o;
    }

    private static JsonObject Written(string invocation, string action, string targets)
    {
        var (output, summary) = BridgeActions.Written(action, targets);
        var o = Answer(invocation, action, "succeeded", summary, output);
        o["undo"] = new JsonObject { ["available"] = true };
        return o;
    }

    private static string Hmac(Pairing pairing, string text) => Convert.ToHexStringLower(HMACSHA256.HashData(pairing.Key, Encoding.UTF8.GetBytes(text)));

    /// <summary>S6.35 (Q5 A): takes back what this pairing added, when nobody decided or changed it. Asked again, it answers the same.</summary>
    private JsonObject Undo(Pairing pairing, string invocation, CancellationToken cancel = default)
    {
        JsonObject No(BridgeFault f, string status = "denied") => Answer(invocation, BridgeContract.Undo, status, f.Code, fault: f);
        if (cancel.IsCancellationRequested) return No(new BridgeFault(BridgeFault.Cancelled), "cancelled");
        if (!Rate(pairing, false) || !Rate(pairing, true)) return No(new BridgeFault(BridgeFault.RateLimit, "", true));
        Guid? row = null;
        try
        {
            var done = _store.Done(pairing.Id, Guid.Parse(invocation));
            var start = new BridgeStore.ActionStart(Guid.CreateVersion7(), pairing.Id, done?.Project, BridgeContract.Undo, Hmac(pairing, BridgeContract.Undo + "\n" + invocation),
                done?.Targets ?? "[]", done?.Model ?? "-", false, false);
            JsonObject Denied(BridgeFault f) => _store.Begin(start, f.Code).Ok ? No(f) : No(new BridgeFault(BridgeFault.Audit), "failed");
            if (done is not { } was) return Denied(BridgeFault.Of(new Failure(LeafErrors.RegistryNotFound, "invocation")));
            var project = ProjectId.FromGuid(Guid.Parse(was.Project));
            if (_store.Project(project, false).Fault is { } closed) return Denied(closed);
            if (!_store.Editable(project)) return Denied(BridgeStore.NoWrite);
            if (_store.TakenBack(pairing.Id, was.Targets)) return Answer(invocation, BridgeContract.Undo, "succeeded", "already taken back");
            var begun = _store.Begin(start);
            if (!begun.Ok) return No(new BridgeFault(BridgeFault.Audit), "failed");
            row = begun.Value;
            var (kind, id) = BridgeActions.Made(was.Targets);
            _store.Commit(begun.Value, start, project, adds: false, () => Open(pairing), () =>
            {
                if (_store.TakeBack(kind, id) is { } no)
                    throw new BridgeActions.Stop(no.Error == LeafErrors.ProposalState || no.Error == LeafErrors.NoteLifecycleDenied || no.Error == LeafErrors.ArtifactState || no.Error == LeafErrors.WorkflowState ? new BridgeFault(BridgeFault.UndoConflict, kind) : BridgeFault.Of(no));
            });
            Wrote?.Invoke();
            return Answer(invocation, BridgeContract.Undo, "succeeded", "taken back");
        }
        catch (BridgeActions.Stop s)
        {
            if (row is { } r) _store.End(r, "denied", s.Fault.Code);
            // the same call on another connection was first
            if (s.Fault.Code == BridgeFault.UndoConflict && _store.Done(pairing.Id, Guid.Parse(invocation)) is { } same && _store.TakenBack(pairing.Id, same.Targets))
                return Answer(invocation, BridgeContract.Undo, "succeeded", "already taken back");
            return No(s.Fault);
        }
        catch (Exception)
        {
            if (row is { } r) _store.End(r, "failed", BridgeFault.Failed);
            return No(new BridgeFault(BridgeFault.Failed, "", true), "failed");
        }
    }

    /// <summary>Checks, writes the record, runs, checks again that it is still allowed, and only then answers (H6 A).</summary>
    private async Task<JsonObject> Invoke(Pairing pairing, JsonObject p, object owner, CancellationToken left, CancellationToken cancel)
    {
        string action = (string)p["actionId"]!, invocation = (string)p["invocationId"]!;
        var origin = (JsonObject)p["origin"]!;
        bool cloud = (string)origin["modelLocation"]! == "cloud";
        JsonObject No(BridgeFault f, string status = "denied") => Answer(invocation, action, status, f.Code, fault: f);

        if (!Rate(pairing, false)) return No(new BridgeFault(BridgeFault.RateLimit, "", true));
        // the project of view.open is in its input
        var input = (JsonObject)p["input"]!;
        bool known = BridgeContract.Actions.Contains(action);
        string? bad = known ? BridgeContract.CheckInput(action, input) : null;
        string? projectText = bad is null && action == "view.open" ? (string?)input["projectId"] ?? (string?)p["projectId"] : (string?)p["projectId"];
        // keyed, so that the few words of a search cannot be guessed from the record
        string hmac = Hmac(pairing, action + "\n" + projectText + "\n" + BridgeContract.Text(input));
        var start = new BridgeStore.ActionStart(Guid.Parse(invocation), pairing.Id, projectText, action, hmac, known && bad is null ? BridgeActions.Targets(action, input) : "[]",
            new string([.. ((string)origin["modelId"]!).Where(ch => !char.IsControl(ch))]), cloud, (bool)origin["userInitiated"]!);
        JsonObject Denied(BridgeFault f) => _store.Begin(start, f.Code).Ok ? No(f) : No(new BridgeFault(BridgeFault.Audit), "failed");

        if (!known) return Denied(new BridgeFault(BridgeFault.Unsupported, "action"));
        if (bad is not null) return Denied(new BridgeFault(BridgeFault.Schema, bad));
        if (projectText is null && BridgeActions.NeedsProject(action)) return Denied(new BridgeFault(BridgeFault.Schema, "params.projectId"));
        ProjectInfo? project = null;
        if (projectText is not null)
        {
            (project, var fault) = _store.Project(ProjectId.FromGuid(Guid.Parse(projectText)), cloud);
            if (fault is not null) return Denied(fault);
        }
        // the same call again (a lost answer): a page is not opened twice; reading again changes nothing
        lock (_gate)
            if (_shown.TryGetValue(start.Invocation, out var before))
            {
                if (before.Hmac == hmac) return (JsonObject)before.Result.DeepClone();
                return No(new BridgeFault(BridgeFault.Schema, "params.invocationId"));
            }

        bool dry = (bool?)p["dryRun"] == true;
        if (BridgeContract.Asks(action)) return await Request(pairing, start, project!, input, dry, left, cancel).ConfigureAwait(false);
        BridgeActions.Planned? plan = null;
        if (BridgeContract.Writes(action))
            try
            {
                if (!_store.Editable(project!.Id)) return Denied(BridgeStore.NoWrite);
                if (_store.Done(pairing.Id, start.Invocation) is { } done)
                    return done.Hmac == hmac ? Written(invocation, action, done.Targets) : Denied(new BridgeFault(BridgeFault.Schema, "params.invocationId"));
                if (!Rate(pairing, true)) return Denied(new BridgeFault(BridgeFault.RateLimit, "writes", true));
                plan = _actions.Prepare(action, project, input, pairing.Id, owner);
                if (!dry) start = start with { Targets = plan.Targets };       // the new ID is in the record before it exists
            }
            catch (BridgeActions.Stop s) { return Denied(s.Fault); }
            catch (Exception) { return Denied(new BridgeFault(BridgeFault.Failed)); }

        var row = _store.Begin(start);
        if (!row.Ok) return No(new BridgeFault(BridgeFault.Audit), "failed");
        if (dry)
        {
            _store.End(row.Value, "succeeded", null);
            return Answer(invocation, action, "succeeded", "allowed (dry run)");
        }
        JsonObject answer;
        try
        {
            if (plan is not null)
            {
                // agy S6.45 #4: 停止 before anything is written
                cancel.ThrowIfCancellationRequested();
                if (plan.Before is { } before) await before(cancel).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                _store.Commit(row.Value, start, project!.Id, adds: plan.Answer is null, () => Open(pairing), plan.Write);
                plan.After?.Invoke();
                Wrote?.Invoke();
                if (plan.Answer is { } now)
                {
                    var (said, how) = now();
                    return Answer(invocation, action, "succeeded", how, said);
                }
                return Written(invocation, action, plan.Targets);
            }
            cancel.ThrowIfCancellationRequested();
            var (output, summary) = await _actions.Run(action, project, input, cloud, cancel, pairing.Id).ConfigureAwait(false);
            // reading can take a while: what was closed meanwhile does not leave
            if (!Live(pairing)) throw new BridgeActions.Stop(new BridgeFault(BridgeFault.Revoked));
            var shown = project?.Id ?? (output["project"] is JsonObject seen ? ProjectId.FromGuid(Guid.Parse((string)seen["id"]!)) : null);       // the window's own project
            if (shown is { } still && _store.Project(still, cloud).Fault is { } closed) throw new BridgeActions.Stop(closed);
            answer = Answer(invocation, action, "succeeded", summary, output);
            _store.End(row.Value, "succeeded", null);
        }
        catch (BridgeActions.Stop s)
        {
            _store.End(row.Value, "denied", s.Fault.Code);
            return No(s.Fault);
        }
        catch (OperationCanceledException)
        {
            _store.End(row.Value, "cancelled", BridgeFault.Cancelled);
            return No(new BridgeFault(BridgeFault.Cancelled), "cancelled");
        }
        catch (Exception)
        {
            // whatever it is, its text stays here: it could hold a path
            _store.End(row.Value, "failed", BridgeFault.Failed);
            return No(new BridgeFault(BridgeFault.Failed, "", true), "failed");
        }
        if (BridgeContract.Risk(action) == "R1") Keep(start.Invocation, hmac, answer);
        return answer;
    }

    /// <summary>S6.45 (U1 A): an action of the Leaf Chat inside Leaf Studio. The same checks, record, permissions and limits as on the
    /// pipe (as the pairing <see cref="LocalPairingId"/>, model location local); an R3 request waits here for the person's answer in
    /// Leaf Studio's window (at most <see cref="ConfirmTime"/>). <paramref name="cancel"/>: 停止 (an R3 request is taken back while it waits).</summary>
    public async Task<JsonObject> InvokeLocal(string action, Guid? project, JsonObject input, string model, bool userInitiated, CancellationToken cancel)
    {
        var invocation = Guid.CreateVersion7();
        string id = invocation.ToString("D");
        if (_stop.IsCancellationRequested) return Answer(id, action, "denied", BridgeFault.Revoked, fault: new BridgeFault(BridgeFault.Revoked));
        if (action == BridgeContract.Undo)
        {
            if (BridgeContract.CheckMethod(BridgeContract.Undo, input) is { } wrong) return Answer(id, action, "denied", BridgeFault.Schema, fault: new BridgeFault(BridgeFault.Schema, wrong));
            return await Task.Run(() => Undo(_local, (string)input["invocationId"]!, cancel), CancellationToken.None).ConfigureAwait(false);
        }
        string name = new([.. model.Where(ch => !char.IsControl(ch)).Take(200)]);
        var p = new JsonObject
        {
            ["actionId"] = action, ["invocationId"] = id, ["input"] = input.DeepClone(),
            ["origin"] = new JsonObject { ["modelId"] = name.Length > 0 ? name : "-", ["modelLocation"] = "local", ["userInitiated"] = userInitiated },
        };
        if (project is { } inside) p["projectId"] = inside.ToString("D");
        TaskCompletionSource<JsonObject>? waits = null;
        if (BridgeContract.Actions.Contains(action) && BridgeContract.Asks(action))
            _localWaits[invocation] = waits = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        // agy S6.45 #4: 停止 in Leaf Studio's settings stops what Leaf Chat started, as it does on the pipe
        CancellationTokenSource both;
        try { both = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, cancel); }
        catch (ObjectDisposedException) { return Answer(id, action, "denied", BridgeFault.Revoked, fault: new BridgeFault(BridgeFault.Revoked)); }
        using var linked = both;
        cancel = linked.Token;
        try
        {
            var answer = await Task.Run(() => Invoke(_local, p, _local, _stop.Token, cancel), CancellationToken.None).ConfigureAwait(false);
            if (waits is null || (string?)answer["status"] is not ("awaiting_confirmation" or "accepted")) return answer;
            using (cancel.Register(() => TakeBackRequest(_local, id))) return await waits.Task.ConfigureAwait(false);
        }
        finally { if (waits is not null) _localWaits.TryRemove(invocation, out _); }
    }

    /// <summary>The answer for the same call again.</summary>
    private void Keep(Guid invocation, string hmac, JsonObject answer)
    {
        lock (_gate)
        {
            _shown[invocation] = (hmac, (JsonObject)answer.DeepClone());
            _shownOrder.Enqueue(invocation);
            if (_shownOrder.Count > 200) _shown.Remove(_shownOrder.Dequeue());
        }
    }

    // ------------------------------------------------------------------ asking the person first (S6.37, Y4 A)

    /// <summary>The one request that is being checked, waits for the person or is carried out.</summary>
    private sealed class Pending(Guid invocation, string hmac, Pairing pairing, CancellationToken left) : IDisposable
    {
        public Guid Invocation { get; } = invocation;
        public string Hmac { get; } = hmac;
        public Pairing Pairing { get; } = pairing;
        /// <summary>The program left, 停止, or it took the request back.</summary>
        public CancellationTokenSource Gone { get; } = CancellationTokenSource.CreateLinkedTokenSource(left);
        public volatile bool Agreed;
        public void Dispose() => Gone.Dispose();
    }

    private async Task<JsonObject> Request(Pairing pairing, BridgeStore.ActionStart start, ProjectInfo project, JsonObject input, bool dry, CancellationToken left, CancellationToken cancel)
    {
        string invocation = start.Invocation.ToString("D"), action = start.Action;
        JsonObject No(BridgeFault f, string status = "denied") => Answer(invocation, action, status, f.Code, fault: f);
        JsonObject Denied(BridgeFault f) => _store.Begin(start, f.Code).Ok ? No(f) : No(new BridgeFault(BridgeFault.Audit), "failed");
        JsonObject Waits(bool agreed) => Answer(invocation, action, agreed ? "accepted" : "awaiting_confirmation", agreed ? "The person agreed. It is being done." : "Nothing has been done. The person has to agree in Leaf Studio's window first.");

        Pending? mine = null, other;
        if (!_store.Editable(project.Id)) return Denied(BridgeStore.NoWrite);
        lock (_gate)
        {
            other = _ask;
            if (other is null && !_stop.IsCancellationRequested) _ask = mine = new Pending(start.Invocation, start.InputHmac, pairing, left);
        }
        if (other is not null && other.Invocation == start.Invocation && ReferenceEquals(other.Pairing, pairing))
            return other.Hmac == start.InputHmac ? Waits(other.Agreed) : No(new BridgeFault(BridgeFault.Schema, "params.invocationId"));
        if (mine is null) return Denied(new BridgeFault(BridgeFault.Busy, "confirmation", true));
        bool handed = false;
        try
        {
            // after the place was taken: the same call cannot finish in between and be done twice
            if (_store.Asked(pairing.Id, start.Invocation) is { } before)
                return before.Hmac != start.InputHmac ? No(new BridgeFault(BridgeFault.Schema, "params.invocationId"))
                    : before.Status == "succeeded" ? Answer(invocation, action, "succeeded", "It was already done.")
                    : before.Status == "started" ? No(new BridgeFault(BridgeFault.Failed, "not_finished"), "failed") : No(new BridgeFault(before.Error ?? BridgeFault.Failed), before.Status);
            if (!Rate(pairing, true)) return Denied(new BridgeFault(BridgeFault.RateLimit, "writes", true));
            var (steps, export) = await _actions.Request(action, project, input, cancel).ConfigureAwait(false);
            var request = new ChatRequest(start.Invocation, project.Id, project.Name, pairing.Client, start.Model, start.Cloud, steps, export);
            if (!dry) start = start with { Targets = BridgeActions.Asked(request) };
            var row = _store.Begin(start);
            if (!row.Ok) return No(new BridgeFault(BridgeFault.Audit), "failed");
            if (dry)
            {
                _store.End(row.Value, "succeeded", null);
                return Answer(invocation, action, "succeeded", "allowed (dry run). Nothing has been done.");
            }
            handed = true;
            var work = Task.Run(() => AskPerson(mine, row.Value, start, request), CancellationToken.None);
            lock (_gate) _asking = work;
            return Waits(false);
        }
        catch (BridgeActions.Stop s) { return Denied(s.Fault); }
        catch (OperationCanceledException) { return Denied(new BridgeFault(BridgeFault.Cancelled)); }
        catch (Exception) { return Denied(new BridgeFault(BridgeFault.Failed)); }
        finally { if (!handed) Release(mine); }
    }

    private void Release(Pending mine)
    {
        lock (_gate) if (_ask == mine) _ask = null;
        mine.Dispose();
    }

    private async Task AskPerson(Pending mine, Guid row, BridgeStore.ActionStart start, ChatRequest request)
    {
        string invocation = start.Invocation.ToString("D");
        JsonObject answer;
        void Tell(string state) => Event(mine.Pairing, "event.action.confirmation", new JsonObject { ["invocationId"] = invocation, ["state"] = state });
        JsonObject End(string status, BridgeFault f)
        {
            _store.End(row, status, f.Code);
            return Answer(invocation, start.Action, status, f.Code, fault: f);
        }
        // the pairing and the permission, once more: after 同意 and before every single change
        BridgeFault? Closed() => !Open(mine.Pairing) ? new BridgeFault(BridgeFault.Revoked) : _store.Project(request.Project, start.Cloud).Fault ?? (_store.Editable(request.Project) ? null : BridgeStore.NoWrite);
        bool Still()
        {
            try { return Closed() is null; }
            catch (Exception) { return false; }           // the database was closed: 停止
        }
        try
        {
            using var late = new CancellationTokenSource(ConfirmTime);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(late.Token, mine.Gone.Token);
            Tell("shown");
            bool? yes;
            try { yes = await _port.Confirm(request, either.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { yes = null; }
            if (yes is null && late.IsCancellationRequested && !mine.Gone.IsCancellationRequested)
            {
                Tell("expired");
                answer = End("cancelled", new BridgeFault(BridgeFault.Expired));
            }
            else if (yes is null) answer = End("cancelled", new BridgeFault(BridgeFault.Cancelled));
            else if (yes == false)
            {
                Tell("rejected");
                answer = End("denied", new BridgeFault(BridgeFault.Rejected));
            }
            else if (Closed() is { } closed) answer = End("failed", closed);
            else if (!Agree(mine)) answer = End("cancelled", new BridgeFault(BridgeFault.Cancelled));
            else
            {
                Tell("approved");
                var done = await _port.Carry(request, Still).ConfigureAwait(false);
                if (!done.Ok) answer = End("failed", BridgeFault.Of(done.Failure!));
                else
                {
                    var (output, summary) = BridgeActions.Carried(request, done.Value);
                    _store.End(row, "succeeded", null);
                    answer = Answer(invocation, start.Action, "succeeded", summary, output);
                }
            }
        }
        catch (Exception)
        {
            try { answer = End("failed", new BridgeFault(BridgeFault.Failed)); }
            catch (Exception) { answer = Answer(invocation, start.Action, "failed", BridgeFault.Failed, fault: new BridgeFault(BridgeFault.Failed)); }      // closed: the row stays 沒有完成
        }
        Keep(start.Invocation, start.InputHmac, answer);
        Release(mine);
        // S6.45: Leaf Studio's own Leaf Chat waits for this answer (there is no connection to send it on)
        // a closed project's file names do not leave any more (agy S6.45 #11: not to Leaf Studio's own Leaf Chat either)
        bool shows = answer["output"] is null || Still();
        if (_localWaits.TryRemove(start.Invocation, out var waiting))
            waiting.TrySetResult(shows ? (JsonObject)answer.DeepClone() : Answer(invocation, start.Action, "denied", BridgeFault.Revoked, fault: new BridgeFault(BridgeFault.Revoked)));
        if (shows) Event(mine.Pairing, "event.action.completed", answer);
        Ended?.Invoke(request, (string)answer["status"]!, (string?)answer["error"]?["code"]);
        Wrote?.Invoke();
    }

    /// <summary>From here on it is done. False: the program left or took it back just before.</summary>
    private bool Agree(Pending mine)
    {
        lock (_gate) return mine.Agreed = !mine.Gone.IsCancellationRequested;
    }

    private void Event(Pairing pairing, string name, JsonObject value)
    {
        foreach (var c in _open.Keys.Where(c => ReferenceEquals(c.Paired, pairing))) _ = c.Event(name, (JsonObject)value.DeepClone());
    }

    /// <summary>The program takes its own request back, while it waits.</summary>
    private bool TakeBackRequest(Pairing pairing, string invocation)
    {
        lock (_gate)
        {
            if (_ask is not { Agreed: false } ask || !ReferenceEquals(ask.Pairing, pairing) || ask.Invocation != Guid.Parse(invocation)) return false;
            // agy S6.45 #11: in the lock, synchronously (the request may be released and disposed right after)
            try { ask.Gone.Cancel(); }
            catch (ObjectDisposedException) { }
            catch (AggregateException) { }
            return true;
        }
    }

    // ------------------------------------------------------------------ one connection

    // ------------------------------------------------------------------ uploads (S6.38, U2 A)

    /// <summary>upload.begin, upload.chunk, upload.commit for one connection. A wrong call is an RPC error; nothing is recorded, because
    /// nothing is added to a project before artifact.save.</summary>
    private JsonObject Upload(string method, JsonObject p, object owner)
    {
        if (_uploads is not { } uploads) throw new Rpc(-32601, new BridgeFault(BridgeFault.Unsupported, "upload"));
        // the pieces of one file are not counted: there is one upload at a time, of at most 50 MB. After agy's review: a piece that is
        // refused is counted
        if (method != "upload.chunk" && !Rate()) throw new Rpc(-32002, new BridgeFault(BridgeFault.RateLimit, "", true));
        T Must<T>(Result<T> r)
        {
            if (r.Ok) return r.Value;
            if (method == "upload.chunk" && !Rate()) throw new Rpc(-32002, new BridgeFault(BridgeFault.RateLimit, "", true));
            throw new Rpc(-32003, BridgeFault.Of(r.Failure!));
        }
        try
        {
            switch (method)
            {
                case "upload.begin":
                {
                    var project = ProjectId.FromGuid(Guid.Parse((string)p["projectId"]!));
                    if (_store.Project(project, false).Fault is { } closed) throw new Rpc(-32003, closed);
                    if (!_store.Editable(project)) throw new Rpc(-32003, BridgeStore.NoWrite);
                    lock (_gate)
                    {
                        var now = _clock.GetUtcNow();
                        if (!_uploadStarts.TryGetValue(project, out var starts)) _uploadStarts[project] = starts = new();
                        while (starts.Count > 0 && now - starts.Peek() >= TimeSpan.FromDays(1)) starts.Dequeue();
                        if (starts.Count >= DayUploads) throw new Rpc(-32003, new BridgeFault(BridgeFault.RateLimit, "day"));
                        var id = Must(uploads.Begin(owner, project, (string)p["mediaType"]!, (long)p["size"]!, (string)p["sha256"]!));
                        starts.Enqueue(now);
                        return new JsonObject { ["uploadId"] = id.ToString("D"), ["chunkBytes"] = ChatUploads.ChunkBytes };
                    }
                }
                case "upload.chunk":
                {
                    string text = (string)p["data"]!;
                    byte[] data = new byte[text.Length / 4 * 3];
                    if (text.Length % 4 != 0 || !Convert.TryFromBase64String(text, data, out int length))
                    {
                        if (!Rate()) throw new Rpc(-32002, new BridgeFault(BridgeFault.RateLimit, "", true));
                        throw new Rpc(-32602, new BridgeFault(BridgeFault.Schema, "params.data"));
                    }
                    long received = Must(uploads.Chunk(Guid.Parse((string)p["uploadId"]!), owner, (long)p["offset"]!, data.AsSpan(0, length)));
                    return new JsonObject { ["received"] = received };
                }
                default:
                {
                    var ready = Must(uploads.Commit(Guid.Parse((string)p["uploadId"]!), owner));
                    return new JsonObject { ["uploadId"] = ready.Id.ToString("D"), ["size"] = ready.Size, ["sha256"] = ready.Sha256, ["state"] = "ready" };
                }
            }
        }
        catch (Rpc) { throw; }
        // after agy's review: whatever else happens (the database, the disk, memory) is an answer, not the end of the connection
        catch (Exception) { throw new Rpc(-32003, new BridgeFault(BridgeFault.Failed, "", true)); }
    }

    private sealed class Rpc(int code, BridgeFault fault) : Exception(fault.Code)
    {
        public int Code { get; } = code;
        public BridgeFault Fault { get; } = fault;
    }

    private sealed class Connection(BridgeHost host, NamedPipeServerStream pipe)
    {
        private readonly SemaphoreSlim _writing = new(1);
        private readonly CancellationTokenSource _closed = new();
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new();
        private CancellationTokenSource? _deadline;
        private string? _challenge;
        private bool _hello;
        private volatile Pairing? _paired;

        public Pairing? Paired => _paired;

        public void Close()
        {
            try { _closed.Cancel(); }
            catch (AggregateException) { }
            pipe.Dispose();
        }

        public async Task Run(CancellationToken stop)
        {
            using var all = CancellationTokenSource.CreateLinkedTokenSource(stop, _closed.Token);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(all.Token);
            _deadline = deadline;
            deadline.CancelAfter(host.HelloTime);
            byte[] buffer = new byte[16 * 1024];
            using var line = new MemoryStream();
            try
            {
                while (await pipe.ReadAsync(buffer, deadline.Token).ConfigureAwait(false) is > 0 and var n)
                    for (int from = 0; from < n;)
                    {
                        int end = Array.IndexOf(buffer, (byte)'\n', from, n - from), to = end < 0 ? n : end;
                        if (line.Length + to - from > (_paired is null ? 64 * 1024 : BridgeContract.MaxMessageBytes))
                        {
                            await Error(null, -32600, new BridgeFault(BridgeFault.Schema, "size")).ConfigureAwait(false);
                            return;
                        }
                        line.Write(buffer, from, to - from);
                        from = to + 1;
                        if (end < 0) break;
                        byte[] message = line.ToArray();
                        line.SetLength(0);
                        if (message.AsSpan().Trim("\r \t"u8).Length > 0 && !await Message(message, all.Token).ConfigureAwait(false)) return;
                    }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
            finally
            {
                _closed.Cancel();        // what still runs for this connection ends
                _paired = null;
                host._uploads?.Forget(this);
            }
        }

        private async Task<bool> Send(JsonObject message)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(BridgeContract.Text(message) + "\n");
            using var late = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
            late.CancelAfter(TimeSpan.FromSeconds(30));       // somebody who does not read does not hold anything up
            bool mine = false;
            try
            {
                await _writing.WaitAsync(late.Token).ConfigureAwait(false);
                mine = true;
                await pipe.WriteAsync(bytes, late.Token).ConfigureAwait(false);
                return true;
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                Close();
                return false;
            }
            finally { if (mine) _writing.Release(); }
        }

        public Task<bool> Event(string name, JsonObject value) => Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = name, ["params"] = value });

        public Task Leave(JsonObject reason)
        {
            _paired = null;
            return Event("event.session.revoked", reason);
        }

        private Task<bool> Error(JsonNode? id, int code, BridgeFault fault) => Send(new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = fault.Code, ["data"] = fault.Json() },
        });

        private Task<bool> Reply(JsonNode id, JsonObject result) => Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result });

        /// <summary>One line. False: the connection ends.</summary>
        private async Task<bool> Message(byte[] bytes, CancellationToken cancel)
        {
            JsonObject message;
            try
            {
                message = JsonNode.Parse(new UTF8Encoding(false, true).GetString(bytes), null, new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false }) as JsonObject
                    ?? throw new JsonException();
            }
            catch (Exception e) when (e is JsonException or ArgumentException)
            {
                await Error(null, -32700, new BridgeFault(BridgeFault.Schema, "json")).ConfigureAwait(false);
                return false;
            }
            var id = message["id"];
            if (message["jsonrpc"] is not JsonValue v || !v.TryGetValue(out string? version) || version != "2.0" || message["method"] is not JsonValue m || !m.TryGetValue(out string? method)
                || id is null || id.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number) || id.ToJsonString().Length > 100
                || message["params"] is not (null or JsonObject))
            {
                await Error(null, -32600, new BridgeFault(BridgeFault.Schema, "request")).ConfigureAwait(false);
                return false;
            }
            var p = message["params"] as JsonObject ?? [];
            try
            {
                if (!BridgeContract.IsMethod(method)) throw new Rpc(-32601, new BridgeFault(BridgeFault.Unsupported, "method"));
                if (BridgeContract.CheckMethod(method, p) is { } bad) throw new Rpc(-32602, new BridgeFault(BridgeFault.Schema, bad));
                switch (method)
                {
                    case "bridge.hello": return await Hello(id, p).ConfigureAwait(false);
                    case "bridge.pair": return await Pair(id, p, cancel).ConfigureAwait(false);
                }
                if (_paired is not { } pairing || !host.IsCurrent(pairing)) throw new Rpc(-32001, new BridgeFault(BridgeFault.NotPaired));
                switch (method)
                {
                    case "action.list": return await Reply(id, BridgeContract.List()).ConfigureAwait(false);
                    case "action.cancel":
                        bool found = _running.TryGetValue((string)p["invocationId"]!, out var running);
                        try { running?.Cancel(); }
                        catch (ObjectDisposedException) { found = false; }
                        found = host.TakeBackRequest(pairing, (string)p["invocationId"]!) || found;
                        return await Reply(id, new JsonObject { ["accepted"] = found }).ConfigureAwait(false);
                    case "action.undo":
                        return await Reply(id, host.Undo(pairing, (string)p["invocationId"]!)).ConfigureAwait(false);
                    case "upload.begin" or "upload.chunk" or "upload.commit":
                        return await Reply(id, host.Upload(method, p, this)).ConfigureAwait(false);
                    default:
                        // studio.getContext is the first action; without a word about the model it counts as a cloud one
                        var call = method == "action.invoke" ? (JsonObject)p.DeepClone() : new JsonObject
                        {
                            ["actionId"] = "studio.context.get", ["invocationId"] = Guid.CreateVersion7().ToString("D"), ["input"] = new JsonObject(),
                            ["origin"] = new JsonObject { ["modelId"] = "-", ["modelLocation"] = (string?)p["modelLocation"] ?? "cloud", ["userInitiated"] = false },
                        };
                        Begin(id, call, pairing, method == "action.invoke", cancel);
                        return true;
                }
            }
            catch (Rpc e) { return await Error(id, e.Code, e.Fault).ConfigureAwait(false); }
        }

        private void Begin(JsonNode id, JsonObject call, Pairing pairing, bool whole, CancellationToken cancel)
        {
            string invocation = (string)call["invocationId"]!;
            var own = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            if (_running.Count >= MaxAtOnce || !_running.TryAdd(invocation, own))
            {
                own.Dispose();
                throw new Rpc(-32002, new BridgeFault(BridgeFault.RateLimit, "at_once", true));
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    var answer = await host.Invoke(pairing, call, this, _closed.Token, own.Token).ConfigureAwait(false);
                    if (_paired is null) return;
                    if (whole) await Reply(id, answer).ConfigureAwait(false);
                    else if (answer["output"] is JsonObject context) await Reply(id, (JsonObject)context.DeepClone()).ConfigureAwait(false);
                    else
                        await Error(id, -32003, new BridgeFault((string)answer["error"]!["code"]!, "", (bool)answer["error"]!["retryable"]!)).ConfigureAwait(false);
                }
                finally
                {
                    _running.TryRemove(invocation, out _);
                    own.Dispose();
                }
            }, CancellationToken.None);
        }

        private static ClientInfo Client(JsonObject p) =>
            new((string)p["client"]!["name"]!, (string)p["client"]!["version"]!, (string)p["client"]!["hostKind"]!);

        private async Task<bool> Hello(JsonNode id, JsonObject p)
        {
            if ((string)p["protocol"]! != BridgeContract.Protocol) throw new Rpc(-32004, new BridgeFault(BridgeFault.Version, BridgeContract.Protocol));
            if (!_hello) _deadline!.CancelAfter(host.PairTime);
            _hello = true;
            var known = host.Paired;
            bool named = known is not null && (string?)p["pairingId"] == known.Id.ToString("D");
            string? asked = _challenge;
            _challenge = null;               // each one is good for one answer
            var o = new JsonObject
            {
                ["protocol"] = BridgeContract.Protocol, ["studioVersion"] = typeof(BridgeHost).Assembly.GetName().Version?.ToString(3) ?? "0", ["paired"] = false,
                ["capabilities"] = new JsonArray([.. BridgeContract.Actions.Select(a => (JsonNode)a), BridgeContract.Undo, "event.action.confirmation", "event.action.completed", "event.ui.changed", "event.session.revoked", BridgeContract.WorkdirOffered]),
                ["limits"] = new JsonObject
                {
                    ["maxMessageBytes"] = BridgeContract.MaxMessageBytes, ["maxInlineBytes"] = 0,
                    ["maxUploadBytes"] = host._uploads is null ? 0 : ChatUploads.MaxBytes, ["uploadChunkBytes"] = ChatUploads.ChunkBytes,
                },
            };
            if (named && (string?)p["proof"] is { } proof)
            {
                byte[] given = new byte[48];
                if (asked is null || !Convert.TryFromBase64String(proof, given, out int length)
                    || !CryptographicOperations.FixedTimeEquals(given.AsSpan(0, length), HMACSHA256.HashData(known!.Key, Encoding.UTF8.GetBytes(asked))))
                {
                    await Error(id, -32001, new BridgeFault(BridgeFault.NotPaired, "proof")).ConfigureAwait(false);
                    return false;
                }
                Accept(known!);
                o["paired"] = true;
            }
            else if (named) o["challenge"] = _challenge = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            return await Reply(id, o).ConfigureAwait(false);
        }

        private void Accept(Pairing pairing)
        {
            _paired = pairing;
            _deadline!.CancelAfter(Timeout.InfiniteTimeSpan);
            host.Changed?.Invoke();
        }

        private async Task<bool> Pair(JsonNode id, JsonObject p, CancellationToken cancel)
        {
            if (!_hello) throw new Rpc(-32001, new BridgeFault(BridgeFault.NotPaired, "hello"));
            if (!host.TakeCode((string)p["code"]!)) throw new Rpc(-32001, new BridgeFault(BridgeFault.PairFailed, "code"));
            var client = Client(p);
            int revoked;
            lock (host._gate) revoked = host._revoked;
            _deadline!.CancelAfter(Timeout.InfiniteTimeSpan);          // now the person is asked, with a time of its own
            bool yes;
            using (var late = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                late.CancelAfter(host.PairTime);
                try { yes = await host._port.Ask(client, late.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { yes = false; }
            }
            if (!yes || cancel.IsCancellationRequested)
            {
                await Error(id, -32001, new BridgeFault(BridgeFault.Rejected)).ConfigureAwait(false);
                return false;
            }
            var made = new Pairing(Guid.NewGuid(), RandomNumberGenerator.GetBytes(32), client, host._clock.GetUtcNow());
            bool kept;
            try
            {
                lock (host._gate)
                {
                    // 全部撤銷 was pressed after 允許: nothing is kept
                    kept = revoked == host._revoked && !cancel.IsCancellationRequested;
                    if (kept)
                    {
                        host._pairings.Save(made);
                        host._pairing = made;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await Error(id, -32001, new BridgeFault(BridgeFault.PairFailed, "save")).ConfigureAwait(false);
                return false;
            }
            if (!kept)
            {
                await Error(id, -32001, new BridgeFault(BridgeFault.Rejected)).ConfigureAwait(false);
                return false;
            }
            Accept(made);
            host.DropAll("user", this);       // the one before is over
            return await Reply(id, new JsonObject { ["pairingId"] = made.Id.ToString("D"), ["key"] = Convert.ToBase64String(made.Key), ["actorId"] = BridgeStore.Identity.ActorId }).ConfigureAwait(false);
        }
    }
}
