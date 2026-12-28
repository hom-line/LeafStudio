using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.62: what the workbench asks, over the page. While it is open the page under it takes nothing.</summary>
internal sealed class AskPanel : Border
{
    public const string PanelName = "WorkbenchAsk", TextName = "WorkbenchAskText", BoxName = "WorkbenchAskBox", ChoiceName = "WorkbenchAskChoice";
    private readonly WorkbenchViewModel _vm;
    private readonly UiPrefs? _prefs;
    private readonly bool _english;
    private WorkbenchAsk? _shown;

    public AskPanel(WorkbenchViewModel vm, UiPrefs? prefs, bool english)
    {
        (_vm, _prefs, _english) = (vm, prefs, english);
        Name = PanelName;
        IsVisible = false;
        Background = new SolidColorBrush(Colors.Black, 0.35);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
    }

    public void Show(WorkbenchAsk? ask)
    {
        if (ReferenceEquals(ask, _shown)) return;
        _shown = ask;
        IsVisible = ask is not null;
        Child = ask is null ? null : Card(ask);
        if (ask is not null) Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(ask, _shown)) return;
            if (_box is { } box)
            {
                box.Focus();
                // the name without its ending
                (box.SelectionStart, box.SelectionEnd) = (0, Path.GetFileNameWithoutExtension(box.Text ?? "") is { Length: > 0 } name ? name.Length : (box.Text ?? "").Length);
            }
            else _first?.Focus();
        });
    }

    private TextBox? _box;
    private LeafButton? _first;

    private Border Card(WorkbenchAsk ask)
    {
        var text = new TextBlock { Name = TextName, Text = ask.Text(), TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body) };
        text[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        var all = new StackPanel { Spacing = 14, Children = { new ScrollViewer { MaxHeight = 320, Content = text } } };
        _box = null;
        if (ask.Input is not null)
        {
            _box = new TextBox { Name = BoxName, Text = ask.Input, MaxLength = 200 };
            AutomationProperties.SetName(_box, ask.Text());
            _box.TextChanged += (_, _) => ask.Input = _box.Text ?? "";
            all.Children.Add(_box);
        }
        var buttons = new WrapPanel { ItemSpacing = 8, LineSpacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = 0; i < ask.Choices.Count; i++)
        {
            int choice = i;
            var b = new LeafButton(i == 0 ? LeafButtonKind.Primary : LeafButtonKind.Secondary, _vm.T(ask.Choices[i]), prefs: _prefs, english: _english) { Name = ChoiceName + i };
            b.Click += (_, _) => ask.Answer(choice);
            // what throws the person's text away is not under the key that is just pressed for something else
            if (i == 0 || i == ask.Choices.Count - 1 && ask.Choices[0] is "workbench.reload" or "workbench.ask.discard") _first = b;
            buttons.Children.Add(b);
        }
        all.Children.Add(buttons);
        var card = new Border
        {
            Child = all, MaxWidth = 560, MinWidth = 320, Margin = new Thickness(20), Padding = new Thickness(20), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(LeafMetrics.ButtonRadius), BorderThickness = new Thickness(1),
        };
        card[!BackgroundProperty] = Leaf.Res("Card");
        card[!BorderBrushProperty] = Leaf.Res("Border");
        AutomationProperties.SetName(card, ask.Text());
        return card;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (_shown is not { } ask || e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape) ask.Answer(ask.Choices.Count - 1);
        else if (e.Key == Key.Enter && _box is { IsFocused: true }) ask.Answer(0);
        else return;
        e.Handled = true;
    }
}
