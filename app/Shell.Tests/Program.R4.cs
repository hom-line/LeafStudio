using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using SkiaSharp;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.10 R4 (spec `_handoff/S4_10_R4_REPAIR_RESTORE_SPEC_zh_TW.md`, D128-D134 A): ② fill gaps and edit and ⑥
/// restore in the flow layout, the shape style icon and the light icon. Written by Claude before the pages; the
/// implementing branches do not change these.</summary>
internal static partial class Program
{
    /// <summary>Shape styles for T78 and the design shots: the default, every setting changed once, and the hard cases
    /// (a white line, the widest line, the lowest opacity).</summary>
    private static readonly ShapeStyle[] R4ShapeStyles =
    [
        new(),
        new("#e53935", "#fdd835", 2, "dash", 100),
        new("#1976d2", "", 10, "dot", 100),
        new("#43a047", "#43a047", 50, "solid", 40),
        new("#ffffff", "", 2, "solid", 100),
        new("#8e24aa", "#ffffff", 1, "solid", 0),
    ];

    private static readonly string[] R4Glyphs =
        ["supplement", "insert-after", "duplicate", "frame", "detect", "add-box", "delete-box", "rectify", "light", "format"];

    private static SKBitmap RenderStateIcon(StateIcon icon, int size, Color back)
    {
        var host = new Border { Background = new SolidColorBrush(back), Width = size, Height = size, Child = icon };
        host.Measure(new Size(size, size));
        host.Arrange(new Rect(0, 0, size, size));
        using var bmp = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        bmp.Render(host);
        return Pixels(bmp);
    }

    private static SKBitmap RenderShapeIcon(ShapeStyle style, int size, IReadOnlyDictionary<string, Color> colours, string back = "Bar")
    {
        var icon = new ShapeStyleIcon
        {
            Width = size, Height = size, Foreground = new SolidColorBrush(colours["Text"]), Accent = new SolidColorBrush(colours["Accent"]),
            Backdrop = new SolidColorBrush(colours[back]),
        };
        icon.SetState(style, animate: false);
        return RenderStateIcon(icon, size, colours[back]);
    }

    private static SKBitmap RenderLightIcon(LightMode mode, int size, IReadOnlyDictionary<string, Color> colours)
    {
        var icon = new LightModeIcon { Width = size, Height = size, Foreground = new SolidColorBrush(colours["Text"]), Accent = new SolidColorBrush(colours["Accent"]) };
        icon.SetState(mode, animate: false);
        return RenderStateIcon(icon, size, colours["Bar"]);
    }

    /// <summary>T78: the shape style icon. Each of the five settings (line colour, fill, width, line style, opacity),
    /// changed alone from the default, changes the drawing; all six sample styles draw something and differ from each
    /// other, light and dark; a white line on the light bar gets the contrast outline (NeedsOutline, and the drawing
    /// differs from the same style without it), a black line does not; the drawn opacity never goes below 30 %; the
    /// accessible name and tooltip say colour, width, line style, fill and opacity in Chinese and English; a change
    /// animates 0.2 s and stops, animate: false and animations off jump.</summary>
    private static void T78ShapeStyleIcon()
    {
        var baseStyle = new ShapeStyle();
        var single = new (string What, ShapeStyle Style)[]
        {
            ("line colour", baseStyle with { Stroke = "#e53935" }), ("fill", baseStyle with { Fill = "#fdd835" }),
            ("width", baseStyle with { StrokeWidth = 20 }), ("line style", baseStyle with { StrokeStyle = "dash" }),
            ("opacity", baseStyle with { Opacity = 20 }),
        };
        int fewest = int.MaxValue;
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var colours = LeafColors.For(theme);
            using var plain = RenderShapeIcon(baseStyle, 48, colours);
            foreach (var (what, style) in single)
            {
                using var shot = RenderShapeIcon(style, 48, colours);
                int d = DifferentPixels(plain, shot);
                True(d >= 15, $"{theme}: changing the {what} alone changes the icon ({d} px)");
            }
            var shots = R4ShapeStyles.Select(s => RenderShapeIcon(s, 48, colours)).ToList();
            try
            {
                for (int i = 0; i < shots.Count; i++)
                    for (int j = i + 1; j < shots.Count; j++)
                    {
                        int d = DifferentPixels(shots[i], shots[j]);
                        fewest = Math.Min(fewest, d);
                        True(d >= 15, $"{theme}: styles {i} and {j} look different ({d} px)");
                    }
            }
            finally { foreach (var s in shots) s.Dispose(); }
        }
        Measurements["t78_fewest_different_px"] = fewest;

        var light = LeafColors.For(ThemeVariant.Light);
        var white = new ShapeStyle("#ffffff");
        True(ShapeStyleIcon.NeedsOutline(white, light["Bar"]), "a white line on the light bar needs the outline");
        True(!ShapeStyleIcon.NeedsOutline(baseStyle, light["Bar"]), "a black line on the light bar does not");
        True(!ShapeStyleIcon.NeedsOutline(white, LeafColors.For(ThemeVariant.Dark)["Bar"]), "a white line on the dark bar does not");
        using (var outlined = RenderShapeIcon(white, 48, light))
        {
            var noOutline = new Dictionary<string, Color>(light) { ["Text"] = light["Bar"] };   // outline drawn in the bar colour = invisible
            using var bare = RenderShapeIcon(white, 48, noOutline);
            int d = DifferentPixels(outlined, bare);
            True(d >= 20, $"the outline shows ({d} px)");
        }
        True(Math.Abs(ShapeStyleIcon.DrawnOpacity(0) - 0.3) < 1e-9 && ShapeStyleIcon.DrawnOpacity(100) == 1, "drawn opacity 30 % to 100 %");
        True(ShapeStyleIcon.LineWidth(1) < ShapeStyleIcon.LineWidth(2) && ShapeStyleIcon.LineWidth(20) < ShapeStyleIcon.LineWidth(50) && ShapeStyleIcon.LineWidth(50) <= 4, "line width grows, at most 4 units");

        var icon = new ShapeStyleIcon();
        var sample = new ShapeStyle("#1976d2", "#fdd835", 10, "dot", 60);
        icon.SetState(sample, animate: false);
        foreach (bool english in new[] { false, true })
        {
            icon.English = english;
            string lang = english ? ShellText.En : ShellText.Zh;
            string name = AutomationProperties.GetName(icon) ?? "";
            foreach (string part in new[]
            {
                ShellText.Get(lang, "shapeicon.colour.#1976d2"), ShellText.Get(lang, "shapeicon.colour.#fdd835"), "10",
                ShellText.Get(lang, "repair.stroke_style.dot"), "60",
            })
                True(name.Contains(part, StringComparison.Ordinal), $"accessible name ({lang}) says {part}: {name}");
            Eq(name, ToolTip.GetTip(icon) as string, "tooltip = accessible name");
        }
        icon.SetState(sample with { Fill = "" }, animate: false);
        True((AutomationProperties.GetName(icon) ?? "").Contains(ShellText.Get(ShellText.En, "shapeicon.no_fill"), StringComparison.Ordinal), "no fill named");

        double before = _maxUiSlice;
        _maxUiSlice = 0;
        var prefs = TestPrefs(ShellSettings.AnimationsOn);
        var live = new ShapeStyleIcon { Width = 48, Height = 48, AnimationsEnabled = () => prefs.AnimationsEnabled };
        var window = new Window { Width = 300, Height = 200, Content = new Border { Child = live } };
        window.Show();
        Pump(() => true);
        try
        {
            True(!live.TimerRunning, "no timer when shown");
            var sw = Stopwatch.StartNew();
            live.SetState(sample);
            True(live.TimerRunning, "a change animates");
            Eq(ShapeStyleIcon.Seconds, live.Duration, "0.2 s");
            Pump(() => !live.TimerRunning, 5);
            True(sw.Elapsed.TotalSeconds <= 0.6 + 0.15 && live.InBetweenFrames > 0 && live.Progress == 1, "stopped, with in-between frames");
            live.SetState(baseStyle, animate: false);
            True(!live.TimerRunning && live.InBetweenFrames == 0, "animate: false jumps");
            prefs.Animations = ShellSettings.AnimationsOff;
            live.SetState(sample);
            True(!live.TimerRunning && live.InBetweenFrames == 0 && live.Style == sample, "animations off jump");
            True(_maxUiSlice < 0.1, $"longest UI slice {_maxUiSlice:0.000}s < 0.1 s");
        }
        finally
        {
            window.Close();
            _maxUiSlice = Math.Max(before, _maxUiSlice);
        }
    }

    /// <summary>T83: the light icon. The five modes draw something and differ from each other, light and dark; the
    /// accessible name and tooltip name the mode with the page's own words (restore.light.*) in Chinese and English; a
    /// change cross-fades in 0.2 s and stops; no timer while still; animations off jump.</summary>
    private static void T83LightIcon()
    {
        int fewest = int.MaxValue;
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var colours = LeafColors.For(theme);
            var blank = new Dictionary<string, Color>(colours) { ["Text"] = colours["Bar"], ["Accent"] = colours["Bar"] };
            var shots = LightModeIcon.Modes.Select(m => RenderLightIcon(m, 48, colours)).ToList();
            try
            {
                for (int i = 0; i < shots.Count; i++)
                {
                    using var empty = RenderLightIcon(LightModeIcon.Modes[i], 48, blank);
                    int ink = DifferentPixels(shots[i], empty);
                    True(ink >= 60, $"{theme} {LightModeIcon.Modes[i]} draws something ({ink} px)");
                    for (int j = i + 1; j < shots.Count; j++)
                    {
                        int d = DifferentPixels(shots[i], shots[j]);
                        fewest = Math.Min(fewest, d);
                        True(d >= 20, $"{theme} {LightModeIcon.Modes[i]} and {LightModeIcon.Modes[j]} look different ({d} px)");
                    }
                }
            }
            finally { foreach (var s in shots) s.Dispose(); }
        }
        Measurements["t83_fewest_different_px"] = fewest;

        var icon = new LightModeIcon();
        foreach (var mode in LightModeIcon.Modes)
        {
            icon.SetState(mode, animate: false);
            foreach (bool english in new[] { false, true })
            {
                icon.English = english;
                string lang = english ? ShellText.En : ShellText.Zh;
                string name = AutomationProperties.GetName(icon) ?? "";
                True(name.Contains(ShellText.Get(lang, "restore.light." + LightModeIcon.Key(mode)), StringComparison.Ordinal), $"accessible name {mode}/{lang}: {name}");
                Eq(name, ToolTip.GetTip(icon) as string, "tooltip = accessible name");
            }
            icon.English = false;
        }

        double before = _maxUiSlice;
        _maxUiSlice = 0;
        var prefs = TestPrefs(ShellSettings.AnimationsOn);
        var live = new LightModeIcon { Width = 48, Height = 48, AnimationsEnabled = () => prefs.AnimationsEnabled };
        var window = new Window { Width = 300, Height = 200, Content = new Border { Child = live } };
        window.Show();
        Pump(() => true);
        try
        {
            var sw = Stopwatch.StartNew();
            live.SetState(LightMode.BlackWhite);
            True(live.TimerRunning, "a change animates");
            Eq(LightModeIcon.Seconds, live.Duration, "0.2 s");
            Pump(() => !live.TimerRunning, 5);
            double change = sw.Elapsed.TotalSeconds;
            True(change <= 0.6 + 0.15 && live.InBetweenFrames > 0 && live.Progress == 1, $"stopped in {change:0.000}s with in-between frames");
            var idle = Stopwatch.StartNew();
            Pump(() => idle.Elapsed.TotalSeconds > 0.5);
            True(!live.TimerRunning, "no timer while still");
            prefs.Animations = ShellSettings.AnimationsOff;
            live.SetState(LightMode.Gray);
            True(!live.TimerRunning && live.InBetweenFrames == 0 && live.Mode == LightMode.Gray, "animations off jump");
            Measurements["t83_change_s"] = Math.Round(change, 3);
            True(_maxUiSlice < 0.1, $"longest UI slice {_maxUiSlice:0.000}s < 0.1 s");
        }
        finally
        {
            window.Close();
            _maxUiSlice = Math.Max(before, _maxUiSlice);
        }
    }
}
