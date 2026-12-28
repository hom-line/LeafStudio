using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.HomeChat;

namespace DuplexScanPDF.Shell.UI;

/// <summary>S6.83n (spec _handoff/S6_83n_FLOATING_CHAT_SPEC_zh_TW.md, P1-P5, P7, P9 A): Leaf Chat floating over every page but the
/// home page (which has it already): the bar's button or Ctrl+Shift+L shows and hides it, Esc hides it; it may be pinned as a column at
/// the right. Its place and size are kept. The windows opened with 另開視窗 have one of their own (not pinned), the same conversation.</summary>
public sealed partial class ShellView
{
    public const string FloatButtonName = "FloatingChatButton", FloatSideName = "FloatingChatSide", FloatLayerName = "FloatingChatLayer";

    private FloatingChatPanel? _float;
    private FloatingChatPlace? _floatPlace;
    private readonly Dictionary<Window, FloatingChatPanel> _floatsElsewhere = [];
    private Panel _floatLayer = null!;
    private Border _floatSide = null!;
    private Button _floatButton = null!;

    /// <summary>The floating Leaf Chat of the main window while it is shown, else null.</summary>
    internal FloatingChatPanel? FloatingChat => _float is { IsVisible: true, Parent: not null } f ? f : null;

    /// <summary>That of another window (另開視窗) while it is shown.</summary>
    internal FloatingChatPanel? FloatingChatIn(Window w) => _floatsElsewhere.TryGetValue(w, out var f) && f is { IsVisible: true, Parent: not null } ? f : null;

    private FloatingChatPlace FloatPlace => _floatPlace ??= FloatingChatPlace.Load(_vm.Services.Settings.DataDirectory);

    /// <summary>The page area, with the layer the floating chat goes in and the column it is pinned in.</summary>
    private Control FloatArea(Control page)
    {
        _floatLayer = new Panel { Name = FloatLayerName };
        _floatSide = new Border { Name = FloatSideName, IsVisible = false, BorderThickness = new Thickness(1, 0, 0, 0) };
        _floatSide[!Border.BorderBrushProperty] = Res("NcBorder");
        var area = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        area.Children.Add(page);
        area.Children.Add(_floatLayer);
        Grid.SetColumn(_floatSide, 1);
        area.Children.Add(_floatSide);
        return area;
    }

    /// <summary>The bar's button: a speech bubble, with the key in its tooltip; not on the home page.</summary>
    private Button FloatButton()
    {
        var bubble = new Avalonia.Controls.Shapes.Path
        {
            Width = 20, Height = 20, Stretch = Stretch.Uniform, StrokeThickness = 1.7,
            Data = Geometry.Parse("M4,5 H20 A1,1 0 0 1 21,6 V15 A1,1 0 0 1 20,16 H10 L6,20 V16 H4 A1,1 0 0 1 3,15 V6 A1,1 0 0 1 4,5 Z"),
        };
        bubble[!Avalonia.Controls.Shapes.Shape.StrokeProperty] = Res("NcText");
        var b = BarButton(FloatButtonName, _vm.T("chat.float.open") + " (Ctrl+Shift+L)", bubble, ToggleFloatingChat);
        b.Margin = new Thickness(2, 0, 2, 0);
        return b;
    }

    private void ShowFloatButton() => _floatButton.IsVisible = _vm.CurrentKey != ShellViewModel.Home;

    internal void ToggleFloatingChat()
    {
        if (FloatingChat is not null) HideFloatingChat();
        else ShowFloatingChat();
    }

    internal void ShowFloatingChat() => ShowFloatingChat(attachShown: true);

    private void ShowFloatingChat(bool attachShown)
    {
        if (_vm.CurrentKey == ShellViewModel.Home || _closePending) return;
        _float ??= MakeFloat();
        PutFloat(FloatPlace.Pinned);
        _ = _float.Opened(attachShown);
    }

    // ------------------------------------------------------------------ S6.83o (P6 A): 問 Leaf Chat from the right-click menu
    public const string AskTextName = "NotesAskChat";

    /// <summary>The code's menu: shown with what is selected on a card (or, already shown, the selection added).</summary>
    internal void AskFloatingChat()
    {
        if (FloatingChat is { } shown) _ = shown.AttachShown(true);
        else ShowFloatingChat();
        Dispatcher.UIThread.Post(() => FloatingChat?.Input.Focus(), DispatcherPriority.Input);
    }

    /// <summary>A note's text box: what is selected (all of it when nothing is), named by the note.</summary>
    internal void AskFloatingChat(TextBox box)
    {
        string text = box.SelectionStart != box.SelectionEnd ? box.SelectedText ?? "" : box.Text ?? "";
        string note = _vm.CurrentKey == ShellViewModel.NotesKey && _vm.Notes is { } notes ? notes.Detail?.Entry.Title ?? notes.Draft?.Title ?? "" : _vm.PageAttachment()?.Name ?? "";
        if (FloatingChat is null) ShowFloatingChat(attachShown: false);
        if (_float is null) return;
        var a = CutForChat(Said(box.SelectionStart != box.SelectionEnd ? "chat.float.selected" : "chat.float.whole", note.Length > 0 ? note : _vm.T("chat.float.title")), text);
        if (!_vm.HomeChat.Pending.Any(p => p.Name == a.Name && p.Text == a.Text)) _vm.HomeChat.AttachPage(a);
        Dispatcher.UIThread.Post(() => FloatingChat?.Input.Focus(), DispatcherPriority.Input);
    }

    /// <summary>A note's text box (notes, project notes) gets a menu of its own: the usual six, then 問 Leaf Chat.</summary>
    private void OnContextForChat(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is not Visual v || v.FindAncestorOfType<TextBox>(includeSelf: true) is not { AcceptsReturn: true } box || v.FindAncestorOfType<FloatingChatPanel>() is not null
            || _vm.CurrentKey is not (ShellViewModel.NotesKey or ShellViewModel.ProjectsKey) || box.ContextFlyout is LeafMenuFlyout had && had.Items.OfType<MenuItem>().Any(i => i.Name == AskTextName)) return;
        var menu = new LeafMenuFlyout();
        void Item(string key, Action run, Func<bool>? can = null)
        {
            var item = new MenuItem { Header = _vm.T(key) };
            item.Click += (_, _) => run();
            if (can is not null) menu.Opening += (_, _) => item.IsEnabled = can();
            menu.Items.Add(item);
        }
        Item("workbench.undo", box.Undo, () => box.CanUndo && !box.IsReadOnly);
        Item("workbench.redo", box.Redo, () => box.CanRedo && !box.IsReadOnly);
        Item("workbench.cut", box.Cut, () => box.CanCut);
        Item("workbench.copy", box.Copy, () => box.CanCopy);
        Item("workbench.paste", box.Paste, () => box.CanPaste);
        Item("workbench.selectall", box.SelectAll);
        menu.Items.Add(new Separator());
        var ask = new MenuItem { Name = AskTextName, Header = _vm.T("chat.float.ask") };
        ask.Click += (_, _) => AskFloatingChat(box);
        menu.Items.Add(ask);
        box.ContextFlyout = menu;
    }

    // ------------------------------------------------------------------ S6.83o (P8 A): 插入 where the person was writing
    private WeakReference<Control>? _lastEditor;

    /// <summary>The text the person was in last (a code text anywhere but the home page; a note's text box in notes and project notes).</summary>
    private void OnFocusForChat(object? source)
    {
        if (source is not Control c || c.FindAncestorOfType<FloatingChatPanel>(includeSelf: true) is not null || _vm.CurrentKey == ShellViewModel.Home) return;
        if (c.FindAncestorOfType<AvaloniaEdit.Editing.TextArea>(includeSelf: true) is { } area) _lastEditor = new(area);
        else if (c.FindAncestorOfType<TextBox>(includeSelf: true) is { AcceptsReturn: true } box && _vm.CurrentKey is ShellViewModel.NotesKey or ShellViewModel.ProjectsKey) _lastEditor = new(box);
    }

    internal ChatInsertTarget? InsertTargetForChat()
    {
        if (_lastEditor is null || !_lastEditor.TryGetTarget(out var c) || !c.IsEffectivelyVisible || TopLevel.GetTopLevel(c) is not { } top || !ReferenceEquals(top, TopLevel.GetTopLevel(this))) return null;
        if (c is AvaloniaEdit.Editing.TextArea area && area.Document is not null)
            return new(area.ReadOnlySectionProvider.CanInsert(area.Caret.Offset), !area.Selection.IsEmpty, (text, replace) =>
            {
                area.Focus();
                if (!replace && !area.Selection.IsEmpty)
                {
                    int end = area.Selection.SurroundingSegment.EndOffset;
                    area.ClearSelection();
                    area.Caret.Offset = end;
                }
                area.PerformTextInput(text);          // as typed: the editor's own 復原 takes it back
            });
        if (c is TextBox box)
            return new(!box.IsReadOnly && box.IsEffectivelyEnabled, box.SelectionStart != box.SelectionEnd, (text, replace) =>
            {
                box.Focus();
                if (!replace && box.SelectionStart != box.SelectionEnd)
                {
                    int end = Math.Max(box.SelectionStart, box.SelectionEnd);
                    box.SelectionStart = box.SelectionEnd = end;
                    box.CaretIndex = end;
                }
                box.RaiseEvent(new Avalonia.Input.TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = text });          // as typed
            });
        return null;
    }

    internal void HideFloatingChat()
    {
        if (_float is not { } f) return;
        bool had = f.IsKeyboardFocusWithin;
        Unhang(f);
        f.IsVisible = false;
        _floatSide.IsVisible = false;
        if (had) _page.Focus();
    }

    private FloatingChatPanel MakeFloat()
    {
        var f = new FloatingChatPanel(_vm.HomeChat, _vm.T, () => ShownForChat(CurrentPage, main: true), () => { HideFloatingChat(); _vm.Navigate(ShellViewModel.Home); },
            HideFloatingChat, text => ShowToast(text, FadeToast.ShortMs));
        f.InsertTarget = InsertTargetForChat;          // S6.83o
        f.Moved += (right, bottom, width, height) => KeepPlace(FloatPlace with { Right = right, Bottom = bottom, Width = width, Height = f.Pinned ? FloatPlace.Height : height });
        f.PinRequested += pin =>
        {
            KeepPlace(FloatPlace with { Pinned = pin });
            PutFloat(pin);
        };
        return f;
    }

    private void KeepPlace(FloatingChatPlace place)
    {
        _floatPlace = place;
        if (!place.Save(_vm.Services.Settings.DataDirectory)) ShowToast(_vm.T("error.write"), FadeToast.ErrorMs, error: true);
    }

    private void PutFloat(bool pinned)
    {
        var f = _float!;
        Unhang(f);
        f.SetPinned(pinned);
        var p = FloatPlace;
        if (pinned) _floatSide.Child = f;
        else _floatLayer.Children.Add(f);
        _floatSide.IsVisible = pinned;          // unpinned: the page has the whole width again
        f.IsVisible = true;
        f.Place(p.Right, p.Bottom, p.Width, p.Height);
        Dispatcher.UIThread.Post(() => { if (f.Parent is not null) f.Place(p.Right, p.Bottom, p.Width, p.Height); }, DispatcherPriority.Loaded);          // inside the page once it has a size
    }

    private void Unhang(FloatingChatPanel f)
    {
        if (ReferenceEquals(_floatSide.Child, f)) _floatSide.Child = null;
        _floatLayer.Children.Remove(f);
    }

    /// <summary>Another window: its own floating chat over its page (the same conversation; not pinned there).</summary>
    private void ToggleFloatingChatIn(ExtraWindow x)
    {
        if (FloatingChatIn(x.Window) is { } shown)
        {
            x.Holder.Children.Remove(shown);
            shown.IsVisible = false;
            return;
        }
        if (!_floatsElsewhere.TryGetValue(x.Window, out var f))
        {
            FloatingChatPanel? made = null;
            made = f = new FloatingChatPanel(_vm.HomeChat, _vm.T, () => ShownForChat(PageOf(x.Window), main: false),
                () => { x.Holder.Children.Remove(made!); _vm.Navigate(ShellViewModel.Home); _window?.Activate(); },
                () => x.Holder.Children.Remove(made!), text => x.Toast.Show(text), pinnable: false);
            _floatsElsewhere[x.Window] = f;
            x.Window.Closed += (_, _) => _floatsElsewhere.Remove(x.Window);
            f.SetPinned(false);
        }
        f.IsVisible = true;
        x.Holder.Children.Insert(1, f);
        var p = FloatPlace;
        f.Place(p.Right, p.Bottom, p.Width, p.Height);
        _ = f.Opened();
    }

    /// <summary>What the page shows that is not the editor: a note's text, the names of the files chosen in 檔案總管, else the page.</summary>
    private ChatAttachment? ShownElsewhere(Control? page, bool main)
    {
        var note = page is DuplexScanPDF.Notes.UI.Views.NoteDetailView { DataContext: DuplexScanPDF.Notes.UI.ViewModels.NoteDetailViewModel inWindow } ? inWindow
            : main && _vm.CurrentKey == ShellViewModel.NotesKey ? _vm.Notes?.Detail : null;
        if (note is not null)
        {
            string name = note.Entry.Title.Length > 0 ? note.Entry.Title : Path.GetFileNameWithoutExtension(note.Entry.Path);
            return CutForChat(name, string.Join("\n\n", note.Pages.Select(p => p.FlowText).Where(t => t.Length > 0)));
        }
        var files = page is Explorer.ExplorerPage explorer ? explorer.ViewModel : main && _vm.CurrentKey == ShellViewModel.ExplorerKey ? _vm.Explorer : null;
        if (files is { Selected.Count: > 0 } chosen)
            return new ChatAttachment(string.Format(CultureInfo.CurrentCulture, _vm.T("chat.float.files"), chosen.Selected.Count), "files",
                string.Join("\n", chosen.Selected.Take(200).Select(s => s.FullPath)));
        return main ? _vm.PageAttachment() : null;
    }

    /// <summary>Text as an attachment; longer than one question takes: cut, and the card says so.</summary>
    private static ChatAttachment CutForChat(string name, string text) =>
        new(name, "text", text.Length <= ChatModelClient.MaxTurnAttachmentChars ? text : text[..ChatModelClient.MaxTurnAttachmentChars] + ChatModelClient.Cut);

    private string Said(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, _vm.T(key), args);
}
