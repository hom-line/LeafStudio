using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.80 (spec _handoff/S6_80_VIEWERS_SPEC_zh_TW.md): a file that is no text, or one shown as its bytes (用 Hex 看), in its tab.
/// Above: its name, kind and size, and 在檔案總管中顯示; no 編輯, it is only read. What is read is read in the background; a file too
/// large for its viewer (F4 A), or one it cannot read, is shown as its bytes with the reason.</summary>
internal sealed class FileViewerView : DockPanel
{
    public const string ViewName = "WorkbenchViewer", HeadName = "WorkbenchViewerHead", RevealName = "WorkbenchViewerReveal", NoteName = "WorkbenchViewerNote";

    private readonly Func<string, string> _t;
    private readonly WorkbenchViewModel _vm;
    private readonly bool _english;
    private readonly TextBlock _head, _note;
    private readonly LeafButton _outside;
    private readonly ContentControl _body;
    private readonly HexView _hex;
    private readonly PartsView _parts;
    private readonly ZipView _zip;
    private readonly ImageView _image;
    private readonly PdfView _pdf;
    private string? _mediaWas;
    private readonly MediaView _media;
    /// <summary>The files its viewer could not show, as they were then (codex680 #13: once changed, it is tried again).</summary>
    private readonly Dictionary<string, (DateTime Written, long Size, string Why)> _fell = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The file as it was read: a new read is a new one, also when its time and size stay (codex680 #9).</summary>
    private (string Path, bool Hex, WorkbenchFile File)? _key;
    private int _serial;
    /// <summary>codex680 #6: one file read whole at a time, so quick switching does not read many at once.</summary>
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>The way it is shown changed (it fell back to its bytes): the page looks again at its 用 Hex 看.</summary>
    public event Action? Fell;

    public FileViewerView(Func<string, string> t, WorkbenchViewModel vm, UiPrefs? prefs, bool english)
    {
        (_t, _vm, _english) = (t, vm, english);
        Name = ViewName;
        AutomationProperties.SetName(this, t("workbench.view"));
        _head = new TextBlock { Name = HeadName, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var reveal = new LeafButton(LeafButtonKind.Secondary, t("workbench.view.reveal"), prefs: prefs, english: english) { Name = RevealName };
        reveal.Click += (_, _) => Reveal();
        // as on the page for a file that cannot be shown: a program, or what might run, only its folder
        _outside = new LeafButton(LeafButtonKind.Secondary, t("workbench.outside"), prefs: prefs, english: english) { Name = WorkbenchPage.Names.OpenOutside };
        _outside.Click += (_, _) => Outside();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _outside, reveal } };
        var head = new DockPanel { Margin = new Thickness(12, 6, 12, 0), Children = { buttons, _head } };
        SetDock(buttons, Dock.Right);
        _note = new TextBlock { Name = NoteName, Margin = new Thickness(12, 4), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        _note[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);
        var top = new StackPanel { Children = { head, _note } };
        var line = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = top };
        line[!Border.BorderBrushProperty] = Leaf.Res("Border");
        SetDock(line, Dock.Top);
        _hex = new HexView(t, prefs, english);
        _parts = new PartsView(t);
        _zip = new ZipView(t, prefs, english);
        _zip.TakeOut += item => _ = TakeOut(item);
        _image = new ImageView(t, prefs, english);
        _pdf = new PdfView(t, prefs, english);          // S6.81
        _media = new MediaView(t);
        DetachedFromVisualTree += (_, _) =>          // a window closed, or another page: nothing plays on
        {
            if (_media.Path is { } playing) _mediaWas = playing;
            _media.Clear();
        };
        AttachedToVisualTree += (_, _) =>          // back: the player again, from the start (M2 A)
        {
            if (_mediaWas is { } was && Kind == ViewerKind.Media && _key is { } shown && shown.Path == was && ReferenceEquals(_body?.Content, _media)) _media.Show(was, _vm.Services.Media);
            _mediaWas = null;
        };
        _body = new ContentControl();
        Children.Add(line);
        Children.Add(_body);
    }

    // for the tests
    public string? Path => _key?.Path;
    public ViewerKind Kind { get; private set; }
    public Task Loading { get; private set; } = Task.CompletedTask;
    public string Note => _note.Text ?? "";
    public string Head => _head.Text ?? "";
    internal HexView Hex => _hex;
    internal PartsView PartsShown => _parts;
    internal ZipView Zip => _zip;
    internal ImageView Image => _image;
    internal PdfView Pdf => _pdf;
    internal MediaView Media => _media;
    internal object? Body => _body.Content;

    /// <summary>Its own viewer could not show it (too large, or not read): only its bytes.</summary>
    public bool FellBack(string path) => _fell.ContainsKey(path);

    /// <summary>Its own viewer, or its bytes. The tab's file is known (it was read).</summary>
    public void Show(DocumentTab tab)
    {
        if (tab.File is not { } file) return;
        string path = tab.FullPath;
        var native = tab.Document is null ? FileViewers.KindOf(path) : ViewerKind.None;
        bool hex = tab.Hex || native == ViewerKind.None;
        if (_key is { } was && was.Path == path && was.Hex == hex && ReferenceEquals(was.File, file)) return;
        // S6.81: a sound or video file read again as it was (same size and time): its player goes on (it reads the file as it plays)
        bool playing = !hex && native == ViewerKind.Media && _key is { } before && before.Path == path && !before.Hex && _media.Path == path
                       && _media.Player is not null && before.File.WrittenUtc == file.WrittenUtc && before.File.Size == file.Size;
        if (_fell.TryGetValue(path, out var then) && (then.Written, then.Size) != (file.WrittenUtc, file.Size)) _fell.Remove(path);
        _key = (path, hex, file);
        int serial = ++_serial;
        _pdf.Clear();          // S6.81: its drawing and searching stop (another PDF is opened anew)
        if (hex || native != ViewerKind.Media) _media.Clear();          // and what played
        if (playing) return;
        _outside.SetText(_t(_vm.Services.OpensSafely(path) ? "workbench.outside" : "workbench.outside.folder"), _english);
        string ext = System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        _head.Text = string.Join("   ", new[] { tab.FileName, hex ? "Hex" : ext, FileViewers.Size(file.Size) }.Where(s => s.Length > 0));
        if (hex || _fell.ContainsKey(path))
        {
            ShowHex(path, !hex && _fell.TryGetValue(path, out var fell) ? fell.Why : null);          // shown again: and why (Codex review)
            return;
        }
        if (FileViewers.LimitOf(native) is { } limit && file.Size > limit)
        {
            Fall(path, file, string.Format(CultureInfo.InvariantCulture, _t("workbench.view.toolarge"), FileViewers.Size(limit)));
            return;
        }
        Kind = native;
        if (native == ViewerKind.Media)          // S6.81 (M1 A): nothing to read first; the player reads the file itself
        {
            Tell("");
            _body.Content = _media;
            _media.Show(path, _vm.Services.Media);
            Loading = Task.CompletedTask;
            return;
        }
        Tell(_t("workbench.reading"));
        _body.Content = null;
        Loading = Load(path, file, native, serial);
    }

    public void Clear()
    {
        _serial++;
        _key = null;
        Kind = ViewerKind.None;
        _body.Content = null;
        _hex.Clear();
        _parts.Clear();
        _zip.Clear();
        _image.Clear();
        _pdf.Clear();
        _media.Clear();
    }

    private async Task Load(string path, WorkbenchFile file, ViewerKind kind, int serial)
    {
        Func<string, string> t = _t;
        try
        {
            object? shown = await Task.Run<object?>(async () =>
            {
                await _one.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (serial != Volatile.Read(ref _serial)) return null;          // another was chosen while it waited
                    return kind switch
                    {
                        ViewerKind.Gguf => FileViewers.Gguf(path, t),
                        ViewerKind.Zip => FileViewers.Zip(path),
                        ViewerKind.Mat => FileViewers.Mat(path, t),
                        ViewerKind.Office => FileViewers.Office(path, t),
                        ViewerKind.Pdf => OpenPdf(path),
                        _ => FileViewers.Image(path),
                    };
                }
                finally { _one.Release(); }
            });
            if (serial != _serial)
            {
                (shown as ViewerImage)?.Bitmap.Dispose();
                return;
            }
            Tell("");
            switch (shown)
            {
                case ViewerParts parts:
                    _parts.Show(parts, side: kind == ViewerKind.Mat);
                    _body.Content = _parts;
                    break;
                case ZipListing listing:
                    _zip.Show(listing);
                    _body.Content = _zip;
                    break;
                case ViewerImage image:
                    _body.Content = _image;
                    _image.Show(image);
                    break;
                case (IPdfSource source, PdfViewFacts facts):
                    _body.Content = _pdf;
                    _pdf.Show(path, source, facts);
                    break;
            }
        }
        catch (ViewerProblem e)
        {
            if (serial == _serial) Fall(path, file, string.Format(CultureInfo.InvariantCulture, _t(e.Key), e.Values));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or OutOfMemoryException
            or ArgumentException or InvalidOperationException or FormatException or IndexOutOfRangeException or OverflowException)
        {
            if (serial == _serial) Fall(path, file, string.Format(CultureInfo.InvariantCulture, _t("workbench.view.bad"), e.Message));
        }
    }

    /// <summary>S6.81 (V2 A, P5 A): a PDF's pages and sizes from the engine; no engine, or a password: the reason (its bytes are shown).</summary>
    private (IPdfSource, PdfViewFacts) OpenPdf(string path)
    {
        var source = _vm.Pdf ?? throw new ViewerProblem("workbench.pdf.noengine");
        var facts = source.Open(path);
        if (facts.Password) throw new ViewerProblem("workbench.pdf.password");
        if (facts.Pages < 1) throw new ViewerProblem("workbench.view.bad", "0 pages");
        return (source, facts);
    }

    /// <summary>Its bytes, and why.</summary>
    private void Fall(string path, WorkbenchFile file, string why)
    {
        _fell[path] = (file.WrittenUtc, file.Size, why);
        string ext = System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        _head.Text = _head.Text?.Replace("   " + ext + "   ", "   Hex   ", StringComparison.Ordinal);
        ShowHex(path, why);
        Fell?.Invoke();
    }

    private void ShowHex(string path, string? why)
    {
        Kind = ViewerKind.Hex;
        Tell(why ?? "");
        _body.Content = _hex;
        _hex.Show(path, null);
        Loading = _hex.Working;
    }

    private void Tell(string text)
    {
        _note.Text = text;
        _note.IsVisible = text.Length > 0;
    }

    private void Reveal()
    {
        if (_key?.Path is not { } path || System.IO.Path.GetDirectoryName(path) is not { } folder) return;
        try { _vm.Services.OpenInSystem(folder); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { _vm.Say(_t("workbench.outside.failed")); }
    }

    private void Outside()
    {
        if (_key?.Path is not { } path) return;
        string open = _vm.Services.OpensSafely(path) ? path : System.IO.Path.GetDirectoryName(path)!;
        try { _vm.Services.OpenInSystem(open); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { _vm.Say(_t("workbench.outside.failed")); }
    }

    /// <summary>解開這個檔案…: the reason now if it may not, else a folder of the open one, then the view model takes it out.</summary>
    private async Task TakeOut(ZipItem item)
    {
        if (_key?.Path is not { } zip) return;
        if (FileViewers.ZipRefusal(item) is { } no)
        {
            _vm.Say(string.Format(CultureInfo.InvariantCulture, _t(no), item.Name));
            return;
        }
        string? folder = _vm.Services.PickFolder is { } pick ? await pick() : TopLevel.GetTopLevel(this)?.StorageProvider is { CanPickFolder: true } system
            ? (await system.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = _t("workbench.zip.where"),
                SuggestedStartLocation = await system.TryGetFolderFromPathAsync(System.IO.Path.GetDirectoryName(zip)!),
            })).FirstOrDefault()?.TryGetLocalPath() : null;
        if (folder is null) return;
        await _vm.Unzip(zip, item, folder);
    }
}
