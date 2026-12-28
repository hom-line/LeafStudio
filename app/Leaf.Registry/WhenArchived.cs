namespace Leaf.Registry;

/// <summary>S6.25 (C3, C4 A; ADR-0042): whether a change is still allowed in an archived project (or one below it).</summary>
internal enum WhenArchived
{
    /// <summary>PROJECT_ARCHIVED: the normal case.</summary>
    Refuse,
    /// <summary>Only for a service worker that holds a live lease on a task of the project: it finishes that task.</summary>
    AllowLeaseHolder,
    /// <summary>Unarchiving, looking at who has access, and cancelling or clearing up what still runs.</summary>
    Allow,
}
