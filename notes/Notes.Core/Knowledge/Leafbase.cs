using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Links;

namespace DuplexScanPDF.Notes.Knowledge;

public enum LeafbaseSort { Title, Status, Folder, Backlinks, Words, Tasks, Modified }

/// <summary>LN3 (T6 A): one row of the 表格 (one Markdown note).</summary>
public sealed record LeafbaseRow(MdFacts Facts, int Backlinks)
{
    public NoteIndexEntry Entry => Facts.Entry;
    public string Title => Facts.Entry.Title;
    public string Status => Facts.Status;
    public string Folder => Facts.Folder;
    public IReadOnlyList<string> Tags => Facts.Entry.Tags;
    public string Field(string key) => Facts.Fields.TryGetValue(key, out var v) ? v : "";
}

/// <summary>LN3: a column of the 狀態看板. <see cref="Status"/> is the value in the files ("" = 未分類).</summary>
public sealed record LeafbaseColumn(string Status, IReadOnlyList<LeafbaseRow> Rows);

/// <summary>LN3 (T6, T8 A): Leafnote's Leafbase over the frontmatter of the Markdown notes. The status values stay as
/// the files have them (English, as Leafnote and Obsidian); only the screen translates them.</summary>
public static class Leafbase
{
    public static readonly IReadOnlyList<string> DefaultStatuses = ["idea", "active", "in-progress", "done"];

    public static IReadOnlyList<LeafbaseRow> Rows(IReadOnlyList<MdFacts> facts, IReadOnlyList<NoteIndexEntry> entries)
    {
        var graph = LinkGraph.Build(entries, int.MaxValue);
        return facts.Select(f => new LeafbaseRow(f, graph.Backlinks(f.Entry.DocumentId).Select(b => b.Source.Id).Distinct().Count())).ToList();
    }

    /// <summary>T6 A: the frontmatter keys found in the notes (columns that can be added), most used first.</summary>
    public static IReadOnlyList<string> FieldKeys(IEnumerable<MdFacts> facts) =>
        facts.SelectMany(f => f.Fields.Keys).GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

    public static IReadOnlyList<string> Folders(IEnumerable<LeafbaseRow> rows) =>
        rows.Select(r => r.Folder).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

    public static IReadOnlyList<string> AllTags(IEnumerable<LeafbaseRow> rows) =>
        rows.SelectMany(r => r.Tags).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase).ToList();

    public static IReadOnlyList<LeafbaseRow> Filter(IEnumerable<LeafbaseRow> rows, string? folder, string? tag, string? query)
    {
        string q = (query ?? "").Trim();
        return rows.Where(r => folder is null || string.Equals(r.Folder, folder, StringComparison.OrdinalIgnoreCase))
            .Where(r => tag is null || r.Tags.Contains(tag.TrimStart('#'), StringComparer.OrdinalIgnoreCase))
            .Where(r => q.Length == 0 || r.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                || r.Folder.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                || r.Status.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                || r.Tags.Any(t => t.Contains(q.TrimStart('#'), StringComparison.CurrentCultureIgnoreCase)))
            .ToList();
    }

    public static IReadOnlyList<LeafbaseRow> Sort(IEnumerable<LeafbaseRow> rows, LeafbaseSort sort, bool ascending)
    {
        var text = StringComparer.CurrentCultureIgnoreCase;
        IOrderedEnumerable<LeafbaseRow> sorted = sort switch
        {
            LeafbaseSort.Title => Order(rows, r => r.Title, text, ascending),
            LeafbaseSort.Status => Order(rows, r => r.Status, text, ascending),
            LeafbaseSort.Folder => Order(rows, r => r.Folder, text, ascending),
            LeafbaseSort.Backlinks => Order(rows, r => r.Backlinks, Comparer<int>.Default, ascending),
            LeafbaseSort.Words => Order(rows, r => r.Facts.Words, Comparer<int>.Default, ascending),
            LeafbaseSort.Tasks => Order(rows, r => r.Facts.TasksDone, Comparer<int>.Default, ascending),
            _ => Order(rows, r => r.Entry.ModifiedUtc ?? DateTimeOffset.MinValue, Comparer<DateTimeOffset>.Default, ascending),
        };
        return sorted.ThenBy(r => r.Entry.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IOrderedEnumerable<LeafbaseRow> Order<T>(IEnumerable<LeafbaseRow> rows, Func<LeafbaseRow, T> key, IComparer<T> cmp, bool asc) =>
        asc ? rows.OrderBy(key, cmp) : rows.OrderByDescending(key, cmp);

    /// <summary>T8 A: idea, active, in-progress, done; then the other statuses found (as written, in name order); then
    /// 未分類 (no status). A status in another case joins its default column.</summary>
    public static IReadOnlyList<LeafbaseColumn> Columns(IReadOnlyList<LeafbaseRow> rows)
    {
        string ColumnOf(LeafbaseRow r) =>
            DefaultStatuses.FirstOrDefault(s => string.Equals(s, r.Status, StringComparison.OrdinalIgnoreCase)) ?? r.Status;
        var extras = rows.Select(ColumnOf).Where(s => s.Length > 0 && !DefaultStatuses.Contains(s))
            .Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        var order = DefaultStatuses.Concat(extras).Append("");
        return order.Select(s => new LeafbaseColumn(s, rows.Where(r => ColumnOf(r) == s)
            .OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Entry.Path, StringComparer.OrdinalIgnoreCase).ToList())).ToList();
    }

    /// <summary>T10 A: the text of a new note in a column: <c>status</c> (none for 未分類), <c>created</c>, the tag of
    /// the filter, the title as heading and one empty task.</summary>
    public static string NewNoteText(string title, string status, string? tag, DateOnly today)
    {
        var lines = new List<string> { "---" };
        if (status.Length > 0) lines.Add("status: " + status);
        lines.Add("created: " + today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        if (tag is { Length: > 0 }) lines.Add("tags: [" + tag.TrimStart('#') + "]");
        lines.Add("---");
        lines.Add("");
        lines.Add("# " + title);
        lines.Add("");
        lines.Add("- [ ] ");
        lines.Add("");
        return string.Join("\n", lines);
    }
}
