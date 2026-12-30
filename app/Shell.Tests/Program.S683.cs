extern alias leafcore;

using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.AiPrograms;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Bridge;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;
using Avalonia;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Projects;
using MN = DuplexScanPDF.Shell.UI.AiPrograms.AiManagerWindow.Names;
using NE = DuplexScanPDF.Shell.UI.Projects.NoteEditorView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83 (spec _handoff/S6_83_AI_IDENTITY_PROJECTS_SPEC_zh_TW.md, H1-H7 A): each AI program an agent of its own in the projects'
/// database; 不給／唯讀／可以提修改 for 30 days; the 9 project tools; a program asks for a project with the small window; 暫停／繼續.</summary>
internal static partial class Program
{
    private static (string Text, bool Error) S683Call(AiProjectDesk desk, Guid pairing, string tool, JsonObject args) =>
        desk.Call(pairing, "Claude Code", tool, args, () => true, CancellationToken.None).GetAwaiter().GetResult();

    private static JsonObject S683In(ProjectId project, JsonObject? more = null)
    {
        var o = more ?? [];
        o["projectId"] = project.Value.ToString("D");
        return o;
    }

    /// <summary>A projects world (S634World) with a note in the other project too, and a reference from the first project to it.</summary>
    private static (string Leaf, ProjectId A, ProjectId B, NoteId Note, NoteId BNote) S683World()
    {
        var (leaf, a, b, note, _) = S634World();
        var s = WorkspaceService.Open(leaf, NewDir("s683-temp")).Value;
        var bNote = s.Notes.Create(b, "乙的筆記", [NoteEditing.Paragraph(null, "只在乙裡的話")]).Value.Id;
        s.Dispose();
        using (var reg = leafcore::Leaf.Registry.ProjectRegistry.Open(Path.Combine(leaf, "catalog", "leaf.sqlite")).Value)
            True(reg.GrantReference(WorkspaceService.LocalUser, a, b, DateTimeOffset.UtcNow.AddDays(10)).Ok, "甲 refers to 關閉的");
        return (leaf, a, b, note, bNote);
    }

    /// <summary>T757 (spec 3, 4, 5, 7; H1, H2, H4, H7 A): each pairing is an agent of its own; nothing given: not even the names; 唯讀 reads and
    /// cannot propose; 可以提修改 adds a draft, a proposal and a text artifact that wait for the person (nothing of the person's changes), and
    /// only those four kinds of text; Leaf Chat does not see them; every call is in the record as that agent, its model written as anywhere;
    /// a reference to another project gives nothing of it; it ends after 30 days and 延長 gives it again; 撤銷 takes everything.</summary>
    private static void T757IdentityGrants()
    {
        var (leaf, a, b, note, bNote) = S683World();
        Guid p1 = Guid.NewGuid(), p2 = Guid.NewGuid();
        True(ActorContext.IsActorId(Extraction.Program(p1).ActorId), "an actor ID the database takes: " + Extraction.Program(p1).ActorId);
        Eq(p1, Extraction.ProgramOf(Extraction.Program(p1).ActorId), "its pairing again");
        True(Extraction.ByAi(Extraction.Program(p1).ActorId) && Extraction.ByAi(Extraction.LeafChat.ActorId) && !Extraction.ByAi(WorkspaceService.LocalUser.ActorId), "made by an AI");
        var clock = new S682Clock { Now = DateTimeOffset.UtcNow };
        using var desk = new AiProjectDesk(BridgeStore.Open(leaf, clock).Value, clock: clock);

        var (none, e0) = S683Call(desk, p1, "leaf_projects", []);
        False(e0, "it may ask: " + none);
        False(none.Contains("甲", StringComparison.Ordinal) || none.Contains("關閉的", StringComparison.Ordinal), "nothing given: not even the names: " + none);
        var refused = S683Call(desk, p1, "leaf_note_read", S683In(a, new() { ["noteId"] = note.Value.ToString("D") }));
        True(refused.Error && refused.Text.Contains("has not given you this project", StringComparison.Ordinal), "not given: " + refused.Text);

        True(desk.Set(p1, a, AiProjectAccess.Read).Ok, "唯讀");
        var (listed, _) = S683Call(desk, p1, "leaf_projects", []);
        True(listed.Contains("\"甲\"", StringComparison.Ordinal) && listed.Contains("甲的子專案", StringComparison.Ordinal) && !listed.Contains("關閉的", StringComparison.Ordinal),
            "the project and those below it: " + listed);
        True(listed.Contains("\"access\":\"read\"", StringComparison.Ordinal), "read");
        False(S683Call(desk, p2, "leaf_projects", []).Text.Contains("甲", StringComparison.Ordinal), "another program has nothing of it (two agents)");
        True(S683Call(desk, p1, "leaf_note_read", S683In(a, new() { ["noteId"] = note.Value.ToString("D") })).Text.Contains("三月五日", StringComparison.Ordinal), "it reads the note");
        True(S683Call(desk, p1, "leaf_project_items", S683In(a)).Text.Contains("會議", StringComparison.Ordinal), "it lists");
        False(S683Call(desk, p1, "leaf_project_search", S683In(a, new() { ["query"] = "預算" })).Error, "it searches");
        var readOnly = S683Call(desk, p1, "leaf_note_draft", S683In(a, new() { ["title"] = "草稿", ["markdown"] = "# 草稿" }));
        True(readOnly.Error && readOnly.Text.Contains("only read", StringComparison.Ordinal), "唯讀 cannot propose: " + readOnly.Text);

        True(desk.Set(p1, a, AiProjectAccess.Edit).Ok, "可以提修改");
        var draft = S683Call(desk, p1, "leaf_note_draft", S683In(a, new() { ["title"] = "AI 的草稿", ["markdown"] = "# 草稿\n\n內容" }));
        True(!draft.Error && draft.Text.Contains("Nothing of the person's was changed", StringComparison.Ordinal), "a draft: " + draft.Text);
        var (blocks, eb) = S683Call(desk, p1, "leaf_note_read", S683In(a, new() { ["noteId"] = note.Value.ToString("D"), ["format"] = "blocks" }));
        False(eb, "blocks: " + blocks);
        var read = JsonNode.Parse(blocks)!;
        var first = (string)JsonNode.Parse((string)read["content"]!)!["blocks"]![0]!["block_id"]!;
        var proposal = S683Call(desk, p1, "leaf_note_propose", S683In(a, new()
        {
            ["noteId"] = note.Value.ToString("D"), ["baseRevision"] = (int)read["revision"]!, ["reason"] = "更清楚",
            ["edits"] = new JsonArray(new JsonObject { ["op"] = "replace", ["blockId"] = first, ["markdown"] = "三月五日開會，討論明年的預算" }),
        }));
        False(proposal.Error, "a proposal: " + proposal.Text);
        True(S683Call(desk, p1, "leaf_note_read", S683In(a, new() { ["noteId"] = note.Value.ToString("D") })).Text.Contains("討論預算", StringComparison.Ordinal), "the note is not changed");
        var html = S683Call(desk, p1, "leaf_artifact_save", S683In(a, new() { ["fileName"] = "a.html", ["mediaType"] = "text/html", ["text"] = "<script>x</script>" }));
        True(html.Error && html.Text.Contains("mediaType", StringComparison.Ordinal), "nothing a program would run: " + html.Text);
        False(S683Call(desk, p1, "leaf_artifact_save", S683In(a, new() { ["fileName"] = "摘要.md", ["mediaType"] = "text/markdown", ["text"] = "# 摘要" })).Error, "a text artifact");
        Eq(3, desk.Waiting(p1), "three wait for the person");
        using (var chat = BridgeStore.Open(leaf).Value)
            Eq(0, chat.Waiting().Value.Count, "Leaf Chat's own list does not have them");
        using (var opened = BridgeStore.Open(leaf).Value)
        {
            var rows = opened.As(Extraction.Program(p1)).Log().Value;
            True(rows.Count >= 12, "every call is in the record: " + rows.Count);
            True(rows.All(r => r.Model == "Claude Code" && r.Cloud), "as that agent, its model written as anywhere");
            True(rows.Any(r => r.Status == "denied") && rows.Count(r => r.Status == "succeeded") >= 8, "what was refused too");
            Eq(0, opened.Log().Value.Count, "not in Leaf Chat's record");
            Eq(0, opened.As(Extraction.Program(p2)).Log().Value.Count(r => r.Status == "succeeded" && r.Action != "project.list"), "nor in the other program's");
        }

        // at most 20 wait in a project (the write limit is 20 a minute: a minute goes by)
        for (int i = desk.Waiting(p1); i < BridgeStore.MaxWaiting; i++)
        {
            if (i % 10 == 0) clock.Now += TimeSpan.FromMinutes(1.1);
            False(S683Call(desk, p1, "leaf_note_draft", S683In(a, new() { ["title"] = "草稿 " + i, ["markdown"] = "x" })).Error, "draft " + i);
        }
        clock.Now += TimeSpan.FromMinutes(1.1);
        var full = S683Call(desk, p1, "leaf_note_draft", S683In(a, new() { ["title"] = "多一個", ["markdown"] = "x" }));
        True(full.Error && full.Text.Contains("Too much already waits", StringComparison.Ordinal), "the 21st is refused: " + full.Text);
        Eq(BridgeStore.MaxWaiting, desk.Waiting(p1), "20 wait");

        // H7 A: a reference to another project gives nothing of it, with 甲 only and with both
        var other = S683Call(desk, p1, "leaf_note_read", S683In(a, new() { ["noteId"] = bNote.Value.ToString("D") }));
        True(other.Error && !other.Text.Contains("只在乙裡", StringComparison.Ordinal), "the referred project's note through 甲: " + other.Text);
        False(S683Call(desk, p1, "leaf_project_search", S683In(a, new() { ["query"] = "只在乙裡" })).Text.Contains("只在乙裡", StringComparison.Ordinal), "nor found by a search in 甲");
        False(S683Call(desk, p1, "leaf_project_items", S683In(a)).Text.Contains("乙的筆記", StringComparison.Ordinal), "nor listed in 甲");
        True(S683Call(desk, p1, "leaf_note_read", S683In(b, new() { ["noteId"] = bNote.Value.ToString("D") })).Error, "and not by its own project");
        True(desk.Set(p1, b, AiProjectAccess.Read).Ok, "關閉的 too");
        True(S683Call(desk, p1, "leaf_note_read", S683In(a, new() { ["noteId"] = bNote.Value.ToString("D") })).Error, "both given: still not through 甲");
        True(S683Call(desk, p1, "leaf_note_read", S683In(b, new() { ["noteId"] = bNote.Value.ToString("D") })).Text.Contains("只在乙裡", StringComparison.Ordinal), "in its own project, yes");
        True(desk.Set(p1, b, AiProjectAccess.None).Ok, "關閉的: nothing again");

        // H2 A: 30 days, then 延長
        clock.Now += TimeSpan.FromDays(31);
        True(S683Call(desk, p1, "leaf_note_read", S683In(a, new() { ["noteId"] = note.Value.ToString("D") })).Error, "after 30 days it ends");
        True(desk.Set(p1, a, AiProjectAccess.Edit).Ok, "延長");
        False(S683Call(desk, p1, "leaf_note_read", S683In(a, new() { ["noteId"] = note.Value.ToString("D") })).Error, "30 days again");
        var mine = desk.Projects(p1).Value.Single(p => p.Id == a);
        True(mine.Until is { } until && until > clock.Now + TimeSpan.FromDays(29), "until 30 days from now");
        Eq(AiProjectAccess.Edit, AiProjectDesk.AccessOf(desk.Projects(p1).Value.Single(p => p.Name == "甲的子專案")), "below it too");
        True(desk.Named(p1, " 甲 ").Count == 1 && desk.Named(p1, "沒有").Count == 0, "found by its name");

        True(desk.Set(p1, a, AiProjectAccess.None).Ok, "不給");
        Eq(AiProjectAccess.None, AiProjectDesk.AccessOf(desk.Projects(p1).Value.Single(p => p.Id == a)), "nothing");
        True(desk.Set(p1, a, AiProjectAccess.Read).Ok && desk.RevokeAll(p1).Ok, "撤銷配對");
        False(S683Call(desk, p1, "leaf_projects", []).Text.Contains("甲", StringComparison.Ordinal), "everything is taken back");
    }

    /// <summary>T758 (spec 5, 8; H4, H6 A): the project tools on the AI programs' pipe; 18 tools; 暫停 refuses every call and is saved;
    /// 繼續; leaf_request_project only asks Leaf Studio.</summary>
    [SupportedOSPlatform("windows")]
    private static void T758PipeTools()
    {
        var (leaf, a, _, note, _) = S683World();
        // S6.83b: 3 more for changes of files (T762), one of them proposes
        Eq(22, AiLinkContract.Tools.Count, "9 for the folders, 9 for the projects, 3 for changes of files, leaf_rules (V1.0.0 R1 A; the user agreed to 22, 2026-12-30)");
        Eq(4, AiLinkContract.Tools.Count(t => AiLinkContract.Proposes(t.Name)), "four propose");
        True(AiProjectDesk.Actions.Keys.All(k => AiLinkContract.Tools.Any(t => t.Name == k)) && AiLinkContract.Tools.Any(t => t.Name == AiLinkContract.ProjectRequestTool), "every project tool is listed");
        using var desk = new AiProjectDesk(BridgeStore.Open(leaf).Value);
        string folder = NewDir("s683-link"), pipe = "leaf-studio-ai-683-" + Guid.NewGuid().ToString("N");
        var port = new S682Port();
        var host = new AiLinkHost(new AiLinkStore(folder), new S682Secrets(), port, pipe, []) { AskTime = TimeSpan.FromSeconds(5), Projects = () => desk };
        host.Start();
        try
        {
            string root = NewDir("s683-root");
            File.WriteAllText(Path.Combine(root, "a.txt"), "the end");
            var (client, id, _) = S682Pair((host, port, new S682Secrets(), pipe, folder), "Claude Code", root);
            try
            {
                True(S682Call(client, "leaf_scope", null, false).Contains("leaf_projects", StringComparison.Ordinal), "leaf_scope tells of the projects");
                False(S682Call(client, "leaf_projects", null, false).Contains("甲", StringComparison.Ordinal), "nothing given yet");
                True(desk.Set(id, a, AiProjectAccess.Read).Ok, "唯讀");
                True(S682Call(client, "leaf_note_read", S683In(a, new() { ["noteId"] = note.Value.ToString("D") }), false).Contains("三月五日", StringComparison.Ordinal), "it reads through the pipe");
                True(S682Call(client, "leaf_note_draft", S683In(a, new() { ["title"] = "x", ["markdown"] = "x" }), true).Contains("only read", StringComparison.Ordinal), "唯讀: refused");
                True(S682Call(client, AiLinkContract.ProjectRequestTool, new() { ["project"] = "甲", ["access"] = "edit" }, true).Contains("cannot ask", StringComparison.Ordinal), "it only asks Leaf Studio");
                host.SetPaused(id, true);
                True(host.Pairings.Single().Paused, "paused");
                True(S682Call(client, "leaf_scope", null, true).Contains("paused", StringComparison.Ordinal), "暫停: every call is refused");
                True(new AiLinkStore(folder).Load().Single().Paused, "saved: it holds after a new start");
                host.SetPaused(id, false);
                False(new AiLinkStore(folder).Load().Single().Paused, "繼續 is saved too");
                // paused while a slow viewer reads: no answer
                var release = new TaskCompletionSource();
                port.Hold = () => release.Task;
                var slow = client.Call("leaf_file_summary", new JsonObject { ["path"] = Path.Combine(root, "a.txt") }, CancellationToken.None);
                Thread.Sleep(300);
                host.SetPaused(id, true);
                release.SetResult();
                var (said, refused) = S682Wait(slow);
                True(refused && said.Contains("paused", StringComparison.Ordinal) && !said.Contains("summary of", StringComparison.Ordinal), "paused meanwhile: no answer (" + said + ")");
                port.Hold = null;
                host.SetPaused(id, false);
                True(S682Call(client, "leaf_note_read", S683In(a, new() { ["noteId"] = note.Value.ToString("D") }), false).Contains("三月五日", StringComparison.Ordinal), "繼續: it reads again");
                True(string.Join("\n", host.Recent(50)).Contains("refused: paused", StringComparison.Ordinal), "the refusals are in the record");
            }
            finally { S682Wait(client.DisposeAsync().AsTask().ContinueWith(_ => true)); }
        }
        finally { host.Dispose(); }
    }

    /// <summary>T759 (spec 4; H3 A): leaf_request_project: the small window comes up and this answers at once; 允許 with 可以提修改 chosen
    /// gives it; one it has is not asked again; a name that is not there, or two of it, is said so; after 取消 the same project is not asked
    /// for 10 minutes; 不要再問這個程式; one window at a time; 撤銷配對 ends its grants.</summary>
    [SupportedOSPlatform("windows")]
    private static void T759AskProject()
    {
        var (leaf, a, _, _, _) = S683World();
        var c = S682cAi();
        string folder = NewDir("s683-ai");
        var ai = new AiPrograms(c.Settings, folder, c.Pipe, c.Desk, []) { LeafBase = leaf };
        Guid p1 = Guid.NewGuid(), p2 = Guid.NewGuid();
        new AiLinkStore(folder).Save([new AiPairing(p1, "Claude Code", AiScope.None, DateTimeOffset.UtcNow, null), new AiPairing(p2, "Codex", AiScope.None, DateTimeOffset.UtcNow, null)]);
        var asked = new List<(string Name, string Project, bool Edit)>();
        TaskCompletionSource<(AiAllowAnswer, bool)>? held = null;
        (AiAllowAnswer, bool) next = (AiAllowAnswer.Yes, true);
        ai.AskProjectAllow = (name, project, edit, _) =>
        {
            asked.Add((name, project, edit));
            return held?.Task ?? Task.FromResult(next);
        };
        try
        {
            var (said, error) = ai.AskProject(p1, "Claude Code", "甲", edit: true);
            True(!error && said.Contains("asked the person", StringComparison.Ordinal), "it answers at once: " + said);
            Pump(() => asked.Count == 1 && ai.Waiting.Count == 0 && ai.ProjectsOf(p1).Result is { } all && all.Any(p => p.Id == a && AiProjectDesk.AccessOf(p) == AiProjectAccess.Edit), 10);
            Eq(("Claude Code", "甲", true), asked[0], "the small window: who, which project, what it asked for");
            True(ai.AskProject(p1, "Claude Code", "甲", edit: false).Text.Contains("You have it already", StringComparison.Ordinal), "it has it: not asked again");
            True(ai.AskProject(p1, "Claude Code", "沒有這個", edit: false) is { Error: true } missing && missing.Text.Contains("no project named", StringComparison.Ordinal), "a name that is not there");

            next = (AiAllowAnswer.No, false);
            False(ai.AskProject(p2, "Codex", "甲", edit: false).Error, "Codex asks");
            Pump(() => asked.Count == 2 && ai.Waiting.Count == 0, 10);
            Eq(AiProjectAccess.None, AiProjectDesk.AccessOf(ai.ProjectsOf(p2).Result!.Single(p => p.Id == a)), "取消: nothing is given");
            True(ai.AskProject(p2, "Codex", "甲", edit: false).Text.Contains("said no a little while ago", StringComparison.Ordinal), "10 minutes of quiet for this project");

            held = new TaskCompletionSource<(AiAllowAnswer, bool)>();
            False(ai.AskProject(p2, "Codex", "甲的子專案", edit: false).Error, "another project may be asked for");
            Pump(() => asked.Count == 3 && ai.Waiting.Contains("Codex"), 10);
            True(ai.AskProject(p1, "Claude Code", "關閉的", edit: false).Text.Contains("being asked something else", StringComparison.Ordinal), "one window at a time");
            held.SetResult((AiAllowAnswer.Never, false));
            Pump(() => ai.Waiting.Count == 0 && ai.NeverAsk.Contains("Codex"), 10);
            held = null;
            True(ai.AskProject(p2, "Codex", "關閉的", edit: false).Text.Contains("not to ask", StringComparison.Ordinal), "不要再問這個程式");

            ai.SetPaused(p1, true);
            True(ai.Pairings.Single(p => p.Id == p1).Paused, "暫停 is saved without the pipe too");
            ai.Revoke(p1);
            True(ai.Revoking.Wait(TimeSpan.FromSeconds(10)), "the grants are taken back");
            True(ai.ProjectsOf(p1).Result!.All(p => AiProjectDesk.AccessOf(p) == AiProjectAccess.None), "撤銷配對 ends every grant");
        }
        finally { ai.Dispose(); }
    }

    /// <summary>T760 (spec 4, 9; H2, H3, H6 A): the small window for a project starts at 唯讀 whatever was asked and says what was asked; the
    /// projects window gives, shows the end day, 延長, and leaves one given above to that project; the AI task manager's rows have the projects,
    /// what waits, and 已暫停.</summary>
    [SupportedOSPlatform("windows")]
    private static void T760Windows()
    {
        var (leaf, a, _, _, _) = S683World();
        var (window, vm, view, _, _) = S634Open(leaf);
        var c = S682cAi();
        string folder = NewDir("s683-ai2");
        var ai = new AiPrograms(c.Settings, folder, c.Pipe, c.Desk, []) { LeafBase = leaf };
        Guid id = Guid.NewGuid();
        var pairing = new AiPairing(id, "Claude Code", AiScope.None, DateTimeOffset.UtcNow, null, Paused: true);
        new AiLinkStore(folder).Save([pairing]);
        try
        {
            // the small window
            var asking = AiAllowDialog.AskProject(window, "Claude Code", "甲", true, vm.T, vm.Prefs, false, CancellationToken.None);
            Window? found = null;
            Pump(() => (found = S682cSmall()) is not null, 10);
            Window small = found!;
            string said = string.Join("\n", small.GetVisualDescendantsText());
            True(said.Contains("Claude Code", StringComparison.Ordinal) && said.Contains("甲", StringComparison.Ordinal), "who and which project: " + said);
            True(said.Contains(vm.T("ai.allow.project.edit"), StringComparison.Ordinal), "what it asked for");
            var access = Named<ComboBox>(small, AiAllowDialog.Access);
            Eq(0, access.SelectedIndex, "唯讀 first, whatever it asked for");
            access.SelectedIndex = 1;
            Pump(() => Named<Button>(small, AiAllowDialog.Yes).IsEnabled, 5);
            MouseClick(small, Named<Button>(small, AiAllowDialog.Yes));
            Pump(() => asking.IsCompleted, 5);
            Eq((AiAllowAnswer.Yes, true), asking.Result, "允許 with 可以提修改");
            var refusing = AiAllowDialog.AskProject(window, "Claude Code", "甲", false, vm.T, vm.Prefs, false, CancellationToken.None);
            Pump(() => (found = S682cSmall()) is { } w && !ReferenceEquals(w, small) && Named<ComboBox>(w, AiAllowDialog.Access).SelectedIndex == 0, 10);
            small = found!;
            False(string.Join("\n", small.GetVisualDescendantsText()).Contains(vm.T("ai.allow.project.edit"), StringComparison.Ordinal), "asked to read: not said");
            Pump(() => Named<Button>(small, AiAllowDialog.Yes).IsEnabled, 5);
            MouseClick(small, Named<Button>(small, AiAllowDialog.No));
            Pump(() => refusing.IsCompleted, 5);
            Eq((AiAllowAnswer.No, false), refusing.Result, "取消");

            // the projects window
            Window? list = null;
            void Seen(Window w) => list = w;
            AiProjectsDialog.Opened += Seen;
            try
            {
                var shown = AiProjectsDialog.Show(window, ai, pairing, vm.T, vm.Prefs, false);
                string child = "";
                Pump(() => list is not null && S621Has(list, AiProjectsDialog.Access(a.Value)), 10);
                var all = ai.ProjectsOf(id).Result!;
                var below = all.Single(p => p.Name == "甲的子專案").Id.Value;
                child = AiProjectsDialog.Access(below);
                Named<ComboBox>(list!, AiProjectsDialog.Access(a.Value)).SelectedIndex = 1;
                Pump(() => S621Has(list!, AiProjectsDialog.Extend(a.Value)) && !Named<ComboBox>(list!, child).IsEnabled, 10);
                Eq(1, Named<ComboBox>(list!, child).SelectedIndex, "below it: 唯讀, given above");
                Eq(vm.T("ai.projects.above"), Named<TextBlock>(list!, AiProjectsDialog.Until(below)).Text, "and said so");
                True(Named<TextBlock>(list!, AiProjectsDialog.Until(a.Value)).Text!.Contains(DateTimeOffset.UtcNow.AddDays(30).ToLocalTime().ToString("yyyy-MM-dd"), StringComparison.Ordinal),
                    "until 30 days from now");
                var extend = Named<Button>(list!, AiProjectsDialog.Extend(a.Value));
                extend.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(() => Named<StackPanel>(list!, AiProjectsDialog.List).IsEnabled && S621Has(list!, AiProjectsDialog.Extend(a.Value))
                    && !ReferenceEquals(extend, Named<Button>(list!, AiProjectsDialog.Extend(a.Value))), 10);
                Named<ComboBox>(list!, AiProjectsDialog.Access(a.Value)).SelectedIndex = 2;
                Pump(() => ai.ProjectsOf(id).Result!.Single(p => p.Id == a) is { Write: true } && Named<StackPanel>(list!, AiProjectsDialog.List).IsEnabled
                    && Named<ComboBox>(list!, AiProjectsDialog.Access(a.Value)).SelectedIndex == 2, 10);

                // the AI task manager's rows
                var rows = ai.Rows(AiSeen.Nothing);
                var row = rows.Rows.Single(r => r.Pairing?.Id == id);
                Eq(AiManagerState.Paused, row.State, "已暫停");
                True(row.Projects is { } of && of.Lines.Any(l => l.Name == "甲" && l.Access == AiProjectAccess.Edit && l.Until is not null) && !of.Lines.Any(l => l.Name == "甲的子專案"),
                    "its projects, without those below a given one");

                Named<ComboBox>(list!, AiProjectsDialog.Access(a.Value)).SelectedIndex = 0;
                Pump(() => AiProjectDesk.AccessOf(ai.ProjectsOf(id).Result!.Single(p => p.Id == a)) == AiProjectAccess.None && S621Has(list!, AiProjectsDialog.Access(a.Value))
                    && Named<ComboBox>(list!, child).IsEnabled, 10);
                Named<Button>(list!, AiProjectsDialog.Close).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(() => shown.IsCompleted, 5);
            }
            finally { AiProjectsDialog.Opened -= Seen; }
        }
        finally
        {
            ai.Dispose();
            Close(window, vm);
        }
    }

    /// <summary>T761 (found in the S6.83 manual check, 2026-12-24): 延長 is inside the projects window; 「已暫停  等你決定 N」 fits its column;
    /// an AI program's draft says who wrote it, not Leaf Chat.</summary>
    [SupportedOSPlatform("windows")]
    private static void T761Shown()
    {
        var (leaf, a, _, _, _) = S683World();
        var c = S682cAi();
        string folder = NewDir("s683-ai3");
        var ai = new AiPrograms(c.Settings, folder, c.Pipe, c.Desk, []) { LeafBase = leaf };
        Guid id = Guid.NewGuid();
        var pairing = new AiPairing(id, "Claude Code", AiScope.None, DateTimeOffset.UtcNow, null, Paused: true);
        new AiLinkStore(folder).Save([pairing]);
        var (window, vm, view, _, _) = S634Open(leaf);
        var manager = new AiManagerWindow(ai, c.Settings, vm.Prefs, vm.T, false, () => { });
        try
        {
            True(ai.ProjectDesk()!.Set(id, a, AiProjectAccess.Edit).Ok, "可以提修改");
            var (made, failed) = ai.ProjectDesk()!.Call(id, "Claude Code", "leaf_note_draft", S683In(a, new() { ["title"] = "AI 的草稿", ["markdown"] = "# 草稿" }), () => true,
                CancellationToken.None).GetAwaiter().GetResult();
            False(failed, "a draft: " + made);
            var draft = Guid.Parse((string)JsonNode.Parse(made[..made.IndexOf('\n')])!["noteId"]!);

            // the projects window: 延長 inside it
            Window? list = null;
            void Seen(Window w) => list = w;
            AiProjectsDialog.Opened += Seen;
            try
            {
                var shown = AiProjectsDialog.Show(window, ai, pairing, vm.T, vm.Prefs, false);
                Pump(() => list is not null && S621Has(list, AiProjectsDialog.Extend(a.Value)), 10);
                var extend = Named<Button>(list!, AiProjectsDialog.Extend(a.Value));
                var right = extend.TranslatePoint(new Point(extend.Bounds.Width, 0), list!);
                True(right is { } r && r.X <= list!.ClientSize.Width - 4, "延長 is inside the window: " + right + " of " + list!.ClientSize.Width);
                // the date and 延長 get the whole width they ask for (a narrower font than the real one would hide it otherwise)
                var end = (Control)extend.GetVisualParent()!;
                end.Measure(Size.Infinity);
                double need = end.DesiredSize.Width - end.Margin.Left - end.Margin.Right;
                end.InvalidateMeasure();
                True(need <= end.Bounds.Width + 0.5, "the date and 延長 are not cut: " + need + " in " + end.Bounds.Width);
                Named<Button>(list!, AiProjectsDialog.Close).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(() => shown.IsCompleted, 5);
            }
            finally { AiProjectsDialog.Opened -= Seen; }

            // the AI task manager: 已暫停 and what waits, whole
            manager.Show();
            string key = id.ToString("N");
            Pump(() => S621Has(manager, MN.State(key)) && Named<TextBlock>(manager, MN.State(key)).Text?.Contains('1') == true, 15);
            var state = Named<TextBlock>(manager, MN.State(key));
            var whole = new TextBlock { Text = state.Text, FontSize = state.FontSize, FontFamily = state.FontFamily, FontWeight = state.FontWeight };
            whole.Measure(Size.Infinity);
            True(state.Text!.StartsWith(vm.T("ai.mgr.paused"), StringComparison.Ordinal), "已暫停: " + state.Text);
            True(whole.DesiredSize.Width <= state.Bounds.Width + 0.5, "the whole of 「" + state.Text + "」 fits: " + whole.DesiredSize.Width + " in " + state.Bounds.Width);

            // the draft says who wrote it
            vm.ShowProjectItem(a.Value, "note", draft);
            var page = (ProjectsPage)view.CurrentPage!;
            Pump(() => vm.Projects is { Busy: false, OpenNote: { } n } && n.Id.Value == draft && S621Has(page, NE.Draft), 10);
            string who = Named<TextBlock>(page, NE.DraftWho).Text ?? "";
            Eq(string.Format(System.Globalization.CultureInfo.InvariantCulture, vm.T("projects.note.draft"), vm.T("ai.program.gone")), who, "not paired with this Leaf Studio: said so");
            False(who.Contains("Leaf Chat", StringComparison.Ordinal), "not Leaf Chat's");
        }
        finally
        {
            manager.Close();
            ai.Dispose();
            Close(window, vm);
        }
    }
}
