using Avalonia.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;

namespace DuplexScanPDF.Notes.UI;

/// <summary>S4.0: the notes centre as one page of the DuplexScanPDF shell (same view and view model as the
/// stand-alone DuplexScanPDF.Notes.exe, whose App is unchanged). The caller owns the view model and disposes it.</summary>
public static class NotesModule
{
    /// <summary>Styles the notes screens need; the host application adds this next to its FluentTheme.</summary>
    public static readonly Uri StylesUri = new("avares://DuplexScanPDF.Notes.UI/Styles/NotesStyles.axaml");

    public static (Control View, AllNotesViewModel ViewModel) Create(NotesEnvironment env)
    {
        var vm = new AllNotesViewModel(env);
        return (new MainView { DataContext = vm }, vm);
    }
}
