using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace TestNotes.DocumentCore;

// R5-E1: original test_notes package, NOT a format from Samsung/Goodnotes/OneNote.
public sealed class PortableRecordingFile
{
    public Guid RecordingId { get; set; }
    public string WaveSha256 { get; set; } = "";
    public string SidecarSha256 { get; set; } = "";
    public long WaveBytes { get; set; }
    public long SidecarBytes { get; set; }
}
public sealed class PortableNotebookManifest
{
    public int Version { get; set; } = 1;
    public string Format { get; set; } = "test_notes.portable.v1";
    public Guid DocumentId { get; set; }
    public string NoteSha256 { get; set; } = "";
    public long NoteBytes { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<PortableRecordingFile> Recordings { get; set; } = new();
}
public sealed class PortableNotebookPreview
{
    public required PortableNotebookManifest Manifest { get; init; }
    public required string Title { get; init; }
    public required int PageCount { get; init; }
    public required string PackageSha256 { get; init; }
}

/// <summary>
/// Versioned, non-overwriting snapshot of .tnote plus verified WAV/JSON sessions.
/// Read-only inspection validates a bounded allowlisted ZIP and nested .tnote.
/// Import is to an isolated new folder, NOT automatic activation in %LOCALAPPDATA%.
/// </summary>
public static class PortableNotebookPackage
{
    private const long MaxPackageBytes = 512L * 1024 * 1024;
    private const long MaxNoteBytes = 72L * 1024 * 1024;
    private const long MaxWaveBytes = 192L * 1024 * 1024;
    private const long MaxSidecarBytes = 4L * 1024 * 1024;
    private const int MaxRecordings = 8;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string HashFile(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
    }
    private static string HashBoundedEntry(ZipArchiveEntry entry, long limit)
    {
        using var content = entry.Open();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long total = 0;
        int read;
        while ((read = content.Read(buffer, 0, buffer.Length)) > 0)
        {
            total = checked(total + read);
            if (total > limit) throw new InvalidDataException("Unbounded decompression rejected.");
            digest.AppendData(buffer, 0, read);
        }
        if (total != entry.Length) throw new InvalidDataException("ZIP entry length mismatch.");
        return Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
    }
    private static bool HashValid(string? h) => h?.Length == 64 && h.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static string WaveKey(Guid id) => "audio/" + id.ToString("N") + "/recording.wav";
    private static string SidecarKey(Guid id) => "audio/" + id.ToString("N") + "/recording.json";

    private static void EnsureSize(string file, long limit)
    {
        var info = new FileInfo(file);
        if (!info.Exists || info.Length > limit) throw new InvalidDataException("File missing or over portability size limit.");
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Reparse-point source is not allowed.");
    }
    private static void AddFile(ZipArchive zip, string key, string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var dest = zip.CreateEntry(key, CompressionLevel.Fastest).Open();
        input.CopyTo(dest);
    }
    public static PortableNotebookPreview Export(string noteFile, string destination, string? sessionDirectory = null)
    {
        if (Path.GetExtension(destination).ToLowerInvariant() != ".tnpack")
            throw new ArgumentException("Output extension must be .tnpack.");
        EnsureSize(noteFile, MaxNoteBytes);
        var doc = NoteArchive.Load(noteFile).Document;
        var records = RecordingSessionInventory.Scan(doc, sessionDirectory);
        if (records.Count > MaxRecordings || records.Any(r => !r.IsPlayable))
            throw new InvalidDataException("Invalid, duplicate or excessive recording sessions. Export denied.");
        var manifest = new PortableNotebookManifest { DocumentId = doc.Id,
            NoteSha256 = HashFile(noteFile), NoteBytes = new FileInfo(noteFile).Length };
        long length = manifest.NoteBytes;
        foreach (var entry in records.OrderBy(r => r.RecordingId))
        {
            // Re-evaluate the D4-A identity and the WAV hash on every export.
            _ = RecordingSessionInventory.VerifySelected(entry, doc);
            EnsureSize(entry.AudioPath, MaxWaveBytes);
            EnsureSize(entry.MetadataPath, MaxSidecarBytes);
            var item = new PortableRecordingFile { RecordingId = entry.RecordingId,
                WaveSha256 = HashFile(entry.AudioPath), SidecarSha256 = HashFile(entry.MetadataPath),
                WaveBytes = new FileInfo(entry.AudioPath).Length,
                SidecarBytes = new FileInfo(entry.MetadataPath).Length };
            manifest.Recordings.Add(item);
            length = checked(length + item.WaveBytes + item.SidecarBytes);
        }
        if (length > MaxPackageBytes) throw new InvalidDataException("Snapshot exceeds 512 MiB limit.");
        var absolute = Path.GetFullPath(destination);
        if (File.Exists(absolute)) throw new IOException("Destination exists: no overwrite permitted.");
        string parent = Path.GetDirectoryName(absolute) ?? throw new InvalidDataException("Missing destination directory.");
        Directory.CreateDirectory(parent);
        string temp = Path.Combine(parent, "." + Guid.NewGuid().ToString("N") + ".preparing");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var metadata = JsonSerializer.SerializeToUtf8Bytes(manifest, Json);
                    using (var stream = zip.CreateEntry("manifest.json").Open()) stream.Write(metadata);
                    AddFile(zip, "note/document.tnote", noteFile);
                    foreach (var item in manifest.Recordings)
                    {
                        var source = records.Single(r => r.RecordingId == item.RecordingId);
                        AddFile(zip, WaveKey(item.RecordingId), source.AudioPath);
                        AddFile(zip, SidecarKey(item.RecordingId), source.MetadataPath);
                    }
                }
                file.Flush(flushToDisk: true);
            }
            // Recheck live inputs to detect concurrent modifications while exporting.
            if (HashFile(noteFile) != manifest.NoteSha256) throw new InvalidDataException("Document changed during export.");
            foreach (var item in manifest.Recordings)
            {
                var source = records.Single(r => r.RecordingId == item.RecordingId);
                if (HashFile(source.AudioPath) != item.WaveSha256 ||
                    HashFile(source.MetadataPath) != item.SidecarSha256)
                    throw new InvalidDataException("Recording changed during export.");
            }
            _ = Inspect(temp); // validates actual bytes before publishing
            File.Move(temp, absolute); // fail if destination now exists
            return Inspect(absolute);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static Dictionary<string, ZipArchiveEntry> ReadEntries(ZipArchive zip)
    {
        if (zip.Entries.Count < 2 || zip.Entries.Count > 2 + 2 * MaxRecordings)
            throw new InvalidDataException("Invalid snapshot entry count.");
        var map = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        long sum = 0;
        foreach (var entry in zip.Entries)
        {
            if (!map.TryAdd(entry.FullName, entry)) throw new InvalidDataException("Duplicate snapshot entry.");
            if (entry.FullName.Contains('\\') || entry.FullName.Contains("..", StringComparison.Ordinal) ||
                entry.FullName.StartsWith('/') || entry.FullName.EndsWith('/'))
                throw new InvalidDataException("Untrusted ZIP path or directory.");
            var mode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (mode == 0xA000) throw new InvalidDataException("Symbolic link ZIP entry rejected.");
            long limit = entry.FullName switch {
                "manifest.json" => 16 * 1024,
                "note/document.tnote" => MaxNoteBytes,
                _ when entry.FullName.EndsWith("/recording.wav", StringComparison.Ordinal) => MaxWaveBytes,
                _ when entry.FullName.EndsWith("/recording.json", StringComparison.Ordinal) => MaxSidecarBytes,
                _ => 0
            };
            if (limit == 0 || entry.Length < 0 || entry.Length > limit)
                throw new InvalidDataException("Unknown or oversize archive entry.");
            sum = checked(sum + entry.Length);
            if (sum > MaxPackageBytes) throw new InvalidDataException("Archive expands over configured limit.");
        }
        return map;
    }
    private static byte[] ReadBounded(ZipArchiveEntry entry, long limit)
    {
        using var stream = entry.Open();
        using var output = new MemoryStream();
        byte[] buffer = new byte[65536]; int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + n > limit) throw new InvalidDataException("Entry expansion exceeds limit.");
            output.Write(buffer, 0, n);
        }
        if (output.Length != entry.Length) throw new InvalidDataException("Entry truncated.");
        return output.ToArray();
    }
    private static PortableNotebookManifest ValidateManifest(ZipArchive zip,
        Dictionary<string, ZipArchiveEntry> map)
    {
        if (!map.TryGetValue("manifest.json", out var manifestEntry))
            throw new InvalidDataException("Missing manifest.");
        PortableNotebookManifest manifest;
        try { manifest = JsonSerializer.Deserialize<PortableNotebookManifest>(ReadBounded(manifestEntry, 16 * 1024))
            ?? throw new InvalidDataException("Null manifest."); }
        catch (JsonException ex) { throw new InvalidDataException("Bad manifest JSON.", ex); }
        if (manifest.Version != 1 || manifest.Format != "test_notes.portable.v1" ||
            manifest.DocumentId == Guid.Empty || !HashValid(manifest.NoteSha256) ||
            manifest.NoteBytes <= 0 || manifest.NoteBytes > MaxNoteBytes ||
            manifest.Recordings is null || manifest.Recordings.Count > MaxRecordings)
            throw new InvalidDataException("Unsupported portable manifest.");
        var expected = new HashSet<string>(StringComparer.Ordinal) { "manifest.json", "note/document.tnote" };
        var ids = new HashSet<Guid>();
        foreach (var item in manifest.Recordings)
        {
            if (item is null || item.RecordingId == Guid.Empty || !ids.Add(item.RecordingId) ||
                !HashValid(item.WaveSha256) || !HashValid(item.SidecarSha256) ||
                item.WaveBytes <= 0 || item.WaveBytes > MaxWaveBytes ||
                item.SidecarBytes <= 0 || item.SidecarBytes > MaxSidecarBytes)
                throw new InvalidDataException("Invalid recording manifest entry.");
            expected.Add(WaveKey(item.RecordingId)); expected.Add(SidecarKey(item.RecordingId));
        }
        if (!expected.SetEquals(map.Keys)) throw new InvalidDataException("Missing or extra ZIP entries.");
        if (map["note/document.tnote"].Length != manifest.NoteBytes)
            throw new InvalidDataException("Note length mismatch.");
        return manifest;
    }
    private static void CheckHash(ZipArchiveEntry entry, string hash, long size)
    {
        if (entry.Length != size) throw new InvalidDataException("Length mismatch.");
        if (HashBoundedEntry(entry, size) != hash) throw new InvalidDataException("SHA-256 mismatch.");
    }
    public static PortableNotebookPreview Inspect(string package)
    {
        EnsureSize(package, MaxPackageBytes + 8L * 1024 * 1024);
        using var file = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        var map = ReadEntries(zip);
        var m = ValidateManifest(zip, map);
        CheckHash(map["note/document.tnote"], m.NoteSha256, m.NoteBytes);
        foreach (var r in m.Recordings)
        {
            CheckHash(map[WaveKey(r.RecordingId)], r.WaveSha256, r.WaveBytes);
            CheckHash(map[SidecarKey(r.RecordingId)], r.SidecarSha256, r.SidecarBytes);
            AudioTimelineRecording? sidecar;
            try { sidecar = JsonSerializer.Deserialize<AudioTimelineRecording>(
                ReadBounded(map[SidecarKey(r.RecordingId)], MaxSidecarBytes)); }
            catch (JsonException ex) { throw new InvalidDataException("Audio metadata invalid.", ex); }
            if (sidecar is null || sidecar.DocumentId != m.DocumentId ||
                sidecar.RecordingId != r.RecordingId || sidecar.AudioSha256 != r.WaveSha256)
                throw new InvalidDataException("Audio identity or SHA mismatch.");
        }
        // Use the existing .tnote validator without leaving a staged note behind.
        string temporary = Path.Combine(Path.GetTempPath(), "test_notes_portable_" + Guid.NewGuid().ToString("N") + ".tnote");
        try
        {
            using (var dest = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var entryStream = map["note/document.tnote"].Open()) entryStream.CopyTo(dest);
            var loaded = NoteArchive.Load(temporary);
            if (loaded.Document.Id != m.DocumentId) throw new InvalidDataException("Nested note DocumentId mismatch.");
            return new PortableNotebookPreview { Manifest = m, Title = loaded.Document.Title,
                PageCount = loaded.Document.Pages.Count, PackageSha256 = HashFile(package) };
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static void Extract(ZipArchiveEntry entry, string destination)
    {
        string folder = Path.GetDirectoryName(destination) ?? throw new InvalidDataException("Missing target parent.");
        Directory.CreateDirectory(folder);
        using var source = entry.Open();
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        source.CopyTo(output);
        output.Flush(flushToDisk: true);
    }
    /// <summary>Restore to a NEW isolated directory; never overwrites the user's note or live audio directory.</summary>
    public static string RestoreToNewDirectory(string package, string parentFolder)
    {
        var preview = Inspect(package);
        var absolute = Path.GetFullPath(parentFolder);
        Directory.CreateDirectory(absolute);
        if ((File.GetAttributes(absolute) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Target folder cannot be a symlink.");
        string basename = "test_notes_" + preview.Manifest.DocumentId.ToString("N") + "_" + preview.PackageSha256[..12];
        string target = Path.Combine(absolute, basename);
        if (Directory.Exists(target) || File.Exists(target)) throw new IOException("Restored version already exists.");
        string staging = Path.Combine(absolute, ".preparing_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            using (var file = File.OpenRead(package))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
            {
                var map = ReadEntries(zip);
                _ = ValidateManifest(zip, map);
                Extract(map["note/document.tnote"], Path.Combine(staging, "document.tnote"));
                foreach (var r in preview.Manifest.Recordings)
                {
                    string audioFolder = Path.Combine(staging, "audio");
                    string id = r.RecordingId.ToString("N");
                    Extract(map[WaveKey(r.RecordingId)], Path.Combine(audioFolder, id + ".wav"));
                    Extract(map[SidecarKey(r.RecordingId)], Path.Combine(audioFolder, id + ".json"));
                }
            }
            if (HashFile(Path.Combine(staging, "document.tnote")) != preview.Manifest.NoteSha256 ||
                NoteArchive.Load(Path.Combine(staging, "document.tnote")).Document.Id != preview.Manifest.DocumentId)
                throw new InvalidDataException("Restored note verification failed.");
            foreach (var r in preview.Manifest.Recordings)
            {
                string prefix = Path.Combine(staging, "audio", r.RecordingId.ToString("N"));
                if (HashFile(prefix + ".wav") != r.WaveSha256 || HashFile(prefix + ".json") != r.SidecarSha256)
                    throw new InvalidDataException("Restored audio SHA mismatch.");
                var session = AudioTimelineSidecarStore.Load(prefix + ".json");
                if (session.DocumentId != preview.Manifest.DocumentId || session.RecordingId != r.RecordingId)
                    throw new InvalidDataException("Restored audio identity mismatch.");
            }
            Directory.Move(staging, target);
            return target;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }
    /// <summary>Immutable content-addressed snapshot for backup or manual offline folder exchange.</summary>
    public static string PublishImmutableSnapshot(string package, string storeRoot)
    {
        var info = Inspect(package);
        string directory = Path.Combine(Path.GetFullPath(storeRoot), info.Manifest.DocumentId.ToString("N"));
        Directory.CreateDirectory(directory);
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Cannot write through a symlink directory.");
        string destination = Path.Combine(directory, info.PackageSha256 + ".tnpack");
        if (File.Exists(destination))
        {
            if (HashFile(destination) != info.PackageSha256) throw new InvalidDataException("Existing snapshot is corrupt.");
            return destination; // idempotent; never rewrite
        }
        string temporary = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".preparing");
        try
        {
            using (var source = File.OpenRead(package))
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            if (HashFile(temporary) != info.PackageSha256) throw new InvalidDataException("Snapshot changed during transfer.");
            _ = Inspect(temporary);
            File.Move(temporary, destination);
            return destination;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    /// <summary>Return all verified snapshot versions for one document; versions are never silently merged.</summary>
    public static IReadOnlyList<PortableNotebookPreview> ListVerifiedSnapshots(string storeRoot, Guid documentId)
    {
        if (documentId == Guid.Empty) throw new ArgumentException("DocumentId required.");
        var folder = Path.Combine(Path.GetFullPath(storeRoot), documentId.ToString("N"));
        if (!Directory.Exists(folder)) return Array.Empty<PortableNotebookPreview>();
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Symlink snapshot directory rejected.");
        var entries = new List<PortableNotebookPreview>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.tnpack", SearchOption.TopDirectoryOnly))
        {
            var candidate = Inspect(path); // invalid snapshot fails closed, not silently skipped
            if (candidate.Manifest.DocumentId != documentId ||
                !string.Equals(Path.GetFileNameWithoutExtension(path), candidate.PackageSha256, StringComparison.Ordinal))
                throw new InvalidDataException("Snapshot path/identity mismatch.");
            entries.Add(candidate);
        }
        return entries.OrderByDescending(x => x.Manifest.CreatedUtc).ThenBy(x => x.PackageSha256).ToArray();
    }
}
