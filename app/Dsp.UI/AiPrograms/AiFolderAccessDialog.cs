extern alias leafcore;

using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

/// <summary>S6.83b (I1 A; spec 3): what one AI program may do in each of its folders: 唯讀 or 可以提修改 for 30 days (延長 gives 30 again).
/// Which folders it has is chosen with 範圍.</summary>
internal static class AiFolderAccessDialog
{
    public const string WindowName = "AiFolderAccessWindow", List = "AiFolderAccessList", Close = "AiFolderAccessClose", Error = "AiFolderAccessError", Empty = "AiFolderAccessEmpty";
    public static string Access(int i) => "AiFolderAccess_" + i.ToString(CultureInfo.InvariantCulture);
    public static string Extend(int i) => "AiFolderExtend_" + i.ToString(CultureInfo.InvariantCulture);

    /// <summary>Tests see the window as it opens.</summary>
    internal static event Action<Window>? Opened;

    public static async Task Show(Window owner, AiPrograms ai, AiPairing pairing, Func<string, string> t, UiPrefs prefs, bool english)
    {
        string F(string key, params object?[] v) => string.Format(CultureInfo.InvariantCulture, t(key), v);
        var dialog = new Window { Name = WindowName, CanResize = true, MinHeight = 280 };
        RecordsUi.Dress(dialog, F("ai.folders.title", pairing.Name), 640);
        dialog.Height = 440;
        AiAllowDialog.Place(dialog, owner);
        var list = new StackPanel { Name = List, Spacing = 6 };
        var error = RecordsUi.Label(Error, "", LeafMetrics.Small, wrap: true, token: "Danger");
        error.IsVisible = false;
        var close = new LeafButton(LeafButtonKind.Secondary, t("ai.projects.close"), prefs: prefs, english: english) { Name = Close, IsCancel = true };
        close.Click += (_, _) => dialog.Close();
        var foot = RecordsUi.Wrap(close);
        foot.HorizontalAlignment = HorizontalAlignment.Right;
        var top = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(RecordsUi.Label("", t("ai.folders.about"), wrap: true));
        top.Children.Add(error);
        var page = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        page.Children.Add(top);
        page.Children.Add(foot);
        page.Children.Add(new ScrollViewer { Content = list });
        dialog.Content = page;

        void Load()
        {
            list.Children.Clear();
            var now = ai.Pairings.FirstOrDefault(p => p.Id == pairing.Id);
            if (now is null)
            {
                Say("ai.projects.error");
                return;
            }
            if (now.Scope.Folders.Count == 0) list.Children.Add(RecordsUi.Label(Empty, t("ai.mgr.folder.none"), wrap: true, token: "Muted"));
            for (int i = 0; i < now.Scope.Folders.Count; i++) list.Children.Add(Row(i, now.Scope.Folders[i], now.Scope.EditUntil(now.Scope.Folders[i], DateTimeOffset.UtcNow)));
        }

        void Say(string? key)
        {
            error.Text = key is null ? "" : t(key);
            error.IsVisible = key is not null;
        }

        void Change(string folder, bool edit)
        {
            Say(ai.SetEdit(pairing.Id, folder, edit) ? null : "ai.projects.error");
            Load();
        }

        Control Row(int i, string folder, DateTimeOffset? until)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,170,Auto") };
            var name = RecordsUi.Label("", folder, wrap: false);
            name.Margin = new Thickness(0, 0, 8, 0);
            name.TextTrimming = Avalonia.Media.TextTrimming.LeadingCharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(name, folder);
            grid.Children.Add(name);
            var choice = new ComboBox { Name = Access(i), HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 32 };
            choice.Items.Add(new ComboBoxItem { Content = t("ai.access.read") });
            choice.Items.Add(new ComboBoxItem { Content = t("ai.access.edit") });
            choice.SelectedIndex = until is null ? 0 : 1;
            AutomationProperties.SetName(choice, folder);
            choice.SelectionChanged += (_, _) =>
            {
                bool edit = choice.SelectedIndex == 1;
                if (edit != until is not null) Avalonia.Threading.Dispatcher.UIThread.Post(() => Change(folder, edit));          // not inside the list's own change
            };
            Grid.SetColumn(choice, 1);
            grid.Children.Add(choice);
            var end = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            if (until is { } u)
            {
                end.Children.Add(RecordsUi.Label("", F("ai.projects.until", u.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), LeafMetrics.Small, token: "Muted"));
                var extend = new LeafButton(LeafButtonKind.Secondary, t("ai.projects.extend"), prefs: prefs, english: english) { Name = Extend(i) };
                extend.Click += (_, _) => Change(folder, true);
                end.Children.Add(extend);
            }
            Grid.SetColumn(end, 2);
            grid.Children.Add(end);
            return grid;
        }

        dialog.Opened += (_, _) => Load();
        Opened?.Invoke(dialog);
        await dialog.ShowDialog(owner);
    }
}
