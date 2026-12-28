using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Dsp;

/// <summary>google_sync.py's client config: the "Desktop app" OAuth client JSON (installed.client_id).</summary>
public sealed record GoogleClient(string ClientId, string ClientSecret);

/// <summary>S4.15 (D195 A, D198 A): the Tk version's google_sync in C#.
/// <list type="bullet">
/// <item>Sign-in: OAuth 2.0 for installed apps in the system browser (Leaf never sees the password); PKCE S256 and
/// state; the answer arrives on 127.0.0.1 at a free port; at most 3 minutes; can be cancelled.</item>
/// <item>Scopes <c>openid email</c> and <c>drive.appdata</c> only (the app's own hidden folder).</item>
/// <item>Only accounts.google.com, oauth2.googleapis.com and www.googleapis.com; redirects are not followed.</item>
/// <item>The token is kept with DPAPI for this Windows user (same entropy as Tk, so both read it); without DPAPI in
/// memory only. It is never logged or shown; only the e-mail is.</item>
/// <item>No client is bundled (D198 A): the user may choose their own client file.</item>
/// </list></summary>
public static class GoogleSync
{
    public const string AuthUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    public const string TokenUrl = "https://oauth2.googleapis.com/token";
    public const string RevokeUrl = "https://oauth2.googleapis.com/revoke";
    public const string DriveFiles = "https://www.googleapis.com/drive/v3/files";
    public const string DriveUpload = "https://www.googleapis.com/upload/drive/v3/files";
    public static readonly IReadOnlyList<string> Scopes = ["openid", "email", "https://www.googleapis.com/auth/drive.appdata"];
    public static readonly IReadOnlySet<string> AllowedHosts = new HashSet<string>(StringComparer.Ordinal) { "accounts.google.com", "oauth2.googleapis.com", "www.googleapis.com" };
    public const string ClientFile = "google_oauth_client.json", TokenFile = "google_token.bin";
    public const int LoginTimeout = 180;

    // ------------------------------------------------------------------ client config
    /// <summary>bundled_client_paths: DSP_GOOGLE_CLIENT, DataDir\google_oauth_client.json, then the program folder
    /// and its assets folder.</summary>
    public static IReadOnlyList<string> ClientPaths(string dataDir, string? programDir = null)
    {
        var o = new List<string>();
        if (System.Environment.GetEnvironmentVariable("DSP_GOOGLE_CLIENT") is { } env && env.Trim().Length > 0) o.Add(env.Trim());
        o.Add(Path.Combine(dataDir, ClientFile));
        string root = programDir ?? AppContext.BaseDirectory;
        o.Add(Path.Combine(root, ClientFile));
        o.Add(Path.Combine(root, "assets", ClientFile));
        return o;
    }

    /// <summary>find_client: the first usable client, or GOOGLE_CLIENT_MISSING.</summary>
    public static (GoogleClient Client, string Path) FindClient(string dataDir, string? programDir = null)
    {
        foreach (string p in ClientPaths(dataDir, programDir))
        {
            if (!File.Exists(p)) continue;
            try { return (LoadClient(p), p); }
            catch (SyncError) { }
        }
        throw new SyncError("GOOGLE_CLIENT_MISSING");
    }

    public static bool HasClient(string dataDir, string? programDir = null)
    {
        try { FindClient(dataDir, programDir); return true; }
        catch (SyncError) { return false; }
    }

    /// <summary>load_client: the JSON must have installed.client_id (the Desktop app type).</summary>
    public static GoogleClient LoadClient(string path)
    {
        JsonObject? data;
        try { data = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { throw new SyncError("GOOGLE_CLIENT_MISSING", path); }
        if (data is null) throw new SyncError("GOOGLE_CLIENT_MISSING", path);
        var info = data["installed"] as JsonObject;
        if (info is null || !AppStore.Truthy(info["client_id"], false))
            throw new SyncError("GOOGLE_CLIENT_MISSING", "no \"installed\" client (choose the Desktop app type)");
        return new GoogleClient(AppStore.Str(info["client_id"]), info["client_secret"] is null ? "" : AppStore.Str(info["client_secret"]));
    }

    /// <summary>install_client: checks the chosen file, then copies its text into the settings folder.</summary>
    public static string InstallClient(string source, string dataDir)
    {
        LoadClient(source);
        string dst = Path.Combine(dataDir, ClientFile);
        Directory.CreateDirectory(dataDir);
        File.WriteAllText(dst, File.ReadAllText(source, Encoding.UTF8), new UTF8Encoding(false));
        return dst;
    }

    // ------------------------------------------------------------------ HTTP
    /// <summary>_check_host: GOOGLE_HTTP unless the host is one of the three.</summary>
    public static void CheckHost(string url)
    {
        string host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : "";
        if (!AllowedHosts.Contains(host)) throw new SyncError("GOOGLE_HTTP", "host not allowed: " + host);
    }

    /// <summary>A client that never follows redirects (a redirect could leave the three hosts).</summary>
    /// <summary>The HTTP client for sync: <see cref="DefaultHttp"/>, or one over a handler the tests give (kept open,
    /// so one fake answers the sign-in and the sync). The only file with network code in Leaf's sync (S4.15).</summary>
    public static HttpClient Http(Func<HttpMessageHandler>? handler) =>
        handler is null ? DefaultHttp() : new HttpClient(handler(), disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };

    public static HttpClient DefaultHttp() => new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>http_request: the host checked; an error status is GOOGLE_HTTP (status and the start of the body);
    /// no connection is GOOGLE_NETWORK.</summary>
    public static (int Status, byte[] Body) Request(HttpClient http, string url, string method = "GET", byte[]? data = null,
        IReadOnlyDictionary<string, string>? headers = null, CancellationToken cancel = default)
    {
        CheckHost(url);
        using var req = new HttpRequestMessage(new HttpMethod(method), url);
        string? contentType = null;
        if (headers is not null)
            foreach (var (k, v) in headers)
            {
                if (k.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) contentType = v;
                else req.Headers.TryAddWithoutValidation(k, v);
            }
        if (data is not null)
        {
            req.Content = new ByteArrayContent(data);
            if (contentType is not null) req.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }
        try
        {
            using var resp = http.Send(req, cancel);
            byte[] body;
            using (var s = resp.Content.ReadAsStream(cancel))
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                body = ms.ToArray();
            }
            int code = (int)resp.StatusCode;
            if (code >= 300)
                throw new SyncError("GOOGLE_HTTP", code + " " + Encoding.UTF8.GetString(body, 0, Math.Min(200, body.Length)));
            return (code, body);
        }
        catch (HttpRequestException e) { throw new SyncError("GOOGLE_NETWORK", Cut(e.Message)); }
        catch (TaskCanceledException e) when (!cancel.IsCancellationRequested) { throw new SyncError("GOOGLE_NETWORK", Cut(e.Message)); }
        catch (IOException e) { throw new SyncError("GOOGLE_NETWORK", Cut(e.Message)); }
    }

    private static string Cut(string s) => s.Length > 200 ? s[..200] : s;

    /// <summary>urllib.parse.urlencode (quote_plus: letters, digits and "_.-~" stay; a space is "+").</summary>
    public static string UrlEncode(IEnumerable<(string Key, string Value)> pairs) =>
        string.Join("&", pairs.Select(p => QuotePlus(p.Key) + "=" + QuotePlus(p.Value)));

    public static string QuotePlus(string s)
    {
        var sb = new StringBuilder();
        foreach (byte b in Encoding.UTF8.GetBytes(s))
        {
            char c = (char)b;
            if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '.' or '-' or '~') sb.Append(c);
            else if (c == ' ') sb.Append('+');
            else sb.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ OAuth
    private static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>pkce_pair: a 64-character verifier (48 random bytes) and its S256 challenge (43 characters).</summary>
    public static (string Verifier, string Challenge) PkcePair()
    {
        string verifier = B64Url(RandomNumberGenerator.GetBytes(48));
        return (verifier, B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    public static string BuildAuthUrl(string clientId, string redirectUri, string challenge, string state) =>
        AuthUrl + "?" + UrlEncode([("client_id", clientId), ("redirect_uri", redirectUri), ("response_type", "code"),
            ("scope", string.Join(" ", Scopes)), ("code_challenge", challenge), ("code_challenge_method", "S256"),
            ("state", state), ("access_type", "offline"), ("prompt", "consent")]);

    /// <summary>email_from_id_token: the e-mail claim, only to show which account is connected; "" when unreadable.</summary>
    public static string EmailFromIdToken(string idToken)
    {
        try
        {
            string[] parts = idToken.Split('.');
            if (parts.Length < 2) return "";
            string p = parts[1];
            foreach (char ch in p)
                if (!(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '=')) return "";
            p = p.TrimEnd('=').Replace('-', '+').Replace('_', '/');
            p += new string('=', (4 - p.Length % 4) % 4);
            var o = JsonNode.Parse(Convert.FromBase64String(p)) as JsonObject;
            return o?["email"] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? (string)v! : "";
        }
        catch (Exception e) when (e is FormatException or JsonException or ArgumentException or InvalidOperationException) { return ""; }
    }

    private const string DoneHtml = "<html><body style=\"font-family:sans-serif\"><h3>DuplexScanPDF</h3>"
        + "<p>Sign-in finished. You can close this tab and return to DuplexScanPDF.</p>"
        + "<p>登入完成，可以關閉這個分頁回到 DuplexScanPDF。</p></body></html>";

    /// <summary>sign_in: opens the browser at Google's page and waits (on 127.0.0.1 at a free port) for the answer;
    /// the state must match; then the code is exchanged for a token with the PKCE verifier. Returns the token (with
    /// "email" and "expires_at"; the id_token is dropped). Blocking: call it in the background.</summary>
    public static JsonObject SignIn(GoogleClient client, HttpClient http, Func<string, bool>? openBrowser = null,
        int timeoutSeconds = LoginTimeout, CancellationToken cancel = default, Func<double>? clock = null)
    {
        var (verifier, challenge) = PkcePair();
        string state = B64Url(RandomNumberGenerator.GetBytes(24));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Dictionary<string, string>? got = null;
        string redirect;
        try
        {
            redirect = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
            string url = BuildAuthUrl(client.ClientId, redirect, challenge, state);
            (openBrowser ?? OpenInBrowser)(url);
            var end = Stopwatch.StartNew();
            while (got is null && end.Elapsed.TotalSeconds < timeoutSeconds && !cancel.IsCancellationRequested)
            {
                if (!listener.Pending()) { Thread.Sleep(50); continue; }
                using var c = listener.AcceptTcpClient();
                got = Answer(c);
            }
        }
        finally { listener.Stop(); }
        if (got is null || !got.TryGetValue("state", out string? s) || s != state || !got.TryGetValue("code", out string? code) || code.Length == 0)
            throw new SyncError("GOOGLE_AUTH_FAILED", got is not null && got.TryGetValue("error", out string? err) ? err : "no answer");
        byte[] form = Encoding.ASCII.GetBytes(UrlEncode([("code", code), ("client_id", client.ClientId),
            ("client_secret", client.ClientSecret), ("redirect_uri", redirect), ("grant_type", "authorization_code"),
            ("code_verifier", verifier)]));
        var (_, body) = Request(http, TokenUrl, "POST", form, FormHeaders, cancel);
        var token = ParseObject(body);
        if (!AppStore.Truthy(token["refresh_token"], false)) throw new SyncError("GOOGLE_AUTH_FAILED", "no refresh token");
        token["email"] = EmailFromIdToken(token["id_token"] is JsonValue it && it.GetValueKind() == JsonValueKind.String ? (string)it! : "");
        token["expires_at"] = SyncCore.Num((clock ?? AppStore.UnixNow)() + ExpiresIn(token["expires_in"]) - 60);
        token.Remove("id_token");
        return token;
    }

    private static double ExpiresIn(JsonNode? n) => n is null ? 3000 : SyncCore.Float(n);

    /// <summary>One request on the loopback address: a code or error answer gets the "finished" page; anything else
    /// (favicon) a 404 and the wait goes on.</summary>
    private static Dictionary<string, string>? Answer(TcpClient c)
    {
        c.ReceiveTimeout = 5000;
        c.SendTimeout = 5000;
        var stream = c.GetStream();
        var head = new StringBuilder();
        var buf = new byte[4096];
        try
        {
            while (!head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal) && head.Length < 65536)
            {
                int n = stream.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                head.Append(Encoding.ASCII.GetString(buf, 0, n));
            }
        }
        catch (IOException) { return null; }
        string first = head.ToString().Split("\r\n")[0];
        string[] parts = first.Split(' ');
        string target = parts.Length > 1 ? parts[1] : "/";
        int q = target.IndexOf('?');
        var query = ParseQuery(q >= 0 ? target[(q + 1)..] : "");
        byte[] bytes;
        if (parts[0] != "GET" || (!query.ContainsKey("code") && !query.ContainsKey("error")))
        {
            bytes = Encoding.ASCII.GetBytes("HTTP/1.0 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            try { stream.Write(bytes); } catch (IOException) { }
            return null;
        }
        byte[] html = Encoding.UTF8.GetBytes(DoneHtml);
        bytes = Encoding.ASCII.GetBytes("HTTP/1.0 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + html.Length + "\r\nConnection: close\r\n\r\n");
        try { stream.Write(bytes); stream.Write(html); } catch (IOException) { }
        return query;
    }

    /// <summary>parse_qs (first value of each key; blank values dropped, as Python's default).</summary>
    public static Dictionary<string, string> ParseQuery(string query)
    {
        var o = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string part in query.Split('&', ';'))
        {
            int eq = part.IndexOf('=');
            if (eq < 0) continue;
            string k = Unquote(part[..eq]), v = Unquote(part[(eq + 1)..]);
            if (v.Length > 0 && !o.ContainsKey(k)) o[k] = v;
        }
        return o;
    }

    private static string Unquote(string s)
    {
        try { return Uri.UnescapeDataString(s.Replace('+', ' ')); }
        catch (UriFormatException) { return s; }
    }

    public static bool OpenInBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); return true; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    private static readonly IReadOnlyDictionary<string, string> FormHeaders =
        new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" };

    internal static JsonObject ParseObject(byte[] body)
    {
        try { return JsonNode.Parse(body) as JsonObject ?? throw new SyncError("GOOGLE_HTTP", "not a JSON object"); }
        catch (JsonException e) { throw new SyncError("GOOGLE_HTTP", Cut(e.Message)); }
    }

    /// <summary>refresh: a new access token from the refresh token.</summary>
    public static JsonObject Refresh(GoogleClient client, JsonObject token, HttpClient http, Func<double>? clock = null)
    {
        byte[] form = Encoding.ASCII.GetBytes(UrlEncode([("client_id", client.ClientId), ("client_secret", client.ClientSecret),
            ("refresh_token", AppStore.Str(token["refresh_token"])), ("grant_type", "refresh_token")]));
        var (_, body) = Request(http, TokenUrl, "POST", form, FormHeaders);
        var fresh = ParseObject(body);
        var o = (JsonObject)token.DeepClone();
        o["access_token"] = fresh["access_token"]?.DeepClone() ?? throw new SyncError("GOOGLE_HTTP", "no access token");
        o["expires_at"] = SyncCore.Num((clock ?? AppStore.UnixNow)() + ExpiresIn(fresh["expires_in"]) - 60);
        return o;
    }

    /// <summary>revoke: the refresh token (or the access token) revoked at Google.</summary>
    public static void Revoke(JsonObject token, HttpClient http)
    {
        string t = AppStore.Truthy(token["refresh_token"], false) ? AppStore.Str(token["refresh_token"])
            : AppStore.Truthy(token["access_token"], false) ? AppStore.Str(token["access_token"]) : "";
        if (t.Length > 0)
            Request(http, RevokeUrl + "?" + UrlEncode([("token", t)]), "POST", [], FormHeaders);
    }
}

/// <summary>Where the Google token is kept (google_sync.TokenStore, or a memory store in tests).</summary>
public interface ITokenStore
{
    JsonObject? Load();
    /// <summary>Saves; TOKEN_STORE_UNAVAILABLE when it can only be kept in memory.</summary>
    void Save(JsonObject token);
    void Delete();
}

/// <summary>google_sync.TokenStore: google_token.bin encrypted with DPAPI for this Windows user (entropy
/// "DuplexScanPDF-google-sync", description "DuplexScanPDF", CRYPTPROTECT_UI_FORBIDDEN, as Tk). Without DPAPI the
/// token lives in memory only.</summary>
public sealed class DpapiTokenStore(string path) : ITokenStore
{
    private static readonly byte[] Entropy = Encoding.ASCII.GetBytes("DuplexScanPDF-google-sync");
    private JsonObject? _memory;

    public string FilePath { get; } = path;

    public static bool Available()
    {
        try { return OperatingSystem.IsWindows() && Unprotect(Protect("probe"u8.ToArray())).AsSpan().SequenceEqual("probe"u8); }
        catch (CryptographicException) { return false; }
    }

    public void Save(JsonObject token)
    {
        _memory = (JsonObject)token.DeepClone();
        if (!Available()) throw new SyncError("TOKEN_STORE_UNAVAILABLE");
        string? dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, Protect(Encoding.UTF8.GetBytes(token.ToJsonString())));
        File.Move(tmp, FilePath, overwrite: true);
    }

    public JsonObject? Load()
    {
        if (_memory is { Count: > 0 }) return (JsonObject)_memory.DeepClone();
        byte[] raw;
        try { raw = File.ReadAllBytes(FilePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        try
        {
            if (!OperatingSystem.IsWindows()) return null;
            _memory = JsonNode.Parse(Unprotect(raw)) as JsonObject;
            return (JsonObject?)_memory?.DeepClone();
        }
        catch (Exception e) when (e is CryptographicException or JsonException or ArgumentException) { return null; }
    }

    public void Delete()
    {
        _memory = null;
        try { File.Delete(FilePath); }
        catch (DirectoryNotFoundException) { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CryptProtectData(ref DataBlob dataIn, string description, ref DataBlob entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, ref DataBlob entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LocalFree(IntPtr mem);

    internal static byte[] Protect(byte[] data) => Crypt(data, protect: true);
    internal static byte[] Unprotect(byte[] data) => Crypt(data, protect: false);

    private static byte[] Crypt(byte[] data, bool protect)
    {
        if (!OperatingSystem.IsWindows()) throw new CryptographicException("DPAPI needs Windows");
        var inH = GCHandle.Alloc(data, GCHandleType.Pinned);
        var enH = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            var dataIn = new DataBlob { Size = data.Length, Data = inH.AddrOfPinnedObject() };
            var entropy = new DataBlob { Size = Entropy.Length, Data = enH.AddrOfPinnedObject() };
            bool ok = protect
                ? CryptProtectData(ref dataIn, "DuplexScanPDF", ref entropy, IntPtr.Zero, IntPtr.Zero, 0x1, out var dataOut)
                : CryptUnprotectData(ref dataIn, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, 0x1, out dataOut);
            if (!ok) throw new CryptographicException("DPAPI failed");
            try
            {
                var result = new byte[dataOut.Size];
                Marshal.Copy(dataOut.Data, result, 0, dataOut.Size);
                return result;
            }
            finally { LocalFree(dataOut.Data); }
        }
        finally
        {
            inH.Free();
            enH.Free();
        }
    }
}

/// <summary>google_sync.GoogleDriveProvider: DuplexScanPDF_sync.json in the app's hidden Drive folder (appDataFolder).</summary>
public sealed class GoogleDriveProvider(GoogleClient client, ITokenStore store, HttpClient http, Func<double>? clock = null, Func<string>? boundary = null) : ISyncProvider, ISyncFiles
{
    public string Name => "google";

    // ------------------------------------------------------------------ S6.83s: the notes, as appdata files named LeafStudio_notes_<name>
    public const string NotesPrefix = "LeafStudio_notes_";

    private string? FindNamed(string name)
    {
        string q = GoogleSync.UrlEncode([("spaces", "appDataFolder"), ("q", "name = '" + name + "'"), ("fields", "files(id,name)"), ("pageSize", "10")]);
        var (_, body) = GoogleSync.Request(http, GoogleSync.DriveFiles + "?" + q, headers: Auth());
        var files = GoogleSync.ParseObject(body)["files"] as JsonArray;
        return files is { Count: > 0 } && files[0] is JsonObject f ? AppStore.Str(f["id"]) : null;
    }

    private static string Safe(string name) =>
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') ? NotesPrefix + name : throw new ArgumentException("name");

    public byte[]? Get(string name)
    {
        string? id = FindNamed(Safe(name));
        if (id is null) return null;
        return GoogleSync.Request(http, GoogleSync.DriveFiles + "/" + id + "?alt=media", headers: Auth()).Body;
    }

    public void Put(string name, byte[] data) => Upload(Safe(name), data, "application/octet-stream");

    public void Remove(string name)
    {
        string? id = FindNamed(Safe(name));
        if (id is not null) GoogleSync.Request(http, GoogleSync.DriveFiles + "/" + id, "DELETE", headers: Auth());
    }

    public void RemoveAll()
    {
        string? page = null;
        do
        {
            var pairs = new List<(string, string)> { ("spaces", "appDataFolder"), ("q", "name contains '" + NotesPrefix + "'"), ("fields", "nextPageToken,files(id,name)"), ("pageSize", "1000") };
            if (page is not null) pairs.Add(("pageToken", page));
            var (_, body) = GoogleSync.Request(http, GoogleSync.DriveFiles + "?" + GoogleSync.UrlEncode(pairs), headers: Auth());
            var o = GoogleSync.ParseObject(body);
            foreach (var f in o["files"] as JsonArray ?? [])
                if (f is JsonObject fo && AppStore.Str(fo["name"]).StartsWith(NotesPrefix, StringComparison.Ordinal))
                    GoogleSync.Request(http, GoogleSync.DriveFiles + "/" + AppStore.Str(fo["id"]), "DELETE", headers: Auth());
            page = o["nextPageToken"] is JsonValue p ? AppStore.Str(p) : null;
        } while (page is { Length: > 0 });
    }

    /// <summary>Writes a named appdata file: over the one there, or a new one.</summary>
    private void Upload(string name, byte[] data, string type)
    {
        string? id = FindNamed(name);
        if (id is not null)
        {
            var h = Auth();
            h["Content-Type"] = type;
            GoogleSync.Request(http, GoogleSync.DriveUpload + "/" + id + "?uploadType=media", "PATCH", data, h);
            return;
        }
        string b = "dsp" + (boundary ?? (() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))))();
        byte[] meta = Encoding.UTF8.GetBytes("{\"name\": \"" + name + "\", \"parents\": [\"appDataFolder\"]}");
        using var ms = new MemoryStream();
        void W(string s) => ms.Write(Encoding.ASCII.GetBytes(s));
        W("--" + b + "\r\nContent-Type: application/json; charset=UTF-8\r\n\r\n"); ms.Write(meta);
        W("\r\n--" + b + "\r\nContent-Type: " + type + "\r\n\r\n"); ms.Write(data);
        W("\r\n--" + b + "--\r\n");
        var hh = Auth();
        hh["Content-Type"] = "multipart/related; boundary=" + b;
        GoogleSync.Request(http, GoogleSync.DriveUpload + "?uploadType=multipart&fields=id", "POST", ms.ToArray(), hh);
    }

    private JsonObject Token()
    {
        var token = store.Load();
        if (token is null || !AppStore.Truthy(token["refresh_token"], false)) throw new SyncError("GOOGLE_TOKEN_MISSING");
        if (!AppStore.Truthy(token["access_token"], false) || SyncCore.Float(token["expires_at"]) < (clock ?? AppStore.UnixNow)())
        {
            token = GoogleSync.Refresh(client, token, http, clock);
            try { store.Save(token); }
            catch (SyncError) { }                       // memory only
        }
        return token;
    }

    private Dictionary<string, string> Auth() => new() { ["Authorization"] = "Bearer " + AppStore.Str(Token()["access_token"]) };

    private string? Find()
    {
        string q = GoogleSync.UrlEncode([("spaces", "appDataFolder"), ("q", "name = '" + SyncCore.SyncFile + "'"),
            ("fields", "files(id,name,modifiedTime)"), ("pageSize", "10")]);
        var (_, body) = GoogleSync.Request(http, GoogleSync.DriveFiles + "?" + q, headers: Auth());
        var files = GoogleSync.ParseObject(body)["files"] as JsonArray;
        return files is { Count: > 0 } && files[0] is JsonObject f ? AppStore.Str(f["id"]) : null;
    }

    public JsonObject? Read()
    {
        string? id = Find();
        if (id is null) return null;
        var (_, body) = GoogleSync.Request(http, GoogleSync.DriveFiles + "/" + id + "?alt=media", headers: Auth());
        JsonNode? n;
        try { n = JsonNode.Parse(body); }
        catch (JsonException e) { throw new SyncError("BAD_REMOTE", e.Message); }
        return SyncCore.Validate(n);
    }

    public void Write(JsonObject payload)
    {
        byte[] data = Encoding.UTF8.GetBytes(payload.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        string? id = Find();
        if (id is not null)
        {
            var h = Auth();
            h["Content-Type"] = "application/json";
            GoogleSync.Request(http, GoogleSync.DriveUpload + "/" + id + "?uploadType=media", "PATCH", data, h);
            return;
        }
        string b = "dsp" + (boundary ?? (() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))))();
        byte[] meta = Encoding.UTF8.GetBytes("{\"name\": \"" + SyncCore.SyncFile + "\", \"parents\": [\"appDataFolder\"]}");
        using var ms = new MemoryStream();
        void W(string s) => ms.Write(Encoding.ASCII.GetBytes(s));
        W("--" + b + "\r\nContent-Type: application/json; charset=UTF-8\r\n\r\n"); ms.Write(meta);
        W("\r\n--" + b + "\r\nContent-Type: application/json\r\n\r\n"); ms.Write(data);
        W("\r\n--" + b + "--\r\n");
        var hh = Auth();
        hh["Content-Type"] = "multipart/related; boundary=" + b;
        GoogleSync.Request(http, GoogleSync.DriveUpload + "?uploadType=multipart&fields=id", "POST", ms.ToArray(), hh);
    }

    public void DeleteRemote()
    {
        string? id = Find();
        if (id is not null) GoogleSync.Request(http, GoogleSync.DriveFiles + "/" + id, "DELETE", headers: Auth());
    }

    /// <summary>disconnect: deletes the remote file (when asked), revokes the token at Google, deletes the local
    /// token; returns the codes of the steps that did not finish.</summary>
    public IReadOnlyList<string> Disconnect(bool deleteRemote)
    {
        var token = store.Load();
        var errors = new List<string>();
        bool has = token is { Count: > 0 };
        if (deleteRemote && has)
        {
            try { DeleteRemote(); }
            catch (SyncError e) { errors.Add(e.Code); }
        }
        if (has)
        {
            try { GoogleSync.Revoke(token!, http); }
            catch (SyncError e) { errors.Add(e.Code); }
        }
        store.Delete();
        return errors;
    }
}

/// <summary>A token kept in memory only (tests; and when DPAPI is missing).</summary>
public sealed class MemoryTokenStore(JsonObject? token = null) : ITokenStore
{
    private JsonObject? _token = token;
    public List<JsonObject> Saved { get; } = [];
    public bool Deleted { get; private set; }
    public JsonObject? Load() => (JsonObject?)_token?.DeepClone();
    public void Save(JsonObject token) { _token = (JsonObject)token.DeepClone(); Saved.Add((JsonObject)token.DeepClone()); }
    public void Delete() { _token = null; Deleted = true; }
}
