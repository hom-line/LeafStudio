extern alias leafcore;

using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

/// <summary>S6.82c (F1-F6 A): AI 工作管理員, a window of its own like Windows' Task Manager: the AI programs of this computer in two
/// groups (應用程式, 命令列 CLI), their state, and unfolded what is known of each; 紀錄; 較少詳細資料. It looks every 2 seconds, not on the
/// window's thread, and only while it can be seen. Nothing here ends a program (F6 A): 中斷連線 cuts its connection with Leaf Studio.</summary>
internal sealed class AiManagerWindow : Window
{
    public const string LeafModel = "leaf-model";

    public static class Names
    {
        public const string Window = "AiManagerWindow", Tabs = "AiMgrTabs", Programs = "AiMgrPrograms", LogTab = "AiMgrLogTab", Log = "AiMgrLog", LogAll = "AiMgrLogAll", LogOf = "AiMgrLogOf", RulesTab = "AiMgrRulesTab", Rules = "AiMgrRules",
            Compact = "AiMgrCompact", Cut = "AiMgrCut", Find = "AiMgrFind", Add = "AiMgrAdd", Error = "AiMgrError", Docked = "AiMgrDocked", Undock = "AiMgrUndock", List = "AiMgrList", Looking = "AiMgrLooking";
        public static string Sort(string column) => "AiMgrSort_" + column;
        public static string Group(AiManagerGroup g) => "AiMgrGroup_" + g;
        public static string Row(string key) => "AiMgrRow_" + key;
        public static string Name(string key) => "AiMgrName_" + key;
        public static string State(string key) => "AiMgrState_" + key;
        public static string Leaf(string key) => "AiMgrLeaf_" + key;
        public static string Detail(string key, string part) => "AiMgr_" + part + "_" + key;
        public static string Button(string key, string what) => "AiMgrDo_" + what + "_" + key;
    }

    private static readonly string[] Columns = ["name", "state", "cpu", "memory", "leaf"];
    public static readonly TimeSpan Pace = TimeSpan.FromSeconds(2);

    private readonly AiPrograms _ai;
    private readonly ShellSettings _settings;
    private readonly UiPrefs _prefs;
    private readonly Action _how;
    private readonly Dictionary<string, AiManagerLine> _lines = [];
    private readonly Dictionary<AiManagerGroup, (TextBlock Title, StackPanel Lines, StackPanel All)> _groups = [];
    private readonly Dictionary<string, Button> _sorts = [];
    private StackPanel _list = new();
    private Grid _header = new();
    private TabControl _tabs = new();
    private TextBlock _log = new(), _error = new(), _looking = new(), _docked = new(), _logOf = new();
    private Control _dockedLine = new Panel(), _tools = new Panel();
    private Button? _compactButton, _cut, _logAll;
    private bool _english, _busy, _again, _closed, _compact, _down;
    private string _sort = "";
    private string? _logOnly, _chosen;
    private AiSeen _seen = AiSeen.Nothing;
    private AiManagerRows? _rows;
    private PixelRect? _normal;
    private Size _normalSize;

    public AiManagerWindow(AiPrograms ai, ShellSettings settings, UiPrefs prefs, Func<string, string> text, bool english, Action how)
    {
        (_ai, _settings, _prefs, T, _english, _how) = (ai, settings, prefs, text, english, how);
        Name = Names.Window;
        (Width, Height, MinWidth, MinHeight) = (720, 520, 320, 240);
        this[!BackgroundProperty] = Leaf.Res("Page");
        Confirm = q => RecordsUi.Ask(this, T("ai.mgr.title"), q, T, _prefs, _english);
        Restore();
        Build();
        Opened += (_, _) =>
        {
            _ai.Changed += OnChanged;
            Pacing(true);
            Refresh(true, again: true);
        };
        PositionChanged += (_, _) => Remember();
        SizeChanged += (_, _) => Remember();
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) Seen(); };
        Closing += (_, _) => SavePlace();
        Closed += (_, _) =>
        {
            _closed = true;
            Pacing(false);
            _ai.Changed -= OnChanged;
        };
        AddHandler(KeyDownEvent, OnArrows, RoutingStrategies.Bubble);
    }

    public Func<string, string> T { get; }
    public string F(string key, params object?[] values) => string.Format(CultureInfo.InvariantCulture, T(key), values);

    /// <summary>Asks a yes / no question; tests replace it.</summary>
    public Func<string, Task<bool>> Confirm { get; set; }

    /// <summary>Asks for a program's file (加入程式…); tests replace it.</summary>
    public Func<Task<string?>>? PickProgram { get; set; }

    /// <summary>How often the computer was looked at (tests: not while minimized or closed).</summary>
    internal int Looks { get; private set; }
    internal bool Compact => _compact;
    internal AiManagerRows? Rows => _rows;

    public LeafButton Button(string name, string key, Action action, LeafButtonKind kind = LeafButtonKind.Secondary) => RecordsUi.Button(name, T(key), kind, _prefs, _english, action);

    // ------------------------------------------------------------------ its place

    private void Restore()
    {
        if (_settings.LoadAiManagerWindow() is not [var left, var top, var width, var height, var big, var small]) return;
        _compact = small == 1;
        (Width, Height) = (Math.Clamp(width, 320, 4000), Math.Clamp(height, 240, 3000));
        _normalSize = new Size(Width, Height);
        // only where a screen still is: its title bar must be reachable
        var at = new PixelPoint(left, top);
        if (Screens.All.Any(s => s.WorkingArea.Contains(new PixelPoint(left + 60, top + 10))))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = at;
            _normal = new PixelRect(at, new PixelSize(1, 1));
        }
        if (big == 1) WindowState = WindowState.Maximized;
    }

    private void Remember()
    {
        if (WindowState != WindowState.Normal || !IsVisible || ClientSize.Width < 1) return;
        _normal = new PixelRect(Position, new PixelSize(1, 1));
        _normalSize = ClientSize;
    }

    private void SavePlace()
    {
        Remember();
        if (_normal is not { } at || _normalSize.Width < 1) return;
        try { _settings.SaveAiManagerWindow([at.X, at.Y, (int)_normalSize.Width, (int)_normalSize.Height, WindowState == WindowState.Maximized ? 1 : 0, _compact ? 1 : 0]); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }          // only its place: not worth a message
    }

    private void Seen()
    {
        if (_closed || !IsVisible) return;
        if (WindowState == WindowState.Minimized) Pacing(false);
        else if (!_pacing)
        {
            Pacing(true);
            Refresh(true);
        }
    }

    private bool _pacing;
    private int _round;

    /// <summary>Every <see cref="Pace"/> while it can be seen.</summary>
    private void Pacing(bool on)
    {
        _pacing = on;
        int round = ++_round;
        if (on) Next();

        void Next() => AiAllowDialog.After(Pace, () =>
        {
            if (round != _round) return;
            Refresh(true);
            Next();
        });
    }

    // ------------------------------------------------------------------ what is drawn once (and again in another language)

    public void Rebuild(bool english)
    {
        _english = english;
        var open = _lines.Where(l => l.Value.Open).Select(l => l.Key).ToHashSet();
        int tab = _tabs.SelectedIndex;
        _lines.Clear();
        _groups.Clear();
        _sorts.Clear();
        Build();
        _tabs.SelectedIndex = tab;
        Draw();
        foreach (string key in open) if (_lines.TryGetValue(key, out var l)) l.Open = true;
        Draw();
    }

    private void Build()
    {
        Title = DuplexScanPDF.Dsp.TestTitle.Of(T("ai.mgr.title"));
        _error = RecordsUi.Label(Names.Error, "", wrap: true, token: "Warn");
        _error.IsVisible = false;
        _docked = RecordsUi.Label(Names.Docked, "", wrap: true);
        _dockedLine = RecordsUi.Wrap(_docked, Button(Names.Undock, "ai.undock", () => _ai.Desk?.Undock()));
        _dockedLine.IsVisible = false;
        _header = new Grid { Margin = new Thickness(8, 0) };
        for (int i = 0; i < Columns.Length; i++)
        {
            string column = Columns[i];
            var b = new Button
            {
                Name = Names.Sort(column), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(i == 4 ? 12 : 0, 4, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = i is 2 or 3 ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            };
            b.Click += (_, _) => SortBy(column);
            Grid.SetColumn(b, i + 1);
            _sorts[column] = b;
            _header.Children.Add(b);
        }
        _list = new StackPanel { Name = Names.List, Spacing = 2 };
        _looking = RecordsUi.Label(Names.Looking, T("ai.apps.finding"), LeafMetrics.Small, token: "Muted");
        _list.Children.Add(_looking);
        foreach (var g in Enum.GetValues<AiManagerGroup>())
        {
            var title = RecordsUi.Label(Names.Group(g), "", LeafMetrics.Small, token: "Muted");
            title.Margin = new Thickness(8, 8, 0, 2);
            var lines = new StackPanel();
            var all = new StackPanel { Children = { title, lines }, IsVisible = false };
            _groups[g] = (title, lines, all);
            _list.Children.Add(all);
        }
        _tools = RecordsUi.Wrap(Button(Names.Find, "ai.apps.find", () => Refresh(true, again: true)), Button(Names.Add, "ai.apps.add", () => _ = AddProgram()));
        var programs = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (c, side) in new (Control, Dock)[] { (_error, Avalonia.Controls.Dock.Top), (_dockedLine, Avalonia.Controls.Dock.Top), (_header, Avalonia.Controls.Dock.Top), (_tools, Avalonia.Controls.Dock.Bottom) })
        {
            DockPanel.SetDock(c, side);
            programs.Children.Add(c);
        }
        programs.Children.Add(new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });

        var log = new SelectableTextBlock { Name = Names.Log, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace"), FontSize = LeafMetrics.Small };
        log[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        _log = log;
        _logOf = RecordsUi.Label(Names.LogOf, "", LeafMetrics.Small, wrap: true, token: "Muted");
        _logAll = Button(Names.LogAll, "ai.mgr.log.all", () => ShowLog(null));
        var record = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var top = RecordsUi.Wrap(_logOf, _logAll);
        DockPanel.SetDock(top, Avalonia.Controls.Dock.Top);
        record.Children.Add(top);
        record.Children.Add(new ScrollViewer { Content = _log });
        _tabs = new TabControl
        {
            Name = Names.Tabs, Padding = new Thickness(0),
            Items =
            {
                new TabItem { Name = Names.Programs, Header = Header("ai.mgr.programs"), Content = programs },
                new TabItem { Name = Names.LogTab, Header = Header("ai.mgr.log"), Content = record },
                new TabItem { Name = Names.RulesTab, Header = Header("ai.mgr.rules"), Content = RulesPage() },          // V1.0.0 (R3 A)
            },
        };
        _compactButton = Button(Names.Compact, "ai.mgr.less", ToggleCompact, LeafButtonKind.Secondary);
        // S6.83 (H6 A): 暫停／繼續 the chosen program (中斷連線 let it come back with its next call)
        _cut = Button(Names.Cut, "ai.pause", () => { if (ChosenRow is { Pairing: { } p } r) Pause(r, !p.Paused); });
        ToolTip.SetTip(_cut, T("ai.mgr.cut.tip"));
        var foot = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(_compactButton, Avalonia.Controls.Dock.Left);
        DockPanel.SetDock(_cut, Avalonia.Controls.Dock.Right);
        foot.Children.Add(_compactButton);
        foot.Children.Add(_cut);
        var page = new DockPanel { Margin = new Thickness(12, 8) };
        DockPanel.SetDock(foot, Avalonia.Controls.Dock.Bottom);
        page.Children.Add(foot);
        page.Children.Add(_tabs);
        Content = page;
        ShowCompact();
        ShowSort();
    }

    /// <summary>V1.0.0 (R3, R4 A): the rules every AI program gets, to read only: Chinese for a Chinese interface, else the English the AI gets.</summary>
    private Control RulesPage()
    {
        bool zh = !_english;
        var text = new SelectableTextBlock
        {
            Name = Names.Rules, TextWrapping = TextWrapping.Wrap, FontSize = LeafMetrics.Small, Margin = new Thickness(0, 8, 0, 0),
            Text = zh ? leafcore::Leaf.Bridge.AiLinkContract.RulesZh : leafcore::Leaf.Bridge.AiLinkContract.Rules,
        };
        text[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        var page = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        page.Children.Add(RecordsUi.Label("AiMgrRulesNote", T("ai.mgr.rules.note"), LeafMetrics.Small, wrap: true, token: "Muted"));
        page.Children.Add(text);
        return new ScrollViewer { Content = page, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    private TextBlock Header(string key) => new() { Text = T(key), [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body) };

    private void ToggleCompact()
    {
        _compact = !_compact;
        ShowCompact();
        Draw();
    }

    private void ShowCompact()
    {
        _header.ColumnDefinitions = new ColumnDefinitions(_compact ? AiManagerLine.ShortColumns : AiManagerLine.FullColumns);
        foreach (string c in new[] { "cpu", "memory", "leaf" }) _sorts[c].IsVisible = !_compact;
        _tools.IsVisible = !_compact;
        if (_tabs.Items[1] is TabItem log) log.IsVisible = !_compact;
        if (_tabs.Items[2] is TabItem rules) rules.IsVisible = !_compact;
        if (_compact)
        {
            _tabs.SelectedIndex = 0;
            foreach (var l in _lines.Values) l.Open = false;
        }
        if (_compactButton?.Name is null) return;
        // the button says what it does next
        var next = Button(Names.Compact, _compact ? "ai.mgr.more" : "ai.mgr.less", ToggleCompact);
        DockPanel.SetDock(next, Avalonia.Controls.Dock.Left);
        if (_compactButton.Parent is DockPanel foot)
        {
            bool focused = _compactButton.IsFocused;
            foot.Children[foot.Children.IndexOf(_compactButton)] = next;
            if (focused) next.Focus();
        }
        _compactButton = next;
    }

    // ------------------------------------------------------------------ looking

    private void OnChanged() => Refresh(false);

    /// <summary><paramref name="look"/>: the computer's processes too; else only what Leaf Studio itself knows changed.
    /// One at a time; asked meanwhile, it is done once more after.</summary>
    private async void Refresh(bool look, bool again = false)
    {
        if (_closed || WindowState == WindowState.Minimized && !again) return;
        if (_busy)
        {
            _again = true;
            _findAgain |= again;
            return;
        }
        _busy = true;
        again |= _findAgain;
        _findAgain = false;
        try
        {
            if (look || again) Looks++;
            var before = _seen;
            (_seen, _rows, string log) = await Task.Run(() =>
            {
                var seen = (look || again) && _ai.Desk is { } desk ? desk.Programs(again) : before;
                return (seen, _ai.Rows(seen), LogText());
            });
            if (_closed) return;
            _looking.IsVisible = false;
            Draw();
            if (_log.Text != log) _log.Text = log;          // only when it changed: what the person marked stays marked
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception) { }
        finally { _busy = false; }
        if (!_again || _closed) return;
        _again = false;
        AiAllowDialog.After(TimeSpan.FromMilliseconds(300), () => Refresh(false));
    }

    private bool _findAgain;

    private string LogText()
    {
        string? only = _logOnly;
        var lines = _ai.Recent(200).Where(l => only is null || l.Split('\t') is { Length: > 1 } c && string.Equals(c[1], only, StringComparison.OrdinalIgnoreCase)).Reverse().ToList();
        return lines.Count > 0 ? string.Join("\n", lines.Select(l => l.Replace("\t", "  "))) : T("ai.log.none");
    }

    internal void Draw()
    {
        _docked.Text = _ai.Desk?.Docked is { } d ? F("ai.dock.on", d) : "";
        _dockedLine.IsVisible = _docked.Text.Length > 0;
        _logOf.Text = _logOnly is { } only ? F("ai.mgr.log.of", only) : T("ai.mgr.log.last");
        if (_logAll is not null) _logAll.IsVisible = _logOnly is not null;
        if (_rows is not { } all) return;
        foreach (string gone in _lines.Keys.Where(k => all.Rows.All(r => r.Key != k)).ToList()) _lines.Remove(gone);
        foreach (var (g, (title, lines, whole)) in _groups)
        {
            var rows = Sorted(all.Rows.Where(r => r.Group == g)).ToList();
            whole.IsVisible = rows.Count > 0;
            title.Text = F(g switch { AiManagerGroup.Apps => "ai.mgr.apps", AiManagerGroup.Cli => "ai.mgr.cli", _ => "ai.mgr.others" }, rows.Count);
            var wanted = new List<Control>();
            foreach (var r in rows)
            {
                if (!_lines.TryGetValue(r.Key, out var line)) _lines[r.Key] = line = new AiManagerLine(this, r.Key);
                line.Update(r, _compact, all.TodayPartial);
                wanted.Add(line);
            }
            if (lines.Children.SequenceEqual(wanted)) continue;
            var focused = FocusManager?.GetFocusedElement() as Control;
            // moved, not made again; a line that changed its group leaves the other one first
            foreach (var w in wanted.OfType<AiManagerLine>()) if (w.Parent is StackPanel at && !ReferenceEquals(at, lines)) at.Children.Remove(w);
            lines.Children.Clear();
            lines.Children.AddRange(wanted);
            if (focused is not null && !focused.IsFocused && TopLevel.GetTopLevel(focused) == this) focused.Focus();
        }
        foreach (var l in _lines.Values) l.Chosen = l.Key == _chosen;
        if (_cut is not null)
        {
            _cut.IsEnabled = ChosenRow is { Pairing: not null };
            string say = T(ChosenRow is { Pairing.Paused: true } ? "ai.resume" : "ai.pause");
            if (_cut is LeafButton b && b.Text != say) b.SetText(say, _english);
        }
    }

    // ------------------------------------------------------------------ sorting, choosing

    private void SortBy(string column)
    {
        // once: up (numbers: the biggest first); again: the other way; a third time: the usual order
        bool firstDown = column is "cpu" or "memory";
        if (_sort != column) (_sort, _down) = (column, firstDown);
        else if (_down == firstDown) _down = !_down;
        else _sort = "";
        ShowSort();
        Draw();
    }

    private void ShowSort()
    {
        foreach (var (column, b) in _sorts)
        {
            string text = T("ai.mgr.col." + column);
            var label = RecordsUi.Label("", text + (_sort == column ? _down ? " ↓" : " ↑" : ""), LeafMetrics.Small, token: "Muted");
            b.Content = label;
            AutomationProperties.SetName(b, F("ai.mgr.sort", text));
        }
    }

    private IEnumerable<AiManagerRow> Sorted(IEnumerable<AiManagerRow> rows)
    {
        // the usual order: by state, then by name
        var usual = rows.OrderBy(r => r.State).ThenBy(r => NameOf(r), StringComparer.OrdinalIgnoreCase);
        IOrderedEnumerable<AiManagerRow> By<K>(Func<AiManagerRow, K> k) => _down ? usual.OrderByDescending(k) : usual.OrderBy(k);
        return _sort switch
        {
            "name" => _down ? usual.OrderByDescending(r => NameOf(r), StringComparer.OrdinalIgnoreCase) : usual.OrderBy(r => NameOf(r), StringComparer.OrdinalIgnoreCase),
            "state" => By(r => r.State), "cpu" => By(r => r.Program.Cpu ?? -1), "memory" => By(r => r.Program.Memory ?? -1),
            "leaf" => By(r => r.Connected ? 0 : r.Pairing is not null ? 1 : 2), _ => usual,
        };
    }

    public string NameOf(AiManagerRow r) => r.Program.Id == LeafModel ? T("ai.mgr.leafmodel") : r.Program.Name;

    private AiManagerRow? ChosenRow => _rows?.Rows.FirstOrDefault(r => r.Key == _chosen);

    public void Choose(AiManagerLine line)
    {
        _chosen = line.Key;
        Draw();
    }

    /// <summary>↑ and ↓ go from line to line, → unfolds, ← folds.</summary>
    private void OnArrows(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || FocusManager?.GetFocusedElement() is not Button focused) return;
        var lines = _groups.OrderBy(g => g.Key).SelectMany(g => g.Value.Lines.Children.OfType<AiManagerLine>()).ToList();
        int at = lines.FindIndex(l => ReferenceEquals(l.Head, focused));
        if (at < 0) return;
        switch (e.Key)
        {
            case Key.Down when at + 1 < lines.Count: lines[at + 1].Head.Focus(NavigationMethod.Directional); break;
            case Key.Up when at > 0: lines[at - 1].Head.Focus(NavigationMethod.Directional); break;
            case Key.Right or Key.Left:
                lines[at].Open = e.Key == Key.Right != (FlowDirection == FlowDirection.RightToLeft);
                Choose(lines[at]);
                break;
            default: return;
        }
        e.Handled = true;
    }

    // ------------------------------------------------------------------ what the buttons do

    private void Say(string? problem)
    {
        _error.Text = problem ?? "";
        _error.IsVisible = problem is not null;
    }

    /// <summary>A change that could not be written is said (it still holds until Leaf Studio closes).</summary>
    private void Saving(Action change)
    {
        try
        {
            change();
            Say(null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { Say(T("error.write")); }
    }

    public string ToolName(string tool) => tool switch
    {
        "leaf_read_file" => T("ai.tool.read"), "leaf_list_files" => T("ai.tool.list"), "leaf_file_summary" => T("ai.tool.summary"), "leaf_code_outline" => T("ai.tool.outline"),
        "leaf_git" => "Git", "leaf_now" => T("ai.tool.now"), "leaf_show" => T("ai.tool.show"), "leaf_scope" => T("ai.tool.scope"),
        "leaf_projects" or "leaf_project_items" => T("ai.tool.projects"), "leaf_project_search" => T("ai.tool.search"), "leaf_note_read" or "leaf_item_read" => T("ai.tool.projectread"),
        "leaf_note_draft" or "leaf_note_propose" or "leaf_artifact_save" or "leaf_file_propose" => T("ai.tool.propose"), "leaf_request_project" => T("ai.tool.askproject"),
        "leaf_request_folder_edit" => T("ai.tool.askfolder"), "leaf_file_proposals" => T("ai.tool.proposals"), _ => tool,
    };

    /// <summary>S6.83 (H6 A): 暫停／繼續.</summary>
    public void Pause(AiManagerRow r, bool paused)
    {
        if (r.Pairing is { } p) Saving(() => _ai.SetPaused(p.Id, paused));
    }

    /// <summary>S6.83b (I1 A): 唯讀 or 可以提修改 in each of its folders.</summary>
    public async Task EditFolderAccess(AiManagerRow r)
    {
        if (r.Pairing is not { } p) return;
        await AiFolderAccessDialog.Show(this, _ai, p, T, _prefs, _english);
    }

    /// <summary>S6.83b: the 工作台 at the folder of its oldest waiting change, with AI 提案 open.</summary>
    public async Task SeeProposals(AiManagerRow r)
    {
        if (r.Pairing is not { } p || _ai.ShowProposals is not { } show) return;
        var first = (_ai.Files?.All() ?? []).Where(f => f.Pairing == p.Id && f.State == leafcore::Leaf.Bridge.AiProposalState.Waiting).OrderBy(f => f.Made).FirstOrDefault();
        if (first is not null) await show(first.Folder);
    }

    /// <summary>S6.83 (H2 A): the projects it may use.</summary>
    public async Task EditProjects(AiManagerRow r)
    {
        if (r.Pairing is not { } p) return;
        await AiProjectsDialog.Show(this, _ai, p, T, _prefs, _english);
    }

    public void Disconnect(AiManagerRow r)
    {
        if (r.Pairing is { } p) _ai.Disconnect(p.Id);
    }

    public async Task Revoke(AiManagerRow r)
    {
        if (r.Pairing is not { } p || !await Confirm(F("ai.revoke.ask", p.Name))) return;
        Saving(() => _ai.Revoke(p.Id));
    }

    public async Task EditFolders(AiManagerRow r)
    {
        if (r.Pairing is not { } p || _ai.Desk is not { } desk) return;
        var offered = desk.Folders().Concat(p.Scope.Folders).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var chosen = await AiPairDialog.Choose(this, F("ai.scope.title", p.Name), null, offered, p.Scope.Folders, T, _prefs, _english, CancellationToken.None, _ai.WhyNot);          // S6.83d
        if (chosen is not null) Saving(() => _ai.SetFolders(p.Id, chosen));
    }

    public async Task Dock(AiManagerRow r)
    {
        if (_ai.Desk is not { } desk || r.Program.App is not { } app) return;
        bool ok;
        try { ok = await desk.Dock(app, CancellationToken.None); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) { ok = false; }
        Say(ok ? null : F("ai.dock.failed", app.Name));
        Draw();
    }

    public void Unpin(AiManagerRow r)
    {
        Saving(() => _ai.Desk?.Unpin(r.Program.Id));
        Refresh(true, again: true);
    }

    public void ShowLog(string? only)
    {
        _logOnly = only;
        _tabs.SelectedIndex = 1;
        Draw();
        Refresh(false);
    }

    /// <summary>怎麼接: the settings page's part about it.</summary>
    public void How() => _how();

    private async Task AddProgram()
    {
        if (_ai.Desk is not { } desk) return;
        string? file = PickProgram is { } pick ? await pick() : await PickExe();
        if (file is null || !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) return;
        Saving(() => desk.Pin(file, System.IO.Path.GetFileNameWithoutExtension(file)));
        Refresh(true, again: true);
    }

    private async Task<string?> PickExe()
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("ai.apps.add"), AllowMultiple = false, FileTypeFilter = [new FilePickerFileType(T("ai.apps.add")) { Patterns = ["*.exe"] }],
        });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }
}
