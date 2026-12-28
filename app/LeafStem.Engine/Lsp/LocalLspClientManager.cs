// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using LeafStem.Core.Models;
using LeafStem.Core.Security;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Python;

namespace LeafStem.Engine.Lsp;

public sealed record LspDiagnostic(int Line0, int Column0, int EndLine0, int EndColumn0, int Severity, string Code, string Message, string Source);
public sealed record LspHover(string Text);
public sealed record LspCompletionItem(string Label, int Kind, string Detail, string InsertText, string Documentation);
public sealed record LspLocation(string FilePath, int Line0, int Column0, int EndLine0, int EndColumn0);
public sealed class LspDiagnosticsEventArgs(string filePath, IReadOnlyList<LspDiagnostic> diagnostics) : EventArgs
{
    public string FilePath { get; } = filePath;
    public IReadOnlyList<LspDiagnostic> Diagnostics { get; } = diagnostics;
}

/// <summary>一個候選本機語言伺服器（可執行檔名 + 預設參數）。</summary>
public sealed record LspServerCandidate(string Name, string Executable, string[] Arguments);

/// <summary>使用者自訂伺服器命令覆寫。</summary>
public sealed class LspServerOverride
{
    public string Command { get; set; } = string.Empty;
    public List<string> Args { get; set; } = new();
}

/// <summary>
/// 自訂伺服器命令持久化：<c>(stem)\lsp-servers.json</c>（PID+GUID 暫存檔原子寫入）。
/// 鍵為語言群組（python / csharp / cpp / typescript / rust / go）。
/// </summary>
public sealed class LspServerOverrideStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public LspServerOverrideStore(string filePath)
    {
        FilePath = StemFiles.Given(filePath, nameof(filePath));
    }

    public string FilePath { get; }

    public Dictionary<string, LspServerOverride> Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, LspServerOverride>>(File.ReadAllText(FilePath, Encoding.UTF8), JsonOptions);
                if (parsed is not null) return new Dictionary<string, LspServerOverride>(parsed, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch
        {
            // malformed → defaults
        }

        return new Dictionary<string, LspServerOverride>(StringComparer.OrdinalIgnoreCase);
    }

    public void Save(Dictionary<string, LspServerOverride> overrides)
    {
        StemFiles.Write(Path.GetDirectoryName(FilePath)!, FilePath, JsonSerializer.Serialize(overrides, JsonOptions));
    }

    public void SetOverride(string group, string command, IEnumerable<string>? args = null)
    {
        var all = Load();
        all[group] = new LspServerOverride { Command = command, Args = args?.ToList() ?? new() };
        Save(all);
    }
}

/// <summary>100% 離線伺服器探測：只在本機目錄與 PATH 尋找已安裝伺服器，絕不下載。</summary>
public static class LspServerProbe
{
    private static readonly string[] Extensions = { ".exe", ".cmd", ".bat", ".com" };

    public static readonly IReadOnlyDictionary<string, LspServerCandidate[]> Catalog = new Dictionary<string, LspServerCandidate[]>
    {
        ["python"] = new[]
        {
            new LspServerCandidate("basedpyright", "basedpyright-langserver", new[] { "--stdio" }),
            new LspServerCandidate("pyright", "pyright-langserver", new[] { "--stdio" }),
            new LspServerCandidate("ruff", "ruff", new[] { "server" }),
            new LspServerCandidate("pylsp", "pylsp", Array.Empty<string>())
        },
        ["csharp"] = new[] { new LspServerCandidate("csharp-ls", "csharp-ls", Array.Empty<string>()) },
        ["cpp"] = new[] { new LspServerCandidate("clangd", "clangd", Array.Empty<string>()) },
        ["typescript"] = new[] { new LspServerCandidate("typescript-language-server", "typescript-language-server", new[] { "--stdio" }) },
        ["rust"] = new[] { new LspServerCandidate("rust-analyzer", "rust-analyzer", Array.Empty<string>()) },
        ["go"] = new[] { new LspServerCandidate("gopls", "gopls", Array.Empty<string>()) }
    };

    public static string? GroupForExtension(string ext) => ext.ToLowerInvariant() switch
    {
        ".py" or ".pyw" => "python",
        ".cs" => "csharp",
        ".c" or ".h" or ".cpp" or ".cc" or ".cxx" or ".hpp" or ".hh" => "cpp",
        ".ts" or ".tsx" or ".js" or ".jsx" or ".mjs" or ".cjs" => "typescript",
        ".rs" => "rust",
        ".go" => "go",
        _ => null
    };

    public static string LanguageIdForExtension(string ext) => ext.ToLowerInvariant() switch
    {
        ".py" or ".pyw" => "python",
        ".cs" => "csharp",
        ".c" or ".h" => "c",
        ".cpp" or ".cc" or ".cxx" or ".hpp" or ".hh" => "cpp",
        ".ts" => "typescript",
        ".tsx" => "typescriptreact",
        ".js" or ".mjs" or ".cjs" => "javascript",
        ".jsx" => "javascriptreact",
        ".rs" => "rust",
        ".go" => "go",
        _ => "plaintext"
    };

    /// <summary>依序（Python 先查作用中環境與 Scripts\，再查合併 PATH）找出第一個可用伺服器。</summary>
    public static (LspServerCandidate Candidate, string ResolvedPath)? Find(
        string group,
        PythonEnvironmentInfo? env,
        LspServerOverrideStore? overrides = null,
        IEnumerable<string>? extraSearchDirs = null)
    {
        var dirs = new List<string>();
        if (group == "python" && env is not null)
        {
            if (!string.IsNullOrWhiteSpace(env.RootDirectory))
            {
                dirs.Add(Path.Combine(env.RootDirectory, "Scripts"));
                dirs.Add(Path.Combine(env.RootDirectory, "bin"));
                dirs.Add(env.RootDirectory);
            }

            string? exeDir = Path.GetDirectoryName(env.PythonExecutablePath);
            if (!string.IsNullOrWhiteSpace(exeDir)) dirs.Add(exeDir);
        }

        if (extraSearchDirs is not null) dirs.AddRange(extraSearchDirs);
        dirs.AddRange(MergedPathDirectories());

        if (overrides is not null && overrides.Load().TryGetValue(group, out var ov) && !string.IsNullOrWhiteSpace(ov.Command))
        {
            string? resolved = Resolve(ov.Command, dirs);
            if (resolved is not null)
            {
                return (new LspServerCandidate(Path.GetFileNameWithoutExtension(resolved), ov.Command, ov.Args.ToArray()), resolved);
            }
        }

        if (!Catalog.TryGetValue(group, out var candidates)) return null;
        foreach (var cand in candidates)
        {
            string? resolved = Resolve(cand.Executable, dirs);
            if (resolved is not null) return (cand, resolved);
        }

        return null;
    }

    internal static IEnumerable<string> MergedPathDirectories()
    {
        var parts = new[]
        {
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Process),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine)
        };
        return parts.Where(p => !string.IsNullOrWhiteSpace(p))
            .SelectMany(p => p!.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            .Select(d => d.Trim().Trim('"'))
            .Where(d => d.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    internal static string? Resolve(string command, IEnumerable<string> dirs)
    {
        try
        {
            if (Path.IsPathRooted(command)) return File.Exists(command) ? command : null;
            foreach (string dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                if (Path.HasExtension(command))
                {
                    string direct = Path.Combine(dir, command);
                    if (File.Exists(direct)) return direct;
                    continue;
                }

                foreach (string ext in OperatingSystem.IsWindows() ? Extensions : new[] { string.Empty })
                {
                    string full = Path.Combine(dir, command + ext);
                    if (File.Exists(full)) return full;
                }
            }
        }
        catch
        {
            // ignore unreadable directories
        }

        return null;
    }
}

/// <summary>
/// v5.4.0-B 本機 LSP 客戶端管理器：按需懶啟動、全量文字同步（300ms 防抖）、hover / completion /
/// definition / references 請求、診斷推播事件，以及 shutdown + exit 與子程序樹清理。
/// 完全離線：只啟動本機已安裝的伺服器，絕不自動下載；找不到伺服器時靜默降級（回傳空結果）。
/// </summary>
public sealed partial class LocalLspClientManager : IAsyncDisposable
{
    private static readonly TimeSpan InitializeTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(6);
    public static readonly TimeSpan ChangeDebounce = TimeSpan.FromMilliseconds(300);

    private sealed class Session
    {
        public required string Group { get; init; }
        public required string ServerName { get; init; }
        public required string WorkspaceRoot { get; init; }
        public required StemProcess Held { get; init; }
        public Process Process => Held.Process;
        public required LspJsonRpcTransport Transport { get; init; }
        public ConcurrentDictionary<string, int> OpenDocs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public ConcurrentDictionary<string, string> LastSynced { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>S6.77 (Q3 A #7): requests in a row that got no answer within <see cref="NoAnswer"/>.</summary>
        public int Missed;
    }

    private readonly LspServerOverrideStore? _overrides;          // S6.75: none when nothing is kept
    private readonly object _gate = new();
    private readonly Dictionary<string, Task<Session?>> _starting = new();
    private readonly Dictionary<string, CancellationTokenSource> _startingCancellation = new();
    private readonly ConcurrentDictionary<string, Session> _ready = new();
    private readonly ConcurrentDictionary<string, string> _pendingText = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _debounce = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _failedGroups = new();

    public LocalLspClientManager(LspServerOverrideStore? overrides)
    {
        _overrides = overrides;
    }

    public bool Enabled { get; set; } = true;
    public event EventHandler<LspDiagnosticsEventArgs>? DiagnosticsPublished;
    public event EventHandler? StatusChanged;

    public int ActiveSessionCount => _ready.Count;
    public IReadOnlyCollection<int> ActiveProcessIds => _ready.Values.Select(s => { try { return s.Process.Id; } catch { return -1; } }).ToList();

    public static string PathToUri(string path) => new Uri(Path.GetFullPath(path)).AbsoluteUri;
    public static string UriToPath(string uri)
    {
        try { return new Uri(uri).LocalPath; } catch { return uri; }
    }

    /// <summary>該副檔名目前使用的後端標籤：<c>LSP (name)</c> 或 <c>內建離線 AST 引擎</c>。</summary>
    public string GetStatusLabel(string extension)
    {
        string? group = LspServerProbe.GroupForExtension(extension);
        if (group is not null && _ready.TryGetValue(group, out var s)) return $"LSP ({s.ServerName})";
        return "內建離線 AST 引擎";
    }

    public string DescribeAvailability(PythonEnvironmentInfo? env)
    {
        var sb = new StringBuilder();
        foreach (var group in LspServerProbe.Catalog.Keys)
        {
            var found = LspServerProbe.Find(group, env, _overrides);
            string state = _ready.TryGetValue(group, out var s) ? $"運行中 LSP ({s.ServerName})"
                : found is not null ? $"已安裝 {found.Value.Candidate.Name}（待命，開啟檔案時啟動）"
                : "未安裝 → 內建離線 AST 引擎";
            sb.AppendLine($"   • {group}: {state}");
        }

        return sb.ToString().TrimEnd();
    }

    // ================================ Lifecycle ==============================================

    public Task<bool> EnsureStartedAsync(string filePath, string workspaceRoot, PythonEnvironmentInfo? env, CancellationToken ct = default)
        => EnsureStartedForGroupAsync(LspServerProbe.GroupForExtension(Path.GetExtension(filePath)), workspaceRoot, env, ct);

    public async Task<bool> EnsureStartedForGroupAsync(string? group, string workspaceRoot, PythonEnvironmentInfo? env, CancellationToken ct = default)
    {
        if (!Enabled || group is null || _closed) return false;          // S6.75: none after it was put away
        if (_ready.ContainsKey(group)) return true;

        Task<Session?> task;
        lock (_gate)
        {
            if (_failedGroups.Contains(group)) return false;
            if (!_starting.TryGetValue(group, out task!))
            {
                var cancellation = new CancellationTokenSource();
                task = Task.Run(() => StartSessionAsync(group, workspaceRoot, env, cancellation.Token));          // codex675 #8: the looking and starting are not under the lock
                _starting[group] = task;
                _startingCancellation[group] = cancellation;
                task.ContinueWith(
                    _ => CompleteStartup(group, task, cancellation),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }

        var session = await task.WaitAsync(ct).ConfigureAwait(false);
        return session is not null;
    }

    private void CompleteStartup(string group, Task<Session?> task, CancellationTokenSource startupCancellation)
    {
        lock (_gate)
        {
            if (_starting.TryGetValue(group, out var current) && ReferenceEquals(current, task))
            {
                _starting.Remove(group);
            }

            if (_startingCancellation.TryGetValue(group, out var currentCancellation) &&
                ReferenceEquals(currentCancellation, startupCancellation))
            {
                _startingCancellation.Remove(group);
            }
        }

        startupCancellation.Dispose();
    }

    private async Task<Session?> StartSessionAsync(
        string group,
        string workspaceRoot,
        PythonEnvironmentInfo? env,
        CancellationToken startupToken)
    {
        StemProcess? held = null;
        LspJsonRpcTransport? transport = null;
        try
        {
            startupToken.ThrowIfCancellationRequested();
            // S6.75 (L2 A): none in the open folder unless the person chose it
            var found = LspServerSafety.Find(group, env, _overrides, workspaceRoot);
            if (found is null)
            {
                if (!startupToken.IsCancellationRequested) MarkFailed(group, LspProblem.None);
                return null;
            }

            var (cand, resolved, chosen) = (found.Candidate, found.Path, found.Chosen);
            if (LspServerSafety.CmdUnsafe(resolved, cand.Arguments))          // S6.75 (L3 A)
            {
                if (!startupToken.IsCancellationRequested) MarkFailed(group, LspProblem.Cmd);
                return null;
            }
            string? chosenRoot = chosen ? Path.GetDirectoryName(resolved) : null;
            var psi = new ProcessStartInfo
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = Directory.Exists(workspaceRoot) ? workspaceRoot : Environment.CurrentDirectory
            };

            string ext = Path.GetExtension(resolved).ToLowerInvariant();
            if (ext is ".cmd" or ".bat")
            {
                _ = StemProcess.Resolve(resolved, null, workspaceRoot, chosenRoot);
                psi.FileName = "cmd.exe";
                psi.ArgumentList.Add("/d");
                psi.ArgumentList.Add("/c");
                psi.ArgumentList.Add(resolved);
            }
            else
            {
                psi.FileName = resolved;
            }

            foreach (string a in cand.Arguments) psi.ArgumentList.Add(a);

            if (group == "python") PythonEnvironmentActivator.Apply(psi, env);
            // codex675 #4: what the server starts by name is not looked for in the open folder either
            psi.Environment["PATH"] = LspServerSafety.CleanPath(psi.Environment.TryGetValue("PATH", out string? path) ? path : null, workspaceRoot, chosenRoot);

            held = StemProcess.Start(psi, workspaceRoot, chosenRoot: chosenRoot);
            var process = held.Process;
            startupToken.ThrowIfCancellationRequested();

            _ = Drain(held.StandardError!);

            transport = new LspJsonRpcTransport(held.StandardOutput!.BaseStream, held.StandardInput!.BaseStream);
            var session = new Session
            {
                Group = group,
                ServerName = cand.Name,
                WorkspaceRoot = workspaceRoot,
                Held = held,
                Transport = transport
            };
            transport.NotificationReceived += (_, n) => OnNotification(session, n);
            transport.Start();

            string rootUri = PathToUri(workspaceRoot);
            var initParams = new Dictionary<string, object?>
            {
                ["processId"] = Environment.ProcessId,
                ["clientInfo"] = new { name = "LeafStem", version = "5.4.0" },
                ["rootUri"] = rootUri,
                ["rootPath"] = workspaceRoot,
                ["workspaceFolders"] = new[] { new { uri = rootUri, name = Path.GetFileName(workspaceRoot.TrimEnd('\\', '/')) } },
                ["capabilities"] = new
                {
                    textDocument = new
                    {
                        synchronization = new { didSave = true, dynamicRegistration = false },
                        hover = new { contentFormat = new[] { "markdown", "plaintext" } },
                        completion = new
                        {
                            completionItem = new { snippetSupport = false, documentationFormat = new[] { "markdown", "plaintext" } }
                        },
                        definition = new { linkSupport = true },
                        references = new { },
                        publishDiagnostics = new { relatedInformation = false }
                    },
                    workspace = new { configuration = true, workspaceFolders = true, applyEdit = false },          // S6.75 (L8 A)
                    general = new { positionEncodings = new[] { "utf-16" } }
                }
            };

            transport.EditRefused += (_, _) => Refused(group);
            await transport.SendRequestAsync("initialize", initParams, InitializeTimeout, startupToken).ConfigureAwait(false);
            startupToken.ThrowIfCancellationRequested();
            await transport.SendNotificationAsync("initialized", new { }, startupToken).ConfigureAwait(false);
            startupToken.ThrowIfCancellationRequested();

            lock (_gate)
            {
                startupToken.ThrowIfCancellationRequested();
                _ready[group] = session;
            }
            _ = transport.Completion.ContinueWith(_ => OnClosed(session), TaskScheduler.Default);          // also when it has closed already

            StatusChanged?.Invoke(this, EventArgs.Empty);
            return session;
        }
        catch
        {
            held?.End();
            if (transport is not null)
            {
                try { await transport.DisposeAsync().ConfigureAwait(false); } catch { }
            }

            held?.Dispose();
            if (!startupToken.IsCancellationRequested) MarkFailed(group, LspProblem.Failed);
            return null;
        }
    }

    private void MarkFailed(string group, string problem)
    {
        lock (_gate) _failedGroups.Add(group);
        _problems[group] = problem;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>清除「啟動失敗」記憶（例如使用者剛安裝伺服器、切換環境後重新嘗試）。</summary>
    public void ResetFailures()
    {
        lock (_gate) _failedGroups.Clear();
        _problems.Clear();
        _crashes.Clear();
    }

    private void OnNotification(Session session, LspNotification n)
    {
        if (n.Method != "textDocument/publishDiagnostics" || n.Params.ValueKind != JsonValueKind.Object) return;
        try
        {
            string uri = n.Params.GetProperty("uri").GetString() ?? string.Empty;
            // S6.75 (codex675 #16): only of a file this server has, and not older than the text it has now
            string full = Path.GetFullPath(UriToPath(uri));
            if (!session.OpenDocs.TryGetValue(full, out int now)) return;
            if (n.Params.TryGetProperty("version", out var said) && said.ValueKind == JsonValueKind.Number && said.TryGetInt32(out int version) && version < now) return;
            var list = new List<LspDiagnostic>();
            if (n.Params.TryGetProperty("diagnostics", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in arr.EnumerateArray().Take(MostDiagnostics))          // codex675 #11
                {
                    var range = d.GetProperty("range");
                    var s = range.GetProperty("start");
                    var e = range.GetProperty("end");
                    string code = d.TryGetProperty("code", out var c) ? (c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : c.GetRawText()) : string.Empty;
                    list.Add(new LspDiagnostic(
                        s.GetProperty("line").GetInt32(), s.GetProperty("character").GetInt32(),
                        e.GetProperty("line").GetInt32(), e.GetProperty("character").GetInt32(),
                        d.TryGetProperty("severity", out var sev) && sev.ValueKind == JsonValueKind.Number ? sev.GetInt32() : 1,
                        code,
                        d.TryGetProperty("message", out var m) ? Short(m.GetString() ?? string.Empty) : string.Empty,
                        d.TryGetProperty("source", out var src) ? src.GetString() ?? session.ServerName : session.ServerName));
                }
            }

            DiagnosticsPublished?.Invoke(this, new LspDiagnosticsEventArgs(full, list));
        }
        catch
        {
            // malformed notification
        }
    }

    // ================================ Document sync ==========================================

    private Session? SessionFor(string filePath)
    {
        string? group = LspServerProbe.GroupForExtension(Path.GetExtension(filePath));
        return group is not null && _ready.TryGetValue(group, out var s) ? s : null;
    }

    /// <summary>開啟文件：必要時啟動伺服器並送出 didOpen（已開啟則改送全量 didChange）。</summary>
    public async Task<bool> OpenDocumentAsync(string filePath, string text, string workspaceRoot, PythonEnvironmentInfo? env, CancellationToken ct = default)
    {
        if (!await EnsureStartedAsync(filePath, workspaceRoot, env, ct).ConfigureAwait(false)) return false;
        var session = SessionFor(filePath);
        if (session is null) return false;

        string full = Path.GetFullPath(filePath);
        try
        {
            if (session.OpenDocs.TryGetValue(full, out int version))
            {
                await SendChangeAsync(session, full, text).ConfigureAwait(false);
                return true;
            }

            session.OpenDocs[full] = 1;
            session.LastSynced[full] = text;
            await session.Transport.SendNotificationAsync("textDocument/didOpen", new
            {
                textDocument = new
                {
                    uri = PathToUri(full),
                    languageId = LspServerProbe.LanguageIdForExtension(Path.GetExtension(full)),
                    version = 1,
                    text
                }
            }, ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>300ms 防抖後送出全量 <c>textDocument/didChange</c>（TextDocumentSyncKind.Full）。</summary>
    public void ScheduleChange(string filePath, string text)
    {
        if (!Enabled) return;
        var session = SessionFor(filePath);
        if (session is null) return;

        string full = Path.GetFullPath(filePath);
        if (!session.OpenDocs.ContainsKey(full)) return;

        _pendingText[full] = text;
        var cts = new CancellationTokenSource();
        if (_debounce.TryGetValue(full, out var old))
        {
            try { old.Cancel(); old.Dispose(); } catch { }
        }

        _debounce[full] = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(ChangeDebounce, cts.Token).ConfigureAwait(false);
                await FlushPendingAsync(full).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
            }
        });
    }

    /// <summary>立即送出尚未同步的變更（請求前呼叫，確保伺服器看到最新文字）。</summary>
    public async Task FlushPendingAsync(string filePath)
    {
        string full = Path.GetFullPath(filePath);
        if (!_pendingText.TryRemove(full, out string? text)) return;
        if (_debounce.TryRemove(full, out var cts))
        {
            try { cts.Cancel(); cts.Dispose(); } catch { }
        }

        var session = SessionFor(full);
        if (session is null || !session.OpenDocs.ContainsKey(full)) return;
        await SendChangeAsync(session, full, text).ConfigureAwait(false);
    }

    private static async Task SendChangeAsync(Session session, string full, string text)
    {
        if (session.LastSynced.TryGetValue(full, out var last) && string.Equals(last, text, StringComparison.Ordinal)) return;
        int version = session.OpenDocs.AddOrUpdate(full, 2, (_, v) => v + 1);
        session.LastSynced[full] = text;
        await session.Transport.SendNotificationAsync("textDocument/didChange", new
        {
            textDocument = new { uri = PathToUri(full), version },
            contentChanges = new[] { new { text } }
        }).ConfigureAwait(false);
    }

    public async Task SaveDocumentAsync(string filePath, string? text = null)
    {
        var session = SessionFor(filePath);
        string full = Path.GetFullPath(filePath);
        if (session is null || !session.OpenDocs.ContainsKey(full)) return;
        try
        {
            await FlushPendingAsync(full).ConfigureAwait(false);
            if (text is not null) await SendChangeAsync(session, full, text).ConfigureAwait(false);
            await session.Transport.SendNotificationAsync("textDocument/didSave", new { textDocument = new { uri = PathToUri(full) } }).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    public async Task CloseDocumentAsync(string filePath)
    {
        var session = SessionFor(filePath);
        string full = Path.GetFullPath(filePath);
        _pendingText.TryRemove(full, out _);
        if (_debounce.TryRemove(full, out var cts))
        {
            try { cts.Cancel(); cts.Dispose(); } catch { }
        }

        if (session is null || !session.OpenDocs.TryRemove(full, out _)) return;
        session.LastSynced.TryRemove(full, out _);
        try
        {
            await session.Transport.SendNotificationAsync("textDocument/didClose", new { textDocument = new { uri = PathToUri(full) } }).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    // ================================ Requests ===============================================

    private async Task<JsonElement?> RequestAsync(string filePath, string method, object parameters, CancellationToken ct)
    {
        if (!Enabled) return null;
        var session = SessionFor(filePath);
        if (session is null) return null;
        long asked = 0;
        try
        {
            await FlushPendingAsync(filePath).ConfigureAwait(false);
            asked = System.Diagnostics.Stopwatch.GetTimestamp();          // codex677 #11: from the asking, not the sending of the text before
            var result = await session.Transport.SendRequestAsync(method, parameters, RequestTimeout, ct).ConfigureAwait(false);
            Interlocked.Exchange(ref session.Missed, 0);
            return result.ValueKind == JsonValueKind.Undefined || result.ValueKind == JsonValueKind.Null ? null : result;
        }
        // S6.77 (Q3 A #7): no answer for a while (given up by Leaf or by the request's own limit), this often in a row: the server is ended
        // (as one that ended by itself: the next file opened starts it again, at most MostCrashes times).
        // codex677 #11, copilot677 #1, #3: only when the server sent nothing at all since it was asked; a server that is working
        // (it answers or reports something, also too late for this request) is not counted, however often it was given up on
        catch (OperationCanceledException) when (asked != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(asked) >= NoAnswer)
        {
            if (session.Transport.LastHeard >= asked) Interlocked.Exchange(ref session.Missed, 0);
            else if (Interlocked.Increment(ref session.Missed) >= MostMissed) EndUnanswering(session);
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static object PositionParams(string filePath, int line0, int col0) => new
    {
        textDocument = new { uri = PathToUri(filePath) },
        position = new { line = line0, character = col0 }
    };

    public async Task<LspHover?> HoverAsync(string filePath, int line0, int col0, CancellationToken ct = default)
    {
        var res = await RequestAsync(filePath, "textDocument/hover", PositionParams(filePath, line0, col0), ct).ConfigureAwait(false);
        if (res is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty("contents", out var contents)) return null;
        string text = FlattenContents(contents).Trim();
        return text.Length == 0 ? null : new LspHover(text);
    }

    public static string FlattenContents(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? string.Empty,
        JsonValueKind.Object when el.TryGetProperty("value", out var v) =>
            el.TryGetProperty("language", out var lang) && lang.ValueKind == JsonValueKind.String
                ? $"```{lang.GetString()}\n{v.GetString()}\n```"
                : v.GetString() ?? string.Empty,
        JsonValueKind.Array => string.Join("\n\n", el.EnumerateArray().Select(FlattenContents).Where(s => s.Length > 0)),
        _ => string.Empty
    };

    public async Task<IReadOnlyList<LspCompletionItem>> CompletionAsync(string filePath, int line0, int col0, CancellationToken ct = default)
    {
        var res = await RequestAsync(filePath, "textDocument/completion", PositionParams(filePath, line0, col0), ct).ConfigureAwait(false);
        if (res is null) return Array.Empty<LspCompletionItem>();
        var el = res.Value;
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty("items", out var items)) el = items;
        if (el.ValueKind != JsonValueKind.Array) return Array.Empty<LspCompletionItem>();

        var list = new List<(string Sort, LspCompletionItem Item)>();
        foreach (var it in el.EnumerateArray())
        {
            string label = it.TryGetProperty("label", out var l) ? l.GetString() ?? string.Empty : string.Empty;
            if (label.Length == 0) continue;
            string insert = it.TryGetProperty("insertText", out var ins) && ins.ValueKind == JsonValueKind.String ? ins.GetString() ?? label
                : it.TryGetProperty("textEdit", out var te) && te.ValueKind == JsonValueKind.Object && te.TryGetProperty("newText", out var nt) ? nt.GetString() ?? label
                : label;
            string sort = it.TryGetProperty("sortText", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString() ?? label : label;
            string doc = it.TryGetProperty("documentation", out var d) ? FlattenContents(d) : string.Empty;
            list.Add((sort, new LspCompletionItem(
                label.Trim(),
                it.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.Number ? k.GetInt32() : 0,
                it.TryGetProperty("detail", out var det) ? det.GetString() ?? string.Empty : string.Empty,
                insert,
                doc)));
            if (list.Count >= 400) break;
        }

        return list.OrderBy(x => x.Sort, StringComparer.Ordinal).Select(x => x.Item).Take(200).ToList();
    }

    public async Task<IReadOnlyList<LspLocation>> DefinitionAsync(string filePath, int line0, int col0, CancellationToken ct = default)
    {
        var res = await RequestAsync(filePath, "textDocument/definition", PositionParams(filePath, line0, col0), ct).ConfigureAwait(false);
        return ParseLocations(res);
    }

    public async Task<IReadOnlyList<LspLocation>> ReferencesAsync(string filePath, int line0, int col0, CancellationToken ct = default)
    {
        var res = await RequestAsync(filePath, "textDocument/references", new
        {
            textDocument = new { uri = PathToUri(filePath) },
            position = new { line = line0, character = col0 },
            context = new { includeDeclaration = true }
        }, ct).ConfigureAwait(false);
        return ParseLocations(res);
    }

    public static IReadOnlyList<LspLocation> ParseLocations(JsonElement? result)
    {
        var list = new List<LspLocation>();
        if (result is null) return list;
        var el = result.Value;
        IEnumerable<JsonElement> items = el.ValueKind == JsonValueKind.Array ? el.EnumerateArray() : new[] { el };
        foreach (var it in items)
        {
            if (it.ValueKind != JsonValueKind.Object) continue;
            string? uri = it.TryGetProperty("uri", out var u) ? u.GetString()
                : it.TryGetProperty("targetUri", out var tu) ? tu.GetString() : null;
            JsonElement range = default;
            bool hasRange = it.TryGetProperty("range", out range) ||
                            it.TryGetProperty("targetSelectionRange", out range) ||
                            it.TryGetProperty("targetRange", out range);
            if (uri is null || !hasRange) continue;
            var s = range.GetProperty("start");
            var e = range.GetProperty("end");
            list.Add(new LspLocation(UriToPath(uri),
                s.GetProperty("line").GetInt32(), s.GetProperty("character").GetInt32(),
                e.GetProperty("line").GetInt32(), e.GetProperty("character").GetInt32()));
        }

        return list;
    }
}
