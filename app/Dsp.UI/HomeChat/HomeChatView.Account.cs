using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>ACCOUNT_MENU A2 A: what the account row shows. <paramref name="Kind"/>: <c>guest</c>, <c>google</c> or <c>folder</c>;
/// <paramref name="Dot"/>: <c>off</c> (not synced), <c>synced</c>, <c>conflict</c> (copies were saved) or <c>busy</c>.</summary>
public sealed record HomeAccountLook(string Kind, string Name, string Dot)
{
    public static readonly HomeAccountLook Guest = new("guest", "", "off");
}

/// <summary>ACCOUNT_MENU (A1-A4 A): Leaf Chat's account row and menu, without knowing the sync itself. <c>Run</c> takes
/// <c>now</c>, <c>contents</c>, <c>folder</c>, <c>google</c>, <c>stop</c> or <c>window</c> and the control it was picked from.</summary>
public sealed class HomeAccount(Func<HomeAccountLook> look, Action<string, Control> run)
{
    public HomeAccountLook Look() => look();
    public void Run(string what, Control from) => run(what, from);

    /// <summary>The sync started, ended or its settings changed: the row looks again.</summary>
    public event Action? Changed;
    public void RaiseChanged() => Changed?.Invoke();
}

public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public const string Account = "HomeAccountRow", AccountCard = "HomeAccountCard", AccountMenu = "HomeAccountMenu", AccountItems = "HomeAccountItems", AccountPin = "HomeAccountPin",
            AccountAvatar = "HomeAccountAvatar", AccountDot = "HomeAccountDot", AccountName = "HomeAccountName", AccountKind = "HomeAccountKind",
            AccountSign = "HomeAccountSign", AccountNow = "HomeAccountNow", AccountContents = "HomeAccountContents", AccountFolder = "HomeAccountFolder",
            AccountStudio = "HomeAccountStudio", RailAccount = "HomeRailAccount";
    }

    /// <summary>The animation's length (A3 A: about 150 ms, only when 介面動畫 is on).</summary>
    internal static readonly TimeSpan AccountRise = TimeSpan.FromMilliseconds(150);

    private Control _acctFive = null!;
    private StackPanel _acctItems = null!;
    private Button _acctRow = null!, _acctPin = null!, _acctSign = null!, _acctNow = null!, _acctContents = null!;
    private TextBlock _acctLetter = null!, _acctName = null!, _acctKind = null!;
    private Ellipse _acctDot = null!;
    private Control _acctChevron = null!;
    private bool _acctOpen;
    // check fix (2026-12-28, the user watching the trial): the menu floats above the row (it was in the side bar, which then
    // ran past the window's bottom in a low window); the five go up into it when not kept open
    private Popup _popup = null!;
    private Border _popupCard = null!;
    private Panel _acctFoot = null!;
    private TopLevel? _watching;
    private Border _acctLine = null!;

    /// <summary>Tests: the floating menu (its content is not under the page while it is open).</summary>
    internal Popup AccountPopup => _popup;

    /// <summary>Tests: the menu is open (kept open: the account part is shown too).</summary>
    internal bool AccountOpen => _acctOpen;

    private bool AccountPinned => !Folded(Folds.Unpinned);

    private HomeAccountLook AccountLook() => _host.Account?.Look() ?? HomeAccountLook.Guest;

    /// <summary>ACCOUNT_MENU A1 A: the side bar's foot. From the top: the five rows (模型 … 設定, as before), the account part
    /// (帳號與同步 with 定住, then A4's items), the account row. Kept open (the default), the five are always shown, as before,
    /// and the row opens the account part; not kept open, the row opens both, rising from the bottom (A3 A).</summary>
    private Control BuildAccount(Control five)
    {
        _acctFive = five;
        Button Item(string name, string key, Action act)
        {
            var b = ChatLook.Button(name, _t(key), ChatLook.Text(_t(key), LeafMetrics.Body), "row", act);
            b.Padding = new Thickness(12, 7);
            // check fix: one that cannot be pressed yet is only fainter (the theme gave it a grey block, as if picked)
            b.Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
            b.Resources["ButtonBorderBrushDisabled"] = Brushes.Transparent;
            return b;
        }
        void Run(string what)
        {
            if (_host.Account is { } a) a.Run(what, _acctRow);
        }
        _acctSign = Item(Names.AccountSign, "sync.google", () => Run(AccountLook().Kind switch { "google" or "folder" => "stop", _ => "google" }));
        _acctNow = Item(Names.AccountNow, "sync.now", () => Run("now"));
        _acctContents = Item(Names.AccountContents, "sync.contents", () => Run("contents"));
        var folder = Item(Names.AccountFolder, "chat.account.folder", () => Run("folder"));
        var studio = Item(Names.AccountStudio, "chat.account.studio", () => _host.OpenSettings());
        _acctPin = ChatLook.Button(Names.AccountPin, "", ChatIcons.Of("pin", 14, "Muted"), "icon", () =>
        {
            Fold(Folds.Unpinned, AccountPinned);
            ShowAccount(animate: false);
        });
        (_acctPin.Width, _acctPin.Height) = (28, 28);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(12, 4, 4, 0) };
        var title = ChatLook.Text(_t("sync.title"), LeafMetrics.Small, "Muted", FontWeight.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(title);
        Grid.SetColumn(_acctPin, 1);
        head.Children.Add(_acctPin);
        var line = _acctLine = new Border { Height = 1, Margin = new Thickness(8, 4) };
        line[!Border.BackgroundProperty] = ChatLook.Res("Line");
        _acctItems = new StackPanel { Name = Names.AccountItems, Spacing = 0, Children = { line, head, _acctSign, _acctNow, _acctContents, folder, studio } };

        // the row: the letter in a circle, the name and the way (本機／Google／資料夾), the dot, the arrow (A2 A)
        _acctLetter = ChatLook.Text("", LeafMetrics.Body, "AccentText", FontWeight.SemiBold);
        (_acctLetter.HorizontalAlignment, _acctLetter.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        var avatar = new Border { Name = Names.AccountAvatar, Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Child = _acctLetter };
        avatar[!Border.BackgroundProperty] = ChatLook.Res("AccentSoft");
        _acctName = ChatLook.Text("", LeafMetrics.Body, "Text", FontWeight.SemiBold);
        _acctName.Name = Names.AccountName;
        _acctName.TextTrimming = TextTrimming.CharacterEllipsis;
        _acctKind = ChatLook.Text("", LeafMetrics.Small, "Muted");
        _acctKind.Name = Names.AccountKind;
        var words = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center, Children = { _acctName, _acctKind } };
        _acctDot = new Ellipse { Name = Names.AccountDot, Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        _acctChevron = ChatIcons.Of("chevron-up", 14, "Muted");
        var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 10 };
        rowGrid.Children.Add(avatar);
        Grid.SetColumn(words, 1);
        rowGrid.Children.Add(words);
        Grid.SetColumn(_acctDot, 2);
        rowGrid.Children.Add(_acctDot);
        var chevronBox = new ContentControl { Content = _acctChevron, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(chevronBox, 3);
        rowGrid.Children.Add(chevronBox);
        _acctRow = ChatLook.Button(Names.Account, "", rowGrid, "row", () =>
        {
            _acctOpen = !_acctOpen;
            ShowAccount(animate: _acctOpen);
        });
        _acctRow.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _acctRow.Padding = new Thickness(8, 6);

        // check fix 4 (the user watching): the five stay in the side bar. Moved into the floating menu (a window of its own)
        // they crashed Leaf (「InvalidateArrange on wrong LayoutManager」) when 定住 was pressed; the menu floats above them
        _acctLine.IsVisible = false;
        var menu = new StackPanel { Name = Names.AccountMenu, Spacing = 0, Children = { _acctItems } };
        // a pick closes the menu (定住 does not)
        menu.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (!_acctOpen || e.Source is Button { Name: Names.AccountPin }) return;
            CloseAccount();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        // not kept open: a pick among the five closes the menu too (縮成一排圖示 does not)
        five.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (!_acctOpen || AccountPinned || e.Source is Button { Name: Names.FoldFoot }) return;
            CloseAccount();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        // ACCOUNT_MENU segment 2 (B6 A): the 設定 page's card radius and background
        _popupCard = new Border { Name = Names.AccountCard, Child = menu, CornerRadius = new CornerRadius(LeafMetrics.CardRadius), Padding = new Thickness(6), BorderThickness = new Thickness(1), BoxShadow = ChatLook.Soft };
        _popupCard[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("NcCard");
        _popupCard[!Border.BorderBrushProperty] = ChatLook.Res("Line");
        ChatLook.ApplyTo(_popupCard);          // the floating layer is outside the page: its own copy of the colours
        _popup = new Popup
        {
            // check fix 2 (the user watching): not Avalonia's light dismiss, which also closed it when the window's activation
            // changed, so a real click on the row never opened it; a press elsewhere in the window and Esc are watched here
            PlacementTarget = _acctRow, Placement = PlacementMode.Top, VerticalOffset = -6, IsLightDismissEnabled = false,
            Child = _popupCard,
        };
        _popup.Closed += (_, _) =>
        {
            Watch(false);
            if (!_acctOpen) return;
            _acctOpen = false;          // closed by the system
            ShowAccount(animate: false);
        };
        var foot = _acctFoot = new StackPanel { Spacing = 0, Children = { five, _acctRow, _popup } };
        _popup.PlacementTarget = foot;          // above the five and the row: it covers neither
        void Esc(object? _, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || !_acctOpen) return;
            e.Handled = true;
            CloseAccount();
            _acctRow.Focus();
        }
        foot.KeyDown += Esc;
        _popupCard.KeyDown += Esc;
        if (_host.Account is { } account)
        {
            void Look() => Dispatcher.UIThread.Post(ShowAccountLook);
            foot.AttachedToVisualTree += (_, _) => { account.Changed -= Look; account.Changed += Look; ShowAccountLook(); };
            foot.DetachedFromVisualTree += (_, _) => account.Changed -= Look;
        }
        ShowAccount(animate: false);
        return foot;
    }

    /// <summary>While the menu is open: a press anywhere in the window but the row closes it (the press still does its own
    /// work); Esc closes it wherever the focus is.</summary>
    private void Watch(bool on)
    {
        if (_watching is { } was)
        {
            was.RemoveHandler(PointerPressedEvent, OutsidePress);
            was.RemoveHandler(KeyDownEvent, WatchedKey);
            _watching = null;
        }
        if (!on || TopLevel.GetTopLevel(_acctRow) is not { } top) return;
        top.AddHandler(PointerPressedEvent, OutsidePress, RoutingStrategies.Tunnel, handledEventsToo: true);
        top.AddHandler(KeyDownEvent, WatchedKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        _watching = top;
    }

    private void OutsidePress(object? sender, PointerPressedEventArgs e)
    {
        // a press in the menu comes this way too (its floating layer passes its presses on to the window): not outside
        // the foot (the row, the five) has its own handling
        if (!_acctOpen || e.Source is Visual v && (v == _acctFoot || _acctFoot.IsVisualAncestorOf(v) || v == _popupCard || _popupCard.IsVisualAncestorOf(v))) return;
        CloseAccount();
    }

    private void WatchedKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !_acctOpen) return;
        e.Handled = true;
        CloseAccount();
        _acctRow.Focus();
    }

    private void CloseAccount()
    {
        _acctOpen = false;
        ShowAccount(animate: false);
    }

    /// <summary>What is shown of the foot (A1 A), the pin's words, the arrow; <paramref name="animate"/>: the menu rises (A3 A).
    /// The menu floats above the five and the row; kept open, the five are always shown, otherwise only while it is open.</summary>
    private void ShowAccount(bool animate)
    {
        bool pinned = AccountPinned;
        bool fiveWas = _acctFive.IsVisible;
        _acctFive.IsVisible = pinned || _acctOpen;
        _acctItems.IsVisible = true;
        if (animate && _acctFive.IsVisible && !fiveWas) Rise(_acctFive);
        if (_acctOpen && !_popup.IsOpen)
        {
            double wide = _acctRow.Bounds.Width > 0 ? _acctRow.Bounds.Width + 8 : SideWidth - 24;
            _popupCard.Width = wide;
            _popup.HorizontalOffset = -4;
            void Show()
            {
                if (!_acctOpen || _popup.IsOpen) return;
                _popup.IsOpen = true;
                Watch(true);
                if (animate) Rise(_popupCard);
            }
            // the five just shown: placed once the side bar has room for them, so it floats above them
            if (_acctFive.IsVisible && !fiveWas) Dispatcher.UIThread.Post(Show, DispatcherPriority.Background);
            else Show();
        }
        else if (!_acctOpen && _popup.IsOpen)
        {
            Watch(false);
            _popup.IsOpen = false;
        }
        string pin = _t(pinned ? "chat.account.unpin" : "chat.account.pin");
        ToolTip.SetTip(_acctPin, pin);
        AutomationProperties.SetName(_acctPin, pin);
        _acctPin.Content = ChatIcons.Of("pin", 14, pinned ? "AccentText" : "Muted");
        if (_acctChevron.Parent is ContentControl box) box.Content = _acctChevron = ChatIcons.Of(_acctOpen ? "chevron" : "chevron-up", 14, "Muted");
        ShowAccountLook();
    }

    /// <summary>A3 A: from a little lower and clear to its place, about 150 ms; 介面動畫 off: at once.</summary>
    private void Rise(Control part)
    {
        if (_prefs?.AnimationsEnabled != true)
        {
            (part.Transitions, part.RenderTransform, part.Opacity) = (null, null, 1);
            return;
        }
        var move = new TranslateTransform(0, 12) { Transitions = [new DoubleTransition { Property = TranslateTransform.YProperty, Duration = AccountRise, Easing = new Avalonia.Animation.Easings.CubicEaseOut() }] };
        part.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = AccountRise }];
        (part.RenderTransform, part.Opacity) = (move, 0);
        Dispatcher.UIThread.Post(() => { part.Opacity = 1; move.Y = 0; }, DispatcherPriority.Background);
    }

    /// <summary>A2 A: the name (訪客／the Google name／同步資料夾), the way (本機／Google／資料夾), the dot; A4's items as the way allows.</summary>
    private void ShowAccountLook()
    {
        var look = AccountLook();
        string name = look.Kind switch
        {
            "google" => look.Name.Length > 0 ? look.Name : _t("sync.provider.google"),
            "folder" => _t("sync.provider.folder"),
            _ => _t("chat.account.guest"),
        };
        _acctName.Text = name;
        _acctLetter.Text = name.Length > 0 ? char.ToUpperInvariant(name[0]).ToString() : "?";
        _acctKind.Text = _t("chat.account.kind." + look.Kind switch { "google" => "google", "folder" => "folder", _ => "local" });
        string dot = look.Dot switch { "synced" => "synced", "conflict" => "conflict", "busy" => "busy", _ => "off" };
        _acctDot.Tag = dot;
        _acctDot[!Shape.FillProperty] = ChatLook.Res(dot switch { "synced" => "Accent", "conflict" => "Amber", "busy" => "AccentSoft", _ => "Dim" });
        string said = dot == "busy" ? _t("sync.running") : _t("chat.account.dot." + dot);
        ToolTip.SetTip(_acctDot, said);
        string tip = name + " · " + _acctKind.Text + " · " + said;
        ToolTip.SetTip(_acctRow, _t("chat.account.tip"));
        AutomationProperties.SetName(_acctRow, tip);
        bool on = look.Kind != "guest";
        string sign = look.Kind switch { "google" => "chat.account.signout", "folder" => "sync.stop", _ => "sync.google" };
        _acctSign.Content = ChatLook.Text(_t(sign), LeafMetrics.Body);
        AutomationProperties.SetName(_acctSign, _t(sign));
        ToolTip.SetTip(_acctSign, _t(sign));
        _acctNow.IsEnabled = on && dot != "busy";
        _acctContents.IsEnabled = on;
    }
}
