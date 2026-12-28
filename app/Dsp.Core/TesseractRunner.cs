using System.Diagnostics;
using System.Text;

namespace DuplexScanPDF.Dsp;

internal sealed record FormulaTesseractCall(string[] Arguments, byte[] Png, string Raw);

/// <summary>Runs one Tesseract process per request in a one-process, 512 MiB, kill-on-close Job Object.</summary>
internal sealed class TesseractRunner(string executable, string? workBase = null)
{
    private readonly string _workBase = workBase ?? Path.Combine(
        DataFolders.Projects(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.GetTempPath()), "ocr");

    internal string Recognize(byte[] png, string languages, int psm, TimeSpan? timeout = null)
    {
        string folder = NewFolder();
        try
        {
            string image = Path.Combine(folder, "image.png");
            File.WriteAllBytes(image, png);
            string output = Path.Combine(folder, "result");
            TimeSpan limit = timeout is { } requested && requested < TimeSpan.FromSeconds(100)
                ? requested : TimeSpan.FromSeconds(100);
            Run([image, output, "-l", languages, "--psm", psm.ToString(System.Globalization.CultureInfo.InvariantCulture), "tsv"],
                folder, limit, capture: false);
            return File.ReadAllText(output + ".tsv", Encoding.UTF8).TrimStart('\ufeff');
        }
        catch (AlgoException ex) when (ex.Code == "JOB_OBJECT_FAILED") { throw new AlgoException("OCR_FAILED"); }
        catch (AlgoException) { throw; }
        catch (Exception) { throw new AlgoException("OCR_FAILED"); }
        finally { RemoveFolder(folder); }
    }

    /// <summary>Formula OCR's plain-text stdout, with the same Job Object and temporary-folder lifecycle.</summary>
    internal string RecognizeFormula(byte[] png, int psm, TimeSpan timeout,
        Action<FormulaTesseractCall>? observer = null)
    {
        string folder = NewFolder();
        try
        {
            string image = Path.Combine(folder, "formula.png");
            File.WriteAllBytes(image, png);
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            if (Environment.GetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES") is { Length: > 0 } fakeGates)
            {
                start.ArgumentList.Add("--fake-tesseract");
                start.ArgumentList.Add(fakeGates);
            }
            string[] arguments = [image, "stdout", "--psm", psm.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "-l", "eng", "-c", "tessedit_char_whitelist=0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ+-*/=()^."];
            foreach (string arg in arguments)
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new AlgoException("OCR_FAILED");
            using var job = new WorkerJob(process, AlgoHost.MemoryBytes);
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit((int)Math.Clamp(timeout.TotalMilliseconds, 1, int.MaxValue)))
                throw new AlgoException("OCR_FAILED");
            string text = stdout.GetAwaiter().GetResult();
            _ = stderr.GetAwaiter().GetResult();
            observer?.Invoke(new FormulaTesseractCall(["<png>", .. arguments.Skip(1)], png, text));
            string output = Path.Combine(folder, "result.txt");
            File.WriteAllText(output, text, Encoding.UTF8);
            return process.ExitCode == 0 ? File.ReadAllText(output, Encoding.UTF8).TrimStart('\ufeff') : "";
        }
        finally { RemoveFolder(folder); }
    }

    internal string DetectScript(byte[] png)
    {
        string folder = NewFolder();
        try
        {
            string image = Path.Combine(folder, "image.png");
            File.WriteAllBytes(image, png);
            return Run([image, "stdout", "--psm", "0", "-l", "osd"], folder, TimeSpan.FromSeconds(12), capture: true);
        }
        catch (AlgoException) { throw; }
        catch (Exception) { return ""; } // Tk's OSD treats a failure as unknown script.
        finally { RemoveFolder(folder); }
    }

    internal IReadOnlySet<string> ListLanguages()
    {
        string folder = NewFolder();
        try
        {
            string output = Run(["--list-langs"], folder, TimeSpan.FromSeconds(12), capture: true);
            return output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(line => !line.StartsWith("List of available languages", StringComparison.OrdinalIgnoreCase))
                .ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception) { throw new AlgoException("OCR_UNAVAILABLE"); }
        finally { RemoveFolder(folder); }
    }

    private string NewFolder()
    {
        string path = Path.Combine(_workBase, "T-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void RemoveFolder(string folder)
    {
        // This folder contains only this invocation's temporary image and Tesseract output.
        try { Directory.Delete(folder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string Run(string[] arguments, string folder, TimeSpan timeout, bool capture)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder,
            RedirectStandardOutput = capture, RedirectStandardError = capture,
        };
        if (Environment.GetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES") is { Length: > 0 } fakeGates)
        {
            start.ArgumentList.Add("--fake-tesseract");
            start.ArgumentList.Add(fakeGates);
        }
        foreach (string arg in arguments) start.ArgumentList.Add(arg);
        // A file-based TSV output avoids a bounded stdout pipe during OCR.
        if (!capture) { start.RedirectStandardOutput = true; start.RedirectStandardError = true; }
        using var process = Process.Start(start) ?? throw new AlgoException("OCR_UNAVAILABLE");
        using var job = new WorkerJob(process, AlgoHost.MemoryBytes);
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        int milliseconds = (int)Math.Clamp(timeout.TotalMilliseconds, 1, int.MaxValue);
        if (!process.WaitForExit(milliseconds)) throw new AlgoException("OCR_FAILED");
        string output = stdout.GetAwaiter().GetResult();
        string error = stderr.GetAwaiter().GetResult();
        if (process.ExitCode != 0 && (!capture || arguments.Contains("--list-langs"))) throw new AlgoException("OCR_FAILED");
        return output + "\n" + error;
    }
}
