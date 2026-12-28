using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaEdit.Document;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.Core.Models;
using LeafStem.Engine.CodeIntel;
using LeafStem.UI.Controls;

namespace LeafStem.UI.Workbench;

/// <summary>One class, function or heading.</summary>
public sealed record OutlineRow(string Name, string Detail, string Badge, int Line, int EndLine, int Depth);

/// <summary>S6.63: the parts of a file, found by the built-in readers: no program is started for it.</summary>
public static class Outline
{
    public const int Most = 20_000;
    /// <summary>The rest of a longer line is not looked at.</summary>
    private const int LongestLine = 1_000;

    /// <summary>Null: there is no 大綱 for this kind of file.</summary>
    public static IReadOnlyList<OutlineRow>? Read(string path, SyntaxLanguage language, string text)
    {
        if (language == SyntaxLanguage.Markdown) return Headings(text);
        if (language is not (SyntaxLanguage.Python or SyntaxLanguage.Matlab or SyntaxLanguage.CSharp or SyntaxLanguage.Java or SyntaxLanguage.JavaScript or SyntaxLanguage.TypeScript
            or SyntaxLanguage.Go or SyntaxLanguage.Rust)) return null;
        string lines = Shorter(text);
        var found = language == SyntaxLanguage.Python ? CodeStructureService.ParsePythonStructurePureCSharp(path, lines)
            : CodeStructureService.ParseMultiLanguageStructurePureCSharp(path, lines, Path.GetExtension(path));
        var rows = new List<OutlineRow>();
        var todo = new Stack<(CodeSymbolNode Node, int Depth)>(found.Reverse().Select(n => (n, 0)));
        while (rows.Count < Most && todo.TryPop(out var next))
        {
            var (node, depth) = next;
            if (node.Kind != CodeSymbolKind.Import) rows.Add(new OutlineRow(node.Name, node.Detail, node.BadgeGlyph, node.Line, Math.Max(node.Line, node.EndLine), depth));
            foreach (var inner in node.Children.Reverse()) todo.Push((inner, depth + 1));
        }
        return rows;
    }

    /// <summary>The same lines, with one kind of end and without what is far to the right.</summary>
    private static string Shorter(string text)
    {
        var made = new StringBuilder(text.Length);
        int at = 0;
        while (true)
        {
            int n = text.AsSpan(at).IndexOfAny('\r', '\n');
            made.Append(text, at, Math.Min(n < 0 ? text.Length - at : n, LongestLine));
            if (n < 0) return made.ToString();
            made.Append('\n');
            at += n + (text[at + n] == '\r' && at + n + 1 < text.Length && text[at + n + 1] == '\n' ? 2 : 1);
        }
    }

    private static List<OutlineRow> Headings(string text)
    {
        var rows = new List<OutlineRow>();
        var open = new Stack<int>();          // the headings whose part is not over
        string fence = "";
        int number = 0;
        foreach (string raw in Shorter(text).Split('\n'))
        {
            number++;
            string line = raw.TrimStart(' ');
            if (raw.Length - line.Length > 3 || line.Length == 0) continue;          // indented so far it is code
            if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
            {
                int n = line.Length - line.TrimStart(line[0]).Length;
                if (fence.Length == 0) fence = new string(line[0], n);
                else if (line[0] == fence[0] && n >= fence.Length && line.TrimEnd().Length == n) fence = "";
                continue;
            }
            if (fence.Length > 0 || line[0] != '#') continue;
            int level = line.Length - line.TrimStart('#').Length;
            if (level > 6 || line.Length > level && line[level] is not (' ' or '\t')) continue;
            string name = line[level..].Trim();
            string without = name.TrimEnd('#');
            if (without.Length == 0 || without[^1] is ' ' or '\t') name = without.TrimEnd();          // "## a ##"
            if (name.Length == 0) continue;
            while (open.TryPeek(out int last) && rows[last].Depth >= level - 1) rows[open.Pop()] = rows[last] with { EndLine = number - 1 };
            if (rows.Count >= Most) break;
            open.Push(rows.Count);
            rows.Add(new OutlineRow(name, "", "H" + level, number, int.MaxValue, level - 1));
        }
        return rows;
    }
}

/// <summary>S6.63: the 大綱 (Alt+7) of the file that is shown. Read beside the interface, again a while after typing.</summary>
internal sealed class OutlinePane : DockPanel
{
    public const string ListName = "WorkbenchOutline", NoteName = "WorkbenchOutlineNote";
    private readonly Func<string, string> _t;
    private readonly ListBox _list;
    private readonly TextBlock _note;
    private DocumentTab? _tab;
    private TextDocument? _document;
    private ITextSourceVersion? _version;
    private string? _path;          // another name can be another language
    private IReadOnlyList<OutlineRow> _rows = [];
    private int _line = 1;
    private bool _again;

    public OutlinePane(Func<string, string> t)
    {
        _t = t;
        _note = new TextBlock { Name = NoteName, Margin = new Thickness(12, 8), TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        _note[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        SetDock(_note, Dock.Top);
        Children.Add(_note);
        _list = new ListBox { Name = ListName, Background = Brushes.Transparent, ItemTemplate = new FuncDataTemplate<OutlineRow>((row, _) => row is null ? null : Cell(row), false) };
        _list.Styles.Add(new Style(x => x.OfType<ListBoxItem>()) { Setters = { new Setter(TemplatedControl.PaddingProperty, new Thickness(8, 3)), new Setter(MinHeightProperty, 28.0) } });
        AutomationProperties.SetName(_list, t("workbench.outline"));
        _list.Tapped += (_, e) => { if ((e.Source as Control)?.DataContext is OutlineRow row) Chosen?.Invoke(row); };
        _list.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || _list.SelectedItem is not OutlineRow row) return;
            e.Handled = true;
            Chosen?.Invoke(row);
        }, RoutingStrategies.Tunnel);
        Children.Add(_list);
    }

    public event Action<OutlineRow>? Chosen;
    internal bool Busy { get; private set; }
    internal IReadOnlyList<OutlineRow> Rows => _rows;
    internal ListBox List => _list;

    public void FocusList()
    {
        if (_list.SelectedIndex >= 0 && _list.ContainerFromIndex(_list.SelectedIndex) is { } item) item.Focus();
        else _list.Focus();
    }

    /// <summary>Null: the pane is not shown, so nothing is read.</summary>
    public void Show(DocumentTab? tab, int line)
    {
        (_tab, _line) = (tab, line);
        if (tab is null)          // hidden or nothing open: nothing is kept, and what is still being read is not used
        {
            (_document, _version) = (null, null);
            Put([], "");
            return;
        }
        if (tab.Document is not { } document || tab.File is not { Look: FileLook.Full })
        {
            (_document, _version) = (null, null);
            Put([], tab.File is null ? "" : _t("workbench.outline.none"));
            return;
        }
        bool same = ReferenceEquals(document, _document) && _path == tab.FullPath;
        if (same && _version!.CompareAge(document.Version) == 0) return;
        if (!same) Put([], "");
        (_document, _version, _path) = (document, document.Version, tab.FullPath);
        if (Busy) _again = true;          // one after the other: the readers cannot be stopped
        else _ = Read(tab, document);
    }

    /// <summary>The row the cursor is in.</summary>
    public void Follow(int line)
    {
        _line = line;
        if (!IsVisible || _list.IsKeyboardFocusWithin) return;
        int best = -1;
        for (int i = 0; i < _rows.Count && _rows[i].Line <= line; i++)
            if (_rows[i].EndLine >= line) best = i;
        if (best == _list.SelectedIndex) return;
        _list.SelectedIndex = best;
        if (best >= 0) _list.ScrollIntoView(best);
    }

    private async Task Read(DocumentTab tab, TextDocument document)
    {
        Busy = true;
        var text = document.CreateSnapshot();
        var (path, language) = (tab.FullPath, tab.Language.Language);
        IReadOnlyList<OutlineRow>? rows = await Task.Run(() =>
        {
            try { return Outline.Read(path, language, text.Text); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or IndexOutOfRangeException or System.Text.RegularExpressions.RegexMatchTimeoutException) { return []; }          // no file may stop the program
        });
        Busy = false;
        if (ReferenceEquals(document, _document) && !_again) Put(rows ?? [], rows is null ? _t("workbench.outline.none") : rows.Count == 0 ? _t("workbench.outline.empty") : "");
        if (!_again) return;
        _again = false;
        if (_tab is { Document: { } now } next && ReferenceEquals(now, _document)) await Read(next, now);
    }

    private void Put(IReadOnlyList<OutlineRow> rows, string note)
    {
        if (!rows.SequenceEqual(_rows)) _list.ItemsSource = _rows = rows;
        _note.Text = note;
        _note.IsVisible = note.Length > 0;
        Follow(_line);
    }

    private static Control Cell(OutlineRow row)
    {
        var badge = new TextBlock { Text = row.Badge, MinWidth = 20, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Label) };
        badge[!TextBlock.ForegroundProperty] = Leaf.Res("Accent");
        AutomationProperties.SetAccessibilityView(badge, AccessibilityView.Raw);
        var name = new TextBlock { Text = row.Name, VerticalAlignment = VerticalAlignment.Center };
        var detail = new TextBlock { Text = row.Detail, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        detail[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        string all = row.Name + (row.Detail.Length > 0 ? " " + row.Detail : "");
        var cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(Math.Min(row.Depth, 12) * 14, 0, 0, 0), Background = Brushes.Transparent, Children = { badge, name, detail } };
        AutomationProperties.SetName(cell, all);
        ToolTip.SetTip(cell, all);
        return cell;
    }
}
