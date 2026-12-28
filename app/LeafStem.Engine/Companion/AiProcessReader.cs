using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace LeafStem.Engine.Companion;

/// <summary>A process as Windows lists it: no right to it is needed.</summary>
public readonly record struct ProcNode(int Id, int Parent, string Name);

/// <summary>What Windows says about one process: where its program is, since when it runs, the processor time it used, its memory.</summary>
public sealed record ProcFacts(string Exe, DateTimeOffset Started, TimeSpan Cpu, long? Memory);

/// <summary>Where the AI task manager gets the processes: replaced in the tests (S6.82c 7).</summary>
public sealed record AiProcessSource(
    Func<IReadOnlyList<ProcNode>> Tree,
    Func<int, ProcFacts?> Facts,
    Func<int, string?> Script,
    Func<IReadOnlySet<int>> WithWindow);

/// <summary>S6.82c (spec 2, 6): this computer's processes, read only. Windows itself is asked with the least right there is
/// (PROCESS_QUERY_LIMITED_INFORMATION); another process's memory is never read and nothing is started or ended.</summary>
[SupportedOSPlatform("windows")]
public static class AiProcessReader
{
    public static AiProcessSource ThisComputer() => new(Tree, Facts, Script, WithWindow);

    public static IReadOnlyList<ProcNode> Tree()
    {
        var all = new List<ProcNode>();
        nint shot = CreateToolhelp32Snapshot(2, 0);
        if (shot == -1) return all;
        try
        {
            var e = new Entry { Size = (uint)Marshal.SizeOf<Entry>() };
            for (bool more = Process32FirstW(shot, ref e); more; more = Process32NextW(shot, ref e))
                all.Add(new((int)e.Id, (int)e.Parent, e.Exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? e.Exe[..^4] : e.Exe));
        }
        finally { CloseHandle(shot); }
        return all;
    }

    /// <summary>Null: it ended, or it may not be asked (a program with more rights).</summary>
    public static ProcFacts? Facts(int id)
    {
        nint h = OpenProcess(Limited, false, (uint)id);
        if (h == 0) return null;
        try
        {
            if (!GetProcessTimes(h, out long made, out _, out long kernel, out long user) || made <= 0) return null;
            var path = new StringBuilder(2048);
            int length = path.Capacity;
            string exe = QueryFullProcessImageNameW(h, 0, path, ref length) ? path.ToString(0, length) : "";
            var m = new Memory { Size = (uint)Marshal.SizeOf<Memory>() };
            long? memory = K32GetProcessMemoryInfo(h, ref m, m.Size) ? (long)m.Private : null;
            return new(exe, new DateTimeOffset(DateTime.FromFileTimeUtc(made)), TimeSpan.FromTicks(kernel + user), memory);
        }
        finally { CloseHandle(h); }
    }

    /// <summary>The script a node.exe runs: the first argument that is not an option. The rest of the command line (there may be keys in
    /// it) is dropped here: never returned, shown, kept or recorded (spec 2).</summary>
    public static string? Script(int id)
    {
        nint h = OpenProcess(Limited, false, (uint)id);
        if (h == 0) return null;
        nint buffer = 0;
        try
        {
            _ = NtQueryInformationProcess(h, CommandLine, 0, 0, out uint need);
            if (need is < 16 or > 1 << 20) return null;
            buffer = Marshal.AllocHGlobal((int)need);
            if (NtQueryInformationProcess(h, CommandLine, buffer, need, out _) != 0) return null;
            int bytes = (ushort)Marshal.ReadInt16(buffer);          // UNICODE_STRING: its length, then where its letters are (in our buffer)
            nint text = Marshal.ReadIntPtr(buffer, nint.Size);
            return text == 0 ? null : AiProcessList.ScriptIn(Marshal.PtrToStringUni(text, bytes / 2));
        }
        finally
        {
            if (buffer != 0) Marshal.FreeHGlobal(buffer);
            CloseHandle(h);
        }
    }

    public static IReadOnlySet<int> WithWindow()
    {
        var ids = new HashSet<int>();
        EnumWindows((w, _) =>
        {
            if (IsWindowVisible(w) && GetWindowTextLengthW(w) > 0 && GetWindowThreadProcessId(w, out uint id) != 0) ids.Add((int)id);
            return true;
        }, 0);
        return ids;
    }

    private const uint Limited = 0x1000;          // PROCESS_QUERY_LIMITED_INFORMATION
    private const int CommandLine = 60;          // ProcessCommandLineInformation (Windows 8.1 and later): Windows copies it, no memory is read

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Entry
    {
        public uint Size, Usage, Id;
        public nuint Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Memory
    {
        public uint Size, Faults;
        public nuint PeakSet, Set, PeakPaged, Paged, PeakNonPaged, NonPaged, PageFile, PeakPageFile, Private;
    }

    private delegate bool EachWindow(nint window, nint data);

    [DllImport("kernel32.dll")] private static extern nint CreateToolhelp32Snapshot(uint flags, uint process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32FirstW(nint shot, ref Entry e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32NextW(nint shot, ref Entry e);
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint id);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetProcessTimes(nint h, out long made, out long ended, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryFullProcessImageNameW(nint h, uint flags, StringBuilder path, ref int length);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool K32GetProcessMemoryInfo(nint h, ref Memory m, uint size);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(nint h, int what, nint buffer, uint size, out uint need);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EachWindow each, nint data);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
}
