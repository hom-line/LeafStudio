using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Audio;

/// <summary>Leaf-owned import receipts, scoped to the note and the SHA-256 of the kept WAV.</summary>
internal sealed class KeptAudioImports(string metadata, string audioDirectory, Guid documentId)
{
    private sealed record Receipt(string Sha256, Guid RecordingId, [property: JsonRequired] bool Completed);

    private readonly string _root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(metadata))!, "audio_kept_imports");
    private string NoteDirectory => Path.Combine(_root, documentId.ToString("N"));
    public bool HasWarning { get; private set; }

    public void ResetWarning() => HasWarning = false;

    public bool IsImported(string source)
    {
        string hash = SafeFiles.Sha256Hex(source);
        try { return WasPublished(ReadReceipt(ReceiptPath(hash), hash)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            HasWarning = true;
            return false;
        }
    }

    /// <returns>The new WAV path, or null when the same bytes have already been imported.</returns>
    public string? Import(string source)
    {
        // Hold a read-only handle without write/delete sharing across hashing and publication.
        using var wave = File.OpenRead(source);
        string hash = Convert.ToHexString(SHA256.HashData(wave));
        string path = ReceiptPath(hash);
        using var mutex = new Mutex(false, "Leaf.KeptAudio." + SafeFiles.Sha256Hex(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        try { mutex.WaitOne(); }
        catch (AbandonedMutexException) { } // Recheck the pending receipt after an interrupted import.
        try
        {
            Receipt? prior;
            try { prior = ReadReceipt(path, hash); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                throw new KeptImportReceiptException(path, ex);
            }
            if (WasPublished(prior)) return null;

            long duration = AudioTimelineSidecarStore.ValidateWave(source);
            var receipt = new Receipt(hash, Guid.NewGuid(), false);
            WriteReceipt(path, receipt);
            string output = AudioTimelineSidecarStore.Publish(new AudioTimelineRecording
            {
                DocumentId = documentId, RecordingId = receipt.RecordingId, StartedUtc = DateTimeOffset.UtcNow,
                DurationMilliseconds = duration, SampleRate = 16000, Channels = 1, BitsPerSample = 16,
            }, source, audioDirectory);
            WriteReceipt(path, receipt with { Completed = true });
            return output;
        }
        finally { mutex.ReleaseMutex(); }
    }

    private string ReceiptPath(string hash) => Path.Combine(NoteDirectory, hash + ".json");

    private Receipt? ReadReceipt(string path, string hash)
    {
        try
        {
            foreach (string dir in new[] { _root, NoteDirectory })
            {
                var attributes = File.GetAttributes(dir);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new IOException("Kept import receipt directory is not a plain directory.");
            }
            if (SafeFiles.IsReparsePoint(path)) throw new IOException("Kept import receipt is a link.");
            using var read = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (read.Length > 1024) throw new InvalidDataException("Oversized kept import receipt.");
            var receipt = JsonSerializer.Deserialize<Receipt>(read);
            return receipt is { } && receipt.RecordingId != Guid.Empty && receipt.Sha256 == hash
                ? receipt : throw new InvalidDataException("Invalid kept import receipt.");
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (JsonException ex) { throw new InvalidDataException("Invalid kept import receipt.", ex); }
    }

    private bool WasPublished(Receipt? receipt)
    {
        if (receipt is null) return false;
        if (receipt.Completed) return true;
        // If the app stopped between publication and receipt completion, recover from the verified sidecar.
        string path = Path.Combine(audioDirectory, receipt.RecordingId.ToString("N") + ".json");
        try
        {
            var recording = AudioTimelineSidecarStore.Load(path);
            return recording.DocumentId == documentId && recording.RecordingId == receipt.RecordingId &&
                string.Equals(recording.AudioSha256, receipt.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or InvalidDataException or JsonException) { return false; }
    }

    private static void WriteReceipt(string path, Receipt receipt) =>
        SafeFiles.WriteAtomic(path, stream => JsonSerializer.Serialize(stream, receipt));
}

/// <summary>The receipt could not be checked before importing a kept recording.</summary>
public sealed class KeptImportReceiptException(string receiptPath, Exception inner)
    : IOException("The kept recording's import receipt is damaged or unreadable: " + receiptPath, inner)
{
    public string ReceiptPath { get; } = receiptPath;
}
