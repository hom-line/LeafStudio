using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DuplexScanPDF.Dsp;

/// <summary>A worker code such as WORKER_TIMEOUT or IPC_ID_VERSION_MISMATCH (codes only, never a path).</summary>
public sealed class AlgoException(string code, string detail = "") : Exception(detail.Length > 0 ? code + ": " + detail : code)
{
    public string Code { get; } = code;
}

/// <summary>Windows Job Object: kill-on-close, a limit on active processes (1 unless the caller says otherwise),
/// per-process memory cap (as worker_ipc._JobObject and the notes' DspEngineWorker).
/// Construction fails (fail closed) when any step fails.</summary>
internal sealed class WorkerJob : IDisposable
{
    private IntPtr _handle;

    public WorkerJob(Process process, long memoryBytes, int activeProcesses = 1)
    {
        _handle = Native.CreateJobObjectW(IntPtr.Zero, null);
        if (_handle == IntPtr.Zero) throw new AlgoException("JOB_OBJECT_FAILED", "create");
        try
        {
            var info = new Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            // S6.49: 0 and 0 = only ended with Leaf Studio (a command, an MCP server: their own processes and memory are theirs)
            info.BasicLimitInformation.LimitFlags = Native.KillOnJobClose | (memoryBytes > 0 ? Native.ProcessMemory : 0) | (activeProcesses > 0 ? Native.ActiveProcess : 0);
            info.BasicLimitInformation.ActiveProcessLimit = (uint)Math.Clamp(activeProcesses, 1, 4);
            info.ProcessMemoryLimit = (UIntPtr)(ulong)memoryBytes;
            int size = Marshal.SizeOf<Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, buf, false);
                if (!Native.SetInformationJobObject(_handle, 9, buf, (uint)size)) throw new AlgoException("JOB_OBJECT_FAILED", "limit");
            }
            finally { Marshal.FreeHGlobal(buf); }
            if (!Native.AssignProcessToJobObject(_handle, process.Handle)) throw new AlgoException("JOB_OBJECT_FAILED", "assign");
        }
        catch { Dispose(); throw; }
    }

    /// <summary>S6.49 (agy649 #3): everything the process starts ends when Leaf Studio ends, however it ends.</summary>
    public static WorkerJob? EndWithLeaf(Process process)
    {
        try { return new WorkerJob(process, 0, 0); }
        catch (Exception e) when (e is AlgoException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>S6.60: ends every process in the job now and waits until Windows has (at most <paramref name="milliseconds"/>).
    /// False: some were still ending.</summary>
    public bool EndAll(int milliseconds)
    {
        if (_handle == IntPtr.Zero) return true;
        Native.TerminateJobObject(_handle, 1);
        for (long end = Environment.TickCount64 + milliseconds; ; Thread.Sleep(5))
        {
            if (Native.QueryAccounting(_handle, 1, out Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION now,
                (uint)Marshal.SizeOf<Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>(), IntPtr.Zero) && now.ActiveProcesses == 0) return true;
            if (Environment.TickCount64 > end) return false;
        }
    }

    /// <summary>S6.77: nothing in the job runs any more (asks only; ends nothing).</summary>
    public bool Idle => _handle == IntPtr.Zero
        || Native.QueryAccounting(_handle, 1, out Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION now, (uint)Marshal.SizeOf<Native.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>(), IntPtr.Zero)
            && now.ActiveProcesses == 0;

    public void Dispose()
    {
        if (_handle != IntPtr.Zero) { Native.CloseHandle(_handle); _handle = IntPtr.Zero; }
    }

    internal long PeakProcessMemoryBytes => _handle != IntPtr.Zero &&
        Native.QueryInformationJobObject(_handle, 9, out var info,
            (uint)Marshal.SizeOf<Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>(), IntPtr.Zero)
        ? (long)info.PeakProcessMemoryUsed.ToUInt64() : 0;

    /// <summary>Inspect the limits of the Job Object containing the current process (test helper).</summary>
    internal static (uint Flags, uint Processes, ulong MemoryBytes)? CurrentLimits() =>
        Native.QueryInformationJobObject(IntPtr.Zero, 9, out var info,
            (uint)Marshal.SizeOf<Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>(), IntPtr.Zero)
            ? (info.BasicLimitInformation.LimitFlags, info.BasicLimitInformation.ActiveProcessLimit,
                info.ProcessMemoryLimit.ToUInt64()) : null;

    private static class Native
    {
        public const uint ActiveProcess = 0x8, ProcessMemory = 0x100, KillOnJobClose = 0x2000;

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_BASIC_ACCOUNTING_INFORMATION
        {
            public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
            public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool TerminateJobObject(IntPtr job, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "QueryInformationJobObject")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool QueryAccounting(IntPtr job, int kind, out JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info, uint size, IntPtr returned);

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct IO_COUNTERS { public ulong A, B, C, D, E, F; }

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool QueryInformationJobObject(IntPtr job, int infoClass,
            out JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint length, IntPtr returnedLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr handle);
    }
}
