using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Translate;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.11 part C: T102 (the ④ translate screen) and T103 (its speed). Written by Claude before the screen
/// (contract: app/Dsp.UI/Translate/TranslateViewModel.cs, TranslatePage.Names, ShellView.ConfirmClose); the
/// implementing branch does not change this file. The source PDFs are made by the real engine (blank pages); their
/// text comes from a fake text-spans reply and the translations from a fake engine, so nothing leaves the computer and
/// the results are fixed.</summary>
internal static partial class Program
{
    /// <summary>A fake translation engine: every run of Latin letters becomes 譯文 (digits kept, so the checks pass); a
    /// paragraph containing KEEP comes back unchanged (the UNCHANGED issue). Optional delay per paragraph.</summary>
    private sealed class FakeTranslate412(int delayMs = 0) : ITranslateEngine
    {
        private int _calls;
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _texts = new();
        public int Calls => Volatile.Read(ref _calls);
        /// <summary>The texts asked for, in order.</summary>
        public IReadOnlyList<string> Texts => _texts.ToArray();
        public string Translate(string text, string targetLang, IReadOnlyList<KeyValuePair<string, string>>? glossary, IReadOnlyList<string>? issues)
        {
            Interlocked.Increment(ref _calls);
            _texts.Enqueue(text);
            if (delayMs > 0) Thread.Sleep(delayMs);
            return text.Contains("KEEP", StringComparison.Ordinal) ? text : Regex.Replace(text, "[A-Za-z]+", "譯文");
        }
    }

    /// <summary>The engine text-spans reply of page <paramref name="page"/> (0-based) of the synthetic document: a
    /// heading, a two-line paragraph, a paragraph further down and, on the first page, a paragraph the fake engine
    /// leaves unchanged.</summary>
    private static JsonObject Spans412(int page)
    {
        int n = page + 1;
        JsonObject S(int line, string text, double x, double y, double size = 10.0, bool bold = false) => new()
        {
            ["line"] = line, ["text"] = text, ["font"] = "Helvetica", ["size"] = size, ["color"] = 0, ["bold"] = bold, ["italic"] = false,
            ["origin"] = new JsonArray(x, y), ["bbox"] = new JsonArray(x, y - size, x + 0.5 * size * text.Length, y + 0.25 * size),
        };
        var spans = new JsonArray(
            S(0, $"Heading of page {n}", 56, 60, 16, true),
            S(1, "First line of a paragraph that goes on", 56, 100),
            S(2, "and ends on the second line here.", 56, 112),
            S(3, $"Another paragraph far below on page {n}.", 56, 200));
        if (page == 0) spans.Add(S(4, "KEEP this sentence exactly as it is written.", 56, 260));
        return new JsonObject { ["width"] = 595.0, ["height"] = 842.0, ["rotation"] = 0, ["chars"] = 200, ["spans"] = spans, ["images"] = new JsonArray() };
    }

    /// <summary>A PDF of <paramref name="pages"/> blank A4 pages made by the real engine.</summary>
    private static string BlankPdf412(EngineHost engine, string dir, string name, int pages)
    {
        byte[] jpeg;
        using (var bmp = new SkiaSharp.SKBitmap(124, 175))
        {
            bmp.Erase(new SkiaSharp.SKColor(255, 255, 255));
            using var img = SkiaSharp.SKImage.FromBitmap(bmp);
            using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
            jpeg = data.ToArray();
        }
        string path = Path.Combine(dir, name);
        engine.Get()!.Build(Enumerable.Range(0, pages).Select(_ => new PdfBuildImage(jpeg, 595.0, 842.0)).ToList(), path);
        return path;
    }

    private sealed record Translate412(Window Window, ShellViewModel Vm, ShellView View, TranslatePage Page, EngineHost Engine,
        FakeTranslate412 Fake, List<string> Asked, List<(TranslateOutput Kind, string Suggested)> Saves);

    /// <summary>The shell with the real engine, fake text spans and the fake translation engine (settings: local), on
    /// the ④ page; the page's pickers and questions answered by the test (<paramref name="open"/>, the save folder
    /// <paramref name="outDir"/>, <paramref name="answer"/>).</summary>
    private static Translate412 OpenTranslate412(string tag, Func<IReadOnlyList<string>> open, string outDir, Func<bool> answer,
        string language = ShellText.Zh, int delayMs = 0, int spansDelayMs = 0, string theme = ShellSettings.ThemeLight,
        DuplexScanPDF.Shell.UI.Records.AppRecords? records = null)
    {
        var engine = RealEngine();
        var notes = NotesEnv([], out _);
        notes = new NotesEnvironment { DataDirectory = notes.DataDirectory, Engine = engine, Recordings = notes.Recordings, LegacyRootsFile = null, DefaultRoot = notes.DefaultRoot };
        string shell = NewDir(tag + "-shell");
        new ShellSettings { DataDirectory = shell }.SaveLanguageChoice(language);
        new TranslateEngineSettings(TranslateEngineSettings.Local, LocalChatEngine.DefaultEndpoint, "fake-model").Save(shell);
        var fake = new FakeTranslate412(delayMs);
        var services = new ShellServices
        {
            Camera = MakeTestCamera,
            Notes = notes,
            Settings = new ShellSettings { DataDirectory = shell },
            LocateAlgo = () => null,
            AlgoSessionBase = Path.Combine(shell, "algo-ws"),
            AlgoStartDelay = null,
            CreateNotes = NotesModule.Create,
            EngineStatus = () => "ENGINE_NOT_FOUND",
            Records = records,
            Translate = s => new TranslateServices
            {
                Text = s.Text, DataDirectory = s.DataDirectory, Engine = s.Engine, EngineProblem = s.EngineProblem, Ocr = s.Ocr,
                CollectionPages = s.CollectionPages, IsEnglish = s.IsEnglish, Now = () => new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero),
                TextSpans = (_, page) => { if (spansDelayMs > 0) Thread.Sleep(spansDelayMs); return Spans412(page); },
                MakeEngine = st => st.Kind == TranslateEngineSettings.Local ? fake : null,
                ListModels = _ => ["fake-model", "other-model"],
            },
        };
        var (window, vm, view) = Open(services);
        vm.Prefs.Animations = ShellSettings.AnimationsOff;
        vm.Prefs.Theme = theme;
        vm.Navigate(ShellViewModel.TranslateKey);
        Pump(() => true);
        var page = view.CurrentPage as TranslatePage ?? throw new InvalidOperationException("translate page not shown: " + view.CurrentPage?.Name);
        var asked = new List<string>();
        var saves = new List<(TranslateOutput, string)>();
        page.Confirm = q => { asked.Add(q); return Task.FromResult(answer()); };
        page.PickOpen = () => Task.FromResult(open());
        page.PickSave = (kind, suggested) => { saves.Add((kind, suggested)); return Task.FromResult<string?>(Path.Combine(outDir, Path.GetFileName(suggested))); };
        return new Translate412(window, vm, view, page, engine, fake, asked, saves);
    }

    private static void Same412(object? expected, object? actual, string what) =>
        True(ReferenceEquals(expected, actual), what);

    private static void Settle412(Translate412 t, double seconds = 60) => Pump(() => !t.Page.ViewModel.Busy, seconds);

    /// <summary>Opens the rail segment that holds <paramref name="name"/> and clicks it for real.</summary>
    private static void ClickInRail412(Translate412 t, string name)
    {
        var rail = Named<ActionRail>(t.Page, TranslatePage.Names.Rail);
        rail.Expand(TranslatePage.Names.SegmentOf[name]);
        Pump(() => !rail.TimerRunning, 5);
        MouseClick(t.Window, Named<Control>(t.Page, name));
    }

    /// <summary>Types <paramref name="text"/> into a box for real (click, select all, text input, Tab away).</summary>
    private static void TypeInto412(Window window, TextBox box, string text)
    {
        MouseClick(window, box);
        box.SelectAll();
        window.KeyTextInput(text);
        Pump(() => true);
        Press(window, Avalonia.Input.Key.Tab, PhysicalKey.Tab);
        Pump(() => true);
    }

    private static readonly string[] Header412 =
    [
        TranslatePage.Names.Header, TranslatePage.Names.Title, TranslatePage.Names.DocName, TranslatePage.Names.Progress,
        TranslatePage.Names.Languages, TranslatePage.Names.TranslateAll, TranslatePage.Names.TranslatePage,
    ];

    /// <summary>T102: the ④ screen. Empty state (open, from collection); real clicks: open a 3-page PDF → names
    /// contract, Leaf look, header, rail → "這一頁" → the rows show the fake translations, the dots and marks, the issue
    /// mark with its reason → type a translation → preview (frames) and close it → export the translated PDF (real
    /// engine: pages, the typed text searchable, sources unchanged), .md and the work file (unsaved cleared) → the
    /// unsaved prompt on open (no = nothing changes) and on closing the window (no = stays, yes = closes). Readable in
    /// light and dark, no symbol icons; at 1024 px the strip narrows and nothing leaves the page; in English no Chinese
    /// is left on the screen.</summary>
    private static void T102TranslateScreen()
    {
        string src = NewDir("tr102-src"), outDir = NewDir("tr102-out");
        string pdf = "";
        bool answer = false;
        var t = OpenTranslate412("tr102", () => [pdf], outDir, () => answer);
        var page = t.Page;
        var vm = page.ViewModel;
        bool closed = false;
        try
        {
            pdf = BlankPdf412(t.Engine, src, "paper.pdf", 3);
            string pdfSha = Sha(pdf);
            Same412(vm, t.Vm.Translate, "the shell keeps the page's view model");
            Eq(TranslatePage.Names.Page, page.Name, "page name");

            // empty state
            var empty = Named<Control>(page, TranslatePage.Names.Empty);
            True(empty.IsEffectivelyVisible, "empty state shown with no work");
            foreach (string name in new[] { TranslatePage.Names.Open, TranslatePage.Names.FromCollection })
                True(Named<Control>(page, name) is LeafButton { IsEffectivelyVisible: true }, name + " is a Leaf button in the empty state");
            True(!vm.CanOpenFromCollection && !Named<Control>(page, TranslatePage.Names.FromCollection).IsEffectivelyEnabled, "from collection off while ① has no pages");
            Eq("", vm.ProgressText, "no progress with no work");

            // open (real click; the picker answers)
            MouseClick(t.Window, Named<Control>(page, TranslatePage.Names.Open));
            Settle412(t);
            True(vm.Work is not null, "work opened: " + vm.Status);
            Eq(3, vm.Work!.Pages.Count, "three pages");
            True(vm.Work.Pages.All(p => p.Origin == "text_layer"), "every page from the text layer");
            Eq(4, vm.Rows.Count, "four paragraphs on page 1");
            Eq(0, vm.PageIndex, "page 1 selected");
            Eq("0／10 段", vm.ProgressText, "header progress");
            Eq(vm.ProgressText, Named<TextBlock>(page, TranslatePage.Names.Progress).Text, "progress shown in the header");
            True(Named<TextBlock>(page, TranslatePage.Names.DocName).Text is { Length: > 0 } dn && dn.Contains("paper", StringComparison.Ordinal), "document name in the header");
            True(!empty.IsEffectivelyVisible, "empty state hidden with a work");
            Eq(new string('·', 3), new string(vm.PageMarks.ToArray()), "marks before translating");
            Eq(0, t.Asked.Count, "nothing asked when there was no work");

            // names contract
            var names = page.GetVisualDescendants().OfType<Control>().Select(x => x.Name).Where(n => n is not null).ToHashSet();
            foreach (string name in Header412.Concat(new[]
                     {
                         TranslatePage.Names.Pages, TranslatePage.Names.Columns, TranslatePage.Names.Source, TranslatePage.Names.Target,
                         TranslatePage.Names.Info, TranslatePage.Names.Ocr, TranslatePage.Names.Status, TranslatePage.Names.Rail,
                     }).Concat(Languages.Codes.Select(c => TranslatePage.Names.LangPrefix + c))
                       .Concat(Enumerable.Range(0, 3).Select(i => TranslatePage.Names.DotPrefix + i))
                       .Concat(Enumerable.Range(0, 4).SelectMany(i => new[] { TranslatePage.Names.SourcePrefix + i, TranslatePage.Names.TargetPrefix + i })))
                True(names.Contains(name), "control " + name);
            var header = Named<Control>(page, TranslatePage.Names.Header);
            foreach (string name in Header412.Skip(1))
                True(Named<Control>(page, name).GetVisualAncestors().Contains(header), name + " in the header row");
            foreach (string code in Languages.Codes)
                True(Named<Control>(page, TranslatePage.Names.LangPrefix + code) is RadioButton r && r.GetVisualAncestors().Contains(Named<Control>(page, TranslatePage.Names.Languages)),
                    code + " is a pill in the language group");
            True(Named<RadioButton>(page, TranslatePage.Names.LangPrefix + "zh-TW").IsChecked == true, "zh-TW checked");
            True(Named<Control>(page, TranslatePage.Names.TranslateAll) is LeafButton { Kind: LeafButtonKind.Primary }, "translate all is the primary Leaf button");
            True(!Named<Control>(page, TranslatePage.Names.Stop).IsEffectivelyVisible, "stop hidden while not translating");
            Eq(TranslatePage.Names.StripWide, Named<Control>(page, TranslatePage.Names.Pages).Bounds.Width, "page strip width at 1280 px");
            True(Named<Control>(page, TranslatePage.Names.Pages) is ListBox, "the page strip is a list");
            for (int i = 0; i < 4; i++)
                True(Named<Control>(page, TranslatePage.Names.TargetPrefix + i) is TextBox { IsReadOnly: false }, "translation " + i + " is an editable box");
            var rail = Named<ActionRail>(page, TranslatePage.Names.Rail);
            Eq(4, rail.Segments.Count, "four rail segments");
            foreach (var (name, segment) in TranslatePage.Names.SegmentOf)
            {
                rail.Expand(segment);
                Pump(() => !rail.TimerRunning, 5);
                var c = Named<Control>(page, name);
                True(c.GetVisualAncestors().Contains(rail) && c.IsEffectivelyVisible, $"{name} shown in rail segment {segment}");
                if (name.StartsWith(TranslatePage.Names.ExportPrefix, StringComparison.Ordinal) || name is TranslatePage.Names.OpenWork or TranslatePage.Names.EngineTest
                        or TranslatePage.Names.EngineSave or TranslatePage.Names.GlossarySave or TranslatePage.Names.PreviewPage)
                    True(c is LeafButton && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(c)) && ToolTip.GetTip(c) is string { Length: > 0 } && c.Bounds.Height >= 40,
                        name + " is a Leaf button with a name, a tooltip and a 40 px target");
            }
            foreach (string name in new[] { TranslatePage.Names.Frames, TranslatePage.Names.Placeholders, TranslatePage.Names.Grow, TranslatePage.Names.Mirror })
                True(Named<Control>(page, name) is ToggleButton, name + " is a toggle");
            foreach (string kind in new[] { TranslateEngineSettings.Manual, TranslateEngineSettings.Local })
                True(Named<Control>(page, TranslatePage.Names.EngineKindPrefix + kind) is RadioButton r && r.GetVisualAncestors().Contains(Named<Control>(page, TranslatePage.Names.EngineKind)), kind + " engine pill");
            True(Named<Control>(page, TranslatePage.Names.EngineUrl) is TextBox && Named<Control>(page, TranslatePage.Names.EngineModel) is ComboBox, "engine address box and model list");
            True(Named<Control>(page, TranslatePage.Names.Glossary) is TextBox { AcceptsReturn: true }, "glossary box takes several lines");
            rail.Collapse();
            Pump(() => !rail.TimerRunning, 5);
            foreach (string name in new[] { TranslatePage.Names.TranslateAll, TranslatePage.Names.TranslatePage, TranslatePage.Names.Ocr })
            {
                var c = Named<Control>(page, name);
                True(c is LeafButton && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(c)) && ToolTip.GetTip(c) is string { Length: > 0 } && c.Bounds.Height >= 40,
                    name + " is a Leaf button with a name, a tooltip and a 40 px target");
            }
            NoSymbolIcons(page, "translate (light)");
            Readable(page, false, "translate (light)");

            // engine test (fake models) and glossary
            Wait(vm.TestEngine(vm.EngineSettings));
            ClickInRail412(t, TranslatePage.Names.EngineTest);
            Settle412(t);
            True(Named<ComboBox>(page, TranslatePage.Names.EngineModel).Items.OfType<object>().Count() >= 2, "test connection fills the model list");
            vm.SetGlossary("paragraph = 段落");
            Eq(1, vm.Work.Glossary.Count, "glossary parsed");
            True(vm.HasUnsaved, "a glossary change is unsaved");

            // translate this page (real click). As translate_core.blocks_todo(first_page): the page the reader is on comes
            // first (headings first), then the rest of the document is translated too (Claude's first version of this
            // test expected only the page; corrected to the Tk behaviour after Codex's report, S4.11 C).
            vm.Select(1);
            Pump(() => true);
            MouseClick(t.Window, Named<Control>(page, TranslatePage.Names.TranslatePage));
            Settle412(t);
            True(!vm.Translating, "translation finished: " + vm.Status);
            // blocks_todo(first_page): the current page's paragraphs (its heading first), then the other headings, then the rest
            var asked = t.Fake.Texts;
            Eq("Heading of page 2|First line of a paragraph that goes on and ends on the second line here.|Another paragraph far below on page 2.|Heading of page 1|Heading of page 3",
                string.Join("|", asked.Take(5)), "the current page (2) first, then the other headings");
            vm.Select(0);
            Pump(() => true);
            var rows = vm.Rows;
            Eq("譯文 譯文 譯文 1", rows[0].Translation, "heading translated by the fake engine");
            for (int i = 0; i < rows.Count; i++)
                Eq(rows[i].Translation, Named<TextBox>(page, TranslatePage.Names.TargetPrefix + i).Text, "translation box " + i + " shows the translation");
            True(rows[3].Issues.Contains("UNCHANGED"), "the KEEP paragraph is flagged");
            var issue = Named<Control>(page, TranslatePage.Names.IssuePrefix + 3);
            True(issue.IsEffectivelyVisible && ToolTip.GetTip(issue) is string tip && tip.Contains(Checks.IssueZh["UNCHANGED"], StringComparison.Ordinal), "issue mark with the reason as tooltip");
            True(!page.GetVisualDescendants().OfType<Control>().Any(c => c.Name == TranslatePage.Names.IssuePrefix + 0 && c.IsEffectivelyVisible), "no issue mark on a clean paragraph");
            Eq('⚠', vm.PageMarks[0], "page 1 needs checking");
            Eq("⚠✓✓", new string(vm.PageMarks.ToArray()), "marks after translating");
            Eq("10／10 段", vm.ProgressText, "progress after translating");
            Eq("10／10 段", Named<TextBlock>(page, TranslatePage.Names.Progress).Text, "header progress after translating");

            // edit a translation (real typing)
            TypeInto412(t.Window, Named<TextBox>(page, TranslatePage.Names.TargetPrefix + 3), "保留這一句原樣");
            Eq("保留這一句原樣", vm.Work.Pages[0].Translatable()[3].Translation, "typed translation stored");
            True(vm.HasUnsaved, "typed translation is unsaved");

            // preview with frames, then close it
            ClickInRail412(t, TranslatePage.Names.PreviewPage);
            Settle412(t);
            True(vm.PreviewImage is not null, "preview made: " + vm.Status);
            True(Named<Control>(page, TranslatePage.Names.Preview).IsEffectivelyVisible, "preview shown");
            True(Named<TextBlock>(page, TranslatePage.Names.PreviewInfo).Text is { Length: > 0 }, "calibration text shown");
            MouseClick(t.Window, Named<Control>(page, TranslatePage.Names.PreviewClose));
            True(!Named<Control>(page, TranslatePage.Names.Preview).IsEffectivelyVisible && Named<Control>(page, TranslatePage.Names.Source).IsEffectivelyVisible, "preview closed, columns back");

            // export the translated PDF (real engine)
            ClickInRail412(t, TranslatePage.Names.ExportPrefix + "pdf");
            Settle412(t, 120);
            Eq(TranslateOutput.Pdf, t.Saves[^1].Kind, "save picker asked for the PDF");
            True(t.Saves[^1].Suggested.EndsWith("_翻譯.pdf", StringComparison.Ordinal), "suggested name " + t.Saves[^1].Suggested);
            string outPdf = Path.Combine(outDir, Path.GetFileName(t.Saves[^1].Suggested));
            True(File.Exists(outPdf) && vm.LastExport.Contains(outPdf), "translated PDF written: " + vm.Status);
            var engine = t.Engine.Get()!;
            Eq(3, engine.Inspect(outPdf).Pages, "translated PDF pages");
            True(Regex.Replace(engine.PageText(outPdf, 0), @"\s", "").Contains("保留這一句原樣", StringComparison.Ordinal), "the typed translation is in the PDF's text");
            Eq(pdfSha, Sha(pdf), "source PDF unchanged");
            True(vm.HasUnsaved, "a PDF export does not clear unsaved");

            // .md and the work file clear unsaved
            ClickInRail412(t, TranslatePage.Names.ExportPrefix + "md");
            Settle412(t);
            True(t.Saves[^1].Suggested.EndsWith("_翻譯工作稿.md", StringComparison.Ordinal), "suggested .md name " + t.Saves[^1].Suggested);
            True(File.Exists(Path.Combine(outDir, Path.GetFileName(t.Saves[^1].Suggested))), ".md written");
            True(!vm.HasUnsaved, ".md export clears unsaved");
            vm.SetTranslation(0, "改過的標題 1");
            True(vm.HasUnsaved, "an edit is unsaved again");
            ClickInRail412(t, TranslatePage.Names.ExportPrefix + "work");
            Settle412(t);
            string workFile = Path.Combine(outDir, Path.GetFileName(t.Saves[^1].Suggested));
            True(workFile.EndsWith(".dsptr.json", StringComparison.Ordinal) && File.Exists(workFile), "work file written: " + workFile);
            Eq(workFile, vm.WorkPath, "work path remembered");
            True(!vm.HasUnsaved, "saving the work clears unsaved");
            Eq("改過的標題 1", TranslationWork.FromJson(File.ReadAllText(workFile)).Pages[0].Translatable()[0].Translation, "the work file holds the edit");
            Eq(0, t.Asked.Count, "nothing asked while nothing was unsaved");

            // the unsaved prompt: open again, "no" keeps the work
            vm.SetTranslation(1, "再改一次");
            var before = vm.Work;
            answer = false;
            MouseClick(t.Window, Named<Control>(page, TranslatePage.Names.Open));
            Settle412(t);
            Eq(1, t.Asked.Count, "asked once before replacing unsaved translations");
            Eq(t.Vm.T("translate.leave"), t.Asked[0], "the leave question");
            Same412(before, vm.Work, "\"no\" keeps the work");

            // dark
            t.Vm.Prefs.Theme = ShellSettings.ThemeDark;
            Pump(() => true);
            Readable(page, true, "translate (dark)");
            NoSymbolIcons(page, "translate (dark)");
            t.Vm.Prefs.Theme = ShellSettings.ThemeLight;
            Pump(() => true);

            // 1024 px
            FitsAt(t.Window, page, rail, 1024, Header412.Select(n => Named<Control>(page, n)).ToArray());
            True(Named<Control>(page, TranslatePage.Names.Pages).Bounds.Width <= TranslatePage.Names.StripNarrow + 0.5, "the page strip narrows at 1024 px");
            t.Window.Width = 1280;
            Pump(() => true);

            // closing the window with unsaved translations: no = stays, yes = closes
            var questions = new List<string>();
            t.View.ConfirmClose = q => { questions.Add(q); return Task.FromResult(false); };
            t.Window.Close();
            Pump(() => true);
            Eq(1, questions.Count, "closing asks once");
            Eq(t.Vm.T("translate.leave"), questions[0], "closing asks the leave question");
            True(t.Window.IsVisible, "\"no\" keeps the window open");
            Same412(before, vm.Work, "and the work");
            t.View.ConfirmClose = q => { questions.Add(q); return Task.FromResult(true); };
            t.Window.Close();
            Pump(() => !t.Window.IsVisible, 5);
            Eq(2, questions.Count, "asked again on the second close");
            closed = true;
        }
        finally
        {
            t.View.ConfirmClose = _ => Task.FromResult(true);
            if (closed) { t.Vm.Dispose(); Pump(() => true); }
            else Close(t.Window, t.Vm);
        }

        // English: no Chinese left on the screen (the source text is English; nothing translated yet)
        string enSrc = NewDir("tr102-en");
        string enPdf = "";
        var e = OpenTranslate412("tr102en", () => [enPdf], NewDir("tr102-en-out"), () => true, ShellText.En);
        try
        {
            enPdf = BlankPdf412(e.Engine, enSrc, "paper.pdf", 2);
            var leftovers = new List<string>();
            NoChinese(e.Page, "translate empty (en)", leftovers);
            MouseClick(e.Window, Named<Control>(e.Page, TranslatePage.Names.Open));
            Settle412(e);
            True(e.Page.ViewModel.Work is not null, "English: work opened");
            Eq("0 / 7 paragraphs", e.Page.ViewModel.ProgressText, "English progress");
            NoChinese(e.Page, "translate (en)", leftovers);
            var rail = Named<ActionRail>(e.Page, TranslatePage.Names.Rail);
            for (int s = 0; s < rail.Segments.Count; s++)
            {
                rail.Expand(s);
                Pump(() => !rail.TimerRunning, 5);
                NoChinese(e.Page, "translate rail " + s + " (en)", leftovers);
            }
            True(leftovers.Count == 0, "English: no Chinese left (" + string.Join(" | ", leftovers.Take(12)) + ")");
            True(e.Page.ViewModel.SuggestedPath(TranslateOutput.Pdf).EndsWith(".pdf", StringComparison.Ordinal)
                 && !ChineseLeft(Path.GetFileName(e.Page.ViewModel.SuggestedPath(TranslateOutput.Pdf))), "English: the suggested file name has no Chinese suffix");
        }
        finally
        {
            e.View.ConfirmClose = _ => Task.FromResult(true);
            Close(e.Window, e.Vm);
        }
    }

    /// <summary>T103: speed with a 120-page document. Opening (text spans read in the background, 2 ms each), translating
    /// everything (20 ms per paragraph) and exporting the translated PDF run in the background: every click returns in
    /// under 0.1 s and the longest UI slice stays under 0.1 s; "停止" ends the translation within a second, with only
    /// part of it done; the work stays editable.</summary>
    private static void T103TranslateSpeed()
    {
        double before = _maxUiSlice;
        string src = NewDir("tr103-src"), outDir = NewDir("tr103-out");
        string pdf = "";
        var t = OpenTranslate412("tr103", () => [pdf], outDir, () => true, delayMs: 20, spansDelayMs: 2);
        var page = t.Page;
        var vm = page.ViewModel;
        try
        {
            pdf = BlankPdf412(t.Engine, src, "long.pdf", 120);
            // warm-up: a small document first (first-time JIT and templates), then the measured one
            string warm = BlankPdf412(t.Engine, src, "warm.pdf", 2);
            string current = warm;
            page.PickOpen = () => Task.FromResult<IReadOnlyList<string>>([current]);
            MouseClick(t.Window, Named<Control>(page, TranslatePage.Names.Open));
            Settle412(t);
            current = pdf;
            _maxUiSlice = 0;
            var clicks = new List<(string What, double Seconds)>();
            void Click(string what, Control c)
            {
                var sw = Stopwatch.StartNew();
                MouseClick(t.Window, c);
                clicks.Add((what, sw.Elapsed.TotalSeconds));
            }

            Click("open 120 pages", Named<Control>(page, TranslatePage.Names.Open));
            True(vm.Busy, "opening runs in the background (busy right after the click)");
            True(Named<Control>(page, TranslatePage.Names.Busy).IsEffectivelyVisible, "the busy sign shows while opening");
            Settle412(t, 120);
            Eq(120, vm.Work!.Pages.Count, "120 pages opened: " + vm.Status);
            Measurements["t103_open_max_slice_s"] = Math.Round(_maxUiSlice, 3);

            Click("translate all", Named<Control>(page, TranslatePage.Names.TranslateAll));
            True(vm.Translating, "translating runs in the background");
            Pump(() => t.Fake.Calls >= 10, 60);
            True(Named<Control>(page, TranslatePage.Names.Stop).IsEffectivelyVisible && !Named<Control>(page, TranslatePage.Names.TranslateAll).IsEffectivelyVisible,
                "stop replaces the translate buttons while translating");
            var stopWatch = Stopwatch.StartNew();
            Click("stop", Named<Control>(page, TranslatePage.Names.Stop));
            Pump(() => !vm.Translating && !vm.Busy, 5);
            double stopped = stopWatch.Elapsed.TotalSeconds;
            Measurements["t103_stop_s"] = Math.Round(stopped, 3);
            True(stopped < 1.0, $"stop ends the translation in {stopped:0.000}s < 1 s");
            var (done, total) = vm.Work.Progress();
            True(done >= 10 && done < total, $"part of it translated ({done}/{total})");
            vm.SetTranslation(0, "停止後還能改");
            Eq("停止後還能改", vm.Work.Pages[vm.PageIndex].Translatable()[0].Translation, "still editable after stop");

            ClickInRail412(t, TranslatePage.Names.ExportPrefix + "pdf");
            True(vm.Busy, "export runs in the background");
            Settle412(t, 240);
            string outPdf = Path.Combine(outDir, Path.GetFileName(t.Saves[^1].Suggested));
            True(File.Exists(outPdf), "120-page PDF exported: " + vm.Status);
            Eq(120, t.Engine.Get()!.Inspect(outPdf).Pages, "exported pages");

            double slice = _maxUiSlice;
            Measurements["t103_max_slice_s"] = Math.Round(slice, 3);
            foreach (var (what, seconds) in clicks)
                True(seconds < 0.1, $"click \"{what}\" returns in {seconds:0.000}s < 0.1 s");
            True(slice < 0.1, $"longest UI slice {slice:0.000}s < 0.1 s");
        }
        finally
        {
            _maxUiSlice = Math.Max(before, _maxUiSlice);
            t.View.ConfirmClose = _ => Task.FromResult(true);
            Close(t.Window, t.Vm);
        }
    }
}
