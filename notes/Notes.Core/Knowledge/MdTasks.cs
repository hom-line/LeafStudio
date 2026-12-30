using System.Globalization;
using System.Text.RegularExpressions;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Markdown;

namespace DuplexScanPDF.Notes.Knowledge;

public enum TaskPriority { High, Medium, Low, None }

/// <summary>LN3 (T2 A): one task of a Markdown note. <see cref="Line"/> is the document line from 0 and
/// <see cref="RawLine"/> the whole line as written (a write checks the line is still that).</summary>
public sealed record MdTaskItem(string Path, string Title, string Folder, int Line, string RawLine, string Text, string CleanText,
    bool Done, DateOnly? Due, TaskPriority Priority, IReadOnlyList<string> Tags)
{
    public string Key => Path + ":" + Line.ToString(CultureInfo.InvariantCulture);
}

/// <summary>LN3: what the 待辦, 表格 and 狀態看板 screens need of one Markdown note. <see cref="Fields"/> holds each
/// frontmatter key with its text (lists joined with ", ", other values as written).</summary>
public sealed record MdFacts(NoteIndexEntry Entry, string Folder, IReadOnlyList<MdTaskItem> Tasks, IReadOnlyDictionary<string, string> Fields,
    string Status, bool StatusEditable, int Words, int TasksDone, int TasksTotal)
{
    public static MdFacts Unreadable(NoteIndexEntry e, string folder) =>
        new(e, folder, [], new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), "", false, 0, 0, 0);
}

/// <summary>LN3 (T2 A): the task syntax of Leafnote: <c>- [ ]</c> <c>* [ ]</c> <c>+ [ ]</c> <c>1. [ ]</c>; due date
/// <c>📅 YYYY-MM-DD</c> or <c>@due(YYYY-MM-DD)</c>; priority <c>⏫ 🔼 🔽</c> or <c>#p1 #p2 #p3</c>; the line's tags plus
/// the note's tags. Tasks in the frontmatter and in code are not tasks (the parser leaves them out).</summary>
public static partial class MdTasks
{
    public const string High = "⏫", Medium = "🔼", Low = "🔽", DueMark = "📅";

    [GeneratedRegex(@"^\s*(?:[-*+]|\d{1,9}[.)])\s+\[[ xX]\]\s+(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Body();
    [GeneratedRegex(@"(?:📅\s*|@due\()(\d{4}-\d{2}-\d{2})\)?", RegexOptions.CultureInvariant)]
    private static partial Regex DuePattern();
    [GeneratedRegex(@"📅\s*\d{4}-\d{2}-\d{2}|@due\(\d{4}-\d{2}-\d{2}\)", RegexOptions.CultureInvariant)]
    private static partial Regex DueStrip();
    [GeneratedRegex(@"(?:^|\s)#([\p{L}\p{N}_/-]+)", RegexOptions.CultureInvariant)]
    private static partial Regex InlineTag();
    [GeneratedRegex(@"#p([123])\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PTag();

    /// <summary>The folder of a note below its notes folder, with <c>/</c>; <c>/</c> for the notes folder itself.</summary>
    public static string FolderOf(NoteIndexEntry e)
    {
        string? dir = System.IO.Path.GetDirectoryName(e.Path);
        if (dir is null || e.Root.Length == 0) return "/";
        string rel = System.IO.Path.GetRelativePath(e.Root, dir).Replace('\\', '/');
        return rel is "." or "" || rel.StartsWith("..", StringComparison.Ordinal) ? "/" : rel;
    }

    public static MdFacts Facts(NoteIndexEntry e, MdDocument doc)
    {
        string folder = FolderOf(e);
        var tasks = new List<MdTaskItem>();
        foreach (var t in doc.Tasks)
        {
            if (Parse(e, folder, t, e.Tags) is { } item) tasks.Add(item);
        }
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in doc.Frontmatter.Fields)
        {
            if (fields.ContainsKey(f.Key)) continue;
            fields[f.Key] = f.IsList ? string.Join(", ", f.Values) : f.IsSimpleScalar ? f.Values[0] : f.Values.Count > 0 ? f.Values[0] : f.Raw;
        }
        var status = doc.Frontmatter.Field("status");
        bool editable = status is null || status.IsSimpleScalar;
        string value = status is { IsSimpleScalar: true } ? status.Values[0].Trim() : "";
        return new MdFacts(e, folder, tasks, fields, value, editable && !doc.FrontmatterTooLarge, doc.Words, doc.TasksDone, doc.TasksOpen + doc.TasksDone);
    }

    internal static MdTaskItem? Parse(NoteIndexEntry e, string folder, MdTaskLine t, IReadOnlyList<string> noteTags)
    {
        var m = Body().Match(t.Text);
        if (!m.Success) return null;
        string body = m.Groups[1].Value.Trim();
        if (body.Length == 0) return null;
        DateOnly? due = null;
        if (DuePattern().Match(body) is { Success: true } d
            && DateOnly.TryParseExact(d.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) due = date;
        var p = PTag().Match(body);
        var priority = body.Contains(High, StringComparison.Ordinal) || p.Success && p.Groups[1].Value == "1" ? TaskPriority.High
            : body.Contains(Medium, StringComparison.Ordinal) || p.Success && p.Groups[1].Value == "2" ? TaskPriority.Medium
            : body.Contains(Low, StringComparison.Ordinal) || p.Success && p.Groups[1].Value == "3" ? TaskPriority.Low
            : TaskPriority.None;
        var tags = InlineTag().Matches(body).Select(x => x.Groups[1].Value).Concat(noteTags.Select(x => x.TrimStart('#')))
            .Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string clean = DueStrip().Replace(body, "").Replace(High, "", StringComparison.Ordinal).Replace(Medium, "", StringComparison.Ordinal)
            .Replace(Low, "", StringComparison.Ordinal).Trim();
        clean = string.Join(" ", clean.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return new MdTaskItem(e.Path, e.Title, folder, t.Line, t.Text, body, clean.Length > 0 ? clean : body, t.Done, due, priority, tags);
    }

    /// <summary>T5 A: the line 快速新增 writes: <c>- [ ] 文字 ⏫ 📅 2026-12-31</c> (one line; line breaks become spaces).</summary>
    public static string NewLine(string text, TaskPriority priority, DateOnly? due)
    {
        string body = string.Join(" ", text.Replace('\r', ' ').Replace('\n', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));
        string mark = priority switch { TaskPriority.High => " " + High, TaskPriority.Medium => " " + Medium, TaskPriority.Low => " " + Low, _ => "" };
        string date = due is { } d ? " " + DueMark + " " + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
        return "- [ ] " + body + mark + date;
    }
}

/// <summary>LN3: the facts of every Markdown note, read again only for notes whose SHA-256 changed since the last
/// update (others are reused). Thread safe; meant to run off the UI thread.</summary>
public sealed class MdFactsCache
{
    private readonly object _gate = new();
    private Dictionary<string, (string Sha, MdFacts Facts)> _byPath = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many notes the last update read from disk (tests).</summary>
    public int LastRead { get; private set; }

    public IReadOnlyList<MdFacts> Update(IReadOnlyList<NoteIndexEntry> entries, CancellationToken cancel = default)
    {
        lock (_gate)
        {
            var next = new Dictionary<string, (string, MdFacts)>(StringComparer.OrdinalIgnoreCase);
            var list = new List<MdFacts>();
            int read = 0;
            foreach (var e in entries)
            {
                if (!e.IsMarkdownNote) continue;
                cancel.ThrowIfCancellationRequested();
                MdFacts facts;
                if (_byPath.TryGetValue(e.Path, out var old) && string.Equals(old.Sha, e.Sha256, StringComparison.OrdinalIgnoreCase))
                    facts = old.Facts with { Entry = e };
                else
                {
                    read++;
                    try { facts = MdTasks.Facts(e, MdParser.Load(e.Path)); }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { facts = MdFacts.Unreadable(e, MdTasks.FolderOf(e)); }
                }
                next[e.Path] = (e.Sha256, facts);
                list.Add(facts);
            }
            _byPath = next;
            LastRead = read;
            return list;
        }
    }
}
