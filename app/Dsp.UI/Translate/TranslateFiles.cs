using System.Text;
using System.Text.Json.Nodes;
using DuplexScanPDF.Imaging;

namespace DuplexScanPDF.Shell.UI.Translate;

internal static class TranslateFiles
{
    internal static bool IsPdf(string path) => Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    internal static string Extension(TranslateOutput kind) => kind switch
    {
        TranslateOutput.Markdown => ".md",
        TranslateOutput.Text => ".txt",
        TranslateOutput.Work => ".dsptr.json",
        TranslateOutput.Note => ".dspnote.zip",
        _ => ".pdf",
    };

    internal static string EnsureCompoundExtension(string path, TranslateOutput kind)
    {
        string extension = Extension(kind);
        if (path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return path;
        string tail = kind == TranslateOutput.Work ? ".json" : ".zip";
        if (path.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) path = path[..^tail.Length];
        return path + extension;
    }

    internal static string FreeName(string path)
    {
        if (!Path.Exists(path)) return path;
        string stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        string extension = Path.GetExtension(path);
        for (int i = 1; i < 10000; i++)
        {
            string candidate = $"{stem} ({i}){extension}";
            if (!Path.Exists(candidate)) return candidate;
        }
        throw new IOException("NO_FREE_NAME");
    }

    // The PDF and note writers use fixed temp names next to their output.
    // Give those writers a private directory so their temp cleanup cannot touch an existing document.
    internal static JsonObject StageNew(string path, Func<string, JsonObject> write)
    {
        string folder = Path.Combine(Path.GetDirectoryName(path)!, ".dsp-translate-" + Guid.NewGuid().ToString("N"));
        string staging = Path.Combine(folder, Path.GetFileName(path));
        Directory.CreateDirectory(folder);
        try
        {
            var report = write(staging);
            File.Move(staging, path, overwrite: false);
            return report;
        }
        finally
        {
            DeleteTemp(staging);
            try { Directory.Delete(folder); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static void WriteText(string path, string text)
    {
        string temp = SafeOutput.TempName(Path.GetFullPath(path));
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
                writer.Write(text);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { DeleteTemp(temp); }
    }

    private static void DeleteTemp(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
