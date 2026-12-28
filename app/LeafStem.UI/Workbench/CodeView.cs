using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Indentation;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.Orchestrator.Search;
using LeafStem.UI.Controls;

namespace LeafStem.UI.Workbench;

/// <summary>The editor's text, for a screen reader: the component itself says nothing. The line of the cursor is the value.</summary>
internal sealed class CodeArea : TextArea
{
    protected override Type StyleKeyOverride => typeof(TextArea);
    public string Title { get; set; } = "";
    public bool Editing { get; set; }
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// <summary>The cursor is in another line, or the text is another one.</summary>
    public void Tell() => (ControlAutomationPeer.FromElement(this) as Peer)?.Tell();

    private sealed class Peer(CodeArea area) : ControlAutomationPeer(area), IValueProvider
    {
        public bool IsReadOnly => !area.Editing;
        public string Value => area.Document is { } doc && area.Caret.Line <= doc.LineCount && doc.GetLineByNumber(area.Caret.Line) is { } line
            ? doc.GetText(line.Offset, Math.Min(line.Length, 2000)) : "";
        private string _told = "";
        public void Tell()
        {
            string now = Value;
            if (now == _told) return;
            RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, _told, now);
            _told = now;
        }
        /// <summary>S6.62: the line of the cursor gets this text (for example spoken).</summary>
        public void SetValue(string? value)
        {
            if (!area.Editing || area.Document is not { } doc) throw new InvalidOperationException("read only");
            var line = doc.GetLineByNumber(area.Caret.Line);
            if (line.Length > 2000) throw new InvalidOperationException("the line is too long");
            doc.Replace(line.Offset, line.Length, value ?? "");
        }
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Document;
        protected override string GetNameCore() => area.Title;
        protected override bool IsContentElementCore() => true;
        protected override bool IsControlElementCore() => true;
    }
}

internal sealed class CodeEditor(CodeArea area) : TextEditor(area)
{
    protected override Type StyleKeyOverride => typeof(TextEditor);
}

/// <summary>S6.62: Enter keeps the indentation, and goes one step in after a ":" or "{" and the like.</summary>
internal sealed class SmartIndent(Func<SyntaxLanguage> language, Func<string> unit) : IIndentationStrategy
{
    public void IndentLine(TextDocument document, DocumentLine line)
    {
        if (line.PreviousLine is not { } before || before.Length > 10_000) return;
        string text = document.GetText(before);
        string wanted = SmartIndentHelper.InsertSmartNewLine(text, text.Length, language()).NewText[(text.Length + 1)..];
        string own = text[..(text.Length - text.TrimStart(' ', '\t').Length)];
        if (wanted.Length > own.Length) wanted = own + unit();
        var now = TextUtilities.GetWhitespaceAfter(document, line.Offset);
        document.Replace(now.Offset, now.Length, wanted, OffsetChangeMappingType.RemoveAndInsert);
    }

    public void IndentLines(TextDocument document, int beginLine, int endLine) { }          // G5 A: no key for it
}

/// <summary>S6.61: shows one tab's text: line numbers, colours, folding. S6.62: also to write in.</summary>
internal sealed partial class CodeView : UserControl
{
    public const string EditorName = "WorkbenchEditor";
    private readonly CodeArea _area = new();
    private readonly CodeEditor _editor;
    private readonly FoundMarks _marks;
    private FoldingManager? _folding;
    private DocumentTab? _tab;
    private TextDocument? _shown;          // not the tab's when it was read again
    private IReadOnlyList<LeafStem.Engine.CodeIntel.FoldableRegion>? _folds;
    private bool _moving;
    private int _tries;
    private Vector? _place;          // where to scroll to as soon as the text has been laid out

    public event Action? CaretMoved;

    /// <summary>S6.64: where the reader was in a tab, in this view: the tab's own place, or the other column's.</summary>
    public Func<DocumentTab, TabPlace> Where { get; set; } = tab => tab.Place;

    /// <summary>S6.64: the other column: it only shows; a click makes it the one that is written in.</summary>
    public bool Passive
    {
        get => _passive;
        init
        {
            _passive = value;
            _area.Focusable = !value;
            KeyboardNavigation.SetIsTabStop(_area, !value);
        }
    }

    private readonly bool _passive;

    internal static readonly FontFamily Font = new("Cascadia Mono, Consolas, Microsoft JhengHei UI, monospace");
    private readonly List<(MenuItem Item, Func<bool> Can)> _writing = [];

    public CodeView(Func<string, string> t)
    {
        _editor = new CodeEditor(_area)
        {
            Name = EditorName, ShowLineNumbers = true, IsReadOnly = true, FlowDirection = FlowDirection.LeftToRight,
            FontFamily = Font, [!FontSizeProperty] = LeafType.Of(LeafMetrics.Body),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        // an address in a file is only text: no click may open it
        _editor.Options.EnableHyperlinks = _editor.Options.EnableEmailHyperlinks = false;
        _editor.Options.EnableTextDragDrop = false;
        _editor.Options.AllowScrollBelowDocument = false;
        _editor[!BackgroundProperty] = Leaf.Res("Card");
        _editor[!ForegroundProperty] = Leaf.Res("Text");
        _editor[!TextEditor.LineNumbersForegroundProperty] = Leaf.Res("Muted");
        _area[!TextArea.SelectionBrushProperty] = Leaf.Res("AccentSoft");
        _area[!FoldingMargin.FoldingMarkerBrushProperty] = Leaf.Res("Muted");
        _area[!FoldingMargin.FoldingMarkerBackgroundBrushProperty] = Leaf.Res("Card");
        _area[!FoldingMargin.SelectedFoldingMarkerBrushProperty] = Leaf.Res("Accent");
        _area[!FoldingMargin.SelectedFoldingMarkerBackgroundBrushProperty] = Leaf.Res("Card");
        _area.SelectionForeground = null;
        _area.TextView.LineTransformers.Add(new SpanColourizer(() => _tab?.Colours ?? Controls.SyntaxSpans.Empty, () => ActualThemeVariant));
        // S6.83k (K7 A): 設定 → 外觀 → 程式碼顏色 changes the colours here too
        void Redraw() => Avalonia.Threading.Dispatcher.UIThread.Post(() => _area.TextView.Redraw());
        AttachedToVisualTree += (_, _) => EditorColours.Changed += Redraw;
        DetachedFromVisualTree += (_, _) => EditorColours.Changed -= Redraw;
        _marks = new FoundMarks(() => Brush("WarnSoft"), () => Brush("Warn"));
        // S6.73: after the line numbers
        GitMarks = new GitMargin(() => HunksFor(_tab), Brush);
        _area.LeftMargins.Insert(Math.Min(1, _area.LeftMargins.Count), GitMarks);
        TestMarks = new TestMargin(() => TestsFor(this, _tab), Brush);          // S6.74: before the line numbers
        _area.LeftMargins.Insert(0, TestMarks);
        _area.TextView.BackgroundRenderers.Add(_marks);
        InstallLsp();          // S6.75
        InstallIme();
        _area.Caret.PositionChanged += (_, _) => { if (!_moving) Moved(); };
        ActualThemeVariantChanged += (_, _) => _area.TextView.Redraw();
        var menu = new LeafMenuFlyout();
        MenuItem Item(string key, Avalonia.Input.Key letter, Action click, Func<bool>? can = null)
        {
            var item = new MenuItem { Header = t(key), InputGesture = new Avalonia.Input.KeyGesture(letter, Avalonia.Input.KeyModifiers.Control) };
            item.Click += (_, _) => click();
            if (can is not null) _writing.Add((item, can));
            menu.Items.Add(item);
            return item;
        }
        Item("workbench.undo", Avalonia.Input.Key.Z, () => _editor.Undo(), () => _editor.CanUndo);
        Item("workbench.redo", Avalonia.Input.Key.Y, () => _editor.Redo(), () => _editor.CanRedo);
        Item("workbench.cut", Avalonia.Input.Key.X, () => _editor.Cut(), () => true);
        Item("workbench.copy", Avalonia.Input.Key.C, () => _editor.Copy());
        Item("workbench.paste", Avalonia.Input.Key.V, () => _editor.Paste(), () => true);
        Item("workbench.selectall", Avalonia.Input.Key.A, () => _editor.SelectAll());
        // S6.83o (P6 A): 問 Leaf Chat, with what is selected (only where Leaf Studio gave a way to ask)
        var askSep = new Separator();
        var ask = new MenuItem { Name = AskChatName, Header = t("chat.float.ask") };
        ask.Click += (_, _) => AskChat?.Invoke();
        menu.Items.Add(askSep);
        menu.Items.Add(ask);
        menu.Opening += (_, _) =>
        {
            foreach (var (item, can) in _writing) (item.IsVisible, item.IsEnabled) = (_area.Editing, can());
            askSep.IsVisible = ask.IsVisible = AskChat is not null;
        };
        _area.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Tab && e.KeyModifiers is Avalonia.Input.KeyModifiers.None or Avalonia.Input.KeyModifiers.Shift) e.Handled |= IndentMany(e.KeyModifiers == Avalonia.Input.KeyModifiers.Shift);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _area.IndentationStrategy = new SmartIndent(() => _tab?.Language.Language ?? SyntaxLanguage.Plain, () => _editor.Options.IndentationString);
        _editor.ContextFlyout = menu;
        // the component's own search has its own words and colours; the workbench's 尋找 is used
        _editor.TemplateApplied += (_, _) => _editor.SearchPanel?.Uninstall();
        Content = _editor;
        _editor.LayoutUpdated += (_, _) => GoToPlace();
        DetachedFromVisualTree += (_, _) => Remember();
    }

    /// <summary>The scroll bars know the new text only after some rounds of layout.</summary>
    private void GoToPlace()
    {
        if (_place is not { } place || _editor.ViewportHeight <= 0) return;
        bool there = Math.Abs(_editor.VerticalOffset - place.Y) < 1 && Math.Abs(_editor.HorizontalOffset - place.X) < 1;
        if (there || ++_tries > 8)
        {
            _place = null;
            return;
        }
        if (_editor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } bars) bars.Offset = place;          // ScrollToVerticalOffset of the component does nothing
        Dispatcher.UIThread.Post(_editor.InvalidateArrange, DispatcherPriority.Background);
    }

    internal TextEditor Editor => _editor;

    public const string AskChatName = "WorkbenchAskChat";

    /// <summary>S6.83o (P6 A): 問 Leaf Chat in the right-click menu; null: not shown.</summary>
    public Action? AskChat { get; set; }

    /// <summary>S6.73: the marks of Git beside the line numbers; the page says which blocks a tab has.</summary>
    internal GitMargin GitMarks { get; }
    public Func<DocumentTab?, IReadOnlyList<LeafStem.Engine.Git.GitLineDiffHunk>> HunksFor { get; set; } = _ => [];
    internal DocumentTab? Shown => _tab;
    public void RedrawGit() => GitMarks.InvalidateVisual();
    /// <summary>S6.74: the marks at the tests; the page says which tests a tab has.</summary>
    internal TestMargin TestMarks { get; }
    public Func<CodeView, DocumentTab?, IReadOnlyList<LeafStem.Core.Models.DiscoveredTestCase>> TestsFor { get; set; } = (_, _) => [];
    public void RedrawTests() => TestMarks.Again();
    internal FoldingManager? Folding => _folding;
    private IBrush? Brush(string token) => this.TryFindResource(LeafColors.Key(token), ActualThemeVariant, out object? found) ? found as IBrush : null;

    public int Line => _area.Caret.Line;
    public int Column => _area.Caret.Column;
    public int SelectionStart => _editor.SelectionStart;

    /// <summary>S6.82: the lines chosen (the caret's line when nothing is), 1-based; null when no text is shown.</summary>
    public (int First, int Last)? ChosenLines
    {
        get
        {
            if (_editor.Document is not { } doc || doc.TextLength == 0 && _tab is null) return null;
            int start = Math.Clamp(_editor.SelectionStart, 0, doc.TextLength), end = Math.Clamp(start + _editor.SelectionLength, 0, doc.TextLength);
            return (doc.GetLineByOffset(start).LineNumber, doc.GetLineByOffset(end).LineNumber);
        }
    }
    public string SelectedText => _editor.SelectionLength is > 0 and <= 200 && !_editor.SelectedText.Contains('\n') ? _editor.SelectedText : "";
    public void FocusText() => _area.Focus();
    /// <summary>S6.76: all of the selection and the line it begins on ("" and the caret's line when nothing is selected).</summary>
    public (string Text, int Line) Selection => _editor.SelectionLength > 0 && _editor.Document is { } doc
        ? (_editor.SelectedText, doc.GetLineByOffset(_editor.SelectionStart).LineNumber) : ("", Line);

    /// <summary>Shows the tab where the reader was in it.</summary>
    public void Show(DocumentTab tab)
    {
        if (ReferenceEquals(_tab, tab) && ReferenceEquals(_editor.Document, tab.Document))
        {
            _area.Title = tab.FileName;
            Write(!_passive && tab.Editing);
            Redraw();
            TestMarks.Again();
            return;
        }
        Remember();
        ForgetLsp();          // S6.75
        if (_folding is not null) FoldingManager.Uninstall(_folding);
        (_folding, _folds) = (null, null);
        _marks.Matches = [];
        _tab = tab;
        _area.Title = tab.FileName;
        _moving = true;          // putting it back is not a movement of the person's
        try
        {
            _editor.Document = _shown = tab.Document;
            _editor.CaretOffset = Math.Min(Where(tab).Caret, tab.Document!.TextLength);
            _folding = FoldingManager.Install(_area);
            Write(!_passive && tab.Editing, another: true);
            Fold();
        }
        finally { _moving = false; }
        (_place, _tries) = (new Vector(Where(tab).ScrollX, Where(tab).ScrollY), 0);
        _editor.InvalidateArrange();
        TestMarks.Again();
        Moved();
    }

    /// <summary>S6.64: shows the tab again from its place, without first keeping where this view is now (the places were exchanged).</summary>
    public void ShowAgain(DocumentTab tab)
    {
        (_tab, _shown) = (null, null);
        Show(tab);
    }

    /// <summary>Tab and Shift+Tab over very many lines, as one change: the component changes line after line, which would stop the window.</summary>
    private bool IndentMany(bool back)
    {
        if (!_area.Editing || _editor.Document is not { } doc || _editor.SelectionLength == 0 || _area.Selection is AvaloniaEdit.Editing.RectangleSelection) return false;
        var (first, last) = (doc.GetLineByOffset(_editor.SelectionStart), doc.GetLineByOffset(_editor.SelectionStart + _editor.SelectionLength));
        if (last.Offset == _editor.SelectionStart + _editor.SelectionLength && last.PreviousLine is { } before) last = before;
        if (last.LineNumber - first.LineNumber < 500) return false;
        string unit = _editor.Options.IndentationString, all = doc.GetText(first.Offset, last.EndOffset - first.Offset);
        var made = new System.Text.StringBuilder(all.Length + (last.LineNumber - first.LineNumber + 1) * unit.Length);
        for (var line = first; line is not null && line.LineNumber <= last.LineNumber; line = line.NextLine)
        {
            int from = line.Offset - first.Offset, length = line == last ? line.Length : line.TotalLength, skip = 0;
            if (!back) made.Append(unit);
            else if (line.Length > 0 && all[from] == '\t') skip = 1;
            else while (skip < Math.Min(_editor.Options.IndentationSize, line.Length) && all[from + skip] == ' ') skip++;
            made.Append(all, from + skip, length - skip);
        }
        int start = first.Offset;
        if (back && made.Length == all.Length) return true;          // nothing to take away
        doc.Replace(start, all.Length, made.ToString());
        _editor.Select(start, made.Length);
        return true;
    }

    /// <summary>S6.62: 編輯 or 唯讀. Tab writes what the file is indented with.</summary>
    private void Write(bool editing, bool another = false)
    {
        if (!another && _area.Editing == editing && _editor.IsReadOnly == !editing) return;
        _area.Editing = editing;
        _editor.IsReadOnly = !editing;
        if (!editing) StopComposing();
        if (!editing || _editor.Document is not { } doc) return;
        int tabs = 0, spaces = 0;
        for (var line = doc.GetLineByNumber(1); line is not null && line.LineNumber <= 2000; line = line.NextLine)
        {
            if (line.Length == 0) continue;
            char first = doc.GetCharAt(line.Offset);
            if (first == '\t') tabs++;
            else if (first == ' ') spaces++;
        }
        _editor.Options.ConvertTabsToSpaces = tabs <= spaces;
        _editor.Options.IndentationSize = 4;
    }

    /// <summary>The colours or foldings have come.</summary>
    public void Redraw()
    {
        Fold();
        _area.TextView.Redraw();
    }

    public void Remember()
    {
        if (_tab is not { } tab || _shown is null || !ReferenceEquals(_shown, _editor.Document)) return;
        var place = Where(tab);
        place.Caret = _editor.CaretOffset;
        if (_place is null) (place.ScrollX, place.ScrollY) = (_editor.HorizontalOffset, _editor.VerticalOffset);
        if (_folding is null || _folds is null) return;
        RememberFolds(tab);
    }

    private void RememberFolds(DocumentTab tab)
    {
        var folded = Where(tab).Folded;
        folded.Clear();
        foreach (var fold in _folding!.AllFoldings)
            if (fold.IsFolded) folded.Add(_editor.Document.GetLineByOffset(fold.StartOffset).LineNumber);
    }

    public void Clear()
    {
        Remember();
        ForgetLsp();
        if (_folding is not null) FoldingManager.Uninstall(_folding);
        (_folding, _folds, _tab) = (null, null, null);
        _marks.Matches = [];
        _shown = null;
        _editor.Document = new TextDocument();
    }

    private void Fold()
    {
        if (_folding is null || _tab is not { } tab || ReferenceEquals(_folds, tab.Folds)) return;
        // after typing the lines have other numbers: what is closed now counts
        if (_folds is not null && _folding.AllFoldings.Any()) RememberFolds(tab);
        _folds = tab.Folds;
        var doc = _editor.Document;
        var all = new List<NewFolding>();
        foreach (var region in _folds)
        {
            if (region.EndLine > doc.LineCount || region.EndLine <= region.StartLine) continue;
            all.Add(new NewFolding(doc.GetLineByNumber(region.StartLine).EndOffset, doc.GetLineByNumber(region.EndLine).EndOffset)
            {
                Name = " … ", DefaultClosed = Where(tab).Folded.Contains(region.StartLine),
            });
        }
        all.Sort((a, b) => a.StartOffset.CompareTo(b.StartOffset));
        _folding.UpdateFoldings(all, -1);
    }

    private void Moved()
    {
        _area.Tell();
        CaretMoved?.Invoke();
    }

    /// <summary>Closes or opens the innermost part around the cursor.</summary>
    public void FoldHere(bool close)
    {
        if (FoldOf(close) is not { } here) return;
        here.IsFolded = close;
        if (close) _editor.CaretOffset = here.StartOffset;
    }

    public bool CanFoldHere(bool close) => FoldOf(close) is not null;

    private FoldingSection? FoldOf(bool close)
    {
        if (_folding is null) return null;
        var line = _editor.Document.GetLineByNumber(_area.Caret.Line);
        return _folding.AllFoldings.Where(f => f.IsFolded != close && f.StartOffset <= line.EndOffset && f.EndOffset >= line.Offset).MaxBy(f => f.StartOffset);
    }

    public void SetMatches(IReadOnlyList<MatchSpan> matches)
    {
        _marks.Matches = matches;
        _area.TextView.InvalidateLayer(_marks.Layer);
    }

    /// <summary>Selects a part and brings it into view; what is folded over it is opened.</summary>
    public void Reveal(int start, int length)
    {
        if (_folding is not null)
            foreach (var fold in _folding.AllFoldings)
                if (fold.IsFolded && fold.StartOffset < start + length && fold.EndOffset > start) fold.IsFolded = false;
        _editor.Select(start, length);
        var place = _editor.Document.GetLocation(start + length);
        _editor.ScrollTo(place.Line, place.Column);
    }
}
