namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>S6.83h check (the user saw 「這一頁不能用 F2」): the standard keys that reach the window without passing the list (the
/// keyboard focus was lost, for example to a pane drawn again) still do what they do in the list.</summary>
public sealed partial class ExplorerPage : IStandardKeys
{
    public bool Can(StandardKey key) => key is not StandardKey.Close;

    public string? Press(StandardKey key)
    {
        switch (key)
        {
            case StandardKey.SelectAll: _vm.SelectAll(); break;
            case StandardKey.Copy: _vm.Copy(); break;
            case StandardKey.Cut: _vm.Cut(); break;
            case StandardKey.Paste: _ = _vm.Paste(); break;
            case StandardKey.Undo: _ = _vm.Undo(); break;
            case StandardKey.Redo: _ = _vm.Redo(); break;
            case StandardKey.Delete: _vm.AskDelete(); break;
            case StandardKey.Rename: _vm.StartRename(); break;
            case StandardKey.Refresh: _ = _vm.Refresh(); break;
            case StandardKey.Find: _search.Focus(); _search.SelectAll(); break;
            case StandardKey.Cancel: _vm.Escape(); break;
        }
        return null;
    }
}
