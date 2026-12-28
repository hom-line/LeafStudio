namespace LeafStem.UI.Workbench;

/// <summary>S6.64: two columns side by side (Ctrl+\). The one that is written in shows <see cref="Active"/>; the other shows <see cref="Other"/>,
/// which may be the same tab: then both show the same text, and what is typed in one is in the other.</summary>
public sealed partial class WorkbenchViewModel
{
    /// <summary>The tab of the other column; null: one column.</summary>
    public DocumentTab? Other { get; private set; }
    /// <summary>The column that is written in is the right one.</summary>
    public bool RightActive { get; private set; }
    /// <summary>Where the reader is in the other column.</summary>
    public TabPlace OtherPlace { get; } = new();
    /// <summary>How often the columns changed places.</summary>
    public int Swaps { get; private set; }

    public bool CanSplit => Other is not null || Active is { Document: not null };

    /// <summary>Its colours are wanted: it is shown in one of the columns.</summary>
    private bool Shown(DocumentTab tab) => ReferenceEquals(tab, Active) || ReferenceEquals(tab, Other);

    /// <summary>Two columns, both with the file that is shown, and the right one is written in; or one column again, with the file that was written in.</summary>
    public void SwitchColumns()
    {
        if (Other is not null) (Other, RightActive) = (null, false);
        else if (Active is { Document: not null } tab)
        {
            OtherPlace.Take(tab.Place);
            (Other, RightActive) = (tab, true);
        }
        else return;
        Raise(WorkbenchChange.Columns);
    }

    /// <summary>The other column becomes the one that is written in. The page keeps where both views are first.</summary>
    public void OtherColumn()
    {
        if (Other is not { } other || Active is not { } active) return;
        var was = active.Place.Copy();
        other.Place.Take(OtherPlace);
        OtherPlace.Take(was);
        Other = active;
        RightActive = !RightActive;
        Swaps++;
        _tabs.Select(other);
        Raise(WorkbenchChange.Columns);
        Raise(WorkbenchChange.Tabs);
        Raise(WorkbenchChange.Document);
        _ = CheckFiles();
    }

    /// <summary>A tab was closed: the other column shows the file that is written in, or there is one column again.</summary>
    private void Gone(DocumentTab tab)
    {
        if (Other is null) return;
        if (ReferenceEquals(Other, tab))
        {
            Other = Active;
            if (Active is not null) OtherPlace.Take(Active.Place);
        }
        if (Other is null || Tabs.Count == 0) (Other, RightActive) = (null, false);
        Raise(WorkbenchChange.Columns);
    }
}
