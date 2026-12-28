extern alias leafcore;

using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.AiPrograms;
using DuplexScanPDF.Shell.UI.Design;
using leafcore::Leaf.Bridge;
using LeafStem.Engine.Companion;
using AN = DuplexScanPDF.Shell.UI.AiPrograms.AiProgramsCard.Names;
using CN = DuplexScanPDF.Shell.UI.Chat.ChatCard.Names;
using PN = DuplexScanPDF.Shell.UI.Projects.ProjectsPage.Names;
using MN = DuplexScanPDF.Shell.UI.AiPrograms.AiManagerWindow.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.82c (spec _handoff/S6_82c_AI_TASK_MANAGER_SPEC_zh_TW.md, F1-F6 A, G1-G2 A): which processes are AI programs, the AI task
/// manager's rows and window, its icon, the small window 允許／取消, the bell. The real windows are tools/smoke_aimanager.py.</summary>
internal static partial class Program
{
    // ------------------------------------------------------------------ helpers

    /// <summary>A computer made up for the tests.</summary>
    private sealed class S682cComputer
    {
        public readonly List<(ProcNode Node, ProcFacts? Facts, string? Command)> All = [];
        public readonly HashSet<int> Windows = [];
        public readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase);
        public int ScriptsAsked;

        public void Add(int id, int parent, string name, string exe, int startedMinute = 0, string? command = null) =>
            All.Add((new(id, parent, name), new(exe, S682cStart.AddMinutes(startedMinute), TimeSpan.Zero, 100L << 20), command));

        public void Works(int id, double seconds)
        {
            int i = All.FindIndex(p => p.Node.Id == id);
            All[i] = All[i] with { Facts = All[i].Facts! with { Cpu = All[i].Facts!.Cpu + TimeSpan.FromSeconds(seconds) } };
        }

        public AiProcessSource Source => new(() => [.. All.Select(p => p.Node)], id => All.FirstOrDefault(p => p.Node.Id == id).Facts,
            id => { ScriptsAsked++; return AiProcessList.ScriptIn(All.First(p => p.Node.Id == id).Command ?? ""); }, () => Windows);
    }

    private static readonly DateTimeOffset S682cStart = new(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);

    /// <summary>The small window comes up; 允許 with a real mouse press, once it may be pressed.</summary>
    private static void S682cAllow(AiAllowKind kind, ShellViewModel vm, bool allow = true)
    {
        Window? small = null;
        Pump(() => (small = S682cSmall()) is not null, 10);
        string said = string.Join("\n", small!.GetVisualDescendantsText());
        True(said.Contains(vm.T(kind == AiAllowKind.Manager ? "ai.allow.manager.what" : "ai.allow.access.what"), StringComparison.Ordinal), "the small window says what it is about: " + kind);
        var button = Named<Button>(small!, allow ? AiAllowDialog.Yes : AiAllowDialog.No);
        Pump(() => Named<Button>(small!, AiAllowDialog.Yes).IsEnabled, 5);
        MouseClick(small!, button);
        Pump(() => !small!.IsVisible, 5);
    }

    private static Window? s682cSmall;

    private static Window? S682cSmall() => s682cSmall is { IsVisible: true } w ? w : null;

    static Program() => AiAllowDialog.Opened += (w, _) => s682cSmall = w;

    private static void S682cUnfold(AiManagerWindow w, string key)
    {
        Pump(() => S621Has(w, MN.Row(key)), 10);
        var line = w.GetVisualDescendantsOf<AiManagerLine>().Single(l => l.Key == key);
        if (!line.Open) Named<Button>(w, MN.Row(key)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(() => line.Open, 5);
    }

    private sealed class S682cDesk : IAiDesk
    {
        public AiSeen Seen = AiSeen.Nothing;
        public int Found;
        public string? Docked { get; set; }
        public event Action? DockChanged;
        public readonly List<string> Unpinned = [];
        public IReadOnlyList<string> Folders() => [];
        public Task<string?> Summary(string path, CancellationToken cancel) => Task.FromResult<string?>(null);
        public Task<string?> Outline(string path, CancellationToken cancel) => Task.FromResult<string?>(null);
        public Task<string> Git(string folder, bool diff, Func<string, bool> may, CancellationToken cancel) => Task.FromResult("");
        public IReadOnlyList<AiWindowNow> Now() => [];
        public Task<bool> Show(string path) => Task.FromResult(false);
        public IReadOnlyList<AiAppRow> Apps() => [];
        public AiSeen Programs(bool again) { if (again) Found++; return Seen; }
        public void Pin(string exe, string name) { }
        public void Unpin(string id) => Unpinned.Add(id);
        public Task<bool> Dock(AiAppRow app, CancellationToken cancel) { Docked = app.Name; DockChanged?.Invoke(); return Task.FromResult(true); }
        public void Undock() { Docked = null; DockChanged?.Invoke(); }
    }

    private static AiSeenProgram S682cProgram(string id, string name, bool cli = false, int count = 1, double? cpu = 0, long? memory = 100L << 20, string? pair = null, bool dock = false) =>
        new(id, name, cli, false, count > 0 ? @"C:\x\" + id + ".exe" : "", count, count > 0 ? cpu : null, count > 0 ? memory : null, count > 0 ? DateTimeOffset.UtcNow.AddMinutes(-80) : null, false,
            [pair ?? name], dock ? new AiAppRow(id, name, "", count > 0, false) : null);

    [SupportedOSPlatform("windows")]
    private static (AiPrograms Ai, S682cDesk Desk, ShellSettings Settings, string Pipe, string Folder) S682cAi(TimeProvider? clock = null, TimeSpan? allowTime = null)
    {
        var desk = new S682cDesk();
        var settings = Services(NotesEnv([], out _), NewDir("s682c-shell")).Settings;
        string folder = NewDir("s682c-data"), pipe = "leaf-studio-ai-c-" + Guid.NewGuid().ToString("N");
        return (new AiPrograms(settings, folder, pipe, desk, []) { Clock = clock ?? TimeProvider.System, AllowTime = allowTime ?? TimeSpan.FromMinutes(2) }, desk, settings, pipe, folder);
    }

    // ------------------------------------------------------------------ T745 which processes

    /// <summary>T745 (spec 2): Claude and Claude Code, both claude.exe, are two rows; a CLI from npm (node.exe) is known by its script and
    /// the rest of its command line is kept nowhere; a program's processes are one row with their processor time and memory added; what is
    /// not sure is left out; Leaf Studio's own model only when Leaf Studio started it; one that ended is 已離線; the connection's
    /// program is found from its parents, and not from a process that began later; installed CLIs from PATH.</summary>
    private static void T745AppAndCli()
    {
        const string secret = "sk-SECRETSECRETSECRET1234";
        var c = new S682cComputer();
        string app = @"C:\Program Files\WindowsApps\Claude_19.5_x64__pz\app\Claude.exe", code = @"C:\Users\me\AppData\Local\Claude-Data\claude_pz\claude-code\2.1\claude.exe";
        for (int i = 0; i < 9; i++) c.Add(100 + i, i == 0 ? 1 : 100, "Claude", app, i);
        c.Windows.Add(100);
        c.Add(200, 100, "claude", code, 20);
        c.Add(300, 1, "node", @"C:\Program Files\nodejs\node.exe", 5, "\"C:\\Program Files\\nodejs\\node.exe\" --max-old-space-size=4096 \"C:\\Users\\me\\AppData\\Roaming\\npm\\node_modules\\@openai\\codex\\bin\\codex.js\" --api-key " + secret);
        c.Add(301, 300, "codex", @"C:\Users\me\AppData\Roaming\npm\node_modules\@openai\codex\vendor\codex.exe", 5);
        c.Add(310, 1, "node", @"C:\Program Files\nodejs\node.exe", 5, @"node C:\work\build.js C:\x\node_modules\@openai\codex\readme.md");
        c.Add(311, 1, "node", @"C:\Program Files\nodejs\node.exe", 5, "node");
        c.Add(320, 1, "codex-windows-sandbox-service", @"C:\x\codex-windows-sandbox-service.exe");
        c.All.Add((new(330, 1, "copilot"), null, null));          // may be the application or the CLI, and cannot be asked
        c.Add(400, 50, "llama-server", @"C:\LeafStudio\models\runtime\llama-server.exe");
        c.Add(401, 1, "llama-server", @"C:\other\llama-server.exe");
        c.Add(50, 1, "Leaf Studio", @"C:\LeafStudio\Leaf Studio.exe");
        c.Add(500, 200, "Leaf Studio", @"C:\LeafStudio\Leaf Studio.exe", 21);          // --mcp-stdio of Claude Code
        c.Add(501, 200, "cmd", @"C:\Windows\cmd.exe", 1);          // older than its "parent": the number was used again
        c.Add(600, 1, "mytool", @"C:\tools\mytool.exe");
        c.Files.Add(@"C:\tools\bin\gemini.cmd");
        c.Files.Add(@"C:\Users\me\AppData\Local\Microsoft\WindowsApps\claude.exe");
        var clock = new S682Clock();
        var list = new AiProcessList(c.Source, 50, c.Files.Contains, clock);
        var clis = list.Installed([@"C:\tools\bin", @"C:\Users\me\AppData\Local\Microsoft\WindowsApps\", "relative"]);
        Eq("gemini-cli", string.Join(",", clis.Keys), "CLIs from PATH; a Store application's alias is not one");
        AiApp[] apps = [new("claude-desktop", "Claude", app, "claude", true, 7, AiAppKind.Assistant, false), new("cursor-ide", "Cursor", @"C:\Cursor.exe", "Cursor", false, 0, AiAppKind.Editor, false),
            new("pinned-1", "My tool", @"C:\tools\mytool.exe", "mytool", false, 0, AiAppKind.Mine, true)];
        var first = list.Look(apps, clis);
        AiProgramFacts P(AiProgramLook l, string id) => l.Programs.Single(p => p.Id == id);
        Eq("Claude|False|9", P(first, "claude-desktop") is var a ? $"{a.Name}|{a.Cli}|{a.Count}" : "", "the application, nine processes in one row");
        Eq("Claude Code CLI|True|1", P(first, "claude-code") is var b ? $"{b.Name}|{b.Cli}|{b.Count}" : "", "the CLI of the same name apart");
        Eq(900L << 20, P(first, "claude-desktop").Memory, "their memory added");
        Eq(S682cStart, P(first, "claude-desktop").Started, "since the first one");
        Eq("Codex CLI|True|2", P(first, "codex-cli") is var d ? $"{d.Name}|{d.Cli}|{d.Count}" : "", "node.exe with codex's script, and the codex.exe it started");
        Eq(1, P(first, LeafModelId).Count, "Leaf Studio's own model, not another llama-server");
        Eq(1, P(first, "pinned-1").Count, "the person's own");
        True(P(first, "pinned-1").Mine, "as theirs");
        Eq(0, P(first, "cursor-ide").Count, "installed, not running");
        Eq(0, P(first, "gemini-cli").Count, "a CLI that is installed, not running");
        False(first.Programs.Any(p => p.Id is "copilot-cli" or "ms-copilot" or "codex-desktop"), "not sure: not listed");
        True(first.Programs.All(p => p.Cpu is null), "no processor use at the first look");
        False(string.Join("\n", first.Programs).Contains(secret, StringComparison.Ordinal), "nothing of the command line is kept");
        Eq("C:\\a b\\x.js", AiProcessList.ScriptIn("\"C:\\n o\\node.exe\" --inspect \"C:\\a b\\x.js\" --key k"), "the script of a node.exe, and only it");
        if (OperatingSystem.IsWindows())
        {
            using var real = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 20 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!;
            try { Eq("20", AiProcessReader.Script(real.Id), "a real process's command line, read into our own memory: the first argument that is not an option"); }
            finally { real.Kill(); }
        }
        Eq("claude-code", first.OwnerOf(500), "the connection belongs to the CLI that started it");
        Eq(null, first.OwnerOf(501), "not to a process that began later");
        Eq(null, first.OwnerOf(99999), "one that ended: unknown");

        int asked = c.ScriptsAsked;
        c.Works(100, 0.5 * Environment.ProcessorCount);
        c.Works(105, 0.5 * Environment.ProcessorCount);
        c.All.RemoveAll(p => p.Node.Id is 200 or 500);
        clock.Now += TimeSpan.FromSeconds(10);
        var second = list.Look(apps, clis);
        Eq("10", P(second, "claude-desktop").Cpu!.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), "1 s of 10 on every core: 10% (two processes added)");
        Eq(0, P(second, "claude-code").Count, "ended: listed as not running");
        Eq(asked, c.ScriptsAsked, "a node.exe is asked for its script once");
    }

    private const string LeafModelId = AiProcessList.LeafModel;

    // ------------------------------------------------------------------ T746 the rows

    /// <summary>T746 (spec 3, 4): the four states and what they are from; a connection goes to the program that started it even when its
    /// name says something else; not connected: by its name; a paired one nobody knows is in its own group; one that asks and is not
    /// known is there too; today's counts.</summary>
    private static void T746Rows()
    {
        var now = DateTimeOffset.UtcNow;
        AiPairing Pair(string name) => new(Guid.NewGuid(), name, new AiScope([@"C:\work"]), now, now);
        var (claude, codex, cursor, other) = (Pair("Claude"), Pair("Codex"), Pair("Cursor"), Pair("Something"));
        var seen = new AiSeen([S682cProgram("claude-desktop", "Claude"), S682cProgram("claude-code", "Claude Code CLI", true, cpu: 0.2), S682cProgram("codex-desktop", "Codex", count: 0),
            S682cProgram("codex-cli", "Codex CLI", true, 0, pair: "Codex"), S682cProgram("cursor-ide", "Cursor", cpu: 4), S682cProgram("vscode", "VS Code", count: 0)], pid => pid == 77 ? "claude-code" : null);
        var today = new AiLinkDay(new Dictionary<string, AiLinkUse>(StringComparer.OrdinalIgnoreCase) { ["claude"] = new(5, 1, "09:00:00", "leaf_read_file", @"C:\work\a.txt", true) }, false);
        var rows = AiManagerRows.Of(seen, [claude, codex, cursor, other], new HashSet<Guid> { claude.Id }, [(claude.Id, 77)],
            new Dictionary<Guid, DateTimeOffset> { [claude.Id] = now.AddSeconds(-3), [cursor.Id] = now.AddSeconds(-3) }, today, ["Codex", "New one"], now).Rows;
        AiManagerRow R(string id) => rows.Single(r => r.Program.Id == id);
        True(R("claude-code").Pairing == claude && R("claude-code").Connected && R("claude-desktop").Pairing is null, "the connection is the CLI's, though it is called Claude");
        True(R("claude-code") is { State: AiManagerState.Running, ByCall: true }, "called 3 seconds ago: running");
        Eq(AiManagerState.Idle, R("claude-desktop").State, "open, little processor use: idle");
        True(R("cursor-ide") is { State: AiManagerState.Running, ByCall: false, Pairing: not null }, "4%: running (a guess from the processor)");
        Eq(AiManagerState.Offline, R("vscode").State, "not running");
        True(R("codex-cli").State == AiManagerState.Waiting && R("codex-cli").Pairing == codex, "waits for the person; the CLI before the application when neither runs");
        Eq(5, R("claude-code").Today!.Calls, "today's calls");
        Eq("New one,Something", string.Join(",", rows.Where(r => r.Group == AiManagerGroup.Others).Select(r => r.Program.Name).Order()), "the ones not known are listed too");
        var later = AiManagerRows.Of(seen, [claude], new HashSet<Guid> { claude.Id }, [(claude.Id, 77)], new Dictionary<Guid, DateTimeOffset> { [claude.Id] = now.AddSeconds(-11) }, today, [], now).Rows;
        Eq(AiManagerState.Idle, later.Single(r => r.Program.Id == "claude-code").State, "11 seconds after: idle");
        var known = new Dictionary<Guid, string>();
        AiManagerRow Mine(bool on) => AiManagerRows.Of(seen, [cursor], new HashSet<Guid>(on ? [cursor.Id] : []), on ? [(cursor.Id, 77)] : [], new Dictionary<Guid, DateTimeOffset>(), today, [], now, known).Rows.Single(r => r.Pairing is not null);
        Eq("claude-code|claude-code", Mine(true).Key + "|" + Mine(false).Key, "disconnected: it stays on the row it was on, whatever its name");
        var unsure = AiManagerRows.Of(seen, [claude], new HashSet<Guid> { claude.Id }, [(claude.Id, 78)], new Dictionary<Guid, DateTimeOffset>(), today, [], now).Rows;
        True(unsure.Single(r => r.Pairing is not null) is { Group: AiManagerGroup.Others, Connected: true }, "connected from a process that is not known: not guessed from its name");
    }

    /// <summary>T747: today's calls and refusals from the record and the one before it; yesterday's and the pairing are not counted; cut today:
    /// said.</summary>
    private static void T747Today()
    {
        string d = NewDir("s682c-day");
        var store = new AiLinkStore(d);
        var now = DateTimeOffset.Now.Date.AddHours(12);
        store.Record(now.AddDays(-1), "Claude", "leaf_read_file", @"C:\w\old.txt", "ok");
        store.Record(now, "Claude", "pair", "", "allowed");
        store.Record(now, "Claude", "leaf_read_file", @"C:\w\a.txt", "ok");
        store.Record(now.AddMinutes(1), "Claude", "leaf_read_file", @"C:\w\.env", "refused: never given");
        store.Record(now.AddMinutes(2), "Cursor", "leaf_now", "", "ok");
        var day = store.Today(now);
        True(day.Programs["claude"] is { Calls: 2, Refused: 1, LastTime: "12:01:00", LastOk: false, LastTarget: @"C:\w\.env" }, "Claude: " + day.Programs["claude"]);
        Eq(1, day.Programs["Cursor"].Calls, "Cursor");
        False(day.Partial, "whole");
        var log = Directory.GetFiles(d).Single(f => File.ReadAllText(f).Contains("leaf_now", StringComparison.Ordinal));
        File.WriteAllLines(log, File.ReadAllLines(log).Skip(1));
        File.Move(log, log + ".old");
        store.Record(now.AddMinutes(3), "Claude", "leaf_scope", "", "ok");
        day = store.Today(now);
        True(day.Partial && day.Programs["Claude"].Calls == 3, "the record before counts too, and it says that some may be missing");
    }

    // ------------------------------------------------------------------ T748 the bell

    [SupportedOSPlatform("windows")]
    private static string S682cRaw(string pipe, string line)
    {
        using var p = new NamedPipeClientStream(".", AiBell.PipeFor(pipe), PipeDirection.InOut);
        p.Connect(5000);
        try { p.Write(Encoding.UTF8.GetBytes(line)); }
        catch (IOException) { return ""; }
        using var r = new StreamReader(p, Encoding.UTF8);
        try { return r.ReadLine() ?? ""; }
        catch (IOException) { return ""; }
    }

    /// <summary>T748 (G1 A): the bell is there only while AI access is off; it answers off, waiting or refused and nothing else, whatever is
    /// asked; asking for its state brings no window; it can turn nothing on; it can be turned off itself; AI access on: no bell, off again:
    /// back; closed: gone.</summary>
    [SupportedOSPlatform("windows")]
    private static void T748Bell()
    {
        var (ai, desk, settings, pipe, _) = S682cAi();
        int shown = 0;
        var hold = new TaskCompletionSource<AiAllowAnswer>();
        ai.AskAllow = (_, _, _) => { shown++; return hold.Task; };
        AiBellAnswer? Ring(string name, bool ask) => S682Wait(AiBell.Ring(pipe, name, ask, TimeSpan.FromSeconds(5), CancellationToken.None));
        try
        {
            Eq(null, S682Wait(AiBell.Ring(pipe, "Claude", false, TimeSpan.FromMilliseconds(300), CancellationToken.None)), "Leaf Studio not started: no bell");
            ai.Startup();
            Pump(() => S634Pipe(AiBell.PipeFor(pipe)), 10);
            False(S634Pipe(pipe), "the AI programs' pipe itself is not there");
            Eq(AiBellAnswer.Off, Ring("Claude", false), "off");
            foreach (string odd in new[] { "{\"op\":\"allow\",\"protocol\":\"leaf.ai/1\",\"name\":\"x\"}\n", "{\"op\":\"call\",\"tool\":\"leaf_scope\"}\n", "[1]\n", "not json\n", "{\"op\":\"ask\",\"protocol\":\"leaf.ai/9\",\"name\":\"x\"}\n",
                "{\"op\":5,\"protocol\":\"leaf.ai/1\",\"name\":\"x\"}\n" })
                Eq("{\"state\":\"off\"}", S682cRaw(pipe, odd), "only off: " + odd.Trim());
            True(S682cRaw(pipe, new string('x', 5000) + "\n") is "" or "{\"state\":\"off\"}", "too long: nothing more");
            Pump(() => true);
            Eq(0, shown, "none of these brings the window");
            Eq(AiBellAnswer.Waiting, Ring("Claude", true), "asked");
            Pump(() => shown == 1, 5);
            Eq("Claude", string.Join(",", ai.Waiting), "it waits for the person");
            Eq(AiBellAnswer.Waiting, Ring("Claude", true), "asking again: still the same one");
            Eq(AiBellAnswer.Off, Ring("Cursor", true), "another one meanwhile: not asked");
            Pump(() => true);
            Eq(1, shown, "one window at a time");
            False(ai.On || settings.LoadAiPrograms() || S634Pipe(pipe), "ringing turned nothing on");
            hold.SetResult(AiAllowAnswer.Yes);
            Pump(() => ai.On && S634Pipe(pipe), 10);
            True(settings.LoadAiPrograms(), "the person's 允許 turns AI access on, and the settings follow");
            Eq(0, ai.Pairings.Count, "nothing is paired by it: the code and the folders still follow");
            Pump(() => !S634Pipe(AiBell.PipeFor(pipe)), 10);
            var client = S682Wait(AiLinkClient.Connect(pipe, TimeSpan.FromSeconds(5), CancellationToken.None))!;
            False(S682Wait(client.Hello("Claude", null, null, CancellationToken.None)), "it must still pair");
            True(ai.TurnOff(), "turned off");
            Pump(() => !S634Pipe(pipe) && S634Pipe(AiBell.PipeFor(pipe)), 10);
            True(S682Wait(client.Call("leaf_scope", [], CancellationToken.None).ContinueWith(t => t.IsFaulted || t.Result.Error)), "cut off at once");
            True(ai.SetBell(false), "the bell off");
            Pump(() => !S634Pipe(AiBell.PipeFor(pipe)), 10);
            ai.SetBell(true);
            Pump(() => S634Pipe(AiBell.PipeFor(pipe)), 10);
            S682Wait(client.DisposeAsync().AsTask().ContinueWith(_ => true));
        }
        finally { ai.Dispose(); }
        Pump(() => !S634Pipe(AiBell.PipeFor(pipe)), 10);
    }

    /// <summary>T749 (G2 A): after 取消 the same program is not asked about for 10 minutes; 不要再問 for good (and 可以再問 undoes it); no answer
    /// in time counts as 取消; for all programs together at most 3 windows in 10 minutes.</summary>
    [SupportedOSPlatform("windows")]
    private static void T749Asking()
    {
        var clock = new S682Clock();
        var (ai, _, settings, _, _) = S682cAi(clock, TimeSpan.FromMilliseconds(200));
        var shown = new List<string>();
        var answer = AiAllowAnswer.No;
        ai.AskAllow = (kind, name, _) => { shown.Add(kind + ":" + name); return Task.FromResult(answer); };
        void Settle() => Pump(() => ai.Waiting.Count == 0, 5);
        try
        {
            Eq(AiBellAnswer.Waiting, ai.Ring("Codex", true), "asked");
            Settle();
            Eq("Program:Codex", string.Join(",", shown), "the window, with its name");
            False(ai.On, "取消: nothing is on");
            Eq(AiBellAnswer.Refused, ai.Ring("codex", true), "not again now (whatever its capitals)");
            clock.Now += TimeSpan.FromMinutes(9.9);
            Eq(AiBellAnswer.Refused, ai.Ring("Codex", true), "nor after 9.9 minutes");
            clock.Now += TimeSpan.FromMinutes(0.2);
            answer = AiAllowAnswer.Never;
            Eq(AiBellAnswer.Waiting, ai.Ring("Codex", true), "after 10 minutes again");
            Settle();
            Eq("Codex", string.Join(",", settings.LoadAiNeverAsk()), "不要再問 is kept");
            clock.Now += TimeSpan.FromDays(3);
            Eq(AiBellAnswer.Refused, ai.Ring("CODEX", true), "never again");
            True(ai.AskAgain("Codex"), "可以再問");
            answer = AiAllowAnswer.No;
            Eq(AiBellAnswer.Waiting, ai.Ring("Codex", true), "asked again");
            Settle();
            ai.AskAllow = async (_, name, cancel) => { shown.Add("Slow:" + name); await Task.Delay(Timeout.Infinite, cancel); return AiAllowAnswer.Yes; };
            Eq(AiBellAnswer.Waiting, ai.Ring("Slow one", true), "one the person does not answer");
            Settle();
            False(ai.On, "no answer: nothing is on");
            Eq(AiBellAnswer.Refused, ai.Ring("Slow one", true), "and it counts as 取消");
            Eq(AiBellAnswer.Waiting, ai.Ring("Third", true), "the third in 10 minutes");
            Settle();
            int before = shown.Count;
            Eq(AiBellAnswer.Refused, ai.Ring("Another name", true), "a program that changes its name cannot go on: at most 3 in 10 minutes");
            Pump(() => true);
            Eq(before, shown.Count, "no window for it");
            clock.Now += TimeSpan.FromMinutes(10);
            Eq(AiBellAnswer.Waiting, ai.Ring("Another name", true), "10 minutes later it may");
            Settle();
        }
        finally { ai.Dispose(); }
    }

    /// <summary>T750 (spec 9.2): the small window: 允許 is not the default button, cannot be pressed in the first second, and only a key or the
    /// mouse presses it (another program's press through Windows' accessibility does nothing); Enter typed as it comes up answers nothing,
    /// later it is 取消; 不要再問 only for a program.</summary>
    [SupportedOSPlatform("windows")]
    private static void T750SmallWindow()
    {
        var owner = new Window { Width = 800, Height = 600 };
        owner.Show();
        string T(string k) => ShellText.ZhTable.TryGetValue(k, out var v) ? v : k;
        var prefs = new UiPrefs(null, () => false);
        (Window Small, Task<AiAllowAnswer> Answer) Ask(AiAllowKind kind)
        {
            var t = AiAllowDialog.Ask(owner, kind, "Codex CLI", T, prefs, false, CancellationToken.None);
            Pump(() => S682cSmall() is not null, 5);
            return (S682cSmall()!, t);
        }
        try
        {
            var (small, answer) = Ask(AiAllowKind.Program);
            var yes = Named<Button>(small, AiAllowDialog.Yes);
            var no = Named<Button>(small, AiAllowDialog.No);
            True(!yes.IsDefault && no.IsDefault && no.IsCancel, "取消 is the default");
            True(small.Topmost && Named<TextBlock>(small, AiAllowDialog.Heading).Text!.Contains("Codex CLI", StringComparison.Ordinal), "above the other program, with its name");
            False(yes.IsEnabled, "允許 cannot be pressed yet");
            Press(small, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            Press(small, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            True(small.IsVisible && !answer.IsCompleted, "a key typed as it comes up answers nothing");
            var since = System.Diagnostics.Stopwatch.StartNew();
            Pump(() => yes.IsEnabled, 5);
            True(since.Elapsed > TimeSpan.FromMilliseconds(500), "about a second");
            yes.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => true);
            True(small.IsVisible && Named<TextBlock>(small, AiAllowDialog.Hint).IsVisible, "a press that is not the person's: nothing, and it says so");
            yes.Focus();
            Press(small, Avalonia.Input.Key.Space, PhysicalKey.Space);
            Pump(() => answer.IsCompleted, 5);
            Eq(AiAllowAnswer.Yes, answer.Result, "Space on 允許");

            (small, answer) = Ask(AiAllowKind.Program);
            Pump(() => Named<Button>(small!, AiAllowDialog.Yes).IsEnabled, 5);
            small.KeyPress(Avalonia.Input.Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);          // it closes at the press: no release
            Pump(() => answer.IsCompleted, 5);
            Eq(AiAllowAnswer.No, answer.Result, "Enter is 取消");

            (small, answer) = Ask(AiAllowKind.Program);
            Pump(() => Named<Button>(small!, AiAllowDialog.Yes).IsEnabled, 5);
            MouseClick(small, Named<Button>(small, AiAllowDialog.Never));
            Pump(() => answer.IsCompleted, 5);
            Eq(AiAllowAnswer.Never, answer.Result, "不要再問這個程式");

            (small, answer) = Ask(AiAllowKind.Manager);
            False(S621Has(small, AiAllowDialog.Never), "no program: no 不要再問");
            small.Close();
            Pump(() => answer.IsCompleted, 5);
            Eq(AiAllowAnswer.No, answer.Result, "closed with ×: 取消");
        }
        finally { owner.Close(); }
    }

    // ------------------------------------------------------------------ T751 the settings follow

    /// <summary>T751 (spec 9.1, F5 A): the person turns AI access on: the small window; 取消: the switch goes back and nothing is saved;
    /// 允許: on and saved; off and on again: not asked again. A program's request allowed: the open settings page follows. The AI task
    /// manager's switch the same; off closes its window at once. 不要再問 is listed with 可以再問.</summary>
    [SupportedOSPlatform("windows")]
    private static void T751Settings()
    {
        var (window, vm, view, pipe, _) = S682Open();
        try
        {
            vm.Ai!.Startup();
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => S621Has(view, AN.Card));
            Named<RadioButton>(view, AN.On).IsChecked = true;
            S682cAllow(AiAllowKind.Access, vm, allow: false);
            Pump(() => Named<RadioButton>(view, AN.Off).IsChecked == true, 5);
            False(vm.Ai.On || vm.Services.Settings.LoadAiPrograms() || S634Pipe(pipe), "取消: nothing changed");
            Named<RadioButton>(view, AN.On).IsChecked = true;
            S682cAllow(AiAllowKind.Access, vm);
            Pump(() => S634Pipe(pipe), 10);
            True(vm.Services.Settings.LoadAiPrograms(), "允許: on and saved");
            Named<RadioButton>(view, AN.Off).IsChecked = true;
            Pump(() => !S634Pipe(pipe), 10);
            Named<RadioButton>(view, AN.On).IsChecked = true;
            Pump(() => S634Pipe(pipe), 10);
            True(S682cSmall() is null, "the second time it is not asked");
            Named<RadioButton>(view, AN.Off).IsChecked = true;
            Pump(() => !S634Pipe(pipe), 10);

            Eq(AiBellAnswer.Waiting, vm.Ai.Ring("Codex", true), "a program asks");
            S682cAllow(AiAllowKind.Program, vm);
            Pump(() => Named<RadioButton>(view, AN.On).IsChecked == true, 5);
            True(vm.Ai.On, "the open settings page follows");
            vm.Ai.TurnOff();
            Pump(() => Named<RadioButton>(view, AN.Off).IsChecked == true, 5);

            True(Named<RadioButton>(view, AN.ManagerOff).IsChecked == true, "the AI task manager is off at first");
            Named<Button>(view, AN.OpenManager).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            S682cAllow(AiAllowKind.Manager, vm, allow: false);
            True(view.AiManager is null && !vm.Services.Settings.LoadAiManager(), "取消: no window");
            Named<Button>(view, AN.OpenManager).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            S682cAllow(AiAllowKind.Manager, vm);
            Pump(() => view.AiManager is { IsVisible: true } && Named<RadioButton>(view, AN.ManagerOn).IsChecked == true, 5);
            True(vm.Services.Settings.LoadAiManager(), "允許: it opens and the switch is on");
            var opened = view.AiManager;
            _ = view.OpenAiManager();
            Pump(() => true);
            True(ReferenceEquals(opened, view.AiManager) && S682cSmall() is null, "again: the same window, not asked");
            Named<RadioButton>(view, AN.ManagerOff).IsChecked = true;
            Pump(() => view.AiManager is null, 5);

            vm.Services.Settings.SaveAiNeverAsk(["Codex"]);
            vm.Ai.SetBell(false);
            Pump(() => S621Has(view, AN.AskAgain(0)) && Named<CheckBox>(view, AN.Bell).IsChecked == false, 5);
            Named<Button>(view, AN.AskAgain(0)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => !S621Has(view, AN.AskAgain(0)), 5);
            Eq(0, vm.Services.Settings.LoadAiNeverAsk().Count, "可以再問");
        }
        finally { Close(window, vm); }
        False(S634Pipe(AiBell.PipeFor(pipe)), "closed: no bell");
    }

    // ------------------------------------------------------------------ T752 the window

    /// <summary>T752 (spec 1): two groups with their numbers; unfolding a line with the mouse or → shows since when, the folder, today; it stays
    /// unfolded, focused and the same control when the values change; sorting by a column and back; 較少詳細資料 has only name and state; its place
    /// is remembered; only its own program's record; nothing here ends a program; English too.</summary>
    [SupportedOSPlatform("windows")]
    private static void T752Manager()
    {
        var (ai, desk, settings, _, folder) = S682cAi();
        var lang = new[] { false };
        string T(string k) => (lang[0] ? ShellText.English : ShellText.ZhTable).TryGetValue(k, out var v) ? v : k;
        var store = new AiLinkStore(folder);
        store.Save([new AiPairing(Guid.NewGuid(), "Codex", new AiScope([@"C:\work\demo"]), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)]);
        store.Record(DateTimeOffset.UtcNow, "Codex", "leaf_read_file", @"C:\work\demo\README.md", "ok");
        store.Record(DateTimeOffset.UtcNow, "Other", "leaf_now", "", "ok");
        AiSeen Look(double claude, double codex) => new([S682cProgram("claude-desktop", "Claude", cpu: claude, memory: 800L << 20, dock: true), S682cProgram("vscode", "VS Code", cpu: 0.4, memory: 610L << 20),
            S682cProgram("codex-cli", "Codex CLI", true, cpu: codex, pair: "Codex"), S682cProgram("gemini-cli", "Gemini CLI", true, 0), S682cProgram(AiManagerWindow.LeafModel, "x", count: 0)], _ => null);
        desk.Seen = Look(0, 6);
        bool how = false;
        AiManagerWindow Make() => new(ai, settings, new UiPrefs(null, () => false), T, lang[0], () => how = true);
        var w = Make();
        w.Show();
        try
        {
            Pump(() => S621Has(w, MN.Row("codex-cli")), 10);
            Eq("應用程式 (3)|命令列 CLI (2)", Named<TextBlock>(w, MN.Group(AiManagerGroup.Apps)).Text + "|" + Named<TextBlock>(w, MN.Group(AiManagerGroup.Cli)).Text, "two groups");
            Eq("執行中|閒置|已離線|已配對|沒配對", string.Join("|", Named<TextBlock>(w, MN.State("codex-cli")).Text, Named<TextBlock>(w, MN.State("claude-desktop")).Text, Named<TextBlock>(w, MN.State("gemini-cli")).Text,
                Named<TextBlock>(w, MN.Leaf("codex-cli")).Text, Named<TextBlock>(w, MN.Leaf("claude-desktop")).Text), "states");
            Eq("Leaf 的模型", Named<TextBlock>(w, MN.Name(AiManagerWindow.LeafModel)).Text, "Leaf Studio's own model");
            string Order() => string.Join(",", w.GetVisualDescendantsOf<AiManagerLine>().Select(l => l.Key));
            const string usual = "claude-desktop,vscode," + AiManagerWindow.LeafModel + ",codex-cli,gemini-cli";
            Eq(usual, Order(), "by state, then by name");
            MouseClick(w, Named<Button>(w, MN.Row("codex-cli")));
            var line = w.GetVisualDescendantsOf<AiManagerLine>().Single(l => l.Key == "codex-cli");
            True(line.Open, "unfolded with a click");
            string Detail(string part) => Named<TextBlock>(w, MN.Detail("codex-cli", part)).Text!;
            Pump(() => Detail("today").Length > 0, 5);
            True(Detail("started").Contains("1 小時 20 分", StringComparison.Ordinal), "running for: " + Detail("started"));
            Eq(@"C:\work\demo（最近讀的）", Detail("folder"), "the folder it read last");
            True(Detail("last").Contains("讀檔案", StringComparison.Ordinal) && Detail("last").Contains("README.md", StringComparison.Ordinal), "the last call: " + Detail("last"));
            Eq("呼叫 1 次，被拒 0 次", Detail("today"), "today");
            S682cUnfold(w, "claude-desktop");
            Eq("不知道（沒有連到 Leaf）", Named<TextBlock>(w, MN.Detail("claude-desktop", "folder")).Text, "not connected: not guessed");
            False(S621Has(w, MN.Button("claude-desktop", "pause")), "nothing to pause (S6.83; was: nothing to disconnect)");
            Named<Button>(w, MN.Button("claude-desktop", "how")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            True(how, "怎麼接");
            Named<Button>(w, MN.Button("claude-desktop", "dock")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => S621Has(w, MN.Undock) && Named<Button>(w, MN.Undock).IsEffectivelyVisible, 5);
            Named<Button>(w, MN.Undock).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => desk.Docked is null && !Named<Button>(w, MN.Undock).IsEffectivelyVisible, 5);

            Named<Button>(w, MN.Row("codex-cli")).Focus();
            int looks = w.Looks;
            desk.Seen = Look(12, 0);
            Pump(() => w.Looks > looks && Named<TextBlock>(w, MN.State("claude-desktop")).Text == "執行中", 10);
            True(ReferenceEquals(line, w.GetVisualDescendantsOf<AiManagerLine>().Single(l => l.Key == "codex-cli")) && line.Open, "looked at again: still unfolded");
            True(Named<Button>(w, MN.Row("codex-cli")).IsFocused, "and still focused");
            Press(w, Avalonia.Input.Key.Left, PhysicalKey.ArrowLeft);
            False(line.Open, "← folds");
            Press(w, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            True(line.Open, "→ unfolds");
            Press(w, Avalonia.Input.Key.Down, PhysicalKey.ArrowDown);
            True(Named<Button>(w, MN.Row("gemini-cli")).IsFocused, "↓ the next line");

            void Sort(string c) => Named<Button>(w, MN.Sort(c)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Sort("name");
            Sort("name");
            Eq("vscode," + AiManagerWindow.LeafModel + ",claude-desktop,gemini-cli,codex-cli", Order(), "by name, the other way");
            Sort("name");
            Eq(usual, Order(), "a third time: as before");
            Sort("memory");
            True(Order().StartsWith("claude-desktop,vscode", StringComparison.Ordinal), "the most memory first");
            Sort("memory");
            True(Order().StartsWith(AiManagerWindow.LeafModel, StringComparison.Ordinal), "then the least");
            Sort("memory");

            Named<Button>(w, MN.Button("codex-cli", "log")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => S621Has(w, MN.Log) && Named<TextBlock>(w, MN.Log).Text is { } text && text.Contains("README.md", StringComparison.Ordinal) && !text.Contains("Other", StringComparison.Ordinal), 5);
            Named<Button>(w, MN.LogAll).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => Named<TextBlock>(w, MN.Log).Text!.Contains("Other", StringComparison.Ordinal), 5);

            Named<Button>(w, MN.Compact).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => S621Has(w, MN.Row("codex-cli")), 5);
            True(w.Compact && !Named<TextBlock>(w, MN.Leaf("codex-cli")).IsVisible && !line.Open && !Named<Button>(w, MN.Sort("cpu")).IsVisible, "較少詳細資料: name and state only");
            Eq("更多詳細資料", (string?)ToolTip.GetTip(Named<Button>(w, MN.Compact)), "the button says what comes next");
            lang[0] = true;
            w.Rebuild(true);
            Pump(() => S621Has(w, MN.Group(AiManagerGroup.Cli)), 5);
            Eq("Command line (CLI) (2)", Named<TextBlock>(w, MN.Group(AiManagerGroup.Cli)).Text, "another language at once");
            True(w.Compact, "still 較少詳細資料");
            (w.Width, w.Height) = (640, 400);
            Pump(() => Math.Abs(w.ClientSize.Width - 640) < 1, 5);
            False(string.Join("\n", w.GetVisualDescendantsText()).Contains("node_modules", StringComparison.Ordinal), "no command line on the screen");
        }
        finally { w.Close(); }
        int after = w.Looks;
        Thread.Sleep(2300);
        Pump(() => true);
        Eq(after, w.Looks, "closed: it looks no more");
        var again = Make();
        again.Show();
        try
        {
            Pump(() => Math.Abs(again.ClientSize.Width - 640) < 1 && Math.Abs(again.ClientSize.Height - 400) < 1, 5);
            True(again.Compact, "opened as it was closed");
        }
        finally
        {
            again.Close();
            ai.Dispose();
        }
        settings.SaveAiManagerWindow([50000, 50000, 640, 400, 0, 0]);
        var (ai2, _, _, _, _) = S682cAi();
        var lost = new AiManagerWindow(ai2, settings, new UiPrefs(null, () => false), T, false, () => { });
        False(lost.Position.X == 50000, "a place that is on no screen any more is not used");
        ai2.Dispose();
    }

    // ------------------------------------------------------------------ T753 the icon

    /// <summary>T753 (F1, F2 A): the button is on the bar on every page; still at first; while a program reads it pulses, with 介面動畫 off it
    /// only changes its colour; a number while something waits for the person.</summary>
    [SupportedOSPlatform("windows")]
    private static void T753Icon()
    {
        var plain = Open(Services(NotesEnv([], out _), NewDir("s682c-plain")));
        False(S621Has(plain.View, AiManagerIcon.Button), "no button without a pipe and a folder");
        Close(plain.Window, plain.Vm);
        var (window, vm, view, pipe, _) = S682Open();
        string folder = NewDir("s682c-icon");
        try
        {
            vm.Prefs.Animations = ShellSettings.AnimationsOn;
            foreach (string page in new[] { ShellViewModel.Home, ShellViewModel.WorkbenchKey, ShellViewModel.SettingsKey })
            {
                vm.Navigate(page);
                Pump(() => Named<Button>(view, AiManagerIcon.Button).IsEffectivelyVisible, 5);
            }
            var icon = view.GetVisualDescendantsOf<AiManagerIcon>().Single();
            False(icon.Pulsing || icon.Reading || Named<Border>(view, AiManagerIcon.Badge).IsVisible, "still while nothing happens");
            vm.Ai!.SetOn(true);
            var hold = new TaskCompletionSource<IReadOnlyList<string>?>();
            vm.Ai.AskPerson = (_, _, _, _) => hold.Task;
            var client = S682Wait(AiLinkClient.Connect(pipe, TimeSpan.FromSeconds(5), CancellationToken.None))!;
            False(S682Wait(client.Hello("Cursor", null, null, CancellationToken.None)), "not paired");
            var pair = client.Pair("Cursor", "1234", CancellationToken.None);
            Pump(() => Named<Border>(view, AiManagerIcon.Badge).IsVisible, 5);
            True(((string)ToolTip.GetTip(Named<Button>(view, AiManagerIcon.Button))!).Contains(string.Format(System.Globalization.CultureInfo.InvariantCulture, vm.T("ai.icon.waiting"), 1), StringComparison.Ordinal), "one waits, and it says so");
            hold.SetResult([folder]);
            Pump(() => pair.IsCompleted && !Named<Border>(view, AiManagerIcon.Badge).IsVisible, 5);
            var call = client.Call("leaf_scope", [], CancellationToken.None);
            Pump(() => call.IsCompleted && icon.Pulsing, 5);
            vm.Prefs.Animations = ShellSettings.AnimationsOff;
            Pump(() => !icon.Pulsing, 2);
            True(icon.Reading, "介面動畫 off: it does not move, only its colour");
            Pump(() => !icon.Reading, 10);
            S682Wait(client.DisposeAsync().AsTask().ContinueWith(_ => true));
        }
        finally { Close(window, vm); }
    }

    // ------------------------------------------------------------------ T754 the real program asks

    /// <summary>T754 (spec 9.2, 9.3): Leaf Studio.exe --mcp-stdio, the real program, while AI access is off: a tool says that it is off and what
    /// to do, and no window comes; leaf_request_access makes the person be asked; there is no tool to allow or turn on; after 允許 it must pair;
    /// after 取消 it is told not to go on.</summary>
    [SupportedOSPlatform("windows")]
    private static void T754McpAsks()
    {
        string exe = Path.Combine(_repo, "app", "Shell.Desktop", "bin", "Release", "net10.0", "Leaf Studio.exe"), kit = NewDir("s682c-kit"), pipe = AiPrograms.PipeFor(kit);
        var settings = Services(NotesEnv([], out _), NewDir("s682c-mcp")).Settings;
        var ai = new AiPrograms(settings, NewDir("s682c-mcpdata"), pipe, new S682cDesk(), []);
        var asked = new List<string>();
        var answer = AiAllowAnswer.No;
        ai.AskAllow = (_, name, _) => { asked.Add(name); return Task.FromResult(answer); };
        ai.AskPerson = (_, _, _, _) => { asked.Add("pair"); return Task.FromResult<IReadOnlyList<string>?>(null); };
        ai.Startup();
        try
        {
            Pump(() => S634Pipe(AiBell.PipeFor(pipe)), 10);
            using var mcp = new S682Mcp(exe, kit, "Codex");
            (string Text, bool Error) Call(string tool)
            {
                var t = Task.Run(() => mcp.Call(tool));
                Pump(() => t.IsCompleted, 30);
                return t.Result;
            }
            var init = mcp.Ask("initialize");
            True(((string)init["result"]!["instructions"]!).Contains(AiLinkContract.RequestTool, StringComparison.Ordinal), "it is told how to ask");
            var names = mcp.Ask("tools/list")["result"]!["tools"]!.AsArray().Select(t => (string)t!["name"]!).ToList();
            True(names.Contains(AiLinkContract.RequestTool) && !names.Any(n => n.Contains("allow", StringComparison.Ordinal) || n.Contains("enable", StringComparison.Ordinal) || n.Contains("turn", StringComparison.Ordinal)), "it can ask, not allow");
            var off = Call("leaf_scope");
            True(off.Error && off.Text.Contains("AI access is off", StringComparison.Ordinal) && off.Text.Contains(AiLinkContract.RequestTool, StringComparison.Ordinal), "off: " + off.Text);
            Eq(0, asked.Count, "a tool that is not the request brings no window");
            True(Call(AiLinkContract.RequestTool).Text.Contains("asking the person", StringComparison.Ordinal), "the person is asked");
            Pump(() => asked.Count == 1 && ai.Waiting.Count == 0, 5);
            Eq("Codex", asked[0], "with its name");
            var refused = Call(AiLinkContract.RequestTool);
            True(refused.Text.Contains("did not allow", StringComparison.Ordinal) && asked.Count == 1, "after 取消: told so, no second window");
            True(ai.TurnOn() is { } on && Pumped(on) is false, "the person's own first turning on asks too (取消 here)");
            answer = AiAllowAnswer.Yes;
            True(Pumped(ai.TurnOn()), "允許");
            Pump(() => S634Pipe(pipe), 10);
            True(Call("leaf_scope").Text.Contains("Not paired yet", StringComparison.Ordinal), "on: the pairing code still follows");
            mcp.End();
        }
        finally { ai.Dispose(); }

        static bool Pumped(Task<bool> t)
        {
            Pump(() => t.IsCompleted, 5);
            return t.Result;
        }
    }

    /// <summary>T755 (found by the manual check, 2026-12-24): a folder's path is shown whole, its "_" too; a program whose process is not
    /// known does not claim 0 processes.</summary>
    [SupportedOSPlatform("windows")]
    private static void T755ShownAsIs()
    {
        string T(string k) => ShellText.ZhTable.TryGetValue(k, out var v) ? v : k;
        const string path = @"C:\work_1\2026_01\demo";
        var owner = new Window { Width = 800, Height = 600 };
        owner.Show();
        Window? dialog = null;
        void Seen(Window w) => dialog = w;
        AiPairDialog.Opened += Seen;
        try
        {
            var chosen = AiPairDialog.Choose(owner, "x", null, [path], [path], T, new UiPrefs(null, () => false), false, CancellationToken.None);
            Pump(() => dialog is { IsVisible: true }, 5);
            Pump(() => dialog!.GetVisualDescendantsText().Contains(path), 5);
            Named<Button>(dialog!, AiPairDialog.Allow).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => chosen.IsCompleted, 5);
            Eq(path, chosen.Result!.Single(), "and given as it is");
        }
        finally
        {
            AiPairDialog.Opened -= Seen;
            owner.Close();
        }
        var (ai, _, settings, _, folder) = S682cAi();
        var pairing = new AiPairing(Guid.NewGuid(), "Something", new AiScope([]), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        new AiLinkStore(folder).Save([pairing]);
        var window = new AiManagerWindow(ai, settings, new UiPrefs(null, () => false), T, false, () => { });
        window.Show();
        try
        {
            string key = pairing.Id.ToString("N");
            S682cUnfold(window, key);
            Eq("—", Named<TextBlock>(window, MN.Detail(key, "count")).Text, "not known, not 0");
        }
        finally
        {
            window.Close();
            ai.Dispose();
        }
    }

    /// <summary>T756 (found by the full suite, 2026-12-24; the fault is of S6.38): 採用 on a picture of Leaf Chat: as long as the page still
    /// shows the picture it is not given back, so a frame drawn just then does not fail; after that it is.</summary>
    [SupportedOSPlatform("windows")]
    private static void T756PictureLetGo()
    {
        var (leaf, a, _, _, _) = S634World();
        var (window, vm, view, pipe, _) = S634Open(leaf, opened: []);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            S635Allow(vm, a);
            var sent = S638Send(chat, a, S638Picture(300, 200, SkiaSharp.SKEncodedImageFormat.Png), "image/png");
            var id = S638Save(chat, a, "圖.png", "image/png", sent.Id!);
            Pump(() => vm.Chat.ToDecide == 1);
            vm.ShowProjectItem(a.Value, "artifact", id);
            Pump(() => vm.Projects is { Busy: false, Content: { } c } && c.Artifacts.Any(x => x.Id.Value == id));
            _ = vm.Projects!.OpenArtifact(vm.Projects.Content!.Artifacts.Single(x => x.Id.Value == id));
            Pump(() => vm.Projects is { Busy: false, ShowsViewed: true, ViewedPicture: not null } && S621Has(view, PN.ViewerPicture));
            var p = vm.Projects!;
            var bitmap = p.ViewedPicture!;
            var image = Named<Image>(view, PN.ViewerPicture);
            True(ReferenceEquals(bitmap, image.Source), "on the page");
            bool Gone()
            {
                try { return bitmap.Size.Width < 0; }
                catch (ObjectDisposedException) { return true; }
            }
            p.ClearViewed();          // what 採用 does first; the page follows only after the decision is written
            image.InvalidateVisual();
            Pump(() => true);          // a frame drawn in between
            True(ReferenceEquals(bitmap, image.Source) && !Gone(), "not given back while it is still shown");
            p.CloseViewed();
            Pump(() => image.Source is null, 5);
            True(Gone(), "given back after");
        }
        finally { Close(window, vm); }
    }
}
