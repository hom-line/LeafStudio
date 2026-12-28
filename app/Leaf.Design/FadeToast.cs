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
    private readonly UiPrefs? _prefs;
    private int _shown;

    public FadeToast(string name, UiPrefs? prefs)
    {
        _prefs = prefs;
        Name = name;
        _label = new TextBlock { [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small), TextWrapping = TextWrapping.Wrap };
        Child = _label;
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
    }

    /// <summary>What it shows now (null: nothing).</summary>
    public string? Text => IsVisible ? _label.Text : null;

    /// <summary>Whether what it shows is an error.</summary>
    public bool IsError { get; private set; }

    /// <summary>Whether it fades (tests): false with 減少動態效果.</summary>
    public bool Fades => _prefs?.AnimationsEnabled ?? true;

    /// <summary>Shows <paramref name="text"/> for <paramref name="ms"/> (default: 2 s, an error 5 s).</summary>
    public void Show(string text, bool error = false, int? ms = null)
    {
        IsError = error;
        Paint(error);
        _label.Text = text;
        AutomationProperties.SetName(this, text);
        Transitions = Fades ? [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(FadeMs) }] : null;
        IsHitTestVisible = error;          // an error stays while the mouse is on it
        IsVisible = true;
        Opacity = 1;
        int shown = ++_shown;
        _ = HideLater(shown, ms ?? (error ? ErrorMs : ShortMs));
    }

    /// <summary>Goes now (a new page, a test).</summary>
    public void Hide()
    {
        ++_shown;
        Transitions = null;
        Opacity = 0;
        IsVisible = false;
    }

    private async Task HideLater(int shown, int ms)
    {
        await Task.Delay(ms);
        while (shown == _shown && IsError && IsPointerOver) await Task.Delay(400);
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
