using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tasks;

namespace Leaf.Blocks;

/// <summary>S6.5 (V5.5 sections 6 and 7, F5): block notes in the project registry's database (schema version 4).
/// <list type="bullet">
/// <item>Every save is a whole new version (ADR-0015): a save from an old version is REVISION_CONFLICT and writes
/// nothing; versions are never changed or deleted.</item>
/// <item>Pinned and project-knowledge notes are changed only by a person; an agent proposes, a person accepts
/// (NOTE-05).</item>
/// <item>Only a rebuildable cache note is ever deleted (NOTE-06); an expired temp note is archived (ADR-0016).</item>
/// <item>Every artifact, source and task a block refers to must be in the note's project and visible to the actor;
/// media are artifacts, never content inside the note (ADR-0014).</item>
/// </list>
/// It writes no files. Not for use from two threads at once (one registry connection).</summary>
public sealed partial class NoteStore
{
    public const int MaxTitle = 200;
    public const int MaxSvgBytes = 4 << 20;
    public static readonly TimeSpan MaxTempLife = TimeSpan.FromDays(366);

    private readonly ProjectRegistry _reg;
    private readonly ArtifactStore _art;
    private readonly TaskStore _tasks;

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}$")]
    private static partial Regex GeneratorPattern();

    private NoteStore(ProjectRegistry registry, ArtifactStore artifacts, TaskStore tasks)
    {
        _reg = registry;
        _art = artifacts;
        _tasks = tasks;
    }

    /// <summary>The note store on <paramref name="registry"/>; the artifact and task stores must be on the same one.</summary>
    public static Result<NoteStore> Create(ProjectRegistry registry, ArtifactStore artifacts, TaskStore tasks) =>
        registry is null || artifacts is null || tasks is null
            ? Result<NoteStore>.Fail(LeafErrors.BlockInvalid, "store")
            : Result<NoteStore>.Success(new NoteStore(registry, artifacts, tasks));

    // ------------------------------------------------------------------ notes

    /// <summary>Edit. A pinned or project-knowledge note only by a person. A temp note needs an end date (at most a
    /// year away); a generated draft names its generator. The document is version 1. <paramref name="newId"/>: the ID of
    /// the new note, when the caller has written it down before (S6.35).</summary>
    public Result<NoteInfo> CreateNote(ActorContext actor, ProjectId project, string title, Lifecycle lifecycle, BlockDocument document,
        DateTimeOffset? expiresAt = null, string? generatedBy = null, NoteId? newId = null) => Write(() =>
    {
        Need(actor, project, Permission.Edit);
        if (!Enum.IsDefined(lifecycle)) throw new Abort(LeafErrors.NoteLifecycleDenied, "lifecycle");
        if (Protected(lifecycle) && actor.Type != ActorType.User) throw new Abort(LeafErrors.NoteLifecycleDenied, "only_users");
        if (BadTitle(title)) throw new Abort(LeafErrors.NameInvalid, "title");
        CheckLifeFields(lifecycle, expiresAt, generatedBy);
        var id = newId ?? LeafIds.New<NoteId>();
        string json = CheckDocument(actor, project, id, document, [], []);
        string now = _reg.NowStamp();
        Db.Execute("INSERT INTO notes (id, project_id, title, lifecycle, revision, generated_by, expires_at, created_by, created_at, updated_at) " +
                   "VALUES (?, ?, ?, ?, 1, ?, ?, ?, ?, ?)",
            Id(id), Id(project), title, LifeText(lifecycle), generatedBy, expiresAt is { } e ? ProjectRegistry.StampOf(e) : null, actor.ActorId, now, now);
        AddRevision(id, 1, json, document, actor, null, "created");
        return Result<NoteInfo>.Success(Info(Load(id)!));
    });

    public Result<NoteInfo> GetNote(ActorContext actor, NoteId id) => Read(() => Result<NoteInfo>.Success(Info(Visible(actor, id, Permission.Read))));

    /// <summary>Read. Current unarchived notes linking to the requested note, ordered by title and ID.</summary>
    public Result<IReadOnlyList<BacklinkInfo>> Backlinks(ActorContext actor, NoteId note) => Read(() =>
    {
        var target = Visible(actor, note, Permission.Read);
        // Only notes in the target's project can link to it. Visible already checked access to that project.
        var rows = Db.Query("SELECT n.id, n.title, n.lifecycle, n.revision " +
            "FROM note_refs r JOIN notes n ON n.id = r.note_id AND n.revision = r.revision_number " +
            "WHERE r.kind = 'note' AND r.ref_id = ? AND n.project_id = ? AND n.id <> ? AND n.archived_at IS NULL",
            Id(note), Id(target.Project), Id(note));
        return Result<IReadOnlyList<BacklinkInfo>>.Success(rows
            .Select(r => new BacklinkInfo(ParseNote(r[0]), r[1]!, ParseLife(r[2]!), Int(r[3])))
            .OrderBy(r => r.Title, StringComparer.Ordinal).ThenBy(r => r.Note.Value).ToList());
    });

    /// <summary>Edit. Update a changeable note's title without recording a document revision.</summary>
    public Result<NoteInfo> RenameNote(ActorContext actor, NoteId id, string title) => Write(() =>
    {
        if (BadTitle(title)) throw new Abort(LeafErrors.NameInvalid, "title");
        var row = Visible(actor, id, Permission.Edit);
        Changeable(actor, row);
        if (row.Title != title)
        {
            Db.Execute("UPDATE notes SET title = ?, updated_at = ? WHERE id = ?", title, _reg.NowStamp(), Id(id));
            row = row with { Title = title };
        }
        return Result<NoteInfo>.Success(Info(row));
    });

    /// <summary>Read. The project's notes, oldest first; archived ones only when asked.</summary>
    public Result<IReadOnlyList<NoteInfo>> ListNotes(ActorContext actor, ProjectId project, bool includeArchived = false) => Read(() =>
    {
        Need(actor, project, Permission.Read);
        var rows = Db.Query($"SELECT {Cols} FROM notes WHERE project_id = ?{(includeArchived ? "" : " AND archived_at IS NULL")} ORDER BY created_at, id", Id(project))
            .Select(ToRow).ToList();
        return Result<IReadOnlyList<NoteInfo>>.Success(rows.Select(Info).ToList());
    });

    // ------------------------------------------------------------------ versions (B6 A)

    /// <summary>Edit. Saves <paramref name="document"/> as the next version, if <paramref name="baseRevision"/> is the
    /// current one (otherwise REVISION_CONFLICT and nothing is written). A pinned or project-knowledge note only by a
    /// person (others propose). The same content as the current version is no new version.</summary>
    public Result<NoteInfo> SaveRevision(ActorContext actor, NoteId id, int baseRevision, BlockDocument document, string reason = "") => Write(() =>
    {
        var row = Visible(actor, id, Permission.Edit);
        Changeable(actor, row);
        if (row.Revision != baseRevision) throw new Abort(LeafErrors.RevisionConflict, "current " + row.Revision.ToString(CultureInfo.InvariantCulture));
        return Result<NoteInfo>.Success(Info(Save(actor, row, document, [Document(id, row.Revision)], null, Reason(reason))));
    });

    /// <summary>Edit. Going back is a new version with the old content; nothing after it is removed.</summary>
    public Result<NoteInfo> RestoreRevision(ActorContext actor, NoteId id, int number, int baseRevision) => Write(() =>
    {
        var row = Visible(actor, id, Permission.Edit);
        Changeable(actor, row);
        if (row.Revision != baseRevision) throw new Abort(LeafErrors.RevisionConflict, "current " + row.Revision.ToString(CultureInfo.InvariantCulture));
        var old = Document(row.Id, number);
        return Result<NoteInfo>.Success(Info(Save(actor, row, old, [Document(id, row.Revision), old], null, "restore " + number.ToString(CultureInfo.InvariantCulture))));
    });

    public Result<BlockDocument> GetRevision(ActorContext actor, NoteId id, int number) => Read(() =>
    {
        var row = Visible(actor, id, Permission.Read);
        return Result<BlockDocument>.Success(Document(row.Id, number));
    });

    public Result<IReadOnlyList<RevisionInfo>> ListRevisions(ActorContext actor, NoteId id) => Read(() =>
    {
        Visible(actor, id, Permission.Read);
        var list = Db.Query("SELECT number, author_id, author_type, proposed_by, reason, document_sha256, created_at FROM note_revisions WHERE note_id = ? ORDER BY number", Id(id))
            .Select(r => new RevisionInfo(Int(r[0]), r[1]!, ParseType(r[2]!), r[3], r[4]!, r[5]!, ProjectRegistry.ParseStampOf(r[6]!))).ToList();
        return Result<IReadOnlyList<RevisionInfo>>.Success(list);
    });

    /// <summary>Read. What changed from version <paramref name="from"/> to <paramref name="to"/>, by block ID: added,
    /// removed, changed (its JSON differs), moved (its order among the kept blocks changed).</summary>
    public Result<IReadOnlyList<BlockChange>> CompareRevisions(ActorContext actor, NoteId id, int from, int to) => Read(() =>
    {
        var row = Visible(actor, id, Permission.Read);
        var a = Document(row.Id, from).Blocks;
        var b = Document(row.Id, to).Blocks;
        var before = a.ToDictionary(x => x.Id);
        var after = b.ToDictionary(x => x.Id);
        var changes = new List<BlockChange>();
        foreach (var x in b) if (!before.ContainsKey(x.Id)) changes.Add(new BlockChange(x.Id, ChangeKind.Added));
        foreach (var x in a) if (!after.ContainsKey(x.Id)) changes.Add(new BlockChange(x.Id, ChangeKind.Removed));
        foreach (var x in b)
            if (before.TryGetValue(x.Id, out var old) && DocumentJson.BlockJson(old) != DocumentJson.BlockJson(x))
                changes.Add(new BlockChange(x.Id, ChangeKind.Changed));
        var keptA = a.Where(x => after.ContainsKey(x.Id)).Select(x => x.Id).ToList();
        var keptB = b.Where(x => before.ContainsKey(x.Id)).Select(x => x.Id).ToList();
        var stay = Lcs(keptA, keptB);
        foreach (var x in keptB) if (!stay.Contains(x)) changes.Add(new BlockChange(x, ChangeKind.Moved));
        return Result<IReadOnlyList<BlockChange>>.Success(changes);
    });

    // ------------------------------------------------------------------ proposals (NOTE-05)

    /// <summary>Edit. A candidate version of the note (any lifecycle; for a pinned or project-knowledge note it is the
    /// only way an agent changes it). The note itself does not change.</summary>
    public Result<ProposalInfo> Propose(ActorContext actor, NoteId id, int baseRevision, BlockDocument document, Guid? newId = null) => Write(() =>
    {
        var row = Visible(actor, id, Permission.Edit);
        if (row.Archived) throw new Abort(LeafErrors.NoteLifecycleDenied, "archived");
        if (baseRevision < 1 || baseRevision > row.Revision) throw new Abort(LeafErrors.RevisionConflict, "base");
        var baseline = Document(id, baseRevision).Blocks;
        string json = CheckDocument(actor, row.Project, id, document, RawBlocks(baseline), LinkIds(baseline), proposal: true);
        var pid = newId ?? Guid.CreateVersion7();
        Db.Execute("INSERT INTO note_proposals (id, note_id, base_number, document_json, document_sha256, proposed_by, proposed_by_type, state, created_at) " +
                   "VALUES (?, ?, ?, ?, ?, ?, ?, 'open', ?)",
            pid.ToString("D"), Id(id), baseRevision, json, DocumentJson.Sha256(json), actor.ActorId, TypeText(actor.Type), _reg.NowStamp());
        return Result<ProposalInfo>.Success(LoadProposal(pid)!);
    });

    public Result<IReadOnlyList<ProposalInfo>> ListProposals(ActorContext actor, NoteId id) => Read(() =>
    {
        Visible(actor, id, Permission.Read);
        var ids = Db.Query("SELECT id FROM note_proposals WHERE note_id = ? ORDER BY created_at, id", Id(id)).Select(r => Guid.Parse(r[0]!)).ToList();
        return Result<IReadOnlyList<ProposalInfo>>.Success(ids.Select(p => LoadProposal(p)!).ToList());
    });

    /// <summary>Only a person with Edit. The proposal becomes the next version (its author is the person, the
    /// proposer is recorded), if the note is still at the version it was based on; otherwise REVISION_CONFLICT and the
    /// proposal stays open.</summary>
    public Result<NoteInfo> AcceptProposal(ActorContext user, Guid proposal) => Write(() =>
    {
        OnlyUsers(user);
        var p = LoadProposal(proposal) ?? throw new Abort(LeafErrors.RegistryNotFound, "proposal");
        var row = Visible(user, p.NoteId, Permission.Edit);
        if (p.State != ProposalState.Open) throw new Abort(LeafErrors.ProposalState, "decided");
        if (row.Archived) throw new Abort(LeafErrors.NoteLifecycleDenied, "archived");
        if (p.BaseRevision != row.Revision) throw new Abort(LeafErrors.RevisionConflict, "current " + row.Revision.ToString(CultureInfo.InvariantCulture));
        var after = Save(user, row, p.Document, [Document(row.Id, row.Revision)], p.ProposedBy, "proposal " + proposal.ToString("D"));
        Decide(proposal, user, "accepted");
        return Result<NoteInfo>.Success(Info(after));
    });

    /// <summary>Only a person with Edit: the proposal is closed and the note does not change.</summary>
    public Result<ProposalInfo> RejectProposal(ActorContext user, Guid proposal) => Write(() =>
    {
        OnlyUsers(user);
        var p = LoadProposal(proposal) ?? throw new Abort(LeafErrors.RegistryNotFound, "proposal");
        Visible(user, p.NoteId, Permission.Edit);
        if (p.State != ProposalState.Open) throw new Abort(LeafErrors.ProposalState, "decided");
        Decide(proposal, user, "rejected");
        return Result<ProposalInfo>.Success(LoadProposal(proposal)!);
    });

    /// <summary>S6.35 (Q5 A). Edit, and only who proposed it: an open proposal is taken back (closed as rejected, decided by
    /// its proposer). The note does not change.</summary>
    public Result<ProposalInfo> WithdrawProposal(ActorContext actor, Guid proposal) => Write(() =>
    {
        var p = LoadProposal(proposal) ?? throw new Abort(LeafErrors.RegistryNotFound, "proposal");
        Visible(actor, p.NoteId, Permission.Edit);
        if (Db.Scalar("SELECT 1 FROM note_proposals WHERE id = ? AND proposed_by = ? AND proposed_by_type = ?", proposal.ToString("D"), actor.ActorId, TypeText(actor.Type)) is null)
            throw new Abort(LeafErrors.RegistryAccessDenied, "proposer");
        if (p.State != ProposalState.Open) throw new Abort(LeafErrors.ProposalState, "decided");
        Decide(proposal, actor, "rejected");
        return Result<ProposalInfo>.Success(LoadProposal(proposal)!);
    });

    /// <summary>S6.35 (Q3, Q5 A). Edit: a generated draft is archived (out of the lists, kept with every version). A person any;
    /// others only their own, while nothing about it was changed (its text, its title, or taken back by a person).</summary>
    public Result<NoteInfo> ArchiveDraft(ActorContext actor, NoteId id) => Write(() =>
    {
        var row = Visible(actor, id, Permission.Edit);
        if (row.Lifecycle != Lifecycle.GeneratedDraft) throw new Abort(LeafErrors.NoteLifecycleDenied, "not_a_draft");
        if (row.Archived) throw new Abort(LeafErrors.NoteLifecycleDenied, "archived");
        if (actor.Type != ActorType.User && (row.Revision != 1
            || Db.Scalar("SELECT 1 FROM notes n JOIN note_revisions r ON r.note_id = n.id AND r.number = 1 WHERE n.id = ? AND r.author_id = ? AND r.author_type = ? " +
                         "AND n.updated_at = n.created_at", Id(id), actor.ActorId, TypeText(actor.Type)) is null))
            throw new Abort(LeafErrors.NoteLifecycleDenied, "only_own");
        string now = _reg.NowStamp();
        Db.Execute("UPDATE notes SET archived_at = ?, updated_at = ? WHERE id = ?", now, now, Id(id));
        return Result<NoteInfo>.Success(Info(Load(id)!));
    });

    /// <summary>S6.35 (Q4 A). Only a person with Edit: an archived draft is back in the lists.</summary>
    public Result<NoteInfo> RestoreDraft(ActorContext user, NoteId id) => Write(() =>
    {
        OnlyUsers(user);
        var row = Visible(user, id, Permission.Edit);
        if (row.Lifecycle != Lifecycle.GeneratedDraft || !row.Archived) throw new Abort(LeafErrors.NoteLifecycleDenied, "not_a_draft");
        Db.Execute("UPDATE notes SET archived_at = NULL, updated_at = ? WHERE id = ?", _reg.NowStamp(), Id(id));
        return Result<NoteInfo>.Success(Info(Load(id)!));
    });

    // ------------------------------------------------------------------ lifecycles (B7 A)

    /// <summary>Edit. Into or out of pinned or project knowledge, and out of a generated draft, only by a person. A cache note stays a cache note
    /// and nothing becomes one (so clearing caches can never reach a person's note). Temp needs an end date; a
    /// generated draft names its generator.</summary>
    public Result<NoteInfo> SetLifecycle(ActorContext actor, NoteId id, Lifecycle to, DateTimeOffset? expiresAt = null, string? generatedBy = null) => Write(() =>
    {
        var row = Visible(actor, id, Permission.Edit);
        if (!Enum.IsDefined(to)) throw new Abort(LeafErrors.NoteLifecycleDenied, "lifecycle");
        bool promotion = row.Lifecycle == Lifecycle.GeneratedDraft && to != Lifecycle.GeneratedDraft;
        if ((Protected(to) || Protected(row.Lifecycle) || promotion) && actor.Type != ActorType.User) throw new Abort(LeafErrors.NoteLifecycleDenied, "only_users");
        if ((to == Lifecycle.Cache) != (row.Lifecycle == Lifecycle.Cache)) throw new Abort(LeafErrors.NoteLifecycleDenied, "cache");
        if (row.Archived) throw new Abort(LeafErrors.NoteLifecycleDenied, "archived");
        string? generator = generatedBy ?? row.GeneratedBy;
        CheckLifeFields(to, to == Lifecycle.Temp ? expiresAt : null, to == Lifecycle.GeneratedDraft ? generator : generatedBy);
        Db.Execute("UPDATE notes SET lifecycle = ?, expires_at = ?, generated_by = ?, updated_at = ? WHERE id = ?",
            LifeText(to), to == Lifecycle.Temp ? ProjectRegistry.StampOf(expiresAt!.Value) : null, generator, _reg.NowStamp(), Id(id));
        return Result<NoteInfo>.Success(Info(Load(id)!));
    });

    /// <summary>The owner of every workspace: temp notes past their end date are archived (hidden from lists, kept
    /// with every version). Nothing is deleted.</summary>
    public Result<ArchiveReport> ArchiveExpired(ActorContext actor) => Write(() =>
    {
        if (!_reg.OwnsEveryWorkspace(actor)) throw new Abort(LeafErrors.RegistryAccessDenied, "owner");
        string now = _reg.NowStamp();
        var ids = Db.Query("SELECT id FROM notes WHERE lifecycle = 'temp' AND archived_at IS NULL AND expires_at < ? ORDER BY created_at, id", now)
            .Select(r => ParseNote(r[0])).ToList();
        foreach (var n in ids) Db.Execute("UPDATE notes SET archived_at = ?, updated_at = ? WHERE id = ?", now, now, Id(n));
        return Result<ArchiveReport>.Success(new ArchiveReport(ids));
    });

    /// <summary>The owner of every workspace: deletes every cache note (it can be rebuilt). The database refuses to
    /// delete any other kind of note (triggers), so a person's notes, drafts, temp notes and evidence stay.</summary>
    public Result<PurgeReport> PurgeCache(ActorContext actor) => Write(() =>
    {
        if (!_reg.OwnsEveryWorkspace(actor)) throw new Abort(LeafErrors.RegistryAccessDenied, "owner");
        var ids = Db.Query("SELECT id FROM notes WHERE lifecycle = 'cache' ORDER BY created_at, id").Select(r => ParseNote(r[0])).ToList();
        foreach (var n in ids)
        {
            Db.Execute("DELETE FROM note_refs WHERE note_id = ?", Id(n));
            Db.Execute("DELETE FROM note_proposals WHERE note_id = ?", Id(n));
            Db.Execute("DELETE FROM note_revisions WHERE note_id = ?", Id(n));
            Db.Execute("DELETE FROM notes WHERE id = ? AND lifecycle = 'cache'", Id(n));
        }
        return Result<PurgeReport>.Success(new PurgeReport(ids));
    });

    // ------------------------------------------------------------------ references, read live

    /// <summary>Read. Each task card of the current version with the task's state now (from the task store; a card
    /// never stores a state of its own: TASK-01). Tasks the actor cannot see are left out.</summary>
    public Result<IReadOnlyList<(Guid BlockId, TaskInfo Task)>> ResolveTaskCards(ActorContext actor, NoteId id)
    {
        var note = GetNote(actor, id);
        if (!note.Ok) return Result<IReadOnlyList<(Guid, TaskInfo)>>.Fail(note.Failure!);
        var list = new List<(Guid, TaskInfo)>();
        foreach (var b in note.Value.Document.Blocks.Where(b => b.Kind == "task_card" && !b.IsUnknown))
            foreach (var (kind, rid) in BlockKinds.References(b))
                if (kind == "task" && _tasks.GetTask(actor, TaskId.FromGuid(rid)) is { Ok: true } t) list.Add((b.Id, t.Value));
        return Result<IReadOnlyList<(Guid, TaskInfo)>>.Success(list);
    }

    /// <summary>Read. Every artifact the current version refers to is opened and its hash checked again (B7 A:
    /// evidence); the ones missing, changed or no longer visible are listed.</summary>
    public Result<IReadOnlyList<BrokenReference>> VerifyReferences(ActorContext actor, NoteId id)
    {
        var note = GetNote(actor, id);
        if (!note.Ok) return Result<IReadOnlyList<BrokenReference>>.Fail(note.Failure!);
        var broken = new List<BrokenReference>();
        foreach (var b in note.Value.Document.Blocks)
            foreach (var (kind, rid) in BlockKinds.References(b))
            {
                if (kind != "artifact") continue;
                var v = _art.VerifyArtifactHash(actor, ArtifactId.FromGuid(rid));
                if (!v.Ok) broken.Add(new BrokenReference(b.Id, ArtifactId.FromGuid(rid), v.Failure!.Code));
            }
        return Result<IReadOnlyList<BrokenReference>>.Success(broken);
    }

    /// <summary>Read on the artifact: an SVG block's source text, checked safe again (B8 A: copy as SVG source).</summary>
    public Result<string> ReadSvgSource(ActorContext actor, NoteBlock block)
    {
        if (block is null || block.Kind != "svg" || block.IsUnknown || BlockKinds.Validate(block) is not null)
            return Result<string>.Fail(LeafErrors.CopyFormatUnsupported, "svg");
        var r = BlockKinds.References(block).First();
        var text = SvgText(actor, ArtifactId.FromGuid(r.Id));
        return text is { Ok: true } ? text : Result<string>.Fail(text.Failure!);
    }

    // ------------------------------------------------------------------ checking a document

    /// <summary>The document's stored JSON, or an abort: at most <see cref="DocumentJson.MaxBlocks"/> blocks with unique
    /// IDs; every known block valid with its references in <paramref name="project"/> and visible; an SVG safe; every
    /// unknown block exactly one of <paramref name="allowedRaw"/> (it was read, not made up or changed); at most
    /// 1 MiB.</summary>
    private string CheckDocument(ActorContext actor, ProjectId project, NoteId note, BlockDocument document,
        HashSet<string> allowedRaw, HashSet<Guid> allowedLinks, bool proposal = false)
    {
        if (document?.Blocks is null) throw new Abort(LeafErrors.BlockInvalid, "document");
        if (document.Blocks.Count > DocumentJson.MaxBlocks) throw new Abort(LeafErrors.NoteTooLarge, "blocks");
        if (document.Blocks.Any(b => b is null) || document.Blocks.Select(b => b.Id).Distinct().Count() != document.Blocks.Count)
            throw new Abort(LeafErrors.BlockInvalid, "block_id");
        foreach (var b in document.Blocks)
        {
            if (b.IsUnknown)
            {
                if (!allowedRaw.Contains(b.Raw!) || !RawMatches(b)) throw new Abort(LeafErrors.BlockReadOnly, b.Id.ToString("D"));
                continue;
            }
            if (BlockKinds.Validate(b) is { } bad) throw new Abort(bad);
            foreach (var (kind, rid) in BlockKinds.References(b))
            {
                bool ok = kind switch
                {
                    "artifact" => _art.GetArtifact(actor, ArtifactId.FromGuid(rid)) is { Ok: true } a && a.Value.ProjectId == project
                                  && a.Value.State != ArtifactState.Failed,
                    "source" => _art.GetSource(actor, SourceId.FromGuid(rid)) is { Ok: true } s && s.Value.ProjectId == project,
                    _ => _tasks.GetTask(actor, TaskId.FromGuid(rid)) is { Ok: true } t && t.Value.ProjectId == project,
                };
                if (!ok) throw new Abort(LeafErrors.BlockInvalid, b.Kind + ".ref");
            }
            foreach (var link in BlockKinds.NoteLinks(b).Where(link => !allowedLinks.Contains(link)))
            {
                if (proposal) continue; // Targets are checked when a person accepts the proposal.
                if (actor.Type != ActorType.User) throw new Abort(LeafErrors.NoteLifecycleDenied, "only_users");
                var target = NoteId.FromGuid(link);
                if (target == note || Load(target) is not { } linked || linked.Project != project
                    || !_reg.Require(actor, linked.Project, Permission.Read).Ok)
                    throw new Abort(LeafErrors.BlockInvalid, b.Kind + ".note_ref");
                allowedLinks.Add(link);
            }
            if (b.Kind == "svg")
            {
                var svg = SvgText(actor, ArtifactId.FromGuid(BlockKinds.References(b).First().Id));
                if (!svg.Ok) throw new Abort(svg.Failure!);
            }
        }
        string json = DocumentJson.Write(document);
        if (System.Text.Encoding.UTF8.GetByteCount(json) > DocumentJson.MaxBytes) throw new Abort(LeafErrors.NoteTooLarge, "bytes");
        return json;
    }

    /// <summary>An unknown block's fields are still what its <see cref="NoteBlock.Raw"/> says (no change slipped in
    /// with <c>with { Data = ... }</c>).</summary>
    private static bool RawMatches(NoteBlock b)
    {
        var read = DocumentJson.Read("{\"schema\":\"" + DocumentJson.Schema + "\",\"blocks\":[" + b.Raw + "]}");
        if (!read.Ok || read.Value.Blocks.Count != 1) return false;
        var r = read.Value.Blocks[0];
        return r.Id == b.Id && r.Kind == b.Kind && r.SchemaVersion == b.SchemaVersion && JsonNode.DeepEquals(r.Data, b.Data)
               && (r.ProvenanceRefs ?? []).SequenceEqual(b.ProvenanceRefs ?? []);
    }

    /// <summary>The SVG artifact's text, if it is image/svg+xml, at most 4 MiB, and safe: no script, foreignObject,
    /// iframe, embed or object element, no on* attribute, no link or url() outside the file, no DTD.</summary>
    private Result<string> SvgText(ActorContext actor, ArtifactId id)
    {
        var a = _art.GetArtifact(actor, id);
        if (!a.Ok) return Result<string>.Fail(LeafErrors.BlockInvalid, "svg.ref");
        if (a.Value.MediaType != "image/svg+xml" || a.Value.Length > MaxSvgBytes) return Result<string>.Fail(LeafErrors.BlockInvalid, "svg.type");
        var opened = _art.OpenRead(actor, id);
        if (!opened.Ok) return Result<string>.Fail(LeafErrors.BlockInvalid, "svg.open");
        string text;
        using (var reader = new StreamReader(opened.Value)) text = reader.ReadToEnd();
        return SvgSafety(text) is { } why ? Result<string>.Fail(LeafErrors.BlockInvalid, "svg." + why) : Result<string>.Success(text);
    }

    /// <summary>S6.16 (U7 A): why <paramref name="text"/> is not a safe SVG (the same check as a save), or null when it is.</summary>
    public static string? CheckSvg(string text) => SvgSafety(text ?? "");

    internal static string? SvgSafety(string text)
    {
        string[] banned = ["script", "foreignobject", "iframe", "embed", "object", "handler", "listener"];
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxSvgBytes };
        try
        {
            using var xr = XmlReader.Create(new StringReader(text), settings);
            bool root = true, inStyle = false;
            while (xr.Read())
            {
                if (xr.NodeType == XmlNodeType.Element)
                {
                    string name = xr.LocalName.ToLowerInvariant();
                    if (root && name != "svg") return "root";
                    root = false;
                    if (banned.Contains(name)) return "element";
                    inStyle = name == "style" && !xr.IsEmptyElement;
                    for (bool more = xr.MoveToFirstAttribute(); more; more = xr.MoveToNextAttribute())
                    {
                        string an = xr.LocalName.ToLowerInvariant(), value = xr.Value.Trim();
                        if (an.StartsWith("on", StringComparison.Ordinal)) return "event_attribute";
                        if (an == "href" && !value.StartsWith('#')) return "link";
                        if (an == "style" && UnsafeCss(value)) return "style";
                    }
                    xr.MoveToElement();
                }
                else if (xr.NodeType == XmlNodeType.EndElement) inStyle = false;
                else if (inStyle && xr.NodeType is XmlNodeType.Text or XmlNodeType.CDATA && UnsafeCss(xr.Value)) return "style";
            }
            return root ? "empty" : null;
        }
        catch (XmlException) { return "xml"; }
    }

    private static bool UnsafeCss(string css)
    {
        string lower = css.ToLowerInvariant();
        if (lower.Contains("javascript:", StringComparison.Ordinal) || lower.Contains("@import", StringComparison.Ordinal) || lower.Contains("expression(", StringComparison.Ordinal))
            return true;
        foreach (Match m in Regex.Matches(lower, @"url\(\s*['""]?\s*([^)'""\s]*)"))
            if (!m.Groups[1].Value.StartsWith('#')) return true;
        return false;
    }
}
