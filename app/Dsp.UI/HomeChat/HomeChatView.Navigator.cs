using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

// S6.67 (spec _handoff/S6_67_PHASE2_CHAT_SPEC_zh_TW.md 3.1, 3.2): the title bar above the conversation (資料夾 › 標題, renamed in place) and the
// node rail beside it (a dot for each question). The rail's choices are Leaf Stem's (ChatNavigatorRules).
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public const string Crumb = "HomeChatCrumb", CrumbFolder = "HomeChatCrumbFolder", CrumbTitle = "HomeChatCrumbTitle", CrumbEdit = "HomeChatCrumbEdit",
            Nodes = "HomeChatNodes", NodeUp = "HomeChatNodeUp", NodeDown = "HomeChatNodeDown";

        public static string Node(int turn) => "HomeChatNode_" + turn.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Fewer questions than this: no rail.</summary>
    internal const int FewestNodes = 3;

    private Border _crumb = null!;
    private TextBlock _crumbFolder = null!, _crumbTitle = null!;
    private Control _crumbSep = null!;
    private Button _crumbButton = null!;
    private TextBox _crumbEdit = null!;
    private StackPanel _nodes = null!;
    private Grid _rail2 = null!;
    private Button _nodeUp = null!, _nodeDown = null!;
    private string _nodesShown = "";

    /// <summary>The tests measure the conversation also without the rail (spec 6).</summary>
    internal bool RailShown { get; set; } = true;
    private bool _overNodes;

    private Grid Navigator(ScrollViewer scroll, Control scrollEnd)
    {
        _crumbFolder = ChatLook.Text("", LeafMetrics.Small + 1, "Muted");
        _crumbFolder.Name = Names.CrumbFolder;
        _crumbSep = ChatIcons.Of("right", 12, "Muted");          // drawn, so that it turns round in a right-to-left language
        _crumbTitle = ChatLook.Text("", LeafMetrics.Body, "Text", FontWeight.SemiBold);
        _crumbTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        _crumbFolder.TextTrimming = TextTrimming.CharacterEllipsis;
        _crumbFolder.MaxWidth = 200;
        var pen = ChatIcons.Of("pen", 13, "Muted");
        Grid.SetColumn(pen, 1);
        // codex667 2nd #13: the title is cut short before the pen, which stays
        _crumbButton = ChatLook.Button(Names.CrumbTitle, _t("chat.crumb.rename"),
            new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, Children = { _crumbTitle, pen } }, "chip", StartCrumbEdit);
        _crumbButton.Padding = new Thickness(8, 3);
        _crumbButton.HorizontalAlignment = HorizontalAlignment.Left;
        _crumbEdit = new TextBox { Name = Names.CrumbEdit, MinWidth = 120, MaxWidth = 520, MaxLength = 80, IsVisible = false, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(_crumbEdit, _t("chat.crumb.rename"));
        _crumbEdit.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            EndCrumbEdit(e.Key == Key.Enter);
        };
        _crumbEdit.LostFocus += (_, _) => EndCrumbEdit(true);
        // codex667 #12: the title gets what is left, and is cut short there
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _crumbSep.VerticalAlignment = _crumbFolder.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_crumbSep, 1);
        Grid.SetColumn(_crumbButton, 2);
        Grid.SetColumn(_crumbEdit, 2);
        var chip = MemoryChip();          // S6.LH4 (7.1)
        Grid.SetColumn(chip, 3);
        row.Children.AddRange([_crumbFolder, _crumbSep, _crumbButton, _crumbEdit, chip]);
        _crumb = new Border { Name = Names.Crumb, Child = row, Padding = new Thickness(24, 4, 24, 2), MaxWidth = BarWidth + 48, HorizontalAlignment = HorizontalAlignment.Stretch };

        _nodeUp = ChatLook.Button(Names.NodeUp, _t("chat.nodes.up"), Turned(ChatIcons.Of("chevron", 12, "Muted"), 180), "icon", () => Step(up: true));
        _nodeDown = ChatLook.Button(Names.NodeDown, _t("chat.nodes.down"), ChatIcons.Of("chevron", 12, "Muted"), "icon", () => Step(up: false));
        foreach (var b in new[] { _nodeUp, _nodeDown }) (b.Width, b.Height, b.Padding, b.IsVisible) = (20, 20, new Thickness(0), false);
        _nodes = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
        var line = new Border { Width = 2, HorizontalAlignment = HorizontalAlignment.Center, CornerRadius = new CornerRadius(1), Opacity = 0.6 };
        line[!Border.BackgroundProperty] = ChatLook.Res("Line");
        _rail2 = new Grid
        {
            Name = Names.Nodes, Width = 22, Margin = new Thickness(0, 8, 6, 8), Background = Brushes.Transparent, IsVisible = false,
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
        };
        AutomationProperties.SetName(_rail2, _t("chat.nodes"));
        Grid.SetRowSpan(line, 3);
        Grid.SetRow(_nodes, 1);
        _nodes.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(_nodeDown, 2);
        _rail2.Children.AddRange([line, _nodeUp, _nodes, _nodeDown]);
        _rail2.PointerEntered += (_, _) => { _overNodes = true; ShowArrows(); };
        _rail2.PointerExited += (_, _) => { _overNodes = false; ShowArrows(); };
        // a double click on the rail: the top half to the first question, the bottom half to the newest
        _rail2.PointerPressed += (_, e) =>
        {
            if (e.ClickCount < 2 || e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
            if (e.GetPosition(_rail2).Y < _rail2.Bounds.Height / 2) _scroll.ScrollToHome();
            else _scroll.ScrollToEnd();
            e.Handled = true;
        };
        scroll.ScrollChanged += (_, _) =>
        {
            if (Math.Abs(_scroll.Offset.Y - _chosen.At) >= 1) _chosen = (-1, -1, Guid.Empty);          // codex667 2nd #11: the person scrolled
            ShowNodes();
        };

        var grid = new Grid { Name = Names.Conversation, RowDefinitions = new RowDefinitions("Auto,*"), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumnSpan(_crumb, 2);
        foreach (var c in new[] { scroll, scrollEnd }) Grid.SetRow(c, 1);
        Grid.SetRow(_rail2, 1);
        Grid.SetColumn(_rail2, 1);
        grid.Children.AddRange([_crumb, scroll, scrollEnd, _rail2]);
        return grid;
    }

    private static Control Turned(Control c, double angle)
    {
        c.RenderTransform = new RotateTransform(angle);
        return c;
    }

    // ---------------------------------------------------------------- the title bar

    private void ShowCrumb()
    {
        _crumb.IsVisible = _vm.Active;
        bool folder = _vm.Folder.Length > 0;
        _crumbFolder.IsVisible = _crumbSep.IsVisible = folder;
        _crumbFolder.Text = folder ? Isolated(_vm.Folder) : "";
        string title = _vm.Title.Trim().Length > 0 ? ChatNavigatorRules.Title(_vm.Title) : _t("chat.crumb.new");
        _crumbTitle.Text = Isolated(title);
        ToolTip.SetTip(_crumbButton, title + "\n" + _t("chat.crumb.rename"));
        AutomationProperties.SetName(_crumbButton, _t("chat.crumb.rename") + "：" + title);
        ShowMemoryChip();          // S6.LH4
    }

    /// <summary>A name keeps its own direction, also in a right-to-left language.</summary>
    private static string Isolated(string text) => "\u2068" + text + "\u2069";

    internal void StartCrumbEdit()
    {
        if (!_vm.Active) return;
        _crumbEdit.Text = _vm.Title;
        _crumbButton.IsVisible = false;
        _crumbEdit.IsVisible = true;
        _crumbEdit.Focus();
        _crumbEdit.SelectAll();
    }

    private void EndCrumbEdit(bool keep)
    {
        if (!_crumbEdit.IsVisible) return;
        _crumbEdit.IsVisible = false;
        _crumbButton.IsVisible = true;
        if (keep && (_crumbEdit.Text ?? "").Trim() != _vm.Title.Trim()) _ = _vm.RenameCurrent(_crumbEdit.Text ?? "");
        ShowCrumb();
    }

    // ---------------------------------------------------------------- the node rail

    private List<int> _questions = [];
    private int _questionsOf = -1;
    private object? _questionsList;

    /// <summary>The lines that are questions, in order (counted again only when the lines changed).</summary>
    private List<int> Questions()
    {
        if (_questionsOf != _vm.Lines.Count || !ReferenceEquals(_questionsList, _boxes.Count > 0 ? _boxes[0] : null))
        {
            _questions = [.. Enumerable.Range(0, _vm.Lines.Count).Where(i => _vm.Lines[i].Role == "user")];
            (_questionsOf, _questionsList) = (_vm.Lines.Count, _boxes.Count > 0 ? _boxes[0] : null);
        }
        return _questions;
    }

    /// <summary>The question last gone to and where the screen was then: it stays the current one until the person scrolls (codex667 #6: near the end
    /// the screen cannot put it at the top).</summary>
    private (int Turn, double At, Guid Of) _chosen = (-1, -1, Guid.Empty);

    /// <summary>Which question is at the top of the screen (0-based among the questions).</summary>
    private int Current(List<int> questions)
    {
        if (questions.Count == 0) return -1;
        if (_chosen.Of == _vm.Id && _chosen.Turn < questions.Count && Math.Abs(_scroll.Offset.Y - _chosen.At) < 1) return _chosen.Turn;
        if (AtEnd()) return questions.Count - 1;
        double top = _scroll.Offset.Y + 12;          // GoTo leaves 8 above it
        int low = 0, high = questions.Count - 1, found = 0;
        while (low <= high)
        {
            int mid = (low + high) / 2;
            double? y = questions[mid] < _boxes.Count && _boxes[questions[mid]].IsEffectivelyVisible ? _boxes[questions[mid]].TranslatePoint(default, _lines)?.Y : null;
            if (y is null || y <= top) { found = mid; low = mid + 1; }          // folded old turns are above everything
            else high = mid - 1;
        }
        return found;
    }

    private void ShowNodes()
    {
        var questions = Questions();
        bool shown = _vm.Active && questions.Count >= FewestNodes && RailShown;
        _rail2.IsVisible = shown;
        ShowArrows();
        if (!shown)
        {
            _nodes.Children.Clear();
            _nodesShown = "";
            return;
        }
        int current = Current(questions);
        string key = current + "|" + questions.Count + "|" + _vm.Id;          // codex667 #7: the dots are chosen only when this changed
        if (key == _nodesShown) return;
        var visible = ChatNavigatorRules.Shown(questions.Count, current);
        _nodesShown = key;
        _nodes.Children.Clear();
        foreach (int turn in visible)
        {
            int line = questions[turn - 1];
            bool active = turn - 1 == current;
            var dot = new Border { Width = active ? 10 : 7, Height = active ? 10 : 7, CornerRadius = new CornerRadius(5) };
            dot[!Border.BackgroundProperty] = ChatLook.Res(active ? "Accent" : "Muted");
            // codex667 #5: which line it is, when it is clicked (a fused answer may have come in between)
            var b = ChatLook.Button(Names.Node(turn), "", dot, "icon", () => GoToQuestion(turn - 1));
            (b.Width, b.Height, b.Padding, b.MinWidth, b.MinHeight) = (20, 16, new Thickness(0), 0, 0);
            b.BorderThickness = new Thickness(0);
            b.Background = Brushes.Transparent;
            string tip = string.Format(CultureInfo.CurrentCulture, _t("chat.nodes.turn"), turn, questions.Count) + "\n" + ChatNavigatorRules.Preview(_vm.Lines[line].Text);
            ToolTip.SetTip(b, tip);
            AutomationProperties.SetName(b, tip);
            _nodes.Children.Add(b);
        }
    }

    private void ShowArrows()
    {
        var (up, down) = ChatNavigatorRules.Arrows(_scroll.Extent.Height, _scroll.Viewport.Height, _scroll.Offset.Y, _overNodes);
        _nodeUp.IsVisible = _rail2.IsVisible && up;
        _nodeDown.IsVisible = _rail2.IsVisible && down;
    }

    private void GoToQuestion(int turn)
    {
        var questions = Questions();
        if (turn >= 0 && turn < questions.Count) GoTo(questions[turn]);
    }

    /// <summary>Shows line <paramref name="line"/> (a question) at the top.</summary>
    internal void GoTo(int line)
    {
        if (line < 0 || line >= _boxes.Count) return;
        if (_fold is { IsExpanded: false } fold && InFold(_boxes[line])) fold.IsExpanded = true;          // codex667 #1
        var box = Drawn(line);
        _lines.UpdateLayout();
        if (box.TranslatePoint(default, _lines) is { } at) _scroll.Offset = new Vector(_scroll.Offset.X, Math.Max(0, at.Y - 8));
        _scroll.UpdateLayout();
        int turn = Questions().IndexOf(line);
        _chosen = turn >= 0 ? (turn, _scroll.Offset.Y, _vm.Id) : (-1, -1, Guid.Empty);
        ShowNodes();
    }

    /// <summary>The question before or after the one at the top (上一題、下一題).</summary>
    internal void Step(bool up)
    {
        var questions = Questions();
        if (questions.Count == 0) return;
        int next = ChatNavigatorRules.Next(Current(questions) + 1, questions.Count, up);
        GoTo(questions[next - 1]);
    }
}
