extern alias leafcore;

using System.Text;
using leafcore::Leaf.Tools;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.47 (P1-P3 A): an answer or a conversation as Markdown, Word, Excel or PowerPoint, written whole to the file the person chose.</summary>
public static class ChatExport
{
    public static readonly IReadOnlyList<string> Formats = ["md", "docx", "xlsx", "pptx"];

    /// <summary>Excel needs a table (as S6.18's note export).</summary>
    public static bool HasTable(string markdown) => MarkdownBlocks.Parse(markdown).Blocks.Any(b => b.Kind == "table");

    /// <summary>The file's bytes; null when it cannot be written in that format (Excel without a table).</summary>
    public static byte[]? Bytes(string format, string markdown, string title)
    {
        if (format == "md") return new UTF8Encoding(false).GetBytes(markdown);
        var doc = MarkdownBlocks.Parse(markdown);
        leafcore::Leaf.Contracts.Result<OfficeExportOutput>? made = format switch
        {
            "docx" => OfficeExport.Docx(doc, title, new Dictionary<Guid, ExportImage>(), null),
            "xlsx" => OfficeExport.Xlsx(doc),
            "pptx" => OfficeExport.Pptx(doc, title),
            _ => null,
        };
        return made is { Ok: true } r ? r.Value.Bytes : null;
    }

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>A file name from a title: no characters Windows refuses, not a device name (CON, NUL...), at most 60 characters (a surrogate
    /// pair never cut), no trailing space or dot, never empty (agy647 #8).</summary>
    public static string FileName(string title, string format)
    {
        var s = new StringBuilder();
        foreach (char c in title.Trim())
            s.Append(Path.GetInvalidFileNameChars().Contains(c) || char.IsControl(c) ? '_' : c);
        string name = s.ToString().Trim(' ', '.');
        if (name.Length > 60) name = name[..(char.IsHighSurrogate(name[59]) ? 59 : 60)].Trim(' ', '.');
        if (Reserved.Contains(name.Split('.')[0].TrimEnd(' '))) name = "_" + name;
        return (name.Length > 0 ? name : "Leaf Chat") + "." + format;
    }

    /// <summary>Written whole: a new temporary file next to it, on the disk, then moved (the person chose to replace it). False when it could
    /// not be written, the target is a link, or the path is not one Windows takes; never throws (agy647 #8).</summary>
    public static bool Write(string path, byte[] bytes)
    {
        string? temp = null;
        try
        {
            var target = new FileInfo(path);
            if (target.Exists && (target.LinkTarget is not null || (target.Attributes & FileAttributes.ReparsePoint) != 0)) return false;
            if (target.Directory is not { Exists: true }) return false;   // the folder itself may be a link: the person chose it in the save dialog
            temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
            temp = null;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
        finally
        {
            if (temp is not null)
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { }
        }
    }
}
