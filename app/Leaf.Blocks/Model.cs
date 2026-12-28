using System.Text.Json.Nodes;
using Leaf.Contracts;

namespace Leaf.Blocks;

/// <summary>S6.5 B7 A, V5.5 section 7: the seven kinds of note memory.
/// <list type="bullet">
/// <item>Pinned, ProjectKnowledge: only a person changes them; an agent only proposes.</item>
/// <item>GeneratedDraft: says who made it (generated_by); only a person promotes it.</item>
/// <item>Temp: has an end date; when it passes the note is archived (hidden, kept).</item>
/// <item>Cache: rebuildable; the only kind ever deleted.</item>
/// <item>TaskMemory, Evidence: show tasks and artifacts by reference; their state is read live.</item>
/// </list></summary>
public enum Lifecycle { Pinned, GeneratedDraft, Temp, Cache, TaskMemory, Evidence, ProjectKnowledge }

/// <summary>One block (V5.5 section 6): its ID, kind, schema version, data and provenance references
/// (<c>source:&lt;id&gt;</c> or <c>artifact:&lt;id&gt;</c>).
/// A block of a kind or version this Leaf does not know is kept exactly as it was read (<see cref="Raw"/>) and can
/// be viewed, moved or removed, never changed (B5 A).</summary>
public sealed record NoteBlock(Guid Id, string Kind, int SchemaVersion, JsonObject Data, IReadOnlyList<string>? ProvenanceRefs = null)
{
    /// <summary>The block's JSON exactly as stored, for a block this Leaf does not understand; null otherwise. Only
    /// the store sets it (a caller cannot make up an unknown block).</summary>
    public string? Raw { get; internal init; }

    public bool IsUnknown => Raw is not null;

    /// <summary>A new block of a known kind, version 1, with a new ID.</summary>
    public static NoteBlock Of(string kind, JsonObject data, params string[] provenance) =>
        new(Guid.CreateVersion7(), kind, 1, data, provenance);
}

public sealed record BlockDocument(IReadOnlyList<NoteBlock> Blocks);

public sealed record NoteInfo(NoteId Id, ProjectId ProjectId, string Title, Lifecycle Lifecycle, int Revision, string? GeneratedBy,
    DateTimeOffset? ExpiresAt, bool Archived, BlockDocument Document);

public sealed record RevisionInfo(int Number, string AuthorId, ActorType AuthorType, string? ProposedBy, string Reason, string Sha256,
    DateTimeOffset CreatedAt);

public enum ProposalState { Open, Accepted, Rejected }

public sealed record ProposalInfo(Guid Id, NoteId NoteId, int BaseRevision, string ProposedBy, ProposalState State, string? DecidedBy,
    BlockDocument Document);

public enum ChangeKind { Added, Removed, Changed, Moved }

/// <summary>One difference between two versions, by block ID (B6 A).</summary>
public sealed record BlockChange(Guid BlockId, ChangeKind Kind);

public sealed record ArchiveReport(IReadOnlyList<NoteId> Archived);

public sealed record PurgeReport(IReadOnlyList<NoteId> Deleted);

/// <summary>An artifact a note refers to whose content is missing or wrong (B7 A: evidence is checked when it is
/// opened). <see cref="Code"/> is the error code.</summary>
public sealed record BrokenReference(Guid BlockId, ArtifactId Artifact, string Code);

/// <summary>S6.5 B8 A: what <see cref="BlockCopy.CopyAs"/> can produce.</summary>
public enum CopyFormat { PlainText, Markdown, Tsv, Csv, Html, FencedMarkdown, Latex, GraphJson, Mermaid, SvgSource, Rtf, MathMl, Omml, Png, Visio }

/// <summary>One copy format for a block kind: available, or not yet and why (V5.5 section 6.2).</summary>
public sealed record CopyCapability(CopyFormat Format, bool Enabled, string? Reason);

/// <summary>Where a code language came from (V5.5 section 6.3), in the order they are tried.</summary>
public enum LanguageSource { Manual, Extension, Fence, Content, None }

public sealed record LanguageGuess(string Language, LanguageSource Source, double Confidence);

public sealed record BacklinkInfo(NoteId Note, string Title, Lifecycle Lifecycle, int Revision);
