using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Markdown;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>LN1 (spec _handoff/LN1_MD_NOTE_CORE_SPEC_zh_TW.md, M1-M9 all A, the user 2026-12-26): Markdown notes in the
/// notes centre (M9 A: the small screens). Only the tests' own temp folders are written.</summary>
internal static partial class Program
{
    private sealed record Ln1World(Window Window, ShellView View, MainView Main, AllNotesViewModel Notes, string Root);

    private static Ln1World OpenLn1(string tag, Action<string> fill, int expect)
    {
        string root = NewDir(tag);
        fill(root);
        string shell = NewDir(tag + "-shell");
        new ShellSettings { DataDirectory = shell }.SaveLanguageChoice("zh-TW");
        var (window, vm, view) = Open(Services(NotesEnv([root], out _), shell));
        vm.Prefs.Animations = ShellSettings.AnimationsOff;
        vm.Navigate("notes");
        var notes = vm.Notes!;
        try { Pump(() => !notes.IsLoading && notes.Entries.Count == expect, 60); }
        catch (TimeoutException) { throw new TimeoutException($"notes did not load {expect}: loading {notes.IsLoading}, entries " + string.Join(", ", notes.Entries.Select(e => e.Path))); }
        var main = view.CurrentPage as MainView ?? view.CurrentPage!.GetVisualDescendants().OfType<MainView>().First();
        return new(window, view, main, notes, root);
    }

    /// <summary>Opens a note the way a click on its card does.</summary>
    private static void Ln1Open(Ln1World w, NoteIndexEntry entry) =>
        w.Notes.Open(w.Notes.VisibleCards.Single(c => c.Entry.Path == entry.Path));

    private static void Ln1Md(string dir, string name, string text) =>
        File.WriteAllBytes(Path.Combine(dir, name), MdParser.Encode(text, false));

    /// <summary>T880 (M9 A): a .md note's card shows its first lines and #tags; the graph and backlinks include .md
    /// notes, both ways with a .tnote; the folder is watched, so a new .md file shows by itself.</summary>
    private static void T880MdCardsGraph()
    {
        var w = OpenLn1("t880", root =>
        {
            SaveNote(root, "手寫", "看 [[想法]]");
            Ln1Md(root, "想法.md", "---\ntags: [idea, 工作]\n---\n第一行 [[手寫]]\n第二行 #行內");
        }, 2);
        try
        {
            var md = w.Notes.Entries.Single(e => e.Kind == ".md");
            True(md.IsMarkdownNote && md.Tags.SequenceEqual(["idea", "工作", "行內"]), "the .md is a note with tags: " + string.Join(",", md.Tags));
            var card = w.Notes.VisibleCards.Single(c => c.Entry.Kind == ".md");
            True(card.PreviewText.Contains("第一行 [[手寫]]", StringComparison.Ordinal) && card.PreviewText.Contains("#idea #工作 #行內", StringComparison.Ordinal),
                "card preview: " + card.PreviewText);
            False(card.HasCategory, "no colour strip on a .md card yet");
            w.Notes.OpenGraphCommand.Execute(null);
            Pump(() => w.Notes.Graph is { IsBusy: false, Scene.Final: true }, 20);
            var surface = w.Main.GetVisualDescendants().OfType<GraphView>().First().GetVisualDescendants().OfType<GraphSurface>().First();
            Pump(() => surface.LastDrawnNodes == 2, 10);
            Eq(2, surface.LastDrawnNodes, "both notes in the graph");
            w.Notes.CloseGraph();
            var tnote = w.Notes.Entries.Single(e => e.Kind == ".tnote");
            Ln1Open(w, tnote);
            Pump(() => w.Notes.Detail is { Loading: false }, 10);
            True(w.Notes.Detail!.Backlinks.Select(b => b.Title).SequenceEqual(["想法"]), "the .tnote's backlink is the .md");
            True(w.Notes.Detail.OutLinks.Select(b => b.Target?.Kind).SequenceEqual([".md"]), "the .tnote links to the .md");
            w.Notes.CloseDetail();
            // the folder watcher: a new file shows without 重新整理
            True(w.Notes.Watcher is { WatchedRoots: 1 }, "the notes folder is watched");
            Ln1Md(w.Root, "新的.md", "剛寫的 [[想法]]");
            Pump(() => w.Notes.Entries.Count == 3, 15);
            True(w.Notes.Entries.Any(e => e.Title == "新的" && e.IsMarkdownNote), "a new .md shows by itself");
            // a change that adds no note (an empty folder renamed) rescans but keeps the card list as it is, so an
            // open card menu stays open
            Directory.CreateDirectory(Path.Combine(w.Root, "空資料夾"));
            var quiet = Stopwatch.StartNew();
            Pump(() => quiet.Elapsed.TotalSeconds > 2, 10);          // past the watcher's quiet time
            Pump(() => !w.Notes.IsLoading, 10);
            var row = w.Notes.Rows[0];
            var first = w.Notes.ListItems[0];
            int scans = w.Notes.WatchRescans;
            Directory.Move(Path.Combine(w.Root, "空資料夾"), Path.Combine(w.Root, "空資料夾2"));
            Pump(() => w.Notes.WatchRescans > scans && !w.Notes.IsLoading, 15);
            True(w.Notes.WatchRescans > scans, "the renamed folder started a rescan");
            True(ReferenceEquals(row, w.Notes.Rows[0]) && ReferenceEquals(first, w.Notes.ListItems[0]), "nothing new: the card list is not rebuilt");
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T881 (M9 A): the .md detail page is read only: the body without its frontmatter, the frontmatter as a
    /// list, the tags, the backlinks, and 找未連結提及 finds a note that names this one without a link.</summary>
    private static void T881MdDetail()
    {
        var w = OpenLn1("t881", root =>
        {
            Ln1Md(root, "主題.md", "---\naliases: [別名]\nstatus: 草稿\n---\n# 主題\n正文第一段 #標籤");
            Ln1Md(root, "提到.md", "這裡提到主題，但沒有連結。");
            SaveNote(root, "連到", "看 [[別名]]");
        }, 3);
        try
        {
            Ln1Open(w, w.Notes.Entries.Single(e => e.Title == "主題"));
            Pump(() => w.Notes.Detail is { Loading: false, HasMdBody: true }, 10);
            var d = w.Notes.Detail!;
            True(d.IsMarkdown && d.ReadOnlyNote.Contains("Markdown", StringComparison.Ordinal), "read only: " + d.ReadOnlyNote);
            Eq("# 主題\n正文第一段 #標籤", d.MdBody, "body without frontmatter");
            True(d.MdProperties.SequenceEqual(["aliases：別名", "status：草稿"]), "properties: " + string.Join(" / ", d.MdProperties));
            Eq("標籤：#標籤", d.MdTagsText, "tags");
            True(d.Backlinks.Select(b => b.Title).SequenceEqual(["連到"]), "a .tnote links by the alias");
            // LN2 (user OK 2026-12-28): the text is laid out by the reading view instead of LN1's plain text box
            Pump(() => w.Main.GetVisualDescendants().OfType<MdReadingView>().Any(v => v.Name == "MdReadingView" && v.IsEffectivelyVisible && v.Builds > 0), 5);
            var reading = w.Main.GetVisualDescendants().OfType<MdReadingView>().First(v => v.Name == "MdReadingView");
            string shown = reading.ShownText();
            True(shown.Contains("主題", StringComparison.Ordinal) && shown.Contains("正文第一段", StringComparison.Ordinal), "the reading view shows the heading and text: " + shown);
            var find = w.Main.GetVisualDescendants().OfType<Button>().First(b => b.Name == "FindMentionsButton");
            True(find.IsEffectivelyVisible, "找未連結提及 is there");
            find.Command!.Execute(find.CommandParameter);
            Pump(() => d.MentionsSearched && !d.IsFindingMentions, 10);
            True(d.Mentions.Select(m => m.Title).SequenceEqual(["提到"]), "the mention: " + string.Join(",", d.Mentions.Select(m => m.Title)));
            Eq("未連結提及（1）", d.MentionsHeading, "heading");
            True(File.ReadAllText(Path.Combine(w.Root, "主題.md")).StartsWith("---\naliases", StringComparison.Ordinal), "opening wrote nothing");
            Eq(0, Directory.GetFiles(w.Root, "*.bak").Length, "no backups made by reading");
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T882 (M8 A, CLAUDE.md rule 6): 1,000 .md notes load, show, open and graph with no UI-thread pause of
    /// 1.5 s or more.</summary>
    private static void T882ThousandMd()
    {
        double old = _maxUiSlice;
        _maxUiSlice = 0;
        var sw = Stopwatch.StartNew();
        var w = OpenLn1("t882", root =>
        {
            for (int i = 0; i < 1000; i++)
                Ln1Md(root, $"n{i:000}.md", $"---\ntags: [t{i % 7}]\n---\n# 第 {i} 篇\n連到 [[n{(i + 1) % 1000:000}]] 和 [[n{(i + 7) % 1000:000}|別名]]\n" + new string('字', 200));
        }, 1000);
        try
        {
            double loaded = sw.Elapsed.TotalSeconds;
            True(w.Notes.Entries.All(e => e.IsMarkdownNote), "all 1,000 are Markdown notes");
            Ln1Open(w, w.Notes.Entries.First(e => e.Title == "n500"));
            Pump(() => w.Notes.Detail is { Loading: false, HasMdBody: true }, 20);
            Eq(2, w.Notes.Detail!.Backlinks.Count, "two backlinks");
            w.Notes.CloseDetail();
            w.Notes.OpenGraphCommand.Execute(null);
            Pump(() => w.Notes.Graph is { IsBusy: false, Scene.Final: true }, 60);
            Pump(() => true);
            double slice = _maxUiSlice;
            Measurements["t882_1000_md_loaded_s"] = Math.Round(loaded, 3);
            Measurements["t882_max_ui_slice_s"] = Math.Round(slice, 3);
            True(slice < 1.5, $"longest UI slice {slice:0.000} s (< 1.5 s)");
            _maxUiSlice = Math.Max(old, slice);
        }
        finally { w.Window.Close(); _maxUiSlice = Math.Max(old, _maxUiSlice); }
    }
}
