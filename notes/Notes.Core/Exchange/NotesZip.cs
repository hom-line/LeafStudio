using System.IO.Compression;
using System.Security.Cryptography;

namespace DuplexScanPDF.Notes.Exchange;

/// <summary>The outcome of a backup. <see cref="Code"/>: OK, CANCELLED, EXISTS (a file is already there; nothing
/// written), INSIDE_FOLDER (the ZIP would be inside the folder it backs up), NO_FOLDER, FAILED, VERIFY_FAILED.
/// <see cref="Skipped"/> are files that could not be read (open elsewhere, no access); they are not in the ZIP.</summary>
public sealed record NotesZipResult(string Code, string? ZipPath, int Files, long Bytes, IReadOnlyList<string> Skipped, string? Error = null)
{
    public bool Ok => Code == "OK";
}

/// <summary>LN4 (H11, H12 A): one notes folder into a ZIP with .NET's own <see cref="ZipArchive"/> (no PowerShell).
/// The folders <c>.git</c>, <c>_to_delete</c>, <c>.trash</c> and <c>node_modules</c> are left out (at any depth), and
/// so is anything reached through a link to another place; <c>.leafnote\</c> goes in. Leaf's own data is never in it.
/// Written to a temp file beside the target, then opened again and every entry's SHA-256 compared with what was read;
/// only then given its name. An existing file is never replaced. Cancelled or failed: no file is left.</summary>
public static class NotesZip
{
    public static readonly IReadOnlySet<string> SkippedFolders =
        new HashSet<string>([".git", "_to_delete", ".trash", "node_modules"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Test hook: runs after each file is added.</summary>
    internal static Action<int>? AfterFile;

    public static string DefaultName(string folder, DateTime today) =>
        Path.GetFileName(Path.GetFullPath(folder).TrimEnd('\\', '/')) + "-Backup-" + today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".zip";

    public static IReadOnlyList<string> FilesOf(string folder, CancellationToken cancel = default)
    {
        string root = Path.GetFullPath(folder).TrimEnd('\\', '/');
        var list = new List<string>();
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            string dir = stack.Pop();
            string[] files, dirs;
            try { files = Directory.GetFiles(dir); dirs = Directory.GetDirectories(dir); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (string f in files) if (!SafeFiles.IsReparsePoint(f)) list.Add(f);
            foreach (string d in dirs)
                if (!SkippedFolders.Contains(Path.GetFileName(d)) && !SafeFiles.IsReparsePoint(d)) stack.Push(d);
        }
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    public static bool IsInside(string zipPath, string folder)
    {
        string z = Path.GetFullPath(zipPath), f = Path.GetFullPath(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return z.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    public static NotesZipResult Write(string folder, string zipPath, IProgress<(int Done, int Total)>? progress = null, CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return new("NO_FOLDER", null, 0, 0, []);
        string root = Path.GetFullPath(folder).TrimEnd('\\', '/');
        string target = Path.GetFullPath(zipPath);
        if (IsInside(target, root)) return new("INSIDE_FOLDER", target, 0, 0, []);
        if (File.Exists(target) || Directory.Exists(target)) return new("EXISTS", target, 0, 0, []);
        string temp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".partial";
        var skipped = new List<string>();
        var written = new List<(string Name, string Sha, long Size)>();
        try
        {
            var files = FilesOf(root, cancel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                for (int i = 0; i < files.Count; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    string file = files[i];
                    string name = Path.GetRelativePath(root, file).Replace('\\', '/');
                    FileStream source;
                    try { source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped.Add(name); progress?.Report((i + 1, files.Count)); continue; }
                    using (source)
                    {
                        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                        try { entry.LastWriteTime = File.GetLastWriteTime(file); } catch (ArgumentOutOfRangeException) { }
                        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        long size = 0;
                        using (var dest = entry.Open())
                        {
                            var buffer = new byte[81920];
                            int n;
                            while ((n = source.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                cancel.ThrowIfCancellationRequested();
                                dest.Write(buffer, 0, n);
                                sha.AppendData(buffer, 0, n);
                                size += n;
                            }
                        }
                        written.Add((name, Convert.ToHexString(sha.GetHashAndReset()), size));
                    }
                    AfterFile?.Invoke(i);
                    progress?.Report((i + 1, files.Count));
                }
            }
            cancel.ThrowIfCancellationRequested();
            if (!Verify(temp, written)) { TryDelete(temp); return new("VERIFY_FAILED", null, 0, 0, skipped); }
            File.Move(temp, target, overwrite: false);
            return new("OK", target, written.Count, written.Sum(w => w.Size), skipped);
        }
        catch (OperationCanceledException)
        {
            TryDelete(temp);
            return new("CANCELLED", null, 0, 0, skipped);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            TryDelete(temp);
            if (File.Exists(target) && ex is IOException) return new("EXISTS", target, 0, 0, skipped);
            return new("FAILED", null, 0, 0, skipped, ex.Message);
        }
    }

    /// <summary>Open the ZIP again: the same entries, each with the size and SHA-256 that were read.</summary>
    internal static bool Verify(string zipPath, IReadOnlyList<(string Name, string Sha, long Size)> expected)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.Entries.Count != expected.Count) return false;
        var byName = zip.Entries.ToDictionary(e => e.FullName, StringComparer.Ordinal);
        foreach (var (name, sha, size) in expected)
        {
            if (!byName.TryGetValue(name, out var entry) || entry.Length != size) return false;
            using var s = entry.Open();
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(s)), sha, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>Only our own unfinished temp file is ever removed.</summary>
    private static void TryDelete(string temp)
    {
        try { if (temp.EndsWith(".partial", StringComparison.Ordinal) && File.Exists(temp)) File.Delete(temp); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
