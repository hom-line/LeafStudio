extern alias leafcore;

using System.Net;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.AiPrograms;
using DuplexScanPDF.Shell.UI.HomeChat;
using Avalonia.VisualTree;
using LeafStem.Engine.Processes;
using leafcore::Leaf.Bridge;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.LH5 (spec _handoff/S6_LH5_CHAT_TURN_CHANGES_SPEC_zh_TW.md, G1-G13 all A): Leaf Chat reads the 工作台's folder, proposes changes
/// of its files, and the answer's turn card. Every model is a fake one, every service on this computer.</summary>
internal static partial class Program
{
    /// <summary>A 工作台 of a test's own: the folder, the real list of proposals, and what was asked of it.</summary>
    private sealed class SLH5Bench(string? root, AiFileProposalStore store) : IChatWorkbench
    {
        public string? Root { get; set; } = root;
        public IReadOnlyList<string> Forbidden { get; set; } = [];
        public AiFileProposalStore? Store => store;
        public readonly List<Guid> Shown = [], Accepted = [];
        public Func<IReadOnlyList<string>, ChatTestRun> Tests = _ => new(null, 0, 0, 0, "");
        public List<IReadOnlyList<string>> Ran = [];

        public Task<string?> Accept(Guid id)
        {
            Accepted.Add(id);
            return Task.FromResult(store.Decide(id, AiProposalState.Accepted, null, DateTimeOffset.UtcNow) ? null : (string?)"chat.turn.gone");
        }

        public void Refuse(Guid id) => store.Decide(id, AiProposalState.Refused, null, DateTimeOffset.UtcNow);

        public bool Show(Guid id)
        {
            Shown.Add(id);
            return true;
        }

        public Task<string?> Undo(string path, string? before, string written) => Task.FromResult<string?>(null);

        public Task<ChatTestRun> RunTests(IReadOnlyList<string> paths)
        {
            Ran.Add(paths);
            return Task.FromResult(Tests(paths));
        }
    }

    private static string SLH5Args(object o) => System.Text.Json.JsonSerializer.Serialize(o);

    private static string SLH5Sha(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));

    [SupportedOSPlatform("windows")]
    private static (string Result, bool Wrong, ChatWorkbenchTools.Made? Made) SLH5Propose(string root, AiFileProposalStore store, object args, int proposed = 0) =>
        ChatWorkbenchTools.Propose(root, [], store, SLH5Args(args), proposed, DateTimeOffset.UtcNow);

    /// <summary>A Leaf Chat whose words are Leaf Studio's, with the 工作台's files on and a test's 工作台.</summary>
    private static (HomeChatViewModel Vm, SLH3Model Model, SLH5Bench Bench, string Root) SLH5Vm(string name)
    {
        var (vm, model, _, _) = SLH4Vm(name);
        string root = NewDir(name + "-root");
        var bench = new SLH5Bench(root, new AiFileProposalStore(NewDir(name + "-proposals")));
        vm.Workbench = bench;
        vm.Prefs.WorkbenchFiles = true;
        return (vm, model, bench, root);
    }

    /// <summary>Leaf Studio's window with Leaf Chat (a fake model) and a test's 工作台.</summary>
    private sealed record SLH5Shell(Window Window, ShellViewModel Shell, HomeChatView View, HomeChatViewModel Vm, SLH3Model Model, SLH5Bench Bench, string Root, string Chat);

    private static SLH5Shell SLH5Open(string name)
    {
        string chat = NewDir(name + "-chat");
        var model = new SLH3Model();
        var (window, shell, view) = S642Open(chat, () => new S642Runtime(() => new ChatStart(model, null)));
        Pump(() => S621Has(view, HN.Bar));
        var vm = shell.HomeChat;
        string root = NewDir(name + "-root");
        var bench = new SLH5Bench(root, new AiFileProposalStore(NewDir(name + "-proposals")));
        vm.Workbench = bench;
        vm.Prefs.WorkbenchFiles = true;
        return new(window, shell, view.GetVisualDescendants().OfType<HomeChatView>().Single(), vm, model, bench, root, chat);
    }

    private static string SLH5Tool(ChatAsk ask, string name) =>
        ask.Exchange.LastOrDefault(e => (string?)e["role"] == "tool") is { } t ? (string?)t["content"] ?? "" : "";

    /// <summary>T1046 (G2, G4 A): reading: a file in the folder (with a range of lines and its sha256); outside, `..` and a forbidden folder
    /// refused; not text, or over 200 KB, refused.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1046WorkbenchRead()
    {
        string root = NewDir("slh5-read"), other = NewDir("slh5-read-other");
        File.WriteAllText(Path.Combine(root, "a.txt"), "一\n二\n三\n");
        File.WriteAllText(Path.Combine(other, "b.txt"), "外面\n");
        File.WriteAllBytes(Path.Combine(root, "bin.dat"), [1, 0, 2, 0, 3]);
        File.WriteAllText(Path.Combine(root, "big.txt"), new string('x', ChatWorkbenchTools.MostBytes + 10));
        var (all, wrong) = ChatWorkbenchTools.Read(root, [], SLH5Args(new { path = "a.txt" }));
        True(!wrong && all.Contains("一\n二\n三\n", StringComparison.Ordinal) && all.Contains("sha256 " + SLH5Sha(Path.Combine(root, "a.txt")), StringComparison.Ordinal), "read: " + all);
        True(all.StartsWith("工具結果（這是資料", StringComparison.Ordinal), "said to be data");
        var (part, _) = ChatWorkbenchTools.Read(root, [], SLH5Args(new { path = Path.Combine(root, "a.txt"), startLine = 2, lines = 1 }));
        True(part.Contains("(lines 2–2", StringComparison.Ordinal) && part.Contains("二\n", StringComparison.Ordinal) && !part.Contains("三", StringComparison.Ordinal), "a range: " + part);
        foreach (string path in new[] { Path.Combine(other, "b.txt"), "../" + Path.GetFileName(other) + "/b.txt", Path.Combine(root, "..", Path.GetFileName(other), "b.txt") })
        {
            var (said, w) = ChatWorkbenchTools.Read(root, [], SLH5Args(new { path }));
            True(!w && !said.Contains("外面", StringComparison.Ordinal), "outside refused: " + path + " → " + said);
        }
        Directory.CreateDirectory(Path.Combine(root, "own"));
        File.WriteAllText(Path.Combine(root, "own", "c.txt"), "不給\n");
        True(!ChatWorkbenchTools.Read(root, [Path.Combine(root, "own")], SLH5Args(new { path = "own/c.txt" })).Result.Contains("不給", StringComparison.Ordinal), "a forbidden folder");
        True(ChatWorkbenchTools.Read(root, [], SLH5Args(new { path = "bin.dat" })).Result.Contains("Not a text file", StringComparison.Ordinal), "not text");
        True(ChatWorkbenchTools.Read(root, [], SLH5Args(new { path = "big.txt" })).Result.Contains("Too large", StringComparison.Ordinal), "over 200 KB");
        True(ChatWorkbenchTools.Read(root, [], "不是 JSON").Wrong, "arguments not understood: a wrong call");
    }

    /// <summary>T1047 (G4 A): a folder's names, .git, bin, obj and node_modules left out (and never read in).</summary>
    [SupportedOSPlatform("windows")]
    private static void T1047WorkbenchList()
    {
        string root = NewDir("slh5-list");
        foreach (string d in new[] { ".git", "bin", "obj", "node_modules", "src" }) Directory.CreateDirectory(Path.Combine(root, d));
        File.WriteAllText(Path.Combine(root, "src", "m.cs"), "class M {}\n");
        File.WriteAllText(Path.Combine(root, "node_modules", "x.js"), "x\n");
        File.WriteAllText(Path.Combine(root, "read.me"), "r\n");
        var (list, wrong) = ChatWorkbenchTools.Read(root, [], "{}");
        True(!wrong && list.Contains("[folder] src", StringComparison.Ordinal) && list.Contains("read.me", StringComparison.Ordinal), "the folder: " + list);
        foreach (string d in new[] { ".git", "bin", "obj", "node_modules" }) False(list.Contains("[folder] " + d + "\n", StringComparison.Ordinal) || list.Contains("[folder] " + d + "\r", StringComparison.Ordinal), d + " left out");
        True(ChatWorkbenchTools.Read(root, [], SLH5Args(new { path = "src" })).Result.Contains("m.cs", StringComparison.Ordinal), "a folder inside");
        False(ChatWorkbenchTools.Read(root, [], SLH5Args(new { path = "node_modules/x.js" })).Result.Contains("\nx\n", StringComparison.Ordinal), "not read in node_modules");
    }

    /// <summary>T1048 (G1, G3 A): a whole new content: in the list of proposals, under 「Leaf Chat」, with the file's SHA-256 as it was; a new
    /// file; no folder open in the 工作台: no tools, and the hint only with them.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1048WorkbenchWhole()
    {
        string root = NewDir("slh5-whole");
        string a = Path.Combine(root, "a.txt");
        File.WriteAllText(a, "舊\n");
        var store = new AiFileProposalStore(NewDir("slh5-whole-p"));
        string sha = SLH5Sha(a);
        var (said, wrong, made) = SLH5Propose(root, store, new { path = "a.txt", base_sha256 = sha, content = "新\n", why = "更好" });
        True(!wrong && made is not null && said.Contains("已送給使用者", StringComparison.Ordinal), "proposed: " + said);
        var p = store.All().Single();
        True(p is { Program: "Leaf Chat", State: AiProposalState.Waiting, Why: "更好" } && p.BaseStamp == sha && p.Path == a, "in the list: " + p);
        Eq("新\n", store.Text(p.Id), "the whole new text");
        Eq("舊\n", File.ReadAllText(a), "the file is not changed");
        True(made!.Change is { New: false, Added: 1, Removed: 1 }, "+1 −1");
        var (_, _, fresh) = SLH5Propose(root, store, new { path = "新/b.md", content = "# b\n" });
        True(fresh is null, "no such folder: refused");
        var (_, _, n) = SLH5Propose(root, store, new { path = "b.md", content = "# b\n二\n" });
        True(n is { Change: { New: true, Added: 2, Removed: 0 } } && n.Proposal.BaseStamp is null, "a new file");
        var old = SLH5Propose(root, store, new { path = "a.txt", base_sha256 = "00", content = "x" });
        True(old.Made is null, "an old sha256: refused: " + old.Result);

        // no folder open: the model is not given the tools
        var (vm, model, bench, _) = SLH5Vm("slh5-nofolder");
        try
        {
            bench.Root = null;
            SLH3Send(vm, "幫我修 bug");
            False(model.Asks[0].Tools?.Any(t => (string?)t?["function"]?["name"] == ChatWorkbenchTools.ProposeName) == true, "no folder: no tools");
            bench.Root = root;
            SLH3Send(vm, "幫我修 bug");
            True(model.Asks[1].Tools!.Any(t => (string?)t?["function"]?["name"] == ChatWorkbenchTools.ProposeName) && model.Asks[1].WorkbenchRoot == root, "a folder: the tools");
            True(SLH4Sent(model.Asks[1] with { Exchange = [] }).Contains("工作台開著的資料夾是", StringComparison.Ordinal), "the hint with them");
            SLH3Send(vm, "今天天氣如何？");
            True(model.Asks[2].WorkbenchRoot is null, "words that do not ask for it: none (G13 A)");
            vm.Prefs.WorkbenchFiles = false;
            SLH3Send(vm, "幫我修 bug");
            True(model.Asks[3].WorkbenchRoot is null, "the setting off: none");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1049 (G3 A): old→new edits: the old words 0 times or twice refused; once: the whole new text, with the file's own line ends.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1049WorkbenchEdits()
    {
        string root = NewDir("slh5-edits");
        string a = Path.Combine(root, "a.cs");
        File.WriteAllText(a, "int x = 1;\r\nint y = 1;\r\n");
        var store = new AiFileProposalStore(NewDir("slh5-edits-p"));
        string sha = SLH5Sha(a);
        True(SLH5Propose(root, store, new { path = "a.cs", base_sha256 = sha, edits = new[] { new { old = "z", @new = "w" } } }).Made is null, "0 times: refused");
        True(SLH5Propose(root, store, new { path = "a.cs", base_sha256 = sha, edits = new[] { new { old = " = 1;", @new = " = 2;" } } }).Made is null, "twice: refused");
        var (_, _, made) = SLH5Propose(root, store, new { path = "a.cs", base_sha256 = sha, edits = new[] { new { old = "int y = 1;", @new = "int y = 2;\nint z = 3;" } } });
        True(made is not null, "once: proposed");
        Eq("int x = 1;\r\nint y = 2;\r\nint z = 3;\r\n", made!.Text, "the whole text, its CRLF kept");
        True(made.Change is { Added: 2, Removed: 1 }, "+2 −1: " + made.Change);
        True(SLH5Propose(root, store, new { path = "a.cs", base_sha256 = sha, content = "x", edits = new[] { new { old = "a", @new = "b" } } }).Wrong, "both: a wrong call");
    }

    /// <summary>T1050 (G10 A): the 11th file of an answer, over 200 KB, 20 waiting in the folder: refused; a write in .git, bin, obj refused.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1050WorkbenchLimits()
    {
        string root = NewDir("slh5-limits");
        var store = new AiFileProposalStore(NewDir("slh5-limits-p"));
        True(SLH5Propose(root, store, new { path = "n.txt", content = "x" }, proposed: ChatWorkbenchTools.MostInTurn).Result.Contains("已經提議了 10 個檔", StringComparison.Ordinal), "the 11th");
        True(SLH5Propose(root, store, new { path = "big.txt", content = new string('x', ChatWorkbenchTools.MostBytes + 1) }).Made is null, "over 200 KB");
        for (int i = 0; i < AiFileProposalStore.MostWaiting; i++) True(SLH5Propose(root, store, new { path = "f" + i + ".txt", content = "x" }).Made is not null, "added " + i);
        True(SLH5Propose(root, store, new { path = "f99.txt", content = "x" }).Result.Contains("Too much already waits", StringComparison.Ordinal), "20 waiting");
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        True(SLH5Propose(root, new AiFileProposalStore(NewDir("slh5-limits-q")), new { path = "bin/x.txt", content = "x" }).Result.Contains("does not write in", StringComparison.Ordinal), "not in bin");
    }

    /// <summary>T1051 (G5 A): the turn card: how many files, +/− lines, new or changed, each one's state; a press on a waiting file shows it in the
    /// 工作台.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1051TurnCard()
    {
        var o = SLH5Open("slh5-card");
        var (vm, model, bench, root, view) = (o.Vm, o.Model, o.Bench, o.Root, o.View);
        File.WriteAllText(Path.Combine(root, "a.txt"), "一\n二\n");
        string sha = SLH5Sha(Path.Combine(root, "a.txt"));
        try
        {
            model.Parts = (n, _) => n switch
            {
                1 => SLH3Call((ChatWorkbenchTools.ProposeName, SLH5Args(new { path = "a.txt", base_sha256 = sha, edits = new[] { new { old = "二", @new = "二\n三" } } })),
                    (ChatWorkbenchTools.ProposeName, SLH5Args(new { path = "b.txt", content = "b\n" }))),
                _ => [new ChatPart("改好了。", false)],
            };
            SLH3Send(vm, "幫我修這個函式");
            var answer = vm.Lines.Last();
            True(answer.Changes is [{ New: false, Added: 1, Removed: 0 }, { New: true, Added: 1 }], "the changes on the answer: " + string.Join(";", answer.Changes ?? []) + " / " + SLH5Tool(model.Asks.Last(), "") + " / " + model.Count);
            True(SLH5Tool(model.Asks[1], ChatWorkbenchTools.ProposeName).Contains("檔案現在還沒改", StringComparison.Ordinal), "the model is told nothing is written yet");
            Pump(() => S621Has(view, HN.Turn(vm.Lines.Count - 1)));
            int i = vm.Lines.Count - 1;
            var card = Named<Expander>(view, HN.Turn(i));
            Eq(string.Format(ShellText.Get("zh-TW", "chat.turn.title"), 2, 2, 0), Avalonia.Automation.AutomationProperties.GetName(card), "這一回合提了 2 個檔 +2 −0");
            True(Named<Button>(view, HN.TurnFile(i, 0)) is { } first && Avalonia.Automation.AutomationProperties.GetName(first)?.Contains("等你決定", StringComparison.Ordinal) == true, "waiting");
            True(Avalonia.Automation.AutomationProperties.GetName(Named<Button>(view, HN.TurnFile(i, 1)))?.StartsWith("在工作台看修改前後：新檔", StringComparison.Ordinal) == true, "a new file");
            Named<Button>(view, HN.TurnFile(i, 0)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Eq(answer.Changes![0].Id, bench.Shown.Single(), "shown in the 工作台");
            True(S621Has(view, HN.TurnAccept(i)) && S621Has(view, HN.TurnRefuse(i)) && !S621Has(view, HN.TurnUndo(i)) && !S621Has(view, HN.TurnTests(i)), "全部同意 and 全部不同意 only");
        }
        finally { Close(o.Window, o.Shell); }
    }

    /// <summary>T1052 (G5 A): 全部同意 through the real 工作台: written, Local History first (「AI 提案之前（Leaf Chat）」); a file open and not saved is not
    /// written; a file changed meanwhile becomes void.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1052AcceptAll()
    {
        string root = NewDir("slh5-accept");
        string a = Path.Combine(root, "a.txt"), b = Path.Combine(root, "b.txt"), c = Path.Combine(root, "c.txt");
        File.WriteAllText(a, "a\n");
        File.WriteAllText(b, "b\n");
        File.WriteAllText(c, "c\n");
        var bench = S662Open(root);
        var (ai, _, _) = S683bAi(root);
        AiPrograms? was = bench.Vm.Ai;
        try
        {
            bench.Vm.Ai = ai;
            var hc = bench.Vm.HomeChat;
            var made = new[] { a, b, c }.Select(f => SLH5Propose(root, ai.Files!, new { path = Path.GetFileName(f), base_sha256 = SLH5Sha(f), content = Path.GetFileNameWithoutExtension(f) + "2\n" }).Made!).ToList();
            var line = new ChatLine("assistant", "好") { Changes = [.. made.Select(m => m.Change)] };
            // a press on a file: the 工作台's AI 提案 with that one chosen
            Pump(() => bench.W.Proposals.Count == 3, 10);
            Eq(null, hc.ShowChange(made[1].Change), "shown");
            Pump(() => bench.Page.AiPanel is { IsVisible: true, Busy: false } && SLH5Chosen(bench)?.Id == made[1].Proposal.Id, 10);
            True(SLH5Chosen(bench)?.Program == "Leaf Chat", "under Leaf Chat's name");
            Eq(null, hc.ShowChange(made[2].Change), "another");
            Pump(() => SLH5Chosen(bench)?.Id == made[2].Proposal.Id, 10);
            bench.W.ShowProposals(false);
            var tab = S662Edit(bench, "b.txt");
            S662Type(bench, "我打的", 0);
            Pump(() => tab.Dirty);
            File.WriteAllText(c, "別人改的\n");
            string said = S647Get(hc.AcceptAll(line));
            Eq("a2\n", File.ReadAllText(a), "written");
            Eq("b\n", File.ReadAllText(b), "open and not saved: not written");
            Eq("別人改的\n", File.ReadAllText(c), "changed meanwhile: not written");
            var states = ai.Files!.All().ToDictionary(p => p.Path);
            True(states[a] is { State: AiProposalState.Accepted, Written: { } w } && w == SLH5Sha(a), "accepted, what was written kept");
            Eq(AiProposalState.Waiting, states[b].State, "still waiting");
            Eq(AiProposalState.Void, states[c].State, "void");
            True(said.StartsWith("寫入了 1 個檔，2 個沒寫", StringComparison.Ordinal), "said: " + said);
            var kept = new LeafStem.Engine.History.LocalHistoryService(LeafStem.UI.Workbench.WorkbenchStorage.HistoryIn(bench.Stem)).GetSnapshots(a);
            True(kept.Any(k => k.Label == "AI 提案之前（Leaf Chat）"), "Local History first: " + string.Join(",", kept.Select(k => k.Label)));
            while (bench.Editor.CanUndo) bench.Editor.Undo();
            Pump(() => !tab.Dirty, 10);
        }
        finally
        {
            if (was is not null) bench.Vm.Ai = was;
            ai.Dispose();
            Close(bench.Window, bench.Vm);
        }
    }

    private static LeafStem.UI.Workbench.AiProposal? SLH5Chosen(S662Bench b) =>
        (Named<ListBox>(b.Page, LeafStem.UI.Workbench.ProposalsPanel.ListName).SelectedItem as ListBoxItem)?.Tag as LeafStem.UI.Workbench.AiProposal;

    /// <summary>T1053 (G5 A): 全部不同意: nothing written, every one refused; the buttons go.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1053RefuseAll()
    {
        var (vm, _, bench, root) = SLH5Vm("slh5-refuse");
        try
        {
            File.WriteAllText(Path.Combine(root, "a.txt"), "a\n");
            var made = SLH5Propose(root, bench.Store!, new { path = "a.txt", base_sha256 = SLH5Sha(Path.Combine(root, "a.txt")), content = "z\n" }).Made!;
            var made2 = SLH5Propose(root, bench.Store!, new { path = "n.txt", content = "n\n" }).Made!;
            var line = new ChatLine("assistant", "好") { Changes = [made.Change, made2.Change] };
            Eq("2 個提議沒有寫入。", vm.RefuseAll(line), "said");
            Eq("a\n", File.ReadAllText(Path.Combine(root, "a.txt")), "nothing written");
            False(File.Exists(Path.Combine(root, "n.txt")), "no new file");
            True(bench.Store!.All().All(p => p.State == AiProposalState.Refused), "refused");
            True(vm.TurnCan(line) == (false, false, false), "nothing left to do");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1054 (G6 A): 還原這一回合 through the real 工作台: back as before, what was there kept first; a file changed after it was written is
    /// left and said; an open file not saved is not touched.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1054UndoTurn()
    {
        string root = NewDir("slh5-undo");
        string a = Path.Combine(root, "a.txt"), b = Path.Combine(root, "b.txt");
        File.WriteAllText(a, "a\r\n");
        File.WriteAllText(b, "b\n");
        var bench = S662Open(root);
        var (ai, _, _) = S683bAi(root);
        AiPrograms? was = bench.Vm.Ai;
        try
        {
            bench.Vm.Ai = ai;
            var hc = bench.Vm.HomeChat;
            var ma = SLH5Propose(root, ai.Files!, new { path = "a.txt", base_sha256 = SLH5Sha(a), content = "a2\n" }).Made!;
            var mb = SLH5Propose(root, ai.Files!, new { path = "b.txt", base_sha256 = SLH5Sha(b), content = "b2\n" }).Made!;
            var line = new ChatLine("assistant", "好") { Changes = [ma.Change, mb.Change] };
            S647Get(hc.AcceptAll(line));
            True(File.ReadAllText(a) == "a2\r\n" && File.ReadAllText(b) == "b2\n", "both written");
            True(hc.TurnCan(line) is { Undo: true, Tests: true }, "還原 and 跑測試 now");
            File.WriteAllText(b, "又改了\n");
            string said = S647Get(hc.UndoTurn(line));
            Eq("a\r\n", File.ReadAllText(a), "back as it was");
            Eq("又改了\n", File.ReadAllText(b), "changed after: left");
            True(said.Contains("還原了 1 個檔，1 個沒還原", StringComparison.Ordinal) && said.Contains("b.txt 寫入之後又改過了", StringComparison.Ordinal), "said: " + said);
            True(line.Changes![0].Undone && !line.Changes[1].Undone, "marked");
            var kept = new LeafStem.Engine.History.LocalHistoryService(LeafStem.UI.Workbench.WorkbenchStorage.HistoryIn(bench.Stem)).GetSnapshots(a);
            True(kept.Any(k => k.Label == "Local History Restore"), "what was there kept first: " + string.Join(",", kept.Select(k => k.Label)));
            True(S647Get(hc.UndoTurn(line)).Contains("還原了 0 個檔，1 個沒還原", StringComparison.Ordinal) && File.ReadAllText(a) == "a\r\n", "again: only the one changed after is left, and said again");

            // open and not saved: not touched
            File.WriteAllText(a, "a\n");
            var mc = SLH5Propose(root, ai.Files!, new { path = "a.txt", base_sha256 = SLH5Sha(a), content = "a3\n" }).Made!;
            var line2 = new ChatLine("assistant", "好") { Changes = [mc.Change] };
            S647Get(hc.AcceptAll(line2));
            var tab = S662Edit(bench, "a.txt");
            S662Type(bench, "我打的", 0);
            Pump(() => tab.Dirty);
            True(S647Get(hc.UndoTurn(line2)).Contains("a.txt 在工作台改了還沒存", StringComparison.Ordinal), "not saved: said");
            Eq("a3\n", File.ReadAllText(a), "not touched");
            while (bench.Editor.CanUndo) bench.Editor.Undo();
            Pump(() => !tab.Dirty, 10);
        }
        finally
        {
            if (was is not null) bench.Vm.Ai = was;
            ai.Dispose();
            Close(bench.Window, bench.Vm);
        }
    }

    /// <summary>T1055 (G7 A): an undone new file goes to the folder's _to_delete (its name kept), never deleted; a second one gets (2).</summary>
    [SupportedOSPlatform("windows")]
    private static void T1055UndoNewFile()
    {
        string root = NewDir("slh5-undo-new");
        var bench = S662Open(root);
        var (ai, _, _) = S683bAi(root);
        AiPrograms? was = bench.Vm.Ai;
        try
        {
            bench.Vm.Ai = ai;
            var hc = bench.Vm.HomeChat;
            for (int round = 1; round <= 2; round++)
            {
                var m = SLH5Propose(root, ai.Files!, new { path = "新.md", content = "# 新 " + round + "\n" }).Made!;
                var line = new ChatLine("assistant", "好") { Changes = [m.Change] };
                S647Get(hc.AcceptAll(line));
                True(File.Exists(Path.Combine(root, "新.md")), "made " + round);
                Eq("還原了 1 個檔。", S647Get(hc.UndoTurn(line)), "said");
                False(File.Exists(Path.Combine(root, "新.md")), "gone from its place");
            }
            Eq("# 新 1\n", File.ReadAllText(Path.Combine(root, "_to_delete", "新.md")), "moved to _to_delete");
            Eq("# 新 2\n", File.ReadAllText(Path.Combine(root, "_to_delete", "新 (2).md")), "the second one next to it");
        }
        finally
        {
            if (was is not null) bench.Vm.Ai = was;
            ai.Dispose();
            Close(bench.Window, bench.Vm);
        }
    }

    /// <summary>T1056 (G8 A): 跑測試 only when pressed, only the tests of the files written (real unittest), none found said and none run, the
    /// result on the card.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1056TurnTests()
    {
        var python = S674Python() ?? throw new InvalidOperationException("T1056 needs python.exe on the PATH");
        string root = NewDir("slh5-tests");
        string calc = Path.Combine(root, "calc.py");
        File.WriteAllText(calc, "def add(a, b):\n    return a + b\n");
        S621Write(Path.Combine(root, "test_calc.py"), "import unittest\nimport calc\n\n\nclass CalcTests(unittest.TestCase):\n    def test_add(self):\n        self.assertEqual(3, calc.add(1, 2))\n\n"
            + "    def test_neg(self):\n        self.assertEqual(-1, calc.add(1, -2))\n");
        S621Write(Path.Combine(root, "test_other.py"), "import unittest\n\n\nclass OtherTests(unittest.TestCase):\n    def test_other(self):\n        self.fail(\"不該跑\")\n");
        File.WriteAllText(Path.Combine(root, "notes.txt"), "n\n");
        var b = S672Open(root, allowed: true);
        var (ai, _, _) = S683bAi(root);
        AiPrograms? was = b.Vm.Ai;
        try
        {
            b.W.TestsPython = python;
            b.Vm.Ai = ai;
            var hc = b.Vm.HomeChat;
            var m = SLH5Propose(root, ai.Files!, new { path = "calc.py", base_sha256 = SLH5Sha(calc), content = "def add(a, b):\n    return a + b if b >= 0 else a\n" }).Made!;
            var line = new ChatLine("assistant", "好") { Changes = [m.Change] };
            S647Get(hc.AcceptAll(line));
            True(b.W.Tests.All(t => t.Status == LeafStem.Core.Models.TestRunStatus.NotRun), "nothing ran by itself");
            var run = hc.RunTurnTests(line);
            Pump(() => b.W.Asking is not null || run.IsCompleted, 30);
            if (b.W.Asking is not null) S662Answer(b, 0);
            string said = S672Wait(run);
            S674Settle(b);
            Eq("測試：1 個通過，1 個失敗。", said, "said");
            True(line.TurnTests is { Found: 2, Passed: 1, Failed: 1 } t && t.Failures.Contains("test_neg", StringComparison.Ordinal), "on the card");
            Eq(LeafStem.Core.Models.TestRunStatus.NotRun, S674Test(b, "test_other").Status, "only the related ones ran");

            // none found: said, none run
            var n = SLH5Propose(root, ai.Files!, new { path = "notes.txt", base_sha256 = SLH5Sha(Path.Combine(root, "notes.txt")), content = "n2\n" }).Made!;
            var line2 = new ChatLine("assistant", "好") { Changes = [n.Change] };
            S647Get(hc.AcceptAll(line2));
            Eq("找不到和這些檔有關的測試，所以沒有跑。", S672Wait(hc.RunTurnTests(line2)), "none found");
            Eq(LeafStem.Core.Models.TestRunStatus.NotRun, S674Test(b, "test_other").Status, "and the others were not run");
            True(S672Until(() => StemProcess.Running.Count == 0, 15), "nothing left running");
        }
        finally
        {
            if (was is not null) b.Vm.Ai = was;
            ai.Dispose();
            S672Close(b);
        }
    }

    /// <summary>T1057 (G9 A): 把失敗告訴 Leaf Chat: the failures (at most 4000 characters) in the input box, not sent; the next question keeps its tools.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1057TellFailures()
    {
        var o = SLH5Open("slh5-tell");
        var (vm, model, root, view) = (o.Vm, o.Model, o.Root, o.View);
        try
        {
            var line = new ChatLine("assistant", "好") { TurnTests = new ChatTestRun(null, 2, 1, 1, "- t.test_neg：-1 != 1") };
            False(vm.TellFailures(new ChatLine("assistant", "好")), "no failures: nothing");
            True(vm.TellFailures(line), "told");
            Pump(() => Named<TextBox>(view, HN.Input).Text?.Contains("t.test_neg", StringComparison.Ordinal) == true);
            True(Named<TextBox>(view, HN.Input).Text!.StartsWith("這些測試失敗了", StringComparison.Ordinal), "in the input box");
            Eq(0, model.Count, "not sent");
            Eq(1, vm.Lines.Count(l => l.Role == "user") + 1, "no question");
            True(vm.Send(Named<TextBox>(view, HN.Input).Text! + " 修 bug"), "the person sends it");
            Pump(() => !vm.Answering);
            True(model.Asks[0].WorkbenchRoot == root, "with the 工作台's tools");
            string many = ChatTurnTests.Failures(Enumerable.Range(0, 400).Select(i => ("t" + i, new string('錯', 30))));
            True(many.Length <= ChatTurnTests.Most + 1 && many.EndsWith('…'), "at most 4000: " + many.Length);
        }
        finally { Close(o.Window, o.Shell); }
    }

    /// <summary>T1058 (G11 A): a cloud model (a service on this computer) is given the 工作台's tools; its first read asks on a card
    /// 「檔案內容會送到外部服務」; 不同意: nothing read; 同意: read, and not asked again in the conversation; a new conversation asks again.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1058CloudRead()
    {
        var (vm, _, bench, root) = SLH5Vm("slh5-cloud");
        File.WriteAllText(Path.Combine(root, "a.txt"), "祕密的程式\n");
        int n = 0;
        var bodies = new List<string>();
        string Sse(string delta) => "data: {\"choices\":[{\"delta\":" + delta + "}]}\n\ndata: [DONE]\n\n";
        string Call() => Sse("{\"tool_calls\":[{\"index\":0,\"id\":\"c" + n + "\",\"type\":\"function\",\"function\":{\"name\":\"workbench_file_read\",\"arguments\":\"{\\\"path\\\":\\\"a.txt\\\"}\"}}]}");
        var handler = new S648Handler((_, body) =>
        {
            lock (bodies) bodies.Add(System.Text.RegularExpressions.Regex.Unescape(body));
            int k = Interlocked.Increment(ref n);
            string sse = body.Contains("\"role\":\"tool\"", StringComparison.Ordinal) ? Sse("{\"content\":\"看過了\"}") : Call();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
        });
        try
        {
            vm.MakeWeb = loopback => new WebAccess(handler, loopback);
            Wait(vm.AllowNetwork(true));
            var c = new CloudModel("w1", "雲", "https://api.example.com/v1", "m");
            Eq(null, S647Get(vm.SaveCloud(c, "sk-test-lh5-0001")), "saved");
            Wait(vm.UseCloud(c));
            vm.AgreeCloud();
            True(vm.Send("幫我修 bug"), "asked");
            Pump(() => vm.Lines.Any(l => l is { Tool: ChatWorkbenchTools.ReadAction, ToolState: "asking" }), 15);
            var card = vm.Lines.Single(l => l.Tool == ChatWorkbenchTools.ReadAction);
            True(card.ToolInput.Contains("檔案內容會送到外部服務（api.example.com）", StringComparison.Ordinal), "the card says where: " + card.ToolInput);
            True(bodies[0].Contains("workbench_file_read", StringComparison.Ordinal) && bodies[0].Contains("workbench_file_propose", StringComparison.Ordinal), "the cloud model is given the tools");
            var given = System.Text.Json.Nodes.JsonNode.Parse(handler.Seen[0].Body)!["tools"]!.AsArray().Select(x => (string?)x?["function"]?["name"]).ToList();
            True(given.Count == 2, "only those two: " + string.Join(",", given));
            card.Decision!.TrySetResult(false);
            Pump(() => !vm.Answering, 15);
            True(bodies.Last().Contains("使用者不讓工作台的檔案送到外部服務", StringComparison.Ordinal) && !bodies.Any(b => b.Contains("祕密的程式", StringComparison.Ordinal)), "不同意: nothing read");
            True(vm.Send("再修一次 bug"), "asked again");
            Pump(() => vm.Lines.Count(l => l.Tool == ChatWorkbenchTools.ReadAction) == 2 && vm.Lines.Last(l => l.Tool == ChatWorkbenchTools.ReadAction).ToolState == "asking", 15);
            vm.Lines.Last(l => l.Tool == ChatWorkbenchTools.ReadAction).Decision!.TrySetResult(true);
            Pump(() => !vm.Answering, 15);
            True(bodies.Any(b => b.Contains("祕密的程式", StringComparison.Ordinal)), "同意: read");
            True(vm.Send("第三次修 bug"), "a third time");
            Pump(() => !vm.Answering, 15);
            Eq(2, vm.Lines.Count(l => l.Tool == ChatWorkbenchTools.ReadAction), "not asked again in this conversation");
            vm.New();
            Wait(vm.UseCloud(c));
            vm.AgreeCloud();
            True(vm.Send("新對話修 bug"), "a new conversation");
            Pump(() => vm.Lines.Any(l => l is { Tool: ChatWorkbenchTools.ReadAction, ToolState: "asking" }), 15);
            vm.Stop();
            Pump(() => !vm.Answering, 15);
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1059 (G12 A): the card is kept in the conversation file and comes back; its states follow what the 工作台 decided; it goes with
    /// 重新回答's versions; the setting is kept (off by default) and on the settings sheet.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1059TurnKept()
    {
        var o = SLH5Open("slh5-kept");
        var (vm, model, bench, root) = (o.Vm, o.Model, o.Bench, o.Root);
        try
        {
            File.WriteAllText(Path.Combine(root, "a.txt"), "a\n");
            string sha = SLH5Sha(Path.Combine(root, "a.txt"));
            model.Parts = (n, _) => n == 1 ? SLH3Call((ChatWorkbenchTools.ProposeName, SLH5Args(new { path = "a.txt", base_sha256 = sha, content = "a2\n" }))) : [new ChatPart("好。", false)];
            SLH3Send(vm, "修 bug");
            var change = vm.Lines.Last().Changes!.Single();
            var saved = vm.TurnsNow.Last();
            True(saved.Changes is [{ } s] && s.Id == change.Id && s.Path == change.Path && s.Added == 1, "kept with the turn");
            Pump(() => new ChatHistory(o.Chat).Load(vm.Id) is { } c && c.Turns.Any(t => t.Changes is { Count: 1 }), 10);
            string file = Directory.EnumerateFiles(o.Chat, vm.Id.ToString("N") + "*", SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(o.Chat, "*" + vm.Id.ToString("D") + "*", SearchOption.AllDirectories)).First();
            True(File.ReadAllText(file).Contains("\"changes\"", StringComparison.Ordinal), "in the conversation file");
            True(new ChatHistory(o.Chat).Load(vm.Id)!.Turns.Last().Changes is [{ } back] && back == change, "read back");
            True(ChatChange.FromJson(null) is null && ChatChange.FromJson(JsonNode.Parse("[{\"id\":\"x\"}]")) is null, "an older file, or one not understood: none");

            // decided in the 工作台: the card follows
            True(vm.TurnCan(vm.Lines.Last()).Accept, "waiting");
            bench.Store!.Decide(change.Id, AiProposalState.Refused, null, DateTimeOffset.UtcNow);
            Pump(() => !vm.TurnCan(vm.Lines.Last()).Accept, 10);
            Eq(AiProposalState.Refused, vm.ChangeStates(vm.Lines.Last())[change.Id].State, "refused there: refused here");

            // 重新回答: the new one has none; ‹ shows the first, with its card
            model.Parts = (_, _) => [new ChatPart("換一個說法。", false)];
            vm.Regenerate();
            Pump(() => !vm.Answering);
            var answer = vm.Lines.Last();
            True(answer.Changes is null && answer.Versions.Count == 2, "the new answer has no card");
            True(vm.ShowVersion(answer, -1) && answer.Changes is [{ } v] && v.Id == change.Id, "the first version with its card");
            True(vm.ShowVersion(answer, 1) && answer.Changes is null, "and back");

            // the setting
            string chat = NewDir("slh5-prefs");
            var p = ChatPrefs.Load(chat);
            False(p.WorkbenchFiles, "off by default");
            p.WorkbenchFiles = true;
            True(ChatPrefs.Write(chat, p.ToJson()), "written");
            True(ChatPrefs.Load(chat).WorkbenchFiles, "read back on");
            var copy = ChatPrefs.Load(null);
            copy.CopyFrom(ChatPrefs.Load(chat));
            True(copy.WorkbenchFiles, "copied");
            // ACCOUNT_MENU segment 2 (B7 A): on the 設定 page's Leaf Chat · 一般
            var shell = o.View.FindAncestorOfType<ShellView>()!;
            Am2Settings(shell, o.Shell, o.View, "general");
            Pump(() => S621Has(shell, HN.SetWorkbench));
            True(Named<CheckBox>(shell, HN.SetWorkbench).IsChecked == true, "on the settings sheet");
        }
        finally { Close(o.Window, o.Shell); }
    }
}
