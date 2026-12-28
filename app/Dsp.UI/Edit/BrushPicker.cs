using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Edit;

/// <summary>The edit rail's brush choices and their view model synchronisation.</summary>
internal sealed class BrushPicker
{
    private readonly EditViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly bool _english;
    private readonly Dictionary<string, (Button Button, ToolStateIcon Icon)> _picks = [];
    private readonly List<LeafSwatch> _dots = [];
    private readonly LeafSwatch _colorIcon;
    private bool _syncing;

    public BrushPicker(EditViewModel vm, Func<string, string> text, UiPrefs? prefs, bool english)
    {
        _vm = vm;
        _t = text;
        _english = english;
        Icon = new ToolStateIcon { Name = EditPage.Names.ToolIcon, Width = 32, Height = 32, English = english,
            AnimationsEnabled = () => prefs?.AnimationsEnabled ?? true };
        Icon.SetState(ToolState.From(vm.Tool, vm.Brush), false);
        _colorIcon = new LeafSwatch(vm.Brush.Color, english);

        var penOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < EditViewModel.Tools.Count; i++)
        {
            string tool = EditViewModel.Tools[i];
            var glyph = new ToolStateIcon { Width = 28, Height = 28, English = english, IsHitTestVisible = false,
                AnimationsEnabled = () => false };
            glyph.SetState(ToolState.From(tool, vm.Brush), false);
            var button = new Button { Name = EditPage.Names.Pick(tool), Content = glyph, Width = 40, Height = 40,
                Padding = new Thickness(4), VerticalAlignment = VerticalAlignment.Center };
            string label = _t("edit.tool." + tool);
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, label);
            button.Click += (_, _) => vm.SetTool(tool);
            int index = i;
            button.KeyDown += (_, e) =>
            {
                int next = e.Key switch { Key.Right => index + 1, Key.Left => index - 1, _ => -1 };
                if (next < 0 || next >= EditViewModel.Tools.Count) return;
                string nextTool = EditViewModel.Tools[next];
                vm.SetTool(nextTool);
                _picks[nextTool].Button.Focus(NavigationMethod.Directional);
                e.Handled = true;
            };
            _picks.Add(tool, (button, glyph));
            penOptions.Children.Add(button);
        }
        penOptions.Children.Add(new TextBlock { Text = _t("edit.opacity"), VerticalAlignment = VerticalAlignment.Center });
        OpacitySlider = new Slider { Name = EditPage.Names.OpacitySlider, Minimum = 0, Maximum = 100, Width = 120,
            Value = vm.Brush.Opacity, VerticalAlignment = VerticalAlignment.Center };
        OpacitySlider.ValueChanged += (_, _) =>
        {
            if (_syncing) return;
            SliderChanging = true;
            try { vm.SetBrushOpacity((int)Math.Round(OpacitySlider.Value)); }
            finally { SliderChanging = false; }
        };
        AutomationProperties.SetName(OpacitySlider, _t("edit.opacity"));
        ToolTip.SetTip(OpacitySlider, _t("edit.opacity"));
        penOptions.Children.Add(OpacitySlider);

        var colorOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < ToolState.Palette.Count; i++)
        {
            string code = ToolState.Palette[i].Code;
            var swatch = new LeafSwatch(code, english) { Width = 24, Height = 24, IsHitTestVisible = false };
            swatch[!LeafSwatch.BackdropProperty] = Leaf.Res("Bar");
            var button = new Button { Name = EditPage.Names.ColorDot(i), Content = swatch, Width = 40, Height = 40,
                Padding = new Thickness(6) };
            string label = LeafSwatch.ColorName(code, english);
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, label);
            button.Click += (_, _) => vm.SetBrushColor(code);
            _dots.Add(swatch);
            colorOptions.Children.Add(button);
        }

        var widthOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        WidthSlider = new Slider { Name = EditPage.Names.WidthSlider, Minimum = .2, Maximum = 24, SmallChange = .2,
            Width = 160, Value = vm.Brush.Width, VerticalAlignment = VerticalAlignment.Center };
        WidthSlider.ValueChanged += (_, _) =>
        {
            if (_syncing) return;
            SliderChanging = true;
            try { vm.SetBrushWidth(WidthSlider.Value); }
            finally { SliderChanging = false; }
        };
        AutomationProperties.SetName(WidthSlider, _t("edit.width"));
        ToolTip.SetTip(WidthSlider, _t("edit.width"));
        WidthValue = new TextBlock { Name = EditPage.Names.WidthValue, VerticalAlignment = VerticalAlignment.Center };
        widthOptions.Children.Add(WidthSlider);
        widthOptions.Children.Add(WidthValue);

        var widthIcon = new LeafIcon { Glyph = "width", English = english, Width = 24, Height = 24 };
        var moreIcon = new LeafIcon { Glyph = "more", English = english, Width = 24, Height = 24 };
        Rail = new ActionRail(
        [
            new RailSegment("pen", _t("edit.brush"), Icon, () =>
                _t("edit.tool." + vm.Tool) + "・" + LeafSwatch.ColorName(vm.Brush.Color, english) + "・" + Points(vm.Brush.Width), penOptions),
            new RailSegment("color", _t("edit.color"), _colorIcon,
                () => LeafSwatch.ColorName(vm.Brush.Color, english), colorOptions),
            new RailSegment("width", _t("edit.width"), widthIcon, () => Points(vm.Brush.Width), widthOptions),
            new RailSegment("more", _t("edit.r2.more"), moreIcon, () => _t("edit.r2.more"),
                new TextBlock { Text = _t("edit.r2.more_hint"), VerticalAlignment = VerticalAlignment.Center }),
        ], prefs, _t("edit.r2.rail")) { Name = EditPage.Names.Rail };
        Sync(false);
    }

    public ActionRail Rail { get; }
    public ToolStateIcon Icon { get; }
    public Slider OpacitySlider { get; }
    public Slider WidthSlider { get; }
    public TextBlock WidthValue { get; }
    public bool SliderChanging { get; private set; }

    public void Sync(bool animate)
    {
        _syncing = true;
        try
        {
            var brush = _vm.Brush;
            Icon.SetState(ToolState.From(_vm.Tool, brush), animate);
            _colorIcon.Code = brush.Color;
            OpacitySlider.Value = brush.Opacity;
            WidthSlider.Value = brush.Width;
            WidthValue.Text = Points(brush.Width);
            foreach (var (tool, pair) in _picks)
            {
                pair.Icon.SetState(ToolState.From(tool, brush), false);
                if (tool == _vm.Tool) pair.Button[!TemplatedControl.BackgroundProperty] = Leaf.Res("AccentSoft");
                else pair.Button.ClearValue(TemplatedControl.BackgroundProperty);
            }
            for (int i = 0; i < _dots.Count; i++)
                _dots[i].Selected = ToolState.Palette[i].Code == brush.Color;
            Rail.Refresh();
        }
        finally { _syncing = false; }
    }

    private static string Points(double width) => width.ToString("0.#", CultureInfo.InvariantCulture) + " pt";
}
