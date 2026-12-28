// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using LeafStem.Core.Models;
using LeafStem.Core.Security;

namespace LeafStem.Engine.Terminal;

public sealed record RunConfigurationProfile(
    string Id,
    string Name,
    string ScriptPath,
    string Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> EnvironmentVariables,
    string? InterpreterPath = null,
    string? WorkspaceRoot = null,
    bool IsImportedReadOnly = false,
    string? SourceXmlPath = null)
{
    public string DisplayLabel => IsImportedReadOnly ? $"[.idea] {Name}" : Name;
}

public sealed record RunConfigurationExecutionPlan(
    string CommandLine,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> CustomEnvironmentVariables,
    string? EffectiveInterpreterPath,
    string EnvironmentBanner);

/// <summary>
/// Manages named Run Configurations persisted in (stem)\run-configs.json
/// and provides strictly read-only scanning/parsing of PyCharm .idea/runConfigurations/*.xml
/// (PythonConfigurationType: SCRIPT_NAME, PARAMETERS, WORKING_DIRECTORY, SDK_HOME, envs).
/// </summary>
public sealed class RunConfigurationService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly object _gate = new();
    private readonly string _configFilePath;
    private readonly List<RunConfigurationProfile> _savedConfigs = new();

    public RunConfigurationService(string configFilePath)
    {
        _configFilePath = StemFiles.Given(configFilePath, nameof(configFilePath));

        LoadFromDisk();
    }

    public string ConfigFilePath => _configFilePath;

    public IReadOnlyList<RunConfigurationProfile> GetSavedConfigurations(string? workspaceRoot = null)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(workspaceRoot))
            {
                return _savedConfigs.ToList();
            }

            string normalizedWs = NormalizeDir(workspaceRoot);
            StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return _savedConfigs
                .Where(c => string.IsNullOrWhiteSpace(c.WorkspaceRoot) ||
                            string.Equals(NormalizeDir(c.WorkspaceRoot), normalizedWs, cmp))
                .ToList();
        }
    }

    public RunConfigurationProfile UpsertConfiguration(RunConfigurationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.IsImportedReadOnly)
        {
            throw new InvalidOperationException("由 .idea 唯讀匯入的 PyCharm 執行組態不可直接覆寫；請另存為新的本機執行組態。");
        }

        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            throw new ArgumentException("執行組態名稱不可為空白。", nameof(profile));
        }

        var normalized = profile with
        {
            Id = string.IsNullOrWhiteSpace(profile.Id) ? Guid.NewGuid().ToString("N")[..12] : profile.Id.Trim(),
            Name = profile.Name.Trim(),
            ScriptPath = profile.ScriptPath?.Trim() ?? string.Empty,
            Arguments = profile.Arguments?.Trim() ?? string.Empty,
            WorkingDirectory = profile.WorkingDirectory?.Trim() ?? string.Empty,
            EnvironmentVariables = profile.EnvironmentVariables is not null
                ? new Dictionary<string, string>(profile.EnvironmentVariables, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            IsImportedReadOnly = false,
            SourceXmlPath = null
        };

        lock (_gate)
        {
            int idx = _savedConfigs.FindIndex(c => string.Equals(c.Id, normalized.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                _savedConfigs[idx] = normalized;
            }
            else
            {
                _savedConfigs.Add(normalized);
            }

            SaveToDiskLocked();
        }

        return normalized;
    }

    public bool DeleteConfiguration(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;

        lock (_gate)
        {
            int removed = _savedConfigs.RemoveAll(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                SaveToDiskLocked();
                return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Strictly read-only scan of &lt;workspace&gt;\.idea\runConfigurations\*.xml for PyCharm PythonConfigurationType entries.
    /// Never writes to or modifies any file inside .idea.
    /// </summary>
    public static IReadOnlyList<RunConfigurationProfile> ScanPyCharmIdeaConfigurations(string? workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot))
        {
            return Array.Empty<RunConfigurationProfile>();
        }

        string fullWorkspace = Path.GetFullPath(workspaceRoot);
        string ideaRunDir = Path.Combine(fullWorkspace, ".idea", "runConfigurations");
        if (!Directory.Exists(ideaRunDir))
        {
            return Array.Empty<RunConfigurationProfile>();
        }

        var results = new List<RunConfigurationProfile>();
        foreach (string xmlFile in Directory.EnumerateFiles(ideaRunDir, "*.xml").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                results.AddRange(ParsePyCharmRunConfigXmlFile(xmlFile, fullWorkspace));
            }
            catch
            {
                // Skip malformed or locked XML without failing workspace load.
            }
        }

        return results;
    }

    public static IReadOnlyList<RunConfigurationProfile> ParsePyCharmRunConfigXmlFile(string xmlFilePath, string workspaceRoot)
    {
        using var fs = new FileStream(xmlFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = XmlReader.Create(fs, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        });

        var doc = XDocument.Load(reader);
        return ParsePyCharmRunConfigXDocument(doc, workspaceRoot, xmlFilePath);
    }

    public static IReadOnlyList<RunConfigurationProfile> ParsePyCharmRunConfigXmlContent(
        string xmlContent,
        string workspaceRoot,
        string? sourceXmlPath = null)
    {
        if (string.IsNullOrWhiteSpace(xmlContent))
        {
            return Array.Empty<RunConfigurationProfile>();
        }

        using var sr = new StringReader(xmlContent);
        using var reader = XmlReader.Create(sr, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        });

        var doc = XDocument.Load(reader);
        return ParsePyCharmRunConfigXDocument(doc, workspaceRoot, sourceXmlPath);
    }

    private static IReadOnlyList<RunConfigurationProfile> ParsePyCharmRunConfigXDocument(
        XDocument doc,
        string workspaceRoot,
        string? sourceXmlPath)
    {
        string fullWorkspace = Path.GetFullPath(workspaceRoot);
        string userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var list = new List<RunConfigurationProfile>();

        foreach (var cfgElem in doc.Descendants("configuration"))
        {
            string? typeAttr = cfgElem.Attribute("type")?.Value;
            if (!string.Equals(typeAttr, "PythonConfigurationType", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string name = cfgElem.Attribute("name")?.Value?.Trim() ?? Path.GetFileNameWithoutExtension(sourceXmlPath ?? "PyCharmRun");
            var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var opt in cfgElem.Elements("option"))
            {
                string? optName = opt.Attribute("name")?.Value;
                string? optVal = opt.Attribute("value")?.Value;
                if (!string.IsNullOrWhiteSpace(optName) && optVal is not null)
                {
                    options[optName] = optVal;
                }
            }

            string rawScript = options.GetValueOrDefault("SCRIPT_NAME", string.Empty);
            string rawParams = options.GetValueOrDefault("PARAMETERS", string.Empty);
            string rawWorkDir = options.GetValueOrDefault("WORKING_DIRECTORY", string.Empty);
            string rawSdkHome = options.GetValueOrDefault("SDK_HOME", string.Empty);

            string scriptPath = ExpandJetBrainsPathMacros(rawScript, fullWorkspace, userHome);
            string workDir = string.IsNullOrWhiteSpace(rawWorkDir)
                ? (!string.IsNullOrWhiteSpace(scriptPath) && Path.IsPathRooted(scriptPath)
                    ? (Path.GetDirectoryName(scriptPath) ?? fullWorkspace)
                    : fullWorkspace)
                : ExpandJetBrainsPathMacros(rawWorkDir, fullWorkspace, userHome);
            string? sdkHome = string.IsNullOrWhiteSpace(rawSdkHome)
                ? null
                : ExpandJetBrainsPathMacros(rawSdkHome, fullWorkspace, userHome);

            var envDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var envsElem = cfgElem.Element("envs");
            if (envsElem is not null)
            {
                foreach (var envItem in envsElem.Elements("env"))
                {
                    string? k = envItem.Attribute("name")?.Value;
                    string? v = envItem.Attribute("value")?.Value;
                    if (!string.IsNullOrWhiteSpace(k) && v is not null)
                    {
                        envDict[k] = v;
                    }
                }
            }

            string id = $"idea:{Path.GetFileNameWithoutExtension(sourceXmlPath ?? name)}:{name}";
            list.Add(new RunConfigurationProfile(
                Id: id,
                Name: name,
                ScriptPath: scriptPath,
                Arguments: rawParams.Trim(),
                WorkingDirectory: workDir,
                EnvironmentVariables: envDict,
                InterpreterPath: sdkHome,
                WorkspaceRoot: fullWorkspace,
                IsImportedReadOnly: true,
                SourceXmlPath: sourceXmlPath));
        }

        return list;
    }

    public static string ExpandJetBrainsPathMacros(string rawValue, string workspaceRoot, string? userHome = null)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return string.Empty;
        }

        string home = string.IsNullOrWhiteSpace(userHome)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : userHome;

        string expanded = rawValue.Trim()
            .Replace("$PROJECT_DIR$", workspaceRoot.TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase)
            .Replace("$MODULE_WORKING_DIR$", workspaceRoot.TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase)
            .Replace("$USER_HOME$", home.TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase);

        if (OperatingSystem.IsWindows())
        {
            expanded = expanded.Replace('/', '\\');
        }

        try
        {
            return Path.IsPathRooted(expanded) ? Path.GetFullPath(expanded) : expanded;
        }
        catch
        {
            return expanded;
        }
    }

    public IReadOnlyList<RunConfigurationProfile> GetAllConfigurationsForWorkspace(string? workspaceRoot)
    {
        var all = new List<RunConfigurationProfile>();
        all.AddRange(GetSavedConfigurations(workspaceRoot));
        all.AddRange(ScanPyCharmIdeaConfigurations(workspaceRoot));
        return all;
    }

    public static RunConfigurationExecutionPlan BuildExecutionPlan(
        RunConfigurationProfile config,
        PythonEnvironmentInfo? activePythonEnv,
        string? fallbackWorkspaceRoot = null)
    {
        ArgumentNullException.ThrowIfNull(config);

        string workDir = !string.IsNullOrWhiteSpace(config.WorkingDirectory) && Directory.Exists(config.WorkingDirectory)
            ? Path.GetFullPath(config.WorkingDirectory)
            : (!string.IsNullOrWhiteSpace(fallbackWorkspaceRoot) && Directory.Exists(fallbackWorkspaceRoot)
                ? Path.GetFullPath(fallbackWorkspaceRoot)
                : Environment.CurrentDirectory);

        string? explicitPy = !string.IsNullOrWhiteSpace(config.InterpreterPath) ? config.InterpreterPath.Trim() : null;
        string? effectivePy = explicitPy ?? activePythonEnv?.PythonExecutablePath;
        if (string.IsNullOrWhiteSpace(effectivePy))
        {
            var discovered = LocalProcessRunnerService.AutoDiscoverPythonDirectories();
            if (discovered.Count > 0)
            {
                effectivePy = Path.Combine(discovered[0], OperatingSystem.IsWindows() ? "python.exe" : "python3");
            }
        }

        var (baseCmd, _) = LocalProcessRunnerService.ResolveSmartRunCommand(
            config.ScriptPath,
            Path.GetExtension(config.ScriptPath),
            effectivePy);

        string fullCmd = string.IsNullOrWhiteSpace(config.Arguments)
            ? baseCmd
            : $"{baseCmd} {config.Arguments}";

        string banner = !string.IsNullOrWhiteSpace(explicitPy)
            ? $"▶ 執行環境：組態指定解譯器 ({explicitPy}) · 組態「{config.Name}」"
            : $"{PythonEnvironmentInfo.FormatRunEnvironmentBanner(activePythonEnv, effectivePy)} · 組態「{config.Name}」";

        return new RunConfigurationExecutionPlan(
            CommandLine: fullCmd,
            WorkingDirectory: workDir,
            CustomEnvironmentVariables: config.EnvironmentVariables ?? new Dictionary<string, string>(),
            EffectiveInterpreterPath: effectivePy,
            EnvironmentBanner: banner);
    }

    public static IReadOnlyDictionary<string, string> ParseKeyValueEnvironmentLines(string? multilineText)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(multilineText))
        {
            return dict;
        }

        foreach (string rawLine in multilineText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            int eq = trimmed.IndexOf('=');
            if (eq <= 0) continue;
            string key = trimmed[..eq].Trim();
            string val = trimmed[(eq + 1)..].Trim();
            if (key.Length > 0)
            {
                dict[key] = val;
            }
        }

        return dict;
    }

    public static string FormatKeyValueEnvironmentLines(IReadOnlyDictionary<string, string>? envVars)
    {
        if (envVars is null || envVars.Count == 0) return string.Empty;
        return string.Join(Environment.NewLine, envVars.Select(kv => $"{kv.Key}={kv.Value}"));
    }

    private void LoadFromDisk()
    {
        lock (_gate)
        {
            _savedConfigs.Clear();
            if (!File.Exists(_configFilePath))
            {
                return;
            }

            try
            {
                string json = File.ReadAllText(_configFilePath, Encoding.UTF8);
                var items = JsonSerializer.Deserialize<List<SavedDto>>(json, JsonOptions);
                if (items is null) return;

                foreach (var d in items)
                {
                    if (string.IsNullOrWhiteSpace(d.Name)) continue;
                    _savedConfigs.Add(new RunConfigurationProfile(
                        Id: string.IsNullOrWhiteSpace(d.Id) ? Guid.NewGuid().ToString("N")[..12] : d.Id,
                        Name: d.Name,
                        ScriptPath: d.ScriptPath ?? string.Empty,
                        Arguments: d.Arguments ?? string.Empty,
                        WorkingDirectory: d.WorkingDirectory ?? string.Empty,
                        EnvironmentVariables: d.EnvironmentVariables ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                        InterpreterPath: d.InterpreterPath,
                        WorkspaceRoot: d.WorkspaceRoot,
                        IsImportedReadOnly: false,
                        SourceXmlPath: null));
                }
            }
            catch
            {
                // Ignore corrupted config file and start clean.
            }
        }
    }

    private void SaveToDiskLocked()
    {
        var dtos = _savedConfigs
            .Where(c => !c.IsImportedReadOnly)
            .Select(c => new SavedDto
            {
                Id = c.Id,
                Name = c.Name,
                ScriptPath = c.ScriptPath,
                Arguments = c.Arguments,
                WorkingDirectory = c.WorkingDirectory,
                EnvironmentVariables = new Dictionary<string, string>(c.EnvironmentVariables, StringComparer.OrdinalIgnoreCase),
                InterpreterPath = c.InterpreterPath,
                WorkspaceRoot = c.WorkspaceRoot
            })
            .ToList();

        string json = JsonSerializer.Serialize(dtos, JsonOptions);
        StemFiles.Write(Path.GetDirectoryName(_configFilePath)!, _configFilePath, json);
    }

    private static string NormalizeDir(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private sealed class SavedDto
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? ScriptPath { get; set; }
        public string? Arguments { get; set; }
        public string? WorkingDirectory { get; set; }
        public Dictionary<string, string>? EnvironmentVariables { get; set; }
        public string? InterpreterPath { get; set; }
        public string? WorkspaceRoot { get; set; }
    }
}
