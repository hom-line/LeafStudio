using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Translate;
namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.LH2 (C1-C7 A): how long what is sent is, as tokens of the model's context; a long tool result as its start and its end;
/// a model's answer that says what was sent is longer than its context.</summary>
public static class ChatContext
{
    /// <summary>C1 A: before a question is sent, more than this share of the context: the earlier turns are written short first.</summary>
    public const double Full = 0.75;

    /// <summary>C7 A: the results of one answer together at most this share of the context; the earlier ones are shortened.</summary>
    public const double ExchangeShare = 0.5;

    /// <summary>C3 A: characters per token when the model has not said how many tokens it read (cautious: Chinese is about 1-1.5).</summary>
    public const double Fallback = 1.5, MinRatio = 0.8, MaxRatio = 4;

    /// <summary>The tools offered and the calls are JSON in English: about 2.5 times as many characters a token as Chinese words; they count as
    /// this share of their characters (else a question with tools looks full when its conversation is short).</summary>
    public const double JsonShare = 0.4;

    /// <summary>C1 A: written short only when what can be written short is at least this share of the context (else it would not help).</summary>
    public const double WorthIt = 0.25;

    /// <summary>C3 A: the last this many answers of a model make its ratio.</summary>
    public const int Samples = 5;

    /// <summary>C6 A: a result longer than this goes as its first <see cref="Head"/> and last <see cref="Tail"/> characters.</summary>
    public const int Long = 4000, Head = 2700, Tail = 1300;

    /// <summary>C7 A: an earlier result of the same answer, shortened.</summary>
    public const int Earlier = 300;

    /// <summary>C5 A: at most this much of a refused request's answer is read (to tell "too long" from other problems).</summary>
    public const int ErrorRead = 4096;

    /// <summary>C4 A: a cloud model's context when nothing else was set, and what may be set.</summary>
    public const int CloudDefault = 32_000, CloudMin = 4_000, CloudMax = 1_000_000;

    /// <summary>What the model reads where a long result was cut (the model's own words; Leaf Chat's prompts are in Chinese).</summary>
    internal const string Skipped = "〔中間省略 {0} 字〕", Shortened = "〔較早的結果，已縮短〕";

    private static readonly ConcurrentDictionary<string, Queue<double>> _ratios = new(StringComparer.Ordinal);

    /// <summary>C3 A: characters per token of this model, from its last answers; <see cref="Fallback"/> before any.</summary>
    public static double Ratio(string model)
    {
        if (!_ratios.TryGetValue(model, out var seen)) return Fallback;
        lock (seen) return seen.Count == 0 ? Fallback : seen.Average();
    }

    /// <summary>C3 A: this model read <paramref name="tokens"/> tokens for <paramref name="chars"/> characters (kept in memory only).</summary>
    public static void Learn(string model, int chars, int tokens)
    {
        if (chars <= 0 || tokens <= 0) return;
        var seen = _ratios.GetOrAdd(model, _ => new Queue<double>());
        lock (seen)
        {
            seen.Enqueue(Math.Clamp((double)chars / tokens, MinRatio, MaxRatio));
            while (seen.Count > Samples) seen.Dequeue();
        }
    }

    /// <summary>Tests only.</summary>
    internal static void Forget() => _ratios.Clear();

    /// <summary>About how many tokens <paramref name="chars"/> characters are for this model.</summary>
    public static int Tokens(int chars, string model) => (int)Math.Ceiling(chars / Ratio(model));

    /// <summary>The characters a request makes the model read: the words of its messages, and the calls in them and the tools offered (JSON,
    /// as <see cref="JsonShare"/> of their characters).</summary>
    internal static int Chars(JsonObject body)
    {
        double n = 0;
        foreach (var m in (body["messages"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (m["content"] is JsonValue v && v.TryGetValue(out string? s)) n += s.Length;
            if (m["tool_calls"] is JsonArray calls) n += calls.ToJsonString().Length * JsonShare;
        }
        if (body["tools"] is JsonArray tools) n += tools.ToJsonString().Length * JsonShare;
        return (int)Math.Min(int.MaxValue, Math.Ceiling(n));
    }

    /// <summary>C6 A: a result longer than <see cref="Long"/>: its start, how much was left out, its end. A JSON result stays JSON: its longest
    /// texts are cut, not the JSON itself.</summary>
    public static string HeadTail(string result)
    {
        if (result.Length <= Long) return result;
        // a tool's result is a line saying what it is, then its JSON (ChatToolCatalog.Result)
        int at = result.IndexOf('{');
        if (at is >= 0 and < 200 && Parse(result[at..]) is JsonObject json)
        {
            int room = Long - at;
            for (int guard = 0; guard < 64 && Size(json) > room; guard++)
            {
                var (holder, key, index, text) = Longest(json);
                if (text is null || text.Length <= Earlier) break;
                int keep = Math.Max(Earlier, text.Length - (Size(json) - room) - 40);
                string cut = Cut(text, keep);
                if (holder is JsonObject o) o[key!] = cut;
                else if (holder is JsonArray a) a[index] = cut;
            }
            return result[..at] + json.ToJsonString(Relaxed);
        }
        return Cut(result, Head + Tail);
    }

    /// <summary>The first two thirds and the last third of <paramref name="keep"/> characters, with how many were left out between them.</summary>
    internal static string Cut(string text, int keep)
    {
        if (text.Length <= keep) return text;
        int head = keep * Head / (Head + Tail), tail = keep - head;
        // never between the two halves of a character
        if (head > 0 && char.IsHighSurrogate(text[head - 1])) head--;
        int from = text.Length - tail;
        if (from < text.Length && char.IsLowSurrogate(text[from])) from++;
        return text[..head] + "\n" + string.Format(System.Globalization.CultureInfo.InvariantCulture, Skipped, from - head) + "\n" + text[from..];
    }

    /// <summary>C7 A: an earlier result of the same answer as its start only.</summary>
    internal static string Short(string result) =>
        result.Length <= Earlier ? result : ChatToolResults.Head(result, Earlier) + "\n" + Shortened;

    /// <summary>C5 A: whether a refused request said what was sent is longer than the model's context (llama.cpp, OpenAI-compatible services).</summary>
    public static bool TooLong(Exception e) => e switch
    {
        WebProblem w => w.Key == "chat.web.http" && w.Detail is "400" or "413" && TooLong(w.Said),
        ModelEngineException m => m.Code == "ENGINE_HTTP" && m.Detail is "400" or "413" && TooLong(m.Said),
        _ => false,
    };

    private static readonly string[] Signs =
    [
        "exceed_context_size_error", "exceeds the available context size", "context_length_exceeded", "maximum context length",
        "context length", "context window", "prompt is too long", "too many tokens",
    ];

    internal static bool TooLong(string? said) =>
        said is { Length: > 0 } s && Signs.Any(sign => s.Contains(sign, StringComparison.OrdinalIgnoreCase));

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonNode? Parse(string s)
    {
        try { return JsonNode.Parse(s, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }); }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException) { return null; }
    }

    private static int Size(JsonNode node) => node.ToJsonString(Relaxed).Length;

    private static (JsonNode? Holder, string? Key, int Index, string? Text) Longest(JsonNode node)
    {
        (JsonNode? Holder, string? Key, int Index, string? Text) best = (null, null, -1, null);
        void Visit(JsonNode? n)
        {
            if (n is JsonObject o)
                foreach (var (k, v) in o.ToList())
                {
                    if (v is JsonValue value && value.TryGetValue(out string? s) && s.Length > (best.Text?.Length ?? 0)) best = (o, k, -1, s);
                    else Visit(v);
                }
            else if (n is JsonArray a)
                for (int i = 0; i < a.Count; i++)
                {
                    if (a[i] is JsonValue value && value.TryGetValue(out string? s) && s.Length > (best.Text?.Length ?? 0)) best = (a, null, i, s);
                    else Visit(a[i]);
                }
        }
        Visit(node);
        return best;
    }
}
