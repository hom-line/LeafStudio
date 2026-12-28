using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TestNotes.DocumentCore;

/// <summary>R5-D1: non-destructive operations on existing test_notes PCM WAV format.
/// Intentionally DOES NOT transcode arbitrary MP3/AAC or edit the original sidecar.</summary>
public static class AdvancedAudioOperations
{
    private const int BytesPerMillisecond = 32; // 16000 Hz * 16-bit mono
    private const int MaxSegmentMinutes = 90;

    public static string ImportCompatibleWave(string externalWav, Guid documentId, string sessionDirectory)
    {
        if (documentId == Guid.Empty) throw new ArgumentException("Invalid document identity.");
        if (string.IsNullOrWhiteSpace(externalWav) || string.IsNullOrWhiteSpace(sessionDirectory))
            throw new ArgumentException("Paths required.");
        string source = Path.GetFullPath(externalWav);
        string outputDir = Path.GetFullPath(sessionDirectory);
        if (!File.Exists(source)) throw new FileNotFoundException("WAV not found.", source);
        if (Path.GetDirectoryName(source)!.Equals(outputDir, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Cannot reimport an existing recording from its own storage directory.");
        long duration = AudioTimelineSidecarStore.ValidateWave(source);
        if (duration <= 0 || duration > MaxSegmentMinutes * 60L * 1000)
            throw new InvalidDataException("Unsupported audio duration.");
        string digest = HashFile(source);
        var recording = new AudioTimelineRecording {
            DocumentId = documentId, RecordingId = Guid.NewGuid(), StartedUtc = DateTimeOffset.UtcNow,
            DurationMilliseconds = duration, PausedMilliseconds = 0,
            SampleRate = 16000, Channels = 1, BitsPerSample = 16
        };
        string published = AudioTimelineSidecarStore.Publish(recording, source, outputDir);
        // A changed original source is not acceptable even when Publish completed.
        // Do not pretend the imported recording is verified in that case.
        if (HashFile(source) != digest)
            throw new InvalidDataException("External WAV changed during import; published session requires manual inspection.");
        return published;
    }

    public static AudioClipReceipt ExportVerifiedClip(string metadataPath, Guid documentId,
        long beginMs, long endMs, string destinationWav)
    {
        if (documentId == Guid.Empty || string.IsNullOrWhiteSpace(destinationWav))
            throw new ArgumentException("Valid document and output required.");
        string metadata = Path.GetFullPath(metadataPath);
        AudioTimelineRecording recording = AudioTimelineSidecarStore.Load(metadata);
        if (recording.DocumentId != documentId)
            throw new InvalidDataException("Cross-document audio export rejected.");
        if (beginMs < 0 || endMs <= beginMs || endMs > recording.DurationMilliseconds)
            throw new InvalidDataException("Invalid clip interval.");
        string source = Path.Combine(Path.GetDirectoryName(metadata)!, recording.RecordingId.ToString("N") + ".wav");
        string output = Path.GetFullPath(destinationWav);
        if (!output.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ||
            source.Equals(output, StringComparison.OrdinalIgnoreCase) ||
            Path.GetDirectoryName(source)!.Equals(Path.GetDirectoryName(output), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Clip output must be a separate WAV outside the original recording directory.");
        if (File.Exists(output) || File.Exists(output + ".clip.json"))
            throw new IOException("Refusing to overwrite an existing clip or receipt.");
        string sourceHash = HashFile(source);
        if (!sourceHash.Equals(recording.AudioSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Source WAV changed after metadata verification.");
        // The original WAV may contain non-audio RIFF chunks; find its actual data start.
        (long start, long size) = FindPcmPayload(source);
        long offset = checked(beginMs * BytesPerMillisecond);
        long clipBytes = checked((endMs - beginMs) * BytesPerMillisecond);
        if (offset + clipBytes > size || clipBytes > uint.MaxValue - 36)
            throw new InvalidDataException("Clip interval exceeds PCM payload.");
        var folder = Path.GetDirectoryName(output)!;
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        string tmp = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".wav.tmp");
        string receiptTmp = tmp + ".json";
        bool movedWav = false;
        try
        {
            using (var read = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                       65536, FileOptions.SequentialScan))
            using (var write = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       65536, FileOptions.WriteThrough))
            using (var bw = new BinaryWriter(write, Encoding.ASCII, leaveOpen: true))
            {
                bw.Write("RIFF"u8); bw.Write(checked((uint)(36 + clipBytes))); bw.Write("WAVE"u8);
                bw.Write("fmt "u8); bw.Write(16u); bw.Write((ushort)1); bw.Write((ushort)1);
                bw.Write(16000u); bw.Write(32000u); bw.Write((ushort)2); bw.Write((ushort)16);
                bw.Write("data"u8); bw.Write(checked((uint)clipBytes));
                read.Position = checked(start + offset);
                byte[] buffer = new byte[65536];
                long remaining = clipBytes;
                while (remaining > 0)
                {
                    int n = read.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (n == 0) throw new EndOfStreamException("Source ended during clip export.");
                    write.Write(buffer, 0, n);
                    remaining -= n;
                }
                write.Flush(true);
            }
            if (AudioTimelineSidecarStore.ValidateWave(tmp) != endMs - beginMs)
                throw new InvalidDataException("Clip verification failed.");
            if (HashFile(source) != sourceHash) throw new InvalidDataException("Original WAV changed during export.");
            var receipt = new AudioClipReceipt(1, documentId, recording.RecordingId,
                beginMs, endMs, sourceHash, HashFile(tmp), DateTimeOffset.UtcNow);
            File.WriteAllText(receiptTmp, JsonSerializer.Serialize(receipt), new UTF8Encoding(false));
            using (var f = new FileStream(receiptTmp, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) f.Flush(true);
            // No overwrite. If receipt commit fails, remove only the newly published clip.
            File.Move(tmp, output);
            movedWav = true;
            File.Move(receiptTmp, output + ".clip.json");
            return receipt;
        }
        catch
        {
            if (movedWav && File.Exists(output)) File.Delete(output);
            throw;
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
            if (File.Exists(receiptTmp)) File.Delete(receiptTmp);
        }
    }

    private static (long DataStart, long Size) FindPcmPayload(string filename)
    {
        using var f = File.OpenRead(filename);
        using var br = new BinaryReader(f, Encoding.ASCII, leaveOpen:true);
        if (!br.ReadBytes(4).AsSpan().SequenceEqual("RIFF"u8)) throw new InvalidDataException("Not RIFF.");
        uint declared = br.ReadUInt32();
        if (!br.ReadBytes(4).AsSpan().SequenceEqual("WAVE"u8)) throw new InvalidDataException("Not WAVE.");
        long riffEnd = checked((long)declared + 8);
        if (riffEnd > f.Length) throw new InvalidDataException("Truncated RIFF.");
        while (f.Position + 8 <= riffEnd)
        {
            var tag = br.ReadBytes(4);
            uint size = br.ReadUInt32();
            long start = f.Position;
            long end = checked(start + size + (size & 1));
            if (end > riffEnd) throw new InvalidDataException("Invalid WAV chunk.");
            if (tag.AsSpan().SequenceEqual("data"u8)) return (start, size);
            f.Position = end;
        }
        throw new InvalidDataException("Missing PCM data.");
    }

    public static string HashFile(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

public sealed record AudioClipReceipt(int FormatVersion, Guid DocumentId, Guid RecordingId,
    long BeginMs, long EndMs, string SourceSha256, string ClipSha256, DateTimeOffset ExportedUtc);
