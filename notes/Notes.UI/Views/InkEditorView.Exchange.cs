using DuplexScanPDF.Shell.UI.Design;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Notes.UI.Views;

/// <summary>S4.6e control names (tests find the controls by these).</summary>
public static class InkExchangeNames
{
    public const string Open = "InkExchange", Panel = "InkExchangePanel", Report = "InkExchangeReport", Close = "InkExchangeClose",
        RestoreAsk = "InkRestoreAsk", RestoreYes = "InkRestoreYes", RestoreNo = "InkRestoreNo",
        SwapAsk = "InkSwapAsk", SwapYes = "InkSwapYes", SwapNo = "InkSwapNo",
        Review = "InkReview", ReviewPanel = "InkReviewPanel", ReviewSource = "InkReviewSource", ReviewInput = "InkReviewInput",
        ReviewChecked = "InkReviewChecked", ReviewSave = "InkReviewSave", ReviewQuery = "InkReviewQuery", ReviewSearch = "InkReviewSearch",
        ReviewHits = "InkReviewHits", ReviewGo = "InkReviewGo", ReviewStatus = "InkReviewStatus", ReviewClose = "InkReviewClose";

    public static readonly string[] Formats = ["tnote", "tnpack", "txt", "md", "vault"];
    public static readonly string[] Portable = ["inspect", "restore", "publish", "list", "swap"];
    public static string Format(string f) => "InkExport_" + f;
    public static string PortableAction(string a) => "InkPortable_" + a;
}

public sealed partial class InkEditorView
{
    /// <summary>匯出與備份 and 文字核對 buttons for the first tool row.</summary>
    private static IEnumerable<Control> ExchangeButtons(InkEditorViewModel vm)
    {
        var open = Btn(InkExchangeNames.Open, "ink.xchg", nameof(vm.ExchangeCommand));
        open.Bind(ToolTip.TipProperty, new Binding("T[ink.xchg.tip]"));
        yield return open;
        var review = Btn(InkExchangeNames.Review, "ink.review", nameof(vm.ReviewCommand));
        review.Bind(ToolTip.TipProperty, new Binding("T[ink.review.tip]"));
        yield return review;
    }

    private static TextBlock Wrapped(string name, Binding text, bool muted = false)
    {
        var t = new TextBlock { Name = name, TextWrapping = TextWrapping.Wrap };
        if (muted) t.Classes.Add("muted");
        t.Bind(TextBlock.TextProperty, text);
        return t;
    }

    private static Button ParamBtn(string name, string textKey, string command, string parameter, string? tipKey = null)
    {
        var b = Btn(name, textKey, command);
        b.CommandParameter = parameter;
        if (tipKey is not null) b.Bind(ToolTip.TipProperty, new Binding("T[" + tipKey + "]"));
        return b;
    }

    /// <summary>The panels: 匯出與備份 (with its two questions) and 文字核對.</summary>
    private static IEnumerable<Control> ExchangePanels(InkEditorViewModel vm)
    {
        var formats = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        foreach (string f in InkExchangeNames.Formats)
            formats.Children.Add(ParamBtn(InkExchangeNames.Format(f), "ink.xchg." + f, nameof(vm.ExportFormatCommand), f, "ink.xchg." + f + ".tip"));
        var portable = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        foreach (string a in InkExchangeNames.Portable)
            portable.Children.Add(ParamBtn(InkExchangeNames.PortableAction(a), "ink.xchg." + a, nameof(vm.PortableCommand), a));
        formats.Bind(IsEnabledProperty, new Binding(nameof(vm.ExchangeIdle)));
        portable.Bind(IsEnabledProperty, new Binding(nameof(vm.ExchangeIdle)));
        var heading = Wrapped("InkExchangeHeading", new Binding("T[ink.xchg.heading]"));
        heading[!TextBlock.FontSizeProperty] = LeafType.Of(18);
        heading.FontWeight = FontWeight.SemiBold;
        var content = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                heading,
                Wrapped("InkExchangeAbout", new Binding("T[ink.xchg.about]"), muted: true),
                Wrapped("InkExchangeExportTitle", new Binding("T[ink.xchg.export_title]")),
                formats,
                Wrapped("InkExchangePortableTitle", new Binding("T[ink.xchg.portable_title]")),
                portable,
                new ScrollViewer { MaxHeight = 220, Content = Wrapped(InkExchangeNames.Report, new Binding(nameof(vm.ExchangeReport))) },
            },
        };
        var close = Btn(InkExchangeNames.Close, "ink.xchg.close", nameof(vm.ExchangeCloseCommand));
        close.Bind(IsEnabledProperty, new Binding(nameof(vm.ExchangeIdle)));
        var panel = Ask(InkExchangeNames.Panel, content, close);
        ((Border)panel.Child!).MaxWidth = 720;
        panel.Bind(IsVisibleProperty, new Binding(nameof(vm.ExchangeOpen)));
        yield return panel;

        var restore = Ask(InkExchangeNames.RestoreAsk, Wrapped("InkRestoreText", new Binding(nameof(vm.RestoreQuestion))),
            Btn(InkExchangeNames.RestoreYes, "ink.xchg.yes", nameof(vm.RestoreYesCommand)),
            Btn(InkExchangeNames.RestoreNo, "ink.xchg.no", nameof(vm.RestoreNoCommand)));
        restore.Bind(IsVisibleProperty, new Binding(nameof(vm.AskingRestore)));
        yield return restore;
        var swap = Ask(InkExchangeNames.SwapAsk, Wrapped("InkSwapText", new Binding(nameof(vm.SwapQuestion))),
            Btn(InkExchangeNames.SwapYes, "ink.xchg.yes", nameof(vm.SwapYesCommand)),
            Btn(InkExchangeNames.SwapNo, "ink.xchg.no", nameof(vm.SwapNoCommand)));
        swap.Bind(IsVisibleProperty, new Binding(nameof(vm.AskingSwap)));
        yield return swap;

        // 文字核對
        var source = new ComboBox { Name = InkExchangeNames.ReviewSource, HorizontalAlignment = HorizontalAlignment.Stretch };
        source.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.ReviewChoices)));
        source.Bind(SelectingItemsControl.SelectedIndexProperty, new Binding(nameof(vm.ReviewChoice)) { Mode = BindingMode.TwoWay });
        RestoreSelectionOnRelabel(vm, source, () => vm.ReviewChoice);
        var input = new TextBox { Name = InkExchangeNames.ReviewInput, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120, MaxHeight = 220 };
        input.Bind(TextBox.TextProperty, new Binding(nameof(vm.ReviewInput)) { Mode = BindingMode.TwoWay });
        input.Bind(AutomationProperties.NameProperty, new Binding("T[ink.review.heading]"));
        var check = new CheckBox { Name = InkExchangeNames.ReviewChecked, VerticalAlignment = VerticalAlignment.Center };
        check.Bind(ContentProperty, new Binding("T[ink.review.checked]"));
        check.Bind(ToggleButtonChecked, new Binding(nameof(vm.ReviewChecked)) { Mode = BindingMode.TwoWay });
        var query = new TextBox { Name = InkExchangeNames.ReviewQuery, Width = 260 };
        query.Bind(TextBox.TextProperty, new Binding(nameof(vm.ReviewQuery)) { Mode = BindingMode.TwoWay });
        query.Bind(AutomationProperties.NameProperty, new Binding("T[ink.review.search]"));
        query.KeyDown += (_, e) => { if (e.Key == Key.Enter) { vm.ReviewSearchCommand.Execute(null); e.Handled = true; } };
        var hits = new ListBox { Name = InkExchangeNames.ReviewHits, MaxHeight = 160 };
        hits.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.ReviewHits)));
        hits.Bind(SelectingItemsControl.SelectedIndexProperty, new Binding(nameof(vm.ReviewHit)) { Mode = BindingMode.TwoWay });
        RestoreSelectionOnRelabel(vm, hits, () => vm.ReviewHit);
        hits.DoubleTapped += (_, _) => vm.ReviewGoCommand.Execute(null);
        var reviewHeading = Wrapped("InkReviewHeading", new Binding("T[ink.review.heading]"));
        reviewHeading[!TextBlock.FontSizeProperty] = LeafType.Of(18);
        reviewHeading.FontWeight = FontWeight.SemiBold;
        var reviewContent = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                reviewHeading,
                Wrapped("InkReviewAbout", new Binding("T[ink.review.about]"), muted: true),
                source, input,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { check, Btn(InkExchangeNames.ReviewSave, "ink.review.save", nameof(vm.ReviewSaveCommand)) } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { query, Btn(InkExchangeNames.ReviewSearch, "ink.review.search", nameof(vm.ReviewSearchCommand)) } },
                Wrapped(InkExchangeNames.ReviewStatus, new Binding(nameof(vm.ReviewStatus)), muted: true),
                hits,
            },
        };
        var review = Ask(InkExchangeNames.ReviewPanel, reviewContent,
            Btn(InkExchangeNames.ReviewGo, "ink.review.go", nameof(vm.ReviewGoCommand)),
            Btn(InkExchangeNames.ReviewClose, "ink.xchg.close", nameof(vm.ReviewCloseCommand)));
        ((Border)review.Child!).MaxWidth = 700;
        review.Bind(IsVisibleProperty, new Binding(nameof(vm.ReviewOpen)));
        yield return review;
    }

    private static readonly AvaloniaProperty ToggleButtonChecked = ToggleButton.IsCheckedProperty;

    /// <summary>The pickers 匯出與備份 uses.</summary>
    private void ExchangePickers(InkEditorViewModel vm)
    {
        vm.PickSaveFile = async (name, ext) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
            var current = ViewContinuation.Capture(this, () => vm.Entry);
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = name, DefaultExtension = ext, ShowOverwritePrompt = false,
                FileTypeChoices = [new FilePickerFileType(vm.Words("ink.xchg.filter", ext)) { Patterns = ["*" + ext] }],
            });
            return current() && file is not null ? file.TryGetLocalPath() : null;
        };
        vm.PickFolder = async key =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage) return null;
            var current = ViewContinuation.Capture(this, () => vm.Entry);
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = vm.Words(key), AllowMultiple = false });
            return current() && folders.Count == 1 ? folders[0].TryGetLocalPath() : null;
        };
        vm.PickPackage = async () =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
            var current = ViewContinuation.Capture(this, () => vm.Entry);
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = vm.Words("ink.xchg.pick_package"), AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("test_notes Portable (*.tnpack)") { Patterns = ["*.tnpack"] }],
            });
            return current() && files.Count == 1 ? files[0].TryGetLocalPath() : null;
        };
    }
}
