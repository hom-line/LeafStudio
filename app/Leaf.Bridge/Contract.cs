using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Bridge;

/// <summary>leaf.bridge/1: the methods and actions, and the check of what comes in. The schemas are in actions.json (the
/// same ones as in _handoff/LEAF_CHAT_INTEGRATION_REPORT_zh_TW.md 2.6); <see cref="Check"/> knows the part of JSON Schema
/// they use and refuses everything that is not listed.</summary>
public static class BridgeContract
{
    public const string Protocol = "leaf.bridge/1";
    public const int MaxMessageBytes = 4 << 20;

    private static readonly JsonObject Root = Load();
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonObject Load()
    {
        using var s = typeof(BridgeContract).Assembly.GetManifestResourceStream("actions.json")!;
        return (JsonObject)JsonNode.Parse(s)!;
    }

    /// <summary>The actions of this stage, in order.</summary>
    public static readonly IReadOnlyList<string> Actions = [.. ((JsonObject)Root["actions"]!).Select(a => a.Key)];

    public static bool IsMethod(string method) => ((JsonObject)Root["methods"]!).ContainsKey(method);

    /// <summary>The method action.undo, as the record names it.</summary>
    public const string Undo = "action.undo";

    public static string Risk(string action) => action == Undo ? "R2" : (string?)Root["actions"]![action]?["risk"] ?? "R0";

    /// <summary>S6.39: where an answer does not fit what actions.json says it gives; null: it fits. For the tests.</summary>
    internal static string? CheckOutput(string action, JsonNode? output) => Root["actions"]![action]?["output"] is { } s ? Check(s, output, "output") : "output";

    /// <summary>S6.40: an event Leaf Studio sends, checked against actions.json before it leaves; null: it fits.</summary>
    internal static string? CheckEvent(string name, JsonObject value) => Root["events"]?[name] is { } s ? Check(s, value, "params") : "event";

    /// <summary>S6.40: the person handed a folder to Leaf Chat (the record's name; not an action Leaf Chat can call).</summary>
    public const string WorkdirOffer = "workdir.offer", WorkdirOffered = "event.workdir.offered";

    /// <summary>It adds something to a project (a draft, a proposal, an artifact, an extraction) or cancels an extraction: never a
    /// change to what the person has.</summary>
    internal static bool Writes(string action) => Risk(action) == "R2";

    /// <summary>S6.37: the person agrees in Leaf Studio's window, every time, before anything is done.</summary>
    internal static bool Asks(string action) => Risk(action) == "R3";

    internal static JsonObject Schema(string action, string which) => (JsonObject)Root["actions"]![action]![which]!;

    /// <summary>The first thing wrong with a method's parameters (a field's name), or null.</summary>
    public static string? CheckMethod(string method, JsonObject value) => Check(Root["methods"]![method]!, value, "params");

    public static string? CheckInput(string action, JsonNode? value) => Check(Schema(action, "input"), value, "input");

    /// <summary>S6.45 (U1 A): an action's input schema for a model's tools (OpenAI format), with every <c>$ref</c> written out (a model
    /// server does not know this file's <c>$defs</c>). action.undo's is its method's.</summary>
    public static JsonObject ToolSchema(string action)
    {
        var schema = action == Undo ? (JsonObject)Root["methods"]![Undo]! : Schema(action, "input");
        return (JsonObject)Inline(schema, 0);
    }

    private static JsonNode Inline(JsonNode node, int depth)
    {
        if (depth > 12) return new JsonObject();
        switch (node)
        {
            case JsonObject o when (string?)o["$ref"] is { } to:
                JsonNode? found = Root;
                foreach (string part in to[2..].Split('/')) found = found![part];
                return Inline(found!, depth + 1);
            case JsonObject o:
                var copy = new JsonObject();
                foreach (var (k, v) in o) copy[k] = v is null ? null : Inline(v, depth + 1);
                return copy;
            case JsonArray a:
                return new JsonArray([.. a.Select(v => v is null ? null : Inline(v, depth + 1))]);
            default:
                return node.DeepClone();
        }
    }

    /// <summary>What action.list answers.</summary>
    internal static JsonObject List() => new()
    {
        ["actions"] = new JsonArray([.. Actions.Select(a => (JsonNode)new JsonObject
        {
            ["actionId"] = a, ["risk"] = Risk(a), ["inputSchema"] = Schema(a, "input").DeepClone(),
        })]),
        ["$defs"] = Root["$defs"]!.DeepClone(),
    };

    /// <summary>One line of JSON without a line end.</summary>
    internal static string Text(JsonNode node) => node.ToJsonString(Plain);

    internal static string? Check(JsonNode schema, JsonNode? value, string at)
    {
        var s = (JsonObject)schema;
        if ((string?)s["$ref"] is { } to)
        {
            JsonNode? node = Root;
            foreach (string part in to[2..].Split('/')) node = node![part];
            return Check(node!, value, at);
        }
        var kind = value?.GetValueKind() ?? JsonValueKind.Null;
        if (s.ContainsKey("const") && !JsonNode.DeepEquals(s["const"], value)) return at;
        if (s["oneOf"] is JsonArray kinds) return kinds.Any(k => Check(k!, value, at) is null) ? null : at;
        if (s["enum"] is JsonArray options && !options.Any(o => JsonNode.DeepEquals(o, value))) return at;
        switch ((string?)s["type"])
        {
            case "object":
                if (value is not JsonObject o) return at;
                var known = s["properties"] as JsonObject;
                foreach (var (name, field) in o)
                {
                    if (known?[name] is { } fieldSchema)
                    {
                        if (Check(fieldSchema, field, at + "." + name) is { } bad) return bad;
                    }
                    // the name is the caller's text: it is not repeated
                    else if (s["additionalProperties"] is not null) return at + ".unknown_field";
                }
                return (s["required"] as JsonArray)?.Select(r => (string)r!).FirstOrDefault(r => !o.ContainsKey(r)) is { } missing ? at + "." + missing : null;
            case "array":
                if (value is not JsonArray a || a.Count < ((int?)s["minItems"] ?? 0) || a.Count > ((int?)s["maxItems"] ?? int.MaxValue)) return at;
                for (int i = 0; i < a.Count; i++)
                {
                    if (Check(s["items"]!, a[i], at) is { } bad) return bad;
                    if (s["uniqueItems"] is not null && a.Take(i).Any(x => JsonNode.DeepEquals(x, a[i]))) return at;
                }
                return null;
            case "null":
                return kind == JsonValueKind.Null ? null : at;
            case "boolean":
                return kind is JsonValueKind.True or JsonValueKind.False ? null : at;
            case "integer" when (string?)s["format"] == "int64":          // a file's length
                return kind == JsonValueKind.Number && value!.AsValue().TryGetValue(out long whole) && whole >= 0 ? null : at;
            case "integer":
                return kind == JsonValueKind.Number && value!.AsValue().TryGetValue(out int n)
                    && n >= ((int?)s["minimum"] ?? int.MinValue) && n <= ((int?)s["maximum"] ?? int.MaxValue) ? null : at;
            case "string":
                if (kind != JsonValueKind.String) return at;
                string t = value!.GetValue<string>();
                return t.Length < ((int?)s["minLength"] ?? 0) || t.Length > ((int?)s["maxLength"] ?? int.MaxValue)
                    || t.Any(ch => char.IsControl(ch) && !((string?)s["format"] == "markdown" && ch is ('\n' or '\r' or '\t')))
                    || (string?)s["pattern"] is { } p && !Regex.IsMatch(t, p, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
                    || (string?)s["format"] == "uuid" && !LeafIds.TryParse<ProjectId>(t, out _) ? at : null;
            default:
                return null;
        }
    }
}

/// <summary>An answer that is not a success: a Leaf code or a BRIDGE_ code, with a short detail (field names only).</summary>
public sealed record BridgeFault(string Code, string Detail = "", bool Retryable = false)
{
    public const string Schema = "BRIDGE_SCHEMA", NotPaired = "BRIDGE_NOT_PAIRED", Revoked = "BRIDGE_REVOKED", Version = "BRIDGE_VERSION",
        CloudDenied = "BRIDGE_CLOUD_DENIED", Unsupported = "BRIDGE_UNSUPPORTED", Busy = "BRIDGE_BUSY", RateLimit = "BRIDGE_RATE_LIMIT",
        Rejected = "BRIDGE_USER_REJECTED", Audit = "BRIDGE_AUDIT_FAILED", PairFailed = "BRIDGE_PAIR_FAILED", Cancelled = "BRIDGE_CANCELLED",
        Failed = "BRIDGE_FAILED", NotReadable = "BRIDGE_NOT_READABLE", UndoConflict = "BRIDGE_UNDO_CONFLICT", Full = "BRIDGE_WAITING_FULL",
        Expired = "BRIDGE_CONFIRM_EXPIRED";

    internal static BridgeFault Of(Failure f) => new(f.Code, f.Detail, f.Error.Retryable);

    internal JsonObject Json() => new()
    {
        ["code"] = Code, ["message"] = LeafErrors.Find(Code)?.En ?? Code, ["detail"] = Detail, ["retryable"] = Retryable,
    };
}

/// <summary>What the program says it is. Nobody can check it.</summary>
public sealed record ClientInfo(string Name, string Version, string HostKind);

public sealed record Pairing(Guid Id, byte[] Key, ClientInfo Client, DateTimeOffset At);

/// <summary>Where the one pairing is kept (the program: encrypted for this Windows user).</summary>
public interface IPairingStore
{
    Pairing? Load();
    /// <summary>Throws IOException or UnauthorizedAccessException when it cannot be kept.</summary>
    void Save(Pairing pairing);
    void Delete();
}

public sealed record SelectedText(Guid Block, int Start, int End, string Text);

/// <summary>What the window shows now. The bridge decides what of it leaves.</summary>
public sealed record StudioView(string Page, string Title, Guid? Project, Guid? Note, bool Dirty, SelectedText? Selection,
    bool Dark, string Locale, bool LargeText, IReadOnlyDictionary<string, string> Tokens);

/// <summary>A file's words; not <see cref="Whole"/>: a limit ended the reading.</summary>
public sealed record FileText(string Text, bool Whole);

/// <summary>S6.37 (Y4 A): what the person is asked, and exactly what is done after 同意: either <see cref="Steps"/> or <see cref="Export"/>.</summary>
public sealed record ChatRequest(Guid Invocation, ProjectId Project, string ProjectName, ClientInfo Client, string Model, bool Cloud,
    IReadOnlyList<Leaf.Workspace.ChatFileStep>? Steps, Leaf.Workspace.ChatExport? Export);

/// <summary>What was done: one result for each step, or the new file.</summary>
public sealed record ChatCarried(IReadOnlyList<Leaf.Workspace.ItemResult> Items, RunId? Run = null, Leaf.Artifacts.ExportInfo? Made = null);

/// <summary>The window's side of the bridge. Called from background threads.</summary>
public interface IStudioPort
{
    Task<StudioView> View(CancellationToken cancel);

    /// <summary>Shows a page, or a project and an item in it ("note", "artifact", "source"). False: the person is busy and
    /// nothing was changed.</summary>
    Task<bool> Open(string page, Guid? project, string? kind, Guid item, string name, CancellationToken cancel);

    /// <summary>The words of an artifact or a source the bridge has already allowed; null: it is not safe or not possible to
    /// read it here and now (encrypted, changed, only in the cloud, a link, no engine).</summary>
    FileText? Read(Leaf.Workspace.ContentItem file, CancellationToken cancel);

    /// <summary>S6.46 (K3 A): the words Leaf Studio has read from inside files (設定 → 搜尋檔案內容), for the knowledge base; null when it does
    /// not read them.</summary>
    Leaf.Search.TextCache? Texts => null;

    /// <summary>S6.36 (K5 A): the snapshot of a PDF the bridge has already allowed, for an extraction; TOOL_UNAVAILABLE worker_off when
    /// the local worker is not on in the project. It can take a while.</summary>
    Task<Result<ArtifactId>> Snapshot(ProjectId project, SourceId source, CancellationToken cancel);

    /// <summary>S6.37 (Y3 A): the names in a writable folder of the project.</summary>
    Task<Result<Leaf.Workspace.FolderListing>> Files(ProjectId project, RootId root, string folder, CancellationToken cancel);

    /// <summary>Checks a request; nothing is changed.</summary>
    Task<Result<IReadOnlyList<Leaf.Workspace.ChatFileStep>>> Plan(ProjectId project, IReadOnlyList<Leaf.Workspace.ChatFileAsk> asks, CancellationToken cancel);

    Task<Result<Leaf.Workspace.ChatExport>> PlanExport(ProjectId project, NoteId note, string format, RootId root, string subfolder, CancellationToken cancel);

    /// <summary>Shows the request in Leaf Studio's window until the person answers. Throws OperationCanceledException when
    /// <paramref name="cancel"/> comes first.</summary>
    Task<bool> Confirm(ChatRequest request, CancellationToken cancel);

    /// <summary>Does what the person agreed to. <paramref name="still"/> is asked before every single change.</summary>
    Task<Result<ChatCarried>> Carry(ChatRequest request, Func<bool> still);

    /// <summary>Asks the person whether this program may connect.</summary>
    Task<bool> Ask(ClientInfo client, CancellationToken cancel);

    /// <summary>S6.41 (T2, T3 A): shows ④ with this source of the project loaded, when ④ holds nothing unsaved and nothing goes on; never
    /// starts translating. Answers when it is loaded. <paramref name="caller"/>: the pairing that asked (agy S6.45 #3: the program outside or
    /// Leaf Studio's own Leaf Chat); only that one is told ④'s state.</summary>
    Task<TranslateAnswer> PrepareTranslation(ProjectId project, Leaf.Workspace.ContentItem source, Guid caller, CancellationToken cancel) =>
        Task.FromResult(new TranslateAnswer(BridgeFault.Unsupported, "translate"));

    /// <summary>S6.41 (T5 A): ④'s state, only while it holds what <see cref="PrepareTranslation"/> loaded for this project.</summary>
    Task<TranslateState> TranslationState(ProjectId project, Guid caller, CancellationToken cancel) => Task.FromResult(TranslateState.Closed);

    /// <summary>S6.45 (U6 A): a PNG of this picture source without its background, from a checked copy of the source (the source is
    /// not changed). The stream is the caller's; TOOL_UNAVAILABLE when Leaf Studio cannot do it here.</summary>
    Task<Result<Stream>> RemoveBackground(ProjectId project, SourceId source, CancellationToken cancel) =>
        Task.FromResult(Result<Stream>.Fail(LeafErrors.ToolUnavailable, "background"));

    /// <summary>S6.45 (U6 A): one new PDF of these PDF and picture sources, in this order, from checked copies (the sources are not
    /// changed). The stream is the caller's.</summary>
    Task<Result<Stream>> MergePdf(ProjectId project, IReadOnlyList<SourceId> sources, CancellationToken cancel) =>
        Task.FromResult(Result<Stream>.Fail(LeafErrors.ToolUnavailable, "merge"));
}

/// <summary>S6.41: what ④ holds: pages, paragraphs translated of all, whether it translates now, the target language and the engine
/// ("manual" or "local"). Numbers only: no names, no text.</summary>
public sealed record TranslateState(bool Open, int Pages = 0, int Done = 0, int Total = 0, bool Translating = false, string TargetLang = "", string Engine = "")
{
    public static readonly TranslateState Closed = new(false);
}

/// <summary>S6.41: <see cref="Fault"/> null: loaded, and <see cref="State"/> says what it is; otherwise a BridgeFault code and its detail.</summary>
public sealed record TranslateAnswer(string? Fault, string Detail = "", TranslateState? State = null);

internal static class Cut
{
    /// <summary>At most <paramref name="max"/> characters from <paramref name="start"/>, never half of a pair.</summary>
    public static string Text(string text, int start, int max)
    {
        // S6.39, after agy's review: an offset in the middle of a pair starts after it
        if (start > 0 && start < text.Length && char.IsLowSurrogate(text[start]) && char.IsHighSurrogate(text[start - 1])) start++;
        int end = (int)Math.Min(text.Length, (long)start + max);
        if (end < text.Length && end > start && char.IsHighSurrogate(text[end - 1])) end--;
        return text[start..end];
    }

    public static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
