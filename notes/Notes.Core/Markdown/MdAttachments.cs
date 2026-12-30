using System.Globalization;
using DuplexScanPDF.Notes.Edit;

namespace DuplexScanPDF.Notes.Markdown;

/// <summary>LN2 (E6 A): pictures pasted or dropped into a Markdown note go to <c>Attachments\</c> at the top of the
/// note's notes folder (Leafnote's place), as a new file (a taken name gets -2, -3…; nothing is replaced); a dropped
/// file is copied, never moved. At most 20 MB; png, jpg, gif, webp, bmp only. The note gets <c>![[name]]</c>.</summary>
public static class MdAttachments
{
    public const string Folder = "Attachments";
    public const long MaxBytes = 20L * 1024 * 1024;
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" };

    public sealed record Saved(bool Ok, string? Path, string? Embed, NoteMessage? Problem);

    public static string FolderOf(string root) => System.IO.Path.Combine(root, Folder);

    /// <summary>A pasted picture: <c>Pasted image yyyyMMddHHmmss.png</c>.</summary>
    public static Saved SaveBytes(string root, byte[] bytes, string extension, DateTimeOffset now)
    {
        string ext = extension.StartsWith('.') ? extension : "." + extension;
        string name = "Pasted image " + now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + ext.ToLowerInvariant();
        return Write(root, name, bytes);
    }

    /// <summary>A dropped picture file, copied under its own name.</summary>
    public static Saved CopyFile(string root, string source)
    {
        string name = System.IO.Path.GetFileName(source);
        if (!Extensions.Contains(System.IO.Path.GetExtension(name))) return Problem("core.md.image_kind", name + "：不是 png、jpg、gif、webp、bmp 圖片", name);
        try
        {
            var info = new FileInfo(source);
            if (!info.Exists) return Problem("core.write.missing", name + "：找不到檔案", name);
            if (info.Length > MaxBytes) return Problem("core.md.image_size", name + "：超過 20 MB", name);
            return Write(root, name, File.ReadAllBytes(source));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Problem("core.md.image_failed", name + "：沒有存成功：" + ex.Message, name, ex.Message); }
    }

    private static Saved Write(string root, string name, byte[] bytes)
    {
        string ext = System.IO.Path.GetExtension(name);
        if (!Extensions.Contains(ext)) return Problem("core.md.image_kind", name + "：不是 png、jpg、gif、webp、bmp 圖片", name);
        if (bytes.Length > MaxBytes) return Problem("core.md.image_size", name + "：超過 20 MB", name);
        if (bytes.Length == 0) return Problem("core.md.image_failed", name + "：沒有存成功：0 bytes", name, "0 bytes");
        string folder = FolderOf(root), stem = System.IO.Path.GetFileNameWithoutExtension(name);
        for (int n = 1; n < 1000; n++)
        {
            string file = n == 1 ? name : stem + "-" + n.ToString(CultureInfo.InvariantCulture) + ext;
            string target = System.IO.Path.Combine(folder, file);
            if (File.Exists(target)) continue;
            try
            {
                Directory.CreateDirectory(folder);
                SafeFiles.WriteNewAtomic(target, s => s.Write(bytes));
            }
            catch (IOException) when (File.Exists(target)) { continue; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Problem("core.md.image_failed", name + "：沒有存成功：" + ex.Message, name, ex.Message); }
            if (!File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) return Problem("core.md.image_failed", name + "：沒有存成功：read back", name, "read back");
            return new Saved(true, target, "![[" + file + "]]", null);
        }
        return Problem("core.md.image_failed", name + "：沒有存成功：name", name, "name");
    }

    /// <summary>E4 A: where <c>![[target]]</c> or <c>![](target)</c> of a note is: a path below the root as written
    /// (with / ), else the note's own folder, the root's <c>Attachments\</c>, the root. Null when it is none of them, not a
    /// picture, outside the root, or an address (pictures from the web are never loaded).</summary>
    public static string? Resolve(string root, string notePath, string target)
    {
        string t = Uri.UnescapeDataString(target.Trim());
        if (t.Length == 0 || t.Contains("://", StringComparison.Ordinal) || t.StartsWith("//", StringComparison.Ordinal) || t.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;
        if (!Extensions.Contains(System.IO.Path.GetExtension(t))) return null;
        string rootFull = System.IO.Path.GetFullPath(root).TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
        var candidates = new List<string>();
        string noteDir = System.IO.Path.GetDirectoryName(notePath) ?? root;
        if (t.Contains('/') || t.Contains('\\'))
        {
            candidates.Add(System.IO.Path.Combine(noteDir, t));
            candidates.Add(System.IO.Path.Combine(root, t));
        }
        else
        {
            candidates.Add(System.IO.Path.Combine(noteDir, t));
            candidates.Add(System.IO.Path.Combine(FolderOf(root), t));
            candidates.Add(System.IO.Path.Combine(root, t));
        }
        foreach (string c in candidates)
        {
            string full;
            try { full = System.IO.Path.GetFullPath(c); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue;
            if (File.Exists(full)) return full;
        }
        return null;
    }

    private static Saved Problem(string key, string zh, params string[] args) => new(false, null, null, NoteMessage.Of(key, zh, args));
}
