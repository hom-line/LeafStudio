using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DuplexScanPDF.Imaging.Camera;

/// <summary>A Windows capture device read through a synchronous Media Foundation source reader.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class MediaFoundationCamera : ICamera
{
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(5);

    public IReadOnlyList<CameraDevice> Devices() => OnMta<IReadOnlyList<CameraDevice>>(() =>
    {
        using var platform = new Platform();
        var attributes = VideoAttributes();
        nint devices = 0;
        uint count = 0;
        try
        {
            using var native = new ComPointer<IMFAttributes>(attributes);
            int hr = MFEnumDeviceSources(native.Value, out devices, out count);
            if (IsMissing(hr)) return [];
            Check(hr);
            var list = new List<CameraDevice>();
            for (int i = 0; i < count; i++)
            {
                nint pointer = Marshal.ReadIntPtr(devices, i * IntPtr.Size);
                var item = (IMFAttributes)Marshal.GetObjectForIUnknown(pointer);
                try
                {
                    string? id = StringAttribute(item, SymbolicLink);
                    if (id is null) continue;
                    string name = StringAttribute(item, FriendlyName) ?? $"Camera {i + 1}";
                    list.Add(new(id, name));
                }
                finally { Release(item); }
            }
            return list;
        }
        finally
        {
            if (devices != 0)
            {
                for (int i = 0; i < count; i++) Marshal.Release(Marshal.ReadIntPtr(devices, i * IntPtr.Size));
                Marshal.FreeCoTaskMem(devices);
            }
            Release(attributes);
        }
    });

    public IReadOnlyList<CameraSize> Sizes(CameraDevice device) => OnMta<IReadOnlyList<CameraSize>>(() =>
    {
        using var platform = new Platform();
        using var reader = new Reader(device);
        reader.Initialize();
        return [.. reader.NativeTypes().Select(type => type.Size).Distinct()
            .OrderByDescending(size => (long)size.Width * size.Height)
            .ThenByDescending(size => size.Width)];
    });

    public ICameraSession Open(CameraDevice device, CameraSize? size, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        var session = new Session(device, size);
        try
        {
            session.Ready.WaitAsync(OpenTimeout, cancel).GetAwaiter().GetResult();
            cancel.ThrowIfCancellationRequested();
            return session;
        }
        catch (TimeoutException)
        {
            session.Dispose();
            throw new CameraException("CAMERA_FAILED", "Timed out waiting for the first camera frame.");
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    internal static CameraSize SelectDefaultSize(IEnumerable<CameraSize> sizes)
    {
        var byArea = sizes.OrderByDescending(size => (long)size.Width * size.Height)
            .ThenByDescending(size => size.Width).ToArray();
        return byArea.FirstOrDefault(size => size.Width <= Cameras.DefaultMax.Width && size.Height <= Cameras.DefaultMax.Height,
            byArea.LastOrDefault());
    }

    private static T OnMta<T>(Func<T> work) =>
        Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA ? work() : Task.Run(work).GetAwaiter().GetResult();

    private sealed class Session : ICameraSession
    {
        private readonly object _gate = new();
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Thread _thread;
        private Reader? _reader;
        private CameraFrame? _latest;
        private volatile bool _stopping, _running = true;

        internal Session(CameraDevice device, CameraSize? requested)
        {
            Device = device;
            _thread = new Thread(() => Run(requested)) { IsBackground = true, Name = "media-foundation-camera" };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        public CameraDevice Device { get; }
        public CameraSize Size { get; private set; }
        public CameraFrame? Latest => _stopping ? null : Volatile.Read(ref _latest);
        public bool IsRunning => _running && !_stopping;
        public event Action<CameraFrame>? FrameArrived;
        public event Action<CameraException>? Failed;
        internal Task Ready => _ready.Task;

        private void Run(CameraSize? requested)
        {
            CameraException? failure = null;
            try
            {
                if (_stopping) return;
                using var platform = new Platform();
                if (_stopping) return;
                using var reader = new Reader(Device);
                lock (_gate)
                {
                    if (_stopping) return;
                    _reader = reader;
                }

                try
                {
                    reader.Initialize();
                    if (_stopping) return;
                    Size = reader.Configure(requested);
                    long sequence = 0;
                    while (!_stopping)
                    {
                        var image = reader.Read(Size);
                        if (image is null) continue;
                        var frame = new CameraFrame(image, ++sequence, _clock.Elapsed);
                        lock (_gate)
                        {
                            if (_stopping) break;
                            Volatile.Write(ref _latest, frame);
                            _ready.TrySetResult();
                        }
                        FrameArrived?.Invoke(frame);
                    }
                }
                finally
                {
                    lock (_gate) _reader = null;
                }
            }
            catch (Exception ex)
            {
                failure = ex as CameraException ?? new CameraException("CAMERA_FAILED", $"HRESULT 0x{ex.HResult:X8}");
            }
            finally
            {
                _running = false;
                if (!_ready.Task.IsCompleted)
                {
                    if (_stopping) _ready.TrySetCanceled();
                    else _ready.TrySetException(failure ?? new CameraException("CAMERA_FAILED"));
                }
                else if (!_stopping && failure is not null) Failed?.Invoke(failure);
            }
        }

        private void Stop()
        {
            lock (_gate)
            {
                if (_stopping) return;
                _stopping = true;
                Volatile.Write(ref _latest, null);
                _reader?.Interrupt();
            }
        }

        public void Dispose()
        {
            Stop();
            if (Thread.CurrentThread != _thread) _thread.Join(Cameras.CloseTimeout);
        }
    }

    private sealed class Reader : IDisposable
    {
        private readonly IMFMediaSource _source;
        private IMFSourceReader? _reader;
        private Task? _shutdown;
        private int _stride;

        internal Reader(CameraDevice device)
        {
            var attributes = VideoAttributes();
            try
            {
                Check(attributes.SetString(in SymbolicLink, device.Id));
                using var native = new ComPointer<IMFAttributes>(attributes);
                Check(MFCreateDeviceSource(native.Value, out nint source));
                _source = Own<IMFMediaSource>(source);
            }
            finally { Release(attributes); }
        }

        internal void Initialize()
        {
            Check(MFCreateAttributes(out nint pointer, 2));
            var attributes = Own<IMFAttributes>(pointer);
            try
            {
                Check(attributes.SetUINT32(in EnableVideoProcessing, 1));
                Check(attributes.SetUINT32(in DisconnectSourceOnShutdown, 1));
                using var source = new ComPointer<IMFMediaSource>(_source);
                using var options = new ComPointer<IMFAttributes>(attributes);
                Check(MFCreateSourceReaderFromMediaSource(source.Value, options.Value, out nint reader));
                _reader = Own<IMFSourceReader>(reader);
                Check(_reader.SetStreamSelection(AllStreams, 0));
                Check(_reader.SetStreamSelection(VideoStream, 1));
            }
            finally { Release(attributes); }
        }

        internal IEnumerable<(uint Index, CameraSize Size)> NativeTypes()
        {
            for (uint index = 0; ; index++)
            {
                int hr = _reader!.GetNativeMediaType(VideoStream, index, out nint pointer);
                if (hr == NoMoreTypes) yield break;
                Check(hr);
                var type = Own<IMFMediaType>(pointer);
                CameraSize size;
                try { size = FrameSizeOf((IMFAttributes)type); }
                finally { Release(type); }
                if (size.Width > 0 && size.Height > 0) yield return (index, size);
            }
        }

        internal CameraSize Configure(CameraSize? requested)
        {
            var choices = NativeTypes().ToArray();
            var size = requested ?? SelectDefaultSize(choices.Select(choice => choice.Size));
            if (!choices.Any(choice => choice.Size == size) || (long)size.Width * size.Height > RgbaImage.MaxPixels)
                throw new CameraException("CAMERA_FORMAT", size.ToString());

            Check(MFCreateMediaType(out nint outputPointer));
            var output = Own<IMFMediaType>(outputPointer);
            try
            {
                var attrs = (IMFAttributes)output;
                Check(attrs.SetGUID(in MajorType, in Video));
                Check(attrs.SetGUID(in Subtype, in Rgb32));
                Check(attrs.SetUINT64(in FrameSize, ((ulong)size.Width << 32) | (uint)size.Height));
                int lastError = InvalidMediaType;
                foreach (var choice in choices.Where(choice => choice.Size == size))
                {
                    Check(_reader!.GetNativeMediaType(VideoStream, choice.Index, out nint nativePointer));
                    var native = Own<IMFMediaType>(nativePointer);
                    try { lastError = _reader.SetCurrentMediaType(VideoStream, 0, native); }
                    finally { Release(native); }
                    if (lastError >= 0) lastError = _reader.SetCurrentMediaType(VideoStream, 0, output);
                    if (lastError >= 0)
                    {
                        UpdateFormat(size);
                        return size;
                    }
                    if (ErrorCode(lastError, reading: false) != "CAMERA_FAILED") Check(lastError);
                }
                throw new CameraException("CAMERA_FORMAT", $"HRESULT 0x{lastError:X8}");
            }
            finally { Release(output); }
        }

        private void UpdateFormat(CameraSize size)
        {
            Check(_reader!.GetCurrentMediaType(VideoStream, out nint pointer));
            var type = Own<IMFMediaType>(pointer);
            try
            {
                var attrs = (IMFAttributes)type;
                if (FrameSizeOf(attrs) != size || attrs.GetGUID(in Subtype, out Guid subtype) < 0 || subtype != Rgb32)
                    throw new CameraException("CAMERA_FORMAT", "The source reader changed its RGB32 output format.");
                // Linear RGB32 is bottom-up by default. A 2D buffer reports the actual signed pitch.
                _stride = attrs.GetUINT32(in DefaultStride, out uint stride) >= 0 ? unchecked((int)stride) : -size.Width * 4;
            }
            finally { Release(type); }
        }

        internal RgbaImage? Read(CameraSize size)
        {
            int hr = _reader!.ReadSample(VideoStream, 0, out _, out uint flags, out _, out nint pointer);
            try
            {
                Check(hr, reading: true);
                if ((flags & (ReaderError | EndOfStream)) != 0)
                    throw new CameraException("CAMERA_LOST", $"Source reader flags 0x{flags:X}");
                if ((flags & CurrentMediaTypeChanged) != 0) UpdateFormat(size);
                if (pointer == 0) return null;
                var sample = (IMFSample)Marshal.GetObjectForIUnknown(pointer);
                try
                {
                    Check(sample.ConvertToContiguousBuffer(out nint bufferPointer), reading: true);
                    var buffer = Own<IMFMediaBuffer>(bufferPointer);
                    try { return CopyRgb32(buffer, size, _stride); }
                    finally { Release(buffer); }
                }
                finally { Release(sample); }
            }
            finally { if (pointer != 0) Marshal.Release(pointer); }
        }

        // Shutdown can unblock a synchronous ReadSample. Its worker holds the source until it returns.
        internal void Interrupt() => _shutdown = Task.Run(() => { _source.Shutdown(); });

        public void Dispose()
        {
            try
            {
                if (_shutdown is { } stopping) stopping.GetAwaiter().GetResult();
                else _source.Shutdown();
            }
            finally
            {
                try { Release(_reader); }
                finally { Release(_source); }
            }
        }
    }

    private static RgbaImage CopyRgb32(IMFMediaBuffer buffer, CameraSize size, int defaultStride)
    {
        int rowBytes = checked(size.Width * 4);
        if (buffer is IMF2DBuffer2 surface)
        {
            Check(surface.Lock2DSize(1, out nint top, out int pitch, out nint start, out uint length), reading: true);
            try { return CopyRows(top, pitch, start, length, size, rowBytes); }
            finally { surface.Unlock2D(); }
        }
        if (buffer is IMF2DBuffer surface2D)
        {
            Check(surface2D.Lock2D(out nint top, out int pitch), reading: true);
            try { return CopyRows(top, pitch, top + (nint)(pitch < 0 ? (size.Height - 1) * (long)pitch : 0),
                Math.Abs((long)pitch) * size.Height, size, rowBytes); }
            finally { surface2D.Unlock2D(); }
        }

        Check(buffer.Lock(out nint data, out _, out uint bytes), reading: true);
        try
        {
            long offset = defaultStride < 0 ? (size.Height - 1) * -(long)defaultStride : 0;
            return CopyRows(data + (nint)offset, defaultStride, data, bytes, size, rowBytes);
        }
        finally { buffer.Unlock(); }
    }

    private static RgbaImage CopyRows(nint top, int stride, nint start, long length, CameraSize size, int rowBytes)
    {
        long first = top - start, last = first + (size.Height - 1L) * stride;
        if (top == 0 || start == 0 || Math.Abs((long)stride) < rowBytes ||
            Math.Min(first, last) < 0 || Math.Max(first, last) + rowBytes > length)
            throw new CameraException("CAMERA_FORMAT", "Invalid RGB32 buffer stride or length.");

        var image = new RgbaImage(size.Width, size.Height);
        if (stride == rowBytes) Marshal.Copy(top, image.Data, 0, image.Data.Length);
        else
            for (int row = 0; row < size.Height; row++)
                Marshal.Copy(top + (nint)(row * (long)stride), image.Data, row * rowBytes, rowBytes);

        var pixels = image.Data;
        for (int pixel = 0; pixel < pixels.Length; pixel += 4)
        {
            (pixels[pixel], pixels[pixel + 2]) = (pixels[pixel + 2], pixels[pixel]);
            pixels[pixel + 3] = 255;
        }
        return image;
    }

    private static IMFAttributes VideoAttributes()
    {
        Check(MFCreateAttributes(out nint pointer, 2));
        var attributes = Own<IMFAttributes>(pointer);
        try
        {
            Check(attributes.SetGUID(in SourceType, in VideoCapture));
            return attributes;
        }
        catch
        {
            Release(attributes);
            throw;
        }
    }

    private static CameraSize FrameSizeOf(IMFAttributes attributes) =>
        attributes.GetUINT64(in FrameSize, out ulong value) >= 0 ? new((int)(value >> 32), (int)value) : default;

    private static string? StringAttribute(IMFAttributes attributes, Guid key)
    {
        int hr = attributes.GetAllocatedString(in key, out nint value, out uint length);
        try
        {
            if (hr < 0 || value == 0 || length == 0 || length > int.MaxValue) return null;
            string text = Marshal.PtrToStringUni(value, (int)length);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        finally { Marshal.FreeCoTaskMem(value); }
    }

    private static T Own<T>(nint pointer) where T : class
    {
        try { return (T)Marshal.GetObjectForIUnknown(pointer); }
        finally { Marshal.Release(pointer); }
    }

    private static void Release(object? value)
    {
        if (value is not null) Marshal.ReleaseComObject(value);
    }

    private readonly ref struct ComPointer<T>(T value) where T : class
    {
        internal nint Value { get; } = Marshal.GetComInterfaceForObject<T, T>(value);

        public void Dispose() => Marshal.Release(Value);
    }

    private static bool IsMissing(int hr) => unchecked((uint)hr) is 0xC00D36D5 or 0xC00DABE0 or 0x80070490 or 0x8007048F or 0x80070002;

    private static string ErrorCode(int hr, bool reading)
    {
        if (IsMissing(hr)) return reading ? "CAMERA_LOST" : "CAMERA_NONE";
        return unchecked((uint)hr) switch
        {
            0x80070005 => "CAMERA_DENIED",
            0xC00D3EA3 or 0xC00D3704 or 0xC00D4E24 or 0x80041002 or 0x80070020 or 0x800700AA => "CAMERA_BUSY",
            0xC00D3EA2 => reading ? "CAMERA_LOST" : "CAMERA_NONE",
            _ => "CAMERA_FAILED",
        };
    }

    private static void Check(int hr, bool reading = false)
    {
        if (hr < 0) throw new CameraException(ErrorCode(hr, reading), $"HRESULT 0x{hr:X8}");
    }

    private sealed class Platform : IDisposable
    {
        internal Platform() => Check(MFStartup(0x00020070, 0));

        public void Dispose() => MFShutdown();
    }

    private const uint VideoStream = 0xfffffffc, AllStreams = 0xfffffffe;
    private const uint ReaderError = 0x1, EndOfStream = 0x2, CurrentMediaTypeChanged = 0x20;
    private const int NoMoreTypes = unchecked((int)0xC00D36B9), InvalidMediaType = unchecked((int)0xC00D36B4);
    private static readonly Guid SourceType = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
    private static readonly Guid VideoCapture = new("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
    private static readonly Guid SymbolicLink = new("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f");
    private static readonly Guid FriendlyName = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
    private static readonly Guid EnableVideoProcessing = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    private static readonly Guid DisconnectSourceOnShutdown = new("56b67165-219e-456d-a22e-2d3004c7fe56");
    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid Rgb32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");

    [LibraryImport("mfplat.dll")]
    private static partial int MFStartup(uint version, uint flags);

    [LibraryImport("mfplat.dll")]
    private static partial int MFShutdown();

    [LibraryImport("mfplat.dll")]
    private static partial int MFCreateAttributes(out nint attributes, uint initialSize);

    [LibraryImport("mfplat.dll")]
    private static partial int MFCreateMediaType(out nint type);

    [LibraryImport("mf.dll")]
    private static partial int MFEnumDeviceSources(nint attributes, out nint devices, out uint count);

    [LibraryImport("mf.dll")]
    private static partial int MFCreateDeviceSource(nint attributes, out nint source);

    [LibraryImport("mfreadwrite.dll")]
    private static partial int MFCreateSourceReaderFromMediaSource(nint source, nint attributes, out nint reader);

    // The slots follow mfobjects.h, mfidl.h and mfreadwrite.h. The unused methods only reserve their vtable slots.
    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFAttributes
    {
        void GetItem();
        void GetItemType();
        void CompareItem();
        void Compare();
        [PreserveSig] int GetUINT32(in Guid key, out uint value);
        [PreserveSig] int GetUINT64(in Guid key, out ulong value);
        void GetDouble();
        [PreserveSig] int GetGUID(in Guid key, out Guid value);
        void GetStringLength();
        void GetString();
        [PreserveSig] int GetAllocatedString(in Guid key, out nint value, out uint length);
        void GetBlobSize();
        void GetBlob();
        void GetAllocatedBlob();
        void GetUnknown();
        void SetItem();
        void DeleteItem();
        void DeleteAllItems();
        [PreserveSig] int SetUINT32(in Guid key, uint value);
        [PreserveSig] int SetUINT64(in Guid key, ulong value);
        void SetDouble();
        [PreserveSig] int SetGUID(in Guid key, in Guid value);
        [PreserveSig] int SetString(in Guid key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        void SetBlob();
        void SetUnknown();
        void LockStore();
        void UnlockStore();
        void GetCount();
        void GetItemByIndex();
        void CopyAllItems();
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaType { }

    [ComImport, Guid("279a808d-aec7-40c8-9c6b-a6b492c78a66"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaSource
    {
        void GetEvent();
        void BeginGetEvent();
        void EndGetEvent();
        void QueueEvent();
        void GetCharacteristics();
        void CreatePresentationDescriptor();
        void Start();
        void Stop();
        void Pause();
        [PreserveSig] int Shutdown();
    }

    [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSourceReader
    {
        void GetStreamSelection();
        [PreserveSig] int SetStreamSelection(uint stream, int selected);
        [PreserveSig] int GetNativeMediaType(uint stream, uint index, out nint type);
        [PreserveSig] int GetCurrentMediaType(uint stream, out nint type);
        [PreserveSig] int SetCurrentMediaType(uint stream, nint reserved, IMFMediaType type);
        void SetCurrentPosition();
        [PreserveSig] int ReadSample(uint stream, uint control, out uint actualStream, out uint flags, out long time, out nint sample);
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSample
    {
        // IMFAttributes' 30 slots, followed by the first eight IMFSample slots.
        void _VtblGap1_38();
        [PreserveSig] int ConvertToContiguousBuffer(out nint buffer);
    }

    [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out nint data, out uint capacity, out uint length);
        [PreserveSig] int Unlock();
    }

    [ComImport, Guid("7dc9d5f9-9ed9-44ec-9bbf-0600bb589fbb"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMF2DBuffer
    {
        [PreserveSig] int Lock2D(out nint top, out int pitch);
        [PreserveSig] int Unlock2D();
    }

    [ComImport, Guid("33ae5ea6-4316-436f-8ddd-d73d22f829ec"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMF2DBuffer2
    {
        void Lock2D();
        [PreserveSig] int Unlock2D();
        void GetScanline0AndPitch();
        void IsContiguousFormat();
        void GetContiguousLength();
        void ContiguousCopyTo();
        void ContiguousCopyFrom();
        [PreserveSig] int Lock2DSize(int flags, out nint top, out int pitch, out nint start, out uint length);
    }
}
