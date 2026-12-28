using System.Text;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Tools;

/// <summary>P5 A: the tools Leaf itself has. Note export and artifact export are real; the DspEngine tool is only
/// registered (its adapter answers TOOL_UNAVAILABLE until a later stage connects the engine's worker protocol). OCR is
/// in Leaf.Tools.Ocr, so that this library does not depend on the older code.</summary>
public static class StandardTools
{
    public const string NoteExport = "leaf.note-export";
    public const string ArtifactExport = "leaf.artifact-export";
    public const string DspEngine = "leaf.dsp-engine";

    /// <summary>A catalog with the three standard tools (not frozen yet: OCR or test tools can still be added).</summary>
    public static ToolCatalog Catalog(IToolAdapter? engine = null)
    {
        var c = new ToolCatalog();
        Must(c.Register(NoteExportTool.Manifest, new NoteExportTool()));
        Must(c.Register(ArtifactExportTool.Manifest, new ArtifactExportTool()));
        Must(c.Register(DspEngineTool.Manifest, engine ?? new DspEngineTool()));
        return c;
    }

    internal static ToolDescriptor Descriptor(string id, string version, RiskTier risk, ToolPermission[] permissions, string resource,
        Idempotency idempotency, int timeout)
    {
        var d = ToolDescriptor.Create(id, version, risk, permissions, resource, idempotency, timeout);
        return d.Ok ? d.Value : throw new InvalidOperationException("standard tool " + id + ": " + d.Failure);
    }

    private static void Must(Result<ToolManifest> r)
    {
        if (!r.Ok) throw new InvalidOperationException("standard tool: " + r.Failure);
    }
}

/// <summary>leaf.note-export: a note's current revision as one text artifact. Each block is copied with S6.5's
/// <see cref="BlockCopy"/> in the format asked for, or as plain text when the block has no such format; a block with
/// neither is left out (and named in the log). Blocks are separated by an empty line.
/// S6.18 (V1, V5 A): version 1.1.0 also writes Word and Excel files (<see cref="OfficeExport"/>), and takes the note's
/// pictures as input artifacts (at most 100, PNG, JPEG, GIF or BMP) for Word. The five text formats are unchanged.
/// S6.19 (A8 A): version 1.2.0 writes an audio block as one line (〔音訊：檔名，長度，片段〕) in Markdown, HTML, plain
/// text and Word; the name and length come from <see cref="ToolRun.AudioLabels"/>. Notes without audio are unchanged.</summary>
public sealed class NoteExportTool : IToolAdapter
{
    public const string Version = "1.2.0";

    /// <summary>S6.18: the Office formats, with their media type and extension.</summary>
    public static readonly IReadOnlyDictionary<string, (string MediaType, string Extension)> OfficeFormats =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["docx"] = ("application/vnd.openxmlformats-officedocument.wordprocessingml.document", ".docx"),
            ["xlsx"] = ("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ".xlsx"),
        };

    /// <summary>The pictures Word can take (V3 A); others are written as text.</summary>
    public static readonly IReadOnlyList<string> PictureTypes = ["image/png", "image/jpeg", "image/gif", "image/bmp"];

    /// <summary>A format's file extension (text or Office).</summary>
    public static string Extension(string format) => OfficeFormats.TryGetValue(format, out var o) ? o.Extension : Formats[format].Extension;

    public static readonly IReadOnlyDictionary<string, (CopyFormat Format, string MediaType, string Extension)> Formats =
        new Dictionary<string, (CopyFormat, string, string)>(StringComparer.Ordinal)
        {
            ["markdown"] = (CopyFormat.Markdown, "text/markdown", ".md"),
            ["html"] = (CopyFormat.Html, "text/html", ".html"),
            ["csv"] = (CopyFormat.Csv, "text/csv", ".csv"),
            ["latex"] = (CopyFormat.Latex, "application/x-latex", ".tex"),
            ["plain"] = (CopyFormat.PlainText, "text/plain", ".txt"),
        };

    public static readonly ToolManifest Manifest = new(
        StandardTools.Descriptor(StandardTools.NoteExport, Version, RiskTier.Low, [ToolPermission.Read, ToolPermission.Create], "cpu", Idempotency.Safe, 60),
        new InputSchema(0, 100, PictureTypes,
        [
            new ParamField("note", ParamType.NoteRef, Required: true, MaxLength: 36),
            new ParamField("format", ParamType.Enum, Required: true, MaxLength: 16, Values: [.. Formats.Keys, .. OfficeFormats.Keys]),
        ]),
        new OutputSchema(1, [.. Formats.Values.Select(f => f.MediaType).Concat(OfficeFormats.Values.Select(f => f.MediaType)).Distinct()], OutputSchema.Limit, ReviewRequired: false),
        new DataHandling(KeepsLog: true, Cacheable: true),
        "筆記的目前版本轉成一個文字成果");

    /// <summary>The text the tool makes for <paramref name="note"/> (TL10 compares it with BlockCopy).</summary>
    /// <remarks>S6.15 (K7 A): a link to a note in <paramref name="linkTitles"/> points at that note's export in the same
    /// folder (<see cref="BlockCopy.LinkFileName"/>); any other link is its text only.</remarks>
    public static string Render(BlockDocument document, CopyFormat format, Action<string>? log = null, IReadOnlyDictionary<Guid, string>? linkTitles = null,
        IReadOnlyDictionary<Guid, string>? audioLabels = null)
    {
        Func<Guid, string?>? target = linkTitles is null ? null : id => linkTitles.TryGetValue(id, out var title) ? BlockCopy.LinkFileName(title) : null;
        var parts = new List<string>();
        foreach (var block in document.Blocks)
        {
            if (AudioLine(block, format, audioLabels) is { } audio)
            {
                parts.Add(audio);
                continue;
            }
            var r = BlockCopy.CopyAs(block, format, target);
            if (!r.Ok) r = BlockCopy.CopyAs(block, CopyFormat.PlainText);
            if (r.Ok) parts.Add(r.Value);
            else log?.Invoke("skipped block " + block.Id.ToString("D") + " (" + block.Kind + ")");
        }
        return string.Join("\n\n", parts);
    }

    /// <summary>S6.19 (A8 A): an audio block as one line in Markdown, HTML or plain text; null for anything else (CSV and
    /// LaTeX leave audio out, as before).</summary>
    private static string? AudioLine(NoteBlock block, CopyFormat format, IReadOnlyDictionary<Guid, string>? labels)
    {
        if (block is not { IsUnknown: false, Kind: "audio" } || format is not (CopyFormat.Markdown or CopyFormat.Html or CopyFormat.PlainText)) return null;
        string line = AudioText.Line(block, AudioLabelOf(block, labels));
        return format switch
        {
            CopyFormat.Html => "<p>" + line.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;") + "</p>",
            CopyFormat.Markdown => string.Concat(line.Select(c => @"\`*_[]<>#|".Contains(c) ? @"\" + c : c.ToString())),
            _ => line,
        };
    }

    /// <summary>The label of the audio file <paramref name="block"/> names, when the run has it.</summary>
    public static string? AudioLabelOf(NoteBlock block, IReadOnlyDictionary<Guid, string>? labels) =>
        labels is not null && AudioText.ArtifactOf(block) is { } id && labels.TryGetValue(id, out var label) ? label : null;

    public ToolOutcome Run(ToolRun run)
    {
        var note = run.Notes["note"];
        string name = (string)run.Parameters["format"]!;
        if (OfficeFormats.TryGetValue(name, out var office))
        {
            // S6.18: the pictures are this call's input artifacts, by artifact ID (the picture blocks name them)
            var images = run.Artifacts.ToDictionary(a => a.Info.Id.Value, a => new ExportImage(a.Info.MediaType, a.Content));
            Func<Guid, string?> target = id => run.LinkTitles.TryGetValue(id, out var title) ? BlockCopy.LinkFileName(title) : null;
            var made = name == "docx" ? OfficeExport.Docx(note.Document, note.Title, images, target, b => AudioLabelOf(b, run.AudioLabels)) : OfficeExport.Xlsx(note.Document);
            if (!made.Ok) return ToolOutcome.Fail(made.Failure!.Error, made.Failure.Detail);
            foreach (var n in made.Value.Notes) run.Log("note " + n.Code + " " + n.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            run.Log("exported note " + note.Id + " revision " + note.Revision + " as " + office.MediaType);
            return ToolOutcome.Done(new ToolOutput("note-" + note.Id.Value.ToString("N")[..12] + "-r" + note.Revision + office.Extension, office.MediaType, made.Value.Bytes));
        }
        var (format, media, ext) = Formats[name];
        string text = Render(note.Document, format, run.Log, run.LinkTitles, run.AudioLabels);
        run.Log("exported note " + note.Id + " revision " + note.Revision + " as " + media);
        return ToolOutcome.Done(new ToolOutput("note-" + note.Id.Value.ToString("N")[..12] + "-r" + note.Revision + ext, media,
            Encoding.UTF8.GetBytes(text)));
    }
}

/// <summary>leaf.artifact-export: copies one artifact to a folder registered (read_write) on the task's project,
/// through S6.3's ExportCopy (a new file, never over another one). It makes no artifact; the export is in the record.</summary>
public sealed class ArtifactExportTool : IToolAdapter
{
    public static readonly ToolManifest Manifest = new(
        StandardTools.Descriptor(StandardTools.ArtifactExport, "1.0.0", RiskTier.Medium, [ToolPermission.Read, ToolPermission.WriteNew], "io",
            Idempotency.CheckFirst, 600),
        new InputSchema(1, 1, null,
        [
            new ParamField("root", ParamType.String, Required: true, MaxLength: 36),
            new ParamField("subfolder", ParamType.String, MaxLength: 200),
            new ParamField("file_name", ParamType.String, MaxLength: 200),
        ]),
        new OutputSchema(0, [], 1, ReviewRequired: false),
        new DataHandling(KeepsLog: true),
        "成果複製到專案登記過的資料夾");

    public ToolOutcome Run(ToolRun run)
    {
        if (!LeafIds.TryParse<RootId>((string)run.Parameters["root"]!, out var root))
            return ToolOutcome.Fail(LeafErrors.ToolInputInvalid, "root");
        var a = run.Artifacts[0].Info;
        if (!run.RequestExport(a.Id, root, (string?)run.Parameters["subfolder"], (string?)run.Parameters["file_name"]))
            return ToolOutcome.Fail(LeafErrors.ToolInputInvalid, "artifact");
        run.Log("export of artifact " + a.Id + " version " + a.Version + " asked for");
        return ToolOutcome.Done();
    }
}

/// <summary>leaf.dsp-engine: registered with the engine's locked version (engine\engine.lock.json 0.9.2) so that a
/// call is checked and recorded like any other, but not connected yet (P5 A): it answers TOOL_UNAVAILABLE.</summary>
public sealed class DspEngineTool : IToolAdapter
{
    public static readonly ToolManifest Manifest = new(
        StandardTools.Descriptor(StandardTools.DspEngine, "0.9.2", RiskTier.Medium, [ToolPermission.Read, ToolPermission.Create], "cpu",
            Idempotency.CheckFirst, 900),
        new InputSchema(1, 8, ["application/pdf"],
        [
            new ParamField("operation", ParamType.Enum, Required: true, Values: ["inspect", "text", "render"]),
            new ParamField("page", ParamType.Int, Min: 1, Max: 100000),
            new ParamField("width", ParamType.Int, Min: 100, Max: 2000),
        ]),
        new OutputSchema(8, ["application/pdf", "image/png", "application/json", "text/plain"], OutputSchema.Limit, ReviewRequired: true),
        new DataHandling(KeepsLog: true),
        "DspEngine（閉源引擎）：只讀的 inspect、text、render；沒有本機工作程式時不會執行");

    public ToolOutcome Run(ToolRun run)
    {
        run.Log("the engine adapter is not connected in S6.7");
        return ToolOutcome.Fail(LeafErrors.ToolUnavailable, "adapter_not_connected");
    }
}
