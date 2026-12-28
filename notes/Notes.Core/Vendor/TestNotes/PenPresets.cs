using System.Text.Json;
using System.Text.RegularExpressions;

namespace TestNotes.DocumentCore;

/// <summary>Independent per-device preferences, separate from .tnote documents.</summary>
public sealed class PenPreset
{
    public string Color { get; set; } = "#1976D2";
    public double Width { get; set; } = 2.8;
    public double Opacity { get; set; } = 1.0;
}

public static class PenPresets
{
    public const int SettingsVersion = 1;
    public static readonly string[] Styles = ["ballpoint", "fountain", "highlighter", "pencil"];
    private static readonly Regex Rgb = new("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant);
    private sealed class SettingsFile
    {
        public int Version { get; set; } = SettingsVersion;
        public Dictionary<string, PenPreset> Profiles { get; set; } = new(StringComparer.Ordinal);
    }
    public static bool IsSupportedStyle(string? style) => style is
        "ballpoint" or "fountain" or "highlighter" or "pencil";

    public static Dictionary<string, PenPreset> CreateDefaults() => new(StringComparer.Ordinal)
    {
        ["ballpoint"] = new() { Color = "#1976D2", Width = 2.8, Opacity = 1.0 },
        ["fountain"] = new() { Color = "#202124", Width = 3.4, Opacity = 1.0 },
        ["highlighter"] = new() { Color = "#FBC02D", Width = 14, Opacity = 0.5 },
        ["pencil"] = new() { Color = "#607D8B", Width = 1.8, Opacity = 0.7 }
    };

    public static void Validate(string style, PenPreset preset)
    {
        if (!IsSupportedStyle(style) || preset is null ||
            preset.Color is null || !Rgb.IsMatch(preset.Color) ||
            !double.IsFinite(preset.Width) || preset.Width < 1 || preset.Width > 30 ||
            !double.IsFinite(preset.Opacity) || preset.Opacity < 0.05 || preset.Opacity > 1)
            throw new InvalidDataException("Invalid pen preset.");
    }

    public static Dictionary<string, PenPreset> LoadOrDefaults(string path)
    {
        var result = CreateDefaults();
        if (!File.Exists(path)) return result;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > 16384) return result;
            using var stream = File.OpenRead(path);
            var settings = JsonSerializer.Deserialize<SettingsFile>(stream);
            if (settings?.Version != SettingsVersion || settings.Profiles is null || settings.Profiles.Count > 4)
                return result;
            foreach (var pair in settings.Profiles)
            {
                Validate(pair.Key, pair.Value);
                result[pair.Key] = pair.Value;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
        {
            // Bad local preferences cannot damage a note. Leave the file untouched.
            return CreateDefaults();
        }
        return result;
    }

    public static void Save(string path, IReadOnlyDictionary<string, PenPreset> presets)
    {
        if (presets is null || presets.Count != Styles.Length ||
            Styles.Any(style => !presets.TryGetValue(style, out var profile) || profile is null))
            throw new InvalidDataException("Missing pen preset.");
        foreach (var pair in presets) Validate(pair.Key, pair.Value);
        string full = Path.GetFullPath(path);
        string parent = Path.GetDirectoryName(full) ?? throw new ArgumentException("Invalid path.", nameof(path));
        Directory.CreateDirectory(parent);
        string tmp = Path.Combine(parent, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new SettingsFile { Profiles = presets.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal) });
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, full, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
