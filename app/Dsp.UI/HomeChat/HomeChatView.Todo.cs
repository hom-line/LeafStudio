using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.LH3 (spec _handoff/S6_LH3_CHAT_TODO_STEER_SPEC_zh_TW.md, D4, D7, D9, D11, D13, D14 A): the to-do card, what waits above the input,
/// 插話 and the grey suggestion.</summary>
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public static string Todo(int line) => "HomeChatTodo" + N(line);
        public static string TodoItem(int line, int item) => "HomeChatTodo" + N(line) + "Item" + N(item);
        public static string Queued(int i) => "HomeChatQueued" + N(i);
        public static string Unqueue(int i) => "HomeChatUnqueue" + N(i);
        public static string SteerOnCard(int line) => "HomeChatSteerOnCard" + N(line);
        public const string Steer = "HomeChatSteer", SteerLater = "HomeChatSteerLater", QueuePanel = "HomeChatQueue", QueueGo = "HomeChatQueueGo";
        public static string SteerLabel(int line) => "HomeChatSteerLabel" + N(line);
    }

    private readonly StackPanel _queued = new() { Name = Names.QueuePanel, Spacing = 4 };
    private SplitButton? _steerButton;
    private string _placeholder = "";
    /// <summary>Alt+Enter: what is typed waits for the end of the answer (D7 A).</summary>
    private bool _laterKey;

    /// <summary>D4 A: the answer's list, its items marked; it can be folded.</summary>
    private Control TodoCard(int i, ChatLine line)
    {
        var items = line.Todos ?? [];
        string title = string.Format(CultureInfo.CurrentCulture, _t("chat.todo.title"), items.Count(t => t.Status == ChatTodos.Done), items.Count);
        var list = new StackPanel { Spacing = 3 };
        for (int k = 0; k < items.Count; k++)
        {
            var t = items[k];
            string mark = t.Status switch { ChatTodos.Doing => "▶", ChatTodos.Done => "☑", ChatTodos.Cancelled => "☒", _ => "☐" };
            var words = ChatLook.Text(t.Content, LeafMetrics.Small + 1, t.Status is ChatTodos.Done or ChatTodos.Cancelled ? "Muted" : "Text",
                t.Status == ChatTodos.Doing ? FontWeight.SemiBold : FontWeight.Normal, wrap: true);
            if (t.Status == ChatTodos.Cancelled) words.TextDecorations = TextDecorations.Strikethrough;
            var row = new DockPanel { Name = Names.TodoItem(i, k), LastChildFill = true };
            var markText = ChatLook.Text(mark, LeafMetrics.Small + 1, t.Status == ChatTodos.Doing ? "Accent" : "Muted");
            markText.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(markText, Dock.Left);
            row.Children.AddRange([markText, words]);
            AutomationProperties.SetName(row, _t("chat.todo.s." + t.Status) + "：" + t.Content);
            list.Children.Add(row);
        }
        if (items.Count == 0) list.Children.Add(ChatLook.Text(_t("chat.todo.empty"), LeafMetrics.Small, "Muted"));
        var fold = new Expander
        {
            Name = Names.Todo(i), Header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { ChatIcons.Of("check", 15, "Accent"), ChatLook.Text(title, LeafMetrics.Small, "Text", FontWeight.SemiBold) } },
            Content = list, IsExpanded = true, HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(12), MaxWidth = BarWidth,
        };
        AutomationProperties.SetName(fold, title);
        return fold;
    }

    /// <summary>D11 A: what waits, above the input: a press takes it back to be changed, ✕ takes it away; 繼續 when it paused.</summary>
    private void ShowQueued()
    {
        _queued.Children.Clear();
        var queued = _vm.Queued;
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        for (int i = 0; i < queued.Count; i++)
        {
            int at = i;
            var q = queued[i];
            string shown = q.Text.ReplaceLineEndings(" ");
            if (shown.Length > 40) shown = shown[..40] + "…";
            string said = string.Format(CultureInfo.CurrentCulture, _t(q.Steer ? "chat.steer.chip" : "chat.queue.chip"), shown);
            var take = ChatLook.Button(Names.Queued(i), _t("chat.queue.edit") + "：" + q.Text, ChatLook.Text(said, LeafMetrics.Small, "AccentText"), "chip", () =>
            {
                if (_vm.Unqueue(at) is { } text) TakeBack(text);
            });
            var x = ChatLook.Button(Names.Unqueue(i), _t("chat.queue.remove") + "：" + q.Text, ChatIcons.Of("x", 12), "icon", () => _vm.Unqueue(at));
            (x.Width, x.Height) = (22, 22);
            var chip = new Border
            {
                Padding = new Thickness(4, 1, 3, 1), Margin = new Thickness(0, 0, 6, 4), CornerRadius = new CornerRadius(999),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { take, x } },
            };
            chip[!Border.BackgroundProperty] = ChatLook.Res("AccentSoft");
            wrap.Children.Add(chip);
        }
        if (queued.Count > 0) _queued.Children.Add(wrap);
        if (_vm.QueuePaused && queued.Count > 0)
            _queued.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    ChatLook.Text(_t("chat.queue.paused"), LeafMetrics.Small, "Red"),
                    ChatLook.Button(Names.QueueGo, _t("chat.queue.resume"), ChatLook.Text(_t("chat.queue.resume"), LeafMetrics.Small), "chip", Resume),
                },
            });
        _queued.IsVisible = _queued.Children.Count > 0;
    }

    /// <summary>繼續: a cloud model asks first (S6.48), as 送出 does.</summary>
    private void Resume()
    {
        if (!CloudReady(Resume)) return;
        _vm.Resume();
    }

    /// <summary>Taken back from the queue, or given back at 停止 (D12 A): after what is in the input.</summary>
    private void TakeBack(string text)
    {
        string now = _input.Text ?? "";
        _input.Text = now.Trim().Length == 0 ? text : now.TrimEnd() + "\n" + text;
        _input.CaretIndex = _input.Text.Length;
        _input.Focus();
    }

    private void PutBackWords(string text) => TakeBack(text);

    /// <summary>D7 A: 插話 by the stop button (its menu: 排到後面).</summary>
    private SplitButton MakeSteerButton()
    {
        var later = new MenuItem { Name = Names.SteerLater, Header = _t("chat.steer.later") };
        later.Click += (_, _) => QueueTyped(true);
        _steerButton = new SplitButton
        {
            Name = Names.Steer, Content = ChatLook.Text(_t("chat.steer.button"), LeafMetrics.Small), Flyout = new MenuFlyout { Items = { later } },
            VerticalAlignment = VerticalAlignment.Bottom, IsVisible = false, Padding = new Thickness(10, 4),
        };
        _steerButton.Click += (_, _) => QueueTyped(false);
        AutomationProperties.SetName(_steerButton, _t("chat.steer.button"));
        ToolTip.SetTip(_steerButton, _t("chat.steer.tip"));
        return _steerButton;
    }

    /// <summary>What is typed waits: as an interjection, or (<paramref name="later"/>) for the end of the answer. False when it cannot.</summary>
    private bool QueueTyped(bool later)
    {
        string typed = _input.Text ?? "";
        if (typed.Trim().Length == 0 || Composing()) return false;
        if (later ? _vm.Later(typed) : _vm.Interject(typed))
        {
            _input.Text = "";
            return true;
        }
        if (_vm.CanQueue && _vm.QueueFull) Say("chat.queue.full");
        return false;
    }

    /// <summary>D7, D13 A: the input's grey words: while an answer comes, how to interject; after one, the suggestion (Tab takes it).</summary>
    private void ShowSteerAndGhost()
    {
        if (_placeholder.Length == 0) _placeholder = _input.PlaceholderText ?? "";
        _input.PlaceholderText = _vm.CanQueue ? _t("chat.steer.placeholder")
            : _vm.Ghost is { Length: > 0 } ghost ? string.Format(CultureInfo.CurrentCulture, _t("chat.ghost.hint"), ghost) : _placeholder;
        if (_steerButton is { } steer) steer.IsVisible = _vm.CanQueue && (_input.Text ?? "").Trim().Length > 0;
    }

    /// <summary>D14 A: Tab takes the suggestion into the empty input (not while a word is being put together).</summary>
    private bool TakeGhost()
    {
        if (Composing() || (_input.Text ?? "").Length > 0 || _vm.Ghost.Length == 0) return false;
        _input.Text = _vm.TakeGhost();
        _input.CaretIndex = _input.Text.Length;
        return true;
    }
}
