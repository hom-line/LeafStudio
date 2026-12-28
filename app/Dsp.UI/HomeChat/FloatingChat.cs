using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.83n (P1 A): where the floating Leaf Chat was: its distance from the window's right and bottom edges, its size, and
/// whether it was pinned to the right. Kept in Leaf Studio's data folder (floating_chat.json).</summary>
public sealed record FloatingChatPlace(double Right, double Bottom, double Width, double Height, bool Pinned)
{
    public const string FileName = "floating_chat.json";
    public const double MinW = 320, MinH = 360, DefaultW = 420, DefaultH = 560, Gap = 16, MaxW = 900;
    public static readonly FloatingChatPlace Default = new(Gap, Gap, DefaultW, DefaultH, false);

    public static FloatingChatPlace Load(string? folder)
    {
        if (folder is null) return Default;
        try
        {
            string path = Path.Combine(folder, FileName);
            if (!File.Exists(path) || new FileInfo(path).Length > 4096) return Default;
            var p = JsonSerializer.Deserialize<FloatingChatPlace>(File.ReadAllText(path));
            return p is null || !double.IsFinite(p.Right + p.Bottom + p.Width + p.Height) ? Default
                : p with { Right = Math.Max(0, p.Right), Bottom = Math.Max(0, p.Bottom), Width = Math.Clamp(p.Width, MinW, MaxW), Height = Math.Max(MinH, p.Height) };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return Default; }
    }

    /// <summary>False when it could not be written (the place is then only kept until Leaf Studio closes).</summary>
    public bool Save(string? folder)
    {
        if (folder is null) return false;
        try
        {
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, FileName), temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>S6.83o (P8 A): where an answer can go: the text the person was in last. <see cref="CanWrite"/> false: 唯讀 (only 複製);
/// <see cref="Put"/> puts the text as if typed there (its own 復原 takes it back): replacing the selection, or after it.</summary>
public sealed record ChatInsertTarget(bool CanWrite, bool HasSelection, Action<string, bool> Put);

/// <summary>S6.83n (spec _handoff/S6_83n_FLOATING_CHAT_SPEC_zh_TW.md, P1-P5, P7, P9 A): Leaf Chat floating over a page. It is the
/// home page's conversation (the same view-model: what is asked here is there too); the model menu has the local models and the
/// person's cloud models; what is attached is on cards first (× takes one away), and only 送出 sends. Nothing is sent by itself.</summary>
public sealed class FloatingChatPanel : Border
{
    public static class Names
    {
        public const string View = "FloatingChat", Header = "FloatingChatHeader", Title = "FloatingChatTitle", Model = "FloatingChatModel",
            New = "FloatingChatNew", Home = "FloatingChatHome", Pin = "FloatingChatPin", Close = "FloatingChatClose", Lines = "FloatingChatLines",
            Cards = "FloatingChatCards", Attach = "FloatingChatAttach", CloudBar = "FloatingChatCloudBar", Consent = "FloatingChatConsent",
            Agree = "FloatingChatAgree", Note = "FloatingChatNote", Input = "FloatingChatInput", Send = "FloatingChatSend", Stop = "FloatingChatStop",
            Grip = "FloatingChatGrip", Empty = "FloatingChatEmpty";
        public static string Card(int i) => "FloatingChatCard" + HomeChatView.Names.N(i);
        public static string Remove(int i) => "FloatingChatRemove" + HomeChatView.Names.N(i);
        public static string Copy(int i) => "FloatingChatCopy" + HomeChatView.Names.N(i);
        public static string Decide(int i) => "FloatingChatDecide" + HomeChatView.Names.N(i);
        public static string Insert(int i) => "FloatingChatInsert" + HomeChatView.Names.N(i);          // S6.83o
        public const string InsertReplace = "FloatingChatInsertReplace", InsertAfter = "FloatingChatInsertAfter";
    }

    private readonly HomeChatViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly Func<Task<ChatAttachment?>> _shown;
    private readonly Action _home, _hide;
    private readonly Action<string> _say;
    private readonly StackPanel _lines = new() { Name = Names.Lines, Spacing = 10, Margin = new Thickness(12, 8) };
    private readonly ScrollViewer _scroll;
    private readonly WrapPanel _cards = new() { Name = Names.Cards, Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
    private readonly ComboBox _model = new() { Name = Names.Model, MinWidth = 140, MaxWidth = 220, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _cloud, _note, _empty;
    private readonly Border _consent;
    private readonly TextBlock _consentText;
    private readonly TextBox _input;
    private readonly Button _send, _stop, _pin;
    private readonly Border _grip;
    private SelectableTextBlock? _streaming;
    private bool _choosing, _pinned;
    private Point? _drag, _resize;

    /// <summary>S6.83o (P8 A): where 插入 puts an answer (null: nowhere, only 複製).</summary>
    public Func<ChatInsertTarget?>? InsertTarget { get; set; }

    /// <summary>The choice 取代選取／插在後面 while it is open (tests).</summary>
    internal MenuFlyout? InsertChoice { get; private set; }

    /// <summary>The place changed by dragging or resizing (the host keeps it).</summary>
    public event Action<double, double, double, double>? Moved;

    /// <summary>釘在右邊／取消釘選 was pressed: true to pin.</summary>
    public event Action<bool>? PinRequested;

    /// <param name="shown">What the page shows now, as an attachment (null: nothing to attach).</param>
    /// <param name="home">Leaf Chat on the home page.</param>
    /// <param name="hide">收起 (Esc).</param>
    /// <param name="say">A short fading line (已複製, 已附上, …).</param>
    public FloatingChatPanel(HomeChatViewModel vm, Func<string, string> t, Func<Task<ChatAttachment?>> shown, Action home, Action hide, Action<string> say, bool pinnable = true)
    {
        _vm = vm;
        _t = t;
        _shown = shown;
        _home = home;
        _hide = hide;
        _say = say;
        Name = Names.View;
        ChatLook.ApplyTo(this);
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        BoxShadow = ChatLook.Soft;
        ClipToBounds = true;
        this[!BackgroundProperty] = ChatLook.Res("Page");
        this[!BorderBrushProperty] = ChatLook.Res("LineStrong");
        AutomationProperties.SetName(this, t("chat.float.title"));

        // the header: drag it to move
        var title = ChatLook.Text(t("chat.float.title"), LeafMetrics.Body + 1, weight: FontWeight.SemiBold);
        title.Name = Names.Title;
        AutomationProperties.SetName(_model, t("chat.float.model"));
        ToolTip.SetTip(_model, t("chat.float.model"));
        _model.SelectionChanged += (_, _) => _ = ChooseModel();
        var newChat = ChatLook.Button(Names.New, t("chat.float.new"), ChatIcons.Of("plus", 16), "icon", () => { if (!_vm.Answering) _vm.New(); });
        var toHome = ChatLook.Button(Names.Home, t("chat.float.home"), ChatIcons.Of("right", 16), "icon", () => { _home(); _say(_t("chat.float.homed")); });
        _pin = ChatLook.Button(Names.Pin, t("chat.float.pin"), ChatIcons.Of("pin", 16), "icon", () => PinRequested?.Invoke(!_pinned));
        _pin.IsVisible = pinnable;
        var close = ChatLook.Button(Names.Close, t("chat.float.close"), ChatIcons.Of("x", 16), "icon", () => _hide());
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _model, newChat, toHome, _pin, close } };
        var head = new DockPanel { Name = Names.Header, Margin = new Thickness(12, 8, 6, 8), Background = Brushes.Transparent };
        DockPanel.SetDock(tools, Dock.Right);
        head.Children.Add(tools);
        head.Children.Add(title);
        ToolTip.SetTip(title, t("chat.float.move"));
        head.Cursor = new Cursor(StandardCursorType.SizeAll);
        tools.Cursor = Cursor.Default;
        head.PointerPressed += (_, e) =>
        {
            if (_pinned || e.Source is Visual v && v.FindAncestorOfType<Button>(includeSelf: true) is not null || e.Source is Visual c && c.FindAncestorOfType<ComboBox>(includeSelf: true) is not null) return;
            _drag = e.GetPosition(Parent as Visual);
            e.Pointer.Capture(head);
        };
        head.PointerMoved += (_, e) =>
        {
            if (_drag is not { } from || Parent is not Visual host) return;
            var now = e.GetPosition(host);
            _drag = now;
            Place(Margin.Right - (now.X - from.X), Margin.Bottom - (now.Y - from.Y), Width, Height);
        };
        head.PointerReleased += (_, e) => { if (_drag is null) return; _drag = null; e.Pointer.Capture(null); Moved?.Invoke(Margin.Right, Margin.Bottom, Width, Height); };

        _empty = ChatLook.Text(t("chat.float.empty"), LeafMetrics.Small, "Muted", wrap: true);
        _empty.Name = Names.Empty;
        _empty.Margin = new Thickness(14, 12);
        _scroll = new ScrollViewer { Content = _lines, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        // the cloud's red line, the agreement, the cards, the box
        _cloud = ChatLook.Text("", LeafMetrics.Small, "Red", wrap: true);
        _cloud.Name = Names.CloudBar;
        _cloud.Margin = new Thickness(12, 4, 12, 0);
        _consentText = ChatLook.Text("", LeafMetrics.Small, "Text", wrap: true);
        var agree = ChatLook.Button(Names.Agree, t("chat.cloud.agree"), ChatLook.Text(t("chat.cloud.agree"), LeafMetrics.Small, "OnAccent"), "primary", () =>
        {
            _vm.AgreeCloud();
            _consent!.IsVisible = false;
            SendNow();
        });
        _consent = new Border
        {
            Name = Names.Consent, IsVisible = false, Margin = new Thickness(12, 4), Padding = new Thickness(10, 8), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            Child = new StackPanel { Spacing = 6, Children = { _consentText, agree } },
        };
        _consent[!BorderBrushProperty] = ChatLook.Res("Red");
        _note = ChatLook.Text("", LeafMetrics.Small, "Muted", wrap: true);
        _note.Name = Names.Note;
        _note.Margin = new Thickness(12, 2);
        var attach = ChatLook.Button(Names.Attach, t("chat.float.attach"), ChatLook.IconText("link", t("chat.float.attach"), LeafMetrics.Small), "chip", () => _ = AttachShown(true));
        var cardRow = new StackPanel { Spacing = 6, Margin = new Thickness(12, 4, 12, 0), Children = { _cards, attach } };
        _input = new TextBox
        {
            Name = Names.Input, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 40, MaxHeight = 160, PlaceholderText = t("chat.float.placeholder"),
            [!TextBox.FontSizeProperty] = LeafType.Of(LeafMetrics.Body),
        };
        AutomationProperties.SetName(_input, t("chat.float.placeholder"));
        _input.AddHandler(KeyDownEvent, OnInputKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _input.TextChanged += (_, _) => _note.Text = (_input.Text ?? "").TrimStart().StartsWith('@') ? _t("chat.float.at") : _note.Text == _t("chat.float.at") ? "" : _note.Text;
        _send = ChatLook.Button(Names.Send, t("chat.float.send"), ChatIcons.Of("send", 16, "OnAccent"), "primary", SendNow);
        _stop = ChatLook.Button(Names.Stop, t("chat.float.stop"), ChatIcons.Of("stop", 16), "pill", () => _vm.Stop());
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Bottom, Children = { _stop, _send } };
        var box = new DockPanel { Margin = new Thickness(12, 6, 12, 12) };
        DockPanel.SetDock(buttons, Dock.Right);
        buttons.Margin = new Thickness(6, 0, 0, 0);
        box.Children.Add(buttons);
        box.Children.Add(_input);

        // drag the top-left corner to resize
        _grip = new Border { Name = Names.Grip, Width = 14, Height = 14, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Cursor = new Cursor(StandardCursorType.TopLeftCorner) };
        ToolTip.SetTip(_grip, t("chat.float.resize"));
        _grip.PointerPressed += (_, e) => { _resize = e.GetPosition(Parent as Visual); e.Pointer.Capture(_grip); e.Handled = true; };
        _grip.PointerMoved += (_, e) =>
        {
            if (_resize is not { } from || Parent is not Visual host) return;
            var now = e.GetPosition(host);
            _resize = now;
            Place(Margin.Right, Margin.Bottom, Width - (now.X - from.X), _pinned ? Height : Height - (now.Y - from.Y));
        };
        _grip.PointerReleased += (_, e) => { if (_resize is null) return; _resize = null; e.Pointer.Capture(null); Moved?.Invoke(Margin.Right, Margin.Bottom, Width, Height); };

        var foot = new StackPanel { Children = { _cloud, _consent, cardRow, _note, box } };
        var body = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        body.Children.Add(head);
        body.Children.Add(foot);
        body.Children.Add(new Panel { Children = { _empty, _scroll } });
        Child = new Panel { Children = { body, _grip } };
        AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None) { e.Handled = true; _hide(); } }, Avalonia.Interactivity.RoutingStrategies.Bubble);
        AttachedToVisualTree += (_, _) => { _vm.Changed -= OnChanged; _vm.Changed += OnChanged; Show(false); };
        DetachedFromVisualTree += (_, _) => _vm.Changed -= OnChanged;
    }

    internal TextBox Input => _input;

    /// <summary>Puts it at a distance from the right and bottom edges, at a size (kept inside the host when the host has a size).</summary>
    public void Place(double right, double bottom, double width, double height)
    {
        var host = (Parent as Control)?.Bounds.Size ?? default;
        width = Math.Clamp(width, FloatingChatPlace.MinW, host.Width > FloatingChatPlace.MinW ? Math.Min(FloatingChatPlace.MaxW, host.Width) : FloatingChatPlace.MaxW);
        if (_pinned)
        {
            Width = width;
            Height = double.NaN;
            Margin = new Thickness(0);
            return;
        }
        height = Math.Max(FloatingChatPlace.MinH, host.Height > FloatingChatPlace.MinH ? Math.Min(height, host.Height) : height);
        if (host.Width > 0) right = Math.Clamp(right, 0, Math.Max(0, host.Width - width));
        if (host.Height > 0) bottom = Math.Clamp(bottom, 0, Math.Max(0, host.Height - height));
        (Width, Height) = (width, height);
        Margin = new Thickness(0, 0, Math.Max(0, right), Math.Max(0, bottom));
    }

    /// <summary>Pinned: a column at the right of the page, as tall as it; else floating.</summary>
    public void SetPinned(bool pinned)
    {
        _pinned = pinned;
        HorizontalAlignment = pinned ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        VerticalAlignment = pinned ? VerticalAlignment.Stretch : VerticalAlignment.Bottom;
        CornerRadius = new CornerRadius(pinned ? 0 : 14);
        BoxShadow = pinned ? default : ChatLook.Soft;
        string tip = _t(pinned ? "chat.float.unpin" : "chat.float.pin");
        AutomationProperties.SetName(_pin, tip);
        ToolTip.SetTip(_pin, tip);
    }

    public bool Pinned => _pinned;

    /// <summary>Shown: the models are read again, what the page shows goes on a card (when it is not there already), the box has the focus.</summary>
    public async Task Opened(bool attachShown = true)
    {
        await LoadModels();
        if (attachShown) await AttachShown(false);
        Dispatcher.UIThread.Post(() => _input.Focus(), DispatcherPriority.Input);
    }

    /// <summary>附上目前看的. <paramref name="said"/>: the fading line says how it went.</summary>
    internal async Task AttachShown(bool said)
    {
        var shown = await _shown();
        if (shown is null)
        {
            if (said) _say(_t("chat.float.nothing"));
            return;
        }
        if (_vm.Pending.Any(p => p.Name == shown.Name && p.Text == shown.Text)) return;
        if (_vm.AttachPage(shown) && said) _say(_t("chat.float.attached"));
    }

    // ------------------------------------------------------------------ the model (P7 A)
    private sealed record Choice(string Id, string Text, ChatModelEntry? Local, CloudModel? Cloud)
    {
        public override string ToString() => Text;
    }

    internal async Task LoadModels()
    {
        IReadOnlyList<ChatModelEntry> local;
        try { local = (await _vm.Models()).Models; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { local = []; }
        var choices = local.Where(m => m.Ready).Select(m => new Choice(m.Id, string.Format(CultureInfo.CurrentCulture, _t("chat.float.local"), m.Name), m, null))
            .Concat(_vm.Network.Clouds.Select(c => new Choice(c.ModelId, string.Format(CultureInfo.CurrentCulture, _t("chat.float.cloud"), c.Name), null, c))).ToList();
        _choosing = true;
        try
        {
            _model.ItemsSource = choices;
            _model.SelectedItem = choices.FirstOrDefault(c => c.Id == _vm.Prefs.Model) ?? (_vm.Prefs.Model.Length == 0 ? choices.FirstOrDefault(c => c.Local is not null) : null);
            if (choices.Count == 0) _note.Text = _t("chat.float.nomodel");
        }
        finally { _choosing = false; }
        ShowCloud();
    }

    private async Task ChooseModel()
    {
        if (_choosing || _model.SelectedItem is not Choice c || c.Id == _vm.Prefs.Model) return;
        if (c.Local is { } m) await _vm.UseModel(m);
        else if (c.Cloud is { } cloud) await _vm.UseCloud(cloud);
        ShowCloud();
    }

    private void ShowCloud()
    {
        var c = _vm.CloudNow;
        _cloud.IsVisible = c is not null;
        if (c is null) { _consent.IsVisible = false; return; }
        _cloud.Text = string.Format(CultureInfo.CurrentCulture, _t("chat.cloud.bar"), c.Host) + (_vm.Pending.Count > 0 ? " " + _t("chat.float.cloud.cards") : "")
            + (_vm.Network.Allowed ? "" : " " + _t("chat.web.off"));
        AutomationProperties.SetName(_cloud, _cloud.Text);
    }

    // ------------------------------------------------------------------ asking
    private void OnInputKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
        e.Handled = true;
        SendNow();
    }

    /// <summary>送出: as on the home page, a cloud model only with the network on and this conversation agreed to (asked here).</summary>
    internal void SendNow()
    {
        string text = (_input.Text ?? "").Trim();
        if (text.Length == 0 || _vm.Answering) return;
        if (_vm.Prefs.Model.StartsWith(ChatNetwork.CloudPrefix, StringComparison.Ordinal))
        {
            if (_vm.CloudNow is not { } c) { _note.Text = _t("chat.cloud.gone"); return; }
            if (!_vm.Network.Allowed) { _note.Text = _t("chat.web.off"); return; }
            if (_vm.CloudNeedsConsent)
            {
                _consentText.Text = string.Format(CultureInfo.CurrentCulture, _t("chat.cloud.consent"), c.Name, c.Host);
                _consent.IsVisible = true;
                return;
            }
        }
        if (!_vm.Send(text)) return;
        _input.Text = "";
        _note.Text = "";
    }

    // ------------------------------------------------------------------ the conversation
    private void OnChanged(bool lastOnly) => Dispatcher.UIThread.Post(() => Show(lastOnly));

    private void Show(bool lastOnly)
    {
        _send.IsVisible = !_vm.Answering;
        _stop.IsVisible = _vm.Answering;
        ShowCards();
        ShowCloud();
        if (lastOnly && _streaming is not null && _vm.Lines.LastOrDefault() is { Streaming: true } last)
        {
            _streaming.Text = last.Text;
            _scroll.ScrollToEnd();
            return;
        }
        _streaming = null;
        _lines.Children.Clear();
        _empty.IsVisible = _vm.Lines.Count == 0;
        for (int i = 0; i < _vm.Lines.Count; i++) _lines.Children.Add(Line(_vm.Lines[i], i));
        _scroll.ScrollToEnd();
    }

    private Control Line(ChatLine line, int i)
    {
        if (line.Role == "user")
        {
            var said = new SelectableTextBlock { Text = line.Text, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body) };
            said[!TextBlock.ForegroundProperty] = ChatLook.Res("UserText");
            var stack = new StackPanel { Spacing = 4, Children = { said } };
            foreach (var a in line.Attachments) stack.Children.Add(ChatLook.Text("📎 " + a.Name, LeafMetrics.Small, "UserText"));
            var bubble = new Border { Child = stack, Padding = new Thickness(10, 7), CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 340 };
            bubble[!BackgroundProperty] = ChatLook.Res("UserFrom");
            return bubble;
        }
        // S6.LH3 (D4 A): the to-do list, in one line
        if (line.Role == ChatTodos.Role)
            return ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.todo.title"), (line.Todos ?? []).Count(t => t.Status == ChatTodos.Done), (line.Todos ?? []).Count), LeafMetrics.Small, "Muted");
        if (line.Role == "tool")
        {
            var row = new StackPanel { Spacing = 4, Children = { ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.float.tool"), line.ToolSummary.Length > 0 ? line.ToolSummary : line.Tool), LeafMetrics.Small, "Muted", wrap: true) } };
            if (line is { ToolState: "asking" })
                row.Children.Add(ChatLook.Button(Names.Decide(i), _t("chat.float.decide"), ChatLook.Text(_t("chat.float.decide"), LeafMetrics.Small), "chip", _home));
            return row;
        }
        var answer = new StackPanel { Spacing = 4 };
        if (line.Problem is { } problem) answer.Children.Add(ChatLook.Text(_t(problem), LeafMetrics.Small, "Red", wrap: true));
        if (line.Streaming)
        {
            _streaming = new SelectableTextBlock { Text = line.Text, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body) };
            _streaming[!TextBlock.ForegroundProperty] = ChatLook.Res("Text");
            answer.Children.Add(_streaming);
            answer.Children.Add(ChatLook.Text(_t("chat.float.answering"), LeafMetrics.Small, "Muted"));
            return answer;
        }
        if (line.Text.Length > 0)
        {
            answer.Children.Add(MarkdownView.WithInsert(code => Insert(code), () => MarkdownView.Render(line.Text, _t, Copy)));
            Button? put = null;
            put = ChatLook.Button(Names.Insert(i), _t("chat.float.insert"), ChatIcons.Of("pen", 14), "icon", () => Insert(line.Text, anchor: put));
            answer.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 2,
                Children = { ChatLook.Button(Names.Copy(i), _t("chat.float.copy"), ChatIcons.Of("copy", 14), "icon", () => Copy(line.Text)), put },
            });
        }
        return answer;
    }

    /// <summary>S6.83o (P8 A): 插入. Nowhere to put it, or 唯讀: said, nothing changes. With a selection and no choice yet: 取代選取 or
    /// 插在後面 is asked. Null when it was put; else why not ("none", "readonly", "ask").</summary>
    internal string? Insert(string text, bool? replace = null, Control? anchor = null)
    {
        InsertChoice?.Hide();
        InsertChoice = null;
        if (InsertTarget?.Invoke() is not { } target)
        {
            _note.Text = _t("chat.float.insert.none");
            return "none";
        }
        if (!target.CanWrite)
        {
            _note.Text = _t("chat.float.insert.readonly");
            return "readonly";
        }
        if (target.HasSelection && replace is null)
        {
            var menu = new LeafMenuFlyout();
            foreach (var (name, key, yes) in new[] { (Names.InsertReplace, "chat.float.insert.replace", true), (Names.InsertAfter, "chat.float.insert.after", false) })
            {
                var item = new MenuItem { Name = name, Header = _t(key) };
                item.Click += (_, _) => Insert(text, yes);
                menu.Items.Add(item);
            }
            InsertChoice = menu;
            if (anchor is not null) menu.ShowAt(anchor);
            return "ask";
        }
        target.Put(text, replace == true);
        _note.Text = "";
        _say(_t("chat.float.inserted"));
        return null;
    }

    private void Copy(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) _ = clipboard.SetTextAsync(text);
        _say(_t("chat.float.copied"));
    }

    // ------------------------------------------------------------------ the cards (P5 A)
    private void ShowCards()
    {
        _cards.Children.Clear();
        for (int i = 0; i < _vm.Pending.Count; i++)
        {
            var a = _vm.Pending[i];
            int at = i;
            var words = new StackPanel { Spacing = 1, Children = { ChatLook.Text(a.Name, LeafMetrics.Small) } };
            string? more = a.Text.Length == 0 ? _t("chat.float.nameonly")
                : a.Text.EndsWith(ChatModelClient.Cut, StringComparison.Ordinal) ? string.Format(CultureInfo.CurrentCulture, _t("chat.float.cut"), ChatModelClient.MaxTurnAttachmentChars.ToString("N0", CultureInfo.CurrentCulture)) : null;
            if (more is not null) words.Children.Add(ChatLook.Text(more, LeafMetrics.Small - 1, "Muted"));
            var remove = ChatLook.Button(Names.Remove(i), string.Format(CultureInfo.CurrentCulture, _t("chat.float.remove"), a.Name), ChatIcons.Of("x", 12), "icon", () =>
            {
                _vm.Unattach(at);
                _say(_t("chat.float.removed"));
            });
            (remove.Width, remove.Height) = (22, 22);
            var card = new Border
            {
                Name = Names.Card(i), Padding = new Thickness(8, 4, 2, 4), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), MaxWidth = 300,
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { ChatIcons.Of("file", 14, "Muted"), words, remove } },
            };
            card[!BackgroundProperty] = ChatLook.Res("Raised");
            card[!BorderBrushProperty] = ChatLook.Res("Line");
            AutomationProperties.SetName(card, a.Name + (more is null ? "" : "，" + more));
            _cards.Children.Add(card);
        }
        _cards.IsVisible = _vm.Pending.Count > 0;
    }
}
