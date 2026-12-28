using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

// S6.70 (spec _handoff/S6_67_PHASE2_CHAT_SPEC_zh_TW.md 3.3, 3.4; J2, J5, J7 A): a tool's card answered with the keyboard, a reason with 不同意,
// a command changed and asked again, the sample card of /guide, and 等你回答.
// The keys are Leaf Stem's (GuidanceKeyboardNavigator: ↑↓ round, a number once chooses and twice does it, Enter, Esc, E); they are written
// here again because the chat may not use LeafStem (T610).
public sealed partial class HomeChatView
{
    /// <summary>What a card's choices do: 同意, 不同意 (with a reason, maybe empty), and a command changed (null: not offered).</summary>
    private sealed record CardActs(Action Yes, Action<string> No, Action<string>? Edit);

    /// <summary>The numbered choices of a card, with the keyboard (focusable; the keys only while it has the focus).</summary>
    private Control CardChoices(int i, ChatLine line, string what, CardActs acts, string command)
    {
        var keys = new Border { Name = Names.ToolKeys(i), Focusable = true, CornerRadius = new CornerRadius(10), Padding = new Thickness(4), BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent };
        AutomationProperties.SetName(keys, string.Format(System.Globalization.CultureInfo.CurrentCulture, _t("chat.card.keys"), what));
        // 理由 (E) and the changed command (3): one line each, under the choices
        var reason = new TextBox { Name = Names.ToolReason(i), MaxLength = HomeChatViewModel.MaxReason, PlaceholderText = _t("chat.card.reason"), IsVisible = false, TextWrapping = TextWrapping.Wrap, Text = line.ReasonDraft };
        AutomationProperties.SetName(reason, _t("chat.card.reason"));
        var edit = new TextBox
        {
            Name = Names.ToolEditBox(i), MaxLength = HomeChatViewModel.MaxCommand, Text = line.EditDraft ?? command, IsVisible = false, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 140,
            FlowDirection = FlowDirection.LeftToRight, FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
        };
        AutomationProperties.SetName(edit, _t("chat.card.edit.box"));
        var editLabel = ChatLook.Text(_t("chat.card.edit.box"), LeafMetrics.Small, "Muted", wrap: true);
        editLabel.IsVisible = false;
        var options = new List<Button>();
        options.AddRange(
        [
            ChatLook.Button(Names.ToolYes(i), _t("chat.tool.yes") + "：" + what, ChatLook.Text("1  " + _t("chat.tool.yes"), LeafMetrics.Body, "OnAccent", FontWeight.SemiBold), "primary", () => Choose(0)),
            ChatLook.Button(Names.ToolNo(i), _t("chat.tool.no") + "：" + what, ChatLook.Text("2  " + _t("chat.tool.no"), LeafMetrics.Body), "chip", () => Choose(1)),
        ]);
        if (acts.Edit is not null)
            options.Add(ChatLook.Button(Names.ToolEdit(i), _t("chat.card.edit") + "：" + what, ChatLook.Text("3  " + _t("chat.card.edit"), LeafMetrics.Body), "chip", () => Choose(2)));
        // codex670 #3: the keys are the card's own; a button never has them (Enter would press the one that has the focus)
        foreach (var o in options) o.Focusable = false;
        var row = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 6 };
        foreach (var o in options) row.Children.Add(o);
        var hint = ChatLook.Text(_t(acts.Edit is null ? "chat.card.hint" : "chat.card.hint.cli"), LeafMetrics.Label, "Muted", wrap: true);
        hint.Name = Names.ToolHint(i);
        hint.HorizontalAlignment = HorizontalAlignment.Right;
        var parts = new StackPanel { Spacing = 6, Children = { row, hint, reason, editLabel, edit } };
        keys.Child = parts;
        int lastNumber = -1;

        void Mark()
        {
            bool inside = keys.IsKeyboardFocusWithin;
            for (int k = 0; k < options.Count; k++)
            {
                options[k].BorderThickness = new Thickness(k == line.Choice && inside ? 2 : options[k].Classes.Contains("primary") ? 0 : 1);
                if (k == line.Choice && inside) options[k][!Button.BorderBrushProperty] = ChatLook.Res("Text");
                else options[k].ClearValue(Button.BorderBrushProperty);
            }
            keys.BorderBrush = Brushes.Transparent;
            if (inside) keys[!Border.BorderBrushProperty] = ChatLook.Res("Accent");
        }
        void Choose(int k)
        {
            if (k == 0 && edit.IsVisible) return;          // codex670 #2: while the command is being changed, the old one is not agreed to
            line.Choice = k;
            switch (k)
            {
                case 0: acts.Yes(); break;
                case 1: acts.No(""); break;
                default: OpenEdit(); break;
            }
        }
        void OpenReason()
        {
            CloseEdit();
            reason.IsVisible = true;
            line.Open = "reason";
            reason.Focus();
        }
        void OpenEdit()
        {
            reason.IsVisible = false;
            editLabel.IsVisible = edit.IsVisible = true;
            options[0].IsEnabled = false;
            line.Open = "edit";
            edit.Focus();
            edit.CaretIndex = edit.Text?.Length ?? 0;
        }
        void CloseEdit()
        {
            editLabel.IsVisible = edit.IsVisible = false;
            options[0].IsEnabled = true;
            if (line.Open == "edit") line.Open = "";
        }
        // codex670 #8: drawn again: what was being written stays
        reason.TextChanged += (_, _) => line.ReasonDraft = reason.Text ?? "";
        edit.TextChanged += (_, _) => line.EditDraft = edit.Text;
        if (line.Open == "reason") reason.IsVisible = true;
        else if (line.Open == "edit" && acts.Edit is not null) { editLabel.IsVisible = edit.IsVisible = true; options[0].IsEnabled = false; }
        keys.PropertyChanged += (_, e) => { if (e.Property == InputElement.IsKeyboardFocusWithinProperty) Mark(); };
        keys.AddHandler(PointerPressedEvent, (_, e) => { if (e.Source is not TextBox) keys.Focus(); }, RoutingStrategies.Tunnel, handledEventsToo: true);
        keys.KeyDown += (_, e) =>
        {
            // the boxes have their own keys; nothing while a word is being chosen (輸入法)
            if (e.Handled || e.Source is TextBox || e.Key == Key.ImeProcessed || e.KeyModifiers != KeyModifiers.None) return;
            // codex670 #1: a key held down repeats; only a new press answers (a held 1 or Enter never agrees by itself)
            if (_repeat && e.Key is not (Key.Up or Key.Down)) { e.Handled = true; return; }
            int n = e.Key is >= Key.D1 and <= Key.D9 ? e.Key - Key.D0 : e.Key is >= Key.NumPad1 and <= Key.NumPad9 ? e.Key - Key.NumPad0 : 0;
            switch (e.Key)
            {
                case Key.Up:
                    line.Choice = line.Choice <= 0 ? options.Count - 1 : line.Choice - 1;
                    lastNumber = -1;
                    break;
                case Key.Down:
                    line.Choice = line.Choice >= options.Count - 1 ? 0 : line.Choice + 1;
                    lastNumber = -1;
                    break;
                case Key.Enter:
                    lastNumber = -1;
                    Choose(line.Choice);
                    break;
                case Key.Escape:
                    Choose(1);
                    break;
                case Key.E:
                    OpenReason();
                    break;
                case var _ when n >= 1 && n <= options.Count:
                    // Leaf Stem's safe choice: the first press chooses, the same number again does it
                    bool twice = line.Choice == n - 1 && lastNumber == n - 1;
                    line.Choice = n - 1;
                    lastNumber = twice ? -1 : n - 1;
                    if (twice) Choose(n - 1);
                    break;
                default:
                    return;
            }
            e.Handled = true;
            Mark();
        };
        reason.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.ImeProcessed || Composing(reason)) return;
            if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                e.Handled = true;
                if (!_repeat) acts.No(reason.Text ?? "");
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                reason.IsVisible = false;
                line.Open = "";
                keys.Focus();
            }
        }, RoutingStrategies.Tunnel);
        edit.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.ImeProcessed || Composing(edit)) return;
            if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                e.Handled = true;
                if (!_repeat && (edit.Text ?? "").Trim().Length > 0) acts.Edit?.Invoke(edit.Text ?? "");
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseEdit();
                keys.Focus();
            }
        }, RoutingStrategies.Tunnel);
        Mark();
        return keys;
    }

    /// <summary>The acts of a real card: through the view model.</summary>
    private CardActs ActsOf(ChatLine line) => new(() => _vm.Decide(line, true), why => _vm.Decide(line, false, why),
        line.Tool is "cli.run" or ChatMemoryTool.Action ? command => { if (!_vm.Edit(line, command)) Say("chat.card.edit.bad"); } : null);          // S6.LH4: a proposal's words too

    /// <summary>The command on a command's card (after the shell and the folder).</summary>
    private static string CommandOf(ChatLine line) => line.Tool is "cli.run" or ChatMemoryTool.Action && line.ToolInput.IndexOf("\n\n", StringComparison.Ordinal) is var at and >= 0 ? line.ToolInput[(at + 2)..] : "";

    // ---------------------------------------------------------------- J7 A: who takes the keys when a card comes

    private readonly HashSet<ChatLine> _offered = new(ReferenceEqualityComparer.Instance);
    private bool _waited;

    /// <summary>The card's choices that wait, as drawn (null: none).</summary>
    private Border? WaitingKeys()
    {
        for (int i = _vm.Lines.Count - 1; i >= 0; i--)
            if (_vm.Lines[i] is { Role: "tool", ToolState: "asking", Decision.Task.IsCompleted: false })
                return this.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == Names.ToolKeys(i));
        return null;
    }

    /// <summary>A word is being chosen in the input (輸入法): it is not taken away.</summary>
    private bool Composing() => Composing(_input);

    private static bool Composing(TextBox box) => box.GetVisualDescendants().OfType<TextPresenter>().Any(p => !string.IsNullOrEmpty(p.PreeditText));

    // codex670 #1: the keys held down now (a repeat of one is not a new press)
    private readonly HashSet<Key> _held = [];
    private bool _repeat;
    private Window? _heldIn;

    private void TrackHeld()
    {
        // on the window: a key let go after the focus left the page is seen too
        AttachedToVisualTree += (_, _) =>
        {
            Unhold();
            _heldIn = TopLevel.GetTopLevel(this) as Window;
            if (_heldIn is null) return;
            _heldIn.Deactivated += LetGo;
            _heldIn.AddHandler(KeyDownEvent, HeldDown, RoutingStrategies.Tunnel, handledEventsToo: true);
            _heldIn.AddHandler(KeyUpEvent, HeldUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        };
        DetachedFromVisualTree += (_, _) => Unhold();
    }

    private void Unhold()
    {
        _held.Clear();
        _repeat = false;
        if (_heldIn is null) return;
        _heldIn.Deactivated -= LetGo;
        _heldIn.RemoveHandler(KeyDownEvent, HeldDown);
        _heldIn.RemoveHandler(KeyUpEvent, HeldUp);
        _heldIn = null;
    }

    private void HeldDown(object? sender, KeyEventArgs e) => _repeat = !_held.Add(e.Key);

    private void HeldUp(object? sender, KeyEventArgs e)
    {
        _held.Remove(e.Key);
        _repeat = false;
    }

    /// <summary>The window lost the keyboard: what was held is not known any more.</summary>
    private void LetGo(object? sender, EventArgs e) => _held.Clear();

    /// <summary>codex670 #9: the focus is on a card (its own Esc first).</summary>
    private static bool InCard(object? source) =>
        source is Visual v && v.GetSelfAndVisualAncestors().OfType<Border>().Any(b => b.Name?.StartsWith("HomeChatToolKeys", StringComparison.Ordinal) == true);

    /// <summary>After each drawing: a new card takes the keys when the input is empty (J7 A); 等你回答 in the list when it changed.</summary>
    private void AfterShow()
    {
        bool waits = _vm.WaitsForYou;
        if (waits != _waited)
        {
            _waited = waits;
            ShowFolders();
        }
        if (!waits) { _offered.Clear(); return; }
        var line = _vm.Lines.LastOrDefault(l => l is { Role: "tool", ToolState: "asking" });
        if (line is null || !_offered.Add(line)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsEffectivelyVisible || WaitingKeys() is not { } keys) return;
            keys.BringIntoView();
            // codex670 #4: not from /guide's card or a panel over the page; only from the input or the lines
            if (_slashForm.IsVisible || _overlay.IsVisible) return;
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
            bool here = focused is null || ReferenceEquals(focused, _input) || (_lines.IsVisualAncestorOf(focused) && focused is not TextBox && !InCard(focused));
            if (here && (_input.Text ?? "").Length == 0 && !Composing()) keys.Focus();
        }, DispatcherPriority.Background);
    }

    /// <summary>S6.70 (spec 3.4): back on this page while a card waits: it is shown.</summary>
    private void ShowWaitingCard() => Dispatcher.UIThread.Post(() => WaitingKeys()?.BringIntoView(), DispatcherPriority.Background);

    /// <summary>Tab in the input: to the card that waits (J7 A).</summary>
    private bool TabToCard()
    {
        if (Composing() || WaitingKeys() is not { } keys) return false;
        keys.BringIntoView();
        return keys.Focus();
    }

    // ---------------------------------------------------------------- J2 A: /guide, a sample card to try the keys on

    /// <summary>A sample command card over the input: the keys work as on a real one; nothing is run, nothing is saved or sent.</summary>
    internal void ShowGuide()
    {
        CloseOverlay();
        _slash.IsVisible = false;
        _toolForm++;
        _input.Text = "";
        _slashForm.Children.Clear();
        var sample = new ChatLine("tool", "") { Tool = "cli.run", Risk = "R3", ToolState = "asking" };
        var said = ChatLook.Text("", LeafMetrics.Small, "AccentText", wrap: true);
        said.Name = Names.GuideSaid;
        void Did(string text)
        {
            said.Text = text;
            AutomationProperties.SetName(said, text);
        }
        string command = "Get-ChildItem";
        var choices = CardChoices(GuideIndex, sample, _t("chat.guide.what"), new CardActs(
            () => Did(string.Format(System.Globalization.CultureInfo.CurrentCulture, _t("chat.guide.did"), _t("chat.tool.yes"))),
            why => Did(why.Trim().Length > 0 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, _t("chat.guide.reason"), why.Trim()) : string.Format(System.Globalization.CultureInfo.CurrentCulture, _t("chat.guide.did"), _t("chat.tool.no"))),
            changed => Did(string.Format(System.Globalization.CultureInfo.CurrentCulture, _t("chat.guide.edited"), changed.Trim()))), command);
        var close = ChatLook.Button(Names.GuideClose, _t("chat.guide.close"), ChatIcons.Of("x", 14, "Muted"), "icon", () => { _slashForm.IsVisible = false; _input.Focus(); });
        var head = new DockPanel { Children = { close, ChatLook.Text(_t("chat.guide.title"), LeafMetrics.Small, "Text", FontWeight.SemiBold, wrap: true) } };
        DockPanel.SetDock(close, Dock.Right);
        var exact = ChatLook.Text(command, LeafMetrics.Small, "Text");
        exact.FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace");
        exact.FlowDirection = FlowDirection.LeftToRight;
        var card = new Border { Name = Names.Guide, Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = new StackPanel { Spacing = 6, Children = { head, exact, choices, said } } };
        card[!Border.BackgroundProperty] = ChatLook.Res("AccentSoft");
        card[!Border.BorderBrushProperty] = ChatLook.Res("Accent");
        _slashForm.Children.Add(card);
        _slashForm.IsVisible = true;
        Dispatcher.UIThread.Post(() => choices.Focus(), DispatcherPriority.Background);
    }

    /// <summary>The sample card's number in the names (no line has it).</summary>
    private const int GuideIndex = 9999;
}
