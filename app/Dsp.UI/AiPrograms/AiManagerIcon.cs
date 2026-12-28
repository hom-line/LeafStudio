using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

/// <summary>S6.82c (F1, F2 A): the picture on the bar's button for the AI task manager. Still while nothing happens; a gentle pulse and the
/// accent colour while an AI program reads Leaf Studio; a number when something waits for the person. With 介面動畫 off it never
/// moves. It uses only what Leaf Studio knows itself: no process is looked at for it.</summary>
internal sealed class AiManagerIcon : Panel
{
    public const string Button = "NavAiManager", Badge = "NavAiManagerBadge";
    private readonly AiPrograms _ai;
    private readonly Func<string, string> _t;
    private readonly UiPrefs _prefs;
    private readonly LeafIcon _icon = new() { Glyph = "ai-programs", Width = 22, Height = 22, IsHitTestVisible = false };
    private readonly Border _badge;
    private readonly TextBlock _number = new() { FontSize = 10, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private bool _again;

    public AiManagerIcon(AiPrograms ai, Func<string, string> text, UiPrefs prefs)
    {
        (_ai, _t, _prefs) = (ai, text, prefs);
        AutomationProperties.SetAccessibilityView(_icon, AccessibilityView.Raw);
        ToolTip.SetTip(_icon, null);
        _badge = new Border
        {
            Name = Badge, MinWidth = 15, Height = 15, CornerRadius = new CornerRadius(8), Padding = new Thickness(3, 0), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -5, -6, 0), Child = _number, IsVisible = false, IsHitTestVisible = false,
        };
        _badge[!Border.BackgroundProperty] = Leaf.Res("Warn");
        _number[!TextBlock.ForegroundProperty] = Leaf.Res("Page");
        Children.Add(_icon);
        Children.Add(_badge);
        Styles.Add(new Style(x => x.OfType<LeafIcon>().Class("reading"))
        {
            Animations =
            {
                new Avalonia.Animation.Animation
                {
                    Duration = TimeSpan.FromSeconds(1.4), IterationCount = IterationCount.Infinite, PlaybackDirection = PlaybackDirection.Alternate,
                    Children =
                    {
                        new KeyFrame { Cue = new Cue(0), Setters = { new Setter(OpacityProperty, 1.0) } },
                        new KeyFrame { Cue = new Cue(1), Setters = { new Setter(OpacityProperty, 0.45) } },
                    },
                },
            },
        });
        AttachedToVisualTree += (_, _) =>
        {
            _ai.Changed += Show;
            _prefs.Changed += Show;
            Show();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _ai.Changed -= Show;
            _prefs.Changed -= Show;
        };
    }

    internal bool Pulsing => _icon.Classes.Contains("reading");
    internal bool Reading { get; private set; }

    public void Show()
    {
        Reading = _ai.Reading;
        // seen again a second later, until it is over
        if (Reading && !_again)
        {
            _again = true;
            AiAllowDialog.After(TimeSpan.FromSeconds(1), () =>
            {
                _again = false;
                if (Parent is not null) Show();
            });
        }
        _icon.Classes.Set("reading", Reading && _prefs.AnimationsEnabled);
        _icon[!LeafIcon.ForegroundProperty] = Leaf.Res(Reading ? "Accent" : "Text");
        int waiting = _ai.Waiting.Count;
        _badge.IsVisible = waiting > 0;
        _number.Text = waiting.ToString(CultureInfo.InvariantCulture);
        string now = waiting > 0 ? string.Format(CultureInfo.InvariantCulture, _t("ai.icon.waiting"), waiting) : Reading ? _t("ai.icon.reading")
            : _ai.On ? string.Format(CultureInfo.InvariantCulture, _t("ai.icon.connected"), _ai.Connected.Count) : _t("ai.icon.off");
        if (Parent is not Button button) return;
        string tip = _t("ai.mgr.title") + "\n" + now;
        if (ToolTip.GetTip(button) as string != tip) ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, _t("ai.mgr.title") + "，" + now);
    }
}
