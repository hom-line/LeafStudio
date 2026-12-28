extern alias leafcore;

using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;
using leafcore::Leaf.Artifacts;
using N = DuplexScanPDF.Shell.UI.Projects.ProjectsPage.Names;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.36 (K3, K4 A): an artifact of Leaf Chat in place of the tab: its text as it is, 採用, 不採用, 用系統程式開啟. Nothing in it runs.</summary>
internal sealed class ChatArtifactView : UserControl
{
    private readonly ProjectsViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly TextBlock _title, _about;
    private readonly Image _picture;
    private readonly Grid _root;
    private readonly ListBox _text;
    private readonly Control _keep, _refuse, _ask, _open;
    private ArtifactInfo? _shown;

    public ChatArtifactView(ProjectsViewModel vm, Func<string, string> text, UiPrefs? prefs, bool english)
    {
        (_vm, _t) = (vm, text);
        Name = N.Viewer;
        IsVisible = false;
        LeafButton Button(string name, string key, LeafButtonKind kind, Action press) => RecordsUi.Button(name, text(key), kind, prefs, english, press);
        _title = RecordsUi.Label("", "", wrap: true);
        _about = RecordsUi.Label("", text("projects.chat.about"), LeafMetrics.Small, wrap: true, token: "Muted");
        // S6.38 (U4 A): a picture only shows; it is never larger than it is
        _picture = new Image { Name = N.ViewerPicture, Stretch = Avalonia.Media.Stretch.Uniform, StretchDirection = Avalonia.Media.StretchDirection.DownOnly,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, IsVisible = false };
        AutomationProperties.SetName(_picture, text("projects.chat.picture"));
        _text = new ListBox { Name = N.ViewerText, ItemTemplate = new FuncDataTemplate<string>((s, _) => RecordsUi.Label("", s ?? "", LeafMetrics.Small, wrap: true)) };
        AutomationProperties.SetName(_text, text("projects.chat.text"));
        _keep = Button(N.ViewerKeep, "projects.note.draft.keep", LeafButtonKind.Primary, () => _ = vm.DecideViewed(true));
        _refuse = Button(N.ViewerRefuse, "projects.note.draft.refuse", LeafButtonKind.Secondary, () => _ = vm.DecideViewed(false));
        _open = Button(N.ViewerOpen, "projects.chat.open", LeafButtonKind.Secondary, () => _ = vm.LaunchViewed(false));
        _ask = new StackPanel
        {
            Name = N.ViewerAsk, Spacing = 6,
            Children =
            {
                RecordsUi.Label("", text("projects.chat.open.ask"), LeafMetrics.Small, wrap: true, token: "Warn"),
                RecordsUi.Wrap(Button(N.ViewerNo, "projects.chat.open.no", LeafButtonKind.Primary, vm.CancelLaunch), Button(N.ViewerYes, "projects.chat.open.yes", LeafButtonKind.Secondary, () => _ = vm.LaunchViewed(true))),
            },
        };
        var root = _root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*,Auto"), RowSpacing = 6 };
        Control[] rows = [_title, _about,
            RecordsUi.Wrap(_keep, _refuse, _open, Button(N.ViewerClose, "projects.chat.close", LeafButtonKind.Secondary, vm.CloseViewed)), _ask, _text, _picture];
        for (int i = 0; i < rows.Length; i++)
        {
            Grid.SetRow(rows[i], i);
            root.Children.Add(rows[i]);
        }
        Content = root;
    }

    public void Sync()
    {
        IsVisible = _vm.ShowsViewed;
        _keep.IsVisible = _refuse.IsVisible = _vm.CanDecideViewed;
        _ask.IsVisible = _vm.AskingLaunch;
        _open.IsVisible = !_vm.AskingLaunch;
        if (ReferenceEquals(_shown, _vm.Viewed)) return;
        _shown = _vm.Viewed;
        _title.Text = _shown is null ? "" : string.Format(CultureInfo.InvariantCulture, _t("projects.chat.title"), _shown.FileName);
        _text.ItemsSource = _vm.ViewedText;
        _about.Text = _vm.ViewedAbout;
        var before = _picture.Source as IDisposable;
        _picture.Source = _vm.ViewedPicture;
        if (!ReferenceEquals(before, _vm.ViewedPicture)) before?.Dispose();
        _picture.IsVisible = _vm.ViewedPicture is not null;
        // the text takes the rest of the height, unless a picture does (then the text is its one line)
        _root.RowDefinitions[4].Height = _picture.IsVisible ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        _root.RowDefinitions[5].Height = _picture.IsVisible ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
    }
}
