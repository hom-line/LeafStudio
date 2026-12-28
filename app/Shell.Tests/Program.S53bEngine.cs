using System.Text.Json.Nodes;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S5.3b (user 2026-11-30, U10 A): the parts of the engine-group Python tests whose function is Leaf's own C#
/// (not DspEngine's client in engine\bin): pdf_backend.spans_to_dict / pixmap_size (tests/test_engine_client_s4.py)
/// and wm._sign_appearance's certificate choice (tests/test_a6_signer_thumbprint.py). Same inputs and the same checks;
/// each row is in _handoff/S5_3B_PYTHON_MAP.json (leaf_test).</summary>
internal static partial class Program
{
    /// <summary>tests/fake_engine_worker.py's text-spans reply (7 spans on 4 lines, 14 pt apart, the first bold; one
    /// picture) in one batch.</summary>
    private static JsonObject FakeSpans53b()
    {
        var spans = new JsonArray();
        for (int i = 0; i < 7; i++)
            spans.Add(new JsonObject
            {
                ["line"] = i / 2, ["text"] = "span " + i, ["font"] = "Helvetica", ["size"] = 12, ["bold"] = i == 0, ["italic"] = false,
                ["color"] = 0, ["origin"] = new JsonArray(10, 20 + 14 * (i / 2)),
                ["bbox"] = new JsonArray(10 + 40 * (i % 2), 10 + 14 * (i / 2), 48 + 40 * (i % 2), 22 + 14 * (i / 2)),
            });
        return new JsonObject { ["width"] = 595, ["height"] = 842, ["rotation"] = 0, ["spans"] = spans, ["images"] = new JsonArray(new JsonArray(1, 2, 3, 4)) };
    }

    /// <summary>T308: tests/test_engine_client_s4.py, the Leaf side: spans to a text dict (Paragraphs.SpansToDict) and
    /// the render size rounding (PdfImpl.Pixmap = pdf_backend.pixmap_size). The tiles, batches and the page-size cache
    /// are the engine client's (engine\bin) and are not here.</summary>
    private static void T308EngineSpans()
    {
        // test_spans_to_dict_blocks_lines_and_images
        {
            var d = Paragraphs.SpansToDict(FakeSpans53b());
            Eq("595,842", S53bNums([Num53b(d["width"]), Num53b(d["height"])]), "page size");
            var text = d["blocks"]!.AsArray().Where(b => (int)b!["type"]! == 0).ToList();
            Eq(1, text.Count, "4 lines, 14 pt apart: one block");
            Eq("2,2,2,1", string.Join(",", text[0]!["lines"]!.AsArray().Select(l => l!["spans"]!.AsArray().Count)), "spans per line");
            Eq(16, (int)text[0]!["lines"]![0]!["spans"]![0]!["flags"]! & 16, "bold flag");
            Eq("1,2,3,4", string.Join(";", d["blocks"]!.AsArray().Where(b => (int)b!["type"]! == 1).Select(b => S53bNums(b!["bbox"]!.AsArray().Select(Num53b)))), "picture block");
            var blocks = Paragraphs.BlocksFromTextDict(d, 1);
            Eq(1, blocks.Count, "one paragraph");
            True(blocks[0].Text.Contains("span 6", StringComparison.Ordinal), "the last span is in it");
            Eq("1,2,3,4", string.Join(";", Paragraphs.ImageBoxes(d, minSide: 1).Select(S53bNums)), "image boxes");
        }

        // test_spans_far_apart_make_separate_blocks
        {
            var r = JsonNode.Parse("""
                {"spans": [{"line": 0, "text": "left", "font": "F", "size": 12, "color": 0, "origin": [10, 20], "bbox": [10, 10, 60, 22]},
                           {"line": 1, "text": "far below", "font": "F", "size": 12, "color": 0, "origin": [10, 220], "bbox": [10, 210, 90, 222]},
                           {"line": 2, "text": "right column", "font": "F", "size": 12, "color": 0, "origin": [300, 232], "bbox": [300, 222, 400, 234]}]}
                """)!.AsObject();
            Eq(3, Paragraphs.SpansToDict(r)["blocks"]!.AsArray().Count, "three blocks");
        }

        // test_engine_render_uses_cached_sizes_and_pixmap_rounding (the rounding half)
        Eq((60, 85), PdfImpl.Pixmap(595, 842, 0.1), "595 x 842 at 0.1");
        Eq((1190, 1684), PdfImpl.Pixmap(595.0, 842.0, 2.0), "595 x 842 at 2.0");
    }

    /// <summary>test_a6_signer_thumbprint.FakeBackend: one 612 x 792 page; cert-list answers the three synthetic rows.</summary>
    private sealed class CertRowsEngine53b : IPdfWmEngine
    {
        public PdfFacts Inspect(string pdfPath) => new("", false, false, 1, [new PdfPageSize(612, 792, 0)]);
        public RenderedPage Render(string pdfPath, int page, int width, int height) => throw new EngineException("RENDER");
        public JsonObject AnnotationPage(string pdfPath, int page, int offset = 0, int limit = 100) => [];
        public JsonObject PageObjectBatch(string pdfPath, int page, int offset = 0, int limit = 100) => [];
        public IReadOnlyList<JsonObject> FormFields(string pdfPath, int pages) => [];
        public JsonObject ReviewInspect(string pdfPath, JsonObject job) => [];
        public JsonObject WmApply(string command, string original, string output, JsonObject payload,
            IReadOnlyDictionary<string, WmPicture>? pictures = null, CancellationToken cancel = default) => throw new EngineException("WM");
        public JsonArray CertList(JsonObject job) => JsonNode.Parse("""
            [{"thumbprint": "AA11", "commonName": "first", "hasPrivateKey": true},
             {"thumbprint": "BB22", "commonName": "second", "hasPrivateKey": true},
             {"thumbprint": "CC33", "commonName": "third", "hasPrivateKey": false}]
            """)!.AsArray();
    }

    /// <summary>T309: tests/test_a6_signer_thumbprint.py: a certificate file's signer is the certificate with the
    /// requested thumbprint (case and spaces ignored), never the first one, and one without a private key is refused
    /// (Signing.Appearance = wm._sign_appearance).</summary>
    private static void T309SignerThumbprint()
    {
        string dir = NewDir("t309");
        string pfx = Path.Combine(dir, "synthetic.pfx");
        File.WriteAllBytes(pfx, [0x30, 0x82, 0x01, 0x00]);
        var signing = new Signing(new CertRowsEngine53b(), new TrustStore(Path.Combine(dir, "trust")));
        IReadOnlyList<string> Lines(string thumbprint) =>
            signing.Appearance("synthetic.pdf", SignSigner.Pfx(pfx, "x", thumbprint), 0, "", "bottom-right", DuplexScanPDF.Dsp.ShellText.Zh).Lines;

        // test_pfx_uses_requested_second_certificate
        Eq("簽署人：second", Lines(" bB 22 ")[0], "the requested certificate");
        // test_pfx_missing_thumbprint_never_falls_back_to_first
        Eq("SIGN_CERT_NOT_FOUND", Throws<WmException>(() => Lines("DD44"), "unknown thumbprint").Code, "no fallback to the first");
        // test_pfx_matching_certificate_without_private_key_is_refused
        Eq("SIGN_NO_PRIVATE_KEY", Throws<WmException>(() => Lines("CC33"), "no private key").Code, "no private key");
    }
}
