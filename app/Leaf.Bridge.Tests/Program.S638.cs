using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Workspace;

namespace Leaf.Bridge.Tests;

/// <summary>S6.38 BR26-BR28 (spec _handoff/S6_38_CHAT_UPLOAD_SPEC_zh_TW.md, U1-U6 A): pictures and PDFs in pieces, checked, kept only
/// until they are an artifact.</summary>
internal static partial class Program
{
    // ------------------------------------------------------------------ files to send

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte b in bytes)
        {
            c ^= b;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        }
        return c ^ 0xFFFFFFFFu;
    }

    /// <summary>A real PNG of one colour (the window's library would show it).</summary>
    private static byte[] Png1(int width = 4, int height = 3, bool badCrc = false, byte[]? after = null)
    {
        var o = new MemoryStream();
        o.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data, bool bad = false)
        {
            Span<byte> n = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(n, (uint)data.Length);
            o.Write(n);
            byte[] both = [.. Encoding.ASCII.GetBytes(type), .. data];
            o.Write(both);
            BinaryPrimitives.WriteUInt32BigEndian(n, Crc(both) ^ (bad ? 1u : 0u));
            o.Write(n);
        }
        var head = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(head, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(4), (uint)height);
        head[8] = 8;
        head[9] = 2;
        Chunk("IHDR", head);
        var rows = new MemoryStream();
        using (var z = new ZLibStream(rows, CompressionLevel.Fastest, leaveOpen: true))
            for (int y = 0; y < height; y++)
            {
                z.WriteByte(0);
                for (int x = 0; x < width; x++) z.Write([0x2E, 0x7D, 0x32]);
            }
        Chunk("IDAT", rows.ToArray(), badCrc);
        Chunk("IEND", []);
        if (after is not null) o.Write(after);
        return o.ToArray();
    }

    /// <summary>The parts of a JPEG the check reads (no real picture data: the window's library is not asked here).</summary>
    private static byte[] Jpeg1(int width = 4, int height = 3, bool end = true) =>
    [
        0xFF, 0xD8,
        0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0,
        0xFF, 0xC0, 0x00, 0x11, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, 1, 0x11, 0, 2, 0x11, 1, 3, 0x11, 1,
        0xFF, 0xDA, 0x00, 0x0C, 3, 1, 0, 2, 0x11, 3, 0x11, 0, 0x3F, 0,
        0x12, 0x34, 0x56,
        .. (end ? new byte[] { 0xFF, 0xD9 } : []),
    ];

    private static byte[] Pdf1(string body = "%PDF-1.7\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n") => Encoding.ASCII.GetBytes(body);

    private static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    private static JsonObject Begin(ProjectInfo p, byte[] content, string kind = "application/pdf", string? sha = null, long? size = null) => new()
    {
        ["projectId"] = LeafIds.Format(p.Id), ["mediaType"] = kind, ["size"] = size ?? content.Length, ["sha256"] = sha ?? Sha(content),
    };

    private static JsonObject Piece(string upload, long offset, ReadOnlySpan<byte> data) => new()
    {
        ["uploadId"] = upload, ["offset"] = offset, ["data"] = Convert.ToBase64String(data),
    };

    private static JsonObject Up(string upload) => new() { ["uploadId"] = upload };

    private static JsonObject Uploaded(string name, string kind, string upload, params JsonObject[] sources) => new()
    {
        ["fileName"] = name, ["mediaType"] = kind, ["uploadId"] = upload, ["sources"] = new JsonArray([.. sources]),
    };

    /// <summary>A call that may not be more than 60 a minute.</summary>
    private static JsonObject Paced(World w, Client c, string method, JsonObject p)
    {
        w.Clock.Now += TimeSpan.FromSeconds(1.5);
        return c.Call(method, p);
    }

    /// <summary>Begins, sends in pieces of at most <paramref name="piece"/> bytes and commits; the commit's answer.</summary>
    private static (string Id, JsonObject Commit) Send(World w, Client c, ProjectInfo p, byte[] content, string kind, int piece = 1 << 20)
    {
        var begun = Paced(w, c, "upload.begin", Begin(p, content, kind));
        Eq(null, Error(begun), "begun");
        string id = (string)begun["result"]!["uploadId"]!;
        for (int at = 0; at < content.Length; at += piece)
        {
            var sent = Paced(w, c, "upload.chunk", Piece(id, at, content.AsSpan(at, Math.Min(piece, content.Length - at))));
            Eq(null, Error(sent), "piece at " + at);
            Eq((long)Math.Min(at + piece, content.Length), (long)sent["result"]!["received"]!, "received");
        }
        return (id, Paced(w, c, "upload.commit", Up(id)));
    }

    private static int Parts(World w) => Directory.GetFiles(w.Uploads.Folder).Length;

    // ------------------------------------------------------------------ BR26-BR28

    /// <summary>U2 A: who may begin, the pieces in order, one at a time for a connection, the SHA-256; then an artifact that waits for the person.</summary>
    private static void BR26Uploads()
    {
        using var w = new World();
        var pdf = Pdf1();
        using (var stranger = new Client(w.Pipe))
        {
            stranger.Hello();
            Eq("BRIDGE_NOT_PAIRED", Error(stranger.Call("upload.begin", Begin(w.A, pdf))), "not paired");
        }
        using var c = w.Paired();
        var hello = new Client(w.Pipe);
        var limits = hello.Hello()["result"]!["limits"]!;
        hello.Dispose();
        True((long)limits["maxUploadBytes"]! == ChatUploads.MaxBytes && (int)limits["uploadChunkBytes"]! == ChatUploads.ChunkBytes, "hello says the limits");
        Eq(LeafErrors.RegistryNotFound.Code, Error(Paced(w, c, "upload.begin", Begin(w.A, pdf))), "a project it may not read");
        Ok(w.Store.SetRead(w.A.Id, true), "read");
        Eq(LeafErrors.RegistryAccessDenied.Code, Error(Paced(w, c, "upload.begin", Begin(w.A, pdf))), "reading is not writing");
        Writable(w, w.A);
        Eq(LeafErrors.RegistryNotFound.Code, Error(Paced(w, c, "upload.begin", Begin(w.B, pdf))), "a closed project");
        Eq(LeafErrors.RegistryNotFound.Code, Error(Paced(w, c, "upload.begin", Begin(w.C, pdf))), "an archived project");
        foreach (var (p, what) in new (JsonObject, string)[]
                 {
                     (Begin(w.A, pdf, "image/gif"), "another kind"), (Begin(w.A, pdf, "text/plain"), "text"), (Begin(w.A, pdf, sha: Sha(pdf).ToUpperInvariant()), "a SHA-256 in capitals"),
                     (Begin(w.A, pdf, sha: "ab"), "a short SHA-256"), (Begin(w.A, pdf, size: -1), "a size below zero"),
                     (new JsonObject { ["projectId"] = LeafIds.Format(w.A.Id), ["mediaType"] = "application/pdf", ["size"] = 5 }, "no SHA-256"),
                 })
            Eq("BRIDGE_SCHEMA", Error(Paced(w, c, "upload.begin", p)), what);
        Eq(LeafErrors.ArtifactTooLarge.Code, Error(Paced(w, c, "upload.begin", Begin(w.A, pdf, size: 0))), "nothing");
        Eq(LeafErrors.ArtifactTooLarge.Code, Error(Paced(w, c, "upload.begin", Begin(w.A, pdf, size: ChatUploads.MaxBytes + 1))), "more than 50 MB");
        Eq(0, w.Uploads.Count, "nothing begun");

        // the pieces
        var begun = Paced(w, c, "upload.begin", Begin(w.A, pdf));
        string id = (string)begun["result"]!["uploadId"]!;
        Eq(ChatUploads.ChunkBytes, (int)begun["result"]!["chunkBytes"]!, "the size of a piece");
        Eq(LeafErrors.TaskResourceBusy.Code, Error(Paced(w, c, "upload.begin", Begin(w.A, pdf))), "one at a time");
        using (var other = w.Again(c))
        {
            Eq(LeafErrors.ArtifactState.Code, Error(Paced(w, other, "upload.chunk", Piece(id, 0, pdf))), "another connection's upload");
            Eq(LeafErrors.ArtifactState.Code, Error(Paced(w, other, "upload.commit", Up(id))), "another connection cannot commit it");
            var mine = Paced(w, other, "upload.begin", Begin(w.A, pdf));
            Eq(null, Error(mine), "another connection has its own");
        }
        Wait(() => w.Uploads.Count == 1, "the other connection's upload went with it");
        Eq(LeafErrors.ArtifactState.Code, Error(Paced(w, c, "upload.chunk", Piece(id, 5, pdf.AsSpan(5)))), "a piece out of order");
        Eq(LeafErrors.ArtifactState.Code, Error(Paced(w, c, "upload.commit", Up(id))), "not all of it came");
        Eq("BRIDGE_SCHEMA", Error(Paced(w, c, "upload.chunk", new JsonObject { ["uploadId"] = id, ["offset"] = 0, ["data"] = "**not base64**" })), "not base64");
        Eq("BRIDGE_SCHEMA", Error(Paced(w, c, "upload.chunk", new JsonObject { ["uploadId"] = id, ["offset"] = 0, ["data"] = "QUJD=" })), "base64 of a wrong length");
        Eq("BRIDGE_SCHEMA", Error(Paced(w, c, "upload.chunk", Piece(id, 0, new byte[ChatUploads.ChunkBytes + 3]))), "a piece larger than 1 MiB");
        Eq(LeafErrors.ArtifactTooLarge.Code, Error(Paced(w, c, "upload.chunk", Piece(id, 0, [.. pdf, 1]))), "more than it said");
        Eq(LeafErrors.ArtifactState.Code, Error(Paced(w, c, "upload.chunk", Piece(Id(Guid.NewGuid()), 0, pdf))), "an upload nobody began");
        Eq(null, Error(Paced(w, c, "upload.chunk", Piece(id, 0, pdf.AsSpan(0, 10)))), "the first piece");
        Eq(LeafErrors.ArtifactState.Code, Error(Paced(w, c, "upload.chunk", Piece(id, 0, pdf.AsSpan(0, 10)))), "the same piece again is not written twice");
        Eq(null, Error(Paced(w, c, "upload.chunk", Piece(id, 10, pdf.AsSpan(10)))), "the rest");
        var done = Paced(w, c, "upload.commit", Up(id));
        True((string?)done["result"]!["state"] == "ready" && (string?)done["result"]!["sha256"] == Sha(pdf) && (long)done["result"]!["size"]! == pdf.Length, "ready");
        Eq((string?)done["result"]!["sha256"], (string?)Paced(w, c, "upload.commit", Up(id))["result"]!["sha256"], "commit again: the same answer");

        Eq(LeafErrors.TaskResourceBusy.Code, Error(Paced(w, c, "upload.begin", Begin(w.A, pdf))), "the ready one still counts");
        // a wrong SHA-256: it is gone
        using (var other = w.Again(c))
        {
            string bad = (string)Paced(w, other, "upload.begin", Begin(w.A, pdf, sha: Sha([1])))["result"]!["uploadId"]!;
            Eq(null, Error(Paced(w, other, "upload.chunk", Piece(bad, 0, pdf))), "all of it");
            var mismatch = Paced(w, other, "upload.commit", Up(bad));
            True(Error(mismatch) == LeafErrors.HashMismatch.Code && (string?)mismatch["error"]!["data"]!["detail"] == "sha256", "another SHA-256");
            Eq(LeafErrors.ArtifactState.Code, Error(Paced(w, other, "upload.commit", Up(bad))), "it is gone");
            Eq(1, w.Uploads.Count, "only the good one waits");
        }
        string before = w.Data();

        // the artifact
        foreach (var (input, code, what) in new (JsonObject, string, string)[]
                 {
                     (File1("a.pdf", "application/pdf"), "BRIDGE_SCHEMA", "a PDF as text"),
                     (new JsonObject { ["fileName"] = "a.pdf", ["mediaType"] = "application/pdf", ["uploadId"] = id, ["text"] = "x" }, "BRIDGE_SCHEMA", "both"),
                     (Uploaded("a.png", "image/png", id), LeafErrors.ArtifactState.Code, "another kind than was sent"),
                     (Uploaded("a.pdf", "image/png", id), LeafErrors.FileNameInvalid.Code, "a name of another kind"),
                     (Uploaded("a.pdf.exe", "application/pdf", id), LeafErrors.FileNameInvalid.Code, "a program"),
                     (Uploaded("a.pdf", "application/pdf", Id(Guid.NewGuid())), LeafErrors.ArtifactState.Code, "an upload nobody began"),
                 })
            Denied(code, c.Invoke("artifact.save", w.A, input), what);
        Writable(w, w.A1);
        Denied(LeafErrors.ArtifactState.Code, c.Invoke("artifact.save", w.A1, Uploaded("a.pdf", "application/pdf", id)), "another project");
        Denied("BRIDGE_CLOUD_DENIED", c.Invoke("artifact.save", w.A, Uploaded("a.pdf", "application/pdf", id), cloud: true), "a cloud model");
        using (var other = w.Again(c))
            Denied(LeafErrors.ArtifactState.Code, other.Invoke("artifact.save", w.A, Uploaded("a.pdf", "application/pdf", id)), "another connection");
        Eq("succeeded", (string?)c.Invoke("artifact.save", w.A, Uploaded("a.pdf", "application/pdf", id), dry: true)["status"], "a dry run");
        Eq(before, w.Data(), "nothing written");
        Eq(1, w.Uploads.Count, "the dry run used nothing");
        w.Clock.Now += TimeSpan.FromMinutes(1);
        var answer = c.Invoke("artifact.save", w.A, Uploaded("報告.pdf", "application/pdf", id, Item("source", w.Source.Id.Value)));
        var saved = Saved(answer);
        var a = Ok(w.Art.GetArtifact(Me, saved), "the artifact");
        True(a is { State: ArtifactState.ReviewRequired, CreatedBy: "leaf-chat", FileName: "報告.pdf", MediaType: "application/pdf" } && a.Sha256 == Sha(pdf) && a.ProjectId == w.A.Id, "it waits for the person");
        var read = new MemoryStream();
        using (var s = Ok(w.Art.OpenRead(Me, saved), "content")) s.CopyTo(read);
        True(read.ToArray().AsSpan().SequenceEqual(pdf), "the bytes as they were sent");
        // after agy's review: the PDF engine never reads a PDF Leaf Chat sent
        int engine = 0;
        w.Window.Reader = (_, _) => { engine++; return new FileText("words", true); };
        Denied("BRIDGE_NOT_READABLE", c.Invoke("content.read_text", w.A, new JsonObject { ["item"] = Item("artifact", saved.Value) }), "Leaf Chat's own PDF is not read");
        Eq(0, engine, "the engine was not asked");
        Eq(null, Error(c.Invoke("content.read_text", w.A, new JsonObject { ["item"] = Item("artifact", w.Artifact.Id.Value) })), "another artifact still is");
        True(engine == 1, "read by the engine");
        Eq(0, w.Uploads.Count, "the upload is gone");
        Eq(0, Parts(w), "and its file");
        Denied(LeafErrors.ArtifactState.Code, c.Invoke("artifact.save", w.A, Uploaded("again.pdf", "application/pdf", id)), "an upload is used once");
        Ok(w.Store.Restore(saved), "Leaf Chat takes it back as any artifact");

        // a picture in pieces
        var png = Png1(300, 200);
        var (pid, commit) = Send(w, c, w.A, png, "image/png", piece: 1000);
        Eq(null, Error(commit), "a picture in " + (png.Length + 999) / 1000 + " pieces");
        w.Clock.Now += TimeSpan.FromMinutes(1);
        var picture = Ok(w.Art.GetArtifact(Me, Saved(c.Invoke("artifact.save", w.A, Uploaded("圖.PNG", "image/png", pid)))), "picture");
        True(picture.MediaType == "image/png" && picture.Length == png.Length, "a picture");
        Eq(0, Parts(w), "no file is left");

        // after agy's review: two saves of one upload sent together; one wins. The pipe seldom hits the short moment the review found (the
        // check passes without the fix too); the claim itself is checked in WS109
        var (twice, _) = Send(w, c, w.A, Pdf1("%PDF-1.4 twice %%EOF"), "application/pdf");
        w.Clock.Now += TimeSpan.FromMinutes(1);
        // sent one after the other without waiting, so that the bridge works on both at once
        for (int i = 0; i < 2; i++)
            c.Raw(new JsonObject
            {
                ["jsonrpc"] = "2.0", ["id"] = 900 + i, ["method"] = "action.invoke", ["params"] = new JsonObject
                {
                    ["actionId"] = "artifact.save", ["invocationId"] = Guid.CreateVersion7().ToString("D"), ["projectId"] = LeafIds.Format(w.A.Id),
                    ["input"] = Uploaded("twice" + i + ".pdf", "application/pdf", twice), ["dryRun"] = false,
                    ["origin"] = new JsonObject { ["conversationId"] = "c", ["messageId"] = "m", ["modelId"] = "m", ["modelLocation"] = "local", ["userInitiated"] = false },
                },
            }.ToJsonString() + "\n");
        var answers = new List<string>();
        while (answers.Count < 2)
        {
            var m = c.Next() ?? throw new Failed("closed");
            if (m["method"] is null) answers.Add((string?)m["result"]?["status"] ?? "error");
        }
        Eq("denied,succeeded", string.Join(",", answers.Order(StringComparer.Ordinal)), "saved once");
        Eq("1", w.Reg.Connection.Scalar("SELECT count(*) FROM artifacts WHERE file_name LIKE 'twice%'"), "one artifact");
        Eq(0, Parts(w), "no file is left after both");
    }

    /// <summary>U3 A: what it is, not only its name.</summary>
    private static void BR27Content()
    {
        using var w = new World();
        using var c = w.Paired();
        Writable(w, w.A);
        foreach (var (content, kind, detail, what) in new (byte[], string, string, string)[]
                 {
                     (Png1(badCrc: true), "image/png", "crc", "a broken PNG"),
                     (Png1(ChatUploads.MaxSide + 1, 1), "image/png", "size", "a PNG too wide"),
                     (Png1(1, ChatUploads.MaxSide + 1), "image/png", "size", "a PNG too high"),
                     (Png1(after: [1, 2, 3]), "image/png", "after_end", "something after a PNG"),
                     (Png1()[..^12], "image/png", "chunk", "a PNG without its end"),
                     (Pdf1(), "image/png", "signature", "a PDF called a PNG"),
                     (Jpeg1(end: false), "image/jpeg", "end", "a JPEG without its end"),
                     (Jpeg1(ChatUploads.MaxSide + 1, 1), "image/jpeg", "size", "a JPEG too wide"),
                     (Png1(), "image/jpeg", "signature", "a PNG called a JPEG"),
                     (Encoding.UTF8.GetBytes("這不是 PDF\n%%EOF"), "application/pdf", "signature", "text called a PDF"),
                     (Pdf1("%PDF-1.7\n1 0 obj\nendobj\n"), "application/pdf", "end", "a PDF without its end"),
                     (Encoding.ASCII.GetBytes("MZ\x90\0 not a picture"), "image/png", "signature", "a program"),
                 })
        {
            var (_, commit) = Send(w, c, w.A, content, kind);
            Eq(LeafErrors.ArtifactFormat.Code, Error(commit), what);
            Eq(detail, (string?)commit["error"]!["data"]!["detail"], what + ": why");
            Eq(0, w.Uploads.Count, what + ": it is gone");
            Eq(0, Parts(w), what + ": no file is left");
        }
        foreach (var (content, kind, name) in new[] { (Jpeg1(ChatUploads.MaxSide, ChatUploads.MaxSide), "image/jpeg", "大.jpeg"), (Png1(), "image/png", "小.png"), (Pdf1(), "application/pdf", "文件.pdf") })
        {
            var (id, commit) = Send(w, c, w.A, content, kind);
            Eq(null, Error(commit), name);
            w.Clock.Now += TimeSpan.FromMinutes(1);
            Saved(c.Invoke("artifact.save", w.A, Uploaded(name, kind, id)));
        }
        Eq(0, Parts(w), "no file is left");
    }

    /// <summary>U2, U5 A: what waits too long, a connection that ends, Leaf Studio that closes or starts; the limits of 24 hours.</summary>
    private static void BR28Lifetime()
    {
        using var w = new World();
        using (var c = w.Paired())
        {
            Writable(w, w.A);
            var pdf = Pdf1();
            string id = (string)Paced(w, c, "upload.begin", Begin(w.A, pdf))["result"]!["uploadId"]!;
            Eq(null, Error(Paced(w, c, "upload.chunk", Piece(id, 0, pdf.AsSpan(0, 5)))), "a piece");
            w.Clock.Now += ChatUploads.IdleTime - TimeSpan.FromSeconds(10);
            Eq(null, Error(Paced(w, c, "upload.chunk", Piece(id, 5, pdf.AsSpan(5, 5)))), "a piece before ten minutes");
            w.Clock.Now += ChatUploads.IdleTime;
            Eq(LeafErrors.ArtifactState.Code, Error(Paced(w, c, "upload.chunk", Piece(id, 10, pdf.AsSpan(10)))), "ten minutes without a piece");
            Eq(0, Parts(w), "its file is gone");

            // the bridge looks now and then, without a call
            Paced(w, c, "upload.begin", Begin(w.A, pdf));
            w.Clock.Now += ChatUploads.IdleTime;
            w.Uploads.Expire();
            Eq(0, w.Uploads.Count, "nothing waits for ever");
            Eq(0, Parts(w), "no file");

            // a ready upload that is not used goes too
            var (ready, commit) = Send(w, c, w.A, pdf, "application/pdf");
            Eq(null, Error(commit), "ready");
            w.Clock.Now += ChatUploads.IdleTime;
            Denied(LeafErrors.ArtifactState.Code, c.Invoke("artifact.save", w.A, Uploaded("a.pdf", "application/pdf", ready)), "used too late");

            // the daily limits
            w.Host.DayUploads = 2;
            w.Clock.Now += TimeSpan.FromDays(1);
            for (int i = 0; i < 2; i++)
            {
                string one = (string)Paced(w, c, "upload.begin", Begin(w.A, pdf))["result"]!["uploadId"]!;
                w.Uploads.Done(Guid.Parse(one));
            }
            Eq("BRIDGE_RATE_LIMIT", Error(Paced(w, c, "upload.begin", Begin(w.A, pdf))), "50 a day (2 here)");
            Writable(w, w.A1);
            var other = Paced(w, c, "upload.begin", Begin(w.A1, pdf));
            Eq(null, Error(other), "another project has its own");
            w.Uploads.Done(Guid.Parse((string)other["result"]!["uploadId"]!));
            w.Clock.Now += TimeSpan.FromDays(1);
            w.Host.DayUploads = 50;
            w.Store.DayBytes = pdf.Length - 1;
            var (late, done) = Send(w, c, w.A, pdf, "application/pdf");
            Eq(null, Error(done), "ready");
            Denied("BRIDGE_RATE_LIMIT", c.Invoke("artifact.save", w.A, Uploaded("a.pdf", "application/pdf", late)), "100 MB a day (less here)");
            Eq(1, w.Uploads.Count, "it can be saved later");
            w.Store.DayBytes = 100L << 20;
            w.Clock.Now += TimeSpan.FromMinutes(1);
            Saved(c.Invoke("artifact.save", w.A, Uploaded("a.pdf", "application/pdf", late)));

            // a connection that ends
            string open = (string)Paced(w, c, "upload.begin", Begin(w.A, pdf))["result"]!["uploadId"]!;
            Eq(null, Error(Paced(w, c, "upload.chunk", Piece(open, 0, pdf.AsSpan(0, 5)))), "a piece");
            Eq(1, Parts(w), "one file");
        }
        Wait(() => w.Uploads.Count == 0 && Parts(w) == 0, "the connection ended: its upload and its file are gone");

        // closing and starting
        using (var c = w.Paired())
        {
            string open = (string)Paced(w, c, "upload.begin", Begin(w.A, Pdf1()))["result"]!["uploadId"]!;
            Eq(1, Parts(w), "one file");
            w.Host.Dispose();
            Eq(0, Parts(w), "closing Leaf Studio: no file is left");
        }
        File.WriteAllText(Path.Combine(w.Uploads.Folder, "left.part"), "x");
        File.WriteAllText(Path.Combine(w.Uploads.Folder, "other.txt"), "x");
        using (new ChatUploads(w.Uploads.Folder))
            True(!File.Exists(Path.Combine(w.Uploads.Folder, "left.part")) && File.Exists(Path.Combine(w.Uploads.Folder, "other.txt")), "starting: what was left goes, nothing else");
        File.Delete(Path.Combine(w.Uploads.Folder, "other.txt"));

        // without a folder for uploads there are none
        w.Host = new BridgeHost(w.Store, w.Window, w.Kept, w.Pipe, w.Clock);
        w.Host.Start();
        Wait(() => w.Host.State != BridgeState.Off, "the pipe");
        using var d = w.Paired();
        Eq("BRIDGE_UNSUPPORTED", Error(Paced(w, d, "upload.begin", Begin(w.A, Pdf1()))), "no uploads");
    }
}
