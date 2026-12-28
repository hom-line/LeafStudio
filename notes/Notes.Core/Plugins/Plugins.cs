using System.Text.Json;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Notes.Plugins;

/// <summary>What a plugin may read or write. There is deliberately no network permission (PLAN 6, CLAUDE.md rule 8).</summary>
public enum PluginPermission { ReadNoteTitles, ReadNoteText, ReadTags, ReadDates, WriteOwnData }

public sealed record PluginManifest(string Id, string Name, string Author, string Description,
    IReadOnlyList<PluginPermission> Permissions, bool BuiltIn);

/// <summary>First batch (NC-D10 recommendation): built-in plugins only. They ship and are tested with the program;
/// the switch only shows or hides them. No third-party code is ever loaded.</summary>
public static class BuiltInPlugins
{
    private const string Author = "DuplexScanPDF";
    public static IReadOnlyList<PluginManifest> All { get; } =
    [
        new("calendar", "日曆檢視", Author, "依日期瀏覽筆記，點日期看當天修改的筆記。",
            [PluginPermission.ReadNoteTitles, PluginPermission.ReadDates], true),
        new("kanban", "看板", Author, "依標籤把筆記排成幾欄，拖曳卡片換欄。",
            [PluginPermission.ReadNoteTitles, PluginPermission.ReadTags, PluginPermission.WriteOwnData], true),
        new("query", "筆記查詢", Author, "用條件（標籤、日期、有沒有錄音或 PDF）列出筆記表格。",
            [PluginPermission.ReadNoteTitles, PluginPermission.ReadTags, PluginPermission.ReadDates], true),
        new("templates", "範本", Author, "建立新筆記時套用自己存的範本。",
            [PluginPermission.ReadNoteText, PluginPermission.WriteOwnData], true),
        new("daily", "每日筆記", Author, "每天一篇以日期為標題的筆記，一鍵開啟今天那篇。",
            [PluginPermission.ReadNoteTitles, PluginPermission.ReadDates], true),
    ];

    public static PluginManifest? Find(string id) => All.FirstOrDefault(p => p.Id == id);
}

public sealed class PluginSettings
{
    public int Version { get; set; } = 1;
    public Dictionary<string, bool> Enabled { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, JsonElement> Settings { get; set; } = new(StringComparer.Ordinal);

    public bool IsEnabled(string id) => Enabled.TryGetValue(id, out bool on) && on;
}

public sealed record PluginSettingsLoad(PluginSettings Settings, IReadOnlyList<string> Warnings);

/// <summary><c>plugins_v1/enabled.json</c>. A bad file means "all plugins off" plus a warning; the notes
/// themselves are never affected (PLAN N6 ②, ⑤). Each plugin may write only under its own data folder.</summary>
public static class PluginSettingsStore
{
    public const long MaxBytes = 1024 * 1024;
    public const int MaxSettingsBytesPerPlugin = 64 * 1024;
    private static readonly Regex IdPattern = new("^[a-z][a-z0-9-]{1,39}$", RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultDirectory =>
        Path.Combine(TestNotes.DocumentCore.AppDataRoots.Local, "test_notes", "plugins_v1");

    public static PluginSettingsLoad Load(string path)
    {
        var warnings = new List<string>();
        if (!File.Exists(path)) return new(new PluginSettings(), warnings);
        PluginSettings? s;
        try { s = JsonSerializer.Deserialize<PluginSettings>(SafeFiles.ReadBounded(path, MaxBytes), Json); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return new(new PluginSettings(), ["SETTINGS_UNREADABLE_ALL_OFF: " + ex.GetType().Name]);
        }
        if (s is null || s.Version != 1 || s.Enabled is null || s.Settings is null)
            return new(new PluginSettings(), ["SETTINGS_INVALID_ALL_OFF"]);
        var clean = new PluginSettings();
        foreach (var (id, on) in s.Enabled)
        {
            if (BuiltInPlugins.Find(id) is null) { warnings.Add("UNKNOWN_PLUGIN_DROPPED: " + Short(id)); continue; }
            clean.Enabled[id] = on;
        }
        foreach (var (id, value) in s.Settings)
        {
            if (BuiltInPlugins.Find(id) is null) { warnings.Add("UNKNOWN_PLUGIN_DROPPED: " + Short(id)); continue; }
            if (value.GetRawText().Length > MaxSettingsBytesPerPlugin) { warnings.Add("SETTINGS_TOO_LARGE: " + id); continue; }
            clean.Settings[id] = value.Clone();
        }
        return new(clean, warnings);
    }

    public static void Save(string path, PluginSettings settings)
    {
        if (settings.Enabled.Keys.Concat(settings.Settings.Keys).Any(id => BuiltInPlugins.Find(id) is null))
            throw new InvalidDataException("Unknown plugin ID.");
        if (settings.Settings.Values.Any(v => v.GetRawText().Length > MaxSettingsBytesPerPlugin))
            throw new InvalidDataException("Plugin settings too large.");
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(settings, Json);
        if (bytes.LongLength > MaxBytes) throw new InvalidDataException("Plugin settings too large.");
        SafeFiles.WriteAtomic(path, s => s.Write(bytes), tmp =>
        {
            var back = Load(tmp);
            if (back.Warnings.Count != 0) throw new InvalidDataException("Plugin settings verification failed.");
        });
    }

    /// <summary>The only folder a plugin may write to: <c>&lt;plugins_v1&gt;\data\&lt;id&gt;</c>.</summary>
    public static string DataFolder(string pluginsRoot, string id)
    {
        if (id is null || !IdPattern.IsMatch(id) || BuiltInPlugins.Find(id) is null) throw new ArgumentException("Unknown plugin ID.", nameof(id));
        string root = Path.GetFullPath(Path.Combine(pluginsRoot, "data"));
        string dir = Path.GetFullPath(Path.Combine(root, id));
        if (!dir.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Plugin folder escapes its root.");
        return dir;
    }

    /// <summary>Resolve a file a plugin wants to write; anything outside its own data folder is refused.</summary>
    public static string PluginFile(string pluginsRoot, string id, string relative)
    {
        string dir = DataFolder(pluginsRoot, id);
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':'))
            throw new UnauthorizedAccessException("PLUGIN_WRITE_OUTSIDE_OWN_FOLDER");
        string full = Path.GetFullPath(Path.Combine(dir, relative));
        if (!full.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("PLUGIN_WRITE_OUTSIDE_OWN_FOLDER");
        return full;
    }

    private static string Short(string id) => id.Length > 40 ? id[..40] : id;
}
