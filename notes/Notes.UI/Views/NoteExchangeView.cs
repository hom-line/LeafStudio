using DuplexScanPDF.Shell.UI.Design;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Notes.UI.Views;

/// <summary>S4.6e control names (tests find the controls by these).</summary>
public static class ExchangeNames
{
    public const string Open = "ExchangeButton", View = "ExchangeView", Status = "ExchangeStatus", Target = "ExchangeTarget",
        ChangeTarget = "ExchangeChangeTarget", Import = "ExchangeImport", Notes = "ExchangeNotes", Batch = "ExchangeBatch",
        BatchStatus = "ExchangeBatchStatus", Close = "ExchangeClose";

    public static string Kind(string k) => "ExchangeKind_" + k;
    public static string Format(string f) => "ExchangeFormat_" + f;
}

/// <summary>S4.6e: 匯入與批量匯出 over the notes centre (like the PDF import screen): the import centre (four source
/// kinds → preview → 匯入至新位置) and 批量匯出 (tick notes, pick a format, a new folder).</summary>
public sealed class NoteExchangeView : UserControl
{
    public NoteExchangeView(NoteExchangeViewModel vm)
    {
        Name = ExchangeNames.View;
        DataContext = vm;
        this[!BackgroundProperty] = new DynamicResourceExtension("NcPage");

        var kinds = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        foreach (string k in NoteExchangeViewModel.Kinds)
        {
            var b = Btn(ExchangeNames.Kind(k), "xchg.kind." + k, nameof(vm.ChooseCommand));
            b.CommandParameter = k;
            kinds.Children.Add(b);
        }
        var import = Btn(ExchangeNames.Import, "xchg.import", nameof(vm.ImportCommand));
        import.Classes.Add("primary");
        var formats = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (string f in NoteExchangeViewModel.BatchFormats)
        {
            var r = new RadioButton { Name = ExchangeNames.Format(f), Content = f, GroupName = "ExchangeBatchFormat", Command = vm.BatchFormatCommand, CommandParameter = f };
            r.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(vm.BatchFormat)) { Converter = new Same(f), Mode = BindingMode.OneWay });
            formats.Children.Add(r);
        }
        var notes = new ListBox
        {
            Name = ExchangeNames.Notes, MaxHeight = 260, [!ItemsControl.ItemsSourceProperty] = new Binding(nameof(vm.Notes)),
            ItemTemplate = new FuncDataTemplate<BatchNoteItem>((item, _) =>
            {
                var c = new CheckBox();
                c.Bind(ContentProperty, new Binding(nameof(BatchNoteItem.Title)));
                c.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(BatchNoteItem.IsChecked)) { Mode = BindingMode.TwoWay });
                c.Bind(ToolTip.TipProperty, new Binding(nameof(BatchNoteItem.Path)));
                return c;
            }),
        };
        var heading = Text("ExchangeHeading", new Binding("T[xchg.heading]"));
        notes.Bind(AutomationProperties.NameProperty, new Binding("T[xchg.batch_heading]"));
        heading[!TextBlock.FontSizeProperty] = LeafType.Of(20);
        heading.FontWeight = FontWeight.SemiBold;
        var batchHeading = Text("ExchangeBatchHeading", new Binding("T[xchg.batch_heading]"));
        batchHeading[!TextBlock.FontSizeProperty] = LeafType.Of(18);
        batchHeading.FontWeight = FontWeight.SemiBold;
        var content = new StackPanel
        {
            Spacing = 10, Margin = new Thickness(18), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left,
            Children =
            {
                heading,
                Text("ExchangeAbout", new Binding("T[xchg.about]"), muted: true),
                kinds,
                Text("ExchangeSource", new Binding(nameof(vm.Source)), muted: true),
                Text(ExchangeNames.Status, new Binding(nameof(vm.Status))),
                new WrapPanel
                {
                    Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6,
                    Children = { Text(ExchangeNames.Target, new Binding(nameof(vm.TargetText))), Btn(ExchangeNames.ChangeTarget, "xchg.change_target", nameof(vm.TargetCommand)), import },
                },
                new Border { Height = 1, Margin = new Thickness(0, 8), [!Border.BackgroundProperty] = new DynamicResourceExtension("NcBorder") },
                batchHeading,
                Text("ExchangeBatchAbout", new Binding("T[xchg.batch_about]"), muted: true),
                notes,
                new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 6, Children = { formats, Btn(ExchangeNames.Batch, "xchg.batch", nameof(vm.BatchCommand)) } },
                Text(ExchangeNames.BatchStatus, new Binding(nameof(vm.BatchStatus))),
                Btn(ExchangeNames.Close, "xchg.close", nameof(vm.CloseCommand)),
            },
        };
        Content = new ScrollViewer { Content = content };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { vm.CloseCommand.Execute(null); e.Handled = true; } };

        vm.PickFile = async (key, patterns) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
            var current = ViewContinuation.Capture(this, () => DataContext);
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = vm.T[key], AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(vm.T["xchg.filter"]) { Patterns = patterns }],
            });
            return current() && files.Count == 1 ? files[0].TryGetLocalPath() : null;
        };
        vm.PickFolder = async key =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage) return null;
            var current = ViewContinuation.Capture(this, () => DataContext);
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = vm.T[key], AllowMultiple = false });
            return current() && folders.Count == 1 ? folders[0].TryGetLocalPath() : null;
        };
    }

    private static Button Btn(string name, string textKey, string command)
    {
        var b = new Button { Name = name, Padding = new Thickness(10, 4) };
        b.Bind(ContentProperty, new Binding("T[" + textKey + "]"));
        b.Bind(AutomationProperties.NameProperty, new Binding("T[" + textKey + "]"));
        b.Bind(Button.CommandProperty, new Binding(command));
        return b;
    }

    private static TextBlock Text(string name, Binding text, bool muted = false)
    {
        var t = new TextBlock { Name = name, TextWrapping = TextWrapping.Wrap };
        if (muted) t.Classes.Add("muted");
        t.Bind(TextBlock.TextProperty, text);
        return t;
    }

    private sealed class Same(string value) : Avalonia.Data.Converters.IValueConverter
    {
        public object? Convert(object? v, Type t, object? p, System.Globalization.CultureInfo c) => v as string == value;
        public object? ConvertBack(object? v, Type t, object? p, System.Globalization.CultureInfo c) => BindingOperations.DoNothing;
    }
}
