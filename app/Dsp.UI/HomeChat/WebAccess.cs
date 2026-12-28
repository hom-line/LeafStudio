using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>Why a connection did not work: the key of the words to tell the person (chat.web.*), and a detail (an HTTP status).</summary>
public sealed class WebProblem(string key, string detail = "") : Exception(key + (detail.Length > 0 ? " " + detail : ""))
{
    public string Key { get; } = key;
    public string Detail { get; } = detail;

    /// <summary>S6.LH1: how long the service asked to wait (its Retry-After), when it said so.</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>S6.LH1: how many more times Leaf Chat asked before it gave up (0: not asked again).</summary>
    public int Retried { get; init; }

    /// <summary>S6.LH2 (C5 A): the start (at most 4 KB) of what a refused chat request answered (400 or 413); never shown.</summary>
    public string Said { get; init; } = "";
}

/// <summary>What a page answered with: where it ended up (after redirects), its type, its text (decoded), and whether it was cut.</summary>
public sealed record WebFetched(Uri Final, string MediaType, string Body, bool Cut);

/// <summary>S6.48 (spec 3.2, N2 A): every connection Leaf Studio makes to the internet goes through here, and only when the person pressed
/// something. The rules are in this one file:
/// <list type="bullet">
/// <item>only http and https (a cloud model only https, or http on this computer itself);</item>
/// <item>no address on the local network: the names are looked up when the connection is made, and every address must be public (a
/// cloud service on 127.0.0.1 is the only exception, and then every address must be this computer);</item>
/// <item>no proxy (so the address can be checked when connecting), no cookies, no Referer, its own User-Agent;</item>
/// <item>redirects followed by hand, at most <see cref="MaxRedirects"/>, each checked again (a POST is never redirected);</item>
/// <item>a page at most <see cref="MaxPageBytes"/> and <see cref="Timeout"/>, an API answer at most <see cref="MaxApiBytes"/>.</item>
/// </list></summary>
public sealed class WebAccess : IDisposable
{
    public const string UserAgent = "LeafStudio/6.48";
    public const int MaxRedirects = 5;
    public const long MaxPageBytes = 2L << 20, MaxApiBytes = 5L << 20;
    /// <summary>A page or an API answer at most; an event stream or a download waiting at most <see cref="Idle"/> (tests make them short).</summary>
    public static TimeSpan Timeout { get; internal set; } = TimeSpan.FromSeconds(15);
    public static TimeSpan Idle { get; internal set; } = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;
    private readonly bool _loopback;

    /// <param name="loopback">Only this computer (a cloud service on 127.0.0.1); otherwise only public addresses.</param>
    /// <param name="decompress">False for the downloader (agy648 #7: a .gz stays as it was sent, its SHA-256 and size are the server's).</param>
    public WebAccess(bool loopback = false, bool decompress = true) : this(Handler(loopback, decompress), loopback) { }

    /// <param name="handler">Tests only (answers without a socket).</param>
    internal WebAccess(HttpMessageHandler handler, bool loopback = false)
    {
        _loopback = loopback;
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }

    public void Dispose() => _http.Dispose();

    /// <summary>No proxy, no automatic redirects, no cookies; the socket connects only after every address of the name was checked.</summary>
    internal static SocketsHttpHandler Handler(bool loopback, bool decompress = true) => new()
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = decompress ? DecompressionMethods.All : DecompressionMethods.None,
        ConnectTimeout = Timeout,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = async (context, token) =>
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token).ConfigureAwait(false);
            if (addresses.Length == 0) throw new HttpRequestException("WEB_UNREACHABLE");
            if (!addresses.All(a => Allowed(a, loopback))) throw new HttpRequestException("WEB_PRIVATE");
            Exception? last = null;
            // agy648 #15: with several addresses each gets a few seconds (an IPv6 that goes nowhere does not use up all of it)
            var each = addresses.Length > 1 ? TimeSpan.FromSeconds(5) : Timeout;
            foreach (var address in addresses)
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                using var one = CancellationTokenSource.CreateLinkedTokenSource(token);
                one.CancelAfter(each);
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), one.Token).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (SocketException e) { socket.Dispose(); last = e; }
                catch (OperationCanceledException e) when (!token.IsCancellationRequested) { socket.Dispose(); last = e; }
                catch { socket.Dispose(); throw; }
            }
            throw new HttpRequestException("WEB_UNREACHABLE", last);
        },
    };

    /// <summary>Whether an address may be connected to: with <paramref name="loopback"/> only this computer; otherwise only public ones.</summary>
    public static bool Allowed(IPAddress address, bool loopback)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return loopback ? IPAddress.IsLoopback(address) : !IsPrivate(address);
    }

    /// <summary>This computer, the local network, link-local, carrier NAT, multicast, reserved or unspecified (IPv4 and IPv6, also an IPv4
    /// address inside NAT64 or 6to4).</summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] is 0 or 10 or 127 || b[0] >= 224 || (b[0] == 100 && b[1] >= 64 && b[1] < 128) || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 192 && b[1] == 0 && b[2] is 0 or 2)
                || (b[0] == 198 && b[1] is 18 or 19) || (b[0] == 198 && b[1] == 51 && b[2] == 100) || (b[0] == 203 && b[1] == 0 && b[2] == 113);
        }
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return true;
        if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal
            || address.IsIPv6Multicast || address.IsIPv6UniqueLocal) return true;
        var v6 = address.GetAddressBytes();
        // NAT64 (64:ff9b::/96) and 6to4 (2002::/16) carry an IPv4 address; IPv4-compatible (::a.b.c.d)
        if (v6[0] == 0x00 && v6[1] == 0x64 && v6[2] == 0xff && v6[3] == 0x9b && v6.AsSpan(4, 8).IndexOfAnyExcept((byte)0) < 0)
            return IsPrivate(new IPAddress(v6.AsSpan(12, 4)));
        if (v6[0] == 0x20 && v6[1] == 0x02) return IsPrivate(new IPAddress(v6.AsSpan(2, 4)));
        // agy648 #15: local-use NAT64 (64:ff9b:1::/48) and Teredo (2001::/32)
        if (v6[0] == 0x00 && v6[1] == 0x64 && v6[2] == 0xff && v6[3] == 0x9b && v6[4] == 0x00 && v6[5] == 0x01) return true;
        if (v6[0] == 0x20 && v6[1] == 0x01 && v6[2] == 0x00 && v6[3] == 0x00) return true;
        if (v6.AsSpan(0, 12).IndexOfAnyExcept((byte)0) < 0) return true;
        // documentation (2001:db8::/32)
        return v6[0] == 0x20 && v6[1] == 0x01 && v6[2] == 0x0d && v6[3] == 0xb8;
    }

    /// <summary>A web address the person typed: http or https, a host, no user name or password in it. Null when it is not one.</summary>
    public static Uri? Check(string? text, bool httpsOnly = false)
    {
        text = (text ?? "").Trim();
        if (text.Length is 0 or > 4000 || !Uri.TryCreate(text, UriKind.Absolute, out var url)) return null;
        if (url.Scheme != Uri.UriSchemeHttps && (httpsOnly || url.Scheme != Uri.UriSchemeHttp)) return null;
        if (url.Host.Length == 0 || url.UserInfo.Length > 0) return null;
        return url;
    }

    /// <summary>The address as it may go in a record (no query string, no fragment: they can hold tokens).</summary>
    public static string Shown(Uri url) => url.GetLeftPart(UriPartial.Path);

    private void Before(Uri url, Func<Uri, bool>? hostOk)
    {
        if (Check(url.OriginalString) is null && Check(url.AbsoluteUri) is null) throw new WebProblem("chat.web.badurl");
        if (hostOk is not null && !hostOk(url)) throw new WebProblem("chat.web.host", url.Host);
        // an address typed as numbers is refused before connecting (the names are checked when connecting)
        if (IPAddress.TryParse(url.Host.Trim('[', ']'), out var ip) && !Allowed(ip, _loopback)) throw new WebProblem("chat.web.private", url.Host);
    }

    /// <summary>GET, following redirects by hand (each checked). The answer's headers are read; the caller reads the body.</summary>
    /// <param name="from">S6.65: asks for the rest from this byte on (then 206, 200 and 416 are the caller's).</param>
    /// <param name="official">S6.65: Leaf's own models (a Debug build may use the developer's token: <see cref="DevToken"/>).</param>
    private async Task<HttpResponseMessage> Get(Uri url, Func<Uri, bool>? hostOk, string accept, CancellationToken cancel, long from = 0, bool official = false)
    {
        for (int hop = 0; ; hop++)
        {
            Before(url, hostOk);
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Accept.ParseAdd(accept);
            if (from > 0) request.Headers.Range = new RangeHeaderValue(from, null);
            // only the first request: never sent on to where it is redirected, not even on the same host
            if (official && hop == 0) DevToken(request);
            HttpResponseMessage response;
            try { response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false); }
            finally { request.Dispose(); }
            int code = (int)response.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308)
            {
                var to = response.Headers.Location;
                response.Dispose();
                if (to is null) throw new WebProblem("chat.web.http", code.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (hop >= MaxRedirects) throw new WebProblem("chat.web.redirects");
                // agy648 #4: a Location that is not an address is an error, not a crash
                if (!(to.IsAbsoluteUri ? Uri.TryCreate(to.OriginalString, UriKind.Absolute, out var next) : Uri.TryCreate(url, to, out next)))
                    throw new WebProblem("chat.web.bad");
                url = next;
                continue;
            }
            if (code == 416 && from > 0) return response;
            if (!response.IsSuccessStatusCode)
            {
                response.Dispose();
                throw new WebProblem("chat.web.http", code.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            return response;
        }
    }

    /// <summary>S6.65 (spec 4.3): only in a Debug build: LEAF_DEV_HF_TOKEN of the developer's own environment, only to https://huggingface.co
    /// itself. A Release build has neither the call nor the name (T645 looks for it in the built file). Never shown or written anywhere.</summary>
    [System.Diagnostics.Conditional("DEBUG")]
    private static void DevToken(HttpRequestMessage request)
    {
#if DEBUG
        if (request.RequestUri is { Scheme: "https", Host: "huggingface.co", IsDefaultPort: true }
            && Environment.GetEnvironmentVariable("LEAF_DEV_HF_TOKEN") is { Length: > 3 and <= 200 } token
            && token.StartsWith("hf_", StringComparison.Ordinal) && token[3..].All(char.IsAsciiLetterOrDigit))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
#endif
    }

    /// <summary>What went wrong, as the person is told it (停止 is not a problem: it stays a cancellation).</summary>
    private static Exception Map(Exception e, CancellationToken user) => e switch
    {
        WebProblem => e,
        OperationCanceledException when user.IsCancellationRequested => e,
        OperationCanceledException => new WebProblem("chat.web.timeout"),
        HttpRequestException h when (h.Message + h.InnerException?.Message).Contains("WEB_PRIVATE", StringComparison.Ordinal) => new WebProblem("chat.web.private"),
        HttpRequestException or IOException => new WebProblem("chat.web.unreachable"),
        _ => e,
    };

    /// <summary>Reads at most <paramref name="max"/> bytes; <paramref name="cut"/> when there was more.</summary>
    private static async Task<(byte[] Bytes, bool Cut)> Read(HttpContent content, long max, CancellationToken cancel)
    {
        using var stream = await content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            int n = await stream.ReadAsync(chunk, cancel).ConfigureAwait(false);
            if (n == 0) return (buffer.ToArray(), false);
            long room = max - buffer.Length;
            if (n > room) { buffer.Write(chunk, 0, (int)room); return (buffer.ToArray(), true); }
            buffer.Write(chunk, 0, n);
        }
    }

    /// <summary>A web page (HTML or plain text), at most <see cref="MaxPageBytes"/> (the rest is cut) within <see cref="Timeout"/>.</summary>
    public async Task<WebFetched> Page(Uri url, CancellationToken cancel)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(Timeout);
        try
        {
            using var response = await Get(url, null, "text/html,application/xhtml+xml,text/plain;q=0.9,*/*;q=0.1", time.Token).ConfigureAwait(false);
            string type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "text/html";
            if (type is not ("text/html" or "application/xhtml+xml" or "text/plain")) throw new WebProblem("chat.web.type", type);
            var (bytes, cut) = await Read(response.Content, MaxPageBytes, time.Token).ConfigureAwait(false);
            string body = WebReader.Decode(bytes, response.Content.Headers.ContentType?.CharSet);
            return new WebFetched(response.RequestMessage?.RequestUri ?? url, type, body, cut);
        }
        catch (Exception e) when (Map(e, cancel) is var mapped && !ReferenceEquals(mapped, e)) { throw mapped; }
    }

    /// <summary>A JSON answer of an API (Hugging Face), at most <see cref="MaxApiBytes"/>, only from hosts <paramref name="hostOk"/> takes.</summary>
    public async Task<JsonNode?> Json(Uri url, Func<Uri, bool> hostOk, CancellationToken cancel, long max = MaxApiBytes, bool official = false)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(Timeout);
        try
        {
            using var response = await Get(url, hostOk, "application/json", time.Token, official: official).ConfigureAwait(false);
            var (bytes, cut) = await Read(response.Content, max, time.Token).ConfigureAwait(false);
            if (cut) throw new WebProblem("chat.web.toobig");
            try { return JsonNode.Parse(bytes); }
            catch (JsonException) { throw new WebProblem("chat.web.bad"); }
        }
        catch (Exception e) when (Map(e, cancel) is var mapped && !ReferenceEquals(mapped, e)) { throw mapped; }
    }

    /// <summary>A file, written to <paramref name="part"/> (a new file): the size is told to <paramref name="accept"/> first (a key of why not,
    /// or null); then the bytes as they come, at most <paramref name="max"/>; a read that waits longer than <see cref="Idle"/> stops it.
    /// Gives the bytes written and their SHA-256 (lower-case hex).</summary>
    public async Task<(long Bytes, string Sha256)> Download(Uri url, string part, long max, Func<long?, string?> accept, IProgress<(long Done, long? Total)>? progress,
        Func<Uri, bool>? hostOk, CancellationToken cancel)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        idle.CancelAfter(Timeout);
        try
        {
            using var response = await Get(url, hostOk, "*/*", idle.Token).ConfigureAwait(false);
            long? total = response.Content.Headers.ContentLength;
            if (total > max) throw new WebProblem("chat.web.toobig");
            if (accept(total) is { } refused) throw new WebProblem(refused);
            using var stream = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
            using var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var chunk = new byte[1 << 16];
            long done = 0;
            progress?.Report((0, total));
            while (true)
            {
                idle.CancelAfter(Idle);
                int n = await stream.ReadAsync(chunk, idle.Token).ConfigureAwait(false);
                if (n == 0) break;
                done += n;
                if (done > max) throw new WebProblem("chat.web.toobig");
                hash.AppendData(chunk, 0, n);
                await file.WriteAsync(chunk.AsMemory(0, n), idle.Token).ConfigureAwait(false);
                progress?.Report((done, total));
            }
            if (total is { } t && done != t) throw new WebProblem("chat.web.short");
            await file.FlushAsync(idle.Token).ConfigureAwait(false);
            return (done, Convert.ToHexStringLower(hash.GetHashAndReset()));
        }
        catch (Exception e) when (Map(e, cancel) is var mapped && !ReferenceEquals(mapped, e)) { throw mapped; }
    }

    /// <summary>S6.65: one of Leaf's models, <paramref name="size"/> bytes in all, into <paramref name="file"/> (open, only ours): what is already in
    /// it stays and only the rest is asked for. 206 from that very byte: goes on; 200: from the start; 416 or another part: once more from the
    /// start. <paramref name="accept"/> hears how many bytes are still to come (a key of why not, or null). A read that waits longer than
    /// <paramref name="idleTime"/> stops it; a slow one that goes on does not.</summary>
    public async Task Resume(Uri url, FileStream file, long size, TimeSpan idleTime, Func<long, WebProblem?> accept, Action<long> progress, Func<Uri, bool> hostOk, CancellationToken cancel)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        try
        {
            for (bool again = false; ; again = true)
            {
                long done = file.Length;
                idle.CancelAfter(idleTime);
                using var response = await Get(url, hostOk, "*/*", idle.Token, done, official: true).ConfigureAwait(false);
                int code = (int)response.StatusCode;
                var range = response.Content.Headers.ContentRange;
                if (code == 416 || code == 206 && (done == 0 || range is null || range.Unit != "bytes" || range.From != done || range.To != size - 1 || range.Length != size))
                {
                    if (again) throw new WebProblem("chat.web.http", code.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    file.SetLength(0);
                    continue;
                }
                if (code != 206) file.SetLength(done = 0);
                // another size than the registered one: not our file
                if (response.Content.Headers.ContentLength is { } length && done + length != size) throw new WebProblem("chat.official.hash");
                if (accept(size - done) is { } refused) throw refused;
                file.Position = done;
                progress(done);
                using var stream = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
                var chunk = new byte[1 << 17];
                while (true)
                {
                    idle.CancelAfter(idleTime);
                    int n = await stream.ReadAsync(chunk, idle.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    if (done + n > size) throw new WebProblem("chat.official.hash");
                    idle.CancelAfter(System.Threading.Timeout.InfiniteTimeSpan);
                    try { await file.WriteAsync(chunk.AsMemory(0, n), cancel).ConfigureAwait(false); }
                    catch (IOException) { throw new WebProblem("chat.official.write"); }
                    done += n;
                    progress(done);
                }
                if (done != size) throw new WebProblem("chat.web.short");
                return;
            }
        }
        catch (Exception e) when (Map(e, cancel) is var mapped && !ReferenceEquals(mapped, e)) { throw mapped; }
    }

    /// <summary>A cloud model (OpenAI-compatible): POST <paramref name="url"/> with the key, the <c>data:</c> of each server-sent event until
    /// <c>[DONE]</c>. Never redirected; 401/403 is the key, 429 too many.</summary>
    public async IAsyncEnumerable<string> Events(Uri url, string json, string? key, [EnumeratorCancellation] CancellationToken cancel)
    {
        Before(url, null);
        using var request = Request(HttpMethod.Post, url, key);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        HttpResponseMessage response;
        using (var first = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        {
            first.CancelAfter(Idle);
            try { response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, first.Token).ConfigureAwait(false); }
            catch (Exception e) when (Map(e, cancel) is var mapped && !ReferenceEquals(mapped, e)) { throw mapped; }
        }
        using (response)
        {
            int code = (int)response.StatusCode;
            if (code is 401 or 403) throw new WebProblem("chat.cloud.denied");
            // S6.LH1 (H2 A): how long a busy service asks to wait goes with the problem (ChatRetry reads it)
            if (code == 429) throw new WebProblem("chat.cloud.rate") { RetryAfter = AskedWait(response) };
            if (!response.IsSuccessStatusCode)
            {
                // S6.LH2 (C5 A): what a refused request said, to tell "too long" from other problems
                string said = code is 400 or 413 ? await DuplexScanPDF.Translate.LoopbackChat.StartOf(response, cancel).ConfigureAwait(false) : "";
                throw new WebProblem("chat.web.http", code.ToString(System.Globalization.CultureInfo.InvariantCulture)) { RetryAfter = code >= 500 ? AskedWait(response) : null, Said = said };
            }
            Stream stream;
            try { stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false); }
            catch (Exception e) when (Map(e, cancel) is var mapped && !ReferenceEquals(mapped, e)) { throw mapped; }
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (true)
            {
                string? line;
                // agy648 #8: each line within Idle, at most MaxLine characters
                using (var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                {
                    idle.CancelAfter(Idle);
                    try { line = await Line(reader, idle.Token).ConfigureAwait(false); }
                    catch (Exception e) when (Map(e, cancel) is var mapped && !ReferenceEquals(mapped, e)) { throw mapped; }
                }
                // S6.77 (Q1 A #2): the connection closed before [DONE]: the answer broke off (it does not replace an older one)
                if (line is null) throw new WebProblem("chat.web.broke");
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                string data = line[5..].Trim();
                if (data == "[DONE]") yield break;
                yield return data;
            }
        }
    }

    /// <summary>S6.LH1: the answer's Retry-After (seconds or a date) as a wait from now; null when it gave none (or one in the past).</summary>
    internal static TimeSpan? AskedWait(HttpResponseMessage response)
    {
        var asked = response.Headers.RetryAfter;
        TimeSpan? wait = asked?.Delta ?? (asked?.Date is { } at ? at - DateTimeOffset.UtcNow : null);
        return wait is { } w && w > TimeSpan.Zero ? w : null;
    }

    /// <summary>The longest line of an event stream.</summary>
    public const int MaxLine = 256 * 1024;

    private static async Task<string?> Line(StreamReader reader, CancellationToken cancel)
    {
        var b = new StringBuilder();
        var one = new char[1];
        while (true)
        {
            int n = await reader.ReadAsync(one.AsMemory(), cancel).ConfigureAwait(false);
            if (n == 0) return b.Length > 0 ? b.ToString() : null;
            if (one[0] == '\n') return b.ToString().TrimEnd('\r');
            if (b.Length >= MaxLine) throw new WebProblem("chat.web.toobig");
            b.Append(one[0]);
        }
    }

    /// <summary>agy648 #3: a key that is not plain visible ASCII is refused here (its words never go into an exception or a record).</summary>
    public static bool KeyOk(string? key) => string.IsNullOrEmpty(key) || (key.Length <= 400 && key.All(c => c is > ' ' and < (char)127));

    private static HttpRequestMessage Request(HttpMethod method, Uri url, string? key)
    {
        if (!KeyOk(key)) throw new WebProblem("chat.cloud.keybad");
        var request = new HttpRequestMessage(method, url);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        if (!string.IsNullOrEmpty(key)) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        return request;
    }

    /// <summary>測試連線: GET <c>models</c> under the cloud address with the key. Null when it answered; else the key of what went wrong.</summary>
    public async Task<string?> Probe(Uri models, string? key, CancellationToken cancel)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        time.CancelAfter(Timeout);
        try
        {
            Before(models, null);
            using var request = Request(HttpMethod.Get, models, key);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, time.Token).ConfigureAwait(false);
            int code = (int)response.StatusCode;
            return code is 401 or 403 ? "chat.cloud.denied" : code == 429 ? "chat.cloud.rate" : response.IsSuccessStatusCode ? null : "chat.web.http";
        }
        catch (Exception e) when (Map(e, cancel) is WebProblem p) { return p.Key; }
    }
}
