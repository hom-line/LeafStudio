using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using N = DuplexScanPDF.Notes.UI.Views.NotesNames;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.10 R6 T94-T97: the notes centre in English (spec `_handoff/S4_10_R6_NOTES_ENGLISH_SPEC_zh_TW.md`,
/// dispatch `_handoff/S4_10_R6_CODEX_DISPATCH_zh_TW.md`). Written by Claude before the text move; the implementing
/// branches do not change these.</summary>
internal static partial class Program
{
    private static readonly Regex Cjk = new("[㐀-鿿豈-﫿]", RegexOptions.Compiled);
    private static readonly Regex Placeholder = new(@"\{\d+\}", RegexOptions.Compiled);
    /// <summary>Chinese that may stay on an English screen: the language name, and file text the test's own notes
    /// carry from the vendored test_notes defaults (a layer named 內容, a section named 一般; D144: file text is not
    /// translated).</summary>
    private static readonly string[] AllowedChineseParts = ["繁體中文"];
    private static readonly string[] AllowedChineseExact = ["內容", "一般"];

    private static bool ChineseLeft(string text)
    {
        string t = text.Trim();
        if (AllowedChineseExact.Contains(t)) return false;
        foreach (string a in AllowedChineseParts) t = t.Replace(a, "");
        return Cjk.IsMatch(t);
    }

    /// <summary>Every text a person sees or hears under <paramref name="root"/>: text blocks, string content,
    /// placeholders, tooltips, accessible names (visual and logical trees, controls on screen only). The text in text
    /// boxes is the user's own and is skipped.</summary>
    private static IEnumerable<(string Where, string Text)> ScreenTexts(Control root)
    {
        var seen = new HashSet<Control>();
        foreach (var c in root.GetSelfAndVisualDescendants().OfType<Control>().Concat(root.GetSelfAndLogicalDescendants().OfType<Control>()))
        {
            // on screen: in a window or an open popup (a control only in the logical tree is not shown)
            if (!seen.Add(c) || !c.IsEffectivelyVisible || TopLevel.GetTopLevel(c) is null && c.FindAncestorOfType<PopupRoot>() is null) continue;
            string where = c.GetType().Name + (string.IsNullOrEmpty(c.Name) ? "" : "#" + c.Name);
            if (c is TextBlock { Text: { } t } && c.GetVisualAncestors().OfType<TextBox>().FirstOrDefault() is null) yield return (where, t);
            if (c is TextBox box && box.PlaceholderText is { } ph) yield return (where + ".placeholder", ph);
            if (c is ContentControl { Content: string s }) yield return (where, s);
            if (ToolTip.GetTip(c) is string tip) yield return (where + ".tooltip", tip);
            if (AutomationProperties.GetName(c) is { Length: > 0 } name) yield return (where + ".name", name);
        }
    }

    private static void NoChinese(Control root, string what, List<string> leftovers)
    {
        foreach (var (where, text) in ScreenTexts(root))
            if (ChineseLeft(text)) leftovers.Add($"{what}: {where} = \"{text}\"");
    }

    private static (Window Window, ShellViewModel Vm, MainView Main, AllNotesViewModel Notes) OpenR6Notes(
        string tag, string language, int count = 3, string animations = ShellSettings.AnimationsOff, bool noRoots = false)
    {
        string root = NewDir(tag), second = NewDir(tag + "-second");
        for (int i = 1; i <= count; i++) SaveNote(root, $"Note {i}", $"Body {i} [[Note {(i % count) + 1}]]");
        SaveNote(second, "Second folder note", "Body");
        string shell = NewDir(tag + "-shell");
        new ShellSettings { DataDirectory = shell }.SaveLanguageChoice(language);
        var (window, vm, view) = Open(Services(NotesEnv(noRoots ? [] : [root, second], out _), shell));
        vm.Prefs.Animations = animations;
        vm.Prefs.Theme = ShellSettings.ThemeLight;
        vm.Navigate("notes");
        var notes = vm.Notes!;
        Pump(() => !notes.IsLoading && notes.Entries.Count == (noRoots ? 0 : count + 1), 10);
        var main = view.CurrentPage as MainView ?? view.CurrentPage!.GetVisualDescendants().OfType<MainView>().First();
        Pump(() => true);
        return (window, vm, main, notes);
    }

    private static Control OpenScreenR6(MainView main, AllNotesViewModel notes, string screen)
    {
        switch (screen)
        {
            case "detail":
                notes.OpenCardCommand.Execute(notes.VisibleCards.First(c => c.Title == "Note 1"));
                Pump(() => notes.Detail is { Loading: false }, 10);
                return main.GetVisualDescendants().OfType<NoteDetailView>().First();
            case "canvas":
                notes.OpenBoardsCommand.Execute(null);
                Pump(() => notes.IsBoardsOpen && notes.Boards is not null);
                notes.Boards!.NewTitle = "Board";
                Wait(notes.Boards.CreateAsync());
                Pump(() => notes.IsCanvasOpen, 10);
                return main.GetVisualDescendants().OfType<CanvasView>().First();
            default:
                return OpenScreen(main, notes, screen);
        }
    }

    private static void BackToGrid(Window window, MainView main, AllNotesViewModel notes)
    {
        notes.Detail = null;
        notes.CloseCanvas();
        notes.CloseImport();
        notes.CloseGraph();
        notes.CloseBoards();
        Pump(() => notes.IsGridOpen, 10);
    }

    /// <summary>T94: the notes centre's text table. Chinese and English have the same keys (English counted texts as
    /// .one / .other); English has no Chinese and no full-width punctuation; the placeholders match; every key Notes.Core
    /// returns is in both tables; Notes.UI and Notes.Desktop have no Chinese text left outside the Chinese table (file
    /// text marked "// file text (D144)" excepted) and no Leaf control fixed to Chinese (english: false).</summary>
    private static void T94NotesTextTable()
    {
        var zh = NotesText.Chinese;
        var en = NotesText.English;
        static string Base(string k) => k.EndsWith(".one", StringComparison.Ordinal) ? k[..^4] : k.EndsWith(".other", StringComparison.Ordinal) ? k[..^6] : k;
        var missing = zh.Keys.Where(k => !en.ContainsKey(k) && !(en.ContainsKey(k + ".one") && en.ContainsKey(k + ".other"))).ToList();
        True(missing.Count == 0, "English has every key: missing " + string.Join(", ", missing.Take(20)) + (missing.Count > 20 ? $" (+{missing.Count - 20})" : ""));
        var extra = en.Keys.Where(k => !zh.ContainsKey(k) && !zh.ContainsKey(Base(k))).ToList();
        True(extra.Count == 0, "no English key without Chinese: " + string.Join(", ", extra.Take(20)));
        foreach (var (k, v) in en)
        {
            True(!Cjk.IsMatch(v), $"English {k} has no Chinese: {v}");
            True(!v.Any(ch => ch is >= '＀' and <= '￯' or >= '　' and <= '〿'), $"English {k} has no full-width punctuation: {v}");
            if (!zh.TryGetValue(Base(k), out string? z)) continue;
            var zp = Placeholder.Matches(z).Select(m => m.Value).ToHashSet();
            var ep = Placeholder.Matches(v).Select(m => m.Value).ToHashSet();
            if (k.EndsWith(".one", StringComparison.Ordinal)) True(ep.IsSubsetOf(zp), $"English {k} placeholders within Chinese");
            else True(zp.SetEquals(ep), $"English {k} placeholders = Chinese ({string.Join(" ", zp)} / {string.Join(" ", ep)})");
        }

        var coreKeys = new HashSet<string>();
        foreach (string f in Directory.GetFiles(Path.Combine(_repo, "notes", "Notes.Core"), "*.cs", SearchOption.AllDirectories))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), "NoteMessage\\.Of\\(\"([\\w.]+)\""))
                coreKeys.Add(m.Groups[1].Value);
        True(coreKeys.Count >= 30, $"Notes.Core message keys found ({coreKeys.Count})");
        foreach (string k in coreKeys) True(zh.ContainsKey(k) && en.ContainsKey(k), "Notes.Core key in both tables: " + k);

        var left = new List<string>();
        var literal = new Regex("\"((?:[^\"\\\\]|\\\\.)*)\"");
        foreach (string dir in new[] { Path.Combine(_repo, "notes", "Notes.UI"), Path.Combine(_repo, "notes", "Notes.Desktop") })
        {
            foreach (string f in Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories))
            {
                if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
                if (!f.EndsWith(".cs", StringComparison.Ordinal) && !f.EndsWith(".axaml", StringComparison.Ordinal)) continue;
                if (Path.GetFileName(f) is "NotesText.Zh.cs" or "NotesText.cs") continue;   // the table and its Chinese date format
                int n = 0;
                foreach (string line in File.ReadLines(f))
                {
                    n++;
                    string s = line.Trim();
                    if (s.StartsWith("//", StringComparison.Ordinal) || s.StartsWith("<!--", StringComparison.Ordinal) || s.Contains("// file text (D144)")) continue;
                    if (s.Contains("english: false")) left.Add($"{Path.GetFileName(f)}:{n} english: false");
                    string code = line.Contains("//") && !line.Contains("\"") ? line[..line.IndexOf("//", StringComparison.Ordinal)] : line;
                    bool axaml = f.EndsWith(".axaml", StringComparison.Ordinal);
                    if (axaml ? Cjk.IsMatch(code) : literal.Matches(code).Any(m => Cjk.IsMatch(m.Groups[1].Value)))
                        left.Add($"{Path.GetFileName(f)}:{n}");
                }
            }
        }
        True(left.Count == 0, $"no Chinese text left in Notes.UI / Notes.Desktop ({left.Count}): " + string.Join(", ", left.Take(25)));
    }

    /// <summary>T95: the notes centre in English, started in English and also switched from Chinese in place. All
    /// notes (cards, list, search, both rail segments), the five other screens (the note while editing, the board with
    /// its align flyout and pickers, the graph's rail), the empty centre: no Chinese in any text, tooltip or accessible
    /// name (the test notes have English titles and text), no symbol icon, and at 1024 px wide the header, tools and
    /// each open rail segment stay inside.</summary>
    private static void T95NotesEnglish()
    {
        var left = new List<string>();
        foreach (string mode in new[] { "start", "switch" })
        {
            var (window, vm, main, notes) = OpenR6Notes("notes95-" + mode, mode == "start" ? ShellText.En : ShellText.Zh);
            try
            {
                if (mode == "switch")
                {
                    vm.SetLanguage(ShellText.En);
                    Pump(() => true);
                }
                Eq(ShellText.En, notes.Language, mode + ": notes view model in English");
                string what = "all notes (" + mode + ")";
                NoChinese(main, what, left);
                NoSymbolIcons(main, what);
                window.Width = 1024;
                Pump(() => true);
                var header = Named<Control>(main, N.Header);
                InsideWidth(main, [header, .. header.GetVisualDescendants().OfType<Button>()], what + " header at 1024 px");
                var rail = Named<ActionRail>(main, N.Rail);
                foreach (int seg in new[] { N.RailView, N.RailFolders })
                {
                    rail.Toggle(seg);
                    Pump(() => !rail.TimerRunning, 5);
                    NoChinese(main, $"{what}, rail segment {seg}", left);
                    InsideWidth(main, [rail], $"{what}, rail segment {seg} at 1024 px");
                    rail.Toggle(seg);
                    Pump(() => !rail.TimerRunning, 5);
                }
                window.Width = 1280;
                notes.ToggleSearchCommand.Execute(null);
                Pump(() => notes.IsSearchOpen);
                NoChinese(main, what + ", search", left);
                notes.ToggleSearchCommand.Execute(null);
                notes.IsListMode = true;
                Pump(() => true);
                NoChinese(main, what + ", list", left);
                notes.IsListMode = false;
                Pump(() => true);

                foreach (string screen in R5Screens)
                {
                    string w = $"{screen} ({mode})";
                    var view = OpenScreenR6(main, notes, screen);
                    Pump(() => true);
                    NoChinese(main, w, left);
                    NoSymbolIcons(view, w);
                    string? prefix = screen switch { "detail" => N.DetailPrefix, "canvas" => N.CanvasPrefix, "import" => N.ImportPrefix, _ => null };
                    window.Width = 1024;
                    Pump(() => true);
                    if (prefix is not null)
                    {
                        var h = Named<Control>(view, N.HeaderOf(prefix));
                        InsideWidth(view, [h, .. h.GetVisualDescendants().OfType<Button>()], w + " header at 1024 px");
                    }
                    if (screen == "graph")
                    {
                        var graphRail = Named<ActionRail>(main, N.GraphRail);
                        graphRail.Toggle(0);
                        Pump(() => !graphRail.TimerRunning, 5);
                        NoChinese(main, w + ", rail", left);
                        InsideWidth(main, [graphRail], w + ", rail at 1024 px");
                        graphRail.Toggle(0);
                        Pump(() => !graphRail.TimerRunning, 5);
                    }
                    window.Width = 1280;
                    Pump(() => true);
                    if (screen == "detail")
                    {
                        var d = notes.Detail!;
                        d.EditCommand.Execute(null);
                        Pump(() => d.IsEditing && !d.IsEditLoading, 10);
                        NoChinese(main, w + ", editing", left);
                    }
                    if (screen == "canvas")
                    {
                        var c = notes.Canvas!;
                        c.AddText("Card");
                        c.AddText("Card 2");
                        c.SelectAll();
                        Pump(() => true);
                        NoChinese(main, w + ", two cards selected", left);
                        var align = Named<Button>(view, N.Align);
                        var flyout = (Flyout)align.Flyout!;
                        MouseClick(window, align);
                        Pump(() => flyout.IsOpen, 5);
                        NoChinese((Control)flyout.Content!, w + ", align flyout", left);
                        flyout.Hide();
                        Pump(() => !flyout.IsOpen, 5);
                        c.IsNotePickerOpen = true;
                        Pump(() => true);
                        NoChinese(main, w + ", note picker", left);
                        c.IsNotePickerOpen = false;
                        c.IsPdfPickerOpen = true;
                        Pump(() => true);
                        NoChinese(main, w + ", PDF picker", left);
                        c.IsPdfPickerOpen = false;
                        Pump(() => true);
                    }
                    BackToGrid(window, main, notes);
                }
            }
            finally { Close(window, vm); }
        }

        var (w2, vm2, main2, _) = OpenR6Notes("notes95-empty", ShellText.En, noRoots: true);
        try { NoChinese(main2, "empty notes centre", left); }
        finally { Close(w2, vm2); }
        True(left.Count == 0, $"English notes centre has no Chinese ({left.Count}): " + string.Join(" | ", left.Distinct().Take(25)));
    }

    /// <summary>T96: changing the language in place keeps everything (D146 A): the card grid's scroll position, the
    /// open note with its unsaved edit, the board with its cards, selection and undo history, the current screen.
    /// Texts change (the 匯入 PDF button, the screen headers' back button); each change stays under 0.1 s.</summary>
    private static void T96NotesLanguageInPlace()
    {
        var (window, vm, main, notes) = OpenR6Notes("notes96", ShellText.Zh, count: 40, animations: ShellSettings.AnimationsOn);
        try
        {
            double Switch(string lang)
            {
                var sw = Stopwatch.StartNew();
                vm.SetLanguage(lang);
                double s = sw.Elapsed.TotalSeconds;
                Pump(() => true);
                True(s < 0.1, $"switch to {lang}: {s:0.000} s < 0.1 s");
                return s;
            }

            var import = Named<LeafButton>(main, N.ImportPdf);
            string zhImport = import.Text;
            var scroller = Named<Control>(main, N.CardRows).GetVisualAncestors().OfType<ScrollViewer>().First();
            scroller.Offset = new Vector(0, 300);
            Pump(() => true);
            var offset = scroller.Offset;
            int cards = notes.VisibleCards.Count;
            Switch(ShellText.En);
            True(import.Text != zhImport && !Cjk.IsMatch(import.Text), "匯入 PDF changed to English: " + import.Text);
            True(!Cjk.IsMatch(ToolTip.GetTip(import) as string ?? ""), "its tooltip too");
            Eq(offset, scroller.Offset, "card grid scroll position kept");
            Eq(cards, notes.VisibleCards.Count, "cards kept");
            True(notes.IsGridOpen, "still on all notes");
            Switch(ShellText.Zh);
            Eq(zhImport, import.Text, "back to the Chinese words");
            Eq(offset, scroller.Offset, "scroll position kept after switching back");
            Eq(cards, notes.VisibleCards.Count, "cards kept after switching back");

            notes.OpenCardCommand.Execute(notes.VisibleCards.First(c => c.Title == "Note 1"));
            Pump(() => notes.Detail is { Loading: false }, 10);
            var d = notes.Detail!;
            d.EditCommand.Execute(null);
            Pump(() => d.IsEditing && !d.IsEditLoading, 10);
            d.EditPages[0].Text = "draft not saved";
            var back = Named<LeafButton>(main.GetVisualDescendants().OfType<NoteDetailView>().First(), N.BackOf(N.DetailPrefix));
            string zhBack = ToolTip.GetTip(back) as string ?? "";
            Switch(ShellText.En);
            True(ReferenceEquals(d, notes.Detail) && d.IsEditing, "same note, still editing");
            Eq("draft not saved", d.EditPages[0].Text, "unsaved edit kept");
            True((ToolTip.GetTip(back) as string ?? "") != zhBack && !Cjk.IsMatch(ToolTip.GetTip(back) as string ?? ""), "back button tooltip in English");
            Switch(ShellText.Zh);
            Eq("draft not saved", d.EditPages[0].Text, "unsaved edit kept after switching back");
            notes.Detail = null;
            Pump(() => notes.IsGridOpen, 10);

            OpenScreenR6(main, notes, "canvas");
            var c = notes.Canvas!;
            c.AddText("Card");
            c.AddText("Card 2");
            c.SelectAll();
            Pump(() => true);
            int nodes = c.Session.Document.Nodes.Count;
            var selected = c.Selected.ToHashSet();
            Switch(ShellText.En);
            True(ReferenceEquals(c, notes.Canvas) && notes.IsCanvasOpen, "same board, still open");
            Eq(nodes, c.Session.Document.Nodes.Count, "cards kept");
            True(c.Session.CanUndo, "undo history kept");
            True(selected.SetEquals(c.Selected), "selection kept");
            Switch(ShellText.Zh);
            True(ReferenceEquals(c, notes.Canvas) && notes.IsCanvasOpen, "same board after switching back");
            True(nodes == c.Session.Document.Nodes.Count && c.Session.CanUndo && selected.SetEquals(c.Selected), "cards, undo and selection kept after switching back");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T97: the stand-alone notes program's language (D147 A): the shell's saved choice (English, Chinese,
    /// follow Windows), Chinese without a shell settings file, DSP_UI_LANGUAGE first; the shell's settings file is
    /// never written.</summary>
    private static void T97NotesProgramLanguage()
    {
        var before = App.ShellSettings;
        string? env = Environment.GetEnvironmentVariable(ShellText.EnvOverride);
        try
        {
            Environment.SetEnvironmentVariable(ShellText.EnvOverride, null);
            foreach (var (choice, expected) in new[] { (ShellText.En, ShellText.En), (ShellText.Zh, ShellText.Zh), (ShellText.System, ShellText.SystemLanguage()) })
            {
                string dir = NewDir("notes97");
                var settings = new ShellSettings { DataDirectory = dir };
                settings.SaveLanguageChoice(choice);
                string sha = Sha(settings.SettingsPath);
                App.ShellSettings = settings;
                var app = new App();
                app.Initialize();
                var prefs = app.ReadPrefs();
                Eq(expected, prefs.Language, "notes program language for the shell's choice " + choice);
                // the screen itself follows: the 匯入 PDF button of a notes view made with these preferences
                var main = new MainView { DataContext = NotesModule.Create(NotesEnv([], out _)).Item2, Prefs = prefs };
                var w = new Window { Width = 1000, Height = 700, Content = main };
                w.Show();
                Pump(() => true);
                string text = Named<LeafButton>(main, N.ImportPdf).Text;
                True(expected == ShellText.En ? !Cjk.IsMatch(text) : Cjk.IsMatch(text), $"the notes screen is in {expected}: {text}");
                w.Close();
                Eq(sha, Sha(settings.SettingsPath), "the shell's settings file unchanged");
                Eq(1, Directory.GetFiles(dir).Length, "nothing else written next to it");
            }
            var none = new ShellSettings { DataDirectory = NewDir("notes97-none") };
            App.ShellSettings = none;
            var app2 = new App();
            app2.Initialize();
            Eq(ShellText.Zh, app2.ReadPrefs().Language, "no shell settings file: Chinese");
            True(!File.Exists(none.SettingsPath), "and none is created");
            Environment.SetEnvironmentVariable(ShellText.EnvOverride, ShellText.En);
            Eq(ShellText.En, app2.ReadPrefs().Language, "DSP_UI_LANGUAGE=en-US wins");
            var zhSettings = new ShellSettings { DataDirectory = NewDir("notes97-env") };
            zhSettings.SaveLanguageChoice(ShellText.Zh);
            App.ShellSettings = zhSettings;
            Eq(ShellText.En, new App().ReadPrefs().Language, "DSP_UI_LANGUAGE wins over the saved choice");
        }
        finally
        {
            Environment.SetEnvironmentVariable(ShellText.EnvOverride, env);
            App.ShellSettings = before;
        }
    }
}
