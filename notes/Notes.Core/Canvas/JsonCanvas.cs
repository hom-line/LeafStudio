using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DuplexScanPDF.Notes.Index;

namespace DuplexScanPDF.Notes.Canvas;

public sealed record JsonCanvasExport(string CanvasPath, IReadOnlyList<string> FilesWritten, int Nodes, int Edges);

/// <summary>NC-D5 (CONFIRMED): the whiteboard is saved as .tncanvas; this exports a copy in the open JSON Canvas 1.0
/// format (<c>.canvas</c>) for other programs, and reads a <c>.canvas</c> file only as a read-only preview.
/// Export writes only new files (" (2)" when a name is taken): the .canvas and, when the board has pictures,
/// a "&lt;name&gt;_files" folder with them. Notes and PDF pages become "file" cards pointing at the original files.</summary>
public static class JsonCanvas
{
    public const long MaxPreviewBytes = 4 * 1024 * 1024;
    private static readonly Regex SafeId = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant);
    private static readonly Regex Colour = new("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant);

    public static JsonCanvasExport Export(CanvasDocument doc, IReadOnlyDictionary<string, byte[]> assets, string targetFolder,
        IEnumerable<NoteIndexEntry> index, string? boardPath = null, Action<string>? beforeCreate = null)
    {
        CanvasArchive.Validate(doc);
        Directory.CreateDirectory(targetFolder);
        string stem = CanvasSession.CleanTitle(doc.Title);
        foreach (char c in Path.GetInvalidFileNameChars()) stem = stem.Replace(c, '_');
        if (stem.Length > 120) stem = stem[..120];
        var byId = index.Where(e => e.IsVerifiedNote).GroupBy(e => e.DocumentId).ToDictionary(g => g.Key, g => g.First().Path);
        string baseDir = boardPath is null ? targetFolder : Path.GetDirectoryName(Path.GetFullPath(boardPath)) ?? targetFolder;
        for (int suffix = 1; suffix <= 9999; suffix++)
        {
        string name = suffix == 1 ? stem : $"{stem} ({suffix})";
        string target = Path.Combine(targetFolder, name + ".canvas");
        string filesDir = Path.Combine(targetFolder, name + "_files");
        if (File.Exists(target) || Directory.Exists(filesDir)) continue;
        string stagedDir = Path.Combine(targetFolder, "." + Guid.NewGuid().ToString("N") + ".tmp");
        var stagedFiles = new List<string>();
        bool moved = false, committed = false;
        try
        {
        string Rel(string full) => Path.GetRelativePath(targetFolder, full).Replace('\\', '/');
        var written = new List<string>();
        var nodes = new JsonArray();
        foreach (var n in doc.Nodes)
        {
            var o = new JsonObject
            {
                ["id"] = n.Id,
                ["x"] = (long)Math.Round(n.X), ["y"] = (long)Math.Round(n.Y),
                ["width"] = (long)Math.Round(n.W), ["height"] = (long)Math.Round(n.H),
            };
            switch (n.Kind)
            {
                case "text":
                    o["type"] = "text"; o["text"] = n.Text ?? "";
                    break;
                case "group":
                    o["type"] = "group";
                    if (n.Label is not null) o["label"] = n.Label;
                    break;
                case "note":
                    string? note = byId.TryGetValue(n.DocumentId!.Value, out var p) ? p
                        : n.PathHint is null ? null : Path.GetFullPath(Path.IsPathFullyQualified(n.PathHint) ? n.PathHint : Path.Combine(baseDir, n.PathHint));
                    if (note is null) { o["type"] = "text"; o["text"] = "（找不到這篇筆記）"; }
                    else { o["type"] = "file"; o["file"] = Rel(note); }
                    break;
                case "pdfPage":
                    o["type"] = "file";
                    o["file"] = Rel(Path.GetFullPath(Path.IsPathFullyQualified(n.PathHint!) ? n.PathHint! : Path.Combine(baseDir, n.PathHint!)));
                    o["subpath"] = "#page=" + (n.Page!.Value + 1).ToString(CultureInfo.InvariantCulture);
                    break;
                case "image":
                    Directory.CreateDirectory(stagedDir);
                    string imageName = n.AssetId + (n.MediaType == "image/jpeg" ? ".jpg" : ".png");
                    string file = Path.Combine(filesDir, imageName);
                    string stagedFile = Path.Combine(stagedDir, imageName);
                    if (!File.Exists(stagedFile))
                    {
                        byte[] data = assets[n.AssetId!];
                        stagedFiles.Add(imageName);
                        File.WriteAllBytes(stagedFile, data);
                        written.Add(file);
                    }
                    o["type"] = "file"; o["file"] = Rel(file);
                    break;
            }
            if (n.Color is not null) o["color"] = n.Color;
            nodes.Add(o);
        }
        var edges = new JsonArray();
        foreach (var e in doc.Edges)
        {
            var o = new JsonObject
            {
                ["id"] = e.Id, ["fromNode"] = e.From, ["toNode"] = e.To,
                ["fromEnd"] = e.Arrow == "both" ? "arrow" : "none",
                ["toEnd"] = e.Arrow == "none" ? "none" : "arrow",
            };
            if (e.Label is not null) o["label"] = e.Label;
            edges.Add(o);
        }
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["nodes"] = nodes, ["edges"] = edges },
            new JsonSerializerOptions { WriteIndented = true });
        if (Directory.Exists(stagedDir))
        {
            try { Directory.Move(stagedDir, filesDir); }
            catch (IOException) when (Directory.Exists(filesDir)) { continue; }
            moved = true;
        }
        beforeCreate?.Invoke(target);
        try { SafeFiles.WriteNewAtomic(target, s => s.Write(json), tmp => ReadPreview(tmp)); }
        catch (IOException) when (File.Exists(target)) { continue; }
        committed = true;
        written.Insert(0, target);
        return new JsonCanvasExport(target, written, doc.Nodes.Count, doc.Edges.Count);
        }
        finally
        {
            if (!committed)
            {
                string ownDir = moved ? filesDir : stagedDir;
                foreach (string file in stagedFiles)
                {
                    try { File.Delete(Path.Combine(ownDir, file)); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                try { if (Directory.Exists(ownDir)) Directory.Delete(ownDir); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        }
        throw new IOException("No free export name.");
    }

    /// <summary>Reads a JSON Canvas file for a read-only look: text and group cards as they are; file and link cards
    /// as text cards naming the file or address (nothing is opened or fetched). Refuses files over 4 MiB, more than
    /// 5,000 cards or 10,000 lines, and anything that is not JSON Canvas.</summary>
    public static CanvasDocument ReadPreview(string path)
    {
        byte[] bytes = SafeFiles.ReadBounded(path, MaxPreviewBytes);
        JsonNode? root;
        try { root = JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (JsonException ex) { throw new InvalidDataException("Not a JSON Canvas file.", ex); }
        if (root is not JsonObject obj) throw new InvalidDataException("Not a JSON Canvas file.");
        var doc = new CanvasDocument { Title = CanvasSession.CleanTitle(Path.GetFileNameWithoutExtension(path)) };
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        int counter = 0;
        if (obj["nodes"] is JsonArray nodes)
        {
            if (nodes.Count > CanvasArchive.MaxNodes) throw new InvalidDataException("Too many cards.");
            foreach (var item in nodes)
            {
                if (item is not JsonObject n) throw new InvalidDataException("Invalid card.");
                string raw = Str(n, "id") ?? "";
                string id = SafeId.IsMatch(raw) && !map.ContainsValue(raw) ? raw : "x" + (++counter).ToString(CultureInfo.InvariantCulture);
                while (map.ContainsValue(id)) id = "x" + (++counter).ToString(CultureInfo.InvariantCulture);
                if (!map.TryAdd(raw.Length > 0 ? raw : id + "#", id)) throw new InvalidDataException("Duplicate card ID.");
                var card = new CanvasNode
                {
                    Id = id, X = Num(n, "x"), Y = Num(n, "y"),
                    W = Math.Clamp(Num(n, "width", 240), 1, 100_000), H = Math.Clamp(Num(n, "height", 120), 1, 100_000),
                };
                string? colour = Str(n, "color");
                if (colour is not null && Colour.IsMatch(colour)) card.Color = colour;
                switch (Str(n, "type"))
                {
                    case "group":
                        card.Kind = "group"; card.Label = Clip(Str(n, "label"), 200);
                        break;
                    case "file":
                        card.Kind = "text"; card.Text = "📄 " + Clip(Str(n, "file") ?? "", 1000) + Clip(Str(n, "subpath"), 100);
                        break;
                    case "link":
                        card.Kind = "text"; card.Text = "🔗 " + Clip(Str(n, "url") ?? "", 1000);
                        break;
                    default:
                        card.Kind = "text"; card.Text = Clip(Str(n, "text") ?? "", 20_000);
                        break;
                }
                doc.Nodes.Add(card);
            }
        }
        if (obj["edges"] is JsonArray edges)
        {
            if (edges.Count > CanvasArchive.MaxEdges) throw new InvalidDataException("Too many lines.");
            foreach (var item in edges)
            {
                if (item is not JsonObject e) throw new InvalidDataException("Invalid line.");
                if (!map.TryGetValue(Str(e, "fromNode") ?? "", out var from) || !map.TryGetValue(Str(e, "toNode") ?? "", out var to) || from == to) continue;
                bool start = Str(e, "fromEnd") == "arrow", end = Str(e, "toEnd") != "none";
                doc.Edges.Add(new CanvasEdge
                {
                    Id = "e" + (doc.Edges.Count + 1).ToString(CultureInfo.InvariantCulture), From = from, To = to,
                    Label = Clip(Str(e, "label"), 200), Arrow = start && end ? "both" : end ? "end" : "none",
                });
            }
        }
        CanvasArchive.Validate(doc);
        return doc;
    }

    private static string? Str(JsonObject o, string name) =>
        o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static double Num(JsonObject o, string name, double fallback = 0)
    {
        if (o[name] is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d)) return Math.Clamp(d, -10_000_000, 10_000_000);
        return fallback;
    }

    private static string? Clip(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;
}
