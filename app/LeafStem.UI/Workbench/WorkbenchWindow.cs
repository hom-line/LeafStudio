using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.64 (G7 A): the second window. It only has a 工作台, with its own folder and tabs. Closing it asks about what is not saved there;
/// the main window closes it after asking about both.</summary>
public sealed class WorkbenchWindow : Window
{
    public const string WindowName = "WorkbenchWindow";

    private readonly UiPrefs? _prefs;
    private readonly Action<Window> _dress;
    private bool _approved, _asking;

    public WorkbenchWindow(WorkbenchViewModel vm, UiPrefs? prefs, bool english, Action<Window> dress)
    {
        (Vm, _prefs, _dress) = (vm, prefs, dress);
        Name = WindowName;
        Width = 1100;
        Height = 720;
        MinWidth = 520;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        this[!BackgroundProperty] = Leaf.Res("Page");
        Rebuild(english);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Closing += OnClosing;
        Closed += (_, _) => Vm.Dispose();
    }

    public WorkbenchViewModel Vm { get; }
    public WorkbenchPage Page => (WorkbenchPage)Content!;

    /// <summary>The language was changed: the page is made again; the folder and the tabs stay.</summary>
    public void Rebuild(bool english)
    {
        Title = Vm.T("workbench.window.title");
        Content = new WorkbenchPage(Vm, _prefs, english);
        Styles.Clear();          // what keeps left to right is put there again for the new language
        _dress(this);
    }

    /// <summary>The main window has asked already.</summary>
    public void CloseNow()
    {
        _approved = true;
        Close();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        // 快速開檔 is the main window's in the main window, and this window's here
        if (e is { Key: Key.P, KeyModifiers: KeyModifiers.Control } && Vm.Asking is null)
        {
            e.Handled = true;
            Page.OpenQuick();
        }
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
                _approved = false;
            }
        }
    }
}
