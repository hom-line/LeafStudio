namespace DuplexScanPDF.Notes.Knowledge;

public enum TaskFilter { Open, Today, Overdue, High, Done }

public sealed record TaskCounts(int Open, int Today, int Overdue, int High, int Done);

/// <summary>LN3 (T3 A): the filters, counts and order of the 待辦 screen (as Leafnote's TasksView).</summary>
public static class TaskFilters
{
    public static bool IsOverdue(MdTaskItem t, DateOnly today) => !t.Done && t.Due is { } d && d < today;
    public static bool IsDueToday(MdTaskItem t, DateOnly today) => !t.Done && t.Due == today;

    public static TaskCounts Count(IEnumerable<MdTaskItem> tasks, DateOnly today)
    {
        int open = 0, due = 0, late = 0, high = 0, done = 0;
        foreach (var t in tasks)
        {
            if (t.Done) { done++; continue; }
            open++;
            if (IsDueToday(t, today)) due++;
            if (IsOverdue(t, today)) late++;
            if (t.Priority == TaskPriority.High) high++;
        }
        return new TaskCounts(open, due, late, high, done);
    }

    public static bool Matches(MdTaskItem t, TaskFilter filter, DateOnly today) => filter switch
    {
        TaskFilter.Open => !t.Done,
        TaskFilter.Done => t.Done,
        TaskFilter.Today => IsDueToday(t, today),
        TaskFilter.Overdue => IsOverdue(t, today),
        TaskFilter.High => !t.Done && t.Priority == TaskPriority.High,
        _ => true,
    };

    /// <summary>Filter (and folder, and the search over the text, the note's name and the tags), then: not done first,
    /// higher priority first, earlier due date first (a date before none), then the note's name and the line.</summary>
    public static IReadOnlyList<MdTaskItem> Apply(IEnumerable<MdTaskItem> tasks, TaskFilter filter, string? folder, string? query, DateOnly today)
    {
        string q = (query ?? "").Trim();
        return tasks.Where(t => Matches(t, filter, today))
            .Where(t => folder is null || string.Equals(t.Folder, folder, StringComparison.OrdinalIgnoreCase))
            .Where(t => q.Length == 0 || t.CleanText.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                || t.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                || t.Tags.Any(g => ("#" + g).Contains(q, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(t => t.Done)
            .ThenBy(t => (int)t.Priority)
            .ThenBy(t => t.Due is null)
            .ThenBy(t => t.Due ?? DateOnly.MaxValue)
            .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Line)
            .ToList();
    }

    public static IReadOnlyList<string> Folders(IEnumerable<MdTaskItem> tasks) =>
        tasks.Select(t => t.Folder).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
}
