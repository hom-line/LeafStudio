using System.Security.Cryptography;
using System.Text.Json;

namespace TestNotes.DocumentCore;

public sealed class NotesCenterSettings
{
    public int Version { get; set; } = 1;
    public List<string> Roots { get; set; } = new();
}

public sealed record NotesCenterEntry(string Path, string Kind, string Title, Guid DocumentId,
    int Pages, long Bytes, string Sha256, string Status, string Root);

public static class NotesCenterIndex
{
    public const int MaxRoots = 16;
    public const int MaxFiles = 10000;
    public static string SettingsPath => System.IO.Path.Combine(
        AppDataRoots.Local,
        "test_notes", "notes_center_roots.json");
    public static string DefaultRoot => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "test_notes");

    public static NotesCenterSettings Load(string? path = null)
    {
        path ??= SettingsPath;
        if (!File.Exists(path)) return new NotesCenterSettings { Roots = new() { DefaultRoot } };
        if (new FileInfo(path).Length > 128 * 1024) throw new InvalidDataException("Notes Center configuration too large.");
        var config = JsonSerializer.Deserialize<NotesCenterSettings>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Invalid Notes Center configuration.");
        Validate(config);
        return config;
    }

    public static void Validate(NotesCenterSettings config)
    {
        if (config.Version != 1 || config.Roots is null || config.Roots.Count > MaxRoots)
            throw new InvalidDataException("Invalid Notes Center settings.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in config.Roots)
        {
            if (string.IsNullOrWhiteSpace(root) || root.Length > 1000 ||
                !System.IO.Path.IsPathFullyQualified(root) ||
                !seen.Add(System.IO.Path.GetFullPath(root).TrimEnd(System.IO.Path.DirectorySeparatorChar)))
                throw new InvalidDataException("Duplicate or invalid Notes Center root.");
        }
    }

    public static void AddRoot(NotesCenterSettings settings, string folder)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        var full = System.IO.Path.GetFullPath(folder).TrimEnd(System.IO.Path.DirectorySeparatorChar);
        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Reparse-point roots are not supported.");
        if (!settings.Roots.Contains(full, StringComparer.OrdinalIgnoreCase)) settings.Roots.Add(full);
        Validate(settings);
    }

    public static void Save(NotesCenterSettings settings, string? path = null)
    {
        Validate(settings);
        path ??= SettingsPath;
        string directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        string tmp = System.IO.Path.Combine(directory, ".notes-center-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, settings);
                stream.Flush(true);
            }
            _ = Load(tmp);
            if (File.Exists(path)) File.Replace(tmp, path, path + ".bak");
            else File.Move(tmp, path);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public static IReadOnlyList<NotesCenterEntry> Scan(NotesCenterSettings settings)
    {
        Validate(settings);
        var result = new List<NotesCenterEntry>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
            ReturnSpecialDirectories = false };
        foreach (string folder in settings.Roots)
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var file in Directory.EnumerateFiles(folder,"*", options))
            {
                string ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
                if (ext is not (".tnote" or ".md" or ".txt" or ".tnpack" or ".canvas")) continue;
                var absolute = System.IO.Path.GetFullPath(file);
                if (!paths.Add(absolute)) continue;
                if (result.Count >= MaxFiles) throw new InvalidDataException("Notes Center scan limit exceeded.");
                try
                {
                    var info = new FileInfo(absolute);
                    if (info.Length > 80L * 1024 * 1024) throw new InvalidDataException("File too large for indexed preview.");
                    if (ext == ".tnote")
                    {
                        var verified = NoteArchive.Load(absolute);
                        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(absolute)));
                        result.Add(new NotesCenterEntry(absolute, ext, verified.Document.Title,
                            verified.Document.Id, verified.Document.Pages.Count, info.Length, hash, "VERIFIED", folder));
                    }
                    else
                    {
                        result.Add(new NotesCenterEntry(absolute, ext,
                            System.IO.Path.GetFileNameWithoutExtension(absolute), Guid.Empty, 0,
                            info.Length, "", "EXTERNAL_PREVIEW_ONLY", folder));
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
                {
                    result.Add(new NotesCenterEntry(absolute, ext,
                        System.IO.Path.GetFileNameWithoutExtension(absolute), Guid.Empty, 0, 0, "",
                        "INVALID: " + ex.GetType().Name, folder));
                }
            }
        }
        return result.OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
