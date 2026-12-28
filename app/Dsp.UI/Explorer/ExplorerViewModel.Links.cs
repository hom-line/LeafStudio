using System.Globalization;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>The 加成專案來源 question. <see cref="Inside"/>: the files already are in a folder of every project in
/// <see cref="Projects"/>; else they are copied to <see cref="Folder"/> (null: the project has no folder that can be
/// written). <see cref="Left"/>: how many selected items cannot be a source (folders, programs, links).</summary>
public sealed record ExplorerSourceAsk(IReadOnlyList<ExplorerItem> Items, int Left, bool Inside, IReadOnlyList<ExplorerProject> Projects,
    ExplorerProject Project, IReadOnlyList<ExplorerProjectFolder> Folders, ExplorerProjectFolder? Folder);

/// <summary>S6.23: the 檔案總管 with the projects (H1, H2 A) and with Windows' clipboard and drags (H3, H4 A).</summary>
public sealed partial class ExplorerViewModel
{
    public const int MaxSources = 50;

    // ------------------------------------------------------------------ 剪下, 複製, 貼上 (H3 A)

    public bool CanPaste => Folder is not null && (_s.Clipboard is { } c ? c.HasFiles : _s.Held.Files is not null);

    /// <summary>The window the page is in (it owns what is put on the clipboard).</summary>
    public void SetWindow(IntPtr handle)
    {
        if (_s.Clipboard is { } c) c.Owner = handle;
    }

    /// <summary>The person came back to the window: 貼上 may be possible now, or no longer.</summary>
    public void CheckClipboard() => Notify();

    public void Cut() => _s.Held.Last = Hold(true, _s.Held.Last);
    public void Copy() => _s.Held.Last = Hold(false, _s.Held.Last);

    private async Task Hold(bool cut, Task before)
    {
        if (Selected.Count == 0 || IsHome && cut) return;
        // a file of a project that can only be looked at is not cut either: pasting it elsewhere would move it away
        if (cut && InProject && !CanChange)
        {
            Say(WhyReadOnly(null), error: true);
            return;
        }
        var items = Selected.ToList();
        var from = cut ? Scope : null;
        await before;          // pressed quickly one after the other: the last one counts
        if (_s.Clipboard is { } c)
        {
            string marker = Guid.NewGuid().ToString("N");
            if (!await c.Set(items.Select(i => i.FullPath).ToList(), marker))
            {
                Say(T("explorer.error.clipboard"), error: true);
                return;
            }
            _s.Held.Marker = marker;
        }
        _s.Held.Files = (items, cut, from);
        Say(string.Format(CultureInfo.CurrentCulture, T(cut ? "explorer.done.cut" : "explorer.done.copied"), items.Count));
    }

    /// <summary>Pastes what was copied last, here or in Windows. What was cut here is moved; what was cut in Windows is
    /// moved only when its folder allows changes too, else copied.</summary>
    public async Task Paste()
    {
        if (Folder is not { } target) return;
        await _s.Held.Last;
        if (!CanPaste || !Writable(target)) return;
        var now = _s.Clipboard is { } sys ? await Task.Run(sys.Read) : null;
        if (_s.Held.Files is { } held && (_s.Clipboard is null || now is not null && now.Marker == _s.Held.Marker))
        {
            // a cut is used up only when the folder takes it, and the old one lets it go, as the catalog has them now
            if (held.Cut)
            {
                var (marker, scope) = (_s.Held.Marker, Scope);
                _s.Held.Files = null;
                bool takes = await Busy(() =>
                {
                    var policy = OpsNow(scope, held.From).Policy;
                    return policy.CanWrite(target) && held.Items.Any(i => Path.GetDirectoryName(i.FullPath) is { } parent && policy.CanWrite(parent));
                });
                if (!takes && _s.Held.Marker == marker) _s.Held.Files ??= held;
                if (takes && now is not null) await _s.Clipboard!.Clear(now.Sequence);
            }
            await Transfer(held.Items, target, held.Cut, ExplorerConflict.Ask, from: held.From);
        }
        // ours but already used up (貼上 pressed twice): not a second time
        else if (now is null || now.Marker is not null && now.Marker == _s.Held.Marker) Say(T("explorer.error.nothing_to_paste"), error: true);
        else if (await FromWindows(now.Paths, target, now.Cut)) await _s.Clipboard!.Clear(now.Sequence);
    }

    /// <summary>Files dragged in from Windows (H4 A): always copied.</summary>
    public Task DropFromWindows(IReadOnlyList<string> paths, string target) =>
        Writable(target) ? FromWindows(paths, target, cut: false) : Task.CompletedTask;

    /// <summary>Copies (or moves) what another program gave. True when it was a move and the folder took it.</summary>
    private async Task<bool> FromWindows(IReadOnlyList<string> paths, string target, bool cut)
    {
        var (items, refused, move) = await Busy(() =>
        {
            var good = new List<ExplorerItem>();
            var bad = new List<ExplorerOpResult>();
            foreach (string p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (ExplorerPaths.Local(p) is not { } full) bad.Add(new ExplorerOpResult(p, "failed", null, "NOT_LOCAL"));
                else if (ExplorerLister.ItemAt(full) is not { } item) bad.Add(new ExplorerOpResult(p, "failed", null, "NOT_FOUND"));
                else good.Add(item);
            }
            return (good, bad, cut && good.All(i => Path.GetDirectoryName(i.FullPath) is { } parent && Policy.CanWrite(parent) && !ExplorerPaths.ThroughLink(parent)));
        });
        var results = await Transfer(items, target, move, ExplorerConflict.Ask, cut && !move ? T("explorer.done.originals_stay") : null, refused);
        return move && results.Any(r => r.Outcome is "done" or "exists");
    }

    private bool Writable(string target)
    {
        if (Policy.CanWrite(target)) return true;
        Say(Policy.IsBlocked(target) ? T("explorer.error.blocked") : WhyReadOnly(target), error: true);
        return false;
    }

    // ------------------------------------------------------------------ 加成專案來源 (H1 A)

    public ExplorerSourceAsk? AskingSource { get; private set; }

    /// <summary>At least one selected file can be a source, and there is a project.</summary>
    public bool CanAddSource => (InProject ? Scope is { Archived: false } : _s.Projects is { Projects.Count: > 0 }) && Selected.Any(CanBeSource);

    private static bool CanBeSource(ExplorerItem i) => !i.IsFolder && !i.IsLink && !ExplorerKinds.IsProgram(i.FullPath);

    public async Task AskSource()
    {
        if (!CanAddSource || _s.Projects is not { } p) return;
        var files = Selected.Where(CanBeSource).ToList();
        int left = Selected.Count - files.Count;
        string? folder = Folder;
        if (files.Count > MaxSources)
        {
            Say(string.Format(CultureInfo.CurrentCulture, T("explorer.source.too_many"), MaxSources), error: true);
            return;
        }
        if (Scope is { } scope)
        {
            // S6.28 (P6 A): in the project view there is nothing to ask
            CancelQuestions();
            ReportSources(await Busy(() =>
            {
                p.Reload();
                return p.Register(scope.Project, files.Select(i => i.FullPath).ToList());
            }), []);
            if (left > 0) Say(Message + string.Format(CultureInfo.CurrentCulture, T("explorer.source.left"), left), MessageIsError);
            Did?.Invoke();
            return;
        }
        await Busy(() => { p.Reload(); return true; });
        if (Folder != folder) return;
        var folders = p.Folders;
        bool In(ExplorerItem i, ExplorerProjectFolder f) => ExplorerPaths.Within(i.FullPath, f.Path);
        var holding = p.Projects.Where(x => files.All(i => folders.Any(f => f.ProjectId == x.Id && In(i, f)))).ToList();
        if (holding.Count == 0 && files.Any(i => folders.Any(f => In(i, f))))
        {
            Say(T("explorer.source.mixed"), error: true);
            return;
        }
        var choices = holding.Count > 0 ? holding : p.Projects;
        if (choices.Count == 0) return;
        CancelQuestions();
        AskingSource = new ExplorerSourceAsk(files, left, holding.Count > 0, choices, choices[0], [], null);
        // a project that can take the files first, so 複製 works at once
        ChooseSourceProject(choices.FirstOrDefault(x => WritableFolders(x).Count > 0) ?? choices[0]);
    }

    private IReadOnlyList<ExplorerProjectFolder> WritableFolders(ExplorerProject project) =>
        ProjectFolders.Where(f => f.ProjectId == project.Id && f.Writable && Policy.CanWrite(f.Path) && !ExplorerPaths.ThroughLink(f.Path)).ToList();

    public void ChooseSourceProject(ExplorerProject project)
    {
        if (AskingSource is not { } ask) return;
        var folders = ask.Inside ? [] : WritableFolders(project);
        AskingSource = ask with { Project = project, Folders = folders, Folder = folders.FirstOrDefault() };
        Notify();
    }

    public void ChooseSourceFolder(ExplorerProjectFolder folder)
    {
        if (AskingSource is not { } ask || !ask.Folders.Contains(folder)) return;
        AskingSource = ask with { Folder = folder };
        Notify();
    }

    public async Task ConfirmSource(bool yes)
    {
        var ask = AskingSource;
        if (ask is null || yes && !ask.Inside && ask.Folder is null) return;
        AskingSource = null;
        Notify();
        if (!yes) return;
        if (ask.Inside) ReportSources(await Busy(() => _s.Projects!.Register(ask.Project.Id, ask.Items.Select(i => i.FullPath).ToList())), []);
        else await CopyAsSources(ask.Items, ask.Folder!, ExplorerConflict.Ask);
    }

    /// <summary>The project has no folder that can be written: its page, where that is set.</summary>
    public void OpenSourceProject()
    {
        if (AskingSource is not { } ask) return;
        AskingSource = null;
        Notify();
        _s.OpenProject?.Invoke(ask.Project.Id, null);
    }

    private async Task CopyAsSources(IReadOnlyList<ExplorerItem> items, ExplorerProjectFolder folder, ExplorerConflict choice)
    {
        var (copied, added) = await Change(ops =>
        {
            var c = ops.Copy(items, folder.Path, choice);
            return (c, _s.Projects!.Register(folder.ProjectId, c.Where(r => r.Ok).Select(r => r.Target!).ToList()));
        });
        ReportSources(added, copied);
        var exists = copied.Where(r => r.Outcome == "exists").Select(r => items.First(i => i.FullPath == r.Source)).ToList();
        if (exists.Count > 0)
        {
            CancelQuestions();
            AskingConflict = new ExplorerConflictAsk(false, exists, folder.Path, Source: folder);
        }
        await Refresh();
    }

    private void ReportSources(IReadOnlyList<(string Path, string? Code)> added, IReadOnlyList<ExplorerOpResult> copied)
    {
        int done = added.Count(a => a.Code is null);
        var why = copied.Where(r => r.Outcome == "failed").Select(r => Path.GetFileName(r.Source) + "：" + Error(r.Code))
            .Concat(added.Where(a => a.Code is not null).Select(a => Path.GetFileName(a.Path) + "："
                + (copied.Count > 0 ? T("explorer.source.copied_only") : "") + ProjectError(a.Code!))).ToList();
        string text = done > 0 ? string.Format(CultureInfo.CurrentCulture, T("explorer.source.done"), done) : "";
        if (why.Count > 0)
            text += (text.Length > 0 ? " " : "") + string.Format(CultureInfo.CurrentCulture, T("explorer.error.some"), why.Count, string.Join("；", why.Take(3)));
        if (done > 0 && why.Count == 0) Finished++;
        if (text.Length > 0) Say(text, error: why.Count > 0);
    }

    private string ProjectError(string code)
    {
        string key = "projects.error." + code.ToLowerInvariant(), text = T(key);
        return text == key ? code : text;
    }

    // ------------------------------------------------------------------ 搜尋結果 (H2 A)

    /// <summary>Goes to the hit in the 專案 page. The folder, the search and the hits stay here.</summary>
    public void OpenHit(ExplorerHit? hit)
    {
        if (hit is not null) _s.OpenProject?.Invoke(hit.ProjectId, hit);
    }
}
