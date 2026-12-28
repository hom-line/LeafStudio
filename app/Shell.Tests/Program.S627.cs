extern alias leafcore;

using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Agents;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Tasks;
using PN = DuplexScanPDF.Shell.UI.Projects.ProjectsPage.Names;
using EN = DuplexScanPDF.Shell.UI.Explorer.ExplorerPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.27 T446-T450 (spec _handoff/S6_27_PROJECTS_LAYOUT_SPEC_zh_TW.md V2-V6 A): the 專案 page's details
/// sections, its action rail, the commands of the tree, the words.</summary>
internal static partial class Program
{
    private static LeafSection S627Section(ProjectsPage page, string name) => Named<LeafSection>(page, name);

    private static bool S627Seen(Control page, string name) => Named<Control>(page, name).IsEffectivelyVisible;

    /// <summary>fix-tests F1 A: removes the 專案 page's "last time" (session\workspace.json) of <paramref name="leaf"/> once its window
    /// has closed: a write still on its way (a temporary file, then renamed) is waited for first, so it cannot bring the file back.</summary>
    private static void S627ForgetSession(string leaf)
    {
        string file = Path.Combine(leaf, "session", "workspace.json"), temp = file + ".tmp";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var quiet = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < 10)
        {
            if (File.Exists(temp)) quiet.Restart();
            else if (File.Exists(file))
            {
                try { File.Delete(file); }
                catch (IOException) { }
                quiet.Restart();
            }
            else if (quiet.Elapsed.TotalSeconds > 0.3) return;          // nothing written for a while: gone for good
            Thread.Sleep(20);
        }
        throw new InvalidOperationException("the 專案 page's session file stayed: " + file);
    }

    private static readonly string[] S627Sections = [PN.SectionTasks, PN.SectionRuns, PN.SectionHandoffs, PN.SectionOps];

    private static string S627Open(ProjectsPage page) => string.Join(",", S627Sections.Select(s => S627Section(page, s).IsOpen ? "1" : "0"));

    /// <summary>The rail's controls shown now, by name.</summary>
    private static string S627Rail(ProjectsPage page)
    {
        Pump(() => true);
        var rail = Named<Border>(page, PN.Rail);
        return !rail.IsEffectivelyVisible ? "" : string.Join(",", ((Panel)rail.Child!).Children.Where(c => c.IsVisible).Select(c => c.Name!["Projects".Length..]));
    }

    /// <summary>T446 (V2 A): a section without content is only its heading; with content it opens by itself (not 最近的檔案操作);
    /// closed, its summary is beside the title. A click, Enter and Space open and close it; the choice is kept after a
    /// restart, and a broken settings file is left alone. The worker's switch and question are never inside a section.</summary>
    private static void T446DetailSections()
    {
        string leaf = NewDir("s627-leaf"), data = NewDir("s627-shell"), file = Path.Combine(data, "settings.json");
        var (window, vm, view) = OpenS69(leaf, shellData: data);
        try
        {
            vm.Prefs.ShowLabels = true;
            var (page, pvm) = ShowProjects(vm, view);
            using var seed = new S69Seed(leaf);
            var p = S69Project(page, pvm, seed);
            S69Select(page, PN.Tree, S69TreeIndex(pvm, "P"));
            Eq("0,0,0,0", S627Open(page), "an empty project: headings only");
            foreach (string s in S627Sections)
            {
                var section = S627Section(page, s);
                True(section.Bounds.Height <= 44 && section.Summary == "沒有" && !section.Header.Focusable, $"{s}: {section.Bounds.Height} {section.Summary}");
            }
            True(S627Seen(page, PN.WorkerSwitch), "the worker's switch is shown");
            foreach (string n in new[] { PN.Worker, PN.WorkerSwitch, PN.WorkerConfirm })
                True(!Named<Control>(page, n).GetVisualAncestors().OfType<LeafSection>().Any(), n + " is in no section");

            S69Tasks(seed, p.Id);
            var input = seed.Text(p.Id, "in.txt", "x");
            string plan = "{\"schema\":\"leaf.plan/1\",\"nodes\":[{\"id\":\"one\",\"tool\":\"test.extract\",\"version\":\"1.0.0\",\"inputs\":[\"artifact:"
                          + LeafIds.Format(input.Id) + "\"],\"expect\":{\"outputs\":1}}]}";
            var run = seed.Orch.Start(S69Me, p.Id, Plan.Parse(plan).Value).Value;
            True(seed.Orch.CreateHandoff(S69Me, run.Id).Ok, "a handoff");
            S69Click(page, PN.Rename);
            Eq("1,1,1,0", S627Open(page), "what has content opens by itself");
            int review = pvm.Work!.Tasks.Count(t => t.State == TaskState.NeedsReview);
            True(review > 0 && pvm.Work.Tasks.Count > ProjectsPage.FirstItems, "the seed has tasks to review");
            Eq(pvm.Work.Tasks.Count, Named<ListBox>(page, PN.Tasks).ItemCount, "every task is listed, however many");

            var tasks = S627Section(page, PN.SectionTasks);
            Eq("", tasks.Summary, "open: no summary");
            True((AutomationProperties.GetName(tasks.Header) ?? "").EndsWith("已展開", StringComparison.Ordinal), "its state is in its name");
            MouseClick(window, tasks.Header);
            Pump(() => !tasks.IsOpen);
            Eq($"{pvm.Work.Tasks.Count} 個，{review} 個等你核准", tasks.Summary, "closed: the summary");
            True(!S627Seen(page, PN.Tasks) && tasks.Bounds.Height <= 44, "only its heading is left");
            Eq("1 個，1 個還沒接", Closed(PN.SectionHandoffs), "the handoffs' summary");
            Eq("1 個", Closed(PN.SectionRuns), "the runs' summary");
            string Closed(string name)
            {
                var section = S627Section(page, name);
                section.Header.Focus(NavigationMethod.Tab);
                True(section.Header.IsFocused, name + " takes the focus");
                Press(window, Avalonia.Input.Key.Space, PhysicalKey.Space);
                Pump(() => !section.IsOpen);
                return section.Summary;
            }
            S627Section(page, PN.SectionRuns).Header.Focus(NavigationMethod.Tab);
            Press(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            Eq("0,1,0,0", S627Open(page), "Enter opens the runs again");
            pvm.SetTab(1);
            Eq("0,1,0,0", S627Open(page), "an update keeps the choice");
        }
        finally { Close(window, vm); }

        var saved = JsonNode.Parse(File.ReadAllText(file))!;
        Eq((true, false, true), ((bool)saved["ShowLabels"]!, (bool)saved["ProjectsSections"]![PN.SectionTasks]!, (bool)saved["ProjectsSections"]![PN.SectionRuns]!), "saved, the rest kept");
        (window, vm, view) = OpenS69(leaf, shellData: data);
        try
        {
            var (page, pvm) = ShowProjects(vm, view);
            S69Select(page, PN.Tree, S69TreeIndex(pvm, "P"));
            Eq("0,1,0,0", S627Open(page), "kept after a restart");
            File.WriteAllText(file, "{ broken");
            MouseClick(window, S627Section(page, PN.SectionTasks).Header);
            Pump(() => S627Section(page, PN.SectionTasks).IsOpen);
            Eq("{ broken", File.ReadAllText(file), "a broken settings file is left alone");
            Eq(1, Directory.GetFiles(data, "settings*").Length, "and not copied");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T447 (V2, V6 A): 最近的檔案操作 stays closed until opened; it lists five, 顯示更多 the rest, and another
    /// project starts with five again. A failure is in words, with the code in the tooltip.</summary>
    private static void T447OperationsList()
    {
        string leaf = NewDir("s627-leaf"), folder = NewDir("s627-files");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: true);
        try
        {
            for (int i = 0; i < 5; i++)
            {
                S610SelectFiles(page);
                S628Act(page, "new_folder");
                S628Act(page, "rename_cancel");
            }
            S610SelectFiles(page, "a.txt");
            S628Act(page, "source");
            S628Act(page, "rename");
            S628Name(page, "b.txt");
            Eq(LeafErrors.SourceInUse.Code, pvm.Operations[0].Result, "renaming a source fails");
            var ops = S627Section(page, PN.SectionOps);
            True(!ops.IsOpen && ops.Summary.StartsWith("改名  ", StringComparison.Ordinal), "closed, the last one beside the title: " + ops.Summary);
            MouseClick(window, ops.Header);
            Pump(() => ops.IsOpen);
            var list = Named<ListBox>(page, PN.Operations);
            Eq((7, 5), (pvm.Operations.Count, list.ItemCount), "the first five");
            string text = string.Join("\n", list.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            True(text.Contains("沒有改名：它是已登記的來源", StringComparison.Ordinal) && !text.Contains(LeafErrors.SourceInUse.Code, StringComparison.Ordinal), text);
            var row = Named<Control>(page, PN.Row(PN.Operations, 0));
            True((ToolTip.GetTip(row) as string ?? "").Contains(LeafErrors.SourceInUse.Code, StringComparison.Ordinal), "the code is in the tooltip");
            S69Click(page, PN.ShowMore(PN.SectionOps));
            Eq((7, false), (list.ItemCount, S627Seen(page, PN.ShowMore(PN.SectionOps))), "顯示更多 lists the rest");
            S69Select(page, PN.Tree, S69TreeIndex(pvm, "W"));
            S69Select(page, PN.Tree, S69TreeIndex(pvm, "P"));
            Eq(5, list.ItemCount, "five again after another row of the tree");

            foreach (string lang in new[] { ShellText.Zh, ShellText.En })
                foreach (string code in new[] { "source_in_use", "file_name_invalid", "source_unstable", "source_outside_root", "root_invalid", "root_read_only", "root_reparse_point", "hash_mismatch", "replaced_other_name", "not_put_back", "copy_left", "other" })
                    True(ShellText.Get("projects.op.why." + code, lang) is var t && t != "projects.op.why." + code && !t.Contains('{'), lang + " " + code);
        }
        finally { seed.Dispose(); Close(window, vm); }
    }

    /// <summary>T448 (V3 A): the rail shows only what works for the tab and the selection; the questions are above it, and
    /// only on their tab.</summary>
    private static void T448ActionRail()
    {
        string leaf = NewDir("s627-leaf"), folder = NewDir("s627-files");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: false);
        try
        {
            Eq(("", "pin_here,ReadOnly"), (S627Rail(page), S628Rail(page)), "a read-only folder, nothing selected: nothing to change");
            S610SelectFiles(page, "a.txt");
            Eq(("", "open,source,copy,copy_path,properties,ReadOnly"), (S627Rail(page), S628Rail(page)), "read only: look, copy and register");
            S69Click(page, PN.MakeWritable);
            True(S627Seen(page, PN.ConfirmPanel) && S627Seen(page, PN.AskBox), "the question is shown");
            double ask = Named<Control>(page, PN.AskBox).TranslatePoint(default, page)!.Value.Y, rail = Named<Control>(page, EN.Rail).TranslatePoint(default, page)!.Value.Y;
            True(ask < rail, $"above the rail: {ask} {rail}");
            MouseClick(window, Named<RadioButton>(page, PN.TabSources));
            Pump(() => pvm.Tab == 1);
            True(!S627Seen(page, PN.AskBox), "not on another tab");
            Eq(("Extract", ""), (S627Rail(page), S628Rail(page)), "the sources tab, nothing selected");
            MouseClick(window, Named<RadioButton>(page, PN.TabFiles));
            Pump(() => pvm.Tab == 0);
            S69Click(page, PN.ConfirmWritable);
            True(!S627Seen(page, PN.AskBox), "answered: gone");
            S610SelectFiles(page, "a.txt");
            Eq("open,source,cut,copy,rename,delete,forever,copy_path,properties", S628Rail(page), "writable, a file");   // S6.83e: 永久刪除 (the user's OK)
            S610SelectFiles(page);
            Eq("new_folder,pin_here", S628Rail(page), "writable, nothing selected");
            S610SelectFiles(page, "a.txt");
            S628Act(page, "delete");
            True(S621Has(page, EN.AskPanel), "刪除 asks above the rail");
            pvm.SetTab(1);
            True(!S621Has(page, EN.AskPanel), "only on its tab");
            pvm.SetTab(0);
            S628Act(page, "delete_no");
            S628Act(page, "source");
            pvm.SetTab(1);
            S69Select(page, PN.Sources, 0);
            Eq("OpenSource,CancelSource,Extract", S627Rail(page), "a source");
            S69Click(page, PN.CancelSource);
            True(S627Seen(page, PN.CancelSourcePanel), "取消登記 asks above the rail");
            S69Click(page, PN.CancelSourceNo);
            pvm.SetTab(2);
            Eq(("", ""), (S627Rail(page), S628Rail(page)), "the notes have their own buttons");
            S69Click(page, PN.Archive);
            True(pvm.ProjectArchived || pvm.AskingArchive is null, "nothing running: archived at once");
        }
        finally { seed.Dispose(); Close(window, vm); }
    }

    /// <summary>T449 (V4, V5 A): an empty database opens 新增…; otherwise the name box and commands show after 新增… or
    /// 更多… (only for a project, with its name), one at a time; another project closes 更多…. 專案群組 and 文件筆記.</summary>
    private static void T449TreeCommands()
    {
        string leaf = NewDir("s627-leaf");
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            var (page, pvm) = ShowProjects(vm, view);
            True(S627Seen(page, PN.NewWorkspace) && S627Seen(page, PN.NameBox) && !S627Seen(page, PN.More), "an empty database: 新增 is open");
            Eq("新專案群組", AutomationProperties.GetName(Named<Button>(page, PN.NewWorkspace)), "新專案群組");
            True(S69Text(page, PN.Empty).Contains("「新專案群組」", StringComparison.Ordinal), "the hint too");
            Eq("文件筆記", Named<RadioButton>(page, PN.TabNotes).Content as string, "文件筆記");
            using var seed = new S69Seed(leaf);
            S69Project(page, pvm, seed);
            S69Name(page, "Q");
            S69Click(page, PN.NewProject);
            True(S627Seen(page, PN.NewProject), "still open for the next one");
        }
        finally { Close(window, vm); }
        S627ForgetSession(leaf);          // fix-tests F1 A: the second opening has no "last time" (the page remembers the project 0.5 s after a change)

        (window, vm, view) = OpenS69(leaf);
        try
        {
            var (page, pvm) = ShowProjects(vm, view);
            foreach (string n in new[] { PN.NameBox, PN.NewWorkspace, PN.Rename, PN.Archive, PN.More }) True(!S627Seen(page, n), n + " is not shown at first");
            MouseClick(window, Named<Button>(page, PN.New));
            Pump(() => true);
            True(S627Seen(page, PN.NewWorkspace) && Named<TextBox>(page, PN.NameBox).IsFocused, "新增… opens, ready to type");
            S69Select(page, PN.Tree, S69TreeIndex(pvm, "P"));
            MouseClick(window, Named<Button>(page, PN.More));
            Pump(() => true);
            True(S627Seen(page, PN.Rename) && S627Seen(page, PN.Archive) && S627Seen(page, PN.MoveChoices) && !S627Seen(page, PN.NewWorkspace), "更多… closes 新增…");
            Eq("P", Named<TextBox>(page, PN.NameBox).Text, "with the project's name");
            S69Select(page, PN.Tree, S69TreeIndex(pvm, "Q"));
            True(!S627Seen(page, PN.Rename) && string.IsNullOrEmpty(Named<TextBox>(page, PN.NameBox).Text), "another project closes it: P's name is not given to Q");
            MouseClick(window, Named<Button>(page, PN.More));
            S69Name(page, "Q2");
            MouseClick(window, Named<Button>(page, PN.Rename));
            Pump(() => !pvm.Busy && pvm.Project?.Name == "Q2");
            Eq("Q2", pvm.Project!.Name, "renamed");
            MouseClick(window, Named<Button>(page, PN.More));
            Pump(() => true);
            True(!S627Seen(page, PN.NameBox), "更多… again closes it");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T450: the page in light and dark (contrast) and in English; in a smaller window the rail wraps and stays
    /// inside, and every section can be scrolled to.</summary>
    private static void T450ProjectsLook()
    {
        string leaf = NewDir("s627-leaf"), folder = NewDir("s627-files"), data = NewDir("s627-shell");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        var (w0, vm0, page0, _, seed, p) = S610Open(leaf, folder, writable: true);
        S69Tasks(seed, p.Id);
        seed.Dispose();
        Close(w0, vm0);
        foreach (string theme in new[] { ShellSettings.ThemeLight, ShellSettings.ThemeDark })
        {
            var (window, vm, view) = OpenS69(leaf, shellData: data);
            try
            {
                vm.Prefs.Theme = theme;
                vm.SetLanguage(ShellText.En);
                var (page, pvm) = ShowProjects(vm, view);
                S69Select(page, PN.Tree, S69TreeIndex(pvm, "P"));
                S610SelectFiles(page, "a.txt");
                S69Click(page, PN.MakeReadOnly);
                S69Click(page, PN.MakeWritable);
                Contrast(PN.AskBox);
                S69Click(page, PN.ConfirmWritable);
                S628Act(page, "delete");
                MouseClick(window, Named<Button>(page, PN.More));
                Pump(() => true);
                Eq("Document notes", Named<RadioButton>(page, PN.TabNotes).Content as string, "English");
                foreach (string part in new[] { EN.AskPanel, EN.Rail, EN.Nav, PN.SectionPreview, PN.SectionTasks, PN.SectionRuns, PN.SectionOps }) Contrast(part);
                void Contrast(string part)
                {
                    var bad = ContrastFailures(Named<Control>(page, part), theme + "/" + part, out int n, out _);
                    True(n > 0 && bad.Count == 0, part + ": " + string.Join("; ", bad));
                }
                window.Width = 900;
                window.Height = 620;
                Pump(() => view.Bounds.Width <= 901);
                foreach (var c in ((Panel)Named<Border>(page, EN.Rail).Child!).Children.Where(c => c.IsVisible).Append(Named<Control>(page, EN.Rail)))
                {
                    var at = c.TranslatePoint(default, view)!.Value;
                    True(at.X >= 0 && at.X + c.Bounds.Width <= view.Bounds.Width && at.Y + c.Bounds.Height <= view.Bounds.Height, $"{c.Name} is inside: {at} {c.Bounds}");
                }
                var ops = S627Section(page, PN.SectionOps);
                ops.Header.BringIntoView();
                Pump(() => true);
                var scroll = ops.GetVisualAncestors().OfType<ScrollViewer>().First();
                double y = ops.Header.TranslatePoint(default, scroll)!.Value.Y;
                True(y >= -1 && y + ops.Header.Bounds.Height <= scroll.Bounds.Height + 1, $"the last section can be reached: {y} {scroll.Bounds.Height}");
            }
            finally { Close(window, vm); }
        }
    }
}
