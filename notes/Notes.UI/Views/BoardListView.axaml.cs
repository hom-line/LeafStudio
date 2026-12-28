using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Notes.UI.Views;

public partial class BoardListView : UserControl
{
    private bool _leafBuilt;
    public BoardListView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_leafBuilt) return;
        NotesScreenLeaf.Add(NewBoardHost, LeafButtonKind.Primary, NotesNames.NewBoard, "boards.new", "board",
            NotesScreenLeaf.Prefs(this), "NewCommand");
        _leafBuilt = true;
    }
}
