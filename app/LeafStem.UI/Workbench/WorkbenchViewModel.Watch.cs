using Avalonia.Threading;
using LeafStem.Orchestrator.Workspace;

namespace LeafStem.UI.Workbench;

/// <summary>S6.61: what other programs change is shown. Windows can lose a notice (a network drive, many changes at once), so the open
/// files are also looked at when a tab is chosen and when the window becomes the active one.</summary>
public sealed partial class WorkbenchViewModel
{
    private WorkspaceFileWatcherService? _watcher;
    private bool _checking, _checkAgain;

    private void Watch(string? folder)
    {
        var old = _watcher;
        _watcher = null;
        // a whole drive changes all the time; there it is only read again when asked
        var made = folder is null || Path.GetPathRoot(folder)!.Equals(folder, StringComparison.OrdinalIgnoreCase) ? null : new WorkspaceFileWatcherService();
        if (made is not null)
        {
            _watcher = made;
            made.ChangesDetected += (_, batch) => Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_watcher, made)) OnChanges(batch); });
            made.NoticesLost += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_watcher, made)) return;
                _ = RefreshTree();
                _ = CheckFiles();
            });
        }
        Task.Run(() =>          // a network folder can take long to answer
        {
            old?.Dispose();
            try { made?.WatchDirectory(folder); }
            catch (Exception e) when (e is IOException or ArgumentException or ObjectDisposedException or UnauthorizedAccessException) { }
        });
    }

    private void OnChanges(WorkspaceFileBatchEvent batch)
    {
        var names = batch.CreatedPaths.Concat(batch.DeletedPaths).Concat(batch.RenamedPairs.SelectMany(p => new[] { p.OldPath, p.NewPath }));
        var shown = Rows.Where(r => r.State == FolderState.Open).Select(r => r.Entry.Path).Append(Root ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Any(n => shown.Contains(Path.GetDirectoryName(n) ?? ""))) _ = RefreshTree();
        // S6.73: the index or the branch changed (git in the 終端機, another program); what git writes elsewhere in .git does not start git again.
        // The program's own reading takes no locks (GIT_OPTIONAL_LOCKS=0), so it does not make itself read again
        if (batch.HasGitStateChanged || batch.ChangedPaths.Concat(names).Any(p => !p.Replace('/', '\\').Contains("\\.git\\", StringComparison.OrdinalIgnoreCase) && !p.EndsWith("\\.git", StringComparison.OrdinalIgnoreCase))) GitWatched();
        var touched = batch.ChangedPaths.Concat(names).ToHashSet(StringComparer.OrdinalIgnoreCase);
        TestsSaved(touched);          // S6.74: the tests of files changed elsewhere
        foreach (var tab in Tabs) tab.Told |= touched.Contains(tab.FullPath);
        if (Tabs.Count > 0) _ = CheckFiles();
    }

    /// <summary>Files Windows tells nothing about: alone, on a whole drive, in a folder that is not shown. The page asks from time to time.</summary>
    internal Task CheckUnwatched() => Tabs.Any(t => _watcher is null || !WorkbenchFile.In(t.FullPath, Root) || WorkspaceFileWatcherService.ClassifyPath(Root!, t.FullPath).ShouldIgnore)
        ? CheckFiles() : Task.CompletedTask;

    /// <summary>Reads again the open files that another program has changed.</summary>
    public Task CheckFiles() => Work(async () =>
    {
        _checkAgain = true;
        if (_checking) return;
        _checking = true;
        try
        {
            while (_checkAgain)
            {
                _checkAgain = false;
                foreach (var tab in Tabs.ToList())
                {
                    if ((tab.Outside ?? tab.File) is not { } file || tab.Saving) continue;          // it is being read or saved
                    bool sure = tab.Gone || tab.Told;
                    if (!sure && !await Task.Run(file.MayHaveChanged)) continue;
                    if (Tabs.Contains(tab)) await Read(tab);
                }
                if (_checkAgain) await Task.Delay(500, _ending.Token);          // a file that is written without end is not read without end
            }
        }
        finally { _checking = false; }
    });
}
