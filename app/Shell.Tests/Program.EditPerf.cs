using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Edit;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.3a --edit-perf and --edit-shots (S4_3A_EDIT_SPEC 6.3 and the acceptance kit).</summary>
internal static partial class Program
{
    /// <summary>--edit-perf &lt;folder made by tools/s43_perf_tk.py&gt;: five runs in a fresh shell each, medians in
    /// &lt;folder&gt;/edit_perf.json. (1) every pointer move of a pen stroke on a page with 200 objects, from the move to
    /// the rendered frame; (2) turning a picture page and a PDF page until the canvas shows it; (3) exporting the
    /// folder's 50 pages with the objects of objects.json, compared with tk_perf.json.</summary>
    private static void EditPerf(string dir)
    {
        string src = Path.Combine(dir, "src");
        var tk = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "tk_perf.json"))).RootElement.GetProperty("median").GetDouble();
        var spec = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "objects.json"), System.Text.Encoding.UTF8)).RootElement;
        string turnSrc = NewDir("eperf-turn");
        var engine = RealEngine();
        CollectionSources(turnSrc, engine, pictures: 1, pdf: true, width: 1240, height: 1754, jpeg: true);
        var runs = new List<Dictionary<string, double>>();
        try
        {
            for (int run = 0; run < 5; run++)
            {
                var m = new Dictionary<string, double>();
                // (1) and (2): one picture page and one PDF page
                var (window, vm, _, page) = OpenEdit(engine, NewDir("eperf-shell"));
                try
                {
                    var e = page.ViewModel;
                    var canvas = page.Canvas;
                    Wait(e.Shared.SetOrder(CollectionOrder.Direct));
                    Wait(e.Shared.SetFolder(turnSrc));
                    var picture = e.Document.Pages.First(p => p.Kind == "image");
                    var pdf = e.Document.Pages.First(p => p.Kind == "pdf");
                    var rnd = new Random(63 + run);
                    e.Document.AddObjects(Enumerable.Range(0, 200).Select(k => new PageObject(Guid.NewGuid().ToString("N"), picture.Uid, "ink",
                        X: rnd.NextDouble(), Y: rnd.NextDouble(), W: 0.2, H: 0.05, Brush: "pen", Stroke: "#000000", StrokeWidth: 3,
                        Points: Enumerable.Range(0, 18).Select(i => new ObjectPoint(i / 17.0, rnd.NextDouble(), 0.6 + rnd.NextDouble() * 0.5, i * 16)).ToArray())).ToList());
                    e.SelectPages([picture.Uid]);
                    Pump(() => canvas.PageShown && canvas.Page?.Uid == picture.Uid, 30);
                    var settle = Stopwatch.StartNew();
                    Pump(() => settle.Elapsed.TotalSeconds > 1.5, 5);     // the objects' caches are made in the background

                    e.SetTool("pen");
                    Pump(() => canvas.Brush is not null);
                    var points = Along(canvas, 0.1, 0.2, 0.9, 0.8, 60);
                    var moves = new List<double>();
                    var a = InWindow(canvas, points[0], window);
                    window.MouseMove(a);
                    window.MouseDown(a, MouseButton.Left);
                    Pump(() => true);
                    foreach (var p in points.Skip(1))
                    {
                        var sw0 = Stopwatch.StartNew();
                        window.MouseMove(InWindow(canvas, p, window), RawInputModifiers.LeftMouseButton);
                        Dispatcher.UIThread.RunJobs();
                        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                        Dispatcher.UIThread.RunJobs();
                        moves.Add(sw0.Elapsed.TotalMilliseconds);
                        Thread.Sleep(8);
                    }
                    window.MouseUp(InWindow(canvas, points[^1], window), MouseButton.Left);
                    Pump(() => true);
                    if (e.Document.Objects.Count != 201) throw new InvalidOperationException("the perf stroke was not added");
                    moves.Sort();
                    m["move_median_ms"] = moves[moves.Count / 2];
                    m["move_p95_ms"] = moves[(int)Math.Ceiling(moves.Count * 0.95) - 1];
                    m["move_max_ms"] = moves[^1];
                    e.SetTool("select");
                    Pump(() => canvas.Brush is null);

                    var sw = Stopwatch.StartNew();
                    e.SelectPages([picture.Uid]);
                    e.TurnPages(90);
                    Pump(() => canvas.Page?.Uid == picture.Uid && canvas.Page.PageRotation == 90 && canvas.PageShown, 20);
                    m["turn_picture_s"] = sw.Elapsed.TotalSeconds;

                    e.SelectPages([pdf.Uid]);
                    Pump(() => canvas.PageShown && canvas.Page?.Uid == pdf.Uid, 20);
                    sw.Restart();
                    e.TurnPages(90);
                    Pump(() => canvas.Page?.Uid == pdf.Uid && canvas.Page.PageRotation == 90 && canvas.PageShown, 20);
                    m["turn_pdf_s"] = sw.Elapsed.TotalSeconds;
                }
                finally { Close(window, vm); }

                // (3) export
                (window, vm, _, page) = OpenEdit(engine, NewDir("eperf-shell"));
                try
                {
                    var e = page.ViewModel;
                    Wait(e.Shared.SetOrder(CollectionOrder.Direct));
                    Wait(e.Shared.SetFolder(src));
                    if (e.Document.Pages.Count != 50) throw new InvalidOperationException("expected 50 pages, got " + e.Document.Pages.Count);
                    e.Document.AddObjects(spec.EnumerateArray().Select(x => FromTk(x, e.Document.Pages[x.GetProperty("page").GetInt32()].Uid)).ToList());
                    string outDir = NewDir("eperf-out");
                    e.Shared.SetOutput(outDir, "perf");
                    var sw = Stopwatch.StartNew();
                    Wait(e.Shared.Export());
                    m["export_s"] = sw.Elapsed.TotalSeconds;
                    if (e.Shared.LastExport is null) throw new InvalidOperationException("export failed: " + e.Shared.Status);
                }
                finally { Close(window, vm); }
                runs.Add(m);
                Console.WriteLine($"run {run + 1}: " + string.Join(", ", m.Select(kv => $"{kv.Key}={kv.Value:0.000}")));
            }
        }
        finally { engine.Dispose(); }
        var medians = runs[0].Keys.ToDictionary(k => k, k =>
        {
            var v = runs.Select(x => x[k]).OrderBy(x => x).ToList();
            return Math.Round(v[v.Count / 2], 3);
        });
        medians["tk_export_s"] = Math.Round(tk, 3);
        medians["export_ratio"] = Math.Round(medians["export_s"] / tk, 3);
        Console.WriteLine("medians: " + string.Join(", ", medians.Select(kv => $"{kv.Key}={kv.Value:0.000}")));
        File.WriteAllText(Path.Combine(dir, "edit_perf.json"), JsonSerializer.Serialize(new { runs, medians },
            new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>An object of objects.json (Tk field names) as a page object.</summary>
    private static PageObject FromTk(JsonElement x, string pageUid)
    {
        var o = x.GetProperty("object");
        double D(string k, double d) => o.TryGetProperty(k, out var v) ? v.GetDouble() : d;
        string id = Guid.NewGuid().ToString("N");
        if (o.GetProperty("kind").GetString() == "text")
            return new PageObject(id, pageUid, "text", X: D("x", .5), Y: D("y", .5), W: D("w", .3), H: D("h", .05),
                Text: o.GetProperty("text").GetString()!, FontSize: (int)D("font_size", 20));
        var pts = o.GetProperty("points").EnumerateArray().Select(p =>
            new ObjectPoint(p[0].GetDouble(), p[1].GetDouble(), p[2].GetDouble(), p[3].GetInt64())).ToArray();
        return new PageObject(id, pageUid, "ink", X: D("x", .5), Y: D("y", .5), W: D("w", .2), H: D("h", .05),
            Brush: o.GetProperty("brush").GetString()!, Stroke: o.GetProperty("stroke").GetString()!, StrokeWidth: D("stroke_width", 3),
            Opacity: (int)D("opacity", 100), Points: pts);
    }
    /// <summary>--edit-shots: screenshots of ③ on synthetic pictures (for Claude's review and the acceptance kit).</summary>
    private static void EditShots(string dir, string? lang)
    {
        if (lang is not null) Environment.SetEnvironmentVariable(ShellText.EnvOverride, lang);
        string src = NewDir("eshots-src"), outDir = NewDir("eshots-out");
        var engine = RealEngine();
        CollectionSources(src, engine, pictures: 5, pdf: true);
        NoisePng(src);
        var (window, vm, _, page) = OpenEdit(engine, NewDir("eshots-shell"));
        try
        {
            var e = page.ViewModel;
            var canvas = page.Canvas;
            void Shot(string name)
            {
                Pump(() => true);
                var until = Stopwatch.StartNew();
                Pump(() => until.Elapsed.TotalSeconds > 1.5, 5);          // pictures are made in the background
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            Shot("edit-0-empty");
            Wait(e.Shared.SetOrder(CollectionOrder.Direct));
            Wait(e.Shared.SetFolder(src));
            e.SelectPages([e.Document.Pages[1].Uid]);
            Pump(() => canvas.PageShown, 20);
            Shot("edit-1-loaded");
            e.SelectPages([e.Document.Pages[1].Uid, e.Document.Pages[2].Uid]);
            e.TurnPages(90);
            e.SelectPages([e.Document.Pages[1].Uid]);
            Pump(() => canvas.PageShown, 20);
            Shot("edit-2-turned");

            e.SetTool("pen");
            e.SetBrushColor("#e53935");
            e.SetBrushWidth(6);
            Pump(() => canvas.Brush is not null);
            Stroke(window, canvas, Along(canvas, 0.2, 0.3, 0.8, 0.35));
            e.SetTool("highlighter");
            Pump(() => canvas.Brush?.Kind == "highlighter");
            Stroke(window, canvas, Along(canvas, 0.2, 0.5, 0.8, 0.5));
            e.SetTool("pencil");
            Pump(() => canvas.Brush?.Kind == "pencil");
            Stroke(window, canvas, Along(canvas, 0.2, 0.7, 0.8, 0.62));
            Shot("edit-3-brushes");

            e.SetTool("select");
            page.OpenTextDialog(null);
            var d = page.TextDialog ?? throw new InvalidOperationException("the text dialog did not open");
            d.SetText("修正後的金額 Checked");
            d.SetCover(true);
            Shot("edit-4-text-dialog");
            d.Apply();
            Pump(() => page.TextDialog is null);
            Shot("edit-5-text");

            var noise = e.Document.Pages.Last(p => p.Kind == "image");
            e.SelectPages([noise.Uid]);
            Pump(() => canvas.PageShown && canvas.Page?.Uid == noise.Uid, 20);
            e.SetTool("mosaic");
            e.SetBrushWidth(24);
            Pump(() => canvas.Brush?.Kind == "mosaic");
            Stroke(window, canvas, Along(canvas, 0.2, 0.5, 0.8, 0.5));
            Shot("edit-6-mosaic-notice");

            e.SetTool("select");
            e.Shared.SetOutput(outDir, "edited");
            Wait(e.Shared.Export());
            Shot("edit-7-exported");
        }
        finally
        {
            Close(window, vm);
            engine.Dispose();
            Environment.SetEnvironmentVariable(ShellText.EnvOverride, null);
        }
    }
}
