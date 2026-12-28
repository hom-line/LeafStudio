using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Shell.UI.Update;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>V1.0.0 (spec _handoff/V1_0_0_RELEASE_SPEC_zh_TW.md, R6, R7, R9 A, the user 2026-12-26): the version, the one release note,
/// the authors, and the address 自動更新 looks at until the person types another one. Nothing reaches the network.</summary>
internal static partial class Program
{
    private static void T856Release()
    {
        Eq("V1.0.0", AppInfo.ProductVersion, "version");
        foreach (bool en in new[] { false, true })
        {
            var notes = AppInfo.LeafReleaseNotes(en);
            Eq(1, notes.Count, "one release note");
            Eq("V1.0.0", notes[0].Version, "its version");
            Eq(en ? "V1.0.0 released." : "V1.0.0 上線。", string.Join("|", notes[0].Items), "its text");
        }
        Eq("hom-line", AppInfo.Author, "author");
        Eq("YuYu2247", AppInfo.ModelAuthor, "model author");
        True(AppInfo.UpdateUrl.StartsWith("https://github.com/hom-line/LeafStudio/", StringComparison.Ordinal), "update address");

        string folder = NewDir("v100-update");
        Func<WebAccess> web = () => throw new InvalidOperationException("no network in this test");
        var up = new AutoUpdater(folder, AppInfo.ProductVersion, web, () => DateTimeOffset.Now, null, AppInfo.UpdateUrl);
        Eq(AppInfo.UpdateUrl, up.Url, "the default address");
        Eq(null, up.SetUrl("https://example.test/mine.json"), "another address");
        Eq("https://example.test/mine.json", new AutoUpdater(folder, AppInfo.ProductVersion, web, () => DateTimeOffset.Now, null, AppInfo.UpdateUrl).Url, "the typed one is kept");
        Eq(null, up.SetUrl(""), "emptied");
        Eq(AppInfo.UpdateUrl, up.Url, "emptied: the default at once");
        Eq(AppInfo.UpdateUrl, new AutoUpdater(folder, AppInfo.ProductVersion, web, () => DateTimeOffset.Now, null, AppInfo.UpdateUrl).Url, "emptied: the default again");
        Eq("", new AutoUpdater(NewDir("v100-update-bad"), AppInfo.ProductVersion, web, () => DateTimeOffset.Now, null, "http://not-https.test/x.json").Url, "a bad default is not used");
        Eq("", new AutoUpdater(NewDir("v100-update-none"), AppInfo.ProductVersion, web, () => DateTimeOffset.Now, null).Url, "tests: none");
    }

    /// <summary>T1060 (V1.0.0, the user's Windows 11 check 2026-12-28, 「全部照這樣修」): the graphics card with the most memory is shown
    /// (an Intel Arc beside the processor's own graphics), Windows 11 is named so, and the notice is the released one (MIT, no draft).</summary>
    private static void T1060WindowsCheck()
    {
        Eq(("Intel(R) Arc(TM) B580 Graphics", 12.0), ChatHardware.Pick([("AMD Radeon(TM) Graphics", 2.1), ("Intel(R) Arc(TM) B580 Graphics", 12.0)]), "the card with the most memory");
        Eq(("A", 4.0), ChatHardware.Pick([("A", 4.0), ("B", 4.0)]), "the first on a tie");
        Eq(("Real", 1.0), ChatHardware.Pick([("Microsoft Basic Display Adapter", 8.0), ("Real", 1.0)]), "never Windows' basic one");
        Eq(("", 0.0), ChatHardware.Pick([]), "none");
        // the user 2026-12-28 「虛擬顯示卡也隱藏」: virtual adapters without memory are not listed
        var found = ChatHardware.Real([("AMD Radeon(TM) Graphics", 2.1), ("GameViewer Virtual Display Adapter", 0), ("Intel(R) Arc(TM) B580 Graphics", 12.9),
            ("StarDesk Virtual Display Adapter", 0), ("Microsoft Basic Display Adapter", 0), ("Some Virtual GPU", 8.0)]);
        Eq("AMD Radeon(TM) Graphics|Intel(R) Arc(TM) B580 Graphics|Some Virtual GPU", string.Join("|", found.Select(a => a.Name)), "virtual adapters without memory are hidden");
        // the person's choice (the user 2026-12-28: 「可以給用戶選擇，但預設是顯存最大的」)
        var hw = new ChatHardware("Windows 11", "CPU", 32, 64, 25, "", 0, [], [("AMD Radeon(TM) Graphics", 2.1), ("Intel(R) Arc(TM) B580 Graphics", 12.0)]);
        Eq("Intel(R) Arc(TM) B580 Graphics", hw.Choose("").Gpu, "自動: the most memory");
        Eq("AMD Radeon(TM) Graphics", hw.Choose("AMD Radeon(TM) Graphics").Gpu, "the one chosen");
        Eq(2.1, hw.Choose("AMD Radeon(TM) Graphics").VramGb, "with its memory");
        Eq("Intel(R) Arc(TM) B580 Graphics", hw.Choose("A card no longer there").Gpu, "a card gone: 自動 again");
        Eq(2, hw.Adapters.Count, "both are listed");
        var prefs = new ChatPrefs { GpuChoice = "AMD Radeon(TM) Graphics" };
        Eq("AMD Radeon(TM) Graphics", ChatPrefs.Parse(prefs.ToJson()).GpuChoice, "the choice is saved");
        Eq("", ChatPrefs.Parse("{}").GpuChoice, "nothing saved: 自動");
        Eq("Windows 11 IoT Enterprise LTSC 2024", ChatHardware.OsName("Windows 10 IoT Enterprise LTSC 2024", 26300), "Windows 11 from build 22000");
        Eq("Windows 10 IoT Enterprise LTSC 2021", ChatHardware.OsName("Windows 10 IoT Enterprise LTSC 2021", 19045), "Windows 10 stays");
        Eq("Windows", ChatHardware.OsName(null, 26300), "no name");
        foreach (bool en in new[] { false, true })
        {
            string notice = AppInfo.UsageNotice(en);
            True(notice.Contains("MIT", StringComparison.Ordinal) && notice.Contains("hom-line/LeafStudio", StringComparison.Ordinal), "the notice names MIT and the repository");
            True(!notice.Contains("草案", StringComparison.Ordinal) && !notice.Contains("draft", StringComparison.OrdinalIgnoreCase) && !notice.Contains("尚待", StringComparison.Ordinal), "no draft left");
            True(!ShellText.Get(en ? ShellText.En : ShellText.Zh, "notice.check").Contains("LICENSE", StringComparison.Ordinal), "the box no longer waits for a LICENSE");
        }
        True(AppInfo.TkUsageNotice(false).Contains("草案", StringComparison.Ordinal), "the Tk notice is kept as it was (T110)");
    }
}
