using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Components;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Workspace;

/// <summary>The pages of a document as a grid of thumbnails (a ListBox whose items wrap): number and label under
/// each thumbnail, single / Ctrl / Shift selection, and reordering by dragging the selection to a gap between
/// pages. Thumbnails are asked for only for the rows on screen (and a little beyond) and appear when ready.
/// The grid never changes the document itself: it raises <see cref="MoveRequested"/> and
/// <see cref="DropFromOutside"/>; the page's view model does the change (so it is an undo step).</summary>
public class PageGrid : ListBox
{
    private readonly ThumbnailCache? _thumbnails;
    private IReadOnlyList<PageItem> _pages = [];
    private List<PageCard> _cards = [];
    /// <summary>What the ListBox shows; changed by moves, inserts and removals only, so moving one page of 200 does
    /// not rebuild every item (spec 6.3: the list updates within 0.2 s).</summary>
    private readonly System.Collections.ObjectModel.ObservableCollection<PageCard> _items = [];

    private bool _hasPointerPress;
    private Point? _pressedPoint;
    private int _pressedIndex = -1;
    private int _anchorIndex = -1;
    private bool _isDragging;
    private int _targetSlot = -1;
    private ScrollViewer? _scrollViewer;
    private DocInfoCache? _documentInfo;
    private int _markGeneration;

    internal void UseDocumentInfo(DocInfoCache cache)
    {
        _documentInfo = cache;
        if (_cards.Count > 0) _ = LoadMarks();
    }

    private async Task LoadMarks()
    {
        if (_documentInfo is not { } cache) return;
        int generation = ++_markGeneration;
        var groups = _cards.Where(c => c.Page.Kind == "pdf" && !c.MarksLoaded)
            .GroupBy(c => c.Page.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var source in groups)
        {
            // Give layout and input a turn between groups and between batches of marks from one multi-page PDF.
            await Task.Delay(12);
            if (generation != _markGeneration) return;
            IReadOnlyList<string> marks;
            try { marks = await Task.Run(() => DocInfoText.Marks(cache.Summary(source.Key))); }
            catch (DocInfoException) { marks = []; }
            foreach (var batch in source.Chunk(8))
            {
                if (generation != _markGeneration) return;
                foreach (var card in batch) card.SetMarks(marks);
                if (marks.Count > 0) await Task.Delay(12);
            }
        }
    }

    /// <summary>The interface texts (ShellText) for the page labels; without it a label is shown as the document has it.</summary>
    public Func<string, string>? Text { get; init; }

    /// <summary>A page's label in the interface language: a PDF page is "name - page n" in English (the document
    /// keeps the Tk label, which the reference comparison checks).</summary>
    internal string LabelOf(PageItem page) => LabelFor(page, Text);

    internal static string LabelFor(PageItem page, Func<string, string>? text) =>
        text is not null && page.Kind == "pdf"
            ? string.Format(System.Globalization.CultureInfo.InvariantCulture, text("page.pdf_label"), System.IO.Path.GetFileName(page.Path), page.PdfPage + 1)
            : page.Label;

    public PageGrid(ThumbnailCache? thumbnails)
    {
        _thumbnails = thumbnails;
        FlowDirection = Avalonia.Media.FlowDirection.LeftToRight;   // S6.58 (L4 A): pages keep the file's order, also in a right-to-left window
        SelectionMode = SelectionMode.Multiple;
        ItemsSource = _items;
        ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal });
        ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(this, ScrollBarVisibility.Auto);
        // the theme's item padding would leave room for one column only
        Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(ListBoxItem.PaddingProperty, new Thickness(2)) },
        });

        AddHandler(PointerPressedEvent, OnGridPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnGridPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnGridPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnGridKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);

        LayoutUpdated += (_, _) => CheckVisibleThumbnails();
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _scrollViewer = this.FindDescendantOfType<ScrollViewer>();
        if (_scrollViewer is not null)
        {
            _scrollViewer.ScrollChanged += (_, _) => CheckVisibleThumbnails();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Dispatcher.UIThread.Post(CheckVisibleThumbnails, DispatcherPriority.Loaded);
        if (_documentInfo is not null) _ = LoadMarks();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _markGeneration++;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Shows these pages (in this order). Keeps the selection of pages that are still there.</summary>
    public void SetPages(IReadOnlyList<PageItem> pages)
    {
        // the same items in the same order (e.g. only the current page changed): nothing to do
        if (pages.Count == _pages.Count && pages.Select((p, i) => ReferenceEquals(p, _pages[i])).All(x => x)) return;

        var prevSelected = SelectedUids;
        _pages = [.. pages];
        // keep the card (and its thumbnail) of a page that is still there and unchanged
        var old = _cards.ToDictionary(c => c.Page.Uid, StringComparer.Ordinal);
        var target = new List<PageCard>(_pages.Count);
        for (int i = 0; i < _pages.Count; i++)
        {
            var page = _pages[i];
            var card = old.TryGetValue(page.Uid, out var c) && ReferenceEquals(c.Page, page) ? c : new PageCard(this, page, i);
            card.SetIndex(i);
            target.Add(card);
        }
        // the items already in the right relative order (longest increasing run of their new places) stay; the others
        // are taken out and put back at their place: moving one page of 200 is one remove and one insert
        var place = new Dictionary<PageCard, int>();
        for (int i = 0; i < target.Count; i++) place[target[i]] = i;
        var stay = StayingItems(_items.Select(c => place.TryGetValue(c, out int at) ? at : -1).ToList());
        for (int i = _items.Count - 1; i >= 0; i--)
            if (!stay.Contains(i)) _items.RemoveAt(i);
        for (int i = 0; i < target.Count; i++)
            if (i >= _items.Count || !ReferenceEquals(_items[i], target[i])) _items.Insert(i, target[i]);
        _cards = target;
        if (_documentInfo is not null) _ = LoadMarks();

        var wanted = prevSelected.Where(u => _pages.Any(p => p.Uid == u)).ToList();
        if (!SelectedUids.SequenceEqual(wanted)) SelectUids(wanted);

        CheckVisibleThumbnails();
    }

    /// <summary>Indexes of a longest strictly increasing subsequence of <paramref name="places"/> (-1 = gone).</summary>
    private static HashSet<int> StayingItems(List<int> places)
    {
        var tails = new List<int>();          // index into places of the smallest tail of each length
        var previous = new int[places.Count];
        for (int i = 0; i < places.Count; i++)
        {
            previous[i] = -1;
            if (places[i] < 0) continue;
            int lo = 0, hi = tails.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (places[tails[mid]] < places[i]) lo = mid + 1; else hi = mid;
            }
            if (lo > 0) previous[i] = tails[lo - 1];
            if (lo == tails.Count) tails.Add(i); else tails[lo] = i;
        }
        var stay = new HashSet<int>();
        for (int i = tails.Count > 0 ? tails[^1] : -1; i >= 0; i = previous[i]) stay.Add(i);
        return stay;
    }

    /// <summary>A subclass gets no control theme of its own: without this the ListBox template is never applied and
    /// nothing is shown.</summary>
    protected override Type StyleKeyOverride => typeof(ListBox);

    public IReadOnlyList<PageItem> Pages => _pages;

    /// <summary>Uids of the selected pages, in document order.</summary>
    public IReadOnlyList<string> SelectedUids
    {
        get
        {
            var selCards = SelectedItems!.OfType<PageCard>().Select(c => c.Page.Uid).ToHashSet();
            return _pages.Where(p => selCards.Contains(p.Uid)).Select(p => p.Uid).ToList();
        }
    }

    public void SelectUids(IReadOnlyList<string> uids)
    {
        var uidSet = new HashSet<string>(uids, StringComparer.Ordinal);
        SelectedItems!.Clear();
        PageCard? first = null;
        foreach (var c in _cards)
        {
            if (uidSet.Contains(c.Page.Uid))
            {
                SelectedItems!.Add(c);
                first ??= c;
            }
        }
        if (first is not null) ScrollIntoView(first);     // not SelectedItem = first: that drops the other pages
    }

    /// <summary>The user dropped the dragged pages at a gap: (uids in document order, slot 0..Pages.Count counted
    /// before the move, as DocumentModel.Move takes it).</summary>
    public event Action<IReadOnlyList<string>, int>? MoveRequested;

#pragma warning disable CS0067
    /// <summary>Something dragged from another control (supplement pages) was dropped at a gap: (slot).</summary>
    public event Action<int>? DropFromOutside;
#pragma warning restore CS0067

    /// <summary>True while a drag started in this grid is going on (Esc cancels it).</summary>
    public bool IsDragging => _isDragging;

    /// <summary>Centre of the item of page <paramref name="index"/>, in this control's coordinates (the item must be
    /// on screen; tests drag from here).</summary>
    public Point ItemCentre(int index)
    {
        if (index < 0 || index >= _cards.Count) return default;
        EnsureLayout(index);
        var card = _cards[index];
        var container = ContainerFromIndex(index) as Control ?? card;
        double w = container.Bounds.Width > 0 ? container.Bounds.Width : 124;
        double h = container.Bounds.Height > 0 ? container.Bounds.Height : 190;
        var localCentre = new Point(w / 2.0, h / 2.0);
        var pt = container.TranslatePoint(localCentre, this);
        return pt ?? localCentre;
    }

    /// <summary>A point that means "drop at this slot" (0..Pages.Count), in this control's coordinates: the left
    /// half of the item at that index, or the right half of the last item for the last slot.</summary>
    public Point SlotPoint(int slot)
    {
        if (_cards.Count == 0) return default;
        EnsureLayout(Math.Min(slot, _cards.Count - 1));
        if (slot < _cards.Count)
        {
            var container = ContainerFromIndex(slot) as Control ?? _cards[slot];
            double w = container.Bounds.Width > 0 ? container.Bounds.Width : 124;
            double h = container.Bounds.Height > 0 ? container.Bounds.Height : 190;
            var local = new Point(w * 0.25, h * 0.5);
            var pt = container.TranslatePoint(local, this);
            return pt ?? local;
        }
        else
        {
            int lastIndex = _cards.Count - 1;
            var container = ContainerFromIndex(lastIndex) as Control ?? _cards[lastIndex];
            double w = container.Bounds.Width > 0 ? container.Bounds.Width : 124;
            double h = container.Bounds.Height > 0 ? container.Bounds.Height : 190;
            var local = new Point(w * 0.75, h * 0.5);
            var pt = container.TranslatePoint(local, this);
            return pt ?? local;
        }
    }

    /// <summary>Right after <see cref="SetPages"/> the new items have no container until the next layout pass;
    /// asking where an item is runs that pass first, and scrolls the item into view.</summary>
    private void EnsureLayout(int index)
    {
        if (ContainerFromIndex(index) is not Control { Bounds.Width: > 0 }) UpdateLayout();
        ScrollIntoView(index);
        UpdateLayout();
    }

    /// <summary>How many items show a thumbnail picture now (the others still show the empty frame).</summary>
    public int ThumbnailsShown => _cards.Count(c => c.ImageControl.Source is not null);

    private int HitTestCardIndex(Point pt)
    {
        for (int i = 0; i < _cards.Count; i++)
        {
            var container = ContainerFromIndex(i) as Control ?? _cards[i];
            var local = this.TranslatePoint(pt, container);
            if (local is { } lp && lp.X >= 0 && lp.X <= container.Bounds.Width && lp.Y >= 0 && lp.Y <= container.Bounds.Height)
            {
                return i;
            }
        }
        return -1;
    }

    private int CalculateSlot(Point pt)
    {
        if (_cards.Count == 0) return 0;
        for (int i = 0; i < _cards.Count; i++)
        {
            var container = ContainerFromIndex(i) as Control ?? _cards[i];
            var local = this.TranslatePoint(pt, container);
            if (local is { } lp && lp.X >= 0 && lp.X <= container.Bounds.Width && lp.Y >= 0 && lp.Y <= container.Bounds.Height)
            {
                return lp.X < container.Bounds.Width * 0.5 ? i : i + 1;
            }
        }

        var last = ContainerFromIndex(_cards.Count - 1) as Control ?? _cards[^1];
        var lastPt = last.TranslatePoint(new Point(last.Bounds.Width, last.Bounds.Height), this);
        if (lastPt is { } lp2 && (pt.Y > lp2.Y || (Math.Abs(pt.Y - lp2.Y) < last.Bounds.Height && pt.X > lp2.X)))
        {
            return _cards.Count;
        }

        double bestDist = double.MaxValue;
        int bestSlot = 0;
        for (int i = 0; i < _cards.Count; i++)
        {
            var c = ItemCentre(i);
            double d = (c.X - pt.X) * (c.X - pt.X) + (c.Y - pt.Y) * (c.Y - pt.Y);
            if (d < bestDist)
            {
                bestDist = d;
                bestSlot = pt.X < c.X ? i : i + 1;
            }
        }
        return Math.Clamp(bestSlot, 0, _cards.Count);
    }

    private void OnGridPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _pressedPoint = e.GetPosition(this);
            _hasPointerPress = true;
            _pressedIndex = HitTestCardIndex(_pressedPoint.Value);
            // The grid does the mouse selection itself, on release (the ListBox's own selection on press would drop
            // a multi-page selection before it can be dragged): a click selects one page, Ctrl adds or removes a
            // page, Shift selects the range from the last clicked page. The keyboard stays the ListBox's.
            if (_pressedIndex >= 0)
            {
                e.Handled = true;
                Focus();
                e.Pointer.Capture(this);
            }
        }
    }

    private void OnGridPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_hasPointerPress && _pressedPoint.HasValue)
        {
            var pos = e.GetPosition(this);
            var delta = pos - _pressedPoint.Value;
            if (!_isDragging && _pressedIndex >= 0 && (delta.X * delta.X + delta.Y * delta.Y > 36))
            {
                _isDragging = true;
                if (_pressedIndex >= 0 && _pressedIndex < _cards.Count)
                {
                    var card = _cards[_pressedIndex];
                    if (!SelectedItems!.Contains(card))
                    {
                        SelectedItems!.Clear();
                        SelectedItems!.Add(card);
                    }
                }
            }

            if (_isDragging)
            {
                int slot = CalculateSlot(pos);
                if (slot != _targetSlot)
                {
                    _targetSlot = slot;
                    InvalidateVisual();
                }
                e.Handled = true;
            }
        }
    }

    private void OnGridPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_hasPointerPress)
        {
            e.Pointer.Capture(null);
            if (_isDragging)
            {
                var uids = SelectedUids;
                int slot = _targetSlot;
                _isDragging = false;
                _targetSlot = -1;
                _hasPointerPress = false;
                _pressedPoint = null;
                InvalidateVisual();
                MoveRequested?.Invoke(uids, slot);
                e.Handled = true;
            }
            else
            {
                _hasPointerPress = false;
                _pressedPoint = null;
                if (_pressedIndex >= 0 && _pressedIndex < _cards.Count)
                {
                    ClickSelect(_pressedIndex, e.KeyModifiers);
                    e.Handled = true;
                }
            }
        }
    }

    private void ClickSelect(int index, KeyModifiers modifiers)
    {
        var card = _cards[index];
        var selected = SelectedItems!;
        if ((modifiers & KeyModifiers.Shift) != 0 && _anchorIndex >= 0 && _anchorIndex < _cards.Count)
        {
            int a = Math.Min(_anchorIndex, index), b = Math.Max(_anchorIndex, index);
            if ((modifiers & KeyModifiers.Control) == 0) selected.Clear();
            for (int i = a; i <= b; i++)
                if (!selected.Contains(_cards[i])) selected.Add(_cards[i]);
            return;
        }
        if ((modifiers & KeyModifiers.Control) != 0)
        {
            if (selected.Contains(card)) selected.Remove(card);
            else selected.Add(card);
        }
        else
        {
            selected.Clear();
            selected.Add(card);
        }
        _anchorIndex = index;
    }

    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _isDragging)
        {
            _isDragging = false;
            _targetSlot = -1;
            _hasPointerPress = false;
            _pressedPoint = null;
            InvalidateVisual();
            e.Handled = true;
        }
    }

    public override void Render(DrawingContext dc)
    {
        base.Render(dc);
        if (_isDragging && _targetSlot >= 0 && _cards.Count > 0)
        {
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(0x19, 0x76, 0xD2)), 3);
            if (_targetSlot < _cards.Count)
            {
                var container = ContainerFromIndex(_targetSlot) as Control ?? _cards[_targetSlot];
                var pt = container.TranslatePoint(new Point(0, 0), this);
                if (pt is { } p)
                {
                    dc.DrawLine(pen, new Point(p.X - 2, p.Y), new Point(p.X - 2, p.Y + container.Bounds.Height));
                }
            }
            else
            {
                var container = ContainerFromIndex(_cards.Count - 1) as Control ?? _cards[^1];
                var pt = container.TranslatePoint(new Point(container.Bounds.Width, 0), this);
                if (pt is { } p)
                {
                    dc.DrawLine(pen, new Point(p.X + 2, p.Y), new Point(p.X + 2, p.Y + container.Bounds.Height));
                }
            }
        }
    }

    private void CheckVisibleThumbnails()
    {
        if (_thumbnails is null || _cards.Count == 0) return;
        var sv = _scrollViewer ?? this.FindDescendantOfType<ScrollViewer>();
        Rect visible;
        if (sv is not null && sv.Viewport.Width > 0 && sv.Viewport.Height > 0)
        {
            visible = new Rect(0, 0, sv.Viewport.Width, sv.Viewport.Height);
        }
        else
        {
            visible = new Rect(0, 0, Math.Max(Bounds.Width, 800), Math.Max(Bounds.Height, 600));
        }

        var target = (Visual?)sv ?? this;
        for (int i = 0; i < _cards.Count; i++)
        {
            var card = _cards[i];
            if (card.HasThumbnailRequested) continue;

            var ready = _thumbnails.TryGet(card.Page);
            if (ready is not null)
            {
                card.HasThumbnailRequested = true;
                card.SetBitmap(ready);
                continue;
            }

            // a container that is not arranged yet has no place: the next layout pass asks again
            if (ContainerFromIndex(i) is not Control { Bounds.Width: > 0 } container) continue;
            var pt = container.TranslatePoint(new Point(0, 0), target);
            if (pt is null) continue;

            var cardRect = new Rect(pt.Value.X, pt.Value.Y, container.Bounds.Width > 0 ? container.Bounds.Width : 124, container.Bounds.Height > 0 ? container.Bounds.Height : 190);
            var expanded = visible.Inflate(new Thickness(0, Math.Max(100, visible.Height / 2)));
            if (expanded.Intersects(cardRect))
            {
                RequestCardThumbnail(card);
            }
        }
    }

    private void RequestCardThumbnail(PageCard card)
    {
        if (_thumbnails is null) return;
        card.HasThumbnailRequested = true;
        var page = card.Page;
        _thumbnails.Get(page).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (t.Result is { } bmp && card.Page.Uid == page.Uid)
            {
                card.SetBitmap(bmp);
            }
        }));
    }

    internal sealed class PageCard : Border
    {
        public PageItem Page { get; }
        public int Index { get; set; }
        public Image ImageControl { get; }
        public TextBlock LabelControl { get; }
        public bool HasThumbnailRequested { get; set; }
        public bool MarksLoaded { get; private set; }

        private readonly PageGrid _owner;
        private readonly Panel _picture;
        private Border? _marks;

        public PageCard(PageGrid owner, PageItem page, int index)
        {
            _owner = owner;
            Page = page;
            Index = index;
            Width = 124;
            Margin = new Thickness(4);
            Padding = new Thickness(2);
            CornerRadius = new CornerRadius(4);
            ClipToBounds = true;

            var box = new Border
            {
                Width = 120,
                Height = 160,
                Background = new SolidColorBrush(Color.FromArgb(20, 128, 128, 128)),
                CornerRadius = new CornerRadius(2),
                ClipToBounds = true,
            };
            ImageControl = new Image
            {
                Stretch = Stretch.Uniform,
                Width = 120,
                Height = 160,
            };
            _picture = new Panel { Children = { ImageControl } };
            box.Child = _picture;

            LabelControl = new TextBlock
            {
                Text = $"{index + 1}  {owner.LabelOf(page)}",
                Width = 120,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                [!TextBlock.FontSizeProperty] = LeafType.Of(12),
                Margin = new Thickness(0, 4, 0, 0),
            };

            var stack = new StackPanel();
            stack.Children.Add(box);
            stack.Children.Add(LabelControl);
            Child = stack;
        }

        public void SetIndex(int index)
        {
            if (Index == index) return;
            Index = index;
            LabelControl.Text = $"{index + 1}  {_owner.LabelOf(Page)}";
        }

        public void SetBitmap(Bitmap bmp)
        {
            ImageControl.Source = bmp;
        }

        internal void SetMarks(IReadOnlyList<string> marks)
        {
            MarksLoaded = true;
            if (_marks is not null) _picture.Children.Remove(_marks);
            _marks = null;
            if (marks.Count == 0) return;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
            foreach (string mark in marks)
            {
                var icon = new LeafIcon
                {
                    Name = DocInfoNames.MarkPrefix + mark, Width = 15, Height = 15,
                    Glyph = mark switch { "encrypted" => "lock", "signatures" => "signature", "annotations" => "annotation", _ => "form" },
                };
                string? label = _owner.Text?.Invoke("docinfo.mark." + mark);
                if (label is not null)
                {
                    Avalonia.Automation.AutomationProperties.SetName(icon, label);
                    ToolTip.SetTip(icon, label);
                }
                row.Children.Add(icon);
            }
            _marks = new Border
            {
                Child = row, CornerRadius = new CornerRadius(4), Padding = new Thickness(3),
                VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right,
            };
            _marks[!Border.BackgroundProperty] = Leaf.Res("Card");
            _picture.Children.Add(_marks);
        }
    }
}
