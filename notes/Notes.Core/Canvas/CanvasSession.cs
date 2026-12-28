using System.Security.Cryptography;
using System.Text.Json;

namespace DuplexScanPDF.Notes.Canvas;

public enum CanvasAlign { Left, Right, Top, Bottom, CenterX, CenterY }

/// <summary>N5: one open whiteboard being edited. Every change takes a snapshot first (undo / redo, at most
/// <see cref="MaxUndo"/> steps) and leaves the document valid for <see cref="CanvasArchive.Validate"/>.
/// Nothing here touches files: notes and PDF pages are only referenced; pictures are kept in memory until saved.</summary>
public sealed class CanvasSession
{
    public const int MaxUndo = 100;
    private readonly Stack<byte[]> _undo = new(), _redo = new();
    private readonly Dictionary<string, byte[]> _assets;
    private int _counter;

    private CanvasSession(CanvasDocument doc, IReadOnlyDictionary<string, byte[]> assets)
    {
        CanvasArchive.Validate(doc);
        Document = doc;
        _assets = new Dictionary<string, byte[]>(assets, StringComparer.Ordinal);
    }

    public static CanvasSession New(string title) => new(new CanvasDocument { Title = CleanTitle(title) }, new Dictionary<string, byte[]>());
    public static CanvasSession From(LoadedCanvas loaded) => new(loaded.Document, loaded.Assets);
    /// <summary>A read-only preview (JSON Canvas): changes are refused.</summary>
    public static CanvasSession ReadOnlyFrom(CanvasDocument doc) => new(doc, new Dictionary<string, byte[]>()) { IsReadOnly = true };

    public CanvasDocument Document { get; private set; }
    public IReadOnlyDictionary<string, byte[]> Assets => _assets;
    public bool IsReadOnly { get; private init; }
    public bool IsDirty { get; set; }
    /// <summary>Goes up on every change, undo and redo (the screen redraws on it).</summary>
    public int Version { get; private set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public CanvasNode? Node(string id) => Document.Nodes.FirstOrDefault(n => n.Id == id);

    internal static string CleanTitle(string? title)
    {
        string t = (title ?? "").Trim();
        if (t.Length == 0) t = "新白板";
        return t.Length > 200 ? t[..200] : t;
    }

    private static byte[] Snap(CanvasDocument d) => JsonSerializer.SerializeToUtf8Bytes(d, CanvasArchive.Json);
    private static CanvasDocument Restore(byte[] b) => JsonSerializer.Deserialize<CanvasDocument>(b, CanvasArchive.Json)!;

    /// <summary>Runs <paramref name="change"/> on a copy; only a valid result is kept (and becomes one undo step).</summary>
    private T Change<T>(Func<CanvasDocument, T> change)
    {
        if (IsReadOnly) throw new InvalidOperationException("READ_ONLY_CANVAS");
        byte[] before = Snap(Document);
        var copy = Restore(before);
        T result = change(copy);
        CanvasArchive.Validate(copy);
        _undo.Push(before);
        if (_undo.Count > MaxUndo)
        {
            var keep = _undo.Reverse().Skip(_undo.Count - MaxUndo).ToList();   // oldest dropped
            _undo.Clear();
            foreach (var s in keep) _undo.Push(s);
        }
        _redo.Clear();
        Document = copy;
        IsDirty = true;
        Version++;
        return result;
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        _redo.Push(Snap(Document));
        Document = Restore(_undo.Pop());
        IsDirty = true;
        Version++;
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        _undo.Push(Snap(Document));
        Document = Restore(_redo.Pop());
        IsDirty = true;
        Version++;
        return true;
    }

    private string NextId(CanvasDocument d, string prefix)
    {
        var used = d.Nodes.Select(n => n.Id).Concat(d.Edges.Select(e => e.Id)).ToHashSet(StringComparer.Ordinal);
        string id;
        do id = prefix + (++_counter).ToString(System.Globalization.CultureInfo.InvariantCulture); while (used.Contains(id));
        return id;
    }

    private CanvasNode Add(CanvasNode node, string prefix) => Change(d =>
    {
        node.Id = NextId(d, prefix);
        d.Nodes.Add(node);
        return node;
    });

    public CanvasNode AddNote(Guid documentId, string? pathHint, double x, double y) =>
        Add(new CanvasNode { Kind = "note", X = x, Y = y, W = 280, H = 180, DocumentId = documentId, PathHint = pathHint }, "n");

    public CanvasNode AddPdfPage(string pathHint, string sha256, int page, double x, double y, double w = 240, double h = 320) =>
        Add(new CanvasNode { Kind = "pdfPage", X = x, Y = y, W = w, H = h, PathHint = pathHint, Sha256 = sha256.ToUpperInvariant(), Page = page }, "p");

    public CanvasNode AddText(string text, double x, double y) =>
        Add(new CanvasNode { Kind = "text", X = x, Y = y, W = 240, H = 120, Text = text }, "t");

    /// <summary>A picture is copied into the whiteboard (PNG or JPEG, at most 16 MiB), stored by its SHA-256.</summary>
    public CanvasNode AddImage(byte[] data, double x, double y, double w = 320, double h = 240)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length > CanvasArchive.MaxAssetBytes) throw new InvalidDataException("IMAGE_TOO_LARGE");
        string media = data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) ? "image/png"
            : data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
            : throw new InvalidDataException("IMAGE_NOT_PNG_OR_JPEG");
        string id = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        var node = Add(new CanvasNode { Kind = "image", X = x, Y = y, W = w, H = h, AssetId = id, MediaType = media }, "i");
        _assets[id] = data;
        return node;
    }

    /// <summary>A group frame around the given cards (with a margin), or at the given place when none.</summary>
    public CanvasNode AddGroup(string label, string? color, IReadOnlyCollection<string> around, double x = 0, double y = 0)
    {
        double gx = x, gy = y, gw = 400, gh = 300;
        var inside = Document.Nodes.Where(n => around.Contains(n.Id)).ToList();
        if (inside.Count > 0)
        {
            gx = inside.Min(n => n.X) - 30; gy = inside.Min(n => n.Y) - 50;
            gw = inside.Max(n => n.X + n.W) - gx + 30; gh = inside.Max(n => n.Y + n.H) - gy + 30;
        }
        return Change(d =>
        {
            var g = new CanvasNode { Id = NextId(d, "g"), Kind = "group", X = gx, Y = gy, W = gw, H = gh, Label = Clip(label, 200), Color = color };
            d.Nodes.Insert(0, g);   // groups are drawn first (behind the cards)
            return g;
        });
    }

    public CanvasEdge Connect(string from, string to, string? label = null, string arrow = "end") => Change(d =>
    {
        var e = new CanvasEdge { Id = NextId(d, "e"), From = from, To = to, Label = string.IsNullOrWhiteSpace(label) ? null : Clip(label.Trim(), 200), Arrow = arrow };
        d.Edges.Add(e);
        return e;
    });

    /// <summary>Cards that move with a group: completely inside its frame.</summary>
    public IReadOnlyList<string> Members(string groupId)
    {
        var g = Node(groupId);
        if (g is not { Kind: "group" }) return [];
        return Document.Nodes.Where(n => n.Id != g.Id && n.X >= g.X && n.Y >= g.Y && n.X + n.W <= g.X + g.W && n.Y + n.H <= g.Y + g.H)
            .Select(n => n.Id).ToList();
    }

    /// <summary>The cards a move of <paramref name="ids"/> really moves (a group takes its members along).</summary>
    public HashSet<string> MoveSet(IEnumerable<string> ids)
    {
        var set = new HashSet<string>(ids, StringComparer.Ordinal);
        foreach (var id in set.ToList())
            foreach (var m in Members(id)) set.Add(m);
        return set;
    }

    public void Move(IEnumerable<string> ids, double dx, double dy)
    {
        var set = MoveSet(ids);
        if (set.Count == 0 || (dx == 0 && dy == 0)) return;
        Change(d =>
        {
            foreach (var n in d.Nodes.Where(n => set.Contains(n.Id))) { n.X += dx; n.Y += dy; }
            return 0;
        });
    }

    public void Resize(string id, double w, double h) => Change(d =>
    {
        var n = d.Nodes.Single(x => x.Id == id);
        n.W = Math.Clamp(w, 40, 100_000); n.H = Math.Clamp(h, 30, 100_000);
        return 0;
    });

    public void SetText(string id, string text) => Change(d =>
    {
        var n = d.Nodes.Single(x => x.Id == id);
        if (n.Kind == "text") n.Text = text.Length > 20_000 ? text[..20_000] : text;
        else if (n.Kind == "group") n.Label = Clip(text, 200);
        else throw new InvalidOperationException("Only text cards and groups have text.");
        return 0;
    });

    public void SetEdgeLabel(string id, string? label) => Change(d =>
    {
        d.Edges.Single(e => e.Id == id).Label = string.IsNullOrWhiteSpace(label) ? null : Clip(label.Trim(), 200);
        return 0;
    });

    public void Rename(string title) => Change(d => { d.Title = CleanTitle(title); return 0; });

    /// <summary>Removes cards (and the lines touching them) and lines.</summary>
    public int Delete(IEnumerable<string> ids)
    {
        var set = new HashSet<string>(ids, StringComparer.Ordinal);
        if (set.Count == 0) return 0;
        return Change(d =>
        {
            int before = d.Nodes.Count + d.Edges.Count;
            d.Nodes.RemoveAll(n => set.Contains(n.Id));
            d.Edges.RemoveAll(e => set.Contains(e.Id) || set.Contains(e.From) || set.Contains(e.To));
            return before - d.Nodes.Count - d.Edges.Count;
        });
    }

    public void Align(IReadOnlyCollection<string> ids, CanvasAlign how)
    {
        var nodes = Document.Nodes.Where(n => ids.Contains(n.Id)).ToList();
        if (nodes.Count < 2) return;
        double left = nodes.Min(n => n.X), right = nodes.Max(n => n.X + n.W), top = nodes.Min(n => n.Y), bottom = nodes.Max(n => n.Y + n.H);
        double cx = nodes.Average(n => n.X + n.W / 2), cy = nodes.Average(n => n.Y + n.H / 2);
        Change(d =>
        {
            foreach (var n in d.Nodes.Where(n => ids.Contains(n.Id)))
            {
                switch (how)
                {
                    case CanvasAlign.Left: n.X = left; break;
                    case CanvasAlign.Right: n.X = right - n.W; break;
                    case CanvasAlign.Top: n.Y = top; break;
                    case CanvasAlign.Bottom: n.Y = bottom - n.H; break;
                    case CanvasAlign.CenterX: n.X = cx - n.W / 2; break;
                    case CanvasAlign.CenterY: n.Y = cy - n.H / 2; break;
                }
            }
            return 0;
        });
    }

    /// <summary>Pictures still used by a card (a deleted picture's bytes are dropped when saving).</summary>
    public Dictionary<string, byte[]> UsedAssets() =>
        CanvasArchive.ReferencedAssets(Document).ToDictionary(id => id, id => _assets[id], StringComparer.Ordinal);

    private static string Clip(string s, int max) => s.Length > max ? s[..max] : s;
}

/// <summary>Creating and saving whiteboard files. A new board never overwrites ("(2)" when the name is taken);
/// saving an existing board first checks the file is still what was opened (SHA-256), then writes a temp file,
/// verifies it and replaces atomically (CanvasArchive). Notes and PDFs a board points to are never written.</summary>
public static class CanvasFiles
{
    public static string NewPath(string folder, string title)
    {
        string stem = CanvasSession.CleanTitle(title);
        foreach (char c in Path.GetInvalidFileNameChars()) stem = stem.Replace(c, '_');
        if (stem.Length > 120) stem = stem[..120];
        string candidate = Path.Combine(folder, stem + CanvasArchive.Extension);
        for (int n = 2; File.Exists(candidate); n++)
        {
            if (n > 9999) throw new IOException("No free whiteboard name.");
            candidate = Path.Combine(folder, $"{stem} ({n}){CanvasArchive.Extension}");
        }
        return candidate;
    }

    /// <summary>SHA-256 (upper-case hex) of a board file, as <see cref="Save"/> compares it.</summary>
    public static string Hash(string path) => SafeFiles.Sha256Hex(path);

    /// <summary>Writes an empty board; returns its path and SHA-256.</summary>
    public static (string Path, string Sha256) CreateNew(string folder, string title, Action<string>? beforeCreate = null)
    {
        Directory.CreateDirectory(folder);
        var session = CanvasSession.New(title);
        for (int attempt = 0; attempt < 10_000; attempt++)
        {
            string path = NewPath(folder, title);
            beforeCreate?.Invoke(path);
            try { CanvasArchive.Save(session.Document, path, newFileOnly: true); }
            catch (IOException) when (File.Exists(path)) { continue; }
            return (path, SafeFiles.Sha256Hex(path));
        }
        throw new IOException("No free whiteboard name.");
    }

    /// <param name="beforeReplace">Test hook: runs after the temp file is verified, before it replaces the board.</param>
    public static string Save(CanvasSession session, string path, string expectedSha256, Action? beforeReplace = null)
    {
        if (session.IsReadOnly) throw new InvalidOperationException("READ_ONLY_CANVAS");
        if (!File.Exists(path) || !string.Equals(SafeFiles.Sha256Hex(path), expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("CANVAS_CHANGED_SINCE_OPEN");
        var doc = session.Document;
        var keep = doc.ModifiedUtc;
        doc.ModifiedUtc = DateTimeOffset.UtcNow;
        try
        {
            CanvasArchive.Save(doc, path, session.UsedAssets(), () =>
            {
                if (!string.Equals(SafeFiles.Sha256Hex(path), expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("CANVAS_CHANGED_SINCE_OPEN");
                beforeReplace?.Invoke();
            });
        }
        catch { doc.ModifiedUtc = keep; throw; }
        session.IsDirty = false;
        return SafeFiles.Sha256Hex(path);
    }
}
