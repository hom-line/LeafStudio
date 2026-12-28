// S4.9 / S4.10 R2 tests T54-T56, T58 (_handoff/S4_9_TOOL_STATE_ICON_SPEC_zh_TW.md 6.1, _handoff/S4_10_R2_EDIT_SPEC_zh_TW.md 5):
// the pen state icon drawn headless into bitmaps - colours, see-through highlighter, mosaic cells, dashed select,
// widths, contrast on both themes, the change animation and its timer, tooltip and accessible name. T57 (the picker
// in ③) is in Program.R2.cs. Headless and automated: at most AUTOMATED_PASS_ONLY (CLAUDE.md section 2).
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;
using SkiaSharp;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static readonly string[] IconTools = ["pen", "pencil", "highlighter", "mosaic", "select"];
    private static readonly double[] IconWidths = [1, 4, 16];

    private static ToolState IconState(string tool, string colour, double width)
    {
        var brush = BrushSettings.Default(tool == "select" ? "pen" : tool) with { Color = colour, Width = width };
        return ToolState.From(tool, brush);
    }

    /// <summary>The icon drawn alone at <paramref name="size"/> px; with <paramref name="backdrop"/> it is painted on it
    /// (and may get its outline), otherwise on transparent.</summary>
    private static SKBitmap RenderToolIcon(ToolState s, int size, Color text, Color? backdrop, double t = 1, ToolState? from = null)
    {
        using var bmp = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using (var ctx = bmp.CreateDrawingContext())
        {
            if (backdrop is { } b) ctx.FillRectangle(new SolidColorBrush(b), new Rect(0, 0, size, size));
            ToolGlyph.Draw(ctx, s, new Rect(0, 0, size, size), text, backdrop, t, from);
        }
        return Pixels(bmp);
    }

    private static IEnumerable<SKColor> AllPixels(SKBitmap b)
    {
        for (int y = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++)
                yield return b.GetPixel(x, y);
    }

    private static int ChannelDiff(SKColor a, Color b) => Math.Max(Math.Abs(a.Red - b.R), Math.Max(Math.Abs(a.Green - b.G), Math.Abs(a.Blue - b.B)));

    /// <summary>4-connected groups of pixels with any ink.</summary>
    private static int InkGroups(SKBitmap b)
    {
        int w = b.Width, h = b.Height, groups = 0;
        var seen = new bool[w * h];
        for (int i = 0; i < w * h; i++)
        {
            if (seen[i] || b.GetPixel(i % w, i / w).Alpha == 0) continue;
            groups++;
            var stack = new Stack<int>();
            stack.Push(i);
            seen[i] = true;
            while (stack.Count > 0)
            {
                int p = stack.Pop(), x = p % w, y = p / w;
                foreach (var (nx, ny) in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) })
                {
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    int q = ny * w + nx;
                    if (seen[q] || b.GetPixel(nx, ny).Alpha == 0) continue;
                    seen[q] = true;
                    stack.Push(q);
                }
            }
        }
        return groups;
    }

    /// <summary>T54: 5 tools x 7 colours x 3 widths, last frame on transparent at 48 px: stroke pixels carry the set
    /// colour (each channel within 8; mosaic is grey by design, spec 4.1); the highlighter is see-through (alpha &lt; 0.6);
    /// the mosaic has 16 cells that grow with strength; select is dashed; pen, pencil and highlighter get strictly wider
    /// with width; drawing one 48 px icon takes &lt; 2 ms (median).</summary>
    private static void T54ToolIconDrawing()
    {
        var black = Colors.Black;
        int cases = 0;
        foreach (string tool in IconTools)
            foreach (var (code, _) in ToolState.Palette)
            {
                var areas = new List<double>();
                foreach (double width in IconWidths)
                {
                    var s = IconState(tool, code, width);
                    using var b = RenderToolIcon(s, 48, black, null);
                    // stroke pixels: the well covered ones (alpha at least half, or 90 % of the strongest for the
                    // see-through highlighter), where 8-bit premultiplied rounding cannot move the colour
                    byte strongest = AllPixels(b).Max(p => p.Alpha);
                    int cut = Math.Min(128, (int)(strongest * 0.9));
                    var ink = AllPixels(b).Where(p => p.Alpha >= cut).ToList();
                    True(ink.Count >= 20, $"{tool} {code} {width} pt draws ({ink.Count} px)");
                    if (tool == "mosaic")
                        True(ink.All(p => Math.Abs(p.Red - p.Green) <= 2 && Math.Abs(p.Green - p.Blue) <= 2), $"mosaic {code} is grey");
                    else
                    {
                        int worst = ink.Max(p => ChannelDiff(p, s.Rgb));
                        True(worst <= 8, $"{tool} {code} {width} pt colour within 8 (worst {worst})");
                    }
                    if (tool == "highlighter")
                    {
                        byte top = AllPixels(b).Max(p => p.Alpha);
                        True(top < 0.6 * 255, $"highlighter see-through (alpha {top / 255.0:0.00})");
                    }
                    areas.Add(AllPixels(b).Sum(p => p.Alpha / 255.0));
                    cases++;
                }
                if (tool is "pen" or "pencil" or "highlighter")
                    True(areas[0] < areas[1] && areas[1] < areas[2], $"{tool} {code} wider with width ({string.Join(" < ", areas.Select(a => a.ToString("0.0")))})");
            }
        Eq(5 * 7 * 3, cases, "cases drawn");

        // mosaic: 16 cells at every strength, larger with strength
        double lastSpan = 0;
        for (int strength = 1; strength <= 3; strength++)
        {
            var s = IconState("mosaic", "#000000", 10) with { MosaicStrength = strength };
            using var b = RenderToolIcon(s, 48, black, null);
            Eq(16, InkGroups(b), $"mosaic strength {strength}: 16 cells");
            int left = 48, right = 0;
            for (int y = 0; y < 48; y++)
                for (int x = 0; x < 48; x++)
                    if (b.GetPixel(x, y).Alpha > 0) { left = Math.Min(left, x); right = Math.Max(right, x); }
            True(right - left > lastSpan, $"mosaic strength {strength} larger ({right - left} px)");
            lastSpan = right - left;
        }

        // select: the frame's top edge (y = 9 at 48 px) is broken into dashes
        using (var b = RenderToolIcon(IconState("select", "#000000", 3), 48, black, null))
        {
            int runs = 0;
            bool on = false;
            for (int x = 12; x <= 36; x++)
            {
                bool ink = b.GetPixel(x, 9).Alpha >= 128;
                if (ink && !on) runs++;
                on = ink;
            }
            True(runs >= 4, $"select frame dashed ({runs} dashes on the top edge)");
        }

        // straight and pressure change the picture; pen and pencil differ
        using (var curve = RenderToolIcon(IconState("pen", "#000000", 4), 48, black, null))
        using (var line = RenderToolIcon(IconState("pen", "#000000", 4) with { Straight = true }, 48, black, null))
        using (var flat = RenderToolIcon(IconState("pen", "#000000", 4) with { Pressure = false }, 48, black, null))
        using (var pencil = RenderToolIcon(IconState("pencil", "#000000", 4) with { Opacity = 100 }, 48, black, null))
        {
            double Area(SKBitmap b) => AllPixels(b).Sum(p => p.Alpha / 255.0);
            int Differ(SKBitmap a, SKBitmap b) => Enumerable.Range(0, 48 * 48).Count(i => Math.Abs(a.GetPixel(i % 48, i / 48).Alpha - b.GetPixel(i % 48, i / 48).Alpha) > 64);
            True(Differ(curve, line) > 40, "straight draws a straight line");
            True(Area(curve) < Area(flat), $"pressure thins the ends ({Area(curve):0} < {Area(flat):0})");
            True(Differ(curve, pencil) > 40, "pen and pencil differ");
        }

        // speed: one 48 px icon into a bitmap, median of 200
        var times = new List<double>();
        using (var bmp = new RenderTargetBitmap(new PixelSize(48, 48), new Vector(96, 96)))
        {
            for (int i = 0; i < 220; i++)
            {
                var s = IconState(IconTools[i % 5], ToolState.Palette[i % 7].Code, IconWidths[i % 3]);
                var sw = Stopwatch.StartNew();
                using (var ctx = bmp.CreateDrawingContext()) ToolGlyph.Draw(ctx, s, new Rect(0, 0, 48, 48), black, Colors.White);
                if (i >= 20) times.Add(sw.Elapsed.TotalMilliseconds);
            }
        }
        times.Sort();
        double median = times[times.Count / 2];
        Measurements["t54_draw_median_ms"] = Math.Round(median, 3);
        True(median < 2, $"48 px icon drawn in {median:0.000} ms (median) < 2 ms");
    }

    /// <summary>T55: every tool and colour on the rail and card colours of both themes: the stroke with its outline
    /// stays visible, i.e. at least 48 px (one icon side) and 15 % of the drawn pixels reach 3:1 against the backdrop (the outline is
    /// there exactly when the colour itself would fall under 3:1).</summary>
    private static void T55ToolIconContrast()
    {
        double tightest = double.MaxValue;
        string tightestCase = "";
        int checkedCases = 0;
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var map = LeafColors.For(theme);
            foreach (string backToken in new[] { "Bar", "Card" })
            {
                var back = map[backToken];
                foreach (string tool in IconTools)
                    foreach (var (code, _) in ToolState.Palette)
                    {
                        var s = IconState(tool, code, 4);
                        using var b = RenderToolIcon(s, 48, map["Text"], back);
                        var ink = AllPixels(b).Where(p => ChannelDiff(p, back) > 2).ToList();
                        True(ink.Count >= 20, $"{theme} {backToken} {tool} {code} draws");
                        int clear = ink.Count(p => LeafColors.Contrast(new Color(255, p.Red, p.Green, p.Blue), back) >= 3);
                        double strong = clear / (double)ink.Count;
                        if (strong < tightest) { tightest = strong; tightestCase = $"{theme} {backToken} {tool} {code} ({clear} px)"; }
                        True(clear >= 48 && strong >= 0.15, $"{theme} {backToken} {tool} {code}: {clear} px ({strong:P0}) of the stroke at 3:1 or more");
                        checkedCases++;
                    }
            }
            // the outline is used for the hard colours only
            True(ToolGlyph.NeedsOutline(IconState("pen", theme == ThemeVariant.Light ? "#ffffff" : "#000000", 4), map["Bar"]), $"{theme}: hard colour outlined");
            True(!ToolGlyph.NeedsOutline(IconState("pen", theme == ThemeVariant.Light ? "#000000" : "#ffffff", 4), map["Bar"]), $"{theme}: clear colour not outlined");
        }
        True(ToolGlyph.NeedsOutline(IconState("pen", "#fff000", 4), LeafColors.Light["Bar"]), "yellow on light outlined");
        Measurements["t55_cases"] = checkedCases;
        Measurements["t55_tightest_share"] = Math.Round(tightest, 3);
        Measurements["t55_tightest_case"] = tightestCase;
    }

    /// <summary>T56: in a window, a new tool redraws the stroke and a new colour morphs; each stops within 0.6 s;
    /// nothing runs while still; a slider drag (animate false) and interface animation off jump without in-between
    /// frames; an in-between frame differs from the last; no UI slice of 0.1 s or more.</summary>
    private static void T56ToolIconAnimation()
    {
        double before = _maxUiSlice;
        _maxUiSlice = 0;
        var prefs = TestPrefs(ShellSettings.AnimationsOn);
        var icon = new ToolStateIcon { Width = 48, Height = 48, AnimationsEnabled = () => prefs.AnimationsEnabled };
        var window = new Window { Width = 300, Height = 200, Content = new Border { Child = icon } };
        window.Show();
        Pump(() => true);
        try
        {
            True(!icon.TimerRunning, "no timer when shown");
            var pen = ToolState.Default;
            var pencil = ToolState.From("pencil", BrushSettings.Default("pencil"));
            var sw = Stopwatch.StartNew();
            icon.SetState(pencil);
            True(icon.TimerRunning && !icon.Morphing, "new tool: the stroke is redrawn");
            Pump(() => !icon.TimerRunning, 5);
            double stroke = sw.Elapsed.TotalSeconds;
            True(stroke <= 0.6 + 0.15, $"stroke animation stopped in {stroke:0.000}s (0.6 s plus pump slack)");
            True(icon.InBetweenFrames > 0 && icon.Progress == 1, "in-between frames, ends on the last frame");

            sw.Restart();
            icon.SetState(pencil with { Color = "#e53935" });
            True(icon.TimerRunning && icon.Morphing, "new colour: morph");
            Pump(() => !icon.TimerRunning, 5);
            double morph = sw.Elapsed.TotalSeconds;
            True(morph <= 0.6 + 0.15, $"morph stopped in {morph:0.000}s");

            icon.SetState(icon.State with { Width = 9 }, animate: false);
            True(!icon.TimerRunning && icon.InBetweenFrames == 0 && icon.Progress == 1, "slider drag: no animation");

            var idle = Stopwatch.StartNew();
            Pump(() => idle.Elapsed.TotalSeconds > 1);
            True(!icon.TimerRunning, "no timer while still");

            prefs.Animations = ShellSettings.AnimationsOff;
            icon.SetState(pen);
            True(!icon.TimerRunning && icon.InBetweenFrames == 0 && icon.Progress == 1, "animation off: no in-between frame");
            Pump(() => true);
            Eq(pen, icon.State, "state applied");

            // an in-between frame is a real in-between picture
            using var mid = RenderToolIcon(pen, 48, Colors.Black, null, 0.5, pencil);
            using var last = RenderToolIcon(pen, 48, Colors.Black, null);
            int differ = Enumerable.Range(0, 48 * 48).Count(i => Math.Abs(mid.GetPixel(i % 48, i / 48).Alpha - last.GetPixel(i % 48, i / 48).Alpha) > 32);
            True(differ > 20, $"half-way frame differs from the last ({differ} px)");
            Measurements["t56_stroke_s"] = Math.Round(stroke, 3);
            Measurements["t56_morph_s"] = Math.Round(morph, 3);
            Measurements["t56_max_slice_s"] = Math.Round(_maxUiSlice, 3);
            True(_maxUiSlice < 0.1, $"longest UI slice {_maxUiSlice:0.000}s < 0.1 s");
        }
        finally { window.Close(); Pump(() => true); _maxUiSlice = Math.Max(before, _maxUiSlice); }
    }

    /// <summary>T58: tooltip and accessible name in Chinese and English, colours by name (never a code for the seven),
    /// mosaic strength, select, straight; the interface animation choice saved and read back drives the icon.</summary>
    private static void T58ToolIconText()
    {
        Eq("原子筆，黑色，3 pt，不透明度 100%", ToolState.Default.Describe(false), "pen zh");
        Eq("Pen, black, 3 pt, opacity 100%", ToolState.Default.Describe(true), "pen en");
        var blue = IconState("pen", "#1976d2", 4);
        Eq("原子筆，藍色，4 pt，不透明度 100%", blue.Describe(false), "spec example zh");
        Eq("Pen, blue, 4 pt, opacity 100%", blue.Describe(true), "spec example en");
        Eq("馬賽克，強度 3", IconState("mosaic", "#000000", 10).Describe(false), "mosaic zh");
        Eq("Mosaic, strength 3", IconState("mosaic", "#000000", 10).Describe(true), "mosaic en");
        Eq("選取，原子筆設定，黑色，3 pt，不透明度 100%", IconState("select", "#000000", 3).Describe(false), "select zh");
        Eq("Highlighter, yellow, 15 pt, opacity 40%", ToolState.From("highlighter", BrushSettings.Default("highlighter")).Describe(true), "highlighter en");
        Eq("Pen, black, 3 pt, opacity 100%, straight", (ToolState.Default with { Straight = true }).Describe(true), "straight en");
        Eq("Pen, #123456, 3 pt, opacity 100%", (ToolState.Default with { Color = "#123456" }).Describe(true), "other colour by code");
        foreach (var (code, key) in ToolState.Palette)
        {
            string zh = ShellText.Get(ShellText.Zh, key), en = ShellText.Get(ShellText.En, key);
            True(zh != key && en != key && zh != en, $"{code} named in both languages ({zh} / {en})");
            foreach (bool english in new[] { false, true })
                True(!IconState("pen", code.ToUpperInvariant(), 3).Describe(english).Contains('#'), $"{code} by name ({english})");
        }

        string shell = NewDir("shell58");
        var settings = new ShellSettings { DataDirectory = shell };
        _ = new UiPrefs(settings, () => false) { Animations = ShellSettings.AnimationsOff };
        var reread = new UiPrefs(new ShellSettings { DataDirectory = shell }, () => false);
        Eq(ShellSettings.AnimationsOff, reread.Animations, "animation choice read back");
        var icon = new ToolStateIcon { Width = 48, Height = 48, AnimationsEnabled = () => reread.AnimationsEnabled };
        var window = new Window { Width = 300, Height = 200, Content = icon };
        window.Show();
        Pump(() => true);
        try
        {
            Eq(ToolState.Default.Describe(false), AutomationProperties.GetName(icon), "accessible name zh");
            Eq(ToolState.Default.Describe(false), ToolTip.GetTip(icon) as string, "tooltip zh");
            icon.SetState(blue);
            True(!icon.TimerRunning, "saved choice off: no animation");
            Eq(blue.Describe(false), AutomationProperties.GetName(icon), "name follows the state");
            icon.English = true;
            Eq(blue.Describe(true), AutomationProperties.GetName(icon), "accessible name en");
            Eq(blue.Describe(true), ToolTip.GetTip(icon) as string, "tooltip en");
        }
        finally { window.Close(); Pump(() => true); }
    }
}
