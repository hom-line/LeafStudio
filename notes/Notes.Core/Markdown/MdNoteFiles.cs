using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Links;

namespace DuplexScanPDF.Notes.Markdown;

/// <summary>LN2: saving, making, renaming and putting away whole Markdown notes. Every change of an existing file goes
/// through <see cref="MdNoteWriter"/> or checks the same things first (still what the scan saw, not open elsewhere);
/// a new file never replaces one that is there; nothing is deleted (rule 7: put into <c>_to_delete\</c>).</summary>
public static class MdNoteFiles
{
    /// <summary>Characters a Windows file name cannot have, and the ones a [[link]] name cannot have.</summary>
    private static readonly char[] NotInName = [.. Path.GetInvalidFileNameChars(), '[', ']', '|', '#', '^'];

    /// <summary>E2 A: the editor's 儲存. The file changed or open elsewhere since the scan: it is left as it is and the
    /// typed text is kept beside it as a conflict copy (SAVED_AS_CONFLICT_COPY); otherwise one job with its own restore
    /// point, BOM and line breaks kept (M6 A).</summary>
    public static NoteWriteResult SaveText(RestorePointStore store, NoteIndexEntry entry, string newText)
    {
        var job = MdEdits.WholeTextJob(entry, newText);
        var (refused, skipped) = MdNoteWriter.Sort([job]);
        if (refused.Count > 0) return new NoteWriteResult(null, [], refused.Select(m => m.Zh).ToList()) { RefusedText = refused };
        if (skipped.Count > 0)
        {
            bool bom = false;
            try { bom = File.ReadAllBytes(entry.Path).AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            string copy = MdNoteWriter.WriteConflictCopy(entry.Path, MdParser.Encode(newText, bom));
            return new NoteWriteResult(null, [new NoteWriteItem(entry.Path, entry.Title, "SAVED_AS_CONFLICT_COPY", null, copy)], []);
        }
        return MdNoteWriter.Apply(store, "edit: " + Path.GetFileName(entry.Path), [job]);
    }

    /// <summary>A name usable as a file name and a link: the characters neither may have become a space, spaces are
    /// squeezed, at most 120 characters; empty when nothing is left.</summary>
    public static string FileTitle(string title)
    {
        var chars = title.Select(c => NotInName.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray();
        string s = string.Join(" ", new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');
        if (s.Length > 120) s = s[..120].TrimEnd();
        return s;
    }

    /// <summary>E10 A: a new UTF-8 .md (no BOM, LF) named after <paramref name="title"/> in <paramref name="folder"/>.
    /// A file of that name already there: nothing is written. Read back after writing.</summary>
    public static NewNoteResult Create(string folder, string title, string text)
    {
        string name = FileTitle(title);
        if (name.Length == 0 || !WikiLinks.IsLinkableTitle(name))
            return new(false, "這個標題不能當作連結（不能有 [ ] | 或換行）。", null, default) { Text = NoteMessage.Of("core.new.bad_title", "這個標題不能當作連結（不能有 [ ] | 或換行）。") };
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
            return new(false, "沒有可以存放新筆記的資料夾。", null, default) { Text = NoteMessage.Of("core.new.no_folder", "沒有可以存放新筆記的資料夾。") };
        string target = Path.Combine(folder, name + ".md");
        if (File.Exists(target) || Directory.Exists(target))
            return new(false, $"「{name}.md」已經有了，沒有寫入。", target, NotesIndexer.MarkdownId(target)) { Text = NoteMessage.Of("core.md.exists", $"「{name}.md」已經有了，沒有寫入。", name + ".md") };
        byte[] bytes = MdParser.Encode(MdEdits.MatchLineEndings(text.Replace("\r\n", "\n", StringComparison.Ordinal), "\n"), false);
        try
        {
            Directory.CreateDirectory(folder);
            SafeFiles.WriteNewAtomic(target, s => s.Write(bytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (File.Exists(target) && !File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes))
                return new(false, $"「{name}.md」已經有了，沒有寫入。", target, NotesIndexer.MarkdownId(target)) { Text = NoteMessage.Of("core.md.exists", $"「{name}.md」已經有了，沒有寫入。", name + ".md") };
            return new(false, "新筆記沒有存成功，沒有留下檔案。", null, default) { Text = NoteMessage.Of("core.new.not_saved", "新筆記沒有存成功，沒有留下檔案。") };
        }
        if (!File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes))
            return new(false, "新筆記存好後讀回不一致：" + name + ".md", target, NotesIndexer.MarkdownId(target)) { Text = NoteMessage.Of("core.new.verify_mismatch", "新筆記存好後讀回不一致：" + name + ".md", name + ".md") };
        return new(true, $"已建立新筆記「{name}.md」。", target, NotesIndexer.MarkdownId(target)) { Text = NoteMessage.Of("core.new.created", $"已建立新筆記「{name}.md」。", name + ".md") };
    }

    /// <summary>E12 A: put the note into <c>&lt;root&gt;\_to_delete\&lt;yyyyMMdd-HHmmss&gt;\</c> (same folders below the
    /// root), never deleting it. It must still be what the scan saw and not open elsewhere. Returns where it went.</summary>
    public static (string? Path, NoteMessage? Problem) MoveToDeleted(NoteIndexEntry entry, string root, DateTime now)
    {
        string name = Path.GetFileName(entry.Path);
        if (!entry.IsMarkdownNote) return (null, NoteMessage.Of("core.write.md_not_note", name + "：不是可以寫入的 Markdown 筆記", name));
        if (!File.Exists(entry.Path)) return (null, NoteMessage.Of("core.write.missing", name + "：找不到檔案", name));
        if (NoteTextWriter.InUse(entry.Path)) return (null, NoteMessage.Of("core.write.in_use", name + "：檔案正在被其他程式使用（例如 test_notes 開著），請先關掉", name));
        if (!string.Equals(SafeFiles.Sha256Hex(entry.Path), entry.Sha256, StringComparison.OrdinalIgnoreCase)) return (null, NoteTextWriter.ChangedSinceScan(name));
        string full = Path.GetFullPath(entry.Path), rootFull = Path.GetFullPath(root);
        string relative = full.StartsWith(rootFull.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? Path.GetRelativePath(rootFull, full) : name;
        string stamp = now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        for (int n = 1; ; n++)
        {
            string folder = Path.Combine(rootFull, "_to_delete", n == 1 ? stamp : stamp + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture));
            string target = Path.Combine(folder, relative);
            if (File.Exists(target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            try { File.Move(full, target, overwrite: false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (File.Exists(target) && n < 20) continue;
                return (null, NoteMessage.Of("core.md.move_failed", name + "：沒有移成功：" + ex.Message, name, ex.Message));
            }
            return (target, null);
        }
    }

    /// <summary>The file a rename of <paramref name="entry"/> to <paramref name="newTitle"/> would make (same folder).</summary>
    public static string RenamedPath(NoteIndexEntry entry, string newTitle) =>
        Path.Combine(Path.GetDirectoryName(entry.Path)!, FileTitle(newTitle) + Path.GetExtension(entry.Path));
}
