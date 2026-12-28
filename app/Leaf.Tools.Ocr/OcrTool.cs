using System.Text;
using DuplexScanPDF.Dsp;
using Leaf.Contracts;

namespace Leaf.Tools.Ocr;

/// <summary>leaf.ocr (P5 A): one PNG or JPEG artifact to one UTF-8 text artifact, a line per recognised line (top to
/// bottom, confidence at least 0.45, as AlgoOps.Ocr). The result always needs a person's review. Without a usable
/// tesseract.exe it answers TOOL_UNAVAILABLE, never a made-up success.</summary>
public sealed class OcrTool(string? tesseractExe) : IToolAdapter
{
    public const string Id = "leaf.ocr";

    public static readonly ToolManifest Manifest = new(
        Descriptor(),
        new InputSchema(1, 1, ["image/png", "image/jpeg"],
        [
            new ParamField("languages", ParamType.Enum, MaxLength: 16, Values: ["eng", "chi_tra", "chi_tra+eng"]),
            new ParamField("layout", ParamType.Enum, MaxLength: 8, Values: ["auto", "column"]),
        ]),
        new OutputSchema(1, ["text/plain"], 16L << 20, ReviewRequired: true),
        new DataHandling(KeepsLog: true, Cacheable: true),
        "圖片成果用本機的 Tesseract 辨識成文字成果（一定要人審）");

    /// <summary>Registers the tool with <paramref name="tesseractExe"/> (null or missing: every run is TOOL_UNAVAILABLE).</summary>
    public static Result<ToolManifest> Register(ToolCatalog catalog, string? tesseractExe) => catalog.Register(Manifest, new OcrTool(tesseractExe));

    private static ToolDescriptor Descriptor()
    {
        var d = ToolDescriptor.Create(Id, "1.0.0", RiskTier.Low, [ToolPermission.Read, ToolPermission.Create], "cpu", Idempotency.Safe, 300);
        return d.Ok ? d.Value : throw new InvalidOperationException(d.Failure!.ToString());
    }

    public ToolOutcome Run(ToolRun run)
    {
        if (string.IsNullOrEmpty(tesseractExe) || !Path.IsPathFullyQualified(tesseractExe) || !File.Exists(tesseractExe))
            return ToolOutcome.Fail(LeafErrors.ToolUnavailable, "tesseract_missing");
        string languages = (string?)run.Parameters["languages"] ?? "eng";
        string? layout = (string?)run.Parameters["layout"];
        var input = run.Artifacts[0];
        try
        {
            var result = new NativeOcr(tesseractExe, run.WorkFolder).Recognize(input.Content, languages, layout, run.Timeout, run.Cancel);
            run.Log("ocr " + input.Info.Id + " " + result.Width + "x" + result.Height + " lines " + result.Lines.Count + " languages " + languages);
            string text = string.Join("\n", result.Lines.Select(l => l.Text));
            return ToolOutcome.Done(new ToolOutput("ocr-" + input.Info.Id.Value.ToString("N")[..12] + ".txt", "text/plain", Encoding.UTF8.GetBytes(text)));
        }
        catch (OperationCanceledException) { return ToolOutcome.Fail(LeafErrors.ToolFailed, "cancelled"); }
        catch (AlgoException e)
        {
            run.Log("ocr failed: " + e.Code);
            bool missing = e.Code.Contains("LANGUAGE", StringComparison.Ordinal) || e.Code.Contains("UNAVAILABLE", StringComparison.Ordinal);
            return ToolOutcome.Fail(missing ? LeafErrors.ToolUnavailable : LeafErrors.ToolFailed, e.Code.ToLowerInvariant(),
                repro: "leaf.ocr 1.0.0 on artifact " + input.Info.Id + " version " + input.Info.Version + ", languages " + languages);
        }
    }
}
