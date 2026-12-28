using System.Security.Cryptography;

namespace DuplexScanPDF.Notes;

/// <summary>Small file helpers shared by the index, canvas and plugin stores: bounded reads,
/// SHA-256, and the same temp-file + verify + replace pattern as test_notes' NoteArchive.</summary>
internal static class SafeFiles
{
    internal static Action<string, string, string>? BeforeReplace;

    public static string Sha256Hex(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static string Sha256Hex(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data));

    public static byte[] ReadBounded(string path, long maxBytes)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("File not found.", path);
        if (info.Length > maxBytes) throw new InvalidDataException("File exceeds size limit.");
        byte[] data = File.ReadAllBytes(path);
        if (data.LongLength > maxBytes) throw new InvalidDataException("File exceeds size limit.");
        return data;
    }

    /// <summary>Write to a temp file next to <paramref name="path"/>, run <paramref name="verify"/> on it,
    /// then replace atomically (File.Replace keeps a .bak) or move for a new file. Never copy-then-overwrite.</summary>
    public static void WriteAtomic(string path, Action<Stream> write, Action<string>? verify = null, string? backupPath = null)
        => WriteAtomicCore(path, write, verify, replaceExisting: true, backupPath);

    /// <summary>Commit a new file atomically. A destination created after the caller chose its name is never replaced.</summary>
    public static void WriteNewAtomic(string path, Action<Stream> write, Action<string>? verify = null)
        => WriteAtomicCore(path, write, verify, replaceExisting: false, backupPath: null);

    private static void WriteAtomicCore(string path, Action<Stream> write, Action<string>? verify, bool replaceExisting, string? backupPath = null)
    {
        string full = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(full) ?? throw new ArgumentException("No parent directory.", nameof(path));
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            verify?.Invoke(tmp);
            if (replaceExisting && File.Exists(full))
            {
                string backup = backupPath ?? (full + ".bak");
                BeforeReplace?.Invoke(tmp, full, backup);
                File.Replace(tmp, full, backup);
            }
            else File.Move(tmp, full);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
}
