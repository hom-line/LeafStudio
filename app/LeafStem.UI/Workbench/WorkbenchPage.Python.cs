using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.76: Shift+Enter and Ctrl+Shift+Enter in a .py file run in the folder's Python session; the 「Python」 tab shows it.</summary>
public sealed partial class WorkbenchPage
{
    private Button _pyNote = null!;
    private DispatcherTimer? _pyClock;

    /// <summary>P5 A: 執行中 and the time in the status bar while Python runs (it does not stop by itself); a click shows the 「Python」 tab.</summary>
    private void MakePythonNote()
    {
        var text = new TextBlock { [!TextBlock.ForegroundProperty] = Leaf.Res("Accent") };
        _pyNote = new Button { Name = Names.PythonNote, Content = text, Padding = new Thickness(0), MinHeight = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0), IsVisible = false, Margin = new Thickness(20, 0, 0, 0) };
        DockPanel.SetDock(_pyNote, Dock.Right);
        AutomationProperties.SetLiveSetting(_pyNote, AutomationLiveSetting.Polite);
        _pyNote.Click += (_, _) => ShowPythonPanel();
    }

    private void ShowPythonNote()
    {
        if (_vm.PythonSince is not { } since)
        {
            _pyNote.IsVisible = false;
            _pyClock?.Stop();
            return;
        }
        var took = DateTimeOffset.Now - since;
        string said = string.Format(CultureInfo.InvariantCulture, _vm.T("workbench.python.running"), took.ToString(took.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture));
        ((TextBlock)_pyNote.Content!).Text = "Python " + said;
        AutomationProperties.SetName(_pyNote, "Python " + said);
        _pyNote.IsVisible = true;
        if (_pyClock is null)
        {
            _pyClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _pyClock.Tick += (_, _) => ShowPythonNote();
        }
        _pyClock.Start();
    }

    /// <summary>The selection; else the # %% cell of the caret; else its line, and the caret goes to the next line (P1 A).</summary>
    internal async Task RunPythonPart()
    {
        if (_vm.Active is not { Document: { } document } tab) return;
        var (selected, selectedLine) = _code.Selection;
        var (code, first, next) = WorkbenchViewModel.PythonPart(document.Text, _code.Line, selected, selectedLine);
        if (selected.Length == 0 && next != _code.Line && next <= document.LineCount)
            _code.GoTo(document.GetLineByNumber(next).Offset, 0);          // like a notebook: on to the next
        await SayWhy(_vm.RunPython(code, tab.FullPath, first));
    }

    /// <summary>The whole file, as it is in the editor (saved or not).</summary>
    internal async Task RunPythonFile()
    {
        if (_vm.Active is not { Document: { } document } tab) return;
        await SayWhy(_vm.RunPython(document.Text, tab.FullPath, 1));
    }

    private async Task SayWhy(Task<string?> running)
    {
        if (await running is { } why && why is not ("workbench.run.off" or "workbench.python.cancelled")) _vm.Say(_vm.T(why));
    }

    internal void ShowPythonPanel()
    {
        _vm.ShowTerminal(true);
        _vm.ShowPython(true);
        _python.FocusList();
    }

    /// <summary>選擇 Python…: the person picks a python.exe for the folder (P4 A).</summary>
    internal async Task ChoosePython()
    {
        if (_vm.Root is null) return;
        string? file = _vm.Services.PickFile is { } pick ? await pick() : Avalonia.Controls.TopLevel.GetTopLevel(this)?.StorageProvider is { CanOpen: true } system
            ? (await system.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = _vm.T("workbench.python.choose"),
                FileTypeFilter = [new FilePickerFileType(_vm.T("workbench.python.programs")) { Patterns = ["python*.exe"] }],
            })).FirstOrDefault()?.TryGetLocalPath() : null;
        if (file is null) return;
        if (!Path.GetExtension(file).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            _vm.Say(_vm.T("workbench.lsp.notprogram"));
            return;
        }
        await _vm.ChoosePython(file);
    }
}
