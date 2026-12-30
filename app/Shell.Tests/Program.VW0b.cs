extern alias leafcore;

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Preview;
using DuplexScanPDF.Shell.UI.Projects;
using DuplexScanPDF.Shell.UI.Workspace;
using SkiaSharp;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>VW0b (spec _handoff/VW0B_PREVIEW_DRAG_SPEC_zh_TW.md, W9-W12, B1-B9 A): the preview service, the 縮圖幫手, the drag out
/// of the 檔案總管 and the 預覽快取 in 設定. The locate queries are tested in Leaf.Workspace.Tests WS138, WS139.</summary>
internal static partial class Program
{
    /// <summary>A picture file of <paramref name="w"/> x <paramref name="h"/>, top half red, bottom half blue.</summary>
    private static string VW0bPicture(string folder, string name, int w, int h, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var bitmap = new SKBitmap(w, h);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Blue);
            canvas.DrawRect(0, 0, w, h / 2f, new SKPaint { Color = SKColors.Red });
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        string path = Path.Combine(folder, name);
        using (var f = File.Create(path)) data.SaveTo(f);
        return path;
    }

    private static PreviewAsk VW0bAsk(string path, int side = PreviewService.Thumb, string? project = null, string? id = null)
    {
        var fi = new FileInfo(path);
        return new PreviewAsk(path, fi.Length, fi.LastWriteTimeUtc, side, project, id);
    }

    private static RawPixels? VW0bGet(PreviewService s, PreviewAsk ask) => s.Get(ask).GetAwaiter().GetResult();

    /// <summary>A clock that can be moved on (for 30 days unused).</summary>
    private sealed class VW0bClock : TimeProvider
    {
        public TimeSpan Ahead;
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Ahead;
    }

    /// <summary>A clock whose timers run only when told, with their state.</summary>
    private sealed class VW0bTimers : TimeProvider
    {
        private readonly List<(TimerCallback Run, object? State, bool Gone)> _timers = [];
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (_timers) _timers.Add((callback, state, false));
            return new Timer(this, _timers.Count - 1);
        }
        public void Tick()
        {
            List<(TimerCallback Run, object? State, bool Gone)> now;
            lock (_timers) now = _timers.Where(t => !t.Gone).ToList();
            foreach (var t in now) t.Run(t.State);
        }
        private sealed class Timer(VW0bTimers clock, int index) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { lock (clock._timers) clock._timers[index] = clock._timers[index] with { Gone = true }; }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    /// <summary>T1065 (W9 A): a big picture is made small: 4000 x 3000 PNG and JPEG give 256 x 192 and 512 x 384; a JPEG is
    /// decoded small, taking far less memory than the whole picture (48 MB); a broken file gives no picture.</summary>
    private static void T1065PictureSmall()
    {
        string folder = NewDir("vw0b-small");
        string png = VW0bPicture(folder, "big.png", 4000, 3000), jpg = VW0bPicture(folder, "big.jpg", 4000, 3000, SKEncodedImageFormat.Jpeg);
        foreach (string path in new[] { png, jpg })
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            var thumb = PreviewDecode.Picture(path, PreviewService.Thumb, default);
            long used = GC.GetAllocatedBytesForCurrentThread() - before;
            True(thumb is { Width: 256, Height: 192 }, Path.GetFileName(path) + " thumbnail 256 x 192: " + thumb?.Width + "x" + thumb?.Height);
            if (path == jpg) True(used < 16L << 20, "a JPEG is decoded small, never whole: " + used / 1048576 + " MB");          // PNG: Skia has no row-by-row PNG here, whole within the 20 M pixel limit
            var pane = PreviewDecode.Picture(path, PreviewService.Pane, default);
            True(pane is { Width: 512, Height: 384 }, "pane 512 x 384");
            byte r = thumb!.Pixels[(10 * 256 + 10) * 4 + 2], b = thumb.Pixels[(180 * 256 + 10) * 4];
            True(r > 200 && b > 200, "the top is red and the bottom blue: " + r + " " + b);
        }
        File.WriteAllBytes(Path.Combine(folder, "bad.png"), [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4, 5]);
        True(PreviewDecode.Picture(Path.Combine(folder, "bad.png"), PreviewService.Thumb, default) is null, "a broken picture: none (its icon)");
        var small = VW0bPicture(folder, "small.png", 40, 30);
        True(PreviewDecode.Picture(small, PreviewService.Thumb, default) is { Width: 40, Height: 30 }, "a small one is not made larger");
    }

    /// <summary>T1066 (W9 A): memory keeps the most recently used (the least recently used out first); the disk keeps under its
    /// limit the same way; a file changed since is made again.</summary>
    private static void T1066CacheLimits()
    {
        string folder = NewDir("vw0b-limits"), disk = NewDir("vw0b-limits-disk");
        var paths = Enumerable.Range(0, 4).Select(i => VW0bPicture(folder, i + ".png", 800, 600)).ToList();
        long one = 256 * 192 * 4;
        using (var s = new PreviewService(null, () => null, () => null, memoryLimit: one * 3 + 10))
        {
            foreach (string p in paths) True(VW0bGet(s, VW0bAsk(p)) is not null, "made " + p);
            Eq(3, s.MemoryCount, "three fit in memory");
            True(s.TryGet(VW0bAsk(paths[0])) is null && s.TryGet(VW0bAsk(paths[3])) is not null, "the oldest went first");
            True(s.MemoryBytes <= one * 3 + 10, "within the limit");
            int made = s.Made;
            VW0bPicture(folder, "3.png", 800, 400);
            File.SetLastWriteTimeUtc(paths[3], DateTime.UtcNow.AddMinutes(1));
            True(VW0bGet(s, VW0bAsk(paths[3])) is { Height: 128 }, "a changed file is made again, as it is now");
            Eq(made + 1, s.Made, "made once more");
        }
        long total;
        using (var s = new PreviewService(disk, () => null, () => null))
        {
            foreach (string p in paths.Take(3)) VW0bGet(s, VW0bAsk(p, project: "p1"));
            total = s.DiskBytes();
            True(total > 0 && Directory.GetFiles(disk, "*.png", SearchOption.AllDirectories).Length == 3, "three on disk");
        }
        var first = Directory.GetFiles(disk, "*.png", SearchOption.AllDirectories).OrderBy(File.GetLastWriteTimeUtc).First();
        File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddDays(-1));
        using (var s = new PreviewService(disk, () => null, () => null, diskLimit: total))
        {
            Pump(() => true);
            VW0bGet(s, VW0bAsk(paths[3], project: "p1"));
            Pump(() => s.DiskBytes() <= total, 10);
            True(!File.Exists(first), "over the limit: the least recently used went");
        }
    }

    /// <summary>T1067 (B1 A): a project's files are kept on disk, in that project's folder of the cache; a file elsewhere only in
    /// memory. The cache holds small PNG pictures only.</summary>
    private static void T1067DiskScope()
    {
        string folder = NewDir("vw0b-scope"), disk = NewDir("vw0b-scope-disk");
        string a = VW0bPicture(folder, "a.png", 600, 400), b = VW0bPicture(folder, "b.png", 600, 400);
        using var s = new PreviewService(disk, () => null, () => null);
        VW0bGet(s, VW0bAsk(a, project: "project-1", id: Guid.NewGuid().ToString()));
        VW0bGet(s, VW0bAsk(b));
        var files = Directory.GetFiles(disk, "*", SearchOption.AllDirectories);
        Eq(1, files.Length, "only the project's file is on disk");
        Eq(Path.Combine(disk, "project-1"), Path.GetDirectoryName(files[0]), "in the project's folder");
        using var codec = SKCodec.Create(files[0]);
        True(codec is { EncodedFormat: SKEncodedImageFormat.Png } && codec.Info.Width == 256, "a small PNG");
        Eq(2, s.MemoryCount, "both in memory");
        using var again = new PreviewService(disk, () => null, () => null);
        var id = Guid.NewGuid().ToString();
        VW0bGet(again, VW0bAsk(a, project: "project-1", id: id));
        VW0bGet(again, VW0bAsk(a, project: "project-1", id: id));
        Eq(1, again.Made, "made once, then from memory");
        using var third = new PreviewService(disk, () => null, () => null);
        VW0bGet(third, VW0bAsk(a, project: "project-1", id: id));
        Eq(0, third.Made, "the next time Leaf runs: from disk, not made again");
    }

    /// <summary>T1068 (B2 A): a deleted file takes its pictures with it; a removed project its folder; pictures unused for 30 days
    /// go when the service starts; 清除預覽快取 empties memory and disk.</summary>
    private static void T1068Forget()
    {
        string folder = NewDir("vw0b-forget"), disk = NewDir("vw0b-forget-disk");
        string a = VW0bPicture(folder, "a.png", 300, 200), b = VW0bPicture(folder, "b.png", 300, 200);
        string id = Guid.NewGuid().ToString();
        using (var s = new PreviewService(disk, () => null, () => null))
        {
            VW0bGet(s, VW0bAsk(a, project: "p1", id: id));
            VW0bGet(s, VW0bAsk(a, PreviewService.Pane, project: "p1", id: id));
            VW0bGet(s, VW0bAsk(b, project: "p1"));
            string c = VW0bPicture(folder, "c.png", 300, 200);
            VW0bGet(s, VW0bAsk(c, project: "p2"));
            Eq(4, Directory.GetFiles(disk, "*.png", SearchOption.AllDirectories).Length, "four kept");
            s.Forget("p1", id, a);
            Eq(2, Directory.GetFiles(disk, "*.png", SearchOption.AllDirectories).Length, "a's two sizes went");
            True(s.TryGet(VW0bAsk(a, project: "p1", id: id)) is null && s.TryGet(VW0bAsk(b, project: "p1")) is not null, "from memory too, b stays");
            s.ForgetProject("p2");
            True(!Directory.Exists(Path.Combine(disk, "p2")) && Directory.Exists(Path.Combine(disk, "p1")), "p2's folder went");
        }
        var clock = new VW0bClock { Ahead = TimeSpan.FromDays(31) };
        using (var s = new PreviewService(disk, () => null, () => null, clock: clock))
        {
            Pump(() => Directory.GetFiles(disk, "*.png", SearchOption.AllDirectories).Length == 0, 10);
            True(true, "31 days later: gone when the service starts");
        }
        using (var s = new PreviewService(disk, () => null, () => null))
        {
            VW0bGet(s, VW0bAsk(a, project: "p1"));
            VW0bGet(s, VW0bAsk(b));
            True(s.DiskBytes() > 0 && s.MemoryCount == 2, "kept");
            s.Clear();
            Eq((0L, 0), (s.DiskBytes(), s.MemoryCount), "清除預覽快取");
            Eq(0, Directory.GetFileSystemEntries(disk).Length, "the cache folder is empty");
        }
        Eq(("a.png", "b.png"), (Path.GetFileName(a), Path.GetFileName(b)), "the files themselves stay");
        True(File.Exists(a) && File.Exists(b), "the files themselves stay");
    }

    /// <summary>T1069 (W9 A): pictures asked for and cancelled within 0.15 s are never made; at most 2 are made at once.</summary>
    private static void T1069SettleAndTwo()
    {
        string folder = NewDir("vw0b-settle");
        var paths = Enumerable.Range(0, 8).Select(i => VW0bPicture(folder, i + ".png", 1600, 1200)).ToList();
        using var s = new PreviewService(null, () => null, () => null);
        var cancel = new CancellationTokenSource();
        var asked = paths.Select(p => s.Get(VW0bAsk(p), cancel.Token)).ToList();
        Thread.Sleep(50);
        cancel.Cancel();
        foreach (var t in asked)
        {
            try { t.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
        }
        Eq(0, s.Made, "scrolled past: nothing made");
        var watch = Stopwatch.StartNew();
        var all = paths.Select(p => s.Get(VW0bAsk(p))).ToArray();
        Task.WaitAll(all);
        True(watch.Elapsed >= PreviewService.Settle, "it waited 0.15 s first");
        Eq(8, s.Made, "then all were made");
        True(s.MostAtOnce is >= 1 and <= 2, "at most 2 at once: " + s.MostAtOnce);
    }

    /// <summary>A pretend 縮圖幫手: each question takes the next of <see cref="Plan"/>: "ok" writes a 4 x 3 picture, "none" answers
    /// err, "crash" ends, "hang" never answers.</summary>
    private sealed class VW0bThumbs : IThumbsProcess
    {
        public static readonly Queue<string> Plan = new();
        public static int Started;
        private bool _ended;
        public VW0bThumbs() => Started++;
        public bool Ended => _ended;
        public async Task<string?> Ask(string line, CancellationToken cancel)
        {
            string what = Plan.Count > 0 ? Plan.Dequeue() : "ok";
            string out_ = line.Split('\t')[2];
            switch (what)
            {
                case "ok":
                    var bytes = new byte[12 + 4 * 3 * 4];
                    "LTH1"u8.CopyTo(bytes);
                    BitConverter.TryWriteBytes(bytes.AsSpan(4), 4);
                    BitConverter.TryWriteBytes(bytes.AsSpan(8), 3);
                    File.WriteAllBytes(out_, bytes);
                    return "ok";
                case "none": return "err THUMB_NONE";
                case "crash": _ended = true; return null;
                default:
                    await Task.Delay(Timeout.Infinite, cancel).ConfigureAwait(false);          // not back on the test's UI thread
                    return null;
            }
        }
        public void Dispose() => _ended = true;
    }

    /// <summary>T1070 (W10 A): the 縮圖幫手 answers a picture; no thumbnail is an icon, not a failure; one that takes more than 5 s
    /// is ended and that file shows its icon; after it failed 3 times it is not started again; 60 s with nothing to do ends it.
    /// The real <c>Leaf Studio Thumbs.exe</c> makes a picture of a file Windows can show.</summary>
    private static void T1070ThumbsHelper()
    {
        string work = NewDir("vw0b-thumbs"), file = Path.Combine(NewDir("vw0b-thumbs-files"), "a.mp4");
        File.WriteAllText(file, "not a video");
        VW0bThumbs.Plan.Clear();
        VW0bThumbs.Started = 0;
        var clock = new VW0bTimers();
        using (var h = new ThumbsHelper(work, () => new VW0bThumbs(), clock))
        {
            True(h.Thumb(file, 256, default).GetAwaiter().GetResult() is { Width: 4, Height: 3 }, "a picture");
            VW0bThumbs.Plan.Enqueue("none");
            True(h.Thumb(file, 256, default).GetAwaiter().GetResult() is null && h.Failures == 0, "no thumbnail: an icon, not a failure");
            True(h.Running, "still running");
            clock.Tick();
            Pump(() => !h.Running, 10);
            True(true, "60 s idle: ended");
            VW0bThumbs.Plan.Enqueue("crash");
            True(h.Thumb(file, 256, default).GetAwaiter().GetResult() is null && h.Failures == 1, "it ended: an icon");
            VW0bThumbs.Plan.Enqueue("hang");
            var hang = h.Thumb(file, 256, default);
            Thread.Sleep(100);
            True(!hang.IsCompleted, "waiting for it");
            clock.Tick();          // 5 s on the clock
            bool finished = hang.Wait(TimeSpan.FromSeconds(10));
            True(finished && hang.Result is null && h.Failures == 2, "more than 5 s: ended, an icon (" + finished + ", " + (finished ? hang.Result?.Width : -1) + ", " + h.Failures + ")");
            VW0bThumbs.Plan.Enqueue("crash");
            h.Thumb(file, 256, default).GetAwaiter().GetResult();
            True(h.GivenUp, "3 failures: not used any more");
            int started = VW0bThumbs.Started;
            True(h.Thumb(file, 256, default).GetAwaiter().GetResult() is null && VW0bThumbs.Started == started, "not started again");
        }
        Eq(0, Directory.GetFiles(work).Length, "no picture file is left");
        // the real helper, on a picture Windows can show
        string exe = Path.Combine(AppContext.BaseDirectory, ThumbsHelper.ExeName);
        True(File.Exists(exe), "Leaf Studio Thumbs.exe is next to the program");
        string jpg = VW0bPicture(NewDir("vw0b-thumbs-real"), "photo.jpg", 640, 480, SKEncodedImageFormat.Jpeg);
        using (var real = new ThumbsHelper(NewDir("vw0b-thumbs-real-work")))
        {
            var pic = real.Thumb(jpg, 128, default).GetAwaiter().GetResult();
            True(pic is { Width: > 0 and <= 128, Height: > 0 and <= 128 }, "Windows' thumbnail: " + pic?.Width + "x" + pic?.Height);
            True(real.Running && real.Failures == 0, "running, no failure");
        }
    }

    /// <summary>T1071 (B4, B5 A): only videos and Office files go to the 縮圖幫手, and only from a local disk; a network path or a
    /// file that is only online (OneDrive) shows its icon, so Windows never downloads it.</summary>
    private static void T1071ThumbsWhere()
    {
        foreach (var (name, kind) in new[] { ("a.mp4", "windows"), ("b.MKV", "windows"), ("c.docx", "windows"), ("d.pptx", "windows"),
                     ("e.png", "picture"), ("f.tiff", "picture"), ("g.pdf", "pdf"), ("h.zip", null), ("i.psd", null), ("j.txt", null) })
            Eq(kind, PreviewService.KindOf(name), name);
        True(!PreviewService.OnLocalDisk(@"\\server\share\a.mp4"), "a network path: no");
        string local = Path.Combine(NewDir("vw0b-where"), "a.mp4");
        File.WriteAllText(local, "x");
        True(PreviewService.OnLocalDisk(local), "a local file: yes");
        File.SetAttributes(local, File.GetAttributes(local) | FileAttributes.Offline);
        if ((File.GetAttributes(local) & FileAttributes.Offline) != 0) True(!PreviewService.OnLocalDisk(local), "only online: no");
        File.SetAttributes(local, FileAttributes.Normal);
        VW0bThumbs.Plan.Clear();
        VW0bThumbs.Started = 0;
        using var s = new PreviewService(null, () => null, () => null, new ThumbsHelper(NewDir("vw0b-where-work"), () => new VW0bThumbs()), local: _ => false);
        True(VW0bGet(s, VW0bAsk(local)) is null && VW0bThumbs.Started == 0, "not local: the helper is not asked");
        using var t = new PreviewService(null, () => null, () => null, new ThumbsHelper(NewDir("vw0b-where-work2"), () => new VW0bThumbs()), local: _ => true);
        True(VW0bGet(t, VW0bAsk(local)) is { Width: 4 } && VW0bThumbs.Started == 1, "local: the helper is asked");
        string zip = Path.Combine(Path.GetDirectoryName(local)!, "a.zip");
        File.WriteAllText(zip, "x");
        True(VW0bGet(t, VW0bAsk(zip)) is null && VW0bThumbs.Started == 1, "not on the list: not asked");
    }

    /// <summary>T1072 (W11, B6, B7 A): a drag out of the 檔案總管 carries Leaf's data (project, Leaf ID, path) and offers 複製 only;
    /// it starts only when the pointer leaves the window, so a drag onto a folder inside is a move as before.</summary>
    private static void T1072DragOut()
    {
        string leaf = NewDir("vw0b-drag-leaf"), folder = NewDir("vw0b-drag-files");
        S621Write(Path.Combine(folder, "a.txt"), "a");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, folder, writable: true);
        try
        {
            var files = pvm.Files;
            var build = files.BuildFileIds();
            S628Settle(page);
            Pump(() => build.IsCompleted, 30);
            var explorer = page.GetVisualDescendants().OfType<ExplorerPage>().Single();
            var items = files.Items.Where(i => i.Name is "a.txt" or "sub").OrderBy(i => i.Name).ToList();
            var asset = VW0aAssets(leaf, p.Id.Value).Single(x => x.RelPath == "a.txt").Id;
            var data = Task.Run(() => explorer.DragOutDataForTest(items)).GetAwaiter().GetResult();
            var leafFiles = ExplorerDragOut.Read(data)!;
            Eq(2, leafFiles.Count, "both");
            var a = leafFiles.Single(f => f.Path.EndsWith("a.txt", StringComparison.Ordinal));
            Eq((p.Id.Value.ToString("D"), asset.ToString("D")), (a.Project, a.Asset), "its project and Leaf ID");
            True(leafFiles.Single(f => f.Folder).Path.EndsWith("sub", StringComparison.Ordinal), "the folder too");
            Eq(Avalonia.Input.DragDropEffects.Copy, ExplorerDragOut.Allowed, "複製 only");
            True(explorer.OutsideForTest(new Point(-3, 10)) && explorer.OutsideForTest(new Point(10, window.Bounds.Height + 5)), "outside the window");
            True(!explorer.OutsideForTest(new Point(20, 20)), "inside: the drag stays Leaf's own");
            var outside = Task.Run(() => ExplorerDragOut.Data([new ExplorerItem("x.txt", Path.Combine(NewDir("vw0b-drag-out"), "x.txt"), false, 1, DateTime.UtcNow)], null, null)).GetAwaiter().GetResult();
            True(ExplorerDragOut.Read(outside) is [{ Project: null, Asset: null }], "a file outside every project: no project");
        }
        finally { window.Close(); }
    }

    /// <summary>T1073 (W9, B1-B3 A): in a project's 檔案 tab the preview pane's picture comes from the preview service, after the
    /// project's checks: kept in the project's folder of the cache; 刪除 in Leaf takes it away. The ordinary files view keeps
    /// pictures in memory only.</summary>
    private static void T1073ExplorerPane()
    {
        string leaf = NewDir("vw0b-pane-leaf"), folder = NewDir("vw0b-pane-files"), cache = NewDir("vw0b-pane-cache");
        VW0bPicture(folder, "wide.png", 1024, 512);
        var bin = new S621Bin(NewDir("vw0b-pane-bin"));
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, folder, writable: true, bin: bin, previewData: cache);
        try
        {
            var files = pvm.Files;
            True(files.HasPreviews, "the service is used");
            S610SelectFiles(page, "wide.png");
            Pump(() => files.Preview?.Picture is not null, 20);
            Eq((512, 256), (files.Preview!.Picture!.PixelSize.Width, files.Preview.Picture.PixelSize.Height), "512 wide, its shape kept");
            Pump(() => Directory.GetFiles(cache, "*.png", SearchOption.AllDirectories).Length >= 1, 10);
            var kept = Directory.GetFiles(cache, "*.png", SearchOption.AllDirectories);
            True(kept.All(k => Path.GetDirectoryName(k) == Path.Combine(cache, p.Id.Value.ToString("D"))), "in the project's folder of the cache");
            files.AskDelete();
            S628Settle(page);
            _ = files.ConfirmDelete(true);
            S628Settle(page);
            Pump(() => Directory.GetFiles(cache, "*.png", SearchOption.AllDirectories).Length == 0, 10);
            True(true, "刪除 took the picture away");
        }
        finally { window.Close(); }
        // the files view, a folder outside every project: memory only
        string other = NewDir("vw0b-pane-other"), cache2 = NewDir("vw0b-pane-cache2");
        VW0bPicture(other, "free.png", 300, 300);
        var (window2, vm2, page2, pvm2, _, _) = S610Open(NewDir("vw0b-pane-leaf2"), NewDir("vw0b-pane-files2"), writable: false, previewData: cache2);
        try
        {
            var free = new ExplorerItem("free.png", Path.Combine(other, "free.png"), false, new FileInfo(Path.Combine(other, "free.png")).Length,
                File.GetLastWriteTimeUtc(Path.Combine(other, "free.png")));
            var picture = pvm2.Files.Picture(free, PreviewService.Thumb);
            Pump(() => picture.IsCompleted, 20);
            True(picture.Result is not null, "made");
            Eq(0, Directory.GetFiles(cache2, "*", SearchOption.AllDirectories).Length, "not kept on disk (B1 A)");
        }
        finally { window2.Close(); }
    }

    /// <summary>T1074 (B2, B8 A): 設定 shows how much the preview cache holds; 清除預覽快取 asks first and then empties it; the files
    /// themselves stay.</summary>
    private static void T1074SettingsCard()
    {
        string cache = NewDir("vw0b-settings-cache"), folder = NewDir("vw0b-settings-files");
        var (window, vm, page, pvm, seed, p) = S610Open(NewDir("vw0b-settings-leaf"), folder, writable: false, previewData: cache);
        try
        {
            string pic = VW0bPicture(folder, "a.png", 400, 300);
            VW0bGet(vm.Previews, VW0bAsk(pic, project: "p1"));
            var view = (ShellView)window.Content!;
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => S621Has(view, "PreviewCacheClear") && Named<LeafButton>(view, "PreviewCacheClear").IsEnabled, 20);
            string size = Named<TextBlock>(view, "PreviewCacheSize").Text ?? "";
            True(size.Contains("MB", StringComparison.Ordinal), "the size: " + size);
            int asked = 0;
            view.ConfirmClose = _ => Task.FromResult(++asked > 1);
            S621Click(view, "PreviewCacheClear");
            Pump(() => true);
            True(Directory.GetFiles(cache, "*.png", SearchOption.AllDirectories).Length == 1, "not without a yes");
            S621Click(view, "PreviewCacheClear");
            Pump(() => Directory.GetFiles(cache, "*.png", SearchOption.AllDirectories).Length == 0, 10);
            Eq(2, asked, "asked each time");
            True(File.Exists(pic), "the file stays");
        }
        finally { window.Close(); }
    }
}
