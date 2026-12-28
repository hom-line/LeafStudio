using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.LH3 (D1-D6 A): one item of the model's to-do list.</summary>
public sealed record ChatTodo(string Id, string Content, string Status)
{
    public bool Open => Status is ChatTodos.Pending or ChatTodos.Doing;
}

/// <summary>S6.LH3 (spec _handoff/S6_LH3_CHAT_TODO_STEER_SPEC_zh_TW.md, D1-D6 A; from LeafHarness v3's todo.py): the model's to-do list of a
/// conversation. <c>todo_write</c> writes the whole list each time; it changes nothing but the list (R0, no card asks, no undo).</summary>
public static class ChatTodos
{
    public const string Tool = "todo_write";
    /// <summary>The line of the list on the screen (its role; never kept as a turn).</summary>
    public const string Role = "todo";
    public const string Pending = "pending", Doing = "in_progress", Done = "completed", Cancelled = "cancelled";
    public static readonly string[] States = [Pending, Doing, Done, Cancelled];
    public const int MaxItems = 20, MaxContent = 200;
    /// <summary>D6 A: rounds with only todo_write that are not counted, at most this many in one answer.</summary>
    public const int FreeRounds = 4;

    /// <summary>The tool, in OpenAI's format (the words in Traditional Chinese; the model answers in it).</summary>
    public static JsonObject ToolSpec() => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = Tool,
            ["description"] = "寫下這件事的待辦清單（多步驟的事才用）。每次都給整份清單；做完一項就把它標成 completed，不做了標成 cancelled。"
                + "同一時間最多一項 in_progress，最多 20 項。只改清單，不會改任何檔案或筆記。",
            ["parameters"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["items"] = new JsonObject
                    {
                        ["type"] = "array", ["maxItems"] = MaxItems,
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["id"] = new JsonObject { ["type"] = "string" },
                                ["content"] = new JsonObject { ["type"] = "string" },
                                ["status"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. States.Select(s => (JsonNode)s)]) },
                            },
                            ["required"] = new JsonArray("id", "content", "status"),
                        },
                    },
                },
                ["required"] = new JsonArray("items"),
            },
        },
    };

    /// <summary>The list the model wrote, checked as LeafHarness checks it: an array (or a JSON string of one), at most 20 items, ids (strings or
    /// whole numbers, not true/false) not empty and not twice, words not empty (at most 200), a known state, at most one in_progress.</summary>
    public static (IReadOnlyList<ChatTodo>? Items, string Error) Read(string arguments)
    {
        JsonNode? items;
        try { items = JsonNode.Parse(arguments.Length > 0 ? arguments : "{}") is JsonObject o ? o["items"] : null; }
        catch (JsonException e) { return (null, "the arguments are not JSON: " + e.Message); }
        if (items is JsonValue text && text.TryGetValue(out string? s))
        {
            try { items = JsonNode.Parse(s); }
            catch (JsonException e) { return (null, "items must be a list or a JSON array string: " + e.Message); }
        }
        if (items is not JsonArray list) return (null, "items must be a list");
        if (list.Count > MaxItems) return (null, $"at most {MaxItems} items (got {list.Count})");
        var done = new List<ChatTodo>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] is not JsonObject entry) return (null, $"items[{i}] must be an object");
            string? id = entry["id"] is JsonValue v ? v.GetValueKind() switch
            {
                JsonValueKind.String => v.GetValue<string>().Trim(),
                JsonValueKind.Number when v.TryGetValue(out long n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => null,
            } : null;
            if (string.IsNullOrEmpty(id)) return (null, $"items[{i}] needs an id (a string or a whole number)");
            if (!ids.Add(id)) return (null, $"the id '{id}' is there twice");
            string content = (entry["content"] is JsonValue c && c.GetValueKind() == JsonValueKind.String ? c.GetValue<string>() : "").Trim();
            if (content.Length == 0) return (null, $"items[{i}] (id={id}) needs content");
            if (content.Length > MaxContent) content = content[..MaxContent];
            string status = (entry["status"] is JsonValue st && st.GetValueKind() == JsonValueKind.String ? st.GetValue<string>() : "").Trim().ToLowerInvariant();
            if (!States.Contains(status)) return (null, $"items[{i}] (id={id}) has the state '{status}'; it may be {string.Join(", ", States)}");
            done.Add(new ChatTodo(id, content, status));
        }
        int doing = done.Count(t => t.Status == Doing);
        if (doing > 1) return (null, $"only one item may be in_progress at a time (got {doing})");
        return (done, "");
    }

    private static string Mark(string status) => status switch { Doing => "[>]", Done => "[x]", Cancelled => "[-]", _ => "[ ]" };

    /// <summary>The list as the model reads it.</summary>
    public static string Listed(IEnumerable<ChatTodo> items)
    {
        var s = new StringBuilder();
        foreach (var t in items) s.Append("- ").Append(Mark(t.Status)).Append(" (").Append(t.Id).Append(") ").Append(t.Content).Append('\n');
        return s.Length > 0 ? s.ToString().TrimEnd() : "（沒有待辦）";
    }

    /// <summary>What todo_write answers.</summary>
    public static string Result(IReadOnlyList<ChatTodo> items)
    {
        if (items.Count == 0) return "待辦清單已清空。";
        return $"待辦已更新（{items.Count(t => t.Status == Done)}/{items.Count} 完成，{items.Count(t => t.Status == Doing)} 進行中，{items.Count(t => t.Status == Pending)} 未開始"
            + (items.Any(t => t.Status == Cancelled) ? $"，{items.Count(t => t.Status == Cancelled)} 取消" : "") + "）：\n" + Listed(items);
    }

    /// <summary>D5 A: what the model is told when it would end with items still open.</summary>
    /// <summary>The same words, but for spaces and line breaks (what a small model says again after the reminder).</summary>
    public static bool Same(string a, string b)
    {
        static string Squeezed(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));
        string x = Squeezed(a), y = Squeezed(b);
        return x.Length > 0 && x == y;
    }

    public static string Reminder(IReadOnlyList<ChatTodo> items)
    {
        var open = items.Where(t => t.Open).ToList();
        return $"〔提醒〕待辦清單還有 {open.Count} 項沒完成（{string.Join("、", open.Select(t => t.Id))}）：\n{Listed(open)}\n"
            + "請繼續做完，或用 todo_write 把它們標成 completed 或 cancelled。";
    }

    /// <summary>D2 A: the list a conversation still has open, for the next question's system words; "" when nothing is open.</summary>
    public static string Carried(IReadOnlyList<ChatTodo>? items) =>
        items is { Count: > 0 } && items.Any(t => t.Open) ? "目前的待辦清單（上一題留下的，還有沒做完的）：\n" + Listed(items) : "";

    public static JsonArray ToJson(IEnumerable<ChatTodo> items) =>
        new([.. items.Select(t => (JsonNode)new JsonObject { ["id"] = t.Id, ["content"] = t.Content, ["status"] = t.Status })]);

    /// <summary>A saved list (D3 A); items that are not understood are left out; null when there is none.</summary>
    public static IReadOnlyList<ChatTodo>? FromJson(JsonNode? node)
    {
        if (node is not JsonArray list) return null;
        var items = list.OfType<JsonObject>().Take(MaxItems)
            .Select(o => (Id: o["id"] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : "",
                Content: o["content"] is JsonValue c && c.GetValueKind() == JsonValueKind.String ? c.GetValue<string>() : "",
                Status: o["status"] is JsonValue s && s.GetValueKind() == JsonValueKind.String ? s.GetValue<string>() : ""))
            .Where(t => t.Id.Length > 0 && t.Content.Length > 0 && States.Contains(t.Status))
            .Select(t => new ChatTodo(t.Id, t.Content.Length > MaxContent ? t.Content[..MaxContent] : t.Content, t.Status)).ToList();
        return items.Count > 0 ? items : null;
    }
}

/// <summary>S6.LH3 (D7-D12 A): what was typed while an answer comes: <see cref="Steer"/> goes to the model at the next tool's end, else it is
/// asked after this answer.</summary>
public sealed record ChatQueued(string Text, bool Steer);

/// <summary>S6.LH3 (D8 A): Leaf Chat's own words to the model about an interjection.</summary>
public static class ChatSteer
{
    public const int Max = 5;
    public const string Skipped = "使用者插話，這一步沒做。";

    /// <summary>The interjections as one message to the model (several are joined).</summary>
    public static string Message(IEnumerable<string> texts) => "〔使用者插話〕\n" + Joined(texts);

    public static string Joined(IEnumerable<string> texts) => string.Join("\n", texts.Select(t => t.Trim()).Where(t => t.Length > 0));
}
