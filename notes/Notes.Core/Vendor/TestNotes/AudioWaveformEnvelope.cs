using System.Buffers.Binary;
using System.Text;

namespace TestNotes.DocumentCore;

/// <summary>Read-only bounded peak-envelope from actual PCM WAV bytes.
/// 64 KiB streaming reads: never buffers the full recording in memory.</summary>
public sealed class AudioWaveformEnvelope
{
    public const long MaxWavBytes = AudioTimelineSidecarStore.MaxWaveBytes;
    public IReadOnlyList<float> Peaks { get; }
    public int SampleRate { get; }
    public int Channels { get; }
    public long DurationMilliseconds { get; }

    private AudioWaveformEnvelope(float[] peaks, int sampleRate, int channels, long duration)
    { Peaks = Array.AsReadOnly(peaks); SampleRate = sampleRate; Channels = channels; DurationMilliseconds = duration; }

    public static AudioWaveformEnvelope Load(string path, int bins = 256)
    {
        if (bins < 16 || bins > 1024) throw new ArgumentOutOfRangeException(nameof(bins));
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, options: FileOptions.SequentialScan);
        if (fs.Length < 44 || fs.Length > MaxWavBytes)
            throw new InvalidDataException("Waveform source exceeds bounded WAV limits.");
        using var rd = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);
        if (!rd.ReadBytes(4).AsSpan().SequenceEqual("RIFF"u8))
            throw new InvalidDataException("Not a RIFF file.");
        uint riffSize = rd.ReadUInt32();
        if (!rd.ReadBytes(4).AsSpan().SequenceEqual("WAVE"u8) ||
            riffSize < 36 || (long)riffSize + 8 > fs.Length)
            throw new InvalidDataException("Invalid WAVE header length.");
        long riffEnd = (long)riffSize + 8;
        int channels = 0, rate = 0, blockAlign = 0;
        long dataPos = -1, dataLength = -1;
        bool seenFmt = false;
        while (fs.Position + 8 <= riffEnd)
        {
            byte[] id = rd.ReadBytes(4);
            uint size = rd.ReadUInt32();
            long end = checked(fs.Position + size);
            long padEnd = checked(end + (size & 1));
            if (end > riffEnd || padEnd > riffEnd)
                throw new InvalidDataException("Invalid WAV chunk length or padding.");
            if (id.AsSpan().SequenceEqual("fmt "u8))
            {
                if (seenFmt || size < 16) throw new InvalidDataException("Invalid WAV format chunk.");
                seenFmt = true;
                ushort format = rd.ReadUInt16();
                channels = rd.ReadUInt16();
                rate = rd.ReadInt32();
                int byteRate = rd.ReadInt32();
                blockAlign = rd.ReadUInt16();
                int bits = rd.ReadUInt16();
                if (format != 1 || (channels != 1 && channels != 2) || rate < 8000 || rate > 192000 ||
                    bits != 16 || blockAlign != channels * 2 || byteRate != rate * blockAlign)
                    throw new NotSupportedException("Only standard 16-bit PCM mono/stereo WAV can display a waveform.");
            }
            else if (id.AsSpan().SequenceEqual("data"u8))
            {
                if (dataPos >= 0) throw new InvalidDataException("Duplicate WAV data chunk.");
                dataPos = fs.Position;
                dataLength = size;
            }
            fs.Position = padEnd;
        }
        if (!seenFmt || channels == 0 || dataPos < 0 || dataLength <= 0 ||
            dataLength % blockAlign != 0 || fs.Position != riffEnd)
            throw new InvalidDataException("Missing or incomplete audio samples.");
        long sampleFrames = dataLength / blockAlign;
        float[] peaks = new float[bins];
        fs.Position = dataPos;
        byte[] buffer = new byte[64 * 1024];
        long framesRead = 0;
        long remaining = dataLength;
        while (remaining > 0)
        {
            int count = (int)Math.Min(remaining, buffer.Length - (buffer.Length % blockAlign));
            fs.ReadExactly(buffer.AsSpan(0, count));
            for (int offset = 0; offset < count; offset += blockAlign)
            {
                int maxAbs = 0;
                for (int channel = 0; channel < channels; channel++)
                {
                    short sample = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(offset + channel * 2, 2));
                    maxAbs = Math.Max(maxAbs, Math.Abs((int)sample));
                }
                int bucket = (int)Math.Min(bins - 1, framesRead * bins / sampleFrames);
                peaks[bucket] = Math.Max(peaks[bucket], maxAbs / 32768f);
                framesRead++;
            }
            remaining -= count;
        }
        return new AudioWaveformEnvelope(peaks, rate, channels, sampleFrames * 1000 / rate);
    }
}
