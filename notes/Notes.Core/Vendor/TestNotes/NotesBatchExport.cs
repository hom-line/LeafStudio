using System.Security.Cryptography;
using System.Text.Json;

namespace TestNotes.DocumentCore;

public static class NotesBatchExport
{
    /// <summary>Non-overwriting, non-destructive batch export. Does not claim lossless Markdown.</summary>
    public static string ExportToNewFolder(IEnumerable<NotesCenterEntry> selection, string parentFolder,
        string format)
    {
        if (format is not ("tnote" or "md" or "txt"))
            throw new NotSupportedException("Only tnote / md / txt batch export is enabled in Batch 1.");
        if (!Directory.Exists(parentFolder)) throw new DirectoryNotFoundException(parentFolder);
        var chosen = selection.ToList();
        if (chosen.Count is < 1 or > 500) throw new InvalidDataException("Select 1 to 500 notes.");
        if (chosen.Any(e => e.Kind != ".tnote" || e.Status != "VERIFIED" || e.DocumentId == Guid.Empty))
            throw new InvalidDataException("Batch conversion requires verified .tnote notes.");
        if (chosen.Select(e => e.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != chosen.Count)
            throw new InvalidDataException("Duplicate paths in batch selection.");
        string destination = System.IO.Path.Combine(parentFolder, "test_notes_batch_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(destination);
        var report = new List<object>();
        try
        {
            for (int i = 0; i < chosen.Count; i++)
            {
                var entry = chosen[i];
                var loaded = NoteArchive.Load(entry.Path);
                if (loaded.Document.Id != entry.DocumentId ||
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(entry.Path))) != entry.Sha256)
                    throw new InvalidDataException("Source note changed since scan: " + entry.Path);
                string target = System.IO.Path.Combine(destination, $"{i + 1:000}_{loaded.Document.Id:N}.{format}");
                switch (format)
                {
                    case "tnote":
                        using (var source = new FileStream(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                        using (var dest = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        { source.CopyTo(dest); dest.Flush(true); }
                        break;
                    case "md": SingleMarkdownExport.Save(entry.Path, target); break;
                    case "txt": PlainTextNoteExport.Save(loaded.Document, target); break;
                }
                report.Add(new { source = entry.Path, documentId = loaded.Document.Id, output = target,
                    sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target))) });
            }
            string manifest = System.IO.Path.Combine(destination, "batch_manifest.json");
            using (var stream = new FileStream(manifest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, new { format, createdUtc = DateTime.UtcNow,
                    noteCount = chosen.Count, files = report,
                    note = "Only .tnote is original editable representation; .md/.txt lose non-text objects." },
                    new JsonSerializerOptions { WriteIndented = true });
            return destination;
        }
        catch
        {
            // Preserve incomplete output as evidence; never silently erase or overwrite a source.
            try { File.WriteAllText(System.IO.Path.Combine(destination, "INCOMPLETE.txt"),
                "Batch export interrupted; do not treat this folder as a complete export."); } catch (IOException) { }
            throw;
        }
    }
}
