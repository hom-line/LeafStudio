using System.Security.Cryptography;
using System.Text;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Blocks;

/// <summary>S6.83w: one version of a project note as the project sync sends it.</summary>
internal sealed record SyncRevisionRow(string DocumentJson, string Sha256, string AuthorId, string AuthorType, string? ProposedBy, string Reason,
    string CreatedAt);

/// <summary>S6.83w: a project note as the project sync sends it, with every version (P1 A), oldest first.</summary>
internal sealed record SyncNoteRow(NoteId Id, ProjectId ProjectId, string Title, string Lifecycle, string? GeneratedBy, string? ExpiresAt,
    string? ArchivedAt, string CreatedBy, string CreatedAt, string UpdatedAt, IReadOnlyList<SyncRevisionRow> Revisions);

/// <summary>S6.83w: what writing one note from another computer did. <see cref="Copy"/>: both computers had new versions and the
/// older one was kept as a note of its own (P4 A).</summary>
internal sealed record SyncNoteResult(bool Changed, NoteId? Copy);

public sealed partial class NoteStore
{
    /// <summary>S6.83w (Q5 A): the kinds of note that travel. 暫存 (it expires), 快取 (rebuilt) and 工作記憶 (tasks stay here) do not.</summary>
    internal static readonly string[] SyncedLifecycles = ["pinned", "generated_draft", "evidence", "project_knowledge"];

    /// <summary>The project's notes that travel, with every version. A person (actor type user) who owns the project only.</summary>
    internal Result<IReadOnlyList<SyncNoteRow>> SyncNotes(ActorContext actor, ProjectId project) => Read(() =>
    {
        OnlyUsers(actor);
        Need(actor, project, Permission.Read);
        var notes = Db.Query("SELECT id, project_id, title, lifecycle, generated_by, expires_at, archived_at, created_by, created_at, updated_at FROM notes " +
                             "WHERE project_id = ? AND lifecycle IN ('pinned', 'generated_draft', 'evidence', 'project_knowledge') ORDER BY created_at, id", Id(project));
        var list = new List<SyncNoteRow>();
        foreach (var n in notes)
        {
            var revisions = Db.Query("SELECT document_json, document_sha256, author_id, author_type, proposed_by, reason, created_at FROM note_revisions " +
                                     "WHERE note_id = ? ORDER BY number", n[0])
                .Select(r => new SyncRevisionRow(r[0]!, r[1]!, r[2]!, r[3]!, r[4], r[5] ?? "", r[6]!))
                // the same on every computer: the version numbers differ between computers, and a version made the head again
                // (the newest of both sides) is the same version once
                .DistinctBy(r => (r.Sha256, r.CreatedAt)).OrderBy(r => r.CreatedAt, StringComparer.Ordinal).ThenBy(r => r.Sha256, StringComparer.Ordinal).ToList();
            list.Add(new SyncNoteRow(ParseNote(n[0]), project, n[2]!, n[3]!, n[4], n[5], n[6], n[7]!, n[8]!, n[9]!, revisions));
        }
        return Result<IReadOnlyList<SyncNoteRow>>.Success(list);
    });

    /// <summary>S6.83w (P4 A): writes a note from another computer. Versions are only ever added (the table refuses changes), so
    /// they are put together by their content: the other computer's versions this one does not have are added after this
    /// one's, and the newest version is the note's current one (added once more when it is not last). When both computers had
    /// new versions, the older of the two current versions is also kept as a note of its own, 「…（另一台電腦的版本 日期）」
    /// (<paramref name="copyTitle"/>); its ID comes from the note and that version, so two computers make the same one. The
    /// newer title, archive and kind win. Every version is checked like a save, except that what it points to (an artifact, a
    /// source, a task, another note) may be missing here (Q2 A: shown as 「這台沒有」).</summary>
    internal Result<SyncNoteResult> ImportNote(ActorContext actor, SyncNoteRow row, Func<string, string, string> copyTitle) => Write(() =>
    {
        OnlyUsers(actor);
        if (!SyncedLifecycles.Contains(row.Lifecycle)) throw new Abort(LeafErrors.NoteLifecycleDenied, "lifecycle");
        var project = _reg.Require(actor, row.ProjectId, Permission.Edit, WhenArchived.Allow);
        if (!project.Ok) throw new Abort(project.Failure!);
        if (BadTitle(row.Title) || row.Revisions.Count == 0) throw new Abort(LeafErrors.BlockInvalid, "note");
        foreach (var r in row.Revisions) CheckImported(actor, row.ProjectId, row.Id, r);
        var local = Load(row.Id);
        if (local is null)
        {
            Db.Execute("INSERT INTO notes (id, project_id, title, lifecycle, revision, generated_by, expires_at, archived_at, created_by, created_at, updated_at) " +
                       "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                Id(row.Id), Id(row.ProjectId), row.Title, row.Lifecycle, row.Revisions.Count, row.GeneratedBy, row.ExpiresAt, row.ArchivedAt,
                row.CreatedBy, row.CreatedAt, row.UpdatedAt);
            int number = 0;
            foreach (var r in row.Revisions) AddImported(row.Id, ++number, r);
            return Result<SyncNoteResult>.Success(new SyncNoteResult(true, null));
        }
        if (local.Project != row.ProjectId) throw new Abort(LeafErrors.WorkspaceMismatch, "note");
        var mine = Db.Query("SELECT document_json, document_sha256, author_id, author_type, proposed_by, reason, created_at FROM note_revisions " +
                            "WHERE note_id = ? ORDER BY number", Id(row.Id))
            .Select(r => new SyncRevisionRow(r[0]!, r[1]!, r[2]!, r[3]!, r[4], r[5] ?? "", r[6]!)).ToList();
        var mineShas = mine.Select(r => r.Sha256).ToHashSet(StringComparer.Ordinal);
        var theirShas = row.Revisions.Select(r => r.Sha256).ToHashSet(StringComparer.Ordinal);
        var added = row.Revisions.Where(r => !mineShas.Contains(r.Sha256)).DistinctBy(r => r.Sha256).ToList();
        bool changed = false;
        NoteId? copy = null;
        int last = local.Revision;
        if (added.Count > 0)
        {
            bool both = mine.Any(r => !theirShas.Contains(r.Sha256));
            var myHead = mine[^1];
            var theirHead = row.Revisions[^1];
            foreach (var r in added) AddImported(row.Id, ++last, r);
            var newest = mine.Concat(added).OrderBy(r => r.CreatedAt, StringComparer.Ordinal).ThenBy(r => r.Sha256, StringComparer.Ordinal).Last();
            if (newest.Sha256 != added[^1].Sha256) AddImported(row.Id, ++last, newest);
            if (both && myHead.Sha256 != theirHead.Sha256)
            {
                var older = newest.Sha256 == myHead.Sha256 ? theirHead : myHead;
                copy = Copy(row, older, copyTitle);
            }
            changed = true;
        }
        string? localUpdated = UpdatedAt(row.Id);
        string updated = Later(row.UpdatedAt, localUpdated);
        bool newerMeta = ProjectRegistry.Newer(row.UpdatedAt, localUpdated);
        bool metaDiffers = row.Title != local.Title || row.Lifecycle != LifeText(local.Lifecycle) || row.GeneratedBy != local.GeneratedBy
                           || row.ExpiresAt != local.ExpiresAt || (row.ArchivedAt is not null) != local.Archived;
        if (newerMeta && metaDiffers)
        {
            Db.Execute("UPDATE notes SET title = ?, lifecycle = ?, generated_by = ?, expires_at = ?, archived_at = ?, revision = ?, updated_at = ? WHERE id = ?",
                row.Title, row.Lifecycle, row.GeneratedBy, row.ExpiresAt, row.ArchivedAt, last, updated, Id(row.Id));
            changed = true;
        }
        else if (changed)
            Db.Execute("UPDATE notes SET revision = ?, updated_at = ? WHERE id = ?", last, updated, Id(row.Id));
        return Result<SyncNoteResult>.Success(new SyncNoteResult(changed, copy));
    });

    private string? UpdatedAt(NoteId id) => Db.Scalar("SELECT updated_at FROM notes WHERE id = ?", Id(id));

    private static string Later(string? a, string? b) => ProjectRegistry.Newer(a, b) ? a! : b ?? a ?? "";

    /// <summary>The older current version as a note of its own (once: its ID is made from the note's and the version's).</summary>
    private NoteId Copy(SyncNoteRow row, SyncRevisionRow older, Func<string, string, string> copyTitle)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("leaf.sync.copy|" + Id(row.Id) + "|" + older.Sha256));
        var id = NoteId.FromGuid(new Guid(hash.AsSpan(0, 16)));
        if (Load(id) is not null) return id;
        string title = copyTitle(row.Title, older.CreatedAt);
        if (BadTitle(title)) title = row.Title;
        string lifecycle = row.Lifecycle == "generated_draft" ? "project_knowledge" : row.Lifecycle;
        Db.Execute("INSERT INTO notes (id, project_id, title, lifecycle, revision, generated_by, expires_at, archived_at, created_by, created_at, updated_at) " +
                   "VALUES (?, ?, ?, ?, 1, NULL, NULL, NULL, ?, ?, ?)",
            Id(id), Id(row.ProjectId), title, lifecycle, row.CreatedBy, older.CreatedAt, older.CreatedAt);
        AddImported(id, 1, older);
        return id;
    }

    /// <summary>A version from another computer: the same checks as a save, but what it points to may be missing here; anything
    /// that is here must be in the same project (and an SVG must still be safe).</summary>
    private void CheckImported(ActorContext actor, ProjectId project, NoteId note, SyncRevisionRow r)
    {
        if (Encoding.UTF8.GetByteCount(r.DocumentJson) > DocumentJson.MaxBytes) throw new Abort(LeafErrors.NoteTooLarge, "bytes");
        if (DocumentJson.Sha256(r.DocumentJson) != r.Sha256) throw new Abort(LeafErrors.BlockInvalid, "sha256");
        var read = DocumentJson.Read(r.DocumentJson);
        if (!read.Ok) throw new Abort(read.Failure!);
        var document = read.Value;
        if (DocumentJson.Write(document) != r.DocumentJson) throw new Abort(LeafErrors.BlockInvalid, "document");
        if (document.Blocks.Count > DocumentJson.MaxBlocks) throw new Abort(LeafErrors.NoteTooLarge, "blocks");
        if (document.Blocks.Select(b => b.Id).Distinct().Count() != document.Blocks.Count) throw new Abort(LeafErrors.BlockInvalid, "block_id");
        Reason(r.Reason);
        if (!ActorContext.IsActorId(r.AuthorId) || r.AuthorType is not ("user" or "agent" or "service_worker" or "guest")
            || r.ProposedBy is { } by && !ActorContext.IsActorId(by)) throw new Abort(LeafErrors.ActorInvalid, "author");
        foreach (var b in document.Blocks)
        {
            if (b.IsUnknown) continue;          // a block of a newer program: kept as it is
            if (BlockKinds.Validate(b) is { } bad) throw new Abort(bad);
            foreach (var (kind, rid) in BlockKinds.References(b))
            {
                bool elsewhere = kind switch
                {
                    "artifact" => Db.Scalar("SELECT project_id FROM artifacts WHERE id = ?", rid.ToString("D")) is { } p && p != Id(project),
                    "source" => Db.Scalar("SELECT project_id FROM sources WHERE id = ?", rid.ToString("D")) is { } p && p != Id(project),
                    _ => Db.Scalar("SELECT project_id FROM tasks WHERE id = ?", rid.ToString("D")) is { } p && p != Id(project),
                };
                if (elsewhere) throw new Abort(LeafErrors.BlockInvalid, b.Kind + ".ref");
            }
            foreach (var link in BlockKinds.NoteLinks(b))
                if (Load(NoteId.FromGuid(link)) is { } linked && (linked.Project != project || linked.Id == note))
                    throw new Abort(LeafErrors.BlockInvalid, b.Kind + ".note_ref");
            if (b.Kind == "svg" && BlockKinds.References(b).First().Id is var svg
                && Db.Scalar("SELECT count(*) FROM artifacts WHERE id = ?", svg.ToString("D")) != "0")
            {
                var text = SvgText(actor, ArtifactId.FromGuid(svg));
                if (!text.Ok) throw new Abort(text.Failure!);
            }
        }
    }

    private void AddImported(NoteId id, int number, SyncRevisionRow r)
    {
        var document = DocumentJson.Read(r.DocumentJson).Value;
        Db.Execute("INSERT INTO note_revisions (id, note_id, number, document_json, document_sha256, author_id, author_type, proposed_by, reason, created_at) " +
                   "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
            Guid.CreateVersion7().ToString("D"), Id(id), number, r.DocumentJson, r.Sha256, r.AuthorId, r.AuthorType, r.ProposedBy, r.Reason, r.CreatedAt);
        foreach (var (kind, rid) in document.Blocks.SelectMany(BlockKinds.References)
                     .Concat(document.Blocks.SelectMany(BlockKinds.NoteLinks).Select(note => ("note", note))).Distinct())
            Db.Execute("INSERT INTO note_refs (note_id, revision_number, kind, ref_id) VALUES (?, ?, ?, ?)", Id(id), number, kind, rid.ToString("D"));
    }
}
