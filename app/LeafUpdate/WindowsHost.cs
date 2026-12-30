using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Update;

/// <summary>S6.83q: the real <see cref="IUpdateHost"/>: Windows' own small window and message boxes (user32), Restart Manager for the
/// programs that hold files (Q4 A), the installer's entry in HKCU. Never ends a program it did not start.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsHost(string? iconFrom = null) : IUpdateHost, IDisposable
{
    private readonly UpdateWindow _window = new(iconFrom);          // V1.0.1 (U7 A)

    public DateTimeOffset Now => DateTimeOffset.Now;

    public void Sleep(TimeSpan time) => Thread.Sleep(time);

    public void Status(string text)
    {
        if (_window.Screen is null) _window.Show(text);
    }

    public void Show(UpdateScreen screen) => _window.Show(screen);

    public void Finish(string text)
    {
        if (_window.Screen is null) _window.Show(text);
        Thread.Sleep(3000);
        _window.Close();
    }

    public bool WaitExit(int pid, TimeSpan timeout)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.WaitForExit(timeout);
        }
        catch (ArgumentException) { return true; }          // already gone
        catch (InvalidOperationException) { return true; }
    }

    public IReadOnlyList<string> Holders(string folder)
    {
        var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        try
        {
            var files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Take(4000).ToArray();
            foreach (string n in RestartManager.Holders(files)) names.Add(n);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        // and any program started from the folder (Restart Manager does not see every one)
        string root = AppFolder.Normal(folder) + Path.DirectorySeparatorChar;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id == Environment.ProcessId) continue;
                try
                {
                    if (p.MainModule?.FileName is { } path && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) names.Add(p.ProcessName + " (" + p.Id + ")");
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
        }
        return [.. names];
    }

    public bool AskRetry(string text) => MessageBoxW(_window.Handle, text, "Leaf Studio", 0x5 | 0x30 | 0x10000) == 4;          // MB_RETRYCANCEL | MB_ICONWARNING | MB_SETFOREGROUND → IDRETRY

    public bool RunCheck(string exe, string answer, TimeSpan timeout)
    {
        try
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
            info.ArgumentList.Add("--update-check");
            info.ArgumentList.Add(answer);
            using var p = Process.Start(info);
            if (p is null) return false;
            if (!p.WaitForExit(timeout))
            {
                try { p.Kill(entireProcessTree: true); }          // the check LeafUpdate itself started
                catch (InvalidOperationException) { }
                return false;
            }
            return p.ExitCode == 0 && File.Exists(answer) && JsonNode.Parse(File.ReadAllText(answer))?["ok"]?.GetValue<bool>() == true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { return false; }
    }

    public void Start(string exe)
    {
        try { using var _ = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { }
    }

    public void SetDisplayVersion(string version)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppFolder.SetupAppId + "_is1", writable: true);
            key?.SetValue("DisplayVersion", version.Trim().TrimStart('V', 'v'));
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
    }

    public void Step(string name) { }

    public void Dispose() => _window.Close();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}

/// <summary>A one-line window of Windows' own ("STATIC"), on a thread of its own; no Avalonia (LeafUpdate runs outside the program
/// folder, without its libraries). Leaf uses it too while it waits for an update to finish.</summary>
[SupportedOSPlatform("windows")]
public sealed class StatusWindow
{
    private Thread? _thread;
    private volatile IntPtr _hwnd;
    private uint _threadId;
    private readonly ManualResetEventSlim _ready = new();

    public IntPtr Handle => _hwnd;

    public void Show(string text)
    {
        if (_thread is null)
        {
            _thread = new Thread(() => Loop(text)) { IsBackground = true, Name = "LeafUpdate window" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            _ready.Wait(TimeSpan.FromSeconds(5));
            return;
        }
        if (_hwnd != IntPtr.Zero) SetWindowTextW(_hwnd, text);
    }

    public void Close()
    {
        if (_thread is null) return;
        if (_hwnd != IntPtr.Zero) PostMessageW(_hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);          // WM_CLOSE
        PostThreadMessageW(_threadId, 0x0012, IntPtr.Zero, IntPtr.Zero);          // WM_QUIT
        _thread.Join(2000);
        _thread = null;
        _hwnd = IntPtr.Zero;
    }

    private void Loop(string text)
    {
        _threadId = GetCurrentThreadId();
        const int w = 460, h = 96;
        int x = (GetSystemMetrics(0) - w) / 2, y = (GetSystemMetrics(1) - h) / 2;
        // WS_POPUP | WS_BORDER | WS_VISIBLE | SS_CENTER | SS_CENTERIMAGE; WS_EX_TOPMOST | WS_EX_TOOLWINDOW
        _hwnd = CreateWindowExW(0x8 | 0x80, "STATIC", text, 0x80000000 | 0x00800000 | 0x10000000 | 0x1 | 0x200, x, y, w, h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_hwnd != IntPtr.Zero) SendMessageW(_hwnd, 0x0030, GetStockObject(17), (IntPtr)1);          // WM_SETFONT, DEFAULT_GUI_FONT
        _ready.Set();
        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
        if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam, LParam;
        public uint Time;
        public int X, Y;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string cls, string text, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowTextW(IntPtr hwnd, string text);
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint thread, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg msg);
    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref Msg msg);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int index);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}

/// <summary>Windows' Restart Manager: which programs have these files open (Q4 A: to name them; nothing is ended).</summary>
[SupportedOSPlatform("windows")]
internal static class RestartManager
{
    public static IReadOnlyList<string> Holders(string[] files)
    {
        if (files.Length == 0) return [];
        var key = new char[33];
        if (RmStartSession(out uint session, 0, key) != 0) return [];
        try
        {
            if (RmRegisterResources(session, (uint)files.Length, files, 0, IntPtr.Zero, 0, IntPtr.Zero) != 0) return [];
            uint needed = 0, count = 0, reasons = 0;
            int code = RmGetList(session, out needed, ref count, null, ref reasons);
            if (code == 0 || needed == 0) return [];
            if (code != 234) return [];          // ERROR_MORE_DATA
            var list = new RmProcessInfo[needed];
            count = needed;
            if (RmGetList(session, out needed, ref count, list, ref reasons) != 0) return [];
            return [.. list.Take((int)count).Where(p => p.Process.ProcessId != Environment.ProcessId).Select(p => p.AppName + " (" + p.Process.ProcessId + ")")];
        }
        finally { RmEndSession(session); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess
    {
        public int ProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME StartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RmProcessInfo
    {
        public RmUniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
        public int ApplicationType;
        public uint AppStatus;
        public uint SessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint session, int flags, char[] key);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint session, uint files, string[] names, uint apps, IntPtr applications, uint services, IntPtr serviceNames);
    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] RmProcessInfo[]? info, ref uint reasons);
    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint session);
}
