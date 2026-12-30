using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.UI.Controls;
using LeafStem.UI.Workbench;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Notes.UI.Controls;

/// <summary>LN2 (E1 A): a Markdown note's source editor (the workbench's editor, with its input-method link so Chinese
/// typing shows at the cursor). E5 A: the list for <c>[[</c>, <c>#</c> and <c>/</c> (↑↓ to move, Enter or Tab to take,
/// Esc to close). E6 A: a pasted picture is saved into Attachments\ and dropped picture files are copied there; their
/// <c>![[…]]</c> goes in at the cursor.</summary>
public sealed class MdSourceEditor : UserControl
{
    public const string EditorName = "MdSourceText", ListName = "MdCompletionList";
    private readonly TextEditor _editor;
    private readonly ComposingText _composing = new();
    private readonly CodeInput _input;
    private readonly ItemsControl _list;
    private readonly Border _listBox;
    private NoteDetailViewModel? _vm;
    private bool _pushing;

    public MdSourceEditor()
    {
        CodeBox.EnsureStyles();
        _editor = new TextEditor
        {
            Name = EditorName, Document = new TextDocument(""), ShowLineNumbers = false, WordWrap = true,
            FontFamily = new FontFamily("Microsoft JhengHei UI, Segoe UI, Cascadia Mono, sans-serif"),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MinHeight = 320, MaxHeight = 720, Padding = new Thickness(LeafMetrics.S3, LeafMetrics.S2), FlowDirection = FlowDirection.LeftToRight,
        };
        _editor.Bind(FontSizeProperty, _editor.GetResourceObservable("LeafFont15"));
        _editor.Options.EnableHyperlinks = _editor.Options.EnableEmailHyperlinks = false;
        _editor.Options.AllowScrollBelowDocument = false;
        _editor.Options.IndentationSize = 2;
        _editor.Options.ConvertTabsToSpaces = true;
        _editor.Bind(BackgroundProperty, _editor.GetResourceObservable("NcCard"));
        _editor.Bind(ForegroundProperty, _editor.GetResourceObservable("NcText"));
        var area = _editor.TextArea;
        area.Bind(AvaloniaEdit.Editing.TextArea.SelectionBrushProperty, area.GetResourceObservable("NcAccentSoft"));
        area.SelectionForeground = null;
        area.TextView.ElementGenerators.Add(_composing);
        _input = new CodeInput(area, Compose);
        area.AddHandler(TextInputMethodClientRequestedEvent, (_, e) => e.Client = _input, handledEventsToo: true);
        area.Caret.PositionChanged += (_, _) => { _input.Moved(); if (!_pushing) UpdateList(); };
        area.AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        _editor.Document.TextChanged += (_, _) => Pull();

        _list = new ItemsControl { Name = ListName };
        _list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<MdCompletionItem>((item, _) =>
        {
            var label = new TextBlock { FontWeight = FontWeight.SemiBold, [!TextBlock.TextProperty] = new Avalonia.Data.Binding(nameof(MdCompletionItem.Label)) };
            var hint = new TextBlock { Classes = { "muted" }, Margin = new Thickness(8, 0, 0, 0), [!TextBlock.TextProperty] = new Avalonia.Data.Binding(nameof(MdCompletionItem.HintText)) };
            var button = new Button
            {
                Classes = { "pdfrow" }, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(6, 3), Focusable = false, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, hint } },
            };
            button.BindClass("selected", new Avalonia.Data.Binding(nameof(MdCompletionItem.IsSelected)), null!);
            button.Click += (_, _) => { if (button.DataContext is MdCompletionItem i) Choose(i); };
            return button;
        }, supportsRecycling: false);
        _listBox = new Border
        {
            Child = new ScrollViewer { Content = _list, MaxHeight = 260 }, IsVisible = false, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(4), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 260,
        };
        _listBox.Bind(Border.BackgroundProperty, _listBox.GetResourceObservable("NcBar"));
        _listBox.Bind(Border.BorderBrushProperty, _listBox.GetResourceObservable("NcBorder"));
        var frame = new Border { Child = _editor, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("NcBorder"));
        Content = new StackPanel { Children = { frame, _listBox } };

        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, (_, e) => { e.DragEffects = e.DataTransfer.Contains(Avalonia.Input.DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; });
        DragDrop.AddDropHandler(this, async (_, e) =>
        {
            var paths = (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
            e.Handled = true;
            if (paths.Count == 0 || _vm is null) return;
            var pos = _editor.GetPositionFromPoint(e.GetPosition(_editor));
            if (pos is { } p) _editor.TextArea.Caret.Position = p;
            if (await _vm.SaveDroppedPicturesAsync(paths) is { } embeds) InsertText(embeds);
        });
    }

    /// <summary>The editor (tests type into it).</summary>
    public TextEditor Editor => _editor;
    public string Text => _editor.Document.Text;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) { _vm.PropertyChanged -= OnVm; _vm.InsertRequested -= InsertText; _vm.Completion.Items.CollectionChanged -= OnItems; }
        _vm = DataContext as NoteDetailViewModel;
        if (_vm is null) return;
        _vm.PropertyChanged += OnVm;
        _vm.InsertRequested += InsertText;
        _vm.Completion.Items.CollectionChanged += OnItems;
        _list.ItemsSource = _vm.Completion.Items;
        AutomationProperties.SetName(_editor, NotesText.Get(_vm.Language, "md.editor.name"));
        Push();
    }

    private void OnItems(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => _listBox.IsVisible = _vm?.Completion.IsOpen == true;

    private void OnVm(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NoteDetailViewModel.MdEditText)) Push();
        else if (e.PropertyName == nameof(NoteDetailViewModel.IsMdSource) && _vm?.IsMdSource == true) Dispatcher.UIThread.Post(() => FocusText(), DispatcherPriority.Input);
    }

    /// <summary>The view model's text into the editor (opening, a task box ticked in the preview).</summary>
    private void Push()
    {
        if (_vm is null || string.Equals(_editor.Document.Text, _vm.MdEditText, StringComparison.Ordinal)) return;
        _pushing = true;
        try
        {
            int caret = Math.Min(_editor.CaretOffset, _vm.MdEditText.Length);
            _editor.Document.Text = _vm.MdEditText;
            _editor.CaretOffset = caret;
            if (_vm.GoToLine is { } line && _vm.MdEditText.Length > 0)
            {
                // LN3 (T3 A): opened from 待辦: the cursor on that task's line
                _vm.GoToLine = null;
                int n = Math.Clamp(line + 1, 1, _editor.Document.LineCount);
                _editor.CaretOffset = _editor.Document.GetLineByNumber(n).Offset;
                Dispatcher.UIThread.Post(() => _editor.ScrollToLine(n), DispatcherPriority.Background);
            }
        }
        finally { _pushing = false; }
    }

    private void Pull()
    {
        if (_pushing || _vm is null) return;
        _vm.MdEditText = _editor.Document.Text;
        UpdateList();
    }

    private void UpdateList()
    {
        if (_vm is null) return;
        if (_composing.Text.Length > 0) { _vm.Completion.Close(); _listBox.IsVisible = false; return; }
        _vm.Completion.Update(_editor.Document.Text, _editor.CaretOffset, DateTimeOffset.Now);
        _listBox.IsVisible = _vm.Completion.IsOpen;
    }

    public bool FocusText() => _editor.TextArea.Focus();

    private void Compose(string? text)
    {
        text ??= "";
        if (!_composing.Set(text, _editor.TextArea.Caret.Offset)) return;
        _editor.TextArea.TextView.Redraw();
        _input.Moved();
    }

    /// <summary>Put text at the cursor (a template, a picture's embed).</summary>
    public void InsertText(string text)
    {
        int at = _editor.CaretOffset;
        _editor.Document.Insert(at, text);
        _editor.CaretOffset = Math.Min(_editor.Document.TextLength, at + text.Length);
        FocusText();
    }

    private void Choose(MdCompletionItem item)
    {
        if (_vm is null) return;
        var (text, caret) = _vm.Completion.Apply(_editor.Document.Text, item);
        // one change for the editor's undo: replace the typed part only
        string old = _editor.Document.Text;
        int prefix = 0;
        while (prefix < Math.Min(old.Length, text.Length) && old[prefix] == text[prefix]) prefix++;
        int suffix = 0;
        while (suffix < Math.Min(old.Length, text.Length) - prefix && old[^(suffix + 1)] == text[^(suffix + 1)]) suffix++;
        _pushing = true;
        try { _editor.Document.Replace(prefix, old.Length - prefix - suffix, text.Substring(prefix, text.Length - prefix - suffix)); }
        finally { _pushing = false; }
        _vm.MdEditText = _editor.Document.Text;
        _editor.CaretOffset = Math.Clamp(caret, 0, _editor.Document.TextLength);
        _listBox.IsVisible = false;
        FocusText();
    }

    private async void OnKey(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        var c = _vm.Completion;
        if (c.IsOpen && _composing.Text.Length == 0)
        {
            switch (e.Key)
            {
                case Key.Down: c.Move(1); e.Handled = true; return;
                case Key.Up: c.Move(-1); e.Handled = true; return;
                case Key.Enter or Key.Tab when c.Selected is { } s: Choose(s); e.Handled = true; return;
                case Key.Escape: c.Close(); _listBox.IsVisible = false; e.Handled = true; return;
            }
        }
        if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control && TopLevel.GetTopLevel(this)?.Clipboard is { } clip)
        {
            // a picture on the clipboard (no text): saved into Attachments\
            e.Handled = true;
            string? text = null;
            Avalonia.Media.Imaging.Bitmap? bitmap = null;
            try
            {
                text = await clip.TryGetTextAsync();
                if (string.IsNullOrEmpty(text)) bitmap = await clip.TryGetBitmapAsync();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or IOException) { DuplexScanPDF.Dsp.Diagnostics.Record(ex); }
            if (!string.IsNullOrEmpty(text)) { _editor.TextArea.PerformTextInput(text.Replace("\r\n", "\n", StringComparison.Ordinal)); return; }
            if (bitmap is null) return;
            using var png = new MemoryStream();
            bitmap.Save(png, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            if (await _vm.SavePastedPictureAsync(png.ToArray()) is { } embed) InsertText(embed);
        }
    }
}
