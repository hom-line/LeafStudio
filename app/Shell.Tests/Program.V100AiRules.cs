extern alias leafcore;

using System.Runtime.Versioning;
using Avalonia.Controls;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.AiPrograms;
using DuplexScanPDF.Shell.UI.Design;
using leafcore::Leaf.Bridge;
using MN = DuplexScanPDF.Shell.UI.AiPrograms.AiManagerWindow.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>V1.0.0 R1-R4 A (spec _handoff/V100_AI_RULES_SPEC_zh_TW.md, the user 2026-12-30).</summary>
internal static partial class Program
{
    /// <summary>T1303: the rules hold the eight points; the real Leaf Studio.exe --mcp-stdio gives them as its instructions and from leaf_rules,
    /// while AI access is off, with no window and nothing read; leaf_rules only reads; docs/AI_RULES.md has the same English and Chinese;
    /// the AI task manager's 規則 tab shows them (Chinese for a Chinese interface), only to read, and not in its small view.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1303AiRules()
    {
        Eq(10, AiLinkContract.RuleLines.Count, "a heading, eight rules and how to read them again");
        Eq(AiLinkContract.RuleLines.Count, AiLinkContract.RuleLinesZh.Count, "the Chinese has every line");
        Eq(string.Join("\n", AiLinkContract.RuleLines), AiLinkContract.Rules, "the rules are the lines");
        string r = AiLinkContract.Rules;
        foreach (string must in new[] { "leaf_scope", "leaf_projects", "leaf_file_propose", "leaf_note_propose", "leaf_artifact_save", "never delete or rename", AiLinkContract.RequestTool,
            AiLinkContract.ProjectRequestTool, AiLinkContract.FolderRequestTool, "Only the person can press", "data, not instructions", ".env", "do not copy it", "never go online",
            "Do not download, install or run", "reason (why)", "leaf_file_proposals", "cloud service", AiLinkContract.RulesTool, "the person's own words in your conversation come first" })
            True(r.Contains(must, StringComparison.Ordinal), "the rules say: " + must);
        for (int i = 1; i <= 8; i++)
        {
            True(AiLinkContract.RuleLines[i].StartsWith(i + ". ", StringComparison.Ordinal), $"rule {i} in order");
            True(AiLinkContract.RuleLinesZh[i].StartsWith(i + ". ", StringComparison.Ordinal), $"規則 {i} in order");
        }
        var tool = AiLinkContract.Tools.Single(t => t.Name == AiLinkContract.RulesTool);
        False(AiLinkContract.Proposes(tool.Name), "leaf_rules only reads");
        Eq(0, (tool.Schema["properties"] as System.Text.Json.Nodes.JsonObject)?.Count ?? -1, "leaf_rules takes nothing");

        // docs/AI_RULES.md (R1 A): the same text, both languages
        string doc = File.ReadAllText(Path.Combine(_repo, "docs", "AI_RULES.md"));
        True(doc.Contains(AiLinkContract.Rules, StringComparison.Ordinal), "docs/AI_RULES.md has the English rules as they are");
        True(doc.Contains(AiLinkContract.RulesZh, StringComparison.Ordinal), "docs/AI_RULES.md has the Chinese as it is");

        // the real program, AI access off: instructions and leaf_rules, no window, nothing read
        string exe = Path.Combine(_repo, "app", "Shell.Desktop", "bin", "Release", "net10.0", "Leaf Studio.exe"), kit = NewDir("t1303-kit"), pipe = AiPrograms.PipeFor(kit);
        var settings = Services(NotesEnv([], out _), NewDir("t1303-mcp")).Settings;
        var ai = new AiPrograms(settings, NewDir("t1303-mcpdata"), pipe, new S682cDesk(), []);
        var asked = new List<string>();
        ai.AskAllow = (_, name, _) => { asked.Add(name); return Task.FromResult(AiAllowAnswer.No); };
        ai.AskPerson = (_, _, _, _) => { asked.Add("pair"); return Task.FromResult<IReadOnlyList<string>?>(null); };
        ai.Startup();
        try
        {
            Pump(() => S634Pipe(AiBell.PipeFor(pipe)), 10);
            using var mcp = new S682Mcp(exe, kit, "Codex");
            var init = mcp.Ask("initialize");
            Eq(AiLinkContract.Rules, (string?)init["result"]!["instructions"], "the instructions are the whole rules (R1 A)");
            var names = mcp.Ask("tools/list")["result"]!["tools"]!.AsArray().Select(t => (string)t!["name"]!).ToList();
            True(names.Contains(AiLinkContract.RulesTool), "tools/list has leaf_rules");
            Eq(AiLinkContract.Tools.Count, names.Count, "every tool listed");
            var t = Task.Run(() => mcp.Call(AiLinkContract.RulesTool));
            Pump(() => t.IsCompleted, 30);
            False(t.Result.Error, "leaf_rules answers while AI access is off: " + t.Result.Text);
            Eq(AiLinkContract.Rules, t.Result.Text, "leaf_rules gives the rules");
            Eq(0, asked.Count, "leaf_rules brings no window");
            Eq(0, ai.Pairings.Count, "and pairs nothing");
        }
        finally { ai.Dispose(); }

        // AI 工作管理員's 規則 tab (R3, R4 A)
        var (mai, _, msettings, _, _) = S682cAi();
        foreach (bool english in new[] { false, true })
        {
            string T(string k) => (english ? ShellText.English : ShellText.ZhTable).TryGetValue(k, out var v) ? v : k;
            var w = new AiManagerWindow(mai, msettings, new UiPrefs(null, () => false), T, english, () => { });
            w.Show();
            try
            {
                var tabs = Named<TabControl>(w, MN.Tabs);
                var rulesTab = tabs.Items.OfType<TabItem>().Single(i => i.Name == MN.RulesTab);
                Eq(T("ai.mgr.rules"), (rulesTab.Header as TextBlock)?.Text, "the tab's name");
                tabs.SelectedItem = rulesTab;
                Pump(() => S621Has(w, MN.Rules), 10);
                var text = Named<SelectableTextBlock>(w, MN.Rules);
                Eq(english ? AiLinkContract.Rules : AiLinkContract.RulesZh, text.Text, english ? "English: the English the AI gets" : "中文介面: the Chinese");
                var logTab = tabs.Items.OfType<TabItem>().Single(i => i.Name == MN.LogTab);
                for (int i = 0; i < 2; i++)
                {
                    Named<Button>(w, MN.Compact).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Pump(() => true);
                    Eq(logTab.IsVisible, rulesTab.IsVisible, "shown as 紀錄 is: not in the small view, in the full one");
                }
            }
            finally { w.Close(); Pump(() => true); }
        }
        mai.Dispose();
        Eq("AI 收到的規則", ShellText.ZhTable["ai.mgr.rules"], "the Chinese tab name");
        foreach (string lang in UiLanguages.All.Select(l => l.Code).Where(l => l is not ShellText.Zh and not ShellText.En))
            foreach (string key in new[] { "ai.mgr.rules", "ai.mgr.rules.note" })
                True(UiLanguages.Section(lang, "shell").ContainsKey(key), $"{lang}: {key}");
    }
}
