using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TestNotes.D4C.PhysicalQuarantine;

public sealed record QuarantineTransactionJournal(int SchemaVersion, string DocumentId,
    string RecordingId, string Phase, DateTimeOffset UpdatedUtc, string WaveHashSha256,
    string SidecarHashSha256, long WaveBytes, long SidecarBytes);

public sealed record QuarantineRecoveryReport(string RecordingId, string State,
    int PendingCount, string Detail);

/// <summary>
/// D4-C3: explicit, fail-closed recovery of a D4-C2 COPY-only transaction.
/// Never deletes/moves the live WAV/JSON or .tnote. Does not automatically
/// commit unverified or ambiguous staging content on application startup.
/// </summary>
public sealed partial class PhysicalQuarantineService
{
    private static readonly string[] AcceptedPhases={"PREPARING","COPIED","READY_TO_COMMIT"};

    private FileStream AcquireTransactionLock(string id)
    {
        Canonical(id);
        var path=Path.Combine(DocPath,id+".transaction.lock");
        NoLinks(path);
        // Shared persistent lock file is NOT deleted: no deletion/replacement race.
        return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }

    private static void WriteJournal(string stage,QuarantineTransactionJournal journal)
    {
        // Journal is kept inside the prepared directory so directory rename
        // carries it into the final snapshot atomically with the receipt.
        var file=Path.Combine(stage,"transaction.json");
        var tmp=file+".tmp-"+Guid.NewGuid().ToString("N");
        var bytes=new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(journal,
            new JsonSerializerOptions {WriteIndented=true}));
        using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        File.Move(tmp,file,true);
    }

    private static QuarantineTransactionJournal? ReadJournal(string stage)
    {
        var file=Path.Combine(stage,"transaction.json");
        NoLinks(file);
        if(!File.Exists(file)) return null; // legacy D4-C2 stage, still strictly verified
        QuarantineTransactionJournal item;
        try { item=JsonSerializer.Deserialize<QuarantineTransactionJournal>(File.ReadAllText(file,Encoding.UTF8))
            ?? throw new InvalidDataException("Empty journal."); }
        catch(JsonException e) {throw new InvalidDataException("Corrupt transaction journal.",e);}
        return item;
    }

    private string[] PendingPaths(string id)
    {
        Canonical(id);
        if(!Directory.Exists(DocPath)) return Array.Empty<string>();
        NoLinks(DocPath);
        return Directory.EnumerateDirectories(DocPath,id+".preparing-*")
            .OrderBy(x=>x,StringComparer.Ordinal).ToArray();
    }

    private QuarantineReceipt CheckPrepared(string id,string stage,bool verifyOriginal)
    {
        NoLinks(stage);
        if(Path.GetDirectoryName(Path.GetFullPath(stage))!=Path.GetFullPath(DocPath))
            throw new InvalidDataException("Unexpected prepared directory parent.");
        var basename=Path.GetFileName(stage);
        if(!basename.StartsWith(id+".preparing-",StringComparison.Ordinal))
            throw new InvalidDataException("Foreign prepared directory.");
        var suffix=basename[(id.Length+".preparing-".Length)..];
        if(!Guid.TryParseExact(suffix,"N",out _))
            throw new InvalidDataException("Invalid prepared directory identifier.");
        var data=Path.Combine(stage,"receipt.json");
        var wav=Path.Combine(stage,"asset.wav");
        var meta=Path.Combine(stage,"asset.json");
        NoLinks(data);NoLinks(wav);NoLinks(meta);
        if(!File.Exists(data)||!File.Exists(wav)||!File.Exists(meta))
            throw new InvalidDataException("Staged copy is incomplete; evidence retained.");
        QuarantineReceipt receipt;
        try { receipt=JsonSerializer.Deserialize<QuarantineReceipt>(File.ReadAllText(data,Encoding.UTF8))
                 ?? throw new InvalidDataException("Empty staged receipt."); }
        catch(JsonException e) {throw new InvalidDataException("Damaged staged receipt.",e);}
        if(receipt.SchemaVersion!=1||receipt.Phase!="VERIFIED_COPY"||
           receipt.DocumentId!=_documentId||receipt.RecordingId!=id||
           receipt.CapturedUtc==default||receipt.WaveBytes<=0||receipt.SidecarBytes<=0||
           receipt.WaveBytes>MaxWaveBytes||receipt.SidecarBytes>MaxSidecarBytes||
           receipt.WaveHashSha256?.Length!=64||receipt.SidecarHashSha256?.Length!=64)
            throw new InvalidDataException("Staged receipt does not match document/recording.");
        var journal=ReadJournal(stage);
        if(journal!=null && (journal.SchemaVersion!=1 || journal.DocumentId!=_documentId ||
            journal.RecordingId!=id || !AcceptedPhases.Contains(journal.Phase) ||
            journal.UpdatedUtc==default ||journal.WaveHashSha256!=receipt.WaveHashSha256||
            journal.SidecarHashSha256!=receipt.SidecarHashSha256||
            journal.WaveBytes!=receipt.WaveBytes||journal.SidecarBytes!=receipt.SidecarBytes))
            throw new InvalidDataException("Staged journal conflicts with receipt.");
        if(BoundedLength(wav,MaxWaveBytes)!=receipt.WaveBytes ||
           BoundedLength(meta,MaxSidecarBytes)!=receipt.SidecarBytes ||
           HashFile(wav)!=receipt.WaveHashSha256 || HashFile(meta)!=receipt.SidecarHashSha256)
            throw new InvalidDataException("Prepared WAV/JSON contents differ from receipt.");
        if(verifyOriginal)
        {
            RequireRecycled(id);
            var original=RequireOriginal(id);
            var liveWav=Path.GetFullPath(original.AudioPath);
            var liveJson=Path.GetFullPath(original.SidecarPath);
            if(BoundedLength(liveWav,MaxWaveBytes)!=receipt.WaveBytes||
               BoundedLength(liveJson,MaxSidecarBytes)!=receipt.SidecarBytes||
               HashFile(liveWav)!=receipt.WaveHashSha256||
               HashFile(liveJson)!=receipt.SidecarHashSha256)
                throw new InvalidDataException("Original asset changed after preparation.");
        }
        return receipt;
    }

    /// <summary>Nonmutating inspection. An unreadable/ambiguous stage is *blocked*, never discarded.</summary>
    public QuarantineRecoveryReport InspectInterrupted(string recordingId)
    {
        Canonical(recordingId);
        var pending=PendingPaths(recordingId);
        if(pending.Length>1)
            return new(recordingId,"BLOCKED_AMBIGUOUS",pending.Length,"Multiple prepared copies; manual review required.");
        if(Directory.Exists(FinalDirectory(recordingId)))
        {
            try {VerifySnapshot(recordingId);
                return new(recordingId,"COMMITTED",pending.Length,
                    pending.Length==0?"Verified final snapshot.":"Committed snapshot plus stale prepared copy; retain evidence.");}
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException)
            {return new(recordingId,"BLOCKED_FINAL",pending.Length,e.Message);}
        }
        if(pending.Length==0)return new(recordingId,"NONE",0,"No interrupted transaction.");
        try {CheckPrepared(recordingId,pending[0],verifyOriginal:false);
            return new(recordingId,"READY_FOR_MANUAL_RECOVERY",1,"Verified prepared assets; original is checked again before commit.");}
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException)
        {return new(recordingId,"BLOCKED_INCOMPLETE",1,e.Message);}
    }

    /// <summary>
    /// Explicit user-authorized replay. Requires stable D4-A identity, recycled
    /// marker, unchanged originals, verified prepared assets and exclusive lock.
    /// A valid already-committed snapshot is returned idempotently.
    /// </summary>
    public QuarantineReceipt RecoverInterrupted(string recordingId)
    {
        Canonical(recordingId);
        if(!_mayMutate()) throw new InvalidOperationException("Stop recording/playback before recovery.");
        Directory.CreateDirectory(DocPath); NoLinks(DocPath);
        using var transactionLock=AcquireTransactionLock(recordingId);
        var pending=PendingPaths(recordingId);
        if(pending.Length>1)throw new InvalidDataException("Ambiguous incomplete transactions: refuse replay.");
        var final=FinalDirectory(recordingId);
        if(Directory.Exists(final))
        {
            if(pending.Length>0)throw new InvalidDataException("Final and pending states conflict; retain both.");
            RequireRecycled(recordingId);
            var valid=VerifySnapshot(recordingId);
            var live=RequireOriginal(recordingId);
            if(HashFile(live.AudioPath)!=valid.WaveHashSha256 ||
               HashFile(live.SidecarPath)!=valid.SidecarHashSha256)
                throw new InvalidDataException("Original changed since snapshot was committed.");
            return valid;
        }
        if(pending.Length!=1)throw new FileNotFoundException("No prepared transaction to recover.");
        RequireRecycled(recordingId);
        var receipt=CheckPrepared(recordingId,pending[0],verifyOriginal:true);
        // No files are overwritten. Directory.Move is atomic on this volume.
        Directory.Move(pending[0],final);
        return VerifySnapshot(recordingId);
    }
}
