using DuplexScanPDF.Notes.Index;

namespace DuplexScanPDF.Notes.Links;

public sealed record GraphNode(Guid Id, string Title, string Path);
public sealed record GraphEdge(Guid From, Guid To, string Label, string Context);
/// <summary>A link to a title no note has yet (shown dashed; clicking offers to create the note).</summary>
public sealed record UnresolvedLink(Guid From, string Target, string Context);
public sealed record Backlink(GraphNode Source, string Context);

/// <summary>Links, backlinks and graph over verified .tnote entries and (LN1, M3 A) Markdown notes of the index.
/// .tnote titles and .md file names share one name space; a Markdown note's aliases name it too, and
/// <c>[[資料夾/筆記]]</c> names a Markdown note by its path under its root. Rules are those of
/// test_notes' KnowledgeGraphIndex: titles compare after trim + NFC, ignoring case; a title shared by
/// two notes is ambiguous and is not linked (reported in <see cref="Issues"/>) unless the link carries
/// the NC-D3 short ID of exactly one of them; self links are dropped; one edge per (from, to). Read only.</summary>
public sealed class LinkGraph
{
    /// <summary>NC-D7 (CONFIRMED 2026-11-11): the graph draws at most 2,000 notes; above that only a local graph.
    /// (test_notes R5-J used 80.)</summary>
    public const int DefaultMaxDocuments = 2000;
    public IReadOnlyList<GraphNode> Nodes { get; }
    public IReadOnlyList<GraphEdge> Edges { get; }
    public IReadOnlyList<UnresolvedLink> Unresolved { get; }
    public IReadOnlyList<string> Issues { get; }
    private readonly Dictionary<Guid, GraphNode> _byId;

    private LinkGraph(List<GraphNode> nodes, List<GraphEdge> edges, List<UnresolvedLink> unresolved, List<string> issues)
    {
        Nodes = nodes; Edges = edges; Unresolved = unresolved; Issues = issues;
        _byId = nodes.ToDictionary(n => n.Id);
    }

    public static LinkGraph Build(IEnumerable<NoteIndexEntry> entries, int maxDocuments = DefaultMaxDocuments)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var sources = entries.Where(e => e.IsLinkedNote)
            .OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToList();
        if (sources.Count > maxDocuments)
            throw new InvalidDataException($"GRAPH_LIMIT: {sources.Count} notes > {maxDocuments}.");
        var issues = new List<string>();
        var docs = new List<(GraphNode Node, NoteIndexEntry Entry)>();
        var ids = new HashSet<Guid>();
        foreach (var e in sources)
        {
            if (!ids.Add(e.DocumentId))
            {
                issues.Add("Duplicate document identity: " + System.IO.Path.GetFileName(e.Path));
                continue;
            }
            docs.Add((new GraphNode(e.DocumentId, e.Title, e.Path), e));
        }
        var titles = Names(docs);
        var paths = docs.Where(d => d.Entry.IsMarkdownNote)
            .GroupBy(d => d.Entry.RelativeKey, WikiLinks.TitleComparer)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Node).ToList(), WikiLinks.TitleComparer);
        var edges = new List<GraphEdge>();
        var unresolved = new List<UnresolvedLink>();
        var ambiguousReported = new HashSet<string>(WikiLinks.TitleComparer);
        foreach (var (node, entry) in docs)
        {
            var targets = new HashSet<Guid>();
            foreach (var link in entry.Links)
            {
                if (!titles.TryGetValue(link.Target, out var candidates) &&
                    !(entry.IsMarkdownNote && link.Target.Contains('/', StringComparison.Ordinal) && paths.TryGetValue(link.Target, out candidates)))
                {
                    unresolved.Add(new UnresolvedLink(node.Id, link.Target, link.Context));
                    continue;
                }
                if (candidates.Count != 1)
                {
                    var byId = link.IdPrefix is null ? new List<GraphNode>() : candidates.Where(c => WikiLinks.MatchesShortId(c.Id, link.IdPrefix)).ToList();
                    if (byId.Count != 1)
                    {
                        if (ambiguousReported.Add(link.Target)) issues.Add("Ambiguous WikiLink target: " + link.Target);
                        continue;
                    }
                    candidates = byId;
                }
                var target = candidates[0].Id;
                if (target != node.Id && targets.Add(target))
                    edges.Add(new GraphEdge(node.Id, target, link.Target, link.Context));
            }
        }
        return new LinkGraph(docs.Select(d => d.Node).ToList(), edges, unresolved, issues);
    }

    /// <summary>Every name of every note: .tnote titles, .md file names and .md aliases (a note listed once per name).</summary>
    private static Dictionary<string, List<GraphNode>> Names(IEnumerable<(GraphNode Node, NoteIndexEntry Entry)> docs)
    {
        var names = new Dictionary<string, List<GraphNode>>(WikiLinks.TitleComparer);
        foreach (var (node, entry) in docs)
        {
            var own = new HashSet<string>(WikiLinks.TitleComparer) { WikiLinks.NormalizeTitle(node.Title) };
            foreach (string alias in entry.Aliases) own.Add(WikiLinks.NormalizeTitle(alias));
            foreach (string name in own)
            {
                if (!names.TryGetValue(name, out var list)) names[name] = list = [];
                list.Add(node);
            }
        }
        return names;
    }

    public IReadOnlyList<Backlink> Backlinks(Guid target) =>
        Edges.Where(e => e.To == target && _byId.ContainsKey(e.From))
            .Select(e => new Backlink(_byId[e.From], e.Context))
            .OrderBy(b => b.Source.Title, StringComparer.CurrentCultureIgnoreCase).ToList();

    public IReadOnlyList<GraphNode> Outgoing(Guid source) =>
        Edges.Where(e => e.From == source).Select(e => _byId[e.To]).ToList();

    /// <summary>Notes with no link in or out.</summary>
    public IReadOnlyList<GraphNode> Orphans()
    {
        var linked = new HashSet<Guid>();
        foreach (var e in Edges) { linked.Add(e.From); linked.Add(e.To); }
        return Nodes.Where(n => !linked.Contains(n.Id)).ToList();
    }

    /// <summary>The local graph: <paramref name="center"/> and notes within <paramref name="depth"/> links (either direction).</summary>
    public (IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges) Neighborhood(Guid center, int depth)
    {
        if (depth is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(depth));
        if (!_byId.ContainsKey(center)) return ([], []);
        var reached = new HashSet<Guid> { center };
        var frontier = new HashSet<Guid> { center };
        for (int d = 0; d < depth; d++)
        {
            var next = new HashSet<Guid>();
            foreach (var e in Edges)
            {
                if (frontier.Contains(e.From) && reached.Add(e.To)) next.Add(e.To);
                if (frontier.Contains(e.To) && reached.Add(e.From)) next.Add(e.From);
            }
            frontier = next;
        }
        return (Nodes.Where(n => reached.Contains(n.Id)).ToList(),
                Edges.Where(e => reached.Contains(e.From) && reached.Contains(e.To)).ToList());
    }
}

public sealed record TitleSuggestion(string Title, Guid DocumentId, string Path, bool Ambiguous);

/// <summary>Candidates for <c>[[</c> autocomplete: titles that start with the typed text first, then titles containing it.</summary>
public static class TitleSuggestions
{
    public static IReadOnlyList<TitleSuggestion> Find(IEnumerable<NoteIndexEntry> entries, string typed, int max = 20)
    {
        string q = WikiLinks.NormalizeTitle(typed);
        var notes = entries.Where(e => e.IsLinkedNote).ToList();
        var counts = notes.GroupBy(e => WikiLinks.NormalizeTitle(e.Title), WikiLinks.TitleComparer)
            .ToDictionary(g => g.Key, g => g.Count(), WikiLinks.TitleComparer);
        return notes
            .Select(e => (e, title: WikiLinks.NormalizeTitle(e.Title)))
            .Where(x => WikiLinks.IsLinkableTitle(x.title) &&
                        (q.Length == 0 || x.title.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => x.title.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenByDescending(x => x.e.ModifiedUtc ?? DateTimeOffset.MinValue)
            .Take(max)
            .Select(x => new TitleSuggestion(x.title, x.e.DocumentId, x.e.Path, counts[x.title] > 1))
            .ToList();
    }
}

public sealed record RenameTarget(string Path, Guid DocumentId, string Title, int Links);
public sealed record RenamePlan(string OldTitle, string NewTitle, IReadOnlyList<RenameTarget> Notes, IReadOnlyList<string> Problems)
{
    public bool CanApply => Problems.Count == 0;
}

/// <summary>N3 / NC-D4: before renaming a note, list the other notes whose <c>[[old title]]</c> would need
/// to change. Only a plan: nothing is written here. Applying it (one atomic save per note, after the user
/// confirms, with a recovery point) is N3 and waits for NC-D4.</summary>
public static class RenamePlanner
{
    public static RenamePlan Plan(IEnumerable<NoteIndexEntry> entries, Guid renamed, string newTitle)
    {
        var notes = entries.Where(e => e.IsLinkedNote).ToList();
        var problems = new List<string>();
        var self = notes.FirstOrDefault(e => e.DocumentId == renamed);
        if (self is null) return new RenamePlan("", newTitle, [], ["NOTE_NOT_IN_INDEX"]);
        if (!self.IsVerifiedNote && !self.IsMarkdownNote) return new RenamePlan(self.Title, newTitle, [], ["NOTE_NOT_RENAMEABLE"]);
        string oldTitle = WikiLinks.NormalizeTitle(self.Title), title = WikiLinks.NormalizeTitle(newTitle);
        if (!WikiLinks.IsLinkableTitle(title)) problems.Add("NEW_TITLE_NOT_LINKABLE");
        if (self.IsMarkdownNote && WikiLinks.IsLinkableTitle(title))
        {
            // LN2 (E11 A): a Markdown note's title is its file name, so the new one must be usable as one and free
            if (!string.Equals(Markdown.MdNoteFiles.FileTitle(title), title, StringComparison.Ordinal)) problems.Add("NEW_TITLE_NOT_FILE");
            else
            {
                string target = Markdown.MdNoteFiles.RenamedPath(self, title);
                if ((File.Exists(target) || Directory.Exists(target)) && !string.Equals(Path.GetFullPath(target), Path.GetFullPath(self.Path), StringComparison.OrdinalIgnoreCase))
                    problems.Add("NEW_FILE_EXISTS");
            }
        }
        if (notes.Any(e => e.DocumentId != renamed && (WikiLinks.TitleComparer.Equals(WikiLinks.NormalizeTitle(e.Title), title) ||
                                                        e.Aliases.Any(a => WikiLinks.TitleComparer.Equals(a, title)))))
            problems.Add("NEW_TITLE_TAKEN");
        if (notes.Count(e => WikiLinks.TitleComparer.Equals(WikiLinks.NormalizeTitle(e.Title), oldTitle) ||
                             e.Aliases.Any(a => WikiLinks.TitleComparer.Equals(a, oldTitle))) > 1)
            problems.Add("OLD_TITLE_AMBIGUOUS");
        var targets = notes.Where(e => e.DocumentId != renamed)
            .Select(e => new RenameTarget(e.Path, e.DocumentId, e.Title,
                e.Links.Count(l => WikiLinks.TitleComparer.Equals(l.Target, oldTitle))))
            .Where(t => t.Links > 0)
            .OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();
        return new RenamePlan(oldTitle, title, targets, problems);
    }
}
