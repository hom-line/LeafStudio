using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Update;

/// <summary>S6.83q (Q2 A): the update is the new Portable.zip. Before anything is changed it is unpacked beside the program folder,
/// and every file is compared with the zip's own MANIFEST.json (which the signed SHA-256 of the zip covers). Refused: a path that
/// leaves the folder, a link, too many or too large files, a file the list does not have or one that differs, another version.</summary>
public static class PackageCheck
{
    public const int MaxEntries = 50_000;
    public const long MaxTotal = 6L << 30;
    /// <summary>Room left on the disk after unpacking.</summary>
    public const long Spare = 100L << 20;

    /// <summary>Unpacks <paramref name="zip"/> into <paramref name="dest"/> (which must not exist) and checks it; null, or why not
    /// (then <paramref name="dest"/> may hold a part: the caller deletes it).</summary>
    public static string? Extract(string zip, string dest, string? version, Func<string, long>? freeSpace = null)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zip);
            var entries = archive.Entries.Where(e => !e.FullName.EndsWith('/') && !e.FullName.EndsWith('\\')).ToList();
            if (entries.Count == 0 || archive.Entries.Count > MaxEntries) return "update.install.problem.zip";
            long total = 0;
            foreach (var e in entries)
            {
                if (e.Length < 0 || (total += e.Length) > MaxTotal) return "update.install.problem.zip";
                if (((e.ExternalAttributes >> 16) & 0xF000) == 0xA000) return "update.install.problem.link";          // a Unix link
            }
            long free = (freeSpace ?? Free)(Path.GetDirectoryName(Path.GetFullPath(dest)) ?? dest);
            if (free >= 0 && free < total + Spare) return "update.install.problem.space";
            string prefix = Prefix(entries);
            string root = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(dest);
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries)
            {
                string name = e.FullName.Replace('\\', '/')[prefix.Length..];
                if (!Safe(name)) return "update.install.problem.path";
                string target = Path.GetFullPath(Path.Combine(dest, name));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return "update.install.problem.path";
                if (!written.Add(name)) return "update.install.problem.zip";
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                e.ExtractToFile(target, overwrite: false);
            }
            return Compare(dest, written, version);
        }
        catch (InvalidDataException) { return "update.install.problem.zip"; }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException) { return "update.install.problem.manifest"; }
        catch (IOException) { return "update.install.problem.io"; }
        catch (UnauthorizedAccessException) { return "update.install.problem.readonly"; }
    }

    private static long Free(string folder)
    {
        try { return new DriveInfo(Path.GetPathRoot(folder) ?? folder).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return -1; }
    }

    /// <summary>One top folder for everything ("Leaf Studio/...") is left out.</summary>
    private static string Prefix(List<ZipArchiveEntry> entries)
    {
        string first = entries[0].FullName.Replace('\\', '/');
        int slash = first.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0) return "";
        string top = first[..(slash + 1)];
        return entries.All(e => e.FullName.Replace('\\', '/').StartsWith(top, StringComparison.Ordinal)) ? top : "";
    }

    private static bool Safe(string name)
    {
        if (name.Length is 0 or > 400 || name.StartsWith('/') || name.Contains(':', StringComparison.Ordinal)) return false;
        return name.Split('/').All(p => p.Length > 0 && p != "." && p != ".." && !p.EndsWith('.') && !p.EndsWith(' ') && p.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);
    }

    private static string? Compare(string dest, HashSet<string> written, string? version)
    {
        string manifest = Path.Combine(dest, AppFolder.Manifest);
        if (!File.Exists(manifest) || JsonNode.Parse(File.ReadAllText(manifest)) is not JsonObject o || o["files"] is not JsonArray files) return "update.install.problem.manifest";
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            string path = f?["path"]?.GetValue<string>()?.Replace('\\', '/') ?? "";
            long size = f?["size"]?.GetValue<long>() ?? -1;
            string sha = f?["sha256"]?.GetValue<string>()?.ToLowerInvariant() ?? "";
            if (!Safe(path) || !listed.Add(path)) return "update.install.problem.manifest";
            string file = Path.Combine(dest, path);
            if (!File.Exists(file)) return "update.install.problem.manifest";
            using var stream = File.OpenRead(file);
            if (stream.Length != size || Convert.ToHexStringLower(SHA256.HashData(stream)) != sha) return "update.install.problem.manifest";
        }
        if (written.Any(w => !listed.Contains(w) && !w.Equals(AppFolder.Manifest, StringComparison.OrdinalIgnoreCase))) return "update.install.problem.manifest";
        if (!File.Exists(Path.Combine(dest, AppFolder.Exe))) return "update.install.problem.manifest";
        if (version is not null && !AppFolder.SameVersion(AppFolder.Version(dest), version)) return "update.install.problem.version";
        return null;
    }
}
