using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.UI.Controls;

namespace LeafStem.UI.Workbench;

/// <summary>S6.83k (K4-K6 A): one code box of a note or a project note. Reading: coloured, the language and 複製 at
/// the top right, wide lines scroll. Writing: the workbench's editor (line numbers, Tab, the same input method link);
/// the language name opens a list (自動 and 20 languages). Texts come from the host (<c>code.copy</c>, <c>code.copied</c>,
/// <c>code.auto</c>, <c>code.language</c>, <c>code.plain</c>, <c>code.box</c>).</summary>
public sealed class CodeBox : UserControl
{
    public const string EditorName = "CodeEditor", LanguageName = "CodeLanguage", CopyName = "CodeCopy";

    private readonly Func<string, string> _t;
    private readonly Func<bool> _autoDetect;
    private readonly TextEditor _editor;
    private readonly Button _language, _copy;
    private readonly ComposingText _composing = new();
    private readonly CodeInput _input;
    private SyntaxSpans _spans = SyntaxSpans.Empty;
    private (LanguageDefinition Definition, bool Auto, string Shown) _resolved;
    private string _tag;
    private int _turn;

    public CodeBox(string body, string tag, bool editing, Func<string, string> text, Func<bool> autoDetect)
    {
        EnsureStyles();
        _t = text;
        _autoDetect = autoDetect;
        _tag = tag;
        IsEditing = editing;
        _editor = new TextEditor
        {
            Name = EditorName, Document = new TextDocument(body), IsReadOnly = !editing, ShowLineNumbers = editing, WordWrap = false,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft JhengHei UI, monospace"),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 480, MinHeight = 28, Padding = new Thickness(LeafMetrics.S2, 2), FlowDirection = FlowDirection.LeftToRight,
            [!FontSizeProperty] = LeafType.Of(LeafMetrics.Body),
        };
        _editor.Options.EnableHyperlinks = _editor.Options.EnableEmailHyperlinks = false;
        _editor.Options.AllowScrollBelowDocument = false;
        _editor.Options.IndentationSize = 4;
        _editor[!BackgroundProperty] = Leaf.Res("Card");
        _editor[!ForegroundProperty] = Leaf.Res("Text");
        _editor[!TextEditor.LineNumbersForegroundProperty] = Leaf.Res("Muted");
        var area = _editor.TextArea;
        area[!AvaloniaEdit.Editing.TextArea.SelectionBrushProperty] = Leaf.Res("AccentSoft");
        area.SelectionForeground = null;
        area.TextView.LineTransformers.Add(new SpanColourizer(() => _spans, () => ActualThemeVariant));
        // the workbench's link to the input method (S6.75): what is composed shows at the cursor
        area.TextView.ElementGenerators.Add(_composing);
        _input = new CodeInput(area, Compose);
        area.AddHandler(TextInputMethodClientRequestedEvent, (_, e) => e.Client = IsEditing ? _input : null, handledEventsToo: true);
        area.Caret.PositionChanged += (_, _) => _input.Moved();
        area.AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AutomationProperties.SetName(_editor, text("code.box"));
        _editor.Document.TextChanged += (_, _) => { Recolour(); BodyChanged?.Invoke(); };

        _language = new Button
        {
            Name = LanguageName, Padding = new Thickness(LeafMetrics.S2, 1), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            [!ForegroundProperty] = Leaf.Res("Muted"), [!FontSizeProperty] = LeafType.Of(LeafMetrics.Small), IsHitTestVisible = editing,
            Focusable = editing,
        };
        AutomationProperties.SetName(_language, text("code.language"));
        if (editing) _language.Flyout = LanguageList();
        _copy = new Button
        {
            Name = CopyName, Content = text("code.copy"), Padding = new Thickness(LeafMetrics.S2, 1),
            [!FontSizeProperty] = LeafType.Of(LeafMetrics.Small),
        };
        _copy.Click += async (_, _) => await CopyAsync();
        var head = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = LeafMetrics.S1, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 2, LeafMetrics.S1, 0), Children = { _language, _copy },
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(head);
        Grid.SetRow(_editor, 1);
        grid.Children.Add(_editor);
        Content = new Border
        {
            Child = grid, CornerRadius = new CornerRadius(LeafMetrics.RowRadius), BorderThickness = new Thickness(1),
            [!Border.BackgroundProperty] = Leaf.Res("Card"), [!Border.BorderBrushProperty] = Leaf.Res("Border"),
        };
        Resolve();
        Recolour(now: true);
        AttachedToVisualTree += (_, _) => EditorColours.Changed += Redraw;
        DetachedFromVisualTree += (_, _) => EditorColours.Changed -= Redraw;
    }

    private static bool s_styled;

    /// <summary>The editor's look, once for the whole program (the notes centre on its own has no workbench to bring it).</summary>
    internal static void EnsureStyles()
    {
        if (s_styled || Application.Current is not { } app) return;
        s_styled = true;
        if (app.Styles.OfType<Avalonia.Markup.Xaml.Styling.StyleInclude>().Any(i => i.Source?.ToString().Contains("AvaloniaEdit", StringComparison.Ordinal) == true)) return;
        app.Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://DuplexScanPDF.Leaf.Design/"))
            { Source = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml") });
    }

    public bool IsEditing { get; }
    public TextEditor Editor => _editor;
    public string Body { get => _editor.Document.Text; set => _editor.Document.Text = value ?? ""; }
    /// <summary>The language written after ``` ("" none).</summary>
    public string LanguageTag => _tag;
    /// <summary>Instead of the clipboard (tests).</summary>
    public Func<string, Task>? CopyText { get; set; }
    /// <summary>What the top right shows: "Python", "Python（自動）", or the plain-text word.</summary>
    public string LanguageText => _language.Content as string ?? "";
    public LanguageDefinition Language => _resolved.Definition;
    public bool LanguageGuessed => _resolved.Auto && _resolved.Definition.Language != SyntaxLanguage.Plain;
    public SyntaxSpans Colours => _spans;

    public event Action? BodyChanged;
    /// <summary>The language was picked from the list.</summary>
    public event Action? TagChanged;
    /// <summary>Backspace at the start of an empty box (K5 A: the box goes, the text around it joins).</summary>
    public event Action? RemoveRequested;
    /// <summary>↑ on the first line (true) or ↓ on the last (false): to the text before or after.</summary>
    public event Action<bool>? LeaveRequested;

    /// <summary>Picks a language ("" or null: 自動).</summary>
    public void SetTag(string? tag)
    {
        tag ??= "";
        if (_tag == tag) return;
        _tag = tag;
        Resolve();
        Recolour(now: true);
        TagChanged?.Invoke();
    }

    public void FocusText(bool atEnd)
    {
        _editor.Focus();
        _editor.CaretOffset = atEnd ? _editor.Document.TextLength : 0;
    }

    private Flyout LanguageList()
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var list = new StackPanel { Spacing = 1 };
        void Add(string label, string tag)
        {
            var b = new Button
            {
                Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Brushes.Transparent, Padding = new Thickness(LeafMetrics.S2, 3), Name = "Lang:" + (tag.Length == 0 ? "auto" : tag),
            };
            b.Click += (_, _) => { flyout.Hide(); SetTag(tag); };
            list.Children.Add(b);
        }
        Add(_t("code.auto"), "");
        foreach (var d in CodeBoxLanguage.Choices) Add(CodeBoxLanguage.NameOf(d), d.Id);
        flyout.Content = new ScrollViewer { Content = list, MaxHeight = 360 };
        return flyout;
    }

    private void Resolve()
    {
        _resolved = CodeBoxLanguage.Resolve(_tag, _editor.Document.Text, _autoDetect());
        string shown = _resolved.Shown.Length == 0 ? _t("code.plain") : _resolved.Shown;
        _language.Content = _resolved.Auto && _resolved.Shown.Length > 0 ? shown + _t("code.auto.mark") : shown;
    }

    /// <summary>Colours again; a long text is coloured after the typing pauses, so the screen does not stop.</summary>
    private void Recolour(bool now = false)
    {
        if (_tag.Length == 0) Resolve();          // a guess can change with the text
        string body = _editor.Document.Text;
        var def = _resolved.Definition;
        if (now || body.Length < 20_000)
        {
            _spans = CodeBoxLanguage.Spans(body, def);
            Redraw();
            return;
        }
        int turn = ++_turn;
        _ = Task.Run(() => CodeBoxLanguage.Spans(body, def)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (turn != _turn || !t.IsCompletedSuccessfully) return;
            _spans = t.Result;
            Redraw();
        }), TaskScheduler.Default);
    }

    private void Redraw() => _editor.TextArea.TextView.Redraw();

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (!IsEditing || e.KeyModifiers != KeyModifiers.None || _composing.Text.Length > 0) return;
        var area = _editor.TextArea;
        if (e.Key == Key.Back && _editor.Document.TextLength == 0) { e.Handled = true; RemoveRequested?.Invoke(); }
        else if (e.Key == Key.Up && area.Caret.Line == 1) { e.Handled = true; LeaveRequested?.Invoke(true); }
        else if (e.Key == Key.Down && area.Caret.Line == _editor.Document.LineCount) { e.Handled = true; LeaveRequested?.Invoke(false); }
    }

    private void Compose(string? text)
    {
        text ??= "";
        if (!IsEditing) text = "";
        if (!_composing.Set(text, _editor.TextArea.Caret.Offset)) return;
        _editor.TextArea.TextView.Redraw();
        _input.Moved();
    }

    private async Task CopyAsync()
    {
        if (CopyText is { } copy) await copy(_editor.Document.Text);
        else if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip) await clip.SetTextAsync(_editor.Document.Text);
        else return;
        _copy.Content = _t("code.copied");
        await Task.Delay(1500);
        _copy.Content = _t("code.copy");
    }
}
