using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.49 (W9 A): an MCP server on this computer: the program Leaf Studio starts (its standard input and output speak JSON-RPC).
/// The environment variables' values are kept apart (<see cref="ChatCommands.Env"/>, DPAPI), never here.</summary>
public sealed record McpServer(string Id, string Name, string Command, IReadOnlyList<string> Args, string Folder, IReadOnlyList<string> EnvNames,
    IReadOnlyList<string> OffTools);

/// <summary>S6.49 (spec 3.3-3.4): the settings of 命令和 MCP, in commands.json beside the conversations (not in the settings file, so a
/// backup never turns them on or carries a command): the switch (off), which first-use notes were read, the CLI's shell and folder, the
/// MCP servers. Environment values in mcp_env.bin (DPAPI, this Windows user).</summary>
public sealed class ChatCommands
{
    public const string FileName = "commands.json", EnvFile = "mcp_env.bin", Schema = "leaf.chat-commands/1";
    public const int MaxServers = 10, MaxArgs = 40, MaxEnv = 20, MaxText = 2000;

    public static readonly IReadOnlyList<string> Features = ["cli", "mcp"];
    public static readonly IReadOnlyList<string> Shells = ["powershell", "cmd"];

    public bool Allowed { get; set; }
    public HashSet<string> Explained { get; } = new(StringComparer.Ordinal);
    public string Shell { get; set; } = "powershell";
    public string Folder { get; set; } = "";
    public List<McpServer> Servers { get; } = [];

    public static string PathIn(string folder) => Path.Combine(folder, FileName);

    /// <summary>Read; anything odd is left out (never throws). No folder or no file: all off.</summary>
    public static ChatCommands Load(string? folder)
    {
        var c = new ChatCommands();
        if (folder is null) return c;
        try
        {
            string path = PathIn(folder);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 1 << 20) return c;
            byte[] bytes;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bytes = new byte[file.Length];
                file.ReadExactly(bytes);
            }
            if (JsonNode.Parse(bytes) is not JsonObject o || Str(o["schema"]) != Schema) return c;
            c.Allowed = o["allowed"] is JsonValue a && a.GetValueKind() == JsonValueKind.True;
            foreach (var e in Items(o["explained"])) if (Str(e) is { } f && Features.Contains(f)) c.Explained.Add(f);
            if (Str(o["shell"]) is { } sh && Shells.Contains(sh)) c.Shell = sh;
            if (Str(o["folder"]) is { Length: <= 260 } fo && CheckFolder(fo) is null) c.Folder = fo;
            foreach (var s in Items(o["servers"]).OfType<JsonObject>().Take(MaxServers))
                if (Str(s["id"]) is { Length: > 0 and <= 40 } id && Str(s["command"]) is { Length: > 0 and <= 260 } cmd && c.Servers.All(x => x.Id != id))
                    c.Servers.Add(new McpServer(id, Cut(Str(s["name"]) ?? cmd, 60), cmd,
                        [.. Items(s["args"]).Select(Str).OfType<string>().Take(MaxArgs).Select(x => Cut(x, MaxText))],
                        Str(s["folder"]) is { } sf && CheckFolder(sf) is null ? sf : "",
                        [.. Items(s["env"]).Select(Str).OfType<string>().Where(EnvNameOk).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxEnv)],
                        [.. Items(s["off"]).Select(Str).OfType<string>().Take(200).Select(x => Cut(x, 128))]));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException) { }
        return c;
    }

    public JsonObject ToJson() => new()
    {
        ["schema"] = Schema, ["allowed"] = Allowed,
        ["explained"] = new JsonArray([.. Features.Where(Explained.Contains).Select(f => (JsonNode)f)]),
        ["shell"] = Shell, ["folder"] = Folder,
        ["servers"] = new JsonArray([.. Servers.Take(MaxServers).Select(s => (JsonNode)new JsonObject
        {
            ["id"] = s.Id, ["name"] = s.Name, ["command"] = s.Command, ["args"] = new JsonArray([.. s.Args.Select(a => (JsonNode)a)]), ["folder"] = s.Folder,
            ["env"] = new JsonArray([.. s.EnvNames.Select(e => (JsonNode)e)]), ["off"] = new JsonArray([.. s.OffTools.Select(e => (JsonNode)e)]),
        })]),
    };

    public ChatCommands Copy()
    {
        var c = new ChatCommands { Allowed = Allowed, Shell = Shell, Folder = Folder };
        c.Explained.UnionWith(Explained);
        c.Servers.AddRange(Servers);
        return c;
    }

    public static bool Write(string? folder, string json)
    {
        if (folder is null) return false;
        try { Directory.CreateDirectory(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
        return ChatNetwork.WriteFile(PathIn(folder), json);
    }

    /// <summary>Why a working folder cannot be used (a text key), or null: a whole local path to a folder that is there (no network share).</summary>
    public static string? CheckFolder(string folder)
    {
        if (folder.Length == 0 || folder.Length > 260 || !Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)
            || folder.StartsWith("//", StringComparison.Ordinal) || folder.Length < 3 || !char.IsAsciiLetter(folder[0]) || folder[1] != ':') return "chat.cli.folder.bad";
        try
        {
            // agy649 #12: a drive letter of a network share is not "this computer" (and is never waited for)
            if (new DriveInfo(folder[..1]).DriveType is DriveType.Network or DriveType.NoRootDirectory or DriveType.Unknown) return "chat.cli.folder.bad";
            return Directory.Exists(folder) ? null : "chat.cli.folder.gone";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return "chat.cli.folder.bad"; }
    }

    public static bool EnvNameOk(string name) => name.Length is > 0 and <= 100 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && !char.IsAsciiDigit(name[0]);

    // ---------------------------------------------------------------- the environment values (DPAPI, this Windows user)

    private static readonly Lock EnvLock = new();

    private static DpapiTokenStore Store(string folder) => new(Path.Combine(folder, EnvFile));

    /// <summary>A server's environment values (name → value); empty when there are none or they cannot be read.</summary>
    public static Dictionary<string, string> Env(string? folder, string id)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (folder is null) return found;
        lock (EnvLock)
            try
            {
                if (Store(folder).Load()?[id] is JsonObject o)
                    foreach (var (k, v) in o) if (EnvNameOk(k) && Str(v) is { } value) found[k] = value;
            }
            catch (Exception e) when (e is SyncError or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { }
        return found;
    }

    /// <summary>Keeps (or, with null, forgets) a server's environment values. False when DPAPI cannot keep them.</summary>
    public static bool SetEnv(string? folder, string id, IReadOnlyDictionary<string, string>? values)
    {
        if (folder is null) return false;
        lock (EnvLock)
            try
            {
                var store = Store(folder);
                var all = store.Load() ?? new JsonObject();
                if (values is null || values.Count == 0) all.Remove(id);
                else all[id] = new JsonObject([.. values.Select(kv => new KeyValuePair<string, JsonNode?>(kv.Key, kv.Value))]);
                if (all.Count == 0) store.Delete(); else store.Save(all);
                return true;
            }
            catch (Exception e) when (e is SyncError or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { return false; }
    }

    private static IEnumerable<JsonNode?> Items(JsonNode? n) => n is JsonArray a ? a : [];

    private static string? Str(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? (string?)v : null;

    private static string Cut(string s, int max) => s.Length > max ? s[..max] : s;
}

/// <summary>S6.49 (spec 3.3): one command: the shell ("powershell" or "cmd"), what to run, the working folder.</summary>
public sealed record CommandRequest(string Shell, string Command, string Folder);

/// <summary>How a command ended: its exit code (null: it did not end by itself), why it was stopped (a text key or ""), its output.</summary>
public sealed record CommandResult(int? ExitCode, string Stopped, string Output);

/// <summary>S6.LH7: a command the model wrote: its time (X8 A; null: <see cref="ProcessCommandRunner.Time"/>) and whether the environment's
/// key-like variables are left out (X10 A).</summary>
public sealed record CommandLimits(TimeSpan? Time, bool Clean);

/// <summary>S6.49: what runs a command (Leaf Studio: <see cref="ProcessCommandRunner"/>; tests: their own, nothing is run).</summary>
public interface ICommandRunner
{
    /// <param name="output">Each piece of output as it comes (any thread).</param>
    Task<CommandResult> Run(CommandRequest request, Action<string> output, CancellationToken cancel);

    /// <summary>S6.LH7: with its limits (a runner that has none runs it as above).</summary>
    Task<CommandResult> Run(CommandRequest request, CommandLimits limits, Action<string> output, CancellationToken cancel) => Run(request, output, cancel);
}

/// <summary>S6.49 (spec 3.3): runs a command with this Windows user's rights (never raised): Windows' own powershell.exe or cmd.exe by their
/// whole path, no input, at most <see cref="Time"/> and <see cref="MaxOutput"/>; stopping ends everything it started.</summary>
public sealed class ProcessCommandRunner : ICommandRunner
{
    public static TimeSpan Time { get; internal set; } = TimeSpan.FromMinutes(10);
    public const int MaxOutput = 1 << 20;

    public Task<CommandResult> Run(CommandRequest request, Action<string> output, CancellationToken cancel) => Run(request, new CommandLimits(null, false), output, cancel);

    public async Task<CommandResult> Run(CommandRequest request, CommandLimits limits, Action<string> output, CancellationToken cancel)
    {
        if (!OperatingSystem.IsWindows()) return new CommandResult(null, "chat.cli.windows", "");
        if (ChatCommands.CheckFolder(request.Folder) is { } bad) return new CommandResult(null, bad, "");
        string system = Environment.SystemDirectory;
        ProcessStartInfo info;
        if (request.Shell == "cmd")
        {
            info = new ProcessStartInfo(Path.Combine(system, "cmd.exe")) { Arguments = "/d /s /c \"chcp 65001 >nul & " + request.Command + "\"" };
        }
        else
        {
            string script = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; $ProgressPreference = 'SilentlyContinue'; " + request.Command;
            info = new ProcessStartInfo(Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe"));
            foreach (string a in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) }) info.ArgumentList.Add(a);
        }
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        // S6.LH7 (X10 A): what looks like a key is not given to it
        if (limits.Clean)
            foreach (string name in info.Environment.Keys.Where(ChatShellPolicy.SecretName).ToList()) info.Environment.Remove(name);
        info.WorkingDirectory = request.Folder;
        info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = true;
        info.StandardOutputEncoding = info.StandardErrorEncoding = new UTF8Encoding(false);
        var all = new StringBuilder();
        string stopped = "";
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(limits.Time ?? Time);
        // agy649 #4: 停止 (or the switch off) before it started: nothing starts
        if (cancel.IsCancellationRequested) return new CommandResult(null, "chat.cli.stopped", "");
        // S6.77 (Q1 A #4): started held still and in its job before it runs (agy649 #3: what it starts ends with Leaf Studio,
        // however Leaf Studio ends); 停止 and the switch off end the whole job
        HeldProgram held;
        try { held = HeldStart.Run(info); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return new CommandResult(null, "chat.cli.failed", e.Message); }
        catch (AlgoException e) { return new CommandResult(null, "chat.cli.failed", e.Code); }
        using var _ = held;
        var process = held.Process;
        Keep(held.Job);
        held.StandardInput!.Close();
        // agy649 #13: read in pieces (a line without an end cannot grow without limit); at the limit it is stopped
        async Task Read(StreamReader reader)
        {
            var buffer = new char[4096];
            while (true)
            {
                int n;
                try { n = await reader.ReadAsync(buffer.AsMemory(), CancellationToken.None).ConfigureAwait(false); }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { return; }
                if (n == 0) return;
                bool over;
                lock (all)
                {
                    string piece = Cut(all, new string(buffer, 0, n), out over);
                    if (piece.Length > 0)
                    {
                        all.Append(piece);
                        output(piece);
                    }
                    if (over && stopped.Length == 0) stopped = "chat.cli.toolong";
                }
                if (over)
                {
                    try { time.Cancel(); } catch (ObjectDisposedException) { }
                    return;
                }
            }
        }
        var reading = Task.WhenAll(Read(held.StandardOutput!), Read(held.StandardError!));
        try { await process.WaitForExitAsync(time.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            held.EndAll();          // it and everything it started, also what its parent left behind
            lock (all) if (stopped.Length == 0) stopped = cancel.IsCancellationRequested ? "chat.cli.stopped" : "chat.cli.timeout";
            try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (TimeoutException) { }
        }
        // codex677 #8: what it started may still hold its output: 停止, the time limit or too much output then end the whole job too
        try { await reading.WaitAsync(TimeSpan.FromSeconds(5), time.Token).ConfigureAwait(false); }
        catch (TimeoutException) { }
        catch (OperationCanceledException)
        {
            held.EndAll();
            lock (all) if (stopped.Length == 0) stopped = cancel.IsCancellationRequested ? "chat.cli.stopped" : "chat.cli.timeout";
            try { await reading.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (TimeoutException) { }
        }
        lock (all) return new CommandResult(stopped.Length == 0 && process.HasExited ? process.ExitCode : null, stopped, all.ToString());
    }

    /// <summary>The job objects of the commands started (closed by Windows when Leaf Studio ends: what they started ends too).</summary>
    private static readonly List<WorkerJob> Jobs = [];

    private static void Keep(WorkerJob job)
    {
        lock (Jobs)
        {
            foreach (var idle in Jobs.Where(j => j.Idle).ToList())
            {
                Jobs.Remove(idle);
                idle.Dispose();
            }
            Jobs.Add(job);
        }
    }

    /// <summary>S6.77 (Q1 A #4): the switch off: what the commands left running (a program a command started and did not wait for) ends.</summary>
    public static int EndAll() => End(TakeAll());

    /// <summary>codex677 #9: the jobs of the commands so far, taken at once (the switch off ends these, not a command started after it).</summary>
    internal static List<WorkerJob> TakeAll()
    {
        lock (Jobs)
        {
            List<WorkerJob> all = [.. Jobs];
            Jobs.Clear();
            return all;
        }
    }

    internal static int End(List<WorkerJob> all)
    {
        int ended = all.Count(j => !j.Idle);
        foreach (var job in all)
        {
            job.EndAll(2000);
            job.Dispose();
        }
        return ended;
    }

    /// <summary>For the tests: commands whose job still has something running.</summary>
    internal static int Left
    {
        get { lock (Jobs) return Jobs.Count(j => !j.Idle); }
    }

    /// <summary>The output piece by piece, at most <see cref="MaxOutput"/> (the tests read this without starting a program).</summary>
    internal static string Cut(StringBuilder all, string piece, out bool over)
    {
        int room = MaxOutput - all.Length;
        over = room <= 0 || piece.Length >= room;
        if (room <= 0) return "";
        return piece.Length > room ? piece[..room] : piece;
    }
}
