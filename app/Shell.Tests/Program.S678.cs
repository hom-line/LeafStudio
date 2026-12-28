using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Components;
using DuplexScanPDF.Shell.UI.HomeChat;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;
using ShellViewModel = DuplexScanPDF.Shell.UI.ShellViewModel;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.78 (spec _handoff/S6_78_POLISH_SPEC_zh_TW.md, L, R, H, P all A): polish before Phase 4.</summary>
internal static partial class Program
{
    /// <summary>T710 (L1-L4 A): the language list shows only the languages translated far enough, by their own names (no share), each
    /// line from the left; 繁體中文 and English are not in it (their buttons are above).</summary>
    private static void T710LanguageList()
    {
        var listed = ShellView.ListedLanguages();
        True(listed.Count >= 11, "the translated languages: " + string.Join(",", listed.Select(l => l.Code)));
        True(listed.All(l => ShellView.LanguageShare(l.Code) >= ShellView.ListedShare), "each has 80% or more");
        True(!listed.Any(l => l.Code == ShellText.Zh || l.Code.StartsWith("en", StringComparison.Ordinal)), "no 繁體中文, no English");
        foreach (string code in new[] { "zh-CN", "ja", "ko", "de", "es", "fr", "ru", "ar", "fa", "he", "ur" })
            True(listed.Any(l => l.Code == code), code + " is listed");
        // V1.0.0 (R8 A, the user 2026-12-27 「照這個方式改」): no language is left untranslated, so every one of the 53 is listed
        // with 80% or more (was: the first language under 80% is not listed)
        foreach (string code in S658Full)
            True(listed.Any(l => l.Code == code) && ShellView.LanguageShare(code) >= ShellView.ListedShare, code + " is listed, with 80% or more");
        Eq(S658Full.Length, listed.Count, "all 53 and nothing else");

        var (window, vm, view) = OpenR1();
        try
        {
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            var picker = view.CurrentPage!.GetVisualDescendants().OfType<ComboBox>().Single(b => b.Name == "LangPicker");
            var items = picker.Items.OfType<ComboBoxItem>().ToList();
            Eq(listed.Count, items.Count, "the picker lists them");
            foreach (var item in items)
            {
                var l = UiLanguages.Find((string)item.Tag!)!;
                Eq(l.Native, item.Content, "its own name only: " + l.Code);
                Eq(FlowDirection.LeftToRight, item.FlowDirection, "from the left: " + l.Code);
                Eq(HorizontalAlignment.Left, item.HorizontalContentAlignment, "on the left: " + l.Code);
            }
            True(!items.Any(i => ((string)i.Content!).Contains('%')), "no shares");
        }
        finally { vm.SetLanguage(ShellText.Zh); CloseR1(window, vm); }
    }

    /// <summary>T711 (R1, R3, P4 A): 元件 shows no test_notes row and none of the hand-off buttons; the other five rows stay; a button that
    /// cannot be used is not shown. ComponentCenter still knows all six (the code stays).</summary>
    private static void T711Components()
    {
        Eq(6, ComponentCenter.Keys.Count, "ComponentCenter keeps all six");
        True(!ComponentCard.Shown("test_notes"), "test_notes is not shown");
        True(ComponentCenter.Keys.Where(k => k != "test_notes").All(ComponentCard.Shown), "the others are");

        var (window, vm, view) = OpenR1();
        try
        {
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => S678Card(view) is not null, 10);
            var card = S678Card(view)!;
            var names = card.GetVisualDescendants().OfType<Control>().Select(c => c.Name).Where(n => n is not null).ToHashSet();
            True(!names.Contains(ComponentNames.RowPrefix + "test_notes"), "no test_notes row");
            foreach (string key in new[] { "engine", "algo", "ocr", "glyphsense", "sync" })
                True(names.Contains(ComponentNames.RowPrefix + key), "row " + key);
            foreach (string gone in new[] { HandoffNames.GiveToTestNotes, HandoffNames.OpenFolder, "HandoffLaunchTestNotes", HandoffNames.Message })
                True(!names.Contains(gone), gone + " is not on the page");
            var words = string.Join("\n", card.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            foreach (string key in new[] { "handoff.testnotes", "handoff.folder" })
                True(!words.Contains(vm.T(key), StringComparison.Ordinal), vm.T(key) + " is not said");
            // codex678 #10: nothing runs now, so every button shown can be pressed; 清除 is only for test_notes, so it is shown nowhere
            Pump(() => true);
            var buttons = card.GetVisualDescendants().OfType<Border>().Where(b => b.Name?.StartsWith(ComponentNames.RowPrefix, StringComparison.Ordinal) == true)
                .SelectMany(row => row.GetVisualDescendants().OfType<Button>().Where(b => b.Name is ComponentNames.Set or ComponentNames.Test or ComponentNames.Clear).Select(b => (row, b))).ToList();
            True(buttons.Count > 0, "the rows have buttons");
            foreach (var (row, b) in buttons)
                True(!b.IsVisible || b.IsEnabled, $"{row.Name} {b.Name}: shown only when it can be used");
            True(!buttons.Any(x => x.b.Name == ComponentNames.Clear && x.b.IsVisible), "no 清除 shown");
            True(buttons.Any(x => x.b.Name == ComponentNames.Test && x.b.IsVisible), "測試 is shown where it can be used");
        }
        finally { CloseR1(window, vm); }
    }

    private static Control? S678Card(ShellView view) =>
        view.CurrentPage?.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == ComponentNames.Card);


    /// <summary>T712 (H1-H3 A): with the network off, 從 Hugging Face 找模型 (and the other buttons that go online) opens a window that asks;
    /// 取消 leaves it off and opens nothing; 允許上網並繼續 turns the switch on, saves it and goes on to the first-use note; a model's
    /// huggingface.co address in the search box goes straight to its files, anything else is a search word.</summary>
    private static void T712GoOnline()
    {
        Eq("org/m-GGUF", HuggingFace.RepoOf("https://huggingface.co/org/m-GGUF"), "a model's address");
        Eq("org/m-GGUF", HuggingFace.RepoOf("  https://huggingface.co/org/m-GGUF/tree/main?x=1 "), "with more after it");
        Eq("org/m-GGUF", HuggingFace.RepoOf("https://HuggingFace.co/org/m-GGUF/blob/main/m.gguf"), "a file's address: its model");
        foreach (string no in new[] { "qwen 2b", "http://huggingface.co/org/m", "https://huggingface.co.evil.com/org/m", "https://evil.com/org/m",
            "https://huggingface.co/datasets/org/d", "https://huggingface.co/spaces/org/s", "https://huggingface.co/org", "https://u:p@huggingface.co/org/m",
            "https://huggingface.co:8443/org/m", "https://huggingface.co/org/..", "https://huggingface.co/api/models",
            "https://huggingface.co/org//m", "https://huggingface.co/settings/profile", "https://huggingface.co/papers/abc", "https://huggingface.co/org/m/edit/x" })
            Eq(null, HuggingFace.RepoOf(no), "not a model's address: " + no);
        Eq("org/m", HuggingFace.RepoOf("https://huggingface.co/org/m/"), "a slash at the end");
        True(HuggingFace.LooksLikeAddress("https://other.example/m?token=x") && !HuggingFace.LooksLikeAddress("qwen 2b"), "an address is told from a search word");

        string chat = NewDir("s678-net");
        string sha = new('a', 64);
        var runtime = new S642Runtime(() => new ChatStart(new S643Model(), null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            var hf = new S648Handler((u, _) => u.AbsolutePath switch
            {
                "/api/models/org/m-GGUF/tree/main" => S648Answer(200, $$$"""[{"type":"file","path":"m.gguf","size":3,"lfs":{"oid":"{{{sha}}}","size":3}}]""", "application/json"),
                _ => S648Answer(404, ""),
            });
            hc.MakeWeb = _ => new WebAccess(hf);
            True(!hc.Network.Allowed, "off at first");
            var home = S644Home(view);
            home.ShowModels();
            Pump(() => S621Has(view, HN.HfOpen));
            S643Click(view, HN.HfOpen);
            Pump(() => S621Has(view, HN.NetAsk));
            True(S621Text(view, HN.NetAsk).Contains("huggingface.co", StringComparison.Ordinal), "the window says where it would connect");
            True(S621Has(view, HN.NetAskGo) && S621Has(view, HN.LaterOk), "允許上網並繼續 and 取消");
            S643Click(view, HN.LaterOk);
            Pump(() => !S621Has(view, HN.NetAsk));
            True(!hc.Network.Allowed && !ChatNetwork.Load(chat).Allowed, "取消: still off");
            True(!S621Has(view, HN.Explain) && !S621Has(view, HN.HfQuery), "and nothing opened");
            Eq(0, hf.Seen.Count, "nothing asked");

            home.ShowModels();
            Pump(() => S621Has(view, HN.HfOpen));
            S643Click(view, HN.HfOpen);
            Pump(() => S621Has(view, HN.NetAskGo));
            S643Click(view, HN.NetAskGo);
            Pump(() => S621Has(view, HN.Explain));
            True(hc.Network.Allowed && ChatNetwork.Load(chat).Allowed, "allowed and saved (the same switch as 設定 → 一般)");
            S643Click(view, HN.ExplainGo);
            Pump(() => S621Has(view, HN.Explain) && S621Text(view, HN.Explain).Contains(vm.T("chat.net.explain.download"), StringComparison.Ordinal));
            S643Click(view, HN.ExplainGo);
            Pump(() => S621Has(view, HN.HfQuery));
            Eq(0, hf.Seen.Count, "still nothing asked before a search");
            // codex678 #2: another address is not sent anywhere
            Named<TextBox>(view, HN.HfQuery).Text = "https://other.example/model?token=example";
            S643Click(view, HN.HfGo);
            Pump(() => (Named<TextBlock>(view, HN.HfState).Text ?? "").Contains(vm.T("chat.hf.badurl"), StringComparison.Ordinal), 5);
            Eq(0, hf.Seen.Count, "another address: nothing asked");
            // codex678 #7: a long address fits in the box
            string longRepo = "org/" + new string('m', 90);
            Named<TextBox>(view, HN.HfQuery).Text = "https://huggingface.co/" + longRepo;
            Eq("https://huggingface.co/" + longRepo, Named<TextBox>(view, HN.HfQuery).Text, "a long address is kept whole");
            Named<TextBox>(view, HN.HfQuery).Text = "https://huggingface.co/org/m-GGUF/tree/main";
            S643Click(view, HN.HfGo);
            Pump(() => S621Has(view, HN.HfFile(0)));
            True(hf.Seen.All(s => s.Url.AbsolutePath == "/api/models/org/m-GGUF/tree/main"), "an address: straight to the model's files, no search");
            CloseSheet(view);

            // the other buttons that go online ask the same way (H2 A): 讀網址
            Wait(hc.AllowNetwork(false));
            home.ShowFetch();
            Pump(() => S621Has(view, HN.NetAsk));
            True(!S621Has(view, HN.FetchSheet), "讀網址 asks first");
            S643Click(view, HN.LaterOk);
            Pump(() => !S621Has(view, HN.NetAsk));
            True(!hc.Network.Allowed, "still off");

            // codex678 #3: allowed but not saved: stays off
            File.WriteAllText(Path.Combine(chat, "network.json"), "{}");
            var held = new FileStream(Path.Combine(chat, "network.json"), FileMode.Open, FileAccess.Read, FileShare.None);
            try
            {
                home.ShowFetch();
                Pump(() => S621Has(view, HN.NetAskGo));
                S643Click(view, HN.NetAskGo);
                Pump(() => !S621Has(view, HN.NetAsk), 20);
                Pump(() => !hc.Network.Allowed, 20);
                True(!hc.Network.Allowed && !S621Has(view, HN.FetchSheet), "not saved: still off, nothing opened");
            }
            finally { held.Dispose(); }
        }
        finally { Close(window, vm); }
    }

    private static T Wait2<T>(Task<T> task)
    {
        Pump(() => task.IsCompleted, 10);
        return task.Result;
    }

    private static void CloseSheet(ShellView view)
    {
        S644Home(view).CloseOverlay();
        Pump(() => true);
    }

    /// <summary>T713 (P2, P3 A): a note under the input goes after a while; 模型管理 shows Leaf Studio's own models only as the cards, the list
    /// under them is only the models added (no 全部／內附／你加的 buttons), and says how to add one when there is none.</summary>
    private static void T713Layout()
    {
        string chat = NewDir("s678-layout");
        var runtime = new S642Runtime(() => new ChatStart(new S643Model(), null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        var was = HomeChatView.SaidFor;
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            HomeChatView.SaidFor = TimeSpan.FromMilliseconds(300);
            var home = S644Home(view);
            home.Say("chat.web.off");
            var status = Named<TextBlock>(view, HN.Status);
            True(status.IsVisible, "the note is shown");
            Pump(() => !status.IsVisible, 5);
            True(!status.IsVisible, "and goes by itself");

            home.ShowModels();
            Pump(() => S621Has(view, HN.ModelsSheet));
            foreach (string f in new[] { "all", "registered", "added" })
                True(!S621Has(view, HN.ModelFilter(f)), "no filter button " + f);
            // the models built in but not on Leaf Studio's official list are still listed (they are not a card above)
            var (models, _) = Wait2(vm.HomeChat.Models());
            var cards = Wait2(vm.HomeChat.Official()).Select(o => o.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int want = models.Count(m => !cards.Contains(m.Path));
            Pump(() => S621Has(view, HN.ModelsSheet) && (want == 0 || S621Has(view, HN.ModelUse(want - 1))));
            True(!S621Has(view, HN.ModelUse(want)), $"{want} listed, none twice");
            foreach (var o in cards)
                True(!view.GetVisualDescendants().OfType<Control>().Where(c => c.Name?.StartsWith("HomeChatModelUse", StringComparison.Ordinal) == true)
                    .Any(c => string.Concat(c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)).Contains(Path.GetFileNameWithoutExtension(o), StringComparison.OrdinalIgnoreCase)), "a card is not listed again: " + o);
            if (want == 0) True(S621Text(view, HN.ModelsSheet).Contains(vm.T("chat.v10.models.noadded"), StringComparison.Ordinal), "none: says how to add one");
        }
        finally { HomeChatView.SaidFor = was; Close(window, vm); }
    }

    /// <summary>T714 (user 2026-12-23「一起改」): the settings column is in the middle and wider; in a short window (1024×700) the hero takes
    /// less height, so the first row of tool cards shows its name without scrolling; a tall window draws the hero as before.</summary>
    private static void T714Room()
    {
        string chat = NewDir("s678-room"), shell = NewDir("s678-room-shell");
        var (window, vm, view) = S677Open(chat, shell);
        try
        {
            window.Width = 1280;
            window.Height = 850;
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => S678Card(view) is not null, 10);
            var column = (StackPanel)S678Card(view)!.Parent!;
            Eq(ShellView.SettingsWidth, column.MaxWidth, "the column is wider");
            Eq(HorizontalAlignment.Center, column.HorizontalAlignment, "and in the middle");
            Pump(() => true);
            var page = view.CurrentPage!;
            var at = column.TranslatePoint(new Avalonia.Point(0, 0), page);
            True(at is { } p && p.X > 100, "space on the left too at 1280: " + at);

            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Cards));
            var home = S644Home(view);
            Pump(() => true);
            True(!home.HeroLow, "tall: the hero as before");
            window.Width = 1024;
            window.Height = 700;
            Pump(() => home.HeroLow, 5);
            Pump(() => true);
            var scroll = Named<ScrollViewer>(view, HN.Cards);
            var cards = scroll.GetVisualDescendants().OfType<WrapPanel>().First(w => w.Children.Count >= 3 && w.Children[0] is Button);
            var first = cards.Children[0];
            var top = first.TranslatePoint(new Avalonia.Point(0, 0), scroll);
            True(top is { } t && t.Y + 90 <= scroll.Viewport.Height, $"short: the first card's name is seen ({top} in {scroll.Viewport.Height:0})");
            window.Height = 900;
            Pump(() => !home.HeroLow, 5);
            True(!home.HeroLow, "tall again: as before");
        }
        finally { Close(window, vm); }
    }
}
