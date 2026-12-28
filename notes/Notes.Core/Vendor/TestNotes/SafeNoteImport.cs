using System.Security.Cryptography;
using System.Text;

namespace TestNotes.DocumentCore;

/// <summary>R5-H: preview and isolated import; never replaces the live document.
/// Markdown is imported as TEXT, not as fully rendered Obsidian content.</summary>
public sealed record SafeImportPreview(string Kind, string Source, string SourceSha256,
    int PageCount, string Title, string Limitation);

public static class SafeNoteImport
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private const long MaxTotalTextBytes = 4L * 1024 * 1024;
    private const int MaxFiles = 100;

    private static void EnsureOrdinary(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Reparse-point import source rejected.");
    }
    private static string[] MarkdownFiles(string folder)
    {
        string root = Path.GetFullPath(folder);
        EnsureOrdinary(root);
        var discovered = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            foreach (string item in Directory.EnumerateFileSystemEntries(pending.Pop()))
            {
                EnsureOrdinary(item); // reject symlinks BEFORE traversing them
                discovered.Add(item);
                if (discovered.Count > 512) throw new InvalidDataException("Vault has too many entries.");
                if (Directory.Exists(item)) pending.Push(item);
            }
        }
        var all = discovered.ToArray();
        var markdown = all.Where(File.Exists).Where(f =>
            string.Equals(Path.GetExtension(f), ".md", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => Path.GetRelativePath(root, x).Replace('\\','/'), StringComparer.Ordinal).ToArray();
        if (markdown.Length is < 1 or > MaxFiles) throw new InvalidDataException("Vault requires 1–100 Markdown files.");
        long size = 0;
        foreach (var item in markdown)
        {
            size = checked(size + new FileInfo(item).Length);
            if (size > MaxTotalTextBytes) throw new InvalidDataException("Vault text is too large.");
        }
        return markdown;
    }
    private static string ReadTextFile(string file)
    {
        EnsureOrdinary(file);
        var bytes = File.ReadAllBytes(file);
        if (bytes.Length > MaxTotalTextBytes) throw new InvalidDataException("Input text is too large.");
        string text = StrictUtf8.GetString(bytes);
        if (text.Length > 1_000_000 || text.IndexOf('\0') >= 0)
            throw new InvalidDataException("Invalid text content.");
        return text.TrimStart('\uFEFF');
    }
    private static string Fingerprint(string path, string kind, IReadOnlyList<string>? md = null)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (kind == "vault")
        {
            var root = Path.GetFullPath(path);
            foreach (var entry in md ?? throw new InvalidOperationException())
            {
                digest.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(root,entry).Replace('\\','/') + "\n"));
                digest.AppendData(SHA256.HashData(File.ReadAllBytes(entry)));
            }
        }
        else
        {
            using var stream = File.OpenRead(path);
            byte[] buffer = new byte[65536]; int n;
            while ((n = stream.Read(buffer)) > 0) digest.AppendData(buffer.AsSpan(0,n));
        }
        return Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
    }
    public static SafeImportPreview Preview(string source)
    {
        string path = Path.GetFullPath(source);
        if (Directory.Exists(path))
        {
            var md = MarkdownFiles(path);
            foreach (var f in md) _ = ReadTextFile(f);
            return new("vault",path,Fingerprint(path,"vault",md),md.Length,
                Path.GetFileName(path), "Only plain Markdown text is imported; Canvas, images, WikiLink relationships and audio are not reconstructed.");
        }
        if (!File.Exists(path)) throw new FileNotFoundException("Import source not found.", path);
        EnsureOrdinary(path);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".tnote")
        {
            var doc = NoteArchive.Load(path).Document;
            return new("tnote",path,Fingerprint(path,"tnote"),doc.Pages.Count,doc.Title,
                "The original document identity is preserved in an isolated copy; never auto-merge with a live notebook.");
        }
        if (ext == ".tnpack")
        {
            var pack = PortableNotebookPackage.Inspect(path);
            return new("tnpack",path,Fingerprint(path,"tnpack"),pack.PageCount,pack.Title,
                "Restores a new isolated directory including verified audio, not automatic registration in the live audio inventory.");
        }
        if (ext is ".txt" or ".md")
        {
            _ = ReadTextFile(path);
            return new(ext[1..],path,Fingerprint(path,"text"),1,Path.GetFileNameWithoutExtension(path),
                "Text-only import. Markdown formatting, images, WikiLinks and Canvas will not become editable objects.");
        }
        throw new NotSupportedException("This version previews .tnote, .tnpack, UTF-8 .txt/.md or an existing Markdown Vault folder. PDF/images use the existing import tools.");
    }
    private static NotePage MakePage(string title, string text)
    {
        return new NotePage {
            Name = title.Length > 80 ? title[..80] : title,
            Layers = new List<NoteLayer> { new() { Elements = new List<NoteElement> {
                new TextElement { X=35, Y=45, Width=720, Height=990, Text=text }
            } } }
        };
    }
    public static string CommitToNewLocation(SafeImportPreview preview, string outputParent)
    {
        var fresh = Preview(preview.Source);
        if (fresh.Kind != preview.Kind || !string.Equals(fresh.SourceSha256, preview.SourceSha256, StringComparison.Ordinal))
            throw new IOException("Import source changed after preview; inspect again.");
        string parent = Path.GetFullPath(outputParent);
        Directory.CreateDirectory(parent);
        EnsureOrdinary(parent);
        string token = preview.SourceSha256[..16];
        if (preview.Kind == "tnpack")
            return PortableNotebookPackage.RestoreToNewDirectory(preview.Source,parent);
        string target = Path.Combine(parent,"import_"+ token + ".tnote");
        if (File.Exists(target) || Directory.Exists(target))
            throw new IOException("This import output already exists; never overwrite.");
        if (preview.Kind == "tnote")
        {
            string stagingCopy=Path.Combine(parent,".import_"+Guid.NewGuid().ToString("N")+".tnote");
            try
            {
                using (var from = new FileStream(preview.Source,FileMode.Open,FileAccess.Read,FileShare.Read))
                using (var to = new FileStream(stagingCopy,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                { from.CopyTo(to); to.Flush(true); }
                if (Fingerprint(stagingCopy,"tnote") != preview.SourceSha256 ||
                    Preview(preview.Source).SourceSha256 != preview.SourceSha256)
                    throw new InvalidDataException("Source/copy SHA-256 mismatch during import.");
                File.Move(stagingCopy,target); // only publish a verified non-overwritten copy
                return target;
            }
            finally { if(File.Exists(stagingCopy)) File.Delete(stagingCopy); }
        }
        var doc = new NoteDocument { Title = preview.Title.Length > 1000 ? preview.Title[..1000] : preview.Title };
        if (preview.Kind == "vault")
        {
            string root = preview.Source;
            foreach (var file in MarkdownFiles(root))
            {
                string name = Path.GetRelativePath(root,file).Replace('\\','/');
                doc.Pages.Add(MakePage(name,ReadTextFile(file)));
            }
        }
        else doc.Pages.Add(MakePage(preview.Title,ReadTextFile(preview.Source)));
        if (doc.Pages.Count == 0) throw new InvalidDataException("No importable pages.");
        // Recheck the source before writing; the .tnote is always a NEW destination.
        if (Preview(preview.Source).SourceSha256 != preview.SourceSha256)
            throw new IOException("Source changed during conversion.");
        string staging = Path.Combine(parent, ".import_"+Guid.NewGuid().ToString("N")+".tnote");
        try
        {
            NoteArchive.Save(doc,staging);
            if (NoteArchive.Load(staging).Document.Pages.Count != doc.Pages.Count)
                throw new InvalidDataException("Imported page verification failed.");
            if (Preview(preview.Source).SourceSha256 != preview.SourceSha256)
                throw new IOException("Import source changed during conversion.");
            File.Move(staging,target); // atomic no-overwrite commit; never use NoteArchive.Replace on final target
            return target;
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }
}
