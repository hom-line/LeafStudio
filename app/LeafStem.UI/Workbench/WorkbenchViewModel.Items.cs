using LeafStem.Engine.History;

namespace LeafStem.UI.Workbench;

/// <summary>S6.62: new files and folders, other names, and 本機歷史. There is no deleting here.</summary>
public sealed partial class WorkbenchViewModel
{
    /// <summary>Where something new goes: the folder, or the folder of the file.</summary>
    private string? FolderFor(TreeRow? row) => row is null ? Root : row.Entry is { IsFolder: true, IsLink: false } ? row.Entry.Path : Path.GetDirectoryName(row.Entry.Path);

    public Task NewFile(TreeRow? row) => Make(row, folder: false);
    public Task NewFolder(TreeRow? row) => Make(row, folder: true);

    private Task Make(TreeRow? row, bool folder) => Work(async () =>
    {
        if (Root is not { } root || FolderFor(row) is not { } parent || _person is null) return;
        string shown = Path.GetRelativePath(root, parent), where = shown == "." ? Path.GetFileName(root) : shown;
        string? made = await AskName(() => Say(folder ? "workbench.new.folder.ask" : "workbench.new.file.ask", where), "workbench.new.go", "",
            name => folder ? _person.CreateFolderAsync(root, parent, name) : _person.CreateFileAsync(root, parent, name));
        if (made is null) return;
        _alsoOpen.Add(parent);
        if (folder) _alsoOpen.Add(made);
        await RefreshTree();
        if (folder) return;
        await OpenFile(made);
        if (Tabs.FirstOrDefault(t => t.FullPath.Equals(made, StringComparison.OrdinalIgnoreCase)) is { } tab) await SetEditing(tab, true);          // it was made to be written
    });

    public Task Rename(TreeRow row) => Work(async () =>
    {
        if (Root is not { } root || _person is null) return;
        string old = row.Entry.Path;
        string? now = await AskName(() => Say("workbench.rename.ask", row.Entry.Name), "workbench.rename", row.Entry.Name, name => _person.RenameItemAsync(root, old, name),
            name =>
            {
                string to = Path.Combine(Path.GetDirectoryName(old)!, name.Trim());          // a file that was deleted can still be open under this name
                return Tabs.Any(t => !WorkbenchFile.In(t.FullPath, old) && WorkbenchFile.In(t.FullPath, to)) ? "workbench.name.taken" : null;
            });
        if (now is null || now == old) return;
        string New(string path) => path.Length == old.Length ? now : now + path[old.Length..];
        foreach (var open in Rows.Where(r => r.State == FolderState.Open && WorkbenchFile.In(r.Entry.Path, old))) _alsoOpen.Add(New(open.Entry.Path));
        foreach (var tab in Tabs.Where(t => WorkbenchFile.In(t.FullPath, old)).ToList())
        {
            string path = _guard.RegisterProtectedSource(New(tab.FullPath));
            _openedFiles.RemoveAll(f => f.Equals(tab.FullPath, StringComparison.OrdinalIgnoreCase));
            _openedFiles.Insert(0, path);
            tab.Renamed(path);
            tab.Told = true;
            tab.Secret |= WorkbenchSecrets.Is(path);
            if (tab.Document is not { } document) continue;
            document.FileName = path;
            PaintSoon(tab, document);          // it may be another language now
        }
        if (_openedFiles.Count > 30) _openedFiles.RemoveRange(30, _openedFiles.Count - 30);
        KeepSoon();
        Raise(WorkbenchChange.Tabs);
        Raise(WorkbenchChange.Document);
        bool kept = await Task.Run(() =>
        {
            try { _history!.Renamed(old, now); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
            return true;
        });
        if (!kept) Say(T("workbench.rename.history"));
        await RefreshTree();
        await CheckFiles();
    });

    /// <summary>Asks for a name until it can be used; null: cancelled, or it did not work (which is said).</summary>
    private async Task<string?> AskName(Func<string> text, string go, string name, Func<string, Task<string>> make, Func<string, string?>? check = null)
    {
        string why = "";
        while (true)
        {
            string said = why;
            (int choice, name) = await Ask(() => (said.Length > 0 ? T(said) + "\n" : "") + text(), [go, "workbench.ask.cancel"], name);
            if (choice != 0) return null;
            if ((NameProblem(name) ?? check?.Invoke(name)) is { } bad)
            {
                why = bad;
                continue;
            }
            Say("");
            await _writing.WaitAsync(_ending.Token);
            string wanted = name;
            try { return await Task.Run(() => make(wanted)); }
            catch (UnauthorizedAccessException)
            {
                Say(T("workbench.item.denied"));
                return null;
            }
            catch (IOException e) when (e is not (FileNotFoundException or DirectoryNotFoundException))
            {
                why = "workbench.name.taken";          // there is one, or another program holds it
            }
            catch (Exception e) when (Expected(e))
            {
                Say(T("workbench.item.failed"));
                return null;
            }
            finally { _writing.Release(); }
        }
    }

    // ------------------------------------------------------------------ 本機歷史
    public bool HasHistory => _history is not null;

    public async Task<IReadOnlyList<LocalHistoryEntry>> Versions(DocumentTab tab)
    {
        string path = tab.FullPath;
        try { return _history is null ? [] : await Task.Run(() => _history.GetSnapshots(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return []; }
    }

    /// <summary>What an older version holds; null: it is damaged.</summary>
    public async Task<string?> Version(LocalHistoryEntry entry)
    {
        try { return await Task.Run(() => _history!.ReadSnapshotContent(entry)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    /// <summary>Why a version cannot be put back now (the key of a text), or null. Only while editing: it writes the file.</summary>
    public string? RestoreProblem(DocumentTab tab) => EditProblem(tab) ?? (!tab.Editing ? "workbench.restore.readonly" : tab.Dirty || tab.Saving ? "workbench.restore.unsaved" : tab.Gone || tab.Outside is not null ? "workbench.save.failed" : null);

    /// <param name="seen">The file's stamp when the differences were shown.</param>
    public Task Restore(DocumentTab tab, LocalHistoryEntry entry, string seen) => Work(async () =>
    {
        if (RestoreProblem(tab) is { } problem)
        {
            Say(T(problem));
            return;
        }
        if ((await Ask(() => Say("workbench.restore.ask", entry.FormattedLocalTime), ["workbench.restore", "workbench.ask.cancel"])).Choice != 0) return;
        bool done = false;
        await _writing.WaitAsync(_ending.Token);
        try
        {
            if (RestoreProblem(tab) is not null) return;
            Say("");
            if (tab.File!.Stamp != seen)          // the person has agreed to other differences
            {
                Say(T("workbench.restore.changed"));
                return;
            }
            var (root, path, stamp) = (Root!, tab.FullPath, seen);
            tab.Saving = true;
            await Task.Run(() => _person!.RestoreSnapshotAsync(root, path, entry.SnapshotId, humanConfirmed: true, stamp));
            done = true;
        }
        catch (LeafStem.Orchestrator.Workspace.FileChangedOutsideException) { Say(T("workbench.restore.changed")); }
        catch (InvalidDataException) { Say(T("workbench.history.damaged")); }
        catch (Exception e) when (Expected(e)) { Say(Wrong(e)); }
        finally
        {
            tab.Saving = false;
            _writing.Release();
        }
        await Read(tab);
        if (done) Compare(null);
    });
}
