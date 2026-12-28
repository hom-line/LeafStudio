extern alias leafcore;

using System.Text.Json.Nodes;
using Avalonia.Controls;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Artifacts;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;
using CN = DuplexScanPDF.Shell.UI.Chat.ChatCard.Names;
using PN = DuplexScanPDF.Shell.UI.Projects.ProjectsPage.Names;
using WN = DuplexScanPDF.Shell.UI.Chat.ChatWaitingView;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.36 T501-T503 (spec _handoff/S6_36_CHAT_ARTIFACTS_SPEC_zh_TW.md, K1-K6 A): the person sees and decides artifacts and
/// extractions of Leaf Chat.</summary>
internal static partial class Program
{
    private static Guid S636Save(S634Chat chat, ProjectId project, string name, string kind, string text)
    {
        var r = chat.Invoke("artifact.save", project.Value, new JsonObject { ["fileName"] = name, ["mediaType"] = kind, ["text"] = text });
        Eq(null, S634Error(r), "saved " + name);
        return Guid.Parse((string)r["output"]!["artifactId"]!);
    }

    /// <summary>T501 (K3, K4 A): the plain text first; 採用, 不採用, 取回.</summary>
    private static void T501ChatArtifacts()
    {
        var (leaf, a, _, _, _) = S634World();
        var opened = new List<string>();
        var (window, vm, view, pipe, _) = S634Open(leaf, opened: opened);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            S635Allow(vm, a);
            var keep = S636Save(chat, a, "留下.md", "text/markdown", "# 標題\n內容");
            S636Save(chat, a, "不要.txt", "text/plain", new string('長', 600_000));
            Pump(() => vm.Chat.ToDecide == 2);
            S634Press(view, CN.Mark);
            Pump(() => S621Has(view, WN.Open(1)));
            S634Press(view, WN.Open(0));
            Pump(() => vm.Projects is { Busy: false, ShowsViewed: true } && S621Has(view, PN.ViewerRefuse));
            True(vm.Projects!.Viewed!.FileName == "不要.txt" && string.Concat(vm.Projects.ViewedText).Length == 600_000, "all of its text");
            S634Press(view, PN.ViewerRefuse);
            Pump(() => vm.Chat.ToDecide == 1 && vm.Projects is { Busy: false, Viewed: null });
            True(vm.Projects.Content!.Artifacts.All(x => x.FileName != "不要.txt"), "不採用: out of the list");
            S634Press(view, CN.Mark);
            Pump(() => S621Has(view, WN.Restore(0)) && S621Has(view, WN.Open(1)));
            S634Press(view, WN.Restore(0));
            Pump(() => vm.Chat.ToDecide == 2);
            S634Press(view, WN.Open(vm.Chat.Waiting!.ToList().FindIndex(w => w.Artifact == keep)));
            Pump(() => vm.Projects is { Busy: false, ShowsViewed: true } && S621Has(view, PN.ViewerKeep));
            Eq("# 標題\n內容", vm.Projects.ViewedText.Single(), "as it was sent");
            S634Press(view, PN.ViewerKeep);
            Pump(() => vm.Chat.ToDecide == 1 && vm.Projects is { Busy: false, Viewed: null });
            Eq(ArtifactState.Approved, vm.Projects.Content!.Artifacts.Single(x => x.Id.Value == keep).State, "採用");
            Eq(0, opened.Count, "no other program was started");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T502 (K3 A): a page, a picture and a table always ask before another program opens them, also after 採用.</summary>
    private static void T502ChatArtifactOpen()
    {
        var (leaf, a, _, _, _) = S634World();
        var opened = new List<string>();
        var (window, vm, view, pipe, _) = S634Open(leaf, opened: opened);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            S635Allow(vm, a);
            foreach (var (name, kind, asks) in new[] { ("頁.HTML", "text/html", true), ("圖.svg", "image/svg+xml", true), ("表.csv", "text/csv", true), ("字.txt", "text/plain", false) })
            {
                var id = S636Save(chat, a, name, kind, "<script>alert(1)</script>");
                foreach (bool kept in new[] { false, true })
                {
                    opened.Clear();
                    if (vm.Projects is not { IsOpen: true } || !kept) vm.ShowProjectItem(a.Value, "artifact", id);
                    Pump(() => vm.Projects is { Busy: false, Content: { } c } && c.Artifacts.Any(x => x.Id.Value == id));
                    var row = vm.Projects!.Content!.Artifacts.Single(x => x.Id.Value == id);
                    _ = vm.Projects.OpenArtifact(row);
                    Pump(() => vm.Projects is { Busy: false, ShowsViewed: true } && S621Has(view, PN.ViewerOpen));
                    True(opened.Count == 0 && S621Has(view, PN.ViewerKeep) == !kept && !S621Has(view, PN.OpenSource), name + ": the text first, and only its own buttons");
                    S634Press(view, PN.ViewerOpen);
                    if (asks)
                    {
                        Pump(() => S621Has(view, PN.ViewerYes));
                        S634Press(view, PN.ViewerNo);
                        Pump(() => !S621Has(view, PN.ViewerYes));
                        Eq(0, opened.Count, name + ": 不開啟");
                        S634Press(view, PN.ViewerOpen);
                        Pump(() => S621Has(view, PN.ViewerYes));
                        S634Press(view, PN.ViewerYes);
                    }
                    Pump(() => opened.Count == 1);
                    True(opened[0].EndsWith(name, StringComparison.Ordinal), "its own name");
                    if (kept) S634Press(view, PN.ViewerClose);
                    else S634Press(view, PN.ViewerKeep);
                    Pump(() => vm.Projects is { Busy: false, Viewed: null });
                }
            }
        }
        finally { Close(window, vm); }
    }

    /// <summary>T503 (K5 A): the 專案 page was never opened: the worker starts all the same; the results wait for the person, who approves.</summary>
    private static void T503ChatExtraction()
    {
        var (leaf, a, _, _, files) = S634World();
        File.WriteAllBytes(Path.Combine(files, "三頁.pdf"), S614Pdf());
        Guid pdf;
        using (var s = WorkspaceService.Open(leaf, NewDir("s636-temp")).Value)
        {
            pdf = s.RegisterSource(a, s.Content(a).Value.Roots[0].Id, "三頁.pdf").Value.Id.Value;
        }
        var (window, vm, view, pipe, _) = S634Open(leaf, worker: S614Worker(false));
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            S635Allow(vm, a);
            JsonObject Start() => chat.Invoke("extract.start", a.Value, new JsonObject { ["sourceId"] = pdf.ToString("D"), ["mode"] = "ocr", ["firstPage"] = 1, ["lastPage"] = 2 });
            Eq(LeafErrors.ToolUnavailable.Code, S634Error(Start()), "the worker is off here");
            using (var s = WorkspaceService.Open(leaf, NewDir("s636-temp")).Value) True(s.Worker.Enable(a).Ok, "the person turns it on");
            var made = Start();
            Eq(null, S634Error(made), "started");
            var run = Guid.Parse((string)made["output"]!["runId"]!);
            True(vm.CurrentKey == ShellViewModel.SettingsKey, "nothing opened by itself");
            Pump(() => vm.Chat.Waiting?.Any(w => w.Run == run) == true && vm.Chat.ToDecide == 1);
            S634Press(view, CN.Mark);
            Pump(() => S621Has(view, WN.Open(0)));
            S634Press(view, WN.Open(0));
            Pump(() => vm.Projects is { Busy: false, Tab: ProjectsViewModel.FlowsTab, Extract.WaitingReview: 2 } p && p.Flow!.Run.Id.Value == run);
            var ok = vm.Projects!.ApproveAll();
            Pump(() => ok.IsCompleted);
            vm.Navigate(ShellViewModel.Home);                 // the next step does not need the page
            Pump(() => vm.Chat.ToDecide == 1 && vm.Chat.Waiting![0].Run == run);
            vm.Chat.Show(vm.Chat.Waiting![0]);
            Pump(() => vm.Projects is { Busy: false, Extract.WaitingReview: 2 });
            ok = vm.Projects.ApproveAll();
            Pump(() => ok.IsCompleted && vm.Projects is { Busy: false, CanInsert: true } && vm.Chat.ToDecide == 0);
            Eq("completed", (string?)chat.Invoke("task.get", a.Value, new JsonObject { ["id"] = run.ToString("D"), ["kind"] = "run" })["output"]!["state"], "done");
        }
        finally { Close(window, vm); }
    }
}
