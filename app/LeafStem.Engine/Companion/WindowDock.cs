using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LeafStem.Engine.Companion;

/// <summary>Why the dock ended.</summary>
public enum DockEnd
{
    /// <summary>取消停靠 pressed (or Leaf Studio closing): both windows go back.</summary>
    Undocked,

    /// <summary>The other program closed its window: Leaf Studio goes back.</summary>
    TargetClosed,

    /// <summary>The person maximized the other program: it stays as they made it; Leaf Studio goes back.</summary>
    TargetMaximized,
}

/// <summary>S6.82 (K2 A): Leaf Studio beside another program's window, from Leaf Stem v5.4.0 CompanionWindowDockService. The other
/// window is made narrower; Leaf Studio follows it when it moves (checked every 0.25 s on a pool thread, never on the window's
/// thread). New here: when the dock ends, the other window goes back to where and how it was (maximized too) unless the person
/// changed it meanwhile, and Leaf Studio always goes back. Nothing is started unless the person pressed for it.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowDock : IDisposable
{
    private readonly object _gate = new();
    private readonly TimeSpan _every;
    private Timer? _follow;
    private nint _leaf, _target;
    private WINDOWPLACEMENT _leafWas, _targetWas;
    private DockRect _placed, _seen;
    private int _width, _generation;
    private uint _process;
    private nint _monitor;
    private double _ratio;
    private bool _moved, _disposed;

    public WindowDock(TimeSpan? every = null) => _every = every ?? TimeSpan.FromMilliseconds(250);

    public bool Docked { get { lock (_gate) return _target != 0; } }
    public nint Target { get { lock (_gate) return _target; } }
    public string TargetName { get; private set; } = "";
    public DockSide Side { get; private set; } = DockSide.Right;

    /// <summary>Raised on a pool thread when the dock ends by itself or by <see cref="Undock"/>.</summary>
    public event Action<DockEnd>? Ended;

    /// <summary>Docks <paramref name="leaf"/> beside <paramref name="target"/>. False: a window is not there.</summary>
    public bool Dock(nint target, string name, nint leaf, DockSide side = DockSide.Right, double ratio = CompanionDockGeometry.DefaultRatio)
    {
        if (target == 0 || leaf == 0 || target == leaf || !IsWindow(target) || !IsWindow(leaf)) return false;
        if (Docked) Undock();
        // Codex review: a window Leaf Studio may not move (a program run as administrator) is not docked, and nothing is moved
        if (!Placement(target, out var targetWas) || !Placement(leaf, out var leafWas) || GetWindowThreadProcessId(target, out uint process) == 0) return false;
        // the other program's window is only sent requests (async): a program that does not answer never holds Leaf Studio's window
        if (IsIconic(target) || IsZoomed(target)) ShowWindowAsync(target, SwRestore);
        if (IsIconic(leaf) || IsZoomed(leaf)) ShowWindow(leaf, SwRestore);
        var work = WorkArea(target);
        var leafInsets = Insets(leaf);
        var layout = CompanionDockGeometry.ComputeSideBySideLayout(work, side, ratio, Insets(target), leafInsets, Dpi(target));
        if (!Move(target, layout.TargetRect, SwpNoZOrder | SwpNoActivate | SwpAsync)) return false;
        Move(leaf, layout.CompanionRect, SwpNoZOrder);
        lock (_gate)
        {
            (_leaf, _target, _targetWas, _leafWas, _moved, _process, _ratio) = (leaf, target, targetWas, leafWas, false, process, ratio);
            _monitor = MonitorFromWindow(target, MonitorDefaultToNearest);
            _width = layout.CompanionRect.Width - leafInsets.Left - leafInsets.Right;
            _placed = _seen = default;          // where it is, once it has moved (the request is async): the first look
            TargetName = name;
            Side = side;
            _follow?.Dispose();
            int generation = ++_generation;          // Codex review: a look of an earlier dock never acts on this one
            _follow = new Timer(_ => Tick(generation), null, _every, _every);
        }
        return true;
    }

    /// <summary>Ends the dock: Leaf Studio goes back; the other window too, unless the person moved or resized it.</summary>
    public void Undock() => End(DockEnd.Undocked, null);

    private void End(DockEnd why, int? generation)
    {
        nint leaf, target;
        WINDOWPLACEMENT leafWas, targetWas;
        bool moved;
        DockRect placed;
        lock (_gate)
        {
            if (_target == 0 || generation is { } g && g != _generation) return;
            _follow?.Dispose();
            _follow = null;
            (leaf, target, leafWas, targetWas, moved, placed) = (_leaf, _target, _leafWas, _targetWas, _moved, _placed);
            _target = 0;
        }
        if (IsWindow(leaf)) SetWindowPlacement(leaf, ref leafWas);
        // the other window goes back only as Leaf Studio left it: what the person did to it meanwhile stays. Off this thread: a program
        // that does not answer never holds Leaf Studio's window (Codex review).
        if (why == DockEnd.Undocked && IsWindow(target) && !moved && (placed == default || Visible(target, out var now) && now == placed))
        {
            var back = targetWas;
            ThreadPool.QueueUserWorkItem(_ => SetWindowPlacement(target, ref back));
        }
        Ended?.Invoke(why);
    }

    private void Tick(int generation)
    {
        if (_disposed) return;
        nint leaf, target;
        uint process;
        lock (_gate)
        {
            if (generation != _generation) return;
            (leaf, target, process) = (_leaf, _target, _process);
        }
        if (target == 0) return;
        // closed, or (Codex review) its handle now belongs to another program's window
        if (!IsWindow(target) || GetWindowThreadProcessId(target, out uint now0) == 0 || now0 != process)
        {
            End(DockEnd.TargetClosed, generation);
            return;
        }
        if (IsZoomed(target))
        {
            End(DockEnd.TargetMaximized, generation);
            return;
        }
        if (IsIconic(target) || IsIconic(leaf) || !Visible(target, out var now) || !now.IsValid) return;
        DockRect next;
        lock (_gate)
        {
            if (generation != _generation || _target == 0 || now == _seen) return;
            if (_seen == default)
            {
                _placed = _seen = now;          // where the dock put it
                return;
            }
            _seen = now;
            _moved = true;
            var work = WorkArea(target);
            nint monitor = MonitorFromWindow(target, MonitorDefaultToNearest);
            if (monitor != _monitor)
            {
                // Codex review: another screen, another size: Leaf Studio's width is measured again (never above 48%)
                _monitor = monitor;
                var insets = Insets(leaf);
                _width = CompanionDockGeometry.ComputeSideBySideLayout(work, Side, _ratio, Insets(target), insets, Dpi(target)).CompanionRect.Width - insets.Left - insets.Right;
            }
            next = CompanionDockGeometry.ComputeMagneticFollowRect(now, work, Side, _width, Insets(leaf));
        }
        Move(leaf, next, SwpNoZOrder | SwpNoActivate | SwpAsync);          // async: the window's thread is never waited for
    }

    /// <summary>The program's window, after <paramref name="start"/> starts it when it is not running (the person pressed 停靠; the shell
    /// starts it: LeafStem code starts nothing but through StemProcess). 0 when it did not come.</summary>
    public static async Task<nint> Open(AiApp app, Action<string> start, TimeSpan wait, CancellationToken cancel)
    {
        if (app.Window != 0 && IsWindow(app.Window)) return app.Window;
        nint found = WindowOf(app);
        if (found != 0) return found;
        if (app.Exe.Length == 0 || !File.Exists(app.Exe)) return 0;
        start(app.Exe);
        var until = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(300, cancel).ConfigureAwait(false);
            if ((found = WindowOf(app)) != 0) return found;
        }
        return 0;
    }

    /// <summary>The program's window: the same program file first; by the process's name only when one window has it (Codex, Copilot
    /// review: with two installs or two windows, never a guess).</summary>
    private static nint WindowOf(AiApp app)
    {
        var open = AiAppFinder.OpenWindows();
        if (app.Exe.Length > 0 && open.FirstOrDefault(w => string.Equals(w.Exe, app.Exe, StringComparison.OrdinalIgnoreCase)) is { } same) return same.Window;
        var named = open.Where(w => string.Equals(w.Process, app.Process, StringComparison.OrdinalIgnoreCase) && (app.Exe.Length == 0 || w.Exe.Length == 0)).Take(2).ToList();
        return named.Count == 1 ? named[0].Window : 0;
    }

    /// <summary>The window's visible rectangle (without Windows' invisible frame).</summary>
    public static bool Visible(nint hwnd, out DockRect rect)
    {
        if (DwmGetWindowAttribute(hwnd, DwmwaExtendedFrameBounds, out RECT r, Marshal.SizeOf<RECT>()) == 0)
        {
            rect = new DockRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
            if (rect.IsValid) return true;
        }
        if (GetWindowRect(hwnd, out var raw))
        {
            rect = new DockRect(raw.Left, raw.Top, raw.Right - raw.Left, raw.Bottom - raw.Top);
            return rect.IsValid;
        }
        rect = default;
        return false;
    }

    public static DockRect WorkArea(nint hwnd)
    {
        nint mon = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (mon != 0 && GetMonitorInfoW(mon, ref mi)) return new DockRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right - mi.rcWork.Left, mi.rcWork.Bottom - mi.rcWork.Top);
        return new DockRect(0, 0, 1920, 1040);
    }

    public static bool Maximized(nint hwnd) => IsZoomed(hwnd);

    private static FrameInsets Insets(nint hwnd)
    {
        if (!GetWindowRect(hwnd, out var raw) || DwmGetWindowAttribute(hwnd, DwmwaExtendedFrameBounds, out RECT vis, Marshal.SizeOf<RECT>()) != 0) return default;
        return new FrameInsets(Math.Max(0, vis.Left - raw.Left), Math.Max(0, vis.Top - raw.Top), Math.Max(0, raw.Right - vis.Right), Math.Max(0, raw.Bottom - vis.Bottom));
    }

    private static double Dpi(nint hwnd)
    {
        uint dpi = GetDpiForWindow(hwnd);
        return dpi is >= 96 and <= 480 ? dpi / 96.0 : 1.0;
    }

    private static bool Placement(nint hwnd, out WINDOWPLACEMENT p)
    {
        p = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        return GetWindowPlacement(hwnd, ref p);
    }

    private static bool Move(nint hwnd, DockRect r, uint flags) => SetWindowPos(hwnd, 0, r.Left, r.Top, r.Width, r.Height, flags | SwpShowWindow);

    /// <summary>Leaf Studio closing: both go back.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        End(DockEnd.Undocked, null);
        _disposed = true;
    }

    private const uint SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010, SwpShowWindow = 0x0040, SwpAsync = 0x4000, MonitorDefaultToNearest = 2;
    private const int SwRestore = 9, DwmwaExtendedFrameBounds = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length, flags, showCmd;
        public POINT ptMinPosition, ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint hWnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint hWnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsZoomed(nint hWnd);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint hWnd, int nCmdShow);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindowAsync(nint hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hWnd, out uint process);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint hWnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowPlacement(nint hWnd, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPlacement(nint hWnd, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFO lpmi);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out RECT value, int size);
}
