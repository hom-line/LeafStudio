using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Report;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.12 T104-T106: mode 5 "報告／書寫" (spec `_handoff/S4_12_REPORT_SPEC_zh_TW.md`, dispatch
/// `_handoff/S4_12_CODEX_DISPATCH_zh_TW.md`). Written by Claude before the implementation (contract:
/// app/Dsp.Core/TempInk.cs, app/Dsp.UI/Report/*); the implementing branch does not change this file. T104's answers
/// come from the Tk version's own code (tools/s412_reference.py, made by the test itself: it only imports modes_core
/// and pdf_security_gate, which read and write nothing). The sources are made by the real engine; nothing leaves the
/// computer.</summary>
internal static partial class Program
{
    // ------------------------------------------------------------------ T104: the core against the Tk version
    private static JsonObject Ref412()
    {
        string dir = Path.Combine(TkRef("s412", root =>
        {
            var (code, output) = RunPython411(Path.Combine(TkRoot(), "tools", "s412_reference.py"), Path.Combine(root, "reference"));
            True(code == 0, "tools/s412_reference.py made the reference: " + output);
        }), "reference");
        if (_evidence is not null) File.Copy(Path.Combine(dir, "reference.json"), Path.Combine(_evidence, "s412_reference.json"), true);
        return JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "reference.json")))!.AsObject();
    }

    private const int Pages412 = 10;

    /// <summary>Every page's strokes after a step: the reference's (a missing page = none) against TempInk's, the points
    /// multiplied by (sx, sy) first (the D163 fractions case).</summary>
    private static void SameInk412(JsonObject after, TempInk ink, string where, double sx = 1, double sy = 1)
    {
        var pages = after["pages"]!.AsObject();
        for (int p = 0; p < Pages412; p++)
        {
            var want = pages[p.ToString(System.Globalization.CultureInfo.InvariantCulture)]?.AsArray() ?? [];
            var got = ink.Strokes(p);
            Eq(want.Count, got.Count, $"{where}: strokes on page {p}");
            for (int i = 0; i < Math.Min(want.Count, got.Count); i++)
            {
                var w = want[i]!.AsArray();
                Eq((string)w[0]!, got[i].Colour, $"{where}: page {p} stroke {i} colour");
                Eq((double)w[1]!, got[i].Width, $"{where}: page {p} stroke {i} width");
                var pts = w[2]!.AsArray();
                Eq(pts.Count, got[i].Points.Count, $"{where}: page {p} stroke {i} points");
                for (int k = 0; k < Math.Min(pts.Count, got[i].Points.Count); k++)
                {
                    double x = (double)pts[k]![0]!, y = (double)pts[k]![1]!;
                    True(Math.Abs(x - got[i].Points[k].X * sx) < 1e-9 && Math.Abs(y - got[i].Points[k].Y * sy) < 1e-9,
                        $"{where}: page {p} stroke {i} point {k}: want ({x}, {y}), got ({got[i].Points[k].X * sx}, {got[i].Points[k].Y * sy})");
                }
            }
        }
        Eq((int)after["count"]!, ink.Count, $"{where}: stroke count");
    }

    /// <summary>Replays the reference's steps on a new TempInk; with (sx, sy) ≠ 1 the coordinates are stored as
    /// fractions (x / sx) and the eraser gets the scale (D163), which must give the same strokes.</summary>
    private static void Replay412(JsonArray ops, double sx, double sy, string what)
    {
        var ink = new TempInk();
        for (int s = 0; s < ops.Count; s++)
        {
            var step = ops[s]!.AsObject();
            var op = step["op"]!.AsArray();
            string name = (string)op[0]!;
            string where = $"{what} step {s} ({op.ToJsonString()})";
            int? Page(int i) => op[i] is null ? null : (int)op[i]!;
            double D(int i) => (double)op[i]!;
            switch (name)
            {
                case "start": ink.Start(Page(1)!.Value, D(2) / sx, D(3) / sy, (string)op[4]!, D(5)); break;
                case "extend": ink.Extend(Page(1)!.Value, D(2) / sx, D(3) / sy); break;
                case "erase":
                    bool removed = sx == 1 && sy == 1 ? ink.EraseAt(Page(1)!.Value, D(2), D(3), D(4)) : ink.EraseAt(Page(1)!.Value, D(2), D(3), D(4), sx, sy);
                    Eq((bool)step["removed"]!, removed, where + ": removed");
                    break;
                case "undo": ink.Undo(Page(1)!.Value); break;
                case "clear": ink.Clear(Page(1)); break;
                case "insert": ink.InsertPage(Page(1)!.Value); break;
                default: throw new InvalidOperationException(name);
            }
            SameInk412(step["after"]!.AsObject(), ink, where, sx, sy);
        }
    }

    /// <summary>T104: TempInk and the preview gate are the Tk version's (modes_core.TempInk on the reference's steps:
    /// strokes, erasing, undo, clear, blank pages; format_timer; WIDTHS; pdf_security_gate.check("preview")); the same
    /// steps stored as fractions of an 800 × 1100 page give the same strokes (D163); TempInk has no way to save or
    /// export (only the contract's members), and neither has the report view model.</summary>
    private static void T104ReportCore()
    {
        var r = Ref412();
        var ops = r["ops"]!.AsArray();
        True(ops.Count >= 30, "reference steps");
        Replay412(ops, 1, 1, "pixels");
        Replay412(ops, 800, 1100, "fractions");
        Replay412(ops, 1, 1, "pixels again (a fresh ink)");

        foreach (var pair in r["timer"]!.AsArray())
            Eq((string)pair![1]!, TempInk.FormatTimer((double)pair[0]!), $"format_timer({(double)pair[0]!})");
        Eq((double)r["widths"]!["thin"]!, TempInk.Thin, "WIDTHS thin");
        Eq((double)r["widths"]!["thick"]!, TempInk.Thick, "WIDTHS thick");
        True(!TempInk.Exportable, "TempInk is not exportable");

        // only the contract's members: nothing that saves, serialises or writes
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var publicMembers = typeof(TempInk).GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m is not ConstructorInfo && !(m is MethodInfo mi && mi.IsSpecialName))
            .Select(m => m.Name).Distinct().OrderBy(n => n, StringComparer.Ordinal);
        Eq("Blue,Clear,Count,DefaultWidth,EraseAt,EraseRadius,Exportable,Extend,FormatTimer,InsertPage,Red,Start,Strokes,Thick,Thin,Undo",
            string.Join(",", publicMembers), "TempInk's public members are the contract's");
        string[] banned = ["Save", "Export", "Serial", "Json", "Write", "Store", "Persist", "File", "Copy"];
        foreach (var type in new[] { typeof(TempInk), typeof(ReportViewModel), typeof(InkStroke) })
            foreach (var m in type.GetMembers(all))
                True(!banned.Any(b => m.Name.Contains(b, StringComparison.OrdinalIgnoreCase)) || m.Name is "Exportable" or "get_Exportable",
                    $"{type.Name}.{m.Name}: no member that saves or exports ink");
        True(typeof(TempInk).GetFields(BindingFlags.NonPublic | BindingFlags.Instance).All(f => !typeof(Stream).IsAssignableFrom(f.FieldType)),
            "TempInk holds no stream");

        // the preview gate
        int n = 0;
        foreach (var g in r["gate"]!.AsArray())
        {
            var sources = g!["sources"]!.AsArray().Select(s => new TextCopyGate.Source((string)s!["path"]!, (string)s["kind"]!, (bool)s["encrypted"]!,
                (bool)s["needs_password"]!, (int)s["signatures"]!, (int)s["form_type"]!, (string)s["error"]!)).ToList();
            var d = PreviewGate.Check(sources);
            string where = $"preview gate case {n++} ({string.Join(", ", sources.Select(s => Path.GetFileName(s.Path)))})";
            Eq((bool)g["allow"]!, d.Allow, where + ": allow");
            Eq((string)g["code"]!, d.Code, where + ": code");
            Eq(string.Join("|", g["reasons"]!.AsArray().Select(x => (string)x!)), string.Join("|", d.Reasons), where + ": reasons");
            Eq(string.Join("|", g["warnings"]!.AsArray().Select(x => (string)x!)), string.Join("|", d.Warnings), where + ": warnings");
        }
    }

    // ------------------------------------------------------------------ T105, T106: the screen
    /// <summary>The real engine, except that a file named locked.pdf reports that it needs a password (the engine
    /// cannot make an encrypted PDF).</summary>
    private sealed class LockedEngine412(IPdfEngine inner) : IPdfEngine
    {
        public PdfFacts Inspect(string pdfPath)
        {
            var facts = inner.Inspect(pdfPath);
            return Path.GetFileName(pdfPath).Equals("locked.pdf", StringComparison.OrdinalIgnoreCase) ? facts with { NeedsPassword = true, Encrypted = true } : facts;
        }
        public RenderedPage Render(string pdfPath, int page, int width, int height) => inner.Render(pdfPath, page, width, height);
    }

    private sealed class Report412
    {
        public required Window Window { get; init; }
        public required ShellViewModel Vm { get; init; }
        public required ShellView View { get; init; }
        public required ReportPage Page { get; init; }
        public required EngineHost Engine { get; init; }
        public required string ShellDir { get; init; }
        public required string NotesDir { get; init; }
        public TimeSpan Clock;
        public IReadOnlyList<PageItem>? Collection;
        public IReadOnlyList<string> Pick = [];
        public double Width = 1280, Height = 800;
    }

    /// <summary>The shell with the real engine on the ⑤ page; the presentation window is shown as a normal window of
    /// <see cref="Report412.Width"/> × <see cref="Report412.Height"/>; the clock, ① 's pages and the picker are the
    /// test's.</summary>
    private static Report412 OpenReport412(string tag, string language = ShellText.Zh)
    {
        var engine = RealEngine();
        var notes = NotesEnv([], out string notesDir);
        notes = new NotesEnvironment { DataDirectory = notes.DataDirectory, Engine = engine, Recordings = notes.Recordings, LegacyRootsFile = null, DefaultRoot = notes.DefaultRoot };
        string shell = NewDir(tag + "-shell");
        new ShellSettings { DataDirectory = shell }.SaveLanguageChoice(language);
        Report412? t = null;
        var services = new ShellServices
        {
            Camera = MakeTestCamera,
            Notes = notes,
            Settings = new ShellSettings { DataDirectory = shell },
            LocateAlgo = () => null,
            AlgoSessionBase = Path.Combine(shell, "algo-ws"),
            AlgoStartDelay = null,
            CreateNotes = NotesModule.Create,
            EngineStatus = () => "ENGINE_NOT_FOUND",
            Report = s => new ReportServices
            {
                Text = s.Text, EngineProblem = s.EngineProblem, IsEnglish = s.IsEnglish,
                Engine = () => s.Engine() is { } e ? new LockedEngine412(e) : null,
                CollectionPages = () => t?.Collection,
                Clock = () => t?.Clock ?? TimeSpan.Zero,
            },
        };
        var (window, vm, view) = Open(services);
        vm.Prefs.Animations = ShellSettings.AnimationsOff;
        vm.Navigate(ShellViewModel.ReportKey);
        Pump(() => true);
        var page = view.CurrentPage as ReportPage ?? throw new InvalidOperationException("report page not shown: " + view.CurrentPage?.Name);
        t = new Report412 { Window = window, Vm = vm, View = view, Page = page, Engine = engine, ShellDir = shell, NotesDir = notesDir };
        page.PickOpen = () => Task.FromResult(t.Pick);
        page.ShowWindow = w =>
        {
            w.WindowState = WindowState.Normal;
            w.Width = t.Width;
            w.Height = t.Height;
            w.Show();
        };
        return t;
    }

    private static ReportWindow Presenting412(Report412 t, double seconds = 60)
    {
        Pump(() => t.Page.ViewModel.Presenting && t.Page.Window is { IsVisible: true } && !t.Page.ViewModel.Busy, seconds);
        Pump(() => true);
        return t.Page.Window!;
    }

    /// <summary>A stage point at fractions (fx, fy) of the drawn page.</summary>
    private static Point At412(ReportWindow w, double fx, double fy) =>
        new(w.PageRect.X + fx * w.PageRect.Width, w.PageRect.Y + fy * w.PageRect.Height);

    /// <summary>A real mouse drag on the stage through the headless window, at fractions of the page.</summary>
    private static void Drag412(ReportWindow w, params (double X, double Y)[] fractions)
    {
        var stage = Named<Control>(w, ReportWindow.Names.Stage);
        Point Win((double X, double Y) f) => stage.TranslatePoint(At412(w, f.X, f.Y), w) ?? throw new InvalidOperationException("stage not on screen");
        var first = Win(fractions[0]);
        w.MouseMove(first, RawInputModifiers.None);
        w.MouseDown(first, MouseButton.Left, RawInputModifiers.None);
        foreach (var f in fractions.Skip(1)) w.MouseMove(Win(f), RawInputModifiers.LeftMouseButton);
        w.MouseUp(Win(fractions[^1]), MouseButton.Left, RawInputModifiers.None);
        Pump(() => true);
    }

    private static void MouseOver412(ReportWindow w, double fx, double fy)
    {
        var stage = Named<Control>(w, ReportWindow.Names.Stage);
        w.MouseMove(stage.TranslatePoint(At412(w, fx, fy), w)!.Value, RawInputModifiers.None);
        Pump(() => true);
    }

    private static void Key412(Window w, Avalonia.Input.Key key, PhysicalKey physical) => Press(w, key, physical);

    /// <summary>Escape closes the window on the key press, so there is no window left for the release.</summary>
    private static void Escape412(Window w)
    {
        w.KeyPress(Avalonia.Input.Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Pump(() => true);
    }

    /// <summary>Names and sizes of every file under the folders (to show nothing was written).</summary>
    private static string Files412(params string[] dirs) =>
        string.Join("\n", dirs.SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories)).Select(f => f + " " + new FileInfo(f).Length).Order(StringComparer.Ordinal));

    private static string Png412(string dir, string name)
    {
        using var bmp = new SkiaSharp.SKBitmap(300, 200);
        bmp.Erase(new SkiaSharp.SKColor(30, 120, 200));
        using var img = SkiaSharp.SKImage.FromBitmap(bmp);
        using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        string path = Path.Combine(dir, name);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private static void Closed412(Report412 t, TempInk ink, string what)
    {
        Pump(() => t.Page.Window is null && !t.Page.ViewModel.Presenting, 10);
        Eq(0, ink.Count, what + ": all ink cleared");
        Eq(0, t.Page.ViewModel.Slides.Count, what + ": the pages dropped");
    }

    /// <summary>T105: the ⑤ screen. The page (open, from collection off without ① pages, Leaf look); real clicks: open a
    /// 3-page PDF → the presentation window (names, toolbar buttons with names and tooltips and no symbol characters,
    /// strip 150 px with a thumbnail per page, notice, page and tool lines, timer) → draw with the mouse (red, thin;
    /// stored as fractions of the page), thick, blue, laser (a dot that follows, no ink, gone when the pointer leaves),
    /// eraser (and back to the pen), keys (pages, R B 1 2 L E Z C), a thumbnail click, a blank page (later ink moves on)
    /// → pen, pen eraser end, touch, a palm touch while the pen is down → a smaller window keeps the ink on the page
    /// (D163) → the timer → dark, 1024 px → Escape closes and clears; the source unchanged and no file written in the
    /// shell, notes or source folders. Then: from collection and 關閉; a picture and the window's own close; a
    /// password PDF refused with the reason; English with no Chinese left.</summary>
    private static void T105ReportScreen()
    {
        var t = OpenReport412("rp105");
        var page = t.Page;
        var vm = page.ViewModel;
        try
        {
            string src = NewDir("rp105-src");
            string pdf = BlankPdf412(t.Engine, src, "talk.pdf", 3);
            string pdfSha = Sha(pdf);
            Same412(vm, t.Vm.Report, "the shell keeps the page's view model");
            Eq(ReportPage.Names.Page, page.Name, "page name");
            foreach (string name in new[] { ReportPage.Names.Title, ReportPage.Names.Intro, ReportPage.Names.Status })
                True(Named<Control>(page, name) is not null, "control " + name);
            Eq(t.Vm.T("report.intro"), Named<TextBlock>(page, ReportPage.Names.Intro).Text, "the explanation");
            foreach (string name in new[] { ReportPage.Names.Open, ReportPage.Names.FromCollection })
            {
                var c = Named<Control>(page, name);
                True(c is LeafButton { IsEffectivelyVisible: true } && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(c)) && ToolTip.GetTip(c) is string { Length: > 0 } && c.Bounds.Height >= 40,
                    name + " is a Leaf button with a name, a tooltip and a 40 px target");
            }
            True(Named<Control>(page, ReportPage.Names.Open) is LeafButton { Kind: LeafButtonKind.Primary }, "open is the primary button");
            True(!vm.CanOpenFromCollection && !Named<Control>(page, ReportPage.Names.FromCollection).IsEffectivelyEnabled, "from collection off while ① has no pages");
            True(!vm.Presenting && page.Window is null, "nothing presented yet");
            NoSymbolIcons(page, "report page (light)");
            Readable(page, false, "report page (light)");
            // the theme setting may write the shell settings file; do it before the file list is taken
            t.Vm.Prefs.Theme = ShellSettings.ThemeDark;
            Pump(() => true);
            Readable(page, true, "report page (dark)");
            t.Vm.Prefs.Theme = ShellSettings.ThemeLight;
            Pump(() => true);
            string filesBefore = Files412(t.ShellDir, t.NotesDir, src);

            // open (real click; the picker answers)
            t.Pick = [pdf];
            MouseClick(t.Window, Named<Control>(page, ReportPage.Names.Open));
            var w = Presenting412(t);
            Same412(vm, w.ViewModel, "the window shows the page's view model");
            Eq("", vm.Status, "no message after a good open");
            Eq(ReportWindow.Names.Window, w.Name, "window name");
            Eq(t.Vm.T("report.window.title"), w.Title, "window title");
            Eq(3, vm.Slides.Count, "three pages");
            True(vm.Slides.All(s => !s.IsBlank && s.Page!.Path == pdf), "the pages of the PDF");
            Eq(0, vm.Index, "first page shown");
            var ink = vm.Ink;
            Eq(0, ink.Count, "no ink at the start");
            var names = w.GetVisualDescendants().OfType<Control>().Select(x => x.Name).Where(x => x is not null).ToHashSet();
            foreach (string name in ReportWindow.Names.Tools.Concat(new[]
                     {
                         ReportWindow.Names.Toolbar, ReportWindow.Names.Info, ReportWindow.Names.Strip, ReportWindow.Names.StripToggle, ReportWindow.Names.Stage,
                         ReportWindow.Names.PageText, ReportWindow.Names.ToolText, ReportWindow.Names.Notice, ReportWindow.Names.Timer,
                     }).Concat(Enumerable.Range(0, 3).Select(i => ReportWindow.Names.ThumbPrefix + i)))
                True(names.Contains(name), "control " + name);
            var toolbar = Named<Control>(w, ReportWindow.Names.Toolbar);
            foreach (string name in ReportWindow.Names.Tools)
            {
                var c = Named<Control>(w, name);
                True(c is Button && c.GetVisualAncestors().Contains(toolbar) && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(c)) && ToolTip.GetTip(c) is string { Length: > 0 },
                    name + " is a toolbar button with a name and a tooltip");
            }
            Eq(ReportWindow.Names.StripWidth, Named<Control>(w, ReportWindow.Names.Strip).Bounds.Width, "strip width");
            Eq(t.Vm.T("report.notice"), Named<TextBlock>(w, ReportWindow.Names.Notice).Text, "the temporary-ink notice");
            Eq("第 1／3 頁", vm.PageText, "page line");
            Eq(vm.PageText, Named<TextBlock>(w, ReportWindow.Names.PageText).Text, "page line shown");
            Eq("畫筆　細", vm.ToolText, "tool line");
            Eq(vm.ToolText, Named<TextBlock>(w, ReportWindow.Names.ToolText).Text, "tool line shown");
            Eq("00:00", Named<TextBlock>(w, ReportWindow.Names.Timer).Text, "timer at the start");
            True(w.PageRect.Width > 100 && w.PageRect.Height > 100, "the page is drawn: " + w.PageRect);
            True(Math.Abs(w.PageRect.Width / w.PageRect.Height - 595.0 / 842.0) < 0.02, "aspect kept: " + w.PageRect);
            NoSymbolIcons(w, "report window");
            Readable(w, false, "report window");
            DarkChrome412(w, "report window");

            // the mouse pen: red, thin, stored as fractions of the page
            Drag412(w, (0.1, 0.1), (0.3, 0.12), (0.5, 0.15));
            Eq(1, ink.Count, "one stroke");
            var s0 = ink.Strokes(0)[0];
            Eq(TempInk.Red, s0.Colour, "red");
            Eq(TempInk.Thin, s0.Width, "thin");
            True(s0.Points.Count >= 3 && Math.Abs(s0.Points[0].X - 0.1) < 0.01 && Math.Abs(s0.Points[0].Y - 0.1) < 0.01 && Math.Abs(s0.Points[^1].X - 0.5) < 0.01,
                "points are fractions of the page: " + string.Join(" ", s0.Points.Select(p => $"({p.X:0.###},{p.Y:0.###})")));
            MouseClick(w, Named<Control>(w, ReportWindow.Names.Thick));
            Eq("畫筆　粗", vm.ToolText, "thick");
            Drag412(w, (0.1, 0.3), (0.4, 0.32));
            Eq(TempInk.Thick, ink.Strokes(0)[1].Width, "thick stroke");
            MouseClick(w, Named<Control>(w, ReportWindow.Names.Blue));
            Eq(TempInk.Blue, vm.Colour, "blue");
            Eq(TempInk.Thick, vm.Width, "the width stays when the colour changes");

            // laser: a dot that follows, no ink, gone when the pointer leaves
            MouseClick(w, Named<Control>(w, ReportWindow.Names.Laser));
            Eq(ReportViewModel.Laser, vm.Tool, "laser");
            Eq("雷射筆（不留痕）", vm.ToolText, "laser tool line");
            MouseOver412(w, 0.6, 0.6);
            True(vm.LaserAt is { } la && Math.Abs(la.X - 0.6) < 0.01 && Math.Abs(la.Y - 0.6) < 0.01, "the laser dot follows the pointer: " + vm.LaserAt);
            True(Named<Control>(w, ReportWindow.Names.LaserDot).IsEffectivelyVisible, "laser dot shown");
            Drag412(w, (0.6, 0.6), (0.7, 0.7));
            Eq(2, ink.Count, "the laser leaves no ink");
            w.Feed(PointerType.Mouse, ReportInput.Leave, default);
            Pump(() => true);
            True(vm.LaserAt is null && !Named<Control>(w, ReportWindow.Names.LaserDot).IsEffectivelyVisible, "the dot goes when the pointer leaves");

            // eraser: removes the stroke under it; pressing it again goes back to the pen
            MouseClick(w, Named<Control>(w, ReportWindow.Names.Eraser));
            Eq(ReportViewModel.Eraser, vm.Tool, "eraser");
            Drag412(w, (0.3, 0.12));
            Eq(1, ink.Count, "the eraser removed the first stroke");
            Eq(TempInk.Thick, ink.Strokes(0)[0].Width, "the thick stroke stays");
            MouseClick(w, Named<Control>(w, ReportWindow.Names.Eraser));
            Eq(ReportViewModel.Pen, vm.Tool, "eraser again: back to the pen");

            // keys and the strip
            Key412(w, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            Eq(1, vm.Index, "Right: next page");
            Eq("第 2／3 頁", Named<TextBlock>(w, ReportWindow.Names.PageText).Text, "page line follows");
            Drag412(w, (0.2, 0.2), (0.3, 0.3));
            Eq(1, ink.Strokes(1).Count, "ink on page 2");
            Key412(w, Avalonia.Input.Key.Left, PhysicalKey.ArrowLeft);
            Eq(0, vm.Index, "Left: previous page");
            Eq(1, ink.Strokes(0).Count, "page 1 keeps its ink");
            Key412(w, Avalonia.Input.Key.Space, PhysicalKey.Space);
            Eq(1, vm.Index, "Space: next page");
            Key412(w, Avalonia.Input.Key.PageDown, PhysicalKey.PageDown);
            Eq(2, vm.Index, "Page Down: next page");
            Key412(w, Avalonia.Input.Key.PageDown, PhysicalKey.PageDown);
            Eq(2, vm.Index, "the last page stays");
            Key412(w, Avalonia.Input.Key.PageUp, PhysicalKey.PageUp);
            Eq(1, vm.Index, "Page Up: previous page");
            MouseClick(w, Named<Control>(w, ReportWindow.Names.ThumbPrefix + 0));
            Eq(0, vm.Index, "a thumbnail click jumps");
            foreach (var (key, physical, check, what) in new (Avalonia.Input.Key, PhysicalKey, Func<bool>, string)[]
                     {
                         (Avalonia.Input.Key.R, PhysicalKey.R, () => vm.Colour == TempInk.Red && vm.Tool == ReportViewModel.Pen, "R: red pen"),
                         (Avalonia.Input.Key.B, PhysicalKey.B, () => vm.Colour == TempInk.Blue, "B: blue pen"),
                         (Avalonia.Input.Key.D1, PhysicalKey.Digit1, () => vm.Width == TempInk.Thin, "1: thin"),
                         (Avalonia.Input.Key.D2, PhysicalKey.Digit2, () => vm.Width == TempInk.Thick, "2: thick"),
                         (Avalonia.Input.Key.L, PhysicalKey.L, () => vm.Tool == ReportViewModel.Laser, "L: laser"),
                         (Avalonia.Input.Key.L, PhysicalKey.L, () => vm.Tool == ReportViewModel.Pen, "L again: pen"),
                         (Avalonia.Input.Key.E, PhysicalKey.E, () => vm.Tool == ReportViewModel.Eraser, "E: eraser"),
                         (Avalonia.Input.Key.E, PhysicalKey.E, () => vm.Tool == ReportViewModel.Pen, "E again: pen"),
                     })
            {
                Key412(w, key, physical);
                True(check(), what);
            }
            Drag412(w, (0.5, 0.5), (0.6, 0.55));
            Eq(2, ink.Strokes(0).Count, "another stroke on page 1");
            Key412(w, Avalonia.Input.Key.Z, PhysicalKey.Z);
            Eq(1, ink.Strokes(0).Count, "Z: undo");
            MouseClick(w, Named<Control>(w, ReportWindow.Names.Undo));
            Eq(0, ink.Strokes(0).Count, "復原 button: undo");
            Drag412(w, (0.5, 0.5), (0.6, 0.55));
            Key412(w, Avalonia.Input.Key.C, PhysicalKey.C);
            Eq(0, ink.Strokes(0).Count, "C: clear page");
            Drag412(w, (0.5, 0.5), (0.6, 0.55));
            MouseClick(w, Named<Control>(w, ReportWindow.Names.Clear));
            Eq(0, ink.Strokes(0).Count, "清除本頁 button");
            Eq(1, ink.Strokes(1).Count, "other pages keep their ink");
            Drag412(w, (0.4, 0.4), (0.45, 0.45));

            // a blank page after this one; later ink moves on
            MouseClick(w, Named<Control>(w, ReportWindow.Names.Blank));
            Eq(4, vm.Slides.Count, "a blank page was added");
            Eq(1, vm.Index, "the blank page is shown");
            True(vm.Slides[1].IsBlank, "page 2 is blank");
            Eq(0, ink.Strokes(1).Count, "the blank page has no ink");
            Eq(1, ink.Strokes(2).Count, "the old page 2's ink moved with it");
            Eq(1, ink.Strokes(0).Count, "page 1 keeps its ink");
            Pump(() => w.GetVisualDescendants().OfType<Control>().Any(c => c.Name == ReportWindow.Names.ThumbPrefix + 3), 5);
            True(Math.Abs(w.PageRect.Width / w.PageRect.Height - 595.0 / 842.0) < 0.02, "the blank page is an A4 sheet: " + w.PageRect);
            Eq("第 2／4 頁", vm.PageText, "page line counts the blank page");
            Drag412(w, (0.2, 0.2), (0.8, 0.8));
            Eq(1, ink.Strokes(1).Count, "drawing on the blank page");

            // pen, the pen's eraser end, touch, a palm touch while the pen is down (D162)
            int before = ink.Strokes(1).Count;
            w.Feed(PointerType.Pen, ReportInput.Down, At412(w, 0.1, 0.6));
            w.Feed(PointerType.Pen, ReportInput.Move, At412(w, 0.2, 0.62));
            w.Feed(PointerType.Pen, ReportInput.Move, At412(w, 0.3, 0.64));
            w.Feed(PointerType.Pen, ReportInput.Up, At412(w, 0.3, 0.64));
            Pump(() => true);
            Eq(before + 1, ink.Strokes(1).Count, "the pen draws");
            Eq(vm.Width, ink.Strokes(1)[^1].Width, "the pen uses the fixed width (no pressure)");
            w.Feed(PointerType.Pen, ReportInput.Down, At412(w, 0.2, 0.62), eraserTip: true);
            w.Feed(PointerType.Pen, ReportInput.Up, At412(w, 0.2, 0.62), eraserTip: true);
            Pump(() => true);
            Eq(before, ink.Strokes(1).Count, "the pen's eraser end erases");
            Eq(ReportViewModel.Pen, vm.Tool, "the eraser end does not change the tool");
            w.Feed(PointerType.Touch, ReportInput.Down, At412(w, 0.6, 0.1));
            w.Feed(PointerType.Touch, ReportInput.Move, At412(w, 0.7, 0.15));
            w.Feed(PointerType.Touch, ReportInput.Up, At412(w, 0.7, 0.15));
            Pump(() => true);
            Eq(before + 1, ink.Strokes(1).Count, "touch draws");
            w.Feed(PointerType.Pen, ReportInput.Down, At412(w, 0.1, 0.9));
            w.Feed(PointerType.Touch, ReportInput.Down, At412(w, 0.9, 0.3));
            w.Feed(PointerType.Pen, ReportInput.Move, At412(w, 0.2, 0.9));
            w.Feed(PointerType.Touch, ReportInput.Move, At412(w, 0.95, 0.35));
            w.Feed(PointerType.Touch, ReportInput.Up, At412(w, 0.95, 0.35));
            w.Feed(PointerType.Pen, ReportInput.Up, At412(w, 0.2, 0.9));
            Pump(() => true);
            Eq(before + 2, ink.Strokes(1).Count, "a touch while the pen is down draws nothing (palm)");
            True(ink.Strokes(1)[^1].Points.All(p => p.X < 0.5), "the pen's stroke has no palm points");

            // a smaller window: the ink stays on the page (D163): erase it where it is drawn now
            var stroke = ink.Strokes(1)[^1];
            var rectBefore = w.PageRect;
            w.Width = 1000;
            w.Height = 640;
            Pump(() => true);
            True(w.PageRect.Width < rectBefore.Width - 1, $"the page is smaller: {rectBefore} -> {w.PageRect}");
            True(ink.Strokes(1)[^1].Points.SequenceEqual(stroke.Points), "resizing does not change the stored ink");
            MouseClick(w, Named<Control>(w, ReportWindow.Names.Eraser));
            var mid = stroke.Points[stroke.Points.Count / 2];
            Drag412(w, (mid.X, mid.Y));
            Eq(before + 1, ink.Strokes(1).Count, "the stroke is erased where it is drawn after the resize");
            MouseClick(w, Named<Control>(w, ReportWindow.Names.Eraser));
            w.Width = t.Width;
            w.Height = t.Height;
            Pump(() => true);

            // the timer
            t.Clock = TimeSpan.FromSeconds(75.4);
            Pump(() => Named<TextBlock>(w, ReportWindow.Names.Timer).Text == "01:15", 5);
            Eq("01:15", vm.TimerText, "the timer");

            // the strip folds
            MouseClick(w, Named<Control>(w, ReportWindow.Names.StripToggle));
            True(!Named<Control>(w, ReportWindow.Names.Strip).IsEffectivelyVisible || Named<Control>(w, ReportWindow.Names.Strip).Bounds.Width < 1, "the strip folds");
            MouseClick(w, Named<Control>(w, ReportWindow.Names.StripToggle));
            Eq(ReportWindow.Names.StripWidth, Named<Control>(w, ReportWindow.Names.Strip).Bounds.Width, "the strip opens again");

            // light shell theme: the window keeps a readable dark presentation; dark shell theme too
            t.Vm.Prefs.Theme = ShellSettings.ThemeDark;
            Pump(() => true);
            Readable(w, false, "report window (shell dark)");
            DarkChrome412(w, "report window (shell dark)");
            NoSymbolIcons(w, "report window (shell dark)");
            t.Vm.Prefs.Theme = ShellSettings.ThemeLight;
            Pump(() => true);

            // 1024 px: nothing leaves the window
            w.Width = 1024;
            w.Height = 700;
            Pump(() => true);
            foreach (string name in ReportWindow.Names.Tools.Concat(new[] { ReportWindow.Names.PageText, ReportWindow.Names.ToolText, ReportWindow.Names.Notice, ReportWindow.Names.Timer, ReportWindow.Names.StripToggle }))
            {
                var c = Named<Control>(w, name);
                var box = BoxIn(c, w);
                True(c.IsEffectivelyVisible && box.X >= -1 && box.Right <= w.Bounds.Width + 1 && box.Bottom <= w.Bounds.Height + 1, $"{name} inside the window at 1024 px ({box})");
            }
            True(w.PageRect.Width > 100, "the page is still drawn at 1024 px");

            // Escape closes and clears; nothing was written
            Escape412(w);
            Closed412(t, ink, "Escape");
            True(!w.IsVisible, "the window is closed");
            Eq(pdfSha, Sha(pdf), "source PDF unchanged");
            Eq(filesBefore, Files412(t.ShellDir, t.NotesDir, src), "no file written in the shell, notes or source folders");

            // from collection, then 關閉
            t.Collection = SourceList.ExpandSources([pdf], t.Engine.Get()!);
            t.Vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            t.Vm.Navigate(ShellViewModel.ReportKey);
            Pump(() => true);
            Same412(page, t.View.CurrentPage, "the same report page when coming back");
            True(vm.CanOpenFromCollection && Named<Control>(page, ReportPage.Names.FromCollection).IsEffectivelyEnabled, "from collection on when ① has pages");
            MouseClick(t.Window, Named<Control>(page, ReportPage.Names.FromCollection));
            w = Presenting412(t);
            Eq(3, vm.Slides.Count, "① 's pages presented");
            ink = vm.Ink;
            Drag412(w, (0.2, 0.2), (0.4, 0.4));
            Eq(1, ink.Count, "ink drawn");
            MouseClick(w, Named<Control>(w, ReportWindow.Names.Close));
            Closed412(t, ink, "關閉");

            // a picture, then the window's own close
            string png = Png412(src, "slide.png");
            t.Pick = [png];
            MouseClick(t.Window, Named<Control>(page, ReportPage.Names.Open));
            w = Presenting412(t);
            Eq(1, vm.Slides.Count, "a picture is one page");
            True(Math.Abs(w.PageRect.Width / w.PageRect.Height - 1.5) < 0.03, "the picture's aspect: " + w.PageRect);
            ink = vm.Ink;
            Drag412(w, (0.2, 0.2), (0.4, 0.4));
            w.Close();
            Closed412(t, ink, "the window's own close");

            // a password PDF is refused with the reason
            string locked = Path.Combine(src, "locked.pdf");
            File.Copy(pdf, locked);
            t.Pick = [locked];
            MouseClick(t.Window, Named<Control>(page, ReportPage.Names.Open));
            Pump(() => !vm.Busy && vm.Status.Length > 0, 30);
            True(!vm.Presenting && page.Window is null, "the password PDF is not presented");
            Eq(string.Format(System.Globalization.CultureInfo.InvariantCulture, t.Vm.T("report.gate.password"), "locked.pdf"), vm.Status, "the reason");
            Eq(vm.Status, Named<TextBlock>(page, ReportPage.Names.Status).Text, "the reason is shown");
            t.Pick = [pdf, locked];
            MouseClick(t.Window, Named<Control>(page, ReportPage.Names.Open));
            Pump(() => !vm.Busy, 30);
            True(!vm.Presenting, "one password PDF stops the whole open");
            t.Pick = [];
            MouseClick(t.Window, Named<Control>(page, ReportPage.Names.Open));
            Pump(() => !vm.Busy, 5);
            True(!vm.Presenting, "a cancelled picker opens nothing");
        }
        finally
        {
            t.Page.Window?.Close();
            Close(t.Window, t.Vm);
        }

        // English: no Chinese left
        var e = OpenReport412("rp105en", ShellText.En);
        try
        {
            string src = NewDir("rp105-en");
            string pdf = BlankPdf412(e.Engine, src, "talk.pdf", 3);
            var leftovers = new List<string>();
            NoChinese(e.Page, "report page (en)", leftovers);
            e.Pick = [pdf];
            MouseClick(e.Window, Named<Control>(e.Page, ReportPage.Names.Open));
            var w = Presenting412(e);
            Eq("Page 1 / 3", e.Page.ViewModel.PageText, "English page line");
            Eq("Pen, thin", e.Page.ViewModel.ToolText, "English tool line");
            Eq(e.Vm.T("report.window.title"), w.Title, "English window title");
            NoChinese(w, "report window (en)", leftovers);
            foreach (string name in ReportWindow.Names.Tools)
                True(!ChineseLeft(AutomationProperties.GetName(Named<Control>(w, name)) ?? "") && !ChineseLeft(ToolTip.GetTip(Named<Control>(w, name)) as string ?? ""),
                    name + ": English name and tooltip");
            MouseClick(w, Named<Control>(w, ReportWindow.Names.Laser));
            Eq("Laser pointer (leaves no ink)", e.Page.ViewModel.ToolText, "English laser line");
            NoChinese(w, "report window laser (en)", leftovers);
            True(leftovers.Count == 0, "English: no Chinese left (" + string.Join(" | ", leftovers.Take(12)) + ")");
        }
        finally
        {
            e.Page.Window?.Close();
            Close(e.Window, e.Vm);
        }
    }

    /// <summary>T106: speed with a 120-page PDF. The open click returns in under 0.1 s; flipping through 40 pages with
    /// the keys (each press returns in under 0.1 s), jumping to the end and back, drawing, and the thumbnails being
    /// filled in all keep the longest UI slice under 0.1 s; every page is eventually drawn.</summary>
    private static void T106ReportSpeed()
    {
        double outer = _maxUiSlice;
        var t = OpenReport412("rp106");
        var page = t.Page;
        var vm = page.ViewModel;
        try
        {
            string src = NewDir("rp106-src");
            string pdf = BlankPdf412(t.Engine, src, "long.pdf", 120);
            string warm = BlankPdf412(t.Engine, src, "warm.pdf", 2);
            // warm-up (first-time JIT and templates), then the measured one
            t.Pick = [warm];
            MouseClick(t.Window, Named<Control>(page, ReportPage.Names.Open));
            var w = Presenting412(t);
            Drag412(w, (0.2, 0.2), (0.3, 0.3));
            Key412(w, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            Escape412(w);
            Pump(() => page.Window is null, 10);

            _maxUiSlice = 0;
            var clicks = new List<(string What, double Seconds)>();
            t.Pick = [pdf];
            var sw = Stopwatch.StartNew();
            MouseClick(t.Window, Named<Control>(page, ReportPage.Names.Open));
            clicks.Add(("open 120 pages", sw.Elapsed.TotalSeconds));
            w = Presenting412(t, 120);
            Eq(120, vm.Slides.Count, "120 pages");
            Measurements["t106_open_max_slice_s"] = Math.Round(_maxUiSlice, 3);
            for (int i = 0; i < 40; i++)
            {
                sw.Restart();
                w.KeyPress(Avalonia.Input.Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                w.KeyRelease(Avalonia.Input.Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                Dispatcher412();
                clicks.Add(($"Right {i + 1}", sw.Elapsed.TotalSeconds));
            }
            Pump(() => true);
            Eq(40, vm.Index, "40 pages on");
            var firstThumb = Named<Control>(w, ReportWindow.Names.ThumbPrefix + 0);
            firstThumb.BringIntoView();
            Pump(() => true);
            MouseClick(w, firstThumb);
            Eq(0, vm.Index, "back to the first page");
            vm.Jump(119);
            Pump(() => true);
            Eq("第 120／120 頁", vm.PageText, "the last page");
            Drag412(w, (0.1, 0.1), (0.5, 0.5), (0.9, 0.2));
            Eq(1, vm.Ink.Strokes(119).Count, "drawing on the last page");
            var sliceWatch = Stopwatch.StartNew();
            while (sliceWatch.Elapsed.TotalSeconds < 3) Pump(() => true);
            True(w.PageRect.Width > 100, "the last page is drawn");
            double slice = _maxUiSlice;
            Measurements["t106_max_slice_s"] = Math.Round(slice, 3);
            foreach (var (what, seconds) in clicks)
                True(seconds < 0.1, $"\"{what}\" returns in {seconds:0.000}s < 0.1 s");
            True(slice < 0.1, $"longest UI slice {slice:0.000}s < 0.1 s");
        }
        finally
        {
            _maxUiSlice = Math.Max(outer, _maxUiSlice);
            t.Page.Window?.Close();
            Close(t.Window, t.Vm);
        }
    }

    /// <summary>The presentation is dark: no light box outside the stage (the page and its ink) and the strip (the
    /// page thumbnails, which are white paper).</summary>
    private static void DarkChrome412(ReportWindow w, string what)
    {
        var stage = Named<Control>(w, ReportWindow.Names.Stage);
        var strip = Named<Control>(w, ReportWindow.Names.Strip);
        foreach (var v in w.GetVisualDescendants().OfType<Control>().Where(v => v.IsEffectivelyVisible && v.Bounds.Width > 0))
        {
            if (v.GetSelfAndVisualAncestors().Any(a => ReferenceEquals(a, stage) || ReferenceEquals(a, strip))) continue;
            if (SolidBackground(v) is { } c)
                True(LeafColors.Contrast(c, Avalonia.Media.Colors.Black) <= 13, $"{what}: no light box ({v.GetType().Name} {v.Name} {c})");
        }
        True(SolidBackground(w) is { } back && LeafColors.Contrast(back, Avalonia.Media.Colors.Black) <= 3, $"{what}: dark background ({SolidBackground(w)})");
    }

    /// <summary>Runs the dispatcher's pending jobs once (one UI slice, measured).</summary>
    private static void Dispatcher412()
    {
        var slice = Stopwatch.StartNew();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        _maxUiSlice = Math.Max(_maxUiSlice, slice.Elapsed.TotalSeconds);
    }
}
