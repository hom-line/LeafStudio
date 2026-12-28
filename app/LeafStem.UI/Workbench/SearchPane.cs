using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.Orchestrator.Search;

namespace LeafStem.UI.Workbench;

/// <summary>S6.63: 搜尋 in all files of the open folder (Ctrl+Shift+F).</summary>
internal sealed class SearchPane : DockPanel
{
    public const string BoxName = "WorkbenchSearchBox", OnlyName = "WorkbenchSearchOnly", CaseName = "WorkbenchSearchCase", WordName = "WorkbenchSearchWord", RegexName = "WorkbenchSearchRegex",
        ListName = "WorkbenchSearchList", NoteName = "WorkbenchSearchNote", StopName = "WorkbenchSearchStop";
    private readonly WorkbenchViewModel _vm;
    private readonly TextBox _box, _only;
    private readonly CheckBox _case, _word, _regex;
    private readonly ListBox _list;
    private readonly TextBlock _note;
    private readonly LeafButton _stop;
    private int _typing;

    public SearchPane(WorkbenchViewModel vm, UiPrefs? prefs, bool english)
    {
        _vm = vm;
        var t = vm.T;
        var asked = vm.Search.Question;
        TextBox Box(string name, string key, string text, int most)
        {
            var box = new TextBox { Name = name, PlaceholderText = t(key), Text = text, MaxLength = most };
            AutomationProperties.SetName(box, t(key));
            ToolTip.SetTip(box, t(key));
            return box;
        }
        _box = Box(BoxName, "workbench.search.hint", asked.Words, 400);
        _only = Box(OnlyName, "workbench.search.only", asked.Only, 200);
        _only.FlowDirection = FlowDirection.LeftToRight;
        CheckBox Check(string name, string key, bool on) => new() { Name = name, Content = t(key), IsChecked = on, MinHeight = 28 };
        _case = Check(CaseName, "workbench.find.case", asked.How.CaseSensitive);
        _word = Check(WordName, "workbench.find.word", asked.How.WholeWord);
        _regex = Check(RegexName, "workbench.find.regex", asked.How.UseRegex);
        _note = new TextBlock { Name = NoteName, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);
        _stop = new LeafButton(LeafButtonKind.Secondary, t("workbench.search.stop"), "close", prefs, english) { Name = StopName, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        _stop.Click += (_, _) => vm.Search.Stop();
        var head = new StackPanel { Spacing = 6, Margin = new Thickness(8, 6), Children = { _box, _only, new WrapPanel { ItemSpacing = 10, Children = { _case, _word, _regex } }, _stop, _note } };
        SetDock(head, Dock.Top);
        Children.Add(head);
        _list = new ListBox { Name = ListName, ItemsSource = vm.Search.Rows, Background = Brushes.Transparent, ItemTemplate = new FuncDataTemplate<SearchRow>((row, _) => row is null ? null : Cell(row), false) };
        _list.Styles.Add(new Style(x => x.OfType<ListBoxItem>()) { Setters = { new Setter(TemplatedControl.PaddingProperty, new Thickness(8, 3)), new Setter(MinHeightProperty, 28.0) } });
        AutomationProperties.SetName(_list, t("workbench.search.results"));
        _list.Tapped += (_, e) => { if ((e.Source as Control)?.DataContext is SearchRow row) Choose(row); };
        _list.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || _list.SelectedItem is not SearchRow row) return;
            e.Handled = true;
            Choose(row);
        }, RoutingStrategies.Tunnel);
        Children.Add(_list);

        foreach (var box in new[] { _box, _only })
        {
            box.TextChanged += (_, _) => Later();
            box.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
                e.Handled = true;
                Start();
            }, RoutingStrategies.Tunnel);
        }
        foreach (var check in new[] { _case, _word, _regex }) check.IsCheckedChanged += (_, _) => Later();
        AttachedToVisualTree += (_, _) =>
        {
            vm.Search.Changed += Draw;
            Draw();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _typing++;
            vm.Search.Changed -= Draw;
        };
    }

    public event Action<FolderHit>? Chosen;
    internal ListBox List => _list;

    public void FocusBox(string words)
    {
        if (words.Length > 0) _box.Text = words;
        _box.Focus();
        _box.SelectAll();
    }

    private FolderQuestion Asked => new(_box.Text ?? "", new FindReplaceOptions(_case.IsChecked == true, _word.IsChecked == true, _regex.IsChecked == true), _only.Text ?? "");

    /// <summary>A moment after the last letter. One letter alone is in nearly every file: only with Enter.</summary>
    private async void Later()
    {
        int mine = ++_typing;
        string? root = _vm.Root;
        await Task.Delay(400);
        if (mine != _typing || root != _vm.Root || Asked == _vm.Search.Question) return;
        if (_box.Text?.Length == 1) _vm.Search.Forget(Asked);
        else Start();
    }

    private void Start()
    {
        _typing++;
        _vm.SearchFolder(Asked);
    }

    private void Choose(SearchRow row)
    {
        var hit = row.Hit ?? (_list.ItemsSource as IEnumerable<SearchRow>)?.FirstOrDefault(r => r.Hit is not null && r.Path == row.Path)?.Hit;
        if (hit is not null) Chosen?.Invoke(hit);
    }

    private void Draw()
    {
        _stop.IsVisible = _vm.Search.Busy;
        _note.Text = _vm.Search.Note();
        _note.IsVisible = _note.Text.Length > 0;
        _note[!TextBlock.ForegroundProperty] = Leaf.Res(_vm.Search.Bad ? "Warn" : "Muted");
    }

    private Control Cell(SearchRow row)
    {
        if (row.Hit is not { } hit)
        {
            string name = Path.GetFileName(row.Path), folder = _vm.Root is { } root ? Path.GetRelativePath(root, Path.GetDirectoryName(row.Path)!) : "";
            var title = new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            var where = new TextBlock { Text = row.Count.ToString(CultureInfo.CurrentCulture) + (folder is "" or "." ? "" : "  " + folder), FlowDirection = FlowDirection.LeftToRight, TextTrimming = TextTrimming.CharacterEllipsis, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
            where[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
            var head = new StackPanel { Background = Brushes.Transparent, Children = { title, where } };
            AutomationProperties.SetName(head, name + ", " + where.Text);
            ToolTip.SetTip(head, WorkbenchPage.PathTip(row.Path));
            return head;
        }
        var line = new TextBlock { FlowDirection = FlowDirection.LeftToRight, TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = CodeView.Font, Background = Brushes.Transparent, Margin = new Thickness(12, 0, 0, 0), [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        var number = new Run(hit.Line.ToString(CultureInfo.InvariantCulture) + "  ");
        number[!TextElement.ForegroundProperty] = Leaf.Res("Muted");
        var found = new Run(hit.Shown) { FontWeight = FontWeight.Bold };
        found[!TextElement.BackgroundProperty] = Leaf.Res("WarnSoft");
        line.Inlines!.AddRange([number, new Run(hit.Before), found, new Run(hit.After)]);
        AutomationProperties.SetName(line, hit.Line.ToString(CultureInfo.InvariantCulture) + ": " + hit.Before + hit.Shown + hit.After);
        return line;
    }
}
