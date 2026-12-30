using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Update;

namespace DuplexScanPDF.Shell.UI;

/// <summary>S6.83p (spec _handoff/S6_83p_AUTO_UPDATE_SPEC_zh_TW.md, U1-U4 all A): 設定 → 自動更新: the switch (off until 同意),
/// 延後 5 / 15 / 30 days (grey while off), the version list's address, 立即檢查 (any time: the person pressed it), and where it
/// goes, when it last looked, what it found and on which day it is to be installed.</summary>
public sealed partial class ShellView
{
    public static class UpdateNames
    {
        public const string Card = "UpdateCard", On = "UpdateOn", Off = "UpdateOff", Delay = "UpdateDelay", Url = "UpdateUrl", Check = "UpdateCheck",
            Where = "UpdateWhere", Last = "UpdateLast", Found = "UpdateFound", Said = "UpdateSaid", Consent = "UpdateConsent", Agree = "UpdateAgree",
            Cancel = "UpdateCancel", ConsentText = "UpdateConsentText",
            // S6.83q
            Install = "UpdateInstall", Back = "UpdateBack", Why = "UpdateWhy", OnClose = "UpdateOnClose", Ask = "UpdateAsk", AskText = "UpdateAskText",
            AskOk = "UpdateAskOk", AskCancel = "UpdateAskCancel", Due = "UpdateDue", DueText = "UpdateDueText", DueOnClose = "UpdateDueOnClose", DueLater = "UpdateDueLater",
            // V1.0.1 (U3, U4, U6 A)
            DueNow = "UpdateDueNow", DueOk = "UpdateDueOk", DueCancel = "UpdateDueCancel", StartInstall = "UpdateStartInstall", StartNot = "UpdateStartNot",
            // V1.0.1 (U1, U5 A)
            Getting = "UpdateGetting", Count = "UpdateCount", CountText = "UpdateCountText", CountCancel = "UpdateCountCancel";
    }

    private Border UpdateCard(AutoUpdater up)
    {
        var card = SettingsCard(_vm.T("update.card"));
        card.Card.Name = UpdateNames.Card;
        card.Add(Muted(_vm.T("update.about"), LeafMetrics.Small));

        var url = new TextBox { Name = UpdateNames.Url, Text = up.Url, PlaceholderText = _vm.T("update.url.hint"), MaxLength = 2000, MinWidth = 260, FlowDirection = FlowDirection.LeftToRight };
        AutomationProperties.SetName(url, _vm.T("update.url"));
        var delay = new ComboBox { Name = UpdateNames.Delay, MinWidth = 110 };
        foreach (int d in AutoUpdater.Delays)
            delay.Items.Add(new ComboBoxItem { Content = d == 0 ? _vm.T("update.days.none") : string.Format(CultureInfo.CurrentCulture, _vm.T("update.days"), d), Tag = d });
        delay.SelectedIndex = Math.Max(0, AutoUpdater.Delays.ToList().IndexOf(up.DelayDays));
        AutomationProperties.SetName(delay, _vm.T("update.delay"));
        var where = Muted("", LeafMetrics.Small);
        where.Name = UpdateNames.Where;
        var last = Muted("", LeafMetrics.Small);
        last.Name = UpdateNames.Last;
        var found = Muted("", LeafMetrics.Small);
        found.Name = UpdateNames.Found;
        var said = Muted("", LeafMetrics.Small);
        said.Name = UpdateNames.Said;
        said.TextWrapping = TextWrapping.Wrap;
        var check = new LeafButton(LeafButtonKind.Secondary, _vm.T("update.check"), prefs: _vm.Prefs, english: ShellText.EnglishBase(_vm.Language)) { Name = UpdateNames.Check };

        var consentText = new TextBlock { Name = UpdateNames.ConsentText, TextWrapping = TextWrapping.Wrap };
        consentText[!TextBlock.ForegroundProperty] = Res("Text");
        var agree = new LeafButton(LeafButtonKind.Primary, _vm.T("update.agree"), prefs: _vm.Prefs, english: ShellText.EnglishBase(_vm.Language)) { Name = UpdateNames.Agree };
        var cancel = new LeafButton(LeafButtonKind.Secondary, _vm.T("update.cancel"), prefs: _vm.Prefs, english: ShellText.EnglishBase(_vm.Language)) { Name = UpdateNames.Cancel };
        var consent = new Border
        {
            Name = UpdateNames.Consent, IsVisible = false, Padding = new Thickness(14, 10), CornerRadius = new CornerRadius(LeafMetrics.RowRadius),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = _vm.T("update.consent.title"), FontWeight = FontWeight.SemiBold },
                    consentText,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { agree, cancel } },
                },
            },
        };
        consent[!Border.BackgroundProperty] = Res("NcBar");

        bool quiet = false;
        Control? onOff = null;
        void ShowSwitch()
        {
            quiet = true;
            foreach (var r in onOff!.GetLogicalDescendants().OfType<RadioButton>()) r.IsChecked = r.Name == UpdateNames.On == up.On;
            quiet = false;
        }
        onOff = Choice(_vm.T("update.switch"), "update", new[]
        {
            (UpdateNames.On, _vm.T("settings.on"), up.On, (Action)(() =>
            {
                if (quiet || up.On) return;
                if (!up.Agreed)
                {
                    consentText.Text = up.Host is { } host ? string.Format(CultureInfo.CurrentCulture, _vm.T("update.consent.text"), host) : _vm.T("update.consent.nourl");
                    consent.IsVisible = true;
                    Dispatcher.UIThread.Post(ShowSwitch);          // stays 關 until 同意
                    return;
                }
                up.SetOn(true);
            })),
            (UpdateNames.Off, _vm.T("settings.off"), !up.On, () =>
            {
                if (quiet) return;
                consent.IsVisible = false;
                up.SetOn(false);
            }),
        });
        agree.Click += (_, _) =>
        {
            consent.IsVisible = false;
            up.Agree();
            ShowSwitch();
        };
        cancel.Click += (_, _) =>
        {
            consent.IsVisible = false;
            ShowSwitch();
        };
        delay.SelectionChanged += (_, _) => { if (delay.SelectedItem is ComboBoxItem { Tag: int d }) up.SetDelay(d); };

        // S6.83q (Q6 A): 立即安裝 whenever a checked download is there; 回到上一版 when one is kept (U6 A); each asks first
        var installer = _vm.Installer;
        var install = new LeafButton(LeafButtonKind.Primary, _vm.T("update.install.now"), prefs: _vm.Prefs, english: ShellText.EnglishBase(_vm.Language)) { Name = UpdateNames.Install };
        var back = new LeafButton(LeafButtonKind.Secondary, "", prefs: _vm.Prefs, english: ShellText.EnglishBase(_vm.Language)) { Name = UpdateNames.Back };
        var why = Muted("", LeafMetrics.Small);
        why.Name = UpdateNames.Why;
        why.TextWrapping = TextWrapping.Wrap;
        var onClose = Muted("", LeafMetrics.Small);
        onClose.Name = UpdateNames.OnClose;
        var askText = new TextBlock { Name = UpdateNames.AskText, TextWrapping = TextWrapping.Wrap };
        askText[!TextBlock.ForegroundProperty] = Res("Text");
        var askOk = new LeafButton(LeafButtonKind.Primary, _vm.T("update.ask.ok"), prefs: _vm.Prefs, english: ShellText.EnglishBase(_vm.Language)) { Name = UpdateNames.AskOk };
        var askCancel = new LeafButton(LeafButtonKind.Secondary, _vm.T("update.cancel"), prefs: _vm.Prefs, english: ShellText.EnglishBase(_vm.Language)) { Name = UpdateNames.AskCancel };
        var ask = new Border
        {
            Name = UpdateNames.Ask, IsVisible = false, Padding = new Thickness(14, 10), CornerRadius = new CornerRadius(LeafMetrics.RowRadius),
            Child = new StackPanel { Spacing = 8, Children = { askText, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { askOk, askCancel } } } },
        };
        ask[!Border.BackgroundProperty] = Res("NcBar");
        Func<DuplexScanPDF.Update.UpdateRequest>? asked = null;
        install.Click += (_, _) =>
        {
            if (installer is null || up.Found is not { } f || installer.WhyNotInstall() is not null) return;
            askText.Text = string.Format(CultureInfo.CurrentCulture, _vm.T("update.install.confirm"), f.Version)
                + (f.DataChange ? "\n" + string.Format(CultureInfo.CurrentCulture, _vm.T("update.install.datachange"), f.Version) : "");
            asked = () =>
            {
                up.MarkDataChange(f.DataChange ? f.Version : null);
                return installer.Install(restart: true);
            };
            ask.IsVisible = true;
        };
        back.Click += (_, _) =>
        {
            if (installer?.PreviousVersion is not { } previous || installer.WhyNotRollback() is not null) return;
            askText.Text = string.Format(CultureInfo.CurrentCulture, _vm.T("update.back.confirm"), previous)
                + (string.Equals(up.DataChangeVersion, up.Current, StringComparison.OrdinalIgnoreCase) ? "\n" + string.Format(CultureInfo.CurrentCulture, _vm.T("update.back.datachange"), up.Current) : "");
            asked = () => installer.Rollback(restart: true);
            ask.IsVisible = true;
        };
        askCancel.Click += (_, _) =>
        {
            ask.IsVisible = false;
            asked = null;
        };
        askOk.Click += (_, _) =>
        {
            ask.IsVisible = false;
            if (asked is { } make) LeaveForUpdate(make());
            asked = null;
        };

        string? urlProblem = null;
        void TakeUrl()
        {
            urlProblem = up.SetUrl(url.Text ?? "");
            Show();
        }
        url.LostFocus += (_, _) => TakeUrl();
        url.KeyDown += (_, e) => { if (e.Key == Key.Enter) { TakeUrl(); e.Handled = true; } };
        check.Click += async (_, _) =>
        {
            TakeUrl();
            if (urlProblem is not null) return;
            try { await up.Check(); }
            catch (OperationCanceledException) { }
        };

        void Show()
        {
            if (installer is not null)
            {
                string? whyNot = installer.WhyNotInstall();
                install.IsEnabled = whyNot is null && !up.Busy;
                why.IsVisible = up.Found is not null && whyNot is not null and not "update.install.none";
                why.Text = whyNot is null ? "" : _vm.T(whyNot);
                string? previous = installer.PreviousVersion;
                back.IsVisible = previous is not null;
                back.Content = previous is null ? "" : string.Format(CultureInfo.CurrentCulture, _vm.T("update.install.back"), previous);
                back.IsEnabled = previous is not null && installer.WhyNotRollback() is null;
                onClose.IsVisible = up.InstallOnClose && up.Found is not null;
                onClose.Text = up.Found is { } soon ? string.Format(CultureInfo.CurrentCulture, _vm.T("update.onclose.on"), soon.Version) : "";
            }
            delay.IsEnabled = up.On;
            check.IsEnabled = !up.Busy;
            where.Text = up.Host is { } host ? string.Format(CultureInfo.CurrentCulture, _vm.T("update.where"), host) : _vm.T("update.where.none");
            last.Text = up.LastCheck is { } at ? string.Format(CultureInfo.CurrentCulture, _vm.T("update.last"), at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)) : _vm.T("update.last.never");
            found.IsVisible = up.Found is not null;
            if (up.Found is { } f && up.InstallOn is { } on)
                found.Text = string.Format(CultureInfo.CurrentCulture, _vm.T((f.Downloaded is null ? "update.found.waiting" : "update.found.ready") + (up.DelayDays == 0 ? ".now" : "")), f.Version,
                    on.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), up.DelayDays);
            var s = urlProblem is { } bad ? new UpdateSaid(bad)
                : up.Busy && up.Downloading is { } getting ? new UpdateSaid("update.downloading", getting, up.DownloadPercent.ToString(CultureInfo.CurrentCulture),
                    (up.DownloadDone / 1048576.0).ToString("0.0", CultureInfo.CurrentCulture), (up.DownloadTotal / 1048576.0).ToString("0.0", CultureInfo.CurrentCulture))
                : up.Busy ? new UpdateSaid("update.checking") : up.Said;
            said.IsVisible = s is { Key.Length: > 0 };
            said.Text = s is null ? "" : string.Format(CultureInfo.CurrentCulture, _vm.T(s.Key), s.Args.Select(a => a.StartsWith("chat.web.", StringComparison.Ordinal) ? _vm.T(a) : a).ToArray<object>());
        }
        void Changed() => Dispatcher.UIThread.Post(Show);
        card.Card.AttachedToVisualTree += (_, _) => { up.Changed += Changed; Show(); };
        card.Card.DetachedFromVisualTree += (_, _) => up.Changed -= Changed;

        card.Add(onOff);
        card.Add(Row(_vm.T("update.delay"), delay));
        card.Add(consent);
        card.Add(Row(_vm.T("update.url"), url));
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        bottom.Children.Add(check);
        where.VerticalAlignment = VerticalAlignment.Center;
        bottom.Children.Add(where);
        card.Add(bottom);
        card.Add(last);
        card.Add(found);
        if (installer is not null)
        {
            card.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { install, back } });
            card.Add(why);
            card.Add(onClose);
            card.Add(ask);
        }
        card.Add(said);
        if (!up.HasKey) card.Add(Muted(_vm.T("update.nokey.note"), LeafMetrics.Small));
        Show();
        return card.Card;
    }

    /// <summary>S6.83q: closes the window the usual way (what is not saved is asked about; 取消 there means nothing is installed); once
    /// it has closed, LeafUpdate starts (<see cref="ShellViewModel.WindowClosed"/>).</summary>
    internal void LeaveForUpdate(DuplexScanPDF.Update.UpdateRequest request)
    {
        if (_window is not { } window) return;
        _vm.LeaveWith = request;
        window.Close();
        if (window.IsVisible) _ = WatchStay(window, request);
    }

    /// <summary>The closing was turned down (something not saved, and they stayed): nothing is installed. A wait, not a
    /// DispatcherTimer (S6.83p: those did not run in the tests' headless Avalonia).</summary>
    private async Task WatchStay(Window window, DuplexScanPDF.Update.UpdateRequest request)
    {
        do await Task.Delay(200);
        while (_closePending);
        if (window.IsVisible && ReferenceEquals(_vm.LeaveWith, request))
        {
            _vm.LeaveWith = null;          // they chose to stay
            _updateLeaving = false;
        }
    }

    private Border? _updateDue;
    private bool _updateClosedHooked, _updateShown;
    private CancellationTokenSource? _updateHealthy;

    /// <summary>S6.83q: the window is there: LeafUpdate's last result is said once; after a while the version counts as working (Q9 A);
    /// the card 「新版本可以安裝了」 comes when it is due (U5 A); the window's end starts LeafUpdate when asked.</summary>
    private void AttachUpdate(Window w)
    {
        if (!_updateClosedHooked)
        {
            _updateClosedHooked = true;
            w.Closed += (_, _) =>
            {
                _updateHealthy?.Cancel();
                _vm.WindowClosed();
            };
        }
        if (!_updateShown && _vm.UpdateMessage is { } said)
        {
            _updateShown = true;
            Dispatcher.UIThread.Post(() => ShowToast(said, 12000));
        }
        if (_updateHealthy is null)
        {
            _updateHealthy = new CancellationTokenSource();
            _ = Healthy(_vm.Services.UpdateHealthyAfter, _updateHealthy.Token);
        }
        if (_vm.Updates is { } up)
        {
            up.Changed -= OnUpdateChanged;
            up.Changed += OnUpdateChanged;
            ShowUpdateGetting();
            ShowUpdateReady();
            ShowUpdateDue();
        }
    }

    private async Task Healthy(TimeSpan after, CancellationToken cancel)
    {
        try
        {
            await Task.Delay(after, cancel);
            _vm.UpdateHealthy();
        }
        catch (OperationCanceledException) { }
    }

    private void DetachUpdate()
    {
        if (_vm.Updates is { } up) up.Changed -= OnUpdateChanged;
    }

    private void OnUpdateChanged() => Dispatcher.UIThread.Post(() =>
    {
        ShowUpdateGetting();
        ShowUpdateReady();
        ShowUpdateDue();
    });

    /// <summary>U5 A, Q7 A: 「新版本 x.y.z 可以安裝了」; V1.0.1 (U4 A): 立即更新 (asks first), 關閉後安裝, 之後再說 (a day); U6 A: left
    /// unanswered, the next start asks 「要先安裝嗎？」 with 安裝 and 先不要 instead. It never closes Leaf by itself.</summary>
    internal void ShowUpdateDue()
    {
        if (_vm.Updates is not { } up || _vm.Installer is not { } installer) return;
        bool due = up.AskInstall && installer.WhyNotInstall() is null && !_updateLeaving;          // not while it is leaving to install
        if (!due)
        {
            if (_updateDue is not null) _updateDue.IsVisible = false;
            _updateConfirm = false;
            return;
        }
        var f = up.Found!;
        if (_updateDue is null)
        {
            _updateDue = new Border
            {
                Name = UpdateNames.Due, Padding = new Thickness(16, 10), Margin = new Thickness(0, 12, 0, 0), CornerRadius = new CornerRadius(LeafMetrics.RowRadius),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, BorderThickness = new Thickness(1), ZIndex = 50,
            };
            _updateDue[!Border.BackgroundProperty] = Res("NcBar");
            _updateDue[!Border.BorderBrushProperty] = Res("NcAccent");
            AutomationProperties.SetName(_updateDue, _vm.T("update.card"));
            _root.Children.Add(_updateDue);
        }
        string mode = _updateConfirm ? "confirm" : up.AskAtStart ? "start" : "due";
        if (!_updateDue.IsVisible || !Equals(_updateDue.Tag, mode + "|" + f.Version))
        {
            _updateDue.Tag = mode + "|" + f.Version;
            _updateDue.Child = DueContent(up, installer, f, mode);
        }
        _updateDue.IsVisible = true;
        if (mode == "due") up.MarkShown(f.Version);
    }

    private bool _updateConfirm, _updateLeaving;

    private Control DueContent(AutoUpdater up, UpdateInstaller installer, UpdateFound f, string mode)
    {
        bool english = ShellText.EnglishBase(_vm.Language);
        LeafButton Button(LeafButtonKind kind, string key, string name, Action click)
        {
            var b = new LeafButton(kind, _vm.T(key), prefs: _vm.Prefs, english: english) { Name = name };
            b.Click += (_, _) => click();
            return b;
        }
        void Install()
        {
            _updateConfirm = false;
            _updateLeaving = true;
            up.Answer();
            up.MarkDataChange(f.DataChange ? f.Version : null);
            _updateDue!.IsVisible = false;
            LeaveForUpdate(installer.Install(restart: true));
        }
        string datachange = f.DataChange ? "\n" + string.Format(CultureInfo.CurrentCulture, _vm.T("update.install.datachange"), f.Version) : "";
        string text = mode switch
        {
            "confirm" => string.Format(CultureInfo.CurrentCulture, _vm.T("update.install.confirm"), f.Version) + datachange,
            "start" => string.Format(CultureInfo.CurrentCulture, _vm.T("update.start.text"), f.Version) + "\n"
                + string.Format(CultureInfo.CurrentCulture, _vm.T("update.install.confirm"), f.Version) + datachange,
            _ => string.Format(CultureInfo.CurrentCulture, _vm.T("update.due.text"), f.Version),
        };
        var line = new TextBlock { Name = UpdateNames.DueText, Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420 };
        line[!TextBlock.ForegroundProperty] = Res("Text");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { line } };
        if (mode == "confirm")
        {
            row.Children.Add(Button(LeafButtonKind.Primary, "update.ask.ok", UpdateNames.DueOk, Install));
            row.Children.Add(Button(LeafButtonKind.Secondary, "update.cancel", UpdateNames.DueCancel, () =>
            {
                _updateConfirm = false;
                ShowUpdateDue();
            }));
        }
        else if (mode == "start")
        {
            row.Children.Add(Button(LeafButtonKind.Primary, "update.start.install", UpdateNames.StartInstall, Install));
            row.Children.Add(Button(LeafButtonKind.Secondary, "update.start.not", UpdateNames.StartNot, () =>
            {
                up.Postpone();
                _updateDue!.IsVisible = false;
            }));
        }
        else
        {
            row.Children.Add(Button(LeafButtonKind.Primary, "update.due.now", UpdateNames.DueNow, () =>
            {
                _updateConfirm = true;
                ShowUpdateDue();
            }));
            // U5 A: its name stays DueOnClose (it begins as 關閉後安裝; T959 is not changed)
            row.Children.Add(Button(LeafButtonKind.Secondary, "update.due.afterwork", UpdateNames.DueOnClose, () => AfterWork(up, installer, f)));
            row.Children.Add(Button(LeafButtonKind.Secondary, "update.due.later", UpdateNames.DueLater, () =>
            {
                up.Postpone();
                _updateDue!.IsVisible = false;
            }));
        }
        return row;
    }

    /// <summary>V1.0.1 (U3 A): once a version is downloaded and checked, 「新版本 x.y.z 已下載好，可以安裝」 for about 6 s (once a version);
    /// clicking it opens 設定 › 自動更新.</summary>
    internal void ShowUpdateReady()
    {
        if (_vm.Updates is not { NewlyReady: { } version } up || up.Busy) return;
        up.MarkAnnounced(version);
        ShowToast(string.Format(CultureInfo.CurrentCulture, _vm.T("update.ready"), version), UpdateReadyMs, click: OpenUpdateSettings);
    }

    public const int UpdateReadyMs = 6000;

    /// <summary>設定, scrolled to 自動更新.</summary>
    internal void OpenUpdateSettings()
    {
        _vm.Navigate(ShellViewModel.SettingsKey);
        ScrollTo(() => this.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == UpdateNames.Card));
    }

    // ------------------------------------------------------------------ V1.0.1 (U1 A): the download at the bottom left
    private Button? _updateGetting;

    /// <summary>A small mark with a ring for how far it is; the tooltip says 「正在下載 x.y.z：45%」; a click opens 設定 › 自動更新.
    /// Only there while a version downloads.</summary>
    private Button UpdateGettingMark()
    {
        var ring = new DownloadRing { Width = 18, Height = 18 };
        ring[!DownloadRing.BrushProperty] = Res("NcAccent");
        var mark = new Button
        {
            Name = UpdateNames.Getting, IsVisible = false, Content = ring, Background = Brushes.Transparent, Padding = new Thickness(6, 3),
            Margin = new Thickness(12, 0, 0, 6), VerticalAlignment = VerticalAlignment.Center,
        };
        mark.Click += (_, _) => OpenUpdateSettings();
        return mark;
    }

    internal void ShowUpdateGetting()
    {
        if (_updateGetting is not { } mark) return;
        if (_vm.Updates is not { Downloading: { } version } up)
        {
            mark.IsVisible = false;
            return;
        }
        int percent = up.DownloadPercent;
        string said = string.Format(CultureInfo.CurrentCulture, _vm.T("update.getting"), version, percent.ToString(CultureInfo.CurrentCulture));
        ((DownloadRing)mark.Content!).Percent = percent;
        ToolTip.SetTip(mark, said);
        AutomationProperties.SetName(mark, said);
        mark.IsVisible = true;
    }

    /// <summary>An arrow down in a ring; the ring fills as the download goes on.</summary>
    internal sealed class DownloadRing : Control
    {
        public static readonly StyledProperty<int> PercentProperty = AvaloniaProperty.Register<DownloadRing, int>(nameof(Percent));
        public static readonly StyledProperty<IBrush?> BrushProperty = AvaloniaProperty.Register<DownloadRing, IBrush?>(nameof(Brush));

        static DownloadRing() => AffectsRender<DownloadRing>(PercentProperty, BrushProperty);

        public int Percent { get => GetValue(PercentProperty); set => SetValue(PercentProperty, value); }
        public IBrush? Brush { get => GetValue(BrushProperty); set => SetValue(BrushProperty, value); }

        public override void Render(DrawingContext context)
        {
            var brush = Brush ?? Brushes.Gray;
            double size = Math.Min(Bounds.Width, Bounds.Height), r = size / 2 - 1.5;
            var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
            context.DrawEllipse(null, new Pen(brush, 1.5) { LineCap = PenLineCap.Round }, c, r, r);
            var thin = new Pen(brush, 1.5, lineCap: PenLineCap.Round);
            context.DrawLine(thin, new Point(c.X, c.Y - r * 0.5), new Point(c.X, c.Y + r * 0.45));
            context.DrawLine(thin, new Point(c.X - r * 0.35, c.Y + r * 0.1), new Point(c.X, c.Y + r * 0.45));
            context.DrawLine(thin, new Point(c.X + r * 0.35, c.Y + r * 0.1), new Point(c.X, c.Y + r * 0.45));
            int p = Math.Clamp(Percent, 0, 100);
            if (p == 0) return;
            var thick = new Pen(brush, 3, lineCap: PenLineCap.Round);
            if (p >= 100)
            {
                context.DrawEllipse(null, thick, c, r, r);
                return;
            }
            double end = -Math.PI / 2 + 2 * Math.PI * p / 100;
            var arc = new StreamGeometry();
            using (var g = arc.Open())
            {
                g.BeginFigure(new Point(c.X, c.Y - r), false);
                g.ArcTo(new Point(c.X + r * Math.Cos(end), c.Y + r * Math.Sin(end)), new Size(r, r), 0, p > 50, SweepDirection.Clockwise);
                g.EndFigure(false);
            }
            context.DrawGeometry(null, thick, arc);
        }
    }

    // ------------------------------------------------------------------ V1.0.1 (U5 A): 目前工作完成後更新
    private int _updateCountRun;
    private Border? _updateCount;

    /// <summary>Seconds of 「10 秒後更新」 (the tests make them short).</summary>
    internal int UpdateCountFrom { get; set; } = 10;
    internal int UpdateTickMs { get; set; } = 1000;

    /// <summary>It is 關閉後安裝 from now on (closing Leaf meanwhile installs it too; 取消 leaves it so). Once no work goes on,
    /// 「10 秒後更新」 with 取消; then what is not saved is saved (or nothing is installed, and why is said), and Leaf closes,
    /// installs and starts again.</summary>
    private void AfterWork(AutoUpdater up, UpdateInstaller installer, UpdateFound f)
    {
        up.SetInstallOnClose(true);
        _updateDue!.IsVisible = false;
        int run = ++_updateCountRun;
        if (Works()) ShowToast(string.Format(CultureInfo.CurrentCulture, _vm.T("update.afterwork.wait"), f.Version), FadeToast.ShortMs);
        _ = CountDown(run, up, installer, f);
    }

    private bool Works() => _vm.WorkRuns() || BenchesBusy();

    private bool Counting(int run, AutoUpdater up, UpdateInstaller installer, UpdateFound f) =>
        run == _updateCountRun && _window is { IsVisible: true } && !_updateLeaving && !_closePending && up.InstallOnClose
        && up.Found is { Downloaded: not null } now && now.Version == f.Version && installer.WhyNotInstall() is null;

    private async Task CountDown(int run, AutoUpdater up, UpdateInstaller installer, UpdateFound f)
    {
        try
        {
            while (true)
            {
                while (Counting(run, up, installer, f) && Works()) await Task.Delay(Math.Max(50, UpdateTickMs / 2));
                for (int left = UpdateCountFrom; left > 0 && Counting(run, up, installer, f) && !Works(); left--)
                {
                    ShowCount(f, left);
                    await Task.Delay(UpdateTickMs);
                }
                if (!Counting(run, up, installer, f)) return;
                if (!Works()) break;          // work began meanwhile: it waits again
                HideCount();
            }
            HideCount();
            if (await SaveForUpdate() is { } why)
            {
                ShowToast(_vm.T(why), 12000, error: true);
                return;
            }
            if (!Counting(run, up, installer, f)) return;
            _updateLeaving = true;
            up.MarkDataChange(f.DataChange ? f.Version : null);
            LeaveForUpdate(installer.Install(restart: true));
        }
        finally
        {
            if (run == _updateCountRun) HideCount();
        }
    }

    private void ShowCount(UpdateFound f, int left)
    {
        if (_updateCount is null)
        {
            _updateCount = new Border
            {
                Name = UpdateNames.Count, Padding = new Thickness(16, 10), Margin = new Thickness(0, 12, 0, 0), CornerRadius = new CornerRadius(LeafMetrics.RowRadius),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, BorderThickness = new Thickness(1), ZIndex = 50,
            };
            _updateCount[!Border.BackgroundProperty] = Res("NcBar");
            _updateCount[!Border.BorderBrushProperty] = Res("NcAccent");
            AutomationProperties.SetName(_updateCount, _vm.T("update.card"));
            var line = new TextBlock { Name = UpdateNames.CountText, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420 };
            line[!TextBlock.ForegroundProperty] = Res("Text");
            var cancel = new LeafButton(LeafButtonKind.Secondary, _vm.T("update.cancel"), prefs: _vm.Prefs, english: ShellText.EnglishBase(_vm.Language)) { Name = UpdateNames.CountCancel };
            cancel.Click += (_, _) =>
            {
                _updateCountRun++;          // stays 關閉後安裝
                HideCount();
                ShowToast(string.Format(CultureInfo.CurrentCulture, _vm.T("update.onclose.on"), f.Version), FadeToast.ShortMs);
            };
            _updateCount.Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { line, cancel } };
            _root.Children.Add(_updateCount);
        }
        var text = (TextBlock)((StackPanel)_updateCount.Child!).Children[0];
        text.Text = string.Format(CultureInfo.CurrentCulture, _vm.T("update.count.text"), left.ToString(CultureInfo.CurrentCulture), f.Version)
            + (f.DataChange ? "\n" + string.Format(CultureInfo.CurrentCulture, _vm.T("update.install.datachange"), f.Version) : "");
        _updateCount.IsVisible = true;
    }

    private void HideCount()
    {
        if (_updateCount is not null) _updateCount.IsVisible = false;
    }

    /// <summary>What is not saved is saved first: the 工作台's files (each window) and a project's note. A translation or
    /// handwriting not saved is not saved without asking: nothing is installed then (the key of why), as when one cannot be saved.</summary>
    private async Task<string?> SaveForUpdate()
    {
        if (_vm.Translate?.HasUnsaved == true) return "update.save.translate";
        if (_vm.Notes?.Detail?.HasUnsavedInk == true) return "update.save.ink";
        if (_vm.Projects is { NoteDirty: true } p)
        {
            await p.SaveNote();
            if (p.NoteDirty) return "update.save.note";
        }
        return await SaveBenches() ? null : "update.save.files";
    }
}
