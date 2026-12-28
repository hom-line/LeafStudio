using System.Security.Cryptography;
using DuplexScanPDF.Notes.Index;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Exchange;

/// <summary>S4.6e: where the exchange features read and write. Leaf writes only its own folder; test_notes' folders
/// are only read (D224 A: a note's recordings for .tnpack; D225 A: test_notes' 文字核對 file as a starting point).</summary>
public sealed class ExchangePaths
{
    /// <summary>Leaf's 文字核對 files: &lt;dir&gt;\&lt;DocumentId N&gt;\review.json (same format as test_notes).</summary>
    public required string ReviewDirectory { get; init; }

    /// <summary>test_notes' 文字核對 file of a note (read only).</summary>
    public Func<Guid, string> LegacyReviewPath { get; init; } = NoteEnrichmentStore.DefaultPath;

    /// <summary>test_notes' recording folder of a note (read only).</summary>
    public Func<Guid, string> AudioDirectory { get; init; } = AudioTimelineSidecarStore.DefaultDirectory;

    /// <summary>S4.6d1 (D231 A): Leaf's own recording folder of a note (null: none).</summary>
    public Func<Guid, string>? LeafAudioDirectory { get; init; }

    public string ReviewPath(Guid documentId) =>
        Path.Combine(ReviewDirectory, documentId.ToString("N"), "review.json");
}

/// <summary>The formats of test_notes' 匯出格式中心 (R5-G) apart from PDF (S4.6c).</summary>
public enum NoteExportFormat { Tnote, Tnpack, Txt, Markdown, Vault }

/// <summary>A 文字核對 index and where it came from.</summary>
public sealed record ReviewState(NoteEnrichmentIndex Index, bool FromTestNotes);

/// <summary>S4.6e: Leaf's side of test_notes' import, export, portable and review features. The work itself is the
/// vendored test_notes code (D223 A), called the way test_notes' windows call it; what is Leaf's own is only where
/// the files are (<see cref="ExchangePaths"/>) and the mapping of the notes centre's index entries.</summary>
public static class NoteExchange
{
    /// <summary>The refusal when an export target already exists; the notes screen matches it to show translated text.</summary>
    public const string TargetExistsMessage = "目標已存在，不允許覆寫。";
    /// <summary>test_notes' check before every export: the saved file is the note being edited.</summary>
    public static LoadedNote LoadSaved(string notePath, Guid documentId)
    {
        var loaded = NoteArchive.Load(notePath);
        if (loaded.Document.Id != documentId)
            throw new InvalidDataException("已儲存筆記與目前編輯的 DocumentId 不一致。");
        return loaded;
    }

    /// <summary>One export of a saved note (test_notes KnowledgeExport_Click). <paramref name="target"/> is the new
    /// file, or for <see cref="NoteExportFormat.Vault"/> the parent folder of the new vault. Returns what was made.</summary>
    public static string Export(string notePath, Guid documentId, NoteExportFormat format, string target, ExchangePaths paths)
    {
        if (format == NoteExportFormat.Vault) return ExportVault(notePath, documentId, target, paths).DirectoryPath;
        var loaded = LoadSaved(notePath, documentId);
        target = Path.GetFullPath(target);
        if (File.Exists(target)) throw new IOException(TargetExistsMessage);
        // Written to a new hidden file beside the target first, then moved in without replacing (S4.6e Copilot 1-3): a
        // failure leaves no partial target, and a file made at the target meanwhile is never replaced.
        string folder = Path.GetDirectoryName(target) ?? throw new IOException("Invalid export path.");
        string temp = Path.Combine(folder, ".leaf-export-" + Guid.NewGuid().ToString("N") + Path.GetExtension(target));
        try
        {
            switch (format)
            {
                case NoteExportFormat.Tnote: CopyNote(notePath, temp); break;
                case NoteExportFormat.Tnpack: ExportPackage(notePath, temp, documentId, paths); break;
                case NoteExportFormat.Txt: PlainTextNoteExport.Save(loaded.Document, temp); break;
                case NoteExportFormat.Markdown: SingleMarkdownExport.Save(notePath, temp); break;
                default: throw new ArgumentOutOfRangeException(nameof(format));
            }
            File.Move(temp, target, overwrite: false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return target;
    }

    /// <summary>test_notes' .tnpack with the note's recordings. Only test_notes' folder has some: packed from there, as
    /// test_notes does (D224 A). Leaf's folder has some too (S4.6d1, D231 A): both folders' recordings (WAV and sidecar,
    /// Leaf's when the same recording is in both) are copied to a new folder beside Leaf's, packed, and the copy removed.</summary>
    public static PortableNotebookPreview ExportPackage(string notePath, string target, Guid documentId, ExchangePaths paths)
    {
        string legacy = paths.AudioDirectory(documentId);
        string? leaf = paths.LeafAudioDirectory?.Invoke(documentId);
        static bool HasRecordings(string? dir) => dir is not null && Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly).Any();
        if (!HasRecordings(leaf)) return PortableNotebookPackage.Export(notePath, target, legacy);
        string parent = Path.GetDirectoryName(Path.GetFullPath(leaf!)) ?? throw new IOException("Invalid audio folder.");
        string both = Path.Combine(parent, ".pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(both);
        try
        {
            foreach (string dir in new[] { legacy, leaf! })
            {
                if (!Directory.Exists(dir) || SafeFiles.IsReparsePoint(dir)) continue;
                foreach (string meta in Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly))
                {
                    string stem = Path.GetFileNameWithoutExtension(meta);
                    string wave = Path.Combine(dir, stem + ".wav");
                    if (!Guid.TryParseExact(stem, "N", out _) || !File.Exists(wave)) continue;
                    File.Copy(meta, Path.Combine(both, stem + ".json"), overwrite: true);
                    File.Copy(wave, Path.Combine(both, stem + ".wav"), overwrite: true);
                }
            }
            return PortableNotebookPackage.Export(notePath, target, both);
        }
        finally
        {
            try { Directory.Delete(both, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>"Markdown Vault + JSON Canvas": a new folder test_notes_Vault_&lt;DocumentId N&gt; in <paramref name="parent"/>,
    /// with the 文字核對 file <see cref="ReviewPathForRead"/> names.</summary>
    public static MarkdownVaultExportResult ExportVault(string notePath, Guid documentId, string parent, ExchangePaths paths)
    {
        var loaded = LoadSaved(notePath, documentId);
        string folder = Path.Combine(parent, "test_notes_Vault_" + loaded.Document.Id.ToString("N"));
        return MarkdownKnowledgeExport.ExportVault(notePath, folder, includeCanvas: true,
            enrichmentPath: ReviewPathForRead(loaded.Document.Id, paths));
    }

    /// <summary>test_notes' "原生 test_notes (.tnote) — 複製單一筆記": a new file, byte for byte, checked by SHA-256.</summary>
    public static void CopyNote(string source, string target)
    {
        string sourceHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
        using (var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var dest = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { src.CopyTo(dest); dest.Flush(true); }
        if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target))) != sourceHash)
            throw new InvalidDataException("匯出檔案 SHA-256 不符。");
    }

    /// <summary>The notes centre's 批量匯出 (test_notes NotesBatchExport) for Leaf's index entries.</summary>
    public static string BatchExport(IEnumerable<NoteIndexEntry> notes, string parentFolder, string format) =>
        NotesBatchExport.ExportToNewFolder(notes.Select(ToCenterEntry), parentFolder, format);

    public static NotesCenterEntry ToCenterEntry(NoteIndexEntry e) =>
        new(e.Path, e.Kind, e.Title, e.DocumentId, e.Pages, e.Size, e.Sha256, e.Status, e.Root);

    /// <summary>The 文字核對 file to read: Leaf's when it exists, else test_notes' (read only), else Leaf's (empty).</summary>
    public static string ReviewPathForRead(Guid documentId, ExchangePaths paths)
    {
        string own = paths.ReviewPath(documentId);
        if (File.Exists(own)) return own;
        string legacy = paths.LegacyReviewPath(documentId);
        return File.Exists(legacy) ? legacy : own;
    }

    /// <summary>D225 A: Leaf's own 文字核對 index; with none yet, test_notes' as the starting point. A starting point
    /// gets an empty revision, so the first save makes Leaf's file (test_notes' file is never written).</summary>
    public static ReviewState LoadReview(NoteDocument note, ExchangePaths paths)
    {
        string own = paths.ReviewPath(note.Id);
        if (File.Exists(own)) return new(NoteEnrichmentStore.Load(own, note), false);
        string legacy = paths.LegacyReviewPath(note.Id);
        if (!File.Exists(legacy)) return new(NoteEnrichmentStore.Load(own, note), false);
        var start = NoteEnrichmentStore.Load(legacy, note);
        start.Revision = Guid.Empty;
        return new(start, true);
    }

    public static NoteEnrichmentIndex SaveReview(NoteDocument note, NoteEnrichmentIndex index, ExchangePaths paths) =>
        NoteEnrichmentStore.Save(paths.ReviewPath(note.Id), note, index);

    /// <summary>The sources 文字核對 offers (test_notes ReviewedText_Click): each PDF page, then each picture.</summary>
    public static IReadOnlyList<ReviewSource> ReviewSources(NoteDocument note)
    {
        var list = new List<ReviewSource>();
        for (int i = 0; i < note.Pages.Count; i++)
        {
            var page = note.Pages[i];
            if (page.PdfBackground is { } pdf) list.Add(new(page.Id, pdf.AssetId, "pdf", i, pdf.PageIndex));
            foreach (var img in page.Layers.SelectMany(l => l.Elements).OfType<ImageElement>())
                list.Add(new(page.Id, img.AssetId, "image", i, 0));
        }
        return list;
    }
}

/// <summary>One 文字核對 source: a PDF page background or a picture on a page.</summary>
public sealed record ReviewSource(Guid PageId, string AssetId, string SourceType, int PageNumber, int PdfIndex);
