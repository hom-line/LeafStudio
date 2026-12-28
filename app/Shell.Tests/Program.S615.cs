extern alias leafcore;

using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.15 T371-T378 (spec _handoff/S6_15_NOTE_LINKS_SPEC_zh_TW.md K5-K9): links between notes in the 專案 page's
/// editor (連結到筆記…, opening, 移除連結, 反向連結, renaming, grey links, links moving with the text), and an extraction
/// run that goes on after Leaf is closed and opened again (K8 A).</summary>
internal static partial class Program
{
    private static string S615Zh(string key) => ShellText.Get(ShellText.Zh, key);

    /// <summary>Notes Beta and Gamma, then Alpha (open) with "see Beta here" saved.</summary>
    private static (S611World W, NoteInfo Alpha, NoteInfo Beta, NoteInfo Gamma) S615Notes()
    {
        var w = S611Open();
        var beta = S611New(w, "Beta");
        var gamma = S611New(w, "Gamma");
        var alpha = S611New(w, "Alpha");
        S611Type(w, S611Row(0, "Text"), "see Beta here");
        S69Click(w.Page, NoteEditorView.Names.Save);
        return (w, alpha, beta, gamma);
    }

    /// <summary>Selects characters <paramref name="start"/> to <paramref name="end"/> of block 0 and presses 連結到筆記….</summary>
    private static void S615Select(S611World w, int start, int end)
    {
        var box = Named<TextBox>(w.Page, S611Row(0, "Text"));
        box.SelectionStart = start;
        box.SelectionEnd = end;
        S69Click(w.Page, S611Row(0, "LinkTo"));
    }

    /// <summary>Links "Beta" in Alpha to Beta and saves.</summary>
    private static void S615Link(S611World w, string title = "Beta")
    {
        S615Select(w, 4, 8);
        Pump(() => w.Pvm.LinkingAt is not null && w.Pvm.LinkChoices.Count > 0);
        var list = Named<ListBox>(w.Page, NoteEditorView.Names.LinkList);
        list.SelectedItem = w.Pvm.LinkChoices.First(n => n.Title == title);
        S69Click(w.Page, NoteEditorView.Names.LinkGo);
        S69Click(w.Page, NoteEditorView.Names.Save);
        Pump(() => !w.Pvm.NoteDirty && !w.Pvm.Busy);
    }

    private static string S615Button(S611World w, string name) =>
        Named<Button>(w.Page, name).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrEmpty(t)) ?? "";

    // ------------------------------------------------------------------ T371 連結到筆記… (K6 A)

    private static void T371LinkDialog()
    {
        var (w, alpha, beta, _) = S615Notes();
        try
        {
            True(Named<Control>(w.Page, S611Row(0, "LinkTo")).IsVisible, "連結到筆記… on the paragraph");
            S615Select(w, 4, 4);
            Eq(S615Zh("projects.need.link_text"), S611Message(w), "nothing selected: says to select text");
            True(!Named<Control>(w.Page, NoteEditorView.Names.LinkPanel).IsVisible, "no dialog");

            S615Select(w, 4, 8);
            Pump(() => w.Pvm.LinkChoices.Count == 2);
            True(Named<Control>(w.Page, NoteEditorView.Names.LinkPanel).IsVisible, "the dialog");
            True(S69Text(w.Page, NoteEditorView.Names.LinkText).Contains("Beta", StringComparison.Ordinal), "names the text being linked");
            Eq("Beta,Gamma", string.Join(",", w.Pvm.LinkChoices.Select(n => n.Title)), "the other notes, not this one");
            Named<TextBox>(w.Page, NoteEditorView.Names.LinkQuery).Text = "gam";
            Pump(() => w.Pvm.LinkChoices.Count == 1 && !w.Pvm.Busy);
            Eq("Gamma", w.Pvm.LinkChoices[0].Title, "found by title");
            Named<TextBox>(w.Page, NoteEditorView.Names.LinkQuery).Text = "";
            Pump(() => w.Pvm.LinkChoices.Count == 2 && !w.Pvm.Busy);
            Named<ListBox>(w.Page, NoteEditorView.Names.LinkList).SelectedItem = w.Pvm.LinkChoices.First(n => n.Title == "Beta");
            S69Click(w.Page, NoteEditorView.Names.LinkGo);
            Eq(S615Zh("projects.done.linked"), S611Message(w), "linked; saved with 儲存");
            True(!Named<Control>(w.Page, NoteEditorView.Names.LinkPanel).IsVisible, "the dialog closes");
            True(w.Pvm.NoteDirty, "not saved yet");
            True(S615Button(w, S611Row(0, "Link0")).Contains("Beta", StringComparison.Ordinal), "the link is shown: " + S615Button(w, S611Row(0, "Link0")));
            S69Click(w.Page, NoteEditorView.Names.Save);
            Pump(() => !w.Pvm.NoteDirty);
            var block = S611Stored(w, alpha.Id).Document.Blocks[0];
            Eq(beta.Id, NoteEditing.Links(block).Single().Note, "stored as a link to Beta");
            Eq("Beta", NoteEditing.Text(block, "text")[4..8], "on the word");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T372 a link opens its note

    private static void T372LinkOpens()
    {
        var (w, _, beta, _) = S615Notes();
        try
        {
            S615Link(w);
            S69Click(w.Page, S611Row(0, "Link0"));
            Pump(() => w.Pvm.OpenNote?.Id == beta.Id && !w.Pvm.Busy);
            Eq("Beta", w.Pvm.OpenNote!.Title, "Beta opened");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T373 移除連結

    private static void T373Unlink()
    {
        var (w, alpha, _, _) = S615Notes();
        try
        {
            S615Link(w);
            S69Click(w.Page, S611Row(0, "Unlink0"));
            Eq(S615Zh("projects.done.unlinked"), S611Message(w), "removed; saved with 儲存");
            True(!w.Page.Editor.GetVisualDescendants().OfType<Control>().Any(c => c.Name == S611Row(0, "Link0")), "no link shown");
            S69Click(w.Page, NoteEditorView.Names.Save);
            Pump(() => !w.Pvm.NoteDirty);
            var block = S611Stored(w, alpha.Id).Document.Blocks[0];
            Eq(0, NoteEditing.Links(block).Count, "no link stored");
            Eq("see Beta here", NoteEditing.Text(block, "text"), "the text stays");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T374 反向連結

    private static void T374Backlinks()
    {
        var (w, alpha, _, _) = S615Notes();
        try
        {
            S611Pick(w, "Beta");
            Pump(() => w.Pvm.OpenNote?.Title == "Beta" && !w.Pvm.Busy);
            True(Named<Control>(w.Page, NoteEditorView.Names.Backlinks).GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == S615Zh("projects.note.backlinks.none")), "nothing links to Beta yet");
            S611Pick(w, "Alpha");
            Pump(() => w.Pvm.OpenNote?.Title == "Alpha" && !w.Pvm.Busy);
            S615Link(w);
            S611Pick(w, "Beta");
            Pump(() => w.Pvm.OpenNote?.Title == "Beta" && w.Pvm.Backlinks.Count == 1 && !w.Pvm.Busy);
            Eq("Alpha", S615Button(w, NoteEditorView.Names.Backlink(0)), "反向連結: Alpha");
            S69Click(w.Page, NoteEditorView.Names.Backlink(0));
            Pump(() => w.Pvm.OpenNote?.Id == alpha.Id && !w.Pvm.Busy);
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T375 renamed, and a link to nothing (K5 A)

    private static void T375RenameAndMissing()
    {
        var (w, alpha, beta, _) = S615Notes();
        try
        {
            S615Link(w);
            S611Pick(w, "Beta");
            Pump(() => w.Pvm.OpenNote?.Id == beta.Id && !w.Pvm.Busy);
            S69Click(w.Page, NoteEditorView.Names.Rename);
            True(Named<Control>(w.Page, NoteEditorView.Names.RenamePanel).IsVisible, "重新命名");
            Named<TextBox>(w.Page, NoteEditorView.Names.RenameText).Text = "Beta Two";
            S69Click(w.Page, NoteEditorView.Names.RenameGo);
            Pump(() => w.Pvm.OpenNote?.Title == "Beta Two" && !w.Pvm.Busy);
            Eq(S615Zh("projects.done.renamed"), S611Message(w), "renamed");
            Eq(beta.Revision, S611Stored(w, beta.Id).Revision, "no new version");

            var cache = w.Notes.CreateNote(S69Me, w.P.Id, "Delta", Lifecycle.Cache, new BlockDocument([NoteEditing.Paragraph(null, "d")])).Value;
            var now = S611Stored(w, alpha.Id);
            var b0 = now.Document.Blocks[0];
            var links = NoteEditing.Links(b0).Append(new TextLink(9, 13, cache.Id)).ToList();
            True(w.Notes.SaveRevision(S69Me, alpha.Id, now.Revision, new BlockDocument([NoteEditing.WithLinks(b0, "see Beta here", links)])).Ok, "a link to a cache note");
            True(w.Notes.PurgeCache(S69Me).Ok, "the cache is cleared");

            S611Pick(w, "Alpha");
            Pump(() => w.Pvm.OpenNote?.Id == alpha.Id && w.Pvm.LinkTargets.Count == 2 && !w.Pvm.Busy);
            True(S615Button(w, S611Row(0, "Link0")).Contains("Beta Two", StringComparison.Ordinal), "the link shows the new title");
            var missing = Named<Button>(w.Page, S611Row(0, "Link1"));
            True(S615Button(w, S611Row(0, "Link1")).Contains(S615Zh("projects.note.link.missing"), StringComparison.Ordinal), "a link to nothing says so");
            True(!missing.IsEnabled, "and does not open");
            S611Type(w, S611Row(0, "Text"), "see Beta here!");
            S69Click(w.Page, NoteEditorView.Names.Save);
            Pump(() => !w.Pvm.NoteDirty);
            Eq(2, NoteEditing.Links(S611Stored(w, alpha.Id).Document.Blocks[0]).Count, "saved with both links (K5 A)");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T376 a link moves with the text

    private static void T376TypingKeepsLink()
    {
        var (w, alpha, beta, _) = S615Notes();
        try
        {
            S615Link(w);
            S611Type(w, S611Row(0, "Text"), "I see Beta here");
            S69Click(w.Page, NoteEditorView.Names.Save);
            Pump(() => !w.Pvm.NoteDirty);
            True(w.Pvm.Ask != NoteAsk.MarksLost, "a link is not formatting that is lost");
            var block = S611Stored(w, alpha.Id).Document.Blocks[0];
            Eq("I see Beta here", NoteEditing.Text(block, "text"), "the text typed is saved");
            Eq(new TextLink(6, 10, beta.Id), NoteEditing.Links(block).Single(), "moved with the text");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T377 Leaf closed and opened again (K8 A)

    private static void T377ExtractAfterRestart()
    {
        string leaf = NewDir("s615-leaf");
        var w = S614Open(workerOn: false, leafFolder: leaf);
        Window? again = null;
        ShellViewModel? againVm = null;
        try
        {
            var run = S614Extract(w);
            Close(w.Window, w.Vm);      // Leaf is closed: the worker never ran
            var (window, vm, view) = OpenS69(leaf, worker: S614Worker(false));
            (again, againVm) = (window, vm);
            var (page, pvm) = ShowProjects(vm, view);
            S69Select(page, ProjectsPage.Names.Tree, S69TreeIndex(pvm, "P"));
            S613On(new S613World(window, vm, page, pvm, w.Seed, w.P));
            pvm.SetTab(ProjectsViewModel.FlowsTab);
            Pump(() => !pvm.Busy);
            var info = w.Seed.Orch.ListRuns(S69Me, w.P.Id).Value.Single(r => r.Id == run.Id);
            _ = pvm.OpenRun(info);
            Pump(() => pvm.Flow?.Run.Id == run.Id && pvm.Extract is { WaitingReview: 1 } && !pvm.Busy, 30);
            S69Click(page, ExtractPanels.Names.ApproveAll);
            Pump(() => pvm.Extract is { AllApproved: true } && !pvm.Busy);
            Eq("completed", pvm.Flow!.Run.State, "the run made before the restart completed");
        }
        finally
        {
            if (again is not null) Close(again, againVm!);
            w.Seed.Dispose();
        }
    }

    // ------------------------------------------------------------------ T378 English, the QA report from 來源, the source scan

    private static void T378EnglishEvidenceSource()
    {
        foreach (string key in new[] { "projects.note.link_to", "projects.note.unlink", "projects.note.backlinks", "projects.note.rename", "projects.note.link.missing",
                     "projects.need.link_text", "projects.prov.task", "projects.prov.open_qa" })
        {
            string zh = ShellText.Get(ShellText.Zh, key), en = ShellText.Get(ShellText.En, key);
            True(zh != key && en != key && zh != en, "both languages: " + key);
        }
        var w = S614Open();
        try
        {
            S614Approved(w);
            S614Insert(w);
            w.Page.Editor.ShowAll();
            Pump(() => true);
            S69Click(w.Page, NoteEditorView.Names.Block(1) + "Source");
            Pump(() => w.Pvm.ProvenanceOrigin is not null && !w.Pvm.Busy);
            Eq("x-text", w.Pvm.ProvenanceOrigin!.Node, "the node that made the text");
            True(S69Text(w.Page, ExtractPanels.Names.ProvenanceText).Contains("x-text", StringComparison.Ordinal), "shown");
            S69Click(w.Page, ExtractPanels.Names.ProvenanceQa);
            Pump(() => w.Opened.Count > 0);
            True(File.Exists(w.Opened[^1]), "打開 QA 報告 opens the report");
        }
        finally { S614Close(w); }
        string ui = File.ReadAllText(Path.Combine(_repo, "app", "Dsp.UI", "Projects", "ProjectsViewModel.Links.cs"));
        foreach (string word in new[] { ".Submit(", ".RunNode(", ".ClaimNext(", "Http" + "Client", "Process" + ".Start", "File.Delete", "File.Write" })
            True(!ui.Contains(word, StringComparison.Ordinal), "the links page code makes and runs nothing (" + word + ")");
        True(ui.Contains("await Task.Run(() => (s.Notes.LinkStates(ids), s.Notes.Backlinks(note.Id)))", StringComparison.Ordinal), "links are read off the UI thread");
    }
}
