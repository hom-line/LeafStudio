using System.Globalization;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Blocks;

public sealed partial class NoteStore
{
    /// <summary>A failure inside a write: thrown so the whole transaction is rolled back, turned back into a
    /// <see cref="Failure"/> by <see cref="Write{T}"/>. It never leaves this class.</summary>
    private sealed class Abort(Failure failure) : Exception(failure.ToString())
    {
        public Failure Failure { get; } = failure;
        public Abort(LeafError error, string detail) : this(new Failure(error, detail)) { }
    }

    private sealed record NoteRow(NoteId Id, ProjectId Project, string Title, Lifecycle Lifecycle, int Revision, string? GeneratedBy,
        string? ExpiresAt, bool Archived);

    private const string Cols = "id, project_id, title, lifecycle, revision, generated_by, expires_at, archived_at";

    private Sqlite Db => _reg.Connection;

    private Result<T> Write<T>(Func<Result<T>> body)
    {
        try { return _reg.Writing(body); }
        catch (Abort a) { return Result<T>.Fail(a.Failure); }
    }

    private Result<T> Read<T>(Func<Result<T>> body)
    {
        try { return _reg.Reading(body); }
        catch (Abort a) { return Result<T>.Fail(a.Failure); }
    }

    // ------------------------------------------------------------------ who may

    private void Need(ActorContext actor, ProjectId project, Permission need)
    {
        var r = _reg.Require(actor, project, need);
        if (!r.Ok) throw new Abort(r.Failure!);
    }

    /// <summary>The note, if the actor has <paramref name="need"/> on its project; one it cannot see is
    /// REGISTRY_NOT_FOUND, like a note that does not exist.</summary>
    private NoteRow Visible(ActorContext actor, NoteId id, Permission need)
    {
        var row = Load(id) ?? throw new Abort(LeafErrors.RegistryNotFound, "note");
        var r = _reg.Require(actor, row.Project, need);
        if (!r.Ok) throw new Abort(r.Failure!.Error == LeafErrors.RegistryAccessDenied || r.Failure.Error == LeafErrors.ProjectArchived ? r.Failure : new Failure(LeafErrors.RegistryNotFound, "note"));
        return row;
    }

    /// <summary>NOTE-05: a pinned or project-knowledge note is changed only by a person; an archived note not at all.</summary>
    private static void Changeable(ActorContext actor, NoteRow row)
    {
        if (row.Archived) throw new Abort(LeafErrors.NoteLifecycleDenied, "archived");
        if (Protected(row.Lifecycle) && actor.Type != ActorType.User) throw new Abort(LeafErrors.NoteLifecycleDenied, "only_users");
    }

    private static void OnlyUsers(ActorContext? actor)
    {
        if (actor is null || !ActorContext.IsActorId(actor.ActorId)) throw new Abort(LeafErrors.ActorInvalid, "actor");
        if (actor.Type != ActorType.User) throw new Abort(LeafErrors.NoteLifecycleDenied, "only_users");
    }

    private static bool Protected(Lifecycle l) => l is Lifecycle.Pinned or Lifecycle.ProjectKnowledge;

    private static bool BadTitle(string? title) =>
        title is null || title.Trim().Length == 0 || title.Length > MaxTitle || title.Any(char.IsControl);

    private void CheckLifeFields(Lifecycle lifecycle, DateTimeOffset? expiresAt, string? generatedBy)
    {
        if (generatedBy is not null && !GeneratorPattern().IsMatch(generatedBy)) throw new Abort(LeafErrors.NoteLifecycleDenied, "generated_by");
        if (lifecycle == Lifecycle.GeneratedDraft && generatedBy is null) throw new Abort(LeafErrors.NoteLifecycleDenied, "generated_by");
        if (lifecycle == Lifecycle.Temp)
        {
            var now = _reg.Clock.GetUtcNow();
            if (expiresAt is not { } e || e <= now || e > now + MaxTempLife) throw new Abort(LeafErrors.NoteLifecycleDenied, "expires_at");
        }
        else if (expiresAt is not null) throw new Abort(LeafErrors.NoteLifecycleDenied, "expires_at");
    }

    private static string Reason(string? reason)
    {
        string r = (reason ?? "").Trim();
        if (r.Length > 200 || r.Any(char.IsControl)) throw new Abort(LeafErrors.BlockInvalid, "reason");
        return r;
    }

    // ------------------------------------------------------------------ versions

    /// <summary>Writes <paramref name="document"/> as the version after <paramref name="row"/>'s, with a compare-and-swap
    /// on the note's revision. The same content as the current version writes nothing.</summary>
    private NoteRow Save(ActorContext actor, NoteRow row, BlockDocument document, BlockDocument[] baselines, string? proposedBy, string reason)
    {
        var blocks = baselines.SelectMany(baseline => baseline.Blocks).ToArray();
        string json = CheckDocument(actor, row.Project, row.Id, document, RawBlocks(blocks), LinkIds(blocks));
        string current = Db.Scalar("SELECT document_sha256 FROM note_revisions WHERE note_id = ? AND number = ?", Id(row.Id), row.Revision)!;
        if (current == DocumentJson.Sha256(json)) return row;
        int next = row.Revision + 1;
        int changed = Db.Execute("UPDATE notes SET revision = ?, updated_at = ? WHERE id = ? AND revision = ?", next, _reg.NowStamp(), Id(row.Id), row.Revision);
        if (changed == 0) throw new Abort(LeafErrors.RevisionConflict, "changed");
        AddRevision(row.Id, next, json, document, actor, proposedBy, reason);
        return Load(row.Id)!;
    }

    private void AddRevision(NoteId id, int number, string json, BlockDocument document, ActorContext author, string? proposedBy, string reason)
    {
        Db.Execute("INSERT INTO note_revisions (id, note_id, number, document_json, document_sha256, author_id, author_type, proposed_by, reason, created_at) " +
                   "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
            Guid.CreateVersion7().ToString("D"), Id(id), number, json, DocumentJson.Sha256(json), author.ActorId, TypeText(author.Type), proposedBy, reason, _reg.NowStamp());
        foreach (var (kind, rid) in document.Blocks.SelectMany(BlockKinds.References)
                     .Concat(document.Blocks.SelectMany(BlockKinds.NoteLinks).Select(note => ("note", note))).Distinct())
            Db.Execute("INSERT INTO note_refs (note_id, revision_number, kind, ref_id) VALUES (?, ?, ?, ?)", Id(id), number, kind, rid.ToString("D"));
    }

    private BlockDocument Document(NoteId id, int number)
    {
        string? json = Db.Scalar("SELECT document_json FROM note_revisions WHERE note_id = ? AND number = ?", Id(id), number);
        if (json is null) throw new Abort(LeafErrors.RegistryNotFound, "revision");
        var doc = DocumentJson.Read(json);
        return doc.Ok ? doc.Value : throw new Abort(doc.Failure!);
    }

    /// <summary>The unknown blocks of a version, exactly as stored: the only unknown blocks a save may carry.</summary>
    private static HashSet<string> RawBlocks(IEnumerable<NoteBlock> blocks) =>
        new(blocks.Where(b => b.IsUnknown).Select(b => b.Raw!), StringComparer.Ordinal);

    private static HashSet<Guid> LinkIds(IEnumerable<NoteBlock> blocks) =>
        new(blocks.SelectMany(BlockKinds.NoteLinks));

    /// <summary>The block IDs of <paramref name="b"/> that keep their order relative to <paramref name="a"/> (a longest
    /// common subsequence); the others moved.</summary>
    private static HashSet<Guid> Lcs(IReadOnlyList<Guid> a, IReadOnlyList<Guid> b)
    {
        var len = new int[a.Count + 1, b.Count + 1];
        for (int i = a.Count - 1; i >= 0; i--)
            for (int j = b.Count - 1; j >= 0; j--)
                len[i, j] = a[i] == b[j] ? len[i + 1, j + 1] + 1 : Math.Max(len[i + 1, j], len[i, j + 1]);
        var keep = new HashSet<Guid>();
        for (int i = 0, j = 0; i < a.Count && j < b.Count;)
        {
            if (a[i] == b[j]) { keep.Add(a[i]); i++; j++; }
            else if (len[i + 1, j] >= len[i, j + 1]) i++;
            else j++;
        }
        return keep;
    }

    // ------------------------------------------------------------------ proposals

    private void Decide(Guid proposal, ActorContext user, string state) =>
        Db.Execute("UPDATE note_proposals SET state = ?, decided_by = ?, decided_at = ? WHERE id = ? AND state = 'open'",
            state, user.ActorId, _reg.NowStamp(), proposal.ToString("D"));

    private ProposalInfo? LoadProposal(Guid id)
    {
        var rows = Db.Query("SELECT id, note_id, base_number, proposed_by, state, decided_by, document_json FROM note_proposals WHERE id = ?", id.ToString("D"));
        if (rows.Count == 0) return null;
        var r = rows[0];
        var doc = DocumentJson.Read(r[6]!);
        if (!doc.Ok) throw new Abort(doc.Failure!);
        var state = r[4] switch { "accepted" => ProposalState.Accepted, "rejected" => ProposalState.Rejected, _ => ProposalState.Open };
        return new ProposalInfo(Guid.Parse(r[0]!), ParseNote(r[1]), Int(r[2]), r[3]!, state, r[5], doc.Value);
    }

    // ------------------------------------------------------------------ rows

    private NoteRow? Load(NoteId id)
    {
        var rows = Db.Query($"SELECT {Cols} FROM notes WHERE id = ?", Id(id));
        return rows.Count == 0 ? null : ToRow(rows[0]);
    }

    private static NoteRow ToRow(string?[] r)
    {
        LeafIds.TryParse<ProjectId>(r[1], out var project);
        return new NoteRow(ParseNote(r[0]), project, r[2]!, ParseLife(r[3]!), Int(r[4]), r[5], r[6], r[7] is not null);
    }

    private NoteInfo Info(NoteRow row) =>
        new(row.Id, row.Project, row.Title, row.Lifecycle, row.Revision, row.GeneratedBy,
            row.ExpiresAt is null ? null : ProjectRegistry.ParseStampOf(row.ExpiresAt), row.Archived, Document(row.Id, row.Revision));

    private static string Id<T>(T id) where T : struct, ILeafId<T> => LeafIds.Format(id);

    private static NoteId ParseNote(string? text) => LeafIds.TryParse<NoteId>(text, out var id) ? id : default;

    private static int Int(string? text) => int.Parse(text ?? "0", CultureInfo.InvariantCulture);

    internal static string LifeText(Lifecycle l) => l switch
    {
        Lifecycle.Pinned => "pinned",
        Lifecycle.GeneratedDraft => "generated_draft",
        Lifecycle.Temp => "temp",
        Lifecycle.Cache => "cache",
        Lifecycle.TaskMemory => "task_memory",
        Lifecycle.Evidence => "evidence",
        _ => "project_knowledge",
    };

    private static Lifecycle ParseLife(string text) => text switch
    {
        "pinned" => Lifecycle.Pinned,
        "generated_draft" => Lifecycle.GeneratedDraft,
        "temp" => Lifecycle.Temp,
        "cache" => Lifecycle.Cache,
        "task_memory" => Lifecycle.TaskMemory,
        "evidence" => Lifecycle.Evidence,
        _ => Lifecycle.ProjectKnowledge,
    };

    private static string TypeText(ActorType t) => t switch
    {
        ActorType.User => "user",
        ActorType.Agent => "agent",
        ActorType.ServiceWorker => "service_worker",
        _ => "guest",
    };

    private static ActorType ParseType(string text) => text switch
    {
        "user" => ActorType.User,
        "agent" => ActorType.Agent,
        "service_worker" => ActorType.ServiceWorker,
        _ => ActorType.Guest,
    };
}
