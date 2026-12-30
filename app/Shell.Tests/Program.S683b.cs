extern alias leafcore;

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.AiPrograms;
using DuplexScanPDF.Shell.UI.Design;
using leafcore::Leaf.Bridge;
using LeafStem.UI.Workbench;
using MN = DuplexScanPDF.Shell.UI.AiPrograms.AiManagerWindow.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83b (spec _handoff/S6_83b_WORKBENCH_PROPOSALS_SPEC_zh_TW.md, I1-I7 A): an AI program proposes changes of files in a folder where
/// the person let it; only 同意 in the 工作台 writes one, the way 存檔 does.</summary>
internal static partial class Program
{
    private static string S683bT(string k) => DuplexScanPDF.Dsp.ShellText.ZhTable.TryGetValue(k, out var v) ? v : k;

    private static string S683bSha(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    private static JsonObject S683bEdit(string path, string sha, params (string Old, string New)[] edits) => new()
    {
        ["path"] = path, ["base_sha256"] = sha, ["why"] = "更清楚",
        ["edits"] = new JsonArray([.. edits.Select(e => (JsonNode)new JsonObject { ["old"] = e.Old, ["new"] = e.New })]),
    };

    /// <summary>T762 (spec 3, 4, 7; I1, I2, I3, I6 A): on the pipe: 唯讀 is refused; 可以提修改 for 30 days; the version read (sha256 from
    /// leaf_read_file); edits once each, in the file's line ends, or the whole file, or a new file; never a secret's file, .git, bin, a file with
    /// hidden parts as a whole, [REDACTED] written back, more than 1 MB, more than 20 waiting; nothing written; 暫停; a folder taken back, 唯讀
    /// again and 撤銷 make them void; the tools are 21, four propose.</summary>
    [SupportedOSPlatform("windows")]
    private static void T762PipeProposals()
    {
        Eq(22, AiLinkContract.Tools.Count, "9 for the folders, 9 for the projects, 3 for changes of files, leaf_rules (V1.0.0 R1 A; the user agreed to 22, 2026-12-30)");
        Eq(4, AiLinkContract.Tools.Count(t => AiLinkContract.Proposes(t.Name)), "four propose");
        var clock = new S682Clock();
        string folder = NewDir("s683b-link"), pipe = "leaf-studio-ai-683b-" + Guid.NewGuid().ToString("N");
        var files = new AiFileProposalStore(Path.Combine(folder, "proposals"));
        var port = new S682Port();
        var host = new AiLinkHost(new AiLinkStore(folder), new S682Secrets(), port, pipe, [], clock) { AskTime = TimeSpan.FromSeconds(5), Files = files };
        host.Start();
        try
        {
            string root = NewDir("s683b-root"), other = NewDir("s683b-other");
            string a = Path.Combine(root, "a.txt");
            File.WriteAllText(a, "第一行\r\n第二行\r\n第三行\r\n");
            File.WriteAllText(Path.Combine(root, ".env"), "KEY=1");
            File.WriteAllText(Path.Combine(root, "settings.txt"), "name = leaf\npassword = abcdef123456\n");
            Directory.CreateDirectory(Path.Combine(root, "bin"));
            File.WriteAllText(Path.Combine(root, "bin", "b.txt"), "x");
            var (client, id, _) = S682Pair((host, port, new S682Secrets(), pipe, folder), "Claude Code", root, other);
            try
            {
                True(S682Call(client, "leaf_scope", null, false).Contains("read only", StringComparison.Ordinal), "唯讀 at first");
                string read = S682Call(client, "leaf_read_file", new() { ["path"] = a }, false);
                string sha = S683bSha(a);
                True(read.Contains("sha256 " + sha, StringComparison.Ordinal), "the version it read: " + read[..Math.Min(read.Length, 200)]);
                True(S682Call(client, "leaf_file_propose", S683bEdit(a, sha, ("第二行", "2")), true).Contains("only read", StringComparison.Ordinal), "唯讀: refused");
                True(S682Call(client, AiLinkContract.FolderRequestTool, new() { ["folder"] = root }, true).Contains("cannot ask", StringComparison.Ordinal), "it only asks Leaf Studio");

                True(host.SetEdit(id, root, true), "可以提修改");
                True(S682Call(client, "leaf_scope", null, false).Contains("may propose changes, until " + (clock.Now + BridgeStore.GrantLife).ToString("yyyy-MM-dd"), StringComparison.Ordinal), "for 30 days");
                True(S682Call(client, AiLinkContract.FolderRequestTool, new() { ["folder"] = root }, false).Contains("already", StringComparison.Ordinal), "it has it already");
                True(S682Call(client, "leaf_file_propose", S683bEdit(Path.Combine(other, "x.txt"), "", ("a", "b")), true).Length > 0, "not in the other folder");
                True(S682Call(client, "leaf_file_propose", S683bEdit(a, "00", ("第二行", "2")), true).Contains("not as you read it", StringComparison.Ordinal), "another version");
                True(S682Call(client, "leaf_file_propose", new() { ["path"] = a, ["edits"] = new JsonArray(new JsonObject { ["old"] = "第二行", ["new"] = "2" }) }, true).Contains("base_sha256 is missing", StringComparison.Ordinal), "no version");
                True(S682Call(client, "leaf_file_propose", S683bEdit(a, sha, ("沒有這行", "2")), true).Contains("not in the file", StringComparison.Ordinal), "old not there");
                True(S682Call(client, "leaf_file_propose", S683bEdit(a, sha, ("行", "2")), true).Contains("more than once", StringComparison.Ordinal), "old more than once");
                True(S682Call(client, "leaf_file_propose", new() { ["path"] = a, ["base_sha256"] = sha }, true).Contains("edits or content", StringComparison.Ordinal), "nothing given");
                True(S682Call(client, "leaf_file_propose", S683bEdit(Path.Combine(root, ".env"), "", ("KEY=1", "KEY=2")), true).Contains("never gives", StringComparison.Ordinal), ".env");
                True(S682Call(client, "leaf_file_propose", new() { ["path"] = Path.Combine(root, ".git", "config"), ["content"] = "x" }, true).Length > 0, ".git");
                True(S682Call(client, "leaf_file_propose", S683bEdit(Path.Combine(root, "bin", "b.txt"), S683bSha(Path.Combine(root, "bin", "b.txt")), ("x", "y")), true).Contains("bin", StringComparison.Ordinal), "bin");
                string settings = Path.Combine(root, "settings.txt"), ss = S683bSha(settings);
                True(S682Call(client, "leaf_read_file", new() { ["path"] = settings }, false).Contains(AiLinkContract.Hidden, StringComparison.Ordinal), "the password is hidden from it");
                True(S682Call(client, "leaf_file_propose", new() { ["path"] = settings, ["base_sha256"] = ss, ["content"] = "name = x\npassword = " + AiLinkContract.Hidden + "\n" }, true)
                    .Contains("hid parts", StringComparison.Ordinal), "the whole file, with what was hidden: refused");
                True(S682Call(client, "leaf_file_propose", S683bEdit(settings, ss, ("name = leaf", "name = " + AiLinkContract.Hidden)), true).Contains("cannot be written", StringComparison.Ordinal), "[REDACTED] written");
                False(S682Call(client, "leaf_file_propose", S683bEdit(settings, ss, ("name = leaf", "name = stem")), false).Length == 0, "an edit beside what was hidden is fine");
                // more than 1 MB after the change (a message itself is at most 1 MB on the pipe: a small edit makes it large)
                string big = Path.Combine(root, "big.txt");
                File.WriteAllText(big, new string('a', 600_000) + "\nEND\n");
                True(S682Call(client, "leaf_file_propose", S683bEdit(big, S683bSha(big), ("END", new string('b', 500_000))), true).Contains("at most 1024 KB", StringComparison.Ordinal), "more than 1 MB");

                // a good one: in the file's line ends, nothing written
                string done = S682Call(client, "leaf_file_propose", S683bEdit(a, sha, ("第二行\n", "第二行，改過\n新的一行\n")), false);
                True(done.Contains("Nothing is changed", StringComparison.Ordinal), done);
                var p = files.All().Single(x => x.Path == a);
                Eq("第一行\r\n第二行，改過\r\n新的一行\r\n第三行\r\n", files.Text(p.Id), "the whole new text, in the file's line ends");
                Eq(sha, p.BaseStamp, "made for the version read");
                Eq(("Claude Code", id, root), (p.Program, p.Pairing, p.Folder), "who and where");
                Eq("第一行\r\n第二行\r\n第三行\r\n", File.ReadAllText(a), "nothing is written");
                // a new file, and the whole of a file
                string n = Path.Combine(root, "新.md");
                True(S682Call(client, "leaf_file_propose", new() { ["path"] = n, ["base_sha256"] = "AB", ["content"] = "x" }, true).Contains("no such file", StringComparison.OrdinalIgnoreCase), "a version of a new file");
                False(S682Call(client, "leaf_file_propose", new() { ["path"] = n, ["content"] = "# 新\n" }, false).Length == 0, "a new file");
                False(File.Exists(n), "not made yet");
                True(files.All().Single(x => x.Path == n).BaseStamp is null, "a new file has no version");
                False(S682Call(client, "leaf_file_propose", new() { ["path"] = a, ["base_sha256"] = sha, ["content"] = "全部\n" }, false).Length == 0, "the whole file");
                string mine = S682Call(client, "leaf_file_proposals", null, false);
                Eq(4, mine.Split('\n').Count(l => l.Contains("  waiting  ", StringComparison.Ordinal)), "it sees its four waiting (a.txt twice, settings.txt, 新.md): " + mine);

                // at most 20 wait in the folder (60 calls a minute: a minute goes by)
                clock.Now += TimeSpan.FromMinutes(1.1);
                for (int i = files.Waiting(root).Count; i < AiFileProposalStore.MostWaiting; i++)
                    False(S682Call(client, "leaf_file_propose", new() { ["path"] = Path.Combine(root, "n" + i + ".txt"), ["content"] = "x" }, false).Length == 0, "proposal " + i);
                True(S682Call(client, "leaf_file_propose", new() { ["path"] = Path.Combine(root, "n99.txt"), ["content"] = "x" }, true).Contains("Too much already waits", StringComparison.Ordinal), "the 21st");

                host.SetPaused(id, true);
                True(S682Call(client, "leaf_file_propose", new() { ["path"] = Path.Combine(root, "p.txt"), ["content"] = "x" }, true).Contains("paused", StringComparison.Ordinal), "暫停");
                host.SetPaused(id, false);

                // 唯讀 again: what waits in the folder is void
                True(host.SetEdit(id, root, false), "唯讀 again");
                Eq(0, files.Waiting(root).Count, "nothing waits");
                True(files.All().Where(x => x.Pairing == id).All(x => x.State == AiProposalState.Void && x.Note == "the person made the folder read-only"), "void, and why");
                True(S682Call(client, "leaf_file_proposals", null, false).Contains("void", StringComparison.Ordinal), "it sees that");
                Eq(0, files.All().Count(x => files.Text(x.Id) is not null), "their texts are gone");
                // 30 days, then 延長
                True(host.SetEdit(id, root, true), "可以提修改 again");
                clock.Now += TimeSpan.FromDays(31);
                True(S682Call(client, "leaf_file_propose", new() { ["path"] = Path.Combine(root, "late.txt"), ["content"] = "x" }, true).Contains("only read", StringComparison.Ordinal), "after 30 days");
                True(host.SetEdit(id, root, true), "延長");
                False(S682Call(client, "leaf_file_propose", new() { ["path"] = Path.Combine(root, "late.txt"), ["content"] = "x" }, false).Length == 0, "30 days again");
                // the folder taken back, then 撤銷
                host.SetScope(id, new AiScope([other]));
                True(files.All().Single(x => x.Path.EndsWith("late.txt", StringComparison.Ordinal)) is { State: AiProposalState.Void, Note: "the folder was taken back" }, "the folder taken back: void");
                Eq(0, host.Pairings.Single().Scope.Edit.Count, "可以提修改 went with the folder");
                host.SetScope(id, new AiScope([root, other]));
                Eq(0, host.Pairings.Single().Scope.Edit.Count, "and does not come back with it");
                True(host.SetEdit(id, root, true), "given again");
                False(S682Call(client, "leaf_file_propose", new() { ["path"] = Path.Combine(root, "last.txt"), ["content"] = "x" }, false).Length == 0, "one more");
                Eq(AiScope.None.Edit.Count, new AiLinkStore(folder).Load().Single().Scope.Edit.Count - 1, "saved with the pairing");
            }
            finally { _ = client.DisposeAsync(); }
            host.Revoke(id);
            True(files.All().Single(x => x.Path.EndsWith("last.txt", StringComparison.Ordinal)) is { State: AiProposalState.Void, Note: "the pairing was revoked" }, "撤銷: void");
        }
        finally { host.Dispose(); }
    }

    /// <summary>The AI programs of a test (no pipe), with a pairing that may propose changes in <paramref name="root"/>.</summary>
    [SupportedOSPlatform("windows")]
    private static (AiPrograms Ai, Guid Id, string Folder) S683bAi(string root, TimeProvider? clock = null)
    {
        var (ai, _, _, _, folder) = S682cAi(clock);
        var id = Guid.NewGuid();
        new AiLinkStore(folder).Save([new AiPairing(id, "Claude Code", new AiScope([root]), DateTimeOffset.UtcNow, null)]);
        True(ai.SetEdit(id, root, true), "可以提修改");
        return (ai, id, folder);
    }

    private static AiFileProposal S683bAdd(AiPrograms ai, Guid id, string root, string path, string text, string? why = null)
    {
        var p = new AiFileProposal(Guid.NewGuid(), id, "Claude Code", root, path, File.Exists(path) ? S683bSha(path) : null, why ?? "", DateTimeOffset.UtcNow);
        True(ai.Files!.Add(p, text), "added");
        return p;
    }

    /// <summary>fix-tests F3 A: the file's text, or null for a moment while Windows swaps it (File.Replace): another program
    /// reading it just then is told "in use" or "not found". A wait goes on then, as it would for an older text.</summary>
    private static string? S683bReadNow(string path)
    {
        try { return File.ReadAllText(path); }
        catch (FileNotFoundException) { return null; }
        catch (IOException) { return null; }
    }

    /// <summary>T763 (spec 5, 6; I4, I5, I7 A): the 工作台 shows what waits: AI 提案 N, the tree's marks, before and after; 同意 writes it the way
    /// 存檔 does (the file as it was in Local History, said whose), and the other change of that file is void; 不同意 writes nothing; a file
    /// changed meanwhile makes it void; an open file not saved cannot be changed; a new file is made; the person's lines are no calls.</summary>
    [SupportedOSPlatform("windows")]
    private static void T763WorkbenchProposals()
    {
        string root = NewDir("s683b-bench");
        Directory.CreateDirectory(Path.Combine(root, "src"));
        string a = Path.Combine(root, "src", "a.txt"), b = Path.Combine(root, "b.txt"), n = Path.Combine(root, "新.md");
        File.WriteAllText(a, "一\r\n二\r\n");
        File.WriteAllText(b, "b\n");
        var bench = S662Open(root);
        var (ai, id, link) = S683bAi(root);
        AiPrograms? was = null;
        try
        {
            var w = bench.W;
            var page = bench.Page;
            var button = Named<LeafButton>(page, WorkbenchPage.Names.AiButton);
            False(button.IsVisible, "no AI 提案 while nothing waits");
            var first = S683bAdd(ai, id, root, a, "一\r\n二，改過\r\n", "更清楚");
            var second = S683bAdd(ai, id, root, a, "一\r\n另一個\r\n");
            var third = S683bAdd(ai, id, root, b, "b2\n");
            was = bench.Vm.Ai;
            bench.Vm.Ai = ai;          // the shell's AI programs: its 工作台 sees them
            Pump(() => w.Proposals.Count == 3, 10);
            Pump(() => button.IsVisible);
            Eq(string.Format(System.Globalization.CultureInfo.CurrentCulture, bench.Vm.T("workbench.ai.button"), 3), button.Text, "AI 提案 3");
            True(w.ProposalFor(a, false) && w.ProposalFor(Path.Combine(root, "src"), true) && !w.ProposalFor(n, false), "the file, and its folder");
            var tree = page.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text == bench.Vm.T("workbench.ai.mark")).ToList();
            True(tree.Count >= 2, "marked in the tree: the folder and b.txt (" + tree.Count + ")");
            False(page.AiPanel.IsVisible, "nothing comes up by itself");

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => page.AiPanel is { IsVisible: true, Busy: false } && page.AiPanel.DiffText.Contains("二，改過", StringComparison.Ordinal), 10);
            True(page.AiPanel.DiffText.Contains("- 二", StringComparison.Ordinal) || page.AiPanel.DiffText.Contains("-二", StringComparison.Ordinal), "before and after: " + page.AiPanel.DiffText);
            True(Named<TextBlock>(page, ProposalsPanel.NoteName).Text!.Contains("Claude Code", StringComparison.Ordinal) && Named<TextBlock>(page, ProposalsPanel.NoteName).Text!.Contains("更清楚", StringComparison.Ordinal),
                "who and why");
            Eq(3, Named<ListBox>(page, ProposalsPanel.ListName).ItemCount, "three");

            // I5 A: open and not saved: it cannot be accepted
            var tab = S662Edit(bench, "src/a.txt".Replace('/', Path.DirectorySeparatorChar));
            S662Type(bench, "我打的", 0);
            Pump(() => tab.Dirty);
            w.ShowProposals(true);
            Pump(() => page.AiPanel.IsVisible && !page.AiPanel.Busy);
            Eq("workbench.ai.unsaved", w.AcceptProblem(w.Proposals.Single(p => p.Id == first.Id)), "not saved: first save or undo");
            False(Named<LeafButton>(page, ProposalsPanel.AcceptName).IsEnabled, "同意 is grey");
            False(S661Wait(w.Accept(w.Proposals.Single(p => p.Id == first.Id))), "not written");
            True(File.ReadAllText(a) == "一\r\n二\r\n", "the file as it was");
            while (bench.Editor.CanUndo) bench.Editor.Undo();          // the person undoes what they typed
            Pump(() => !tab.Dirty, 10);

            // 同意
            w.ShowProposals(true);
            Pump(() => page.AiPanel.IsVisible && !page.AiPanel.Busy && Named<LeafButton>(page, ProposalsPanel.AcceptName).IsEnabled, 10);
            Named<LeafButton>(page, ProposalsPanel.AcceptName).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => S683bReadNow(a) == "一\r\n二，改過\r\n" && w.Proposals.Count == 1, 10);          // fix-tests F3 A
            Eq(AiProposalState.Accepted, ai.Files!.All().Single(p => p.Id == first.Id).State, "accepted");
            True(ai.Files.All().Single(p => p.Id == second.Id) is { State: AiProposalState.Void, Note: "another change of this file was accepted" }, "the other change of that file is void (I7 A)");
            var kept = new LeafStem.Engine.History.LocalHistoryService(LeafStem.UI.Workbench.WorkbenchStorage.HistoryIn(bench.Stem)).GetSnapshots(a);
            True(kept.Any(k => k.Label == "AI 提案之前（Claude Code）"), "the file as it was is in Local History, said whose: " + string.Join(",", kept.Select(k => k.Label)));
            Pump(() => w.Tabs.Single(t => t.FullPath == a).Document?.Text == "一\n二，改過\n" || w.Tabs.Single(t => t.FullPath == a).Document?.Text == "一\r\n二，改過\r\n", 10);
            True(w.Message.Contains("a.txt", StringComparison.Ordinal), "said: " + w.Message);

            // a file changed meanwhile: void, nothing written
            File.WriteAllText(b, "別人改的\n");
            False(S661Wait(w.Accept(w.Proposals.Single())), "not written");
            Eq("別人改的\n", File.ReadAllText(b), "what the other program wrote stays");
            Eq(AiProposalState.Void, ai.Files.All().Single(p => p.Id == third.Id).State, "void");
            Eq(bench.Vm.T("workbench.ai.changed"), w.Message, "said");
            Pump(() => w.Proposals.Count == 0 && !button.IsVisible && !page.AiPanel.IsVisible, 10);

            // 不同意, then a new file
            var fourth = S683bAdd(ai, id, root, b, "不要\n");
            Pump(() => w.Proposals.Count == 1, 10);
            w.Refuse(w.Proposals.Single());
            Eq(AiProposalState.Refused, ai.Files.All().Single(p => p.Id == fourth.Id).State, "refused");
            Eq("別人改的\n", File.ReadAllText(b), "nothing written");
            S683bAdd(ai, id, root, n, "# 新\n");
            Pump(() => w.Proposals.Count == 1, 10);
            True(S661Wait(w.Accept(w.Proposals.Single())), "a new file");
            Eq("# 新\n", File.ReadAllText(n), "made");
            Pump(() => w.Rows.Any(r => r.Entry.Path == n), 10);

            // what the person decided is in the record, not counted as the program's calls
            var log = File.ReadAllText(new AiLinkStore(link).LogFile);
            True(log.Contains("person.accepted", StringComparison.Ordinal) && log.Contains("person.refused", StringComparison.Ordinal) && log.Contains("person.void", StringComparison.Ordinal), "recorded");
            Eq(0, new AiLinkStore(link).Today(DateTimeOffset.UtcNow).Programs.GetValueOrDefault("Claude Code")?.Calls ?? 0, "no calls of the program");
        }
        finally
        {
            if (was is not null) bench.Vm.Ai = was;          // the shell closes its own
            ai.Dispose();
            Close(bench.Window, bench.Vm);
        }
    }

    private static bool S661Wait(Task<bool> task)
    {
        Pump(() => task.IsCompleted, 15);
        return task.Result;
    }

    /// <summary>T764 (spec 3, 5; I1, I4 A): the AI task manager: 等你決定 counts the changes of files, the folders say 可以提修改 until when,
    /// 看提案 opens the 工作台 with AI 提案; 提修改 sets 唯讀 again (what waits there is void) and 延長; the small window for a folder starts at 唯讀
    /// and gives 可以提修改 only when chosen; 取消 changes nothing.</summary>
    [SupportedOSPlatform("windows")]
    private static void T764ManagerFolders()
    {
        string root = NewDir("s683b-mgr");
        File.WriteAllText(Path.Combine(root, "a.txt"), "a\n");
        var clock = new S682Clock { Now = DateTimeOffset.UtcNow };
        var (ai, id, _) = S683bAi(root, clock);
        var settings = Services(NotesEnv([], out _), NewDir("s683b-shell")).Settings;
        var manager = new AiManagerWindow(ai, settings, new UiPrefs(null, () => false), S683bT, false, () => { });
        string? shown = null;
        ai.ShowProposals = f => { shown = f; return Task.CompletedTask; };
        manager.Show();
        try
        {
            string key = id.ToString("N");
            var p = S683bAdd(ai, id, root, Path.Combine(root, "a.txt"), "b\n");
            Pump(() => S621Has(manager, MN.State(key)) && Named<TextBlock>(manager, MN.State(key)).Text?.Contains(string.Format(S683bT("ai.mgr.decide.short"), 1), StringComparison.Ordinal) == true, 15);
            S682cUnfold(manager, key);
            Pump(() => S621Has(manager, MN.Button(key, "proposals")), 10);
            True(Named<TextBlock>(manager, MN.Detail(key, "folder")).Text!.Contains("可以提修改，到", StringComparison.Ordinal), "the folder says until when: " + Named<TextBlock>(manager, MN.Detail(key, "folder")).Text);
            True(Named<TextBlock>(manager, MN.Detail(key, "projects")).Text!.Contains(string.Format(S683bT("ai.mgr.decide.files"), 1), StringComparison.Ordinal), "1 change of a file waits");
            Named<Button>(manager, MN.Button(key, "proposals")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => shown is not null, 5);
            Eq(root, shown, "看提案: the 工作台 at its folder");

            // 提修改: 唯讀 again
            Window? dialog = null;
            void Seen(Window d) => dialog = d;
            AiFolderAccessDialog.Opened += Seen;
            try
            {
                Named<Button>(manager, MN.Button(key, "folderedit")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(() => dialog is not null && S621Has(dialog, AiFolderAccessDialog.Access(0)) && S621Has(dialog, AiFolderAccessDialog.Extend(0)), 10);
                var choice = Named<ComboBox>(dialog!, AiFolderAccessDialog.Access(0));
                Eq(1, choice.SelectedIndex, "可以提修改");
                var extend = Named<Button>(dialog!, AiFolderAccessDialog.Extend(0));
                var right = extend.TranslatePoint(new Point(extend.Bounds.Width, 0), dialog!);
                True(right is { } r && r.X <= dialog!.ClientSize.Width - 4, "延長 is inside the window");
                choice.SelectedIndex = 0;
                Pump(() => ai.Pairings.Single().Scope.Edit.Count == 0 && !S621Has(dialog!, AiFolderAccessDialog.Extend(0)), 10);
                Eq(AiProposalState.Void, ai.Files!.All().Single(x => x.Id == p.Id).State, "what waited there is void");
                Named<Button>(dialog!, AiFolderAccessDialog.Close).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(() => !dialog!.IsVisible, 5);
            }
            finally { AiFolderAccessDialog.Opened -= Seen; }

            // the small window: 唯讀 first; 取消 changes nothing; 可以提修改 only when chosen
            var answers = new Queue<(AiAllowAnswer, bool)>([(AiAllowAnswer.No, true), (AiAllowAnswer.Yes, false), (AiAllowAnswer.Yes, true)]);
            ai.AskFolderAllow = (name, folder, _) => Task.FromResult(answers.Dequeue());
            var (said, error) = ai.AskFolder(id, "Claude Code", root);
            False(error, "asked: " + said);
            Pump(() => ai.Waiting.Count == 0 && answers.Count == 2, 10);
            Eq(0, ai.Pairings.Single().Scope.Edit.Count, "取消: as it was");
            True(ai.AskFolder(id, "Claude Code", root).Error, "not asked again for 10 minutes");
            clock.Now += AiPrograms.QuietTime + TimeSpan.FromMinutes(1);
            ai.AskFolder(id, "Claude Code", root);
            Pump(() => ai.Waiting.Count == 0 && answers.Count == 1, 10);
            Eq(0, ai.Pairings.Single().Scope.Edit.Count, "允許 with 唯讀: as it was");
            ai.AskFolder(id, "Claude Code", root);
            Pump(() => ai.Waiting.Count == 0 && answers.Count == 0 && ai.Pairings.Single().Scope.Edit.Count == 1, 10);

            // the real window: 唯讀 is chosen at first
            Window? small = null;
            Action<AiAllowAnswer>? give = null;
            void Answer(Window w, Action<AiAllowAnswer> answer) => (small, give) = (w, answer);
            AiAllowDialog.Opened += Answer;
            try
            {
                var asked = AiAllowDialog.AskFolder(manager, "Claude Code", root, S683bT, new UiPrefs(null, () => false), false, CancellationToken.None);
                Pump(() => small is { IsVisible: true } && S621Has(small, AiAllowDialog.Access), 10);
                var access = Named<ComboBox>(small!, AiAllowDialog.Access);
                int index = access.SelectedIndex;
                True(Named<TextBlock>(small!, AiAllowDialog.Heading).Text!.Contains(root, StringComparison.Ordinal), "the folder is named");
                access.SelectedIndex = 1;
                give!(AiAllowAnswer.Yes);
                Pump(() => asked.IsCompleted, 10);
                Eq(0, index, "唯讀 at first");
                Eq((AiAllowAnswer.Yes, true), asked.Result, "可以提修改 chosen");
            }
            finally { AiAllowDialog.Opened -= Answer; }
        }
        finally
        {
            manager.Close();
            ai.Dispose();
        }
    }
}

internal static partial class Program
{
    /// <summary>T765 (found in the S6.83b manual check, 2026-12-24): a row opened at the bottom of the AI task manager's list shows its buttons
    /// (範圍, 提修改 …) inside the list, not under the window's own buttons; 最後一次 says a project's name, not its id.</summary>
    [SupportedOSPlatform("windows")]
    private static void T765ManagerShown()
    {
        var (leaf, a, _, _, _) = S683World();
        var c = S682cAi();
        string folder = NewDir("s683bfix-ai");
        var ai = new AiPrograms(c.Settings, folder, c.Pipe, c.Desk, []) { LeafBase = leaf };
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToList();
        var now = DateTimeOffset.UtcNow;
        new AiLinkStore(folder).Save([.. ids.Select((id, i) => new AiPairing(id, "驗收用 AI " + i, AiScope.None, now.AddMinutes(-i), null))]);
        Guid last = ids[^1];
        True(ai.ProjectDesk()!.Set(last, a, AiProjectAccess.Read).Ok, "唯讀");
        new AiLinkStore(folder).Record(now, "驗收用 AI 5", "leaf_project_items", a.Value.ToString("D"), "ok");
        var settings = Services(NotesEnv([], out _), NewDir("s683bfix-shell")).Settings;
        var manager = new AiManagerWindow(ai, settings, new UiPrefs(null, () => false), S683bT, false, () => { }) { Width = 720, Height = 400 };
        manager.Show();
        try
        {
            string key = last.ToString("N");
            Pump(() => S621Has(manager, MN.Row(key)) && ids.All(i => S621Has(manager, MN.Row(i.ToString("N")))), 15);
            Pump(() => true);
            S682cUnfold(manager, key);
            Pump(() => S621Has(manager, MN.Button(key, "folders")) && S621Has(manager, MN.Detail(key, "last")), 10);
            var list = manager.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.IsVisible && s.Content is StackPanel);
            var scope = Named<Button>(manager, MN.Button(key, "folders"));
            bool Inside()
            {
                var at = scope.TranslatePoint(new Point(0, scope.Bounds.Height), list);
                return at is { } p && p.Y <= list.Viewport.Height + 0.5 && p.Y >= scope.Bounds.Height;
            }
            Pump(Inside, 5);
            True(Inside(), "範圍 is inside the list");

            Pump(() => Named<TextBlock>(manager, MN.Detail(key, "last")).Text?.Contains("「甲」", StringComparison.Ordinal) == true, 10);
            False(Named<TextBlock>(manager, MN.Detail(key, "last")).Text!.Contains(a.Value.ToString("D"), StringComparison.OrdinalIgnoreCase), "not the project's id");
        }
        finally
        {
            manager.Close();
            ai.Dispose();
        }
    }
}
