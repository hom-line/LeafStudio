using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LeafStem.Core.Security;
using Microsoft.Win32;

namespace LeafStem.Engine.Companion;

// S6.82 (K3 A): from Leaf Stem v5.4.0 CompanionAppDiscoveryEngine and LocalAiAppDiscoveryService's pins. Only what is on this
// computer: the open windows, the usual install folders, the Start menu's shortcuts and the "installed programs" list of the
// registry (read only). Nothing goes on the network and nothing is started. Differences from Stem: a pinned program's ID is the
// same in every run (Stem used string.GetHashCode, which changes per process); Leaf Studio itself is never listed.

public enum AiAppKind
{
    Assistant,
    Editor,
    LocalModel,
    Mine,
}

/// <summary>A program that can be docked beside. <see cref="Window"/>: its main window when it runs (0 when it does not).</summary>
public sealed record AiApp(string Id, string Name, string Exe, string Process, bool Running, nint Window, AiAppKind Kind, bool Pinned, string Title = "");

/// <summary>An open top-level window of another program.</summary>
public sealed record OpenWindow(nint Window, int ProcessId, string Process, string Title, string Exe);

/// <summary>One the person added themself.</summary>
public sealed class PinnedApp
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Exe { get; set; } = "";
    public AiAppKind Kind { get; set; } = AiAppKind.Mine;
}

/// <summary>Where to look: replaced in the tests (S6.82 6.5).</summary>
public sealed record AiAppPlaces(
    Func<IReadOnlyList<OpenWindow>> Windows,
    IReadOnlyList<string> Roots,
    Func<IReadOnlyDictionary<string, string>> Installed,
    Func<IReadOnlyList<(string Name, string Exe)>> Shortcuts)
{
    // This computer's places are made by Leaf Studio's shell (it knows the system folders; LeafStem code does not, RuleTests).
}

public sealed class AiAppFinder(string pinsFile, AiAppPlaces places)
{
    public const int MostPins = 50;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly AiAppPlaces _places = places;
    private readonly object _gate = new();

    private sealed record Known(string Id, string Name, AiAppKind Kind, string[] Processes, string[] Words, string[] Paths);

    private static readonly Known[] Specs =
    [
        new("google-antigravity", "Google Antigravity", AiAppKind.Assistant, ["antigravity"], ["antigravity"], [@"Programs\Antigravity\Antigravity.exe", @"Antigravity\Antigravity.exe"]),
        new("cursor-ide", "Cursor", AiAppKind.Editor, ["cursor"], ["cursor"], [@"Programs\cursor\Cursor.exe", @"Programs\Cursor\Cursor.exe", @"Cursor\Cursor.exe"]),
        new("claude-desktop", "Claude", AiAppKind.Assistant, ["claude"], ["claude"], [@"AnthropicClaude\claude.exe", @"Programs\Claude\Claude.exe"]),
        new("chatgpt-desktop", "ChatGPT", AiAppKind.Assistant, ["chatgpt"], ["chatgpt"], [@"Programs\ChatGPT\ChatGPT.exe"]),
        new("vscode", "VS Code", AiAppKind.Editor, ["code"], ["visual studio code"], [@"Programs\Microsoft VS Code\Code.exe", @"Microsoft VS Code\Code.exe"]),
        new("pycharm", "PyCharm", AiAppKind.Editor, ["pycharm64", "pycharm"], ["pycharm"], [@"JetBrains\PyCharm Community Edition\bin\pycharm64.exe", @"Programs\PyCharm\bin\pycharm64.exe"]),
        new("lm-studio", "LM Studio", AiAppKind.LocalModel, ["lm studio", "lm-studio"], ["lm studio"], [@"Programs\LM Studio\LM Studio.exe", @"LM Studio\LM Studio.exe"]),
        new("ollama-app", "Ollama", AiAppKind.LocalModel, ["ollama app", "ollama"], ["ollama"], [@"Programs\Ollama\ollama app.exe", @"Programs\Ollama\ollama.exe"]),
        new("windsurf", "Windsurf", AiAppKind.Editor, ["windsurf"], ["windsurf"], [@"Programs\Windsurf\Windsurf.exe", @"Windsurf\Windsurf.exe"]),
        new("zed", "Zed", AiAppKind.Editor, ["zed"], ["zed"], [@"Programs\Zed\Zed.exe", @"Zed\Zed.exe"]),
        // S6.82c: applications whose command-line programs have the same name (AiProcessList tells them apart)
        new("codex-desktop", "Codex", AiAppKind.Assistant, ["codex"], [], []),
        new("ms-copilot", "Microsoft Copilot", AiAppKind.Assistant, ["copilot"], ["microsoft copilot"], []),
        new("github-copilot", "GitHub Copilot", AiAppKind.Assistant, ["github copilot"], ["github copilot"], [@"Programs\GitHub Copilot\GitHub Copilot.exe"]),
    ];

    /// <summary>S6.82c: the application a process of this name may belong to, or null.</summary>
    internal static string? AppOf(string process) => Specs.FirstOrDefault(s => s.Processes.Any(p => string.Equals(p, process, StringComparison.OrdinalIgnoreCase)))?.Id;

    internal static string NameOf(string id) => Specs.FirstOrDefault(s => s.Id == id)?.Name ?? id;

    private static readonly HashSet<string> SystemHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "TextInputHost", "StartMenuExperienceHost", "SearchHost", "SearchApp", "ShellExperienceHost", "ShellHost", "LockApp", "SystemSettings",
        "NVIDIA Overlay", "NvidiaShare", "NVDisplay.Container", "Widgets", "ScreenClippingHost", "PickerHost", "CredentialUIBroker",
        "RuntimeBroker", "explorer", "dwm", "Leaf Studio", "LeafStem.UI",
    };

    /// <summary>Windows' own helper windows, and Leaf Studio: never something to dock beside.</summary>
    public static bool IsSystemHost(string? process, string? title)
    {
        if (string.IsNullOrWhiteSpace(process)) return true;
        if (SystemHosts.Contains(process.Trim())) return true;
        if (string.Equals(process, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrWhiteSpace(title) || title is "Settings" or "設定")) return true;
        return title is { } t && (t.Contains("Windows Input Experience", StringComparison.OrdinalIgnoreCase) || t.Equals("Program Manager", StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<PinnedApp> Pins()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(pinsFile)) return [];
                return (JsonSerializer.Deserialize<List<PinnedApp>>(File.ReadAllText(pinsFile, Encoding.UTF8), Json) ?? [])
                    .Where(p => p.Exe.Length > 0 && Path.IsPathFullyQualified(p.Exe)).Take(MostPins).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
        }
    }

    /// <summary>Adds a program the person chose (its .exe); the same .exe again replaces it. Saved at once.</summary>
    public AiApp Pin(string exe, string? name = null)
    {
        string full = Path.GetFullPath(exe);
        if (!full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) throw new FileNotFoundException("not a program", full);
        string shown = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(full) : name.Trim();
        if (shown.Length > 80) shown = shown[..80];
        string id = "pinned-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(full.ToUpperInvariant())))[..12];
        lock (_gate)
        {
            var list = Pins().Where(p => !string.Equals(p.Exe, full, StringComparison.OrdinalIgnoreCase)).ToList();
            if (list.Count >= MostPins) throw new InvalidOperationException("too many");
            list.Add(new PinnedApp { Id = id, Name = shown, Exe = full });
            Save(list);
        }
        var w = _places.Windows().FirstOrDefault(o => Same(o, full));
        return new AiApp(id, shown, full, Path.GetFileNameWithoutExtension(full), w is not null, w?.Window ?? 0, AiAppKind.Mine, true, w?.Title ?? "");
    }

    public bool Unpin(string idOrExe)
    {
        lock (_gate)
        {
            var list = Pins().ToList();
            if (list.RemoveAll(p => string.Equals(p.Id, idOrExe, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Exe, idOrExe, StringComparison.OrdinalIgnoreCase)) == 0) return false;
            Save(list);
            return true;
        }
    }

    /// <summary>Through StemFiles (the program's own files): its folder must be there (the shell makes it).</summary>
    private void Save(List<PinnedApp> list) => StemFiles.Write(Path.GetDirectoryName(pinsFile)!, pinsFile, JsonSerializer.Serialize(list, Json));

    private static bool Same(OpenWindow w, string exe) =>
        string.Equals(w.Exe, exe, StringComparison.OrdinalIgnoreCase)
        || (w.Exe.Length == 0 && string.Equals(w.Process, Path.GetFileNameWithoutExtension(exe), StringComparison.OrdinalIgnoreCase));

    /// <summary>What is on this computer: running ones first, then the person's own, then by kind and name. Slow (it reads the disk
    /// and the registry): not on the window's thread.</summary>
    public IReadOnlyList<AiApp> Find()
    {
        var found = new List<AiApp>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var windows = _places.Windows();
        foreach (var pin in Pins())
        {
            var w = windows.FirstOrDefault(o => Same(o, pin.Exe));
            found.Add(new AiApp(pin.Id, pin.Name, pin.Exe, Path.GetFileNameWithoutExtension(pin.Exe), w is not null, w?.Window ?? 0, pin.Kind, true, w?.Title ?? ""));
            seen.Add(pin.Exe);
        }
        IReadOnlyDictionary<string, string>? installed = null;
        IReadOnlyList<(string Name, string Exe)>? shortcuts = null;
        foreach (var spec in Specs)
        {
            var running = windows.FirstOrDefault(o => spec.Processes.Any(p => string.Equals(o.Process, p, StringComparison.OrdinalIgnoreCase)));
            string? exe = running is not null && running.Exe.Length > 0 && File.Exists(running.Exe) ? running.Exe : null;
            exe ??= _places.Roots.SelectMany(r => spec.Paths.Select(p => Path.Combine(r, p))).FirstOrDefault(File.Exists);
            if (exe is null)
            {
                installed ??= _places.Installed();
                exe = installed.Where(kv => spec.Words.Any(w => kv.Key.Contains(w, StringComparison.OrdinalIgnoreCase)) && File.Exists(kv.Value)).Select(kv => kv.Value).FirstOrDefault();
            }
            if (exe is null)
            {
                shortcuts ??= _places.Shortcuts();
                exe = shortcuts.Where(s => spec.Words.Any(w => s.Name.Contains(w, StringComparison.OrdinalIgnoreCase)) && File.Exists(s.Exe)).Select(s => s.Exe).FirstOrDefault();
            }
            if (exe is null && running is null) continue;          // not on this computer
            string final = exe ?? running!.Exe;
            if (final.Length > 0 && !seen.Add(final)) continue;
            found.Add(new AiApp(spec.Id, spec.Name, final, final.Length > 0 ? Path.GetFileNameWithoutExtension(final) : spec.Processes[0],
                running is not null, running?.Window ?? 0, spec.Kind, false, running?.Title ?? ""));
        }
        return [.. found.OrderByDescending(a => a.Running).ThenByDescending(a => a.Pinned).ThenBy(a => (int)a.Kind).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The open windows of other programs (Windows' own helpers and Leaf Studio left out).</summary>
    public static IReadOnlyList<OpenWindow> OpenWindows()
    {
        var list = new List<OpenWindow>();
        int me = Environment.ProcessId;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == me || p.MainWindowHandle == 0 || string.IsNullOrWhiteSpace(p.MainWindowTitle) || IsSystemHost(p.ProcessName, p.MainWindowTitle)) continue;
                string exe = "";
                try { exe = p.MainModule?.FileName ?? ""; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
                list.Add(new OpenWindow(p.MainWindowHandle, p.Id, p.ProcessName, p.MainWindowTitle.Trim(), exe));
            }
            catch (InvalidOperationException) { }          // it ended meanwhile
            finally { p.Dispose(); }
        }
        return [.. list.OrderBy(w => w.Process, StringComparer.OrdinalIgnoreCase).ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The registry's list of installed programs: name → its .exe. Read only.</summary>
    [SupportedOSPlatform("windows")]
    public static IReadOnlyDictionary<string, string> InstalledPrograms()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        (RegistryKey Hive, string Path)[] places =
        [
            (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        ];
        foreach (var (hive, path) in places)
        {
            try
            {
                using var root = hive.OpenSubKey(path);
                if (root is null) continue;
                foreach (string name in root.GetSubKeyNames())
                {
                    using var app = root.OpenSubKey(name);
                    if (app?.GetValue("DisplayName") is not string shown || string.IsNullOrWhiteSpace(shown) || map.ContainsKey(shown)) continue;
                    if (ExeOf(app.GetValue("DisplayIcon") as string) is { } exe) map[shown] = exe;
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return map;
    }

    private static string? ExeOf(string? icon)
    {
        if (string.IsNullOrWhiteSpace(icon)) return null;
        string s = icon.Trim();
        int comma = s.LastIndexOf(',');
        if (comma > 0) s = s[..comma];
        s = s.Trim().Trim('"');
        return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Path.IsPathFullyQualified(s) && File.Exists(s) ? s : null;
    }

    /// <summary>The Start menu's shortcuts that point at a program (read as bytes: no COM, nothing started).</summary>
    [SupportedOSPlatform("windows")]
    public static IReadOnlyList<(string Name, string Exe)> StartMenu(IEnumerable<string> folders)
    {
        var found = new List<(string, string)>();
        foreach (string dir in folders)
        {
            if (dir.Length == 0 || !Directory.Exists(dir)) continue;
            try
            {
                foreach (string lnk in Directory.EnumerateFiles(dir, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }).Take(2000))
                    if (ShortcutTarget(lnk) is { } exe) found.Add((Path.GetFileNameWithoutExtension(lnk), exe));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return found;
    }

    private static string? ShortcutTarget(string lnk)
    {
        try
        {
            var info = new FileInfo(lnk);
            if (info.Length is < 64 or > 65536) return null;
            byte[] bytes = File.ReadAllBytes(lnk);
            return ExeIn(Encoding.Latin1.GetString(bytes)) ?? ExeIn(Encoding.Unicode.GetString(bytes));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string? ExeIn(string text)
    {
        int at = 0;
        while ((at = text.IndexOf(".exe", at, StringComparison.OrdinalIgnoreCase)) > 2)
        {
            int end = at + 4, start = at;
            while (start > 0 && text[start - 1] >= 0x20 && text[start - 1] is not ('"' or '<' or '>')) start--;
            string candidate = text[start..end].Trim();
            int drive = candidate.IndexOf(":\\", StringComparison.Ordinal);
            if (drive >= 1)
            {
                candidate = candidate[(drive - 1)..];
                if (candidate.Length >= 7 && char.IsAsciiLetter(candidate[0]) && File.Exists(candidate)) return candidate;
            }
            at = end;
        }
        return null;
    }
}
