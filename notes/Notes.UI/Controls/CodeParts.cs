using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.UI.Controls;
using LeafStem.UI.Workbench;

namespace DuplexScanPDF.Notes.UI.Controls;

/// <summary>S6.83k (K3, K4 A): a page's text for reading. Text between ``` lines is a coloured code box (language and
/// 複製 at its top right); `inline code` is in a fixed-width font on a soft background. A text with neither is one
/// TextBlock, as before.</summary>
public sealed class FlowTextView : StackPanel
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<FlowTextView, string?>(nameof(Text));
    private UiPrefs? _prefs;

    public FlowTextView() => Spacing = LeafMetrics.S2;

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    private string Lang => (DataContext as NotesViewModelBase)?.Language ?? _prefs?.Language ?? DuplexScanPDF.Dsp.ShellText.Zh;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty) Build();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _prefs = NotesScreenLeaf.Prefs(this);
        if (_prefs is not null) _prefs.Changed += Build;
        Build();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_prefs is not null) _prefs.Changed -= Build;
    }

    /// <summary>The code boxes shown (tests).</summary>
    public IEnumerable<CodeBox> Boxes => Children.OfType<CodeBox>();

    private void Build()
    {
        Children.Clear();
        string text = Text ?? "";
        foreach (var part in CodeFences.Split(text))
        {
            if (part.IsCode)
            {
                string lang = Lang;
                Children.Add(new CodeBox(part.Body, part.Tag, editing: false, k => NotesText.Get(lang, k), () => _prefs?.CodeAutoDetect ?? true));
                continue;
            }
            if (part.Text.Length == 0 && Children.Count > 0) continue;
            var block = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 22, FlowDirection = FlowDirection.LeftToRight };
            block.Bind(TextBlock.FontSizeProperty, block.GetResourceObservable("LeafFont14"));
            if (!part.Text.Contains('`')) block.Text = part.Text;
            else
            {
                var lines = part.Text.Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    if (i > 0) block.Inlines!.Add(new LineBreak());
                    foreach (var (piece, code) in CodeFences.Inline(lines[i]))
                    {
                        var run = new Run(piece);
                        if (code)
                        {
                            run.FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft JhengHei UI, monospace");
                            run.Bind(TextElement.BackgroundProperty, block.GetResourceObservable("NcBar"));
                        }
                        block.Inlines!.Add(run);
                    }
                }
            }
            Children.Add(block);
        }
    }
}

/// <summary>S6.83k (K5 A): a code box while a page is written (the workbench's editor), for a <see cref="CodeSegmentViewModel"/>.</summary>
public sealed class CodeSegmentHost : ContentControl
{
    private CodeSegmentViewModel? _vm;
    private CodeBox? _box;

    public CodeBox? Box => _box;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.FocusRequested -= OnFocus;
        _vm = DataContext as CodeSegmentViewModel;
        _box = null;
        Content = null;
        if (_vm is not { } vm) return;
        var prefs = NotesScreenLeaf.Prefs(this);
        string lang = vm.Language;
        var box = new CodeBox(vm.Body, vm.Tag, editing: true, k => NotesText.Get(lang, k), () => NotesScreenLeaf.Prefs(this)?.CodeAutoDetect ?? prefs?.CodeAutoDetect ?? true);
        box.BodyChanged += () => vm.SetBody(box.Body);
        box.TagChanged += () => vm.SetTag(box.LanguageTag);
        box.RemoveRequested += () => vm.Remove?.Invoke();
        box.LeaveRequested += up => vm.Leave?.Invoke(up);
        vm.FocusRequested += OnFocus;
        _box = box;
        Content = box;
        TakePending();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        TakePending();
    }

    private void TakePending()
    {
        if (_vm?.PendingFocus is not { } atEnd || VisualRoot is null) return;
        Dispatcher.UIThread.Post(() => OnFocus(atEnd));
    }

    private void OnFocus(bool atEnd)
    {
        if (_vm is not null) _vm.PendingFocus = null;
        _box?.FocusText(atEnd);
    }
}
