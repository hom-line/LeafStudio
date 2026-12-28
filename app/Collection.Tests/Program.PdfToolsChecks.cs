using System.Text.Json.Nodes;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection.Tests;

/// <summary>S4.3b W11: the checks added after the Copilot review of the core (stricter than the Tk version, never
/// looser). A stand-in engine, no engine test PDFs: a read-back that comes back empty must not pass, a Review state
/// must be one of the five, the text an edited object must still read is printable ASCII, objects with NaN are refused
/// before anything is sent, and a report is a whole new file.</summary>
internal static partial class Program
{
    /// <summary>An engine whose read-only lists are empty and whose WM commands copy the original and append a line.</summary>
    private sealed class EmptyListsEngine : IPdfWmEngine
    {
        public int Applied;
        public PdfFacts Inspect(string pdfPath) => new("", false, false, 1, [new PdfPageSize(612, 792, 0)]);
        public RenderedPage Render(string pdfPath, int page, int width, int height) => throw new EngineException("RENDER");
        public JsonObject AnnotationPage(string pdfPath, int page, int offset = 0, int limit = 100) => [];
        public JsonObject PageObjectBatch(string pdfPath, int page, int offset = 0, int limit = 100) => [];
        public IReadOnlyList<JsonObject> FormFields(string pdfPath, int pages) => [];
        public JsonObject ReviewInspect(string pdfPath, JsonObject job) => [];
        public JsonObject WmApply(string command, string original, string output, JsonObject payload,
            IReadOnlyDictionary<string, WmPicture>? pictures = null, CancellationToken cancel = default)
        {
            Applied++;
            var bytes = File.ReadAllBytes(original).Concat("\n% revision\n"u8.ToArray()).ToArray();
            using (var f = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None)) f.Write(bytes);
            return new JsonObject { ["sha256"] = FileSha(output) };
        }
    }

    private static void W11()
    {
        string dir = NewDir("w11");
        string src = Path.Combine(dir, "source.pdf");
        File.WriteAllText(src, "%PDF-1.4\n% stand-in\n");
        string sha = FileSha(src);
        var engine = new EmptyListsEngine();
        var tools = new PdfTools(engine);
        string Out(string name) => Path.Combine(dir, name + ".pdf");

        // a form read-back with no fields at all: the filled field is missing, so it fails and the output is removed
        Eq("WM_READBACK_FAILED", WmCode(() => tools.FormFill(src, Out("form"), [new FormChange("name", 0, 0, "", "Lin")])), "form read-back without the filled field");
        True(!File.Exists(Out("form")), "form: output removed");
        // a text read-back with no objects at all: the edited object is missing
        Eq("WM_READBACK_FAILED", WmCode(() => tools.TextEdit(src, Out("text"), 0, 0, "HELLO COURIER", "HELLO DSP")), "text read-back without the edited object");
        True(!File.Exists(Out("text")), "text: output removed");
        Eq(2, engine.Applied, "both reached the engine");

        // refused before anything is sent
        Eq("BAD_ARGUMENT", WmCode(() => tools.ReviewReply(src, Out("review"), "PDFStudio-root", 0, "ok", "me", state: "Bogus")), "unknown Review state");
        foreach (var st in PdfTools.ReviewStates) True(st.Length > 0, "state " + st);
        Eq("B1_REQUIRES_BOUNDED_PRINTABLE_ASCII", WmCode(() => tools.TextEdit(src, Out("text2"), 0, 0, "中文", "HELLO")), "non-ASCII expected text");
        Eq("B1_REQUIRES_BOUNDED_PRINTABLE_ASCII", WmCode(() => tools.TextEdit(src, Out("text3"), 0, 0, new string('A', PdfTools.TextEditMax + 1), "HELLO")), "over-long expected text");
        var nan = new PageObject(Guid.NewGuid().ToString("N"), "p", "shape", "rect", X: double.NaN, Y: .5, W: .1, H: .1);
        Eq("BAD_ARGUMENT", WmCode(() => tools.PlanAnnotations(src, new Dictionary<int, IReadOnlyList<PageObject>> { [0] = [nan] })), "NaN object");
        Eq(2, engine.Applied, "nothing more reached the engine");
        Eq(0, Directory.GetFiles(dir).Count(f => f != src), "no file left in the folder");
        Eq(sha, FileSha(src), "original unchanged");

        // a report is one whole new JSON file
        string reports = NewDir("w11-reports");
        string path = PdfTools.SaveReport(new JsonObject { ["command"] = "form-apply", ["fields"] = 1 }, reports);
        Eq(1, Directory.GetFiles(reports).Length, "one report");
        Eq(1, (int?)JsonNode.Parse(File.ReadAllText(path))!["fields"] ?? 0, "report reads back");
    }
}
