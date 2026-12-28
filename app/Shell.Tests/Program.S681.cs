using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.UI.Workbench;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.81 (spec _handoff/S6_81_PDF_MEDIA_SPEC_zh_TW.md, P1-P5, M1-M2 A): PDF and sound or video files in the 工作台. The PDFs
/// are made here (plain PDF 1.4, Helvetica text) and read by the real engine of this checkout (engine/bin); the player is the WebView2
/// one in a real window (tools/smoke_media.py), here only what is said and the player's coming and going.</summary>
internal static partial class Program
{
    /// <summary>One page of a test PDF: its size in points, its /Rotate, its lines of ASCII text (from the top).</summary>
    private sealed record S681Page(double Width, double Height, int Rotate, params string[] Lines);

    /// <summary>A PDF 1.4 with the pages, and bookmarks (title, 0-based page, level 1 or 2 under the one before). Locked: an /Encrypt
    /// entry no empty password opens (the engine must say it needs one).</summary>
    private static byte[] S681Pdf(IReadOnlyList<S681Page> pages, IReadOnlyList<(string Title, int Page, int Level)>? marks = null, bool locked = false)
    {
        marks ??= [];
        var objects = new List<string>();
        int Add(string body) { objects.Add(body); return objects.Count; }
        static string Esc(string s) => s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
        string N(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);
        int catalog = Add(""), tree = Add(""), font = Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var kids = new List<int>();
        foreach (var p in pages)
        {
            var text = new StringBuilder();
            if (p.Lines.Length > 0)
            {
                text.Append("BT /F1 20 Tf 24 TL 60 ").Append(N(p.Height - 80)).Append(" Td");
                foreach (var line in p.Lines) text.Append(" (").Append(Esc(line)).Append(") Tj T*");
                text.Append(" ET");
            }
            int content = Add("<< /Length " + Encoding.ASCII.GetByteCount(text.ToString()) + " >>\nstream\n" + text + "\nendstream");
            kids.Add(Add("<< /Type /Page /Parent " + tree + " 0 R /MediaBox [0 0 " + N(p.Width) + " " + N(p.Height) + "] /Rotate " + p.Rotate
                + " /Resources << /Font << /F1 " + font + " 0 R >> >> /Contents " + content + " 0 R >>"));
        }
        objects[tree - 1] = "<< /Type /Pages /Kids [" + string.Join(" ", kids.Select(k => k + " 0 R")) + "] /Count " + kids.Count + " >>";
        string outlines = "";
        if (marks.Count > 0)
        {
            int root = Add("");
            var top = new List<int>();
            var items = new List<(int Id, int Parent, int Level, string Title, int Page)>();
            foreach (var m in marks) items.Add((Add(""), 0, m.Level, m.Title, m.Page));
            for (int i = 0; i < items.Count; i++)
            {
                int parent = root;
                if (items[i].Level > 1) for (int j = i - 1; j >= 0; j--) if (items[j].Level == items[i].Level - 1) { parent = items[j].Id; break; }
                items[i] = items[i] with { Parent = parent };
            }
            foreach (var it in items)
            {
                var sibs = items.Where(o => o.Parent == it.Parent).ToList();
                var kidsOf = items.Where(o => o.Parent == it.Id).ToList();
                int at = sibs.FindIndex(o => o.Id == it.Id);
                objects[it.Id - 1] = "<< /Title (" + Esc(it.Title) + ") /Parent " + it.Parent + " 0 R /Dest [" + kids[it.Page] + " 0 R /XYZ 0 " + N(pages[it.Page].Height) + " 0]"
                    + (at > 0 ? " /Prev " + sibs[at - 1].Id + " 0 R" : "") + (at < sibs.Count - 1 ? " /Next " + sibs[at + 1].Id + " 0 R" : "")
                    + (kidsOf.Count > 0 ? " /First " + kidsOf[0].Id + " 0 R /Last " + kidsOf[^1].Id + " 0 R /Count " + kidsOf.Count : "") + " >>";
            }
            var first = items.Where(o => o.Parent == root).ToList();
            objects[root - 1] = "<< /Type /Outlines /First " + first[0].Id + " 0 R /Last " + first[^1].Id + " 0 R /Count " + items.Count + " >>";
            outlines = " /Outlines " + root + " 0 R /PageMode /UseOutlines";
        }
        objects[catalog - 1] = "<< /Type /Catalog /Pages " + tree + " 0 R" + outlines + " >>";
        string id = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(string.Join("", objects))))[..32];
        int encrypt = locked
            ? Add("<< /Filter /Standard /V 1 /R 2 /Length 40 /P -4 /O <" + new string('A', 64) + "> /U <" + new string('B', 64) + "> >>")
            : 0;
        var pdf = new StringBuilder("%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n");
        var offsets = new List<int>();
        var latin = Encoding.Latin1;
        foreach (var (body, i) in objects.Select((b, i) => (b, i)))
        {
            offsets.Add(latin.GetByteCount(pdf.ToString()));
            pdf.Append(i + 1).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        }
        int xref = latin.GetByteCount(pdf.ToString());
        pdf.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (int o in offsets) pdf.Append(o.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        pdf.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root ").Append(catalog).Append(" 0 R /ID [<").Append(id).Append("> <").Append(id).Append(">]")
            .Append(encrypt > 0 ? " /Encrypt " + encrypt + " 0 R" : "").Append(" >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return latin.GetBytes(pdf.ToString());
    }

    private static S681Page S681A4(params string[] lines) => new(595, 842, 0, lines);

    /// <summary>The engine of this checkout; not here (engine/bin): the test fails (a PDF test without the engine shows nothing).</summary>
    private static Func<IPdfEngine?> S681Engine(string test)
    {
        string worker = Path.Combine(_repo, "engine", "bin", EngineLock.WorkerExe);
        if (!File.Exists(worker)) throw new InvalidOperationException(test + ": no engine/bin in " + _repo);
        return () => new DspEngineWorker(worker, Path.Combine(_repo, "engine", "engine.lock.json"), NewDir("s681-engine")) { TrustUnchanged = true };
    }

    private static PdfView S681Pdf(S662Bench b, string name)
    {
        var v = S680Open(b, name);
        Eq(ViewerKind.Pdf, v.Kind, name + ": the PDF viewer (" + v.Note + ")");
        True(v.Body == v.Pdf && v.Pdf.Facts is not null, name + ": its pages shown");
        return v.Pdf;
    }

    private static void S681Drawn(PdfView p, params int[] pages)
    {
        try { Pump(() => pages.All(n => p.Pages.Drawn.Contains(n)) && p.Pages.Drawing.IsCompleted, 30); }
        catch (TimeoutException) { throw new InvalidOperationException("not drawn: " + string.Join(",", pages) + " / drawn " + string.Join(",", p.Pages.Drawn) + " failed " + string.Join(",", p.Pages.Failed)); }
    }

    // ------------------------------------------------------------------ T726 pages (V2 A, P1 A)

    /// <summary>T726: a 40-page PDF through the real engine: its pages and sizes (a page turned by /Rotate and a landscape one shown as
    /// they are), only the pages in view drawn (at most PdfPages.Kept kept), the page number to type (a wrong one is said), 適合寬度,
    /// 適合整頁, 放大, 縮小, 縮圖 drawn and followed, and it only reads the file.</summary>
    private static void T726PdfPages()
    {
        var engine = S681Engine("T726");
        string root = NewDir("s681-pages");
        var pages = Enumerable.Range(1, 40).Select(n => n switch
        {
            3 => new S681Page(595, 842, 90, "Page 3 turned"),
            5 => new S681Page(842, 595, 0, "Page 5 landscape"),
            _ => S681A4("Page " + n, "Some words on page " + n),
        }).ToList();
        string path = Path.Combine(root, "doc.pdf");
        File.WriteAllBytes(path, S681Pdf(pages));
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        var b = S662Open(root, pdf: engine);
        try
        {
            var p = S681Pdf(b, "doc.pdf");
            Eq(40, p.Facts!.Pages, "40 pages");
            Eq(new PdfSize(595, 842), p.Facts.Sizes[0], "A4");
            Eq(new PdfSize(842, 595), p.Facts.Sizes[2], "a page turned by /Rotate 90: as shown");
            Eq(new PdfSize(842, 595), p.Facts.Sizes[4], "landscape");
            Eq("／ 40 頁", S680Find<TextBlock>(p, PdfView.OfName).Text, "how many");
            S681Drawn(p, 0);
            True(!p.Pages.Drawn.Contains(30) && p.Pages.Drawn.Count <= PdfPages.Kept, "only those in view: " + string.Join(",", p.Pages.Drawn));
            True(p.Pages.TopOf(4) > p.Pages.TopOf(3) && p.Pages.TopOf(39) > p.Pages.TopOf(20), "one after another (P1 A)");

            var box = S680Find<TextBox>(p, PdfView.PageBoxName);
            Eq("1", box.Text, "page 1");
            box.Text = "26";
            S621Key(box, Avalonia.Input.Key.Enter);
            try { Pump(() => p.Pages.Current == 25, 10); }
            catch (TimeoutException) { throw new InvalidOperationException("page " + p.Pages.Current + " offset " + p.Pages.Offset + " extent " + p.Pages.Extent + " viewport " + p.Pages.Viewport + " top25 " + p.Pages.TopOf(25) + " box " + box.Text + " said " + p.Said + " root " + (TopLevel.GetTopLevel(p.Pages) is null) + " pb " + p.Bounds + " vb " + b.Page.Viewer.Bounds + " visible " + p.IsVisible + p.Pages.IsVisible + " parent " + p.Parent?.GetType().Name); }
            S681Drawn(p, 25);
            True(p.Pages.Drawn.Count <= PdfPages.Kept, "at most Kept kept: " + string.Join(",", p.Pages.Drawn));
            Eq("26", box.Text, "the box follows");
            box.Text = "99";
            S621Key(box, Avalonia.Input.Key.Enter);
            True(p.Said.StartsWith("沒有這一頁", StringComparison.Ordinal) && box.Text == "26" && p.Pages.Current == 25, "a wrong page is said: " + p.Said);

            Click(S680Find<LeafButton>(p, PdfView.FitWidthName));
            double width = p.Pages.Zoom;
            True(width > 0.2 && width < 8, "適合寬度: " + width);
            b.Window.Width += 300;          // manual check 12-23: the width is fitted again as the view grows
            Pump(() => p.Pages.Zoom > width + 0.05, 10);
            b.Window.Width -= 300;
            Pump(() => Math.Abs(p.Pages.Zoom - width) < 0.01, 10);
            Click(S680Find<LeafButton>(p, PdfView.InName));
            True(Math.Abs(p.Pages.Zoom - width * 1.25) < 0.001 && p.Pages.Current == 25, "放大 keeps the page");
            Eq(Math.Round(width * 125).ToString(CultureInfo.InvariantCulture) + "%", S680Find<TextBlock>(p, PdfView.ZoomName).Text, "how much");
            Click(S680Find<LeafButton>(p, PdfView.OutName));
            Click(S680Find<LeafButton>(p, PdfView.OutName));
            True(p.Pages.Zoom < width, "縮小");
            Click(S680Find<LeafButton>(p, PdfView.FitPageName));
            True(p.Pages.Zoom < width && p.Pages.Current == 25, "適合整頁: smaller than the width");
            S681Drawn(p, 25);

            Pump(() => p.Thumbs.Count > 0, 30);
            Eq(25, p.ThumbList.SelectedItem, "縮圖 follow the page");
            p.ThumbList.SelectedItem = 2;
            Pump(() => p.Pages.Current == 2, 10);
            S681Drawn(p, 2);
            Eq("3", box.Text, "a thumbnail clicked: that page");
            for (int n = 8; n < 40; n += 4)
            {
                p.Pages.GoTo(n);
                S681Drawn(p, n);
            }
            True(p.Pages.Drawn.Count <= PdfPages.Kept && !p.Pages.Drawn.Contains(0) && !p.Pages.Drawn.Contains(2), "far pages let go: " + string.Join(",", p.Pages.Drawn));
            True(p.Pages.Failed.Count == 0, "no page failed");
            Eq(hash, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), "the file is as it was");

            File.WriteAllText(Path.Combine(root, "a.txt"), "x");
            S661Do(b.W, b.W.OpenFile(Path.Combine(root, "a.txt")));
            Pump(() => b.W.Active?.FileName == "a.txt", 10);
            var tabs = Named<ListBox>(b.Page, WorkbenchPage.Names.Tabs);
            var pdfTab = tabs.Items.OfType<ListBoxItem>().First(i => (i.Tag as DocumentTab)?.FileName == "doc.pdf");
            MouseClick(b.Window, pdfTab);          // manual check 12-23: a tab clicked with the mouse crashed Leaf (the list was rebuilt while it was choosing)
            Pump(() => b.W.Active?.FileName == "doc.pdf", 10);
            Eq(2, tabs.Items.Count, "both tabs still there");
            S662CloseTabs(b);
            True(p.Path is null && p.Pages.Drawn.Count == 0, "closed: nothing kept");
        }
        finally { S662Close(b); }
    }

    private static void S662CloseTabs(S662Bench b)
    {
        foreach (var tab in b.W.Tabs.ToList()) S661Do(b.W, b.W.Close(tab));
        Pump(() => true);
    }
}
