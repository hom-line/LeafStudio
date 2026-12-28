using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace.Tests;

/// <summary>S6.38 WS108-WS109 (spec _handoff/S6_38_CHAT_UPLOAD_SPEC_zh_TW.md, U2, U3 A): the pieces of a picture or a PDF Leaf Chat sends.</summary>
internal static partial class Program
{
    private static byte[] UploadPng(int width = 2, int height = 2, Action<MemoryStream>? extra = null)
    {
        var o = new MemoryStream();
        o.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data)
        {
            Span<byte> n = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(n, (uint)data.Length);
            o.Write(n);
            byte[] t = Encoding.ASCII.GetBytes(type);
            o.Write(t);
            o.Write(data);
            BinaryPrimitives.WriteUInt32BigEndian(n, ChatUploads.Crc32(t, data));
            o.Write(n);
        }
        var head = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(head, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(4), (uint)height);
        (head[8], head[9]) = (8, 0);
        Chunk("IHDR", head);
        extra?.Invoke(o);
        var rows = new MemoryStream();
        using (var z = new ZLibStream(rows, CompressionLevel.Fastest, leaveOpen: true))
            for (int y = 0; y < height; y++) z.Write(new byte[width + 1]);
        Chunk("IDAT", rows.ToArray());
        Chunk("IEND", []);
        return o.ToArray();
    }

    private static string? Parse(Func<Stream, string?> check, byte[] b) => check(new MemoryStream(b));

    /// <summary>WS108 (U3 A): the checks of a PNG, a JPEG and a PDF, without opening them with another program.</summary>
    private static void WS108UploadKinds()
    {
        Eq(0xCBF43926u, ChatUploads.Crc32("123456789"u8, []), "the CRC-32 of PNG");
        Eq(null, Parse(ChatUploads.Png, UploadPng()), "a PNG");
        Eq(null, Parse(ChatUploads.Png, UploadPng(ChatUploads.MaxSide, 1)), "8000 wide");
        Eq("size", Parse(ChatUploads.Png, UploadPng(ChatUploads.MaxSide + 1, 1)), "8001 wide");
        Eq("size", Parse(ChatUploads.Png, UploadPng(0, 1)), "no width");
        Eq("signature", Parse(ChatUploads.Png, [.. UploadPng().AsSpan(1)]), "no signature");
        var crc = UploadPng();
        crc[^5] ^= 1;
        Eq("crc", Parse(ChatUploads.Png, crc), "a wrong CRC");
        Eq("chunk", Parse(ChatUploads.Png, UploadPng()[..^1]), "cut short");
        Eq("after_end", Parse(ChatUploads.Png, [.. UploadPng(), 0]), "after the end");
        // a chunk that says it is longer than the file is not read
        var big = UploadPng();
        BinaryPrimitives.WriteUInt32BigEndian(big.AsSpan(33), 0x7FFFFFF0);
        Eq("chunk", Parse(ChatUploads.Png, big), "a length that is not there");
        // S6.38: the picture library is slow to pass over much that is not pixels
        static void Extra(MemoryStream o, int size)
        {
            var data = new byte[size];
            byte[] type = "tEXt"u8.ToArray();
            Span<byte> n = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(n, (uint)size);
            o.Write(n);
            o.Write(type);
            o.Write(data);
            BinaryPrimitives.WriteUInt32BigEndian(n, ChatUploads.Crc32(type, data));
            o.Write(n);
        }
        Eq(null, Parse(ChatUploads.Png, UploadPng(extra: o => { Extra(o, 2 << 20); Extra(o, (int)ChatUploads.MaxExtraBytes - (2 << 20) - 13 - 5 * 12); })), "4 MB besides the pixels (with the 12 bytes around every chunk)");
        Eq("extra", Parse(ChatUploads.Png, UploadPng(extra: o => { Extra(o, 2 << 20); Extra(o, (int)ChatUploads.MaxExtraBytes - (2 << 20) - 13 - 5 * 12 + 1); })), "more than 4 MB besides the pixels");
        // after agy's review: many empty chunks count too
        Eq("extra", Parse(ChatUploads.Png, UploadPng(extra: o => { for (int i = 0; i < (int)(ChatUploads.MaxExtraBytes / 12); i++) Extra(o, 0); })), "very many empty chunks");
        var many = new MemoryStream();
        many.Write([0xFF, 0xD8]);
        for (int i = 0; i < 65; i++) many.Write([0xFF, 0xE2, 0xFF, 0xFF, .. new byte[0xFFFD]]);
        many.Write(Jpeg(10, 10, 0xFF, 0xD9).AsSpan(2));
        Eq("extra", Parse(ChatUploads.Jpeg, many.ToArray()), "more than 4 MB of segments before the picture");
        // after agy's review: nothing hides after the picture, and a second scan is read too
        Eq("after_end", Parse(ChatUploads.Jpeg, Jpeg(640, 480, 0xFF, 0xD9, 1, 2, 3, 0xFF, 0xD9)), "something after the end");
        Eq(null, Parse(ChatUploads.Jpeg, Jpeg(640, 480, 0xFF, 0x00, 0xFF, 0xD3, 7, 0xFF, 0xC4, 0x00, 0x04, 0, 0, 0xFF, 0xDA, 0x00, 0x08, 1, 1, 0, 0, 0x3F, 0, 5, 6, 0xFF, 0xD9)),
            "a second table and scan, a stuffed byte and a restart");
        Eq("extra", Parse(ChatUploads.Jpeg, [.. Jpeg(640, 480, 0xFF), .. Enumerable.Repeat((byte)0xFF, (int)ChatUploads.MaxExtraBytes), 0xD9]), "too many fill bytes");
        Eq("segment", Parse(ChatUploads.Jpeg, Jpeg(640, 480, 0xFF, 0xD8, 0xFF, 0xD9)), "a second start");
        var whole = UploadPng();
        Eq("ihdr", Parse(ChatUploads.Png, [.. whole[..8], .. whole[33..]]), "IHDR not first");

        byte[] Jpeg(int w, int h, params byte[] tail) =>
        [
            0xFF, 0xD8, 0xFF, 0xFF, 0xE1, 0x00, 0x04, 0x00, 0x00,
            0xFF, 0xC2, 0x00, 0x0B, 8, (byte)(h >> 8), (byte)h, (byte)(w >> 8), (byte)w, 1, 1, 0x11, 0,
            0xFF, 0xDA, 0x00, 0x08, 1, 1, 0, 0, 0x3F, 0, 0x01, 0x02, .. tail,
        ];
        Eq(null, Parse(ChatUploads.Jpeg, Jpeg(640, 480, 0xFF, 0xD9)), "a progressive JPEG with fill bytes");
        Eq("end", Parse(ChatUploads.Jpeg, Jpeg(640, 480)), "no end");
        Eq("size", Parse(ChatUploads.Jpeg, Jpeg(0, 480, 0xFF, 0xD9)), "no width");
        Eq("size", Parse(ChatUploads.Jpeg, Jpeg(9000, 480, 0xFF, 0xD9)), "too wide");
        Eq("frame", Parse(ChatUploads.Jpeg, [0xFF, 0xD8, 0xFF, 0xDA, 0x00, 0x02, 0xFF, 0xD9]), "no frame header");
        Eq("segment", Parse(ChatUploads.Jpeg, [0xFF, 0xD8, 0xFF, 0xE0, 0x7F, 0xFF, 0x00]), "a segment longer than the file");
        Eq("signature", Parse(ChatUploads.Jpeg, Encoding.ASCII.GetBytes("GIF89a")), "a GIF");

        Eq(null, Parse(ChatUploads.Pdf, Encoding.ASCII.GetBytes("%PDF-2.0\n%%EOF")), "a PDF");
        Eq(null, Parse(ChatUploads.Pdf, [.. Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"), .. new byte[1000]]), "a little after the end");
        Eq("end", Parse(ChatUploads.Pdf, [.. Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"), .. new byte[1100]]), "far after the end");
        Eq("signature", Parse(ChatUploads.Pdf, Encoding.ASCII.GetBytes(" %PDF-1.4\n%%EOF")), "not at the start");
        Eq("signature", Parse(ChatUploads.Pdf, Encoding.ASCII.GetBytes("%PD")), "too short");
    }

    /// <summary>WS109 (U2 A): in order, one at a time for an owner, checked when it is whole, gone when it waits too long; the folder holds
    /// only what is being sent.</summary>
    private static void WS109UploadStore()
    {
        string folder = NewDir("uploads");
        File.WriteAllText(Path.Combine(folder, "old.part"), "left");
        File.WriteAllText(Path.Combine(folder, "keep.txt"), "not ours");
        var clock = new Clock(new DateTimeOffset(2026, 12, 9, 6, 0, 0, TimeSpan.Zero));
        int decoded = 0;
        int library = 0;          // 0: it reads it, 1: it says no, 2: it throws
        using var u = new ChatUploads(folder, (s, kind) =>
        {
            decoded++;
            Eq("image/png", kind, "the kind given to the library");
            return library switch { 0 => s.ReadByte() == 0x89, 1 => false, _ => throw new InvalidDataException("broken") };
        }, clock);
        True(!File.Exists(Path.Combine(folder, "old.part")) && File.Exists(Path.Combine(folder, "keep.txt")), "what an earlier run left goes, nothing else");
        object me = new(), other = new();
        var project = LeafIds.New<ProjectId>();
        var png = UploadPng();
        string sha = Convert.ToHexStringLower(SHA256.HashData(png));
        Code(LeafErrors.ArtifactFormat, u.Begin(me, project, "image/gif", png.Length, sha), "a GIF", "mediaType");
        Code(LeafErrors.ArtifactTooLarge, u.Begin(me, project, "image/png", ChatUploads.MaxBytes + 1, sha), "too large");
        Code(LeafErrors.FieldType, u.Begin(me, project, "image/png", png.Length, sha.ToUpperInvariant()), "capitals");
        var id = Ok(u.Begin(me, project, "image/png", png.Length, sha), "begin");
        Code(LeafErrors.TaskResourceBusy, u.Begin(me, project, "image/png", png.Length, sha), "one at a time");
        var theirs = Ok(u.Begin(other, project, "image/png", png.Length, sha), "another owner");
        Code(LeafErrors.ArtifactState, u.Chunk(id, other, 0, png), "not its owner", "upload");
        Code(LeafErrors.ArtifactState, u.Chunk(id, me, 1, png.AsSpan(1)), "out of order", "offset 0");
        Code(LeafErrors.FieldType, u.Chunk(id, me, 0, []), "nothing", "data");
        Code(LeafErrors.FieldType, u.Chunk(id, me, 0, new byte[ChatUploads.ChunkBytes + 1]), "more than a piece", "data");
        Eq(10L, Ok(u.Chunk(id, me, 0, png.AsSpan(0, 10)), "piece"), "received");
        Code(LeafErrors.ArtifactState, u.Commit(id, me), "not whole", "received 10");
        Eq((long)png.Length, Ok(u.Chunk(id, me, 10, png.AsSpan(10)), "rest"), "received all");
        Code(LeafErrors.ArtifactState, u.Open(id, me), "not committed");
        var ready = Ok(u.Commit(id, me), "commit");
        True(ready.Id == id && ready.Project == project && ready.Kind == "image/png" && ready.Size == png.Length && ready.Sha256 == sha, "what it is");
        Eq(1, decoded, "the library read it once");
        Ok(u.Commit(id, me), "again");
        Eq(1, decoded, "not again");
        Code(LeafErrors.ArtifactState, u.Chunk(id, me, png.Length, [1]), "nothing after commit");
        var (_, content) = Ok(u.Open(id, me), "open");
        using (content)
        {
            var copy = new MemoryStream();
            content.CopyTo(copy);
            True(copy.ToArray().AsSpan().SequenceEqual(png), "the bytes as they came");
        }
        Code(LeafErrors.ArtifactState, u.Open(id, other), "not for another owner");
        // after agy's review: claimed while it is saved
        var (_, claimed) = Ok(u.Open(id, me, claim: true), "claimed");
        claimed.Dispose();
        Code(LeafErrors.ArtifactState, u.Open(id, me, claim: true), "not twice at once");
        Code(LeafErrors.ArtifactState, u.Open(id, me), "not even to read");
        u.Release(id);
        Ok(u.Open(id, me, claim: true), "free again after a failed save").Content.Dispose();
        u.Done(id);
        Code(LeafErrors.ArtifactState, u.Open(id, me), "used once");

        // the library says no; then it throws
        foreach (int answer in new[] { 1, 2 })
        {
            library = answer;
            var bad = Ok(u.Begin(me, project, "image/png", png.Length, sha), "begin");
            Ok(u.Chunk(bad, me, 0, png), "all");
            Code(LeafErrors.ArtifactFormat, u.Commit(bad, me), "the library cannot read it (" + answer + ")", "decode");
            Code(LeafErrors.ArtifactState, u.Commit(bad, me), "it is gone");
        }
        library = 0;
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n%%EOF");
        var p = Ok(u.Begin(me, project, "application/pdf", pdf.Length, Convert.ToHexStringLower(SHA256.HashData(pdf))), "a PDF");
        Ok(u.Chunk(p, me, 0, pdf), "all");
        int before = decoded;
        Ok(u.Commit(p, me), "commit");
        Eq(before, decoded, "a PDF is not given to the picture library");

        // waiting, an owner who leaves, closing
        clock.Now += ChatUploads.IdleTime - TimeSpan.FromSeconds(1);
        Ok(u.Open(p, me), "still there").Content.Dispose();
        clock.Now += ChatUploads.IdleTime;
        u.Expire();
        Code(LeafErrors.ArtifactState, u.Open(p, me), "ten minutes");
        Code(LeafErrors.ArtifactState, u.Chunk(theirs, other, 0, png), "the other one waited too");
        // after agy's review: its file goes even when it was open when the owner left
        var open = Ok(u.Begin(other, project, "image/png", png.Length, sha), "begin");
        Ok(u.Chunk(open, other, 0, png), "all");
        Ok(u.Commit(open, other), "commit");
        var (_, reading) = Ok(u.Open(open, other, claim: true), "being saved");
        u.Forget(other);
        reading.ReadByte();
        reading.Dispose();
        Eq(0, Directory.GetFiles(folder, "*.part").Length, "no file is left");
        var left = Ok(u.Begin(other, project, "image/png", png.Length, sha), "begin");
        Ok(u.Chunk(left, other, 0, png.AsSpan(0, 3)), "a piece");
        u.Forget(other);
        Eq(0, u.Count, "the owner left");
        Ok(u.Begin(me, project, "image/png", png.Length, sha), "begin");
        u.Dispose();
        Eq(0, u.Count, "closed");
        Eq("keep.txt", string.Join(",", Directory.GetFiles(folder).Select(Path.GetFileName)), "only what was not ours");
    }
}
