// S4.10 R0 tests T59-T63 (_handoff/S4_10_R0_DESIGN_LANGUAGE_SPEC_zh_TW.md 4): Leaf design language v1 - colours read
// back from the theme resources, the icon family, the shared components and the action rail, animation and the two
// interface choices, the style gallery. Headless and automated: at most AUTOMATED_PASS_ONLY (CLAUDE.md section 2).
using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Edit;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static (Window Window, StyleGalleryView View) OpenGallery(UiPrefs prefs, ThemeVariant theme, bool english = false)
    {
        var view = new StyleGalleryView(prefs, english, theme);
        var window = new Window { Width = 1180, Height = 860, Content = view };
        var show = Stopwatch.StartNew();
        window.Show();
        _maxUiSlice = Math.Max(_maxUiSlice, show.Elapsed.TotalSeconds);
        Pump(() => true);
        return (window, view);
    }

    private static UiPrefs TestPrefs(string animations = ShellSettings.AnimationsOn, bool reducedMotion = false)
    {
        var p = new UiPrefs(null, () => reducedMotion) { Animations = animations };
        return p;
    }

    private static void Key(Control target, Key key) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = target });

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>A real key press through the headless window (routing, focus and Tab navigation included).</summary>
    private static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
    {
        w.KeyPress(key, mods, physical, null);
        w.KeyRelease(key, mods, physical, null);
        Pump(() => true);
    }

    /// <summary>A real left click at the middle of <paramref name="c"/> through the headless window.</summary>
    private static void MouseClick(Window w, Control c)
    {
        var p = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), w) ?? throw new InvalidOperationException("not on screen");
        w.MouseMove(p, RawInputModifiers.None);
        w.MouseDown(p, MouseButton.Left, RawInputModifiers.None);
        w.MouseUp(p, MouseButton.Left, RawInputModifiers.None);
        Pump(() => true);
    }

    private static object? Focused(Window w) => w.FocusManager?.GetFocusedElement();

    /// <summary>Takes <paramref name="c"/> out of the visual tree; the returned action puts it back.</summary>
    private static Action Detach(Control c)
    {
        switch (c.Parent)
        {
            case Panel panel:
                int i = panel.Children.IndexOf(c);
                panel.Children.RemoveAt(i);
                return () => panel.Children.Insert(i, c);
            case Decorator d:
                d.Child = null;
                return () => d.Child = c;
            case ContentControl cc:
                cc.Content = null;
                return () => cc.Content = c;
            default:
                throw new InvalidOperationException("unknown parent " + c.Parent?.GetType().Name);
        }
    }

    /// <summary>S4.10 R0: PNGs of the whole style gallery (zh and en, light and dark), and of the rail with a segment
    /// open, for the acceptance kit and review.</summary>
    private static void DesignShots(string dir)
    {
        foreach (bool english in new[] { false, true })
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                var prefs = TestPrefs(ShellSettings.AnimationsOff);
                var view = new StyleGalleryView(prefs, english, theme);
                var window = new Window { Width = 1180, Height = 3200, Content = view };
                window.Show();
                Pump(() => true);
                string tag = (english ? "en" : "zh") + "-" + (theme == ThemeVariant.Dark ? "dark" : "light");
                Save(window, Path.Combine(dir, $"gallery-{tag}.png"));
                view.Rail!.Expand(0);
                view.DemoPanels[1].Open();
                Pump(() => true);
                Save(window, Path.Combine(dir, $"gallery-{tag}-open.png"));
                window.Close();
                Pump(() => true);
            }

        // S4.10 R1: the shell (navigation bar and every page) in light and dark
        foreach (string theme in new[] { ShellSettings.ThemeLight, ShellSettings.ThemeDark })
        {
            var (window, vm, view) = Open(Services(NotesEnv([], out _), NewDir("shots-shell")));
            try
            {
                vm.Prefs.Animations = ShellSettings.AnimationsOff;
                vm.Prefs.Theme = theme;
                Pump(() => true);
                foreach (var item in vm.Nav)
                {
                    try { vm.Navigate(item.Key); Pump(() => true); Save(window, Path.Combine(dir, $"shell-{theme}-{item.Key}.png")); }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { Console.WriteLine($"shot {theme}/{item.Key} skipped: {ex.GetType().Name}: {ex.Message}"); }
                }
                // S4.10 R2: ③'s text dialog in its Leaf frame
                vm.Navigate(DuplexScanPDF.Shell.UI.ShellViewModel.EditKey);
                Pump(() => true);
                if (view.CurrentPage is EditPage edit)
                {
                    edit.OpenTextDialog(null);
                    Pump(() => true);
                    Save(window, Path.Combine(dir, $"shell-{theme}-edit-dialog.png"));
                }
            }
            finally { vm.Prefs.Theme = ShellSettings.ThemeSystem; Close(window, vm); }
        }

        // S4.10 R2: the pen state icon, every tool x colour (rows) at 48 px on the rail colour, light and dark
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var map = LeafColors.For(theme);
            const int cell = 64, size = 48;
            using var sheet = new RenderTargetBitmap(new PixelSize(cell * 7, cell * 6), new Vector(96, 96));
            using (var ctx = sheet.CreateDrawingContext())
            {
                ctx.FillRectangle(new SolidColorBrush(map["Bar"]), new Rect(0, 0, cell * 7, cell * 6));
                string[] tools = ["pen", "pencil", "highlighter", "mosaic", "select"];
                for (int r = 0; r < tools.Length; r++)
                    for (int c = 0; c < 7; c++)
                        ToolGlyph.Draw(ctx, IconState(tools[r], ToolState.Palette[c].Code, 4), new Rect(c * cell + 8, r * cell + 8, size, size), map["Text"], map["Bar"]);
                // last row: pen width 0.2 / 1 / 4 / 16 / 24, straight, no pressure
                double[] widths = [0.2, 1, 4, 16, 24];
                for (int c = 0; c < widths.Length; c++)
                    ToolGlyph.Draw(ctx, IconState("pen", "#1976d2", widths[c]), new Rect(c * cell + 8, 5 * cell + 8, size, size), map["Text"], map["Bar"]);
                ToolGlyph.Draw(ctx, IconState("pen", "#1976d2", 4) with { Straight = true }, new Rect(5 * cell + 8, 5 * cell + 8, size, size), map["Text"], map["Bar"]);
                ToolGlyph.Draw(ctx, IconState("pen", "#1976d2", 4) with { Pressure = false }, new Rect(6 * cell + 8, 5 * cell + 8, size, size), map["Text"], map["Bar"]);
            }
            using (var fs = File.Create(Path.Combine(dir, $"toolicons-{(theme == ThemeVariant.Dark ? "dark" : "light")}.png"))) sheet.Save(fs, PngBitmapEncoderOptions.Default);
        }

        // S4.10 R3: the order state icon's four states at 48 and 96 px on the rail colour, light and dark
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var map = LeafColors.For(theme);
            var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 24, Margin = new Thickness(16), Background = new SolidColorBrush(map["Bar"]) };
            foreach (var (order, odd) in OrderStates)
            {
                var cellPanel = new StackPanel { Spacing = 6, Width = 150 };
                foreach (int px in new[] { 96, 48 })
                {
                    var icon = new OrderStateIcon { Width = px, Height = px, Foreground = new SolidColorBrush(map["Text"]), Accent = new SolidColorBrush(map["Accent"]) };
                    icon.SetState(order, odd, animate: false);
                    cellPanel.Children.Add(icon);
                }
                cellPanel.Children.Add(new TextBlock { Text = OrderStateIcon.Describe(order, odd, false), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(map["Text"]) });
                row.Children.Add(cellPanel);
            }
            var back = new Border { Background = new SolidColorBrush(map["Bar"]), Child = row };
            back.Measure(new Size(720, 260));
            back.Arrange(new Rect(0, 0, 720, 260));
            using var shot = new RenderTargetBitmap(new PixelSize(720, 260), new Vector(96, 96));
            shot.Render(back);
            using (var fs = File.Create(Path.Combine(dir, $"ordericons-{(theme == ThemeVariant.Dark ? "dark" : "light")}.png"))) shot.Save(fs, PngBitmapEncoderOptions.Default);
        }

        // S4.10 R4: the shape style icon, the light icon and the new glyphs, light and dark
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var map = LeafColors.For(theme);
            var text = new SolidColorBrush(map["Text"]);
            StackPanel Cell(Control icon, string caption)
            {
                var cell = new StackPanel { Spacing = 4, Width = 120 };
                cell.Children.Add(icon);
                cell.Children.Add(new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = text });
                return cell;
            }
            var rows = new StackPanel { Spacing = 14, Margin = new Thickness(16) };
            var shapes = new WrapPanel();
            foreach (var style in R4ShapeStyles)
            {
                var icon = new ShapeStyleIcon { Width = 64, Height = 64, Foreground = text, Accent = new SolidColorBrush(map["Accent"]), Backdrop = new SolidColorBrush(map["Bar"]), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
                icon.SetState(style, animate: false);
                shapes.Children.Add(Cell(icon, ShapeStyleIcon.Describe(style, false)));
            }
            rows.Children.Add(shapes);
            var lights = new WrapPanel();
            foreach (var mode in LightModeIcon.Modes)
            {
                var icon = new LightModeIcon { Width = 64, Height = 64, Foreground = text, Accent = new SolidColorBrush(map["Accent"]), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
                icon.SetState(mode, animate: false);
                lights.Children.Add(Cell(icon, LightModeIcon.Describe(mode, false)));
            }
            rows.Children.Add(lights);
            var glyphs = new WrapPanel();
            foreach (string id in R4Glyphs)
                glyphs.Children.Add(Cell(new LeafIcon { Glyph = id, Width = 32, Height = 32, Foreground = text, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left }, LeafGlyphs.Name(id, false)));
            rows.Children.Add(glyphs);
            var back = new Border { Background = new SolidColorBrush(map["Bar"]), Child = rows };
            back.Measure(new Size(1000, 700));
            back.Arrange(new Rect(0, 0, 1000, 700));
            using var shot = new RenderTargetBitmap(new PixelSize(1000, 700), new Vector(96, 96));
            shot.Render(back);
            using (var fs = File.Create(Path.Combine(dir, $"r4icons-{(theme == ThemeVariant.Dark ? "dark" : "light")}.png"))) shot.Save(fs, PngBitmapEncoderOptions.Default);
        }

        // S4.10 R5: the notes view icon, the graph scope icon and the new glyphs, light and dark
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var map = LeafColors.For(theme);
            var text = new SolidColorBrush(map["Text"]);
            var accent = new SolidColorBrush(map["Accent"]);
            StackPanel Cell(Control icon, string caption)
            {
                var cell = new StackPanel { Spacing = 4, Width = 120 };
                cell.Children.Add(icon);
                cell.Children.Add(new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = text });
                return cell;
            }
            var rows = new StackPanel { Spacing = 14, Margin = new Thickness(16) };
            var views = new WrapPanel();
            foreach (var (layout, order) in R5Views)
            {
                var icon = new ViewStateIcon { Width = 64, Height = 64, Foreground = text, Accent = accent, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
                icon.SetState(layout, order, animate: false);
                views.Children.Add(Cell(icon, ViewStateIcon.Describe(layout, order, false)));
            }
            rows.Children.Add(views);
            var graphs = new WrapPanel();
            foreach (var (scope, recording, orphans) in R5Graphs.Append((GraphScope.Near2, true, false)))
            {
                var icon = new GraphScopeIcon { Width = 64, Height = 64, Foreground = text, Accent = accent, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
                icon.SetState(scope, recording, orphans, animate: false);
                graphs.Children.Add(Cell(icon, GraphScopeIcon.Describe(scope, recording, orphans, false)));
            }
            rows.Children.Add(graphs);
            var glyphs = new WrapPanel();
            foreach (string id in R5Glyphs)
                glyphs.Children.Add(Cell(new LeafIcon { Glyph = id, Width = 32, Height = 32, Foreground = text, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left }, LeafGlyphs.Name(id, false)));
            rows.Children.Add(glyphs);
            var back = new Border { Background = new SolidColorBrush(map["Bar"]), Child = rows };
            back.Measure(new Size(1000, 640));
            back.Arrange(new Rect(0, 0, 1000, 640));
            using var shot = new RenderTargetBitmap(new PixelSize(1000, 640), new Vector(96, 96));
            shot.Render(back);
            using (var fs = File.Create(Path.Combine(dir, $"r5icons-{(theme == ThemeVariant.Dark ? "dark" : "light")}.png"))) shot.Save(fs, PngBitmapEncoderOptions.Default);
        }

        static void Save(Window w, string path)
        {
            using var frame = w.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
            frame.Save(path, PngBitmapEncoderOptions.Default);
        }
    }

    /// <summary>T59: every token exists in light and dark, the brushes read back from the resources are the palette's
    /// colours, and every contrast rule of spec 1.2 holds in both themes.</summary>
    private static void T59DesignColours()
    {
        double worstMargin = double.MaxValue;
        string worst = "";
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var (window, view) = OpenGallery(TestPrefs(), theme);
            try
            {
                var colours = view.GetVisualDescendants().OfType<Control>().First(c => c.Name == StyleGalleryView.Names.Colours);
                Eq(theme, colours.ActualThemeVariant, "gallery theme");
                var read = new Dictionary<string, Color>();
                foreach (string token in LeafColors.Tokens)
                {
                    True(colours.TryFindResource(LeafColors.Key(token), colours.ActualThemeVariant, out object? v) && v is ISolidColorBrush,
                        $"{token} is a brush in {theme}");
                    read[token] = ((ISolidColorBrush)v!).Color;
                    Eq(LeafColors.For(theme)[token], read[token], $"{token} in {theme}");
                }
                foreach (var (fore, back, min) in LeafColors.Rules)
                {
                    double c = LeafColors.Contrast(read[fore], read[back]);
                    True(c >= min, $"{theme} {fore} on {back}: {c:0.00} >= {min}");
                    if (c - min < worstMargin) { worstMargin = c - min; worst = $"{theme} {fore}/{back} {c:0.00} (min {min})"; }
                }
            }
            finally { window.Close(); Pump(() => true); }
        }
        Measurements["t59_rules"] = LeafColors.Rules.Count;
        Measurements["t59_tightest"] = worst;
    }

    /// <summary>T60: the icon family: unique ids, seven navigation glyphs, Chinese and English names; each glyph at 16,
    /// 24 and 48 px draws something, stays inside its box (stroke included) and leaves the corners transparent; the icon
    /// control's accessible name is the glyph's name in the chosen language.</summary>
    private static void T60DesignGlyphs()
    {
        Eq(LeafGlyphs.All.Count, LeafGlyphs.All.Select(g => g.Id).Distinct().Count(), "unique glyph ids");
        Eq(7, LeafGlyphs.All.Count(g => g.Nav), "navigation glyphs");
        True(LeafGlyphs.All.Count >= 23, "at least 7 + 16 glyphs");
        int drawn = 0;
        foreach (var g in LeafGlyphs.All)
        {
            True(g.Zh.Trim().Length > 0 && g.En.Trim().Length > 0, g.Id + " has names");
            foreach (double size in LeafMetrics.IconSizes)
            {
                double scale = size / LeafGlyphs.Design;
                var pen = new Pen(Brushes.Black, LeafGlyphs.StrokeWidth(size) / scale, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                var bounds = LeafGlyphs.Geometry(g.Id).GetRenderBounds(pen);
                True(bounds.X >= 0 && bounds.Y >= 0 && bounds.Right <= LeafGlyphs.Design && bounds.Bottom <= LeafGlyphs.Design,
                    $"{g.Id} inside its box at {size}: {bounds}");
                int px = (int)size;
                using var bmp = new RenderTargetBitmap(new PixelSize(px, px), new Vector(96, 96));
                using (var ctx = bmp.CreateDrawingContext()) LeafGlyphs.Draw(ctx, g.Id, new Rect(0, 0, px, px), Brushes.Black);
                using var sk = Pixels(bmp);
                int ink = 0;
                for (int y = 0; y < px; y++)
                    for (int x = 0; x < px; x++)
                        if (sk.GetPixel(x, y).Alpha > 0) ink++;
                True(ink > px, $"{g.Id} draws at {size} ({ink} px)");
                foreach (var (cx, cy) in new[] { (0, 0), (px - 1, 0), (0, px - 1), (px - 1, px - 1) })
                    Eq((byte)0, sk.GetPixel(cx, cy).Alpha, $"{g.Id} corner ({cx},{cy}) transparent at {size}");
                drawn++;
            }
            var zh = new LeafIcon { Glyph = g.Id };
            Eq(g.Zh, AutomationProperties.GetName(zh), g.Id + " accessible name zh");
            Eq(g.Zh, ToolTip.GetTip(zh) as string, g.Id + " tooltip zh");
            var en = new LeafIcon { Glyph = g.Id, English = true };
            Eq(g.En, AutomationProperties.GetName(en), g.Id + " accessible name en");
        }
        Measurements["t60_glyph_renders"] = drawn;
    }

    /// <summary>T61: pills, buttons, panel and rail in the gallery: names and tooltips, 40 px targets, keyboard focus
    /// ring; the rail by keyboard (Tab, Left / Right, Enter, Esc) with one segment open at a time; one panel at a time.</summary>
    private static void T61DesignComponents()
    {
        var prefs = TestPrefs(ShellSettings.AnimationsOff);
        var (window, view) = OpenGallery(prefs, ThemeVariant.Light);
        try
        {
            var pills = view.GetVisualDescendants().OfType<LeafPill>().ToList();
            True(Enum.GetValues<PillKind>().All(k => pills.Any(p => p.Kind == k)), "a pill of every kind");
            True(pills.All(p => !string.IsNullOrWhiteSpace(AutomationProperties.GetName(p))), "pills have names");
            var buttons = view.GetVisualDescendants().OfType<LeafButton>().ToList();
            True(buttons.Count >= 10, "buttons in the gallery");
            foreach (var b in buttons)
            {
                True(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(b)), "button name: " + b.Text);
                True(ToolTip.GetTip(b) is string tip && tip.Length > 0, "button tooltip: " + b.Text);
                if (b.IsEffectivelyVisible) True(b.Bounds.Width >= 40 && b.Bounds.Height >= 40, $"40 px target: {b.Text} {b.Bounds}");
            }
            var icon = view.DemoButtons.First(b => b.Kind == LeafButtonKind.Icon);
            True(!icon.LabelShown, "icon button without its label");
            icon.Focus(NavigationMethod.Tab);
            Pump(() => true);
            True(icon.FocusRingShown, "keyboard focus ring on a button");
            view.DemoButtons[0].Focus(NavigationMethod.Pointer);
            Pump(() => true);
            True(!icon.FocusRingShown && !view.DemoButtons[0].FocusRingShown, "no ring for pointer focus");

            var rail = view.Rail ?? throw new InvalidOperationException("no rail");
            Eq(3, rail.Segments.Count, "rail segments");
            // real Tab presses (Copilot R0 review 8) until the rail has it
            // start from the first header button (pointer focus, no ring), then Tab forward
            view.GetVisualDescendants().OfType<Button>().First(c => c.Name == StyleGalleryView.Names.ThemeLight).Focus(NavigationMethod.Pointer);
            Pump(() => true);
            int tabs = 0;
            while (!ReferenceEquals(Focused(window), rail) && tabs < 120) { Press(window, Avalonia.Input.Key.Tab, PhysicalKey.Tab); tabs++; }
            True(ReferenceEquals(Focused(window), rail), $"Tab reaches the rail ({tabs} presses)");
            True(rail.FocusRingShown, "rail shows the keyboard focus ring");
            Measurements["t61_tabs_to_rail"] = tabs;
            Eq(0, rail.SelectedIndex, "first segment selected");
            Press(window, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            Eq(1, rail.SelectedIndex, "Right moves to the next segment");
            Press(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            Pump(() => !rail.TimerRunning);
            Eq(1, rail.ExpandedIndex, "Enter opens it");
            True(rail.OptionsWidth(1) > 0, "its options are laid out");
            Press(window, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            Press(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            Pump(() => !rail.TimerRunning);
            Eq(2, rail.ExpandedIndex, "the next segment opens");
            Eq(0.0, rail.OptionsWidth(1), "the first one closed (one open at a time)");
            Press(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            Pump(() => !rail.TimerRunning);
            Eq(-1, rail.ExpandedIndex, "Esc closes it");
            Eq(0.0, rail.OptionsWidth(2), "nothing open");
            for (int i = 0; i < 3; i++) Press(window, Avalonia.Input.Key.Left, PhysicalKey.ArrowLeft);
            Eq(0, rail.SelectedIndex, "Left stops at the first segment");
            // a real mouse click on the first segment opens it; its colour dots are 40 px targets
            var chip = rail.GetVisualDescendants().OfType<Border>().First(b => AutomationProperties.GetName(b) == rail.Segments[0].Name);
            MouseClick(window, chip);
            Pump(() => !rail.TimerRunning);
            Eq(0, rail.ExpandedIndex, "a click opens the segment");
            var dots = rail.Segments[0].Options.GetVisualDescendants().OfType<Button>().ToList();
            True(dots.Count == 6 && dots.All(d => d.Bounds.Width >= 40 && d.Bounds.Height >= 40), $"colour dots are 40 px targets ({dots.Count})");
            MouseClick(window, dots[2]);
            Pump(() => !rail.TimerRunning);
            Eq(-1, rail.ExpandedIndex, "picking a colour closes the segment");

            var (a, b2) = (view.DemoPanels[0], view.DemoPanels[1]);
            a.Open();
            Pump(() => true);
            True(a.IsOpen && !b2.IsOpen, "panel A open");
            b2.Open();
            Pump(() => true);
            True(!a.IsOpen && b2.IsOpen, "opening B closed A");
            True(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(b2.CloseButton)), "close button named");
            b2.CloseButton.Focus(NavigationMethod.Tab);
            Pump(() => true);
            Press(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            True(!b2.IsOpen, "Esc inside the panel closes it");
            a.Open();
            Pump(() => true);
            MouseClick(window, a.CloseButton);
            True(!a.IsOpen, "a click on the close button closes the panel");
        }
        finally { window.Close(); Pump(() => true); }
    }

    /// <summary>T62: a state change animates once and its timer stops within 0.6 s; nothing runs when still; with
    /// animations off there are no in-between frames (icons, panel, rail); "system" follows Windows; the label switch
    /// shows the icon buttons' texts; both choices are saved in settings.json without losing the other fields.</summary>
    private static void T62DesignAnimation()
    {
        var prefs = TestPrefs(ShellSettings.AnimationsOn);
        var (window, view) = OpenGallery(prefs, ThemeVariant.Light);
        try
        {
            var icon = view.CornerIcon ?? throw new InvalidOperationException("no corner icon");
            var sw = Stopwatch.StartNew();
            icon.Manual = true;
            True(icon.TimerRunning, "timer runs during the change");
            Pump(() => !icon.TimerRunning, 5);
            double took = sw.Elapsed.TotalSeconds;
            True(took <= 0.6 + 0.15, $"animation stopped in {took:0.000}s (0.6 s plus pump slack)");
            True(icon.InBetweenFrames > 0, "in-between frames drawn with animations on");
            Eq(1.0, icon.Progress, "ends on the last frame");
            Measurements["t62_corner_animation_s"] = Math.Round(took, 3);

            var duplex = view.DuplexIcon!;
            duplex.Duplex = true;
            Pump(() => !duplex.TimerRunning, 5);
            var idle = Stopwatch.StartNew();
            Pump(() => idle.Elapsed.TotalSeconds > 1);
            var icons = view.GetVisualDescendants().OfType<StateIcon>().ToList();
            True(icons.Count >= 3 && icons.All(i => !i.TimerRunning), "no state icon timer while still");
            True(view.DemoPanels.All(p => !p.TimerRunning) && !view.Rail!.TimerRunning, "no panel or rail timer while still");

            // taken out of the window while animating: the frames stop (Copilot R0 review 3)
            var panel = view.DemoPanels[0];
            panel.Open();
            True(panel.TimerRunning, "panel animates");
            var putPanel = Detach(panel);
            Pump(() => true);
            True(!panel.TimerRunning && panel.Opacity == 1, "panel removed mid-animation: stopped");
            putPanel();
            panel.Close();
            Pump(() => !panel.TimerRunning, 5);
            var rail = view.Rail!;
            rail.Expand(1);
            True(rail.TimerRunning, "rail animates");
            var putRail = Detach(rail);
            Pump(() => true);
            True(!rail.TimerRunning, "rail removed mid-animation: stopped");
            putRail();
            rail.Collapse();
            Pump(() => !rail.TimerRunning, 5);
            icon.Manual = false;
            True(icon.TimerRunning, "icon animates");
            var putIcon = Detach(icon);
            True(!icon.TimerRunning && icon.Progress == 1, "icon removed mid-animation: stopped");
            putIcon();
            Pump(() => true);
            string zhName = AutomationProperties.GetName(icon) ?? "";
            icon.English = true;
            string enName = AutomationProperties.GetName(icon) ?? "";
            True(enName != zhName && enName.StartsWith("Corners", StringComparison.Ordinal), $"language change refreshes the name ({enName})");
            Eq(enName, ToolTip.GetTip(icon) as string, "and the tooltip");
            icon.English = false;
            icon.Manual = true;
            Pump(() => !icon.TimerRunning, 5);

            prefs.Animations = ShellSettings.AnimationsOff;
            icon.Manual = false;
            True(!icon.TimerRunning && icon.InBetweenFrames == 0 && icon.Progress == 1, "animations off: no in-between frame");
            view.DemoPanels[0].Open();
            True(!view.DemoPanels[0].TimerRunning && view.DemoPanels[0].Opacity == 1, "animations off: panel opens at once");
            view.Rail!.Expand(0);
            True(!view.Rail.TimerRunning && view.Rail.OptionsWidth(0) > 0, "animations off: rail opens at once");
            view.Rail.Collapse();

            True(!TestPrefs(ShellSettings.AnimationsSystem, reducedMotion: true).AnimationsEnabled, "system + Windows animations off = off");
            True(TestPrefs(ShellSettings.AnimationsSystem, reducedMotion: false).AnimationsEnabled, "system + Windows animations on = on");

            var iconButtons = view.DemoButtons.Where(b => b.Kind == LeafButtonKind.Icon).ToList();
            True(iconButtons.Count > 0 && iconButtons.All(b => !b.LabelShown), "labels off: icons only");
            prefs.ShowLabels = true;
            Pump(() => true);
            True(iconButtons.All(b => b.LabelShown), "labels on: texts shown");
            prefs.ShowLabels = false;
            Pump(() => true);
            True(iconButtons.All(b => !b.LabelShown), "labels off again");
        }
        finally { window.Close(); Pump(() => true); }

        string shell = NewDir("shell62");
        string file = Path.Combine(shell, "settings.json");
        var s = new ShellSettings { DataDirectory = shell };
        Eq(ShellSettings.AnimationsSystem, s.LoadUiAnimations(), "no file: animations follow Windows");
        True(!s.LoadShowLabels(), "no file: labels off");
        s.SaveLanguageChoice(ShellText.En);
        s.SaveSplash(false);
        var saved = new UiPrefs(s, () => false) { Animations = ShellSettings.AnimationsOff, ShowLabels = true };
        var o = JsonNode.Parse(File.ReadAllText(file))!;
        Eq("off", (string?)o["UiAnimations"], "animation choice saved");
        Eq(true, (bool?)o["ShowLabels"], "label choice saved");
        Eq(ShellText.En, (string?)o["UiLanguage"], "language kept");
        Eq(false, (bool?)o["Splash"], "splash kept");
        s.SaveLanguageChoice(ShellText.Zh);
        var again = new UiPrefs(s, () => false);
        Eq(ShellSettings.AnimationsOff, again.Animations, "animation choice kept by a language save");
        True(again.ShowLabels, "label choice kept by a language save");
        Eq(1, (int?)JsonNode.Parse(File.ReadAllText(file))!["Version"], "version stays 1");
        File.WriteAllText(file, "{\"Version\": 1, \"UiLanguage\": \"zh-TW\", \"UiAnimations\": \"fast\", \"ShowLabels\": \"yes\"}");
        Eq(ShellSettings.AnimationsSystem, s.LoadUiAnimations(), "unknown animation value reads as system");
        True(!s.LoadShowLabels(), "non-boolean labels read as off");
        Throws<ArgumentException>(() => saved.Animations = "fast", "unknown choice refused");
    }

    /// <summary>T63: the style gallery opens in light and dark with all its sections; switching theme, language and the
    /// two choices from its own buttons works; no single UI-thread slice reaches 0.1 s.</summary>
    private static void T63DesignGallery()
    {
        double before = _maxUiSlice;
        _maxUiSlice = 0;
        double worstClick = 0;
        try
        {
            var prefs = TestPrefs(ShellSettings.AnimationsOn);
            // the first gallery window of the process also loads fonts, templates and code (one-time start-up cost);
            // it is measured and recorded separately, the 0.1 s limit applies from the second window on
            var first = Stopwatch.StartNew();
            var (w0, _) = OpenGallery(prefs, ThemeVariant.Light);
            Measurements["t63_first_open_s"] = Math.Round(first.Elapsed.TotalSeconds, 3);
            Measurements["t63_first_open_max_slice_s"] = Math.Round(_maxUiSlice, 3);
            w0.Close();
            Pump(() => true);
            _maxUiSlice = 0;
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                var (window, view) = OpenGallery(prefs, theme);
                try
                {
                    var names = view.GetVisualDescendants().OfType<Control>().Select(c => c.Name).Where(n => n is not null).ToHashSet();
                    foreach (string n in new[]
                    {
                        StyleGalleryView.Names.Root, StyleGalleryView.Names.Colours, StyleGalleryView.Names.Glyphs, StyleGalleryView.Names.States,
                        StyleGalleryView.Names.Pills, StyleGalleryView.Names.Buttons, StyleGalleryView.Names.Panels, StyleGalleryView.Names.Rail,
                        StyleGalleryView.Names.ThemeLight, StyleGalleryView.Names.ThemeDark, StyleGalleryView.Names.Animations,
                        StyleGalleryView.Names.Labels, StyleGalleryView.Names.Language,
                    })
                        True(names.Contains(n), $"{n} in the gallery ({theme})");
                    Eq(theme, view.GetVisualDescendants().OfType<Control>().First(c => c.Name == StyleGalleryView.Names.Colours).ActualThemeVariant, "theme applied");
                    foreach (string name in new[] { StyleGalleryView.Names.ThemeDark, StyleGalleryView.Names.ThemeLight, StyleGalleryView.Names.Language, StyleGalleryView.Names.Labels, StyleGalleryView.Names.Animations })
                    {
                        var b = view.GetVisualDescendants().OfType<Button>().First(c => c.Name == name);
                        var sw = Stopwatch.StartNew();
                        Click(b);
                        worstClick = Math.Max(worstClick, sw.Elapsed.TotalSeconds);
                        Pump(() => true);
                    }
                    True(view.English, "language switched by its button");
                    True(prefs.ShowLabels, "labels switched by its button");
                    Eq(ShellSettings.AnimationsOff, prefs.Animations, "animation choice stepped on -> off");
                    view.SetEnglish(false);
                    prefs.ShowLabels = false;
                    prefs.Animations = ShellSettings.AnimationsOn;
                    Pump(() => true);
                }
                finally { window.Close(); Pump(() => true); }
            }
            Measurements["t63_gallery_max_slice_s"] = Math.Round(_maxUiSlice, 3);
            Measurements["t63_gallery_rebuild_s"] = Math.Round(worstClick, 3);
            True(_maxUiSlice < 0.1, $"longest UI slice {_maxUiSlice:0.000}s < 0.1 s");
            True(worstClick < 0.1, $"longest gallery rebuild {worstClick:0.000}s < 0.1 s");
        }
        finally { _maxUiSlice = Math.Max(before, _maxUiSlice); }
    }
}
