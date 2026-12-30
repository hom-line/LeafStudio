using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.HomeChat;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.48 (spec _handoff/S6_48_NETWORK_SPEC_zh_TW.md, N1-N10 A): the network features. Never the internet (N9 A): fake handlers, and a
/// fake server on 127.0.0.1 (<see cref="S648Server"/>).</summary>
internal static partial class Program
{
    private sealed record S648Seen(string Method, Uri Url, string Headers, string Body);

    /// <summary>Answers without a socket; what it was asked is in <see cref="Seen"/>.</summary>
    private sealed class S648Handler(Func<Uri, string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<S648Seen> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancel);
            lock (Seen) Seen.Add(new S648Seen(request.Method.Method, request.RequestUri!, request.Headers.ToString(), body));
            var r = answer(request.RequestUri!, body);
            r.RequestMessage = request;
            return r;
        }

        protected override void Dispose(bool disposing) { }
    }

    /// <summary>Never answers (until it is cancelled).</summary>
    private sealed class S648Silent : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            await Task.Delay(Timeout.Infinite, cancel);
            throw new InvalidOperationException("never");
        }
    }

    /// <summary>A body that gives <paramref name="first"/>, then waits until it is cancelled.</summary>
    private sealed class S648Hang(byte[] first) : Stream
    {
        private bool _given;
        public volatile bool Waiting;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            if (!_given)
            {
                _given = true;
                first.CopyTo(buffer);
                return first.Length;
            }
            Waiting = true;
            await Task.Delay(Timeout.Infinite, cancel);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static HttpResponseMessage S648Answer(int code, string body, string type = "text/html; charset=utf-8", string? location = null)
    {
        var r = new HttpResponseMessage((HttpStatusCode)code) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
        r.Content.Headers.TryAddWithoutValidation("Content-Type", type);
        if (location is not null) r.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return r;
    }

    /// <summary>A control's words: its own when it is a text, else those of the texts in it.</summary>
    private static string S648Words(Control root, string name)
    {
        var c = root.GetVisualDescendants().OfType<Control>().First(x => x.Name == name);
        return c is TextBlock t ? t.Text ?? "" : string.Concat(c.GetVisualDescendants().OfType<TextBlock>().Select(x => x.Text));
    }

    private static string S648Error(Func<Task> act)
    {
        var t = Task.Run(act);
        try { t.Wait(30_000); }
        catch (AggregateException e) when (e.InnerException is WebProblem p) { return p.Key; }
        return t.IsCompletedSuccessfully ? "" : t.Exception?.InnerException?.GetType().Name ?? "timeout";
    }

    /// <summary>T549 (N2 A): the connection rules: http/https only, no address on this computer or the local network (also after a
    /// redirect, and by name when connecting), at most 5 redirects, no cookies or Referer, its own User-Agent, sizes, types.</summary>
    private static void T549WebRules()
    {
        // addresses
        True(WebAccess.Check("https://example.com/a?b=1") is not null && WebAccess.Check("http://example.com") is not null, "http and https");
        foreach (string bad in new[] { "ftp://example.com", "file:///C:/x", "javascript:alert(1)", "example.com", "https://user:pw@example.com/", "", "https://" })
            True(WebAccess.Check(bad) is null, "refused: " + bad);
        True(WebAccess.Check("http://example.com", httpsOnly: true) is null, "https only for a cloud model");
        Eq("https://example.com/a", WebAccess.Shown(new Uri("https://example.com/a?token=SECRET#x")), "no query string in what is shown or kept");
        foreach (string ip in new[] { "127.0.0.1", "10.1.2.3", "172.16.0.1", "192.168.1.1", "169.254.1.1", "100.64.0.1", "0.0.0.0", "224.0.0.1", "::1", "fe80::1", "fc00::1",
                     "::ffff:192.168.1.1", "64:ff9b::a00:1", "2002:c0a8:101::1" })
            True(WebAccess.IsPrivate(IPAddress.Parse(ip)), "private: " + ip);
        foreach (string ip in new[] { "8.8.8.8", "1.1.1.1", "2606:4700:4700::1111", "64:ff9b::808:808" })
            True(!WebAccess.IsPrivate(IPAddress.Parse(ip)), "public: " + ip);
        True(WebAccess.Allowed(IPAddress.Loopback, true) && !WebAccess.Allowed(IPAddress.Parse("8.8.8.8"), true), "a cloud service on this computer: only this computer");
        using (var handler = WebAccess.Handler(false))
            True(!handler.UseProxy && !handler.AllowAutoRedirect && !handler.UseCookies && handler.ConnectCallback is not null, "no proxy, no redirects, no cookies, checked connect");

        // the real connection: an address on this computer is refused, as numbers and by name (nothing reaches the server)
        using (var server = new S648Server(1, (_, _) => Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nhi")))
        {
            using var real = new WebAccess();
            Eq("chat.web.private", S648Error(() => real.Page(new Uri($"http://127.0.0.1:{server.Port}/"), CancellationToken.None)), "127.0.0.1 refused");
            Eq("chat.web.private", S648Error(() => real.Page(new Uri($"http://localhost:{server.Port}/"), CancellationToken.None)), "localhost refused when connecting");
            Thread.Sleep(200);
            True(!server.Pending && server.Heads.Count == 0, "nothing reached this computer's server");
            // the cloud exception: http on 127.0.0.1 only for a cloud service, over a real socket
            using var loop = new WebAccess(loopback: true);
            var page = S647Get(loop.Page(new Uri($"http://127.0.0.1:{server.Port}/"), CancellationToken.None));
            Eq("hi", page.Body, "a real socket on 127.0.0.1 for the cloud exception");
            True(server.Done.Wait(10_000), "the server answered");
            string head = server.Heads[0];
            True(head.Contains("User-Agent: LeafStudio/", StringComparison.Ordinal) && !head.Contains("Cookie", StringComparison.OrdinalIgnoreCase)
                && !head.Contains("Referer", StringComparison.OrdinalIgnoreCase), "own User-Agent, no cookies, no Referer: " + head);
            Eq("chat.web.private", S648Error(() => loop.Page(new Uri("http://8.8.8.8/"), CancellationToken.None)), "the loopback one never goes out");
        }

        // redirects: each checked, at most 5
        var hops = new S648Handler((u, _) => u.AbsolutePath switch
        {
            "/inside" => S648Answer(302, "", location: "http://192.168.1.10/admin"),
            "/away" => S648Answer(301, "", location: "/page"),
            "/page" => S648Answer(200, "<title>到了</title><p>好</p>"),
            "/image" => S648Answer(200, "x", "image/png"),
            "/gone" => S648Answer(404, "no"),
            "/big" => S648Answer(200, new string('a', (int)WebAccess.MaxPageBytes + 10)),
            _ => S648Answer(302, "", location: "/loop" + u.AbsolutePath.Length),
        });
        using var web = new WebAccess(hops);
        Eq("chat.web.private", S648Error(() => web.Page(new Uri("https://example.com/inside"), CancellationToken.None)), "a redirect into the local network is refused");
        True(!hops.Seen.Any(s => s.Url.Host == "192.168.1.10"), "never asked");
        var moved = S647Get(web.Page(new Uri("https://example.com/away"), CancellationToken.None));
        Eq("https://example.com/page", moved.Final.AbsoluteUri, "a relative redirect followed");
        int before = hops.Seen.Count;
        Eq("chat.web.redirects", S648Error(() => web.Page(new Uri("https://example.com/x"), CancellationToken.None)), "at most 5 redirects");
        Eq(WebAccess.MaxRedirects + 1, hops.Seen.Count - before, "six asks: the first and five redirects");
        Eq("chat.web.type", S648Error(() => web.Page(new Uri("https://example.com/image"), CancellationToken.None)), "only web pages");
        Eq("chat.web.http", S648Error(() => web.Page(new Uri("https://example.com/gone"), CancellationToken.None)), "404");
        True(S647Get(web.Page(new Uri("https://example.com/big"), CancellationToken.None)) is { Cut: true } b && b.Body.Length == WebAccess.MaxPageBytes, "a page is cut at 2 MB");
        Eq("chat.web.host", S648Error(() => web.Json(new Uri("https://example.com/page"), HuggingFace.HostOk, CancellationToken.None)), "an API only on its own hosts");

        // agy648 #14: no answer in time; an API answer over 5 MB; IPv6 forms agy648 #15 named
        var was = WebAccess.Timeout;
        try
        {
            WebAccess.Timeout = TimeSpan.FromMilliseconds(300);
            using var silent = new WebAccess(new S648Silent());
            Eq("chat.web.timeout", S648Error(() => silent.Page(new Uri("https://example.com/"), CancellationToken.None)), "a page that does not answer");
        }
        finally { WebAccess.Timeout = was; }
        using var huge = new WebAccess(new S648Handler((_, _) => S648Answer(200, "[" + new string(' ', (int)WebAccess.MaxApiBytes) + "]", "application/json")));
        Eq("chat.web.toobig", S648Error(() => huge.Json(new Uri("https://huggingface.co/api/models"), HuggingFace.HostOk, CancellationToken.None)), "an API answer at most 5 MB");
        True(WebAccess.IsPrivate(IPAddress.Parse("64:ff9b:1::1")) && WebAccess.IsPrivate(IPAddress.Parse("2001:0:4136:e378::1")), "local NAT64 and Teredo");
        True(!WebAccess.KeyOk("sk with space") && !WebAccess.KeyOk("sk-中文") && WebAccess.KeyOk("sk-ABC_123.x") && WebAccess.KeyOk(null), "keys: visible ASCII only");
    }

    /// <summary>T550 (N1, N3 A): reading mode: the words of a page (no scripts, styles or forms), its title, headings, list items and links;
    /// the character set; at most 18000 characters in an attachment, with where and when it came from.</summary>
    private static void T550WebReader()
    {
        const string html = "<html><head><title>葉子 &amp; 書</title><style>p{color:red}</style><script>alert('x')</script></head><body>"
            + "<h1>標題</h1><p>第一段 <b>粗</b>。</p><!-- 註解 --><ul><li>一</li><li>二</li></ul><form><input value='密碼'></form>"
            + "<a href='/next?a=1'>下一頁</a><a href='javascript:x()'>壞</a><pre>code  here</pre></body></html>";
        var page = WebReader.Read(html, new Uri("https://example.com/a/b"));
        Eq("葉子 & 書", page.Title, "title");
        string plain = page.Plain();
        True(plain.Contains("標題", StringComparison.Ordinal) && plain.Contains("第一段 粗。", StringComparison.Ordinal) && plain.Contains("一", StringComparison.Ordinal), "the words: " + plain);
        foreach (string gone in new[] { "alert", "color:red", "註解", "密碼" }) True(!plain.Contains(gone, StringComparison.Ordinal), "left out: " + gone);
        True(page.Lines.Any(l => l.Kind == "h1") && page.Lines.Count(l => l.Kind == "li") == 2 && page.Lines.Any(l => l.Kind == "pre"), "headings, items, code");
        Eq(1, page.Links.Count, "only http(s) links");
        Eq("https://example.com/next?a=1", page.Links[0].Url.AbsoluteUri, "a link resolved against the page");
        // the character set from the header, the BOM or the page
        byte[] big5 = Encoding.GetEncoding(950).GetBytes("<meta charset=\"big5\"><p>繁體中文</p>");
        True(WebReader.Decode(big5, null).Contains("繁體中文", StringComparison.Ordinal), "Big5 from the page's meta");
        True(WebReader.Decode(Encoding.UTF8.GetBytes("<p>中文</p>"), "utf-8").Contains("中文", StringComparison.Ordinal), "UTF-8 from the header");
        // an attachment: where from, when, at most 18000 characters
        var big = WebReader.Read("<title>長</title>" + string.Concat(Enumerable.Repeat("<p>" + new string('字', 900) + "</p>", 40)), new Uri("https://example.com/long?token=SECRET"));
        var a = WebReader.Attachment(big, new DateTimeOffset(2026, 12, 13, 9, 30, 0, TimeSpan.Zero));
        Eq("web", a.Kind, "kind");
        True(a.Text.Contains("網址：https://example.com/long", StringComparison.Ordinal) && !a.Text.Contains("SECRET", StringComparison.Ordinal), "where from, without the query");
        True(a.Text.Contains("抓取時間", StringComparison.Ordinal) && a.Text.Length <= WebReader.MaxChars + 200, "when, and cut: " + a.Text.Length);
        True(a.Name.Contains("example.com", StringComparison.Ordinal), "the name says the host");

        // agy648 #11: HTML that is not tidy
        var odd = WebReader.Read("<p>開頭<form action=https://example.com/>表單內容</form><svg><g><svg></svg>圖內</g></svg>之後"
            + "<a href='/h'><h2>連結標題</h2></a><span data-href='/no'>字</span><script>var s='</scripts>';</script>尾<div><b>沒關", new Uri("https://example.com/"));
        string oddText = odd.Plain();
        foreach (string kept in new[] { "開頭", "之後", "連結標題", "尾", "沒關" }) True(oddText.Contains(kept, StringComparison.Ordinal), "kept: " + kept + " in " + oddText);
        foreach (string gone in new[] { "表單內容", "圖內", "var s", "scripts" }) True(!oddText.Contains(gone, StringComparison.Ordinal), "left out: " + gone + " in " + oddText);
        Eq(1, odd.Links.Count, "one link (data-href is not one)");
        True(odd.Links[0].Text == "連結標題" && odd.Links[0].Url.AbsolutePath == "/h", "a link around a heading keeps its words");
        Eq("a", WebReader.Cut("a😀", 2), "a cut never halves a character");
    }

    /// <summary>T551 (N7 A): 允許 Leaf Studio 上網 is off at first; while it is off nothing connects and every feature says why; it is kept in
    /// network.json (not in the settings or a backup); each feature explains itself the first time.</summary>
    private static void T551NetworkSwitch()
    {
        string chat = NewDir("s648-switch");
        var model = new S643Model();
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var home = S644Home(view);
            var hc = vm.HomeChat;
            var pages = new S648Handler((u, _) => S648Answer(200, "<title>頁</title><p>內容</p>"));
            hc.MakeWeb = _ => new WebAccess(pages);
            True(!hc.Network.Allowed, "off at first");
            Eq("chat.web.off", S647Get(hc.FetchPage("https://example.com/", CancellationToken.None)), "讀網址 off");
            Eq("chat.web.off", hc.Download("https://example.com/f.bin", Path.Combine(chat, "f.bin")), "下載 off");
            Eq("chat.web.off", S648Error(() => hc.SearchHf("qwen", CancellationToken.None)), "Hugging Face off");
            // the browser says it is off
            S643Click(view, HN.RailBrowser);
            Pump(() => S621Has(view, HN.Web));
            // S6.78 (H2 A, user 2026-12-23): it also asks whether to go online; 取消 leaves it off
            Pump(() => S621Has(view, HN.NetAsk));
            S643Click(view, HN.LaterOk);
            Pump(() => !S621Has(view, HN.NetAsk));
            True(!hc.Network.Allowed, "取消: still off");
            True(S648Words(view, HN.WebState).Contains(vm.T("chat.web.off"), StringComparison.Ordinal), "the browser says why");
            True(pages.Seen.Count == 0, "nothing connected while off");

            // turned on in 設定 → 一般 (ACCOUNT_MENU segment 2, B7 A: the 設定 page's Leaf Chat · 一般)
            Am2Settings(view, vm, home, "general");
            Pump(() => S621Has(view, HN.SetNetwork));
            Named<CheckBox>(view, HN.SetNetwork).IsChecked = true;
            Pump(() => File.Exists(ChatNetwork.PathIn(chat)) && File.ReadAllText(ChatNetwork.PathIn(chat)).Contains("\"allowed\": true", StringComparison.Ordinal)
                || File.Exists(ChatNetwork.PathIn(chat)) && File.ReadAllText(ChatNetwork.PathIn(chat)).Contains("\"allowed\":true", StringComparison.Ordinal));
            True(hc.Network.Allowed && ChatNetwork.Load(chat).Allowed, "kept in network.json");
            True(!File.Exists(ChatPrefs.PathIn(chat)) || !File.ReadAllText(ChatPrefs.PathIn(chat)).Contains("allowed", StringComparison.Ordinal), "not in Leaf Chat's settings");
            home = Am2Back(view, vm);

            // the first time: where it connects; 這個功能以後不用再說明
            Named<TextBox>(view, HN.Input).Text = "/fetch https://example.com/x";
            Named<Button>(view, HN.Send).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(() => S621Has(view, HN.Explain));
            True(S621Text(view, HN.Explain).Contains(vm.T("chat.net.explain.fetch"), StringComparison.Ordinal), "explains 讀網址");
            True(pages.Seen.Count == 0, "nothing connected before 知道了");
            S643Click(view, HN.ExplainGo);
            Pump(() => hc.Pending.Count == 1);
            Eq("web", hc.Pending[0].Kind, "the page attached");
            True(hc.Lines.Count == 0 && model.Asks.Count == 0, "nothing sent to the model");
            Pump(() => ChatNetwork.Load(chat).Explained.Contains("fetch"));
            Named<TextBox>(view, HN.Input).Text = "/fetch https://example.com/y";
            Named<Button>(view, HN.Send).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(() => hc.Pending.Count == 2);
            True(!S621Has(view, HN.Explain), "not explained again");

            // turned off again: nothing connects
            Wait(hc.AllowNetwork(false));
            int asked = pages.Seen.Count;
            Eq("chat.web.off", S647Get(hc.FetchPage("https://example.com/z", CancellationToken.None)), "off again");
            Eq(asked, pages.Seen.Count, "nothing connected");
        }
        finally { Close(window, vm); }
    }

    /// <summary>Waits for what the settings file says, read every 0.1 s: read without a pause (every 5 ms) the test itself kept Windows from
    /// replacing the file now and then (S6.51: 1 of 25 runs).</summary>
    private static void S648Kept(string chat, Func<ChatNetwork, bool> done)
    {
        var since = System.Diagnostics.Stopwatch.StartNew();
        Pump(() =>
        {
            if (since.ElapsedMilliseconds < 100) return false;
            since.Restart();
            return done(ChatNetwork.Load(chat));
        });
    }

    /// <summary>T552 (N1 A): the reading browser: an address (never a search), the page's words and links, back and forward, tabs (at most 8),
    /// bookmarks and history (no query string; 清除歷史), ✨ 摘要 (attached with a question, not sent), 讀網址 in 📎.</summary>
    private static void T552Browser()
    {
        string chat = NewDir("s648-browser");
        var model = new S643Model();
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            var pages = new S648Handler((u, _) => u.AbsolutePath switch
            {
                "/one" => S648Answer(200, "<title>第一頁</title><h1>一</h1><p>第一頁的內容</p><a href='/two?secret=1'>去第二頁</a>"),
                "/two" => S648Answer(200, "<title>第二頁</title><p>第二頁的內容</p>"),
                _ => S648Answer(404, ""),
            });
            hc.MakeWeb = _ => new WebAccess(pages);
            Wait(hc.AllowNetwork(true));
            S643Click(view, HN.RailBrowser);
            Pump(() => S621Has(view, HN.WebAddress));
            // not an address: says so, never searches
            Named<TextBox>(view, HN.WebAddress).Text = "葉子 是什麼";
            S643Click(view, HN.WebGo);
            Pump(() => S648Words(view, HN.Status).Contains(vm.T("chat.web.typeurl"), StringComparison.Ordinal));
            True(pages.Seen.Count == 0, "no search");
            // an address (https:// added); explained the first time
            Named<TextBox>(view, HN.WebAddress).Text = "example.com/one";
            S643Click(view, HN.WebGo);
            Pump(() => S621Has(view, HN.Explain));
            S643Click(view, HN.ExplainGo);
            Pump(() => S621Has(view, HN.WebTitle) && S648Words(view, HN.WebTitle) == "第一頁");
            Eq("https://example.com/one", pages.Seen[0].Url.AbsoluteUri, "https:// added");
            True(S621Text(view, HN.WebPage).Contains("第一頁的內容", StringComparison.Ordinal), "the page's words");
            // a link
            S643Click(view, HN.WebLink(0));
            Pump(() => S621Has(view, HN.WebTitle) && S648Words(view, HN.WebTitle) == "第二頁");
            S643Click(view, HN.WebBack);
            Pump(() => S621Has(view, HN.WebTitle) && S648Words(view, HN.WebTitle) == "第一頁");
            S643Click(view, HN.WebForward);
            Pump(() => S621Has(view, HN.WebTitle) && S648Words(view, HN.WebTitle) == "第二頁");
            // history and bookmarks without the query string
            S648Kept(chat, n => n.History.Count >= 2);
            var kept = File.ReadAllText(ChatNetwork.PathIn(chat));
            True(!kept.Contains("secret", StringComparison.Ordinal), "no query string in the history: " + kept);
            S643Click(view, HN.WebStar);
            S648Kept(chat, n => n.Bookmarks.Count == 1);
            Eq("https://example.com/two", ChatNetwork.Load(chat).Bookmarks[0].Url, "bookmark");
            S643Click(view, HN.WebMarks);
            Pump(() => S621Has(view, HN.WebClearHistory));
            S643Click(view, HN.WebClearHistory);
            S648Kept(chat, n => n.History.Count == 0);
            Eq(1, ChatNetwork.Load(chat).Bookmarks.Count, "bookmarks stay");
            // tabs: at most 8
            for (int i = 0; i < 9; i++) S643Click(view, HN.WebNewTab);
            Pump(() => S621Has(view, HN.WebTab(7)));
            True(!S621Has(view, HN.WebTab(8)), "at most 8 tabs");
            S643Click(view, HN.WebTab(0));
            Pump(() => S621Has(view, HN.WebTitle));
            // ✨ 摘要: attached with the question; nothing sent
            S643Click(view, HN.WebSummary);
            Pump(() => hc.Pending.Count == 1);
            Eq(vm.T("chat.web.summary.ask"), Named<TextBox>(view, HN.Input).Text, "the question in the bar");
            True(hc.Pending[0].Text.Contains("第二頁的內容", StringComparison.Ordinal) && model.Asks.Count == 0, "attached, not sent");
            // 📚 入庫 without the bridge: says why
            S643Click(view, HN.WebSave);
            Pump(() => S648Words(view, HN.Status).Contains(vm.T("chat.web.save.bridge"), StringComparison.Ordinal));
            // 讀網址 in 📎
            S643Click(view, HN.Attach);
            S643Click(view, HN.AttachUrl);
            Pump(() => S621Has(view, HN.FetchSheet));
            Named<TextBox>(view, HN.FetchUrl).Text = "https://example.com/one";
            S643Click(view, HN.FetchGo);
            Pump(() => S621Has(view, HN.Explain));
            S643Click(view, HN.ExplainGo);
            Pump(() => hc.Pending.Count == 2);
            True(hc.Pending[1].Text.Contains("第一頁的內容", StringComparison.Ordinal), "讀網址 attached");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T553 (N4 A): the downloader: written as .part and renamed when complete; marked from the internet (no query string); 取消
    /// deletes the .part; a wrong SHA-256 deletes it; at most 3 at a time and 20 GB; only a file in a folder that is there.</summary>
    private static void T553Downloads()
    {
        string dir = NewDir("s648-downloads");
        byte[] data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("葉子下載測試", 5000)));
        var gate = new TaskCompletionSource();
        var files = new S648Handler((u, _) =>
        {
            if (u.AbsolutePath == "/slow")
            {
                var stream = new S648SlowStream(data, gate.Task);
                var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
                r.Content.Headers.ContentLength = data.Length;
                return r;
            }
            if (u.AbsolutePath == "/huge")
            {
                var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) };
                r.Content.Headers.ContentLength = ChatDownloads.MaxBytes + 1;
                return r;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        });
        var downloads = new ChatDownloads(() => new WebAccess(files));
        string target = Path.Combine(dir, "a.bin");
        Eq(null, downloads.Start(new Uri("https://example.com/files/a.bin?token=SECRET"), target), "started");
        Pump(() => downloads.All[0].State != "running");
        Eq("done", downloads.All[0].State, "done: " + downloads.All[0].Problem);
        True(File.ReadAllBytes(target).SequenceEqual(data) && !File.Exists(target + ".part"), "renamed when complete");
        string zone = File.ReadAllText(target + ":Zone.Identifier");
        True(zone.Contains("ZoneId=3", StringComparison.Ordinal) && zone.Contains("HostUrl=https://example.com/files/a.bin", StringComparison.Ordinal)
            && !zone.Contains("SECRET", StringComparison.Ordinal), "marked from the internet: " + zone);
        Eq(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data)), downloads.All[0].Sha256, "its SHA-256");

        // a wrong SHA-256: deleted
        string wrong = Path.Combine(dir, "wrong.gguf");
        Eq(null, downloads.Start(new Uri("https://example.com/w"), wrong, new string('0', 64)), "started");
        Pump(() => downloads.All[0].State != "running");
        Eq("chat.download.hash", downloads.All[0].Problem, "hash");
        True(!File.Exists(wrong) && !File.Exists(wrong + ".part"), "nothing left");
        // too big
        Eq(null, downloads.Start(new Uri("https://example.com/huge"), Path.Combine(dir, "huge.bin")), "started");
        Pump(() => downloads.All[0].State != "running");
        Eq("chat.web.toobig", downloads.All[0].Problem, "at most 20 GB");

        // at most 3 at a time; 取消 deletes the .part
        for (int i = 0; i < 3; i++) Eq(null, downloads.Start(new Uri("https://example.com/slow"), Path.Combine(dir, "s" + i + ".bin")), "slow " + i);
        Eq("chat.download.busy", downloads.Start(new Uri("https://example.com/slow"), Path.Combine(dir, "s3.bin")), "a fourth waits");
        Pump(() => File.Exists(Path.Combine(dir, "s0.bin.part")) && downloads.All.Count(d => d.State == "running") == 3);
        downloads.Cancel(downloads.All.First(d => d.Path.EndsWith("s0.bin", StringComparison.Ordinal)).Id);
        Pump(() => downloads.All.First(d => d.Path.EndsWith("s0.bin", StringComparison.Ordinal)).State == "cancelled");
        Pump(() => !File.Exists(Path.Combine(dir, "s0.bin.part")));
        True(!File.Exists(Path.Combine(dir, "s0.bin")), "cancelled: nothing left");
        gate.SetResult();
        Pump(() => downloads.Running == 0);
        True(File.Exists(Path.Combine(dir, "s1.bin")) && File.Exists(Path.Combine(dir, "s2.bin")), "the others finished");

        // where it may be written
        Eq("chat.download.place", ChatDownloads.Target("relative.bin"), "a full path only");
        Eq("chat.download.place", ChatDownloads.Target(dir), "not a folder");
        Eq("chat.download.place", ChatDownloads.Target(Path.Combine(dir, "missing", "x.bin")), "the folder must be there");
        Eq("chat.download.place", ChatDownloads.Target(@"\\server\share\x.bin"), "not a network share");
        Eq("chat.download.place", ChatDownloads.Target("//server/share/x.bin"), "not a network share with /");
        Eq("chat.download.place", ChatDownloads.Target(Path.Combine(dir, "CON.bin")), "not a device name");
        Eq("chat.download.place", ChatDownloads.Target(Path.Combine(dir, "a.bin:hidden")), "not a stream");
        // a body shorter than it said
        var shortBody = new ChatDownloads(() => new WebAccess(new S648Handler((_, _) =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
            r.Content.Headers.ContentLength = data.Length + 100;
            return r;
        })));
        string cutShort = Path.Combine(dir, "short.bin");
        Eq(null, shortBody.Start(new Uri("https://example.com/short"), cutShort), "started");
        Pump(() => shortBody.Running == 0 && shortBody.All[0].State != "running");
        True(shortBody.All[0].Problem is "chat.web.short" or "chat.web.unreachable" && !File.Exists(cutShort) && !File.Exists(cutShort + ".part"), "short: " + shortBody.All[0].Problem);
        Eq(null, ChatDownloads.Target(Path.Combine(dir, "new.bin")), "a new file");
        Eq("chat.web.badurl", downloads.Start(new Uri("ftp://example.com/x"), Path.Combine(dir, "ftp.bin")), "http(s) only");
    }

    /// <summary>A body that gives its first bytes, then waits for <paramref name="go"/> (or 取消) before the rest.</summary>
    private sealed class S648SlowStream(byte[] data, Task go) : Stream
    {
        private int _at;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _at; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            if (_at >= 1000) await go.WaitAsync(cancel);
            int n = Math.Min(Math.Min(buffer.Length, data.Length - _at), _at < 1000 ? 1000 - _at : int.MaxValue);
            data.AsMemory(_at, n).CopyTo(buffer);
            _at += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>T554 (N5 A): Hugging Face: the search (GGUF, by downloads, 20, license), a repository's .gguf files with their SHA-256, only
    /// Hugging Face's hosts; the window lists them; a download is not added to the model list.</summary>
    private static void T554HuggingFace()
    {
        Eq("https://huggingface.co/api/models?search=qwen%202b&filter=gguf&sort=downloads&direction=-1&limit=20", HuggingFace.SearchUrl(" qwen 2b ").AbsoluteUri, "search address");
        Eq("https://huggingface.co/api/models/a/b/tree/main?recursive=true", HuggingFace.TreeUrl("a/b").AbsoluteUri, "files address");
        foreach (string ok in new[] { "https://huggingface.co/x", "https://cdn-lfs.huggingface.co/x", "https://hf.co/x", "https://cas-bridge.xethub.hf.co/x" })
            True(HuggingFace.HostOk(new Uri(ok)), "Hugging Face: " + ok);
        foreach (string bad in new[] { "http://huggingface.co/x", "https://huggingface.co.evil.com/x", "https://evilhuggingface.co/x", "https://example.com/x" })
            True(!HuggingFace.HostOk(new Uri(bad)), "not Hugging Face: " + bad);
        True(HuggingFace.IsRepo("Qwen/Qwen3-2B-GGUF") && !HuggingFace.IsRepo("../etc") && !HuggingFace.IsRepo("a/b/c") && !HuggingFace.IsRepo("a/.."), "repository names");
        var models = HuggingFace.Models(JsonNode.Parse("""
            [{"id":"org/m-GGUF","downloads":1200,"likes":7,"tags":["gguf","license:apache-2.0"]},{"id":"../bad","downloads":1},{"modelId":"o/n","downloads":-5}]
            """));
        Eq(2, models.Count, "bad names left out");
        Eq(new HfModel("org/m-GGUF", 1200, 7, "apache-2.0"), models[0], "downloads, likes, license");
        Eq(0L, models[1].Downloads, "no negative counts");
        string sha = new('a', 64);
        var files = HuggingFace.Files("org/m-GGUF", JsonNode.Parse($$$"""
            [{"type":"file","path":"m-Q4_K_M.gguf","size":134,"lfs":{"oid":"{{{sha}}}","size":4000000000}},{"type":"file","path":"README.md","size":10},
             {"type":"directory","path":"sub"},{"type":"file","path":"sub/../x.gguf","size":1},{"type":"file","path":"sub/m f.gguf","size":5}]
            """));
        Eq(2, files.Count, "only .gguf files, no .. in the path");
        Eq(new HfFile("m-Q4_K_M.gguf", "m-Q4_K_M.gguf", 4000000000, sha, new Uri("https://huggingface.co/org/m-GGUF/resolve/main/m-Q4_K_M.gguf")), files[0], "size and SHA-256 from LFS");
        Eq("https://huggingface.co/org/m-GGUF/resolve/main/sub/m%20f.gguf", files[1].Url.AbsoluteUri, "the path escaped");
        Eq(null, files[1].Sha256, "no SHA-256 without LFS");

        // through the window; a redirect off Hugging Face is refused
        string chat = NewDir("s648-hf");
        var runtime = new S642Runtime(() => new ChatStart(new S643Model(), null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            var hf = new S648Handler((u, _) => u.AbsolutePath switch
            {
                "/api/models" => S648Answer(200, """[{"id":"org/m-GGUF","downloads":1200,"likes":7,"tags":["license:mit"]}]""", "application/json"),
                "/api/models/org/m-GGUF/tree/main" => S648Answer(200, $$$"""[{"type":"file","path":"m.gguf","size":3,"lfs":{"oid":"{{{sha}}}","size":3}}]""", "application/json"),
                _ => S648Answer(302, "", location: "https://example.com/elsewhere"),
            });
            hc.MakeWeb = _ => new WebAccess(hf);
            Wait(hc.AllowNetwork(true));
            Eq("chat.web.host", S648Error(() => hc.HfFiles("org/other", CancellationToken.None)),
                "off Hugging Face: refused");
            True(!hf.Seen.Any(s => s.Url.Host == "example.com"), "never asked another host");
            var home = S644Home(view);
            home.ShowModels();
            Pump(() => S621Has(view, HN.HfOpen));
            S643Click(view, HN.HfOpen);
            Pump(() => S621Has(view, HN.Explain));
            True(S621Text(view, HN.Explain).Contains("huggingface.co", StringComparison.Ordinal), "says where it connects");
            S643Click(view, HN.ExplainGo);
            // then the downloading note, before the window (agy648 #10)
            Pump(() => S621Has(view, HN.Explain) && S621Text(view, HN.Explain).Contains(vm.T("chat.net.explain.download"), StringComparison.Ordinal));
            S643Click(view, HN.ExplainGo);
            Pump(() => S621Has(view, HN.HfQuery));
            Named<TextBox>(view, HN.HfQuery).Text = "m";
            S643Click(view, HN.HfGo);
            Pump(() => S621Has(view, HN.HfModel(0)));
            True(S621Text(view, HN.HfModel(0)).Contains("mit", StringComparison.Ordinal), "the license shown");
            S643Click(view, HN.HfModel(0));
            Pump(() => S621Has(view, HN.HfFile(0)));
            True(hf.Seen.All(s => s.Url.Host == "huggingface.co"), "only huggingface.co");
            True(hc.Prefs.ModelFiles.Count == 0 && hc.Prefs.ModelFolders.Count == 0, "nothing added to the model list by itself");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T555 (N6 A): cloud models: the key only in cloud_keys.bin (DPAPI), never in the settings, network.json, a conversation or a
    /// backup; https only; the model menu's ☁; the red line; asked once per conversation; no tools and no knowledge; the request is the
    /// standard one with the key; the answer streams; 401 and 429 said; the conversation keeps the service's name and host.</summary>
    private static void T555Cloud()
    {
        Eq("chat.cloud.https", ChatNetwork.CheckCloud("http://api.example.com/v1"), "https only");
        Eq(null, ChatNetwork.CheckCloud("http://127.0.0.1:8080/v1"), "http only on this computer");
        Eq("chat.cloud.badurl", ChatNetwork.CheckCloud("ftp://x"), "a web address");
        Eq("••••7890", ChatNetwork.Tail("sk-test-1234567890"), "only the last 4");

        string chat = NewDir("s648-cloud");
        var local = new S643Model();
        var runtime = new S642Runtime(() => new ChatStart(local, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        const string key = "sk-test-FAKE-KEY-0001";
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            int code = 200;
            var cloud = new S648Handler((u, body) => code != 200 ? S648Answer(code, "{}", "application/json")
                : u.AbsolutePath.EndsWith("/models", StringComparison.Ordinal) ? S648Answer(200, "{\"data\":[]}", "application/json")
                : S648Answer(200, "data: {\"choices\":[{\"delta\":{\"content\":\"雲端\"}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"答案\"}}]}\n\ndata: [DONE]\n\n", "text/event-stream"));
            hc.MakeWeb = _ => new WebAccess(cloud);
            Wait(hc.AllowNetwork(true));
            var c = new CloudModel("t1", "測試雲", "https://api.example.com/v1", "gpt-test");
            Eq("chat.cloud.https", S647Get(hc.SaveCloud(c with { Url = "http://api.example.com/v1" }, key)), "refused over http");
            Eq(null, S647Get(hc.SaveCloud(c, key)), "saved");
            Eq(null, S647Get(hc.ProbeCloud(c, null, CancellationToken.None)), "測試連線 with the saved key");
            True(cloud.Seen[^1].Headers.Contains("Bearer " + key, StringComparison.Ordinal) && cloud.Seen[^1].Url.AbsoluteUri == "https://api.example.com/v1/models", "probe");
            Eq("••••0001", S647Get(hc.KeyTail("t1")), "the key's last 4");
            True(File.Exists(Path.Combine(chat, ChatNetwork.KeysFile)), "cloud_keys.bin");

            // the settings page lists it; the key is never shown
            var home = S644Home(view);
            Am2Settings(view, vm, home, "sampling");          // ACCOUNT_MENU segment 2 (B7 A): Leaf Chat · 取樣 on the 設定 page
            Pump(() => S621Has(view, HN.CloudItem(0)));
            home = Am2Ask(view, vm, HN.CloudItem(0));
            // the first-use note before the editor (agy648 #10)
            Pump(() => S621Has(view, HN.Explain));
            True(S621Text(view, HN.Explain).Contains(vm.T("chat.net.explain.cloud"), StringComparison.Ordinal), "explains cloud models");
            S643Click(view, HN.ExplainGo);
            Pump(() => S621Has(view, HN.CloudKey));
            True(Named<TextBox>(view, HN.CloudKey).Text?.Length is null or 0 && Named<TextBox>(view, HN.CloudKey).PasswordChar == '•', "the key box is empty and hidden");
            home.CloseOverlay();

            // the model menu's ☁; the red line
            S643Click(view, HN.ModelPill);
            Pump(() => S621Has(view, HN.ModelCloud(0)));
            S643Click(view, HN.ModelCloud(0));
            Pump(() => hc.Prefs.Model == "cloud:t1" && S621Has(view, HN.CloudBar));
            True(Named<TextBlock>(view, HN.CloudBar).Text!.Contains("api.example.com", StringComparison.Ordinal), "the red line says the host");
            True(hc.CloudNeedsConsent && !hc.Send("x"), "the view model will not send before the person agrees");

            // asked once, then sent: the standard request with the key; no tools, no knowledge (agy648 #14: both turned on)
            var tools = new S645Tools();
            hc.Tools = tools;
            hc.Prefs.Knowledge = true;
            Eq("chat.cloud.nokb", hc.KnowledgeBlocked, "📖 says why");
            int asked = cloud.Seen.Count;
            S642Say(view, "你好");
            Pump(() => S621Has(view, HN.CloudConsent));
            True(!S621Has(view, HN.Explain), "explained once only");
            True(cloud.Seen.Count == asked, "nothing sent before 同意");
            S643Click(view, HN.CloudAgree);
            Pump(() => !hc.Answering && hc.Lines.Count == 2);
            Eq("雲端答案", hc.Lines[1].Text, "the answer streamed");
            var sent = cloud.Seen[^1];
            Eq("https://api.example.com/v1/chat/completions", sent.Url.AbsoluteUri, "where");
            True(sent.Headers.Contains("Bearer " + key, StringComparison.Ordinal), "the key in the header");
            var body = JsonNode.Parse(sent.Body)!.AsObject();
            Eq("gpt-test", (string?)body["model"], "the service's model name");
            True(body["tools"] is null && body["chat_template_kwargs"] is null && body["repeat_penalty"] is null && body["thinking_budget_tokens"] is null, "standard fields only: " + sent.Body);
            True(local.Asks.Count == 0 && runtime.Starts == 0, "the local model was not used");
            True(tools.Calls.Count == 0, "no knowledge looked up, no tool");
            S642Say(view, "再一次");
            Pump(() => !hc.Answering && hc.Lines.Count == 4);
            True(!S621Has(view, HN.CloudConsent), "asked once per conversation");

            // 401, 429: said, not retried
            code = 401;
            int before = cloud.Seen.Count;
            S642Say(view, "金鑰");
            Pump(() => !hc.Answering && hc.Lines.Count == 6);
            Eq("cloud", hc.Lines[5].Problem, "a cloud problem");
            True(hc.Lines[5].Detail.Contains("chat.cloud.denied", StringComparison.Ordinal) || hc.Lines[5].Detail.Contains(vm.T("chat.cloud.denied"), StringComparison.Ordinal), "401: the key");
            Eq(before + 1, cloud.Seen.Count, "not retried");
            code = 429;
            S642Say(view, "太多");
            Pump(() => !hc.Answering && hc.Lines.Count == 8);
            True(hc.Lines[7].Detail.Contains(vm.T("chat.cloud.rate"), StringComparison.Ordinal) || hc.Lines[7].Detail.Contains("chat.cloud.rate", StringComparison.Ordinal), "429");
            code = 200;

            // agy648 #5, #12: with the network off, 重新產生 and 壓縮 take nothing away and send nothing
            Wait(hc.AllowNetwork(false));
            int had = hc.Lines.Count, seen = cloud.Seen.Count;
            True(!hc.Regenerate() && hc.Lines.Count == had, "重新產生 refused, nothing removed");
            Eq("chat.cloud.notready", S647Get(hc.Compact()), "壓縮 refused");
            Eq(seen, cloud.Seen.Count, "nothing sent");
            Wait(hc.AllowNetwork(true));

            // agy648 #2, #3: a bad key is refused; another service never gets the kept key
            Eq("chat.cloud.keybad", S647Get(hc.SaveCloud(c, "bad key")), "a key with a space");
            Eq(null, S647Get(hc.ProbeCloud(c with { Url = "https://other.example.com/v1" }, null, CancellationToken.None)), "probe of another service");
            True(cloud.Seen[^1].Url.Host == "other.example.com" && !cloud.Seen[^1].Headers.Contains(key, StringComparison.Ordinal), "not sent the kept key");

            // the conversation keeps the service (never the key); the side bar's ☁
            Pump(() => Directory.GetFiles(chat, "*.json", SearchOption.AllDirectories).Any(f => File.ReadAllText(f).Contains("\"api.example.com\"", StringComparison.Ordinal)));
            foreach (string f in Directory.GetFiles(chat, "*", SearchOption.AllDirectories))
                True(!File.ReadAllText(f, Encoding.Latin1).Contains(key, StringComparison.Ordinal) && !File.ReadAllText(f).Contains(key, StringComparison.Ordinal), "the key is in no file as it is: " + f);
            Pump(() => S621Has(view, HN.Item(0)) && S621Text(view, HN.Item(0)).Contains('☁'));
            // a backup holds no key
            string backup = Encoding.UTF8.GetString(S647Get(hc.Backup()));
            True(!backup.Contains(key, StringComparison.Ordinal) && !backup.Contains("network", StringComparison.Ordinal) && backup.Contains("api.example.com", StringComparison.Ordinal),
                "a backup: the conversation's service, no key, no network settings");

            // its address changed without a new key: the old key is dropped
            Eq(null, S647Get(hc.SaveCloud(c with { Url = "https://other.example.com/v1" }, null)), "saved with another address");
            Eq(null, ChatNetwork.Key(chat, "t1"), "the old key dropped");
            // removed: the model goes back to the local one
            Wait(hc.RemoveCloud("t1"));
            Eq(null, ChatNetwork.Key(chat, "t1"), "the key removed");
            True(!hc.Prefs.Model.StartsWith("cloud:", StringComparison.Ordinal) && !Named<TextBlock>(view, HN.CloudBar).IsVisible, "back to the local model");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T556 (N6 A): a cloud service on this computer over a real socket (127.0.0.1, the only http one): the answer streams, 停止 ends it.</summary>
    private static void T556CloudSocket()
    {
        string sse = "data: {\"choices\":[{\"delta\":{\"content\":\"本機雲端\"}}]}\n\ndata: [DONE]\n\n";
        using var server = new S648Server(1, (_, _) => Encoding.UTF8.GetBytes(
            "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nContent-Length: " + Encoding.UTF8.GetByteCount(sse) + "\r\nConnection: close\r\n\r\n" + sse));
        string chat = NewDir("s648-cloud-socket");
        var runtime = new S642Runtime(() => new ChatStart(new S643Model(), null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            Wait(hc.AllowNetwork(true));
            var c = new CloudModel("l1", "本機", $"http://127.0.0.1:{server.Port}/v1", "local-test");
            True(c.Local, "on this computer");
            Eq(null, S647Get(hc.SaveCloud(c, "sk-local-0002")), "saved");
            Wait(hc.UseCloud(c));
            hc.AgreeCloud();
            True(hc.Send("你好"), "sent");
            Pump(() => !hc.Answering && hc.Lines.Count == 2);
            Eq("本機雲端", hc.Lines[1].Text, "over a real socket");
            True(server.Done.Wait(10_000), "the server answered");
            string head = server.Heads[0];
            True(head.StartsWith("POST /v1/chat/completions ", StringComparison.Ordinal) && head.Contains("Authorization: Bearer sk-local-0002", StringComparison.Ordinal), head);

            // agy648 #14: 停止 ends an answer that is still coming
            var hang = new S648Hang(Encoding.UTF8.GetBytes("data: {\"choices\":[{\"delta\":{\"content\":\"先\"}}]}\n\n"));
            hc.MakeWeb = loopback => new WebAccess(new S648Handler((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(hang) }), loopback);
            True(hc.Send("慢慢說"), "sent");
            Pump(() => hang.Waiting);
            True(hc.Answering, "still answering");
            hc.Stop();
            Pump(() => !hc.Answering);
            True(hc.Lines.Count == 4 && hc.Lines[3].Text == "先" && hc.Lines[3].Problem is null, "stopped: what came is kept, not a problem");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T557: the texts of S6.48: Chinese and English, the same keys and blanks; the rail's 瀏覽器 is no longer 之後才做.</summary>
    private static void T557Texts()
    {
        string[] prefixes = ["chat.web.", "chat.cloud.", "chat.net.", "chat.download.", "chat.hf.", "chat.home.problem.cloud"];
        var zh = ShellText.ZhTable.Keys.Where(k => prefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal))).ToHashSet();
        var en = ShellText.EnTable.Keys.Where(k => prefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal))).ToHashSet();
        True(zh.Count >= 100 && zh.SetEquals(en), "the same keys: " + string.Join(",", zh.Except(en).Concat(en.Except(zh))));
        foreach (string k in zh)
        {
            int Blanks(string lang) => System.Text.RegularExpressions.Regex.Matches(ShellText.Get(lang, k), @"\{\d(:[^}]*)?\}").Count;
            Eq(Blanks(ShellText.Zh), Blanks(ShellText.En), "blanks of " + k);
        }
        foreach (string f in ChatNetwork.Features) True(zh.Contains("chat.net.explain." + f), "explained: " + f);
        foreach (string k in new[] { "chat.web.badurl", "chat.web.host", "chat.web.private", "chat.web.http", "chat.web.redirects", "chat.web.timeout", "chat.web.unreachable",
                     "chat.web.type", "chat.web.toobig", "chat.web.bad", "chat.web.short", "chat.cloud.denied", "chat.cloud.rate", "chat.download.done", "chat.download.cancelled" })
            True(zh.Contains(k), "said: " + k);
    }
}
