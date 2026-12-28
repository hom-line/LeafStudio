extern alias leafcore;

using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Chat;
using leafcore::Leaf.Workspace;
using CN = DuplexScanPDF.Shell.UI.Chat.ChatCard.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.39 T510 (spec _handoff/S6_39_CHAT_SKILLS_SPEC_zh_TW.md, S5 A): the settings page shows the Skills Leaf Chat sees in a project.</summary>
internal static partial class Program
{
    private static void T510ChatSkills()
    {
        var (leaf, a, _, _, files) = S634World();
        string skills = Path.Combine(files, ChatSkills.Folder, ChatSkills.Skills);
        Directory.CreateDirectory(Path.Combine(skills, "摘要"));
        File.WriteAllText(Path.Combine(skills, "摘要", ChatSkills.File), "---\nname: 重點摘要\ndescription: 把來源整理成重點\n---\n先讀全部。\n", new UTF8Encoding(false));
        Directory.CreateDirectory(Path.Combine(skills, "壞"));
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            True(!S621Has(view, CN.Skills(0)), "nothing before Leaf Chat may read the project");
            var read = vm.Chat.SetRead(a, true);
            double longest = 0;
            var limit = Stopwatch.StartNew();
            for (bool end = false; !end;)
            {
                var one = Stopwatch.StartNew();
                Pump(() => { end = read.IsCompleted && S621Has(view, CN.Skills(0)); return true; });
                longest = Math.Max(longest, one.Elapsed.TotalSeconds);
                True(limit.Elapsed.TotalSeconds < 60, "in time");
            }
            var button = Named<Button>(view, CN.Skills(0));
            Eq("甲：" + vm.T("chat.skills").Replace("{0}", "2", StringComparison.Ordinal), AutomationProperties.GetName(button), "how many, for the project");
            True(!S621Has(view, CN.SkillList(0)), "the list is closed");
            True(!S621Has(view, CN.Skills(1)), "a project without Skills has no button");
            S634Press(view, CN.Skills(0));
            Pump(() => S621Has(view, CN.SkillList(0)));
            var lines = Named<StackPanel>(view, CN.SkillList(0)).Children.OfType<TextBlock>().Select(t => t.Text).ToList();
            Eq(vm.T("chat.skills.about"), lines[0], "what they are");
            Eq("壞 " + vm.T("chat.skills.why.missing") + "|重點摘要（摘要）：把來源整理成重點", string.Join("|", lines.Skip(1)), "names and descriptions, and why one cannot be read");
            S634Press(view, CN.Skills(0));
            Pump(() => !S621Has(view, CN.SkillList(0)));
            Console.WriteLine($"  note: T510 longest pause {longest:0.000}s");
            True(longest < 1.5, "the window stays responsive");
            // the same as Leaf Chat sees
            var listed = chat.Invoke("skill.list", a.Value)["output"]!["skills"]!.AsArray().Select(s => (string)s!["folder"]!);
            Eq("壞,摘要", string.Join(",", listed), "Leaf Chat sees the same");
            True(!Directory.EnumerateFileSystemEntries(skills, "*", SearchOption.AllDirectories).Any(f => f.EndsWith(".tmp", StringComparison.Ordinal)), "nothing written there");
        }
        finally { Close(window, vm); }
    }
}
