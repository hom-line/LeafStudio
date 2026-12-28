using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Notes.UI.Views;

public partial class CanvasView : UserControl
{
    private bool _leafBuilt;
    private readonly List<LeafButton> _alignWays = [];
    private MainView? _main;
    private StackPanel? _alignPanel;
    public CanvasView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => SyncAlignCommands();
        KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape || DataContext is not CanvasViewModel vm) return;
            if (vm.AskLeave) vm.StayCommand.Execute(null);
            else if (vm.IsNotePickerOpen) vm.IsNotePickerOpen = false;
            else if (vm.IsPdfPickerOpen) vm.IsPdfPickerOpen = false;
            else return;
            e.Handled = true;
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _main = this.GetVisualAncestors().OfType<MainView>().FirstOrDefault();
        if (_main is not null) { _main.LanguageChanged -= RelabelAlign; _main.LanguageChanged += RelabelAlign; }
        if (_leafBuilt) return;
        var prefs = NotesScreenLeaf.Prefs(this);
        NotesScreenLeaf.Back(CanvasBackHost, NotesNames.CanvasPrefix, prefs, "BackCommand");
        AddTool(NotesNames.Undo, "canvas.tool.undo", "undo", "UndoCommand", "canvas.tip.undo");
        AddTool(NotesNames.Redo, "canvas.tool.redo", "redo", "RedoCommand", "canvas.tip.redo");
        AddTool(NotesNames.AddText, "canvas.tool.add_text", "add-text", "AddTextCommand");
        AddTool(NotesNames.AddNote, "canvas.tool.add_note", "add-note", "OpenNotePickerCommand");
        AddTool(NotesNames.AddPage, "canvas.tool.add_page", "add-page", "OpenPdfPickerCommand");
        var image = AddTool(NotesNames.AddImage, "canvas.tool.add_image", "picture", null,
            "canvas.tip.add_image");
        image.Click += AddImage_Click;
        AddTool(NotesNames.Group, "canvas.tool.group", "group", "GroupCommand", "canvas.tip.group");
        AddTool(NotesNames.Connect, "canvas.tool.connect", "connect", "ConnectCommand", "canvas.tip.connect");
        AddTool(NotesNames.Delete, "canvas.tool.delete", "delete", "DeleteCommand", "canvas.tip.delete");
        var align = AddTool(NotesNames.Align, "canvas.tool.align", "align", null);
        var alignWays = new StackPanel { Spacing = 4, Margin = new Thickness(4) };
        _alignPanel = alignWays;
        foreach (var (way, key) in new[] { ("Left", "canvas.align.left"), ("Top", "canvas.align.top"), ("CenterX", "canvas.align.center_x"), ("CenterY", "canvas.align.center_y") })
        {
            string lang = NotesScreenLeaf.Lang(prefs);
            var option = NotesScreenLeaf.Keyed(new LeafButton(LeafButtonKind.Secondary, NotesText.Get(lang, key), "align", prefs,
                english: DuplexScanPDF.Dsp.ShellText.EnglishBase(lang))
            { Name = NotesNames.AlignPrefix + way, CommandParameter = way }, key, lang);
            _alignWays.Add(option);
            alignWays.Children.Add(option);
        }
        var alignmentMenu = new Flyout
        {
            Content = alignWays, Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = LeafMenuFlyout.KeepInsideWindow,
        };
        alignWays.KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape) return;
            alignmentMenu.Hide();
            align.Focus();
            e.Handled = true;
        };
        align.Flyout = alignmentMenu;
        NotesScreenLeaf.Add(CanvasActionsHost, LeafButtonKind.Primary, NotesNames.SaveBoard, "canvas.save", "save", prefs,
            "SaveCommand", "!IsReadOnly", "canvas.tip.save");
        NotesScreenLeaf.Add(CanvasActionsHost, LeafButtonKind.Icon, NotesNames.ExportCanvas, "canvas.export", "export", prefs,
            "ExportCommand", "!IsReadOnly", "canvas.tip.export");
        _leafBuilt = true;
        SyncAlignCommands();

        LeafButton AddTool(string name, string key, string glyph, string? command, string? tip = null) =>
            NotesScreenLeaf.Add(CanvasToolsHost, LeafButtonKind.Icon, name, key, glyph, prefs, command, tipKey: tip ?? key);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_main is not null) _main.LanguageChanged -= RelabelAlign;
        _main = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void RelabelAlign(string lang)
    {
        if (_alignPanel is not null) NotesScreenLeaf.Relabel(_alignPanel, lang);
    }

    private void SyncAlignCommands()
    {
        foreach (var button in _alignWays) button.Command = (DataContext as CanvasViewModel)?.AlignCommand;
    }

    /// <summary>Picks a PNG / JPEG; the view model reads it in the background and copies it into the board.</summary>
    private async void AddImage_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CanvasViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var current = ViewContinuation.Capture(this, () => DataContext);
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = NotesText.Get(vm.Language, "canvas.image_picker"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(NotesText.Get(vm.Language, "canvas.image_filter")) { Patterns = ["*.png", "*.jpg", "*.jpeg"] }],
        });
        if (current() && files.Count == 1 && files[0].TryGetLocalPath() is { } path) await vm.AddImageFileAsync(path);
    }
}
