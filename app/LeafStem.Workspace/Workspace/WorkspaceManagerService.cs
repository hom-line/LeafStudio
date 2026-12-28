// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text;
using System.Text.Json;
using LeafStem.Core.Models;
using LeafStem.Core.Security;

namespace LeafStem.Orchestrator.Workspace;

/// <summary>
/// Manages multiple isolated project workspaces ("專案葉片") under (stem)\workspaces\,
/// persisting the index in workspaces.json and guaranteeing that the default/last workspace cannot be deleted.
/// </summary>
public sealed class WorkspaceManagerService
{
    public const string DefaultWorkspaceId = "default";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _workspacesRoot;
    private readonly string _indexFilePath;
    private readonly List<WorkspaceProfile> _workspaces = new();
    private WorkspaceProfile _activeWorkspace;

    public WorkspaceManagerService(string workspacesRoot)
    {
        _workspacesRoot = StemFiles.Given(workspacesRoot, nameof(workspacesRoot));
        Directory.CreateDirectory(_workspacesRoot);

        _indexFilePath = Path.Combine(_workspacesRoot, "workspaces.json");
        LoadOrInitializeWorkspaces();
        _activeWorkspace = _workspaces.OrderByDescending(w => w.LastOpenedAtUtc).First();
        MakeDirectory(_activeWorkspace.Id);
    }

    public string WorkspacesRoot => _workspacesRoot;
    public WorkspaceProfile ActiveWorkspace => _activeWorkspace;
    public string ActiveWorkspaceDirectory => GetWorkspaceDirectory(_activeWorkspace.Id);
    public IReadOnlyList<WorkspaceProfile> Workspaces => _workspaces.AsReadOnly();

    public event EventHandler<(WorkspaceProfile Workspace, string DirectoryPath)>? WorkspaceSwitched;

    public string GetWorkspaceDirectory(string workspaceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceId);
        if (!IsId(workspaceId)) throw new ArgumentException("Not the id of a workspace.", nameof(workspaceId));
        return Path.Combine(_workspacesRoot, workspaceId);
    }

    /// <summary>One plain folder name: the index is a file that anything may have changed.</summary>
    private static bool IsId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return false;
        try { HumanWorkspaceFileService.ValidateSingleSegmentName(id); }
        catch (ArgumentException) { return false; }
        return true;
    }

    private string MakeDirectory(string id)
    {
        string folder = GetWorkspaceDirectory(id);
        if (!StemFiles.ReallyInside(folder, _workspacesRoot)) throw new SourceReadOnlyViolationException(folder);
        return Directory.CreateDirectory(folder).FullName;
    }

    public Task<WorkspaceProfile> CreateWorkspaceAsync(
        string name,
        string? description = null,
        string accentHexLight = "#639922",
        string? accentHexDark = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Workspace name must be provided.", nameof(name));
        }

        cancellationToken.ThrowIfCancellationRequested();

        string id = "ws-" + Guid.NewGuid().ToString("N")[..8];
        var now = DateTimeOffset.UtcNow;
        var profile = new WorkspaceProfile(
            Id: id,
            Name: name.Trim(),
            Description: description?.Trim() ?? string.Empty,
            AccentHexLight: string.IsNullOrWhiteSpace(accentHexLight) ? "#639922" : accentHexLight.Trim(),
            AccentHexDark: string.IsNullOrWhiteSpace(accentHexDark) ? "#84BD3F" : accentHexDark.Trim(),
            CreatedAtUtc: now,
            LastOpenedAtUtc: now);

        MakeDirectory(profile.Id);
        _workspaces.Add(profile);
        SaveIndex();
        return Task.FromResult(profile);
    }

    public Task<WorkspaceProfile> SwitchWorkspaceAsync(string workspaceId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        int idx = _workspaces.FindIndex(w => string.Equals(w.Id, workspaceId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            throw new KeyNotFoundException($"Workspace '{workspaceId}' was not found.");
        }

        var updated = _workspaces[idx] with { LastOpenedAtUtc = DateTimeOffset.UtcNow };
        string dir = MakeDirectory(updated.Id);
        _workspaces[idx] = updated;
        _activeWorkspace = updated;
        SaveIndex();

        WorkspaceSwitched?.Invoke(this, (updated, dir));
        return Task.FromResult(updated);
    }

    public Task<bool> DeleteWorkspaceAsync(string workspaceId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.Equals(workspaceId, DefaultWorkspaceId, StringComparison.OrdinalIgnoreCase) || _workspaces.Count <= 1)
        {
            return Task.FromResult(false);
        }

        int idx = _workspaces.FindIndex(w => string.Equals(w.Id, workspaceId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            return Task.FromResult(false);
        }

        bool wasActive = string.Equals(_activeWorkspace.Id, workspaceId, StringComparison.OrdinalIgnoreCase);
        _workspaces.RemoveAt(idx);
        SaveIndex();

        if (wasActive)
        {
            _activeWorkspace = _workspaces.First();
            WorkspaceSwitched?.Invoke(this, (_activeWorkspace, GetWorkspaceDirectory(_activeWorkspace.Id)));
        }

        return Task.FromResult(true);
    }

    private void LoadOrInitializeWorkspaces()
    {
        if (File.Exists(_indexFilePath))
        {
            string json = File.ReadAllText(_indexFilePath, Encoding.UTF8);          // cannot be opened: throws, or the default would replace it
            List<WorkspaceProfile?>? loaded = null;
            try { loaded = JsonSerializer.Deserialize<List<WorkspaceProfile?>>(json, JsonOptions); }
            catch (JsonException) { }
            _workspaces.AddRange((loaded ?? []).OfType<WorkspaceProfile>().Where(w => IsId(w.Id)).DistinctBy(w => w.Id, StringComparer.OrdinalIgnoreCase));
            if (loaded is null || loaded.Count != _workspaces.Count)          // what is left out would be gone at the next save
            {
                StemFiles.Write(_workspacesRoot, Path.Combine(_workspacesRoot, $"workspaces.damaged-{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.json"), json);
            }
        }

        if (_workspaces.Count == 0)
        {
            var now = DateTimeOffset.UtcNow;
            var defaultProfile = new WorkspaceProfile(
                Id: DefaultWorkspaceId,
                Name: "預設專案葉片 (default)",
                Description: "預設本機工作區，包含獨立記憶檔與群組活記憶。",
                AccentHexLight: "#639922",
                AccentHexDark: "#84BD3F",
                CreatedAtUtc: now,
                LastOpenedAtUtc: now);
            _workspaces.Add(defaultProfile);
            MakeDirectory(DefaultWorkspaceId);
            SaveIndex();
        }
    }

    private void SaveIndex()
    {
        string json = JsonSerializer.Serialize(_workspaces, JsonOptions);
        StemFiles.Write(_workspacesRoot, _indexFilePath, json);
    }
}
