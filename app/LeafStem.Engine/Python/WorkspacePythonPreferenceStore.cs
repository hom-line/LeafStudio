// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text;
using System.Text.Json;
using LeafStem.Core.Models;
using LeafStem.Core.Security;

namespace LeafStem.Engine.Python;

public sealed class PythonPreferenceStorageData
{
    public string? GlobalDefaultInterpreterPath { get; set; }
    public Dictionary<string, string> WorkspaceInterpreterPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> CustomInterpreterPaths { get; set; } = new();
}

/// <summary>
/// Persists per-workspace selected Python interpreter &amp; custom interpreter paths exclusively in
/// (stem)\python-interpreters.json (never writes files into user project folders).
/// </summary>
public sealed class WorkspacePythonPreferenceStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _storageFilePath;
    private PythonPreferenceStorageData _data = new();

    public WorkspacePythonPreferenceStore(string storageFilePath)
    {
        _storageFilePath = StemFiles.Given(storageFilePath, nameof(storageFilePath));
        Load();
    }

    public IReadOnlyList<string> CustomInterpreterPaths => _data.CustomInterpreterPaths;

    public string? GetSavedInterpreterPath(string? workspaceRoot)
    {
        if (!string.IsNullOrWhiteSpace(workspaceRoot))
        {
            string key = NormalizeWorkspaceKey(workspaceRoot);
            if (_data.WorkspaceInterpreterPaths.TryGetValue(key, out string? saved) && !string.IsNullOrWhiteSpace(saved))
            {
                return saved;
            }
        }

        return _data.GlobalDefaultInterpreterPath;
    }

    public void SaveSelectedInterpreter(string? workspaceRoot, string pythonExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(pythonExecutablePath)) return;
        string fullExe = Path.GetFullPath(pythonExecutablePath);

        if (!string.IsNullOrWhiteSpace(workspaceRoot))
        {
            _data.WorkspaceInterpreterPaths[NormalizeWorkspaceKey(workspaceRoot)] = fullExe;
        }

        _data.GlobalDefaultInterpreterPath = fullExe;
        Save();
    }

    public void AddCustomInterpreterPath(string pythonExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(pythonExecutablePath)) return;
        string fullExe = Path.GetFullPath(pythonExecutablePath);
        if (!_data.CustomInterpreterPaths.Any(p => string.Equals(p, fullExe, StringComparison.OrdinalIgnoreCase)))
        {
            _data.CustomInterpreterPaths.Add(fullExe);
            Save();
        }
    }

    /// <summary>
    /// Selects the active interpreter using PyCharm's smart priority:
    /// 1) Saved workspace/global preference (if valid &amp; present)
    /// 2) Project-local .venv / venv
    /// 3) Named Conda environment (e.g. test)
    /// 4) Conda base
    /// 5) Newest System / Pyenv / Poetry Python
    /// </summary>
    public PythonEnvironmentInfo? SelectBestEnvironment(
        string? workspaceRoot,
        IReadOnlyList<PythonEnvironmentInfo> discovered)
    {
        if (discovered is null || discovered.Count == 0) return null;

        string? savedPath = GetSavedInterpreterPath(workspaceRoot);
        if (!string.IsNullOrWhiteSpace(savedPath))
        {
            var matched = discovered.FirstOrDefault(e =>
                string.Equals(e.PythonExecutablePath, savedPath, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
            {
                return matched;
            }
        }

        return discovered
            .OrderBy(e => e.PriorityRank)
            .ThenByDescending(e => ParseSortableVersion(e.Version))
            .ThenBy(e => e.EnvName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private void Load()
    {
        if (!File.Exists(_storageFilePath))
        {
            _data = new PythonPreferenceStorageData();
            return;
        }

        try
        {
            string json = File.ReadAllText(_storageFilePath, Encoding.UTF8);
            var parsed = JsonSerializer.Deserialize<PythonPreferenceStorageData>(json, JsonOpts);
            _data = parsed ?? new PythonPreferenceStorageData();
            _data.WorkspaceInterpreterPaths = new Dictionary<string, string>(
                _data.WorkspaceInterpreterPaths ?? new Dictionary<string, string>(),
                StringComparer.OrdinalIgnoreCase);
            _data.CustomInterpreterPaths ??= new List<string>();
        }
        catch
        {
            _data = new PythonPreferenceStorageData();
        }
    }

    private void Save()
    {
        try
        {
            string json = JsonSerializer.Serialize(_data, JsonOpts);
            StemFiles.Write(Path.GetDirectoryName(_storageFilePath)!, _storageFilePath, json);
        }
        catch
        {
            // Ignore persistence errors safely
        }
    }

    private static string NormalizeWorkspaceKey(string workspaceRoot) =>
        Path.GetFullPath(workspaceRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static Version ParseSortableVersion(string? ver)
    {
        if (string.IsNullOrWhiteSpace(ver)) return new Version(0, 0, 0);
        string clean = new string(ver.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        return Version.TryParse(clean, out var v) ? v : new Version(0, 0, 0);
    }
}
