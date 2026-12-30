// S4.10 R1 tests T64-T68 (_handoff/S4_10_R1_FRAME_HOME_SETTINGS_SPEC_zh_TW.md 3): Leaf colours app-wide and the
// appearance choice, the capsule navigation bar, home and settings, a contrast sweep of every page in light and dark,
// and UI-thread slices. Headless and automated: at most AUTOMATED_PASS_ONLY (CLAUDE.md section 2).
using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Branding;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Edit;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    /// <summary>The Nc* names of the shell and notes styles and the Leaf token each one carries (spec 1.4).</summary>
    private static readonly (string Nc, string Leaf)[] NcMap =
    [
        ("NcPage", "Page"), ("NcBar", "Bar"), ("NcCard", "Card"), ("NcCardHover", "CardHover"), ("NcBorder", "Border"),
        ("NcText", "Text"), ("NcMuted", "Muted"), ("NcAccent", "Accent"), ("NcAccentSoft", "AccentSoft"), ("NcWarn", "Danger"),
        ("NcInvalid", "Invalid"), ("NcPrimaryFill", "PrimaryFill"), ("NcOnPrimary", "OnPrimary"),
    ];

    private static string _r1Shell = "";

    private static (Window Window, ShellViewModel Vm, ShellView View) OpenR1(string? theme = null)
    {
        _r1Shell = NewDir("shell-r1");
        var (window, vm, view) = Open(Services(NotesEnv([], out _), _r1Shell));
        vm.Prefs.Animations = ShellSettings.AnimationsOff;
        if (theme is not null) vm.Prefs.Theme = theme;
        Pump(() => true);
        return (window, vm, view);
    }

    private static void CloseR1(Window window, ShellViewModel vm)
    {
        vm.Prefs.Theme = ShellSettings.ThemeSystem;
        Close(window, vm);
        Eq(ThemeVariant.Default, Application.Current!.RequestedThemeVariant, "application theme back to Windows");
    }

    private static Color ResourceColor(Control c, string key)
    {
        True(c.TryFindResource(key, c.ActualThemeVariant, out object? v) && v is ISolidColorBrush, $"{key} is a brush in {c.ActualThemeVariant}");
        return ((ISolidColorBrush)v!).Color;
    }

    /// <summary>T64: every Nc* name reads back as its Leaf colour in light and dark (one palette, D110 A); the
    /// appearance choice switches the whole application at once and is saved without losing the other fields.</summary>
    private static void T64AppColours()
    {
        foreach (string theme in new[] { ShellSettings.ThemeLight, ShellSettings.ThemeDark })
        {
            var (window, vm, view) = OpenR1(theme);
            try
            {
                var variant = theme == ShellSettings.ThemeDark ? ThemeVariant.Dark : ThemeVariant.Light;
                Eq(variant, Application.Current!.RequestedThemeVariant, "application theme " + theme);
                Eq(variant, view.ActualThemeVariant, "shell theme " + theme);
                foreach (var (nc, leaf) in NcMap)
                {
                    Eq(LeafColors.For(variant)[leaf], ResourceColor(view, nc), $"{nc} = Leaf {leaf} ({theme})");
                    Eq(LeafColors.For(variant)[leaf], ResourceColor(view, LeafColors.Key(leaf)), $"{LeafColors.Key(leaf)} app-wide ({theme})");
                }
                var page = ResourceColor(view, "NcPage");
                True(view.Background is ISolidColorBrush b && b.Color == page, "the shell's background is the page colour");
            }
            finally { CloseR1(window, vm); }
        }

        string shell = NewDir("shell64");
        var s = new ShellSettings { DataDirectory = shell };
        Eq(ShellSettings.ThemeSystem, s.LoadUiTheme(), "no file: appearance follows Windows");
        s.SaveLanguageChoice(ShellText.En);
        s.SaveUiAnimations(ShellSettings.AnimationsOff);
        s.SaveSplash(false);
        s.SaveShowLabels(true);
        var notes = NotesEnv([], out _);
        var (w2, vm2, view2) = Open(Services(notes, shell));
        try
        {
            Eq(ThemeVariant.Default, Application.Current!.RequestedThemeVariant, "follow Windows at start");
            vm2.Prefs.Theme = ShellSettings.ThemeDark;
            Pump(() => true);
            Eq(ThemeVariant.Dark, view2.ActualThemeVariant, "dark at once, no restart");
            Eq(ThemeVariant.Dark, w2.ActualThemeVariant, "the window follows");
            var o = JsonNode.Parse(File.ReadAllText(Path.Combine(shell, "settings.json")))!;
            Eq("dark", (string?)o["UiTheme"], "appearance saved");
            Eq(ShellText.En, (string?)o["UiLanguage"], "language kept");
            Eq("off", (string?)o["UiAnimations"], "animation choice kept");
            Eq(false, (bool?)o["Splash"], "start-up animation choice kept");
            Eq(true, (bool?)o["ShowLabels"], "label choice kept");
            vm2.Prefs.ShowLabels = false;
            vm2.Prefs.Theme = ShellSettings.ThemeLight;
            Pump(() => true);
            Eq(ThemeVariant.Light, view2.ActualThemeVariant, "light at once");
            Eq(ShellSettings.ThemeLight, new UiPrefs(s, () => false).Theme, "appearance read back");
        }
        finally { CloseR1(w2, vm2); }
        File.WriteAllText(Path.Combine(shell, "settings.json"), "{\"Version\": 1, \"UiTheme\": \"purple\"}");
        Eq(ShellSettings.ThemeSystem, s.LoadUiTheme(), "unknown appearance reads as system");
        Throws<ArgumentException>(() => new UiPrefs(s, () => false).Theme = "purple", "unknown appearance refused");
    }

    /// <summary>T65: the capsule navigation bar: ten entries (S6.26 U1 A: home, 工作區, S6.61 工作台, the six modes, settings), glyph + Chinese / English name and
    /// tooltip, 40 px targets; real Tab into the bar and Right / Left move between pages; the current entry shows its
    /// text (widening in at most 0.2 s, then still), the others only the glyph; text labels on shows all; a click opens a
    /// page.</summary>
    private static void T65NavBar()
    {
        var (window, vm, view) = OpenR1();
        try
        {
            Eq("home,workspace,workbench,collection,repair,edit,translate,report,restore,settings", string.Join(",", view.NavItems.Select(n => n.Key)), "navigation order (S6.26 U1 A; S6.61 G1 A: + workbench)");
            var chips = view.NavChips;
            Eq(10, chips.Count, "ten entries (S6.26 U1 A; S6.61: + workbench)");
            foreach (var c in chips)
            {
                var item = vm.Bar.First(n => n.Key == c.Key);
                Eq(item.Label, AutomationProperties.GetName(c), c.Key + " accessible name");
                Eq(item.Label, ToolTip.GetTip(c) as string, c.Key + " tooltip");
                True(c.Bounds.Width >= 40 && c.Bounds.Height >= 40, $"{c.Key} 40 px target {c.Bounds}");
                True(LeafGlyphs.All.Any(g => g.Id == LeafNavChip.GlyphFor(c.Key)) && LeafNavChip.GlyphFor(c.Key) != "more", c.Key + " has its own glyph");
            }
            Eq(ShellViewModel.Home, vm.CurrentKey, "home first");
            True(chips[0].Selected && chips[0].LabelShown, "the current entry shows its text");
            True(chips.Skip(1).All(c => !c.LabelShown), "the others only their glyph");
            var settingsChip = chips[^1];
            True(settingsChip.TranslatePoint(new Point(0, 0), window)!.Value.X > window.Bounds.Width * 0.75, "settings sits at the right end");

            view.GetVisualDescendants().OfType<LeafMarkView>().First(m => m.Name == "BarMark").Focus(NavigationMethod.Pointer);
            int tabs = 0;
            bool InNav() => Focused(window) is Visual f && (ReferenceEquals(f, view.NavList) || f.GetVisualAncestors().Contains(view.NavList));
            while (!InNav() && tabs < 40) { Press(window, Avalonia.Input.Key.Tab, PhysicalKey.Tab); tabs++; }
            True(InNav(), $"Tab reaches the navigation bar ({tabs} presses)");
            Measurements["t65_tabs_to_nav"] = tabs;
            Press(window, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            Eq(ShellViewModel.ExplorerKey, vm.CurrentKey, "Right opens the next page (工作區, S6.26)");
            Press(window, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            Eq(ShellViewModel.WorkbenchKey, vm.CurrentKey, "then 工作台 (S6.61)");
            Press(window, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            Eq(ShellViewModel.CollectionKey, vm.CurrentKey, "Right opens the first mode");
            Press(window, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            Eq(ShellViewModel.RepairKey, vm.CurrentKey, "Right again");
            Press(window, Avalonia.Input.Key.Left, PhysicalKey.ArrowLeft);
            Eq(ShellViewModel.CollectionKey, vm.CurrentKey, "Left goes back");
            (view.NavList.ContainerFromIndex(5) as Control)!.Focus(NavigationMethod.Tab);
            Press(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            Eq(ShellViewModel.EditKey, vm.CurrentKey, "Enter opens the focused entry");
            Press(window, Avalonia.Input.Key.Left, PhysicalKey.ArrowLeft);
            Press(window, Avalonia.Input.Key.Left, PhysicalKey.ArrowLeft);
            Eq(ShellViewModel.CollectionKey, vm.CurrentKey, "back to collection");
            True(chips[3].Selected && chips[3].LabelShown && !chips[0].LabelShown, "the text moved with the page");

            MouseClick(window, settingsChip);
            Eq(ShellViewModel.SettingsKey, vm.CurrentKey, "a click opens settings");
            Eq("SettingsPage", view.CurrentPage?.Name, "settings page shown");

            vm.Prefs.Animations = ShellSettings.AnimationsOn;
            var sw = Stopwatch.StartNew();
            MouseClick(window, chips[5]);
            True(chips[5].TimerRunning || chips[5].LabelWidthNow > 0, "the text widens in");
            Pump(() => chips.All(c => !c.TimerRunning), 5);
            double took = sw.Elapsed.TotalSeconds;
            True(took <= LeafNavChip.Seconds + 0.25, $"widening stopped in {took:0.000}s");
            Measurements["t65_nav_widen_s"] = Math.Round(took, 3);
            True(chips[5].LabelShown && chips[5].LabelWidthNow > 20, "the edit entry's text shown");

            vm.Prefs.ShowLabels = true;
            Pump(() => chips.All(c => !c.TimerRunning), 5);
            True(chips.All(c => c.LabelShown), "text labels on: every entry shows its text");
            vm.Prefs.ShowLabels = false;
            Pump(() => chips.All(c => !c.TimerRunning), 5);
            True(chips.Where(c => !c.Selected).All(c => !c.LabelShown), "text labels off again");

            vm.SetLanguage(ShellText.En);
            Pump(() => true);
            Eq("Home", AutomationProperties.GetName(view.NavChips[0]), "English names after a language change");
            Eq("Page navigation", AutomationProperties.GetName(view.NavList), "bar name in English");
            vm.SetLanguage(ShellText.Zh);
            Pump(() => true);
        }
        finally { CloseR1(window, vm); }
    }

    /// <summary>T66: home cards (names kept, glyph, one line, preview pill) and the brand mark the start-up animation
    /// docks to; the settings page's segmented choices by real clicks (appearance, animation, labels) are saved; the
    /// language and start-up choices are still radio buttons with their old names.</summary>
    private static void T66HomeSettings()
    {
        var (window, vm, view) = OpenR1();
        try
        {
            var home = view.CurrentPage!;
            Eq("HomePage", home.Name, "home page");
            var cards = home.GetVisualDescendants().OfType<Button>().Where(b => b.Name?.StartsWith("Card_", StringComparison.Ordinal) == true).ToList();
            Eq("Card_explorer,Card_projects,Card_notes," + string.Join(",", ModeCatalog.All.Select(m => "Card_" + m.Id)), string.Join(",", cards.Select(c => c.Name)), "card names (S6.26 U5 A: the workspace pages first)");
            foreach (var c in cards)
            {
                True(c.GetVisualDescendants().OfType<LeafIcon>().Any(i => i.Bounds.Width >= 48), c.Name + " has a 48 px glyph");
                True(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(c)) && ToolTip.GetTip(c) is string, c.Name + " name and tooltip");
            }
            Eq(ModeCatalog.All.Count(m => m.IsPreview), home.GetVisualDescendants().OfType<LeafPill>().Count(), "a pill on each preview card");
            var mark = home.GetVisualDescendants().OfType<LeafMarkView>().Single(m => m.Name == "BrandMark");
            Eq(40.0, mark.Bounds.Width, "brand mark size for the start-up animation");
            True(home.GetVisualDescendants().OfType<LeafVein>().Count() == 1, "one leaf vein ornament");
            MouseClick(window, cards[0]);
            Eq(ShellViewModel.ExplorerKey, vm.CurrentKey, "a card opens its page");

            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            var page = view.CurrentPage!;
            RadioButton R(string name) => page.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == name);
            foreach (string n in new[] { "Theme_system", "Theme_light", "Theme_dark", "Anim_system", "Anim_on", "Anim_off", "Labels_on", "Labels_off",
                "Lang_" + ShellText.System, "Lang_" + ShellText.Zh, "Lang_" + ShellText.En, "Splash_on", "Splash_off" })
            {
                var r = R(n);
                True(r.Bounds.Height >= 36 && r.Bounds.Width >= 40, $"{n} target {r.Bounds}");
                True(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(r)), n + " named");
            }
            True(R("Theme_system").IsChecked == true && R("Anim_off").IsChecked == true && R("Labels_off").IsChecked == true, "choices shown as set");
            MouseClick(window, R("Theme_dark"));
            Eq(ShellSettings.ThemeDark, vm.Prefs.Theme, "appearance by a click");
            Eq(ThemeVariant.Dark, view.ActualThemeVariant, "dark at once");
            MouseClick(window, R("Anim_on"));
            Eq(ShellSettings.AnimationsOn, vm.Prefs.Animations, "animation by a click");
            MouseClick(window, R("Labels_on"));
            True(vm.Prefs.ShowLabels, "labels by a click");
            Pump(() => view.NavChips.All(c => !c.TimerRunning), 5);
            True(view.NavChips.All(c => c.LabelShown), "labels shown in the bar");
            R("Theme_light").Focus(NavigationMethod.Tab);
            Press(window, Avalonia.Input.Key.Space, PhysicalKey.Space);
            Eq(ShellSettings.ThemeLight, vm.Prefs.Theme, "appearance by the keyboard (Space)");
            var o = JsonNode.Parse(File.ReadAllText(Path.Combine(_r1Shell, "settings.json")))!;
            Eq("light", (string?)o["UiTheme"], "appearance saved");
            Eq("on", (string?)o["UiAnimations"], "animation saved");
            Eq(true, (bool?)o["ShowLabels"], "labels saved");
            var back = new UiPrefs(new ShellSettings { DataDirectory = _r1Shell }, () => false);
            True(back.Theme == ShellSettings.ThemeLight && back.Animations == ShellSettings.AnimationsOn && back.ShowLabels, "choices read back by a fresh settings object");
            MouseClick(window, R("Labels_off"));
            True(!vm.Prefs.ShowLabels, "labels off by a click");
            foreach (string n in new[] { "SettingsMessage", "AboutName", "EngineStatus", "AlgoStatus" })
                True(page.GetVisualDescendants().OfType<Control>().Any(c => c.Name == n), n + " kept");
        }
        finally { CloseR1(window, vm); }
    }

    /// <summary>Every visible, enabled text of <paramref name="root"/> against the first solid background behind it.</summary>
    private static List<string> ContrastFailures(Control root, string where, out int checkedTexts, out double worst)
    {
        var fails = new List<string>();
        int n = 0;
        double low = double.MaxValue;
        var page = ResourceColor(root, "NcPage");
        foreach (var v in root.GetVisualDescendants().OfType<Control>())
        {
            if (!v.IsEffectivelyVisible || !v.IsEffectivelyEnabled || v.Bounds.Width < 1 || v.Bounds.Height < 1) continue;
            Color? fore = null;
            double size = 14;
            bool bold = false, icon = false;
            string label;
            switch (v)
            {
                case TextBlock t when !string.IsNullOrWhiteSpace(t.Text) && t.Foreground is ISolidColorBrush f:
                    fore = f.Color; size = t.FontSize; bold = t.FontWeight >= FontWeight.SemiBold; label = t.Text!; break;
                case TextPresenter tp when !string.IsNullOrWhiteSpace(tp.Text) && tp.Foreground is ISolidColorBrush f2:
                    fore = f2.Color; label = tp.Text!; break;
                case LeafIcon i when i.Foreground is ISolidColorBrush f3:
                    fore = f3.Color; icon = true; label = "icon " + i.Glyph; break;
                default: continue;
            }
            if (fore is not { } fc || fc.A < 200) continue;
            if (v.GetVisualAncestors().OfType<Control>().Any(a => a.Opacity < 0.99 || !a.IsEffectivelyEnabled)) continue;
            var back = BackgroundOf(v) ?? page;
            double c = LeafColors.Contrast(fc, back);
            double min = icon ? 3 : (size >= 24 || (bold && size >= 18.66) ? 3 : 4.5);
            n++;
            low = Math.Min(low, c - min);
            if (c < min) fails.Add($"{where}: '{label}' {fc} on {back} = {c:0.00} < {min}");
        }
        checkedTexts = n;
        worst = low;
        return fails;
    }

    private static Color? BackgroundOf(Visual v)
    {
        for (var a = v.GetVisualParent(); a is not null; a = a.GetVisualParent())
        {
            IBrush? b = a switch
            {
                Border br => br.Background,
                Panel p => p.Background,
                ContentPresenter cp => cp.Background,
                TemplatedControl tc => tc.Background,
                _ => null,
            };
            if (b is ISolidColorBrush s && s.Color.A >= 200 && s.Opacity >= 0.99) return s.Color;
        }
        return null;
    }

    /// <summary>T67: every page of the shell (and the S4.3a text dialog) in light and dark: each visible enabled text
    /// at least 4.5:1 (3:1 for large text), each Leaf icon at least 3:1 against what lies behind it; the text dialog is
    /// not white in dark (D114 A).</summary>
    private static void T67ContrastSweep()
    {
        int total = 0;
        double worst = double.MaxValue;
        var all = new List<string>();
        foreach (string theme in new[] { ShellSettings.ThemeLight, ShellSettings.ThemeDark })
        {
            var (window, vm, view) = OpenR1(theme);
            try
            {
                foreach (var item in vm.Nav)
                {
                    vm.Navigate(item.Key);
                    Pump(() => true);
                    all.AddRange(ContrastFailures(view, $"{theme}/{item.Key}", out int n, out double w));
                    total += n;
                    worst = Math.Min(worst, w);
                }
                vm.Navigate(ShellViewModel.EditKey);
                Pump(() => true);
                var edit = (EditPage)view.CurrentPage!;
                edit.OpenTextDialog(null);
                Pump(() => true);
                var apply = edit.GetVisualDescendants().OfType<Button>().First(b => b.Name == "EditTextApply");
                var dialog = apply.GetVisualAncestors().OfType<Border>().First(b => b.Width == 320);
                var back = (dialog.Background as ISolidColorBrush)?.Color;
                Eq(ResourceColor(view, "NcCard"), back, $"text dialog uses the card colour ({theme})");
                if (theme == ShellSettings.ThemeDark) True(back != Colors.White, "text dialog not white in dark");
                all.AddRange(ContrastFailures(dialog, $"{theme}/text-dialog", out int dn, out double dw));
                total += dn;
                worst = Math.Min(worst, dw);
            }
            finally { CloseR1(window, vm); }
        }
        // the floating panels (S4.3b-S4.3c): PDF tools, signing, signature list, trusted roots (real engine), watermark,
        // header and footer
        foreach (string theme in new[] { ShellSettings.ThemeLight, ShellSettings.ThemeDark })
        {
            string dir = NewDir("contrast67-" + theme);
            var engine = RealEngine();
            var (window, vm, page, tools, panel, pdf) = OpenPdfTools(engine, dir, "s43b-plain.pdf");
            try
            {
                vm.Prefs.Animations = ShellSettings.AnimationsOff;
                vm.Prefs.Theme = theme;
                Pump(() => true);
                void Sweep(Control c, string name)
                {
                    Pump(() => true);
                    True(c.IsEffectivelyVisible, name + " open");
                    all.AddRange(ContrastFailures(c, $"{theme}/{name}", out int n, out double w));
                    total += n;
                    worst = Math.Min(worst, w);
                }
                foreach (string tool in PdfToolsViewModel.ToolKeys)
                {
                    Wait(panel.Open(tool));
                    Sweep(panel, "pdftools-" + tool);
                }
                var sign = page.GetVisualDescendants().OfType<SignPanel>().Single();
                Wait(sign.Open(pdf));
                Sweep(sign, "sign");
                var list = page.GetVisualDescendants().OfType<SignatureListPanel>().Single();
                Wait(list.Open(pdf));
                Sweep(list, "signature-list");
                var roots = page.GetVisualDescendants().OfType<TrustRootsPanel>().Single();
                Wait(roots.Open());
                Sweep(roots, "trust-roots");
                vm.Navigate(ShellViewModel.CollectionKey);
                Pump(() => true);
                var collection = view0(vm);
                Click(collection.GetVisualDescendants().OfType<Button>().First(x => x.Name == DuplexScanPDF.Shell.UI.Collection.CollectionPage.Names.WatermarkSettings));
                Pump(() => collection.GetVisualDescendants().OfType<DuplexScanPDF.Shell.UI.Collection.WatermarkPanel>().Any(x => x.IsEffectivelyVisible), 10);
                Sweep(collection.GetVisualDescendants().OfType<DuplexScanPDF.Shell.UI.Collection.WatermarkPanel>().Single(), "watermark");
                Click(collection.GetVisualDescendants().OfType<Button>().First(x => x.Name == DuplexScanPDF.Shell.UI.Collection.CollectionPage.Names.HeaderFooterSettings));
                Pump(() => collection.GetVisualDescendants().OfType<DuplexScanPDF.Shell.UI.Collection.HeaderFooterPanel>().Any(x => x.IsEffectivelyVisible), 10);
                Sweep(collection.GetVisualDescendants().OfType<DuplexScanPDF.Shell.UI.Collection.HeaderFooterPanel>().Single(), "header-footer");
            }
            finally { vm.Prefs.Theme = ShellSettings.ThemeSystem; Close(window, vm); engine.Dispose(); }
            Control view0(ShellViewModel m) => ((ShellView)window.Content!).CurrentPage!;
        }
        Measurements["t67_checked"] = total;
        Measurements["t67_tightest_margin"] = Math.Round(worst, 2);
        Measurements["t67_failures"] = all.Count;
        foreach (string f in all.Take(40)) Console.WriteLine("  contrast: " + f);
        True(total > 200, $"{total} texts and icons checked");
        True(all.Count == 0, $"contrast failures: {all.Count} (first: {all.FirstOrDefault()})");
    }

    /// <summary>T68: switching pages (after each was made once) and switching appearance never hold the UI thread for
    /// 0.1 s; with nothing changing, no navigation timer runs.</summary>
    private static void T68Slices()
    {
        double before = _maxUiSlice;
        var (window, vm, view) = OpenR1(ShellSettings.ThemeLight);
        try
        {
            vm.Prefs.Animations = ShellSettings.AnimationsOn;
            var first = Stopwatch.StartNew();
            foreach (var item in vm.Nav) { vm.Navigate(item.Key); Pump(() => true); }
            Measurements["t68_first_round_s"] = Math.Round(first.Elapsed.TotalSeconds, 3);
            Measurements["t68_first_round_max_slice_s"] = Math.Round(_maxUiSlice, 3);
            _maxUiSlice = 0;
            double worstSwitch = 0, worstTheme = 0;
            string worstKey = "";
            foreach (var item in vm.Nav)
            {
                var sw = Stopwatch.StartNew();
                vm.Navigate(item.Key);
                double took = sw.Elapsed.TotalSeconds;
                if (took > worstSwitch) (worstSwitch, worstKey) = (took, item.Key);
                if (item.Key == ShellViewModel.SettingsKey) Measurements["t68_switch_settings_s"] = Math.Round(took, 3);          // ACCOUNT_MENU segment 2: what 設定 takes
                Pump(() => view.NavChips.All(c => !c.TimerRunning), 5);
            }
            foreach (string theme in new[] { ShellSettings.ThemeDark, ShellSettings.ThemeLight, ShellSettings.ThemeDark })
            {
                var sw = Stopwatch.StartNew();
                vm.Prefs.Theme = theme;
                Pump(() => true);
                worstTheme = Math.Max(worstTheme, sw.Elapsed.TotalSeconds);
            }
            var idle = Stopwatch.StartNew();
            Pump(() => idle.Elapsed.TotalSeconds > 0.8);
            True(view.NavChips.All(c => !c.TimerRunning), "no navigation timer while still");
            Measurements["t68_switch_s"] = Math.Round(worstSwitch, 3);
            Measurements["t68_theme_s"] = Math.Round(worstTheme, 3);
            Measurements["t68_max_slice_s"] = Math.Round(_maxUiSlice, 3);
            Measurements["t68_switch_slowest"] = worstKey;
            True(worstSwitch < 0.1, $"page switch {worstSwitch:0.000}s < 0.1 s ({worstKey})");
            True(worstTheme < 0.1, $"appearance switch {worstTheme:0.000}s < 0.1 s");
            True(_maxUiSlice < 0.1, $"longest UI slice {_maxUiSlice:0.000}s < 0.1 s");
        }
        finally { CloseR1(window, vm); _maxUiSlice = Math.Max(before, _maxUiSlice); }
    }
}
