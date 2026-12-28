using System.Globalization;

namespace LeafStem.UI.Workbench;

/// <summary>One file or folder. A link is shown as a link and never opened out, so a link back to a folder above cannot go round.</summary>
public sealed record FolderEntry(string Name, string Path, bool IsFolder, bool IsLink);

/// <summary>S6.61: reads one folder at a time, only names. Called off the interface thread.</summary>
public static class FolderReader
{
    /// <summary>Folders that are not shown unless 全部顯示 is on.</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", "node_modules", ".vs", ".idea", ".quarantine", "__pycache__",
    };

    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false };

    public static bool IsSkipped(string folderName) => Skipped.Contains(folderName);

    /// <summary>What is in the folder: folders first, "2" before "10". Null: the folder cannot be read.</summary>
    /// <param name="most">Stops after this many files: for the index, which has a limit.</param>
    public static IReadOnlyList<FolderEntry>? Read(string folder, bool showAll, CancellationToken cancel = default, int most = int.MaxValue)
    {
        var all = new List<FolderEntry>();
        int files = 0;
        try
        {
            foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Everything))
            {
                cancel.ThrowIfCancellationRequested();
                bool isFolder = item.Attributes.HasFlag(FileAttributes.Directory);
                if (isFolder && !showAll && IsSkipped(item.Name)) continue;
                all.Add(new FolderEntry(item.Name, item.FullName, isFolder, IsLink(item)));
                if (!isFolder && ++files >= most) break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
        var names = CultureInfo.CurrentCulture.CompareInfo;
        all.Sort((a, b) => a.IsFolder != b.IsFolder ? a.IsFolder ? -1 : 1
            : names.Compare(a.Name, b.Name, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering) is var order and not 0 ? order
            : string.CompareOrdinal(a.Name, b.Name));
        return all;
    }

    /// <summary>A symbolic link, junction or mounted drive (a file that is only in OneDrive is none).</summary>
    private static bool IsLink(FileSystemInfo item)
    {
        if (!item.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        try { return item.LinkTarget is not null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }          // do not go in
    }
}

/// <summary>S6.61: the names of all files under a folder, for 快速開檔. Off the interface thread.</summary>
public sealed record FileIndex(string Root, IReadOnlyList<string> Files, int Unreadable, bool Cut)
{
    public const int Limit = 200_000;

    public static FileIndex Build(string root, bool showAll, CancellationToken cancel = default, int limit = Limit)
    {
        var files = new List<string>();
        var folders = new Stack<string>([root]);
        int unreadable = 0;
        while (folders.TryPop(out string? folder))
        {
            if (FolderReader.Read(folder, showAll, cancel, limit - files.Count + 1) is not { } entries)
            {
                unreadable++;
                continue;
            }
            for (int i = entries.Count - 1; i >= 0; i--)          // the stack turns it round again
                if (entries[i] is { IsFolder: true, IsLink: false } inner) folders.Push(inner.Path);
            foreach (var entry in entries)
            {
                if (entry.IsFolder) continue;
                if (files.Count >= limit) return new FileIndex(root, files, unreadable, Cut: true);
                files.Add(entry.Path);
            }
        }
        return new FileIndex(root, files, unreadable, Cut: false);
    }

    /// <summary>The best matches first; without a question the files opened last, then the first ones.</summary>
    public IReadOnlyList<string> Find(string question, IReadOnlyList<string> recent, int most = 60, CancellationToken cancel = default)
    {
        string q = question.Trim().Replace('/', '\\');
        // only what is still there and shown
        var asked = recent.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var there = Files.Where(asked.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var opened = recent.Where(there.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (q.Length == 0)
        {
            var known = opened.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. opened.Concat(Files.Where(f => !known.Contains(f))).Take(most)];
        }
        var rank = opened.Select((p, i) => (p, i)).ToDictionary(x => x.p, x => x.i, StringComparer.OrdinalIgnoreCase);
        int skip = Path.TrimEndingDirectorySeparator(Root).Length + (Path.EndsInDirectorySeparator(Path.TrimEndingDirectorySeparator(Root)) ? 0 : 1);          // C:\ keeps its own
        var best = new List<(string Path, double Score)>();
        foreach (string file in Files)
        {
            cancel.ThrowIfCancellationRequested();
            double score = Math.Max(Orchestrator.Search.WorkspaceTextSearchService.ScoreFuzzySubsequence(Path.GetFileName(file), q),
                Orchestrator.Search.WorkspaceTextSearchService.ScoreFuzzySubsequence(file[Math.Min(skip, file.Length)..], q) * 0.75);
            if (score <= 0) continue;
            if (rank.TryGetValue(file, out int i)) score += Math.Max(10, 50 - i * 3);
            best.Add((file, score));
        }
        return [.. best.OrderByDescending(b => b.Score).ThenBy(b => b.Path.Length).ThenBy(b => b.Path, StringComparer.OrdinalIgnoreCase).Take(most).Select(b => b.Path)];
    }
}
