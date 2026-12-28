using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Edit;
using DuplexScanPDF.Shell.UI.Repair;
using DuplexScanPDF.Shell.UI.Restore;
using DuplexScanPDF.Shell.UI.Workspace;
using SkiaSharp;
using InputKey = Avalonia.Input.Key;
using OCR = DuplexScanPDF.Shell.UI.Edit.EditPage.OcrNames;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static string EditOcrText(string language, string key) => ShellText.Get(language, "edit.ocr." + key);

    private static PythonService EditOcrHost(string gates, TimeSpan? timeout = null) =>
        new([Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe"), "--edit-ocr-worker", gates],
            NewDir("edit-ocr-ipc"), timeout ?? TimeSpan.FromSeconds(2));

    /// <summary>S5.1t: tools/s48b2_reference.py's coordinate answers (frozen in tests/reference/s48b2).</summary>
    private static string TkRef48b2() => TkRef("s48b2", root => RunTkEditOcr(root));

    private static void RunTkEditOcr(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo(Python()) { WorkingDirectory = folder, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        Isolate413b(start);
        foreach (string name in new[] { "APPDATA", "LOCALAPPDATA", "TEMP", "TMP" }) start.Environment[name] = folder;
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        start.Environment["DSP_ENGINE_WORKER"] = Path.Combine(_repo, "engine", "bin", "DspEngine.Worker.exe");
        foreach (string value in Py413b([Path.Combine(TkRoot(), "tools", "s48b2_reference.py"), folder, .. arguments]))
            start.ArgumentList.Add(value);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Tk reference Python could not start");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(165_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("Tk OCR reference did not return");
        }
        Eq(0, process.ExitCode, "Tk OCR reference: " + stderr.GetAwaiter().GetResult() + stdout.GetAwaiter().GetResult());
    }

    private sealed record EditCoordinateCase(string name, string file, int pdf_page, int rotation, bool mirror_h, bool mirror_v,
        int[] view_origin, int[] view_size, int[][] view_points, int[] image_size, double[] selection, int[] crop,
        int[][] points, JsonElement[][] markers, string text);

    private static OcrResult EditLines(params string[] lines) => new(320, 240, lines.Select((s, i) =>
        new OcrLine(s, [32, 96, 96, 32], [20 + 30 * i, 20 + 30 * i, 40 + 30 * i, 40 + 30 * i], 0.96)).ToArray());

    private static T SettleEditOcr<T>(Task<T> task)
    {
        Wait(task);
        return task.GetAwaiter().GetResult();
    }

    private static void LoadEditOcrPages(EditPage page, params PageItem[] items)
    {
        page.ViewModel.Document.Load(items, []);
        Pump(() => page.Canvas.PageShown && page.Canvas.Page?.Uid == items[0].Uid);
    }

    private static string EditOcrPicture(string folder)
    {
        using var bitmap = new SKBitmap(320, 240);
        bitmap.Erase(SKColors.White);
        string path = Path.Combine(folder, "white.png");
        using var file = File.Create(path);
        True(bitmap.Encode(file, SKEncodedImageFormat.Png, 100), "synthetic OCR picture");
        return path;
    }

    private static void T168EditOcrCoordinates()
    {
        string folder = TkRef48b2();
        string reference = Path.Combine(folder, "t168-tk-coordinates.json");
        var cases = JsonSerializer.Deserialize<EditCoordinateCase[]>(File.ReadAllText(reference))!;
        Eq("image,reversed-zoom,pdf-90,pdf-180,cropbox-edge,two-mirrors", string.Join(",", cases.Select(row => row.name)), "all Tk fixtures");
        if (_evidence is not null)
        {
            Directory.CreateDirectory(_evidence);
            File.Copy(reference, Path.Combine(_evidence, Path.GetFileName(reference)));
        }

        using var host = EditOcrHost(NewDir("edit-ocr-coordinate-worker-gates"));
        var (window, shell, _, page) = OpenEdit(RealEngine(), NewDir("edit-ocr-coordinate-shell"));
        try
        {
            var vm = page.ViewModel;
            vm.PageOcr = new RestoreOcrFake(OcrLabel("eng"));
            vm.RecognitionAlgo = () => host;
            Wait(vm.RefreshOcrPreset());
            double maxError = 0;
            foreach (var row in cases)
            {
                var item = new PageItem(row.name, Path.GetExtension(row.file) == ".pdf" ? "pdf" : "image",
                    Path.Combine(folder, row.file), row.pdf_page, PageRotation: row.rotation, MirrorH: row.mirror_h, MirrorV: row.mirror_v);
                LoadEditOcrPages(page, item);
                vm.MarqueeMode = true;
                var fractions = row.view_points.Select(p =>
                    ((p[0] - row.view_origin[0]) / (double)row.view_size[0], (p[1] - row.view_origin[1]) / (double)row.view_size[1])).ToArray();
                var projected = fractions.Select(p => page.Canvas.ToView(p.Item1, p.Item2)).Select(page.Canvas.ToPage).ToArray();
                vm.CompleteOcrMarquee(projected[0].X, projected[0].Y, projected[1].X, projected[1].Y);
                True(vm.MarqueeArea.HasValue && !vm.Document.CanUndo, row.name + " marquee remains a preview");
                var region = vm.MarqueeArea!.Value;
                var rect = new[] { region.Left, region.Top, region.Right, region.Bottom };
                for (int i = 0; i < rect.Length; i++)
                    NearValue(row.selection[i], rect[i], 1.0 / row.image_size[i % 2], row.name + " selection edge " + i);

                vm.SendRegionRecognition = (_, png, box, preset, timeout, cancel) =>
                {
                    cancel.ThrowIfCancellationRequested();
                    Eq(OcrLabel("eng"), preset, "local OCR uses global preset identifier");
                    Eq(TimeSpan.FromSeconds(150), timeout, "local budget");
                    using var sent = SKBitmap.Decode(png);
                    Eq((row.image_size[0], row.image_size[1]), (sent.Width, sent.Height), row.name + " transformed size");
                    var edges = new[] { box.Item1 - box.Item3 / 2, box.Item2 - box.Item4 / 2,
                        box.Item1 + box.Item3 / 2, box.Item2 + box.Item4 / 2 };
                    int[] crop = edges.Select((edge, i) => (int)Math.Round(Math.Clamp(edge, 0, 1) * row.image_size[i % 2])).ToArray();
                    for (int i = 0; i < crop.Length; i++)
                        NearValue(row.crop[i], crop[i], 1, row.name + " crop edge " + i);
                    foreach (var marker in row.markers)
                    {
                        var expected = marker[2].EnumerateArray().Select(value => value.GetByte()).ToArray();
                        int x = crop[0] + marker[0].GetInt32(), y = crop[1] + marker[1].GetInt32();
                        bool match = Enumerable.Range(-1, 3).SelectMany(dx => Enumerable.Range(-1, 3).Select(dy => (X: x + dx, Y: y + dy)))
                            .Where(p => p.X >= 0 && p.X < sent.Width && p.Y >= 0 && p.Y < sent.Height)
                            .Select(p => sent.GetPixel(p.X, p.Y)).Any(pixel =>
                                pixel.Red == expected[0] && pixel.Green == expected[1] && pixel.Blue == expected[2]);
                        True(match, row.name + " pixel marker matches within one pixel");
                    }
                    var corners = row.points.Select(p => new[] { p[0] - row.crop[0], p[1] - row.crop[1] }).ToArray();
                    var reply = JsonSerializer.SerializeToNode(new
                    {
                        text = row.text, languages = "eng", image = row.image_size,
                        crop = new[] { crop[0], crop[1], crop[2] - crop[0], crop[3] - crop[1] },
                        lines = new[]
                        {
                            new { text = "first", confidence = 0.25, box = corners },
                            new { text = "filtered", confidence = 0.249, box = corners },
                            new { text = " ", confidence = 0.9, box = corners },
                            new { text = "second", confidence = 0.91, box = corners },
                        },
                    })!.AsObject();
                    return RegionOcrReply.Parse(reply);
                };
                var reply = SettleEditOcr(vm.OcrRegion(CancellationToken.None));
                Eq(row.text, reply.Text, row.name + " confidence and service order / " + vm.Status);
                var draft = reply.Draft!;
                Eq(2, draft.Lines.Count, "two placeable lines");
                for (int i = 0; i < 4; i++)
                {
                    var point = draft.Lines[0].Corners[i];
                    double errorX = Math.Abs(point.X * row.image_size[0] - row.points[i][0]);
                    double errorY = Math.Abs(point.Y * row.image_size[1] - row.points[i][1]);
                    maxError = Math.Max(maxError, Math.Max(errorX, errorY));
                    True(errorX <= 1 && errorY <= 1, row.name + " reprojected corner " + i);
                }
                True(!vm.Document.CanUndo && vm.Document.Objects.Count == 0, "preview and OCR alone never edit");
            }
            Measurements["t168_max_reprojection_error_px"] = maxError;

            LoadEditOcrPages(page, new PageItem("small", "image", Path.Combine(folder, "markers.png")));
            vm.MarqueeMode = true;
            int sends = 0;
            vm.SendRegionRecognition = (_, _, _, _, _, _) =>
            {
                sends++;
                return RegionOcrReply.Parse(JsonNode.Parse("""{"text":"old reply","languages":"eng","lines":[{"text":"old reply","confidence":0.93}]}""")!.AsObject());
            };
            vm.CompleteOcrMarquee(10 / 320.0, 10 / 240.0, 14 / 320.0, 15 / 240.0);
            Eq("REGION_TOO_SMALL", SettleEditOcr(vm.OcrRegion(CancellationToken.None)).Code, "4 px crop");
            Eq(0, sends, "4 px crop rejected before send");
            vm.CompleteOcrMarquee(10 / 320.0, 10 / 240.0, 15 / 320.0, 15 / 240.0);
            var legacy = SettleEditOcr(vm.OcrRegion(CancellationToken.None));
            Eq("old reply", legacy.Text, "legacy text survives");
            True(legacy.Draft?.SuggestedPosition is null, "legacy reply does not calibrate position");
            Eq(1, sends, "5 px crop accepted");

            vm.CompleteOcrMarquee(0.05, 0.05, 0.8, 0.8);
            vm.SendRegionRecognition = (_, _, _, _, _, _) => new("invalid", "eng",
                [new("invalid", 0.9, [(double.NaN, .1), (.2, .1), (.2, .2), (.1, .2)]),
                    new(" ", 0.9, [(.1, .1), (.2, .1), (.2, .2), (.1, .2)])]);
            var invalid = SettleEditOcr(vm.OcrRegion(CancellationToken.None));
            True(invalid.Text == "invalid" && invalid.Draft?.SuggestedPosition is null, "illegal geometry leaves plain text");
            vm.SendRegionRecognition = (_, _, _, _, _, _) => new("", "eng", []);
            Eq("OCR_EMPTY", SettleEditOcr(vm.OcrRegion(CancellationToken.None)).Code, "empty result");
            True(!vm.Document.CanUndo && vm.MarqueeArea.HasValue, "empty reply does not consume the selection or history");

            var fake = (RestoreOcrFake)vm.PageOcr!;
            fake.Run = (_, _, _) => EditLines("first", "second");
            Wait(vm.RecognizePage());
            var original = vm.RegionTextInfo()!.Value;
            Click(page, OCR.Toggle);
            Click(page, OCR.Create);
            True(page.TextDialogFrame.IsVisible && page.TextDialog?.GetText() == "first second", "intersecting page lines seeded in order");
            var position = Named<ComboBox>(page, OCR.Position);
            Eq(0, position.SelectedIndex, "calibration previews by default");
            True(!vm.Document.CanUndo, "default preview creates no history");
            position.SelectedIndex = 1;
            page.TextDialog!.Apply();
            var created = vm.Document.Objects.Single();
            Eq(original, (created.X, created.Y, created.W, created.H), "keep selection uses all four original dimensions");
            True(vm.Document.Undo() && !vm.Document.CanUndo && vm.Document.Objects.Count == 0, "text creation took exactly one undo");
            vm.MarqueeMode = true;
            vm.CompleteOcrMarquee(.05, .05, .8, .8);
            vm.SendRegionRecognition = (_, _, _, _, _, _) => new("local line", "eng",
                [new("local line", 0.9, [(.2, .2), (.4, .2), (.4, .3), (.2, .3)])]);
            Click(page, OCR.Region);
            Pump(() => page.TextDialogFrame.IsVisible);
            Eq("local line", page.TextDialog?.GetText(), "local OCR result is ready to apply");
            Eq(0, position.SelectedIndex, "the local result initially previews calibration");
            page.TextDialog!.Apply();
            created = vm.Document.Objects.Single();
            Eq(original, (created.X, created.Y, created.W, created.H), "applying the default calibration preview uses the original selection");
            Eq("#FFFFFF", created.Background, "default placement keeps the white cover");
            True(vm.Document.Undo(), "default placement can be undone");
            vm.MarqueeMode = true;
            vm.CompleteOcrMarquee(.05, .05, .8, .8);
            Click(page, OCR.Create);
            Pump(() => page.TextDialogFrame.IsKeyboardFocusWithin);
            Press(window, InputKey.Escape, PhysicalKey.Escape);
            True(!page.TextDialogFrame.IsVisible && vm.MarqueeArea.HasValue && !vm.Document.CanUndo, "Esc discards only the draft");
            Click(page, OCR.Create);
            var aligned = vm.MakeRegionDraft()!.SuggestedPosition!.Value.Centered;
            position.SelectedIndex = 2;
            page.TextDialog!.Apply();
            created = vm.Document.Objects.Single();
            Eq(aligned, (created.X, created.Y, created.W, created.H), "aligned placement uses union of intersecting OCR lines");
        }
        finally { Close(window, shell); }
    }

    private static void T169EditOcrState()
    {
        string path = EditOcrPicture(NewDir("edit-ocr-state-source"));
        var a = new PageItem("a", "image", path);
        var b = a with { Uid = "b" };
        using var host = EditOcrHost(NewDir("edit-state-gates"));
        var (window, shell, _, page) = OpenEdit(RealEngine(), NewDir("edit-ocr-state-shell"));
        try
        {
            var vm = page.ViewModel;
            string preset = OcrLabel("eng");
            var fake = new RestoreOcrFake { ReadPreset = () => preset };
            vm.PageOcr = fake;
            vm.OcrPreset = () => throw new InvalidOperationException("global OCR adapter takes precedence");
            vm.RecognitionAlgo = () => host;
            LoadEditOcrPages(page, a, b);
            Wait(vm.RefreshOcrPreset());
            fake.Run = (_, lang, _) => { Eq("eng", lang, "whole-page language"); return EditLines("first", "second"); };
            Wait(vm.RecognizePage());
            Eq("first second", string.Join(" ", vm.VisibleOcrLines.Select(line => line.Text)), "text in service order");
            NearValue(32, vm.VisibleOcrLines[0].Bounds.Left * 320, 1, "line left");
            NearValue(96, vm.VisibleOcrLines[0].Bounds.Right * 320, 1, "line right");
            NearValue(20, vm.VisibleOcrLines[0].Bounds.Top * 240, 1, "line top");
            NearValue(40, vm.VisibleOcrLines[0].Bounds.Bottom * 240, 1, "line bottom");
            var old = vm.VisibleOcrLines;
            vm.SelectOcrLine(old[1]);
            True(vm.SelectedOcrLine == old[1] && vm.CanApplyOcrLine, "selection and operation bound to a recognized line");
            vm.ShowOcrOverlay = false;
            vm.ShowOcrOverlay = true;
            True(!vm.Document.CanUndo && vm.AcceptedOcrLines.Count == 0, "visibility never consumes history");
            Wait(vm.AcceptPageOcr());
            Eq(2, vm.AcceptedOcrLines.Count, "fixed in document");
            True(vm.Document.Undo() && !vm.Document.CanUndo && vm.AcceptedOcrLines.Count == 0, "fixed layer takes one undo");
            True(vm.Document.Redo() && vm.AcceptedOcrLines.Count == 2, "redo restores checked lines");
            vm.RemovePageOcr();
            True(vm.AcceptedOcrLines.Count == 0 && vm.Document.Undo() && vm.AcceptedOcrLines.Count == 2, "removal takes one undo");
            True(vm.Document.Redo() && vm.AcceptedOcrLines.Count == 0, "redo restores removal");
            vm.Document.SetCurrentPage(2);
            True(vm.VisibleOcrLines.Count == 0 && vm.SelectedOcrLine is null && !vm.CanApplyOcrLine &&
                vm.AcceptedOcrLines.Count == 0, "identical source and geometry have a separate page UID");
            Wait(vm.RecognizePage());
            True(vm.VisibleOcrLines.Count == 2 && !ReferenceEquals(old, vm.VisibleOcrLines), "same geometry produces separate result");
            vm.Document.SetCurrentPage(1);
            True(ReferenceEquals(old, vm.VisibleOcrLines), "back to A restores its committed result");

            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            foreach (string invalidate in new[] { "page", "content", "language", "cancel", "failure", "empty" })
            {
                entered.Reset(); release.Reset();
                fake.Run = (_, _, _) =>
                {
                    HoldOcrGate(entered, release);
                    return invalidate == "failure" ? throw new AlgoException("OCR_FAILED") :
                        invalidate == "empty" ? EditLines("　") : EditLines("late " + invalidate);
                };
                var rerun = vm.RecognizePage();
                Pump(() => entered.IsSet);
                True(ReferenceEquals(old, vm.VisibleOcrLines) && !vm.CanApplyOcrLine && !vm.CanAcceptOcr,
                    "prior result remains visible, with edit actions disabled during rerun");
                try
                {
                    switch (invalidate)
                    {
                        case "page": vm.Document.SetCurrentPage(2); vm.Document.SetCurrentPage(1); break;
                        case "content": vm.TurnPages(90); vm.Undo(); break;
                        case "language": preset = OcrLabel("chi_tra+eng"); break;
                        case "cancel": vm.CancelRecognition(); break;
                    }
                }
                finally { release.Set(); }
                Wait(rerun);
                True(vm.VisibleOcrLines.All(line => !line.Text.StartsWith("late", StringComparison.Ordinal)), "obsolete reply " + invalidate);
                True(vm.SelectedOcrLine?.Text != "late " + invalidate && !vm.AcceptedOcrLines.Any(line => line.Text.StartsWith("late", StringComparison.Ordinal)),
                    "obsolete reply cannot affect selected and accepted lines");
                if (invalidate is "content" or "language" or "empty") Eq(0, vm.VisibleOcrLines.Count, invalidate + " invalidates visible lines");
                else True(ReferenceEquals(old, vm.VisibleOcrLines), invalidate + " keeps valid prior result");
                if (invalidate is "content" or "language")
                {
                    preset = OcrLabel("eng");
                    fake.Run = (_, _, _) => EditLines("first", "second");
                    Wait(vm.RecognizePage());
                    old = vm.VisibleOcrLines;
                }
            }

            vm.SendRegionRecognition = (_, _, _, actualPreset, _, _) =>
            {
                Eq(OcrLabel("eng"), actualPreset, "local uses same global preset");
                HoldOcrGate(entered, release);
                return new("old region", "eng", []);
            };
            vm.MarqueeMode = true;
            vm.CompleteOcrMarquee(.1, .1, .5, .5);
            entered.Reset(); release.Reset();
            var local = vm.OcrRegion(CancellationToken.None);
            try
            {
                Pump(() => entered.IsSet);
                vm.CompleteOcrMarquee(.2, .2, .5, .5);
                vm.CompleteOcrMarquee(.1, .1, .5, .5);
                True(!vm.CanRecognize && !vm.CanRecognizeRegion, "selection change cancels pending local request and keeps occupation");
            }
            finally { release.Set(); }
            Eq("CANCELLED", SettleEditOcr(local).Code, "selection version rejects old result even after restoring the same bounds");
            vm.SendRegionRecognition = (_, _, _, _, _, _) => new("new request", "eng", []);
            Eq("new request", SettleEditOcr(vm.OcrRegion(CancellationToken.None)).Text, "new request is active");
            CheckEditSearchLayerEligibility();
        }
        finally { Close(window, shell); }
    }

    private sealed class EditOcrPdf : IPdfEngine
    {
        internal string Text { get; set; } = "";
        internal int? TextObjects { get; set; }
        public PdfFacts Inspect(string path) => new("", false, false, 1, [new(320, 240, 0)]);
        public RenderedPage Render(string path, int page, int width, int height) =>
            new(width, height, width * 4, new byte[checked(width * height * 4)]);
        public string PageText(string path, int page) => Text;
        public PdfPageObjects PageObjects(string path, int page) =>
            TextObjects is { } found ? new(found, 0.8) : throw new EngineException("OBJECTS_UNSUPPORTED");
    }

    private static void CheckEditSearchLayerEligibility()
    {
        string dir = NewDir("edit-ocr-eligibility");
        string path = Path.Combine(dir, "fake-engine.pdf");
        File.WriteAllText(path, "%PDF-1.4\n");
        var engine = new EditOcrPdf();
        string Text(string key) => ShellText.Get(ShellText.Zh, key);
        using var shared = new CollectionViewModel(Text, () => engine, () => null, () => null, null);
        using var repair = new RepairViewModel(shared, Text, () => engine, () => null, () => null, null);
        using var vm = new EditViewModel(shared, repair, Text);
        string preset = OcrLabel("eng");
        vm.PageOcr = new RestoreOcrFake { ReadPreset = () => preset, Run = (_, _, _) => EditLines("checked") };
        vm.Document.Load([new("pdf-uid", "pdf", path)], []);
        Wait(vm.RecognizePage());
        foreach (var (pageText, objects, message) in new (string, int?, string)[]
        {
            ("already here", 0, "has_text"), ("", 1, "has_text"), ("", null, "unverified"),
        })
        {
            engine.Text = pageText;
            engine.TextObjects = objects;
            Wait(vm.AcceptPageOcr());
            Eq(EditOcrText(ShellText.Zh, message), vm.Status, "PDF search layer refusal");
            True(vm.CanRemovePageOcr && !vm.Document.CanUndo && vm.AcceptedOcrLines.Count == 0, "refusal is tracked without history");
            vm.RemovePageOcr();
            True(!vm.CanRemovePageOcr && !vm.Document.CanUndo, "clearing refusal is not an edit");
        }
        engine.Text = "";
        engine.TextObjects = 0;
        Wait(vm.AcceptPageOcr());
        Eq(1, vm.AcceptedOcrLines.Count, "verified PDF can set the fixed layer");
        vm.TurnPages(90);
        Eq(0, vm.AcceptedOcrLines.Count, "rotation removes fixed layer");
        vm.Undo();
        True(vm.AcceptedOcrLines.Count == 1 && vm.VisibleOcrLines.Count == 1, "undo restores fixed lines and their overlay");
        preset = OcrLabel("chi_tra+eng");
        Wait(vm.ExportEditedDocument());
        Eq(EditOcrText(ShellText.Zh, "export_stale"), vm.Status, "export checks the current global language");
        True(shared.LastExport is null && vm.AcceptedOcrLines.Count == 0, "stale layer blocks export");
    }

    private static void T170EditOcrCancellation()
    {
        string path = EditOcrPicture(NewDir("edit-ocr-cancel-source"));
        var a = new PageItem("a", "image", path);
        var b = a with { Uid = "b" };
        string gates = NewDir("edit-ocr-gates");
        string appHost = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
        string? previous = Environment.GetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES");
        Environment.SetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES", gates);
        FakeOcrAnswer(gates);
        using var host = EditOcrHost(gates);
        var (window, shell, view, page) = OpenEdit(RealEngine(), NewDir("edit-ocr-cancel-shell"));
        try
        {
            var vm = page.ViewModel;
            vm.PageOcr = new ShellRestoreOcr(() => host, () => OcrLabel("eng"), () => null, _ => new HashSet<string>())
            {
                Send = (h, png, languages, timeout, cancel, layout) =>
                    new AlgoOps(h).Ocr(png, languages, timeout, cancel, layout, appHost),
            };
            vm.RecognitionAlgo = () => host;
            LoadEditOcrPages(page, a, b);
            Wait(vm.RefreshOcrPreset());
            vm.MarqueeMode = true;
            vm.CompleteOcrMarquee(.1, .1, .5, .5);
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var queued = new ManualResetEventSlim();
            void SetGate(string name) => File.WriteAllText(Path.Combine(gates, name), "gate");
            bool Reached(string name) => File.Exists(Path.Combine(gates, name));
            int Commands(string command) => host.SentCommands.Count(c => c == command);

            vm.WriteRecognitionPng = (_, _, _, token) =>
            {
                HoldOcrGate(entered, release);
                token.ThrowIfCancellationRequested();
            };
            var preparing = vm.RecognizePage();
            try
            {
                Pump(() => entered.IsSet);
                True(vm.CancelRecognition(), "cancel before encoding completes");
                vm.Document.SetCurrentPage(2);
                vm.Document.SetCurrentPage(1);
                vm.CompleteOcrMarquee(.1, .1, .5, .5);
                True(!preparing.IsCompleted && !vm.CanRecognizeRegion && !vm.CanRecognize, "both entries unavailable on B then back on A");
            }
            finally { release.Set(); }
            Wait(preparing);
            Eq(0, FakeOcrCalls(gates), "zero Tesseract calls before preparation finishes");
            vm.WriteRecognitionPng = null;

            entered.Reset();
            release.Reset();
            vm.WriteRecognitionPng = (_, _, _, token) =>
            {
                HoldOcrGate(entered, release);
                token.ThrowIfCancellationRequested();
            };
            var starting = vm.OcrRegion(CancellationToken.None);
            try
            {
                Pump(() => entered.IsSet, 10);
                True(vm.CancelRecognition(), "cancel just after region OCR begins");
                True(!vm.CanRecognize && !vm.CanRecognizeRegion, "startup is still occupied");
            }
            finally { release.Set(); }
            Eq("CANCELLED", SettleEditOcr(starting).Code, "startup cancellation");
            Eq(0, FakeOcrCalls(gates), "zero Tesseract calls during startup");
            Eq(0, Commands("ocr-region"), "service received no region OCR");
            True(host.ProcessId is null && host.State != AlgoState.Running, "region OCR did not start the service");
            Eq(0, NativeOcrStagedFiles(), "startup cancellation cleans staging");
            vm.WriteRecognitionPng = null;

            var lockOwner = Task.Run(() => host.Call("ping", new JsonObject { ["Gate"] = "lock" }, TimeSpan.FromSeconds(15)));
            Pump(() => Reached("lock-entered"));
            vm.SendRegionRecognition = (h, png, box, preset, timeout, token) =>
            {
                entered.Set();
                Eq(TimeSpan.FromSeconds(150), timeout, "local timeout passed to the shared host");
                return new AlgoOps(h).OcrRegionLines(png, box, preset, timeout, token, appHost);
            };
            entered.Reset();
            var waiting = vm.OcrRegion(CancellationToken.None);
            try
            {
                Pump(() => entered.IsSet);
                True(vm.CancelRecognition() && !vm.CanRecognize && !vm.CanRecognizeRegion, "cancel waiting on the real host lock");
            }
            finally { SetGate("lock-release"); }
            SettleEditOcr(lockOwner);
            int? pid = host.ProcessId;
            Eq("CANCELLED", SettleEditOcr(waiting).Code, "lock cancellation");
            Eq(0, FakeOcrCalls(gates), "zero Tesseract calls while waiting for host lock");
            Eq(0, NativeOcrStagedFiles(), "queue cancellation cleans staging");

            SetGate("hold-ocr");
            File.WriteAllText(Path.Combine(gates, "mark-377x171"), "peer-1");
            byte[] peerPng = TestPng(377, 171, "peer OCR");
            var sent = vm.RecognizePage();
            Task[] peers = [];
            try
            {
                Pump(() => Reached("ocr-entered"));
                Eq("eng", File.ReadAllText(Path.Combine(gates, "ocr-entered")), "whole-page language reaches Tesseract");
                True(vm.CancelRecognition(), "cancel after exactly one send");
                var lastStatus = vm.Status;
                vm.TurnPages(90);
                True(vm.Status != lastStatus, "new editing status supersedes cleanup status");
                page.Canvas.Focus();
                peers = new[] { "enhance", "ocr", "ping" }.Select((command, i) =>
                    Task.Run(() =>
                    {
                        if (command == "ocr")
                            new AlgoOps(host).Ocr(peerPng, "eng", TimeSpan.FromSeconds(12), tesseractPath: appHost);
                        else
                            host.Call(command, new JsonObject { ["Peer"] = i }, TimeSpan.FromSeconds(12));
                    })).ToArray();
                var ui = Stopwatch.StartNew();
                Pump(() => ui.ElapsedMilliseconds > 200);
                True(Enumerable.Range(0, 3).All(i => !Reached("peer-" + i)), "①④⑥ representative calls serialize behind OCR");
                True(page.Canvas.IsFocused && !sent.IsCompleted && !vm.CanRecognize, "canvas usable while waiting for cleanup");
            }
            finally { SetGate("ocr-release"); }
            Wait(sent);
            foreach (var peer in peers) Wait(peer);
            Eq(2, FakeOcrCalls(gates), "one edit OCR plus one peer OCR reached Tesseract");
            int pageCalls = FakeOcrCalls(gates);
            Eq(1, Commands("enhance"), "one representative export enhance");
            True(Enumerable.Range(0, 3).All(i => Reached("peer-" + i)), "all waiting calls run after OCR");
            Eq(pid, host.ProcessId, "cancellation keeps worker");
            Eq(0, NativeOcrStagedFiles(), "sent cancellation cleans staging");
            Eq(string.Format(ShellText.Get(ShellText.Zh, "edit.turned"), 1), vm.Status, "cleanup preserves new editing status");
            True(page.Canvas.IsFocused && vm.VisibleOcrLines.Count == 0 && vm.CanRecognize, "cleanup preserves focus, discards reply and re-enables");
            Eq(TimeSpan.FromSeconds(150), ShellRestoreOcr.ReplyTimeout, "whole-page timeout");

            vm.CompleteOcrMarquee(.1, .1, .5, .5);
            vm.RecognitionCommitQueued = queued.Set;
            var commit = vm.OcrRegion(CancellationToken.None);
            True(queued.Wait(TimeSpan.FromSeconds(10)), "after send and before dispatcher commit");
            True(vm.CancelRecognition(), "cancel queued commit");
            Eq("CANCELLED", SettleEditOcr(commit).Code, "queued local reply discarded");
            Eq(1, FakeOcrCalls(gates) - pageCalls, "exactly one pending local reply reached Tesseract");
            Eq(0, Commands("ocr") + Commands("ocr-region"), "service received no OCR commands");
            True(!page.TextDialogFrame.IsVisible && page.Canvas.IsFocused, "late local reply cannot open or focus its window");
            vm.RecognitionCommitQueued = null;

            var fake = new RestoreOcrFake(OcrLabel("eng"));
            foreach (string language in new[] { ShellText.Zh, ShellText.En })
            {
                shell.SetLanguage(language);
                Pump(() => view.CurrentPage is EditPage current && current.English == (language == ShellText.En));
                vm.PageOcr = fake;
                Wait(vm.RefreshOcrPreset());
                foreach (var (code, word, missing) in new (string, string, IReadOnlyList<string>?)[]
                {
                    ("OCR_LANGUAGE_MISSING", "missing", new[] { "eng" }),
                    ("OCR_LANGUAGE_MISSING", "check_languages", null),
                    ("OCR_UNAVAILABLE", "no_tesseract", null),
                    ("OCR_FAILED", "failed", null),
                    ("WORKER_TIMEOUT", "timeout", null),
                })
                {
                    int diagnostics = 0;
                    fake.Diagnose = languages => { Eq("eng", languages, "diagnose the actual language"); diagnostics++; return missing; };
                    fake.Run = (_, _, _) => throw new AlgoException(code);
                    Wait(vm.RecognizePage());
                    Eq(string.Format(EditOcrText(language, word), "eng"), vm.Status, "localized " + code + " (" + language + ")");
                    Eq(code == "OCR_LANGUAGE_MISSING" ? 1 : 0, diagnostics, "language packs checked only for missing data");
                }
            }
            Measurements["t170_sent_before_encoding_lock_start"] = new[] { 0, 0, 0 };
            Measurements["t170_sent_after_send_before_commit"] = new[] { 1, 1 };
        }
        finally
        {
            Close(window, shell);
            Environment.SetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES", previous);
        }
    }

    private static int EditOcrWorker(string root, string gates)
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        byte[] header = new byte[4];
        while (input.ReadAtLeast(header, 4, throwOnEndOfStream: false) == 4)
        {
            int count = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (count is <= 0 or > AlgoHost.MaxRequest) return 2;
            byte[] payload = new byte[count];
            input.ReadExactly(payload);
            var request = JsonNode.Parse(payload)!;
            string command = (string)request["Command"]!;
            var reply = new JsonObject { ["version"] = 2, ["id"] = (long)request["Id"]!, ["status"] = "OK" };
            string? gate = (string?)request["Gate"];
            if (command == "version")
            {
                reply["worker"] = "algo";
                reply["protocol"] = 2;
                if (File.Exists(Path.Combine(gates, "hold-start"))) gate = "start";
            }
            if (request["Peer"] is { } peer)
                File.WriteAllText(Path.Combine(gates, "peer-" + (int)peer), "received");
            else if (command == "ocr")
            {
                if (!File.Exists(Path.Combine(root, (string)request["Image"]!))) return 3;
                if (File.Exists(Path.Combine(gates, "hold-ocr"))) gate = "ocr";
                reply["width"] = 320;
                reply["height"] = 240;
                reply["lines"] = new JsonArray();
            }
            else if (command == "ocr-region")
            {
                if (!File.Exists(Path.Combine(root, (string)request["Image"]!))) return 3;
                reply["text"] = "isolated reply";
                reply["languages"] = "eng";
            }
            if (gate is not null)
            {
                  string entered = Path.Combine(gates, gate + "-entered");
                  File.WriteAllText(entered + ".tmp", (string?)request["Languages"] ?? "entered");
                  File.Move(entered + ".tmp", entered, overwrite: true);
                var elapsed = Stopwatch.StartNew();
                while (!File.Exists(Path.Combine(gates, gate + "-release")))
                {
                    if (elapsed.Elapsed.TotalSeconds > 15) return 4;
                    Thread.Sleep(10);
                }
            }
            var framed = JsonSerializer.SerializeToUtf8Bytes(reply);
            BinaryPrimitives.WriteInt32LittleEndian(header, framed.Length);
            output.Write(header);
            output.Write(framed);
            output.Flush();
        }
        return 0;
    }

    private static void T173EditOcrAccessibility()
    {
        string path = EditOcrPicture(NewDir("edit-ocr-access-source"));
        using var host = EditOcrHost(NewDir("edit-access-gates"));
        var (window, shell, view, _) = OpenEdit(RealEngine(), NewDir("edit-ocr-access-shell"));
        try
        {
            foreach (var (width, height) in new[] { (1024, 768), (1280, 820) })
            foreach (string language in new[] { ShellText.Zh, ShellText.En })
            {
                window.Width = width;
                window.Height = height;
                shell.SetLanguage(language);
                Pump(() => view.CurrentPage is EditPage current && current.English == (language == ShellText.En));
                var page = (EditPage)view.CurrentPage!;
                var vm = page.ViewModel;
                vm.MarqueeMode = false;
                LoadEditOcrPages(page, new PageItem($"{language}-{width}", "image", path));
                var fake = new RestoreOcrFake(OcrLabel("eng"));
                fake.Run = (_, _, _) => EditLines("first", "next");
                vm.PageOcr = fake;
                vm.RecognitionAlgo = () => host;
                Wait(vm.RefreshOcrPreset());
                string Text(string key) => EditOcrText(language, key);
                var status = Named<TextBlock>(page, EditPage.Names.Status);
                var peer = ControlAutomationPeer.CreatePeerForElement(status)!;
                Eq(AutomationLiveSetting.Polite, peer.GetLiveSetting(), "polite status");
                var announcements = new List<string>();
                peer.PropertyChanged += (_, e) =>
                {
                    if (e.Property == AutomationElementIdentifiers.NameProperty && e.NewValue is string message)
                        announcements.Add(message);
                };
                var ocr = Named<Button>(page, OCR.Toggle);
                True(ocr.Focus(), "toolbar OCR focusable");
                Eq(Text("title"), AutomationProperties.GetName(ocr), "toolbar OCR name");
                Press(window, InputKey.Space, PhysicalKey.Space);
                var recognize = Named<Button>(page, OCR.Recognize);
                var overlay = Named<CheckBox>(page, OCR.Overlay);
                var list = Named<ListBox>(page, OCR.Lines);
                var close = Named<Button>(page, OCR.Close);
                True(recognize.IsFocused, "keyboard opens the pane at Recognize");
                Eq(Text("lines"), AutomationProperties.GetName(list), "list has accessible name");
                Eq(string.Format(Text("overlay_page"), 1), AutomationProperties.GetName(page.Canvas), "page-specific overlay name");
                Press(window, InputKey.Tab, PhysicalKey.Tab);
                True(overlay.IsFocused, "Tab from Recognize to overlay");
                Press(window, InputKey.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
                True(recognize.IsFocused, "Shift+Tab reverses pane order");
                Press(window, InputKey.Enter, PhysicalKey.Enter);
                Pump(() => vm.CanRecognize && vm.VisibleOcrLines.Count == 2);
                Eq(string.Join('|', Text("running"), string.Format(Text("result"), 2, "eng")), string.Join('|', announcements), "start and result announced once");
                Eq(string.Format(Text("line"), 1, 2, "first"), AutomationProperties.GetName((ListBoxItem)list.Items[0]!), "line accessible name");
                True(overlay.Focus(), "overlay available for keyboard navigation");
                Press(window, InputKey.Tab, PhysicalKey.Tab);
                True(list.IsKeyboardFocusWithin, "Tab reaches recognized lines after overlay");
                Press(window, InputKey.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
                True(overlay.IsFocused, "Shift+Tab from lines reaches overlay");
                ((ListBoxItem)list.Items[0]!).Focus();
                Press(window, InputKey.Down, PhysicalKey.ArrowDown);
                True(list.IsKeyboardFocusWithin && vm.SelectedOcrLine?.Text == "next", "keyboard navigation selects the shared row and keeps focus");
                True(close.Focus(), "pane close keyboard reachable");
                Press(window, InputKey.Escape, PhysicalKey.Escape);
                True(ocr.IsFocused && !Named<Control>(page, OCR.Pane).IsVisible, "Esc from pane restores toolbar focus");
                Press(window, InputKey.Space, PhysicalKey.Space);
                True(((ListBoxItem)list.Items[0]!).Focus() && list.IsKeyboardFocusWithin, "focus is in the recognized rows");
                Press(window, InputKey.Escape, PhysicalKey.Escape);
                True(ocr.IsFocused && !Named<Control>(page, OCR.Pane).IsVisible, "Esc from a recognized row closes the pane and restores toolbar focus");

                var canvas = (EditOcrOverlay)page.Canvas;
                vm.MarqueeMode = true;
                True(canvas.Focus(), "canvas focusable");
                int beforeMoves = announcements.Count;
                Eq(Text("keyboard") + " " + string.Format(Text("cursor"), 0, 0), AutomationProperties.GetHelpText(canvas), "cursor begins at origin");
                Press(window, InputKey.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
                Press(window, InputKey.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
                Press(window, InputKey.Enter, PhysicalKey.Enter);
                Eq((10, 10), canvas.KeyboardStart, "start at (10, 10)");
                True(AutomationProperties.GetHelpText(canvas)!.Contains(string.Format(Text("origin"), 10, 10), StringComparison.Ordinal), "HelpText contains origin");
                Press(window, InputKey.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
                Press(window, InputKey.Right, PhysicalKey.ArrowRight);
                Press(window, InputKey.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
                Press(window, InputKey.Enter, PhysicalKey.Enter);
                Eq((21, 20), canvas.KeyboardCursor, "end at (21, 20)");
                var (w, h) = canvas.PictureSize;
                var area = vm.MarqueeArea!.Value;
                NearValue(11, (area.Right - area.Left) * w, 1e-9, "11 working pixels wide");
                NearValue(10, (area.Bottom - area.Top) * h, 1e-9, "10 working pixels high");
                Eq(StandardCursorType.Cross.ToString(), canvas.Cursor?.ToString(), "marquee cross cursor");
                AssertOutline(canvas.ToView((area.Left + area.Right) / 2, area.Top), "selection");
                AssertOutline(canvas.ToView(0.5, 1), "focused page");
                Press(window, InputKey.Enter, PhysicalKey.Enter);
                Press(window, InputKey.Escape, PhysicalKey.Escape);
                True(canvas.IsFocused && canvas.KeyboardStart is null && vm.MarqueeArea == area, "Esc drops unfinished anchor and keeps focus and completed box");
                Eq(beforeMoves, announcements.Count, "cursor and marquee movement do not announce");
                Press(window, InputKey.Apps, PhysicalKey.ContextMenu);
                True(canvas.ContextMenu?.IsOpen == true, "keyboard opens shared canvas menu");
                canvas.ContextMenu!.Close();
                canvas.Focus();
                Press(window, InputKey.Escape, PhysicalKey.Escape);
                True(canvas.IsFocused && !vm.MarqueeMode && vm.MarqueeArea is null, "second Esc exits selection");

                vm.WriteRecognitionPng = (_, _, _, _) => throw new OcrImageLimitException();
                int beforeReject = announcements.Count;
                for (int i = 0; i < 2; i++) Wait(vm.RecognizePage());
                Eq(string.Join('|', Text("rerunning"), Text("limit"), Text("rerunning"), Text("limit")),
                    string.Join('|', announcements.Skip(beforeReject)), "two independent same-message rejections each announce exactly once");
                vm.WriteRecognitionPng = null;
                using var entered = new ManualResetEventSlim();
                using var release = new ManualResetEventSlim();
                fake.Run = (_, _, _) => { HoldOcrGate(entered, release); return EditLines("late"); };
                Click(ocr);
                int beforeCancel = announcements.Count;
                var busy = vm.RecognizePage();
                try
                {
                    Pump(() => entered.IsSet);
                    var cancel = Named<Button>(page, OCR.Cancel);
                    True(cancel.Focus(), "cancel is a keyboard action");
                    Press(window, InputKey.Escape, PhysicalKey.Escape);
                    True(ocr.IsFocused && !vm.CanRecognize, "cancel moves focus to the toolbar during cleanup");
                }
                finally { release.Set(); }
                Wait(busy);
                True(ocr.IsFocused, "cleanup does not move focus");
                Eq(string.Join('|', Text("rerunning"), Text("cancel_waiting"), Text("cancelled")),
                    string.Join('|', announcements.Skip(beforeCancel)), "cancel announces wait and completion once");
                True(vm.Document.Objects.Count == 0 && !vm.Document.CanUndo, "keyboard previews never modify the document");
                if (Named<Control>(page, OCR.Pane).IsVisible) Click(ocr);
                CheckEditRepairAccessibility(window, page, fake, list, announcements, language);

                void AssertOutline(Point point, string name)
                {
                    var at = InWindow(canvas, point, window);
                    using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no accessibility frame");
                    using var png = new MemoryStream();
                    frame.Save(png, PngBitmapEncoderOptions.Default);
                    using var bitmap = SKBitmap.Decode(png.ToArray());
                    var colors = Enumerable.Range(-3, 7).Select(dy => bitmap.GetPixel((int)Math.Round(at.X), (int)Math.Round(at.Y) + dy)).ToArray();
                    True(colors.Any(color => color.Red < 100 && color.Green < 100 && color.Blue < 100) &&
                        colors.Any(color => color.Red > 245 && color.Green > 245 && color.Blue > 245),
                        "black and white " + name + " outline at " + at + ": " + string.Join(", ", colors));
                }
            }
        }
        finally { Close(window, shell); }
    }

    private static void T174EditRealOcr()
    {
        const string english = "SCAN 2026", traditional = "繁體中文", small = "掃描品質確認";
        string folder = NewDir("edit-real-ocr");
        string? executable = OcrSettings.LocateTesseract("", folder, Environment.GetEnvironmentVariable,
            name => OcrProbe("where.exe", name)?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault());
        if (executable is null || OcrProbe(executable, "--version") is not { } version ||
            OcrProbe(executable, "--list-langs") is not { } listed)
            throw new InvalidOperationException("BLOCKED_DEPENDENCY: Tesseract or its local service could not be located");
        var command = FakeAlgoCommand(fullProtocol: true);
        var languages = listed.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '/' or '-')).ToHashSet(StringComparer.Ordinal);
        var missing = OcrSettings.MissingLanguages("chi_tra+eng", languages);
        using var arial = SKTypeface.FromFamilyName("Arial");
        using var jhengHei = SKTypeface.FromFamilyName("Microsoft JhengHei");
        if (missing.Count > 0 || arial?.FamilyName != "Arial" || jhengHei?.FamilyName != "Microsoft JhengHei")
            throw new InvalidOperationException("BLOCKED_DEPENDENCY: required fonts or language data: " + string.Join(", ", missing));
        Measurements["t174_tesseract_version"] = version.Split('\n')[0].Trim();
        Measurements["t174_installed_languages"] = languages.Order().ToArray();
        using var host = new PythonService(command, NewDir("edit-ocr-real-service"), processes: AlgoHost.ProcessesWithOcr)
        {
            TesseractPath = () => executable,
        };
        host.EnsureStarted();
        var (window, shell, _, page) = OpenEdit(RealEngine(), NewDir("edit-real-ocr-shell"));
        try
        {
            var vm = page.ViewModel;
            string preset = OcrLabel("eng");
            (int Width, int Height) input = default;
            byte[]? sentPng = null;
            long pngBytes = 0;
            (int Width, int Height) crop = default;
            vm.PageOcr = new ShellRestoreOcr(() => host, () => preset, () => executable, _ => languages)
            {
                Send = (service, png, language, timeout, cancel, layout) =>
                {
                    using var decoded = SKBitmap.Decode(png);
                    input = (decoded.Width, decoded.Height);
                    pngBytes = png.Length;
                    sentPng = png;
                    Eq(TimeSpan.FromSeconds(150), timeout, "real whole-page timeout");
                    Eq("column", layout, "③ page OCR asks for Tesseract psm 4 (user decision 2026-11-24)");
                    return new AlgoOps(service).Ocr(png, language, timeout, cancel, layout);
                },
            };
            vm.RecognitionAlgo = () => host;
            vm.SendRegionRecognition = (service, png, box, chosen, timeout, cancel) =>
            {
                using var decoded = SKBitmap.Decode(png);
                input = (decoded.Width, decoded.Height);
                pngBytes = png.Length;
                sentPng = png;
                crop = (
                    (int)Math.Round((box.Item1 + box.Item3 / 2) * input.Width) - (int)Math.Round((box.Item1 - box.Item3 / 2) * input.Width),
                    (int)Math.Round((box.Item2 + box.Item4 / 2) * input.Height) - (int)Math.Round((box.Item2 - box.Item4 / 2) * input.Height));
                Eq(TimeSpan.FromSeconds(150), timeout, "real local timeout");
                return new AlgoOps(service).OcrRegionLines(png, box, chosen, timeout, cancel);
            };
            var failures = new List<string>();
            foreach (var (name, rotated, table, bilingual) in new[]
            {
                ("eng", false, false, false), ("zh-en", false, false, true),
                ("rotated", true, false, true), ("table", false, true, true),
            })
            {
                string path = Path.Combine(folder, "t174-" + name + ".png");
                var lines = bilingual ? new[] { (traditional, jhengHei!, 72, 250, 350), (english, arial!, 64, 250, table ? 510 : 484) }
                    : new[] { (english, arial!, 64, 250, 350) };
                PrintOcrSample(path, rotated ? 1200 : 1600, rotated ? 1600 : 1200, lines, rotated, table);
                var expected = lines.Select(line => line.Item1).ToArray();
                preset = OcrLabel(bilingual ? "chi_tra+eng" : "eng");
                LoadEditOcrPages(page, new PageItem(name, "image", path, PageRotation: rotated ? 90 : 0));
                Wait(vm.RecognizePage(), 160);
                var actual = vm.VisibleOcrLines.Select(line => line.Text.Trim()).ToArray();
                var heights = lines.Select(line => InkHeight(line.Item4, line.Item5 - line.Item3 - 5, line.Item4 + 500, line.Item5 + 3)).ToArray();
                Record(name, expected, actual, heights);
                if (!actual.SequenceEqual(expected)) failures.Add(name + ": " + string.Join(" / ", actual));
                if (table && (actual.Length != 2 || !vm.VisibleOcrLines.Select(line => line.Bounds.Centered)
                    .Zip(new[] { (Top: 200.0, Bottom: 429.0), (Top: 429.0, Bottom: 660.0) })
                    .All(pair => pair.First.X * input.Width is > 150 and < 1100 && pair.First.Y * input.Height > pair.Second.Top &&
                        pair.First.Y * input.Height < pair.Second.Bottom)))
                    failures.Add("table: OCR centers did not land in both expected cells");
            }

            string smallPath = Path.Combine(folder, "t174-small.png");
            PrintOcrSample(smallPath, 4000, 3000, [(small, jhengHei!, 32, 600, 850)], false, false);
            LoadEditOcrPages(page, new PageItem("small", "image", smallPath));
            Wait(vm.RecognizePage(), 160);
            Eq((2000, 1500), input, "small image whole-page input");
            Record("small-full", [small], vm.VisibleOcrLines.Select(line => line.Text.Trim()).ToArray(), [InkHeight(280, 395, 460, 440)]);
            vm.CompleteOcrMarquee(560 / 4000.0, 790 / 3000.0, 920 / 4000.0, 880 / 3000.0);
            var reply = SettleEditOcr(vm.OcrRegion(CancellationToken.None));
            Eq((2600, 1950), input, "small image local input");
            Measurements["t174_leaf_small_crop"] = new[] { crop.Width, crop.Height };
            Record("small-local", [small], [reply.Text?.Trim() ?? ""], [InkHeight(364, 514, 598, 572)]);
            if (reply.Text?.Trim() != small) failures.Add("Leaf small crop: " + (reply.Text ?? vm.Status));
            if (TkLivePart("T174: the Tk version reads Leaf's small picture"))
            {
                RunTkEditOcr(folder, "--small", smallPath, "--tesseract", executable);
                var tk = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "t174-tk-small.json")))!;
                SaveReadback("T174", ("leaf-small.png", smallPath), ("tk-result.json", Path.Combine(folder, "t174-tk-small.json")));
                string tkText = ((string?)tk["text"] ?? "").Trim();
                var tkCrop = tk["crop"]!.AsArray().Select(n => (int)n!).ToArray();
                Measurements["t174_tk_small_crop"] = tkCrop;
                Record("small-tk", [small], [tkText], [(int)tk["glyph_height"]!]);
                if (!tkCrop.SequenceEqual(new[] { crop.Width, crop.Height })) failures.Add("Tk small crop dimensions differ from Leaf");
                if (tkText != small) failures.Add("Tk small crop: " + tkText);
            }
            else
            {
                SameReadbackBytes("T174", "leaf-small.png", smallPath);
                var tk = JsonNode.Parse(ReadbackText("T174", "tk-result.json"))!;
                string tkText = ((string?)tk["text"] ?? "").Trim();
                var tkCrop = tk["crop"]!.AsArray().Select(n => (int)n!).ToArray();
                Measurements["t174_tk_small_crop"] = tkCrop;
                Record("small-tk", [small], [tkText], [(int)tk["glyph_height"]!]);
                if (!tkCrop.SequenceEqual(new[] { crop.Width, crop.Height })) failures.Add("Tk small crop dimensions differ from Leaf");
                if (tkText != small) failures.Add("Tk small crop: " + tkText);
            }
            Eq(0, Directory.GetFiles(host.SessionRoot!).Length, "real Tesseract session staging empty");
            True(failures.Count == 0, "exact fixed OCR output: " + string.Join("; ", failures));

            int InkHeight(int left, int top, int right, int bottom)
            {
                using var bitmap = SKBitmap.Decode(sentPng!);
                var rows = Enumerable.Range(top, bottom - top)
                    .Where(y => Enumerable.Range(left, right - left).Any(x => bitmap.GetPixel(x, y).Red < 240)).ToArray();
                return rows.Length == 0 ? 0 : rows[^1] - rows[0] + 1;
            }

            void Record(string name, string[] expected, string[] actual, int[] heights)
            {
                var hits = expected.Select(line => actual.Select(other => CommonSubsequenceLength(line, other)).DefaultIfEmpty().Max()).ToArray();
                var missed = expected.Select((line, i) => line.Length - hits[i]).ToArray();
                Measurements["t174_" + name] = new
                {
                    width = input.Width, height = input.Height, pngBytes, glyphHeightPx = heights, expected, actual, hits, missed,
                };
                if (_evidence is not null && name != "small-tk")
                {
                    Directory.CreateDirectory(_evidence);
                    File.WriteAllBytes(Path.Combine(_evidence, "t174-" + name + "-input.png"), sentPng!);
                }
                Console.WriteLine($"T174 {name}: {input.Width}x{input.Height}, glyph px {string.Join(",", heights)}, hits {string.Join(",", hits)}, misses {string.Join(",", missed)}, output [{string.Join(" / ", actual)}]");
            }
        }
        finally { Close(window, shell); }
    }

    private static void PrintOcrSample(string path, int width, int height,
        (string Text, SKTypeface Typeface, int Size, int X, int Y)[] lines, bool rotated, bool table)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        if (rotated)
        {
            canvas.Translate(0, height);
            canvas.RotateDegrees(-90);
        }
        if (table)
        {
            using var border = new SKPaint { Color = SKColors.Black, IsStroke = true, StrokeWidth = 1 };
            canvas.DrawRect(new SKRect(150, 200, 1100, 660), border);
            canvas.DrawLine(150, 429, 1100, 429, border);
        }
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        foreach (var line in lines)
        {
            using var font = new SKFont(line.Typeface, line.Size);
            canvas.DrawText(line.Text, line.X, line.Y, SKTextAlign.Left, font, paint);
        }
        canvas.Flush();
        using var file = File.Create(path);
        True(bitmap.Encode(file, SKEncodedImageFormat.Png, 100), "write fixed lossless OCR fixture");
    }

    private static int CommonSubsequenceLength(string expected, string actual)
    {
        var lengths = new int[actual.Length + 1];
        foreach (char value in expected)
        {
            int diagonal = 0;
            for (int i = 0; i < actual.Length; i++)
            {
                int previous = lengths[i + 1];
                lengths[i + 1] = value == actual[i] ? diagonal + 1 : Math.Max(lengths[i], previous);
                diagonal = previous;
            }
        }
        return lengths[^1];
    }
}
