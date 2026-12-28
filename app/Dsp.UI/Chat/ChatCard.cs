extern alias leafcore;

using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.UI.Chat;

/// <summary>S6.34 (H1-H3 A): the settings page's section Leaf Chat 對接, under its switch.</summary>
internal sealed class ChatCard : UserControl
{
    public static class Names
    {
        public const string Card = "ChatCard", On = "Chat_on", Off = "Chat_off", State = "ChatState", Error = "ChatError", Pair = "ChatPair", Code = "ChatCode",
            CodeCancel = "ChatCodeCancel", Ask = "ChatAsk", Allow = "ChatAllow", Refuse = "ChatRefuse", Stop = "ChatStop", Revoke = "ChatRevoke", Ending = "ChatEnding",
            Renew = "ChatRenew", Projects = "ChatProjects", Mark = "ChatMark";
        public static string Read(int i) => "ChatRead" + i.ToString(CultureInfo.InvariantCulture);
        public static string Write(int i) => "ChatWrite" + i.ToString(CultureInfo.InvariantCulture);
        public static string Cloud(int i) => "ChatCloud" + i.ToString(CultureInfo.InvariantCulture);
        // S6.39 (S5 A)
        public static string Skills(int i) => "ChatSkills" + i.ToString(CultureInfo.InvariantCulture);
        public static string SkillList(int i) => "ChatSkillList" + i.ToString(CultureInfo.InvariantCulture);
    }

    private readonly ChatBridge _chat;
    private readonly Func<string, string> _t;
    private readonly UiPrefs _prefs;
    private readonly bool _english;
    private readonly StackPanel _top = new() { Spacing = 10 }, _rows = new() { Name = Names.Projects, Spacing = 6 };
    private readonly Control _projects;
    private object? _topShown;
    private IReadOnlyList<BridgeProject>? _rowsShown;

    public ChatCard(ChatBridge chat, Func<string, string> text, UiPrefs prefs, bool english)
    {
        (_chat, _t, _prefs, _english) = (chat, text, prefs, english);
        Confirm = q => RecordsUi.Ask(this, text("chat.card"), q, text, prefs, english);
        _projects = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                RecordsUi.Label("", text("chat.projects"), wrap: true),
                RecordsUi.Label("", text("chat.projects.about"), LeafMetrics.Small, wrap: true, token: "Muted"),
                new ScrollViewer { MaxHeight = 420, Content = _rows },
            },
        };
        Content = new StackPanel { Spacing = 12, Children = { _top, _projects } };
        Build();
    }

    /// <summary>Asks a yes / no question; tests replace it.</summary>
    public Func<string, Task<bool>> Confirm { get; set; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _chat.Changed += Build;
        _ = _chat.Reload();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _chat.Changed -= Build;
        base.OnDetachedFromVisualTree(e);
    }

    private string F(string key, params object[] values) => string.Format(CultureInfo.InvariantCulture, _t(key), values);

    private LeafButton Button(string name, string key, Action action, LeafButtonKind kind = LeafButtonKind.Secondary) =>
        RecordsUi.Button(name, _t(key), kind, _prefs, _english, action);

    /// <summary>Only what changed is built again, so that the focus and the place in the list stay.</summary>
    private void Build()
    {
        object top = (_chat.On, _chat.Busy, _chat.Error, _chat.Connected > 0, _chat.PairedWith, _chat.Code, (_chat.Asking, _chat.Projects.Count(p => p.Readable), Writable), _chat.Ending.Count);
        if (!top.Equals(_topShown))
        {
            _topShown = top;
            BuildTop();
        }
        _projects.IsVisible = _chat.On && !_chat.Busy && _chat.Error is null;
        if (_rowsShown is not null && _rowsShown.SequenceEqual(_chat.Projects)) return;
        _rowsShown = _chat.Projects;
        _rows.Children.Clear();
        if (_chat.Projects.Count == 0) _rows.Children.Add(RecordsUi.Label("", _t("chat.projects.none"), LeafMetrics.Small, token: "Muted"));
        for (int i = 0; i < _chat.Projects.Count; i++) _rows.Children.Add(Row(i, _chat.Projects[i]));
    }

    private int Writable => _chat.Projects.Count(CanWrite);

    private static bool CanWrite(BridgeProject p) => p.Readable && (p.Write || p.WriteInherited);

    private void BuildTop()
    {
        _top.Children.Clear();
        if (_chat.Error is { } error) _top.Children.Add(RecordsUi.Label(Names.Error, error, wrap: true, token: "Warn"));
        if (_chat.On)
        {
            string state = _chat.Busy ? _t("chat.state.starting") : _chat.PairedWith is not { } with ? _t("chat.state.unpaired")
                : F(_chat.Connected > 0 ? "chat.state.connected" : "chat.state.waiting", ChatBridge.NameOf(with));
            _top.Children.Add(RecordsUi.Label(Names.State, state, wrap: true));
        }
        if (_chat.Asking is { } asking)
        {
            _top.Children.Add(RecordsUi.Label(Names.Ask, F("chat.ask", ChatBridge.NameOf(asking), _chat.Projects.Count(p => p.Readable)) + (Writable > 0 ? F("chat.ask.write", Writable) : ""), wrap: true));
            _top.Children.Add(RecordsUi.Wrap(Button(Names.Refuse, "chat.refuse", () => _chat.Answer(false)), Button(Names.Allow, "chat.allow", () => _chat.Answer(true), LeafButtonKind.Primary)));
        }
        else if (_chat.Code is { } code)
        {
            var digits = RecordsUi.Label(Names.Code, code[..3] + " " + code[3..], 30);
            digits.FontWeight = FontWeight.SemiBold;
            AutomationProperties.SetName(digits, string.Join(' ', code.ToCharArray()));
            _top.Children.Add(digits);
            _top.Children.Add(RecordsUi.Label("", _t("chat.code.about"), LeafMetrics.Small, wrap: true, token: "Muted"));
        }
        var buttons = RecordsUi.Wrap();
        if (_chat is { On: true, Busy: false, Asking: null })
        {
            if (_chat.Code is not null) buttons.Children.Add(Button(Names.CodeCancel, "chat.code.cancel", _chat.EndPairing));
            else if (_chat.Error is null) buttons.Children.Add(Button(Names.Pair, _chat.PairedWith is null ? "chat.pair" : "chat.pair.again", _chat.BeginPairing, LeafButtonKind.Primary));
            buttons.Children.Add(Button(Names.Stop, "chat.stop", () => _ = _chat.SetOn(false)));
        }
        if (_chat.Used && !_chat.Busy)
            buttons.Children.Add(Button(Names.Revoke, "chat.revoke", async () =>
            {
                if (await Confirm(_t("chat.revoke.ask"))) await _chat.RevokeAll();
            }));
        if (buttons.Children.Count > 0) _top.Children.Add(buttons);
        if (_chat.Ending.Count > 0)
            _top.Children.Add(RecordsUi.Wrap(RecordsUi.Label(Names.Ending, F("chat.ending", _chat.Ending.Count), wrap: true, token: "Warn"), Button(Names.Renew, "chat.renew", () => _ = _chat.Renew())));
    }

    /// <summary>Asks first when projects below it are opened too.</summary>
    private async Task<bool> ConfirmBelow(string key, BridgeProject p)
    {
        var below = _chat.Below(p);
        string list = string.Join("\n", below.Take(20).Select(b => "・" + b.Name)) + (below.Count > 20 ? "\n…" : "");
        return below.Count == 0 || await Confirm(F(key, p.Name, below.Count, list));
    }

    private Control Row(int i, BridgeProject p)
    {
        var read = RecordsUi.Check(Names.Read(i), _t("chat.read"));
        AutomationProperties.SetName(read, p.Name + "：" + _t("chat.read"));
        (read.IsChecked, read.IsEnabled) = (p.Readable, p.Until is not null || !p.Inherited);
        read.Click += async (_, _) =>
        {
            bool on = read.IsChecked == true;
            if (on && !await ConfirmBelow("chat.read.ask", p))
            {
                read.IsChecked = false;
                return;
            }
            _rowsShown = null;        // a change that failed shows the old state again
            await _chat.SetRead(p.Id, on);
        };
        // S6.35 (Q2 A)
        var write = RecordsUi.Check(Names.Write(i), _t("chat.write"));
        AutomationProperties.SetName(write, p.Name + "：" + _t("chat.write"));
        (write.IsChecked, write.IsEnabled) = (CanWrite(p), p.Readable && (p.Write || !p.WriteInherited));
        write.Click += async (_, _) =>
        {
            bool on = write.IsChecked == true;
            if (on && !await ConfirmBelow("chat.write.ask", p))
            {
                write.IsChecked = false;
                return;
            }
            _rowsShown = null;
            await _chat.SetWrite(p.Id, on);
        };
        var cloud = RecordsUi.Check(Names.Cloud(i), _t("chat.cloud"));
        AutomationProperties.SetName(cloud, p.Name + "：" + _t("chat.cloud"));
        (cloud.IsChecked, cloud.IsEnabled) = (p.Cloud && p.Readable, p.Readable);
        cloud.Click += async (_, _) =>
        {
            _rowsShown = null;
            await _chat.SetCloud(p.Id, cloud.IsChecked == true);
        };
        var name = RecordsUi.Label("", p.Name);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(name, p.Workspace + " / " + p.Name);
        var left = new StackPanel { Children = { name } };
        string until = p.Until is { } t ? F("chat.until", t.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : p.Inherited ? _t("chat.inherited") : "";
        if (until.Length > 0) left.Children.Add(RecordsUi.Label("", until, LeafMetrics.Small, token: "Muted"));
        // three boxes do not fit beside the name
        var row = new StackPanel { Margin = new Thickness(p.Depth * 18, 0, 14, 6), Children = { left, RecordsUi.Wrap(read, write, cloud) } };
        if (p.Readable) _ = AddSkills(i, p, row);
        return row;
    }

    /// <summary>S6.39 (S5 A): how many Skills Leaf Chat sees in this project; the button shows their names and descriptions. Read away from
    /// the window; nothing can be changed here.</summary>
    private async Task AddSkills(int i, BridgeProject p, StackPanel row)
    {
        var found = await _chat.Skills(p.Id);
        if (!_rows.Children.Contains(row)) return;            // the list was built again meanwhile
        if (found is null)
        {
            row.Children.Add(RecordsUi.Label("", _t("chat.skills.failed"), LeafMetrics.Small, token: "Muted"));
            return;
        }
        if (found.Skills.Count == 0) return;
        var list = new StackPanel { Name = Names.SkillList(i), Spacing = 4, IsVisible = false, Margin = new Thickness(12, 2, 0, 4) };
        list.Children.Add(RecordsUi.Label("", _t("chat.skills.about"), LeafMetrics.Small, wrap: true, token: "Muted"));
        foreach (var s in found.Skills)
        {
            string line = s.Name + (s.Name == s.Folder ? "" : "（" + s.Folder + "）") + (s.Why is { } why ? " " + _t("chat.skills.why." + why) : s.Description.Length > 0 ? "：" + s.Description : "");
            list.Children.Add(RecordsUi.Label("", line, LeafMetrics.Small, wrap: true));
        }
        string count = found.More ? F("chat.skills.more", found.Skills.Count) : F("chat.skills", found.Skills.Count);
        var button = RecordsUi.Button(Names.Skills(i), count, LeafButtonKind.Secondary, _prefs, _english, () => list.IsVisible = !list.IsVisible);
        AutomationProperties.SetName(button, p.Name + "：" + count);
        row.Children.Add(RecordsUi.Wrap(button));
        row.Children.Add(list);
    }
}

/// <summary>S6.34 (H6 A): what Leaf Chat did in the last 90 days, on the 紀錄 page.</summary>
internal sealed class ChatLogView : UserControl
{
    public const string ViewName = "ChatLog", List = "ChatLogList", Back = "ChatLogBack", Open = "ChatLogOpen", Waiting = "ChatLogWaiting";

    private readonly ChatBridge _chat;
    private readonly Func<string, string> _t;
    private readonly ListBox _list = new() { Name = List };
    private readonly TextBlock _status;

    public ChatLogView(ChatBridge chat, Func<string, string> text, UiPrefs? prefs, bool english, Action back, Action waiting)
    {
        (_chat, _t) = (chat, text);
        Name = ViewName;
        var title = RecordsUi.Label("", text("chat.log"), 19);
        title.FontWeight = FontWeight.SemiBold;
        _status = RecordsUi.Label("", text("chat.log.about"), LeafMetrics.Small, wrap: true, token: "Muted");
        _list[!ListBox.BackgroundProperty] = Design.Leaf.Res("Card");
        AutomationProperties.SetName(_list, text("chat.log"));
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(12, 6, 12, 10) };
        Grid.SetRow(_list, 1);
        Grid.SetRow(_status, 2);
        root.Children.AddRange([RecordsUi.Wrap(RecordsUi.Button(Back, text("chat.log.back"), LeafButtonKind.Secondary, prefs, english, back), title,
            RecordsUi.Button(Waiting, text("chat.waiting"), LeafButtonKind.Secondary, prefs, english, waiting)), _list, _status]);
        Content = root;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ = Load();
    }

    private async Task Load()
    {
        var rows = await _chat.Log();
        _list.ItemsSource = rows?.Select(Line).ToList();
        _status.Text = _t(rows is null ? "chat.log.failed" : rows.Count == 0 ? "chat.log.none" : "chat.log.about");
    }

    /// <summary>When, what, how it ended, where, with which model, and on what (IDs, no names). An action this version does not
    /// know is shown as it is.</summary>
    private string Line(BridgeLogRow r)
    {
        string action = BridgeContract.Actions.Contains(r.Action) || r.Action is BridgeContract.Undo or BridgeContract.WorkdirOffer ? _t("chat.action." + r.Action) : r.Action;
        // S6.39, after agy's review: read as JSON (a Skill's folder name may have a backslash or a quote in it)
        string targets;
        try { targets = JsonNode.Parse(r.Targets) is JsonArray list ? string.Join(",", list.Select(x => x?.GetValueKind() == System.Text.Json.JsonValueKind.String ? (string)x! : "")) : ""; }
        catch (System.Text.Json.JsonException) { targets = r.Targets; }
        return string.Join("　", new[]
        {
            r.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), action, _t("chat.status." + r.Status) + (r.Error is { } code ? "（" + code + "）" : ""),
            r.Project ?? "", r.Model + "（" + _t(r.Cloud ? "chat.model.cloud" : "chat.model.local") + "）", targets,
        }.Where(s => s.Length > 0));
    }
}
