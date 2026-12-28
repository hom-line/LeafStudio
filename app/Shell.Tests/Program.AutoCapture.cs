using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Imaging.Camera;
using DuplexScanPDF.Shell.UI.Restore;
using CameraNames = DuplexScanPDF.Shell.UI.Restore.RestorePage.Names;
using InputKey = Avalonia.Input.Key;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static void T182CameraAutoCapture()
    {
        var fixture = new AutoCameraFixture(1920, 1080);
        fixture.Camera.Source.Offered = [new(2304, 1296), new(1920, 1080)];
        var (window, shell, page) = OpenCameraPage(fixture.Camera);
        var vm = page.ViewModel;
        fixture.Attach(vm);
        try
        {
            ShowCamera(page);
            var toggle = Named<CheckBox>(page, CameraNames.CameraAuto);
            True(toggle.IsChecked == false && !vm.CameraAutoEnabled, "autocapture starts off");
            Eq(200, vm.CameraAutoLimit, "default camera session limit");
            fixture.Send(vm, fixture.First, 5, 500);
            Eq(0, vm.Sources.Count, "stable page cannot capture with the switch off");
            toggle.IsChecked = true;
            var first = fixture.Send(vm, fixture.First);
            var timer = Stopwatch.StartNew();
            fixture.Send(vm, fixture.First, 3);
            var sharpest = fixture.Send(vm, fixture.Sharp);
            double best = vm.CameraLastDetection!.Sharpness;
            fixture.Send(vm, fixture.First, 5);
            Eq(0, vm.Sources.Count, "no capture before two seconds of stable frames");
            var trigger = fixture.Send(vm, fixture.First);
            double wait = timer.Elapsed.TotalSeconds;
            double other = vm.CameraLastDetection!.Sharpness;
            Pump(() => vm.Sources.Count == 1 && !vm.Busy);
            True(wait is >= 1.8 and <= 2.6 && trigger.Time - first.Time == TimeSpan.FromSeconds(2),
                $"two seconds until capture, measured {wait:0.00}s");
            True(best > other, "the earlier frame had the highest measured sharpness");
            True(vm.Sources[0].Image.Data.AsSpan().SequenceEqual(sharpest.Image.Data), "saves the sharpest preview frame");
            True(fixture.Document(fixture.Sharp).Corners != fixture.Document(fixture.First).Corners,
                "the sharpest frame has different corners from the trigger frame");
            Eq(fixture.Document(fixture.Sharp).Corners, vm.Sources[0].Docs[0].Corners, "the saved outline belongs to the chosen frame");
            Eq(1920, vm.Sources[0].Image.Width, "autocapture saves the 1080p preview");
            Eq(1, fixture.Camera.Source.Opened, "no session reopen despite a higher available size");

            var still = fixture.Send(vm, fixture.First, 13, 800);
            True(still.Time - trigger.Time >= TimeSpan.FromSeconds(10), "duplicate guard covers more than 10 seconds");
            Eq(1, vm.Sources.Count, "the same page is captured only once");
            fixture.Send(vm, fixture.Next, 5, 500);
            Pump(() => vm.Sources.Count == 2 && !vm.Busy);
            fixture.Send(vm, fixture.Empty, 2, 500);
            fixture.Send(vm, fixture.Next, 5, 500);
            Pump(() => vm.Sources.Count == 3 && !vm.Busy);
            fixture.Send(vm, fixture.Moved, 5, 500);
            Pump(() => vm.Sources.Count == 4 && !vm.Busy);

            for (int i = 0; i < 8; i++)
                fixture.Send(vm, i % 2 == 0 ? fixture.First : fixture.Jitter, 1, 500);
            fixture.Send(vm, fixture.Cut, 6, 500);
            fixture.Send(vm, fixture.Blur, 6, 500);
            Eq(4, vm.Sources.Count, "large jitter, cut and blurred pages cannot capture");
            Eq(0, vm.CameraAutoCountdown, "blur alone does not start a countdown");
            fixture.Send(vm, fixture.Guess, 5, 500);
            Pump(() => vm.Sources.Count == 5 && !vm.Busy);
            True(vm.Sources[4].Docs[0].NeedsCornerConfirmation, "a yellow capture asks to check its corners");
            foreach (string name in new[] { CameraNames.CameraDevice, CameraNames.CameraSize })
            {
                var selector = Named<ComboBox>(page, name);
                True(selector.Focus(NavigationMethod.Tab), $"{name} receives focus");
                selector.IsDropDownOpen = true;
                Pump(() => selector.IsDropDownOpen);
                Press(window, InputKey.Escape, PhysicalKey.Escape);
                True(!selector.IsDropDownOpen && vm.CameraAutoEnabled && vm.CameraPanelOpen,
                    $"Esc closes only the {name} dropdown");
            }
            Press(window, InputKey.Escape, PhysicalKey.Escape);
            True(!vm.CameraAutoEnabled && vm.CameraPanelOpen, "first Esc disables auto capture");
            Press(window, InputKey.Escape, PhysicalKey.Escape);
            True(!vm.CameraPanelOpen, "second Esc closes the camera");
            Pump(() => CameraReleased(fixture.Camera.Source));
            ShowCamera(page);
            True(toggle.IsChecked == false && !vm.CameraAutoEnabled, "reopening restores the off default");

            Measurements["t182_auto"] = new { seconds = wait, best, other,
                sources = vm.Sources.Count, same_page_seconds = (still.Time - trigger.Time).TotalSeconds,
                default_limit = vm.CameraAutoLimit, dropdowns = 2, distinct_saved_corners = true,
                preview_width = vm.Sources[0].Image.Width };
        }
        finally { Close(window, shell); }
        Pump(() => CameraReleased(fixture.Camera.Source));
        CheckAutoStability();
        CheckAutoReappearanceAndLimit();
    }

    private static void CheckAutoStability()
    {
        var fixture = new AutoCameraFixture(640, 480);
        var (window, shell, page) = OpenCameraPage(fixture.Camera);
        var vm = page.ViewModel;
        fixture.Attach(vm);
        try
        {
            ShowCamera(page);
            vm.SetCameraAuto(true);
            double step = .01 * new Pt(fixture.First.Width, fixture.First.Height).Length;
            for (int i = 0; i <= 10; i++) fixture.Send(vm, fixture.Shifted(step * i, 80));
            True(vm.Sources.Count == 0 && !vm.Busy, "1% drift every 200 ms prevents capture over two seconds");

            fixture.Send(vm, fixture.First, 3, 500);
            Eq(1, vm.CameraAutoCountdown, "one clear second has elapsed");
            var hint = Named<RestoreStatusRegion>(page, CameraNames.CameraHint);
            fixture.Send(vm, fixture.Blur, 3, 500);
            Eq(1, vm.CameraAutoCountdown, "blur holds the countdown for another 1.5 seconds");
            Pump(() => hint.Text == ShellText.Get(ShellText.Zh, "restore.camera.blurry"));
            fixture.Send(vm, fixture.First, 2, 500);
            True(vm.Sources.Count == 0 && !vm.Busy, "blur time is excluded");
            Pump(() => hint.Text == ShellText.Get(ShellText.Zh, "restore.camera.autoCountdown"));
            fixture.Send(vm, fixture.First, 1, 500);
            Pump(() => vm.Sources.Count == 1 && !vm.Busy);

            fixture.Send(vm, fixture.Empty, 2, 500);
            fixture.Send(vm, fixture.First, 3, 500);
            Eq(1, vm.CameraAutoCountdown, "one clear second before blurred movement");
            var shiftedBlur = fixture.Shifted(2 * step, 210);
            var shiftedClear = fixture.Shifted(2 * step, 80);
            fixture.Send(vm, shiftedBlur, 2, 500);
            Eq(0, vm.CameraAutoCountdown, "moving 2% during blur clears the old countdown");
            fixture.Send(vm, shiftedClear, 4, 500);
            True(vm.Sources.Count == 1 && !vm.Busy, "motion during blur requires a fresh two seconds");
            fixture.Send(vm, shiftedClear, 1, 500);
            Pump(() => vm.Sources.Count == 2 && !vm.Busy);
            Measurements["t182_stability"] = new { drift_percent = 1, drift_step_ms = 200,
                drift_seconds = 2, blur_pause_seconds = 1.5, blur_hint_shown = true,
                blur_motion_percent = 2, sources = vm.Sources.Count };
        }
        finally { Close(window, shell); }
        Pump(() => CameraReleased(fixture.Camera.Source));
    }

    private static void CheckAutoReappearanceAndLimit()
    {
        foreach (string reappears in new[] { "clear while busy", "blurred", "cut" })
        {
            var fixture = new AutoCameraFixture(640, 480);
            var (window, shell, page) = OpenCameraPage(fixture.Camera);
            var vm = page.ViewModel;
            fixture.Attach(vm);
            vm.CameraAutoLimit = 2;
            var (started, release) = HoldCameraWrite(vm);
            try
            {
                ShowCamera(page);
                var toggle = Named<CheckBox>(page, CameraNames.CameraAuto);
                var announcements = new List<string>();
                var status = Named<RestoreStatusRegion>(page, CameraNames.StatusText);
                var peer = ControlAutomationPeer.CreatePeerForElement(status)!;
                peer.PropertyChanged += (_, e) =>
                {
                    if (e.Property == AutomationElementIdentifiers.NameProperty && e.NewValue is string message)
                        announcements.Add(message);
                };
                toggle.IsChecked = true;
                fixture.Send(vm, fixture.First, 5, 500);
                Pump(() => started.IsCompleted);
                True(vm.Busy && vm.Sources.Count == 0, "the automatic photo is still being saved");
                fixture.Send(vm, fixture.Empty);
                if (reappears == "clear while busy") fixture.Send(vm, fixture.First, 1, 600);
                True(vm.Busy && vm.Sources.Count == 0, "the write remains in flight during removal");
                release.TrySetResult();
                Pump(() => vm.Sources.Count == 1 && !vm.Busy);
                if (reappears != "clear while busy")
                    fixture.Send(vm, reappears == "blurred" ? fixture.Blur : fixture.Cut, 1, 600);
                fixture.Send(vm, fixture.First, 5, 500);
                Pump(() => vm.Sources.Count == 2 && !vm.Busy);
                True(vm.CameraAutoAtLimit && !vm.CameraAutoEnabled && toggle.IsChecked == false && !toggle.IsEnabled,
                    $"{reappears}: reaching the session limit switches automatic capture off");
                string notice = ShellText.Get(ShellText.Zh, "restore.camera.autoLimit");
                True(announcements.Any(message => message.Contains(notice, StringComparison.Ordinal)),
                    $"{reappears}: the limit is announced in the status region");
                vm.SetCameraAuto(true);
                fixture.Send(vm, fixture.Next, 5, 500);
                True(vm.Sources.Count == 2 && !vm.CameraAutoEnabled && !vm.Busy, "no third capture after reaching the limit");
            }
            finally
            {
                release.TrySetResult();
                Close(window, shell);
            }
            Pump(() => CameraReleased(fixture.Camera.Source));
        }
        Measurements["t182_reappearance"] = new { absent_ms = 600, cases = 3, injected_limit = 2 };
    }

    private static (Task Started, TaskCompletionSource Release) HoldCameraWrite(RestoreViewModel vm)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var encode = vm.EncodeCameraPhoto;
        vm.EncodeCameraPhoto = (image, stream) =>
        {
            started.TrySetResult();
            if (!release.Task.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("camera write was not released");
            encode(image, stream);
        };
        return (started.Task, release);
    }

    private static void T183CameraAutoLifetime()
    {
        foreach (string action in new[] { "close", "mode", "window", "saving" })
        {
            var fixture = new AutoCameraFixture(1280, 720);
            var (window, shell, page) = OpenCameraPage(fixture.Camera);
            var vm = page.ViewModel;
            fixture.Attach(vm);
            var (started, release) = HoldCameraWrite(vm);
            string? savedFolder = null;
            try
            {
                ShowCamera(page);
                Named<CheckBox>(page, CameraNames.CameraAuto).IsChecked = true;
                fixture.Send(vm, fixture.First, 3, 500);
                Eq(1, vm.CameraAutoCountdown, "the countdown is active");
                switch (action)
                {
                    case "close": Click(Named<Button>(page, CameraNames.CameraClose)); break;
                    case "mode": shell.Navigate("home"); break;
                    case "window": window.Close(); break;
                    case "saving":
                        fixture.Send(vm, fixture.First, 2, 500);
                        Pump(() => started.IsCompleted);
                        True(vm.Busy && vm.Sources.Count == 0, "automatic photo is in flight");
                        savedFolder = vm.CameraWorkingDirectory!;
                        Eq(1, Directory.GetFiles(savedFolder, "*.tmp").Length, "photo data is still being written");
                        Click(Named<Button>(page, CameraNames.CameraClose));
                        release.TrySetResult();
                        break;
                }
                Pump(() => !vm.CameraPanelOpen && !vm.Busy && CameraReleased(fixture.Camera.Source));
                Eq(action == "saving" ? 1 : 0, vm.Sources.Count, $"{action}: only an already-started write survives");
                if (vm.CameraWorkingDirectory is { } folder && Directory.Exists(folder))
                {
                    Eq(0, Directory.GetFiles(folder, "*.tmp").Length, $"{action}: no temporary files");
                    Eq(action == "saving" ? 1 : 0, Directory.GetFiles(folder, "*.png").Length, $"{action}: final PNG count");
                }
                else True(action != "saving", "the committed capture directory survives closing the preview");
            }
            finally
            {
                release.TrySetResult();
                Close(window, shell);
            }
            if (savedFolder is not null) Pump(() => !Directory.Exists(savedFolder));
        }
        Measurements["t183_auto_lifetime"] = new { cancelled_paths = 3, retained_photos = 1, temporary_files = 0,
            write_held_open = true, folder_removed = true };
    }

    private static void T184CameraAutoAccessibility()
    {
        int cases = 0;
        foreach (string language in new[] { ShellText.Zh, ShellText.En })
        foreach (var (width, height) in new[] { (1024, 768), (1280, 820) })
        {
            var fixture = new AutoCameraFixture(640, 480);
            var (window, shell, page) = OpenCameraPage(fixture.Camera, language, width, height);
            var vm = page.ViewModel;
            fixture.Attach(vm);
            try
            {
                var toggle = Named<CheckBox>(page, CameraNames.CameraAuto);
                var hint = Named<RestoreStatusRegion>(page, CameraNames.CameraHint);
                var status = Named<RestoreStatusRegion>(page, CameraNames.StatusText);
                var messages = new List<string>();
                Listen(hint);
                Listen(status);
                string T(string key) => ShellText.Get(language, "restore.camera." + key);
                Eq(T("auto"), ControlAutomationPeer.CreatePeerForElement(toggle)!.GetName(), "localized auto toggle name");
                ShowCamera(page);
                var origin = toggle.TranslatePoint(default, window);
                True(toggle.IsEffectivelyVisible && toggle.Bounds.Width > 0 && toggle.Bounds.Height > 0 &&
                    origin is { } p && p.X >= 0 && p.Y >= 0 && p.X + toggle.Bounds.Width <= width &&
                    p.Y + toggle.Bounds.Height <= height, $"toggle fits in {language} at {width} × {height}");
                True(toggle.Focus(NavigationMethod.Tab), "auto toggle receives keyboard focus");
                Press(window, InputKey.Space, PhysicalKey.Space);
                True(vm.CameraAutoEnabled, "Space toggles the control");
                fixture.Send(vm, fixture.Blur, 2);
                Pump(() => messages.Contains(T("blurry")));
                fixture.Send(vm, fixture.Cut, 2);
                Pump(() => messages.Contains(T("cut")));
                fixture.Send(vm, fixture.First, 2, 500);
                Pump(() => messages.Contains(T("autoCountdown")));
                fixture.Send(vm, fixture.First, 3, 500);
                Pump(() => messages.Any(m => m.Contains(T("autoCaptured").Replace("{0}", "1"), StringComparison.Ordinal)));
                cases++;

                void Listen(RestoreStatusRegion region)
                {
                    var peer = ControlAutomationPeer.CreatePeerForElement(region)!;
                    Eq(AutomationLiveSetting.Polite, peer.GetLiveSetting(), "camera live announcements are polite");
                    peer.PropertyChanged += (_, e) =>
                    {
                        if (e.Property == AutomationElementIdentifiers.NameProperty && e.NewValue is string message)
                            messages.Add(message);
                    };
                }
            }
            finally { Close(window, shell); }
            Pump(() => CameraReleased(fixture.Camera.Source));
        }
        Measurements["t184_auto_accessibility"] = new { layouts = cases, languages = 2, announcements_per_layout = 4 };
    }

    private static void T185CameraOutlineStates()
    {
        var fixture = new AutoCameraFixture(640, 480);
        var (window, shell, page) = OpenCameraPage(fixture.Camera);
        var vm = page.ViewModel;
        fixture.Attach(vm);
        try
        {
            ShowCamera(page);
            var overlay = Named<RestorePage.CameraOutline>(page, CameraNames.CameraOutline);
            Pump(() => overlay.Detection is { Documents.Count: 1 });
            Eq(Colors.LimeGreen, Color(), "strict starts green");
            fixture.Send(vm, fixture.Guess);
            Eq(Colors.LimeGreen, Color(), "one guess leaves the strict outline visible");
            fixture.Send(vm, fixture.Cut);
            fixture.Send(vm, fixture.Guess);
            Eq(Colors.LimeGreen, Color(), "intervening cut resets the guess count");
            fixture.Send(vm, fixture.Guess);
            Pump(() => Color() == Colors.Yellow);
            True(overlay.OutlinePen(0).DashStyle is not null, "guess is dashed");
            fixture.Send(vm, fixture.Cut);
            Eq(Colors.Yellow, Color(), "one cut leaves the guess visible");
            fixture.Send(vm, fixture.Cut);
            Pump(() => Color() == Colors.Orange);
            Eq((double)fixture.Cut.Height, overlay.DrawnCorners[0].BottomRight.Y, "orange outline touches the frame");
            Eq(ShellText.Get(ShellText.Zh, "restore.camera.cut"), Named<RestoreStatusRegion>(page, CameraNames.CameraHint).Text, "cut hint");
            Click(Named<Button>(page, CameraNames.CameraCapture));
            Pump(() => vm.Sources.Count == 1 && !vm.Busy);
            True(vm.Sources[0].Docs[0].NeedsCornerConfirmation, "manual cut capture requests corner confirmation");
            fixture.Send(vm, fixture.First);
            Eq(Colors.Orange, Color(), "one strict leaves orange visible");
            fixture.Send(vm, fixture.First);
            Pump(() => Color() == Colors.LimeGreen);
            Measurements["t185_outline_states"] = new { consecutive = 2, transitions = 3, orange_on_frame = true };

            Color Color() => ((ISolidColorBrush)overlay.OutlinePen(0).Brush!).Color;
        }
        finally { Close(window, shell); }
        Pump(() => CameraReleased(fixture.Camera.Source));
    }

    private sealed class AutoCameraFixture
    {
        private readonly Dictionary<RgbaImage, IReadOnlyList<DetectedDocument>> _outlines = new();
        internal RgbaImage First { get; }
        internal RgbaImage Sharp { get; }
        internal RgbaImage Next { get; }
        internal RgbaImage Empty { get; }
        internal RgbaImage Moved { get; }
        internal RgbaImage Jitter { get; }
        internal RgbaImage Cut { get; }
        internal RgbaImage Blur { get; }
        internal RgbaImage Guess { get; }
        internal Func<double, byte, RgbaImage> Shifted { get; }
        internal MovingCamera Camera { get; }

        internal AutoCameraFixture(int w, int h)
        {
            var q = new Quad(new(w * .20, h * .15), new(w * .65, h * .15), new(w * .65, h * .85), new(w * .20, h * .85));
            First = Make(q);
            Sharp = Make(Shift(w * .004), ink: 35);
            Next = Make(q, page: 1);
            Empty = RgbaImage.Filled(w, h, 70, 70, 70);
            Moved = Make(Shift(w * .16), page: 1);
            Jitter = Make(Shift(w * .04));
            Cut = Make(q with { BottomLeft = q.BottomLeft with { Y = h }, BottomRight = q.BottomRight with { Y = h } }, cut: true);
            Blur = Make(q, ink: 210);
            Guess = Make(q, page: 1, guess: true);
            Shifted = (x, ink) => Make(Shift(x), ink: ink);
            Camera = new(First);

            Quad Shift(double x) => Quad.FromCorners([.. q.Corners.Select(p => new Pt(p.X + x, p.Y))]);

            RgbaImage Make(Quad quad, int page = 0, byte ink = 80, bool guess = false, bool cut = false)
            {
                var image = RgbaImage.Filled(w, h, 70, 70, 70);
                int x0 = (int)quad.TopLeft.X, x1 = (int)quad.TopRight.X;
                int y0 = (int)quad.TopLeft.Y, y1 = (int)quad.BottomLeft.Y;
                int line = Math.Max(5, h / 36), letter = Math.Max(5, w / 75);
                for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int i = (y * w + x) * 4;
                    int row = y - y0, column = x - x0;
                    byte value = row > line && y < y1 - line && column > letter && x < x1 - letter &&
                        (row + page * (line / 2)) % line < line / 4 && column % letter < letter * .75 ? ink : (byte)215;
                    image.Data[i] = image.Data[i + 1] = image.Data[i + 2] = value;
                }
                _outlines.Add(image, [new(quad, 1) { Guess = guess, Cut = cut }]);
                return image;
            }
        }

        internal DetectedDocument Document(RgbaImage image) => _outlines[image][0];
        internal void Attach(RestoreViewModel vm) => vm.DetectCameraDocuments =
            (image, _) => _outlines.TryGetValue(image, out var result) ? result : [];

        internal CameraFrame Send(RestoreViewModel vm, RgbaImage image, int count = 1, int ms = 200)
        {
            CameraFrame frame = null!;
            for (int i = 0; i < count; i++)
            {
                frame = Camera.Publish(image, TimeSpan.FromMilliseconds(ms));
                Pump(() => vm.CameraLastDetection?.Frame == frame);
            }
            return frame;
        }
    }
}
