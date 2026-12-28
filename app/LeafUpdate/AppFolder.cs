using System.Text.Json.Nodes;

namespace DuplexScanPDF.Update;

/// <summary>S6.83q: the program folder of a packaged Leaf Studio and the folders beside it. A packaged folder has
/// <see cref="Manifest"/>, <see cref="VersionFile"/> and <see cref="KindFile"/> (tools/make_dist.py writes them; the installer writes
/// the kind "setup"); a build folder has none of them and is never changed.</summary>
public static class AppFolder
{
    public const string Exe = "Leaf Studio.exe", Manifest = "MANIFEST.json", KindFile = "install-kind.json", VersionFile = "version.json";
    public const string Portable = "portable", Setup = "setup";
    /// <summary>Q5 A: the one previous version, hidden, beside the program folder (the same disk: a rename).</summary>
    public const string PreviousSuffix = ".previous", NewSuffix = ".new", SwapSuffix = ".swap";
    /// <summary>The installer's AppId (tools/installer/LeafStudio.iss): its entry in 程式和功能 is HKCU\...\Uninstall\{AppId}_is1.</summary>
    public const string SetupAppId = "{6C1E8C1A-3B7F-4F5E-9C2D-83A0E5B1F7D4}";

    public static string Normal(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    public static string Beside(string folder, string suffix)
    {
        folder = Normal(folder);
        return Path.Combine(Path.GetDirectoryName(folder) ?? folder, Path.GetFileName(folder) + suffix);
    }

    public static string Previous(string folder) => Beside(folder, PreviousSuffix);

    /// <summary>"portable", "setup", or null (not a packaged folder).</summary>
    public static string? Kind(string folder)
    {
        string? kind = ReadString(Path.Combine(folder, KindFile), "kind");
        return kind is Portable or Setup ? kind : null;
    }

    /// <summary>The version in version.json (V1.0.0), or null.</summary>
    public static string? Version(string folder) => ReadString(Path.Combine(folder, VersionFile), "version");

    /// <summary>The previous version kept beside it, or null.</summary>
    public static string? PreviousVersion(string folder)
    {
        string previous = Previous(folder);
        return Directory.Exists(previous) && Listed(previous) is not null ? Version(previous) : null;
    }

    /// <summary>The paths MANIFEST.json lists ('/' between folders, case ignored), or null without one.</summary>
    public static HashSet<string>? Listed(string folder)
    {
        try
        {
            string file = Path.Combine(folder, Manifest);
            if (!File.Exists(file) || JsonNode.Parse(File.ReadAllText(file)) is not JsonObject o || o["files"] is not JsonArray files) return null;
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
                if (f?["path"]?.GetValue<string>() is { Length: > 0 } p) set.Add(p.Replace('\\', '/'));
            return set;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>Q11 A: a file can be made in the folder and beside it (the renames need both); else why not.</summary>
    public static string? NotWritable(string folder)
    {
        folder = Normal(folder);
        foreach (string dir in new[] { folder, Path.GetDirectoryName(folder) ?? folder })
        {
            string probe = Path.Combine(dir, ".leaf-update-probe-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "update.install.problem.readonly"; }
        }
        return null;
    }

    public static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    private static string? ReadString(string file, string name)
    {
        try { return File.Exists(file) && JsonNode.Parse(File.ReadAllText(file)) is JsonObject o ? o[name]?.GetValue<string>()?.Trim() : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>V1.0.0 = 1.0.0 = v1.0.0.</summary>
    public static bool SameVersion(string? a, string? b) =>
        a is not null && b is not null && string.Equals(a.Trim().TrimStart('V', 'v'), b.Trim().TrimStart('V', 'v'), StringComparison.Ordinal);
}
