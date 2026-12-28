using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;
using Path = System.IO.Path;

namespace DuplexScanPDF.Shell.UI.Report;

/// <summary>S4.12 ⑤ page in the shell: a short explanation, 「開啟」 and 「從合集帶入」 (off while ① has no pages), a
/// status line and a busy sign. A successful open starts the presentation in a <see cref="ReportWindow"/> (D161:
/// its own full-screen window); closing it comes back here. Leaf look, dark mode, English, animations off as the
/// shell. Contract and body by Claude (D166 B).</summary>
public sealed class ReportPage : UserControl
{
    public static class Names
    {
        public const string Page = "ReportPage", Title = "ReportTitle", Intro = "ReportIntro", Open = "ReportOpen",
            FromCollection = "ReportFromCollection", Status = "ReportStatus", Busy = "ReportBusy";
    }

    private readonly Func<string, string> _text;
    private readonly LeafButton _open, _fromCollection;
    private readonly TextBlock _status, _busy;
    private readonly BusyMark _working;
    private ReportWindow? _window;
    private readonly ShellViewModel? _shell;

    public ReportPage(ReportViewModel vm, Func<string, string> text, string title, UiPrefs? prefs = null, bool english = false)
        : this(vm, text, title, prefs, english, null) { }

    internal ReportPage(ReportViewModel vm, Func<string, string> text, string title, UiPrefs? prefs, bool english, ShellViewModel? shell)
    {
        ViewModel = vm;
        Prefs = prefs;
        English = english;
        _text = text;
        _shell = shell;
        Name = Names.Page;
        DataContext = vm;
        PickOpen = PickFiles;
        ShowWindow = ShowFullScreen;

        var heading = Label(Names.Title, title, 19);
        heading.FontWeight = FontWeight.SemiBold;
        var intro = Label(Names.Intro, T("report.intro"), wrap: true);
        _open = Button(Names.Open, "report.open", "report.open.tip", LeafButtonKind.Primary, async () =>
        {
            var current = ViewContinuation.Capture(this, () => (ViewModel.Slides, ViewModel.Presenting));
            var files = await PickOpen();
            if (current() && files.Count > 0) await ViewModel.OpenSources(files, current);
        });
        _fromCollection = Button(Names.FromCollection, "report.fromCollection", "report.fromCollection.tip", LeafButtonKind.Secondary,
            () => ViewModel.OpenFromCollection(ViewContinuation.Capture(this)));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Children = { _open, _fromCollection } };
        _status = Label(Names.Status, wrap: true);
        _status.MaxLines = 3;
        _status.TextAlignment = TextAlignment.Center;
        _busy = Label(Names.Busy, T("report.busy"));
        _working = new BusyMark(prefs, _busy) { HorizontalAlignment = HorizontalAlignment.Center };
        var card = new LeafCard(new StackPanel
        {
            Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { intro, actions, _working, _status },
        })
        {
            MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8, Margin = new Thickness(12, 6, 12, 10) };
        root.Children.Add(heading);
        Grid.SetRow(card, 1);
        root.Children.Add(card);
        Content = root;
        Refresh();
    }

    public ReportViewModel ViewModel { get; }
    public UiPrefs? Prefs { get; }
    public bool English { get; }

    public Func<Task<IReadOnlyList<string>>> PickOpen { get; set; }

    public Action<ReportWindow> ShowWindow { get; set; }

    public ReportWindow? Window => _window;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ViewModel.PropertyChanged += OnViewModelChanged;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ViewModel.PropertyChanged -= OnViewModelChanged;
        // leaving mode 5 ends the presentation (its window would otherwise outlive the page)
        _window?.Close();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        Refresh();
        if (e.PropertyName is nameof(ReportViewModel.Presenting) or "" or null && ViewModel.Presenting && _window is null) Present();
    }

    private void Refresh()
    {
        _open.IsEnabled = !ViewModel.Busy && !ViewModel.Presenting;
        _fromCollection.IsEnabled = ViewModel.CanOpenFromCollection && !ViewModel.Presenting;
        _working.Set(ViewModel.Busy, ViewModel.Finished);
        _status.Text = ViewModel.Status;
        _status.IsVisible = ViewModel.Status.Length > 0;
    }

    /// <summary>The presentation started: its window, closed with the presentation.</summary>
    private void Present()
    {
        var window = new ReportWindow(ViewModel, _text, Prefs, English, _shell);
        _window = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_window, window)) _window = null;
            ViewModel.Close();
            Refresh();
        };
        ShowWindow(window);
    }

    /// <summary>Full screen on the screen Leaf is on, owned by Leaf's window.</summary>
    private void ShowFullScreen(ReportWindow window)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            var screen = owner.Screens.ScreenFromWindow(owner) ?? owner.Screens.Primary;
            if (screen is not null)
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Position = screen.WorkingArea.Position;
            }
            window.WindowState = WindowState.FullScreen;
            window.Show(owner);
        }
        else
        {
            window.WindowState = WindowState.FullScreen;
            window.Show();
        }
    }

    private async Task<IReadOnlyList<string>> PickFiles()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage) return [];
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("report.open.tip"), AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType(T("report.open.tip")) { Patterns = SourceList.SupportedInputs.Select(ext => "*" + ext).ToArray() }],
        });
        return files.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
    }

    private LeafButton Button(string name, string key, string tipKey, LeafButtonKind kind, Func<Task> action)
    {
        var button = new LeafButton(kind, T(key), prefs: Prefs, english: English) { Name = name };
        ToolTip.SetTip(button, T(tipKey));
        button.Click += async (_, _) => await action();
        return button;
    }

    private static TextBlock Label(string name, string text = "", double size = LeafMetrics.Body, bool wrap = false)
    {
        var label = new TextBlock
        {
            Name = name, Text = text, [!TextBlock.FontSizeProperty] = LeafType.Of(size), VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        label[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        return label;
    }

    private string T(string key) => _text(key);
}

/// <summary>A pointer step fed to <see cref="ReportWindow.Feed"/>.</summary>
public enum ReportInput
{
    Down, Move, Up, Leave,
}

/// <summary>S4.12 the presentation (modes_ui._open_report_workspace's window): dark background; the toolbar on top
/// (上一頁, 下一頁, 紅筆, 藍筆, 細, 粗, 雷射筆, 橡皮擦, 復原, 清除本頁, 插入空白頁, 關閉: Leaf icon buttons with an
/// automation name and a tooltip, no symbol characters), the page strip on the left (page numbers first, thumbnails
/// made in the background; the current page framed; a click jumps; can be folded), the page in the middle (as large as
/// fits, aspect kept; a blank page is a white A4 sheet) with the ink and the laser dot over it, and the info line at the
/// bottom (page, tool, the notice that the ink is temporary, the timer). Keys as the Tk version: Left/Right,
/// PageUp/PageDown, Space; R, B, 1, 2, L, E, Z, C; Escape closes. Closing (Escape, 關閉, the window's own close)
/// calls <see cref="ReportViewModel.Close"/>. At 1024 px wide nothing leaves the window. Mouse, pen and touch draw
/// (D162): fixed widths, a pen's eraser end erases, and touch is ignored while a pen is down (palm). Contract and body
/// by Claude (D166 B).</summary>
public sealed class ReportWindow : Window
{
    public static class Names
    {
        public const string Window = "ReportWindow", Toolbar = "ReportToolbar", Info = "ReportInfo", Strip = "ReportStrip",
            StripToggle = "ReportStripToggle", Stage = "ReportStage", LaserDot = "ReportLaser",
            Prev = "ReportPrev", Next = "ReportNext", Red = "ReportRed", Blue = "ReportBlue", Thin = "ReportThin", Thick = "ReportThick",
            Laser = "ReportLaserTool", Eraser = "ReportEraser", Undo = "ReportUndo", Clear = "ReportClear", Blank = "ReportBlank",
            Close = "ReportClose", PageText = "ReportPageText", ToolText = "ReportToolText", Notice = "ReportNotice", Timer = "ReportTimer";
        /// <summary>Thumbnail i of the strip: ThumbPrefix + i.</summary>
        public const string ThumbPrefix = "ReportThumb";
        /// <summary>The strip's width when open (Tk: 150).</summary>
        public const double StripWidth = 150;
        /// <summary>The toolbar buttons, in order.</summary>
        public static readonly IReadOnlyList<string> Tools = [Prev, Next, Red, Blue, Thin, Thick, Laser, Eraser, Undo, Clear, Blank, Close];
    }

    /// <summary>Tk: THUMB_W, THUMB_H, GAP (and 14 for the number under each thumbnail).</summary>
    private const double ThumbW = 110, ThumbH = 150, Gap = 12, ItemHeight = ThumbH + Gap + 14;
    /// <summary>How long the page waits after the last page change or resize before it is drawn large.</summary>
    private static readonly TimeSpan RenderDelay = TimeSpan.FromMilliseconds(60);
    private const int MaxRenderSide = 2400;

    private readonly Func<string, string> _text;
    private readonly UiPrefs? _prefs;
    private readonly bool _english;
    private readonly Dictionary<string, ToolButton> _tools = [];
    private readonly ToolButton _stripToggle;
    private readonly Border _strip;
    private readonly ScrollViewer _stripScroll;
    private readonly StackPanel _thumbs = new() { Spacing = 0 };
    private readonly List<Button> _thumbItems = [];
    private readonly Grid _stage;
    private readonly StageSurface _surface;
    private readonly Canvas _overlay = new() { IsHitTestVisible = false };
    private readonly Ellipse _laserDot;
    private readonly TextBlock _pageText, _toolText, _notice, _timer;
    private int _renderRequest, _thumbBuild;
    /// <summary>Thumbnail slots made per UI slice, and the pause between batches (a 120-page document is built in ten
    /// short slices).</summary>
    private const int ThumbBatch = 12;
    private static readonly TimeSpan BatchPause = TimeSpan.FromMilliseconds(15);
    private Bitmap? _page;
    private int _pageIndex = -1, _pageSide, _renderToken;
    private bool _pressed, _penDown, _closed;

    public ReportWindow(ReportViewModel vm, Func<string, string> text, UiPrefs? prefs = null, bool english = false)
        : this(vm, text, prefs, english, null) { }

    internal ReportWindow(ReportViewModel vm, Func<string, string> text, UiPrefs? prefs, bool english, ShellViewModel? shell)
    {
        ViewModel = vm;
        _text = text;
        _prefs = prefs;
        _english = english;
        Name = Names.Window;
        Title = T("report.window.title");
        RequestedThemeVariant = ThemeVariant.Dark;
        this[!BackgroundProperty] = Leaf.Res("Page");
        Width = 1280;
        Height = 800;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // toolbar
        _stripToggle = new ToolButton(Names.StripToggle, "thumbnails", T("report.strip.toggle"), T("report.strip.toggle.tip"), null, prefs, english);
        _stripToggle.Click += (_, _) => ToggleStrip();
        AddTool(Names.Prev, "page-prev", "prev", null, () => vm.Go(-1));
        AddTool(Names.Next, "page-next", "next", null, () => vm.Go(1));
        AddTool(Names.Red, "pen", "red", TempInk.Red, () => vm.SetColour(TempInk.Red));
        AddTool(Names.Blue, "pen", "blue", TempInk.Blue, () => vm.SetColour(TempInk.Blue));
        AddTool(Names.Thin, "line-thin", "thin", null, () => vm.SetWidth(false));
        AddTool(Names.Thick, "line-thick", "thick", null, () => vm.SetWidth(true));
        AddTool(Names.Laser, "laser", "laser", null, () => vm.ToggleTool(ReportViewModel.Laser));
        AddTool(Names.Eraser, "eraser", "eraser", null, () => vm.ToggleTool(ReportViewModel.Eraser));
        AddTool(Names.Undo, "undo", "undo", null, vm.Undo);
        AddTool(Names.Clear, "clear-page", "clear", null, vm.ClearPage);
        AddTool(Names.Blank, "add-page", "blank", null, vm.InsertBlank);
        AddTool(Names.Close, "close", "close", null, Close);
        var tools = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        tools.Children.Add(_stripToggle);
        tools.Children.Add(Separator());
        foreach (string name in Names.Tools)
        {
            tools.Children.Add(_tools[name]);
            if (name is Names.Next or Names.Blue or Names.Thick or Names.Eraser or Names.Blank) tools.Children.Add(Separator());
        }
        if (shell is not null)
        {
            Window? docInfo = null;
            var button = Components.DocumentInfoView.Button(shell, ShellViewModel.ReportKey);
            button.Click += (_, _) =>
            {
                if (docInfo is { IsVisible: true }) { docInfo.Activate(); return; }
                docInfo = Components.DocumentInfoView.ShowReport(this, shell, vm.Slides.ElementAtOrDefault(vm.Index)?.Page);
            };
            tools.Children.Add(button);
        }
        var toolbar = new Border { Name = Names.Toolbar, Child = tools, Padding = new Thickness(8, 4) };
        toolbar[!Border.BackgroundProperty] = Leaf.Res("Bar");

        // info line
        _pageText = Label(Names.PageText, "Text");
        ToolTip.SetTip(_pageText, T("report.keys"));
        _toolText = Label(Names.ToolText, "Accent");
        _notice = Label(Names.Notice, "Warn");
        _notice.Text = T("report.notice");
        _notice.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(_notice, T("report.notice"));
        _timer = Label(Names.Timer, "Text");
        _timer.FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace");
        _timer[!TextBlock.FontSizeProperty] = LeafType.Of(15);
        var infoGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), ColumnSpacing = 18 };
        infoGrid.Children.Add(_pageText);
        Place(infoGrid, _toolText, 1);
        Place(infoGrid, _notice, 2);
        Place(infoGrid, _timer, 3);
        var info = new Border { Name = Names.Info, Child = infoGrid, Padding = new Thickness(12, 6), MinHeight = 34 };
        info[!Border.BackgroundProperty] = Leaf.Res("Bar");

        // strip
        _stripScroll = new ScrollViewer
        {
            Content = _thumbs, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        _stripScroll.ScrollChanged += (_, _) => RequestVisibleThumbnails();
        _strip = new Border { Name = Names.Strip, Width = Names.StripWidth, Child = _stripScroll };
        _strip[!Border.BackgroundProperty] = Leaf.Res("Card");

        // stage
        _surface = new StageSurface(this);
        _laserDot = new Ellipse
        {
            Name = Names.LaserDot, Width = 14, Height = 14, IsVisible = false, IsHitTestVisible = false,
            Fill = new SolidColorBrush(Color.Parse("#ff1744")), Stroke = new SolidColorBrush(Color.Parse("#ffcdd2")), StrokeThickness = 2,
        };
        _overlay.Children.Add(_laserDot);
        _stage = new Grid { Name = Names.Stage, Background = Brushes.Transparent, ClipToBounds = true, Cursor = new Cursor(StandardCursorType.Cross),
            FlowDirection = FlowDirection.LeftToRight };   // S6.58 (L4 A): the page and the pen are never mirrored
        _stage.Children.Add(_surface);
        _stage.Children.Add(_overlay);
        _stage.PointerPressed += OnStagePressed;
        _stage.PointerMoved += OnStageMoved;
        _stage.PointerReleased += OnStageReleased;
        _stage.PointerExited += (_, e) => Feed(e.Pointer.Type, ReportInput.Leave, e.GetPosition(_stage));
        _stage.PointerCaptureLost += (_, _) => { _pressed = false; _penDown = false; ViewModel.PointerUp(); };
        _stage.SizeChanged += (_, _) => { PlaceLaser(); _surface.InvalidateVisual(); ScheduleRender(); };

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        body.Children.Add(_strip);
        Place(body, _stage, 1);
        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(info, Dock.Bottom);
        root.Children.Add(toolbar);
        root.Children.Add(info);
        root.Children.Add(body);
        Content = root;

        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.InkChanged += OnInkChanged;
        Refresh();
        BuildThumbs();
        _ = TickEverySecond();
    }

    /// <summary>The timer line, once a second until the window closes (a delay loop on the UI thread rather than a
    /// DispatcherTimer, which the headless test platform does not run).</summary>
    private async Task TickEverySecond()
    {
        while (!_closed)
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            if (!_closed) ViewModel.Tick();
        }
    }

    public ReportViewModel ViewModel { get; }

    /// <summary>Where the page is drawn, in the coordinates of the control named <see cref="Names.Stage"/>.</summary>
    public Rect PageRect
    {
        get
        {
            var size = _stage.Bounds.Size;
            double margin = 10;
            double cw = size.Width - 2 * margin, ch = size.Height - 2 * margin;
            if (cw <= 1 || ch <= 1 || !ViewModel.Presenting) return default;
            double aspect = ViewModel.AspectOf(ViewModel.Index);
            double w = cw, h = cw / aspect;
            if (h > ch) { h = ch; w = ch * aspect; }
            return new Rect(margin + (cw - w) / 2, margin + (ch - h) / 2, w, h);
        }
    }

    public void Feed(PointerType type, ReportInput step, Point at, bool eraserTip = false)
    {
        if (type == PointerType.Touch && _penDown) return;          // the palm while the pen is down
        if (type == PointerType.Pen)
        {
            if (step == ReportInput.Down) _penDown = true;
            else if (step is ReportInput.Up or ReportInput.Leave) _penDown = false;
        }
        var rect = PageRect;
        var p = new Point(at.X - rect.X, at.Y - rect.Y);
        switch (step)
        {
            case ReportInput.Down:
                _pressed = true;
                ViewModel.PointerDown(p, rect.Size, eraserTip);
                break;
            case ReportInput.Move:
                ViewModel.PointerMove(p, rect.Size, _pressed, eraserTip);
                break;
            case ReportInput.Up:
                _pressed = false;
                ViewModel.PointerUp();
                break;
            case ReportInput.Leave:
                ViewModel.PointerLeave();
                break;
        }
    }

    // ---------------------------------------------------------------- pointer events
    private static bool EraserTip(PointerEventArgs e, Visual relative) =>
        e.Pointer.Type == PointerType.Pen && e.GetCurrentPoint(relative).Properties.IsEraser;

    private void OnStagePressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(_stage);
        if (e.Pointer.Type == PointerType.Mouse && !point.Properties.IsLeftButtonPressed) return;
        if (e.Pointer.Type == PointerType.Touch && _penDown) return;
        e.Pointer.Capture(_stage);
        Feed(e.Pointer.Type, ReportInput.Down, point.Position, EraserTip(e, _stage));
        e.Handled = true;
    }

    private void OnStageMoved(object? sender, PointerEventArgs e) =>
        Feed(e.Pointer.Type, ReportInput.Move, e.GetPosition(_stage), EraserTip(e, _stage));

    private void OnStageReleased(object? sender, PointerReleasedEventArgs e)
    {
        Feed(e.Pointer.Type, ReportInput.Up, e.GetPosition(_stage), EraserTip(e, _stage));
        if (ReferenceEquals(e.Pointer.Captured, _stage)) e.Pointer.Capture(null);
    }

    // ---------------------------------------------------------------- keys (modes_ui: win.bind)
    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
        var vm = ViewModel;
        switch (e.Key)
        {
            case Key.Left or Key.PageUp: vm.Go(-1); break;
            case Key.Right or Key.PageDown or Key.Space: vm.Go(1); break;
            case Key.Escape: Close(); break;
            case Key.R: vm.SetColour(TempInk.Red); break;
            case Key.B: vm.SetColour(TempInk.Blue); break;
            case Key.D1 or Key.NumPad1: vm.SetWidth(false); break;
            case Key.D2 or Key.NumPad2: vm.SetWidth(true); break;
            case Key.L: vm.ToggleTool(ReportViewModel.Laser); break;
            case Key.E: vm.ToggleTool(ReportViewModel.Eraser); break;
            case Key.Z: vm.Undo(); break;
            case Key.C: vm.ClearPage(); break;
            default: return;
        }
        e.Handled = true;
    }

    // ---------------------------------------------------------------- view model
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closed) return;
        string? name = e.PropertyName;
        if (string.IsNullOrEmpty(name) || name == nameof(ReportViewModel.Presenting))
        {
            if (!ViewModel.Presenting) { Close(); return; }
        }
        if (string.IsNullOrEmpty(name) || name == nameof(ReportViewModel.Slides)) BuildThumbs();
        if (name == nameof(ReportViewModel.LaserAt)) { PlaceLaser(); return; }
        if (name == nameof(ReportViewModel.TimerText)) { _timer.Text = ViewModel.TimerText; return; }
        Refresh();
    }

    private void OnInkChanged()
    {
        if (!_closed) _surface.InvalidateVisual();
    }

    private void Refresh()
    {
        var vm = ViewModel;
        _pageText.Text = vm.PageText;
        _toolText.Text = vm.ToolText;
        _timer.Text = vm.TimerText;
        bool pen = vm.Tool == ReportViewModel.Pen;
        _tools[Names.Red].Selected = pen && vm.Colour == TempInk.Red;
        _tools[Names.Blue].Selected = pen && vm.Colour == TempInk.Blue;
        _tools[Names.Thin].Selected = pen && vm.Width == TempInk.Thin;
        _tools[Names.Thick].Selected = pen && vm.Width == TempInk.Thick;
        _tools[Names.Laser].Selected = vm.Tool == ReportViewModel.Laser;
        _tools[Names.Eraser].Selected = vm.Tool == ReportViewModel.Eraser;
        _stage.Cursor = new Cursor(vm.Tool == ReportViewModel.Laser ? StandardCursorType.None : StandardCursorType.Cross);
        if (vm.Index != _pageIndex)
        {
            _pageIndex = vm.Index;
            _page?.Dispose();
            _page = null;
            _pageSide = 0;
            _renderToken++;
            MarkCurrentThumb();
            ScheduleRender();
        }
        PlaceLaser();
        _surface.InvalidateVisual();
    }

    private void PlaceLaser()
    {
        if (ViewModel.LaserAt is { } f && PageRect is { Width: > 0 } rect)
        {
            Canvas.SetLeft(_laserDot, rect.X + f.X * rect.Width - _laserDot.Width / 2);
            Canvas.SetTop(_laserDot, rect.Y + f.Y * rect.Height - _laserDot.Height / 2);
            _laserDot.IsVisible = true;
        }
        else _laserDot.IsVisible = false;
    }

    // ---------------------------------------------------------------- the page picture (background)
    /// <summary>Draws the page large <see cref="RenderDelay"/> after the last page change or resize (fast flipping
    /// and dragging the window edge start one drawing, not one per step).</summary>
    private async void ScheduleRender()
    {
        int request = ++_renderRequest;
        await Task.Delay(RenderDelay);
        if (request == _renderRequest && !_closed) await RenderCurrent();
    }

    private async Task RenderCurrent()
    {
        if (_closed || !ViewModel.Presenting) return;
        int index = ViewModel.Index;
        if (index < 0 || index >= ViewModel.Slides.Count || ViewModel.Slides[index].Page is not { } page) return;
        var rect = PageRect;
        double scaling = RenderScaling > 0 ? RenderScaling : 1;
        int side = (int)Math.Min(MaxRenderSide, Math.Ceiling(Math.Max(rect.Width, rect.Height) * scaling));
        if (side < 16 || (_page is not null && _pageSide >= side)) return;
        int token = ++_renderToken;
        var bitmap = await ViewModel.RenderAsync(page, side, () => token == _renderToken && !_closed);
        if (bitmap is null) { if (token == _renderToken && !_closed) _surface.RenderFailed = true; _surface.InvalidateVisual(); return; }
        if (token != _renderToken || _closed) { bitmap.Dispose(); return; }
        _page?.Dispose();
        _page = bitmap;
        _pageSide = side;
        _surface.RenderFailed = false;
        _surface.InvalidateVisual();
    }

    // ---------------------------------------------------------------- the strip
    private void ToggleStrip()
    {
        _strip.IsVisible = !_strip.IsVisible;
        _stripToggle.Selected = _strip.IsVisible;
    }

    /// <summary>The strip's slots: the first <see cref="ThumbBatch"/> at once, the rest a batch at a time. Each later
    /// batch waits on a short delay rather than a dispatcher post, so it is a UI slice of its own (posted work would
    /// all run before the next frame). A rebuild or closing the window stops the old one.</summary>
    private async void BuildThumbs()
    {
        _thumbs.Children.Clear();
        _thumbItems.Clear();
        int build = ++_thumbBuild;
        for (int from = 0; from < ViewModel.Slides.Count; from += ThumbBatch)
        {
            if (from > 0) await Task.Delay(BatchPause);
            if (build != _thumbBuild || _closed) return;
            AddThumbs(from);
        }
    }

    private void AddThumbs(int from)
    {
        var slides = ViewModel.Slides;
        int to = Math.Min(slides.Count, from + ThumbBatch);
        for (int i = from; i < to; i++)
        {
            int n = i;
            var frame = new Border { Width = ThumbW, Height = ThumbH, Background = Brushes.White, BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.Parse("#4b5563")) };
            if (slides[i].IsBlank)
                frame.Child = new TextBlock
                {
                    Text = T("report.blankpage"), Foreground = new SolidColorBrush(Color.Parse("#5f6368")),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
            var number = new TextBlock { Text = (i + 1).ToString(CultureInfo.InvariantCulture), [!TextBlock.FontSizeProperty] = LeafType.Of(11), HorizontalAlignment = HorizontalAlignment.Center };
            number[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
            var item = new Button
            {
                Name = Names.ThumbPrefix + i, Padding = new Thickness(0), Margin = new Thickness(0, Gap / 2, 0, Gap / 2), Height = ThumbH + 16,
                HorizontalAlignment = HorizontalAlignment.Center, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Content = new StackPanel { Spacing = 2, Children = { frame, number } },
            };
            string label = string.Format(CultureInfo.InvariantCulture, T("report.page"), i + 1, slides.Count);
            AutomationProperties.SetName(item, label);
            ToolTip.SetTip(item, label);
            item.Click += (_, _) => ViewModel.Jump(n);
            _thumbItems.Add(item);
            _thumbs.Children.Add(item);
        }
        // frame the current page; scroll to it only if it is in this batch (a later batch must not undo the
        // presenter's own scrolling)
        MarkCurrentThumb(scroll: ViewModel.Index >= from && ViewModel.Index < to);
        RequestVisibleThumbnails();
    }

    private void MarkCurrentThumb(bool scroll = true)
    {
        for (int i = 0; i < _thumbItems.Count; i++)
        {
            if (_thumbItems[i].Content is not StackPanel { Children: [Border frame, ..] }) continue;
            bool current = i == ViewModel.Index;
            frame.BorderThickness = new Thickness(current ? 3 : 1);
            frame.BorderBrush = new SolidColorBrush(Color.Parse(current ? "#ffcc80" : "#4b5563"));
        }
        if (scroll && ViewModel.Index >= 0 && ViewModel.Index < _thumbItems.Count && _strip.IsVisible)
        {
            double top = ViewModel.Index * ItemHeight, viewport = _stripScroll.Viewport.Height, offset = _stripScroll.Offset.Y;
            if (viewport > 0 && (top < offset || top + ItemHeight > offset + viewport))
                _stripScroll.Offset = new Vector(0, Math.Max(0, top - 40));
        }
    }

    /// <summary>Thumbnails for the items in view (and a few around them), made in the background.</summary>
    private void RequestVisibleThumbnails()
    {
        if (_closed) return;
        var slides = ViewModel.Slides;
        double viewport = _stripScroll.Viewport.Height > 0 ? _stripScroll.Viewport.Height : Bounds.Height;
        int first = Math.Max(0, (int)(_stripScroll.Offset.Y / ItemHeight) - 3);
        int last = Math.Min(slides.Count - 1, (int)((_stripScroll.Offset.Y + viewport) / ItemHeight) + 3);
        for (int i = first; i <= last && i < _thumbItems.Count; i++)
        {
            if (slides[i].Page is not { } page) continue;
            if (_thumbItems[i].Content is not StackPanel { Children: [Border frame, ..] } || frame.Child is Image) continue;
            if (ViewModel.Thumbnails.TryGet(page) is { } ready) { frame.Child = Picture(ready); continue; }
            var item = _thumbItems[i];
            _ = ViewModel.Thumbnails.Get(page).ContinueWith(t =>
            {
                if (_closed || t.Result is not { } bmp || item.Content is not StackPanel { Children: [Border f, ..] } || f.Child is Image) return;
                f.Child = Picture(bmp);
                if (ReferenceEquals(ViewModel.Slides.ElementAtOrDefault(ViewModel.Index)?.Page, page) && _page is null) _surface.InvalidateVisual();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    private static Image Picture(Bitmap bmp) => new() { Source = bmp, Stretch = Stretch.Uniform };

    // ---------------------------------------------------------------- closing
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.InkChanged -= OnInkChanged;
        _page?.Dispose();
        _page = null;
        base.OnClosed(e);
        ViewModel.Close();
    }

    // ---------------------------------------------------------------- building blocks
    private void AddTool(string name, string glyph, string key, string? swatch, Action action)
    {
        var button = new ToolButton(name, glyph, T("report." + key), T("report." + key + ".tip"), swatch, _prefs, _english);
        button.Click += (_, _) => action();
        _tools[name] = button;
    }

    private static Control Separator()
    {
        var line = new Border { Width = 1, Height = 24, Margin = new Thickness(6, 8) };
        line[!Border.BackgroundProperty] = Leaf.Res("Border");
        return line;
    }

    private static TextBlock Label(string name, string token)
    {
        var label = new TextBlock { Name = name, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body), VerticalAlignment = VerticalAlignment.Center };
        label[!TextBlock.ForegroundProperty] = Leaf.Res(token);
        return label;
    }

    private static void Place(Grid grid, Control control, int column)
    {
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    private string T(string key) => _text(key);

    /// <summary>The page (picture, white sheet, or the thumbnail while the large picture is made) and its ink.</summary>
    private sealed class StageSurface(ReportWindow owner) : Control
    {
        private static readonly IBrush Paper = Brushes.White;
        private static readonly IBrush Waiting = new SolidColorBrush(Color.Parse("#e8eaed"));

        public bool RenderFailed { get; set; }

        public override void Render(DrawingContext context)
        {
            var vm = owner.ViewModel;
            var rect = owner.PageRect;
            if (!vm.Presenting || rect.Width <= 0) return;
            int index = vm.Index;
            var slide = vm.Slides.ElementAtOrDefault(index);
            if (slide is null) return;
            if (slide.IsBlank) context.FillRectangle(Paper, rect);
            else if (owner._page is { } bmp) context.DrawImage(bmp, new Rect(bmp.Size), rect);
            else if (vm.Thumbnails.TryGet(slide.Page!) is { } thumb) context.DrawImage(thumb, new Rect(thumb.Size), rect);
            else context.FillRectangle(Waiting, rect);
            if (RenderFailed && !slide.IsBlank && owner._page is null)
            {
                var text = new FormattedText(string.Format(CultureInfo.InvariantCulture, owner.T("report.render.fail"), Path.GetFileName(slide.Page!.Path)),
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, 16, Brushes.Black);
                context.DrawText(text, new Point(rect.X + 16, rect.Y + 16));
            }
            using (context.PushClip(rect))
            {
                foreach (var stroke in vm.Ink.Strokes(index))
                {
                    if (stroke.Points.Count < 2) continue;                 // Tk draws a line from two points on
                    var geometry = new StreamGeometry();
                    using (var g = geometry.Open())
                    {
                        g.BeginFigure(At(stroke.Points[0], rect), false);
                        for (int k = 1; k < stroke.Points.Count; k++) g.LineTo(At(stroke.Points[k], rect));
                        g.EndFigure(false);
                    }
                    var pen = new Pen(new SolidColorBrush(Color.Parse(stroke.Colour)), stroke.Width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                    context.DrawGeometry(null, pen, geometry);
                }
            }
        }

        private static Point At((double X, double Y) f, Rect rect) => new(rect.X + f.X * rect.Width, rect.Y + f.Y * rect.Height);
    }

    /// <summary>A toolbar button: a Leaf glyph (and, for the pens, a colour dot), its name and tooltip, at least 40 px;
    /// the text shown next to the glyph when "show text labels" is on; tinted while its tool, colour or width is in use.</summary>
    private sealed class ToolButton : Button
    {
        private readonly Border _frame = new() { CornerRadius = new CornerRadius(LeafMetrics.ButtonRadius), Padding = new Thickness(8), Background = Brushes.Transparent };
        private readonly TextBlock _label;
        private readonly UiPrefs? _prefs;
        private readonly IconPress? _press;
        private bool _selected;

        public ToolButton(string name, string glyph, string text, string tip, string? swatch, UiPrefs? prefs, bool english)
        {
            Name = name;
            _prefs = prefs;
            var icon = new LeafIcon { Glyph = glyph, English = english, Width = 22, Height = 22, IsHitTestVisible = false };
            AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
            _press = new IconPress(icon, prefs);
            Click += (_, _) => _press.Pulse();
            var glyphBox = new Panel { Width = 24, Height = 24, Children = { icon } };
            if (swatch is not null)
                glyphBox.Children.Add(new Ellipse
                {
                    Width = 10, Height = 10, Fill = new SolidColorBrush(Color.Parse(swatch)), HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false,
                });
            _label = new TextBlock { Text = text, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body), VerticalAlignment = VerticalAlignment.Center };
            _label[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
            _frame.Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { glyphBox, _label } };
            Template = new FuncControlTemplate<ToolButton>((b, _) => b._frame);
            MinWidth = MinHeight = LeafMetrics.MinTarget;
            Height = LeafMetrics.MinTarget;
            Margin = new Thickness(1, 0);
            Cursor = new Cursor(StandardCursorType.Hand);
            Background = Brushes.Transparent;
            AutomationProperties.SetName(this, text);
            ToolTip.SetTip(this, tip);
            UpdateLabel();
            DetachedFromVisualTree += (_, _) => { if (_prefs is not null) _prefs.Changed -= UpdateLabel; };
            AttachedToVisualTree += (_, _) => { if (_prefs is not null) { _prefs.Changed -= UpdateLabel; _prefs.Changed += UpdateLabel; UpdateLabel(); } };
        }

        public bool Selected
        {
            get => _selected;
            set { _selected = value; UpdateLook(); }
        }

        private void UpdateLabel() => _label.IsVisible = _prefs?.ShowLabels == true;

        private void UpdateLook()
        {
            string token = _selected ? "AccentSoft" : IsPointerOver || IsPressed ? "CardHover" : "";
            if (token.Length == 0) { _frame.ClearValue(Border.BackgroundProperty); _frame.Background = Brushes.Transparent; }
            else _frame[!Border.BackgroundProperty] = Leaf.Res(token);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsPointerOverProperty || change.Property == IsPressedProperty) UpdateLook();
            if (change.Property == IsPressedProperty) _press?.Set(IsPressed);
        }
    }
}
