using System.Buffers.Binary;
using System.Security.Cryptography;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace;

/// <summary>S6.38 (spec _handoff/S6_38_CHAT_UPLOAD_SPEC_zh_TW.md, U1-U3 A): the pieces of a picture or a PDF Leaf Chat sends,
/// kept in one folder of Leaf Studio's own until it is saved as an artifact. One at a time for each connection (the
/// <c>owner</c>); what is not saved goes: after <see cref="IdleTime"/> without a new piece, when the connection ends, and when
/// the bridge is turned on again. What is kept is the bytes as they came; nothing here opens them with another program
/// except <c>decode</c>, the window's picture library, once, for a picture.</summary>
public sealed class ChatUploads : IDisposable
{
    public const long MaxBytes = 50L << 20;
    public const int ChunkBytes = 1 << 20, MaxSide = 8000;
    /// <summary>What a picture may hold besides its pixels (colour profile, EXIF, text): the picture library is slow to pass over a lot of it.</summary>
    public const long MaxExtraBytes = 4L << 20;
    public static readonly TimeSpan IdleTime = TimeSpan.FromMinutes(10);

    /// <summary>U1 A: the three kinds.</summary>
    public static readonly IReadOnlyList<string> Kinds = ["image/png", "image/jpeg", "application/pdf"];

    private const string Suffix = ".part";
    private readonly string _folder;
    private readonly Func<Stream, string, bool>? _decode;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Upload> _all = [];

    private sealed class Upload(Guid id, object owner, ProjectId project, string kind, long size, string sha256, string path)
    {
        public Guid Id { get; } = id;
        public object Owner { get; } = owner;
        public ProjectId Project { get; } = project;
        public string Kind { get; } = kind;
        public long Size { get; } = size;
        public string Sha256 { get; } = sha256;
        public string Path { get; } = path;
        public long Received { get; set; }
        public DateTimeOffset Last { get; set; }
        public bool Ready { get; set; }
        public bool Taken { get; set; }
        /// <summary>Its content is being checked, or saved: nothing else may use it meanwhile.</summary>
        public bool Busy { get; set; }
        public FileStream? Out { get; set; }
    }

    /// <summary>What a finished upload is.</summary>
    public sealed record Ready(Guid Id, ProjectId Project, string Kind, long Size, string Sha256);

    /// <summary>Removes what an earlier run left in <paramref name="folder"/> (only this class's own files).</summary>
    public ChatUploads(string folder, Func<Stream, string, bool>? decode = null, TimeProvider? clock = null)
    {
        (_folder, _decode, _clock) = (folder, decode, clock ?? TimeProvider.System);
        Directory.CreateDirectory(folder);
        foreach (string left in Directory.EnumerateFiles(folder, "*" + Suffix, SearchOption.TopDirectoryOnly)) Remove(left);
    }

    public string Folder => _folder;

    /// <summary>How many are kept now (tests).</summary>
    public int Count { get { lock (_gate) return _all.Count; } }

    private static readonly Failure Gone = new(LeafErrors.ArtifactState, "upload");

    public Result<Guid> Begin(object owner, ProjectId project, string kind, long size, string sha256)
    {
        if (!Kinds.Contains(kind)) return Result<Guid>.Fail(LeafErrors.ArtifactFormat, "mediaType");
        if (size <= 0 || size > MaxBytes) return Result<Guid>.Fail(LeafErrors.ArtifactTooLarge, "max " + MaxBytes);
        if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit) || sha256 != sha256.ToLowerInvariant()) return Result<Guid>.Fail(LeafErrors.FieldType, "sha256");
        lock (_gate)
        {
            Expire();
            if (_all.Values.Any(u => ReferenceEquals(u.Owner, owner))) return Result<Guid>.Fail(LeafErrors.TaskResourceBusy, "upload");
            var id = Guid.CreateVersion7();
            var u = new Upload(id, owner, project, kind, size, sha256, Path.Combine(_folder, id.ToString("N") + Suffix)) { Last = _clock.GetUtcNow() };
            try { u.Out = new FileStream(u.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<Guid>.Fail(LeafErrors.ArtifactInterrupted, "temp"); }
            _all[id] = u;
            return Result<Guid>.Success(id);
        }
    }

    private Upload? Mine(Guid id, object owner) => _all.TryGetValue(id, out var u) && ReferenceEquals(u.Owner, owner) && !u.Taken && !u.Busy ? u : null;

    /// <summary>The next piece, in order: <paramref name="offset"/> is what came so far. A piece sent again is refused, and the answer says
    /// how much came (after a lost answer the sender goes on from there); nothing is written twice.</summary>
    public Result<long> Chunk(Guid id, object owner, long offset, ReadOnlySpan<byte> data)
    {
        lock (_gate)
        {
            Expire();
            if (Mine(id, owner) is not { Ready: false, Out: { } output } u) return Result<long>.Fail(Gone);
            if (data.Length == 0 || data.Length > ChunkBytes) return Result<long>.Fail(LeafErrors.FieldType, "data");
            if (offset != u.Received) return Result<long>.Fail(LeafErrors.ArtifactState, "offset " + u.Received);
            if (u.Received + data.Length > u.Size) return Result<long>.Fail(LeafErrors.ArtifactTooLarge, "size");
            try { output.Write(data); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Drop(u);
                return Result<long>.Fail(LeafErrors.ArtifactInterrupted, "temp");
            }
            u.Received += data.Length;
            u.Last = _clock.GetUtcNow();
            return Result<long>.Success(u.Received);
        }
    }

    /// <summary>All of it came: its length, its SHA-256 and what it is are checked. Anything wrong: the upload is gone.</summary>
    public Result<Ready> Commit(Guid id, object owner)
    {
        Upload u;
        lock (_gate)
        {
            Expire();
            if (Mine(id, owner) is not { } mine) return Result<Ready>.Fail(Gone);
            if (mine.Ready) return Result<Ready>.Success(Of(mine));     // asked again
            if (mine.Received != mine.Size) return Result<Ready>.Fail(LeafErrors.ArtifactState, "received " + mine.Received);
            u = mine;
            u.Busy = true;
            try { u.Out!.Dispose(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            u.Out = null;
            u.Last = _clock.GetUtcNow();
        }
        // reading and decoding take a while: outside the lock; the owner sends nothing else meanwhile
        var wrong = Check(u);
        lock (_gate)
        {
            u.Busy = false;
            if (!_all.ContainsKey(u.Id))
            {
                Remove(u.Path);         // it went while it was read: the file was still open then
                return Result<Ready>.Fail(Gone);
            }
            if (wrong is not null)
            {
                Drop(u);
                return Result<Ready>.Fail(wrong);
            }
            u.Ready = true;
            u.Last = _clock.GetUtcNow();
            return Result<Ready>.Success(Of(u));
        }
    }

    private static Ready Of(Upload u) => new(u.Id, u.Project, u.Kind, u.Size, u.Sha256);

    /// <summary>A finished upload of this owner: the stream is the caller's. <paramref name="claim"/>: to be saved; nobody else may use it until
    /// <see cref="Done"/> (saved) or <see cref="Release"/> (the save failed and may be tried again).</summary>
    public Result<(Ready What, Stream Content)> Open(Guid id, object owner, bool claim = false)
    {
        lock (_gate)
        {
            Expire();
            if (Mine(id, owner) is not { Ready: true } u) return Result<(Ready, Stream)>.Fail(Gone);
            try
            {
                var s = new FileStream(u.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (s.Length != u.Size)
                {
                    s.Dispose();
                    return Result<(Ready, Stream)>.Fail(LeafErrors.HashMismatch, "length");
                }
                u.Last = _clock.GetUtcNow();
                u.Busy = claim;
                return Result<(Ready, Stream)>.Success((Of(u), s));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<(Ready, Stream)>.Fail(LeafErrors.ArtifactInterrupted, "temp"); }
        }
    }

    /// <summary>It is an artifact now (or the owner gave it up): the file goes; the ID cannot be used again.</summary>
    public void Done(Guid id)
    {
        lock (_gate) if (_all.TryGetValue(id, out var u)) Drop(u);
    }

    /// <summary>A claimed upload that was not saved may be used again.</summary>
    public void Release(Guid id)
    {
        lock (_gate)
            if (_all.TryGetValue(id, out var u))
            {
                u.Busy = false;
                u.Last = _clock.GetUtcNow();
            }
    }

    /// <summary>The connection ended: all of its uploads go.</summary>
    public void Forget(object owner)
    {
        lock (_gate) foreach (var u in _all.Values.Where(u => ReferenceEquals(u.Owner, owner)).ToList()) Drop(u);
    }

    /// <summary>What waited too long goes. The bridge calls it now and then; every call here does too.</summary>
    public void Expire()
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            foreach (var u in _all.Values.Where(u => now - u.Last >= IdleTime).ToList()) Drop(u);
        }
    }

    public void Dispose()
    {
        lock (_gate) foreach (var u in _all.Values.ToList()) Drop(u);
    }

    private void Drop(Upload u)
    {
        _all.Remove(u.Id);
        u.Taken = true;
        try { u.Out?.Dispose(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        u.Out = null;
        Remove(u.Path);
    }

    /// <summary>Only this class's own .part files. Windows removes it when the last handle closes (DeleteOnClose, as in SourceSnapshots), so
    /// Leaf.Workspace keeps its one File.Delete (WS24); a handle still reading it (FileShare.Delete) does not keep it.</summary>
    private static void Remove(string path)
    {
        try { new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.DeleteOnClose).Dispose(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------------ what it is (U3 A)

    private Failure? Check(Upload u)
    {
        try
        {
            using var s = new FileStream(u.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (s.Length != u.Size) return new Failure(LeafErrors.HashMismatch, "length");
            if (Convert.ToHexStringLower(SHA256.HashData(s)) != u.Sha256) return new Failure(LeafErrors.HashMismatch, "sha256");
            s.Position = 0;
            string? wrong = u.Kind switch
            {
                "image/png" => Png(s),
                "image/jpeg" => Jpeg(s),
                _ => Pdf(s),
            };
            if (wrong is not null) return new Failure(LeafErrors.ArtifactFormat, wrong);
            if (u.Kind != "application/pdf" && _decode is { } decode)
            {
                s.Position = 0;
                bool opened;
                try { opened = decode(s, u.Kind); }
                catch (Exception) { opened = false; }      // whatever the library says about a broken picture
                if (!opened) return new Failure(LeafErrors.ArtifactFormat, "decode");
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new Failure(LeafErrors.ArtifactInterrupted, "temp"); }
    }

    private static bool Side(long n) => n is >= 1 and <= MaxSide;

    private static bool Fill(Stream s, Span<byte> into)
    {
        try
        {
            s.ReadExactly(into);
            return true;
        }
        catch (EndOfStreamException) { return false; }
    }

    /// <summary>Reads a stream byte by byte through a buffer of its own.</summary>
    private sealed class Bytes(Stream s)
    {
        private readonly byte[] _buffer = new byte[64 * 1024];
        private int _at, _count;
        private long _before;

        public long Position => _before + _at;
        public long Left => s.Length - Position;

        public int Next()
        {
            if (_at == _count)
            {
                _before += _count;
                (_at, _count) = (0, s.Read(_buffer));
                if (_count == 0) return -1;
            }
            return _buffer[_at++];
        }

        public bool Skip(long n)
        {
            if (n > Left) return false;
            long inBuffer = Math.Min(n, _count - _at);
            _at += (int)inBuffer;
            if (n > inBuffer)
            {
                _before = Position + (n - inBuffer);
                (_at, _count) = (0, 0);
                s.Position = _before;
            }
            return true;
        }
    }

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>The signature, IHDR first with a size the window can show, every chunk whole with its CRC, at most <see cref="MaxExtraBytes"/>
    /// in chunks other than the pixels (and in the 12 bytes around every chunk), IEND last and nothing after it. Read in pieces of 64 KiB.</summary>
    internal static string? Png(Stream s)
    {
        Span<byte> head = stackalloc byte[8], h = stackalloc byte[8], crc = stackalloc byte[4], data = stackalloc byte[13];
        if (!Fill(s, head) || !head.SequenceEqual(PngSignature)) return "signature";
        bool first = true, end = false;
        long extra = 0;
        var buffer = new byte[64 * 1024];
        while (!end)
        {
            if (!Fill(s, h)) return "chunk";
            uint length = BinaryPrimitives.ReadUInt32BigEndian(h);
            if (length > int.MaxValue || length > s.Length - s.Position - 4) return "chunk";
            var type = h[4..];
            foreach (byte b in type)
                if (b is not ((>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z'))) return "chunk";
            bool pixels = type.SequenceEqual("IDAT"u8);
            if ((extra += 12 + (pixels ? 0 : length)) > MaxExtraBytes) return "extra";
            uint c = Crc32Start(type);
            if (first)
            {
                if (!type.SequenceEqual("IHDR"u8) || length != 13) return "ihdr";
                if (!Fill(s, data)) return "chunk";
                if (!Side(BinaryPrimitives.ReadUInt32BigEndian(data)) || !Side(BinaryPrimitives.ReadUInt32BigEndian(data[4..]))) return "size";
                c = Crc32More(c, data);
                first = false;
            }
            else
                for (long left = length; left > 0;)
                {
                    int n = (int)Math.Min(left, buffer.Length);
                    if (!Fill(s, buffer.AsSpan(0, n))) return "chunk";
                    c = Crc32More(c, buffer.AsSpan(0, n));
                    left -= n;
                }
            if (!Fill(s, crc)) return "chunk";
            if (BinaryPrimitives.ReadUInt32BigEndian(crc) != (c ^ 0xFFFFFFFFu)) return "crc";
            end = type.SequenceEqual("IEND"u8);
        }
        return s.Position == s.Length ? null : "after_end";
    }

    private static readonly uint[] CrcTable = MakeTable();

    private static uint[] MakeTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    private static uint Crc32Start(ReadOnlySpan<byte> type) => Crc32More(0xFFFFFFFFu, type);

    private static uint Crc32More(uint c, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c;
    }

    internal static uint Crc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data) => Crc32More(Crc32Start(type), data) ^ 0xFFFFFFFFu;

    /// <summary>SOI; whole segments (together with fill bytes at most <see cref="MaxExtraBytes"/>); a frame header with a size the window can show
    /// before the first scan; the scans read to the end (after agy's review: a JPEG may have more than one scan, and nothing may hide after the
    /// picture); EOI as the very last two bytes.</summary>
    internal static string? Jpeg(Stream s)
    {
        var r = new Bytes(s);
        if (r.Next() != 0xFF || r.Next() != 0xD8) return "signature";
        bool frame = false, scan = false;
        long extra = 2;
        Span<byte> sof = stackalloc byte[5];
        while (true)
        {
            int b = r.Next();
            if (b < 0) return scan ? "end" : "segment";
            if (b != 0xFF)
            {
                if (scan) continue;         // the picture's data
                return "segment";
            }
            int marker = r.Next();
            while (marker == 0xFF)          // fill bytes
            {
                if (++extra > MaxExtraBytes) return "extra";
                marker = r.Next();
            }
            if (marker < 0) return scan ? "end" : "segment";
            if (scan && (marker == 0x00 || marker is >= 0xD0 and <= 0xD7)) continue;
            if (marker == 0xD9)
            {
                if (!scan) return "frame";
                return r.Left == 0 ? null : "after_end";
            }
            if (marker is 0x00 or 0x01 or 0xD8 or (>= 0xD0 and <= 0xD7)) return "segment";
            int hi = r.Next(), lo = r.Next();
            if (lo < 0) return "segment";
            int length = hi << 8 | lo;
            if (length < 2 || length - 2 > r.Left) return "segment";
            if ((extra += length + 2) > MaxExtraBytes) return "extra";
            if (marker is (>= 0xC0 and <= 0xCF) and not (0xC4 or 0xC8 or 0xCC))
            {
                if (length < 8) return "frame";
                for (int i = 0; i < 5; i++) sof[i] = (byte)r.Next();
                if (!Side(BinaryPrimitives.ReadUInt16BigEndian(sof[1..])) || !Side(BinaryPrimitives.ReadUInt16BigEndian(sof[3..]))) return "size";
                frame = true;
                if (!r.Skip(length - 2 - 5)) return "segment";
            }
            else if (!r.Skip(length - 2)) return "segment";
            if (marker == 0xDA)
            {
                if (!frame) return "frame";
                scan = true;
            }
        }
    }

    /// <summary>U3 A: "%PDF-" first and "%%EOF" within the last 1024 bytes. Nothing opens it.</summary>
    internal static string? Pdf(Stream s)
    {
        Span<byte> head = stackalloc byte[5];
        if (!Fill(s, head) || !head.SequenceEqual("%PDF-"u8)) return "signature";
        int tail = (int)Math.Min(1024, s.Length);
        var end = new byte[tail];
        s.Position = s.Length - tail;
        if (!Fill(s, end) || end.AsSpan().LastIndexOf("%%EOF"u8) < 0) return "end";
        return null;
    }
}
