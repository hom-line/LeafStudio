using System.Net;
using System.Text;
using Avalonia.Controls;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Shell.UI.Update;
using UN = DuplexScanPDF.Shell.UI.ShellView.UpdateNames;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>V1.0.0 updates (spec _handoff/UPDATE_V100_SPEC_zh_TW.md, U8 A and U2 A, the user 2026-12-28 「照這樣分」). Nothing goes out:
/// every answer comes from the test's own handler (no socket), the release key is the test's own.</summary>
internal static partial class Program
{
    private const string V100Package = "https://github.com/hom-line/LeafStudio/releases/download/v1.1.0/LeafStudio-1.1.0.zip";

    /// <summary>The release page as GitHub answers it: the latest list and the package each sent on (302) to a download host.</summary>
    private sealed class V100Release
    {
        public readonly S683pRelease Release = new() { FileUrl = V100Package };
        public string ListTo = "https://github.com/hom-line/LeafStudio/releases/download/v1.1.0/updates.json";
        public string ListHost = "https://release-assets.githubusercontent.com/github-production-release-asset/1/updates.json?sig=x";
        public string PackageTo = "https://objects.githubusercontent.com/github-production-release-asset-2e65be/1/LeafStudio-1.1.0.zip?sig=y";
        public Func<HttpContent>? PackageContent;

        public HttpResponseMessage Answer(Uri url)
        {
            string u = url.AbsoluteUri;
            if (u == AppInfo.UpdateUrl) return To(ListTo);
            if (u == ListTo) return To(ListHost);
            if (u == ListHost) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Release.List(), Encoding.UTF8, "application/json") };
            if (u == Release.FileUrl && u != PackageTo) return To(PackageTo);
            if (u == PackageTo) return new HttpResponseMessage(HttpStatusCode.OK) { Content = PackageContent?.Invoke() ?? new ByteArrayContent(Release.File) };
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("") };
        }

        private static HttpResponseMessage To(string where)
        {
            var r = new HttpResponseMessage(HttpStatusCode.Found) { Content = new StringContent("") };
            r.Headers.Location = new Uri(where);
            return r;
        }
    }

    private static (AutoUpdater Up, S648Handler Net) V100Updater(V100Release r, string? url = null)
    {
        var net = new S648Handler((u, _) => r.Answer(u));
        var up = new AutoUpdater(NewDir("v100-updates"), AppInfo.ProductVersion, () => new WebAccess(net), () => DateTimeOffset.Now, r.Release.Public, AppInfo.UpdateUrl);
        if (url is not null) up.SetUrl(url);
        return (up, net);
    }

    private static bool V100Asked(S648Handler net, string host) => net.Seen.Any(s => s.Url.Host == host);

    /// <summary>T1080 (U8 A): with the program's own address the list and the package come through the release page and GitHub's
    /// download hosts it sends them to; the files are those of the list.</summary>
    private static void T1080UpdateFromRelease()
    {
        var r = new V100Release();
        var (up, net) = V100Updater(r);
        True(up.Locked, "the program's own address is locked");
        Eq("update.found", S683pDo(up.Check()).Key, "found and downloaded through the redirects");
        True(up.Found?.Downloaded is { } file && File.ReadAllBytes(file).SequenceEqual(r.Release.File), "the package's bytes");
        Eq("github.com github.com release-assets.githubusercontent.com github.com objects.githubusercontent.com", string.Join(" ", net.Seen.Select(s => s.Url.Host)), "each hop asked");
        True(net.Seen.All(s => s.Method == "GET" && s.Body.Length == 0), "only GETs");
        Eq(null, up.Downloading, "not downloading any more");
    }

    /// <summary>T1081 (U8 A): another host anywhere on the way (the list sent elsewhere, the package's address elsewhere or sent
    /// elsewhere) stops it and says the host; that host is never asked; nothing stays downloaded. A list or package on another
    /// repository's release page is refused too.</summary>
    private static void T1081UpdateSourceRefused()
    {
        var r = new V100Release { ListTo = "https://evil.example/updates.json" };
        var (up, net) = V100Updater(r);
        var said = S683pDo(up.Check());
        Eq("update.problem.source evil.example", said.Key + " " + string.Join(" ", said.Args), "the list sent elsewhere");
        False(V100Asked(net, "evil.example"), "never asked");

        r = new V100Release();
        r.Release.FileUrl = "https://evil.example/LeafStudio-1.1.0.zip";
        (up, net) = V100Updater(r);
        said = S683pDo(up.Check());
        Eq("update.problem.source evil.example", said.Key + " " + string.Join(" ", said.Args), "the package's address elsewhere (signed, but not on the release page)");
        False(V100Asked(net, "evil.example"), "the package never asked");
        Eq(null, up.Found, "nothing found counts");

        r = new V100Release { PackageTo = "https://evil.example/x.zip" };
        (up, net) = V100Updater(r);
        said = S683pDo(up.Check());
        Eq("update.problem.source evil.example", said.Key + " " + string.Join(" ", said.Args), "the package sent elsewhere");
        False(V100Asked(net, "evil.example"), "never asked");
        Eq(0, Directory.Exists(up.Downloads) ? Directory.GetFiles(up.Downloads).Length : 0, "no file, no half");

        r = new V100Release();
        r.Release.FileUrl = "https://github.com/someone/LeafStudio/releases/download/v1.1.0/LeafStudio-1.1.0.zip";
        (up, _) = V100Updater(r);
        Eq("update.problem.source", S683pDo(up.Check()).Key, "another repository's release");

        foreach (string bad in new[] { "http://github.com/hom-line/LeafStudio/releases/x", "https://github.com:8443/hom-line/LeafStudio/releases/x",
            "https://me:pw@github.com/hom-line/LeafStudio/releases/x", "https://github.com/hom-line/LeafStudio/issues", "https://github.com/hom-line/LeafStudio-releases/x",
            "https://githubusercontent.com/x", "https://objects.githubusercontent.com.evil.example/x", "https://raw.githubusercontent.com/hom-line/LeafStudio/main/x" })
            False(AutoUpdater.FromRelease(new Uri(bad)), "refused hop: " + bad);
        True(AutoUpdater.FromRelease(new Uri("https://GitHub.com/hom-line/LeafStudio/releases/latest/download/updates.json")), "the host's case does not matter");
        foreach (string bad in new[] { "https://github.com/hom-line/LeafStudio/releases/download/", "https://github.com/hom-line/LeafStudio/releases/latest/x.zip",
            "https://github.com/hom-line/LeafStudio/releases/download/../../../evil/x.zip", "https://objects.githubusercontent.com/x.zip" })
            False(AutoUpdater.ReleasePackage(bad), "refused package: " + bad);
    }

    /// <summary>T1082 (U8 A): an address the person typed is not locked: its own host works, only the signature is checked (as in S6.83p).</summary>
    private static void T1082UpdateTypedNotLocked()
    {
        var r = new V100Release();
        r.Release.FileUrl = "https://leaf-updates.test/LeafStudio-1.1.0.zip";
        var net = new S648Handler((u, _) => r.Release.Answer(u));
        var up = new AutoUpdater(NewDir("v100-typed"), AppInfo.ProductVersion, () => new WebAccess(net), () => DateTimeOffset.Now, r.Release.Public, AppInfo.UpdateUrl);
        Eq(null, up.SetUrl(S683pList), "typed");
        False(up.Locked, "not locked");
        Eq("update.found", S683pDo(up.Check()).Key, "its own host");
        r.Release.BadSignature = true;
        r.Release.Version = "1.2.0";
        Eq("update.problem.signature", S683pDo(up.Check()).Key, "the signature still counts");
        up.SetUrl("");
        True(up.Locked, "emptied: the program's own address, locked again");
    }

    /// <summary>A package that stops half-way until told to go on (read as it comes, not buffered).</summary>
    private sealed class V100Held(byte[] bytes, int first) : Stream
    {
        public readonly TaskCompletionSource Go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _at;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            if (_at == first) await Go.Task.WaitAsync(cancel);
            int end = _at < first ? first : bytes.Length, n = Math.Min(buffer.Length, end - _at);
            bytes.AsMemory(_at, n).CopyTo(buffer);
            _at += n;
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, default).GetAwaiter().GetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => bytes.Length;
        public override long Position { get => _at; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>T1083 (U2 A): while it downloads, the card says the percent and MB done of all, the UI keeps turning; when it is done
    /// the progress goes and 「找到」 is said.</summary>
    private static void T1083UpdateProgress()
    {
        var r = new V100Release();
        r.Release.File = new byte[3 << 20];
        new Random(1083).NextBytes(r.Release.File);
        V100Held? held = null;
        r.PackageContent = () =>
        {
            held = new V100Held(r.Release.File, 3 << 19);
            var content = new StreamContent(held);
            content.Headers.ContentLength = r.Release.File.Length;
            return content;
        };
        var net = new S648Handler((u, _) => r.Answer(u));
        var s = Services(NotesEnv([], out _), NewDir("v100-shell"));
        var (window, vm, view) = Open(new ShellServices
        {
            Records = s.Records, OpenInSystem = s.OpenInSystem, Notes = s.Notes, Camera = s.Camera, RestoreCameraTempRoot = s.RestoreCameraTempRoot, Settings = s.Settings,
            LocateAlgo = s.LocateAlgo, AlgoSessionBase = s.AlgoSessionBase, AlgoStartDelay = null, HandwritingUserData = s.HandwritingUserData, CreateNotes = s.CreateNotes,
            EngineStatus = s.EngineStatus, TempRoot = NewDir("v100-temp"),
            UpdateData = NewDir("v100-progress"), UpdateWeb = () => new WebAccess(net), UpdateClock = () => DateTimeOffset.Now, UpdateKey = r.Release.Public,
            UpdateDefaultUrl = AppInfo.UpdateUrl, UpdateStartDelay = null, UpdateLookEvery = TimeSpan.FromMilliseconds(50),
        });
        var w = new S683pWorld(window, vm, view, net, new S683pClock(), r.Release, "");
        try
        {
            var card = S683pSettings(w);
            True(w.Up.Locked, "the program's own address");
            var check = w.Up.Check();
            Pump(() => w.Up.DownloadPercent == 50 && S683pText(card, UN.Said).Contains("50%", StringComparison.Ordinal), 20);
            Eq("正在下載 1.1.0：50%（1.5 / 3.0 MB）", S683pText(card, UN.Said), "the card says how far");
            Eq("1.1.0", w.Up.Downloading, "downloading");
            False(check.IsCompleted, "still downloading");
            held!.Go.SetResult();
            Eq("update.found", S683pDo(check).Key, "done");
            Pump(() => !S683pText(card, UN.Said).Contains('%', StringComparison.Ordinal), 5);
            Eq(null, w.Up.Downloading, "the progress goes");
            Pump(() => S683pText(card, UN.Said) == "找到新版本 1.1.0，已下載並確認沒問題。", 5);
        }
        finally { Close(window, vm); }
    }
}
