using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Imaging.Camera;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Restore;
using CameraNames = DuplexScanPDF.Shell.UI.Restore.RestorePage.Names;
using InputKey = Avalonia.Input.Key;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static ICamera MakeTestCamera() => new FakeCamera();

    private static (Window Window, ShellViewModel Shell, RestorePage Page) OpenCameraPage(ICamera camera,
        string language = ShellText.Zh, int width = 1280, int height = 820)
    {
        string settings = NewDir("camera-settings");
        new ShellSettings { DataDirectory = settings }.SaveLanguageChoice(language);
        var (window, shell, view) = Open(Services(NotesEnv([], out _), settings, camera: camera));
        window.Width = width;
        window.Height = height;
        shell.Navigate(ShellViewModel.RestoreKey);
        Pump(() => view.CurrentPage is RestorePage);
        return (window, shell, (RestorePage)view.CurrentPage!);
    }

    private static bool CameraReleased(FakeCamera camera) => camera.OpenSessions == 0 && camera.LiveThreads == 0;

    private static void ShowCamera(RestorePage page)
    {
        Click(Named<Button>(page, CameraNames.CameraOpen));
        Pump(() => Named<Image>(page, CameraNames.CameraPreview).Source is not null);
    }

    private static void T176CameraCapture()
    {
        int expected = Synthetic.Make(4, 1920, 1080).Docs.Length;
        var camera = new FakeCamera { Seed = 4, List = [new("fake:0", "Camera A"), new("fake:1", "Camera B")] };
        var (window, shell, page) = OpenCameraPage(camera);
        var vm = page.ViewModel;
        string? folder = null;
        try
        {
            ShowCamera(page);
            var preview = Named<Image>(page, CameraNames.CameraPreview);
            var outline = Named<RestorePage.CameraOutline>(page, CameraNames.CameraOutline);
            Pump(() => outline.Detection is not null);
            Eq(expected, outline.Detection!.Documents.Count, "one outline per synthetic document");
            Eq(Colors.LimeGreen, ((ISolidColorBrush)outline.OutlinePen(0).Brush!).Color, "strict outline is green");
            True(outline.OutlinePen(0).DashStyle is null, "strict outline is solid");
            Eq(ShellText.Get(ShellText.Zh, "restore.camera.foundBounds"),
                ControlAutomationPeer.CreatePeerForElement(outline)!.GetName(), "strict outline accessible name");
            var bitmap = preview.Source;
            int updates = page.CameraPreviewUpdates;
            Pump(() =>
            {
                True(vm.CameraPanelOpen, "camera remains open while previewing: " + vm.Status);
                return page.CameraPreviewUpdates > updates + 1;
            });
            True(ReferenceEquals(bitmap, preview.Source), "preview reuses the bitmap at the same resolution");

            var capture = Named<Button>(page, CameraNames.CameraCapture);
            Click(capture);
            Pump(() => vm.Sources.Count == 1 && !vm.Busy);
            folder = vm.CameraWorkingDirectory!;
            var photo = vm.Sources[0];
            True(Regex.IsMatch(photo.Name, @"^camera-\d{8}-\d{6}-\d{3}\.png$"), "timestamped PNG filename");
            Eq(new CameraSize(1920, 1080), new CameraSize(photo.Image.Width, photo.Image.Height), "full-res capture");
            string path = Path.Combine(folder, photo.Name);
            True(File.Exists(path), "PNG is in the restore working folder");
            Eq(shell.Services.RestoreCameraTempRoot, Path.GetDirectoryName(folder), "capture uses the injected temp root");
            True(new FileInfo(path).Length > 0 && !File.Exists(path + ".tmp"), "completed PNG replaces the temporary file");
            Eq(1, camera.OpenSessions, "capture keeps the camera open");
            Click(capture);
            Pump(() => vm.Sources.Count == 2 && !vm.Busy);
            True(photo.Name != vm.Sources[1].Name, "consecutive photos have independent files");

            Wait(vm.AddImages([path]));
            Eq(3, vm.Sources.Count, "same PNG added by the ordinary AddImages entry point");
            var imported = vm.Sources[2];
            Eq(expected, photo.Docs.Count, "captured document count");
            Eq(imported.Docs.Count, photo.Docs.Count, "capture and imported PNG document counts match");
            foreach (var (captured, ordinary) in photo.Docs.Zip(imported.Docs))
            foreach (var (a, b) in captured.Corners.Corners.Zip(ordinary.Corners.Corners))
                True(Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2)) <= 1, "capture corner is within 1 px");

            Named<ComboBox>(page, CameraNames.CameraDevice).SelectedIndex = 1;
            Pump(() => vm.CameraDevice?.Id == "fake:1" && preview.Source is not null);
            Eq(1, camera.OpenSessions, "device switch replaces the old session");
            True(ReferenceEquals(bitmap, preview.Source), "device switch at the same size reuses the bitmap");
            Named<ComboBox>(page, CameraNames.CameraSize).SelectedItem = new CameraSize(1280, 720);
            Pump(() => vm.CameraSize == new CameraSize(1280, 720) && preview.Source is not null);
            Eq(1, camera.OpenSessions, "resolution switch replaces the old session");
            True(!ReferenceEquals(bitmap, preview.Source), "resolution change allocates a new bitmap");

            Click(capture);
            Pump(() => vm.Sources.Count == 4 && !vm.Busy && preview.Source is not null);
            var maximum = camera.Offered.MaxBy(s => (long)s.Width * s.Height);
            Eq(maximum, new CameraSize(vm.Sources[3].Image.Width, vm.Sources[3].Image.Height), "capture uses the largest offered resolution");
            Eq(new CameraSize(1280, 720), vm.CameraSize, "original preview size restored after maximum capture");
            Eq(vm.CameraSession!.Size, (CameraSize)Named<ComboBox>(page, CameraNames.CameraSize).SelectedItem!,
                "size menu shows the active preview resolution after maximum capture");
            Eq(1, camera.OpenSessions, "only the restored preview session remains");

            Click(Named<Button>(page, CameraNames.CameraClose));
            Pump(() => CameraReleased(camera));
            True(preview.Source is null && !preview.IsEffectivelyVisible && vm.CameraLatest is null, "closed preview has no live frame");

            var rail = Named<ActionRail>(page, CameraNames.Rail);
            rail.Expand(CameraNames.RailLight);
            var clear = Named<RadioButton>(page, CameraNames.LightPrefix + "clear");
            Pump(() => !rail.TimerRunning && clear.IsEffectivelyVisible && clear.Bounds.Width > 0);
            MouseClick(window, clear);
            var strength = Named<NumericUpDown>(page, CameraNames.ClearStrength);
            True(strength.IsEffectivelyVisible && strength.Minimum == 0 && strength.Maximum == 100 && strength.Value == 60,
                "Clear exposes its 0–100 strength control with default 60");
            True(strength.TranslatePoint(default, rail) is { } origin && origin.Y >= 0 &&
                origin.Y + strength.Bounds.Height <= rail.Bounds.Height, "Clear strength fits inside the light rail");
            strength.Value = 0;
            Eq(0, vm.SelectedDoc!.ClearStrength, "the strength control updates the selected document");

            string background = Path.Combine(NewDir("camera-batch"), "background.png");
            SafeOutput.WriteNew(background, stream => ImageIo.EncodePng(CameraTestBackground(320, 240), stream));
            Wait(vm.AddImages([path, background]));
            Eq(6, vm.Sources.Count, "both images in the mixed batch are added");
            True(!vm.Sources[4].NoneFound && vm.Sources[5].NoneFound, "mixed batch has one detected and one undetected source");
            string found = string.Format(ShellText.Get(ShellText.Zh, "restore.status.found"), expected);
            string missing = ShellText.Get(ShellText.Zh, "restore.status.someMissing");
            True(vm.Status.Contains(found, StringComparison.Ordinal) && vm.Status.Contains(missing, StringComparison.Ordinal),
                "batch status includes the count and the missing outline notice");
        }
        finally { Close(window, shell); }
        True(folder is not null && !Directory.Exists(folder), "Dispose deletes the owned camera folder");
        SaveCameraPhotosSafely();
        CaptureWithMovingDocuments();
        CameraOutlineSurvivesMisses();
        CameraMaximumCaptureFallback();
        CaptureSuggestedOutline();
    }

    private static void SaveCameraPhotosSafely()
    {
        string folder = NewDir("camera-write");
        string path = Path.Combine(folder, "camera.png");
        string second = Path.Combine(folder, "camera-2.png");
        string third = Path.Combine(folder, "camera-3.png");
        var existing = RgbaImage.Filled(8, 8, 40, 50, 60);
        var photo = RgbaImage.Filled(8, 8, 70, 80, 90);
        SafeOutput.WriteNew(path, stream => ImageIo.EncodePng(existing, stream));
        var original = File.ReadAllBytes(path);

        string saved = RestoreViewModel.SaveCameraPhoto(path, stream =>
        {
            // Take the next name while the photo is still being encoded.
            SafeOutput.WriteNew(second, file => ImageIo.EncodePng(existing, file));
            ImageIo.EncodePng(photo, stream);
        });
        Eq(third, saved, "a colliding photo uses the next numbered path");
        True(photo.Data.AsSpan().SequenceEqual(ImageIo.Decode(saved).Data), "the complete new photo is saved");
        CheckContents();

        var failure = new IOException("injected photo write failure");
        Exception? thrown = null;
        try
        {
            RestoreViewModel.SaveCameraPhoto(path, stream =>
            {
                stream.WriteByte(42);
                throw failure;
            });
        }
        catch (IOException ex) { thrown = ex; }
        True(ReferenceEquals(failure, thrown), "the original write exception is rethrown");
        CheckContents();

        string blocked = Path.Combine(folder, "blocked.png");
        Directory.CreateDirectory(blocked);
        thrown = null;
        try { RestoreViewModel.SaveCameraPhoto(blocked, stream => ImageIo.EncodePng(photo, stream)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { thrown = ex; }
        True(thrown is not null && Directory.Exists(blocked), "a failed rename leaves the blocking directory intact");
        CheckContents();
        Console.WriteLine("  T176 photo writes: collision suffix, original files preserved, write and rename failures clean up");

        void CheckContents()
        {
            True(original.AsSpan().SequenceEqual(File.ReadAllBytes(path)), "the original photo is unchanged");
            True(original.AsSpan().SequenceEqual(File.ReadAllBytes(second)), "the second photo is unchanged");
            Eq(3, Directory.EnumerateFiles(folder).Count(), "there are no partial photos");
            True(!Directory.EnumerateFiles(folder, "*.tmp").Any(), "there are no temporary files");
        }
    }

    private static void CaptureSuggestedOutline()
    {
        string fixture = Path.Combine(_repo, "app", "Imaging.Tests", "RealPhotos", "booklet-tilted-shelf.png");
        var image = ImageIo.Decode(fixture);
        foreach (string language in new[] { ShellText.Zh, ShellText.En })
        {
            var camera = new MovingCamera(image);
            var (window, shell, page) = OpenCameraPage(camera, language);
            var vm = page.ViewModel;
            string possible = ShellText.Get(language, "restore.outline.possible");
            string confirmation = ShellText.Get(language, "restore.outline.confirmCorners");
            try
            {
                var hint = Named<RestoreStatusRegion>(page, CameraNames.CameraHint);
                var peer = ControlAutomationPeer.CreatePeerForElement(hint)!;
                var messages = new List<string>();
                peer.PropertyChanged += (_, e) =>
                {
                    if (e.Property == AutomationElementIdentifiers.NameProperty && e.NewValue is string message) messages.Add(message);
                };
                Eq(AutomationLiveSetting.Polite, peer.GetLiveSetting(), "suggested outline uses the live region");
                ShowCamera(page);
                var outline = Named<RestorePage.CameraOutline>(page, CameraNames.CameraOutline);
                Pump(() => outline.Detection?.Documents is [{ Guess: true }]);
                for (int frameNumber = 0; frameNumber < 2; frameNumber++)
                {
                    var frame = camera.Publish(image);
                    Pump(() => outline.Detection?.Frame == frame);
                }
                var pen = outline.OutlinePen(0);
                Eq(Colors.Yellow, ((ISolidColorBrush)pen.Brush!).Color, "suggested outline is yellow");
                True(pen.DashStyle?.Dashes is { Count: > 0 }, "suggested outline is dashed");
                Eq(possible, hint.Text, "preview asks the user to check the possible outline");
                Eq(possible, ControlAutomationPeer.CreatePeerForElement(outline)!.GetName(), "suggested outline accessible name");
                Eq(1, messages.Count(m => m == possible), "possible outline announced once");
                Quad drawn = outline.DrawnCorners.Single();

                Click(Named<Button>(page, CameraNames.CameraCapture));
                Pump(() => vm.Sources.Count == 1 && !vm.Busy);
                var captured = vm.Sources[0];
                Eq(drawn, captured.Docs.Single().Corners, "capture uses the displayed yellow corners");
                CheckConfirmation(captured);

                Click(Named<Button>(page, CameraNames.CameraClose));
                Pump(() => CameraReleased(camera.Source));
                Wait(vm.AddImages([fixture]));
                Eq(2, vm.Sources.Count, "tilted booklet loaded through the ordinary image import");
                var imported = vm.Sources[1];
                CheckConfirmation(imported);
                var editor = ControlAutomationPeer.CreatePeerForElement(page.Editor)!;
                True(editor.GetHelpText().Contains(possible, StringComparison.Ordinal), "editor describes the possible outline");
                var corner = imported.Docs[0].Corners.TopLeft;
                vm.MoveCorner(imported.Docs[0], 0, corner + new Pt(5, 5));
                Eq(corner + new Pt(5, 5), imported.Docs[0].Corners.TopLeft, "the imported suggestion can be adjusted");
                CheckConfirmed(imported);
                True(captured.Docs[0].NeedsCornerConfirmation, "editing one document leaves the other suggestion pending");

                vm.Select(captured);
                True(editor.GetHelpText().Contains(possible, StringComparison.Ordinal), "selecting a pending suggestion restores its help");
                Click(Named<Button>(page, CameraNames.Rectify));
                Pump(() => captured.Docs[0].UpToDate && !vm.Busy);
                vm.SetView(RestoreViewKind.Frame);
                CheckConfirmed(captured);

                void CheckConfirmation(RestoreSource source)
                {
                    True(!source.NoneFound && source.Docs.Single().NeedsCornerConfirmation, "source keeps its possible outline");
                    True(vm.Status.Contains(possible, StringComparison.Ordinal), "import asks the user to check the corners");
                    True(SourceLabel(source).Contains(confirmation, StringComparison.Ordinal), "source row prompts for confirmation");
                }

                void CheckConfirmed(RestoreSource source)
                {
                    True(!source.Docs.Single().NeedsCornerConfirmation, "the document is confirmed");
                    True(!SourceLabel(source).Contains(confirmation, StringComparison.Ordinal), "the source row drops the confirmation prompt");
                    Eq(ShellText.Get(language, "restore.hint"), editor.GetHelpText(), "the editor help drops the confirmation prompt");
                }

                string SourceLabel(RestoreSource source) => ((TextBlock)Named<ListBox>(page, CameraNames.Sources).Items
                    .OfType<ListBoxItem>().Single(item => item.Tag == source).Content!).Text!;
            }
            finally { Close(window, shell); }
            Pump(() => CameraReleased(camera.Source));
        }
        var pdf = new CameraFixturePdf(image);
        string Text(string key) => ShellText.Get(ShellText.En, key);
        using var restore = new RestoreViewModel(Text, () => pdf, () => null, cameraTempRoot: NewDir("camera-temp"));
        Wait(restore.ImportPdf("fixture.pdf"));
        Eq(2, restore.Sources.Count, "both rendered PDF pages are loaded");
        True(restore.Sources[0].Docs.Single().NeedsCornerConfirmation &&
            restore.Status.Contains(Text("restore.outline.possible"), StringComparison.Ordinal),
            "PDF import asks the user to check the suggested corners");
        var blank = restore.Sources[1];
        Eq(0, DocumentDetector.Detect(blank.Image).Count, "the textured PDF page has zero strict or guessed documents");
        True(blank.NoneFound && !blank.Docs.Single().NeedsCornerConfirmation, "PDF page with no outline uses the full image");
        Eq(DocumentDetector.FullFrame(blank.Image.Width, blank.Image.Height), blank.Docs[0].Corners, "textured PDF page full-frame corners");
        Console.WriteLine("  T176 suggested outline: yellow dashed, capture corners match, editing and rectifying clear both prompts in both languages, textured PDF page returns zero outlines");
    }

    private sealed class CameraFixturePdf(RgbaImage photo) : IPdfEngine
    {
        public PdfFacts Inspect(string pdfPath) =>
            new("", false, false, 2, [new(photo.Width * 0.36, photo.Height * 0.36, 0), new(115.2, 86.4, 0)]);

        public RenderedPage Render(string pdfPath, int page, int width, int height)
        {
            if (page == 1) return new(width, height, width * 4, CameraTestBackground(width, height).Data);
            var bgra = (byte[])photo.Data.Clone();
            for (int i = 0; i < bgra.Length; i += 4)
                (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
            return new(photo.Width, photo.Height, photo.Width * 4, bgra);
        }
    }

    private static RgbaImage CameraTestBackground(int width, int height)
    {
        var image = new RgbaImage(width, height);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int shade = 210 + 20 * x / width + 24 * y / height;
            bool rule = y % (height / 5) == height / 10 || x == width / 3 || x == 2 * width / 3;
            if (rule) shade -= 28;
            int offset = (y * width + x) * 4;
            image.Data[offset] = image.Data[offset + 1] = image.Data[offset + 2] = (byte)shade;
            image.Data[offset + 3] = 255;
        }
        return image;
    }

    private static void CameraOutlineSurvivesMisses()
    {
        var camera = new MovingCamera();
        var (window, shell, page) = OpenCameraPage(camera);
        var vm = page.ViewModel;
        try
        {
            ShowCamera(page);
            var outline = Named<RestorePage.CameraOutline>(page, CameraNames.CameraOutline);
            Pump(() => outline.DrawnCorners.Count > 0);
            var original = outline.Detection!.Frame;
            var blank = new RgbaImage(original.Image.Width, original.Image.Height);
            Array.Fill(blank.Data, (byte)255);
            var previousFrame = original;
            for (int n = 0; n < 2; n++)
            {
                var previousCorners = outline.DrawnCorners;
                var shifted = camera.Advance(previousFrame.Time + Cameras.DetectEvery, shift: 8);
                True(shifted.Sequence > previousFrame.Sequence && shifted.Time > previousFrame.Time, "camera frame sequence and time advance");
                Pump(() => outline.Detection?.Frame == shifted);
                Eq(previousCorners.Count, outline.DrawnCorners.Count, "a small move keeps every outline");
                foreach (var (before, detected, drawn) in previousCorners.Zip(outline.Detection!.Documents, outline.DrawnCorners))
                    foreach (var (a, b, c) in before.Corners.Zip(detected.Corners.Corners, drawn.Corners))
                        True(Pt.Distance((a + b) * 0.5, c) < 0.01, "visible corners average successive small movements");
                previousFrame = shifted;
            }

            Click(Named<Button>(page, CameraNames.CameraCapture));
            Pump(() => vm.Sources.Count == 1 && !vm.Busy);
            foreach (var (doc, shown) in vm.Sources[0].Docs.Zip(outline.Detection!.Documents))
                True(ReferenceEquals(doc.Corners, shown.Corners), "an averaged overlay imports the original corners");

            for (int n = 1; n <= 6; n++)
            {
                var image = n % 3 == 0 ? blank : original.Image;
                var frame = camera.Publish(image);
                Pump(() =>
                {
                    True(outline.DrawnCorners.Count > 0, "intermittent misses never erase the visible outline");
                    return vm.CameraLastDetection?.Frame == frame;
                });
                Eq(n % 3 == 0, vm.CameraLastDetection!.Documents.Count == 0, "every third test frame has no document");
            }
            // Start with a newly detected page, then send a continuous run of blank frames.
            var valid = camera.Publish(original.Image);
            Pump(() => outline.Detection?.Frame == valid);
            var moved = camera.Advance(valid.Time + Cameras.DetectEvery, shift: 8);
            Pump(() => outline.Detection?.Frame == moved);
            var missing = camera.Publish(blank);
            Pump(() => vm.CameraLastDetection?.Frame == missing);
            var misses = Stopwatch.StartNew();
            var retained = outline.DrawnCorners;
            True(retained.Zip(outline.Detection!.Documents).Any(pair => pair.First != pair.Second.Corners),
                "missing frame leaves a smoothed outline distinct from the original detector corners");
            Click(Named<Button>(page, CameraNames.CameraCapture));
            Pump(() => vm.Sources.Count == 2 && !vm.Busy);
            var photo = vm.Sources[1];
            True(photo.Image.Data.AsSpan().SequenceEqual(missing.Image.Data), "capture keeps the missed frame's pixels");
            True(!photo.NoneFound, "a miss imports the visible document outline");
            Eq(retained.Count, photo.Docs.Count, "capture includes every retained outline");
            foreach (var (doc, shown) in photo.Docs.Zip(retained))
                Eq(shown, doc.Corners, "capture imports the exact displayed corners on a miss");
            True(vm.Status.Contains(ShellText.Get(ShellText.Zh, "restore.camera.reusedOutline"), StringComparison.Ordinal),
                "status asks users to check the reused corners");
            for (int n = 1; n <= 3; n++)
            {
                Pump(() => misses.Elapsed >= Cameras.DetectEvery * n);
                var nextMiss = camera.Publish(blank);
                Pump(() => vm.CameraLastDetection?.Frame == nextMiss);
                Eq(0, vm.CameraLastDetection!.Documents.Count, "each consecutive blank frame is detected as a miss");
                True(outline.DrawnCorners.Count > 0, "continued misses keep the outline during the hold");
            }
            Pump(() =>
            {
                True(outline.DrawnCorners.Count > 0, "outline remains during the first part of the continuous miss");
                return misses.Elapsed >= TimeSpan.FromMilliseconds(850);
            });
            var finalMiss = camera.Publish(blank);
            Pump(() => misses.Elapsed >= TimeSpan.FromMilliseconds(1200) && vm.CameraLastDetection?.Frame == finalMiss);
            Eq(0, outline.DrawnCorners.Count, "outline clears after a continuous 1.2-second miss");
            Click(Named<Button>(page, CameraNames.CameraCapture));
            Pump(() => vm.Sources.Count == 3 && !vm.Busy);
            True(vm.Sources[2].NoneFound, "capture after expiry does not reuse an old outline");
            Console.WriteLine("  T176 consecutive frames: small shifts smooth, intermittent misses retain, sustained misses expire");
        }
        finally { Close(window, shell); }
        Pump(() => CameraReleased(camera.Source));
    }

    private static void CameraMaximumCaptureFallback()
    {
        var camera = new MaximumRefusingCamera();
        var (window, shell, page) = OpenCameraPage(camera);
        var vm = page.ViewModel;
        int importDetections = 0;
        vm.DetectImportedDocuments = (image, cancel) =>
        {
            Interlocked.Increment(ref importDetections);
            return DocumentDetector.Detect(image, cancel);
        };
        try
        {
            ShowCamera(page);
            var outline = Named<RestorePage.CameraOutline>(page, CameraNames.CameraOutline);
            var capture = Named<Button>(page, CameraNames.CameraCapture);
            Pump(() => outline.Detection is { Documents.Count: > 0 });
            var detected = outline.Detection!;
            Click(capture);
            Pump(() => vm.Sources.Count == 1 && !vm.Busy && vm.CameraLatest is not null);
            var source = vm.Sources[0];
            True(source.Image.Data.AsSpan().SequenceEqual(detected.Frame.Image.Data), "failed maximum capture uses the original preview pixels");
            Eq(0, Volatile.Read(ref importDetections), "fallback reuses the preview frame's recent detection");
            Eq(detected.Documents.Count, source.Docs.Count, "fallback imports all detected documents");
            foreach (var (doc, match) in source.Docs.Zip(detected.Documents))
                True(ReferenceEquals(doc.Corners, match.Corners), "fallback imports the preview frame's original corners");
            True(vm.Status.Contains(ShellText.Get(ShellText.Zh, "restore.camera.captureFallback"), StringComparison.Ordinal),
                "status announces the resolution fallback");
            Eq(1, camera.Source.OpenSessions, "preview resumes after maximum-resolution failure");
            Eq(MaximumRefusingCamera.ResumedSize, vm.CameraSession!.Size, "fake camera reopens at a different size");
            Eq(vm.CameraSession.Size, (CameraSize)Named<ComboBox>(page, CameraNames.CameraSize).SelectedItem!,
                "the size menu follows the negotiated size even when it differs from the requested size");

            Pump(() => outline.Detection is { Documents.Count: > 0 });
            var blank = new RgbaImage(vm.CameraSession.Size.Width, vm.CameraSession.Size.Height);
            Array.Fill(blank.Data, (byte)255);
            var missing = camera.Publish(blank);
            Pump(() => vm.CameraLastDetection?.Frame == missing);
            var drawn = outline.DrawnCorners;
            Click(capture);
            Pump(() => vm.Sources.Count == 2 && !vm.Busy && vm.CameraLatest is not null);
            var missed = vm.Sources[1];
            True(missed.Image.Data.AsSpan().SequenceEqual(missing.Image.Data), "failed maximum capture saves the missed preview frame");
            Eq(1, Volatile.Read(ref importDetections), "fallback detects the missed preview frame once");
            True(drawn.Count > 0 && !missed.NoneFound, "fallback with a miss reuses the visible outline");
            Eq(drawn.Count, missed.Docs.Count, "fallback with a miss imports all displayed documents");
            foreach (var (doc, shown) in missed.Docs.Zip(drawn))
                Eq(shown, doc.Corners, "fallback on a miss imports the exact displayed corners");
            True(vm.Status.Contains(ShellText.Get(ShellText.Zh, "restore.camera.reusedOutline"), StringComparison.Ordinal),
                "fallback on a miss asks the user to check the corners");
        }
        finally { Close(window, shell); }
        Pump(() => CameraReleased(camera.Source));
    }

    private sealed class MaximumRefusingCamera : ICamera
    {
        internal static readonly CameraSize MaximumSize = new(1280, 720);
        internal static readonly CameraSize InitialSize = new(640, 480);
        internal static readonly CameraSize ResumedSize = new(960, 540);
        private readonly MovingCamera _moving = new();
        internal MaximumRefusingCamera() => Source.Offered = [MaximumSize, ResumedSize, InitialSize];
        internal FakeCamera Source => _moving.Source;
        internal CameraFrame Publish(RgbaImage image) => _moving.Publish(image);
        public IReadOnlyList<CameraDevice> Devices() => Source.Devices();
        public IReadOnlyList<CameraSize> Sizes(CameraDevice device) => Source.Sizes(device);
        public ICameraSession Open(CameraDevice device, CameraSize? size, CancellationToken cancel = default) =>
            size == MaximumSize ? throw new CameraException("CAMERA_FORMAT") :
            _moving.Open(device, size is null ? InitialSize : ResumedSize, cancel);
    }

    private static void CaptureWithMovingDocuments()
    {
        var camera = new MovingCamera();
        var (window, shell, page) = OpenCameraPage(camera);
        var vm = page.ViewModel;
        int importDetections = 0;
        vm.DetectImportedDocuments = (image, cancel) =>
        {
            Interlocked.Increment(ref importDetections);
            return DocumentDetector.Detect(image, cancel);
        };
        try
        {
            ShowCamera(page);
            var outline = Named<RestorePage.CameraOutline>(page, CameraNames.CameraOutline);
            var capture = Named<Button>(page, CameraNames.CameraCapture);
            Pump(() => outline.Detection is { Documents.Count: > 0 });
            var displayed = outline.Detection!;
            var newer = camera.Advance(displayed.Frame.Time + Cameras.DetectEvery * 2);
            True(newer.Sequence > displayed.Frame.Sequence &&
                !newer.Image.Data.AsSpan().SequenceEqual(displayed.Frame.Image.Data), "latest frame shows shifted documents");
            Click(capture);
            Pump(() => vm.Sources.Count == 1 && !vm.Busy);

            var photo = vm.Sources[0];
            True(photo.Image.Data.AsSpan().SequenceEqual(displayed.Frame.Image.Data), "capture saves the displayed detection frame");
            Eq(0, Volatile.Read(ref importDetections), "capture with a fresh outline does not run detection again");
            Eq(displayed.Documents.Count, photo.Docs.Count, "capture includes all displayed outlines");
            foreach (var (doc, shown) in photo.Docs.Zip(displayed.Documents))
            {
                True(ReferenceEquals(doc.Corners, shown.Corners), "capture reuses the detector's original corners without another detection");
                foreach (var (a, b) in doc.Corners.Corners.Zip(shown.Corners.Corners))
                    True(Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2)) <= 1, "capture matches the displayed corner within 1 px");
            }

            var stale = outline.Detection!;
            var latest = camera.Advance(stale.Frame.Time + Cameras.DetectEvery * 2 + TimeSpan.FromMilliseconds(1));
            Click(capture);
            Pump(() => vm.Sources.Count == 2 && !vm.Busy);
            True(vm.Sources[1].Image.Data.AsSpan().SequenceEqual(latest.Image.Data), "capture uses latest pixels once the displayed detection is stale");
            Eq(1, Volatile.Read(ref importDetections), "capture with a stale outline detects the latest frame once");
        }
        finally { Close(window, shell); }
        Pump(() => CameraReleased(camera.Source));
    }

    // Drive Latest explicitly so no dispatcher turn can replace the visible outline between a new frame and the click.
    private sealed class MovingCamera(RgbaImage? image = null) : ICamera
    {
        internal FakeCamera Source { get; } = image is null ? new() { Seed = 4 } :
            new() { Offered = [new(image.Width, image.Height)], Fps = 1 };
        private MovingSession? _session;

        public IReadOnlyList<CameraDevice> Devices() => Source.Devices();
        public IReadOnlyList<CameraSize> Sizes(CameraDevice device) => Source.Sizes(device);
        public ICameraSession Open(CameraDevice device, CameraSize? size, CancellationToken cancel = default) =>
            _session = new MovingSession(Source.Open(device, image is null ? size : size ?? Source.Offered[0], cancel), image);
        internal CameraFrame Advance(TimeSpan time, int shift = 24) => _session!.Advance(time, shift);
        internal CameraFrame Publish(RgbaImage image) => _session!.Publish(image, _session.Latest!.Time + Cameras.DetectEvery);
        internal CameraFrame Publish(RgbaImage image, TimeSpan step) => _session!.Publish(image, _session.Latest!.Time + step);

        private sealed class MovingSession(ICameraSession source, RgbaImage? image) : ICameraSession
        {
            private CameraFrame? _frame;
            public CameraDevice Device => source.Device;
            public CameraSize Size => source.Size;
            public bool IsRunning => source.IsRunning;
            public CameraFrame? Latest
            {
                get
                {
                    if (!source.IsRunning) return null;
                    if (Volatile.Read(ref _frame) is null && source.Latest is { } first)
                        Interlocked.CompareExchange(ref _frame, image is null ? first : first with { Image = image }, null);
                    return Volatile.Read(ref _frame);
                }
            }
            public event Action<CameraFrame>? FrameArrived { add { } remove { } }
            public event Action<CameraException>? Failed { add => source.Failed += value; remove => source.Failed -= value; }
            public void Dispose() => source.Dispose();

            internal CameraFrame Advance(TimeSpan time, int shift)
            {
                var previous = Latest!;
                var image = new RgbaImage(previous.Image.Width, previous.Image.Height);
                int shiftBytes = shift * 4;
                int rowBytes = image.Width * 4;
                for (int y = 0; y < image.Height; y++)
                {
                    var row = previous.Image.Data.AsSpan(y * rowBytes, rowBytes);
                    var shifted = image.Data.AsSpan(y * rowBytes, rowBytes);
                    row[..^shiftBytes].CopyTo(shifted[shiftBytes..]);
                    row[^shiftBytes..].CopyTo(shifted);
                }
                return Publish(image, time);
            }

            internal CameraFrame Publish(RgbaImage image, TimeSpan time)
            {
                var previous = Latest!;
                if (time <= previous.Time) throw new ArgumentOutOfRangeException(nameof(time), "Camera frame time must advance.");
                var frame = new CameraFrame(image, previous.Sequence + 1, time);
                Volatile.Write(ref _frame, frame);
                return frame;
            }
        }
    }

    private static void T177CameraErrors()
    {
        if (OperatingSystem.IsWindows())
        {
            Eq(new CameraSize(2560, 1440), MediaFoundationCamera.SelectDefaultSize([new(3840, 2160), new(2560, 1440)]),
                "selects the smallest native size when all sizes exceed the default limit");
            Eq(new CameraSize(1920, 1080), MediaFoundationCamera.SelectDefaultSize([new(1280, 720), new(3840, 2160), new(1920, 1080)]),
                "still prefers the largest size that fits within the default limit");
        }
        foreach (string language in new[] { ShellText.Zh, ShellText.En })
        {
            var camera = new FakeCamera { Offered = [new(640, 480)] };
            var (window, shell, page) = OpenCameraPage(camera, language);
            var vm = page.ViewModel;
            try
            {
                var status = Named<TextBlock>(page, CameraNames.StatusText);
                var cases = CameraException.Codes.Where(code => code != "CAMERA_LOST").Select(code => (Code: code, Scenario: "open"))
                    .Concat([("CAMERA_NONE", "empty"), ("CAMERA_LOST", "disconnect")]);
                foreach (var (code, scenario) in cases)
                {
                    camera.RefuseWith = scenario == "open" ? code : null;
                    camera.List = scenario == "empty" ? [] : [new("fake:0", "Fake camera")];
                    camera.LoseAfter = scenario == "disconnect" ? 5 : null;
                    string messageKey = "restore.camera." + code;
                    string message = ShellText.Get(language, messageKey);
                    string other = ShellText.Get(language == ShellText.En ? ShellText.Zh : ShellText.En, messageKey);
                    True(message != messageKey && message != other, $"localized strings for {code}");
                    Click(Named<Button>(page, CameraNames.CameraOpen));
                    Pump(() => status.Text == message && CameraReleased(camera));
                    True(!vm.CameraPanelOpen && !Named<Image>(page, CameraNames.CameraPreview).IsEffectivelyVisible,
                        $"{language} {scenario} {code}: failed panel closes");

                    camera.RefuseWith = null;
                    camera.LoseAfter = null;
                    camera.List = [new("fake:0", "Fake camera")];
                    ShowCamera(page);
                    Click(Named<Button>(page, CameraNames.CameraClose));
                    Pump(() => CameraReleased(camera));
                }
            }
            finally { Close(window, shell); }
        }
    }

    private static void T178CameraLifetime()
    {
        foreach (string action in new[] { "mode", "window", "dispose" })
        {
            var camera = new FakeCamera { Offered = [new(640, 480)] };
            var (window, shell, page) = OpenCameraPage(camera);
            try
            {
                ShowCamera(page);
                switch (action)
                {
                    case "mode": shell.Navigate("home"); break;
                    case "window": window.Close(); break;
                    case "dispose": page.ViewModel.Dispose(); break;
                }
                Pump(() => CameraReleased(camera) && !page.ViewModel.CameraPanelOpen);
            }
            finally { Close(window, shell); }
        }

        var cycling = new FakeCamera { Offered = [new(640, 480)] };
        var (host, owner, restore) = OpenCameraPage(cycling);
        try
        {
            for (int i = 0; i < 20; i++)
            {
                ShowCamera(restore);
                Click(Named<Button>(restore, CameraNames.CameraClose));
                Pump(() => CameraReleased(cycling) && restore.ViewModel.CameraLatest is null);
            }
            Eq(20, cycling.Opened, "all 20 cycles really opened");
            cycling.OpenDelay = TimeSpan.FromSeconds(3);
            Click(Named<Button>(restore, CameraNames.CameraOpen));
            Pump(() => restore.ViewModel.CameraOpening);
            var watch = Stopwatch.StartNew();
            Press(host, InputKey.Escape, PhysicalKey.Escape);
            Pump(() => !restore.ViewModel.CameraPanelOpen && CameraReleased(cycling), 1);
            True(watch.Elapsed < TimeSpan.FromSeconds(1), "Escape closes during OpenDelay within one second");
            cycling.OpenDelay = TimeSpan.Zero;
            ShowCamera(restore);
            Eq(21, cycling.Opened, "cancelled opening never started a session and reopening works");
        }
        finally { Close(host, owner); }
        Pump(() => CameraReleased(cycling));
        CameraCaptureSurvivesPreviewCancellation(useEscape: true);
        CameraCaptureSurvivesPreviewCancellation(useEscape: false);
    }

    private static void CameraCaptureSurvivesPreviewCancellation(bool useEscape)
    {
        var camera = new PreviewReopeningCamera();
        var (window, shell, page) = OpenCameraPage(camera);
        var vm = page.ViewModel;
        try
        {
            ShowCamera(page);
            Click(Named<Button>(page, CameraNames.CameraCapture));
            Pump(() => camera.Reopening.IsCompleted);
            True(vm.Busy && vm.CameraOpening && vm.Sources.Count == 0,
                "the maximum frame is ready while the capture waits for preview to reopen");
            if (useEscape) Press(window, InputKey.Escape, PhysicalKey.Escape);
            else
            {
                var rail = Named<ActionRail>(page, CameraNames.Rail);
                Pump(() => rail.Busy is not null, 5);
                var cancel = Named<Button>(page, CameraNames.Cancel);
                MouseClick(window, cancel);
            }
            True(!vm.CameraPanelOpen, "the cancellation action closes the preview immediately");
            Pump(() => vm.Sources.Count == 1 && !vm.Busy && !vm.CameraPanelOpen && CameraReleased(camera.Source));
            var photo = vm.Sources[0];
            Eq(PreviewReopeningCamera.MaximumSize, new CameraSize(photo.Image.Width, photo.Image.Height),
                "cancelling the preview preserves the maximum frame already taken");
            True(File.Exists(Path.Combine(vm.CameraWorkingDirectory!, photo.Name)), "cancelling the preview still saves the PNG");
            Eq(2, camera.Source.Opened, "only the original preview and maximum capture opened sessions");
            True(!Named<Image>(page, CameraNames.CameraPreview).IsEffectivelyVisible, "cancelling keeps the preview hidden");
        }
        finally { Close(window, shell); }
        Pump(() => CameraReleased(camera.Source));
    }

    private sealed class PreviewReopeningCamera : ICamera
    {
        internal static readonly CameraSize MaximumSize = new(1280, 720);
        private static readonly CameraSize PreviewSize = new(640, 480);
        private readonly TaskCompletionSource _reopening = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Reopening => _reopening.Task;
        internal FakeCamera Source { get; } = new() { Offered = [MaximumSize, PreviewSize] };
        public IReadOnlyList<CameraDevice> Devices() => Source.Devices();
        public IReadOnlyList<CameraSize> Sizes(CameraDevice device) => Source.Sizes(device);
        public ICameraSession Open(CameraDevice device, CameraSize? size, CancellationToken cancel = default)
        {
            if (size == PreviewSize)
            {
                _reopening.SetResult();
                cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                cancel.ThrowIfCancellationRequested();
                throw new CameraException("CAMERA_FAILED", "test did not cancel preview reopen");
            }
            return Source.Open(device, size ?? PreviewSize, cancel);
        }
    }

    private static void T179CameraPerformance()
    {
        var runs = new List<(double Gap, int Preview, int Detect, double? DetectionMs, double Delay,
            int Gen2, double GcPauseMs, double PreviewUiMs)>();
        for (int round = 0; round < 5; round++)
        {
            var camera = new FakeCamera { Fps = 30, Offered = [new(1920, 1080)] };
            var (window, shell, page) = OpenCameraPage(camera);
            try
            {
                ShowCamera(page);
                var outline = Named<RestorePage.CameraOutline>(page, CameraNames.CameraOutline);
                var durations = new List<double>();
                page.ViewModel.SetCameraAuto(true);
                var previous = outline.Detection;
                int initialFrames = page.CameraPreviewUpdates;
                int gen2 = GC.CollectionCount(2);
                var gcPause = GC.GetTotalPauseDuration();
                var heartbeat = new RestoreHeartbeat();
                var elapsed = Stopwatch.StartNew();
                Pump(() =>
                {
                    var detection = outline.Detection;
                    if (detection is not null && !ReferenceEquals(detection, previous))
                    {
                        previous = detection;
                        durations.Add(detection.Duration.TotalMilliseconds);
                    }
                    return elapsed.Elapsed >= TimeSpan.FromSeconds(5);
                }, 15);
                var timing = heartbeat.Stop();
                int displayed = page.CameraPreviewUpdates - initialFrames;
                double? detectMs = durations.Count == 0 ? null : Median(durations);
                int gen2Delta = GC.CollectionCount(2) - gen2;
                double gcPauseMs = (GC.GetTotalPauseDuration() - gcPause).TotalMilliseconds;
                double previewUiMs = page.CameraPreviewLongestUpdate.TotalMilliseconds;
                runs.Add((timing.Gap, displayed, durations.Count, detectMs, timing.Delay, gen2Delta, gcPauseMs, previewUiMs));
                Console.WriteLine($"camera run {round + 1}: gap {timing.Gap:0.0} ms, preview {displayed}, detection {durations.Count}, " +
                    $"median detection {(detectMs is double ms ? $"{ms:0.0} ms" : "NOT_RUN")}, " +
                    $"heartbeat queue {timing.Delay:0.0} ms, Gen2 {gen2Delta}, GC pause {gcPauseMs:0.0} ms, longest UI preview {previewUiMs:0.0} ms");
            }
            finally { Close(window, shell); }
            Pump(() => CameraReleased(camera));
        }

        double gap = Median(runs.Select(run => run.Gap));
        double preview = Median(runs.Select(run => (double)run.Preview));
        double detections = Median(runs.Select(run => (double)run.Detect));
        double? detector = runs.All(run => run.DetectionMs.HasValue)
            ? Median(runs.Select(run => run.DetectionMs.GetValueOrDefault())) : null;
        Console.WriteLine($"camera five-run medians: gap {gap:0.0} ms, preview {preview:0}, detection {detections:0}, detector {detector:0.0} ms");
        Measurements["camera_preview_5s"] = new { gap_ms = gap, preview_frames = preview, detection_count = detections, detector_ms = detector,
            rounds = runs.Select(r => new { gap_ms = r.Gap, preview_frames = r.Preview, detection_count = r.Detect, detector_ms = r.DetectionMs,
                heartbeat_queue_ms = r.Delay, gen2_collections = r.Gen2, gc_pause_ms = r.GcPauseMs, longest_ui_preview_ms = r.PreviewUiMs }).ToArray() };
        // User decision 2026-11-24 ("改量鏡頭成本"): the headless harness alone shows ~100 ms heartbeat gaps here, so the
        // heartbeat keeps the project gate (< 1.5 s, as every other heartbeat test) and the camera's own cost is checked
        // strictly: the longest UI-thread preview update < 16 ms in every run, GC pause per 5 s run (median) < 200 ms.
        True(runs.All(run => run.Gap < 1500 && run.Delay < 1500), "every run: heartbeat gap and dispatcher delay < 1.5 s");
        True(runs.All(run => run.PreviewUiMs < 16), "every run: longest UI-thread preview update < 16 ms");
        True(Median(runs.Select(run => run.GcPauseMs)) < 200, "five-run median GC pause per 5 s < 200 ms");
        True(preview >= 60 && detections >= 15, "five-run medians: at least 60 previews and at least 15 detections");
        True(detector < 150, "five-run median detection duration is below 150 ms");

        static double Median(IEnumerable<double> values)
        {
            var sorted = values.Order().ToArray();
            return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
        }
    }

    private static void T180CameraAccessibility()
    {
        foreach (string language in new[] { ShellText.Zh, ShellText.En })
        foreach (var (width, height) in new[] { (1024, 768), (1280, 820) })
        {
            var camera = new FakeCamera { Offered = [new(640, 480)] };
            var (window, shell, page) = OpenCameraPage(camera, language, width, height);
            var vm = page.ViewModel;
            try
            {
                var open = Named<Button>(page, CameraNames.CameraOpen);
                var capture = Named<Button>(page, CameraNames.CameraCapture);
                var close = Named<Button>(page, CameraNames.CameraClose);
                var device = Named<ComboBox>(page, CameraNames.CameraDevice);
                var size = Named<ComboBox>(page, CameraNames.CameraSize);
                var preview = Named<Image>(page, CameraNames.CameraPreview);
                string T(string key) => ShellText.Get(language, "restore.camera." + key);
                foreach (var (control, key) in new (Control, string)[]
                    { (open, "open"), (capture, "capture"), (close, "close"), (device, "device"), (size, "size"), (preview, "preview") })
                    Eq(T(key), ControlAutomationPeer.CreatePeerForElement(control)!.GetName(), $"camera {key} accessible name");
                var status = Named<RestoreStatusRegion>(page, CameraNames.StatusText);
                var peer = ControlAutomationPeer.CreatePeerForElement(status)!;
                Eq(AutomationLiveSetting.Polite, peer.GetLiveSetting(), "polite announcements");
                var messages = new List<string>();
                peer.PropertyChanged += (_, e) =>
                {
                    if (e.Property == AutomationElementIdentifiers.NameProperty && e.NewValue is string message) messages.Add(message);
                };

                AssertFits(open);
                open.Focus(NavigationMethod.Tab);
                Press(window, InputKey.Enter, PhysicalKey.Enter);
                Pump(() => preview.Source is not null && capture.IsEnabled);
                foreach (var control in new Control[] { device, size, capture, close, preview, status }) AssertFits(control);
                True(device.Focus(NavigationMethod.Tab), "device selector receives focus");
                Press(window, InputKey.Tab, PhysicalKey.Tab);
                Eq(size, Focused(window), "Tab from device goes to resolution");
                Press(window, InputKey.Tab, PhysicalKey.Tab);
                Eq(capture, Focused(window), "Tab from resolution goes to capture");
                Press(window, InputKey.Tab, PhysicalKey.Tab);
                Eq(close, Focused(window), "Tab from capture goes to close");
                Press(window, InputKey.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
                Eq(capture, Focused(window), "Shift+Tab returns to capture");
                Press(window, InputKey.Enter, PhysicalKey.Enter);
                Pump(() => vm.Sources.Count == 1 && !vm.Busy);
                Press(window, InputKey.Escape, PhysicalKey.Escape);
                Pump(() => !vm.CameraPanelOpen && CameraReleased(camera));
                True(messages.Contains(T("opening")) && messages.Contains(T("opened")) && messages.Contains(T("closed")) &&
                    messages.Any(m => m.Contains(T("captured"), StringComparison.Ordinal)), "opening, open, capture and close are announced");
                camera.RefuseWith = "CAMERA_DENIED";
                open.Focus(NavigationMethod.Tab);
                Press(window, InputKey.Enter, PhysicalKey.Enter);
                Pump(() => messages.Contains(T("CAMERA_DENIED")));
                True(!vm.CameraPanelOpen && CameraReleased(camera), "error announcement leaves the panel closed");

                void AssertFits(Control control)
                {
                    var origin = control.TranslatePoint(default, window);
                    True(control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                        origin is { } p && p.X >= -1 && p.Y >= -1 && p.X + control.Bounds.Width <= window.Bounds.Width + 1 &&
                        p.Y + control.Bounds.Height <= window.Bounds.Height + 1,
                        $"{language} {width}×{height}: {control.Name} fits in the window");
                }
            }
            finally { Close(window, shell); }
        }
    }

    private static int RunCameraSmoke()
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine("NOT_RUN T181-camera-hardware (Media Foundation requires Windows)");
            return 0;
        }
        try { return CameraSmokeWindows(); }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL T181-camera-hardware: {ex}");
            return 1;
        }
    }

    [SupportedOSPlatform("windows")]
    private static int CameraSmokeWindows()
    {
        var camera = new MediaFoundationCamera();
        var devices = camera.Devices();
        if (devices.Count == 0)
        {
            Console.WriteLine("NOT_RUN T181-camera-hardware (no camera found)");
            return 0;
        }
        foreach (var item in devices) Console.WriteLine($"camera device: {item.Name}");
        var device = devices[0];
        var sizes = camera.Sizes(device);
        Console.WriteLine($"offered by {device.Name}: {string.Join(", ", sizes)}");
        var times = new List<TimeSpan>();
        using var ready = new ManualResetEventSlim();
        var firstFrame = Stopwatch.StartNew();
        using (var session = camera.Open(device, null))
        {
            firstFrame.Stop();
            long last = 0;
            CameraException? failure = null;
            void Collect(CameraFrame frame)
            {
                lock (times)
                {
                    if (frame.Sequence <= last || times.Count >= 30) return;
                    last = frame.Sequence;
                    times.Add(frame.Time);
                    if (times.Count == 30) ready.Set();
                }
            }
            void Failed(CameraException error) { lock (times) { failure = error; ready.Set(); } }
            session.FrameArrived += Collect;
            session.Failed += Failed;
            try
            {
                if (session.Latest is { } first) Collect(first);
                True(ready.Wait(TimeSpan.FromSeconds(15)), "camera delivers 30 frames within 15 s");
                lock (times)
                {
                    if (failure is not null) throw failure;
                    Console.WriteLine($"{device.Name}, {session.Size}: first frame {firstFrame.Elapsed.TotalMilliseconds:0.0} ms; " +
                        $"30 frames, mean interval {(times[29] - times[0]).TotalMilliseconds / 29:0.0} ms");
                }
            }
            finally
            {
                session.FrameArrived -= Collect;
                session.Failed -= Failed;
            }
        }
        using (var reopened = camera.Open(device, null))
        {
            True(reopened.Latest is not null, "reopened camera has a frame");
            Console.WriteLine($"reopened {device.Name}, {reopened.Size}: first frame {reopened.Latest!.Time.TotalMilliseconds:0.0} ms");
        }
        var maximum = sizes.MaxBy(s => (long)s.Width * s.Height);
        var capture = Stopwatch.StartNew();
        using (var highest = camera.Open(device, maximum))
        {
            var frame = RestoreViewModel.WaitForCameraFrame(highest, CancellationToken.None);
            True(frame is not null && frame.Image.Width == maximum.Width && frame.Image.Height == maximum.Height,
                "one frame captured at the largest advertised size");
            Console.WriteLine($"maximum-resolution capture {maximum}: {capture.Elapsed.TotalMilliseconds:0.0} ms (open to first frame)");
        }
        Console.WriteLine("AUTOMATED_PASS_ONLY T181-camera-hardware");
        return 0;
    }
}
