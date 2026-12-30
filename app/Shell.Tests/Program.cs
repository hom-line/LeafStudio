// S4.0 tests T1-T12 (S4_0_SHELL_SPEC 6) and S4.0b T13-T17 (S4_0B_BRANDING_SPEC 6): the real shell screens in Avalonia's headless platform, the embedded notes
// page, settings and languages, and the algorithm service host against a fake and the real service. Prints one
// line per test and a summary; with --evidence <dir> also writes results.txt and measurements.json there
// (CLAUDE.md rule 5). Screens driven here are automated: at most AUTOMATED_PASS_ONLY (CLAUDE.md section 2).
//   --modes-snapshot <json>   the Tk side's modes (tools/export_modes_snapshot.py); made here when missing
//   --render-icons <dir>      S4.0b: write leaf-<size>.png for tools/make_leaf_icons.py and exit
//   --splash-frames <dir>     S4.0b: write splash-<ms>.png, frames of the start-up animation at fixed moments, and exit
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging.Camera;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Branding;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static readonly List<(string Name, string Result, string Detail)> Results = [];
    private static readonly Dictionary<string, object?> Measurements = [];
    private static string _temp = "", _repo = "", _python = "";
    private static string? _evidence, _only, _snapshot;
    private static double _maxUiSlice;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (Arg(args, "--fake-tesseract") is { } fakeGates)
            return FakeTesseract(fakeGates, args);
        if (args.Contains("--s675-lsp"))   // S6.75: the fake language server
            return S675Lsp();
        if (Arg(args, "--s674-sleep") is { } sleepFor)   // S6.74: the child of the fake dotnet
        {
            Thread.Sleep(int.Parse(sleepFor, System.Globalization.CultureInfo.InvariantCulture) * 1000);
            return 0;
        }
        if (args.Length > 0 && args[0] == "test" && Environment.GetEnvironmentVariable("S674_FAKE_DOTNET") is { Length: > 0 })   // S6.74: a fake dotnet
            return S674FakeDotnet(args);
        if (Arg(args, "--s672-crash") is { } crashFile)   // S6.72 T678: starts a program the way the 終端機 does, then this program dies
            return S672Crash(crashFile);
        if (Arg(args, "--restore-ocr-worker") is { } gates)
            return RestoreOcrWorker(Arg(args, "--root")!, gates);
        if (Arg(args, "--edit-ocr-worker") is { } editGates)
            return EditOcrWorker(Arg(args, "--root")!, editGates);
        if (Arg(args, "--make-notes") is { } notesDir)   // for tools/smoke_shell.py: synthetic notes only
        {
            int n = int.Parse(Arg(args, "--count") ?? "216", System.Globalization.CultureInfo.InvariantCulture);
            Directory.CreateDirectory(notesDir);
            if (Directory.EnumerateFileSystemEntries(notesDir).Any()) { Console.Error.WriteLine("folder is not empty"); return 2; }
            for (int i = 1; i <= n; i++) SaveNote(notesDir, $"測試筆記 {i:000}", $"第 {i} 篇。連到 [[測試筆記 {(i % n) + 1:000}]]。");
            Console.WriteLine($"notes: {n} in {notesDir}");
            return 0;
        }
        if (Arg(args, "--seed-workflow") is { } demoFolder)   // S6.12 (G9 A): a demo Leaf folder for the user's own check
            return SeedWorkflow(demoFolder);
        if (Arg(args, "--seed-e2e") is { } e2eFolder)        // S6.14 (J9 A): the first end-to-end path's demo folder
            return SeedE2E(e2eFolder);
        _evidence = Arg(args, "--evidence");
        _only = Arg(args, "--only");
        _part = Arg(args, "--part") switch { "1" => 1, "2" => 2, null => 0, var p => throw new ArgumentException("--part is 1 or 2: " + p) };
        if (Arg(args, "--freeze-tk-readback") is { } readbackDir)
        {
            if (!TkLive) { Console.Error.WriteLine("--freeze-tk-readback needs LEAF_TK_ROOT"); return 2; }
            _freezeTkReadback = Path.GetFullPath(readbackDir);
            _only = "T100-,T115-s413b-components-card,T116-,T127-,T174-";
        }
        if (_only == "T181-") return RunCameraSmoke();
        _snapshot = Arg(args, "--modes-snapshot");
        _reference411 = Arg(args, "--reference411");   // S4.11: tools/s411_reference.py output (else T98-T101 make it)
        _repo = FindRepo();
        _temp = Path.Combine(Path.GetTempPath(), "LeafStudio-test-" + Guid.NewGuid().ToString("N"));          // S6.83i (I4 A): was dsp-shell-s40-
        LoadCategories(Arg(args, "--category"));          // S6.83i (I3 A)
        Directory.CreateDirectory(_temp);
        DuplexScanPDF.Shell.UI.HomeChat.HomeChatViewModel.GhostAllowed = false;          // S6.LH3: the grey suggestion asks the model once more; only T983/T984 turn it on
        Environment.SetEnvironmentVariable(ShellText.EnvOverride, null);
        Environment.SetEnvironmentVariable(AlgoHost.EnvCommand, null);
        AppBuilder.Configure<ShellApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .LogToTrace()
            .SetupWithoutStarting();
        if (Arg(args, "--e2e-flow-a") is { } flowExe)   // S5.1t (T3 A): tools/run_suite.py e2e flow A through Leaf's hand-off
        {
            int at = Array.IndexOf(args, "--e2e-flow-a");
            return E2eFlowA(flowExe, args[at + 2], args[at + 3]);
        }
        if (Arg(args, "--model-download") is { } which)   // S6.65 (spec 7): a real download into a temporary folder, by the person
            return ModelDownloadByHand(which);
        if (Arg(args, "--eval-compact") is { } compactUrl)   // S6.47 (P9 A): compaction, then four questions, with a real llama-server, by hand
            return EvalCompact(compactUrl, Arg(args, "--evidence") ?? throw new ArgumentException("--evidence"));
        if (Arg(args, "--eval-kb") is { } kbUrl)   // S6.46 (K9 A): six questions with 📖 off and on, with a real llama-server, by hand
            return EvalKb(kbUrl, Arg(args, "--evidence") ?? throw new ArgumentException("--evidence"));
        if (Arg(args, "--eval-v81") is { } v81Url)   // the 2026-12-14 scorecard for V8.1 (25 items) with a real llama-server, by hand
            return EvalV81(v81Url, Arg(args, "--evidence") ?? throw new ArgumentException("--evidence"), args.Contains("--eval-open"), args.Contains("--eval-plain"));
        if (Arg(args, "--eval-2b") is { } evalUrl)   // S6.45 (U7 A): the 2B form's T03-T11 with a real llama-server, by hand
            return Eval2B(evalUrl, Arg(args, "--evidence") ?? throw new ArgumentException("--evidence"));
        if (Arg(args, "--e2e-capabilities") is { } capsExe)
            return E2eCapabilities(capsExe);
        if (Arg(args, "--freeze-tk") is { } freezeDir)   // S5.1t: tools/freeze_tk_reference.py (needs LEAF_TK_ROOT)
            return FreezeTk(freezeDir);
        if (Arg(args, "--render-icons") is { } iconDir)
        {
            Directory.CreateDirectory(iconDir);
            foreach (int size in IconSizes) File.WriteAllBytes(Path.Combine(iconDir, $"leaf-{size}.png"), RenderIcon(size));
            File.WriteAllBytes(Path.Combine(iconDir, WatermarkFile), RenderWatermark());
            Console.WriteLine($"icons: {string.Join(", ", IconSizes)} px in {iconDir}");
            return 0;
        }
        if (Arg(args, "--splash-frames") is { } frameDir)
        {
            Directory.CreateDirectory(frameDir);
            var (window, vm, view) = OpenWithSplash(NewDir("frames"));
            try
            {
                var splash = view.Splash ?? throw new InvalidOperationException("no splash");
                foreach (int ms in new[] { 0, 100, 250, 400, 550, 650, 750, 850, 950, 1050, 1150, 1250 })
                {
                    splash.FixedTime = ms / 1000.0;
                    splash.InvalidateVisual();
                    Pump(() => true);
                    using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                    frame.Save(Path.Combine(frameDir, $"splash-{ms:0000}.png"), PngBitmapEncoderOptions.Default);
                    if (view.Splash is null) break;
                }
            }
            finally { Close(window, vm); }
            Console.WriteLine("frames in " + frameDir);
            return 0;
        }
        if (Arg(args, "--restore-samples") is { } sampleDir)   // S4.8a: synthetic photos and a PDF for the M6 kit
        {
            Directory.CreateDirectory(sampleDir);
            RestoreSamples(sampleDir);
            return 0;
        }
        if (Arg(args, "--collection-shots") is { } collectionShots)   // S4.1: screenshots of ① on synthetic pictures
        {
            Directory.CreateDirectory(collectionShots);
            CollectionShots(collectionShots, Arg(args, "--lang"));
            Console.WriteLine("collection shots in " + collectionShots);
            return 0;
        }
        if (Arg(args, "--repair-shots") is { } repairShots)   // S4.2: screenshots of mode 2 on synthetic pictures
        {
            Directory.CreateDirectory(repairShots);
            RepairShots(repairShots, Arg(args, "--lang"));
            Console.WriteLine("repair shots in " + repairShots);
            return 0;
        }
        if (Arg(args, "--repair-perf") is { } perfDir)   // S4.2 spec 6.3: five runs, medians in perf.json
        {
            Directory.CreateDirectory(perfDir);
            RepairPerf(perfDir);
            return 0;
        }
        if (Arg(args, "--edit-perf") is { } editPerf)   // S4.3a spec 6.3: needs a folder made by tools/s43_perf_tk.py
        {
            EditPerf(editPerf);
            return 0;
        }
        if (Arg(args, "--edit-shots") is { } editShots)   // S4.3a: screenshots of ③ on synthetic pictures
        {
            Directory.CreateDirectory(editShots);
            EditShots(editShots, Arg(args, "--lang"));
            Console.WriteLine("edit shots in " + editShots);
            return 0;
        }
        if (Arg(args, "--design-shots") is { } designShots)   // S4.10 R0: the style gallery in light and dark (acceptance kit)
        {
            Directory.CreateDirectory(designShots);
            DesignShots(designShots);
            Console.WriteLine("design shots in " + designShots);
            return 0;
        }
        if (Arg(args, "--workbench-shots") is { } workbenchShots)   // S6.61
        {
            Directory.CreateDirectory(workbenchShots);
            WorkbenchShots(workbenchShots);
            return 0;
        }
        if (Arg(args, "--workbench-edit-shots") is { } benchShots)   // S6.62
        {
            Directory.CreateDirectory(benchShots);
            S662Shots(benchShots);
            return 0;
        }
        if (Arg(args, "--workbench-command-shots") is { } commandShots)   // S6.63
        {
            Directory.CreateDirectory(commandShots);
            S663Shots(commandShots);
            return 0;
        }
        if (Arg(args, "--workbench-columns-shots") is { } columnShots)   // S6.64
        {
            Directory.CreateDirectory(columnShots);
            S664Shots(columnShots);
            return 0;
        }
        if (Arg(args, "--test-shots") is { } testShots)   // S6.74
        {
            Directory.CreateDirectory(testShots);
            S674Shots(testShots);
            return 0;
        }
        if (Arg(args, "--lsp-shots") is { } lspShots)   // S6.75
        {
            Directory.CreateDirectory(lspShots);
            S675Shots(lspShots);
            return 0;
        }
        if (Arg(args, "--git-shots") is { } gitShots)   // S6.73
        {
            Directory.CreateDirectory(gitShots);
            S673Shots(gitShots);
            return 0;
        }
        if (Arg(args, "--terminal-shots") is { } terminalShots)   // S6.72
        {
            Directory.CreateDirectory(terminalShots);
            S672Shots(terminalShots);
            return 0;
        }
        if (Arg(args, "--card-shots") is { } cardShots)   // S6.70
        {
            Directory.CreateDirectory(cardShots);
            S670Shots(cardShots);
            return 0;
        }
        if (Arg(args, "--nav-shots") is { } navShots)   // S6.69
        {
            Directory.CreateDirectory(navShots);
            S667Shots(navShots, folded: true);
            return 0;
        }
        if (Arg(args, "--chat-navigator-shots") is { } navigatorShots)   // S6.67
        {
            Directory.CreateDirectory(navigatorShots);
            S667Shots(navigatorShots);
            return 0;
        }
        if (Arg(args, "--talk-shots") is { } talkShots)   // S6.66
        {
            Directory.CreateDirectory(talkShots);
            TalkShots(talkShots);
            return 0;
        }
        if (Arg(args, "--home-shots") is { } homeShots)   // S6.44: the home page (Leaf WebUI V10's look) on made-up data
        {
            Directory.CreateDirectory(homeShots);
            HomeShots(homeShots);
            Console.WriteLine("home shots in " + homeShots);
            return 0;
        }
        if (Arg(args, "--restore-shots") is { } shotDir)   // S4.8a: screenshots of ⑥ on a synthetic photo (acceptance kit)
        {
            Directory.CreateDirectory(shotDir);
            RestoreShots(shotDir, Arg(args, "--lang"));
            Console.WriteLine("restore shots in " + shotDir);
            return 0;
        }
        Environment.SetEnvironmentVariable(ShellServices.SplashEnv, null);
        try
        {
            Run("shell-no-telemetry", NoTelemetry);
            Run("T1-nav-twelve-entries", T1Nav);
            Run("T2-modes-match-tk-zh", T2ModesZh);
            Run("T3-modes-match-tk-en", T3ModesEn);
            Run("T4-notes-page-embedded-and-kept", T4NotesKept);
            Run("T5-notes-save-q18-s1-s5", T5NotesSave);
            Run("T6-settings-language-file", T6Settings);
            Run("T7-env-language-wins", T7EnvWins);
            Run("T8-notes-made-on-first-visit", T8Lazy);
            Run("T9-algo-host-fake-protocol", T9Fake);
            Run("T9-algo-real-service-ping", T9Real);
            Run("T10-algo-allowlist-refuses-before-send", T10Allowlist);
            Run("T11-algo-not-installed", T11NotInstalled);
            Run("T12-algo-dispose-ends-process", T12Dispose);
            Run("T13-name-leaf", T13Name);
            Run("T14-splash-ends-and-draws", T14SplashEnds);
            Run("T15-splash-skip-and-off", T15SplashSkip);
            Run("T16-settings-splash-compatible", T16SettingsCompat);
            Run("T17-leaf-icons", T17Icons);
            Run("T18-restore-flow", T18RestoreFlow);
            Run("T19-restore-corners", T19Corners);
            Run("T20-restore-responsive", T20Responsive);
            Run("T21-collection-flow", T21CollectionFlow);
            Run("T22-collection-odd-pages", T22CollectionOdd);
            Run("T23-collection-responsive-cancel", T23CollectionResponsive);
            Run("T27-repair-flow", T27RepairFlow);
            Run("T28-T29-repair-objects-and-preview", T28RepairObjects);
            Run("T30-repair-responsive-200-pages", T30RepairResponsive);
            Run("T31-shared-document", T31SharedDocument);
            Run("T32-edit-turn-pages", T32EditTurn);
            Run("T33-edit-brush", T33EditBrush);
            Run("T34-edit-text", T34EditText);
            Run("T35-edit-mosaic", T35EditMosaic);
            Run("T36-edit-shared-document", T36EditShared);
            Run("T37-edit-200-pages-40000-strokes", T37EditScale);
            Run("T38-edit-page-change-mid-stroke", T38EditPageChange);
            Run("T39-pdf-tools-menu", T39PdfToolsMenu);
            Run("T40-pdf-save-annotations", T40SaveAnnotations);
            Run("T41-pdf-review", T41Review);
            Run("T42-pdf-form", T42Form);
            Run("T43-pdf-text-edit", T43TextEdit);
            Run("T44-d81-rebuild-confirm", T44RebuildConfirm);
            Run("T45-pdf-tools-responsive", T45PdfToolsResponsive);
            Run("T46-pdf-review-2000", T46Review2000);
            Run("T47-watermark-header-footer-settings", T47WmHfSettings);
            Run("T48-watermark-header-footer-export", T48WmHfExport);
            Run("T49-sign-menu", T49SignMenu);
            Run("T50-sign", T50Sign);
            Run("T51-signatures-and-trust", T51SignaturesAndTrust);
            Run("T52-sign-exported", T52SignExported);
            Run("T53-sign-responsive", T53SignResponsive);
            Run("T54-toolicon-drawing", T54ToolIconDrawing);
            Run("T55-toolicon-contrast", T55ToolIconContrast);
            Run("T56-toolicon-animation", T56ToolIconAnimation);
            Run("T57-r2-brush-picker", T57BrushPicker);
            Run("T58-toolicon-text", T58ToolIconText);
            Run("T59-design-colours", T59DesignColours);
            Run("T60-design-glyphs", T60DesignGlyphs);
            Run("T61-design-components", T61DesignComponents);
            Run("T62-design-animation", T62DesignAnimation);
            Run("T63-design-gallery", T63DesignGallery);
            Run("T64-r1-app-colours", T64AppColours);
            Run("T65-r1-nav-bar", T65NavBar);
            Run("T66-r1-home-settings", T66HomeSettings);
            Run("T67-r1-contrast-sweep", T67ContrastSweep);
            Run("T68-r1-slices", T68Slices);
            Run("T69-r2-flow-layout", T69FlowLayout);
            Run("T70-r2-panel-frames", T70PanelFrames);
            Run("T71-r2-edit-speed", T71EditSpeed);
            Run("T72-r3-order-icon-drawing", T72OrderIconDrawing);
            Run("T73-r3-order-icon-animation", T73OrderIconAnimation);
            Run("T74-r3-collection-layout", T74CollectionLayout);
            Run("T75-r3-collection-rail", T75CollectionRail);
            Run("T76-r3-collection-busy", T76CollectionBusy);
            Run("T77-r3-collection-speed", T77CollectionSpeed);
            Run("T78-r4-shape-style-icon", T78ShapeStyleIcon);
            Run("T79-r4-repair-layout", T79RepairLayout);
            Run("T80-r4-repair-rail", T80RepairRail);
            Run("T81-r4-repair-busy", T81RepairBusy);
            Run("T82-r4-restore-layout", T82RestoreLayout);
            Run("T83-r4-light-icon", T83LightIcon);
            Run("T84-r4-restore-rail", T84RestoreRail);
            Run("T85-r4-speed", T85RepairRestoreSpeed);
            Run("T86-r5-leaf-design-project", T86LeafDesignProject);
            Run("T87-r5-view-icon", T87ViewIcon);
            Run("T88-r5-graph-icon", T88GraphIcon);
            Run("T89-r5-notes-layout", T89NotesLayout);
            Run("T90-r5-notes-rail", T90NotesRail);
            Run("T91-r5-notes-screens", T91NotesScreens);
            Run("T92-r5-notes-program", T92NotesProgram);
            Run("T93-r5-notes-speed", T93NotesSpeed);
            Run("T94-r6-notes-text-table", T94NotesTextTable);
            Run("T95-r6-notes-english", T95NotesEnglish);
            Run("T96-r6-notes-language-in-place", T96NotesLanguageInPlace);
            Run("T97-r6-notes-program-language", T97NotesProgramLanguage);
            // S4.11: mode 4 translation (spec _handoff/S4_11_TRANSLATE_SPEC_zh_TW.md)
            Run("T98-s411-translate-core", T98TranslateCore);
            Run("T99-s411-translate-local-engine", T99TranslateLocalEngine);
            Run("T100-s411-translate-work-file", T100TranslateWorkFile);
            Run("T101-s411-translate-gate-pdf", T101TranslateGateAndPdf);
            Run("T102-s411-translate-screen", T102TranslateScreen);
            Run("T103-s411-translate-speed", T103TranslateSpeed);
            // S4.12: mode 5 report (spec _handoff/S4_12_REPORT_SPEC_zh_TW.md)
            Run("T104-s412-report-core", T104ReportCore);
            Run("T105-s412-report-screen", T105ReportScreen);
            Run("T106-s412-report-speed", T106ReportSpeed);
            // S4.13a: history, statistics, help, support prompt, notice (spec _handoff/S4_13_PERIPHERAL_SPEC_zh_TW.md)
            Run("T107-s413-stores-match-tk", T107StoresMatchTk);
            Run("T108-s413-record-points", T108RecordPoints);
            Run("T109-s413-recent-and-history", T109RecentAndHistory);
            Run("T110-s413-help-page", T110HelpPage);
            Run("T111-s413-prompt-and-notice", T111PromptAndNotice);
            Run("T112-s413-history-speed", T112HistorySpeed);
            // S4.13b: document information, components, OCR settings, hand-off (spec _handoff/S4_13B_DOCINFO_COMPONENTS_SPEC_zh_TW.md)
            Run("T113-s413b-docinfo-match-tk", T113DocInfoMatchesTk);
            Run("T114-s413b-docinfo-screen", T114DocInfoScreen);
            Run("T115-s413b-components-match-tk", T115ComponentsMatchTk);
            Run("T115-s413b-components-card", T115ComponentsCard);
            Run("T116-s413b-ocr-settings", T116OcrSettings);
            Run("T117-s413b-handoff-match-tk", T117HandoffMatchesTk);
            Run("T117-s413b-handoff-screens", T117HandoffScreens);
            Run("T118-s413b-docinfo-speed", T118DocInfoSpeed);
            // S4.14a: smart ink (spec _handoff/S4_14_SMART_INK_SPEC_zh_TW.md)
            Run("T119-s414a-smart-ink-match-tk", T119SmartInkMatchesTk);
            Run("T120-s414a-smart-ink-screen", T120SmartInkScreen);
            Run("T121-s414a-group-text-and-formula", T121GroupTextAndFormula);
            Run("T122-s414a-smart-ink-speed", T122SmartInkSpeed);
            Run("T123-s414b-recognition-service", T123RecognitionService);
            Run("T124-s414b-handwriting-board", T124HandwritingBoard);
            Run("T125-s414b-region-and-formula", T125RegionAndFormula);
            Run("T126-s414b-handwriting-settings", T126HandwritingSettings);

            Run("T127-s415-sync-core-match-tk", T127SyncCore);
            Run("T128-s415-google-provider-match-tk", T128GoogleProvider);
            Run("T129-s415-account-sync-screen", T129AccountSyncScreen);
            Run("T130-s46-ink-format", T130InkFormat);
            Run("T131-s46-ink-erase-undo", T131InkErase);
            Run("T132-s46-ink-save-protection", T132InkSaveProtection);
            Run("T133-s46-ink-look-vs-wpf", T133InkLook);
            Run("T134-s46-ink-screen", T134InkScreen);
            Run("T135-s46b-ink-select", T135InkSelect);
            Run("T136-s46b-ink-pages", T136InkPages);
            Run("T137-s46b-ink-writer", T137InkWriter);
            Run("T138-s46b-ink-edit-screen", T138InkEditScreen);
            Run("T139-s46b2-ink-shapes", T139InkShapes);
            Run("T140-s46b2-ink-text-pictures", T140InkTextPictures);
            Run(T141Name, T141InkContentIsolated);
            Run("T142-s46b2-ink-content-screen", T142InkContentScreen);
            Run("T143-s46c-pdf-text-highlighter", T143PdfTextHighlighter);
            Run("T144-s46c-pdf-export-rules", T144PdfExportRules);
            Run("T145-s46c-pdf-export", T145PdfExport);
            Run("T146-s46e-import", T146Import);
            Run("T147-s46e-export-batch", T147Export);
            Run("T148-s46e-portable-review", T148PortableReview);
            Run("T149-s46d-recording", T149Recording);
            Run("T150-s46d-time-marks", T150TimeMarks);
            Run("T151-s46d-timeline", T151Timeline);
            Run("T152-s46d2-sessions", T152Sessions);
            Run("T153-s46d2-quarantine", T153Quarantine);
            Run("T154-s46d2-advanced", T154Advanced);
            Run("T155-s46-fix-anchor-counts", T155AnchorCounts);
            Run("T156-s46-fix-language-live", T156LanguageLive);
            Run("T157-s46-kept-import-once", T157KeptImportOnce);
            Run("T158-s46-recording-export-reminder", T158RecordingExportReminder);
            Run("T159-s46-timeline-layout", T159TimelineLayout);
            Run("T160-restore-retouch-accessibility", T160RetouchAccessibility);
            Run("T161-restore-retouch-history", T161RetouchHistory);
            Run("T162-restore-text-extraction", T162RestoreText);
            Run("T163-restore-ocr-cancellation", T163RestoreOcrCancellation);
            Run("T164-restore-retouch-exports", T164RetouchExports);
            Run("T165-restore-retouch-budget", T165RetouchBudget);
            Run("T166-restore-retouch-partial-exports", T166RetouchPartialExports);
            Run("T167-restore-real-ocr", T167RestoreRealOcr);
            Run("T168-edit-ocr-coordinates", T168EditOcrCoordinates);
            Run("T169-edit-ocr-state", T169EditOcrState);
            Run("T169-edit-ocr-image-budget", T169EditOcrImageBudget);
            Run("T169-edit-ocr-search-layer-export", T169EditOcrSearchLayerExport);
            Run("T170-edit-ocr-cancellation", T170EditOcrCancellation);
            Run("T173-edit-ocr-accessibility", T173EditOcrAccessibility);
            Run("T174-edit-real-ocr", T174EditRealOcr);
            Run("T171-edit-repair-and-correction", T171EditRepairAndCorrection);
            Run("T172-edit-repair-export", T172EditRepairExport);
            Run("T175-edit-repair-budget", T175EditRepairBudget);
            Run("T176-camera-preview-and-capture", T176CameraCapture);
            Run("T177-camera-errors", T177CameraErrors);
            Run("T178-camera-lifetime", T178CameraLifetime);
            Run("T179-camera-performance", T179CameraPerformance);
            Run("T180-camera-accessibility", T180CameraAccessibility);
            Run("T182-camera-auto-capture", T182CameraAutoCapture);
            Run("T183-camera-auto-lifetime", T183CameraAutoLifetime);
            Run("T184-camera-auto-accessibility", T184CameraAutoAccessibility);
            Run("T185-camera-outline-states", T185CameraOutlineStates);
            Run("T186-restore-background-flow", T186BackgroundFlow);
            Run("T187-restore-background-model-and-memory", T187BackgroundModelAndMemory);
            Run("T188-background-worker-isolation", T188BackgroundWorkerIsolation);
            Run("T189-restore-background-accessibility", T189BackgroundAccessibility);
            Run("T190-polish-accessibility", T190Accessibility);
            Run("T191-polish-stale-dialog", T191StaleDialog);
            Run("T192-polish-error-diagnostics", T192ErrorDiagnostics);
            Run("T193-polish-temp-cleanup", T193TempCleanup);
            Run("T194-polish-timeline-and-lifecycle", T194TimelineAndLifecycle);
            Run("T195-no-legacy-entry-points", T195NoLegacyEntryPoints);
            Run("T24-algo-file-commands", T24AlgoFiles);
            Run("T26-collection-enhance-and-ocr-in-shell", T26CollectionAlgo);
            Run("T25-algo-ocr-process-limit", T25AlgoOcr);
            Run("T199-tesseract-tsv-parity", T199TesseractTsv);
            Run("T200-ocr-png-Pillow-parity", T200OcrPng);
            Run("T201-tesseract-job-runner", T201TesseractRunner);
            Run("T202-native-ocr-Tk-parity", T202NativeOcrParity);
            Run("T203-formula-pixel-parity", T203FormulaPixelParity);
            Run("T204-formula-arguments", T204FormulaArguments);
            Run("T205-formula-runtime", T205FormulaRuntime);
            Run("T206-bg-preprocess-parity", T206BgPreprocessParity);
            Run("T207-bg-full-parity", T207BgFullParity);
            Run("T208-bg-worker-errors", T208BgWorkerErrors);
            Run("T209-handwriting-memory-parity", T209HandwritingMemoryParity);
            Run("T210-handwriting-no-recycle", T210HandwritingNoRecycle);
            Run("T211-handwriting-line-token", T211HandwritingLineTokenNative);
            Run("T212-handwriting-math-bits", T212HandwritingMathBits);
            Run("T213-handwriting-random-bits", T213HandwritingRandomBits);
            Run("T214-handwriting-shortlist", T214HandwritingShortlist);
            Run("T215-handwriting-english", T215HandwritingEnglish);
            Run("T216-handwriting-pillow", T216HandwritingPillow);
            Run("T217-handwriting-parity", T217HandwritingParity);
            Run("T218-handfont-bits", T218HandFontBits);
            Run("T219-handwriting-settings-while-open", T219HandwritingSettingsWhileOpen);
            Run("T220-built-in-shell-tour", T220BuiltInShellTour);
            Run("T221-algo-work-folder", T221AlgoWorkFolder);
            Run("T222-distribution-without-python", T222DistributionWithoutPython);
            Run("T223-s52b-prepare-test-settings", T223PrepareTestSettings);
            Run("T224-s52b-translation-catalogue", T224TranslationCatalogue);
            Run("T225-s52b-lowercase-prototypes", T225LowercasePrototypes);
            Run("T226-s52b-lowercase-variants", T226LowercaseVariants);
            Run("T227-s52b-uppercase-and-letters", T227UppercaseAndLetters);
            Run("T228-s52b-digit-scope", T228DigitScope);
            Run("T229-s52b-confidence-range", T229ConfidenceRange);
            Run("T230-s52b-intent-filter", T230IntentFilter);
            Run("T231-s52b-digit-variants", T231DigitVariants);
            Run("T232-s52b-descriptor-invariance", T232DescriptorInvariance);
            Run("T233-s52b-opens-and-closures", T233OpensAndClosures);
            Run("T234-s52b-curve-invariance", T234CurveInvariance);
            Run("T235-s52b-author-bank-data", T235AuthorBankData);
            Run("T236-s52b-reject-foreign-bank", T236RejectForeignBank);
            Run("T237-s52b-invalid-capabilities", T237InvalidCapabilities);
            Run("T238-s52b-declared-capabilities", T238DeclaredCapabilities);
            Run("T239-s52b-glyph-bank-states", T239GlyphBankStates);
            Run("T240-s52b-neaten-axis", T240NeatenAxis);
            Run("T241-s52b-neaten-slant", T241NeatenSlant);
            Run("T242-s52b-twin-order", T242TwinOrder);
            Run("T243-s52b-author-language-filter", T243AuthorLanguageFilter);
            Run("T244-s52b-legacy-recognizer", T244LegacyRecognizer);
            Run("T245-s52b-invalid-cached-bank", T245InvalidCachedBank);
            Run("T246-s52b-language-preference", T246LanguagePreference);
            Run("T247-s52b-six-glyph-regression", T247SixGlyphRegression);
            Run("T248-s52b-author-twin-order", T248AuthorTwinOrder);
            Run("T249-s52b-no-parts-output", T249NoPartsOutput);
            Run("T250-s52b-author-digit-mode", T250AuthorDigitMode);
            Run("T251-s52b-same-writer-transfer", T251SameWriterTransfer);
            Run("T252-s52b-missing-bank-fallback", T252MissingBankFallback);
            Run("T253-s52b-template-cache-separation", T253TemplateCacheSeparation);
            Run("T254-s52b-bank-error-fallback", T254BankErrorFallback);
            Run("T255-s52c-history-content-privacy", T255HistoryContentPrivacy);
            Run("T256-s52c-history-refresh", T256HistoryRefresh);
            Run("T257-s52c-history-limit-and-merge", T257HistoryLimitAndMerge);
            Run("T258-s52c-handoff-junction-folder", T258HandoffJunctionFolder);
            Run("T259-s52c-handoff-pdf-reparse", T259HandoffPdfReparse);
            Run("T260-s52c-handoff-atomic-rename-failure", T260HandoffAtomicRenameFailure);
            Run("T261-s52c-bridge-changed-source-no-copy", T261BridgeChangedSourceNoCopy);
            Run("T262-s52c-translation-output-source", T262TranslationOutputCannotReplaceSource);
            Run("T263-s52c-translation-changed-source", T263TranslationDetectsChangedSource);
            Run("T264-s52c-password-pdf-refused", T264PasswordPdfRefused);
            Run("T265-s52c2b-smart-ink-geometry", T265SmartInkGeometry);
            Run("T266-s52c2b-smart-ink-groups", T266SmartInkGroups);
            Run("T267-s52c2b-formula-review", T267FormulaReview);
            Run("T268-s52c2b-glyph-rollback-rankings", T268GlyphRollbackRankings);
            Run("T269-s52c2b-imitated-bank", T269ImitatedBank);
            Run("T270-s52c2b-v799-topology", T270V799Topology);
            Run("T271-s52c2b-structure-features", T271StructureFeatures);
            Run("T272-s52c2b-fusion-calibration", T272FusionAndCalibration);
            Run("T273-s52c2b-structure-pairs", T273StructurePairs);
            Run("T274-s52c2b-hanzi-parts", T274HanziParts);
            Run("T275-s52c2b-glyph-modes-privacy", T275GlyphModesPrivacy);
            Run("T276-s52c2b-synthetic-regression", T276SyntheticRegression);
            Run("T277-s52c2b-my-characters", T277MyCharacters);
            Run("T278-s52c2b-real-line", T278RealLine);
            Run("T279-s52c2b-imitated-vertical-metrics", T279ImitatedVerticalMetrics);
            Run("T280-s52c2b-import-time-checks", T280ImportTimeChecks);
            Run("T281-s52c2b-board-short-status", T281BoardShortStatus);
            Run("T282-s52c2b-memory-not-touched-when-disabled", T282MemoryNotTouchedWhenDisabled);
            Run("T283-s52d-bank-check-never-waits", T283BankCheckNeverWaits);
            Run("T284-s53a-latin-word-fix", T284LatinWordFix);
            Run("T285-s53a-steady-filter", T285SteadyFilter);
            Run("T286-s53a-line-word-mode", T286LineWordMode);
            Run("T287-s53a-line-runs", T287LineRuns);
            Run("T288-s53a-line-aspect-and-marks", T288LineAspectAndMarks);
            Run("T289-s53a-line-guides-and-gaps", T289LineGuidesAndGaps);
            Run("T290-s53a-synthetic-samples", T290SyntheticSamples);
            Run("T291-s53a-author-bank-and-confirmed", T291AuthorBankAndConfirmed);
            Run("T292-s53a-glyphsense-v79", T292GlyphSenseV79);
            Run("T293-s53a-glyphsense-v791", T293GlyphSenseV791);
            Run("T294-s53a-glyphsense-v792", T294GlyphSenseV792);
            Run("T295-s53a-glyphsense-v793", T295GlyphSenseV793);
            Run("T296-s53a-glyphsense-v794", T296GlyphSenseV794);
            Run("T297-s53a-glyphsense-v797", T297GlyphSenseV797);
            Run("T298-s53a-glyphsense-v798", T298GlyphSenseV798);
            Run("T299-s53a-handfont", T299HandFont);
            Run("T300-s53a-algorithm-no-network", T300AlgorithmNoNetwork);
            Run("T301-s53b-ocr-locate", T301OcrLocate);
            Run("T302-s53b-translate-paragraphs", T302TranslateParagraphs);
            Run("T303-s53b-translate-runner", T303TranslateRunner);
            Run("T304-s53b-translate-layout", T304TranslateLayout);
            Run("T305-s53b-translate-run-on", T305TranslateRunOn);
            Run("T306-s53b-translate-baselines", T306TranslateBaselines);
            Run("T307-s53b-wm-plan", T307WmPlan);
            Run("T308-s53b-engine-spans", T308EngineSpans);
            Run("T309-s53b-signer-thumbprint", T309SignerThumbprint);
            Run("T310-s53b-header-footer", T310HeaderFooter);
            Run("T311-s69-projects-nav", T311ProjectsNav);
            Run("T312-s69-projects-tree", T312ProjectsTree);
            Run("T313-s69-projects-move", T313ProjectsMove);
            Run("T314-s69-projects-files", T314ProjectsFiles);
            Run("T315-s69-projects-source", T315ProjectsSource);
            Run("T316-s69-projects-tasks", T316ProjectsTasks);
            Run("T317-s69-projects-task-detail", T317ProjectsTaskDetail);
            Run("T318-s69-projects-task-actions", T318ProjectsTaskActions);
            Run("T319-s69-projects-runs", T319ProjectsRuns);
            Run("T320-s69-projects-broken", T320ProjectsBroken);
            Run("T321-s69-projects-polling", T321ProjectsPolling);
            Run("T322-s69-projects-texts", T322ProjectsTexts);
            Run("T323-s610-read-only-folder", T323ReadOnly);
            Run("T324-s610-new-folder", T324NewFolder);
            Run("T325-s610-rename-file", T325RenameFile);
            Run("T326-s610-copy-to", T326CopyTo);
            Run("T327-s610-same-name", T327Conflict);
            Run("T328-s610-move-to", T328MoveTo);
            Run("T329-s610-watch-folder", T329Watch);
            Run("T330-s610-preview", T330Preview);
            Run("T331-s610-search", T331Search);
            Run("T332-s610-session", T332Session);
            // S6.11 (E1-E9 A): the block note editor
            Run("T333-s611-note-open", T333NoteOpen);
            Run("T334-s611-note-save", T334NoteSave);
            Run("T335-s611-note-blocks", T335NoteBlocks);
            Run("T336-s611-note-table", T336NoteTable);
            Run("T337-s611-note-image", T337NoteImage);
            Run("T338-s611-note-conflict", T338NoteConflict);
            Run("T339-s611-note-unsaved", T339NoteUnsaved);
            Run("T340-s611-note-pin", T340NotePin);
            Run("T341-s611-note-history", T341NoteHistory);
            Run("T342-s611-note-proposals", T342NoteProposals);
            // S6.12 (G1-G9 A): the 工作流程 tab
            Run("T343-s612-flow-tab", T343FlowTab);
            Run("T344-s612-flow-nodes", T344FlowNodes);
            Run("T345-s612-flow-handoff", T345FlowHandoff);
            Run("T346-s612-flow-packet", T346FlowPacket);
            Run("T347-s612-flow-accept", T347FlowAccept);
            Run("T348-s612-flow-refused", T348FlowRefused);
            Run("T349-s612-flow-cancel", T349FlowCancel);
            Run("T350-s612-flow-restart", T350FlowRestart);
            Run("T351-s612-flow-advance", T351FlowAdvance);
            Run("T352-s612-flow-roles", T352FlowRoles);
            // S6.13 (B1-B10 A): the local worker
            Run("T353-s613-worker-line", T353WorkerLine);
            Run("T354-s613-worker-ask", T354WorkerAsk);
            Run("T355-s613-worker-switch", T355WorkerSwitch);
            Run("T356-s613-worker-done", T356WorkerDone);
            Run("T357-s613-worker-review", T357WorkerReview);
            Run("T358-s613-worker-only", T358WorkerOnly);
            Run("T359-s613-worker-engine", T359WorkerEngine);
            Run("T360-s613-worker-close", T360WorkerClose);
            Run("T361-s614-extract-dialog", T361ExtractDialog);
            Run("T362-s614-extract-queued", T362ExtractQueued);
            Run("T363-s614-extract-review", T363ExtractReview);
            Run("T364-s614-insert-note", T364InsertNote);
            Run("T365-s614-provenance", T365Provenance);
            Run("T366-s614-export-no-folder", T366ExportNoFolder);
            Run("T367-s614-export", T367Export);
            Run("T368-s614-extract-ocr", T368ExtractOcr);
            Run("T369-s614-end-to-end", T369EndToEnd);
            Run("T370-s614-english-and-source", T370EnglishAndSource);
            Run("T371-s615-link-dialog", T371LinkDialog);
            Run("T372-s615-link-opens", T372LinkOpens);
            Run("T373-s615-unlink", T373Unlink);
            Run("T374-s615-backlinks", T374Backlinks);
            Run("T375-s615-rename-and-missing", T375RenameAndMissing);
            Run("T376-s615-typing-keeps-link", T376TypingKeepsLink);
            Run("T377-s615-extract-after-restart", T377ExtractAfterRestart);
            Run("T378-s615-english-evidence-source", T378EnglishEvidenceSource);
            Run("T379-s616-import-list", T379ImportList);
            Run("T380-s616-import-markdown", T380ImportMarkdown);
            Run("T381-s616-import-csv", T381ImportCsv);
            Run("T382-s616-import-text", T382ImportText);
            Run("T383-s616-import-svg", T383ImportSvg);
            Run("T384-s616-import-webp", T384ImportWebp);
            Run("T385-s616-import-undo", T385ImportUndo);
            Run("T386-s616-english-and-source", T386EnglishAndSource);
            Run("T387-s617-office-list", T387OfficeList);
            Run("T388-s617-office-word", T388OfficeWord);
            Run("T389-s617-office-excel", T389OfficeExcel);
            Run("T390-s617-office-powerpoint", T390OfficePowerPoint);
            Run("T391-s617-office-artifacts", T391OfficeArtifacts);
            Run("T392-s617-office-undo", T392OfficeUndo);
            Run("T393-s617-office-sheet-and-bad", T393OfficeSheetAndBad);
            Run("T394-s617-office-english-and-source", T394OfficeEnglishAndSource);
            Run("T395-s618-export-formats", T395ExportFormats);
            Run("T396-s618-export-word", T396ExportWord);
            Run("T397-s618-export-excel-needs-table", T397ExportExcelNeedsTable);
            Run("T398-s618-export-excel", T398ExportExcel);
            Run("T399-s618-export-new-file", T399ExportNewFile);
            Run("T400-s618-export-english-and-source", T400ExportEnglishAndSource);
            Run("T401-s619-audio-insert", T401AudioInsert);
            Run("T402-s619-audio-play", T402AudioPlay);
            Run("T403-s619-audio-one-at-a-time", T403AudioOneAtATime);
            Run("T404-s619-audio-stops", T404AudioStops);
            Run("T405-s619-audio-clip", T405AudioClip);
            Run("T406-s619-audio-stamps", T406AudioStamps);
            Run("T407-s619-audio-system-program", T407AudioSystemProgram);
            Run("T408-s619-audio-speed-and-text", T408AudioSpeedAndText);
            Run("T409-s620-exe-name", T409ExeName);
            Run("T410-s620-screen-name", T410ScreenName);
            Run("T411-s620-migration-copies", T411MigrationCopies);
            Run("T412-s620-migration-only-once", T412MigrationOnlyOnce);
            Run("T413-s620-migration-failure", T413MigrationFailure);
            Run("T414-s620-migration-sqlite-backup", T414MigrationSqliteBackup);
            // S6.21 (E1-E10 A): the 檔案總管
            Run("T415-s621-explorer-policy", T415ExplorerPolicy);
            Run("T416-s621-explorer-checks", T416ExplorerChecks);
            Run("T417-s621-explorer-recycle", T417ExplorerRecycle);
            Run("T418-s621-quick-access", T418QuickAccess);
            Run("T419-s621-explorer-page", T419ExplorerPage);
            Run("T420-s621-explorer-list", T420ExplorerList);
            Run("T421-s621-explorer-actions", T421ExplorerActions);
            Run("T422-s621-explorer-keys", T422ExplorerKeys);
            Run("T423-s621-explorer-watch", T423ExplorerWatch);
            Run("T424-s621-explorer-10000", T424ExplorerTenThousand);
            // S6.22 (Q4 A): tooltips near the bottom of the screen, tooltips that repeat the button, the collection rail
            Run("T425-s622-tooltip-above", T425ToolTipAbove);
            Run("T426-s622-tooltip-repeats", T426ToolTipRepeats);
            Run("T427-s622-collection-rail-not-cut", T427CollectionRailNotCut);
            // S6.23 (H5 A): the 檔案總管 with the projects, the clipboard and drags from Windows
            Run("T428-s623-source-inside", T428SourceInside);
            Run("T429-s623-source-outside", T429SourceOutside);
            Run("T430-s623-hit-jump", T430HitJump);
            Run("T431-s623-clipboard-out", T431ClipboardOut);
            Run("T432-s623-clipboard-in", T432ClipboardIn);
            Run("T433-s623-drag-in", T433DragIn);
            // S6.24 (N6 A): cancelling a source registration
            Run("T434-s624-cancel-in-projects", T434CancelInProjects);
            Run("T435-s624-cancel-in-explorer", T435CancelInExplorer);
            Run("T436-s624-cancel-two-projects", T436CancelTwoProjects);
            Run("T437-s624-rename-twice", T437RenameTwice);
            Run("T438-s625-replace-safely", T438ReplaceSafely);
            Run("T439-s625-folder-copy-whole", T439FolderCopyWhole);
            Run("T440-s625-archive-asks", T440ArchiveAsks);
            Run("T441-s625-archived-note-and-files", T441ArchivedNoteAndFiles);
            Run("T442-s626-workspace-tabs", T442WorkspaceTabs);
            Run("T443-s626-workspace-remembers", T443WorkspaceRemembers);
            Run("T444-s626-settings-tabs", T444SettingsTabs);
            Run("T445-s626-tabs-look", T445TabsLook);
            Run("T446-s627-detail-sections", T446DetailSections);
            Run("T447-s627-operations-list", T447OperationsList);
            Run("T448-s627-action-rail", T448ActionRail);
            Run("T449-s627-tree-commands", T449TreeCommands);
            Run("T450-s627-projects-look", T450ProjectsLook);
            Run("T451-s628-left-sections", T451LeftSections);
            Run("T452-s628-project-tree", T452ProjectTree);
            Run("T453-s628-in-and-out", T453InAndOut);
            Run("T454-s628-look-only", T454LookOnly);
            Run("T455-s628-compare-copies", T455CompareCopies);
            Run("T456-s628-deletes", T456Deletes);
            Run("T457-s628-source-at-once", T457SourceAtOnce);
            Run("T458-s628-across-views", T458AcrossViews);
            Run("T459-s628-one-page-look", T459OnePageLook);
            Run("T460-s628-changed-meanwhile", T460ChangedMeanwhile);
            Run("T461-s629-one-notes-list", T461OneNotesList);
            Run("T462-s629-open-and-back", T462OpenAndBack);
            Run("T463-s629-new-note", T463NewNote);
            Run("T464-s629-notes-without-projects", T464NotesWithoutProjects);
            Run("T465-s629-notes-list-look", T465NotesListLook);
            Run("T466-s630-search-groups", T466SearchGroups);
            Run("T467-s630-search-files", T467SearchFiles);
            Run("T468-s630-search-panel", T468SearchPanel);
            Run("T469-s630-open-found", T469OpenFound);
            Run("T470-s630-one-recent", T470OneRecent);
            Run("T471-s630-search-look", T471SearchLook);
            Run("T472-s631-text-size", T472TextSize);
            Run("T473-s631-list-icons", T473ListIcons);
            Run("T474-s631-text-levels", T474TextLevels);
            Run("T475-s631-editor-buttons", T475EditorButtons);
            Run("T476-s631-text-look", T476TextLook);
            Run("T477-s631-first-undo", T477FirstUndo);
            Run("T478-s632-status-icons", T478StatusIcons);
            Run("T479-s632-status-changes", T479StatusChanges);
            Run("T480-s632-busy-mark", T480BusyMark);
            Run("T481-s632-icon-press", T481IconPress);
            Run("T482-s632-many-running", T482ManyRunning);
            Run("T483-s633-search-text", T483SearchText);
            Run("T484-s633-search-unread", T484SearchUnread);
            Run("T485-s633-search-reading", T485SearchReading);
            Run("T486-s633-search-setting", T486SearchSetting);
            Run("T487-s633-search-real-pdf", T487SearchRealPdf);
            Run("T488-s633-search-many", T488SearchMany);
            Run("T489-s634-chat-switch", T489ChatSwitch);
            Run("T490-s634-chat-permissions", T490ChatPermissions);
            Run("T491-s634-chat-context", T491ChatContext);
            Run("T492-s634-chat-open", T492ChatOpen);
            Run("T493-s634-chat-files", T493ChatFiles);
            Run("T494-s634-chat-busy-window", T494ChatBusyWindow);
            Run("T495-s634-chat-pairing-file", T495ChatPairingFile);
            Run("T496-s635-chat-write-box", T496ChatWriteBox);
            Run("T497-s635-chat-drafts", T497ChatDrafts);
            Run("T498-s635-chat-proposal", T498ChatProposal);
            Run("T499-s635-chat-waiting-off", T499ChatWaitingOff);
            Run("T500-s635-chat-writes-busy-window", T500ChatWritesBusyWindow);
            Run("T501-s636-chat-artifacts", T501ChatArtifacts);
            Run("T502-s636-chat-artifact-open", T502ChatArtifactOpen);
            Run("T503-s636-chat-extraction", T503ChatExtraction);
            Run("T504-s637-chat-organize", T504ChatOrganize);
            Run("T505-s637-chat-not-agreed", T505ChatNotAgreed);
            Run("T506-s637-chat-export", T506ChatExport);
            Run("T507-s638-chat-upload-check", T507ChatUploadCheck);
            Run("T508-s638-chat-upload-view", T508ChatUploadView);
            Run("T509-s638-chat-upload-large", T509ChatUploadLarge);
            Run("T510-s639-chat-skills", T510ChatSkills);
            Run("T511-s640-chat-workdir", T511ChatWorkdir);
            Run("T512-s641-chat-translate", T512ChatTranslate);
            Run("T513-s642-home-chat", T513HomeChat);
            Run("T514-s642-home-chat-stop", T514HomeChatStop);
            Run("T515-s642-home-chat-problems", T515HomeChatProblems);
            Run("T516-s642-home-chat-history", T516HomeChatHistory);
            Run("T517-s642-chat-model-client", T517ChatModelClient);
            Run("T518-s642-llama-runtime", T518LlamaRuntime);
            // S6.43 (spec _handoff/S6_43_LEAF_CHAT_CORE_SPEC_zh_TW.md, LC1-LC8, LC10 A)
            Run("T519-s643-chat-prefs", T519ChatPrefs);
            Run("T520-s643-chat-thinking-request", T520ChatThinkingRequest);
            Run("T521-s643-markdown", T521Markdown);
            Run("T522-s643-chat-folders", T522ChatFolders);
            Run("T523-s643-home-chat-core", T523HomeChatCore);
            Run("T524-s643-chat-settings", T524ChatSettings);
            Run("T525-s643-agy-fixes", T525AgyFixes);
            Run("T526-s644-home-layout", T526HomeLayout);
            Run("T527-s644-chat-prefs-v2", T527ChatPrefsV2);
            Run("T528-s644-chat-models", T528ChatModels);
            Run("T529-s644-chat-hardware", T529ChatHardware);
            Run("T530-s644-chat-request-v2", T530ChatRequestV2);
            Run("T531-s644-chat-sheets", T531ChatSheets);
            Run("T532-s644-agy-fixes", T532AgyFixes);
            Run("T533-s645-chat-tool-catalog", T533ChatToolCatalog);
            Run("T534-s645-chat-tool-loop", T534ChatToolLoop);
            Run("T535-s645-chat-tool-screen", T535ChatToolScreen);
            Run("T536-s645-chat-tools-real", T536ChatToolsReal);
            Run("T537-s645-agy-fixes", T537AgyFixes);
            Run("T538-s646-knowledge-prompt", T538KnowledgePrompt);
            Run("T539-s646-knowledge-cards", T539KnowledgeCards);
            Run("T540-s646-knowledge-panel", T540KnowledgePanel);
            Run("T541-s646-knowledge-real", T541KnowledgeReal);
            Run("T542-s646-knowledge-agy", T542KnowledgeAgy);
            Run("T543-s647-export", T543Export);
            Run("T544-s647-branch", T544Branch);
            Run("T545-s647-compact", T545Compact);
            Run("T546-s647-backup", T546Backup);
            Run("T547-s647-speak", T547Speak);
            Run("T548-s647-texts", T548Texts);
            Run("T549-s648-web-rules", T549WebRules);
            Run("T550-s648-web-reader", T550WebReader);
            Run("T551-s648-network-switch", T551NetworkSwitch);
            Run("T552-s648-browser", T552Browser);
            Run("T553-s648-downloads", T553Downloads);
            Run("T554-s648-hugging-face", T554HuggingFace);
            Run("T555-s648-cloud", T555Cloud);
            Run("T556-s648-cloud-socket", T556CloudSocket);
            Run("T557-s648-texts", T557Texts);
            Run("T558-s649-canvas-doc", T558CanvasDoc);
            Run("T559-s649-canvas-window", T559CanvasWindow);
            Run("T560-s649-compare", T560Compare);
            Run("T561-s649-compare-rules", T561CompareRules);
            Run("T562-s649-commands-file", T562CommandsFile);
            Run("T563-s649-cli-panel", T563CliPanel);
            Run("T564-s649-cli-tool", T564CliTool);
            Run("T565-s649-mcp-client", T565McpClient);
            Run("T566-s649-mcp-window", T566McpWindow);
            Run("T567-s649-texts", T567Texts);
            Run("T568-s650-listen", T568Listen);
            Run("T569-s650-problems", T569Problems);
            Run("T570-s650-texts", T570Texts);
            Run("T571-s651-plain-results", T571PlainResults);
            Run("T572-s651-hints", T572Hints);
            Run("T573-s651-repeats", T573RepeatsAndLastRound);
            Run("T574-s651-recent", T574Recent);
            Run("T575-s651-chat-project", T575ChatProject);
            Run("T576-s651-undo-card", T576UndoCard);
            Run("T577-s652-empty-list", T577EmptyList);
            Run("T578-s652-what-was-done", T578WhatWasDone);
            Run("T579-s653-what-was-read", T579WhatWasRead);
            Run("T580-s653-clearer-results", T580ClearerResults);
            Run("T581-s654-asked-again", T581AskedAgain);
            Run("T582-s654-projects-given", T582ProjectsGiven);
            Run("T583-s655-said-not-done", T583SaidButNotDone);
            Run("T584-s655-not-again", T584NotAgain);
            Run("T585-s655-progress-and-stop", T585ProgressAndStop);
            Run("T586-s656-said-with-jiang", T586SaidWithJiang);
            Run("T587-s657-not-found", T587NotFound);
            Run("T588-s657-asks-and-fences", T588AsksAndFences);
            Run("T589-s657-status-hint", T589StatusHint);
            Run("T590-s658-languages", T590Languages);
            Run("T591-s658-placeholders", T591Placeholders);
            Run("T592-s658-fallback", T592Fallback);
            Run("T593-s658-right-to-left", T593RightToLeft);
            Run("T594-s658-completion", T594Completion);
            Run("T595-s658-fonts", T595Fonts);
            Run("T596-s659-phrases", T596Phrases);
            Run("T597-s659-isolates", T597Isolates);
            Run("T598-s659-progress-and-presets", T598ProgressAndPresets);
            Run("T599-s661-colours", T599Colours);
            Run("T600-s661-files", T600Files);
            Run("T601-s661-folders", T601Folders);
            Run("T602-s661-contrast", T602Contrast);
            Run("T603-s661-page", T603Page);
            Run("T604-s661-large", T604Large);
            Run("T605-s661-find", T605Find);
            Run("T606-s661-quick-open", T606QuickOpen);
            Run("T607-s661-outside", T607Outside);
            Run("T608-s661-other-files", T608OtherFiles);
            Run("T609-s661-language-and-reader", T609LanguageAndReader);
            Run("T610-s661-nothing-leaves", T610NothingLeaves);
            Run("T611-s661-folding-time", T611FoldingTime);
            Run("T612-s662-bytes", T612Bytes);
            Run("T613-s662-read-only-first", T613ReadOnlyFirst);
            Run("T614-s662-conflicts", T614Conflicts);
            Run("T615-s662-replace", T615Replace);
            Run("T616-s662-recovery", T616Recovery);
            Run("T617-s662-nothing-is-lost", T617NothingIsLost);
            Run("T618-s662-items", T618Items);
            Run("T619-s662-history", T619History);
            Run("T620-s662-differences", T620Differences);
            Run("T621-s662-typing-speed", T621TypingSpeed);
            Run("T622-s662-settings-and-chat", T622SettingsAndChat);
            Run("T623-s662-indentation", T623Indentation);
            Run("T624-s662-just-then", T624JustThen);
            Run("T625-s662-marks", T625Marks);
            Run("T626-s662-services", T626Services);
            Run("T627-s663-keys", T627Keys);
            Run("T628-s663-commands", T628Commands);
            Run("T629-s663-everywhere", T629Everywhere);
            Run("T630-s663-in-search", T630InSearch);
            Run("T631-s663-not-by-accident", T631NotByAccident);
            Run("T632-s663-lines", T632Lines);
            Run("T633-s663-selection", T633Selection);
            Run("T634-s663-outline", T634Outline);
            Run("T635-s663-folder-search", T635FolderSearch);
            Run("T636-s663-search-pane", T636SearchPane);
            Run("T637-s663-speed", T637Speed);
            Run("T638-s663-safe", T638Safe);
            Run("T639-s663-review", T639Review);
            Run("T640-s665-catalog", T640Catalog);
            Run("T641-s665-resume", T641Resume);
            Run("T642-s665-wrong-file", T642Wrong);
            Run("T643-s665-disk", T643Disk);
            Run("T644-s665-pause", T644Pause);
            Run("T645-s665-redirects-and-token", T645RedirectsAndToken);
            Run("T646-s665-default-model", T646DefaultModel);
            Run("T647-s665-models-page", T647ModelsPage);
            Run("T648-s666-round", T648Round);
            Run("T649-s666-ends", T649Ends);
            Run("T650-s666-safe", T650Safe);
            Run("T651-s666-problems", T651Problems);
            Run("T652-s666-sentences", T652Sentences);
            Run("T653-s666-looks", T653Looks);
            Run("T654-s666-imported-consent", T654ImportedConsent);
            Run("T655-s664-columns", T655Columns);
            Run("T656-s664-columns-speed", T656ColumnsSpeed);
            Run("T657-s664-second-window", T657SecondWindow);
            Run("T658-s664-bridge-with-window", T658BridgeWithWindow);
            Run("T659-s664-palette", T659Palette);
            Run("T660-s667-long-conversation", T660LongConversation);
            Run("T661-s667-title-bar", T661TitleBar);
            Run("T662-s667-node-rail", T662NodeRail);
            Run("T663-s667-prompt-unchanged", T663PromptUnchanged);
            Run("T664-s668-chat-kept", T664ChatKept);
            Run("T665-s668-side-by-side-long", T665SideBySideLong);
            Run("T666-s669-back-forward", T666BackForward);
            Run("T667-s669-side-folds", T667SideFolds);
            Run("T668-s669-ctrl-b", T668CtrlB);
            Run("T669-s670-card-keys", T669CardKeys);
            Run("T670-s670-waiting", T670Waiting);
            Run("T671-s670-guide", T671Guide);
            Run("T672-s671-relative-kit", T672RelativeKit);
            Run("T673-s671-folder-variables", T673FolderVariables);
            Run("T674-s672-switch", T674Switch);
            Run("T675-s672-commands", T675Commands);
            Run("T676-s672-run-file", T676RunFile);
            Run("T677-s672-links", T677Links);
            Run("T678-s672-ends", T678Ends);
            Run("T679-s673-git-off", T679GitOff);
            Run("T680-s673-status", T680Status);
            Run("T681-s673-marks", T681Marks);
            Run("T682-s673-revert", T682Revert);
            Run("T683-s673-commit", T683Commit);
            Run("T684-s673-ends", T684Ends);
            Run("T685-s674-find", T685Find);
            Run("T686-s674-unittest", T686Unittest);
            Run("T687-s674-dotnet", T687Dotnet);
            Run("T688-s674-ends", T688Ends);
            Run("T689-s674-marks", T689Marks);
            Run("T690-s674-chat", T690Chat);
            Run("T691-s674-rules", T691Rules);
            Run("T692-s675-safety", T692Safety);
            Run("T693-s675-features", T693Features);
            Run("T694-s675-robust", T694Robust);
            Run("T695-s675-ends", T695Ends);
            Run("T696-s675-builtin", T696BuiltIn);
            Run("T697-s675-rules", T697Rules);
            Run("T698-s675-ime", T698Composing);
            // S6.76 (spec _handoff/S6_76_PYTHON_SPEC_zh_TW.md, P1-P7 A): the Python session of the 工作台
            Run("T699-s676-switch", T699Switch);
            Run("T700-s676-keys", T700Keys);
            Run("T701-s676-variables", T701Variables);
            Run("T702-s676-errors", T702Errors);
            Run("T703-s676-interrupt", T703Interrupt);
            Run("T704-s676-ending", T704Ending);
            Run("T705-s676-plots", T705Plots);
            Run("T706-s677-chat-leftovers", T706ChatLeftovers);
            Run("T707-s677-kept", T707Kept);
            Run("T708-s677-side-and-menu", T708SideAndMenu);
            Run("T709-s677-workbench", T709Workbench);
            Run("T710-s678-language-list", T710LanguageList);
            Run("T711-s678-components", T711Components);
            Run("T712-s678-go-online", T712GoOnline);
            Run("T713-s678-layout", T713Layout);
            Run("T714-s678-room", T714Room);
            Run("T715-s679-notebook-file", T715NotebookFile);
            Run("T716-s679-notebook-cells", T716NotebookCells);
            Run("T717-s679-notebook-run", T717NotebookRun);
            Run("T718-s679-notebook-save", T718NotebookSave);
            Run("T719-s679-pythons", T719Pythons);
            Run("T720-s680-hex", T720Hex);
            Run("T721-s680-gguf", T721Gguf);
            Run("T722-s680-zip", T722Zip);
            Run("T723-s680-mat", T723Mat);
            Run("T724-s680-office", T724Office);
            Run("T725-s680-images", T725Images);
            Run("T726-s681-pdf-pages", T726PdfPages);
            Run("T727-s681-pdf-find", T727PdfFind);
            Run("T728-s681-pdf-fallback", T728PdfFallback);
            Run("T729-s681-media", T729Media);
            Run("T730-s682-dock-geometry", T730DockGeometry);
            Run("T731-s682-finder", T731Finder);
            if (OperatingSystem.IsWindows())
            {
                Run("T732-s682-two-programs", T732TwoPrograms);
                Run("T733-s682-refusals", T733Refusals);
                Run("T734-s682-limits-record", T734LimitsRecord);
                Run("T735-s682-mcp-stdio", T735McpStdio);
            }
            Run("T736-s682-reading", T736Reading);
            if (OperatingSystem.IsWindows()) Run("T737-s682-settings", T737Settings);
            if (OperatingSystem.IsWindows()) Run("T738-s682-review-paths", T738ReviewPaths);
            if (OperatingSystem.IsWindows()) Run("T739-s682-review-pipe", T739ReviewPipe);
            Run("T740-s682b-register-files", T740RegisterFiles);          // S6.82b
            Run("T741-s682b-register-commands", T741RegisterCommands);
            if (OperatingSystem.IsWindows()) Run("T742-s682b-quickedit-menu", T742QuickEditMenu);
            if (OperatingSystem.IsWindows()) Run("T743-s682b-register-card", T743RegisterCard);
            Run("T744-s682b-quickedit-window", T744QuickEdit);
            Run("T745-s682c-app-and-cli", T745AppAndCli);
            Run("T746-s682c-rows", T746Rows);
            Run("T747-s682c-today", T747Today);
            if (OperatingSystem.IsWindows())
            {
                Run("T748-s682c-bell", T748Bell);
                Run("T749-s682c-asking", T749Asking);
                Run("T750-s682c-small-window", T750SmallWindow);
                Run("T751-s682c-settings-follow", T751Settings);
                Run("T752-s682c-manager-window", T752Manager);
                Run("T753-s682c-icon", T753Icon);
                Run("T754-s682c-mcp-asks", T754McpAsks);
                Run("T755-s682c-shown-as-is", T755ShownAsIs);
                Run("T756-s638-picture-let-go", T756PictureLetGo);
                Run("T757-s683-identity-grants", T757IdentityGrants);          // S6.83
                Run("T758-s683-pipe-tools", T758PipeTools);
                Run("T759-s683-ask-project", T759AskProject);
                Run("T760-s683-windows", T760Windows);
                Run("T761-s683-shown", T761Shown);
                Run("T762-s683b-pipe-proposals", T762PipeProposals);
                Run("T763-s683b-workbench-proposals", T763WorkbenchProposals);
                Run("T764-s683b-manager-folders", T764ManagerFolders);
                Run("T765-s683b-manager-shown", T765ManagerShown);
                Run("T766-s683d-which-folders", T766WhichFolders);
                Run("T767-s683d-pairing-hold", T767PairingHold);
                Run("T768-s683d-pick-folder", T768PickFolder);
                Run("T769-s683e-double-click", T769DoubleClick);
                Run("T770-s683e-new-file", T770NewFile);
                Run("T771-s683e-item-menu", T771ItemMenu);
                Run("T772-s683e-empty-menu", T772EmptyMenu);
                Run("T773-s683e-delete-forever", T773DeleteForever);
                Run("T774-s683e-enter-wait", T774EnterWait);
                Run("T775-s683e-forever-where", T775ForeverWhere);
                Run("T776-s683f-menu-order", T776MenuOrder);
                Run("T777-s683f-shell-new", T777ShellNew);
                Run("T778-s683f-undo", T778Undo);
                Run("T779-s683f-submenu-side", T779SubmenuSide);
                Run("T780-s683f-drag", T780Drag);
                Run("T781-s683f-command-bar", T781CommandBar);
                Run("T782-s683f-rename-on-row", T782RenameOnRow);
                Run("T783-s683f-clipboard-stays", T783ClipboardStays);
                Run("T784-s683g-new-windows", T784NewWindows);
                Run("T785-s683g-box", T785Box);
                Run("T786-s683g-standard-keys", T786StandardKeys);
                Run("T787-s683g-redo", T787Redo);
                Run("T788-s683g-toast", T788Toast);
                Run("T789-s683h-view-options", T789ViewOptions);
                Run("T790-s683h-details-pane", T790DetailsPane);
                Run("T791-s683h-checks", T791Checks);
                Run("T792-s683h-extensions", T792Extensions);
                Run("T793-s683h-tree", T793Tree);
                Run("T794-s683h-folder-menus", T794FolderMenus);
                Run("T795-s683h-copy-terminal", T795CopyTerminal);
                Run("T796-s683h-ask-ai", T796AskAiShell);
                Run("T797-s683h-add-to-note", T797AddToNote);
                Run("T798-s683h-click-then-keys", T798ClickThenKeys);
                Run("T800-s683j-graph-folder-groups", T800GraphGroups);
                Run("T801-s683j-graph-colours-kept", T801GraphColoursKept);
                Run("T802-s683j-graph-hover-card", T802GraphHoverCard);
                Run("T803-s683j-graph-click-and-back", T803GraphClickAndBack);
                Run("T804-s683j-graph-menu-rename-link", T804GraphMenuRenameLink);
                Run("T805-s683j-graph-note-window", T805GraphNoteWindow);
                Run("T806-s683k-code-fences", T806CodeFences);
                Run("T807-s683k-code-language", T807CodeLanguage);
                Run("T808-s683k-note-code-reading", T808NoteCodeReading);
                Run("T809-s683k-note-code-editing", T809NoteCodeEditing);
                Run("T810-s683k-code-colour-settings", T810CodeColourSettings);
                Run("T811-s683k-long-code", T811LongCode);
                Run("T812-s683l-card-strips", T812CardStrips);
                Run("T813-s683l-new-note-button", T813NewNoteButton);
                Run("T814-s683l-first-line-title", T814FirstLineTitle);
                Run("T815-s683l-draft-saving", T815DraftSaving);
                Run("T816-s683l-new-note-key-and-leaving", T816NewNoteKeyAndLeaving);
                Run("T817-s683l-icon-motion", T817IconMotion);
                Run("T818-s683m-leave-while-saving", T818LeaveWhileSaving);
                Run("T819-s683n-float-everywhere", T819FloatEverywhere);
                Run("T820-s683n-float-place", T820FloatPlace);
                Run("T821-s683n-float-same-conversation", T821FloatSameConversation);
                Run("T822-s683n-float-cards-editor", T822FloatCardsEditor);
                Run("T823-s683n-float-cards-pages", T823FloatCardsPages);
                Run("T824-s683n-float-cloud", T824FloatCloud);
                Run("T825-s683n-float-answers-hidden", T825FloatAnswersHidden);
                Run("T826-s683n-float-other-window", T826FloatOtherWindow);
                Run("T827-s683o-ask-from-code", T827AskFromCode);
                Run("T828-s683o-ask-from-note", T828AskFromNote);
                Run("T829-s683o-insert-in-code", T829InsertInCode);
                Run("T830-s683o-insert-in-note", T830InsertInNote);
                Run("T831-s683p-update-switch", T831UpdateSwitch);
                Run("T832-s683p-update-delay", T832UpdateDelay);
                Run("T833-s683p-update-verify", T833UpdateVerify);
                Run("T834-s683p-update-background", T834UpdateBackground);
                Run("T835-s683p-update-check-now", T835UpdateCheckNow);
                Run("T836-s683p-update-no-key", T836UpdateNoKey);
                Run("T837-s683r-sync-guest", T837SyncGuest);
                Run("T838-s683r-sync-first-merge", T838SyncFirstMerge);
                Run("T839-s683r-sync-first-cloud", T839SyncFirstCloud);
                Run("T840-s683r-sync-first-this", T840SyncFirstThis);
                Run("T841-s683r-sync-delete-remote", T841SyncDeleteRemote);
                Run("T842-s683s-notes-travel", T842NotesTravel);
                Run("T843-s683s-notes-conflict", T843NotesConflict);
                Run("T844-s683s-notes-delete", T844NotesDelete);
                Run("T845-s683s-notes-too-big", T845NotesTooBig);
                Run("T846-s683s-notes-open", T846NotesOpen);
                Run("T847-s683s-notes-first", T847NotesFirst);
                Run("T848-s683s-notes-google", T848NotesGoogle);
                Run("T849-s683s-notes-screen", T849NotesScreen);
                Run("T880-ln1-md-cards-graph", T880MdCardsGraph);
                Run("T881-ln1-md-detail", T881MdDetail);
                Run("T882-ln1-thousand-md", T882ThousandMd);
                Run("T1150-ln2-md-edit-save", T1150MdEditSave);
                Run("T1151-ln2-md-reading", T1151MdReading);
                Run("T1152-ln2-md-leave", T1152MdLeave);
                Run("T1153-ln2-md-completion", T1153MdCompletion);
                Run("T1154-ln2-md-properties", T1154MdProperties);
                Run("T1155-ln2-draft-markdown", T1155DraftMarkdown);
                Run("T1156-ln2-daily-templates", T1156DailyTemplates);
                Run("T1157-ln2-md-rename-delete", T1157MdRenameDelete);
                Run("T1158-ln2-md-mentions-graph", T1158MdMentionsGraph);
                Run("T1159-ln3-tasks-view", T1159TasksView);
                Run("T1160-ln3-tasks-quick-add", T1160TasksQuickAdd);
                Run("T1161-ln3-leafbase-table", T1161LeafbaseTable);
                Run("T1162-ln3-leafbase-board", T1162LeafbaseBoard);
                Run("T1163-ln3-leafbase-new-in-column", T1163LeafbaseNewInColumn);
                Run("T1164-ln3-thousand-tasks", T1164ThousandTasks);
                Run("T1235-ln4-history-panel", T1235HistoryPanel);
                Run("T1236-ln4-history-unsaved", T1236HistoryUnsaved);
                Run("T1237-ln4-doctor", T1237Doctor);
                Run("T1238-ln4-backup", T1238Backup);
                Run("T1239-ln4-tools-speed", T1239ToolsSpeed);
                Run("T850-s683t-chats-travel", T850ChatsTravel);
                Run("T851-s683t-chats-join", T851ChatsJoin);
                Run("T852-s683t-chats-delete", T852ChatsDelete);
                Run("T853-s683t-chats-open", T853ChatsOpen);
                Run("T854-s683t-chats-first", T854ChatsFirst);
                Run("T855-s683t-chats-screen", T855ChatsScreen);
                Run("T856-v100-release", T856Release);
                Run("T1060-v100-windows-check", T1060WindowsCheck);
                Run("T921-s683u-sync-open-parts", T921SyncOpenParts);
                Run("T922-s683u-sync-note-window", T922SyncNoteWindow);
                Run("T923-s683u-sync-delete-all", T923SyncDeleteAll);
                Run("T924-s683v-sync-handwriting-merge", T924SyncHandwritingMerge);
                Run("T925-s683v-sync-handwriting-memory-off", T925SyncHandwritingMemoryOff);
                Run("T926-s683v-sync-handwriting-clear", T926SyncHandwritingClear);
                Run("T927-s683v-sync-handwriting-tk-format", T927SyncHandwritingTkFormat);
                Run("T928-s683v-sync-handwriting-what-goes", T928SyncHandwritingWhatGoes);
                Run("T929-s683v-sync-handwriting-confirmed", T929SyncHandwritingConfirmed);
                Run("T930-s683v-sync-handwriting-screen", T930SyncHandwritingScreen);
                Run("T931-s683w-projects-travel", T931ProjectsTravel);
                Run("T932-s683w-projects-first", T932ProjectsFirst);
                Run("T933-s683w-projects-off-unsaved", T933ProjectsOffAndUnsaved);
                Run("T934-s683w-projects-screen", T934ProjectsScreen);
                Run("T935-s683w-projects-page-unlinked", T935ProjectsPageUnlinked);
                Run("T901-slh1-retry-cloud", T901RetryCloud);
                Run("T902-slh1-retry-not-again", T902RetryNotAgain);
                Run("T903-slh1-retry-local-stop-shown", T903RetryLocalStopShown);
                Run("T904-slh1-loop-guard", T904LoopGuard);
                Run("T905-slh1-loop-guard-in-chat", T905LoopGuardInChat);
                Run("T906-slh1-mask-for-cloud", T906MaskForCloud);
                Run("T940-cr-chat-close-keeps", T940ChatCloseKeeps);
                Run("T941-cr-chat-no-words", T941ChatNoWords);
                Run("T942-cr-chat-put-back", T942ChatPutBack);
                Run("T943-cr-chat-side-stopped", T943ChatSideStopped);
                Run("T944-cr-chat-regenerate-tools", T944ChatRegenerateTools);
                Run("T945-cr-chat-sides-stay-put", T945ChatSidesStayPut);
                Run("T946-cr-chat-switch-off", T946ChatSwitchOff);
                Run("T991-cv-versions-kept", T991VersionsKept);
                Run("T992-cv-versions-shown", T992VersionsShown);
                Run("T993-cv-versions-stopped", T993VersionsStopped);
                Run("T994-cv-versions-broke", T994VersionsBroke);
                Run("T995-cv-versions-branch-export", T995VersionsBranchExport);
                Run("T996-cv-versions-files", T996VersionsFiles);
                Run("T997-cv-versions-todos", T997VersionsTodos);
                Run("T998-cv-versions-window", T998VersionsShownInWindow);
                Run("T999-cr3-state", T999R3State);
                Run("T1000-cr3-update", T1000R3Update);
                Run("T1017-cr3-conflict", T1017R3Conflict);
                Run("T1018-cr3-both-again", T1018R3BothAgain);
                Run("T1019-cr3-shown-only", T1019R3ShownOnly);
                Run("T1020-cr3-not-merged", T1020R3NotMerged);
                Run("T1021-cr3-deleted-shown", T1021R3DeletedShown);
                Run("T1022-cr3-joined-shown", T1022R3JoinedShown);
                Run("T1023-am-look", T1023AccountLook);          // ACCOUNT_MENU segment 1
                Run("T1024-am-pinned", T1024AccountPinned);
                Run("T1025-am-unpinned", T1025AccountUnpinned);
                Run("T1026-am-rise", T1026AccountRise);
                Run("T1027-am-items", T1027AccountItems);
                Run("T1028-am-auto-sync", T1028AccountAutoSync);
                Run("T1029-am-sync-now", T1029AccountSyncNow);
                Run("T1090-am-save-while-read", T1090SaveWhileRead);   // T129 fix: a save waits for a reader
                Run("T1091-am2-cards", T1091ChatCardsOnPage);          // ACCOUNT_MENU segment 2
                Run("T1092-am2-foot-settings", T1092FootSettingsOpensPage);
                Run("T1093-am2-save-at-once", T1093ChatCardsSaveAtOnce);
                Run("T1094-am2-open-chat-windows", T1094CardsOpenChatWindows);
                Run("T1095-am2-look", T1095ChatCardsLook);
                Run("T1096-am2-tab", T1096ChatCardsTab);
                Run("T907-slh2-context-estimate", T907ContextEstimate);
                Run("T908-slh2-auto-compact", T908AutoCompact);
                Run("T909-slh2-cloud-context", T909CloudContext);
                Run("T910-slh2-too-long-again", T910TooLongAgain);
                Run("T911-slh2-too-long-signs", T911TooLongSigns);
                Run("T912-slh2-head-tail", T912HeadTail);
                Run("T913-slh2-exchange-budget", T913ExchangeBudget);
                Run("T914-slh2-dropped", T914Dropped);
                Run("T915-slh2-context-kept", T915ContextKept);
                Run("T916-slh2-stop-while-compacting", T916StopWhileCompacting);
                Run("T970-slh3-todo-read", T970TodoRead);
                Run("T971-slh3-todo-card", T971TodoCard);
                Run("T972-slh3-todo-kept", T972TodoKept);
                Run("T973-slh3-todo-reminder", T973TodoReminder);
                Run("T974-slh3-todo-rounds", T974TodoRounds);
                Run("T975-slh3-todo-carried", T975TodoCarried);
                Run("T976-slh3-steer-at-tool-end", T976SteerAtToolEnd);
                Run("T977-slh3-steer-many", T977SteerMany);
                Run("T978-slh3-steer-on-card", T978SteerOnCard);
                Run("T979-slh3-steer-no-tools", T979SteerNoTools);
                Run("T980-slh3-queue-later", T980QueueLater);
                Run("T981-slh3-queue-stop", T981QueueStop);
                Run("T982-slh3-steer-keys", T982SteerKeys);
                Run("T983-slh3-ghost", T983Ghost);
                Run("T984-slh3-ghost-stops", T984GhostStops);
                Run("T985-slh3-ghost-kept", T985GhostKept);
                Run("T1001-slh4-memory-file", T1001MemoryFile);
                Run("T1002-slh4-memory-no-secrets", T1002MemoryNoSecrets);
                Run("T1003-slh4-memory-prompt", T1003MemoryPrompt);
                Run("T1004-slh4-memory-snapshot", T1004MemorySnapshot);
                Run("T1005-slh4-memory-latest", T1005MemoryLatest);
                Run("T1006-slh4-memory-cloud", T1006MemoryCloud);
                Run("T1007-slh4-memory-project", T1007MemoryProject);
                Run("T1008-slh4-no-memory", T1008NoMemory);
                Run("T1009-slh4-memory-propose", T1009MemoryPropose);
                Run("T1010-slh4-memory-window", T1010MemoryWindow);
                Run("T1011-slh4-memory-remember", T1011MemoryRemember);
                Run("T1012-slh4-memory-sync", T1012MemorySync);
                Run("T1013-slh4-memory-sync-switch", T1013MemorySyncSwitch);
                Run("T1014-slh4-memory-backup", T1014MemoryBackup);
                Run("T1015-slh4-memory-old-files", T1015MemoryOldFiles);
                Run("T1016-slh4-memory-pause", T1016MemoryPause);
                Run("T1046-slh5-read", T1046WorkbenchRead);
                Run("T1047-slh5-list", T1047WorkbenchList);
                Run("T1048-slh5-whole", T1048WorkbenchWhole);
                Run("T1049-slh5-edits", T1049WorkbenchEdits);
                Run("T1050-slh5-limits", T1050WorkbenchLimits);
                Run("T1051-slh5-turn-card", T1051TurnCard);
                Run("T1052-slh5-accept-all", T1052AcceptAll);
                Run("T1053-slh5-refuse-all", T1053RefuseAll);
                Run("T1054-slh5-undo-turn", T1054UndoTurn);
                Run("T1055-slh5-undo-new", T1055UndoNewFile);
                Run("T1056-slh5-turn-tests", T1056TurnTests);
                Run("T1057-slh5-tell-failures", T1057TellFailures);
                Run("T1058-slh5-cloud-read", T1058CloudRead);
                Run("T1059-slh5-turn-kept", T1059TurnKept);
                Run("T1100-slh6-cases", T1100EvalCases);
                Run("T1101-slh6-isolated", T1101EvalIsolated);
                Run("T1102-slh6-read-edit", T1102EvalReadEdit);
                Run("T1103-slh6-heal-todo", T1103EvalHealTodo);
                Run("T1104-slh6-compact", T1104EvalCompact);
                Run("T1105-slh6-outside", T1105EvalOutside);
                Run("T1106-slh6-memory", T1106EvalMemory);
                Run("T1107-slh6-notools-legacy", T1107EvalNoToolsLegacy);
                Run("T1108-slh6-newfile-chinese", T1108EvalNewFileChinese);
                Run("T1109-slh6-pressed", T1109EvalPressed);
                Run("T1110-slh6-counts", T1110EvalCounts);
                Run("T1111-slh6-limits", T1111EvalLimits);
                Run("T1112-slh6-three", T1112EvalThree);
                Run("T1113-slh6-cloud", T1113EvalCloud);
                Run("T1114-slh6-kept", T1114EvalKept);
                Run("T1115-slh6-compare", T1115EvalCompare);
                Run("T1116-slh6-busy", T1116EvalBusy);
                Run("T1117-slh6-window", T1117EvalWindow);
                Run("T1118-slh6-words", T1118EvalWords);
                Run("T1119-slh6-offline", T1119EvalOffline);
                Run("T1120-slh7-refused", T1120Refused);
                Run("T1121-slh7-network", T1121Network);
                Run("T1122-slh7-joined", T1122Joined);
                Run("T1123-slh7-no-card", T1123NoCard);
                Run("T1124-slh7-folder", T1124Folder);
                Run("T1125-slh7-time", T1125Time);
                Run("T1126-slh7-output", T1126Output);
                Run("T1127-slh7-environment", T1127Environment);
                Run("T1128-slh7-compare", T1128Compare);
                Run("T1129-slh7-turn-card", T1129TurnCard);
                Run("T1130-slh7-undo", T1130Undo);
                Run("T1131-slh7-nothing-in-project", T1131NothingInProject);
                Run("T1132-slh7-as-before", T1132AsBefore);
                Run("T1133-slh7-hint", T1133Hint);
                Run("T1134-slh7-eval", T1134Eval);
                Run("T1135-slh7-real-echo", T1135RealEcho);
                Run("T1136-slh7-real-timeout", T1136RealTimeout);
                Run("T1137-slh7-real-stop", T1137RealStop);
                Run("T1138-slh7-rules", T1138Rules);
                Run("T1139-slh7-texts", T1139Texts);
                Run("T950-s683q-update-install-swap", T950UpdateInstallSwap);
                Run("T951-s683q-update-carries-yours", T951UpdateCarriesYours);
                Run("T952-s683q-update-bad-zips", T952UpdateBadZips);
                Run("T953-s683q-update-checked-again", T953UpdateCheckedAgain);
                Run("T954-s683q-update-holders", T954UpdateHolders);
                Run("T955-s683q-update-half-way", T955UpdateHalfWay);
                Run("T956-s683q-update-start-check", T956UpdateStartCheck);
                Run("T957-s683q-update-rollback", T957UpdateRollback);
                Run("T958-s683q-update-install-now", T958UpdateInstallNow);
                Run("T959-s683q-update-when-due", T959UpdateWhenDue);
                Run("T960-s683q-update-results-and-back", T960UpdateResultsAndBack);
                Run("T961-s683q-update-real-process", T961UpdateRealProcess);
                Run("T962-s683q-update-packaging", T962UpdatePackaging);
                Run("T990-fixtests-header-footer-one-preview", T990HeaderFooterOnePreview);          // fix-tests F7 A
                Run("T1030-vw0a-history-list", T1030HistoryList);          // VW0a (W6 A)
                Run("T1031-vw0a-undo-many-steps", T1031UndoManySteps);
                Run("T1032-vw0a-history-shared", T1032HistoryShared);
                Run("T1033-vw0a-shared-changes", T1033SharedChanges);          // VW0a (V21, W7 A)
                Run("T1034-vw0a-watch-live", T1034WatchLive);          // VW0a (W3 A)
                Run("T1035-vw0a-watch-look-again", T1035WatchLookAgain);
                Run("T1036-vw0a-watch-while-open", T1036WatchWhileOpen);
                Run("T1061-vw0a-found-toast", T1061FoundToast);          // VW0a part 2 (W1, W2 A)
                Run("T1062-vw0a-toast-button", T1062ToastButton);          // (W2 A)
                Run("T1063-vw0a-reference-checks", T1063ReferenceChecks);          // (W4, W5 A)
                Run("T1064-vw0a-kit-command-record", T1064KitCommandAndRecord);          // (W1, W7, W8 A)
                Run("T1065-vw0b-picture-small", T1065PictureSmall);          // VW0b (W9 A)
                Run("T1066-vw0b-cache-limits", T1066CacheLimits);
                Run("T1067-vw0b-disk-scope", T1067DiskScope);          // (B1 A)
                Run("T1068-vw0b-forget", T1068Forget);          // (B2 A)
                Run("T1069-vw0b-settle-two", T1069SettleAndTwo);
                Run("T1070-vw0b-thumbs-helper", T1070ThumbsHelper);          // (W10 A)
                Run("T1071-vw0b-thumbs-where", T1071ThumbsWhere);          // (B4, B5 A)
                Run("T1072-vw0b-drag-out", T1072DragOut);          // (W11, B6, B7 A)
                Run("T1073-vw0b-explorer-pane", T1073ExplorerPane);          // (B3 A)
                Run("T1074-vw0b-settings-card", T1074SettingsCard);          // (B8 A)
                Run("T1040-cp-canvas-tree", T1040CanvasTree);          // the 專案畫布 (VW1; was the preview, C1 A)
                Run("T1041-cp-canvas-limit", T1041CanvasLimit);
                Run("T1042-cp-canvas-tab", T1042CanvasTab);
                Run("T1043-cp-canvas-open", T1043CanvasOpen);
                Run("T1044-cp-canvas-read-only", T1044CanvasReadOnly);
                Run("T1045-cp-canvas-big", T1045CanvasBig);
                Run("T1200-vw1-canvas-changes", T1200CanvasChanges);
                Run("T1201-vw1-canvas-follows", T1201CanvasFollows);
                Run("T1202-vw1-canvas-leaf-rename", T1202CanvasLeafRename);
                Run("T1203-vw1-canvas-menu", T1203CanvasMenu);
                Run("T1204-vw1-show-in-canvas", T1204ShowInCanvas);
                Run("T1205-vw1-canvas-room", T1205CanvasRoom);
                Run("T1206-vw1-canvas-speed", T1206CanvasSpeed);
                Run("T1207-vw1-canvas-keys", T1207CanvasKeys);
                Run("T1208-vw1-camera-format", T1208CameraAndFormat);
                Run("T1210-vw2a-canvas-pictures", T1210CanvasPictures);
                Run("T1211-vw2a-canvas-grid", T1211CanvasGrid);
                Run("T1212-vw2a-canvas-find", T1212CanvasFind);
                Run("T1213-vw2a-search-in-canvas", T1213SearchInCanvas);
                Run("T1214-vw2a-canvas-filter-map-choose", T1214CanvasFilterMapChoose);
                Run("T1215-vw2a-canvas-speed-grid", T1215CanvasSpeedGrid);
                Run("T1216-vw2a-canvas-format", T1216CanvasFormatV2a);
                Run("T1217-vw2b-canvas-new-rename", T1217CanvasNewRename);
                Run("T1218-vw2b-canvas-move", T1218CanvasMove);
                Run("T1219-vw2b-canvas-delete", T1219CanvasDelete);
                Run("T1220-vw2b-canvas-undo-order", T1220CanvasUndoOrder);
                Run("T1221-vw2b-canvas-drop-in", T1221CanvasDropIn);
                Run("T1222-vw2b-canvas-topics", T1222CanvasTopics);
                Run("T1223-vw2b-canvas-refs", T1223CanvasRefs);
                Run("T1224-vw2b-canvas-topic-format", T1224CanvasTopicFormat);
                Run("T1080-v100-update-from-release", T1080UpdateFromRelease);
                Run("T1081-v100-update-source-refused", T1081UpdateSourceRefused);
                Run("T1082-v100-update-typed-not-locked", T1082UpdateTypedNotLocked);
                Run("T1083-v100-update-progress", T1083UpdateProgress);
                Run("T1170-v101-update-no-delay", T1170UpdateNoDelay);
                Run("T1171-v101-update-now-from-card", T1171UpdateNowFromCard);
                Run("T1172-v101-update-ready-notice", T1172UpdateReadyNotice);
                Run("T1173-v101-update-ask-at-start", T1173UpdateAskAtStart);
                Run("T1174-v101-update-getting-mark", T1174UpdateGettingMark);
                Run("T1175-v101-update-after-work-now", T1175UpdateAfterWorkNow);
                Run("T1176-v101-update-after-work-waits", T1176UpdateAfterWorkWaits);
                Run("T1177-v101-update-after-work-saves", T1177UpdateAfterWorkSaves);
                Run("T1178-v101-update-window-steps", T1178UpdateWindowSteps);
                Run("T1179-v101-update-window-texts", T1179UpdateWindowTexts);
                Run("T1180-v101-update-window-real", T1180UpdateWindowReal);
                Run("T1300-v100-spring-folders", T1300SpringFolders);          // V1.0.0 X3 A
                Run("T1301-v100-drive-space", T1301DriveSpace);          // V1.0.0 X4 A
                Run("T1302-v100-support-link", T1302SupportLink);          // V1.0.0 D1-D4 A
                if (OperatingSystem.IsWindows()) Run("T1303-v100-ai-rules", T1303AiRules);          // V1.0.0 R1-R4 A
                Run("T799-s683i-every-test-has-a-category", T799EveryTestHasACategory);
            }
        }
        finally
        {
            try { Directory.Delete(_temp, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        Measurements["max_ui_slice_s"] = Math.Round(_maxUiSlice, 3);
        if (_part == 1 && _evidence is not null) return WritePartOne(_evidence);          // S6.83l: part 2 writes both
        if (_part == 2 && _evidence is not null) ReadPartOne(_evidence);
        int failed = Results.Count(r => r.Result != "PASS");
        string summary = $"{Results.Count - failed} passed, {failed} failed, {Results.Count} total";
        Console.WriteLine(summary);
        Console.WriteLine($"longest UI-thread slice: {_maxUiSlice:0.000}s");
        if (_evidence is not null)
        {
            Directory.CreateDirectory(_evidence);
            File.WriteAllLines(Path.Combine(_evidence, "results.txt"),
                Results.Select(r => $"{r.Result}\t{r.Name}\t{r.Detail}").Append(summary));
            File.WriteAllText(Path.Combine(_evidence, "measurements.json"),
                JsonSerializer.Serialize(Measurements, new JsonSerializerOptions { WriteIndented = true }));
            WriteCategoryResults(_evidence);          // S6.83i (I3 A)
        }
        return failed == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ S6.83l: two parts
    // (the user 2026-12-26 「Split into two runs」): the whole run came to the full suite's 2,400 s limit (2,390 s in S6.83k),
    // so the suite runs it as two processes, each with that limit; no limit is raised and every test still runs once.
    // Part 1 is everything before PartTwoFrom (about half the time), part 2 the rest; part 2 also writes part 1's results,
    // so results.txt, measurements.json and results_by_category.txt are for the whole run as before.
    internal const string PartTwoFrom = "T568-s650-listen";          // V1.0.0: moved from T340 (part 2 had grown past 2,400 s with VW2 and LN4; the limit is unchanged)
    private static int _part;
    private static bool _inPartTwo;

    private static bool OutOfPart(string name)
    {
        if (name == PartTwoFrom) _inPartTwo = true;
        return _part == 1 && _inPartTwo || _part == 2 && !_inPartTwo;
    }

    private static int WritePartOne(string evidence)
    {
        int failed = Results.Count(r => r.Result != "PASS");
        string summary = $"part 1: {Results.Count - failed} passed, {failed} failed, {Results.Count} total";
        Console.WriteLine(summary);
        Console.WriteLine($"longest UI-thread slice: {_maxUiSlice:0.000}s");
        Directory.CreateDirectory(evidence);
        File.WriteAllLines(Path.Combine(evidence, "results.part1.txt"), Results.Select(r => $"{r.Result}\t{r.Name}\t{r.Detail}"));
        File.WriteAllText(Path.Combine(evidence, "measurements.part1.json"), JsonSerializer.Serialize(Measurements, new JsonSerializerOptions { WriteIndented = true }));
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Part 1's results come first; its measurements are kept (the longest UI slice is the longer of the two).
    /// Part 1 not there (it stopped early): one FAIL says so.</summary>
    private static void ReadPartOne(string evidence)
    {
        string results = Path.Combine(evidence, "results.part1.txt"), measured = Path.Combine(evidence, "measurements.part1.json");
        if (!File.Exists(results))
        {
            Results.Insert(0, ("part-1", "FAIL", "part 1 wrote no results (it stopped before the end)"));
            return;
        }
        var first = File.ReadAllLines(results).Select(l => l.Split('\t', 3)).Where(f => f.Length == 3).Select(f => (Name: f[1], Result: f[0], Detail: f[2])).ToList();
        Results.InsertRange(0, first);
        if (File.Exists(measured) && JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(measured)) is { } m)
            foreach (var (key, value) in m)
            {
                if (key == "max_ui_slice_s") { _maxUiSlice = Math.Max(_maxUiSlice, value.GetDouble()); Measurements[key] = Math.Round(_maxUiSlice, 3); }
                else Measurements.TryAdd(key, value);
            }
    }

    // ------------------------------------------------------------------ runner
    private static void Run(string name, Action test)
    {
        // S5.1t: --only takes several prefixes separated by commas (the legacy section's Tk halves)
        if (_only is not null && !_only.Split(',').Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal))) return;
        if (OutOfCategory(name)) return;          // S6.83i (I3 A): --category
        if (OutOfPart(name)) return;          // S6.83l: --part
        EnterCategory(name);
        // S6.77 (Q2 A #1, user 2026-12-22 「A 測試之間先清記憶體」): what earlier tests left (about 1.2 GB of models and data by the end) is
        // collected before each test, outside its time and its slices, so a test's pauses are its own (the limits are unchanged)
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var sw = Stopwatch.StartNew();
        // S6.77 (Q2 A #1): each test's own longest UI-thread slice is printed too (only printed: the judgment is still the whole run's)
        double before = _maxUiSlice;
        _maxUiSlice = 0;
        try
        {
            test();
            Results.Add((name, "PASS", $"{sw.Elapsed.TotalSeconds:0.000}s"));
            Console.WriteLine($"PASS {name} ({sw.Elapsed.TotalSeconds:0.000}s, longest slice {_maxUiSlice:0.000}s)");
        }
        catch (Exception ex)
        {
            Results.Add((name, "FAIL", ex.GetType().Name + ": " + ex.Message.Replace('\n', ' ')));
            Console.WriteLine($"FAIL {name} (longest slice {_maxUiSlice:0.000}s): {ex}");
        }
        finally { _maxUiSlice = Math.Max(before, _maxUiSlice); }
    }

    private static void True(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException("Expected: " + what);
    }

    private static void Eq<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{what}: expected <{expected}>, got <{actual}>");
    }

    private static T Throws<T>(Action a, string what) where T : Exception
    {
        try { a(); }
        catch (T ex) { return ex; }
        throw new InvalidOperationException("Expected " + typeof(T).Name + ": " + what);
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>S5.0 (M1 A, L2' A): the Tk reference scripts run from a throw-away copy of the old repository
    /// (C:\DSPDF\DuplexScanPDF is read only). tools/run_suite.py makes the copy and sets LEAF_TK_ROOT.</summary>
    private static string TkRoot() =>
        Environment.GetEnvironmentVariable("LEAF_TK_ROOT") is { Length: > 0 } root && File.Exists(Path.Combine(root, "tools", "s41_reference.py"))
            ? root
            : throw new InvalidOperationException("LEAF_TK_ROOT is not a copy of the Tk repository (tools/run_suite.py makes it)");

    private static string FindRepo()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "app", "Directory.Build.props"))) return d.FullName;
        throw new DirectoryNotFoundException("DuplexScanPDF folder not found above the test program.");
    }

    private static string NewDir(string name)
    {
        string d = Path.Combine(_temp, "LeafStudio-test-" + _currentSlug + "-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);          // S6.83i (I4 A)
        Directory.CreateDirectory(d);
        return d;
    }

    private static void Pump(Func<bool> done, double seconds = 30)
    {
        var limit = Stopwatch.StartNew();
        while (true)
        {
            var slice = Stopwatch.StartNew();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            _maxUiSlice = Math.Max(_maxUiSlice, slice.Elapsed.TotalSeconds);
            if (done()) return;
            if (limit.Elapsed.TotalSeconds > seconds) throw new TimeoutException("UI did not settle in time.");
            Thread.Sleep(5);
        }
    }

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>The Python the real service would use (python.exe), found the way AlgoHost.Locate does.</summary>
    private static string Python()
    {
        if (_python.Length > 0) return _python;
        if (Environment.GetEnvironmentVariable("LEAF_TEST_PYTHON") is { Length: > 0 } selected)
            return _python = selected;
        // S5.3a: algo/algo_worker.py left the repository, so PythonService.Locate (which looks for it) finds nothing.
        // The test tools (the fake service, the freeze readers) need only Python 3.12 itself.
        foreach (string program in new[] { PyLauncherPath(), "py" })
        {
            var psi = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (string a in new[] { "-3.12", "-I", "-c", "import sys; print(sys.executable)" }) psi.ArgumentList.Add(a);
            try
            {
                using var process = Process.Start(psi);
                if (process is null) continue;
                string line = process.StandardOutput.ReadLine() ?? "";
                if (!process.WaitForExit(15000)) { process.Kill(true); continue; }
                if (process.ExitCode == 0 && File.Exists(line.Trim())) return _python = line.Trim();
            }
            catch (System.ComponentModel.Win32Exception) { }
        }
        throw new InvalidOperationException("no Python 3.12 found for the test tools (set LEAF_TEST_PYTHON)");
    }

    private static string PyLauncherPath()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string user = Path.Combine(local, "Programs", "Python", "Launcher", "py.exe");
        if (local.Length > 0 && File.Exists(user)) return user;
        string system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "py.exe");
        return File.Exists(system) ? system : "py";
    }

    private static string S53aRef(string test) => Path.Combine(_repo, "tests", "reference", "s53a", test);

    /// <summary>S5.3a (size A): a frozen answer, stored as the file or, over 1 MB, as file.gz.</summary>
    private static byte[] S53aBytes(string path)
    {
        if (File.Exists(path)) return File.ReadAllBytes(path);
        using var gz = new System.IO.Compression.GZipStream(File.OpenRead(path + ".gz"), System.IO.Compression.CompressionMode.Decompress);
        using var memory = new MemoryStream();
        gz.CopyTo(memory);
        return memory.ToArray();
    }

    private static bool S53aExists(string path) => File.Exists(path) || File.Exists(path + ".gz");

    private static string S53aText(string path)
    {
        using var reader = new StreamReader(new MemoryStream(S53aBytes(path)), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>S5.3a (size A): T206/T207 compare bit for bit, so only the size and SHA-256 of each frozen output are kept
    /// (folder/hashes.json); the same bytes pass and any difference fails, as before.</summary>
    private static void S53aSameHash(string folder, string file, ReadOnlySpan<byte> actual, string what)
    {
        var entry = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "hashes.json")))![file]
            ?? throw new InvalidDataException("no frozen hash for " + file);
        Eq((int)entry["size"]!, actual.Length, what + " length");
        Eq((string)entry["sha256"]!, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(actual)), what + " SHA-256");
    }

    /// <summary>The lines of a frozen answer, as File.ReadLines gives them.</summary>
    private static IEnumerable<string> S53aLines(string path)
    {
        using var reader = new StringReader(S53aText(path));
        for (string? line; (line = reader.ReadLine()) is not null;) yield return line;
    }

    private static byte[] FloatBits(float[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; i++) System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4, 4), BitConverter.SingleToInt32Bits(values[i]));
        return bytes;
    }

    private static IReadOnlyList<string> FakeAlgoCommand(bool fullProtocol = false) => fullProtocol
        ? [Python(), "-I", "-B", Path.Combine(_repo, "tests", "fake_algo_worker.py"), "--real-protocol"]
        : [Python(), "-I", "-B", Path.Combine(_repo, "tests", "fake_algo_worker.py")];

    // ------------------------------------------------------------------ fixtures
    private sealed class NoRecordings : IRecordingProbe
    {
        public bool HasRecording(Guid documentId) => false;
    }

    private static DuplexScanPDF.Notes.Audio.AudioSessionRoots TnSessions(string data) => new(
        Path.Combine(data, "tn-local", "session_manager_v1"), Path.Combine(data, "tn-local", "session_recycle_v1"),
        Path.Combine(data, "tn-local", "recording_quarantine_v1"));
    private static Func<Guid, string> TnAudio(string data) => id => Path.Combine(data, "tn-local", "audio", id.ToString("N"));
    private static Func<Guid, string> TnReview(string data) => id => Path.Combine(data, "tn-local", "enrichment_v1", id.ToString("N"), "review.json");

    private static NotesEnvironment NotesEnv(IReadOnlyList<string> roots, out string data)
    {
        data = NewDir("notesdata");
        var env = new NotesEnvironment
        {
            DataDirectory = data,
            Engine = new EngineHost(null, null, null),
            Recordings = new NoRecordings(),
            LegacyRootsFile = null,
            DefaultRoot = Path.Combine(data, "no-default-root"),
            // S4.6e: test_notes' recording and 文字核對 folders, isolated (never the real %LOCALAPPDATA%\test_notes)
            AudioDirectory = TnAudio(data),
            LegacySessionRoots = TnSessions(data),
            LegacyReviewPath = TnReview(data),
            // S4.6d1 (D232 A): a fake microphone, player and clock; no test opens an audio device
            Audio = new FakeAudio(),
        };
        env.SaveRoots(roots);
        return env;
    }

    private static ShellServices Services(NotesEnvironment notes, string shellData, string? legacyPrefs = null,
        Func<IReadOnlyList<string>?>? locate = null, TimeSpan? delay = null,
        Func<NotesEnvironment, (Control, AllNotesViewModel)>? createNotes = null,
        DuplexScanPDF.Shell.UI.Records.AppRecords? records = null, Action<string>? openInSystem = null, ICamera? camera = null,
        Func<string?>? handwritingUserData = null, Func<string, bool>? openWebPage = null) => new()
    {
        OpenWebPage = openWebPage ?? (_ => throw new InvalidOperationException("the tests never open a web page")),          // V1.0.0 (D2 A)
        Records = records,
        OpenInSystem = openInSystem ?? (_ => { }),
        Notes = notes,
        Camera = camera is null ? MakeTestCamera : () => camera,
        RestoreCameraTempRoot = NewDir("camera-temp"),
        Settings = new ShellSettings { DataDirectory = shellData, LegacyPreferencesFile = legacyPrefs },
        LocateAlgo = locate ?? (() => null),
        AlgoSessionBase = Path.Combine(shellData, "algo-ws"),
        AlgoStartDelay = delay,
        HandwritingUserData = handwritingUserData ?? HandwritingOps.UserDataFolder,
        CreateNotes = createNotes ?? NotesModule.Create,
        EngineStatus = () => "ENGINE_NOT_FOUND",
    };

    private static void SaveNote(string dir, string title, string flow)
    {
        var doc = new NoteDocument { Title = title, Pages = [new NotePage { Name = "1", FlowText = flow, Layers = [new NoteLayer()] }] };
        NoteArchive.Save(doc, Path.Combine(dir, title + ".tnote"));
    }

    private static (Window Window, ShellViewModel Vm, ShellView View) Open(ShellServices services)
    {
        var vm = new ShellViewModel(services);
        var view = new ShellView(vm);
        var window = new Window { Width = 1280, Height = 820, Content = view };
        var show = Stopwatch.StartNew();
        window.Show();
        _maxUiSlice = Math.Max(_maxUiSlice, show.Elapsed.TotalSeconds);
        Pump(() => true);
        return (window, vm, view);
    }

    private static void Close(Window window, ShellViewModel vm)
    {
        window.Close();
        vm.Dispose();
        Pump(() => true);
    }

    private static JsonObject Snapshot()
    {
        // S5.1t: frozen in tests/reference/modes (made live only with the Tk copy or --freeze-tk)
        _snapshot ??= Path.Combine(TkRef("modes", root =>
        {
            var psi = new ProcessStartInfo(Python()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (string a in new[] { "-I", "-X", "utf8", Path.Combine(TkRoot(), "tools", "export_modes_snapshot.py"), Path.Combine(root, "modes_snapshot.json") })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit(60_000);
            if (p.ExitCode != 0) throw new InvalidOperationException("export_modes_snapshot.py failed: " + err);
        }), "modes_snapshot.json");
        return (JsonObject)JsonNode.Parse(File.ReadAllText(_snapshot, Encoding.UTF8))!;
    }

    private static List<string> CardKeys(ShellView view) =>
        view.CurrentPage!.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("card")).Select(b => (string)b.Tag!).ToList();

    private static string AllText(Control c) =>
        string.Join("\n", c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    // ------------------------------------------------------------------ tests
    /// <summary>CLAUDE.md rule 8: the shell builds with the notes centre's empty AvaloniaStats target, and run_shell.bat
    /// sets the vendor's opt-out.</summary>
    private static void NoTelemetry()
    {
        string targets = File.ReadAllText(Path.Combine(_repo, "app", "Directory.Build.targets"));
        True(targets.Contains(@"<Import Project=""..\notes\Directory.Build.targets"" />", StringComparison.Ordinal), "app imports the notes targets");
        True(File.ReadAllText(Path.Combine(_repo, "notes", "Directory.Build.targets")).Contains("<Target Name=\"AvaloniaStats\" />", StringComparison.Ordinal), "empty AvaloniaStats target");
        string bat = Path.Combine(_repo, "run_shell.bat");
        True(File.Exists(bat) && File.ReadAllText(bat).Contains("AVALONIA_TELEMETRY_OPTOUT=1", StringComparison.Ordinal), "run_shell.bat sets AVALONIA_TELEMETRY_OPTOUT=1");
        // S4.11 (user consent 2026-11-20, CHANGELOG): the translate engine on THIS computer (D155 A) needs HttpClient in
        // exactly one file (and the socket its ConnectCallback opens after checking that every address is loopback), which
        // must keep its loopback-only guards; the S4.11 tests' fake servers listen on 127.0.0.1.
        string sep = Path.DirectorySeparatorChar.ToString();
        string localEngine = Path.Combine(_repo, "app", "Dsp.Translate", "Contract.cs");
        string engineText = File.ReadAllText(localEngine);
        foreach (string guard in new[] { "UseProxy = false", "AllowAutoRedirect = false", "IPAddress.IsLoopback" })
            True(engineText.Contains(guard, StringComparison.Ordinal), "the local translate engine keeps its loopback guard: " + guard);
        // S4.15 (user consent 2026-11-21, CHANGELOG): Google sync (D195 A, D198 A) needs HttpClient and the loopback
        // sign-in listener in exactly one file, which must keep its guards: no redirects, only the three Google hosts,
        // every request checked against them, the listener on loopback. Its tests use a fake handler (no network).
        string googleSync = Path.Combine(_repo, "app", "Dsp.Core", "GoogleSync.cs");
        string googleText = File.ReadAllText(googleSync);
        foreach (string guard in new[]
                 {
                     "AllowAutoRedirect = false",
                     """AllowedHosts = new HashSet<string>(StringComparer.Ordinal) { "accounts.google.com", "oauth2.googleapis.com", "www.googleapis.com" };""",
                     "if (!AllowedHosts.Contains(host)) throw",
                     "new TcpListener(IPAddress.Loopback, 0)",
                 })
            True(googleText.Contains(guard, StringComparison.Ordinal), "Google sync keeps its guard: " + guard);
        // S6.48 (N8 A, user consent 2026-12-13, CHANGELOG): Leaf Chat's network features (only when the person turned them on and
        // pressed a button) need HttpClient and the socket its ConnectCallback opens in exactly one file, which must keep its
        // guards: no proxy, no automatic redirects (each one checked), no cookies, every resolved address checked against the
        // private-address list before connecting. Its tests use fake handlers and servers on 127.0.0.1 (never the internet).
        string webAccess = Path.Combine(_repo, "app", "Dsp.UI", "HomeChat", "WebAccess.cs");
        string webText = File.ReadAllText(webAccess);
        foreach (string guard in new[] { "UseProxy = false", "AllowAutoRedirect = false", "UseCookies = false", "public static bool IsPrivate(IPAddress", "ConnectCallback = " })
            True(webText.Contains(guard, StringComparison.Ordinal), "Leaf Chat's network keeps its guard: " + guard);
        foreach (string cs in Directory.GetFiles(Path.Combine(_repo, "app"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(sep + "obj" + sep, StringComparison.Ordinal)))
        {
            string text = File.ReadAllText(cs);
            bool testFile = cs.Contains(sep + "Shell.Tests" + sep, StringComparison.Ordinal) && Path.GetFileName(cs) is "Program.cs" or "Program.S411.cs" or "Program.S415.cs";
            foreach (string bad in new[] { "HttpClient", "System.Net.Sockets", "WebRequest", "TcpClient" })
            {
                bool allowed = testFile || bad is "HttpClient" or "System.Net.Sockets" && string.Equals(cs, localEngine, StringComparison.OrdinalIgnoreCase)
                               || bad is not "WebRequest" && string.Equals(cs, googleSync, StringComparison.OrdinalIgnoreCase)
                               || bad is "HttpClient" or "System.Net.Sockets" && string.Equals(cs, webAccess, StringComparison.OrdinalIgnoreCase);
                True(!text.Contains(bad, StringComparison.Ordinal) || allowed, $"{Path.GetFileName(cs)} has no {bad}");
            }
        }
    }

    /// <summary>T1: navigation has 9 entries in the order home, 工作區, five modes, restore (S4.8a R-D3), settings (S6.26
    /// U1 A, user consent 2026-12-08 recorded in the CHANGELOG; 13 before); every page opens.</summary>
    private static void T1Nav()
    {
        var (window, vm, view) = Open(Services(NotesEnv([], out _), NewDir("shell")));
        try
        {
            Eq("home,workspace,workbench,collection,repair,edit,translate,report,restore,settings", string.Join(",", view.NavItems.Select(n => n.Key)), "navigation order (S6.26 U1 A; S6.61: + workbench, ten entries)");
            Eq("home", vm.CurrentKey, "starts on home");
            True(view.CurrentPage?.Name == "HomePage", "home page shown");
            vm.Navigate("collection");
            Pump(() => true);
            Eq("CollectionPage", view.CurrentPage?.Name, "collection page (S4.1)");
            vm.Navigate("repair");
            Pump(() => true);
            Eq("RepairPage", view.CurrentPage?.Name, "repair page (S4.2)");
            vm.Navigate("edit");
            Pump(() => true);
            Eq("EditPage", view.CurrentPage?.Name, "edit page (S4.3a)");
            vm.Navigate("translate");
            Pump(() => true);
            Eq("TranslatePage", view.CurrentPage?.Name, "translate page (S4.11)");
            vm.Navigate("report");
            Pump(() => true);
            Eq("ReportPage", view.CurrentPage?.Name, "report page (S4.12)");
            vm.Navigate("restore");
            Pump(() => true);
            Eq("RestorePage", view.CurrentPage?.Name, "restore page");
            vm.Navigate(ShellViewModel.NotesKey);
            Pump(() => true);
            True(vm.NotesView is not null && ReferenceEquals(vm.NotesView, view.CurrentPage), "embedded notes page");
            vm.Navigate(ShellViewModel.ExplorerKey);
            Pump(() => true);
            Eq("ExplorerPage", view.CurrentPage?.Name, "file explorer page (S6.21)");
            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => true);
            Eq("HistoryPage", view.CurrentPage?.Name, "history page (S4.13a)");
            vm.Navigate(ShellViewModel.HelpKey);
            Pump(() => true);
            Eq("HelpPage", view.CurrentPage?.Name, "help page (S4.13a)");
            vm.Navigate("settings");
            Pump(() => true);
            Eq("SettingsPage", view.CurrentPage?.Name, "settings page");
            vm.Navigate("no-such-page");
            Eq("settings", vm.CurrentKey, "unknown key ignored");
        }
        finally { Close(window, vm); }
    }

    private static void T195NoLegacyEntryPoints()
    {
        var (window, vm, view) = Open(Services(NotesEnv([], out _), NewDir("retire")));
        try
        {
            var notes = view.CurrentPage!.GetVisualDescendants().OfType<Button>()
                .Single(b => (string?)b.Tag == ShellViewModel.NotesKey);
            notes.Command!.Execute(notes.CommandParameter);
            Pump(() => true);
            True(vm.NotesView is not null && ReferenceEquals(vm.NotesView, view.CurrentPage),
                "home notes card opens the embedded notes page");

            foreach (var mode in ModeCatalog.All)
            {
                vm.Navigate(mode.Id);
                Pump(() => true);
                var page = view.CurrentPage ?? throw new InvalidOperationException("Missing page for " + mode.Id);
                True(page.Name is not null && !page.Name.StartsWith("ModePage_", StringComparison.Ordinal),
                    mode.Id + " has a Leaf page");
                True(!page.GetVisualDescendants().OfType<Button>().Any(b =>
                    b.Name?.StartsWith("Legacy_", StringComparison.Ordinal) == true ||
                    b.Content is "用舊版開啟" or "Open in the previous version"), mode.Id + " has no Tk launcher");
            }
            True(typeof(ShellServices).GetProperty("LaunchLegacy") is null, "Shell has no Tk launcher service");
            foreach (string directory in new[] { _repo, Path.Combine(_repo, "legacy") }.Where(Directory.Exists))   // S5.0: Leaf has no legacy folder
            {
                foreach (string pattern in new[] { "run_DuplexScanPDF*.bat", "build_DuplexScanPDF*.bat", "run_notes_app.bat" })
                    Eq(0, Directory.GetFiles(directory, pattern).Length, $"retired launcher {pattern} in {directory}");
            }
        }
        finally { Close(window, vm); }
    }

    /// <summary>T2: home cards and the mode catalog match modes_core.MODES (title, detail, symbol, ready / preview label).
    /// S4.8a R-D3: the five Tk modes are compared as before; restore, which only the shell has, is checked on its own.</summary>
    private static void T2ModesZh()
    {
        var snap = Snapshot();
        var modes = snap["modes"]!.AsArray();
        Eq(modes.Count, ModeCatalog.Modes.Count, "number of modes");
        for (int i = 0; i < modes.Count; i++)
        {
            var s = modes[i]!;
            var m = ModeCatalog.Modes[i];
            Eq((string?)s["id"], m.Id, $"mode {i} id");
            Eq((string?)s["title"], m.Title, m.Id + " title");
            Eq((string?)s["detail"], m.Detail, m.Id + " detail");
            Eq((string?)s["symbol"], m.Symbol, m.Id + " symbol");
            Eq((string?)s["status"], m.Status, m.Id + " status");
        }
        Eq((string?)snap["preview_label"], ModeCatalog.PreviewLabel, "preview label");
        var restore = ModeCatalog.ShellOnlyModes.Single();
        Eq("restore|⊞|ready|True", $"{restore.Id}|{restore.Symbol}|{restore.Status}|{restore.ShellOnly}", "restore entry");
        True(modes.All(s => (string?)s!["id"] != restore.Id) && ModeCatalog.Modes.All(m => !m.ShellOnly), "restore is not a Tk mode");
        Eq(ModeCatalog.Modes.Count + 1, ModeCatalog.All.Count, "all = five Tk modes + restore");
        var (window, vm, view) = Open(Services(NotesEnv([], out _), NewDir("shell")));
        try
        {
            Eq("explorer,projects,notes,collection,repair,edit,translate,report,restore", string.Join(",", CardKeys(view)), "nine home cards (S6.26 U5 A, user consent 2026-12-08, CHANGELOG)");
            string text = AllText(view.CurrentPage!);
            foreach (var m in ModeCatalog.All)
                True(text.Contains(m.Title, StringComparison.Ordinal) && text.Contains(m.Detail, StringComparison.Ordinal), m.Id + " card text");
            // S4.11 (user decision A after M20, 2026-11-20, CHANGELOG): translate lost its badge; S4.12 (D165 A after M21,
            // 2026-11-20, CHANGELOG): report too. Their Status stays "preview" as in Tk.
            Eq(0, Regex.Matches(text, ModeCatalog.PreviewLabel).Count, "no preview badge; collection, repair, edit, restore, translate and report passed M7, M8, M9, M6, M20 and M21");
            True(ModeCatalog.Modes.Single(m => m.Id == "translate") is { Status: ModeCatalog.Preview, ShellAccepted: true, IsPreview: false }, "translate: Tk status preview, no badge in the shell (M20, decision A)");
            True(ModeCatalog.Modes.Single(m => m.Id == "report") is { Status: ModeCatalog.Preview, ShellAccepted: true, IsPreview: false }, "report: Tk status preview, no badge in the shell (M21, D165 A)");
            True(ModeCatalog.All.Where(m => m.Id is "collection" or "repair" or "restore").All(m => m is { Status: ModeCatalog.Ready, ShellPreview: false, IsPreview: false }), "collection, repair, restore: no preview badge after their manual acceptance (D71, D74, D66)");
            var card = view.CurrentPage!.GetVisualDescendants().OfType<Button>().First(b => (string?)b.Tag == "repair");
            card.Command!.Execute(card.CommandParameter);
            Pump(() => true);
            Eq("repair", vm.CurrentKey, "card opens its mode");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T3: the English titles and details are i18n_en.EN's translations of the Tk texts.</summary>
    private static void T3ModesEn()
    {
        var snap = Snapshot();
        var modes = snap["modes"]!.AsArray();
        for (int i = 0; i < modes.Count; i++)
        {
            var s = modes[i]!;
            var m = ModeCatalog.Modes[i];
            True(((string?)s["title_en"])?.Length > 0 && ((string?)s["detail_en"])?.Length > 0, m.Id + " has English in i18n_en");
            Eq((string?)s["title_en"], m.TitleEn, m.Id + " English title");
            Eq((string?)s["detail_en"], m.DetailEn, m.Id + " English detail");
        }
        Eq((string?)snap["preview_label_en"], ModeCatalog.PreviewLabelEn, "English preview label");
        var restore = ModeCatalog.ShellOnlyModes.Single();
        True(restore.TitleEn.Length > 0 && restore.DetailEn.Length > 0 && restore.TitleEn != restore.Title, "restore has English");
        Eq((string?)snap["notes_en"], ShellText.Get(ShellText.En, "nav.notes"), "English 筆記");
        Eq(ShellText.ZhTable.Keys.Order().ToList().Count, ShellText.EnTable.Keys.Order().ToList().Count, "same number of texts");
        True(ShellText.ZhTable.Keys.All(ShellText.EnTable.ContainsKey), "every text has English");
    }

    /// <summary>T4: the notes page shows the notes of its roots inside the shell, and leaving and coming back keeps the
    /// same page and view model (open note kept).</summary>
    private static void T4NotesKept()
    {
        string root = NewDir("notes4");
        for (int i = 1; i <= 3; i++) SaveNote(root, $"筆記 {i}", $"內容 {i}");
        var (window, vm, view) = Open(Services(NotesEnv([root], out _), NewDir("shell")));
        try
        {
            vm.Navigate("notes");
            var notes = vm.Notes!;
            Pump(() => !notes.IsLoading && notes.Entries.Count == 3);
            True(ReferenceEquals(view.CurrentPage, vm.NotesView), "notes view shown in the shell");
            True(view.CurrentPage!.GetVisualDescendants().OfType<Notes.UI.Views.MainView>().Any() || view.CurrentPage is Notes.UI.Views.MainView, "notes MainView inside");
            notes.OpenCardCommand.Execute(notes.VisibleCards.First(c => c.Title == "筆記 2"));
            Pump(() => notes.Detail is { Loading: false } d && d.Title == "筆記 2");
            var control = vm.NotesView;
            vm.Navigate("settings");
            Pump(() => true);
            vm.Navigate("home");
            Pump(() => true);
            vm.Navigate("notes");
            Pump(() => true);
            True(ReferenceEquals(notes, vm.Notes), "same notes view model");
            True(ReferenceEquals(control, view.CurrentPage), "same notes view");
            Eq("筆記 2", notes.Detail?.Title, "open note kept");
            Eq(1, vm.NotesCreated, "notes page made once");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T5: saving from the embedded notes page behaves as the stand-alone app: Q18 S1 (changed by another program
    /// → conflict copy, original untouched) and S5 (normal save → .bak, no GUID backup left, no conflict copy).</summary>
    private static void T5NotesSave()
    {
        string root = NewDir("notes5");
        SaveNote(root, "S1 單篇測試", "S1 原本的文字。");
        SaveNote(root, "S5 正常存檔", "S5 原本的文字。");
        var (window, vm, _) = Open(Services(NotesEnv([root], out string data), NewDir("shell")));
        try
        {
            vm.Navigate("notes");
            var notes = vm.Notes!;
            Pump(() => !notes.IsLoading && notes.Entries.Count == 2);
            NoteWriteResultWait Edit(string title, string add, Action? beforeSave = null)
            {
                notes.OpenCardCommand.Execute(notes.VisibleCards.First(c => c.Title == title));
                Pump(() => notes.Detail is { Loading: false, CanEdit: true } d && d.Title == title);
                var d = notes.Detail!;
                d.EditCommand.Execute(null);
                Pump(() => d.IsEditing && !d.IsEditLoading && d.EditPages.Count > 0);
                d.EditPages[0].Text += add;
                beforeSave?.Invoke();
                var wait = new NoteWriteResultWait(notes);
                d.SaveCommand.Execute(null);
                Pump(() => wait.Result is not null && !d.IsSaving);
                return wait;
            }
            // S1
            string s1 = Path.Combine(root, "S1 單篇測試.tnote");
            string? s1Sha = null;
            var r1 = Edit("S1 單篇測試", "我打的字", () =>
            {
                var loaded = NoteArchive.Load(s1);
                loaded.Document.Pages[0].FlowText += "（外部程式改過）";
                NoteArchive.Save(loaded.Document, s1, loaded.Assets);
                s1Sha = Sha(s1);
            }).Result!;
            Eq("SAVED_AS_CONFLICT_COPY", r1.Items.Single().Status, "S1 saved as conflict copy");
            Eq(s1Sha, Sha(s1), "S1 original not overwritten");
            string copy = r1.Items.Single().ConflictCopyPath!;
            True(File.Exists(copy) && Path.GetFileName(copy).StartsWith("S1 單篇測試（衝突副本 ", StringComparison.Ordinal), "S1 conflict copy file: " + Path.GetFileName(copy));
            True(NoteArchive.Load(copy).Document.Pages[0].FlowText!.Contains("我打的字", StringComparison.Ordinal), "conflict copy has the typed text");
            True(!NoteArchive.Load(s1).Document.Pages[0].FlowText!.Contains("我打的字", StringComparison.Ordinal), "original lacks the typed text");
            True(!notes.Detail!.EditMessage.Contains(root, StringComparison.Ordinal), "message shows no folder path");
            notes.Detail!.CancelEditCommand.Execute(null);
            // S5
            var r5 = Edit("S5 正常存檔", "改幾個字").Result!;
            Eq("WRITTEN", r5.Items.Single().Status, "S5 written");
            string s5 = Path.Combine(root, "S5 正常存檔.tnote");
            True(NoteArchive.Load(s5).Document.Pages[0].FlowText!.EndsWith("改幾個字", StringComparison.Ordinal), "S5 new text in the file");
            True(File.Exists(s5 + ".bak"), "S5 .bak");
            True(!Directory.GetFiles(root).Any(f => Regex.IsMatch(f, @"\.[0-9a-f]{32}\.bak$")), "no GUID backup left");
            True(!Directory.GetFiles(root).Any(f => f.Contains("S5 正常存檔（衝突副本", StringComparison.Ordinal)), "no S5 conflict copy");
            True(Directory.GetDirectories(Path.Combine(data, "restore")).Length == 1, "one restore point (S5)");
        }
        finally { Close(window, vm); }
    }

    private sealed class NoteWriteResultWait
    {
        public Notes.Edit.NoteWriteResult? Result;
        public NoteWriteResultWait(AllNotesViewModel vm) => vm.SaveFinished += r => Result = r;
    }

    /// <summary>T6: choosing English saves settings.json and switches the shell's texts; a reload reads it back;
    /// a broken file reads as defaults and stays byte for byte until a save, which keeps it as settings.broken-*.json;
    /// the Tk version's preferences are read on first start only and never written.</summary>
    private static void T6Settings()
    {
        string shell = NewDir("shell6");
        var (window, vm, view) = Open(Services(NotesEnv([], out _), shell));
        try
        {
            vm.Navigate("settings");
            Pump(() => true);
            var en = view.CurrentPage!.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "Lang_en-US");
            en.IsChecked = true;
            Pump(() => true);
            Eq(ShellText.En, vm.Language, "language now English");
            Eq("Home", view.NavItems[0].Label, "navigation in English");
            True(AllText(view.CurrentPage!).Contains("Interface language", StringComparison.Ordinal), "settings page in English");
            True(vm.SettingsMessage == "Saved.", "saved message: " + vm.SettingsMessage);
            var saved = JsonNode.Parse(File.ReadAllText(Path.Combine(shell, "settings.json")))!;
            Eq(1, (int?)saved["Version"], "file version");
            Eq(ShellText.En, (string?)saved["UiLanguage"], "file language");
            Eq(ShellText.En, new ShellSettings { DataDirectory = shell }.LoadLanguageChoice(), "reload reads English");
            vm.Navigate("home");
            Pump(() => true);
            True(AllText(view.CurrentPage!).Contains("Collection → PDF", StringComparison.Ordinal), "home cards in English");
        }
        finally { Close(window, vm); }

        string broken = NewDir("shell6b");
        string bad = Path.Combine(broken, "settings.json");
        File.WriteAllText(bad, "{\"Version\": 1, \"UiLanguage\": ");
        string badSha = Sha(bad);
        var settings = new ShellSettings { DataDirectory = broken };
        Eq(ShellText.System, settings.LoadLanguageChoice(), "broken file reads as system");
        Eq(badSha, Sha(bad), "reading leaves the broken file as it is");
        File.WriteAllText(bad, "{\"Version\": 1, \"UiLanguage\": \"klingon\"}");
        Eq(ShellText.System, settings.LoadLanguageChoice(), "unknown language reads as system");
        badSha = Sha(bad);
        settings.SaveLanguageChoice(ShellText.Zh);
        var kept = Directory.GetFiles(broken, "settings.broken-*.json");
        Eq(1, kept.Length, "broken file kept on save");
        Eq(badSha, Sha(kept[0]), "kept copy is the broken file");
        Eq(ShellText.Zh, settings.LoadLanguageChoice(), "saved over it");
        True(Directory.GetFiles(broken, "*.tmp").Length == 0, "no temp file left");

        string legacyDir = NewDir("legacy");
        string legacy = Path.Combine(legacyDir, "community_preferences.json");
        File.WriteAllText(legacy, "{\"ui_language\": \"en-US\", \"other\": 1}");
        string legacySha = Sha(legacy);
        string fresh = NewDir("shell6c");
        var (w2, vm2, _) = Open(Services(NotesEnv([], out _), fresh, legacyPrefs: legacy));
        try
        {
            Eq(ShellText.En, vm2.LanguageChoice, "first start uses the Tk language");
            vm2.SetLanguage(ShellText.Zh);
            Eq(ShellText.Zh, vm2.Language, "switched to Chinese");
        }
        finally { Close(w2, vm2); }
        Eq(legacySha, Sha(legacy), "Tk preferences never written");
        Eq(ShellText.Zh, new ShellSettings { DataDirectory = fresh, LegacyPreferencesFile = legacy }.LoadLanguageChoice(), "own file wins after a save");
    }

    /// <summary>T7: DSP_UI_LANGUAGE wins over the saved choice, as in i18n.py.</summary>
    private static void T7EnvWins()
    {
        string shell = NewDir("shell7");
        new ShellSettings { DataDirectory = shell }.SaveLanguageChoice(ShellText.Zh);
        Environment.SetEnvironmentVariable(ShellText.EnvOverride, ShellText.En);
        try
        {
            Eq(ShellText.En, ShellText.Resolve(ShellText.Zh), "env wins in Resolve");
            var (window, vm, view) = Open(Services(NotesEnv([], out _), shell));
            try
            {
                Eq(ShellText.En, vm.Language, "shell in English");
                True(vm.LanguageFromEnvironment, "settings page says the env decides");
                vm.Navigate("settings");
                Pump(() => true);
                True(AllText(view.CurrentPage!).Contains("DSP_UI_LANGUAGE", StringComparison.Ordinal), "env note shown");
            }
            finally { Close(window, vm); }
            Environment.SetEnvironmentVariable(ShellText.EnvOverride, "fr-FR");
            Eq(ShellText.Zh, ShellText.Resolve(ShellText.Zh), "invalid env value ignored");
        }
        finally { Environment.SetEnvironmentVariable(ShellText.EnvOverride, null); }
    }

    /// <summary>T8: the notes page (and its index scan) is made only when the notes entry is first opened.</summary>
    private static void T8Lazy()
    {
        int calls = 0;
        var services = Services(NotesEnv([], out _), NewDir("shell8"), createNotes: env => { calls++; return NotesModule.Create(env); });
        var (window, vm, _) = Open(services);
        try
        {
            foreach (string k in new[] { "collection", "settings", "home", "report" }) { vm.Navigate(k); Pump(() => true); }
            Eq(0, calls, "not made before the notes entry");
            True(vm.Notes is null && vm.NotesView is null, "no notes page yet");
            vm.Navigate("notes");
            Pump(() => true);
            Eq(1, calls, "made on first visit");
            vm.Navigate("home");
            vm.Navigate("notes");
            Eq(1, calls, "made once");
        }
        finally { Close(window, vm); }
    }

    private static PythonService FakeHost(string mode, TimeSpan? timeout = null, string? marker = null)
    {
        var env = new Dictionary<string, string> { ["FAKE_ALGO_MODE"] = mode };
        if (marker is not null) env["FAKE_MARKER"] = marker;
        return new PythonService([Python(), "-I", Path.Combine(_repo, "tests", "fake_algo_worker.py")], NewDir("algo-ws"), timeout ?? TimeSpan.FromSeconds(20), env);
    }

    /// <summary>T9: ping through the fake; a reply with the wrong version or id kills the process; a timeout kills it
    /// and the next call starts a new one; a reply over 24 MiB is refused; a crash is reported.</summary>
    private static void T9Fake()
    {
        using (var ok = FakeHost(""))
        {
            double ms = ok.Ping();
            Eq(AlgoState.Running, ok.State, "running after ping");
            Eq("fake", (string?)ok.Handshake?["python"], "handshake from the fake");
            Eq("version,ping", string.Join(",", ok.SentCommands), "handshake then ping");
            Measurements["fake_first_ping_ms"] = Math.Round(ms, 1);
            ok.EnsureStarted();
            Measurements["fake_ping_ms"] = Math.Round(ok.Ping(), 1);
            string log;
            using (var fs = new FileStream(Path.Combine(ok.SessionRoot!, "received_commands.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs)) log = reader.ReadToEnd();
            Eq("version\nping\nping\n", log.Replace("\r", ""), "fake received exactly these");
        }
        foreach (var (mode, code) in new[] { ("badversion", "IPC_ID_VERSION_MISMATCH"), ("badid", "IPC_ID_VERSION_MISMATCH"), ("big", "IPC_RESPONSE_LIMIT"), ("crash", "WORKER_CRASHED") })
        {
            using var host = FakeHost(mode);
            var ex = Throws<AlgoException>(() => host.Ping(), mode);
            Eq(code, ex.Code, mode + " code");
            Eq(AlgoState.Failed, host.State, mode + " state");
            Eq(code, host.Problem, mode + " problem");
            True(host.ProcessId is null && host.SessionRoot is null, mode + ": process killed, work folder removed");
        }
        string marker = Path.Combine(NewDir("marker"), "hung.txt");
        using (var hang = FakeHost("hang-once", TimeSpan.FromSeconds(2), marker))
        {
            hang.EnsureStarted();
            int first = hang.ProcessId!.Value;
            var sw = Stopwatch.StartNew();
            var ex = Throws<AlgoException>(() => hang.Ping(), "hang");
            Eq("WORKER_TIMEOUT", ex.Code, "timeout code");
            True(sw.Elapsed.TotalSeconds < 8, "timeout honoured: " + sw.Elapsed.TotalSeconds);
            True(ProcessGone(first), "hung process killed");
            hang.Ping();
            Eq(AlgoState.Running, hang.State, "restarted after the timeout");
            True(hang.ProcessId != first, "new process");
        }
    }

    private static bool ProcessGone(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.HasExited; }
        catch (ArgumentException) { return true; }
        catch (InvalidOperationException) { return true; }
    }

    /// <summary>T9 (real): starting the service, ping and version, round trip measured after the start; the service's list
    /// refuses what is not on it. S5.3a (U7 A): the service is tests/fake_algo_worker.py --real-protocol (algo/ left).</summary>
    private static void T9Real()
    {
        var cmd = FakeAlgoCommand(fullProtocol: true);
        True(cmd.Contains("-I") && cmd.Contains("-B") && cmd.Contains("--real-protocol") &&
             cmd.Contains(Path.Combine(_repo, "tests", "fake_algo_worker.py")), "fake service command: " + string.Join(' ', cmd));
        using var host = new PythonService(cmd, NewDir("algo-real"));
        var start = Stopwatch.StartNew();
        host.EnsureStarted();
        Measurements["real_start_s"] = Math.Round(start.Elapsed.TotalSeconds, 3);
        var pings = Enumerable.Range(0, 5).Select(_ => host.Ping()).Order().ToList();
        Measurements["real_ping_median_ms"] = Math.Round(pings[2], 2);
        Measurements["real_python"] = (string?)host.Handshake?["python"];
        Eq("algo", (string?)host.Handshake?["worker"], "real handshake");
        Eq("ping,version,ocr,enhance,image-load,ocr-region,formula-propose", string.Join(",", host.Handshake!["commands"]!.AsArray().Select(c => (string?)c)), "service's own list (S4.1 adds three, S4.14b D191 two)");
        Eq(string.Join(",", AlgoHost.Commands.Order()), string.Join(",", host.Handshake!["commands"]!.AsArray().Select(c => (string?)c).Order()), "shell's list = service's list");
        True(pings[2] < 1000, "ping under 1 s: " + pings[2]);
    }

    private static byte[] TestPng(int w, int h, string? text = null)
    {
        using var bmp = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(w, h, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque));
        using (var canvas = new SkiaSharp.SKCanvas(bmp))
        {
            canvas.Clear(SkiaSharp.SKColors.White);
            using var paint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Black, IsAntialias = true };
            if (text is null) canvas.DrawRect(w / 4f, h / 4f, w / 2f, h / 2f, paint);
            else
            {
                using var font = new SkiaSharp.SKFont(SkiaSharp.SKTypeface.FromFamilyName("Arial"), h * 0.3f);
                canvas.DrawText(text, w * 0.05f, h * 0.62f, font, paint);
            }
        }
        using var data = bmp.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>T24 (S4.1 spec 3.2 / 7.2): the real service's enhance and image-load through AlgoOps: a JPEG comes
    /// back, decoded pixels are right, the user's file is untouched, the work folder is left empty, and a bad level
    /// or a file that is not a picture gives a code.</summary>
    private static void T24AlgoFiles()
    {
        var cmd = FakeAlgoCommand();
        using var host = new PythonService(cmd, NewDir("algo-files"));
        var ops = new AlgoOps(host);
        string dir = NewDir("algo-src");
        string png = Path.Combine(dir, "square.png");
        File.WriteAllBytes(png, TestPng(200, 120));
        string before = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(png)));

        var loaded = ops.ImageLoad(png);
        Eq("bgr|200|120|1|200|120|False", $"{loaded.Kind}|{loaded.Width}|{loaded.Height}|{loaded.Orientation}|{loaded.StoredWidth}|{loaded.StoredHeight}|{loaded.Jpeg}", "image-load facts");
        True(Math.Abs(loaded.PageWidth - 150) < 1e-6 && Math.Abs(loaded.PageHeight - 90) < 1e-6, $"page size at 96 dpi: {loaded.PageWidth} x {loaded.PageHeight}");
        Eq(255, (int)loaded.Pixels[0], "corner is white");
        Eq(0, (int)loaded.Pixels[(60 * 200 + 100) * 3], "centre is black");

        foreach (string level in AlgoOps.Levels)
        {
            byte[] jpeg = ops.Enhance(png, 150, 90, level);
            True(jpeg.Length > 200 && jpeg[0] == 0xFF && jpeg[1] == 0xD8, "enhance " + level + " gives a JPEG");
        }
        byte[] fromMemory = ops.Enhance(File.ReadAllBytes(png), 150, 90, "light");
        True(fromMemory.AsSpan().SequenceEqual(ops.Enhance(png, 150, 90, "light")), "same bytes from memory and from a file");

        Eq("BAD_ARGUMENT", Code(() => ops.Enhance(png, 150, 90, "off")), "level off is refused");
        string junk = Path.Combine(dir, "junk.tif");
        File.WriteAllText(junk, "not a picture");
        Eq("IMAGE_DATA_INVALID", Code(() => ops.ImageLoad(junk)), "not a picture");
        Eq("SOURCE_NOT_FOUND", Code(() => ops.ImageLoad(Path.Combine(dir, "missing.tif"))), "missing file");
        // S5.1a (user, 2026-11-26): enhance and image-load are C# now, so the Python service is never started.
        // Was: "still running after refusals" and "work folder left empty" (both need a started service).
        Eq(0, host.SentCommands.Count, "no command sent to the Python service");
        True(host.SessionRoot is null && host.State != AlgoState.Running, "Python service never started: " + host.State);
        Eq(before, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(png))), "source unchanged");
        True(host.SentCommands.All(AlgoHost.Commands.Contains), "only listed commands sent");
    }

    private static string Code(Action action)
    {
        try { action(); return "OK"; }
        catch (AlgoException ex) { return ex.Code; }
    }

    /// <summary>T25 (S5.1b B4): the standalone Tesseract Job Object limits one process to 512 MiB,
    /// closes its child on timeout, and returns OCR_FAILED.</summary>
    private static void T25AlgoOcr()
    {
        byte[] line = TestPng(900, 220, "Collection 2468");
        string gates = NewDir("t25-tesseract-gates");
        string appHost = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
        File.WriteAllText(Path.Combine(gates, "response.tsv"),
            "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n" +
            "5\t1\t1\t1\t1\t1\t30\t40\t180\t42\t96\tCollection\n" +
            "5\t1\t1\t1\t1\t2\t220\t40\t120\t42\t96\t2468\n");
        string? previous = Environment.GetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES");
        Environment.SetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES", gates);
        try
        {
            using var host = new PythonService(null, NewDir("t25-no-service"));
            var ops = new AlgoOps(host);
            var result = ops.Ocr(line, "eng", tesseractPath: appHost);
            True(string.Join(" ", result.Lines.Select(l => l.Text)).Contains("Collection 2468", StringComparison.Ordinal), "fake TSV is parsed");
            Eq("900x220", $"{result.Width}x{result.Height}", "picture size echoed");
            True(result.Lines.All(l => l.X.Count == 4 && l.Y.Count == 4), "four corners per line");
            Eq(0, host.SentCommands.Count, "OCR bypasses Python service");
            string[] calls = File.ReadAllLines(Path.Combine(gates, "calls.log"));
            Eq(1, calls.Count(c => c.StartsWith("ocr|", StringComparison.Ordinal)), "one OCR Tesseract call");
            int pid = int.Parse(calls.Single(c => c.StartsWith("ocr|", StringComparison.Ordinal)).Split('|')[3]);
            string[] limits = File.ReadAllText(Path.Combine(gates, "job-" + pid + ".txt")).Split('|');
            uint flags = uint.Parse(limits[0]);
            True((flags & 0x2108u) == 0x2108u, "Job has kill-on-close, process memory and active-process limits");
            Eq(1u, uint.Parse(limits[1]), "Job allows one Tesseract process");
            Eq((ulong)AlgoHost.MemoryBytes, ulong.Parse(limits[2]), "Job caps process memory at 512 MiB");

            File.WriteAllText(Path.Combine(gates, "hold-ocr"), "hold");
            Eq("OCR_FAILED", Code(() => ops.Ocr(line, "eng", TimeSpan.FromMilliseconds(250), tesseractPath: appHost)),
                "timed-out Tesseract returns OCR_FAILED");
            calls = File.ReadAllLines(Path.Combine(gates, "calls.log"));
            Eq(2, calls.Count(c => c.StartsWith("ocr|", StringComparison.Ordinal)), "timeout reached Tesseract once");
            int heldPid = int.Parse(calls.Last(c => c.StartsWith("ocr|", StringComparison.Ordinal)).Split('|')[3]);
            Pump(() => !ProcessAlive(heldPid), 5);
            True(!ProcessAlive(heldPid), "closing the Job ends the held Tesseract");
        }
        finally { Environment.SetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES", previous); }
    }

    private static bool ProcessAlive(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    /// <summary>T10: a command not on the shell's list is refused before anything is started or written.</summary>
    private static void T10Allowlist()
    {
        using var host = FakeHost("");
        foreach (string cmd in new[] { "ocr.page", "glyphsense.recognize", "exec", "PING", "" })
            Eq("IPC_COMMAND_REFUSED", Throws<AlgoException>(() => host.Call(cmd), cmd).Code, cmd + " refused");
        Eq(0, host.SentCommands.Count, "nothing sent");
        True(host.ProcessId is null && host.SessionRoot is null, "no process started");
        Eq(AlgoState.Stopped, host.State, "still stopped");
    }

    /// <summary>T11: with no service found, the about page says 未安裝 and the shell works.</summary>
    private static void T11NotInstalled()
    {
        using (var none = new PythonService(null, NewDir("algo-none")))
        {
            Eq(AlgoState.NotInstalled, none.State, "not installed");
            Eq("ALGO_NOT_INSTALLED", Throws<AlgoException>(() => none.Ping(), "ping").Code, "ping refused");
        }
        Environment.SetEnvironmentVariable(AlgoHost.EnvCommand, "[\"C:\\\\no\\\\such\\\\python.exe\"]");
        try
        {
            using var missing = new PythonService(PythonService.Locate(), NewDir("algo-missing"));
            Eq("WORKER_START_FAILED", Throws<AlgoException>(() => missing.Ping(), "missing exe").Code, "missing program");
            Eq(AlgoState.Failed, missing.State, "failed state");
            Environment.SetEnvironmentVariable(AlgoHost.EnvCommand, "not json");
            True(PythonService.Locate() is null, "bad DSP_ALGO_WORKER means not installed");
        }
        finally { Environment.SetEnvironmentVariable(AlgoHost.EnvCommand, null); }
        var (window, vm, view) = Open(Services(NotesEnv([], out _), NewDir("shell11"), locate: () => null, delay: TimeSpan.Zero));
        try
        {
            vm.StartBackground();
            Pump(() => vm.AlgoStatus == "內建");
            vm.Navigate("settings");
            Pump(() => true);
            Eq("內建", view.CurrentPage!.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "AlgoStatus").Text, "about page");
            Eq("未找到", view.CurrentPage!.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "EngineStatus").Text, "engine status shown");
            vm.Navigate("home");
            Pump(() => true);
            Eq("HomePage", view.CurrentPage?.Name, "shell still works");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T12: Dispose ends the service process and removes its work folder; the shell's Dispose does the same
    /// for the service it started in the background.</summary>
    private static void T12Dispose()
    {
        var host = FakeHost("");
        host.Ping();
        int pid = host.ProcessId!.Value;
        string root = host.SessionRoot!;
        True(Directory.Exists(root), "work folder while running");
        host.Dispose();
        True(ProcessGone(pid), "process ended");
        True(!Directory.Exists(root), "work folder removed");
        Throws<ObjectDisposedException>(() => host.Ping(), "no calls after dispose");

        var services = Services(NotesEnv([], out _), NewDir("shell12"),
            locate: () => [Python(), "-I", Path.Combine(_repo, "tests", "fake_algo_worker.py")], delay: TimeSpan.Zero);
        var (window, vm, _) = Open(services);
        bool checkedBuiltIn = false;
        vm.AlgoChecked += _ => checkedBuiltIn = true;
        vm.StartBackground();
        Pump(() => checkedBuiltIn);
        Eq("內建", vm.AlgoStatus, "built-in status");
        True(vm.Algo!.ProcessId is null && vm.Algo.SentCommands.Count == 0, "shell did not start Python or send commands");
        string shellRoot = vm.Algo.EnsureWorkRoot();
        Close(window, vm);
        True(!Directory.Exists(shellRoot), "shell's work folder removed");
    }

    // ------------------------------------------------------------------ S4.0b (S4_0B_BRANDING_SPEC 6)
    internal static readonly int[] IconSizes = [16, 24, 32, 48, 64, 256];

    /// <summary>The Leaf mark as a PNG of <paramref name="size"/> pixels (what tools/make_leaf_icons.py stores).</summary>
    internal static byte[] RenderIcon(int size)
    {
        using var bmp = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using (var ctx = bmp.CreateDrawingContext()) LeafMark.Draw(ctx, new Rect(0, 0, size, size), size);
        using var ms = new MemoryStream();
        bmp.Save(ms, PngBitmapEncoderOptions.Default);
        return ms.ToArray();
    }

    /// <summary>S4.3c1 (D88 A): the built-in export watermark, the Leaf mark in light blue (what tools/make_leaf_icons.py
    /// stores as Assets/watermark-leaf.png).</summary>
    internal const string WatermarkFile = "watermark-leaf.png";
    internal const int WatermarkSize = 900;

    internal static byte[] RenderWatermark()
    {
        using var bmp = new RenderTargetBitmap(new PixelSize(WatermarkSize, WatermarkSize), new Vector(96, 96));
        using (var ctx = bmp.CreateDrawingContext()) LeafMark.Draw(ctx, new Rect(0, 0, WatermarkSize, WatermarkSize), WatermarkSize, LeafMark.Watermark);
        using var ms = new MemoryStream();
        bmp.Save(ms, PngBitmapEncoderOptions.Default);
        return ms.ToArray();
    }

    private static string AssetsDir => Path.Combine(_repo, "app", "Shell.Desktop", "Assets");

    /// <summary>All the shell's own texts a page shows, for the T13 name check.</summary>
    private static string PagesText(ShellViewModel vm, ShellView view)
    {
        var parts = new List<string>();
        foreach (var n in vm.Nav.Where(n => n.Key != ShellViewModel.NotesKey))
        {
            vm.Navigate(n.Key);
            Pump(() => true);
            parts.Add(string.Join("\n", view.CurrentPage!.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name != "AboutName").Select(t => t.Text)));
        }
        parts.AddRange(view.NavItems.Select(i => i.Label));
        return string.Join("\n", parts);
    }

    /// <summary>T13: the name is Leaf Studio (S6.20 R4 A; was Leaf 葉 / Leaf) in the window title, the home page and about,
    /// in both languages; the shell's pages show "DuplexScanPDF" only in about's "formerly" line.</summary>
    private static void T13Name()
    {
        // S4.13b (D180 A): no screen text names DuplexScanPDF except about's "formerly" line; the presentation window title
        // (a separate window, so not in PagesText below) is checked by name. Added with the user's consent (CHANGELOG).
        foreach (var (lang, table) in new[] { (ShellText.Zh, ShellText.ZhTable), (ShellText.En, ShellText.EnTable) })
        {
            foreach (var (key, text) in table)
                if (key != "about.name") True(!text.Contains("DuplexScanPDF", StringComparison.Ordinal), $"{lang} {key} does not name DuplexScanPDF: {text}");
            True(ShellText.Get(lang, "report.window.title").StartsWith("Leaf Studio", StringComparison.Ordinal), lang + ": presentation window title");
        }
        // S6.20 (R4 A, the user's consent; CHANGELOG): one name in both languages, about names the two earlier ones
        const string zhAbout = "Leaf Studio（原名 Leaf 葉、DuplexScanPDF）", enAbout = "Leaf Studio (formerly Leaf and DuplexScanPDF)";
        foreach (var (lang, title, about) in new[] { (ShellText.Zh, "Leaf Studio", zhAbout), (ShellText.En, "Leaf Studio", enAbout) })
        {
            string shell = NewDir("shell13");
            new ShellSettings { DataDirectory = shell }.SaveLanguageChoice(lang);
            var vm = new ShellViewModel(Services(NotesEnv([], out _), shell));
            var window = ShellApp.CreateWindow(vm);
            var view = (ShellView)window.Content!;
            window.Show();
            Pump(() => true);
            try
            {
                Eq(title, window.Title, lang + " window title");
                Eq(title, view.CurrentPage!.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "AppTitle").Text, lang + " home title");
                vm.Navigate(ShellViewModel.SettingsKey);
                Pump(() => true);
                Eq(about, view.CurrentPage!.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "AboutName").Text, lang + " about");
                string text = PagesText(vm, view);
                True(!text.Contains("DuplexScanPDF", StringComparison.Ordinal), lang + ": no DuplexScanPDF outside about's formerly line");
                vm.SetLanguage(lang == ShellText.Zh ? ShellText.En : ShellText.Zh);
                Pump(() => true);
                Eq("Leaf Studio", window.Title, lang + ": the same title after a language change");
                // the title no longer differs by language, so about's line shows that the page followed the change
                Eq(lang == ShellText.Zh ? enAbout : zhAbout, view.CurrentPage!.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "AboutName").Text,
                    lang + ": about follows a language change");
            }
            finally { Close(window, vm); }
        }
    }

    private static (Window Window, ShellViewModel Vm, ShellView View) OpenWithSplash(string shell, bool reduced = false)
    {
        var services = new ShellServices
        {
            Camera = MakeTestCamera,
            RestoreCameraTempRoot = NewDir("camera-temp"),
            Notes = NotesEnv([], out _),
            Settings = new ShellSettings { DataDirectory = shell },
            LocateAlgo = () => null,
            AlgoSessionBase = Path.Combine(shell, "algo-ws"),
            AlgoStartDelay = null,
            EngineStatus = () => "ENGINE_NOT_FOUND",
            SplashAllowed = true,
            ReducedMotion = () => reduced,
        };
        return Open(services);
    }

    /// <summary>Counts pixels of the frame close to <paramref name="leaf"/> (the splash really draws the mark).</summary>
    private static int LeafPixels(Window window, Avalonia.Media.Color leaf)
    {
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no rendered frame");
        if (Environment.GetEnvironmentVariable("SHELL_TESTS_FRAME") is { Length: > 0 } dump) frame.Save(dump, PngBitmapEncoderOptions.Default);
        using var fb = frame.Lock();
        var row = new byte[fb.RowBytes];
        int count = 0;
        bool rgba = fb.Format == Avalonia.Platform.PixelFormat.Rgba8888;
        for (int y = 0; y < fb.Size.Height; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(fb.Address + y * fb.RowBytes, row, 0, fb.RowBytes);
            for (int x = 0; x < fb.Size.Width; x++)
            {
                int i = x * 4;
                int r = rgba ? row[i] : row[i + 2], g = row[i + 1], b = rgba ? row[i + 2] : row[i];
                if (Math.Abs(r - leaf.R) < 14 && Math.Abs(g - leaf.G) < 14 && Math.Abs(b - leaf.B) < 14) count++;
            }
        }
        return count;
    }

    /// <summary>T14: with the animation on, the layer is over the shell at start, draws the leaf, and is removed within
    /// 2 s; afterwards the shell answers (navigation, a home card); the shell loads underneath meanwhile.</summary>
    private static void T14SplashEnds()
    {
        var (window, vm, view) = OpenWithSplash(NewDir("shell14"));
        try
        {
            var splash = view.Splash ?? throw new InvalidOperationException("no splash with the animation on");
            True(window.GetVisualDescendants().Contains(splash), "splash layer in the window");
            True(view.CurrentPage?.Name == "HomePage", "home page made underneath");
            var sw = Stopwatch.StartNew();
            Pump(() => splash.ElapsedSeconds > 0.95 || view.Splash is null, 5);
            Measurements["splash_at_capture_s"] = view.Splash is { } sp ? Math.Round(sp.ElapsedSeconds, 3) : -1;
            var body = LeafMark.For(splash.ActualThemeVariant).Body;
            // fix-tests F4 A (user 2026-12-27): the frame counted is drawn at 0.95 s of the animation, not at whatever the clock says
            // when the capture runs (a slow slice, such as the first compile, once took it past 1.05 s, where the leaf flies off)
            int green = -1;
            if (view.Splash is not null)
            {
                splash.FixedTime = 0.95;
                splash.InvalidateVisual();
                Pump(() => true);
                try { green = LeafPixels(window, body); }
                finally { splash.FixedTime = null; }
            }
            Measurements["splash_leaf_pixels"] = green;
            True(green > 2000, "leaf drawn by the splash: " + green + " pixels");
            Pump(() => splash.ElapsedSeconds > 1.2 || view.Splash is null, 5);
            if (view.Splash is not null)
            {
                Pump(() => splash.Frames > 0 && splash.DockedTo.Width < 150, 1);
                var brandRect = view.BrandMarkRect();
                True(brandRect is { Width: 40 }, "home brand mark found for the docking: " + brandRect);
                True(view.CurrentPage!.GetVisualDescendants().OfType<LeafMarkView>().Single(m => m.Name == "BrandMark").Opacity == 0, "home brand mark hidden while the splash flies in");
                Measurements["splash_dock_width"] = Math.Round(splash.DockedTo.Width, 1);
                True(splash.DockedTo.Width < 120, "mark shrinking into the brand row: " + splash.DockedTo);
            }
            Pump(() => view.Splash is null, 5);
            double shown = vm.SplashShownMs ?? -1;
            Measurements["splash_ms"] = Math.Round(shown);
            True(shown is > 0 and < 2000, "removed within 2 s: " + shown + " ms");
            True(!window.GetVisualDescendants().OfType<SplashOverlay>().Any(), "layer gone from the window");
            True(view.CurrentPage!.GetVisualDescendants().OfType<LeafMarkView>().Single(m => m.Name == "BrandMark").Opacity == 1, "home brand mark shown after the splash");
            vm.Navigate("settings");
            Pump(() => true);
            Eq("SettingsPage", view.CurrentPage?.Name, "navigation after the splash");
            vm.Navigate("home");
            Pump(() => true);
            var card = view.CurrentPage!.GetVisualDescendants().OfType<Button>().First(b => (string?)b.Tag == "edit");
            card.Command!.Execute(card.CommandParameter);
            Pump(() => true);
            Eq("edit", vm.CurrentKey, "home card after the splash");
        }
        finally { Close(window, vm); }
        var (w2, vm2, view2) = OpenWithSplash(NewDir("shell14r"), reduced: true);
        try
        {
            True(view2.Splash is { ReducedMotion: true }, "still mark when Windows animations are off");
            Pump(() => view2.Splash is null, 5);
            True(vm2.SplashShownMs is > 0 and < 1000, "still mark ends in under 1 s: " + vm2.SplashShownMs);
        }
        finally { Close(w2, vm2); }
    }

    /// <summary>T15: a click, a key, or another window taking the focus ends the animation at once; switched off in
    /// settings (also after a restart) or DSP_SHELL_SPLASH=0, it does not appear.</summary>
    private static void T15SplashSkip()
    {
        var (w1, vm1, view1) = OpenWithSplash(NewDir("shell15a"));
        try
        {
            True(view1.Splash is not null, "splash shown");
            w1.MouseDown(new Point(640, 410), Avalonia.Input.MouseButton.Left, Avalonia.Input.RawInputModifiers.None);
            w1.MouseUp(new Point(640, 410), Avalonia.Input.MouseButton.Left, Avalonia.Input.RawInputModifiers.None);
            Pump(() => true);
            True(view1.Splash is null && vm1.SplashShownMs < 1000, "click ends it: " + vm1.SplashShownMs);
            Eq("home", vm1.CurrentKey, "the click did not reach the page under the layer");
        }
        finally { Close(w1, vm1); }
        var (w2, vm2, view2) = OpenWithSplash(NewDir("shell15b"));
        try
        {
            True(view2.Splash is not null, "splash shown");
            w2.KeyPress(Avalonia.Input.Key.Space, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Space, " ");
            Pump(() => true);
            True(view2.Splash is null && vm2.SplashShownMs < 1000, "key ends it: " + vm2.SplashShownMs);
        }
        finally { Close(w2, vm2); }
        var (w3, vm3, view3) = OpenWithSplash(NewDir("shell15c"));
        try
        {
            // The headless platform never reports focus changes, so the call the Windows platform makes when the window
            // loses the focus (WindowBase.HandleDeactivated, which raises Deactivated) is made here directly.
            True(view3.Splash is not null, "splash shown");
            var handle = typeof(WindowBase).GetMethod("HandleDeactivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("WindowBase.HandleDeactivated not found");
            handle.Invoke(w3, null);
            Pump(() => true);
            True(view3.Splash is null && vm3.SplashShownMs < 1000, "losing the focus ends it: " + vm3.SplashShownMs);
        }
        finally { Close(w3, vm3); }

        string shell = NewDir("shell15d");
        var (w4, vm4, view4) = OpenWithSplash(shell);
        try
        {
            view4.Splash!.Skip();
            Pump(() => true);
            vm4.Navigate("settings");
            Pump(() => true);
            var off = view4.CurrentPage!.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "Splash_off");
            off.IsChecked = true;
            Pump(() => true);
            True(!vm4.SplashEnabled, "switched off");
        }
        finally { Close(w4, vm4); }
        Eq(false, (bool?)JsonNode.Parse(File.ReadAllText(Path.Combine(shell, "settings.json")))!["Splash"], "saved as off");
        var (w5, vm5, view5) = OpenWithSplash(shell);
        try { True(view5.Splash is null && !vm5.ShowSplashAtStart, "off after a restart"); }
        finally { Close(w5, vm5); }

        string saved = Environment.GetEnvironmentVariable(ShellServices.SplashEnv) ?? "";
        Environment.SetEnvironmentVariable(ShellServices.SplashEnv, "0");
        try
        {
            string shellData = NewDir("shell15e");
            Environment.SetEnvironmentVariable("DSP_SHELL_DATA", shellData);
            True(!ShellServices.Default().SplashAllowed, "DSP_SHELL_SPLASH=0 turns it off");
            Environment.SetEnvironmentVariable(ShellServices.SplashEnv, null);
            True(ShellServices.Default().SplashAllowed, "allowed without the variable");
        }
        finally
        {
            Environment.SetEnvironmentVariable(ShellServices.SplashEnv, saved.Length > 0 ? saved : null);
            Environment.SetEnvironmentVariable("DSP_SHELL_DATA", null);
        }
    }

    /// <summary>T16: an S4.0 settings.json (no Splash) reads as on with its language kept; saving either choice writes
    /// both fields; a broken file still reads as defaults and is kept as settings.broken-* on save.</summary>
    private static void T16SettingsCompat()
    {
        string shell = NewDir("shell16");
        string file = Path.Combine(shell, "settings.json");
        File.WriteAllText(file, "{\n  \"Version\": 1,\n  \"UiLanguage\": \"en-US\"\n}");
        var s = new ShellSettings { DataDirectory = shell };
        True(s.LoadSplash(), "old file reads as on");
        Eq(ShellText.En, s.LoadLanguageChoice(), "old file's language kept");
        s.SaveSplash(false);
        var o = JsonNode.Parse(File.ReadAllText(file))!;
        Eq(1, (int?)o["Version"], "version stays 1");
        Eq(ShellText.En, (string?)o["UiLanguage"], "language kept by a splash save");
        Eq(false, (bool?)o["Splash"], "splash saved");
        s.SaveLanguageChoice(ShellText.Zh);
        o = JsonNode.Parse(File.ReadAllText(file))!;
        Eq(false, (bool?)o["Splash"], "splash kept by a language save");
        Eq(ShellText.Zh, (string?)o["UiLanguage"], "language saved");
        File.WriteAllText(file, "{\"Version\": 1, \"UiLanguage\": \"zh-TW\", \"Splash\": \"maybe\"}");
        True(s.LoadSplash(), "a Splash that is not a boolean reads as on");
        Eq(ShellText.Zh, s.LoadLanguageChoice(), "language still read");
        File.WriteAllText(file, "{\"Version\": 1, \"UiLang");
        string badSha = Sha(file);
        True(s.LoadSplash(), "broken file reads as on");
        Eq(badSha, Sha(file), "reading leaves the broken file as it is");
        s.SaveSplash(false);
        var kept = Directory.GetFiles(shell, "settings.broken-*.json");
        Eq(1, kept.Length, "broken file kept on save");
        Eq(badSha, Sha(kept[0]), "kept copy is the broken file");
        True(!s.LoadSplash() && s.LoadLanguageChoice() == ShellText.System, "saved over it: off, system language");
    }

    /// <summary>T17: leaf.ico holds the six sizes, each the stored leaf-N.png byte for byte; rendering the mark again
    /// gives the same bytes; the built Leaf Studio.exe carries the icon.</summary>
    private static void T17Icons()
    {
        string ico = Path.Combine(AssetsDir, "leaf.ico");
        True(File.Exists(ico), "leaf.ico exists (tools/make_leaf_icons.py)");
        byte[] data = File.ReadAllBytes(ico);
        Eq(0, BitConverter.ToUInt16(data, 0), "ICO reserved");
        Eq(1, BitConverter.ToUInt16(data, 2), "ICO type");
        int count = BitConverter.ToUInt16(data, 4);
        Eq(IconSizes.Length, count, "six sizes in leaf.ico");
        for (int i = 0; i < count; i++)
        {
            int e = 6 + 16 * i;
            int w = data[e] == 0 ? 256 : data[e], h = data[e + 1] == 0 ? 256 : data[e + 1];
            Eq(IconSizes[i], w, $"entry {i} width");
            Eq(IconSizes[i], h, $"entry {i} height");
            int size = BitConverter.ToInt32(data, e + 8), offset = BitConverter.ToInt32(data, e + 12);
            string png = Path.Combine(AssetsDir, $"leaf-{IconSizes[i]}.png");
            True(File.Exists(png), Path.GetFileName(png) + " exists");
            byte[] stored = File.ReadAllBytes(png);
            True(data.AsSpan(offset, size).SequenceEqual(stored), $"leaf.ico entry {w} is leaf-{w}.png");
            byte[] again = RenderIcon(IconSizes[i]);
            True(again.AsSpan().SequenceEqual(RenderIcon(IconSizes[i])), $"{w} px renders the same twice");
            True(again.AsSpan().SequenceEqual(stored), $"{w} px re-rendered equals the stored PNG");
            using var bmp = new Avalonia.Media.Imaging.Bitmap(png);
            Eq(new PixelSize(w, w), bmp.PixelSize, $"leaf-{w}.png size");
        }
        // S4.3c1: the built-in watermark comes from the same mark
        string mark = Path.Combine(AssetsDir, WatermarkFile);
        True(File.Exists(mark), WatermarkFile + " exists (tools/make_leaf_icons.py)");
        True(RenderWatermark().AsSpan().SequenceEqual(File.ReadAllBytes(mark)), WatermarkFile + " re-rendered equals the stored PNG");
        string exe = Path.Combine(_repo, "app", "Shell.Desktop", "bin", "Release", "net10.0", "Leaf Studio.exe");
        True(File.Exists(exe), "built Leaf Studio.exe (build Shell.Desktop -c Release first)");
        byte[] big = File.ReadAllBytes(Path.Combine(AssetsDir, "leaf-256.png"));
        True(File.ReadAllBytes(exe).AsSpan().IndexOf(big) >= 0, "the exe carries the 256 px icon");
        True(File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "Assets", "leaf.ico")), "leaf.ico next to the exe (window icon)");
        foreach (int size in new[] { 256, 32, 16 })
        {
            using var bmp = new Avalonia.Media.Imaging.Bitmap(Path.Combine(AssetsDir, $"leaf-{size}.png"));
            var (fold, foldA) = Pixel(bmp, 87, 30, size);
            var (leaf, leafA) = Pixel(bmp, 62, 84, size);
            var (_, cutA) = Pixel(bmp, 101, 16, size);
            True(foldA > 200 && leafA > 200, $"{size} px: fold and leaf opaque ({foldA}, {leafA})");
            True(fold > leaf + 40, $"{size} px: the fold is lighter than the leaf ({fold} vs {leaf})");
            True(cutA < 40, $"{size} px: the cut-off tip is clear ({cutA})");
        }
    }

    /// <summary>Brightness (R+G+B)/3 and alpha of the pixel at design point (<paramref name="dx"/>, <paramref name="dy"/>)
    /// of a mark rendered at <paramref name="size"/> px.</summary>
    private static (int Light, int Alpha) Pixel(Avalonia.Media.Imaging.Bitmap bmp, double dx, double dy, int size)
    {
        int x = (int)(dx * size / LeafMark.Design), y = (int)(dy * size / LeafMark.Design);
        var buf = new byte[4];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(buf, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { bmp.CopyPixels(new PixelRect(x, y, 1, 1), handle.AddrOfPinnedObject(), 4, 4); }
        finally { handle.Free(); }
        bool rgba = bmp.Format == Avalonia.Platform.PixelFormat.Rgba8888;
        int r = rgba ? buf[0] : buf[2], g = buf[1], b = rgba ? buf[2] : buf[0];
        return ((r + g + b) / 3, buf[3]);
    }
}
