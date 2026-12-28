namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>What listing a folder gave: the items, or an error code ("not_found", "denied", "not_local").</summary>
public sealed record ExplorerListing(string Folder, IReadOnlyList<ExplorerItem> Items, string? Error, int HiddenCount = 0);

/// <summary>S6.21 (E8 A): lists one folder off the UI thread. The first <see cref="FirstChunk"/> items are handed over
/// as soon as they are read, so a folder with 10,000 files shows something at once. Folders the person may not open are
/// skipped (never an error for the whole folder). Links are marked and not followed.</summary>
public static class ExplorerLister
{
    public const int FirstChunk = 500;

    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    public static ExplorerListing List(string folder, bool showHidden, CancellationToken cancel = default, Action<IReadOnlyList<ExplorerItem>>? first = null)
    {
        var items = new List<ExplorerItem>();
        int hidden = 0;
        bool handed = false;
        try
        {
            var dir = new DirectoryInfo(folder);
            if (!dir.Exists) return new ExplorerListing(folder, [], "not_found");
            foreach (var info in dir.EnumerateFileSystemInfos("*", Options))
            {
                cancel.ThrowIfCancellationRequested();
                var item = ItemOf(info);
                if (item is null) continue;
                if (!showHidden && (item.IsHidden || item.IsSystem))
                {
                    hidden++;
                    continue;
                }
                items.Add(item);
                if (!handed && first is not null && items.Count == FirstChunk)
                {
                    handed = true;
                    first(items.ToList());
                }
            }
        }
        catch (UnauthorizedAccessException) { return new ExplorerListing(folder, [], "denied"); }
        catch (Exception e) when (e is IOException or System.Security.SecurityException) { return new ExplorerListing(folder, items, items.Count == 0 ? "denied" : null, hidden); }
        return new ExplorerListing(folder, items, null, hidden);
    }

    internal static ExplorerItem? ItemOf(FileSystemInfo info)
    {
        try
        {
            var a = info.Attributes;
            bool folder = (a & FileAttributes.Directory) != 0;
            bool link = ExplorerPaths.IsLink(info);
            long length = folder ? 0 : ((FileInfo)info).Length;
            return new ExplorerItem(info.Name, info.FullName, folder, length, info.LastWriteTimeUtc, link,
                (a & FileAttributes.Hidden) != 0, (a & FileAttributes.System) != 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The item at <paramref name="path"/> as it is now (null when it is gone).</summary>
    public static ExplorerItem? ItemAt(string path)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        return info.Exists ? ItemOf(info) : null;
    }

    /// <summary>The sub-folders of <paramref name="folder"/> (for the ▸ next to a breadcrumb part), hidden ones left out.</summary>
    public static IReadOnlyList<string> SubFolders(string folder, int max = 200)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateDirectories("*", Options)
                .Where(d => (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .Select(d => d.FullName).Take(max).OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
    }

    /// <summary>S6.83h (H6 A): the folders inside <paramref name="folder"/> for the left pane, in order (at most
    /// <paramref name="max"/>); hidden ones only when asked. Not readable: none, and <c>Readable</c> false.</summary>
    public static (IReadOnlyList<string> Folders, bool Readable) TreeFolders(string folder, bool hidden, int max = 5000)
    {
        try
        {
            var list = new DirectoryInfo(folder).EnumerateDirectories("*", Options)
                .Where(d => hidden ? (d.Attributes & FileAttributes.System) == 0 || (d.Attributes & FileAttributes.Hidden) == 0
                                   : (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .Select(d => d.FullName).Take(max).ToList();
            list.Sort(StringComparer.CurrentCultureIgnoreCase);
            return (list, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return ([], false); }
    }

    /// <summary>內容 of a folder (E4 A): its total size and how many files and folders are in it, links not followed.
    /// Stops when <paramref name="cancel"/> fires.</summary>
    public static (long Bytes, int Files, int Folders) FolderSize(string folder, CancellationToken cancel = default)
    {
        long bytes = 0;
        int files = 0, folders = 0;
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            string at = pending.Pop();
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(at).EnumerateFileSystemInfos("*", Options).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }
            foreach (var e in entries)
            {
                if ((e.Attributes & FileAttributes.Directory) != 0 && ExplorerPaths.IsLink(e)) continue;
                if ((e.Attributes & FileAttributes.Directory) != 0)
                {
                    folders++;
                    pending.Push(e.FullName);
                }
                else
                {
                    files++;
                    try { bytes += ((FileInfo)e).Length; } catch (IOException) { }
                }
            }
        }
        return (bytes, files, folders);
    }

    /// <summary>Sizes as the status bar shows them: "12.4 MB".</summary>
    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1)
        {
            v /= 1024;
            u++;
        }
        return u == 0 ? bytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " B"
            : v.ToString(v >= 100 ? "0" : "0.#", System.Globalization.CultureInfo.InvariantCulture) + " " + units[u];
    }
}
