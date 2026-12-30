using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.44 (spec _handoff/S6_44_V10_HOME_SPEC_zh_TW.md 4): what the home page needs from Leaf Studio.</summary>
/// <param name="Theme">Leaf Studio's theme (ShellSettings.Theme*); <paramref name="SetTheme"/> changes it at once.</param>
/// <param name="OpenSettings">Leaf Studio's 設定 page.</param>
/// <param name="Language">The interface language's name as shown.</param>
/// <param name="Account">ACCOUNT_MENU: the account and sync (null: shown as 訪客, its items do nothing).</param>
/// <param name="OpenChatSettings">ACCOUNT_MENU segment 2 (B4 A): the 設定 page at Leaf Chat's cards (the tab: "general", "hardware",
/// "sampling", or "" for the first).</param>
public sealed record HomeChatHost(Func<string> Theme, Action<string> SetTheme, Action OpenSettings, string Language, HomeAccount? Account = null,
    Action<string>? OpenChatSettings = null)
{
    public static readonly HomeChatHost None = new(() => "system", _ => { }, () => { }, "");
}

/// <summary>S6.42 (Z1, Z2 A), S6.43 (LC1-LC8 A), S6.44 (V1-V9 A): the home page is Leaf Chat, laid out as Leaf WebUI V10: the side bar
/// (brand, 開啟新對話, search, conversations in folders with ⋯, and 模型/知識庫/MCP/技能/設定 at its foot; it folds to a rail of
/// icons), the top pills (preset, Leaf Studio, hardware), the middle (今天想做些什麼？ with four cards and Leaf Studio's tools, or the
/// conversation), the composer (＋, voice, knowledge, templates, the page, thinking, the context ring, the model, VS, send), the
/// result panel and the right rail (canvas, compare, help, hardware, find, browser, CLI, focus, theme). Leaf Studio's own controls
/// only; nothing is loaded from the internet. What a later segment does says so when it is pressed.</summary>
public sealed partial class HomeChatView : UserControl
{
    public static partial class Names
    {
        public const string View = "HomePage", Cards = "HomeCards", Bar = "HomeChatBar", Input = "HomeChatInput", Send = "HomeChatSend", Stop = "HomeChatStop",
            New = "HomeChatNew", History = "HomeChatHistory", HistoryList = "HomeChatHistoryList", Lines = "HomeChatLines", Note = "HomeChatNote", RecoveryOpen = "HomeChatRecoveryOpen",
            Conversation = "HomeChatConversation", Return = "HomeChatReturn",
            // S6.43
            Side = "HomeChatSide", SideToggle = "HomeChatSideToggle", Search = "HomeChatSearch", Folders = "HomeChatFolders", Tools = "HomeChatTools",
            Actions = "HomeChatActions", Rename = "HomeChatRename", Move = "HomeChatMove", Delete = "HomeChatDelete", Edit = "HomeChatEdit",
            EditBox = "HomeChatEditBox", EditOk = "HomeChatEditOk", EditCancel = "HomeChatEditCancel", Attach = "HomeChatAttach",
            AttachFile = "HomeChatAttachFile", AttachPage = "HomeChatAttachPage", Pending = "HomeChatPending", Preset = "HomeChatPreset",
            Think = "HomeChatThink", Slash = "HomeChatSlash", SlashForm = "HomeChatSlashForm", SlashFill = "HomeChatSlashFill",
            Suggest = "HomeChatSuggest", Result = "HomeChatResult", ResultText = "HomeChatResultText", ResultClose = "HomeChatResultClose",
            Status = "HomeChatStatus",
            // S6.44
            SideRail = "HomeChatSideRail", ConvCount = "HomeChatConvCount", AddFolder = "HomeChatAddFolder", Footer = "HomeChatFooter",
            FootModels = "HomeChatFootModels", FootKb = "HomeChatFootKb", FootMcp = "HomeChatFootMcp", FootSkills = "HomeChatFootSkills", FootSettings = "HomeChatFootSettings",
            SideScroll = "HomeChatSideScroll", FoldRecent = "HomeChatFoldRecent", FoldTools = "HomeChatFoldTools", FoldFoot = "HomeChatFoldFoot", FootRow = "HomeChatFootRow",
            RailNew = "HomeChatRailNew", RailSearch = "HomeChatRailSearch", RailModels = "HomeChatRailModels", RailKb = "HomeChatRailKb", RailMcp = "HomeChatRailMcp",
            RailSkills = "HomeChatRailSkills", RailSettings = "HomeChatRailSettings",
            TopBar = "HomeChatTopBar", PresetManage = "HomeChatPresetManage", StudioPill = "HomeChatStudioPill", HwPill = "HomeChatHwPill", More = "HomeChatMore",
            Hero = "HomeChatHero", HeroTitle = "HomeChatHeroTitle",
            FindBar = "HomeChatFindBar", FindInput = "HomeChatFindInput", FindCount = "HomeChatFindCount", FindPrev = "HomeChatFindPrev",
            FindNext = "HomeChatFindNext", FindClose = "HomeChatFindClose",
            Voice = "HomeChatVoice", Kb = "HomeChatKb", Templates = "HomeChatTemplates", StudioAttach = "HomeChatStudioAttach", Ctx = "HomeChatCtx",
            ModelPill = "HomeChatModelPill", Compare = "HomeChatCompare", Drop = "HomeChatDrop", ScrollEnd = "HomeChatScrollEnd", Regenerate = "HomeChatRegenerate",
            Rail = "HomeChatRail", RailCanvas = "HomeChatRailCanvas", RailCompare = "HomeChatRailCompare", RailHelp = "HomeChatRailHelp",
            RailHardware = "HomeChatRailHardware", RailFind = "HomeChatRailFind", RailBrowser = "HomeChatRailBrowser", RailCli = "HomeChatRailCli",
            RailFocus = "HomeChatRailFocus", RailTheme = "HomeChatRailTheme", FocusExit = "HomeChatFocusExit";
        public static string Line(int i) => "HomeChatLine" + N(i);
        public static string Saved(int i) => "HomeChatSaved" + N(i);
        public static string Item(int i) => "HomeChatItem" + N(i);
        public static string ItemMenu(int i) => "HomeChatItemMenu" + N(i);
        public static string Folder(int i) => "HomeChatFolder" + N(i);
        public static string FolderPick(int i) => "HomeChatFolderPick" + N(i);
        public static string Thought(int i) => "HomeChatThought" + N(i);
        public static string Done(int i) => "HomeChatDone" + N(i);
        public static string Unattach(int i) => "HomeChatUnattach" + N(i);
        public static string Attached(int line, int i) => "HomeChatAttached" + N(line) + "_" + N(i);
        public static string SlashItem(int i) => "HomeChatSlashItem" + N(i);
        public static string Blank(int i) => "HomeChatBlank" + N(i);
        public static string SuggestItem(int i) => "HomeChatSuggest" + N(i);
        public static string LineCopy(int i) => "HomeChatLineCopy" + N(i);
        public static string LineSpeak(int i) => "HomeChatLineSpeak" + N(i);
        public static string LineExport(int i) => "HomeChatLineExport" + N(i);
        public static string LineBranch(int i) => "HomeChatLineBranch" + N(i);
        // CHAT_VERSIONS (V11 A)
        public static string VersionPrev(int i) => "HomeChatVersionPrev" + N(i);
        public static string VersionNext(int i) => "HomeChatVersionNext" + N(i);
        public static string VersionLabel(int i) => "HomeChatVersionLabel" + N(i);
        public static string VersionInfo(int i) => "HomeChatVersionInfo" + N(i);
        internal static string N(int i) => i.ToString(CultureInfo.InvariantCulture);
    }

    public const double BarWidth = 830, SideWidth = 272, RailWidth = 62, ResultWidth = 340;

    /// <summary>S6.77 (Q3 A #2): the conversations list is never less than this; below it the side bar scrolls.</summary>
    internal const double SideListMin = 120;

    /// <summary>The side bar folds to its rail by itself below this width of the page.</summary>
    public const double NarrowWidth = 1100;
    /// <summary>Below this width the right rail goes into the top bar's ⋯.</summary>
    public const double RightRailWidth = 960;

    private enum EditKind { None, Rename, Move, Delete }

    private readonly HomeChatViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly Func<ChatAttachment?> _page;
    private readonly HomeChatHost _host;
    private readonly Control _idle, _compact, _mark;
    private readonly Grid _conversation;
    private readonly StackPanel _lines = new() { Name = Names.Lines, Spacing = 18, MaxWidth = BarWidth, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _history = new() { Name = Names.HistoryList, Spacing = 4, IsVisible = false, MaxWidth = BarWidth };
    private readonly TextBox _input;
    private readonly Button _send, _stop, _scrollEnd;
    private readonly TextBlock _note, _status, _convCount, _modelLabel, _hwLabel, _studioLabel;
    private readonly Border _side, _sideRail, _result, _rail, _top, _drop;
    private readonly Panel _brandSide = new(), _brandRail = new();
    private readonly Control _title;
    private readonly TextBox _search;
    private readonly StackPanel _folders = new() { Name = Names.Folders, Spacing = 1 };
    private readonly StackPanel _tools = new() { Name = Names.Tools, Spacing = 6 };
    private readonly UiPrefs? _prefs;
    private readonly StackPanel _edit = new() { Name = Names.Edit, Spacing = 6, IsVisible = false };
    private readonly TextBox _editBox;
    private readonly Button _recoveryOpen;

    /// <summary>S6.77 (Q1 A #1): opens the recovery folder in Explorer (the tests put their own here).</summary>
    internal static Action<string> OpenFolder { get; set; } = ShellServices.DefaultOpenInSystem;
    private readonly StackPanel _editPicks = new() { Spacing = 2 };
    private readonly TextBlock _editLabel;
    private readonly StackPanel _actions;
    private readonly StackPanel _attachChoices = new() { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false };
    private readonly WrapPanel _pending = new() { Name = Names.Pending, Orientation = Orientation.Horizontal };
    private readonly StackPanel _slash = new() { Name = Names.Slash, Spacing = 2, IsVisible = false };
    private readonly StackPanel _slashForm = new() { Name = Names.SlashForm, Spacing = 6, IsVisible = false };
    private readonly WrapPanel _suggest = new() { Name = Names.Suggest, Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, ItemSpacing = 12, LineSpacing = 12 };
    private readonly ComboBox _preset, _think;
    private readonly SelectableTextBlock _resultText = new() { Name = Names.ResultText, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _resultTitle;
    private readonly Border _findBar;
    private readonly TextBox _findInput;
    private readonly TextBlock _findCount;
    private readonly Arc _ctxArc;
    private readonly Button _more, _focusExit;
    private readonly TextBlock _footModels, _footSkills, _footSettings, _footKb, _footMcp;
    private readonly Button _kbButton;
    private SelectableTextBlock? _last, _lastThought;
    private Expander? _lastThoughtBox;
    private int _historyTurn, _listTurn;
    private IReadOnlyList<ChatConversation> _saved = [];
    private ChatConversation? _selected;
    private EditKind _editing;
    private bool _narrow, _showingPrefs, _lastMuted, _focus;
    private bool? _narrowOpen;
    private static readonly TimeSpan SearchPause = TimeSpan.FromMilliseconds(200);
    private int _filterTurn, _searchTyped, _findTyped;
    private IReadOnlyList<ChatConversation> _shown = [];
    /// <summary>agy S6.43 #7: finished lines as they were drawn, kept while they do not change.</summary>
    private Dictionary<ChatLine, (string Key, Control Box)> _drawn = [];
    private List<int> _found = [];

    /// <summary>S6.47: each line's box as last drawn (by the line's index), and the summary's fold.</summary>
    private readonly List<Control> _boxes = [];
    private Expander? _fold;
    private bool _foldOpen;
    private int _foundAt = -1;
    private ChatHardware? _hw;
    private int _modelCount = ChatRuntimePins.Registered.Count;

    /// <param name="idle">Makes the page shown while there is no conversation (Leaf Studio's tools) around the hero it is given.</param>
    /// <param name="page">附加目前頁面: the page used before the home page (null: none).</param>
    /// <param name="mark">The brand mark (the start-up animation docks to it); <paramref name="title"/> the name beside it.</param>
    public HomeChatView(HomeChatViewModel vm, Func<string, string> text, UiPrefs? prefs, bool english, Func<Control, Control> idle, Control compact,
        Func<ChatAttachment?>? page = null, Control? mark = null, Control? title = null, HomeChatHost? host = null)
    {
        (_vm, _t, _compact) = (vm, text, compact);
        _page = page ?? (() => null);
        _host = host ?? HomeChatHost.None;
        _mark = mark ?? new Panel();
        _title = title ?? new Panel();
        Name = Names.View;
        ChatLook.ApplyTo(this);
        _prefs = prefs;
        _ = english;

        // ---------------------------------------------------------------- the middle: the hero, the conversation
        var heroMark = new Branding.LeafMarkView { Width = 72, Height = 72, HorizontalAlignment = HorizontalAlignment.Center };
        var heroTitle = ChatLook.Text(text("chat.v10.hero"), 28, "Text", FontWeight.Bold);
        heroTitle.Name = Names.HeroTitle;
        heroTitle.HorizontalAlignment = HorizontalAlignment.Center;
        heroTitle.Margin = new Thickness(0, 14, 0, 6);
        var heroSub = ChatLook.Text(text("chat.v10.hero.sub"), LeafMetrics.Body, "Muted");
        heroSub.HorizontalAlignment = HorizontalAlignment.Center;
        heroSub.Margin = new Thickness(0, 0, 0, 22);
        var cards = new[] { ("translate", "translate", "chat.v10.card.translate"), ("summary", "sprout", "chat.v10.card.summary"),
            ("code", "code", "chat.v10.card.code"), ("idea", "idea", "chat.v10.card.idea") };
        for (int i = 0; i < cards.Length; i++)
        {
            var (command, icon, key) = cards[i];
            var card = ChatLook.Button(Names.SuggestItem(i), text(key),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { ChatIcons.Of(icon, 20, "Accent"), ChatLook.Text(text(key), LeafMetrics.Body, "Text", FontWeight.SemiBold) } },
                "pill", () => { if (_vm.Prefs.Templates.FirstOrDefault(t => t.Command == command) is { } template) Pick(template); });
            card.Padding = new Thickness(20, 13);
            card.CornerRadius = new CornerRadius(18);
            _suggest.Children.Add(card);
        }
        var hero = new StackPanel { Name = Names.Hero, MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(16, 48, 16, 28),
            Children = { heroMark, heroTitle, heroSub, _suggest } };
        // S6.78 (user 2026-12-23「一起改」): a short window: the hero takes less height, so the tool cards under it are seen
        _shortHero = low =>
        {
            heroMark.Width = heroMark.Height = low ? 44 : 72;
            hero.Margin = low ? new Thickness(16, 12, 16, 8) : new Thickness(16, 48, 16, 28);
            heroTitle.Margin = low ? new Thickness(0, 6, 0, 2) : new Thickness(0, 14, 0, 6);
            heroSub.Margin = low ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, 0, 22);
        };
        _idle = idle(hero);

        _scroll = new ScrollViewer { Content = _lines, Padding = new Thickness(24, 16, 24, 8) };
        _scrollEnd = ChatLook.Button(Names.ScrollEnd, text("chat.v10.scrollend"), ChatIcons.Of("chevron", 16), "rail", () => _scroll.ScrollToEnd());
        _scrollEnd.HorizontalAlignment = HorizontalAlignment.Center;
        _scrollEnd.VerticalAlignment = VerticalAlignment.Bottom;
        _scrollEnd.Margin = new Thickness(0, 0, 0, 8);
        _scrollEnd.IsVisible = false;
        _scroll.ScrollChanged += (_, _) => _scrollEnd.IsVisible = _vm.Active && _scroll.Offset.Y < _scroll.Extent.Height - _scroll.Viewport.Height - 60;
        _conversation = Navigator(_scroll, _scrollEnd);          // S6.67: with the title bar and the node rail

        // ---------------------------------------------------------------- the composer
        _input = new TextBox
        {
            Name = Names.Input, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 160, MinHeight = 36,
            PlaceholderText = text("chat.v10.placeholder"), MaxLength = HomeChatViewModel.MaxInput, VerticalContentAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(4, 6),
            [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body + 1),
        };
        _input[!TextBox.ForegroundProperty] = ChatLook.Res("Text");
        AutomationProperties.SetName(_input, text("chat.home.placeholder"));
        _input.AddHandler(KeyDownEvent, (_, e) =>
        {
            // S6.70 (J7 A): Tab gives the keys to the card that waits
            if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None && TabToCard()) { e.Handled = true; return; }
            // S6.LH3 (D14 A): Tab takes the grey suggestion
            if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None && TakeGhost()) { e.Handled = true; return; }
            if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return;
            e.Handled = true;
            // S6.LH3 (D7 A): Alt+Enter while an answer comes: for after it
            _laterKey = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
            try { Enter(); }
            finally { _laterKey = false; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _input.TextChanged += (_, _) =>
        {
            ShowSlash();
            _vm.InputHasText = (_input.Text ?? "").Length > 0;          // S6.LH3 (D13 A)
            ShowSteerAndGhost();
        };
        _send = ChatLook.Button(Names.Send, text("chat.home.send"), ChatIcons.Of("send", 18, "OnAccent"), "icon", Enter);
        Round(_send, "Accent");
        _stop = ChatLook.Button(Names.Stop, text("chat.home.stop"), ChatIcons.Of("stop", 16, "OnAccent"), "icon", _vm.Stop);
        Round(_stop, "Red");
        var attach = ChatLook.Button(Names.Attach, text("chat.home.attach"), ChatIcons.Of("plus", 18), "icon", () => _attachChoices.IsVisible = !_attachChoices.IsVisible);
        attach.BorderThickness = new Thickness(1);
        attach[!Button.BorderBrushProperty] = ChatLook.Res("Line");
        attach[!Button.BackgroundProperty] = ChatLook.Res("Page");
        _attachChoices.Children.AddRange([
            ChatLook.Button(Names.AttachFile, text("chat.home.attach.file"), ChatLook.IconText("file", text("chat.home.attach.file"), LeafMetrics.Small), "chip", () => { _attachChoices.IsVisible = false; Run(PickFile); }),
            ChatLook.Button(Names.AttachPage, text("chat.home.attach.page"), ChatLook.IconText("link", text("chat.home.attach.page"), LeafMetrics.Small), "chip", () => { _attachChoices.IsVisible = false; AttachCurrentPage(); }),
            ChatLook.Button(Names.AttachUrl, text("chat.web.fetch"), ChatLook.IconText("globe", text("chat.web.fetch"), LeafMetrics.Small), "chip", () => { _attachChoices.IsVisible = false; ShowFetch(); }),
        ]);

        _think = new ComboBox { Name = Names.Think, MinWidth = 96, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(999), Padding = new Thickness(10, 3), FontSize = 12.5 };
        AutomationProperties.SetName(_think, text("chat.home.think"));
        ToolTip.SetTip(_think, text("chat.v10.think.tip"));
        foreach (var level in Enum.GetValues<ChatThinking>()) _think.Items.Add("✧ " + text("chat.home.think") + "：" + text("chat.home.think." + level));
        _think.SelectionChanged += (_, _) =>
        {
            if (!_showingPrefs && _think.SelectedIndex >= 0) _vm.Thinking = (ChatThinking)_think.SelectedIndex;
        };
        _ctxArc = new Arc { Width = 22, Height = 22, StartAngle = -90, SweepAngle = 0, StrokeThickness = 3, StrokeLineCap = PenLineCap.Round };
        _ctxArc[!Shape.StrokeProperty] = ChatLook.Res("Accent");
        var ring = new Ellipse { Width = 22, Height = 22, StrokeThickness = 3 };
        ring[!Shape.StrokeProperty] = ChatLook.Res("Line");
        var ctx = ChatLook.Button(Names.Ctx, text("chat.v10.ctx.tip"), new Panel { Width = 22, Height = 22, Children = { ring, _ctxArc } }, "icon", () => ShowContext());
        _modelLabel = ChatLook.Text("", LeafMetrics.Small + 1, "Text", FontWeight.SemiBold);
        _modelLabel.MaxWidth = 190;
        _localTag = ChatLook.Tag(text("chat.v10.local"), "Hover", "Muted");
        var modelPill = ChatLook.Button(Names.ModelPill, text("chat.v10.model.tip"),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { ChatLook.Dot("Accent"), _modelLabel, _localTag } },
            "chip", () => Run(ShowModelMenu));
        modelPill.Padding = new Thickness(10, 5);
        var compare = ChatLook.Button(Names.Compare, text("chat.v10.compare.tip"), ChatLook.Tag("VS"), "icon", ShowCompare);
        compare.Width = 44;
        _kbButton = ChatLook.Button(Names.Kb, text("chat.kb.toggle.off"), ChatIcons.Of("book", 17, "Muted"), "icon", () =>
        {
            _vm.ToggleKnowledge();
            _kbAsked = DateTime.MinValue;
            ShowKb();
        });
        var left2 = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                // S6.50 (V1 A): 🎤 listens (it was 之後才做)
                (_voice = ChatLook.Button(Names.Voice, text("chat.voice.start"), ChatIcons.Of("mic", 17, "Muted"), "icon", () => Run(_vm.ToggleListening))),
                MakeTalkButton(),   // S6.66
                _kbButton,
                ChatLook.Button(Names.Templates, text("chat.v10.tpl.tip"), ChatIcons.Of("file", 17, "Muted"), "icon", () => ShowTemplates()),
                ChatLook.Button(Names.StudioAttach, text("chat.v10.studio.attach"), ChatIcons.Of("link", 17, "Muted"), "icon", AttachCurrentPage),
                _think, ctx,
            },
        };
        var right2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { modelPill, compare } };
        // a narrow composer puts the model on its own line instead of past the edge
        var row2 = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 4, Children = { left2, right2 } };
        var row1 = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
        // S6.LH3 (D7 A): 插話 next to 停止
        var sendBox = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Bottom, Children = { MakeSteerButton(), new Panel { Children = { _send, _stop } } } };
        attach.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(_input, 1);
        Grid.SetColumn(sendBox, 2);
        row1.Children.AddRange([attach, _input, sendBox]);
        var inside = new StackPanel { Spacing = 6, Children = { _queued, _pending, _attachChoices, row1, row2 } };
        var bar = ChatLook.Panel(inside, 26, "Raised", soft: true);
        bar.Name = Names.Bar;
        bar.Padding = new Thickness(12, 10);
        bar.MaxWidth = BarWidth;
        bar.MinWidth = 320;
        bar.HorizontalAlignment = HorizontalAlignment.Center;
        _note = ChatLook.Text("", LeafMetrics.Small, "Muted", wrap: true);
        _note.Name = Names.Note;
        _note.HorizontalAlignment = HorizontalAlignment.Center;
        _note.TextAlignment = TextAlignment.Center;
        _note.MaxWidth = BarWidth;
        _recoveryOpen = ChatLook.Button(Names.RecoveryOpen, text("chat.home.recovery.open"), ChatLook.Text(text("chat.home.recovery.open"), LeafMetrics.Small, "AccentText"), "chip", () =>
        {
            string kept = _vm.SaveFailed && _vm.Recovered.Length > 0 ? _vm.Recovered : _vm.Aside;
            if (kept.Length > 0 && System.IO.Path.GetDirectoryName(kept) is { } folder) OpenFolder(folder);
        });
        _recoveryOpen.HorizontalAlignment = HorizontalAlignment.Center;
        _recoveryOpen.IsVisible = false;
        _status = ChatLook.Text("", LeafMetrics.Small, "AccentText", wrap: true);
        _status.Name = Names.Status;
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        _status.IsVisible = false;
        foreach (var box in new Layoutable[] { _slash, _slashForm, _history }) { box.MaxWidth = BarWidth; box.HorizontalAlignment = HorizontalAlignment.Stretch; }
        _talkBar = MakeTalkBar();
        var popups = new StackPanel { Spacing = 6, Children = { _history, _slash, _slashForm }, MaxWidth = BarWidth };
        var bottom = new StackPanel { Spacing = 6, Margin = new Thickness(20, 6, 20, 14), Children = { _compareBar, _cloudBar, Sheet(popups), _hearing, _talkBar, bar, _status, _note, _recoveryOpen } };
        bottom.SizeChanged += (_, e) => _talkBar.Width = bar.Width = Math.Min(BarWidth, Math.Max(320, e.NewSize.Width - 40));

        // ---------------------------------------------------------------- the top bar
        var toggle = ChatLook.Button(Names.SideToggle, text("chat.home.side.toggle"), ChatIcons.Of("panel", 17), "pill", ToggleSide);
        toggle.Padding = new Thickness(10, 7);
        _preset = new ComboBox { Name = Names.Preset, MinWidth = 120, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(999), Padding = new Thickness(12, 4) };
        AutomationProperties.SetName(_preset, text("chat.home.preset"));
        ToolTip.SetTip(_preset, text("chat.v10.preset.tip"));
        _preset.SelectionChanged += (_, _) =>
        {
            if (_showingPrefs || _preset.SelectedIndex < 0 || _preset.SelectedIndex >= _vm.Prefs.Presets.Count) return;
            _vm.Prefs.Preset = _vm.Prefs.Presets[_preset.SelectedIndex].Id;
            Run(SavedOrSay);
        };
        var manage = ChatLook.Button(Names.PresetManage, text("chat.v10.preset.manage"), ChatIcons.Of("gear", 15, "Muted"), "icon", () => ShowPresets());
        _studioLabel = ChatLook.Text(text("chat.v10.studio"), LeafMetrics.Small + 1, "Text");
        var studio = ChatLook.Button(Names.StudioPill, text("chat.v10.studio.tip"),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { ChatLook.Dot("Accent"), _studioLabel } }, "pill", ShowStudio);
        _hwLabel = ChatLook.Text(text("chat.v10.hw"), LeafMetrics.Small + 1, "Text");
        _hwLabel.MaxWidth = 180;
        var hwPill = ChatLook.Button(Names.HwPill, text("chat.v10.hw.tip"),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { ChatLook.Dot("Accent"), ChatIcons.Of("chip", 15, "Muted"), _hwLabel } }, "pill", () => ShowHardware());
        _more = ChatLook.Button(Names.More, text("chat.v10.more"), ChatIcons.Of("dots", 17), "pill", ShowMore);
        _more.Padding = new Thickness(10, 7);
        var topLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { toggle, _preset, manage } };
        var topRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { studio, hwPill, _more } };
        var topGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        Grid.SetColumn(topRight, 1);
        topGrid.Children.AddRange([topLeft, topRight]);
        _top = new Border { Name = Names.TopBar, Child = topGrid, Padding = new Thickness(16, 12, 16, 4) };

        // ---------------------------------------------------------------- find (V10's findBar)
        _findInput = new TextBox { Name = Names.FindInput, Width = 220, PlaceholderText = text("chat.v10.find") };
        AutomationProperties.SetName(_findInput, text("chat.v10.find"));
        // agy S6.44 #9: after a pause in typing
        _findInput.TextChanged += (_, _) =>
        {
            int typed = ++_findTyped;
            Run(async () =>
            {
                await Task.Delay(SearchPause);
                if (typed == _findTyped) Find(0);
            });
        };
        _findInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Find(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1); }
            else if (e.Key == Key.Escape) { e.Handled = true; CloseFind(); }
        };
        _findCount = ChatLook.Text("", LeafMetrics.Small, "Muted");
        _findCount.Name = Names.FindCount;
        _findBar = ChatLook.Panel(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children =
            {
                ChatIcons.Of("search", 15, "Muted"), _findInput, _findCount,
                ChatLook.Button(Names.FindPrev, text("chat.v10.find.prev"), ChatIcons.Of("send", 15), "icon", () => Find(-1)),
                ChatLook.Button(Names.FindNext, text("chat.v10.find.next"), ChatIcons.Of("chevron", 15), "icon", () => Find(1)),
                ChatLook.Button(Names.FindClose, text("chat.v10.find.close"), ChatIcons.Of("x", 15), "icon", CloseFind),
            },
        }, 14, "Raised", soft: true);
        _findBar.Name = Names.FindBar;
        _findBar.Padding = new Thickness(10, 4);
        _findBar.HorizontalAlignment = HorizontalAlignment.Center;
        _findBar.VerticalAlignment = VerticalAlignment.Top;
        _findBar.Margin = new Thickness(0, 6, 0, 0);
        _findBar.IsVisible = false;
        // S6.67 (codex667 #12): 尋找 lies over the top of the conversation; the title bar goes below it
        _findBar.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) _crumb.Margin = new Thickness(0, _findBar.IsVisible ? 46 : 0, 0, 0); };

        _focusExit = ChatLook.Button(Names.FocusExit, text("chat.v10.focus.exit"), ChatLook.IconText("focus", text("chat.v10.focus.exit"), LeafMetrics.Small), "pill", () => SetFocus(false));
        _focusExit.HorizontalAlignment = HorizontalAlignment.Right;
        _focusExit.VerticalAlignment = VerticalAlignment.Top;
        _focusExit.Margin = new Thickness(0, 10, 16, 0);
        _focusExit.IsVisible = false;

        var middle = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        var content = new Panel { Children = { _idle, _conversation, _findBar, _focusExit } };
        content.SizeChanged += (_, e) =>
        {
            bool low = e.NewSize.Height < ShortHero;
            if (low != _heroLow) { _heroLow = low; _shortHero(low); }
        };
        Grid.SetRow(content, 1);
        Grid.SetRow(bottom, 2);
        middle.Children.AddRange([_top, content, bottom]);

        // ---------------------------------------------------------------- the side bar (V10's sidebar)
        _search = new TextBox { Name = Names.Search, PlaceholderText = text("chat.v10.search"), BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_search, text("chat.home.search"));
        // agy S6.43 #7: the search waits for a pause in typing and reads the conversations off the window's thread
        _search.TextChanged += (_, _) =>
        {
            int typed = ++_searchTyped;
            Run(async () =>
            {
                await Task.Delay(SearchPause);
                if (typed == _searchTyped) await FilterNow();
            });
        };
        var searchIcon = ChatIcons.Of("search", 15, "Muted");
        DockPanel.SetDock(searchIcon, Dock.Left);
        var searchBox = ChatLook.Panel(new DockPanel { Children = { searchIcon, _search } }, 14, "Raised");
        searchBox.Padding = new Thickness(12, 2, 6, 2);
        _editLabel = ChatLook.Text("", LeafMetrics.Small, "Muted", wrap: true);
        _editBox = new TextBox { Name = Names.EditBox, MaxLength = 80 };
        AutomationProperties.SetName(_editBox, text("chat.home.name"));
        _editBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Run(EditOk); }
            else if (e.Key == Key.Escape) { e.Handled = true; CloseEdit(); }
        };
        var ok = SmallButton(Names.EditOk, text("chat.home.ok"), text("chat.home.ok"), () => Run(EditOk));
        var cancel = SmallButton(Names.EditCancel, text("chat.home.cancel"), text("chat.home.cancel"), CloseEdit);
        _edit.Children.AddRange([_editLabel, _editBox, _editPicks, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { ok, cancel } }]);
        _actions = new StackPanel
        {
            Name = Names.Actions, Orientation = Orientation.Horizontal, Spacing = 4, IsVisible = false,
            Children =
            {
                SmallButton(Names.Rename, text("chat.home.rename"), text("chat.home.rename"), () => StartEdit(EditKind.Rename)),
                SmallButton(Names.Move, text("chat.home.move"), text("chat.home.move"), () => StartEdit(EditKind.Move)),
                SmallButton(Names.Delete, text("chat.home.delete"), text("chat.home.delete"), () => StartEdit(EditKind.Delete)),
            },
        };
        var fresh = ChatLook.Button(Names.New, text("chat.home.new"), ChatLook.IconText("sprout", text("chat.v10.new"), LeafMetrics.Body, "Text", FontWeight.Bold), "row", NewConversation);
        fresh.Padding = new Thickness(14, 10);
        fresh.CornerRadius = new CornerRadius(14);
        fresh[!Button.BackgroundProperty] = ChatLook.Res("Raised");
        _convCount = ChatLook.Text("", LeafMetrics.Small, "Muted", FontWeight.SemiBold);
        _convCount.Name = Names.ConvCount;
        var saved = ChatLook.Button(Names.History, text("chat.home.recent"), _convCount, "row", () => Run(ToggleHistory));
        saved.HorizontalAlignment = HorizontalAlignment.Left;
        saved.Padding = new Thickness(4, 2);
        var addFolder = ChatLook.Button(Names.AddFolder, text("chat.v10.folder.add"), ChatLook.Text("+ " + text("chat.v10.folder"), LeafMetrics.Small, "Muted", FontWeight.SemiBold), "row", AddFolder);
        addFolder.HorizontalAlignment = HorizontalAlignment.Right;
        addFolder.Padding = new Thickness(4, 2);
        var list = new ScrollViewer { Content = _folders };
        // S6.69 (spec 2.2, K2 A): 近期對話 and 工具 fold away, each on its own; kept in the settings (K7 A)
        // S6.77 (Q3 A #1): the selected conversation's 改名／移動／刪除 and its edit box fold away with the list
        var actionsBox = new Panel { Children = { _actions } };
        var editBox = new Panel { Children = { _edit } };
        var foldRecent = FoldButton(Names.FoldRecent, Folds.Recent, text("chat.home.recent"), null, list, actionsBox, editBox);
        var section = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { foldRecent } };
        Grid.SetColumn(saved, 1);
        section.Children.Add(saved);
        Grid.SetColumn(addFolder, 2);
        section.Children.Add(addFolder);
        var toolsTitle = ChatLook.Text(text("chat.home.tools"), LeafMetrics.Small, "Muted", FontWeight.SemiBold);
        _compact.Margin = new Thickness(0);
        _compact.HorizontalAlignment = HorizontalAlignment.Left;
        _tools.Children.AddRange([FoldButton(Names.FoldTools, Folds.Tools, text("chat.home.tools"), toolsTitle, _compact), _compact]);
        _footModels = ChatLook.Text("", LeafMetrics.Small, "Muted");
        _footSkills = ChatLook.Text("", LeafMetrics.Small, "Muted");
        _footSettings = ChatLook.Text("", LeafMetrics.Small, "Muted");
        _footKb = ChatLook.Text("—", LeafMetrics.Small, "Muted");
        _footMcp = ChatLook.Text("0", LeafMetrics.Small, "Muted");
        Button Foot(string name, string icon, string key, TextBlock? count, string countText, Action act)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            g.Children.Add(ChatLook.IconText(icon, text(key), LeafMetrics.Body, icon == "skills" ? "AccentText" : "Text"));
            var c = count ?? ChatLook.Text(countText, LeafMetrics.Small, "Muted");
            Grid.SetColumn(c, 1);
            g.Children.Add(c);
            var b = ChatLook.Button(name, text(key + ".tip"), g, "row", act);
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            // T708: tighter rows (9 -> 6) so the side bar fits a 900-tall window with the account row under the five
            b.Padding = new Thickness(12, 6);
            return b;
        }
        var footList = new StackPanel
        {
            Spacing = 0,
            Children =
            {
                Foot(Names.FootModels, "models", "chat.v10.models", _footModels, "", () => ShowModels()),
                Foot(Names.FootKb, "book", "chat.v10.kb", _footKb, "", () => ShowKnowledge()),
                Foot(Names.FootMcp, "mcp", "chat.v10.mcp", _footMcp, "", ShowMcp),
                Foot(Names.FootSkills, "skills", "chat.v10.skills", _footSkills, "", () => ShowSkills()),
                Foot(Names.FootSettings, "gear", "chat.v10.settings", _footSettings, "", () => ShowSettings()),
            },
        };
        // S6.69 (spec 2.3, K3 A): the same five as a row of icons; the name and the count when the mouse is on one
        Button FootIcon(string name, string icon, string key, TextBlock count, Action act, string token = "Text")
        {
            var b = ChatLook.Button(name, text(key), ChatIcons.Of(icon, 17, token), "icon", act);
            void Name()
            {
                string tip = count.Text is { Length: > 0 } c ? text(key) + "  " + c : text(key);
                ToolTip.SetTip(b, tip);
                AutomationProperties.SetName(b, tip);
            }
            b.PointerEntered += (_, _) => Name();
            b.GotFocus += (_, _) => Name();
            count.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) Name(); };          // Codex review 7
            Name();
            return b;
        }
        var footRow = new StackPanel
        {
            Name = Names.FootRow, Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(4, 2),
            Children =
            {
                FootIcon(Names.FootModels + "Icon", "models", "chat.v10.models", _footModels, () => ShowModels()),
                FootIcon(Names.FootKb + "Icon", "book", "chat.v10.kb", _footKb, () => ShowKnowledge()),
                FootIcon(Names.FootMcp + "Icon", "mcp", "chat.v10.mcp", _footMcp, ShowMcp),
                FootIcon(Names.FootSkills + "Icon", "skills", "chat.v10.skills", _footSkills, () => ShowSkills(), "AccentText"),
                FootIcon(Names.FootSettings + "Icon", "gear", "chat.v10.settings", _footSettings, () => ShowSettings()),
            },
        };
        var footFold = ChatLook.Button(Names.FoldFoot, "", ChatIcons.Of("chevron", 14, "Muted"), "icon", () => { });
        footFold.VerticalAlignment = VerticalAlignment.Top;
        void ShowFoot()
        {
            bool folded = Folded(Folds.Footer);
            footList.IsVisible = !folded;
            footRow.IsVisible = folded;
            footFold.Content = ChatIcons.Of(folded ? "chevron-up" : "chevron", 14, "Muted");
            string tip = text(folded ? "chat.foot.unfold" : "chat.foot.fold");
            ToolTip.SetTip(footFold, tip);
            AutomationProperties.SetName(footFold, tip);
        }
        footFold.Click += (_, _) =>
        {
            Fold(Folds.Footer, !Folded(Folds.Footer));
            ShowFoot();
        };
        ShowFoot();
        var footGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { footList, footRow } };
        Grid.SetColumn(footFold, 1);
        footGrid.Children.Add(footFold);
        var footer = ChatLook.Panel(BuildAccount(footGrid), LeafMetrics.CardRadius, "Raised");          // ACCOUNT_MENU A1 A: the account row under the five
        footer.Name = Names.Footer;
        footer.Padding = new Thickness(6);
        // ACCOUNT_MENU segment 2 (B6 A): drawn as the 設定 page's cards (their radius and background)
        footer[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("NcCard");
        _brandSide.Children.Add(_mark);
        var brandRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _brandSide, _title }, Margin = new Thickness(4, 2, 0, 4) };
        var sideBody = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,*,Auto,Auto"), RowSpacing = 8, Margin = new Thickness(12) };
        var rows = new Control[] { brandRow, fresh, searchBox, section, actionsBox, editBox, list, _tools, footer };
        for (int i = 0; i < rows.Length; i++)
        {
            Grid.SetRow(rows[i], i);
            sideBody.Children.Add(rows[i]);
        }
        // S6.77 (Q3 A #2): a window too low for every part and a few rows of the list: the side bar scrolls as a whole
        // (otherwise it is as before: the list takes what is left)
        var sideScroll = new ScrollViewer { Name = Names.SideScroll, Content = sideBody, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        sideScroll.LayoutUpdated += (_, _) =>
        {
            double view = sideScroll.Viewport.Height;
            if (view <= 0) return;
            var shown = rows.Where(r => r != list && r.IsVisible).ToList();
            double need = sideBody.Margin.Top + sideBody.Margin.Bottom + shown.Sum(r => r.DesiredSize.Height) + sideBody.RowSpacing * (rows.Length - 1)
                + (list.IsVisible ? SideListMin : 0);
            double height = Math.Max(view - sideBody.Margin.Top - sideBody.Margin.Bottom, need - sideBody.Margin.Top - sideBody.Margin.Bottom);
            if (Math.Abs((double.IsNaN(sideBody.Height) ? 0 : sideBody.Height) - height) > 0.5) sideBody.Height = height;
        };
        _side = ChatLook.Panel(sideScroll, 20);
        _side.Name = Names.Side;
        _side.Width = SideWidth;
        _side.Margin = new Thickness(10, 10, 0, 10);

        // the folded side bar: V10's .sidebar.collapsed
        Button RailBtn(string name, string icon, string key, Action act, string token = "Text") => ChatLook.Button(name, text(key), ChatIcons.Of(icon, 18, token), "rail", act);
        var railTop = new StackPanel
        {
            Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                _brandRail,
                RailBtn(Names.RailNew, "sprout", "chat.v10.new", NewConversation),
                RailBtn(Names.RailSearch, "search", "chat.v10.search.open", () => { _narrowOpen = true; _userFold = false; Layout(Bounds.Width); _search.Focus(); }),
            },
        };
        var railFoot = ChatLook.Panel(new StackPanel
        {
            Spacing = 6, Margin = new Thickness(4),
            Children =
            {
                RailBtn(Names.RailModels, "models", "chat.v10.models.tip", () => ShowModels()),
                RailBtn(Names.RailKb, "book", "chat.v10.kb.tip", () => ShowKnowledge()),
                RailBtn(Names.RailMcp, "mcp", "chat.v10.mcp.tip", ShowMcp),
                RailBtn(Names.RailSkills, "skills", "chat.v10.skills.tip", () => ShowSkills(), "Accent"),
                RailBtn(Names.RailSettings, "gear", "chat.v10.settings.tip", () => ShowSettings()),
                // ACCOUNT_MENU A1 A: the account with the side bar folded: 帳號與同步
                RailBtn(Names.RailAccount, "user", "sync.title", () => { if (_host.Account is { } a) a.Run("window", this); }),
            },
        }, 16, "Raised");
        railFoot.VerticalAlignment = VerticalAlignment.Bottom;
        var sideRailBody = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 12) };
        Grid.SetRow(railFoot, 2);
        sideRailBody.Children.AddRange([railTop, railFoot]);
        _sideRail = ChatLook.Panel(sideRailBody, 20);
        _sideRail.Name = Names.SideRail;
        _sideRail.Width = RailWidth;
        _sideRail.Margin = new Thickness(10, 10, 0, 10);
        _sideRail.IsVisible = false;

        // ---------------------------------------------------------------- the result panel
        _resultTitle = ChatLook.Text(text("chat.home.result"), LeafMetrics.Title, "Text", FontWeight.SemiBold);
        _resultText[!TextBlock.ForegroundProperty] = ChatLook.Res("Text");
        _resultText[!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small + 1);
        var close = ChatLook.Button(Names.ResultClose, text("chat.home.result.close"), ChatIcons.Of("x", 16), "icon", () =>
        {
            _result!.IsVisible = false;
            Layout(Bounds.Width);
        });
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { _resultTitle } };
        Grid.SetColumn(close, 1);
        head.Children.Add(close);
        var resultBody = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(14) };
        var resultScroll = new ScrollViewer { Content = _resultText, Margin = new Thickness(0, 8, 0, 0) };
        Grid.SetRow(resultScroll, 1);
        resultBody.Children.AddRange([head, resultScroll]);
        _result = ChatLook.Panel(resultBody, 20, "Raised");
        _result.Name = Names.Result;
        _result.Width = ResultWidth;
        _result.Margin = new Thickness(0, 10, 10, 10);
        _result.IsVisible = false;

        // ---------------------------------------------------------------- the right rail (V10's .right-rail)
        var railItems = new StackPanel
        {
            Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                RailBtn(Names.RailCanvas, "canvas", "chat.v10.rail.canvas", ShowCanvas),
                RailBtn(Names.RailCompare, "compare", "chat.v10.rail.compare", ShowCompare),
                RailBtn(Names.RailHelp, "help", "chat.v10.rail.help", ShowHelp),
                RailBtn(Names.RailHardware, "bolt", "chat.v10.rail.hardware", () => ShowHardware(), "Accent"),
                RailBtn(Names.RailFind, "search", "chat.v10.rail.find", OpenFind),
                RailBtn(Names.RailBrowser, "globe", "chat.v10.rail.browser", () => ShowWeb()),
                RailBtn(Names.RailCli, "terminal", "chat.v10.rail.cli", ShowCli),
                RailBtn(Names.RailFocus, "focus", "chat.v10.rail.focus", () => SetFocus(true)),
            },
        };
        var themeBtn = RailBtn(Names.RailTheme, "theme", "chat.v10.rail.theme", ToggleTheme);
        themeBtn.VerticalAlignment = VerticalAlignment.Bottom;
        themeBtn.HorizontalAlignment = HorizontalAlignment.Center;     // V1.0.0 (the user's Windows 11 check): in line with the buttons above
        var rightBody = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 12) };
        Grid.SetRow(themeBtn, 2);
        rightBody.Children.AddRange([railItems, themeBtn]);
        _rail = ChatLook.Panel(rightBody, 18);
        _rail.Name = Names.Rail;
        _rail.Width = 58;
        _rail.Margin = new Thickness(0, 10, 10, 10);

        // ---------------------------------------------------------------- dropping files (V10's dropOverlay)
        _drop = new Border
        {
            Name = Names.Drop, IsVisible = false, IsHitTestVisible = false, Margin = new Thickness(12), CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(2),
            Child = ChatLook.Text(text("chat.v10.drop"), LeafMetrics.Title, "AccentText", FontWeight.SemiBold),
        };
        ((TextBlock)_drop.Child).HorizontalAlignment = HorizontalAlignment.Center;
        _drop[!Border.BorderBrushProperty] = ChatLook.Res("Accent");
        _drop[!Border.BackgroundProperty] = ChatLook.Res("AccentSoft");

        // S6.48 (N1 A): the reading browser beside the result panel
        _web = WebPanel();
        // S6.49: Canvas and CLI share its column (one at a time)
        _canvas = CanvasPanel();
        _cli = CliPanel(out _cliScroll);
        var main = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto,Auto") };
        Grid.SetColumn(_sideRail, 1);
        Grid.SetColumn(middle, 2);
        Grid.SetColumn(_result, 3);
        Grid.SetColumn(_web, 4);
        Grid.SetColumn(_canvas, 4);
        Grid.SetColumn(_cli, 4);
        Grid.SetColumn(_rail, 5);
        main.Children.AddRange([_side, _sideRail, middle, _result, _web, _canvas, _cli, _rail]);
        main.SizeChanged += (_, e) =>
        {
            Layout(e.NewSize.Width);
            if (_overlay.IsVisible) FitOverlay();
        };
        var root = new Panel { Children = { main, _drop, _overlay } };
        root[!Panel.BackgroundProperty] = ChatLook.Res("Page");
        Content = root;

        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, (_, e) =>
        {
            bool files = e.DataTransfer.Contains(DataFormat.File);
            e.DragEffects = files ? DragDropEffects.Copy : DragDropEffects.None;
            _drop.IsVisible = files;
        });
        DragDrop.AddDragLeaveHandler(this, (_, _) => _drop.IsVisible = false);
        DragDrop.AddDropHandler(this, (_, e) =>
        {
            _drop.IsVisible = false;
            var paths = (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().Take(HomeChatViewModel.MaxPending).ToList();
            Run(() => AttachPaths(paths));
        });
        AddHandler(KeyDownEvent, (_, e) => Keys(e), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        TrackHeld();          // S6.70
        _userFold = _vm.Prefs.SideFolded;
        // ACCOUNT_MENU segment 2: a button on the 設定 page's Leaf Chat cards came back here to open its window
        if (_vm.Asked is { } asked)
        {
            _vm.Asked = null;
            void Open(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
            {
                AttachedToVisualTree -= Open;
                Dispatcher.UIThread.Post(() => OpenAsked(asked), DispatcherPriority.Loaded);
            }
            AttachedToVisualTree += Open;
        }
    }

    private bool _userFold;

    /// <summary>A round icon button in a colour.</summary>
    private static void Round(Button b, string back)
    {
        (b.Width, b.Height, b.CornerRadius) = (38, 38, new CornerRadius(19));
        b[!Button.BackgroundProperty] = ChatLook.Res(back);
    }

    /// <summary>Lists and forms over the composer (the history, /commands) in a raised panel.</summary>
    private static Control Sheet(Control content)
    {
        var p = ChatLook.Panel(content, 16, "Raised", soft: true);
        p.Padding = new Thickness(8);
        p.MaxWidth = BarWidth;
        // shown only while something in it is
        void Update() => p.IsVisible = content.GetLogicalChildren().OfType<Control>().Any(c => c.IsVisible);
        foreach (var c in content.GetLogicalChildren().OfType<Control>()) c.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) Update(); };
        Update();
        return p;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _vm.Changed += Show;
        _vm.Stored += ReadList;
        _vm.PutBack += PutBackWords;          // S6.LH3 (D12 A)
        _vm.Downloads.Changed += DownloadsChanged;
        _vm.CliChanged += CliChanged;
        _vm.Dictated += PutWords;
        _vm.OfferedChanged += PutOffer;          // S6.74
        PutOffer();
        _vm.DictationChanged += ShowVoice;
        _vm.TalkChanged += ShowTalk;
        _vm.DictationSaid += SayVoice;
        // agy649 #11: the web view went with the page before: Canvas is drawn again (a new one)
        if (_canvas.IsVisible) DrawCanvas();
        ShowPrefs();
        Show(false);
        ShowWaitingCard();          // S6.70 (spec 3.4)
        ReadList();
        Run(ReadMachine);
        Run(CountModels);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CloseHistory();
        CloseOverlay();
        _listTurn++;
        _vm.Changed -= Show;
        _vm.Stored -= ReadList;
        _vm.PutBack -= PutBackWords;
        _drawing++;          // S6.67 (codex667 #10): the lines still waiting are drawn when the page is back
        // agy648 #9: the page's loads stop with the window
        _vm.Downloads.Changed -= DownloadsChanged;
        _vm.CliChanged -= CliChanged;
        // S6.50: leaving the page closes the microphone
        _vm.Dictated -= PutWords;
        _vm.OfferedChanged -= PutOffer;
        _vm.DictationChanged -= ShowVoice;
        _vm.DictationSaid -= SayVoice;
        _vm.StopListening();
        // S6.66: and ends a voice conversation
        _vm.TalkChanged -= ShowTalk;
        _vm.StopTalk();
        // S6.49: the web view goes with the window
        if (_preview is not null && ReferenceEquals(_canvasBody.Content, _preview.View)) _canvasBody.Content = null;
        _preview?.Dispose();
        _preview = null;
        foreach (var t in _tabs) t.Loading?.Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Narrow: the side bar folds to its rail (☰ opens it) and the right rail goes into ⋯. Focus: only the conversation.</summary>
    private void Layout(double width)
    {
        if (width <= 0) return;
        bool narrow = width < NarrowWidth;
        if (narrow != _narrow) _narrowOpen = null;
        _narrow = narrow;
        bool open = narrow ? _narrowOpen == true : !_userFold;
        if (_narrow && (_result.IsVisible || SidePanelOpen)) open = false;
        _side.IsVisible = open && !_focus;
        _sideRail.IsVisible = !open && !_focus;
        if (open && !_brandSide.Children.Contains(_mark)) { _brandRail.Children.Remove(_mark); _brandSide.Children.Add(_mark); }
        else if (!open && !_brandRail.Children.Contains(_mark)) { _brandSide.Children.Remove(_mark); _brandRail.Children.Add(_mark); }
        _title.IsVisible = open;
        bool rail = width >= RightRailWidth;
        _rail.IsVisible = rail && !_focus;
        _more.IsVisible = !rail;
        _top.IsVisible = !_focus;
        _focusExit.IsVisible = _focus;
    }

    internal void ToggleSide()
    {
        if (_narrow) _narrowOpen = !_side.IsVisible;
        else
        {
            _userFold = _side.IsVisible;
            _vm.Prefs.SideFolded = _userFold;
            Run(SavedOrSay);
        }
        Layout(Bounds.Width);
    }

    private void SetFocus(bool on)
    {
        _focus = on;
        if (on) { _result.IsVisible = false; _web.IsVisible = _canvas.IsVisible = _cli.IsVisible = false; }
        Layout(Bounds.Width);
    }

    private void ToggleTheme()
    {
        bool dark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        _host.SetTheme(dark ? "light" : "dark");
    }

    private void Keys(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && InCard(e.Source)) return;          // S6.70 (codex670 #9): the card's Esc
        // S6.LH3 (D14 A): Esc in the empty input takes the suggestion away
        if (e.Key == Key.Escape && ReferenceEquals(e.Source, _input) && (_input.Text ?? "").Length == 0 && _vm.Ghost.Length > 0) { _vm.ClearGhost(); e.Handled = true; return; }
        if (TalkSpace(e)) { CutTalk(); e.Handled = true; }
        else if (e.Key == Key.Escape)
        {
            if (_crumbEdit.IsVisible) { EndCrumbEdit(false); e.Handled = true; }          // S6.67 (codex667 #9): the name first
            else if (_vm.Talking) { _vm.StopTalk(); e.Handled = true; }
            else if (_vm.Listening || _vm.ListenStarting) { _vm.StopListening(); e.Handled = true; }
            else if (_overlay.IsVisible) { CloseOverlay(); e.Handled = true; }
            else if (_findBar.IsVisible) { CloseFind(); e.Handled = true; }
            else if (_focus) { SetFocus(false); e.Handled = true; }
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) { }          // AltGr is Ctrl and Alt: a letter
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.F) { OpenFind(); e.Handled = true; }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.OemPipe or Key.OemBackslash) { ToggleSide(); e.Handled = true; }
    }

    private void ShowPrefs()
    {
        _showingPrefs = true;
        _preset.Items.Clear();
        var presets = _vm.Prefs.Presets;
        foreach (var p in presets) _preset.Items.Add("✦ " + p.ShownName(_t) + (p.ShownTag(_t) is { Length: > 0 } tag ? " · " + tag : ""));
        _preset.SelectedIndex = Math.Max(0, presets.ToList().FindIndex(p => p.Id == _vm.Prefs.CurrentPreset.Id));
        _think.SelectedIndex = (int)_vm.Thinking;
        _showingPrefs = false;
        ShowCounts();
    }

    /// <summary>The model pill, the foot's counts, the hardware pill and the context ring.</summary>
    private void ShowCounts()
    {
        string model = _vm.Prefs.Model;
        _modelLabel.Text = _vm.CloudNow is { } cloud ? "☁ " + cloud.Name : ChatModels.NameOf(System.IO.Path.GetFileName(model));
        ShowCloudBar();
        _localTag.IsVisible = _vm.CloudNow is null;
        _footModels.Text = string.Format(CultureInfo.CurrentCulture, _t("chat.v10.models.count"), _modelCount);
        _footSkills.Text = _vm.Prefs.SkillsOn.Count.ToString(CultureInfo.InvariantCulture) + "/" + _vm.Prefs.Skills.Count.ToString(CultureInfo.InvariantCulture);
        var p = _vm.Prefs;
        _footSettings.Text = _t(p.SystemMessage.Length > 0 || p.Temperature is not null || p.GpuLayers != -1 || p.MaxTokens > 0 || p.RepeatPenalty > ChatPrefs.MinRepeat
            || p.HistoryTurns != 20 || p.Context != 8192 || p.Threads != 0 ? "chat.v10.settings.custom" : "chat.v10.settings.default");
        _hwLabel.Text = _vm.Prefs.HardwareConsent == true && _hw is { } hw ? hw.Short(_vm.Prefs.HardwareShown) : _t("chat.v10.hw");
        int total = _vm.Prefs.Context;
        _ctxArc.SweepAngle = Math.Clamp(360.0 * _vm.ContextUsed / Math.Max(1, total), 0, 359.9);
        ShowKb();
        _footMcp.Text = _vm.McpOn.ToString(CultureInfo.InvariantCulture);
        ShowCompareBar();
    }

    private async Task ReadMachine()
    {
        if (_vm.Prefs.HardwareConsent != true) return;
        var read = _vm.Machine;
        _hw = (await Task.Run(read)).Choose(_vm.Prefs.GpuChoice);          // V1.0.0
        ShowCounts();
    }

    private async Task CountModels()
    {
        var (models, _) = await _vm.Models();
        _modelCount = models.Count(m => m.Ready);
        ShowCounts();
    }

    private static Button SmallButton(string name, string content, string tip, Action action)
    {
        var b = ChatLook.Button(name, tip, ChatLook.Text(content, LeafMetrics.Small + 1), "chip", action);
        return b;
    }

    internal void Say(string key, params object[] args)
    {
        _status.Text = args.Length == 0 ? _t(key) : string.Format(CultureInfo.CurrentCulture, _t(key), args);
        _status.IsVisible = true;
        // S6.78 (P2 A): a note says its thing and goes (it stayed at the bottom of the page until the next one)
        int said = ++_said;
        _ = HideSaid(said);
    }

    private async Task HideSaid(int said)
    {
        await Task.Delay(SaidFor);
        if (said == _said) _status.IsVisible = false;
    }

    private int _said;

    private readonly Action<bool> _shortHero;
    private bool _heroLow;

    /// <summary>S6.78: below this height of the page (between the top bar and the input) the hero is drawn smaller.</summary>
    internal const double ShortHero = 560;

    internal bool HeroLow => _heroLow;

    /// <summary>S6.78 (P2 A): how long a note under the input stays.</summary>
    internal static TimeSpan SaidFor { get; set; } = TimeSpan.FromSeconds(10);

    internal void NewConversation()
    {
        CloseHistory();
        CloseEdit();
        _selected = null;
        _vm.New();
        ShowFolders();
        _input.Focus();
    }

    private void AddFolder()
    {
        if (_selected is null) { Say("chat.v10.folder.pick"); return; }
        StartEdit(EditKind.Move);
    }

    /// <summary>Enter or 送出: "/word" picks the command (the exact one, or the only one that fits); anything else is sent.</summary>
    private void Enter()
    {
        // S6.50: 送出 closes the microphone
        _vm.StopListening();
        string typed = _input.Text ?? "";
        string trimmed = typed.Trim();
        // S6.48 (N3 A): /fetch <address> reads a page into the next question (nothing is sent)
        if (trimmed.StartsWith("/fetch", StringComparison.OrdinalIgnoreCase) && (trimmed.Length == 6 || char.IsWhiteSpace(trimmed[6])))
        {
            _vm.StopTalk();   // S6.66
            string address = trimmed[6..].Trim();
            _input.Text = "";
            _slash.IsVisible = false;
            if (address.Length == 0) ShowFetch();
            else Explain("fetch", () => Fetch(address));
            return;
        }
        // S6.LH4 (M5 A): /記住 … and /記憶
        if (MemoryCommand(trimmed)) return;
        if (EvalCommand(trimmed)) return;          // S6.LH6
        if (trimmed.StartsWith('/') && !trimmed.Any(char.IsWhiteSpace))
        {
            _vm.StopTalk();   // S6.66
            var fits = _vm.Matching(trimmed);
            var tools = _vm.MatchingTools(trimmed);
            string word = trimmed[1..].ToLowerInvariant();
            // S6.45 (U5 A): a tool command first (the exact one, or the only one that fits with no template)
            // S6.47 (P5 A): /compact
            // it counts as one of the commands that fit: "/com" alone is it; "/co" with /code fits two (agy647 #11)
            bool compact = word.Length > 0 && "compact".StartsWith(word, StringComparison.Ordinal);
            // S6.70 (J2 A); codex670 #12: "/gu" alone is it too
            if (word == "guide" || (word.Length > 0 && "guide".StartsWith(word, StringComparison.Ordinal) && !compact && fits.Count == 0 && tools.Count == 0)) { ShowGuide(); return; }
            if (word == "compact" || (compact && fits.Count == 0 && tools.Count == 0)) { _input.Text = ""; _slash.IsVisible = false; ShowCompact(); return; }
            if (tools.FirstOrDefault(t => t.Command == word) is { Command.Length: > 0 } exact) PickTool(exact.Command, exact.Action);
            else if (!compact && fits.Count == 0 && tools.Count == 1) PickTool(tools[0].Command, tools[0].Action);
            else if ((fits.FirstOrDefault(f => f.Command == word) ?? (!compact && fits.Count == 1 && tools.Count == 0 ? fits[0] : null)) is { } pick) Pick(pick);
            else if (!compact && fits.Count == 0 && tools.Count == 0) Say("chat.home.slash.none");
            return;
        }
        // S6.48 (N6 A): a cloud model asks once per conversation first
        // S6.49 (W4 A): side by side: A then B (the cloud side asks once per conversation)
        if (_vm.Comparing)
        {
            if (trimmed.Length == 0 || _vm.Answering) return;
            if (!CompareReady(Enter)) return;
            if (_vm.SendCompare(typed)) { _input.Text = ""; _status.IsVisible = false; }
            CloseHistory();
            return;
        }
        // S6.LH3 (D7 A): while an answer comes, Enter interjects and Alt+Enter asks after it (not while a word is being put together)
        if (_vm.Answering)
        {
            if (trimmed.Length > 0) QueueTyped(_laterKey);
            return;
        }
        // S6.LH6 (E13 A): an evaluation uses the model now
        if (trimmed.Length > 0 && _vm.EvalRunning) { Say("chat.eval.running"); return; }
        if (trimmed.Length > 0 && !_vm.Answering && !CloudReady(Enter)) return;
        if (_vm.Send(typed)) { _input.Text = ""; _status.IsVisible = false; }
        CloseHistory();
    }

    // ---------------------------------------------------------------- /commands (spec 4.4: they only fill the prompt)

    private void ShowSlash()
    {
        var fits = _vm.Matching(_input.Text ?? "");
        _slash.Children.Clear();
        // S6.45 (U5 A): the tool commands first
        var tools = _vm.MatchingTools(_input.Text ?? "");
        for (int i = 0; i < tools.Count; i++)
        {
            var (command, action) = tools[i];
            string name = _t("chat.tool.cmd." + command);
            _slash.Children.Add(ChatLook.Button(Names.SlashTool(i), name, new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 10,
                Children = { ChatLook.Text("/" + command, LeafMetrics.Small + 1, "AccentText", FontWeight.SemiBold), ChatLook.Text(name, LeafMetrics.Small + 1),
                    ChatLook.Text(_t("chat.tool.label"), LeafMetrics.Label, "Muted") },
            }, "row", () => PickTool(command, action)));
        }
        for (int i = 0; i < fits.Count && i < 12; i++)
        {
            var template = fits[i];
            var b = ChatLook.Button(Names.SlashItem(i), template.Name,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { ChatLook.Text("/" + template.Command, LeafMetrics.Small + 1, "AccentText", FontWeight.SemiBold), ChatLook.Text(template.Name, LeafMetrics.Small + 1) } },
                "row", () => Pick(template));
            _slash.Children.Add(b);
        }
        // S6.47 (P5 A)
        string typed = (_input.Text ?? "").Trim();
        bool compact = typed.StartsWith('/') && !typed.Any(char.IsWhiteSpace) && "compact".StartsWith(typed[1..].ToLowerInvariant(), StringComparison.Ordinal);
        if (compact)
            _slash.Children.Insert(0, ChatLook.Button(Names.SlashCompact, _t("chat.v10.ctx.compact"), new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 10,
                Children = { ChatLook.Text("/compact", LeafMetrics.Small + 1, "AccentText", FontWeight.SemiBold), ChatLook.Text(_t("chat.v10.ctx.compact"), LeafMetrics.Small + 1) },
            }, "row", () => { _input.Text = ""; _slash.IsVisible = false; ShowCompact(); }));
        // S6.70 (J2 A): /guide
        bool guide = typed.StartsWith('/') && !typed.Any(char.IsWhiteSpace) && typed.Length > 1 && "guide".StartsWith(typed[1..].ToLowerInvariant(), StringComparison.Ordinal);
        if (guide)
            _slash.Children.Add(ChatLook.Button(Names.SlashGuide, _t("chat.guide.cmd"), new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 10,
                Children = { ChatLook.Text("/guide", LeafMetrics.Small + 1, "AccentText", FontWeight.SemiBold), ChatLook.Text(_t("chat.guide.cmd"), LeafMetrics.Small + 1) },
            }, "row", ShowGuide));
        MemorySlash(typed);          // S6.LH4 (M5 A)
        EvalSlash(typed);            // S6.LH6
        _slash.IsVisible = _slash.Children.Count > 0;          // S6.LH4: /記住, /記憶 too
    }

    /// <summary>A template: with blanks, a small form to fill (with a preview); without, its words go into the input.</summary>
    internal void Pick(ChatTemplate template)
    {
        CloseOverlay();
        _slash.IsVisible = false;
        // agy S6.45 #10: a tool form still loading does not draw into this one
        _toolForm++;
        var blanks = template.Blanks();
        if (blanks.Count == 0) { Fill(template.Text); return; }
        _slashForm.Children.Clear();
        _slashForm.Children.Add(ChatLook.Text("/" + template.Command + "  " + template.Name, LeafMetrics.Label, "Muted", FontWeight.SemiBold));
        var boxes = new List<TextBox>();
        var preview = ChatLook.Text("", LeafMetrics.Small, "Muted", wrap: true);
        void Preview()
        {
            var values = new Dictionary<string, string>();
            for (int i = 0; i < blanks.Count; i++) values[blanks[i].Name] = boxes[i].Text ?? "";
            string filled = template.Fill(values);
            preview.Text = filled.Length > 400 ? filled[..400] + "…" : filled;
        }
        for (int i = 0; i < blanks.Count; i++)
        {
            var (name, value) = blanks[i];
            var box = new TextBox { Name = Names.Blank(i), Text = value, PlaceholderText = name, AcceptsReturn = value.Length == 0, TextWrapping = TextWrapping.Wrap, MaxHeight = 140 };
            AutomationProperties.SetName(box, name);
            boxes.Add(box);
            _slashForm.Children.Add(new StackPanel { Spacing = 2, Children = { ChatLook.Text(name, LeafMetrics.Small, "Muted"), box } });
        }
        foreach (var b in boxes) b.TextChanged += (_, _) => Preview();
        Preview();
        var fill = ChatLook.Button(Names.SlashFill, _t("chat.home.slash.fill"), ChatLook.Text(_t("chat.home.slash.fill"), LeafMetrics.Small + 1, "OnAccent", FontWeight.SemiBold), "primary", () =>
        {
            var values = new Dictionary<string, string>();
            for (int i = 0; i < blanks.Count; i++) values[blanks[i].Name] = boxes[i].Text ?? "";
            _slashForm.IsVisible = false;
            Fill(template.Fill(values));
        });
        var cancel = SmallButton("", _t("chat.home.cancel"), _t("chat.home.cancel"), () => _slashForm.IsVisible = false);
        _slashForm.Children.Add(preview);
        _slashForm.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { fill, cancel } });
        _slashForm.IsVisible = true;
        boxes[0].Focus();
    }

    private void Fill(string text)
    {
        _input.Text = text;
        _input.CaretIndex = text.Length;
        _input.Focus();
    }

    // ---------------------------------------------------------------- attachments (spec 4.5)

    private async Task PickFile()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true, Title = _t("chat.home.attach.file") });
        await AttachPaths([.. files.Select(f => f.TryGetLocalPath()).OfType<string>()]);
    }

    /// <summary>Files picked or dropped.</summary>
    internal async Task AttachPaths(IReadOnlyList<string> paths)
    {
        foreach (string path in paths)
            if (await _vm.Attach(path) is { } problem) Say(problem);
    }

    internal void AttachCurrentPage()
    {
        if (!_vm.AttachPage(_page())) Say("chat.home.attach.nopage");
    }

    private void ShowPending()
    {
        _pending.Children.Clear();
        for (int i = 0; i < _vm.Pending.Count; i++)
        {
            int at = i;
            var a = _vm.Pending[i];
            var x = ChatLook.Button(Names.Unattach(i), _t("chat.home.attach.remove") + " " + a.Name, ChatIcons.Of("x", 12), "icon", () => _vm.Unattach(at));
            (x.Width, x.Height) = (22, 22);
            string name = a.Name + (a.Text.Length == 0 && a.Kind != "page" ? " " + _t("chat.home.attach.nametext") : "");
            var chip = new Border
            {
                Padding = new Thickness(10, 3, 3, 3), Margin = new Thickness(0, 0, 6, 4), CornerRadius = new CornerRadius(999),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { ChatIcons.Of(a.Kind == "page" ? "link" : "file", 14, "AccentText"), ChatLook.Text(name, LeafMetrics.Small, "AccentText"), x } },
            };
            chip[!Border.BackgroundProperty] = ChatLook.Res("AccentSoft");
            _pending.Children.Add(chip);
        }
        _pending.IsVisible = _vm.Pending.Count > 0;
    }

    /// <summary>The result panel shows a text (an attachment's for now; S6.45's tools put their results here).</summary>
    internal void ShowResult(string title, string text)
    {
        _resultTitle.Text = title;
        _resultText.Text = text;
        _web.IsVisible = _canvas.IsVisible = _cli.IsVisible = false;
        _result.IsVisible = true;
        Layout(Bounds.Width);
    }

    // ---------------------------------------------------------------- the side bar (LC7 A; V10's folders, pins, ⋯)

    private void ReadList() => Run(ReadListNow);

    private async Task ReadListNow()
    {
        int turn = ++_listTurn;
        var saved = await _vm.Saved();
        if (turn != _listTurn) return;
        _saved = saved;
        if (_selected is { } s) _selected = _saved.FirstOrDefault(c => c.Id == s.Id);
        await FilterNow();
    }

    private async Task FilterNow()
    {
        int turn = ++_filterTurn;
        string search = _search.Text ?? "";
        var all = _saved;
        IReadOnlyList<ChatConversation> shown = search.Trim().Length == 0 ? all
            : await Task.Run(() => (IReadOnlyList<ChatConversation>)[.. all.Where(c => HomeChatViewModel.Matches(c, search))]);
        if (turn != _filterTurn) return;
        _shown = shown;
        ShowFolders();
    }

    private void ShowFolders()
    {
        var shown = _shown;
        _convCount.Text = _t("chat.v10.recent") + "  " + _saved.Count.ToString(CultureInfo.InvariantCulture);
        _folders.Children.Clear();
        int item = 0, folder = 0;
        // the heads keep S6.43's names and words (📁 + the folder); V10's count is beside them
        void Head(string title, string mark, int count)
        {
            var name = ChatLook.Text(mark + " " + title, LeafMetrics.Small, "Muted", FontWeight.SemiBold);
            name.Name = Names.Folder(folder++);
            var h = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(4, 8, 0, 2),
                Children = { name, ChatLook.Text(count.ToString(CultureInfo.InvariantCulture), LeafMetrics.Small, "Muted") } };
            _folders.Children.Add(h);
        }
        void Row(ChatConversation c)
        {
            int index = item++;
            var title = ChatLook.Text((c.Cloud is not null ? "☁ " : "") + (c.From is not null ? "⎇ " : "") + (c.Title.Length > 0 ? c.Title : "…"), LeafMetrics.Small + 1);
            // S6.70 (spec 3.4): its card waits for you
            bool waits = c.Id == _vm.Id && _vm.WaitsForYou;
            Control content = title;
            if (waits)
            {
                // codex670 #10: a long name is cut, the mark stays
                var mark = ChatLook.Text("· " + _t("chat.wait.you"), LeafMetrics.Label, "AccentText", FontWeight.SemiBold);
                mark.Name = Names.Waiting;
                mark.Margin = new Thickness(6, 0, 0, 0);
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                var both = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { title, mark } };
                Grid.SetColumn(mark, 1);
                content = both;
            }
            var row = new Button
            {
                Name = Names.Item(index), Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 6, 30, 6), CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Tag = c.Id,
            };
            if (c.Id == _vm.Id || c.Id == _selected?.Id) row[!Button.BackgroundProperty] = ChatLook.Res("Hover");
            ToolTip.SetTip(row, c.Title + "\n" + c.Updated.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            AutomationProperties.SetName(row, (c.Title.Length > 0 ? c.Title : "…") + (waits ? "，" + _t("chat.wait.you") : ""));
            row.Click += (_, _) => Choose(c);
            Button? menu = null;
            menu = ChatLook.Button(Names.ItemMenu(index), _t("chat.v10.conv.menu") + " " + (c.Title.Length > 0 ? c.Title : "…"), ChatIcons.Of("dots", 14, "Muted"), "icon", () => ShowConversationMenu(c, menu!));
            (menu.Width, menu.Height, menu.HorizontalAlignment, menu.Margin) = (26, 26, HorizontalAlignment.Right, new Thickness(0, 0, 2, 0));
            _folders.Children.Add(new Panel { Children = { row, menu } });
        }
        // S6.70 (spec 3.4): a conversation not saved yet (its first answer waits for a card) is shown on top while it waits
        if (_vm.WaitsForYou && !_saved.Any(c => c.Id == _vm.Id))          // codex670 #11: not saved (not: not found by the search)
        {
            string first = _vm.Lines.FirstOrDefault(l => l.Role == "user")?.Text ?? "";
            string name = _vm.Title.Length > 0 ? _vm.Title : first.Length > 40 ? first[..40] + "…" : first.Length > 0 ? first : "…";
            var mark = ChatLook.Text("· " + _t("chat.wait.you"), LeafMetrics.Label, "AccentText", FontWeight.SemiBold);
            mark.Name = Names.Waiting;
            var now = new Button
            {
                Name = Names.WaitingRow, Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { ChatLook.Text(name, LeafMetrics.Small + 1), mark } },
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 6), CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(0),
            };
            now[!Button.BackgroundProperty] = ChatLook.Res("Hover");
            AutomationProperties.SetName(now, name + "，" + _t("chat.wait.you"));
            now.Click += (_, _) => { if (WaitingKeys() is { } keys) { keys.BringIntoView(); keys.Focus(); } };
            _folders.Children.Add(now);
        }
        var pinned = shown.Where(c => _vm.Pinned(c.Id)).ToList();
        if (pinned.Count > 0)
        {
            Head(_t("chat.v10.pinned"), "📌", pinned.Count);
            foreach (var c in pinned) Row(c);
        }
        foreach (var group in shown.Where(c => !_vm.Pinned(c.Id)).GroupBy(c => c.Folder).OrderBy(g => g.Key.Length == 0 ? 1 : 0).ThenBy(g => g.Key, StringComparer.CurrentCulture))
        {
            Head(group.Key.Length > 0 ? group.Key : _t("chat.home.folder.none"), "📁", group.Count());
            foreach (var c in group) Row(c);
        }
        if (shown.Count == 0 && !_vm.WaitsForYou) _folders.Children.Add(ChatLook.Text(_t("chat.home.history.none"), LeafMetrics.Small, "Muted", wrap: true));
        _actions.IsVisible = _selected is not null && !_edit.IsVisible;
    }

    /// <summary>Picking a conversation in the side bar opens it and offers 改名/移動/刪除 for it.</summary>
    internal void Choose(ChatConversation c)
    {
        CloseEdit();
        _selected = c;
        if (!_vm.Answering && c.Id != _vm.Id) _ = _vm.OpenLatest(c);          // S6.68 (F2 A)
        if (_narrow) { _narrowOpen = false; Layout(Bounds.Width); }
        ShowFolders();
    }

    private void StartEdit(EditKind kind)
    {
        if (_selected is not { } c) return;
        CloseOverlay();
        Unfold(Folds.Recent);          // codex677 #15: the box is in the recent list
        if (_narrow && !_side.IsVisible) { _narrowOpen = true; Layout(Bounds.Width); }
        _editing = kind;
        _editPicks.Children.Clear();
        _editBox.IsVisible = kind != EditKind.Delete;
        switch (kind)
        {
            case EditKind.Rename:
                _editLabel.Text = _t("chat.home.name");
                _editBox.Text = c.Title;
                _editBox.PlaceholderText = "";
                break;
            case EditKind.Move:
                _editLabel.Text = _t("chat.home.move");
                _editBox.Text = "";
                _editBox.PlaceholderText = _t("chat.v10.folder.newmove");
                var folders = _saved.Select(s => s.Folder).Prepend("").Distinct().ToList();
                for (int i = 0; i < folders.Count; i++)
                {
                    string f = folders[i];
                    var pick = SmallButton(Names.FolderPick(i), (f == c.Folder ? "✓ " : "") + (f.Length > 0 ? f : _t("chat.home.folder.none")), f.Length > 0 ? f : _t("chat.home.folder.none"), () => Run(() => Done(_vm.Move(c, f))));
                    pick.HorizontalAlignment = HorizontalAlignment.Stretch;
                    pick.HorizontalContentAlignment = HorizontalAlignment.Left;
                    _editPicks.Children.Add(pick);
                }
                break;
            case EditKind.Delete:
                _editLabel.Text = _t("chat.home.delete") + "「" + c.Title + "」？" + _t("chat.home.delete.note");
                break;
        }
        AutomationProperties.SetName(_editBox, _editLabel.Text);
        _edit.IsVisible = true;
        _actions.IsVisible = false;
        if (_editBox.IsVisible) { _editBox.Focus(); _editBox.SelectAll(); }
    }

    private async Task EditOk()
    {
        if (_selected is not { } c) { CloseEdit(); return; }
        switch (_editing)
        {
            case EditKind.Rename: await Done(_vm.Rename(c, _editBox.Text ?? "")); break;
            case EditKind.Move: await Done(_vm.Move(c, _editBox.Text ?? "")); break;
            case EditKind.Delete:
                _edit.IsEnabled = false;
                bool deleted = await _vm.Delete(c);
                Say(deleted ? "chat.home.delete.note" : "chat.home.delete.failed");
                if (deleted) _selected = null;
                CloseEdit();
                break;
            default: CloseEdit(); break;
        }
    }

    /// <summary>agy S6.43 #3: nothing else can be changed until it is written; the list is read again by <see cref="HomeChatViewModel.Stored"/>.</summary>
    private async Task Done(Task<bool> write)
    {
        _edit.IsEnabled = false;
        bool ok = await write;
        if (!ok) Say("chat.home.savefailed");
        CloseEdit();
    }

    private void CloseEdit()
    {
        _edit.IsEnabled = true;
        _editing = EditKind.None;
        _edit.IsVisible = false;
        _actions.IsVisible = _selected is not null;
    }

    // ---------------------------------------------------------------- 最近 (S6.42)

    /// <summary>Also a list still being read does not open later.</summary>
    private void CloseHistory()
    {
        _historyTurn++;
        _history.IsVisible = false;
    }

    private async Task ToggleHistory()
    {
        if (_history.IsVisible) { CloseHistory(); return; }
        int turn = ++_historyTurn;
        var saved = await _vm.Saved();
        if (turn != _historyTurn) return;
        _history.Children.Clear();
        if (saved.Count == 0) _history.Children.Add(ChatLook.Text(_t("chat.home.history.none"), LeafMetrics.Small, "Muted"));
        for (int i = 0; i < saved.Count && i < 20; i++)
        {
            var c = saved[i];
            var pick = new Button
            {
                Name = Names.Saved(i), Content = (c.Title.Length > 0 ? c.Title : "…") + "  ·  " + c.Updated.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 6), BorderThickness = new Thickness(0),
            };
            pick[!Button.ForegroundProperty] = ChatLook.Res("Text");
            AutomationProperties.SetName(pick, c.Title.Length > 0 ? c.Title : "…");
            pick.Click += async (_, _) =>
            {
                if (!await _vm.OpenLatest(c)) return;          // S6.68 (F2 A)
                _selected = c;
                CloseHistory();
                ShowFolders();
            };
            _history.Children.Add(pick);
        }
        _history.IsVisible = true;
    }

    // ---------------------------------------------------------------- find (V10's findBar)

    internal void OpenFind()
    {
        CloseOverlay();
        _findBar.IsVisible = true;
        _findInput.Focus();
        _findInput.SelectAll();
        Find(0);
    }

    private void CloseFind()
    {
        _findBar.IsVisible = false;
        _found = [];
        _foundAt = -1;
        Mark();
    }

    /// <summary>The lines with the words (case not minded); <paramref name="step"/> moves to the next (1) or the one before (-1).</summary>
    internal void Find(int step)
    {
        string q = (_findInput.Text ?? "").Trim();
        _found = q.Length == 0 ? [] : [.. Enumerable.Range(0, _vm.Lines.Count).Where(i => _vm.Lines[i].Text.Contains(q, StringComparison.OrdinalIgnoreCase))];
        if (_found.Count == 0) _foundAt = -1;
        else if (step == 0) _foundAt = Math.Clamp(_foundAt, 0, _found.Count - 1);
        else _foundAt = ((_foundAt < 0 ? (step > 0 ? -1 : 0) : _foundAt) + step + _found.Count) % _found.Count;
        _findCount.Text = q.Length == 0 ? "" : _found.Count == 0 ? _t("chat.v10.find.none")
            : (_foundAt + 1).ToString(CultureInfo.InvariantCulture) + " / " + _found.Count.ToString(CultureInfo.InvariantCulture);
        Mark();
    }

    /// <summary>The line found is outlined and brought into view.</summary>
    private void Mark()
    {
        // agy647 #6: by the line's own box (the bars, the summary's card and its fold are not lines)
        for (int i = 0; i < _boxes.Count && i < _vm.Lines.Count; i++)
            if ((_foundAt >= 0 && _foundAt < _found.Count && _found[_foundAt] == i ? Drawn(i) : _boxes[i]) is Border b and not Waiting)
            {
                bool here = _foundAt >= 0 && _foundAt < _found.Count && _found[_foundAt] == i;
                // agy S6.45 #12: a tool card keeps its own outline
                bool tool = i < _vm.Lines.Count && _vm.Lines[i].Role == "tool";
                b.BorderThickness = new Thickness(here ? 2 : tool ? 1 : 0);
                if (here)
                {
                    if (_fold is { IsExpanded: false } fold && InFold(b)) fold.IsExpanded = true;
                    b[!Border.BorderBrushProperty] = ChatLook.Res("Accent");
                    b.BringIntoView();
                }
                else if (tool) b[!Border.BorderBrushProperty] = ChatLook.Res(_vm.Lines[i].ToolState == "asking" ? "Accent" : "Line");
            }
    }

    // ---------------------------------------------------------------- the conversation

    /// <summary>S6.70: the lines drawn; the focus kept where it was among them; then a new card and 等你回答 (<see cref="AfterShow"/>).</summary>
    private void Show(bool grew)
    {
        var focused = grew ? null : TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        bool inLines = focused is not null && Avalonia.VisualTree.VisualExtensions.IsVisualAncestorOf(_lines, focused);
        ShowLines(grew);
        if (grew) return;
        if (inLines && TopLevel.GetTopLevel(focused) is not null && !focused!.IsFocused) focused.Focus();
        // codex670 #8: drawn anew: the same place on the new card (by its name)
        else if (inLines && TopLevel.GetTopLevel(focused) is null && focused!.Name is { Length: > 0 } was
            && Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(_lines).OfType<Control>().FirstOrDefault(c => c.Name == was) is { } again) again.Focus();
        AfterShow();
    }

    private void ShowLines(bool grew)
    {
        ShowVoice();
        _idle.IsVisible = !_vm.Active;
        _conversation.IsVisible = _vm.Active;
        _tools.IsVisible = _vm.Active;
        _send.IsVisible = !_vm.Answering;
        _stop.IsVisible = _vm.Answering;
        ShowSteerAndGhost();          // S6.LH3
        _note.Text = _vm.SaveFailed
            ? _vm.Recovered.Length > 0 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, _t("chat.home.savefailed.kept"), _vm.Recovered) : _t("chat.home.savefailed")
            : _vm.Aside.Length > 0 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, _t("chat.home.broke.kept"), _vm.Aside)
            : _vm.OldBack ? _t("chat.home.putback")          // CHAT_RISKS R4c A
            : _vm.Updated ? _t("chat.home.synced") : _vm.Copied ? _t("chat.home.synced.copy")          // CHAT_RISKS R3 (Q2 A)
            : _t("chat.home.hint");          // S6.77 (Q1 A #1, #2)
        _recoveryOpen.IsVisible = _vm.SaveFailed && _vm.Recovered.Length > 0 || !_vm.SaveFailed && _vm.Aside.Length > 0;
        if (grew && _last is not null && _vm.Lines.Count > 0)
        {
            var line = _vm.Lines[^1];
            _last.Text = Shown(line);
            if (line.Text.Length > 0 && _lastMuted)
            {
                _last[!TextBlock.ForegroundProperty] = ChatLook.Res("Text");
                _lastMuted = false;
            }
            if (_lastThought is not null && _lastThoughtBox is not null)
            {
                // agy S6.43 #10: the folded thinking is filled in when it is opened
                if (_lastThoughtBox.IsExpanded) _lastThought.Text = line.Thought;
                _lastThoughtBox.IsVisible = line.Thought.Length > 0;
            }
            if (AtEnd()) Dispatcher.UIThread.Post(_scroll.ScrollToEnd, DispatcherPriority.Background);          // S6.67 (codex667 #8): only when the person reads the end
            return;
        }
        if (_think.SelectedIndex != (int)_vm.Thinking) ShowPrefs();
        ShowCrumb();
        ShowCounts();
        ShowPending();
        ShowQueued();          // S6.LH3 (D11 A)
        _lines.Children.Clear();
        (_last, _lastThought, _lastThoughtBox) = (null, null, null);
        var drawn = new Dictionary<ChatLine, (string Key, Control Box)>();
        // S6.47 (P4, P5 A): where a branch came from; the summary's card and the turns it stands for, folded
        if (BranchFromBar() is { } from) _lines.Children.Add(from);
        StackPanel? old = null;
        _boxes.Clear();
        _fold = null;
        if (_vm.Summary is { } summary)
        {
            _lines.Children.Add(SummaryCard(summary));
            old = new StackPanel { Spacing = 14 };
            var fold = new Expander { Name = Names.CompactOld, Header = string.Format(CultureInfo.CurrentCulture, _t("chat.compact.old"), summary.Turns), Content = old,
                HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(fold, string.Format(CultureInfo.CurrentCulture, _t("chat.compact.old"), summary.Turns));
            // opened stays open when the conversation is drawn again
            fold.IsExpanded = _foldOpen;
            fold.PropertyChanged += (_, e) => { if (e.Property == Expander.IsExpandedProperty) _foldOpen = fold.IsExpanded; };
            _lines.Children.Add(fold);
            _fold = fold;
        }
        else _foldOpen = false;
        if (_vm.Compacting)
        {
            var busy = ChatLook.Text(_t("chat.compact.busy.now"), LeafMetrics.Small, "Muted");
            busy.Name = Names.Compacting;
            _lines.Children.Add(busy);
        }
        string KeyOf(int i, ChatLine line)
        {
            bool lastAnswer = i == _vm.Lines.Count - 1 && !_vm.Answering;
            return string.Join('|', i, line.Text.Length, line.Text.GetHashCode(StringComparison.Ordinal), line.Stopped, line.Broke, line.Problem, line.Detail, line.Thought.Length, line.Attachments.Count, lastAnswer, line.ToolState, line.ToolSummary, line.ToolOutput.Length,
                // agy S6.46 #1: the cards and 📖's note too
                line.KnowledgeNote, line.ContextNote, line.ContextCompact, string.Concat(line.Citations.Select(c => c.N + c.State + (c.Cited ? "c" : "") + ";")),
                // S6.47: being read aloud; 分支 can be pressed
                ReferenceEquals(_vm.Speaking, line), _vm.Answering, _vm.NoVoice, _vm.Talking,
                // S6.49: side by side
                line.Chosen, line.SideState, Bounds.Width < NarrowWidth, line.Done,
                // S6.LH3: the to-do list; a card waiting while something was interjected
                line.Todos is { } todos ? string.Concat(todos.Select(t => t.Id + t.Status + t.Content.Length + ";")) : "", line.Steer,
                line.ToolState == "asking" ? _vm.Queued.Count(q => q.Steer) : 0,
                // CHAT_VERSIONS: which version
                line.Versions.Count, line.Shown,
                // S6.LH5: the turn card, and what became of its changes
                TurnKey(line));
        }
        // S6.67: many lines to be drawn again (a long conversation opened, or one that begins or ends an answer, codex667 #4): the older ones wait
        // S6.68 (F5 A): side-by-side answers too (one key for every line, codex667 2nd #8), and they wait in their columns as the others do
        bool many = Enumerable.Range(0, _vm.Lines.Count).Count(i => !(_drawn.TryGetValue(_vm.Lines[i], out var d) && d.Key == KeyOf(i, _vm.Lines[i]))) > DrawnAtOnce;
        bool atEnd = AtEnd(), sent = _vm.Lines.Skip(_shownCount).Any(l => l.Role == "user");
        var counts = _vm.TurnCounts();          // S6.68 (F5 A): once, not for every line
        for (int i = 0; i < _vm.Lines.Count; i++)
        {
            var line = _vm.Lines[i];
            string key = KeyOf(i, line);
            var box = !line.Streaming && _drawn.TryGetValue(line, out var was) && was.Key == key ? was.Box : Waits(many, i, line) ? WaitingBox(i, line) : Line(i, line);
            if (!line.Streaming) drawn[line] = (key, box);
            // S6.47: a line drawn before may sit in the summary's fold (or out of it) from the last time
            if (box.Parent is Panel was2) was2.Children.Remove(box);
            _boxes.Add(Own(box));
            if (old is not null && counts[i] <= _vm.Summary!.Turns) old.Children.Add(box);
            else _lines.Children.Add(box);
            if (line.Side.Length == 0 && BranchMarker(i, counts) is { } marker) (old is not null && counts[i] <= _vm.Summary!.Turns ? old : _lines).Children.Add(marker);
            // S6.49: the answers of a side-by-side turn go into columns together
            if (line.Side.Length > 0)
            {
                var target = (Panel)box.Parent!;
                target.Children.Remove(box);
                var sides = new List<(int, Control)> { (i, box) };
                while (i + 1 < _vm.Lines.Count && _vm.Lines[i + 1].Group == line.Group && _vm.Lines[i + 1].Side.Length > 0)
                {
                    i++;
                    var next = _vm.Lines[i];
                    string nextKey = KeyOf(i, next);
                    var nextBox = !next.Streaming && _drawn.TryGetValue(next, out var nw) && nw.Key == nextKey ? nw.Box : Waits(many, i, next) ? WaitingBox(i, next) : Line(i, next);
                    if (!next.Streaming) drawn[next] = (nextKey, nextBox);
                    if (nextBox.Parent is Panel np) np.Children.Remove(nextBox);
                    _boxes.Add(Own(nextBox));
                    sides.Add((i, nextBox));
                }
                target.Children.Add(SideGroup(line.Group, sides));
                // agy649 #8: the branches of a side-by-side turn under its columns
                if (BranchMarker(i, counts) is { } sideMarker) target.Children.Add(sideMarker);
            }
        }
        _drawn = drawn;
        DrawWaiting();
        ShowNodes();
        CanvasAnswered();
        if (_findBar.IsVisible) Find(0);
        // S6.67 (codex667 #8): to the end for another conversation or a new line, not for a name or a branch's note
        // codex667 2nd #9, #10: or while the person was at the end, or when they asked something; not for a card or a fused answer further up
        if (_vm.Id != _shownId || atEnd || sent && _vm.Lines.Count > _shownCount) Dispatcher.UIThread.Post(_scroll.ScrollToEnd, DispatcherPriority.Background);
        (_shownId, _shownCount) = (_vm.Id, _vm.Lines.Count);
    }

    private string Shown(ChatLine line) =>
        line.Problem is { } p ? _t("chat.home.problem." + p) + (line.Detail.Length > 0 ? " (" + line.Detail + ")" : "")
        // S6.LH1 (H4 A): the service is busy (after what earlier rounds said)
        : line.Streaming && line.Waiting.Length > 0 ? (line.Text.Length > 0 ? line.Text + "\n\n" : "") + line.Waiting
        : line.Text.Length == 0 && line.Streaming && line.SideState.Length > 0 ? _t("chat.compare." + line.SideState)
        : line.Text.Length == 0 && line.Streaming ? _t("chat.home.thinking")
        : line.Text + (line.Stopped ? " " + _t("chat.home.stopped") : line.Broke && !line.Streaming ? " " + _t("chat.home.broke") : "");          // S6.77 (Q1 A #2)

    /// <summary>A line: [who (+ the thinking, folded)] [the words: Markdown once the answer is whole] [attachments] [the answer's
    /// actions]. The words are the second child (tests read them there). Questions are dark bubbles on the right (V10's .msg-user);
    /// answers lie on the page.</summary>
    private Control Line(int i, ChatLine line)
    {
        if (line.Role == "tool") return ToolLine(i, line);
        if (line.Role == ChatTodos.Role) return TodoCard(i, line);          // S6.LH3 (D4 A)
        bool mine = line.Role == "user";
        string shown = Shown(line);
        Control body;
        SelectableTextBlock? plain = null;
        if (mine || line.Streaming || line.Problem is not null)
        {
            plain = new SelectableTextBlock { Text = shown, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body + 1) };
            plain[!TextBlock.ForegroundProperty] = ChatLook.Res(mine ? "UserText" : line.Streaming && line.Text.Length == 0 ? "Muted" : "Text");
            body = plain;
        }
        else body = MarkdownView.WithCanvas(OpenCanvas, () => line.Citations.Count > 0 ? CitedMarkdown(i, line, shown) : MarkdownView.Render(shown, _t, Copy, (lang, code) => Run(() => SaveCode(lang, code))));
        var who = new StackPanel { Spacing = 4 };
        // S6.LH3 (D10 A): an interjection says so
        Control steerLabel = ChatLook.Text(_t("chat.steer.label"), LeafMetrics.Small, "Muted", FontWeight.SemiBold);
        steerLabel.Name = Names.SteerLabel(i);
        who.Children.Add(mine ? line.Steer ? steerLabel : new Panel { IsVisible = false }
            : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { ChatIcons.Of("sprout", 16, "Accent"), ChatLook.Text(_t("chat.home.leaf"), LeafMetrics.Small, "Muted", FontWeight.SemiBold) } });
        AutomationProperties.SetName(who, _t(mine ? "chat.home.you" : "chat.home.leaf"));
        Expander? thoughtBox = null;
        SelectableTextBlock? thought = null;
        if (!mine && (line.Thought.Length > 0 || line.Streaming))
        {
            thought = new SelectableTextBlock { Text = line.Thought, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
            thought[!TextBlock.ForegroundProperty] = ChatLook.Res("Muted");
            thoughtBox = new Expander
            {
                Name = Names.Thought(i), Header = _t("chat.home.thought"), Content = new ScrollViewer { Content = thought, MaxHeight = 240 },
                IsExpanded = false, IsVisible = line.Thought.Length > 0, HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(12),
            };
            who.Children.Add(thoughtBox);
        }
        var parts = new StackPanel { Spacing = 6, Children = { who, body } };
        if (line.Attachments.Count > 0)
        {
            var files = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6 };
            for (int a = 0; a < line.Attachments.Count; a++)
            {
                var file = line.Attachments[a];
                files.Children.Add(ChatLook.Button(Names.Attached(i, a), file.Name, ChatLook.IconText(file.Kind == "page" ? "link" : "file", file.Name, LeafMetrics.Small), "chip", () =>
                    ShowResult(file.Name, file.Text.Length > 0 ? file.Text : _t("chat.home.attach.nametext"))));
            }
            parts.Children.Add(files);
        }
        // S6.65: no model yet: where to get one
        if (line.Problem == "model") parts.Children.Add(Left(Primary(Names.GetModel(i), "chat.official.open", () => ShowModels())));
        // CHAT_RISKS R4b A: no words came: asked again from here
        if (line.Problem is "empty" or "thought" && i == _vm.Lines.Count - 1 && !_vm.Answering)
            parts.Children.Add(Left(Primary(Names.Regenerate, "chat.v10.line.redo", () => { if (CloudReady(() => _vm.Regenerate())) _vm.Regenerate(); })));
        // S6.46 (K5 A)
        if (!mine && (line.Citations.Count > 0 || line.KnowledgeNote.Length > 0 || line.ContextNote.Length > 0 && !line.Streaming)) parts.Children.Add(Cites(i, line));
        // S6.52 (Y2 A): what the tools really did (Leaf Studio's words)
        if (!mine && line.Done.Length > 0)
        {
            var done = ChatLook.Text(line.Done, LeafMetrics.Small, "Muted", wrap: true);
            done.Name = Names.Done(i);
            parts.Children.Add(done);
        }
        // S6.LH5 (G5 A): what the answer proposed to change, above its buttons
        if (!mine && line.Changes is { Count: > 0 }) parts.Children.Add(TurnCard(i, line));
        if (!mine && !line.Streaming && line.Problem is null && line.Text.Length > 0)
        {
            string text = line.Text;
            var acts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            if (line.Versions.Count >= 2) Versions(acts, i, line);          // CHAT_VERSIONS (V11 A)
            acts.Children.Add(ChatLook.Button(Names.LineCopy(i), _t("chat.v10.line.copy") + " " + N(i), ChatIcons.Of("copy", 15, "Muted"), "icon", () => Copy(text)));
            if (i == _vm.Lines.Count - 1 && !_vm.Answering && !line.Direct && line.Side.Length == 0)
                acts.Children.Add(ChatLook.Button(Names.Regenerate, _t("chat.v10.line.redo"), ChatIcons.Of("redo", 15, "Muted"), "icon", () => { if (CloudReady(() => _vm.Regenerate())) _vm.Regenerate(); }));
            // S6.47 (P7, P1, P4 A)
            bool speaking = ReferenceEquals(_vm.Speaking, line);
            var speak = ChatLook.Button(Names.LineSpeak(i), _t(speaking ? "chat.speak.stop" : "chat.v10.line.speak") + " " + N(i),
                ChatIcons.Of(speaking ? "stop" : "speaker", 15, speaking ? "AccentText" : "Muted"), "icon", () => Run(async () =>
                {
                    if (await _vm.Speak(line) is { } said) Say(said);
                }));
            if (_vm.NoVoice || _vm.Talking)
            {
                speak.IsEnabled = false;
                ToolTip.SetTip(speak, _t(_vm.Talking ? "chat.talk.micoff" : "chat.speak.novoice"));
                ToolTip.SetShowOnDisabled(speak, true);
            }
            acts.Children.Add(speak);
            int at = i;
            acts.Children.Add(ChatLook.Button(Names.LineExport(i), _t("chat.v10.line.export") + " " + N(i), ChatIcons.Of("export", 15, "Muted"), "icon", () => ShowExport(AnswerTitle(at), text)));
            if (_vm.Memory is not null) acts.Children.Add(RememberButton(i, text, 15));          // S6.LH4 (M4 A)
            var branch = ChatLook.Button(Names.LineBranch(i), _t("chat.v10.line.branch") + " " + N(i), ChatIcons.Of("branch", 15, "Muted"), "icon", () => BranchAt(line));
            branch.IsEnabled = !_vm.Answering;
            acts.Children.Add(branch);
            parts.Children.Add(acts);
        }
        else if (mine && !_vm.Answering && line.Text.Length > 0)
        {
            // S6.47 (P4 A): a question can be branched from too
            var branch = ChatLook.Button(Names.LineBranch(i), _t("chat.v10.line.branch") + " " + N(i), ChatIcons.Of("branch", 13, "Muted"), "icon", () => BranchAt(line));
            branch.Opacity = 0.7;
            // S6.LH4 (M4 A): 記住 beside it
            var mineActs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right };
            if (_vm.Memory is not null)
            {
                var remember = RememberButton(i, line.Text, 13);
                remember.Opacity = 0.7;
                mineActs.Children.Add(remember);
            }
            mineActs.Children.Add(branch);
            parts.Children.Add(mineActs);
        }
        var box = new Border
        {
            Name = Names.Line(i), Child = parts, Padding = mine ? new Thickness(16, 11) : new Thickness(6, 4),
            CornerRadius = mine ? new CornerRadius(18, 18, 4, 18) : new CornerRadius(12),
            MaxWidth = mine ? BarWidth * 0.8 : BarWidth, HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
        };
        if (line.Problem is not null) { box[!Border.BackgroundProperty] = Leaf.Res("WarnSoft"); box.Padding = new Thickness(14, 10); }
        else if (mine) { box[!Border.BackgroundProperty] = ChatLook.Res("UserFrom"); box.BoxShadow = ChatLook.Surface; }
        else box.Background = Brushes.Transparent;
        AutomationProperties.SetName(box, mine || line.Streaming ? shown : MarkdownView.PlainText(shown));
        if (thoughtBox is not null && thought is not null)
            thoughtBox.PropertyChanged += (_, e) =>
            {
                if (e.Property == Expander.IsExpandedProperty && thoughtBox.IsExpanded) thought.Text = line.Thought;
            };
        if (i == _vm.Lines.Count - 1 && line.Streaming)
        {
            (_last, _lastThought, _lastThoughtBox) = (plain, thought, thoughtBox);
            _lastMuted = line.Text.Length == 0;
        }
        return box;
    }

    private static string N(int i) => "#" + (i / 2 + 1).ToString(CultureInfo.InvariantCulture);

    private void Copy(string code) => Run(async () =>
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(code);
        Say("chat.home.code.copied");
    });

    /// <summary>agy S6.43 #9: work started from a click; anything going wrong is said, never left unseen.</summary>
    private void Run(Func<Task> work) => _ = RunNow(work);

    private async Task RunNow(Func<Task> work)
    {
        try { await work(); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Say("chat.home.error");
            System.Diagnostics.Debug.WriteLine(e);
        }
    }

    private async Task SavedOrSay()
    {
        ShowCounts();
        if (!await _vm.SavePrefs()) Say("settings.chat.savefailed");
    }

    private async Task SaveCode(string lang, string code)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage) return;
        string ext = Ext(lang);
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = "code" + ext, DefaultExtension = ext.TrimStart('.'), ShowOverwritePrompt = true });
        if (file?.TryGetLocalPath() is not { } path) return;
        // agy S6.43 #9: written whole (a new temporary file next to it, on the disk, then moved); the person chose to replace it
        bool ok = await Task.Run(() =>
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var target = new FileInfo(path);
                if (target.Exists && (target.LinkTarget is not null || (target.Attributes & FileAttributes.ReparsePoint) != 0)) return false;
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(new System.Text.UTF8Encoding(false).GetBytes(code));
                    file.Flush(flushToDisk: true);
                }
                File.Move(temp, path, overwrite: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
            finally
            {
                try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        });
        if (ok) Say("chat.home.code.saved", System.IO.Path.GetFileName(path)); else Say("chat.home.code.savefailed");
    }

    /// <summary>A code block's language as a file's extension (.txt when not known).</summary>
    internal static string Ext(string lang) => lang.Trim().ToLowerInvariant() switch
    {
        "python" or "py" => ".py", "csharp" or "cs" or "c#" => ".cs", "javascript" or "js" => ".js", "typescript" or "ts" => ".ts", "json" => ".json",
        "html" => ".html", "css" => ".css", "xml" => ".xml", "yaml" or "yml" => ".yaml", "sql" => ".sql", "bash" or "sh" or "shell" => ".sh",
        "powershell" or "ps1" => ".ps1", "bat" or "cmd" or "batch" => ".bat", "c" => ".c", "cpp" or "c++" => ".cpp", "java" => ".java", "markdown" or "md" => ".md",
        "latex" or "tex" => ".tex", "csv" => ".csv", "r" => ".r", "matlab" or "m" => ".m", "go" => ".go", "rust" or "rs" => ".rs",
        _ => ".txt",
    };
}
