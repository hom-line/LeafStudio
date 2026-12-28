using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.LH1 (H5, H6 A, graded by the user 2026-12-26; from LeafHarness v3.0.0's loop_detector.py, written again): one answer's
/// tool calls, to see the model going round in circles. Three kinds of call, so that S6.55's asking about a state until it changes
/// still works:
/// <list type="bullet">
/// <item>a tool that adds or changes something, or an MCP server's tool: the same tool with the same arguments, whatever it answered
/// (a new id or time each time must not let a repeated change through), seen <see cref="Before"/> it is done;</item>
/// <item>a tool that only reads: the same call that answered the same again (no progress), seen <see cref="After"/> it was done;</item>
/// <item>a read whose answer is a state still going (running, queued, …): asked until it changes; only <see cref="PollStop"/> times
/// the same state stops it.</item>
/// </list>
/// The <see cref="RepeatNudge"/>th time, or two calls taking turns <see cref="TurnsNudge"/> times each: the model is told to try
/// something else, in the result of that call (so every tool_call_id keeps its answer). The <see cref="RepeatStop"/>th time, or
/// <see cref="TurnsStop"/> turns each: the answer stops there.</summary>
public sealed class ChatLoopGuard
{
    public const int RepeatNudge = 3, RepeatStop = 5, TurnsNudge = 3, TurnsStop = 5, PollStop = 12;

    /// <summary>What the model is told when it goes round (it starts with <see cref="Mark"/>, which never stays in an answer).</summary>
    public const string Mark = "〔Leaf〕";
    public const string NudgeText = Mark + "這個呼叫和前面重複了，結果不會變。請改用其他方法，或用已經有的資料直接回答。";

    /// <summary>The states of something still going: asking about it again is waiting, not going round.</summary>
    public static readonly IReadOnlySet<string> Going = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "running", "queued", "pending", "waiting", "in_progress", "started", "working" };

    public enum Verdict { Go, Nudge, Stop }

    private readonly Dictionary<string, int> _seen = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];

    /// <summary>A call that adds or changes something (or an MCP tool), about to be done: go on, go on and tell the model, or stop.</summary>
    public Verdict Before(string name, string arguments) => Count("change\n" + name + "\n" + Normal(arguments), polling: false);

    /// <summary>A read that was done, with what it answered; <paramref name="state"/>: a tool that tells a state (S6.55's
    /// <see cref="ChatToolResults.States"/>), asked again until it changes.</summary>
    public Verdict After(string name, string arguments, string result, bool state = false)
    {
        // S6.55's note that it was the same as before is not part of what it answered
        string answered = result.Replace("\n（" + ChatToolResults.RepeatSame + "）", "", StringComparison.Ordinal);
        return Count("read\n" + name + "\n" + Normal(arguments) + "\n" + answered, state || Polling(answered));
    }

    private Verdict Count(string key, bool polling)
    {
        int times = _seen[key] = _seen.GetValueOrDefault(key) + 1;
        _order.Add(key);
        if (polling) return times > PollStop ? Verdict.Stop : Verdict.Go;
        int turns = Turns();
        if (times >= RepeatStop || turns >= TurnsStop) return Verdict.Stop;
        if (times >= RepeatNudge || turns >= TurnsNudge) return Verdict.Nudge;
        return Verdict.Go;
    }

    /// <summary>How many times each of the last two different calls came, taking turns (A B A B A B: 3); 0 when they do not.</summary>
    private int Turns()
    {
        int n = _order.Count;
        if (n < 2 || _order[n - 1] == _order[n - 2]) return 0;
        string a = _order[n - 1], b = _order[n - 2];
        int length = 2;
        while (length < n && _order[n - 1 - length] == (length % 2 == 0 ? a : b)) length++;
        return length / 2;
    }

    /// <summary>Whether a result says something is still going (its output's state or status, or its own state).</summary>
    internal static bool Polling(string result)
    {
        int at = result.IndexOf('{');
        if (at < 0 || ChatToolResults.Parsed(result[at..]) is not JsonObject answer) return false;
        static bool GoingIn(JsonNode? node) => node is JsonObject o
            && new[] { o["state"], o["status"] }.Any(v => v is JsonValue value && value.TryGetValue(out string? s) && Going.Contains(s));
        return GoingIn(answer["output"]) || GoingIn(answer) && answer["error"] is null;
    }

    /// <summary>Arguments as JSON with its keys in order (so the same call written another way is the same); else as written.</summary>
    internal static string Normal(string arguments)
    {
        try { return JsonNode.Parse(arguments) is { } node ? Sorted(node)?.ToJsonString() ?? "null" : "null"; }
        // a name twice in the arguments (a wrong call) is kept as written
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException) { return arguments.Trim(); }
    }

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Sorted)]),
        null => null,
        _ => node.DeepClone(),
    };

    /// <summary>A result with the nudge after it.</summary>
    public static string Nudged(string result) => result + "\n\n" + NudgeText;

    /// <summary>An answer without the lines of the nudge the model may have written back.</summary>
    public static string Clean(string answer)
    {
        if (!answer.Contains(Mark, StringComparison.Ordinal)) return answer;
        return string.Join('\n', answer.Split('\n').Where(l => !l.TrimStart().StartsWith(Mark, StringComparison.Ordinal)));
    }
}
