using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83l (K9-K12 all A, the user 2026-12-26): note cards and a new note in one click. Only the tests' own
/// temp folders are written.</summary>
internal static partial class Program
{
    private sealed record S683lWorld(Window Window, ShellViewModel Vm, ShellView View, MainView Main, AllNotesViewModel Notes, string Root);

    private static S683lWorld OpenNotes683l(string tag, bool animations = false)
    {
        string root = NewDir(tag);
        Directory.CreateDirectory(Path.Combine(root, "工作"));
        SaveNote(Path.Combine(root, "工作"), "Work one", "第一行\n第二行\n第三行 [[Top note]]");
        SaveNote(Path.Combine(root, "工作"), "Work two", "x");
        SaveNote(root, "Top note", "最上層");
        File.WriteAllText(Path.Combine(root, "plain.md"), "# 不是筆記");
        string shell = NewDir(tag + "-shell");
        new ShellSettings { DataDirectory = shell }.SaveLanguageChoice("zh-TW");
        var (window, vm, view) = Open(Services(NotesEnv([root], out _), shell));
        vm.Prefs.Animations = animations ? ShellSettings.AnimationsOn : ShellSettings.AnimationsOff;
        vm.Prefs.Theme = ShellSettings.ThemeLight;
        vm.Navigate("notes");
        var notes = vm.Notes!;
        Pump(() => !notes.IsLoading && notes.Entries.Count == 4, 10);
        var main = view.CurrentPage as MainView ?? view.CurrentPage!.GetVisualDescendants().OfType<MainView>().First();
        return new(window, vm, view, main, notes, root);
    }

    private static int S683lNoteFiles(string root) => Directory.GetFiles(root, "*.tnote", SearchOption.AllDirectories).Length;

    private static T S683lNamed<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    /// <summary>T812 (K9 A): a note card's strip has its group's colour in the notes graph, and changes with it; files
    /// that are not notes have none; pages, links and where it is are in ⋯ and the tooltip; the preview is two lines.</summary>
    private static void T812CardStrips()
    {
        var w = OpenNotes683l("t812");
        try
        {
            var card = w.Notes.VisibleCards.First(c => c.Title == "Work one");
            True(card.HasCategory && card.Category!.Label == "工作", "the group: " + card.Category?.Label);
            var palette = GraphCategories.Build(w.Notes.Entries.Where(e => e.IsVerifiedNote), GraphColorSettings.Load(w.Notes.GraphColorsPath), k => k);
            Eq(palette.Items[palette.Of[card.Entry.DocumentId]].Color, ((ISolidColorBrush)card.CategoryBrush).Color, "the graph's colour");
            False(w.Notes.VisibleCards.First(c => c.Entry.Kind == ".md").HasCategory, "a Markdown file has no strip");
            Pump(() => w.Main.GetVisualDescendants().OfType<Border>().Any(b => b.Name == NotesNames.CardStrip && b.IsEffectivelyVisible), 5);
            True(w.Main.GetVisualDescendants().OfType<Button>().Count(b => b.Name == NotesNames.CardMore) >= 4, "each card has ⋯");
            True(card.DetailLines.Contains("類別：工作") && card.DetailLines.Any(l => l.StartsWith("位置：", StringComparison.Ordinal)), "⋯: " + string.Join(" / ", card.DetailLines));
            True(card.DetailLines.Contains("1 個連結") && card.DetailsTip.Contains("1 個連結", StringComparison.Ordinal), "the link count is in ⋯ and the tooltip");
            // the graph's colour changed: the card follows
            w.Notes.OpenGraphCommand.Execute(null);
            Pump(() => w.Notes.Graph is not null, 5);
            True(w.Notes.Graph!.SetColor(card.Category!.Key, "#123456"), "a colour in the graph");
            Eq(Color.Parse("#123456"), ((ISolidColorBrush)card.CategoryBrush).Color, "the card follows");
            w.Notes.Graph.BackCommand.Execute(null);
            Pump(() => w.Notes.IsGridOpen, 5);
            var preview = w.Main.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == card.PreviewText && t.IsEffectivelyVisible);
            True(preview is null || preview.MaxLines == 2, "the first two lines");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T813 (K10, K11 A): the round 新筆記 (named, reachable by the keyboard) opens a blank note at once, the
    /// caret in its text, titled 「未命名筆記 MM-dd HH:mm」, with where it is kept; no file is made yet.</summary>
    private static void T813NewNoteButton()
    {
        var w = OpenNotes683l("t813");
        try
        {
            int before = S683lNoteFiles(w.Root);
            var quick = S683lNamed<Button>(w.Main, NotesNames.NewQuick);
            True(quick.IsEffectivelyVisible && quick.Focusable, "the button is there and can be reached by the keyboard");
            Eq("新筆記", Avalonia.Automation.AutomationProperties.GetName(quick), "its name");
            True((ToolTip.GetTip(quick) as string ?? "").Contains("Ctrl+Shift+M", StringComparison.Ordinal), "the key in its tooltip");
            Click(quick);
            Pump(() => w.Notes.IsDraftOpen, 5);
            var draft = w.Notes.Draft!;
            True(draft.Title.StartsWith("未命名筆記 ", StringComparison.Ordinal) && draft.Title.Length == "未命名筆記 12-26 16:30".Length, "the title: " + draft.Title);
            Eq("存在：" + w.Root, draft.FolderText, "where it is kept");
            False(w.Notes.IsGridOpen, "the new note covers all notes");
            Pump(() => w.Window.FocusManager?.GetFocusedElement() is WikiLinkTextBox box && box.FindAncestorOfType<DraftNoteView>() is not null, 5);
            Eq(before, S683lNoteFiles(w.Root), "nothing written yet");
            Click(quick);
            Eq(draft, w.Notes.Draft, "a second click keeps the same new note");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T814 (K11 A): the first line typed becomes the title (not ``` lines, not [ ] |), until the title is
    /// changed by hand.</summary>
    private static void T814FirstLineTitle()
    {
        Eq("Plan A", DraftNoteViewModel.FirstLine("\n  # Plan A\nmore"), "a heading's words");
        Eq("a b", DraftNoteViewModel.FirstLine("```\nx\n```\n[[a|b]]"), "not ``` and no [ ] |");
        Eq(80, DraftNoteViewModel.FirstLine(new string('字', 120)).Length, "at most 80");
        var w = OpenNotes683l("t814");
        try
        {
            var draft = w.Notes.StartDraft();
            string auto = draft.Title;
            draft.Body.Text = "會議紀錄\n第二行";
            Eq("會議紀錄", draft.Title, "the first line");
            draft.Body.Text = "";
            Eq(auto, draft.Title, "nothing: 未命名筆記 again");
            draft.Title = "我的標題";
            draft.Body.Text = "別的第一行";
            Eq("我的標題", draft.Title, "changed by hand: it stays");
            Pump(() => w.Main.GetVisualDescendants().OfType<TextBox>().Any(t => t.Name == NotesNames.DraftTitle && t.Text == "我的標題"), 5);
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T815 (K12 A): nothing typed and 返回: nothing is left; typed and 返回: saved without asking, an
    /// ordinary note with the text exactly; a save that fails keeps the note open with the reason and the text.</summary>
    private static void T815DraftSaving()
    {
        var w = OpenNotes683l("t815");
        try
        {
            int before = S683lNoteFiles(w.Root);
            w.Notes.StartDraft();
            Pump(() => w.Main.GetVisualDescendants().OfType<DraftNoteView>().Any(v => v.IsEffectivelyVisible), 5);
            var back = S683lNamed<Button>(w.Main, NotesNames.BackOf(NotesNames.DraftPrefix));
            True(back.Command?.CanExecute(null) == true, "返回 can be pressed");
            back.Command!.Execute(null);          // what a click on it does
            Pump(() => !w.Notes.IsDraftOpen && w.Notes.IsGridOpen, 5);
            Eq(before, S683lNoteFiles(w.Root), "empty: nothing left");

            var draft = w.Notes.StartDraft();
            draft.Body.Text = "購物清單\n- 牛奶\n```\nx = 1\n```";
            True(w.Main.TryInnerBack(), "Alt+← leaves the new note");
            Pump(() => !w.Notes.IsDraftOpen && w.Notes.Entries.Any(e => e.Title == "購物清單"), 10);
            Eq(before + 1, S683lNoteFiles(w.Root), "one file");
            var entry = w.Notes.Entries.Single(e => e.Title == "購物清單");
            Eq(w.Root, Path.GetDirectoryName(entry.Path), "in the folder 新增… uses");
            Eq("購物清單\n- 牛奶\n```\nx = 1\n```", FlowTextEditor.Read(entry).FlowTexts[0], "the text exactly");
            True(entry.IsVerifiedNote, "an ordinary note");

            // a save that fails: the folder is gone and a file has its name
            string root = NewDir("t815-gone");
            var w2 = OpenNotes683lAt(root);
            try
            {
                var d2 = w2.Notes.StartDraft();
                d2.Body.Text = "不要丟掉";
                Directory.Delete(root, true);
                File.WriteAllText(root, "a file where the folder was");
                _ = w2.Notes.LeaveDraftAsync();
                Pump(() => d2.HasProblem, 10);
                True(w2.Notes.IsDraftOpen && d2.Body.Text == "不要丟掉", "still open, the text kept: " + d2.Problem);
                True(S683lNamed<TextBlock>(w2.Main, NotesNames.DraftProblem).IsEffectivelyVisible, "the reason is shown");
            }
            finally { Close(w2.Window, w2.Vm); if (File.Exists(root)) File.Delete(root); }
        }
        finally { Close(w.Window, w.Vm); }
    }

    private static S683lWorld OpenNotes683lAt(string root)
    {
        SaveNote(root, "Only note", "x");
        string shell = NewDir("t815-gone-shell");
        new ShellSettings { DataDirectory = shell }.SaveLanguageChoice("zh-TW");
        var (window, vm, view) = Open(Services(NotesEnv([root], out _), shell));
        vm.Prefs.Animations = ShellSettings.AnimationsOff;
        vm.Navigate("notes");
        var notes = vm.Notes!;
        Pump(() => !notes.IsLoading && notes.Entries.Count == 1, 10);
        var main = view.CurrentPage as MainView ?? view.CurrentPage!.GetVisualDescendants().OfType<MainView>().First();
        return new(window, vm, view, main, notes, root);
    }

    /// <summary>T816 (K10, K12 A): Ctrl+Shift+M from another page opens a new note in the notes centre; going to another
    /// page saves it; closing the window saves it too, without asking.</summary>
    private static void T816NewNoteKeyAndLeaving()
    {
        var w = OpenNotes683l("t816");
        bool closed = false;
        try
        {
            int before = S683lNoteFiles(w.Root);
            w.Vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            Press(w.Window, Avalonia.Input.Key.M, PhysicalKey.M, RawInputModifiers.Control | RawInputModifiers.Shift);
            Pump(() => w.Vm.CurrentKey == ShellViewModel.NotesKey && w.Notes.IsDraftOpen, 5);
            True(w.Vm.Actions.All.Any(a => a.Id == "notes.new" && a.Keys.Contains("Ctrl+Shift+M")), "listed in 指令 and F1 with its key");
            w.Notes.Draft!.Body.Text = "換頁就存";
            w.Vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => !w.Notes.IsDraftOpen && w.Notes.Entries.Any(e => e.Title == "換頁就存"), 10);
            Eq(before + 1, S683lNoteFiles(w.Root), "another page: saved");

            w.Vm.StartNewNote();
            w.Notes.Draft!.Body.Text = "關視窗也存";
            w.Window.Close();
            Pump(() => !w.Window.IsVisible, 15);
            closed = true;
            Eq(before + 2, S683lNoteFiles(w.Root), "closing the window: saved");
            True(Directory.GetFiles(w.Root, "*.tnote", SearchOption.AllDirectories).Any(f => Path.GetFileNameWithoutExtension(f) == "關視窗也存"), "its name");
        }
        finally { if (closed) w.Vm.Dispose(); else Close(w.Window, w.Vm); }
    }

    /// <summary>T817 (K10 A): pointed at, the icon moves once (about 0.4 s); with 減少動態效果 it does not move.</summary>
    private static void T817IconMotion()
    {
        var w = OpenNotes683l("t817", animations: true);
        try
        {
            var quick = S683lNamed<Button>(w.Main, NotesNames.NewQuick);
            var icon = S683lNamed<NewNoteIcon>(w.Main, NotesNames.NewQuickIcon);
            void Hover()
            {
                var p = quick.TranslatePoint(new Point(quick.Bounds.Width / 2, quick.Bounds.Height / 2), w.Window) ?? throw new InvalidOperationException("not on screen");
                w.Window.MouseMove(new Point(1, 1), RawInputModifiers.None);
                Pump(() => true);
                w.Window.MouseMove(p, RawInputModifiers.None);
                Pump(() => true);
            }
            Hover();
            Eq(1, icon.Played, "animations on: it moves");
            Eq(TimeSpan.FromMilliseconds(400), NewNoteIcon.Length, "about 0.4 s");
            w.Vm.Prefs.Animations = ShellSettings.AnimationsOff;
            Hover();
            Eq(1, icon.Played, "減少動態效果: it does not move");
        }
        finally { Close(w.Window, w.Vm); }
    }
}
