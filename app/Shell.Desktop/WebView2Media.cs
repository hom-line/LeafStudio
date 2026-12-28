using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Microsoft.Web.WebView2.Core;

namespace DuplexScanPDF.Shell.Desktop;

/// <summary>S6.81 (M1 A, M2 A): a sound or video file of the 工作台, played by the WebView2 Windows already has, with its own controls (play,
/// position, volume, speed); no full screen, no picture in picture, no download, from the start each time. The page comes from a string;
/// the one file is given at an address that is nowhere on the network (<see cref="Address"/>), in parts as the player asks (so it can
/// jump); every other request is refused, so is every navigation, window, permission and program. Its data folder is emptied once per
/// program start (as the Canvas preview's).</summary>
internal sealed class WebView2Media : NativeControlHost, UI.IFilePlayer
{
    public const string Address = "https://leaf-media.invalid/file";
    /// <summary>The most given for one request (the player asks for the rest).</summary>
    public const long Part = 8L << 20;
    /// <summary>The file that marks the data folder as the player's own.</summary>
    public const string Mark = "leaf-media-webview.txt";

    private static readonly string[] Quiet =
        ["--disable-background-networking", "--disable-component-update", "--disable-sync", "--no-pings", "--disable-domain-reliability", "--no-first-run",
         "--autoplay-policy=user-gesture-required"];

    private static Task? _clearing;
    private readonly string _data, _path;
    private readonly bool _video;
    private CoreWebView2Environment? _env;
    private CoreWebView2Controller? _controller;
    private IntPtr _host;
    private bool _gone;

    /// <summary>Requests answered with the file (and those in parts), requests refused, navigations refused (the self-test reads them).</summary>
    internal int Served, Parts, Blocked, Refused;

    public event Action<string>? Problem;

    private WebView2Media(string data, string path)
    {
        (_data, _path) = (data, path);
        _video = Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".webm";
    }

    public Control View => this;

    internal bool Ready => _controller is not null;

    /// <summary>A player of the file, or null when Windows has no WebView2 runtime.</summary>
    public static UI.IFilePlayer? TryCreate(string data, string path)
    {
        if (!OperatingSystem.IsWindows() || WebView2Preview.Runtime() is null) return null;
        _clearing ??= Task.Run(() =>          // only a folder this player made (its mark in it) is emptied
        {
            try { if (File.Exists(Path.Combine(data, Mark))) Directory.Delete(data, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        });
        return new WebView2Media(data, path);
    }

    /// <summary>The page: the player and nothing else. Its script only keeps full screen away and writes a failure in the title.</summary>
    internal string Page()
    {
        string tag = _video ? "video" : "audio";
        return "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; "
            + "media-src " + Address + "; style-src 'unsafe-inline'; script-src 'unsafe-inline'\"><style>html,body{margin:0;width:100%;height:100%;background:#202020}"
            + "body{display:flex;align-items:center;justify-content:center}video{width:100%;height:100%}audio{width:90%}</style></head><body>"
            + "<" + tag + " id=\"m\" controls preload=\"metadata\" controlsList=\"nodownload nofullscreen noremoteplayback\" disablePictureInPicture "
            + "src=\"" + Address + "\"></" + tag + "><script>var m=document.getElementById('m');"
            + "m.addEventListener('dblclick',function(e){e.preventDefault();e.stopPropagation();},true);"
            + "m.addEventListener('error',function(){document.title='leaf-error:'+(m.error?m.error.code:0);});"
            + "</script></body></html>";
    }

    /// <summary>The self-test asks the page (only the test reads what it answers).</summary>
    internal Task<string> Run(string script) => _controller?.CoreWebView2.ExecuteScriptAsync(script) ?? Task.FromResult("null");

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
            File.WriteAllText(Path.Combine(_data, Mark), "Leaf Studio: the 工作台 player's WebView2 data, emptied once per start.");
            var options = new CoreWebView2EnvironmentOptions(string.Join(' ', Quiet)) { AllowSingleSignOnUsingOSPrimaryAccount = false };
            _env ??= await CoreWebView2Environment.CreateAsync(null, _data, options);
            var controller = await _env.CreateCoreWebView2ControllerAsync(host);
            if (_host != host || _gone) { controller.Close(); return; }
            _controller = controller;          // owned from here: closed with the player whatever fails next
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
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            web.WebResourceRequested += (_, e) => Answer(e);
            bool first = true;
            web.NavigationStarting += (_, e) =>
            {
                if (first && e.Uri.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase)) { first = false; return; }
                e.Cancel = true;
                Refused++;
            };
            web.FrameNavigationStarting += (_, e) => { e.Cancel = true; Refused++; };
            web.NewWindowRequested += (_, e) => { e.Handled = true; Refused++; };
            web.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
            web.LaunchingExternalUriScheme += (_, e) => { e.Cancel = true; Refused++; };
            web.ScreenCaptureStarting += (_, e) => e.Cancel = true;
            web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            web.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
            web.ContextMenuRequested += (_, e) => e.Handled = true;
            web.ContainsFullScreenElementChanged += (_, _) =>
            {
                if (web.ContainsFullScreenElement) _ = web.ExecuteScriptAsync("document.exitFullscreen&&document.exitFullscreen()");
            };
            web.DocumentTitleChanged += (_, _) =>
            {
                if (web.DocumentTitle.StartsWith("leaf-error", StringComparison.Ordinal)) Problem?.Invoke("workbench.media.failed");
            };
            web.ProcessFailed += (_, _) => Problem?.Invoke("workbench.media.failed");
            Fit();
            web.NavigateToString(Page());
        }
        catch (Exception e) when (e is COMException or WebView2RuntimeNotFoundException or UnauthorizedAccessException or IOException or InvalidOperationException or ArgumentException)
        {
            Problem?.Invoke("workbench.media.noview");
        }
    }

    /// <summary>The file at its address (all of it, or the one range asked, at most <see cref="Part"/> at a time), read off the window's
    /// thread; anything else: refused. A range that is not one plain range of this file: 416.</summary>
    private void Answer(CoreWebView2WebResourceRequestedEventArgs e)
    {
        var env = _env!;
        var request = e.Request;
        if (!string.Equals(request.Uri, Address, StringComparison.Ordinal) || request.Method is not ("GET" or "HEAD"))
        {
            Blocked++;
            e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
            return;
        }
        string? range = request.Headers.Contains("Range") ? request.Headers.GetHeader("Range") : null;
        bool head = request.Method == "HEAD";
        var deferral = e.GetDeferral();
        _ = Serve();

        async Task Serve()
        {
            Reply reply;
            try { reply = await Task.Run(() => Read(_path, range, head)); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { reply = new Reply(404, "Not Found", "", null); }
            try
            {
                if (_gone) return;
                if (reply.Status == 404) Problem?.Invoke("workbench.media.failed");
                if (reply.Status is 200 or 206) { Served++; if (reply.Status == 206) Parts++; }
                e.Response = env.CreateWebResourceResponse(reply.Body is null ? null : new MemoryStream(reply.Body, writable: false), reply.Status, reply.Reason, reply.Headers);
            }
            catch (Exception x) when (x is COMException or InvalidOperationException or ObjectDisposedException) { }
            finally
            {
                try { deferral.Complete(); }
                catch (Exception x) when (x is COMException or InvalidOperationException or ObjectDisposedException) { }
            }
        }
    }

    internal sealed record Reply(int Status, string Reason, string Headers, byte[]? Body);

    /// <summary>One plain range "bytes=a-b", "bytes=a-" or "bytes=-n" of a file of <paramref name="size"/> bytes; anything else: null.</summary>
    internal static (long From, long To)? Range(string range, long size)
    {
        if (!range.StartsWith("bytes=", StringComparison.Ordinal) || size <= 0) return null;
        string spec = range[6..];
        int dash = spec.IndexOf('-');
        if (dash < 0 || spec.IndexOf('-', dash + 1) >= 0 || spec.Contains(',')) return null;
        string a = spec[..dash], b = spec[(dash + 1)..];
        static bool Num(string t, out long n) { n = 0; return t.Length > 0 && t.All(char.IsAsciiDigit) && long.TryParse(t, System.Globalization.NumberStyles.None, CultureInfo.InvariantCulture, out n); }
        if (a.Length == 0)
        {
            if (!Num(b, out long last) || last == 0) return null;
            return (Math.Max(0, size - Math.Min(last, size)), size - 1);
        }
        if (!Num(a, out long from) || from >= size) return null;
        if (b.Length == 0) return (from, size - 1);
        if (!Num(b, out long to) || to < from) return null;
        return (from, Math.Min(to, size - 1));
    }

    /// <summary>What to answer (off the window's thread): the file shared with writers and deleters (nothing locked).</summary>
    internal static Reply Read(string path, string? range, bool head)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
        long size = file.Length, from = 0, to = size - 1;
        string type = Type(path);
        if (range is not null)
        {
            if (Range(range, size) is not { } r)
                return new Reply(416, "Range Not Satisfiable", "Content-Range: bytes */" + size.ToString(CultureInfo.InvariantCulture), null);
            (from, to) = r;
            to = Math.Min(to, from + Part - 1);
        }
        else if (size > Part)
            // no range asked of a large file: the first part, said as a range (a player asks for the rest; Chromium always asks a range)
            (range, to) = ("bytes=0-", Part - 1);
        long length = Math.Max(0, to - from + 1);
        bool part = range is not null;
        string headers = "Content-Type: " + type + "\r\nAccept-Ranges: bytes\r\nContent-Length: " + length.ToString(CultureInfo.InvariantCulture)
            + (part ? "\r\nContent-Range: bytes " + from.ToString(CultureInfo.InvariantCulture) + "-" + to.ToString(CultureInfo.InvariantCulture) + "/" + size.ToString(CultureInfo.InvariantCulture) : "")
            + "\r\nCache-Control: no-store";
        if (head || length == 0) return new Reply(part ? 206 : 200, part ? "Partial Content" : "OK", headers, head ? null : []);
        file.Position = from;
        var bytes = new byte[length];
        file.ReadExactly(bytes);
        return new Reply(part ? 206 : 200, part ? "Partial Content" : "OK", headers, bytes);
    }

    private static string Type(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" => "video/mp4", ".webm" => "video/webm", ".mp3" => "audio/mpeg", ".wav" => "audio/wav", ".m4a" => "audio/mp4", ".ogg" => "audio/ogg",
        _ => "application/octet-stream",
    };

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        Close();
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

    private void Close()
    {
        _gone = true;
        try { _controller?.Close(); }
        catch (Exception x) when (x is COMException or InvalidOperationException) { }
        _controller = null;
    }

    /// <summary>It stops: the web view (and what it plays) is closed.</summary>
    public void Dispose() => Close();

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
