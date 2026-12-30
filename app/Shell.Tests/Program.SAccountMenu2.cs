using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>ACCOUNT_MENU segment 2 (spec _handoff/ACCOUNT_MENU_S2_SPEC_zh_TW.md, B1-B8 all A, the user 2026-12-29): Leaf Chat's
/// settings are cards on the 設定 page. B7 A: the old tests reach the same controls there (what they check is unchanged).</summary>
internal static partial class Program
{
    private static string Am2Card(string tab) => tab switch
    {
        "general" => ShellView.ChatCardNames.General,
        "hardware" => ShellView.ChatCardNames.Hardware,
        "sampling" => ShellView.ChatCardNames.Sampling,
        _ => ShellView.ChatCardNames.Model,
    };

    /// <summary>B7 A: Leaf Chat's 設定 (the left foot's 設定) is the 設定 page at Leaf Chat's card of <paramref name="tab"/>.</summary>
    private static void Am2Settings(ShellView view, ShellViewModel vm, HomeChatView home, string tab = "")
    {
        home.ShowSettings(tab);
        Pump(() => vm.CurrentKey == ShellViewModel.SettingsKey && S621Has(view, Am2Card(tab)));
        Pump(() => true);
    }

    /// <summary>Back to Leaf Chat: its page is made again, so the view is found again.</summary>
    private static HomeChatView Am2Back(ShellView view, ShellViewModel vm)
    {
        vm.Navigate(ShellViewModel.Home);
        Pump(() => vm.CurrentKey == ShellViewModel.Home && view.GetVisualDescendants().OfType<HomeChatView>().Any());
        Pump(() => true);
        return S644Home(view);
    }

    /// <summary>B7 A: a button on Leaf Chat's cards that opens one of Leaf Chat's windows goes back to Leaf Chat. Leaf Chat's
    /// page is made again: <paramref name="prepare"/> gives the new one the test's hooks before it opens the window.</summary>
    private static HomeChatView Am2Ask(ShellView view, ShellViewModel vm, string button, Action<HomeChatView>? prepare = null)
    {
        S643Click(view, button);
        True(vm.CurrentKey == ShellViewModel.Home, button + " goes back to Leaf Chat");
        var home = S644Home(view);
        prepare?.Invoke(home);
        Pump(() => true);
        return home;
    }

    /// <summary>B2 A: types into a box of Leaf Chat's cards and leaves it (the box is written when it is left).</summary>
    private static void Am2Type(Control root, string name, string text)
    {
        var box = Named<TextBox>(root, name);
        box.Focus();
        Pump(() => box.IsFocused);
        box.Text = text;
        var away = Named<NumericUpDown>(root, HN.SetHistory);
        away.Focus();
        Pump(() => !box.IsFocused);
    }

    /// <summary>A card of the 設定 page is not wider than the window (it scrolls up and down with the page).</summary>
    private static bool Am2InsideWidth(Control c, Window w)
    {
        var at = c.TranslatePoint(new Point(0, 0), w);
        return at is { } p && p.X >= -0.5 && p.X + c.Bounds.Width <= w.Width + 0.5;
    }

    private static (Window Window, ShellViewModel Vm, ShellView View, string Chat) Am2Open(string tag)
    {
        string chat = NewDir(tag + "-chat");
        var (window, vm, view) = S642Open(chat, () => new S642Runtime(() => new ChatStart(new S643Model(), null)));
        (window.Width, window.Height) = (1400, 900);
        Pump(() => S621Has(view, HN.Bar));
        return (window, vm, view, chat);
    }

    private static Control[] Am2Cards(ShellView view) =>
        [.. new[] { ShellView.ChatCardNames.Model, ShellView.ChatCardNames.General, ShellView.ChatCardNames.Hardware, ShellView.ChatCardNames.Sampling }.Select(n => (Control)Named<Border>(view, n))];

    /// <summary>T1091 (B1, B3 A): the 設定 page has Leaf Chat's four cards one after another (模型, 一般, 硬體與效能, 取樣); 外觀 is
    /// chosen in one place only (no 外觀 on Leaf Chat's cards), Context and threads only on the 模型 card, no 語言 tab.</summary>
    private static void T1091ChatCardsOnPage()
    {
        var (window, vm, view, _) = Am2Open("t1091");
        try
        {
            Am2Settings(view, vm, S644Home(view));
            var cards = Am2Cards(view);
            var body = (Panel)cards[0].Parent!;
            int at = body.Children.IndexOf(cards[0]);
            for (int i = 1; i < cards.Length; i++) Eq(at + i, body.Children.IndexOf(cards[i]), "Leaf Chat's cards one after another: " + cards[i].Name);
            string Title(Control c) => ((TextBlock)((StackPanel)((Border)c).Child!).Children[0]).Text ?? "";
            Eq("Leaf Chat · " + vm.T("chat.v10.models"), Title(cards[0]), "模型");
            Eq("Leaf Chat · " + vm.T("chat.v10.set.tab.general"), Title(cards[1]), "一般");
            Eq("Leaf Chat · " + vm.T("chat.v10.set.tab.hardware"), Title(cards[2]), "硬體與效能");
            Eq("Leaf Chat · " + vm.T("chat.v10.set.tab.sampling"), Title(cards[3]), "取樣");
            var page = view.CurrentPage!;
            foreach (string t in new[] { "system", "light", "dark" })
                True(!S621Has(page, HN.SetTheme(t)), "no 外觀 of Leaf Chat's own: " + t);
            Eq(1, page.GetVisualDescendants().OfType<RadioButton>().Count(r => r.Name == "Theme_" + Dsp.ShellSettings.ThemeSystem), "外觀 once, in 外觀");
            foreach (int c in ChatPrefs.Contexts) True(!S621Has(page, HN.SetContext(c)), "no second Context");
            foreach (int n in ChatPrefs.ThreadChoices) True(!S621Has(page, HN.SetThreads(n)), "no second threads");
            True(page.GetVisualDescendants().OfType<RadioButton>().Any(r => r.Name == "ChatContext_8192") && page.GetVisualDescendants().OfType<RadioButton>().Any(r => r.Name == "ChatThreads_0"),
                "Context and threads on the 模型 card");
            True(!S621Has(page, HN.SetOpenStudio) && !S621Has(page, HN.SettingsTab("language")), "no 語言 tab: the language is 語言's");
            foreach (string name in new[] { HN.SetHistory, HN.SetAutoCompact, HN.SetGhost, HN.SetWorkbench, HN.SetSystem, HN.SetMemory, HN.SetEval, HN.SetNetwork, HN.SetCommands, HN.SetVoice,
                HN.BackupExport, HN.BackupImport })
                True(S621Has(cards[1], name), "一般 has " + name);
            foreach (string name in new[] { HN.SetGpu, HN.SetMaxTokens, ShellView.ChatCardNames.HwConsent(true), ShellView.ChatCardNames.HwConsent(false), HN.SetHw("cpu") })
                True(S621Has(cards[2], name), "硬體與效能 has " + name);
            foreach (string name in new[] { HN.SetQuick(0), HN.SetTempPreset, HN.SetTemp, HN.SetRepeat, HN.CloudAdd })
                True(S621Has(cards[3], name), "取樣 has " + name);
            True(!S621Has(view, HN.SettingsSave), "no 儲存設定");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T1092 (B4 A): Leaf Chat's 設定 (the list, the row of icons, the rail) opens the 設定 page at Leaf Chat's first card and
    /// puts the focus in it; the old 系統設定 window never shows; a card asked for by name is brought into view with the focus.</summary>
    private static void T1092FootSettingsOpensPage()
    {
        var (window, vm, view, _) = Am2Open("t1092");
        try
        {
            foreach (string gear in new[] { HN.FootSettings, HN.FootSettings + "Icon", HN.RailSettings })
            {
                var home = S644Home(view);
                if (gear == HN.FootSettings + "Icon") { S643Click(view, HN.FoldFoot); Pump(() => S621Has(view, gear)); }
                if (gear == HN.RailSettings) { S643Click(view, HN.SideToggle); Pump(() => S621Has(view, gear)); }
                MouseClick(window, Named<Button>(view, gear));
                Pump(() => vm.CurrentKey == ShellViewModel.SettingsKey && S621Has(view, ShellView.ChatCardNames.Model));
                var model = Named<Border>(view, ShellView.ChatCardNames.Model);
                Pump(() => Focused(window) is Visual f && f.GetVisualAncestors().Contains(model));
                True(!S621Has(view, HN.SettingsSheet), gear + ": the old window does not show");
                home = Am2Back(view, vm);
                if (gear == HN.FootSettings + "Icon") { S643Click(view, HN.FoldFoot); Pump(() => S621Has(view, HN.FootSettings)); }
                if (gear == HN.RailSettings) { S643Click(view, HN.SideToggle); Pump(() => S621Has(view, HN.FootSettings)); }
            }
            Am2Settings(view, vm, S644Home(view), "sampling");
            var sampling = Named<Border>(view, ShellView.ChatCardNames.Sampling);
            var scroll = Named<ScrollViewer>(view, "SettingsPage");
            Pump(() => sampling.TranslatePoint(new Point(0, 0), scroll) is { } p && p.Y >= -1 && p.Y < scroll.Viewport.Height);
            Pump(() => Focused(window) is Visual f && f.GetVisualAncestors().Contains(sampling));
        }
        finally { Close(window, vm); }
    }

    /// <summary>T1093 (B2, B5 A): every change on Leaf Chat's cards is in leaf-chat.json at once; the system message when its box is left
    /// (typed and not left: not yet); 硬體資訊 not asked stays not asked (neither pill) until one is pressed.</summary>
    private static void T1093ChatCardsSaveAtOnce()
    {
        var (window, vm, view, chat) = Am2Open("t1093");
        try
        {
            Am2Settings(view, vm, S644Home(view), "general");
            ChatPrefs Saved() => ChatPrefs.Load(chat);
            Named<NumericUpDown>(view, HN.SetHistory).Value = 7;
            Pump(() => Saved().HistoryTurns == 7);
            Named<CheckBox>(view, HN.SetAutoCompact).IsChecked = !Saved().AutoCompact;
            bool compact = vm.HomeChat.Prefs.AutoCompact;
            Pump(() => Saved().AutoCompact == compact);
            Named<CheckBox>(view, HN.SetGhost).IsChecked = !Saved().Ghost;
            bool ghost = vm.HomeChat.Prefs.Ghost;
            Pump(() => Saved().Ghost == ghost);
            Named<CheckBox>(view, HN.SetWorkbench).IsChecked = true;
            Pump(() => Saved().WorkbenchFiles);
            var system = Named<TextBox>(view, HN.SetSystem);
            system.Focus();
            Pump(() => system.IsFocused);
            system.Text = "簡短回答";
            Pump(() => true);
            Eq("", Saved().SystemMessage, "typed, the box not left: not saved yet");
            Named<NumericUpDown>(view, HN.SetHistory).Focus();
            Pump(() => Saved().SystemMessage == "簡短回答");
            Named<Slider>(view, HN.SetGpu).Value = 12;
            Pump(() => Saved().GpuLayers == 12);
            Named<NumericUpDown>(view, HN.SetMaxTokens).Value = 512;
            Pump(() => Saved().MaxTokens == 512);
            var full = Named<RadioButton>(view, ShellView.ChatCardNames.HwConsent(true));
            var none = Named<RadioButton>(view, ShellView.ChatCardNames.HwConsent(false));
            True(full.IsChecked != true && none.IsChecked != true && Saved().HardwareConsent is null, "not asked yet: neither pill");
            none.IsChecked = true;
            Pump(() => Saved().HardwareConsent == false);
            full.IsChecked = true;
            Pump(() => Saved().HardwareConsent == true);
            var disk = Named<CheckBox>(view, HN.SetHw("disk"));
            bool diskOn = disk.IsChecked == true;
            disk.IsChecked = !diskOn;
            Pump(() => Saved().HardwareShown.Contains("disk") == !diskOn);
            S643Click(view, HN.SetQuick(1));
            Pump(() => Saved().Temperature == 0.2 && Named<CheckBox>(view, HN.SetTempPreset).IsChecked == false);
            Named<NumericUpDown>(view, HN.SetTemp).Value = 0.35m;
            Pump(() => Saved().Temperature == 0.35);
            Named<CheckBox>(view, HN.SetTempPreset).IsChecked = true;
            Pump(() => Saved().Temperature is null && !Named<NumericUpDown>(view, HN.SetTemp).IsEnabled);
            Named<NumericUpDown>(view, HN.SetRepeat).Value = 1.2m;
            Pump(() => Saved().RepeatPenalty == 1.2);
            True(!S621Has(view, HN.SettingsSave), "no 儲存設定 to press");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T1094 (B4 A): a button on Leaf Chat's cards that opens one of Leaf Chat's windows goes back to Leaf Chat and opens it there
    /// (記憶, 評測, 匯出備份, 新增雲端模型); once only (back again: nothing opens by itself).</summary>
    private static void T1094CardsOpenChatWindows()
    {
        var (window, vm, view, chat) = Am2Open("t1094");
        try
        {
            string saved = Path.Combine(NewDir("t1094-out"), "backup.json");
            foreach (var (button, shows) in new[] { (HN.SetMemory, HN.MemorySheet), (HN.SetEval, HN.EvalSheet), (HN.BackupExport, ""), (HN.CloudAdd, HN.Explain) })
            {
                Am2Settings(view, vm, S644Home(view), button == HN.CloudAdd ? "sampling" : "general");
                var home = Am2Ask(view, vm, button, h => h.SavePath = _ => Task.FromResult<string?>(saved));
                if (button == HN.BackupExport) Pump(() => File.Exists(saved) && new FileInfo(saved).Length > 0);
                else if (button == HN.CloudAdd) Pump(() => S621Has(view, HN.Explain) || S621Has(view, HN.NetAsk));
                else Pump(() => S621Has(view, shows));
                True(vm.HomeChat.Asked is null, button + ": asked once");
                home.CloseOverlay();
                Pump(() => !home.OverlayOpen);
                home = Am2Back(view, vm);
                Pump(() => true);
                True(!home.OverlayOpen, button + ": back again, nothing opens by itself");
            }
            True(File.ReadAllText(saved).Contains(ChatBackup.Schema, StringComparison.Ordinal), "the backup written");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T1095 (B5, B6 A): Leaf Chat's cards are drawn as the page's other cards (radius, padding, background); inside them no round
    /// option buttons (only pills) and no drop-down; the number boxes have the page's radius. The left foot's panel and the account menu
    /// have the cards' radius and background.</summary>
    private static void T1095ChatCardsLook()
    {
        var (window, vm, view, _) = Am2Open("t1095");
        try
        {
            Am2Settings(view, vm, S644Home(view));
            var other = Named<Border>(view, "ComponentsCard");
            foreach (var c in Am2Cards(view).Cast<Border>())
            {
                True(c.CornerRadius == other.CornerRadius && c.CornerRadius.TopLeft == LeafMetrics.CardRadius && c.Padding == other.Padding, c.Name + ": the page's card radius and padding");
                True(c.Background is ISolidColorBrush b && other.Background is ISolidColorBrush o && b.Color == o.Color, c.Name + ": the page's card background");
                True(c.GetVisualDescendants().OfType<RadioButton>().All(r => r.Classes.Contains("segment")), c.Name + ": only pills");
                True(!c.GetVisualDescendants().OfType<ComboBox>().Any(), c.Name + ": no drop-down");
                True(c.GetVisualDescendants().OfType<NumericUpDown>().All(n => n.CornerRadius.TopLeft == LeafMetrics.ButtonRadius), c.Name + ": number boxes with the page's radius");
            }
            var card = (ISolidColorBrush)other.Background!;
            var home = Am2Back(view, vm);
            var foot = Named<Border>(view, HN.Footer);
            True(foot.CornerRadius.TopLeft == LeafMetrics.CardRadius && foot.Background is ISolidColorBrush f && f.Color == card.Color, "the left foot: the cards' radius and background");
            home.AccountPopup.IsOpen = true;
            Pump(() => true);
            var menu = (Border)home.AccountPopup.Child!;
            True(menu.Name == HN.AccountCard && menu.CornerRadius.TopLeft == LeafMetrics.CardRadius && menu.Background is ISolidColorBrush m && m.Color == card.Color,
                "the account menu: the cards' radius and background");
            home.AccountPopup.IsOpen = false;
        }
        finally { Close(window, vm); }
    }

    /// <summary>T1096 (B8): Tab goes through Leaf Chat · 一般 one item after another, from the first to the next card.</summary>
    private static void T1096ChatCardsTab()
    {
        var (window, vm, view, _) = Am2Open("t1096");
        try
        {
            Am2Settings(view, vm, S644Home(view), "general");
            var general = Named<Border>(view, ShellView.ChatCardNames.General);
            var hardware = Named<Border>(view, ShellView.ChatCardNames.Hardware);
            Pump(() => Focused(window) is Visual f && f.GetVisualAncestors().Contains(general));
            var want = new HashSet<string> { HN.SetHistory, HN.SetAutoCompact, HN.SetGhost, HN.SetWorkbench, HN.SetSystem, HN.SetMemory, HN.SetEval, HN.SetNetwork, HN.SetCommands,
                HN.BackupExport, HN.BackupImport };
            var seen = new HashSet<string>();
            bool next = false;
            for (int i = 0; i < 60 && !next; i++)
            {
                if (Focused(window) is Visual f)
                {
                    foreach (var c in f.GetSelfAndVisualAncestors().OfType<Control>()) if (c.Name is { } n && want.Contains(n)) seen.Add(n);
                    next = f.GetVisualAncestors().Contains(hardware);
                }
                Press(window, Avalonia.Input.Key.Tab, PhysicalKey.Tab);
            }
            True(seen.SetEquals(want), "Tab reaches every item of 一般: missing " + string.Join(",", want.Except(seen)));
            True(next, "and then the next card");
        }
        finally { Close(window, vm); }
    }
}
