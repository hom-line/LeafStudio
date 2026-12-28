using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace TestNotes.DocumentCore;

/// <summary>Original .tnote ZIP+JSON container. No Samsung format compatibility.</summary>
/// <summary>Stages available for deterministic pre-commit failure injection.</summary>
public enum NoteArchiveSaveStage { TemporaryWritten, TemporaryVerified, BeforeCommit }

public static class NoteArchive
{
    private const int MaxJsonBytes = 4 * 1024 * 1024;
    private const int MaxAssetBytes = 16 * 1024 * 1024;
    private const long MaxTotalBytes = 64L * 1024 * 1024;
    private const int MaxEntries = 257;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = false
    };

    public static void Save(NoteDocument document, string path, IReadOnlyDictionary<string,byte[]>? assets = null,
        Action<NoteArchiveSaveStage>? preCommitObserver = null, string? backupPath = null)
    {
        DocumentValidator.Validate(document);
        ValidatePath(path);
        assets ??= new Dictionary<string,byte[]>();
        var referenced = GetReferencedAssets(document);
        if (referenced.Count > MaxEntries-1) throw new InvalidDataException("Too many assets.");
        if (!referenced.SetEquals(assets.Keys)) throw new InvalidDataException("Asset dictionary must match document references.");
        long total = 0;
        foreach (var kv in assets)
        {
            DocumentValidator.AssetId(kv.Key);
            if (kv.Value is null || kv.Value.Length > MaxAssetBytes) throw new InvalidDataException("Asset too large.");
            var hash = Convert.ToHexString(SHA256.HashData(kv.Value)).ToLowerInvariant();
            if (hash != kv.Key) throw new InvalidDataException("Asset content hash mismatch.");
            total += kv.Value.Length;
        }
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(document,JsonOptions);
        if (json.Length > MaxJsonBytes || total + json.Length > MaxTotalBytes) throw new InvalidDataException("Document exceeds size limits.");
        var full = Path.GetFullPath(path);
        var parent = Path.GetDirectoryName(full) ?? throw new ArgumentException("No parent directory",nameof(path));
        Directory.CreateDirectory(parent);
        var tmp = Path.Combine(parent,$".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                using (var zip = new ZipArchive(stream,ZipArchiveMode.Create,leaveOpen:true))
                {
                    Write(zip,"document.json",json);
                    foreach (var kv in assets.OrderBy(x=>x.Key,StringComparer.Ordinal))
                        Write(zip,"assets/" + kv.Key,kv.Value);
                }
                stream.Flush(flushToDisk:true);
            }
            preCommitObserver?.Invoke(NoteArchiveSaveStage.TemporaryWritten);
            // Verify the exact temporary archive before touching an existing document.
            var verified = LoadArchive(tmp);
            byte[] reserialized = JsonSerializer.SerializeToUtf8Bytes(verified.Document, JsonOptions);
            if (!json.AsSpan().SequenceEqual(reserialized) || verified.Assets.Count != assets.Count)
                throw new InvalidDataException("Temporary archive verification failed.");
            preCommitObserver?.Invoke(NoteArchiveSaveStage.TemporaryVerified);
            preCommitObserver?.Invoke(NoteArchiveSaveStage.BeforeCommit);
            // On the same volume, Windows File.Replace replaces the destination
            // atomically and creates a backup of the previous complete version.
            // If unsupported, fail closed: NEVER fall back to copy-then-overwrite.
            // A new file uses non-overwriting Move to prevent accidental races.
            if (File.Exists(full)) File.Replace(tmp, full, backupPath ?? (full + ".bak"));
            else File.Move(tmp, full);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public static LoadedNote Load(string path)
    {
        ValidatePath(path);
        return LoadArchive(path);
    }

    /// <summary>Read a prior verified replacement backup; never overwrites a note.</summary>
    public static LoadedNote LoadBackup(string path)
    {
        ValidatePath(path);
        return LoadArchive(Path.GetFullPath(path) + ".bak");
    }

    private static LoadedNote LoadArchive(string path)
    {
        using var file = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if (file.Length>MaxTotalBytes + 8L*1024*1024) throw new InvalidDataException("Archive too large.");
        using var zip=new ZipArchive(file,ZipArchiveMode.Read);
        if (zip.Entries.Count<1 || zip.Entries.Count>MaxEntries) throw new InvalidDataException("Invalid entry count.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        long total=0; byte[]? json=null;
        var assets = new Dictionary<string,byte[]>(StringComparer.Ordinal);
        foreach(var entry in zip.Entries)
        {
            if (!seen.Add(entry.FullName)) throw new InvalidDataException("Duplicate ZIP entry.");
            bool isDocument=entry.FullName=="document.json";
            if (!isDocument && (!entry.FullName.StartsWith("assets/",StringComparison.Ordinal)
                || entry.FullName.Length!="assets/".Length+64))
                throw new InvalidDataException("Unknown or unsafe ZIP entry.");
            if (!isDocument) DocumentValidator.AssetId(entry.FullName["assets/".Length..]);
            long sizeLimit=isDocument?MaxJsonBytes:MaxAssetBytes;
            if (entry.Length>sizeLimit) throw new InvalidDataException("Entry exceeds limit.");
            total+=entry.Length;
            if(total>MaxTotalBytes)throw new InvalidDataException("Expanded archive exceeds limit.");
            using var es=entry.Open();
            using var ms=new MemoryStream();
            byte[] buf=new byte[81920];int n;
            while((n=es.Read(buf,0,buf.Length))>0)
            {
                if(ms.Length+n>sizeLimit)throw new InvalidDataException("Expanded entry too large.");
                ms.Write(buf,0,n);
            }
            byte[] contents=ms.ToArray();
            if(contents.LongLength!=entry.Length)throw new InvalidDataException("Truncated ZIP entry.");
            if(isDocument)json=contents;
            else
            {
                var id=entry.FullName["assets/".Length..];
                if(Convert.ToHexString(SHA256.HashData(contents)).ToLowerInvariant()!=id)
                    throw new InvalidDataException("Asset hash mismatch.");
                assets.Add(id,contents);
            }
        }
        if(json is null)throw new InvalidDataException("Missing document.json.");
        NoteDocument doc;
        try { doc=JsonSerializer.Deserialize<NoteDocument>(json,JsonOptions)
               ?? throw new InvalidDataException("Null document."); }
        catch(JsonException ex) { throw new InvalidDataException("Invalid document JSON.",ex); }
        DocumentValidator.Validate(doc);
        if(!GetReferencedAssets(doc).SetEquals(assets.Keys))throw new InvalidDataException("Missing or extra packaged asset.");
        return new LoadedNote {Document=doc,Assets=assets};
    }
    private static HashSet<string> GetReferencedAssets(NoteDocument doc)
    {
        var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in doc.Pages)
            if (page.PdfBackground is not null) ids.Add(page.PdfBackground.AssetId);
        foreach(var e in doc.Pages.SelectMany(p=>p.Layers).SelectMany(l=>l.Elements))
        {
            if(e is ImageElement image)ids.Add(image.AssetId);
            if(e is PdfPageReferenceElement pdf)ids.Add(pdf.AssetId);
        }
        return ids;
    }
    private static void Write(ZipArchive zip,string name,byte[] contents)
    {
        var entry=zip.CreateEntry(name,CompressionLevel.Fastest);
        using var stream=entry.Open();stream.Write(contents,0,contents.Length);
    }
    private static void ValidatePath(string path)
    {
        if(string.IsNullOrWhiteSpace(path) || !string.Equals(Path.GetExtension(path),".tnote",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .tnote path",nameof(path));
    }
}
