using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.82b (K7 A, E2 A, E3 A): the window of 「用 Leaf Studio 快速編輯」 (Leaf Studio.exe --quick-edit &lt;file&gt;): the 工作台's
/// page with that one file (its folder opened, since the 工作台 writes only inside an open folder), ready to edit when it is text (Ctrl+S keeps a version first, Ctrl+F, F5 for .py with the 工作台's
/// rules), else shown by the 工作台's viewers. 「在 Leaf 工作台打開」 opens the whole Leaf with it. Closing asks about what is not saved.</summary>
public sealed class QuickEditWindow : Window
{
    public const string WindowName = "QuickEditWindow", OpenFullName = "QuickOpenFull", PathName = "QuickPath";

    private readonly Action<string>? _openFull;
    private readonly string? _windows;
    private bool _approved, _asking;

    public QuickEditWindow(WorkbenchViewModel vm, string file, UiPrefs? prefs, bool english, Action<Window> dress, Action<string>? openFull, string? windowsFolder = null)
    {
        (Vm, File, _openFull, _windows) = (vm, Path.GetFullPath(file), openFull, windowsFolder);
        Name = WindowName;
        Width = 920;
        Height = 640;
        MinWidth = 480;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        this[!BackgroundProperty] = Leaf.Res("Page");
        Title = string.Format(System.Globalization.CultureInfo.InvariantCulture, vm.T("quick.title"), Path.GetFileName(File));
        Page = new WorkbenchPage(vm, prefs, english);
        var path = new SelectableTextBlock { Name = PathName, Text = File, FontSize = LeafMetrics.Small, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        path[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        var bar = new DockPanel { Margin = new Thickness(12, 6), LastChildFill = true };
        if (openFull is not null)
        {
            var full = new LeafButton(LeafButtonKind.Secondary, vm.T("quick.full"), "open", prefs, english) { Name = OpenFullName };
            full.Click += (_, _) => _ = OpenFull();
            DockPanel.SetDock(full, Dock.Right);
            bar.Children.Add(full);
        }
        bar.Children.Add(path);
        DockPanel.SetDock(bar, Dock.Top);
        Content = new DockPanel { Children = { bar, Page } };
        dress(this);
        Opened += async (_, _) => await Open();
        Closing += OnClosing;
        Closed += (_, _) => Vm.Dispose();
    }

    public WorkbenchViewModel Vm { get; }
    public WorkbenchPage Page { get; }
    public string File { get; }

    /// <summary>The file is open (and, when it is text, editing); the self-test waits for it.</summary>
    public Task Ready => _ready.Task;

    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task Open()
    {
        try
        {
            // the 工作台 writes only inside an open folder: the file's own folder is opened first (its rules about .git, links ... hold);
            // never a whole drive or Windows' own folder (Copilot review): such a file is only shown
            if (FolderToOpen(File, _windows) is { } folder) await Vm.OpenFolder(folder);
            if (Directory.Exists(File)) return;          // a folder given: it is shown as the folder (nothing to edit)
            await Vm.OpenFile(File);
            if (Vm.Active is { } tab && Vm.EditProblem(tab) is null) await Vm.SetEditing(tab, true);
        }
        finally
        {
            _ready.TrySetResult();
        }
    }

    /// <summary>The folder 快速編輯 opens for <paramref name="file"/>: its own folder; a folder given is itself; null for a file that is not
    /// there, a whole drive, or Windows' own folder <paramref name="windows"/> (the shell gives it) and what is in it (then the file
    /// is only shown, not edited).</summary>
    public static string? FolderToOpen(string file, string? windows = null)
    {
        string full = Path.GetFullPath(file);
        string? folder = Directory.Exists(full) ? full : System.IO.File.Exists(full) ? Path.GetDirectoryName(full) : null;
        if (folder is null || !Directory.Exists(folder)) return null;
        folder = Path.TrimEndingDirectorySeparator(folder);
        if (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetPathRoot(folder) ?? ""), folder, StringComparison.OrdinalIgnoreCase)) return null;
        if (!string.IsNullOrEmpty(windows))
        {
            string w = Path.TrimEndingDirectorySeparator(Path.GetFullPath(windows));
            if (folder.Equals(w, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(w + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        }
        return folder;
    }

    /// <summary>「在 Leaf 工作台打開」: what is not saved is asked about first; then the whole Leaf opens the file and this window closes.</summary>
    public async Task OpenFull()
    {
        if (_openFull is null || _asking) return;
        if (Vm.HasUnsaved && !await Vm.MayLeave()) return;
        _openFull(File);
        _approved = true;
        Close();
    }

    /// <summary>The self-test's end: closes without asking.</summary>
    public void CloseWithoutAsking()
    {
        _approved = true;
        Close();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_approved || !Vm.HasUnsaved) return;
        e.Cancel = true;
        if (_asking) return;
        _asking = true;
        _ = Ask();

        async Task Ask()
        {
            try
            {
                if (!await Vm.MayLeave() || !IsVisible) return;
                _approved = true;
                Close();
            }
            finally
            {
                _asking = false;
            }
        }
    }
}
