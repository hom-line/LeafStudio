using System.Text.RegularExpressions;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S5.3a: test_algo_worker.test_p5_no_network_imports scanned the Python algorithm modules for network imports.
/// Those modules left the repository; the same check runs on the C# code that replaced them.</summary>
internal static partial class Program
{
    private static readonly string[] S53aAlgorithmCore =
    [
        "AlgoHost.cs", "AlgoOps.cs", "BgModel.cs", "BgWorkerRunner.cs", "FormulaFractionGeometry.cs", "FormulaInkInput.cs",
        "HandwritingCaptureStore.cs", "HandwritingMemoryStore.cs", "HandwritingOps.cs", "NativeFormula.cs", "NativeOcr.cs",
        "NativeSqlite.cs", "PythonJson.cs", "PythonRandom.cs", "PythonVectorNorm.cs", "TempInk.cs", "TesseractRunner.cs",
        "TesseractTsv.cs", "WorkerJob.cs",
    ];

    private static readonly Regex S53aNetwork = new(
        // The names are split with (?:) so this file does not contain them itself (shell-no-telemetry scans app/).
        @"\bSystem\.Net\b|\bHttp(?:Client)\b|\bHttpMessageHandler\b|\bWeb(?:Request)\b|\bWebClient\b|\bSockets?\b|\bTcp(?:Client)\b|\bUdpClient\b|\bDns\.",
        RegexOptions.CultureInvariant);

    /// <summary>T300 (test_algo_worker p5): the C# algorithm code (OCR, formula, background, handwriting, imaging) has no
    /// network code.</summary>
    private static void T300AlgorithmNoNetwork()
    {
        string app = Path.Combine(_repo, "app");
        var files = S53aAlgorithmCore.Select(f => Path.Combine(app, "Dsp.Core", f)).ToList();
        foreach (string folder in new[] { Path.Combine("Dsp.Core", "Handwriting"), "Dsp.Imaging", "Dsp.BgWorker" })
            files.AddRange(Directory.EnumerateFiles(Path.Combine(app, folder), "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin")));
        True(files.Count > 40, "algorithm sources found: " + files.Count);
        foreach (string file in files)
        {
            True(File.Exists(file), "source exists: " + file);
            var hit = S53aNetwork.Match(File.ReadAllText(file));
            True(!hit.Success, "no network code in " + Path.GetRelativePath(_repo, file) + (hit.Success ? ": " + hit.Value : ""));
        }
    }
}
