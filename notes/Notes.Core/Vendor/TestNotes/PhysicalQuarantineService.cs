using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TestNotes.D4C.Core;

namespace TestNotes.D4C.PhysicalQuarantine;

/// <summary>Only a verified D4-A gateway may furnish real session paths. The caller must
/// recheck DocumentId, RecordingId, the WAV digest and the original sidecar on each call.</summary>
public interface IVerifiedQuarantineAssetSource
{
    string DocumentId { get; }
    VerifiedQuarantineAsset ResolveVerified(string recordingId);
}

public sealed record VerifiedQuarantineAsset(string DocumentId, string RecordingId,
    string AudioPath, string SidecarPath);
public sealed record QuarantineReceipt(int SchemaVersion, string DocumentId, string RecordingId,
    string WaveHashSha256, string SidecarHashSha256, long WaveBytes, long SidecarBytes,
    DateTimeOffset CapturedUtc, string Phase);

/// <summary>
/// D4-C2, deliberately non-destructive physical quarantine COPY. A validated copy of WAV and
/// JSON is preserved in independent local storage. The live files stay untouched. D4-C3 will
/// separately address crash recovery and any real source movement/restore transactions.
/// This is not secure deletion, migration, or a substitute for D4-A revalidation.
/// </summary>
public sealed partial class PhysicalQuarantineService
{
    private const long MaxWaveBytes = 4L * 1024 * 1024 * 1024; // bounded to 4 GiB
    private const long MaxSidecarBytes = 4L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly IVerifiedQuarantineAssetSource _source;
    private readonly SessionRecycleStore _recycle;
    private readonly Func<bool> _mayMutate;
    private readonly string _root;
    private readonly string _documentId;

    public PhysicalQuarantineService(IVerifiedQuarantineAssetSource source, string recycleMetadataRoot,
        string physicalQuarantineRoot, Func<bool> mayMutate)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _mayMutate = mayMutate ?? throw new ArgumentNullException(nameof(mayMutate));
        _documentId = Canonical(source.DocumentId);
        _recycle = new SessionRecycleStore(recycleMetadataRoot);
        _root = Path.GetFullPath(physicalQuarantineRoot ?? throw new ArgumentNullException(nameof(physicalQuarantineRoot)));
        var recycleRoot = Path.GetFullPath(recycleMetadataRoot);
        if (Under(_root,recycleRoot) || Under(recycleRoot,_root) || _root == recycleRoot)
            throw new InvalidDataException("Quarantine storage must be separate from logical recycle state.");
    }

    private static string Canonical(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var parsed) || parsed == Guid.Empty ||
            id != parsed.ToString("N")) throw new InvalidDataException("Canonical identity required.");
        return id;
    }
    private static bool Under(string child, string parent) =>
        child.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);

    private string DocPath => Path.Combine(_root, Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(_documentId))));
    private string FinalDirectory(string recordingId) => Path.Combine(DocPath, Canonical(recordingId));
    private static void NoLinks(string path)
    {
        var cur = Path.GetFullPath(path);
        while (cur != null && (File.Exists(cur) || Directory.Exists(cur)))
        {
            if ((File.GetAttributes(cur) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Reparse-point or symlink in recording storage refused.");
            var parent = Path.GetDirectoryName(cur);
            if (string.IsNullOrEmpty(parent) || parent == cur) break;
            cur = parent;
        }
    }
    private static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    private static long BoundedLength(string path, long max)
    {
        var size = new FileInfo(path).Length;
        if (size <= 0 || size > max) throw new InvalidDataException("Recording source file outside bounded size.");
        return size;
    }
    private VerifiedQuarantineAsset RequireOriginal(string id)
    {
        Canonical(id);
        if (_source.DocumentId != _documentId) throw new InvalidDataException("Document changed during transaction.");
        var asset = _source.ResolveVerified(id);
        if (asset.DocumentId != _documentId || asset.RecordingId != id)
            throw new InvalidDataException("D4-A returned another recording or document.");
        if (string.IsNullOrEmpty(asset.AudioPath) || string.IsNullOrEmpty(asset.SidecarPath))
            throw new InvalidDataException("Missing original asset paths.");
        var wav = Path.GetFullPath(asset.AudioPath);
        var meta = Path.GetFullPath(asset.SidecarPath);
        if (!string.Equals(Path.GetDirectoryName(wav),Path.GetDirectoryName(meta),
            OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))
            throw new InvalidDataException("WAV and JSON are not in one verified recording directory.");
        if (Under(wav,_root) || Under(meta,_root) || Under(_root,Path.GetDirectoryName(wav)!))
            throw new InvalidDataException("Source and quarantine paths overlap.");
        if (!string.Equals(Path.GetFileName(wav),id+".wav",StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(meta),id+".json",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Recording file names do not match verified identity.");
        if (!File.Exists(wav) || !File.Exists(meta)) throw new InvalidDataException("Missing original WAV/JSON.");
        NoLinks(wav); NoLinks(meta); NoLinks(_root);
        return asset;
    }
    private void RequireRecycled(string id)
    {
        var state = _recycle.Load(_documentId);
        if (state.ReadOnly || !state.Data.Entries.ContainsKey(id))
            throw new InvalidOperationException("A valid D4-C1 recycle marker is required; damaged state refuses quarantine.");
    }
    private static void CopySync(string source,string destination)
    {
        using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read);
        using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        input.CopyTo(output);
        output.Flush(flushToDisk:true);
    }
    private static void WriteReceipt(string path, QuarantineReceipt data)
    {
        var utf8 = new UTF8Encoding(false);
        using var stream = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        var bytes = utf8.GetBytes(JsonSerializer.Serialize(data,JsonOptions));
        stream.Write(bytes);
        stream.Flush(true);
    }
    public bool HasSnapshot(string recordingId) => Directory.Exists(FinalDirectory(recordingId));
    public QuarantineReceipt VerifySnapshot(string recordingId)
    {
        var target=FinalDirectory(recordingId);
        NoLinks(target);
        if (!Directory.Exists(target)) throw new FileNotFoundException("Snapshot does not exist.");
        var path=Path.Combine(target,"receipt.json");
        if (!File.Exists(path)) throw new InvalidDataException("Snapshot receipt missing.");
        QuarantineReceipt receipt;
        try { receipt=JsonSerializer.Deserialize<QuarantineReceipt>(File.ReadAllText(path,Encoding.UTF8))
                ?? throw new InvalidDataException("Empty receipt."); }
        catch (JsonException e) { throw new InvalidDataException("Snapshot receipt damaged.",e); }
        if (receipt.SchemaVersion!=1 || receipt.Phase!="VERIFIED_COPY" ||
            receipt.DocumentId!=_documentId || receipt.RecordingId!=recordingId ||
            receipt.WaveBytes<=0 || receipt.SidecarBytes<=0 ||
            receipt.WaveBytes>MaxWaveBytes || receipt.SidecarBytes>MaxSidecarBytes ||
            receipt.CapturedUtc==default)
            throw new InvalidDataException("Snapshot receipt invalid or foreign.");
        var wav=Path.Combine(target,"asset.wav");
        var sidecar=Path.Combine(target,"asset.json");
        if (!File.Exists(wav) || !File.Exists(sidecar)) throw new InvalidDataException("Snapshot files missing.");
        NoLinks(wav);NoLinks(sidecar);
        if (BoundedLength(wav,MaxWaveBytes)!=receipt.WaveBytes ||
            BoundedLength(sidecar,MaxSidecarBytes)!=receipt.SidecarBytes ||
            HashFile(wav)!=receipt.WaveHashSha256 || HashFile(sidecar)!=receipt.SidecarHashSha256)
            throw new InvalidDataException("Snapshot contents damaged or altered.");
        return receipt;
    }
    public QuarantineReceipt Capture(string recordingId)
    {
        Canonical(recordingId);
        if (!_mayMutate()) throw new InvalidOperationException("Stop recording/playback before snapshot.");
        RequireRecycled(recordingId);
        var asset=RequireOriginal(recordingId); // D4-A SHA-256 and anchor gate before snapshot
        var wav=Path.GetFullPath(asset.AudioPath);
        var sidecar=Path.GetFullPath(asset.SidecarPath);
        var waveLength=BoundedLength(wav,MaxWaveBytes);
        var metaLength=BoundedLength(sidecar,MaxSidecarBytes);
        var wavHash=HashFile(wav);
        var sidecarHash=HashFile(sidecar);
        Directory.CreateDirectory(DocPath);
        NoLinks(DocPath);
        using var transactionLock=AcquireTransactionLock(recordingId);
        RequireRecycled(recordingId);
        RequireOriginal(recordingId);
        var dest=FinalDirectory(recordingId);
        if (Directory.Exists(dest)) throw new IOException("Snapshot already committed. Verify it instead of overwriting.");
        var debris=Directory.EnumerateDirectories(DocPath,recordingId+".preparing-*").ToArray();
        if (debris.Length>0) throw new IOException("Incomplete prior snapshot found; preserve for D4-C3 recovery.");
        var stage=Path.Combine(DocPath,recordingId+".preparing-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        // D4-C3: leave a durable, verifiable phase journal at every checkpoint.
        WriteJournal(stage, new QuarantineTransactionJournal(1,_documentId,recordingId,
            "PREPARING",DateTimeOffset.UtcNow,wavHash,sidecarHash,waveLength,metaLength));
        // On failures, preserve any partial staging directory as evidence, never delete originals.
        CopySync(wav,Path.Combine(stage,"asset.wav"));
        CopySync(sidecar,Path.Combine(stage,"asset.json"));
        if (HashFile(Path.Combine(stage,"asset.wav"))!=wavHash ||
            HashFile(Path.Combine(stage,"asset.json"))!=sidecarHash ||
            BoundedLength(Path.Combine(stage,"asset.wav"),MaxWaveBytes)!=waveLength ||
            BoundedLength(Path.Combine(stage,"asset.json"),MaxSidecarBytes)!=metaLength)
            throw new InvalidDataException("Copied WAV/JSON SHA-256 mismatch.");
        WriteJournal(stage, new QuarantineTransactionJournal(1,_documentId,recordingId,
            "COPIED",DateTimeOffset.UtcNow,wavHash,sidecarHash,waveLength,metaLength));
        // Read again after copy: refuse unstable original during the operation.
        RequireRecycled(recordingId);
        var checkedAgain=RequireOriginal(recordingId);
        if (Path.GetFullPath(checkedAgain.AudioPath)!=wav || Path.GetFullPath(checkedAgain.SidecarPath)!=sidecar ||
            HashFile(wav)!=wavHash || HashFile(sidecar)!=sidecarHash)
            throw new InvalidDataException("Original recording changed while quarantining.");
        var receipt=new QuarantineReceipt(1,_documentId,recordingId,wavHash,sidecarHash,
            waveLength,metaLength,DateTimeOffset.UtcNow,"VERIFIED_COPY");
        WriteReceipt(Path.Combine(stage,"receipt.json"),receipt);
        WriteJournal(stage,new QuarantineTransactionJournal(1,_documentId,recordingId,
            "READY_TO_COMMIT",DateTimeOffset.UtcNow,wavHash,sidecarHash,waveLength,metaLength));
        // Atomic directory rename within the same volume, only AFTER complete verification.
        Directory.Move(stage,dest);
        return VerifySnapshot(recordingId);
    }
}
