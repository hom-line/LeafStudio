using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Restore;
using InputKey = Avalonia.Input.Key;
using R = DuplexScanPDF.Shell.UI.Restore.RestorePage.Names;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private const string ModelFile = "BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx";
    private static readonly byte[] FixtureModelBytes = [1, 4, 9, 16];
    private static string FixtureModelHash => Convert.ToHexString(SHA256.HashData(FixtureModelBytes));
    private static BgModel FixtureModel(string directory) =>
        new(directory, ModelFile, FixtureModelHash, FixtureModelBytes.Length);

    private static string WriteModelFixture(string directory, bool matches = true)
    {
        string path = Path.Combine(directory, ModelFile);
        File.WriteAllBytes(path, FixtureModelBytes);
        File.WriteAllText(Path.Combine(directory, "MODEL.json"), JsonSerializer.Serialize(new
        {
            file = ModelFile,
            sha256 = matches ? FixtureModelHash : new string('0', 64),
        }));
        return path;
    }

    private static IReadOnlyList<string> FakeBgCommand(string? gates = null, bool validate = false)
    {
        string script = Path.Combine(_repo, "tests", "fake_algo_worker.py");
        return validate ? [Python(), "-I", "-B", script, "--bg-validate"] :
            gates is null ? [Python(), "-I", "-B", script] : [Python(), "-I", "-B", script, "--bg-gates", gates];
    }

    private static IReadOnlyList<string> FakeNativeBgCommand(string? gates = null)
    {
        string worker = Path.Combine(AppContext.BaseDirectory, "DuplexScanPDF.BgWorker.exe");
        return gates is null ? [worker, "--fake-bg"] : [worker, "--fake-gates", gates];
    }

    private static (Window Window, ShellViewModel Shell, RestorePage Page) OpenBackground(string language,
        RestoreBackgroundService service, int width = 1280, int height = 820)
    {
        var settings = new ShellSettings { DataDirectory = NewDir("bg-shell") };
        settings.SaveLanguageChoice(language);
        var (window, vm, view) = Open(new ShellServices
        {
            Notes = NotesEnv([], out _), Settings = settings, AlgoSessionBase = NewDir("bg-default-algo"),
            AlgoStartDelay = null, RestoreBackground = service, EngineStatus = () => "ENGINE_NOT_FOUND",
            RestoreCameraTempRoot = NewDir("bg-camera"),
        });
        window.Width = width;
        window.Height = height;
        vm.Navigate(ShellViewModel.RestoreKey);
        Pump(() => view.CurrentPage is RestorePage);
        var page = (RestorePage)view.CurrentPage!;
        var restore = page.ViewModel;
        var doc = RetouchDocument(restore, RgbaImage.Filled(384, 240, 172, 33, 62), "background");
        restore.Select(doc.Source);
        page.RebuildList();
        Pump(() => restore.BackgroundModelReady is not null);
        return (window, vm, page);
    }

    private static void T186BackgroundFlow()
    {
        foreach (var language in new[] { ShellText.Zh, ShellText.En })
        {
            string models = NewDir("bg-model"), jobs = NewDir("bg-jobs"), gate = NewDir("bg-gate");
            WriteModelFixture(models);
            var service = new RestoreBackgroundService(FixtureModel(models), jobs, () => FakeNativeBgCommand(gate), () => AlgoHost.BgMemoryBytes,
                nativeCommandForTests: true);
            var (window, shell, page) = OpenBackground(language, service);
            try
            {
                string T(string key) => ShellText.Get(language, "restore.bg." + key);
                var vm = page.ViewModel;
                var trigger = Named<Button>(page, R.BgRemove);
                True(trigger.IsEnabled && trigger.IsVisible, "verified model enables background removal");
                Eq(T("remove"), ControlAutomationPeer.CreatePeerForElement(trigger)!.GetName(), "translated trigger");
                MouseClick(window, trigger);
                Pump(() => vm.Status == T("loading"));
                Pump(() => page.CancelButton.IsAttachedToVisualTree() && page.CancelButton.IsEffectivelyVisible);
                True(Named<ProgressBar>(page, R.Progress).IsIndeterminate, "indeterminate progress is visible");
                File.WriteAllText(Path.Combine(gate, "load"), "");
                Pump(() => vm.Status == T("inference"));
                File.WriteAllText(Path.Combine(gate, "finish"), "");
                Pump(() => !vm.Busy && vm.BackgroundVisible);
                Eq(T("ready"), vm.Status, "background-removal completion");
                var canvas = Named<RestoreBackgroundCanvas>(page, R.BgCanvas);
                True(canvas.IsVisible && canvas.ImageRect().Width > 50, "result canvas is visible");
                var pictureRect = canvas.ImageRect();
                var p1 = canvas.TranslatePoint(pictureRect.TopLeft + new Point(6, 6), window)!.Value;
                var p2 = canvas.TranslatePoint(pictureRect.TopLeft + new Point(18, 6), window)!.Value;
                Eq((177, 177, 177), RenderedRgb(window, p1), "transparent area shows checker dark square");
                Eq((236, 236, 236), RenderedRgb(window, p2), "transparent area shows checker light square");
                var original = Named<CheckBox>(page, R.BgOriginal);
                MouseClick(window, original);
                True(canvas.ShowOriginal, "original comparison selected");
                Eq((172, 33, 62), RenderedRgb(window, p1), "original pixel shown for comparison");
                MouseClick(window, original);

                var mask = vm.BackgroundEdit!.Mask;
                int y = mask.Height / 2, x = mask.Width / 2;
                byte initial = mask.FeatheredAlpha(x, y);
                var undo = Named<Button>(page, R.BgUndo);
                var redo = Named<Button>(page, R.BgRedo);
                for (int i = 0; i < 31; i++)
                {
                    var brush = Named<RadioButton>(page, i % 2 == 0 ? R.BgErase : R.BgKeep);
                    MouseClick(window, brush);
                    canvas.Focus(NavigationMethod.Tab);
                    Press(window, InputKey.Space, PhysicalKey.Space);
                    Eq(i % 2 == 0 ? (byte)0 : (byte)255, mask.FeatheredAlpha(x, y), "keep/erase paints full-resolution mask");
                }
                for (int i = 0; i < 30; i++)
                {
                    True(undo.IsEnabled, "30 undo steps are available in the UI");
                    MouseClick(window, undo);
                }
                True(!undo.IsEnabled && redo.IsEnabled && mask.FeatheredAlpha(x, y) == 0 && initial > 0, "oldest edit retained");
                MouseClick(window, redo);
                Eq((byte)255, mask.FeatheredAlpha(x, y), "redo reapplies brush");
                MouseClick(window, Named<RadioButton>(page, R.BgKeep));
                Point BrushPoint(int imageX) => canvas.TranslatePoint(
                    new Point(pictureRect.X + pictureRect.Width * imageX / mask.Width,
                        pictureRect.Y + pictureRect.Height * 0.25), window)!.Value;
                window.MouseDown(BrushPoint(40), MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(BrushPoint(145), RawInputModifiers.LeftMouseButton);
                window.MouseUp(BrushPoint(145), MouseButton.Left, RawInputModifiers.None);
                Pump(() => !canvas.BrushActive);
                Eq((byte)255, mask.FeatheredAlpha(95, 60), "pointer drag fills between events");
                MouseClick(window, undo);
                Eq((byte)0, mask.FeatheredAlpha(95, 60), "one undo reverses an entire pointer stroke");
                string output = NewDir("bg-export");
                page.PickBackgroundFolder = () => Task.FromResult<string?>(output);
                var export = Named<Button>(page, R.BgExport);
                MouseClick(window, export);
                Pump(() => !vm.Busy && vm.BackgroundOutput is not null);
                var png = ImageIo.Decode(vm.BackgroundOutput!);
                True(Path.GetFileName(vm.BackgroundOutput!) == "background_bg.png" && png.Data[3] == 0 && png.Data[0] == 172,
                    "source selection exports a transparent PNG with straight alpha");

                gate = NewDir("bg-cancel-gate");
                File.WriteAllText(Path.Combine(gate, "load"), "");
                vm.Select(vm.SelectedSource!.Docs[0]);
                MouseClick(window, trigger);
                Pump(() => vm.Status == T("inference"));
                Press(window, InputKey.Escape, PhysicalKey.Escape);
                Pump(() => !vm.Busy && !vm.BackgroundVisible);
                Eq(ShellText.Get(language, "restore.status.cancelled"), vm.Status, "Esc stops background inference");
                True(!Directory.EnumerateFileSystemEntries(jobs).Any(), "cancel removes staged files");

                File.WriteAllText(Path.Combine(gate, "finish"), "");
                MouseClick(window, trigger);
                Pump(() => !vm.Busy && vm.BackgroundVisible);
                MouseClick(window, export);
                Pump(() => !vm.Busy && vm.BackgroundOutput?.EndsWith("_doc1_bg.png", StringComparison.Ordinal) == true);
                True(vm.BackgroundEdit?.Doc is not null, "document selection uses the straightened document");
            }
            finally { Close(window, shell); }
        }
        T186CancelOnExit();
        T186LargeDrag();
        True(_maxUiSlice < 1.5, $"background flow UI slice {_maxUiSlice:0.000} s < 1.5 s");
    }

    private static void T186CancelOnExit()
    {
        var results = new List<object>();
        foreach (string action in new[] { "leave", "view", "document", "window" })
        {
            string models = NewDir("bg-model"), jobs = NewDir("bg-jobs"), gate = NewDir("bg-gate");
            string model = WriteModelFixture(models);
            File.WriteAllText(Path.Combine(gate, "load"), "");
            var service = new RestoreBackgroundService(FixtureModel(models), jobs, () => FakeNativeBgCommand(gate), () => AlgoHost.BgMemoryBytes,
                nativeCommandForTests: true);
            var (window, shell, page) = OpenBackground(ShellText.En, service);
            try
            {
                var vm = page.ViewModel;
                var trigger = Named<Button>(page, R.BgRemove);
                var compare = Named<RadioButton>(page, R.ViewCompare);
                var doc = RetouchDocument(vm, vm.SelectedSource!.Image, "second", vm.SelectedSource);
                page.RebuildList();
                MouseClick(window, trigger);
                Pump(() => vm.Status == ShellText.Get(ShellText.En, "restore.bg.inference"));
                int pid = int.Parse(File.ReadAllText(Path.Combine(gate, "pid")), CultureInfo.InvariantCulture);
                using var worker = Process.GetProcessById(pid);
                True(!worker.HasExited && Directory.EnumerateFileSystemEntries(jobs).Any(), "inference is active before " + action);
                using (File.Open(model, FileMode.Open, FileAccess.Read, FileShare.Read)) { }
                Throws<IOException>(() => File.Open(model, FileMode.Open, FileAccess.Write, FileShare.ReadWrite).Dispose(),
                    "verified model stays read-locked during inference");
                Throws<IOException>(() => File.Move(model, Path.Combine(models, "moved.onnx")),
                    "verified model cannot be renamed during inference");

                var timer = Stopwatch.StartNew();
                switch (action)
                {
                    case "leave": shell.Navigate(ShellViewModel.Home); break;
                    case "view": MouseClick(window, compare); break;
                    case "document": vm.Select(doc); break;
                    case "window":
                        window.Closed += (_, _) =>
                            True(worker.HasExited && !Directory.EnumerateFileSystemEntries(jobs).Any(), "close waits for worker cleanup");
                        window.Close();
                        break;
                }
                File.WriteAllText(Path.Combine(gate, "finish"), "");
                Pump(() => !vm.Busy && (action != "window" || !window.IsVisible));
                True(worker.HasExited && !Directory.EnumerateFileSystemEntries(jobs).Any(), action + " stops worker and removes temporary files");
                True(!vm.BackgroundVisible && vm.BackgroundEdit is null, action + " discards the result");
                True(action switch
                {
                    "leave" => shell.CurrentKey == ShellViewModel.Home && !page.IsAttachedToVisualTree(),
                    "view" => vm.View == RestoreViewKind.Compare && compare.IsChecked == true && !ReferenceEquals(Focused(window), trigger),
                    "document" => ReferenceEquals(vm.SelectedDoc, doc),
                    _ => !window.IsVisible,
                }, action + " preserves requested view");
                using (File.Open(model, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) { }
                results.Add(new { action, cleanup_ms = timer.Elapsed.TotalMilliseconds, worker_exited = true, temporary_entries = 0 });
            }
            finally
            {
                if (window.IsVisible) Close(window, shell);
                else shell.Dispose();
            }
        }
        Measurements["t186_background_cancellation"] = results;
    }

    private static void T186LargeDrag()
    {
        const int width = 8000, height = 6000, radius = 128;
        var canvas = new RestoreBackgroundCanvas(key => ShellText.Get(ShellText.En, key)) { Editable = true };
        using var vm = new RestoreViewModel(key => ShellText.Get(ShellText.En, key), () => null, () => null);
        var window = new Window { Width = 1024, Height = 768, Content = canvas };
        try
        {
            var original = new RgbaImage(width, height);
            var source = RetouchDocument(vm, original, "large-brush").Source;
            var preview = RgbaImage.Filled(1600, 1200, 172, 33, 62);
            var mask = new BackgroundMask(width, height, new byte[width * height]);
            var transparent = preview.Clone();
            RestoreViewModel.UpdateBackgroundPixels(mask, transparent, new(0, 0, preview.Width, preview.Height));
            canvas.Show(new(source, null, null, original, mask, preview, transparent));
            canvas.ChangeRadius(radius);
            window.Show();
            Pump(() => canvas.ImageRect().Width > 0);
            var rect = canvas.ImageRect();
            Point PointOf(PixelPoint pixel) => canvas.TranslatePoint(
                new Point(rect.X + (pixel.X + 0.5) * rect.Width / width, rect.Y + (pixel.Y + 0.5) * rect.Height / height), window)!.Value;

            var first = new PixelPoint(300, 300);
            var points = new List<PixelPoint> { first };
            var longest = TimeSpan.Zero;
            void Slice(Action work)
            {
                var start = Stopwatch.GetTimestamp();
                work();
                var elapsed = Stopwatch.GetElapsedTime(start);
                if (elapsed > longest) longest = elapsed;
            }
            void DrainUi()
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
            Slice(() => window.MouseDown(PointOf(first), MouseButton.Left, RawInputModifiers.None));
            var drag = Stopwatch.StartNew();
            for (int i = 1; drag.Elapsed < TimeSpan.FromSeconds(2); i++)
            {
                var point = new PixelPoint(300 + i * 132 % 7400, 300 + i * 88 % 5400);
                points.Add(point);
                Slice(() => window.MouseMove(PointOf(point), RawInputModifiers.LeftMouseButton));
                if (i % 8 == 0) Slice(DrainUi);
                Thread.Sleep(2);
            }
            Slice(() => window.MouseUp(PointOf(points[^1]), MouseButton.Left, RawInputModifiers.None));
            double dragSeconds = drag.Elapsed.TotalSeconds;
            var settle = Stopwatch.StartNew();
            while (canvas.BrushActive)
            {
                Slice(DrainUi);
                True(settle.Elapsed < TimeSpan.FromSeconds(30), "large drag settles after release");
                if (canvas.BrushActive) Thread.Sleep(5);
            }
            double settleMs = settle.Elapsed.TotalMilliseconds;

            var reference = new BackgroundMask(width, height, new byte[width * height]);
            reference.BeginStroke();
            var previous = first;
            foreach (var point in points)
            {
                int dx = point.X - previous.X, dy = point.Y - previous.Y;
                int steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy)) / (radius * 0.5)));
                for (int i = 1; i <= steps; i++)
                    reference.Paint(previous.X + dx * i / steps, previous.Y + dy * i / steps, radius, keep: true);
                previous = point;
            }
            reference.EndStroke();
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (mask.RawAlpha(x, y) != reference.RawAlpha(x, y))
                    throw new InvalidOperationException($"drag mask differs at {x}, {y}");
            var expectedPreview = preview.Clone();
            RestoreViewModel.UpdateBackgroundPixels(reference, expectedPreview, new(0, 0, preview.Width, preview.Height));
            True(transparent.Data.AsSpan().SequenceEqual(expectedPreview.Data), "dirty preview patches match a full redraw");
            Measurements["t186_large_drag"] = new { width, height, radius, points = points.Count, drag_seconds = dragSeconds,
                longest_ui_ms = longest.TotalMilliseconds, settled_after_release_ms = settleMs, matching_pixels = width * height };
            True(longest.TotalSeconds <= 0.1, $"large drag UI slice {longest.TotalMilliseconds:0.00} ms ≤ 100 ms");
        }
        finally
        {
            canvas.Show(null);
            window.Close();
        }
    }

    private static (int, int, int) RenderedRgb(Window window, Point point)
    {
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
        using var stream = new MemoryStream();
        frame.Save(stream, PngBitmapEncoderOptions.Default);
        var image = ImageIo.Decode(stream.ToArray());
        int i = ((int)point.Y * image.Width + (int)point.X) * 4;
        return (image.Data[i], image.Data[i + 1], image.Data[i + 2]);
    }

    private static void T187BackgroundModelAndMemory()
    {
        string metadata = NewDir("bg-model-metadata");
        string pathWithPinnedName = WriteModelFixture(metadata);
        True(new BgModel(metadata, ModelFile, FixtureModelHash, FixtureModelBytes.Length + 1).Verify() is null,
            "valid hash with incorrect model size is refused");
        const string otherName = "renamed.onnx";
        File.Copy(pathWithPinnedName, Path.Combine(metadata, otherName));
        File.WriteAllText(Path.Combine(metadata, "MODEL.json"),
            JsonSerializer.Serialize(new { file = otherName, sha256 = FixtureModelHash }));
        True(FixtureModel(metadata).Verify() is null, "manifest cannot choose another model filename");

        foreach (string language in new[] { ShellText.Zh, ShellText.En })
        foreach (string problem in new[] { "missing", "mismatch", "forged manifest", "low memory" })
        {
            string models = NewDir("bg-models"), work = NewDir("bg-work");
            if (problem != "missing") WriteModelFixture(models, matches: problem != "mismatch");
            int locates = 0;
            var checker = problem == "forged manifest" ? new BgModel(models) : FixtureModel(models);
            var service = new RestoreBackgroundService(checker, work, () => { locates++; return FakeBgCommand(); },
                () => AlgoHost.BgMemoryBytes - 1);
            var (window, shell, page) = OpenBackground(language, service);
            try
            {
                var trigger = Named<Button>(page, R.BgRemove);
                if (problem == "low memory")
                {
                    True(trigger.IsEnabled, "valid model available");
                    MouseClick(window, trigger);
                    Pump(() => !page.ViewModel.Busy);
                    Eq(ShellText.Get(language, "restore.err.BG_MEMORY_LOW"), page.ViewModel.Status, "translated low-memory message");
                    string path = Path.Combine(models, ModelFile);
                    var originalTime = File.GetLastWriteTimeUtc(path);
                    File.WriteAllBytes(path, [2, 3, 5, 7]);
                    File.SetLastWriteTimeUtc(path, originalTime);
                    Eq(originalTime, File.GetLastWriteTimeUtc(path), "timestamp is unchanged");
                    Eq((long)FixtureModelBytes.Length, new FileInfo(path).Length, "size is unchanged");
                    MouseClick(window, trigger);
                    Pump(() => !page.ViewModel.Busy);
                    True(!trigger.IsEnabled, "modified model disables the button before launching the worker");
                    Eq(ShellText.Get(language, "restore.err.BG_MODEL_MISSING"), page.ViewModel.Status, "invalid model hint after a change");
                    string forgedHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
                    File.WriteAllText(Path.Combine(models, "MODEL.json"), JsonSerializer.Serialize(new { file = ModelFile, sha256 = forgedHash }));
                    True(checker.Verify() is null, "forged manifest matches file and size but disagrees with the pinned hash");
                }
                else
                {
                    True(!trigger.IsEnabled, $"{problem} disables removal");
                    Eq(ShellText.Get(language, "restore.err.BG_MODEL_MISSING"), Named<TextBlock>(page, R.BgHint).Text, "visible model hint");
                    True(Named<Button>(page, R.Add).IsEnabled, "other restore commands remain available");
                }
                Eq(0, locates, "worker executable lookup never ran");
                True(!Directory.EnumerateFileSystemEntries(work).Any(), "no service session was created");
            }
            finally { Close(window, shell); }
        }
    }

    private static void T188BackgroundWorkerIsolation()
    {
        string model = WriteModelFixture(NewDir("bg-model")), work = NewDir("bg-work");
        PythonService Host(IReadOnlyList<string> command) => new(command, work, TimeSpan.FromSeconds(15),
            profile: AlgoHost.BgProfile, bgModel: model, availableMemory: () => AlgoHost.BgMemoryBytes);
        JsonObject Fields(string source = "source.png", string mask = "mask.png") => new() { ["Image"] = source, ["Output"] = mask };
        static void Source(string root, int width)
        {
            using var stream = File.Create(Path.Combine(root, "source.png"));
            ImageIo.EncodePng(RgbaImage.Filled(width, 1, 134, 52, 90), stream);
        }
        var expectedCodes = JsonNode.Parse(File.ReadAllText(Path.Combine(S53aRef("t188"), "answers.json")))!.AsArray();
        using (var host = Host(FakeBgCommand(validate: true)))
        {
            True(host.Allowed.SetEquals(["ping", "version", "bg-remove"]), "bg host allowlist");
            foreach (string command in AlgoHost.Commands.Concat(AlgoHost.HandwritingCommands).Where(c => !host.Allowed.Contains(c)))
                Eq("IPC_COMMAND_REFUSED", Throws<AlgoException>(() => host.Call(command), command).Code, "cross-profile command refused");
            Eq("IPC_COMMAND_REFUSED", Throws<AlgoException>(() => host.Call("ping", new JsonObject { ["Command"] = "ocr" }),
                "command fields cannot replace the validated command").Code, "reserved IPC field refused");
            True(host.ProcessId is null, "refused commands do not start bg worker");
            foreach (var (width, fields, problem) in new[]
            {
                (10, Fields("../source.png"), (string)expectedCodes[0]!),
                (10, Fields(mask: "../mask.png"), (string)expectedCodes[1]!),
                (8001, Fields(), (string)expectedCodes[2]!),
            })
            {
                host.EnsureStarted();
                Eq("bg", (string?)host.Handshake!["profile"], "bg worker handshake");
                Source(host.SessionRoot!, width);
                Eq(problem, Throws<AlgoException>(() => host.Call("bg-remove", fields), "refused bg input").Code, "worker validates input");
                True(host.ProcessId is null && !Directory.EnumerateFileSystemEntries(work).Any(), "refusal stops and cleans the worker");
            }
        }
        using (var host = Host(FakeBgCommand()))
        {
            host.EnsureStarted();
            using var worker = Process.GetProcessById(host.ProcessId!.Value);
            string root = host.SessionRoot!;
            Source(root, 80);
            Eq(80, (int)host.Call("bg-remove", Fields())["width"]!, "fake inference returned dimensions");
            True(worker.HasExited && host.ProcessId is null && File.Exists(Path.Combine(root, "mask.png")), "worker already exited, mask available");
        }
        True(!Directory.EnumerateFileSystemEntries(work).Any(), "successful session cleaned after reading");
        string gates = NewDir("bg-gate");
        File.WriteAllText(Path.Combine(gates, "load"), "");
        using (var host = Host(FakeBgCommand(gates)))
        using (var cancel = new CancellationTokenSource())
        using (var inference = new ManualResetEventSlim())
        {
            host.EnsureStarted();
            using var worker = Process.GetProcessById(host.ProcessId!.Value);
            Source(host.SessionRoot!, 80);
            var call = Task.Run(() => host.Call("bg-remove", Fields(), null, cancel.Token, inference.Set));
            True(inference.Wait(TimeSpan.FromSeconds(5)), "worker reached inference");
            cancel.Cancel();
            Throws<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult(), "active call cancellation");
            True(worker.HasExited && host.ProcessId is null && !Directory.EnumerateFileSystemEntries(work).Any(),
                "cancel kills process and removes staged input");
        }
    }

    private static void T189BackgroundAccessibility()
    {
        foreach (string language in new[] { ShellText.Zh, ShellText.En })
        foreach (var (width, height) in new[] { (1024, 768), (1280, 820) })
        {
            string models = NewDir("bg-models");
            WriteModelFixture(models);
            var service = new RestoreBackgroundService(FixtureModel(models), NewDir("bg-work"),
                () => FakeNativeBgCommand(), () => AlgoHost.BgMemoryBytes, nativeCommandForTests: true);
            var (window, shell, page) = OpenBackground(language, service, width, height);
            try
            {
                string T(string key) => ShellText.Get(language, "restore.bg." + key);
                var status = ControlAutomationPeer.CreatePeerForElement(Named<RestoreStatusRegion>(page, R.StatusText))!;
                var announces = new List<string>();
                status.PropertyChanged += (_, e) =>
                {
                    if (e.Property == AutomationElementIdentifiers.NameProperty && e.NewValue is string s) announces.Add(s);
                };
                Eq(AutomationLiveSetting.Polite, status.GetLiveSetting(), "progress status is a polite live region");
                Named<Button>(page, R.BgRemove).Focus(NavigationMethod.Tab);
                Press(window, InputKey.Space, PhysicalKey.Space);
                var canvas = Named<RestoreBackgroundCanvas>(page, R.BgCanvas);
                Pump(() => ReferenceEquals(Focused(window), canvas));
                True(announces.SequenceEqual(new[] { T("checking"), T("loading"), T("inference"), T("ready") }), "localized progress announcements in order");
                foreach (var (name, key) in new[]
                {
                    (R.BgCanvas, "canvas"), (R.BgRemove, "remove"), (R.BgKeep, "keep"), (R.BgErase, "erase"),
                    (R.BgSmaller, "smaller"), (R.BgLarger, "larger"), (R.BgOriginal, "original"),
                    (R.BgUndo, "undo"), (R.BgRedo, "redo"), (R.BgExport, "export"), (R.BgBack, "back"),
                })
                {
                    var control = Named<Control>(page, name);
                    Eq(T(key), ControlAutomationPeer.CreatePeerForElement(control)!.GetName(), "localized accessible name: " + key);
                    var point = control.TranslatePoint(default, window)!.Value;
                    True(control.IsEffectivelyVisible && point.X >= 0 && point.Y >= 0 &&
                        point.X + control.Bounds.Width <= width && point.Y + control.Bounds.Height <= height, "control fits: " + key);
                }
                var size = ControlAutomationPeer.CreatePeerForElement(Named<RestoreStatusRegion>(page, R.BgSize))!;
                string? announcedSize = null;
                size.PropertyChanged += (_, e) =>
                {
                    if (e.Property == AutomationElementIdentifiers.NameProperty) announcedSize = e.NewValue as string;
                };
                Press(window, InputKey.OemCloseBrackets, PhysicalKey.BracketRight);
                Eq(28, canvas.Radius, "] increases brush size");
                Eq(size.GetName(), announcedSize, "resized brush announced");
                Press(window, InputKey.OemOpenBrackets, PhysicalKey.BracketLeft);
                Eq(24, canvas.Radius, "[ decreases brush size");
                Press(window, InputKey.Left, PhysicalKey.ArrowLeft);
                True(ControlAutomationPeer.CreatePeerForElement(canvas)!.GetHelpText().Contains("180, 120", StringComparison.Ordinal),
                    "keyboard coordinates reported in image pixels");
                Press(window, InputKey.Space, PhysicalKey.Space);
                var mask = canvas.Edit!.Mask;
                Eq((byte)255, mask.FeatheredAlpha(180, 120), "Space paints at keyboard cursor");
                Press(window, InputKey.Z, PhysicalKey.Z, RawInputModifiers.Control);
                Eq((byte)0, mask.FeatheredAlpha(180, 120), "Ctrl+Z restores the mask");
                Press(window, InputKey.Y, PhysicalKey.Y, RawInputModifiers.Control);
                Eq((byte)255, mask.FeatheredAlpha(180, 120), "Ctrl+Y reapplies the edit");
                True(ReferenceEquals(Focused(window), canvas), "brush shortcuts retain keyboard focus");
            }
            finally { Close(window, shell); }
        }
    }
}
