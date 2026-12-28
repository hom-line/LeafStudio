using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Search;

/// <summary>What is searched (G3 A).</summary>
public enum SearchKind { Note, Artifact, Source }

/// <summary>S6.6 G6 A: the layers, searched in this order.</summary>
public enum SearchLayer { Pinned = 1, ApprovedArtifact = 2, Reference = 3, Draft = 4, Cache = 5 }

/// <summary>Options of <see cref="SearchIndex.Search"/>: one project only, some kinds only, archived notes too, and the
/// page (at most <see cref="SearchIndex.MaxPage"/> hits).</summary>
public sealed record SearchOptions(ProjectId? Project = null, IReadOnlyList<SearchKind>? Kinds = null, bool IncludeArchived = false,
    int Offset = 0, int Limit = 20);

/// <summary>One hit (G6 A). <see cref="BlockId"/> is the note block (null for a note's title, an artifact, a source);
/// <see cref="Version"/> is the note's revision, the artifact's or the source's version; <see cref="SourceRefs"/> are
/// the sources and artifacts the hit depends on ("source:&lt;id&gt;", "artifact:&lt;id&gt;").</summary>
public sealed record SearchHit(SearchKind Kind, Guid ItemId, ProjectId ProjectId, string Title, Guid? BlockId, string Snippet,
    SearchLayer Layer, string ReviewStatus, bool Stale, int Version, IReadOnlyList<string> SourceRefs, int Matches);

/// <summary>A page of hits and how many there are in all, counting only what the actor may read.</summary>
public sealed record SearchPage(IReadOnlyList<SearchHit> Hits, int Total);

public sealed record RebuildReport(int Notes, int Artifacts, int Sources, int Documents);

/// <summary>S6.6 G8 A (V5.5 section 7.1): what a cache key is made of. <see cref="SourceSha256"/> is the hash of the
/// source bytes or fragment; <see cref="SourceRevision"/> its version; the tool and its version, the model and its
/// version (both or neither), the parameters (a JSON object; key order and spaces do not matter), the prompt's hash,
/// the review revision and the policy scope (for example the project and grants it was made under).</summary>
public sealed record CacheKeyParts(string SourceSha256, string SourceRevision, string ToolId, string ToolVersion, string PolicyScope,
    string? ModelId = null, string? ModelVersion = null, string? ParametersJson = null, string? PromptSha256 = null, int? ReviewRevision = null);

/// <summary>What a cache entry depends on. Each source is one version (the entry is stale once that path has a newer
/// version); each note at the revision it had; each grant must stay valid.</summary>
public sealed record CacheDependencies(IReadOnlyList<SourceId>? Sources = null, IReadOnlyList<(NoteId Note, int Revision)>? Notes = null,
    IReadOnlyList<GrantId>? Grants = null);

/// <summary>A cache entry: the key, the cache note or artifact it names, what it was made with and whether it is still
/// valid (<see cref="InvalidReason"/> is why not).</summary>
public sealed record CacheEntry(string Key, ProjectId ProjectId, SearchKind TargetKind, Guid TargetId, string ToolId, string ToolVersion,
    string? ModelId, string? ModelVersion, bool Valid, string? InvalidReason);

public sealed record InvalidationReport(IReadOnlyList<(string Key, string Reason)> Invalidated);
