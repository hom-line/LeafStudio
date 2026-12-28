extern alias leafcore;

using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.UI.Chat;

/// <summary>S6.35 (Q4 A): what Leaf Chat made and the person has not decided, and what can be brought back.</summary>
internal sealed class ChatWaitingView : UserControl
{
    public const string ViewName = "ChatWaiting", List = "ChatWaitingList", Back = "ChatWaitingBack", Status = "ChatWaitingStatus";
    public static string Open(int i) => "ChatWaitingOpen" + i.ToString(CultureInfo.InvariantCulture);
    public static string Restore(int i) => "ChatWaitingRestore" + i.ToString(CultureInfo.InvariantCulture);

    private readonly ChatBridge _chat;
    private readonly Func<string, string> _t;
    private readonly UiPrefs? _prefs;
    private readonly bool _english;
    private readonly StackPanel _rows = new() { Name = List, Spacing = 8, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 320 };
    private readonly TextBlock _status;
    private IReadOnlyList<BridgeWaiting>? _shown;
    private readonly StackPanel _requests = new() { Spacing = 8, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 320 };
    private readonly Action<ChatTask> _open;
    private List<(ChatTask, ChatTaskState)> _tasks = [];
    public static string Request(int i) => "ChatWaitingRequest" + i.ToString(CultureInfo.InvariantCulture);

    public ChatWaitingView(ChatBridge chat, Func<string, string> text, UiPrefs? prefs, bool english, Action back, Action<ChatTask> open)
    {
        (_chat, _t, _prefs, _english, _open) = (chat, text, prefs, english, open);
        Name = ViewName;
        var title = RecordsUi.Label("", text("chat.waiting"), 19);
        title.FontWeight = FontWeight.SemiBold;
        _status = RecordsUi.Label(Status, "", LeafMetrics.Small, wrap: true, token: "Muted");
        var scroll = new ScrollViewer { Content = new StackPanel { Spacing = 8, Children = { _requests, _rows } } };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(12, 6, 12, 10) };
        Grid.SetRow(scroll, 1);
        Grid.SetRow(_status, 2);
        root.Children.AddRange([RecordsUi.Wrap(RecordsUi.Button(Back, text("chat.log.back"), LeafButtonKind.Secondary, prefs, english, back), title), scroll, _status]);
        Content = root;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _chat.Changed += Build;
        BuildRequests();
        _ = _chat.Recount();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _chat.Changed -= Build;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Only when something changed, so that the focus and the place in the list stay.</summary>
    private void Build()
    {
        BuildRequests();
        var all = _chat.Waiting;
        _status.Text = _t(all is null ? "chat.log.failed" : all.Count == 0 && _tasks.Count == 0 ? "chat.waiting.none" : "chat.waiting.about");
        if (all is null || _shown is not null && _shown.SequenceEqual(all)) return;
        _shown = all;
        _rows.Children.Clear();
        for (int i = 0; i < all.Count; i++) _rows.Children.Add(Row(i, all[i]));
    }

    /// <summary>S6.37 (Y4 A): the request that waits, and since the program started what was agreed to.</summary>
    private void BuildRequests()
    {
        var now = _chat.Tasks.Select(t => (t, t.State)).ToList();
        if (now.SequenceEqual(_tasks)) return;
        _tasks = now;
        _requests.Children.Clear();
        for (int i = 0; i < now.Count; i++)
        {
            var task = now[i].t;
            string title = _t(task.Request.Export is null ? "chat.request.files" : "chat.request.export");
            var go = RecordsUi.Button(Request(i), _t("chat.waiting.open"), LeafButtonKind.Secondary, _prefs, _english, () => _open(task));
            AutomationProperties.SetName(go, _t("chat.waiting.open") + "：" + title);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
            Grid.SetColumn(go, 1);
            row.Children.AddRange([new StackPanel
            {
                Children =
                {
                    RecordsUi.Label("", title, wrap: true),
                    RecordsUi.Label("", task.Request.ProjectName + "　" + task.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "　" + _chat.Summary(task), LeafMetrics.Small, wrap: true,
                        token: task.State == ChatTaskState.Waiting ? "Warn" : "Muted"),
                },
            }, go]);
            _requests.Children.Add(row);
        }
    }

    private Control Row(int i, BridgeWaiting w)
    {
        string kind = _t(w.Artifact is not null ? w.Archived ? "chat.waiting.artifact.archived" : "chat.waiting.artifact" : w.Run is not null ? "chat.waiting.run"
            : w.Archived ? "chat.waiting.archived" : w.Proposal is null ? "chat.waiting.draft" : "chat.waiting.proposal");
        var left = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                RecordsUi.Label("", kind + "　" + w.Title, wrap: true),
                RecordsUi.Label("", w.ProjectName + "　" + w.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), LeafMetrics.Small, wrap: true, token: "Muted"),
            },
        };
        if (w.Outdated) left.Children.Add(RecordsUi.Label("", _t("projects.note.proposal.outdated"), LeafMetrics.Small, wrap: true, token: "Warn"));
        var go = w.Archived ? RecordsUi.Button(Restore(i), _t("chat.waiting.restore"), LeafButtonKind.Secondary, _prefs, _english, () => _ = _chat.Restore(w))
            : RecordsUi.Button(Open(i), _t("chat.waiting.open"), LeafButtonKind.Secondary, _prefs, _english, () => _chat.Show(w));
        AutomationProperties.SetName(go, _t(w.Archived ? "chat.waiting.restore" : "chat.waiting.open") + "：" + kind + " " + w.Title);
        if (!w.Archived)
        {
            // pressing the text opens it too
            left.Background = Brushes.Transparent;
            left.Cursor = new Cursor(StandardCursorType.Hand);
            left.Tapped += (_, _) => _chat.Show(w);
        }
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        Grid.SetColumn(go, 1);
        row.Children.AddRange([left, go]);
        return row;
    }
}
