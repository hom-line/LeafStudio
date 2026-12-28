using System.Text.RegularExpressions;
using Avalonia.Collections;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using LeafStem.Orchestrator.Search;

namespace LeafStem.UI.Workbench;

/// <summary>What is shown at the left.</summary>
public enum WorkbenchPane { Files, Outline, Search, Git, Tests }

/// <summary>One place that was found; <see cref="Found"/> is its beginning when it is very long. <see cref="Before"/>, <see cref="Shown"/> and <see cref="After"/> are its line, cut where it is long.</summary>
public sealed record FolderHit(string Path, int Offset, int Line, string Found, string Before, string Shown, string After, int Length = 0, int Hash = 0)
{
    /// <summary>How much of it is still there at this place: a very long one only when all of it is the same.</summary>
    public int LengthAt(string text, int at) => Length <= Found.Length ? Found.Length : at + Length <= text.Length && string.GetHashCode(text.AsSpan(at, Length)) == Hash ? Length : 0;

    /// <summary>The place in the text as it is now: where it was, or the nearest one with the same words. Null: they are gone.</summary>
    public int? Nearest(string text)
    {
        if (Offset + Found.Length <= text.Length && string.CompareOrdinal(text, Offset, Found, 0, Found.Length) == 0) return Offset;
        int after = text.IndexOf(Found, Math.Min(Offset, text.Length), StringComparison.Ordinal);
        int before = Offset == 0 || text.Length == 0 ? -1 : text.LastIndexOf(Found, Math.Min(Offset + Found.Length - 2, text.Length - 1), StringComparison.Ordinal);          // also one that reaches over the old place
        return after < 0 ? before < 0 ? null : before : before < 0 || after - Offset <= Offset - before ? after : before;
    }
}

/// <summary>A row of the results: a file with the number of places in it, or one of the places.</summary>
public sealed record SearchRow(string Path, FolderHit? Hit, int Count);

public sealed record FolderQuestion(string Words, FindReplaceOptions How, string Only);

/// <summary>What was looked at, and what was not.</summary>
public sealed record SearchCount(int Files = 0, int Places = 0, int Large = 0, int Unreadable = 0, int Away = 0, int NotText = 0, int Slow = 0, bool Cut = false, bool More = false)
{
    public int Skipped => Large + Unreadable + Away + NotText + Slow;
}

/// <summary>S6.63: looks for words in all files of the open folder (Ctrl+Shift+F). Only reads; what is typed and not saved is looked in as it is typed.</summary>
public static class FolderSearch
{
    public const int Most = 5_000;
    private const int Beside = 80, LongestFound = 1_000;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <param name="typed">The texts of the tabs with something that is not saved.</param>
    /// <param name="found">Called for each file that has something, beside the interface.</param>
    public static async Task<SearchCount> Run(string root, bool showAll, FolderQuestion question, Regex words, IReadOnlyDictionary<string, ITextSource> typed, Action<IReadOnlyList<SearchRow>, SearchCount> found, Action<SearchCount> reading, CancellationToken cancel)
    {
        var only = Only(question.Only);
        var index = FileIndex.Build(root, showAll, cancel);
        var count = new SearchCount(Unreadable: index.Unreadable, Cut: index.Cut);
        long told = Environment.TickCount64;
        foreach (string path in index.Files)
        {
            cancel.ThrowIfCancellationRequested();
            if (only.Count > 0 && !Fits(root, path, only)) continue;
            if (Environment.TickCount64 - told > 200)
            {
                reading(count);
                told = Environment.TickCount64;
            }
            string text;
            if (typed.TryGetValue(path, out var mine)) text = mine.Text;
            else
            {
                if (Beforehand(root, path) is { } why)
                {
                    count = why(count);
                    continue;
                }
                var file = await WorkbenchFile.ReadAsync(path, cancel).ConfigureAwait(false);
                if (file.Text is null || file.Look != FileLook.Full)
                {
                    count = file.Look switch
                    {
                        FileLook.Missing => count, FileLook.NotText => count with { NotText = count.NotText + 1 }, FileLook.Unreadable => count with { Unreadable = count.Unreadable + 1 },
                        _ => count with { Large = count.Large + 1 },
                    };
                    continue;
                }
                text = file.Text;
            }
            var (rows, slow) = In(path, text, words, Most - count.Places, cancel);
            count = count with { Files = count.Files + 1, Slow = count.Slow + (slow ? 1 : 0), Places = count.Places + Math.Max(0, rows.Count - 1) };
            if (rows.Count > 0) found(rows, count);
            if (count.Places >= Most) return count with { More = true };
        }
        return count;
    }

    /// <summary>What is not read at all: links (they may lead out of the folder), files that are only in the cloud (reading would fetch them), large ones.</summary>
    private static Func<SearchCount, SearchCount>? Beforehand(string root, string path)
    {
        const FileAttributes away = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;          // RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS
        try
        {
            // a folder on the way can have become a link since the names were read
            for (var up = Directory.GetParent(path); up is not null && up.FullName.Length > root.TrimEnd('\\').Length; up = up.Parent)
                if (up.Attributes.HasFlag(FileAttributes.ReparsePoint) && up.LinkTarget is not null) return c => c with { Away = c.Away + 1 };
            var info = new FileInfo(path);
            if ((info.Attributes & away) != 0 || info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.LinkTarget is not null) return c => c with { Away = c.Away + 1 };
            return info.Length > WorkbenchFile.FullLimit ? c => c with { Large = c.Large + 1 } : null;
        }
        catch (FileNotFoundException) { return c => c; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return c => c with { Unreadable = c.Unreadable + 1 }; }
    }

    private static (List<SearchRow> Rows, bool Slow) In(string path, string text, Regex words, int most, CancellationToken cancel)
    {
        var rows = new List<SearchRow>();
        bool slow = false;
        long begun = Environment.TickCount64;
        int line = 1, lineStart = 0, looked = 0;
        try
        {
            for (var m = words.Match(text); m.Success && rows.Count < most; m = m.NextMatch())
            {
                if ((++looked & 255) == 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (slow = Environment.TickCount64 - begun > Patience.TotalMilliseconds) break;
                }
                if (m.Length == 0) continue;
                // the lines as the editor counts them
                while (text.AsSpan(lineStart, m.Index - lineStart).IndexOfAny('\r', '\n') is >= 0 and var n)
                {
                    int end = lineStart + n;
                    if (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n')
                    {
                        if (end + 1 >= m.Index) break;          // it begins between the two
                        end++;
                    }
                    (line, lineStart) = (line + 1, end + 1);
                }
                rows.Add(new SearchRow(path, Hit(path, text, m, line, lineStart), 0));
            }
        }
        catch (RegexMatchTimeoutException) { slow = true; }
        if (rows.Count > 0) rows.Insert(0, new SearchRow(path, null, rows.Count));
        return (rows, slow);
    }

    private static FolderHit Hit(string path, string text, Match m, int line, int lineStart)
    {
        int rest = text.AsSpan(m.Index).IndexOfAny('\r', '\n'), lineEnd = rest < 0 ? text.Length : m.Index + rest;
        int shown = Math.Min(m.Length, Math.Max(0, lineEnd - m.Index)), stop = m.Index + Math.Min(shown, 2 * Beside);
        if (stop > m.Index && stop < lineEnd && char.IsHighSurrogate(text[stop - 1])) stop++;
        int from = Math.Max(lineStart, m.Index - Beside), to = Math.Min(lineEnd, stop + Beside);
        // not in the middle of a sign
        if (from > lineStart && char.IsLowSurrogate(text[from])) from++;
        if (to < lineEnd && char.IsHighSurrogate(text[to - 1])) to--;
        string before = text[from..m.Index], found = m.Length > LongestFound ? text.Substring(m.Index, LongestFound - (char.IsHighSurrogate(text[m.Index + LongestFound - 1]) ? 1 : 0)) : m.Value;
        return new FolderHit(path, m.Index, line, found, from > lineStart ? "…" + before : before.TrimStart(), text[m.Index..stop], text[stop..Math.Max(stop, to)] + (to < lineEnd ? "…" : ""), m.Length, string.GetHashCode(m.ValueSpan));
    }

    /// <summary>"*.cs; *.py": names; with a "/" in it, the path in the folder.</summary>
    private static List<Regex> Only(string filter) => [.. filter.Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries).Take(20).Select(p =>
        new Regex("^" + Regex.Escape(p.Replace('\\', '/')).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking))];

    private static bool Fits(string root, string path, List<Regex> only)
    {
        string name = Path.GetFileName(path), inside = Path.GetRelativePath(root, path).Replace('\\', '/');
        return only.Any(r => r.IsMatch(name) || r.IsMatch(inside));
    }
}

/// <summary>S6.63: the search and its results. It belongs to the workbench, not to the page: another language or page does not lose them.</summary>
public sealed class FolderSearchState(Func<string, string> t) : IDisposable
{
    private CancellationTokenSource? _run;
    private string? _root;

    public FolderQuestion Question { get; private set; } = new("", new FindReplaceOptions(), "");
    public AvaloniaList<SearchRow> Rows { get; } = [];
    public SearchCount Count { get; private set; } = new();
    public bool Busy { get; private set; }
    /// <summary>The rule (a regular expression) has a mistake.</summary>
    public bool Bad { get; private set; }
    /// <summary>It was looked; without this there is nothing to say.</summary>
    public bool Looked { get; private set; }
    /// <summary>The person stopped it.</summary>
    public bool Stopped { get; private set; }
    public event Action? Changed;

    private bool _all;

    /// <summary>S6.75: what the list shows instead of what was looked for: the places of F12 or Alt+F7.</summary>
    public string? Places { get; private set; }

    /// <summary>S6.75 (L5 A): the places of a name instead of what was looked for, a row for each file and each place.</summary>
    public void ShowPlaces(string title, IReadOnlyList<FolderHit> hits, string? root)
    {
        Stop();
        Rows.Clear();
        (Count, Looked, Bad, Stopped, Busy, Places, _root) = (new SearchCount(), false, false, false, false, title, root);          // codex675 #13: another folder clears them
        var rows = new List<SearchRow>();
        foreach (var file in hits.GroupBy(h => h.Path, StringComparer.OrdinalIgnoreCase))
        {
            rows.Add(new SearchRow(file.Key, null, file.Count()));
            rows.AddRange(file.Select(h => new SearchRow(h.Path, h, 0)));
        }
        Rows.AddRange(rows);
        Changed?.Invoke();
    }

    public string Note()
    {
        if (Places is not null) return Places;
        if (Bad) return t("workbench.find.bad");
        if (!Looked) return "";
        string Say(string key, params object[] with) => string.Format(System.Globalization.CultureInfo.CurrentCulture, t("workbench." + key), with);
        string Number(int n) => n.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
        var parts = new List<string>();
        if (Busy) parts.Add(Say("search.going", Number(Count.Files)));
        else if (Count.Places == 0) parts.Add(t("workbench.find.none"));
        if (Count.Places > 0 || !Busy) parts.Add(Say("search.count", Number(Count.Places), Number(Count.Files)));
        if (Stopped) parts.Add(t("workbench.search.stopped"));
        if (Count.More) parts.Add(Say("search.more", Number(FolderSearch.Most)));
        if (!Busy && Count.Cut) parts.Add(Say("quick.cut", Number(FileIndex.Limit)));
        if (!Busy && Count.Skipped > 0) parts.Add(Say("search.skipped", Number(Count.Skipped), Count.Large, Count.NotText, Count.Away, Count.Unreadable, Count.Slow));
        if (!Busy && !_all) parts.Add(t("workbench.search.hidden"));
        return string.Join("  ", parts);
    }

    public void Start(string root, bool showAll, FolderQuestion question, IReadOnlyDictionary<string, ITextSource> typed)
    {
        Stop();
        Rows.Clear();
        (Stopped, Places) = (false, null);
        (Question, Count, Bad, Looked, _root, _all) = (question, new SearchCount(), false, false, root, showAll);
        if (question.Words.Length > 0)
        {
            if (!DocumentFindReplaceEngine.TryBuildRegex(question.Words, question.How, out var words, out _)) Bad = true;
            else
            {
                (Looked, Busy) = (true, true);
                _ = Look(root, showAll, question, words!, typed, (_run = new CancellationTokenSource()).Token);
            }
        }
        Changed?.Invoke();
    }

    private async Task Look(string root, bool showAll, FolderQuestion question, Regex words, IReadOnlyDictionary<string, ITextSource> typed, CancellationToken cancel)
    {
        // collected for a moment: thousands of files one by one would keep the window busy
        var waiting = new List<SearchRow>();
        bool posted = false;
        SearchCount now = new();
        void Put()
        {
            SearchRow[] rows;
            SearchCount count;
            lock (waiting)
            {
                posted = false;
                rows = [.. waiting];
                count = now;
                waiting.Clear();
            }
            if (cancel.IsCancellationRequested) return;
            if (rows.Length > 0) Rows.AddRange(rows);
            Count = count;
            Changed?.Invoke();
        }
        void Post()
        {
            if (posted) return;
            posted = true;
            Dispatcher.UIThread.Post(Put, DispatcherPriority.Background);
        }
        try
        {
            var count = await Task.Run(() => FolderSearch.Run(root, showAll, question, words, typed,
                (rows, c) => { lock (waiting) { waiting.AddRange(rows); now = c; Post(); } }, c => { lock (waiting) { now = c; Post(); } }, cancel), cancel);
            if (cancel.IsCancellationRequested) return;
            now = count;
            Busy = false;
            Put();
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>What was found so far stays.</summary>
    public void Stop()
    {
        _run?.Cancel();
        _run = null;
        if (!Busy) return;
        (Busy, Stopped) = (false, true);
        Changed?.Invoke();
    }

    /// <summary>Other words are there, but they are not looked for (one letter): the results of the last ones go.</summary>
    public void Forget(FolderQuestion question)
    {
        Stop();
        Rows.Clear();
        (Question, Count, Bad, Looked, Stopped, Places) = (question, new SearchCount(), false, false, false, null);
        Changed?.Invoke();
    }

    /// <summary>Another folder is open: the results of the last one are not shown in it.</summary>
    public void Folder(string? root)
    {
        if (_root is null || string.Equals(_root, root, StringComparison.OrdinalIgnoreCase)) return;
        Stop();
        Rows.Clear();
        (_root, Count, Looked, Bad, Stopped, Places) = (null, new SearchCount(), false, false, false, null);
        Changed?.Invoke();
    }

    public void Dispose() => _run?.Cancel();
}
