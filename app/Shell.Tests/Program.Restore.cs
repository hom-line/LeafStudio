using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Restore;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.8a T18-T20 (S4_8A_RESTORE_SPEC 7.2): the ⑥ restore page in the real shell.</summary>
internal static partial class Program
{
    private static (Window Window, ShellViewModel Vm, ShellView View, RestorePage Page) OpenRestore(EngineHost? engine = null)
    {
        var notes = NotesEnv([], out _);
        if (engine is not null) notes = new NotesEnvironment
        {
            DataDirectory = notes.DataDirectory, Engine = engine, Recordings = notes.Recordings, LegacyRootsFile = null, DefaultRoot = notes.DefaultRoot,
        };
        var (window, vm, view) = Open(Services(notes, NewDir("shell")));
        vm.Navigate(ShellViewModel.RestoreKey);
        Pump(() => true);
        var page = view.CurrentPage as RestorePage ?? throw new InvalidOperationException("restore page not shown: " + view.CurrentPage?.Name);
        return (window, vm, view, page);
    }

    private static void Wait(Task t, double seconds = 120) => Pump(() => t.IsCompleted, seconds);

    private static string SyntheticPhoto(string dir, int seed, int width = 1600, int height = 1200, string name = "photo")
    {
        var scene = Synthetic.Make(seed, width, height);
        string path = Path.Combine(dir, $"{name}{seed}.png");
        using (var f = File.Create(path)) ImageIo.EncodePng(scene.Image, f);
        return path;
    }

    private static EngineHost RealEngine() =>
        new(Path.Combine(_repo, "engine", "bin", EngineLock.WorkerExe), Path.Combine(_repo, "engine", "engine.lock.json"), NewDir("engine-ws"));

    /// <summary>T18: ⑥ is shown; a synthetic photo goes through add → find documents → straighten → light → compare →
    /// export PNG and PDF (real engine). Output files exist, the PDF has one page per document, the photo is unchanged.</summary>
    private static void T18RestoreFlow()
    {
        string dir = NewDir("restore18"), outDir = NewDir("restore18-out");
        string photo = SyntheticPhoto(dir, 4);
        int truth = Synthetic.Make(4).Docs.Length;
        string before = Sha(photo);
        var engine = RealEngine();
        var (window, vm, _, page) = OpenRestore(engine);
        try
        {
            var r = page.ViewModel;
            True(page.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "RestoreAdd"), "upload button");
            Wait(r.AddImages([photo]));
            Eq(1, r.Sources.Count, "one source");
            Eq(truth, r.Sources[0].Docs.Count, "documents found");
            True(page.Editor.IsVisible, "boxes shown");
            Wait(r.Rectify());
            True(r.Sources[0].Docs.All(d => d.UpToDate), "every document straightened: " + r.Status);
            Eq(RestoreViewKind.Result, r.View, "result shown after straightening");
            True(page.GetVisualDescendants().OfType<Image>().Any(i => i.Name == "RestoreResult" && i.IsVisible && i.Source is not null), "result image visible");
            Wait(r.SetLight(LightMode.Enhance));
            True(r.SelectedDoc!.UpToDate && r.SelectedDoc.Light == LightMode.Enhance, "light mode re-done");
            r.SetView(RestoreViewKind.Compare);
            Pump(() => true);
            True(page.Compare.IsVisible, "before / after shown");

            Wait(r.Export(outDir, RestoreOutput.Png));
            Eq(truth, r.LastExport.Count, "one PNG per document");
            True(r.LastExport.All(File.Exists) && r.LastExport.All(f => Path.GetFileName(f).StartsWith("photo4_doc", StringComparison.Ordinal)), "PNG names " + string.Join(",", r.LastExport.Select(Path.GetFileName)));
            Wait(r.Export(outDir, RestoreOutput.PdfAll));
            Eq(1, r.LastExport.Count, "one PDF: " + r.Status);
            var facts = engine.Get()!.Inspect(r.LastExport[0]);
            Eq(truth, facts.Pages, "PDF pages");
            Wait(r.Export(outDir, RestoreOutput.Png));
            True(r.LastExport.All(f => f.Contains(" (2)", StringComparison.Ordinal)), "second export does not overwrite");
            Eq(before, Sha(photo), "photo unchanged (SHA-256)");
            True(!Directory.EnumerateFiles(outDir, "*.tmp").Any(), "no temporary files");
            Measurements["t18_documents"] = truth;
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>--restore-shots: the page after finding documents, after straightening, and before / after, on
    /// synthetic photo 4 (no user data).</summary>
    private static void RestoreShots(string dir, string? lang)
    {
        if (lang is not null) Environment.SetEnvironmentVariable(ShellText.EnvOverride, lang);
        string photo = SyntheticPhoto(NewDir("shots"), 4);
        var (window, vm, _, page) = OpenRestore();
        try
        {
            var r = page.ViewModel;
            void Shot(string name)
            {
                Pump(() => true);
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            Shot("restore-0-empty");
            Wait(r.AddImages([photo]));
            Shot("restore-1-boxes");
            Wait(r.Rectify());
            Shot("restore-2-result");
            r.SetView(RestoreViewKind.Compare);
            Shot("restore-3-compare");
        }
        finally
        {
            Close(window, vm);
            Environment.SetEnvironmentVariable(ShellText.EnvOverride, null);
        }
    }

    /// <summary>--restore-samples: synthetic photos (known answers, no user data) and a two-page PDF made of two of
    /// them through the real engine, for trying ⑥ without one's own photos.</summary>
    private static void RestoreSamples(string dir)
    {
        var made = new List<RgbaImage>();
        foreach (int seed in new[] { 1, 3, 4, 7, 10, 12 })
        {
            var scene = Synthetic.Make(seed);
            using (var f = File.Create(Path.Combine(dir, $"sample{seed:00}.png"))) ImageIo.EncodePng(scene.Image, f);
            Console.WriteLine($"sample{seed:00}.png: {scene.Docs.Length} document(s), {scene.Table}");
            if (made.Count < 2) made.Add(scene.Image);
        }
        using var engine = RealEngine();
        var (pdf, result) = RestoreExport.SavePdf(engine.Get() ?? throw new InvalidOperationException(engine.Problem), made, dir, "sample_scan");
        Console.WriteLine($"{Path.GetFileName(pdf)}: {result.Pages} pages");
    }

    private static Point InWindow(Control c, Point p, Window w) => c.TranslatePoint(p, w) ?? throw new InvalidOperationException("not in window");

    /// <summary>T19: dragging moves a corner; crossed corners prevent straightening; right-click asks to delete the box.</summary>
    private static void T19Corners()
    {
        string dir = NewDir("restore19");
        string photo = SyntheticPhoto(dir, 1);
        var (window, vm, _, page) = OpenRestore();
        try
        {
            var r = page.ViewModel;
            Wait(r.AddImages([photo]));
            var doc = r.SelectedDoc ?? throw new InvalidOperationException("no document");
            int count = r.Sources[0].Docs.Count;
            var ed = page.Editor;
            var startImg = doc.Corners.TopLeft;
            var a = InWindow(ed, ed.ToView(startImg), window);
            var b = a + new Point(30, 20);
            window.MouseMove(a, RawInputModifiers.None);
            window.MouseDown(a, MouseButton.Left, RawInputModifiers.None);
            for (int i = 1; i <= 5; i++) window.MouseMove(a + (b - a) * (i / 5.0), RawInputModifiers.LeftMouseButton);
            window.MouseUp(b, MouseButton.Left, RawInputModifiers.None);
            Pump(() => true);
            var moved = doc.Corners.TopLeft;
            var want = ed.ToImage(ed.ToView(startImg) + new Point(30, 20));
            True(Pt.Distance(moved, want) < 3, $"corner dragged to {moved.X:0},{moved.Y:0}, want {want.X:0},{want.Y:0}");

            // Top-left dragged past the bottom-right corner: the box crosses itself and is refused.
            var c = doc.Corners;
            r.MoveCorner(doc, 0, c.BottomRight + new Pt(40, 40));
            True(!doc.Corners.IsConvex, "box crosses itself");
            Wait(r.Rectify());
            True(!doc.UpToDate, "crossed box not straightened");
            True(r.Status.Contains(ShellText.Get(vm.Language, "restore.status.crossed"), StringComparison.Ordinal), "status says the corners cross: " + r.Status);

            // Right-click inside the box opens the same confirmation as the Delete button.
            r.MoveCorner(doc, 0, c.TopLeft);
            Pump(() => true);
            var centre = new Pt(doc.Corners.Corners.Average(p => p.X), doc.Corners.Corners.Average(p => p.Y));
            var pc = InWindow(ed, ed.ToView(centre), window);
            window.MouseDown(pc, MouseButton.Right, RawInputModifiers.None);
            window.MouseUp(pc, MouseButton.Right, RawInputModifiers.None);
            Pump(() => page.ActiveConfirmation is not null, 5);
            Eq(count, r.Sources[0].Docs.Count, "right-click leaves the box until confirmed");
            var dialog = page.ActiveConfirmation!;
            MouseClick(dialog, Named<Button>(dialog, RestorePage.Names.Confirm));
            Pump(() => page.ActiveConfirmation is null, 5);
            Eq(count - 1, r.Sources[0].Docs.Count, "confirmed right-click removed the box");
            r.AddBox();
            Eq(count, r.Sources[0].Docs.Count, "add box");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T20: a 12 MP photo is read, searched and straightened without a UI-thread slice of 0.5 s or more; an
    /// operation can be cancelled.</summary>
    private static void T20Responsive()
    {
        string dir = NewDir("restore20");
        string photo = SyntheticPhoto(dir, 2, 4000, 3000, "big");
        var (window, vm, _, page) = OpenRestore();
        try
        {
            var r = page.ViewModel;
            double old = _maxUiSlice;
            _maxUiSlice = 0;
            var sw = Stopwatch.StartNew();
            Wait(r.AddImages([photo]));
            double load = sw.Elapsed.TotalSeconds;
            True(r.Sources.Count == 1 && r.Sources[0].Docs.Count > 0, "12 MP photo loaded: " + r.Status);
            sw.Restart();
            Wait(r.Rectify());
            double rect = sw.Elapsed.TotalSeconds;
            double slice = _maxUiSlice;
            _maxUiSlice = Math.Max(old, slice);
            Measurements["t20_load_detect_12mp_s"] = Math.Round(load, 3);
            Measurements["t20_rectify_s"] = Math.Round(rect, 3);
            Measurements["t20_max_ui_slice_s"] = Math.Round(slice, 3);
            True(slice < 0.5, $"longest UI slice {slice:0.000}s (< 0.5 s)");

            var doc = r.Sources[0].Docs[0];
            r.MoveCorner(doc, 1, doc.Corners.TopRight + new Pt(-5, 3));
            var t = r.Rectify();
            r.Cancel();
            Wait(t);
            Eq(ShellText.Get(vm.Language, "restore.status.cancelled"), r.Status, "cancelled");
            True(!doc.UpToDate, "cancelled document left as it was");
            True(!r.Busy, "not busy after cancelling");
        }
        finally { Close(window, vm); }
    }
}
