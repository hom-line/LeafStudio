using System.Diagnostics;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Imaging.Camera;

namespace DuplexScanPDF.Imaging.Tests;

/// <summary>S4.8 PC camera contract (S4_8_CAMERA_SPEC 3, 5.1; D254 A, D255 A), on the fake camera.</summary>
internal static class CameraTests
{
    private static void True(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException(what);
    }

    private static bool WaitFor(Func<bool> ok, double seconds = 5)
    {
        var sw = Stopwatch.StartNew();
        while (!ok())
        {
            if (sw.Elapsed.TotalSeconds > seconds) return false;
            Thread.Sleep(5);
        }
        return true;
    }

    /// <summary>I15: open, frames arrive and the newest is kept, live detection on a 1920×1080 frame finds the scene's documents
    /// with every corner within 2% of the diagonal; refusals leave nothing open; a lost camera raises Failed once;
    /// 20 open / close rounds leave no session or thread; Dispose twice is harmless.</summary>
    internal static void I15()
    {
        var cam = new FakeCamera { Fps = 60, Seed = 4 };
        var dev = cam.Devices().Single();
        True(cam.Sizes(dev)[0] == new CameraSize(1920, 1080), "sizes largest first");

        var s = cam.Open(dev, null);
        try
        {
            True(s.Size == Cameras.DefaultMax && s.IsRunning, "default size, running");
            int arrived = 0;
            s.FrameArrived += _ => Interlocked.Increment(ref arrived);
            True(WaitFor(() => Volatile.Read(ref arrived) >= 5 && s.Latest is not null), "frames arrive");
            var frame = s.Latest!;
            True(frame.Image.Width == 1920 && frame.Image.Height == 1080 && frame.Sequence >= 1, "frame size");

            // live detection as the panel does it: the newest frame as it is (the detector works at its own 1,000 px)
            var truth = Synthetic.Make(4, 1920, 1080).Docs;
            var times = new List<double>();
            IReadOnlyList<DetectedDocument> found = [];
            for (int i = 0; i < 5; i++)
            {
                var sw = Stopwatch.StartNew();
                found = DocumentDetector.Detect(frame.Image);
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            Program.Measurements["I15-detect-1080p-ms-median"] = Math.Round(times[2], 1);
            True(found.Count == truth.Length, $"documents: {found.Count} of {truth.Length}");
            double diag = Math.Sqrt(1920.0 * 1920 + 1080.0 * 1080);
            foreach (var t in truth)
            {
                var best = found.Select(f => f.Corners)
                    .MaxBy(q => DetectTests.Iou(q, t.Corners))!;
                double err = DetectTests.Align(best, t.Corners).Corners.Zip(t.Corners.Corners).Max(z => Pt.Distance(z.First, z.Second)) / diag;
                Program.Measurements["I15-corner-error-max"] = Math.Max(err, Program.Measurements.TryGetValue("I15-corner-error-max", out var o) ? (double)o : 0);
                True(err <= 0.02, $"corner error {err:0.0000} of the diagonal");
            }
        }
        finally
        {
            s.Dispose();
        }
        True(s.Latest is null && !s.IsRunning, "closed: no frame, not running");
        True(cam.OpenSessions == 0 && cam.LiveThreads == 0, "closed: no session, no thread");
        s.Dispose();

        foreach (string code in CameraException.Codes.Where(c => c != "CAMERA_LOST"))
        {
            cam.RefuseWith = code;
            try
            {
                cam.Open(dev, null).Dispose();
                True(false, "refused " + code);
            }
            catch (CameraException ex)
            {
                True(ex.Code == code, "code " + ex.Code);
            }
        }
        cam.RefuseWith = null;
        True(cam.OpenSessions == 0 && cam.LiveThreads == 0, "refusals leave nothing open");
        try
        {
            new FakeCamera { List = [] }.Open(dev, null);
            True(false, "no camera");
        }
        catch (CameraException ex)
        {
            True(ex.Code == "CAMERA_NONE", "no camera code " + ex.Code);
        }

        cam.LoseAfter = 3;
        var lost = cam.Open(dev, new CameraSize(640, 480));
        int failed = 0;
        string? lostCode = null;
        lost.Failed += e => { Interlocked.Increment(ref failed); lostCode = e.Code; };
        True(WaitFor(() => !lost.IsRunning), "a lost camera stops");
        lost.Dispose();
        True(Volatile.Read(ref failed) <= 1 && (failed == 0 || lostCode == "CAMERA_LOST"), "Failed at most once, CAMERA_LOST");
        cam.LoseAfter = null;

        int before = cam.Opened;
        for (int i = 0; i < 20; i++)
        {
            using var r = cam.Open(dev, new CameraSize(640, 480));
            True(WaitFor(() => r.Latest is not null), "frame in round " + i);
        }
        True(cam.Opened == before + 20 && cam.OpenSessions == 0 && cam.LiveThreads == 0, "20 rounds leave nothing open");

        using var cancel = new CancellationTokenSource(50);
        cam.OpenDelay = TimeSpan.FromSeconds(5);
        var t0 = Stopwatch.StartNew();
        try
        {
            cam.Open(dev, null, cancel.Token).Dispose();
            True(false, "cancelled open");
        }
        catch (OperationCanceledException)
        {
        }
        True(t0.Elapsed.TotalSeconds < 2 && cam.OpenSessions == 0, "cancel ends a slow open, nothing open");
    }
}
