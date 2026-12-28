using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Dsp;

/// <summary>The shell's background algorithm service (S4_0_SHELL_SPEC 4.5): <c>algo/algo_worker.py --root &lt;folder&gt;</c>
/// as a child process, protocol 2 (4-byte little-endian length + UTF-8 JSON, request &lt;= 4 MiB, reply &lt;= 24 MiB),
/// in a Windows Job Object (kill on close, one process, 512 MiB; when it cannot be made the service is not started).
/// Only <see cref="Commands"/> are ever sent, and the service checks its own list again. A reply with the wrong
/// version or id, a timeout, or a broken reply kills the process; the next call starts a new one.
/// Calls are serialised. The first call after a start is the <c>version</c> handshake.
/// S4.14b (D192): a second instance with <see cref="HandwritingProfile"/> runs <c>--profile handwriting --user-data &lt;folder&gt;</c>:
/// only <see cref="HandwritingCommands"/>, its own Job Object of <see cref="HandwritingMemoryBytes"/>, one process;
/// the first service keeps <see cref="Commands"/> and 512 MiB. The <see cref="BgProfile"/> allows
/// <see cref="BgCommands"/> in its own 8 GiB Job Object and exits after one removal.</summary>
public sealed class PythonService : AlgoHost, IDisposable
{
    /// <summary>S4.0 commands, plus S4.1's file commands (S4_1_COLLECTION_SPEC 3.2; see <see cref="AlgoOps"/>).
    /// Each later segment that adds one lists it in its spec with a refusal test.</summary>
    public new static readonly IReadOnlySet<string> Commands = new HashSet<string>(StringComparer.Ordinal)
        { "ping", "version", "ocr", "enhance", "image-load", "ocr-region", "formula-propose" };
    /// <summary>S4.14b (D191, D192): the handwriting service's list (algo/handwriting_ops.py; see <see cref="HandwritingOps"/>).</summary>
    public new static readonly IReadOnlySet<string> HandwritingCommands = new HashSet<string>(StringComparer.Ordinal)
        { "ping", "version", "handwriting", "handwriting-remember", "handwriting-memory", "handwriting-font", "handwriting-capture" };
    public new const string HandwritingProfile = "handwriting";
    public new const string BgProfile = "bg";
    public new const long BgMemoryBytes = 8L * 1024 * 1024 * 1024;
    public new static readonly IReadOnlySet<string> BgCommands = new HashSet<string>(StringComparer.Ordinal)
        { "ping", "version", "bg-remove" };
    /// <summary>D192: GlyphSense's template banks need about 740 MB (measured 2026-11-21 with OpenBLAS at one thread).</summary>
    public new const long HandwritingMemoryBytes = 1536L * 1024 * 1024;
    /// <summary>D67: how the source-tree service's Python is started. <c>-E</c> ignores PYTHON* environment variables,
    /// <c>-P</c> keeps the current folder and the script's folder off sys.path; packages the user installed (Pillow)
    /// can be imported, which <c>-I</c> (S4.0) did not allow.</summary>
    public new static readonly IReadOnlyList<string> PythonFlags = ["-E", "-P", "-X", "utf8"];
    public new const int MaxRequest = 4 * 1024 * 1024;
    public new const int MaxResponse = 24 * 1024 * 1024;
    public new const long MemoryBytes = 512L * 1024 * 1024;
    public new const int StderrKeep = 64 * 1024;
    public new const string EnvCommand = "DSP_ALGO_WORKER";
    public new const int ProcessesWithOcr = 2;

    private object _lock => Gate; // the base queue: native work and service calls share it (T163)
    private readonly IReadOnlyList<string>? _command;
    private readonly IReadOnlyDictionary<string, string>? _env;
    private readonly string _sessionBase;
    private readonly TimeSpan _timeout;
    private readonly int _processes;
    private readonly string? _profile;
    private readonly string? _userData;
    private readonly string? _bgModel;
    private readonly Func<long> _availableMemory;
    private readonly StringBuilder _stderr = new();
    private Process? _process;
    private WorkerJob? _job;
    private long _id;
    private bool _disposed;

    /// <param name="command">program and arguments before <c>--root</c>; null = not installed.</param>
    /// <param name="sessionBase">where per-start work folders (<c>A-&lt;guid&gt;</c>) go.</param>
    /// <param name="environment">extra environment variables for the child (tests).</param>
    /// <param name="processes">how many processes the Job Object allows: 1 (the service alone; the default) or
    /// <see cref="ProcessesWithOcr"/> (the service plus the one Tesseract it runs for <c>ocr</c>; the child is in the
    /// same job, so it has the same memory cap and dies with it).</param>
    /// <param name="profile">null (the first service), <see cref="HandwritingProfile"/> or <see cref="BgProfile"/>.</param>
    /// <param name="userData">the handwriting profile's memory folder parent (D184: the folder that holds DuplexScanPDF,
    /// normally the real %APPDATA%); required for that profile, refused otherwise.</param>
    /// <param name="bgModel">The verified absolute model path for <see cref="BgProfile"/>.</param>
    /// <param name="availableMemory">Available physical bytes, injected by tests.</param>
    public PythonService(IReadOnlyList<string>? command, string sessionBase, TimeSpan? timeout = null,
        IReadOnlyDictionary<string, string>? environment = null, int processes = 1, string? profile = null,
        string? userData = null, string? bgModel = null, Func<long>? availableMemory = null)
        : base(command, sessionBase, timeout, environment, processes, profile, userData, bgModel, availableMemory)
    {
        if (profile is not (null or HandwritingProfile or BgProfile)) throw new ArgumentException("unknown profile", nameof(profile));
        if ((profile == HandwritingProfile) != (userData is not null) || (userData is not null && !Path.IsPathFullyQualified(userData)))
            throw new ArgumentException("the handwriting profile needs a full user-data folder", nameof(userData));
        if ((profile == BgProfile) != (bgModel is not null) || (bgModel is not null && !Path.IsPathFullyQualified(bgModel)))
            throw new ArgumentException("the bg profile needs a full model path", nameof(bgModel));
        _profile = profile;
        _userData = userData;
        _bgModel = bgModel;
        _availableMemory = availableMemory ?? AvailablePhysicalMemory;
        _processes = profile is null ? processes : 1;
        _command = command is { Count: > 0 } ? command : null;
        _sessionBase = sessionBase;
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
        _env = environment;
        State = _command is null ? AlgoState.NotInstalled : AlgoState.Stopped;
    }

    public new AlgoState State { get; private set; }
    /// <summary>S5.1e1: the handwriting service's <c>--user-data</c> folder (null for the other profiles); its
    /// DuplexScanPDF subfolder holds the Tk memory files that Leaf now also reads and writes itself.</summary>
    public new string? UserData => _userData;

    public new IReadOnlySet<string> Allowed => _profile switch { BgProfile => BgCommands, HandwritingProfile => HandwritingCommands, _ => Commands };
    public new string? Profile => _profile;
    /// <summary>Code of the last failure (WORKER_START_FAILED, WORKER_TIMEOUT, ...), or null.</summary>
    public new string? Problem { get; private set; }
    /// <summary>Reply of the last <c>version</c> handshake.</summary>
    public new JsonObject? Handshake { get; private set; }
    /// <summary>Audit: every command actually written to a service process.</summary>
    public new List<string> SentCommands { get; } = [];
    /// <summary>Work folder of the running service (removed when it stops).</summary>
    public new string? SessionRoot { get; private set; }
    public new int? ProcessId { get; private set; }
    public new long BgPeakMemoryBytes { get; private set; }
    public new static bool HasBackgroundMemory(Func<long>? availableMemory = null) =>
        (availableMemory ?? AvailablePhysicalMemory)() >= BgMemoryBytes;
    public new IReadOnlyList<string>? Command => _command;
    internal new Func<string?>? TesseractPath { get; set; }
    internal new string? ActiveTesseractPath { get; private set; }

    public new string StderrTail { get { lock (_stderr) return _stderr.ToString(); } }

    // ------------------------------------------------------------------ locating the service
    /// <summary>First hit wins: DSP_ALGO_WORKER (JSON array: program and arguments; when set it is the only place
    /// looked at); <c>&lt;exe folder&gt;\algo\algo_worker.exe</c> (packaged, S4.7); the nearest
    /// <c>algo\algo_worker.py</c> run by Python 3.12, else 3.9, else python on PATH.
    /// The Python found is resolved to its python.exe, so the Job Object holds one process. Can take a few seconds:
    /// call it off the UI thread.</summary>
    public new static IReadOnlyList<string>? Locate(Func<string, string[], TimeSpan, string?>? run = null)
    {
        run ??= RunForLine;
        if (Environment.GetEnvironmentVariable(EnvCommand) is { Length: > 0 } env)
        {
            try { return JsonSerializer.Deserialize<string[]>(env) is { Length: > 0 } cmd && cmd.All(c => c.Length > 0) ? cmd : null; }
            catch (JsonException) { return null; }
        }
        string packaged = Path.Combine(AppContext.BaseDirectory, "algo", "algo_worker.exe");
        if (File.Exists(packaged)) return [packaged];
        string? script = null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null && script is null; d = d.Parent)
        {
            string s = Path.Combine(d.FullName, "algo", "algo_worker.py");
            if (File.Exists(s)) script = s;
        }
        if (script is null) return null;
        string? python = null;
        string launcher = PyLauncher();
        foreach (string version in new[] { "-3.12", "-3.9" })
        {
            python = run(launcher, [version, "-I", "-c", "import sys; print(sys.executable)"], TimeSpan.FromSeconds(15));
            if (python is not null) break;
        }
        python ??= run("python", ["-I", "-c", "import sys; print(sys.executable)"], TimeSpan.FromSeconds(15));
        if (python is null || !File.Exists(python)) return null;
        return [python, .. PythonFlags, script];
    }

    /// <summary>The Python launcher by its full path when installed in a standard place. A long PATH can hide "py".</summary>
    private static string PyLauncher()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string user = Path.Combine(local, "Programs", "Python", "Launcher", "py.exe");
        if (local.Length > 0 && File.Exists(user)) return user;
        string system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "py.exe");
        return File.Exists(system) ? system : "py";
    }

    /// <summary>Runs a program and returns its first output line when it exits with 0 in time, else null.</summary>
    private static string? RunForLine(string program, string[] args, TimeSpan timeout)
    {
        var psi = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeout)) { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } return null; }
            if (p.ExitCode != 0) return null;
            string line = output.Result.Split('\n', 2)[0].Trim();
            return line.Length > 0 ? line : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    // ------------------------------------------------------------------ calls
    /// <summary>Runs native work in the same queue as service calls without starting the service.</summary>
    internal new T Exclusive<T>(Func<T> body, CancellationToken beforeSend)
    {
        lock (_lock)
        {
            beforeSend.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            return body();
        }
    }

    public JsonObject Call(string command, JsonObject? fields = null, TimeSpan? timeout = null) =>
        Call(command, fields, timeout, CancellationToken.None);

    /// <summary>S4.8b (S4_8B_RESTORE_B_SPEC 2.2): <paramref name="beforeSend"/> is checked once this caller holds the
    /// service (after waiting for any other screen's command), right before the command is written (and again after a start-up). A caller cancelled
    /// while queued leaves with <see cref="OperationCanceledException"/> and sends nothing; once written, the command
    /// runs to its reply or timeout and the token is not looked at again (the service is not stopped).</summary>
    public JsonObject Call(string command, JsonObject? fields, TimeSpan? timeout, CancellationToken beforeSend)
        => Call(command, fields, timeout, beforeSend, null);

    public JsonObject Call(string command, JsonObject? fields, TimeSpan? timeout, CancellationToken beforeSend, Action? onInference)
    {
        lock (_lock)
        {
            if (_profile == BgProfile && beforeSend.IsCancellationRequested) Kill();
            beforeSend.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!Allowed.Contains(command)) throw new AlgoException("IPC_COMMAND_REFUSED", command);
            if (_profile == BgProfile && fields is not null &&
                (fields.ContainsKey("Command") || fields.ContainsKey("Id") || fields.ContainsKey("Version")))
                throw new AlgoException("IPC_COMMAND_REFUSED");
            if (_command is null) throw new AlgoException("ALGO_NOT_INSTALLED");
            bool oneShot = _profile == BgProfile && command == "bg-remove";
            var activeCancel = _profile == BgProfile ? beforeSend : CancellationToken.None;
            try
            {
                if (_process is null || _process.HasExited) Start(activeCancel);
                beforeSend.ThrowIfCancellationRequested();
                var reply = CallLocked(command, fields ?? [], timeout ?? _timeout, activeCancel, oneShot, onInference);
                if (oneShot)
                {
                    var exiting = _process!.WaitForExitAsync(activeCancel);
                    if (!exiting.Wait(TimeSpan.FromSeconds(5), activeCancel)) throw Broken("WORKER_TIMEOUT", "bg exit");
                    BgPeakMemoryBytes = _job?.PeakProcessMemoryBytes ?? 0;
                    if (_process.ExitCode != 0) throw Broken("WORKER_CRASHED", "bg exit");
                    StopProcess(); // Keep the mask available until the caller disposes the host.
                }
                return reply;
            }
            catch when (_profile == BgProfile)
            {
                Kill();
                throw;
            }
        }
    }

    /// <summary>Starts the service (with its version handshake) when it is not running.</summary>
    public void EnsureStarted(CancellationToken cancellation = default)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_command is null) throw new AlgoException("ALGO_NOT_INSTALLED");
            if (_process is not null && !_process.HasExited) return;
            try { Start(_profile == BgProfile ? cancellation : CancellationToken.None); }
            catch when (_profile == BgProfile) { Kill(); throw; }
        }
    }

    /// <summary>S5.1e1 (E7 A): stops the service when it runs, without disposing the host; the next call starts a new
    /// one (so its in-process caches are fresh after Leaf itself changed the files the service reads).</summary>
    public void Recycle()
    {
        lock (_lock)
        {
            if (_disposed || _process is null) return;
            if (!_process.HasExited)
            {
                try { _process.StandardInput.Close(); _process.WaitForExit(3000); } catch (IOException) { } catch (InvalidOperationException) { }
            }
            Kill();
        }
    }

    /// <summary>Round trip of one ping in milliseconds (call <see cref="EnsureStarted"/> first to leave the start-up out).</summary>
    public double Ping(TimeSpan? timeout = null)
    {
        var sw = Stopwatch.StartNew();
        var r = Call("ping", null, timeout);
        if ((bool?)r["pong"] != true) throw new AlgoException("IPC_PARSE", "pong");
        return sw.Elapsed.TotalMilliseconds;
    }

    private void Start(CancellationToken cancellation)
    {
        Kill();
        cancellation.ThrowIfCancellationRequested();
        if (_profile == BgProfile && !HasBackgroundMemory(_availableMemory))
        {
            Fail("BG_MEMORY_LOW");
            throw new AlgoException("BG_MEMORY_LOW");
        }
        Directory.CreateDirectory(_sessionBase);
        SessionRoot = Path.Combine(_sessionBase, "A-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(SessionRoot);
        var psi = new ProcessStartInfo(_command![0])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = SessionRoot,
        };
        foreach (string a in _command.Skip(1)) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("--root");
        psi.ArgumentList.Add(SessionRoot);
        if (_profile is not null)
        {
            psi.ArgumentList.Add("--profile");
            psi.ArgumentList.Add(_profile);
            if (_userData is not null)
            {
                Directory.CreateDirectory(_userData);
                psi.ArgumentList.Add("--user-data");
                psi.ArgumentList.Add(_userData);
            }
            if (_bgModel is not null)
            {
                psi.ArgumentList.Add("--model");
                psi.ArgumentList.Add(_bgModel);
                psi.Environment["TEMP"] = SessionRoot;
                psi.Environment["TMP"] = SessionRoot;
            }
        }
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        if (_profile is not null) psi.Environment["OPENBLAS_NUM_THREADS"] = "1";   // D192: numpy's thread buffers count against the cap
        if (_env is not null) foreach (var (k, v) in _env) psi.Environment[k] = v;
        if (TesseractPath is { } locateTesseract)
        {
            // Leaf has already resolved the classic OCR settings. Keep Python's package lookup when isolating its fallback settings lookup.
            if (!psi.Environment.ContainsKey("PYTHONUSERBASE") && psi.Environment.TryGetValue("APPDATA", out string? appData)
                && !string.IsNullOrWhiteSpace(appData))
                psi.Environment["PYTHONUSERBASE"] = Path.Combine(appData, "Python");
            psi.Environment["APPDATA"] = SessionRoot;
            ActiveTesseractPath = locateTesseract();
            if (ActiveTesseractPath is { } tesseract) psi.Environment["TESSERACT_CMD"] = tesseract;
        }
        try { _process = Process.Start(psi) ?? throw new AlgoException("WORKER_START_FAILED"); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Fail("WORKER_START_FAILED");
            Kill();
            throw new AlgoException("WORKER_START_FAILED", ex.NativeErrorCode.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        ProcessId = _process.Id;
        if (OperatingSystem.IsWindows())
        {
            long memory = _profile switch { BgProfile => BgMemoryBytes, HandwritingProfile => HandwritingMemoryBytes, _ => MemoryBytes };
            try { _job = new WorkerJob(_process, memory, _processes); }
            catch (AlgoException ex) { Fail(ex.Code); Kill(); throw; }
        }
        lock (_stderr) _stderr.Clear();
        _process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (_stderr)
            {
                _stderr.Append(e.Data).Append('\n');
                if (_stderr.Length > StderrKeep) _stderr.Remove(0, _stderr.Length - StderrKeep);
            }
        };
        _process.BeginErrorReadLine();
        var hello = CallLocked("version", [], _timeout, cancellation);
        if ((string?)hello["worker"] != "algo" || (int?)hello["protocol"] != 2 || ((string?)hello["profile"] ?? "default") != (_profile ?? "default"))
        {
            Fail("ALGO_INCOMPATIBLE");
            Kill();
            throw new AlgoException("ALGO_INCOMPATIBLE");
        }
        Handshake = hello;
        State = AlgoState.Running;
        Problem = null;
    }

    private JsonObject CallLocked(string command, JsonObject fields, TimeSpan timeout,
        CancellationToken cancellation = default, bool allowProgress = false, Action? onInference = null)
    {
        var p = _process ?? throw new AlgoException("WORKER_CRASHED");
        long id = ++_id;
        var request = new JsonObject { ["Version"] = 2, ["Id"] = id, ["Command"] = command };
        foreach (var (k, v) in fields) if (v is not null) request[k] = v.DeepClone();
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(request);
        if (body.Length > MaxRequest) throw new AlgoException("IPC_REQUEST_LIMIT");
        byte[] head = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(head, body.Length);
        try
        {
            var stdin = p.StandardInput.BaseStream;
            stdin.Write(head);
            stdin.Write(body);
            stdin.Flush();
        }
        catch (IOException ex) { throw Broken("WORKER_CRASHED", ex.GetType().Name); }
        SentCommands.Add(command);
        var elapsed = Stopwatch.StartNew();
        var data = ReadReply(p, id, timeout, cancellation, command);
        if (allowProgress && (string?)data["status"] == "PROGRESS" && (string?)data["stage"] == "inference")
        {
            onInference?.Invoke();
            var remaining = timeout - elapsed.Elapsed;
            data = ReadReply(p, id, timeout == Timeout.InfiniteTimeSpan ? timeout : remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero,
                cancellation, command);
        }
        if ((string?)data["status"] != "OK")
        {
            string code = (string?)data["code"] ?? "WORKER_ERROR";
            throw new AlgoException(System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Z0-9_]{1,64}$") ? code : "WORKER_ERROR");
        }
        return data;
    }

    private JsonObject ReadReply(Process p, long id, TimeSpan timeout, CancellationToken cancellation, string command)
    {
        var stdout = p.StandardOutput.BaseStream;
        var read = Task.Run(() => ReadFrame(stdout));
        bool done;
        try { done = read.Wait(timeout, cancellation); }
        catch (AggregateException ex) when (ex.InnerException is AlgoException ae) { throw Broken(ae.Code, ae.Message); }
        catch (AggregateException ex) when (ex.InnerException is IOException or ObjectDisposedException) { throw Broken("WORKER_CRASHED", "read"); }
        if (!done) throw Broken("WORKER_TIMEOUT", command);
        byte[]? frame = read.Result;
        if (frame is null) throw Broken("WORKER_CRASHED", "exit");
        JsonObject data;
        try { data = JsonNode.Parse(frame) as JsonObject ?? throw Broken("IPC_PARSE"); }
        catch (JsonException) { throw Broken("IPC_PARSE"); }
        if ((int?)data["version"] != 2 || (long?)data["id"] != id) throw Broken("IPC_ID_VERSION_MISMATCH");
        return data;
    }

    private AlgoException Broken(string code, string detail = "")
    {
        Fail(code);
        Kill();
        return new AlgoException(code, detail);
    }

    private void Fail(string code)
    {
        State = AlgoState.Failed;
        Problem = code;
    }

    private static byte[]? ReadFrame(Stream s)
    {
        byte[] head = new byte[4];
        if (!ReadAll(s, head)) return null;
        int n = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (n <= 0 || n > MaxResponse) throw new AlgoException("IPC_RESPONSE_LIMIT", n.ToString(System.Globalization.CultureInfo.InvariantCulture));
        byte[] body = new byte[n];
        return ReadAll(s, body) ? body : null;
    }

    private static bool ReadAll(Stream s, byte[] buf)
    {
        int off = 0;
        while (off < buf.Length)
        {
            int got = s.Read(buf, off, buf.Length - off);
            if (got == 0) return false;
            off += got;
        }
        return true;
    }

    private void Kill()
    {
        StopProcess();
        RemoveRoot();
    }

    private void StopProcess()
    {
        if (_process is not null)
        {
            try { if (!_process.HasExited) _process.Kill(entireProcessTree: _profile != BgProfile); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) when (_profile == BgProfile) { _job?.Dispose(); }
            try { _process.WaitForExit(5000); } catch (InvalidOperationException) { }
            _process.Dispose();
            _process = null;
        }
        _job?.Dispose();
        _job = null;
        ProcessId = null;
        if (State == AlgoState.Running) State = AlgoState.Stopped;
    }

    private static long AvailablePhysicalMemory()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref memory) ? (long)memory.AvailablePhysical : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Physical, AvailablePhysical, PageFile, AvailablePageFile, Virtual, AvailableVirtual, ExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    private void RemoveRoot()
    {
        if (SessionRoot is null) return;
        for (int i = 0; i < 5 && Directory.Exists(SessionRoot); i++)
        {
            try { Directory.Delete(SessionRoot, recursive: true); }
            catch (IOException) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException) { Thread.Sleep(100); }
        }
        SessionRoot = null;
    }

    /// <summary>Closes stdin (the service exits on its own), waits up to 3 s, then kills; removes the work folder.</summary>
    public new void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            if (_process is { HasExited: false } p)
            {
                try { p.StandardInput.Close(); p.WaitForExit(3000); } catch (IOException) { } catch (InvalidOperationException) { }
            }
            Kill();
            if (State == AlgoState.Running) State = AlgoState.Stopped;
        }
    }
}
