using System.Text.Json.Nodes;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection.Tests;

/// <summary>S4.3b spec 6.3, against the Tk version's times that tools/s43b_reference.py measured ("perf"), median of 5
/// on this computer: P3 saving 640 annotations (20 on each page of the 32-page sample) with the read-back, P4 filling a
/// 100-field form with the read-back; each at most 1.2 times the Tk version's. The synthetic PDFs are
/// tools/make_s43b_samples.py's (no engine test PDFs).</summary>
internal static partial class Program
{
    private const double PdfToolsSlowdownLimit = 1.2;

    private static (string Name, Action Body)[] PdfToolPerfTests() =>
    [
        ("P3-save-640-annotations", P3),
        ("P4-fill-100-fields", P4),
    ];

    private static JsonNode Perf43b()
    {
        if (_ref43b.Length == 0) throw new InvalidOperationException("no S4.3b reference (--reference43b <folder>)");
        return _json43b["perf"] ?? throw new InvalidOperationException("the S4.3b reference has no perf section; regenerate it");
    }

    private static void P3()
    {
        var perf = Perf43b();
        string src = Path.Combine(_repo, (string)perf["annotationsSource"]!);
        string dir = NewDir("perf43b-annot");
        string copy = Path.Combine(dir, "pages-32.pdf");
        File.Copy(src, copy);
        var byPage = perf["annotationsObjects"]!.AsArray().GroupBy(o => (int)o!["page"]!).ToDictionary(g => g.Key,
            g => (IReadOnlyList<PageObject>)g.Select(o =>
            {
                var f = o!.DeepClone().AsObject();
                f.Remove("page");
                return Object43b(f);
            }).ToList());
        Eq(640, byPage.Values.Sum(v => v.Count), "640 objects");
        var tools = new PdfTools((IPdfWmEngine)_engine);
        int n = 0, written = 0;
        double s = Median5(() =>
        {
            var report = tools.SaveAnnotations(copy, Path.Combine(dir, $"annot-{++n}.pdf"), byPage, PdfTools.DefaultAuthor, 32);
            written = (int?)report["annotations"] ?? 0;
        });
        Eq(640, written, "annotations written and read back");
        double python = (double)perf["annotationsPython_s"]!;
        Measurements["p3_save640_s"] = Math.Round(s, 4);
        Measurements["p3_save640_python_s"] = python;
        True(s <= python * PdfToolsSlowdownLimit, $"640 annotations took {s:0.000} s > {PdfToolsSlowdownLimit} x Tk {python:0.000} s");
    }

    private static void P4()
    {
        var perf = Perf43b();
        string dir = NewDir("perf43b-form");
        string copy = Path.Combine(dir, "form-100.pdf");
        File.Copy(Path.Combine(_ref43b, "pdf", (string)perf["formPdf"]!), copy);
        var values = perf["formValues"]!.AsObject().ToDictionary(kv => kv.Key, kv => (string)kv.Value!);
        var tools = new PdfTools((IPdfWmEngine)_engine);
        int n = 0, filled = 0;
        double s = Median5(() =>
        {
            var rows = tools.FormWidgets(copy);
            var changes = rows.Select(r => PdfTools.FormChangeFor(r, values[r.Name])).ToList();
            var report = tools.FormFill(copy, Path.Combine(dir, $"form-{++n}.pdf"), changes);
            filled = (int?)report["fields"] ?? 0;
        });
        Eq(100, filled, "100 fields filled and read back");
        double python = (double)perf["formPython_s"]!;
        Measurements["p4_fill100_s"] = Math.Round(s, 4);
        Measurements["p4_fill100_python_s"] = python;
        True(s <= python * PdfToolsSlowdownLimit, $"100 fields took {s:0.000} s > {PdfToolsSlowdownLimit} x Tk {python:0.000} s");
    }
}
