using Leaf.Agents;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tasks;

namespace Leaf.Workspace;

/// <summary>One project in the tree, with how deep it is (0 = at the top of its workspace).</summary>
public sealed record ProjectRow(ProjectInfo Project, int Depth);

/// <summary>A workspace and the projects the local person can see in it, parents before children.</summary>
public sealed record WorkspaceTree(WorkspaceInfo Workspace, IReadOnlyList<ProjectRow> Projects);

/// <summary>One entry of a folder listing. <see cref="RelativePath"/> is from the project folder, as "a\b".</summary>
public sealed record FileEntry(string Name, string RelativePath, bool IsFolder, long Length, DateTimeOffset Modified);

/// <summary>What is in one folder of a project folder. Links (junctions, symbolic links) are left out and counted in
/// <see cref="LinksHidden"/>; more than <see cref="WorkspaceService.MaxEntries"/> entries is cut off.</summary>
public sealed record FolderListing(RootInfo Root, string RelativePath, IReadOnlyList<FileEntry> Entries, int LinksHidden, bool Truncated);

/// <summary>The latest version of each registered file of a project.</summary>
public sealed record SourceRow(SourceInfo Source, string RootPath);

/// <summary>What the task panel shows when a task is opened (W7 A): straight from the task store, nothing worked out.</summary>
public sealed record TaskDetail(TaskInfo Task, IReadOnlyList<StepInfo> Steps, IReadOnlyList<AttemptInfo> Attempts,
    IReadOnlyList<TaskEvent> Events, IReadOnlyList<ArtifactId> Outputs);

/// <summary>A project's middle column (W8 A): its folders, the latest version of its sources, the latest version of
/// each artifact, and its block notes. <see cref="Cancelled"/>: every version of the sources that were cancelled (S6.24).</summary>
public sealed record ProjectContent(ProjectOverview Overview, IReadOnlyList<RootInfo> Roots, IReadOnlyList<SourceRow> Sources,
    IReadOnlyList<ArtifactInfo> Artifacts, IReadOnlyList<NoteInfo> Notes, IReadOnlyList<SourceInfo> Cancelled)
{
    /// <summary>S6.83w (P3 A): folders from another computer with no folder here yet (還沒連結的資料夾).</summary>
    public IReadOnlyList<UnlinkedRootInfo> Unlinked { get; init; } = [];
}

/// <summary>S6.15 (K8 A, 開啟證據): the task that made an artifact, its state now, and when it was a workflow node, the
/// run, the node and its QA report.</summary>
public sealed record ArtifactOrigin(ArtifactId Artifact, TaskId Task, TaskState State, RunId? Run, string? Node, ArtifactId? Qa);

/// <summary>A project's right column (W7 A): its tasks (newest first), its workflow runs and their handoffs.</summary>
public sealed record ProjectWork(IReadOnlyList<TaskInfo> Tasks, IReadOnlyList<RunInfo> Runs, IReadOnlyList<HandoffInfo> Handoffs);
