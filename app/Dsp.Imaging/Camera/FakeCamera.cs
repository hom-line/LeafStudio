namespace DuplexScanPDF.Imaging.Camera;

/// <summary>S4.8 PC camera tests (S4_8_CAMERA_SPEC 3, 5.1): a camera that plays synthetic photos (the
/// <see cref="Synthetic"/> scenes, whose documents are known) on its own thread. It can be told to have no camera,
/// to refuse opening with any <see cref="CameraException"/> code, to be slow to open, or to stop after some frames.
/// It counts open sessions and live reading threads so a test can see that closing really closes.</summary>
internal sealed class FakeCamera : ICamera
{
    private readonly object _gate = new();
    private int _openSessions, _liveThreads, _opened;

    /// <summary>The cameras listed; set to [] for "no camera".</summary>
    public IReadOnlyList<CameraDevice> List { get; set; } = [new("fake:0", "Fake camera")];

    public IReadOnlyList<CameraSize> Offered { get; set; } = [new(1920, 1080), new(1280, 720), new(640, 480)];

    /// <summary>Frames per second played.</summary>
    public double Fps { get; set; } = 30;

    /// <summary>The synthetic scene shown (Synthetic.Make seed); the same scene every frame, so detection has one answer.</summary>
    public int Seed { get; set; } = 4;

    /// <summary>When set, Open throws this code (CAMERA_BUSY, CAMERA_DENIED, ...).</summary>
    public string? RefuseWith { get; set; }

    /// <summary>Open waits this long (honouring its cancellation token) before starting.</summary>
    public TimeSpan OpenDelay { get; set; }

    /// <summary>When set, a session raises Failed(CAMERA_LOST) after this many frames.</summary>
    public int? LoseAfter { get; set; }

    public int OpenSessions { get { lock (_gate) return _openSessions; } }

    public int LiveThreads { get { lock (_gate) return _liveThreads; } }

    /// <summary>How many times a session was opened successfully.</summary>
    public int Opened { get { lock (_gate) return _opened; } }

    public IReadOnlyList<CameraDevice> Devices() => List;

    public IReadOnlyList<CameraSize> Sizes(CameraDevice device)
    {
        if (!List.Contains(device)) throw new CameraException("CAMERA_NONE", device.Id);
        return [.. Offered.OrderByDescending(s => (long)s.Width * s.Height)];
    }

    public ICameraSession Open(CameraDevice device, CameraSize? size, CancellationToken cancel = default)
    {
        if (OpenDelay > TimeSpan.Zero && cancel.WaitHandle.WaitOne(OpenDelay)) cancel.ThrowIfCancellationRequested();
        cancel.ThrowIfCancellationRequested();
        if (!List.Contains(device)) throw new CameraException("CAMERA_NONE", device.Id);
        if (RefuseWith is { } code) throw new CameraException(code, "fake");
        var chosen = size ?? Sizes(device).First(s => s.Width <= Cameras.DefaultMax.Width && s.Height <= Cameras.DefaultMax.Height);
        if (!Offered.Contains(chosen)) throw new CameraException("CAMERA_FORMAT", chosen.ToString());
        var picture = Synthetic.Make(Seed, chosen.Width, chosen.Height).Image;
        lock (_gate) { _openSessions++; _opened++; }
        return new Session(this, device, chosen, picture);
    }

    private sealed class Session : ICameraSession
    {
        private readonly FakeCamera _owner;
        private readonly RgbaImage _picture;
        private readonly CancellationTokenSource _stop = new();
        private readonly Thread _thread;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private CameraFrame? _latest;
        private volatile bool _running = true;
        private int _disposed;

        public Session(FakeCamera owner, CameraDevice device, CameraSize size, RgbaImage picture)
        {
            _owner = owner;
            Device = device;
            Size = size;
            _picture = picture;
            _thread = new Thread(Run) { IsBackground = true, Name = "fake-camera" };
            lock (owner._gate) owner._liveThreads++;
            _thread.Start();
        }

        public CameraDevice Device { get; }

        public CameraSize Size { get; }

        public CameraFrame? Latest => _disposed == 0 ? Volatile.Read(ref _latest) : null;

        public bool IsRunning => _running && _disposed == 0;

        public event Action<CameraFrame>? FrameArrived;

        public event Action<CameraException>? Failed;

        private void Run()
        {
            try
            {
                var period = TimeSpan.FromSeconds(1 / Math.Max(0.1, _owner.Fps));
                for (long n = 1; !_stop.IsCancellationRequested; n++)
                {
                    if (_owner.LoseAfter is { } lose && n > lose)
                    {
                        _running = false;
                        Failed?.Invoke(new CameraException("CAMERA_LOST", "fake"));
                        return;
                    }
                    // a new image each frame, as a real camera gives: a consumer may keep the one it took
                    var frame = new CameraFrame(_picture.Clone(), n, _clock.Elapsed);
                    Volatile.Write(ref _latest, frame);
                    FrameArrived?.Invoke(frame);
                    if (_stop.Token.WaitHandle.WaitOne(period)) break;
                }
            }
            finally
            {
                _running = false;
                lock (_owner._gate) _owner._liveThreads--;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _stop.Cancel();
            if (Thread.CurrentThread != _thread) _thread.Join(Cameras.CloseTimeout);
            Volatile.Write(ref _latest, null);
            lock (_owner._gate) _owner._openSessions--;
            _stop.Dispose();
        }
    }
}
