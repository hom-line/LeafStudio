using System.Text;

namespace LeafStem.Engine.Companion;

/// <summary>One program of the AI task manager: all its processes together. <see cref="Count"/> 0: not running.
/// <see cref="Cpu"/>: part of the whole computer, 0 to 100; null at the first look. <see cref="Unreadable"/>: Windows did not let
/// one of its processes be asked.</summary>
public sealed record AiProgramFacts(string Id, string Name, bool Cli, bool Mine, string Exe, int Count, double? Cpu, long? Memory, DateTimeOffset? Started,
    bool Unreadable, IReadOnlyList<string> PairNames)
{
    public bool Running => Count > 0;
}

/// <summary>One look at the computer. <see cref="OwnerOf"/>: the program (its id) that started the process with this id, or null.</summary>
public sealed record AiProgramLook(IReadOnlyList<AiProgramFacts> Programs, Func<int, string?> OwnerOf);

/// <summary>S6.82c (spec 2, 3): which processes are AI programs, an application and a command-line one of the same name apart. What
/// is not sure is left out, never guessed. Not for two threads at once.</summary>
public sealed class AiProcessList(AiProcessSource source, int me, Func<string, bool> exists, TimeProvider? clock = null)
{
    public const string LeafModel = "leaf-model";

    private sealed record Cli(string Id, string Name, string[] Processes, string[] Packages, string[] Commands, string[] PairNames);

    private static readonly Cli[] Clis =
    [
        new("claude-code", "Claude Code CLI", ["claude"], ["@anthropic-ai/claude-code"], ["claude"], ["Claude Code"]),
        new("codex-cli", "Codex CLI", ["codex"], ["@openai/codex"], ["codex"], ["Codex", "Codex CLI"]),
        new("copilot-cli", "Copilot CLI", ["copilot"], ["@github/copilot"], ["copilot"], ["Copilot CLI"]),
        new("gemini-cli", "Gemini CLI", ["gemini"], ["@google/gemini-cli"], ["gemini"], ["Gemini CLI", "Gemini"]),
        new("antigravity-cli", "Antigravity CLI", ["agy"], [], ["agy"], ["Antigravity CLI", "agy"]),
        new("cursor-agent", "Cursor CLI", ["cursor-agent"], [], ["cursor-agent"], ["Cursor CLI"]),
        new("opencode", "opencode CLI", ["opencode"], ["opencode-ai"], ["opencode"], ["opencode"]),
        new("aider", "aider CLI", ["aider"], [], ["aider"], ["aider"]),
    ];

    /// <summary>The names the applications give when they connect (S6.82b's 登記 writes them).</summary>
    private static readonly Dictionary<string, string[]> AppPairNames = new() { ["google-antigravity"] = ["Antigravity", "Google Antigravity"] };

    // where a command-line program is put, and never an application
    private static readonly string[] CliPlaces = [@"\claude-code", @"\.local\bin\", @"\node_modules\", @"\npm\", @"\winget\", @"\.codex\", @"\.bun\", @"\scoop\", @"\chocolatey\", @"\extensions\"];
    private static readonly string[] AppPlaces = [@"\windowsapps\", @"\anthropicclaude\"];
    private static readonly HashSet<string> Runners = new(StringComparer.OrdinalIgnoreCase) { "node", "bun", "deno" };

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<(int Id, DateTimeOffset Started), TimeSpan> _cpu = [];
    private readonly Dictionary<(int Id, DateTimeOffset Started), string?> _scripts = [];          // which program a node.exe is; never its command line
    private readonly Dictionary<string, AiProgramFacts> _seen = [];          // running once in this session: stays, as 已離線
    private DateTimeOffset? _last;

    /// <summary>The command-line programs that can be started from these folders (PATH). Only looks whether the files are there.</summary>
    public IReadOnlyDictionary<string, string> Installed(IEnumerable<string> path)
    {
        var found = new Dictionary<string, string>();
        // Windows' folder of "execution aliases": names of Store applications, not command-line programs
        var folders = path.Where(p => Path.IsPathFullyQualified(p) && !p.TrimEnd('\\').EndsWith(@"\Microsoft\WindowsApps", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var c in Clis)
            if (folders.SelectMany(f => c.Commands.SelectMany(n => new[] { ".exe", ".cmd" }.Select(x => Path.Combine(f, n + x)))).FirstOrDefault(exists) is { } file)
                found[c.Id] = file;
        return found;
    }

    /// <summary><paramref name="apps"/>: the applications found on this computer (and the person's own); <paramref name="clis"/>: from
    /// <see cref="Installed"/>. A program that runs is listed even when it is in neither.</summary>
    public AiProgramLook Look(IReadOnlyList<AiApp> apps, IReadOnlyDictionary<string, string> clis)
    {
        var now = _clock.GetUtcNow();
        double? elapsed = _last is { } l && now > l ? (now - l).TotalSeconds * Environment.ProcessorCount : null;
        _last = now;
        var tree = source.Tree();
        var windows = source.WithWindow();
        var pins = apps.Where(a => a.Pinned).ToList();
        var groups = new Dictionary<string, List<(ProcNode Node, ProcFacts? Facts)>>();
        var owner = new Dictionary<int, (string Id, DateTimeOffset? Started)>();
        var parents = new Dictionary<int, int>();
        foreach (var n in tree) parents[n.Id] = n.Parent;
        var used = new HashSet<(int, DateTimeOffset)>();
        foreach (var n in tree)
        {
            if (n.Id == me || !Candidate(n.Name, pins)) continue;
            var f = source.Facts(n.Id);
            if (Which(n, f, windows, pins, parents) is not { } id) continue;
            if (!groups.TryGetValue(id, out var list)) groups[id] = list = [];
            list.Add((n, f));
            owner[n.Id] = (id, f?.Started);
        }
        var result = new List<AiProgramFacts>();
        foreach (var (id, list) in groups)
        {
            double? cpu = null;
            foreach (var (n, f) in list)
            {
                if (f is null) continue;
                var key = (n.Id, f.Started);
                used.Add(key);
                if (elapsed is { } e && _cpu.TryGetValue(key, out var before)) cpu = (cpu ?? 0) + Math.Max(0, (f.Cpu - before).TotalSeconds / e * 100);
                _cpu[key] = f.Cpu;
            }
            var read = list.Where(p => p.Facts is not null).Select(p => p.Facts!).ToList();
            var facts = Named(id, apps, clis) with
            {
                Count = list.Count, Cpu = cpu is { } c ? Math.Min(100, c) : null, Memory = read.Any(f => f.Memory is not null) ? read.Sum(f => f.Memory ?? 0) : null,
                Started = read.Count > 0 ? read.Min(f => f.Started) : null, Unreadable = read.Count < list.Count,
            };
            if (facts.Exe.Length == 0 && read.FirstOrDefault(f => f.Exe.Length > 0) is { } r) facts = facts with { Exe = r.Exe };
            result.Add(facts);
            _seen[id] = facts with { Count = 0, Cpu = null, Memory = null, Started = null, Unreadable = false };
        }
        foreach (var key in _cpu.Keys.Where(k => !used.Contains(k)).ToList()) _cpu.Remove(key);
        foreach (var key in _scripts.Keys.Where(k => !parents.ContainsKey(k.Id)).ToList()) _scripts.Remove(key);
        // what is on this computer but does not run
        foreach (string id in apps.Select(a => a.Id).Concat(clis.Keys).Append(LeafModel))
            if (!groups.ContainsKey(id) && result.All(r => r.Id != id)) result.Add(Named(id, apps, clis));
        foreach (var (id, was) in _seen)
            if (result.All(r => r.Id != id) && (!was.Mine || pins.Any(p => p.Id == id))) result.Add(was);
        return new(result, pid => Owner(pid, parents, owner));
    }

    private static bool Candidate(string name, List<AiApp> pins) =>
        Runners.Contains(name) || Is(name, "llama-server") || Clis.Any(c => c.Processes.Any(p => Is(p, name))) || AiAppFinder.AppOf(name) is not null
        || pins.Any(p => Is(Path.GetFileNameWithoutExtension(p.Exe), name));

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private string? Which(ProcNode n, ProcFacts? f, IReadOnlySet<int> windows, List<AiApp> pins, Dictionary<int, int> parents)
    {
        if (f is { Exe.Length: > 0 } && pins.FirstOrDefault(p => Is(p.Exe, f.Exe)) is { } pin) return pin.Id;
        if (Is(n.Name, "llama-server"))
        {
            // Leaf Studio's own model: only one it started itself
            for (int at = n.Parent, i = 0; i < 8 && at > 0; i++, at = parents.GetValueOrDefault(at))
                if (at == me) return LeafModel;
            return null;
        }
        if (Runners.Contains(n.Name))
        {
            if (f is null) return null;
            var key = (n.Id, f.Started);
            if (!_scripts.TryGetValue(key, out string? id)) _scripts[key] = id = Package(source.Script(n.Id));
            return id;
        }
        string? app = AiAppFinder.AppOf(n.Name);
        string? cli = Clis.FirstOrDefault(c => c.Processes.Any(p => Is(p, n.Name)))?.Id;
        if (app is null || cli is null) return app ?? cli;
        // the same name for both: by its folder, then by its window; not sure: left out
        string exe = f?.Exe ?? "";
        if (CliPlaces.Any(p => exe.Contains(p, StringComparison.OrdinalIgnoreCase))) return cli;
        if (AppPlaces.Any(p => exe.Contains(p, StringComparison.OrdinalIgnoreCase)) || windows.Contains(n.Id)) return app;
        if (exe.Length == 0) return null;
        return exists(Path.Combine(Path.GetDirectoryName(exe) ?? "", "resources", "app.asar")) ? app : cli;
    }

    /// <summary>The first argument after the program that is not an option.</summary>
    public static string? ScriptIn(string command)
    {
        int at = 0;
        bool first = true;
        while (at < command.Length)
        {
            while (at < command.Length && char.IsWhiteSpace(command[at])) at++;
            if (at >= command.Length) return null;
            var word = new StringBuilder();
            bool quoted = false;
            for (; at < command.Length && (quoted || !char.IsWhiteSpace(command[at])); at++)
                if (command[at] == '"') quoted = !quoted;
                else word.Append(command[at]);
            if (first) first = false;
            else if (word.Length > 0 && word[0] != '-') return word.ToString();
        }
        return null;
    }

    private static string? Package(string? script)
    {
        if (script is null) return null;
        string s = script.Replace('\\', '/');
        return Clis.FirstOrDefault(c => c.Packages.Any(p => s.Contains("node_modules/" + p + "/", StringComparison.OrdinalIgnoreCase)))?.Id;
    }

    private AiProgramFacts Named(string id, IReadOnlyList<AiApp> apps, IReadOnlyDictionary<string, string> clis)
    {
        if (Clis.FirstOrDefault(c => c.Id == id) is { } cli) return new(id, cli.Name, true, false, clis.GetValueOrDefault(id, ""), 0, null, null, null, false, cli.PairNames);
        if (apps.FirstOrDefault(a => a.Id == id) is { } app) return new(id, app.Name, false, app.Pinned, app.Exe, 0, null, null, null, false, AppPairNames.GetValueOrDefault(id, [app.Name]));
        string name = id == LeafModel ? "Leaf Studio" : AiAppFinder.NameOf(id);
        return new(id, name, false, false, "", 0, null, null, null, false, id == LeafModel ? [] : AppPairNames.GetValueOrDefault(id, [name]));
    }

    /// <summary>From the process up to the program that started it. A parent that began later is another process that got the old
    /// one's number: not followed.</summary>
    private string? Owner(int pid, Dictionary<int, int> parents, Dictionary<int, (string Id, DateTimeOffset? Started)> owner)
    {
        if (source.Facts(pid) is not { } child) return null;
        for (int at = parents.GetValueOrDefault(pid), i = 0; at > 0 && i < 12; i++, at = parents.GetValueOrDefault(at))
            if (owner.TryGetValue(at, out var o)) return o.Started is { } s && s <= child.Started ? o.Id : null;
        return null;
    }
}
