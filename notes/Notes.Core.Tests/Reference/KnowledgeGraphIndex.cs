using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TestNotes.DocumentCore;

public sealed record KnowledgeNode(Guid DocumentId, string Title, string Path);
public sealed record KnowledgeEdge(Guid From, Guid To, string Label);
public sealed record KnowledgeGraphSnapshot(
    IReadOnlyList<KnowledgeNode> Nodes, IReadOnlyList<KnowledgeEdge> Edges,
    IReadOnlyList<string> Issues)
{
    public IReadOnlyList<KnowledgeNode> Backlinks(Guid target) =>
        Nodes.Where(n => Edges.Any(e => e.To == target && e.From == n.DocumentId)).ToList();
}

/// <summary>Strictly read-only knowledge graph from verified local .tnote files and [[title]] links.
/// Duplicate titles remain ambiguous rather than silently connecting the wrong notes.</summary>
public static class KnowledgeGraphIndex
{
    public const int MaxDocuments = 80;
    private static readonly Regex Wiki = new(@"\[\[([^\[\]\r\n]{1,100})\]\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static KnowledgeGraphSnapshot Build(IEnumerable<NotesCenterEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var sources = entries.Where(x => x.Kind == ".tnote" && x.Status == "VERIFIED")
            .OrderBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ToList();
        if (sources.Count > MaxDocuments) throw new InvalidDataException("Graph document limit exceeded.");
        if (sources.Select(x => x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != sources.Count)
            throw new InvalidDataException("Duplicate graph file path.");
        var docs = new List<(KnowledgeNode Node, NoteDocument Doc)>();
        var issues = new List<string>();
        foreach (var e in sources)
        {
            try
            {
                var loaded = NoteArchive.Load(e.Path);
                string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(e.Path)));
                if (e.DocumentId != loaded.Document.Id ||
                    !string.Equals(hash, e.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Note changed since scan.");
                if (docs.Any(d => d.Node.DocumentId == e.DocumentId))
                    throw new InvalidDataException("Duplicate document identity.");
                docs.Add((new(e.DocumentId, loaded.Document.Title, e.Path), loaded.Document));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            { issues.Add(Path.GetFileName(e.Path) + ": " + ex.Message); }
        }
        var titles = docs.GroupBy(x => x.Node.Title.Trim().Normalize(NormalizationForm.FormC),
            StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(),
                StringComparer.OrdinalIgnoreCase);
        var edges = new List<KnowledgeEdge>();
        foreach (var (node, doc) in docs)
        {
            var targets = new HashSet<Guid>();
            var textParts = doc.Pages.SelectMany(p =>
                new[]{ p.FlowText ?? "" }.Concat(p.Layers.Where(l => l.IsVisible)
                    .SelectMany(l => l.Elements).OfType<TextElement>().Select(t => t.Text)));
            foreach (var text in textParts)
            {
                foreach (Match match in Wiki.Matches(text).Cast<Match>().Take(200))
                {
                    string title = match.Groups[1].Value.Split('|', 2)[0].Trim()
                        .Normalize(NormalizationForm.FormC);
                    if (!titles.TryGetValue(title, out var candidates)) continue;
                    if (candidates.Count != 1)
                    {
                        issues.Add("Ambiguous WikiLink target: " + title);
                        continue;
                    }
                    var target = candidates[0].Node.DocumentId;
                    if (target != node.DocumentId && targets.Add(target))
                        edges.Add(new(node.DocumentId, target, title));
                }
            }
        }
        return new(docs.Select(x=>x.Node).ToArray(), edges, issues);
    }
}
