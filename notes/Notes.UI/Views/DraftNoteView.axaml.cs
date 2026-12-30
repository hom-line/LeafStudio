using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Notes.UI.Views;

/// <summary>S6.83l (K11 A): the new note; the caret is in its text as soon as it shows.</summary>
public partial class DraftNoteView : UserControl
{
    private bool _leafBuilt;
    private DraftNoteViewModel? _shown;

    public DraftNoteView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_leafBuilt) return;
        var prefs = NotesScreenLeaf.Prefs(this);
        NotesScreenLeaf.Back(DraftBackHost, NotesNames.DraftPrefix, prefs, "BackCommand");
        NotesScreenLeaf.Add(DraftToolsHost, LeafButtonKind.Secondary, NotesNames.DraftHandwrite, "draft.handwrite", "pen", prefs,
            "HandwriteCommand", "IsNoteKind", tipKey: "draft.handwrite.tip");
        _leafBuilt = true;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is DraftNoteViewModel vm && vm != _shown)
        {
            _shown = vm;
            Dispatcher.UIThread.Post(() => FocusText(), DispatcherPriority.Input);
        }
        else if (DataContext is null) _shown = null;
    }

    /// <summary>The caret goes to the text (K11 A: typing starts at once).</summary>
    public bool FocusText()
    {
        if (!IsEffectivelyVisible) { Dispatcher.UIThread.Post(() => { if (IsEffectivelyVisible) FocusText(); }, DispatcherPriority.Background); return false; }
        var box = DraftBody.GetVisualDescendants().OfType<WikiLinkTextBox>().FirstOrDefault();
        return box?.Focus() == true;
    }
}
