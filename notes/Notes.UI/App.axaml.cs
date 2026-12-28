using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Notes.UI;

public partial class App : Application
{
    /// <summary>Set by the head (desktop / tests) before the app starts.</summary>
    public static NotesEnvironment Environment { get; set; } = NotesEnvironment.Default();

    /// <summary>S4.10 R5 (D140 A): the shell's settings file, read only (theme, animations, text labels); null keeps the
    /// defaults (follow Windows). Set by the head; the notes app never writes it.</summary>
    public static ShellSettings? ShellSettings { get; set; }
    /// <summary>Windows' "animation effects" switch is off (set by the head).</summary>
    public static Func<bool> ReducedMotion { get; set; } = () => false;
    /// <summary>The interface preferences the window uses (tests read them).</summary>
    public static UiPrefs? Prefs { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        // the same Leaf brushes and Fluent accent as the shell
        LeafColors.ApplyTo(Resources);
    }

    /// <summary>Reads the shell's choices (read only) and follows its theme (T92).</summary>
    public UiPrefs ReadPrefs()
    {
        var prefs = Prefs = new UiPrefs(ShellSettings, ReducedMotion);
        RequestedThemeVariant = prefs.ThemeVariant;
        LeafType.ApplyTo(Resources, prefs.LargeText);
        return prefs;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var vm = new AllNotesViewModel(Environment);
        var prefs = ReadPrefs();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new Window
            {
                Title = System.Environment.GetEnvironmentVariable("LEAF_TEST_TITLE") is { Length: > 0 } test          // S6.83i (I4 A): a test's window says so
                    ? test + " · " + NotesText.Get(prefs.Language, "app.title") : NotesText.Get(prefs.Language, "app.title"),
                Width = 1100, Height = 760, MinWidth = 360, MinHeight = 480,
                Content = new MainView { DataContext = vm, Prefs = prefs },
            };
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single)
        {
            single.MainView = new MainView { DataContext = vm, Prefs = prefs };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
