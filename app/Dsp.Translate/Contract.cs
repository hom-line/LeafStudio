using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace DuplexScanPDF.Translate;

// S4.11 part A contract (written by Claude; dispatch `_handoff/S4_11_CODEX_DISPATCH_zh_TW.md`).
// Every member mirrors a function of the Tk version and must give the same answer (Shell.Tests T98-T101 compare with
// tools/s411_reference.py). The implementing branch fills the bodies; it does not rename, remove or change these
// signatures. Python rules to keep (see the dispatch, section 3): round() is round-half-even on the decimal value,
// len() counts code points (Runes), str.isalpha / islower / isdigit / upper are Unicode, statistics.median.

/// <summary>translate_core.LANGUAGES: code -> (menu label, prompt name, PDF font name).</summary>
public static class Languages
{
    public static readonly IReadOnlyList<string> Codes = ["zh-TW", "zh-CN", "en", "ja", "ko"];
    public static string Label(string code) => Table.TryGetValue(code, out var t) ? t.Label : code;
    public static string PromptName(string code) => Table.TryGetValue(code, out var t) ? t.Prompt : code;
    public static string FontName(string code) => Table.TryGetValue(code, out var t) ? t.Font : "china-t";
    public static bool IsCjk(string code) => code.StartsWith("zh", StringComparison.Ordinal) || code.StartsWith("ja", StringComparison.Ordinal) || code.StartsWith("ko", StringComparison.Ordinal);

    private static readonly Dictionary<string, (string Label, string Prompt, string Font)> Table = new(StringComparer.Ordinal)
    {
        ["zh-TW"] = ("繁體中文（台灣）", "Traditional Chinese as used in Taiwan", "china-t"),
        ["zh-CN"] = ("简体中文", "Simplified Chinese", "china-s"),
        ["en"] = ("English", "English", "helv"),
        ["ja"] = ("日本語", "Japanese", "japan"),
        ["ko"] = ("한국어", "Korean", "korea"),
    };
}

/// <summary>translate_core.Block. <see cref="Bbox"/> is x0, y0, x1, y1 (PDF points for text_layer, image pixels for
/// ocr). Kind: heading | body | caption | formula | skip. Status: todo | done | check | skip | merged.</summary>
public sealed class Block
{
    public required string Id { get; init; }
    public required double[] Bbox { get; init; }
    public required string Text { get; init; }
    public string Kind { get; set; } = "body";
    public double Size { get; set; } = 10.0;
    public string Translation { get; set; } = "";
    public string Status { get; set; } = "todo";
    public List<string> Issues { get; set; } = [];
    public string Cont { get; set; } = "";
    public List<double> Baselines { get; set; } = [];
    public int Color { get; set; }
    public bool Translatable => Kind is "heading" or "body" or "caption";
}

/// <summary>translate_core.PageWork. Origin: text_layer | ocr | none. Kind: pdf | image.</summary>
public sealed class PageWork
{
    public required string PageId { get; init; }
    public required string Label { get; init; }
    public required string Path { get; init; }
    public required string Kind { get; init; }
    public int PdfPage { get; init; }
    public string Origin { get; set; } = "none";
    public double Width { get; set; }
    public double Height { get; set; }
    public int Rotation { get; set; }
    public bool Mirrored { get; set; }
    public List<Block> Blocks { get; set; } = [];
    public List<double[]> Obstacles { get; set; } = [];

    public IReadOnlyList<Block> Translatable() => Blocks.Where(b => b.Translatable).ToList();
    public string SourceText() => string.Join("\n\n", Translatable().Select(b => b.Text));
    public string TranslationText() => string.Join("\n\n", Translatable().Select(b => b.Translation));
    /// <summary>Blank-line separated paragraphs onto the blocks in order; false when the counts differ (then all
    /// goes into the first block, status check, issue PARAGRAPHS; the others become merged).</summary>
    public bool SetTranslationText(string text)
    {
        var blocks = Translatable();
        var paras = string.IsNullOrWhiteSpace(text) ? [] : Regex.Split(text.Trim(), @"\n\s*\n").Select(p => p.Trim()).ToArray();
        if (paras.Length == blocks.Count)
        {
            for (int i = 0; i < blocks.Count; i++)
                if (blocks[i].Translation != paras[i])
                {
                    blocks[i].Translation = paras[i]; blocks[i].Status = paras[i].Length > 0 ? "done" : "todo"; blocks[i].Issues = [];
                }
            return true;
        }
        if (blocks.Count > 0)
        {
            blocks[0].Translation = text.Trim(); blocks[0].Status = "check"; blocks[0].Issues = ["PARAGRAPHS"];
            foreach (var b in blocks.Skip(1)) { b.Translation = ""; b.Status = "merged"; }
        }
        return false;
    }
    public (int Done, int Total) Progress() { var b = Translatable(); return (b.Count(x => !string.IsNullOrWhiteSpace(x.Translation)), b.Count); }
}

/// <summary>translate_core.TranslationWork and its work file (schema dsp.translation-work/1, D156 A).</summary>
public sealed class TranslationWork
{
    public const string Schema = "dsp.translation-work/1";
    public required string Title { get; init; }
    public string TargetLang { get; set; } = "zh-TW";
    public List<PageWork> Pages { get; } = [];
    /// <summary>Source path -> SHA-256 (upper-case hex), in insertion order.</summary>
    public List<KeyValuePair<string, string>> Sources { get; } = [];
    /// <summary>Term -> translation, in insertion order.</summary>
    public List<KeyValuePair<string, string>> Glossary { get; set; } = [];
    /// <summary>kind / url / model only are saved.</summary>
    public Dictionary<string, string> Engine { get; } = new(StringComparer.Ordinal);
    public bool Dirty { get; set; }

    public (int Done, int Total) Progress() => (Pages.Sum(p => p.Progress().Done), Pages.Sum(p => p.Progress().Total));
    /// <summary>Headings first, the page <paramref name="firstPage"/> before the rest; continuation tails skipped.</summary>
    public IReadOnlyList<(int Page, Block Block)> BlocksTodo(int? firstPage = null)
    {
        var order = Enumerable.Range(0, Pages.Count).ToList();
        if (firstPage is int f && f >= 0 && f < order.Count) { order.Remove(f); order.Insert(0, f); }
        var tails = ContinuationTails();
        var heads = new List<(int Page, Block Block)>(); var rest = new List<(int Page, Block Block)>();
        foreach (var i in order)
            foreach (var b in Pages[i].Translatable())
                if (!tails.Contains(b.Id) && (b.Status == "todo" || (b.Status == "check" && string.IsNullOrWhiteSpace(b.Translation))))
                    (b.Kind == "heading" ? heads : rest).Add((i, b));
        if (firstPage is int page)
            return heads.Concat(rest).Where(x => x.Page == page).Concat(heads.Where(x => x.Page != page)).Concat(rest.Where(x => x.Page != page)).ToList();
        return heads.Concat(rest).ToList();
    }
    public IReadOnlySet<string> ContinuationTails() => Pages.SelectMany(p => p.Blocks).Where(b => b.Cont.Length > 0).Select(b => b.Cont).ToHashSet(StringComparer.Ordinal);
    public IReadOnlyList<(int Page, Block Block)> Chain(Block head)
    {
        var map = Pages.SelectMany((p, i) => p.Blocks.Select(b => (i, b))).ToDictionary(x => x.b.Id, x => (x.i, x.b), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal); var result = new List<(int Page, Block Block)>();
        Block? cur = head;
        while (cur is not null && seen.Add(cur.Id))
        {
            result.Add((map[cur.Id].i, cur));
            cur = map.TryGetValue(cur.Cont, out var next) ? next.b : null;
        }
        return result;
    }
    /// <summary><paramref name="now"/> fills 產生時間 ("yyyy-MM-dd HH:mm").</summary>
    public string ToMarkdown(DateTimeOffset now)
    {
        var (done, total) = Progress();
        var lines = new List<string> { $"# {Title} — 翻譯工作稿", "", $"> DuplexScanPDF 全文翻譯。原 PDF 未修改。目標語言：{Languages.Label(TargetLang)}。已翻譯 {done}／{total} 段。", $"> 產生時間：{now:yyyy-MM-dd HH:mm}", "" };
        for (int i = 0; i < Pages.Count; i++)
        {
            lines.AddRange([$"## 第 {i + 1} 頁", ""]);
            foreach (var b in Pages[i].Translatable())
                lines.AddRange([$"<!-- {b.Id} · {b.Kind} -->", "", b.Text, "", "> " + (string.IsNullOrWhiteSpace(b.Translation) ? "（尚未翻譯）" : b.Translation.Replace("\n", "\n> ", StringComparison.Ordinal)), ""]);
        }
        return string.Join("\n", lines).TrimEnd() + "\n";
    }
    public string ToText()
    {
        var pages = Pages.Select((p, i) => $"【第 {i + 1} 頁】\n" + (string.Join("\n\n", p.Translatable().Select(b => b.Translation.Trim()).Where(s => s.Length > 0)) is string body && body.Length > 0 ? body : "（尚未翻譯）"));
        return string.Join("\n\n", pages) + "\n";
    }
    /// <summary>The work file. <paramref name="now"/> fills saved_at ("yyyy-MM-ddTHH:mm:ss+zzzz" as Python %z).</summary>
    public string ToJson(DateTimeOffset now)
    {
        var root = new JsonObject { ["schema"] = Schema, ["title"] = Title, ["target_lang"] = TargetLang,
            ["sources"] = Py.Pairs(Sources), ["glossary"] = Py.Pairs(Glossary), ["engine"] = Py.Pairs(Engine.Where(kv => kv.Key is "kind" or "url" or "model")),
            ["saved_at"] = Py.Timestamp(now), ["uploaded"] = false };
        var pages = new JsonArray();
        foreach (var p in Pages)
        {
            var blocks = new JsonArray();
            foreach (var b in p.Blocks) blocks.Add(new JsonObject { ["id"] = b.Id, ["bbox"] = Py.JArray(b.Bbox), ["text"] = b.Text,
                ["kind"] = b.Kind, ["size"] = b.Size, ["translation"] = b.Translation, ["status"] = b.Status,
                ["issues"] = Py.JStrings(b.Issues), ["cont"] = b.Cont, ["baselines"] = Py.JArray(b.Baselines), ["color"] = b.Color });
            pages.Add(new JsonObject { ["page_id"] = p.PageId, ["label"] = p.Label, ["path"] = p.Path, ["kind"] = p.Kind,
                ["pdf_page"] = p.PdfPage, ["origin"] = p.Origin, ["width"] = p.Width, ["height"] = p.Height,
                ["rotation"] = p.Rotation, ["mirrored"] = p.Mirrored, ["blocks"] = blocks,
                ["obstacles"] = new JsonArray(p.Obstacles.Select(x => (JsonNode?)Py.JArray(x)).ToArray()) });
        }
        root["pages"] = pages;
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
    /// <summary>Throws <see cref="FormatException"/> when the schema is not <see cref="Schema"/> (Python ValueError).</summary>
    public static TranslationWork FromJson(string text)
    {
        var data = JsonNode.Parse(text)!.AsObject();
        if (Py.Str(data["schema"]) != Schema) throw new FormatException($"不是 DuplexScanPDF 翻譯工作檔（schema {Py.Str(data["schema"])})");
        var w = new TranslationWork { Title = Py.Str(data["title"]), TargetLang = Py.Str(data["target_lang"], "zh-TW") };
        w.Sources.AddRange(Py.ReadPairs(data["sources"])); w.Glossary = Py.ReadPairs(data["glossary"]);
        foreach (var (k, v) in Py.ReadPairs(data["engine"])) w.Engine[k] = v;
        foreach (var pn in Py.Arr(data["pages"]))
        {
            var p = pn!.AsObject();
            var page = new PageWork { PageId = Py.Str(p["page_id"]), Label = Py.Str(p["label"]), Path = Py.Str(p["path"]),
                Kind = Py.Str(p["kind"]), PdfPage = Py.Int(p["pdf_page"]), Origin = Py.Str(p["origin"], "none"),
                Width = Py.Num(p["width"]), Height = Py.Num(p["height"]), Rotation = Py.Int(p["rotation"]), Mirrored = Py.Bool(p["mirrored"]) };
            foreach (var bn in Py.Arr(p["blocks"]))
            {
                var b = bn!.AsObject();
                page.Blocks.Add(new Block { Id = Py.Str(b["id"]), Bbox = Py.Box(b["bbox"]), Text = Py.Str(b["text"]),
                    Kind = Py.Str(b["kind"], "body"), Size = Py.Num(b["size"], 10), Translation = Py.Str(b["translation"]),
                    Status = Py.Str(b["status"], "todo"), Issues = Py.Arr(b["issues"]).Select(x => Py.Str(x)).ToList(),
                    Cont = Py.Str(b["cont"]), Baselines = Py.Box(b["baselines"]).ToList(), Color = Py.Int(b["color"]) });
            }
            page.Obstacles = Py.Arr(p["obstacles"]).Select(Py.Box).ToList(); w.Pages.Add(page);
        }
        return w;
    }
    /// <summary>Paths whose current SHA-256 differs from the recorded one, or that cannot be read (sha throws IOException).</summary>
    public IReadOnlyList<string> ChangedSources(Func<string, string> shaOf)
    {
        var bad = new List<string>();
        foreach (var (path, sha) in Sources)
            try { if (shaOf(path) != sha) bad.Add(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { bad.Add(path); } // Python OSError
        return bad;
    }
}

/// <summary>Paragraphs from the text layer or OCR: translate_core text functions and pdf_backend.spans_to_dict.
/// Page dicts and OCR data are JSON shaped exactly like the Python dicts (see tools/s411_reference.py).</summary>
public static class Paragraphs
{
    public static string JoinLines(IEnumerable<string> lines) => ParagraphImpl.JoinLines(lines);
    public static int Letters(string text) => Py.Letters(text);
    public static bool LooksLikeFormula(string text) => ParagraphImpl.LooksLikeFormula(text);
    public static string Classify(string text, double size, double medianSize, bool bold = false) => ParagraphImpl.Classify(text, size, medianSize, bold);
    /// <summary>pdf_backend.spans_to_dict: the engine's text-spans reply -> a get_text('dict')-shaped page dict.</summary>
    public static JsonObject SpansToDict(JsonObject reply) => ParagraphImpl.SpansToDict(reply);
    public static List<Block> BlocksFromTextDict(JsonObject pageDict, int pageNo) => ParagraphImpl.BlocksFromTextDict(pageDict, pageNo);
    public static List<double[]> ImageBoxes(JsonObject pageDict, double minSide = 8) => ParagraphImpl.ImageBoxes(pageDict, minSide);
    public static List<Block> BlocksFromOcr(JsonObject? ocrData, int pageNo) => ParagraphImpl.BlocksFromOcr(ocrData, pageNo);
}

/// <summary>translate_core quality checks and glossary.</summary>
public static class Checks
{
    /// <summary>Issue codes (EMPTY, UNCHANGED, NUMBERS, CITATIONS, URLS, WRONG_LANGUAGE, LENGTH); empty = fine.</summary>
    public static List<string> CheckTranslation(string source, string? target, string targetLang = "zh-TW") => CheckImpl.CheckTranslation(source, target, targetLang);
    public static List<KeyValuePair<string, string>> ParseGlossary(string text) => CheckImpl.ParseGlossary(text);
    public static List<KeyValuePair<string, string>> GlossaryFor(string text, IEnumerable<KeyValuePair<string, string>> glossary) => CheckImpl.GlossaryFor(text, glossary);
    /// <summary>translate_core.ISSUE_ZH (also ENGINE and PARAGRAPHS).</summary>
    public static readonly IReadOnlyDictionary<string, string> IssueZh = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["EMPTY"] = "空白", ["UNCHANGED"] = "沒有翻譯", ["NUMBERS"] = "數字不一致", ["CITATIONS"] = "引用編號不一致",
        ["URLS"] = "網址遺失", ["WRONG_LANGUAGE"] = "語言不對", ["LENGTH"] = "長度異常", ["ENGINE"] = "引擎錯誤",
        ["PARAGRAPHS"] = "段落數與原文不同（版面 PDF 會放在第一段的位置）",
    };
}

/// <summary>translate_core.EngineError: ENGINE_NOT_LOCAL, ENGINE_UNREACHABLE, ENGINE_BAD_REPLY, ENGINE_TIMEOUT.</summary>
public sealed class ModelEngineException(string code, string detail = "") : Exception(code + (detail.Length > 0 ? ": " + detail : ""))
{
    public string Code { get; } = code;
    public string Detail { get; } = detail;

    /// <summary>S6.LH1: how many more times Leaf Chat asked before it gave up (0: not asked again).</summary>
    public int Retried { get; init; }

    /// <summary>S6.LH2 (C5 A): the start (at most 4 KB) of what a refused request answered (400 or 413); never shown.</summary>
    public string Said { get; init; } = "";
}

/// <summary>What translate_work calls (the local model, or the tests' fake engine).</summary>
public interface ITranslateEngine
{
    string Translate(string text, string targetLang, IReadOnlyList<KeyValuePair<string, string>>? glossary, IReadOnlyList<string>? issues);
}

/// <summary>translate_core.LocalChatEngine: an OpenAI-compatible endpoint on THIS computer only (D155 A). No proxy,
/// no API key; every request URL is checked again. Stricter than the Tk version on one point: a URL with a user part
/// (user@host) is refused.</summary>
public sealed class LocalChatEngine : ITranslateEngine
{
    public const string DefaultEndpoint = "http://127.0.0.1:1234/v1";
    private readonly HttpClient client;
    private readonly double timeoutSeconds;
    private readonly string baseUrl;
    private readonly string model;

    public LocalChatEngine(string baseUrl = DefaultEndpoint, string model = "", double timeoutSeconds = 180)
        : this(baseUrl, model, timeoutSeconds, LoopbackHandler()) { }

    /// <param name="handler">Tests only (a handler that answers without a socket). Internal so that no caller can hand
    /// in a handler that uses a proxy or follows redirects (Copilot review A, finding 7).</param>
    internal LocalChatEngine(string baseUrl, string model, double timeoutSeconds, HttpMessageHandler handler)
    {
        this.baseUrl = CheckLocalUrl(baseUrl); this.model = model;
        if (!(double.IsFinite(timeoutSeconds) && timeoutSeconds > 0 && timeoutSeconds <= 86400))
            throw new ModelEngineException("ENGINE_BAD_TIMEOUT", timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        this.timeoutSeconds = timeoutSeconds;
        // Claude (S4.11 verification): no HttpClient timeout of its own (100 s by default; the per-request timer decides).
        client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>No proxy, no redirects (a 307/308 would send the text on to another host), and the socket may only
    /// connect to a loopback address: "localhost" is checked after name resolution, not only as a string (Copilot
    /// review A, finding 8).</summary>
    internal static SocketsHttpHandler LoopbackHandler() => new()
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        ConnectCallback = async (context, token) =>
        {
            var addresses = await System.Net.Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token).ConfigureAwait(false);
            var loopback = addresses.Where(System.Net.IPAddress.IsLoopback).ToArray();
            if (loopback.Length == 0 || loopback.Length != addresses.Length)
                throw new HttpRequestException("ENGINE_NOT_LOCAL: " + context.DnsEndPoint.Host + " does not resolve to this computer only");
            var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(loopback, context.DnsEndPoint.Port, token).ConfigureAwait(false);
                return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    public string BaseUrl => baseUrl;
    public string Model => model;
    /// <summary>The normalised URL (trimmed, no trailing '/'), or <see cref="ModelEngineException"/> ENGINE_NOT_LOCAL.</summary>
    public static string CheckLocalUrl(string url)
    {
        var trimmed = url.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.Host.ToLowerInvariant() is not ("127.0.0.1" or "localhost" or "[::1]" or "::1") || uri.UserInfo.Length > 0)
            throw new ModelEngineException("ENGINE_NOT_LOCAL", url);
        return trimmed.TrimEnd('/');
    }
    /// <summary>GET {base}/models, 8 s: the ids.</summary>
    public IReadOnlyList<string> Models()
    {
        var data = Request("/models", null, 8);
        // Copilot review A, finding 5: a reply of the wrong shape is ENGINE_BAD_REPLY, not "no models" (the Tk version
        // crashes on it; {} without "data" is an empty list there too).
        if (data is not JsonObject root || (root["data"] is not null and not JsonArray) ||
            Py.Arr(root["data"]).Any(m => m is not JsonObject))
            throw new ModelEngineException("ENGINE_BAD_REPLY", (data?.ToJsonString() ?? "null")[..Math.Min(200, (data?.ToJsonString() ?? "null").Length)]);
        return Py.Arr(root["data"]).Select(m => Py.Str(m?["id"])).Where(x => x.Length > 0).ToList();
    }
    /// <summary>The chat messages (role, content) the Tk version sends.</summary>
    public static IReadOnlyList<(string Role, string Content)> Prompt(string text, string targetLang, IEnumerable<KeyValuePair<string, string>>? glossary, IReadOnlyList<string>? issues)
    {
        string rules = "You are a professional translator of academic and technical documents. " +
            $"Translate the text into {Languages.PromptName(targetLang)}. Output ONLY the translation, no notes. Keep numbers, " +
            "citation markers such as [12], formulas, variable names, URLs and e-mail addresses exactly as they are.";
        var terms = Checks.GlossaryFor(text, glossary ?? []);
        if (terms.Count > 0) rules += " Use this glossary: " + string.Join("; ", terms.Select(x => x.Key + " = " + x.Value)) + ".";
        if (issues is { Count: > 0 }) rules += " A previous attempt had these problems, avoid them: " + string.Join(", ", issues) + ".";
        return [("system", rules), ("user", text)];
    }
    public string Translate(string text, string targetLang, IReadOnlyList<KeyValuePair<string, string>>? glossary, IReadOnlyList<string>? issues)
    {
        var messages = new JsonArray(Prompt(text, targetLang, glossary, issues).Select(x => (JsonNode?)new JsonObject { ["role"] = x.Role, ["content"] = x.Content }).ToArray());
        var body = new JsonObject { ["messages"] = messages, ["temperature"] = 0.1, ["stream"] = false };
        if (model.Length > 0) body["model"] = model;
        var data = Request("/chat/completions", body, timeoutSeconds);
        string? output;
        try { output = Py.Str(data!["choices"]![0]!["message"]!["content"]); }
        catch (Exception ex) when (ex is KeyNotFoundException or IndexOutOfRangeException or ArgumentOutOfRangeException or InvalidOperationException or NullReferenceException)
        { throw new ModelEngineException("ENGINE_BAD_REPLY", data?.ToJsonString()[..Math.Min(200, data.ToJsonString().Length)] ?? ""); }
        return Regex.Replace(output, "<think>.*?</think>", "", RegexOptions.Singleline).Trim();
    }
    private JsonNode? Request(string path, JsonObject? body, double seconds)
    {
        string url = CheckLocalUrl(baseUrl + path);
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, url);
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try
        {
            using var response = client.SendAsync(request, cts.Token).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
            return JsonNode.Parse(response.Content.ReadAsStringAsync(cts.Token).GetAwaiter().GetResult());
        }
        catch (Exception ex) when (ex is TaskCanceledException or TimeoutException or OperationCanceledException)
        { throw new ModelEngineException("ENGINE_TIMEOUT", ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
        { throw new ModelEngineException("ENGINE_UNREACHABLE", ex.Message[..Math.Min(200, ex.Message.Length)]); }
    }
}

/// <summary>translate_core runner functions and translate_ui.build_work.</summary>
public static class Translator
{
    /// <summary>translate_core.link_continuations: the number of links.</summary>
    public static int LinkContinuations(TranslationWork work, double sizeTolerance = 1.5) => TranslatorImpl.LinkContinuations(work, sizeTolerance);
    public static List<string> SplitTranslation(string text, IReadOnlyList<int> weights) => TranslatorImpl.SplitTranslation(text, weights);
    /// <summary>translate_core.translate_work: (done, flagged). ENGINE_UNREACHABLE / ENGINE_NOT_LOCAL propagate.</summary>
    public static (int Done, int Flagged) TranslateWork(TranslationWork work, ITranslateEngine engine, int? firstPage = null,
        Func<bool>? cancel = null, Action<int, Block>? onBlock = null, int retries = 1) => TranslatorImpl.TranslateWork(work, engine, firstPage, cancel, onBlock, retries);
    public static string PlaceholderTranslation(Block block, string targetLang = "zh-TW") => TranslatorImpl.PlaceholderTranslation(block, targetLang);
    /// <summary>A deep copy with placeholder text in every untranslated paragraph (preview only).</summary>
    public static TranslationWork WithPlaceholders(TranslationWork work) => TranslatorImpl.WithPlaceholders(work);
    public static string Sha256File(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>translate_ui.build_work for pages whose text dict / OCR data is already read (the screen reads the
    /// text layer through the engine's text-spans and <see cref="Paragraphs.SpansToDict"/>). Ends with LinkContinuations.</summary>
    public static (TranslationWork Work, int Links) BuildWork(string title, string targetLang, IEnumerable<PageSource> pages)
        => TranslatorImpl.BuildWork(title, targetLang, pages);
}

/// <summary>One page for <see cref="Translator.BuildWork"/>: the reference's pages_in entries.</summary>
public sealed record PageSource(string Uid, string Path, string Sha256, string Kind, int PdfPage, JsonObject? TextDict,
    double Width, double Height, JsonObject? Ocr = null, int Rotation = 0, bool Mirrored = false);

/// <summary>translate_core.note_manifest (schema dsp.bilingual-note/1) and export_note_package.</summary>
public static class NotePackage
{
    public const string Schema = "dsp.bilingual-note/1";
    public static JsonObject Manifest(TranslationWork work, DateTimeOffset now) => TranslatorImpl.Manifest(work, now);
}

/// <summary>pdf_security_gate.check("text_copy", …): deny by default.</summary>
public static class TextCopyGate
{
    public sealed record Source(string Path, string Kind, bool Encrypted = false, bool NeedsPassword = false, int Signatures = 0,
        int FormType = 0, string Error = "");
    public sealed record Decision(bool Allow, string Code, IReadOnlyList<string> Reasons, IReadOnlyList<string> Warnings);
    public static Decision Check(IEnumerable<Source> sources) => TranslatorImpl.CheckGate(sources);
}

/// <summary>S6.42 (Z3, Z7 A): Leaf Chat's model on THIS computer, for the home page. Kept in this file so that the shell's
/// network code stays in one place (shell-no-telemetry): the same <see cref="LocalChatEngine.LoopbackHandler"/> (no proxy,
/// no redirects, loopback sockets only) and <see cref="LocalChatEngine.CheckLocalUrl"/>.</summary>
public sealed class LoopbackChat
{
    private readonly HttpClient _client;
    private readonly string _base;

    public LoopbackChat(string baseUrl) : this(baseUrl, LocalChatEngine.LoopbackHandler()) { }

    /// <param name="handler">Tests only (answers without a socket).</param>
    internal LoopbackChat(string baseUrl, HttpMessageHandler handler)
    {
        _base = LocalChatEngine.CheckLocalUrl(baseUrl).TrimEnd('/');
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>S6.LH2 (C5 A): at most 4 KB of what a refused request answered (as text; "" when it cannot be read).</summary>
    internal static async Task<string> StartOf(HttpResponseMessage response, CancellationToken cancel)
    {
        try
        {
            using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            var bytes = new byte[4096];
            int n = 0, got;
            while (n < bytes.Length && (got = await stream.ReadAsync(bytes.AsMemory(n), cancel).ConfigureAwait(false)) > 0) n += got;
            return Encoding.UTF8.GetString(bytes, 0, n);
        }
        catch (Exception e) when (e is IOException or HttpRequestException or ObjectDisposedException) { return ""; }
    }

    /// <summary>The <c>data:</c> of each server-sent event of POST <paramref name="path"/>, until <c>[DONE]</c>.</summary>
    public async IAsyncEnumerable<string> Events(string path, string json, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _base + path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("text/event-stream"));
        HttpResponseMessage response;
        try { response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false); }
        catch (HttpRequestException e) { throw new ModelEngineException("ENGINE_UNREACHABLE", e.Message); }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                int code = (int)response.StatusCode;
                // S6.LH2 (C5 A): what a refused request said, to tell "too long" from other problems
                string said = code is 400 or 413 ? await StartOf(response, cancel).ConfigureAwait(false) : "";
                throw new ModelEngineException("ENGINE_HTTP", code.ToString(System.Globalization.CultureInfo.InvariantCulture)) { Said = said };
            }
            using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (await reader.ReadLineAsync(cancel).ConfigureAwait(false) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                string data = line[5..].Trim();
                if (data == "[DONE]") yield break;
                yield return data;
            }
            // S6.77 (Q1 A #2): the stream ended before [DONE]: the answer broke off
            throw new ModelEngineException("ENGINE_CUT", "the answer ended before [DONE]");
        }
    }

    /// <summary>True when GET <c>/health</c> on this computer answers 2xx within 5 seconds.</summary>
    public static async Task<bool> Healthy(string baseUrl, CancellationToken cancel)
    {
        using var client = new HttpClient(LocalChatEngine.LoopbackHandler()) { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            using var answer = await client.GetAsync(LocalChatEngine.CheckLocalUrl(baseUrl.TrimEnd('/') + "/health"), cancel).ConfigureAwait(false);
            return answer.IsSuccessStatusCode;
        }
        catch (HttpRequestException) { return false; }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested) { return false; }
    }

    /// <summary>A port on 127.0.0.1 that nobody listens on now.</summary>
    public static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try { return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }
}
