using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.11 T98-T101: mode 4 "full-text translation" (spec `_handoff/S4_11_TRANSLATE_SPEC_zh_TW.md`, dispatch
/// `_handoff/S4_11_CODEX_DISPATCH_zh_TW.md`). Written by Claude before the implementation; the implementing branches
/// do not change these. The answers come from the Tk version's own code: tools/s411_reference.py (the suite passes
/// --reference411 &lt;folder&gt;; run on its own, the test makes the reference itself).</summary>
internal static partial class Program
{
    private static string? _reference411;
    private static JsonObject? _ref411;
    /// <summary>The reference's FIXED_TIME: 2026-11-20 09:30 (+08:00).</summary>
    private static readonly DateTimeOffset Fixed411 = new(2026, 11, 20, 9, 30, 0, TimeSpan.FromHours(8));

    private static JsonObject Ref411()
    {
        if (_ref411 is not null) return _ref411;
        string dir = _reference411 ?? MakeReference411();
        _ref411 = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "reference.json")))!.AsObject();
        return _ref411;
    }

    private static string MakeReference411()
    {
        return Path.Combine(TkRef("s411", root =>
        {
            var (code, output) = RunPython411(Path.Combine(TkRoot(), "tools", "s411_reference.py"), Path.Combine(root, "reference"));
            True(code == 0, "tools/s411_reference.py made the reference: " + output);
        }), "reference");
    }

    private static (int Code, string Output) RunPython411(params string[] args)
    {
        var psi = new ProcessStartInfo(Python()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = TkRoot() };
        foreach (string a in new[] { "-X", "utf8", "-W", "ignore" }.Concat(args)) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        using var p = Process.Start(psi)!;
        string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        if (!p.WaitForExit(300_000)) { p.Kill(true); return (-1, "timeout"); }
        return (p.ExitCode, o.Trim());
    }

    // ------------------------------------------------------------------ JSON comparison
    /// <summary>Same JSON value: objects by key (order free), arrays in order, numbers by value, strings exactly.</summary>
    private static void Same411(JsonNode? expected, JsonNode? actual, string where)
    {
        if (expected is null || actual is null)
        {
            True(expected is null && actual is null, $"{where}: expected {expected?.ToJsonString() ?? "null"}, got {actual?.ToJsonString() ?? "null"}");
            return;
        }
        switch (expected)
        {
            case JsonObject eo:
                True(actual is JsonObject, $"{where}: expected an object, got {actual.ToJsonString()}");
                var ao = actual.AsObject();
                var ek = eo.Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
                var ak = ao.Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
                True(ek.SequenceEqual(ak), $"{where}: keys expected [{string.Join(",", ek)}], got [{string.Join(",", ak)}]");
                foreach (var (k, v) in eo) Same411(v, ao[k], where + "." + k);
                break;
            case JsonArray ea:
                True(actual is JsonArray, $"{where}: expected an array, got {actual.ToJsonString()}");
                var aa = actual.AsArray();
                True(ea.Count == aa.Count, $"{where}: expected {ea.Count} items, got {aa.Count}: {actual.ToJsonString()}");
                for (int i = 0; i < ea.Count; i++) Same411(ea[i], aa[i], $"{where}[{i}]");
                break;
            default:
                var ev = expected.AsValue();
                var av = actual.AsValue();
                if (ev.GetValueKind() == JsonValueKind.Number)
                {
                    // by value from the JSON text: a created JsonValue<int> cannot be read with GetValue<double>()
                    True(av.GetValueKind() == JsonValueKind.Number && Number411(expected) == Number411(actual),
                        $"{where}: expected {expected.ToJsonString()}, got {actual.ToJsonString()}");
                }
                else
                {
                    True(ev.GetValueKind() == av.GetValueKind() && expected.ToJsonString() == actual.ToJsonString(),
                        $"{where}: expected {expected.ToJsonString()}, got {actual.ToJsonString()}");
                }
                break;
        }
    }

    private static double Number411(JsonNode n) => double.Parse(n.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

    private static JsonArray Strings411(IEnumerable<string> items) => new(items.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
    private static JsonArray Numbers411(IEnumerable<double> items) => new(items.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
    private static List<string> StringList411(JsonNode? n) => (n as JsonArray ?? []).Select(x => (string)x!).ToList();

    private static JsonObject BlockJson411(Block b) => new()
    {
        ["id"] = b.Id, ["bbox"] = Numbers411(b.Bbox), ["text"] = b.Text, ["kind"] = b.Kind, ["size"] = b.Size,
        ["translation"] = b.Translation, ["status"] = b.Status, ["issues"] = Strings411(b.Issues), ["cont"] = b.Cont,
        ["baselines"] = Numbers411(b.Baselines), ["color"] = b.Color,
    };

    private static JsonArray BlocksJson411(IEnumerable<Block> blocks) => new(blocks.Select(b => (JsonNode?)BlockJson411(b)).ToArray());

    private static JsonObject Pairs411(IEnumerable<KeyValuePair<string, string>> pairs)
    {
        var o = new JsonObject();
        foreach (var (k, v) in pairs) o[k] = v;
        return o;
    }

    private static List<KeyValuePair<string, string>> PairList411(JsonNode? n) =>
        (n as JsonObject ?? []).Select(kv => new KeyValuePair<string, string>(kv.Key, (string)kv.Value!)).ToList();

    private static PageSource PageSource411(JsonObject p)
    {
        var size = p["size"] as JsonArray;
        return new PageSource((string)p["uid"]!, (string)p["path"]!, (string)p["sha"]!, (string)p["kind"]!, (int)p["pdf_page"]!,
            p["dict"]?.DeepClone().AsObject(), size is null ? 0 : (double)size[0]!, size is null ? 0 : (double)size[1]!,
            p["ocr"]?.DeepClone().AsObject(), (int?)p["rotation"] ?? 0, (bool?)p["mirrored"] ?? false);
    }

    /// <summary>The reference's FakeEngine, the same rules (tools/s411_reference.py docstring).</summary>
    private sealed class FakeModel411 : ITranslateEngine
    {
        public JsonArray Calls { get; } = [];

        public string Translate(string text, string targetLang, IReadOnlyList<KeyValuePair<string, string>>? glossary, IReadOnlyList<string>? issues)
        {
            Calls.Add(new JsonObject { ["text"] = text, ["lang"] = targetLang, ["issues"] = Strings411(issues ?? []) });
            if (text.Contains("ENGINE_DOWN", StringComparison.Ordinal)) throw new ModelEngineException("ENGINE_UNREACHABLE", "fake");
            if (text.Contains("BAD_REPLY", StringComparison.Ordinal)) throw new ModelEngineException("ENGINE_BAD_REPLY", "fake");
            if (text.Contains("ALWAYS_EMPTY", StringComparison.Ordinal)) return "";
            string output = text;
            foreach (var (term, target) in Checks.GlossaryFor(text, glossary ?? []))
            {
                string t = term.ToLowerInvariant();
                int i = output.ToLowerInvariant().IndexOf(t, StringComparison.Ordinal);
                while (i >= 0)
                {
                    output = output[..i] + target + output[(i + term.Length)..];
                    int from = i + target.Length;
                    i = from > output.Length ? -1 : output.ToLowerInvariant().IndexOf(t, from, StringComparison.Ordinal);
                }
            }
            if (text.Contains("DROP_NUMBERS", StringComparison.Ordinal) && (issues is null || issues.Count == 0))
                output = new string(output.Where(c => !char.IsDigit(c)).ToArray());
            return "譯：" + new string(output.Select(c => c is >= 'a' and <= 'z' ? char.ToUpperInvariant(c) : c).ToArray());
        }
    }

    private static JsonNode WorkJson411(TranslationWork w) => JsonNode.Parse(w.ToJson(Fixed411))!;

    // ------------------------------------------------------------------ T98
    /// <summary>T98: paragraphs, classification, continuations, checks, glossary, the runner and the exports equal the
    /// Tk version's on the reference's synthetic inputs (spec 4, "必須完全相同").</summary>
    private static void T98TranslateCore()
    {
        var r = Ref411();
        foreach (var c in r["join_lines"]!.AsArray())
            Eq((string)c!["out"]!, Paragraphs.JoinLines(StringList411(c["in"])), "join_lines " + c["in"]!.ToJsonString());
        foreach (var c in r["letters"]!.AsArray())
            Eq((int)c!["out"]!, Paragraphs.Letters((string)c["in"]!), "letters " + c["in"]!.ToJsonString());
        foreach (var c in r["formula"]!.AsArray())
            Eq((bool)c!["out"]!, Paragraphs.LooksLikeFormula((string)c["in"]!), "looks_like_formula " + c["in"]!.ToJsonString());
        foreach (var c in r["classify"]!.AsArray())
            Eq((string)c!["out"]!, Paragraphs.Classify((string)c["text"]!, (double)c["size"]!, (double)c["median"]!, (bool)c["bold"]!),
                "classify " + c["text"]!.ToJsonString());
        foreach (var c in r["spans_to_dict"]!.AsArray())
            Same411(c!["out"], Paragraphs.SpansToDict(c["reply"]!.DeepClone().AsObject()), "spans_to_dict");
        foreach (var c in r["text_dict_blocks"]!.AsArray())
        {
            var dict = c!["page_dict"]!.DeepClone().AsObject();
            int n = (int)c["page_no"]!;
            Same411(c["blocks"], BlocksJson411(Paragraphs.BlocksFromTextDict(dict, n)), $"blocks_from_text_dict page {n}");
            Same411(c["images"], new JsonArray(Paragraphs.ImageBoxes(dict).Select(b => (JsonNode?)Numbers411(b)).ToArray()), $"image_boxes page {n}");
        }
        foreach (var c in r["ocr_blocks"]!.AsArray())
            Same411(c!["blocks"], BlocksJson411(Paragraphs.BlocksFromOcr(c["ocr"]!.DeepClone().AsObject(), (int)c["page_no"]!)), "blocks_from_ocr");
        foreach (var c in r["checks"]!.AsArray())
            Same411(c!["out"], Strings411(Checks.CheckTranslation((string)c["source"]!, (string)c["target"]!, (string)c["lang"]!)),
                "check_translation " + c["source"]!.ToJsonString() + " / " + c["target"]!.ToJsonString());
        var g = r["glossary"]!;
        var parsed = Checks.ParseGlossary((string)g["text"]!);
        Same411(g["parsed"], Pairs411(parsed), "parse_glossary");
        Eq(string.Join("|", PairList411(g["parsed"]).Select(kv => kv.Key)), string.Join("|", parsed.Select(kv => kv.Key)), "parse_glossary order");
        foreach (var c in g["for"]!.AsArray())
            Same411(c!["out"], Pairs411(Checks.GlossaryFor((string)c["text"]!, parsed)), "glossary_for " + c["text"]!.ToJsonString());
        foreach (var c in r["split"]!.AsArray())
            Same411(c!["out"], Strings411(Translator.SplitTranslation((string)c["text"]!, c["weights"]!.AsArray().Select(w => (int)w!).ToList())),
                "split_translation " + c["text"]!.ToJsonString());
        foreach (var c in r["placeholder"]!.AsArray())
            Eq((string)c!["out"]!, Translator.PlaceholderTranslation(new Block { Id = "b", Bbox = [0, 0, 1, 1], Text = (string)c["text"]! }, (string)c["lang"]!),
                "placeholder_translation " + c["text"]!.ToJsonString());

        foreach (var c in r["works"]!.AsArray())
        {
            var pages = c!["pages_in"]!.AsArray().Select(p => PageSource411(p!.AsObject())).ToList();
            var (work, links) = Translator.BuildWork((string)c["title"]!, (string)c["lang"]!, pages);
            work.Glossary = PairList411(c["glossary"]);
            Eq((int)c["links"]!, links, "link_continuations");
            Same411(c["built"], WorkJson411(work), "build_work -> work file");
            Eq((string)c["markdown_before"]!, work.ToMarkdown(Fixed411), "to_markdown before translating");
            Eq((string)c["text_before"]!, work.ToText(), "to_text before translating");
            var pr = work.Progress();
            Same411(c["progress_before"], Numbers411([pr.Done, pr.Total]), "progress before");
            Same411(c["todo"], Strings411(work.BlocksTodo().Select(x => x.Block.Id)), "blocks_todo()");
            Same411(c["todo_first_1"], Strings411(work.BlocksTodo(1).Select(x => x.Block.Id)), "blocks_todo(1)");
            Same411(c["tails"], Strings411(work.ContinuationTails().OrderBy(x => x, StringComparer.Ordinal)), "continuation_tails");

            var fake = new FakeModel411();
            string? error = null;
            try { Translator.TranslateWork(work, fake, firstPage: 1); }
            catch (ModelEngineException ex) { error = ex.Code; }
            Eq((string?)c["run"]!["error"], error, "translate_work error");
            pr = work.Progress();
            Same411(c["run"]!["progress"], Numbers411([pr.Done, pr.Total]), "progress after");
            Same411(c["calls"], fake.Calls, "engine calls (text, order, retries with issues)");
            Same411(c["translated"], WorkJson411(work), "work file after translating");
            Eq((string)c["markdown_after"]!, work.ToMarkdown(Fixed411), "to_markdown after translating");
            Eq((string)c["text_after"]!, work.ToText(), "to_text after translating");
            Same411(c["note_manifest"], NotePackage.Manifest(work, Fixed411), "note_manifest");
            Same411(c["with_placeholders"], WorkJson411(Translator.WithPlaceholders(work)), "with_placeholders");
            Same411(c["translated"], WorkJson411(work), "with_placeholders left the work unchanged");

            foreach (var e in c["edits"]!.AsArray())
            {
                var w2 = TranslationWork.FromJson(c["translated"]!.ToJsonString());
                bool ok = w2.Pages[(int)e!["page"]!].SetTranslationText((string)e["text"]!);
                Eq((bool)e["ok"]!, ok, "set_translation_text result " + e["text"]!.ToJsonString());
                Same411(e["page_after"], WorkJson411(w2)["pages"]![(int)e["page"]!], "set_translation_text page " + e["text"]!.ToJsonString());
            }
            var shas = c["changed_sources"]!["shas"]!.AsObject();
            var changed = work.ChangedSources(path => shas[path] is JsonValue v ? (string)v! : throw new IOException(path));
            Same411(c["changed_sources"]!["out"], Strings411(changed), "changed_sources");
        }

        var down = r["engine_down"]!;
        var downWork = TranslationWork.FromJson(down["work"]!.ToJsonString());
        foreach (var b in downWork.Pages.SelectMany(p => p.Blocks)) { b.Translation = ""; b.Status = b.Translatable ? "todo" : "skip"; b.Issues = []; }
        var downError = Throws<ModelEngineException>(() => Translator.TranslateWork(downWork, new FakeModel411()), "an engine that is down stops the run");
        Eq((string)down["error"]!, downError.Code, "engine down code");
        Same411(down["work"], WorkJson411(downWork), "nothing written when the engine is down");
    }

    // ------------------------------------------------------------------ T99
    /// <summary>Answers requests without a socket and records them.</summary>
    private sealed class Handler411(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(string Method, string Url, string Body)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? "" : request.Content.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult();
            Requests.Add((request.Method.Method, request.RequestUri!.ToString(), body));
            return Task.FromResult(answer(request));
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            SendAsync(request, cancellationToken).GetAwaiter().GetResult();
    }

    private static HttpResponseMessage Json411(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>T99: the model client only ever talks to this computer (spec 1, D155 A): the Tk version's URL rule (one
    /// stricter case: a user part is refused), the prompts, the request shape, the error codes, a real socket on
    /// 127.0.0.1 with a proxy set in the environment (it must not be used), and nothing sent for a refused address.</summary>
    private static void T99TranslateLocalEngine()
    {
        var r = Ref411();
        foreach (var c in r["local_url"]!.AsArray())
        {
            string url = (string)c!["url"]!;
            bool tkOk = (bool)c["ok"]!;
            bool userPart = url.Contains('@');
            if (tkOk && !userPart)
                Eq((string)c["normalized"]!, LocalChatEngine.CheckLocalUrl(url), "check_local_url " + url);
            else
            {
                var ex = Throws<ModelEngineException>(() => LocalChatEngine.CheckLocalUrl(url), "refused: " + url);
                Eq("ENGINE_NOT_LOCAL", ex.Code, "refusal code for " + url);
            }
        }
        foreach (var c in r["prompt"]!.AsArray())
        {
            var glossary = c!["glossary"] is JsonObject go ? PairList411(go) : null;
            var issues = c["issues"] is JsonArray ia ? StringList411(ia) : null;
            var msgs = LocalChatEngine.Prompt((string)c["text"]!, (string)c["lang"]!, glossary, issues);
            Same411(c["messages"], new JsonArray(msgs.Select(m => (JsonNode?)new JsonObject { ["role"] = m.Role, ["content"] = m.Content }).ToArray()),
                "prompt " + c["text"]!.ToJsonString());
        }

        // nothing is sent for a refused address
        foreach (string bad in new[] { "http://192.168.1.5:1234/v1", "http://example.com/v1", "http://0.0.0.0:1234/v1", "http://user@127.0.0.1:1234/v1" })
        {
            var h = new Handler411(_ => Json411("{}"));
            var ex = Throws<ModelEngineException>(() => new LocalChatEngine(bad, "", 5, h), "constructor refuses " + bad);
            Eq("ENGINE_NOT_LOCAL", ex.Code, "code for " + bad);
            Eq(0, h.Requests.Count, "no request sent to " + bad);
        }

        // request shape, models, think tags, bad replies
        var ok = new Handler411(req => req.RequestUri!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal)
            ? Json411("{\"data\":[{\"id\":\"m1\"},{\"id\":\"\"},{\"x\":1},{\"id\":\"m2\"}]}")
            : Json411("{\"choices\":[{\"message\":{\"content\":\"<think>hmm\\nlong</think>  譯文 [3]  \"}}]}"));
        var engine = new LocalChatEngine("http://localhost:1234/v1/", "my-model", 5, ok);
        Eq("http://localhost:1234/v1", engine.BaseUrl, "base url normalised");
        Eq("m1|m2", string.Join("|", engine.Models()), "model ids");
        Eq("譯文 [3]", engine.Translate("text [3]", "zh-TW", [new("text", "文字")], ["NUMBERS"]), "translation with <think> removed and trimmed");
        Eq("GET", ok.Requests[0].Method, "models is a GET");
        Eq("http://localhost:1234/v1/models", ok.Requests[0].Url, "models url");
        Eq("POST", ok.Requests[1].Method, "chat is a POST");
        Eq("http://localhost:1234/v1/chat/completions", ok.Requests[1].Url, "chat url");
        var body = JsonNode.Parse(ok.Requests[1].Body)!.AsObject();
        Eq(0.1, (double)body["temperature"]!, "temperature 0.1");
        Eq(false, (bool)body["stream"]!, "no streaming");
        Eq("my-model", (string)body["model"]!, "model sent when set");
        var expected = LocalChatEngine.Prompt("text [3]", "zh-TW", [new("text", "文字")], ["NUMBERS"]);
        Same411(new JsonArray(expected.Select(m => (JsonNode?)new JsonObject { ["role"] = m.Role, ["content"] = m.Content }).ToArray()), body["messages"], "messages sent");
        var noModel = new Handler411(_ => Json411("{\"choices\":[{\"message\":{\"content\":\"x\"}}]}"));
        new LocalChatEngine("http://127.0.0.1:1/v1", "", 5, noModel).Translate("a", "en", null, null);
        True(!JsonNode.Parse(noModel.Requests[0].Body)!.AsObject().ContainsKey("model"), "no model field when the model is empty");

        foreach (var (reply, code) in new[] { ("{\"choices\":[]}", "ENGINE_BAD_REPLY"), ("{\"x\":1}", "ENGINE_BAD_REPLY"), ("not json", "ENGINE_UNREACHABLE") })
        {
            var h = new Handler411(_ => Json411(reply));
            var ex = Throws<ModelEngineException>(() => new LocalChatEngine("http://127.0.0.1:1/v1", "", 5, h).Translate("a", "en", null, null), "reply " + reply);
            Eq(code, ex.Code, "code for reply " + reply);
        }
        var refusedConn = new Handler411(_ => throw new HttpRequestException("connection refused"));
        Eq("ENGINE_UNREACHABLE", Throws<ModelEngineException>(() => new LocalChatEngine("http://127.0.0.1:1/v1", "", 5, refusedConn).Models(), "unreachable").Code, "unreachable code");
        var slow = new Handler411(_ => throw new TaskCanceledException("timed out", new TimeoutException()));
        Eq("ENGINE_TIMEOUT", Throws<ModelEngineException>(() => new LocalChatEngine("http://127.0.0.1:1/v1", "", 5, slow).Translate("a", "en", null, null), "timeout").Code, "timeout code");

        // Copilot review A: /models of the wrong shape, a bad timeout, the default handler, unreadable sources, bad spans
        foreach (var reply in new[] { "[]", "null", "{\"data\":{}}", "{\"data\":[1]}" })
        {
            var h = new Handler411(_ => Json411(reply));
            Eq("ENGINE_BAD_REPLY", Throws<ModelEngineException>(() => new LocalChatEngine("http://127.0.0.1:1/v1", "", 5, h).Models(), "models " + reply).Code, "models reply " + reply);
        }
        Eq(0, new LocalChatEngine("http://127.0.0.1:1/v1", "", 5, new Handler411(_ => Json411("{}"))).Models().Count, "models {} = none (as Tk)");
        foreach (double bad in new[] { 0.0, -1, double.NaN, double.PositiveInfinity, 1e12 })
            Eq("ENGINE_BAD_TIMEOUT", Throws<ModelEngineException>(() => new LocalChatEngine("http://127.0.0.1:1/v1", "", bad), "timeout " + bad).Code, "bad timeout " + bad);
        using (var handler = LocalChatEngine.LoopbackHandler())
        {
            True(!handler.UseProxy && !handler.AllowAutoRedirect && handler.ConnectCallback is not null, "default handler: no proxy, no redirects, loopback-only connect");
        }
        True(typeof(LocalChatEngine).GetConstructors().All(c => c.GetParameters().All(p => p.ParameterType != typeof(HttpMessageHandler))),
            "no public constructor takes a handler");
        var lockedWork = new TranslationWork { Title = "t", Sources = { new("locked.pdf", "AA"), new("gone.pdf", "BB") } };
        Eq("locked.pdf|gone.pdf", string.Join("|", lockedWork.ChangedSources(p => p == "locked.pdf" ? throw new UnauthorizedAccessException(p) : throw new FileNotFoundException(p))),
            "unreadable sources count as changed (Python OSError)");
        Throws<FormatException>(() => Paragraphs.SpansToDict(JsonNode.Parse("{\"spans\":[{\"text\":\"a\",\"line\":0,\"bbox\":[0,0,1,1]}]}")!.AsObject()), "span without origin");

        // a real socket on 127.0.0.1, with a proxy in the environment that must not be used
        string? oldProxy = Environment.GetEnvironmentVariable("HTTP_PROXY"), oldAll = Environment.GetEnvironmentVariable("ALL_PROXY");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var paths = new List<string>();
        var server = Task.Run(() =>
        {
            for (int i = 0; i < 2; i++)
            {
                using var client = listener.AcceptTcpClient();
                using var stream = client.GetStream();
                var head = new StringBuilder();
                var buf = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && stream.Read(buf, 0, 1) == 1) head.Append((char)buf[0]);
                string first = head.ToString().Split("\r\n")[0];
                paths.Add(first);
                int length = head.ToString().Split("\r\n").Where(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    .Select(l => int.Parse(l[15..].Trim(), System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault();
                var rest = new byte[length];
                int got = 0;
                while (got < length) got += stream.Read(rest, got, length - got);
                string json = first.Contains("/models", StringComparison.Ordinal) ? "{\"data\":[{\"id\":\"local-model\"}]}" : "{\"choices\":[{\"message\":{\"content\":\"本機譯文\"}}]}";
                byte[] payload = Encoding.UTF8.GetBytes(json);
                byte[] header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
                stream.Write(header);
                stream.Write(payload);
            }
        });
        try
        {
            Environment.SetEnvironmentVariable("HTTP_PROXY", "http://127.0.0.1:9");
            Environment.SetEnvironmentVariable("ALL_PROXY", "http://127.0.0.1:9");
            var real = new LocalChatEngine($"http://127.0.0.1:{port}/v1", "", 10);
            Eq("local-model", string.Join("|", real.Models()), "models over a real socket");
            // the name "localhost" goes through the loopback-only connect (Copilot review A, finding 8)
            var byName = new LocalChatEngine($"http://localhost:{port}/v1", "", 10);
            Eq("本機譯文", byName.Translate("hello", "zh-TW", null, null), "translation over a real socket via localhost");
            True(server.Wait(10_000), "the local server answered both requests");
            Eq($"GET /v1/models HTTP/1.1", paths[0], "the request went straight to 127.0.0.1 (no proxy)");
            True(paths[1].StartsWith("POST /v1/chat/completions ", StringComparison.Ordinal), "chat request to 127.0.0.1");
        }
        finally
        {
            Environment.SetEnvironmentVariable("HTTP_PROXY", oldProxy);
            Environment.SetEnvironmentVariable("ALL_PROXY", oldAll);
            listener.Stop();
        }

        // a redirect is never followed (a 307 would send the text on): the Tk version's urllib does not follow a
        // POST 307 either and reports ENGINE_UNREACHABLE
        var redirecting = new TcpListener(IPAddress.Loopback, 0);
        var target = new TcpListener(IPAddress.Loopback, 0);
        redirecting.Start();
        target.Start();
        int targetPort = ((IPEndPoint)target.LocalEndpoint).Port;
        var answer = Task.Run(() =>
        {
            using var client = redirecting.AcceptTcpClient();
            using var stream = client.GetStream();
            var head = new StringBuilder();
            var one = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && stream.Read(one, 0, 1) == 1) head.Append((char)one[0]);
            byte[] reply = Encoding.ASCII.GetBytes($"HTTP/1.1 307 Temporary Redirect\r\nLocation: http://127.0.0.1:{targetPort}/v1/chat/completions\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            stream.Write(reply);
        });
        try
        {
            int redirectPort = ((IPEndPoint)redirecting.LocalEndpoint).Port;
            var ex = Throws<ModelEngineException>(() => new LocalChatEngine($"http://127.0.0.1:{redirectPort}/v1", "", 10).Translate("secret text", "zh-TW", null, null),
                "a 307 is not followed");
            Eq("ENGINE_UNREACHABLE", ex.Code, "code for a redirect");
            True(answer.Wait(10_000), "the redirecting server answered");
            Thread.Sleep(300);
            True(!target.Pending(), "nothing reached the redirect target");
        }
        finally
        {
            redirecting.Stop();
            target.Stop();
        }
    }

    // ------------------------------------------------------------------ T100
    /// <summary>T100: the work file is the Tk version's (D156 A): a file the Tk version wrote opens and saves back the
    /// same; a file this version wrote opens in the Tk version and comes back the same; other files are refused.</summary>
    private static void T100TranslateWorkFile()
    {
        var r = Ref411();
        var c = r["works"]![0]!;
        string tkFile = c["translated"]!.ToJsonString();
        var work = TranslationWork.FromJson(tkFile);
        Same411(c["translated"], WorkJson411(work), "a Tk work file opens and saves back the same");

        string dir = NewDir("s411-work");
        string mine = Path.Combine(dir, "mine.dsptr.json"), back = Path.Combine(dir, "back.dsptr.json");
        File.WriteAllText(mine, work.ToJson(Fixed411), new UTF8Encoding(false));
        // S5.1t (T5 A): Leaf reads its own file back the same, and the file has the frozen Tk file's shape
        Same411(JsonNode.Parse(File.ReadAllText(mine)), WorkJson411(TranslationWork.FromJson(File.ReadAllText(mine))), "Leaf reads its own work file back the same");
        SameShape411(c["translated"], JsonNode.Parse(File.ReadAllText(mine)), "work file");
        if (TkLivePart("T100: the Tk version opens and saves Leaf's work file"))
        {
            var (code, output) = RunPython411(Path.Combine(TkRoot(), "tools", "s411_reference.py"), "--roundtrip", mine, back);
            True(code == 0, "the Tk version opened the new version's work file: " + output);
            Same411(JsonNode.Parse(File.ReadAllText(mine)), JsonNode.Parse(File.ReadAllText(back)), "the Tk version saved it back the same");
            SaveReadback("T100", ("leaf.dsptr.json", mine), ("tk.dsptr.json", back));
        }
        else
        {
            SameReadbackBytes("T100", "leaf.dsptr.json", mine);
            Same411(JsonNode.Parse(File.ReadAllText(mine)),
                JsonNode.Parse(ReadbackText("T100", "tk.dsptr.json")), "frozen Tk saved it back the same");
        }

        foreach (var b in r["bad_work"]!.AsArray())
        {
            string text = (string)b!["text"]!;
            if ((bool)b["ok"]!) TranslationWork.FromJson(text);
            else Throws<FormatException>(() => TranslationWork.FromJson(text), "refused: " + text);
        }
        Throws<Exception>(() => TranslationWork.FromJson("not json"), "a broken file is refused");
    }

    // ------------------------------------------------------------------ T101
    /// <summary>T101 (part A): the text_copy gate equals pdf_security_gate (spec 1, 安全). Part B adds the layout and
    /// the translated PDF.</summary>
    private static void T101TranslateGateAndPdf()
    {
        foreach (var g in Ref411()["gate"]!.AsArray())
        {
            var sources = g!["sources"]!.AsArray().Select(s => new TextCopyGate.Source((string)s!["path"]!, (string)s["kind"]!, (bool)s["encrypted"]!,
                (bool)s["needs_password"]!, (int)s["signatures"]!, (int)s["form_type"]!, (string)s["error"]!)).ToList();
            var d = TextCopyGate.Check(sources);
            string what = "gate " + g["sources"]!.ToJsonString();
            Eq((bool)g["allow"]!, d.Allow, what + " allow");
            Eq((string)g["code"]!, d.Code, what + " code");
            Same411(g["reasons"], Strings411(d.Reasons), what + " reasons");
            Same411(g["warnings"], Strings411(d.Warnings), what + " warnings");
        }
        // part B: layout, translated PDF, preview, note package, export_new gate (Program.S411B.cs)
        T101Layout411();
    }

    /// <summary>S6.48 (N9 A): a fake server on 127.0.0.1 (this file may open sockets): answers <paramref name="count"/> requests, each with
    /// what <paramref name="reply"/> gives for the request's head and body (the whole HTTP answer); the heads it got are in Heads.</summary>
    internal sealed class S648Server : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public List<string> Heads { get; } = [];
        public int Port { get; }
        public Task Done { get; }

        public S648Server(int count, Func<string, string, byte[]> reply)
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Done = Task.Run(() =>
            {
                for (int i = 0; i < count; i++)
                {
                    using var client = _listener.AcceptTcpClient();
                    using var stream = client.GetStream();
                    var head = new StringBuilder();
                    var one = new byte[1];
                    while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && stream.Read(one, 0, 1) == 1) head.Append((char)one[0]);
                    string h = head.ToString();
                    lock (Heads) Heads.Add(h);
                    int length = h.Split("\r\n").Where(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        .Select(l => int.Parse(l[15..].Trim(), System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault();
                    var body = new byte[length];
                    int got = 0;
                    while (got < length && stream.Read(body, got, length - got) is var n and > 0) got += n;
                    stream.Write(reply(h, Encoding.UTF8.GetString(body)));
                }
            });
        }

        public bool Pending => _listener.Pending();

        public void Dispose() => _listener.Stop();
    }
}
