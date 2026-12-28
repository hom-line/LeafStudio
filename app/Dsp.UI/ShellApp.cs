using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using DuplexScanPDF.Notes.UI;

namespace DuplexScanPDF.Shell.UI;

/// <summary>The Leaf application (named DuplexScanPDF until stage 5, D64): FluentTheme plus the notes centre's styles (used by the embedded notes
/// page and the shell's own cards), one window holding <see cref="ShellView"/>.</summary>
public sealed class ShellApp : Application
{
    /// <summary>Set by the head (desktop / tests) before the app starts.</summary>
    public static ShellServices? Services { get; set; }
    /// <summary>The window's view model (the head disposes it at exit).</summary>
    public static ShellViewModel? Shell { get; private set; }
    /// <summary>S4.10 R0 (D107 A): the head was started with --style-gallery; the window shows the style gallery.</summary>
    public static bool StyleGallery { get; set; }

    /// <summary>S6.82b (E2 A): the file of <c>--quick-edit &lt;file&gt;</c>: only the 快速編輯 window opens.</summary>
    public static string? QuickEdit { get; set; }

    /// <summary>S6.82b: the file of <c>--open-in-workbench &lt;file&gt;</c>: the 工作台 opens it after the window is shown.</summary>
    public static string? OpenOnStart { get; set; }

    /// <summary>S6.82b (E5 A): the result file of <c>--quickedit-selftest</c> (only in a test kit's folders).</summary>
    public static string? QuickSelfTest { get; set; }

    /// <summary>S6.82c: the result file of <c>--aimanager-selftest</c> (only in a test kit's folders).</summary>
    public static string? AiManagerSelfTest { get; set; }

    /// <summary>The path after <paramref name="option"/> (null when missing or followed by another "--" option).</summary>
    public static string? After(IReadOnlyList<string> args, string option)
    {
        for (int i = 0; i + 1 < args.Count; i++)
            if (args[i] == option) return args[i + 1].StartsWith("--", StringComparison.Ordinal) ? null : args[i + 1];
        return null;
    }

    /// <summary>S4.13b (D178 B): the request file of <c>--present &lt;handoff.json&gt;</c> (Program sets it from the
    /// command line with <see cref="ParsePresent"/>); after the window is shown the shell calls
    /// ShellViewModel.PresentHandoff with it. Contract (Claude).</summary>
    public static string? PresentRequest { get; set; }

    /// <summary>The path after the first "--present" (null when missing or followed by nothing / another "--"
    /// option). Contract (Claude); the body is the implementer's.</summary>
    public static string? ParsePresent(IReadOnlyList<string> args)
    {
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] != "--present") continue;
            return i + 1 < args.Count && !string.IsNullOrWhiteSpace(args[i + 1])
                && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[i + 1] : null;
        }
        return null;
    }

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Default;
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://DuplexScanPDF.Shell.UI/")) { Source = NotesModule.StylesUri });
        // S4.10 R1 (D110 A): the Leaf brushes everywhere (the Nc* names in NotesStyles carry the same colours, T64)
        // and the Fluent controls' accent (check boxes, radio buttons, sliders) in the Leaf teal
        Design.LeafColors.ApplyTo(Resources);
        Design.LeafToolTips.Install(); // S6.22 (Q1, Q2 A)
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (StyleGallery && Services is not null && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime galleryDesktop)
            galleryDesktop.MainWindow = Design.StyleGalleryView.CreateWindow(Services);
        else if (QuickEdit is { } file && Services is not null && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime quickDesktop)
        {
            var vm = Shell = new ShellViewModel(Services);
            var quick = quickDesktop.MainWindow = ShellView.QuickEditWindow(vm, file, OpenFull);
            if (QuickSelfTest is { } result) ShellView.QuickEditSelfTest(quick, vm, result);
        }
        else if (Services is not null && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = Shell = new ShellViewModel(Services);
            var window = CreateWindow(vm);
            window.Opened += (_, _) =>
            {
                vm.StartBackground();
                _ = vm.CleanTempFolders();
            };
            // S4.13a spec 2.2: a launch and the time Leaf was open (usage statistics, shared with the Tk version)
            window.Opened += (_, _) => vm.Records?.SessionStarted();
            if (PresentRequest is { } request)
                window.Opened += async (_, _) =>
                {
                    string code = await vm.PresentHandoff(request);
                    if (code == "OK" || !window.IsVisible) return;
                    var close = new Button { Content = vm.T("prompt.close"), IsCancel = true, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
                    var dialog = new Window
                    {
                        Title = vm.T("present.failed.title"), Width = 390, SizeToContent = SizeToContent.Height,
                        CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                        Content = new StackPanel
                        {
                            Margin = new Thickness(20), Spacing = 14,
                            Children =
                            {
                                new TextBlock { Text = vm.T("handoff.code." + code) + " [" + code + "]", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                                close,
                            },
                        },
                    };
                    close.Click += (_, _) => dialog.Close();
                    await dialog.ShowDialog(window);
                };
            if (AiManagerSelfTest is { } managed) window.Opened += (_, _) => (window.Content as ShellView)?.AiManagerSelfTest(managed);
            if (OpenOnStart is { } wanted) window.Opened += async (_, _) => await vm.OpenOnStart(wanted);
            window.Closed += (_, _) => vm.Records?.SessionEnded();
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>The one window: title from the interface language (kept up to date), the Leaf icon (S4.0b).</summary>
    public static Window CreateWindow(ShellViewModel vm)
    {
        var window = new Window
        {
            Title = DuplexScanPDF.Dsp.TestTitle.Of(vm.T("app.title")),
            Width = 1280, Height = 820, MinWidth = 360, MinHeight = 480,
            Content = new ShellView(vm),
        };
        if (LoadIcon(vm.IconPath) is { } icon) window.Icon = icon;
        vm.LanguageChanged += () => window.Title = DuplexScanPDF.Dsp.TestTitle.Of(vm.T("app.title"));
        return window;
    }

    /// <summary>S4.0b: leaf.ico, else the 256 px PNG next to it; null when neither loads.</summary>
    internal static WindowIcon? LoadIcon(string? path)
    {
        if (path is null) return null;
        foreach (string p in new[] { path, Path.Combine(Path.GetDirectoryName(path) ?? "", "leaf-256.png") })
        {
            if (!File.Exists(p)) continue;
            try { return new WindowIcon(p); }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or InvalidOperationException) { }
        }
        return null;
    }

    /// <summary>S6.82b: 「在 Leaf 工作台打開」 of 快速編輯: the whole Leaf Studio (another copy of this program) with the file.</summary>
    private static void OpenFull(string file)
    {
        if (Environment.ProcessPath is not { } exe) return;
        var info = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
        info.ArgumentList.Add("--open-in-workbench");
        info.ArgumentList.Add(file);
        try { System.Diagnostics.Process.Start(info)?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
