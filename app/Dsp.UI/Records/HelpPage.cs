using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Branding;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Records;

/// <summary>What the help page, the feedback window and the support prompt need from the shell (tests replace the
/// parts that touch the system).</summary>
public sealed class HelpServices
{
    public required Func<string, string> Text { get; init; }
    public required bool English { get; init; }
    /// <summary>Null = no records (the statistics tab shows zeros and its switches are disabled).</summary>
    public AppRecords? Records { get; init; }
    /// <summary>The Leaf version shown on the version tab (ShellViewModel.Version).</summary>
    public required string Version { get; init; }
    /// <summary>"zh-TW" / "en-US": the interface language and the system's (diagnostics, version tab).</summary>
    public required string UiLanguage { get; init; }
    public required string SystemLanguage { get; init; }
    /// <summary>Engine and Python service status codes for the diagnostics (null = OK); read when copied.</summary>
    public Func<string?> EngineStatus { get; init; } = () => null;
    public Func<string?> AlgoStatus { get; init; } = () => null;
    /// <summary>Puts text on the clipboard (tests capture it).</summary>
    public required Func<string, Task> CopyText { get; init; }
    /// <summary>Opens a folder with Windows' default program (created first when missing, as _open_folder_safe).</summary>
    public required Action<string> OpenFolder { get; init; }
    /// <summary>Where 儲存草稿 writes: a path the user picked, or null when cancelled (tests return a temp path).</summary>
    public required Func<Task<string?>> PickFeedbackFile { get; init; }

    internal string DataDir => Records?.DataDir ?? AppStore.DefaultDataDir();

    internal string DiagnosticsText() =>
        Diagnostics.Text(Version, AppInfo.Build.ToString(CultureInfo.InvariantCulture), UiLanguage, SystemLanguage, EngineStatus(), AlgoStatus());

    internal string Format(string key, params object[] args) => string.Format(CultureInfo.InvariantCulture, Text(key), args);
}

/// <summary>S4.13a spec 2.5 (community_ui._about_dialog and _help_menu as one page, nav entry 說明, D169 A): a header
/// (Leaf mark, "DuplexScanPDF {product version}", 開發測試版), four tabs (版本, 授權與第三方元件, 使用統計, 支持作者)
/// and a tool row (意見回饋…, 複製診斷資訊, 開啟錯誤記錄資料夾, 開啟設定資料夾). Long texts are selectable read-only
/// text that scrolls; buttons never leave the page at 1024 × 640. Contract and body by Claude (D173 B).</summary>
public sealed class HelpPage : UserControl
{
    public static class Names
    {
        public const string Page = "HelpPage", Tabs = "HelpTabs", TabVersion = "HelpTabVersion", TabLicence = "HelpTabLicence",
            TabStats = "HelpTabStats", TabSupport = "HelpTabSupport", VersionText = "HelpVersionText", LicenceText = "HelpLicenceText",
            SupportText = "HelpSupportText", Feedback = "HelpFeedback", Diagnostics = "HelpDiagnostics", Logs = "HelpLogs",
            Settings = "HelpSettings", Message = "HelpMessage", StatsOn = "HelpStatsOn", PromptOn = "HelpPromptOn",
            StatsReset = "HelpStatsReset", SupportFeedback = "HelpSupportFeedback", SupportStats = "HelpSupportStats", Byline = "HelpByline";
        /// <summary>The value of statistics row i (第一次使用 … 同步的其他電腦, the Tk order): StatPrefix + i.</summary>
        public const string StatPrefix = "HelpStat";
    }

    private static readonly string[] StatKeys =
        ["stats.first", "stats.last", "stats.launches", "stats.time", "stats.documents", "stats.exports", "stats.pages", "stats.translations", "stats.computers"];

    private readonly UiPrefs? _prefs;
    private readonly TabControl _tabs;
    private readonly TextBlock[] _stats = new TextBlock[9];
    private readonly CheckBox _statsOn, _promptOn;
    private readonly SelectableTextBlock _support;
    private readonly TextBlock _message;
    private bool _updating;

    public HelpPage(HelpServices services, UiPrefs? prefs = null)
    {
        Services = services;
        _prefs = prefs;
        Name = Names.Page;
        bool en = services.English;
        Confirm = q => RecordsUi.Ask(this, T("help.heading"), q, services.Text, prefs, en);
        ShowFeedback = w =>
        {
            if (TopLevel.GetTopLevel(this) is Window { IsVisible: true } owner) w.Show(owner);
            else w.Show();
        };

        // header
        var title = RecordsUi.Label("", T("app.title") + " " + services.Version, 19);
        title.FontWeight = FontWeight.SemiBold;
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        header.Children.Add(new LeafMarkView { Width = 32, Height = 32 });
        header.Children.Add(title);
        header.Children.Add(new LeafPill(T("help.dev"), PillKind.Status) { VerticalAlignment = VerticalAlignment.Center });
        // V1.0.0 (the user 2026-12-28: the author was hard to find): the author and the model's author under the title too
        var byline = RecordsUi.Label(Names.Byline, Colon(T("help.author") + "：" + AppInfo.Author + "　·　" + T("help.model.author") + "：" + AppInfo.ModelAuthor, en), 13);
        var top = new StackPanel { Spacing = 4 };
        top.Children.Add(header);
        top.Children.Add(byline);

        // version
        var version = new StringBuilder();
        version.Append(T("help.version")).Append('：').AppendLine(services.Version);
        version.Append(T("help.build")).Append('：').AppendLine(AppInfo.Build.ToString(CultureInfo.InvariantCulture));
        version.Append(T("help.status")).Append('：').AppendLine(T("help.status.value"));
        version.Append(T("help.language")).Append('：').AppendLine(services.UiLanguage);
        version.Append(T("help.dotnet")).Append('：').AppendLine(Environment.Version.ToString());
        version.Append(T("help.author")).Append('：').AppendLine(AppInfo.Author);
        version.Append(T("help.model.author")).Append('：').Append(AppInfo.ModelAuthor).Append(" (").Append(AppInfo.ModelPage).AppendLine(")");
        // V1.0.0 (R6 A): only Leaf Studio V1.0.0's own note; the Tk version's notes are no longer shown
        foreach (var (v, items) in AppInfo.LeafReleaseNotes(en))
        {
            version.AppendLine().AppendLine(v);
            foreach (string item in items) version.Append(Bullet(en)).AppendLine(item);
        }
        version.AppendLine().Append(T("workbench.about"));          // S6.61: 檔案總管 and 工作台
        var versionTab = Scroll(RecordsUi.LongText(Names.VersionText, AppInfo.OnScreen(Colon(version.ToString(), en), en)));

        // licence
        var licence = new StringBuilder();
        licence.AppendLine(T("help.notice.heading")).AppendLine().AppendLine(AppInfo.UsageNotice(en)).AppendLine();
        licence.AppendLine(T("help.thirdparty.heading"));
        foreach (var item in AppInfo.ThirdParty)
            licence.Append(Bullet(en)).Append(ShellText.Pick(en, item.Name, item.NameEn)).Append(" — ").Append(ShellText.Pick(en, item.Licence, item.LicenceEn))
                .Append(" — ").AppendLine(ShellText.Pick(en, item.Use, item.UseEn));
        licence.AppendLine().Append(AppInfo.ThirdPartyNote(en));
        var licenceTab = Scroll(RecordsUi.LongText(Names.LicenceText, AppInfo.OnScreen(licence.ToString(), en)));

        // statistics
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 18, RowSpacing = 4 };
        for (int i = 0; i < StatKeys.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var key = RecordsUi.Label("", T(StatKeys[i]));
            Grid.SetRow(key, i);
            grid.Children.Add(key);
            var value = RecordsUi.Label(Names.StatPrefix + i, "", token: "Muted");
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            grid.Children.Add(value);
            _stats[i] = value;
        }
        _statsOn = RecordsUi.Check(Names.StatsOn, T("stats.on"));
        _promptOn = RecordsUi.Check(Names.PromptOn, T("stats.prompt"));
        _statsOn.IsCheckedChanged += (_, _) => Switch(s => s.SetEnabled(_statsOn.IsChecked == true));
        _promptOn.IsCheckedChanged += (_, _) => Switch(s => s.SetPromptEnabled(_promptOn.IsChecked == true));
        var reset = RecordsUi.Button(Names.StatsReset, T("stats.reset"), LeafButtonKind.Secondary, prefs, en, async () =>
        {
            var current = ViewContinuation.Capture(this);
            if (Services.Records is not { } r || !await Confirm(T("stats.reset.ask")) || !current()) return;
            try { r.Stats.Reset(); }
            catch (Exception e) when (AppRecords.IsDiskProblem(e)) { }
            RefreshStats();
        });
        reset.IsEnabled = services.Records is not null;
        var statsTab = Scroll(new StackPanel
        {
            Spacing = 12,
            Children = { grid, _statsOn, _promptOn, reset, RecordsUi.Label("", T("stats.note"), LeafMetrics.Small, wrap: true, token: "Muted") },
        });

        // support
        _support = RecordsUi.LongText(Names.SupportText, "");
        var supportButtons = RecordsUi.Wrap(
            RecordsUi.Button(Names.SupportFeedback, T("support.feedback"), LeafButtonKind.Primary, prefs, en, OpenFeedback),
            RecordsUi.Button(Names.SupportStats, T("support.stats"), LeafButtonKind.Secondary, prefs, en, () => SelectTab(2)));
        var supportTab = Scroll(new StackPanel { Spacing = 16, Children = { _support, supportButtons } });

        _tabs = new TabControl { Name = Names.Tabs };
        AutomationProperties.SetName(_tabs, T("nav.help"));
        _tabs.Items.Add(Tab(Names.TabVersion, "help.tab.version", versionTab));
        _tabs.Items.Add(Tab(Names.TabLicence, "help.tab.licence", licenceTab));
        _tabs.Items.Add(Tab(Names.TabStats, "help.tab.stats", statsTab));
        _tabs.Items.Add(Tab(Names.TabSupport, "help.tab.support", supportTab));
        _tabs.SelectionChanged += (_, _) => { if (_tabs.SelectedIndex is 2 or 3) RefreshStats(); };

        // tools
        _message = RecordsUi.Label(Names.Message, "", LeafMetrics.Small, wrap: true, token: "Muted");
        _message.IsVisible = false;
        var tools = RecordsUi.Wrap(
            RecordsUi.Button(Names.Feedback, T("help.feedback"), LeafButtonKind.Secondary, prefs, en, OpenFeedback),
            RecordsUi.Button(Names.Diagnostics, T("help.diagnostics"), LeafButtonKind.Secondary, prefs, en, async () =>
            {
                try
                {
                    await Services.CopyText(Diagnostics.IncludeErrors(Services.DiagnosticsText()));
                    Show(T("help.diagnostics.done"));
                }
                catch (Exception e) when (e is InvalidOperationException or IOException)
                {
                    Diagnostics.Record(e);
                    Show(T("error.operation"));
                }
            }),
            RecordsUi.Button(Names.Logs, T("help.logs"), LeafButtonKind.Secondary, prefs, en, () => Open(AppStore.LogDir(Services.DataDir))),
            RecordsUi.Button(Names.Settings, T("help.settings"), LeafButtonKind.Secondary, prefs, en, () => Open(Services.DataDir)));

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), RowSpacing = 8, Margin = new Thickness(12, 6, 12, 10) };
        Control[] rows = [top, _tabs, tools, _message];
        for (int i = 0; i < rows.Length; i++)
        {
            Grid.SetRow(rows[i], i);
            root.Children.Add(rows[i]);
        }
        Content = root;
        RefreshStats();
    }

    public HelpServices Services { get; }

    /// <summary>Selects tab 0..3 (版本, 授權, 使用統計, 支持作者).</summary>
    public void SelectTab(int index)
    {
        _tabs.SelectedIndex = Math.Clamp(index, 0, 3);
        RefreshStats();
    }

    /// <summary>Asks a yes / no question (重設統計); tests replace it.</summary>
    public Func<string, Task<bool>> Confirm { get; set; }
    /// <summary>The feedback window last opened from this page (tests drive it), or null.</summary>
    public FeedbackWindow? Feedback { get; private set; }
    /// <summary>How the feedback window is shown (tests: Show without an owner).</summary>
    public Action<FeedbackWindow> ShowFeedback { get; set; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RefreshStats();
    }

    private void OpenFeedback()
    {
        Feedback = new FeedbackWindow(Services, _prefs);
        ShowFeedback(Feedback);
    }

    private void Open(string folder)
    {
        try
        {
            Services.OpenFolder(folder);
            Show(null);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            Show(T("help.folder.fail"));
        }
    }

    private void Show(string? message)
    {
        _message.Text = message ?? "";
        _message.IsVisible = !string.IsNullOrEmpty(message);
    }

    private void Switch(Action<UsageStats> change)
    {
        if (_updating || Services.Records is not { } r) return;
        try { change(r.Stats); }
        catch (Exception e) when (AppRecords.IsDiskProblem(e)) { }
        RefreshStats();
    }

    /// <summary>community_ui fill(): the nine values (read from the file; nothing is written), the switches and the
    /// support text.</summary>
    private void RefreshStats()
    {
        bool en = Services.English;
        var r = Services.Records;
        Companion companion;
        IReadOnlyDictionary<string, double> sum, c;
        int others;
        bool enabled, prompt;
        if (r is not null)
        {
            try { r.Stats.Reload(); }
            catch (Exception e) when (AppRecords.IsDiskProblem(e)) { }
            sum = r.Stats.Summary();
            c = r.Stats.Counters;
            others = r.Stats.OtherDevices;
            enabled = r.Stats.Enabled;
            prompt = r.Stats.PromptEnabled;
            companion = r.Stats.Companion(r.Now());
        }
        else
        {
            sum = c = new Dictionary<string, double>();
            others = 0;
            enabled = prompt = true;
            companion = new Companion(0, 0, 0, 0, 0, 0, 0, 0, 1, true);
        }
        double Get(IReadOnlyDictionary<string, double> d, string k) => d.TryGetValue(k, out double v) ? v : 0;
        string Count(double v) => v == Math.Floor(v) ? ((long)v).ToString(CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture);
        string Date(double v) => AppStore.Iso(v) is { Length: > 0 } s ? s : "—";
        string[] values =
        [
            Date(Get(c, "first_used")), Date(Get(c, "last_used")), Count(Get(sum, "launches")), AppStore.FormatDuration(Get(sum, "active_seconds"), en),
            Count(Get(sum, "documents_opened")), Count(Get(sum, "exports")), Count(Get(sum, "pages_exported")), Count(Get(sum, "translation_exports")),
            others.ToString(CultureInfo.InvariantCulture),
        ];
        for (int i = 0; i < values.Length; i++) _stats[i].Text = values[i];
        _updating = true;
        try
        {
            _statsOn.IsChecked = enabled;
            _promptOn.IsChecked = prompt;
            _statsOn.IsEnabled = _promptOn.IsEnabled = r is not null;
        }
        finally { _updating = false; }
        _support.Text = AppInfo.OnScreen(string.Concat(AppInfo.CompanionParts(companion, en).Select(p => p.Text)), en);
    }

    private TabItem Tab(string name, string key, Control content)
    {
        var tab = new TabItem { Name = name, Header = T(key), Content = content };
        AutomationProperties.SetName(tab, T(key));
        return tab;
    }

    private static ScrollViewer Scroll(Control content) => new()
    {
        Content = new Border { Padding = new Thickness(4, 12, 16, 12), Child = content },
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
    };

    /// <summary>English lines use ": " where the Chinese ones use "：".</summary>
    private static string Colon(string text, bool english) =>
        english ? text.Replace("：", ShellText.Get(ShellText.Lang(english), "punct.colon"), StringComparison.Ordinal) : text;

    /// <summary>S6.59: "・" in Chinese, "• " in English, the language's own bullet in the others.</summary>
    private static string Bullet(bool english) => ShellText.Get(ShellText.Lang(english), "punct.bullet");

    private string T(string key) => Services.Text(key);
}

/// <summary>S4.13a spec 2.6 (community_ui._feedback_window): category, text, 附上診斷資訊 (checked), 複製內容, 儲存草稿,
/// 關閉. Nothing is ever sent. The draft JSON has category, description, version, build, created_utc and, when
/// attached, diagnostics (Tk keys). Contract and body by Claude (D173 B).</summary>
public sealed class FeedbackWindow : Window
{
    public static class Names
    {
        public const string Window = "FeedbackWindow", Category = "FeedbackCategory", Body = "FeedbackBody", Attach = "FeedbackAttach",
            Copy = "FeedbackCopy", Save = "FeedbackSave", Close = "FeedbackClose", Message = "FeedbackMessage";
    }

    private readonly HelpServices _services;
    private readonly ComboBox _category;
    private readonly TextBox _body;
    private readonly CheckBox _attach;
    private readonly TextBlock _message;

    public FeedbackWindow(HelpServices services, UiPrefs? prefs = null)
    {
        Name = Names.Window;
        _services = services;
        bool en = services.English;
        RecordsUi.Dress(this, T("feedback.title"), 520);
        var heading = RecordsUi.Label("", T("feedback.heading"), LeafMetrics.Title);
        heading.FontWeight = FontWeight.SemiBold;
        _category = new ComboBox { Name = Names.Category, ItemsSource = AppInfo.FeedbackCategories(en).ToList(), SelectedIndex = 0, MinWidth = 220 };
        AutomationProperties.SetName(_category, T("feedback.category"));
        _body = new TextBox { Name = Names.Body, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 160 };
        AutomationProperties.SetName(_body, T("feedback.body"));
        _attach = RecordsUi.Check(Names.Attach, T("feedback.diagnostics"));
        _attach.IsChecked = true;
        _message = RecordsUi.Label(Names.Message, "", LeafMetrics.Small, wrap: true, token: "Accent");
        _message.IsVisible = false;
        var close = RecordsUi.Button(Names.Close, T("feedback.close"), LeafButtonKind.Secondary, prefs, en, Close);
        var copy = RecordsUi.Button(Names.Copy, T("feedback.copy"), LeafButtonKind.Secondary, prefs, en, async () => await CopyAsync());
        var save = RecordsUi.Button(Names.Save, T("feedback.save"), LeafButtonKind.Primary, prefs, en, async () => await SaveAsync());
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        buttons.Children.Add(close);
        var right = RecordsUi.Row(copy, save);
        Grid.SetColumn(right, 2);
        buttons.Children.Add(right);
        Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 10,
            Children =
            {
                heading, RecordsUi.Label("", T("feedback.intro"), LeafMetrics.Small, wrap: true, token: "Muted"), _category, _body, _attach,
                RecordsUi.Label("", T("feedback.warning"), LeafMetrics.Small, wrap: true, token: "Muted"), _message, buttons,
            },
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    /// <summary>community_ui content(): the draft, or null (and the message) when there is no text.</summary>
    private JsonObject? Draft()
    {
        string msg = (_body.Text ?? "").Trim();
        if (msg.Length == 0)
        {
            Show(T("feedback.empty"));
            return null;
        }
        var d = new JsonObject
        {
            ["category"] = _category.SelectedItem as string ?? AppInfo.FeedbackCategories(_services.English)[0],
            ["description"] = msg,
            ["version"] = _services.Version,
            ["build"] = AppInfo.Build,
            ["created_utc"] = RecordsUi.PythonUtcIso(DateTimeOffset.UtcNow),
        };
        if (_attach.IsChecked == true) d["diagnostics"] = _services.DiagnosticsText();
        return d;
    }

    private async Task CopyAsync()
    {
        if (Draft() is not { } d) return;
        string text = $"[{(string)d["category"]!}] DuplexScanPDF {(string)d["version"]!}\n{(string)d["description"]!}";
        if (d["diagnostics"] is { } diag) text += "\n\n---\n" + (string)diag!;
        await _services.CopyText(text);
        Show(T("feedback.copied"));
    }

    private async Task SaveAsync()
    {
        if (Draft() is not { } d) return;
        var current = ViewContinuation.Capture(this);
        string? path = await _services.PickFeedbackFile();
        if (string.IsNullOrEmpty(path) || !current()) return;
        try
        {
            File.WriteAllText(path, d.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
            Show(T("feedback.saved"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Diagnostics.Record(e, fileSystemOperation: true);
            Show(T("error.write"));
        }
    }

    private void Show(string text)
    {
        _message.Text = text;
        _message.IsVisible = true;
    }

    private string T(string key) => _services.Text(key);
}

/// <summary>S4.13a spec 2.8 (community_ui._show_support_prompt): a small window that never blocks the work; text by
/// reason, the companion line when there is a first use, 7 天內不要再提醒, 了解更多 (help page, 支持作者), 意見回饋…, 關閉;
/// Esc closes; closing with the box ticked snoozes 7 days; showing it counts PromptShown. Contract and body by Claude.</summary>
public sealed class SupportPromptWindow : Window
{
    public static class Names
    {
        public const string Window = "SupportPrompt", Reason = "SupportPromptReason", Snooze = "SupportPromptSnooze", More = "SupportPromptMore",
            Feedback = "SupportPromptFeedback", Close = "SupportPromptClose";
    }

    private readonly HelpServices _services;
    private readonly CheckBox _snooze;
    private bool _counted;

    public SupportPromptWindow(HelpServices services, string reason, UiPrefs? prefs = null)
    {
        Name = Names.Window;
        _services = services;
        bool en = services.English;
        RecordsUi.Dress(this, T("prompt.title"), 460);
        var thanks = RecordsUi.Label("", T("prompt.thanks"), LeafMetrics.Title);
        thanks.FontWeight = FontWeight.SemiBold;
        var body = new StackPanel { Margin = new Thickness(20), Spacing = 10 };
        body.Children.Add(thanks);
        body.Children.Add(RecordsUi.Label(Names.Reason, AppInfo.SupportReason(reason, en), wrap: true));
        if (services.Records is { } r)
        {
            Companion? c = null;
            try { c = r.Stats.Companion(r.Now()); }
            catch (Exception e) when (AppRecords.IsDiskProblem(e)) { }
            if (c is { FirstUsed: not 0 })
                body.Children.Add(RecordsUi.Label("", services.Format("prompt.companion", c.Days, c.Exports, c.Pages), wrap: true, token: "Accent"));
        }
        body.Children.Add(RecordsUi.Label("", T("prompt.body"), LeafMetrics.Small, wrap: true, token: "Muted"));
        body.Children.Add(RecordsUi.Label("", T("prompt.free"), LeafMetrics.Small, wrap: true, token: "Muted"));
        _snooze = RecordsUi.Check(Names.Snooze, T("prompt.snooze"));
        body.Children.Add(_snooze);
        var more = RecordsUi.Button(Names.More, T("prompt.more"), LeafButtonKind.Primary, prefs, en, () => MoreRequested?.Invoke());
        var feedback = RecordsUi.Button(Names.Feedback, T("prompt.feedback"), LeafButtonKind.Secondary, prefs, en, () => FeedbackRequested?.Invoke());
        var close = RecordsUi.Button(Names.Close, T("prompt.close"), LeafButtonKind.Secondary, prefs, en, Close);
        body.Children.Add(RecordsUi.Wrap(more, feedback, close));
        Content = body;
        Opened += (_, _) => Count();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closing += (_, _) =>
        {
            if (_snooze.IsChecked != true || _services.Records is not { } rec) return;
            try { rec.Stats.Snooze(AppStore.SnoozeDays, rec.Now()); }
            catch (Exception e) when (AppRecords.IsDiskProblem(e)) { }
        };
    }

    /// <summary>了解更多 / 意見回饋… ask the shell to open the help page (tab 3) or the feedback window.</summary>
    public Action? MoreRequested { get; set; }
    public Action? FeedbackRequested { get; set; }

    private void Count()
    {
        if (_counted || _services.Records is not { } r) return;
        _counted = true;
        try { r.Stats.PromptShown(r.Now()); }
        catch (Exception e) when (AppRecords.IsDiskProblem(e)) { }
    }

    private string T(string key) => _services.Text(key);
}

/// <summary>S4.13a spec 2.9 (community_ui._require_first_launch_notice, D171 A): the notice text, the check box, 同意並開始
/// (enabled only when ticked; writes the acceptance, then closes with <see cref="Accepted"/> true), 拒絕並退出 and the
/// window's own close (Accepted false: the shell then closes Leaf). Modal over Leaf's window. Contract and body by Claude.</summary>
public sealed class NoticeWindow : Window
{
    public static class Names
    {
        public const string Window = "NoticeWindow", Text = "NoticeText", Check = "NoticeCheck", Accept = "NoticeAccept", Decline = "NoticeDecline",
            Message = "NoticeMessage";
    }

    public NoticeWindow(Dsp.CommunityPreferences prefs, Func<string, string> text, bool english, Func<DateTimeOffset> utcNow, UiPrefs? ui = null)
    {
        Name = Names.Window;
        RecordsUi.Dress(this, text("notice.title"), 680);
        var heading = RecordsUi.Label("", text("notice.heading"), LeafMetrics.Title);
        heading.FontWeight = FontWeight.SemiBold;
        var notice = new ScrollViewer
        {
            MaxHeight = 380,
            Content = new Border { Padding = new Thickness(4, 4, 16, 4), Child = RecordsUi.LongText(Names.Text, AppInfo.OnScreen(AppInfo.UsageNotice(english), english)) },
        };
        var check = RecordsUi.Check(Names.Check, text("notice.check"));
        var message = RecordsUi.Label(Names.Message, "", LeafMetrics.Small, wrap: true, token: "Warn");
        message.IsVisible = false;
        var accept = RecordsUi.Button(Names.Accept, text("notice.accept"), LeafButtonKind.Primary, ui, english, () =>
        {
            if (check.IsChecked != true) return;
            if (!prefs.AcceptNotice(utcNow()))
            {
                message.Text = string.Format(CultureInfo.InvariantCulture, text("notice.save.fail"), prefs.FilePath);
                message.IsVisible = true;
                return;
            }
            Accepted = true;
            Close();
        });
        accept.IsEnabled = false;
        check.IsCheckedChanged += (_, _) => accept.IsEnabled = check.IsChecked == true;
        var decline = RecordsUi.Button(Names.Decline, text("notice.decline"), LeafButtonKind.Secondary, ui, english, Close);
        var buttons = RecordsUi.Row(decline, accept);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children = { heading, notice, check, message, buttons } };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
    }

    public bool Accepted { get; private set; }
}
