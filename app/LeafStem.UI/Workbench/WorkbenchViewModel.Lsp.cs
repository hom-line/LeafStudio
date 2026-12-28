using Avalonia.Threading;
using LeafStem.Core.Models;
using LeafStem.Core.Security;
using LeafStem.Engine.CodeIntel;
using LeafStem.Engine.Lsp;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Terminal;

namespace LeafStem.UI.Workbench;

/// <summary>A problem in a file: 0-based line, column in UTF-16 units (as LSP counts them). Severity: 1 error, 2 warning, 3 information, 4 hint.</summary>
public sealed record WorkbenchProblem(int Line0, int Column0, int EndLine0, int EndColumn0, int Severity, string Message, string Source, bool BuiltIn);

/// <summary>S6.75 (spec _handoff/S6_75_LSP_SPEC_zh_TW.md, L1-L8 A): a language server for the open files. One is started only while
/// 允許執行程式 is on, after a card the first time for a folder (L1 A); none in the open folder unless the person chose it (L2 A). Without
/// one the built-in analysis is used: pure C#, so with the switch off too; Python's syntax only with the switch on, by python -I (L7 A).
/// Each folder has its own manager: a server of the folder before cannot answer for this one.</summary>
public sealed partial class WorkbenchViewModel
{
    /// <summary>Hover and completion wait at most this long for a server (spec 3).</summary>
    public static readonly TimeSpan LspWait = TimeSpan.FromSeconds(2);
    /// <summary>At most this many problems of one file are kept.</summary>
    public const int MostProblems = 2000;
    /// <summary>At most the problems of this many files wait to be shown.</summary>
    private const int MostWaiting = 500;

    private LocalLspClientManager? _lsp;
    private string? _lspRoot;
    private int _lspEra;          // another folder, the switch off, other settings: what was on its way is not used
    private bool _lspAsking;
    // codex675 #3: by the folder's real path (a link that leads elsewhere now is another folder)
    private readonly HashSet<string> _lspTrusted = new(StringComparer.Ordinal), _lspDeclined = new(StringComparer.Ordinal);
    private string? _lspKey;          // the real path of the open folder, as last found
    private (string? Root, string? Exe)? _lspPythonFound;
    private readonly Dictionary<string, bool> _lspFound = new(StringComparer.Ordinal);          // group: a server is there
    private readonly Dictionary<string, string> _lspRefused = new(StringComparer.Ordinal);          // group: why it is not started (before the card)
    private readonly Dictionary<string, IReadOnlyList<WorkbenchProblem>> _problems = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _lspChecking = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For the tests: what the language part is doing.</summary>
    internal int LspWorking { get; private set; }
    /// <summary>For the tests: the python for the syntax check instead of the one on the PATH.</summary>
    internal string? LspPython { get; set; }
    /// <summary>For the tests: the manager now (null: none was needed yet).</summary>
    internal LocalLspClientManager? LspManager => _lsp;

    /// <summary>Where the servers the person chose are kept (K5 A); null: nothing is kept, so none can be chosen.</summary>
    public string? LspChoices => _services.DataFolder is { } data ? Path.Combine(data, "lsp-servers.json") : null;

    private LspServerOverrideStore? LspStore => LspChoices is { } file ? new(file) : null;

    public static string? LspGroup(DocumentTab? tab) => tab is null ? null : LspServerProbe.GroupForExtension(Path.GetExtension(tab.FullPath));

    private LocalLspClientManager Lsp
    {
        get
        {
            if (_lsp is not null) return _lsp;
            var made = new LocalLspClientManager(LspStore);
            // codex675 #11: only the last message of each file waits for the interface
            var latest = new Dictionary<string, LspDiagnosticsEventArgs>(StringComparer.OrdinalIgnoreCase);
            made.DiagnosticsPublished += (_, e) =>
            {
                lock (latest)
                {
                    bool first = latest.Count == 0;
                    if (latest.Count >= MostWaiting && !latest.ContainsKey(e.FilePath)) return;
                    latest[e.FilePath] = e;
                    if (!first) return;
                }
                Dispatcher.UIThread.Post(() =>
                {
                    List<LspDiagnosticsEventArgs> all;
                    lock (latest)
                    {
                        all = [.. latest.Values];
                        latest.Clear();
                    }
                    foreach (var one in all) LspProblems(made, one);
                });
            };
            made.StatusChanged += (_, _) => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(made, _lsp)) Raise(WorkbenchChange.Problems); });
            made.EditRefused += (_, _) => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(made, _lsp)) Say(T("workbench.lsp.refused")); });
            return _lsp = made;
        }
    }

    /// <summary>The problems of a file, in the order of the text.</summary>
    public IReadOnlyList<WorkbenchProblem> ProblemsOf(DocumentTab? tab) => tab is not null && _problems.TryGetValue(tab.FullPath, out var all) ? all : [];

    /// <summary>The status bar's words about the analysis of a file: a text key, and the server's name for "workbench.lsp.on".</summary>
    public (string Key, string? Server) LspStatus(DocumentTab? tab)
    {
        if (tab?.Document is null) return ("", null);
        if (LspGroup(tab) is not { } group) return Checks(tab) ? ("workbench.lsp.builtin", null) : ("", null);
        if (RunAllowed && _lsp?.ServerOf(group) is { } name) return ("workbench.lsp.on", name);
        if (!RunAllowed) return ("workbench.lsp.off", null);
        if (Root is null || !WorkbenchFile.In(tab.FullPath, Root)) return ("workbench.lsp.nofolder", null);
        if (_lspKey is { } key && _lspDeclined.Contains(key)) return ("workbench.lsp.declined", null);
        return (_lspRefused.GetValueOrDefault(group) ?? _lsp?.ProblemOf(group)) switch
        {
            LspProblem.Cmd => ("workbench.lsp.cmd", null),
            LspProblem.Crashed => ("workbench.lsp.crashed", null),
            LspProblem.Failed => ("workbench.lsp.failed", null),
            LspProblem.None => ("workbench.lsp.none", null),
            _ => _lspFound.TryGetValue(group, out bool found) && !found ? ("workbench.lsp.none", null) : ("workbench.lsp.builtin", null),
        };
    }

    private void LspNotice(WorkbenchChange what)
    {
        if (what == WorkbenchChange.Folder && !string.Equals(Root, _lspRoot, StringComparison.OrdinalIgnoreCase))
        {
            (_lspRoot, _lspKey) = (Root, null);
            LspForget();
        }
        else if (what is WorkbenchChange.Tabs or WorkbenchChange.Document) LspSoon();
    }

    /// <summary>The servers end; what they said goes; the built-in analysis looks at the files again.</summary>
    private void LspForget()
    {
        _lspEra++;
        if (_lsp is { } old)
        {
            _lsp = null;
            _ = old.DisposeAsync().AsTask();
        }
        _lspFound.Clear();
        _lspRefused.Clear();
        _lspPythonFound = null;
        _problems.Clear();
        _lspChecking.Clear();
        Raise(WorkbenchChange.Problems);
        if (_ending.IsCancellationRequested) return;
        foreach (var tab in Tabs) if (tab.Document is { } document && tab.File?.Look == FileLook.Full) Check(tab, document.Text);
    }

    /// <summary>The file shown has no server yet: one is started for it if it may be.</summary>
    private void LspSoon()
    {
        if (Active is { Document: not null } tab && tab.File?.Look == FileLook.Full && LspGroup(tab) is not null && _lsp?.Has(tab.FullPath) != true)
            _ = LspStart(tab);
    }

    /// <summary>The text of a tab now (after opening, and a while after typing).</summary>
    private void LspText(DocumentTab tab, string text)
    {
        if (_ending.IsCancellationRequested || tab.Gone) return;
        if (_lsp is { } lsp && lsp.Has(tab.FullPath))
        {
            lsp.ScheduleChange(tab.FullPath, text);
            return;
        }
        Check(tab, text);
        if (LspGroup(tab) is not null && ReferenceEquals(tab, Active)) _ = LspStart(tab);
    }

    private void LspClosed(DocumentTab tab)
    {
        _problems.Remove(tab.FullPath);
        _lspChecking.Remove(tab.FullPath);
        if (_lsp is { } lsp && lsp.Has(tab.FullPath)) _ = lsp.CloseDocumentAsync(tab.FullPath);
    }

    private async Task LspStart(DocumentTab tab)
    {
        if (!RunAllowed || Root is not { } root || !WorkbenchFile.In(tab.FullPath, root) || _lspKey is { } was && _lspDeclined.Contains(was) || _lspAsking || Asking is not null) return;
        string group = LspGroup(tab)!;
        var lsp = Lsp;
        if (lsp.ProblemOf(group) is not null || _lspRefused.ContainsKey(group) || _lspFound.TryGetValue(group, out bool known) && !known) return;          // not again until the folder or the choice changes
        int era = _lspEra;
        LspWorking++;
        try
        {
            var store = LspStore;
            var (found, key) = await Task.Run(() => (LspServerSafety.Find(group, null, store, root), TrustKey(root)));
            if (era != _lspEra) return;
            _lspKey = key;
            if (key is null || _lspDeclined.Contains(key)) return;          // a folder that cannot be followed is not trusted
            _lspFound[group] = found is not null;
            if (found is null) return;
            if (LspServerSafety.CmdUnsafe(found.Path, found.Candidate.Arguments))          // L3 A: said before anything is asked
            {
                _lspRefused[group] = LspProblem.Cmd;
                return;
            }
            if (!_lspTrusted.Contains(key))
            {
                if (_lspAsking || Asking is not null) return;
                _lspAsking = true;
                int choice;
                try { (choice, _) = await Ask(() => Say("workbench.lsp.first", found.Candidate.Name), ["workbench.lsp.start", "workbench.lsp.inside"]); }
                finally { _lspAsking = false; }
                if (era != _lspEra || _ending.IsCancellationRequested) return;
                if (choice != 0)
                {
                    if (choice == 1) _lspDeclined.Add(key);
                    return;
                }
                _lspTrusted.Add(key);
            }
            if (!RunAllowed || era != _lspEra) return;
            // the files of this kind that are open now; their texts are taken here, on the interface thread
            var open = Tabs.Where(t => t.Document is not null && t.File?.Look == FileLook.Full && LspGroup(t) == group && WorkbenchFile.In(t.FullPath, root))
                .OrderBy(t => ReferenceEquals(t, Active) ? 0 : 1).Select(t => (t.FullPath, t.Document!.Text)).ToList();
            var token = _ending.Token;
            bool any = await Task.Run(async () =>
            {
                bool done = false;
                foreach (var (path, text) in open)
                    if (Really(path, root)) done |= await lsp.OpenDocumentAsync(path, text, root, null, token);          // codex675 #2: none a link leads out to
                return done;
            });
            foreach (var (path, _) in open)
                if (!Tabs.Any(t => t.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase))) _ = lsp.CloseDocumentAsync(path);          // codex675 #14: closed meanwhile
            if (era != _lspEra || !ReferenceEquals(lsp, _lsp))
            {
                _ = lsp.ShutdownAllAsync();          // it began for a folder that is no longer open
                return;
            }
            if (any)
                foreach (var (path, _) in open)
                    if (_problems.TryGetValue(path, out var had) && had.Any(p => p.BuiltIn)) _problems.Remove(path);          // the server's come instead
        }
        catch (OperationCanceledException) { }
        catch (StemProcessException) { }
        finally
        {
            LspWorking--;
            if (era == _lspEra) Raise(WorkbenchChange.Problems);
        }
    }

    private void LspProblems(LocalLspClientManager from, LspDiagnosticsEventArgs e)
    {
        if (!ReferenceEquals(from, _lsp) || _ending.IsCancellationRequested) return;
        string path;
        try { path = Path.GetFullPath(e.FilePath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return; }
        if (!Tabs.Any(t => t.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase))) return;          // L6 A: only the open files
        _problems[path] = [.. e.Diagnostics.Take(MostProblems)
            .Select(d => new WorkbenchProblem(Math.Max(0, d.Line0), Math.Max(0, d.Column0), Math.Max(0, d.EndLine0), Math.Max(0, d.EndColumn0), d.Severity is >= 1 and <= 4 ? d.Severity : 1,
                Cut(d.Message, 2000), d.Source, false))
            .OrderBy(p => p.Line0).ThenBy(p => p.Column0)];
        Raise(WorkbenchChange.Problems);
    }

    

    /// <summary>The built-in analysis knows this kind of file.</summary>
    private static bool Checks(DocumentTab tab) => Path.GetExtension(tab.FullPath).ToLowerInvariant() is ".py" or ".pyw" or ".json" or ".cs" or ".c" or ".h" or ".cpp" or ".cc"
        or ".hpp" or ".js" or ".jsx" or ".ts" or ".tsx" or ".mjs" or ".java" or ".go" or ".rs" or ".m" or ".css" or ".xml" or ".xaml" or ".axaml";

    /// <summary>The built-in analysis (L7 A): brackets and JSON in C#; Python's syntax by python -I, only while programs may run.</summary>
    private async void Check(DocumentTab tab, string text)
    {
        if (!Checks(tab) || _lsp?.Has(tab.FullPath) == true) return;
        string path = tab.FullPath, ext = Path.GetExtension(path).ToLowerInvariant();
        int mine = _lspChecking[path] = _lspChecking.GetValueOrDefault(path) + 1, era = _lspEra;
        PythonEnvironmentInfo? python = null;
        var token = _ending.Token;
        LspWorking++;
        try
        {
            if (ext is ".py" or ".pyw" && RunAllowed) python = await PythonForCheck();          // codex675 #5: looked for beside the interface
            var found = await Task.Run(() => new LocalDiagnosticsService().AnalyzeAsync(path, text, ext, python, token), token);
            if (era != _lspEra || _lspChecking.GetValueOrDefault(path) != mine || _lsp?.Has(path) == true || !Tabs.Contains(tab)) return;
            var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            _problems[path] = [.. found.Take(MostProblems).Select(d => Problem(d, lines, python is not null && d.Severity == CodeDiagnosticSeverity.Error && ext is ".py" or ".pyw"))
                .OrderBy(p => p.Line0).ThenBy(p => p.Column0)];
            Raise(WorkbenchChange.Problems);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is StemProcessException or IOException or InvalidOperationException) { }
        finally { LspWorking--; }
    }

    /// <summary>A problem of the built-in analysis. Python counts the column in letters; LSP and the editor in UTF-16 units.</summary>
    private static WorkbenchProblem Problem(CodeDiagnosticItem d, string[] lines, bool letters)
    {
        int line0 = Math.Clamp(d.Line - 1, 0, Math.Max(0, lines.Length - 1));
        string line = lines.Length == 0 ? "" : lines[line0];
        int column0 = Math.Max(0, d.Column - 1), length = Math.Max(1, d.Length);
        if (letters)
        {
            int Units(int count)
            {
                int at = 0;
                for (int n = 0; n < count && at < line.Length; n++) at += char.IsSurrogatePair(line, at) ? 2 : 1;
                return at;
            }
            int start = Units(column0);
            (column0, length) = (start, Math.Max(1, Units(column0 + length) - start));
        }
        column0 = Math.Min(column0, line.Length);
        int severity = d.Severity switch { CodeDiagnosticSeverity.Error => 1, CodeDiagnosticSeverity.Warning => 2, CodeDiagnosticSeverity.Information => 3, _ => 4 };
        return new WorkbenchProblem(line0, column0, line0, Math.Min(line.Length, column0 + length), severity, Cut(d.Message, 2000), d.Code, true);
    }

    /// <summary>The python of the PATH, none in the open folder (as the tests run it, S6.74).</summary>
    private async Task<PythonEnvironmentInfo?> PythonForCheck()
    {
        string? exe = LspPython, root = Root;
        if (exe is null)
        {
            if (_lspPythonFound is { } known && string.Equals(known.Root, root, StringComparison.OrdinalIgnoreCase)) exe = known.Exe;
            else
            {
                exe = await Task.Run(() => LocalProcessRunnerService.FindProgram("python", root, discover: false));          // L7 A: the PATH alone
                _lspPythonFound = (root, exe);
            }
        }
        return exe is null ? null : new PythonEnvironmentInfo("leaf-check", "python", "python", PythonEnvKind.SystemPython, exe, Path.GetDirectoryName(exe)!, "");
    }

    /// <summary>The person chose the program of a server (K5 A); null: found by itself again.</summary>
    public void ChooseServer(string group, string? program)
    {
        if (LspStore is not { } store) return;
        var all = store.Load();
        if (program is null) all.Remove(group);
        else
        {
            string name = Path.GetFileNameWithoutExtension(program);
            var known = LspServerProbe.Catalog.GetValueOrDefault(group)?.FirstOrDefault(c => c.Executable.Equals(name, StringComparison.OrdinalIgnoreCase));
            all[group] = new LspServerOverride { Command = Path.GetFullPath(program), Args = [.. known?.Arguments ?? []] };
        }
        store.Save(all);
        LspAgain();
    }

    /// <summary>The servers are started again (after a choice, or when the person asks).</summary>
    public void LspAgain()
    {
        if (_lspKey is { } key) _lspDeclined.Remove(key);
        LspForget();
        LspSoon();
    }

    /// <summary>The real path of the folder, or null when it cannot be followed.</summary>
    private static string? TrustKey(string root)
    {
        try { return StemFiles.RealPath(root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>The file is in the folder, also when every link is followed.</summary>
    internal static bool Really(string path, string root)
    {
        try { return StemFiles.Inside(path, root) && StemFiles.ReallyInside(path, root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { return false; }
    }

    private void LspEnd()
    {
        _lspEra++;
        if (_lsp is { } lsp) _ = lsp.DisposeAsync().AsTask();
        _lsp = null;
    }
}
