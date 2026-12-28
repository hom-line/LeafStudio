using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using DuplexScanPDF.Shell.UI.HomeChat;
using Microsoft.Web.WebView2.Core;

namespace DuplexScanPDF.Shell.Desktop;

/// <summary>S6.49 (W1, W2 A): the Canvas preview in the WebView2 runtime Windows already has. A sandbox: the page comes from a string
/// (ChatCanvas.Page puts the CSP first); every request out is refused; no navigation after it, no new window, no download, no
/// permission, no dialog, no context menu, no developer tools, no autofill, no host object, no web messages. Its data folder is emptied
/// once per program start.</summary>
internal sealed class WebView2Preview : NativeControlHost, ICanvasPreview
{
    private static readonly string[] Quiet =
        ["--disable-background-networking", "--disable-component-update", "--disable-sync", "--no-pings", "--disable-domain-reliability", "--no-first-run"];

    private static Task? _clearing;

    /// <summary>The page script that takes print away (agy649 #2: no print dialog), in every document and frame, not to be undone.</summary>
    private const string NoPrint = "(function(){var f=function(){};try{Object.defineProperty(Window.prototype,'print',{value:f,writable:false,configurable:false});}catch(e){}"
        + "try{Object.defineProperty(window,'print',{value:f,writable:false,configurable:false});}catch(e){}})();";
    private readonly string _data;
    private CoreWebView2Environment? _env;
    private CoreWebView2Controller? _controller;
    private IntPtr _host;
    private string? _pending;
    private int _allow;
    private Avalonia.Threading.DispatcherTimer? _beat;
    private Task<string>? _probe;
    private DateTime _probeAt;
    private bool _stopping;

    /// <summary>S6.49 (W2 A): a page that does not answer for this long is stopped.</summary>
    internal static TimeSpan HangTime { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Blocked requests, refused navigations and windows, pages stopped (the self-test reads them).</summary>
    internal int Blocked, Refused, Windows, Hung;

    /// <summary>The start of the last page let in (the self-test shows it).</summary>
    internal string Allowed = "";

    private WebView2Preview(string data) => _data = data;

    public Control View => this;

    public event Action<string>? LinkClicked;
    public event Action<string>? Problem;

    /// <summary>The WebView2 runtime's version; null when it is not there.</summary>
    public static string? Runtime()
    {
        try { return CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or COMException or DllNotFoundException or BadImageFormatException) { return null; }
    }

    /// <summary>A preview, or null (why: <see cref="CanvasPreview.Missing"/>) when Windows has no WebView2 runtime.</summary>
    public static ICanvasPreview? TryCreate(string data)
    {
        if (!OperatingSystem.IsWindows() || Runtime() is null)
        {
            CanvasPreview.Missing = "chat.canvas.noview";
            return null;
        }
        // nothing kept from the last time: no cookies, no cache, no storage (agy649 #12: off the window's thread; the web view waits for it)
        _clearing ??= Task.Run(() =>
        {
            try { if (Directory.Exists(data)) Directory.Delete(data, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        });
        return new WebView2Preview(data);
    }

    /// <summary>Shows a page. The self-test also gives one without the CSP, to see that the web view itself refuses every request.</summary>
    public void Show(string page)
    {
        _pending = page;
        if (_controller is not null) Navigate();
    }

    private void Navigate()
    {
        if (_controller is not { } c || _pending is not { } page) return;
        _pending = null;
        _allow = 1;
        c.CoreWebView2.NavigateToString(page);
    }

    /// <summary>The self-test reads what the page found (only the test's own page writes window.__leaf).</summary>
    internal Task<string> Run(string script) => _controller?.CoreWebView2.ExecuteScriptAsync(script) ?? Task.FromResult("null");

    internal bool Ready => _controller is not null;

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        _host = CreateWindowEx(0, "Static", "", WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN, 0, 0, 1, 1, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        _ = Start(_host);
        return new PlatformHandle(_host, "HWND");
    }

    private async Task Start(IntPtr host)
    {
        try
        {
            if (_clearing is { } clearing) await clearing;
            Directory.CreateDirectory(_data);
            var options = new CoreWebView2EnvironmentOptions(string.Join(' ', Quiet)) { AllowSingleSignOnUsingOSPrimaryAccount = false };
            _env ??= await CoreWebView2Environment.CreateAsync(null, _data, options);
            var controller = await _env.CreateCoreWebView2ControllerAsync(host);
            if (_host != host) { controller.Close(); return; }
            var web = controller.CoreWebView2;
            var s = web.Settings;
            s.AreDevToolsEnabled = false;
            s.AreDefaultContextMenusEnabled = false;
            s.AreDefaultScriptDialogsEnabled = false;
            s.AreHostObjectsAllowed = false;
            s.IsWebMessageEnabled = false;
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            s.IsPasswordAutosaveEnabled = false;
            s.IsSwipeNavigationEnabled = false;
            s.IsPinchZoomEnabled = false;
            s.IsBuiltInErrorPageEnabled = false;
            s.IsReputationCheckingRequired = false;
            // every request out of the page is refused (data: is never a request)
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            web.WebResourceRequested += (_, e) =>
            {
                Blocked++;
                e.Response = _env.CreateWebResourceResponse(null, 403, "Blocked", "");
            };
            await web.AddScriptToExecuteOnDocumentCreatedAsync(NoPrint);
            web.NavigationStarting += (_, e) =>
            {
                // only the page Leaf Studio gave (agy649 #2: and only a page given as a string); a link is shown, never followed
                if (_allow > 0 && e.Uri.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase))
                {
                    _allow--;
                    Allowed = e.Uri.Length > 30 ? e.Uri[..30] : e.Uri;
                    return;
                }
                e.Cancel = true;
                Refused++;
                LinkClicked?.Invoke(e.Uri);
            };
            web.FrameNavigationStarting += (_, e) =>
            {
                // agy649 #2: an empty frame only (a frame never loads anything)
                if (e.Uri == "about:blank") return;
                e.Cancel = true;
                Refused++;
            };
            web.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                Windows++;
                LinkClicked?.Invoke(e.Uri);
            };
            web.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
            // agy649 #2: no program of Windows is opened from the page (mailto:, ms-settings: and the like)
            web.LaunchingExternalUriScheme += (_, e) => { e.Cancel = true; Refused++; };
            web.ScreenCaptureStarting += (_, e) => e.Cancel = true;
            web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            web.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
            web.ContextMenuRequested += (_, e) => e.Handled = true;
            web.ProcessFailed += (_, e) =>
            {
                // a page that stops answering is stopped (an empty page in its place)
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                {
                    // the web view itself ended: a new one (agy649 #1)
                    Problem?.Invoke("chat.canvas.crashed");
                    try { _controller?.Close(); } catch (Exception x) when (x is COMException or InvalidOperationException) { }
                    (_controller, _env, _probe, _stopping) = (null, null, null, false);
                    _pending ??= "<!DOCTYPE html><html><body></body></html>";
                    if (_host != IntPtr.Zero) _ = Start(_host);
                    return;
                }
                bool hung = _stopping || e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive;
                _stopping = false;
                _probe = null;
                Problem?.Invoke(hung ? "chat.canvas.hung" : "chat.canvas.crashed");
                try
                {
                    _allow = 1;
                    web.NavigateToString("<!DOCTYPE html><html><body></body></html>");
                }
                catch (Exception x) when (x is COMException or InvalidOperationException) { }
            };
            _controller = controller;
            Fit();
            Navigate();
            // W2 A: every 2 s the page is asked for "1"; no answer for 10 s: its renderer is ended (the page goes, Leaf Studio stays)
            _beat ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromSeconds(2), Avalonia.Threading.DispatcherPriority.Background, (_, _) => Beat());
            _beat.Start();
        }
        catch (Exception e) when (e is COMException or WebView2RuntimeNotFoundException or UnauthorizedAccessException or IOException or InvalidOperationException or ArgumentException)
        {
            Problem?.Invoke("chat.canvas.noview");
        }
    }

    private void Beat()
    {
        if (_controller is not { } c || _stopping) return;
        if (_probe is { IsCompleted: false })
        {
            if (DateTime.UtcNow - _probeAt < HangTime) return;
            // the page's script has not let go for 10 s: its renderer process is ended (ProcessFailed shows an empty page)
            _stopping = true;
            Hung++;
            try
            {
                foreach (var p in c.CoreWebView2.Environment.GetProcessInfos())
                    if (p.Kind == CoreWebView2ProcessKind.Renderer)
                        try { System.Diagnostics.Process.GetProcessById(p.ProcessId).Kill(); }
                        catch (Exception x) when (x is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            catch (Exception x) when (x is COMException or InvalidOperationException) { _stopping = false; }
            return;
        }
        _probeAt = DateTime.UtcNow;
        try { _probe = c.CoreWebView2.ExecuteScriptAsync("1"); }
        catch (Exception x) when (x is COMException or InvalidOperationException) { _probe = null; }
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        _beat?.Stop();
        _controller?.Close();
        _controller = null;
        if (_host != IntPtr.Zero) DestroyWindow(_host);
        _host = IntPtr.Zero;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Fit();
    }

    private void Fit()
    {
        if (_controller is not { } c || _host == IntPtr.Zero) return;
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        int w = Math.Max(1, (int)(Bounds.Width * scale)), h = Math.Max(1, (int)(Bounds.Height * scale));
        SetWindowPos(_host, IntPtr.Zero, 0, 0, w, h, SWP_NOZORDER | SWP_NOMOVE | SWP_NOACTIVATE);
        c.Bounds = new System.Drawing.Rectangle(0, 0, w, h);
    }

    public void Dispose()
    {
        _beat?.Stop();
        _controller?.Close();
        _controller = null;
    }

    private const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000;
    private const uint SWP_NOZORDER = 0x0004, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style, int x, int y, int width, int height, IntPtr parent,
        IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
