// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using LeafStem.Core.Models;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Python;
using Microsoft.Win32;

namespace LeafStem.Engine.Terminal;

public sealed record TerminalOutputLine(
    string Text,
    bool IsError,
    DateTimeOffset TimestampUtc);

public sealed record TerminalRunResult(
    string Command,
    int ExitCode,
    TimeSpan Elapsed,
    bool WasCancelled,
    IReadOnlyList<TerminalDiagnosticItem> Diagnostics, bool TimedOut = false);

public sealed record TerminalDiagnosticItem(
    string FilePath,
    int LineNumber,
    string Severity,
    string Code,
    string Message);

/// <summary>
/// Controlled local process runner for human-initiated developer commands (dotnet build/test/run, python, node, etc.).
/// Streams StdOut/StdErr line-by-line and guarantees full process-tree termination on Stop or Dispose.
/// </summary>
public sealed class LocalProcessRunnerService : IDisposable
{
    internal const int MaxLine = 64 * 1024, MaxKeptLines = 20_000;

    private readonly object _gate = new();
    private StemProcess? _active;
    private Process? _activeProcess;
    private CancellationTokenSource? _activeCts;
    private bool _disposed;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _activeProcess is not null && !_activeProcess.HasExited;
            }
        }
    }

    public event EventHandler<TerminalOutputLine>? OutputLineReceived;
    public event EventHandler<TerminalRunResult>? ProcessCompleted;
    public event EventHandler<PythonEnvironmentInfo?>? ActivePythonEnvironmentChanged;

    private PythonEnvironmentInfo? _activePythonEnvironment;

    public PythonEnvironmentInfo? ActivePythonEnvironment
    {
        get => _activePythonEnvironment;
        set
        {
            _activePythonEnvironment = value;
            ActivePythonEnvironmentChanged?.Invoke(this, value);
        }
    }

    /// <summary>
    /// Auto-discovers real local Python installation directories from Windows Registry (HKCU/HKLM)
    /// and standard install locations, strictly excluding Microsoft Store WindowsApps shims.
    /// </summary>
    public static IReadOnlyList<string> AutoDiscoverPythonDirectories()
    {
        var discovered = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddDir(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            string clean = dir.Trim().Trim('"').TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (IsWindowsAppsShimPath(clean)) return;
            if (!Directory.Exists(clean)) return;

            string pyExe = Path.Combine(clean, OperatingSystem.IsWindows() ? "python.exe" : "python3");
            if (!File.Exists(pyExe)) return;

            if (seen.Add(clean))
            {
                discovered.Add(clean);
            }
        }

        if (OperatingSystem.IsWindows())
        {
            ScanPythonRegistry(Registry.CurrentUser, TryAddDir);
            ScanPythonRegistry(Registry.LocalMachine, TryAddDir);

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            TryAddMatchingSubdirs(Path.Combine(localAppData, "Programs", "Python"), "Python3*", TryAddDir);
            TryAddMatchingSubdirs(programFiles, "Python3*", TryAddDir);
            TryAddMatchingSubdirs(@"C:\", "Python3*", TryAddDir);
            TryAddDir(Path.Combine(userProfile, "anaconda3"));
            TryAddDir(Path.Combine(userProfile, "miniconda3"));
        }

        return discovered;
    }

    [SupportedOSPlatform("windows")]
    private static void ScanPythonRegistry(RegistryKey root, Action<string?> onCandidate)
    {
        try
        {
            using var coreKey = root.OpenSubKey(@"Software\Python\PythonCore");
            if (coreKey is null) return;

            foreach (string version in coreKey.GetSubKeyNames().OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using var installKey = coreKey.OpenSubKey($@"{version}\InstallPath");
                    if (installKey is null) continue;
                    string? path = installKey.GetValue(null) as string;
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        onCandidate(path);
                    }
                    else if (installKey.GetValue("ExecutablePath") is string exePath && !string.IsNullOrWhiteSpace(exePath))
                    {
                        onCandidate(Path.GetDirectoryName(exePath));
                    }
                }
                catch
                {
                    // Skip unreadable registry subkey.
                }
            }
        }
        catch
        {
            // Registry unavailable.
        }
    }

    private static void TryAddMatchingSubdirs(string parentDir, string pattern, Action<string?> onCandidate)
    {
        if (string.IsNullOrWhiteSpace(parentDir) || !Directory.Exists(parentDir)) return;
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(parentDir, pattern).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                onCandidate(dir);
            }
        }
        catch
        {
            // Ignore inaccessible folders.
        }
    }

    /// <summary>S6.74: a program by its name: the full path of its .exe on the PATH (with the Pythons found), never in the working folder,
    /// never a Microsoft Store shim; null: there is none.</summary>
    public static string? FindProgram(string name, string? refuseUnder = null, bool discover = true)
    {
        string? refused = refuseUnder is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(refuseUnder)) + Path.DirectorySeparatorChar;
        string basePath = string.Join(Path.PathSeparator, new[]
        {
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Process),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine)
        }.Where(p => !string.IsNullOrWhiteSpace(p)));
        foreach (string part in (discover ? BuildEnhancedPath(basePath, AutoDiscoverPythonDirectories()) : basePath).Split(Path.PathSeparator))          // S6.75: discover false: the PATH alone (L7 A)
        {
            string folder = part.Trim().Trim('"');
            if (folder.Length == 0 || !Path.IsPathFullyQualified(folder) || IsWindowsAppsShimPath(folder)) continue;
            if (refused is not null && (Path.GetFullPath(folder) + Path.DirectorySeparatorChar).StartsWith(refused, StringComparison.OrdinalIgnoreCase)) continue;          // not one the open folder brings
            string exe = Path.Combine(folder, OperatingSystem.IsWindows() ? name + ".exe" : name);
            if (!File.Exists(exe)) continue;
            // codex674b #3: nor one that only a link leads there to
            if (refuseUnder is not null && ReallyUnder(exe, refuseUnder)) continue;
            return exe;
        }
        return null;
    }

    /// <summary>The program leads into the folder (or cannot be followed): not used.</summary>
    private static bool ReallyUnder(string exe, string folder)
    {
        try { return LeafStem.Core.Security.StemFiles.ReallyInside(exe, folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { return true; }
    }

        public static bool IsWindowsAppsShimPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string normalized = path.Replace('/', '\\');
        return normalized.Contains(@"\Microsoft\WindowsApps", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Merges discovered real Python directories (+ Scripts) ahead of WindowsApps shims in PATH.
    /// </summary>
    public static string BuildEnhancedPath(string? basePath, IReadOnlyList<string> pythonDirs)
    {
        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddUnique(string? entry)
        {
            if (string.IsNullOrWhiteSpace(entry)) return;
            string clean = entry.Trim().Trim('"');
            if (clean.Length == 0) return;
            if (seen.Add(clean))
            {
                ordered.Add(clean);
            }
        }

        // 1. Discovered real Python directories and their Scripts subdirectories come first
        foreach (string pyDir in pythonDirs)
        {
            if (IsWindowsAppsShimPath(pyDir)) continue;
            AddUnique(pyDir);
            string scripts = Path.Combine(pyDir, "Scripts");
            if (Directory.Exists(scripts))
            {
                AddUnique(scripts);
            }
        }

        // 2. Non-WindowsApps entries from merged Machine + User + Process PATH
        var deferredShims = new List<string>();
        if (!string.IsNullOrWhiteSpace(basePath))
        {
            foreach (string part in basePath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (IsWindowsAppsShimPath(part))
                {
                    deferredShims.Add(part);
                }
                else
                {
                    AddUnique(part);
                }
            }
        }

        // 3. Keep WindowsApps entries at the very end so real Python always wins
        foreach (string shim in deferredShims)
        {
            AddUnique(shim);
        }

        return string.Join(Path.PathSeparator, ordered);
    }

    /// <summary>
    /// Resolves the best smart-run command for the active file extension (F5 / Run button).
    /// </summary>
    public static (string CommandLine, string? HintMessage) ResolveSmartRunCommand(
        string? filePath,
        string? languageExtension = null,
        string? detectedPythonExe = null)
    {
        string ext = !string.IsNullOrWhiteSpace(languageExtension)
            ? languageExtension.ToLowerInvariant()
            : (!string.IsNullOrWhiteSpace(filePath) ? Path.GetExtension(filePath).ToLowerInvariant() : string.Empty);

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return ("dotnet run", null);
        }

        string quoted = $"\"{filePath}\"";
        return ext switch
        {
            ".py" or ".pyw" => (string.IsNullOrWhiteSpace(detectedPythonExe) ? $"python {quoted}" : $"& \"{detectedPythonExe}\" {quoted}", null),
            ".m" => ($"matlab -batch \"run('{filePath.Replace("'", "''")}')\"", "提示：若本機未安裝 MATLAB，可改用 octave-cli 執行 .m 腳本。"),
            ".js" or ".mjs" or ".cjs" => ($"node {quoted}", null),
            ".ts" or ".tsx" => ($"npx tsx {quoted}", null),
            ".go" => ($"go run {quoted}", null),
            ".rs" => ("cargo run", null),
            ".sh" or ".bash" => ($"bash {quoted}", null),
            ".ps1" => ($"powershell -NoProfile -ExecutionPolicy Bypass -File {quoted}", null),
            _ => ("dotnet run", null)
        };
    }

    /// <summary>
    /// Writes a line to the running child process's stdin (supports interactive Python input(), etc.).
    /// </summary>
    public async Task<bool> SendInputLineAsync(string inputLine)
    {
        StemProcess? held;
        lock (_gate)
        {
            held = _active;
        }

        if (held?.StandardInput is not { } input || held.Process.HasExited)
        {
            return false;
        }

        try
        {
            await input.WriteLineAsync(inputLine).ConfigureAwait(false);
            await input.FlushAsync().ConfigureAwait(false);
            OutputLineReceived?.Invoke(this, new TerminalOutputLine(inputLine, IsError: false, DateTimeOffset.UtcNow));
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>S6.60 (F2 A): nothing runs without end. Long, for a server that the person started and can stop.</summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromHours(8);

    public async Task<TerminalRunResult> RunCommandAsync(
        string workspaceRoot,
        string commandLine,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string>? customEnvironmentVariables = null, TimeSpan? timeLimit = null, IReadOnlyList<string>? program = null)
    {
        // S6.74: program: a full path to an .exe and its arguments, each apart; started without a shell, so that nothing in them is a command
        var limit = timeLimit ?? TimeLimit;
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return new TerminalRunResult(string.Empty, 0, TimeSpan.Zero, false, Array.Empty<TerminalDiagnosticItem>());
        }

        StopCurrentProcess();

        string workingDir = !string.IsNullOrWhiteSpace(workspaceRoot) && Directory.Exists(workspaceRoot)
            ? Path.GetFullPath(workspaceRoot)
            : Environment.CurrentDirectory;

        var sw = Stopwatch.StartNew();
        var collectedLines = new List<string>();
        bool hadStdErr = false;
        bool wasCancelled = false, timedOut = false;
        int exitCode = -1;

        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var psi = new ProcessStartInfo
        {
            FileName = program is { Count: > 0 } ? program[0] : OperatingSystem.IsWindows() ? "powershell.exe" : "/bin/sh",
            WorkingDirectory = workingDir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8NoBom,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        // Merge latest Machine + User + Process PATH with auto-discovered real Python prioritized ahead of WindowsApps
        string combinedBasePath = string.Join(
            Path.PathSeparator,
            new[]
            {
                Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Process),
                Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
                Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine)
            }.Where(p => !string.IsNullOrWhiteSpace(p)));
        var pyDirs = AutoDiscoverPythonDirectories();
        psi.Environment["PATH"] = BuildEnhancedPath(combinedBasePath, pyDirs);
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        var activeEnv = _activePythonEnvironment;
        if (activeEnv is not null)
        {
            var baseDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in psi.Environment)
            {
                if (kv.Value is not null) baseDict[kv.Key] = kv.Value;
            }

            var activated = PythonEnvironmentActivator.BuildActivatedEnvironmentVariables(activeEnv, baseDict);
            psi.Environment.Clear();
            foreach (var kv in activated)
            {
                psi.Environment[kv.Key] = kv.Value;
            }
        }

        if (customEnvironmentVariables is not null)
        {
            foreach (var kv in customEnvironmentVariables)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key))
                {
                    psi.Environment[kv.Key] = kv.Value ?? string.Empty;
                }
            }
        }

        if (program is { Count: > 0 })
        {
            if (!Path.IsPathFullyQualified(program[0])) throw new ArgumentException("the program needs its full path", nameof(program));
            foreach (string argument in program.Skip(1)) psi.ArgumentList.Add(argument);
        }
        else if (OperatingSystem.IsWindows())
        {
            string cmdBase64 = Convert.ToBase64String(utf8NoBom.GetBytes(commandLine));
            psi.ArgumentList.Add("-NoLogo");
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add($"[Console]::InputEncoding = [Console]::OutputEncoding = $OutputEncoding = [System.Text.UTF8Encoding]::new($false); Invoke-Expression ([System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{cmdBase64}')))");
        }
        else
        {
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(commandLine);
        }

        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        StemProcess? held = null;

        lock (_gate)
        {
            _activeCts = linkedCts;
        }

        try
        {
            linkedCts.Token.ThrowIfCancellationRequested();          // S6.72: stopped while it was being made ready: it does not start
            held = StemProcess.Start(psi, workingDir);
            var process = held.Process;
            lock (_gate)
            {
                _active = held;
                _activeProcess = process;
            }
            linkedCts.Token.ThrowIfCancellationRequested();
            using var clock = new Timer(_ => { timedOut = true; StopRun(held, linkedCts); }, null, limit, Timeout.InfiniteTimeSpan);

            Task readOut = PumpStreamAsync(held.StandardOutput!, isError: false, collectedLines, () => { }, linkedCts.Token);
            Task readErr = PumpStreamAsync(held.StandardError!, isError: true, collectedLines, () => hadStdErr = true, linkedCts.Token);

            await Task.WhenAll(readOut, readErr, process.WaitForExitAsync(linkedCts.Token)).ConfigureAwait(false);
            exitCode = process.ExitCode;

            if (exitCode == 9009 && !hadStdErr)
            {
                EmitLine("[診斷提示] 找不到指定的執行檔或工具（ExitCode 9009）。請確認該工具（如 python / dotnet / node / matlab）已正確安裝於本機並加入系統 PATH。", isError: true, collectedLines);
            }
        }
        catch (OperationCanceledException)
        {
            wasCancelled = !timedOut;
            held?.End();
        }
        catch (Exception ex)
        {
            EmitLine($"[執行器錯誤] {ex.Message}", isError: true, collectedLines);
        }
        finally
        {
            sw.Stop();
            lock (_gate)
            {
                if (ReferenceEquals(_active, held))
                {
                    _active = null;
                    _activeProcess = null;
                }

                if (ReferenceEquals(_activeCts, linkedCts))
                {
                    _activeCts = null;
                }
            }

            held?.Dispose();
            linkedCts.Dispose();
        }

        if (timedOut) EmitLine($"[執行器] 超過時間上限（{limit:g}），已停止。", isError: true, collectedLines);
        var diagnostics = BuildErrorParser.ParseOutput(collectedLines, workingDir);
        var result = new TerminalRunResult(commandLine, exitCode, sw.Elapsed, wasCancelled, diagnostics, timedOut);
        ProcessCompleted?.Invoke(this, result);
        return result;
    }

    public void StopCurrentProcess()
    {
        StemProcess? held;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            held = _active;
            cts = _activeCts;
        }

        StopRun(held, cts);
    }

    private static void StopRun(StemProcess? held, CancellationTokenSource? cts)
    {
        try { cts?.Cancel(); }
        catch (ObjectDisposedException) { }
        held?.End();
    }

    private async Task PumpStreamAsync(
        StreamReader reader,
        bool isError,
        List<string> collectedLines,
        Action onLineSeen,
        CancellationToken cancellationToken)
    {
        var lines = new StemLineReader(reader, MaxLine, cut: true);
        while (!cancellationToken.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await lines.ReadLine(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (line is null) break;
            onLineSeen();
            EmitLine(line, isError, collectedLines);
        }
    }

    private void EmitLine(string line, bool isError, List<string> collectedLines)
    {
        lock (collectedLines)
        {
            // a server can run for hours: only the last lines are kept for the diagnostics
            if (collectedLines.Count >= MaxKeptLines) collectedLines.RemoveRange(0, MaxKeptLines / 2);
            collectedLines.Add(line);
        }

        OutputLineReceived?.Invoke(this, new TerminalOutputLine(line, isError, DateTimeOffset.UtcNow));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopCurrentProcess();
    }
}
