using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>S6.83g (G2 A): a box drawn with the mouse on the empty part of the list selects what it touches (Ctrl or Shift: added to what
/// was selected); near an edge the list scrolls. In all four views. A press on an item still drags it. G7 A: the line that fades away.</summary>
public sealed partial class ExplorerPage
{
    public const double BoxStart = 4;

    private Canvas _overlay = null!;
    private Border _marquee = null!;
    private FadeToast _toast = null!;
    private BoxState? _box;
    private readonly HashSet<ExplorerItem> _boxed = [];
    private DispatcherTimer? _boxScroll;
    private Point _boxNow;

    private sealed class BoxState(ListBox list, Point start, Vector offset, IReadOnlyList<ExplorerItem> before, ExplorerItem? row, KeyModifiers mods)
    {
        public ExplorerItem? Row { get; } = row;          // pressed on a row of 詳細資料 (not on its words): without a box it is a click on it
        public KeyModifiers Mods { get; } = mods;
        public ListBox List { get; } = list;
        public Point Start { get; } = start;          // where it began, in the list, at Offset
        public Vector Offset { get; } = offset;
        public IReadOnlyList<ExplorerItem> Before { get; } = before;
        public bool Moved { get; set; }
    }

    /// <summary>The line that fades away (tests).</summary>
    internal FadeToast Toast => _toast;

    /// <summary>The box while it is drawn (tests).</summary>
    internal Border Marquee => _marquee;

    /// <summary>Says <paramref name="text"/> in the line that fades away.</summary>
    internal void ShowToast(string text, bool error = false) => _toast.Show(text, error);

    private Panel Overlay(Control body)
    {
        _marquee = new Border { Name = Names.Marquee, IsVisible = false, BorderThickness = new Thickness(1), Opacity = 0.9 };
        _marquee[!Border.BorderBrushProperty] = Leaf.Res("Accent");
        _marquee[!Border.BackgroundProperty] = Leaf.Res("AccentSoft");
        _overlay = new Canvas { IsHitTestVisible = false, Children = { _marquee, _dragLabel } };
        _toast = new FadeToast(Names.Toast, _prefs) { Margin = new Thickness(16, 0, 16, 44) };
        return new Panel { Children = { body, _overlay, _toast } };
    }

    private void OnToasted(string text, bool error) => _toast.Show(text, error);

    /// <summary>VW0a (W2 A): a file found again; with 不是這個 when it was one.</summary>
    private void OnFoundToast(string text, string? button)
    {
        if (button is null) _toast.Show(text);
        else _toast.Show(text, button, () => _ = _vm.NotThis());
    }

    /// <summary>A press on the empty part of <paramref name="list"/>, or (詳細資料, as Windows) on a row but not on its words: a box may begin.
    /// False: it is not for a box (a press on an item drags it).</summary>
    private bool PressForBox(ListBox list, PointerPressedEventArgs e)
    {
        if (_vm.IsHome || !e.GetCurrentPoint(list).Properties.IsLeftButtonPressed || e.ClickCount > 1) return false;
        if (e.Source is Visual v && (v.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null || v.FindAncestorOfType<TextBox>(includeSelf: true) is not null
                                     || v.FindAncestorOfType<CheckBox>(includeSelf: true) is not null)) return false;          // S6.83h: an item's box
        var row = ItemFrom(e.Source);
        if (row is not null && (list.Name != Names.List || OnWords(e.Source))) return false;
        StartBox(list, e.GetPosition(list), e.KeyModifiers, row);
        e.Pointer.Capture(list);
        if (row is not null) e.Handled = true;          // the row is chosen when the button comes up (a click) or by the box
        // S6.83h check (the user saw 「這一頁不能用 F2」): the keys go to the list, so its row's container takes the focus
        if (!(row is not null && list.ContainerFromItem(row) is { } container && container.Focus())) list.Focus();
        return true;
    }

    /// <summary>On the words or the picture of a row (there a press drags it).</summary>
    private static bool OnWords(object? source)
    {
        for (var v = source as Visual; v is not null and not ListBoxItem; v = v.GetVisualParent())
            if (v is TextBlock or Image or Avalonia.Controls.Shapes.Shape or Viewbox) return true;
        return false;
    }

    private void StartBox(ListBox list, Point at, KeyModifiers mods, ExplorerItem? row = null)
    {
        bool add = (mods & (KeyModifiers.Control | KeyModifiers.Shift)) != 0;
        _box = new BoxState(list, at, ScrollOf(list)?.Offset ?? default, add ? _vm.Selected.ToList() : [], row, mods);
        _boxed.Clear();
        _boxNow = at;
    }

    private void MoveBox(Point at)
    {
        if (_box is not { } b) return;
        _boxNow = at;
        if (!b.Moved && Math.Abs(at.X - b.Start.X) + Math.Abs(at.Y - b.Start.Y) < BoxStart) return;
        b.Moved = true;
        var start = b.Start + (b.Offset - (ScrollOf(b.List)?.Offset ?? default));
        var rect = new Rect(Math.Min(start.X, at.X), Math.Min(start.Y, at.Y), Math.Abs(at.X - start.X), Math.Abs(at.Y - start.Y));
        // the box as seen: inside the list
        var seen = rect.Intersect(new Rect(b.List.Bounds.Size));
        if (b.List.TranslatePoint(seen.TopLeft, _overlay) is { } corner && seen.Width >= 0 && seen.Height >= 0)
        {
            Canvas.SetLeft(_marquee, corner.X);
            Canvas.SetTop(_marquee, corner.Y);
            _marquee.Width = seen.Width;
            _marquee.Height = seen.Height;
            _marquee.IsVisible = true;
        }
        foreach (var (item, bounds) in Shown(b.List))
        {
            if (rect.Intersects(bounds)) _boxed.Add(item);
            else _boxed.Remove(item);          // an item scrolled out of sight keeps what it was
        }
        var chosen = new HashSet<ExplorerItem>(b.Before);
        chosen.UnionWith(_boxed);
        var now = _vm.Items.Where(chosen.Contains).ToList();
        if (!now.SequenceEqual(_vm.Selected)) _vm.Select(now);
        // near an edge: the list scrolls while the mouse is beyond it
        bool beyond = at.Y < 0 || at.Y > b.List.Bounds.Height;
        if (beyond && _boxScroll is null)
        {
            _boxScroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            _boxScroll.Tick += (_, _) => ScrollBox();
            _boxScroll.Start();
        }
        else if (!beyond) StopBoxScroll();
    }

    private void ScrollBox()
    {
        if (_box is not { } b || ScrollOf(b.List) is not { } sv) { StopBoxScroll(); return; }
        double over = _boxNow.Y < 0 ? _boxNow.Y : _boxNow.Y - b.List.Bounds.Height;
        double step = Math.Clamp(over, -60, 60);
        if (Math.Abs(step) < 1) return;
        double y = Math.Clamp(sv.Offset.Y + step, 0, Math.Max(0, sv.Extent.Height - sv.Viewport.Height));
        if (y == sv.Offset.Y) return;
        sv.Offset = new Vector(sv.Offset.X, y);
        b.List.UpdateLayout();
        MoveBox(_boxNow);
    }

    private void StopBoxScroll()
    {
        _boxScroll?.Stop();
        _boxScroll = null;
    }

    /// <summary>The box ends; a click without a box on the empty part selects nothing (as Windows), unless Ctrl or Shift was held.</summary>
    private void EndBox(IPointer? pointer)
    {
        if (_box is not { } b) return;
        _box = null;
        StopBoxScroll();
        _marquee.IsVisible = false;
        if (pointer?.Captured == b.List) pointer.Capture(null);
        if (!b.Moved && b.Row is { } row) ClickCard(row, b.Mods);          // a click on the row
        else if (!b.Moved && b.Before.Count == 0 && _vm.Selected.Count > 0) _vm.Select([]);
        _boxed.Clear();
    }

    /// <summary>The items in sight and where they are in <paramref name="list"/>: the rows of 詳細資料, the cards of the other views.</summary>
    private static IEnumerable<(ExplorerItem Item, Rect Bounds)> Shown(ListBox list)
    {
        IEnumerable<Control> controls = list.Name == Names.List
            ? list.GetRealizedContainers().Where(c => c.DataContext is ExplorerItem)
            : list.GetVisualDescendants().OfType<Border>().Where(c => c.Tag is ExplorerItem);
        foreach (var c in controls)
        {
            if (!c.IsEffectivelyVisible || c.TranslatePoint(default, list) is not { } at) continue;
            var item = c.DataContext as ExplorerItem ?? (ExplorerItem)c.Tag!;
            yield return (item, new Rect(at, c.Bounds.Size));
        }
    }

    private static ScrollViewer? ScrollOf(ListBox list) => list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    /// <summary>The list shown now (details or one of the icon views).</summary>
    internal ListBox ShownList => _list.IsEffectivelyVisible ? _list : _icons;

    /// <summary>Draws a box from <paramref name="from"/> to <paramref name="to"/> (points in the list shown) as the mouse would (tests).</summary>
    internal void BoxForTest(Point from, Point to, KeyModifiers mods = KeyModifiers.None, bool end = true)
    {
        StartBox(ShownList, from, mods, ShownList.InputHitTest(from) is { } hit && !OnWords(hit) ? ItemFrom(hit) : null);
        MoveBox(new Point((from.X + to.X) / 2, (from.Y + to.Y) / 2));
        MoveBox(to);
        if (end) EndBox(null);
    }

    /// <summary>Ends a box left open by <see cref="BoxForTest"/> (tests).</summary>
    internal void EndBoxForTest() => EndBox(null);

    /// <summary>One step of the scrolling a box does near an edge, as the timer does it (tests: not hung on the timer).</summary>
    internal void ScrollBoxForTest() => ScrollBox();

    /// <summary>Whether the list scrolls on its own now (tests).</summary>
    internal bool BoxScrolling => _boxScroll is not null;
}
