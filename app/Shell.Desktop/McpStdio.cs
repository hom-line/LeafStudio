extern alias leafcore;

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.Desktop;

/// <summary>S6.82 (K4, K5 A): Leaf Studio.exe --mcp-stdio [--name "Claude"]. An AI program starts it and speaks MCP with it
/// (JSON-RPC, one message a line, on its standard input and output). Every tool call goes to the open Leaf Studio through the AI
/// programs' pipe; nothing is read here. The first time, the person pairs it in Leaf Studio's window; its key is kept here with
/// DPAPI (this Windows account only), one file per name. No window, no data folder opened, no network.</summary>
[SupportedOSPlatform("windows")]
internal static class McpStdio
{
    public const string Version = "2025-06-18";
    internal static readonly string[] Versions = ["2025-06-18", "2025-03-26", "2024-11-05"];

    public static int Run(string[] args)
    {
        int at = Array.IndexOf(args, "--name");
        string name = AiLinkContract.CleanName(at >= 0 && at + 1 < args.Length ? args[at + 1] : null) ?? "AI";
        string? kit = DataFolders.Kit();          // a test kit: its own pipe and keys, never the person's
        string folder = Path.Combine(UI.AiPrograms.AiPrograms.FolderFor(kit), "clients");
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        var server = new McpServer(name, new DpapiTokenStore(Path.Combine(folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant())))[..16] + ".json")),
            UI.AiPrograms.AiPrograms.PipeFor(kit));
        return server.Serve(input, output, CancellationToken.None).GetAwaiter().GetResult();
    }
}

/// <summary>The MCP side, apart from the console so that the tests can give it streams of their own.</summary>
[SupportedOSPlatform("windows")]
internal sealed class McpServer(string name, ITokenStore keys, string pipe)
{
    public static TimeSpan ConnectTime { get; set; } = TimeSpan.FromSeconds(2);
    public static TimeSpan BellTime { get; set; } = TimeSpan.FromSeconds(3);
    private AiLinkClient? _link;
    private bool _paired;
    private Task? _pairing;
    private string? _code, _outcome;

    public async Task<int> Serve(Stream input, Stream output, CancellationToken cancel)
    {
        using var reader = new StreamReader(input, new UTF8Encoding(false));
        using var writer = new StreamWriter(output, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        try
        {
            while (await reader.ReadLineAsync(cancel).ConfigureAwait(false) is { } line)
            {
                if (line.Length == 0) continue;
                if (line.Length > AiLinkContract.MaxLine)
                {
                    await writer.WriteLineAsync(Error(null, -32600, "too long")).ConfigureAwait(false);
                    continue;
                }
                JsonObject? m;
                try { m = JsonNode.Parse(line) as JsonObject; }
                catch (System.Text.Json.JsonException)
                {
                    await writer.WriteLineAsync(Error(null, -32700, "parse error")).ConfigureAwait(false);
                    continue;
                }
                // Codex review: what is not a request gets JSON-RPC's error, and the session goes on
                if (m is null)
                {
                    await writer.WriteLineAsync(Error(null, -32600, "not a request")).ConfigureAwait(false);
                    continue;
                }
                var id = m["id"]?.DeepClone();
                if (id is not null and not JsonValue || id is JsonValue idv && !idv.TryGetValue<string>(out _) && !idv.TryGetValue<double>(out _))
                {
                    await writer.WriteLineAsync(Error(null, -32600, "the id must be a string or a number")).ConfigureAwait(false);
                    continue;
                }
                if (Str(m["method"]) is not { } method)
                {
                    if (id is not null) await writer.WriteLineAsync(Error(id, -32600, "no method")).ConfigureAwait(false);
                    continue;
                }
                if (id is null) continue;          // a notification (notifications/initialized, cancelled): nothing to answer
                string answer;
                try { answer = await Answer(id, method, m, cancel).ConfigureAwait(false); }
                catch (Exception e) when (e is InvalidOperationException or FormatException) { answer = Error(id, -32602, "invalid params"); }
                await writer.WriteLineAsync(answer).ConfigureAwait(false);
            }
        }
        finally
        {
            if (_link is not null) await _link.DisposeAsync().ConfigureAwait(false);
        }
        return 0;
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private async Task<string> Answer(JsonNode id, string method, JsonObject m, CancellationToken cancel) =>
                method switch
                {
                    "initialize" => Result(id, new JsonObject
                    {
                        ["protocolVersion"] = Str((m["params"] as JsonObject)?["protocolVersion"]) is { } asked && McpStdio.Versions.Contains(asked) ? asked : McpStdio.Version,
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                        ["serverInfo"] = new JsonObject { ["name"] = "leaf-studio", ["version"] = typeof(McpServer).Assembly.GetName().Version?.ToString(3) ?? "0" },
                        ["instructions"] = "Leaf Studio gives access to what the person allowed this program: folders to read (leaf_scope) and Leaf projects (leaf_projects). "
                            + "In a project the person let you edit you may only propose: a draft, a change to a note or an artifact waits until the person decides; nothing is ever changed, deleted or moved by you. "
                            + "If its AI access is off and the person wants you to use it, call leaf_request_access: it only asks the person, who must press 允許 (Allow) in Leaf Studio's window.",
                    }),
                    "ping" => Result(id, []),
                    "tools/list" => Result(id, new JsonObject
                    {
                        ["tools"] = new JsonArray([.. AiLinkContract.Tools.Select(t => (JsonNode)new JsonObject
                        {
                            ["name"] = t.Name, ["description"] = t.Description, ["inputSchema"] = t.Schema.DeepClone(),
                            ["annotations"] = new JsonObject { ["readOnlyHint"] = !AiLinkContract.Proposes(t.Name), ["destructiveHint"] = false, ["openWorldHint"] = false },
                        })]),
                    }),
                    "tools/call" => await Call(id, m["params"] as JsonObject, cancel).ConfigureAwait(false),
                    _ => Error(id, -32601, "method not found: " + method),
                };

    private static string Result(JsonNode id, JsonObject result) => new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString();

    private static string Error(JsonNode? id, int code, string message) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }.ToJsonString();

    private static string Text(JsonNode id, string text, bool error) => Result(id, new JsonObject
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = error,
    });

    private async Task<string> Call(JsonNode id, JsonObject? p, CancellationToken cancel)
    {
        string tool = Str(p?["name"]) ?? "";
        if (!AiLinkContract.Tools.Any(t => t.Name == tool)) return Error(id, -32602, "unknown tool: " + tool);
        var args = p?["arguments"] as JsonObject ?? [];
        if (_pairing is { IsCompleted: false }) return Text(id, Waiting(), true);
        if (Interlocked.Exchange(ref _outcome, null) is { } outcome) return Text(id, outcome, true);          // said once; the next call asks again
        if (!_paired || _link is not { Connected: true })
        {
            string? why = await Link(tool == AiLinkContract.RequestTool, cancel).ConfigureAwait(false);
            if (why is not null) return Text(id, why, true);
        }
        try
        {
            var (text, error) = await _link!.Call(tool, (JsonObject)args.DeepClone(), cancel).ConfigureAwait(false);
            return Text(id, text, error);
        }
        catch (IOException)
        {
            _paired = false;
            return Text(id, "Leaf Studio closed the connection (closed, turned off, or this program's pairing was revoked).", true);
        }
    }

    private string Waiting() =>
        "Not paired yet. The person should check, in Leaf Studio's window, that the code is " + _code + ", choose what you may read and press 允許 (Allow). Then ask again.";

    /// <summary>Null when connected and paired; otherwise what to tell the AI program (and the person).</summary>
    private async Task<string?> Link(bool request, CancellationToken cancel)
    {
        if (_link is not null) await _link.DisposeAsync().ConfigureAwait(false);
        _link = await AiLinkClient.Connect(pipe, ConnectTime, cancel).ConfigureAwait(false);
        if (_link is null)
        {
            // S6.82c (G1 A): AI access is off; the bell says so, and only when the program was told to ask is the person asked
            return await AiBell.Ring(pipe, name, request, BellTime, cancel).ConfigureAwait(false) switch
            {
                AiBellAnswer.Waiting => "Leaf Studio is asking the person now whether to turn on AI access. Only the person can press 允許 (Allow) in its window. Tell them, wait, then call leaf_scope.",
                AiBellAnswer.Refused => "The person did not allow it. Do not ask again now; the person can turn it on in Leaf Studio's 設定 → AI 程式 (Settings → AI programs).",
                AiBellAnswer.Off when request => "Leaf Studio could not ask the person just now (it may be asking about another program). Try again in a minute.",
                AiBellAnswer.Off => "This is Leaf Studio. Its AI access is off, so nothing can be read. If the person wants you to use it, call leaf_request_access: the person is then asked in Leaf Studio's window.",
                _ => "Leaf Studio is not open, or its AI connection is off. Open Leaf Studio and turn on 設定 → AI 程式 (Settings → AI programs).",
            };
        }
        Guid? known = null;
        byte[]? key = null;
        try
        {
            if (keys.Load() is { } saved && Guid.TryParse((string?)saved["id"], out var g) && Convert.FromBase64String((string?)saved["key"] ?? "") is { Length: 32 } k)
                (known, key) = (g, k);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or IOException or SyncError) { }
        try
        {
            if (await _link.Hello(name, known, key, cancel).ConfigureAwait(false))
            {
                _paired = true;
                return null;
            }
        }
        catch (IOException e) { return "Leaf Studio refused the connection: " + e.Message; }
        // a new pairing: the connection waits for the person's answer; the AI program is told the code meanwhile
        _code = RandomNumberGenerator.GetInt32(0, 10000).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
        var link = _link;
        _pairing = Task.Run(async () =>
        {
            try
            {
                if (await link.Pair(name, _code, CancellationToken.None).ConfigureAwait(false) is { } made)
                {
                    try { keys.Save(new JsonObject { ["id"] = made.Id.ToString("D"), ["key"] = Convert.ToBase64String(made.Key) }); }
                    catch (Exception e) when (e is IOException or SyncError or CryptographicException or UnauthorizedAccessException)
                    {
                        _outcome = "Leaf Studio allowed this program, but its key could not be kept on this computer (" + e.GetType().Name
                            + "). Revoke it in Leaf Studio's AI 工作管理員 (AI task manager), then ask again.";
                        return;
                    }
                    _paired = true;
                }
                else _outcome = link.Refused switch
                {
                    "busy" => "Leaf Studio is asking the person about another program now. Ask again in a minute.",
                    "too_many" => "Leaf Studio has too many paired programs. The person should revoke one in Leaf Studio's AI 工作管理員 (AI task manager).",
                    _ => "The person did not allow this program in Leaf Studio (refused, or no answer within 2 minutes). Ask again to show a new code.",
                };
            }
            catch (Exception e) when (e is IOException or SyncError or CryptographicException or ObjectDisposedException)
            {
                _outcome = "The connection to Leaf Studio ended while it waited for the person. Ask again.";
            }
        }, CancellationToken.None);
        return Waiting();
    }
}
