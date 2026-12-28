extern alias leafcore;

using DuplexScanPDF.Shell.UI.Design;
using leafcore::Leaf.Agents;
using leafcore::Leaf.Contracts;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.32 (N2 A): the picture of a task, a run, a node and a file operation.</summary>
public static class WorkStatus
{
    /// <summary>TASK-04: failed, cancelled, waiting for review and completed each have their own picture (and words).</summary>
    public static LeafStatus Of(TaskState s) => s switch
    {
        TaskState.Completed => LeafStatus.Done,
        TaskState.Failed => LeafStatus.Failed,
        TaskState.Cancelled or TaskState.CancelRequested => LeafStatus.Cancelled,
        TaskState.NeedsReview => LeafStatus.Review,
        TaskState.Running or TaskState.Verifying => LeafStatus.Working,
        TaskState.Superseded => LeafStatus.Superseded,
        TaskState.Blocked => LeafStatus.Blocked,
        TaskState.WaitingPermission or TaskState.WaitingResource or TaskState.Paused => LeafStatus.Waiting,
        _ => LeafStatus.Idle,
    };

    /// <summary>A run is 進行中 until its last node ends, also while nobody works on it: it turns only while a node runs.</summary>
    public static LeafStatus Of(RunInfo r) => r.State switch
    {
        "completed" => LeafStatus.Done,
        "failed" => LeafStatus.Failed,
        "cancelled" => LeafStatus.Cancelled,
        "blocked" => LeafStatus.Blocked,
        "waiting_review" => LeafStatus.Review,
        _ => r.Nodes.Any(n => n.Status == "running") ? LeafStatus.Working : LeafStatus.Waiting,
    };

    public static LeafStatus Node(string status) => status switch
    {
        "done" => LeafStatus.Done,
        "failed" => LeafStatus.Failed,
        "cancelled" => LeafStatus.Cancelled,
        "review" => LeafStatus.Review,
        "running" => LeafStatus.Working,
        "qa_missing" or "stale" => LeafStatus.Blocked,
        _ => LeafStatus.Idle,
    };

    public static LeafStatus Operation(string result) => result switch { "ok" => LeafStatus.Done, "skipped" => LeafStatus.Cancelled, _ => LeafStatus.Failed };
}
