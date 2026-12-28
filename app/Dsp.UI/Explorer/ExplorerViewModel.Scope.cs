extern alias leafcore;

using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>S6.28 (P3, P4 A): the 檔案總管 as the 檔案 tab of an open project. It stays inside the project's folders: going
/// anywhere else opens the ordinary files view there. What may be changed follows the project alone, and is read again
/// from the catalog before every change.</summary>
public sealed partial class ExplorerViewModel
{
    /// <summary>This is the project view's 檔案 tab.</summary>
    public bool InProject => _s.Leave is not null;

    public ExplorerScope? Scope => Policy.Scope;
    public Design.SectionStore Sections => _s.Sections;

    /// <summary>A folder was listed (also again, after a change by another program).</summary>
    public event Action? Listed;
    /// <summary>Files or registrations were changed here.</summary>
    public event Action? Did;

    /// <summary>The ordinary files view: the project whose folder this is, for 「打開專案：名稱」.</summary>
    public ExplorerProject? ProjectHere => !InProject && Folder is { } f ? _s.Projects?.ProjectOf(f) : null;

    /// <summary>The files view's project tree (empty without a database; looking makes none).</summary>
    public IReadOnlyList<ExplorerTreeRow> ProjectTree => _s.Projects?.Tree ?? [];
    public bool ArchivedShown => _s.Projects?.ShowArchived == true;
    public bool CanMakeProject => _s.NewProject is not null;

    public void OpenProject(Guid project) => _s.OpenProject?.Invoke(project, null);

    public void NewProject() => _s.NewProject?.Invoke();

    public async Task SetArchivedShown(bool on)
    {
        if (_s.Projects is not { } p) return;
        p.ShowArchived = on;
        _s.ShowArchived?.Invoke(on);
        await ReloadProjects();
    }

    /// <summary>The project folders, the tree and the registered sources, read again.</summary>
    public async Task ReloadProjects()
    {
        if (_s.Projects is { } p) await Task.Run(p.Reload);
        Notify();
    }

    public void SetSection(string section, bool open)
    {
        Sections.Set(section, open);
        Notify();
    }

    /// <summary>Shows <paramref name="folder"/> of <paramref name="scope"/> (null: the project has no folder, or no project
    /// is open). Another project starts without history or open questions.</summary>
    public async Task ShowScope(ExplorerScope? scope, string? folder)
    {
        bool other = scope?.Project != Scope?.Project;
        Ops = OpsFor(scope);
        if (other)
        {
            _back.Clear();
            _forward.Clear();
            CancelQuestions();
            Message = "";
        }
        else if (!CanChange)
        {
            AskingDelete = null;
            AskingConflict = null;
            Renaming = null;
        }
        if (other || !string.Equals(folder, Folder, StringComparison.OrdinalIgnoreCase)) await Place(folder, remember: !other && Folder is not null, visit: false);          // the program's doing: not for 常用資料夾
        else Notify();
    }

    private bool Outside(string? folder) => InProject && (folder is null || Scope?.RootOf(folder) is null);

    private ExplorerOps OpsFor(ExplorerScope? scope, ExplorerScope? from = null) => new(
        new ExplorerPolicy(_s.Places, Grants, () => _s.Projects?.Folders.Select(f => (f.Path, f.Writable)).ToList() ?? []) { Scope = scope, From = from },
        _s.RecycleBin, _s.DataFolder, _s.Projects is { } p ? p.InUse : null, null, _s.Clock)
    { ProjectRecord = _s.Projects is { } q ? q.Record : null };

    /// <summary>Runs a change on a pool thread, with the project folders as the catalog has them now. In the project view
    /// with that one project to the end, also when another one is opened meanwhile. <paramref name="from"/>: the project
    /// whose view the items were cut in.</summary>
    private async Task<TResult> Change<TResult>(Func<ExplorerOps, TResult> work, ExplorerScope? from = null)
    {
        var scope = Scope;
        var result = await Busy(() => work(OpsNow(scope, from)));
        Did?.Invoke();
        return result;
    }

    /// <summary>Reads the catalog again. Call off the UI thread.</summary>
    private ExplorerOps OpsNow(ExplorerScope? scope, ExplorerScope? from)
    {
        _s.Projects?.Reload();
        ExplorerScope? Now(ExplorerScope? s) => s is null ? null : _s.Projects?.Now(s) ?? s with { Archived = true };
        return OpsFor(Now(scope), Now(from));
    }

    /// <summary>Why <paramref name="folder"/> (null: the one shown) can only be looked at.</summary>
    public string WhyReadOnly(string? folder) => Scope is { } s && (folder ?? Folder) is { } f && s.RootOf(f) is not null
        ? T(s.Archived ? "projects.archived.note" : "explorer.scope.read_only") : T("explorer.error.read_only");

    private ExplorerPreview ProjectPreview(ExplorerScopeRoot root, ExplorerItem item, string info, CancellationToken cancel)
    {
        if (item.Kind == ExplorerKind.Pdf) return new ExplorerPreview("pdf", item, info);
        if (_s.Projects?.Preview(root, item, cancel) is not { } p) return new ExplorerPreview("info", item, info);
        cancel.ThrowIfCancellationRequested();
        var picture = p.Image is { } bytes ? global::DuplexScanPDF.Shell.UI.Projects.ProjectsViewModel.Decode(bytes) : null;
        string? reason = p.Kind == PreviewKind.Image && picture is null ? "format" : p.Kind == PreviewKind.Info ? p.Reason ?? "other_type" : null;
        if (reason is not null) info += "\n" + T("projects.preview.reason." + reason);
        if (p.Truncated) info += "\n" + T("projects.preview.truncated");
        return new ExplorerPreview(picture is not null ? "image" : p.Kind == PreviewKind.Text ? "text" : "info", item, info, Text: p.Text, Picture: picture);
    }
}
