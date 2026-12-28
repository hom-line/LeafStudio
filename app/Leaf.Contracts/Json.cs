using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Leaf.Contracts;

/// <summary>S6.1 X3 A, X6 A (ADR-0003): reading and writing the contracts' JSON with System.Text.Json and checks written
/// by hand (no schema package). Formats are named <c>leaf.&lt;name&gt;/&lt;version&gt;</c>, apart from the <c>dsp.*</c>
/// formats shared with the Tk version and test_notes. Reading never throws for bad input: it returns a failure with
/// one of <see cref="LeafErrors"/>' codes and the field's name. Unknown fields, a missing field, a wrong type, a value
/// too long and an unknown schema or version are all refused (nothing is guessed). Nothing here touches files or the
/// network: callers pass text in and get text back.</summary>
public static class LeafJson
{
    public const int MaxBytes = 256 * 1024;
    public const int MaxString = 512;
    public const int MaxItems = 1000;
    public const string ToolSchema = "leaf.tool/1";

    /// <summary>Field names a handoff packet may never contain, anywhere (compared in lower case, as substrings).</summary>
    public static readonly IReadOnlyList<string> SecretWords =
        ["password", "passwd", "token", "secret", "credential", "api_key", "apikey", "cookie", "private_key"];

    private sealed class Bad(Failure failure) : Exception(failure.ToString())
    {
        public Failure Failure { get; } = failure;
    }

    private static Bad Fail(LeafError e, string detail) => new(new Failure(e, detail));

    /// <summary>One JSON object being read: every field must be taken exactly once; what is left is unknown.</summary>
    private sealed class Reader(JsonObject obj, string path)
    {
        private readonly HashSet<string> taken = new(StringComparer.Ordinal);

        private JsonNode? Take(string name, bool required)
        {
            taken.Add(name);
            if (!obj.TryGetPropertyValue(name, out var node))
                return required ? throw Fail(LeafErrors.FieldMissing, path + name) : null;
            return node;
        }

        public string? String(string name, bool required = true, bool nullable = false, int max = MaxString)
        {
            var node = Take(name, required);
            if (node is null)
                return required && !nullable && obj.ContainsKey(name) ? throw Fail(LeafErrors.FieldType, path + name) : null;
            if (node.GetValueKind() != JsonValueKind.String) throw Fail(LeafErrors.FieldType, path + name);
            string s = node.GetValue<string>();
            if (s.Length > max) throw Fail(LeafErrors.FieldTooLong, path + name);
            if (required && s.Length == 0) throw Fail(LeafErrors.FieldMissing, path + name);
            return s;
        }

        public string Required(string name) => String(name)!;

        public T Id<T>(string name) where T : struct, ILeafId<T> =>
            LeafIds.TryParse<T>(Required(name), out var id) ? id : throw Fail(LeafErrors.IdInvalid, path + name);

        public bool Bool(string name)
        {
            var node = Take(name, true)!;
            return node.GetValueKind() switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw Fail(LeafErrors.FieldType, path + name),
            };
        }

        public int Int(string name)
        {
            var node = Take(name, true)!;
            if (node.GetValueKind() != JsonValueKind.Number || !node.AsValue().TryGetValue(out int v))
                throw Fail(LeafErrors.FieldType, path + name);
            return v;
        }

        public JsonArray Array(string name)
        {
            var node = Take(name, true);
            if (node is not JsonArray a) throw Fail(LeafErrors.FieldType, path + name);
            if (a.Count > MaxItems) throw Fail(LeafErrors.ListTooLong, path + name);
            return a;
        }

        public List<string> Strings(string name)
        {
            var list = new List<string>();
            foreach (var item in Array(name))
            {
                if (item is null || item.GetValueKind() != JsonValueKind.String) throw Fail(LeafErrors.FieldType, path + name);
                string s = item.GetValue<string>();
                if (s.Length == 0) throw Fail(LeafErrors.FieldMissing, path + name);
                if (s.Length > MaxString) throw Fail(LeafErrors.FieldTooLong, path + name);
                list.Add(s);
            }
            return list;
        }

        public List<T> Objects<T>(string name, Func<Reader, T> read)
        {
            var list = new List<T>();
            int i = 0;
            foreach (var item in Array(name))
            {
                if (item is not JsonObject o) throw Fail(LeafErrors.FieldType, path + name);
                var r = new Reader(o, $"{path}{name}[{i++}].");
                list.Add(read(r));
                r.Done();
            }
            return list;
        }

        public void Done()
        {
            foreach (var key in obj.Select(p => p.Key))
                if (!taken.Contains(key)) throw Fail(LeafErrors.FieldUnknown, path + key);
        }
    }

    private static Result<T> Read<T>(string? json, string schema, bool refuseSecrets, Func<Reader, T> read)
    {
        try
        {
            if (json is null) throw Fail(LeafErrors.JsonInvalid, "null");
            if (Encoding.UTF8.GetByteCount(json) > MaxBytes) throw Fail(LeafErrors.JsonTooLarge, "bytes");
            JsonNode? root;
            try { root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 16 }); }
            catch (JsonException) { throw Fail(LeafErrors.JsonInvalid, "parse"); }
            if (root is not JsonObject obj) throw Fail(LeafErrors.JsonInvalid, "not an object");
            if (refuseSecrets && SecretField(obj, "") is { } secret) throw Fail(LeafErrors.HandoffSecretField, secret);
            var r = new Reader(obj, "");
            if (r.String("schema") != schema) throw Fail(LeafErrors.SchemaUnsupported, "schema");
            T value = read(r);
            r.Done();
            return Result<T>.Success(value);
        }
        catch (Bad bad) { return Result<T>.Fail(bad.Failure); }
    }

    /// <summary>The path of the first field whose name contains one of <see cref="SecretWords"/>, or null.</summary>
    public static string? SecretField(JsonNode? node, string path)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (key, value) in o)
                {
                    string lower = key.ToLowerInvariant();
                    if (SecretWords.Any(lower.Contains)) return path + key;
                    if (SecretField(value, path + key + ".") is { } inner) return inner;
                }
                return null;
            case JsonArray a:
                for (int i = 0; i < a.Count; i++)
                    if (SecretField(a[i], $"{path}[{i}].") is { } inner) return inner;
                return null;
            default:
                return null;
        }
    }

    private static T Enum<T>(string text, string field) where T : struct, System.Enum
    {
        foreach (var v in System.Enum.GetValues<T>())
            if (Snake(v.ToString()) == text) return v;
        throw Fail(LeafErrors.FieldType, field);
    }

    /// <summary>"WriteNew" -> "write_new" (enum names in JSON).</summary>
    public static string Snake(string name) => string.Concat(name.Select((c, i) =>
        i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

    private static bool IsSha256(string s) => s.Length == 64 && s.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    // ------------------------------------------------------------------ leaf.handoff/1

    public static Result<HandoffPacket> ReadHandoff(string? json) => Read(json, HandoffPacket.Schema, true, r =>
    {
        var packet = new HandoffPacket(
            r.Id<HandoffId>("handoff_id"),
            r.Id<WorkspaceId>("workspace_id"),
            r.Id<ProjectId>("project_id"),
            r.Id<TaskId>("source_task_id"),
            r.Id<RunId>("source_run_id"),
            Actor(r.Required("from_actor_id"), "from_actor_id"),
            r.String("to_actor_id", required: false, nullable: true) is { } to ? Actor(to, "to_actor_id") : null,
            r.Objects("source_versions", s =>
            {
                var v = new SourceVersion(s.Required("ref"), s.Required("sha256"));
                return IsSha256(v.Sha256) ? v : throw Fail(LeafErrors.FieldType, "source_versions.sha256");
            }),
            r.Strings("completed_steps"),
            r.Strings("remaining_steps"),
            r.Strings("artifact_refs"),
            r.String("checkpoint_ref", required: false, nullable: true),
            r.Objects("known_errors", e =>
            {
                string code = e.Required("code");
                if (!LeafErrors.IsCode(code)) throw Fail(LeafErrors.FieldType, "known_errors.code");
                return new KnownError(code, e.String("verified_root_cause", required: false, nullable: true));
            }),
            TaskStates.TryParse(r.Required("review_status"), out var state) ? state : throw Fail(LeafErrors.FieldType, "review_status"),
            r.Bool("requires_new_authorization"));
        return packet.RequiresNewAuthorization ? packet : throw Fail(LeafErrors.HandoffAuthRequired, "requires_new_authorization");
    });

    private static string Actor(string id, string field) =>
        ActorContext.IsActorId(id) ? id : throw Fail(LeafErrors.ActorInvalid, field);

    /// <summary>The packet as <c>leaf.handoff/1</c> JSON (fields in a fixed order), or a failure when it would not read
    /// back (for example <see cref="HandoffPacket.RequiresNewAuthorization"/> false).</summary>
    public static Result<string> WriteHandoff(HandoffPacket p)
    {
        var o = new JsonObject
        {
            ["schema"] = HandoffPacket.Schema,
            ["handoff_id"] = p.HandoffId.ToString(),
            ["workspace_id"] = p.WorkspaceId.ToString(),
            ["project_id"] = p.ProjectId.ToString(),
            ["source_task_id"] = p.SourceTaskId.ToString(),
            ["source_run_id"] = p.SourceRunId.ToString(),
            ["from_actor_id"] = p.FromActorId,
            ["to_actor_id"] = p.ToActorId,
            ["source_versions"] = new JsonArray([.. p.SourceVersions.Select(v => (JsonNode)new JsonObject { ["ref"] = v.Ref, ["sha256"] = v.Sha256 })]),
            ["completed_steps"] = Strings(p.CompletedSteps),
            ["remaining_steps"] = Strings(p.RemainingSteps),
            ["artifact_refs"] = Strings(p.ArtifactRefs),
            ["checkpoint_ref"] = p.CheckpointRef,
            ["known_errors"] = new JsonArray([.. p.KnownErrors.Select(e => (JsonNode)new JsonObject { ["code"] = e.Code, ["verified_root_cause"] = e.VerifiedRootCause })]),
            ["review_status"] = TaskStates.Name(p.ReviewStatus),
            ["requires_new_authorization"] = p.RequiresNewAuthorization,
        };
        string json = o.ToJsonString(Options);
        var back = ReadHandoff(json);
        return back.Ok ? Result<string>.Success(json) : Result<string>.Fail(back.Failure!);
    }

    // ------------------------------------------------------------------ leaf.tool/1

    public static Result<ToolDescriptor> ReadTool(string? json) => Read(json, ToolSchema, false, r =>
    {
        string id = r.Required("tool_id"), version = r.Required("version");
        var risk = Enum<RiskTier>(r.Required("risk_tier"), "risk_tier");
        var permissions = r.Strings("permissions").Select(s => Enum<ToolPermission>(s, "permissions")).ToList();
        string resource = r.Required("resource_class");
        var idem = Enum<Idempotency>(r.Required("idempotency"), "idempotency");
        int timeout = r.Int("timeout_seconds");
        var tool = ToolDescriptor.Create(id, version, risk, permissions, resource, idem, timeout);
        return tool.Ok ? tool.Value : throw new Bad(tool.Failure!);
    });

    public static string WriteTool(ToolDescriptor t) => new JsonObject
    {
        ["schema"] = ToolSchema,
        ["tool_id"] = t.ToolId,
        ["version"] = t.Version,
        ["risk_tier"] = Snake(t.Risk.ToString()),
        ["permissions"] = Strings(t.Permissions.Select(p => Snake(p.ToString()))),
        ["resource_class"] = t.ResourceClass,
        ["idempotency"] = Snake(t.Idempotency.ToString()),
        ["timeout_seconds"] = t.TimeoutSeconds,
    }.ToJsonString(Options);

    private static JsonArray Strings(IEnumerable<string> items) => new([.. items.Select(s => (JsonNode)JsonValue.Create(s))]);

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };
}
