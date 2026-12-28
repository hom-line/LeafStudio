namespace DuplexScanPDF.Imaging;

/// <summary>S4_8A_RESTORE_SPEC 6: output files are new files only. A name already taken gets " (2)", " (3)"...;
/// the bytes go to a temporary file in the same folder that is renamed only when complete, and the rename never
/// replaces an existing file. On any failure the temporary file is removed.</summary>
public static class SafeOutput
{
    /// <summary>The first free name among <c>stem.ext</c>, <c>stem (2).ext</c>, ... in <paramref name="folder"/>.</summary>
    public static string FreeName(string folder, string stem, string ext)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) stem = stem.Replace(c, '_');
        if (stem.Length == 0) stem = "document";
        for (int n = 1; n < 100_000; n++)
        {
            string p = Path.Combine(folder, (n == 1 ? stem : $"{stem} ({n})") + ext);
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
        throw new IOException("NO_FREE_NAME");
    }

    /// <summary>Writes a new file at <paramref name="path"/> (which must not exist) through a temporary file.</summary>
    public static void WriteNew(string path, Action<Stream> write)
    {
        string full = Path.GetFullPath(path);
        if (File.Exists(full)) throw new IOException("DESTINATION_EXISTS");
        string temp = TempName(full);
        try
        {
            using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(f);
                f.Flush(flushToDisk: true);
            }
            File.Move(temp, full, overwrite: false);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>A hidden-looking temporary name next to <paramref name="full"/>: <c>.name.xxxxxxxx.tmp</c>.</summary>
    public static string TempName(string full) =>
        Path.Combine(Path.GetDirectoryName(full)!, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
}
