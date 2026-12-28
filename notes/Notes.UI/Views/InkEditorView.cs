using DuplexScanPDF.Shell.UI.Design;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Notes.UI.Views;

/// <summary>S4.6a control names (tests find the controls by these).</summary>
public static class InkNames
{
    public const string View = "InkEditor", Canvas = "InkPageCanvas", Done = "InkDone", Prev = "InkPrev", Next = "InkNext", PageText = "InkPageText",
        Undo = "InkUndo", Redo = "InkRedo", Save = "InkSave", Status = "InkStatus", Message = "InkMessage", Problem = "InkProblem", Help = "InkHelp",
        EraseWhole = "InkEraseWhole", ErasePoint = "InkErasePoint", Width = "InkWidth", Opacity = "InkOpacity", EraserSize = "InkEraserSize",
        Zoom = "InkZoom", ZoomText = "InkZoomText", Leave = "InkLeave", LeaveSave = "InkLeaveSave", LeaveDiscard = "InkLeaveDiscard", LeaveCancel = "InkLeaveCancel",
        Select = "InkSelect", Delete = "InkDelete", Copy = "InkCopy", Paste = "InkPaste", RotateLeft = "InkRotateLeft", RotateRight = "InkRotateRight",
        Group = "InkGroup", Ungroup = "InkUngroup", Snap = "InkSnap", SelectionBar = "InkSelectionBar",
        Pages = "InkPages", PageList = "InkPageList", AddPage = "InkAddPage", DuplicatePage = "InkDuplicatePage", DeletePage = "InkDeletePage",
        MoveUp = "InkMoveUp", MoveDown = "InkMoveDown", Rename = "InkRename", Paper = "InkPaper",
        DeleteAsk = "InkDeleteAsk", DeleteYes = "InkDeleteYes", DeleteNo = "InkDeleteNo", RenameAsk = "InkRenameAsk", RenameBox = "InkRenameBox",
        RenameOk = "InkRenameOk", RenameCancel = "InkRenameCancel",
        Calibrate = "InkCalibrate", ShapeMode = "InkShapeMode", AddText = "InkAddText", AddPicture = "InkAddPicture", Type = "InkType",
        PdfText = "InkPdfText", PdfHighlighter = "InkPdfHighlighter", ExportPdf = "InkExportPdf", ExportAsk = "InkExportAsk",
        ExportNative = "InkExportNative", ExportCompatible = "InkExportCompatible", ExportCancel = "InkExportCancel";

    public static string Style(string style) => "InkStyle_" + style;
    public static string Color(string key) => "InkColor_" + key;
}

/// <summary>S4.6a + S4.6b1 + S4.6b2: 編輯手寫 (D207 A), shown over the note page. Tool rows like test_notes' toolbar (wrapping at
/// 1024 wide; the selection row shows with 統一框選), the help line, 頁面管理 on the left (like test_notes' page column),
/// the page in a scroll viewer, and the questions (leave without saving, delete the page, the page's name). S4.6b2:
/// 長按圖形校準 and the shape mode next to the erasers (as in test_notes), 文字框 ＋, 圖片 ＋ and 頁面打字.</summary>
public sealed partial class InkEditorView : UserControl
{
    public InkEditorView(InkEditorViewModel vm)
    {
        Name = InkNames.View;
        DataContext = vm;
        this[!BackgroundProperty] = new DynamicResourceExtension("NcPage");
        Focusable = true;

        var bar1 = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        bar1.Children.Add(Btn(InkNames.Done, "ink.done", nameof(vm.DoneCommand)));
        bar1.Children.Add(Btn(InkNames.Prev, "ink.prev", nameof(vm.PrevCommand)));
        bar1.Children.Add(Label(InkNames.PageText, nameof(vm.PageText)));
        bar1.Children.Add(Btn(InkNames.Next, "ink.next", nameof(vm.NextCommand)));
        bar1.Children.Add(Gap());
        bar1.Children.Add(Btn(InkNames.Undo, "ink.undo", nameof(vm.UndoCommand)));
        bar1.Children.Add(Btn(InkNames.Redo, "ink.redo", nameof(vm.RedoCommand)));
        var save = Btn(InkNames.Save, "ink.save", nameof(vm.SaveCommand));
        save.Classes.Add("primary");
        bar1.Children.Add(save);
        bar1.Children.Add(Label(InkNames.Status, nameof(vm.Status), muted: true));
        bar1.Children.Add(Gap());
        var addText = Btn(InkNames.AddText, "ink.text.add", nameof(vm.AddTextBoxCommand));
        addText.Bind(ToolTip.TipProperty, new Binding("T[ink.text.add.tip]"));
        bar1.Children.Add(addText);
        var addPicture = Btn(InkNames.AddPicture, "ink.picture.add", nameof(vm.AddPictureCommand));
        addPicture.Bind(ToolTip.TipProperty, new Binding("T[ink.picture.add.tip]"));
        bar1.Children.Add(addPicture);
        var pdfText = Btn(InkNames.PdfText, "ink.pdf.text", nameof(vm.AddPdfTextCommand));
        pdfText.Bind(ToolTip.TipProperty, new Binding("T[ink.pdf.text.tip]"));
        bar1.Children.Add(pdfText);
        var pdfHighlighter = Btn(InkNames.PdfHighlighter, "ink.pdf.highlighter", nameof(vm.PdfHighlighterCommand));
        pdfHighlighter.Bind(ToolTip.TipProperty, new Binding("T[ink.pdf.highlighter.tip]"));
        bar1.Children.Add(pdfHighlighter);
        var exportPdf = Btn(InkNames.ExportPdf, "ink.export", nameof(vm.ExportPdfCommand));
        exportPdf.Bind(ToolTip.TipProperty, new Binding("T[ink.export.tip]"));
        bar1.Children.Add(exportPdf);
        foreach (var b in ExchangeButtons(vm)) bar1.Children.Add(b);
        bar1.Children.Add(Gap());
        foreach (var b in AudioButtons(vm)) bar1.Children.Add(b);
        var type = Toggle(InkNames.Type, "ink.type", vm.ToolCommand, "type");
        type.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(vm.IsTyping)) { Mode = BindingMode.OneWay });
        type.Bind(ToolTip.TipProperty, new Binding("T[ink.type.tip]"));
        type.Bind(IsEnabledProperty, new Binding(nameof(vm.IsReady)));
        bar1.Children.Add(type);

        var bar2 = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        foreach (string style in TestNotes.DocumentCore.PenPresets.Styles)
        {
            var b = Toggle(InkNames.Style(style), "ink.style." + style, vm.StyleCommand, style);
            b.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(vm.Style)) { Converter = new SameText(style), Mode = BindingMode.OneWay });
            b.Bind(IsEnabledProperty, new Binding(nameof(vm.IsReady)));
            bar2.Children.Add(b);
        }
        foreach (var (key, hex) in InkEditorViewModel.Colors)
        {
            var swatch = new Button
            {
                Name = InkNames.Color(key), Width = 26, Height = 26, Padding = new Thickness(0), CornerRadius = new CornerRadius(13),
                Background = new SolidColorBrush(Color.Parse(hex)), Command = vm.ColorCommand, CommandParameter = hex, BorderThickness = new Thickness(2),
            };
            swatch.Bind(Button.BorderBrushProperty, new Binding(nameof(vm.Color)) { Converter = new Ring(hex), Mode = BindingMode.OneWay });
            swatch.Bind(AutomationProperties.NameProperty, new Binding("T[ink.color." + key + "]"));
            swatch.Bind(ToolTip.TipProperty, new Binding("T[ink.color." + key + "]"));
            bar2.Children.Add(swatch);
        }
        bar2.Children.Add(SliderBox(InkNames.Width, "ink.width", nameof(vm.Width), InkEditorViewModel.MinWidth, InkEditorViewModel.MaxWidth, .2));
        bar2.Children.Add(SliderBox(InkNames.Opacity, "ink.opacity", nameof(vm.OpacityPercent), 10, 100, 1));
        bar2.Children.Add(Gap());
        var whole = Toggle(InkNames.EraseWhole, "ink.erase.whole", vm.ToolCommand, "erase");
        whole.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(vm.IsEraseWhole)) { Mode = BindingMode.OneWay });
        bar2.Children.Add(whole);
        var point = Toggle(InkNames.ErasePoint, "ink.erase.point", vm.ToolCommand, "erase_point");
        point.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(vm.IsErasePoint)) { Mode = BindingMode.OneWay });
        point.Bind(ToolTip.TipProperty, new Binding("T[ink.erase.point.tip]"));
        bar2.Children.Add(point);
        bar2.Children.Add(SliderBox(InkNames.EraserSize, "ink.eraser_size", nameof(vm.EraserSize), InkEditorViewModel.MinEraser, InkEditorViewModel.MaxEraser, 1));
        var calibrate = new CheckBox { Name = InkNames.Calibrate, VerticalAlignment = VerticalAlignment.Center };
        calibrate.Bind(ContentProperty, new Binding("T[ink.shape.calibrate]"));
        calibrate.Bind(AutomationProperties.NameProperty, new Binding("T[ink.shape.calibrate]"));
        calibrate.Bind(ToolTip.TipProperty, new Binding("T[ink.shape.calibrate.tip]"));
        calibrate.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(vm.Calibrate)) { Mode = BindingMode.TwoWay });
        bar2.Children.Add(calibrate);
        var mode = new ComboBox { Name = InkNames.ShapeMode, MinWidth = 93, VerticalAlignment = VerticalAlignment.Center };
        mode.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.ShapeModeNames)));
        mode.Bind(SelectingItemsControl.SelectedIndexProperty, new Binding(nameof(vm.ShapeModeIndex)) { Mode = BindingMode.TwoWay });
        RestoreSelectionOnRelabel(vm, mode, () => vm.ShapeModeIndex);
        mode.Bind(AutomationProperties.NameProperty, new Binding("T[ink.shape.mode]"));
        mode.Bind(ToolTip.TipProperty, new Binding("T[ink.shape.mode.tip]"));
        bar2.Children.Add(mode);
        bar2.Children.Add(Gap());
        var select = Toggle(InkNames.Select, "ink.select", vm.ToolCommand, "select");
        select.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(vm.IsSelect)) { Mode = BindingMode.OneWay });
        select.Bind(ToolTip.TipProperty, new Binding("T[ink.select.tip]"));
        bar2.Children.Add(select);
        bar2.Children.Add(Gap());
        bar2.Children.Add(SliderBox(InkNames.Zoom, "ink.zoom", nameof(vm.Zoom), InkEditorViewModel.MinZoom, InkEditorViewModel.MaxZoom, .05));
        bar2.Children.Add(Label(InkNames.ZoomText, nameof(vm.ZoomText), muted: true));

        var bar3 = new WrapPanel { Name = InkNames.SelectionBar, Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        bar3.Bind(IsVisibleProperty, new Binding(nameof(vm.IsSelect)));
        bar3.Children.Add(Btn(InkNames.Delete, "ink.sel.delete", nameof(vm.DeleteCommand)));
        bar3.Children.Add(Btn(InkNames.Copy, "ink.sel.copy", nameof(vm.CopyCommand)));
        bar3.Children.Add(Btn(InkNames.Paste, "ink.sel.paste", nameof(vm.PasteCommand)));
        var left = Btn(InkNames.RotateLeft, "ink.sel.rotate_left", nameof(vm.RotateLeftCommand));
        left.Bind(ToolTip.TipProperty, new Binding("T[ink.sel.rotate.tip]"));
        bar3.Children.Add(left);
        var right = Btn(InkNames.RotateRight, "ink.sel.rotate_right", nameof(vm.RotateRightCommand));
        right.Bind(ToolTip.TipProperty, new Binding("T[ink.sel.rotate.tip]"));
        bar3.Children.Add(right);
        bar3.Children.Add(Gap());
        var group = Btn(InkNames.Group, "ink.sel.group", nameof(vm.GroupCommand));
        group.Bind(ToolTip.TipProperty, new Binding("T[ink.sel.group.tip]"));
        bar3.Children.Add(group);
        bar3.Children.Add(Btn(InkNames.Ungroup, "ink.sel.ungroup", nameof(vm.UngroupCommand)));
        var snap = new CheckBox { Name = InkNames.Snap, VerticalAlignment = VerticalAlignment.Center };
        snap.Bind(ContentProperty, new Binding("T[ink.sel.snap]"));
        snap.Bind(AutomationProperties.NameProperty, new Binding("T[ink.sel.snap]"));
        snap.Bind(ToolTip.TipProperty, new Binding("T[ink.sel.snap.tip]"));
        snap.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(vm.Snap)) { Mode = BindingMode.TwoWay });
        bar3.Children.Add(snap);

        var help = Label(InkNames.Help, nameof(vm.HelpText), muted: true);
        var message = Label(InkNames.Message, nameof(vm.Message));
        message.TextWrapping = TextWrapping.Wrap;
        message.Bind(IsVisibleProperty, new Binding(nameof(vm.HasMessage)));
        message[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("NcAccent");
        var problem = Label(InkNames.Problem, nameof(vm.Problem));
        problem.TextWrapping = TextWrapping.Wrap;
        problem.Bind(IsVisibleProperty, new Binding(nameof(vm.HasProblem)));
        problem[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("NcWarn");
        var loading = new ProgressBar { IsIndeterminate = true, Width = 120, HorizontalAlignment = HorizontalAlignment.Left };
        loading.Bind(IsVisibleProperty, new Binding(nameof(vm.Loading)));

        var canvas = new InkPageCanvas { Name = InkNames.Canvas, Editor = vm, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12) };
        var scroll = new ScrollViewer
        {
            Content = canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        scroll[!BackgroundProperty] = new DynamicResourceExtension("NcBar");

        var top = new StackPanel { Spacing = 6, Margin = new Thickness(14, 8, 14, 6), Children = { bar1, bar2, bar3, help, message, problem, RecordLine(vm), loading } };
        var pages = PagePanel(vm);
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*") };
        body.Children.Add(pages);
        Grid.SetColumn(scroll, 1);
        body.Children.Add(scroll);
        var dock = TimelineDock(vm);
        var grid = new EditorLayout(top, dock) { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        grid.Children.Add(top);
        Grid.SetRow(body, 1);
        grid.Children.Add(body);
        Grid.SetRow(dock, 2);
        grid.Children.Add(dock);

        var ask = new Border
        {
            Name = InkNames.Leave, Padding = new Thickness(16), CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), MaxWidth = 460,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    Label("InkLeaveText", nameof(vm.LeaveQuestion)),
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { Btn(InkNames.LeaveSave, "ink.leave.save", nameof(vm.LeaveSaveCommand)), Btn(InkNames.LeaveDiscard, "ink.leave.discard", nameof(vm.LeaveDiscardCommand)), Btn(InkNames.LeaveCancel, "ink.leave.cancel", nameof(vm.LeaveCancelCommand)) },
                    },
                },
            },
        };
        ask[!Border.BackgroundProperty] = new DynamicResourceExtension("NcCard");
        ask[!Border.BorderBrushProperty] = new DynamicResourceExtension("NcBorder");
        var shade = new Border { Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)), Child = ask };
        Grid.SetRowSpan(shade, 3);
        shade.Bind(IsVisibleProperty, new Binding(nameof(vm.AskingToLeave)));
        grid.Children.Add(shade);

        var deleteAsk = Ask(InkNames.DeleteAsk, Label("InkDeleteText", nameof(vm.DeletePageQuestion)),
            Btn(InkNames.DeleteYes, "ink.pages.delete.yes", nameof(vm.DeletePageYesCommand)), Btn(InkNames.DeleteNo, "ink.leave.cancel", nameof(vm.DeletePageNoCommand)));
        deleteAsk.Bind(IsVisibleProperty, new Binding(nameof(vm.AskingDeletePage)));
        grid.Children.Add(deleteAsk);
        var renameBox = new TextBox { Name = InkNames.RenameBox, MaxLength = 80, Width = 300 };
        renameBox.Bind(TextBox.TextProperty, new Binding(nameof(vm.RenameText)) { Mode = BindingMode.TwoWay });
        renameBox.Bind(AutomationProperties.NameProperty, new Binding(nameof(vm.RenamePrompt)));
        var renameAsk = Ask(InkNames.RenameAsk, new StackPanel { Spacing = 6, Children = { Label("InkRenameText", nameof(vm.RenamePrompt)), renameBox } },
            Btn(InkNames.RenameOk, "ink.pages.rename.ok", nameof(vm.RenameOkCommand)), Btn(InkNames.RenameCancel, "ink.leave.cancel", nameof(vm.RenameCancelCommand)));
        renameAsk.Bind(IsVisibleProperty, new Binding(nameof(vm.Renaming)));
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Renaming) && vm.Renaming) Avalonia.Threading.Dispatcher.UIThread.Post(() => { renameBox.Focus(); renameBox.SelectAll(); });
        };
        renameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { vm.RenameOkCommand.Execute(null); e.Handled = true; }
        };
        grid.Children.Add(renameAsk);
        var exportText = new TextBlock { Name = "InkExportText", TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
        exportText.Bind(TextBlock.TextProperty, new Binding("T[ink.export.question]"));
        var exportAsk = Ask(InkNames.ExportAsk, exportText,
            Btn(InkNames.ExportNative, "ink.export.native", nameof(vm.ExportNativeCommand)),
            Btn(InkNames.ExportCompatible, "ink.export.compatible", nameof(vm.ExportCompatibleCommand)),
            Btn(InkNames.ExportCancel, "ink.leave.cancel", nameof(vm.ExportCancelCommand)));
        exportAsk.Bind(IsVisibleProperty, new Binding(nameof(vm.AskingExport)));
        grid.Children.Add(exportAsk);
        foreach (var p in ExchangePanels(vm)) grid.Children.Add(p);
        grid.Children.Add(ConsentAsk(vm));
        foreach (var p in SessionPanels(vm)) grid.Children.Add(p);
        Content = grid;
        ExchangePickers(vm);
        SessionPickers(vm);
        _canvas = canvas;
        vm.PickPicture = async () =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
            var current = ViewContinuation.Capture(this, () => (vm.Entry, vm.PageIndex));
            var files = await storage.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                AllowMultiple = false,
                FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType(vm.Words("ink.picture.filter")) { Patterns = ["*.png", "*.jpg", "*.jpeg"] }],
            });
            return current() && files.Count == 1 ? Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(files[0]) : null;
        };

        vm.PickPdfTarget = async (name, native) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
            var current = ViewContinuation.Capture(this, () => vm.Entry);
            var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                SuggestedFileName = name, DefaultExtension = ".pdf", ShowOverwritePrompt = false,
                Title = vm.Words(native ? "ink.export.native_title" : "ink.export.compatible_title"),
                FileTypeChoices = [new Avalonia.Platform.Storage.FilePickerFileType(vm.Words("ink.export.filter")) { Patterns = ["*.pdf"] }],
            });
            return current() && file is not null ? Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(file) : null;
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                RelayCommand? dismiss = vm.AskingRecordConsent ? vm.RecordConsentNoCommand
                    : vm.AskingSessions ? vm.SessionsNoCommand
                    : vm.SessionsOpen ? vm.SessionsCloseCommand
                    : vm.AskingRestore ? vm.RestoreNoCommand
                    : vm.AskingSwap ? vm.SwapNoCommand
                    : vm.ReviewOpen ? vm.ReviewCloseCommand
                    : vm.ExchangeOpen ? vm.ExchangeCloseCommand
                    : vm.AskingToLeave ? vm.LeaveCancelCommand
                    : vm.Renaming ? vm.RenameCancelCommand
                    : vm.AskingDeletePage ? vm.DeletePageNoCommand
                    : vm.AskingExport ? vm.ExportCancelCommand
                    : null;
                if (dismiss is not null)
                {
                    dismiss.Execute(null);
                    e.Handled = true;
                    return;
                }
            }
            if (e.Source is TextBox { Name: InkPageCanvas.TextEditorName or InkPageCanvas.FlowEditorName } editorBox)
            {
                // the editors on the page: Esc leaves them, undo and redo are the editor's (test_notes keeps one journal)
                if (e.Key == Key.Escape)
                {
                    if (editorBox.Name == InkPageCanvas.FlowEditorName) vm.Tool = "pen"; else vm.EndTextEdit();
                    Focus();
                    e.Handled = true;
                }
                else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Z) { vm.UndoCommand.Execute(null); e.Handled = true; }
                else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Y) { vm.RedoCommand.Execute(null); e.Handled = true; }
                else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.S) { vm.SaveCommand.Execute(null); e.Handled = true; }
                return;
            }
            if (vm.ExchangeOpen || vm.ReviewOpen) return;   // the panels' own text boxes and keys
            if (e.Source is TextBox) return;
            if (e.Key == Key.Escape && _canvas.CancelDrag()) { e.Handled = true; return; }
            if (e.Key == Key.Delete && vm.IsSelect) { vm.DeleteCommand.Execute(null); e.Handled = true; return; }
            if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.C && vm.IsSelect) { vm.CopyCommand.Execute(null); e.Handled = true; return; }
            if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.V) { vm.PasteCommand.Execute(null); e.Handled = true; return; }
            if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Z) { vm.UndoCommand.Execute(null); e.Handled = true; }
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Y) { vm.RedoCommand.Execute(null); e.Handled = true; }
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.S) { vm.SaveCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.Escape) { vm.DoneCommand.Execute(null); e.Handled = true; }
        };
    }

    private readonly InkPageCanvas _canvas;

    // Replacing localized items can clear Avalonia's selection even when the model's index did not change.
    private static void RestoreSelectionOnRelabel(InkEditorViewModel vm, SelectingItemsControl control, Func<int> selectedIndex) =>
        vm.LanguageRelabeled += () => control.SetCurrentValue(SelectingItemsControl.SelectedIndexProperty, selectedIndex());

    /// <summary>頁面管理 (test_notes' page column): add, duplicate, delete, up, down, rename, paper; the list shows the
    /// page being edited and dragging a row moves that page (PageList_Drop's index rule).</summary>
    private static Control PagePanel(InkEditorViewModel vm)
    {
        var title = new TextBlock { FontWeight = FontWeight.Bold, Margin = new Thickness(2, 0, 0, 4) };
        title.Bind(TextBlock.TextProperty, new Binding("T[ink.pages]"));
        var add = Btn(InkNames.AddPage, "ink.pages.add", nameof(vm.AddPageCommand));
        add.Classes.Add("primary");
        add.HorizontalAlignment = HorizontalAlignment.Stretch;
        var two = new UniformGrid { Columns = 2 };
        foreach (var b in new[]
                 {
                     Btn(InkNames.DuplicatePage, "ink.pages.duplicate", nameof(vm.DuplicatePageCommand)), Btn(InkNames.DeletePage, "ink.pages.delete", nameof(vm.DeletePageCommand)),
                     Btn(InkNames.MoveUp, "ink.pages.up", nameof(vm.MoveUpCommand)), Btn(InkNames.MoveDown, "ink.pages.down", nameof(vm.MoveDownCommand)),
                 })
        {
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.Margin = new Thickness(0, 2, 2, 2);
            b.Padding = new Thickness(4, 4);
            two.Children.Add(b);
        }
        var rename = Btn(InkNames.Rename, "ink.pages.rename", nameof(vm.RenameCommand));
        rename.HorizontalAlignment = HorizontalAlignment.Stretch;
        var paperLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } };
        paperLabel.Bind(TextBlock.TextProperty, new Binding("T[ink.paper]"));
        var paper = new ComboBox { Name = InkNames.Paper, MinWidth = 90 };
        paper.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.PaperNames)));
        paper.Bind(SelectingItemsControl.SelectedIndexProperty, new Binding(nameof(vm.Paper)) { Mode = BindingMode.TwoWay });
        RestoreSelectionOnRelabel(vm, paper, () => vm.Paper);
        paper.Bind(AutomationProperties.NameProperty, new Binding("T[ink.paper]"));
        paper.Bind(ToolTip.TipProperty, new Binding("T[ink.paper.tip]"));
        paper.Bind(IsEnabledProperty, new Binding(nameof(vm.IsReady)));
        var paperRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { paperLabel, paper } };

        var list = new ListBox { Name = InkNames.PageList };
        list.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.Pages)));
        list.Bind(SelectingItemsControl.SelectedIndexProperty, new Binding(nameof(vm.SelectedPageIndex)) { Mode = BindingMode.TwoWay });
        RestoreSelectionOnRelabel(vm, list, () => vm.SelectedPageIndex);
        list.Bind(AutomationProperties.NameProperty, new Binding("T[ink.pages]"));
        // the list drops its highlighted row when its rows are replaced, and the binding does not send the same page
        // index again: put the row back whenever the page or the rows change
        void ShowRow()
        {
            if (vm.SelectedPageIndex < list.ItemCount && list.SelectedIndex != vm.SelectedPageIndex) list.SelectedIndex = vm.SelectedPageIndex;
        }
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.SelectedPageIndex)) ShowRow(); };
        vm.Pages.CollectionChanged += (_, _) => ShowRow();
        list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<InkPageItem>((item, _) =>
            new TextBlock { Text = item?.Text ?? "", TextTrimming = TextTrimming.CharacterEllipsis, Padding = new Thickness(2, 3) });
        int? dragFrom = null;
        Point dragStart = default;
        list.AddHandler(PointerPressedEvent, (_, e) =>
        {
            dragFrom = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is InkPageItem it ? it.Index : null;
            dragStart = e.GetPosition(list);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        list.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (dragFrom is not int from) return;
            dragFrom = null;
            var pos = e.GetPosition(list);
            if (Math.Abs(pos.Y - dragStart.Y) < 6) return;
            vm.MovePage(from, DropIndex(list, pos, from, vm.PageCount));
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(11), Classes = { "muted" } };
        hint.Bind(TextBlock.TextProperty, new Binding("T[ink.pages.hint]"));

        var head = new StackPanel { Spacing = 4, Children = { title, add, two, rename, paperRow } };
        var dock = new DockPanel { Margin = new Thickness(10, 8, 6, 8) };
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(hint, Dock.Bottom);
        dock.Children.Add(head);
        dock.Children.Add(hint);
        dock.Children.Add(list);
        var panel = new Border { Name = InkNames.Pages, Child = dock };
        panel[!Border.BackgroundProperty] = new DynamicResourceExtension("NcCard");
        return panel;
    }

    /// <summary>test_notes PageList_Drop: dropped on the lower half of a row goes after it, on the upper half before
    /// it; below the rows goes last.</summary>
    internal static int DropIndex(ListBox list, Point pos, int from, int count)
    {
        foreach (var row in list.GetVisualDescendants().OfType<ListBoxItem>())
        {
            if (row.Bounds.Height <= 0 || row.DataContext is not InkPageItem target || row.TranslatePoint(new Point(0, 0), list) is not { } o) continue;
            if (pos.Y < o.Y || pos.Y >= o.Y + row.Bounds.Height) continue;
            bool after = pos.Y - o.Y > row.Bounds.Height / 2;
            int to = from < target.Index ? target.Index - (after ? 0 : 1) : target.Index + (after ? 1 : 0);
            return Math.Clamp(to, 0, count - 1);
        }
        return count - 1;
    }

    /// <summary>A question box over the editor (like the leave question).</summary>
    private static Border Ask(string name, Control content, params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var b in buttons) row.Children.Add(b);
        if (content is TextBlock tb) tb.TextWrapping = TextWrapping.Wrap;
        var box = new Border
        {
            Name = name + "Box", Padding = new Thickness(16), CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), MaxWidth = 460,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Spacing = 10, Children = { content, row } },
        };
        box[!Border.BackgroundProperty] = new DynamicResourceExtension("NcCard");
        box[!Border.BorderBrushProperty] = new DynamicResourceExtension("NcBorder");
        var shade = new Border { Name = name, Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)), Child = box };
        Grid.SetRowSpan(shade, 3);
        return shade;
    }

    private static Button Btn(string name, string textKey, string command)
    {
        var b = new Button { Name = name, Padding = new Thickness(10, 4) };
        b.Bind(ContentProperty, new Binding("T[" + textKey + "]"));
        b.Bind(AutomationProperties.NameProperty, new Binding("T[" + textKey + "]"));
        b.Bind(Button.CommandProperty, new Binding(command));
        return b;
    }

    private static ToggleButton Toggle(string name, string textKey, System.Windows.Input.ICommand command, string parameter)
    {
        var b = new ToggleButton { Name = name, Padding = new Thickness(10, 4), Command = command, CommandParameter = parameter };
        b.Bind(ContentProperty, new Binding("T[" + textKey + "]"));
        b.Bind(AutomationProperties.NameProperty, new Binding("T[" + textKey + "]"));
        return b;
    }

    private static TextBlock Label(string name, string path, bool muted = false)
    {
        var t = new TextBlock { Name = name, VerticalAlignment = VerticalAlignment.Center };
        if (muted) t.Classes.Add("muted");
        t.Bind(TextBlock.TextProperty, new Binding(path));
        return t;
    }

    private static Control SliderBox(string name, string textKey, string path, double min, double max, double step)
    {
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } };
        label.Bind(TextBlock.TextProperty, new Binding("T[" + textKey + "]"));
        var slider = new Slider { Name = name, Minimum = min, Maximum = max, SmallChange = step, LargeChange = step * 5, Width = 90, VerticalAlignment = VerticalAlignment.Center };
        slider.Bind(RangeBase.ValueProperty, new Binding(path) { Mode = BindingMode.TwoWay });
        slider.Bind(AutomationProperties.NameProperty, new Binding("T[" + textKey + "]"));
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { label, slider } };
    }

    private static Control Gap() => new Border { Width = 1, Height = 22, Margin = new Thickness(4, 0), Background = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)) };

    private sealed class SameText(string value) : Avalonia.Data.Converters.IValueConverter
    {
        public object? Convert(object? v, Type t, object? p, System.Globalization.CultureInfo c) => v as string == value;
        public object? ConvertBack(object? v, Type t, object? p, System.Globalization.CultureInfo c) => BindingOperations.DoNothing;
    }

    private sealed class Ring(string hex) : Avalonia.Data.Converters.IValueConverter
    {
        public object? Convert(object? v, Type t, object? p, System.Globalization.CultureInfo c) =>
            string.Equals(v as string, hex, StringComparison.OrdinalIgnoreCase) ? Brushes.Black : Brushes.Transparent;
        public object? ConvertBack(object? v, Type t, object? p, System.Globalization.CultureInfo c) => BindingOperations.DoNothing;
    }
}
