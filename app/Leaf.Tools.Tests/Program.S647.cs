using System.IO.Compression;
using System.Xml.Linq;
using Leaf.Blocks;

namespace Leaf.Tools.Tests;

/// <summary>S6.47 TL19-TL20 (spec _handoff/S6_47_EXPORT_BRANCH_SPEC_zh_TW.md P3 A): a Leaf Chat answer (Markdown) as note blocks; PowerPoint
/// without a package; Word and Excel from an answer through S6.18's writers.</summary>
internal static partial class Program
{
    private const string S647Answer = """
        # WGAN 實驗

        這次用 **WGAN-GP**，學習率 `5e-5`，見 [論文](https://example.invalid/wgan)。

        ## 參數

        - 學習率 5e-5
        - n_critic 5
          - 每步 5 次
        1. 先訓練判別器
        2. 再訓練生成器

        > 結論：比較穩定。

        ```python
        print("hi")
        ```

        | 參數 | 值 | 值 |
        |---|---:|---|
        | lr | 5e-5 |
        | n\|c | 5 | x | 多的 |

        ---

        ### 小結
        訓練時間多約 30%。
        """;

    private static void TL19MarkdownBlocks()
    {
        var blocks = MarkdownBlocks.Parse(S647Answer).Blocks;
        True(blocks.All(b => BlockKinds.Validate(b) is null), "every block is valid");
        string Kinds() => string.Join(",", blocks.Select(b => b.Kind));
        Eq("heading,paragraph,heading,list,list,quote,code,table,paragraph,heading,paragraph", Kinds(), "the kinds in order");
        Eq("這次用 WGAN-GP，學習率 5e-5，見 論文 (https://example.invalid/wgan)。", (string)blocks[1].Data["text"]!, "inline marks as text");
        Eq(2, (int)blocks[2].Data["level"]!, "## is level 2");
        var bullets = blocks[3].Data["items"]!.AsArray().Select(i => (string)i!).ToArray();
        True(bullets.SequenceEqual(["學習率 5e-5", "n_critic 5", "  • 每步 5 次"]) && (bool)blocks[3].Data["ordered"]! == false, "bullets, nested indented: " + string.Join("|", bullets));
        True((bool)blocks[4].Data["ordered"]! && blocks[4].Data["items"]!.AsArray().Count == 2, "a numbered list after it is its own list");
        Eq("結論：比較穩定。", (string)blocks[5].Data["text"]!, "quote");
        True((string)blocks[6].Data["text"]! == "print(\"hi\")" && (string)blocks[6].Data["language"]! == "python", "code and its language");
        var table = blocks[7].Data;
        True(table["columns"]!.AsArray().Select(c => (string)c!["name"]!).SequenceEqual(["參數", "值", "欄 3"]), "a repeated column name gets a new one");
        True(table["rows"]!.AsArray().Count == 2 && (string)table["rows"]![0]![2]! == "" && (string)table["rows"]![1]![0]! == "n|c" && table["rows"]![1]!.AsArray().Count == 3,
            "short rows filled, long rows cut, \\| is a bar");
        Eq("────────", (string)blocks[8].Data["text"]!, "a divider");

        // odd input never throws and stays valid
        string odd = "```\nnot closed\n" + new string('x', 200_000) + "\u0001\uD800";
        var oddBlocks = MarkdownBlocks.Parse(odd).Blocks;
        True(oddBlocks.Count == 1 && oddBlocks[0].Kind == "code" && ((string)oddBlocks[0].Data["text"]!).Length <= BlockKinds.MaxText && BlockKinds.Validate(oddBlocks[0]) is null,
            "an unclosed fence: code to the end, cut, control characters and lone surrogates gone");
        Eq(0, MarkdownBlocks.Parse(null).Blocks.Count, "nothing");
        Eq(0, MarkdownBlocks.Parse("   \n\n").Blocks.Count, "only spaces");
        var many = MarkdownBlocks.Parse(string.Concat(Enumerable.Repeat("# h\n", MarkdownBlocks.MaxBlocks + 10))).Blocks;
        Eq(MarkdownBlocks.MaxBlocks, many.Count, "at most MaxBlocks");
        var wide = MarkdownBlocks.Parse("|" + string.Concat(Enumerable.Range(0, 250).Select(i => "c" + i + "|")) + "\n|" + string.Concat(Enumerable.Repeat("---|", 250)) + "\n").Blocks;
        True(wide.Count == 1 && wide[0].Data["columns"]!.AsArray().Count == BlockKinds.MaxTableColumns, "at most 200 columns");
    }

    /// <summary>Every part well-formed; every text body has a paragraph; no link out of the file (no external target, no hlinkClick).</summary>
    private static void S647Valid(Dictionary<string, string> parts, string what)
    {
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main", p = "http://schemas.openxmlformats.org/presentationml/2006/main";
        foreach (var (name, xml) in parts)
        {
            var x = XDocument.Parse(xml);
            True(x.Descendants(p + "txBody").All(b => b.Elements(a + "p").Any()), what + ": every text body has a paragraph: " + name);
            True(!x.Descendants().Any(e => e.Name.LocalName == "hlinkClick"), what + ": no link: " + name);
            True(!x.Descendants().Any(e => (string?)e.Attribute("TargetMode") == "External"), what + ": no external target: " + name);
            True(!x.Descendants(a + "t").Any(t => t.Attributes().Any()), what + ": a:t has no attributes: " + name);
        }
    }

    private static void TL20OfficeFromAnswer()
    {
        var doc = MarkdownBlocks.Parse(S647Answer);
        var pptx = OfficeExport.Pptx(doc, "WGAN 報告");
        True(pptx.Ok, "PowerPoint written");
        var parts = Parts(pptx.Value.Bytes);
        foreach (string part in new[] { "[Content_Types].xml", "_rels/.rels", "ppt/presentation.xml", "ppt/_rels/presentation.xml.rels", "ppt/slideMasters/slideMaster1.xml",
            "ppt/slideMasters/_rels/slideMaster1.xml.rels", "ppt/slideLayouts/slideLayout1.xml", "ppt/slideLayouts/_rels/slideLayout1.xml.rels", "ppt/theme/theme1.xml" })
            True(parts.ContainsKey(part), "has " + part);
        foreach (var (name, xml) in parts) _ = XDocument.Parse(xml);     // every part is well-formed XML
        var slides = parts.Keys.Where(k => k.StartsWith("ppt/slides/slide", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        // title; # WGAN 實驗; ## 參數 (lines); the table; nothing after: ### is a bold line on 參數's slide... the table ends that slide, so 小結 goes on a new one
        Eq(5, slides.Count, "slides: " + string.Join(",", slides));
        string Slide(int n) => parts["ppt/slides/slide" + n + ".xml"];
        True(Slide(1).Contains("WGAN 報告", StringComparison.Ordinal), "the title slide");
        True(Slide(2).Contains("WGAN 實驗", StringComparison.Ordinal) && Slide(2).Contains("WGAN-GP", StringComparison.Ordinal), "a slide for #");
        True(Slide(3).Contains(">參數<", StringComparison.Ordinal) && Slide(3).Contains("buChar", StringComparison.Ordinal) && Slide(3).Contains("Consolas", StringComparison.Ordinal),
            "## with bullets and code");
        True(Slide(4).Contains("a:tbl", StringComparison.Ordinal) && Slide(4).Contains("n|c", StringComparison.Ordinal), "the table on its own slide");
        True(Slide(5).Contains("小結", StringComparison.Ordinal) && Slide(5).Contains("30%", StringComparison.Ordinal), "after the table");
        var ct = XDocument.Parse(parts["[Content_Types].xml"]);
        Eq(5, ct.Root!.Elements().Count(e => ((string?)e.Attribute("ContentType"))?.EndsWith("presentationml.slide+xml", StringComparison.Ordinal) == true), "each slide typed");
        var pres = XDocument.Parse(parts["ppt/presentation.xml"]);
        True(pres.Root!.Descendants().Any(e => e.Name.LocalName == "sldSz" && (string?)e.Attribute("cx") == "12192000" && (string?)e.Attribute("cy") == "6858000"), "16:9");
        var rels = XDocument.Parse(parts["ppt/_rels/presentation.xml.rels"]).Root!.Elements().Select(e => (string)e.Attribute("Id")!).ToHashSet();
        True(pres.Root!.Descendants().Where(e => e.Name.LocalName is "sldId" or "sldMasterId").All(e => rels.Contains((string)e.Attributes().First(a => a.Name.LocalName == "id" && a.Name.NamespaceName.Length > 0))),
            "every slide and the master are linked");
        S647Valid(parts, "the answer");

        // a whole conversation (# title, ## 你, ## Leaf Chat, a heading straight before a table): no empty text body, no empty slide (agy647 #1)
        var talk = MarkdownBlocks.Parse("# WGAN 報告\n\n## 你\n\n參數？\n\n## Leaf Chat\n\n## 結果\n\n|a|b|\n|---|---|\n|1|2|\n\n## 標題而已\n");
        var talkParts = Parts(OfficeExport.Pptx(talk, "WGAN 報告").Value.Bytes);
        S647Valid(talkParts, "a conversation");
        var talkSlides = talkParts.Keys.Where(k => k.StartsWith("ppt/slides/slide", StringComparison.Ordinal)).Select(k => talkParts[k]).ToList();
        True(!talkSlides.Skip(1).Any(x => x.Contains(">WGAN 報告<", StringComparison.Ordinal)), "the deck's own title not twice");
        True(talkSlides.Count(x => x.Contains(">結果<", StringComparison.Ordinal)) == 1 && talkSlides.Any(x => x.Contains(">結果<", StringComparison.Ordinal) && x.Contains("a:tbl", StringComparison.Ordinal)),
            "a heading before a table: one slide with both");

        // a long list goes on to a second slide
        var longList = MarkdownBlocks.Parse("## 清單\n" + string.Concat(Enumerable.Range(1, 30).Select(i => "- 項目 " + i + "\n")));
        var longParts = Parts(OfficeExport.Pptx(longList, "長").Value.Bytes);
        int longSlides = longParts.Keys.Count(k => k.StartsWith("ppt/slides/slide", StringComparison.Ordinal));
        True(longSlides == 4 && longParts["ppt/slides/slide3.xml"].Contains("清單（續）", StringComparison.Ordinal), "30 items: 12 a slide (title + 3): " + longSlides);
        // a long table: 12 rows a slide, the head again
        var longTable = MarkdownBlocks.Parse("|a|b|\n|---|---|\n" + string.Concat(Enumerable.Range(1, 30).Select(i => "|" + i + "|x|\n")));
        var tableParts = Parts(OfficeExport.Pptx(longTable, "表").Value.Bytes);
        True(tableParts.Keys.Count(k => k.StartsWith("ppt/slides/slide", StringComparison.Ordinal)) == 4
             && tableParts["ppt/slides/slide4.xml"].Contains(">a<", StringComparison.Ordinal), "30 rows: 3 slides, each with the head row");
        Eq(1, Parts(OfficeExport.Pptx(new BlockDocument([]), "").Value.Bytes).Keys.Count(k => k.StartsWith("ppt/slides/slide", StringComparison.Ordinal)), "nothing: only the title");

        // Word and Excel from the same answer, through S6.18's writers
        var docx = OfficeExport.Docx(doc, "WGAN 報告", new Dictionary<Guid, ExportImage>(), null);
        True(docx.Ok && Parts(docx.Value.Bytes)["word/document.xml"].Contains("n_critic 5", StringComparison.Ordinal), "Word");
        var xlsx = OfficeExport.Xlsx(doc);
        True(xlsx.Ok && Parts(xlsx.Value.Bytes)["xl/workbook.xml"].Contains("參數", StringComparison.Ordinal), "Excel: the table's sheet named after the heading");
        True(!OfficeExport.Xlsx(MarkdownBlocks.Parse("沒有表格")).Ok, "Excel without a table: refused");
    }
}
