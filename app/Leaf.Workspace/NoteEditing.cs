using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tools;

namespace Leaf.Workspace;

/// <summary>Why a note cannot be edited on the page (E5 A): archived, or a kind of note that is only shown.</summary>
public enum NoteLock { None, Archived, Kind }

/// <summary>S6.16 (U1 A): what 插入檔案… makes of a file.</summary>
public enum ImportKind { Text, Markdown, Csv, Svg, Image, Word, Excel, PowerPoint, Audio }

/// <summary>S6.16 (U9 A): a file read and turned into blocks, shown before 插入. Nothing is stored yet: the bytes are
/// kept so the artifact made on 插入 is exactly what was shown. <see cref="Blocks"/> is empty for an SVG or a picture
/// (its block is made with the artifact).</summary>
/// <remarks>S6.17 (O3-O5 A): an Office file also carries its pictures (<see cref="Images"/>, each stored as its own artifact on
/// 插入), and an Excel file its sheet names and the one shown.
/// S6.19 (A2-A4 A): an audio file carries only what its header says (<see cref="Audio"/>); its bytes are not held
/// (<see cref="Bytes"/> is empty, <see cref="Sha256"/> too): 插入 copies the file as a stream.</remarks>
public sealed record ImportPreview(ProjectId Project, RootId Root, FileEntry File, ImportKind Kind, IReadOnlyList<NoteBlock> Blocks, ImportStats Stats,
    IReadOnlyList<ImportNote> Notes, string Sha256, byte[] Bytes, IReadOnlyList<OfficeImage>? Images = null, IReadOnlyList<string>? Sheets = null, int Sheet = 0,
    AudioFacts? Audio = null);

/// <summary>S6.19 (A5 A): an audio block's file: the artifact and what its header says.</summary>
public sealed record AudioBlockInfo(ArtifactInfo Artifact, AudioFacts Facts);

/// <summary>S6.15 (K6 A): a link to another note on a span of a block's text, as the editor holds it. For a list the
/// offsets are in the editor's text (the items one per line).</summary>
public sealed record TextLink(int Start, int End, NoteId Note);

/// <summary>S6.15 (K5 A): what a link points at now: a note, an archived note (still opened), or nothing.</summary>
public enum LinkState { Ok, Archived, Missing }

public sealed record LinkTargetInfo(NoteId Note, string? Title, LinkState State);

/// <summary>S6.29 (F2 A): a note in the list of every project's notes. <see cref="Draft"/>: made by an AI, not approved yet.</summary>
public sealed record NoteSummary(NoteId Id, ProjectId ProjectId, string Project, string Title, int Revision, bool Draft, DateTimeOffset UpdatedAt);

/// <summary>S6.11 (E1-E8 A, ADR-0030): the block note editor's calls, as the local person. Every save goes through
/// <see cref="NoteStore.SaveRevision"/> with the version the page opened (REVISION_CONFLICT otherwise, nothing
/// written); blocks the page does not edit (unknown kinds, the shown-only kinds, big tables) are handed back exactly
/// as they were read. Images come from the project's own folders and become artifacts; the file itself is only
/// read. The block helpers (<see cref="Paragraph"/> ...) are pure: they make the block the page asks for, keeping
/// its ID.</summary>
public sealed class NoteEditing
{
    /// <summary>E5 A: a new note, and a note made temp again, ends this many days from now (then it is archived, not deleted).</summary>
    public const int TempDays = 30;

    /// <summary>E3 A: a table this big or smaller is edited on the page; a bigger one is only shown (and kept whole).</summary>
    public const int MaxEditColumns = 50;
    public const int MaxEditRows = 500;

    /// <summary>E7 A: the image files that can be put into a note.</summary>
    public static readonly IReadOnlyList<string> ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];   // S6.16 (U8 A): WebP

    /// <summary>The kinds the page edits (E1 A); the others are shown only.</summary>
    public static readonly IReadOnlyList<string> EditableKinds = ["paragraph", "heading", "list", "quote", "code", "table"];

    private readonly WorkspaceService _s;

    internal NoteEditing(WorkspaceService service) => _s = service;

    private static ActorContext Me => WorkspaceService.LocalUser;

    private NoteStore Notes => _s.NoteStore;

    // ------------------------------------------------------------------ what can be edited

    /// <summary>E5 A: pinned, project knowledge, temp and AI drafts are edited; cache, task memory and evidence notes
    /// are only shown; an archived note is only shown.</summary>
    public static NoteLock LockOf(NoteInfo note) =>
        note.Archived ? NoteLock.Archived
        : note.Lifecycle is Lifecycle.Pinned or Lifecycle.ProjectKnowledge or Lifecycle.Temp or Lifecycle.GeneratedDraft ? NoteLock.None
        : NoteLock.Kind;

    /// <summary>E1, E3 A: a known block of an edited kind; a table only up to 50 columns and 500 rows.</summary>
    public static bool CanEdit(NoteBlock block)
    {
        if (block is null || block.IsUnknown || !EditableKinds.Contains(block.Kind)) return false;
        if (block.Kind != "table") return true;
        return block.Data["columns"] is JsonArray c && c.Count <= MaxEditColumns && block.Data["rows"] is JsonArray r && r.Count <= MaxEditRows;
    }

    // ------------------------------------------------------------------ notes

    public Result<NoteInfo> Open(NoteId note) => _s.Locked(() => Notes.GetNote(Me, note));

    /// <summary>S6.29 (F2 A): the notes, not archived, of every project the local person can see that is not archived
    /// (nor below one that is). Their documents are not read.</summary>
    public Result<IReadOnlyList<NoteSummary>> AllNotes() => _s.Locked(() =>
    {
        var open = _s.Tree(false);
        if (!open.Ok) return Result<IReadOnlyList<NoteSummary>>.Fail(open.Failure!);
        var names = open.Value.SelectMany(w => w.Projects).ToDictionary(p => p.Project.Id, p => p.Project.Name);
        return _s.Reg.Reading(() =>
        {
            var list = new List<NoteSummary>();
            foreach (var r in _s.Reg.Connection.Query("SELECT id, project_id, title, revision, lifecycle, updated_at FROM notes WHERE archived_at IS NULL ORDER BY id"))
                if (LeafIds.TryParse<NoteId>(r[0], out var id) && LeafIds.TryParse<ProjectId>(r[1], out var project) && names.TryGetValue(project, out string? name))
                    list.Add(new NoteSummary(id, project, name, r[2]!, int.Parse(r[3]!, System.Globalization.CultureInfo.InvariantCulture),
                        r[4] == "generated_draft", ProjectRegistry.ParseStampOf(r[5]!)));
            return Result<IReadOnlyList<NoteSummary>>.Success(list);
        });
    });

    /// <summary>The words the note shows now, a block a line.</summary>
    public Result<string> TextOf(NoteId note)
    {
        var r = Open(note);
        return r.Ok ? Result<string>.Success(string.Join('\n', r.Value.Document.Blocks.Select(Leaf.Search.SearchText.BlockText).Where(t => t.Length > 0)))
            : Result<string>.Fail(r.Failure!);
    }

    /// <summary>新增筆記 (E5 A): temp, ending in 30 days, with one empty paragraph.</summary>
    public Result<NoteInfo> Create(ProjectId project, string title) => Create(project, title, [Paragraph(null, "")]);

    /// <summary>Another note with these blocks (E4 A: 另存成新筆記 after a conflict): temp, 30 days. The blocks get new IDs.</summary>
    public Result<NoteInfo> Create(ProjectId project, string title, IReadOnlyList<NoteBlock> blocks) => _s.Locked(() =>
    {
        if (blocks is null || blocks.Any(b => b is null)) return Result<NoteInfo>.Fail(LeafErrors.FieldMissing, "blocks");
        var fresh = blocks.Select(b => b with { Id = Guid.CreateVersion7() }).ToList();
        if (Check(fresh) is { } bad) return Result<NoteInfo>.Fail(bad);
        return Notes.CreateNote(Me, project, title, Lifecycle.Temp, new BlockDocument(fresh), Ends());
    });

    /// <summary>儲存 (E4 A): the next version, if the note is still at <paramref name="baseRevision"/>; otherwise
    /// REVISION_CONFLICT and nothing changes. Each block is checked first (BLOCK_INVALID names the bad one).</summary>
    public Result<NoteInfo> Save(NoteId note, int baseRevision, IReadOnlyList<NoteBlock> blocks, string reason = "") => _s.Locked(() =>
    {
        if (blocks is null || blocks.Any(b => b is null)) return Result<NoteInfo>.Fail(LeafErrors.FieldMissing, "blocks");
        if (Check(blocks) is { } bad) return Result<NoteInfo>.Fail(bad);
        return Notes.SaveRevision(Me, note, baseRevision, new BlockDocument(blocks), reason);
    });

    /// <summary>固定 (E5 A): only a person; from an AI draft it is the person's approval.</summary>
    public Result<NoteInfo> Pin(NoteId note) => _s.Locked(() => Notes.SetLifecycle(Me, note, Lifecycle.Pinned));

    /// <summary>不採用 (S6.35 Q3 A): an AI draft is archived; it can be brought back.</summary>
    public Result<NoteInfo> Refuse(NoteId draft) => _s.Locked(() => Notes.ArchiveDraft(Me, draft));

    /// <summary>改回暫存 (E5 A): temp again, ending 30 days from now.</summary>
    public Result<NoteInfo> Unpin(NoteId note) => _s.Locked(() => Notes.SetLifecycle(Me, note, Lifecycle.Temp, Ends()));

    // ------------------------------------------------------------------ history and proposals (E6 A)

    public Result<IReadOnlyList<RevisionInfo>> History(NoteId note) => _s.Locked(() => Notes.ListRevisions(Me, note));

    public Result<BlockDocument> Revision(NoteId note, int number) => _s.Locked(() => Notes.GetRevision(Me, note, number));

    public Result<IReadOnlyList<BlockChange>> Compare(NoteId note, int from, int to) => _s.Locked(() => Notes.CompareRevisions(Me, note, from, to));

    /// <summary>還原成這個版本: a new version with the old content; no version is removed.</summary>
    public Result<NoteInfo> Restore(NoteId note, int number, int baseRevision) => _s.Locked(() => Notes.RestoreRevision(Me, note, number, baseRevision));

    /// <summary>The proposals still waiting for a decision.</summary>
    public Result<IReadOnlyList<ProposalInfo>> Proposals(NoteId note) => _s.Locked(() =>
    {
        var all = Notes.ListProposals(Me, note);
        return all.Ok ? Result<IReadOnlyList<ProposalInfo>>.Success(all.Value.Where(p => p.State == ProposalState.Open).ToList()) : all;
    });

    public Result<NoteInfo> Accept(Guid proposal) => _s.Locked(() => Notes.AcceptProposal(Me, proposal));

    public Result<ProposalInfo> Reject(Guid proposal) => _s.Locked(() => Notes.RejectProposal(Me, proposal));

    // ------------------------------------------------------------------ links (S6.15 K4-K6 A)

    /// <summary>重新命名 (K5 A): the title changes, the versions do not; links show the new title.</summary>
    public Result<NoteInfo> Rename(NoteId note, string title) => _s.Locked(() => Notes.RenameNote(Me, note, (title ?? "").Trim()));

    /// <summary>The notes that link to <paramref name="note"/> now (their current versions; archived ones left out).</summary>
    public Result<IReadOnlyList<BacklinkInfo>> Backlinks(NoteId note) => _s.Locked(() => Notes.Backlinks(Me, note));

    /// <summary>連結到筆記…: the project's notes a link can go to (K4 A: this project only), not archived, not
    /// <paramref name="except"/>, whose title holds <paramref name="query"/>; by title, at most <see cref="MaxLinkTargets"/>.</summary>
    public Result<IReadOnlyList<NoteInfo>> LinkTargets(ProjectId project, NoteId? except, string? query) => _s.Locked(() =>
    {
        var all = Notes.ListNotes(Me, project);
        if (!all.Ok) return all;
        string q = (query ?? "").Trim();
        return Result<IReadOnlyList<NoteInfo>>.Success(all.Value
            .Where(n => n.Id != except && (q.Length == 0 || n.Title.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(n => n.Title, StringComparer.CurrentCulture).ThenBy(n => n.Id.Value).Take(MaxLinkTargets).ToList());
    });

    public const int MaxLinkTargets = 200;

    /// <summary>What each link points at now (K5 A): its title, archived, or missing (a note that is gone or can no
    /// longer be seen). Never fails: a link to nothing is still shown.</summary>
    public IReadOnlyDictionary<NoteId, LinkTargetInfo> LinkStates(IEnumerable<NoteId> notes)
    {
        var ids = (notes ?? []).Distinct().ToList();
        return _s.Locked(() =>
        {
            var map = new Dictionary<NoteId, LinkTargetInfo>();
            foreach (var id in ids)
            {
                var n = Notes.GetNote(Me, id);
                map[id] = n.Ok ? new LinkTargetInfo(id, n.Value.Title, n.Value.Archived ? LinkState.Archived : LinkState.Ok) : new LinkTargetInfo(id, null, LinkState.Missing);
            }
            return Result<IReadOnlyDictionary<NoteId, LinkTargetInfo>>.Success(map);
        }).Value;
    }

    // ------------------------------------------------------------------ images (E7 A)

    /// <summary>插入圖片: the listed image file of a project folder (as listed: FILE_CHANGED otherwise) becomes an
    /// artifact of <paramref name="project"/>; the file is only read. The reading and hashing run outside the lock;
    /// the file must still be as listed afterwards. Returns the artifact (its SHA-256 is the file's).</summary>
    public Result<ArtifactInfo> InsertImage(ProjectId project, RootId root, FileEntry file, CancellationToken cancel = default)
    {
        if (file is null || file.IsFolder) return Result<ArtifactInfo>.Fail(LeafErrors.FieldMissing, "file");
        if (!ImageExtensions.Contains(Path.GetExtension(file.Name).ToLowerInvariant())) return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactFormat, "not_an_image");
        if (file.Length > FileOps.MaxImageBytes) return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactFormat, "too_large");
        var read = ReadListed(project, root, file, FileOps.MaxImageBytes, cancel);
        if (!read.Ok) return Result<ArtifactInfo>.Fail(read.Failure!);
        byte[] bytes = read.Value;
        if (!FileOps.IsImage(bytes)) return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactFormat, "not_an_image");
        string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        return _s.Locked(() =>
        {
            using var content = new MemoryStream(bytes, writable: false);
            var staged = _s.Artifacts.Stage(Me, project, new StageRequest(file.Name, WorkspaceService.MediaTypeOf(file.Name), content));
            if (!staged.Ok) return staged;
            var done = _s.Artifacts.Finalize(Me, staged.Value.Id, reviewRequired: false);
            if (!done.Ok) return done;
            return done.Value.Sha256 == sha ? done : Result<ArtifactInfo>.Fail(LeafErrors.HashMismatch, "artifact");
        });
    }

    // ------------------------------------------------------------------ 插入檔案… (S6.16 U1-U9 A)

    /// <summary>The files 插入檔案… offers: text, Markdown, CSV, SVG and the pictures.</summary>
    /// S6.17 (O1, O6 A): Word, Excel and PowerPoint too; the macro-enabled .docm, .xlsm and .pptm are not offered.
    /// S6.19 (A2 A): WAV, MP3, M4A and FLAC.
    public static readonly IReadOnlyList<string> ImportExtensions = [".txt", ".md", ".markdown", ".csv", ".svg", .. ImageExtensions, ".docx", ".xlsx", ".pptx", .. AudioImport.Extensions];

    /// <summary>U9 A: the largest file of each kind (text 2 MiB, SVG 4 MiB, pictures 20 MiB).</summary>
    public static long MaxImportBytes(ImportKind kind) => kind switch
    {
        ImportKind.Svg => NoteStore.MaxSvgBytes,
        ImportKind.Image => FileOps.MaxImageBytes,
        ImportKind.Word or ImportKind.Excel or ImportKind.PowerPoint => OfficeImport.MaxFileBytes,
        ImportKind.Audio => AudioImport.MaxFileBytes,   // S6.19 (A4 A): 500 MB
        _ => FileImport.MaxTextBytes,
    };

    public static ImportKind? ImportKindOf(string name) => Path.GetExtension(name ?? "").ToLowerInvariant() switch
    {
        ".txt" => ImportKind.Text,
        ".md" or ".markdown" => ImportKind.Markdown,
        ".csv" => ImportKind.Csv,
        ".svg" => ImportKind.Svg,
        ".docx" => ImportKind.Word,
        ".xlsx" => ImportKind.Excel,
        ".pptx" => ImportKind.PowerPoint,
        var e when ImageExtensions.Contains(e) => ImportKind.Image,
        var e when AudioImport.Extensions.Contains(e) => ImportKind.Audio,
        _ => null,
    };

    /// <summary>插入檔案…, first step: the listed file of a project folder (as listed: FILE_CHANGED otherwise) is read
    /// outside the lock and turned into blocks (U3-U8 A). Nothing is stored. An unsafe SVG is BLOCK_INVALID with why
    /// (the same check as a save); text that is not UTF-8 is ARTIFACT_FORMAT not_utf8.</summary>
    public Result<ImportPreview> PrepareImport(ProjectId project, RootId root, FileEntry file, CancellationToken cancel = default, int sheet = 0)
    {
        if (file is null || file.IsFolder) return Result<ImportPreview>.Fail(LeafErrors.FieldMissing, "file");
        if (ImportKindOf(file.Name) is not { } kind) return Result<ImportPreview>.Fail(LeafErrors.ArtifactFormat, "unsupported");
        long max = MaxImportBytes(kind);
        if (file.Length > max) return Result<ImportPreview>.Fail(LeafErrors.ArtifactFormat, "too_large");
        if (kind == ImportKind.Audio)
        {
            // S6.19 (A3 A): only the header is read; nothing of the sound is held
            var facts = Listed(project, root, file, full =>
            {
                using var stream = FileOps.OpenShared(full);
                return AudioImport.Probe(stream, Path.GetExtension(file.Name));
            });
            return facts.Ok
                ? Result<ImportPreview>.Success(new ImportPreview(project, root, file, kind, [], new ImportStats(0, 0, 0, 0, 0, 0), [], "", [], Audio: facts.Value))
                : Result<ImportPreview>.Fail(facts.Failure!);
        }
        var read = ReadListed(project, root, file, max, cancel);
        if (!read.Ok) return Result<ImportPreview>.Fail(read.Failure!);
        byte[] bytes = read.Value;
        string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var none = new ImportStats(0, 0, 0, 0, 0, 0);
        if (kind == ImportKind.Image)
            return FileOps.IsImage(bytes)
                ? Result<ImportPreview>.Success(new ImportPreview(project, root, file, kind, [], none, [], sha, bytes))
                : Result<ImportPreview>.Fail(LeafErrors.ArtifactFormat, "not_an_image");
        if (kind is ImportKind.Word or ImportKind.Excel or ImportKind.PowerPoint)
        {
            // S6.17 (O2-O7 A): the Office readers are pure: bytes in, blocks and pictures out
            IReadOnlyList<string>? sheets = null;
            if (kind == ImportKind.Excel)
            {
                var names = OfficeImport.XlsxSheets(bytes);
                if (!names.Ok) return Result<ImportPreview>.Fail(names.Failure!);
                sheets = names.Value;
            }
            var office = kind switch
            {
                ImportKind.Word => OfficeImport.Docx(bytes),
                ImportKind.Excel => OfficeImport.Xlsx(bytes, sheet),
                _ => OfficeImport.Pptx(bytes),
            };
            if (!office.Ok) return Result<ImportPreview>.Fail(office.Failure!);
            var o = office.Value;
            return Result<ImportPreview>.Success(new ImportPreview(project, root, file, kind, o.Blocks, o.Stats, o.Notes, sha, bytes, o.Images, sheets, sheet));
        }
        var text = FileImport.Decode(bytes);
        if (!text.Ok) return Result<ImportPreview>.Fail(text.Failure!);
        if (kind == ImportKind.Svg)
            return NoteStore.CheckSvg(text.Value) is { } why
                ? Result<ImportPreview>.Fail(LeafErrors.BlockInvalid, "svg." + why)
                : Result<ImportPreview>.Success(new ImportPreview(project, root, file, kind, [], none, [], sha, bytes));
        var made = kind switch
        {
            ImportKind.Markdown => FileImport.Markdown(text.Value),
            ImportKind.Csv => FileImport.Csv(text.Value),
            _ => FileImport.Text(text.Value),
        };
        return made.Ok
            ? Result<ImportPreview>.Success(new ImportPreview(project, root, file, kind, made.Value.Blocks, made.Value.Stats, made.Value.Notes, sha, bytes))
            : Result<ImportPreview>.Fail(made.Failure!);
    }

    /// <summary>A listed file of a project folder, read once, outside the lock: the folder checked again (Read on
    /// <paramref name="project"/>), the file through FileOps' checks (inside the folder, no link, as listed), at most
    /// <paramref name="max"/> bytes, and still as listed afterwards (FILE_CHANGED otherwise). 插入圖片 and 插入檔案 both read here.</summary>
    private Result<byte[]> ReadListed(ProjectId project, RootId root, FileEntry file, long max, CancellationToken cancel) =>
        Listed(project, root, file, full =>
        {
            byte[]? bytes = FileOps.ReadAll(full, max, cancel);
            return bytes is null ? Result<byte[]>.Fail(LeafErrors.ArtifactFormat, "too_large") : Result<byte[]>.Success(bytes);
        });

    /// <summary>The one way the editor reaches a listed file (S6.19: an audio file is read as a stream through it):
    /// the checks of <see cref="ReadListed"/>, then <paramref name="read"/> on the file's full path outside the lock,
    /// then FILE_CHANGED when the file is no longer as listed.</summary>
    private Result<T> Listed<T>(ProjectId project, RootId root, FileEntry file, Func<string, Result<T>> read)
    {
        var at = _s.Locked(() =>
        {
            var r = _s.Reg.ResolveRootFor(Me, root, Permission.Read);
            if (!r.Ok) return Result<string>.Fail(r.Failure!);
            if (r.Value.ProjectId != project) return Result<string>.Fail(LeafErrors.WorkspaceMismatch, "other_project");
            return FileOps.Item(r.Value, file);
        });
        if (!at.Ok) return Result<T>.Fail(at.Failure!);
        Result<T> value;
        try { value = read(at.Value); }
        catch (OperationCanceledException) { return Result<T>.Fail(LeafErrors.SourceUnstable, "cancelled"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<T>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
        if (!value.Ok) return value;
        if (FileOps.Changed(file, at.Value)) return Result<T>.Fail(LeafErrors.FileChanged, "item");
        return value;
    }

    /// <summary>插入: the bytes shown become an artifact of the project (no review), and the blocks name it in their
    /// provenance, and the file's source too when it is registered at this version (U2 A). An SVG becomes an SVG block,
    /// a picture a picture block, with <paramref name="alt"/> (the file's name when empty). The note itself is not
    /// saved: the page puts the blocks in, 儲存 saves them.</summary>
    public Result<IReadOnlyList<NoteBlock>> CommitImport(ImportPreview preview, string? alt = null)
    {
        if (preview is null) return Result<IReadOnlyList<NoteBlock>>.Fail(LeafErrors.FieldMissing, "preview");
        if (preview.Kind == ImportKind.Audio) return CommitAudio(preview);
        var sources = _s.Content(preview.Project);
        if (!sources.Ok) return Result<IReadOnlyList<NoteBlock>>.Fail(sources.Failure!);
        var source = sources.Value.Sources.Select(r => r.Source)
            .FirstOrDefault(x => x.RootId == preview.Root && string.Equals(x.RelativePath, preview.File.RelativePath, StringComparison.OrdinalIgnoreCase) && x.Sha256 == preview.Sha256);
        string media = Path.GetExtension(preview.File.Name).Equals(".markdown", StringComparison.OrdinalIgnoreCase) ? "text/markdown" : WorkspaceService.MediaTypeOf(preview.File.Name);
        var art = StoreBytes(preview.Project, preview.File.Name, media, preview.Bytes, preview.Sha256, null);
        if (!art.Ok) return Result<IReadOnlyList<NoteBlock>>.Fail(art.Failure!);
        string artifactRef = "artifact:" + LeafIds.Format(art.Value.Id);
        // S6.17 (O3, O5 A): each picture of an Office file becomes its own artifact, derived from the file's artifact;
        // the picture blocks get its real ID in place of the reader's placeholder
        var pictures = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var image in preview.Images ?? [])
        {
            var stored = StoreBytes(preview.Project, image.FileName, image.MediaType, image.Bytes, Convert.ToHexStringLower(SHA256.HashData(image.Bytes)), art.Value.Id);
            if (!stored.Ok) return Result<IReadOnlyList<NoteBlock>>.Fail(stored.Failure!);
            pictures["artifact:" + image.Placeholder.ToString("D")] = "artifact:" + LeafIds.Format(stored.Value.Id);
        }
        string? sourceRef = source is null ? null : "source:" + LeafIds.Format(source.Id);
        string description = string.IsNullOrWhiteSpace(alt) ? Path.GetFileNameWithoutExtension(preview.File.Name) : alt.Trim();
        if (description.Length > 1000) description = description[..1000];
        IReadOnlyList<NoteBlock> blocks = preview.Kind switch
        {
            ImportKind.Image => [Image(art.Value.Id, description) with { ProvenanceRefs = sourceRef is null ? null : [sourceRef] }],
            ImportKind.Svg => [NoteBlock.Of("svg", new JsonObject { ["artifact_ref"] = artifactRef, ["alt"] = description }) with
                { ProvenanceRefs = sourceRef is null ? null : [sourceRef] }],
            _ => preview.Blocks.Select(b => Placed(b, pictures) with { ProvenanceRefs = sourceRef is null ? [artifactRef] : [sourceRef, artifactRef] }).ToList(),
        };
        return Result<IReadOnlyList<NoteBlock>>.Success(blocks);
    }

    /// <summary>S6.19 (A2-A4 A): the audio file shown becomes an artifact, copied as a stream (the header is checked
    /// again; nobody may write the file meanwhile; FILE_CHANGED when it is no longer as listed), and one audio block
    /// names it, with the file's source in its provenance when registered at this version.</summary>
    private Result<IReadOnlyList<NoteBlock>> CommitAudio(ImportPreview preview)
    {
        string extension = Path.GetExtension(preview.File.Name);
        var stored = Listed(preview.Project, preview.Root, preview.File, full =>
        {
            using var stream = FileOps.OpenShared(full);
            var facts = AudioImport.Probe(stream, extension);
            if (!facts.Ok) return Result<ArtifactInfo>.Fail(facts.Failure!);
            stream.Seek(0, SeekOrigin.Begin);
            return _s.Locked(() =>
            {
                var staged = _s.Artifacts.Stage(Me, preview.Project, new StageRequest(preview.File.Name, facts.Value.MediaType, stream));
                return staged.Ok ? _s.Artifacts.Finalize(Me, staged.Value.Id, reviewRequired: false) : staged;
            });
        });
        if (!stored.Ok) return Result<IReadOnlyList<NoteBlock>>.Fail(stored.Failure!);
        var sources = _s.Content(preview.Project);
        var source = sources.Ok ? sources.Value.Sources.Select(r => r.Source)
            .FirstOrDefault(x => x.RootId == preview.Root && string.Equals(x.RelativePath, preview.File.RelativePath, StringComparison.OrdinalIgnoreCase) && x.Sha256 == stored.Value.Sha256) : null;
        var block = Audio(stored.Value.Id) with { ProvenanceRefs = source is null ? null : ["source:" + LeafIds.Format(source.Id)] };
        return Result<IReadOnlyList<NoteBlock>>.Success([block]);
    }

    /// <summary>S6.19 (A5 A): what an audio block's file is: its artifact (seen by the local person) and its header.</summary>
    public Result<AudioBlockInfo> AudioInfo(NoteBlock block) => _s.Locked(() =>
    {
        if (AudioText.ArtifactOf(block) is not { } id) return Result<AudioBlockInfo>.Fail(LeafErrors.FieldMissing, "block");
        var info = _s.Artifacts.GetArtifact(Me, ArtifactId.FromGuid(id));
        if (!info.Ok) return Result<AudioBlockInfo>.Fail(info.Failure!);
        var open = _s.Artifacts.OpenRead(Me, info.Value.Id);
        if (!open.Ok) return Result<AudioBlockInfo>.Fail(open.Failure!);
        try
        {
            using var stream = open.Value;
            var facts = AudioImport.Probe(stream, Path.GetExtension(info.Value.FileName));
            return facts.Ok ? Result<AudioBlockInfo>.Success(new AudioBlockInfo(info.Value, facts.Value)) : Result<AudioBlockInfo>.Fail(facts.Failure!);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<AudioBlockInfo>.Fail(LeafErrors.BlobMissing, "cannot_read"); }
    });

    /// <summary>A picture block of an Office file with its stored artifact in place of the placeholder.</summary>
    private static NoteBlock Placed(NoteBlock b, Dictionary<string, string> pictures)
    {
        if (b.Kind != "image" || Text(b, "artifact_ref") is not { Length: > 0 } placeholder || !pictures.TryGetValue(placeholder, out var real)) return b;
        var data = (JsonObject)b.Data.DeepClone();
        data["artifact_ref"] = real;
        return b with { Data = data };
    }

    /// <summary>Bytes stored as a ready artifact (no review), checked against <paramref name="sha"/>; derived from
    /// <paramref name="from"/> when given.</summary>
    private Result<ArtifactInfo> StoreBytes(ProjectId project, string name, string media, byte[] bytes, string sha, ArtifactId? from) => _s.Locked(() =>
    {
        using var content = new MemoryStream(bytes, writable: false);
        var staged = _s.Artifacts.Stage(Me, project, new StageRequest(name, media, content,
            Provenance: from is { } f ? [new ProvenanceLink(Relation.DerivedFrom, null, f)] : null));
        if (!staged.Ok) return staged;
        var done = _s.Artifacts.Finalize(Me, staged.Value.Id, reviewRequired: false);
        if (!done.Ok) return done;
        return done.Value.Sha256 == sha ? done : Result<ArtifactInfo>.Fail(LeafErrors.HashMismatch, "artifact");
    });

    /// <summary>複製為 SVG 原始碼 (U7 A): the SVG block's source, read from its artifact and checked safe again.</summary>
    public Result<string> SvgSource(NoteBlock block) => _s.Locked(() => Notes.ReadSvgSource(Me, block));

    /// <summary>An image block's picture (E7 A): the artifact's bytes, at most 20 MB, checked against its SHA-256
    /// (HASH_MISMATCH when the stored file changed). The reading runs outside the lock.</summary>
    public Result<byte[]> ReadImage(ArtifactId artifact, CancellationToken cancel = default)
    {
        var opened = _s.Locked(() =>
        {
            var info = _s.Artifacts.GetArtifact(Me, artifact);
            if (!info.Ok) return Result<(ArtifactInfo, Stream)>.Fail(info.Failure!);
            if (info.Value.Length > FileOps.MaxImageBytes) return Result<(ArtifactInfo, Stream)>.Fail(LeafErrors.ArtifactFormat, "too_large");
            var s = _s.Artifacts.OpenRead(Me, artifact);
            return s.Ok ? Result<(ArtifactInfo, Stream)>.Success((info.Value, s.Value)) : Result<(ArtifactInfo, Stream)>.Fail(s.Failure!);
        });
        if (!opened.Ok) return Result<byte[]>.Fail(opened.Failure!);
        var (a, stream) = opened.Value;
        try
        {
            using (stream)
            {
                using var copy = new MemoryStream();
                var buffer = new byte[1 << 16];
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    copy.Write(buffer, 0, n);
                    if (copy.Length > FileOps.MaxImageBytes) return Result<byte[]>.Fail(LeafErrors.ArtifactFormat, "too_large");
                }
                var bytes = copy.ToArray();
                return Convert.ToHexStringLower(SHA256.HashData(bytes)) == a.Sha256
                    ? Result<byte[]>.Success(bytes) : Result<byte[]>.Fail(LeafErrors.HashMismatch, "artifact");
            }
        }
        catch (OperationCanceledException) { return Result<byte[]>.Fail(LeafErrors.SourceUnstable, "cancelled"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<byte[]>.Fail(LeafErrors.BlobMissing, "cannot_read"); }
    }

    // ------------------------------------------------------------------ the blocks the page makes (E3 A)

    /// <summary>A paragraph with <paramref name="text"/>. Its formatting (marks) is kept only while the text is the
    /// same as <paramref name="before"/>'s; changed text loses it (this stage cannot place formatting).</summary>
    public static NoteBlock Paragraph(NoteBlock? before, string text)
    {
        text ??= "";
        if (before is { Kind: "paragraph", IsUnknown: false } && Text(before, "text") == text) return before;
        return Make(before, "paragraph", new JsonObject { ["text"] = text });
    }

    /// <summary>True when saving <paramref name="text"/> drops <paramref name="before"/>'s formatting (the page says so
    /// first). Links to notes are not formatting: the editor moves them with the text (S6.15).</summary>
    public static bool LosesMarks(NoteBlock? before, string text) =>
        before is { Kind: "paragraph", IsUnknown: false } && before.Data["marks"] is JsonArray marks && marks.Any(m => !IsLink(m))
        && Text(before, "text") != (text ?? "");

    // ------------------------------------------------------------------ links to notes (S6.15 K2, K6 A)

    /// <summary>The kinds whose text can hold links to notes.</summary>
    public static readonly IReadOnlyList<string> LinkKinds = ["paragraph", "heading", "list", "quote"];

    private static bool IsLink(JsonNode? mark) => mark is JsonObject o && o["kind"] is JsonValue k && k.TryGetValue<string>(out var s) && s == "note";

    /// <summary>The block's links, in the editor's text: a list's items joined by "\n" (as the editor shows them).</summary>
    public static IReadOnlyList<TextLink> Links(NoteBlock block)
    {
        if (block is null || block.IsUnknown || !LinkKinds.Contains(block.Kind) || block.Data["marks"] is not JsonArray marks) return [];
        var offsets = new List<int>();
        if (block.Kind == "list")
        {
            int at = 0;
            foreach (var item in block.Data["items"]?.AsArray() ?? [])
            {
                offsets.Add(at);
                at += (item is JsonValue v && v.TryGetValue<string>(out var s) ? s.Length : 0) + 1;
            }
        }
        var list = new List<TextLink>();
        foreach (var m in marks)
        {
            if (!IsLink(m) || m is not JsonObject o) continue;
            if (!LeafIds.TryParse<NoteId>(o["note_id"]?.GetValue<string>(), out var note)) continue;
            int start = Int(o["start"]), end = Int(o["end"]);
            if (block.Kind == "list")
            {
                int item = Int(o["item"]);
                if (item < 0 || item >= offsets.Count) continue;
                start += offsets[item];
                end += offsets[item];
            }
            list.Add(new TextLink(start, end, note));
        }
        return list.OrderBy(l => l.Start).ToList();
    }

    private static int Int(JsonNode? n) => n is JsonValue v ? (v.TryGetValue<long>(out var l) ? (int)l : v.TryGetValue<int>(out var i) ? i : -1) : -1;

    /// <summary>The block with exactly <paramref name="links"/> as its links (its other formatting kept). Links that
    /// are empty, outside the text, overlap an earlier one or (in a list) cross a line are left out. A list's links are
    /// placed by <paramref name="editorText"/>, the text the editor holds (blank lines are dropped from the items, as
    /// <see cref="List"/> does). The same links as before give the block back unchanged.</summary>
    public static NoteBlock WithLinks(NoteBlock block, string editorText, IReadOnlyList<TextLink> links)
    {
        if (block is null || block.IsUnknown || !LinkKinds.Contains(block.Kind)) return block!;
        links ??= [];
        var data = (JsonObject)block.Data.DeepClone();
        var marks = new JsonArray();
        if (data["marks"] is JsonArray old)
            foreach (var m in old) if (!IsLink(m)) marks.Add(m!.DeepClone());
        int taken = -1;
        foreach (var l in links.Where(l => l is not null).OrderBy(l => l.Start).ThenBy(l => l.End))
        {
            if (l.Start < 0 || l.End <= l.Start || l.Start < taken) continue;
            JsonObject? mark;
            if (block.Kind == "list") mark = ListMark(editorText ?? "", l);
            else
            {
                int length = Text(block, "text").Length;
                mark = l.End <= length ? new JsonObject { ["start"] = (long)l.Start, ["end"] = (long)l.End } : null;
            }
            if (mark is null) continue;
            mark["kind"] = "note";
            mark["note_id"] = LeafIds.Format(l.Note);
            marks.Add(mark);
            taken = l.End;
        }
        if (marks.Count == 0) data.Remove("marks");
        else data["marks"] = marks;
        if (JsonNode.DeepEquals(data["marks"], block.Data["marks"]) || SameLinks(block, data)) return block;
        return new NoteBlock(block.Id, block.Kind, block.SchemaVersion, data, block.ProvenanceRefs);
    }

    /// <summary>The same marks in another order (a block read back with its links unchanged).</summary>
    private static bool SameLinks(NoteBlock block, JsonObject data)
    {
        var a = (block.Data["marks"] as JsonArray ?? []).Select(m => m?.ToJsonString()).Order(StringComparer.Ordinal);
        var b = (data["marks"] as JsonArray ?? []).Select(m => m?.ToJsonString()).Order(StringComparer.Ordinal);
        return a.SequenceEqual(b) && JsonNode.DeepEquals(Without(block.Data, "marks"), Without(data, "marks"));
    }

    private static JsonObject Without(JsonObject o, string name)
    {
        var c = (JsonObject)o.DeepClone();
        c.Remove(name);
        return c;
    }

    /// <summary>A list link as an item mark: the line it is on, if it does not cross the line's end and the line is
    /// not blank (blank lines are not items).</summary>
    private static JsonObject? ListMark(string text, TextLink l)
    {
        int item = 0, lineStart = 0;
        while (lineStart <= text.Length)
        {
            int nl = text.IndexOf('\n', lineStart);
            int lineEnd = nl < 0 ? text.Length : nl;
            int contentEnd = lineEnd > lineStart && text[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd;
            bool blank = text[lineStart..contentEnd].Trim().Length == 0;
            if (l.Start >= lineStart && l.Start < Math.Max(contentEnd, lineStart + 1))
                return blank || l.End > contentEnd ? null
                    : new JsonObject { ["item"] = (long)item, ["start"] = (long)(l.Start - lineStart), ["end"] = (long)(l.End - lineStart) };
            if (!blank) item++;
            if (nl < 0) break;
            lineStart = nl + 1;
        }
        return null;
    }

    /// <summary>The links after the text changed from <paramref name="before"/> to <paramref name="after"/>: a link
    /// before the change stays, one after it moves with the text, one the change is inside grows or shrinks with it;
    /// a link the change cuts across is dropped.</summary>
    public static IReadOnlyList<TextLink> Shift(string before, string after, IReadOnlyList<TextLink> links)
    {
        before ??= "";
        after ??= "";
        if (links is null || links.Count == 0 || before == after) return links ?? [];
        int prefix = 0, max = Math.Min(before.Length, after.Length);
        while (prefix < max && before[prefix] == after[prefix]) prefix++;
        int suffix = 0;
        while (suffix < max - prefix && before[before.Length - 1 - suffix] == after[after.Length - 1 - suffix]) suffix++;
        int oldEnd = before.Length - suffix, delta = after.Length - before.Length;
        var list = new List<TextLink>();
        foreach (var l in links)
        {
            if (l.End <= prefix) list.Add(l);
            else if (l.Start >= oldEnd) list.Add(l with { Start = l.Start + delta, End = l.End + delta });
            else if (l.Start <= prefix && l.End >= oldEnd && l.End + delta > l.Start) list.Add(l with { End = l.End + delta });
        }
        return list;
    }

    public static NoteBlock Heading(NoteBlock? before, string text, int level) =>
        Make(before, "heading", new JsonObject { ["text"] = text ?? "", ["level"] = (long)Math.Clamp(level, 1, 6) });

    /// <summary>One item per line (E3 A); blank lines are dropped; at least one item.</summary>
    public static NoteBlock List(NoteBlock? before, bool ordered, string lines)
    {
        var items = (lines ?? "").Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (items.Count == 0) items.Add("");
        return Make(before, "list", new JsonObject { ["ordered"] = ordered, ["items"] = new JsonArray([.. items.Select(i => (JsonNode)JsonValue.Create(i)!)]) });
    }

    public static NoteBlock Quote(NoteBlock? before, string text, string? cite)
    {
        var data = new JsonObject { ["text"] = text ?? "" };
        if (!string.IsNullOrWhiteSpace(cite)) data["cite"] = cite;
        return Make(before, "quote", data);
    }

    /// <summary>Code with the language picked by hand, or none (then the page shows <see cref="CodeLanguage.Detect"/>'s guess).</summary>
    public static NoteBlock Code(NoteBlock? before, string text, string? language)
    {
        var data = new JsonObject { ["text"] = text ?? "" };
        if (!string.IsNullOrWhiteSpace(language)) data["language"] = language.Trim().ToLowerInvariant();
        if (before is { Kind: "code" } && before.Data["filename"] is JsonValue f && f.TryGetValue<string>(out var name)) data["filename"] = name;
        return Make(before, "code", data);
    }

    /// <summary>A table: the column names (types kept by position when the column count is the same) and the rows,
    /// each as wide as the columns.</summary>
    public static NoteBlock Table(NoteBlock? before, IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var oldColumns = before is { Kind: "table" } && before.Data["columns"] is JsonArray oc ? oc : null;
        var cols = new JsonArray();
        for (int i = 0; i < columns.Count; i++)
        {
            var c = new JsonObject { ["name"] = columns[i] ?? "" };
            if (oldColumns is not null && oldColumns.Count == columns.Count && oldColumns[i] is JsonObject o && o["type"] is JsonValue t && t.TryGetValue<string>(out var type))
                c["type"] = type;
            cols.Add(c);
        }
        var body = new JsonArray();
        foreach (var row in rows)
            body.Add(new JsonArray([.. Enumerable.Range(0, columns.Count).Select(i => (JsonNode)JsonValue.Create(i < row.Count ? row[i] ?? "" : "")!)]));
        return Make(before, "table", new JsonObject { ["columns"] = cols, ["rows"] = body });
    }

    /// <summary>A picture block for an artifact made by <see cref="InsertImage"/>; the description is required (E7 A).</summary>
    public static NoteBlock Image(ArtifactId artifact, string alt) =>
        NoteBlock.Of("image", new JsonObject { ["artifact_ref"] = "artifact:" + LeafIds.Format(artifact), ["alt"] = alt ?? "" });

    /// <summary>S6.19: an audio block for an artifact made by 插入檔案… (the whole file; no clip).</summary>
    /// <summary>S6.83h (H11 A): a link to a file that is a source of the project (the source_embed kind that the format has had
    /// since S6.5; nothing new is stored).</summary>
    public static NoteBlock SourceLink(SourceId source) =>
        NoteBlock.Of("source_embed", new JsonObject { ["source_ref"] = "source:" + LeafIds.Format(source) });

    public static NoteBlock Audio(ArtifactId artifact) =>
        NoteBlock.Of("audio", new JsonObject { ["artifact_ref"] = "artifact:" + LeafIds.Format(artifact) });

    /// <summary>S6.19 (A6 A): the block with its clip set (設為開始／設為結束) or cleared (null). The same ID and
    /// provenance; the caller keeps the start before the end (BLOCK_INVALID on saving otherwise).</summary>
    public static NoteBlock WithClip(NoteBlock block, long? startMs, long? endMs)
    {
        var data = (JsonObject)block.Data.DeepClone();
        data.Remove("start_ms");
        data.Remove("end_ms");
        if (startMs is { } s) data["start_ms"] = Math.Max(0, s);
        if (endMs is { } e) data["end_ms"] = Math.Max(0, e);
        return new NoteBlock(block.Id, block.Kind, block.SchemaVersion, data, block.ProvenanceRefs);
    }

    /// <summary>The text of a string field ("" when missing).</summary>
    public static string Text(NoteBlock block, string field) =>
        block.Data[field] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    /// <summary>The same ID and provenance as <paramref name="before"/> when it is the same kind, else a new block.</summary>
    private static NoteBlock Make(NoteBlock? before, string kind, JsonObject data) =>
        before is not null && !before.IsUnknown && before.Kind == kind
            ? new NoteBlock(before.Id, kind, BlockKinds.Version, data, before.ProvenanceRefs)
            : NoteBlock.Of(kind, data);

    private static Failure? Check(IReadOnlyList<NoteBlock> blocks)
    {
        foreach (var b in blocks)
            if (!b.IsUnknown && BlockKinds.Validate(b) is { } bad) return bad;
        return null;
    }

    private DateTimeOffset Ends() => _s.Reg.Clock.GetUtcNow().AddDays(TempDays);
}
