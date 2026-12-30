using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using LeafStem.Core.Security;
using LeafStem.Engine.CodeIntel;
using LeafStem.Engine.History;
using LeafStem.Engine.Processes;
using LeafStem.Orchestrator.Workspace;
using LeafStem.UI.Workbench;

namespace LeafStem.Tests;

/// <summary>ST1, ST6, ST9, ST10: rules about the source itself.</summary>
internal static partial class RuleTests
{
    private static readonly string Repo = FindRepo();
    private static readonly string[] Projects = ["LeafStem.Core", "LeafStem.Engine", "LeafStem.Workspace", "LeafStem.UI"];

    private static string FindRepo()
    {
        string? folder = AppContext.BaseDirectory;
        while (folder is not null && !File.Exists(Path.Combine(folder, "tools", "run_suite.py"))) folder = Path.GetDirectoryName(folder);
        return folder ?? throw new DirectoryNotFoundException("the repository");
    }

    private static IEnumerable<(string Name, string[] Lines)> Sources() =>
        from project in Projects
        from file in Directory.EnumerateFiles(Path.Combine(Repo, "app", project), "*.cs", SearchOption.AllDirectories)
        let name = Path.GetRelativePath(Path.Combine(Repo, "app"), file).Replace('\\', '/')
        where !name.Contains("/obj/") && !name.Contains("/bin/")
        select (name, File.ReadAllLines(file));

    private static string[] FilesWith(Regex what) =>
        [.. Sources().Where(s => s.Lines.Any(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && what.IsMatch(l))).Select(s => Path.GetFileName(s.Name)).Order(StringComparer.Ordinal)];

    public static void Map()
    {
        using var map = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repo, "_handoff", "S6_60_STEM_TEST_MAP.json")));
        var entries = map.RootElement.GetProperty("tests").EnumerateArray().ToList();
        Assert.Equal(227, entries.Sum(e => e.GetProperty("cases").GetInt32()));
        static string Key(JsonElement e) => e.GetProperty("file").GetString() + "." + e.GetProperty("method").GetString();
        Assert.Equal(entries.Count, entries.Select(Key).Distinct().Count());
        string[] places = ["here", "phase1", "phase2", "phase3", "phase4", "not-moved"];
        foreach (var e in entries)
        {
            string to = e.GetProperty("to").GetString()!;
            Assert.Contains(to, places);
            if (to != "here") Assert.False(string.IsNullOrWhiteSpace(e.GetProperty("note").GetString()), Key(e) + " has no reason");
            if (e.TryGetProperty("changed", out var changed)) Assert.True(to == "here" && changed.GetString()!.Length > 10, Key(e));
        }
        static string Lines(IEnumerable<KeyValuePair<string, int>> all) => string.Join('\n', all.OrderBy(p => p.Key, StringComparer.Ordinal));
        var expected = entries.Where(e => e.GetProperty("to").GetString() == "here").ToDictionary(Key, e => e.GetProperty("cases").GetInt32());
        var real = Program.ImportedCases().GroupBy(c => c.Method.DeclaringType!.Name + "." + c.Method.Name).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(Lines(expected), Lines(real));
    }

    [GeneratedRegex(@"\bFile\.(Write|Append|Create|Move|Copy|Delete|Replace|Open\(|OpenHandle|OpenWrite|Set|Encrypt|Decrypt)|\bDirectory\.(Create|Move|Delete|Set)|new StreamWriter|StreamWriter \w+ = new\(|FileMode\.(Create|CreateNew|Append|Truncate|OpenOrCreate)|FileAccess\.(Write|ReadWrite)|\bZipFile\.|\.(MoveTo|CreateText|OpenWrite|CreateSubdirectory)\(")]
    private static partial Regex Writes();

    [GeneratedRegex(@"new Process\b|\bProcess \w+ = new\(|\bProcess\.Start\(|ShellExecute\w* = true|\bCreateProcess\w*\(|\bHeldStart\.\w+\(")]
    private static partial Regex Starts();

    public static void Writers()
    {
        using var temp = new TempFolder();
        string mine = temp.Folder("stem"), work = temp.Folder("work");
        var guard = new ReadOnlySourceGuard(mine);
        guard.EnsureWriteAllowed(Path.Combine(mine, "a.json"));
        Assert.Throws<SourceReadOnlyViolationException>(() => guard.EnsureWriteAllowed(Path.Combine(work, "never-registered.txt")));
        Assert.Throws<SourceReadOnlyViolationException>(() => guard.EnsureWriteAllowed(mine + @"2\a.json"));
        Assert.Throws<SourceReadOnlyViolationException>(() => new ReadOnlySourceGuard().EnsureWriteAllowed(Path.Combine(mine, "a.json")));
        Assert.Throws<SourceReadOnlyViolationException>(() => StemFiles.Write(mine, Path.Combine(mine, "..", "work", "a.txt"), "x"));
        string link = Path.Combine(mine, "link");
        ProcessTests.Link(link, work).GetAwaiter().GetResult();
        Assert.Throws<SourceReadOnlyViolationException>(() => StemFiles.Write(mine, Path.Combine(link, "a.txt"), "x"));
        Assert.Throws<SourceReadOnlyViolationException>(() => guard.EnsureWriteAllowed(Path.Combine(link, "a.txt")));
        Assert.Empty(Directory.GetFileSystemEntries(work));

        // a new file that writes must be added here, with a look at what it writes
        Assert.Equal<string>([
            "CodeFormatterService.cs",               // deletes its temporary copy
            "HumanWorkspaceFileService.cs",          // the person's files; the only one
            "LocalHistoryService.cs",                // deletes old snapshots
            "PersistentPythonKernelService.cs",      // makes the folder for pictures
            "PythonVariableInspectorService.cs",     // deletes its temporary script
            "ScratchFileService.cs",                 // makes its folder
            "SessionRecoveryService.cs",             // deletes the recovery file
            "ShadowPatchSandboxService.cs",          // the copy of the workspace
            "StemFiles.cs",                          // everything else of the program's own
            "WorkbenchViewModel.ChatTurn.cs",        // S6.LH5/LH7 (user 2026-12-28 「加進清單」): 還原這一回合 moves a file Leaf Chat made to _to_delete, puts back one a command deleted
            "WorkspaceManagerService.cs",            // makes its folders
        ], FilesWith(Writes()));
        Assert.Equal<string>(["StemProcess.cs"], FilesWith(Starts()));          // S6.77: through Dsp.Core's HeldStart (held still until it is in its job)
    }

    [GeneratedRegex(@"GetFolderPath|GetTempPath|GetTempFileName|""(LOCALAPPDATA|APPDATA|USERPROFILE|TEMP|TMP)""")]
    private static partial Regex SystemFolders();

    public static void FoldersAndNetwork()
    {
        // these only look for an installed Python or read PyCharm's settings
        Assert.Equal<string>(["LocalProcessRunnerService.cs", "PythonEnvironmentDiscoveryService.cs", "RunConfigurationService.cs"], FilesWith(SystemFolders()));
        Assert.Throws<ArgumentException>(() => { _ = new LocalHistoryService(""); });
        Assert.Throws<ArgumentException>(() => { _ = new EditorPreferencesStore("relative.json"); });
        Assert.Throws<ArgumentException>(() => { _ = new WorkspaceManagerService(null!); });
        Assert.Null(EditorPreferencesStore.Shared);
        foreach (var assembly in (Assembly[])[typeof(StemFiles).Assembly, typeof(StemProcess).Assembly, typeof(HumanWorkspaceFileService).Assembly, typeof(WorkbenchFile).Assembly])
            Assert.Empty(assembly.GetReferencedAssemblies().Select(a => a.Name!).Where(n => n.StartsWith("System.Net", StringComparison.Ordinal) || n == "System.IO.Pipes"));
    }

    /// <summary>Files that came in with more than 600 lines (F6 A): they may only become shorter.</summary>
    private static readonly Dictionary<string, int> Large = new()
    {
        ["LeafStem.Engine/CodeIntel/CodeFoldingEngine.cs"] = 1048,
        ["LeafStem.Engine/CodeIntel/CodeFormatterService.cs"] = 887,
        ["LeafStem.Engine/CodeIntel/CodeStructureService.cs"] = 2513,
        ["LeafStem.Engine/Lsp/LocalLspClientManager.cs"] = 870,
        ["LeafStem.Engine/Office/OpenXmlDocumentReader.cs"] = 1449,
        ["LeafStem.Engine/Python/PersistentPythonKernelService.cs"] = 939,
        ["LeafStem.Engine/Python/PythonEnvironmentDiscoveryService.cs"] = 1040,
        ["LeafStem.Engine/Scientific/MatlabMatFileParser.cs"] = 679,
        ["LeafStem.Engine/Terminal/LocalProcessRunnerService.cs"] = 605,
        ["LeafStem.Engine/Testing/LocalTestRunnerService.cs"] = 756,
    };

    public static void Sizes()
    {
        var wrong = Sources().Where(s => s.Lines.Length > Large.GetValueOrDefault(s.Name, 600)).Select(s => $"{s.Name}: {s.Lines.Length}").ToList();
        Assert.True(wrong.Count == 0, "too long: " + string.Join(", ", wrong));
        var names = Sources().Select(s => s.Name).ToHashSet();
        Assert.Empty(Large.Keys.Where(n => !names.Contains(n)));
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Repo, "app", "LeafStem.Tests"), "*.cs")) Assert.True(File.ReadAllLines(file).Length <= 600, file);
    }
}
