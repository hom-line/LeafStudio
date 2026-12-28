using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Imaging.Camera;
using DuplexScanPDF.Shell.UI.Design;
using SkiaSharp;

namespace DuplexScanPDF.Shell.UI.Restore;

public sealed partial class RestorePage
{
    public static partial class Names
    {
        public const string CameraOpen = "RestoreCameraOpen", CameraPreview = "RestoreCameraPreview";
        public const string CameraCapture = "RestoreCameraCapture", CameraClose = "RestoreCameraClose";
        public const string CameraDevice = "RestoreCameraDevice", CameraSize = "RestoreCameraSize";
        public const string CameraPanel = "RestoreCameraPanel", CameraOutline = "RestoreCameraOutline";
        public const string CameraHint = "RestoreCameraHint";
        public const string CameraAuto = "RestoreCameraAuto";
    }

    private static readonly TimeSpan CameraPreviewInterval = TimeSpan.FromMilliseconds(34);
    private const int CameraPreviewMaxSide = 960;
    private Panel _photoPreview = null!;
    private Grid _cameraPanel = null!;
    private Button _cameraOpen = null!, _cameraCapture = null!, _cameraClose = null!;
    private CheckBox _cameraAuto = null!;
    private ComboBox _cameraDevices = null!, _cameraSizes = null!;
    private Image _cameraPreview = null!;
    private RestoreStatusRegion _cameraHint = null!;
    private CameraOutline _cameraOutline = null!;
    private TopLevel? _cameraTop;
    private CancellationTokenSource? _cameraPreviewStop;
    private WriteableBitmap? _cameraBitmap;
    private bool _syncingCamera, _cameraHasFrame;
    private IReadOnlyList<CameraDevice>? _shownCameraDevices;
    private IReadOnlyList<CameraSize>? _shownCameraSizes;

    internal int CameraPreviewUpdates { get; private set; }
    internal TimeSpan CameraPreviewLongestUpdate { get; private set; }

    private void AddCameraButton(DockPanel left)
    {
        _cameraOpen = CameraButton(Names.CameraOpen, "open", 24);
        _cameraOpen.Margin = new Thickness(0, 0, 0, 8);
        _cameraOpen.HorizontalAlignment = HorizontalAlignment.Stretch;
        _cameraOpen.Click += (_, _) => _vm.OpenCamera();
        DockPanel.SetDock(_cameraOpen, Dock.Top);
        left.Children.Add(_cameraOpen);
    }

    private Grid CreateCameraPanel()
    {
        _cameraDevices = CameraSelector(Names.CameraDevice, "device", 35, 180);
        _cameraSizes = CameraSelector(Names.CameraSize, "size", 36, 130);
        _cameraDevices.SelectionChanged += (_, _) =>
        {
            if (!_syncingCamera && _cameraDevices.SelectedItem is CameraDevice device) _vm.SelectCamera(device);
        };
        _cameraSizes.SelectionChanged += (_, _) =>
        {
            if (!_syncingCamera && _cameraSizes.SelectedItem is CameraSize size) _vm.SelectCamera(size);
        };
        _cameraCapture = CameraButton(Names.CameraCapture, "capture", 37);
        _cameraCapture.Click += async (_, _) => await _vm.CaptureCamera(_cameraOutline.Detection, _cameraOutline.DrawnCorners);
        _cameraClose = CameraButton(Names.CameraClose, "close", 38);
        _cameraClose.Click += (_, _) => _vm.CloseCamera();
        string automatic = _t("restore.camera.auto");
        _cameraAuto = new CheckBox { Name = Names.CameraAuto, Content = automatic, TabIndex = 39, IsChecked = false };
        AutomationProperties.SetName(_cameraAuto, automatic);
        _cameraAuto.IsCheckedChanged += (_, _) =>
        {
            if (!_syncingCamera) _vm.SetCameraAuto(_cameraAuto.IsChecked == true);
        };

        var toolbar = new WrapPanel
        {
            ItemSpacing = 8, LineSpacing = 6, Margin = new Thickness(8),
            Children = { _cameraDevices, _cameraSizes, _cameraCapture, _cameraClose, _cameraAuto },
        };
        _cameraPreview = new Image { Name = Names.CameraPreview, Stretch = Stretch.Uniform };
        AutomationProperties.SetName(_cameraPreview, _t("restore.camera.preview"));
        _cameraOutline = new CameraOutline { Name = Names.CameraOutline, IsHitTestVisible = false };
        var picture = new Panel { ClipToBounds = true, Children = { _cameraPreview, _cameraOutline } };
        Grid.SetRow(picture, 1);
        _cameraHint = new RestoreStatusRegion { Name = Names.CameraHint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4) };
        AutomationProperties.SetLiveSetting(_cameraHint, AutomationLiveSetting.Polite);
        Grid.SetRow(_cameraHint, 2);
        _cameraPanel = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), IsVisible = false,
            Name = Names.CameraPanel, Children = { toolbar, picture, _cameraHint } };
        return _cameraPanel;
    }

    private Button CameraButton(string name, string key, int tabIndex)
    {
        string label = _t("restore.camera." + key);
        var button = new Button { Name = name, Content = label, TabIndex = tabIndex };
        AutomationProperties.SetName(button, label);
        return button;
    }

    private ComboBox CameraSelector(string name, string key, int tabIndex, double width)
    {
        string label = _t("restore.camera." + key);
        var combo = new ComboBox { Name = name, PlaceholderText = label, TabIndex = tabIndex, Width = width };
        if (key == "device")
            combo.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<CameraDevice>((device, _) =>
                new TextBlock { Text = device?.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        AutomationProperties.SetName(combo, label);
        return combo;
    }

    private void AttachCamera()
    {
        _vm.CameraChanged += SyncCamera;
        _cameraTop = TopLevel.GetTopLevel(this);
        _cameraTop?.AddHandler(KeyDownEvent, OnCameraKey, RoutingStrategies.Tunnel);
        if (_cameraTop is Window window) window.Closed += OnCameraWindowClosed;
        SyncCamera();
    }

    private void DetachCamera()
    {
        _vm.CameraChanged -= SyncCamera;
        _cameraTop?.RemoveHandler(KeyDownEvent, OnCameraKey);
        if (_cameraTop is Window window) window.Closed -= OnCameraWindowClosed;
        _cameraTop = null;
        ClearCameraPreview();
    }

    private void OnCameraWindowClosed(object? sender, EventArgs e) => _vm.CloseCamera();

    private void OnCameraKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (_cameraDevices.IsDropDownOpen || _cameraSizes.IsDropDownOpen)
        {
            _cameraDevices.IsDropDownOpen = _cameraSizes.IsDropDownOpen = false;
            e.Handled = true;
        }
        else if (_vm.CameraEscape()) e.Handled = true;
    }

    private void SyncCamera()
    {
        bool show = _vm.CameraPanelOpen;
        bool opening = _vm.CameraOpening;
        bool wasOpen = _cameraPanel.IsVisible;
        var focus = _cameraTop?.FocusManager?.GetFocusedElement();
        bool focusInPanel = focus is Visual visual && _cameraPanel.IsVisualAncestorOf(visual);
        _cameraPanel.IsVisible = show;
        _photoPreview.IsVisible = !show;

        _syncingCamera = true;
        try
        {
            if (!ReferenceEquals(_shownCameraDevices, _vm.CameraDevices))
                _cameraDevices.ItemsSource = _shownCameraDevices = _vm.CameraDevices;
            if (!ReferenceEquals(_shownCameraSizes, _vm.CameraSizes))
                _cameraSizes.ItemsSource = _shownCameraSizes = _vm.CameraSizes;
            _cameraDevices.SelectedItem = _vm.CameraDevice;
            _cameraSizes.SelectedItem = _vm.CameraSize;
            _cameraAuto.IsChecked = _vm.CameraAutoEnabled;
        }
        finally { _syncingCamera = false; }

        if (!show || opening) ClearCameraPreview(releaseBitmap: !show);
        else
        {
            if (_cameraPreviewStop is null && _vm.CameraSession is { } session)
            {
                _cameraHint.Show("", announceRepeat: false);
                _cameraPreviewStop = new CancellationTokenSource();
                var stop = _cameraPreviewStop.Token;
                _ = Task.Run(() => CameraPreviewLoop(session, stop), stop);
            }
        }
        if (opening) _cameraHint.Text = _t("restore.camera.opening");
        RefreshCameraActions();

        if (show && !wasOpen) _cameraClose.Focus(NavigationMethod.Tab);
        if (!show && wasOpen && focusInPanel) _cameraOpen.Focus(NavigationMethod.Tab);
    }

    private void RefreshCameraActions()
    {
        _cameraOpen.IsEnabled = !_vm.CameraPanelOpen && !_vm.Busy;
        _cameraCapture.IsEnabled = _cameraHasFrame && !_vm.Busy;
        _cameraAuto.IsEnabled = _cameraHasFrame && !_vm.CameraAutoAtLimit;
        _cameraDevices.IsEnabled = _cameraSizes.IsEnabled = _vm.CameraSession is not null && !_vm.Busy;
    }

    private async Task CameraPreviewLoop(ICameraSession session, CancellationToken stop)
    {
        RgbaImage? buffer = null;
        long displayed = 0;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (session.Latest is { } frame)
                {
                    var preview = frame.Sequence == displayed ? null : PrepareCameraPreview(frame.Image, ref buffer);
                    // Finish copying before reusing the buffer. Intermediate camera frames can be dropped.
                    await Dispatcher.UIThread.InvokeAsync(
                        () => UpdateCameraPreview(frame, preview), DispatcherPriority.Background, stop);
                    displayed = frame.Sequence;
                }
                await Task.Delay(CameraPreviewInterval, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private static unsafe RgbaImage PrepareCameraPreview(RgbaImage image, ref RgbaImage? buffer)
    {
        var (width, height) = RestoreComposite.ScaledSize(image.Width, image.Height, CameraPreviewMaxSide);
        if (width == image.Width && height == image.Height) return image;
        if (buffer is null || buffer.Width != width || buffer.Height != height)
            buffer = new RgbaImage(width, height);

        fixed (byte* sourcePixels = image.Data, targetPixels = buffer.Data)
        {
            var sourceInfo = new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
            var targetInfo = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
            using var source = new SKPixmap(sourceInfo, (nint)sourcePixels, sourceInfo.RowBytes);
            using var target = new SKPixmap(targetInfo, (nint)targetPixels, targetInfo.RowBytes);
            if (source.ScalePixels(target, new SKSamplingOptions(SKFilterMode.Linear))) return buffer;
            return image;
        }
    }

    private void UpdateCameraPreview(CameraFrame frame, RgbaImage? preview)
    {
        long start = Stopwatch.GetTimestamp();
        if (preview is not null)
        {
            var frameSize = new PixelSize(frame.Image.Width, frame.Image.Height);
            var size = new PixelSize(preview.Width, preview.Height);
            if (_cameraBitmap?.PixelSize != size || _cameraOutline.FrameSize != frameSize)
            {
                var old = _cameraBitmap;
                _cameraBitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
                _cameraOutline.FrameSize = frameSize;
                _cameraOutline.PreviewSize = size;
                old?.Dispose();
            }
            if (!ReferenceEquals(_cameraPreview.Source, _cameraBitmap)) _cameraPreview.Source = _cameraBitmap;
            using (var target = _cameraBitmap.Lock())
            {
                int rowBytes = preview.Width * 4;
                if (rowBytes == target.RowBytes) Marshal.Copy(preview.Data, 0, target.Address, preview.Data.Length);
                else
                    for (int row = 0; row < preview.Height; row++)
                        Marshal.Copy(preview.Data, row * rowBytes, target.Address + row * target.RowBytes, rowBytes);
            }
            _cameraPreview.InvalidateVisual();
            CameraPreviewUpdates++;
            if (!_cameraHasFrame)
            {
                _cameraHasFrame = true;
                RefreshCameraActions();
            }
        }
        _vm.DetectCameraFrame(frame);
        bool redraw = _cameraOutline.UpdateCaptureFeedback(_vm.CameraAutoCountdown, _vm.CameraAutoFlash);
        if (!ReferenceEquals(_cameraOutline.Detection, _vm.CameraBounds))
        {
            _cameraOutline.UpdateDetection(_vm.CameraBounds);
            redraw = true;
        }
        if (redraw)
        {
            _cameraOutline.InvalidateVisual();
            UpdateCameraOutlineDescription(_cameraOutline.Detection);
        }
        var elapsed = Stopwatch.GetElapsedTime(start);
        if (elapsed > CameraPreviewLongestUpdate) CameraPreviewLongestUpdate = elapsed;
    }

    private void UpdateCameraOutlineDescription(RestoreViewModel.CameraDetection? detection)
    {
        bool blurry = detection?.Sharpness < PageDetail.MinimumSharpness;
        string message = detection?.Documents switch
        {
            null => "",
            [] => _t("restore.camera.noBounds"),
            var docs when docs.Any(doc => doc.Cut) => _t("restore.camera.cut") +
                (blurry ? " " + _t("restore.camera.blurry") : ""),
            _ when blurry => _t("restore.camera.blurry"),
            [{ Guess: true }] => _t("restore.outline.possible"),
            _ => _t("restore.camera.foundBounds"),
        };
        if (_vm.CameraAutoAtLimit && detection is not null) message = _t("restore.camera.autoLimit");
        else if (!blurry && _vm.CameraAutoCountdown > 0) message = _t("restore.camera.autoCountdown");
        if (message == _cameraHint.Text) return;
        AutomationProperties.SetName(_cameraOutline, message);
        _cameraHint.Show(message, announceRepeat: false);
    }

    private void ClearCameraPreview(bool releaseBitmap = true)
    {
        _cameraPreviewStop?.Cancel();
        _cameraPreviewStop?.Dispose();
        _cameraPreviewStop = null;
        _cameraPreview.Source = null;
        if (releaseBitmap)
        {
            _cameraBitmap?.Dispose();
            _cameraBitmap = null;
        }
        _cameraOutline.UpdateDetection(null);
        _cameraOutline.UpdateCaptureFeedback(0, false);
        _cameraOutline.InvalidateVisual();
        _cameraHasFrame = false;
        UpdateCameraOutlineDescription(null);
    }

    internal sealed class CameraOutline : Control
    {
        private static readonly Pen Edge = new(Brushes.LimeGreen, 2);
        private static readonly Pen SuggestedEdge = new(Brushes.Yellow, 2, DashStyle.Dash);
        private static readonly Pen CutEdge = new(Brushes.Orange, 2);
        private static readonly Pen CaptureFlash = new(Brushes.White, 4);
        private static readonly Typeface CountdownTypeface = new(FontFamily.Default, weight: FontWeight.Bold);
        internal PixelSize FrameSize { get; set; }
        internal PixelSize PreviewSize { get; set; }
        internal RestoreViewModel.CameraDetection? Detection { get; private set; }
        internal IReadOnlyList<Quad> DrawnCorners { get; private set; } = [];
        internal int Countdown { get; private set; }
        private bool _flash;
        internal Pen OutlinePen(int index)
        {
            var document = Detection!.Documents[index];
            return document.Cut ? CutEdge : _flash ? CaptureFlash : document.Guess ? SuggestedEdge : Edge;
        }

        internal bool UpdateCaptureFeedback(int countdown, bool flash)
        {
            if (Countdown == countdown && _flash == flash) return false;
            Countdown = countdown;
            _flash = flash;
            return true;
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);

        internal void UpdateDetection(RestoreViewModel.CameraDetection? detection)
        {
            var previousDetection = Detection;
            Detection = detection;
            if (detection is null)
            {
                DrawnCorners = [];
                return;
            }
            var previous = DrawnCorners;
            double diagonal = new Pt(FrameSize.Width, FrameSize.Height).Length;
            DrawnCorners = [.. detection.Documents.Select((doc, i) =>
            {
                var corners = doc.Cut ? DocumentDetector.SnapToImageEdge(doc.Corners, FrameSize.Width, FrameSize.Height, 3)
                    : doc.Corners;
                return previous.Count == detection.Documents.Count && previousDetection?.Documents[i].Cut == doc.Cut
                    ? Smooth(previous[i], corners, diagonal, doc.Cut) : corners;
            })];
        }

        internal static Quad Smooth(Quad previous, Quad current, double diagonal, bool cut)
        {
            var pairs = previous.Corners.Zip(current.Corners).ToArray();
            double tolerance = diagonal * (cut ? 0.045 : 0.01);
            double weight = cut ? 0.035 : 0.5;
            return pairs.All(p => Pt.Distance(p.First, p.Second) < tolerance)
                ? Quad.FromCorners([.. pairs.Select(p => p.First + (p.Second - p.First) * weight)]) : current;
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (DrawnCorners.Count == 0 || FrameSize.Width <= 0 || FrameSize.Height <= 0) return;
            double scale = Math.Min(Bounds.Width / PreviewSize.Width, Bounds.Height / PreviewSize.Height);
            double width = PreviewSize.Width * scale, height = PreviewSize.Height * scale;
            double x = (Bounds.Width - width) * 0.5, y = (Bounds.Height - height) * 0.5;
            double sx = width / FrameSize.Width, sy = height / FrameSize.Height;
            for (int index = 0; index < DrawnCorners.Count; index++)
            {
                var corners = DrawnCorners[index].Corners;
                var pen = OutlinePen(index);
                for (int i = 0; i < corners.Length; i++)
                {
                    var from = corners[i];
                    var to = corners[(i + 1) % corners.Length];
                    context.DrawLine(pen, new Point(x + from.X * sx, y + from.Y * sy),
                        new Point(x + to.X * sx, y + to.Y * sy));
                }
            }
            if (Countdown > 0)
            {
                var lead = DrawnCorners.MaxBy(q => q.Area)!;
                var corners = lead.Corners;
                var text = new FormattedText(Countdown.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, CountdownTypeface, 32, Brushes.White);
                var origin = new Point(x + corners.Average(c => c.X) * sx - text.Width / 2,
                    y + corners.Average(c => c.Y) * sy - text.Height / 2);
                context.DrawRectangle(Brushes.Black, null, new Rect(origin.X - 8, origin.Y, text.Width + 16, text.Height), 6, 6);
                context.DrawText(text, origin);
            }
        }
    }
}
