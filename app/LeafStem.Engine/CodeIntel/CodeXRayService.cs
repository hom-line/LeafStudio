// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text.RegularExpressions;
using LeafStem.Core.Models;
using LeafStem.Engine.Python;

namespace LeafStem.Engine.CodeIntel;

public enum PythonImportStatus
{
    StdLib,
    Installed,
    LocalModule,
    Missing
}

public sealed record ImportXRayItem(
    int Line,
    string ModuleName,
    string SuggestedPipPackage,
    PythonImportStatus Status,
    string? InstalledVersion,
    string SuggestedInstallCommand,
    string InlayLabel,
    string TooltipText);

public sealed record PathXRayItem(
    int Line,
    int StartColumn,
    int Length,
    string RawExpression,
    string ResolvedFullPath,
    bool IsDirectory,
    long SizeBytes,
    string BadgeLabel,
    string TooltipText);

public sealed record CodeXRayReport(
    IReadOnlyList<ImportXRayItem> Imports,
    IReadOnlyList<PathXRayItem> Paths);

/// <summary>
/// Offline Code X-Ray Engine:
/// 1. Python Import real-time offline audit against Python 3 stdlib, active Conda/Venv site-packages
///    (via <see cref="PythonSitePackagesReader"/>), and local workspace modules.
/// 2. Read-only filesystem path detection in code string literals (<c>r"D:\..."</c>, <c>"./data.mat"</c>,
///    <c>Path(...) / "file.md"</c>) enabling one-click multi-modal tab penetration.
/// </summary>
public sealed class CodeXRayService
{
    private static readonly HashSet<string> PythonStdLibModules = new(StringComparer.Ordinal)
    {
        "__future__", "abc", "aifc", "argparse", "array", "ast", "asynchat", "asyncio", "asyncore",
        "atexit", "audioop", "base64", "bdb", "binascii", "bisect", "builtins", "bz2", "calendar",
        "cgi", "cgitb", "chunk", "cmath", "cmd", "code", "codecs", "codeop", "collections", "colorsys",
        "compileall", "concurrent", "configparser", "contextlib", "contextvars", "copy", "copyreg",
        "cProfile", "crypt", "csv", "ctypes", "curses", "dataclasses", "datetime", "dbm", "decimal",
        "difflib", "dis", "distutils", "doctest", "email", "encodings", "ensurepip", "enum", "errno",
        "faulthandler", "fcntl", "filecmp", "fileinput", "fnmatch", "fractions", "ftplib", "functools",
        "gc", "getopt", "getpass", "gettext", "glob", "graphlib", "grp", "gzip", "hashlib", "heapq",
        "hmac", "html", "http", "idlelib", "imaplib", "imghdr", "imp", "importlib", "inspect", "io",
        "ipaddress", "itertools", "json", "keyword", "lib2to3", "linecache", "locale", "logging",
        "lzma", "mailbox", "mailcap", "marshal", "math", "mimetypes", "mmap", "modulefinder", "msilib",
        "msvcrt", "multiprocessing", "netrc", "nis", "nntplib", "numbers", "operator", "optparse", "os",
        "ossaudiodev", "pathlib", "pdb", "pickle", "pickletools", "pipes", "pkgutil", "platform",
        "plistlib", "poplib", "posix", "posixpath", "pprint", "profile", "pstats", "pty", "pwd",
        "py_compile", "pyclbr", "pydoc", "queue", "quopri", "random", "re", "readline", "reprlib",
        "resource", "rlcompleter", "runpy", "sched", "secrets", "select", "selectors", "shelve",
        "shlex", "shutil", "signal", "site", "smtpd", "smtplib", "sndhdr", "socket", "socketserver",
        "spwd", "sqlite3", "ssl", "stat", "statistics", "string", "stringprep", "struct", "subprocess",
        "sunau", "symtable", "sys", "sysconfig", "syslog", "tabnanny", "tarfile", "telnetlib",
        "tempfile", "termios", "test", "textwrap", "threading", "time", "timeit", "tkinter", "token",
        "tokenize", "tomllib", "trace", "traceback", "tracemalloc", "tty", "turtle", "turtledemo",
        "types", "typing", "unicodedata", "unittest", "urllib", "uu", "uuid", "venv", "warnings",
        "wave", "weakref", "webbrowser", "winreg", "winsound", "wsgiref", "xdrlib", "xml", "xmlrpc",
        "zipapp", "zipfile", "zipimport", "zlib", "zoneinfo"
    };

    private static readonly Dictionary<string, string> ImportToPipPackageMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cv2"] = "opencv-python",
        ["PIL"] = "pillow",
        ["sklearn"] = "scikit-learn",
        ["yaml"] = "pyyaml",
        ["bs4"] = "beautifulsoup4",
        ["dotenv"] = "python-dotenv",
        ["dateutil"] = "python-dateutil",
        ["Crypto"] = "pycryptodome",
        ["skimage"] = "scikit-image",
        ["wx"] = "wxPython",
        ["serial"] = "pyserial",
        ["usb"] = "pyusb",
        ["fitz"] = "pymupdf",
        ["docx"] = "python-docx",
        ["pptx"] = "python-pptx",
        ["OpenSSL"] = "pyOpenSSL",
        ["gi"] = "PyGObject",
        ["Bio"] = "biopython",
        ["google"] = "google-api-python-client",
        ["grpc"] = "grpcio",
        ["jwt"] = "PyJWT",
        ["magic"] = "python-magic",
        ["lxml"] = "lxml"
    };

    private static readonly Regex PythonImportRegex = new(
        @"^\s*(?:from\s+(?<fromMod>\.+[A-Za-z0-9_\.]*|[A-Za-z_][A-Za-z0-9_\.]*)\s+import\b|import\s+(?<impMods>.+))$",
        RegexOptions.Compiled);

    private static readonly Regex StringLiteralRegex = new(
        @"(?<prefix>[rRbBuUfF]{0,2})(?<quote>""|')(?<val>[^""'\r\n]{2,260})\k<quote>",
        RegexOptions.Compiled);

    private static readonly Regex PathJoinTailRegex = new(
        @"Path\s*\((?<base>[^)\r\n]*)\)\s*/\s*(?<q>""|')(?<seg>[^""'\r\n]{1,180})\k<q>",
        RegexOptions.Compiled);

    public CodeXRayReport Analyze(
        string? filePath,
        string? sourceCode,
        string? languageExtension,
        PythonEnvironmentInfo? activePythonEnv,
        string? workspaceRoot = null)
    {
        if (string.IsNullOrEmpty(sourceCode))
        {
            return new CodeXRayReport(Array.Empty<ImportXRayItem>(), Array.Empty<PathXRayItem>());
        }

        string ext = ResolveExt(filePath, languageExtension);
        IReadOnlyList<ImportXRayItem> imports = ext is ".py" or ".pyw"
            ? AnalyzePythonImports(filePath, sourceCode, activePythonEnv, workspaceRoot)
            : Array.Empty<ImportXRayItem>();

        var paths = ScanPathLinks(filePath, sourceCode, workspaceRoot);
        return new CodeXRayReport(imports, paths);
    }

    public IReadOnlyList<ImportXRayItem> AnalyzePythonImports(
        string? filePath,
        string sourceCode,
        PythonEnvironmentInfo? activePythonEnv,
        string? workspaceRoot = null)
    {
        var results = new List<ImportXRayItem>();
        if (string.IsNullOrWhiteSpace(sourceCode)) return results;

        // Build normalized installed package lookup from PythonSitePackagesReader (millisecond file scan, zero subprocess!)
        var installedLookup = new Dictionary<string, PythonPackageInfo>(StringComparer.OrdinalIgnoreCase);
        if (activePythonEnv is { IsValid: true })
        {
            foreach (var pkg in PythonSitePackagesReader.ReadInstalledPackages(activePythonEnv))
            {
                installedLookup[NormalizePkgKey(pkg.Name)] = pkg;
            }
        }

        string? fileDir = !string.IsNullOrWhiteSpace(filePath) && !filePath.StartsWith("untitled:", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(Path.GetFullPath(filePath))
            : null;
        string pythonExe = activePythonEnv is { IsValid: true } && !string.IsNullOrWhiteSpace(activePythonEnv.PythonExecutablePath)
            ? activePythonEnv.PythonExecutablePath
            : "python";

        string[] lines = sourceCode.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        bool inTripleDouble = false;
        bool inTripleSingle = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i];
            int lineNum = i + 1;

            if (inTripleDouble || inTripleSingle)
            {
                string delim = inTripleDouble ? "\"\"\"" : "'''";
                if (raw.Contains(delim, StringComparison.Ordinal))
                {
                    inTripleDouble = false;
                    inTripleSingle = false;
                }
                continue;
            }

            string trimmed = raw.Trim();
            if (trimmed.StartsWith("\"\"\"", StringComparison.Ordinal) && CountSub(trimmed, "\"\"\"") % 2 == 1) { inTripleDouble = true; continue; }
            if (trimmed.StartsWith("'''", StringComparison.Ordinal) && CountSub(trimmed, "'''") % 2 == 1) { inTripleSingle = true; continue; }
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;

            // Strip trailing inline comment
            int hashIdx = trimmed.IndexOf('#');
            string codeOnly = hashIdx >= 0 ? trimmed[..hashIdx].TrimEnd() : trimmed;

            var m = PythonImportRegex.Match(codeOnly);
            if (!m.Success) continue;

            var topModules = new List<string>();
            if (m.Groups["fromMod"].Success)
            {
                string mod = m.Groups["fromMod"].Value.Trim();
                if (mod.StartsWith('.'))
                {
                    // Explicit relative import (from .foo import bar) -> local module
                    results.Add(new ImportXRayItem(
                        lineNum, mod, mod, PythonImportStatus.LocalModule, null, string.Empty,
                        string.Empty, $"本機相對模組：{mod}"));
                    continue;
                }

                string top = mod.Split('.')[0];
                if (!string.IsNullOrWhiteSpace(top)) topModules.Add(top);
            }
            else if (m.Groups["impMods"].Success)
            {
                foreach (string part in m.Groups["impMods"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    string modPart = part.Split(" as ", StringSplitOptions.TrimEntries)[0].Trim();
                    string top = modPart.Split('.')[0];
                    if (!string.IsNullOrWhiteSpace(top) && Regex.IsMatch(top, @"^[A-Za-z_][A-Za-z0-9_]*$"))
                    {
                        topModules.Add(top);
                    }
                }
            }

            foreach (string modName in topModules.Distinct(StringComparer.Ordinal))
            {
                if (PythonStdLibModules.Contains(modName))
                {
                    results.Add(new ImportXRayItem(
                        lineNum, modName, modName, PythonImportStatus.StdLib, null, string.Empty,
                        string.Empty, $"Python 標準庫模組：{modName}"));
                    continue;
                }

                if (IsLocalWorkspaceModule(modName, fileDir, workspaceRoot))
                {
                    results.Add(new ImportXRayItem(
                        lineNum, modName, modName, PythonImportStatus.LocalModule, null, string.Empty,
                        string.Empty, $"工作區本機模組：{modName}.py"));
                    continue;
                }

                string pipName = ImportToPipPackageMap.TryGetValue(modName, out string? mapped) ? mapped : modName;
                if (installedLookup.TryGetValue(NormalizePkgKey(modName), out var foundPkg) ||
                    installedLookup.TryGetValue(NormalizePkgKey(pipName), out foundPkg))
                {
                    results.Add(new ImportXRayItem(
                        lineNum, modName, pipName, PythonImportStatus.Installed, foundPkg.Version, string.Empty,
                        string.Empty, $"已安裝套件：{foundPkg.Name} {foundPkg.Version} ({activePythonEnv?.GetStatusBarLabel()})"));
                    continue;
                }

                // Only flag as Missing when an active Python environment is configured (or report clearly)
                string installCmd = $"& \"{pythonExe}\" -m pip install {pipName}";
                string envHint = activePythonEnv is not null ? activePythonEnv.GetStatusBarLabel() : "目前環境";
                results.Add(new ImportXRayItem(
                    Line: lineNum,
                    ModuleName: modName,
                    SuggestedPipPackage: pipName,
                    Status: PythonImportStatus.Missing,
                    InstalledVersion: null,
                    SuggestedInstallCommand: installCmd,
                    InlayLabel: $"⚠ 未安裝: {pipName}",
                    TooltipText: $"於 {envHint} 未偵測到套件「{pipName}」（模組 {modName}）。\n點擊此標籤將安裝指令帶入底部終端機由您確認執行：\n{installCmd}"));
            }
        }

        return results;
    }

    public IReadOnlyList<PathXRayItem> ScanPathLinks(
        string? filePath,
        string sourceCode,
        string? workspaceRoot = null)
    {
        var results = new List<PathXRayItem>();
        if (string.IsNullOrWhiteSpace(sourceCode)) return results;

        var searchBaseDirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(filePath) && !filePath.StartsWith("untitled:", StringComparison.OrdinalIgnoreCase))
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) searchBaseDirs.Add(dir);
        }
        if (!string.IsNullOrWhiteSpace(workspaceRoot) && Directory.Exists(workspaceRoot) &&
            !searchBaseDirs.Contains(workspaceRoot, StringComparer.OrdinalIgnoreCase))
        {
            searchBaseDirs.Add(workspaceRoot);
        }

        string[] lines = sourceCode.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var seenPerLine = new HashSet<(int Line, string ResolvedPath)>();

        for (int i = 0; i < lines.Length && results.Count < 120; i++)
        {
            string line = lines[i];
            int lineNum = i + 1;

            // 1. Check Path(...) / "segment" pattern
            foreach (Match pm in PathJoinTailRegex.Matches(line))
            {
                string seg = pm.Groups["seg"].Value.Trim();
                string baseArg = pm.Groups["base"].Value.Trim().Trim('"', '\'');
                if (string.IsNullOrWhiteSpace(seg)) continue;

                var candidateBases = new List<string>(searchBaseDirs);
                if (!string.IsNullOrWhiteSpace(baseArg) && Directory.Exists(baseArg))
                {
                    candidateBases.Insert(0, baseArg);
                }

                if (TryResolveExistingPath(seg, candidateBases, out string resolved, out bool isDir, out long size))
                {
                    if (seenPerLine.Add((lineNum, resolved)))
                    {
                        results.Add(BuildPathItem(lineNum, pm.Groups["seg"].Index + 1, seg.Length, pm.Value, resolved, isDir, size));
                    }
                }
            }

            // 2. Check string literals containing Windows absolute paths or relative file paths
            foreach (Match sm in StringLiteralRegex.Matches(line))
            {
                string val = sm.Groups["val"].Value.Trim();
                if (!LooksLikeFilePath(val)) continue;

                string unescaped = sm.Groups["prefix"].Value.Contains('r', StringComparison.OrdinalIgnoreCase)
                    ? val
                    : val.Replace("\\\\", "\\", StringComparison.Ordinal);

                if (TryResolveExistingPath(unescaped, searchBaseDirs, out string resolved, out bool isDir, out long size))
                {
                    if (seenPerLine.Add((lineNum, resolved)))
                    {
                        results.Add(BuildPathItem(lineNum, sm.Groups["val"].Index + 1, sm.Groups["val"].Length, sm.Value, resolved, isDir, size));
                    }
                }
            }
        }

        return results;
    }

    private static PathXRayItem BuildPathItem(
        int line,
        int startCol,
        int length,
        string rawExpr,
        string resolvedFullPath,
        bool isDir,
        long sizeBytes)
    {
        string badge = isDir ? "↗ 目錄" : $"↗ {AssetPreviewClassifier.FormatFileSize(sizeBytes)}";
        string tip = isDir
            ? $"本機目錄：{resolvedFullPath}\nCtrl+點擊或點此徽章切換檢視"
            : $"本機檔案：{resolvedFullPath}\n大小：{AssetPreviewClassifier.FormatFileSize(sizeBytes)}\nCtrl+點擊或點此徽章以多模態分頁唯讀開啟";

        return new PathXRayItem(line, startCol, length, rawExpr, resolvedFullPath, isDir, sizeBytes, badge, tip);
    }

    private static bool LooksLikeFilePath(string val)
    {
        if (val.Length < 3 || val.Length > 260) return false;
        if (val.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            val.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            val.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Windows drive path (C:\... or D:/...)
        if (val.Length >= 3 && char.IsLetter(val[0]) && val[1] == ':' && (val[2] == '\\' || val[2] == '/'))
        {
            return true;
        }

        // Relative path with slash or known extension
        if (val.StartsWith("./", StringComparison.Ordinal) ||
            val.StartsWith("../", StringComparison.Ordinal) ||
            val.StartsWith(".\\", StringComparison.Ordinal) ||
            val.StartsWith("..\\", StringComparison.Ordinal))
        {
            return true;
        }

        if ((val.Contains('/') || val.Contains('\\')) && Path.HasExtension(val) && !val.Contains(' '))
        {
            return true;
        }

        return false;
    }

    private static bool TryResolveExistingPath(
        string rawPath,
        IReadOnlyList<string> baseDirs,
        out string resolvedFullPath,
        out bool isDirectory,
        out long sizeBytes)
    {
        resolvedFullPath = string.Empty;
        isDirectory = false;
        sizeBytes = 0;

        try
        {
            string normalized = rawPath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalized))
            {
                return CheckExists(normalized, out resolvedFullPath, out isDirectory, out sizeBytes);
            }

            foreach (string baseDir in baseDirs)
            {
                string combined = Path.Combine(baseDir, normalized);
                if (CheckExists(combined, out resolvedFullPath, out isDirectory, out sizeBytes))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignore malformed path strings safely.
        }

        return false;
    }

    private static bool CheckExists(string candidate, out string fullPath, out bool isDir, out long size)
    {
        fullPath = string.Empty;
        isDir = false;
        size = 0;

        if (File.Exists(candidate))
        {
            fullPath = Path.GetFullPath(candidate);
            isDir = false;
            size = new FileInfo(fullPath).Length;
            return true;
        }

        if (Directory.Exists(candidate))
        {
            fullPath = Path.GetFullPath(candidate);
            isDir = true;
            size = 0;
            return true;
        }

        return false;
    }

    private static bool IsLocalWorkspaceModule(string modName, string? fileDir, string? workspaceRoot)
    {
        static bool DirContainsModule(string? dir, string mod)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
            return File.Exists(Path.Combine(dir, mod + ".py")) ||
                   File.Exists(Path.Combine(dir, mod, "__init__.py")) ||
                   Directory.Exists(Path.Combine(dir, mod));
        }

        if (DirContainsModule(fileDir, modName)) return true;
        if (DirContainsModule(workspaceRoot, modName)) return true;
        if (!string.IsNullOrWhiteSpace(workspaceRoot) && DirContainsModule(Path.Combine(workspaceRoot, "src"), modName)) return true;
        return false;
    }

    private static string NormalizePkgKey(string name) =>
        (name ?? string.Empty).Trim().Replace('_', '-').ToLowerInvariant();

    private static string ResolveExt(string? filePath, string? extOverride)
    {
        if (!string.IsNullOrWhiteSpace(extOverride))
        {
            return extOverride.StartsWith('.') ? extOverride.ToLowerInvariant() : "." + extOverride.ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(filePath) && !filePath.StartsWith("untitled:", StringComparison.OrdinalIgnoreCase))
        {
            string ext = Path.GetExtension(filePath);
            if (!string.IsNullOrWhiteSpace(ext)) return ext.ToLowerInvariant();
        }

        return ".txt";
    }

    private static int CountSub(string s, string sub)
    {
        int c = 0, i = 0;
        while ((i = s.IndexOf(sub, i, StringComparison.Ordinal)) >= 0) { c++; i += sub.Length; }
        return c;
    }
}
