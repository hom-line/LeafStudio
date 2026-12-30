using System.Text;
using System.Security.Cryptography;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.LH7 (X11 A): one file as a look at the folder saw it: its size and time; at most <see cref="ChatShellChanges.MostHashed"/>
/// its stamp (SHA-256, as the 工作台 stamps a file); a UTF-8 text: the hashes of its lines (for +/−).</summary>
public sealed record ChatShellFile(long Size, DateTime Written, string? Stamp, int[]? Lines);

/// <summary>A look at a folder before or after a command: null <see cref="Files"/> when it was too big (or could not be read).</summary>
public sealed record ChatShellLook(string Root, IReadOnlyDictionary<string, ChatShellFile>? Files);

/// <summary>S6.LH7 (X11 A): what a command changed in its folder, seen by looking before and after it ran.</summary>
public static class ChatShellChanges
{
    public const int MostFiles = 20_000, MostListed = 50;
    public const long MostHashed = 2 * 1024 * 1024;

    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { ".git", "bin", "obj", "node_modules" };

    private static readonly UTF8Encoding Strict = new(false, true);

    /// <summary>Every file under the folder (not .git, bin, obj, node_modules, nor what a link leads to); more than <see cref="MostFiles"/>: none.</summary>
    public static ChatShellLook Look(string root, CancellationToken stop = default, int most = MostFiles)
    {
        var files = new Dictionary<string, ChatShellFile>(StringComparer.OrdinalIgnoreCase);
        var folders = new Stack<DirectoryInfo>();
        try { folders.Push(new DirectoryInfo(root)); }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return new ChatShellLook(root, null); }
        while (folders.Count > 0)
        {
            if (stop.IsCancellationRequested) return new ChatShellLook(root, null);
            var folder = folders.Pop();
            IEnumerable<FileSystemInfo> items;
            try { items = folder.EnumerateFileSystemInfos().ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }
            foreach (var item in items)
            {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (item is DirectoryInfo d)
                {
                    if (!Skipped.Contains(d.Name)) folders.Push(d);
                    continue;
                }
                if (item is not FileInfo f) continue;
                if (files.Count >= most) return new ChatShellLook(root, null);
                files[f.FullName] = Of(f);
            }
        }
        return new ChatShellLook(root, files);
    }

    private static ChatShellFile Of(FileInfo f)
    {
        long size;
        DateTime written;
        try { (size, written) = (f.Length, f.LastWriteTimeUtc); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new ChatShellFile(-1, default, null, null); }
        if (size > MostHashed) return new ChatShellFile(size, written, null, null);
        byte[] bytes;
        try { bytes = File.ReadAllBytes(f.FullName); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new ChatShellFile(size, written, null, null); }
        return new ChatShellFile(size, written, Convert.ToHexString(SHA256.HashData(bytes)), LinesOf(bytes));          // as the 工作台 stamps a file
    }

    /// <summary>The hashes of its lines; null: not UTF-8 text (or a zero byte in it).</summary>
    public static int[]? LinesOf(byte[] bytes)
    {
        if (bytes.AsSpan().IndexOf((byte)0) >= 0) return null;
        string text;
        try { text = Strict.GetString(bytes); }
        catch (DecoderFallbackException) { return null; }
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        if (text.Length == 0) return [];
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int n = lines.Length - (lines[^1].Length == 0 ? 1 : 0);
        return [.. lines.Take(n).Select(l => StringComparer.Ordinal.GetHashCode(l))];
    }

    /// <summary>A UTF-8 text at most <see cref="MostHashed"/>: one the 工作台 can keep in Local History and put back.</summary>
    public static bool Keepable(ChatShellFile f) => f is { Stamp: not null, Lines: not null };

    /// <summary>The lines in one and not in the other (as many times as they are there).</summary>
    public static (int Added, int Removed) Count(int[]? before, int[]? after)
    {
        if (before is null || after is null) return (after?.Length ?? 0, before?.Length ?? 0);
        var left = new Dictionary<int, int>();
        foreach (int h in before) left[h] = left.GetValueOrDefault(h) + 1;
        int added = 0;
        foreach (int h in after)
        {
            if (left.TryGetValue(h, out int k) && k > 0) left[h] = k - 1;
            else added++;
        }
        return (added, left.Values.Sum());
    }

    /// <summary>One file the command added, changed or deleted.</summary>
    public sealed record Change(string Path, char Kind, ChatShellFile? Before, ChatShellFile? After)
    {
        /// <summary>The 工作台 can put it back: in its folder, a text kept before (or a new file with a stamp: moved to _to_delete).</summary>
        public bool CanUndo(bool inBench) => inBench && Kind switch
        {
            'A' => After is { Stamp: not null },
            'M' => Before is not null && Keepable(Before) && After is { Stamp: not null },
            _ => Before is not null && Keepable(Before),
        };
    }

    /// <summary>What is different, by path (A: added, M: changed, D: deleted). A file the same size and time and stamp is the same.</summary>
    public static List<Change> Compare(ChatShellLook before, ChatShellLook after)
    {
        var all = new List<Change>();
        if (before.Files is not { } b || after.Files is not { } a) return all;
        foreach (var (path, now) in a)
        {
            if (!b.TryGetValue(path, out var was)) all.Add(new Change(path, 'A', null, now));
            else if (was.Size != now.Size || was.Stamp != now.Stamp || (was.Stamp is null && was.Written != now.Written)) all.Add(new Change(path, 'M', was, now));
        }
        foreach (var (path, was) in b)
            if (!a.ContainsKey(path)) all.Add(new Change(path, 'D', was, null));
        return [.. all.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase)];
    }
}
