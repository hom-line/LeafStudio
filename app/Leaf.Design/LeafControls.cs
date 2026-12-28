using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI.Design;

internal static class Leaf
{
    public static DynamicResourceExtension Res(string token) => new(LeafColors.Key(token));

    public static TextBlock Text(string text, double size = LeafMetrics.Body, string token = "Text", FontWeight? weight = null)
    {
        var t = new TextBlock { Text = text, [!TextBlock.FontSizeProperty] = LeafType.Of(size), FontWeight = weight ?? FontWeight.Normal, TextWrapping = TextWrapping.Wrap };
        t[!TextBlock.ForegroundProperty] = Res(token);
        return t;
    }
}

public enum PillKind { Info, Status, Success, Warn, Danger }

/// <summary>Spec 1.2 / 1.9: a pill-shaped label. Info = neutral (bar colour, muted text: version, size, pages);
/// the others = tinted, text and background of the same family (status, success, warning, danger).</summary>
public sealed class LeafPill : Border
{
    private readonly TextBlock _text;

    public LeafPill(string text, PillKind kind = PillKind.Info)
    {
        Kind = kind;
        var (back, fore) = Tokens(kind);
        _text = new TextBlock { Text = text, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Label), FontWeight = FontWeight.SemiBold, LetterSpacing = 0.4, VerticalAlignment = VerticalAlignment.Center };
        _text[!TextBlock.ForegroundProperty] = Leaf.Res(fore);
        this[!BackgroundProperty] = Leaf.Res(back);
        Child = _text;
        Height = 22;
        CornerRadius = new CornerRadius(11);
        Padding = new Thickness(10, 0);
        HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(this, text);
    }

    public PillKind Kind { get; }
    public string Text
    {
        get => _text.Text ?? "";
        set
        {
            _text.Text = value;
            AutomationProperties.SetName(this, value);
        }
    }

    public static (string Back, string Fore) Tokens(PillKind kind) => kind switch
    {
        PillKind.Status => ("AccentSoft", "Accent"),
        PillKind.Success => ("SuccessSoft", "Success"),
        PillKind.Warn => ("WarnSoft", "Warn"),
        PillKind.Danger => ("DangerSoft", "Danger"),
        _ => ("Bar", "Muted"),
    };
}

public enum LeafButtonKind { Primary, Secondary, Icon }

/// <summary>Spec 1.2 / 1.4: the one button of the design language. Primary = pill on the primary fill (light: teal
/// with white text; dark: deep tinted teal with bright teal text, as in the reference); Secondary = bar colour,
/// radius 12; Icon = a glyph only, its text shown next to it when "show text labels" is on. Every kind has a tooltip
/// and an accessible name (the text), is at least 40 x 40, and draws a visible focus ring for keyboard focus.</summary>
public sealed class LeafButton : Button
{
    private readonly Border _frame = new();
    private readonly TextBlock? _label;
    private readonly LeafIcon? _icon;
    private readonly IconPress? _press;
    private readonly UiPrefs? _prefs;
    private bool _keyboardFocus;

    public LeafButton(LeafButtonKind kind, string text, string? glyph = null, UiPrefs? prefs = null, bool english = false)
    {
        Kind = kind;
        _prefs = prefs;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        string fore = kind == LeafButtonKind.Primary ? "OnPrimary" : "Text";
        if (glyph is not null)
        {
            _icon = new LeafIcon { Glyph = glyph, English = english, Width = 20, Height = 20, IsHitTestVisible = false };
            _icon[!LeafIcon.ForegroundProperty] = Leaf.Res(kind == LeafButtonKind.Icon ? "Text" : fore);
            AutomationProperties.SetAccessibilityView(_icon, AccessibilityView.Raw);
            row.Children.Add(_icon);
            _press = new IconPress(_icon, prefs);
            Click += (_, _) => _press.Pulse();
        }
        _label = new TextBlock { Text = text, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body), FontWeight = kind == LeafButtonKind.Primary ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center };
        _label[!TextBlock.ForegroundProperty] = Leaf.Res(fore);
        row.Children.Add(_label);
        _frame.Child = row;
        _frame.BorderThickness = new Thickness(2);
        _frame.BorderBrush = Brushes.Transparent;
        _frame.CornerRadius = new CornerRadius(kind == LeafButtonKind.Primary ? 20 : LeafMetrics.ButtonRadius);
        _frame.Padding = kind == LeafButtonKind.Icon ? new Thickness(8) : new Thickness(16, 0);
        Template = new FuncControlTemplate<LeafButton>((b, _) => b._frame);
        MinWidth = MinHeight = LeafMetrics.MinTarget;
        Height = LeafMetrics.MinTarget;
        Cursor = new Cursor(StandardCursorType.Hand);
        Background = Brushes.Transparent;
        AutomationProperties.SetName(this, text);
        ToolTip.SetTip(this, text);
        UpdateLabel();
        UpdateLook();
        // only while on screen (Copilot R0 review 7: a button never shown must not stay subscribed)
        DetachedFromVisualTree += (_, _) => { if (_prefs is not null) _prefs.Changed -= UpdateLabel; };
        AttachedToVisualTree += (_, _) => { if (_prefs is not null) { _prefs.Changed -= UpdateLabel; _prefs.Changed += UpdateLabel; UpdateLabel(); } };
    }

    /// <summary>S6.32 (N4 A): the icon's small movement when the button is pressed (tests).</summary>
    internal IconPress? IconMotion => _press;
    /// <summary>S6.32 (N4 A): this button just took another one's place (固定, 改回暫存): its icon fades in.</summary>
    public void FadeIcon() => _press?.FadeIn();

    public LeafButtonKind Kind { get; }
    public string Text => _label?.Text ?? "";

    /// <summary>S4.10 R6: a new text (label, tooltip, accessible name) and icon language, for an in-place language
    /// change.</summary>
    public void SetText(string text, bool english)
    {
        if (_label is not null) _label.Text = text;
        if (_icon is not null) _icon.English = english;
        AutomationProperties.SetName(this, text);
        ToolTip.SetTip(this, text);
    }
    /// <summary>True when the text is on screen (always, except Icon buttons with labels off).</summary>
    public bool LabelShown => _label?.IsVisible == true;
    /// <summary>True while the keyboard focus ring is drawn.</summary>
    public bool FocusRingShown => _keyboardFocus;

    private void UpdateLabel()
    {
        if (_label is not null) _label.IsVisible = Kind != LeafButtonKind.Icon || _prefs?.ShowLabels == true;
        if (Kind == LeafButtonKind.Icon) _frame.Padding = _label?.IsVisible == true ? new Thickness(10, 0, 14, 0) : new Thickness(8);
    }

    private void UpdateLook()
    {
        string token = Kind switch
        {
            LeafButtonKind.Primary => IsPointerOver || IsPressed ? "PrimaryFillHover" : "PrimaryFill",
            LeafButtonKind.Secondary => IsPointerOver || IsPressed ? "CardHover" : "Bar",
            _ => IsPointerOver || IsPressed ? "CardHover" : "",
        };
        if (token.Length == 0) { _frame.ClearValue(Border.BackgroundProperty); _frame.Background = Brushes.Transparent; }
        else _frame[!Border.BackgroundProperty] = Leaf.Res(token);
        if (_keyboardFocus) _frame[!Border.BorderBrushProperty] = Leaf.Res("Accent");
        else { _frame.ClearValue(Border.BorderBrushProperty); _frame.BorderBrush = Brushes.Transparent; }
        _frame.Opacity = IsEffectivelyEnabled ? 1 : 0.45;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsPointerOverProperty || change.Property == IsPressedProperty || change.Property == IsEffectivelyEnabledProperty) UpdateLook();
        if (change.Property == IsPressedProperty) _press?.Set(IsPressed);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _keyboardFocus = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
        UpdateLook();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_keyboardFocus) { _keyboardFocus = false; UpdateLook(); }
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _keyboardFocus = false;
        UpdateLook();
    }
}

/// <summary>Spec 1.4: a card, radius 24, set apart from the page by its colour only (no line, no shadow).</summary>
public sealed class LeafCard : Border
{
    public LeafCard(Control? content = null)
    {
        this[!BackgroundProperty] = Leaf.Res("Card");
        CornerRadius = new CornerRadius(LeafMetrics.CardRadius);
        Padding = new Thickness(LeafMetrics.S4);
        Child = content;
    }
}

/// <summary>Spec 1.4 / 1.7: the one floating panel frame (radius 28, title, close button). Opening fades in and
/// moves down 4 px in 0.2 s (or at once with animations off). Only one panel of a parent is open at a time: opening
/// one closes its open siblings.</summary>
public sealed class LeafPanel : Border
{
    public const double OpenSeconds = 0.2;
    private readonly ContentControl _body = new();
    private readonly TranslateTransform _shift = new();
    private readonly Stopwatch _clock = new();
    private FrameTicker? _timer;

    public LeafPanel(string title, Control content, UiPrefs? prefs = null, bool english = false)
    {
        Prefs = prefs;
        Title = title;
        this[!BackgroundProperty] = Leaf.Res("Card");
        this[!BorderBrushProperty] = Leaf.Res("Border");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(LeafMetrics.PanelRadius);
        Padding = new Thickness(20, 12, 12, 20);
        Width = 300;
        RenderTransform = _shift;
        var head = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
        CloseButton = new LeafButton(LeafButtonKind.Icon, ShellText.Get(ShellText.Lang(english), "pdftools.close"), "close", null, english);
        DockPanel.SetDock(CloseButton, Dock.Right);
        head.Children.Add(CloseButton);
        var t = Leaf.Text(title, LeafMetrics.Title, "Text", FontWeight.SemiBold);
        t.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(t);
        CloseButton.Click += (_, _) => Close();
        _body.Content = content;
        var stack = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        stack.Children.Add(head);
        stack.Children.Add(_body);
        Child = stack;
        IsVisible = false;
        AutomationProperties.SetName(this, title);
    }

    public string Title { get; }
    public UiPrefs? Prefs { get; }
    public LeafButton CloseButton { get; }
    public bool IsOpen => IsVisible;
    public bool TimerRunning => _timer?.IsEnabled == true;

    public void Open()
    {
        if (Parent is Panel p)
            foreach (var other in p.Children.OfType<LeafPanel>().Where(o => o != this && o.IsOpen).ToList()) other.Close();
        IsVisible = true;
        if (Prefs?.AnimationsEnabled != false && OpenSeconds > 0)
        {
            Opacity = 0;
            _shift.Y = -4;
            _clock.Restart();
            _timer ??= new FrameTicker(this, Step);
            _timer.Start();
        }
        else Finish();
    }

    public void Close()
    {
        _timer?.Stop();
        IsVisible = false;
        Finish();
    }

    private void Step()
    {
        double t = Math.Min(1, _clock.Elapsed.TotalSeconds / OpenSeconds);
        double e = StateIcon.Ease(t);
        Opacity = e;
        _shift.Y = -4 * (1 - e);
        if (t >= 1) Finish();
    }

    private void Finish()
    {
        _timer?.Stop();
        Opacity = 1;
        _shift.Y = 0;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && IsOpen) { Close(); e.Handled = true; }
    }

    /// <summary>Copilot R0 review 3: removed while opening = stop the frames and end on the last frame.</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Finish();
    }
}

/// <summary>S4.10 R2 spec 3 (D119 A): the Leaf floating-panel frame around a panel that already exists (③'s PDF tools,
/// sign, signature list, trusted roots, text dialog). Card colour, radius 28, a soft shadow, a title bar with the
/// panel's own title and a Leaf close icon; Esc inside closes; <see cref="PlayOpen"/> fades in and moves down 4 px in
/// 0.2 s (at once with interface animation off). The panel's own fields, buttons, names and behaviour are untouched.</summary>
public sealed class LeafFrame : Border
{
    public const double OpenSeconds = 0.2;
    private readonly Action _close;
    private readonly TranslateTransform _shift = new();
    private readonly Stopwatch _clock = new();
    private FrameTicker? _timer;

    /// <param name="body">The panel's content (scrolls when taller than the frame unless <paramref name="scroll"/> is false).</param>
    /// <param name="title">The panel's own title element (keeps its name).</param>
    /// <param name="close">What closing does (the panel's own Close).</param>
    /// <param name="closeName">Name of the close icon button.</param>
    /// <param name="closeText">Its tooltip and accessible name (the panel's own "close" text).</param>
    public LeafFrame(Control body, Control title, Action close, string closeName, string closeText, bool scroll = true)
    {
        _close = close;
        this[!BackgroundProperty] = Leaf.Res("Card");
        this[!BorderBrushProperty] = Leaf.Res("Border");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(LeafMetrics.PanelRadius);
        Padding = new Thickness(20, 10, 10, 18);
        BoxShadow = BoxShadows.Parse("0 8 24 0 #33000000");
        RenderTransform = _shift;
        CloseButton = new LeafButton(LeafButtonKind.Icon, closeText, "close") { Name = closeName };
        CloseButton.Click += (_, _) => _close();
        var head = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(CloseButton, Dock.Right);
        head.Children.Add(CloseButton);
        title.VerticalAlignment = VerticalAlignment.Center;
        if (title is TextBlock tb)
        {
            tb[!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Title + 2);
            tb.FontWeight = FontWeight.SemiBold;
            tb[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        }
        head.Children.Add(title);
        var root = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        root.Children.Add(scroll ? new ScrollViewer { Content = body, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 10, 0) } : body);
        Child = root;
    }

    public LeafButton CloseButton { get; }
    /// <summary>Set from <see cref="UiPrefs.AnimationsEnabled"/> by the page.</summary>
    public Func<bool> AnimationsEnabled { get; set; } = () => true;
    public bool TimerRunning => _timer?.IsEnabled == true;

    /// <summary>Call when the panel opens.</summary>
    public void PlayOpen()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (IsEffectivelyVisible && !IsKeyboardFocusWithin) CloseButton.Focus();
        });
        if (!AnimationsEnabled() || TopLevel.GetTopLevel(this) is null) { Finish(); return; }
        Opacity = 0;
        _shift.Y = -4;
        _clock.Restart();
        _timer ??= new FrameTicker(this, Step);
        _timer.Start();
    }

    private void Step()
    {
        double t = Math.Min(1, _clock.Elapsed.TotalSeconds / OpenSeconds);
        double e = StateIcon.Ease(t);
        Opacity = e;
        _shift.Y = -4 * (1 - e);
        if (t >= 1) Finish();
    }

    private void Finish()
    {
        _timer?.Stop();
        Opacity = 1;
        _shift.Y = 0;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && !e.Handled) { _close(); e.Handled = true; }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Finish();
    }
}
