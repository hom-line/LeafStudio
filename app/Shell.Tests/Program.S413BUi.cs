using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Components;
using DuplexScanPDF.Shell.UI.Edit;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.13b T114, T115 (the card), T116 (the choice), T117 (the screens), T118: real clicks on the shell. Written
/// by Claude before the implementation; the implementing branch does not change this file. Every folder is a
/// throw-away folder (ShellServices.TkDataDir is one too), so the user's %APPDATA%\DuplexScanPDF is never read.</summary>
internal static partial class Program
{
    /// <summary>The shell with the real engine, a throw-away Tk data folder and the given components hooks.</summary>
    private static (Window Window, ShellViewModel Vm, ShellView View) Open413b(EngineHost engine, string tkData, Runs413b? runs = null,
        Func<string, Task<string?>>? pick = null, Shell.UI.Records.AppRecords? records = null, string? trust = null)
    {
        var notes = NotesEnv([], out _notesData413b);
        notes = new NotesEnvironment { DataDirectory = notes.DataDirectory, Engine = engine, Recordings = notes.Recordings, LegacyRootsFile = null, DefaultRoot = notes.DefaultRoot };
        var basic = Services(notes, NewDir("s413b-shell"), records: records);
        _settings413b = basic.Settings;
        runs ??= new Runs413b();
        string trustDir = trust ?? NewDir("s413b-trust");
        var services = new ShellServices
        {
            Camera = basic.Camera,
            Records = basic.Records, OpenInSystem = basic.OpenInSystem, Notes = basic.Notes, Settings = basic.Settings, LocateAlgo = basic.LocateAlgo,
            AlgoSessionBase = basic.AlgoSessionBase, AlgoStartDelay = basic.AlgoStartDelay, CreateNotes = basic.CreateNotes, EngineStatus = () => null,
            TkDataDir = tkData,
            Trust = () => new TrustStore(trustDir),
            PickExecutable = pick ?? (_ => Task.FromResult<string?>(null)),
            PickPdf = () => Task.FromResult<string?>(null),
            LaunchTestNotes = (_, _) => throw new InvalidOperationException("the screen tests never start test_notes"),
            Components = env => new ComponentEnvironment
            {
                DataDir = env.DataDir, LocateEngine = env.LocateEngine, LastEngineCheck = env.LastEngineCheck, EngineHealthy = env.EngineHealthy,
                EngineHandshake = () => null, AlgoState = env.AlgoState, AlgoPing = env.AlgoPing, Env = _ => null, Which = _ => null, Windows = false,
                GlyphBankPath = env.GlyphBankPath, GoogleClientPaths = [], RunProcess = runs.Run,
            },
        };
        return Open(services);
    }

    /// <summary>The shell settings of the last Open413b (its throw-away folder).</summary>
    private static ShellSettings? _settings413b;

    /// <summary>The notes data folder of the last Open413b (its throw-away folder).</summary>
    private static string _notesData413b = "";

    /// <summary>The note files under the notes data folder (settings, logs and the thumbnail cache left out).</summary>
    private static string[] NoteFiles413b() =>
        Directory.GetFiles(_notesData413b, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is not (".json" or ".jsonl" or ".log" or ".tmp"))
            .Where(f => !Path.GetRelativePath(_notesData413b, f).StartsWith("thumbs" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();

    private static T? Find413b<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name && c.IsEffectivelyVisible);

    private static IReadOnlyList<string> PanelLines413b(Control panel) =>
        panel.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == DocInfoNames.Lines) is { } box
            ? box.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").Where(t => t.Length > 0).ToList()
            : [];

    private static void ClickNamed413b(Window window, Control root, string name)
    {
        Control? target = null;
        Pump(() =>
        {
            var control = Find413b<Control>(root, name);
            if (control is null || !control.IsEffectivelyEnabled) return false;
            var centre = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window);
            if (centre is not { } point || window.InputHitTest(point) is not Visual hit ||
                !(ReferenceEquals(hit, control) || hit.GetVisualAncestors().Contains(control)))
            {
                control.BringIntoView();
                return false;
            }
            target = control;
            return true;
        }, 10);
        // S6.77 (Q2 A #3, user 2026-12-22 「A 點擊沒生效就重點一次」): a button's click is sometimes lost in the headless window after other
        // tests (its handler never runs); then it is clicked once more. What the test checks is unchanged.
        int clicks = 0;
        void Clicked(object? sender, RoutedEventArgs e) => clicks++;
        var button = target as Button;
        button?.AddHandler(Button.ClickEvent, Clicked, RoutingStrategies.Bubble, handledEventsToo: true);
        try
        {
            MouseClick(window, target!);
            Pump(() => true);
            if (_clickAgain413b && button is not null && clicks == 0)
            {
                Console.WriteLine($"  note: {name}: the click was lost; clicked once more");
                MouseClick(window, target!);
                Pump(() => true);
            }
        }
        finally { button?.RemoveHandler(Button.ClickEvent, Clicked); }
    }

    // ------------------------------------------------------------------ T114
    /// <summary>T114: 文件資訊 on the screen. ③ with five samples (11 pages): the ⓘ opens the panel over the canvas (the canvas
    /// keeps its width), its lines are DocInfoText.Lines of the current page's PDF, it follows the page, Esc and ⓘ close
    /// it; the thumbnails carry the marks; the four buttons open the matching PDF tool; ① and ② have the ⓘ too; ⑤'s ⓘ
    /// opens the small window with two buttons; no engine: the buttons are grey with the reason and 元件…; English, dark,
    /// 1024 wide.</summary>
    /// <summary>codex677 #19: the click once more only in T114 (the one whose click was seen lost); the other tests click once.</summary>
    private static bool _clickAgain413b;

    private static void T114DocInfoScreen()
    {
        _clickAgain413b = true;
        try { T114DocInfoScreenCore(); }
        finally { _clickAgain413b = false; }
    }

    private static void T114DocInfoScreenCore()
    {
        var engine = RealEngine();
        string dir = NewDir("t114-samples");
        var names = new[] { "s413b-plain.pdf", "s413b-annotated.pdf", "s413b-form.pdf", "s413b-signed.pdf", "s413b-bookmarks.pdf" };
        var pdfs = names.Select(n => Sample413b(n, dir)).ToList();
        var shas = pdfs.Select(Sha).ToList();
        var (window, vm, view) = Open413b(engine, NewDir("t114-tk"));
        try
        {
            // The pointer checks exercise the document panel at rest. Its slide timer can be pending in headless runs.
            vm.Prefs.Animations = ShellSettings.AnimationsOff;
            vm.Navigate(ShellViewModel.EditKey);
            Pump(() => true);
            var page = view.CurrentPage as EditPage ?? throw new InvalidOperationException("③ not shown");
            var c = page.ViewModel.Shared;
            Wait(c.SetFolder(dir));
            Wait(c.SetOrder(CollectionOrder.Direct));
            Pump(() => c.Pages.Count == 11 && !c.Busy, 30);
            double canvasWidth = page.Canvas.Bounds.Width;
            True(canvasWidth > 0, "the canvas is laid out");

            string button = ShellViewModel.EditKey + "." + DocInfoNames.Button;
            ClickNamed413b(window, page, button);
            var panel = Find413b<Control>(page, DocInfoNames.Panel) ?? throw new InvalidOperationException("ⓘ opened no panel");
            Eq(canvasWidth, page.Canvas.Bounds.Width, "the panel lies over the canvas (its width is unchanged)");

            void ExpectLines(int index, string mode, bool english)
            {
                string pdf = c.Pages[index].Path;
                var info = vm.DocInfo.Summary(pdf);
                var sig = vm.DocInfo.SignatureSummary(pdf, info);
                var want = DocInfoText.Lines(info, mode, sig, english);
                Pump(() => PanelLines413b(panel).SequenceEqual(want), 20);
                Same411(Strings413b(want), Strings413b(PanelLines413b(panel)), $"panel lines of page {index + 1} ({Path.GetFileName(pdf)})");
            }
            c.Select(0);
            ExpectLines(0, ShellViewModel.EditKey, false);
            int annotated = c.Pages.ToList().FindIndex(p => p.Path == pdfs[1]);
            c.Select(annotated);
            ExpectLines(annotated, ShellViewModel.EditKey, false);
            int signedPage = c.Pages.ToList().FindIndex(p => p.Path == pdfs[3]);
            c.Select(signedPage);
            ExpectLines(signedPage, ShellViewModel.EditKey, false);

            // the marks on the thumbnails
            foreach (var (pdf, marks) in new[] { (pdfs[1], new[] { "annotations" }), (pdfs[2], new[] { "form" }), (pdfs[3], new[] { "signatures", "form" }) })
            {
                Pump(() => marks.All(m => page.Grid.GetVisualDescendants().OfType<Control>().Any(x => x.Name == DocInfoNames.MarkPrefix + m && x.IsEffectivelyVisible)), 20);
            }
            Eq(0, page.Grid.GetVisualDescendants().OfType<Control>().Count(x => x.Name == DocInfoNames.MarkPrefix + "encrypted"), "no lock mark without an encrypted PDF");

            // the four buttons
            foreach (var (name, tool) in new[] { (DocInfoNames.Annotations, PdfToolsViewModel.Annotate), (DocInfoNames.Review, PdfToolsViewModel.Review), (DocInfoNames.Form, PdfToolsViewModel.Form) })
            {
                ClickNamed413b(window, page, name);
                var tools = page.GetVisualDescendants().OfType<PdfToolsPanel>().Single();
                Pump(() => tools.IsVisible && tools.Tool == tool, 10);
                Eq(tool, tools.Tool, name + " opened " + tool);
                tools.Close();
                Pump(() => true);
                if (Find413b<Control>(page, DocInfoNames.Panel) is null) ClickNamed413b(window, page, button);
            }
            ClickNamed413b(window, page, DocInfoNames.Signatures);
            Pump(() => page.GetVisualDescendants().OfType<SignatureListPanel>().Any(p => p.IsVisible), 10);

            // Esc and ⓘ close it
            if (Find413b<Control>(page, DocInfoNames.Panel) is null) ClickNamed413b(window, page, button);
            panel = Find413b<Control>(page, DocInfoNames.Panel)!;
            Key(panel, Avalonia.Input.Key.Escape);
            Pump(() => Find413b<Control>(page, DocInfoNames.Panel) is null, 5);
            ClickNamed413b(window, page, button);
            True(Find413b<Control>(page, DocInfoNames.Panel) is not null, "ⓘ opens it again");
            ClickNamed413b(window, page, button);
            Pump(() => Find413b<Control>(page, DocInfoNames.Panel) is null, 5);

            // ① and ② have the ⓘ too
            foreach (string key in new[] { ShellViewModel.CollectionKey, ShellViewModel.RepairKey })
            {
                vm.Navigate(key);
                Pump(() => true);
                ClickNamed413b(window, view.CurrentPage!, key + "." + DocInfoNames.Button);
                True(Find413b<Control>(view.CurrentPage!, DocInfoNames.Panel) is not null, key + ": ⓘ opens the panel");
            }
            // ① adds the merge warning for a PDF with a form or annotations
            vm.Navigate(ShellViewModel.CollectionKey);
            Pump(() => true);
            c.Select(annotated);
            panel = Find413b<Control>(view.CurrentPage!, DocInfoNames.Panel)!;
            ExpectLines(annotated, ShellViewModel.CollectionKey, false);

            // English, dark, 1024 wide
            vm.SetLanguage(ShellText.En);
            Pump(() => true);
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            window.Width = 1024;
            Pump(() => true);
            if (Find413b<Control>(view.CurrentPage!, DocInfoNames.Panel) is null) ClickNamed413b(window, view.CurrentPage!, ShellViewModel.CollectionKey + "." + DocInfoNames.Button);
            panel = Find413b<Control>(view.CurrentPage!, DocInfoNames.Panel)!;
            ExpectLines(annotated, ShellViewModel.CollectionKey, true);
            // measure after the slide-in (a render transform while it runs), not in the middle of it
            Pump(() => panel.RenderTransform is not Avalonia.Media.TranslateTransform { X: > 0 }, 3);
            var box = panel.TranslatePoint(new Point(panel.Bounds.Width, 0), window);
            True(box is { } pt && pt.X <= window.Bounds.Width + 0.5, "the panel fits a 1024-wide window");
            Application.Current.RequestedThemeVariant = ThemeVariant.Default;
            vm.SetLanguage(ShellText.Zh);
            window.Width = 1280;
            Pump(() => true);

            // ⑤: the small window with two buttons
            Wait(vm.PresentFile(pdfs[2]), 60);
            Pump(() => vm.Report is { Busy: false } r && r.Slides.Count > 0, 60);
            var rp = view.CurrentPage as Shell.UI.Report.ReportPage ?? throw new InvalidOperationException("⑤ not shown");
            Control presenting = rp.Window as Control ?? rp;
            var reportButton = presenting.GetVisualDescendants().OfType<Control>().FirstOrDefault(x => x.Name == ShellViewModel.ReportKey + "." + DocInfoNames.Button)
                ?? throw new InvalidOperationException("⑤ has no ⓘ");
            MouseClick(rp.Window as Window ?? window, reportButton);
            Window? Small() => (rp.Window?.OwnedWindows ?? []).Concat(window.OwnedWindows).FirstOrDefault(w => w.Name == DocInfoNames.Window && w.IsVisible);
            Pump(() => Small() is not null, 10);
            var small = Small()!;
            True(small.GetVisualDescendants().OfType<Control>().Any(x => x.Name == DocInfoNames.Review), "⑤: 審閱回覆");
            True(small.GetVisualDescendants().OfType<Control>().Any(x => x.Name == DocInfoNames.Form), "⑤: 表單欄位");
            True(!small.GetVisualDescendants().OfType<Control>().Any(x => x.Name is DocInfoNames.Annotations or DocInfoNames.Signatures), "⑤: only those two");
            small.Close();
            if (rp.Window is { } rw) rw.Close();
            Pump(() => true);

            for (int i = 0; i < pdfs.Count; i++) Eq(shas[i], Sha(pdfs[i]), Path.GetFileName(pdfs[i]) + " unchanged");
        }
        finally { Close(window, vm); }

        // no engine: grey buttons, the reason and 元件…
        var none = new EngineHost(null, null, null);
        var (w2, vm2, view2) = Open413b(none, NewDir("t114-tk-none"));
        try
        {
            vm2.Navigate(ShellViewModel.EditKey);
            Pump(() => true);
            var page = (EditPage)view2.CurrentPage!;
            ClickNamed413b(w2, page, ShellViewModel.EditKey + "." + DocInfoNames.Button);
            var panel = Find413b<Control>(page, DocInfoNames.Panel) ?? throw new InvalidOperationException("no panel without an engine");
            foreach (string b in new[] { DocInfoNames.Annotations, DocInfoNames.Review, DocInfoNames.Form, DocInfoNames.Signatures })
                True(panel.GetVisualDescendants().OfType<Button>().Single(x => x.Name == b).IsEnabled == false, b + " is grey without an engine");
            True(Find413b<TextBlock>(panel, DocInfoNames.Reason) is { Text.Length: > 0 }, "the reason is shown");
            ClickNamed413b(w2, panel, DocInfoNames.ComponentsLink);
            Pump(() => vm2.CurrentKey == ShellViewModel.SettingsKey, 5);
            Pump(() => Find413b<Control>(view2.CurrentPage!, ComponentNames.Card) is not null, 5);
        }
        finally { Close(w2, vm2); }
    }

    // ------------------------------------------------------------------ T115 (the card), T116 (the choice)
    /// <summary>T115 (the card) and T116 (the choice): 設定 shows the components card with six rows and starts no
    /// process; 測試 runs in the background (the row says 測試中…, the UI stays responsive) and then shows the result;
    /// 清除 asks first and clears only the location; the OCR row's 設定 saves the chosen tesseract.exe where the Tk
    /// version reads it; the OCR choice lists 17 presets with the two Leaf cannot run greyed, saves the choice, gives ①
    /// its languages and names a missing language pack.</summary>
    private static void T115ComponentsCard()
    {
        Ref413b();
        var engine = RealEngine();
        string tk = NewDir("t115-tk");
        string tess = Path.Combine(NewDir("t115-tess"), "tesseract.exe");
        File.WriteAllBytes(tess, "MZ fake"u8.ToArray());
        ReadbackPlaceholder("T115_TESS", tess);   // S5.2a: the per-run path in the frozen readback files
        var runs = new Runs413b { Answer = (_, _, _) => { Thread.Sleep(1500); return (0, "List of available languages (2):\nchi_tra\neng\n"); } };
        string tnDir = Fix413b(Path.Combine((string)Ref413b()["bridge"]!["test_notes_dir"]!, "caps_ok"));
        new NotesBridge(tk).SaveConfig(exe: Path.Combine(tnDir, "test_notes.exe"), handoffDir: @"D:\handoff");
        var (window, vm, view) = Open413b(engine, tk, runs, pick: wanted => Task.FromResult<string?>(wanted == "tesseract.exe" ? tess : null));
        try
        {
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => Find413b<Control>(view.CurrentPage!, ComponentNames.Card) is not null, 10);
            var card = Find413b<Control>(view.CurrentPage!, ComponentNames.Card)!;
            // S6.78 (R1, R2 A, user 2026-12-23): test_notes is no longer shown on the page; the other rows are
            foreach (string key in ComponentCenter.Keys)
                Eq(key != "test_notes", card.GetVisualDescendants().OfType<Control>().Any(x => x.Name == ComponentNames.RowPrefix + key), "row " + key);
            True(!card.GetVisualDescendants().OfType<Control>().Any(x => x.Name == ComponentNames.RowPrefix + "pdfstudio"), "no PDF Studio row");
            Eq(0, runs.Count, "opening 設定 started no process");
            Control Row(string key) => card.GetVisualDescendants().OfType<Control>().First(x => x.Name == ComponentNames.RowPrefix + key);
            string Reason(string key) => Row(key).GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == ComponentNames.Reason).Text ?? "";
            Button RowButton(string key, string name) => Row(key).GetVisualDescendants().OfType<Button>().First(b => b.Name == name);
            True(RowButton("sync", ComponentNames.Set).IsEnabled, "sync 設定 opens 帳號與同步 (S4.15, D197 A)");

            // OCR 設定: the chosen tesseract.exe goes into settings_v0_6.json
            MouseClick(window, RowButton("ocr", ComponentNames.Set));
            Pump(() => File.Exists(Path.Combine(tk, "settings_v0_6.json")), 10);
            Eq(tess, (string)JsonNode.Parse(File.ReadAllText(Path.Combine(tk, "settings_v0_6.json")))!["tesseract_path"]!, "OCR 設定 saved tesseract_path");
            if (TkLivePart("T115 card: the Tk version reads the saved tesseract_path"))
            {
                string tkValue = TkSavedTesseract413b(tk);
                Eq(tess, tkValue, "the Tk version reads it");
                string result = Path.Combine(NewDir("t115-readback"), "tk-readback.txt");
                File.WriteAllText(result, tkValue, new System.Text.UTF8Encoding(false));
                SaveReadback("T115", ("leaf-settings.json", Path.Combine(tk, "settings_v0_6.json")), ("tk-readback.txt", result));
            }
            else
            {
                // S5.2a: Leaf's file is the frozen one byte for byte, so the Tk version reads it as it did then
                SameReadbackBytes("T115", "leaf-settings.json", Path.Combine(tk, "settings_v0_6.json"));
                Eq(tess, ReadbackText("T115", "tk-readback.txt"), "the Tk version reads it (frozen)");
            }

            // OCR 測試 in the background
            MouseClick(window, RowButton("ocr", ComponentNames.Test));
            double before = _maxUiSlice;
            _maxUiSlice = 0;
            Pump(() => Reason("ocr").Contains(vm.T("component.testing"), StringComparison.Ordinal), 3);
            Pump(() => !Reason("ocr").Contains(vm.T("component.testing"), StringComparison.Ordinal), 15);
            True(_maxUiSlice < 0.1, $"the UI stayed responsive while testing (longest slice {_maxUiSlice:0.000}s)");
            Measurements["t115_test_max_slice_s"] = Math.Round(_maxUiSlice, 3);
            _maxUiSlice = Math.Max(before, _maxUiSlice);
            True(Reason("ocr").Contains(vm.T("component.ocr.TESSERACT_READY"), StringComparison.Ordinal), "the result is shown: " + Reason("ocr"));
            Eq(1, runs.Count, "one tesseract run");

            // S6.78 (R1, R2 A, user 2026-12-23): test_notes 清除 is not on the page any more (it asked first and cleared only the location);
            // nothing on the page can change test_notes' settings
            True(!card.GetVisualDescendants().OfType<Control>().Any(x => x.Name == ComponentNames.ClearConfirm && x.IsVisible), "no 清除 question shown");
            Eq(Path.Combine(tnDir, "test_notes.exe"), new NotesBridge(tk).LoadConfig().Exe, "the location is kept");
            Eq(@"D:\handoff", new NotesBridge(tk).LoadConfig().HandoffDir, "and the hand-off folder");
            True(File.Exists(Path.Combine(tnDir, "test_notes.exe")), "test_notes itself untouched");

            // the OCR choice
            runs.Answer = (_, _, _) => (0, "chi_tra\neng\n");
            var combo = Find413b<ComboBox>(view.CurrentPage!, ComponentNames.OcrPreset) ?? throw new InvalidOperationException("no OCR choice");
            Eq(17, combo.ItemCount, "17 presets");
            var items = combo.Items.OfType<ComboBoxItem>().ToList();
            Eq(17, items.Count, "the presets are ComboBoxItems (so the two Leaf cannot run can be grey)");
            if (items.Count == 17)
                for (int i = 0; i < 17; i++)
                    Eq(OcrSettings.RunsInLeaf(OcrSettings.Presets[i]), items[i].IsEnabled, "preset " + i + " enabled only when Leaf can run it");
            Eq(OcrSettings.Presets.ToList().FindIndex(p => p.Label == OcrSettings.LeafDefaultPreset), combo.SelectedIndex, "Leaf's default selected");
            int jpn = OcrSettings.Presets.ToList().FindIndex(p => p.Languages == "jpn");
            combo.SelectedIndex = jpn;
            Pump(() => Find413b<TextBlock>(view.CurrentPage!, ComponentNames.OcrMissing) is { Text: { } t } && t.Contains("jpn", StringComparison.Ordinal), 10);
            Eq("日文 日本語", _settings413b!.LoadOcrPreset(), "the choice is saved");
            vm.Navigate(ShellViewModel.CollectionKey);
            Pump(() => vm.Collection is not null, 5);
            Eq("jpn", vm.Collection!.OcrLanguages?.Invoke(), "① exports with the chosen languages");
        }
        finally { Close(window, vm); }
    }

    // ------------------------------------------------------------------ T117 (the screens)
    /// <summary>T117 (the screens): 最近 → 交給筆記 opens 筆記's import list with the PDF selected and imports nothing;
    /// --present: a good request opens ⑤ and answers SUCCESS; bad ones (too big, outside from_test_notes, wrong hash,
    /// broken JSON, replayed) open nothing and answer as the Tk version does (no answer when the request cannot be
    /// identified or was answered before); the command line's --present is parsed.</summary>
    private static void T117HandoffScreens()
    {
        Eq("p.json", ShellApp.ParsePresent(["--present", "p.json"]), "--present <path>");
        Eq("p", ShellApp.ParsePresent(["a", "--present", "p", "--present", "q"]), "the first --present");
        Eq<string?>(null, ShellApp.ParsePresent([]), "no argument");
        Eq<string?>(null, ShellApp.ParsePresent(["--present"]), "--present without a path");
        Eq<string?>(null, ShellApp.ParsePresent(["--present", "--smoke"]), "--present followed by an option");

        var engine = RealEngine();
        var clock = new Clock413();
        var records = Records413("t117", clock, out _);
        string dir = NewDir("t117-files");
        string pdf = BlankPdf412(engine, dir, "for notes.pdf", 2);
        string sha = Sha(pdf);
        clock.Now += 1;
        records.History.Add("export", pdf, 2, 1, "collection", AppInfo.ProductVersion, clock.Now);
        string tk = NewDir("t117-tk");
        var (window, vm, view) = Open413b(engine, tk, records: records);
        try
        {
            vm.Quick.NoteFile(pdf);          // S6.30: 最近 reads 快速存取's record
            Pump(() => Find413(view.CurrentPage!, ShellView.HomeNames.RecentPrefix + 0) is not null, 10);
            var menu = (MenuFlyout)((Button)Find413(view.CurrentPage!, ShellView.HomeNames.RecentPrefix + 0)!).Flyout!;
            var before = NoteFiles413b();
            var give = menu.Items.OfType<MenuItem>().Single(m => m.Name == HandoffNames.RecentGiveToNotes);
            Eq(vm.T("recent.notes"), give.Header as string, "交給筆記 item");
            give.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => vm.CurrentKey == ShellViewModel.NotesKey && vm.Notes?.Import is { } imp && imp.Rows.Any(r => r.Path == pdf && r.IsSelected), 30);
            Eq(pdf, vm.Notes!.Import!.Rows.First().Path, "the PDF is first in the list");
            Eq(string.Join("|", before), string.Join("|", NoteFiles413b()), "nothing imported until 匯入 (no new note file)");
            Eq(sha, Sha(pdf), "the original is unchanged");
            vm.Notes.CloseImport();
            vm.Navigate(ShellViewModel.Home);
            Pump(() => true);

            // --present
            string inbox = NotesHandoff.FromDir(tk);
            Directory.CreateDirectory(inbox);
            string copy = Path.Combine(inbox, "slides.pdf");
            File.Copy(BlankPdf412(engine, NewDir("t117-slides"), "slides.pdf", 1), copy);
            string copySha = Sha(copy);
            long size = new FileInfo(copy).Length;
            string Request(int n, Func<JsonObject, JsonObject>? change = null, string? folder = null)
            {
                string id = n.ToString("x32");
                var req = NotesHandoff.MakeRequest("present_pdf", "slides.pdf", size, copySha, 1, "slides.pdf", "R5-K", DateTimeOffset.UtcNow, id);
                if (change is not null) req = change(req);
                string path = NotesHandoff.RequestPath(folder ?? inbox, id);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, req.ToJsonString());
                return path;
            }
            JsonObject? Result(int n) => NotesHandoff.ReadResult(inbox, n.ToString("x32"));
            string outside = NewDir("t117-outside");
            foreach (var (n, path, code, answered) in new (int, string, string, bool)[]
                     {
                         (1, Request(1, folder: outside), "E_PATH", false),
                         (2, Request(2, r => { r["file"]!["sha256"] = new string('A', 64); return r; }), "E_HASH_MISMATCH", true),
                         (3, Request(3, r => { r["action"] = "import_pdf"; return r; }), "E_SCHEMA", true),
                     })
            {
                Eq(code, Wait413b(vm.PresentHandoff(path)), "present " + n);
                Eq(ShellViewModel.Home, vm.CurrentKey, "a bad request opens nothing (" + code + ")");
                Eq(answered, Result(n) is not null, "answered " + code);
                if (answered) Eq(code, (string)Result(n)!["code"]!, "the answer's code " + code);
            }
            string big = NotesHandoff.RequestPath(inbox, 4.ToString("x32"));
            File.WriteAllText(big, new string(' ', NotesHandoff.MaxJsonBytes + 1));
            Eq("E_SCHEMA", Wait413b(vm.PresentHandoff(big)), "too big");
            Eq("REJECTED", (string)Result(4)!["status"]!, "too big: answered REJECTED");
            string broken = NotesHandoff.RequestPath(inbox, 5.ToString("x32"));
            File.WriteAllText(broken, "{\"schema\": ");
            Eq("E_SCHEMA", Wait413b(vm.PresentHandoff(broken)), "broken JSON");
            Eq("REJECTED", (string)Result(5)!["status"]!, "broken JSON: answered");
            Eq(ShellViewModel.Home, vm.CurrentKey, "still nothing opened");

            string good = Request(6);
            Eq("OK", Wait413b(vm.PresentHandoff(good)), "a good request");
            Pump(() => vm.CurrentKey == ShellViewModel.ReportKey && vm.Report is { Busy: false } r && r.Slides.Count == 1, 60);
            Eq("SUCCESS", (string)Result(6)!["status"]!, "answered SUCCESS");
            Eq(ShellViewModel.Version, (string)Result(6)!["consumer"]!["version"]!, "the answer names this version");
            string again = Wait413b(vm.PresentHandoff(good));
            Eq("E_REPLAY", again, "a replayed request");
            Eq(copySha, Sha(copy), "the hand-off copy is unchanged");
            if (view.CurrentPage is Shell.UI.Report.ReportPage rp && rp.Window is { } rw) { rw.Close(); Pump(() => true); }
        }
        finally { Close(window, vm); }

        // no Tk data folder: unavailable, nothing written
        var (w2, vm2, _) = Open(Services(NotesEnv([], out _), NewDir("t117-none")));
        try { True(Wait413b(vm2.PresentHandoff(Path.Combine(NewDir("t117-x"), "x.handoff.json"))) != "OK", "no Tk data folder: refused"); }
        finally { Close(w2, vm2); }
    }

    private static string Wait413b(Task<string> t)
    {
        Pump(() => t.IsCompleted, 60);
        return t.Result;
    }

    // ------------------------------------------------------------------ T118
    /// <summary>T118: ① with 20 sources and 200 pages: opening ⓘ, 20 page changes while the marks arrive in the
    /// background, the longest UI-thread slice stays under 0.1 s.</summary>
    private static void T118DocInfoSpeed()
    {
        var engine = RealEngine();
        string dir = NewDir("t118");
        for (int i = 0; i < 16; i++) BlankPdf412(engine, dir, $"blank{i:00}.pdf", 12);
        foreach (string s in new[] { "s413b-bookmarks.pdf", "s413b-annotated.pdf", "s413b-form.pdf", "s413b-signed.pdf" }) Sample413b(s, dir);
        var (window, vm, view) = Open413b(engine, NewDir("t118-tk"));
        double outer = _maxUiSlice;
        try
        {
            vm.Navigate(ShellViewModel.CollectionKey);
            Pump(() => true);
            var c = vm.Collection!;
            Wait(c.SetFolder(dir), 120);
            Wait(c.SetOrder(CollectionOrder.Direct), 60);
            Pump(() => c.Pages.Count == 200 && !c.Busy, 120);
            Eq(200, c.Pages.Count, "200 pages from 20 sources");
            _maxUiSlice = 0;
            var sw = Stopwatch.StartNew();
            ClickNamed413b(window, view.CurrentPage!, ShellViewModel.CollectionKey + "." + DocInfoNames.Button);
            for (int i = 0; i < 20; i++)
            {
                c.Select(i * 10);
                Pump(() => true);
            }
            Pump(() => view.CurrentPage!.GetVisualDescendants().OfType<Control>().Any(x => x.Name == DocInfoNames.MarkPrefix + "form"), 60);
            Measurements["t118_max_slice_s"] = Math.Round(_maxUiSlice, 3);
            Measurements["t118_total_s"] = Math.Round(sw.Elapsed.TotalSeconds, 2);
            True(_maxUiSlice < 0.1, $"longest UI slice {_maxUiSlice:0.000}s < 0.1 s");
        }
        finally
        {
            _maxUiSlice = Math.Max(outer, _maxUiSlice);
            Close(window, vm);
        }
    }
}
