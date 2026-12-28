// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text;
using System.Text.RegularExpressions;
using LeafStem.Core.Security;

namespace LeafStem.Engine.History;

public sealed record ScratchLanguageSpec(
    string Id,
    string DisplayName,
    string Extension,
    string BadgeText,
    string BadgeHex);

/// <summary>
/// PyCharm-style persistent Scratch Files service.
/// Creates and manages persistent multi-language scratch files under (stem)\scratches\scratch_N.&lt;ext&gt;
/// supporting 24 languages (21+ languages requirement) ready for immediate original-color editing and F5 execution.
/// </summary>
public sealed class ScratchFileService
{
    private static readonly Regex ScratchIndexRegex = new(
        @"^scratch_(?<num>\d+)\.[A-Za-z0-9_+-]+$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IReadOnlyList<ScratchLanguageSpec> SupportedLanguages { get; } =
    [
        new("python", "Python (.py)", ".py", "PY", "#3776AB"),
        new("matlab", "MATLAB / Octave (.m)", ".m", "MAT", "#E16737"),
        new("csharp", "C# (.cs)", ".cs", "CS", "#4D7C0F"),
        new("json", "JSON (.json)", ".json", "JSN", "#D97706"),
        new("sql", "SQL (.sql)", ".sql", "SQL", "#6366F1"),
        new("markdown", "Markdown (.md)", ".md", "MD", "#0284C7"),
        new("powershell", "PowerShell (.ps1)", ".ps1", "PS1", "#012456"),
        new("bash", "Bash / Shell (.sh)", ".sh", "SH", "#4EAA25"),
        new("typescript", "TypeScript (.ts)", ".ts", "TS", "#3178C6"),
        new("javascript", "JavaScript (.js)", ".js", "JS", "#D4A017"),
        new("cpp", "C++ (.cpp)", ".cpp", "C++", "#00599C"),
        new("c", "C (.c)", ".c", "C", "#2563EB"),
        new("java", "Java (.java)", ".java", "JAVA", "#E76F00"),
        new("kotlin", "Kotlin (.kt)", ".kt", "KT", "#7F52FF"),
        new("go", "Go (.go)", ".go", "GO", "#00ADD8"),
        new("rust", "Rust (.rs)", ".rs", "RS", "#CE422B"),
        new("html", "HTML (.html)", ".html", "HTML", "#E34F26"),
        new("css", "CSS / SCSS (.css)", ".css", "CSS", "#264DE4"),
        new("xml", "XML / AXAML (.xml)", ".xml", "XML", "#7C3AED"),
        new("yaml", "YAML (.yml)", ".yml", "YML", "#78716C"),
        new("toml", "TOML (.toml)", ".toml", "TML", "#9C4221"),
        new("r", "R Statistical (.r)", ".r", "R", "#1D4ED8"),
        new("lua", "Lua (.lua)", ".lua", "LUA", "#000080"),
        new("plain", "Plain Text (.txt)", ".txt", "TXT", "#64748B")
    ];

    private readonly object _gate = new();
    private readonly string _scratchDirectory;
    private readonly ReadOnlySourceGuard? _sourceGuard;

    public ScratchFileService(string scratchDirectory, ReadOnlySourceGuard? sourceGuard = null)
    {
        _scratchDirectory = StemFiles.Given(scratchDirectory, nameof(scratchDirectory));
        _sourceGuard = sourceGuard;
    }

    public string ScratchDirectory => _scratchDirectory;

    public static ScratchLanguageSpec ResolveLanguage(string? languageIdOrExtension)
    {
        if (string.IsNullOrWhiteSpace(languageIdOrExtension))
        {
            return SupportedLanguages[0]; // Python by default
        }

        string token = languageIdOrExtension.Trim();
        string normalizedExt = token.StartsWith('.') ? token.ToLowerInvariant() : "." + token.ToLowerInvariant();

        var byId = SupportedLanguages.FirstOrDefault(l => string.Equals(l.Id, token, StringComparison.OrdinalIgnoreCase));
        if (byId is not null)
        {
            return byId;
        }

        var byExt = SupportedLanguages.FirstOrDefault(l => string.Equals(l.Extension, normalizedExt, StringComparison.OrdinalIgnoreCase));
        if (byExt is not null)
        {
            return byExt;
        }

        return new ScratchLanguageSpec(
            Id: token.TrimStart('.').ToLowerInvariant(),
            DisplayName: $"{token} ({normalizedExt})",
            Extension: normalizedExt,
            BadgeText: token.TrimStart('.').ToUpperInvariant(),
            BadgeHex: "#64748B");
    }

    public string CreateScratchFile(string? languageIdOrExtension = "python", string initialContent = "")
    {
        var spec = ResolveLanguage(languageIdOrExtension);

        lock (_gate)
        {
            Directory.CreateDirectory(_scratchDirectory);

            int maxIndex = 0;
            foreach (string file in Directory.EnumerateFiles(_scratchDirectory, "scratch_*"))
            {
                string name = Path.GetFileName(file);
                var m = ScratchIndexRegex.Match(name);
                if (m.Success && int.TryParse(m.Groups["num"].Value, out int num) && num > maxIndex)
                {
                    maxIndex = num;
                }
            }

            int nextIndex = maxIndex + 1;
            string filePath = Path.Combine(_scratchDirectory, $"scratch_{nextIndex}{spec.Extension}");
            while (File.Exists(filePath))
            {
                nextIndex++;
                filePath = Path.Combine(_scratchDirectory, $"scratch_{nextIndex}{spec.Extension}");
            }

            StemFiles.Write(_scratchDirectory, filePath, initialContent ?? string.Empty);
            _sourceGuard?.RegisterProtectedSource(filePath);
            return filePath;
        }
    }

    public IReadOnlyList<string> ListScratchFiles()
    {
        if (!Directory.Exists(_scratchDirectory))
        {
            return Array.Empty<string>();
        }

        return Directory.EnumerateFiles(_scratchDirectory)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToList();
    }

    public bool IsScratchFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        try
        {
            string full = Path.GetFullPath(filePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string root = _scratchDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return full.StartsWith(root + Path.DirectorySeparatorChar, cmp);
        }
        catch
        {
            return false;
        }
    }
}
