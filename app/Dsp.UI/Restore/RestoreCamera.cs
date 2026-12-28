using System.Diagnostics;
using Avalonia.Threading;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Imaging.Camera;

namespace DuplexScanPDF.Shell.UI.Restore;

public sealed partial class RestoreViewModel
{
    private static readonly TimeSpan CameraOutlineHold = TimeSpan.FromSeconds(1);
    private readonly string? _cameraTempRoot;
    private readonly ICamera _camera;
    private CameraRun? _cameraRun;
    private Task _cameraWork = Task.CompletedTask;
    private Task? _cameraDetectionWork;
    private string? _cameraFolder;
    private Task _cameraPhotoIo = Task.CompletedTask;
    private DateTime _cameraPhotoTime;

    private enum CameraOutlineKind { Strict, Guess, Cut }

    private sealed class CameraRun(int autoLimit)
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly CameraAutoCapture Auto = new(autoLimit);
        internal ICameraSession? Session;
        internal Action<CameraException>? Failed;
        internal long LastDetectionStart;
        internal long LastDetectionSequence;
        internal long FirstMiss;
        internal CameraOutlineKind? PendingOutlineKind;
        internal long AutoFlash;
    }

    internal sealed record CameraDetection(CameraFrame Frame, IReadOnlyList<DetectedDocument> Documents, TimeSpan Duration)
    {
        internal double Sharpness { get; init; } = double.PositiveInfinity;
    }
    private sealed record CameraPhoto(CameraFrame Frame, IReadOnlyList<DetectedDocument>? Documents,
        CameraDetection? VisibleOutline, bool Fallback = false, string? PreviewError = null,
        bool Automatic = false, bool ConfirmCorners = false);
    private sealed record CameraImport(Task<CameraPhoto> Photo,
        CameraRun Run, string Folder, TaskCompletionSource FinishedIo);

    internal event Action? CameraChanged;
    internal bool CameraPanelOpen => _cameraRun is not null;
    internal bool CameraOpening => _cameraRun is { Session: null };
    internal ICameraSession? CameraSession => _cameraRun?.Session;
    internal CameraFrame? CameraLatest => CameraSession?.Latest;
    internal IReadOnlyList<CameraDevice> CameraDevices { get; private set; } = [];
    internal IReadOnlyList<CameraSize> CameraSizes { get; private set; } = [];
    internal CameraDevice? CameraDevice { get; private set; }
    internal CameraSize? CameraSize { get; private set; }
    internal CameraDetection? CameraBounds { get; private set; }
    internal CameraDetection? CameraLastDetection { get; private set; }
    internal string? CameraWorkingDirectory => _cameraFolder;
    internal Func<RgbaImage, CancellationToken, IReadOnlyList<DetectedDocument>> DetectCameraDocuments { get; set; } = DocumentDetector.Detect;
    internal Action<RgbaImage, Stream> EncodeCameraPhoto { get; set; } = ImageIo.EncodePng;
    internal int CameraAutoLimit { get; set; } = CameraAutoCapture.DefaultLimit;
    internal bool CameraAutoEnabled => _cameraRun?.Auto.Enabled == true;
    internal int CameraAutoCountdown => _cameraRun?.Auto.Countdown ?? 0;
    internal bool CameraAutoAtLimit => _cameraRun?.Auto.AtLimit == true;
    internal bool CameraAutoFlash => _cameraRun is { AutoFlash: > 0 } run &&
        Stopwatch.GetElapsedTime(run.AutoFlash) < TimeSpan.FromMilliseconds(350);

    internal void SetCameraAuto(bool enabled)
    {
        if (_cameraRun is not { } run || run.Auto.Enabled == enabled || enabled && run.Session is null) return;
        run.Auto.SetEnabled(enabled);
        CameraChanged?.Invoke();
    }

    internal bool CameraEscape()
    {
        if (!CameraAutoEnabled) return CloseCamera();
        SetCameraAuto(false);
        return true;
    }

    internal static ICamera SystemCamera() => OperatingSystem.IsWindows() ? new MediaFoundationCamera() : new NoCamera();

    private sealed class NoCamera : ICamera
    {
        public IReadOnlyList<CameraDevice> Devices() => [];
        public IReadOnlyList<CameraSize> Sizes(CameraDevice device) => throw new CameraException("CAMERA_NONE");
        public ICameraSession Open(CameraDevice device, CameraSize? size, CancellationToken cancel = default)
            => throw new CameraException("CAMERA_NONE");
    }

    internal void OpenCamera()
    {
        if (!Busy && _cameraRun is null) StartCamera(null, null);
    }

    internal void SelectCamera(CameraDevice device)
    {
        if (!Busy && _cameraRun is { Session: not null } && device != CameraDevice) StartCamera(device, null);
    }

    internal void SelectCamera(CameraSize size)
    {
        if (!Busy && _cameraRun is { Session: not null } && size != CameraSize) StartCamera(CameraDevice, size);
    }

    private void StartCamera(CameraDevice? device, CameraSize? size)
    {
        if (_disposed || _away) return;
        QueueCameraClose();
        var run = new CameraRun(CameraAutoLimit);
        _cameraRun = run;
        _cameraWork = ConnectCamera(_cameraWork, run, device, size);
        CameraChanged?.Invoke();
        Status = T("restore.camera.opening");
    }

    private async Task ConnectCamera(Task previous, CameraRun run, CameraDevice? device, CameraSize? size)
    {
        ICameraSession? session = null;
        var cancel = run.Stop.Token;
        try
        {
            await previous.ConfigureAwait(false);
            var opened = await Task.Run(() =>
            {
                cancel.ThrowIfCancellationRequested();
                var devices = _camera.Devices();
                var chosen = device ?? devices.FirstOrDefault() ?? throw new CameraException("CAMERA_NONE");
                if (!devices.Contains(chosen)) throw new CameraException("CAMERA_NONE");
                cancel.ThrowIfCancellationRequested();
                var sizes = _camera.Sizes(chosen);
                cancel.ThrowIfCancellationRequested();
                return (devices, sizes, session: _camera.Open(chosen, size, cancel));
            }, cancel).ConfigureAwait(false);
            session = opened.session;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_cameraRun != run) return;
                var connected = opened.session;
                AttachCameraSession(run, connected);
                session = null;
                if (!connected.IsRunning)
                {
                    CameraFailed(run, new CameraException("CAMERA_LOST"));
                    return;
                }
                CameraDevices = opened.devices;
                CameraSizes = opened.sizes;
                CameraDevice = connected.Device;
                CameraSize = connected.Size;
                CameraChanged?.Invoke();
                Status = T("restore.camera.opened");
            });
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            var error = ex as CameraException ?? new CameraException("CAMERA_FAILED", Describe(ex));
            await Dispatcher.UIThread.InvokeAsync(() => CameraFailed(run, error));
        }
        finally
        {
            if (session is not null) await Task.Run(session.Dispose).ConfigureAwait(false);
        }
    }

    private void AttachCameraSession(CameraRun run, ICameraSession session)
    {
        run.Failed = error => Dispatcher.UIThread.Post(() =>
        {
            if (run.Session == session) CameraFailed(run, error);
        });
        session.Failed += run.Failed;
        run.Session = session;
    }

    private void CameraFailed(CameraRun run, CameraException error)
    {
        if (_cameraRun != run) return;
        QueueCameraClose();
        CameraChanged?.Invoke();
        Status = T("restore.camera." + error.Code);
    }

    internal bool CloseCamera()
    {
        if (_cameraRun is null) return false;
        QueueCameraClose();
        CameraChanged?.Invoke();
        Status = T("restore.camera.closed");
        return true;
    }

    private void QueueCameraClose()
    {
        if (_cameraRun is not { } run) return;
        _cameraRun = null;
        CameraBounds = CameraLastDetection = null;
        run.Stop.Cancel();
        if (run.Session is { } session) session.Failed -= run.Failed;
        var prior = _cameraWork;
        _cameraWork = Task.Run(async () =>
        {
            try
            {
                await prior.ConfigureAwait(false);
                run.Session?.Dispose();
            }
            finally { run.Stop.Dispose(); }
        });
    }

    internal void DetectCameraFrame(CameraFrame frame)
    {
        if (_cameraRun is not { Session: { } session } run) return;
        if (run.FirstMiss != 0 && Stopwatch.GetElapsedTime(run.FirstMiss) >= CameraOutlineHold)
            CameraBounds = CameraLastDetection;
        if (frame.Sequence == run.LastDetectionSequence || _cameraDetectionWork is { IsCompleted: false } ||
            (run.LastDetectionStart != 0 && Stopwatch.GetElapsedTime(run.LastDetectionStart) < Cameras.DetectEvery)) return;
        run.LastDetectionStart = Stopwatch.GetTimestamp();
        run.LastDetectionSequence = frame.Sequence;
        _cameraDetectionWork = DetectCameraFrame(run, session, frame, run.Auto.Enabled, run.Stop.Token);
    }

    private async Task DetectCameraFrame(CameraRun run, ICameraSession session, CameraFrame frame, bool auto, CancellationToken cancel)
    {
        try
        {
            var (result, sample) = await Task.Run(() =>
            {
                var watch = Stopwatch.StartNew();
                var documents = DetectCameraDocuments(frame.Image, cancel);
                var page = documents.MaxBy(doc => doc.Corners.Area);
                double sharpness = page is null ? double.PositiveInfinity : PageDetail.Sharpness(frame.Image, page.Corners);
                var signature = auto && page is not null && !documents.Any(doc => doc.Cut) &&
                    sharpness >= PageDetail.MinimumSharpness ? PageDetail.Signature(frame.Image, page.Corners) : null;
                var detection = new CameraDetection(frame, documents, watch.Elapsed) { Sharpness = sharpness };
                return (detection, signature is not null && page is not null
                    ? new CameraAutoCapture.Sample(detection, page, signature) : null);
            }, cancel).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_cameraRun != run || run.Session != session) return;
                CameraLastDetection = result;
                if (result.Documents.Count > 0)
                {
                    run.FirstMiss = 0;
                    var kind = OutlineKind(result);
                    if (CameraBounds is not { Documents.Count: > 0 } shown || OutlineKind(shown) == kind ||
                        run.PendingOutlineKind == kind)
                    {
                        CameraBounds = result;
                        run.PendingOutlineKind = null;
                    }
                    else run.PendingOutlineKind = kind;
                }
                else
                {
                    run.PendingOutlineKind = null;
                    if (run.FirstMiss == 0) run.FirstMiss = Stopwatch.GetTimestamp();
                    if (CameraBounds is not { Documents.Count: > 0 }) CameraBounds = result;
                }
                if (run.Auto.Observe(result, sample, Busy) is { } capture)
                    _ = SaveCameraCapture(run, Task.FromResult(new CameraPhoto(capture.Detection.Frame,
                        [capture.Document], null, Automatic: true)));
            });
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (run.Session == session) CameraFailed(run, new CameraException("CAMERA_FAILED", Describe(ex)));
            });
        }
    }

    private static CameraOutlineKind OutlineKind(CameraDetection detection) =>
        detection.Documents.Any(doc => doc.Cut) ? CameraOutlineKind.Cut :
        detection.Documents.Any(doc => doc.Guess) ? CameraOutlineKind.Guess : CameraOutlineKind.Strict;

    internal Task CaptureCamera(CameraDetection? displayed, IReadOnlyList<Quad> drawnCorners)
    {
        if (Busy || _disposed || _cameraRun is not { Session: { Latest: { } latest } session } run)
            return Task.CompletedTask;
        bool IsRecent(CameraDetection detection)
        {
            var age = latest.Time - detection.Frame.Time;
            return age >= TimeSpan.Zero && age <= Cameras.DetectEvery * 2;
        }
        var recent = CameraLastDetection;
        if (recent is not { Documents.Count: > 0 } || !IsRecent(recent)) recent = null;

        CameraDetection? visibleOutline = null;
        if (displayed is { Documents.Count: > 0 } &&
            (run.FirstMiss == 0 || Stopwatch.GetElapsedTime(run.FirstMiss) < CameraOutlineHold))
            visibleOutline = displayed with { Documents = [.. displayed.Documents.Zip(drawnCorners,
                (document, corners) => document with { Corners = corners })] };

        // A recently drawn suggestion belongs to its preview frame and may have smoothed corners.
        if (recent?.Documents is [{ Guess: true, Cut: false }] &&
            visibleOutline is { Documents: [{ Guess: true, Cut: false }] } && IsRecent(visibleOutline))
            recent = visibleOutline;

        run.Auto.Pause();
        var sizes = CameraSizes;
        var maximum = sizes.Count == 0 ? session.Size : sizes.MaxBy(s => (long)s.Width * s.Height);
        bool confirm = recent?.Documents.Any(doc => doc.Cut) == true || visibleOutline?.Documents.Any(doc => doc.Cut) == true;
        var previewPhoto = new CameraPhoto(recent?.Frame ?? latest, recent?.Documents, visibleOutline, ConfirmCorners: confirm);
        var photo = Task.FromResult(previewPhoto);
        if (maximum != session.Size)
        {
            session.Failed -= run.Failed;
            run.Session = null;
            CameraBounds = CameraLastDetection = null;
            run.FirstMiss = run.LastDetectionStart = run.LastDetectionSequence = 0;
            run.PendingOutlineKind = null;
            _cameraWork = photo = CaptureAtMaximum(run, session, maximum, previewPhoto);
            CameraChanged?.Invoke();
            Status = T("restore.camera.capturingMaximum");
        }
        return SaveCameraCapture(run, photo);
    }

    private Task SaveCameraCapture(CameraRun run, Task<CameraPhoto> photo)
    {
        var now = DateTime.Now;
        _cameraPhotoTime = now > _cameraPhotoTime.AddMilliseconds(1) ? now : _cameraPhotoTime.AddMilliseconds(1);
        string name = FormattableString.Invariant($"camera-{_cameraPhotoTime:yyyyMMdd-HHmmss-fff}.png");
        _cameraFolder ??= DuplexScanPDF.Notes.OwnedTempFolders.NewPath(
            _cameraTempRoot ?? Path.Combine(Path.GetTempPath(), "DuplexScanPDF-restore"));
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _cameraPhotoIo = done.Task;
        return AddImages([Path.Combine(_cameraFolder, name)], new(photo, run, _cameraFolder, done));
    }

    private async Task<CameraPhoto> CaptureAtMaximum(CameraRun run, ICameraSession preview, CameraSize maximum, CameraPhoto fallback)
    {
        var cancel = run.Stop.Token;
        var (photo, restored, error) = await Task.Run(() =>
        {
            var capture = fallback with { Fallback = true };
            try
            {
                preview.Dispose();
                using var highest = _camera.Open(preview.Device, maximum, cancel);
                if (highest.Size == maximum && WaitForCameraFrame(highest, cancel) is { } frame &&
                    frame.Image.Width == maximum.Width && frame.Image.Height == maximum.Height)
                    capture = new CameraPhoto(frame, null, fallback.VisibleOutline, ConfirmCorners: fallback.ConfirmCorners);
            }
            catch (Exception ex) when (ex is CameraException or OperationCanceledException) { }
            if (cancel.IsCancellationRequested) return (capture, (ICameraSession?)null, (string?)null);
            try { return (capture, _camera.Open(preview.Device, preview.Size, cancel), (string?)null); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return (capture, null, null); }
            catch (CameraException failure) { return (capture, null, failure.Code); }
        }).ConfigureAwait(false);
        if (cancel.IsCancellationRequested)
        {
            restored?.Dispose();
            return photo;
        }
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (cancel.IsCancellationRequested || _cameraRun != run) return;
            if (restored is null || !restored.IsRunning)
            {
                var code = error ?? "CAMERA_LOST";
                photo = photo with { PreviewError = code };
                CameraFailed(run, new CameraException(code));
                return;
            }
            AttachCameraSession(run, restored);
            CameraSize = restored.Size;
            restored = null;
            CameraChanged?.Invoke();
        });
        if (restored is not null) await Task.Run(restored.Dispose).ConfigureAwait(false);
        return photo;
    }

    private static IReadOnlyList<DetectedDocument> CameraOutlineForImage(CameraDetection outline, RgbaImage image)
    {
        double sx = (double)image.Width / outline.Frame.Image.Width;
        double sy = (double)image.Height / outline.Frame.Image.Height;
        if (sx == 1 && sy == 1) return outline.Documents;
        return [.. outline.Documents.Select(doc => doc with
        {
            Corners = Quad.FromCorners([.. doc.Corners.Corners.Select(p => new Pt(p.X * sx, p.Y * sy))]),
        })];
    }

    internal static CameraFrame? WaitForCameraFrame(ICameraSession session, CancellationToken cancel)
    {
        long started = Stopwatch.GetTimestamp();
        while (session.IsRunning && Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(5))
        {
            cancel.ThrowIfCancellationRequested();
            if (session.Latest is { } frame) return frame;
            if (cancel.WaitHandle.WaitOne(10)) cancel.ThrowIfCancellationRequested();
        }
        return null;
    }

    private void DisposeCamera()
    {
        CloseCamera();
        if (_cameraFolder is not { } folder) return;
        var photoIo = _cameraPhotoIo;
        void RemoveFolder()
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        if (photoIo.IsCompleted) RemoveFolder();
        else _ = photoIo.ContinueWith(_ => RemoveFolder(), TaskScheduler.Default);
    }
}
