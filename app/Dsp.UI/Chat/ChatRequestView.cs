extern alias leafcore;

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Chat;

/// <summary>S6.37 (Y4, Y5 A): one request of Leaf Chat, every step with its whole path; 不同意 and 同意, then the results and 復原. It stays
/// with its request: when that ends, another one does not take its place under the pointer.</summary>
internal sealed class ChatRequestView : UserControl
{
    public const string ViewName = "ChatRequest", Back = "ChatRequestBack", List = "ChatRequestList", Status = "ChatRequestStatus", Who = "ChatRequestWho",
        Refuse = "ChatRequestRefuse", Agree = "ChatRequestAgree", Undo = "ChatRequestUndo";
    public static string Step(int i) => "ChatRequestStep" + i.ToString(CultureInfo.InvariantCulture);

    private readonly ChatBridge _chat;
    private readonly ChatTask _task;
    private readonly Func<string, string> _t;
    private readonly StackPanel _rows = new() { Name = List, Spacing = 10, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _status;
    private readonly LeafButton _refuse, _agree, _undo;
    private object? _shown;

    public ChatRequestView(ChatBridge chat, ChatTask task, Func<string, string> text, UiPrefs? prefs, bool english, Action back)
    {
        (_chat, _task, _t) = (chat, task, text);
        Name = ViewName;
        var r = task.Request;
        var title = RecordsUi.Label("", text(r.Export is null ? "chat.request.files" : "chat.request.export"), 19);
        title.FontWeight = FontWeight.SemiBold;
        var who = RecordsUi.Label(Who, string.Format(CultureInfo.InvariantCulture, text("chat.request.who"), ChatBridge.NameOf(r.Client), r.ProjectName, r.Model, text(r.Cloud ? "chat.model.cloud" : "chat.model.local")),
            LeafMetrics.Small, wrap: true, token: "Muted");
        _status = RecordsUi.Label(Status, "", wrap: true);
        _refuse = RecordsUi.Button(Refuse, text("chat.request.refuse"), LeafButtonKind.Secondary, prefs, english, () => _chat.Decide(_task, false));
        _agree = RecordsUi.Button(Agree, text("chat.request.agree"), LeafButtonKind.Primary, prefs, english, () => _chat.Decide(_task, true));
        _undo = RecordsUi.Button(Undo, text("chat.request.undo"), LeafButtonKind.Secondary, prefs, english, () => _ = _chat.PutBack(_task));
        var scroll = new ScrollViewer { Content = _rows };
        var bottom = new StackPanel { Spacing = 8, Children = { _status, RecordsUi.Wrap(_refuse, _agree, _undo) } };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(12, 6, 12, 10) };
        Grid.SetRow(who, 1);
        Grid.SetRow(scroll, 2);
        Grid.SetRow(bottom, 3);
        root.Children.AddRange([RecordsUi.Wrap(RecordsUi.Button(Back, text("chat.request.list"), LeafButtonKind.Secondary, prefs, english, back), title), who, scroll, bottom]);
        Content = root;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _chat.Changed += Build;
        Build();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _chat.Changed -= Build;
        base.OnDetachedFromVisualTree(e);
    }

    private void Build()
    {
        object now = (_task.State, _task.Carried, _task.Back, _task.PuttingBack);
        if (now.Equals(_shown)) return;
        _shown = now;
        _refuse.IsVisible = _agree.IsVisible = _task.State == ChatTaskState.Waiting;
        _undo.IsVisible = _task.HasToPutBack;
        _undo.IsEnabled = !_task.PuttingBack;
        _status.Text = _chat.Summary(_task) + (_task.HasToPutBack ? "\n" + _t("chat.request.undo.about") : "");
        _rows.Children.Clear();
        if (_task.Request.Export is { } e)
        {
            _rows.Children.Add(RecordsUi.Label(Step(0), string.Format(CultureInfo.InvariantCulture, _t("chat.request.export.step"), e.Title, e.Revision, e.To), wrap: true));
            return;
        }
        var steps = _task.Request.Steps!;
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            string what = (i + 1).ToString(CultureInfo.InvariantCulture) + ". " + _t("chat.request.op." + s.Op.ToString().ToLowerInvariant());
            var row = new StackPanel { Children = { RecordsUi.Label(Step(i), what + "\n" + (s.From is { } from ? from + "\n→ " : "") + s.To, wrap: true) } };
            string? how = _task.Back?[i] is { } b ? b.Outcome == ItemOutcome.Done ? _t("chat.request.item.back") : Why("chat.request.item.notback", b)
                : _task.Carried?.Items[i] is { } r ? r.Outcome switch { ItemOutcome.Done => _t("chat.request.item.done"), ItemOutcome.Skipped => _t("chat.request.item.skipped"), _ => Why("chat.request.item.failed", r) }
                : s.Taken ? _t("chat.request.item.taken") : null;
            if (how is not null) row.Children.Add(RecordsUi.Label("", how, LeafMetrics.Small, wrap: true, token: s.Taken || _task.Carried?.Items[i].Outcome == ItemOutcome.Failed ? "Warn" : "Muted"));
            _rows.Children.Add(row);
        }
    }

    private string Why(string key, ItemResult r) => string.Format(CultureInfo.InvariantCulture, _t(key), r.Failure?.Code ?? "");
}
