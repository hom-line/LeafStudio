using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Notes.Canvas;

/// <summary>Whiteboard (<c>.tncanvas</c>, <c>dsp.canvas/1</c>). Notes and PDF pages are referenced, never copied;
/// only pictures are packed (by SHA-256, like .tnote assets). See PLAN_NOTES_CENTER 4.3.</summary>
public sealed class CanvasDocument
{
    public string Format { get; set; } = CanvasArchive.FormatName;
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "新白板";
    public DateTimeOffset ModifiedUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<CanvasNode> Nodes { get; set; } = [];
    public List<CanvasEdge> Edges { get; set; } = [];
}

public sealed class CanvasNode
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";                 // note | pdfPage | image | text | group
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; } = 320;
    public double H { get; set; } = 220;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? DocumentId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? PathHint { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Sha256 { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Page { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? AssetId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? MediaType { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Text { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Label { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Color { get; set; }
}

public sealed class CanvasEdge
{
    public string Id { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Label { get; set; }
    public string Arrow { get; set; } = "end";             // none | end | both
}

public sealed class LoadedCanvas
{
    public required CanvasDocument Document { get; init; }
    public required IReadOnlyDictionary<string, byte[]> Assets { get; init; }
}

/// <summary>Reads and writes .tncanvas with the same fail-closed rules as test_notes' NoteArchive: ZIP with only
/// <c>canvas.json</c> and <c>assets/&lt;sha256&gt;</c>, size limits, hash check, unknown JSON members refused,
/// temp file verified before an atomic replace.</summary>
public static class CanvasArchive
{
    public const string FormatName = "dsp.canvas/1";
    public const string Extension = ".tncanvas";
    public const int MaxNodes = 5000;
    public const int MaxEdges = 10000;
    public const int MaxJsonBytes = 4 * 1024 * 1024;
    public const int MaxAssetBytes = 16 * 1024 * 1024;
    public const long MaxTotalBytes = 64L * 1024 * 1024;
    public const int MaxEntries = 257;
    private const double MaxCoord = 10_000_000;
    private static readonly Regex NodeId = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant);
    private static readonly Regex Sha = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
    private static readonly Regex ShaUpper = new("^[0-9A-F]{64}$", RegexOptions.CultureInvariant);
    private static readonly Regex Colour = new("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant);
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static void Validate(CanvasDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.Format != FormatName) throw new InvalidDataException("Unsupported canvas format.");
        if (doc.Id == Guid.Empty) throw new InvalidDataException("Empty canvas ID.");
        if (doc.Title is null || doc.Title.Length is 0 or > 200) throw new InvalidDataException("Invalid canvas title.");
        if (doc.Nodes is null || doc.Nodes.Count > MaxNodes) throw new InvalidDataException("Invalid canvas nodes.");
        if (doc.Edges is null || doc.Edges.Count > MaxEdges) throw new InvalidDataException("Invalid canvas edges.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in doc.Nodes)
        {
            if (n is null || n.Id is null || !NodeId.IsMatch(n.Id) || !ids.Add(n.Id)) throw new InvalidDataException("Invalid/duplicate node ID.");
            Range(n.X, -MaxCoord, MaxCoord); Range(n.Y, -MaxCoord, MaxCoord);
            Range(n.W, 1, 100_000); Range(n.H, 1, 100_000);
            if (n.Label is { Length: > 200 }) throw new InvalidDataException("Label too long.");
            if (n.Color is not null && !Colour.IsMatch(n.Color)) throw new InvalidDataException("Invalid colour.");
            switch (n.Kind)
            {
                case "note":
                    if (n.DocumentId is null || n.DocumentId == Guid.Empty) throw new InvalidDataException("Note card needs a document ID.");
                    PathHint(n.PathHint, required: false);
                    Only(n, nameof(n.AssetId), nameof(n.MediaType), nameof(n.Text), nameof(n.Page), nameof(n.Sha256));
                    break;
                case "pdfPage":
                    PathHint(n.PathHint, required: true);
                    if (n.Sha256 is null || !ShaUpper.IsMatch(n.Sha256)) throw new InvalidDataException("PDF card needs the PDF SHA-256.");
                    if (n.Page is null or < 0 or > 99) throw new InvalidDataException("Invalid PDF page.");
                    Only(n, nameof(n.AssetId), nameof(n.MediaType), nameof(n.Text), nameof(n.DocumentId));
                    break;
                case "image":
                    if (n.AssetId is null || !Sha.IsMatch(n.AssetId)) throw new InvalidDataException("Invalid image asset ID.");
                    if (n.MediaType is not ("image/png" or "image/jpeg")) throw new InvalidDataException("Unsupported image type.");
                    Only(n, nameof(n.DocumentId), nameof(n.PathHint), nameof(n.Sha256), nameof(n.Page), nameof(n.Text));
                    break;
                case "text":
                    if (n.Text is null || n.Text.Length > 20_000) throw new InvalidDataException("Invalid text card.");
                    Only(n, nameof(n.DocumentId), nameof(n.PathHint), nameof(n.Sha256), nameof(n.Page), nameof(n.AssetId), nameof(n.MediaType));
                    break;
                case "group":
                    Only(n, nameof(n.DocumentId), nameof(n.PathHint), nameof(n.Sha256), nameof(n.Page), nameof(n.AssetId), nameof(n.MediaType), nameof(n.Text));
                    break;
                default: throw new InvalidDataException("Unknown canvas node kind.");
            }
        }
        var edgeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in doc.Edges)
        {
            if (e is null || e.Id is null || !NodeId.IsMatch(e.Id) || !edgeIds.Add(e.Id)) throw new InvalidDataException("Invalid/duplicate edge ID.");
            if (e.From is null || e.To is null || !ids.Contains(e.From) || !ids.Contains(e.To) || e.From == e.To)
                throw new InvalidDataException("Edge must join two different existing nodes.");
            if (e.Label is { Length: > 200 }) throw new InvalidDataException("Label too long.");
            if (e.Arrow is not ("none" or "end" or "both")) throw new InvalidDataException("Invalid arrow.");
        }
    }

    public static HashSet<string> ReferencedAssets(CanvasDocument doc) =>
        doc.Nodes.Where(n => n.Kind == "image" && n.AssetId is not null).Select(n => n.AssetId!).ToHashSet(StringComparer.Ordinal);

    /// <param name="beforeReplace">Runs after the temp file is verified, before it replaces the target (N5: the
    /// "file unchanged since open" check, and a test hook). Throwing leaves the target as it was.</param>
    public static void Save(CanvasDocument doc, string path, IReadOnlyDictionary<string, byte[]>? assets = null,
        Action? beforeReplace = null, bool newFileOnly = false)
    {
        Validate(doc);
        CheckPath(path);
        assets ??= new Dictionary<string, byte[]>();
        if (!ReferencedAssets(doc).SetEquals(assets.Keys)) throw new InvalidDataException("Assets must match image cards.");
        if (assets.Count > MaxEntries - 1) throw new InvalidDataException("Too many assets.");
        long total = 0;
        foreach (var (id, data) in assets)
        {
            if (data is null || data.Length > MaxAssetBytes) throw new InvalidDataException("Asset too large.");
            if (Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant() != id) throw new InvalidDataException("Asset hash mismatch.");
            total += data.Length;
        }
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(doc, Json);
        if (json.Length > MaxJsonBytes || total + json.Length > MaxTotalBytes) throw new InvalidDataException("Canvas exceeds size limits.");
        Action<Stream> write = stream =>
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            Write(zip, "canvas.json", json);
            foreach (var kv in assets.OrderBy(k => k.Key, StringComparer.Ordinal)) Write(zip, "assets/" + kv.Key, kv.Value);
        };
        Action<string> verify = tmp =>
        {
            var back = LoadArchive(tmp);
            if (!JsonSerializer.SerializeToUtf8Bytes(back.Document, Json).AsSpan().SequenceEqual(json) || back.Assets.Count != assets.Count)
                throw new InvalidDataException("Temporary canvas verification failed.");
            beforeReplace?.Invoke();
        };
        if (newFileOnly) SafeFiles.WriteNewAtomic(path, write, verify);
        else SafeFiles.WriteAtomic(path, write, verify);
    }

    public static LoadedCanvas Load(string path)
    {
        CheckPath(path);
        return LoadArchive(path);
    }

    private static LoadedCanvas LoadArchive(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > MaxTotalBytes + 8L * 1024 * 1024) throw new InvalidDataException("Canvas archive too large.");
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        if (zip.Entries.Count is < 1 or > MaxEntries) throw new InvalidDataException("Invalid entry count.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        byte[]? json = null;
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            if (!seen.Add(entry.FullName)) throw new InvalidDataException("Duplicate ZIP entry.");
            bool isDoc = entry.FullName == "canvas.json";
            if (!isDoc && !(entry.FullName.StartsWith("assets/", StringComparison.Ordinal) && Sha.IsMatch(entry.FullName["assets/".Length..])))
                throw new InvalidDataException("Unknown or unsafe ZIP entry.");
            long limit = isDoc ? MaxJsonBytes : MaxAssetBytes;
            if (entry.Length > limit) throw new InvalidDataException("Entry exceeds limit.");
            total += entry.Length;
            if (total > MaxTotalBytes) throw new InvalidDataException("Expanded canvas exceeds limit.");
            byte[] data = ReadEntry(entry, limit);
            if (isDoc) json = data;
            else
            {
                string id = entry.FullName["assets/".Length..];
                if (Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant() != id) throw new InvalidDataException("Asset hash mismatch.");
                assets.Add(id, data);
            }
        }
        if (json is null) throw new InvalidDataException("Missing canvas.json.");
        CanvasDocument doc;
        try { doc = JsonSerializer.Deserialize<CanvasDocument>(json, Json) ?? throw new InvalidDataException("Null canvas."); }
        catch (JsonException ex) { throw new InvalidDataException("Invalid canvas JSON.", ex); }
        Validate(doc);
        if (!ReferencedAssets(doc).SetEquals(assets.Keys)) throw new InvalidDataException("Missing or extra packaged asset.");
        return new LoadedCanvas { Document = doc, Assets = assets };
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry, long limit)
    {
        using var es = entry.Open();
        using var ms = new MemoryStream();
        byte[] buf = new byte[81920];
        int n;
        while ((n = es.Read(buf, 0, buf.Length)) > 0)
        {
            if (ms.Length + n > limit) throw new InvalidDataException("Expanded entry too large.");
            ms.Write(buf, 0, n);
        }
        if (ms.Length != entry.Length) throw new InvalidDataException("Truncated ZIP entry.");
        return ms.ToArray();
    }

    private static void Write(ZipArchive zip, string name, byte[] data)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
        using var s = entry.Open();
        s.Write(data);
    }

    private static void CheckPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A whiteboard file must end with .tncanvas.", nameof(path));
    }

    /// <summary>A hint only (the reference is verified by document ID or SHA-256): a relative path without
    /// "..", or a normal fully qualified path; never UNC/device paths.</summary>
    private static void PathHint(string? hint, bool required)
    {
        if (hint is null) { if (required) throw new InvalidDataException("Path hint required."); return; }
        if (hint.Length is 0 or > 1000 || hint.StartsWith(@"\\", StringComparison.Ordinal) || hint.StartsWith("//", StringComparison.Ordinal) ||
            hint.IndexOfAny(['\0', '\r', '\n', '*', '?', '"', '<', '>', '|']) >= 0)
            throw new InvalidDataException("Invalid path hint.");
        if (!Path.IsPathFullyQualified(hint))
        {
            if (Path.IsPathRooted(hint) || hint.Contains(':')) throw new InvalidDataException("Invalid path hint.");
            if (hint.Replace('\\', '/').Split('/').Any(s => s == ".." )) throw new InvalidDataException("Path hint may not leave its root.");
        }
    }

    private static void Only(CanvasNode n, params string[] mustBeNull)
    {
        foreach (string name in mustBeNull)
        {
            object? v = typeof(CanvasNode).GetProperty(name)!.GetValue(n);
            if (v is not null) throw new InvalidDataException($"Field {name} is not allowed on a {n.Kind} card.");
        }
    }

    private static void Range(double v, double min, double max)
    {
        if (!double.IsFinite(v) || v < min || v > max) throw new InvalidDataException("Invalid numeric value.");
    }
}

public enum CanvasRefState { Ok, NoteMoved, NoteMissing, PdfMissing, PdfChanged, NotApplicable }
public sealed record CanvasRef(string NodeId, CanvasRefState State, string? ResolvedPath);

/// <summary>Checks what each card points to against the index and the disk. Never edits the whiteboard:
/// a moved or missing source is only reported (PLAN 3.5 / N5 ②).</summary>
public static class CanvasResolver
{
    public static IReadOnlyList<CanvasRef> Resolve(CanvasDocument doc, IEnumerable<Index.NoteIndexEntry> index, string? canvasPath = null)
    {
        var byId = index.Where(e => e.IsVerifiedNote).GroupBy(e => e.DocumentId).ToDictionary(g => g.Key, g => g.First());
        string baseDir = canvasPath is null ? "" : Path.GetDirectoryName(Path.GetFullPath(canvasPath)) ?? "";
        var result = new List<CanvasRef>();
        foreach (var n in doc.Nodes)
        {
            switch (n.Kind)
            {
                case "note":
                    if (!byId.TryGetValue(n.DocumentId!.Value, out var e)) { result.Add(new(n.Id, CanvasRefState.NoteMissing, null)); break; }
                    string? hinted = n.PathHint is null ? null : Full(n.PathHint, baseDir);
                    bool same = hinted is not null && string.Equals(hinted, e.Path, StringComparison.OrdinalIgnoreCase);
                    result.Add(new(n.Id, same || n.PathHint is null ? CanvasRefState.Ok : CanvasRefState.NoteMoved, e.Path));
                    break;
                case "pdfPage":
                    string pdf = Full(n.PathHint!, baseDir);
                    if (!File.Exists(pdf)) { result.Add(new(n.Id, CanvasRefState.PdfMissing, null)); break; }
                    result.Add(new(n.Id, SafeFiles.Sha256Hex(pdf) == n.Sha256 ? CanvasRefState.Ok : CanvasRefState.PdfChanged, pdf));
                    break;
                default:
                    result.Add(new(n.Id, CanvasRefState.NotApplicable, null));
                    break;
            }
        }
        return result;
    }

    private static string Full(string hint, string baseDir) =>
        Path.GetFullPath(Path.IsPathFullyQualified(hint) ? hint : Path.Combine(baseDir, hint));
}
