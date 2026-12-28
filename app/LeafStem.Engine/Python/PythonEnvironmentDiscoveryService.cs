// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LeafStem.Core.Models;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Terminal;
using Microsoft.Win32;

namespace LeafStem.Engine.Python;

/// <summary>
/// Optional isolated roots for deterministic unit testing of Python/Conda/PyCharm discovery
/// without touching host machine registry or profile folders.
/// </summary>
public sealed record PythonDiscoveryScanOptions(
    string? WorkspaceRoot = null,
    string? UserProfileOverride = null,
    string? LocalAppDataOverride = null,
    string? AppDataOverride = null,
    bool ScanWindowsRegistry = true,
    bool AllowProcessVersionProbe = true,
    bool DeepRefreshWithCondaJson = false,
    IReadOnlyList<string>? CustomInterpreterPaths = null);

/// <summary>
/// PyCharm-grade multi-source local Python &amp; Anaconda/Conda environment discovery engine.
/// Prioritizes fast file/registry scans, strictly excludes WindowsApps shims, and supports
/// read-only PyCharm jdk.table.xml synchronization.
/// </summary>
public sealed partial class PythonEnvironmentDiscoveryService
{
    private static readonly string[] ProjectVenvFolderNames = [".venv", "venv", "env", ".env"];

    [GeneratedRegex(@"python-(\d+\.\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex CondaMetaPythonVersionRegex();

    [GeneratedRegex(@"Python(\d)(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex PythonDirVersionRegex();

    [GeneratedRegex(@"Python\s+(\d+\.\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex PythonCliVersionRegex();

    private readonly Dictionary<string, string> _versionCache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<PythonDiscoveryReport> DiscoverAsync(
        PythonDiscoveryScanOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new PythonDiscoveryScanOptions();
        string userProfile = options.UserProfileOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string localAppData = options.LocalAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string appData = options.AppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        var byExe = new Dictionary<string, PythonEnvironmentInfo>(StringComparer.OrdinalIgnoreCase);
        var condaRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? primaryCondaExe = null;

        void RegisterCandidate(PythonEnvironmentInfo info)
        {
            if (string.IsNullOrWhiteSpace(info.PythonExecutablePath)) return;
            string fullExe;
            try { fullExe = Path.GetFullPath(info.PythonExecutablePath); }
            catch { return; }

            if (LocalProcessRunnerService.IsWindowsAppsShimPath(fullExe)) return;
            if (!File.Exists(fullExe)) return;

            var normalized = info with
            {
                PythonExecutablePath = fullExe,
                RootDirectory = string.IsNullOrWhiteSpace(info.RootDirectory)
                    ? (Path.GetDirectoryName(fullExe) ?? string.Empty)
                    : Path.GetFullPath(info.RootDirectory)
            };

            if (byExe.TryGetValue(fullExe, out var existing))
            {
                // Keep the higher-priority kind (e.g., CondaEnv beats PyCharmSynced/SystemPython)
                // while preserving any richer version/conda metadata.
                var winner = normalized.PriorityRank < existing.PriorityRank ? normalized : existing;
                var loser = ReferenceEquals(winner, normalized) ? existing : normalized;
                byExe[fullExe] = winner with
                {
                    Version = !string.IsNullOrWhiteSpace(winner.Version) ? winner.Version : loser.Version,
                    CondaExecutablePath = winner.CondaExecutablePath ?? loser.CondaExecutablePath,
                    BaseInterpreterPath = winner.BaseInterpreterPath ?? loser.BaseInterpreterPath,
                    IsProjectLocal = winner.IsProjectLocal || loser.IsProjectLocal
                };
            }
            else
            {
                byExe[fullExe] = normalized;
            }
        }

        // ── A. Project Local Virtual Environments (Highest Priority) ──
        if (!string.IsNullOrWhiteSpace(options.WorkspaceRoot) && Directory.Exists(options.WorkspaceRoot))
        {
            ScanProjectVirtualEnvs(options.WorkspaceRoot, RegisterCandidate);
        }

        // ── B. Anaconda / Miniconda / Miniforge / Mambaforge & .conda/envs/* ──
        DiscoverCondaRootsAndEnvs(
            userProfile,
            localAppData,
            options.ScanWindowsRegistry,
            condaRoots,
            ref primaryCondaExe,
            RegisterCandidate);

        if (options.DeepRefreshWithCondaJson && !string.IsNullOrWhiteSpace(primaryCondaExe) && File.Exists(primaryCondaExe))
        {
            await DeepScanCondaJsonAsync(primaryCondaExe, options.WorkspaceRoot, condaRoots, RegisterCandidate, cancellationToken).ConfigureAwait(false);
        }

        // ── C. PyCharm Configuration Sync (jdk.table.xml) & IDE Detection ──
        ScanPyCharmJdkTables(appData, userProfile, primaryCondaExe, RegisterCandidate);
        var detectedIdes = DetectPyCharmTools(userProfile, localAppData, options.ScanWindowsRegistry);

        // ── D. System Python (PEP 514), pyenv-win, Poetry ──
        DiscoverSystemAndToolPythons(userProfile, localAppData, options.ScanWindowsRegistry, RegisterCandidate);

        // ── E. User Custom Interpreters ──
        if (options.CustomInterpreterPaths is not null)
        {
            foreach (string customPath in options.CustomInterpreterPaths)
            {
                if (string.IsNullOrWhiteSpace(customPath) || !File.Exists(customPath)) continue;
                var info = BuildEnvironmentFromExecutable(customPath, PythonEnvKind.Custom, primaryCondaExe, "使用者自訂解譯器");
                if (info is not null) RegisterCandidate(info);
            }
        }

        // ── Version Backfill (Only for candidates missing version from fast file/registry scan) ──
        var finalized = new List<PythonEnvironmentInfo>(byExe.Count);
        foreach (var item in byExe.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string ver = item.Version;
            if (string.IsNullOrWhiteSpace(ver) && options.AllowProcessVersionProbe)
            {
                ver = await ProbeVersionViaCliCachedAsync(item.PythonExecutablePath, options.WorkspaceRoot, cancellationToken).ConfigureAwait(false);
            }

            string display = BuildDisplayName(item.Kind, item.EnvName, ver);
            finalized.Add(item with { Version = ver, DisplayName = display });
        }

        var ordered = finalized
            .OrderBy(e => e.PriorityRank)
            .ThenByDescending(e => ParseSortableVersion(e.Version))
            .ThenBy(e => e.EnvName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new PythonDiscoveryReport(ordered, detectedIdes, primaryCondaExe);
    }

    // ────────────────────────── A. Project Venv ──────────────────────────

    private static void ScanProjectVirtualEnvs(string workspaceRoot, Action<PythonEnvironmentInfo> register)
    {
        var candidateDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in ProjectVenvFolderNames)
        {
            string direct = Path.Combine(workspaceRoot, name);
            if (Directory.Exists(direct)) candidateDirs.Add(direct);
        }

        // Also scan 1-level subdirectories for venvs (e.g. backend/.venv)
        try
        {
            foreach (string sub in Directory.EnumerateDirectories(workspaceRoot))
            {
                string subName = Path.GetFileName(sub);
                if (subName is "bin" or "obj" or ".git" or "node_modules") continue;
                if (File.Exists(Path.Combine(sub, "pyvenv.cfg")))
                {
                    candidateDirs.Add(sub);
                }

                foreach (string name in ProjectVenvFolderNames)
                {
                    string nested = Path.Combine(sub, name);
                    if (Directory.Exists(nested)) candidateDirs.Add(nested);
                }
            }
        }
        catch { }

        foreach (string venvDir in candidateDirs)
        {
            string? pyExe = FindPythonExeInEnvDir(venvDir);
            if (pyExe is null) continue;

            var cfg = ParsePyVenvCfg(Path.Combine(venvDir, "pyvenv.cfg"));
            string envName = !string.IsNullOrWhiteSpace(cfg.Prompt)
                ? cfg.Prompt
                : Path.GetFileName(venvDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            register(new PythonEnvironmentInfo(
                Id: BuildStableId("venv", pyExe),
                DisplayName: BuildDisplayName(PythonEnvKind.ProjectVenv, envName, cfg.Version),
                EnvName: envName,
                Kind: PythonEnvKind.ProjectVenv,
                PythonExecutablePath: pyExe,
                RootDirectory: venvDir,
                Version: cfg.Version,
                BaseInterpreterPath: cfg.Home,
                IsValid: true,
                IsProjectLocal: true,
                SourceHint: "專案本機虛擬環境"));
        }
    }

    // ────────────────────────── B. Conda / Anaconda ──────────────────────────

    private static void DiscoverCondaRootsAndEnvs(
        string userProfile,
        string localAppData,
        bool scanRegistry,
        HashSet<string> condaRoots,
        ref string? primaryCondaExe,
        Action<PythonEnvironmentInfo> register)
    {
        var envDirsToScan = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var explicitEnvPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddCondaRoot(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            string clean = dir.Trim().Trim('"').TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (Remote(clean) || !Directory.Exists(clean)) return;          // S6.79
            if (Directory.Exists(Path.Combine(clean, "conda-meta")) ||
                File.Exists(Path.Combine(clean, "Scripts", "conda.exe")) ||
                File.Exists(Path.Combine(clean, "condabin", "conda.bat")) ||
                File.Exists(Path.Combine(clean, "_conda.exe")))
            {
                condaRoots.Add(clean);
            }
        }

        // Standard Anaconda / Miniconda / Miniforge / Mambaforge install locations
        string[] standardRoots =
        [
            Path.Combine(userProfile, "anaconda3"),
            Path.Combine(userProfile, "miniconda3"),
            Path.Combine(userProfile, "miniforge3"),
            Path.Combine(userProfile, "mambaforge"),
            Path.Combine(localAppData, "anaconda3"),
            Path.Combine(localAppData, "miniconda3"),
            Path.Combine(localAppData, "Continuum", "anaconda3"),
            @"C:\ProgramData\anaconda3",
            @"C:\ProgramData\miniconda3",
            @"C:\anaconda3",
            @"C:\miniconda3"
        ];
        foreach (string r in standardRoots) TryAddCondaRoot(r);

        // Merged PATH conda.exe / _conda.exe
        foreach (string cmd in new[] { "conda", "_conda" })
        {
            string? found = ProbeExecutableOnMergedPath(cmd);
            if (!string.IsNullOrWhiteSpace(found))
            {
                primaryCondaExe ??= found;
                string? dir = Path.GetDirectoryName(found);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    string folderName = Path.GetFileName(dir);
                    if (folderName.Equals("Scripts", StringComparison.OrdinalIgnoreCase) ||
                        folderName.Equals("condabin", StringComparison.OrdinalIgnoreCase) ||
                        folderName.Equals("Library", StringComparison.OrdinalIgnoreCase))
                    {
                        TryAddCondaRoot(Path.GetDirectoryName(dir));
                    }
                    else
                    {
                        TryAddCondaRoot(dir);
                    }
                }
            }
        }

        // Windows Registry: ContinuumAnalytics & Uninstall (Anaconda/Miniconda)
        if (scanRegistry && OperatingSystem.IsWindows())
        {
            ScanCondaRegistry(TryAddCondaRoot);
        }

        // Find primary conda executable from discovered roots
        foreach (string root in condaRoots)
        {
            if (primaryCondaExe is null)
            {
                string[] candidates =
                [
                    Path.Combine(root, "Scripts", "conda.exe"),
                    Path.Combine(root, "condabin", "conda.bat"),
                    Path.Combine(root, "_conda.exe")
                ];
                primaryCondaExe = candidates.FirstOrDefault(File.Exists);
            }

            string rootEnvs = Path.Combine(root, "envs");
            if (Directory.Exists(rootEnvs)) envDirsToScan.Add(rootEnvs);
        }

        // Mandatory user independent Conda envs directories (%USERPROFILE%\.conda\envs\* & %LOCALAPPDATA%\conda\conda\envs\*)
        string dotCondaEnvs = Path.Combine(userProfile, ".conda", "envs");
        if (Directory.Exists(dotCondaEnvs)) envDirsToScan.Add(dotCondaEnvs);

        string localCondaEnvs = Path.Combine(localAppData, "conda", "conda", "envs");
        if (Directory.Exists(localCondaEnvs)) envDirsToScan.Add(localCondaEnvs);

        // Parse %USERPROFILE%\.conda\environments.txt
        string envTxtPath = Path.Combine(userProfile, ".conda", "environments.txt");
        if (File.Exists(envTxtPath))
        {
            try
            {
                foreach (string line in File.ReadAllLines(envTxtPath, Encoding.UTF8))
                {
                    string trimmed = line.Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith('#') || Remote(trimmed)) continue;
                    if (Directory.Exists(trimmed)) explicitEnvPaths.Add(trimmed);
                }
            }
            catch { }
        }

        // Parse %USERPROFILE%\.condarc (envs_dirs:)
        string condarcPath = Path.Combine(userProfile, ".condarc");
        if (File.Exists(condarcPath))
        {
            foreach (string dir in ParseCondarcEnvsDirs(condarcPath, userProfile))
            {
                if (!Remote(dir) && Directory.Exists(dir)) envDirsToScan.Add(dir);
            }
        }

        // Register CondaBase roots
        foreach (string root in condaRoots)
        {
            string? pyExe = FindPythonExeInEnvDir(root);
            if (pyExe is null) continue;
            string ver = ReadVersionFromCondaMeta(root);
            register(new PythonEnvironmentInfo(
                Id: BuildStableId("conda-base", pyExe),
                DisplayName: BuildDisplayName(PythonEnvKind.CondaBase, "base", ver),
                EnvName: "base",
                Kind: PythonEnvKind.CondaBase,
                PythonExecutablePath: pyExe,
                RootDirectory: root,
                Version: ver,
                CondaExecutablePath: primaryCondaExe,
                IsValid: true,
                IsProjectLocal: false,
                SourceHint: "Anaconda / Conda Base"));
        }

        // Collect all named environments from envDirsToScan
        foreach (string envParent in envDirsToScan)
        {
            try
            {
                foreach (string sub in Directory.EnumerateDirectories(envParent))
                {
                    explicitEnvPaths.Add(sub);
                }
            }
            catch { }
        }

        // Register all discovered Conda environments
        foreach (string envDir in explicitEnvPaths)
        {
            if (condaRoots.Contains(envDir)) continue;
            if (!Directory.Exists(Path.Combine(envDir, "conda-meta"))) continue;

            string? pyExe = FindPythonExeInEnvDir(envDir);
            if (pyExe is null) continue;

            string envName = Path.GetFileName(envDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string ver = ReadVersionFromCondaMeta(envDir);
            register(new PythonEnvironmentInfo(
                Id: BuildStableId("conda-env", pyExe),
                DisplayName: BuildDisplayName(PythonEnvKind.CondaEnv, envName, ver),
                EnvName: envName,
                Kind: PythonEnvKind.CondaEnv,
                PythonExecutablePath: pyExe,
                RootDirectory: envDir,
                Version: ver,
                CondaExecutablePath: primaryCondaExe,
                IsValid: true,
                IsProjectLocal: false,
                SourceHint: "Conda 虛擬環境"));
        }
    }

    internal static async Task DeepScanCondaJsonAsync(
        string condaExe, string? workspaceRoot,
        HashSet<string> condaRoots,
        Action<PythonEnvironmentInfo> register,
        CancellationToken cancellationToken)
    {
        try
        {
            condaExe = StemProcess.Resolve(condaExe, null, workspaceRoot, null);          // the batch file too, not only cmd.exe
            bool batch = Path.GetExtension(condaExe).ToLowerInvariant() is ".bat" or ".cmd";
            var psi = new ProcessStartInfo
            {
                FileName = batch ? "cmd.exe" : condaExe,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            if (batch)
            {
                psi.Arguments = $"/d /s /c \"\"{condaExe}\" info --envs --json\"";
            }
            else
            {
                psi.ArgumentList.Add("info");
                psi.ArgumentList.Add("--envs");
                psi.ArgumentList.Add("--json");
            }

            using var held = StemProcess.Start(psi, workspaceRoot);
            var proc = held.Process;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            string json = await held.ReadToEnd(held.StandardOutput!, cts.Token).ConfigureAwait(false);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(json)) return;
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("envs", out var envsEl) || envsEl.ValueKind != JsonValueKind.Array)
                return;

            foreach (var item in envsEl.EnumerateArray())
            {
                string? dir = item.GetString();
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                string? pyExe = FindPythonExeInEnvDir(dir);
                if (pyExe is null) continue;

                bool isBase = condaRoots.Contains(dir);
                string envName = isBase ? "base" : Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                string ver = ReadVersionFromCondaMeta(dir);
                register(new PythonEnvironmentInfo(
                    Id: BuildStableId(isBase ? "conda-base" : "conda-env", pyExe),
                    DisplayName: BuildDisplayName(isBase ? PythonEnvKind.CondaBase : PythonEnvKind.CondaEnv, envName, ver),
                    EnvName: envName,
                    Kind: isBase ? PythonEnvKind.CondaBase : PythonEnvKind.CondaEnv,
                    PythonExecutablePath: pyExe,
                    RootDirectory: dir,
                    Version: ver,
                    CondaExecutablePath: condaExe,
                    IsValid: true,
                    IsProjectLocal: false,
                    SourceHint: "Conda JSON 深度掃描"));
            }
        }
        catch
        {
            // Timeout or conda error must never fail discovery
        }
    }

    // ────────────────────────── C. PyCharm Sync & Detection ──────────────────────────

    public static IReadOnlyList<PythonEnvironmentInfo> ParsePyCharmJdkTableXml(
        string xmlPath,
        string userProfile,
        string? condaExe = null)
    {
        var list = new List<PythonEnvironmentInfo>();
        if (!File.Exists(xmlPath)) return list;

        try
        {
            using var fs = new FileStream(xmlPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var doc = XDocument.Load(fs);

            foreach (var jdk in doc.Descendants("jdk"))
            {
                string? typeVal = jdk.Element("type")?.Attribute("value")?.Value;
                if (!string.Equals(typeVal, "Python SDK", StringComparison.OrdinalIgnoreCase)) continue;

                string sdkName = jdk.Element("name")?.Attribute("value")?.Value ?? "PyCharm Python";
                string? homePath = jdk.Element("homePath")?.Attribute("value")?.Value;
                if (string.IsNullOrWhiteSpace(homePath)) continue;

                string resolved = homePath
                    .Replace("$USER_HOME$", userProfile.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)
                    .Replace('/', Path.DirectorySeparatorChar);

                if (LocalProcessRunnerService.IsWindowsAppsShimPath(resolved) || !File.Exists(resolved)) continue;

                var env = Remote(resolved) ? null : BuildEnvironmentFromExecutable(resolved, PythonEnvKind.PyCharmSynced, condaExe, $"PyCharm 同步 ({sdkName})");          // S6.79
                if (env is not null)
                {
                    list.Add(env);
                }
            }
        }
        catch
        {
            // Ignore unreadable XML gracefully
        }

        return list;
    }

    private static void ScanPyCharmJdkTables(
        string appData,
        string userProfile,
        string? condaExe,
        Action<PythonEnvironmentInfo> register)
    {
        string jetBrainsDir = Path.Combine(appData, "JetBrains");
        if (!Directory.Exists(jetBrainsDir)) return;

        try
        {
            foreach (string dir in Directory.EnumerateDirectories(jetBrainsDir, "PyCharm*"))
            {
                string jdkTable = Path.Combine(dir, "options", "jdk.table.xml");
                foreach (var env in ParsePyCharmJdkTableXml(jdkTable, userProfile, condaExe))
                {
                    register(env);
                }
            }
        }
        catch { }
    }

    private static IReadOnlyList<DetectedIdeToolInfo> DetectPyCharmTools(
        string userProfile,
        string localAppData,
        bool scanRegistry)
    {
        var results = new List<DetectedIdeToolInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddExe(string exePath, string version, string hint, bool installerOnly = false)
        {
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return;
            string full = Path.GetFullPath(exePath);
            if (!seen.Add(full)) return;
            string name = installerOnly ? "PyCharm 安裝程式（未安裝）" : "JetBrains PyCharm";
            results.Add(new DetectedIdeToolInfo(name, version, full, installerOnly, hint));
        }

        // Standard Program Files & LocalAppData\Programs
        string[] roots =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "JetBrains"),
            Path.Combine(localAppData, "Programs")
        ];
        foreach (string r in roots)
        {
            if (!Directory.Exists(r)) continue;
            try
            {
                foreach (string d in Directory.EnumerateDirectories(r, "PyCharm*"))
                {
                    string exe = Path.Combine(d, "bin", "pycharm64.exe");
                    TryAddExe(exe, Path.GetFileName(d), "本機已安裝 PyCharm");
                }
            }
            catch { }
        }

        // JetBrains Toolbox
        string toolboxApps = Path.Combine(localAppData, "JetBrains", "Toolbox", "apps");
        if (Directory.Exists(toolboxApps))
        {
            try
            {
                foreach (string exe in Directory.EnumerateFiles(toolboxApps, "pycharm64.exe", SearchOption.AllDirectories))
                {
                    TryAddExe(exe, "Toolbox", "JetBrains Toolbox");
                }
            }
            catch { }
        }

        // Uninstall Registry
        if (scanRegistry && OperatingSystem.IsWindows())
        {
            ScanUninstallRegistry("PyCharm", (displayName, installLoc, version) =>
            {
                if (string.IsNullOrWhiteSpace(installLoc)) return;
                string exe = Path.Combine(installLoc, "bin", "pycharm64.exe");
                TryAddExe(exe, string.IsNullOrWhiteSpace(version) ? displayName : version, "Windows 登錄檔");
            });
        }

        // Check Downloads for unexecuted pycharm-*.exe installers (informational only — NEVER executed)
        string downloads = Path.Combine(userProfile, "Downloads");
        if (Directory.Exists(downloads))
        {
            try
            {
                foreach (string installer in Directory.EnumerateFiles(downloads, "pycharm-*.exe", SearchOption.TopDirectoryOnly))
                {
                    TryAddExe(installer, Path.GetFileNameWithoutExtension(installer), "下載資料夾安裝程式", installerOnly: true);
                }
            }
            catch { }
        }

        return results;
    }

    // ────────────────────────── D. System Python / pyenv-win / Poetry ──────────────────────────

    private static void DiscoverSystemAndToolPythons(
        string userProfile,
        string localAppData,
        bool scanRegistry,
        Action<PythonEnvironmentInfo> register)
    {
        // System Python (PEP 514 + standard directories)
        if (scanRegistry && OperatingSystem.IsWindows())
        {
            foreach (string pyDir in LocalProcessRunnerService.AutoDiscoverPythonDirectories())
            {
                string? pyExe = FindPythonExeInEnvDir(pyDir);
                if (pyExe is null) continue;
                var info = BuildEnvironmentFromExecutable(pyExe, PythonEnvKind.SystemPython, null, "系統 Python (PEP 514)");
                if (info is not null) register(info);
            }
        }
        else
        {
            // Non-registry scan (for isolated tests / non-Windows)
            string progPy = Path.Combine(localAppData, "Programs", "Python");
            if (Directory.Exists(progPy))
            {
                try
                {
                    foreach (string dir in Directory.EnumerateDirectories(progPy, "Python3*"))
                    {
                        string? pyExe = FindPythonExeInEnvDir(dir);
                        if (pyExe is null) continue;
                        var info = BuildEnvironmentFromExecutable(pyExe, PythonEnvKind.SystemPython, null, "系統 Python");
                        if (info is not null) register(info);
                    }
                }
                catch { }
            }
        }

        // pyenv-win
        string pyenvVersions = Path.Combine(userProfile, ".pyenv", "pyenv-win", "versions");
        if (Directory.Exists(pyenvVersions))
        {
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(pyenvVersions))
                {
                    string? pyExe = FindPythonExeInEnvDir(dir);
                    if (pyExe is null) continue;
                    string ver = Path.GetFileName(dir);
                    register(new PythonEnvironmentInfo(
                        Id: BuildStableId("pyenv", pyExe),
                        DisplayName: BuildDisplayName(PythonEnvKind.PyenvWin, ver, ver),
                        EnvName: ver,
                        Kind: PythonEnvKind.PyenvWin,
                        PythonExecutablePath: pyExe,
                        RootDirectory: dir,
                        Version: ver,
                        IsValid: true,
                        SourceHint: "pyenv-win"));
                }
            }
            catch { }
        }

        // Poetry virtualenvs
        string poetryVenvs = Path.Combine(localAppData, "pypoetry", "Cache", "virtualenvs");
        if (Directory.Exists(poetryVenvs))
        {
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(poetryVenvs))
                {
                    string? pyExe = FindPythonExeInEnvDir(dir);
                    if (pyExe is null) continue;
                    var cfg = ParsePyVenvCfg(Path.Combine(dir, "pyvenv.cfg"));
                    string envName = Path.GetFileName(dir);
                    register(new PythonEnvironmentInfo(
                        Id: BuildStableId("poetry", pyExe),
                        DisplayName: BuildDisplayName(PythonEnvKind.PoetryVenv, envName, cfg.Version),
                        EnvName: envName,
                        Kind: PythonEnvKind.PoetryVenv,
                        PythonExecutablePath: pyExe,
                        RootDirectory: dir,
                        Version: cfg.Version,
                        BaseInterpreterPath: cfg.Home,
                        IsValid: true,
                        SourceHint: "Poetry 虛擬環境"));
                }
            }
            catch { }
        }
    }

    // ────────────────────────── Helpers ──────────────────────────

    public static PythonEnvironmentInfo? BuildEnvironmentFromExecutable(
        string pythonExePath,
        PythonEnvKind defaultKind,
        string? condaExe,
        string sourceHint)
    {
        if (string.IsNullOrWhiteSpace(pythonExePath) || !File.Exists(pythonExePath)) return null;
        string fullExe = Path.GetFullPath(pythonExePath);
        if (LocalProcessRunnerService.IsWindowsAppsShimPath(fullExe)) return null;

        string exeDir = Path.GetDirectoryName(fullExe) ?? string.Empty;
        string exeFolder = Path.GetFileName(exeDir);
        string rootDir = exeFolder.Equals("Scripts", StringComparison.OrdinalIgnoreCase) ||
                         exeFolder.Equals("bin", StringComparison.OrdinalIgnoreCase)
            ? (Path.GetDirectoryName(exeDir) ?? exeDir)
            : exeDir;

        PythonEnvKind kind = defaultKind;
        string envName = Path.GetFileName(rootDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string version = string.Empty;
        string? basePath = null;

        if (Directory.Exists(Path.Combine(rootDir, "conda-meta")))
        {
            bool isBase = envName.Contains("conda", StringComparison.OrdinalIgnoreCase) ||
                          envName.Contains("mamba", StringComparison.OrdinalIgnoreCase) ||
                          File.Exists(Path.Combine(rootDir, "_conda.exe"));
            kind = isBase ? PythonEnvKind.CondaBase : PythonEnvKind.CondaEnv;
            if (isBase) envName = "base";
            version = ReadVersionFromCondaMeta(rootDir);
        }
        else if (File.Exists(Path.Combine(rootDir, "pyvenv.cfg")))
        {
            var cfg = ParsePyVenvCfg(Path.Combine(rootDir, "pyvenv.cfg"));
            version = cfg.Version;
            basePath = cfg.Home;
            if (!string.IsNullOrWhiteSpace(cfg.Prompt)) envName = cfg.Prompt;
            if (kind == PythonEnvKind.SystemPython) kind = PythonEnvKind.ProjectVenv;
        }
        else
        {
            var m = PythonDirVersionRegex().Match(rootDir);
            if (m.Success)
            {
                version = $"{m.Groups[1].Value}.{m.Groups[2].Value}";
            }
        }

        return new PythonEnvironmentInfo(
            Id: BuildStableId(kind.ToString().ToLowerInvariant(), fullExe),
            DisplayName: BuildDisplayName(kind, envName, version),
            EnvName: string.IsNullOrWhiteSpace(envName) ? "python" : envName,
            Kind: kind,
            PythonExecutablePath: fullExe,
            RootDirectory: rootDir,
            Version: version,
            CondaExecutablePath: kind is PythonEnvKind.CondaBase or PythonEnvKind.CondaEnv ? condaExe : null,
            BaseInterpreterPath: basePath,
            IsValid: true,
            IsProjectLocal: false,
            SourceHint: sourceHint);
    }

    public static (string Version, string? Home, string? Prompt) ParsePyVenvCfg(string cfgPath)
    {
        if (!File.Exists(cfgPath)) return (string.Empty, null, null);
        string version = string.Empty;
        string? home = null;
        string? prompt = null;

        try
        {
            foreach (string line in File.ReadAllLines(cfgPath, Encoding.UTF8))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line[..eq].Trim().ToLowerInvariant();
                string val = line[(eq + 1)..].Trim();
                if (key is "version" or "version_info")
                {
                    if (string.IsNullOrWhiteSpace(version))
                    {
                        version = val.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
                    }
                }
                else if (key == "home")
                {
                    home = val;
                }
                else if (key == "prompt")
                {
                    prompt = val.Trim('\'', '"');
                }
            }
        }
        catch { }

        return (version, home, prompt);
    }

    public static string ReadVersionFromCondaMeta(string envRoot)
    {
        string metaDir = Path.Combine(envRoot, "conda-meta");
        if (!Directory.Exists(metaDir)) return string.Empty;

        try
        {
            foreach (string file in Directory.EnumerateFiles(metaDir, "python-*.json", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(file);
                var m = CondaMetaPythonVersionRegex().Match(name);
                if (m.Success)
                {
                    return m.Groups[1].Value;
                }
            }
        }
        catch { }

        return string.Empty;
    }

    private static IReadOnlyList<string> ParseCondarcEnvsDirs(string condarcPath, string userProfile)
    {
        var dirs = new List<string>();
        try
        {
            bool inEnvsDirs = false;
            foreach (string raw in File.ReadAllLines(condarcPath, Encoding.UTF8))
            {
                string trimmed = raw.Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#')) continue;

                if (trimmed.StartsWith("envs_dirs:", StringComparison.OrdinalIgnoreCase))
                {
                    inEnvsDirs = true;
                    continue;
                }

                if (inEnvsDirs)
                {
                    if (trimmed.StartsWith("- ", StringComparison.Ordinal))
                    {
                        string val = trimmed[2..].Trim().Trim('\'', '"');
                        if (val.StartsWith("~/", StringComparison.Ordinal) || val.StartsWith("~\\", StringComparison.Ordinal))
                        {
                            val = Path.Combine(userProfile, val[2..]);
                        }
                        dirs.Add(val);
                    }
                    else if (!raw.StartsWith(' ') && !raw.StartsWith('\t'))
                    {
                        inEnvsDirs = false;
                    }
                }
            }
        }
        catch { }

        return dirs;
    }

    private static string? FindPythonExeInEnvDir(string dir)
    {
        if (Remote(dir)) return null;          // S6.79
        string[] candidates = OperatingSystem.IsWindows()
            ? [Path.Combine(dir, "Scripts", "python.exe"), Path.Combine(dir, "python.exe")]
            : [Path.Combine(dir, "bin", "python3"), Path.Combine(dir, "bin", "python"), Path.Combine(dir, "python3")];
        return candidates.FirstOrDefault(File.Exists);
    }

    private async Task<string> ProbeVersionViaCliCachedAsync(string pythonExe, string? workspaceRoot, CancellationToken cancellationToken)
    {
        if (_versionCache.TryGetValue(pythonExe, out string? cached)) return cached;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = pythonExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--version");

            using var held = StemProcess.Start(psi, workspaceRoot);
            var proc = held.Process;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(2));
            string stdout = await held.ReadToEnd(held.StandardOutput!, cts.Token).ConfigureAwait(false);
            string stderr = await held.ReadToEnd(held.StandardError!, cts.Token).ConfigureAwait(false);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);

            string combined = $"{stdout} {stderr}";
            var m = PythonCliVersionRegex().Match(combined);
            string ver = m.Success ? m.Groups[1].Value : string.Empty;
            _versionCache[pythonExe] = ver;
            return ver;
        }
        catch
        {
            _versionCache[pythonExe] = string.Empty;
            return string.Empty;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ScanCondaRegistry(Action<string?> onRoot)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey(@"Software\Python\ContinuumAnalytics");
                if (key is null) continue;
                foreach (string sub in key.GetSubKeyNames())
                {
                    using var install = key.OpenSubKey($@"{sub}\InstallPath");
                    onRoot(install?.GetValue(null) as string);
                }
            }
            catch { }
        }

        ScanUninstallRegistry("Anaconda", (_, installLoc, _) => onRoot(installLoc));
        ScanUninstallRegistry("Miniconda", (_, installLoc, _) => onRoot(installLoc));
        ScanUninstallRegistry("Miniforge", (_, installLoc, _) => onRoot(installLoc));
    }

    [SupportedOSPlatform("windows")]
    private static void ScanUninstallRegistry(string keyword, Action<string, string, string> onMatch)
    {
        string[] paths =
        [
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        ];

        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            foreach (string path in paths)
            {
                try
                {
                    using var key = root.OpenSubKey(path);
                    if (key is null) continue;
                    foreach (string name in key.GetSubKeyNames())
                    {
                        try
                        {
                            using var item = key.OpenSubKey(name);
                            string? display = item?.GetValue("DisplayName") as string;
                            if (string.IsNullOrWhiteSpace(display) ||
                                !display.Contains(keyword, StringComparison.OrdinalIgnoreCase)) continue;

                            string loc = item?.GetValue("InstallLocation") as string ?? string.Empty;
                            string ver = item?.GetValue("DisplayVersion") as string ?? string.Empty;
                            onMatch(display, loc, ver);
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }
    }

    private static string? ProbeExecutableOnMergedPath(string commandName)
    {
        string combined = string.Join(Path.PathSeparator, new[]
        {
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Process),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine)
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

        string[] exts = OperatingSystem.IsWindows() ? [".exe", ".bat", ".cmd", ""] : [""];
        foreach (string dir in combined.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (LocalProcessRunnerService.IsWindowsAppsShimPath(dir) || Remote(dir) || !Directory.Exists(dir)) continue;
            foreach (string ext in exts)
            {
                string candidate = Path.Combine(dir, commandName + ext);
                if (File.Exists(candidate)) return candidate;
            }
        }

        return null;
    }

    private static string BuildDisplayName(PythonEnvKind kind, string envName, string version)
    {
        string verSuffix = string.IsNullOrWhiteSpace(version) ? string.Empty : $" (Python {version})";
        return kind switch
        {
            PythonEnvKind.CondaEnv => $"Conda: {envName}{verSuffix}",
            PythonEnvKind.CondaBase => $"Conda: base{verSuffix}",
            PythonEnvKind.ProjectVenv => $"Venv: {envName}{verSuffix}",
            PythonEnvKind.PoetryVenv => $"Poetry: {envName}{verSuffix}",
            PythonEnvKind.PyenvWin => $"pyenv: {envName}",
            PythonEnvKind.PyCharmSynced => $"PyCharm: {envName}{verSuffix}",
            PythonEnvKind.Custom => $"Custom: {envName}{verSuffix}",
            _ => $"Python {version} ({envName})".Trim()
        };
    }

    private static string BuildStableId(string prefix, string exePath)
    {
        string norm = exePath.ToLowerInvariant();
        int hash = StringComparer.OrdinalIgnoreCase.GetHashCode(norm);
        return $"{prefix}-{(uint)hash:x8}";
    }

    private static Version ParseSortableVersion(string? ver)
    {
        if (string.IsNullOrWhiteSpace(ver)) return new Version(0, 0, 0);
        string clean = new string(ver.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        if (Version.TryParse(clean, out var v)) return v;
        return new Version(0, 0, 0);
    }
}
