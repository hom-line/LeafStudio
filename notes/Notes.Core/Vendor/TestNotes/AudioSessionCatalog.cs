using System.Text.Json;

namespace TestNotes.DocumentCore;

/// <summary>ON-I2-B: read-only, document-scoped inventory of local WAV/JSON sessions.
/// Audio assets are never embedded in or copied over an existing .tnote.</summary>
public sealed class AudioSessionCatalogEntry
{
    public Guid RecordingId { get; init; }
    public Guid DocumentId { get; init; }
    public DateTimeOffset StartedUtc { get; init; }
    public long DurationMilliseconds { get; init; }
    public int InkAnchorCount { get; init; }
    public int MissingPageAnchorCount { get; init; }
    public string MetadataPath { get; init; } = "";
    public string AudioPath { get; init; } = "";
    public bool IsValid { get; init; }
    public string Status { get; init; } = "";
}

public static class AudioSessionCatalog
{
    private const int MaxSessions = 1000;
    private const int MaxJsonBytes = 4 * 1024 * 1024;

    /// <summary>Enumerates only the exact GUID-named directory of a saved document.
    /// Invalid, tampered and orphan files are reported but never executed or modified.</summary>
    public static IReadOnlyList<AudioSessionCatalogEntry> Scan(
        Guid documentId, IEnumerable<Guid>? pageIds = null, string? directoryOverride = null)
    {
        if (documentId == Guid.Empty) throw new ArgumentException("Empty document ID.",nameof(documentId));
        string dir = Path.GetFullPath(directoryOverride ?? AudioTimelineSidecarStore.DefaultDirectory(documentId));
        if (!Directory.Exists(dir)) return Array.Empty<AudioSessionCatalogEntry>();
        HashSet<Guid>? pages = pageIds is null ? null : new HashSet<Guid>(pageIds);
        var jsonFiles = Directory.EnumerateFiles(dir,"*.json",SearchOption.TopDirectoryOnly)
            .OrderBy(p=>p,StringComparer.Ordinal).Take(MaxSessions+1).ToArray();
        var waveFiles = Directory.EnumerateFiles(dir,"*.wav",SearchOption.TopDirectoryOnly)
            .OrderBy(p=>p,StringComparer.Ordinal).Take(MaxSessions+1).ToArray();
        if(jsonFiles.Length>MaxSessions || waveFiles.Length>MaxSessions)
            throw new InvalidDataException("Audio session inventory exceeds bounded limit.");
        var result = new List<AudioSessionCatalogEntry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var meta in jsonFiles)
        {
            string stem=Path.GetFileNameWithoutExtension(meta);
            names.Add(stem);
            string wave=Path.Combine(dir,stem+".wav");
            Guid id = Guid.TryParseExact(stem,"N",out var parsed) ? parsed : Guid.Empty;
            try
            {
                if(id==Guid.Empty || new FileInfo(meta).Length>MaxJsonBytes)
                    throw new InvalidDataException("Invalid recording metadata filename or size.");
                var session=AudioTimelineSidecarStore.Load(meta); // WAV format + SHA-256 verified
                if(session.DocumentId!=documentId || session.RecordingId!=id)
                    throw new InvalidDataException("Audio recording/document identity mismatch.");
                int dangling=pages is null?0:session.InkAnchors.Count(a=>!pages.Contains(a.PageId));
                result.Add(new AudioSessionCatalogEntry {
                    RecordingId=id, DocumentId=documentId, StartedUtc=session.StartedUtc,
                    DurationMilliseconds=session.DurationMilliseconds, InkAnchorCount=session.InkAnchors.Count,
                    MissingPageAnchorCount=dangling, MetadataPath=meta, AudioPath=wave,
                    IsValid=true, Status=dangling>0?"有效，但有已刪除頁面的舊錨點":"已驗證 WAV / JSON / SHA-256"
                });
            }
            catch(Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                result.Add(new AudioSessionCatalogEntry {
                    RecordingId=id,DocumentId=documentId,MetadataPath=meta,AudioPath=wave,
                    IsValid=false,Status="不可使用："+ex.GetType().Name
                });
            }
        }
        foreach(var wave in waveFiles)
        {
            string stem=Path.GetFileNameWithoutExtension(wave);
            if(names.Contains(stem)) continue;
            Guid id=Guid.TryParseExact(stem,"N",out var parsed)?parsed:Guid.Empty;
            result.Add(new AudioSessionCatalogEntry {
                RecordingId=id,DocumentId=documentId,AudioPath=wave,IsValid=false,
                Status="孤立 WAV：缺少 JSON，不可作為已驗證錄音"
            });
        }
        return result.OrderByDescending(x=>x.StartedUtc).ThenBy(x=>x.MetadataPath,StringComparer.Ordinal).ToArray();
    }
}
