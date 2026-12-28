using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Imaging.Enhance;
using DuplexScanPDF.Shell.UI;
using System.Diagnostics;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static void T220BuiltInShellTour()
    {
        string folder = NewDir("t220"), marker = Path.Combine(folder, "python-launches.log");
        string fake = Path.Combine(folder, "fake-python.cmd");
        File.WriteAllBytes(fake, "@echo off\r\necho called>>\"%LEAF_PYTHON_MARKER%\"\r\nexit /b 1\r\n"u8.ToArray());
        string? oldCommand = Environment.GetEnvironmentVariable(AlgoHost.EnvCommand);
        string? oldMarker = Environment.GetEnvironmentVariable("LEAF_PYTHON_MARKER");
        Environment.SetEnvironmentVariable(AlgoHost.EnvCommand, System.Text.Json.JsonSerializer.Serialize(new[] { fake }));
        Environment.SetEnvironmentVariable("LEAF_PYTHON_MARKER", marker);
        int locateCalls = 0;
        var services = Services(NotesEnv([], out _), NewDir("t220-shell"), locate: () =>
        {
            locateCalls++;
            return [fake];
        }, delay: TimeSpan.Zero, handwritingUserData: () => folder);
        var (window, vm, view) = Open(services);
        try
        {
            vm.StartBackground();
            Pump(() => vm.AlgoStatus == "內建");
            foreach (string mode in new[] { "collection", "repair", "edit", "translate", "report", "restore" })
            {
                vm.Navigate(mode);
                Pump(() => true);
                Eq(mode, vm.CurrentKey, mode + " opened");
                True(view.CurrentPage is not null, mode + " page shown");
            }
            var handwriting = vm.HandwritingService().GetAwaiter().GetResult();
            var font = handwriting.Font("十", 24, 595, 842);
            True(font.Strokes.Count > 0, "standard handwriting font inserted");
            var ops = new AlgoOps(vm.Algo!);
            var loaded = ops.ImageLoad(WriteT220Image(folder));
            Eq(200, loaded.Width, "built-in image load");
            True(ops.Enhance(TestPng(200, 120), 150, 90, "light").Length > 0, "built-in enhancement");
            string gates = Path.Combine(folder, "tesseract-gates");
            Directory.CreateDirectory(gates);
            File.WriteAllText(Path.Combine(gates, "response.tsv"),
                "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n" +
                "5\t1\t1\t1\t1\t1\t30\t40\t80\t42\t96\tLeaf\n");
            string? oldGates = Environment.GetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES");
            Environment.SetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES", gates);
            try
            {
                string appHost = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
                True(ops.Ocr(TestPng(200, 120), "eng", tesseractPath: appHost).Lines.Count > 0, "built-in OCR");
            }
            finally { Environment.SetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES", oldGates); }
            string model = Path.Combine(_repo, "models", "bg", "BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx");
            string worker = Path.Combine(AppContext.BaseDirectory, "DuplexScanPDF.BgWorker.exe");
            var image = RgbaImage.Filled(7, 5, 123, 45, 67);
            var prepared = BgPreprocess.Prepare(image.Data, image.Width, image.Height);
            bool inferred = false;
            var mask = BgWorkerRunner.Run(model, prepared.Tensor, image.Width, image.Height,
                Path.Combine(folder, "bg-work"), [worker], () => inferred = true, CancellationToken.None);
            True(inferred && mask.Alpha.Length == image.Width * image.Height, "built-in background removal");
            True(vm.Algo is { ProcessId: null } && vm.Algo.SentCommands.Count == 0, "no Python process or command");
            Eq(0, locateCalls, "Leaf did not search for Python");
            True(!File.Exists(marker), "fake Python was not launched");
        }
        finally
        {
            Close(window, vm);
            Environment.SetEnvironmentVariable(AlgoHost.EnvCommand, oldCommand);
            Environment.SetEnvironmentVariable("LEAF_PYTHON_MARKER", oldMarker);
        }
        True(!File.Exists(marker), "fake Python stayed unlaunched through close");
    }

    private static string WriteT220Image(string folder)
    {
        string path = Path.Combine(folder, "page.png");
        File.WriteAllBytes(path, TestPng(200, 120));
        return path;
    }

    private static void T221AlgoWorkFolder()
    {
        string parent = NewDir("t221-work");
        var host = new AlgoHost(null, parent);
        True(host.SessionRoot is null && !Directory.EnumerateFileSystemEntries(parent).Any(), "folder is lazy");
        string root = host.EnsureWorkRoot();
        True(root.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.Ordinal), "root is inside base");
        True(System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(root), "^A-[0-9a-f]{32}$"), "random root name");
        Eq(root, host.EnsureWorkRoot(), "root is reused");
        foreach (string name in new[] { "../outside", "..\\outside", "C:outside", ".", "..", "" })
            Eq("PATH_NOT_ALLOWED", Code(() => host.WorkFile(name)), name + " refused");
        string file = host.WorkFile("inside.txt");
        Eq(Path.Combine(root, "inside.txt"), file, "filename stays in root");
        File.WriteAllText(file, "test");
        host.Dispose();
        True(!Directory.Exists(root), "root removed on close");
    }

    private static void T222DistributionWithoutPython()
    {
        string output = Path.Combine(NewDir("t222-dist"), "Leaf Studio");   // S6.20: the name has a space
        var start = new ProcessStartInfo(Python())
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = _repo,
        };
        start.ArgumentList.Add(Path.Combine(_repo, "tools", "make_dist.py"));
        start.ArgumentList.Add(output);
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("make_dist did not start");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        True(process.WaitForExit(180_000) && process.ExitCode == 0, "make_dist: " + stdout + stderr);
        True(File.Exists(Path.Combine(output, "MANIFEST.json")), "manifest exists");
        True(!Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Any(path =>
            Path.GetExtension(path).Equals(".py", StringComparison.OrdinalIgnoreCase) ||
            Path.GetExtension(path).Equals(".pyc", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).Equals("requirements.txt", StringComparison.OrdinalIgnoreCase)),
            "no Python source, bytecode, or requirements in distribution");
        True(File.Exists(Path.Combine(output, "glyphsense_data", "author_templates_gs01.json")),
            "GlyphSense templates stay in distribution");
    }
}
