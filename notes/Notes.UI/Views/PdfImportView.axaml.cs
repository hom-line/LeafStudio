using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Notes.UI.Views;

public partial class PdfImportView : UserControl
{
    private bool _leafBuilt;
    public PdfImportView()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape || DataContext is not PdfImportViewModel vm) return;
            vm.CancelCommand.Execute(null);
            e.Handled = true;
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_leafBuilt) return;
        var prefs = NotesScreenLeaf.Prefs(this);
        NotesScreenLeaf.Back(ImportBackHost, NotesNames.ImportPrefix, prefs, "CancelCommand");
        var add = NotesScreenLeaf.Add(ImportToolsHost, LeafButtonKind.Secondary, "AddFolderButton", "import.add_folder", "open", prefs);
        add.Click += AddFolder_Click;
        var browse = NotesScreenLeaf.Add(ImportToolsHost, LeafButtonKind.Secondary, "BrowseButton", "import.browse", "import-pdf", prefs,
            tipKey: "import.browse.tip");
        browse.Click += Browse_Click;
        NotesScreenLeaf.Add(ImportCancelHost, LeafButtonKind.Secondary, NotesNames.ImportCancel, "import.cancel", "close", prefs,
            "CancelCommand");
        NotesScreenLeaf.Add(ImportActionHost, LeafButtonKind.Primary, NotesNames.ImportNote, "import.create", "add-note", prefs,
            "ImportCommand");
        _leafBuilt = true;
    }

    private async void AddFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PdfImportViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } sp) return;
        var current = ViewContinuation.Capture(this, () => DataContext);
        var picked = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = NotesText.Get(vm.Language, "import.folder_picker"), AllowMultiple = false });
        if (!current()) return;
        string? path = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        if (path is null) return;
        vm.AddFolder(path);
    }

    private async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PdfImportViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } sp) return;
        var current = ViewContinuation.Capture(this, () => DataContext);
        var picked = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = NotesText.Get(vm.Language, "import.file_picker"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"] }],
        });
        if (!current()) return;
        string? path = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        if (path is not null) await vm.AddFileAsync(path);
    }
}
