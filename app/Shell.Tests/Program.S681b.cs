using System.Security.Cryptography;
using Avalonia.Controls;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Workspace;
using Avalonia.VisualTree;
using LeafStem.UI.Workbench;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    // ------------------------------------------------------------------ T727 search, page text, contents (P2-P4 A)

    /// <summary>T727: 搜尋 through every page (case and spaces ignored), the places listed and the first framed where its words are;
    /// pressed again while it looks: it stops (取消); 這頁的文字 follows the page and says when a page has none; 目錄 shown with the PDF's
    /// bookmarks, one clicked: its page. A PDF without bookmarks has no 目錄.</summary>
    private static void T727PdfFind()
    {
        var engine = S681Engine("T727");
        string root = NewDir("s681-find");
        var pages = Enumerable.Range(1, 12).Select(n => n switch
        {
            4 => S681A4("Page 4", "", "", "", "", "", "", "", "Alpha needle here"),
            8 => S681A4("Page 8 needle", "and another Needle"),
            12 => S681A4(),
            _ => S681A4("Page " + n, "plain words"),
        }).ToList();
        File.WriteAllBytes(Path.Combine(root, "book.pdf"), S681Pdf(pages, [("Chapter One", 0, 1), ("A section", 3, 2), ("Chapter Two", 7, 1)]));
        File.WriteAllBytes(Path.Combine(root, "plain.pdf"), S681Pdf([S681A4("One page")]));
        var b = S662Open(root, pdf: engine);
        try
        {
            var p = S681Pdf(b, "book.pdf");
            S681Drawn(p, 0);
            Pump(() => p.Outlining.IsCompleted, 30);
            True(p.OutlineShown, "目錄: it has bookmarks (P4 A)");
            Eq("Chapter One|A section|Chapter Two", string.Join("|", p.Marks.Select(m => m.Title)), "the bookmarks");
            Eq("1,2,1", string.Join(",", p.Marks.Select(m => m.Level)), "their levels");
            Eq("0,3,7", string.Join(",", p.Marks.Select(m => m.Page)), "their pages (0-based)");
            Click(S680Find<LeafButton>(p, PdfView.OutlineTabName));
            Eq(p.OutlineList, p.SideShown, "目錄 shown");
            p.OutlineList.SelectedIndex = 2;
            Pump(() => p.Pages.Current == 7, 10);

            var box = S680Find<TextBox>(p, PdfView.FindBoxName);
            box.Text = "needle";
            Click(S680Find<LeafButton>(p, PdfView.FindName));
            Pump(() => p.Finding.IsCompleted, 30);
            Pump(() => true);
            Eq("3:0,7:0,7:1", string.Join(",", p.Hits.Select(h => h.Page + ":" + h.Nth)), "every place, case ignored (P2 A)");
            Eq("找到 3 個。", p.Said, "how many");
            Eq(p.ResultList, p.SideShown, "搜尋結果 shown");
            True(p.Hits[0].Around.Contains("Alpha needle here", StringComparison.Ordinal), "with the words around it: " + p.Hits[0].Around);
            Pump(() => p.Pages.Current == 3 && p.Pages.Marks > 0, 30);
            var mark = p.Pages.MarkControls[0];
            double top = Canvas.GetTop(mark) - p.Pages.TopOf(3), height = p.Facts!.Sizes[3].Height * p.Pages.Zoom;
            double left = Canvas.GetLeft(mark), width = p.Facts.Sizes[3].Width * p.Pages.Zoom;
            // "Alpha needle here" is the 9th line: its top about 80 + 8 * 24 = 272 pt from the page's top, from 60 pt + "Alpha " on the left
            True(top / height > 0.27 && top / height < 0.36, "framed on its line: " + top / height);
            True(mark.Bounds.Width < width / 4 && Canvas.GetLeft(mark) > 0, "framed on the word, not the line: " + mark.Bounds.Width + " of " + width + " at " + left);

            box.Text = "  NEEDLE   HERE ";
            Click(S680Find<LeafButton>(p, PdfView.FindName));
            Pump(() => p.Finding.IsCompleted, 30);
            Eq("3:0", string.Join(",", p.Hits.Select(h => h.Page + ":" + h.Nth)), "spaces ignored");
            box.Text = "nowhere";
            Click(S680Find<LeafButton>(p, PdfView.FindName));
            Pump(() => p.Finding.IsCompleted, 30);
            Eq("找不到。", p.Said, "none");
            box.Text = "page";
            var find = S680Find<LeafButton>(p, PdfView.FindName);
            Click(find);
            Click(find);
            Pump(() => p.Finding.IsCompleted, 30);
            Eq("已取消搜尋。", p.Said, "pressed again: it stops");
            True(p.Hits.Count < 11, "stopped early: " + p.Hits.Count);

            p.Pages.GoTo(3);
            Click(S680Find<LeafButton>(p, PdfView.TextName));
            try { Pump(() => p.TextShown && p.Texting.IsCompleted && p.PageText.Contains("Alpha needle here", StringComparison.Ordinal), 30); }
            catch (TimeoutException) { throw new InvalidOperationException("text: page " + p.Pages.Current + " shown " + p.TextShown + " done " + p.Texting.IsCompleted + " [" + p.PageText + "]"); }
            p.Pages.GoTo(7);
            try { Pump(() => p.PageText.Contains("and another Needle", StringComparison.Ordinal), 30); }
            catch (TimeoutException) { throw new InvalidOperationException("text 8: page " + p.Pages.Current + " [" + p.PageText + "]"); }
            p.Pages.GoTo(11);
            Pump(() => p.PageText == S680T("workbench.pdf.notext"), 30);
            Click(S680Find<LeafButton>(p, PdfView.TextName));
            True(!p.TextShown, "這頁的文字 closed");

            var plain = S681Pdf(b, "plain.pdf");
            Pump(() => plain.Outlining.IsCompleted, 30);
            True(!plain.OutlineShown && plain.Hits.Count == 0 && plain.SideShown == plain.ThumbList, "another PDF: no 目錄, nothing found yet");
        }
        finally { S662Close(b); }
    }

    // ------------------------------------------------------------------ T728 what is not shown (V2 A, P5 A)

    /// <summary>T728: a PDF the engine cannot read, one with a password (P5 A: nothing asked), one over 1 GB, and any PDF with no engine:
    /// its bytes, with the reason. A file that does not start as a PDF is the same. Nothing is written to them.</summary>
    private static void T728PdfFallback()
    {
        var engine = S681Engine("T728");
        string root = NewDir("s681-fallback");
        string bad = Path.Combine(root, "bad.pdf"), locked = Path.Combine(root, "locked.pdf"), big = Path.Combine(root, "big.pdf"), good = Path.Combine(root, "good.pdf");
        File.WriteAllText(bad, "%PDF-1.4\nthis is not really a PDF\n%%EOF\n");
        File.WriteAllBytes(locked, S681Pdf([S681A4("Secret")], locked: true));
        File.WriteAllBytes(good, S681Pdf([S681A4("Fine")]));
        S680Sparse(big, (1L << 30) + 1, (0, "%PDF-1.4\n"u8.ToArray()));
        var hashes = new[] { bad, locked, good }.ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));
        var b = S662Open(root, pdf: engine);
        try
        {
            var v = S680Open(b, "bad.pdf");
            S680Fell(v, bad, "a broken PDF", "workbench.pdf.failed", "?");
            True(v.Hex.Text.StartsWith("00000000  25 50 44 46", StringComparison.Ordinal), "its bytes");
            v = S680Open(b, "locked.pdf");
            S680Fell(v, locked, "a password (P5 A)", "workbench.pdf.password");
            v = S680Open(b, "big.pdf");
            S680Fell(v, big, "over 1 GB", "workbench.view.toolarge", "1 GB");
            var shown = S681Pdf(b, "good.pdf");
            v = S680Open(b, "locked.pdf");
            S680Fell(v, locked, "back to it: the reason again", "workbench.pdf.password");
            True(shown.Path is null, "the PDF before let go");
            foreach (var (f, h) in hashes) Eq(h, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))), "only read: " + Path.GetFileName(f));
        }
        finally { S662Close(b); }
        var none = S662Open(root, pdf: () => null);
        try
        {
            var v = S680Open(none, "good.pdf");
            S680Fell(v, good, "no engine", "workbench.pdf.noengine");
        }
        finally { S662Close(none); }
    }

    // ------------------------------------------------------------------ T729 sound and video (M1 A, M2 A)

    private sealed class S681Player : DuplexScanPDF.Shell.UI.IFilePlayer
    {
        public static readonly List<S681Player> Made = [];
        public S681Player(string path) { Path = path; Made.Add(this); }
        public string Path { get; }
        public bool Gone { get; private set; }
        public Control View { get; } = new Border { Name = "S681Player" };
        public event Action<string>? Problem;
        public void Fail() => Problem?.Invoke("workbench.media.failed");
        public void Dispose() => Gone = true;
    }

    /// <summary>T729: the sound and video kinds go to the player; mkv, avi, flac, mov and wmv are said not playable here (with
    /// 用系統程式開啟 above); without a player (no WebView2): said so; a file it cannot play: said so; another file, or the tab closed:
    /// the player goes (it stops). Played in a real window: the suite's 「media player」 item (tools/smoke_media.py).</summary>
    private static void T729Media()
    {
        foreach (var e in new[] { ".mp4", ".webm", ".mp3", ".wav", ".m4a", ".ogg", ".mkv", ".avi", ".flac", ".mov", ".wmv" })
            Eq(ViewerKind.Media, FileViewers.KindOf("a" + e.ToUpperInvariant()), e + " is sound or video");
        Eq("mp4,webm,mp3,wav,m4a,ogg", string.Join(",", new[] { "a.mp4", "a.webm", "a.mp3", "a.wav", "a.m4a", "a.ogg", "a.mkv", "a.avi", "a.flac", "a.mov", "a.wmv" }
            .Where(FileViewers.Playable).Select(f => f[2..])), "what the web view plays (M1 A)");
        string root = NewDir("s681-media");
        foreach (var name in new[] { "tone.wav", "clip.mp4", "film.mkv", "song.flac" }) File.WriteAllBytes(Path.Combine(root, name), [1, 2, 3, 4]);
        var was = DuplexScanPDF.Shell.UI.FilePlayers.Factory;
        DuplexScanPDF.Shell.UI.FilePlayers.Factory = null;
        S681Player.Made.Clear();
        var b = S662Open(root);
        try
        {
            var v = S680Open(b, "tone.wav");
            Eq(ViewerKind.Media, v.Kind, "the player's");
            Eq(S680T("workbench.media.noview"), v.Media.Said, "no WebView2: said so");
            True(!v.FellBack(b.Path("tone.wav")), "not its bytes");
            v = S680Open(b, "film.mkv");
            Eq(S680T("workbench.media.unsupported"), v.Media.Said, "mkv: not here");
            True(b.W.Services.OpensSafely(b.Path("film.mkv")) && b.W.Services.OpensSafely(b.Path("clip.mp4")), "用系統程式開啟 opens the file itself, not its folder");
            v = S680Open(b, "song.flac");
            Eq(S680T("workbench.media.unsupported"), v.Media.Said, "flac: not here");

            DuplexScanPDF.Shell.UI.FilePlayers.Factory = path => new S681Player(path);
            v = S680Open(b, "clip.mp4");
            var first = S681Player.Made.Single();
            Eq(b.Path("clip.mp4"), first.Path, "the player gets the file");
            True(v.Media.Said.Length == 0 && v.Media.Player is not null && first.View.GetVisualParent() is not null, "shown, nothing said");
            first.Fail();
            Eq(S680T("workbench.media.failed"), v.Media.Said, "cannot play it: said so");
            v = S680Open(b, "tone.wav");
            True(first.Gone, "another file: the first stops");
            var second = S681Player.Made[1];
            S680Open(b, "film.mkv");
            True(second.Gone, "a kind it does not play: the one before stops");
            Eq(2, S681Player.Made.Count, "and no player for it: " + string.Join(",", S681Player.Made.Select(m => System.IO.Path.GetFileName(m.Path) + m.Gone)));
            S680Open(b, "tone.wav");
            var third = S681Player.Made[2];
            S662CloseTabs(b);
            True(third.Gone, "the tab closed: it stops");
        }
        finally
        {
            DuplexScanPDF.Shell.UI.FilePlayers.Factory = was;
            S662Close(b);
        }
    }
}
