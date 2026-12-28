using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.HomeChat;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.65 (spec _handoff/S6_65_MODEL_DOWNLOAD_SPEC_zh_TW.md, H1-H4 A): the list of Leaf's models and their downloads. Never the internet
/// (fake handlers); --model-download is for the person, by hand.</summary>
internal static partial class Program
{
    private sealed record S665Seen(Uri Url, long? From, string? Token);

    /// <summary>A file server without a socket: answers a Range with 206 unless <see cref="Answer"/> says otherwise.</summary>
    private sealed class S665Server(byte[] data) : HttpMessageHandler
    {
        public List<S665Seen> Seen { get; } = [];
        /// <summary>Null: the file.</summary>
        public Func<HttpRequestMessage, int, HttpResponseMessage?>? Answer;
        public Func<byte[], Stream>? Body;
        private int _n;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            long? from = request.Headers.Range?.Ranges.Single().From;
            int n;
            lock (Seen)
            {
                Seen.Add(new S665Seen(request.RequestUri!, from, request.Headers.Authorization?.ToString()));
                n = _n++;
            }
            var r = Answer?.Invoke(request, n) ?? Part(from ?? 0, from is null ? 200 : 206);
            r.RequestMessage = request;
            return Task.FromResult(r);
        }

        public HttpResponseMessage Part(long from, int code)
        {
            byte[] rest = data[(int)from..];
            var r = new HttpResponseMessage((HttpStatusCode)code) { Content = Body is { } b ? new StreamContent(b(rest)) : new ByteArrayContent(rest) };
            r.Content.Headers.ContentLength = rest.Length;
            if (code == 206) r.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, from + rest.Length - 1, data.Length);
            return r;
        }

        protected override void Dispose(bool disposing) { }
    }

    /// <summary>Gives <paramref name="first"/> bytes, then waits for <paramref name="go"/>; with <paramref name="step"/> that many every so often.</summary>
    private sealed class S665Slow(byte[] data, int first, Task go, TimeSpan step = default) : Stream
    {
        private int _at;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _at; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            if (step > TimeSpan.Zero) await Task.Delay(step, cancel);
            else if (_at >= first) await go.WaitAsync(cancel);
            int n = Math.Min(Math.Min(buffer.Length, data.Length - _at), step > TimeSpan.Zero ? first : _at < first ? first - _at : int.MaxValue);
            data.AsMemory(_at, n).CopyTo(buffer);
            _at += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static byte[] S665Data(int length)
    {
        byte[] data = new byte[length];
        new Random(665).NextBytes(data);
        "GGUF"u8.CopyTo(data);
        return data;
    }

    private static CatalogModel S665Model(byte[] data, string file = "Leaf-Test.Q8_0.gguf", string? sha = null) =>
        new("leaf-test", "Leaf Test", "1", "Q8_0", file, new Uri("https://huggingface.co/a/b/resolve/main/" + file), data.Length,
            sha ?? Convert.ToHexStringLower(SHA256.HashData(data)), 8, ["chat"], false, "", "", true);

    /// <summary>Where the unfinished file of <paramref name="path"/> is, for a model with these bytes.</summary>
    private static string S665Part(string path, byte[] data) => path + "." + Convert.ToHexStringLower(SHA256.HashData(data))[..8] + ".part";

    private static bool S665NoPart(string path) => Directory.GetFiles(Path.GetDirectoryName(path)!, "*.part").Length == 0;

    private static ChatDownloads S665Downloads(HttpMessageHandler server) => new(() => new WebAccess(server)) { FreeOf = _ => 100L << 30 };

    private static ChatDownload S665Run(ChatDownloads downloads, CatalogModel m, string models, bool check = false, bool replace = false)
    {
        Eq(null, downloads.StartModel(m, models, check, replace), "started");
        Pump(() => downloads.Running == 0);
        return downloads.All.First(d => d.Model is not null);
    }

    /// <summary>T640: the list in the program (the three models, their sizes and SHA-256); a list from elsewhere can only add models on
    /// huggingface.co and never change the program's own.</summary>
    private static void T640Catalog()
    {
        var own = ModelCatalog.BuiltIn;
        Eq(3, own.Models.Count, "three models");
        var q8 = own.Models[0];
        True(q8 is { Filename: "Leaf-S1-2B.Q8_0.gguf", SizeBytes: 4947408960, Sha256: "f8c62ae003754dd0208f31b351a1526429e441b10d475aeb527eb4c7daeaa5aa", IsRecommended: true }
            && q8.Capabilities.Contains("tool_calling") && q8.DownloadUrl!.AbsoluteUri == "https://huggingface.co/YuYu2247/Leaf-S1-2B/resolve/main/Leaf-S1-2B.Q8_0.gguf", "Q8_0");
        var q4 = own.Models[1];
        True(q4 is { Filename: "Leaf-S1-2B.Q4_K_M.gguf", SizeBytes: 3416114240, Sha256: "75975c44178d76421bb268b9c236eb635b9997b084347696698005db7013aaad", IsRecommended: false }
            && !q4.Capabilities.Contains("tool_calling") && q4.DownloadUrl!.AbsoluteUri == "https://huggingface.co/YuYu2247/Leaf-S1-2B/resolve/main/Leaf-S1-2B.Q4_K_M.gguf", "Q4_K_M");
        var v8 = own.Models[2];
        True(v8 is { Filename: "Leaf-M1-V8.0-2B.Q8_0.gguf", SizeBytes: 4947408960, Sha256: "36eb76f09cd8757f19d307f5840bb71de623fc5b09e963fde16fb3870040c992", DownloadUrl: null },
            "V8.0 stays, without a download");
        True(ChatRuntimePins.Default.ModelFile == q8.Filename && ChatRuntimePins.Registered.Select(p => p.ModelSha256).SequenceEqual(own.Models.Select(m => m.Sha256)), "what may run is this list");
        True(own.Models.All(m => ShellText.English.ContainsKey("chat.official.note." + m.Id)), "each has its note");

        string sha = new('a', 64);
        JsonObject Entry(string id, Action<JsonObject>? change = null)
        {
            var o = new JsonObject
            {
                ["id"] = id, ["displayName"] = "Leaf " + id, ["filename"] = id + ".gguf", ["downloadUrl"] = "https://huggingface.co/x/y/resolve/main/" + id + ".gguf",
                ["sizeBytes"] = 1000, ["sha256"] = sha, ["recommendedRamGb"] = 8, ["isRecommended"] = true, ["notes"] = "a\u202Eb\nc",
            };
            change?.Invoke(o);
            return o;
        }
        // through text, as a list from elsewhere is
        static JsonNode List(params JsonNode?[] all) => JsonNode.Parse(new JsonObject { ["schema"] = 1, ["updated"] = "2027-01-01", ["models"] = new JsonArray(all) }.ToJsonString())!;
        var good = ModelCatalog.Parse(List(Entry("leaf-s1-4b")), builtIn: false)!;
        True(good is { Skipped: 0, Updated: "2027-01-01", Models: [{ BuiltIn: false, IsRecommended: false, Notes: "abc" }] }, "a new model: not recommended by itself, no direction characters");
        var bad = new (string What, Action<JsonObject> Change)[]
        {
            ("another site", o => o["downloadUrl"] = "https://example.com/a.gguf"), ("a lookalike", o => o["downloadUrl"] = "https://huggingface.co.evil.com/a.gguf"),
            ("http", o => o["downloadUrl"] = "http://huggingface.co/a.gguf"), ("a port", o => o["downloadUrl"] = "https://huggingface.co:8443/a.gguf"),
            ("a query", o => o["downloadUrl"] = "https://huggingface.co/a.gguf?x=1"), ("a user", o => o["downloadUrl"] = "https://u:p@huggingface.co/a.gguf"),
            ("no address", o => o["downloadUrl"] = null), ("a folder", o => o["filename"] = "..\\a.gguf"), ("a folder /", o => o["filename"] = "x/a.gguf"),
            ("dots", o => o["filename"] = "a..gguf"), ("a device", o => o["filename"] = "CON.gguf"), ("not gguf", o => o["filename"] = "a.exe"),
            ("a line", o => o["filename"] = "a.gguf\n"), ("no SHA-256", o => o.Remove("sha256")), ("a short SHA-256", o => o["sha256"] = "ab"),
            ("too big", o => o["sizeBytes"] = ModelCatalog.MaxSize + 1), ("no size", o => o["sizeBytes"] = 0), ("size as text", o => o["sizeBytes"] = "1000"),
            ("no name", o => o["displayName"] = "\u200F "), ("an id", o => o["id"] = "Bad Id"),
        };
        foreach (var (what, change) in bad) True(ModelCatalog.Parse(List(Entry("x", change)), builtIn: false) is { Models.Count: 0, Skipped: 1 }, "left out: " + what);
        var mixed = ModelCatalog.Parse(List(Entry("a"), null, "text", Entry("a"), Entry("b", o => o["filename"] = "a.GGUF"), Entry("c")), builtIn: false)!;
        True(mixed.Models.Select(m => m.Id).SequenceEqual(["a", "c"]) && mixed.Skipped == 4, "the good ones stay: " + mixed.Skipped);
        var taken = ModelCatalog.Parse(List(Entry(q8.Id), Entry("new", o => o["filename"] = q4.Filename.ToUpperInvariant())), builtIn: false)!;
        True(taken.Models.Count == 0 && ModelCatalog.All(taken).SequenceEqual(own.Models), "the program's own are not changed by a list");
        foreach (var no in new JsonNode?[] { null, new JsonArray(), new JsonObject { ["schema"] = 2, ["models"] = new JsonArray() }, new JsonObject { ["schema"] = 1 },
                     List([.. Enumerable.Range(0, 51).Select(i => Entry("m" + i))]) })
            True(ModelCatalog.Parse(no, builtIn: false) is null, "not a list");

        // 更新清單: read only from its one address, kept, and checked again when read back
        string chat = NewDir("s665-list");
        var web = new S648Handler((_, _) => S648Answer(200, List(Entry("leaf-s1-4b")).ToJsonString(), "text/plain"));
        var list = ModelCatalog.Refresh(new WebAccess(web), chat, CancellationToken.None).GetAwaiter().GetResult();
        True(list.Models.Count == 1 && web.Seen.Single().Url == ModelCatalog.RemoteUrl && ModelCatalog.Kept(chat)!.Models.Count == 1, "read and kept");
        string Refresh(Func<HttpResponseMessage> answer) => S648Error(() => ModelCatalog.Refresh(new WebAccess(new S648Handler((_, _) => answer())), chat, CancellationToken.None));
        foreach (int code in new[] { 401, 403, 404 }) Eq("chat.official.nolist", Refresh(() => S648Answer(code, "")), "none yet: " + code);
        Eq("chat.official.badlist", Refresh(() => S648Answer(200, "[]")), "not a list");
        Eq("chat.web.toobig", Refresh(() => S648Answer(200, "\"" + new string('x', ModelCatalog.MaxBytes) + "\"")), "64 KB");
        Eq("chat.web.host", Refresh(() => S648Answer(302, "", location: "https://example.com/m.json")), "not elsewhere");
        Eq(1, ModelCatalog.Kept(chat)!.Models.Count, "the one before stays");
        File.WriteAllText(Path.Combine(chat, "models.json"), List(Entry("x", o => o["downloadUrl"] = "https://example.com/a.gguf")).ToJsonString());
        True(ModelCatalog.Kept(chat) is { Models.Count: 0, Skipped: 1 }, "a kept list is checked again");
    }

    /// <summary>T641: goes on from where it stopped (206), from the start (200, 416, another part), and reads only when it is all there.</summary>
    private static void T641Resume()
    {
        byte[] data = S665Data(400_000);
        var m = S665Model(data);
        (string Models, string Path) Place(int have)
        {
            string models = NewDir("s665-models");
            string path = ChatDownloads.ModelPath(m, models);
            if (have > 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(S665Part(path, data), have <= data.Length ? data[..have] : [.. data, .. new byte[have - data.Length]]);
            }
            return (models, path);
        }
        void Whole(string path, ChatDownload d, string what)
        {
            Eq("done", d.State, what + ": " + d.Problem);
            True(File.ReadAllBytes(path).SequenceEqual(data) && S665NoPart(path), what + ": every byte, no .part");
        }

        var server = new S665Server(data);
        var (models, path) = Place(0);
        Whole(path, S665Run(S665Downloads(server), m, models), "from the start (the folder is made)");
        True(server.Seen.Single().From is null, "no Range");
        True(File.ReadAllText(path + ":Zone.Identifier").Contains("ZoneId=3", StringComparison.Ordinal), "marked from the internet");

        server = new S665Server(data);
        (models, path) = Place(150_000);
        Whole(path, S665Run(S665Downloads(server), m, models), "206");
        True(server.Seen.Single().From == 150_000, "only the rest was asked for");

        // the server does not go on: 200 from the start
        server = new S665Server(data);
        server.Answer = (_, _) => server.Part(0, 200);
        (models, path) = Place(150_000);
        Whole(path, S665Run(S665Downloads(server), m, models), "200");

        // a 206 of another part is not put in: from the start
        server = new S665Server(data);
        server.Answer = (_, n) => n == 0 ? server.Part(100_000, 206) : null;
        (models, path) = Place(150_000);
        Whole(path, S665Run(S665Downloads(server), m, models), "another part");
        True(server.Seen.Count == 2 && server.Seen[1].From is null, "asked again from the start");

        // codex665 #15: a 206 without the whole size, or with another end, is not put in either
        foreach (var (to, all) in new[] { (data.Length - 1, (long?)null), (data.Length - 2, data.Length), (data.Length - 1, data.Length + 1) })
        {
            server = new S665Server(data);
            server.Answer = (_, n) =>
            {
                if (n > 0) return null;
                var odd = server.Part(150_000, 206);
                odd.Content.Headers.ContentRange = all is { } size ? new ContentRangeHeaderValue(150_000, to, size) : new ContentRangeHeaderValue(150_000, to);
                return odd;
            };
            (models, path) = Place(150_000);
            Whole(path, S665Run(S665Downloads(server), m, models), "an odd range");
            True(server.Seen.Count == 2 && server.Seen[1].From is null, "asked again from the start");
        }

        // 416: once more; a second answer that does not fit ends it
        server = new S665Server(data);
        server.Answer = (_, n) => n == 0 ? S648Answer(416, "") : null;
        (models, path) = Place(150_000);
        Whole(path, S665Run(S665Downloads(server), m, models), "416");
        Eq(2, server.Seen.Count, "once more");
        server = new S665Server(data);
        server.Answer = (_, _) => S648Answer(416, "");
        (models, path) = Place(150_000);
        var d = S665Run(S665Downloads(server), m, models);
        True(d is { State: "failed", Problem: "chat.web.http" } && server.Seen.Count == 2 && !File.Exists(path), "416 again: " + d.Problem);

        // all there already: only read; too long: from the start
        server = new S665Server(data);
        (models, path) = Place(data.Length);
        Whole(path, S665Run(S665Downloads(server), m, models), "all there");
        Eq(0, server.Seen.Count, "no connection");
        (models, path) = Place(data.Length + 10);
        Whole(path, S665Run(S665Downloads(server), m, models), "too long");
        True(server.Seen.Single().From is null, "from the start");

        // the right file is there: nothing is downloaded
        server = new S665Server(data);
        Whole(path, S665Run(S665Downloads(server), m, models), "there already");
        Eq(0, server.Seen.Count, "no connection");
    }

    /// <summary>T642: a wrong size or SHA-256 never becomes a model: no .gguf, no .part; a file of that name is not replaced without asking.</summary>
    private static void T642Wrong()
    {
        byte[] data = S665Data(200_000);
        string models = NewDir("s665-wrong");
        var m = S665Model(data, sha: new string('0', 64));
        string path = ChatDownloads.ModelPath(m, models);
        var server = new S665Server(data);
        var d = S665Run(S665Downloads(server), m, models);
        True(d is { State: "failed", Problem: "chat.official.hash" } && !File.Exists(path) && S665NoPart(path), "another SHA-256: " + d.Problem);
        // a bad beginning from before
        File.WriteAllBytes(S665Part(path, data), new byte[50_000]);
        d = S665Run(S665Downloads(server), S665Model(data), models);
        True(d is { State: "failed", Problem: "chat.official.hash" } && !File.Exists(path) && S665NoPart(path), "a bad beginning");
        Eq("done", S665Run(S665Downloads(server), S665Model(data), models).State, "and then again from the start");
        File.Delete(path);
        // another size
        server = new S665Server(data[..^1]);
        d = S665Run(S665Downloads(server), S665Model(data), models);
        True(d is { State: "failed", Problem: "chat.official.hash" } && !File.Exists(path) && S665NoPart(path), "another size: " + d.Problem);
        // more than it said
        var longer = new S665Server([.. data, 1]);
        longer.Answer = (_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new S665Slow([.. data, 1], 0, Task.CompletedTask)) };
        d = S665Run(S665Downloads(longer), S665Model(data), models);
        True(d is { State: "failed", Problem: "chat.official.hash" } && S665NoPart(path), "longer: " + d.Problem);

        // the person's own file of that name: stays until they say so
        server = new S665Server(data);
        byte[] same = [.. data];
        Array.Reverse(same);
        foreach (byte[] mine in new[] { Encoding.UTF8.GetBytes("my own"), same })
        {
            File.WriteAllBytes(path, mine);
            d = S665Run(S665Downloads(server), S665Model(data), models);
            True(d is { State: "failed", Problem: "chat.official.other" } && File.ReadAllBytes(path).SequenceEqual(mine), "not replaced");
        }
        Eq(0, server.Seen.Count, "nothing was downloaded");
        d = S665Run(S665Downloads(server), S665Model(data), models, check: true);
        Eq("chat.official.other", d.Problem, "檢查檔案 says so");
        // a wrong download leaves the file that was there
        byte[] wrong = [.. data];
        wrong[^1] ^= 1;
        d = S665Run(S665Downloads(new S665Server(wrong)), S665Model(data), models, replace: true);
        True(d.Problem == "chat.official.hash" && File.ReadAllBytes(path).SequenceEqual(same), "a failed replacement changes nothing");
        // codex665 #2: another file came after the person agreed: it stays
        var gate = new TaskCompletionSource();
        var held = S665Downloads(new S665Server(data) { Body = rest => new S665Slow(rest, 1000, gate.Task) });
        Eq(null, held.StartModel(S665Model(data), models, replace: true), "started");
        Pump(() => held.All[0].Done == 1000);
        File.WriteAllText(path, "a newer file");
        gate.SetResult();
        Pump(() => held.Running == 0);
        True(held.All[0].Problem == "chat.official.other" && File.ReadAllText(path) == "a newer file", "not the one agreed to: " + held.All[0].Problem);
        File.WriteAllBytes(path, same);
        True(held.ClearPart(S665Model(data), models), "cleared");
        // in use: not replaced, the download stays
        server = new S665Server(data);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            d = S665Run(S665Downloads(server), S665Model(data), models, replace: true);
        True(d.Problem == "chat.official.inuse" && File.ReadAllBytes(path).SequenceEqual(same) && new FileInfo(S665Part(path, data)).Length == data.Length, "in use: " + d.Problem);
        int asked = server.Seen.Count;
        Eq("done", S665Run(S665Downloads(server), S665Model(data), models, replace: true).State, "replaced when agreed");
        True(File.ReadAllBytes(path).SequenceEqual(data) && server.Seen.Count == asked, "from what was kept");
        Eq("done", S665Run(S665Downloads(server), S665Model(data), models, check: true).State, "檢查檔案: right");
    }

    /// <summary>T643: the disk: what is still to come and 1 GB more; looked at before connecting.</summary>
    private static void T643Disk()
    {
        byte[] data = S665Data(300_000);
        string models = NewDir("s665-disk");
        var m = S665Model(data);
        string path = ChatDownloads.ModelPath(m, models);
        var server = new S665Server(data);
        var downloads = S665Downloads(server);
        downloads.FreeOf = _ => ChatDownloads.ModelSpare + data.Length - 1;
        var d = S665Run(downloads, m, models);
        True(d is { State: "failed", Problem: "chat.official.disk", Detail: "0.1" } && server.Seen.Count == 0 && !File.Exists(path) && S665NoPart(path), "one byte too few: " + d.Detail);
        downloads.FreeOf = _ => 0;
        d = S665Run(downloads, m with { SizeBytes = 4_947_408_960 }, models);
        Eq("6.1", d.Detail, "4.95 GB and 1 GiB");
        // going on: only the rest counts
        File.WriteAllBytes(S665Part(path, data), data[..200_000]);
        downloads.FreeOf = _ => ChatDownloads.ModelSpare + 100_000;
        Eq("done", S665Run(downloads, m, models).State, "only what is still to come");
        File.Delete(path);
        // the server starts over: the whole file counts again
        File.WriteAllBytes(S665Part(path, data), data[..200_000]);
        server.Answer = (_, _) => server.Part(0, 200);
        downloads.FreeOf = _ => ChatDownloads.ModelSpare + 299_999;
        Eq("chat.official.disk", S665Run(downloads, m, models).Problem, "200: looked at again");
        // codex665 #14: filled on the way: the rest and 1 GB still have to fit
        byte[] big = S665Data(40_000_000);
        var bm = S665Model(big, "Leaf-Big.Q8_0.gguf");
        downloads = S665Downloads(new S665Server(big));
        downloads.FreeOf = _ => downloads.All[0].Done > 0 ? ChatDownloads.ModelSpare : 100L << 30;
        d = S665Run(downloads, bm, models);
        True(d is { Problem: "chat.official.disk", Done: > 0 and < 40_000_000 } && new FileInfo(ChatDownloads.PartPath(bm, models)).Length == d.Done, "stopped, kept: " + d.Problem + " " + d.Done);
    }

    /// <summary>T644: 暫停, the network switch and closing keep the .part; one download at a time for a model; a silent connection stops, a slow one
    /// does not; 清除未完成的檔案.</summary>
    private static void T644Pause()
    {
        byte[] data = S665Data(300_000);
        string models = NewDir("s665-pause");
        var m = S665Model(data);
        string path = ChatDownloads.ModelPath(m, models);
        var gate = new TaskCompletionSource();
        var server = new S665Server(data) { Body = rest => new S665Slow(rest, 100_000, gate.Task) };
        var downloads = S665Downloads(server);
        Eq(null, downloads.StartModel(m, models), "started");
        Pump(() => downloads.All[0].Done == 100_000);
        for (int i = 0; i < 5; i++) Eq("chat.download.same", downloads.StartModel(m, models), "a second press starts nothing");
        Eq("chat.download.same", downloads.Start(m.DownloadUrl!, path), "nor the ordinary downloader");
        True(!downloads.ClearPart(m, models) && File.Exists(S665Part(path, data)), "not cleared while it is written");
        // another Leaf Studio: the file is held
        var second = S665Run(S665Downloads(new S665Server(data)), m, models);
        True(second.Problem == "chat.download.same" && File.Exists(S665Part(path, data)), "another window: " + second.Problem);
        // codex665 #3: nor can another window clear it, or anybody move it away
        True(!S665Downloads(new S665Server(data)).ClearPart(m, models) && File.Exists(S665Part(path, data)), "another window does not clear it");
        bool moved = true;
        try { File.Move(S665Part(path, data), path + ".moved"); } catch (IOException) { moved = false; }
        True(!moved, "not moved away");
        downloads.Cancel(downloads.All[0].Id);
        Pump(() => downloads.Running == 0);
        True(downloads.All[0].State == "paused" && !File.Exists(path) && File.ReadAllBytes(S665Part(path, data)).SequenceEqual(data[..100_000]), "暫停: the .part stays");
        Eq(1, server.Seen.Count, "one connection in all");
        gate.SetResult();
        Eq("done", S665Run(downloads, m, models).State, "繼續");
        True(server.Seen[^1].From == 100_000 && File.ReadAllBytes(path).SequenceEqual(data) && downloads.All.Count == 1, "from there; one line in the list");
        File.Delete(path);

        // silent: stopped, kept; slow but alive: goes on
        server = new S665Server(data) { Body = rest => new S665Slow(rest, 50_000, new TaskCompletionSource().Task) };
        downloads = S665Downloads(server);
        downloads.ModelIdle = TimeSpan.FromMilliseconds(600);
        var d = S665Run(downloads, m, models);
        True(d is { State: "failed", Problem: "chat.official.offline" } && new FileInfo(S665Part(path, data)).Length == 50_000, "silent: " + d.Problem);
        True(downloads.ClearPart(m, models) && S665NoPart(path) && downloads.All.Count == 0, "清除未完成的檔案");
        server.Body = rest => new S665Slow(rest, 30_000, Task.CompletedTask, TimeSpan.FromMilliseconds(120));
        Eq("done", S665Run(downloads, m, models).State, "slow: longer than the limit in all, never silent that long");
        File.Delete(path);

        // codex665 #4: the ordinary downloader to the same place leaves the unfinished model alone
        File.WriteAllBytes(S665Part(path, data), data[..1000]);
        downloads = new ChatDownloads(() => new WebAccess(new S648Handler((_, _) => S648Answer(500, ""))));
        Eq(null, downloads.Start(m.DownloadUrl!, path), "started");
        Pump(() => downloads.Running == 0);
        True(downloads.All[0].State == "failed" && new FileInfo(S665Part(path, data)).Length == 1000, "still there");
        // codex665 #5: a .part that is another name of somebody's file is not written to
        File.Delete(S665Part(path, data));
        string mine = Path.Combine(models, "mine.txt");
        File.WriteAllText(mine, "my own words");
        True(CreateHardLink(S665Part(path, data), mine, 0), "a hard link");
        d = S665Run(S665Downloads(new S665Server(data)), m, models);
        True(d.Problem == "chat.official.write" && File.ReadAllText(mine) == "my own words", "a hard link: " + d.Problem);
        File.Delete(S665Part(path, data));

        // the connection ends early: kept
        server = new S665Server(data) { Body = rest => new MemoryStream(rest[..80_000]) };
        d = S665Run(S665Downloads(server), m, models);
        True(d.Problem == "chat.official.offline" && new FileInfo(S665Part(path, data)).Length == 80_000, "cut off: " + d.Problem);

        // the page's own: the switch off, and closing
        foreach (bool close in new[] { false, true })
        {
            var hc = new HomeChatViewModel(() => null, null, NewDir("s665-vm")) { ModelsFolder = NewDir("s665-vm-models") };
            var held = new S665Server(data) { Body = rest => new S665Slow(rest, 70_000, new TaskCompletionSource().Task) };
            hc.MakeDownloadWeb = () => new WebAccess(held);
            Eq("chat.web.off", hc.GetModel(m).Result, "the network is off at first");
            hc.Network.Allowed = true;
            Eq(null, hc.GetModel(m).Result, "started");
            Pump(() => hc.Downloads.All[0].Done == 70_000);
            if (close) hc.Dispose(); else Wait(hc.AllowNetwork(false));
            Pump(() => hc.Downloads.Running == 0);
            True(hc.Downloads.All[0].State == "paused" && new FileInfo(ChatDownloads.PartPath(m, hc.ModelsFolder)).Length == 70_000, close ? "closing" : "the switch");
            if (!close) hc.Dispose();
        }

        // codex665 #16: all there: read without the network; #9: off while a wrong file is read: no connection
        var off = new HomeChatViewModel(() => null, null, NewDir("s665-off")) { ModelsFolder = NewDir("s665-off-models") };
        server = new S665Server(data);
        off.MakeDownloadWeb = () => new WebAccess(server);
        string whole = ChatDownloads.ModelPath(m, off.ModelsFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(whole)!);
        File.WriteAllBytes(S665Part(whole, data), data);
        Eq(null, off.GetModel(m).Result, "only read");
        Pump(() => off.Downloads.Running == 0);
        True(File.ReadAllBytes(whole).SequenceEqual(data), "checked and named without the network");
        File.WriteAllBytes(whole, [.. data.Reverse()]);
        off.Downloads.Changed += () => { if (off.Downloads.All[0].State == "verifying") off.Network.Allowed = false; };
        off.Network.Allowed = true;
        Eq(null, off.GetModel(m, replace: true).Result, "started");
        Pump(() => off.Downloads.Running == 0);
        True(off.Downloads.All[0].Problem == "chat.web.off" && server.Seen.Count == 0, "no connection: " + off.Downloads.All[0].Problem);

        // codex665 #10, #17: 更新清單 stops with the switch; pressed twice: the last one counts
        off.Network.Allowed = true;
        var first = new TaskCompletionSource();
        int asked = 0;
        string ListOf(string date) => new JsonObject { ["schema"] = 1, ["updated"] = date, ["models"] = new JsonArray() }.ToJsonString();
        off.MakeWeb = _ => new WebAccess(new S648Handler((_, _) =>
        {
            if (Interlocked.Increment(ref asked) > 1) return S648Answer(200, ListOf("new"));
            first.Task.Wait(10_000);
            return S648Answer(200, ListOf("old"));
        }));
        var slow = off.RefreshModels();
        Pump(() => Volatile.Read(ref asked) == 1);
        var quick = off.RefreshModels();
        Pump(() => quick.IsCompleted);
        first.SetResult();
        Pump(() => slow.IsCompleted);
        True(slow.IsCanceled && off.MoreModels?.Updated == "new", "the last one counts");
        Interlocked.Exchange(ref asked, 0);
        first = new TaskCompletionSource();
        slow = off.RefreshModels();
        Pump(() => Volatile.Read(ref asked) == 1);
        Wait(off.AllowNetwork(false));
        first.SetResult();
        Pump(() => slow.IsCompleted);
        True(slow.IsCanceled && off.MoreModels?.Updated == "new", "stopped with the switch");
        off.Dispose();
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string path, string existing, nint security);

    /// <summary>T645: redirects only within Hugging Face and never to a private address; what an error is called; the token: only in a Debug build,
    /// only to huggingface.co, never after a redirect; a Release build does not hold its name.</summary>
    private static void T645RedirectsAndToken()
    {
        byte[] data = S665Data(100_000);
        string models = NewDir("s665-web");
        var m = S665Model(data);
        string path = ChatDownloads.ModelPath(m, models);
        const string name = "LEAF_DEV_HF_TOKEN", fake = "hf_FAKEfake0123456789";
        string? was = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, fake);
        try
        {
            foreach (string cdn in new[] { "https://cas-bridge.xethub.hf.co/x?sig=1", "https://huggingface.co/other" })
            {
                var server = new S665Server(data);
                server.Answer = (_, n) => n == 0 ? S648Answer(302, "", location: cdn) : null;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(S665Part(path, data), data[..40_000]);
                Eq("done", S665Run(S665Downloads(server), m, models).State, "through " + cdn);
                File.Delete(path);
                True(server.Seen.Count == 2 && server.Seen[1].From == 40_000, "the Range goes along");
#if DEBUG
                Eq("Bearer " + fake, server.Seen[0].Token, "Debug: to huggingface.co");
#else
                Eq(null, server.Seen[0].Token, "Release: no token");
#endif
                Eq(null, server.Seen[1].Token, "never after a redirect");
            }
#if DEBUG
            foreach (string odd in new[] { "abc", "hf_a b", "hf_\r\nX: y", "hf_" })
            {
                Environment.SetEnvironmentVariable(name, odd);
                var server = new S665Server(data);
                Eq("done", S665Run(S665Downloads(server), m, models).State, "an odd token is not used");
                File.Delete(path);
                Eq(null, server.Seen[0].Token, "not sent");
            }
            Environment.SetEnvironmentVariable(name, fake);
#endif
            // never by the other features
            var plain = new S648Handler((_, _) => S648Answer(200, "[]", "application/json"));
            _ = HuggingFace.Search(new WebAccess(plain), "x", CancellationToken.None).Result;
            True(!plain.Seen[0].Headers.Contains("Authorization", StringComparison.OrdinalIgnoreCase), "not in the search");
            foreach (string bad in new[] { "https://example.com/x", "http://huggingface.co/x", "https://127.0.0.1/x", "https://huggingface.co.evil.com/x" })
            {
                var server = new S665Server(data);
                server.Answer = (_, n) => n == 0 ? S648Answer(302, "", location: bad) : null;
                var d = S665Run(S665Downloads(server), m, models);
                True(d is { State: "failed", Problem: "chat.web.host" } && server.Seen.Count == 1, "not to " + bad + ": " + d.Problem);
            }
            foreach (var (code, key) in new[] { (401, "chat.official.private"), (403, "chat.official.private"), (404, "chat.official.private"), (500, "chat.web.http") })
            {
                var server = new S665Server(data) { Answer = (_, _) => S648Answer(code, "") };
                var d = S665Run(S665Downloads(server), m, models);
                True(d.Problem == key && S665NoPart(path) && !(d.Problem + d.Detail).Contains(fake, StringComparison.Ordinal), code + ": " + d.Problem);
            }
            var offline = new S665Server(data) { Answer = (_, _) => throw new HttpRequestException("no such host") };
            Eq("chat.official.offline", S665Run(S665Downloads(offline), m, models).Problem, "no network");
        }
        finally { Environment.SetEnvironmentVariable(name, was); }
        byte[] built = File.ReadAllBytes(typeof(WebAccess).Assembly.Location);
        bool has = built.AsSpan().IndexOf(Encoding.Unicode.GetBytes(name)) >= 0 || built.AsSpan().IndexOf(Encoding.UTF8.GetBytes(name)) >= 0;
#if DEBUG
        True(has, "a Debug build has the name (so the search in a Release build means something)");
#else
        True(!has, "a Release build does not hold the token's name");
        True(built.AsSpan().IndexOf(Encoding.Unicode.GetBytes(WebAccess.UserAgent)) >= 0, "the search finds what is there");
#endif
    }

    /// <summary>T646: which model a person starts with; the models already checked are remembered one by one (also from a file of before).</summary>
    private static void T646DefaultModel()
    {
        string none = NewDir("s665-none");
        Eq(ChatRuntimePins.Default.ModelFile, new ChatPrefs().WithModelsIn(none).Model, "no model at all: the recommended one");
        string chat = NewDir("s665-prefs");
        const string v80 = "Leaf-M1-V8.0-2B.Q8_0.gguf";
        var before = new ChatPrefs { Model = v80 };
        True(before.Save(chat), "saved");
        var chosen = ChatPrefs.Load(chat);
        True(chosen.ModelChosen && chosen.WithModelsIn(none).Model == v80, "a choice stays");
        // only the file of before is there (files that claim their size without taking the disk)
        string old = NewDir("s665-old");
        Directory.CreateDirectory(Path.Combine(old, "chat"));
        S665Sparse(Path.Combine(old, "chat", v80), 4_947_408_960);
        Eq(v80, new ChatPrefs().WithModelsIn(old).Model, "only V8.0 is there: V8.0");
        Eq(v80, new HomeChatViewModel(() => null, null, NewDir("s665-vm2")) { ModelsFolder = old }.Prefs.Model, "the page too");
        S665Sparse(Path.Combine(old, "chat", ChatRuntimePins.Default.ModelFile), 4_947_408_960);
        Eq(v80, new ChatPrefs().WithModelsIn(old).Model, "codex665 #12: a download does not change it while the program runs");
        string both = NewDir("s665-both");
        Directory.CreateDirectory(Path.Combine(both, "chat"));
        foreach (var pin in ChatRuntimePins.Registered) S665Sparse(Path.Combine(both, "chat", pin.ModelFile), pin.ModelSize);
        Eq(ChatRuntimePins.Default.ModelFile, new ChatPrefs().WithModelsIn(both).Model, "all: the recommended one");
        string small = NewDir("s665-small");
        Directory.CreateDirectory(Path.Combine(small, "chat"));
        S665Sparse(Path.Combine(small, "chat", "Leaf-S1-2B.Q4_K_M.gguf"), 3_416_114_240);
        Eq(ChatRuntimePins.Default.ModelFile, new ChatPrefs().WithModelsIn(small).Model, "Q4_K_M is never chosen by itself");

        // codex665 #11: a new installation: models\runtime and no models\chat: there is no model (not "the runtime is wrong")
        string fresh = NewDir("s665-fresh");
        Directory.CreateDirectory(Path.Combine(fresh, "runtime"));
        File.WriteAllText(Path.Combine(fresh, "runtime", "RUNTIME.json"), "{}");
        File.WriteAllText(Path.Combine(fresh, "runtime", "llama-server.exe"), "");
        using (var runtime = new LlamaRuntime(fresh, NewDir("s665-fresh-data"), null, () => new ChatRuntimeOptions(ChatRuntimePins.Default.ModelFile)))
            Eq("model", runtime.Start(CancellationToken.None).Result.Problem, "no model yet");
        // codex665 #20
        True(ChatNetwork.Features.Contains("model"), "the first-use note is remembered");

        string cache = NewDir("s665-checks");
        string a = Path.Combine(cache, "a.gguf"), b = Path.Combine(cache, "b.gguf");
        File.WriteAllText(a, "GGUF a");
        File.WriteAllText(b, "GGUF bb");
        string sa = new('a', 64), sb = new('b', 64);
        File.WriteAllText(Path.Combine(cache, "model-check.json"), $$"""{"sha256":"{{sa}}","size":6,"written":{{new FileInfo(a).LastWriteTimeUtc.Ticks}}}""");
        True(ModelChecks.Has(cache, sa, new FileInfo(a)) && !ModelChecks.Has(cache, sb, new FileInfo(a)), "a file of before S6.65 is read");
        ModelChecks.Keep(cache, sb, new FileInfo(b));
        True(ModelChecks.Has(cache, sa, new FileInfo(a)) && ModelChecks.Has(cache, sb, new FileInfo(b)), "both are remembered");
        string copy = Path.Combine(NewDir("s665-elsewhere"), "b.gguf");
        File.WriteAllText(copy, "GGUF cc");
        File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(b));
        True(!ModelChecks.Has(cache, sb, new FileInfo(copy)), "codex665 #6: the same size and time in another place is another file");
        File.AppendAllText(b, "changed");
        True(!ModelChecks.Has(cache, sb, new FileInfo(b)), "a changed file is read again");
        File.WriteAllText(Path.Combine(cache, "model-check.json"), "{broken");
        True(!ModelChecks.Has(cache, sa, new FileInfo(a)), "a broken file: read again");
    }

    /// <summary>A file of that length that takes no room (its bytes were never written).</summary>
    private static void S665Sparse(string path, long length)
    {
        using var f = File.Create(path);
        True(DeviceIoControl(f.SafeFileHandle, 0x900C4, 0, 0, 0, 0, out _, 0), "sparse");
        f.SetLength(length);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle file, uint code, nint input, int inputSize, nint output, int outputSize, out int done, nint overlapped);

    /// <summary>T647: the page: 取得模型 where a question had no model; the three models; the first-use note; 更新清單; 下載, how far, 暫停, 繼續,
    /// checking, 使用這個模型; what Q4_K_M says; pictures in light, dark and right to left.</summary>
    private static void T647ModelsPage()
    {
        byte[] data = S665Data(20_000_000);
        string chat = NewDir("s665-page");
        var (window, vm, view) = S642Open(chat, () => new S642Runtime(() => new ChatStart(null, "model", "")));
        void Shot(string name)
        {
            if (_evidence is null) return;
            Pump(() => true);
            string dir = Directory.CreateDirectory(Path.Combine(_evidence, "s665")).FullName;
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
            frame.Save(Path.Combine(dir, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            S642Say(view, "在嗎");
            Pump(() => !hc.Answering && S621Has(view, HN.GetModel(1)));
            Shot("0-no-model");
            S643Click(view, HN.GetModel(1));
            Pump(() => S621Has(view, HN.ModelsSheet) && S621Has(view, HN.OfficialRow(2)));
            True(S621Text(view, HN.OfficialRow(0)).Contains("4.95 GB", StringComparison.Ordinal) && S621Text(view, HN.OfficialRow(0)).Contains(vm.T("chat.official.best"), StringComparison.Ordinal), "Q8_0: recommended");
            True(S621Text(view, HN.OfficialRow(1)).Contains("3.42 GB", StringComparison.Ordinal) && S621Text(view, HN.OfficialRow(1)).Contains(vm.T("chat.official.small"), StringComparison.Ordinal), "Q4_K_M: low memory");
            True(S621Has(view, HN.OfficialGet(0)) && S621Has(view, HN.OfficialGet(1)) && !S621Has(view, HN.OfficialGet(2)), "V8.0 cannot be downloaded");
            True(S648Words(view, HN.OfficialDate).Contains(ModelCatalog.BuiltIn.Updated, StringComparison.Ordinal), "the date of the list");
            Shot("1-list-light");

            // the network is off: nothing connects
            var web = new S648Handler((_, _) => S648Answer(200, new JsonObject
            {
                ["schema"] = 1, ["updated"] = "2027-02-03",
                ["models"] = new JsonArray(new JsonObject
                {
                    ["id"] = "leaf-tiny", ["displayName"] = "Leaf Tiny", ["quantization"] = "Q8_0", ["filename"] = "Leaf-Tiny.gguf", ["sizeBytes"] = data.Length,
                    ["downloadUrl"] = "https://huggingface.co/a/b/resolve/main/Leaf-Tiny.gguf", ["sha256"] = Convert.ToHexString(SHA256.HashData(data)), ["recommendedRamGb"] = 4,
                    ["badgeText"] = "試用", ["notes"] = "很小的測試模型",
                }),
            }.ToJsonString(), "application/json"));
            var gate = new TaskCompletionSource();
            var server = new S665Server(data) { Body = rest => new S665Slow(rest, 8_000_000, gate.Task) };
            hc.MakeWeb = _ => new WebAccess(web);
            hc.MakeDownloadWeb = () => new WebAccess(server);
            // S6.78 (H1, H2 A): off, 重新整理 and 下載 ask first whether to go online; 取消 does nothing
            S643Click(view, HN.OfficialRefresh);
            Pump(() => S621Has(view, HN.NetAsk));
            S643Click(view, HN.LaterOk);
            Pump(() => !S621Has(view, HN.NetAsk));
            S644Home(view).ShowModels();
            Pump(() => S621Has(view, HN.OfficialGet(0)));
            S643Click(view, HN.OfficialGet(0));
            Pump(() => S621Has(view, HN.NetAsk));
            S643Click(view, HN.LaterOk);
            Pump(() => true);
            True(web.Seen.Count == 0 && server.Seen.Count == 0 && hc.Downloads.All.Count == 0 && !S621Has(view, HN.Explain) && !hc.Network.Allowed, "off: nothing");
            S644Home(view).ShowModels();
            Pump(() => S621Has(view, HN.OfficialRefresh));

            Wait(hc.AllowNetwork(true));
            S643Click(view, HN.OfficialRefresh);
            Pump(() => S621Has(view, HN.Explain));
            True(S621Text(view, HN.Explain).Contains("huggingface.co", StringComparison.Ordinal) && web.Seen.Count == 0, "says first where it connects");
            S643Click(view, HN.ExplainGo);
            Pump(() => S621Has(view, HN.OfficialRow(3)));
            True(S621Text(view, HN.OfficialRow(3)).Contains(vm.T("chat.official.extra"), StringComparison.Ordinal) && S621Text(view, HN.OfficialRow(3)).Contains("很小的測試模型", StringComparison.Ordinal)
                && S648Words(view, HN.OfficialDate).Contains("2027-02-03", StringComparison.Ordinal), "the new one is 額外");

            // codex665 #8: a file of that name and size that was never read: 檢查檔案 only, not 使用
            string path = Path.Combine(hc.ModelsFolder, "chat", "Leaf-Tiny.gguf");
            byte[] fake = [.. data];
            fake[^1] ^= 1;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, fake);
            S644Home(view).ShowModels();
            Pump(() => S621Has(view, HN.OfficialCheck(3)));
            True(!S621Has(view, HN.OfficialUse(3)), "not usable before it was read");
            S643Click(view, HN.OfficialCheck(3));
            Pump(() => S648Words(view, HN.OfficialState(3)) == vm.T("chat.official.other") && S621Has(view, HN.OfficialGet(3)));
            True(!S621Has(view, HN.OfficialUse(3)), "it is not the model");
            File.Delete(path);
            S644Home(view).ShowModels();
            Pump(() => S621Has(view, HN.OfficialGet(3)) && S648Words(view, HN.OfficialState(3)).Length == 0);

            S643Click(view, HN.OfficialGet(3));
            Pump(() => S621Has(view, HN.OfficialPause(3)) && hc.Downloads.All[0].Done == 8_000_000 && S648Words(view, HN.OfficialState(3)).Contains("0.02 GB", StringComparison.Ordinal));
            True(AutomationProperties.GetName(Named<Button>(view, HN.OfficialPause(3)))!.Contains("Leaf Tiny", StringComparison.Ordinal), "its name says which model");
            Named<Border>(view, HN.OfficialRow(3)).BringIntoView();
            Shot("2-downloading-light");
            S643Click(view, HN.OfficialPause(3));
            Pump(() => S621Has(view, HN.OfficialGet(3)) && S621Has(view, HN.OfficialClean(3)));
            True(S648Words(view, HN.OfficialState(3)).Contains("0.01 / 0.02", StringComparison.Ordinal), "已暫停: " + S648Words(view, HN.OfficialState(3)));
            // 清除 asks first; 取消 keeps it
            S643Click(view, HN.OfficialClean(3));
            Pump(() => S621Has(view, HN.OfficialSure));
            S643Click(view, HN.LaterOk);
            Pump(() => S621Has(view, HN.OfficialGet(3)));
            Eq(8_000_000L, new FileInfo(S665Part(path, data)).Length, "取消: kept");
            gate.SetResult();
            S643Click(view, HN.OfficialGet(3));
            Pump(() => S621Has(view, HN.OfficialUse(3)));
            True(server.Seen[^1].From == 8_000_000 && File.Exists(path) && ModelChecks.Has(chat, Convert.ToHexStringLower(SHA256.HashData(data)), new FileInfo(path)), "gone on with, checked, remembered");
            True(hc.Prefs.Model == ChatRuntimePins.Default.ModelFile && hc.Prefs.ModelFiles.Count == 0, "not used by itself");
            S643Click(view, HN.OfficialUse(3));
            Pump(() => hc.Prefs.Model == path && ChatPrefs.Load(chat).Model == path && !S621Has(view, HN.OfficialUse(3)));
            True(new ChatRuntimeOptions(path).AddedModel, "runs as an added model");
            S644Home(view).SayUsed(ModelCatalog.BuiltIn.Models[1].Filename, "Leaf S1 2B Q4_K_M");
            Pump(() => view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == string.Format(vm.T("chat.official.weak"), "Leaf S1 2B Q4_K_M")));

            window.RequestedThemeVariant = ThemeVariant.Dark;
            Shot("3-ready-dark");
            window.RequestedThemeVariant = ThemeVariant.Light;
            foreach (string code in new[] { "ar", "fa", "he", "ur", "de", ShellText.En })
            {
                vm.SetLanguage(code);
                Pump(() => S621Has(view, HN.Bar));
                S644Home(view).CloseOverlay();
                S644Home(view).ShowModels();
                Pump(() => S621Has(view, HN.OfficialRow(3)));
                Shot("4-" + code);
            }
        }
        finally { vm.SetLanguage(ShellText.Zh); Close(window, vm); }
    }

    /// <summary>--model-download q8|q4: the person's own try of a real download (spec 7), into a new folder under the system's temporary one: stops
    /// it once, goes on, checks. Never in the suite. The token (a Debug build) is neither shown nor written.</summary>
    private static int ModelDownloadByHand(string which)
    {
        if (ModelCatalog.BuiltIn.Models.FirstOrDefault(x => x.DownloadUrl is not null && x.Quantization.StartsWith(which, StringComparison.OrdinalIgnoreCase)) is not { } m)
        {
            Console.Error.WriteLine("--model-download q8 | q4");
            return 2;
        }
        string models = Directory.CreateTempSubdirectory("leaf-model-try-").FullName;
        var downloads = new ChatDownloads(() => new WebAccess(false, decompress: false));
        Console.WriteLine($"{m.Filename} -> {models}");
        for (bool stopped = false; ;)
        {
            if (downloads.StartModel(m, models) is { } no) { Console.WriteLine("not started: " + no); return 1; }
            var d = downloads.All[0];
            while (d.Active)
            {
                Thread.Sleep(1000);
                Console.Write($"\r{d.State}  {d.Done / 1e9:0.00} / {m.SizeBytes / 1e9:0.00} GB  {d.Speed / 1e6:0.0} MB/s  checked {d.Checked / 1e9:0.00} GB   ");
                if (!stopped && d.State == "running" && d.Done > m.SizeBytes / 20) { stopped = true; downloads.Cancel(d.Id); }
            }
            Console.WriteLine($"\n{d.State} {d.Problem} {d.Detail}");
            if (d.State == "paused") { Console.WriteLine("stopped once on purpose; going on"); continue; }
            if (d.State != "done") return 1;
            using var file = File.OpenRead(d.Path);
            Console.WriteLine($"SHA-256  {Convert.ToHexStringLower(SHA256.HashData(file))}\nexpected {m.Sha256}\nDelete this folder when you are done: {models}");
            return 0;
        }
    }
}
