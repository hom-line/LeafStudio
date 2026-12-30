using System.Globalization;
using System.Text.RegularExpressions;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Links;
using DuplexScanPDF.Notes.Markdown;

namespace DuplexScanPDF.Notes.Knowledge;

/// <summary>A <c>[[link]]</c> to a name no note or file has. <see cref="Line"/> counts from 0; null for a .tnote.</summary>
public sealed record DoctorBrokenLink(NoteIndexEntry Source, string Target, int? Line);

/// <summary>An attachment no note uses: a picture or PDF in a notes folder's <c>Attachments\</c>.</summary>
public sealed record DoctorAttachment(string Root, string Path, long Size);

public sealed record DoctorReport(
    IReadOnlyList<DoctorAttachment> UnusedAttachments,
    IReadOnlyList<DoctorBrokenLink> BrokenLinks,
    IReadOnlyList<NoteIndexEntry> ShortNotes,
    IReadOnlyList<NoteIndexEntry> NoFrontmatter,
    int Score,
    bool LinksSkipped)
{
    public int Problems => UnusedAttachments.Count + BrokenLinks.Count + ShortNotes.Count + NoFrontmatter.Count;
}

/// <summary>LN4 (H8～H10 A): the notes health check. Reading only: nothing is written while it scans.
/// Unused attachments are looked for only in <c>Attachments\</c> (other pictures and PDFs in a notes folder may be
/// notes); broken links are those of .md and .tnote notes; short notes (under <see cref="ShortWords"/> words) and notes
/// without YAML are .md only. The score is Leafnote's: 100 − 4 per unused attachment − 3 per broken link − 2 per short
/// note − 1 per note without YAML (at most 15), never below 20.</summary>
public static partial class NoteDoctor
{
    public const int ShortWords = 10;
    public static readonly IReadOnlySet<string> AttachmentExtensions =
        new HashSet<string>([.. MdAttachments.Extensions, ".svg", ".pdf"], StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"!?\[[^\]\n]*\]\(([^)\n]+)\)")] private static partial Regex MarkdownRef();

    public static int ScoreOf(int unused, int broken, int shortNotes, int noFrontmatter) =>
        Math.Max(20, Math.Min(100, 100 - (unused * 4 + broken * 3 + shortNotes * 2 + Math.Min(15, noFrontmatter))));

    public static DoctorReport Scan(IReadOnlyList<NoteIndexEntry> entries, IReadOnlyList<string> roots,
        IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        var rootList = roots.Select(r => Path.GetFullPath(r).TrimEnd('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // every file that is not a note, by name, so ![[圖.png]] and [[文件.pdf]] are not broken links
        var filesByName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var attachments = new List<DoctorAttachment>();
        foreach (string root in rootList)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (string file in Files(root, cancel))
            {
                string name = Path.GetFileName(file);
                if (!filesByName.TryGetValue(name, out var list)) filesByName[name] = list = [];
                list.Add(file);
            }
            string folder = MdAttachments.FolderOf(root);
            if (Directory.Exists(folder))
                foreach (string file in Files(folder, cancel))
                    if (AttachmentExtensions.Contains(Path.GetExtension(file)))
                        attachments.Add(new DoctorAttachment(root, file, SafeLength(file)));
        }
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var shortNotes = new List<NoteIndexEntry>();
        var noYaml = new List<NoteIndexEntry>();
        var mdDocs = new Dictionary<string, MdDocument>(StringComparer.OrdinalIgnoreCase);
        var md = entries.Where(e => e.IsMarkdownNote).OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToList();
        int done = 0;
        foreach (var e in md)
        {
            cancel.ThrowIfCancellationRequested();
            MdDocument doc;
            try { doc = MdParser.Load(e.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { progress?.Report(++done); continue; }
            mdDocs[e.Path] = doc;
            if (doc.Words < ShortWords) shortNotes.Add(e);
            if (MdText.SplitFrontmatter(doc.Text) is null) noYaml.Add(e);
            foreach (var link in doc.Links)
                foreach (string f in Resolve(link.Target, e, filesByName)) used.Add(f);
            foreach (Match m in MarkdownRef().Matches(doc.Text))
            {
                string target = RefTarget(m.Groups[1].Value);
                if (target.Length == 0) continue;
                foreach (string f in Resolve(target, e, filesByName)) used.Add(f);
            }
            progress?.Report(++done);
        }
        // white boards name their files in their JSON
        foreach (var c in entries.Where(e => e.Kind == ".canvas"))
        {
            cancel.ThrowIfCancellationRequested();
            string raw;
            try { raw = File.ReadAllText(c.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            string flat = raw.Replace("\\\\", "/", StringComparison.Ordinal).Replace('\\', '/');
            foreach (var a in attachments)
            {
                string rel = Path.GetRelativePath(a.Root, a.Path).Replace('\\', '/');
                if (flat.Contains(rel, StringComparison.OrdinalIgnoreCase) || flat.Contains(Path.GetFileName(a.Path), StringComparison.OrdinalIgnoreCase)) used.Add(a.Path);
            }
        }
        var unused = attachments.Where(a => !used.Contains(a.Path)).OrderBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ToList();

        var broken = new List<DoctorBrokenLink>();
        bool skipped = false;
        try
        {
            var graph = LinkGraph.Build(entries);
            var byId = entries.Where(e => e.IsLinkedNote).GroupBy(e => e.DocumentId).ToDictionary(g => g.Key, g => g.First());
            foreach (var u in graph.Unresolved)
            {
                if (!byId.TryGetValue(u.From, out var source)) continue;
                if (Resolve(u.Target, source, filesByName).Any()) continue;
                int? line = null;
                if (mdDocs.TryGetValue(source.Path, out var doc))
                {
                    var link = doc.Links.FirstOrDefault(l => WikiLinks.TitleComparer.Equals(WikiLinks.NormalizeTitle(l.Target), WikiLinks.NormalizeTitle(u.Target)));
                    if (link is not null) line = LineOf(doc.Text, link.Index);
                }
                broken.Add(new DoctorBrokenLink(source, u.Target, line));
            }
        }
        catch (InvalidDataException) { skipped = true; }
        broken = broken.OrderBy(b => b.Source.Path, StringComparer.OrdinalIgnoreCase).ThenBy(b => b.Line ?? 0).ToList();
        return new DoctorReport(unused, broken, shortNotes, noYaml, ScoreOf(unused.Count, broken.Count, shortNotes.Count, noYaml.Count), skipped);
    }

    private static long SafeLength(string file)
    {
        try { return new FileInfo(file).Length; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Files under <paramref name="folder"/>, not in the skipped folders (<c>_to_delete</c>, <c>.git</c>, folders
    /// starting with '.') and not through links to other places.</summary>
    internal static IEnumerable<string> Files(string folder, CancellationToken cancel)
    {
        var stack = new Stack<string>();
        stack.Push(folder);
        while (stack.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            string dir = stack.Pop();
            string[] files, dirs;
            try { files = Directory.GetFiles(dir); dirs = Directory.GetDirectories(dir); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (string f in files) if (!SafeFiles.IsReparsePoint(f)) yield return f;
            foreach (string d in dirs)
            {
                string name = Path.GetFileName(d);
                if (name.StartsWith('.') || NotesIndexer.MdSkippedFolders.Contains(name) || SafeFiles.IsReparsePoint(d)) continue;
                stack.Push(d);
            }
        }
    }

    private static string RefTarget(string raw)
    {
        string t = raw.Trim();
        if (t.StartsWith('<') && t.IndexOf('>') is > 0 and int close) t = t[1..close];
        else if (t.IndexOf(' ') is > 0 and int space) t = t[..space];
        if (Regex.IsMatch(t, @"^[a-zA-Z][a-zA-Z0-9+.-]*:")) return "";   // https:, mailto:, data:…
        int hash = t.IndexOf('#');
        if (hash >= 0) t = t[..hash];
        try { t = Uri.UnescapeDataString(t); } catch (UriFormatException) { }
        return t.Trim();
    }

    /// <summary>The files a link target can mean: next to the note, from the notes folder, in <c>Attachments\</c>, or
    /// (as Obsidian does) any file of that name.</summary>
    private static IEnumerable<string> Resolve(string target, NoteIndexEntry from, Dictionary<string, List<string>> byName)
    {
        string t = target.Trim().Replace('/', Path.DirectorySeparatorChar);
        if (t.Length == 0 || t.IndexOfAny(Path.GetInvalidPathChars()) >= 0) yield break;
        string name;
        try { name = Path.GetFileName(t); } catch (ArgumentException) { yield break; }
        if (name.Length == 0 || Path.GetExtension(name).Length == 0) yield break;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string baseDir in new[] { Path.GetDirectoryName(from.Path) ?? from.Root, from.Root, MdAttachments.FolderOf(from.Root) })
        {
            string full;
            try { full = Path.GetFullPath(Path.Combine(baseDir, t)); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (File.Exists(full) && seen.Add(full)) yield return full;
        }
        if (seen.Count == 0 && byName.TryGetValue(name, out var list))
            foreach (string f in list) yield return f;
    }

    private static int LineOf(string text, int index)
    {
        int line = 0;
        for (int i = 0; i < index && i < text.Length; i++) if (text[i] == '\n') line++;
        return line;
    }

    /// <summary>H9 A 加上基本屬性: <c>created: yyyy-MM-dd</c> (from the file's creation date) in a new YAML block at the top.</summary>
    public static MdTextJob AddCreatedJob(NoteIndexEntry entry)
    {
        DateTime created;
        try { created = File.GetCreationTime(entry.Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { created = DateTime.Now; }
        return AddCreatedJob(entry, DateOnly.FromDateTime(created));
    }

    public static MdTextJob AddCreatedJob(NoteIndexEntry entry, DateOnly created)
    {
        string value = created.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new MdTextJob(entry,
            text => MdText.SplitFrontmatter(text) is null ? MdFrontmatter.SetField(text, "created", value) : null,
            (before, after) =>
            {
                string eol = MdText.LineEnding(before);
                return string.Equals(after, "---" + eol + "created: " + value + eol + "---" + eol + before, StringComparison.Ordinal);
            });
    }

    /// <summary>H9 A: an attachment into <c>&lt;notes folder&gt;\_to_delete\&lt;yyyyMMdd-HHmmss&gt;\</c> (same folders below);
    /// never deleted, never replacing a file. Refused when it is open in another program or not under the folder.</summary>
    public static (string? Path, NoteMessage? Problem) MoveAttachmentToDeleted(DoctorAttachment attachment, DateTime now)
    {
        string name = Path.GetFileName(attachment.Path);
        string full = Path.GetFullPath(attachment.Path), root = Path.GetFullPath(attachment.Root).TrimEnd('\\', '/');
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return (null, NoteMessage.Of("core.doctor.not_in_root", name + "：不在筆記資料夾裡，沒有移動", name));
        if (!File.Exists(full)) return (null, NoteMessage.Of("core.write.missing", name + "：找不到檔案", name));
        if (NoteTextWriter.InUse(full)) return (null, NoteMessage.Of("core.write.in_use", name + "：檔案正在被其他程式使用（例如 test_notes 開著），請先關掉", name));
        string relative = Path.GetRelativePath(root, full);
        string stamp = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        for (int n = 1; n <= 50; n++)
        {
            string folder = Path.Combine(root, "_to_delete", n == 1 ? stamp : stamp + "-" + n.ToString(CultureInfo.InvariantCulture));
            string target = Path.Combine(folder, relative);
            if (File.Exists(target)) continue;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(full, target, overwrite: false);
                return (target, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (File.Exists(target)) continue;
                return (null, NoteMessage.Of("core.md.move_failed", name + "：沒有移成功：" + ex.Message, name, ex.Message));
            }
        }
        return (null, NoteMessage.Of("core.md.move_failed", name + "：沒有移成功", name, ""));
    }
}
