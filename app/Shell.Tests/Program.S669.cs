using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;
using SN = DuplexScanPDF.Shell.UI.ShellView.Names;
using Folds = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Folds;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.69 T666-: 上一頁／下一頁, the mark to the home page, folding the chat side bar, Ctrl+B
/// (spec _handoff/S6_68_NAV_CHAT_FIXES_SPEC_zh_TW.md 2.2-2.5, K2-K7 A).</summary>
internal static partial class Program
{
    private static Button S669Button(ShellView view, string name) => view.GetVisualDescendants().OfType<Button>().First(b => b.Name == name);

    /// <summary>T666 (2.4, 2.5; K4, K5 A): the pages go back and forward with the buttons, Alt+←／→ and the mouse's side buttons; 檔案總管 keeps
    /// Alt+← for its folders; the mark goes to the home page and the conversation there stays.</summary>
    private static void T666BackForward()
    {
        var (window, vm, view) = S642Open(NewDir("s669-chat"), () => null);
        try
        {
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            var back = S669Button(view, SN.GoBack);
            var forward = S669Button(view, SN.GoForward);
            // what was gone through before this test is not part of it
            while (vm.CanGoBack) vm.GoBack();
            while (vm.CanGoForward) vm.GoForward();
            vm.Navigate(ShellViewModel.Home);
            string start = vm.CurrentKey;

            vm.Navigate(ShellViewModel.SettingsKey);
            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => true);
            True(back.IsEnabled && !forward.IsEnabled, "back can be pressed, forward not yet");
            Click(back);
            Pump(() => vm.CurrentKey == ShellViewModel.SettingsKey);
            True(forward.IsEnabled, "forward can be pressed now");
            Press(window, Avalonia.Input.Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
            Pump(() => vm.CurrentKey == start);
            Press(window, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Alt);
            Pump(() => vm.CurrentKey == ShellViewModel.SettingsKey);
            Click(forward);
            Pump(() => vm.CurrentKey == ShellViewModel.HistoryKey);
            True(!forward.IsEnabled, "nothing ahead");

            // the mouse's side buttons
            var at = new Point(window.Bounds.Width / 2, window.Bounds.Height / 2);
            window.MouseDown(at, MouseButton.XButton1, RawInputModifiers.None);
            window.MouseUp(at, MouseButton.XButton1, RawInputModifiers.None);
            Pump(() => vm.CurrentKey == ShellViewModel.SettingsKey);
            window.MouseDown(at, MouseButton.XButton2, RawInputModifiers.None);
            window.MouseUp(at, MouseButton.XButton2, RawInputModifiers.None);
            Pump(() => vm.CurrentKey == ShellViewModel.HistoryKey);

            // a new page after going back: what was ahead is gone
            vm.GoBack();
            vm.Navigate(ShellViewModel.HelpKey);
            True(!vm.CanGoForward, "a new page ends what was ahead");

            // 檔案總管 keeps Alt+← for its folders
            vm.Navigate(ShellViewModel.ExplorerKey);
            Pump(() => vm.CurrentKey == ShellViewModel.ExplorerKey);
            Pump(() => true);
            Press(window, Avalonia.Input.Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
            Pump(() => true);
            Eq(ShellViewModel.ExplorerKey, vm.CurrentKey, "Alt+← stays in 檔案總管");
            var side = new Point(window.Bounds.Width / 2, window.Bounds.Height / 2);
            window.MouseDown(side, MouseButton.XButton1, RawInputModifiers.None);
            window.MouseUp(side, MouseButton.XButton1, RawInputModifiers.None);
            Pump(() => true);
            Eq(ShellViewModel.ExplorerKey, vm.CurrentKey, "the side button stays in 檔案總管 too");
            Click(back);
            Pump(() => vm.CurrentKey == ShellViewModel.HelpKey);

            // at most 50 pages are remembered
            for (int i = 0; i < 60; i++) vm.Navigate(i % 2 == 0 ? ShellViewModel.SettingsKey : ShellViewModel.HelpKey);
            int steps = 0;
            while (vm.CanGoBack) { vm.GoBack(); steps++; }
            Eq(ShellViewModel.MaxHistory, steps, "50 pages back at most");

            // the mark: to the home page; the conversation there stays
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            Guid shown = vm.HomeChat.Id;
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => vm.CurrentKey == ShellViewModel.SettingsKey);
            Click(S669Button(view, SN.BarHome));
            Pump(() => vm.CurrentKey == ShellViewModel.Home);
            Eq(shown, vm.HomeChat.Id, "the conversation stayed");
            Click(S669Button(view, SN.GoBack));
            Pump(() => vm.CurrentKey == ShellViewModel.SettingsKey);

            // in the command palette
            True(vm.Actions.All.Any(a => a.Id == "back" && a.IsOffered) && vm.Actions.All.Any(a => a.Id == "forward" && a.IsOffered), "both in the palette");
            vm.Actions.All.Single(a => a.Id == "forward").Run!();
            Pump(() => vm.CurrentKey == ShellViewModel.Home);

            // the language: the three buttons' names follow
            vm.SetLanguage("en");
            Pump(() => ToolTip.GetTip(S669Button(view, SN.GoBack)) is string t && t.StartsWith(vm.T("shell.back"), StringComparison.Ordinal));
            vm.SetLanguage(ShellText.Zh);
        }
        finally { window.Close(); }
    }

    /// <summary>T667 (2.2, 2.3; K2, K3, K7 A): 近期對話 and 工具 fold away on their own; the five below fold into a row of icons; it is kept in the
    /// settings and comes back so.</summary>
    private static void T667SideFolds()
    {
        string settings = NewDir("s669-settings");
        var prefs = new UiPrefs(new ShellSettings { DataDirectory = settings }, () => false);
        True(!prefs.IsFolded(Folds.Tools), "nothing folded at first");
        var (window, vm, view) = S642Open(NewDir("s669-chat"), () => null);
        try
        {
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            var home = S667Home(view);
            // a conversation shown: the side bar with 工具
            True(vm.HomeChat.Open(S667Long(3)), "a conversation");
            Pump(() => Named<StackPanel>(view, HN.Tools).IsVisible);
            Control Tools() => Named<StackPanel>(view, HN.Tools).Children[1];
            Control List() => (Control)Named<StackPanel>(view, HN.Folders).Parent!;
            True(Tools().IsVisible && List().IsVisible, "both shown");

            Click(S669Button(view, HN.FoldTools));
            Pump(() => true);
            True(!Tools().IsVisible && List().IsVisible, "工具 folded, 近期對話 not");
            True(vm.Prefs.IsFolded(Folds.Tools), "kept in the window's settings");
            Click(S669Button(view, HN.FoldRecent));
            Pump(() => true);
            True(!List().IsVisible, "近期對話 folded too");
            Click(S669Button(view, HN.FoldRecent));
            Click(S669Button(view, HN.FoldTools));
            Pump(() => true);
            True(Tools().IsVisible && List().IsVisible, "both back");

            // the five below: a row of icons
            var row = Named<StackPanel>(view, HN.FootRow);
            True(!row.IsVisible && S669Button(view, HN.FootModels).IsVisible, "a list first");
            Click(S669Button(view, HN.FoldFoot));
            Pump(() => true);
            True(row.IsVisible && !S669Button(view, HN.FootModels).IsEffectivelyVisible, "a row of icons");
            Eq(5, row.Children.OfType<Button>().Count(), "five icons");
            var gear = S669Button(view, HN.FootSettings + "Icon");
            window.MouseMove(gear.TranslatePoint(new Point(gear.Bounds.Width / 2, gear.Bounds.Height / 2), window)!.Value, RawInputModifiers.None);
            Pump(() => true);
            True(ToolTip.GetTip(gear) is string tip && tip.Length > 0, "its name when the mouse is on it");
            var skills = S669Button(view, HN.FootSkills + "Icon");
            True(Avalonia.Automation.AutomationProperties.GetName(skills) is string said && said.Contains('/'), "the count is read out with the name");
            Click(S669Button(view, HN.FoldFoot));
            Pump(() => true);
            True(!row.IsVisible, "a list again");
        }
        finally { window.Close(); }

        // kept in the settings: a new window shows it folded
        prefs.Fold(Folds.Tools, true);
        prefs.Fold(Folds.Footer, true);
        var again = new UiPrefs(new ShellSettings { DataDirectory = settings }, () => false);
        True(again.IsFolded(Folds.Tools) && again.IsFolded(Folds.Footer) && !again.IsFolded(Folds.Recent), "kept");
        again.Fold(Folds.Tools, false);
        True(!new UiPrefs(new ShellSettings { DataDirectory = settings }, () => false).IsFolded(Folds.Tools), "unfolded is kept too");
        // other settings are kept beside it
        var s = new ShellSettings { DataDirectory = settings };
        s.SaveShowLabels(true);
        True(s.LoadShowLabels() && s.LoadFolded().Contains(Folds.Footer), "beside the other settings");
    }

    /// <summary>T668 (K6 A): Ctrl+B folds the side bar of the home page and opens it again, as the button beside it.</summary>
    private static void T668CtrlB()
    {
        var (window, vm, view) = S642Open(NewDir("s669-chat"), () => null);
        try
        {
            window.Width = 1400;
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            True(vm.HomeChat.Open(S667Long(3)), "a conversation");
            var side = Named<Border>(view, HN.Side);
            Pump(() => side.IsVisible);
            Named<TextBox>(view, HN.Input).Focus();
            Press(window, Avalonia.Input.Key.B, PhysicalKey.B, RawInputModifiers.Control);
            Pump(() => !side.IsVisible);
            Press(window, Avalonia.Input.Key.B, PhysicalKey.B, RawInputModifiers.Control);
            Pump(() => side.IsVisible);
            // the focus in the bar above (Codex review 5)
            S669Button(view, SN.BarHome).Focus();
            Press(window, Avalonia.Input.Key.B, PhysicalKey.B, RawInputModifiers.Control);
            Pump(() => !side.IsVisible);
            Press(window, Avalonia.Input.Key.B, PhysicalKey.B, RawInputModifiers.Control);
            Pump(() => side.IsVisible);
            // another page: Ctrl+B does nothing to the home page
            vm.Navigate(ShellViewModel.HelpKey);
            Pump(() => vm.CurrentKey == ShellViewModel.HelpKey);
            Press(window, Avalonia.Input.Key.B, PhysicalKey.B, RawInputModifiers.Control);
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            True(Named<Border>(view, HN.Side).IsVisible, "not folded from another page");
        }
        finally { window.Close(); }
    }
}
