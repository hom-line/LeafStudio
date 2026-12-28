using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.48 (spec 3, N1-N7 A): the reading browser and downloader panel, 讀網址, Hugging Face, cloud models, the network switch and
/// the first-use notes.</summary>
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public const string SetNetwork = "HomeChatSetNetwork", CloudRow = "HomeChatCloudRow", CloudAdd = "HomeChatCloudAdd", CloudSheet = "HomeChatCloudSheet",
            CloudName = "HomeChatCloudName", CloudUrl = "HomeChatCloudUrl", CloudModelName = "HomeChatCloudModel", CloudContext = "HomeChatCloudContext", CloudKey = "HomeChatCloudKey", CloudTest = "HomeChatCloudTest",
            CloudSave = "HomeChatCloudSave", CloudForget = "HomeChatCloudForget", CloudBar = "HomeChatCloudBar", CloudConsent = "HomeChatCloudConsent", CloudAgree = "HomeChatCloudAgree",
            Explain = "HomeChatExplain", ExplainGo = "HomeChatExplainGo", NetAsk = "HomeChatNetAsk", NetAskGo = "HomeChatNetAskGo", ExplainSkip = "HomeChatExplainSkip", AttachUrl = "HomeChatAttachUrl", FetchSheet = "HomeChatFetchSheet",
            FetchUrl = "HomeChatFetchUrl", FetchGo = "HomeChatFetchGo", Web = "HomeChatWeb", WebClose = "HomeChatWebClose", WebBrowse = "HomeChatWebBrowse",
            WebDownloads = "HomeChatWebDownloads", WebAddress = "HomeChatWebAddress", WebGo = "HomeChatWebGo", WebBack = "HomeChatWebBack", WebForward = "HomeChatWebForward",
            WebReload = "HomeChatWebReload", WebStop = "HomeChatWebStop", WebStar = "HomeChatWebStar", WebSummary = "HomeChatWebSummary", WebSave = "HomeChatWebSave",
            WebNewTab = "HomeChatWebNewTab", WebMarks = "HomeChatWebMarks", WebMarksMenu = "HomeChatWebMarksMenu", WebClearHistory = "HomeChatWebClearHistory",
            WebPage = "HomeChatWebPage", WebState = "HomeChatWebState", WebTitle = "HomeChatWebTitle", DlUrl = "HomeChatDlUrl", DlGo = "HomeChatDlGo", DlClear = "HomeChatDlClear",
            HfOpen = "HomeChatHfOpen", HfSheet = "HomeChatHfSheet", HfQuery = "HomeChatHfQuery", HfGo = "HomeChatHfGo", HfState = "HomeChatHfState", HfBack = "HomeChatHfBack";
        public static string CloudItem(int i) => "HomeChatCloudItem" + i.ToString(CultureInfo.InvariantCulture);
        public static string CloudRemove(int i) => "HomeChatCloudRemove" + i.ToString(CultureInfo.InvariantCulture);
        public static string ModelCloud(int i) => "HomeChatModelCloud" + i.ToString(CultureInfo.InvariantCulture);
        public static string WebTab(int i) => "HomeChatWebTab" + i.ToString(CultureInfo.InvariantCulture);
        public static string WebTabClose(int i) => "HomeChatWebTabClose" + i.ToString(CultureInfo.InvariantCulture);
        public static string WebLink(int i) => "HomeChatWebLink" + i.ToString(CultureInfo.InvariantCulture);
        public static string WebMark(int i) => "HomeChatWebMark" + i.ToString(CultureInfo.InvariantCulture);
        public static string DlItem(int i) => "HomeChatDlItem" + i.ToString(CultureInfo.InvariantCulture);
        public static string DlCancel(int i) => "HomeChatDlCancel" + i.ToString(CultureInfo.InvariantCulture);
        public static string HfModel(int i) => "HomeChatHfModel" + i.ToString(CultureInfo.InvariantCulture);
        public static string HfFile(int i) => "HomeChatHfFile" + i.ToString(CultureInfo.InvariantCulture);
    }

    public const double WebWidth = 460;
    /// <summary>agy648 #15: lines of a page drawn at most (the rest is in 摘要 and 讀網址).</summary>
    public const int MaxShownLines = 800;
    public const int MaxTabs = 8;

    // ---------------------------------------------------------------- the switch and the first-use notes (N7 A)

    /// <summary>The network is off: says so (and where to turn it on). True when it is on.</summary>
    /// <summary>S6.78 (H1, H2 A): <paramref name="go"/> now when Leaf Studio may go online; else a window asks first (允許上網並繼續 turns on
    /// the same switch as 設定 → 一般, then goes on). Before, only a line at the bottom of the page said the switch was off.</summary>
    private void Online(Action go)
    {
        if (_vm.Network.Allowed) { go(); return; }
        Window(Names.NetAsk, _t("chat.net.ask.title"), ChatLook.Text(_t("chat.net.ask"), LeafMetrics.Body, "Text", wrap: true), 460,
            Row(Plain(Names.LaterOk, "chat.v10.cancel", CloseOverlay), Primary(Names.NetAskGo, "chat.net.ask.go", () => Run(async () =>
            {
                // codex678 #1, copilot678 #1: goes on only if this window is still the one shown when the switch is saved
                int turn = _overlayTurn;
                bool saved = await _vm.AllowNetwork(true);
                if (Still(turn)) CloseOverlay();
                else return;
                if (!saved) { Say("settings.chat.savefailed"); return; }
                ShowCounts();
                go();
            }))));
    }

    /// <summary>The first time a feature is used: where it connects and what it sends; <paramref name="go"/> only after 知道了，繼續.</summary>
    private void Explain(string feature, Action go) => Online(() => ExplainOnline(feature, go));

    private void ExplainOnline(string feature, Action go)
    {
        if (_vm.Explained(feature)) { go(); return; }
        var skip = new CheckBox { Name = Names.ExplainSkip, Content = _t("chat.net.skip"), IsChecked = true };
        AutomationProperties.SetName(skip, _t("chat.net.skip"));
        Window(Names.Explain, _t("chat.net.explain.title"), Stack(10, ChatLook.Text(_t("chat.net.explain." + feature), LeafMetrics.Body, "Text", wrap: true), skip), 500,
            Row(Plain(Names.LaterOk, "chat.v10.cancel", CloseOverlay), Primary(Names.ExplainGo, "chat.net.go", () =>
            {
                bool remember = skip.IsChecked == true;
                CloseOverlay();
                if (remember) Run(async () => { await _vm.MarkExplained(feature); });
                go();
            })));
    }

    private Control NetworkRow()
    {
        var on = new CheckBox { Name = Names.SetNetwork, Content = _t("chat.net.allow"), IsChecked = _vm.Network.Allowed };
        AutomationProperties.SetName(on, _t("chat.net.allow"));
        on.IsCheckedChanged += (_, _) => Run(async () =>
        {
            if (!await _vm.AllowNetwork(on.IsChecked == true)) Say("settings.chat.savefailed");
            ShowCounts();
        });
        return Field(_t("chat.net.title"), Stack(6, on, ChatLook.Text(_t("chat.net.about"), LeafMetrics.Small, "Muted", wrap: true)));
    }

    // ---------------------------------------------------------------- cloud models (N6 A)

    private readonly TextBlock _cloudBar = MakeCloudBar();
    private readonly Control _localTag;
    private int _hfTurn;
    private readonly StackPanel _dlList = new() { Spacing = 8 };

    private static TextBlock MakeCloudBar()
    {
        var t = new TextBlock { Name = Names.CloudBar, IsVisible = false, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeight.SemiBold };
        t[!TextBlock.ForegroundProperty] = ChatLook.Res("Red");
        t[!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small + 1);
        return t;
    }

    /// <summary>A cloud model chosen: always the red line "這段對話會送到外部服務" above the bar.</summary>
    private void ShowCloudBar()
    {
        // agy649 #6: side by side with a cloud model as B: the same red line
        var c = _vm.CloudNow ?? (_vm.Comparing ? _vm.CompareCloud : null);
        _cloudBar.IsVisible = c is not null;
        if (c is null) return;
        _cloudBar.Text = string.Format(CultureInfo.CurrentCulture, _t("chat.cloud.bar"), c.Host) + (_vm.Network.Allowed ? "" : " " + _t("chat.web.off"));
        AutomationProperties.SetName(_cloudBar, _cloudBar.Text);
    }

    /// <summary>Before the first question of a conversation to a cloud model: asks (N6 A). <paramref name="go"/> after 同意.</summary>
    private bool CloudReady(Action go)
    {
        if (!_vm.Prefs.Model.StartsWith(ChatNetwork.CloudPrefix, StringComparison.Ordinal)) return true;
        if (_vm.CloudNow is not { } c) { Say("chat.cloud.gone"); return false; }
        if (!_vm.Network.Allowed) { Online(() => { if (CloudReady(go)) go(); }); return false; }          // codex678 #5: then the agreement
        if (!_vm.CloudNeedsConsent) return true;
        Explain("cloud", () => Window(Names.CloudConsent, _t("chat.cloud.consent.title"),
            ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.cloud.consent"), c.Name, c.Host), LeafMetrics.Body, "Text", wrap: true), 500,
            Row(Plain(Names.LaterOk, "chat.v10.cancel", CloseOverlay), Primary(Names.CloudAgree, "chat.cloud.agree", () =>
            {
                CloseOverlay();
                _vm.AgreeCloud();
                go();
            }))));
        return false;
    }

    /// <summary>設定 → 取樣: the cloud models, each to change or remove; 新增.</summary>
    private Control CloudRow()
    {
        var list = Stack(4);
        list.Name = Names.CloudRow;
        for (int i = 0; i < _vm.Network.Clouds.Count; i++)
        {
            var c = _vm.Network.Clouds[i];
            var edit = ChatLook.Button(Names.CloudItem(i), c.Name, ChatLook.IconText("globe", c.Name + " · " + c.Host + " · " + c.Model, LeafMetrics.Small + 1), "row",
                () => Explain("cloud", () => ShowCloudEditor(c)));
            var remove = ChatLook.Button(Names.CloudRemove(i), _t("chat.cloud.remove") + " " + c.Name, ChatIcons.Of("x", 14, "Muted"), "icon", () => Run(async () =>
            {
                await _vm.RemoveCloud(c.Id);
                ShowCounts();
                ShowSettings("sampling", true);
            }));
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            Grid.SetColumn(remove, 1);
            row.Children.AddRange([edit, remove]);
            list.Children.Add(row);
        }
        // agy648 #10: the first-use note comes before the editor (it would close it)
        var add = Plain(Names.CloudAdd, "chat.cloud.add", () => Explain("cloud", () => ShowCloudEditor(null)));
        add.IsEnabled = _vm.Network.Clouds.Count < ChatNetwork.MaxClouds;
        return Field(_t("chat.v10.set.cloud"), Stack(6, ChatLook.Text(_t("chat.cloud.about"), LeafMetrics.Small, "Muted", wrap: true), list, add));
    }

    private void ShowCloudEditor(CloudModel? was) => Run(async () =>
    {
        int turn = Turn();
        string tail = was is null ? "" : await _vm.KeyTail(was.Id);
        if (!Still(turn)) return;
        var name = Box(Names.CloudName, _t("chat.cloud.name"), was?.Name ?? "", max: ChatNetwork.MaxName);
        var url = Box(Names.CloudUrl, _t("chat.cloud.url"), was?.Url ?? "https://", max: ChatNetwork.MaxUrl);
        var model = Box(Names.CloudModelName, _t("chat.cloud.model"), was?.Model ?? "", max: 200);
        // S6.LH2 (C4 A): how much the service's model reads (the service does not always say)
        var context = new NumericUpDown
        {
            Name = Names.CloudContext, Minimum = ChatContext.CloudMin, Maximum = ChatContext.CloudMax, Increment = 1000, Value = was?.Context ?? ChatContext.CloudDefault,
            FormatString = "0", Width = 200, HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(context, _t("chat.cloud.context"));
        var key = Box(Names.CloudKey, _t("chat.cloud.key.tip"), "", max: 400);
        key.PasswordChar = '•';
        key.PlaceholderText = tail.Length > 0 ? string.Format(CultureInfo.CurrentCulture, _t("chat.cloud.key.kept"), tail) : _t("chat.cloud.key.tip");
        var state = ChatLook.Text("", LeafMetrics.Small, "Muted", wrap: true);
        CloudModel Now() => new(was?.Id ?? Guid.NewGuid().ToString("N")[..12], name.Text ?? "", (url.Text ?? "").Trim(), model.Text ?? "")
        {
            Context = (int)Math.Clamp(context.Value ?? ChatContext.CloudDefault, ChatContext.CloudMin, ChatContext.CloudMax),
        };
        var test = Plain(Names.CloudTest, "chat.cloud.test", () => Run(async () =>
        {
            if (!_vm.Network.Allowed) { Say("chat.web.off"); return; }          // inside the editor: its own window stays
            state.Text = _t("chat.cloud.testing");
            string? problem = await _vm.ProbeCloud(Now(), key.Text, CancellationToken.None);
            state.Text = problem is null ? _t("chat.cloud.ok") : _t(problem);
        }));
        var forget = Plain(Names.CloudForget, "chat.cloud.forget", () => Run(async () =>
        {
            if (was is not null && await _vm.SaveCloud(was, null, forget: true) is null) { key.PlaceholderText = _t("chat.cloud.key.tip"); state.Text = _t("chat.cloud.forgot"); }
        }));
        forget.IsEnabled = tail.Length > 0;
        Window(Names.CloudSheet, _t(was is null ? "chat.cloud.add" : "chat.cloud.edit"), Stack(10,
            ChatLook.Text(_t("chat.cloud.warn"), LeafMetrics.Small + 1, "Red", FontWeight.SemiBold, wrap: true),
            Field(_t("chat.cloud.name"), name), Field(_t("chat.cloud.url"), url), Field(_t("chat.cloud.model"), model),
            Field(_t("chat.cloud.context"), Stack(4, context, ChatLook.Text(_t("chat.cloud.context.about"), LeafMetrics.Small, "Muted", wrap: true))),
            Field(_t("chat.cloud.key"), Stack(4, key, forget)),
            Row(test), state), 520,
            Row(Plain(Names.LaterOk, "chat.v10.cancel", CloseOverlay), Primary(Names.CloudSave, "chat.cloud.save", () => Run(async () =>
            {
                string? problem = await _vm.SaveCloud(Now(), key.Text);
                if (problem is not null) { state.Text = _t(problem); return; }
                CloseOverlay();
                Say("chat.cloud.saved");
                ShowCounts();
            }))));
    });

    /// <summary>The model menu's cloud rows (after the local models).</summary>
    private void CloudRows(StackPanel list)
    {
        for (int i = 0; i < _vm.Network.Clouds.Count; i++)
        {
            var c = _vm.Network.Clouds[i];
            bool current = _vm.Prefs.Model == c.ModelId;
            var words = Stack(2, ChatLook.Text("☁ " + c.Name, LeafMetrics.Body, "Text", FontWeight.SemiBold),
                ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.cloud.line"), c.Host, c.Model), LeafMetrics.Small, "Red"));
            var b = ChatLook.Button(Names.ModelCloud(i), "☁ " + c.Name, words, "row", () => Online(() => Run(async () =>
            {
                await _vm.UseCloud(c);
                CloseOverlay();
                Say("chat.v10.model.chosen", "☁ " + c.Name);
                ShowCounts();
            })));
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            if (current) b[!Button.BackgroundProperty] = ChatLook.Res("Hover");
            list.Children.Add(b);
        }
    }

    // ---------------------------------------------------------------- 讀網址 (N3 A)

    internal void ShowFetch(string? address = null) => Online(() => ShowFetchOnline(address));

    private void ShowFetchOnline(string? address)
    {
        var box = Box(Names.FetchUrl, _t("chat.web.url"), address ?? "https://", max: 4000);
        var state = ChatLook.Text(_t("chat.web.fetch.about"), LeafMetrics.Small, "Muted", wrap: true);
        Window(Names.FetchSheet, _t("chat.web.fetch"), Stack(10, box, state), 520, Row(Plain(Names.LaterOk, "chat.v10.cancel", CloseOverlay),
            Primary(Names.FetchGo, "chat.web.fetch.go", () => Explain("fetch", () => Fetch(box.Text ?? "")))));
    }

    private void Fetch(string address) => Run(async () =>
    {
        CloseOverlay();
        Say("chat.web.reading");
        if (await _vm.FetchPage(address, CancellationToken.None) is { } problem) Say(problem);
        else Say("chat.web.attached");
    });

    // ---------------------------------------------------------------- the reading browser (N1 A) and the downloader (N4 A)

    private sealed class WebTab
    {
        public Uri? Url;
        public WebText? Page;
        public readonly List<Uri> Back = [], Forward = [];
        public string? Problem;
        public CancellationTokenSource? Loading;
    }

    private readonly List<WebTab> _tabs = [new()];
    private int _tab;
    private bool _webDownloads;
    private readonly Border _web;
    private readonly StackPanel _webBody = new() { Spacing = 8 };

    private WebTab Tab => _tabs[Math.Clamp(_tab, 0, _tabs.Count - 1)];

    /// <summary>The panel on the right (V10's place): 瀏覽 and 下載.</summary>
    private Border WebPanel()
    {
        var close = ChatLook.Button(Names.WebClose, _t("chat.home.result.close"), ChatIcons.Of("x", 16), "icon", () =>
        {
            foreach (var t in _tabs) t.Loading?.Cancel();
            _web!.IsVisible = false;
            Layout(Bounds.Width);
        });
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { ChatLook.Text(_t("chat.v10.feature.browser"), LeafMetrics.Title, "Text", FontWeight.SemiBold) } };
        Grid.SetColumn(close, 1);
        head.Children.Add(close);
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(14) };
        var scroll = new ScrollViewer { Content = _webBody, Margin = new Thickness(0, 8, 0, 0) };
        Grid.SetRow(scroll, 1);
        body.Children.AddRange([head, scroll]);
        var panel = ChatLook.Panel(body, 20, "Raised");
        panel.Name = Names.Web;
        panel.Width = WebWidth;
        panel.Margin = new Thickness(0, 10, 10, 10);
        panel.IsVisible = false;
        return panel;
    }

    /// <summary>agy648 #9: only the list is drawn again (what is typed in the address stays).</summary>
    private void DownloadsChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_web is { IsVisible: true } && _webDownloads) DrawDownloadList();
        OfficialChanged();
    });

    internal void ShowWeb(bool downloads = false)
    {
        if (_web is null) return;
        // S6.78 (H2 A, codex678 #4): browsing asks to go online; the panel still says why while it is off
        if (!downloads && !_vm.Network.Allowed) Online(() => { if (_web.IsVisible && !_webDownloads) DrawWeb(); });
        _webDownloads = downloads;
        _result.IsVisible = false;
        _web.IsVisible = true;
        Layout(Bounds.Width);
        DrawWeb();
    }

    private void DrawWeb()
    {
        _webBody.Children.Clear();
        var browse = Plain(Names.WebBrowse, "chat.web.browse", () => { _webDownloads = false; DrawWeb(); });
        var downloads = Plain(Names.WebDownloads, "chat.web.downloads", () => { _webDownloads = true; DrawWeb(); });
        (_webDownloads ? downloads : browse)[!Button.BackgroundProperty] = ChatLook.Res("Hover");
        _webBody.Children.Add(Row(browse, downloads));
        if (!_vm.Network.Allowed)
        {
            var off = ChatLook.Text(_t("chat.web.off"), LeafMetrics.Small + 1, "Muted", wrap: true);
            off.Name = Names.WebState;
            _webBody.Children.Add(off);
            return;
        }
        if (_webDownloads) DrawDownloads(); else DrawBrowse();
    }

    private void DrawBrowse()
    {
        // the tabs
        var tabs = new WrapPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < _tabs.Count; i++)
        {
            int k = i;
            string label = _tabs[i].Page?.Title is { Length: > 0 } t ? (t.Length > 18 ? t[..18] + "…" : t) : _t("chat.web.newtab");
            var b = ChatLook.Button(Names.WebTab(i), label, ChatLook.Text(label, LeafMetrics.Small), "chip", () => { _tab = k; DrawWeb(); });
            if (i == _tab) b[!Button.BackgroundProperty] = ChatLook.Res("AccentSoft");
            tabs.Children.Add(b);
            if (_tabs.Count > 1)
                tabs.Children.Add(ChatLook.Button(Names.WebTabClose(i), _t("chat.web.closetab") + " " + label, ChatIcons.Of("x", 12, "Muted"), "icon", () =>
                {
                    _tabs[k].Loading?.Cancel();
                    _tabs.RemoveAt(k);
                    _tab = Math.Clamp(_tab >= k ? _tab - 1 : _tab, 0, _tabs.Count - 1);
                    DrawWeb();
                }));
        }
        var add = ChatLook.Button(Names.WebNewTab, _t("chat.web.newtab"), ChatIcons.Of("plus", 14), "icon", () =>
        {
            if (_tabs.Count >= MaxTabs) { Say("chat.web.tabs"); return; }
            _tabs.Add(new WebTab());
            _tab = _tabs.Count - 1;
            DrawWeb();
        });
        tabs.Children.Add(add);
        _webBody.Children.Add(tabs);

        // the address and the buttons
        var tab = Tab;
        bool loading = tab.Loading is not null;
        var address = Box(Names.WebAddress, _t("chat.web.url"), tab.Url?.AbsoluteUri ?? "", max: 4000);
        address.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Typed(address.Text); } };
        var go = ChatLook.Button(Names.WebGo, _t("chat.web.go"), ChatIcons.Of("send", 14), "icon", () => Typed(address.Text));
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        Grid.SetColumn(go, 1);
        bar.Children.AddRange([address, go]);
        var back = ChatLook.Button(Names.WebBack, _t("chat.web.back"), ChatLook.Text("←", LeafMetrics.Body), "icon", () => Step(-1));
        back.IsEnabled = tab.Back.Count > 0 && !loading;
        var forward = ChatLook.Button(Names.WebForward, _t("chat.web.forward"), ChatLook.Text("→", LeafMetrics.Body), "icon", () => Step(1));
        forward.IsEnabled = tab.Forward.Count > 0 && !loading;
        var reload = loading
            ? ChatLook.Button(Names.WebStop, _t("chat.web.stop"), ChatIcons.Of("stop", 14), "icon", () => tab.Loading?.Cancel())
            : ChatLook.Button(Names.WebReload, _t("chat.web.reload"), ChatIcons.Of("refresh", 14), "icon", () => { if (tab.Url is { } u) Go(u, push: false); });
        reload.IsEnabled = loading || tab.Url is not null;
        var star = ChatLook.Button(Names.WebStar, _t("chat.web.star"), ChatLook.Text("☆", LeafMetrics.Body), "icon", () =>
        {
            if (tab.Page is not { } p) return;
            if (!_vm.Network.Bookmark(p.Title, p.Url)) { Say("chat.web.marks.full"); return; }
            Run(async () => Say(await _vm.SaveNetwork() ? "chat.web.starred" : "settings.chat.savefailed"));
        });
        star.IsEnabled = tab.Page is not null;
        Button? marks = null;
        marks = ChatLook.Button(Names.WebMarks, _t("chat.web.marks"), ChatIcons.Of("list", 14), "icon", () => Marks(marks!));
        var summary = ChatLook.Button(Names.WebSummary, _t("chat.web.summary"), ChatLook.Text("✨ " + _t("chat.web.summary"), LeafMetrics.Small), "chip", Summarize);
        var save = ChatLook.Button(Names.WebSave, _t("chat.web.save"), ChatLook.Text("📚 " + _t("chat.web.save"), LeafMetrics.Small), "chip", SavePage);
        summary.IsEnabled = save.IsEnabled = tab.Page is not null && !loading;
        _webBody.Children.Add(bar);
        _webBody.Children.Add(Row(back, forward, reload, star, marks, summary, save));

        // the page
        var state = ChatLook.Text(loading ? _t("chat.web.reading") : tab.Problem is { } pr ? _t(pr) : tab.Page is null ? _t("chat.web.empty") : "", LeafMetrics.Small, "Muted", wrap: true);
        state.Name = Names.WebState;
        state.IsVisible = state.Text!.Length > 0;
        _webBody.Children.Add(state);
        if (tab.Page is not { } page || loading) return;
        var content = Stack(6);
        content.Name = Names.WebPage;
        var title = ChatLook.Text(page.Title, LeafMetrics.Title, "Text", FontWeight.Bold, wrap: true);
        title.Name = Names.WebTitle;
        content.Children.Add(title);
        content.Children.Add(ChatLook.Text(WebAccess.Shown(page.Url) + (page.Cut ? " · " + _t("chat.web.cut") : ""), LeafMetrics.Small, "Muted", wrap: true));
        foreach (var line in page.Lines.Take(MaxShownLines))
        {
            var t = new SelectableTextBlock
            {
                Text = (line.Kind == "li" ? "• " : "") + line.Text, TextWrapping = TextWrapping.Wrap,
                FontWeight = line.Kind is "h1" or "h2" or "h3" ? FontWeight.SemiBold : FontWeight.Normal,
                FontFamily = line.Kind == "pre" ? new FontFamily("Consolas") : FontFamily.Default,
                Margin = new Thickness(line.Kind == "li" ? 12 : 0, line.Kind is "h1" or "h2" ? 8 : 0, 0, 0),
            };
            t[!TextBlock.ForegroundProperty] = ChatLook.Res("Text");
            if (line.Kind == "pre") t.FlowDirection = FlowDirection.LeftToRight;   // S6.58 (L4 A): code keeps its direction
            t[!TextBlock.FontSizeProperty] = LeafType.Of(line.Kind switch { "h1" => LeafMetrics.Title + 1, "h2" => LeafMetrics.Title, "h3" => LeafMetrics.Body + 1, _ => LeafMetrics.Small + 1 });
            content.Children.Add(t);
        }
        if (page.Links.Count > 0)
        {
            content.Children.Add(ChatLook.Text(_t("chat.web.links"), LeafMetrics.Small + 1, "Text", FontWeight.SemiBold));
            for (int i = 0; i < page.Links.Count && i < 200; i++)
            {
                var link = page.Links[i];
                string words = "[" + (i + 1).ToString(CultureInfo.InvariantCulture) + "] " + link.Text;
                var b = ChatLook.Button(Names.WebLink(i), words + " " + link.Url.Host, Stack(0, ChatLook.Text(words, LeafMetrics.Small, "AccentText", wrap: true),
                    ChatLook.Text(WebAccess.Shown(link.Url), LeafMetrics.Small - 1, "Muted", wrap: true)), "row", () => Go(link.Url));
                b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                content.Children.Add(b);
            }
        }
        _webBody.Children.Add(content);
    }

    /// <summary>What was typed: an address (https:// is added when it has none), never a search (N1 A).</summary>
    private void Typed(string? text)
    {
        text = (text ?? "").Trim();
        var url = WebAccess.Check(text);
        if (url is null && text.Length > 0 && !text.Contains(' ', StringComparison.Ordinal) && text.Contains('.', StringComparison.Ordinal) && !text.Contains("://", StringComparison.Ordinal))
            url = WebAccess.Check("https://" + text);
        if (url is null) { Say("chat.web.typeurl"); return; }
        Go(url);
    }

    internal void Go(Uri url, bool push = true) => Explain("browser", () =>
    {
        var tab = Tab;
        if (push && tab.Url is { } was && was != url) { tab.Back.Add(was); tab.Forward.Clear(); }
        Load(tab, url);
    });

    private void Step(int by)
    {
        var tab = Tab;
        var from = by < 0 ? tab.Back : tab.Forward;
        if (from.Count == 0 || tab.Url is not { } here) return;
        var to = from[^1];
        from.RemoveAt(from.Count - 1);
        (by < 0 ? tab.Forward : tab.Back).Add(here);
        Load(tab, to);
    }

    private void Load(WebTab tab, Uri url) => Run(async () =>
    {
        tab.Loading?.Cancel();
        var stop = tab.Loading = new CancellationTokenSource();
        tab.Url = url;
        tab.Problem = null;
        DrawWeb();
        try
        {
            var page = await _vm.ReadPage(url, stop.Token);
            if (!ReferenceEquals(tab.Loading, stop)) return;
            tab.Page = page;
            tab.Url = page.Url;
            _vm.Network.Visit(page.Title, page.Url, DateTimeOffset.Now);
            _ = _vm.SaveNetwork();
        }
        catch (WebProblem p) { if (ReferenceEquals(tab.Loading, stop)) { tab.Problem = p.Key; tab.Page = null; } }
        catch (OperationCanceledException) { if (ReferenceEquals(tab.Loading, stop)) tab.Problem = "chat.web.stopped"; }
        finally
        {
            if (ReferenceEquals(tab.Loading, stop)) tab.Loading = null;
            stop.Dispose();
            // agy648 #15: another tab's page does not redraw the one in front
            if (_web is { IsVisible: true } && ReferenceEquals(tab, Tab) && !_webDownloads) DrawWeb();
        }
    });

    /// <summary>Bookmarks and history in a menu; 清除歷史.</summary>
    private void Marks(Control anchor)
    {
        var body = Stack(4);
        body.Children.Add(ChatLook.Text(_t("chat.web.marks"), LeafMetrics.Small + 1, "Text", FontWeight.SemiBold));
        var n = _vm.Network;
        int k = 0;
        foreach (var (title, address) in n.Bookmarks.Select(b => (b.Title, b.Url)).Concat([("", "")]).Concat(n.History.Take(30).Select(h => (h.Title, h.Url))))
        {
            if (address.Length == 0) { body.Children.Add(ChatLook.Text(_t("chat.web.history"), LeafMetrics.Small + 1, "Text", FontWeight.SemiBold)); continue; }
            if (WebAccess.Check(address) is not { } u) continue;
            body.Children.Add(ChatLook.Button(Names.WebMark(k++), title, ChatLook.Text(title.Length > 50 ? title[..50] + "…" : title, LeafMetrics.Small), "row", () => { CloseOverlay(); Go(u); }));
        }
        body.Children.Add(Plain(Names.WebClearHistory, "chat.web.clearhistory", () => Run(async () =>
        {
            n.History.Clear();
            bool saved = await _vm.SaveNetwork();
            CloseOverlay();
            Say(saved ? "chat.web.cleared" : "settings.chat.savefailed");
        })));
        Menu(anchor, Names.WebMarksMenu, new ScrollViewer { Content = body, MaxHeight = 420 }, 320);
    }

    /// <summary>✨ 摘要: the page goes into the bar as an attachment with a question; nothing is sent until 送出.</summary>
    private void Summarize()
    {
        if (Tab.Page is not { } page) return;
        if (!_vm.AttachPage(WebReader.Attachment(page, DateTimeOffset.Now))) { Say("chat.home.attach.failed"); return; }
        _input.Text = _t("chat.web.summary.ask");
        _input.Focus();
        Say("chat.web.summary.ready");
    }

    /// <summary>📚 入庫: a draft note in the open project (the same card and 同意 as the tools; the person keeps it or not).</summary>
    private void SavePage()
    {
        if (Tab.Page is not { } page) return;
        if (_vm.Tools is not { Ready: true } tools || !_vm.ToolsOn) { Say("chat.web.save.bridge"); return; }
        if (tools.CurrentProject is not { } project) { Say("chat.web.save.project"); return; }
        string markdown = "網址：" + WebAccess.Shown(page.Url) + "\n\n抓取時間：" + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "\n\n" + page.Plain(WebReader.MaxChars);
        string title = page.Title.Length > 120 ? page.Title[..120] : page.Title;
        if (!_vm.RunTool("note.create_draft", project, new JsonObject { ["title"] = title, ["markdown"] = markdown }, "📚 " + _t("chat.web.save") + "：" + title))
            Say("chat.compact.busy");
    }

    private void DrawDownloads()
    {
        var url = Box(Names.DlUrl, _t("chat.web.url"), "https://", max: 4000);
        var go = Primary(Names.DlGo, "chat.download.go", () => Explain("download", () => Run(async () =>
        {
            if (WebAccess.Check(url.Text) is not { } u) { Say("chat.web.badurl"); return; }
            string name = Path.GetFileName(Uri.UnescapeDataString(u.AbsolutePath));
            if (name.Length == 0) name = "download";
            if (await AskSavePath(ChatExport.FileName(Path.GetFileNameWithoutExtension(name), Path.GetExtension(name).TrimStart('.') is { Length: > 0 } e ? e : "bin"), "downloads") is not { } path) return;
            if (_vm.Download(u.AbsoluteUri, path) is { } problem) Say(problem); else Say("chat.download.started");
            DrawWeb();
        })));
        _webBody.Children.Add(ChatLook.Text(_t("chat.download.about"), LeafMetrics.Small, "Muted", wrap: true));
        _webBody.Children.Add(Stack(6, url, go));
        _webBody.Children.Add(_dlList);
        DrawDownloadList();
    }

    private void DrawDownloadList()
    {
        _dlList.Children.Clear();
        var all = _vm.Downloads.All;
        for (int i = 0; i < all.Count; i++)
        {
            var d = all[i];
            int id = d.Id;
            string size = d.Total is { } t ? Size(d.Done) + " / " + Size(t) : Size(d.Done);
            string words = d.Model is not null ? ModelWords(d) : d.State switch
            {
                "running" => size + (d.Speed > 0 ? " · " + Size((long)d.Speed) + "/s" : ""),
                "failed" => _t(d.Problem ?? "chat.download.write"),
                _ => _t("chat.download." + d.State) + " · " + size + (d.Sha256 is { } sha ? "\n" + string.Format(CultureInfo.CurrentCulture, _t("chat.download.sha"), sha) : ""),
            };
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = d.Total is > 0 ? (double)(d.State == "verifying" ? d.Checked : d.Done) / d.Total.Value : 0, IsIndeterminate = d.State == "running" && d.Total is null, Height = 4 };
            bar.IsVisible = d.Active;
            var item = Stack(2, ChatLook.Text(d.Name, LeafMetrics.Small + 1, "Text", FontWeight.SemiBold), ChatLook.Text(words, LeafMetrics.Small, d.State == "failed" ? "Red" : "Muted", wrap: true), bar);
            item.Name = Names.DlItem(i);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            row.Children.Add(item);
            if (d.Active)
            {
                var cancel = ChatLook.Button(Names.DlCancel(i), _t(d.Model is null ? "chat.download.cancel" : "chat.official.pause") + " " + d.Name, ChatIcons.Of("x", 14, "Muted"), "icon", () => _vm.Downloads.Cancel(id));
                Grid.SetColumn(cancel, 1);
                row.Children.Add(cancel);
            }
            _dlList.Children.Add(row);
        }
        if (all.Any(d => !d.Active)) _dlList.Children.Add(Plain(Names.DlClear, "chat.download.clear", () => { _vm.Downloads.Clear(); DrawDownloadList(); }));
    }

    private static string Size(long bytes) => bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.00", CultureInfo.InvariantCulture) + " GB"
        : bytes >= 1L << 20 ? (bytes / (double)(1L << 20)).ToString("0.0", CultureInfo.InvariantCulture) + " MB"
        : (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB";

    // ---------------------------------------------------------------- Hugging Face (N5 A)

    /// <summary>agy648 #10: both first-use notes (searching, downloading) before the window (they would close it).</summary>
    internal void ShowHf() => Explain("hf", () => Explain("download", () => HfSheet("")));

    private void HfSheet(string query)
    {
        var box = Box(Names.HfQuery, _t("chat.hf.search"), query, max: 400);          // codex678 #7: room for a model's address
        var state = ChatLook.Text(_t("chat.hf.about"), LeafMetrics.Small, "Muted", wrap: true);
        state.Name = Names.HfState;
        var list = Stack(4);
        var go = Primary(Names.HfGo, "chat.hf.go", () => Run(async () =>
        {
            string q = (box.Text ?? "").Trim();
            if (q.Length == 0) return;
            // S6.78 (H3 A): a model's address goes straight to its files
            if (HuggingFace.RepoOf(q) is { } repo) { await HfFiles(new HfModel(repo, 0, 0, ""), q); return; }
            // codex678 #2: any other address is not sent anywhere as a search word
            if (HuggingFace.LooksLikeAddress(q)) { state.Text = _t("chat.hf.badurl"); return; }
            if (q.Length > HuggingFace.MaxQuery) q = q[..HuggingFace.MaxQuery];
            int turn = ++_hfTurn;
            state.Text = _t("chat.web.reading");
            list.Children.Clear();
            try
            {
                var models = await _vm.SearchHf(q, CancellationToken.None);
                // agy648 #15: an older search that ends later is not shown
                if (turn != _hfTurn) return;
                state.Text = models.Count == 0 ? _t("chat.hf.none") : string.Format(CultureInfo.CurrentCulture, _t("chat.hf.found"), models.Count);
                for (int i = 0; i < models.Count; i++)
                {
                    var m = models[i];
                    string line = string.Format(CultureInfo.CurrentCulture, _t("chat.hf.line"), m.Downloads, m.Likes, m.License.Length > 0 ? m.License : "—");
                    var b = ChatLook.Button(Names.HfModel(i), m.Repo, Stack(2, ChatLook.Text(m.Repo, LeafMetrics.Body, "Text", FontWeight.SemiBold), ChatLook.Text(line, LeafMetrics.Small, "Muted")),
                        "row", () => Run(() => HfFiles(m, q)));
                    b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    list.Children.Add(b);
                }
            }
            catch (WebProblem p) { state.Text = _t(p.Key); }
            catch (OperationCanceledException) { state.Text = _t("chat.web.stopped"); }
        }));
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; go.Command?.Execute(null); go.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); } };
        Window(Names.HfSheet, _t("chat.hf.title"), Stack(10, new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { box, Col(go, 1) } }, state, list), 620);
    }

    private static Control Col(Control c, int column)
    {
        Grid.SetColumn(c, column);
        return c;
    }

    private async Task HfFiles(HfModel model, string query)
    {
        var state = ChatLook.Text(_t("chat.web.reading"), LeafMetrics.Small, "Muted", wrap: true);
        state.Name = Names.HfState;
        var list = Stack(4);
        var back = Plain(Names.HfBack, "chat.hf.back", () => HfSheet(query));
        Window(Names.HfSheet, model.Repo, Stack(10, back, ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.hf.license"), model.License.Length > 0 ? model.License : "—"),
            LeafMetrics.Small, "Amber", wrap: true), state, list), 620);
        try
        {
            int turn = ++_hfTurn;
            var files = await _vm.HfFiles(model.Repo, CancellationToken.None);
            if (turn != _hfTurn) return;
            state.Text = files.Count == 0 ? _t("chat.hf.nofiles") : _t("chat.hf.pick");
            for (int i = 0; i < files.Count; i++)
            {
                var f = files[i];
                var b = ChatLook.Button(Names.HfFile(i), f.Name, Stack(2, ChatLook.Text(f.Name, LeafMetrics.Body, "Text", FontWeight.SemiBold),
                    ChatLook.Text(Size(f.Size) + (f.Sha256 is null ? " · " + _t("chat.hf.nohash") : ""), LeafMetrics.Small, "Muted")), "row", () => Run(async () =>
                    {
                        if (!_vm.Network.Allowed) { Say("chat.web.off"); return; }          // turned off while the list was shown
                        string folder = Path.Combine(_vm.ModelsFolder, "chat");
                        // agy648 #12: the name from Hugging Face made a safe file name
                        string name = ChatExport.FileName(Path.GetFileNameWithoutExtension(f.Name), "gguf");
                        if (await AskSavePath(name, folder) is not { } path) return;
                        if (_vm.DownloadHf(f, path) is { } problem) { state.Text = _t(problem); Say(problem); return; }
                        CloseOverlay();
                        Say("chat.hf.started", f.Name);
                        ShowWeb(downloads: true);
                    }));
                b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                list.Children.Add(b);
            }
        }
        catch (WebProblem p) { state.Text = _t(p.Key); }
        catch (OperationCanceledException) { state.Text = _t("chat.web.stopped"); }
    }
}
