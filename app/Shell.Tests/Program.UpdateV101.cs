using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Shell.UI.Update;
using DuplexScanPDF.Update;
using UN = DuplexScanPDF.Shell.UI.ShellView.UpdateNames;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>V1.0.1 update screens, part 1 (spec _handoff/UPDATE_V101_SPEC_zh_TW.md, U3, U4, U6 A, the user 2026-12-28; 延後 kept with
/// 不延後 added). Nothing goes out: the fake handler of S6.83p answers; every folder is the test's own; LeafUpdate is not run (recorded).</summary>
internal static partial class Program
{
    private static Border? V101Due(S683qShell w) => w.View.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == UN.Due && b.IsVisible);

    private static string V101Buttons(Border due) => string.Join("|", due.GetVisualDescendants().OfType<LeafButton>().Select(b => b.Text));

    /// <summary>T1170 (U4 A, 不延後): 延後 has 不延後 last; with it the card comes as soon as the version is downloaded and checked, and
    /// the card has 立即更新, 目前工作完成後更新 and 之後再說; what was found says it can be installed (no day); 15 days stays the first choice.</summary>
    private static void T1170UpdateNoDelay()
    {
        var w = S683qOpen();
        try
        {
            var card = S683qSettings(w);
            var delay = Named<ComboBox>(card, UN.Delay);
            Eq(1, delay.SelectedIndex, "15 天 at first");
            Eq(AutoUpdater.DefaultDelay, w.Up.DelayDays, "15 days");
            w.Up.Agree();
            Pump(() => delay.IsEnabled, 5);
            delay.SelectedIndex = 3;
            Pump(() => w.Up.DelayDays == 0, 5);
            Eq(0, new AutoUpdater(w.World.State, AppInfo.ProductVersion, () => new WebAccess(new S648Handler((_, _) => new(System.Net.HttpStatusCode.NotFound))), () => w.Clock.Now, w.Release.Public).DelayDays, "kept");
            S683qFound(w);
            Pump(() => S683pText(card, UN.Found) == "找到 V1.0.1，已下載並確認沒問題，可以安裝了。", 5);
            True(w.Up.AskInstall, "due at once");
            Pump(() => V101Due(w) is not null, 5);
            Eq("新版本 V1.0.1 可以安裝了。", Named<TextBlock>(V101Due(w)!, UN.DueText).Text, "the card");
            Eq("立即更新|目前工作完成後更新|之後再說", V101Buttons(V101Due(w)!), "three buttons");
            Eq("V1.0.1", w.Up.Unanswered, "shown, nothing pressed yet");
            Click(Named<Button>(V101Due(w)!, UN.DueLater));
            Pump(() => V101Due(w) is null, 5);
            Eq(null, w.Up.Unanswered, "之後再說 answers it");
            True(w.Up.PostponedUntil is { } until && until == w.Clock.Now + AutoUpdater.Postponed, "a day later");
            Eq(0, w.Launched.Count, "nothing installed");
        }
        finally { Close(w.Window, w.Vm); }

        var d = S683qOpen();
        try
        {
            S683qFound(d);
            d.View.ShowUpdateDue();
            Pump(() => true);
            Eq(null, V101Due(d), "15 days: no card inside the delay (as before)");
        }
        finally { Close(d.Window, d.Vm); }
    }

    /// <summary>T1171 (U4 A): 立即更新 asks first in the card (取消 goes back to the three buttons); 確定 closes the window the usual way
    /// and LeafUpdate gets the install request, to start again; a version that changes the data says so.</summary>
    private static void T1171UpdateNowFromCard()
    {
        var w = S683qOpen();
        bool closed = false;
        try
        {
            w.Up.SetDelay(0);
            w.Release.DataChange = true;
            S683qFound(w);
            w.View.ShowUpdateDue();
            Pump(() => V101Due(w) is not null, 5);
            Click(Named<Button>(V101Due(w)!, UN.DueNow));
            Pump(() => V101Due(w) is { } c && c.GetVisualDescendants().Any(b => b.Name == UN.DueOk), 5);
            string asked = Named<TextBlock>(V101Due(w)!, UN.DueText).Text ?? "";
            True(asked.StartsWith("Leaf 會關閉，裝好 V1.0.1 後自動重新開啟。沒存的東西會先問你。", StringComparison.Ordinal), "asks first: " + asked);
            True(asked.Contains("會改變資料的存法", StringComparison.Ordinal), "the data change is said");
            Eq("確定|取消", V101Buttons(V101Due(w)!), "確定 and 取消");
            Click(Named<Button>(V101Due(w)!, UN.DueCancel));
            Pump(() => V101Due(w) is { } c && c.GetVisualDescendants().Any(b => b.Name == UN.DueNow), 5);
            Eq("新版本 V1.0.1 可以安裝了。", Named<TextBlock>(V101Due(w)!, UN.DueText).Text, "取消: the card again");
            Eq(0, w.Launched.Count, "取消: nothing");
            Click(Named<Button>(V101Due(w)!, UN.DueNow));
            Pump(() => V101Due(w) is { } c && c.GetVisualDescendants().Any(b => b.Name == UN.DueOk), 5);
            Click(Named<Button>(V101Due(w)!, UN.DueOk));
            Pump(() => !w.Window.IsVisible, 5);
            closed = true;
            var r = w.Launched.Single();
            Eq((UpdateRequest.InstallMode, true), (r.Mode, r.Restart), "installed and started again");
            Eq("V1.0.1", w.Up.DataChangeVersion, "the data change is kept for 回到上一版");
            Eq(null, w.Up.Unanswered, "answered");
        }
        finally
        {
            if (closed) { w.Vm.Dispose(); Pump(() => true); }
            else Close(w.Window, w.Vm);
        }
    }

    /// <summary>T1172 (U3 A): once downloaded and checked, 「新版本 x.y.z 已下載好，可以安裝。」 is shown (about 6 s), once a version (also
    /// after the next start); clicking it opens 設定 at 自動更新; nothing is shown for a version not downloaded (a wrong signature).</summary>
    private static void T1172UpdateReadyNotice()
    {
        var w = S683qOpen();
        try
        {
            w.Vm.Navigate(ShellViewModel.Home);
            S683qFound(w);
            Pump(() => w.View.ToastText == "新版本 V1.0.1 已下載好，可以安裝。", 5);
            True(w.View.Toast!.Clickable, "it can be clicked");
            Eq(6000, ShellView.UpdateReadyMs, "about 6 s");
            Eq("V1.0.1", w.Up.Announced, "said");
            True(w.View.Toast.Press(), "clicked");
            Pump(() => w.View.GetVisualDescendants().Any(c => c.Name == UN.Card), 5);
            Eq(ShellViewModel.SettingsKey, w.Vm.CurrentKey, "設定");
            Eq(null, w.View.ToastText, "it went");
            w.View.ShowUpdateReady();
            Pump(() => true);
            Eq(null, w.View.ToastText, "once");
        }
        finally { Close(w.Window, w.Vm); }

        var again = S683qOpen(S683qWorldOf(w));
        try
        {
            Pump(() => true);
            False(again.View.ToastText == "新版本 V1.0.1 已下載好，可以安裝。", "not again at the next start");
        }
        finally { Close(again.Window, again.Vm); }

        var nokey = S683qOpen();
        try
        {
            nokey.Release.BadSignature = true;          // a wrong signature: nothing downloaded
            nokey.Up.SetUrl(S683pList);
            S683pDo(nokey.Up.Check());
            Pump(() => true);
            Eq(null, nokey.Up.NewlyReady, "not downloaded: nothing to say");
            False(nokey.View.ToastText?.StartsWith("新版本", StringComparison.Ordinal) == true, "no notice");
        }
        finally { Close(nokey.Window, nokey.Vm); }
    }

    private static S683qWorld S683qWorldOf(S683qShell w) => w.World;

    /// <summary>T1173 (U6 A): a card left without pressing anything asks 「要先安裝新版本 x.y.z 嗎？」 at the next start (安裝, 先不要);
    /// 先不要 opens as usual and asks again a day later by the card's rules; 安裝 installs (start again); an answered card is not asked
    /// at the next start; nothing is installed without a press.</summary>
    private static void T1173UpdateAskAtStart()
    {
        var w = S683qOpen();
        try
        {
            w.Up.SetDelay(0);
            S683qFound(w);
            w.View.ShowUpdateDue();
            Pump(() => V101Due(w) is not null && w.Up.Unanswered == "V1.0.1", 5);
        }
        finally { Close(w.Window, w.Vm); }
        Eq(0, w.Launched.Count, "closed without a press: nothing installed");

        var s = S683qOpen(w.World);
        try
        {
            True(s.Up.AskAtStart, "left: asked at this start");
            Pump(() => V101Due(s) is { } c && c.GetVisualDescendants().Any(b => b.Name == UN.StartInstall), 5);
            string text = Named<TextBlock>(V101Due(s)!, UN.DueText).Text ?? "";
            True(text.StartsWith("要先安裝新版本 V1.0.1 嗎？\nLeaf 會關閉，裝好 V1.0.1 後自動重新開啟。", StringComparison.Ordinal), "the question: " + text);
            Eq("安裝|先不要", V101Buttons(V101Due(s)!), "安裝 and 先不要");
            Click(Named<Button>(V101Due(s)!, UN.StartNot));
            Pump(() => V101Due(s) is null, 5);
            True(s.Window.IsVisible, "opens as usual");
            False(s.Up.AskAtStart || s.Up.AskInstall, "not again today");
            Eq(0, s.Launched.Count, "nothing installed");
        }
        finally { Close(s.Window, s.Vm); }

        var t = S683qOpen(w.World);
        try
        {
            False(t.Up.AskAtStart, "先不要 answered it");
            t.Clock.Now = t.Clock.Now.AddHours(25);
            t.View.ShowUpdateDue();
            Pump(() => V101Due(t) is { } c && c.GetVisualDescendants().Any(b => b.Name == UN.DueNow), 5);
            Eq("新版本 V1.0.1 可以安裝了。", Named<TextBlock>(V101Due(t)!, UN.DueText).Text, "a day later: the card again");
            Click(Named<Button>(V101Due(t)!, UN.DueOnClose));
            Pump(() => V101Due(t) is null && t.Up.InstallOnClose, 5);
            Eq(null, t.Up.Unanswered, "目前工作完成後更新 (關閉後安裝 first) answers it");
        }
        finally { Close(t.Window, t.Vm); }

        var u = S683qOpen(w.World);
        try { False(u.Up.AskAtStart, "answered: not asked at the start"); }
        finally { Close(u.Window, u.Vm); }

        var x = S683qOpen();
        bool closed = false;
        try
        {
            x.Up.SetDelay(0);
            S683qFound(x);
            x.View.ShowUpdateDue();
            Pump(() => x.Up.Unanswered == "V1.0.1", 5);
        }
        finally { Close(x.Window, x.Vm); }
        var y = S683qOpen(x.World);
        try
        {
            Pump(() => V101Due(y) is { } c && c.GetVisualDescendants().Any(b => b.Name == UN.StartInstall), 5);
            Click(Named<Button>(V101Due(y)!, UN.StartInstall));
            Pump(() => !y.Window.IsVisible, 5);
            closed = true;
            var r = y.Launched.Single();
            Eq((UpdateRequest.InstallMode, true), (r.Mode, r.Restart), "安裝: installed and started again");
        }
        finally
        {
            if (closed) { y.Vm.Dispose(); Pump(() => true); }
            else Close(y.Window, y.Vm);
        }
    }
}
