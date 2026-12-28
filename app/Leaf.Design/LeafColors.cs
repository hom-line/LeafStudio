using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S4.10 R0: the colours of Leaf design language v1 (spec _handoff/S4_10_R0_DESIGN_LANGUAGE_SPEC_zh_TW.md 1.2,
/// D105 B: teal accent on warm paper neutrals). One table per theme; <see cref="Resources"/> turns them into theme
/// dictionaries of brushes named "Leaf" + token. In R0 only the style gallery uses them (D109 A); R1 maps the shell's
/// Nc* names onto them.</summary>
public static class LeafColors
{
    public static readonly IReadOnlyList<string> Tokens =
    [
        "Page", "Bar", "Card", "CardHover", "Border", "Text", "Muted", "Accent", "AccentSoft",
        "Success", "SuccessSoft", "Warn", "WarnSoft", "Danger", "DangerSoft", "Info", "Invalid",
        "PrimaryFill", "PrimaryFillHover", "OnPrimary",
    ];

    public static readonly IReadOnlyDictionary<string, Color> Light = Table(
        "#F5F4F0", "#ECEAE4", "#FFFFFF", "#E7E4DC", "#D6D2C8", "#1B2226", "#5A6266", "#0E7490", "#E6F4F7",
        "#047857", "#DCF1E6", "#B45309", "#FDF3E6", "#B91C1C", "#FAE3E0", "#0369A1", "#B9B4AA",
        "#0E7490", "#0B5F77", "#FFFFFF");

    public static readonly IReadOnlyDictionary<string, Color> Dark = Table(
        "#121414", "#171A1B", "#1D2122", "#262B2C", "#363C3D", "#F2F1EE", "#A3A9A8", "#22D3EE", "#123A44",
        "#10B981", "#10352A", "#F59E0B", "#3A2B10", "#F87171", "#3D2020", "#38BDF8", "#4A5051",
        "#123A44", "#184955", "#22D3EE");

    /// <summary>S6.64 (D4 A): 葉紙 (light) and 苔蘚 (dark), from Leaf Stem. The green is deeper than Stem's, so that the rules below hold.
    /// Leaf Studio's own colours stay the first choice.</summary>
    public const string PaletteLeaf = "leaf", PaletteStem = "stem";
    public static readonly IReadOnlyList<string> Palettes = [PaletteLeaf, PaletteStem];

    public static readonly IReadOnlyDictionary<string, Color> StemLight = Table(
        "#F7F9F5", "#EEF3EA", "#FFFFFF", "#E2ECD9", "#D3DDCB", "#1E241C", "#52604F", "#3F6B0C", "#EAF3DE",
        "#0F6B3A", "#DDF0E2", "#A14A08", "#FBF0E1", "#B42318", "#FBE5E2", "#075985", "#B4BDAD",
        "#3F6B0C", "#33580A", "#FFFFFF");

    public static readonly IReadOnlyDictionary<string, Color> StemDark = Table(
        "#111613", "#161D19", "#1A221D", "#213026", "#2E3B32", "#EDF2EA", "#A3B09F", "#86EFAC", "#1F2B16",
        "#4ADE80", "#12301F", "#F5A524", "#3A2B10", "#F87171", "#3D2020", "#38BDF8", "#48534A",
        "#20391F", "#2A4829", "#86EFAC");

    public static IReadOnlyDictionary<string, Color> For(ThemeVariant? theme, string palette) =>
        palette == PaletteStem ? theme == ThemeVariant.Dark ? StemDark : StemLight : For(theme);

    /// <summary>The names of the notes' styles (NotesStyles.axaml) and the colour each carries.</summary>
    public static readonly IReadOnlyList<(string Nc, string Leaf)> NotesNames =
    [
        ("NcPage", "Page"), ("NcBar", "Bar"), ("NcCard", "Card"), ("NcCardHover", "CardHover"), ("NcBorder", "Border"),
        ("NcText", "Text"), ("NcMuted", "Muted"), ("NcAccent", "Accent"), ("NcAccentSoft", "AccentSoft"), ("NcWarn", "Danger"),
        ("NcInvalid", "Invalid"), ("NcPrimaryFill", "PrimaryFill"), ("NcOnPrimary", "OnPrimary"),
    ];

    private static readonly (string Key, string Hex)[] StemAccent =
    [
        ("SystemAccentColor", "#3F6B0C"), ("SystemAccentColorDark1", "#33580A"), ("SystemAccentColorDark2", "#284508"), ("SystemAccentColorDark3", "#1D3206"),
        ("SystemAccentColorLight1", "#55900F"), ("SystemAccentColorLight2", "#6FBF3A"), ("SystemAccentColorLight3", "#86EFAC"),
    ];

    /// <summary>The colours over Leaf Studio's own, while 葉紙／苔蘚 is chosen.</summary>
    private sealed class PaletteColours : ResourceDictionary;

    /// <summary>The colours that are used now.</summary>
    public static string PaletteIn(IResourceDictionary resources) => resources.MergedDictionaries.OfType<PaletteColours>().Any() ? PaletteStem : PaletteLeaf;

    /// <summary>S6.64: puts the chosen colours over the ones of <see cref="ApplyTo"/>; for the notes' names too.</summary>
    public static void UsePalette(IResourceDictionary resources, string palette)
    {
        foreach (var over in resources.MergedDictionaries.OfType<PaletteColours>().ToList()) resources.MergedDictionaries.Remove(over);
        var accent = FluentAccent;
        if (palette == PaletteStem)
        {
            var over = new PaletteColours();
            over.ThemeDictionaries[ThemeVariant.Light] = WithNotes(StemLight);
            over.ThemeDictionaries[ThemeVariant.Dark] = WithNotes(StemDark);
            resources.MergedDictionaries.Add(over);          // the last one counts
            accent = StemAccent;
        }
        foreach (var (key, hex) in accent) resources[key] = Color.Parse(hex);
    }

    private static ResourceDictionary WithNotes(IReadOnlyDictionary<string, Color> table)
    {
        var d = Brushes(table);
        foreach (var (nc, leaf) in NotesNames) d[nc] = new SolidColorBrush(table[leaf]);
        return d;
    }

    /// <summary>The contrast rules of spec 1.2 (foreground token, background token, minimum WCAG ratio). T59 checks
    /// every rule on the brushes read back from <see cref="Resources"/> in both themes.</summary>
    public static readonly IReadOnlyList<(string Fore, string Back, double Min)> Rules = BuildRules();

    public static string Key(string token) => "Leaf" + token;

    public static IReadOnlyDictionary<string, Color> For(ThemeVariant? theme) => theme == ThemeVariant.Dark ? Dark : Light;

    /// <summary>A fresh dictionary with a light and a dark theme dictionary of brushes (one per token).</summary>
    /// <summary>The Fluent controls' accent (check boxes, radio buttons, sliders) in the Leaf teal (S4.10 R1; shared by the
    /// shell and, from R5, the stand-alone notes app).</summary>
    public static readonly (string Key, string Hex)[] FluentAccent =
    [
        ("SystemAccentColor", "#0E7490"), ("SystemAccentColorDark1", "#0B5F77"), ("SystemAccentColorDark2", "#094B5E"), ("SystemAccentColorDark3", "#063845"),
        ("SystemAccentColorLight1", "#1595B5"), ("SystemAccentColorLight2", "#22B4D6"), ("SystemAccentColorLight3", "#67E8F9"),
    ];

    /// <summary>Puts the Leaf brushes (light and dark), the text sizes and the Fluent accent into an application's resources.</summary>
    public static void ApplyTo(IResourceDictionary resources)
    {
        resources.MergedDictionaries.Add(Resources());
        foreach (var (key, hex) in FluentAccent) resources[key] = Color.Parse(hex);
        LeafType.ApplyTo(resources, large: false);
    }

    public static ResourceDictionary Resources()
    {
        var root = new ResourceDictionary();
        root.ThemeDictionaries[ThemeVariant.Light] = Brushes(Light);
        root.ThemeDictionaries[ThemeVariant.Dark] = Brushes(Dark);
        return root;
    }

    /// <summary>WCAG 2 contrast ratio of two opaque colours (1 to 21).</summary>
    public static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Lin(byte v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    private static ResourceDictionary Brushes(IReadOnlyDictionary<string, Color> table)
    {
        var d = new ResourceDictionary();
        foreach (var (token, colour) in table) d[Key(token)] = new SolidColorBrush(colour);
        return d;
    }

    private static Dictionary<string, Color> Table(params string[] hex)
    {
        if (hex.Length != Tokens.Count) throw new InvalidOperationException("palette size");
        return Tokens.Select((t, i) => (t, Color.Parse(hex[i]))).ToDictionary(p => p.t, p => p.Item2, StringComparer.Ordinal);
    }

    private static List<(string, string, double)> BuildRules()
    {
        var r = new List<(string, string, double)>();
        foreach (string fore in new[] { "Text", "Muted", "Accent", "Success", "Warn", "Danger", "Info" })
            foreach (string back in new[] { "Page", "Card" }) r.Add((fore, back, 4.5));
        foreach (string fore in new[] { "Text", "Muted" })
            foreach (string back in new[] { "Bar", "CardHover" }) r.Add((fore, back, 4.5));
        foreach (string fore in new[] { "Text", "Muted", "Accent" })
            foreach (string back in new[] { "Bar", "CardHover", "AccentSoft" }) r.Add((fore, back, 3.0));
        r.Add(("OnPrimary", "PrimaryFill", 4.5));
        r.Add(("OnPrimary", "PrimaryFillHover", 4.5));
        r.Add(("Accent", "AccentSoft", 4.5));
        r.Add(("Success", "SuccessSoft", 4.5));
        r.Add(("Warn", "WarnSoft", 4.5));
        r.Add(("Danger", "DangerSoft", 4.5));
        r.Add(("Muted", "Bar", 4.5));
        return r;
    }
}

/// <summary>S4.10 R0 spec 1.3 and 1.4: type scale, spacing, corner radii, sizes.</summary>
public static class LeafMetrics
{
    public const string FontFamily = "Microsoft JhengHei UI, Segoe UI";
    public const double Hero = 26, Title = 16, Body = 14, Small = 12, Label = 11;
    public const double S1 = 4, S2 = 8, S3 = 12, S4 = 16, S6 = 24, S8 = 32;
    /// <summary>D108 A: button 12, card 24, panel and rail 28, list row 8; pills are fully rounded.</summary>
    public const double ButtonRadius = 12, CardRadius = 24, PanelRadius = 28, RailRadius = 28, RowRadius = 8;
    public const double RailHeight = 56, MinTarget = 40;
    public static readonly IReadOnlyList<double> IconSizes = [16, 24, 48];
}
