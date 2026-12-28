using System.Buffers.Binary;
using System.Text;
using Leaf.Contracts;
using Leaf.Tools;

namespace Leaf.Workspace.Tests;

internal static partial class Program
{
    private static Result<AudioFacts> ProbeAudio(byte[] bytes, string extension)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        return AudioImport.Probe(stream, extension);
    }

    private static void RefuseAudio(byte[] bytes, string extension, string detail, string what) =>
        Code(LeafErrors.ArtifactFormat, ProbeAudio(bytes, extension), what, detail);

    private static void WS87AudioWav()
    {
        var expected = new AudioFacts("wav", "audio/wav", 2500, 16000, 1, false);
        Eq(expected, Ok(ProbeAudio(AudioWave(), ".WAV"), "PCM"), "PCM facts");
        Eq(expected, Ok(ProbeAudio(AudioWave(dataFirst: true), ".wav"), "data before fmt"), "reordered WAV facts");
        Eq(expected, Ok(ProbeAudio(AudioWave(withList: true), ".wav"), "odd LIST"), "padded WAV facts");
        Eq(expected with { Estimated = true },
            Ok(ProbeAudio(AudioWave(dataSize: uint.MaxValue), ".wav"), "unknown data size"), "sentinel WAV facts");
        Eq(expected with { Estimated = true },
            Ok(ProbeAudio(AudioWave(dataSize: 0), ".wav"), "zero data size"), "zero-sized WAV facts");
        RefuseAudio(AudioWave(dataSize: 80002), ".wav", "truncated", "oversized data chunk");
        RefuseAudio(AudioWave(encoding: 2), ".wav", "not_audio", "ADPCM");
        byte[] rf64 = AudioWave();
        "RF64"u8.CopyTo(rf64);
        RefuseAudio(rf64, ".wav", "not_audio", "RF64");
    }

    private static void WS88AudioMp3()
    {
        var expected = new AudioFacts("mp3", "audio/mpeg", 2612, 44100, 2, true);
        foreach (bool tagged in new[] { false, true })
        {
            AudioFacts facts = Ok(ProbeAudio(AudioMp3(tagged: tagged), ".mp3"), "CBR frames");
            True(Math.Abs(facts.DurationMs - expected.DurationMs) <= 30, "CBR duration");
            Eq(expected, facts with { DurationMs = expected.DurationMs }, "CBR facts");
        }

        foreach (string marker in new[] { "Xing", "Info", "VBRI" })
        {
            var exact = expected with { Estimated = false };
            Eq(exact, Ok(ProbeAudio(AudioMp3(marker: marker), ".mp3"), marker), "frame count facts");
            Eq(exact with { DurationMs = 26 },
                Ok(ProbeAudio(AudioMp3(marker: marker, frames: 1), ".mp3"), "one frame with " + marker),
                "single frame facts");
        }

        RefuseAudio(AudioMp3(frames: 1), ".mp3", "not_audio", "only one frame without a count");
        byte[] emptyTag = new byte[1200];
        "ID3"u8.CopyTo(emptyTag);
        RefuseAudio(emptyTag, ".mp3", "not_audio", "ID3 without frames");
        emptyTag[6] = 1;
        RefuseAudio(emptyTag, ".mp3", "truncated", "ID3 extends past EOF");
        Eq(new AudioFacts("mp3", "audio/mpeg", 2600, 22050, 1, true),
            Ok(ProbeAudio(AudioMp3(mpeg2: true), ".mp3"), "MPEG-2 mono"), "MPEG-2 facts");
    }

    private static void WS89AudioM4aFlac()
    {
        var expected = new AudioFacts("m4a", "audio/mp4", 10000, 44100, 2, false);
        Eq(expected, Ok(ProbeAudio(AudioM4a(), ".m4a"), "mvhd v0"), "M4A facts");
        Eq(expected, Ok(ProbeAudio(AudioM4a(version1: true), ".m4a"), "mvhd v1"), "version 1 facts");
        Eq(expected, Ok(ProbeAudio(AudioM4a(afterMedia: true), ".m4a"), "moov after extended mdat"), "late moov facts");
        RefuseAudio(AudioM4a(video: true), ".m4a", "video", "video track");
        RefuseAudio(AudioM4a(codec: "drms"), ".m4a", "encrypted", "DRM track");
        RefuseAudio(AudioM4a(codec: "enca"), ".m4a", "encrypted", "encrypted track");
        RefuseAudio(AudioM4a(version1: true, duration: ulong.MaxValue), ".m4a", "too_long", "huge movie duration");
        byte[] oversized = AudioM4a();
        BinaryPrimitives.WriteUInt32BigEndian(oversized.AsSpan(20), uint.MaxValue);
        RefuseAudio(oversized, ".m4a", "truncated", "oversized moov");

        Eq(new AudioFacts("flac", "audio/flac", 10000, 48000, 2, false),
            Ok(ProbeAudio(AudioFlac(), ".flac"), "STREAMINFO"), "FLAC facts");
        RefuseAudio(AudioFlac(blockType: 1), ".flac", "not_audio", "first block is not STREAMINFO");
        RefuseAudio(AudioFlac(samples: 0), ".flac", "not_audio", "unknown total samples");
    }

    private static void WS90AudioRefused()
    {
        RefuseAudio(AudioWave(), ".mp3", "mismatch", "WAV under MP3 extension");
        RefuseAudio(AudioMp3(), ".m4a", "mismatch", "MP3 under M4A extension");
        RefuseAudio(AudioM4a(), ".flac", "mismatch", "M4A under FLAC extension");
        RefuseAudio(AudioFlac(), ".wav", "mismatch", "FLAC under WAV extension");
        RefuseAudio(AudioWave(), ".ogg", "not_audio", "unsupported extension");
        RefuseAudio([137, 80, 78, 71, 13, 10, 26, 10], ".wav", "not_audio", "PNG under WAV extension");
        RefuseAudio([], ".wav", "truncated", "empty stream");

        using var huge = new AudioHeaderStream([], AudioImport.MaxFileBytes + 1);
        Code(LeafErrors.ArtifactFormat, AudioImport.Probe(huge, ".wav"), "oversized stream", "too_large");
        const uint payload = 25 * 60 * 60 * 4000;
        using var longWave = new AudioHeaderStream(AudioWave(dataSize: payload, physicalSize: 0,
            sampleRate: 2000, byteRate: 4000), 44L + payload);
        Code(LeafErrors.ArtifactFormat, AudioImport.Probe(longWave, ".wav"), "25-hour WAV", "too_long");
        using var nonSeekable = new AudioHeaderStream(AudioWave(), 80044, seekable: false);
        Code(LeafErrors.FieldType, AudioImport.Probe(nonSeekable, ".wav"), "non-seekable", "stream");
        Code(LeafErrors.FieldMissing, AudioImport.Probe(null!, ".wav"), "missing stream", "stream");
        using var shortRead = new AudioHeaderStream(AudioFlac()[..20], 42);
        Code(LeafErrors.ArtifactFormat, AudioImport.Probe(shortRead, ".flac"), "short read", "truncated");

        string source = File.ReadAllText(Path.Combine(_repo, "app", "Leaf.Tools", "AudioImport.cs"));
        string[] forbidden = ["File.", "Directory.", "FileStream", "Process", "Http", "Socket", "Thread(",
            "Task.Run", "Timer", "http:", "https:", "ReadAllBytes", "ToArray()"];
        foreach (string text in forbidden)
            True(!source.Contains(text, StringComparison.Ordinal), "AudioImport source contains " + text);
    }

    private sealed class AudioHeaderStream(byte[] header, long length, bool seekable = true)
        : MemoryStream(header, writable: false)
    {
        public override long Length => length;
        public override bool CanSeek => seekable;
    }

    private static byte[] AudioWave(bool dataFirst = false, bool withList = false, ushort encoding = 1,
        uint dataSize = 80000, int physicalSize = 80000, uint sampleRate = 16000, uint byteRate = 32000)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, Encoding.ASCII);
        writer.Write("RIFF"u8);
        writer.Write(36u + (dataSize == uint.MaxValue ? (uint)physicalSize : Math.Max(dataSize, (uint)physicalSize))
            + (withList ? 12u : 0u));
        writer.Write("WAVE"u8);
        if (withList)
        {
            writer.Write("LIST"u8);
            writer.Write(3u);
            writer.Write(new byte[4]); // Three payload bytes and one pad byte.
        }
        if (dataFirst) WriteData();
        writer.Write("fmt "u8);
        writer.Write(16u);
        writer.Write(encoding);
        writer.Write((ushort)1);
        writer.Write(sampleRate);
        writer.Write(byteRate);
        writer.Write((ushort)2);
        writer.Write((ushort)16);
        if (!dataFirst) WriteData();
        return bytes.ToArray();

        void WriteData()
        {
            writer.Write("data"u8);
            writer.Write(dataSize);
            writer.Write(new byte[physicalSize]);
        }
    }

    private static byte[] AudioMp3(bool tagged = false, string? marker = null, int frames = 100, bool mpeg2 = false)
    {
        const int id3Size = 25; // Header, five syncsafe payload bytes, footer.
        int start = tagged ? id3Size : 0;
        int frameSize = mpeg2 ? 208 : 417;
        byte[] data = new byte[start + frameSize * frames + (tagged ? 128 : 0)];
        if (tagged)
        {
            "ID3"u8.CopyTo(data);
            data[3] = 4;
            data[5] = 0x10;
            data[9] = 5;
            "3DI"u8.CopyTo(data.AsSpan(15));
            data.AsSpan(3, 7).CopyTo(data.AsSpan(18));
            "TAG"u8.CopyTo(data.AsSpan(data.Length - 128));
        }

        uint header = mpeg2 ? 0xfff380c0u : 0xfffb9000u;
        for (int i = 0; i < frames; i++)
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(start + i * frameSize), header);

        if (marker is not null)
        {
            Span<byte> fields = data.AsSpan(start + 36);
            Encoding.ASCII.GetBytes(marker.AsSpan(), fields);
            if (marker == "VBRI")
            {
                BinaryPrimitives.WriteUInt16BigEndian(fields[4..], 1);
                BinaryPrimitives.WriteUInt32BigEndian(fields[14..], (uint)frames);
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(fields[4..], 1);
                BinaryPrimitives.WriteUInt32BigEndian(fields[8..], (uint)frames);
            }
        }
        return data;
    }

    private static byte[] AudioBox(string type, params byte[][] payloads)
    {
        var box = new byte[8 + payloads.Sum(payload => payload.Length)];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Encoding.ASCII.GetBytes(type.AsSpan(), box.AsSpan(4, 4));
        int offset = 8;
        foreach (byte[] payload in payloads)
        {
            payload.CopyTo(box, offset);
            offset += payload.Length;
        }
        return box;
    }

    private static byte[] AudioM4a(bool version1 = false, bool afterMedia = false, bool video = false,
        string codec = "mp4a", ulong duration = 441000)
    {
        byte[] ftyp = AudioBox("ftyp", "M4A "u8.ToArray(), new byte[4], "isom"u8.ToArray());
        byte[] movieHeader = new byte[version1 ? 32 : 20];
        if (version1)
        {
            movieHeader[0] = 1;
            BinaryPrimitives.WriteUInt32BigEndian(movieHeader.AsSpan(20), 44100);
            BinaryPrimitives.WriteUInt64BigEndian(movieHeader.AsSpan(24), duration);
        }
        else
        {
            BinaryPrimitives.WriteUInt32BigEndian(movieHeader.AsSpan(12), 44100);
            BinaryPrimitives.WriteUInt32BigEndian(movieHeader.AsSpan(16), (uint)duration);
        }

        byte[] sampleEntry = new byte[28];
        BinaryPrimitives.WriteUInt16BigEndian(sampleEntry.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt16BigEndian(sampleEntry.AsSpan(16), 2);
        BinaryPrimitives.WriteUInt16BigEndian(sampleEntry.AsSpan(18), 16);
        BinaryPrimitives.WriteUInt32BigEndian(sampleEntry.AsSpan(24), 44100u << 16);
        byte[] entries = new byte[8];
        entries[7] = 1;
        byte[] description = AudioBox("stsd", entries, AudioBox(codec, sampleEntry));
        byte[] audio = AudioBox("trak", AudioBox("mdia", AudioBox("hdlr", new byte[8], "soun"u8.ToArray()),
            AudioBox("minf", AudioBox("stbl", description))));
        byte[] movie = video
            ? AudioBox("moov", AudioBox("mvhd", movieHeader), audio,
                AudioBox("trak", AudioBox("mdia", AudioBox("hdlr", new byte[8], "vide"u8.ToArray()))))
            : AudioBox("moov", AudioBox("mvhd", movieHeader), audio);
        if (!afterMedia) return [..ftyp, ..movie];
        byte[] media = new byte[48];
        BinaryPrimitives.WriteUInt32BigEndian(media, 1);
        "mdat"u8.CopyTo(media.AsSpan(4));
        BinaryPrimitives.WriteUInt64BigEndian(media.AsSpan(8), (ulong)media.Length);
        return [..ftyp, ..media, ..movie];
    }

    private static byte[] AudioFlac(byte blockType = 0, ulong samples = 480000)
    {
        byte[] data = new byte[42];
        "fLaC"u8.CopyTo(data);
        data[4] = (byte)(0x80 | blockType);
        data[7] = 34;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(8), 4096);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(10), 4096);
        BinaryPrimitives.WriteUInt64BigEndian(data.AsSpan(18), (48000UL << 44) | (1UL << 41) | (15UL << 36) | samples);
        return data;
    }
}
