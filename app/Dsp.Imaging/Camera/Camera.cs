namespace DuplexScanPDF.Imaging.Camera;

/// <summary>S4.8 PC camera (S4_8_CAMERA_SPEC 3, D254 A, D255 A): one camera the system lists.
/// <paramref name="Id"/> is what <see cref="ICamera.Open"/> takes (Media Foundation's symbolic link);
/// <paramref name="Name"/> is shown to the user.</summary>
public sealed record CameraDevice(string Id, string Name);

/// <summary>A frame size a camera offers.</summary>
public readonly record struct CameraSize(int Width, int Height)
{
    public override string ToString() => $"{Width}×{Height}";
}

/// <summary>One picture from the camera, already turned into RGBA (alpha 255). <see cref="Sequence"/> counts from 1
/// for each session; <see cref="Time"/> is since the session was opened.</summary>
public sealed record CameraFrame(RgbaImage Image, long Sequence, TimeSpan Time);

/// <summary>Why the camera could not be used. Codes (each has a two-language message in the UI):
/// <list type="bullet">
/// <item><c>CAMERA_NONE</c> no camera, or the chosen one is gone;</item>
/// <item><c>CAMERA_BUSY</c> another program is using it;</item>
/// <item><c>CAMERA_DENIED</c> Windows camera privacy setting refuses desktop apps;</item>
/// <item><c>CAMERA_LOST</c> it stopped while open (unplugged, driver reset);</item>
/// <item><c>CAMERA_FORMAT</c> no frame format that can be turned into RGB;</item>
/// <item><c>CAMERA_FAILED</c> anything else (the detail says what).</item>
/// </list></summary>
public sealed class CameraException(string code, string? detail = null) : Exception(detail is null ? code : code + ": " + detail)
{
    public string Code { get; } = code;

    public static readonly IReadOnlyList<string> Codes = ["CAMERA_NONE", "CAMERA_BUSY", "CAMERA_DENIED", "CAMERA_LOST", "CAMERA_FORMAT", "CAMERA_FAILED"];
}

/// <summary>Limits shared by every camera (S4_8_CAMERA_SPEC 3).</summary>
public static class Cameras
{
    /// <summary>Dispose waits at most this long for the reading thread.</summary>
    public static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Open picks the largest size up to this when none is given.</summary>
    public static readonly CameraSize DefaultMax = new(1920, 1080);

    /// <summary>Live detection runs DocumentDetector.Detect on the newest frame as it is (the detector reduces to its
    /// own 1,000 px; a 640 px input finds nothing, measured 2026-11-24), at most once per this interval; a detection
    /// still running makes the next one skip, not queue.</summary>
    public static readonly TimeSpan DetectEvery = TimeSpan.FromMilliseconds(200);
}

/// <summary>The cameras of the system. Every member may be called from any thread; none of them blocks the UI for
/// long (<see cref="Open"/> may take up to a few seconds and is called off the UI thread).</summary>
public interface ICamera
{
    /// <summary>The cameras now attached; empty when there are none (not an error).</summary>
    IReadOnlyList<CameraDevice> Devices();

    /// <summary>The frame sizes <paramref name="device"/> offers, largest first. CAMERA_NONE when it is gone.</summary>
    IReadOnlyList<CameraSize> Sizes(CameraDevice device);

    /// <summary>Starts <paramref name="device"/> at <paramref name="size"/> (null: the largest size up to 1920×1080).
    /// Throws <see cref="CameraException"/>; on a throw nothing stays open.</summary>
    ICameraSession Open(CameraDevice device, CameraSize? size, CancellationToken cancel = default);
}

/// <summary>An open camera. Frames are read on the session's own thread; a frame nobody took before the next one
/// arrived is dropped (no queue). <see cref="IDisposable.Dispose"/> stops reading, waits for the thread (at most
/// <see cref="CloseTimeout"/>) and releases the device; it is safe to call more than once and from any thread except
/// a <see cref="FrameArrived"/> / <see cref="Failed"/> handler.</summary>
public interface ICameraSession : IDisposable
{
    CameraDevice Device { get; }

    CameraSize Size { get; }

    /// <summary>The newest frame; null before the first one and after Dispose.</summary>
    CameraFrame? Latest { get; }

    /// <summary>Raised on the reading thread for each new frame. Handlers must return quickly.</summary>
    event Action<CameraFrame>? FrameArrived;

    /// <summary>Raised once on the reading thread when the camera stops by itself (CAMERA_LOST and the like). The
    /// session is finished after this; the owner still disposes it.</summary>
    event Action<CameraException>? Failed;

    /// <summary>False after Dispose or after <see cref="Failed"/>.</summary>
    bool IsRunning { get; }
}
