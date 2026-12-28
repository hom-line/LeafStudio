using System.Buffers.Binary;
using Leaf.Contracts;

namespace Leaf.Tools;

public sealed record AudioFacts(string Format, string MediaType, long DurationMs, int SampleRate, int Channels, bool Estimated);

public static class AudioImport
{
    public const long MaxFileBytes = 500L << 20;
    public const long MaxDurationMs = 24L * 60 * 60 * 1000;
    public static readonly IReadOnlyList<string> Extensions = [".wav", ".mp3", ".m4a", ".flac"];

    private const int WaveHeaderLimit = 1 << 20;
    private const int Mp3SearchLimit = 64 << 10;
    private const int MovieLimit = 16 << 20;

    private sealed class Refused(string detail) : Exception(detail) { }

    public static Result<AudioFacts> Probe(Stream stream, string extension)
    {
        if (stream is null) return Result<AudioFacts>.Fail(LeafErrors.FieldMissing, "stream");
        if (!stream.CanSeek || !stream.CanRead) return Result<AudioFacts>.Fail(LeafErrors.FieldType, "stream");
        if (!Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) return Reject("not_audio");

        try
        {
            long length = stream.Length;
            if (length > MaxFileBytes) return Reject("too_large");
            if (length == 0) return Reject("truncated");

            Span<byte> prefix = stackalloc byte[12];
            prefix = prefix[..(int)Math.Min(length, prefix.Length)];
            ReadAt(stream, 0, prefix);
            AudioFacts facts;
            if (prefix.StartsWith("RIFF"u8) && prefix.Length == 12 && prefix[8..].SequenceEqual("WAVE"u8))
            {
                RequireExtension(extension, ".wav");
                facts = ReadWave(stream, length);
            }
            else if (prefix.StartsWith("fLaC"u8))
            {
                RequireExtension(extension, ".flac");
                facts = ReadFlac(stream, length);
            }
            else if (prefix.Length >= 8 && prefix[4..8].SequenceEqual("ftyp"u8))
            {
                Box fileType = ReadBox(stream, 0, length);
                ReadFileType(stream, fileType);
                RequireExtension(extension, ".m4a");
                facts = ReadMovie(stream, fileType.End, length);
            }
            else
            {
                if (prefix.StartsWith("RF64"u8)) return Reject("not_audio");
                facts = ReadMp3(stream, length, prefix.StartsWith("ID3"u8), extension);
            }

            if (facts.DurationMs > MaxDurationMs) return Reject("too_long");
            if (facts.DurationMs <= 0 || facts.SampleRate is < 1 or > 768000 || facts.Channels is < 1 or > 32)
                return Reject("not_audio");
            return Result<AudioFacts>.Success(facts);
        }
        catch (EndOfStreamException) { return Reject("truncated"); }
        catch (Refused e) { return Reject(e.Message); }
    }

    private static Result<AudioFacts> Reject(string detail) => Result<AudioFacts>.Fail(LeafErrors.ArtifactFormat, detail);

    private static void RequireExtension(string extension, string expected)
    {
        if (!string.Equals(extension, expected, StringComparison.OrdinalIgnoreCase)) throw new Refused("mismatch");
    }

    private static void ReadAt(Stream stream, long offset, Span<byte> destination)
    {
        stream.Seek(offset, SeekOrigin.Begin);
        stream.ReadExactly(destination);
    }

    private static AudioFacts ReadWave(Stream stream, long length)
    {
        Span<byte> chunk = stackalloc byte[8];
        Span<byte> format = stackalloc byte[16];
        Span<byte> sub = stackalloc byte[2];
        long offset = 12;
        long dataSize = -1;
        uint byteRate = 0;
        uint sampleRate = 0;
        int channels = 0;
        bool estimated = false;
        for (int count = 0; count < 256 && offset < length && offset + chunk.Length <= WaveHeaderLimit; count++)
        {
            if (length - offset < chunk.Length) throw new Refused("truncated");
            ReadAt(stream, offset, chunk);
            long payload = offset + chunk.Length;
            long size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            bool isData = chunk[..4].SequenceEqual("data"u8);
            bool unknownSize = isData && (size == 0 || size == uint.MaxValue);
            long padded = size + (size & 1);
            if (!unknownSize && padded > length - payload)
            {
                // S6.19 agy review: some tools leave out the last chunk's pad byte
                if (size != length - payload) throw new Refused("truncated");
                padded = size;
            }

            if (isData && dataSize < 0)
            {
                estimated = unknownSize;
                dataSize = unknownSize ? length - payload : size;
            }
            else if (chunk[..4].SequenceEqual("fmt "u8) && byteRate == 0)
            {
                if (size < format.Length || payload + format.Length > WaveHeaderLimit) throw new Refused("not_audio");
                ReadAt(stream, payload, format);
                int encoding = BinaryPrimitives.ReadUInt16LittleEndian(format);
                if (encoding is not (1 or 3 or 0xfffe)) throw new Refused("not_audio");
                if (encoding == 0xfffe)
                {
                    // S6.19 agy review: WAVE_FORMAT_EXTENSIBLE names its format in SubFormat (PCM 1 or float 3)
                    if (size < 40 || payload + 40 > WaveHeaderLimit) throw new Refused("not_audio");
                    ReadAt(stream, payload + 24, sub);
                    if (BinaryPrimitives.ReadUInt16LittleEndian(sub) is not (1 or 3)) throw new Refused("not_audio");
                }
                channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
                sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(format[4..]);
                byteRate = BinaryPrimitives.ReadUInt32LittleEndian(format[8..]);
                if (byteRate == 0 || sampleRate is < 1 or > 768000) throw new Refused("not_audio");
            }
            if (byteRate != 0 && dataSize >= 0)
                return new("wav", "audio/wav", dataSize * 1000 / byteRate, (int)sampleRate, channels, estimated);

            // A zero-sized data chunk can be followed by fmt; a sentinel of all ones consumes the remainder.
            if (unknownSize && size == uint.MaxValue) break;
            offset = payload + padded;
        }
        throw new Refused("not_audio");
    }

    private static AudioFacts ReadFlac(Stream stream, long length)
    {
        Span<byte> block = stackalloc byte[4];
        if (length < 8) throw new Refused("truncated");
        ReadAt(stream, 4, block);
        if ((block[0] & 127) != 0 || (Be32(block) & 0xffffff) != 34)
            throw new Refused("not_audio");
        if (length < 42) throw new Refused("truncated");
        Span<byte> streamInfo = stackalloc byte[34];
        ReadAt(stream, 8, streamInfo);
        ulong fields = BinaryPrimitives.ReadUInt64BigEndian(streamInfo[10..]);
        int rate = (int)(fields >> 44);
        int channels = (int)((fields >> 41) & 7) + 1;
        long samples = (long)(fields & 0xfffffffffUL);
        if (rate == 0) throw new Refused("not_audio");
        return new("flac", "audio/flac", samples * 1000 / rate, rate, channels, false);
    }

    private static readonly int[] Mpeg1Bitrates = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    private static readonly int[] Mpeg2Bitrates = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
    private static readonly int[] Mpeg1Rates = [44100, 48000, 32000];

    private readonly record struct Frame(int Version, int Rate, int Channels, int Bitrate, int Size, int Samples, bool HasCrc);

    private static bool TryFrame(ReadOnlySpan<byte> bytes, out Frame frame)
    {
        frame = default;
        uint header = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        int version = (int)(header >> 19) & 3;
        int bitrateIndex = (int)(header >> 12) & 15;
        int rateIndex = (int)(header >> 10) & 3;
        if ((header >> 21) != 0x7ff || version == 1 || ((header >> 17) & 3) != 1 ||
            bitrateIndex is 0 or 15 || rateIndex == 3) return false;

        bool mpeg1 = version == 3;
        int rate = Mpeg1Rates[rateIndex] / (mpeg1 ? 1 : version == 2 ? 2 : 4);
        int bitrate = (mpeg1 ? Mpeg1Bitrates : Mpeg2Bitrates)[bitrateIndex];
        int size = (mpeg1 ? 144000 : 72000) * bitrate / rate + (int)((header >> 9) & 1);
        int channels = ((header >> 6) & 3) == 3 ? 1 : 2;
        frame = new(version, rate, channels, bitrate, size, mpeg1 ? 1152 : 576, (header & 0x10000) == 0);
        return true;
    }

    private static AudioFacts ReadMp3(Stream stream, long length, bool hasId3, string extension)
    {
        long start = 0;
        if (hasId3)
        {
            Span<byte> tag = stackalloc byte[10];
            ReadAt(stream, 0, tag);
            foreach (byte sizeByte in tag[6..])
            {
                if (sizeByte >= 128) throw new Refused("not_audio");
                start = (start << 7) | sizeByte;
            }
            start += (tag[5] & 0x10) != 0 ? 20 : 10;
            if (start > length) throw new Refused("truncated");
        }

        // Search in small blocks with three bytes of overlap for headers crossing a block boundary.
        Span<byte> window = stackalloc byte[4096 + 3];
        Span<byte> nextHeader = stackalloc byte[4];
        long searchEnd = Math.Min(start + Mp3SearchLimit, length - 3);
        long audioEnd = length;
        if (length - start >= 128)
        {
            Span<byte> tag = stackalloc byte[3];
            ReadAt(stream, length - 128, tag);
            if (tag.SequenceEqual("TAG"u8)) audioEnd -= 128;
        }

        for (long offset = start; offset < searchEnd; offset += 4096)
        {
            int candidates = (int)Math.Min(4096, searchEnd - offset);
            ReadAt(stream, offset, window[..(candidates + 3)]);
            for (int i = 0; i < candidates; i++)
            {
                if (!TryFrame(window[i..], out Frame frame)) continue;
                long first = offset + i;
                long next = first + frame.Size;
                if (next > audioEnd) continue;

                uint? frames;
                if (audioEnd - next >= 4)
                {
                    ReadAt(stream, next, nextHeader);
                    if (!TryFrame(nextHeader, out Frame second) || second.Version != frame.Version ||
                        second.Rate != frame.Rate) continue;
                    frames = ReadFrameCount(stream, first, frame);
                }
                else
                {
                    if (next != audioEnd) continue;
                    frames = ReadFrameCount(stream, first, frame);
                    if (frames is null) continue;
                }

                RequireExtension(extension, ".mp3");
                long ms = frames is uint count
                    ? (long)count * frame.Samples * 1000 / frame.Rate
                    : (audioEnd - first) * 8 / frame.Bitrate;
                return new("mp3", "audio/mpeg", ms, frame.Rate, frame.Channels, frames is null);
            }
        }
        throw new Refused("not_audio");
    }

    private static uint? ReadFrameCount(Stream stream, long start, Frame frame)
    {
        int sideInfo = frame.Version == 3
            ? (frame.Channels == 1 ? 17 : 32)
            : (frame.Channels == 1 ? 9 : 17);
        int xingOffset = 4 + (frame.HasCrc ? 2 : 0) + sideInfo;
        Span<byte> header = stackalloc byte[18];
        if (frame.Size >= xingOffset + 12)
        {
            ReadAt(stream, start + xingOffset, header[..12]);
            if ((header[..4].SequenceEqual("Xing"u8) || header[..4].SequenceEqual("Info"u8)) &&
                (BinaryPrimitives.ReadUInt32BigEndian(header[4..]) & 1) != 0)
                return BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
        }
        const int vbriOffset = 4 + 32;
        if (frame.Size >= vbriOffset + header.Length)
        {
            ReadAt(stream, start + vbriOffset, header);
            if (header[..4].SequenceEqual("VBRI"u8)) return BinaryPrimitives.ReadUInt32BigEndian(header[14..]);
        }
        return null;
    }

    private readonly record struct Box(uint Type, long Payload, long End)
    {
        public long PayloadSize => End - Payload;
    }

    private const uint Moov = 0x6d6f6f76;
    private const uint Mvhd = 0x6d766864;
    private const uint Trak = 0x7472616b;
    private const uint Mdia = 0x6d646961;
    private const uint Hdlr = 0x68646c72;
    private const uint Minf = 0x6d696e66;
    private const uint Stbl = 0x7374626c;
    private const uint Stsd = 0x73747364;

    private static Box ReadBox(Stream stream, long offset, long end)
    {
        Span<byte> header = stackalloc byte[8];
        long remaining = end - offset;
        if (remaining < 8) throw new Refused("truncated");
        ReadAt(stream, offset, header);
        ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
        uint type = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        int headerSize = 8;
        if (size == 1)
        {
            headerSize = 16;
            if (remaining < headerSize) throw new Refused("truncated");
            ReadAt(stream, offset + 8, header);
            size = BinaryPrimitives.ReadUInt64BigEndian(header);
        }
        else if (size == 0) size = (ulong)remaining;

        if (size < (ulong)headerSize) throw new Refused("not_audio");
        if (size > (ulong)remaining) throw new Refused("truncated");
        return new(type, offset + headerSize, offset + (long)size);
    }

    private static void ReadFileType(Stream stream, Box box)
    {
        if (box.PayloadSize < 8 || box.PayloadSize % 4 != 0 || box.PayloadSize > FileTypeLimit)
            throw new Refused("not_audio");

        Span<byte> brands = stackalloc byte[4096];
        stream.Seek(box.Payload, SeekOrigin.Begin);
        for (long offset = 0; offset < box.PayloadSize; offset += brands.Length)
        {
            int size = (int)Math.Min(brands.Length, box.PayloadSize - offset);
            stream.ReadExactly(brands[..size]);
            for (int i = 0; i < size; i += 4)
            {
                if (offset + i == 4) continue; // Minor version.
                if (Be32(brands[i..]) is 0x4d344120 or 0x4d344220 or 0x6d703432 or
                    0x69736f6d or 0x6d703431 or 0x69736f32) return;
            }
        }
        throw new Refused("not_audio");
    }

    private static AudioFacts ReadMovie(Stream stream, long offset, long length)
    {
        // The file type box counts toward the top-level limit.
        for (int count = 1; count < 1024 && offset < length; count++)
        {
            Box box = ReadBox(stream, offset, length);
            if (box.Type == Moov)
            {
                if (box.PayloadSize > MovieLimit) throw new Refused("not_audio");
                return ReadMovieHeader(stream, box);
            }
            offset = box.End;
        }
        throw new Refused("truncated");
    }

    /// <summary>S6.19 agy review: at most this many boxes in one box, and this big a file type box.</summary>
    private const int ChildLimit = 4096, FileTypeLimit = 64 << 10, SampleEntryLimit = 16;

    private static IEnumerable<Box> Children(Stream stream, Box parent)
    {
        int count = 0;
        for (long offset = parent.Payload; offset < parent.End;)
        {
            if (++count > ChildLimit) throw new Refused("not_audio");
            Box child = ReadBox(stream, offset, parent.End);
            yield return child;
            offset = child.End;
        }
    }

    private static Box? Child(Stream stream, Box parent, uint type)
    {
        foreach (Box child in Children(stream, parent))
            if (child.Type == type) return child;
        return null;
    }

    private static AudioFacts ReadMovieHeader(Stream stream, Box movie)
    {
        Box? movieHeader = null;
        var sounds = new List<Box>();
        Span<byte> handler = stackalloc byte[4];
        foreach (Box child in Children(stream, movie))
        {
            if (child.Type == Mvhd) movieHeader ??= child;
            if (child.Type != Trak || Child(stream, child, Mdia) is not Box media ||
                Child(stream, media, Hdlr) is not Box handlerBox) continue;

            ReadPayload(stream, handlerBox, 8, handler);
            if (handler.SequenceEqual("vide"u8) || handler.SequenceEqual("auxv"u8)) throw new Refused("video");
            if (handler.SequenceEqual("soun"u8)) sounds.Add(media);
        }

        if (movieHeader is not Box header || sounds.Count == 0) throw new Refused("not_audio");
        long duration = ReadMovieDuration(stream, header);
        AudioFacts? first = null;
        foreach (Box sound in sounds)
        {
            AudioFacts facts = ReadSound(stream, sound, duration);
            first ??= facts;
        }
        return first!;
    }

    private static AudioFacts ReadSound(Stream stream, Box audio, long duration)
    {
        if (Child(stream, audio, Minf) is not Box info || Child(stream, info, Stbl) is not Box table ||
            Child(stream, table, Stsd) is not Box description) throw new Refused("not_audio");

        Span<byte> count = stackalloc byte[4];
        ReadPayload(stream, description, 4, count);
        uint entries = Be32(count);
        if (entries == 0 || entries > SampleEntryLimit) throw new Refused("not_audio");
        Box? first = null;
        long offset = description.Payload + 8;
        for (uint i = 0; i < entries; i++)
        {
            Box entry = ReadBox(stream, offset, description.End);
            if (entry.Type is 0x64726d73 or 0x656e6361) throw new Refused("encrypted"); // drms, enca
            if (entry.Type is not (0x6d703461 or 0x616c6163)) throw new Refused("not_audio"); // mp4a, alac
            first ??= entry;
            offset = entry.End;
        }

        Span<byte> sample = stackalloc byte[12];
        ReadPayload(stream, first!.Value, 16, sample);
        int channels = BinaryPrimitives.ReadUInt16BigEndian(sample);
        int rate = (int)(Be32(sample[8..]) >> 16);
        if (rate is < 1 or > 768000 || channels is < 1 or > 32) throw new Refused("not_audio");
        return new("m4a", "audio/mp4", duration, rate, channels, false);
    }

    private static long ReadMovieDuration(Stream stream, Box header)
    {
        Span<byte> fields = stackalloc byte[12];
        ReadPayload(stream, header, 0, fields[..1]);
        ulong duration;
        uint scale;
        switch (fields[0])
        {
            case 0:
                ReadPayload(stream, header, 12, fields[..8]);
                scale = Be32(fields);
                duration = Be32(fields[4..]);
                if (duration == uint.MaxValue) throw new Refused("not_audio");   // S6.19 agy review: length not known
                break;
            case 1:
                ReadPayload(stream, header, 20, fields);
                scale = Be32(fields);
                duration = BinaryPrimitives.ReadUInt64BigEndian(fields[4..]);
                break;
            default:
                throw new Refused("not_audio");
        }

        if (scale == 0) throw new Refused("not_audio");
        // Divide before multiplying so even an unsigned 64-bit duration is safe.
        ulong seconds = duration / scale;
        if (seconds > (ulong)(MaxDurationMs / 1000)) throw new Refused("too_long");
        return (long)(seconds * 1000 + duration % scale * 1000 / scale);
    }

    private static void ReadPayload(Stream stream, Box box, int offset, Span<byte> bytes)
    {
        if (box.PayloadSize < offset + bytes.Length) throw new Refused("truncated");
        ReadAt(stream, box.Payload + offset, bytes);
    }

    private static uint Be32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);
}
