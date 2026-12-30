using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Shell.UI.Update;
using UN = DuplexScanPDF.Shell.UI.ShellView.UpdateNames;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83p (spec _handoff/S6_83p_AUTO_UPDATE_SPEC_zh_TW.md, U1-U4 all A, the user 2026-12-26): 設定 → 自動更新. Nothing goes
/// out: every answer comes from a fake handler (no socket), the key is made by the test, the folders are the tests' own.</summary>
internal static partial class Program
{
    private const string S683pList = "https://leaf-updates.test/latest.json";

    private sealed class S683pClock
    {
        public DateTimeOffset Now = new(2027, 1, 10, 9, 0, 0, TimeSpan.FromHours(8));
    }

    /// <summary>A release key of the test's own, and a version list signed with it (or not).</summary>
    private sealed class S683pRelease
    {
        public readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public string Public => Convert.ToBase64String(Key.ExportSubjectPublicKeyInfo());
        public byte[] File = Encoding.UTF8.GetBytes("Leaf Studio 1.1.0 (a test file)");
        public string Version = "1.1.0";
        public string FileUrl = "https://leaf-updates.test/LeafStudio-1.1.0.zip";
        public bool BadSignature, BadSha, ShortFile, DataChange;          // S6.83q: DataChange (Q10 A)

        public string List()
        {
            string sha = Convert.ToHexStringLower(SHA256.HashData(File));
            if (BadSha) sha = new string('0', 64);
            var signature = Key.SignData(AutoUpdater.SignedBytes(Version, FileUrl, File.Length, sha, DataChange), HashAlgorithmName.SHA256);
            if (BadSignature) signature[3] ^= 0x55;
            var list = new JsonObject { ["version"] = Version, ["file"] = FileUrl, ["size"] = File.Length, ["sha256"] = sha, ["signature"] = Convert.ToBase64String(signature) };
            if (DataChange) list["dataChange"] = true;
            return list.ToJsonString();
        }

        public HttpResponseMessage Answer(Uri url) =>
            url.AbsoluteUri == S683pList ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(List(), Encoding.UTF8, "application/json") }
            : url.AbsoluteUri == FileUrl ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ShortFile ? File[..^4] : File) }
            : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("") };
    }

    private sealed record S683pWorld(Window Window, ShellViewModel Vm, ShellView View, S648Handler Net, S683pClock Clock, S683pRelease Release, string Folder)
    {
        public AutoUpdater Up => Vm.Updates!;
        public int Asked => Net.Seen.Count;
    }

    private static S683pWorld S683pOpen(string? key = null, TimeSpan? start = null, string? folder = null, S683pRelease? release = null)
    {
        folder ??= NewDir("s683p-updates");
        release ??= new S683pRelease();
        var clock = new S683pClock();
        var net = new S648Handler((u, _) => release.Answer(u));
        var s = Services(NotesEnv([], out _), NewDir("s683p-shell"));
        var (window, vm, view) = Open(new ShellServices
        {
            Records = s.Records, OpenInSystem = s.OpenInSystem, Notes = s.Notes, Camera = s.Camera, RestoreCameraTempRoot = s.RestoreCameraTempRoot, Settings = s.Settings,
            LocateAlgo = s.LocateAlgo, AlgoSessionBase = s.AlgoSessionBase, AlgoStartDelay = null, HandwritingUserData = s.HandwritingUserData, CreateNotes = s.CreateNotes,
            EngineStatus = s.EngineStatus, TempRoot = NewDir("s683p-temp"),
            UpdateData = folder, UpdateWeb = () => new WebAccess(net), UpdateClock = () => clock.Now, UpdateKey = key ?? release.Public, UpdateStartDelay = start, UpdateLookEvery = TimeSpan.FromMilliseconds(50),
        });
        return new(window, vm, view, net, clock, release, folder);
    }

    private static Control S683pSettings(S683pWorld w)
    {
        w.Vm.Navigate(ShellViewModel.SettingsKey);
        Pump(() => w.View.GetVisualDescendants().Any(c => c.Name == UN.Card), 5);
        return w.View.GetVisualDescendants().OfType<Control>().First(c => c.Name == UN.Card);
    }

    /// <summary>Waits for it with the UI turning (its continuations come back to the UI thread).</summary>
    private static T S683pDo<T>(Task<T> task)
    {
        Pump(() => task.IsCompleted, 30);
        return task.GetAwaiter().GetResult();
    }

    private static void S683pIdle(double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        Pump(() => DateTime.UtcNow >= until, seconds + 5);
    }

    private static string S683pText(Control card, string name) => card.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == name).Text ?? "";

    private static void S683pPick(Control card, string name)
    {
        var r = Named<RadioButton>(card, name);
        r.IsChecked = true;
        Pump(() => true);
    }

    private static void S683pOnlyGets(S683pWorld w) =>
        True(w.Net.Seen.All(r => r.Method == "GET" && r.Body.Length == 0), "only GETs, nothing sent: " + string.Join(" ", w.Net.Seen.Select(r => r.Method + " " + r.Url)));

    /// <summary>T831 (U1 A): the switch is off at first, 延後 grey with 5 / 15 / 30 天 and (V1.0.1, the user 2026-12-28) 不延後 (15 chosen); 開 first shows where it goes and asks
    /// 同意 (取消 keeps it off); after 同意 it is on and 延後 can be chosen; all of it is kept; nothing went out.</summary>
    private static void T831UpdateSwitch()
    {
        var w = S683pOpen();
        try
        {
            var card = S683pSettings(w);
            True(Named<RadioButton>(card, UN.Off).IsChecked == true && !w.Up.On, "off at first");
            var delay = Named<ComboBox>(card, UN.Delay);
            False(delay.IsEnabled, "延後 grey while off");
            Eq("5 天|15 天|30 天|不延後", string.Join("|", delay.Items.OfType<ComboBoxItem>().Select(i => i.Content as string)), "only 5, 15, 30 and 不延後");
            Eq(1, delay.SelectedIndex, "15 at first");
            Named<TextBox>(card, UN.Url).Text = S683pList;
            Named<TextBox>(card, UN.Url).RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            Pump(() => w.Up.Url == S683pList, 5);
            Eq("會連到：leaf-updates.test", S683pText(card, UN.Where), "where it goes");

            S683pPick(card, UN.On);
            var consent = card.GetVisualDescendants().OfType<Border>().First(b => b.Name == UN.Consent);
            Pump(() => consent.IsVisible && Named<RadioButton>(card, UN.Off).IsChecked == true, 5);
            True(S683pText(card, UN.ConsentText).Contains("leaf-updates.test", StringComparison.Ordinal) && S683pText(card, UN.ConsentText).Contains("不上傳", StringComparison.Ordinal), "it says where and that nothing is sent");
            False(w.Up.On, "not on before 同意");
            Click(Named<Button>(card, UN.Cancel));
            Pump(() => !consent.IsVisible, 5);
            False(w.Up.On || w.Up.Agreed, "取消: still off");

            S683pPick(card, UN.On);
            Pump(() => consent.IsVisible, 5);
            Click(Named<Button>(card, UN.Agree));
            Pump(() => w.Up.On && Named<RadioButton>(card, UN.On).IsChecked == true && delay.IsEnabled, 5);
            delay.SelectedIndex = 2;
            Pump(() => w.Up.DelayDays == 30, 5);
            var again = new AutoUpdater(w.Folder, AppInfo.ProductVersion, () => new WebAccess(w.Net), () => w.Clock.Now, w.Release.Public);
            True(again.On && again.Agreed && again.DelayDays == 30 && again.Url == S683pList, "kept");
            S683pPick(card, UN.Off);
            Pump(() => !w.Up.On, 5);
            True(w.Up.Agreed, "off again: 同意 stays (it is asked once)");
            Eq(0, w.Asked, "nothing went out");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T832 (U3 A): a newer version found waits the days chosen from the day it was first seen (a later check keeps that day;
    /// another delay moves it); the card shows the day.</summary>
    private static void T832UpdateDelay()
    {
        var w = S683pOpen();
        try
        {
            w.Up.SetUrl(S683pList);
            var said = S683pDo(w.Up.Check());
            Eq("update.found", said.Key, "found and downloaded");
            var first = w.Clock.Now;
            Eq(first.AddDays(15), w.Up.InstallOn, "15 days after it was found");
            w.Clock.Now = first.AddDays(3);
            S683pDo(w.Up.Check());
            Eq(first, w.Up.Found!.FirstSeen, "a later check keeps the day it was found");
            w.Up.SetDelay(5);
            Eq(first.AddDays(5), w.Up.InstallOn, "5 days");
            w.Up.SetDelay(7);
            Eq(5, w.Up.DelayDays, "only 5, 15 or 30");
            var card = S683pSettings(w);
            Eq("找到 1.1.0，已下載並確認沒問題，預計 " + first.AddDays(5).ToLocalTime().ToString("yyyy-MM-dd") + " 安裝（延後 5 天）。", S683pText(card, UN.Found), "the day shown");
            w.Release.Version = "1.2.0";
            w.Release.FileUrl = "https://leaf-updates.test/LeafStudio-1.2.0.zip";
            w.Clock.Now = first.AddDays(4);
            S683pDo(w.Up.Check());
            Eq(w.Clock.Now, w.Up.Found!.FirstSeen, "a newer one counts from its own day");
            Eq(1, Directory.GetFiles(w.Up.Downloads).Length, "only the newest kept");
            S683pOnlyGets(w);
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T833 (U4 A): a wrong signature downloads nothing; a file whose SHA-256 or size is not the list's is deleted; each says why;
    /// the right one is kept with its bytes.</summary>
    private static void T833UpdateVerify()
    {
        var w = S683pOpen();
        try
        {
            w.Up.SetUrl(S683pList);
            w.Release.BadSignature = true;
            Eq("update.problem.signature", S683pDo(w.Up.Check()).Key, "wrong signature");
            Eq(1, w.Asked, "only the list was read");
            Eq(null, w.Up.Found, "nothing found counts");

            w.Release.BadSignature = false;
            w.Release.BadSha = true;
            Eq("update.problem.sha", S683pDo(w.Up.Check()).Key, "wrong SHA-256");
            Eq(0, Directory.Exists(w.Up.Downloads) ? Directory.GetFiles(w.Up.Downloads).Length : 0, "the file deleted");
            Eq(null, w.Up.Found, "and not trusted");

            w.Release.BadSha = false;
            w.Release.ShortFile = true;
            Eq("update.problem.size", S683pDo(w.Up.Check()).Key, "wrong size");
            Eq(0, Directory.GetFiles(w.Up.Downloads).Length, "deleted");

            w.Release.ShortFile = false;
            Eq("update.found", S683pDo(w.Up.Check()).Key, "right");
            var kept = w.Up.Found!.Downloaded!;
            True(File.ReadAllBytes(kept).SequenceEqual(w.Release.File), "its bytes");
            var card = S683pSettings(w);
            Eq("找到新版本 1.1.0，已下載並確認沒問題。", S683pText(card, UN.Said), "said");
            int asked = w.Asked;
            w.Clock.Now = w.Clock.Now.AddDays(1);
            Eq("update.found", S683pDo(w.Up.Check()).Key, "the same version, already kept");
            Eq(asked + 1, w.Asked, "only the list read: not downloaded again");
            w.Release.BadSha = true;
            Eq("update.problem.sha", S683pDo(w.Up.Check()).Key, "the list now names another file: downloaded and checked again");
            False(File.Exists(kept), "a file the list no longer names is not kept");
            S683pOnlyGets(w);
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T834 (U1 A): in the background nothing goes out while it is off (nor on without an address); on, it looks once a day:
    /// the program's own timer does it.</summary>
    private static void T834UpdateBackground()
    {
        var w = S683pOpen(start: TimeSpan.FromMilliseconds(100));
        try
        {
            w.Up.SetUrl(S683pList);
            for (int i = 0; i < 3; i++)
            {
                w.Clock.Now = w.Clock.Now.AddDays(2);
                False(S683pDo(w.Up.Tick()), "off: no check");
            }
            S683pIdle(0.5);
            Eq(0, w.Asked, "off: nothing went out");
            w.Up.Agree();
            w.Up.SetUrl("");
            False(S683pDo(w.Up.Tick()), "on without an address: nothing");
            Eq(0, w.Asked, "still nothing");
            w.Up.SetUrl(S683pList);
            True(S683pDo(w.Up.Tick()), "on: it checks");
            Eq(2, w.Asked, "the list and the file");
            False(S683pDo(w.Up.Tick()), "the same day: not again");
            w.Clock.Now = w.Clock.Now.AddHours(23);
            False(S683pDo(w.Up.Tick()), "23 hours later: not yet");
            Eq(2, w.Asked, "once a day");
            w.Clock.Now = w.Clock.Now.AddHours(2);
            // the program's own background (here every 50 ms; it has looked all along) does the next one
            // S6.83r: waits for it (a slow computer had looked only 3 times by here); the same condition
            try { Pump(() => w.Vm.UpdateLooks > 3, 5); }
            catch (TimeoutException) { }
            True(w.Vm.UpdateLooks > 3, "the background has been looking: " + w.Vm.UpdateLooks);
            Pump(() => w.Asked == 3 && !w.Up.Busy, 5);
            Eq(w.Clock.Now, w.Up.LastCheck, "a day later: the timer looked");
            S683pOnlyGets(w);
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T835 (spec 2): 立即檢查 works with the switch off and goes out only when pressed: no address or not https says so and
    /// sends nothing; then exactly one look; where it goes and when it last looked are shown.</summary>
    private static void T835UpdateCheckNow()
    {
        var w = S683pOpen();
        try
        {
            w.Release.Version = "1.0.0";
            var card = S683pSettings(w);
            Eq("還沒填網址，不會連到任何地方。", S683pText(card, UN.Where), "no address");
            Eq("還沒檢查過。", S683pText(card, UN.Last), "never looked");
            Click(Named<Button>(card, UN.Check));
            Pump(() => S683pText(card, UN.Said) == "先填版本清單的網址。", 5);
            var url = Named<TextBox>(card, UN.Url);
            url.Text = "http://leaf-updates.test/latest.json";
            Click(Named<Button>(card, UN.Check));
            Pump(() => S683pText(card, UN.Said) == "網址要用 https:// 開頭。", 5);
            Eq("", w.Up.Url, "not kept");
            Eq(0, w.Asked, "nothing went out");
            url.Text = S683pList;
            Click(Named<Button>(card, UN.Check));
            Pump(() => S683pText(card, UN.Said) == "已經是最新版本（V1.0.0）。", 5);
            Eq(1, w.Asked, "one look, only when pressed");
            False(w.Up.On, "the switch stays off");
            Eq("會連到：leaf-updates.test", S683pText(card, UN.Where), "where");
            Eq("上次檢查：" + w.Clock.Now.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), S683pText(card, UN.Last), "when");
            S683pIdle(0.3);
            Eq(1, w.Asked, "nothing more");
            S683pOnlyGets(w);
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T836 (U4 A): without a release key (as now: AppInfo.UpdatePublicKey is empty) a newer version is shown with its day but
    /// nothing is downloaded, and the card says why; the program's own key is empty.</summary>
    private static void T836UpdateNoKey()
    {
        // V1.0.0 (R9 A, the user 2026-12-28 「可以改」): the program now has the person's release key (was: empty); the rest of the
        // test still checks a program without a key, with the test's own empty key
        using (var release = System.Security.Cryptography.ECDsa.Create())
        {
            release.ImportSubjectPublicKeyInfo(Convert.FromBase64String(AppInfo.UpdatePublicKey), out int read);
            True(read > 0 && release.KeySize == 256, "the program's release key is an ECDSA P-256 public key");
        }
        var w = S683pOpen(key: "");
        try
        {
            w.Up.SetUrl(S683pList);
            Eq("update.problem.nokey", S683pDo(w.Up.Check()).Key, "no key");
            Eq(1, w.Asked, "only the list");
            Eq(null, w.Up.Found!.Downloaded, "nothing downloaded");
            var card = S683pSettings(w);
            True(S683pText(card, UN.Found).StartsWith("找到 1.1.0，預計 ", StringComparison.Ordinal) && S683pText(card, UN.Found).EndsWith("還沒下載。", StringComparison.Ordinal), "the day, not downloaded: " + S683pText(card, UN.Found));
            True(card.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.StartsWith("這個版本還沒有更新用的公開金鑰", StringComparison.Ordinal) == true), "it says why");
            S683pOnlyGets(w);
        }
        finally { Close(w.Window, w.Vm); }
    }
}
