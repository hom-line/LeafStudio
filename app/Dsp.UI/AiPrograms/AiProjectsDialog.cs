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

/// <summary>S6.83 (H2 A; spec 4): the projects one AI program may use. Each project: 不給／唯讀／可以提修改, for 30 days, on the project and those
/// below it; 延長 gives 30 days again. One given by a project above it is shown, and changed there.</summary>
internal static class AiProjectsDialog
{
    public const string WindowName = "AiProjectsWindow", List = "AiProjectsList", Close = "AiProjectsClose", Error = "AiProjectsError", Empty = "AiProjectsEmpty";
    public static string Access(Guid project) => "AiProjAccess_" + project.ToString("N");
    public static string Extend(Guid project) => "AiProjExtend_" + project.ToString("N");
    public static string Until(Guid project) => "AiProjUntil_" + project.ToString("N");

    public static string AccessKey(AiProjectAccess a) => a switch { AiProjectAccess.Edit => "ai.access.edit", AiProjectAccess.Read => "ai.access.read", _ => "ai.access.none" };

    /// <summary>Tests and the self-test see the window as it opens.</summary>
    internal static event Action<Window>? Opened;

    public static async Task Show(Window owner, AiPrograms ai, AiPairing pairing, Func<string, string> t, UiPrefs prefs, bool english)
    {
        string F(string key, params object?[] v) => string.Format(CultureInfo.InvariantCulture, t(key), v);
        var dialog = new Window { Name = WindowName, CanResize = true, MinHeight = 320 };
        RecordsUi.Dress(dialog, F("ai.projects.title", pairing.Name), 620);
        dialog.Height = 520;
        AiAllowDialog.Place(dialog, owner);
        var list = new StackPanel { Name = List, Spacing = 6 };
        var error = RecordsUi.Label(Error, "", LeafMetrics.Small, wrap: true, token: "Danger");
        error.IsVisible = false;
        var close = new LeafButton(LeafButtonKind.Secondary, t("ai.projects.close"), prefs: prefs, english: english) { Name = Close, IsCancel = true };
        close.Click += (_, _) => dialog.Close();
        var foot = RecordsUi.Wrap(close);
        foot.HorizontalAlignment = HorizontalAlignment.Right;
        var top = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(RecordsUi.Label("", t("ai.projects.about"), wrap: true));
        top.Children.Add(RecordsUi.Label("", t("ai.allow.access.cloud"), LeafMetrics.Small, wrap: true, token: "Warn"));
        top.Children.Add(error);
        var page = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        page.Children.Add(top);
        page.Children.Add(foot);
        page.Children.Add(new ScrollViewer { Content = list });
        dialog.Content = page;

        bool busy = false;
        async Task Load()
        {
            var all = await ai.ProjectsOf(pairing.Id);
            list.Children.Clear();
            if (all is null)
            {
                Say("ai.projects.error");
                return;
            }
            if (all.Count == 0) list.Children.Add(RecordsUi.Label(Empty, t("ai.projects.none"), wrap: true, token: "Muted"));
            foreach (var p in all) list.Children.Add(Row(p));
        }

        void Say(string? key)
        {
            error.Text = key is null ? "" : t(key);
            error.IsVisible = key is not null;
        }

        async Task Change(BridgeProject p, AiProjectAccess to)
        {
            if (busy) return;
            // nothing else can be chosen until the list is read again
            busy = true;
            list.IsEnabled = false;
            try
            {
                Say(await ai.SetProject(pairing.Id, p.Id, to) ? null : "ai.projects.error");
                await Load();
            }
            finally
            {
                busy = false;
                list.IsEnabled = true;
            }
        }

        Control Row(BridgeProject p)
        {
            var own = p.Until is null ? AiProjectAccess.None : p.Write ? AiProjectAccess.Edit : AiProjectAccess.Read;
            var shown = AiProjectDesk.AccessOf(p);
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,170,Auto") };
            var name = RecordsUi.Label("", p.Name, wrap: false);
            name.Margin = new Thickness(18 * p.Depth, 0, 8, 0);
            name.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(name, p.Workspace + " / " + p.Name);
            grid.Children.Add(name);
            var choice = new ComboBox { Name = Access(p.Id.Value), HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 32 };
            foreach (var a in new[] { AiProjectAccess.None, AiProjectAccess.Read, AiProjectAccess.Edit }) choice.Items.Add(new ComboBoxItem { Content = t(AccessKey(a)), Tag = a });
            choice.SelectedIndex = (int)shown;
            AutomationProperties.SetName(choice, p.Name);
            // given by a project above: changed there (taking it away here would not take that one away)
            bool above = own == AiProjectAccess.None && shown != AiProjectAccess.None || own == AiProjectAccess.Read && p.WriteInherited;
            choice.IsEnabled = !above;
            choice.SelectionChanged += (_, _) =>
            {
                if (choice.SelectedItem is ComboBoxItem { Tag: AiProjectAccess to } && to != own) _ = Change(p, to);
            };
            Grid.SetColumn(choice, 1);
            grid.Children.Add(choice);
            var end = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            end.Children.Add(RecordsUi.Label(Until(p.Id.Value), above ? t("ai.projects.above") : p.Until is { } u ? F("ai.projects.until", u.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : "",
                LeafMetrics.Small, token: "Muted"));
            if (!above && own != AiProjectAccess.None)
            {
                var extend = new LeafButton(LeafButtonKind.Secondary, t("ai.projects.extend"), prefs: prefs, english: english) { Name = Extend(p.Id.Value) };
                extend.Click += (_, _) => _ = Change(p, own);
                end.Children.Add(extend);
            }
            Grid.SetColumn(end, 2);
            grid.Children.Add(end);
            return grid;
        }

        dialog.Opened += (_, _) => _ = Load();
        Opened?.Invoke(dialog);
        await dialog.ShowDialog(owner);
    }
}
