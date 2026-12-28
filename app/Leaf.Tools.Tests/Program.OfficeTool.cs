using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;

namespace Leaf.Tools.Tests;

/// <summary>S6.18 TL15-TL18 (spec _handoff/S6_18_OFFICE_EXPORT_SPEC_zh_TW.md V1, V5, V6 A): leaf.note-export 1.1.0 writes
/// Word and Excel files, takes the note's pictures as inputs, and its five text formats are unchanged (TL10).</summary>
internal static partial class Program
{
    private static readonly byte[] TinyPngBytes = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static string Office(NoteInfo n, string format) => NoteParams(n, format);

    private static Dictionary<string, string> Parts(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip));
        return archive.Entries.ToDictionary(e => e.FullName, e => { using var r = new StreamReader(e.Open()); return r.ReadToEnd(); });
    }

    private static void TL15NoteExportWord()
    {
        using var w = new World();
        var png = w.Make(w.P.Id, "dot.png", "image/png", TinyPngBytes);
        var note = w.Note("報告", B("heading", """{"text":"標題","level":1}"""), Para("內文"),
            B("image", "{\"artifact_ref\":\"" + Ref(png) + "\",\"alt\":\"一個點\"}"),
            B("table", """{"columns":[{"name":"a"},{"name":"b"}],"rows":[["1","2"]]}"""));
        True(NoteExportTool.Manifest.Version == "1.2.0" && NoteExportTool.Version == "1.2.0", "version 1.2.0 (V5 A; S6.19 A8 A bumped it)");
        True(NoteExportTool.Manifest.Input.Parameters.Single(p => p.Name == "format").Values!.Contains("docx"), "docx is a format");
        Eq(100, NoteExportTool.Manifest.Input.MaxArtifacts, "up to 100 pictures");

        var r = w.RunOne(Alice, new ToolStep(StandardTools.NoteExport, NoteExportTool.Version, [Ref(png)], Office(note, "docx")));
        Eq("succeeded", r.Outcome, "exported as Word (" + r.Failure + ")");
        var a = Ok(w.Art.GetArtifact(Alice, r.Outputs.Single()), "artifact");
        Eq(NoteExportTool.OfficeFormats["docx"].MediaType, a.MediaType, "a Word file");
        True(a.FileName.EndsWith(".docx", StringComparison.Ordinal), "named .docx: " + a.FileName);
        var parts = Parts(Bytes(w.Art, a.Id));
        True(parts.Keys.Any(k => k.StartsWith("word/media/", StringComparison.Ordinal)), "the picture is in the file");
        True(parts["word/document.xml"].Contains("標題", StringComparison.Ordinal) && parts["word/document.xml"].Contains("內文", StringComparison.Ordinal), "the text");
        var rec = w.Call(r.CallId);
        True(rec.InputsJson.Contains(G(png.Id), StringComparison.Ordinal), "the record names the picture input");

        var again = w.RunOne(Alice, new ToolStep(StandardTools.NoteExport, NoteExportTool.Version, [Ref(png)], Office(note, "docx")));
        True(again.Outcome is "succeeded" or "cached", "again (from the cache is right): " + again.Outcome);
        Eq(a.Sha256, Ok(w.Art.GetArtifact(Alice, again.Outputs.Single()), "again").Sha256, "the same note gives the same file");
    }

    private static void TL16NoteExportInputs()
    {
        using var w = new World();
        var text = w.MakeText("x.txt", "not a picture");
        var note = w.Note("n", Para("x"));
        Denied(w.Bus.Check(Alice, new ToolCall(w.P.Id, StandardTools.NoteExport, NoteExportTool.Version, [Ref(text)], Office(note, "docx"))),
            LeafErrors.ToolInputInvalid, "input_media_type", "only PNG, JPEG, GIF or BMP pictures");
        var other = w.Make(w.Q.Id, "q.png", "image/png", TinyPngBytes);
        Denied(w.Bus.Check(Alice, new ToolCall(w.P.Id, StandardTools.NoteExport, NoteExportTool.Version, [Ref(other)], Office(note, "docx"))),
            LeafErrors.ToolPermissionDenied, "input_other_project", "a picture of another project");
        var many = Enumerable.Range(0, 101).Select(i => Ref(w.Make(w.P.Id, "p" + i + ".png", "image/png", [.. TinyPngBytes, (byte)i]))).ToList();
        Denied(w.Bus.Check(Alice, new ToolCall(w.P.Id, StandardTools.NoteExport, NoteExportTool.Version, many, Office(note, "docx"))),
            LeafErrors.ToolInputInvalid, "inputs", "101 pictures");
        Denied(w.Bus.Check(Alice, new ToolCall(w.P.Id, StandardTools.NoteExport, "1.0.0", null, Office(note, "plain"))),
            LeafErrors.ToolNotRegistered, "version", "1.0.0 is no longer the registered version");
    }

    private static void TL17NoteExportExcel()
    {
        using var w = new World();
        var withTable = w.Note("表", B("heading", """{"text":"銷售","level":2}"""), B("table", """{"columns":[{"name":"品名"},{"name":"數量"}],"rows":[["筆","2"]]}"""));
        var r = w.RunOne(Alice, new ToolStep(StandardTools.NoteExport, NoteExportTool.Version, null, Office(withTable, "xlsx")));
        Eq("succeeded", r.Outcome, "exported as Excel (" + r.Failure + ")");
        var a = Ok(w.Art.GetArtifact(Alice, r.Outputs.Single()), "artifact");
        Eq(NoteExportTool.OfficeFormats["xlsx"].MediaType, a.MediaType, "an Excel file");
        var parts = Parts(Bytes(w.Art, a.Id));
        True(parts["xl/workbook.xml"].Contains("銷售", StringComparison.Ordinal), "the sheet is named after the heading");

        var noTable = w.Note("沒有表", Para("x"));
        var failed = w.RunOne(Alice, new ToolStep(StandardTools.NoteExport, NoteExportTool.Version, null, Office(noTable, "xlsx")));
        Eq("failed", failed.Outcome, "no table: nothing to write");
        True(ReferenceEquals(failed.Failure!.Error, LeafErrors.ArtifactFormat) && failed.Failure.Detail == "no_tables", "no_tables: " + failed.Failure);
        Eq(0, failed.Outputs.Count, "no artifact");
    }

    private static void TL18NoteExportSource()
    {
        string code = File.ReadAllText(Path.Combine(_repo, "app", "Leaf.Tools", "StandardTools.cs"));
        int start = code.IndexOf("public sealed class NoteExportTool", StringComparison.Ordinal), end = code.IndexOf("public sealed class ArtifactExportTool", StringComparison.Ordinal);
        True(start > 0 && end > start, "the tool is found");
        string tool = code[start..end];
        foreach (string word in new[] { "File.", "Directory.", "FileStream", "Process", "Http", "Socket", "ht" + "tp:" })
            True(!tool.Contains(word, StringComparison.Ordinal), "the export tool touches no file and no network (" + word + ")");
        True(tool.Contains("run.Artifacts", StringComparison.Ordinal), "the pictures come only from the call's checked inputs");
    }

    private static byte[] Bytes(ArtifactStore art, ArtifactId id)
    {
        using var s = Ok(art.OpenRead(Alice, id), "open");
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }
}
