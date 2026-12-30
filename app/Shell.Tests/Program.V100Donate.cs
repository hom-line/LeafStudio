using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using SN = DuplexScanPDF.Shell.UI.ShellView.SupportNames;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>V1.0.0 D1-D4 A (the user 2026-12-30): 設定 → 關於's 支持 Leaf Studio.</summary>
internal static partial class Program
{
    /// <summary>T1302: the support button only shows a confirm card with the address; nothing opens before 打開 and nothing after
    /// 取消; 打開 opens the address once; a browser that cannot open says so with the address; 指令／Ctrl+K find it (打賞) and only
    /// show the card; the address is https without a query; every language has the texts with their {0}.</summary>
    private static void T1302SupportLink()
    {
        Eq("Ko-fi=https://ko-fi.com/homline|NOWPayments=https://nowpayments.io/donation/homline",
            string.Join("|", AppInfo.DonateLinks.Select(l => l.Name + "=" + l.Url)), "the person's two support pages (2026-12-30)");
        foreach (var (_, u) in AppInfo.DonateLinks)
            True(Uri.TryCreate(u, UriKind.Absolute, out var url) && url.Scheme == "https" && url.Query.Length == 0, "https without a query: " + u);
        string ko = AppInfo.DonateLinks[0].Url, now = AppInfo.DonateLinks[1].Url;
        var opened = new List<string>();
        bool works = true;
        var (window, vm, view) = Open(Services(NotesEnv([], out _), NewDir("t1302-shell"), openWebPage: u => { opened.Add(u); return works; }));
        try
        {
            T Part<T>(string name) where T : Control
            {
                Pump(() => view.CurrentPage!.GetVisualDescendants().OfType<T>().Any(c => c.Name == name));
                return view.CurrentPage!.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
            }
            Control Find(string name) => view.CurrentPage!.GetVisualDescendants().OfType<Control>().Single(c => c.Name == name);
            void Click(string name)
            {
                var b = Part<Button>(name);
                b.BringIntoView();
                Pump(() => true);
                MouseClick(window, b);
                Pump(() => true);
            }

            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            var button = Part<Button>(SN.Button);
            Eq(vm.T("about.support.button"), ButtonText413(button), "the button's text");
            True(vm.T("about.support.button").Contains("打賞", StringComparison.Ordinal), "the Chinese button says 打賞");
            False(Find(SN.Confirm).IsVisible, "no confirm card before the button");
            Eq(0, opened.Count, "nothing opened on showing 設定");

            Click(SN.Button);
            True(Find(SN.Confirm).IsVisible, "the button shows the confirm card");
            False(button.IsEnabled, "the button waits while the card is up");
            string text = Part<TextBlock>(SN.Text).Text ?? "";
            Eq(string.Format(System.Globalization.CultureInfo.InvariantCulture, vm.T("about.support.confirm"), "Ko-fi：" + ko + "\nNOWPayments：" + now), text, "the card's text");
            True(text.Contains(ko, StringComparison.Ordinal) && text.Contains(now, StringComparison.Ordinal) && text.Contains("不會傳送任何資料", StringComparison.Ordinal), "the card names both addresses and says nothing is sent");
            Eq("打開 Ko-fi|打開 NOWPayments", ButtonText413(Part<Button>(SN.Go + 0)) + "|" + ButtonText413(Part<Button>(SN.Go + 1)), "one 打開 per page");
            Eq(0, opened.Count, "nothing opened by the button alone");

            Click(SN.Cancel);
            False(Find(SN.Confirm).IsVisible, "取消 closes the card");
            True(button.IsEnabled, "取消 gives the button back");
            Eq(0, opened.Count, "nothing opened after 取消");

            Click(SN.Button);
            Click(SN.Go + 0);
            Eq(1, opened.Count, "打開 opens once");
            Eq(ko, opened[0], "打開 Ko-fi opens Ko-fi");
            False(Find(SN.Confirm).IsVisible, "the card closes after 打開");
            Eq(vm.T("about.support.opened"), Part<TextBlock>(SN.Result).Text, "thanks after opening");

            Click(SN.Button);
            Click(SN.Go + 1);
            Eq(2, opened.Count, "the second 打開 opens once");
            Eq(now, opened[1], "打開 NOWPayments opens NOWPayments");

            works = false;
            Click(SN.Button);
            Click(SN.Go + 0);
            Eq(3, opened.Count, "打開 tried again");
            True((Part<TextBlock>(SN.Result).Text ?? "").Contains(ko, StringComparison.Ordinal), "a browser that cannot open: the address to copy");

            // 指令／Ctrl+K (D1 A)
            vm.Navigate(ShellViewModel.Home);
            Pump(() => vm.CurrentKey == ShellViewModel.Home);
            True(vm.Search.Commands!("打賞").Any(f => f.Command == "support"), "Ctrl+K finds 打賞");
            vm.Actions.All.Single(a => a.Id == "support").Run!();
            Pump(() => vm.CurrentKey == ShellViewModel.SettingsKey && view.CurrentPage!.GetVisualDescendants().OfType<Control>().Any(c => c.Name == SN.Confirm && c.IsVisible), 10);
            True(Find(SN.Confirm).IsVisible, "the command shows the confirm card on 設定");
            Eq(3, opened.Count, "the command alone opens nothing");
        }
        finally { Close(window, vm); }

        // every language has the texts (machine ones too), with the address's {0}
        foreach (string lang in UiLanguages.All.Select(l => l.Code))
            foreach (string key in new[] { "about.support", "about.support.why", "about.support.button", "about.support.confirm", "about.support.go", "about.support.cancel", "about.support.opened", "about.support.failed" })
            {
                string s = ShellText.Get(lang, key);
                True(s.Length > 0 && s != key && (lang is ShellText.Zh or ShellText.En || UiLanguages.Section(lang, "shell").ContainsKey(key)), $"{lang}: {key} (its own text)");
                if (key is "about.support.confirm" or "about.support.failed") True(s.Contains("{0}", StringComparison.Ordinal), $"{lang}: {key} has {{0}}");
            }
    }
}
