using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>One kind of file of Windows' 新增 list (S6.83f, F2 A): its extension, the name Windows shows, and what a new
/// one holds: nothing, a template file's bytes, or fixed bytes. Kinds that need a program to run are never here.</summary>
public sealed record ShellNewKind(string Extension, string Name, string How, string? Template = null, byte[]? Data = null);

/// <summary>The registry as the 新增 list reads it: only reads (tests give a pretend one, never the person's).</summary>
public interface IShellNewRegistry
{
    /// <summary>The sub keys of HKEY_CLASSES_ROOT\<paramref name="path"/> ("" for the root).</summary>
    IReadOnlyList<string> SubKeys(string path);
    /// <summary>A value of HKEY_CLASSES_ROOT\<paramref name="path"/> ("" is the default one); null when there is none.</summary>
    object? Value(string path, string name);
    /// <summary>Windows' own list of the extensions with a 新增 entry, when it keeps one (null: look at every one).</summary>
    IReadOnlyList<string>? Listed();
    /// <summary>Turns "@shell32.dll,-123" into its words (null: cannot).</summary>
    string? Indirect(string text);
    /// <summary>The folders a template name without a folder is looked for in.</summary>
    IReadOnlyList<string> TemplateFolders();
}

/// <summary>Reads Windows' 新增 list: for each extension, a ShellNew key under it or under its type. Only NullFile,
/// FileName (a template file) and Data are used; Command, Handler and Directory would run something, so are left out,
/// as are programs, shortcuts and the kinds the 檔案總管 makes itself.</summary>
public static class ExplorerShellNew
{
    /// <summary>A template larger than this is not copied.</summary>
    public const long MaxTemplate = 32L * 1024 * 1024;

    /// <summary>Extensions left out: Leaf's own kinds, shortcuts (F3 A) and what would run.</summary>
    public static readonly IReadOnlySet<string> Skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".py", ".ipynb", ".lnk", ".url", ".library-ms",
    };

    public static IReadOnlyList<ShellNewKind> Kinds(IShellNewRegistry reg)
    {
        var found = new List<ShellNewKind>();
        IEnumerable<string> extensions = reg.Listed() ?? reg.SubKeys("").Where(k => k.StartsWith('.'));
        foreach (string ext in extensions.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!ext.StartsWith('.') || ext.Length < 2 || Skipped.Contains(ext) || ExplorerKinds.IsProgram("x" + ext)) continue;
            try { if (One(reg, ext) is { } kind) found.Add(kind); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { }
        }
        return found.OrderBy(k => k.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static ShellNewKind? One(IShellNewRegistry reg, string ext)
    {
        string? type = reg.Value(ext, "") as string;
        // where the ShellNew key may be: under the type named by the extension first, as Windows does
        var places = new List<string>();
        if (!string.IsNullOrWhiteSpace(type)) places.Add(ext + "\\" + type + "\\ShellNew");
        places.Add(ext + "\\ShellNew");
        foreach (string place in places)
        {
            var subs = reg.SubKeys(Path.GetDirectoryName(place)!);
            if (!subs.Any(s => string.Equals(s, "ShellNew", StringComparison.OrdinalIgnoreCase))) continue;
            if (reg.Value(place, "Command") is not null || reg.Value(place, "Handler") is not null || reg.Value(place, "Directory") is not null) return null;
            string name = Name(reg, ext, type, place);
            if (name.Length == 0) return null;
            if (reg.Value(place, "NullFile") is not null) return new ShellNewKind(ext, name, "empty");
            if (reg.Value(place, "FileName") is string file && Template(reg, file) is { } path) return new ShellNewKind(ext, name, "template", Template: path);
            switch (reg.Value(place, "Data"))
            {
                case byte[] bytes: return new ShellNewKind(ext, name, "data", Data: bytes);
                case string text: return new ShellNewKind(ext, name, "data", Data: Encoding.UTF8.GetBytes(text));
            }
            return null;
        }
        return null;
    }

    /// <summary>The name Windows shows: the ShellNew key's ItemName, else the type's FriendlyTypeName or its default
    /// value.</summary>
    private static string Name(IShellNewRegistry reg, string ext, string? type, string place)
    {
        string? Words(object? v) => v is string s && s.Length > 0 ? s.StartsWith('@') ? reg.Indirect(s) : s : null;
        string? name = Words(reg.Value(place, "ItemName"));
        if (name is null && !string.IsNullOrWhiteSpace(type))
            name = Words(reg.Value(type, "FriendlyTypeName")) ?? Words(reg.Value(type, ""));
        return (name ?? "").Trim();
    }

    private static string? Template(IShellNewRegistry reg, string file)
    {
        file = Environment.ExpandEnvironmentVariables(file);
        var tries = Path.IsPathFullyQualified(file) ? [file] : reg.TemplateFolders().Select(f => Path.Combine(f, file));
        foreach (string t in tries)
        {
            try
            {
                var info = new FileInfo(t);
                if (info.Exists && info.Length <= MaxTemplate && (info.Attributes & FileAttributes.ReparsePoint) == 0) return info.FullName;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        return null;
    }

    /// <summary>What a new file of <paramref name="kind"/> holds (null: the template cannot be read now).</summary>
    public static byte[]? Content(ShellNewKind kind)
    {
        switch (kind.How)
        {
            case "empty": return [];
            case "data": return kind.Data ?? [];
            case "template" when kind.Template is { } t:
                try { return new FileInfo(t).Length <= MaxTemplate ? File.ReadAllBytes(t) : null; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
            default: return null;
        }
    }
}

/// <summary>The real registry, read only.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsShellNewRegistry : IShellNewRegistry
{
    public IReadOnlyList<string> SubKeys(string path)
    {
        using var key = path.Length == 0 ? null : Registry.ClassesRoot.OpenSubKey(path, writable: false);
        return (path.Length == 0 ? Registry.ClassesRoot : key)?.GetSubKeyNames() ?? [];
    }

    public object? Value(string path, string name)
    {
        using var key = Registry.ClassesRoot.OpenSubKey(path, writable: false);
        return key?.GetValue(name);
    }

    public IReadOnlyList<string>? Listed()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Discardable\PostSetup\ShellNew", writable: false);
        return key?.GetValue("Classes") is string[] { Length: > 0 } list ? list : null;
    }

    public string? Indirect(string text)
    {
        var sb = new StringBuilder(512);
        return SHLoadIndirectString(text, sb, (uint)sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : null;
    }

    public IReadOnlyList<string> TemplateFolders() =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.Templates),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonTemplates),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "ShellNew"),
    ];

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, uint size, IntPtr reserved);
}
