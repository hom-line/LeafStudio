using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DuplexScanPDF.Notes.Edit;

namespace DuplexScanPDF.Notes.History;

/// <summary>One saved version of a Markdown note. <see cref="Source"/> is <c>Leaf</c> (Leaf's own history) or
/// <c>Leafnote</c> (read from the notes folder's <c>.leafnote\history\</c>, never written there).</summary>
public sealed record HistorySnapshot(string Id, DateTimeOffset Time, long Size, string Sha256, string Source, string FilePath)
{
    public bool IsLeafnote => Source == NoteHistory.LeafnoteSource;
}

public sealed class HistoryItem
{
    public string File { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
}

public sealed class HistoryIndex
{
    public string Format { get; set; } = NoteHistory.FormatName;
    public string Path { get; set; } = "";
    public List<HistoryItem> Items { get; set; } = [];
}

/// <summary>LN4 (H1, H2, H6 A): the versions of each Markdown note, kept in Leaf's own data
/// (<c>&lt;data&gt;\history\&lt;first 16 of SHA-256 of the note's full path&gt;\</c>, next to the restore points), never in
/// the notes folder. Every write through <see cref="Markdown.MdNoteWriter"/> that changed a note keeps the text from
/// before the write (taken from that write's restore point). Nothing here deletes: past <see cref="Keep"/> the screen
/// offers to move the oldest into <c>history\_to_delete\</c>. Leafnote's own snapshots are listed too, read only.</summary>
public sealed class NoteHistory
{
    public const string FormatName = "leaf.notes-history/1";
    public const string LeafSource = "Leaf";
    public const string LeafnoteSource = "Leafnote";
    /// <summary>H2 A: the newest 50 per note; above that only a suggestion to move the old ones.</summary>
    public const int Keep = 50;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly object Gate = new();

    public string Root { get; }

    public NoteHistory(string root) => Root = Path.GetFullPath(root);

    /// <summary>The history beside a restore point folder: <c>&lt;data&gt;\restore</c> → <c>&lt;data&gt;\history</c>.</summary>
    public static NoteHistory ForRestoreStore(RestorePointStore store) =>
        new(Path.Combine(Path.GetDirectoryName(store.Root.TrimEnd('\\', '/')) ?? store.Root, "history"));

    internal static NoteHistory ForRestorePoint(RestorePoint point)
    {
        string restoreRoot = Path.GetDirectoryName(point.Directory.TrimEnd('\\', '/')) ?? point.Directory;
        return new(Path.Combine(Path.GetDirectoryName(restoreRoot) ?? restoreRoot, "history"));
    }

    public static string KeyOf(string notePath) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(notePath).ToUpperInvariant())))[..16];

    public string FolderOf(string notePath) => Path.Combine(Root, KeyOf(notePath));

    private static string IndexPath(string folder) => Path.Combine(folder, "index.json");

    private static HistoryIndex LoadIndex(string folder, string notePath)
    {
        string path = IndexPath(folder);
        if (File.Exists(path))
        {
            try
            {
                var index = JsonSerializer.Deserialize<HistoryIndex>(SafeFiles.ReadBounded(path, 4 * 1024 * 1024), Json);
                if (index is not null && index.Format == FormatName) return index;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidDataException) { }
        }
        return new HistoryIndex { Path = Path.GetFullPath(notePath) };
    }

    private static void SaveIndex(string folder, HistoryIndex index) =>
        SafeFiles.WriteAtomic(IndexPath(folder), s => JsonSerializer.Serialize(s, index, Json));

    /// <summary>Keep <paramref name="oldBytes"/> as a version of <paramref name="notePath"/>. Not kept when it is the
    /// same as the newest version already there. Returns the new version, or null.</summary>
    public HistorySnapshot? Record(string notePath, byte[] oldBytes, DateTimeOffset now)
    {
        lock (Gate)
        {
            string folder = FolderOf(notePath);
            Directory.CreateDirectory(folder);
            var index = LoadIndex(folder, notePath);
            index.Path = Path.GetFullPath(notePath);
            string sha = SafeFiles.Sha256Hex(oldBytes);
            if (index.Items.Count > 0 && string.Equals(index.Items[^1].Sha256, sha, StringComparison.OrdinalIgnoreCase)) return null;
            string stamp = now.ToLocalTime().ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
            string name = stamp + ".md";
            for (int n = 2; File.Exists(Path.Combine(folder, name)); n++) name = stamp + "_" + n.ToString(CultureInfo.InvariantCulture) + ".md";
            string full = Path.Combine(folder, name);
            SafeFiles.WriteNewAtomic(full, s => s.Write(oldBytes));
            if (!string.Equals(SafeFiles.Sha256Hex(full), sha, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("HISTORY_VERIFY_FAILED");
            var item = new HistoryItem { File = name, Sha256 = sha, Size = oldBytes.LongLength, CreatedUtc = now.ToUniversalTime() };
            index.Items.Add(item);
            SaveIndex(folder, index);
            return ToSnapshot(folder, item);
        }
    }

    /// <summary>The version a restore point copy holds (the text before this write); errors never stop the write.</summary>
    internal static void RecordFromPoint(RestorePoint point, RestoreItem record)
    {
        try
        {
            if (!record.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) return;
            string copy = Path.Combine(point.Directory, record.Copy);
            if (!File.Exists(copy)) return;
            byte[] bytes = SafeFiles.ReadBounded(copy, Markdown.MdParser.MaxBytes);
            ForRestorePoint(point).Record(record.Path, bytes, DateTimeOffset.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { }
    }

    private static HistorySnapshot ToSnapshot(string folder, HistoryItem item) =>
        new(item.File, item.CreatedUtc.ToLocalTime(), item.Size, item.Sha256.ToUpperInvariant(), LeafSource, Path.Combine(folder, item.File));

    /// <summary>Leaf's versions of the note, newest first.</summary>
    public IReadOnlyList<HistorySnapshot> ListLeaf(string notePath)
    {
        lock (Gate)
        {
            string folder = FolderOf(notePath);
            if (!Directory.Exists(folder)) return [];
            return LoadIndex(folder, notePath).Items.Select(i => ToSnapshot(folder, i))
                .OrderByDescending(s => s.Time).ThenByDescending(s => s.Id, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>H6 A: Leafnote's snapshots of the note (<c>&lt;notes folder&gt;\.leafnote\history\&lt;first 16 of SHA-1 of the
    /// lower-case path under the folder, with /&gt;\&lt;ms&gt;.snap</c>), newest first. Only read.</summary>
    public static IReadOnlyList<HistorySnapshot> ListLeafnote(string notePath, string? notesRoot)
    {
        if (string.IsNullOrEmpty(notesRoot)) return [];
        string folder = LeafnoteFolderOf(notePath, notesRoot);
        if (!Directory.Exists(folder)) return [];
        var list = new List<HistorySnapshot>();
        try
        {
            foreach (string file in Directory.EnumerateFiles(folder, "*.snap"))
            {
                var info = new FileInfo(file);
                if (SafeFiles.IsReparsePoint(file)) continue;
                string id = Path.GetFileName(file);
                DateTimeOffset time = long.TryParse(Path.GetFileNameWithoutExtension(file), NumberStyles.None, CultureInfo.InvariantCulture, out long ms) && ms > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime() : new DateTimeOffset(info.LastWriteTimeUtc).ToLocalTime();
                list.Add(new HistorySnapshot(id, time, info.Length, "", LeafnoteSource, file));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list.OrderByDescending(s => s.Time).ToList();
    }

    public static string LeafnoteFolderOf(string notePath, string notesRoot)
    {
        string rel = Path.GetRelativePath(Path.GetFullPath(notesRoot), Path.GetFullPath(notePath)).Replace('\\', '/').TrimStart('/');
        string hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(rel.ToLowerInvariant()))).ToLowerInvariant()[..16];
        return Path.Combine(notesRoot, ".leafnote", "history", hash);
    }

    /// <summary>Leaf's and Leafnote's versions together, newest first.</summary>
    public IReadOnlyList<HistorySnapshot> List(string notePath, string? notesRoot) =>
        ListLeaf(notePath).Concat(ListLeafnote(notePath, notesRoot)).OrderByDescending(s => s.Time).ToList();

    /// <summary>The bytes of a version; null when it is missing, too large, or (Leaf's own) not what was kept.</summary>
    public static byte[]? Read(HistorySnapshot snapshot)
    {
        try
        {
            if (!File.Exists(snapshot.FilePath)) return null;
            byte[] bytes = SafeFiles.ReadBounded(snapshot.FilePath, Markdown.MdParser.MaxBytes);
            if (!snapshot.IsLeafnote && !string.Equals(SafeFiles.Sha256Hex(bytes), snapshot.Sha256, StringComparison.OrdinalIgnoreCase)) return null;
            return bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    /// <summary>Leaf's versions past the newest <see cref="Keep"/> (oldest first).</summary>
    public IReadOnlyList<HistorySnapshot> Excess(string notePath)
    {
        var all = ListLeaf(notePath);
        return all.Count <= Keep ? [] : all.Skip(Keep).Reverse().ToList();
    }

    /// <summary>H2 A, on the user's click: move the versions past <see cref="Keep"/> into
    /// <c>history\_to_delete\&lt;yyyyMMdd-HHmmss&gt;\&lt;key&gt;\</c>. Returns how many moved and the folder.</summary>
    public (int Moved, string? Folder) MoveExcessToDeleted(string notePath, DateTime now)
    {
        lock (Gate)
        {
            string folder = FolderOf(notePath);
            if (!Directory.Exists(folder)) return (0, null);
            var index = LoadIndex(folder, notePath);
            int extra = index.Items.Count - Keep;
            if (extra <= 0) return (0, null);
            var old = index.Items.OrderBy(i => i.CreatedUtc).ThenBy(i => i.File, StringComparer.Ordinal).Take(extra).ToList();
            string stamp = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string target = Path.Combine(Root, "_to_delete", stamp, KeyOf(notePath));
            for (int n = 2; Directory.Exists(target); n++) target = Path.Combine(Root, "_to_delete", stamp + "-" + n.ToString(CultureInfo.InvariantCulture), KeyOf(notePath));
            Directory.CreateDirectory(target);
            int moved = 0;
            foreach (var item in old)
            {
                string from = Path.Combine(folder, item.File);
                if (File.Exists(from)) File.Move(from, Path.Combine(target, item.File), overwrite: false);
                index.Items.Remove(item);
                moved++;
            }
            SaveIndex(folder, index);
            return (moved, target);
        }
    }

    /// <summary>A note renamed or moved: its versions follow it (the folder is named after the path).</summary>
    public void Move(string oldPath, string newPath)
    {
        lock (Gate)
        {
            string from = FolderOf(oldPath), to = FolderOf(newPath);
            if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(from)) return;
            var moving = LoadIndex(from, oldPath);
            Directory.CreateDirectory(to);
            var target = LoadIndex(to, newPath);
            target.Path = Path.GetFullPath(newPath);
            foreach (var item in moving.Items)
            {
                string src = Path.Combine(from, item.File);
                if (!File.Exists(src)) continue;
                string name = item.File;
                for (int n = 2; File.Exists(Path.Combine(to, name)); n++) name = Path.GetFileNameWithoutExtension(item.File) + "_" + n.ToString(CultureInfo.InvariantCulture) + ".md";
                File.Move(src, Path.Combine(to, name), overwrite: false);
                target.Items.Add(new HistoryItem { File = name, Sha256 = item.Sha256, Size = item.Size, CreatedUtc = item.CreatedUtc });
            }
            target.Items.Sort((a, b) => a.CreatedUtc.CompareTo(b.CreatedUtc));
            SaveIndex(to, target);
            moving.Items.Clear();
            SaveIndex(from, moving);
        }
    }

    /// <summary>Bytes of all of Leaf's versions (not counting <c>_to_delete</c>).</summary>
    public long TotalBytes()
    {
        if (!Directory.Exists(Root)) return 0;
        long sum = 0;
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(Root))
            {
                if (Path.GetFileName(dir).Equals("_to_delete", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string f in Directory.EnumerateFiles(dir, "*.md")) sum += new FileInfo(f).Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return sum;
    }
}
