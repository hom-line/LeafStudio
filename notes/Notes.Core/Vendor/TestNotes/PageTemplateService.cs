using System.Text.RegularExpressions;

namespace TestNotes.DocumentCore;

/// <summary>Independent, programmatically generated paper, never an imported IPA asset.</summary>
public sealed class PageTemplateSettings
{
    public string Kind { get; set; } = "blank";
    public double Spacing { get; set; } = 28;
    public string BackgroundColor { get; set; } = "#FFFFFF";
    public string PatternColor { get; set; } = "#D2DFEC";
}

/// <summary>Coordinates are page-local DIPs. Dots and lines are vector instructions.</summary>
public readonly record struct PageTemplateMark(double X1, double Y1, double X2, double Y2, bool IsDot);

public static class PageTemplateService
{
    public static readonly string[] Kinds = ["blank", "ruled", "grid", "dotted"];
    private static readonly Regex HtmlColor = new("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant);
    public const int MaxMarks = 4096;

    public static PageTemplateSettings Create(string kind, double spacing = 28)
    {
        var settings = new PageTemplateSettings { Kind = kind, Spacing = spacing };
        Validate(settings);
        return settings;
    }

    public static void Validate(PageTemplateSettings? template)
    {
        if (template is null) return; // legacy .tnote == blank white
        if (!Kinds.Contains(template.Kind, StringComparer.Ordinal))
            throw new InvalidDataException("Unsupported page template kind.");
        if (!double.IsFinite(template.Spacing) || template.Spacing < 4 || template.Spacing > 400)
            throw new InvalidDataException("Invalid template spacing.");
        if (template.BackgroundColor is null || !HtmlColor.IsMatch(template.BackgroundColor) ||
            template.PatternColor is null || !HtmlColor.IsMatch(template.PatternColor))
            throw new InvalidDataException("Invalid template color.");
    }

    /// <summary>
    /// Update exactly one page; caller owns Undo transaction. Null means a legacy blank page.
    /// No asset, layer, ink or element is modified.
    /// </summary>
    public static bool Set(NotePage page, PageTemplateSettings? value)
    {
        ArgumentNullException.ThrowIfNull(page);
        Validate(value);
        if (value?.Kind == "blank") value = null;
        string before = Fingerprint(page.Template);
        string after = Fingerprint(value);
        if (before == after) return false;
        page.Template = value is null ? null : new PageTemplateSettings {
            Kind = value.Kind, Spacing = value.Spacing,
            BackgroundColor = value.BackgroundColor, PatternColor = value.PatternColor
        };
        return true;
    }

    private static string Fingerprint(PageTemplateSettings? s) => s is null || s.Kind == "blank"
        ? "blank"
        : $"{s.Kind}|{s.Spacing:R}|{s.BackgroundColor}|{s.PatternColor}";

    /// <summary>Bounded CPU effort even for oversized or hostile document dimensions.</summary>
    public static IReadOnlyList<PageTemplateMark> Generate(NotePage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var t = page.Template;
        Validate(t);
        if (t is null || t.Kind == "blank") return Array.Empty<PageTemplateMark>();
        if (!double.IsFinite(page.Width) || !double.IsFinite(page.Height) ||
            page.Width <= 0 || page.Height <= 0) throw new InvalidDataException("Invalid page dimensions.");
        double step = t.Spacing;
        // Bounded render: too-large sheets are sampled rather than allocating huge grids.
        double maxLines = t.Kind == "dotted" ? Math.Sqrt(MaxMarks) - 1 : MaxMarks / 2.0;
        step = Math.Max(step, Math.Max(page.Width, page.Height) / maxLines);
        var marks = new List<PageTemplateMark>();
        if (t.Kind == "ruled" || t.Kind == "grid")
            for (double y = step; y < page.Height && marks.Count < MaxMarks; y += step)
                marks.Add(new(0, y, page.Width, y, false));
        if (t.Kind == "grid")
            for (double x = step; x < page.Width && marks.Count < MaxMarks; x += step)
                marks.Add(new(x, 0, x, page.Height, false));
        if (t.Kind == "dotted")
            for (double y = step; y < page.Height && marks.Count < MaxMarks; y += step)
                for (double x = step; x < page.Width && marks.Count < MaxMarks; x += step)
                    marks.Add(new(x, y, x, y, true));
        return marks;
    }
}
