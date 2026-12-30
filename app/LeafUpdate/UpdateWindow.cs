using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DuplexScanPDF.Update;

/// <summary>V1.0.1 (U7 A): LeafUpdate's window in Leaf Studio's look, drawn with Windows' own GDI (no Avalonia: LeafUpdate runs outside
/// the program folder, without its libraries, and stays small): Leaf Studio's icon, the title, 「V1.0.0 → V1.1.0」, the steps (done,
/// now, to come), a bar with the percent, and the last line (why it failed and that the version you had is there again). It has a
/// title bar but no close button: the swap is never cut in the middle. On a thread of its own; right to left when Leaf's language is.</summary>
[SupportedOSPlatform("windows")]
public sealed class UpdateWindow
{
    public const int Width = 480, Height = 320;
    private const string ClassName = "LeafStudioUpdate";

    private static readonly WndProc Proc = WindowProc;          // kept: Windows calls it
    private static readonly Dictionary<IntPtr, UpdateWindow> Windows = [];
    private static ushort _class;

    private readonly string? _iconFrom;
    private Thread? _thread;
    private volatile IntPtr _hwnd;
    private uint _threadId;
    private readonly ManualResetEventSlim _ready = new();
    private volatile UpdateScreen? _screen;
    private volatile string _line = "";

    /// <summary><paramref name="iconFrom"/>: Leaf Studio.exe, whose icon it shows (read once, before the folder is renamed).</summary>
    public UpdateWindow(string? iconFrom = null) => _iconFrom = iconFrom;

    public IntPtr Handle => _hwnd;

    /// <summary>What it shows now (tests).</summary>
    public UpdateScreen? Screen => _screen;

    /// <summary>A line alone (before the first screen, as the window of Windows' own did).</summary>
    public void Show(string line)
    {
        _line = line;
        Open();
        Repaint();
    }

    public void Show(UpdateScreen screen)
    {
        _screen = screen;
        Open();
        if (_hwnd != IntPtr.Zero) SetWindowTextW(_hwnd, screen.Title);
        Repaint();
    }

    public void Close()
    {
        if (_thread is null) return;
        PostThreadMessageW(_threadId, 0x0012, IntPtr.Zero, IntPtr.Zero);          // WM_QUIT
        _thread.Join(2000);
        _thread = null;
        _hwnd = IntPtr.Zero;
    }

    private void Open()
    {
        if (_thread is not null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "LeafUpdate window" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    private void Repaint()
    {
        if (_hwnd != IntPtr.Zero) InvalidateRect(_hwnd, IntPtr.Zero, true);
    }

    private IntPtr _icon;

    private void Loop()
    {
        _threadId = GetCurrentThreadId();
        if (_iconFrom is not null && File.Exists(_iconFrom) && ExtractIconExW(_iconFrom, 0, out var large, IntPtr.Zero, 1) > 0) _icon = large;
        lock (Windows)
        {
            if (_class == 0)
            {
                var c = new WndClassEx
                {
                    Size = (uint)Marshal.SizeOf<WndClassEx>(), Proc = Marshal.GetFunctionPointerForDelegate(Proc), Instance = GetModuleHandleW(null),
                    Cursor = LoadCursorW(IntPtr.Zero, 32512), Background = IntPtr.Zero, ClassName = ClassName,
                };
                _class = RegisterClassExW(ref c);
            }
        }
        // WS_POPUP | WS_CAPTION | WS_VISIBLE (no system menu: no close button); WS_EX_TOPMOST | WS_EX_DLGMODALFRAME
        var frame = new Rect { Right = Width, Bottom = Height };
        AdjustWindowRectEx(ref frame, 0x80000000 | 0x00C00000, false, 0x8 | 0x1);
        int w = frame.Right - frame.Left, h = frame.Bottom - frame.Top;
        int x = (GetSystemMetrics(0) - w) / 2, y = (GetSystemMetrics(1) - h) / 2;
        var hwnd = CreateWindowExW(0x8 | 0x1, ClassName, _screen?.Title ?? "Leaf Studio", 0x80000000 | 0x00C00000, x, y, w, h, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        if (hwnd != IntPtr.Zero)
        {
            lock (Windows) Windows[hwnd] = this;
            _hwnd = hwnd;
            ShowWindow(hwnd, 5);          // SW_SHOW
        }
        _ready.Set();
        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
        if (hwnd != IntPtr.Zero)
        {
            lock (Windows) Windows.Remove(hwnd);
            DestroyWindow(hwnd);
        }
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        UpdateWindow? me;
        lock (Windows) Windows.TryGetValue(hwnd, out me);
        switch (msg)
        {
            case 0x000F when me is not null:          // WM_PAINT
                var ps = new PaintStruct();
                IntPtr dc = BeginPaint(hwnd, ref ps);
                try { me.Paint(dc); }
                finally { EndPaint(hwnd, ref ps); }
                return IntPtr.Zero;
            case 0x0014:          // WM_ERASEBKGND: all is painted in WM_PAINT
                return 1;
            case 0x0010:          // WM_CLOSE (Alt+F4): only LeafUpdate closes it (Close ends its loop)
                return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, msg, w, l);
    }

    // Leaf Studio's colours (light): page, text, muted, the leaf green, the failure red, the line of what is to come
    private const int Page = 0xFFFFFF, Text = 0x23201F, Muted = 0x80726B, Accent = 0x4F7D2E, Bad = 0x2323B4, Faint = 0xE5E1DD;

    private void Paint(IntPtr screenDc)
    {
        // drawn into a bitmap first, so that it does not flicker
        IntPtr dc = CreateCompatibleDC(screenDc), bitmap = CreateCompatibleBitmap(screenDc, Width, Height), oldBitmap = SelectObject(dc, bitmap);
        var all = new Rect { Right = Width, Bottom = Height };
        Fill(dc, all, Page);
        SetBkMode(dc, 1);          // TRANSPARENT
        var s = _screen;
        bool rtl = s?.Rtl == true;
        int X(int x, int w) => rtl ? Width - x - w : x;
        uint align = rtl ? 0x2u | 0x20000u : 0u;          // DT_RIGHT | DT_RTLREADING
        IntPtr title = Font(20, 600), body = Font(15, 400), small = Font(13, 400);
        IntPtr oldFont = SelectObject(dc, body);
        if (_icon != IntPtr.Zero) DrawIconEx(dc, X(22, 32), 20, _icon, 32, 32, 0, IntPtr.Zero, 0x3);
        else Dot(dc, X(22, 32), 20, 32, Accent, true);
        if (s is null)
        {
            Write(dc, body, _line, new Rect { Left = X(68, Width - 90), Top = 26, Right = X(68, Width - 90) + Width - 90, Bottom = 90 }, Text, align | 0x10);
        }
        else
        {
            Write(dc, title, s.Title, new Rect { Left = X(68, Width - 90), Top = 16, Right = X(68, Width - 90) + Width - 90, Bottom = 42 }, Text, align | 0x20 | 0x8000 | 0x4);
            Write(dc, small, s.Versions, new Rect { Left = X(68, Width - 90), Top = 42, Right = X(68, Width - 90) + Width - 90, Bottom = 62 }, Muted, (rtl ? 0x2u : 0u) | 0x20 | 0x4);          // versions read left to right, also in a right-to-left language
            int top = 80;
            for (int i = 0; i < s.Steps.Count; i++, top += 26)
            {
                int state = s.StateOf(i);
                bool failedHere = s.Failed && s.Ended && i == s.At;
                int dot = X(26, 14);
                if (failedHere)
                {
                    Dot(dc, dot, top + 3, 14, Bad, true);
                    Line(dc, dot + 4, top + 7, dot + 10, top + 13, Page, 2);
                    Line(dc, dot + 10, top + 7, dot + 4, top + 13, Page, 2);
                }
                else if (state < 0)
                {
                    Dot(dc, dot, top + 3, 14, Accent, true);
                    Line(dc, dot + 3, top + 10, dot + 6, top + 13, Page, 2);
                    Line(dc, dot + 6, top + 13, dot + 11, top + 6, Page, 2);
                }
                else if (state == 0 && !s.Ended) Dot(dc, dot, top + 3, 14, Accent, false);
                else Dot(dc, dot, top + 3, 14, Faint, false);
                int color = failedHere ? Bad : state <= 0 && !(s.Ended && state > 0) ? Text : Muted;
                Write(dc, state == 0 && !s.Ended ? Font(15, 600) : body, s.Steps[i], new Rect { Left = X(50, Width - 80), Top = top, Right = X(50, Width - 80) + Width - 80, Bottom = top + 22 }, color,
                    align | 0x20 | 0x4 | 0x8000, owned: state == 0 && !s.Ended);
            }
            top += 6;
            int barWidth = Width - 44 - 56;
            var bar = new Rect { Left = X(22, barWidth), Top = top + 4, Right = X(22, barWidth) + barWidth, Bottom = top + 12 };
            Round(dc, bar, Faint);
            int filled = barWidth * Math.Clamp(s.Percent, 0, 100) / 100;
            if (filled > 0) Round(dc, new Rect { Left = X(22, filled), Top = bar.Top, Right = X(22, filled) + filled, Bottom = bar.Bottom }, s.Failed ? Bad : Accent);
            Write(dc, small, s.Percent.ToString(System.Globalization.CultureInfo.CurrentCulture) + "%",
                new Rect { Left = X(Width - 22 - 48, 48), Top = top, Right = X(Width - 22 - 48, 48) + 48, Bottom = top + 18 }, Muted, (rtl ? 0x20000u : 0x2u) | 0x20 | 0x4);
            Write(dc, body, s.Line, new Rect { Left = X(22, Width - 44), Top = top + 24, Right = X(22, Width - 44) + Width - 44, Bottom = Height - 12 }, s.Failed ? Bad : Text, align | 0x10);
        }
        SelectObject(dc, oldFont);
        DeleteObject(title);
        DeleteObject(body);
        DeleteObject(small);
        BitBlt(screenDc, 0, 0, Width, Height, dc, 0, 0, 0x00CC0020);          // SRCCOPY
        SelectObject(dc, oldBitmap);
        DeleteObject(bitmap);
        DeleteDC(dc);
    }

    private static IntPtr Font(int pixels, int weight) => CreateFontW(-pixels, 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");          // CLEARTYPE_QUALITY

    private static void Write(IntPtr dc, IntPtr font, string text, Rect box, int color, uint format, bool owned = false)
    {
        IntPtr old = SelectObject(dc, font);
        SetTextColor(dc, color);
        DrawTextW(dc, text, -1, ref box, format | 0x800);          // DT_NOPREFIX
        SelectObject(dc, old);
        if (owned) DeleteObject(font);
    }

    private static void Fill(IntPtr dc, Rect box, int color)
    {
        IntPtr brush = CreateSolidBrush(color);
        FillRect(dc, ref box, brush);
        DeleteObject(brush);
    }

    private static void Round(IntPtr dc, Rect box, int color)
    {
        IntPtr brush = CreateSolidBrush(color), pen = CreatePen(0, 1, color);
        IntPtr ob = SelectObject(dc, brush), op = SelectObject(dc, pen);
        RoundRect(dc, box.Left, box.Top, box.Right, box.Bottom, 8, 8);
        SelectObject(dc, ob);
        SelectObject(dc, op);
        DeleteObject(brush);
        DeleteObject(pen);
    }

    private static void Dot(IntPtr dc, int x, int y, int size, int color, bool filled)
    {
        IntPtr brush = filled ? CreateSolidBrush(color) : GetStockObject(5), pen = CreatePen(0, filled ? 1 : 2, color);          // NULL_BRUSH
        IntPtr ob = SelectObject(dc, brush), op = SelectObject(dc, pen);
        Ellipse(dc, x, y, x + size, y + size);
        SelectObject(dc, ob);
        SelectObject(dc, op);
        if (filled) DeleteObject(brush);
        DeleteObject(pen);
    }

    private static void Line(IntPtr dc, int x1, int y1, int x2, int y2, int color, int width)
    {
        IntPtr pen = CreatePen(0, width, color), op = SelectObject(dc, pen);
        MoveToEx(dc, x1, y1, IntPtr.Zero);
        LineTo(dc, x2, y2);
        SelectObject(dc, op);
        DeleteObject(pen);
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size, Style;
        public IntPtr Proc;
        public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public IntPtr SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public IntPtr Dc;
        public int Erase;
        public Rect Paint;
        public int Restore, IncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved;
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

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WndClassEx c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string cls, string text, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AdjustWindowRectEx(ref Rect rect, uint style, [MarshalAs(UnmanagedType.Bool)] bool menu, uint exStyle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(IntPtr hwnd, int show);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowTextW(IntPtr hwnd, string text);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, [MarshalAs(UnmanagedType.Bool)] bool erase);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, ref PaintStruct ps);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EndPaint(IntPtr hwnd, ref PaintStruct ps);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostThreadMessageW(uint thread, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Msg msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TranslateMessage(ref Msg msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref Msg msg);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr instance, int name);
    [DllImport("user32.dll")] private static extern int FillRect(IntPtr dc, ref Rect rect, IntPtr brush);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(IntPtr dc, string text, int count, ref Rect rect, uint format);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, uint step, IntPtr brush, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconExW(string file, int index, out IntPtr large, IntPtr small, uint icons);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool BitBlt(IntPtr dc, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int index);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(int color);
    [DllImport("gdi32.dll")] private static extern IntPtr CreatePen(int style, int width, int color);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern int SetTextColor(IntPtr dc, int color);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Ellipse(IntPtr dc, int l, int t, int r, int b);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RoundRect(IntPtr dc, int l, int t, int r, int b, int w, int h);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool MoveToEx(IntPtr dc, int x, int y, IntPtr old);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool LineTo(IntPtr dc, int x, int y);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strike, uint charset,
        uint precision, uint clip, uint quality, uint pitch, string face);
}
