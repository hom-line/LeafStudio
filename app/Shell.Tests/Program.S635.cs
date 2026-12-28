extern alias leafcore;

using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Chat;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Bridge;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;
using CN = DuplexScanPDF.Shell.UI.Chat.ChatCard.Names;
using NE = DuplexScanPDF.Shell.UI.Projects.NoteEditorView.Names;
using WN = DuplexScanPDF.Shell.UI.Chat.ChatWaitingView;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.35 T496-T500 (spec _handoff/S6_35_CHAT_PROPOSALS_SPEC_zh_TW.md, Q1-Q6 A): the person allows drafts and proposals of Leaf
/// Chat, sees them and decides.</summary>
internal static partial class Program
{
    private static JsonObject S635Draft(string title, string text) => new() { ["title"] = title, ["markdown"] = text };

    private static void S635Allow(ShellViewModel vm, ProjectId project)
    {
        var read = vm.Chat.SetRead(project, true);
        Pump(() => read.IsCompleted);
        var write = vm.Chat.SetWrite(project, true);
        Pump(() => write.IsCompleted);
        True(vm.Chat.Projects.Single(p => p.Id == project).Write, "it may write");
    }

    private static string S635Mark(ShellView view) => (string)Named<Button>(view, CN.Mark).Content!;

    private static NoteInfo S635Note(string leaf, NoteId id)
    {
        using var s = WorkspaceService.Open(leaf, NewDir("s635-temp")).Value;
        return s.Notes.Open(id).Value;
    }

    /// <summary>T496 (Q2 A): the second box: after 可以讀取, asks about the subprojects, and off leaves the reading.</summary>
    private static void T496ChatWriteBox()
    {
        var (leaf, a, _, _, _) = S634World();
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            string? Try() => S634Error(chat.Invoke("note.create_draft", a.Value, S635Draft("x", "x")));
            var card = view.GetVisualDescendants().OfType<ChatCard>().Single();
            string asks = "";
            bool answer = true;
            card.Confirm = q => { asks = q; return Task.FromResult(answer); };
            True(!Named<CheckBox>(view, CN.Write(0)).IsEnabled, "not before 可以讀取");
            S634Tick(view, CN.Read(0), true);
            Pump(() => vm.Chat.Projects[0].Readable);
            True(Named<CheckBox>(view, CN.Write(0)) is { IsEnabled: true, IsChecked: false }, "off by default");
            Eq(LeafErrors.RegistryAccessDenied.Code, Try(), "reading only");
            (asks, answer) = ("", false);
            S634Tick(view, CN.Write(0), true);
            Pump(() => asks.Length > 0);
            True(asks.Contains("甲的子專案", StringComparison.Ordinal) && Named<CheckBox>(view, CN.Write(0)).IsChecked == false && !vm.Chat.Projects[0].Write, "the subprojects are listed; no");
            answer = true;
            S634Tick(view, CN.Write(0), true);
            Pump(() => vm.Chat.Projects[0].Write);
            True(Named<CheckBox>(view, CN.Write(1)) is { IsEnabled: false, IsChecked: true }, "the one below follows");
            Eq(null, Try(), "yes");
            S634Tick(view, CN.Write(0), false);
            Pump(() => !vm.Chat.Projects[0].Write);
            True(Named<CheckBox>(view, CN.Read(0)).IsChecked == true, "可以讀取 stays");
            Eq(LeafErrors.RegistryAccessDenied.Code, Try(), "off at once");
            S634Tick(view, CN.Write(0), true);
            Pump(() => vm.Chat.Projects[0].Write);
            S634Tick(view, CN.Read(0), false);
            Pump(() => !vm.Chat.Projects[0].Readable);
            True(!vm.Chat.Projects[0].Write && !Named<CheckBox>(view, CN.Write(0)).IsEnabled, "both are off");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T497 (Q3, Q4 A): the label counts and nothing opens by itself; 採用, 不採用, 取回; the open project's list follows.</summary>
    private static void T497ChatDrafts()
    {
        var (leaf, a, _, note, _) = S634World();
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            S635Allow(vm, a);
            vm.ShowProjectItem(a.Value, "note", note.Value);
            Pump(() => vm.Projects is { Busy: false, OpenNote: not null });
            int had = vm.Projects!.Content!.Notes.Count;
            var ids = new List<Guid>();
            foreach (string title in new[] { "留下", "不要" })
                ids.Add(Guid.Parse((string)chat.Invoke("note.create_draft", a.Value, S635Draft(title, "內容"))["output"]!["noteId"]!));
            Pump(() => vm.Chat.ToDecide == 2 && vm.Projects.Content!.Notes.Count == had + 2);
            Eq(vm.T("chat.mark.connected") + " · 2 個等你決定", S635Mark(view), "the label counts");
            True(vm.CurrentKey == ShellViewModel.ProjectsKey && vm.Projects.OpenNote!.Id == note && window.OwnedWindows.Count == 0, "nothing opened by itself");
            var page = (ProjectsPage)view.CurrentPage!;
            True(!S621Has(page, NE.Draft), "a note of the person is no draft");

            S634Press(view, CN.Mark);
            Pump(() => S621Has(view, WN.Open(1)));
            Eq("不要", vm.Chat.Waiting![0].Title, "the newest first");
            S634Press(view, WN.Open(1));
            Pump(() => vm.Projects is { Busy: false, OpenNote: { } n } && n.Id.Value == ids[0] && S621Has(page, NE.Keep));
            Eq(string.Format(System.Globalization.CultureInfo.InvariantCulture, vm.T("projects.note.draft"), "Leaf Chat"), Named<TextBlock>(page, NE.DraftWho).Text, "Leaf Chat's draft says so (S6.83 check)");
            S69Click(page, NE.Keep);
            Pump(() => vm.Chat.ToDecide == 1);
            True(S635Note(leaf, new NoteId(ids[0])) is { Lifecycle: Lifecycle.Pinned, Archived: false } && !S621Has(page, NE.Draft), "採用: a pinned note");

            S634Press(view, CN.Mark);
            Pump(() => S621Has(view, WN.Open(0)) && !S621Has(view, WN.Open(1)));
            S634Press(view, WN.Open(0));
            Pump(() => vm.Projects is { Busy: false, OpenNote: { } n } && n.Id.Value == ids[1] && S621Has(page, NE.Refuse));
            var box = Named<TextBox>(page, NE.Block(0) + "Text");
            box.Text += "！";
            Pump(() => vm.Projects.NoteDirty);
            S69Click(page, NE.Refuse);
            True(vm.Projects.OpenNote is not null, "first 儲存");
            var save = vm.Projects.SaveNote();
            Pump(() => save.IsCompleted && !vm.Projects.NoteDirty && !vm.Projects.Busy);
            S69Click(page, NE.Refuse);
            Pump(() => vm.Chat.ToDecide == 0 && vm.Projects is { Busy: false, OpenNote: null });
            Eq(had + 1, vm.Projects.Content!.Notes.Count, "不採用: out of the list");
            Eq(vm.T("chat.mark.connected"), S635Mark(view), "nothing to decide");
            S634Press(view, CN.Mark);
            Eq(ShellViewModel.SettingsKey, vm.CurrentKey, "then the label goes to the settings");

            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => S621Has(view, WN.Restore(0)));
            S634Press(view, WN.Restore(0));
            Pump(() => S621Has(view, WN.Open(0)) && vm.Chat.ToDecide == 1);
            var back = S635Note(leaf, new NoteId(ids[1]));
            True(back is { Archived: false, Lifecycle: Lifecycle.GeneratedDraft } && NoteEditing.Text(back.Document.Blocks[0], "text") == "內容！", "取回, as it was");
            S634Press(view, WN.Back);
            Pump(() => S621Has(view, DuplexScanPDF.Shell.UI.Records.HistoryPage.Names.Table));
        }
        finally { Close(window, vm); }
    }

    /// <summary>T498 (Q4 A): 原來 and 改成, also what goes; only a person accepts, after 儲存; an outdated one can only be rejected.</summary>
    private static void T498ChatProposal()
    {
        var (leaf, a, _, _, _) = S634World();
        NoteInfo note;
        using (var s = WorkspaceService.Open(leaf, NewDir("s635-temp")).Value)
            note = s.Notes.Create(a, "清單", [.. new[] { "一", "二", "三", "四" }.Select(t => NoteEditing.Paragraph(null, t))]).Value;
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            S635Allow(vm, a);
            string B(int i) => note.Document.Blocks[i].Id.ToString("D");
            void Propose(params JsonObject[] edits) => Eq(null, S634Error(chat.Invoke("note.propose", a.Value,
                new JsonObject { ["noteId"] = note.Id.Value.ToString("D"), ["baseRevision"] = 1, ["edits"] = new JsonArray([.. edits]) })), "proposed");
            Propose(new JsonObject { ["op"] = "remove", ["blockId"] = B(3) });
            Propose(new JsonObject { ["op"] = "replace", ["blockId"] = B(0), ["markdown"] = "改一" }, new JsonObject { ["op"] = "remove", ["blockId"] = B(1) },
                new JsonObject { ["op"] = "insert", ["afterBlockId"] = B(3), ["markdown"] = "五" });
            Pump(() => vm.Chat.ToDecide == 2);
            Eq(1, S635Note(leaf, note.Id).Revision, "the note has not changed");

            S634Press(view, CN.Mark);
            Pump(() => S621Has(view, WN.Open(1)));
            S634Press(view, WN.Open(0));
            Pump(() => vm.Projects is { Busy: false, ViewingProposal: not null });
            var page = (ProjectsPage)view.CurrentPage!;
            Eq("Changed:一>改一|Removed:二>|Same:>|Added:>五", string.Join("|", vm.Projects!.ViewingCompare.Select(r => r.Kind + ":" + r.Old + ">" + r.New)), "before and after");
            Pump(() => S621Has(page, NE.Compare));
            var shown = Named<ListBox>(page, NE.Compare).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            True(new[] { "一", "改一", "二", "原來", "改成", "刪除" }.All(shown.Contains), "on the page: " + string.Join(" ", shown));
            True(S69Text(page, NE.SideView).Contains("修改 1 段，新增 1 段，刪除 1 段，移動 0 段", StringComparison.Ordinal), "how much");
            var box = Named<TextBox>(page, NE.Block(2) + "Text");
            box.Text = "三！";
            Pump(() => vm.Projects.NoteDirty);
            S69Click(page, NE.Accept);
            Eq(1, S635Note(leaf, note.Id).Revision, "first 儲存");
        }
        finally { Close(window, vm); }

        // a fresh window: accept the second, and the first is outdated
        (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            Pump(() => vm.Chat.ToDecide == 2);
            Eq(vm.T("chat.mark.waiting") + " · 2 個等你決定", S635Mark(view), "counted after a new start, with nobody connected");
            S634Press(view, CN.Mark);
            Pump(() => S621Has(view, WN.Open(1)));
            S634Press(view, WN.Open(0));
            Pump(() => vm.Projects is { Busy: false, ViewingProposal: not null });
            var page = (ProjectsPage)view.CurrentPage!;
            Pump(() => S621Has(page, NE.Accept));
            S69Click(page, NE.Accept);
            Pump(() => vm.Chat.ToDecide == 1 && !vm.Projects!.Busy);
            var now = S635Note(leaf, note.Id);
            Eq("2:改一|三|四|五", now.Revision + ":" + string.Join("|", now.Document.Blocks.Select(b => NoteEditing.Text(b, "text"))), "接受");
            True(vm.Chat.Waiting!.Single(w => !w.Archived).Outdated, "the other is outdated");
            S634Press(view, CN.Mark);
            Pump(() => S621Has(view, WN.Open(0)) && !S621Has(view, WN.Open(1)));
            S634Press(view, WN.Open(0));
            Pump(() => vm.Projects is { Busy: false, ViewingProposal: not null } && S621Has(page, NE.RejectProposal));
            True(!Named<Button>(page, NE.Accept).IsEnabled && S69Text(page, NE.SideView).Contains("筆記已經改過，不能接受", StringComparison.Ordinal), "it can only be rejected");
            Eq("Same:>|Removed:四>", string.Join("|", vm.Projects!.ViewingCompare.Select(r => r.Kind + ":" + r.Old + ">" + r.New)), "compared with the version it was made for");
            S69Click(page, NE.RejectProposal);
            Pump(() => vm.Chat.ToDecide == 0);
            Eq(2, S635Note(leaf, note.Id).Revision, "拒絕 changes nothing");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T499 (Q4 A): while the bridge is off, 歷史 → Leaf Chat 的操作 → 等你決定; the record names the new actions in both languages; a long
    /// block is compared whole.</summary>
    private static void T499ChatWaitingOff()
    {
        var (leaf, a, _, _, _) = S634World();
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using (var chat = S634Paired(vm, view, pipe))
            {
                S635Allow(vm, a);
                Eq(null, S634Error(chat.Invoke("note.create_draft", a.Value, S635Draft("草稿甲", "x"))), "a draft");
                var undo = chat.Call("action.undo", new JsonObject { ["invocationId"] = Guid.NewGuid().ToString("D") })!;
                Eq(LeafErrors.RegistryNotFound.Code, S634Error((JsonObject)undo["result"]!), "nothing to undo");
            }
            var off = vm.Chat.SetOn(false);
            Pump(() => off.IsCompleted);
            True(!Named<Button>(view, CN.Mark).IsVisible, "no label");
            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => S621Has(view, ChatLogView.Open));
            S634Press(view, ChatLogView.Open);
            Pump(() => S621Has(view, ChatLogView.List) && Named<ListBox>(view, ChatLogView.List).ItemCount == 2);
            var lines = Named<ListBox>(view, ChatLogView.List).Items.Cast<string>().ToList();
            True(lines[0].Contains("收回　拒絕", StringComparison.Ordinal) && lines[1].Contains("寫草稿　完成　甲", StringComparison.Ordinal), string.Join(" / ", lines));
            S634Press(view, ChatLogView.Waiting);
            Pump(() => S621Has(view, WN.Open(0)));
            S634Press(view, WN.Open(0));
            Pump(() => vm.Projects is { Busy: false, OpenNote.Title: "草稿甲" });
        }
        finally { Close(window, vm); }
        foreach (string key in BridgeContract.Actions.Append(BridgeContract.Undo).Select(x => "chat.action." + x))
            foreach (string language in new[] { ShellText.Zh, ShellText.En })
                True(ShellText.Get(language, key) is { Length: > 0 } t && t != key, "a text for " + key);

        string zh(string key) => ShellText.Get(ShellText.Zh, key);
        string text = string.Concat(Enumerable.Range(0, 3000).Select(i => i % 7 == 0 ? "😀" : "字" + i));
        var was = NoteEditing.Paragraph(null, "短");
        var rows = ProposalCompare.Rows(new BlockDocument([was, NoteEditing.Paragraph(null, "x")]), new BlockDocument([NoteEditing.Paragraph(was, text)]), zh);
        Eq(text, string.Concat(rows.Where(r => r.Kind == CompareKind.Changed).Select(r => r.New)), "nothing is cut off");
        True(rows.All(r => r.New.Length <= ProposalCompare.MaxChars && (r.New.Length == 0 || !char.IsHighSurrogate(r.New[^1]))) && rows.Count(r => r.Kind == CompareKind.Removed) == 1, "in short lines");
        NoteBlock p = NoteEditing.Paragraph(null, "p"), q = NoteEditing.Paragraph(null, "q");
        Eq("Same,Moved", string.Join(",", ProposalCompare.Rows(new BlockDocument([p, q]), new BlockDocument([q, p]), zh).Select(r => r.Kind)), "a block that moved");
        // what the text does not show
        string Pair(NoteBlock a, NoteBlock b) => ProposalCompare.Rows(new BlockDocument([a]), new BlockDocument([b]), zh).Single() is var r ? r.Old + " > " + r.New : "";
        NoteBlock With(string kind, string json) => new(p.Id, kind, 1, (JsonObject)JsonNode.Parse(json)!, []);
        Eq("重點字\n〔粗體「重點」〕 > 重點字", Pair(With("paragraph", """{"text":"重點字","marks":[{"kind":"bold","start":0,"end":2}]}"""), With("paragraph", """{"text":"重點字"}""")), "bold that goes");
        True(Pair(With("quote", """{"text":"a","cite":"某書"}"""), With("quote", """{"text":"a"}""")) is var cite && cite.Contains("某書", StringComparison.Ordinal), "where a quote is from: " + cite);
        True(Pair(With("paragraph", """{"text":"a"}"""), With("paragraph", """{"text":"a "}""")).Split(" > ") is [var one, var two] && one != two, "only a space");
        var card = NoteBlock.Of("future_kind", new JsonObject { ["x"] = "看得到" });
        True(ProposalCompare.Rows(new BlockDocument([p]), new BlockDocument([p, card]), zh)[^1] is { Kind: CompareKind.Added } added && added.New.Contains("看得到", StringComparison.Ordinal), "a block without text");
    }

    /// <summary>T500: long drafts and proposals one after another, and looking at the longest one, while the window goes on.</summary>
    private static void T500ChatWritesBusyWindow()
    {
        var (leaf, a, _, _, _) = S634World();
        NoteInfo note;
        using (var s = WorkspaceService.Open(leaf, NewDir("s635-temp")).Value)
            note = s.Notes.Create(a, "長", [.. Enumerable.Range(0, 100).Select(i => NoteEditing.Paragraph(null, i + new string('字', 1000)))]).Value;
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            S635Allow(vm, a);
            vm.ShowProjectItem(a.Value, "note", note.Id.Value);
            Pump(() => vm.Projects is { Busy: false, OpenNote: not null });
            double longest = 0;
            void Go(Func<bool> done)
            {
                var limit = Stopwatch.StartNew();
                for (bool end = false; !end;)
                {
                    var one = Stopwatch.StartNew();
                    Pump(() => { end = done(); return true; });
                    longest = Math.Max(longest, one.Elapsed.TotalSeconds);
                    True(limit.Elapsed.TotalSeconds < 60, "in time");
                }
            }
            string draft = string.Join("\n\n", Enumerable.Range(0, 150).Select(i => "第" + i + "段" + new string('字', 900)));
            for (int i = 0; i < 18; i++)
            {
                var t = i < 15 ? chat.Start("note.create_draft", a.Value, S635Draft("草稿" + i, draft))
                    : chat.Start("note.propose", a.Value, new JsonObject
                    {
                        ["noteId"] = note.Id.Value.ToString("D"), ["baseRevision"] = 1,
                        ["edits"] = new JsonArray([.. note.Document.Blocks.Select(b => new JsonObject { ["op"] = "replace", ["blockId"] = b.Id.ToString("D"), ["markdown"] = i + new string('改', 1000) })]),
                    });
                Go(() => t.IsCompleted);
                Eq(null, S634Error((JsonObject)t.Result!["result"]!), "write " + i);
            }
            Go(() => vm.Chat.ToDecide == 18);
            S634Press(view, CN.Mark);
            Go(() => S621Has(view, WN.Open(17)));
            S634Press(view, WN.Open(0));
            var page = vm.Projects!;
            Go(() => page is { Busy: false, ViewingProposal: not null });
            var list = Named<ListBox>((ProjectsPage)view.CurrentPage!, NE.Compare);
            Go(() => list.GetVisualDescendants().OfType<ListBoxItem>().Any());
            True(list.ItemCount == 300 && list.GetVisualDescendants().OfType<ListBoxItem>().Count() < 60, "only the lines in view are built");
            list.ScrollIntoView(list.ItemCount - 1);
            Go(() => true);
            Console.WriteLine($"  note: T500 18 writes, longest pause {longest:0.000}s");
            True(longest < 1.5, "the window stays responsive");
        }
        finally { Close(window, vm); }
    }
}
