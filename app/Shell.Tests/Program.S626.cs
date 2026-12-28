using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.26 T442-T445 (spec _handoff/S6_26_WORKSPACE_NAV_SPEC_zh_TW.md U1-U5 A): the nine entries of the
/// navigation bar and the tabs under it.</summary>
internal static partial class Program
{
    /// <summary>The tabs shown now, by page key.</summary>
    private static List<RadioButton> S626Tabs(ShellView view) => view.GetVisualDescendants().OfType<RadioButton>()
        .Where(r => r.Name?.StartsWith("PageTab_", StringComparison.Ordinal) == true && r.IsEffectivelyVisible).ToList();

    private static string S626Checked(ShellView view) => (string)S626Tabs(view).Single(t => t.IsChecked == true).Tag!;

    private static string S626Keys(ShellView view) => string.Join(",", S626Tabs(view).Select(t => t.Tag));

    private static LeafNavChip S626Chip(ShellView view) => view.NavChips.Single(c => c.Selected);

    /// <summary>T442 (U2 A): 工作區 has the tabs 檔案和專案, 筆記, 歷史 (S6.28, P1 A) and the modes have none; a click and Left / Right
    /// open the pages; a page opened from anywhere else selects its tab and 工作區; pages keep their state.</summary>
    private static void T442WorkspaceTabs()
    {
        var (window, vm, view) = OpenR1();
        try
        {
            Eq("", S626Keys(view), "no tabs on home");
            MouseClick(window, view.NavChips[1]);
            Pump(() => true);
            Eq(ShellViewModel.ExplorerKey, vm.CurrentKey, "工作區 first opens 檔案總管");
            Eq("explorer,notes,history", S626Keys(view), "the tabs");
            Eq("檔案和專案,筆記,歷史", string.Join(",", S626Tabs(view).Select(AutomationProperties.GetName)), "their names");
            True(S626Tabs(view).All(t => t.Bounds is { Height: >= 36, Width: >= 40 }), "targets");
            var explorer = view.CurrentPage;
            var strip = S626Tabs(view)[0].GetVisualAncestors().OfType<ContentControl>().First(c => c.Name == "PageTabs");
            True(strip.Bounds.Height + strip.Margin.Top + strip.Margin.Bottom <= 48.5, $"at most 48 px: {strip.Bounds.Height}");

            MouseClick(window, S626Tabs(view)[2]);
            Pump(() => true);
            Eq(("HistoryPage", "history", "workspace"), (view.CurrentPage?.Name, S626Checked(view), S626Chip(view).Key), "a click opens 歷史");
            S626Tabs(view)[2].Focus(NavigationMethod.Tab);
            Press(window, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            Eq(ShellViewModel.HistoryKey, vm.CurrentKey, "Right stops at the last tab");
            Press(window, Avalonia.Input.Key.Left, PhysicalKey.ArrowLeft);
            Eq(ShellViewModel.NotesKey, vm.CurrentKey, "Left opens the tab before");
            True(S626Tabs(view)[1].IsFocused && ReferenceEquals(vm.NotesView, view.CurrentPage), "and the focus moves along");
            MouseClick(window, S626Tabs(view)[0]);
            True(ReferenceEquals(explorer, view.CurrentPage), "檔案總管 is the same page as before");

            foreach (var mode in ModeCatalog.All)
            {
                vm.Navigate(mode.Id);
                Pump(() => true);
                Eq(("", mode.Id), (S626Keys(view), S626Chip(view).Key), mode.Id + " has no tabs");
            }
            foreach (string key in ShellViewModel.TabPages[ShellViewModel.WorkspaceKey])
            {
                vm.Navigate(key);
                Pump(() => true);
                Eq((ShellViewModel.TabOf(key), "workspace"), (S626Checked(view), S626Chip(view).Key), key + " opened from elsewhere");
            }
        }
        finally { CloseR1(window, vm); }
    }

    /// <summary>T443 (U3 A): 工作區 opens the page used last, also after a restart; 工作區 alone at first makes no project
    /// database; an unknown saved page reads as 檔案總管; the other settings stay and a broken file is left alone.</summary>
    private static void T443WorkspaceRemembers()
    {
        string leaf = Path.Combine(NewDir("s626-leaf"), "Leaf");
        var (w0, vm0, _) = OpenS69(leaf);
        try
        {
            vm0.Navigate(ShellViewModel.WorkspaceKey);
            Pump(() => true);
            System.Threading.Thread.Sleep(300);
            Pump(() => true);
            True(vm0.CurrentKey == ShellViewModel.ExplorerKey && vm0.Projects is null && !Directory.Exists(leaf), "no database from 工作區 alone");
        }
        finally { Close(w0, vm0); }

        string data = NewDir("s626-shell"), file = Path.Combine(data, "settings.json");
        void With(Action<ShellViewModel> go)
        {
            var (window, vm, _) = Open(Services(NotesEnv([], out _), data));
            try { go(vm); Pump(() => true); }
            finally { Close(window, vm); }
        }
        With(vm =>
        {
            vm.Prefs.ShowLabels = true;
            vm.Navigate(ShellViewModel.HistoryKey);
            vm.Navigate(ShellViewModel.Home);
            vm.Navigate(ShellViewModel.HelpKey);
            vm.Navigate(ShellViewModel.WorkspaceKey);
            Eq(ShellViewModel.HistoryKey, vm.CurrentKey, "the page used last");
        });
        With(vm =>
        {
            Eq(ShellViewModel.Home, vm.CurrentKey, "Leaf Studio still starts on home");
            True(vm.Prefs.ShowLabels, "the other settings are kept");
            vm.Navigate(ShellViewModel.WorkspaceKey);
            Eq(ShellViewModel.HistoryKey, vm.CurrentKey, "also after a restart");
        });
        var saved = JsonNode.Parse(File.ReadAllText(file))!;
        saved["WorkspacePage"] = "edit";
        File.WriteAllText(file, saved.ToJsonString());
        With(vm => { vm.Navigate(ShellViewModel.WorkspaceKey); Eq(ShellViewModel.ExplorerKey, vm.CurrentKey, "not a workspace page"); });
        File.WriteAllText(file, "{ broken");
        With(vm => vm.Navigate(ShellViewModel.HistoryKey));
        Eq("{ broken", File.ReadAllText(file), "changing pages does not replace a broken file");
        Eq(1, Directory.GetFiles(data, "settings*").Length, "and makes no copy of it");
    }

    /// <summary>T444 (U4 A): 設定 has the tabs 設定 and 說明; its entry goes back to the settings from 說明, by a click and by
    /// Enter; 關於's 說明… still opens the help.</summary>
    private static void T444SettingsTabs()
    {
        var (window, vm, view) = OpenR1();
        try
        {
            MouseClick(window, view.NavChips[^1]);
            Eq(("settings,help", "settings"), (S626Keys(view), S626Checked(view)), "the tabs");
            foreach (bool click in new[] { true, false })
            {
                MouseClick(window, S626Tabs(view)[1]);
                Pump(() => true);
                Eq(("HelpPage", "settings"), (view.CurrentPage?.Name, S626Chip(view).Key), "說明");
                if (click) MouseClick(window, view.NavChips[^1]);
                else
                {
                    (view.NavList.ContainerFromIndex(view.NavList.ItemCount - 1) as Control)!.Focus(NavigationMethod.Tab);
                    Press(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
                }
                Pump(() => true);
                Eq(("SettingsPage", "settings"), (view.CurrentPage?.Name, S626Checked(view)), $"back to 設定 (click: {click})");
            }
        }
        finally { CloseR1(window, vm); }
    }

    /// <summary>T445: the tabs in English, after a language change on a workspace page, in light and dark (contrast), and
    /// in a narrow window, where they wrap instead of being cut off; the home cards open their page at once.</summary>
    private static void T445TabsLook()
    {
        foreach (string theme in new[] { ShellSettings.ThemeLight, ShellSettings.ThemeDark })
        {
            var (window, vm, view) = OpenR1(theme);
            try
            {
                foreach (string key in new[] { ShellViewModel.ExplorerKey, ShellViewModel.ProjectsKey, ShellViewModel.NotesKey })
                {
                    vm.Navigate(ShellViewModel.Home);
                    Pump(() => true);
                    MouseClick(window, Named<Button>(view.CurrentPage!, "Card_" + key));
                    Eq(key, vm.CurrentKey, "a home card opens " + key);
                }
                vm.Navigate(ShellViewModel.HistoryKey);
                vm.SetLanguage(ShellText.En);
                Pump(() => true);
                Eq("Files and projects,Notes,History", string.Join(",", S626Tabs(view).Select(AutomationProperties.GetName)), "English");
                Eq(("history", "Workspace"), (S626Checked(view), S626Chip(view).Label), "still on 歷史");
                var strip = S626Tabs(view)[0].GetVisualAncestors().OfType<ContentControl>().First(c => c.Name == "PageTabs");
                var bad = ContrastFailures(strip, theme + "/tabs", out int checkedTexts, out _);
                True(checkedTexts > 0 && bad.Count == 0, string.Join("; ", bad));
                window.Width = 360;
                Pump(() => view.Bounds.Width <= 361);
                foreach (var tab in S626Tabs(view))
                {
                    var at = tab.TranslatePoint(new Point(0, 0), view)!.Value;
                    True(at.X >= 0 && at.X + tab.Bounds.Width <= view.Bounds.Width, $"{tab.Name} inside a narrow window: {at} {tab.Bounds}");
                }
                vm.SetLanguage(ShellText.Zh);
                Pump(() => true);
            }
            finally { CloseR1(window, vm); }
        }
    }
}
