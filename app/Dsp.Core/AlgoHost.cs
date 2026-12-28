using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Dsp;

public enum AlgoState { NotInstalled, Stopped, Running, Failed }

/// <summary>Serializes native algorithm calls and owns their private, lazily created work folder.</summary>
public class AlgoHost : IDisposable
{
    public static readonly IReadOnlySet<string> Commands = new HashSet<string>(StringComparer.Ordinal)
        { "ping", "version", "ocr", "enhance", "image-load", "ocr-region", "formula-propose" };
    public static readonly IReadOnlySet<string> HandwritingCommands = new HashSet<string>(StringComparer.Ordinal)
        { "ping", "version", "handwriting", "handwriting-remember", "handwriting-memory", "handwriting-font", "handwriting-capture" };
    public static readonly IReadOnlySet<string> BgCommands = new HashSet<string>(StringComparer.Ordinal)
        { "ping", "version", "bg-remove" };
    public const string HandwritingProfile = "handwriting", BgProfile = "bg";
    public const long MemoryBytes = 512L * 1024 * 1024;
    public const long HandwritingMemoryBytes = 1536L * 1024 * 1024;
    public const long BgMemoryBytes = 8L * 1024 * 1024 * 1024;
    public const int MaxRequest = 4 * 1024 * 1024, MaxResponse = 24 * 1024 * 1024;
    public const int StderrKeep = 64 * 1024, ProcessesWithOcr = 2;
    public const string EnvCommand = "DSP_ALGO_WORKER";
    public static readonly IReadOnlyList<string> PythonFlags = ["-E", "-P", "-X", "utf8"];

    /// <summary>The one queue: native work (Exclusive), the work folder and Dispose. Shell.Tests' PythonService locks it
    /// too, so a test service call and native work still wait for each other (T163).</summary>
    protected readonly object Gate = new();
    private readonly string _sessionBase;
    private bool _disposed;

    public AlgoHost(IReadOnlyList<string>? command, string sessionBase, TimeSpan? timeout = null,
        IReadOnlyDictionary<string, string>? environment = null, int processes = 1, string? profile = null,
        string? userData = null, string? bgModel = null, Func<long>? availableMemory = null)
    {
        if (profile is not (null or HandwritingProfile or BgProfile)) throw new ArgumentException("unknown profile", nameof(profile));
        if ((profile == HandwritingProfile) != (userData is not null) || (userData is not null && !Path.IsPathFullyQualified(userData)))
            throw new ArgumentException("the handwriting profile needs a full user-data folder", nameof(userData));
        _sessionBase = sessionBase;
        UserData = userData;
        Profile = profile;
        State = AlgoState.Stopped;
    }

    // Compatibility for older native tests. This value is never used to start a process.
    public static IReadOnlyList<string> Locate(Func<string, string[], TimeSpan, string?>? run = null) => ["builtin"];
    public AlgoState State { get; private set; }
    public string? UserData { get; }
    public string? Profile { get; }
    public string? Problem => null;
    public string? SessionRoot { get; private set; }
    public int? ProcessId => null;
    public JsonObject? Handshake => null;
    public List<string> SentCommands { get; } = [];
    public IReadOnlySet<string> Allowed => Profile switch { BgProfile => BgCommands, HandwritingProfile => HandwritingCommands, _ => Commands };
    public IReadOnlyList<string>? Command => null;
    public string StderrTail => "";
    public long BgPeakMemoryBytes => 0;
    internal Func<string?>? TesseractPath { get; set; }
    internal string? ActiveTesseractPath => TesseractPath?.Invoke();

    public static bool HasBackgroundMemory(Func<long>? availableMemory = null) =>
        (availableMemory ?? AvailablePhysicalMemory)() >= BgMemoryBytes;

    internal T Exclusive<T>(Func<T> body, CancellationToken beforeSend)
    {
        lock (Gate)
        {
            beforeSend.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            return body();
        }
    }

    public string EnsureWorkRoot()
    {
        lock (Gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (SessionRoot is null)
            {
                Directory.CreateDirectory(_sessionBase);
                SessionRoot = Path.Combine(_sessionBase, "A-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(SessionRoot);
            }
            return SessionRoot;
        }
    }

    public string WorkFile(string name)
    {
        if (string.IsNullOrEmpty(name) || name != Path.GetFileName(name) || name is "." or ".." ||
            name.Contains('/') || name.Contains('\\') || name.Contains(':'))
            throw new AlgoException("PATH_NOT_ALLOWED");
        return Path.Combine(EnsureWorkRoot(), name);
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (SessionRoot is { } root)
            {
                for (int i = 0; i < 5 && Directory.Exists(root); i++)
                {
                    try { Directory.Delete(root, recursive: true); }
                    catch (IOException) { Thread.Sleep(100); }
                    catch (UnauthorizedAccessException) { Thread.Sleep(100); }
                }
                SessionRoot = null;
            }
        }
    }

    private static long AvailablePhysicalMemory()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref memory) ? (long)memory.AvailablePhysical : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Physical, AvailablePhysical, PageFile, AvailablePageFile, Virtual, AvailableVirtual, ExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
