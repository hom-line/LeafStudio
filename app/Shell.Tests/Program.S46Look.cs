using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Ink;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.Views;
using SkiaSharp;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.6a T133 (D203 A): the same strokes drawn by Leaf's canvas and by WPF's InkCanvas with test_notes' own
/// stroke code (tools/s46_wpf_reference). Each stroke is measured in its own box: how much of the ink covers the same
/// pixels (IoU), how dark it is in total (ink ratio), and the colour where both have ink.</summary>
internal static partial class Program
{
    private sealed record Look46(string Name, InkElement Ink, (double X, double Y, double W, double H) Box);

    private static List<Look46> LookStrokes46()
    {
        var styles = new (string Style, string Color, double Width, double Opacity)[]
        {
            ("ballpoint", "#1976D2", 2.8, 1), ("fountain", "#202124", 3.4, 1), ("highlighter", "#FBC02D", 14, 128 / 255.0), ("pencil", "#607D8B", 1.8, 179 / 255.0),
        };
        var list = new List<Look46>();
        int slot = 0;
        foreach (var s in styles)
        {
            foreach (string variant in new[] { "even", "pressure", "wide", "zigzag", "vee" })
            {
                double x0 = slot % 2 == 0 ? 50 : 430, y0 = 70 + 90 * (slot / 2);
                slot++;
                double width = variant == "wide" ? 10 : s.Width;
                var samples = Enumerable.Range(0, 61).Select(k =>
                {
                    double t = k / 60.0;
                    double y = variant switch
                    {
                        "zigzag" => (k / 10 % 2 == 0 ? k % 10 : 10 - k % 10) * 2.4 - 12,   // turns of about 50°
                        "vee" => (k / 4 % 2 == 0 ? k % 4 : 4 - k % 4) * 10 - 20,            // turns of about 125°
                        _ => Math.Sin(t * Math.PI * 2) * 15,
                    };
                    double pressure = variant == "even" ? .5 : .2 + .7 * Math.Sin(Math.PI * t);
                    return new InkSample { X = x0 + 300 * t, Y = y0 + y, Pressure = pressure };
                }).ToList();
                list.Add(Look46Stroke($"{s.Style}-{variant}", samples, s.Style, s.Color, width, s.Opacity));
            }
        }
        for (int i = 0; i < styles.Length; i++)
        {
            var s = styles[i];
            list.Add(Look46Stroke($"{s.Style}-dot", [new InkSample { X = 120 + 160 * i, Y = 1010, Pressure = .5 }], s.Style, s.Color, 6, s.Opacity));
        }
        return list;
    }

    private static Look46 Look46Stroke(string name, List<InkSample> samples, string style, string color, double width, double opacity)
    {
        var b = InkOutline.Bounds(samples, style, width);
        var ink = new InkElement { X = b.X, Y = b.Y, Width = b.Width, Height = b.Height, Samples = samples, PenStyle = style, Color = color, Thickness = width, Opacity = opacity };
        double pad = width * 1.5 + 4;
        double minX = samples.Min(p => p.X) - pad, minY = samples.Min(p => p.Y) - pad;
        return new Look46(name, ink, (minX, minY, samples.Max(p => p.X) + pad - minX, samples.Max(p => p.Y) + pad - minY));
    }

    /// <summary>Ink at a pixel: how far it is from the white page (0-255, the largest channel difference).</summary>
    private static int InkAt46(SKColor c) => Math.Max(255 - c.Red, Math.Max(255 - c.Green, 255 - c.Blue));

    private static string ReferenceExe46()
    {
        string project = Path.Combine(_repo, "tools", "s46_wpf_reference");
        var build = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = project };
        foreach (string a in new[] { "build", "-c", "Release", "-nologo", "-v", "q" }) build.ArgumentList.Add(a);
        using (var p = Process.Start(build)!)
        {
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            if (!p.WaitForExit(300_000) || p.ExitCode != 0) throw new InvalidOperationException("the WPF reference did not build: " + output);
        }
        return Path.Combine(project, "bin", "Release", "net10.0-windows", "S46WpfReference.exe");
    }

    /// <summary>T133: Leaf's canvas against test_notes' WPF drawing of the same strokes, at 100% and 150%.</summary>
    private static void T133InkLook()
    {
        var strokes = LookStrokes46();
        string exe = ReferenceExe46();
        string outDir = NewDir("ink133");
        string notePath = "";
        var (window, vm, _, view, ink) = OpenInk46("ink133", ShellText.Zh, 1600, root =>
        {
            notePath = Path.Combine(root, "Look.tnote");
            NoteArchive.Save(new NoteDocument
            {
                Title = "Look",
                Pages = [new NotePage { Name = "1", Layers = [new NoteLayer { Elements = [.. strokes.Select(s => (NoteElement)s.Ink)] }] }],
            }, notePath);
            return "Look";
        });
        var report = new List<Dictionary<string, object>>();
        try
        {
            var canvas = Named<InkPageCanvas>(view, InkNames.Canvas);
            foreach (double zoom in new[] { 1.0, 1.5 })
            {
                ink.Zoom = zoom;
                // S4.6b1: the editor draws text boxes and pictures itself; a background is made only for a PDF page
                Pump(() => Math.Abs(canvas.Bounds.Width - 794 * zoom) < 1 && ink.IsReady, 10);
                var size = new PixelSize((int)Math.Round(794 * zoom), (int)Math.Round(1123 * zoom));
                string leafPng = Path.Combine(outDir, $"leaf-{zoom * 100:0}.png"), wpfPng = Path.Combine(outDir, $"wpf-{zoom * 100:0}.png");
                using (var shot = new RenderTargetBitmap(size, new Vector(96, 96)))
                {
                    shot.Render(canvas);
                    shot.Save(leafPng, PngBitmapEncoderOptions.Default);
                }
                var run = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                foreach (string a in new[] { notePath, "0", zoom.ToString(CultureInfo.InvariantCulture), wpfPng }) run.ArgumentList.Add(a);
                using (var p = Process.Start(run)!)
                {
                    string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                    True(p.WaitForExit(60_000) && p.ExitCode == 0, "WPF reference: " + output);
                }
                using var leaf = SKBitmap.Decode(leafPng);
                using var wpf = SKBitmap.Decode(wpfPng);
                True(leaf.Width == wpf.Width && leaf.Height == wpf.Height, $"same size ({leaf.Width}x{leaf.Height} / {wpf.Width}x{wpf.Height})");
                foreach (var s in strokes)
                {
                    int x0 = Math.Max(0, (int)(s.Box.X * zoom)), y0 = Math.Max(0, (int)(s.Box.Y * zoom));
                    int x1 = Math.Min(leaf.Width, (int)Math.Ceiling((s.Box.X + s.Box.W) * zoom)), y1 = Math.Min(leaf.Height, (int)Math.Ceiling((s.Box.Y + s.Box.H) * zoom));
                    long both = 0, either = 0, inkLeaf = 0, inkWpf = 0, colourSum = 0, colourN = 0;
                    for (int y = y0; y < y1; y++)
                        for (int x = x0; x < x1; x++)
                        {
                            SKColor a = leaf.GetPixel(x, y), b = wpf.GetPixel(x, y);
                            int ia = InkAt46(a), ib = InkAt46(b);
                            inkLeaf += ia;
                            inkWpf += ib;
                            bool ma = ia >= 24, mb = ib >= 24;
                            if (ma || mb) either++;
                            if (ma && mb)
                            {
                                both++;
                                colourSum += Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));
                                colourN++;
                            }
                        }
                    report.Add(new Dictionary<string, object>
                    {
                        ["zoom"] = zoom, ["stroke"] = s.Name,
                        ["iou"] = either == 0 ? 1.0 : Math.Round((double)both / either, 3),
                        ["ink_ratio"] = inkWpf == 0 ? (inkLeaf == 0 ? 1.0 : 99.0) : Math.Round((double)inkLeaf / inkWpf, 3),
                        ["colour_diff"] = colourN == 0 ? 0.0 : Math.Round((double)colourSum / colourN, 1),
                    });
                }
            }
        }
        finally { Close(window, vm); }

        File.WriteAllText(Path.Combine(outDir, "t133.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        foreach (var r in report)
            Console.WriteLine($"  T133 {r["zoom"],4} {r["stroke"],-22} IoU {r["iou"],5}  ink {r["ink_ratio"],5}  colour {r["colour_diff"],5}");
        if (_evidence is not null)
        {
            string keep = Path.Combine(_evidence, "t133");
            Directory.CreateDirectory(keep);
            foreach (string f in Directory.EnumerateFiles(outDir)) File.Copy(f, Path.Combine(keep, Path.GetFileName(f)), overwrite: true);
            outDir = keep;
        }
        Console.WriteLine("  T133 pictures: " + outDir);
        Measurements["t133_min_iou"] = report.Min(r => (double)r["iou"]);
        Measurements["t133_ink_ratio_range"] = $"{report.Min(r => (double)r["ink_ratio"])}-{report.Max(r => (double)r["ink_ratio"])}";
        Measurements["t133_max_colour_diff"] = report.Max(r => (double)r["colour_diff"]);
        // Thresholds chosen by the user on 2026-11-22 after seeing the numbers and the pictures ("Accept, split by
        // shape"): smooth strokes and dots close to test_notes; strokes with sharp corners looser, because WPF's
        // FitToCurve rounds corners more than Leaf's curve does (a known difference, in the CHANGELOG).
        var failures = new List<string>();
        foreach (var r in report)
        {
            string name = (string)r["stroke"];
            bool corners = name.EndsWith("-zigzag", StringComparison.Ordinal) || name.EndsWith("-vee", StringComparison.Ordinal);
            double minIou = corners ? .60 : .85, lowInk = corners ? .85 : .90, highInk = corners ? 1.15 : 1.10, maxColour = corners ? 45 : 25;
            double iou = (double)r["iou"], ratio = (double)r["ink_ratio"], colour = (double)r["colour_diff"];
            if (iou < minIou || ratio < lowInk || ratio > highInk || colour > maxColour)
                failures.Add($"{name} at {r["zoom"]}: IoU {iou} (>= {minIou}), ink {ratio} ({lowInk}-{highInk}), colour {colour} (<= {maxColour})");
        }
        True(failures.Count == 0, "ink looks like test_notes: " + string.Join("; ", failures));
    }
}
