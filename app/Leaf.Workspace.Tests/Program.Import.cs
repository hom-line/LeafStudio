using System.Text;
using System.Text.Json.Nodes;
using Leaf.Blocks;
using Leaf.Contracts;

namespace Leaf.Workspace.Tests;

internal static partial class Program
{
    private static void WS63ImportDecode()
    {
        const string sample = "中文 😀";
        foreach (Encoding encoding in new Encoding[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode })
            Eq(sample, Ok(FileImport.Decode([.. encoding.GetPreamble(), .. encoding.GetBytes(sample)]), encoding.WebName), "with BOM");
        Eq(sample, Ok(FileImport.Decode(Encoding.UTF8.GetBytes(sample)), "UTF-8"), "without BOM");
        Eq("a\nb\nc", Ok(FileImport.Decode("a\r\nb\rc"u8.ToArray()), "line endings"), "normalized");
        Code(LeafErrors.ArtifactFormat, FileImport.Decode([0xa4, 0xa4, 0xa4, 0xe5]), "Big5", "not_utf8");
        Code(LeafErrors.ArtifactFormat, FileImport.Decode([0xff, 0xfe, 0x00]), "incomplete UTF-16", "not_utf8");
        Code(LeafErrors.ArtifactFormat, FileImport.Decode([65, 0]), "NUL", "not_text");
        Code(LeafErrors.ArtifactFormat, FileImport.Decode(new byte[FileImport.MaxTextBytes + 1]), "oversize", "too_large");
    }

    private static void WS64ImportText()
    {
        var result = Ok(FileImport.Text("\r\n first\r\nsecond\r \t\r\nthird\r\n"), "text");
        Eq(new ImportStats(0, 2, 0, 0, 0, 0), result.Stats, "stats");
        ImportBlock(result, 0, "paragraph", """{"text":" first\nsecond"}""");
        ImportBlock(result, 1, "paragraph", """{"text":"third"}""");
        Eq(0, Ok(FileImport.Text(" \r\n\t"), "empty text").Blocks.Count, "empty");

        string longText = new string('文', BlockKinds.MaxText - 5) + "\n" + new string('字', 20);
        var split = Ok(FileImport.Text(longText), "newline split");
        Eq(2, split.Blocks.Count, "split count");
        Eq(BlockKinds.MaxText - 4, split.Blocks[0].Data["text"]!.GetValue<string>().Length, "split at newline");
        CheckTextSplit(longText, split);

        string wide = new string('文', BlockKinds.MaxText - 1) + "😀尾";
        split = Ok(FileImport.Text(wide), "surrogate split");
        Eq("😀尾", split.Blocks[1].Data["text"]!.GetValue<string>(), "whole surrogate pair");
        CheckTextSplit(wide, split);
    }

    private static void CheckTextSplit(string text, ImportResult split)
    {
        Eq(text, string.Concat(split.Blocks.Select(block => block.Data["text"]!.GetValue<string>())), "reassembled");
        foreach (var block in split.Blocks) Eq<Failure?>(null, BlockKinds.Validate(block), "split block validity");
    }

    private static void WS65ImportMarkdown()
    {
        const string literal = "<script>alert(1)</script>\n[x](javascript:alert(1))\n**b**\n![圖](local.png)";
        string longHeading = "# " + new string('題', 1001);
        var result = Ok(FileImport.Markdown(
            "###### Title ###\n\n" + literal + "\n\n- top\n  * nested\n    continuation\n+ second\n1. one\n2) two\n\n"
            + "> one\n>  two\n\n~~~CSharp\n  value  \n\n~~~\n\n"
            + "| A | | A |\n|---|:--:|---|\n| x\\|y | z |\na | b | c | d\n\n"
            + longHeading + "\n\n" + "\u0060\u0060\u0060bad language\n  unfinished  "), "markdown");
        Eq(new ImportStats(1, 2, 2, 1, 2, 1), result.Stats, "stats");
        ImportBlock(result, 0, "heading", """{"text":"Title","level":6}""");
        True(JsonNode.DeepEquals(new JsonObject { ["text"] = literal }, result.Blocks[1].Data), "literal markup");
        Eq("paragraph", result.Blocks[1].Kind, "literal kind");
        ImportBlock(result, 2, "list", """{"ordered":false,"items":["top","nested continuation","second"]}""");
        ImportBlock(result, 3, "list", """{"ordered":true,"items":["one","two"]}""");
        ImportBlock(result, 4, "quote", """{"text":"one\n two"}""");
        ImportBlock(result, 5, "code", """{"language":"csharp","text":"  value  \n"}""");
        ImportBlock(result, 6, "table", """{"columns":[{"name":"A"},{"name":"B"},{"name":"A (2)"}],"rows":[["x|y","z",""],["a","b","c"]]}""");
        Eq("paragraph", result.Blocks[7].Kind, "long heading kind");
        Eq(longHeading, result.Blocks[7].Data["text"]!.GetValue<string>(), "long heading text");
        ImportBlock(result, 8, "code", """{"text":"  unfinished  "}""");
        foreach (string note in new[] { "nested_list_flattened", "column_names_filled", "column_names_renamed",
            "table_cells_padded", "table_cells_cut" })
            ImportNoteCount(result, note, 1);
    }

    private static void WS66ImportCsv()
    {
        var result = Ok(FileImport.Csv("\ufeff\nA,,A,A (2),  \r\n\"x,y\",\"two\r\nlines\",\"\"\"q\"\"\",,\n\nshort\n"
            + "more,,a,b,c,extra\nshorter"), "CSV");
        Eq(new ImportStats(0, 0, 0, 0, 0, 1), result.Stats, "stats");
        ImportBlock(result, 0, "table",
            """{"columns":[{"name":"A"},{"name":"B"},{"name":"A (2)"},{"name":"A (2) (2)"},{"name":"E"}],"rows":[["x,y","two\nlines","\"q\"","",""],["short","","","",""],["more","","a","b","c"],["shorter","","","",""]]}""");
        ImportNoteCount(result, "column_names_filled", 2);
        ImportNoteCount(result, "column_names_renamed", 2);
        ImportNoteCount(result, "rows_padded", 2);
        ImportNoteCount(result, "rows_cut", 1);

        var semicolon = Ok(FileImport.Csv("\"a,b,\r\nc\";B\n1;2"), "semicolon");
        ImportBlock(semicolon, 0, "table", """{"columns":[{"name":"a,b,\nc"},{"name":"B"}],"rows":[["1","2"]]}""");
        var tab = Ok(FileImport.Csv("A\tB\n1\t2"), "tab");
        ImportBlock(tab, 0, "table", """{"columns":[{"name":"A"},{"name":"B"}],"rows":[["1","2"]]}""");
        var headers = Ok(FileImport.Csv("A,B"), "header only");
        ImportBlock(headers, 0, "table", """{"columns":[{"name":"A"},{"name":"B"}],"rows":[]}""");
        Eq(0, Ok(FileImport.Csv("\r\n\n"), "empty CSV").Blocks.Count, "empty");
        Code(LeafErrors.ArtifactFormat, FileImport.Csv(new string(',', 200)), "column limit", "too_many_columns");
        Code(LeafErrors.ArtifactFormat, FileImport.Csv("A\n" + string.Concat(Enumerable.Repeat("r\n", 10001))), "row limit", "too_many_rows");
        Code(LeafErrors.ArtifactFormat, FileImport.Csv("A\n" + new string('字', 10001)), "cell limit", "cell_too_long");
        Code(LeafErrors.ArtifactFormat, FileImport.Csv("A\n\"unfinished"), "malformed quote", "invalid_csv");
    }

    private static void WS67ImportLimitsAndScan()
    {
        Code(LeafErrors.NoteTooLarge, FileImport.Text(string.Join("\n\n", Enumerable.Repeat("段", 5001))), "block limit", "blocks");
        Code(LeafErrors.NoteTooLarge, FileImport.Text(new string('文', 180000)), "serialized byte limit", "bytes");

        var random = new Random(616);
        string[] lines = ["# Heading", "words", "**literal**", "- item", "  * child", "  more",
            "1. step", "> quote", "~~~", "| A | B |", "|---|---|", "|x\\|y|z|", ""];
        string[] fields = ["plain", "逗號,後", "quote \" here", "line\nbreak", ""];
        for (int i = 0; i < 200; i++)
        {
            string markdown = string.Join('\n', Enumerable.Range(0, random.Next(1, 40)).Select(_ => lines[random.Next(lines.Length)]));
            char delimiter = ",;\t"[random.Next(3)];
            string csv = string.Join(delimiter, "A", "B", "C") + "\n" + string.Join('\n',
                Enumerable.Range(0, random.Next(1, 12)).Select(_ => string.Join(delimiter,
                    Enumerable.Range(0, random.Next(1, 5)).Select(_ =>
                        "\"" + fields[random.Next(fields.Length)].Replace("\"", "\"\"") + "\""))));
            foreach (var result in new[] { Ok(FileImport.Markdown(markdown), $"random Markdown {i}"),
                Ok(FileImport.Csv(csv), $"random CSV {i}") })
                foreach (var block in result.Blocks)
                    Eq<Failure?>(null, BlockKinds.Validate(block), "generated block validity");
        }

        string source = File.ReadAllText(Path.Combine(_repo, "app", "Leaf.Workspace", "FileImport.cs"));
        foreach (string banned in new[] { "File.", "Directory.", "FileStream", "Process", "Http", "Socket",
            "Thread(", "Task.Run", "Timer", "Locked(" })
            True(!source.Contains(banned, StringComparison.Ordinal), $"forbidden import source token {banned}");
    }

    private static void ImportBlock(ImportResult result, int index, string kind, string json)
    {
        var block = result.Blocks[index];
        Eq(kind, block.Kind, $"block {index} kind");
        True(JsonNode.DeepEquals(JsonNode.Parse(json), block.Data), $"block {index} data: {block.Data}");
        Eq(0, block.ProvenanceRefs?.Count ?? 0, $"block {index} provenance");
        Eq<Failure?>(null, BlockKinds.Validate(block), $"block {index} validity");
    }

    private static void ImportNoteCount(ImportResult result, string code, int count) =>
        Eq(count, result.Notes.Single(note => note.Code == code).Count, code);
}
