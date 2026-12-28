using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Edit;

internal sealed class HandwritingBoardView : Panel
{
    private readonly HandwritingBoardViewModel _board;
    private readonly Func<string, string> _t;
    private readonly Func<bool, string, Task<string?>> _pick;
    private readonly Grid _body = new() { RowDefinitions = new RowDefinitions("*,Auto") };
    private readonly StackPanel _bottom = new() { Spacing = 3 };
    private readonly Border _question = new() { IsVisible = false, Name = HandwritingNames.Ask };
    private readonly LeafFrame _frame;
    private readonly ScrollViewer _scroll;
    private Control? _popup;
    private TaskCompletionSource<string?>? _answer;
    private Control? _questionFocus;
    private bool _updating, _acting;

    internal HandwritingBoardView(HandwritingBoardViewModel board, Func<string, string> text, bool english,
        Func<bool, string, Task<string?>> pick, Func<bool> animations)
    {
        _board = board;
        _t = text;
        _pick = pick;
        Background = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0));

        var top = new StackPanel { Spacing = 3 };
        var pad = new HandwritingPadControl(board) { Name = HandwritingNames.Pad };
        top.Children.Add(Note("hint"));
        top.Children.Add(pad);
        var count = new TextBlock { Name = HandwritingNames.Count, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        top.Children.Add(Wrap(Button(HandwritingNames.Undo, "undo", board.Undo), Button(HandwritingNames.Redo, "redo", board.Redo),
            Button(HandwritingNames.Clear, "clear", board.Clear), Box(HandwritingNames.Guides, "guides", () => board.Guides, v => board.Guides = v),
            Box(HandwritingNames.Steady, "steady", () => board.Steady, v => board.Steady = v, requiresService: true), count));
        var divider = new Border { Height = 1, Margin = new Thickness(0, 2) };
        divider[!Border.BackgroundProperty] = Leaf.Res("Border");
        top.Children.Add(divider);

        var recognize = AsyncButton(HandwritingNames.Recognize, "recognize", board.Recognize, independent: true);
        top.Children.Add(Wrap(
            Choice(HandwritingNames.Engine, "engine", HandwritingBoardViewModel.Engines, () => board.Engine, v => board.Engine = v),
            recognize, Note("engine_note")));

        var memoryNote = Note("memory_note");
        memoryNote.Name = HandwritingNames.MemoryNote;
        var memoryClear = AsyncButton(HandwritingNames.MemoryClear, "memory_clear", async () => await board.ClearMemory());
        top.Children.Add(Wrap(Box(HandwritingNames.Memory, "memory", () => board.Memory, v => board.Memory = v, requiresService: true),
            memoryClear, memoryNote));
        top.Children.Add(Wrap(
            Choice(HandwritingNames.Mode, "mode", HwOptions.Modes, () => board.Mode, v => board.Mode = v),
            Choice(HandwritingNames.Scope, "scope", HwOptions.Scopes, () => board.Scope, v => board.Scope = v)));

        top.Children.Add(Wrap(Box(HandwritingNames.Live, "live", () => board.Live, v => board.Live = v), Note("live_note")));
        top.Children.Add(Wrap(
            Box(HandwritingNames.V799, "v799", () => board.V799, v => board.V799 = v),
            Box(HandwritingNames.V7910, "v7910", () => board.V7910, v => board.V7910 = v),
            Box(HandwritingNames.Gs01, "gs01", () => board.Gs01, v => board.Gs01 = v),
            Box(HandwritingNames.Imitated, "imitated", () => board.Imitated, v => board.Imitated = v)));

        var status = new TextBlock { Name = HandwritingNames.Status, TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
        var detail = Button(HandwritingNames.Detail, "detail", ShowDetail);
        var statusRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(detail, Dock.Right);
        statusRow.Children.Add(detail);
        statusRow.Children.Add(status);
        top.Children.Add(statusRow);
        top.Children.Add(Note("candidates"));
        var candidates = new ListBox { Name = HandwritingNames.Candidates, Height = 78 };
        candidates.SelectionChanged += (_, _) => { if (!_updating) board.SelectedCandidate = candidates.SelectedIndex; };
        top.Children.Add(candidates);

        _scroll = new ScrollViewer
        {
            Content = top, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        _body.Children.Add(_scroll);

        var entry = new TextBox { Name = HandwritingNames.Entry };
        entry.PropertyChanged += (_, e) =>
        {
            if (!_updating && e.Property == TextBox.TextProperty) board.Entry = entry.Text ?? "";
        };
        var load = AsyncButton(HandwritingNames.Load, "load", Load);
        var export = AsyncButton(HandwritingNames.Export, "export", async () => await board.ExportTestInk(name => _pick(true, name)));
        var imitate = AsyncButton(HandwritingNames.Imitate, "imitate", board.AddImitated);
        var predict = AsyncButton(HandwritingNames.Predict, "predict", ShowPredictions);
        var remember = AsyncButton(HandwritingNames.Remember, "remember", async () => await board.RememberOnly());
        _bottom.Children.Add(Note("entry"));
        _bottom.Children.Add(entry);
        _bottom.Children.Add(Wrap(
            Choice(HandwritingNames.Size, "size", HandwritingBoardViewModel.FontSizes, () => board.FontSize, v => board.FontSize = v),
            Box(HandwritingNames.Handfont, "handfont", () => board.Handfont, v => board.Handfont = v, requiresService: true)));
        _bottom.Children.Add(Wrap(load, export, imitate, predict));
        _question.Margin = new Thickness(0, 2);
        _bottom.Children.Add(_question);
        _bottom.Children.Add(Wrap(remember, AsyncButton(HandwritingNames.Confirm, "confirm", async () => await board.Confirm()),
            Button(HandwritingNames.Cancel, "cancel", board.Cancel)));
        Grid.SetRow(_bottom, 1);
        _body.Children.Add(_bottom);

        _frame = new LeafFrame(_body, new TextBlock { Text = T("title") }, board.Cancel,
            HandwritingNames.CloseIcon, T("cancel"), scroll: false)
        {
            Name = HandwritingNames.Board, MaxWidth = 980, HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center, AnimationsEnabled = animations,
            Padding = new Thickness(14, 6, 14, 10),
        };
        Children.Add(_frame);
        SizeChanged += (_, _) => _frame.MaxHeight = Bounds.Height;
        AddHandler(KeyDownEvent, HandleBoardKey, RoutingStrategies.Tunnel);
        board.Ask = Ask;

        board.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(board.CountText): count.Text = board.CountText; break;
                case nameof(board.StatusShort): status.Text = board.StatusShort; break;
                case nameof(board.MemoryNote): memoryNote.Text = board.MemoryNote; break;
                case nameof(board.CanRecognize): recognize.IsEnabled = board.CanRecognize; break;
                case nameof(board.Ready):
                    memoryClear.IsEnabled = load.IsEnabled = export.IsEnabled = imitate.IsEnabled = board.Ready;
                    break;
                case nameof(board.Candidates):
                    Sync(() => candidates.ItemsSource = board.Candidates.Select(c => english ? c.DisplayEn : c.Display).ToList());
                    break;
                case nameof(board.SelectedCandidate): Sync(() => candidates.SelectedIndex = board.SelectedCandidate); break;
                case nameof(board.Entry): Sync(() => entry.Text = board.Entry); break;
            }
        };
        count.Text = board.CountText;
        status.Text = board.StatusShort;
        memoryNote.Text = board.MemoryNote;
        recognize.IsEnabled = board.CanRecognize;
        memoryClear.IsEnabled = load.IsEnabled = export.IsEnabled = imitate.IsEnabled = board.Ready;
        entry.Text = board.Entry;
    }

    internal void Show()
    {
        _frame.PlayOpen();
        _frame.CloseButton.Focus();
    }

    internal void Stop()
    {
        FinishQuestion(null, restoreFocus: false);
        _board.Ask = _ => Task.FromResult<string?>(null);
    }

    private string T(string key) => _t("edit.hw." + key);

    private TextBlock Note(string key) => new()
    {
        Text = T(key), TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small), VerticalAlignment = VerticalAlignment.Center,
    };

    private static WrapPanel Wrap(params Control[] controls)
    {
        var panel = new WrapPanel { ItemSpacing = 7, LineSpacing = 2 };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }

    private Button Button(string name, string key, Action click)
    {
        var button = new Button { Name = name, Content = T(key), Padding = new Thickness(8, 3), MinHeight = 26 };
        button.Click += (_, _) => click();
        return button;
    }

    private Button AsyncButton(string name, string key, Func<Task> click, bool independent = false)
    {
        var button = new Button { Name = name, Content = T(key), Padding = new Thickness(8, 3), MinHeight = 26 };
        button.Click += async (_, _) =>
        {
            if (independent) await click();
            else await RunAction(click);
        };
        return button;
    }

    private async Task RunAction(Func<Task> action)
    {
        if (_acting || _answer is not null) return;
        _acting = true;
        try { await action(); }
        finally { _acting = false; }
    }

    private void Sync(Action update)
    {
        _updating = true;
        try { update(); }
        finally { _updating = false; }
    }

    private CheckBox Box(string name, string key, Func<bool> get, Action<bool> set, bool requiresService = false)
    {
        var box = new CheckBox
        {
            Name = name, Content = new TextBlock { Text = T(key), TextWrapping = TextWrapping.Wrap },
            IsChecked = get(), IsEnabled = !requiresService || _board.Ready, MinHeight = 24, Padding = new Thickness(0, 2),
        };
        box.IsCheckedChanged += (_, _) => { if (!_updating) set(box.IsChecked == true); };
        _board.PropertyChanged += (_, _) =>
        {
            if (box.IsChecked != get()) Sync(() => box.IsChecked = get());
            if (requiresService) box.IsEnabled = _board.Ready;
        };
        return box;
    }

    private Control Choice<TValue>(string name, string key, IReadOnlyList<TValue> items, Func<TValue> get, Action<TValue> set)
    {
        var values = items.ToList();
        var labels = values.Select(v => v is string s ? T(key + "." + s) : v?.ToString() ?? "").ToList();
        int Index() => values.IndexOf(get());
        var combo = new ComboBox { Name = name, ItemsSource = labels, SelectedIndex = Index(), MinHeight = 26, Padding = new Thickness(8, 3) };
        combo.SelectionChanged += (_, _) =>
        {
            if (!_updating && combo.SelectedIndex >= 0) set(items[combo.SelectedIndex]);
        };
        _board.PropertyChanged += (_, _) =>
        {
            int index = Index();
            if (combo.SelectedIndex != index) Sync(() => combo.SelectedIndex = index);
        };
        return Wrap(Note(key), combo);
    }

    private async Task Load()
    {
        if (await _pick(false, "") is { } path) await _board.LoadTestInk(path);
    }

    private Task<string?> Ask(BoardQuestion question)
    {
        if (_answer is not null) return Task.FromResult<string?>(null);
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _answer = answer;
        _questionFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;

        var content = new StackPanel { Spacing = 4 };
        content.Children.Add(new TextBlock { Name = HandwritingNames.AskTitle, Text = question.Title, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new TextBlock { Name = HandwritingNames.AskText, Text = question.Message, TextWrapping = TextWrapping.Wrap });
        TextBox? input = question.Kind == BoardQuestionKind.Input ? new TextBox { Name = HandwritingNames.AskInput } : null;
        if (input is not null)
        {
            content.Children.Add(input);
            input.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                FinishQuestion(input.Text ?? "");
                e.Handled = true;
            };
        }
        var dismiss = Button(question.Kind == BoardQuestionKind.Notice ? HandwritingNames.AskClose : HandwritingNames.AskNo,
            question.Kind == BoardQuestionKind.Notice ? "close" : "no", () => FinishQuestion(null));
        var actions = question.Kind == BoardQuestionKind.Notice ? Wrap(dismiss)
            : Wrap(Button(HandwritingNames.AskYes, "yes", () => FinishQuestion(input?.Text ?? "")), dismiss);
        content.Children.Add(actions);
        _question.Child = content;
        _question.IsVisible = true;
        _frame.CloseButton.IsEnabled = _scroll.IsEnabled = false;
        foreach (var control in _bottom.Children)
            if (!ReferenceEquals(control, _question)) control.IsEnabled = false;
        if (_popup is not null)
        {
            _popup.IsVisible = false;
            _frame.IsEnabled = true;
        }
        (input as Control ?? dismiss).Focus();
        return answer.Task;
    }

    private void FinishQuestion(string? result, bool restoreFocus = true)
    {
        if (_answer is not { } answer) return;
        _answer = null;
        _question.IsVisible = false;
        _question.Child = null;
        _frame.CloseButton.IsEnabled = true;
        foreach (var control in _bottom.Children) control.IsEnabled = true;
        _scroll.IsEnabled = true;
        if (_popup is not null)
        {
            _popup.IsVisible = true;
            _frame.IsEnabled = false;
        }
        if (restoreFocus) _questionFocus?.Focus();
        _questionFocus = null;
        answer.TrySetResult(result);
    }

    private void HandleBoardKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_answer is not null) FinishQuestion(null);
            else if (_popup is not null) ClosePopup();
            else _board.Cancel();
            e.Handled = true;
        }
        else if (_answer is null && _popup is null && e.Source is not TextBox &&
                 (e.KeyModifiers & KeyModifiers.Control) != 0 && e.Key is Key.Z or Key.Y)
        {
            if (e.Key == Key.Z) _board.Undo();
            else _board.Redo();
            e.Handled = true;
        }
    }

    private void ShowDetail()
    {
        var text = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(_board.Status) ? T("detail.empty") : _board.Status.Trim(),
            TextWrapping = TextWrapping.Wrap,
        };
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(text);
        stack.Children.Add(Button(HandwritingNames.StatusDetailClose, "close", ClosePopup));
        ShowPopup(HandwritingNames.StatusDetail, "detail.title", stack);
    }

    private async Task ShowPredictions()
    {
        if (await _board.Predictions() is not { } phrases) return;
        var list = new ListBox { Name = HandwritingNames.PhraseList, ItemsSource = phrases, MaxHeight = 235, MinHeight = 40 };
        void Use()
        {
            if (list.SelectedItem is not string phrase) return;
            _board.UsePhrase(phrase);
            ClosePopup();
        }
        list.DoubleTapped += (_, _) => Use();
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(Note("predict.note"));
        stack.Children.Add(list);
        stack.Children.Add(Wrap(Button(HandwritingNames.PhraseUse, "predict.use", Use),
            AsyncButton(HandwritingNames.PhraseClear, "predict.clear", async () =>
            {
                if (await _board.ClearPhrases()) ClosePopup();
            }), Button(HandwritingNames.PhraseCancel, "predict.cancel", ClosePopup)));
        ShowPopup(HandwritingNames.Phrases, "predict.title", stack);
        list.Focus();
    }

    private void ShowPopup(string name, string titleKey, Control content)
    {
        ClosePopup();
        var frame = new LeafFrame(content, new TextBlock { Text = T(titleKey) }, ClosePopup, name + "CloseIcon", T("close"))
        {
            Name = name, MaxWidth = 580, MaxHeight = Math.Max(120, Bounds.Height - 30),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            AnimationsEnabled = _frame.AnimationsEnabled,
        };
        _popup = frame;
        _frame.IsEnabled = false;
        Children.Add(frame);
        frame.PlayOpen();
        frame.CloseButton.Focus();
    }

    private void ClosePopup()
    {
        if (_popup is not { } popup) return;
        Children.Remove(popup);
        _popup = null;
        _frame.IsEnabled = true;
        _frame.CloseButton.Focus();
    }
}

internal sealed class HandwritingPadControl : Control
{
    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#202b3d"));
    private static readonly Pen StrokePen = new(Ink, 2.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private static readonly (double Y, Pen Pen)[] Guides =
    [
        (.18, new Pen(new SolidColorBrush(Color.Parse("#dfe8f5")))),
        (.42, new Pen(new SolidColorBrush(Color.Parse("#b3cbe9")), 1, new DashStyle([4, 3], 0))),
        (.74, new Pen(new SolidColorBrush(Color.Parse("#86aadb")), 1.5)),
        (.90, new Pen(new SolidColorBrush(Color.Parse("#dfe8f5")))),
    ];

    private readonly HandwritingBoardViewModel _board;
    private IPointer? _pointer;
    private Point _last;

    internal HandwritingPadControl(HandwritingBoardViewModel board)
    {
        _board = board;
        MaxWidth = HandwritingBoardViewModel.BoardWidth;
        Height = HandwritingBoardViewModel.BoardHeight;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        Cursor = new Cursor(StandardCursorType.Cross);
        ClipToBounds = true;
        Focusable = true;
        board.PadChanged += InvalidateVisual;
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
        if (_board.Guides)
        {
            foreach (var (y, pen) in Guides)
                context.DrawLine(pen, Position(0, y), Position(1, y));
        }
        foreach (var stroke in _board.Pad.Strokes) DrawStroke(context, stroke);
        DrawStroke(context, _board.Pad.Active);
    }

    private Point Position(double x, double y) => new(x * Bounds.Width, y * Bounds.Height);

    private void DrawStroke(DrawingContext context, IReadOnlyList<(double X, double Y)> stroke)
    {
        if (stroke.Count == 0) return;
        var start = Position(stroke[0].X, stroke[0].Y);
        if (stroke.Count == 1)
        {
            context.DrawEllipse(Ink, null, start, 2, 2);
            return;
        }

        var path = new StreamGeometry();
        using (var geometry = path.Open())
        {
            geometry.BeginFigure(start, isFilled: false);
            for (int i = 1; i < stroke.Count; ++i)
                geometry.LineTo(Position(stroke[i].X, stroke[i].Y));
            geometry.EndFigure(isClosed: false);
        }
        context.DrawGeometry(null, StrokePen, path);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_pointer is not null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        _last = Fraction(e);
        _board.Press(_last.X, _last.Y);
        if (_board.Pad.IsActive)
        {
            _pointer = e.Pointer;
            e.Pointer.Capture(this);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!ReferenceEquals(e.Pointer, _pointer)) return;
        _last = Fraction(e);
        _board.Move(_last.X, _last.Y);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!ReferenceEquals(e.Pointer, _pointer) || e.InitialPressMouseButton != MouseButton.Left) return;
        _pointer = null;
        _last = Fraction(e);
        _board.Release(_last.X, _last.Y);
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (!ReferenceEquals(e.Pointer, _pointer)) return;
        _pointer = null;
        _board.Release(_last.X, _last.Y);
    }

    private Point Fraction(PointerEventArgs e)
    {
        var pt = e.GetPosition(this);
        return new Point(pt.X / Math.Max(1, Bounds.Width), pt.Y / Math.Max(1, Bounds.Height));
    }
}
