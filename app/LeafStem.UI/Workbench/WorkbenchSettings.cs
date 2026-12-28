using System.Text.Json;
using LeafStem.Core.Security;

namespace LeafStem.UI.Workbench;

/// <summary>S6.61 (G3 A): the folders opened last (10 at most) and 全部顯示, in stem\workbench.json. The folder is made with the first
/// save. Without a folder nothing is kept.</summary>
public sealed class WorkbenchSettings
{
    public const int MostRecent = 10;
    private sealed record Saved(List<string>? Recent, bool ShowAll);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly string? _folder;
    private readonly List<string> _recent = [];
    private bool _showAll;

    public WorkbenchSettings(string? folder)
    {
        _folder = folder is null ? null : StemFiles.Given(folder, nameof(folder));
        if (FilePath is not { } file) return;
        try
        {
            if (!File.Exists(file) || JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) is not { } saved) return;
            _showAll = saved.ShowAll;
            _recent.AddRange((saved.Recent ?? []).Where(p => p is not null && Path.IsPathFullyQualified(p)).Distinct(StringComparer.OrdinalIgnoreCase).Take(MostRecent));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }          // begin again; it is only a list
    }

    private string? FilePath => _folder is null ? null : Path.Combine(_folder, "workbench.json");

    public IReadOnlyList<string> Recent => _recent;

    public bool ShowAll
    {
        get => _showAll;
        set { _showAll = value; Save(); }
    }

    public void Opened(string folder)
    {
        _recent.RemoveAll(p => p.Equals(folder, StringComparison.OrdinalIgnoreCase));
        _recent.Insert(0, folder);
        if (_recent.Count > MostRecent) _recent.RemoveRange(MostRecent, _recent.Count - MostRecent);
        Save();
    }

    public void ClearRecent()
    {
        _recent.Clear();
        Save();
    }

    private void Save()
    {
        if (_folder is null) return;
        try { StemFiles.Write(_folder, FilePath!, JsonSerializer.Serialize(new Saved(_recent, _showAll), Json)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SourceReadOnlyViolationException) { }          // the list is then only for this time
    }
}
