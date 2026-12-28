// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Collections;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using LeafStem.Core.Models;
using LeafStem.Core.Security;
using LeafStem.Engine.CodeIntel;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Terminal;

namespace LeafStem.Engine.Python;

public enum PythonKernelState
{
    Stopped,
    Starting,
    Idle,
    Busy,
    Error
}

public sealed record KernelStreamEvent(
    string RequestId,
    string CellId,
    string StreamName,
    string Text,
    bool IsError);

public sealed record KernelPlotArtifact(
    int Index,
    string CellId,
    string FilePath,
    string PngBase64,
    DateTimeOffset CapturedAt);

public sealed record KernelExecutionResult(
    bool Succeeded,
    int ExecutionCount,
    double ElapsedMs,
    string Stdout,
    string Stderr,
    string? ExecuteResultText,
    string? ErrorName,
    string? ErrorValue,
    IReadOnlyList<string> TracebackLines,
    IReadOnlyList<KernelPlotArtifact> Plots,
    PythonVariableSnapshot? VariableSnapshot);

/// <summary>
/// Long-lived offline Persistent Python REPL Kernel managed via pure C# over UTF-8 line-delimited JSON-RPC.
/// Preserves <c>globals()</c> across cell executions, hooks <c>matplotlib.pyplot.show()</c> non-intrusively
/// into <c>(stem)\temp_plots\</c>, extracts SciView-compatible variable snapshots,
/// and guarantees zero orphaned <c>python.exe</c> processes on restart or disposal.
/// </summary>
public sealed class PersistentPythonKernelService : IAsyncDisposable, IDisposable
{
    private const string JsonFramePrefix = "__LEAF_KERNEL_JSON__:";

    private readonly SemaphoreSlim _execGate = new(1, 1);
    private readonly object _procLock = new();
    private readonly string _plotsDirectory;
    private readonly string _workerScriptPath;

    private StemProcess? _held;
    private Process? _process;
    private StreamWriter? _stdinWriter;
    private Task? _stdoutReaderTask;
    private Task? _stderrReaderTask;
    private PythonEnvironmentInfo? _activeEnv;
    private string? _workingDirectory;
    private PythonKernelState _state = PythonKernelState.Stopped;
    private int _plotCounter;
    private bool _disposed;

    // Active request coordination
    private string? _activeRequestId;
    private string _activeCellId = string.Empty;
    private TaskCompletionSource<JsonElement>? _activeResponseTcs;
    private readonly StringBuilder _activeStdout = new();
    private readonly StringBuilder _activeStderr = new();
    private readonly List<KernelPlotArtifact> _activePlots = new();
    private int _plotsLeftOut;

    /// <summary>S6.76: pictures of the last run past <see cref="MaxPlots"/> (not kept).</summary>
    public int PlotsLeftOut => Volatile.Read(ref _plotsLeftOut);

    /// <summary>S6.76: the picture files the worker wrote (its own, in the folder given for them) go, once they were shown.</summary>
    public void ForgetPlotFiles()
    {
        try
        {
            if (!Directory.Exists(_plotsDirectory)) return;
            foreach (string png in Directory.EnumerateFiles(_plotsDirectory, "plot_*.png"))
            {
                try { File.Delete(png); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <param name="plotsDirectory">Where pictures go; temporary.</param>
    /// <param name="runDirectory">Where the worker script goes; the same folder when not given.</param>
    public PersistentPythonKernelService(string plotsDirectory, string? runDirectory = null)
    {
        _plotsDirectory = StemFiles.Given(plotsDirectory, nameof(plotsDirectory));
        _workerScriptPath = Path.Combine(StemFiles.Given(runDirectory ?? plotsDirectory, nameof(runDirectory)), "leaf_persistent_kernel_worker.py");
    }

    public PythonKernelState State => _state;
    public int? ActiveProcessId => _process is { HasExited: false } p ? p.Id : null;
    public PythonEnvironmentInfo? ActiveEnvironment => _activeEnv;
    public string PlotsDirectory => _plotsDirectory;

    public event EventHandler<PythonKernelState>? StateChanged;
    public event EventHandler<KernelStreamEvent>? StreamOutputReceived;
    public event EventHandler<KernelPlotArtifact>? PlotCaptured;
    public event EventHandler<PythonVariableSnapshot>? VariablesUpdated;

    public async Task EnsureStartedAsync(
        PythonEnvironmentInfo? pythonEnv,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _execGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool envChanged = _activeEnv is not null && pythonEnv is not null &&
                              !string.Equals(_activeEnv.PythonExecutablePath, pythonEnv.PythonExecutablePath, StringComparison.OrdinalIgnoreCase);

            if (_process is { HasExited: false } && !envChanged)
            {
                return;
            }

            StopProcessLocked();
            await StartProcessInternalAsync(pythonEnv, workingDirectory, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _execGate.Release();
        }
    }

    public async Task<KernelExecutionResult> ExecuteCodeAsync(
        string code,
        string? cellId = null,
        PythonEnvironmentInfo? pythonEnv = null,
        string? workingDirectory = null,
        bool inspectVariables = true,
        CancellationToken cancellationToken = default,
        string? file = null,
        int firstLine = 1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _execGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            bool envChanged = _activeEnv is not null && pythonEnv is not null &&
                              !string.Equals(_activeEnv.PythonExecutablePath, pythonEnv.PythonExecutablePath, StringComparison.OrdinalIgnoreCase);

            if (_process is null || _process.HasExited || envChanged)
            {
                StopProcessLocked();
                await StartProcessInternalAsync(pythonEnv ?? _activeEnv, workingDirectory ?? _workingDirectory, cancellationToken).ConfigureAwait(false);
            }

            if (_stdinWriter is null || _process is null || _process.HasExited)
            {
                return new KernelExecutionResult(
                    Succeeded: false,
                    ExecutionCount: 0,
                    ElapsedMs: 0,
                    Stdout: string.Empty,
                    Stderr: "無法啟動常駐 Python 核心程序。",
                    ExecuteResultText: null,
                    ErrorName: "KernelStartError",
                    ErrorValue: "Python kernel process is not running.",
                    TracebackLines: ["KernelStartError: Python kernel process is not running."],
                    Plots: Array.Empty<KernelPlotArtifact>(),
                    VariableSnapshot: null);
            }

            SetState(PythonKernelState.Busy);
            string reqId = Guid.NewGuid().ToString("N")[..12];
            _activeRequestId = reqId;
            _activeCellId = string.IsNullOrWhiteSpace(cellId) ? "cell" : cellId;
            _activeStdout.Clear();
            _activeStderr.Clear();
            _activePlots.Clear();
            Volatile.Write(ref _plotsLeftOut, 0);

            var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeResponseTcs = tcs;

            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));

            string payload = JsonSerializer.Serialize(new
            {
                op = "exec",
                id = reqId,
                code = code ?? string.Empty,
                cellId = _activeCellId,
                inspect = inspectVariables,
                file = file ?? string.Empty,          // S6.76: its errors name the file and its lines
                line = Math.Max(1, firstLine)
            });

            await _stdinWriter.WriteLineAsync(payload).ConfigureAwait(false);
            await _stdinWriter.FlushAsync(cancellationToken).ConfigureAwait(false);

            JsonElement reply = await tcs.Task.ConfigureAwait(false);

            bool ok = reply.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
            int execCount = reply.TryGetProperty("executionCount", out var ecEl) && ecEl.TryGetInt32(out int ec) ? ec : 0;
            double elapsedMs = reply.TryGetProperty("elapsedMs", out var emEl) && emEl.TryGetDouble(out double em) ? em : 0;
            string? resultText = reply.TryGetProperty("resultText", out var rtEl) && rtEl.ValueKind == JsonValueKind.String ? rtEl.GetString() : null;
            string? errName = reply.TryGetProperty("errorName", out var enEl) && enEl.ValueKind == JsonValueKind.String ? enEl.GetString() : null;
            string? errVal = reply.TryGetProperty("errorValue", out var evEl) && evEl.ValueKind == JsonValueKind.String ? evEl.GetString() : null;

            var tbLines = new List<string>();
            if (reply.TryGetProperty("traceback", out var tbEl) && tbEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var line in tbEl.EnumerateArray())
                {
                    tbLines.Add(line.GetString() ?? string.Empty);
                }
            }

            PythonVariableSnapshot? varSnapshot = null;
            if (reply.TryGetProperty("variables", out var varsEl) && varsEl.ValueKind == JsonValueKind.Array)
            {
                varSnapshot = ParseVariableSnapshot(varsEl, _activeCellId);
                VariablesUpdated?.Invoke(this, varSnapshot);
            }

            SetState(PythonKernelState.Idle);
            return new KernelExecutionResult(
                Succeeded: ok,
                ExecutionCount: execCount,
                ElapsedMs: elapsedMs,
                Stdout: _activeStdout.ToString(),
                Stderr: _activeStderr.ToString(),
                ExecuteResultText: resultText,
                ErrorName: errName,
                ErrorValue: errVal,
                TracebackLines: tbLines,
                Plots: _activePlots.ToList(),
                VariableSnapshot: varSnapshot);
        }
        catch (OperationCanceledException)
        {
            SetState(_process is { HasExited: false } ? PythonKernelState.Idle : PythonKernelState.Stopped);
            throw;
        }
        catch (Exception ex)
        {
            SetState(PythonKernelState.Error);
            return new KernelExecutionResult(
                Succeeded: false,
                ExecutionCount: 0,
                ElapsedMs: 0,
                Stdout: _activeStdout.ToString(),
                Stderr: ex.Message,
                ExecuteResultText: null,
                ErrorName: ex.GetType().Name,
                ErrorValue: ex.Message,
                TracebackLines: [ex.Message],
                Plots: _activePlots.ToList(),
                VariableSnapshot: null);
        }
        finally
        {
            _activeRequestId = null;
            _activeResponseTcs = null;
            _execGate.Release();
        }
    }

    public async Task<PythonVariableSnapshot> InspectVariablesAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _execGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_process is null || _process.HasExited || _stdinWriter is null)
            {
                return new PythonVariableSnapshot(DateTimeOffset.Now, "kernel", Array.Empty<PythonVariableEntry>(), "常駐核心尚未啟動。");
            }

            string reqId = Guid.NewGuid().ToString("N")[..12];
            _activeRequestId = reqId;
            var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            _activeResponseTcs = tcs;

            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));

            string payload = JsonSerializer.Serialize(new { op = "inspect", id = reqId });
            await _stdinWriter.WriteLineAsync(payload).ConfigureAwait(false);
            await _stdinWriter.FlushAsync(cancellationToken).ConfigureAwait(false);

            JsonElement reply = await tcs.Task.ConfigureAwait(false);
            if (reply.TryGetProperty("variables", out var varsEl) && varsEl.ValueKind == JsonValueKind.Array)
            {
                var snap = ParseVariableSnapshot(varsEl, "常駐核心");
                VariablesUpdated?.Invoke(this, snap);
                return snap;
            }

            return new PythonVariableSnapshot(DateTimeOffset.Now, "常駐核心", Array.Empty<PythonVariableEntry>());
        }
        finally
        {
            _activeRequestId = null;
            _activeResponseTcs = null;
            _execGate.Release();
        }
    }

    public async Task InterruptAsync()
    {
        // Safely interrupt a stuck/long-running execution by terminating & restarting the worker cleanly
        _activeResponseTcs?.TrySetCanceled();
        await RestartKernelAsync(_activeEnv, _workingDirectory).ConfigureAwait(false);
    }

    public async Task RestartKernelAsync(
        PythonEnvironmentInfo? pythonEnv = null,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _execGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StopProcessLocked();
            _plotCounter = 0;
            await StartProcessInternalAsync(pythonEnv ?? _activeEnv, workingDirectory ?? _workingDirectory, cancellationToken).ConfigureAwait(false);
            VariablesUpdated?.Invoke(this, new PythonVariableSnapshot(DateTimeOffset.Now, "常駐核心", Array.Empty<PythonVariableEntry>(), "核心已重啟（globals 已清空）"));
        }
        finally
        {
            _execGate.Release();
        }
    }

    private async Task StartProcessInternalAsync(
        PythonEnvironmentInfo? pythonEnv,
        string? workingDirectory,
        CancellationToken cancellationToken)
    {
        SetState(PythonKernelState.Starting);
        Directory.CreateDirectory(_plotsDirectory);
        StemFiles.Write(Path.GetDirectoryName(_workerScriptPath)!, _workerScriptPath, PythonKernelWorkerScript.Text);

        string pyExe = ResolvePythonExecutable(pythonEnv);
        _activeEnv = pythonEnv;
        _workingDirectory = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
            ? workingDirectory
            : Environment.CurrentDirectory;

        var psi = new ProcessStartInfo
        {
            FileName = pyExe,
            Arguments = $"-I -X utf8 -u \"{_workerScriptPath}\"",          // S6.76 (P6 A)
            WorkingDirectory = _workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        PythonEnvironmentActivator.Apply(psi, pythonEnv);

        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["MPLBACKEND"] = "Agg";
        psi.Environment["LEAF_PLOTS_DIR"] = _plotsDirectory;
        psi.Environment["LEAF_KERNEL_PATH"] = _workingDirectory;          // S6.76: the folder's own modules can be imported (-I leaves it out)

        StemProcess held;
        try { held = StemProcess.Start(psi, _workingDirectory, chosenRoot: pythonEnv?.RootDirectory); }
        catch (StemProcessException)
        {
            SetState(PythonKernelState.Error);
            throw;
        }
        var proc = held.Process;

        bool late;
        lock (_procLock)
        {
            late = _disposed;          // S6.79 (codex679 #7): ended while it started: the new python must not stay behind
            if (!late)
            {
                _held = held;
                _process = proc;
                _stdinWriter = held.StandardInput!;
            }
        }
        if (late)
        {
            try { held.End(); }
            finally { held.Dispose(); }
            throw new ObjectDisposedException(nameof(PersistentPythonKernelService));
        }

        _stdoutReaderTask = Task.Run(() => ReadStdoutLoopAsync(held), CancellationToken.None);
        _stderrReaderTask = Task.Run(() => ReadStderrLoopAsync(held), CancellationToken.None);
        try { await HandshakeAsync(held.StandardInput!, cancellationToken).ConfigureAwait(false); }
        catch (Exception e)
        {
            StopProcessLocked();          // it runs but does not answer: nobody would end it
            if (cancellationToken.IsCancellationRequested) throw;
            SetState(PythonKernelState.Error);
            throw new StemProcessException("start-failed", "Python 核心沒有回應，已停止它。", e);
        }
        finally
        {
            _activeRequestId = null;
            _activeResponseTcs = null;
        }
        SetState(PythonKernelState.Idle);
    }

    /// <summary>For the tests: how long a new kernel may take to answer.</summary>
    internal TimeSpan HandshakeLimit { get; set; } = TimeSpan.FromSeconds(10);

    private async Task HandshakeAsync(StreamWriter stdin, CancellationToken cancellationToken)
    {
        // Verify worker handshake with ping
        string pingId = "ping_" + Guid.NewGuid().ToString("N")[..8];
        _activeRequestId = pingId;
        var pingTcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _activeResponseTcs = pingTcs;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(HandshakeLimit);
        using var reg = timeoutCts.Token.Register(() => pingTcs.TrySetCanceled(timeoutCts.Token));

        await stdin.WriteLineAsync(JsonSerializer.Serialize(new { op = "ping", id = pingId })).ConfigureAwait(false);
        await stdin.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
        await pingTcs.Task.ConfigureAwait(false);
    }

    /// <summary>Is this still the kernel in use? An old one's reader may run on for a moment after a restart.</summary>
    private bool Current(StemProcess held)
    {
        lock (_procLock) return ReferenceEquals(_held, held);
    }

    /// <summary>One line of the worker's protocol (a picture in base64); a longer one ends the kernel.</summary>
    private const int MaxFrame = 64 << 20;

    /// <summary>Pictures kept of one run; together at most <see cref="MaxFrame"/> in memory (the 工作台 shows 20 of them, S6.76 P6 A).</summary>
    public const int MaxPlots = 200;

    private static void Keep(StringBuilder all, string text)
    {
        lock (all) if (all.Length + text.Length <= StemProcess.MaxOutput) all.Append(text);
    }

    private async Task ReadStdoutLoopAsync(StemProcess held)
    {
        try
        {
            var lines = new StemLineReader(held.StandardOutput!, MaxFrame, cut: false);          // a picture is one line
            while (true)
            {
                string? line = await lines.ReadLine().ConfigureAwait(false);
                if (line is null || !Current(held)) break;

                if (line.StartsWith(JsonFramePrefix, StringComparison.Ordinal))
                {
                    string json = line[JsonFramePrefix.Length..];
                    HandleProtocolFrame(json);
                }
                else
                {
                    Keep(_activeStdout, line + Environment.NewLine);
                    StreamOutputReceived?.Invoke(this, new KernelStreamEvent(_activeRequestId ?? string.Empty, _activeCellId, "stdout", line, IsError: false));
                }
            }
        }
        catch (StemProcessException)
        {
            held.End();
        }
        catch
        {
            // Process exited or stream closed
        }
        finally
        {
            if (!_disposed && Current(held))
            {
                _activeResponseTcs?.TrySetException(new InvalidOperationException("Python kernel process exited unexpectedly."));
                SetState(PythonKernelState.Stopped);
            }
        }
    }

    private async Task ReadStderrLoopAsync(StemProcess held)
    {
        try
        {
            var lines = new StemLineReader(held.StandardError!, 64 * 1024, cut: true);
            while (true)
            {
                string? line = await lines.ReadLine().ConfigureAwait(false);
                if (line is null || !Current(held)) break;
                Keep(_activeStderr, line + Environment.NewLine);
                StreamOutputReceived?.Invoke(this, new KernelStreamEvent(_activeRequestId ?? string.Empty, _activeCellId, "stderr", line, IsError: true));
            }
        }
        catch
        {
            // Ignore stream close
        }
    }

    private void HandleProtocolFrame(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement.Clone();
            string type = root.TryGetProperty("type", out var tEl) ? tEl.GetString() ?? string.Empty : string.Empty;
            string reqId = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;

            switch (type)
            {
                case "stream":
                {
                    string streamName = root.TryGetProperty("stream", out var sEl) ? sEl.GetString() ?? "stdout" : "stdout";
                    string text = root.TryGetProperty("text", out var txtEl) ? txtEl.GetString() ?? string.Empty : string.Empty;
                    bool isErr = string.Equals(streamName, "stderr", StringComparison.OrdinalIgnoreCase);
                    Keep(isErr ? _activeStderr : _activeStdout, text);

                    StreamOutputReceived?.Invoke(this, new KernelStreamEvent(reqId, _activeCellId, streamName, text, isErr));
                    break;
                }
                case "plot":
                {
                    string filePath = root.TryGetProperty("filePath", out var fpEl) ? fpEl.GetString() ?? string.Empty : string.Empty;
                    string pngBase64 = root.TryGetProperty("pngBase64", out var b64El) ? b64El.GetString() ?? string.Empty : string.Empty;
                    string cellId = root.TryGetProperty("cellId", out var cEl) ? cEl.GetString() ?? _activeCellId : _activeCellId;
                    int idx = Interlocked.Increment(ref _plotCounter);
                    if (_activePlots.Count >= MaxPlots)
                    {
                        Interlocked.Increment(ref _plotsLeftOut);
                        break;
                    }
                    if (_activePlots.Sum(p => (long)p.PngBase64.Length) + pngBase64.Length > MaxFrame) pngBase64 = string.Empty;          // it is in its file
                    var artifact = new KernelPlotArtifact(idx, cellId, filePath, pngBase64, DateTimeOffset.Now);
                    _activePlots.Add(artifact);
                    PlotCaptured?.Invoke(this, artifact);
                    break;
                }
                case "pong":
                case "exec_done":
                case "inspect_done":
                {
                    if (string.Equals(reqId, _activeRequestId, StringComparison.Ordinal))
                    {
                        _activeResponseTcs?.TrySetResult(root);
                    }
                    break;
                }
            }
        }
        catch
        {
            // Ignore malformed protocol frame
        }
    }

    private static PythonVariableSnapshot ParseVariableSnapshot(JsonElement varsEl, string sourceLabel)
    {
        var list = new List<PythonVariableEntry>();
        foreach (var item in varsEl.EnumerateArray())
        {
            string name = GetJsonString(item, "name");
            string typeName = GetJsonString(item, "type");
            string category = GetJsonString(item, "category", "Object");
            string shape = GetJsonString(item, "shape");
            string dtype = GetJsonString(item, "dtype");
            string summary = GetJsonString(item, "summary");

            PythonVariableTablePreview? table = null;
            if (item.TryGetProperty("table", out var tableEl) && tableEl.ValueKind == JsonValueKind.Object)
            {
                var cols = new List<string>();
                if (tableEl.TryGetProperty("columns", out var colsEl) && colsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var c in colsEl.EnumerateArray()) cols.Add(c.GetString() ?? string.Empty);
                }

                var rows = new List<IReadOnlyList<string>>();
                if (tableEl.TryGetProperty("rows", out var rowsEl) && rowsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var r in rowsEl.EnumerateArray())
                    {
                        if (r.ValueKind != JsonValueKind.Array) continue;
                        var cells = new List<string>();
                        foreach (var cell in r.EnumerateArray()) cells.Add(cell.GetString() ?? string.Empty);
                        rows.Add(cells);
                    }
                }

                int totalRows = tableEl.TryGetProperty("totalRows", out var tr) && tr.TryGetInt32(out int trv) ? trv : rows.Count;
                int totalCols = tableEl.TryGetProperty("totalCols", out var tc) && tc.TryGetInt32(out int tcv) ? tcv : cols.Count;
                bool truncated = tableEl.TryGetProperty("truncated", out var trunc) && trunc.ValueKind == JsonValueKind.True;
                table = new PythonVariableTablePreview(cols, rows, totalRows, totalCols, truncated);
            }

            list.Add(new PythonVariableEntry(name, typeName, category, shape, dtype, summary, table));
        }

        return new PythonVariableSnapshot(DateTimeOffset.Now, sourceLabel, list);
    }

    private static string GetJsonString(JsonElement el, string prop, string fallback = "") =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;

    private static string ResolvePythonExecutable(PythonEnvironmentInfo? env)
    {
        if (env is { IsValid: true } && File.Exists(env.PythonExecutablePath))
        {
            return env.PythonExecutablePath;
        }

        var dirs = LocalProcessRunnerService.AutoDiscoverPythonDirectories();
        foreach (string dir in dirs)
        {
            string candidate = Path.Combine(dir, OperatingSystem.IsWindows() ? "python.exe" : "python3");
            if (File.Exists(candidate)) return candidate;
        }

        return OperatingSystem.IsWindows() ? "python.exe" : "python3";
    }

    private void SetState(PythonKernelState newState)
    {
        if (_state != newState)
        {
            _state = newState;
            StateChanged?.Invoke(this, newState);
        }
    }

    private void StopProcessLocked()
    {
        StemProcess? held;
        Process? proc;
        StreamWriter? writer;
        lock (_procLock)
        {
            held = _held;
            proc = _process;
            writer = _stdinWriter;
            _held = null;
            _process = null;
            _stdinWriter = null;
        }

        if (proc is null) return;

        try
        {
            if (writer is not null && !proc.HasExited)
            {
                writer.WriteLine("{\"op\":\"shutdown\",\"id\":\"bye\"}");
                writer.Flush();
                proc.WaitForExit(350);
            }
        }
        catch
        {
            // Ignore write errors during shutdown
        }

        try
        {
            if (!proc.HasExited)
            {
                held?.End();
                proc.WaitForExit(1500);
            }
        }
        catch
        {
            // Ignore race on exit
        }
        finally
        {
            held?.Dispose();
            SetState(PythonKernelState.Stopped);
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        lock (_procLock)          // S6.79: seen by a start that is going on (above)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _activeResponseTcs?.TrySetCanceled();
        StopProcessLocked();
        _execGate.Dispose();
    }
}
