using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Leaf.Contracts;

namespace Leaf.Bridge;

/// <summary>S6.82 (K4, K5 A): Leaf Studio's side of the AI programs' pipe. Only this Windows user can open it (as S6.34), only while
/// the switch is on. A program pairs once: the person sees its name and code in Leaf Studio's window and chooses what it may read.
/// Every call is checked against that program's own part, limited (60 a minute, 256 KB), masked and recorded.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class AiLinkHost : IDisposable
{
    public const int MostPairings = 32;
    private readonly AiLinkStore _store;
    private readonly IAiSecrets _secrets;
    private readonly IAiLinkPort _port;
    private readonly string _pipe;
    private readonly IReadOnlyList<string> _forbidden, _forbiddenReal;
    private DateTime _stamp;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(AiLinkContract.MostLinks), _asking = new(1, 1);
    private readonly ConcurrentDictionary<Link, bool> _open = new();
    private readonly ConcurrentDictionary<Guid, Queue<DateTimeOffset>> _calls = new();
    private readonly object _gate = new();
    private List<AiPairing> _pairings;
    private Task? _loop;

    /// <summary><paramref name="forbidden"/>: folders never read even inside a given one (Leaf Studio's own, %APPDATA%, ...).
    /// </summary>
    public AiLinkHost(AiLinkStore store, IAiSecrets secrets, IAiLinkPort port, string pipe, IReadOnlyList<string> forbidden,
        TimeProvider? clock = null)
    {
        (_store, _secrets, _port, _pipe, _clock) = (store, secrets, port, pipe, clock ?? TimeProvider.System);
        _forbidden = [.. forbidden.Where(f => f.Length > 0).Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f)))];
        _forbiddenReal = [.. _forbidden.Select(f => AiRealPath.Of(f) ?? f)];
        _pairings = [.. store.Load()];
        _stamp = store.Stamp;
    }

    internal TimeSpan AskTime { get; init; } = TimeSpan.FromMinutes(2);
    internal TimeSpan HelloTime { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Asked before each connection is taken: is the switch still on? (Codex review: another Leaf Studio may have turned it off
    /// while this one waited for the pipe.)</summary>
    public Func<bool>? StillOn { get; init; }

    /// <summary>S6.83b: the proposed changes of files (null: none are taken).</summary>
    public AiFileProposalStore? Files { get; init; }

    /// <summary>S6.83: the Leaf projects (null: there is no projects' database yet). Asked on each project tool call, off the window's thread.</summary>
    public Func<AiProjectDesk?>? Projects { get; init; }

    public BridgeState State { get; private set; }
    public event Action? Changed;

    public IReadOnlyList<AiPairing> Pairings { get { lock (_gate) return [.. Fresh()]; } }

    /// <summary>The pairings as saved: another Leaf Studio may have revoked or narrowed one (Codex review). Under _gate.</summary>
    private List<AiPairing> Fresh()
    {
        var stamp = _store.Stamp;
        if (stamp != _stamp)
        {
            _pairings = [.. _store.Load()];
            _stamp = stamp;
            foreach (var l in _open.Keys.Where(l => l.Pairing is { } id && !_pairings.Any(p => p.Id == id))) l.Close();
        }
        return _pairings;
    }

    /// <summary>The pairings with a program connected now.</summary>
    public IReadOnlySet<Guid> Connected => _open.Keys.Select(l => l.Pairing).Where(p => p is not null).Select(p => p!.Value).ToHashSet();

    public IReadOnlyList<string> Recent(int most) => _store.Recent(most);

    public AiLinkDay Today() => _store.Today(_clock.GetUtcNow());

    // S6.82c: what the AI task manager and its icon show
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastCall = [];
    private int _running;

    /// <summary>Calls being answered now.</summary>
    public int Running => Volatile.Read(ref _running);

    /// <summary>When each pairing called last, since Leaf Studio started.</summary>
    public IReadOnlyDictionary<Guid, DateTimeOffset> LastCalls => _lastCall;

    /// <summary>The process at the other end of each paired connection (Windows says it, not the program).</summary>
    public IReadOnlyList<(Guid Pairing, int Process)> Processes => [.. _open.Keys.Where(l => l.Pairing is not null && l.Process > 0).Select(l => (l.Pairing!.Value, l.Process))];

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint process);

    // ------------------------------------------------------------------ the pipe

    public void Start()
    {
        if (_loop is null) _loop = Task.Run(Listen);
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        foreach (var l in _open.Keys) l.Close();
        try { _loop?.Wait(TimeSpan.FromSeconds(1)); }
        catch (AggregateException) { }
        Set(BridgeState.Off);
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
                if (StillOn?.Invoke() == false)
                {
                    Set(BridgeState.Off);
                    break;
                }
                pipe = NamedPipeServerStreamAcl.Create(_pipe, PipeDirection.InOut, AiLinkContract.MostLinks, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : 0), 64 * 1024, 64 * 1024, BridgeHost.Security());
                first = false;
                Set(BridgeState.Listening);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                var link = new Link(this, pipe);
                _open[link] = true;
                (pipe, slot) = (null, false);
                _ = Task.Run(async () =>
                {
                    try { await link.Run(_stop.Token).ConfigureAwait(false); }
                    catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or System.Text.Json.JsonException or InvalidOperationException) { }
                    finally
                    {
                        link.Close();
                        _open.TryRemove(link, out _);
                        _slots.Release();
                        Changed?.Invoke();
                    }
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // the name is taken (another Leaf Studio has the AI programs), or a program left while it connected
                if (pipe is null) Set(e is UnauthorizedAccessException ? BridgeState.InUse : BridgeState.Failed);
                try { await Task.Delay(pipe is null ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(50), _stop.Token).ConfigureAwait(false); }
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

    // ------------------------------------------------------------------ pairings

    private AiPairing? Find(Guid id)
    {
        lock (_gate) return Fresh().FirstOrDefault(p => p.Id == id);
    }

    /// <summary>Changes the pairings. Codex review: when the file cannot be written the change still holds in this Leaf Studio (a
    /// narrowed scope or a revoke takes effect now) and the error goes to the person.</summary>
    private void Keep(Func<List<AiPairing>, List<AiPairing>> change)
    {
        try
        {
            lock (_gate)
            {
                var next = change([.. Fresh()]);
                _pairings = next;
                _store.Save(next);
                _stamp = _store.Stamp;
            }
        }
        finally { Changed?.Invoke(); }
    }

    /// <summary>What the program may read from now on (its open connection too). S6.83b: where it may propose changes stays for the folders
    /// it keeps; the changes it proposed in a folder taken away become void.</summary>
    public void SetScope(Guid id, AiScope scope)
    {
        AiScope? kept = null;
        Keep(list => [.. list.Select(p =>
        {
            if (p.Id != id) return p;
            var clean = Clean(scope);
            kept = clean with { Edit = p.Scope.Edit.Where(e => clean.Folders.Contains(e.Key, StringComparer.OrdinalIgnoreCase)).ToDictionary(e => e.Key, e => e.Value, StringComparer.OrdinalIgnoreCase) };
            return p with { Scope = kept };
        })]);
        if (kept is { } k) Files?.Void(f => f.Pairing == id && !k.Folders.Contains(f.Folder, StringComparer.OrdinalIgnoreCase), "the folder was taken back", _clock.GetUtcNow());
    }

    /// <summary>S6.83b (I1 A): 可以提修改 in one of its folders for <see cref="BridgeStore.GrantLife"/> from now (延長 too), or 唯讀 again
    /// (its waiting changes there become void). False: not one of its folders.</summary>
    public bool SetEdit(Guid id, string folder, bool edit)
    {
        bool found = false;
        var now = _clock.GetUtcNow();
        Keep(list => [.. list.Select(p =>
        {
            if (p.Id != id || p.Scope.Folders.FirstOrDefault(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)) is not { } f) return p;
            found = true;
            var e = new Dictionary<string, DateTimeOffset>(p.Scope.Edit, StringComparer.OrdinalIgnoreCase);
            if (edit) e[f] = now + BridgeStore.GrantLife;
            else e.Remove(f);
            return p with { Scope = p.Scope with { Edit = e } };
        })]);
        if (found && !edit) Files?.Void(x => x.Pairing == id && string.Equals(x.Folder, folder, StringComparison.OrdinalIgnoreCase), "the person made the folder read-only", now);
        return found;
    }

    /// <summary>The program's key no longer works; its connection ends. The others go on.</summary>
    public void Revoke(Guid id)
    {
        try { Keep(list => [.. list.Where(p => p.Id != id)]); }
        finally
        {
            Files?.Void(f => f.Pairing == id, "the pairing was revoked", _clock.GetUtcNow());
            foreach (var l in _open.Keys.Where(l => l.Pairing == id)) l.Close();
            try { _secrets.Delete(id); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>S6.83 (H6 A): 暫停／繼續. While paused every call is refused; it is saved, so it holds after a new start.</summary>
    public void SetPaused(Guid id, bool paused) => Keep(list => [.. list.Select(p => p.Id == id ? p with { Paused = paused } : p)]);

    /// <summary>Cuts the program off now; its pairing stays (it comes back with its next call).</summary>
    public void Disconnect(Guid id)
    {
        foreach (var l in _open.Keys.Where(l => l.Pairing == id)) l.Close();
    }

    public void RevokeAll()
    {
        foreach (var p in Pairings) Revoke(p.Id);
    }

    private static AiScope Clean(AiScope scope) => new(
        [.. scope.Folders.Where(f => f.Length > 0 && Path.IsPathFullyQualified(f)).Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f))).Distinct(StringComparer.OrdinalIgnoreCase)]);

    private CancellationTokenSource? _askLate;
    private readonly object _askLock = new();

    /// <summary>S6.83d (J5 A): while the person chooses a folder for the pairing card, its two minutes stand still; after, two minutes
    /// again. Nothing when no card is shown.</summary>
    public void HoldAsk(bool hold)
    {
        lock (_askLock)
        {
            if (_askLate is not { IsCancellationRequested: false } late) return;
            try { late.CancelAfter(hold ? Timeout.InfiniteTimeSpan : AskTime); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task<JsonObject> Pair(string name, string code, CancellationToken cancel)
    {
        if (code.Length != 4 || !code.All(char.IsAsciiDigit)) return new JsonObject { ["error"] = "code" };
        if (Pairings.Count >= MostPairings) return new JsonObject { ["error"] = "too_many" };
        if (!await _asking.WaitAsync(TimeSpan.Zero, cancel).ConfigureAwait(false)) return new JsonObject { ["error"] = "busy" };          // one card at a time
        try
        {
            AiScope? scope;
            using (var late = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                late.CancelAfter(AskTime);
                lock (_askLock) _askLate = late;
                try { scope = await _port.Ask(name, code, late.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { scope = null; }
                finally { lock (_askLock) _askLate = null; }
            }
            if (scope is null || cancel.IsCancellationRequested) return new JsonObject { ["error"] = "rejected" };
            var made = new AiPairing(Guid.NewGuid(), name, Clean(scope), _clock.GetUtcNow(), _clock.GetUtcNow());
            byte[] key = RandomNumberGenerator.GetBytes(32);
            _secrets.Save(made.Id, key);
            Keep(list => [.. list, made]);
            _store.Record(_clock.GetUtcNow(), name, "pair", "", "allowed");
            return new JsonObject { ["paired"] = true, ["pairingId"] = made.Id.ToString("D"), ["key"] = Convert.ToBase64String(key) };
        }
        finally { _asking.Release(); }
    }

    private bool Rate(Guid id)
    {
        var now = _clock.GetUtcNow();
        var q = _calls.GetOrAdd(id, _ => new Queue<DateTimeOffset>());
        lock (q)
        {
            while (q.Count > 0 && now - q.Peek() > TimeSpan.FromMinutes(1)) q.Dequeue();
            if (q.Count >= AiLinkContract.PerMinute) return false;
            q.Enqueue(now);
            return true;
        }
    }

    // ------------------------------------------------------------------ one program's connection

    private sealed class Link(AiLinkHost host, NamedPipeServerStream pipe)
    {
        public const int MostTries = 3;
        private static readonly TimeSpan WriteTime = TimeSpan.FromSeconds(10);
        private readonly CancellationTokenSource _cut = new();          // Codex review: its calls stop when it is cut off
        private readonly StreamReader _in = new(pipe, new UTF8Encoding(false), false, 64 * 1024, leaveOpen: true);
        private readonly StreamWriter _out = new(pipe, new UTF8Encoding(false), 64 * 1024, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        private string? _challenge, _name;
        private Guid? _asked;

        public Guid? Pairing { get; private set; }

        /// <summary>S6.82c: 0 when Windows does not say.</summary>
        public int Process { get; } = GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint id) ? (int)id : 0;

        public void Close()
        {
            try { _cut.Cancel(); }
            catch (ObjectDisposedException) { }
            try { pipe.Dispose(); }
            catch (IOException) { }
        }

        private async Task<JsonObject?> Read(CancellationToken cancel)
        {
            var sb = new StringBuilder();
            var buffer = new char[1];
            while (true)
            {
                // a line at most MaxLine long: a program that never ends its line is cut off, not kept in memory
                int n = await _in.ReadAsync(buffer.AsMemory(), cancel).ConfigureAwait(false);
                if (n == 0) return null;
                if (buffer[0] == '\n') break;
                if (sb.Length >= AiLinkContract.MaxLine) throw new IOException("line too long");
                sb.Append(buffer[0]);
            }
            return JsonNode.Parse(sb.ToString()) as JsonObject ?? throw new IOException("not an object");
        }

        /// <summary>A program that does not read its answers is cut off (Codex review), not kept with a slot.</summary>
        private async Task Write(JsonObject o, CancellationToken cancel)
        {
            using var late = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            late.CancelAfter(WriteTime);
            await _out.WriteLineAsync(o.ToJsonString(AiLinkContract.Wire).AsMemory(), late.Token).ConfigureAwait(false);
        }

        public async Task Run(CancellationToken stopping)
        {
            using var all = CancellationTokenSource.CreateLinkedTokenSource(stopping, _cut.Token);
            var stop = all.Token;
            // Codex review: one deadline for the whole time before pairing, and at most three tries, so that programs that never pair
            // cannot hold the eight places
            using var auth = CancellationTokenSource.CreateLinkedTokenSource(stop);
            auth.CancelAfter(host.HelloTime + host.AskTime + host.HelloTime);
            int tries = 0;
            using var hello = CancellationTokenSource.CreateLinkedTokenSource(stop);
            hello.CancelAfter(host.HelloTime);
            var first = await Read(hello.Token).ConfigureAwait(false);
            if (first is null || (string?)first["op"] != "hello") return;
            if ((string?)first["protocol"] != AiLinkContract.Protocol)
            {
                await Write(new JsonObject { ["error"] = "protocol " + AiLinkContract.Protocol }, stop).ConfigureAwait(false);
                return;
            }
            _name = AiLinkContract.CleanName((string?)first["name"]);
            if (_name is null)
            {
                await Write(new JsonObject { ["error"] = "name" }, stop).ConfigureAwait(false);
                return;
            }
            if (Guid.TryParse((string?)first["pairingId"], out var said) && host.Find(said) is not null)
            {
                _asked = said;
                _challenge = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                await Write(new JsonObject { ["challenge"] = _challenge }, stop).ConfigureAwait(false);
            }
            else await Write(new JsonObject { ["pair"] = true }, stop).ConfigureAwait(false);

            while (!stop.IsCancellationRequested)
            {
                JsonObject? m;
                m = await Read(Pairing is null ? auth.Token : stop).ConfigureAwait(false);
                if (m is null) return;
                switch ((string?)m["op"])
                {
                    case "proof" when _challenge is not null && _asked is { } id:
                        byte[]? key = host._secrets.Load(id);
                        byte[] given = new byte[48];
                        bool ok = key is not null && Convert.TryFromBase64String((string?)m["proof"] ?? "", given, out int length)
                            && CryptographicOperations.FixedTimeEquals(given.AsSpan(0, length), AiLinkContract.Proof(key, _challenge));
                        _challenge = null;
                        if (!ok)
                        {
                            await Write(new JsonObject { ["error"] = "proof" }, stop).ConfigureAwait(false);
                            return;
                        }
                        Pairing = id;
                        host.Keep(list => [.. list.Select(p => p.Id == id ? p with { Seen = host._clock.GetUtcNow() } : p)]);
                        await Write(new JsonObject { ["ok"] = true, ["name"] = host.Find(id)?.Name }, stop).ConfigureAwait(false);
                        break;
                    case "pair" when Pairing is null:
                        if (++tries > MostTries) return;
                        string? name = AiLinkContract.CleanName((string?)m["name"]) ?? _name;
                        var answer = await host.Pair(name, (string?)m["code"] ?? "", stop).ConfigureAwait(false);
                        if (Guid.TryParse((string?)answer["pairingId"], out var made))
                        {
                            Pairing = made;
                            host.Changed?.Invoke();          // Codex review: the page sees it connected only once it is set
                        }
                        await Write(answer, stop).ConfigureAwait(false);
                        break;
                    case "call" when Pairing is { } id:
                        var (text, error) = await host.Call(id, (string?)m["tool"] ?? "", m["args"] as JsonObject ?? [], stop).ConfigureAwait(false);
                        await Write(new JsonObject { ["id"] = m["id"]?.DeepClone(), ["text"] = text, ["error"] = error }, stop).ConfigureAwait(false);
                        if (host.Find(id) is null) return;          // revoked meanwhile
                        break;
                    default:
                        await Write(new JsonObject { ["error"] = Pairing is null ? "not_paired" : "op" }, stop).ConfigureAwait(false);
                        if (Pairing is null) return;
                        break;
                }
            }
        }
    }

    internal string Now() => _clock.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);
}
