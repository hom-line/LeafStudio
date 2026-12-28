using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S6.32 (N4 A): the icon of a button gets a little smaller while the button is pressed and springs back, about
/// 0.1 s. Only the icon is drawn smaller: the button's size, its target and its action are not touched. The same icon can
/// fade in once when it replaces another one. Nothing at all with animations off.</summary>
internal sealed class IconPress
{
    public const double Smallest = 0.82, DownSeconds = 0.05, UpSeconds = 0.1;
    private readonly Control _icon;
    private readonly UiPrefs? _prefs;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly FrameTicker _ticker;
    private readonly Stopwatch _clock = new();
    private bool _down, _held, _fade;
    private double _size = 1, _opacity = 1;

    public IconPress(Control icon, UiPrefs? prefs)
    {
        _icon = icon;
        _prefs = prefs;
        _icon.RenderTransform = _scale;
        _icon.RenderTransformOrigin = RelativePoint.Center;
        _ticker = new FrameTicker(icon, Tick);
        icon.AttachedToVisualTree += (_, _) => { if (_fade) FadeIn(); };
        icon.DetachedFromVisualTree += (_, _) => Still();
    }

    public bool TimerRunning => _ticker.IsEnabled;
    public double Size => _size;
    public double Opacity => _opacity;

    private bool CanMove => _prefs?.AnimationsEnabled == true && _icon.IsEffectivelyVisible && TopLevel.GetTopLevel(_icon) is not null;

    public void Press()
    {
        if (!CanMove) return;
        _down = _held = true;
        Go();
    }

    /// <summary>The button's IsPressed.</summary>
    public void Set(bool pressed)
    {
        if (pressed) Press();
        else Release();
    }

    /// <summary>A short press still goes all the way down first.</summary>
    public void Release() => _held = false;

    /// <summary>A press without a pointer (Enter, an access key); nothing when the pointer's press is already shown.</summary>
    public void Pulse()
    {
        if (_ticker.IsEnabled || _size < 1 || !CanMove) return;
        _down = true;
        _held = false;
        Go();
    }

    public void FadeIn()
    {
        // a button that was never shown gets its icon only with its first layout
        _fade = TopLevel.GetTopLevel(_icon) is null;
        if (!CanMove) return;
        _opacity = 0;
        Go();
    }

    private void Go()
    {
        if (!_ticker.IsEnabled) _clock.Restart();
        _ticker.Start();
    }

    private void Tick()
    {
        double seconds = _clock.Elapsed.TotalSeconds;
        _clock.Restart();
        if (!CanMove) { Still(); return; }
        if (_down)
        {
            _size = Math.Max(Smallest, _size - (1 - Smallest) * seconds / DownSeconds);
            if (_size <= Smallest && !_held) _down = false;
        }
        else _size = Math.Min(1, _size + (1 - Smallest) * seconds / UpSeconds);
        _opacity = Math.Min(1, _opacity + seconds / StatusIcon.Seconds);
        Apply();
        if (!_down && _size >= 1 && _opacity >= 1) _ticker.Stop();
    }

    private void Still()
    {
        _ticker.Stop();
        _down = _held = false;
        _size = _opacity = 1;
        Apply();
    }

    private void Apply()
    {
        _scale.ScaleX = _scale.ScaleY = _size;
        _icon.Opacity = _opacity;
    }
}
