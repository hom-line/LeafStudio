using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S6.83g (G7 A): a short line near the bottom of a window that fades away by itself: 已複製 3 個項目 and so on.
/// About two seconds; an error stays about five, in the warning colours, and does not go while the mouse is on it.
/// With 減少動態效果 (UiPrefs.AnimationsEnabled false) it comes and goes without fading.</summary>
public sealed class FadeToast : Border
{
    public const int ShortMs = 2000, ErrorMs = 5000, FadeMs = 180;

    private readonly TextBlock _label;
    private readonly LeafButton _act;
    private readonly UiPrefs? _prefs;
    private Action? _onAct;
    private int _shown;
    private Action? _click;

    /// <summary>VW0a (W2 A): how long a line with a button stays (it does not go while the mouse is on it).</summary>
    public const int ActionMs = 8000;

    public FadeToast(string name, UiPrefs? prefs)
    {
        _prefs = prefs;
        Name = name;
        _label = new TextBlock { [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _act = new LeafButton(LeafButtonKind.Secondary, "", prefs: prefs) { Name = name + "_Action", IsVisible = false, Margin = new Thickness(12, 0, 0, 0) };
        _act.Click += (_, _) =>
        {
            var run = _onAct;
            Hide();
            run?.Invoke();
        };
        var row = new DockPanel();
        DockPanel.SetDock(_act, Dock.Right);
        row.Children.Add(_act);
        row.Children.Add(_label);
        Child = row;
        Padding = new Thickness(14, 8);
        CornerRadius = new CornerRadius(10);
        BorderThickness = new Thickness(1);
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(16, 0, 16, 18);
        MaxWidth = 560;
        IsVisible = false;
        IsHitTestVisible = false;
        Opacity = 0;
        ZIndex = 100;
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        Paint(error: false);
        PointerPressed += (_, e) => e.Handled = Press();
    }

    /// <summary>Whether it can be clicked now (V1.0.1, U3 A).</summary>
    public bool Clickable => IsVisible && _click is not null;

    /// <summary>A click on it (the mouse; tests): it goes and its action runs. False when it has none.</summary>
    public bool Press()
    {
        if (!IsVisible || _click is not { } click) return false;
        Hide();
        click();
        return true;
    }

    /// <summary>What it shows now (null: nothing).</summary>
    public string? Text => IsVisible ? _label.Text : null;

    /// <summary>Whether what it shows is an error.</summary>
    public bool IsError { get; private set; }

    /// <summary>VW0a (W2 A): the button's text while one is shown (null: none).</summary>
    public string? ActionText => IsVisible && _act.IsVisible ? _act.Text : null;

    /// <summary>The button (tests).</summary>
    public LeafButton ActionButton => _act;

    /// <summary>VW0a (W2 A): shows <paramref name="text"/> with a button that runs <paramref name="act"/> (and hides the line),
    /// for <see cref="ActionMs"/>, longer while the mouse is on it.</summary>
    public void Show(string text, string actionText, Action act)
    {
        Show(text, false, ActionMs);
        _onAct = act;
        _act.SetText(actionText, false);
        _act.IsVisible = true;
        IsHitTestVisible = true;
    }

    /// <summary>Whether it fades (tests): false with 減少動態效果.</summary>
    public bool Fades => _prefs?.AnimationsEnabled ?? true;

    /// <summary>Shows <paramref name="text"/> for <paramref name="ms"/> (default: 2 s, an error 5 s). V1.0.1 (U3 A): with
    /// <paramref name="click"/> it can be clicked (it goes and that runs), and it stays while the mouse is on it.</summary>
    public void Show(string text, bool error = false, int? ms = null, Action? click = null)
    {
        _click = click;
        Cursor = click is null ? null : new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        IsError = error;
        Paint(error);
        _onAct = null;
        _act.IsVisible = false;
        _label.Text = text;
        AutomationProperties.SetName(this, text);
        Transitions = Fades ? [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(FadeMs) }] : null;
        IsHitTestVisible = error || click is not null;          // an error (or one to click) stays while the mouse is on it
        IsVisible = true;
        Opacity = 1;
        int shown = ++_shown;
        _ = HideLater(shown, ms ?? (error ? ErrorMs : ShortMs));
    }

    /// <summary>Goes now (a new page, a test).</summary>
    public void Hide()
    {
        ++_shown;
        _click = null;
        Transitions = null;
        Opacity = 0;
        IsVisible = false;
    }

    private async Task HideLater(int shown, int ms)
    {
        await Task.Delay(ms);
        while (shown == _shown && (IsError || _click is not null || _act.IsVisible) && IsPointerOver) await Task.Delay(400);
        if (shown != _shown) return;
        Opacity = 0;
        if (Fades) await Task.Delay(FadeMs + 20);
        if (shown == _shown) IsVisible = false;
    }

    private void Paint(bool error)
    {
        this[!BackgroundProperty] = Leaf.Res(error ? "WarnSoft" : "NcBar");
        this[!BorderBrushProperty] = Leaf.Res(error ? "Warn" : "NcBorder");
        _label[!TextBlock.ForegroundProperty] = Leaf.Res(error ? "Warn" : "Text");
    }
}
