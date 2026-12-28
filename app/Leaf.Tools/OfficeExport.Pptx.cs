using System.Text.Json.Nodes;
using System.Xml.Linq;
using Leaf.Blocks;
using Leaf.Contracts;

namespace Leaf.Tools;

/// <summary>S6.47 (P3 A): PowerPoint (16:9) without any package: a title slide, then a slide for every level 1 or 2 heading with the blocks
/// under it as lines (lists as bullets, code in Consolas); a slide that would hold more than <see cref="MaxLines"/> lines goes on in a
/// second slide ("（續）"); a table is a table of its own, <see cref="MaxTableRows"/> rows a slide with the head row again.</summary>
public static partial class OfficeExport
{
    private static readonly XNamespace P = OpenXml("presentationml/2006/main");

    /// <summary>Lines on one slide (a long line counts as more than one: <see cref="LineChars"/> characters a line).</summary>
    public const int MaxLines = 12;
    public const int MaxTableRows = 12, MaxTableColumns = 10, MaxSlides = 500;
    private const int LineChars = 56;
    private const long SlideWidth = 12192000, SlideHeight = 6858000;

    private sealed record SlideLine(string Text, int Level, bool Bullet, bool Bold, bool Code, bool Italic);

    private sealed class Slide(string title)
    {
        public string Title { get; } = title;
        public List<SlideLine> Lines { get; } = [];
        public List<string[]>? Table { get; init; }
        public int Used => Lines.Sum(l => Math.Max(1, (l.Text.Length + LineChars - 1) / LineChars));
    }

    public static Result<OfficeExportOutput> Pptx(BlockDocument document, string title)
    {
        if (document is null) return Result<OfficeExportOutput>.Fail(LeafErrors.FieldMissing, "document");
        title = Clean(string.IsNullOrWhiteSpace(title) ? "Leaf Chat" : title.Trim());
        var slides = new List<Slide>();
        var notes = new Dictionary<string, int>(StringComparer.Ordinal);
        Slide? current = null;
        string section = title;
        Slide Current()
        {
            if (current is null) slides.Add(current = new Slide(section));
            return current;
        }
        void Line(SlideLine line)
        {
            var slide = Current();
            if (slide.Lines.Count > 0 && slide.Used + Math.Max(1, (line.Text.Length + LineChars - 1) / LineChars) > MaxLines)
                slides.Add(current = slide = new Slide(section + "（續）"));
            slide.Lines.Add(line);
        }

        foreach (var block in document.Blocks.Where(Readable))
        {
            if (block.IsUnknown) { Line(new SlideLine("〔無法顯示的區塊〕", 0, false, false, false, false)); continue; }
            var d = block.Data;
            switch (block.Kind)
            {
                case "heading" when Index(d["level"]) <= 2:
                    section = Text(d, "text");
                    slides.Add(current = new Slide(section));
                    break;
                case "heading":
                    Line(new SlideLine(Text(d, "text"), 0, false, true, false, false));
                    break;
                case "paragraph":
                    foreach (string l in Text(d, "text").Split('\n').Where(l => l.Trim().Length > 0)) Line(new SlideLine(l.Trim(), 0, false, false, false, false));
                    break;
                case "quote":
                    foreach (string l in Text(d, "text").Split('\n').Where(l => l.Trim().Length > 0)) Line(new SlideLine(l.Trim(), 0, false, false, false, true));
                    break;
                case "list":
                    bool ordered = d["ordered"]?.GetValue<bool>() == true;
                    int n = 0;
                    foreach (var item in d["items"]!.AsArray())
                    {
                        string s = item!.GetValue<string>();
                        int level = Math.Min(4, (s.Length - s.TrimStart(' ').Length) / 2);
                        s = s.TrimStart(' ');
                        if (level > 0 && s.StartsWith("• ", StringComparison.Ordinal)) s = s[2..];
                        if (level == 0 && ordered) s = Number(++n) + ". " + s;
                        Line(new SlideLine(s, level, !(level == 0 && ordered), false, false, false));
                    }
                    break;
                case "code":
                    foreach (string l in Text(d, "text").Split('\n')) Line(new SlideLine(l.Length == 0 ? " " : l, 0, false, false, true, false));
                    break;
                case "formula":
                    Line(new SlideLine(Text(d, "latex"), 0, false, false, true, false));
                    break;
                case "table":
                    var rows = TableRows(d).ToList();
                    if (rows[0].Length > MaxTableColumns) notes["table_columns"] = notes.GetValueOrDefault("table_columns") + 1;
                    var head = rows[0].Take(MaxTableColumns).ToArray();
                    var body = rows.Skip(1).Select(r => r.Take(MaxTableColumns).ToArray()).ToList();
                    for (int at = 0; at == 0 || at < body.Count; at += MaxTableRows)
                        slides.Add(new Slide(at == 0 ? section : section + "（續）") { Table = [head, .. body.Skip(at).Take(MaxTableRows)] });
                    current = null;
                    break;
                case "image" or "svg":
                    Line(new SlideLine("〔圖片〕" + Text(d, "alt"), 0, false, false, false, true));
                    break;
                default:
                    Line(new SlideLine("〔" + block.Kind + "〕", 0, false, false, false, true));
                    notes["block_as_text"] = notes.GetValueOrDefault("block_as_text") + 1;
                    break;
            }
        }
        // a heading straight before a table (its slide carries the heading) or the deck's own title first: no empty slide (agy647 #1)
        slides = slides.Where((sl, k) => sl.Lines.Count > 0 || sl.Table is not null
            || !(k + 1 < slides.Count && slides[k + 1].Table is not null && slides[k + 1].Title == sl.Title) && !(k == 0 && sl.Title == title)).ToList();
        if (slides.Count + 1 > MaxSlides)
        {
            notes["slides_cut"] = slides.Count + 1 - MaxSlides;
            slides = slides.Take(MaxSlides - 1).ToList();
        }

        var package = new OfficePackage("ppt/presentation.xml", "presentationml.presentation.main");
        var links = Relationships();
        string masterLink = Link(links, "slideMaster", "slideMasters/slideMaster1.xml");
        Link(links, "theme", "theme/theme1.xml");
        var ids = new XElement(P + "sldIdLst");
        var all = new List<(XElement Xml, int Number)>();
        all.Add((TitleSlide(title), 1));
        for (int k = 0; k < slides.Count; k++) all.Add((ContentSlide(slides[k]), k + 2));
        foreach (var (xml, number) in all)
        {
            string path = "slides/slide" + Number(number) + ".xml";
            ids.Add(new XElement(P + "sldId", new XAttribute("id", 255 + number), new XAttribute(R + "id", Link(links, "slide", path))));
            package.Xml("ppt/" + path, xml, "presentationml.slide");
            var rel = Relationships();
            Link(rel, "slideLayout", "../slideLayouts/slideLayout1.xml");
            package.Xml("ppt/slides/_rels/slide" + Number(number) + ".xml.rels", rel);
        }
        package.Xml("ppt/presentation.xml", new XElement(P + "presentation", new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName), new XAttribute(XNamespace.Xmlns + "p", P.NamespaceName),
            new XElement(P + "sldMasterIdLst", new XElement(P + "sldMasterId", new XAttribute("id", 2147483648L), new XAttribute(R + "id", masterLink))),
            ids,
            new XElement(P + "sldSz", new XAttribute("cx", SlideWidth), new XAttribute("cy", SlideHeight)),
            new XElement(P + "notesSz", new XAttribute("cx", 6858000), new XAttribute("cy", 9144000))));
        package.Xml("ppt/_rels/presentation.xml.rels", links);

        var masterRels = Relationships();
        string layoutLink = Link(masterRels, "slideLayout", "../slideLayouts/slideLayout1.xml");
        Link(masterRels, "theme", "../theme/theme1.xml");
        package.Xml("ppt/slideMasters/slideMaster1.xml", new XElement(P + "sldMaster", Namespaces(),
            new XElement(P + "cSld", new XElement(P + "bg", new XElement(P + "bgRef", new XAttribute("idx", 1001), new XElement(A + "schemeClr", new XAttribute("val", "bg1")))),
                Tree()),
            new XElement(P + "clrMap", new XAttribute("bg1", "lt1"), new XAttribute("tx1", "dk1"), new XAttribute("bg2", "lt2"), new XAttribute("tx2", "dk2"),
                new XAttribute("accent1", "accent1"), new XAttribute("accent2", "accent2"), new XAttribute("accent3", "accent3"), new XAttribute("accent4", "accent4"),
                new XAttribute("accent5", "accent5"), new XAttribute("accent6", "accent6"), new XAttribute("hlink", "hlink"), new XAttribute("folHlink", "folHlink")),
            new XElement(P + "sldLayoutIdLst", new XElement(P + "sldLayoutId", new XAttribute("id", 2147483649L), new XAttribute(R + "id", layoutLink)))),
            "presentationml.slideMaster");
        package.Xml("ppt/slideMasters/_rels/slideMaster1.xml.rels", masterRels);
        var layoutRels = Relationships();
        Link(layoutRels, "slideMaster", "../slideMasters/slideMaster1.xml");
        package.Xml("ppt/slideLayouts/slideLayout1.xml", new XElement(P + "sldLayout", Namespaces(), new XAttribute("type", "blank"), new XAttribute("preserve", 1),
            new XElement(P + "cSld", new XAttribute("name", "Blank"), Tree()), MasterColors()), "presentationml.slideLayout");
        package.Xml("ppt/slideLayouts/_rels/slideLayout1.xml.rels", layoutRels);
        package.Xml("ppt/theme/theme1.xml", Theme(), "theme");
        return Result<OfficeExportOutput>.Success(new OfficeExportOutput(package.Bytes(), [.. notes.Select(kv => new ExportNote(kv.Key, kv.Value))]));
    }

    private static object[] Namespaces() =>
        [new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName), new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName), new XAttribute(XNamespace.Xmlns + "p", P.NamespaceName)];

    private static XElement MasterColors() => new(P + "clrMapOvr", new XElement(A + "masterClrMapping"));

    private static XElement Tree(params object[] shapes) => new(P + "spTree",
        new XElement(P + "nvGrpSpPr", new XElement(P + "cNvPr", new XAttribute("id", 1), new XAttribute("name", "")), new XElement(P + "cNvGrpSpPr"), new XElement(P + "nvPr")),
        new XElement(P + "grpSpPr", new XElement(A + "xfrm", Box(0, 0, 0, 0), new XElement(A + "chOff", new XAttribute("x", 0), new XAttribute("y", 0)),
            new XElement(A + "chExt", new XAttribute("cx", 0), new XAttribute("cy", 0)))),
        shapes);

    private static object[] Box(long x, long y, long cx, long cy) =>
        [new XElement(A + "off", new XAttribute("x", x), new XAttribute("y", y)), new XElement(A + "ext", new XAttribute("cx", cx), new XAttribute("cy", cy))];

    private static XElement SlideXml(params object[] shapes) => new(P + "sld", Namespaces(), new XElement(P + "cSld", Tree(shapes)), MasterColors());

    private static XElement TextBox(int id, string name, long x, long y, long cx, long cy, IEnumerable<XElement> paragraphs, string anchor = "t") =>
        new(P + "sp",
            new XElement(P + "nvSpPr", new XElement(P + "cNvPr", new XAttribute("id", id), new XAttribute("name", name)),
                new XElement(P + "cNvSpPr", new XAttribute("txBox", 1)), new XElement(P + "nvPr")),
            new XElement(P + "spPr", new XElement(A + "xfrm", Box(x, y, cx, cy)), new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))),
            new XElement(P + "txBody", new XElement(A + "bodyPr", new XAttribute("wrap", "square"), new XAttribute("anchor", anchor), new XElement(A + "normAutofit")),
                new XElement(A + "lstStyle"), paragraphs));

    private static XElement Run(string text, int size, bool bold = false, bool code = false, bool italic = false, string? color = null) =>
        new(A + "r", new XElement(A + "rPr", new XAttribute("lang", "zh-TW"), new XAttribute("sz", size), bold ? new XAttribute("b", 1) : null,
                italic ? new XAttribute("i", 1) : null, new XAttribute("dirty", 0),
                color is null ? null : new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", color))),
                new XElement(A + "latin", new XAttribute("typeface", code ? "Consolas" : "Calibri")),
                new XElement(A + "ea", new XAttribute("typeface", "Microsoft JhengHei"))),
            new XElement(A + "t", Clean(text)));   // DrawingML keeps spaces: no xml:space (agy647 #12)

    private static XElement TitleSlide(string title) => SlideXml(
        TextBox(2, "Title", 838200, 2286000, 10515600, 1600200,
            [new XElement(A + "p", new XElement(A + "pPr", new XAttribute("algn", "ctr")), Run(title, 4000, bold: true, color: "1F3A2B"))], "ctr"),
        TextBox(3, "Subtitle", 838200, 3962400, 10515600, 609600,
            [new XElement(A + "p", new XElement(A + "pPr", new XAttribute("algn", "ctr")), Run("Leaf Studio · Leaf Chat", 1800, color: "5B7A68"))], "t"));

    private static XElement ContentSlide(Slide slide)
    {
        var titleBox = TextBox(2, "Title", 609600, 304800, 10972800, 914400, [new XElement(A + "p", Run(slide.Title, 3000, bold: true, color: "1F3A2B"))], "b");
        if (slide.Table is { } table) return SlideXml(titleBox, TableFrame(table));
        var lines = slide.Lines.Select(l => new XElement(A + "p",
            new XElement(A + "pPr", l.Bullet ? new XAttribute("marL", 342900 + l.Level * 342900) : new XAttribute("marL", l.Level * 342900),
                l.Bullet ? new XAttribute("indent", -342900) : null, l.Level > 0 ? new XAttribute("lvl", l.Level) : null,
                l.Bullet ? new XElement(A + "buChar", new XAttribute("char", l.Level == 0 ? "•" : "–")) : new XElement(A + "buNone")),
            Run(l.Text, l.Code ? 1400 : 2000, l.Bold, l.Code, l.Italic)));
        // a heading alone: the title only (a text body needs at least one paragraph, agy647 #1)
        return slide.Lines.Count == 0 ? SlideXml(titleBox) : SlideXml(titleBox, TextBox(3, "Body", 609600, 1371600, 10972800, 5029200, lines));
    }

    private static XElement TableFrame(List<string[]> rows)
    {
        int columns = rows[0].Length;
        long width = 10972800, column = width / Math.Max(1, columns);
        XElement Line(string side) => new(A + side, new XAttribute("w", 12700), new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", "9AAEA2"))));
        XElement Cell(string text, bool head) => new(A + "tc",
            new XElement(A + "txBody", new XElement(A + "bodyPr"), new XElement(A + "lstStyle"), new XElement(A + "p", Run(text, 1400, bold: head))),
            new XElement(A + "tcPr", Line("lnL"), Line("lnR"), Line("lnT"), Line("lnB"),
                new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", head ? "E3EFE7" : "FFFFFF")))));
        var tbl = new XElement(A + "tbl", new XElement(A + "tblPr", new XAttribute("firstRow", 1), new XAttribute("bandRow", 1)),
            new XElement(A + "tblGrid", Enumerable.Range(0, columns).Select(_ => new XElement(A + "gridCol", new XAttribute("w", column)))));
        for (int r = 0; r < rows.Count; r++)
            tbl.Add(new XElement(A + "tr", new XAttribute("h", 370840), Enumerable.Range(0, columns).Select(c => Cell(c < rows[r].Length ? rows[r][c] : "", r == 0))));
        return new XElement(P + "graphicFrame",
            new XElement(P + "nvGraphicFramePr", new XElement(P + "cNvPr", new XAttribute("id", 3), new XAttribute("name", "Table")),
                new XElement(P + "cNvGraphicFramePr", new XElement(A + "graphicFrameLocks", new XAttribute("noGrp", 1))), new XElement(P + "nvPr")),
            new XElement(P + "xfrm", Box(609600, 1371600, width, 370840L * rows.Count)),
            new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", OpenXml("drawingml/2006/table").NamespaceName), tbl)));
    }

    private static XElement Theme()
    {
        XElement Srgb(string name, string value) => new(A + name, new XElement(A + "srgbClr", new XAttribute("val", value)));
        XElement Font(string kind) => new(A + kind, new XElement(A + "latin", new XAttribute("typeface", "Calibri")), new XElement(A + "ea", new XAttribute("typeface", "")),
            new XElement(A + "cs", new XAttribute("typeface", "")), new XElement(A + "font", new XAttribute("script", "Hant"), new XAttribute("typeface", "Microsoft JhengHei")));
        XElement Fill() => new(A + "solidFill", new XElement(A + "schemeClr", new XAttribute("val", "phClr")));
        return new XElement(A + "theme", new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName), new XAttribute("name", "Leaf"),
            new XElement(A + "themeElements",
                new XElement(A + "clrScheme", new XAttribute("name", "Leaf"),
                    new XElement(A + "dk1", new XElement(A + "sysClr", new XAttribute("val", "windowText"), new XAttribute("lastClr", "000000"))),
                    new XElement(A + "lt1", new XElement(A + "sysClr", new XAttribute("val", "window"), new XAttribute("lastClr", "FFFFFF"))),
                    Srgb("dk2", "1F3A2B"), Srgb("lt2", "EEF3EF"), Srgb("accent1", "2F7D4F"), Srgb("accent2", "5B9C6E"), Srgb("accent3", "8AB89A"),
                    Srgb("accent4", "C2A44A"), Srgb("accent5", "4A7FA8"), Srgb("accent6", "A8584A"), Srgb("hlink", "2F6FA8"), Srgb("folHlink", "6B4FA8")),
                new XElement(A + "fontScheme", new XAttribute("name", "Leaf"), Font("majorFont"), Font("minorFont")),
                new XElement(A + "fmtScheme", new XAttribute("name", "Leaf"),
                    new XElement(A + "fillStyleLst", Fill(), Fill(), Fill()),
                    new XElement(A + "lnStyleLst", Enumerable.Range(0, 3).Select(_ => new XElement(A + "ln", new XAttribute("w", 6350), Fill()))),
                    new XElement(A + "effectStyleLst", Enumerable.Range(0, 3).Select(_ => new XElement(A + "effectStyle", new XElement(A + "effectLst")))),
                    new XElement(A + "bgFillStyleLst", Fill(), Fill(), Fill()))));
    }
}
