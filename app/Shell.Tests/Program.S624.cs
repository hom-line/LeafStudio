extern alias leafcore;

using Avalonia.Controls;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Tasks;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.24 T434-T437 (spec _handoff/S6_24_SOURCE_CANCEL_SPEC_zh_TW.md N2-N4 A): 取消登記 in the 專案 page and the
/// 檔案總管.</summary>
internal static partial class Program
{
    private static void S624Await(ProjectsViewModel pvm, Task t) => Pump(() => t.IsCompleted && !pvm.Busy, 60);

    private static void S624Tab(ProjectsPage page, string name)
    {
        Named<RadioButton>(page, name).IsChecked = true;
        Pump(() => !page.ViewModel.Busy);
    }

    /// <summary>T434: the 專案 page. 取消登記 is for a source, not an artifact; it asks once, with what stays; 先不要
    /// changes nothing. After it the source is off the list, the file can be renamed, and the note's 來源 still says the
    /// file and version, with （已取消登記）; 打開來源 says so when the file is gone.</summary>
    private static void T434CancelInProjects()
    {
        string leaf = NewDir("s624-leaf"), files = NewDir("s624-files");
        S621Write(Path.Combine(files, "a.pdf"), "%PDF-1.4 a");
        var opened = new List<string>();
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, files, writable: true, openInSystem: opened.Add);
        try
        {
            S610SelectFiles(page, "a.pdf");
            S628Act(page, "source");
            SourceId id;
            using (var s = WorkspaceService.Open(leaf, NewDir("s624-temp")).Value)
            {
                id = s.Content(p.Id).Value.Sources.Single().Source.Id;
                True(s.Snapshots.Snapshot(id).Ok, "an artifact of it");
                True(s.Notes.Create(p.Id, "筆記", [NoteEditing.Paragraph(null, "x") with { ProvenanceRefs = ["source:" + LeafIds.Format(id)] }]).Ok, "a note that names it");
            }
            S624Await(pvm, pvm.Refresh());
            S624Tab(page, ProjectsPage.Names.TabSources);
            True(!Named<Button>(page, ProjectsPage.Names.CancelSource).IsEffectivelyEnabled, "nothing selected");
            S69Select(page, ProjectsPage.Names.Sources, 1);
            True(!Named<Button>(page, ProjectsPage.Names.CancelSource).IsEffectivelyEnabled, "not for an artifact");
            S69Select(page, ProjectsPage.Names.Sources, 0);
            S69Click(page, ProjectsPage.Names.CancelSource);
            string ask = S69Text(page, ProjectsPage.Names.CancelSourceText);
            True(Named<Control>(page, ProjectsPage.Names.CancelSourcePanel).IsEffectivelyVisible && ask.Contains("a.pdf", StringComparison.Ordinal)
                 && ask.Contains("檔案不會被刪除", StringComparison.Ordinal) && ask.Contains("成果（1 個）和筆記（1 篇）", StringComparison.Ordinal), "asked, with what stays: " + ask);
            S69Click(page, ProjectsPage.Names.CancelSourceNo);
            Eq(1, pvm.Content!.Sources.Count, "先不要: nothing changes");
            S69Click(page, ProjectsPage.Names.CancelSource);
            S69Click(page, ProjectsPage.Names.CancelSourceYes);
            True(pvm.Content!.Sources.Count == 0 && pvm.Content.Artifacts.Count == 1, "off the list, the artifact stays");
            True(S69Text(page, ProjectsPage.Names.Message).Contains("已取消登記 1", StringComparison.Ordinal), "said so: " + pvm.Message);
            True(!Named<Control>(page, ProjectsPage.Names.CancelSourcePanel).IsVisible, "the question is closed");

            S624Await(pvm, pvm.OpenNoteAsync(pvm.Content.Notes.Single()));
            pvm.ShowProvenance(0);
            True(pvm.ProvenanceText!.Contains("a.pdf（第 1 版", StringComparison.Ordinal) && pvm.ProvenanceText.EndsWith("（已取消登記）", StringComparison.Ordinal), "來源: " + pvm.ProvenanceText);
            S624Await(pvm, pvm.OpenProvenanceSource());
            Eq(Path.Combine(files, "a.pdf"), opened.Single(), "打開來源 while the file is there");
            S624Tab(page, ProjectsPage.Names.TabFiles);
            S610SelectFiles(page, "a.pdf");
            S628Act(page, "rename");
            S628Name(page, "b.pdf");
            Eq("b.pdf", S623Names(files), "now it can be renamed");
            S624Await(pvm, pvm.OpenProvenanceSource());
            True(opened.Count == 1 && pvm.Message.Contains("找不到來源檔「a.pdf」", StringComparison.Ordinal), "打開來源 says it is gone: " + pvm.Message);
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T435: the 檔案總管. 取消來源登記 only when a source is selected, in the rail and so in the right-click menu;
    /// asked once, with how many selected files are no source; then the file can be deleted. A refused move says how.
    /// At most 50.</summary>
    private static void T435CancelInExplorer()
    {
        string leaf = NewDir("s624-leaf"), files = NewDir("s624-files");
        foreach (string n in new[] { "a.txt", "b.txt", "c.txt" }) S621Write(Path.Combine(files, "sub", n), n);
        for (int i = 0; i < 51; i++) S621Write(Path.Combine(files, "many", i + ".txt"));
        var (window, vm, _, _, seed, p) = S610Open(leaf, files, writable: true);
        try
        {
            using (var s = WorkspaceService.Open(leaf, NewDir("s624-temp")).Value)
            {
                var root = s.Content(p.Id).Value.Roots.Single().Id;
                for (int i = 0; i < 51; i++) True(s.RegisterSource(p.Id, root, "many\\" + i + ".txt").Ok, "many");
            }
            var (page, ex) = S623Explorer(window, vm);
            S621Go(ex, Path.Combine(files, "sub"));
            string unsource = ExplorerPage.Names.Action("unsource");
            S623Pick(ex, "a.txt", "b.txt");
            True(!S621Has(page, unsource), "no source selected: not shown");
            S623Do(ex, ex.AskSource());
            S623Do(ex, ex.ConfirmSource(true));
            Pump(() => true);
            True(S621Has(page, unsource), "shown as soon as they are registered");
            True(ex.Error(ExplorerCodes.SourceInUse).Contains("取消來源登記", StringComparison.Ordinal), "a refusal says how");
            S623Pick(ex, "c.txt");
            True(!S621Has(page, unsource), "c.txt is no source");
            ex.SelectAll();
            Pump(() => true);
            S621Click(page, unsource);
            Pump(() => ex.AskingUnsource is not null && ex.Working == 0);
            True(ex.AskingUnsource is { Left: 1, Sources.Count: 2, Projects.Count: 1 }, "two sources, one other file");
            True(page.GetText().Contains("檔案不會被刪除", StringComparison.Ordinal), "what it means, in words");
            S621Click(page, ExplorerPage.Names.Action("unsource_no"));
            Eq(53, S623Sources(leaf, p.Id).Count, "先不要: nothing changes");
            S621Click(page, unsource);
            Pump(() => ex.AskingUnsource is not null && ex.Working == 0);
            S621Click(page, ExplorerPage.Names.Action("unsource_yes"));
            Pump(() => ex.Working == 0 && ex.Message.Contains("已取消登記 2", StringComparison.Ordinal));
            True(!ex.MessageIsError && !S621Has(page, unsource), "done, and no longer offered");
            Eq(51, S623Sources(leaf, p.Id).Count, "both are off the list");
            Eq("a.txt,b.txt,c.txt", S623Names(Path.Combine(files, "sub")), "the files are all there");
            Eq("done", ex.Ops.Rename(S621Item(Path.Combine(files, "sub", "a.txt")), "z.txt").Outcome, "and can be changed now");

            S621Go(ex, Path.Combine(files, "many"));
            ex.SelectAll();
            S623Do(ex, ex.AskUnsource());
            True(ex.AskingUnsource is null && ex.MessageIsError && ex.Message.Contains("50", StringComparison.Ordinal), "51 are too many");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T436: a file of two projects: choose which one; afterwards it says the other still has it. A task that has
    /// not ended: refused, with the task.</summary>
    private static void T436CancelTwoProjects()
    {
        string leaf = NewDir("s624-leaf"), files = NewDir("s624-files");
        S621Write(Path.Combine(files, "a.txt"), "a");
        var (window, vm, _, _, seed, p) = S610Open(leaf, files, writable: true);
        try
        {
            ProjectId q;
            SourceId ofQ;
            using (var s = WorkspaceService.Open(leaf, NewDir("s624-temp")).Value)
            {
                q = s.CreateProject(p.WorkspaceId, null, "第二個").Value.Id;
                ofQ = s.RegisterSource(q, s.AddFolder(q, files).Value.Id, "a.txt").Value.Id;
                True(s.RegisterSource(p.Id, s.Content(p.Id).Value.Roots.Single().Id, "a.txt").Ok, "the first project's too");
            }
            var task = seed.Tasks.CreateTask(S69Me, q, new TaskRequest("read.it", [new StepRequest("test.extract", ["source:" + LeafIds.Format(ofQ)])], Idempotency.Safe)).Value;
            var (page, ex) = S623Explorer(window, vm);
            S621Go(ex, files);
            S623Pick(ex, "a.txt");
            S621Click(page, ExplorerPage.Names.Action("unsource"));
            Pump(() => ex.AskingUnsource is not null && ex.Working == 0);
            True(ex.AskingUnsource!.Projects.Count == 2 && S621Has(page, ExplorerPage.Names.SourceProject), "which project");
            S623Do(ex, ex.ChooseUnsourceProject(ex.AskingUnsource.Projects.Single(x => x.Id == q.Value)));
            S623Do(ex, ex.ConfirmUnsource(true));
            True(ex.MessageIsError && ex.Message.Contains("read.it " + LeafIds.Format(task.Id)[..8], StringComparison.Ordinal), "a task uses it: " + ex.Message);
            S623Do(ex, ex.AskUnsource());
            S623Do(ex, ex.ChooseUnsourceProject(ex.AskingUnsource!.Projects.Single(x => x.Id == p.Id.Value)));
            S623Do(ex, ex.ConfirmUnsource(true));
            True(!ex.MessageIsError && ex.Message.Contains("還是專案「第二個」的來源", StringComparison.Ordinal), "the other project still has it: " + ex.Message);
            Eq(ExplorerCodes.SourceInUse, ex.Ops.Delete([S621Item(Path.Combine(files, "a.txt"))])[0].Code, "so it is still locked");
            Eq(0, S623Sources(leaf, p.Id).Count, "the first project's is cancelled");
            Eq(1, S623Sources(leaf, q).Count, "the second's is not");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T437: 改名 a second time while the page is open (it closed the program since S6.21: the name box still
    /// was in the first question).</summary>
    private static void T437RenameTwice()
    {
        string leaf = NewDir("s624-leaf"), files = NewDir("s624-files");
        S621Write(Path.Combine(files, "a.txt"), "a");
        var (window, vm, _, _, seed, _) = S610Open(leaf, files, writable: true);
        try
        {
            var (page, ex) = S623Explorer(window, vm);
            S621Go(ex, files);
            foreach (var (from, to) in new[] { ("a.txt", "b.txt"), ("b.txt", "c.txt"), ("c.txt", "d.txt") })
            {
                S623Pick(ex, from);
                S621Click(page, ExplorerPage.Names.Action("rename"));
                True(S621Has(page, "Explorer_RenameBox"), "the name box is shown for " + from);
                Named<TextBox>(page, "Explorer_RenameBox").Text = to;
                S621Click(page, ExplorerPage.Names.Action("rename_ok"));
                Pump(() => ex.Working == 0 && !ex.Loading && ex.Items.Any(i => i.Name == to), 60);
                Eq(to, S623Names(files), "renamed");
            }
        }
        finally { Close(window, vm); seed.Dispose(); }
    }
}
