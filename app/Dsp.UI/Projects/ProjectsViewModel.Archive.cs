extern alias leafcore;

using System.Globalization;
using leafcore::Leaf.Registry;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.25 (C3, C4 A; ADR-0042): an archived project can only be looked at; archiving one whose tasks have not all
/// ended asks first. The registry refuses the changes itself: the page only greys out what it would refuse.</summary>
public sealed partial class ProjectsViewModel
{
    /// <summary>The project the open question is about (null: no question).</summary>
    public ProjectInfo? AskingArchive { get; private set; }
    public string ArchiveText { get; private set; } = "";

    /// <summary>The open project, or one above it, is archived.</summary>
    public bool ProjectArchived
    {
        get
        {
            var at = Project;
            for (int n = 0; at is not null && n < Rows.Count + 1; n++)
            {
                if (at.Archived) return true;
                at = at.ParentId is { } parent ? Rows.FirstOrDefault(r => r.Project?.Id == parent)?.Project : null;
            }
            return false;
        }
    }

    /// <summary>取消封存 at once; 封存 after the 未儲存 question of the open note and, when tasks have not ended, one more.</summary>
    public Task ToggleArchive()
    {
        if (Project is not { } p) return Say("projects.need.project");
        if (p.Archived) return Act(s => s.Unarchive(p.Id, p.Revision), "projects.done.unarchive");
        if (NoteDirty) Tab = 2;          // the question is in the note editor
        return Guarded(async () =>
        {
            if (_service is not { } s) return;
            int open = 0;
            var counted = await Call(() => s.Workflows.OpenTasks(p.Id) is var r && r.Ok
                ? leafcore::Leaf.Contracts.Result<object>.Success(open = r.Value) : leafcore::Leaf.Contracts.Result<object>.Fail(r.Failure!));
            if (counted is null || Project?.Id != p.Id)
            {
                Notify();
                return;
            }
            if (open == 0)
            {
                await ArchiveNow(p);
                return;
            }
            AskingArchive = p;
            ArchiveText = string.Format(CultureInfo.CurrentCulture, _t("projects.archive.ask"), open);
            Notify();
        });
    }

    public async Task ConfirmArchive(bool yes)
    {
        if (AskingArchive is not { } p) return;
        AskingArchive = null;
        Notify();
        if (yes) await Guarded(() => ArchiveNow(p));
    }

    private Task ArchiveNow(ProjectInfo p) => Act(s => s.Archive(p.Id, p.Revision), "projects.done.archive");
}
