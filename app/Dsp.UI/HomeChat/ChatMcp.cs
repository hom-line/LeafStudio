using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.49 (W9 A): how messages go to an MCP server and back: one JSON message per line.</summary>
public interface IMcpTransport : IAsyncDisposable
{
    Task Send(string message, CancellationToken cancel);

    /// <summary>The next message; null when the server ended.</summary>
    Task<string?> Receive(CancellationToken cancel);

    /// <summary>What the server last wrote to its error output (for the message when it ends).</summary>
    string Errors => "";
}

/// <summary>A tool an MCP server gives: its name there, what it does, its arguments' schema.</summary>
public sealed record McpTool(string Name, string Description, JsonObject Schema);

public sealed class McpException(string key, string detail = "") : Exception(key + (detail.Length > 0 ? ": " + detail : ""))
{
    public string Key { get; } = key;
    public string Detail { get; } = detail;
}

/// <summary>S6.49 (W9 A): Leaf Studio's own MCP client (no package): initialize, tools/list, tools/call, notifications/cancelled. What a server
/// asks of Leaf Studio (sampling, roots, …) is refused. One request at a time.</summary>
public sealed class McpClient : IAsyncDisposable
{
    public const string Protocol = "2025-06-18";
    public const int MaxTools = 100, MaxMessage = 4 << 20, MaxResultChars = ChatToolCatalog.MaxResultChars;
    public static TimeSpan StartTime { get; internal set; } = TimeSpan.FromSeconds(30);
    public static TimeSpan CallTime { get; internal set; } = TimeSpan.FromMinutes(5);

    private readonly IMcpTransport _transport;
    private readonly SemaphoreSlim _one = new(1, 1);
    private long _next;

    public McpClient(IMcpTransport transport) => _transport = transport;

    public string ServerName { get; private set; } = "";

    public IReadOnlyList<McpTool> Tools { get; private set; } = [];

    /// <summary>initialize, notifications/initialized, then every tool (tools/list, page by page, at most <see cref="MaxTools"/>).</summary>
    public async Task Start(CancellationToken cancel)
    {
        var init = await Ask("initialize", new JsonObject
        {
            ["protocolVersion"] = Protocol, ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "LeafStudio", ["version"] = "6.49" },
        }, StartTime, cancel).ConfigureAwait(false);
        ServerName = init["serverInfo"]?["name"] is JsonValue n && n.GetValueKind() == JsonValueKind.String ? Cut((string)n!, 60) : "";
        if (init["capabilities"] is not JsonObject caps || caps["tools"] is null) throw new McpException("chat.mcp.notools");
        // agy649 #13: within the start time too
        using (var time = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        {
            time.CancelAfter(StartTime);
            try { await _transport.Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }.ToJsonString(), time.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new McpException("chat.mcp.timeout"); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { throw new McpException("chat.mcp.ended", e.Message); }
        }
        var tools = new List<McpTool>();
        string? cursor = null;
        for (int page = 0; page < 20 && tools.Count < MaxTools; page++)
        {
            var list = await Ask("tools/list", cursor is null ? new JsonObject() : new JsonObject { ["cursor"] = cursor }, StartTime, cancel).ConfigureAwait(false);
            foreach (var t in (list["tools"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (tools.Count >= MaxTools) break;
                if (t["name"] is not JsonValue nv || nv.GetValueKind() != JsonValueKind.String || (string)nv! is not { Length: > 0 and <= 128 } name || tools.Any(x => x.Name == name)) continue;
                string about = t["description"] is JsonValue dv && dv.GetValueKind() == JsonValueKind.String ? Cut((string)dv!, 1000) : "";
                var schema = t["inputSchema"] is JsonObject s && (string?)s["type"] == "object" ? (JsonObject)s.DeepClone() : new JsonObject { ["type"] = "object" };
                tools.Add(new McpTool(name, about, schema));
            }
            cursor = list["nextCursor"] is JsonValue cv && cv.GetValueKind() == JsonValueKind.String ? (string?)cv : null;
            if (cursor is null) break;
        }
        Tools = tools;
    }

    /// <summary>tools/call: the text of its result (at most <see cref="MaxResultChars"/>) and whether the tool said it failed.</summary>
    public async Task<(string Text, bool Failed)> Call(string tool, JsonObject arguments, CancellationToken cancel)
    {
        var result = await Ask("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments.DeepClone() }, CallTime, cancel).ConfigureAwait(false);
        var text = new StringBuilder();
        foreach (var part in (result["content"] as JsonArray ?? []).OfType<JsonObject>())
        {
            string kind = (string?)part["type"] ?? "";
            if (kind == "text" && part["text"] is JsonValue tv && tv.GetValueKind() == JsonValueKind.String) text.Append((string)tv!).Append('\n');
            else text.Append('[').Append(Cut(kind, 20)).Append("]\n");
            if (text.Length > MaxResultChars) break;
        }
        if (text.Length == 0 && result["structuredContent"] is JsonNode sc) text.Append(ChatToolResults.Write(sc));
        string s = text.ToString().TrimEnd('\n');
        return (s.Length > MaxResultChars ? ChatToolResults.Head(s, MaxResultChars) + "…" : s, result["isError"] is JsonValue e && e.GetValueKind() == JsonValueKind.True);
    }

    private async Task<JsonObject> Ask(string method, JsonObject parameters, TimeSpan limit, CancellationToken cancel)
    {
        await _one.WaitAsync(cancel).ConfigureAwait(false);
        long id = Interlocked.Increment(ref _next);
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(limit);
        try
        {
            await _transport.Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }.ToJsonString(), time.Token).ConfigureAwait(false);
            while (true)
            {
                string? line = await _transport.Receive(time.Token).ConfigureAwait(false) ?? throw new McpException("chat.mcp.ended", Cut(_transport.Errors, 300));
                if (line.Length > MaxMessage) throw new McpException("chat.mcp.bad", "too long");
                JsonObject message;
                try { message = JsonNode.Parse(line, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }) as JsonObject ?? throw new JsonException(); }
                catch (JsonException) { throw new McpException("chat.mcp.bad", "not JSON"); }
                // the server asks something of Leaf Studio: refused (nothing is given to a server)
                if (message["method"] is JsonValue && message["id"] is JsonNode askId)
                {
                    await _transport.Send(new JsonObject
                    {
                        ["jsonrpc"] = "2.0", ["id"] = askId.DeepClone(), ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Leaf Studio does not offer this" },
                    }.ToJsonString(), time.Token).ConfigureAwait(false);
                    continue;
                }
                if (message["method"] is JsonValue) continue;
                if (message["id"] is not JsonValue rid || !rid.TryGetValue(out long got) || got != id) continue;
                if (message["error"] is JsonObject err)
                    throw new McpException("chat.mcp.error", Cut(((string?)err["message"] ?? "") + " (" + err["code"]?.ToJsonString() + ")", 300));
                return message["result"] as JsonObject ?? throw new McpException("chat.mcp.bad", "no result");
            }
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new McpException("chat.mcp.timeout");
        }
        catch (OperationCanceledException)
        {
            // 停止: the server is told (it may stop the work)
            try
            {
                using var shortly = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _transport.Send(new JsonObject
                {
                    ["jsonrpc"] = "2.0", ["method"] = "notifications/cancelled", ["params"] = new JsonObject { ["requestId"] = id, ["reason"] = "the person pressed 停止" },
                }.ToJsonString(), shortly.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException) { }
            throw;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { throw new McpException("chat.mcp.ended", e.Message); }
        finally { _one.Release(); }
    }

    private static string Cut(string s, int max) => s.Length > max ? s[..max] : s;

    public ValueTask DisposeAsync() => _transport.DisposeAsync();
}

/// <summary>S6.49 (W9 A): a server started by Leaf Studio (only when 連線 is pressed), with this Windows user's rights; ended at 中斷 or when
/// Leaf Studio closes (with everything it started).</summary>
public sealed class StdioMcpTransport : IMcpTransport
{
    private readonly HeldProgram _held;
    private readonly StringBuilder _errors = new();
    private readonly System.Threading.Channels.Channel<string> _lines = System.Threading.Channels.Channel.CreateBounded<string>(64);
    private Task? _reading, _errorReading;
    private volatile bool _tooLong;

    private StdioMcpTransport(HeldProgram held)
    {
        _held = held;
    }

    /// <summary>The last 4,000 characters of what the server wrote to its errors.</summary>
    private async Task ReadErrors()
    {
        try
        {
            while (await _held.StandardError!.ReadLineAsync().ConfigureAwait(false) is { } line)
                lock (_errors)
                {
                    _errors.Append(line).Append('\n');
                    if (_errors.Length > 4000) _errors.Remove(0, _errors.Length - 4000);
                }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    public string Errors { get { lock (_errors) return _errors.ToString(); } }

    /// <summary>Starts the server's program; a name without a folder is looked up in PATH (.exe, then .cmd and .bat through cmd.exe).</summary>
    public static StdioMcpTransport Start(McpServer server, IReadOnlyDictionary<string, string> env)
    {
        if (!OperatingSystem.IsWindows()) throw new McpException("chat.cli.windows");
        string? program = Find(server.Command) ?? throw new McpException("chat.mcp.noprogram", server.Command);
        ProcessStartInfo info;
        if (program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || program.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
        {
            // agy649 #5: cmd.exe reads the line itself: every part in quotes, the whole in one more pair (/s takes it off); what cmd.exe
            // would still read inside quotes (a quote, %, a line break) is refused
            if (CmdArguments(program, server.Args) is not { } line) throw new McpException("chat.mcp.badarg");
            info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) { Arguments = line };
        }
        else
        {
            info = new ProcessStartInfo(program);
            foreach (string a in server.Args) info.ArgumentList.Add(a);
        }
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true;
        info.StandardInputEncoding = info.StandardOutputEncoding = info.StandardErrorEncoding = new UTF8Encoding(false);
        if (server.Folder.Length > 0) info.WorkingDirectory = server.Folder;
        foreach (var (k, v) in env) info.Environment[k] = v;
        // S6.77 (Q1 A #4): held still until it is in its job, so 中斷 and the switch off end all it started
        HeldProgram held;
        try { held = HeldStart.Run(info); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { throw new McpException("chat.mcp.noprogram", e.Message); }
        catch (AlgoException e) { throw new McpException("chat.mcp.noprogram", e.Code); }
        var t = new StdioMcpTransport(held);
        t._errorReading = t.ReadErrors();
        t._reading = t.ReadAll();
        return t;
    }

    /// <summary>The arguments of cmd.exe for a .cmd or .bat; null when one of them has what cmd.exe reads even inside quotes.</summary>
    internal static string? CmdArguments(string program, IEnumerable<string> args)
    {
        var parts = new List<string> { program };
        parts.AddRange(args);
        if (parts.Any(a => a.IndexOfAny(['"', '%', '\r', '\n', '\0']) >= 0)) return null;
        return "/d /s /c \"" + string.Join(' ', parts.Select(a => "\"" + a + "\"")) + "\"";
    }

    /// <summary>The program's whole path; null when it is not found.</summary>
    internal static string? Find(string command)
    {
        if (command.Length == 0 || command.StartsWith(@"\\", StringComparison.Ordinal) || command.StartsWith("//", StringComparison.Ordinal)) return null;
        if (Path.IsPathFullyQualified(command)) return File.Exists(command) ? command : null;
        if (command.Contains('\\') || command.Contains('/')) return null;
        string[] kinds = Path.HasExtension(command) ? [""] : [".exe", ".cmd", ".bat"];
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Path.IsPathFullyQualified(dir)) continue;
            foreach (string kind in kinds)
            {
                string path = Path.Combine(dir, command + kind);
                if (File.Exists(path)) return path;
            }
        }
        return null;
    }

    public async Task Send(string message, CancellationToken cancel)
    {
        await _held.StandardInput!.WriteAsync((message.Replace("\n", "", StringComparison.Ordinal) + "\n").AsMemory(), cancel).ConfigureAwait(false);
        await _held.StandardInput!.FlushAsync(cancel).ConfigureAwait(false);
    }

    /// <summary>agy649 #13: one reader for the whole connection (a call that times out or is stopped leaves it as it is); a line longer
    /// than the limit ends the connection.</summary>
    private async Task ReadAll()
    {
        var line = new StringBuilder();
        var buffer = new char[4096];
        try
        {
            while (true)
            {
                int n = await _held.StandardOutput!.ReadAsync(buffer.AsMemory(), CancellationToken.None).ConfigureAwait(false);
                if (n == 0) break;
                for (int i = 0; i < n; i++)
                {
                    char c = buffer[i];
                    if (c == '\n')
                    {
                        if (line.Length > 0) await _lines.Writer.WriteAsync(line.ToString().TrimEnd('\r')).ConfigureAwait(false);
                        line.Clear();
                        continue;
                    }
                    if (line.Length >= McpClient.MaxMessage)
                    {
                        _tooLong = true;
                        return;
                    }
                    line.Append(c);
                }
            }
            if (line.Length > 0) await _lines.Writer.WriteAsync(line.ToString().TrimEnd('\r')).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        finally { _lines.Writer.TryComplete(); }
    }

    public async Task<string?> Receive(CancellationToken cancel)
    {
        try { return await _lines.Reader.ReadAsync(cancel).ConfigureAwait(false); }
        catch (System.Threading.Channels.ChannelClosedException)
        {
            if (_tooLong) throw new McpException("chat.mcp.bad", "too long");
            return null;
        }
    }

    public ValueTask DisposeAsync()
    {
        _held.EndAll();          // the server and everything it started
        _held.Job.Dispose();
        _held.Dispose();
        return ValueTask.CompletedTask;
    }
}
