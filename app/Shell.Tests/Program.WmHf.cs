using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Collection;
using SkiaSharp;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.3c1 T47-T48 (S4_3C_WM_SIGN_SPEC 6.2): ①'s watermark and header / footer rows, their settings panels
/// with the preview of the selected page, the settings kept by the shell, and the export with both, on synthetic
/// pictures and a synthetic PDF (no user data). Written by Claude before the panels; the implementing branch
/// (codex/s4.3c1-ui) does not change these.</summary>
internal static partial class Program
{
    private static T Find<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(x => x.Name == name)
        ?? throw new InvalidOperationException($"no {typeof(T).Name} {name}");

    /// <summary>The picture's pixels as BGRA (premultiplied; the pages compared are opaque).</summary>
    private static SKBitmap Pixels(Avalonia.Media.Imaging.Bitmap bitmap)
    {
        int w = bitmap.PixelSize.Width, h = bitmap.PixelSize.Height;
        var result = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        bitmap.CopyPixels(new Avalonia.PixelRect(0, 0, w, h), result.GetPixels(), w * h * 4, w * 4);
        return result;
    }

    /// <summary>Mean absolute channel difference of two equal-size pictures inside a rectangle given as shares of
    /// the width and height.</summary>
    private static double MeanDiff(SKBitmap a, SKBitmap b, double x0, double y0, double x1, double y1)
    {
        Eq((a.Width, a.Height), (b.Width, b.Height), "preview sizes");
        int ax = (int)(a.Width * x0), ay = (int)(a.Height * y0), bx = (int)(a.Width * x1), by = (int)(a.Height * y1);
        double sum = 0;
        long n = 0;
        for (int y = ay; y < by; y++)
            for (int x = ax; x < bx; x++)
            {
                var p = a.GetPixel(x, y);
                var q = b.GetPixel(x, y);
                sum += Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue);
                n += 3;
            }
        return n == 0 ? 0 : sum / n;
    }

    /// <summary>T47: the export area's two rows (check box, settings button, summary) and the summaries; the
    /// watermark panel (picture, colour, opacity, angle, size, preview) and the header / footer panel (six places,
    /// size, margin, pages, first page, page numbers, preview) store through the view model only on OK; the
    /// previews show the watermark in the middle and the page number at the bottom; the settings are there again
    /// after the shell is opened again; English summaries.</summary>
    private static void T47WmHfSettings()
    {
        string dir = NewDir("wmhf47"), shell = NewDir("wmhf47-shell");
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 3, pdf: true);
        var (window, vm, view, page) = OpenCollection(engine, shell);
        try
        {
            var c = page.ViewModel;
            Wait(c.SetFolder(dir));
            Eq(5, c.Pages.Count, "3 pictures and 2 PDF pages");
            c.Select(0);
            Pump(() => true);

            // ---- the view model alone
            True(!c.Watermark.Enabled && c.Watermark.ImagePath == "" && c.Watermark.Opacity == 18 && c.Watermark.SizePercent == 39,
                "watermark off by default, built-in picture, Tk defaults");
            True(File.Exists(c.BuiltInWatermark), "built-in Leaf watermark next to the program: " + c.BuiltInWatermark);
            Eq(c.BuiltInWatermark, c.WatermarkForExport.ImagePath, "the built-in picture is filled in for the export");
            Eq("未啟用", c.WatermarkSummary, "watermark summary when off");
            Eq(DuplexScanPDF.Collection.HeaderFooter.Summary(HeaderFooterConfig.Off), c.HeaderFooterSummary, "header / footer summary when off");
            var (bad, badError) = c.MakeHeaderFooter(new Dictionary<string, string> { ["bottom-center"] = "x" }, 40, 28, false, "all");
            True(bad is null && badError.Length > 0, "a size above 36 pt is refused: " + badError);
            var (none, _) = c.MakeHeaderFooter(new Dictionary<string, string> { ["top-left"] = "  " }, 10, 28, false, "all");
            True(none is { Enabled: false } && none.Texts.Count == 0, "blank places are dropped and leave it off");

            // previews: plain, with the watermark, with the page number
            var plainPreview = c.Preview(0, new WatermarkConfig(), HeaderFooterConfig.Off);
            Wait(plainPreview);
            True(plainPreview.Result.Picture is not null, "plain preview: " + plainPreview.Result.Problem);
            var wmPreview = c.Preview(0, new WatermarkConfig(true, "", "color", 60, 0, 60), HeaderFooterConfig.Off);
            Wait(wmPreview);
            True(wmPreview.Result.Picture is not null, "watermark preview: " + wmPreview.Result.Problem);
            var numbers = new HeaderFooterConfig(true, new Dictionary<string, string> { ["bottom-center"] = HeaderFooterPanel.PageNumberTemplate }, 24);
            var hfPreview = c.Preview(0, new WatermarkConfig(), numbers);
            Wait(hfPreview);
            True(hfPreview.Result.Picture is not null, "header / footer preview: " + hfPreview.Result.Problem);
            using (var plain = Pixels(plainPreview.Result.Picture!))
            using (var marked = Pixels(wmPreview.Result.Picture!))
            using (var numbered = Pixels(hfPreview.Result.Picture!))
            {
                double middle = MeanDiff(plain, marked, .35, .35, .65, .65);
                True(middle > 3, $"the watermark shows in the middle of the preview (mean difference {middle:0.00})");
                double bottom = MeanDiff(plain, numbered, .3, .85, .7, 1);
                double top = MeanDiff(plain, numbered, 0, 0, 1, .5);
                True(bottom > 0.5 && top < 0.01, $"the page number shows at the bottom only (bottom {bottom:0.000}, top {top:0.000})");
            }
            var missing = c.Preview(0, new WatermarkConfig(true, Path.Combine(dir, "no such picture.png")), HeaderFooterConfig.Off);
            Wait(missing);
            True(missing.Result.Picture is null && missing.Result.Problem.Contains("no such picture.png", StringComparison.Ordinal),
                "a missing watermark picture is explained: " + missing.Result.Problem);

            // spec 6.3: a preview update (watermark and a Chinese header / footer on a PDF page) <= 0.3 s, median of 5
            int pdfIndex = c.Pages.ToList().FindIndex(p => p.Kind == "pdf");
            var full = new HeaderFooterConfig(true, new Dictionary<string, string> { ["top-left"] = "機密文件 {fileName}", ["bottom-center"] = HeaderFooterPanel.PageNumberTemplate });
            Wait(c.Preview(pdfIndex, new WatermarkConfig(true, "", "color", 30, 30, 50), full));      // first use: fonts, caches
            var times = new List<double>();
            for (int i = 0; i < 5; i++)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var t = c.Preview(pdfIndex, new WatermarkConfig(true, "", "color", 30 + i, 30, 50), full);
                Wait(t);
                times.Add(sw.Elapsed.TotalSeconds);
                True(t.Result.Picture is not null, "timed preview: " + t.Result.Problem);
                t.Result.Picture!.Dispose();
            }
            double median = times.Order().ElementAt(2);
            Measurements["t47_preview_median_s"] = Math.Round(median, 3);
            True(median <= 0.3, $"preview update median {median:0.000} s (<= 0.3 s)");

            // ---- the rows
            foreach (string name in new[]
                     {
                         CollectionPage.Names.WatermarkEnabled, CollectionPage.Names.WatermarkSettings, CollectionPage.Names.WatermarkSummary,
                         CollectionPage.Names.HeaderFooterEnabled, CollectionPage.Names.HeaderFooterSettings, CollectionPage.Names.HeaderFooterSummary,
                     })
                True(page.GetVisualDescendants().OfType<Control>().Any(x => x.Name == name), "control " + name);
            var wmCheck = Find<CheckBox>(page, CollectionPage.Names.WatermarkEnabled);
            var wmSummary = Find<TextBlock>(page, CollectionPage.Names.WatermarkSummary);
            True(wmCheck.IsChecked != true, "watermark check box off");
            Eq(c.WatermarkSummary, wmSummary.Text, "watermark summary shown");
            wmCheck.IsChecked = true;
            Pump(() => true);
            True(c.Watermark.Enabled, "ticking the box switches the watermark on");
            Eq(c.WatermarkSummary, wmSummary.Text, "summary follows");
            True(wmSummary.Text!.Contains("內建淡藍 LOGO", StringComparison.Ordinal) && wmSummary.Text.Contains("18%", StringComparison.Ordinal),
                "summary names the built-in picture and the opacity: " + wmSummary.Text);

            // ---- the watermark panel
            var wmPanel = page.GetVisualDescendants().OfType<WatermarkPanel>().Single();
            True(!wmPanel.IsVisible, "watermark panel closed at first");
            Click(page, CollectionPage.Names.WatermarkSettings);
            Pump(() => wmPanel.IsVisible);
            Wait(wmPanel.Pending);
            True(wmPanel.IsVisible, "settings button opens the panel");
            foreach (string name in new[]
                     {
                         WatermarkPanel.Names.Title, WatermarkPanel.Names.Source, WatermarkPanel.Names.ChooseImage, WatermarkPanel.Names.DefaultImage,
                         WatermarkPanel.Names.Color, WatermarkPanel.Names.Gray, WatermarkPanel.Names.Opacity, WatermarkPanel.Names.Angle,
                         WatermarkPanel.Names.Size, WatermarkPanel.Names.Preview, WatermarkPanel.Names.Ok, WatermarkPanel.Names.Cancel,
                     })
                True(wmPanel.GetVisualDescendants().OfType<Control>().Any(x => x.Name == name), "watermark panel control " + name);
            Eq("內建淡藍 LOGO", Find<TextBlock>(wmPanel, WatermarkPanel.Names.Source).Text, "source names the built-in picture");
            True(Find<Image>(wmPanel, WatermarkPanel.Names.Preview).Source is not null, "the panel shows a preview");
            Find<NumericUpDown>(wmPanel, WatermarkPanel.Names.Opacity).Value = 40;
            Find<NumericUpDown>(wmPanel, WatermarkPanel.Names.Angle).Value = 30;
            Find<NumericUpDown>(wmPanel, WatermarkPanel.Names.Size).Value = 50;
            Find<RadioButton>(wmPanel, WatermarkPanel.Names.Gray).IsChecked = true;
            Pump(() => true);
            Wait(wmPanel.Pending);
            Eq((40, 30, 50, "gray"), (wmPanel.Editing.Opacity, wmPanel.Editing.Angle, wmPanel.Editing.SizePercent, wmPanel.Editing.ColorMode), "panel edits");
            Eq(18, c.Watermark.Opacity, "nothing stored before OK");
            string picture = Path.Combine(dir, "scan_2.png");
            Wait(wmPanel.SetImage(picture));
            Eq("scan_2.png", Find<TextBlock>(wmPanel, WatermarkPanel.Names.Source).Text, "source names the chosen picture");
            Click(wmPanel, WatermarkPanel.Names.DefaultImage);
            Wait(wmPanel.Pending);
            Eq("", wmPanel.Editing.ImagePath, "back to the built-in picture");
            Click(wmPanel, WatermarkPanel.Names.Cancel);
            True(!wmPanel.IsVisible && c.Watermark.Opacity == 18, "cancel closes without storing");
            Click(page, CollectionPage.Names.WatermarkSettings);
            Pump(() => wmPanel.IsVisible);
            Wait(wmPanel.Pending);
            Eq(18, (int)(Find<NumericUpDown>(wmPanel, WatermarkPanel.Names.Opacity).Value ?? -1), "opened again with the stored value");
            Find<NumericUpDown>(wmPanel, WatermarkPanel.Names.Opacity).Value = 40;
            Find<RadioButton>(wmPanel, WatermarkPanel.Names.Gray).IsChecked = true;
            Pump(() => true);
            Click(wmPanel, WatermarkPanel.Names.Ok);
            True(!wmPanel.IsVisible, "OK closes the panel");
            Eq((true, 40, "gray"), (c.Watermark.Enabled, c.Watermark.Opacity, c.Watermark.ColorMode), "OK stores and keeps it on");
            Eq(c.WatermarkSummary, wmSummary.Text, "summary after OK");
            True(wmSummary.Text!.Contains("40%", StringComparison.Ordinal) && wmSummary.Text.Contains("黑白", StringComparison.Ordinal), "summary shows the new values: " + wmSummary.Text);

            // ---- the header / footer panel
            var hfCheck = Find<CheckBox>(page, CollectionPage.Names.HeaderFooterEnabled);
            var hfSummary = Find<TextBlock>(page, CollectionPage.Names.HeaderFooterSummary);
            Eq(c.HeaderFooterSummary, hfSummary.Text, "header / footer summary shown");
            hfCheck.IsChecked = true;
            Pump(() => true);
            True(c.HeaderFooter.Enabled, "ticking the box switches it on");
            Eq("尚未設定文字，請按「設定…」。", hfSummary.Text, "on without text");
            var hfPanel = page.GetVisualDescendants().OfType<HeaderFooterPanel>().Single();
            True(!hfPanel.IsVisible, "header / footer panel closed at first");
            Click(page, CollectionPage.Names.HeaderFooterSettings);
            Pump(() => hfPanel.IsVisible);
            Wait(hfPanel.Pending);
            foreach (string place in DuplexScanPDF.Collection.HeaderFooter.Positions)
                True(hfPanel.GetVisualDescendants().OfType<TextBox>().Any(x => x.Name == HeaderFooterPanel.Names.TextPrefix + place), "text box for " + place);
            foreach (string name in new[]
                     {
                         HeaderFooterPanel.Names.Title, HeaderFooterPanel.Names.Intro, HeaderFooterPanel.Names.Size, HeaderFooterPanel.Names.Margin,
                         HeaderFooterPanel.Names.Pages, HeaderFooterPanel.Names.SkipFirst, HeaderFooterPanel.Names.PageNumbers, HeaderFooterPanel.Names.Preview,
                         HeaderFooterPanel.Names.Ok, HeaderFooterPanel.Names.Cancel,
                     })
                True(hfPanel.GetVisualDescendants().OfType<Control>().Any(x => x.Name == name), "header / footer panel control " + name);
            Click(hfPanel, HeaderFooterPanel.Names.PageNumbers);
            Eq(HeaderFooterPanel.PageNumberTemplate, Find<TextBox>(hfPanel, HeaderFooterPanel.Names.TextPrefix + "bottom-center").Text, "page numbers button");
            Find<TextBox>(hfPanel, HeaderFooterPanel.Names.TextPrefix + "top-left").Text = "機密文件 {fileName}";
            Find<NumericUpDown>(hfPanel, HeaderFooterPanel.Names.Size).Value = 12;
            Find<CheckBox>(hfPanel, HeaderFooterPanel.Names.SkipFirst).IsChecked = true;
            Find<ComboBox>(hfPanel, HeaderFooterPanel.Names.Pages).SelectedIndex = DuplexScanPDF.Collection.HeaderFooter.PageSets.ToList().IndexOf("odd");
            Pump(() => true);
            Wait(hfPanel.Pending);
            True(Find<Image>(hfPanel, HeaderFooterPanel.Names.Preview).Source is not null, "the panel shows a preview");
            True(c.HeaderFooter.Texts.Count == 0, "nothing stored before OK");
            Click(hfPanel, HeaderFooterPanel.Names.Ok);
            True(!hfPanel.IsVisible, "OK closes the panel");
            var hf = c.HeaderFooter;
            Eq((true, 12.0, true, "odd"), (hf.Enabled, hf.Size, hf.SkipFirst, hf.Pages), "OK stores size, first page, pages");
            Eq("機密文件 {fileName}|" + HeaderFooterPanel.PageNumberTemplate, hf.Texts["top-left"] + "|" + hf.Texts["bottom-center"], "OK stores the texts");
            Eq(c.HeaderFooterSummary, hfSummary.Text, "summary after OK");
            Eq(DuplexScanPDF.Collection.HeaderFooter.Summary(hf), hfSummary.Text, "the Tk version's summary");
            hfCheck.IsChecked = false;
            Pump(() => true);
            True(!c.HeaderFooter.Enabled && c.HeaderFooter.Texts.Count == 2, "unticking keeps the texts");
            hfCheck.IsChecked = true;
            Pump(() => true);

            // English summaries
            vm.SetLanguage(ShellText.En);
            Pump(() => true);
            var pageEn = (CollectionPage)view.CurrentPage!;
            Eq(DuplexScanPDF.Collection.HeaderFooter.Summary(c.HeaderFooter, english: true), Find<TextBlock>(pageEn, CollectionPage.Names.HeaderFooterSummary).Text, "English header / footer summary");
            True(Find<TextBlock>(pageEn, CollectionPage.Names.WatermarkSummary).Text!.Contains("Black and white", StringComparison.Ordinal), "English watermark summary");
            vm.SetLanguage(ShellText.Zh);
            Pump(() => true);
        }
        finally { Close(window, vm); }

        // remembered by the shell
        var (window2, vm2, _, page2) = OpenCollection(engine, shell);
        try
        {
            var c = page2.ViewModel;
            Pump(() => !c.Busy, 60);
            Eq((true, 40, "gray", ""), (c.Watermark.Enabled, c.Watermark.Opacity, c.Watermark.ColorMode, c.Watermark.ImagePath), "watermark remembered");
            Eq((true, 12.0, "odd", 2), (c.HeaderFooter.Enabled, c.HeaderFooter.Size, c.HeaderFooter.Pages, c.HeaderFooter.Texts.Count), "header / footer remembered");
            True(Find<CheckBox>(page2, CollectionPage.Names.WatermarkEnabled).IsChecked == true
                 && Find<CheckBox>(page2, CollectionPage.Names.HeaderFooterEnabled).IsChecked == true, "check boxes show the remembered state");
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(shell, "collection.json")))!;
            True(json["Watermark"] is not null && json["HeaderFooter"] is not null, "kept in the shell's collection.json");
        }
        finally { Close(window2, vm2); engine.Dispose(); }
    }

    /// <summary>T48: the export with the watermark and the header / footer: page count, page numbers and a Chinese
    /// header found in the text layer on every page, the PDF page's own text still there; a missing watermark picture
    /// stops the export with its name and leaves no file.</summary>
    private static void T48WmHfExport()
    {
        string dir = NewDir("wmhf48"), outDir = NewDir("wmhf48-out"), shell = NewDir("wmhf48-shell");
        var engine = RealEngine();
        var sources = CollectionSources(dir, engine, pictures: 3, pdf: true);
        var before = sources.ToDictionary(s => s, Sha);
        var (window, vm, _, page) = OpenCollection(engine, shell);
        try
        {
            var c = page.ViewModel;
            Wait(c.SetFolder(dir));
            Wait(c.SetOrder(CollectionOrder.Direct));
            Eq(5, c.Pages.Count, "3 pictures and 2 PDF pages");
            var pdfPage = c.Pages.First(p => p.Kind == "pdf");
            string pdfText = engine.Get()!.PageText(pdfPage.Path, pdfPage.PdfPage);

            c.SetWatermark(new WatermarkConfig(true));
            c.SetHeaderFooter(new HeaderFooterConfig(true, new Dictionary<string, string>
            {
                ["top-right"] = "機密文件", ["bottom-center"] = HeaderFooterPanel.PageNumberTemplate, ["bottom-left"] = "{fileName}",
            }));
            Pump(() => true);
            Eq(c.WatermarkSummary, Find<TextBlock>(page, CollectionPage.Names.WatermarkSummary).Text, "rows follow settings made in the view model");
            True(Find<CheckBox>(page, CollectionPage.Names.HeaderFooterEnabled).IsChecked == true, "header / footer box follows the view model");

            c.SetOutput(outDir, "wmhf.pdf");
            Wait(c.Export());
            True(c.LastExport is not null, "exported: " + c.Status);
            var facts = engine.Get()!.Inspect(c.LastExport!.Path);
            Eq(5, facts.Pages, "page count");
            Eq(5, c.LastExport.Metrics.HeaderFooterPages, "header / footer on every page");
            for (int i = 0; i < 5; i++)
            {
                string text = engine.Get()!.PageText(c.LastExport.Path, i);
                True(text.Contains($"{i + 1} / 5", StringComparison.Ordinal), $"page {i + 1}: page number in the text layer");
                True(text.Contains("機密文件", StringComparison.Ordinal), $"page {i + 1}: Chinese header searchable");
                True(text.Contains("wmhf.pdf", StringComparison.Ordinal), $"page {i + 1}: {{fileName}} is the output's name");
            }
            int at = c.Pages.ToList().IndexOf(pdfPage);
            string firstWords = string.Join(" ", pdfText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(3));
            True(firstWords.Length == 0 || engine.Get()!.PageText(c.LastExport.Path, at).Contains(firstWords.Split(' ')[0], StringComparison.Ordinal),
                "the PDF page keeps its own text");
            foreach (var (path, sha) in before) Eq(sha, Sha(path), "source unchanged: " + Path.GetFileName(path));

            // a missing watermark picture: stopped before anything is written
            string gone = Path.Combine(dir, "watermark gone.png");
            c.SetWatermark(new WatermarkConfig(true, gone));
            Pump(() => true);
            var files = Directory.GetFiles(outDir).Order(StringComparer.Ordinal).ToArray();
            c.SetOutput(outDir, "missing.pdf");
            Wait(c.Export());
            True(c.Status.Contains("watermark gone.png", StringComparison.Ordinal) && c.Status.Contains("找不到浮水印圖片", StringComparison.Ordinal),
                "the status names the missing picture: " + c.Status);
            Eq(string.Join(",", files), string.Join(",", Directory.GetFiles(outDir).Order(StringComparer.Ordinal)), "no file left");
            True(Find<TextBlock>(page, CollectionPage.Names.Status).Text!.Contains("watermark gone.png", StringComparison.Ordinal), "shown on the page");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }
}
