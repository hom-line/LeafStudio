extern alias leafcore;

using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Chat;
using leafcore::Leaf.Artifacts;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Search;
using leafcore::Leaf.Workspace;
using SkiaSharp;
using CN = DuplexScanPDF.Shell.UI.Chat.ChatCard.Names;
using PN = DuplexScanPDF.Shell.UI.Projects.ProjectsPage.Names;
using WN = DuplexScanPDF.Shell.UI.Chat.ChatWaitingView;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.38 T507-T509 (spec _handoff/S6_38_CHAT_UPLOAD_SPEC_zh_TW.md, U1-U6 A): pictures and PDFs of Leaf Chat in the real window.</summary>
internal static partial class Program
{
    private static byte[] S638Picture(int width, int height, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(0x2E, 0x7D, 0x32));
            using var paint = new SKPaint { Color = SKColors.White };
            canvas.DrawRect(width / 4f, height / 4f, width / 2f, height / 2f, paint);
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    /// <summary>A PNG whose chunks and CRCs are whole, but whose pixels are not: only the picture library finds out.</summary>
    private static byte[] S638BrokenPng()
    {
        var o = new MemoryStream();
        o.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data)
        {
            byte[] both = [.. Encoding.ASCII.GetBytes(type), .. data];
            uint c = 0xFFFFFFFFu;
            foreach (byte b in both)
            {
                c ^= b;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }
            var n = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(n, (uint)data.Length);
            o.Write(n);
            o.Write(both);
            BinaryPrimitives.WriteUInt32BigEndian(n, c ^ 0xFFFFFFFFu);
            o.Write(n);
        }
        var head = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(head, 64);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(4), 64);
        (head[8], head[9]) = (8, 2);
        Chunk("IHDR", head);
        Chunk("IDAT", [.. Enumerable.Range(0, 300).Select(i => (byte)(i * 37 + 11))]);
        Chunk("IEND", []);
        return o.ToArray();
    }

    /// <summary>The code of an RPC error (upload.*), or null.</summary>
    private static string? S638Error(JsonObject r) => (string?)r["error"]?["data"]?["code"];

    /// <summary>Begins, sends in pieces and commits: the upload's ID, or the error of the commit.</summary>
    private static (string? Id, string? Error, string? Detail) S638Send(S634Chat chat, ProjectId project, byte[] content, string kind)
    {
        var begun = chat.Call("upload.begin", new JsonObject
        {
            ["projectId"] = project.Value.ToString("D"), ["mediaType"] = kind, ["size"] = content.Length, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(content)),
        })!;
        Eq(null, S638Error(begun), "begun");
        string id = (string)begun["result"]!["uploadId"]!;
        for (int at = 0; at < content.Length; at += 1 << 20)
        {
            var piece = chat.Call("upload.chunk", new JsonObject
            {
                ["uploadId"] = id, ["offset"] = at, ["data"] = Convert.ToBase64String(content.AsSpan(at, Math.Min(1 << 20, content.Length - at))),
            })!;
            Eq(null, S638Error(piece), "piece at " + at);
        }
        var done = chat.Call("upload.commit", new JsonObject { ["uploadId"] = id })!;
        return (S638Error(done) is null ? id : null, S638Error(done), (string?)done["error"]?["data"]?["detail"]);
    }

    private static Guid S638Save(S634Chat chat, ProjectId project, string name, string kind, string upload)
    {
        var r = chat.Invoke("artifact.save", project.Value, new JsonObject { ["fileName"] = name, ["mediaType"] = kind, ["uploadId"] = upload });
        Eq(null, S634Error(r), "saved " + name);
        return Guid.Parse((string)r["output"]!["artifactId"]!);
    }

    private static string S638Folder(string leaf) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(leaf))!, ChatBridge.UploadFolder);

    /// <summary>T507 (U3 A): Leaf Studio's picture library reads a picture once; what it cannot read is not kept, and nothing is left behind.</summary>
    private static void T507ChatUploadCheck()
    {
        var (leaf, a, _, _, _) = S634World();
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            S635Allow(vm, a);
            string folder = S638Folder(leaf);
            True(Directory.Exists(folder), "the folder for uploads is beside the projects");
            True(ChatPictures.Decodes(new MemoryStream(S638Picture(20, 10, SKEncodedImageFormat.Png)), "image/png"), "a PNG");
            True(ChatPictures.Decodes(new MemoryStream(S638Picture(20, 10, SKEncodedImageFormat.Jpeg)), "image/jpeg"), "a JPEG");
            True(!ChatPictures.Decodes(new MemoryStream(S638Picture(20, 10, SKEncodedImageFormat.Png)), "image/jpeg"), "a PNG called a JPEG");
            True(!ChatPictures.Decodes(new MemoryStream(S638Picture(ChatPictures.MaxSide + 1, 2, SKEncodedImageFormat.Png)), "image/png"), "8001 wide");
            True(!ChatPictures.Decodes(new MemoryStream(S638BrokenPng()), "image/png"), "broken pixels");
            True(!ChatPictures.Decodes(new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.7\n%%EOF")), "application/pdf"), "a PDF is not a picture");

            var broken = S638Send(chat, a, S638BrokenPng(), "image/png");
            True(broken.Error == LeafErrors.ArtifactFormat.Code && broken.Detail == "decode", "broken pixels are refused by the library: " + broken.Error + " " + broken.Detail);
            var cut = S638Picture(40, 30, SKEncodedImageFormat.Jpeg);
            var shortJpeg = S638Send(chat, a, cut[..(cut.Length / 2)], "image/jpeg");
            Eq(LeafErrors.ArtifactFormat.Code, shortJpeg.Error, "half a JPEG");
            var good = S638Send(chat, a, S638Picture(40, 30, SKEncodedImageFormat.Jpeg), "image/jpeg");
            Eq(null, good.Error, "a whole JPEG");
            S638Save(chat, a, "相片.jpg", "image/jpeg", good.Id!);
            Pump(() => vm.Chat.ToDecide == 1);
            Eq(0, Directory.GetFiles(folder, "*.part").Length, "no piece is left");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T508 (U4 A): a picture shows in Leaf Studio, never larger than it is; a PDF only by its name, size and SHA-256, and another program
    /// opens it only after the person says so.</summary>
    private static void T508ChatUploadView()
    {
        var (leaf, a, _, _, _) = S634World();
        var opened = new List<string>();
        var (window, vm, view, pipe, _) = S634Open(leaf, opened: opened);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            S635Allow(vm, a);
            var wide = S638Picture(3000, 2000, SKEncodedImageFormat.Png);
            var small = S638Picture(300, 200, SKEncodedImageFormat.Jpeg);
            var pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<< /Type /Catalog /OpenAction << /S /JavaScript /JS (app.alert(1)) >> >>\nendobj\n%%EOF\n");
            var ids = new List<(Guid Id, string Name, byte[] Content, int Width)>();
            foreach (var (content, kind, name, width) in new[] { (wide, "image/png", "寬.png", ChatPictures.PreviewWidth), (small, "image/jpeg", "小.jpeg", 300), (pdf, "application/pdf", "文件.pdf", 0) })
            {
                var sent = S638Send(chat, a, content, kind);
                Eq(null, sent.Error, name);
                ids.Add((S638Save(chat, a, name, kind, sent.Id!), name, content, width));
            }
            Pump(() => vm.Chat.ToDecide == 3);
            S634Press(view, CN.Mark);
            Pump(() => S621Has(view, WN.Open(2)));
            foreach (var (id, name, content, width) in ids)
            {
                opened.Clear();
                vm.ShowProjectItem(a.Value, "artifact", id);
                Pump(() => vm.Projects is { Busy: false, Content: { } c } && c.Artifacts.Any(x => x.Id.Value == id));
                _ = vm.Projects!.OpenArtifact(vm.Projects.Content!.Artifacts.Single(x => x.Id.Value == id));
                Pump(() => vm.Projects is { Busy: false, ShowsViewed: true } p && p.Viewed!.Id.Value == id && S621Has(view, PN.ViewerKeep));
                var p = vm.Projects!;
                string sha = Convert.ToHexStringLower(SHA256.HashData(content));
                True(p.ViewedText.Count == 1 && p.ViewedText[0].Contains(sha, StringComparison.Ordinal), name + ": its SHA-256");
                if (width > 0)
                {
                    True(p.ViewedPicture is { } bitmap && bitmap.PixelSize.Width == width, name + ": shown " + width + " wide, got " + p.ViewedPicture?.PixelSize.Width);
                    True(S621Has(view, PN.ViewerPicture), name + ": the picture is on the page");
                    True(new[] { DuplexScanPDF.Dsp.ShellText.Zh, DuplexScanPDF.Dsp.ShellText.En }.Any(l => DuplexScanPDF.Dsp.ShellText.Get(l, "projects.chat.about.picture") == p.ViewedAbout),
                        name + ": what it is");
                }
                else
                {
                    True(p.ViewedPicture is null && !S621Has(view, PN.ViewerPicture), name + ": a PDF is not shown");
                    True(p.ViewedText[0].StartsWith("PDF", StringComparison.Ordinal), name + ": what it is");
                    S634Press(view, PN.ViewerOpen);
                    Pump(() => S621Has(view, PN.ViewerYes));
                    S634Press(view, PN.ViewerNo);
                    Pump(() => !S621Has(view, PN.ViewerYes));
                    Eq(0, opened.Count, name + ": 不開啟");
                    S634Press(view, PN.ViewerOpen);
                    Pump(() => S621Has(view, PN.ViewerYes));
                    S634Press(view, PN.ViewerYes);
                    Pump(() => opened.Count == 1);
                    True(opened[0].EndsWith(name, StringComparison.Ordinal), "its own name");
                }
                S634Press(view, PN.ViewerKeep);
                Pump(() => vm.Projects is { Busy: false, Viewed: null });
                Eq(ArtifactState.Approved, vm.Projects!.Content!.Artifacts.Single(x => x.Id.Value == id).State, name + ": 採用");
            }
            Pump(() => vm.Chat.ToDecide == 0);
            Eq(1, opened.Count, "only the PDF, once, after the person said so");
        }
        finally { Close(window, vm); }
        // after agy's review: 搜尋全部 does not give Leaf Chat's PDF to the PDF engine (it was checked only at its first and last bytes)
        using var service = WorkspaceService.Open(leaf, NewDir("s638-search-temp")).Value;
        var all = service.Search.AllContent();
        True(all.Ok, "the content of all projects");
        var mine = all.Value.Where(x => x.Kind == SearchKind.Artifact && x.FromChat).Select(x => (x.Name, ContentText.EngineMayRead(x))).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
        Eq("寬.png:True,小.jpeg:True,文件.pdf:False", string.Join(",", mine.Select(x => x.Name + ":" + x.Item2)), "Leaf Chat's files; the engine may not read its PDF");
        True(all.Value.Where(x => !x.FromChat).All(ContentText.EngineMayRead), "everything else as before");
    }

    /// <summary>T509 (U2, U3, U4 A): a picture of 8000 x 8000 pixels, a PDF of nearly 50 MB in pieces, and a picture with 46 MB that are not
    /// pixels (refused at once, before the slow picture library): the window does not stop for 1.5 seconds.</summary>
    private static void T509ChatUploadLarge()
    {
        var (leaf, a, _, _, _) = S634World();
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            S635Allow(vm, a);
            var picture = S638Picture(ChatPictures.MaxSide, ChatPictures.MaxSide, SKEncodedImageFormat.Png);
            var pdf = new byte[(int)(leafcore::Leaf.Workspace.ChatUploads.MaxBytes - 1000)];
            new Random(5).NextBytes(pdf);
            "%PDF-1.7\n"u8.CopyTo(pdf);
            "\n%%EOF\n"u8.CopyTo(pdf.AsSpan(pdf.Length - 7));
            var padded = S638Padded(picture, 46 << 20);
            double longest = 0;
            void Go(Func<bool> done)
            {
                var limit = Stopwatch.StartNew();
                for (bool end = false; !end;)
                {
                    var one = Stopwatch.StartNew();
                    Pump(() => { end = done(); return true; });
                    longest = Math.Max(longest, one.Elapsed.TotalSeconds);
                    True(limit.Elapsed.TotalSeconds < 120, "in time");
                }
            }
            // sent from another thread: the window is pumped meanwhile and every pump is timed
            Task<string?> Send(byte[] content, string kind, string? name) => Task.Run(async () =>
            {
                var begun = (await chat.Ask("upload.begin", new JsonObject
                {
                    ["projectId"] = a.Value.ToString("D"), ["mediaType"] = kind, ["size"] = content.Length, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(content)),
                }))!;
                string id = (string)begun["result"]!["uploadId"]!;
                for (int at = 0; at < content.Length; at += 1 << 20)
                    if ((await chat.Ask("upload.chunk", new JsonObject { ["uploadId"] = id, ["offset"] = at, ["data"] = Convert.ToBase64String(content.AsSpan(at, Math.Min(1 << 20, content.Length - at))) }))?["error"] is { } e)
                        return "piece " + at + " " + e.ToJsonString();
                var done = (await chat.Ask("upload.commit", new JsonObject { ["uploadId"] = id }))!;
                if (done["error"]?["data"]?["code"] is { } code) return (string)code! + " " + (string?)done["error"]!["data"]!["detail"];
                if (name is null) return "kept";
                var saved = (await chat.Start("artifact.save", a.Value, new JsonObject { ["fileName"] = name, ["mediaType"] = kind, ["uploadId"] = id }))!;
                return saved["result"]?["error"] is null ? null : saved.ToJsonString();
            });
            var watch = Stopwatch.StartNew();
            var refused = Send(padded, "image/png", "多.png");
            Go(() => refused.IsCompleted);
            Eq(LeafErrors.ArtifactFormat.Code + " extra", refused.Result, "46 MB besides the pixels");
            Console.WriteLine($"  note: T509 refused {padded.Length / 1048576.0:0.0} MB in {watch.Elapsed.TotalSeconds:0.0}s");
            True(watch.Elapsed.TotalSeconds < 20, "at once, not after the picture library");
            foreach (var (content, kind, name) in new[] { (picture, "image/png", "大圖.png"), (pdf, "application/pdf", "大.pdf") })
            {
                watch.Restart();
                var sending = Send(content, kind, name);
                Go(() => sending.IsCompleted);
                Eq(null, sending.Result, "sent and saved " + name);
                Console.WriteLine($"  note: T509 {name} {content.Length / 1048576.0:0.0} MB sent and saved in {watch.Elapsed.TotalSeconds:0.0}s");
            }
            Go(() => vm.Chat.ToDecide == 2);
            S634Press(view, CN.Mark);
            Go(() => S621Has(view, WN.Open(1)));
            foreach (int i in new[] { 0, 1 })
            {
                watch.Restart();
                var item = vm.Chat.Waiting![i];
                vm.Chat.Show(item);
                Go(() => vm.Projects is { Busy: false, ShowsViewed: true } p && p.Viewed!.Id.Value == item.Artifact);
                var p = vm.Projects!;
                True(p.Viewed!.MediaType == "image/png" ? p.ViewedPicture?.PixelSize.Width == ChatPictures.PreviewWidth : p.ViewedPicture is null, p.Viewed.FileName + ": made smaller, or not shown");
                Console.WriteLine($"  note: T509 {p.Viewed.FileName} shown in {watch.Elapsed.TotalSeconds:0.0}s");
                S634Press(view, PN.ViewerClose);
                Go(() => vm.Projects is { Viewed: null });
            }
            Console.WriteLine($"  note: T509 longest pause {longest:0.000}s");
            True(longest < 1.5, "the window stays responsive");
            Eq(0, Directory.GetFiles(S638Folder(leaf), "*.part").Length, "no piece is left");
        }
        finally { Close(window, vm); }
    }

    /// <summary>A private chunk ("leAf", ancillary) before IEND, which picture libraries skip.</summary>
    private static byte[] S638Padded(byte[] png, int size)
    {
        int extra = size - png.Length - 12;
        if (extra <= 0) return png;
        var data = new byte[extra];
        new Random(7).NextBytes(data);
        byte[] type = "leAf"u8.ToArray();
        uint c = 0xFFFFFFFFu;
        foreach (byte b in type.Concat(data))
        {
            c ^= b;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        }
        var o = new MemoryStream();
        o.Write(png, 0, png.Length - 12);
        var n = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(n, (uint)extra);
        o.Write(n);
        o.Write(type);
        o.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(n, c ^ 0xFFFFFFFFu);
        o.Write(n);
        o.Write(png, png.Length - 12, 12);
        return o.ToArray();
    }
}
