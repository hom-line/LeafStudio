using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

/// <summary>S6.82c (spec 9.1, 9.2): the small window 允許／取消. 允許 is never the default button, cannot be pressed in the first second,
/// and takes only a real key or mouse press: Windows' accessibility "press" of another program does nothing. Enter, Space and Esc typed as
/// it comes up are swallowed, so that somebody typing does not answer it by accident.</summary>
internal static class AiAllowDialog
{
    public const string WindowName = "AiAllowWindow", Yes = "AiAllowYes", No = "AiAllowNo", Never = "AiAllowNever", Heading = "AiAllowHeading", Hint = "AiAllowHint", Access = "AiAllowAccess";
    public static TimeSpan Hold { get; } = TimeSpan.FromSeconds(1);

    public static async Task<AiAllowAnswer> Ask(Window owner, AiAllowKind kind, string name, Func<string, string> t, UiPrefs prefs, bool english, CancellationToken cancel) =>
        (await Show(owner, kind, name, null, false, t, prefs, english, cancel)).Answer;

    /// <summary>S6.83 (H3 A): <paramref name="name"/> asks for the project <paramref name="project"/> (<paramref name="edit"/>: to propose
    /// changes too). 唯讀 is chosen at first, whatever it asked for; the person can choose 可以提修改. With 允許: whether that was chosen.</summary>
    public static Task<(AiAllowAnswer Answer, bool Edit)> AskProject(Window owner, string name, string project, bool edit, Func<string, string> t, UiPrefs prefs, bool english,
        CancellationToken cancel) => Show(owner, AiAllowKind.Project, name, project, edit, t, prefs, english, cancel);

    /// <summary>S6.83b (I1 A): <paramref name="name"/> asks to propose changes in its folder <paramref name="folder"/>. 唯讀 is chosen at first
    /// (allowing that changes nothing); with 允許: whether 可以提修改 was chosen.</summary>
    public static Task<(AiAllowAnswer Answer, bool Edit)> AskFolder(Window owner, string name, string folder, Func<string, string> t, UiPrefs prefs, bool english,
        CancellationToken cancel) => Show(owner, AiAllowKind.Folder, name, folder, false, t, prefs, english, cancel);

    private static async Task<(AiAllowAnswer Answer, bool Edit)> Show(Window owner, AiAllowKind kind, string name, string? project, bool asksEdit, Func<string, string> t, UiPrefs prefs,
        bool english, CancellationToken cancel)
    {
        var dialog = new Window { Name = WindowName, Topmost = kind is AiAllowKind.Program or AiAllowKind.Project or AiAllowKind.Folder };
        RecordsUi.Dress(dialog, t("ai.allow.title"), 480);
        Place(dialog, owner);
        string part = kind switch { AiAllowKind.Manager => "manager", AiAllowKind.Access => "access", AiAllowKind.Project => "project", AiAllowKind.Folder => "folder", _ => "program" };
        var body = new StackPanel { Margin = new Avalonia.Thickness(20), Spacing = 12 };
        var heading = RecordsUi.Label(Heading, string.Format(System.Globalization.CultureInfo.InvariantCulture, t("ai.allow." + part), name, project), LeafMetrics.Body + 2, wrap: true);
        heading.FontWeight = Avalonia.Media.FontWeight.SemiBold;
        body.Children.Add(heading);
        body.Children.Add(RecordsUi.Label("", t(kind switch
        {
            AiAllowKind.Manager => "ai.allow.manager.what", AiAllowKind.Project => "ai.allow.project.what", AiAllowKind.Folder => "ai.allow.folder.what", _ => "ai.allow.access.what",
        }), wrap: true));
        ComboBox? access = null;
        if (kind is AiAllowKind.Project or AiAllowKind.Folder)
        {
            if (asksEdit) body.Children.Add(RecordsUi.Label("", t("ai.allow.project.edit"), wrap: true));
            access = new ComboBox { Name = Access, MinWidth = 200, SelectedIndex = 0 };
            access.Items.Add(new ComboBoxItem { Content = t("ai.access.read") });
            access.Items.Add(new ComboBoxItem { Content = t("ai.access.edit") });
            access.SelectedIndex = 0;
            Avalonia.Automation.AutomationProperties.SetName(access, t("ai.allow.project.access"));
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            line.Children.Add(RecordsUi.Label("", t("ai.allow.project.access")));
            line.Children.Add(access);
            body.Children.Add(line);
        }
        if (kind != AiAllowKind.Manager) body.Children.Add(RecordsUi.Label("", t("ai.allow.access.cloud"), wrap: true, token: "Warn"));
        if (kind == AiAllowKind.Program) body.Children.Add(RecordsUi.Label("", t("ai.allow.program.next"), LeafMetrics.Small, wrap: true, token: "Muted"));
        body.Children.Add(RecordsUi.Label("", t("ai.allow.later"), LeafMetrics.Small, wrap: true, token: "Muted"));
        var hint = RecordsUi.Label(Hint, t("ai.allow.byhand"), LeafMetrics.Small, wrap: true, token: "Warn");
        hint.IsVisible = false;
        body.Children.Add(hint);

        var answer = AiAllowAnswer.No;
        bool ready = false, byHand = false;
        var yes = new LeafButton(LeafButtonKind.Primary, t("ai.allow"), prefs: prefs, english: english) { Name = Yes, IsEnabled = false };
        var no = new LeafButton(LeafButtonKind.Secondary, t("ai.cancel"), prefs: prefs, english: english) { Name = No, IsDefault = true, IsCancel = true };
        // the press that a click comes from: seen here first (tunnel), gone again when it has been used
        yes.AddHandler(InputElement.PointerPressedEvent, (_, _) => byHand = ready, RoutingStrategies.Tunnel);
        yes.AddHandler(InputElement.KeyDownEvent, (_, e) => byHand = ready && e.Key is Key.Enter or Key.Space, RoutingStrategies.Tunnel);
        void Used(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() => byHand = false);
        yes.AddHandler(InputElement.PointerReleasedEvent, Used, RoutingStrategies.Tunnel);
        yes.AddHandler(InputElement.KeyUpEvent, Used, RoutingStrategies.Tunnel);
        yes.Click += (_, _) =>
        {
            if (!ready || !byHand)
            {
                hint.IsVisible = ready;
                return;
            }
            answer = AiAllowAnswer.Yes;
            dialog.Close();
        };
        no.Click += (_, _) => { if (ready) dialog.Close(); };
        var buttons = RecordsUi.Wrap(no, yes);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        if (kind is AiAllowKind.Program or AiAllowKind.Project or AiAllowKind.Folder)
        {
            var never = new LeafButton(LeafButtonKind.Secondary, t("ai.allow.never"), prefs: prefs, english: english) { Name = Never };
            never.Click += (_, _) =>
            {
                if (!ready) return;
                answer = AiAllowAnswer.Never;
                dialog.Close();
            };
            buttons.Children.Insert(0, never);
        }
        body.Children.Add(buttons);
        dialog.Content = body;
        dialog.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (!ready) e.Handled = true; }, RoutingStrategies.Tunnel);
        dialog.AddHandler(InputElement.KeyUpEvent, (_, e) => { if (!ready) e.Handled = true; }, RoutingStrategies.Tunnel);
        dialog.Opened += (_, _) => After(Hold, () => ready = yes.IsEnabled = true);
        using var gone = cancel.Register(() => Dispatcher.UIThread.Post(() =>
        {
            answer = AiAllowAnswer.No;
            dialog.Close();
        }));
        Opened?.Invoke(dialog, a =>
        {
            answer = a;
            dialog.Close();
        });
        await dialog.ShowDialog(owner);
        return (cancel.IsCancellationRequested ? AiAllowAnswer.No : answer, access?.SelectedIndex == 1);
    }

    /// <summary>On the window's thread, a while later.</summary>
    internal static void After(TimeSpan wait, Action act) => _ = Task.Delay(wait).ContinueWith(_ => Dispatcher.UIThread.Post(act), TaskScheduler.Default);

    /// <summary>Beside its window; in the middle of the screen when that one is minimized (its place is then off the screen).</summary>
    internal static void Place(Window dialog, Window owner)
    {
        if (owner.WindowState != WindowState.Minimized) return;
        dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.ShowInTaskbar = true;
    }

    /// <summary>Tests and the self-test see the window as it opens; the second value answers it (only inside this program).</summary>
    internal static event Action<Window, Action<AiAllowAnswer>>? Opened;
}
