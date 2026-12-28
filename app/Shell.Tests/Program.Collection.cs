using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Restore;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.1 T21-T23 (S4_1_COLLECTION_SPEC 7.3): the ① collection page in the real shell.
/// Written by Claude before the page; the implementing branch does not change these.</summary>
internal static partial class Program
{
    private static (Window Window, ShellViewModel Vm, ShellView View, CollectionPage Page) OpenCollection(EngineHost engine, string shellData,
        DuplexScanPDF.Shell.UI.Records.AppRecords? records = null)
    {
        var notes = NotesEnv([], out _);
        notes = new NotesEnvironment
        {
            DataDirectory = notes.DataDirectory, Engine = engine, Recordings = notes.Recordings, LegacyRootsFile = null, DefaultRoot = notes.DefaultRoot,
        };
        var (window, vm, view) = Open(Services(notes, shellData, records: records));
        vm.Navigate(ShellViewModel.CollectionKey);
        Pump(() => true);
        var page = view.CurrentPage as CollectionPage ?? throw new InvalidOperationException("collection page not shown: " + view.CurrentPage?.Name);
        return (window, vm, view, page);
    }

    /// <summary>Synthetic pictures (no user data) named so that natural order differs from plain text order, and
    /// optionally a two-page PDF made by the real engine.</summary>
    private static List<string> CollectionSources(string dir, EngineHost engine, int pictures, bool pdf, int width = 500, int height = 700, bool jpeg = false)
    {
        var made = new List<string>();
        var pdfPages = new List<RgbaImage>();
        for (int i = 1; i <= pictures; i++)
        {
            var scene = Synthetic.Make(i, width, height);
            string path = Path.Combine(dir, $"scan_{i}." + (jpeg ? "jpg" : "png"));
            using (var f = File.Create(path))
            {
                if (jpeg) ImageIo.EncodeJpeg(scene.Image, f);
                else ImageIo.EncodePng(scene.Image, f);
            }
            made.Add(path);
            if (pdfPages.Count < 2) pdfPages.Add(scene.Image);
        }
        if (pdf)
        {
            var (path, _) = RestoreExport.SavePdf(engine.Get() ?? throw new InvalidOperationException(engine.Problem), pdfPages, dir, "scan_100");
            made.Add(path);
        }
        return made;
    }

    private static string Names(IEnumerable<PageItem> pages) => string.Join(",", pages.Select(p => Path.GetFileNameWithoutExtension(p.Path) + (p.Kind == "pdf" ? "#" + p.PdfPage : "")));

    /// <summary>T21: ① is its own page with its controls; a folder of pictures and a PDF is listed in duplex order,
    /// then direct order; move up and remove change the list; the export makes a PDF with the listed pages, a second
    /// export takes the next free name, no source changes, nothing temporary is left; the choices are remembered.</summary>
    private static void T21CollectionFlow()
    {
        string dir = NewDir("collection21"), outDir = NewDir("collection21-out"), shell = NewDir("collection21-shell");
        var engine = RealEngine();
        var sources = CollectionSources(dir, engine, pictures: 12, pdf: true);
        var before = sources.ToDictionary(s => s, Sha);
        var (window, vm, view, page) = OpenCollection(engine, shell);
        try
        {
            var c = page.ViewModel;
            True(ReferenceEquals(c, vm.Collection), "the page shows the shell's view model");
            var names = page.GetVisualDescendants().OfType<Control>().Select(x => x.Name).Where(n => n is not null).ToHashSet();
            foreach (string name in new[]
                     {
                         CollectionPage.Names.ChooseFolder, CollectionPage.Names.AddFiles, CollectionPage.Names.Prefix, CollectionPage.Names.OrderDuplex,
                         CollectionPage.Names.OrderDirect, CollectionPage.Names.AllowOdd, CollectionPage.Names.Detection, CollectionPage.Names.Pages,
                         CollectionPage.Names.MoveUp, CollectionPage.Names.MoveDown, CollectionPage.Names.Remove, CollectionPage.Names.Preview,
                         CollectionPage.Names.OutputFolder, CollectionPage.Names.OutputName, CollectionPage.Names.Quality, CollectionPage.Names.RasterScans,
                         CollectionPage.Names.SearchableOcr, CollectionPage.Names.Export, CollectionPage.Names.Status,
                     })
                True(names.Contains(name), "control " + name);
            True(!AllText(page).Contains("這個模式還在搬家", StringComparison.Ordinal), "not the placeholder");
            Eq(CollectionOrder.Duplex, c.Order, "duplex order by default");
            True(!c.CanExport, "nothing to export yet");

            Wait(c.SetFolder(dir));
            Eq(13, c.SourceFiles.Count, "source files");
            Eq("scan_1,scan_2,scan_3,scan_4,scan_5,scan_6,scan_7,scan_8,scan_9,scan_10,scan_11,scan_12,scan_100",
                string.Join(",", c.SourceFiles.Select(Path.GetFileNameWithoutExtension)), "natural order of the files");
            Eq(14, c.Pages.Count, "12 pictures and 2 PDF pages");
            string direct = "scan_1,scan_2,scan_3,scan_4,scan_5,scan_6,scan_7,scan_8,scan_9,scan_10,scan_11,scan_12,scan_100#0,scan_100#1";
            var asDirect = direct.Split(',');
            Eq(string.Join(",", SourceList.DuplexReorder(asDirect, false)), Names(c.Pages), "duplex order");
            True(c.Detection.Contains("13", StringComparison.Ordinal) && c.Detection.Contains("14", StringComparison.Ordinal), "detection line: " + c.Detection);
            Pump(() => true);
            var list = page.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == CollectionPage.Names.Pages);
            Eq(14, list.ItemCount, "page list rows");

            Wait(c.SetOrder(CollectionOrder.Direct));
            Eq(direct, Names(c.Pages), "direct order");
            True(!c.ManualOrder, "not a manual order yet");
            c.MoveUp(1);
            Eq("scan_2,scan_1,scan_3", Names(c.Pages.Take(3)), "move up");
            c.MoveDown(0);
            Eq("scan_1,scan_2,scan_3", Names(c.Pages.Take(3)), "move down");
            c.MoveUp(0);
            c.MoveDown(c.Pages.Count - 1);
            Eq(direct, Names(c.Pages), "moving past either end does nothing");
            c.Remove(2);
            Eq(13, c.Pages.Count, "one page removed");
            True(c.Pages.All(p => Path.GetFileNameWithoutExtension(p.Path) != "scan_3"), "scan_3 removed");
            True(c.ManualOrder, "manual order after moving and removing");
            c.Select(4);
            Eq(4, c.SelectedIndex, "selection");
            Pump(() => true);
            Eq(13, list.ItemCount, "page list follows");

            c.SetOutput(outDir, "合集 <1>");
            Eq("合集 _1_.pdf", c.OutputName, "output name cleaned, .pdf added");
            True(c.CanExport, "ready to export");
            string wanted = Names(c.Pages);
            Wait(c.Export());
            True(c.LastExport is not null, "exported: " + c.Status);
            Eq(Path.Combine(outDir, "合集 _1_.pdf"), c.LastExport!.Path, "output path");
            var facts = engine.Get()!.Inspect(c.LastExport.Path);
            Eq(13, facts.Pages, "PDF pages");
            Eq(13, c.LastExport.Pages, "reported pages");
            True(c.Status.Contains("合集 _1_.pdf", StringComparison.Ordinal), "status names the file: " + c.Status);
            Eq(wanted, Names(c.Pages), "the list is unchanged by exporting");
            True(!c.Busy && c.Progress == (0, 0), "idle after exporting");
            Wait(c.Export());
            Eq("合集 _1_ (1).pdf", Path.GetFileName(c.LastExport!.Path), "second export takes the next free name");
            Eq("合集 _1_ (1).pdf,合集 _1_.pdf", string.Join(",", Directory.GetFiles(outDir).Select(Path.GetFileName).Order(StringComparer.Ordinal)), "two outputs, nothing temporary");
            foreach (var (path, sha) in before) Eq(sha, Sha(path), "source unchanged: " + Path.GetFileName(path));

            // a picture page is as wide as the picture at 96 dpi; the first exported page is scan_1 (500 x 700 px)
            True(Math.Abs(facts.PageSizes[0].Width - 375) < 0.01 && Math.Abs(facts.PageSizes[0].Height - 525) < 0.01, $"first page size {facts.PageSizes[0].Width} x {facts.PageSizes[0].Height}");

            Wait(c.SetPrefix("scan_1"));
            Eq("scan_1,scan_10,scan_11,scan_12,scan_100#0,scan_100#1", Names(c.Pages), "prefix filter (rebuilds the list)");
            Eq("", c.Status, "a rebuilt list does not keep the previous export's message (M7 run, 2026-11-17)");
            // the detection line follows the language (M7 run: it stayed Chinese after switching to English)
            string zhLine = c.Detection;
            vm.SetLanguage(ShellText.En);
            Pump(() => true);
            True(c.Detection != zhLine && c.Detection.Contains("source files", StringComparison.Ordinal), "detection line in English: " + c.Detection);
            // PDF page labels follow the language too (M7 run: they stayed Chinese); the document keeps the Tk label
            string en = AllText(view.CurrentPage!);
            True(en.Contains("scan_100.pdf - page 2", StringComparison.Ordinal) && !en.Contains(" 頁", StringComparison.Ordinal), "PDF page labels in English");
            Eq("scan_100.pdf - 第 2 頁", c.Pages.Last().Label, "the page item keeps the Tk label");
            vm.SetLanguage(ShellText.Zh);
            Pump(() => true);
            Eq(zhLine, c.Detection, "and back in Chinese");
            True(AllText(view.CurrentPage!).Contains("scan_100.pdf - 第 2 頁", StringComparison.Ordinal), "PDF page labels back in Chinese");
            True(!c.ManualOrder, "manual order cleared by rebuilding");
            Wait(c.SetOrder(CollectionOrder.Duplex));
            Wait(c.SetAllowOdd(true));
        }
        finally { Close(window, vm); }

        // remembered: folder, prefix, order, allow-odd, output folder
        var (window2, vm2, _, page2) = OpenCollection(engine, shell);
        try
        {
            var c = page2.ViewModel;
            Pump(() => !c.Busy, 60);
            Eq($"{dir}|scan_1|{CollectionOrder.Duplex}|True|{outDir}", $"{c.SourceFolder}|{c.Prefix}|{c.Order}|{c.AllowOdd}|{c.OutputFolder}", "remembered settings");
            Eq(6, c.Pages.Count, "the remembered folder is listed again");
            True(File.Exists(Path.Combine(shell, "collection.json")), "settings in the shell's own folder");
        }
        finally { Close(window2, vm2); engine.Dispose(); }
    }

    /// <summary>--collection-shots: the page empty, with a folder listed, and after an export, on synthetic
    /// pictures (no user data).</summary>
    private static void CollectionShots(string dir, string? lang)
    {
        if (lang is not null) Environment.SetEnvironmentVariable(ShellText.EnvOverride, lang);
        string src = NewDir("shots-src"), outDir = NewDir("shots-out");
        var engine = RealEngine();
        CollectionSources(src, engine, pictures: 6, pdf: true);
        var (window, vm, _, page) = OpenCollection(engine, NewDir("shots-shell"));
        try
        {
            var c = page.ViewModel;
            void Shot(string name)
            {
                Pump(() => true);
                var until = Stopwatch.StartNew();
                Pump(() => until.Elapsed.TotalSeconds > 1.0, 5);          // the preview is decoded in the background
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            Shot("collection-0-empty");
            Wait(c.SetFolder(src));
            c.Select(2);
            Shot("collection-1-listed");
            c.SetOutput(outDir, "合集");
            Wait(c.Export());
            Shot("collection-2-exported");
        }
        finally
        {
            Close(window, vm);
            engine.Dispose();
            Environment.SetEnvironmentVariable(ShellText.EnvOverride, null);
        }
    }

    /// <summary>T22: an odd page count in duplex order cannot be exported and says why; allowing odd counts, or direct
    /// order, makes it exportable; an empty folder says so.</summary>
    private static void T22CollectionOdd()
    {
        string dir = NewDir("collection22"), outDir = NewDir("collection22-out"), empty = NewDir("collection22-empty");
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 3, pdf: false);
        var (window, vm, _, page) = OpenCollection(engine, NewDir("collection22-shell"));
        try
        {
            var c = page.ViewModel;
            c.SetOutput(outDir, "odd");
            Wait(c.SetFolder(dir));
            Eq(3, c.Pages.Count, "three pages shown");
            Eq("scan_1,scan_2,scan_3", Names(c.Pages), "shown in direct order while refused");
            True(!c.CanExport, "odd count in duplex order is not exportable");
            string odd = ShellText.Get(vm.Language, "collection.status.odd");
            True(c.Detection.Contains(odd, StringComparison.Ordinal), "the hint is shown: " + c.Detection);
            Wait(c.Export());
            True(c.LastExport is null && Directory.GetFileSystemEntries(outDir).Length == 0, "nothing exported");
            True(c.Status.Contains(odd, StringComparison.Ordinal), "status explains: " + c.Status);

            Wait(c.SetAllowOdd(true));
            True(c.CanExport, "allowed");
            Eq("scan_1,scan_3,scan_2", Names(c.Pages), "duplex order of three: front 1, back 1 (the last file), front 2");
            Wait(c.Export());
            Eq(3, engine.Get()!.Inspect(c.LastExport!.Path).Pages, "three pages exported");

            Wait(c.SetAllowOdd(false));
            True(!c.CanExport, "refused again");
            Wait(c.SetOrder(CollectionOrder.Direct));
            True(c.CanExport, "direct order has no odd rule");

            Wait(c.SetFolder(empty));
            Eq(0, c.Pages.Count, "empty folder");
            True(!c.CanExport, "nothing to export");
            True(c.Status.Contains(ShellText.Get(vm.Language, "collection.status.empty"), StringComparison.Ordinal), "status says the folder is empty: " + c.Status);
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>T23: listing and exporting 60 picture pages never holds the UI thread for 0.5 s; an export can be
    /// cancelled, which leaves no file and an idle page.
    /// The pages are JPEGs (what a scanner gives; placed as they are). 60 PNG pages of this size are 252 MB of raw
    /// pixels, which the engine's pdf-build refuses (SAVE_FAILED) in the Tk version too: an engine limit found while
    /// writing this test and recorded in the acceptance report, not something this page decides.</summary>
    private static void T23CollectionResponsive()
    {
        string dir = NewDir("collection23"), outDir = NewDir("collection23-out");
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 60, pdf: false, width: 1000, height: 1400, jpeg: true);
        var (window, vm, _, page) = OpenCollection(engine, NewDir("collection23-shell"));
        try
        {
            var c = page.ViewModel;
            c.SetOutput(outDir, "big");
            double old = _maxUiSlice;
            _maxUiSlice = 0;
            var sw = Stopwatch.StartNew();
            Wait(c.SetFolder(dir));
            double list = sw.Elapsed.TotalSeconds;
            Eq(60, c.Pages.Count, "60 pages listed: " + c.Status);
            Wait(c.SetOrder(CollectionOrder.Direct));
            sw.Restart();
            var export = c.Export();
            True(c.Busy, "busy while exporting");
            bool sawProgress = false;
            Pump(() => { sawProgress |= c.Progress.Total == 60; return export.IsCompleted; }, 180);
            double seconds = sw.Elapsed.TotalSeconds;
            double slice = _maxUiSlice;
            _maxUiSlice = Math.Max(old, slice);
            True(c.LastExport is not null && File.Exists(c.LastExport.Path), "exported: " + c.Status);
            True(sawProgress, "progress was reported");
            Measurements["t23_list_60_s"] = Math.Round(list, 3);
            Measurements["t23_export_60_s"] = Math.Round(seconds, 3);
            Measurements["t23_max_ui_slice_s"] = Math.Round(slice, 3);
            True(slice < 0.5, $"longest UI slice {slice:0.000}s (< 0.5 s)");

            var cancelled = c.Export();
            c.Cancel();
            Wait(cancelled);
            Eq(ShellText.Get(vm.Language, "collection.status.cancelled"), c.Status, "cancelled");
            True(!c.Busy && c.Progress == (0, 0), "idle after cancelling");
            Eq("big.pdf", string.Join(",", Directory.GetFiles(outDir).Select(Path.GetFileName)), "the cancelled export left no file");
            Eq(Path.Combine(outDir, "big.pdf"), c.LastExport!.Path, "the last successful export is still the first one");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>T26 (S4.1): the real algorithm service as the shell starts it (D67, D69): enhancement and the
    /// searchable layer through the page. The exported PDF has the printed words; with enhancement off and OCR off
    /// the same page has no text. No Tesseract here: the OCR part is recorded as BLOCKED_DEPENDENCY, not a pass.</summary>
    private static void T26CollectionAlgo()
    {
        string dir = NewDir("collection26"), outDir = NewDir("collection26-out");
        File.WriteAllBytes(Path.Combine(dir, "print_1.png"), TestPng(1240, 400, "COLLECTION 2468"));
        File.WriteAllBytes(Path.Combine(dir, "print_2.png"), TestPng(1240, 400, "SEARCH 1357"));
        var engine = RealEngine();
        var notes = NotesEnv([], out _);
        notes = new NotesEnvironment
        {
            DataDirectory = notes.DataDirectory, Engine = engine, Recordings = notes.Recordings, LegacyRootsFile = null, DefaultRoot = notes.DefaultRoot,
        };
        var services = Services(notes, NewDir("collection26-shell"), locate: () => FakeAlgoCommand(), delay: TimeSpan.Zero);
        var (window, vm, view) = Open(services);
        try
        {
            double? ping = -1;
            vm.AlgoChecked += ms => ping = ms;
            vm.StartBackground();
            Pump(() => ping != -1, 60);
            True(vm.Algo is { ProcessId: null } && vm.Algo.SentCommands.Count == 0 && vm.AlgoStatus == "內建",
                "shell algorithms are built in without Python: " + vm.AlgoStatus);
            vm.Navigate(ShellViewModel.CollectionKey);
            Pump(() => true);
            var c = ((CollectionPage)view.CurrentPage!).ViewModel;
            c.SetOutput(outDir, "plain");
            Wait(c.SetFolder(dir));
            Wait(c.SetOrder(CollectionOrder.Direct));
            Wait(c.Export());
            True(c.LastExport is not null, "plain export: " + c.Status);
            Eq("", engine.Get()!.PageText(c.LastExport!.Path, 0).Trim(), "a picture page has no text without OCR");
            long plainSize = new FileInfo(c.LastExport.Path).Length;

            c.SetOutput(outDir, "enhanced");
            c.SetQuality("light");
            Wait(c.Export(), 300);
            True(c.LastExport.Path.EndsWith("enhanced.pdf", StringComparison.Ordinal), "enhanced export: " + c.Status);
            Eq(2, engine.Get()!.Inspect(c.LastExport.Path).Pages, "enhanced pages");
            True(new FileInfo(c.LastExport.Path).Length != plainSize, "enhancement changed the pictures");

            c.SetOutput(outDir, "searchable");
            c.SetQuality("off");
            c.SetSearchableOcr(true);
            Wait(c.Export(), 300);
            if (!c.LastExport.Path.EndsWith("searchable.pdf", StringComparison.Ordinal))
            {
                Measurements["t26_ocr"] = "BLOCKED_DEPENDENCY: " + c.Status;
                True(!File.Exists(Path.Combine(outDir, "searchable.pdf")), "no output when OCR cannot run");
                return;
            }
            Measurements["t26_ocr"] = "RUN";
            string text = engine.Get()!.PageText(c.LastExport.Path, 0) + " " + engine.Get()!.PageText(c.LastExport.Path, 1);
            True(text.Contains("2468", StringComparison.Ordinal) && text.Contains("1357", StringComparison.Ordinal), "printed numbers are searchable: " + text);
            Eq(2, c.LastExport.Metrics.OcrPages, "OCR pages");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }
}
