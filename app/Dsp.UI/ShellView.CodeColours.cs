using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.UI.Workbench;

namespace DuplexScanPDF.Shell.UI;

/// <summary>S6.83k (K7 A): 設定 → 外觀 → 程式碼顏色. One colour for each of 8 groups, in light and dark, used by the
/// workbench and notes alike; 恢復預設; whether a code box with no language written guesses it.</summary>
public sealed partial class ShellView
{
    public static class CodeColourNames
    {
        public const string Expander = "CodeColours", Reset = "CodeColoursReset", Custom = "CodeColourCustom", Apply = "CodeColourApply";
        public static string Swatch(string group, bool dark) => "CodeColour_" + (dark ? "dark_" : "light_") + group;
    }

    private Control CodeColoursSettings()
    {
        var prefs = _vm.Prefs;
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(Choice(_vm.T("settings.code.auto"), "codeauto", new[]
        {
            ("CodeAuto_on", _vm.T("settings.on"), prefs.CodeAutoDetect, (Action)(() => prefs.CodeAutoDetect = true)),
            ("CodeAuto_off", _vm.T("settings.off"), !prefs.CodeAutoDetect, () => prefs.CodeAutoDetect = false),
        }));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("140,Auto,Auto"), RowSpacing = 4, ColumnSpacing = 12 };
        void Cell(Control c, int row, int col) { Grid.SetRow(c, row); Grid.SetColumn(c, col); grid.Children.Add(c); }
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Cell(Muted(_vm.T("settings.code.light"), LeafMetrics.Small), 0, 1);
        Cell(Muted(_vm.T("settings.code.dark"), LeafMetrics.Small), 0, 2);
        int r = 1;
        var swatches = new List<(Button Button, string Group, bool Dark)>();
        foreach (var (group, _) in EditorColours.Groups)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = Muted(_vm.T("settings.code.group." + group));
            label.VerticalAlignment = VerticalAlignment.Center;
            Cell(label, r, 0);
            foreach (bool dark in new[] { false, true })
            {
                var b = Swatch(group, dark);
                swatches.Add((b, group, dark));
                Cell(b, r, dark ? 2 : 1);
            }
            r++;
        }
        void Refresh()
        {
            foreach (var (b, g, d) in swatches) Paint(b, g, d);
        }
        stack.Children.Add(grid);
        var reset = new Button { Name = CodeColourNames.Reset, Content = _vm.T("settings.code.reset") };
        reset.Click += (_, _) => { prefs.ResetCodeColours(); Refresh(); };
        stack.Children.Add(reset);
        stack.Children.Add(Muted(_vm.T("settings.code.about"), LeafMetrics.Small));
        EditorColours.Changed += Refresh;
        stack.DetachedFromVisualTree += (_, _) => EditorColours.Changed -= Refresh;
        stack.AttachedToVisualTree += (_, _) => { EditorColours.Changed -= Refresh; EditorColours.Changed += Refresh; Refresh(); };
        var expander = new Expander { Name = CodeColourNames.Expander, Header = _vm.T("settings.code"), Content = stack, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(expander, _vm.T("settings.code"));
        return expander;

        Button Swatch(string group, bool dark)
        {
            var b = new Button { Name = CodeColourNames.Swatch(group, dark), Width = 44, Height = 26, Padding = new Thickness(0), CornerRadius = new CornerRadius(6) };
            Paint(b, group, dark);
            b.Flyout = Picker(group, dark, () => Paint(b, group, dark));
            return b;
        }
        void Paint(Button b, string group, bool dark)
        {
            string hex = EditorColours.Current(group, dark);
            b.Background = new SolidColorBrush(Color.Parse(dark ? "#1E1E1E" : "#FFFFFF"));
            b.Content = new TextBlock { Text = "Aa", Foreground = new SolidColorBrush(Color.Parse(hex)), FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetName(b, $"{_vm.T("settings.code.group." + group)}（{_vm.T(dark ? "settings.code.dark" : "settings.code.light")}）{hex}");
        }
    }

    private Flyout Picker(string group, bool dark, Action changed)
    {
        var prefs = _vm.Prefs;
        var flyout = new Flyout { Placement = PlacementMode.Bottom };
        var colours = new WrapPanel { MaxWidth = 200 };
        foreach (string hex in EditorColours.Offered(dark))
        {
            var b = new Button
            {
                Width = 28, Height = 28, Margin = new Thickness(2), Padding = new Thickness(0), Name = "CodePick_" + hex.TrimStart('#'),
                Background = new SolidColorBrush(Color.Parse(dark ? "#1E1E1E" : "#FFFFFF")),
                Content = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.Parse(hex)) },
            };
            AutomationProperties.SetName(b, hex);
            b.Click += (_, _) => { flyout.Hide(); if (prefs.SetCodeColour(group, dark, hex)) changed(); };
            colours.Children.Add(b);
        }
        var custom = new TextBox { Name = CodeColourNames.Custom, PlaceholderText = "#0000FF", Width = 110 };
        AutomationProperties.SetName(custom, _vm.T("settings.code.custom"));
        var problem = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap, MaxWidth = 200, [!TextBlock.ForegroundProperty] = Res("NcWarn") };
        var apply = new Button { Name = CodeColourNames.Apply, Content = _vm.T("settings.code.apply") };
        void Apply()
        {
            if (prefs.SetCodeColour(group, dark, custom.Text ?? "")) { flyout.Hide(); changed(); return; }
            problem.Text = _vm.T("settings.code.invalid");
            problem.IsVisible = true;
        }
        apply.Click += (_, _) => Apply();
        custom.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Apply(); e.Handled = true; } };
        var one = new Button { Content = _vm.T("settings.code.reset.one") };
        one.Click += (_, _) => { flyout.Hide(); if (prefs.SetCodeColour(group, dark, null)) changed(); };
        flyout.Content = new StackPanel
        {
            Spacing = 6,
            Children = { colours, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { custom, apply } }, problem, one },
        };
        return flyout;
    }
}
