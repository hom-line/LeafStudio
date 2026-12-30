using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Notes.Canvas;

/// <summary>Whiteboard (<c>.tncanvas</c>, <c>dsp.canvas/1</c>). Notes and PDF pages are referenced, never copied;
/// only pictures are packed (by SHA-256, like .tnote assets). See PLAN_NOTES_CENTER 4.3.
/// <para>VW1 (C7 A): <c>dsp.canvas/2</c> adds what the 專案畫布 needs: <see cref="Overrides"/> (only what the user changed on a
/// canvas worked out from a project's folders), <see cref="View"/>, file and folder cards (<see cref="CanvasNode.File"/>), and
/// the kind of a line (<see cref="CanvasEdge.Kind"/>). Both versions are read. A whiteboard is still written as v1 (the
/// default), so a Leaf of V1.0.0 that gets it through notes sync still opens it; a v1 document may not carry v2 fields.</para></summary>
public sealed class CanvasDocument
{
    public string Format { get; set; } = CanvasArchive.FormatName;
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "新白板";
    public DateTimeOffset ModifiedUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<CanvasNode> Nodes { get; set; } = [];
    public List<CanvasEdge> Edges { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<CanvasOverride>? Overrides { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public CanvasView? View { get; set; }
}

/// <summary>v2: what the user changed about one thing on a canvas worked out from folders (VW1 C6 A). <see cref="Key"/> names
/// it (<c>asset:&lt;file ID&gt;</c>, <c>note:&lt;ID&gt;</c>, <c>root:&lt;ID&gt;</c>, <c>path:&lt;hash&gt;</c>, <c>project</c>, <c>notes</c>);
/// <see cref="Dx"/>/<see cref="Dy"/> move it and what is under it; <see cref="Open"/> true / false: opened / folded by the
/// user (null: as worked out); <see cref="Hidden"/>: taken off the canvas (a file that is gone).
/// <para>VW2a (D2, D4 A): <see cref="Card"/> true: drawn as a big card (顯示成卡片); <see cref="Gx"/>/<see cref="Gy"/>: moved in
/// 縮略圖 (kept apart from the tree's <see cref="Dx"/>/<see cref="Dy"/>).</para></summary>
public sealed class CanvasOverride
{
    public string Key { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Dx { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Dy { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Open { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Hidden { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Card { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Gx { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? Gy { get; set; }
}

/// <summary>v2: where the canvas was looked at, and whether its lines were hidden. VW2a (D4, D7 A): <see cref="Mode"/> "grid"
/// (縮略圖; null: the tree, 導圖), <see cref="Sort"/> in 縮略圖 ("date" or "kind"; null: by name), <see cref="Map"/> false: the
/// small map turned off.</summary>
public sealed class CanvasView
{
    public double Zoom { get; set; } = 1;
    public double X { get; set; }
    public double Y { get; set; }
    public bool Lines { get; set; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Mode { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Sort { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Map { get; set; }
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
    /// <summary>v2: the file ID (<c>file_assets</c>) of a <c>file</c> or <c>folder</c> card.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? File { get; set; }
    // VW2b (D14 A): a "ref" card, a file or folder outside the project folders (its full path is the PathHint). What it was
    // when last looked at (its size and time, to see that the original was updated), what Windows calls it (the drive's serial
    // and the NTFS file number, to find it again after 改名 and 搬移), whether it is a folder, and the card it sits under.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? Size { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTimeOffset? Modified { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Volume { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Index { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Folder { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Parent { get; set; }
}

public sealed class CanvasEdge
{
    public string Id { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Label { get; set; }
    public string Arrow { get; set; } = "end";             // none | end | both
    /// <summary>v2: structure | user | link | anchor (null: a line the user drew, as in v1). VW2b (D13 A): topic, from a
    /// topic card (<see cref="From"/>) to what is in it: <see cref="To"/> is that card's key (<c>asset:</c>, <c>path:</c>,
    /// <c>note:</c>, <c>ref:</c>…), not a node, because the project's cards are worked out from its folders.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Kind { get; set; }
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
    /// <summary>VW1 (C7 A): the 專案畫布's format. Read as well as v1; whiteboards keep writing v1.</summary>
    public const string FormatV2 = "dsp.canvas/2";
    public const int MaxOverrides = 20_000;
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
    private static readonly Regex OverrideKey = new("^(project|notes|topics|inbox|(asset|note|root|path|topic|ref):[0-9a-f]{1,64})$", RegexOptions.CultureInvariant);
    /// <summary>VW2b (D13, D14 A): a topic's or a reference's node ID (the key's part after "topic:" or "ref:"); the 收集箱 is "inbox".</summary>
    private static readonly Regex HexId = new("^[0-9a-f]{32}$", RegexOptions.CultureInvariant);
    private static readonly Regex Serial = new("^[0-9A-F]{8}$", RegexOptions.CultureInvariant);
    private static readonly Regex FileIndex = new("^[0-9A-F]{16}$", RegexOptions.CultureInvariant);
    public const string InboxId = "inbox";
    public const int MaxTopics = 200;
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static void Validate(CanvasDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.Format is not (FormatName or FormatV2)) throw new InvalidDataException("Unsupported canvas format.");
        bool v2 = doc.Format == FormatV2;
        if (!v2 && (doc.Overrides is not null || doc.View is not null)) throw new InvalidDataException("A v1 canvas may not carry v2 fields.");
        if (doc.Id == Guid.Empty) throw new InvalidDataException("Empty canvas ID.");
        if (doc.Title is null || doc.Title.Length is 0 or > 200) throw new InvalidDataException("Invalid canvas title.");
        if (doc.Nodes is null || doc.Nodes.Count > MaxNodes) throw new InvalidDataException("Invalid canvas nodes.");
        if (doc.Edges is null || doc.Edges.Count > MaxEdges) throw new InvalidDataException("Invalid canvas edges.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int topics = 0;
        var topicIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in doc.Nodes)
        {
            if (n is null || n.Id is null || !NodeId.IsMatch(n.Id) || !ids.Add(n.Id)) throw new InvalidDataException("Invalid/duplicate node ID.");
            Range(n.X, -MaxCoord, MaxCoord); Range(n.Y, -MaxCoord, MaxCoord);
            Range(n.W, 1, 100_000); Range(n.H, 1, 100_000);
            if (n.Label is { Length: > 200 }) throw new InvalidDataException("Label too long.");
            if (n.Color is not null && !Colour.IsMatch(n.Color)) throw new InvalidDataException("Invalid colour.");
            if (n.File is not null && (!v2 || n.Kind is not ("file" or "folder") || n.File == Guid.Empty)) throw new InvalidDataException("Invalid file ID.");
            if (n.Kind != "ref" && (n.Size is not null || n.Modified is not null || n.Volume is not null || n.Index is not null || n.Folder is not null || n.Parent is not null))
                throw new InvalidDataException($"Reference fields are not allowed on a {n.Kind} card.");
            switch (n.Kind)
            {
                case "topic" when v2:          // VW2b (D13 A): a topic, or the 收集箱
                    if (n.Id != InboxId && !HexId.IsMatch(n.Id)) throw new InvalidDataException("Invalid topic ID.");
                    if (n.Label is not { Length: > 0 }) throw new InvalidDataException("A topic needs a name.");
                    Only(n, nameof(n.DocumentId), nameof(n.PathHint), nameof(n.Sha256), nameof(n.Page), nameof(n.AssetId), nameof(n.MediaType), nameof(n.Text), nameof(n.File));
                    if (++topics > MaxTopics) throw new InvalidDataException("Too many topics.");
                    topicIds.Add(n.Id);
                    break;
                case "ref" when v2:          // VW2b (D14 A): a file or folder outside the project
                    if (!HexId.IsMatch(n.Id)) throw new InvalidDataException("Invalid reference ID.");
                    PathHint(n.PathHint, required: true);
                    if (!Path.IsPathFullyQualified(n.PathHint!)) throw new InvalidDataException("A reference needs a full path.");
                    if (n.Size is < -1) throw new InvalidDataException("Invalid size.");
                    if (n.Volume is not null && !Serial.IsMatch(n.Volume) || n.Index is not null && !FileIndex.IsMatch(n.Index) || (n.Volume is null) != (n.Index is null))
                        throw new InvalidDataException("Invalid file number.");
                    if (n.Parent is not null && !OverrideKey.IsMatch(n.Parent)) throw new InvalidDataException("Invalid reference place.");
                    Only(n, nameof(n.DocumentId), nameof(n.Sha256), nameof(n.Page), nameof(n.AssetId), nameof(n.MediaType), nameof(n.Text), nameof(n.File), nameof(n.Color));
                    break;
                case "file" or "folder" when v2:
                    if (n.File is null && n.PathHint is null) throw new InvalidDataException("A file card needs a file ID or a path.");
                    PathHint(n.PathHint, required: false);
                    Only(n, nameof(n.DocumentId), nameof(n.Sha256), nameof(n.Page), nameof(n.AssetId), nameof(n.MediaType), nameof(n.Text));
                    break;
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
        var members = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in doc.Edges)
        {
            if (e is null || e.Id is null || !NodeId.IsMatch(e.Id) || !edgeIds.Add(e.Id)) throw new InvalidDataException("Invalid/duplicate edge ID.");
            if (e.Kind == "topic" && v2)
            {
                // VW2b (D13 A): from a topic to a card's key (the same thing at most once in a topic)
                if (e.From is null || e.To is null || !topicIds.Contains(e.From) || !OverrideKey.IsMatch(e.To)
                    || e.To is "project" or "topics" or "inbox" || e.To.StartsWith("topic:", StringComparison.Ordinal) || !members.Add(e.From + ">" + e.To))
                    throw new InvalidDataException("Invalid topic line.");
                if (e.To.StartsWith("ref:", StringComparison.Ordinal) && !ids.Contains(e.To[4..])) throw new InvalidDataException("A topic line to a missing reference.");
                if (e.Label is not null || e.Arrow != "none") throw new InvalidDataException("Invalid topic line.");
                continue;
            }
            if (e.From is null || e.To is null || !ids.Contains(e.From) || !ids.Contains(e.To) || e.From == e.To)
                throw new InvalidDataException("Edge must join two different existing nodes.");
            if (e.Label is { Length: > 200 }) throw new InvalidDataException("Label too long.");
            if (e.Arrow is not ("none" or "end" or "both")) throw new InvalidDataException("Invalid arrow.");
            if (e.Kind is not null && (!v2 || e.Kind is not ("structure" or "user" or "link" or "anchor"))) throw new InvalidDataException("Invalid line kind.");
        }
        if (doc.Overrides is { } overrides)
        {
            if (overrides.Count > MaxOverrides) throw new InvalidDataException("Too many canvas changes.");
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var o in overrides)
            {
                if (o is null || o.Key is null || !OverrideKey.IsMatch(o.Key) || !keys.Add(o.Key)) throw new InvalidDataException("Invalid/duplicate canvas change.");
                if (o.Dx is { } dx) Range(dx, -MaxCoord, MaxCoord);
                if (o.Dy is { } dy) Range(dy, -MaxCoord, MaxCoord);
                if (o.Gx is { } gx) Range(gx, -MaxCoord, MaxCoord);
                if (o.Gy is { } gy) Range(gy, -MaxCoord, MaxCoord);
            }
        }
        if (doc.View is { } view)
        {
            Range(view.Zoom, 0.001, 100);
            Range(view.X, -MaxCoord, MaxCoord);
            Range(view.Y, -MaxCoord, MaxCoord);
            if (view.Mode is not (null or "grid")) throw new InvalidDataException("Invalid canvas view.");
            if (view.Sort is not (null or "date" or "kind")) throw new InvalidDataException("Invalid canvas sort.");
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
