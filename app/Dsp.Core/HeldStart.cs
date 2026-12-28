using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DuplexScanPDF.Dsp;

/// <summary>S6.77 (Q1 A #3): starts a program held still (CREATE_SUSPENDED), so that its job can be set before it runs a single
/// instruction; whatever it starts later is in the job from its first moment. Builds the command line, the environment and
/// the redirected streams the way <see cref="Process.Start()"/> does, and passes the child only its three standard handles
/// (PROC_THREAD_ATTRIBUTE_HANDLE_LIST).</summary>
internal sealed class HeldStart : IDisposable
{
    private const uint CreateSuspended = 0x4, CreateUnicodeEnvironment = 0x400, ExtendedStartupInfoPresent = 0x80000, CreateNoWindow = 0x08000000;
    private const int StartfUseStdHandles = 0x100;
    private static readonly IntPtr HandleListAttribute = 0x20002;

    private IntPtr _process, _thread;

    public int Id { get; private set; }
    public StreamWriter? Input { get; private set; }
    public StreamReader? Output { get; private set; }
    public StreamReader? Error { get; private set; }

    /// <summary>Starts the program held still; <see cref="Resume"/> lets it run. Throws <see cref="Win32Exception"/>.</summary>
    public static HeldStart Start(ProcessStartInfo info)
    {
        var launch = new HeldStart();
        var parentEnds = new List<SafeFileHandle>();
        var childEnds = new List<SafeFileHandle>();
        try
        {
            SafeFileHandle input = Child(info.RedirectStandardInput, childIsReader: true, out var inParent);
            SafeFileHandle output = Child(info.RedirectStandardOutput, childIsReader: false, out var outParent);
            SafeFileHandle error = Child(info.RedirectStandardError, childIsReader: false, out var errParent);
            childEnds.AddRange([input, output, error]);
            parentEnds.AddRange(new[] { inParent, outParent, errParent }.OfType<SafeFileHandle>());

            var startup = new STARTUPINFOEX();
            startup.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
            startup.StartupInfo.dwFlags = StartfUseStdHandles;
            startup.StartupInfo.hStdInput = input.DangerousGetHandle();
            startup.StartupInfo.hStdOutput = output.DangerousGetHandle();
            startup.StartupInfo.hStdError = error.DangerousGetHandle();

            IntPtr[] inherit = [input.DangerousGetHandle(), output.DangerousGetHandle(), error.DangerousGetHandle()];
            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            startup.lpAttributeList = Marshal.AllocHGlobal(size);
            IntPtr list = Marshal.AllocHGlobal(IntPtr.Size * inherit.Length);
            try
            {
                Marshal.Copy(inherit, 0, list, inherit.Length);
                if (!InitializeProcThreadAttributeList(startup.lpAttributeList, 1, 0, ref size)) throw new Win32Exception();
                try
                {
                    if (!UpdateProcThreadAttribute(startup.lpAttributeList, 0, HandleListAttribute, list, (IntPtr)(IntPtr.Size * inherit.Length), IntPtr.Zero, IntPtr.Zero))
                        throw new Win32Exception();
                    var commandLine = new StringBuilder(CommandLine(info));
                    string? folder = string.IsNullOrEmpty(info.WorkingDirectory) ? null : info.WorkingDirectory;
                    uint flags = CreateSuspended | CreateUnicodeEnvironment | ExtendedStartupInfoPresent | (info.CreateNoWindow ? CreateNoWindow : 0);
                    // only the three standard handles are passed (the list), so other starts at the same time get none of them
                    if (!CreateProcessW(null, commandLine, IntPtr.Zero, IntPtr.Zero, true, flags, EnvironmentBlock(info), folder, ref startup, out var made))
                        throw new Win32Exception();
                    launch._process = made.hProcess;
                    launch._thread = made.hThread;
                    launch.Id = made.dwProcessId;
                }
                finally { DeleteProcThreadAttributeList(startup.lpAttributeList); }
            }
            finally
            {
                Marshal.FreeHGlobal(list);
                Marshal.FreeHGlobal(startup.lpAttributeList);
            }

            if (inParent is not null)
                launch.Input = new StreamWriter(new FileStream(inParent, FileAccess.Write, 4096, false), info.StandardInputEncoding ?? Console(GetConsoleCP()), 4096) { AutoFlush = true };
            if (outParent is not null)
                launch.Output = new StreamReader(new FileStream(outParent, FileAccess.Read, 4096, false), info.StandardOutputEncoding ?? Console(GetConsoleOutputCP()), true, 4096);
            if (errParent is not null)
                launch.Error = new StreamReader(new FileStream(errParent, FileAccess.Read, 4096, false), info.StandardErrorEncoding ?? Console(GetConsoleOutputCP()), true, 4096);
            parentEnds.Clear();          // the streams own them now
            return launch;
        }
        catch
        {
            foreach (var h in parentEnds) h.Dispose();
            launch.Dispose(kill: true);
            throw;
        }
        finally
        {
            foreach (var h in childEnds) h.Dispose();          // the child has its own copies
        }
    }

    /// <summary>The child's end (inheritable) and, when redirected, the parent's end (not inheritable). Not redirected: NUL.</summary>
    private static SafeFileHandle Child(bool redirected, bool childIsReader, out SafeFileHandle? parent)
    {
        var inheritable = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), bInheritHandle = true };
        if (!redirected)
        {
            parent = null;
            var nul = CreateFileW("NUL", childIsReader ? 0x80000000u : 0x40000000u, 3, ref inheritable, 3, 0, IntPtr.Zero);
            if (nul.IsInvalid) throw new Win32Exception();
            return nul;
        }
        if (!CreatePipe(out var read, out var write, ref inheritable, 0)) throw new Win32Exception();
        var (child, mine) = childIsReader ? (read, write) : (write, read);
        if (!SetHandleInformation(mine, 1, 0))
        {
            int code = Marshal.GetLastWin32Error();
            child.Dispose();
            mine.Dispose();
            throw new Win32Exception(code);
        }
        parent = mine;
        return child;
    }

    /// <summary>As Process does when the caller names no encoding: the console's code page, without a byte-order mark.</summary>
    private static Encoding Console(uint codePage)
    {
        try
        {
            if (codePage == 0) codePage = (uint)CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
            var e = Encoding.GetEncoding((int)codePage);
            return e.CodePage == Encoding.UTF8.CodePage ? new UTF8Encoding(false) : e;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException) { return new UTF8Encoding(false); }
    }

    /// <summary>"file" and the arguments, quoted as Process quotes them (PasteArguments).</summary>
    internal static string CommandLine(ProcessStartInfo info)
    {
        var line = new StringBuilder();
        string file = info.FileName.Trim();
        bool quoted = file.Length > 1 && file.StartsWith('"') && file.EndsWith('"');
        if (!quoted) line.Append('"');
        line.Append(file);
        if (!quoted) line.Append('"');
        if (info.ArgumentList.Count > 0)
            foreach (string a in info.ArgumentList) Argument(line, a);
        else if (!string.IsNullOrEmpty(info.Arguments)) line.Append(' ').Append(info.Arguments);
        return line.ToString();
    }

    private static void Argument(StringBuilder line, string a)
    {
        line.Append(' ');
        if (a.Length > 0 && !a.Any(c => char.IsWhiteSpace(c) || c == '"'))
        {
            line.Append(a);
            return;
        }
        line.Append('"');
        for (int i = 0; i < a.Length;)
        {
            char c = a[i++];
            if (c == '\\')
            {
                int slashes = 1;
                while (i < a.Length && a[i] == '\\') { i++; slashes++; }
                if (i == a.Length) line.Append('\\', slashes * 2);
                else if (a[i] == '"')
                {
                    line.Append('\\', slashes * 2 + 1).Append('"');
                    i++;
                }
                else line.Append('\\', slashes);
            }
            else if (c == '"') line.Append("\\\"");
            else line.Append(c);
        }
        line.Append('"');
    }

    private static string EnvironmentBlock(ProcessStartInfo info)
    {
        var keys = info.Environment.Keys.ToArray();
        Array.Sort(keys, StringComparer.OrdinalIgnoreCase);
        var block = new StringBuilder();
        foreach (string k in keys) block.Append(k).Append('=').Append(info.Environment[k]).Append('\0');
        return block.Append('\0').ToString();
    }

    /// <summary>S6.77 (Q1 A #4): starts it held still, puts it in a job of its own (ended with Leaf Studio, see <see cref="WorkerJob"/>)
    /// and lets it run. No job: the program never ran and this throws <see cref="AlgoException"/> JOB_OBJECT_FAILED.</summary>
    public static HeldProgram Run(ProcessStartInfo info)
    {
        var launch = Start(info);
        Process? process = null;
        WorkerJob? job = null;
        try
        {
            process = Process.GetProcessById(launch.Id);
            process.EnableRaisingEvents = true;
            job = new WorkerJob(process, 0, 0);
            launch.Resume();
        }
        catch (Exception e)
        {
            launch.Dispose(kill: true);
            job?.Dispose();
            process?.Dispose();
            throw e as AlgoException ?? new AlgoException("JOB_OBJECT_FAILED", e.Message);
        }
        launch.Dispose();
        return new HeldProgram(process, job, launch.Input, launch.Output, launch.Error);
    }

    /// <summary>Lets the program run (after its job is set).</summary>
    public void Resume()
    {
        if (ResumeThread(_thread) == uint.MaxValue) throw new Win32Exception();
    }

    public void Dispose() => Dispose(kill: false);

    /// <summary>Closes the handles; <paramref name="kill"/>: ends a program that was never let run.</summary>
    public void Dispose(bool kill)
    {
        if (kill && _process != IntPtr.Zero) TerminateProcess(_process, 1);
        if (_thread != IntPtr.Zero) { CloseHandle(_thread); _thread = IntPtr.Zero; }
        if (_process != IntPtr.Zero) { CloseHandle(_process); _process = IntPtr.Zero; }
        if (kill)
        {
            Input?.Dispose();
            Output?.Dispose();
            Error?.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public IntPtr lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFOEX
    {
        public STARTUPINFO StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, string environment, string? folder, ref STARTUPINFOEX startup, out PROCESS_INFORMATION made);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref SECURITY_ATTRIBUTES attributes, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetHandleInformation(SafeFileHandle handle, int mask, int flags);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, ref SECURITY_ATTRIBUTES attributes, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, uint code);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleCP();

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleOutputCP();
}

/// <summary>S6.77: a program started by <see cref="HeldStart.Run"/>: it and everything it starts are in <see cref="Job"/>.</summary>
internal sealed class HeldProgram(Process process, WorkerJob job, StreamWriter? input, StreamReader? output, StreamReader? error) : IDisposable
{
    public Process Process { get; } = process;
    public WorkerJob Job { get; } = job;
    public StreamWriter? StandardInput { get; } = input;
    public StreamReader? StandardOutput { get; } = output;
    public StreamReader? StandardError { get; } = error;

    /// <summary>Ends it and everything it started (waits up to <paramref name="milliseconds"/>).</summary>
    public bool EndAll(int milliseconds = 2000) => Job.EndAll(milliseconds);

    /// <summary>Closes the streams and the handle; the job is left open (what it started ends with Leaf Studio or at <see cref="EndAll"/>).</summary>
    public void Dispose()
    {
        try { StandardInput?.Dispose(); }
        catch (IOException) { }
        StandardOutput?.Dispose();
        StandardError?.Dispose();
        Process.Dispose();
    }
}
