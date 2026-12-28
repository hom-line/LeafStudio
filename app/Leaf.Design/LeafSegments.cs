using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S4.10 R1's segmented choice (pill-shaped radio buttons; the checked one is filled), moved out of the
/// settings page in R3 so ① can use it too. The radio buttons stay radio buttons (names, IsChecked, events).</summary>
public static class LeafSegments
{
    /// <summary>A pill group: <paramref name="radios"/> get the segment look and sit in one rounded bar.</summary>
    public static Border Group(params RadioButton[] radios)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 4, LineSpacing = 4 };
        var segments = new Border { Child = row, CornerRadius = new CornerRadius(22), Padding = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Left };
        segments[!Border.BackgroundProperty] = new DynamicResourceExtension("NcBar");
        foreach (var radio in radios)
        {
            radio.Template = Template;
            radio.Classes.Add("segment");
            if (string.IsNullOrEmpty(AutomationProperties.GetName(radio)) && radio.Content is string text)
                AutomationProperties.SetName(radio, text);
            row.Children.Add(radio);
        }
        AddStyles(segments);
        return segments;
    }

    public static readonly FuncControlTemplate<RadioButton> Template = new((rb, _) =>
    {
        var text = new ContentPresenter
        {
            Name = "PART_ContentPresenter", VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            [!ContentPresenter.ContentProperty] = rb[!ContentControl.ContentProperty],
            [!ContentPresenter.ForegroundProperty] = rb[!TemplatedControl.ForegroundProperty],
        };
        return new Border
        {
            Name = "PART_Segment", Child = text, MinHeight = 36, MinWidth = 64, Padding = new Thickness(16, 0), CornerRadius = new CornerRadius(18),
            BorderThickness = new Thickness(2),
            [!Border.BackgroundProperty] = rb[!TemplatedControl.BackgroundProperty],
            [!Border.BorderBrushProperty] = rb[!TemplatedControl.BorderBrushProperty],
        };
    });

    /// <summary>Adds the segment styles (filled when checked, accent ring on keyboard focus) to <paramref name="host"/>;
    /// radio buttons under it with the class "segment" and <see cref="Template"/> look like pills.</summary>
    public static void AddStyles(Control host)
    {
        host.Styles.Add(new Style(x => x.OfType<RadioButton>().Class("segment"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.BorderBrushProperty, Brushes.Transparent),
                new Setter(TemplatedControl.ForegroundProperty, new DynamicResourceExtension("NcText")),
                new Setter(InputElement.CursorProperty, new Cursor(StandardCursorType.Hand)),
            },
        });
        host.Styles.Add(new Style(x => x.OfType<RadioButton>().Class("segment").Class(":pointerover"))
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension("NcCardHover")) },
        });
        host.Styles.Add(new Style(x => x.OfType<RadioButton>().Class("segment").Class(":checked"))
        {
            Setters =
            {
                new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension("NcPrimaryFill")),
                new Setter(TemplatedControl.ForegroundProperty, new DynamicResourceExtension("NcOnPrimary")),
            },
        });
        host.Styles.Add(new Style(x => x.OfType<RadioButton>().Class("segment").Class(":focus-visible"))
        {
            Setters = { new Setter(TemplatedControl.BorderBrushProperty, new DynamicResourceExtension("NcAccent")) },
        });
    }
}
