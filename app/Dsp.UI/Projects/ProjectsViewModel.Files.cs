extern alias leafcore;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Explorer;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Search;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.10 (spec X2-X8 A): the 專案 page's folder access, search box and workspace session. S6.28 (P3, P4 A): the
/// 檔案 tab is the 檔案總管 (<see cref="Files"/>), which lists, previews, changes and watches the files; this follows the
/// folder open there.</summary>
public sealed partial class ProjectsViewModel
{
    /// <summary>X8 A: the session is written at most this long after a change.</summary>
    public static readonly TimeSpan SessionDelay = TimeSpan.FromMilliseconds(500);
    public const int PreviewWidth = 512;

    private Timer _sessionTimer = null!;
    private bool _sessionRestored, _saveScheduled;
    private Task? _restoring;
    private string? _sessionSaved;

    public IReadOnlyList<FileOperationInfo> Operations { get; private set; } = [];
    public bool ConfirmingWritable { get; private set; }
    public string SearchQuery { get; private set; } = "";
    public SearchPage? SearchResults { get; private set; }
    public int SearchOffset { get; private set; }
    /// <summary>The item a search hit points at: the page selects it in its list.</summary>
    public Guid? Highlight { get; private set; }
    /// <summary>S6.28: makes the 檔案 tab's 檔案總管.</summary>
    public required Func<ProjectsViewModel, ExplorerViewModel> CreateFiles { get; init; }
    /// <summary>The 檔案總管's own record, which has the deletes (P5 A); null: none.</summary>
    public string? DeleteLog { get; init; }

    private ExplorerViewModel? _files;
    private int _placing;

    /// <summary>The 檔案 tab, when it was made (S6.41: looked at without making it).</summary>
    internal ExplorerViewModel? FilesIfMade => _files;

    /// <summary>The 檔案 tab.</summary>
    public ExplorerViewModel Files
    {
        get
        {
            if (_files is not null) return _files;
            _files = CreateFiles(this);
            _files.Listed += () => _ = Follow();
            _files.Did += () => _ = ReadAgain();
            return _files;
        }
    }

    public string? SessionPath => _baseFolder is null ? null : Path.Combine(_baseFolder, "session", "workspace.json");

    private void InitFiles()
    {
        _sessionTimer = new Timer(_ => Dispatcher.UIThread.Post(SaveSession), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Tells the page to show the state, and saves the session soon.</summary>
    private void Notify()
    {
        ScheduleSave();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ the 檔案 tab (S6.28, P3 A)

    private static string FullPath(FolderListing l) => l.RelativePath.Length == 0 ? l.Root.Path : Path.Combine(l.Root.Path, l.RelativePath);

    /// <summary>The project folder that holds <paramref name="folder"/> (the closest one), and where in it.</summary>
    private bool Locate(string folder, [NotNullWhen(true)] out RootInfo? root, out string relative)
    {
        root = Content?.Roots.Where(r => ExplorerPaths.Within(folder, r.Path)).OrderByDescending(r => r.Path.TrimEnd('\\').Length).FirstOrDefault();
        relative = root is null || Path.GetRelativePath(root.Path, folder) is "." ? "" : Path.GetRelativePath(root.Path, folder);
        return root is not null;
    }

    /// <summary>Gives the 檔案 tab the open project (what may be changed in it) and the folder to show.</summary>
    private async Task ShowFiles(string? folder)
    {
        var scope = Project is { } p && Content is { } c && c.Overview.Project.Id == p.Id
            ? new ExplorerScope(p.Id.Value, p.Name, c.Roots.Select(ExplorerProjects.Root).ToList(), ProjectArchived) : null;
        ChangeBusy(+1);
        _placing++;
        try
        {
            await Files.ShowScope(scope, scope is null ? null : folder);
            await Files.ReloadProjects();
        }
        finally
        {
            _placing--;
            ChangeBusy(-1);
        }
        if (scope is not null && Listing is { } l && Files.Folder is { } now && !string.Equals(now, FullPath(l), StringComparison.OrdinalIgnoreCase)) _ = Follow();
    }

    /// <summary>The 檔案 tab listed a folder: that is the open folder now (for the session, and for what the notes take from it).</summary>
    private async Task Follow()
    {
        if (_placing > 0 || _disposed || _service is not { } s || Project is not { } p || Files.Scope?.Project != p.Id.Value
            || Files.Folder is not { } folder || !Locate(folder, out var root, out string at)) return;
        if (root.Id != Root?.Id) ConfirmingWritable = false;
        Root = root;
        var listing = await Call(() => s.Files(root.Id, at), quiet: true);
        if (Project?.Id != p.Id || Files.Folder != folder) return;
        Listing = listing;
        Notify();
    }

    /// <summary>Something was done in the 檔案 tab: the sources and the record have changed.</summary>
    private async Task ReadAgain()
    {
        if (_disposed || Project is null) return;
        await Refresh(stay: true);          // the project may have been archived elsewhere, which is why it was refused
    }

    /// <summary>最近的檔案操作: the project's record, and the deletes from the 檔案總管's own (P5 A).</summary>
    private async Task LoadOperations()
    {
        if (_service is not { } s || Project is not { } p) return;
        var id = p.Id;
        var roots = Content?.Roots ?? [];
        var recorded = await Call(() => s.FileOps.Recent(id, MaxOperations), quiet: true) ?? [];
        ChangeBusy(+1);
        IReadOnlyList<(DateTimeOffset At, string Path, string Result)> deleted;
        try { deleted = DeleteLog is { } log ? await Task.Run(() => ExplorerOps.Deletes(log, roots.Select(r => r.Path).ToList(), MaxOperations)) : []; }
        finally { ChangeBusy(-1); }
        if (Project?.Id != id) return;
        // VW0a (W8 A): a delete since V13 is in the project's record too; the 檔案總管's own line for it is not shown again
        var inRecord = recorded.Where(o => o.Action is "delete" or "delete_forever").ToList();
        bool Recorded(RootId root, string at, DateTimeOffset when) => inRecord.Any(o => o.RootId == root
            && string.Equals(o.Path, at, StringComparison.OrdinalIgnoreCase) && (o.At - when).Duration() < TimeSpan.FromSeconds(10));
        Operations = recorded.Concat(deleted.SelectMany(d => Locate(d.Path, out var root, out string at) && !Recorded(root.Id, at, d.At)
                ? new[] { new FileOperationInfo(Guid.Empty, id, WorkspaceService.LocalUser.ActorId, "delete", root.Id, at, null, null, null, "explorer", d.Result, d.At) } : []))
            .OrderByDescending(o => o.At).Take(MaxOperations).ToList();
    }

    private const int MaxOperations = 100;

    /// <summary>The image at most <see cref="PreviewWidth"/> pixels wide; null when it cannot be read.</summary>
    internal static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var full = new Bitmap(ms);
            if (full.PixelSize.Width <= PreviewWidth) return full;
            full.Dispose();
            ms.Position = 0;
            return Bitmap.DecodeToWidth(ms, PreviewWidth);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Diagnostics.Record(e);
            return null;
        }
    }

    // ------------------------------------------------------------------ folder access (X2 A)

    public Task AskWritable()
    {
        if (Root is null) return Say("projects.need.root");
        ConfirmingWritable = true;
        Notify();
        return Task.CompletedTask;
    }

    public Task ConfirmWritable(bool yes)
    {
        ConfirmingWritable = false;
        if (yes) return SetAccess(RootAccess.ReadWrite, "projects.done.writable");
        Notify();
        return Task.CompletedTask;
    }

    public Task MakeReadOnly() => SetAccess(RootAccess.Read, "projects.done.readonly");

    private async Task SetAccess(RootAccess access, string doneKey)
    {
        if (_service is not { } s || Root is not { } root) return;
        var r = await Call(() => s.FileOps.SetRootAccess(root.Id, access));
        if (r is not null)
        {
            Root = r;
            SetMessage(_t(doneKey));
        }
        await Refresh();
    }

    // ------------------------------------------------------------------ 搜尋 (X7 A)

    public async Task Search(string query, int offset = 0)
    {
        if (_service is not { } s || Project is not { } p)
        {
            await Say("projects.need.project");
            return;
        }
        SearchQuery = query ?? "";
        var id = p.Id;
        string q = SearchQuery;
        var r = await Call(() => s.Search.Find(id, q, offset));
        SearchResults = r;
        SearchOffset = r is null ? 0 : offset;
        Notify();
    }

    public bool HasMoreResults => SearchResults is { } r && SearchOffset + r.Hits.Count < r.Total;

    public Task SearchMore() => HasMoreResults ? Search(SearchQuery, SearchOffset + ProjectSearch.PageSize) : Task.CompletedTask;

    public void ClearSearch()
    {
        SearchResults = null;
        SearchQuery = "";
        SearchOffset = 0;
        Notify();
    }

    /// <summary>A hit: its tab, and the item selected there.</summary>
    public async Task OpenHit(SearchHit? hit)
    {
        if (hit is null) return;
        Tab = hit.Kind == SearchKind.Note ? 2 : 1;
        await LoadSelected();          // the hit may be newer than the lists shown
        Highlight = hit.ItemId;
        Notify();
    }

    /// <summary>The page selected the highlighted item.</summary>
    public void HighlightShown() => Highlight = null;

    // ------------------------------------------------------------------ the workspace session (X8 A)

    private string SessionJson() => new JsonObject
    {
        ["schema"] = "leaf.workspace-session/1",
        ["project"] = Project is { } p ? LeafIds.Format(p.Id) : null,
        ["tab"] = Tab,
        ["root"] = Root is { } r ? LeafIds.Format(r.Id) : null,
        ["folder"] = Listing?.RelativePath ?? "",
        ["show_archived"] = ShowArchived,
    }.ToJsonString();

    private void ScheduleSave()
    {
        if (!_sessionRestored || _service is null || _disposed || _saveScheduled || SessionPath is null) return;
        _saveScheduled = true;
        try { _sessionTimer.Change(SessionDelay, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    private void SaveSession()
    {
        _saveScheduled = false;
        if (_disposed || SessionPath is not { } file) return;
        string json = SessionJson();
        if (json == _sessionSaved) return;
        _sessionSaved = json;
        _ = Task.Run(() => WriteSession(file, json));
    }

    /// <summary>Written to a temporary file next to it, then renamed over it: a crash never leaves half a file.</summary>
    private static void WriteSession(string file, string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string temp = file + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diagnostics.Record(e); }
    }

    /// <summary>The first time the page is shown: the project, tab, folder and 顯示封存的 of last time. A project or
    /// folder that is gone, or a broken file, is ignored.</summary>
    private async Task RestoreSession()
    {
        if (_sessionRestored) return;
        try
        {
            if (_service is null || SessionPath is not { } file) return;
            var saved = await Task.Run(() => ReadSession(file));
            if (saved is null) return;
            if (saved["show_archived"] is JsonValue sa && sa.TryGetValue(out bool archived) && archived && !ShowArchived)
            {
                ShowArchived = true;
                await Refresh();
            }
            if (saved["project"] is JsonValue pv && pv.TryGetValue(out string? pt) && LeafIds.TryParse<ProjectId>(pt, out var pid)
                && Rows.FirstOrDefault(r => r.Project?.Id == pid) is { } row)
            {
                await Select(row);
                if (saved["tab"] is JsonValue tv && tv.TryGetValue(out int tab)) Tab = Math.Clamp(tab, 0, 2);
                if (saved["root"] is JsonValue rv && rv.TryGetValue(out string? rt) && LeafIds.TryParse<RootId>(rt, out var rid)
                    && Content?.Roots.FirstOrDefault(x => x.Id == rid) is { } root && _service is { } s)
                {
                    string folder = saved["folder"] is JsonValue fv && fv.TryGetValue(out string? ft) ? ft ?? "" : "";
                    Root = root;
                    var listing = await Call(() => s.Files(root.Id, folder), quiet: true) ?? await Call(() => s.Files(root.Id, ""), quiet: true);
                    if (listing is not null)
                    {
                        Listing = listing;
                        await ShowFiles(FullPath(listing));
                    }
                }
            }
        }
        finally
        {
            _sessionRestored = true;
            _sessionSaved = SessionJson();
            Notify();
        }
    }

    private static JsonObject? ReadSession(string file)
    {
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > 64 * 1024) return null;
            return JsonNode.Parse(File.ReadAllText(file)) is JsonObject o && o["schema"]?.GetValue<string>() == "leaf.workspace-session/1" ? o : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private void DisposeFiles()
    {
        _files?.Dispose();
        _sessionTimer.Dispose();
    }
}
