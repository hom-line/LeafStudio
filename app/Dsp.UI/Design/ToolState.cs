using System.Globalization;
using Avalonia.Media;
using DuplexScanPDF.Collection;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S4.9 spec 3 (R2 spec 2): everything the pen state icon shows, from ③'s tool and the current brush. A pure
/// value: the same state always draws the same picture.</summary>
public sealed record ToolState(string Tool, string Color, double Width, int Opacity, bool Straight, bool Pressure, int MosaicStrength)
{
    /// <summary>The seven colours of ③ (S4.3a) with their text keys; other colours are named by their code.</summary>
    public static readonly IReadOnlyList<(string Code, string Key)> Palette =
    [
        ("#000000", "color.black"), ("#454545", "color.darkgrey"), ("#e53935", "color.red"), ("#fff000", "color.yellow"),
        ("#ffffff", "color.white"), ("#1976d2", "color.blue"), ("#43a047", "color.green"),
    ];

    public static readonly ToolState Default = From("pen", BrushSettings.Default("pen"));

    /// <summary>The state of tool <paramref name="tool"/> ("select" or a brush kind) drawing with <paramref name="brush"/>
    /// (EditViewModel.Brush: the pen's settings while the tool is "select").</summary>
    public static ToolState From(string tool, BrushSettings brush) =>
        new(tool, brush.Color, brush.Width, brush.Opacity, brush.Mode == "straight", brush.Pressure, brush.MosaicStrength);

    /// <summary>The colour as drawn (opaque); black when the code cannot be read.</summary>
    public Color Rgb => Avalonia.Media.Color.TryParse(Color, out var c) ? new Color(255, c.R, c.G, c.B) : Colors.Black;

    /// <summary>The opacity strokes are drawn with, as on the page (InkOps: a pencil is drawn at 82 % of its opacity).</summary>
    public double DrawnOpacity => Math.Clamp(Opacity, 0, 100) / 100.0 * (Tool == "pencil" ? .82 : 1.0);

    /// <summary>The text key of the colour's name, or null for a colour outside <see cref="Palette"/>.</summary>
    public string? ColorKey => Palette.FirstOrDefault(p => string.Equals(p.Code, Color, StringComparison.OrdinalIgnoreCase)).Key;

    /// <summary>Changes that keep the drawn path (colour, width, opacity) are morphed; others redraw the stroke.</summary>
    public bool SamePath(ToolState other) => Tool == other.Tool && Straight == other.Straight && Pressure == other.Pressure && MosaicStrength == other.MosaicStrength;

    /// <summary>"原子筆，藍色，4 pt，不透明度 100%" (S4.9 spec 0): tooltip and accessible name. Colours are named, not coded.</summary>
    public string Describe(bool english)
    {
        string lang = global::DuplexScanPDF.Dsp.ShellText.Lang(english);
        string T(string key) => global::DuplexScanPDF.Dsp.ShellText.Get(lang, key);
        string sep = T("punct.comma");
        string colour = ColorKey is { } k ? T(k) : Color;
        string width = Width.ToString("0.#", CultureInfo.InvariantCulture) + " pt";
        string opacity = string.Format(CultureInfo.InvariantCulture, T("toolicon.opacity"), Math.Clamp(Opacity, 0, 100));
        var parts = new List<string> { T("edit.tool." + Tool) };
        if (Tool == "mosaic") parts.Add(string.Format(CultureInfo.InvariantCulture, T("toolicon.strength"), MosaicStrength));
        else
        {
            if (Tool == "select") parts.Add(T("toolicon.select_pen"));
            parts.Add(colour);
            parts.Add(width);
            parts.Add(opacity);
            if (Straight) parts.Add(T("toolicon.straight"));
        }
        return string.Join(sep, parts);
    }
}
