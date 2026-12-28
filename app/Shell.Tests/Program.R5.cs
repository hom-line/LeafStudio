using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;
using SkiaSharp;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.10 R5 (spec `_handoff/S4_10_R5_NOTES_SPEC_zh_TW.md`, D135-D142): the Leaf design language moved into its
/// own project for the notes centre, the notes view icon and the graph scope icon. Written by Claude before the notes
/// screens; the implementing branches do not change these.</summary>
internal static partial class Program
{
    /// <summary>Every view icon state: cards / list, sorted by date / title.</summary>
    private static readonly (NotesLayout Layout, NotesOrder Order)[] R5Views =
        [(NotesLayout.Cards, NotesOrder.Modified), (NotesLayout.Cards, NotesOrder.Title), (NotesLayout.List, NotesOrder.Modified), (NotesLayout.List, NotesOrder.Title)];

    /// <summary>Graph icon states: the three scopes, then each filter on its own.</summary>
    private static readonly (GraphScope Scope, bool Recording, bool Orphans)[] R5Graphs =
        [(GraphScope.All, false, false), (GraphScope.Near1, false, false), (GraphScope.Near2, false, false), (GraphScope.All, true, false), (GraphScope.All, false, true)];

    private static readonly string[] R5Glyphs =
        ["search", "mic", "link", "back", "import-pdf", "graph", "board", "add-text", "add-note", "add-page", "group", "connect", "align", "rescan"];

    /// <summary>The generic Leaf parts that live in Leaf.Design (spec 1).</summary>
    private static readonly Type[] R5LeafTypes =
    [
        typeof(LeafColors), typeof(LeafGlyphs), typeof(LeafButton), typeof(LeafPill), typeof(LeafCard), typeof(LeafPanel), typeof(LeafSegments),
        typeof(ActionRail), typeof(StateIcon), typeof(LeafVein), typeof(UiPrefs), typeof(ViewStateIcon), typeof(GraphScopeIcon),
    ];

    private static SKBitmap RenderViewIcon((NotesLayout Layout, NotesOrder Order) v, int size, IReadOnlyDictionary<string, Color> colours)
    {
        var icon = new ViewStateIcon { Width = size, Height = size, Foreground = new SolidColorBrush(colours["Text"]), Accent = new SolidColorBrush(colours["Accent"]) };
        icon.SetState(v.Layout, v.Order, animate: false);
        return RenderStateIcon(icon, size, colours["Bar"]);
    }

    private static SKBitmap RenderGraphIcon((GraphScope Scope, bool Recording, bool Orphans) g, int size, IReadOnlyDictionary<string, Color> colours)
    {
        var icon = new GraphScopeIcon { Width = size, Height = size, Foreground = new SolidColorBrush(colours["Text"]), Accent = new SolidColorBrush(colours["Accent"]) };
        icon.SetState(g.Scope, g.Recording, g.Orphans, animate: false);
        return RenderStateIcon(icon, size, colours["Bar"]);
    }

    /// <summary>T86: the generic Leaf parts come from DuplexScanPDF.Leaf.Design; the shell keeps no copy of them; the notes
    /// centre uses Leaf.Design and not the shell (no circular reference); the new glyphs exist with zh / en names.</summary>
    private static void T86LeafDesignProject()
    {
        var design = typeof(LeafColors).Assembly;
        Eq("DuplexScanPDF.Leaf.Design", design.GetName().Name, "Leaf colours live in Leaf.Design");
        foreach (var t in R5LeafTypes)
            Eq(design, t.Assembly, t.Name + " in Leaf.Design");
        foreach (string name in new[] { "Leaf", "FrameTicker" })
            True(design.GetType("DuplexScanPDF.Shell.UI.Design." + name) is not null, name + " in Leaf.Design");

        var shell = typeof(DuplexScanPDF.Shell.UI.ShellView).Assembly;
        var moved = R5LeafTypes.Select(t => t.FullName).Append("DuplexScanPDF.Shell.UI.Design.Leaf").Append("DuplexScanPDF.Shell.UI.Design.FrameTicker").ToHashSet();
        var copies = shell.GetTypes().Where(t => moved.Contains(t.FullName)).Select(t => t.FullName).ToList();
        True(copies.Count == 0, "no copy left in the shell: " + string.Join(", ", copies));
        True(shell.GetReferencedAssemblies().Any(a => a.Name == "DuplexScanPDF.Leaf.Design"), "the shell uses Leaf.Design");

        var notes = typeof(DuplexScanPDF.Notes.UI.NotesModule).Assembly;
        var refs = notes.GetReferencedAssemblies().Select(a => a.Name).ToHashSet();
        True(refs.Contains("DuplexScanPDF.Leaf.Design"), "the notes centre uses Leaf.Design");
        True(!refs.Contains("DuplexScanPDF.Shell.UI"), "the notes centre does not use the shell");
        True(!design.GetReferencedAssemblies().Any(a => a.Name is "DuplexScanPDF.Shell.UI" or "DuplexScanPDF.Notes.UI"), "Leaf.Design uses neither");

        foreach (string id in R5Glyphs)
        {
            var g = LeafGlyphs.Get(id);
            True(g.Zh.Length > 0 && g.En.Length > 0 && LeafGlyphs.Geometry(id) is not null, "glyph " + id);
        }
    }

    /// <summary>Draws every state in light and dark: each draws something and differs from every other state.</summary>
    private static int DistinctStates(int count, Func<int, IReadOnlyDictionary<string, Color>, SKBitmap> render, Func<int, string> label, string what)
    {
        int fewest = int.MaxValue;
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var colours = LeafColors.For(theme);
            var blank = new Dictionary<string, Color>(colours) { ["Text"] = colours["Bar"], ["Accent"] = colours["Bar"] };
            var shots = Enumerable.Range(0, count).Select(i => render(i, colours)).ToList();
            try
            {
                for (int i = 0; i < count; i++)
                {
                    using var empty = render(i, blank);
                    int ink = DifferentPixels(shots[i], empty);
                    True(ink >= 60, $"{what} {theme} {label(i)} draws something ({ink} px)");
                    for (int j = i + 1; j < count; j++)
                    {
                        int d = DifferentPixels(shots[i], shots[j]);
                        fewest = Math.Min(fewest, d);
                        True(d >= 20, $"{what} {theme} {label(i)} and {label(j)} look different ({d} px)");
                    }
                }
            }
            finally { foreach (var s in shots) s.Dispose(); }
        }
        return fewest;
    }

    /// <summary>One change animates once for 0.2 s with in-between frames, no timer runs afterwards, animations off
    /// jumps; returns the change time.</summary>
    private static double AnimatesOnce(StateIcon live, UiPrefs prefs, Action change, Action changeAgain, string what)
    {
        double before = _maxUiSlice;
        _maxUiSlice = 0;
        var window = new Window { Width = 300, Height = 200, Content = new Border { Child = live } };
        window.Show();
        Pump(() => true);
        try
        {
            var sw = Stopwatch.StartNew();
            change();
            True(live.TimerRunning, what + ": a change animates");
            Eq(0.2, live.Duration, what + ": 0.2 s");
            Pump(() => !live.TimerRunning, 5);
            double s = sw.Elapsed.TotalSeconds;
            True(s <= 0.6 + 0.15 && live.InBetweenFrames > 0 && live.Progress == 1, $"{what}: stopped in {s:0.000}s with in-between frames");
            var idle = Stopwatch.StartNew();
            Pump(() => idle.Elapsed.TotalSeconds > 0.5);
            True(!live.TimerRunning, what + ": no timer while still");
            prefs.Animations = ShellSettings.AnimationsOff;
            changeAgain();
            True(!live.TimerRunning && live.InBetweenFrames == 0, what + ": animations off jump");
            True(_maxUiSlice < 0.1, $"{what}: longest UI slice {_maxUiSlice:0.000}s < 0.1 s");
            return s;
        }
        finally
        {
            window.Close();
            _maxUiSlice = Math.Max(before, _maxUiSlice);
        }
    }

    /// <summary>T87: the notes view icon - 4 states all different, in light and dark; accessible name and tooltip in zh
    /// and en; 0.2 s change; no timer while still; animations off jump.</summary>
    private static void T87ViewIcon()
    {
        Measurements["t87_fewest_different_px"] = DistinctStates(R5Views.Length, (i, c) => RenderViewIcon(R5Views[i], 48, c), i => R5Views[i].ToString(), "view");
        var icon = new ViewStateIcon();
        foreach (var (layout, order) in R5Views)
        {
            icon.SetState(layout, order, animate: false);
            foreach (bool english in new[] { false, true })
            {
                icon.English = english;
                string lang = english ? ShellText.En : ShellText.Zh;
                string name = AutomationProperties.GetName(icon) ?? "";
                True(name.Contains(ShellText.Get(lang, layout == NotesLayout.List ? "viewicon.list" : "viewicon.cards"), StringComparison.Ordinal)
                     && name.Contains(ShellText.Get(lang, order == NotesOrder.Title ? "viewicon.sort.title" : "viewicon.sort.modified"), StringComparison.Ordinal),
                    $"accessible name {layout}/{order}/{lang}: {name}");
                Eq(name, ToolTip.GetTip(icon) as string, "tooltip = accessible name");
            }
            icon.English = false;
        }
        var prefs = TestPrefs(ShellSettings.AnimationsOn);
        var live = new ViewStateIcon { Width = 48, Height = 48, AnimationsEnabled = () => prefs.AnimationsEnabled };
        Measurements["t87_change_s"] = Math.Round(AnimatesOnce(live, prefs,
            () => live.SetState(NotesLayout.List, NotesOrder.Title), () => live.SetState(NotesLayout.Cards, NotesOrder.Title), "view icon"), 3);
        Eq(NotesLayout.Cards, live.Layout, "the jump took effect");
    }

    /// <summary>T88: the graph scope icon - the three scopes and the two filters all different, in light and dark;
    /// accessible name and tooltip in zh and en; 0.2 s change; no timer while still; animations off jump.</summary>
    private static void T88GraphIcon()
    {
        Measurements["t88_fewest_different_px"] = DistinctStates(R5Graphs.Length, (i, c) => RenderGraphIcon(R5Graphs[i], 48, c), i => R5Graphs[i].ToString(), "graph");
        var icon = new GraphScopeIcon();
        foreach (var (scope, recording, orphans) in R5Graphs)
        {
            icon.SetState(scope, recording, orphans, animate: false);
            foreach (bool english in new[] { false, true })
            {
                icon.English = english;
                string lang = english ? ShellText.En : ShellText.Zh;
                string name = AutomationProperties.GetName(icon) ?? "";
                True(name.Contains(ShellText.Get(lang, "graphicon." + GraphScopeIcon.Key(scope)), StringComparison.Ordinal)
                     && name.Contains(ShellText.Get(lang, "graphicon.recording"), StringComparison.Ordinal) == recording
                     && name.Contains(ShellText.Get(lang, "graphicon.orphans"), StringComparison.Ordinal) == orphans,
                    $"accessible name {scope}/{recording}/{orphans}/{lang}: {name}");
                Eq(name, ToolTip.GetTip(icon) as string, "tooltip = accessible name");
            }
            icon.English = false;
        }
        var prefs = TestPrefs(ShellSettings.AnimationsOn);
        var live = new GraphScopeIcon { Width = 48, Height = 48, AnimationsEnabled = () => prefs.AnimationsEnabled };
        Measurements["t88_change_s"] = Math.Round(AnimatesOnce(live, prefs,
            () => live.SetState(GraphScope.Near2, false, false), () => live.SetState(GraphScope.Near1, true, false), "graph icon"), 3);
        Eq(GraphScope.Near1, live.Scope, "the jump took effect");
    }
}
