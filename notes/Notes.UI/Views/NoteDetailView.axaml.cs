using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Notes.UI.Views;

public partial class NoteDetailView : UserControl
{
    private bool _leafBuilt;

    public NoteDetailView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => PlaceSidePanel(e.NewSize.Width);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_leafBuilt) return;
        var prefs = NotesScreenLeaf.Prefs(this);
        NotesScreenLeaf.Back(DetailBackHost, NotesNames.DetailPrefix, prefs, "BackCommand");
        NotesScreenLeaf.Add(DetailToolsHost, LeafButtonKind.Secondary, NotesNames.Edit, "detail.edit", "add-text", prefs,
            "EditCommand", "IsViewing", "detail.edit.tip");
        NotesScreenLeaf.Add(DetailToolsHost, LeafButtonKind.Secondary, NotesNames.EditInk, "detail.edit_ink", "pen", prefs,
            "EditInkCommand", "IsViewing", "detail.edit_ink.tip");
        NotesScreenLeaf.Add(DetailToolsHost, LeafButtonKind.Secondary, NotesNames.ShowInGraph, "detail.graph", "graph", prefs,
            "ShowInGraphCommand", "IsViewing", "detail.graph.tip");
        NotesScreenLeaf.Add(DetailToolsHost, LeafButtonKind.Secondary, NotesNames.CancelEdit, "detail.cancel", "close", prefs,
            "CancelEditCommand", "IsEditing");
        NotesScreenLeaf.Add(DetailToolsHost, LeafButtonKind.Primary, NotesNames.SaveNote, "detail.save", "save", prefs,
            "SaveCommand", "IsEditing");
        _leafBuilt = true;
    }

    private Control? _inkHost;

    /// <summary>S4.6a: the handwriting editor covers the note page while it is open.</summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is ViewModels.NoteDetailViewModel vm)
        {
            vm.PropertyChanged -= OnVmProperty;
            vm.PropertyChanged += OnVmProperty;
            ShowInk(vm.InkEditor);
        }
    }

    private void OnVmProperty(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModels.NoteDetailViewModel.InkEditor) && sender is ViewModels.NoteDetailViewModel vm) ShowInk(vm.InkEditor);
    }

    private void ShowInk(ViewModels.InkEditorViewModel? editor)
    {
        var root = (Grid)Content!;
        if (_inkHost is not null) { root.Children.Remove(_inkHost); _inkHost = null; }
        if (editor is null) return;
        var view = new InkEditorView(editor);
        Grid.SetRowSpan(view, 2);
        root.Children.Add(view);
        _inkHost = view;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => view.Focus());
    }

    /// <summary>Phone width (N3): the backlinks / links column goes below the pages or the edit boxes, full width,
    /// so the text boxes keep the whole width.</summary>
    private void PlaceSidePanel(double width)
    {
        bool narrow = width < 600;
        Grid.SetColumn(SidePanel, narrow ? 0 : 1);
        Grid.SetRow(SidePanel, narrow ? 1 : 0);
        SidePanel.Width = narrow ? double.NaN : 260;
        SidePanel.Margin = narrow ? new Avalonia.Thickness(0, 16, 0, 0) : new Avalonia.Thickness(24, 0, 0, 0);
    }
}
