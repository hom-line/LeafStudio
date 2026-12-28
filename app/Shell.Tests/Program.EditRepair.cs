using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using InputKey = Avalonia.Input.Key;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Edit;
using DuplexScanPDF.Shell.UI.Repair;
using DuplexScanPDF.Shell.UI.Workspace;
using SkiaSharp;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static readonly OcrBounds RepairTarget = new(.15, .275, .55, .385);
    private static readonly OcrBounds RepairAbove = new(.15, .19, .55, .24375);
    private static readonly OcrBounds RepairBelow = new(.15, .42, .55, .47375);
    private static readonly SKColor RepairPaper = new(207, 226, 190);

    private static string EditRepairText(string key) => ShellText.Get(ShellText.En, "edit.repair." + key);

    private static string DrawRepairPaper(string dir, string name, int width = 640, int height = 480, bool stripes = false)
    {
        string path = Path.Combine(dir, name);
        using var bmp = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(RepairPaper);
        using var ink = new SKPaint { Color = new SKColor(25, 42, 29) };
        foreach (var box in new[] { RepairAbove, RepairTarget, RepairBelow })
            for (int x = 0; x < 12; x++)
                canvas.DrawRect((float)(width * (box.Left + .015 + x * .019)), (float)(height * (box.Top + .012)),
                    (float)(width * .012), (float)(height * .033), ink);
        if (stripes)
            for (int x = (int)(width * RepairTarget.Left); x < width * RepairTarget.Right; x += 2)
                canvas.DrawRect(x, (float)(height * RepairTarget.Top) - 8, 1, 8, ink);
        using var file = File.Create(path);
        True(bmp.Encode(file, SKEncodedImageFormat.Png, 100), "write synthetic repair paper");
        return path;
    }

    private static OcrLine RepairLine(string value, OcrBounds box, int w = 640, int h = 480) =>
        new(value, [box.Left * w, box.Right * w, box.Right * w, box.Left * w],
            [box.Top * h, box.Top * h, box.Bottom * h, box.Bottom * h], .95);

    private static OcrResult RepairLines(string target = "OldWord", bool overlap = false) =>
        new(640, 480, [RepairLine("Above", overlap ? RepairAbove with { Bottom = .29 } : RepairAbove),
            RepairLine(target, RepairTarget), RepairLine("Below", RepairBelow)]);

    private static string MakeRepairPdf(DspEngineWorker engine, string dir, string name, string png, string? text, bool hidden = false)
    {
        var ops = new JsonArray();
        if (text is not null)
        {
            var op = new JsonObject { ["Kind"] = hidden ? "invisible" : "text", ["Text"] = text,
                ["Size"] = 14, ["X"] = 380, ["Y"] = 340 };
            if (hidden) op["Width"] = 100;
            else op["Color"] = new JsonArray(0, 0, 0, 1);
            ops.Add(op);
        }
        var list = new JsonArray(new JsonObject
        {
            ["Item"] = 0, ["Width"] = 480, ["Height"] = 360, ["Ops"] = ops,
        });
        string path = Path.Combine(dir, name);
        using var bitmap = SKBitmap.Decode(png);
        using var picture = SKImage.FromBitmap(bitmap);
        using var jpeg = picture.Encode(SKEncodedImageFormat.Jpeg, 100);
        engine.BuildPlan(new PdfPlan([new PdfPlanItem("jpeg", Data: jpeg.ToArray())], list), path);
        return path;
    }

    private static SKBitmap EditComposite(PageItem item, IReadOnlyList<PageObject> patches, Func<IPdfEngine?> engine, int side = 640)
    {
        using var image = PagePixels.ComposeForOcr(item, side, region: false, engine, () => null, new OcrImageBudget(), default, patches);
        using var png = new MemoryStream();
        PagePixels.EncodeOcrPng(image, png, side, default);
        return SKBitmap.Decode(png.ToArray());
    }

    private static void EqualRepairRegion(SKBitmap before, SKBitmap after, OcrBounds area)
    {
        var b = PagePatchRows.Project(area.Left, area.Top, area.Right, area.Bottom, before.Width, before.Height);
        for (int y = b.Y; y < b.Y + b.Height; y++)
        for (int x = b.X; x < b.X + b.Width; x++)
            Eq(before.GetPixel(x, y), after.GetPixel(x, y), $"neighbor RGBA at {x},{y}");
    }

    private static void T171EditRepairAndCorrection()
    {
        string dir = NewDir("edit-repair-e2e");
        string source = DrawRepairPaper(dir, "paper.png");
        string stripes = DrawRepairPaper(dir, "stripes.png", stripes: true);
        using var engine = Engine46c("edit-repair-e2e");
        string pdf = MakeRepairPdf(engine, dir, "mixed.pdf", source, "Original");
        var (window, shell, view, page) = OpenEdit(RealEngine(), NewDir("edit-repair-e2e-shell"));
        try
        {
            var vm = page.ViewModel;
            var fake = new RestoreOcrFake(OcrLabel("eng")) { Run = (_, _, _) => RepairLines() };
            vm.PageOcr = fake;
            foreach (var item in new[] { new PageItem("paper", "image", source), new PageItem("mixed", "pdf", pdf) })
            {
                LoadEditOcrPages(page, item);
                Wait(vm.RecognizePage());
                if (item.Kind == "image") Wait(vm.AcceptPageOcr());
                vm.SelectOcrLine(vm.VisibleOcrLines[1]);
                var draft = vm.DraftCorrection(false)!;
                using var before = EditComposite(item, [], () => engine);
                using var first = SettleEditOcr(vm.PreviewEditRepair(draft, EditCover.Repair, "NewWord")) ??
                    throw new InvalidOperationException("repair preview: " + vm.Status);
                Eq(item.Kind == "pdf", first.Warn, "original text warning on mixed PDF");
                Eq(0, vm.Document.Objects.Count, "preview has no document objects");
                True(vm.ApplyEditRepair(draft, first), "apply background and replacement");
                Eq(2, vm.Document.Objects.Count, "text and patch are committed");
                var patch = vm.Document.Objects[0];
                var text = vm.Document.Objects[1];
                True(patch.IsPatch && patch.Correction == text.Correction, "same correction on both objects");
                using var after = EditComposite(item, [patch], () => engine);
                EqualRepairRegion(before, after, RepairAbove);
                EqualRepairRegion(before, after, RepairBelow);
                True(before.GetPixel((int)(.17 * before.Width), (int)(.3 * before.Height)) !=
                    after.GetPixel((int)(.17 * before.Width), (int)(.3 * before.Height)), "target pixels changed");

                vm.Undo();
                Eq(0, vm.Document.Objects.Count, "one undo removes text and patch");
                if (item.Kind == "image") Eq(3, vm.AcceptedOcrLines.Count, "undo restores original checked lines");
                vm.Redo();
                Eq(2, vm.Document.Objects.Count, "one redo restores pair");
                if (item.Kind == "image") Eq("Above,Below", string.Join(',', vm.AcceptedOcrLines.Select(l => l.Text)), "corrected line absent from search layer");

                var edited = vm.VisibleOcrLines.Single(x => x.Text == "NewWord");
                vm.SelectOcrLine(edited);
                var again = vm.DraftCorrection(false)!;
                True(SettleEditOcr(vm.PreviewEditRepair(again, EditCover.Repair, "NewWord")) is null, "same correction is a no-op");
                using var second = SettleEditOcr(vm.PreviewEditRepair(again, EditCover.Repair, "NextWord")) ??
                    throw new InvalidOperationException("repeat repair preview: " + vm.Status);
                True(vm.ApplyEditRepair(again, second), "repeat correction");
                Eq(2, vm.Document.Objects.Count, "only one effective pair remains");
                Eq(text.Id, vm.Document.Objects[1].Id, "replacement identity preserved");
                Eq(text.Correction, vm.Document.Objects[1].Correction, "replacement line key stable");
                vm.Undo();
                Eq("NewWord", vm.Document.Objects[1].Text, "one undo restores previous correction");
                vm.Redo();
                Eq("NextWord", vm.Document.Objects[1].Text, "one redo restores updated correction");

                shell.Navigate(ShellViewModel.RepairKey);
                Pump(() => view.CurrentPage is RepairPage other && other.Canvas.PageShown);
                var shared = ((RepairPage)view.CurrentPage!).Canvas;
                var point = InWindow(shared, shared.ToView(.53, .36), window);
                Pump(() => true);
                using var frame = window.CaptureRenderedFrame();
                if (frame is null) throw new InvalidOperationException("② capture unavailable");
                using var png = new MemoryStream();
                frame.Save(png, PngBitmapEncoderOptions.Default);
                using var captured = SKBitmap.Decode(png.ToArray());
                var shown = captured.GetPixel((int)point.X, (int)point.Y);
                var expected = after.GetPixel((int)(.53 * after.Width), (int)(.36 * after.Height));
                True(Math.Abs(shown.Red - expected.Red) <= 2 && Math.Abs(shown.Green - expected.Green) <= 2 &&
                    Math.Abs(shown.Blue - expected.Blue) <= 2, "② draws the shared patch at its position");
                shell.Navigate(ShellViewModel.EditKey);
                Pump(() => view.CurrentPage is EditPage);
                page = (EditPage)view.CurrentPage!;
            }

            var box = RepairTarget;
            True(EditViewModel.FitsCorrectionInk(box, box with { Right = box.Right + 1.0 / 640 }, 640, 480), "1 px overflow allowed");
            True(!EditViewModel.FitsCorrectionInk(box, box with { Right = box.Right + 2.0 / 640 }, 640, 480), "2 px overflow rejected");
            using var face = TextOps.Typeface("Arial", "AAAA");
            using var font = new SKFont(face, 20);
            font.MeasureText("AAAA", out var ink);
            var measured = new OcrBounds(.15, .275, .15 + ink.Width / 640, .275 + ink.Height / 480);
            True(EditViewModel.FitsCorrectionInk(measured with { Right = measured.Right - 1.0 / 640 }, measured, 640, 480) &&
                !EditViewModel.FitsCorrectionInk(measured with { Right = measured.Right - 2.0 / 640 }, measured, 640, 480),
                "fixed font ink edge up to one pixel");

            LoadEditOcrPages(page, new PageItem("stripes", "image", stripes));
            Wait(vm.RecognizePage());
            vm.SelectOcrLine(vm.VisibleOcrLines[1]);
            var striped = vm.DraftCorrection(false)!;
            True(SettleEditOcr(vm.PreviewEditRepair(striped, EditCover.Repair, "KeptWord")) is null &&
                vm.Status == ShellText.Get(shell.Language, "edit.repair.fallback"), "quality refusal allows white fallback");
            True(!vm.Document.CanUndo && vm.Document.Objects.Count == 0, "rejected preview adds no history");
            using (var white = SettleEditOcr(vm.PreviewEditRepair(striped, EditCover.White, "KeptWord")))
            {
                True(white?.Text is { Text: "KeptWord", Background: "#FFFFFF" } && !vm.Document.CanUndo, "white fallback waits for confirmation");
                True(vm.ApplyEditRepair(striped, white!), "white fallback applies after confirmation");
            }

            LoadEditOcrPages(page, new PageItem("overlap", "image", source));
            fake.Run = (_, _, _) => RepairLines(overlap: true);
            Wait(vm.RecognizePage());
            vm.MarqueeMode = true;
            vm.CompleteOcrMarquee(.1, .15, .8, .5);
            True(vm.DraftCorrection(true) is null, "marquee intersecting several lines rejects");
            vm.SelectOcrLine(vm.VisibleOcrLines[1]);
            var overlap = vm.DraftCorrection(false)!;
            True(SettleEditOcr(vm.PreviewEditRepair(overlap, EditCover.Repair, "")) is null, "empty replacement rejected");
            True(SettleEditOcr(vm.PreviewEditRepair(overlap, EditCover.Repair, "Overlap")) is null, "neighbor partial overlap rejected");
            vm.CompleteOcrMarquee(.15, .275, .55, .385);
            True(SettleEditOcr(vm.PreviewEditRepair(overlap, EditCover.White, "Stale")) is null, "selection revision rejects old draft");
            True(!vm.Document.CanUndo && vm.Document.Objects.Count == 0, "refusals leave history and objects empty");

            fake.Run = (_, _, _) => RepairLines();
            foreach (var item in new[] { new PageItem("undo-paper", "image", source), new PageItem("undo-mixed", "pdf", pdf) })
                CheckUnfixedRepairHistory(page, item);
            CheckSameTextCover(page, source, shell.Language);
            CheckRepairInkInPane(page, source, fake, shell.Language);
        }
        finally { Close(window, shell); }
    }

    private static void CheckUnfixedRepairHistory(EditPage page, PageItem item)
    {
        var vm = page.ViewModel;
        LoadEditOcrPages(page, item);
        Wait(vm.RecognizePage());
        var original = vm.VisibleOcrLines.ToArray();
        Eq("Above,OldWord,Below", string.Join(',', original.Select(l => l.Text)), item.Kind + " original OCR lines");
        vm.SelectOcrLine(original[1]);
        var draft = vm.DraftCorrection(false)!;
        using var preview = SettleEditOcr(vm.PreviewEditRepair(draft, EditCover.Repair, "NewWord")) ??
            throw new InvalidOperationException(item.Kind + " unfixed preview: " + vm.Status);
        True(vm.ApplyEditRepair(draft, preview), item.Kind + " unfixed correction applies");
        Eq(0, vm.Document.OcrLayers.Count, "correction leaves this page without a fixed search layer");

        vm.Undo();
        True(vm.VisibleOcrLines.SequenceEqual(original), item.Kind + " undo restores unfixed text and bounds");
        True(!vm.CanUndo && vm.CanRedo, "one undo restores unedited page");
        vm.Redo();
        var redone = vm.VisibleOcrLines;
        True(redone.All(line => line.Text != "OldWord"), item.Kind + " redo removes the original corrected OCR line");
        True(redone.Where(line => line.Text != "NewWord").SequenceEqual(new[] { original[0], original[2] }),
            item.Kind + " redo keeps both uncorrected OCR lines and bounds");
        Eq("NewWord", redone.Single(line => line.Bounds == original[1].Bounds).Text, "replacement remains editable");
        Eq(0, vm.Document.OcrLayers.Count, "undo and redo restore unfixed results without adding a layer");
    }

    private static void CheckSameTextCover(EditPage page, string source, string language)
    {
        var vm = page.ViewModel;
        LoadEditOcrPages(page, new PageItem("same-text-cover", "image", source));
        Wait(vm.RecognizePage());
        vm.SelectOcrLine(vm.VisibleOcrLines[1]);
        var draft = vm.DraftCorrection(false)!;
        string text = draft.Correction!.OriginalText;

        True(SettleEditOcr(vm.PreviewEditRepair(draft, EditCover.None, text)) is null, "same text with no cover is a no-op");
        Eq(ShellText.Get(language, "edit.repair.no_change"), vm.Status, "same text and defaults explain the no-op");
        True(!vm.CanUndo && !vm.CanRedo && vm.Document.Objects.Count == 0, "no-op leaves history and objects empty");
        using var preview = SettleEditOcr(vm.PreviewEditRepair(draft, EditCover.Repair, text)) ??
            throw new InvalidOperationException("same text with background repair: " + vm.Status);
        True(preview.Patch is not null && preview.Text?.Text == text && !vm.CanUndo, "same text with repair previews before commit");
        True(vm.ApplyEditRepair(draft, preview) && vm.CanUndo && vm.Document.Objects.Count == 2,
            "same text with repair is a committed edit");
    }

    private static void CheckRepairInkInPane(EditPage page, string source, RestoreOcrFake fake, string language)
    {
        const int width = 640, height = 480, size = 20;
        const string family = "Microsoft JhengHei", replacement = "AA";
        var facts = ImageFactsReader.Read(source);
        double scale = TextOps.OverlayScale(facts.WidthPt, facts.HeightPt);
        int pw = (int)(facts.WidthPt * scale), ph = (int)(facts.HeightPt * scale);
        using var face = TextOps.Typeface(family, replacement);
        using var font = new SKFont(face, Math.Max(6, (int)(size * Math.Min(pw, ph) / 650.0))) { Edging = SKFontEdging.Antialias };
        font.MeasureText(replacement, out SKRect glyph);
        var vm = page.ViewModel;

        foreach (int overflow in new[] { 1, 2 })
        {
            // The white cover uses the export stamp. On this grid the rounded left edge is 128,
            // and the narrow stamp gives the glyph a 1 px inset.
            var bounds = new OcrBounds(128.0 / pw, 180.0 / ph, (129.0 + glyph.Right) / pw - (double)overflow / width, 240.0 / ph);
            var (x, y, w, h) = bounds.Centered;
            True(w * pw is >= 6 and < 55, "white stamp fixture uses the one-pixel inset");
            var text = new PageObject("ink-probe", "ink", "text", X: x, Y: y, W: w, H: h, Text: replacement,
                FontSize: size, FontFamily: family, Background: "#FFFFFF");
            var ink = EditViewModel.TextInkBounds(text, facts.WidthPt, facts.HeightPt);
            NearValue(overflow, (ink.Right - bounds.Right) * width, 1e-8, "exact right-side overflow in working pixels");
            True(ink.Left >= bounds.Left && ink.Top >= bounds.Top && ink.Bottom <= bounds.Bottom, "other glyph edges stay inside");

            fake.Run = (_, _, _) => new(width, height, [RepairLine("Old", bounds, width, height)]);
            LoadEditOcrPages(page, new PageItem($"ink-{overflow}", "image", source));
            Wait(vm.RecognizePage());
            var pane = Named<Control>(page, EditPage.OcrNames.Pane);
            if (!pane.IsVisible) Click(page, EditPage.OcrNames.Toggle);
            vm.SelectOcrLine(vm.VisibleOcrLines.Single());
            Click(page, EditPage.RepairNames.Replace);
            Named<ComboBox>(page, EditPage.RepairNames.Cover).SelectedIndex = 1;
            Named<TextBox>(page, EditPage.RepairNames.Text).Text = replacement;
            Named<NumericUpDown>(page, EditPage.RepairNames.Size).Value = size;
            Pump(() => true);
            Click(page, EditPage.RepairNames.Preview);
            var apply = Named<Button>(page, EditPage.RepairNames.Apply);
            if (overflow == 1)
            {
                string status = ShellText.Get(language, "edit.repair.preview");
                Pump(() => vm.EditRepairIdle && (apply.IsEffectivelyEnabled || vm.Status != status));
                True(apply.IsEffectivelyEnabled, "1 px preview enables Apply: " + vm.Status);
                True(!vm.CanUndo, "1 px preview has no history before Apply");
                Click(page, EditPage.RepairNames.Apply);
                Pump(() => vm.CanUndo);
                Eq(replacement, vm.Document.Objects.Single().Text, "1 px replacement applies through the pane");
            }
            else
            {
                string status = ShellText.Get(language, "edit.repair.fit");
                Pump(() => vm.EditRepairIdle && Named<TextBlock>(page, EditPage.Names.Status).Text == status);
                True(!apply.IsEffectivelyEnabled && !vm.CanUndo && !vm.CanRedo && vm.Document.Objects.Count == 0,
                    "2 px preview shows the fit warning, disables Apply, and preserves history");
            }
            Console.WriteLine($"  T171 replacement pane right-side glyph overflow: {(ink.Right - bounds.Right) * width:F2} px");
        }
    }

    private sealed class EditExportOcr : IOcrEngine
    {
        internal int Calls { get; private set; }
        public OcrResult Recognize(byte[] png, string languages)
        {
            Calls++;
            return new(640, 480, [RepairLine("Immediate", RepairAbove)]);
        }
    }

    private static void T172EditRepairExport()
    {
        string dir = NewDir("edit-repair-export");
        using var engine = Engine46c("edit-repair-export");
        string image = DrawRepairPaper(dir, "source.png");
        string scan = MakeRepairPdf(engine, dir, "scan.pdf", image, null);
        string hidden = MakeRepairPdf(engine, dir, "hidden.pdf", image, "ExistingHidden", hidden: true);
        string mixed = MakeRepairPdf(engine, dir, "mixed.pdf", image, "OriginalVector");
        string[] sourceFiles = [scan, hidden, mixed];
        byte[][] hashes = sourceFiles.Select(path => SHA256.HashData(File.ReadAllBytes(path))).ToArray();
        var items = new PageItem[]
        {
            new("scan", "pdf", scan), new("hidden", "pdf", hidden), new("mixed", "pdf", mixed),
            new("image", "image", image),
        };
        string T(string key) => ShellText.Get(ShellText.En, key);
        using var shared = new DuplexScanPDF.Shell.UI.Collection.CollectionViewModel(T, () => engine, () => null, () => null, null);
        using var repair = new RepairViewModel(shared, T, () => engine, () => null, () => null, null);
        using var vm = new EditViewModel(shared, repair, T);
        using var store = new PatchStore(Path.Combine(dir, "patches"));
        shared.Patches = store;
        var fake = new RestoreOcrFake(OcrLabel("chi_tra+eng")) { Run = (_, _, _) => RepairLines("OldWord") };
        vm.PageOcr = fake;
        vm.Document.Load(items, []);
        for (int i = 0; i < items.Length; i++)
        {
            vm.Document.SetCurrentPage(i + 1);
            Wait(vm.RecognizePage());
            Wait(vm.AcceptPageOcr());
            if (i is 1 or 2) Eq(T("edit.ocr.has_text"), vm.Status, "original hidden or native text blocked");
        }
        vm.SelectOcrLine(vm.VisibleOcrLines[1]);
        var chinese = vm.DraftCorrection(false)!;
        using (var preview = SettleEditOcr(vm.PreviewEditRepair(chinese, EditCover.White, "校對")))
            True(preview is not null && vm.ApplyEditRepair(chinese, preview), "traditional replacement uses white stamp");

        vm.Document.SetCurrentPage(3);
        vm.SelectOcrLine(vm.VisibleOcrLines[1]);
        var english = vm.DraftCorrection(false)!;
        using (var preview = SettleEditOcr(vm.PreviewEditRepair(english, EditCover.Repair, "Checked")))
            True(preview is not null && vm.ApplyEditRepair(english, preview), "native ASCII replacement above a patch");

        shared.SetOutput(dir, "export.pdf");
        Wait(vm.ExportEditedDocument());
        string output = shared.LastExport?.Path ?? throw new InvalidOperationException("missing actual output: " + shared.Status);
        Eq(string.Format(T("edit.ocr.export_skipped"),
            string.Join(" / ", new[] { 2, 3 }.Select(i => string.Format(T("edit.ocr.skipped_page"), i, T("edit.ocr.has_text"))))),
            vm.Status, "skip summary lists exact pages and reasons");
        string[] readback = Enumerable.Range(0, 4).Select(i => engine.PageText(output, i)).ToArray();
        Eq(1, Count(readback[0], "OldWord"), "one checked scan hit");
        Eq(1, Count(readback[1], "ExistingHidden"), "original OCR stays searchable");
        Eq(1, Count(readback[2], "OriginalVector"), "original native text stays searchable");
        Eq(1, Count(readback[2], "Checked"), "ASCII correction once");
        Eq(1, Count(readback[3], "校對"), "traditional correction once");
        Eq(0, Count(readback[3], "OldWord"), "old word absent from corrected search layer");
        True(engine.Render(scan, 0, 640, 480).Bgra.SequenceEqual(engine.Render(output, 0, 640, 480).Bgra), "hidden layer alone leaves every pixel unchanged");
        var before = engine.Render(mixed, 0, 640, 480);
        var after = engine.Render(output, 2, 640, 480);
        Eq(engine.PageObjects(mixed, 0).TextObjects + 1, engine.PageObjects(output, 2).TextObjects, "underlying vector text object kept");
        for (int y = 0; y < 480; y++)
        for (int x = 0; x < 640; x++)
        {
            if (x >= 94 && x <= 354 && y >= 130 && y <= 187) continue;
            True(before.Bgra.AsSpan(y * before.Stride + x * 4, 4).SequenceEqual(after.Bgra.AsSpan(y * after.Stride + x * 4, 4)),
                "mixed original pixels outside the repair and 1% placement tolerance");
        }
        for (int i = 0; i < sourceFiles.Length; i++)
            True(hashes[i].SequenceEqual(SHA256.HashData(File.ReadAllBytes(sourceFiles[i]))), "source PDF SHA-256 stays intact");

        var accepted = vm.Document.OcrLayers.ToDictionary(p => p.Key, p => p.Value.Result);
        var immediate = new EditExportOcr();
        var builder = new PlanBuilder(engine, ocr: immediate);
        var both = builder.Build(items, vm.Document.Objects, new ExportOptions(SearchableOcr: true, AcceptedOcr: accepted));
        Eq(0, immediate.Calls, "the two reviewed pages bypass fresh OCR and original text pages also skip it");
        builder.Build(items, vm.Document.Objects, new ExportOptions(SearchableOcr: true));
        Eq(2, immediate.Calls, "① alone recognizes untexted pages");
        builder.Build(items, vm.Document.Objects, new ExportOptions(SearchableOcr: true,
            AcceptedOcr: new Dictionary<string, OcrResult> { ["scan"] = accepted["scan"] }));
        Eq(3, immediate.Calls, "① with ③ runs for the remaining image page only");

        var scanOps = both.Plan.Pages[0]!["Ops"]!.AsArray();
        var position = scanOps.Single(o => (string?)o?["Text"] == "OldWord")!;
        NearValue(72, (double)position["X"]!, 1, "search plan X points");
        NearValue(360 * (.385 - .11 * .12), (double)position["Y"]!, 1, "search plan baseline points");
        NearValue(192, (double)position["Width"]!, 1, "search plan width points");
        var patchRect = both.Plan.Pages[2]!["Ops"]!.AsArray().Single(o => o?["PixelWidth"] is not null)!["Rect"]!.AsArray();
        NearValue(72, (double)patchRect[0]!, 3.6, "patch X: 1% of page short side");
        NearValue(.275 * 360, (double)patchRect[1]!, 3.6, "patch Y: 1% of page short side");
        True(both.Plan.Pages[2]!["Ops"]!.AsArray().Any(o => (string?)o?["Kind"] == "text" && (string?)o?["Text"] == "Checked"), "ASCII native text plan");
        var imageOps = both.Plan.Pages[3]!["Ops"]!.AsArray();
        True(imageOps.Any(o => (string?)o?["Kind"] == "image") &&
            imageOps.Any(o => (string?)o?["Kind"] == "invisible" && (string?)o?["Text"] == "校對"), "white stamp with one invisible traditional text operation");

        byte[] outputHash = SHA256.HashData(File.ReadAllBytes(output));
        Wait(vm.ExportEditedDocument());
        True(shared.LastExport?.Path != output && outputHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(output))), "second export leaves the existing file intact");
        Eq(2, Directory.GetFiles(dir, "export*.pdf").Length, "exactly two completed exports");
        Eq(0, Directory.GetFiles(dir, "*.tmp").Length, "no half-finished exports");
        Eq(4, engine.Inspect(output).Pages, "four pages in original order");
        foreach (int index in new[] { 0, 1, 2 })
        {
            var size = engine.Inspect(output).PageSizes[index];
            NearValue(480, size.Width, 1, "PDF width stays the same");
            NearValue(360, size.Height, 1, "PDF height stays the same");
        }

        // An independent reader's real hit geometry is recorded separately from plan coordinates.
        var points = RepairPdfWordBounds(output, dir, "OldWord", page: 1);
        Measurements["t172_search_hit"] = new { points.X, points.Y };
        NearValue(168, points.X, 3, "reader hit X center");
        // The invisible font's em box extends one font size upwards from the baseline.
        NearValue(360 * (.385 - .11 * .12 - .11 / 2), points.Y, 3, "reader hit Y center");
        CheckRepairSearchPositions(engine, dir, scan);
        CheckEditSearchLayerEligibility();

        static int Count(string text, string word) =>
            System.Text.RegularExpressions.Regex.Matches(text, System.Text.RegularExpressions.Regex.Escape(word)).Count;
    }

    private static void CheckRepairSearchPositions(DspEngineWorker engine, string dir, string scan)
    {
        string cropped = Path.Combine(dir, "crop-source.pdf");
        const string crop = """
            import fitz, sys
            with fitz.open(sys.argv[1]) as pdf:
                pdf[0].set_cropbox(fitz.Rect(40, 30, 440, 330))
                pdf.save(sys.argv[2])
            """;
        RunRepairReader(dir, crop, scan, cropped);
        foreach (var (name, source, rotation, width, height) in new[]
                 { ("rotated", scan, 90, 360, 480), ("crop", cropped, 0, 400, 300) })
        {
            const string keyword = "Readback";
            var item = new PageItem(name, "pdf", source, PageRotation: rotation);
            var box = new OcrBounds(.2, .25, .55, .35);
            var checkedText = new OcrResult(width, height, [RepairLine(keyword, box, width, height)]);
            var accepted = new ExportOptions(AcceptedOcr: new Dictionary<string, OcrResult> { [name] = checkedText });
            var export = new CollectionExporter(engine);
            var plan = export.Builder.Build([item], accepted).Plan;
            var line = plan.Pages[0]!["Ops"]!.AsArray().Single(o => (string?)o?["Text"] == keyword)!;
            double baseline = height * (.35 - .10 * .12);
            NearValue(.2 * width, (double)line["X"]!, 1, name + " plan X");
            NearValue(baseline, (double)line["Y"]!, 1, name + " plan baseline");
            NearValue(.35 * width, (double)line["Width"]!, 1, name + " plan width");
            string target = Path.Combine(dir, name + "-position.pdf");
            export.Export([item], accepted, target);
            var hit = RepairPdfWordBounds(target, dir, keyword, 1);
            Measurements["t172_" + name + "_search_hit"] = new { hit.X, hit.Y };
            NearValue(.375 * width, hit.X, 3, name + " reader hit X");
            NearValue(baseline - Math.Min(48, height * .10) / 2, hit.Y, 3, name + " reader hit Y");
            Eq(1, System.Text.RegularExpressions.Regex.Matches(engine.PageText(target, 0), keyword).Count, name + " one search hit");
        }
    }

    private static (double X, double Y) RepairPdfWordBounds(string pdf, string dir, string keyword, int page)
    {
        const string measure = """
            import sys
            try:
                import fitz
            except ImportError:
                sys.exit("BLOCKED_DEPENDENCY: PyMuPDF")
            with fitz.open(sys.argv[1]) as pdf:
                page = pdf[int(sys.argv[2]) - 1]
                hit, = page.search_for(sys.argv[3])
                hit *= page.rotation_matrix
                print((hit.x0 + hit.x1) / 2, (hit.y0 + hit.y1) / 2)
            """;
        string[] output = RunRepairReader(dir, measure, pdf, page.ToString(CultureInfo.InvariantCulture), keyword)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Eq(2, output.Length, "independent reader returned a pair of coordinates");
        return (double.Parse(output[0], CultureInfo.InvariantCulture), double.Parse(output[1], CultureInfo.InvariantCulture));
    }

    private static string RunRepairReader(string dir, string script, params string[] args)
    {
        var start = new ProcessStartInfo(Python()) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true };
        Isolate413b(start);
        foreach (string key in new[] { "APPDATA", "LOCALAPPDATA", "TEMP", "TMP" }) start.Environment[key] = dir;
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        foreach (string arg in Py413b(["-c", script, .. args])) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("BLOCKED_DEPENDENCY: Python PDF reader");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(20_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("independent PDF reader did not return");
        }
        Eq(0, process.ExitCode, "independent PDF reader: " + error.GetAwaiter().GetResult());
        return output.GetAwaiter().GetResult();
    }

    private static void CheckEditRepairAccessibility(Window window, EditPage page, RestoreOcrFake fake, ListBox list,
        List<string> announcements, string language)
    {
        var vm = page.ViewModel;
        string T(string key) => ShellText.Get(language, "edit.repair." + key);
        string dir = NewDir("edit-repair-access");
        string path = DrawRepairPaper(dir, "striped.png", stripes: true);
        LoadEditOcrPages(page, new PageItem("access-repair", "image", path));
        fake.Run = (_, _, _) => RepairLines();
        Wait(vm.RecognizePage());
        var ocr = Named<Button>(page, EditPage.OcrNames.Toggle);
        if (!Named<Control>(page, EditPage.OcrNames.Pane).IsVisible) Click(ocr);
        var row = (ListBoxItem)list.Items[1]!;
        Pump(() => TopLevel.GetTopLevel(row) is not null && row.IsEffectivelyVisible);
        True(row.Focus(), "recognized line takes keyboard focus");
        vm.SelectOcrLine(vm.VisibleOcrLines[1]);
        Press(window, InputKey.Enter, PhysicalKey.Enter);
        var field = Named<TextBox>(page, EditPage.RepairNames.Text);
        var original = Named<TextBox>(page, EditPage.RepairNames.Original);
        var size = Named<NumericUpDown>(page, EditPage.RepairNames.Size);
        var cover = Named<ComboBox>(page, EditPage.RepairNames.Cover);
        var preview = Named<Button>(page, EditPage.RepairNames.Preview);
        var apply = Named<Button>(page, EditPage.RepairNames.Apply);
        var pane = Named<Control>(page, EditPage.RepairNames.Pane);
        True(pane.IsVisible && field.IsFocused && original.IsReadOnly, "Enter opens the correction and focuses its input");
        Eq(T("replacement"), AutomationProperties.GetName(field), "replacement field accessible name");
        Eq(T("original"), AutomationProperties.GetName(original), "original field accessible name");
        Eq(T("preview"), (string)preview.Content!, "preview action accessible text");
        Eq(0, cover.SelectedIndex, "repair is the default cover");
        Press(window, InputKey.Tab, PhysicalKey.Tab);
        True(size.IsKeyboardFocusWithin, "replacement tabs to size");
        True(cover.Focus(), "cover keyboard focus");
        Press(window, InputKey.Tab, PhysicalKey.Tab);
        True(preview.IsFocused, "cover tabs to preview");

        field.Text = "Revised";
        Pump(() => true);
        int reject = announcements.Count;
        Click(preview);
        Pump(() => vm.EditRepairIdle && vm.Status == T("fallback"));
        Eq(string.Join('|', T("working"), T("fallback")), string.Join('|', announcements.Skip(reject)), "one start and one quality rejection");
        Eq("Revised", field.Text, "quality refusal retains typed text");
        True(!apply.IsEnabled, "rejected patch cannot apply");
        cover.SelectedIndex = 1;
        True(!apply.IsEnabled, "white cover is pending until preview");
        Click(preview);
        Pump(() => apply.IsEnabled);
        True(field.Focus(), "focus inside correction pane");
        Press(window, InputKey.Escape, PhysicalKey.Escape);
        True(!pane.IsVisible && list.IsKeyboardFocusWithin && !vm.Document.CanUndo, "Esc discards preview and restores line list focus");

        if (Named<Control>(page, EditPage.OcrNames.Pane).IsVisible) Click(ocr);
        string clean = DrawRepairPaper(dir, "paper.png");
        LoadEditOcrPages(page, new PageItem("access-repair-clean", "image", clean));
        vm.MarqueeMode = true;
        var b = RepairTarget;
        vm.CompleteOcrMarquee(b.Left, b.Top, b.Right, b.Bottom);
        True(page.Canvas.Focus(), "canvas returns to focus");
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        vm.RepairCandidateReady = _ => HoldOcrGate(entered, release);
        int cancel = announcements.Count;
        page.OpenRepairSelection(page.Canvas);
        try
        {
            try { Pump(() => entered.IsSet, 5); }
            catch (TimeoutException ex) { throw new InvalidOperationException("repair candidate gate: " + vm.Status, ex); }
            var cancelButton = Named<Button>(page, EditPage.RepairNames.Cancel);
            True(cancelButton.Focus(), "repair cancel is keyboard reachable");
            Press(window, InputKey.Escape, PhysicalKey.Escape);
            True(page.Canvas.IsFocused && !vm.CanRepairSelection, "cancellation restores trigger while cleaning up");
        }
        finally { release.Set(); }
        Pump(() => vm.EditRepairIdle);
        vm.RepairCandidateReady = null;
        Eq(string.Join('|', T("working"), T("cancel_waiting"), T("cancelled")), string.Join('|', announcements.Skip(cancel)),
            "repair start, cancellation and completion announced once");
        True(page.Canvas.IsFocused && !vm.Document.CanUndo, "cleanup keeps keyboard focus and no history");
    }

    private static void T175EditRepairBudget()
    {
        string dir = NewDir("edit-repair-budget");
        using var engine = Engine46c("edit-repair-budget");
        string small = DrawRepairPaper(dir, "small.png");
        var (window, shell, _, page) = OpenEdit(RealEngine(), NewDir("edit-repair-budget-shell"));
        try
        {
            var vm = page.ViewModel;
            var store = vm.Shared.Patches ?? throw new InvalidOperationException("missing session patch store");
            var smallPage = new PageItem("small", "image", small);
            LoadEditOcrPages(page, smallPage);
            vm.MarqueeMode = true;
            SelectTarget(vm);
            var draft = vm.DraftRepairSelection()!;
            long nextCost;
            using (var probe = SettleEditOcr(vm.PreviewEditRepair(draft, EditCover.Repair)))
            {
                True(probe?.Patch is not null, "measure actual candidate cost");
                nextCost = store.Find(probe!.Patch!.PatchAsset)!.Cost;
            }
            vm.Shared.CollectPatches();
            foreach (long over in new long[] { 0, 4 })
            {
                byte[] pixels = [(byte)(55 + over), 23, 16, 255];
                byte[] png = RepairPatchPicture.Encode(new(pixels, 1, 1));
                var filler = store.Put(png, 1, 1, vm.Document.ReferencedPatchAssets(), PatchStore.Limit - nextCost + over - 4);
                using var held = store.Hold([filler.Id, filler.Id]);
                Eq(filler.Cost, store.Cost([filler.Id, filler.Id]), "held and repeated ids counted once");
                var obj = new PageObject("filler", smallPage.Uid, "image", Path: filler.Path, X: .85, Y: .85, W: .02, H: .02)
                    { PatchAsset = filler.Id };
                vm.Document.AddObjects([obj]);
                vm.Undo();
                True(vm.Document.CanRedo, "redo holds one reference");
                var candidate = SettleEditOcr(vm.PreviewEditRepair(draft, EditCover.Repair));
                if (over == 0)
                {
                    using (candidate)
                    {
                        True(candidate is not null, "exact resident limit accepted");
                        Eq(PatchStore.Limit, store.Cost(vm.Document.ReferencedPatchAssets()), "exactly 32 MiB held with preview");
                        True(vm.ApplyEditRepair(draft, candidate!), "actual repair applies at exact limit");
                    }
                    True(!vm.Document.CanRedo, "successful edit clears redo");
                    vm.Undo();
                }
                else
                {
                    True(candidate is null && vm.Status == ShellText.Get(shell.Language, "edit.repair.patch_limit"), "4 bytes above limit refused before commit");
                    True(vm.Document.CanRedo && vm.Document.Objects.Count == 0, "over-budget preserves redo and current objects");
                }
                vm.Document.Load([smallPage], []);
                held.Dispose();
                vm.Shared.CollectPatches();
                Eq(0, store.Count, "collected after history and holds are released");
                SelectTarget(vm);
                draft = vm.DraftRepairSelection()!;
            }

            var runs = new List<object>();
            foreach (var (width, height) in new[] { (4000, 3000), (4900, 4000) })
            {
                string source = DrawRepairPaper(dir, $"paper-{width}.png", width, height);
                int calls = 0;
                var fake = new RestoreOcrFake(OcrLabel("eng")) { Run = (_, _, _) => { calls++; return RepairLines(); } };
                vm.PageOcr = fake;
                var item = new PageItem("perf", "image", source);
                var gaps = new List<double>();
                var delays = new List<double>();
                for (int trial = -1; trial < 5; trial++)
                {
                    LoadEditOcrPages(page, item);
                    SelectTarget(vm);
                    var overall = new RestoreHeartbeat();
                    var chrono = Stopwatch.StartNew();
                    int oldCalls = calls;
                    Wait(vm.RecognizePage());
                    Eq(oldCalls + 1, calls, "one request after prep");
                    double ocr = chrono.Elapsed.TotalMilliseconds;
                    var area = vm.DraftRepairSelection()!;
                    using var preview = SettleEditOcr(vm.PreviewEditRepair(area, EditCover.Repair));
                    True(preview is not null && vm.ApplyEditRepair(area, preview), "large preview and apply: " + vm.Status);
                    double repairMs = chrono.Elapsed.TotalMilliseconds - ocr;
                    long work = vm.EditRepairPeakBytes;
                    True(work is > 0 and <= EditViewModel.RepairWorkLimit, "work within 64 MiB");
                    vm.Shared.SetOutput(dir, $"perf-{width}-{trial}.pdf");
                    Wait(vm.ExportEditedDocument());
                    True(vm.Shared.LastExport?.Path.EndsWith($"perf-{width}-{trial}.pdf", StringComparison.OrdinalIgnoreCase) == true,
                        "large synthetic page export");
                    double export = chrono.Elapsed.TotalMilliseconds - ocr - repairMs;
                    vm.Undo();
                    SelectTarget(vm);
                    using var ready = new ManualResetEventSlim();
                    using var release = new ManualResetEventSlim();
                    vm.RepairCandidateReady = _ => HoldOcrGate(ready, release);
                    var running = vm.PreviewEditRepair(vm.DraftRepairSelection()!, EditCover.Repair);
                    try
                    {
                        Pump(() => ready.IsSet);
                        True(vm.ActiveRepairWorkBytes > 0 && vm.CancelEditRepair() && !vm.CanRecognize && !vm.CanRepairSelection,
                            "work held and both entries disabled during cancel cleanup");
                    }
                    finally { release.Set(); }
                    True(SettleEditOcr(running) is null && vm.CanRepairSelection && vm.CanRecognize && vm.ActiveRepairWorkBytes == 0,
                        "cancel leaves no candidate and releases work");
                    vm.RepairCandidateReady = null;
                    Eq(0, vm.Document.Objects.Count, "cancel leaves current page unchanged");
                    double cancelMs = chrono.Elapsed.TotalMilliseconds - ocr - repairMs - export;
                    var (gap, delay) = overall.Stop();
                    True(gap < 1500 && delay < 1500, "dispatcher below 1.5 s throughout the run");
                    if (trial < 0) continue;
                    gaps.Add(gap);
                    delays.Add(delay);
                    runs.Add(new { width, height, trial = trial + 1, ocr, repairMs, export, cancelMs, gap, delay, work });
                }
                Measurements[$"t175_{width}_median"] = new { gap = gaps.Order().ElementAt(2), delay = delays.Order().ElementAt(2) };
                LoadEditOcrPages(page, item);
                vm.CompleteOcrMarquee(0, 0, 1, 1);
                var tooLarge = vm.DraftRepairSelection()!;
                True(SettleEditOcr(vm.PreviewEditRepair(tooLarge, EditCover.Repair)) is null && !vm.Document.CanUndo &&
                    vm.Status == ShellText.Get(shell.Language, "edit.ocr.limit") && vm.ActiveRepairWorkBytes == 0,
                    "over-budget workspace returns without publishing a repair");
                int beforeFailedPrep = calls;
                vm.WriteRecognitionPng = (_, _, _, _) => throw new OcrImageLimitException();
                Wait(vm.RecognizePage());
                vm.WriteRecognitionPng = null;
                Eq(beforeFailedPrep, calls, "failed preparation sends no OCR");
            }
            Measurements["t175_runs"] = runs;
            using var process = Process.GetCurrentProcess();
            process.Refresh();
            Measurements["t175_process_peak_bytes"] = process.PeakWorkingSet64;
        }
        finally { Close(window, shell); }

        static void SelectTarget(EditViewModel vm)
        {
            vm.MarqueeMode = true;
            var b = RepairTarget;
            vm.CompleteOcrMarquee(b.Left, b.Top, b.Right, b.Bottom);
        }
    }
}
