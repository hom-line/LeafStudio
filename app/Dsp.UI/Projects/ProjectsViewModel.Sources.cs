extern alias leafcore;

using System.Globalization;
using leafcore::Leaf.Artifacts;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.24 (N2-N4 A, ADR-0041): 取消登記 under the sources list.</summary>
public sealed partial class ProjectsViewModel
{
    /// <summary>The source asked about (null: no question open).</summary>
    public SourceRow? AskingCancelSource { get; private set; }
    public string CancelSourceText { get; private set; } = "";

    public Task AskCancelSource(SourceRow? row) => Working(async () =>
    {
        if (_service is not { } s) return;
        if (row is null)
        {
            await Say("projects.unsource.need");
            return;
        }
        var project = Project?.Id;
        var use = await Call(() => s.FileOps.UseOf([row.Source.Id]));
        if (use is null || Project?.Id != project) return;
        ClearExtractAsk();
        AskingCancelSource = row;
        CancelSourceText = string.Format(CultureInfo.CurrentCulture, _t("projects.unsource.ask"), row.Source.RelativePath, use.Artifacts, use.Notes);
        Notify();
    });

    public Task ConfirmCancelSource(bool yes) => Working(async () =>
    {
        if (_service is not { } s || AskingCancelSource is not { } row) return;
        AskingCancelSource = null;
        Notify();
        if (!yes) return;
        string path = Path.Combine(row.RootPath, row.Source.RelativePath);
        var done = await Call(() => s.FileOps.CancelSource(row.Source.Id));
        if (done is null) return;
        var still = await Task.Run(() => s.FileOps.SourceProjects(path));
        await Refresh();
        SetMessage(string.Format(CultureInfo.CurrentCulture, _t("projects.unsource.done"), 1) + (still.Count == 0 ? ""
            : " " + string.Format(CultureInfo.CurrentCulture, _t("projects.unsource.still"), Path.GetFileName(path), string.Join("、", still))));
        Notify();
    });

    /// <summary>The note's 開啟來源 (N2 A): a source that was cancelled may have been moved since.</summary>
    private void LaunchSource(string path)
    {
        if (File.Exists(path)) Launch(path);
        else
        {
            SetMessage(string.Format(CultureInfo.CurrentCulture, _t("projects.prov.missing"), Path.GetFileName(path)));
            Notify();
        }
    }
}
