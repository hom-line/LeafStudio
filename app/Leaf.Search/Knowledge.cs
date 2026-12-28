using System.Globalization;
using System.Text;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Search;

/// <summary>S6.46 (K3 A): what counts in the knowledge base of a project, and how much is given back.</summary>
public sealed record KnowledgeOptions(bool Notes = true, bool Artifacts = true, bool Sources = true, int Limit = 4, int MaxChars = 600, int PerItem = 2)
{
    public const int MaxLimit = 10, MaxMaxChars = 2000;
}

/// <summary>One passage found: the note (and its block), the approved artifact or the source (and its PDF page; 0: not a PDF).</summary>
public sealed record Passage(SearchKind Kind, Guid ItemId, string Title, Guid? BlockId, int Page, string Text, double Score, bool Pinned);

/// <summary>The passages, best first, and how many were looked at.</summary>
public sealed record KnowledgePage(IReadOnlyList<Passage> Passages, int Looked);

/// <summary>What counts in the knowledge base of a project (K7 A): notes that are not drafts, caches or archived; approved artifacts;
/// the newest version of each source.</summary>
public sealed record KnowledgeCount(int Notes, int Artifacts, int Sources)
{
    public int Total => Notes + Artifacts + Sources;
}

/// <summary>S6.46 (K3 A): Okapi BM25 (k1 = 1.2, b = 0.75), the statistics taken from the passages that have at least one of the words.</summary>
public static class Bm25
{
    public const double K1 = 1.2, B = 0.75, PinnedBoost = 1.2;

    /// <summary>idf = ln(1 + (n − df + 0.5) / (df + 0.5)): never below 0.</summary>
    public static double Idf(int n, int df) => Math.Log(1 + (n - df + 0.5) / (df + 0.5));

    /// <summary>The score of one passage of <paramref name="length"/> tokens, with <paramref name="tf"/> of each word.</summary>
    public static double Score(IReadOnlyList<(int Tf, double Idf)> words, int length, double averageLength)
    {
        double score = 0;
        foreach (var (tf, idf) in words)
            if (tf > 0) score += idf * tf * (K1 + 1) / (tf + K1 * (1 - B + B * length / Math.Max(averageLength, 1)));
        return score;
    }

    /// <summary>The words of a question: its tokens (English and numbers as words, CJK two by two; a CJK character alone is not a word),
    /// each once, at most 32.</summary>
    public static List<string> Words(string query) => SearchText.Tokens(SearchText.Normalize(query), loneCjk: false).Distinct(StringComparer.Ordinal).Take(32).ToList();

    /// <summary>Text cut into passages of at most <paramref name="max"/> characters, at paragraphs, then at the end of sentences.</summary>
    public static List<string> Split(string text, int max)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 10);
        var passages = new List<string>();
        var current = new StringBuilder();
        void Flush()
        {
            if (current.ToString().Trim() is { Length: > 0 } t) passages.Add(t);
            current.Clear();
        }
        foreach (string raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) { if (current.Length > max / 2) Flush(); continue; }
            if (current.Length > 0 && current.Length + 1 + line.Length > max) Flush();
            while (line.Length > max)
            {
                int cut = line.LastIndexOfAny(['。', '！', '？', '.', '!', '?', '；', ';'], max - 1, max / 2) + 1;
                if (cut <= 0) cut = max;
                if (char.IsHighSurrogate(line[cut - 1])) cut--;
                current.Append(line[..cut]);
                Flush();
                line = line[cut..].TrimStart();
            }
            if (current.Length > 0) current.Append('\n');
            current.Append(line);
        }
        Flush();
        return passages;
    }
}

public sealed partial class SearchIndex
{
    public const int MaxLooked = 2000;

    /// <summary>S6.46 (K3 A): the passages of <paramref name="project"/> most like <paramref name="query"/>: a passage needs only some of the
    /// words. Notes come from this index (their blocks); approved artifacts and sources from <paramref name="texts"/>, the words Leaf Studio
    /// has read from inside them (null, or not read yet: they are left out). REGISTRY_NOT_FOUND when the actor cannot read the project.</summary>
    public Result<KnowledgePage> Retrieve(ActorContext actor, ProjectId project, string query, KnowledgeOptions? options = null, TextCache? texts = null)
    {
        options ??= new KnowledgeOptions();
        if (options.Limit is < 1 or > KnowledgeOptions.MaxLimit || options.MaxChars is < 100 or > KnowledgeOptions.MaxMaxChars || options.PerItem < 1)
            return Result<KnowledgePage>.Fail(LeafErrors.SearchQueryInvalid, "options");
        if (string.IsNullOrWhiteSpace(query) || query.Length > MaxQuery || query.Any(char.IsControl)) return Result<KnowledgePage>.Fail(LeafErrors.SearchQueryInvalid, "length");
        var words = Bm25.Words(query);
        string match = string.Join(" OR ", words.Select(w => "\"" + w + "\""));
        // agy S6.46 #4: only the permission, catching up the index and reading the rows are done in the database's transaction;
        // the text cache, the cutting and the scores after it
        var read = Write(() =>
        {
            string pid = Readable(actor, project)[0];
            var notes = new List<(string Item, string Title, string Block, string Text, bool Pinned)>();
            var files = new Dictionary<string, List<(SearchKind Kind, Guid Id, string Name)>>(StringComparer.OrdinalIgnoreCase);
            if (words.Count == 0) return Result<(List<(string, string, string, string, bool)>, Dictionary<string, List<(SearchKind, Guid, string)>>)>.Success((notes, files));
            Refresh();
            if (options.Notes)
            {
                // agy S6.46 #5: drafts, caches and what is archived are left out before the limit; the newest blocks first
                var facts = new Dictionary<string, NoteFacts?>(StringComparer.Ordinal);
                foreach (var r in Db.Query("SELECT d.item_id, d.block_id, d.text FROM search_docs d JOIN notes n ON n.id = d.item_id WHERE d.kind = 'note' AND d.project_id = ? " +
                                           "AND d.block_id IS NOT NULL AND n.archived_at IS NULL AND n.lifecycle NOT IN ('generated_draft', 'cache') " +
                                           "AND d.id IN (SELECT docid FROM search_fts WHERE search_fts MATCH ?) ORDER BY d.id DESC LIMIT " + Text(MaxLooked), pid, match))
                {
                    if (!facts.TryGetValue(r[0]!, out var f)) facts[r[0]!] = f = LoadNote(r[0]!);
                    if (f is null || f.Archived || f.CacheInvalid || f.Lifecycle is "generated_draft" or "cache") continue;
                    notes.Add((r[0]!, f.Title, r[1]!, r[2]!, f.Lifecycle is "pinned" or "project_knowledge"));
                }
            }
            if (texts is not null && (options.Artifacts || options.Sources))
            {
                void Have(string sha, SearchKind kind, string id, string name)
                {
                    if (!files.TryGetValue(sha, out var list)) files[sha] = list = [];
                    list.Add((kind, Guid.Parse(id), name));
                }
                if (options.Artifacts)
                    foreach (var a in Db.Query("SELECT id, file_name, sha256 FROM artifacts WHERE project_id = ? AND state = 'approved' AND id NOT IN " + Schema.Refused + " ORDER BY id", pid))
                        Have(a[2]!, SearchKind.Artifact, a[0]!, a[1]!);
                if (options.Sources)
                    foreach (var s in Db.Query("SELECT s.id, s.relative_path, s.sha256 FROM sources s WHERE s.project_id = ? AND NOT " + Schema.Cancelled("s") +
                                               " AND NOT EXISTS (SELECT 1 FROM sources n WHERE n.root_id = s.root_id AND n.relative_path = s.relative_path AND n.version > s.version) ORDER BY s.id", pid))
                        Have(s[2]!, SearchKind.Source, s[0]!, s[1]!.Replace('\\', '/'));
            }
            return Result<(List<(string, string, string, string, bool)>, Dictionary<string, List<(SearchKind, Guid, string)>>)>.Success((notes, files));
        });
        if (!read.Ok) return Result<KnowledgePage>.Fail(read.Failure!);
        if (words.Count == 0) return Result<KnowledgePage>.Success(new KnowledgePage([], 0));
        var (noteRows, fileRows) = read.Value;
        var found = new List<(SearchKind Kind, Guid Item, string Title, Guid? Block, int Page, string Text, bool Pinned)>();
        foreach (var (item, title, block, text, pinned) in noteRows)
            foreach (string piece in Bm25.Split(text, options.MaxChars))
                found.Add((SearchKind.Note, Guid.Parse(item), title, Guid.Parse(block), 0, piece, pinned));
        if (texts is not null && fileRows.Count > 0)
        {
            IReadOnlyList<TextCache.Found> parts;
            try { parts = texts.Candidates(match, [.. fileRows.Keys], MaxLooked); }
            catch (InvalidOperationException) { parts = []; }      // the text cache is only a cache: without it, notes only
            foreach (var part in parts)
                if (fileRows.TryGetValue(part.Sha256, out var owners))
                    foreach (var (kind, id, name) in owners)
                        foreach (string piece in Bm25.Split(part.Text, options.MaxChars))
                            found.Add((kind, id, name, null, part.Page, piece, false));
        }

        // the statistics of the passages that have at least one word
        var scored = new List<(int Index, int Length, Dictionary<string, int> Tf)>();
        for (int i = 0; i < found.Count; i++)
        {
            var tokens = SearchText.Tokens(SearchText.Normalize(found[i].Text));
            var tf = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string t in tokens)
                if (words.Contains(t)) tf[t] = tf.GetValueOrDefault(t) + 1;
            if (tf.Count > 0) scored.Add((i, tokens.Count, tf));
        }
        if (scored.Count == 0) return Result<KnowledgePage>.Success(new KnowledgePage([], 0));
        double average = scored.Average(s => (double)s.Length);
        var idf = words.ToDictionary(w => w, w => Bm25.Idf(scored.Count, scored.Count(s => s.Tf.ContainsKey(w))), StringComparer.Ordinal);
        var ranked = scored.Select(s =>
        {
            var f = found[s.Index];
            double score = Bm25.Score([.. words.Select(w => (s.Tf.GetValueOrDefault(w), idf[w]))], s.Length, average) * (f.Pinned ? Bm25.PinnedBoost : 1);
            return new Passage(f.Kind, f.Item, f.Title, f.Block, f.Page, f.Text, Math.Round(score, 6), f.Pinned);
        }).OrderByDescending(p => p.Score).ThenBy(p => p.Kind).ThenBy(p => p.ItemId).ThenBy(p => p.BlockId ?? Guid.Empty).ThenBy(p => p.Page).ThenBy(p => p.Text, StringComparer.Ordinal);

        var picked = new List<Passage>();
        var per = new Dictionary<(SearchKind, Guid), int>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in ranked)
        {
            if (picked.Count == options.Limit) break;
            var key = (p.Kind, p.ItemId);
            if (per.GetValueOrDefault(key) >= options.PerItem || !seen.Add(p.Kind + ":" + p.ItemId + ":" + p.Text)) continue;
            per[key] = per.GetValueOrDefault(key) + 1;
            picked.Add(p);
        }
        return Result<KnowledgePage>.Success(new KnowledgePage(picked, scored.Count));
    }

    /// <summary>S6.46 (K7 A): what counts in the knowledge base of <paramref name="project"/>.</summary>
    public Result<KnowledgeCount> CountKnowledge(ActorContext actor, ProjectId project) => Read(() =>
    {
        string pid = Readable(actor, project)[0];
        int notes = Int(Db.Scalar("SELECT count(*) FROM notes WHERE project_id = ? AND archived_at IS NULL AND lifecycle NOT IN ('generated_draft', 'cache')", pid));
        int artifacts = Int(Db.Scalar("SELECT count(*) FROM artifacts WHERE project_id = ? AND state = 'approved' AND id NOT IN " + Schema.Refused, pid));
        int sources = Int(Db.Scalar("SELECT count(*) FROM sources s WHERE s.project_id = ? AND NOT " + Schema.Cancelled("s") +
                                    " AND NOT EXISTS (SELECT 1 FROM sources n WHERE n.root_id = s.root_id AND n.relative_path = s.relative_path AND n.version > s.version)", pid));
        return Result<KnowledgeCount>.Success(new KnowledgeCount(notes, artifacts, sources));
    });

    private static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);
}
