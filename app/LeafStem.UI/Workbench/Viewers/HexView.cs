using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.Engine.Binary;

namespace LeafStem.UI.Workbench;

/// <summary>S6.80 (F2 A): a file as its bytes, 4 KB at a time, so a file of any size opens at once. 跳到 a place, 找 bytes or text,
/// the kind of file its first bytes say, and SHA-256 only when asked, in the background and with 取消. The file is only read,
/// each time for a moment: another program may change it meanwhile.</summary>
internal sealed class HexView : DockPanel
{
    public const string ViewName = "WorkbenchHex", TextName = "WorkbenchHexText", PrevName = "WorkbenchHexPrev", NextName = "WorkbenchHexNext",
        PageName = "WorkbenchHexPage", OffsetName = "WorkbenchHexOffset", GoName = "WorkbenchHexGo", FindName = "WorkbenchHexFind",
        FindBytesName = "WorkbenchHexFindBytes", FindTextName = "WorkbenchHexFindText", ShaName = "WorkbenchHexSha", FormatName = "WorkbenchHexFormat",
        SaidName = "WorkbenchHexSaid";

    private readonly Func<string, string> _t;
    private readonly TextEditor _text;
    private readonly TextBlock _page, _format, _said;
    private readonly TextBox _offset, _find;
    private readonly LeafButton _prev, _next, _go, _findBytes, _findText, _sha;
    private string? _path;
    private long _pageAt, _pages = 1, _size, _foundAt = -1, _searchFrom;
    private int _serial;
    /// <summary>codex680 #10: a search and the SHA-256 each have their own, so one does not leave the other's button wrong.</summary>
    private CancellationTokenSource? _work, _hash;
    private bool _hashing;
    private byte[] _pattern = [];
    private readonly bool _english;

    public HexView(Func<string, string> t, UiPrefs? prefs, bool english)
    {
        (_t, _english) = (t, english);
        Name = ViewName;
        AutomationProperties.SetName(this, t("workbench.hex"));
        LeafButton Word(string name, string key, Action click)
        {
            var b = new LeafButton(LeafButtonKind.Secondary, t(key), prefs: prefs, english: english) { Name = name };
            b.Click += (_, _) => click();
            return b;
        }
        TextBlock Small(string name)
        {
            var b = new TextBlock { Name = name, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
            b[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
            return b;
        }
        _prev = Word(PrevName, "workbench.hex.prev", () => Go(_pageAt - 1, top: false));
        _next = Word(NextName, "workbench.hex.next", () => Go(_pageAt + 1, top: true));
        _page = Small(PageName);
        _offset = new TextBox { Name = OffsetName, Width = 130, PlaceholderText = "0x1F00", FontFamily = CodeView.Font };
        AutomationProperties.SetName(_offset, t("workbench.hex.offset"));
        _offset.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; GoTo(); } };
        _go = Word(GoName, "workbench.hex.go", GoTo);
        _find = new TextBox { Name = FindName, Width = 180, PlaceholderText = "4D 5A", FontFamily = CodeView.Font };
        AutomationProperties.SetName(_find, t("workbench.hex.find"));
        _find.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = Find(text: false); } };
        _findBytes = Word(FindBytesName, "workbench.hex.findbytes", () => _ = Find(text: false));
        _findText = Word(FindTextName, "workbench.hex.findtext", () => _ = Find(text: true));
        _sha = Word(ShaName, "workbench.hex.sha", () => _ = Hash());
        _format = Small(FormatName);
        _said = Small(SaidName);
        _said.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(_said, AutomationLiveSetting.Polite);
        var bar = new WrapPanel
        {
            ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(12, 6),
            Children = { _prev, _next, _page, _offset, _go, _find, _findBytes, _findText, _sha, _format },
        };
        var top = new StackPanel { Children = { bar, _said } };
        _said.Margin = new Thickness(12, 0, 12, 4);
        SetDock(top, Dock.Top);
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
        AutomationProperties.SetName(_text, t("workbench.hex"));
        // at the end of a page the wheel goes on to the next one, at its start to the one before
        _text.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || _path is null) return;
            if (e.Delta.Y < 0 && _text.VerticalOffset + _text.ViewportHeight >= _text.ExtentHeight - 1 && _pageAt < _pages - 1) { e.Handled = true; Go(_pageAt + 1, top: true); }
            else if (e.Delta.Y > 0 && _text.VerticalOffset <= 0 && _pageAt > 0) { e.Handled = true; Go(_pageAt - 1, top: false); }
        }, RoutingStrategies.Tunnel);
        Children.Add(top);
        Children.Add(_text);
        DetachedFromVisualTree += (_, _) => Stop();
    }

    // for the tests
    public string? Path => _path;
    public long PageAt => _pageAt;
    public long Pages => _pages;
    public string Text => _text.Document.Text;
    public string Said => _said.Text ?? "";
    public string Format => _format.Text ?? "";
    public bool Hashing => _hashing;
    public Task Working { get; private set; } = Task.CompletedTask;
    public TextEditor Editor => _text;

    public void Show(string path, string? said)
    {
        if (_path != path)
        {
            Stop();
            _path = path;
            _pageAt = 0;
            _foundAt = -1;
            _searchFrom = 0;
            _pattern = [];
            _format.Text = "";
            _offset.Text = "";          // S6.80 manual check: what was typed for another file is not kept
            _find.Text = "";
            _page.MinWidth = 0;
        }
        _said.Text = said ?? "";
        _said.IsVisible = _said.Text.Length > 0;
        Working = Load(_pageAt, top: true, select: null, first: true);
    }

    // S6.80 manual check: TextEditor.ScrollToVerticalOffset and ScrollToHome left the old place (a row half hidden); its own ScrollViewer is set, once the new page is laid out
    private void ScrollY(double y)
    {
        _text.UpdateLayout();
        if (_text.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } scroll) return;
        scroll.Offset = new Vector(0, Math.Clamp(y, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height)));
    }

    public void Clear()
    {
        Stop();
        _path = null;
        _text.Document = new TextDocument();
    }

    private void Stop()
    {
        _work?.Cancel();
        _work = null;
        _hash?.Cancel();
        _hash = null;
        _hashing = false;
        _sha.SetText(_t("workbench.hex.sha"), _english);
        _serial++;
    }

    private void Go(long page, bool top) => Working = Load(page, top, select: null, first: false);

    private async Task Load(long page, bool top, (long At, int Length)? select, bool first)
    {
        if (_path is not { } path) return;
        int serial = ++_serial;
        try
        {
            var (shown, sign) = await Task.Run(() => (BinaryHexStreamReader.ReadPage(path, page), first ? BinaryHexStreamReader.InspectSignature(path) : null));
            if (serial != _serial) return;
            (_pageAt, _pages, _size) = (shown.PageIndex, shown.TotalPages, shown.FileSizeBytes);
            if (sign is not null) _format.Text = string.Format(CultureInfo.InvariantCulture, _t("workbench.hex.format"), sign.DetectedFormat, FileViewers.Size(sign.FileSizeBytes));
            var text = new StringBuilder(shown.Rows.Count * 80);
            foreach (var row in shown.Rows)
                text.Append(row.Offset.ToString(_size > uint.MaxValue ? "X12" : "X8", CultureInfo.InvariantCulture)).Append("  ").Append(row.HexBytesFormatted.PadRight(49)).Append("  ").Append(row.AsciiPreview).Append('\n');
            _text.Document = new TextDocument(text.ToString());
            // S6.80 manual check: as wide as the widest page number, so the buttons after it do not move
            _page.Text = string.Format(CultureInfo.InvariantCulture, _t("workbench.hex.page"), _pages, _pages);
            _page.Measure(Size.Infinity);
            _page.MinWidth = Math.Max(_page.MinWidth, Math.Ceiling(_page.DesiredSize.Width));
            _page.Text = string.Format(CultureInfo.InvariantCulture, _t("workbench.hex.page"), _pageAt + 1, _pages);
            _prev.IsEnabled = _pageAt > 0;
            _next.IsEnabled = _pageAt < _pages - 1;
            if (select is { } at && at.At >= shown.StartOffset)
            {
                int row = (int)((at.At - shown.StartOffset) / BinaryHexStreamReader.BytesPerRow);
                if (row < _text.Document.LineCount)
                {
                    var line = _text.Document.GetLineByNumber(row + 1);
                    int col = (int)((at.At - shown.StartOffset) % BinaryHexStreamReader.BytesPerRow);
                    int hexAt = (_size > uint.MaxValue ? 14 : 10) + col * 3 + (col >= 8 ? 1 : 0);
                    _text.Select(line.Offset + hexAt, Math.Min(2, line.Length - hexAt));
                    // S6.80 manual check: the row found is whole, one row below the top; the new page is laid out first
                    int above = Math.Max(0, row - 1);
                    ScrollY(above * _text.TextArea.TextView.DefaultLineHeight);
                }
            }
            else ScrollY(top ? 0 : double.MaxValue);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (serial != _serial) return;
            Tell(string.Format(CultureInfo.InvariantCulture, _t("workbench.hex.unreadable"), e.Message));
        }
    }

    private void GoTo()
    {
        if (!BinaryHexStreamReader.TryParseOffset(_offset.Text, out long at) || at >= Math.Max(1, _size))
        {
            Tell(string.Format(CultureInfo.InvariantCulture, _t("workbench.hex.badoffset"), FileViewers.Size(_size)));
            return;
        }
        Tell("");
        Working = Load(at / BinaryHexStreamReader.PageSizeBytes, top: true, (at, 1), first: false);
    }

    /// <summary>The next place after the last one found (or the start of the page shown). It looks through 64 MB at a time: 找 again goes on.</summary>
    private async Task Find(bool text)
    {
        if (_path is not { } path) return;
        string wanted = _find.Text ?? "";
        byte[] pattern;
        if (text) pattern = Encoding.UTF8.GetBytes(wanted);
        else if (!BinaryHexStreamReader.TryParseHexPattern(wanted, out pattern))
        {
            Tell(_t("workbench.hex.badbytes"));
            return;
        }
        if (pattern.Length == 0) return;
        if (!pattern.AsSpan().SequenceEqual(_pattern))          // something else: from the page shown
        {
            _pattern = pattern;
            (_foundAt, _searchFrom) = (-1, 0);
        }
        long from = _foundAt >= 0 ? _foundAt + 1 : _searchFrom > 0 ? _searchFrom : _pageAt * BinaryHexStreamReader.PageSizeBytes;
        _work?.Cancel();
        var cancel = _work = new CancellationTokenSource();
        Tell(_t("workbench.hex.finding"));
        var job = Task.Run(() => BinaryHexStreamReader.SearchBytes(path, pattern, from, cancellationToken: cancel.Token), cancel.Token);
        Working = job;
        try
        {
            var found = await job;
            if (cancel.IsCancellationRequested || _path != path) return;
            if (found.Found)
            {
                _foundAt = found.Offset;
                _searchFrom = 0;
                Tell(string.Format(CultureInfo.InvariantCulture, _t("workbench.hex.found"), "0x" + found.Offset.ToString("X", CultureInfo.InvariantCulture)));
                Working = Load(found.PageIndex, top: true, (found.Offset, pattern.Length), first: false);
            }
            else if (found.HitScanLimit)
            {
                _foundAt = -1;
                _searchFrom = from + found.ScannedBytes - (pattern.Length - 1);          // codex680 #11: one that lies across the step is found too
                Tell(string.Format(CultureInfo.InvariantCulture, _t("workbench.hex.more"), FileViewers.Size(found.ScannedBytes), "0x" + _searchFrom.ToString("X", CultureInfo.InvariantCulture)));
            }
            else
            {
                _foundAt = -1;
                _searchFrom = 0;
                Tell(_t("workbench.hex.notfound"));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Tell(string.Format(CultureInfo.InvariantCulture, _t("workbench.hex.unreadable"), e.Message)); }
    }

    /// <summary>SHA-256 of the whole file; the button says 取消 meanwhile.</summary>
    private async Task Hash()
    {
        if (_hashing)
        {
            _hash?.Cancel();
            return;
        }
        if (_path is not { } path) return;
        var cancel = _hash = new CancellationTokenSource();
        _hashing = true;
        _sha.SetText(_t("workbench.hex.cancel"), _english);
        Tell(_t("workbench.hex.hashing"));
        var job = Task.Run(() => BinaryHexStreamReader.ComputeFullSha256Async(path, cancel.Token), cancel.Token);
        Working = job;
        try
        {
            string sha = await job;
            if (_path == path) Tell("SHA-256  " + sha);
        }
        catch (OperationCanceledException) { if (_path == path) Tell(_t("workbench.hex.cancelled")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Tell(string.Format(CultureInfo.InvariantCulture, _t("workbench.hex.unreadable"), e.Message)); }
        finally
        {
            if (ReferenceEquals(_hash, cancel))
            {
                _hashing = false;
                _sha.SetText(_t("workbench.hex.sha"), _english);
            }
        }
    }

    private void Tell(string text)
    {
        _said.Text = text;
        _said.IsVisible = text.Length > 0;
    }
}
