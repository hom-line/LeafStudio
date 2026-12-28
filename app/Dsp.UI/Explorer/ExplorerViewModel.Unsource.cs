using System.Globalization;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>The 取消來源登記 question. <see cref="All"/>: the selected files' registrations, of every project in
/// <see cref="Projects"/>; <see cref="Sources"/>: those of <see cref="Project"/>. <see cref="Left"/>: how many selected
/// items are not its sources.</summary>
public sealed record ExplorerUnsourceAsk(IReadOnlyList<ExplorerRegistered> All, int Selected, IReadOnlyList<ExplorerProject> Projects,
    ExplorerProject Project, int Artifacts, int Notes)
{
    public IReadOnlyList<ExplorerRegistered> Sources { get; } = All.Where(x => x.Project == Project).ToList();
    public int Left => Selected - Sources.Select(x => x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
}

/// <summary>S6.24 (N4 A, ADR-0041): 取消來源登記 for the selected files. The files themselves are not touched.</summary>
public sealed partial class ExplorerViewModel
{
    public ExplorerUnsourceAsk? AskingUnsource { get; private set; }

    public bool CanCancelSource => Scope is not { Archived: true } && _s.Projects is { } p && Selected.Any(i => !i.IsFolder && SourcesOf(p, Scope, i.FullPath).Any());

    /// <summary>In the project view only the open project's registrations (S6.28).</summary>
    private static IEnumerable<ExplorerRegistered> SourcesOf(ExplorerProjects p, ExplorerScope? scope, string path) =>
        p.SourcesAt(path).Where(x => scope is null || x.Project.Id == scope.Project);

    public async Task AskUnsource()
    {
        if (!CanCancelSource || _s.Projects is not { } p) return;
        var selected = Selected.ToList();
        string? folder = Folder;
        var scope = Scope;
        var all = await Busy(() =>
        {
            p.Reload();
            return selected.Where(i => !i.IsFolder).SelectMany(i => SourcesOf(p, scope, i.FullPath)).ToList();
        });
        if (Folder != folder) return;
        if (all.Count == 0)
        {
            Say(T("explorer.unsource.none"), error: true);
            return;
        }
        if (all.Select(x => x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() > MaxSources)
        {
            Say(string.Format(CultureInfo.CurrentCulture, T("explorer.unsource.too_many"), MaxSources), error: true);
            return;
        }
        // the project with the most of them first
        var projects = all.GroupBy(x => x.Project).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
        await ShowUnsource(new ExplorerUnsourceAsk(all, selected.Count, projects, projects[0], 0, 0), folder);
    }

    public Task ChooseUnsourceProject(ExplorerProject project) =>
        AskingUnsource is { } ask && ask.Projects.Contains(project)
            ? ShowUnsource(new ExplorerUnsourceAsk(ask.All, ask.Selected, ask.Projects, project, 0, 0), Folder) : Task.CompletedTask;

    private async Task ShowUnsource(ExplorerUnsourceAsk ask, string? folder)
    {
        var use = await Busy(() => _s.Projects!.UseOf(ask.Sources));
        if (Folder != folder) return;
        if (use is not { } n)
        {
            Say(T("explorer.unsource.none"), error: true);
            return;
        }
        CancelQuestions();
        AskingUnsource = ask with { Artifacts = n.Artifacts, Notes = n.Notes };
        Notify();
    }

    public async Task ConfirmUnsource(bool yes)
    {
        var ask = AskingUnsource;
        if (ask is null) return;
        AskingUnsource = null;
        Notify();
        if (!yes) return;
        var results = await Busy(() => _s.Projects!.Cancel(ask.Sources));
        int done = results.Count(r => r.Code is null);
        var text = new List<string>();
        if (done > 0) text.Add(string.Format(CultureInfo.CurrentCulture, T("projects.unsource.done"), done));
        foreach (var r in results.Where(r => r.Still.Count > 0).DistinctBy(r => r.Path).Take(3))
            text.Add(string.Format(CultureInfo.CurrentCulture, T("projects.unsource.still"), Path.GetFileName(r.Path), string.Join("、", r.Still)));
        var why = results.Where(r => r.Code is not null)
            .Select(r => Path.GetFileName(r.Path) + "：" + string.Format(CultureInfo.CurrentCulture, ProjectError(r.Code!), r.Detail)).ToList();
        if (why.Count > 0) text.Add(string.Format(CultureInfo.CurrentCulture, T("explorer.error.some"), why.Count, string.Join("；", why.Take(3))));
        if (done > 0 && why.Count == 0) Finished++;
        Say(string.Join(" ", text), error: why.Count > 0);
        Did?.Invoke();
    }
}
