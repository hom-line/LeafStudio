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
        SizeChanged += (_, e) =>
        {
            PlaceSidePanel(e.NewSize.Width);
            if (_historyPanel is { } h) h.Width = Math.Min(460, Math.Max(280, e.NewSize.Width));          // LN4: never wider than the page
        };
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
            "EditInkCommand", "ShowInkButton", "detail.edit_ink.tip");
        // LN2: a Markdown note
        NotesScreenLeaf.Add(DetailToolsHost, LeafButtonKind.Secondary, NotesNames.MdWorkbench, "md.workbench", "workbench", prefs,
            "OpenInWorkbenchCommand", "CanOpenInWorkbench", "md.workbench.tip");
        NotesScreenLeaf.Add(DetailToolsHost, LeafButtonKind.Secondary, NotesNames.MdDelete, "md.delete", "delete", prefs,
            "DeleteMdCommand", "ShowMdTools", "md.delete.tip");
        NotesScreenLeaf.Add(DetailToolsHost, LeafButtonKind.Secondary, NotesNames.MdTemplate, "md.template", "add-file", prefs,
            "InsertTemplateCommand", "ShowMdEditTools", "md.template.tip");
        // LN4 (H3, H5 A): 版本歷史 and 復原 after a version was put back
        NotesScreenLeaf.Add(DetailToolsHost, LeafButtonKind.Secondary, ToolsNames.HistoryOpen, "md.history", "history", prefs,
            "OpenHistoryCommand", "ShowMdHistory", "md.history.tip");
        NotesScreenLeaf.Add(DetailToolsHost, LeafButtonKind.Secondary, ToolsNames.HistoryUndo, "history.undo", "undo", prefs,
            "UndoHistoryCommand", "HasHistoryUndo", "history.undo.tip");
        var mode = NotesScreenLeaf.Add(DetailToolsHost, LeafButtonKind.Secondary, NotesNames.MdMode, "md.mode.reading", "page-ocr", prefs,
            "ToggleMdModeCommand", "ShowMdEditTools", "md.mode.tip");
        _modeButton = mode;
        NotesScreenLeaf.Add(DetailToolsHost, LeafButtonKind.Secondary, NotesNames.ShowInGraph, "detail.graph", "graph", prefs,
            "ShowInGraphCommand", "IsViewing", "detail.graph.tip");
        NotesScreenLeaf.Add(DetailToolsHost, LeafButtonKind.Secondary, NotesNames.CancelEdit, "detail.cancel", "close", prefs,
            "CancelEditCommand", "IsEditing");
        NotesScreenLeaf.Add(DetailToolsHost, LeafButtonKind.Primary, NotesNames.SaveNote, "detail.save", "save", prefs,
            "SaveCommand", "IsEditing");
        var history = _historyPanel = new HistoryPanel { Width = Math.Min(460, Math.Max(280, Bounds.Width > 0 ? Bounds.Width : 460)), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, ZIndex = 10 };
        history.Bind(DataContextProperty, new Avalonia.Data.Binding(nameof(ViewModels.NoteDetailViewModel.History)));
        // the page's own context (the panel's is the history): hidden until 版本歷史 is open, never an empty cover
        history.IsVisible = false;
        history.Bind(IsVisibleProperty, new Avalonia.Data.Binding("DataContext." + nameof(ViewModels.NoteDetailViewModel.IsHistoryOpen)) { Source = this, FallbackValue = false, TargetNullValue = false });
        Grid.SetRow(history, 1);
        ((Grid)Content!).Children.Add(history);
        _leafBuilt = true;
    }

    private Control? _inkHost;
    private HistoryPanel? _historyPanel;
    private LeafButton? _modeButton;

    /// <summary>S4.6a: the handwriting editor covers the note page while it is open.</summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is ViewModels.NoteDetailViewModel vm)
        {
            if (_modeButton is { } b) NotesScreenLeaf.Rekey(b, vm.PreviewButtonKey, vm.Language);
            vm.PropertyChanged -= OnVmProperty;
            vm.PropertyChanged += OnVmProperty;
            ShowInk(vm.InkEditor);
        }
    }

    private void OnVmProperty(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModels.NoteDetailViewModel.InkEditor) && sender is ViewModels.NoteDetailViewModel vm) ShowInk(vm.InkEditor);
        if (e.PropertyName == nameof(ViewModels.NoteDetailViewModel.PreviewButtonKey) && sender is ViewModels.NoteDetailViewModel v && _modeButton is { } b)
            NotesScreenLeaf.Rekey(b, v.PreviewButtonKey, v.Language);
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
