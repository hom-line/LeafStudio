using System.Text.Json;
using System.Text.Json.Serialization;
using DuplexScanPDF.Notes.Links;
using DuplexScanPDF.Notes.Markdown;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Index;

/// <summary>A link found in a note, with the line around it (for the backlink panel), and the optional
/// NC-D3 short ID that picks one of several notes with the same title.</summary>
public sealed record NoteLink(string Target, string? Alias, string Context, string? IdPrefix = null);

/// <summary>One file in the notes centre. Everything here can be rebuilt from the files (it is a cache).</summary>
public sealed record NoteIndexEntry
{
    public required string Path { get; init; }
    public required string Kind { get; init; }          // .tnote .tncanvas .canvas .md .txt .tnpack
    public required string Root { get; init; }
    public long Size { get; init; }
    public long MtimeUtcTicks { get; init; }
    public string Sha256 { get; init; } = "";
    public Guid DocumentId { get; init; }
    public string Title { get; init; } = "";
    public DateTimeOffset? ModifiedUtc { get; init; }
    public int Pages { get; init; }
    public bool HasRecording { get; init; }
    public bool HasPdf { get; init; }
    public string PreviewText { get; init; } = "";
    /// <summary>S4.10 R6: a board's card and link counts (the numbers in <see cref="PreviewText"/>), so the English
    /// interface can say them in English; null for notes and for index files written before R6.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? BoardCards { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? BoardLinks { get; init; }
    public IReadOnlyList<NoteLink> Links { get; init; } = [];
    /// <summary>LN1: tags (frontmatter and inline <c>#標籤</c>) and aliases of a Markdown note; empty for other kinds.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> Aliases { get; init; } = [];
    public string Status { get; init; } = "";           // VERIFIED | MD_OK | EXTERNAL_PREVIEW_ONLY | INVALID: <type>

    [JsonIgnore] public bool IsVerifiedNote => Kind == ".tnote" && Status == NotesIndexer.Verified;
    /// <summary>LN1: a strict UTF-8 .md of at most 5 MB outside the skipped folders: a note with links and tags.</summary>
    [JsonIgnore] public bool IsMarkdownNote => Kind == ".md" && Status == NotesIndexer.MdOk;
    /// <summary>LN1: notes that take part in links, backlinks, the graph and suggestions (.tnote and .md).</summary>
    [JsonIgnore] public bool IsLinkedNote => IsVerifiedNote || IsMarkdownNote;

    /// <summary>LN1 M3 A: the path form of a Markdown note for <c>[[資料夾/筆記]]</c>: relative to its root, '/' separators,
    /// without .md. Empty for other kinds.</summary>
    [JsonIgnore] public string RelativeKey => !IsMarkdownNote ? "" :
        System.IO.Path.ChangeExtension(System.IO.Path.GetRelativePath(Root, Path), null).Replace('\\', '/');
}

public sealed class NotesIndexFile
{
    public string Format { get; set; } = NotesIndexStore.FormatName;
    public List<NoteIndexEntry> Entries { get; set; } = [];
}

/// <summary>Result of a refresh: the new entries plus how many files were (re)read.</summary>
public sealed record NotesIndexRefresh(IReadOnlyList<NoteIndexEntry> Entries, int Reloaded, int Reused, int Removed);

/// <summary>Is there a recording for a note? Recordings live outside .tnote (test_notes audio sidecars).</summary>
public interface IRecordingProbe { bool HasRecording(Guid documentId); }

/// <summary>Cheap presence check of test_notes' per-document audio folder: at least one GUID-named
/// .json with its .wav. Full verification (WAV format, SHA-256) stays with playback.</summary>
public sealed class TestNotesRecordingProbe : IRecordingProbe
{
    private readonly Func<Guid, string> _directory;
    public TestNotesRecordingProbe(Func<Guid, string>? directory = null) =>
        _directory = directory ?? AudioTimelineSidecarStore.DefaultDirectory;

    public bool HasRecording(Guid documentId)
    {
        if (documentId == Guid.Empty) return false;
        try
        {
            string dir = _directory(documentId);
            if (!Directory.Exists(dir) || SafeFiles.IsReparsePoint(dir)) return false;
            foreach (string meta in Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly).Take(1000))
            {
                string stem = System.IO.Path.GetFileNameWithoutExtension(meta);
                if (Guid.TryParseExact(stem, "N", out _) && File.Exists(System.IO.Path.Combine(dir, stem + ".wav")))
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return false;
    }
}

/// <summary>Incremental scan of the notes-centre roots (same roots file and limits as test_notes'
/// NotesCenterIndex). A file is re-read only when its size or last-write time changed; otherwise the
/// cached entry is reused (only the recording flag is re-checked). Opening a note must still re-verify
/// its SHA-256 against <see cref="NoteIndexEntry.Sha256"/>.</summary>
public static class NotesIndexer
{
    public const string Verified = "VERIFIED";
    public const string ExternalPreviewOnly = "EXTERNAL_PREVIEW_ONLY";
    /// <summary>LN1: a Markdown note that was read (links, tags, preview).</summary>
    public const string MdOk = "MD_OK";
    /// <summary>LN1 M2 A: .md files under these folders (or any folder starting with '.') stay preview only.</summary>
    public static readonly IReadOnlySet<string> MdSkippedFolders =
        new HashSet<string>([".leafnote", ".obsidian", ".git", ".trash", "_to_delete", "node_modules"], StringComparer.OrdinalIgnoreCase);
    public const int MaxRoots = 16;
    public const int MaxFiles = 10000;
    public const long MaxFileBytes = 80L * 1024 * 1024;
    public const int MaxPreviewChars = 160;
    public const int MaxLinksPerNote = 1000;
    public static readonly IReadOnlySet<string> Kinds =
        new HashSet<string>([".tnote", ".tncanvas", ".canvas", ".md", ".txt", ".tnpack"], StringComparer.Ordinal);

    public static NotesIndexRefresh Refresh(IEnumerable<string> roots, IReadOnlyList<NoteIndexEntry>? previous,
        IRecordingProbe? recordings = null, CancellationToken cancel = default)
    {
        var rootList = roots.ToList();
        if (rootList.Count > MaxRoots) throw new InvalidDataException("Too many notes-centre roots.");
        var old = new Dictionary<string, NoteIndexEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in previous ?? []) old.TryAdd(e.Path, e);
        var result = new List<NoteIndexEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int reloaded = 0, reused = 0;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
        };
        foreach (string rootRaw in rootList)
        {
            if (string.IsNullOrWhiteSpace(rootRaw) || !System.IO.Path.IsPathFullyQualified(rootRaw)) continue;
            string root = System.IO.Path.GetFullPath(rootRaw).TrimEnd(System.IO.Path.DirectorySeparatorChar);
            if (!Directory.Exists(root) || SafeFiles.IsReparsePoint(root)) continue;
            foreach (string file in Directory.EnumerateFiles(root, "*", options))
            {
                cancel.ThrowIfCancellationRequested();
                string ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
                if (!Kinds.Contains(ext)) continue;
                string full = System.IO.Path.GetFullPath(file);
                if (!seen.Add(full)) continue;
                if (result.Count >= MaxFiles) throw new InvalidDataException("Notes-centre scan limit exceeded.");
                var info = new FileInfo(full);
                long size, ticks;
                try { size = info.Length; ticks = info.LastWriteTimeUtc.Ticks; }
                catch (IOException) { continue; }
                if (old.TryGetValue(full, out var cached) && cached.Size == size && cached.MtimeUtcTicks == ticks &&
                    cached.Kind == ext)
                {
                    reused++;
                    result.Add(cached with
                    {
                        Root = root,
                        HasRecording = cached.IsVerifiedNote && (recordings?.HasRecording(cached.DocumentId) ?? false),
                    });
                    continue;
                }
                reloaded++;
                result.Add(Read(full, ext, root, size, ticks, recordings));
            }
        }
        int removed = old.Keys.Count(k => !seen.Contains(k));
        var ordered = result.OrderByDescending(e => e.ModifiedUtc ?? DateTimeOffset.MinValue)
            .ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToList();
        return new NotesIndexRefresh(ordered, reloaded, reused, removed);
    }

    internal static NoteIndexEntry Read(string path, string ext, string root, long size, long ticks, IRecordingProbe? recordings)
    {
        var baseEntry = new NoteIndexEntry
        {
            Path = path, Kind = ext, Root = root, Size = size, MtimeUtcTicks = ticks,
            Title = System.IO.Path.GetFileNameWithoutExtension(path),
            ModifiedUtc = new DateTimeOffset(ticks, TimeSpan.Zero),
        };
        try
        {
            if (size > MaxFileBytes) throw new InvalidDataException("File too large for indexed preview.");
            if (ext == ".tnote")
            {
                string hash = SafeFiles.Sha256Hex(path);
                var loaded = NoteArchive.Load(path);
                if (!string.Equals(SafeFiles.Sha256Hex(path), hash, StringComparison.Ordinal))
                    throw new IOException("Note changed while it was indexed.");
                var doc = loaded.Document;
                return baseEntry with
                {
                    Sha256 = hash, DocumentId = doc.Id, Title = doc.Title, ModifiedUtc = doc.ModifiedUtc,
                    Pages = doc.Pages.Count, Status = Verified,
                    HasPdf = doc.Pages.Any(p => p.PdfBackground is not null) ||
                             doc.Pages.SelectMany(p => p.Layers).SelectMany(l => l.Elements).OfType<PdfPageReferenceElement>().Any(),
                    HasRecording = recordings?.HasRecording(doc.Id) ?? false,
                    PreviewText = Preview(doc), Links = ExtractLinks(doc),
                };
            }
            if (ext == ".tncanvas")
            {
                var canvas = Canvas.CanvasArchive.Load(path);
                return baseEntry with
                {
                    Sha256 = SafeFiles.Sha256Hex(path), DocumentId = canvas.Document.Id, Title = canvas.Document.Title,
                    ModifiedUtc = canvas.Document.ModifiedUtc, Status = Verified,
                    PreviewText = canvas.Document.Nodes.Count + " 張卡片、" + canvas.Document.Edges.Count + " 條連線",
                    BoardCards = canvas.Document.Nodes.Count, BoardLinks = canvas.Document.Edges.Count,
                };
            }
            if (ext == ".md" && size <= MdParser.MaxBytes && !InSkippedFolder(root, path)) return ReadMarkdown(baseEntry, path);
            return baseEntry with { Status = ExternalPreviewOnly };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                                       ArgumentException or NotSupportedException or JsonException)
        {
            return baseEntry with { Status = "INVALID: " + ex.GetType().Name };
        }
    }

    /// <summary>LN1 M2 A: is the file under a skipped folder (or a folder whose name starts with '.') of its root?</summary>
    internal static bool InSkippedFolder(string root, string path)
    {
        string rel = System.IO.Path.GetRelativePath(root, path);
        var parts = rel.Split([System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 && parts[..^1].Any(p => p.StartsWith('.') || MdSkippedFolders.Contains(p));
    }

    /// <summary>LN1: read a Markdown note once (the hash is of the bytes that were parsed). Not strict UTF-8: preview only.</summary>
    private static NoteIndexEntry ReadMarkdown(NoteIndexEntry baseEntry, string path)
    {
        byte[] bytes = SafeFiles.ReadBounded(path, MdParser.MaxBytes);
        if (!MdParser.TryDecode(bytes, out string text, out bool bom)) return baseEntry with { Status = ExternalPreviewOnly };
        var doc = MdParser.Parse(text, bom);
        var links = doc.Links.Take(MaxLinksPerNote)
            .Select(l => new NoteLink(l.Target, l.Alias, MdParser.Context(doc, l))).ToList();
        return baseEntry with
        {
            Sha256 = SafeFiles.Sha256Hex(bytes), DocumentId = MarkdownId(path), Status = MdOk,
            PreviewText = MdParser.Preview(doc, MaxPreviewChars), Links = links, Tags = doc.Tags, Aliases = doc.Aliases,
        };
    }

    /// <summary>LN1: a Markdown note has no document ID of its own; the index gives it a stable one from its full path
    /// (the first 16 bytes of SHA-256 of "md:" + the lower-case path), so the graph and backlinks can name it.</summary>
    public static Guid MarkdownId(string path)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("md:" + System.IO.Path.GetFullPath(path).ToUpperInvariant()));
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <summary>Texts that can hold links, in page order: flow text, then visible text elements (as KnowledgeGraphIndex).</summary>
    internal static IEnumerable<string> TextParts(NoteDocument doc) =>
        doc.Pages.SelectMany(p => new[] { p.FlowText ?? "" }.Concat(
            p.Layers.Where(l => l.IsVisible).SelectMany(l => l.Elements).OfType<TextElement>()
                .OrderBy(t => t.Y).ThenBy(t => t.X).Select(t => t.Text ?? "")));

    internal static string Preview(NoteDocument doc)
    {
        var lines = new List<string>();
        int chars = 0;
        foreach (string part in TextParts(doc))
        {
            foreach (string raw in part.Split('\n'))
            {
                string line = raw.Replace('\r', ' ').Trim();
                if (line.Length == 0) continue;
                if (chars + line.Length > MaxPreviewChars) line = line[..Math.Max(0, MaxPreviewChars - chars)] + "…";
                lines.Add(line);
                chars += line.Length;
                if (lines.Count == 3 || chars >= MaxPreviewChars) return string.Join("\n", lines);
            }
        }
        return string.Join("\n", lines);
    }

    internal static IReadOnlyList<NoteLink> ExtractLinks(NoteDocument doc)
    {
        var links = new List<NoteLink>();
        foreach (string text in TextParts(doc))
        {
            foreach (var m in WikiLinks.Parse(text))
            {
                links.Add(new NoteLink(m.Target, m.Alias, WikiLinks.Context(text, m), m.IdPrefix));
                if (links.Count >= MaxLinksPerNote) return links;
            }
        }
        return links;
    }
}

/// <summary>The index cache file (default under test_notes' local data, notes_index_v1). If it is missing or
/// bad, the caller starts from an empty index: nothing is lost because every entry can be rebuilt.</summary>
public static class NotesIndexStore
{
    /// <summary>/2 (N3): links carry the NC-D3 short ID. A /1 cache is refused and rebuilt from the files.</summary>
    public const string FormatName = "dsp.notes-index/3";
    public const long MaxBytes = 32L * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static string DefaultDirectory => System.IO.Path.Combine(AppDataRoots.Local, "test_notes", "notes_index_v1");
    public static string DefaultPath => System.IO.Path.Combine(DefaultDirectory, "index.json");

    public static IReadOnlyList<NoteIndexEntry> LoadOrEmpty(string path, out string? problem)
    {
        problem = null;
        try
        {
            if (!File.Exists(path)) return [];
            var file = JsonSerializer.Deserialize<NotesIndexFile>(SafeFiles.ReadBounded(path, MaxBytes), Json)
                       ?? throw new InvalidDataException("Null index.");
            if (file.Format != FormatName || file.Entries is null || file.Entries.Count > NotesIndexer.MaxFiles)
                throw new InvalidDataException("Unsupported index format.");
            return file.Entries;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            problem = ex.GetType().Name;
            return [];
        }
    }

    public static void Save(string path, IReadOnlyList<NoteIndexEntry> entries)
    {
        if (entries.Count > NotesIndexer.MaxFiles) throw new InvalidDataException("Too many index entries.");
        var file = new NotesIndexFile { Entries = entries.ToList() };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(file, Json);
        if (bytes.LongLength > MaxBytes) throw new InvalidDataException("Index too large.");
        SafeFiles.WriteAtomic(path, s => s.Write(bytes), tmp =>
        {
            var back = JsonSerializer.Deserialize<NotesIndexFile>(File.ReadAllBytes(tmp), Json);
            if (back?.Entries.Count != entries.Count) throw new InvalidDataException("Index verification failed.");
        });
    }
}
