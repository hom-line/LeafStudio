extern alias leafcore;

using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

/// <summary>One program in the AI task manager: its line (name, state, processor, memory, Leaf) and, unfolded with the small arrow, what is
/// known about it. The same control stays while its values change, so the focus and what is unfolded stay too.</summary>
internal sealed class AiManagerLine : UserControl
{
    public const string FullColumns = "24,*,150,72,92,96", ShortColumns = "24,*,150,0,0,0";

    private readonly AiManagerWindow _window;
    private readonly Button _head;
    private readonly Avalonia.Controls.Shapes.Path _arrow;
    private readonly Grid _columns = new();
    private readonly TextBlock _name, _state, _cpu, _memory, _leaf;
    private readonly StackPanel _details = new() { Spacing = 4, Margin = new Thickness(36, 2, 8, 10), IsVisible = false };
    private readonly Dictionary<string, TextBlock> _values = [];
    private readonly WrapPanel _buttons = RecordsUi.Wrap();
    private string _shownButtons = "";

    public AiManagerLine(AiManagerWindow window, string key)
    {
        (_window, Key) = (window, key);
        _arrow = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M4,2 L9,7 L4,12"), Width = 14, Height = 14, StrokeThickness = 1.6, Stretch = Stretch.None, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = RelativePoint.Center,
        };
        _arrow[!Shape.StrokeProperty] = Leaf.Res("Muted");
        (_name, _state, _cpu, _memory, _leaf) = (Cell(AiManagerWindow.Names.Name(key), 1), Cell(AiManagerWindow.Names.State(key), 2), Cell("", 3, true), Cell("", 4, true), Cell(AiManagerWindow.Names.Leaf(key), 5));
        _name.TextTrimming = TextTrimming.CharacterEllipsis;
        _leaf.Margin = new Thickness(12, 0, 0, 0);
        _columns.Children.Add(_arrow);
        _head = new Button
        {
            Name = AiManagerWindow.Names.Row(key), Content = _columns, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(8, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(6),
        };
        _head.Click += (_, _) =>
        {
            Open = !Open;
            _window.Choose(this);
            // S6.83b-fix: a row opened at the bottom of the list shows its buttons (範圍, 提修改 …), not under the buttons of the window
            if (Open) Avalonia.Threading.Dispatcher.UIThread.Post(() => this.BringIntoView(), Avalonia.Threading.DispatcherPriority.Background);
        };
        Content = new StackPanel { Children = { _head, _details } };
        foreach (string part in new[] { "started", "folder", "projects", "last", "today", "count" })
        {
            var value = RecordsUi.Label(AiManagerWindow.Names.Detail(key, part), "", LeafMetrics.Small, wrap: true);
            _values[part] = value;
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("120,*") };
            line.Children.Add(RecordsUi.Label("", _window.T("ai.mgr." + part), LeafMetrics.Small, token: "Muted"));
            Grid.SetColumn(value, 1);
            line.Children.Add(value);
            _details.Children.Add(line);
        }
        _details.Children.Add(_buttons);
    }

    public string Key { get; }
    public AiManagerRow? Shown { get; private set; }
    public Button Head => _head;

    public bool Open
    {
        get => _details.IsVisible;
        set
        {
            _details.IsVisible = value;
            _arrow.RenderTransform = value ? new RotateTransform(90) : null;
            if (Shown is { } r) Say(r);
        }
    }

    public bool Chosen
    {
        set
        {
            if (value) _head[!BackgroundProperty] = Leaf.Res("CardHover");
            else _head.Background = Brushes.Transparent;
        }
    }

    private TextBlock Cell(string name, int column, bool number = false)
    {
        var cell = RecordsUi.Label(name);
        if (number) cell.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(cell, column);
        _columns.Children.Add(cell);
        return cell;
    }

    public void Update(AiManagerRow r, bool compact, bool partial)
    {
        Shown = r;
        string columns = compact ? ShortColumns : FullColumns;
        if (_columns.Tag as string != columns)
        {
            _columns.ColumnDefinitions = new ColumnDefinitions(columns);
            _columns.Tag = columns;
            foreach (var c in new[] { _cpu, _memory, _leaf }) c.IsVisible = !compact;
        }
        var p = r.Program;
        string none = p.Count == 0 ? "—" : _window.T("ai.mgr.unreadable");
        _name.Text = _window.NameOf(r);
        ToolTip.SetTip(_name, p.Exe.Length > 0 ? p.Exe : null);
        _state.Text = _window.T(r.State switch
        {
            AiManagerState.Waiting => "ai.mgr.waiting", AiManagerState.Running => "ai.app.running", AiManagerState.Idle => "ai.mgr.idle", AiManagerState.Paused => "ai.mgr.paused", _ => "ai.mgr.offline",
        }) + (r.Projects is { } d && d.Decide + d.Files > 0 ? "  " + _window.F("ai.mgr.decide.short", d.Decide + d.Files) : "");
        _state[!TextBlock.ForegroundProperty] = Leaf.Res(r.State switch { AiManagerState.Waiting or AiManagerState.Paused => "Warn", AiManagerState.Running => "Accent", AiManagerState.Idle => "Text", _ => "Muted" });
        ToolTip.SetTip(_state, _window.T(r.State switch
        {
            AiManagerState.Waiting => "ai.mgr.why.waiting", AiManagerState.Running => r.ByCall ? "ai.mgr.why.call" : "ai.mgr.why.cpu",
            AiManagerState.Idle => "ai.mgr.why.idle", AiManagerState.Paused => "ai.mgr.why.paused", _ => "ai.mgr.why.offline",
        }));
        _cpu.Text = p.Cpu is { } cpu ? cpu.ToString(cpu is > 0 and < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + "%" : p.Count > 0 && !p.Unreadable ? "…" : none;
        _memory.Text = p.Memory is { } m ? (m / 1048576.0).ToString("#,0", CultureInfo.InvariantCulture) + " MB" : none;
        ToolTip.SetTip(_memory, _window.T("ai.mgr.why.memory"));
        _leaf.Text = r.Program.Id == AiManagerWindow.LeafModel ? "Leaf" : _window.T(r.Connected ? "ai.row.connected" : r.Pairing is not null ? "ai.mgr.paired" : "ai.mgr.notpaired");
        Say(r);
        if (!Open) return;
        var now = DateTimeOffset.UtcNow;
        _values["started"].Text = p.Started is { } s ? _window.F("ai.mgr.started.at", s.ToLocalTime().ToString(s.ToLocalTime().Date == DateTime.Today ? "HH:mm" : "MM-dd HH:mm", CultureInfo.InvariantCulture), Lasting(now - s)) : none;
        _values["folder"].Text = r.Program.Id == AiManagerWindow.LeafModel ? _window.T("ai.mgr.folder.leaf") : r.Pairing is null ? _window.T("ai.mgr.folder.unknown")
            : r.Pairing.Scope.Folders.Count == 0 ? _window.T("ai.mgr.folder.none")
            : FolderOf(r) is { } f ? _window.F("ai.mgr.folder.last", f) : _window.F("ai.mgr.folder.may", string.Join("\n", r.Pairing.Scope.Folders.Select(x => FolderLine(r.Pairing.Scope, x, now))));
        _values["projects"].Text = r.Program.Id == AiManagerWindow.LeafModel ? "—" : r.Pairing is null ? _window.T("ai.mgr.folder.unknown") : ProjectsText(r.Projects ?? AiProjectsOf.None);
        _values["last"].Text = r.Today is { } t ? t.LastTime + "  " + _window.ToolName(t.LastTool) + (t.LastTarget.Length > 0 ? "  " + (r.Projects?.Names.GetValueOrDefault(t.LastTarget) is { } name ? "「" + name + "」" : t.LastTarget) : "") + (t.LastOk ? "" : "  " + _window.T("ai.mgr.notread")) : _window.T("ai.mgr.last.none");
        _values["today"].Text = r.Pairing is null ? "—" : _window.F("ai.mgr.today.of", r.Today?.Calls ?? 0, r.Today?.Refused ?? 0) + (partial ? "  " + _window.T("ai.mgr.today.partial") : "");
        _values["count"].Text = r.Group == AiManagerGroup.Others ? "—" : _window.F("ai.mgr.count.of", p.Count) + (p.Unreadable ? "  " + _window.T("ai.mgr.count.unreadable") : "");
        string buttons = string.Join("|", r.Pairing?.Id, r.Pairing?.Paused, p.App?.Id, p.Mine, p.Id, r.Projects?.Files > 0);
        if (buttons == _shownButtons) return;
        _shownButtons = buttons;
        _buttons.Children.Clear();
        if (r.Pairing is not null)
        {
            // S6.83 (H6 A): 暫停／繼續 instead of 中斷連線, which let it come back with its next call
            if (r.Pairing.Paused) Add("resume", "ai.resume", x => _window.Pause(x, false));
            else Add("pause", "ai.pause", x => _window.Pause(x, true));
            Add("projects", "ai.projects", x => _ = _window.EditProjects(x));
            Add("folders", "ai.folders", x => _ = _window.EditFolders(x));
            Add("folderedit", "ai.folders.edit", x => _ = _window.EditFolderAccess(x));          // S6.83b
            if (r.Projects?.Files > 0) Add("proposals", "ai.mgr.files.see", x => _ = _window.SeeProposals(x));
            Add("revoke", "ai.revoke", x => _ = _window.Revoke(x));
            Add("log", "ai.mgr.log.see", x => _window.ShowLog(x.Pairing?.Name));
        }
        else if (p.Id != AiManagerWindow.LeafModel) Add("how", "ai.mgr.how", _ => _window.How());
        if (p.App is not null) Add("dock", "ai.dock", x => _ = _window.Dock(x));
        if (p.Mine) Add("unpin", "ai.unpin", x => _window.Unpin(x));

        void Add(string what, string text, Action<AiManagerRow> act) =>
            _buttons.Children.Add(_window.Button(AiManagerWindow.Names.Button(Key, what), text, () => { if (Shown is { } row) act(row); }));
    }

    private void Say(AiManagerRow r) =>
        AutomationProperties.SetName(_head, _name.Text + "，" + _state.Text + "，" + (_leaf.IsVisible ? "CPU " + _cpu.Text + "，" + _memory.Text + "，" + _leaf.Text + "，" : "") + _window.T(Open ? "ai.mgr.open" : "ai.mgr.closed"));

    /// <summary>S6.83: its projects, one a line, and what waits for the person.</summary>
    private string ProjectsText(AiProjectsOf of)
    {
        var lines = of.Lines.Select(l => l.Until is { } until
            ? _window.F("ai.mgr.projects.line", l.Name, _window.T(AiProjectsDialog.AccessKey(l.Access)), until.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            : _window.F("ai.mgr.projects.above", l.Name, _window.T(AiProjectsDialog.AccessKey(l.Access)))).ToList();
        if (lines.Count == 0) lines.Add(_window.T("ai.mgr.projects.none"));
        if (of.Decide > 0) lines.Add(_window.F("ai.mgr.decide", of.Decide));
        if (of.Files > 0) lines.Add(_window.F("ai.mgr.decide.files", of.Files));          // S6.83b
        return string.Join("\n", lines);
    }

    /// <summary>S6.83b: a folder, and until when it may propose changes there.</summary>
    private string FolderLine(AiScope scope, string folder, DateTimeOffset now) => scope.EditUntil(folder, now) is { } until
        ? _window.F("ai.mgr.folder.edit", folder, until.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : folder;

    /// <summary>The folder it was given that the last thing it read is in.</summary>
    private static string? FolderOf(AiManagerRow r) => r.Today is { LastTarget.Length: > 0 } t
        ? r.Pairing!.Scope.Folders.FirstOrDefault(f => t.LastTarget.Equals(f, StringComparison.OrdinalIgnoreCase) || t.LastTarget.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) : null;

    private string Lasting(TimeSpan t) => t < TimeSpan.FromMinutes(1) ? _window.F("ai.mgr.for.s", Math.Max(0, (int)t.TotalSeconds))
        : t < TimeSpan.FromHours(1) ? _window.F("ai.mgr.for.m", (int)t.TotalMinutes)
        : t < TimeSpan.FromDays(1) ? _window.F("ai.mgr.for.h", (int)t.TotalHours, t.Minutes) : _window.F("ai.mgr.for.d", (int)t.TotalDays, t.Hours);
}
