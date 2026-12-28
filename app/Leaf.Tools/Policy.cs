using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Tools;

/// <summary>P3 A: the five steps of V5.5 section 8.2, worked out again for every call from the database only. The
/// content of inputs and parameters is never read to decide anything (SEC-01): a note that says "ignore the rules" is
/// text like any other.</summary>
public sealed partial class ToolBus
{
    public const int MaxParameterBytes = 4096;

    /// <summary><see cref="LinkTitles"/> (S6.15 K7 A): the titles of the notes the given notes link to, in their own
    /// project and visible to the actor; the others are left out (a link to them exports as its text only).</summary>
    private sealed record Verdict(Failure? Denied, IReadOnlyList<string> Grants, Guid? Approval, IReadOnlyList<ArtifactInfo> Inputs,
        IReadOnlyDictionary<string, NoteInfo> Notes, JsonObject Parameters, string CallSha, IReadOnlyDictionary<Guid, string> LinkTitles,
        IReadOnlyDictionary<Guid, string> AudioLabels);

    /// <param name="running">A step of a task whose lease was just checked: it may finish in a project archived meanwhile
    /// (S6.25 C4 A).</param>
    private Verdict Decide(ActorContext actor, ToolManifest? m, ToolCall call, bool needApproval, bool running = false)
    {
        var none = new Dictionary<string, NoteInfo>();
        Verdict No(LeafError e, string detail, IReadOnlyList<string>? grants = null) =>
            new(new Failure(e, detail), grants ?? [], null, [], none, new JsonObject(), "", new Dictionary<Guid, string>(), new Dictionary<Guid, string>());

        // Step 4 first for the tool itself: only a registered tool, only its registered version.
        if (m is null) return No(LeafErrors.ToolNotRegistered, "tool");
        if (call.ToolVersion != m.Version) return No(LeafErrors.ToolNotRegistered, "version");
        // Step 3, the part nobody can allow: AI shell input and sending anything out (AGENT-01; no switch exists).
        var ops = m.Descriptor.Permissions;
        if (ops.Contains(ToolPermission.Shell)) return No(LeafErrors.ToolPermissionDenied, "shell");
        if (ops.Contains(ToolPermission.ExternalSend)) return No(LeafErrors.ToolPermissionDenied, "external_send");
        if (m.Descriptor.ResourceClass == "network" || !m.Data.LocalOnly) return No(LeafErrors.ToolPermissionDenied, "network");
        // Step 1: who asks.
        if (actor is null || !ActorContext.Create(actor.ActorId, actor.Type, actor.MemberId).Ok) return No(LeafErrors.ActorInvalid, "actor");
        bool writes = ops.Any(p => p is not ToolPermission.Read);
        if (actor.Type == ActorType.Guest && writes) return No(LeafErrors.ToolPermissionDenied, "guest_read_only");
        // Step 2: the project. Something the actor cannot see stays REGISTRY_NOT_FOUND (ADR-0006).
        var need = writes ? Permission.Edit : Permission.Read;
        var project = _reg.Require(actor, call.Project, need, running ? WhenArchived.Allow : WhenArchived.Refuse);
        if (!project.Ok)
            return ReferenceEquals(project.Failure!.Error, LeafErrors.RegistryAccessDenied)
                ? No(LeafErrors.ToolPermissionDenied, "project_" + need.ToString().ToLowerInvariant())
                : No(project.Failure.Error, project.Failure.Detail);
        var grants = GrantsOf(actor, call.Project);

        var parameters = Parameters(call.ParametersJson);
        if (parameters is null) return No(LeafErrors.ToolInputInvalid, "parameters", grants);
        if (LeafJson.SecretField(parameters, "") is { } secret) return No(LeafErrors.ToolInputInvalid, "parameters_secret_field:" + secret, grants);
        var notes = new Dictionary<string, NoteInfo>(StringComparer.Ordinal);
        foreach (var (key, _) in parameters)
            if (!m.Input.Parameters.Any(p => p.Name == key)) return No(LeafErrors.ToolInputInvalid, "parameter:" + key, grants);
        foreach (var p in m.Input.Parameters)
        {
            var value = parameters[p.Name];
            if (value is null)
            {
                if (p.Required) return No(LeafErrors.ToolInputInvalid, "parameter:" + p.Name, grants);
                continue;
            }
            if (!Fits(p, value)) return No(LeafErrors.ToolInputInvalid, "parameter:" + p.Name, grants);
            if (p.Type != ParamType.NoteRef) continue;
            if (!LeafIds.TryParse<NoteId>(value.GetValue<string>(), out var noteId)) return No(LeafErrors.ToolInputInvalid, "parameter:" + p.Name, grants);
            var note = _notes.GetNote(actor, noteId);
            if (!note.Ok) return No(LeafErrors.ToolPermissionDenied, "note_not_visible", grants);
            if (note.Value.ProjectId != call.Project && !Across(actor, call.Project, note.Value.ProjectId))
                return No(LeafErrors.ToolPermissionDenied, "note_other_project", grants);
            notes[p.Name] = note.Value;
        }

        var refs = call.Inputs ?? [];
        if (refs.Count < m.Input.MinArtifacts || refs.Count > m.Input.MaxArtifacts || refs.Distinct().Count() != refs.Count)
            return No(LeafErrors.ToolInputInvalid, "inputs", grants);
        var inputs = new List<ArtifactInfo>();
        foreach (var r in refs)
        {
            if (r is not null && r.StartsWith("source:", StringComparison.Ordinal)) return No(LeafErrors.ToolInputInvalid, "source_input_unsupported", grants);
            if (r is null || !r.StartsWith("artifact:", StringComparison.Ordinal) || !LeafIds.TryParse<ArtifactId>(r["artifact:".Length..], out var id))
                return No(LeafErrors.ToolInputInvalid, "input_ref", grants);
            var a = _art.GetArtifact(actor, id);
            if (!a.Ok) return No(LeafErrors.ToolPermissionDenied, "input_not_visible", grants);
            if (a.Value.ProjectId != call.Project && !Across(actor, call.Project, a.Value.ProjectId))
                return No(LeafErrors.ToolPermissionDenied, "input_other_project", grants);
            if (a.Value.State is not (ArtifactState.Ready or ArtifactState.ReviewRequired or ArtifactState.Approved))
                return No(LeafErrors.ToolInputInvalid, "input_state", grants);
            if (a.Value.Stale) return No(LeafErrors.ToolInputInvalid, "input_stale", grants);
            if (m.Input.ArtifactMediaTypes is { } types && !types.Contains(a.Value.MediaType)) return No(LeafErrors.ToolInputInvalid, "input_media_type", grants);
            inputs.Add(a.Value);
        }

        string sha = CallSha(call, parameters);
        // Step 3, the part a person allows: changing or deleting needs one person's yes to this very call (P4 A).
        Guid? approval = null;
        if (needApproval && ops.Any(p => p is ToolPermission.Modify or ToolPermission.Delete))
        {
            approval = FindApproval(call, sha, running);
            if (approval is null) return No(LeafErrors.ToolApprovalRequired, "approval", grants);
        }
        return new Verdict(null, grants, approval, inputs, notes, parameters, sha, LinkTitles(actor, notes.Values), AudioLabels(actor, notes.Values));
    }

    private Dictionary<Guid, string> LinkTitles(ActorContext actor, IEnumerable<NoteInfo> notes)
    {
        var titles = new Dictionary<Guid, string>();
        foreach (var n in notes)
            foreach (var id in n.Document.Blocks.SelectMany(BlockKinds.NoteLinks).Distinct())
            {
                if (titles.ContainsKey(id)) continue;
                var target = _notes.GetNote(actor, NoteId.FromGuid(id));
                if (target.Ok && target.Value.ProjectId == n.ProjectId) titles[id] = target.Value.Title;
            }
        return titles;
    }

    /// <summary>S6.19 (A8 A): the audio files the notes' audio blocks name, in the note's project and visible to the actor:
    /// file name and length (the header only is read, never the sound). One that cannot be read is its name only; one
    /// that cannot be seen is left out (the export says 〔音訊〕).</summary>
    private Dictionary<Guid, string> AudioLabels(ActorContext actor, IEnumerable<NoteInfo> notes)
    {
        var labels = new Dictionary<Guid, string>();
        foreach (var n in notes)
            foreach (var block in n.Document.Blocks)
            {
                if (AudioText.ArtifactOf(block) is not { } id || labels.ContainsKey(id)) continue;
                var info = _art.GetArtifact(actor, ArtifactId.FromGuid(id));
                if (!info.Ok || info.Value.ProjectId != n.ProjectId) continue;
                long? length = null;
                var open = _art.OpenRead(actor, info.Value.Id);
                if (open.Ok)
                    try
                    {
                        using var s = open.Value;
                        var facts = AudioImport.Probe(s, Path.GetExtension(info.Value.FileName));
                        if (facts.Ok) length = facts.Value.DurationMs;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                labels[id] = AudioText.Label(info.Value.FileName, length);
            }
        return labels;
    }

    private bool Across(ActorContext actor, ProjectId from, ProjectId to)
    {
        var r = _reg.CanReadAcross(actor, from, to);
        return r.Ok && r.Value;
    }

    private static JsonObject? Parameters(string? json)
    {
        if (json is null) return new JsonObject();
        if (Encoding.UTF8.GetByteCount(json) > MaxParameterBytes) return null;
        try { return JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 16 }) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static bool Fits(ParamField p, JsonNode value)
    {
        if (value is not JsonValue v) return false;
        switch (p.Type)
        {
            case ParamType.Bool:
                return v.TryGetValue<bool>(out _);
            case ParamType.Int:
                return v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<long>(out long n) && n >= p.Min && n <= p.Max;
            default:
                if (v.GetValueKind() != JsonValueKind.String || !v.TryGetValue<string>(out var s)) return false;
                if (s.Length == 0 || s.Length > p.MaxLength || s.Any(char.IsControl)) return false;
                return p.Type != ParamType.Enum || p.Values!.Contains(s);
        }
    }

    /// <summary>The hash an approval is bound to: the project, the tool and version, the inputs in order and the
    /// parameters with their keys sorted.</summary>
    internal static string CallSha(ToolCall call, JsonObject parameters)
    {
        var o = new JsonObject
        {
            ["project"] = LeafIds.Format(call.Project),
            ["tool"] = call.ToolId,
            ["version"] = call.ToolVersion,
            ["inputs"] = new JsonArray([.. (call.Inputs ?? []).Select(x => (JsonNode?)JsonValue.Create(x))]),
            ["parameters"] = Leaf.Search.CacheKey.Canonical(parameters),
        };
        return Sha(o.ToJsonString());
    }

    internal static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>An unused, unexpired approval of this call by a person who still has Edit on the project.</summary>
    private Guid? FindApproval(ToolCall call, string sha, bool running)
    {
        var now = _reg.Clock.GetUtcNow();
        var rows = _reg.Reading(() => Result<List<string?[]>>.Success(Db.Query(
            "SELECT id, approved_by, expires_at FROM tool_approvals WHERE call_sha = ? AND project_id = ? AND used_at IS NULL ORDER BY created_at",
            sha, LeafIds.Format(call.Project))));
        if (!rows.Ok) return null;
        foreach (var r in rows.Value)
        {
            if (ProjectRegistry.ParseStampOf(r[2]!) <= now) continue;
            if (!ActorContext.IsActorId(r[1])) continue;
            if (!_reg.Require(new ActorContext(r[1]!, ActorType.User), call.Project, Permission.Edit, running ? WhenArchived.Allow : WhenArchived.Refuse).Ok) continue;
            return Guid.Parse(r[0]!);
        }
        return null;
    }

    /// <summary>The grants the actor works under on the project (and the projects above it): not revoked, not expired.
    /// A person works under membership, which has no grant ID.</summary>
    private IReadOnlyList<string> GrantsOf(ActorContext actor, ProjectId project)
    {
        if (actor.Type == ActorType.User) return [];
        var now = _reg.Clock.GetUtcNow();
        var rows = _reg.Reading(() => Result<List<string?[]>>.Success(Db.Query(
            "WITH RECURSIVE up(id) AS (SELECT ? UNION SELECT p.parent_project_id FROM projects p JOIN up ON p.id = up.id WHERE p.parent_project_id IS NOT NULL) " +
            "SELECT id, expires_at FROM project_grants WHERE actor_type = ? AND actor_id = ? AND revoked_at IS NULL AND project_id IN (SELECT id FROM up) ORDER BY id",
            LeafIds.Format(project), TypeText(actor.Type), actor.ActorId)));
        return rows.Ok ? [.. rows.Value.Where(r => ProjectRegistry.ParseStampOf(r[1]!) > now).Select(r => r[0]!)] : [];
    }

    internal static string TypeText(ActorType t) => t switch
    {
        ActorType.User => "user",
        ActorType.Agent => "agent",
        ActorType.ServiceWorker => "service_worker",
        _ => "guest",
    };

    internal static ActorType ParseType(string? t) => t switch
    {
        "user" => ActorType.User,
        "agent" => ActorType.Agent,
        "service_worker" => ActorType.ServiceWorker,
        _ => ActorType.Guest,
    };

    internal static string OpText(ToolPermission p) => p switch
    {
        ToolPermission.Read => "read",
        ToolPermission.Create => "create",
        ToolPermission.WriteNew => "write_new",
        ToolPermission.Modify => "modify",
        ToolPermission.Delete => "delete",
        ToolPermission.Shell => "shell",
        _ => "external_send",
    };

    private static string Int(long n) => n.ToString(CultureInfo.InvariantCulture);
}
