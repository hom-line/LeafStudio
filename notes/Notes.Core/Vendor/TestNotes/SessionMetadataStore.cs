using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TestNotes.D4B.Core;

public sealed class SessionMetadataStore
{
    private readonly string _metadataRoot;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = false,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    // This MUST be an isolated metadata directory, never the WAV/JSON recording Sidecar scan directory.
    public SessionMetadataStore(string metadataRoot)
    {
        if (string.IsNullOrWhiteSpace(metadataRoot)) throw new ArgumentException("Metadata root required.");
        _metadataRoot = Path.GetFullPath(metadataRoot);
    }

    public string FilePath(string documentId)
    {
        if (string.IsNullOrWhiteSpace(documentId)) throw new ArgumentException("DocumentId required.");
        var hex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(documentId)));
        return Path.Combine(_metadataRoot, hex + ".json");
    }

    public MetadataLoadResult Load(string documentId)
    {
        string path = FilePath(documentId);
        if (!File.Exists(path)) return new(new DocumentUiMetadata { DocumentId = documentId }, null, false, null);
        var json = File.ReadAllText(path, Encoding.UTF8);
        string rev = Fingerprint(json);
        try
        {
            var data = JsonSerializer.Deserialize<DocumentUiMetadata>(json, JsonOptions)
                ?? throw new InvalidDataException("Null metadata.");
            if (data.SchemaVersion != 1 || data.DocumentId != documentId ||
                !Enum.IsDefined(data.SortMode) || data.Renames is null ||
                (data.SelectedRecordingId is { Length: 0 }) ||
                data.Renames.Any(p => string.IsNullOrWhiteSpace(p.Key) ||
                    !StringComparer.Ordinal.Equals(SessionCatalog.ValidateDisplayName(p.Value), p.Value)))
                throw new InvalidDataException("Metadata schema, identity or name invalid.");
            return new(data, rev, false, null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            // Do not rewrite or migrate a corrupt metadata file. Fail closed for persistence.
            return new(new DocumentUiMetadata { DocumentId = documentId }, rev, true,
                "UI metadata is damaged or incompatible. Read-only fallback; original file was preserved.");
        }
    }

    public string Save(DocumentUiMetadata data, string? expectedRevision)
    {
        if (data is null || string.IsNullOrWhiteSpace(data.DocumentId) || data.SchemaVersion != 1 ||
            !Enum.IsDefined(data.SortMode) || data.Renames is null)
            throw new InvalidDataException("Invalid UI metadata.");
        foreach (var (id, name) in data.Renames)
            if (string.IsNullOrWhiteSpace(id) ||
                !StringComparer.Ordinal.Equals(SessionCatalog.ValidateDisplayName(name), name))
                throw new InvalidDataException("Invalid recording display name.");

        var target = FilePath(data.DocumentId);
        // Only the dedicated metadata directory is created. The recording root is not touched.
        Directory.CreateDirectory(_metadataRoot);
        // Cross-process advisory lock around revision check + atomic replacement.
        // Lock file stays in the isolated UI metadata directory, never in audio Sidecar root.
        using var locked = new FileStream(target + ".lock", FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        var existing = File.Exists(target) ? File.ReadAllText(target, Encoding.UTF8) : null;
        if (!StringComparer.Ordinal.Equals(existing is null ? null : Fingerprint(existing), expectedRevision))
            throw new IOException("UI metadata changed since it was loaded; reload instead of overwriting.");
        var json = JsonSerializer.Serialize(data, JsonOptions);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            if (existing is null)
                File.Move(temp, target);
            else
                File.Replace(temp, target, target + ".bak", ignoreMetadataErrors: true);
            return Fingerprint(json);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static string Fingerprint(string value) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
