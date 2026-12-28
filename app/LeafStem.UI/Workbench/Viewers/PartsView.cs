using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.80: what a .gguf, .mat or Office file says, as text that can be selected and copied (F5 A), one part at a time:
/// a sheet, a variable, a page. The parts are tabs above, or (.mat, V1 A) a list on the left.</summary>
internal sealed class PartsView : DockPanel
{
    public const string ViewName = "WorkbenchParts", ListName = "WorkbenchPartsList", TextName = "WorkbenchPartsText", NoteName = "WorkbenchPartsNote";

    private readonly ListBox _list;
    private readonly TextEditor _text;
    private readonly TextBlock _note;
    private readonly Border _listBox;
    private ViewerParts? _parts;
    private readonly Func<string, string> _t;
    /// <summary>codex680 #14: a part longer than this is cut, so it is laid out without making the window wait.</summary>
    public const int Longest = 2_000_000;

    public PartsView(Func<string, string> t)
    {
        Name = ViewName;
        _t = t;
        _note = new TextBlock { Name = NoteName, Margin = new Thickness(12, 6), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        _note[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);
        SetDock(_note, Dock.Top);
        _list = new ListBox { Name = ListName, Background = Brushes.Transparent };
        AutomationProperties.SetName(_list, t("workbench.view.parts"));
        _list.SelectionChanged += (_, _) => ShowPart();
        _listBox = new Border { Child = _list };
        _listBox[!Border.BorderBrushProperty] = Leaf.Res("Border");
        _text = new TextEditor
        {
            Name = TextName, IsReadOnly = true, ShowLineNumbers = false, FontFamily = CodeView.Font, WordWrap = false,
            [!TextEditor.FontSizeProperty] = LeafType.Of(LeafMetrics.Body), Document = new TextDocument(),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        _text.Options.EnableHyperlinks = _text.Options.EnableEmailHyperlinks = false;
        _text.Options.EnableTextDragDrop = false;
        _text[!TextEditor.BackgroundProperty] = Leaf.Res("Card");
        _text[!TextEditor.ForegroundProperty] = Leaf.Res("Text");
        _text.TextArea[!AvaloniaEdit.Editing.TextArea.SelectionBrushProperty] = Leaf.Res("AccentSoft");
        _text.TextArea.SelectionForeground = null;
        AutomationProperties.SetName(_text, t("workbench.view.text"));
        Children.Add(_note);
        Children.Add(_listBox);
        Children.Add(_text);
    }

    // for the tests
    public ViewerParts? Parts => _parts;
    public string Text => _text.Document.Text;
    public string Note => _note.Text ?? "";
    public ListBox List => _list;
    public TextEditor Editor => _text;

    /// <param name="side">The parts as a list on the left (.mat), else as tabs above; one part alone has neither.</param>
    public void Show(ViewerParts parts, bool side)
    {
        _parts = parts;
        _note.Text = parts.Note ?? "";
        _note.IsVisible = _note.Text.Length > 0;
        SetDock(_listBox, side ? Dock.Left : Dock.Top);
        _listBox.BorderThickness = side ? new Thickness(0, 0, 1, 0) : new Thickness(0, 0, 0, 1);
        _list.Width = side ? 240 : double.NaN;
        _list.ItemsPanel = side ? new FuncTemplate<Panel?>(() => new VirtualizingStackPanel())
            : new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Orientation = Orientation.Horizontal });          // codex680 #14
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, side ? Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        _listBox.IsVisible = parts.Parts.Count > 1;
        _list.ItemsSource = parts.Parts.Select(p => p.Title).ToList();
        _list.SelectedIndex = parts.Parts.Count > 0 ? 0 : -1;
        ShowPart();
    }

    public void Clear()
    {
        _parts = null;
        _list.ItemsSource = null;
        _text.Document = new TextDocument();
    }

    private void ShowPart()
    {
        int at = _list.SelectedIndex;
        string text = _parts is { } parts && at >= 0 && at < parts.Parts.Count ? parts.Parts[at].Text : "";
        if (text.Length > Longest) text = text[..Longest] + "\n…\n" + string.Format(System.Globalization.CultureInfo.InvariantCulture, _t("workbench.view.cut"), Longest);
        if (_text.Document.Text == text) return;
        _text.Document = new TextDocument(text);
        _text.ScrollToHome();
    }
}
