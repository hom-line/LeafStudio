using DuplexScanPDF.Dsp;
using System.Runtime.InteropServices;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>S6.21 (E5 A): what a file is, for the filter chips, the type column and the actions.</summary>
public enum ExplorerKind { Folder, Pdf, Image, Audio, Office, Note, Program, Other }

/// <summary>S6.21 (E5 A): the chips above the list. Folders stay in every chip so one can keep going down.</summary>
public enum ExplorerFilter { All, Pdf, Image, Audio, Office, Note, Other }

/// <summary>One row of the 檔案總管's list: a file or folder as it was when listed. <see cref="Length"/> and
/// <see cref="ModifiedUtc"/> are what the write check compares with (FILE_CHANGED, E4 A). <see cref="IsLink"/>: a
/// symbolic link or junction (E9 A: marked, never followed when copying or moving).</summary>
public sealed record ExplorerItem(string Name, string FullPath, bool IsFolder, long Length, DateTime ModifiedUtc, bool IsLink = false,
    bool IsHidden = false, bool IsSystem = false)
{
    public string Extension => IsFolder ? "" : Path.GetExtension(Name);
    public ExplorerKind Kind => ExplorerKinds.Of(this);
}

/// <summary>File types (E5 A) and the program check (E9 A).</summary>
public static class ExplorerKinds
{
    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".heic" };
    private static readonly HashSet<string> Audio = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".m4a", ".aac", ".flac", ".ogg", ".wma", ".opus" };
    private static readonly HashSet<string> Office = new(StringComparer.OrdinalIgnoreCase)
        { ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".rtf", ".csv" };
    private static readonly HashSet<string> Notes = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".md", ".markdown", ".json", ".leafnote", ".xml", ".log" };

    /// <summary>S6.83e (Q1 A): text and code the 工作台 edits.</summary>
    private static readonly HashSet<string> EditorText = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".json", ".jsonl", ".xml", ".log", ".csv", ".tsv", ".ipynb", ".py", ".pyw", ".r", ".cs", ".fs", ".vb",
        ".c", ".h", ".cpp", ".hpp", ".cc", ".java", ".kt", ".go", ".rs", ".swift", ".ts", ".tsx", ".jsx", ".mjs", ".css", ".scss",
        ".html", ".htm", ".svg", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf", ".properties", ".sql", ".sh", ".tex", ".bib",
        ".rst", ".lua", ".rb", ".php", ".pl", ".m", ".gitignore", ".editorconfig", ".csproj", ".sln", ".props", ".targets",
    };

    /// <summary>S6.83e (Q1 A): what a double click opens in the 工作台: text and code, a Notebook, and what
    /// <paramref name="views"/> says its viewers show (the PDF, pictures, the sound and video it plays; S6.79-S6.81). Programs are
    /// not (E9 A: they are asked about).</summary>
    public static bool OpensInEditor(string path, Func<string, bool>? views)
    {
        string ext = Path.GetExtension(path ?? "");
        if (Programs.Contains(ext)) return false;
        return EditorText.Contains(ext) || views?.Invoke(path!) == true;
    }

    /// <summary>E9 A: opening one of these runs a program (or a script, or a shortcut to one), so the 檔案總管 asks
    /// 「這是程式，確定要執行嗎？」 first.</summary>
    public static readonly IReadOnlySet<string> Programs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".com", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".msi", ".msp", ".scr",
        ".pif", ".hta", ".cpl", ".msc", ".reg", ".lnk", ".url", ".appref-ms", ".jar",
    };

    /// <summary>S6.31 (D2 A): the picture of a file or folder (<see cref="Design.LeafGlyphs"/>); Leaf's own notes have the notebook.</summary>
    public static string Glyph(ExplorerItem item) => item.IsFolder ? "open" : Glyph(item.Extension);

    public static string Glyph(string extension) => extension.ToLowerInvariant() is ".tnote" or ".tncanvas" or ".leafnote" ? "notes" : OfExtension(extension) switch
    {
        ExplorerKind.Pdf => "file-pdf", ExplorerKind.Image => "picture", ExplorerKind.Audio => "file-audio",
        ExplorerKind.Office => "file-office", ExplorerKind.Note => "file-text", ExplorerKind.Program => "program", _ => "file",
    };

    public static ExplorerKind Of(ExplorerItem item) => item.IsFolder ? ExplorerKind.Folder : OfExtension(item.Extension);

    public static ExplorerKind OfExtension(string extension) =>
        string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase) ? ExplorerKind.Pdf
        : Images.Contains(extension) ? ExplorerKind.Image
        : Audio.Contains(extension) ? ExplorerKind.Audio
        : Office.Contains(extension) ? ExplorerKind.Office
        : Notes.Contains(extension) ? ExplorerKind.Note
        : Programs.Contains(extension) ? ExplorerKind.Program
        : ExplorerKind.Other;

    public static bool IsProgram(string path) => Programs.Contains(Path.GetExtension(path ?? ""));

    public static bool Passes(ExplorerItem item, ExplorerFilter filter) => filter switch
    {
        ExplorerFilter.All => true,
        _ when item.IsFolder => true,
        ExplorerFilter.Pdf => item.Kind == ExplorerKind.Pdf,
        ExplorerFilter.Image => item.Kind == ExplorerKind.Image,
        ExplorerFilter.Audio => item.Kind == ExplorerKind.Audio,
        ExplorerFilter.Office => item.Kind == ExplorerKind.Office,
        ExplorerFilter.Note => item.Kind == ExplorerKind.Note,
        _ => item.Kind is ExplorerKind.Program or ExplorerKind.Other,
    };

    /// <summary>The same file-name rule as the project folders (S6.3, Leaf.Artifacts Names.IsFileName): not empty, no
    /// spaces at either end, at most 200 characters, none of Windows' invalid characters, not ending with a dot, not "."
    /// or "..", not a device name such as CON or LPT1.</summary>
    public static bool IsFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name != name.Trim()) return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || name is "." or "..") return false;
        int dot = name.IndexOf('.');
        return !Reserved.Contains(dot < 0 ? name : name[..dot]);
    }

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };
}

/// <summary>S6.21 (E2, E9 A): paths the 檔案總管 accepts. Only local drives: a network path (\\server\share, a mapped
/// network drive) or a device path (\\?\, \\.\) is refused, in the address bar too.</summary>
public static class ExplorerPaths
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private struct FindData
    {
        public uint Attributes;
        public long Created, Accessed, Written;
        public uint SizeHigh, SizeLow, ReparseTag, Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindFirstFileW")]
    private static extern IntPtr FindFirstFile(string name, out FindData data);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);

    /// <summary>A junction, symbolic link or mounted drive: something that stands for another place. OneDrive's files
    /// are reparse points too, but they are the files themselves (no name-surrogate bit in the tag), so not links.
    /// When the tag cannot be read it counts as a link.</summary>
    public static bool IsLink(FileSystemInfo info)
    {
        if ((info.Attributes & FileAttributes.ReparsePoint) == 0) return false;
        return info.LinkTarget is not null || ReparseTag(info.FullName) is not { } tag || IsLinkTag(tag);
    }

    /// <summary>The reparse tag of the file or folder at <paramref name="path"/>; null when it cannot be read.</summary>
    internal static uint? ReparseTag(string path)
    {
        IntPtr h = FindFirstFile(path.TrimEnd((char)92), out var data);
        if (h == new IntPtr(-1)) return null;
        FindClose(h);
        return data.ReparseTag;
    }

    /// <summary>Windows' IsReparseTagNameSurrogate.</summary>
    internal static bool IsLinkTag(uint tag) => (tag & 0x20000000) != 0;

    /// <summary>Whether <paramref name="folder"/> or a folder above it is a link (junction or symbolic link): changes are
    /// not made through links, they could lead to a blocked folder (E9 A).</summary>
    public static bool ThroughLink(string folder)
    {
        try
        {
            for (var d = new DirectoryInfo(folder); d is not null && d.Parent is not null; d = d.Parent)
                if (d.Exists && IsLink(d)) return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
        return false;
    }

    /// <summary>The full, tidy path of <paramref name="input"/> (environment variables such as %USERPROFILE% are
    /// expanded; no backslash at the end except on a drive's root), or null when it is not a local path.</summary>
    public static string? Normalize(string? input, Func<string, DriveType>? driveType = null)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        return Local(Environment.ExpandEnvironmentVariables(input.Trim().Trim('"')), driveType);
    }

    /// <summary>The same for a path another program gave (S6.23): taken as it is, a % in a name is just a %.</summary>
    public static string? Local(string text, Func<string, DriveType>? driveType = null)
    {
        if (text.StartsWith(@"\\", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal)) return null;
        if (text.Length == 2 && text[1] == ':') text += "\\";
        if (!Path.IsPathFullyQualified(text)) return null;
        string full;
        try { full = Path.GetFullPath(text); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (full.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        string root = Path.GetPathRoot(full) ?? "";
        if (root.Length != 3) return null;
        var type = (driveType ?? DriveTypeOf)(root);
        if (type is DriveType.Network or DriveType.NoRootDirectory or DriveType.Unknown) return null;
        return full.Length > 3 ? full.TrimEnd('\\') : full;
    }

    public static DriveType DriveTypeOf(string root)
    {
        try { return new DriveInfo(root).DriveType; }
        catch (Exception e) when (e is ArgumentException or IOException) { return DriveType.Unknown; }
    }

    /// <summary><paramref name="path"/> is <paramref name="folder"/> or under it (both full paths; case ignored).</summary>
    public static bool Within(string path, string folder)
    {
        string f = folder.TrimEnd('\\');
        string p = path.TrimEnd('\\');
        return string.Equals(p, f, StringComparison.OrdinalIgnoreCase) || p.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The breadcrumb parts of <paramref name="path"/>: (shown name, full path) from the drive down.</summary>
    public static IReadOnlyList<(string Name, string Path)> Crumbs(string path)
    {
        var list = new List<(string, string)>();
        for (string? at = path; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
        {
            string name = Path.GetFileName(at);
            list.Add((name.Length == 0 ? at.TrimEnd('\\') : name, at));
        }
        list.Reverse();
        return list;
    }

    public static string? Parent(string path) => Path.GetDirectoryName(path) is { Length: > 0 } p ? p : null;
}

/// <summary>S6.21 (E1, E2 A): the folders the 檔案總管 needs to know: the person's own folders (left pane 本機), and
/// the folders nobody can allow changes in. Tests make their own.</summary>
public sealed record ExplorerPlaces(
    string Profile, string UsersRoot, string Desktop, string Downloads, string Documents, string Pictures, string Music, string Videos,
    IReadOnlyList<string> SystemFolders, IReadOnlyList<string> LeafOwn, string SystemDriveRoot)
{
    /// <summary>This computer's folders. <paramref name="appData"/> and <paramref name="localAppData"/> are the ones the
    /// program uses (the test kit's when DSP_SHELL_DATA is set): Leaf Studio's own folders there, and the older ones it
    /// came from, can never be changed from the 檔案總管.</summary>
    public static ExplorerPlaces ForThisPc(string appData, string localAppData, IEnumerable<string>? moreOwn = null)
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var system = new List<string> { windows, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) };
        var own = new List<string>
        {
            Path.Combine(appData, DataFolders.Name), Path.Combine(localAppData, DataFolders.Name),
            Path.Combine(appData, DataFolders.OldRoamingName), Path.Combine(localAppData, DataFolders.OldLocalName),
            Path.Combine(localAppData, DataFolders.OldProjectsName), Path.Combine(localAppData, "test_notes"),
        };
        if (moreOwn is not null) own.AddRange(moreOwn);
        string drive = Path.GetPathRoot(windows) is { Length: 3 } r ? r : @"C:\";
        return new ExplorerPlaces(profile, Path.GetDirectoryName(profile) ?? Path.Combine(drive, "Users"),
            Known(IdDesktop, Path.Combine(profile, "Desktop")), Known(IdDownloads, Path.Combine(profile, "Downloads")),
            Known(IdDocuments, Path.Combine(profile, "Documents")), Known(IdPictures, Path.Combine(profile, "Pictures")),
            Known(IdMusic, Path.Combine(profile, "Music")), Known(IdVideos, Path.Combine(profile, "Videos")),
            system.Where(s => s.Length > 0).ToList(), own, drive);
    }

    public IReadOnlyList<(string Key, string Path)> Own =>
        [("desktop", Desktop), ("downloads", Downloads), ("documents", Documents), ("pictures", Pictures), ("music", Music), ("videos", Videos)];

    private static readonly Guid IdDesktop = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
    private static readonly Guid IdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");
    private static readonly Guid IdDocuments = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7");
    private static readonly Guid IdPictures = new("33E28130-4E1E-4676-835A-98395C3BC3BB");
    private static readonly Guid IdMusic = new("4BD8D571-6D19-48D3-BE97-422220080E43");
    private static readonly Guid IdVideos = new("18989B1D-99B5-455B-841C-AB7C74E4DDFC");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    private static string Known(Guid id, string fallback)
    {
        try
        {
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var p) == 0)
            {
                try { return Marshal.PtrToStringUni(p) is { Length: > 0 } s ? s : fallback; }
                finally { Marshal.FreeCoTaskMem(p); }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        return fallback;
    }
}

/// <summary>How the 檔案總管 may treat a folder (E2 A).</summary>
public enum FolderAccess
{
    /// <summary>Can be looked at; changes need 「允許在這裡修改…」.</summary>
    ReadOnly,
    /// <summary>The person allowed changes here (or in a folder above it).</summary>
    Granted,
    /// <summary>In a project folder set to 可以寫入.</summary>
    Project,
    /// <summary>Windows, the program folders, ProgramData, other people's folders or Leaf Studio's own: look only, and
    /// changes can never be allowed.</summary>
    Blocked,
}

/// <summary>A folder of the open project.</summary>
public sealed record ExplorerScopeRoot(Guid Id, string Path, bool Writable);

/// <summary>S6.28 (P3, P4 A): the project shown in the project view, with its folders. <see cref="Archived"/>: it, or one
/// above it, is archived, so it can only be looked at.</summary>
public sealed record ExplorerScope(Guid Project, string Name, IReadOnlyList<ExplorerScopeRoot> Roots, bool Archived)
{
    /// <summary>The folder of the project that holds <paramref name="path"/> (the closest one; null: none).</summary>
    public ExplorerScopeRoot? RootOf(string path) =>
        Roots.Where(r => ExplorerPaths.Within(path, r.Path)).OrderByDescending(r => r.Path.TrimEnd('\\').Length).FirstOrDefault();

    public bool CanWrite(ExplorerScopeRoot root) => root.Writable && !Archived;
}

/// <summary>S6.21 (E2 A): who may change what. The whole computer can be looked at; changes only in the folders the
/// person allowed (<see cref="GrantStore"/>) and the project folders set to 可以寫入, never in a blocked folder.</summary>
public sealed class ExplorerPolicy
{
    private readonly ExplorerPlaces _places;
    private readonly GrantStore _grants;
    private readonly Func<IReadOnlyList<(string Path, bool Writable)>> _projects;

    public ExplorerPolicy(ExplorerPlaces places, GrantStore grants, Func<IReadOnlyList<(string Path, bool Writable)>>? projects = null)
    {
        _places = places;
        _grants = grants;
        _projects = projects ?? (() => []);
    }

    public ExplorerPlaces Places => _places;
    public GrantStore Grants => _grants;

    /// <summary>S6.28 (P4 A): the open project of the project view (null: the ordinary files view). Inside its folders only
    /// its own 「可以寫入」 counts, never 「允許在這裡修改…」.</summary>
    public ExplorerScope? Scope { get; init; }

    /// <summary>The item is, or holds, a folder of the open project that can only be looked at.</summary>
    public bool HoldsReadOnly(string path) => new[] { Scope, From }.Any(s => s is not null && s.Roots.Any(r => !s.CanWrite(r) && ExplorerPaths.Within(r.Path, path)));

    /// <summary>The project whose view the items were cut in, when they are pasted elsewhere: its setting still counts for
    /// its folders, also when the folder was allowed by itself (agy, S6.28).</summary>
    public ExplorerScope? From { get; init; }

    /// <summary>A folder of a project: what is copied here is compared with the original (S6.28, P4 A).</summary>
    public bool IsProject(string folder) => Scope?.RootOf(folder) is not null || _projects().Any(p => ExplorerPaths.Within(folder, p.Path));

    /// <summary>Windows, the program folders, ProgramData, Leaf Studio's own folders, and other people's folders under
    /// C:\Users (Public is shared and not blocked).</summary>
    public bool IsBlocked(string path)
    {
        // only local, fully written paths (no network or device paths, no ".." left in them)
        if (string.IsNullOrEmpty(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(path) || !string.Equals(Path.GetFullPath(path).TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return true;
        // C:\Users itself holds other people's folders
        if (string.Equals(path.TrimEnd('\\'), _places.UsersRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return true;
        if (_places.SystemFolders.Any(s => ExplorerPaths.Within(path, s))) return true;
        if (_places.LeafOwn.Any(s => ExplorerPaths.Within(path, s))) return true;
        if (ExplorerPaths.Within(path, _places.UsersRoot) && !ExplorerPaths.Within(path, _places.Profile))
        {
            string rest = path.TrimEnd('\\').Length > _places.UsersRoot.TrimEnd('\\').Length
                ? path[(_places.UsersRoot.TrimEnd('\\').Length + 1)..] : "";
            string first = rest.Split('\\')[0];
            if (first.Length > 0 && !string.Equals(first, "Public", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Whether the item at <paramref name="path"/> must not be renamed, moved, removed or replaced: it is
    /// blocked, or a blocked folder (or C:\Users, or a whole drive) is inside it.</summary>
    public bool IsProtectedItem(string path)
    {
        if (IsBlocked(path)) return true;
        if (Path.GetPathRoot(path) is { } root && string.Equals(root.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return true;
        return _places.SystemFolders.Concat(_places.LeafOwn).Append(_places.UsersRoot).Append(_places.Profile)
            .Any(s => ExplorerPaths.Within(s, path));
    }

    public FolderAccess Access(string folder)
    {
        if (IsBlocked(folder)) return FolderAccess.Blocked;
        if (From is { } f && f.RootOf(folder) is { } held && !f.CanWrite(held)) return FolderAccess.ReadOnly;
        if (Scope is { } s && s.RootOf(folder) is { } root) return s.CanWrite(root) ? FolderAccess.Project : FolderAccess.ReadOnly;
        if (From?.RootOf(folder) is not null) return FolderAccess.Project;
        if (_projects().Any(p => p.Writable && ExplorerPaths.Within(folder, p.Path))) return FolderAccess.Project;
        if (_grants.Folders.Any(g => ExplorerPaths.Within(folder, g))) return FolderAccess.Granted;
        return FolderAccess.ReadOnly;
    }

    public bool CanWrite(string folder) => Access(folder) is FolderAccess.Granted or FolderAccess.Project;

    /// <summary>Why 「允許在這裡修改…」 is refused for <paramref name="folder"/> (null: it may be allowed): "blocked",
    /// "system_drive" (the whole C:\, where Windows lives), "missing", "allowed" (already).</summary>
    public string? WhyNotGrant(string folder)
    {
        if (IsBlocked(folder)) return "blocked";
        if (string.Equals(folder.TrimEnd('\\'), _places.SystemDriveRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return "system_drive";
        if (!Directory.Exists(folder)) return "missing";
        if (CanWrite(folder)) return "allowed";
        return null;
    }

    /// <summary>Allows changes in <paramref name="folder"/> (after the person confirmed). Returns the refusal, or null.</summary>
    public string? Grant(string folder)
    {
        if (WhyNotGrant(folder) is { } why) return why;
        _grants.Add(folder);
        return null;
    }
}
