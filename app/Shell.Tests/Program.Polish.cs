using System.Diagnostics;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Components;
using DuplexScanPDF.Shell.UI.Edit;
using DuplexScanPDF.Shell.UI.Records;
using DuplexScanPDF.Shell.UI.Repair;
using DuplexScanPDF.Shell.UI.Sync;
using DuplexScanPDF.Shell.UI.Translate;
using DuplexScanPDF.Shell.UI.Workspace;
using DuplexScanPDF.Translate;
using InputKey = Avalonia.Input.Key;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static void T190Accessibility()
    {
        var failures = new SortedSet<string>(StringComparer.Ordinal);
        var covered = new SortedSet<string>(StringComparer.Ordinal);
        var contextMenuChecks = new Dictionary<string, object>();
        var sameAction = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [EditPage.Names.TextCloseIcon] = "EditTextCancel",
            [PdfToolsPanel.Names.CloseIcon] = PdfToolsPanel.Names.Close,
            [SignPanel.Names.CloseIcon] = SignPanel.Names.Close,
            [SignatureListPanel.Names.CloseIcon] = SignatureListPanel.Names.Close,
            [TrustRootsPanel.Names.CloseIcon] = TrustRootsPanel.Names.Close,
        };

        foreach (string language in new[] { ShellText.Zh, ShellText.En })
        foreach (var (width, height) in new[] { (1024, 768), (1280, 820) })
        {
            string notesRoot = NewDir("t190-notes");
            SaveNote(notesRoot, "Polish", "Synthetic page");
            var (window, vm, view) = Open(Services(NotesEnv([notesRoot], out _), NewDir("t190-shell")));
            string context = $"{language} {width}x{height}";
            try
            {
                window.Width = width;
                window.Height = height;
                vm.Prefs.Animations = ShellSettings.AnimationsOff;
                vm.SetLanguage(language);

                void Inspect(Control root, string scene)
                {
                    covered.Add(scene);
                    var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var control in root.GetVisualDescendants().OfType<Control>().Prepend(root))
                    {
                        if (!control.IsEffectivelyVisible) continue;
                        if (control is not (Button or MenuItem or TextBox or SelectingItemsControl or Slider or NumericUpDown
                            or PageCanvas or CanvasSurface or GraphSurface))
                            continue;
                        if (control.TemplatedParent is Control) continue;
                        var peer = ControlAutomationPeer.CreatePeerForElement(control);
                        if (peer?.GetName() is { } name && !string.IsNullOrWhiteSpace(name))
                        {
                            // The header icon and footer button may invoke the same close action.
                            if (control.Name is { } element)
                            {
                                string action = sameAction.GetValueOrDefault(element, element);
                                if (named.TryGetValue(name, out string? existing) && existing != action)
                                    failures.Add($"{scene}: duplicate name {name} for {existing} and {action} ({context})");
                                named.TryAdd(name, action);
                            }
                            continue;
                        }
                        string parent = control.GetVisualAncestors().OfType<Control>()
                            .FirstOrDefault(c => !string.IsNullOrEmpty(c.Name))?.Name ?? root.GetType().Name;
                        failures.Add($"{scene}: name {control.Name ?? control.GetType().Name} under {parent} ({context})");
                    }
                }

                void Escape(Window target) =>
                    target.KeyPress(Avalonia.Input.Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);

                void Popups(Control root, string scene)
                {
                    foreach (var button in root.GetVisualDescendants().OfType<Button>()
                                 .Where(b => b.IsEffectivelyVisible && b.Flyout is not null).ToArray())
                    {
                        var flyout = button.Flyout!;
                        button.BringIntoView();
                        Pump(() => true);
                        button.Focus();
                        flyout.ShowAt(button);
                        Pump(() => true);
                        string id = $"{scene}/{button.Name ?? button.GetType().Name}";
                        var child = flyout switch
                        {
                            MenuFlyout menu => menu.Items.OfType<MenuItem>().FirstOrDefault()?.GetVisualAncestors()
                                .OfType<MenuFlyoutPresenter>().FirstOrDefault(),
                            Flyout content => content.Content as Control,
                            _ => null,
                        };
                        if (child is not null)
                        {
                            Inspect(child, id);
                            var top = TopLevel.GetTopLevel(child);
                            var size = child.Bounds.Size;
                            var point = child.PointToScreen(default);
                            var owner = window.PointToScreen(default);
                            double scale = top?.RenderScaling ?? 1;
                            if (point.X < owner.X - 1 || point.X + size.Width * scale > owner.X + width + 1)
                                failures.Add($"{id}: popup outside window ({context})");
                            Key(child, Avalonia.Input.Key.Escape);
                        }
                        else failures.Add($"{id}: popup presenter missing ({context})");
                        Pump(() => true);
                        if (flyout.IsOpen)
                        {
                            failures.Add($"{id}: Escape kept popup open ({context})");
                            flyout.Hide();
                        }
                    }
                    foreach (var combo in root.GetVisualDescendants().OfType<ComboBox>()
                                 .Where(c => c.IsEffectivelyVisible && c.IsEffectivelyEnabled && c.ItemCount > 0).ToArray())
                    {
                        combo.BringIntoView();
                        Pump(() => true);
                        combo.Focus();
                        combo.IsDropDownOpen = true;
                        Pump(() => true);
                        var popup = combo.GetVisualDescendants().OfType<Popup>()
                            .Concat(combo.GetLogicalDescendants().OfType<Popup>()).FirstOrDefault(p => p.IsOpen);
                        string id = $"{scene}/{combo.Name ?? "ComboBox"}";
                        if (popup?.Child is { } child)
                        {
                            var point = child.PointToScreen(default) - window.PointToScreen(default);
                            double scale = TopLevel.GetTopLevel(child)?.RenderScaling ?? 1;
                            if (point.X < -1 || point.X + child.Bounds.Width * scale > width + 1)
                                failures.Add($"{id}: dropdown outside window ({context})");
                        }
                        else failures.Add($"{id}: dropdown presenter missing ({context})");
                        Key(combo, Avalonia.Input.Key.Escape);
                        Pump(() => true);
                        if (!combo.IsDropDownOpen) continue;
                        failures.Add($"{id}: Escape kept dropdown open ({context})");
                        combo.IsDropDownOpen = false;
                    }
                }

                void ScanPage(string scene)
                {
                    Pump(() => true);
                    Inspect(view.CurrentPage!, scene);
                    Popups(view.CurrentPage!, scene);
                }

                Inspect(view.NavList, "navigation");
                foreach (var item in vm.Nav)
                {
                    vm.Navigate(item.Key);
                    Pump(() => view.CurrentPage is not null && vm.CurrentKey == item.Key);
                    ScanPage(item.Key);
                }
                void Panel(string scene, Control panel, Action open, Action close)
                {
                    open();
                    Pump(() => panel.IsEffectivelyVisible, 5);
                    Inspect(panel, scene);
                    Popups(panel, scene);
                    var focus = panel.GetVisualDescendants().OfType<Control>().FirstOrDefault(c =>
                        c.Focusable && c.IsEffectivelyEnabled && c.IsEffectivelyVisible && c.Focus());
                    if (focus is not null) Escape(window);
                    else Key(panel, Avalonia.Input.Key.Escape);
                    Pump(() => true);
                    if (!panel.IsEffectivelyVisible) return;
                    failures.Add($"{scene}: Escape kept panel open ({context})");
                    close();
                }

                vm.Navigate(ShellViewModel.CollectionKey);
                Pump(() => true);
                foreach (var mode in new[] { ShellViewModel.CollectionKey, ShellViewModel.RepairKey, ShellViewModel.EditKey })
                {
                    vm.Navigate(mode);
                    Pump(() => true);
                    var page = view.CurrentPage!;
                    var panel = Named<Control>(page, DocInfoNames.Panel);
                    Panel(mode + "/document-info", panel,
                        () => Click(Named<Button>(page, mode + "." + DocInfoNames.Button)),
                        () => Click(Named<Button>(page, mode + "." + DocInfoNames.Button)));
                }
                vm.Navigate(ShellViewModel.CollectionKey);
                Pump(() => true);
                var watermark = view.CurrentPage!.GetVisualDescendants().OfType<WatermarkPanel>().Single();
                Panel("collection/watermark", watermark, () => Wait(watermark.Open()), watermark.Close);
                var footer = view.CurrentPage!.GetVisualDescendants().OfType<HeaderFooterPanel>().Single();
                Panel("collection/header-footer", footer, () =>
                {
                    Wait(footer.Open());
                    Inspect(view.CurrentPage!, "collection/header-footer");
                    var scope = Named<ComboBox>(footer, HeaderFooterPanel.Names.Pages);
                    Eq(vm.T("hf.apply_pages"), ControlAutomationPeer.CreatePeerForElement(scope)?.GetName(), "header/footer has its own page scope name");
                }, footer.Close);

                vm.Navigate(ShellViewModel.EditKey);
                Pump(() => true);
                var edit = (EditPage)view.CurrentPage!;
                Panel("edit/text", edit.TextDialogFrame, () => edit.OpenTextDialog(null),
                    () => Key(edit.TextDialogFrame, Avalonia.Input.Key.Escape));
                var tools = edit.GetVisualDescendants().OfType<PdfToolsPanel>().Single();
                foreach (string tool in new[] { PdfToolsViewModel.Annotate, PdfToolsViewModel.Review, PdfToolsViewModel.Form, PdfToolsViewModel.Text })
                    Panel("edit/pdf-tools/" + tool, tools, () => Wait(tools.Open(tool)), tools.Close);
                var sign = edit.GetVisualDescendants().OfType<SignPanel>().Single();
                Panel("edit/sign", sign, () => Wait(sign.Open(null)), sign.Close);
                var signatures = edit.GetVisualDescendants().OfType<SignatureListPanel>().Single();
                Panel("edit/signatures", signatures, () => Wait(signatures.Open(null)), signatures.Close);
                var roots = edit.GetVisualDescendants().OfType<TrustRootsPanel>().Single();
                Panel("edit/trust-roots", roots, () => Wait(roots.Open()), roots.Close);
                if (edit.Canvas.ContextMenu is { } menu)
                {
                    var pdfMenu = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, vm.T("pdftools.menu")));
                    var firstPdfTool = pdfMenu.Items.OfType<MenuItem>().First();
                    // The isolated screen has no engine. Enable a single item for keyboard focus;
                    // the test drives only menu navigation and never invokes the command.
                    firstPdfTool.IsEnabled = true;
                    foreach (bool tall in new[] { false, true })
                    foreach (var (key, physical, modifiers) in new[]
                    {
                        (InputKey.Apps, PhysicalKey.ContextMenu, RawInputModifiers.None),
                        (InputKey.F10, PhysicalKey.F10, RawInputModifiers.Shift),
                    })
                    {
                        // A tall page can extend beyond the visible workspace.
                        if (tall) edit.Canvas.MinHeight = 1600;
                        Pump(() => true);
                        True(edit.Canvas.Focus(), "edit canvas takes keyboard focus");
                        Press(window, key, physical, modifiers);
                        True(menu.IsOpen, $"{key} opens the edit context menu");
                        double x = (menu.PointToScreen(default) - window.PointToScreen(default)).X;
                        double y = (menu.PointToScreen(default) - window.PointToScreen(default)).Y;
                        double focusTop = (edit.Canvas.PointToScreen(default) - window.PointToScreen(default)).Y;
                        double focusHeight = edit.Canvas.Bounds.Height;
                        bool contained = x >= -1 && x + menu.Bounds.Width <= width + 1 &&
                            y >= -1 && y + menu.Bounds.Height <= height + 1;
                        if (!contained || y <= 1 || y < Math.Max(0, focusTop) - 1)
                            failures.Add($"edit/context-menu: {key} popup at ({x},{y}), focus starts at {focusTop} ({context})");

                        True(pdfMenu.Focus(), "PDF tools parent takes focus");
                        Press(window, InputKey.Right, PhysicalKey.ArrowRight);
                        True(pdfMenu.IsSubMenuOpen, "Right opens PDF tools submenu");
                        True(firstPdfTool.Focus(), "a command in the submenu takes focus");
                        if (firstPdfTool.GetVisualParent() is Control submenu)
                            Inspect(submenu, "edit/context-menu/pdf-tools");
                        else failures.Add($"edit/context-menu: PDF tools submenu missing ({context} {key})");
                        Press(window, InputKey.Escape, PhysicalKey.Escape);
                        bool returned = menu.IsOpen && !pdfMenu.IsSubMenuOpen && pdfMenu.IsFocused;
                        contextMenuChecks[$"{context} {key} tall={tall}"] = new { x, y, focusTop, focusHeight, rect = menu.PlacementRect?.ToString(), returned, menu.IsOpen, pdfMenu.IsSubMenuOpen, pdfMenu.IsFocused };
                        if (!returned) failures.Add($"edit/context-menu: Escape did not return to the PDF tools parent ({context} {key})");
                        Press(window, InputKey.Escape, PhysicalKey.Escape);
                        if (menu.IsOpen)
                        {
                            failures.Add($"edit/context-menu: second Escape kept menu open ({context} {key})");
                            menu.Close();
                        }
                    }
                    edit.Canvas.ClearValue(Control.MinHeightProperty);
                    menu.Open(edit.Canvas);
                    Pump(() => menu.IsOpen, 5);
                    Inspect(menu, "edit/context-menu");
                    Key(menu, Avalonia.Input.Key.Escape);
                    Pump(() => true);
                    if (menu.IsOpen)
                    {
                        failures.Add($"edit/context-menu: Escape kept menu open ({context})");
                        menu.Close();
                    }
                }

                vm.Navigate(ShellViewModel.NotesKey);
                Pump(() => vm.Notes is { IsLoading: false } notes && notes.VisibleCards.Count == 1);
                var notesVm = vm.Notes!;
                notesVm.OpenBoardsCommand.Execute(null);
                Pump(() => notesVm.IsBoardsOpen);
                ScanPage("notes/boards");
                notesVm.Boards!.NewTitle = "Polish board";
                Wait(notesVm.Boards.CreateAsync());
                Pump(() => notesVm.IsCanvasOpen);
                ScanPage("notes/board");
                var board = view.CurrentPage!.GetVisualDescendants().OfType<CanvasView>().Single();
                var boardVm = notesVm.Canvas!;
                boardVm.OpenNotePickerCommand.Execute(null);
                ScanPage("notes/board/note-picker");
                Key(board, Avalonia.Input.Key.Escape);
                Pump(() => !boardVm.IsNotePickerOpen, 5);
                boardVm.OpenPdfPickerCommand.Execute(null);
                ScanPage("notes/board/pdf-picker");
                Key(board, Avalonia.Input.Key.Escape);
                Pump(() => !boardVm.IsPdfPickerOpen, 5);
                notesVm.CloseCanvas();
                notesVm.OpenGraphCommand.Execute(null);
                Pump(() => notesVm.IsGraphOpen);
                ScanPage("notes/graph");
                notesVm.ImportPdfCommand.Execute(null);
                Pump(() => notesVm.IsImportOpen);
                ScanPage("notes/pdf-import");
                var import = view.CurrentPage!.GetVisualDescendants().OfType<PdfImportView>().Single();
                Key(import, Avalonia.Input.Key.Escape);
                Pump(() => !notesVm.IsImportOpen, 5);
                notesVm.OpenExchangeCommand.Execute(null);
                Pump(() => notesVm.IsExchangeOpen);
                ScanPage("notes/exchange");
                var exchange = view.CurrentPage!.GetVisualDescendants().OfType<NoteExchangeView>().Single();
                Key(exchange, Avalonia.Input.Key.Escape);
                Pump(() => !notesVm.IsExchangeOpen, 5);
                notesVm.OpenCardCommand.Execute(notesVm.VisibleCards.Single(card => card.Entry.IsVerifiedNote));
                Pump(() => notesVm.Detail is { Loading: false });
                ScanPage("notes/detail");
                notesVm.Detail!.OpenInk(0);
                Pump(() => notesVm.Detail!.InkEditor is { IsReady: true });
                ScanPage("notes/ink");
                var ink = notesVm.Detail!.InkEditor!;
                var inkView = view.CurrentPage!.GetVisualDescendants().OfType<InkEditorView>().Single();
                ink.TimelineCommand.Execute(null);
                ScanPage("notes/ink/timeline");
                ink.RecordCommand.Execute(null);
                Pump(() => ink.AskingRecordConsent, 5);
                ScanPage("notes/ink/recording-consent");
                Key(inkView, Avalonia.Input.Key.Escape);
                Pump(() => !ink.AskingRecordConsent, 5);
                Wait(ink.OpenSessionsAsync());
                ScanPage("notes/ink/recordings");
                Key(inkView, Avalonia.Input.Key.Escape);
                Pump(() => !ink.SessionsOpen, 5);

                void Dialog(string id, Action launch)
                {
                    launch();
                    Pump(() => true);
                    var dialog = window.OwnedWindows.LastOrDefault(w => w.IsVisible);
                    if (dialog is null)
                    {
                        failures.Add($"{id}: did not open ({context})");
                        return;
                    }
                    Inspect(dialog, id);
                    Escape(dialog);
                    Pump(() => true);
                    if (dialog.IsVisible)
                    {
                        failures.Add($"{id}: Escape kept dialog open ({context})");
                        dialog.Close();
                    }
                }

                Dialog("confirmation", () => _ = RecordsUi.Ask(view, vm.T("common.yes"), "?", vm.T, vm.Prefs, language == ShellText.En));
                Dialog("translate/leave", () => _ = TranslatePage.ConfirmLeave(view, "?", vm.T, vm.Prefs, language == ShellText.En));
                Dialog("notice", () => _ = new NoticeWindow(new CommunityPreferences(Path.Combine(NewDir("t190-notice"), "notice.json")), vm.T,
                    language == ShellText.En, () => DateTimeOffset.UtcNow, vm.Prefs).ShowDialog(window));
                Dialog("feedback", () => _ = new FeedbackWindow(view.HelpServices(), vm.Prefs).ShowDialog(window));
                Dialog("support", () => new SupportPromptWindow(view.HelpServices(), "", vm.Prefs).Show(window));
                Dialog("report/document-info", () => DocumentInfoView.ShowReport(window, vm, null));

                var (syncWindow, syncVm, _) = Open415(new EngineHost(null, null, null), NewDir("t190-tk"),
                    Records413("t190-records", new Clock413(), out _), new SyncHooks415());
                try
                {
                    syncVm.SetLanguage(language);
                    syncWindow.Width = width;
                    syncWindow.Height = height;
                    var sync = new AccountSyncWindow(syncVm, syncVm.Sync!);
                    sync.Show(syncWindow);
                    Pump(() => sync.IsVisible);
                    Inspect(sync, "settings/account-sync");
                    Escape(sync);
                    Pump(() => true);
                    if (sync.IsVisible)
                    {
                        failures.Add($"settings/account-sync: Escape kept dialog open ({context})");
                        sync.Close();
                    }
                }
                finally { Close(syncWindow, syncVm); }
            }
            finally { Close(window, vm); }
        }
        Measurements["t190_scenes"] = covered;
        Measurements["t190_missing"] = failures;
        Measurements["t190_keyboard_context_menu"] = contextMenuChecks;
        True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static void T191StaleDialog()
    {
        var (window, vm, view) = Open(Services(NotesEnv([], out _), NewDir("t191-shell")));
        try
        {
            vm.Navigate(ShellViewModel.TranslateKey);
            Pump(() => true);
            var page = (TranslatePage)view.CurrentPage!;
            var picker = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            int picked = 0;
            page.PickOpen = () => { picked++; return picker.Task; };
            Button open = Named<Button>(page, TranslatePage.Names.Open);
            open.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Eq(1, picked, "the original screen is waiting for the picker");
            vm.Navigate(ShellViewModel.Home);
            vm.Navigate(ShellViewModel.TranslateKey);
            var before = page.ViewModel.Status;
            picker.SetResult([Path.Combine(NewDir("t191-picker"), "stale.pdf")]);
            Pump(() => !page.PickerPending);
            Eq(before, page.ViewModel.Status, "returning to the same screen does not apply the previous picker result");

            vm.Navigate(ShellViewModel.CollectionKey);
            Pump(() => true);
            var collection = vm.Collection!;
            var document = collection.Document;
            var first = new DuplexScanPDF.Collection.PageItem("a", "image", "a.png");
            var second = new DuplexScanPDF.Collection.PageItem("b", "image", "b.png");
            document.Load([first, second], []);
            document.Move(["a"], 2);
            True(collection.ManualOrder, "rebuilding the edited document needs confirmation");
            var pageView = (Shell.UI.Collection.CollectionPage)view.CurrentPage!;
            string otherOrder = collection.Order == CollectionOrder.Direct
                ? Shell.UI.Collection.CollectionPage.Names.OrderDuplex : Shell.UI.Collection.CollectionPage.Names.OrderDirect;
            Named<RadioButton>(pageView, otherOrder).IsChecked = true;
            Pump(() => window.OwnedWindows.Any(w => w.IsVisible), 5);
            var confirm = window.OwnedWindows.Single(w => w.IsVisible);
            document.Load([first with { Uid = "new" }], []);
            Named<Button>(confirm, "CollectionConfirmYes").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(() => !confirm.IsVisible && !collection.Busy);
            Eq("new", document.Pages.Single().Uid, "old confirmation leaves the replacement document alone");

            vm.Navigate(ShellViewModel.RepairKey);
            Pump(() => view.CurrentPage is RepairPage);
            var repair = (RepairPage)view.CurrentPage!;
            foreach (bool leavePage in new[] { false, true })
            {
                document.Load([first, second], []);
                document.Move(["a"], 2);
                var order = collection.Order;
                string requested = order == CollectionOrder.Direct ? RepairPage.Names.OrderDuplex : RepairPage.Names.OrderDirect;
                Named<RadioButton>(repair, requested).IsChecked = true;
                Pump(() => window.OwnedWindows.Any(w => w.IsVisible), 5);
                var repairConfirm = window.OwnedWindows.Single(w => w.IsVisible);
                string[] expected = document.Pages.Select(p => p.Uid).ToArray();
                if (leavePage) vm.Navigate(ShellViewModel.Home);
                else
                {
                    document.Load([first with { Uid = "replacement" }], []);
                    expected = ["replacement"];
                }
                Named<Button>(repairConfirm, "CollectionConfirmYes").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Pump(() => !repairConfirm.IsVisible && !collection.Busy);
                Eq(order, collection.Order, "stale repair confirmation does not change ordering");
                True(expected.SequenceEqual(document.Pages.Select(p => p.Uid)), "stale repair confirmation does not rebuild the document");
            }

            // Closing applies to the window even when a background open replaces the translation work.
            vm.Navigate(ShellViewModel.TranslateKey);
            var translation = vm.Translate!;
            string WriteWork(string title)
            {
                var work = new TranslationWork { Title = title };
                string path = Path.Combine(NewDir("t191-work"), title + ".dsptr.json");
                File.WriteAllText(path, work.ToJson(DateTimeOffset.UtcNow));
                return path;
            }
            Wait(translation.OpenWork(WriteWork("original")));
            var previousWork = translation.Work!;
            previousWork.Dirty = true;
            window.Close();
            Pump(() => window.OwnedWindows.Any(w => w.IsVisible), 5);
            var closeConfirm = window.OwnedWindows.Single(w => w.IsVisible);
            Wait(translation.OpenWork(WriteWork("replacement")));
            True(translation.Work?.Title == "replacement" && !ReferenceEquals(translation.Work, previousWork),
                "translation work was replaced while the confirmation was open");
            var closeYes = closeConfirm.GetVisualDescendants().OfType<Button>().Single(b => !b.IsCancel);
            closeYes.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(() => !window.IsVisible, 5);
        }
        finally
        {
            view.ConfirmClose = _ => Task.FromResult(true);
            Close(window, vm);
        }
    }

    private static void T192ErrorDiagnostics()
    {
        CheckLocalizedNoteRefusals();
        string directory = NewDir("t192-destination");
        string sentinel = "SYNTHETIC_DOCUMENT_CONTENT";
        string notesRoot = NewDir("t192-notes");
        SaveNote(notesRoot, "Synthetic note", "Original text");
        var notesEnv = NotesEnv([notesRoot], out _);
        var (window, vm, _) = Open(Services(notesEnv, NewDir("t192-shell")));
        try
        {
            foreach (string language in new[] { ShellText.Zh, ShellText.En })
            {
                vm.SetLanguage(language);
                string? clipboard = null;
                var services = new HelpServices
                {
                    Text = vm.T, English = language == ShellText.En, Version = "test", UiLanguage = language,
                    SystemLanguage = language, EngineStatus = () => null, AlgoStatus = () => null,
                    CopyText = text => { clipboard = text; return Task.CompletedTask; },
                    OpenFolder = _ => { }, PickFeedbackFile = () => Task.FromResult<string?>(directory),
                };
                var feedback = new FeedbackWindow(services, vm.Prefs);
                feedback.Show(window);
                Named<TextBox>(feedback, FeedbackWindow.Names.Body).Text = sentinel;
                Named<Button>(feedback, FeedbackWindow.Names.Save).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                var status = Named<TextBlock>(feedback, FeedbackWindow.Names.Message);
                Pump(() => status.IsVisible);
                Eq(vm.T("error.write"), status.Text, "the feedback save error uses the UI language");
                True(!status.Text!.Contains(directory, StringComparison.Ordinal), "the original error is absent from the screen");
                feedback.Close();

                Diagnostics.Record(new InvalidDataException(sentinel));
                var help = new HelpPage(services, vm.Prefs);
                using var probe = new DisposableWindow(new Window { Width = 1024, Height = 768, Content = help });
                probe.Window.Show(window);
                Named<Button>(help, HelpPage.Names.Diagnostics).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Pump(() => clipboard is not null);
                True(clipboard!.Contains(directory, StringComparison.Ordinal), "copy diagnostics contains the filesystem exception");
                True(!clipboard.Contains(sentinel, StringComparison.Ordinal), "copy diagnostics excludes document contents");
                CheckSyncInstallError(language);
            }

            vm.SetLanguage(ShellText.Zh);
            vm.Navigate(ShellViewModel.NotesKey);
            Pump(() => vm.Notes is { IsLoading: false } notes && notes.VisibleCards.Count == 1);
            vm.Notes!.OpenCardCommand.Execute(vm.Notes.VisibleCards.Single());
            Pump(() => vm.Notes.Detail is { Loading: false });
            var detail = vm.Notes.Detail!;
            Wait(detail.BeginEditAsync());
            File.WriteAllText(notesEnv.RestoreDirectory, "blocks creation of the restore directory");
            detail.EditPages[0].Text = "Updated text";
            Wait(detail.SaveAsync(false));
            True(detail.EditMessage.Contains(ShellText.Get(ShellText.Zh, "error.write"), StringComparison.Ordinal),
                "the restore-point failure first appears in Chinese");
            vm.SetLanguage(ShellText.En);
            Eq(ShellText.En, detail.Language, "language change reaches the note that failed to save");
            True(detail.EditMessage.Contains(ShellText.Get(ShellText.En, "error.write"), StringComparison.Ordinal)
                && !detail.EditMessage.Contains(ShellText.Get(ShellText.Zh, "error.write"), StringComparison.Ordinal),
                "the existing restore-point failure changes to English");
        }
        finally { Close(window, vm); }
    }

    private sealed class RefusalLabels : NotesViewModelBase
    {
        public string For(Exception error) => ErrorLabel(error);
    }

    private static void CheckLocalizedNoteRefusals()
    {
        var labels = new RefusalLabels();
        foreach (var (error, expectedEnglish) in new (Exception, string)[]
        {
            (new IOException("Destination must be a new, nonexistent folder; no overwrites."), "Destination must be a new, nonexistent folder; no overwrites."),
            (new IOException("Restored version already exists."), "Restored version already exists."),
            (new IOException("This import output already exists; never overwrite."), "This import output already exists; never overwrite."),
            (new IOException("Import source changed after preview; inspect again."), "Import source changed after preview; inspect again."),
            (new InvalidDataException("Snapshot list changed since preview; inspect again before exchange."), "Snapshot list changed since preview; inspect again before exchange."),
            (new InvalidDataException("Clip output must be outside the recording folders (Leaf's and test_notes')."), "Clip output must be outside the recording folders (Leaf's and test_notes')."),
            (new InvalidOperationException("Stop recording/playback before recycling."), "Stop recording/playback before recycling."),
            (new InvalidDataException("Vault requires 1–100 Markdown files."), "Vault requires 1–100 Markdown files."),
            (new InvalidDataException("Untrusted ZIP path or directory."), "Untrusted ZIP path or directory."),
            (new InvalidDataException("Unknown or oversize archive entry."), "Unknown or oversize archive entry."),
            (new InvalidDataException("SHA-256 mismatch."), "SHA-256 mismatch."),
            (new InvalidDataException("Source note changed since scan: synthetic-source"), "Source note changed since scan."),
            (new ArgumentException("Only .txt export is supported.", "filePath"), "Only .txt export is supported."),
        })
        {
            labels.Language = ShellText.En;
            Eq(expectedEnglish, labels.For(error), "English refusal text remains exact");
            labels.Language = ShellText.Zh;
            string chinese = labels.For(error);
            True(Cjk.IsMatch(chinese) && chinese != ShellText.Get(ShellText.Zh, "error.operation"),
                "Chinese refusal retains a translated reason: " + expectedEnglish);
        }
    }

    private static void CheckSyncInstallError(string language)
    {
        string data = NewDir("t192-sync-data");
        string blocked = Directory.CreateDirectory(Path.Combine(data, GoogleSync.ClientFile)).FullName;
        string client = Path.Combine(NewDir("t192-sync-client"), "synthetic.json");
        File.WriteAllText(client, """{"installed":{"client_id":"synthetic"}}""");
        var (owner, shell, _) = Open415(new EngineHost(null, null, null), data,
            Records413("t192-sync-records", new Clock413(), out _), new SyncHooks415 { Client = client });
        try
        {
            shell.SetLanguage(language);
            using var sync = new DisposableWindow(new AccountSyncWindow(shell, shell.Sync!));
            sync.Window.Show(owner);
            Named<Button>(sync.Window, SyncNames.Google).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var picker = Wait415(sync.Window, SyncNames.ClientWindow);
            Named<Button>(picker, SyncNames.ClientChoose).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var message = Wait415(picker, SyncNames.MessageWindow);
            Eq(shell.T("error.operation"), Named<SelectableTextBlock>(message, SyncNames.MessageText).Text,
                "client install reports a localized error");
            var screen = AllText(message);
            True(!screen.Contains("Exception", StringComparison.Ordinal) && !screen.Contains(data, StringComparison.Ordinal),
                "client install does not expose exception details on screen");
            True(Diagnostics.IncludeErrors("").Contains(blocked, StringComparison.Ordinal),
                "client install records the filesystem exception in diagnostics");
            message.Close();
            picker.Close();
        }
        finally { Close(owner, shell); }
    }

    private sealed record DisposableWindow(Window Window) : IDisposable
    {
        public void Dispose() => Window.Close();
    }

    private static void T193TempCleanup()
    {
        string temp = NewDir("t193-temp");
        var notes = NotesEnv([], out string notesData);
        var shell = new ShellServices
        {
            Notes = notes, Settings = new ShellSettings { DataDirectory = NewDir("t193-settings") },
            AlgoSessionBase = NewDir("t193-algo"), TempRoot = temp, AlgoStartDelay = null,
        };
        using var vm = new ShellViewModel(shell);
        int live = Environment.ProcessId;
        int dead = 2147483647;
        string restore = Path.Combine(temp, "DuplexScanPDF-restore");
        string patches = Path.Combine(temp, "DuplexScanPDF-patches");
        string exports = Path.Combine(notesData, "tmp");
        static string Make(string parent, string name)
        {
            string dir = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
            File.WriteAllText(Path.Combine(dir, "fixture"), "synthetic");
            return dir;
        }
        string Name(int pid) => FormattableString.Invariant($"{pid}-{Guid.NewGuid():N}");
        string unchanged = Make(restore, "user-file-folder");
        string active = Make(restore, Name(live));
        string stale = Make(restore, Name(dead));
        string stalePatch = Make(patches, Name(dead));
        string staleExport = Make(exports, "pdf-export-" + Name(dead));
        string legacyExport = Make(exports, "pdf-export-" + Guid.NewGuid().ToString("N"));
        string activeBeforeStart = Make(patches, Name(live));
        using var leaf = Process.GetCurrentProcess();
        var startedUtc = leaf.StartTime.ToUniversalTime();
        Directory.SetCreationTimeUtc(activeBeforeStart, startedUtc.AddDays(-2));
        True(Directory.GetCreationTimeUtc(activeBeforeStart) < startedUtc,
            "the active same-name process appears to have started after its directory was created");
        string target = Make(temp, "junction-target");
        string link = Path.Combine(restore, Name(dead));
        if (OperatingSystem.IsWindows())
        {
            var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (string arg in new[] { "/d", "/c", "mklink", "/j", link, target }) start.ArgumentList.Add(arg);
            using var cmd = Process.Start(start)!;
            True(cmd.WaitForExit(5000) && cmd.ExitCode == 0, "junction fixture created");
        }
        else Directory.CreateSymbolicLink(link, target);

        using var other = OperatingSystem.IsWindows() ? Process.Start(new ProcessStartInfo("cmd.exe", "/d /c pause")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
        }) : null;
        try
        {
            string? reused = other is null ? null : Make(patches, Name(other.Id));
            if (other is not null)
                True(!other.HasExited && !string.Equals(other.ProcessName, leaf.ProcessName, StringComparison.OrdinalIgnoreCase),
                    "the reused PID belongs to a live process with a different name");
            Wait(vm.CleanTempFolders());
            if (other is not null)
                True(!other.HasExited && !Directory.Exists(reused), "removed folder whose PID is held by a different live process");
        }
        finally
        {
            if (other is not null)
            {
                other.StandardInput.Close();
                True(other.WaitForExit(5000), "different-name process finished");
            }
        }
        foreach (string dir in new[] { stale, stalePatch, staleExport })
            True(!Directory.Exists(dir), "removed abandoned working folder " + Path.GetFileName(dir));
        foreach (string dir in new[] { unchanged, active, activeBeforeStart, legacyExport, target, link })
            Eq("synthetic", File.ReadAllText(Path.Combine(dir, "fixture")), "preserved " + Path.GetFileName(dir));
        Directory.Delete(link);
    }

    private static void T194TimelineAndLifecycle()
    {
        var (window, vm, _, editor, ink) = OpenInk46("t194-timeline", ShellText.Zh);
        try
        {
            ink.TimelineCommand.Execute(null);
            var dock = Named<Control>(editor, InkAudioNames.Dock);
            Pump(() => dock.IsVisible && dock.Bounds.Height > 0);
            var pages = Named<InkPageCanvas>(editor, InkNames.Canvas).GetVisualAncestors().OfType<ScrollViewer>().First();
            double ratio = pages.Viewport.Height / window.ClientSize.Height;
            Measurements["t194_page_height"] = pages.Viewport.Height;
            Measurements["t194_page_fraction"] = ratio;
            True(ratio >= 0.40, $"page area {pages.Viewport.Height:0.0} of {window.ClientSize.Height:0.0} DIPs");
        }
        finally { Close(window, vm); }

        string root = NewDir("t194-sort");
        string titled = new[] { "!", "#", "0", "A" }.First(title =>
            new[] { ShellText.Zh, ShellText.En }.All(language =>
                StringComparer.CurrentCultureIgnoreCase.Compare(title, NotesText.Get(language, "card.title.empty")) < 0));
        SaveNote(root, titled, "Titled");
        SaveNote(root, "", "Untitled");
        var (sortWindow, sortVm, _) = Open(Services(NotesEnv([root], out _), NewDir("t194-sort-shell")));
        try
        {
            sortVm.Navigate(ShellViewModel.NotesKey);
            Pump(() => sortVm.Notes is { IsLoading: false } notes && notes.VisibleCards.Count == 2);
            foreach (string language in new[] { ShellText.Zh, ShellText.En })
            {
                sortVm.SetLanguage(language);
                sortVm.Notes!.Sort = NotesSort.Title;
                Eq("", sortVm.Notes.VisibleCards[0].Entry.Title, "untitled notes sort first in both languages");
            }
        }
        finally { Close(sortWindow, sortVm); }

        var records = Records413("t194-notice", new Clock413(), out _, accepted: false);
        using var noticeVm = new ShellViewModel(Services(NotesEnv([], out _), NewDir("t194-notice-shell"), records: records));
        var view = new ShellView(noticeVm);
        using var oldOwner = new DisposableWindow(new Window { Content = view });
        oldOwner.Window.Content = null;
        using var newOwner = new DisposableWindow(new Window { Content = view });
        oldOwner.Window.Show();
        Pump(() => true);
        True(view.Notice is null, "the old window cannot open the notice after detachment");
        newOwner.Window.Show();
        Pump(() => view.Notice is { IsVisible: true });
        Eq(1, newOwner.Window.OwnedWindows.Count(w => w.IsVisible), "the notice opens once for the current owner");
        True(!oldOwner.Window.OwnedWindows.Any(w => w.IsVisible), "the old window owns no notice");
        view.Notice!.Close();
        Pump(() => !newOwner.Window.IsVisible);
        True(oldOwner.Window.IsVisible, "declining the notice closes the current owner only");
    }
}
