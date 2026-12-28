using System.Globalization;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S6.31 (D5 A, H3 A): the interface's text sizes as resources "LeafFont" + size, so 字的大小 changes every text at
/// once and nothing is built again. "Large" adds <see cref="Extra"/> to each. Never used for what is in a document: PDF
/// pages, handwriting, whiteboards and exports keep their own sizes.</summary>
public static class LeafType
{
    public const double Extra = 2;
    public const int Smallest = 11, Largest = 32;
    /// <summary>The Fluent controls' own size (buttons, text boxes, windows): 14.</summary>
    private const string Fluent = "ControlContentThemeFontSize";

    public static string Key(double size) => "LeafFont" + size.ToString(CultureInfo.InvariantCulture);

    /// <summary>The size for a control: <c>text[!TextBlock.FontSizeProperty] = LeafType.Of(12)</c>.</summary>
    public static DynamicResourceExtension Of(double size)
    {
        if (size != Math.Floor(size) || size < Smallest || size > Largest) throw new ArgumentOutOfRangeException(nameof(size), size, "no such text size");
        return new DynamicResourceExtension(Key(size));
    }

    public static void ApplyTo(IResourceDictionary resources, bool large)
    {
        double extra = large ? Extra : 0;
        if (resources.TryGetValue(Key(Smallest), out object? now) && now is double was && was == Smallest + extra) return;
        for (int size = Smallest; size <= Largest; size++) resources[Key(size)] = size + extra;
        resources[Fluent] = LeafMetrics.Body + extra;
    }
}
