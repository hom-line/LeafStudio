using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

/// <summary>S6.82 (K5 A): the pairing card (a program asks to connect: its name, the code to check, the warning, the folders) and the
/// same window for changing a program's folders. Above every window, so that it is seen from the other program.</summary>
internal static class AiPairDialog
{
    public const string WindowName = "AiPairWindow", Allow = "AiPairAllow", Refuse = "AiPairRefuse", Code = "AiPairCode", Pick = "AiPairPick", Why = "AiPairWhy";

    /// <summary>S6.83d: the folder the person chose in Windows' window (null: none); tests give their own.</summary>
    internal static Func<Window, Task<string?>> Picker { get; set; } = async w =>
    {
        var folders = await w.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    };
    public static string Folder(int i) => "AiPairFolder" + i.ToString(CultureInfo.InvariantCulture);

    /// <summary>The folders chosen, or null (refused, closed, or <paramref name="cancel"/>: the program left or two minutes passed).
    /// <paramref name="code"/>: a pairing (with the warning); null: changing the folders.</summary>
    public static async Task<IReadOnlyList<string>?> Choose(Window owner, string heading, string? code, IReadOnlyList<string> offered, IReadOnlyList<string> chosen,
        Func<string, string> t, UiPrefs prefs, bool english, CancellationToken cancel, Func<string, string?>? whyNot = null, Action<bool>? hold = null)
    {
        var dialog = new Window { Name = WindowName, Topmost = code is not null, MaxHeight = 700 };
        RecordsUi.Dress(dialog, code is null ? heading : t("ai.pair.title"), 520);
        AiAllowDialog.Place(dialog, owner);
        var body = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        if (code is not null)
        {
            body.Children.Add(RecordsUi.Label("", heading, wrap: true));
            var digits = RecordsUi.Label(Code, code, 30);
            digits.FontWeight = FontWeight.SemiBold;
            AutomationProperties.SetName(digits, t("ai.pair.code") + " " + string.Join(' ', code.ToCharArray()));
            body.Children.Add(new StackPanel { Spacing = 2, Children = { RecordsUi.Label("", t("ai.pair.code"), LeafMetrics.Small, token: "Muted"), digits } });
            body.Children.Add(RecordsUi.Label("", t("ai.pair.check"), wrap: true));
            body.Children.Add(RecordsUi.Label("", t("ai.pair.cloud"), wrap: true, token: "Warn"));
        }
        body.Children.Add(RecordsUi.Label("", offered.Count > 0 ? t("ai.pair.folders") : t("ai.pair.nofolders"), wrap: true));
        var boxes = new List<CheckBox>();
        var list = new StackPanel { Spacing = 4 };
        for (int i = 0; i < offered.Count; i++)
        {
            // the path as it is: a plain string would lose its first "_" (Avalonia takes it for an access key)
            var box = new CheckBox { Name = Folder(i), Content = offered[i], ContentTemplate = new FuncDataTemplate<string>((f, _) => new TextBlock { Text = f, TextWrapping = TextWrapping.Wrap }), IsChecked = chosen.Contains(offered[i], StringComparer.OrdinalIgnoreCase) };
            boxes.Add(box);
            list.Children.Add(box);
        }
        body.Children.Add(new ScrollViewer { MaxHeight = 260, Content = list });
        // S6.83d (J1, J2, J4, J5 A): a folder of the person's own choosing; checked; never one of those J2 keeps out
        var why = RecordsUi.Label(Why, "", LeafMetrics.Small, wrap: true, token: "Warn");
        why.IsVisible = false;
        var pick = new LeafButton(LeafButtonKind.Secondary, t("ai.pick"), "open", prefs, english) { Name = Pick, HorizontalAlignment = HorizontalAlignment.Left };
        pick.Click += async (_, _) =>
        {
            pick.IsEnabled = false;
            hold?.Invoke(true);
            string? chosenFolder = null;
            try { chosenFolder = await Picker(dialog); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            finally
            {
                hold?.Invoke(false);
                pick.IsEnabled = true;
            }
            if (chosenFolder is not { Length: > 0 } || !dialog.IsVisible) return;
            string folder = Path.IsPathFullyQualified(chosenFolder) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(chosenFolder)) : chosenFolder;
            if (whyNot?.Invoke(folder) is { } no)
            {
                why.Text = string.Format(CultureInfo.CurrentCulture, t(no), folder);
                why.IsVisible = true;
                return;
            }
            why.IsVisible = false;
            if (boxes.FirstOrDefault(b => string.Equals((string)b.Content!, folder, StringComparison.OrdinalIgnoreCase)) is { } there)
            {
                there.IsChecked = true;
                return;
            }
            var box = new CheckBox { Name = Folder(boxes.Count), Content = folder, ContentTemplate = new FuncDataTemplate<string>((f, _) => new TextBlock { Text = f, TextWrapping = TextWrapping.Wrap }), IsChecked = true };
            boxes.Add(box);
            list.Children.Add(box);
        };
        body.Children.Add(pick);
        body.Children.Add(why);
        var yes = new LeafButton(LeafButtonKind.Primary, t(code is null ? "ai.save" : "ai.allow"), prefs: prefs, english: english) { Name = Allow };
        var no = new LeafButton(LeafButtonKind.Secondary, t(code is null ? "ai.cancel" : "ai.refuse"), prefs: prefs, english: english) { Name = Refuse, IsDefault = true, IsCancel = true };
        IReadOnlyList<string>? answer = null;
        yes.Click += (_, _) =>
        {
            answer = [.. boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Content!)];
            dialog.Close();
        };
        no.Click += (_, _) => dialog.Close();
        var buttons = RecordsUi.Wrap(no, yes);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        body.Children.Add(buttons);
        dialog.Content = body;
        using var gone = cancel.Register(() => Dispatcher.UIThread.Post(() => { answer = null; dialog.Close(); }));
        Opened?.Invoke(dialog);
        await dialog.ShowDialog(owner);
        return cancel.IsCancellationRequested ? null : answer;
    }

    /// <summary>Tests see the window as it opens.</summary>
    internal static event Action<Window>? Opened;
}
