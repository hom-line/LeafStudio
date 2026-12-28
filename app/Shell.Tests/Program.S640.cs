extern alias leafcore;

using System.Diagnostics;
using Avalonia.Controls;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Bridge;
using PN = DuplexScanPDF.Shell.UI.Projects.ProjectsPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.40 T511 (spec _handoff/S6_40_CHAT_WORKDIR_SPEC_zh_TW.md, W2-W5 A): 在終端機開啟 in the 檔案 tab.</summary>
internal static partial class Program
{
    private static void T511ChatWorkdir()
    {
        var (leaf, a, _, _, files) = S634World();
        string sub = Path.Combine(files, "報告夾");
        Directory.CreateDirectory(sub);
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            var (page, pvm) = ShowProjects(vm, view);
            S624Await(pvm, pvm.Select(pvm.Rows.Single(r => r.Project?.Id == a)));
            S628Settle(page);
            True(pvm.Listing is { RelativePath: "" } && !S621Has(page, PN.Workdir), "not paired: no button");

            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => S621Has(view, UI.Chat.ChatCard.Names.Pair));
            using var chat = S634Paired(vm, view, pipe);
            (page, pvm) = ShowProjects(vm, view);
            S628Settle(page);
            True(pvm.Project?.Id == a && !S621Has(page, PN.Workdir), "paired, but Leaf Chat may not read the project: no button");
            var read = vm.Chat.SetRead(a, true);
            Pump(() => read.IsCompleted && S621Has(page, PN.Workdir));

            // 取消: nothing is sent
            S634Press(view, PN.Workdir);
            Pump(() => S621Has(page, PN.WorkdirPanel));
            string asked = Named<TextBlock>(page, PN.WorkdirText).Text!;
            True(asked.Contains(files, StringComparison.Ordinal) && asked.Contains("完整權限", StringComparison.Ordinal) && asked.Contains("「唯讀」也擋不住", StringComparison.Ordinal), "the full path and what it means: " + asked);
            True(!Named<Button>(page, PN.Workdir).IsEnabled, "asked once");
            S634Press(view, PN.WorkdirNo);
            Pump(() => !S621Has(page, PN.WorkdirPanel) && Named<Button>(page, PN.Workdir).IsEnabled);

            // after agy's review: a question left open does not come back after another tab
            S634Press(view, PN.Workdir);
            Pump(() => S621Has(page, PN.WorkdirPanel));
            S624Tab(page, PN.TabSources);
            S624Tab(page, PN.TabFiles);
            S628Settle(page);
            Pump(() => S621Has(page, PN.Workdir));
            True(!S621Has(page, PN.WorkdirPanel) && !pvm.WorkdirAsking, "the old question is gone");

            // a folder in it, 交給 Leaf Chat
            var went = pvm.Files.Go(sub);
            Pump(() => went.IsCompleted && pvm.Listing is { RelativePath: "報告夾" }, 30);
            S628Settle(page);
            S634Press(view, PN.Workdir);
            Pump(() => S621Has(page, PN.WorkdirPanel));
            True(Named<TextBlock>(page, PN.WorkdirText).Text!.Contains(sub, StringComparison.Ordinal), "this folder");
            var offered = chat.Event(BridgeContract.WorkdirOffered);
            double longest = 0;
            var limit = Stopwatch.StartNew();
            S634Press(view, PN.WorkdirYes);
            for (bool end = false; !end;)
            {
                var one = Stopwatch.StartNew();
                Pump(() => { end = offered.IsCompleted && S621Has(page, PN.WorkdirNote); return true; });
                longest = Math.Max(longest, one.Elapsed.TotalSeconds);
                True(limit.Elapsed.TotalSeconds < 60, "in time");
            }
            var p = offered.Result!["params"]!;
            True((string?)p["path"] == sub && (string?)p["relativePath"] == "報告夾" && (string?)p["access"] == "read", "the first event is this folder: " + p.ToJsonString());
            Eq(vm.T("projects.workdir.sent").Replace("{0}", sub, StringComparison.Ordinal), Named<TextBlock>(page, PN.WorkdirNote).Text, "it says so");
            True(!S621Has(page, PN.WorkdirPanel), "the question is gone");
            Console.WriteLine($"  note: T511 longest pause {longest:0.000}s");
            True(longest < 1.5, "the window stays responsive");

            // not connected: nothing sent, and it says so (W4 A)
            chat.Dispose();
            Pump(() => vm.Chat.Connected == 0);
            True(S621Has(page, PN.Workdir), "still paired: the button stays");
            S634Press(view, PN.Workdir);
            Pump(() => S621Has(page, PN.WorkdirNote) && Named<TextBlock>(page, PN.WorkdirNote).Text == vm.T("projects.workdir.offline"));
            True(!S621Has(page, PN.WorkdirPanel), "nothing asked");

            // the record (W5 A): one, by the person, without the full path
            var log = vm.Chat.Log();
            Pump(() => log.IsCompleted);
            var rows = log.Result!.Where(r => r.Action == BridgeContract.WorkdirOffer).ToList();
            True(rows.Count == 1 && rows[0].Status == "succeeded" && !rows[0].Targets.Contains(files, StringComparison.OrdinalIgnoreCase) && rows[0].Targets.Contains("報告夾", StringComparison.Ordinal),
                "one row, where in the project: " + string.Join(";", rows.Select(r => r.Targets)));
            // the 紀錄 page names it
            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => S621Has(view, UI.Chat.ChatLogView.Open));
            S634Press(view, UI.Chat.ChatLogView.Open);
            Pump(() => S621Has(view, UI.Chat.ChatLogView.List) && Named<ListBox>(view, UI.Chat.ChatLogView.List).ItemCount > 0);
            var lines = Named<ListBox>(view, UI.Chat.ChatLogView.List).Items.Cast<string>().ToList();
            True(lines.Any(l => l.StartsWith(vm.T("chat.action.workdir.offer") + "　", StringComparison.Ordinal) || l.Contains(vm.T("chat.action.workdir.offer") + "　", StringComparison.Ordinal))
                && !lines.Any(l => l.Contains("workdir.offer", StringComparison.Ordinal)), "by its name: " + string.Join(" | ", lines));
            S634Press(view, UI.Chat.ChatLogView.Back);
            Eq(string.Join(",", new[] { "報告夾", "報告.pdf", "清單.txt", "鎖.pdf" }.Order(StringComparer.Ordinal)),
                string.Join(",", Directory.GetFileSystemEntries(files).Select(Path.GetFileName).Order(StringComparer.Ordinal)), "nothing written");
        }
        finally { Close(window, vm); }
    }
}
