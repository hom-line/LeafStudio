using System.Text;
using LeafStem.Core.Security;
using LeafStem.Orchestrator.Workspace;

namespace LeafStem.UI.Workbench;

/// <summary>How a file is shown. The texts are "workbench.look." + the name.</summary>
public enum FileLook
{
    /// <summary>With colours, folding and everything else.</summary>
    Full,
    /// <summary>5 to 50 MB: only the text.</summary>
    Plain,
    TooLarge,
    /// <summary>One line is so long that showing it would stop the window.</summary>
    LongLine,
    /// <summary>So many lines that the editor would need too much memory.</summary>
    ManyLines,
    /// <summary>A picture, PDF, Office file, program: not shown here yet.</summary>
    NotText,
    Missing,
    Unreadable,
}

/// <summary>A file as it was read. Text is null when it cannot be shown.</summary>
public sealed record WorkbenchFile(string Path, FileLook Look, string? Text, string Encoding, string LineEnds, long Size, DateTime WrittenUtc)
{
    /// <summary>S6.62: of the bytes that were read; saving compares it, so that nothing another program wrote is lost.</summary>
    public string Stamp { get; init; } = "";
    /// <summary>S6.79: the longest line (a notebook may have a picture on one line: it is shown as cells only).</summary>
    public int Longest { get; init; }
    /// <summary>S6.80: too large to be read, and its first bytes say it is no text: it is shown as its bytes.</summary>
    public bool Bytes { get; init; }

    public const long FullLimit = 5L << 20, PlainLimit = 50L << 20;
    public const int LineLimit = 200_000, LinesLimit = 2_000_000;

    private static readonly HashSet<string> NotHere = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".webp", ".tif", ".tiff", ".heic", ".pdf", ".doc", ".docx", ".docm", ".xls", ".xlsx", ".xlsm",
        ".ppt", ".pptx", ".pptm", ".vsd", ".vsdx", ".odt", ".ods", ".odp", ".zip", ".7z", ".rar", ".gz", ".tar", ".exe", ".dll", ".pdb", ".msi", ".mp3", ".mp4",
        ".wav", ".flac", ".ogg", ".m4a", ".avi", ".mkv", ".mov", ".webm", ".wmv", ".ttf", ".otf", ".woff", ".woff2", ".gguf", ".onnx", ".mat", ".sqlite", ".db",
    };

    /// <summary>Reads a file, never with the right to write, and lets other programs go on writing it. Does not throw for a file that
    /// cannot be read.</summary>
    public static async Task<WorkbenchFile> ReadAsync(string path, CancellationToken cancel = default)
    {
        string full = System.IO.Path.GetFullPath(path);
        WorkbenchFile Not(FileLook look, long size = 0, DateTime written = default) => new(full, look, null, "", "", size, written);
        try
        {
            var info = new FileInfo(full);
            if (!info.Exists) return Not(FileLook.Missing);
            var (size, written) = (info.Length, info.LastWriteTimeUtc);
            if (NotHere.Contains(info.Extension)) return Not(FileLook.NotText, size, written);
            if (size > PlainLimit) return Not(FileLook.TooLarge, size, written) with { Bytes = Binary(full) };          // S6.80: bytes go to Hex
            byte[] bytes;
            await using (var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true))
            {
                // another program may be writing: never more than the limit, however much it grows
                using var all = new MemoryStream((int)Math.Min(size, PlainLimit));
                var part = new byte[1 << 16];
                for (int n; (n = await file.ReadAsync(part, cancel).ConfigureAwait(false)) > 0;)
                {
                    if (all.Length + n > PlainLimit) return Not(FileLook.TooLarge, file.Length, written);
                    all.Write(part, 0, n);
                }
                bytes = all.ToArray();
            }
            var (text, encoding) = Decode(bytes);
            if (text is null) return Not(FileLook.NotText, bytes.Length, written);
            var (ends, longest, count) = Lines(text);
            if (count > LinesLimit) return Not(FileLook.ManyLines, bytes.Length, written);
            bool notebook = full.EndsWith(".ipynb", StringComparison.OrdinalIgnoreCase);          // S6.79 (codex679 #11): Jupyter writes a picture on one line
            if (longest > LineLimit && !notebook) return Not(FileLook.LongLine, bytes.Length, written);
            return new WorkbenchFile(full, bytes.Length > FullLimit ? FileLook.Plain : FileLook.Full, text, encoding, ends, bytes.Length, written) { Stamp = HumanWorkspaceFileService.StampOf(bytes), Longest = longest };
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return Not(FileLook.Missing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return Not(FileLook.Unreadable); }
    }

    /// <summary>S6.80: a large file with a zero byte in its first 8 KB and no mark of UTF-16 is no text (it is shown as its bytes).</summary>
    private static bool Binary(string path)
    {
        using var file = OpenShared(path);
        var head = new byte[8192];
        int n = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        var bytes = head.AsSpan(0, n);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return false;
        return bytes.Contains((byte)0);
    }

    /// <summary>S6.80: for the viewers: only reading, and other programs may go on writing it or delete it meanwhile.</summary>
    public static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);

    /// <summary>The file may be another one than was read (only its time and size are looked at).</summary>
    public bool MayHaveChanged()
    {
        try
        {
            var info = new FileInfo(Path);
            return info.Exists ? Look == FileLook.Missing || info.LastWriteTimeUtc != WrittenUtc || info.Length != Size : Look != FileLook.Missing;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Look != FileLook.Unreadable; }
    }

    /// <summary>The text and the name of its encoding; (null, "") when it is no text. "?" = not known, every byte shown as one sign.</summary>
    internal static (string? Text, string Encoding) Decode(byte[] bytes)
    {
        var strict = DecoderFallback.ExceptionFallback;
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0, 0])) return (null, "");
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            bool big = bytes[0] == 0xFE;
            return Try(new UnicodeEncoding(big, false, true), 2) is { } wide ? (wide, big ? "UTF-16 BE" : "UTF-16 LE") : (null, "");
        }
        if (bytes.AsSpan().Contains((byte)0)) return (null, "");
        bool bom = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]);
        if (Try(new UTF8Encoding(false, true), bom ? 3 : 0) is { } utf8) return (utf8, bom ? "UTF-8 BOM" : "UTF-8");
        var big5 = CodePagesEncodingProvider.Instance.GetEncoding(950, EncoderFallback.ExceptionFallback, strict);
        // .NET gives the bytes 80 and FF, which Big5 does not have, these two signs instead of an error
        if (big5 is not null && Try(big5, 0) is { } chinese && !chinese.AsSpan().ContainsAny('\u0080', '\uF8F8')) return (chinese, "Big5");
        return (System.Text.Encoding.Latin1.GetString(bytes), "?");

        string? Try(Encoding encoding, int skip)
        {
            try { return encoding.GetString(bytes, skip, bytes.Length - skip); }
            catch (DecoderFallbackException) { return null; }
        }
    }

    /// <summary>CRLF, LF, CR, "mixed" or "" (one line), the length of the longest line, and how many there are.</summary>
    internal static (string Ends, int Longest, int Count) Lines(string text)
    {
        int crlf = 0, lf = 0, cr = 0, start = 0, longest = 0;
        while (text.AsSpan(start).IndexOfAny('\r', '\n') is >= 0 and var n)
        {
            longest = Math.Max(longest, n);
            int at = start + n;
            if (text[at] == '\n') lf++;
            else if (at + 1 < text.Length && text[at + 1] == '\n') { crlf++; at++; }
            else cr++;
            start = at + 1;
        }
        longest = Math.Max(longest, text.Length - start);
        int kinds = (crlf > 0 ? 1 : 0) + (lf > 0 ? 1 : 0) + (cr > 0 ? 1 : 0);
        return (kinds > 1 ? "mixed" : crlf > 0 ? "CRLF" : lf > 0 ? "LF" : cr > 0 ? "CR" : "", longest, crlf + lf + cr + 1);
    }

    /// <summary>Is the file in the folder, as the two are written?</summary>
    public static bool In(string path, string? folder) => StemFiles.Inside(path, folder);
}
