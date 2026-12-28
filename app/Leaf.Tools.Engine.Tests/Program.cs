using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Notes.Engine;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Search;
using Leaf.Tasks;
using Leaf.Tools;
using SkiaSharp;

namespace Leaf.Tools.Engine.Tests;

internal static class Program
{
    private sealed class Failed(string why) : Exception(why);
    private static readonly ActorContext Alice = ActorContext.Create("alice", ActorType.User).Value;
    private static readonly ActorContext Worker = ActorContext.Create("worker-1", ActorType.ServiceWorker).Value;
    private static readonly List<(string Name, bool Pass, string Detail, double Seconds)> Results = [];
    private static string _root = "", _worker = "", _lock = "", _temp = "", _evidence = "";
    private static byte[] _built = [], _textPdf = [];
    private static int _counter;

    private static int Main(string[] args)
    {
        _root = Arg(args, "--repo") ?? FindRepo();
        _worker = Path.Combine(_root, "engine", "bin", EngineLock.WorkerExe);
        _lock = Path.Combine(_root, "engine", "engine.lock.json");
        _evidence = Arg(args, "--evidence") ?? Path.Combine(Path.GetTempPath(), "LeafStudio-test-pdf-engine-evidence-" + Guid.NewGuid().ToString("N"));
        if (!File.Exists(_worker) || !File.Exists(_lock))
        {
            for (int i = 1; i <= 8; i++) Console.WriteLine("NOT_RUN  EN" + i + "  engine not installed");
            Console.WriteLine("ENGINE TESTS: 0 passed, 0 failed, 8 not run, 8 total");
            return 0;
        }
        _temp = Path.Combine(Path.GetTempPath(), "LeafStudio-test-pdf-engine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
        try
        {
            _textPdf = TinyPdf();
            using var engine = new DspEngineWorker(_worker, _lock, NewDir("fixture-session"));
            string made = Path.Combine(NewDir("fixture"), "pages.pdf");
            var images = new[] { Jpeg(SKColors.Red), Jpeg(SKColors.Blue), Jpeg(SKColors.Green) };
            engine.Build(images.Select(b => new PdfBuildImage(b, 320, 240)).ToArray(), made);
            _built = File.ReadAllBytes(made);
        }
        catch (Exception e)
        {
            for (int i = 1; i <= 7; i++) { Results.Add(("EN" + i, false, "fixture: " + e.GetType().Name + ": " + e.Message, 0)); Console.WriteLine("FAIL  EN" + i + "  fixture unavailable"); }
        }
        if (_built.Length > 0)
        {
            Run("EN1-inspect", EN1);
            Run("EN2-text", EN2);
            Run("EN3-render", EN3);
            Run("EN4-invalid-parameters", EN4);
            Run("EN5-engine-mismatch", EN5);
            Run("EN6-source-unchanged", EN6);
            Run("EN7-records-and-log", EN7);
        }
        Run("EN8-source-scan", EN8);
        for (int i = 0; i < 10 && Directory.Exists(_temp); i++)
        {
            try
            {
                foreach (string f in Directory.EnumerateFiles(_temp, "*", SearchOption.AllDirectories))
                    File.SetAttributes(f, FileAttributes.Normal);           // blobs are read-only files
                Directory.Delete(_temp, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
        }
        if (Directory.Exists(_temp)) Console.WriteLine("  note: temporary folder not removed: " + _temp);
        Directory.CreateDirectory(_evidence);
        File.WriteAllText(Path.Combine(_evidence, "engine_tests.json"), JsonSerializer.Serialize(new
        {
            schema = "leaf.tools-engine-tests/1",
            results = Results.Select(r => new { name = r.Name, pass = r.Pass, detail = r.Detail, seconds = r.Seconds }),
        }, new JsonSerializerOptions { WriteIndented = true }));
        int passed = Results.Count(r => r.Pass), failed = Results.Count - passed;
        Console.WriteLine($"ENGINE TESTS: {passed} passed, {failed} failed, {Results.Count} total");
        return failed == 0 && Results.Count == 8 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        var watch = Stopwatch.StartNew();
        try { test(); Results.Add((name, true, "", watch.Elapsed.TotalSeconds)); }
        catch (Exception e) { Results.Add((name, false, e.GetType().Name + ": " + e.Message, watch.Elapsed.TotalSeconds)); }
        var r = Results[^1];
        Console.WriteLine("  " + (r.Pass ? "PASS" : "FAIL") + "  " + name + (r.Pass ? "" : "  " + r.Detail));
    }

    private static string? Arg(string[] args, string key)
    {
        int i = Array.IndexOf(args, key);
        return i < 0 || i + 1 == args.Length ? null : args[i + 1];
    }

    private static string FindRepo()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "engine", "engine.lock.json"))) return d.FullName;
        return "";
    }

    private static string Worktree()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "CLAUDE.md"))) return d.FullName;
        throw new Failed("worktree not found");
    }

    private static string NewDir(string name)
    {
        string path = Path.Combine(_temp, name + "-" + ++_counter);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void True(bool condition, string why)
    {
        if (!condition) throw new Failed(why);
    }

    private static void Eq<T>(T expected, T actual, string why)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Failed(why + ": expected " + expected + ", got " + actual);
    }

    private static T Ok<T>(Result<T> result, string why)
    {
        if (!result.Ok) throw new Failed(why + ": " + result.Failure);
        return result.Value;
    }

    private static void Code<T>(LeafError error, Result<T> result, string why)
    {
        True(!result.Ok && ReferenceEquals(result.Failure!.Error, error), why + ": " + (result.Ok ? "success" : result.Failure));
    }

    private static void Code(LeafError error, Failure? failure, string why, string? detail = null)
    {
        True(failure is not null && ReferenceEquals(failure.Error, error), why + ": " + failure);
        if (detail is not null) Eq(detail, failure!.Detail, why + " detail");
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static byte[] Jpeg(SKColor color)
    {
        using var bitmap = new SKBitmap(64, 48, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
        return data.ToArray();
    }

    private static byte[] TinyPdf()
    {
        const string stream = "BT /F1 18 Tf 30 100 Td (Hello Leaf 123) Tj ET\n";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 160] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Length " + Encoding.ASCII.GetByteCount(stream) + " >>\nstream\n" + stream + "endstream",
        ];
        using var memory = new MemoryStream();
        void Write(string s) { byte[] b = Encoding.ASCII.GetBytes(s); memory.Write(b); }
        Write("%PDF-1.4\n");
        var offsets = new List<long> { 0 };
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(memory.Position);
            Write((i + 1) + " 0 obj\n" + objects[i] + "\nendobj\n");
        }
        long xref = memory.Position;
        Write("xref\n0 6\n0000000000 65535 f \n");
        foreach (long offset in offsets.Skip(1)) Write(offset.ToString("D10", System.Globalization.CultureInfo.InvariantCulture) + " 00000 n \n");
        Write("trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
        return memory.ToArray();
    }

    private sealed class World : IDisposable
    {
        public readonly string Dir, Data, Work;
        public readonly ProjectRegistry Reg;
        public readonly ArtifactStore Art;
        public readonly TaskStore Tasks;
        public readonly ToolBus Bus;
        public readonly ProjectInfo Project;

        public World(string? worker = null, string? lockFile = null)
        {
            Dir = NewDir("world");
            Data = Path.Combine(Dir, "data");
            Work = Path.Combine(Dir, "work");
            Reg = Ok(ProjectRegistry.Open(Path.Combine(Dir, "catalog", "leaf.sqlite")), "registry");
            Art = Ok(ArtifactStore.Create(Reg, Data), "artifact store");
            Tasks = Ok(TaskStore.Create(Reg, Art), "task store");
            var notes = Ok(NoteStore.Create(Reg, Art, Tasks), "note store");
            var search = Ok(SearchIndex.Create(Reg), "search index");
            var workspace = Ok(Reg.CreateWorkspace(Alice, "w"), "workspace");
            Project = Ok(Reg.CreateProject(Alice, workspace.Id, null, "P"), "project");
            Ok(Reg.Grant(Alice, Project.Id, Worker, GrantAccess.Edit, DateTimeOffset.UtcNow.AddYears(1)), "worker grant");
            Bus = Ok(ToolBus.Create(Reg, Art, Tasks, notes, search,
                StandardTools.Catalog(new EngineTool(worker ?? _worker, lockFile ?? _lock, Path.Combine(Dir, "sessions"))), Work), "bus");
        }

        public ArtifactInfo Add(string name, byte[] pdf)
        {
            var staged = Ok(Art.Stage(Alice, Project.Id, new StageRequest(name, "application/pdf", new MemoryStream(pdf))), "stage");
            return Ok(Art.Finalize(Alice, staged.Id, false), "finalize");
        }

        public Result<TaskInfo> Submit(ArtifactInfo input, string parameters) =>
            Bus.Submit(Alice, Project.Id, new ToolTaskRequest("engine-test",
                [new ToolStep(StandardTools.DspEngine, "0.9.2", ["artifact:" + LeafIds.Format(input.Id)], parameters)]));

        public StepRun Execute(ArtifactInfo input, string parameters)
        {
            var task = Ok(Submit(input, parameters), "submit");
            if (task.State != TaskState.Ready) task = Ok(Tasks.MakeReady(Alice, task.Id, task.Revision), "ready");
            var lease = Ok(Tasks.Claim(Worker, task.Id, task.Revision), "claim");
            var result = Ok(Bus.RunStep(Worker, lease, 0), "run");
            if (result.Task is { State: TaskState.Running } done && done.ProgressDone == done.ProgressTotal)
            {
                Ok(Tasks.Move(Worker, lease, TaskState.Verifying), "verifying");
                Ok(Tasks.Move(Worker, lease, TaskState.NeedsReview), "needs review");
            }
            return result;
        }

        public ArtifactInfo Output(StepRun run)
        {
            Eq("succeeded", run.Outcome, "run outcome");
            return Ok(Art.GetArtifact(Alice, run.Outputs.Single()), "output");
        }

        public byte[] Read(ArtifactInfo artifact)
        {
            using var input = Ok(Art.OpenRead(Alice, artifact.Id), "read output");
            using var memory = new MemoryStream();
            input.CopyTo(memory);
            return memory.ToArray();
        }

        public ToolCallRecord Call(StepRun run) => Ok(Bus.GetCall(Alice, run.CallId), "call");
        public void Dispose() => Reg.Dispose();
    }

    private static void EN1()
    {
        using var w = new World();
        var pdf = w.Add("pages.pdf", _built);
        var result = w.Output(w.Execute(pdf, "{\"operation\":\"inspect\"}"));
        Eq("application/json", result.MediaType, "media type");
        Eq(ArtifactState.ReviewRequired, result.State, "review");
        using var doc = JsonDocument.Parse(w.Read(result));
        var root = doc.RootElement;
        Eq(3, root.GetProperty("pages").GetInt32(), "page count");
        foreach (var size in root.GetProperty("pageSizes").EnumerateArray())
        {
            Eq(320d, size.GetProperty("width").GetDouble(), "width");
            Eq(240d, size.GetProperty("height").GetDouble(), "height");
        }
        Eq(Hash(_built), root.GetProperty("sha256").GetString()!.ToLowerInvariant(), "PDF hash");
    }

    private static void EN2()
    {
        using var w = new World();
        var text = w.Output(w.Execute(w.Add("hello.pdf", _textPdf), "{\"operation\":\"text\"}"));
        Eq("text/plain", text.MediaType, "text media type");
        string content = Encoding.UTF8.GetString(w.Read(text));
        True(content.StartsWith("--- page 1 ---\n", StringComparison.Ordinal), "page marker");
        True(content.Contains("Hello Leaf 123", StringComparison.Ordinal), "text from PDF");
        var built = w.Output(w.Execute(w.Add("pages.pdf", _built), "{\"operation\":\"text\"}"));
        string pages = Encoding.UTF8.GetString(w.Read(built));
        for (int i = 1; i <= 3; i++) True(pages.Contains("--- page " + i + " ---", StringComparison.Ordinal), "page " + i);
    }

    private static void EN3()
    {
        using var w = new World();
        var pdf = w.Add("pages.pdf", _built);
        byte[] first = w.Read(w.Output(w.Execute(pdf, "{\"operation\":\"render\",\"page\":1,\"width\":400}")));
        byte[] second = w.Read(w.Output(w.Execute(pdf, "{\"operation\":\"render\",\"page\":2,\"width\":400}")));
        using var bitmap = SKBitmap.Decode(first);
        True(bitmap is not null, "PNG decodes");
        Eq(400, bitmap!.Width, "PNG width");
        Eq(300, bitmap.Height, "PNG height");
        True(!first.SequenceEqual(second), "pages differ");
        using var defaultBitmap = SKBitmap.Decode(w.Read(w.Output(w.Execute(pdf, "{\"operation\":\"render\",\"page\":3}"))));
        True(defaultBitmap is not null, "default PNG decodes");
        Eq(1200, defaultBitmap!.Width, "default width");
        Eq(900, defaultBitmap.Height, "default height");
    }

    private static void EN4()
    {
        using var w = new World();
        var pdf = w.Add("pages.pdf", _built);
        Code(LeafErrors.ToolInputInvalid, w.Submit(pdf, "{\"operation\":\"unknown\"}"), "unknown operation");
        Code(LeafErrors.ToolInputInvalid, w.Submit(pdf, "{\"operation\":\"render\",\"page\":1,\"width\":2001}"), "oversize width");
        var invalid = w.Execute(pdf, "{\"operation\":\"render\",\"page\":4}");
        Eq("failed", invalid.Outcome, "invalid page outcome");
        Code(LeafErrors.ToolInputInvalid, invalid.Failure, "invalid page", "page");
    }

    private static void EN5()
    {
        string copy = NewDir("engine-copy");
        foreach (string source in Directory.EnumerateFiles(Path.GetDirectoryName(_worker)!, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(copy, Path.GetRelativePath(Path.GetDirectoryName(_worker)!, source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
        }
        string dll = Directory.EnumerateFiles(copy, "*.dll", SearchOption.AllDirectories).First();
        using (var stream = new FileStream(dll, FileMode.Open, FileAccess.ReadWrite))
        {
            int b = stream.ReadByte();
            True(b >= 0, "copied DLL has content");
            stream.Position = 0;
            stream.WriteByte((byte)(b ^ 1));
        }
        string copiedWorker = Path.Combine(copy, EngineLock.WorkerExe);
        string detail = EngineLock.Check(copiedWorker, _lock).Code.ToLowerInvariant();
        using var mismatch = new World(copiedWorker, _lock);
        var bad = mismatch.Execute(mismatch.Add("pages.pdf", _built), "{\"operation\":\"inspect\"}");
        Code(LeafErrors.ToolUnavailable, bad.Failure, "mismatch", detail);
        using var missing = new World(Path.Combine(copy, "missing.exe"), Path.Combine(copy, "missing.lock"));
        var absent = missing.Execute(missing.Add("pages.pdf", _built), "{\"operation\":\"inspect\"}");
        Code(LeafErrors.ToolUnavailable, absent.Failure, "missing engine", "engine_not_found");
    }

    private static void EN6()
    {
        using var w = new World();
        var pdf = w.Add("pages.pdf", _built);
        string original = Hash(w.Read(pdf));
        string[] oldFiles = Directory.EnumerateFiles(w.Data, "*", SearchOption.AllDirectories).ToArray();
        w.Output(w.Execute(pdf, "{\"operation\":\"render\",\"page\":1}"));
        Eq(original, Hash(w.Read(pdf)), "input bytes unchanged");
        Eq(pdf.Sha256, Hash(w.Read(pdf)), "blob hash unchanged");
        True(oldFiles.All(File.Exists), "prior blob files remain");
        True(!Directory.Exists(w.Work) || !Directory.EnumerateFileSystemEntries(w.Work).Any(), "step work cleaned");
    }

    private static void EN7()
    {
        using var w = new World();
        var hello = w.Add("hello.pdf", _textPdf);
        var success = w.Execute(hello, "{\"operation\":\"text\"}");
        var call = w.Call(success);
        Eq("succeeded", call.Outcome, "record outcome");
        True(call.OutputsJson?.Contains(LeafIds.Format(success.Outputs.Single()), StringComparison.Ordinal) == true, "record output");
        True(call.LogRef is not null, "log ref");
        var log = Ok(w.Art.GetArtifact(Alice, call.LogRef!.Value), "log artifact");
        True(!Encoding.UTF8.GetString(w.Read(log)).Contains("Hello Leaf 123", StringComparison.Ordinal), "log has no content");
        var failed = w.Execute(hello, "{\"operation\":\"render\",\"page\":2}");
        var failure = w.Call(failed);
        Eq(LeafErrors.ToolInputInvalid.Code, failure.ErrorCode, "record error code");
        var broken = w.Add("broken.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\ninvalid\n%%EOF\n"));
        var engineFailure = w.Execute(broken, "{\"operation\":\"inspect\"}");
        var engineRecord = w.Call(engineFailure);
        Eq("failed", engineRecord.Outcome, "engine failure outcome");
        Eq(LeafErrors.ToolFailed.Code, engineRecord.ErrorCode, "engine error code");
        True(engineRecord.ReproSteps?.Contains("leaf.dsp-engine 0.9.2 inspect on artifact " + broken.Id + " version " + broken.Version,
            StringComparison.Ordinal) == true, "engine repro");
        using var invalidEngine = new World(Path.Combine(_temp, "missing-worker.exe"), _lock);
        var unavailable = invalidEngine.Execute(invalidEngine.Add("hello.pdf", _textPdf), "{\"operation\":\"inspect\"}");
        Eq(LeafErrors.ToolUnavailable.Code, invalidEngine.Call(unavailable).ErrorCode, "unavailable record");
    }

    private static void EN8()
    {
        string folder = Path.Combine(Worktree(), "app", "Leaf.Tools.Engine");
        string code = File.ReadAllText(Path.Combine(folder, "EngineTool.cs"));
        foreach (string forbidden in new[] { "Process.Start", "ProcessStartInfo", "Http" + "Client", "Socket", "Web" + "Request", "PowerShell", "cmd.exe", "pdf-build", "BuildPlan(", ".Build(" })
            True(!code.Contains(forbidden, StringComparison.OrdinalIgnoreCase), "forbidden source: " + forbidden);
        True(!System.Text.RegularExpressions.Regex.IsMatch(code, "\"[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+\""), "quoted upper snake code");
        True(!File.ReadAllText(Path.Combine(folder, "Leaf.Tools.Engine.csproj")).Contains("PackageReference", StringComparison.Ordinal), "no package reference");
    }
}
