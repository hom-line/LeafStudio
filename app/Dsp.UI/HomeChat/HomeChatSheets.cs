using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.44 (spec 3, V4-V7 A): V10's menus and windows, drawn over the home page (in the page itself, not new windows): the
/// model menu and 模型管理 with 授權路徑, 系統與硬體詳細規格, 系統設定 (four tabs), presets, the template library, 技能, the context
/// ring's 用量, the conversation's ⋯, Leaf Studio's pill, 說明, and the note for what a later segment does.</summary>
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public const string Overlay = "HomeChatOverlay", Dim = "HomeChatDim", SheetClose = "HomeChatSheetClose", Later = "HomeChatLater", LaterOk = "HomeChatLaterOk",
            CtxPop = "HomeChatCtxPop", CtxCompact = "HomeChatCtxCompact", ModelMenu = "HomeChatModelMenu", ModelSearch = "HomeChatModelSearch",
            ModelRescan = "HomeChatModelRescan", ModelsSheet = "HomeChatModelsSheet", ModelsSearch = "HomeChatModelsSearch",
            AddModelFolder = "HomeChatAddModelFolder", AddModelFile = "HomeChatAddModelFile", AuthSheet = "HomeChatAuthSheet", AuthOwner = "HomeChatAuthOwner",
            AuthOk = "HomeChatAuthOk", HwSheet = "HomeChatHwSheet", HwAllow = "HomeChatHwAllow", HwDeny = "HomeChatHwDeny", HwRefresh = "HomeChatHwRefresh",
            HwRelease = "HomeChatHwRelease", HwAdjust = "HomeChatHwAdjust", HwBody = "HomeChatHwBody", HwGpuPick = "HomeChatHwGpuPick",
            SettingsSheet = "HomeChatSettingsSheet", SettingsSave = "HomeChatSettingsSave", SetHistory = "HomeChatSetHistory", SetAutoCompact = "HomeChatSetAutoCompact", SetGhost = "HomeChatSetGhost", SetSystem = "HomeChatSetSystem",
            SetGpu = "HomeChatSetGpu", SetMaxTokens = "HomeChatSetMaxTokens", SetTemp = "HomeChatSetTemp", SetTempPreset = "HomeChatSetTempPreset",
            SetRepeat = "HomeChatSetRepeat", SetOpenStudio = "HomeChatSetOpenStudio", SetHwConsent = "HomeChatSetHwConsent",
            PresetSheet = "HomeChatPresetSheet", PresetName = "HomeChatPresetName", PresetTag = "HomeChatPresetTag", PresetThink = "HomeChatPresetThink",
            PresetTemp = "HomeChatPresetTemp", PresetPrompt = "HomeChatPresetPrompt", PresetNew = "HomeChatPresetNew", PresetSave = "HomeChatPresetSave",
            PresetDelete = "HomeChatPresetDelete",
            TemplateSheet = "HomeChatTemplateSheet", TplSearch = "HomeChatTplSearch", TplCommand = "HomeChatTplCommand", TplName = "HomeChatTplName",
            TplText = "HomeChatTplText", TplVars = "HomeChatTplVars", TplNew = "HomeChatTplNew", TplSave = "HomeChatTplSave", TplDelete = "HomeChatTplDelete",
            SkillsSheet = "HomeChatSkillsSheet", SkillName = "HomeChatSkillName", SkillDesc = "HomeChatSkillDesc", SkillPrompt = "HomeChatSkillPrompt",
            SkillAdd = "HomeChatSkillAdd", SkillImport = "HomeChatSkillImport",
            ConvMenu = "HomeChatConvMenu", MenuPin = "HomeChatMenuPin", MenuMove = "HomeChatMenuMove", MenuRename = "HomeChatMenuRename",
            MenuExport = "HomeChatMenuExport", MenuDelete = "HomeChatMenuDelete", StudioSheet = "HomeChatStudioSheet", HelpSheet = "HomeChatHelpSheet",
            MoreMenu = "HomeChatMoreMenu";
        public static string ModelItem(int i) => "HomeChatModelItem" + N(i);
        public static string ModelUse(int i) => "HomeChatModelUse" + N(i);
        public static string ModelFilter(string f) => "HomeChatModelFilter_" + f;
        public static string FolderRemove(int i) => "HomeChatModelFolderRemove" + N(i);
        public static string HwField(string f) => "HomeChatHwField_" + f;
        public static string SettingsTab(string t) => "HomeChatSetTab_" + t;
        public static string SetTheme(string t) => "HomeChatSetTheme_" + t;
        public static string SetContext(int n) => "HomeChatSetContext_" + N(n);
        public static string SetThreads(int n) => "HomeChatSetThreads_" + N(n);
        public static string SetQuick(int i) => "HomeChatSetQuick" + N(i);
        public static string SetHw(string f) => "HomeChatSetHw_" + f;
        public static string PresetRow(int i) => "HomeChatPresetRow" + N(i);
        public static string TplRow(int i) => "HomeChatTplRow" + N(i);
        public static string TplUse(int i) => "HomeChatTplUse" + N(i);
        public static string TplCat(string c) => "HomeChatTplCat_" + c;
        public static string SkillOn(int i) => "HomeChatSkillOn" + N(i);
        public static string SkillDelete(int i) => "HomeChatSkillDelete" + N(i);
        public static string MoreItem(int i) => "HomeChatMoreItem" + N(i);
    }

    private readonly Panel _overlay = new() { Name = Names.Overlay, IsVisible = false };
    /// <summary>agy S6.44 #6: counts what was opened over the page; work that finishes later opens nothing if another came since.</summary>
    private int _overlayTurn;
    private Border? _windowPanel, _menuPanel;

    internal bool OverlayOpen => _overlay.IsVisible;

    internal void CloseOverlay()
    {
        _overlayTurn++;
        _overlay.Children.Clear();
        _overlay.IsVisible = false;
        (_windowPanel, _menuPanel) = (null, null);
    }

    /// <summary>A turn for work that opens something when it finishes (see <see cref="Still"/>).</summary>
    private int Turn() => ++_overlayTurn;

    private bool Still(int turn) => turn == _overlayTurn && VisualRoot is not null;

    /// <summary>S6.77 (Q2 A #3, T531): saved; true when the window or menu it was asked from is still the one shown (one opened meanwhile is
    /// not covered by the old one again).</summary>
    private async Task<bool> SavedStill()
    {
        int turn = _overlayTurn;
        await SavedOrSay();
        return Still(turn);
    }

    /// <summary>agy S6.44 #6: a window keeps inside the page when it changes size; a menu closes.</summary>
    private void FitOverlay()
    {
        if (_menuPanel is not null) { CloseOverlay(); return; }
        if (_windowPanel is { } w && w.Tag is double width)
        {
            w.Width = Math.Min(width, Math.Max(300, Bounds.Width - 40));
            w.MaxHeight = Math.Max(240, Bounds.Height - 60);
        }
    }

    /// <summary>A dimmed page with a window in the middle: a title, ✕, the body and, under it, the actions.</summary>
    private void Window(string name, string title, Control body, double width = 640, Control? actions = null)
    {
        // S6.66 (Codex #2): the microphone is never open under a window that hides 正在聽
        _vm.StopTalk();
        _overlayTurn++;
        _overlay.Children.Clear();
        _menuPanel = null;
        var dim = new Border { Name = Names.Dim };
        dim[!Border.BackgroundProperty] = ChatLook.Res("Dim");
        dim.PointerPressed += (_, _) => CloseOverlay();
        var close = ChatLook.Button(Names.SheetClose, _t("chat.v10.close"), ChatIcons.Of("x", 16), "icon", CloseOverlay);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(22, 16, 14, 10) };
        head.Children.Add(ChatLook.Text(title, LeafMetrics.Title + 2, "Text", FontWeight.Bold));
        Grid.SetColumn(close, 1);
        head.Children.Add(close);
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        var scroll = new ScrollViewer { Content = body, Padding = new Thickness(22, 4, 22, 12) };
        Grid.SetRow(scroll, 1);
        grid.Children.AddRange([head, scroll]);
        if (actions is not null)
        {
            actions.Margin = new Thickness(22, 4, 22, 16);
            Grid.SetRow(actions, 2);
            grid.Children.Add(actions);
        }
        var panel = ChatLook.Panel(grid, 22, "Raised", soft: true);
        panel.Name = name;
        panel.Tag = width;
        _windowPanel = panel;
        panel.HorizontalAlignment = HorizontalAlignment.Center;
        panel.VerticalAlignment = VerticalAlignment.Center;
        FitOverlay();
        _overlay.Children.AddRange([dim, panel]);
        _overlay.IsVisible = true;
    }

    /// <summary>A small menu next to <paramref name="anchor"/> (above it when it is in the lower half of the page).</summary>
    private void Menu(Control anchor, string name, Control body, double width = 320)
    {
        _overlayTurn++;
        _overlay.Children.Clear();
        _windowPanel = null;
        var dim = new Border { Name = Names.Dim, Background = Brushes.Transparent };
        dim.PointerPressed += (_, _) => CloseOverlay();
        // agy S6.44 #6: inside the page: no wider than it, no taller than the room above or below the button, and it scrolls
        var panel = ChatLook.Panel(new ScrollViewer { Content = body }, 16, "Raised", soft: true);
        panel.Name = name;
        panel.Padding = new Thickness(10);
        width = Math.Min(width, Math.Max(160, Bounds.Width - 16));
        panel.Width = width;
        var at = anchor.TranslatePoint(new Point(0, 0), this) ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        double x = Math.Clamp(at.X + anchor.Bounds.Width - width, 8, Math.Max(8, Bounds.Width - width - 8));
        double y = Math.Clamp(at.Y, 0, Bounds.Height);
        double roomAbove = y - 14, roomBelow = Bounds.Height - y - anchor.Bounds.Height - 14;
        bool above = roomAbove > roomBelow;
        panel.MaxHeight = Math.Max(120, above ? roomAbove : roomBelow);
        panel.HorizontalAlignment = HorizontalAlignment.Left;
        panel.VerticalAlignment = above ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        panel.Margin = above ? new Thickness(x, 0, 0, Math.Max(8, Bounds.Height - y + 6)) : new Thickness(x, Math.Max(8, y + anchor.Bounds.Height + 6), 0, 0);
        _menuPanel = panel;
        _overlay.Children.AddRange([dim, panel]);
        _overlay.IsVisible = true;
    }

    private static StackPanel Stack(double spacing = 10, params Control[] children)
    {
        var s = new StackPanel { Spacing = spacing };
        s.Children.AddRange(children);
        return s;
    }

    private static StackPanel Row(params Control[] children)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        s.Children.AddRange(children);
        return s;
    }

    private static TextBox Box(string name, string tip, string text = "", bool multi = false, int max = 200)
    {
        var b = new TextBox { Name = name, Text = text, AcceptsReturn = multi, TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap, MaxLength = max, MinHeight = multi ? 90 : 0, MaxHeight = multi ? 220 : double.PositiveInfinity, CornerRadius = new CornerRadius(12) };
        AutomationProperties.SetName(b, tip);
        return b;
    }

    private static Control Field(string label, Control control) => Stack(4, ChatLook.Text(label, LeafMetrics.Small + 1, "Text", FontWeight.SemiBold), control);

    private Button Primary(string name, string key, Action act) =>
        ChatLook.Button(name, _t(key), ChatLook.Text(_t(key), LeafMetrics.Body, "OnAccent", FontWeight.SemiBold), "primary", act);

    private Button Plain(string name, string key, Action act) =>
        ChatLook.Button(name, _t(key), ChatLook.Text(_t(key), LeafMetrics.Small + 1), "chip", act);

    // ---------------------------------------------------------------- what a later segment does (V7 A)

    /// <summary>Says which segment makes <paramref name="feature"/> work (a segment name, or a text key for "later").</summary>
    internal void Later(string feature, string segment)
    {
        string when = segment.StartsWith("chat.", StringComparison.Ordinal) ? _t(segment) : segment;
        var text = ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.v10.later"), _t(feature), when), LeafMetrics.Body, "Text", wrap: true);
        Window(Names.Later, _t(feature), text, 440, Primary(Names.LaterOk, "chat.v10.ok", CloseOverlay));
    }

    // ---------------------------------------------------------------- the context ring (V10's ctxPopover)

    internal void ShowContext()
    {
        int total = _vm.Prefs.Context, used = _vm.ContextUsed;
        string K(int n) => (n / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + "K";
        var bar = new ProgressBar { Minimum = 0, Maximum = total, Value = Math.Min(used, total), Height = 6, CornerRadius = new CornerRadius(3) };
        bar[!ProgressBar.ForegroundProperty] = ChatLook.Res("Accent");
        Grid Pair(string a, string b)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            g.Children.Add(ChatLook.Text(a, LeafMetrics.Small, "Muted"));
            var v = ChatLook.Text(b, LeafMetrics.Small, "Text", FontWeight.SemiBold);
            Grid.SetColumn(v, 1);
            g.Children.Add(v);
            return g;
        }
        var u = _vm.Usage;
        double pct = 100.0 * used / Math.Max(1, total);
        var body = Stack(8,
            Pair(_t("chat.v10.ctx.title"), K(used) + " / " + K(total)), bar,
            Pair(pct.ToString("0", CultureInfo.InvariantCulture) + "% " + _t("chat.v10.ctx.used"), K(Math.Max(0, total - used)) + " " + _t("chat.v10.ctx.left")),
            ChatLook.Text(_t("chat.v10.ctx.this"), LeafMetrics.Small, "Muted", FontWeight.SemiBold),
            Pair(_t("chat.v10.ctx.prompt"), (u?.Prompt ?? 0).ToString(CultureInfo.InvariantCulture) + " tok"),
            Pair(_t("chat.v10.ctx.generated"), (u?.Generated ?? 0).ToString(CultureInfo.InvariantCulture) + " tok"),
            Pair(_t("chat.v10.ctx.speed"), u is { Speed: > 0 } s ? s.Speed.ToString("0.0", CultureInfo.InvariantCulture) + " tok/s" : "-"),
            ChatLook.Button(Names.CtxCompact, _t("chat.v10.ctx.compact"), ChatLook.Text(_t("chat.v10.ctx.compact"), LeafMetrics.Small), "chip", () => { CloseOverlay(); ShowCompact(); }));
        Menu(Named(Names.Ctx) ?? this, Names.CtxPop, body, 290);
    }

    private Control? Named(string name) => this.GetLogicalDescendants().OfType<Control>().FirstOrDefault(c => c.Name == name);

    // ---------------------------------------------------------------- models (V4 A)

    private async Task ShowModelMenu()
    {
        int turn = Turn();
        var (models, _) = await _vm.Models();
        if (!Still(turn)) return;
        var list = new StackPanel { Spacing = 4 };
        var search = Box(Names.ModelSearch, _t("chat.v10.model.search"));
        search.PlaceholderText = string.Format(CultureInfo.CurrentCulture, _t("chat.v10.model.searchn"), models.Count);
        void Fill()
        {
            list.Children.Clear();
            string q = (search.Text ?? "").Trim();
            int i = 0;
            foreach (var m in models.Where(m => q.Length == 0 || m.Name.Contains(q, StringComparison.OrdinalIgnoreCase)))
            {
                // codex677 #14: closed only when the same sheet is still shown after the save
                var row = ModelRow(m, i++, () => Run(async () => { int turn = _overlayTurn; await Use(m); if (Still(turn)) CloseOverlay(); }));
                list.Children.Add(row);
            }
        }
        search.TextChanged += (_, _) => Fill();
        Fill();
        // S6.48 (N6 A): the cloud models after the local ones
        var clouds = new StackPanel { Spacing = 4 };
        CloudRows(clouds);
        if (clouds.Children.Count > 0) list.Children.Add(clouds);
        search.TextChanged += (_, _) => { if (clouds.Children.Count > 0 && !list.Children.Contains(clouds)) list.Children.Add(clouds); };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.v10.model.available"), models.Count), LeafMetrics.Small + 1, "Muted", FontWeight.SemiBold));
        var rescan = Plain(Names.ModelRescan, "chat.v10.model.rescan", () => Run(ShowModelMenu));
        Grid.SetColumn(rescan, 1);
        head.Children.Add(rescan);
        Menu(Named(Names.ModelPill) ?? this, Names.ModelMenu, Stack(8, head, search, new ScrollViewer { Content = list, MaxHeight = 380 }), 420);
    }

    /// <summary>One model: name, estimated memory, where it is; the one in use is marked.</summary>
    private Button ModelRow(ChatModelEntry m, int i, Action use)
    {
        bool current = m.Id == _vm.Prefs.Model;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
        var dot = ChatLook.Dot(m.Ready ? "Accent" : "Amber");
        string where = m.Registered ? _t("chat.v10.model.registered") : _t("chat.v10.model.added");
        var words = Stack(2, ChatLook.Text(m.Name, LeafMetrics.Body, "Text", FontWeight.SemiBold),
            ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.v10.model.line"), m.EstimateGb.ToString("0.0", CultureInfo.InvariantCulture),
                m.Ready ? _t("chat.v10.model.ready") : _t("chat.v10.model.missing"), m.Path), LeafMetrics.Small, "Muted"));
        var tag = ChatLook.Tag(current ? _t("chat.v10.model.inuse") : where, current ? "AccentSoft" : "Hover", current ? "AccentText" : "Muted");
        Grid.SetColumn(words, 1);
        Grid.SetColumn(tag, 2);
        grid.Children.AddRange([dot, words, tag]);
        var b = ChatLook.Button(Names.ModelItem(i), m.Name, grid, "row", use);
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.IsEnabled = m.Ready;
        if (current) b[!Button.BackgroundProperty] = ChatLook.Res("Hover");
        return b;
    }

    private async Task Use(ChatModelEntry m)
    {
        if (!await _vm.UseModel(m)) Say("settings.chat.savefailed");
        else SayUsed(m.Registered ? m.Id : "", m.Name);
        ShowCounts();
    }

    internal void ShowModels(string filter = "all") => Run(() => ShowModelsNow(filter));

    private async Task ShowModelsNow(string filter)
    {
        int turn = Turn();
        var (models, bad) = await _vm.Models();
        // S6.78 (P3 A): a model shown as a card above (Leaf Studio's official list) is not listed again
        var cards = (await _vm.Official()).Select(o => o.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!Still(turn)) return;
        _modelCount = models.Count(m => m.Ready);
        ShowCounts();
        var list = new StackPanel { Spacing = 4 };
        var search = Box(Names.ModelsSearch, _t("chat.v10.model.search"));
        search.PlaceholderText = _t("chat.v10.model.search");
        var summary = ChatLook.Text("", LeafMetrics.Small, "Muted");
        void Fill()
        {
            list.Children.Clear();
            string q = (search.Text ?? "").Trim();
            // S6.78 (P3 A): the models not already a card above (the ones built in and the ones you added)
            var listed = models.Where(m => !cards.Contains(m.Path)).ToList();
            var shown = listed.Where(m => q.Length == 0 || m.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            summary.Text = listed.Count > 0 ? string.Format(CultureInfo.CurrentCulture, _t("chat.v10.models.addedn"), shown.Count) : _t("chat.v10.models.noadded");
            for (int i = 0; i < shown.Count; i++)
            {
                var m = shown[i];
                var row = ModelRow(m, i, () => Run(async () => { int turn = _overlayTurn; await Use(m); if (Still(turn)) await ShowModelsNow(filter); }));
                row.Name = Names.ModelUse(i);
                list.Children.Add(row);
            }
        }
        search.TextChanged += (_, _) => Fill();
        Fill();
        // S6.65: after a download of Leaf's own models
        _modelsAgain = async () =>
        {
            var (now, _) = await _vm.Models();
            models = now;
            if (ModelsOpen) Fill();
        };
        var folders = new StackPanel { Spacing = 4 };
        for (int i = 0; i < _vm.Prefs.ModelFolders.Count + _vm.Prefs.ModelFiles.Count; i++)
        {
            bool isFolder = i < _vm.Prefs.ModelFolders.Count;
            string path = isFolder ? _vm.Prefs.ModelFolders[i] : _vm.Prefs.ModelFiles[i - _vm.Prefs.ModelFolders.Count];
            var remove = ChatLook.Button(Names.FolderRemove(i), _t("chat.v10.models.remove") + " " + path, ChatIcons.Of("x", 13, "Muted"), "icon", () => Run(async () =>
            {
                (isFolder ? _vm.Prefs.ModelFolders : _vm.Prefs.ModelFiles).Remove(path);
                // the model in use goes back to the registered one when it was in what is no longer read
                if (!_vm.Prefs.Added(_vm.Prefs.Model) && !ChatRuntimePins.Registered.Any(p => p.ModelFile == _vm.Prefs.Model)) _vm.Prefs.Model = ChatRuntimePins.Default.ModelFile;
                if (await SavedStill()) await ShowModelsNow(filter);
            }));
            (remove.Width, remove.Height) = (26, 26);
            folders.Children.Add(Row(ChatIcons.Of(isFolder ? "folder" : "file", 14, "Muted"), ChatLook.Text(path, LeafMetrics.Small, "Text"), remove));
        }
        var unrecognised = Stack(4, [.. bad.Select(p => (Control)ChatLook.Text("⚠ " + p, LeafMetrics.Small, "Muted"))]);
        var addedTitle = ChatLook.Text(_t("chat.v10.models.onpc"), LeafMetrics.Small + 1, "Text", FontWeight.SemiBold);
        var body = Stack(12, OfficialSection(), ChatLook.Rule(),
            addedTitle, search, summary, list,
            ChatLook.Text(_t("chat.v10.models.places"), LeafMetrics.Small + 1, "Text", FontWeight.SemiBold), folders,
            ChatLook.Text(_t("chat.v10.models.note"), LeafMetrics.Small, "Muted", wrap: true));
        if (bad.Count > 0) body.Children.AddRange([ChatLook.Text(_t("chat.v10.models.unrecognised"), LeafMetrics.Small + 1, "Text", FontWeight.SemiBold), unrecognised]);
        var actions = Row(Plain(Names.ModelRescan, "chat.v10.model.rescan", () => Run(() => ShowModelsNow(filter))),
            Plain(Names.AddModelFolder, "chat.v10.models.addfolder", () => Run(() => PickModel(true))),
            Plain(Names.AddModelFile, "chat.v10.models.addfile", () => Run(() => PickModel(false))),
            Plain(Names.HfOpen, "chat.hf.open", ShowHf));
        Window(Names.ModelsSheet, _t("chat.v10.models.title"), body, 760, actions);
    }

    private async Task PickModel(bool folder)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        string? path;
        if (folder)
        {
            var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = _t("chat.v10.models.addfolder") });
            path = picked.FirstOrDefault()?.TryGetLocalPath();
        }
        else
        {
            var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = _t("chat.v10.models.addfile"), FileTypeFilter = [new FilePickerFileType("GGUF") { Patterns = ["*.gguf"] }],
            });
            path = picked.FirstOrDefault()?.TryGetLocalPath();
        }
        if (path is not null) await Authorise(path, folder);
    }

    /// <summary>V10's 授權路徑: what will be read, the models found, and "this is my own" before it is added.</summary>
    internal async Task Authorise(string path, bool folder)
    {
        path = path.TrimEnd('\\', '/');
        if (!ChatPrefs.LocalPath(path) || !ChatModels.LocalDrive(path) || (!folder && !path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))) { Say("chat.v10.models.badpath"); return; }
        int turn = Turn();
        var probe = new ChatPrefs();
        (folder ? probe.ModelFolders : probe.ModelFiles).Add(path);
        string models = _vm.ModelsFolder;
        var (found, bad) = await Task.Run(() => ChatModels.Scan(models, probe));
        if (!Still(turn)) return;
        var added = found.Where(m => !m.Registered).ToList();
        var owner = new CheckBox { Name = Names.AuthOwner, Content = ChatLook.Text(_t("chat.v10.auth.owner"), LeafMetrics.Small + 1, "Text", wrap: true) };
        AutomationProperties.SetName(owner, _t("chat.v10.auth.owner"));
        var ok = Primary(Names.AuthOk, "chat.v10.auth.ok", () => Run(async () =>
        {
            var list = folder ? _vm.Prefs.ModelFolders : _vm.Prefs.ModelFiles;
            if (list.Count >= ChatPrefs.MaxAdded) { Say("chat.v10.models.full"); return; }
            if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
            if (await SavedStill()) await ShowModelsNow("added");
        }));
        ok.IsEnabled = false;
        owner.IsCheckedChanged += (_, _) => ok.IsEnabled = owner.IsChecked == true && added.Count > 0;
        var body = Stack(10,
            Field(_t(folder ? "chat.v10.auth.folder" : "chat.v10.auth.file"), ChatLook.Text(path, LeafMetrics.Small + 1, "Text", wrap: true)),
            ChatLook.Text(_t("chat.v10.auth.mode"), LeafMetrics.Small, "Muted", wrap: true),
            ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.v10.auth.found"), added.Count, bad.Count), LeafMetrics.Small + 1, "Text", FontWeight.SemiBold),
            Stack(2, [.. added.Take(20).Select(m => (Control)ChatLook.Text("· " + m.Name + "  ~" + m.EstimateGb.ToString("0.0", CultureInfo.InvariantCulture) + "G", LeafMetrics.Small, "Muted"))]),
            owner);
        Window(Names.AuthSheet, _t("chat.v10.auth.title"), body, 560, Row(ok, Plain("", "chat.home.cancel", CloseOverlay)));
    }

    // ---------------------------------------------------------------- hardware (V5 A)

    internal void ShowHardware() => Run(ShowHardwareNow);

    private async Task ShowHardwareNow()
    {
        var prefs = _vm.Prefs;
        if (prefs.HardwareConsent != true)
        {
            var text = ChatLook.Text(_t("chat.v10.hw.consent"), LeafMetrics.Body, "Text", wrap: true);
            var allow = Primary(Names.HwAllow, "chat.v10.hw.allow", () => Run(async () =>
            {
                prefs.HardwareConsent = true;
                if (await SavedStill()) await ShowHardwareNow();
            }));
            var deny = Plain(Names.HwDeny, "chat.v10.hw.deny", () => Run(async () =>
            {
                prefs.HardwareConsent = false;
                _hw = null;
                if (await SavedStill()) CloseOverlay();
            }));
            Window(Names.HwSheet, _t("chat.v10.hw.title"), text, 520, Row(allow, deny));
            return;
        }
        var read = _vm.Machine;
        int turn = Turn();
        _hw = (await Task.Run(read)).Choose(prefs.GpuChoice);          // V1.0.0: the card chosen, or the one with the most memory
        ShowCounts();
        if (!Still(turn)) return;
        var hw = _hw;
        var rows = new StackPanel { Name = Names.HwBody, Spacing = 0 };
        void Line(string key, string value)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("200,*"), Margin = new Thickness(0, 9) };
            g.Children.Add(ChatLook.Text(_t(key), LeafMetrics.Body, "Muted", FontWeight.SemiBold));
            var v = ChatLook.Text(value.Length > 0 ? value : _t("chat.v10.hw.unknown"), LeafMetrics.Body, "Text", wrap: true);
            Grid.SetColumn(v, 1);
            g.Children.Add(v);
            rows.Children.Add(g);
            rows.Children.Add(ChatLook.Rule());
        }
        string G(double gb) => gb.ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        if (prefs.HardwareShown.Contains("os")) Line("chat.v10.hw.os", hw.Os);
        if (prefs.HardwareShown.Contains("cpu")) Line("chat.v10.hw.cpu", hw.Cpu + (hw.Cores > 0 ? string.Format(CultureInfo.CurrentCulture, _t("chat.v10.hw.cores"), hw.Cores) : ""));
        if (prefs.HardwareShown.Contains("ram")) Line("chat.v10.hw.ram", hw.RamGb > 0 ? string.Format(CultureInfo.CurrentCulture, _t("chat.v10.hw.ramline"), G(hw.RamFreeGb), G(hw.RamGb)) : "");
        if (prefs.HardwareShown.Contains("gpu")) Line("chat.v10.hw.gpu", hw.Gpu + (hw.VramGb > 0 ? " · " + G(hw.VramGb) : ""));
        // V1.0.0 (the user 2026-12-28): more than one card: the person picks the one shown; 自動 = the one with the most memory
        if (prefs.HardwareShown.Contains("gpu") && hw.Adapters.Count > 1)
        {
            var pick = new ComboBox { Name = Names.HwGpuPick, MinWidth = 320, Margin = new Thickness(200, 0, 0, 9) };
            AutomationProperties.SetName(pick, _t("chat.v10.hw.gpu.pick"));
            pick.Items.Add(new ComboBoxItem { Content = _t("chat.v10.hw.gpu.auto"), Tag = "" });
            foreach (var (name, gb) in hw.Adapters)
                pick.Items.Add(new ComboBoxItem { Content = name + (gb > 0 ? " · " + G(gb) : ""), Tag = name });
            pick.SelectedItem = pick.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag! == prefs.GpuChoice) ?? pick.Items[0];
            pick.SelectionChanged += (_, _) => Run(async () =>
            {
                if (pick.SelectedItem is not ComboBoxItem { Tag: string chosen } || chosen == prefs.GpuChoice) return;
                prefs.GpuChoice = chosen;
                await SavedOrSay();
                await ShowHardwareNow();
            });
            rows.Children.Add(pick);
        }
        if (prefs.HardwareShown.Contains("disk"))
            Line("chat.v10.hw.disk", string.Join("\n", hw.Disks.Select(d => string.Format(CultureInfo.CurrentCulture, _t("chat.v10.hw.diskline"), d.Name, G(d.FreeGb), G(d.SizeGb)))));
        var adjust = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, IsVisible = false };
        foreach (string f in ChatPrefs.HardwareFields)
        {
            var c = new CheckBox { Name = Names.HwField(f), IsChecked = prefs.HardwareShown.Contains(f), Content = _t("chat.v10.hw.field." + f) };
            AutomationProperties.SetName(c, _t("chat.v10.hw.field." + f));
            c.IsCheckedChanged += (_, _) => Run(async () =>
            {
                if (c.IsChecked == true) prefs.HardwareShown.Add(f); else prefs.HardwareShown.Remove(f);
                await SavedOrSay();
            });
            adjust.Children.Add(c);
        }
        var actions = Row(
            Plain(Names.HwRefresh, "chat.v10.hw.refresh", () => Run(ShowHardwareNow)),
            Plain(Names.HwRelease, "chat.v10.hw.release", () => Say(_vm.Release() ? "chat.v10.hw.released" : "chat.v10.hw.busy")),
            Plain(Names.HwAdjust, "chat.v10.hw.adjust", () => adjust.IsVisible = !adjust.IsVisible));
        Window(Names.HwSheet, _t("chat.v10.hw.title"), Stack(10, adjust, rows, ChatLook.Text(_t("chat.v10.hw.note"), LeafMetrics.Small, "Muted", wrap: true)), 760, actions);
    }

    // ---------------------------------------------------------------- 系統設定 (V6 A)

    /// <summary>agy S6.44 #12: what the four tabs change, kept while going from tab to tab; 儲存設定 puts it all in the settings.</summary>
    private ChatPrefs? _draft;

    internal void ShowSettings(string tab = "general") => ShowSettings(tab, false);

    private void ShowSettings(string tab, bool keep)
    {
        if (!keep || _draft is null) _draft = ChatPrefs.Parse(_vm.Prefs.ToJson());
        var p = _draft;
        var tabs = new StackPanel { Spacing = 4, Width = 170 };
        var page = new StackPanel { Spacing = 14 };
        Action save = () => { };
        foreach (string t in new[] { "general", "hardware", "language", "sampling" })
        {
            var b = Plain(Names.SettingsTab(t), "chat.v10.set.tab." + t, () => { save(); ShowSettings(t, true); });
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Padding = new Thickness(14, 9);
            if (t == tab) b[!Button.BackgroundProperty] = ChatLook.Res("Hover");
            tabs.Children.Add(b);
        }
        RadioButton Radio(string name, string group, string label, bool on)
        {
            var r = new RadioButton { Name = name, GroupName = group, Content = label, IsChecked = on, Margin = new Thickness(0, 0, 14, 0) };
            AutomationProperties.SetName(r, label);
            return r;
        }
        Control Later2(string key, string segment) =>
            Field(_t(key), ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.v10.set.later"), segment), LeafMetrics.Small, "Muted", wrap: true));
        switch (tab)
        {
            case "general":
            {
                string theme = _host.Theme();
                var themes = new WrapPanel { Orientation = Orientation.Horizontal };
                foreach (string t in new[] { "system", "light", "dark" })
                {
                    var r = Radio(Names.SetTheme(t), "lc-theme", _t("chat.v10.set.theme." + t), theme == t);
                    r.IsCheckedChanged += (_, _) => { if (r.IsChecked == true) _host.SetTheme(t); };
                    themes.Children.Add(r);
                }
                var history = new NumericUpDown { Name = Names.SetHistory, Minimum = 0, Maximum = ChatPrefs.MaxHistoryTurns, Increment = 1, Value = p.HistoryTurns, FormatString = "0", Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
                AutomationProperties.SetName(history, _t("chat.v10.set.history"));
                var system = Box(Names.SetSystem, _t("chat.v10.set.system"), p.SystemMessage, true, ChatPrefs.MaxSystem);
                system.PlaceholderText = _t("chat.v10.set.system.hint");
                // S6.LH2 (C9 A)
                var auto = new CheckBox { Name = Names.SetAutoCompact, IsChecked = p.AutoCompact, Content = ChatLook.Text(_t("chat.context.auto"), LeafMetrics.Small + 1, "Text", wrap: true) };
                // S6.LH3 (D13 A)
                var ghost = new CheckBox { Name = Names.SetGhost, IsChecked = p.Ghost, Content = ChatLook.Text(_t("chat.ghost.on"), LeafMetrics.Small + 1, "Text", wrap: true) };
                page.Children.AddRange([Field(_t("chat.v10.set.theme"), themes), Field(_t("chat.v10.set.history"), history),
                    Field(_t("chat.context.auto.title"), Stack(4, auto, ChatLook.Text(_t("chat.context.auto.about"), LeafMetrics.Small, "Muted", wrap: true))),
                    Field(_t("chat.ghost.title"), Stack(4, ghost, ChatLook.Text(_t("chat.ghost.about"), LeafMetrics.Small, "Muted", wrap: true))),
                    Field(_t("chat.v10.set.system"), system),
                    Later2("chat.v10.set.chunk", "S6.45"), MemoryRowInSettings(), NetworkRow(), CommandsRow(), VoiceRow(), BackupRow()]);          // S6.LH4
                save = () =>
                {
                    p.HistoryTurns = (int)Math.Clamp(history.Value ?? p.HistoryTurns, 0, ChatPrefs.MaxHistoryTurns);
                    p.AutoCompact = auto.IsChecked == true;
                    p.Ghost = ghost.IsChecked == true;
                    string s = system.Text ?? "";
                    p.SystemMessage = s.Length > ChatPrefs.MaxSystem ? s[..ChatPrefs.MaxSystem] : s;
                };
                break;
            }
            case "hardware":
            {
                var gpu = new Slider { Name = Names.SetGpu, Minimum = -1, Maximum = 99, TickFrequency = 1, IsSnapToTickEnabled = true, Value = p.GpuLayers };
                AutomationProperties.SetName(gpu, _t("chat.v10.set.gpu"));
                var gpuLabel = ChatLook.Text("", LeafMetrics.Small + 1, "AccentText", FontWeight.SemiBold);
                void GpuText() => gpuLabel.Text = (int)gpu.Value switch
                {
                    -1 => _t("chat.v10.set.gpu.auto"), 0 => _t("chat.v10.set.gpu.cpu"),
                    var n => string.Format(CultureInfo.CurrentCulture, _t("chat.v10.set.gpu.n"), n),
                };
                gpu.ValueChanged += (_, _) => GpuText();
                GpuText();
                var contexts = new WrapPanel { Orientation = Orientation.Horizontal };
                foreach (int c in ChatPrefs.Contexts) contexts.Children.Add(Radio(Names.SetContext(c), "lc-ctx", c.ToString(CultureInfo.InvariantCulture), p.Context == c));
                var threads = new WrapPanel { Orientation = Orientation.Horizontal };
                foreach (int n in ChatPrefs.ThreadChoices) threads.Children.Add(Radio(Names.SetThreads(n), "lc-threads", n == 0 ? _t("settings.chat.threads.auto") : n.ToString(CultureInfo.InvariantCulture), p.Threads == n));
                var maxTokens = new NumericUpDown { Name = Names.SetMaxTokens, Minimum = 0, Maximum = ChatPrefs.MaxMaxTokens, Increment = 128, Value = p.MaxTokens, FormatString = "0", Width = 180, HorizontalAlignment = HorizontalAlignment.Left };
                AutomationProperties.SetName(maxTokens, _t("chat.v10.set.maxtokens"));
                var consent = new ComboBox { Name = Names.SetHwConsent, Items = { _t("chat.v10.set.hw.full"), _t("chat.v10.set.hw.none") }, SelectedIndex = p.HardwareConsent == true ? 0 : 1, MinWidth = 260 };
                AutomationProperties.SetName(consent, _t("chat.v10.set.hw"));
                var fields = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12 };
                var checks = new Dictionary<string, CheckBox>();
                foreach (string f in ChatPrefs.HardwareFields)
                {
                    var c = new CheckBox { Name = Names.SetHw(f), IsChecked = p.HardwareShown.Contains(f), Content = _t("chat.v10.hw.field." + f) };
                    AutomationProperties.SetName(c, _t("chat.v10.hw.field." + f) + " " + _t("chat.v10.set.hw.show"));
                    checks[f] = c;
                    fields.Children.Add(c);
                }
                page.Children.AddRange([
                    Field(_t("chat.v10.set.gpu"), Stack(4, gpuLabel, gpu, ChatLook.Text(_t("chat.v10.set.gpu.note"), LeafMetrics.Small, "Muted", wrap: true))),
                    Field(_t("chat.v10.set.context"), contexts), Field(_t("settings.chat.threads"), threads),
                    Field(_t("chat.v10.set.maxtokens"), Stack(4, maxTokens, ChatLook.Text(_t("chat.v10.set.maxtokens.note"), LeafMetrics.Small, "Muted", wrap: true))),
                    Field(_t("chat.v10.set.hw"), consent), Field(_t("chat.v10.set.hw.fields"), fields),
                    ChatLook.Text(_t("chat.v10.set.restart"), LeafMetrics.Small, "Muted", wrap: true)]);
                save = () =>
                {
                    p.GpuLayers = Math.Clamp((int)gpu.Value, -1, 99);
                    foreach (int c in ChatPrefs.Contexts) if (contexts.Children.OfType<RadioButton>().First(r => r.Name == Names.SetContext(c)).IsChecked == true) p.Context = c;
                    foreach (int n in ChatPrefs.ThreadChoices) if (threads.Children.OfType<RadioButton>().First(r => r.Name == Names.SetThreads(n)).IsChecked == true) p.Threads = n;
                    p.MaxTokens = (int)Math.Clamp(maxTokens.Value ?? 0, 0, ChatPrefs.MaxMaxTokens);
                    // not asked yet stays not asked unless it is changed here
                    if (consent.SelectedIndex != (p.HardwareConsent == true ? 0 : 1)) p.HardwareConsent = consent.SelectedIndex == 0;
                    foreach (var (f, c) in checks) if (c.IsChecked == true) p.HardwareShown.Add(f); else p.HardwareShown.Remove(f);
                };
                break;
            }
            case "language":
            {
                page.Children.AddRange([
                    Field(_t("chat.v10.set.language"), Stack(8, ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.v10.set.language.now"), _host.Language), LeafMetrics.Body, "Text", wrap: true),
                        Plain(Names.SetOpenStudio, "chat.v10.set.openstudio", () => { CloseOverlay(); _host.OpenSettings(); }))),
                    Later2("chat.v10.set.mask", "S6.45")]);
                break;
            }
            default: // sampling
            {
                var temp = new NumericUpDown { Name = Names.SetTemp, Minimum = 0, Maximum = 2, Increment = 0.05m, Value = (decimal)p.TemperatureNow, FormatString = "0.00", Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
                AutomationProperties.SetName(temp, _t("chat.v10.set.temp"));
                var follow = new CheckBox { Name = Names.SetTempPreset, IsChecked = p.Temperature is null, Content = _t("chat.v10.set.temp.preset") };
                AutomationProperties.SetName(follow, _t("chat.v10.set.temp.preset"));
                temp.IsEnabled = follow.IsChecked != true;
                follow.IsCheckedChanged += (_, _) => temp.IsEnabled = follow.IsChecked != true;
                var quick = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8 };
                var values = new[] { 0.10m, 0.20m, 0.55m };
                for (int i = 0; i < values.Length; i++)
                {
                    decimal v = values[i];
                    quick.Children.Add(Plain(Names.SetQuick(i), "chat.v10.set.quick." + i.ToString(CultureInfo.InvariantCulture), () => { follow.IsChecked = false; temp.Value = v; }));
                }
                var repeat = new NumericUpDown { Name = Names.SetRepeat, Minimum = (decimal)ChatPrefs.MinRepeat, Maximum = (decimal)ChatPrefs.MaxRepeat, Increment = 0.01m, Value = (decimal)p.RepeatPenalty, FormatString = "0.00", Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
                AutomationProperties.SetName(repeat, _t("chat.v10.set.repeat"));
                page.Children.AddRange([Field(_t("chat.v10.set.quick"), quick), Field(_t("chat.v10.set.temp"), Stack(6, follow, temp)),
                    Field(_t("chat.v10.set.repeat"), Stack(4, repeat, ChatLook.Text(_t("chat.v10.set.repeat.note"), LeafMetrics.Small, "Muted", wrap: true))),
                    CloudRow()]);
                save = () =>
                {
                    p.Temperature = follow.IsChecked == true ? null : (double)Math.Clamp(temp.Value ?? 0.6m, 0, 2);
                    p.RepeatPenalty = (double)Math.Clamp(repeat.Value ?? 1m, (decimal)ChatPrefs.MinRepeat, (decimal)ChatPrefs.MaxRepeat);
                };
                break;
            }
        }
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 20 };
        Grid.SetColumn(page, 1);
        body.Children.AddRange([tabs, page]);
        var saveButton = Primary(Names.SettingsSave, "chat.v10.set.save", () => Run(async () =>
        {
            save();
            var to = _vm.Prefs;
            (to.HistoryTurns, to.SystemMessage, to.GpuLayers, to.Context, to.Threads, to.MaxTokens, to.HardwareConsent, to.Temperature, to.RepeatPenalty) =
                (p.HistoryTurns, p.SystemMessage, p.GpuLayers, p.Context, p.Threads, p.MaxTokens, p.HardwareConsent, p.Temperature, p.RepeatPenalty);
            to.AutoCompact = p.AutoCompact;     // S6.LH2
            to.Ghost = p.Ghost;                 // S6.LH3
            to.HardwareShown.Clear();
            to.HardwareShown.UnionWith(p.HardwareShown);
            if (to.HardwareConsent != true) _hw = null;
            bool still = await SavedStill();
            Say("chat.v10.set.saved");
            if (still) ShowPrefs();
            await ReadMachine();
        }));
        saveButton.HorizontalAlignment = HorizontalAlignment.Right;
        Window(Names.SettingsSheet, _t("chat.v10.set.title"), body, 860, saveButton);
    }

    // ---------------------------------------------------------------- presets (V10's presetModal)

    internal void ShowPresets(int at = -1)
    {
        var p = _vm.Prefs;
        var presets = p.Presets;
        if (at < 0) at = Math.Max(0, presets.ToList().FindIndex(x => x.Id == p.CurrentPreset.Id));
        var editing = at < presets.Count ? presets[at] : null;
        var list = new StackPanel { Spacing = 4, Width = 250 };
        for (int i = 0; i < presets.Count; i++)
        {
            var x = presets[i];
            int index = i;
            var words = Stack(2, Row(ChatLook.Text(x.ShownName(_t), LeafMetrics.Body, "Text", FontWeight.SemiBold), x.Tag.Length > 0 ? ChatLook.Tag(x.ShownTag(_t)) : new Panel()),
                ChatLook.Text(ThinkText(x.Thinking) + " · T=" + x.Temperature.ToString("0.0#", CultureInfo.InvariantCulture), LeafMetrics.Small, "Muted"));
            var b = ChatLook.Button(Names.PresetRow(i), _t("chat.v10.preset.title") + "：" + x.ShownName(_t), words, "row", () => ShowPresets(index));
            if (i == at) b[!Button.BackgroundProperty] = ChatLook.Res("AccentSoft");
            list.Children.Add(b);
        }
        // S6.59 (agy659 #2): a built-in one in the screen's language (it is always saved as a new copy); a person's own as it is
        var name = Box(Names.PresetName, _t("chat.v10.preset.name"), editing?.ShownName(_t) ?? "", max: 40);
        var tag = Box(Names.PresetTag, _t("chat.v10.preset.tag"), editing?.ShownTag(_t) ?? "", max: 12);
        var think = new ComboBox { Name = Names.PresetThink, MinWidth = 160 };
        foreach (var level in Enum.GetValues<ChatThinking>()) think.Items.Add(ThinkText(level));
        think.SelectedIndex = (int)(editing?.Thinking ?? ChatThinking.Low);
        AutomationProperties.SetName(think, _t("chat.v10.preset.think"));
        var temp = new NumericUpDown { Name = Names.PresetTemp, Minimum = 0, Maximum = 2, Increment = 0.05m, Value = (decimal)(editing?.Temperature ?? 0.6), FormatString = "0.00", Width = 160 };
        AutomationProperties.SetName(temp, _t("chat.v10.preset.temp"));
        var prompt = Box(Names.PresetPrompt, _t("chat.v10.preset.prompt"), editing?.Prompt ?? "", true, 4000);
        bool builtIn = editing?.BuiltIn == true;
        var save = Primary(Names.PresetSave, builtIn ? "chat.v10.preset.saveas" : "chat.v10.preset.save", () => Run(async () =>
        {
            string n = (name.Text ?? "").Trim();
            if (n.Length == 0) { Say("chat.v10.preset.noname"); return; }
            var made = new ChatPreset(builtIn || editing is null ? "p" + Guid.NewGuid().ToString("N")[..8] : editing.Id, n, prompt.Text ?? "",
                (double)Math.Clamp(temp.Value ?? 0.6m, 0, 2), (ChatThinking)Math.Max(0, think.SelectedIndex), false, (tag.Text ?? "").Trim());
            int k = p.CustomPresets.FindIndex(c => c.Id == made.Id);
            if (k >= 0) p.CustomPresets[k] = made;
            else if (p.CustomPresets.Count < 50) p.CustomPresets.Add(made);
            p.Preset = made.Id;
            if (!await SavedStill()) return;
            ShowPrefs();
            ShowPresets(p.Presets.ToList().FindIndex(c => c.Id == made.Id));
        }));
        var delete = Plain(Names.PresetDelete, "chat.v10.preset.delete", () => Run(async () =>
        {
            if (editing is null || editing.BuiltIn) return;
            p.CustomPresets.RemoveAll(c => c.Id == editing.Id);
            if (p.Preset == editing.Id) p.Preset = "general";
            if (!await SavedStill()) return;
            ShowPrefs();
            ShowPresets();
        }));
        delete.IsEnabled = editing is { BuiltIn: false };
        var fresh = Plain(Names.PresetNew, "chat.v10.preset.new", () => ShowPresets(presets.Count));
        var form = Stack(10, Field(_t("chat.v10.preset.name"), name), Field(_t("chat.v10.preset.tag"), tag),
            Row(Field(_t("chat.home.think"), think), Field(_t("chat.v10.set.temp"), temp)), Field(_t("chat.v10.preset.prompt"), prompt),
            builtIn ? ChatLook.Text(_t("chat.v10.preset.builtin"), LeafMetrics.Small, "Muted", wrap: true) : new Panel());
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 18 };
        Grid.SetColumn(form, 1);
        body.Children.AddRange([Stack(8, list, fresh), form]);
        Window(Names.PresetSheet, _t("chat.v10.preset.title"), body, 820, Row(save, delete));
    }

    private string ThinkText(ChatThinking t) => t == ChatThinking.Off ? _t("chat.v10.think.off") : _t("chat.home.think") + ":" + _t("chat.home.think." + t);

    // ---------------------------------------------------------------- templates (V10's templateModal)

    internal void ShowTemplates(string category = "all", int at = -1)
    {
        var p = _vm.Prefs;
        var list = new StackPanel { Spacing = 4 };
        var search = Box(Names.TplSearch, _t("chat.v10.tpl.search"));
        search.PlaceholderText = _t("chat.v10.tpl.search");
        var all = p.Templates;
        var editing = at >= 0 && at < all.Count ? all[at] : null;
        void Fill()
        {
            list.Children.Clear();
            string q = (search.Text ?? "").Trim();
            int row = 0;
            for (int i = 0; i < all.Count; i++)
            {
                var t = all[i];
                int index = i;
                if (category == "builtin" && !t.BuiltIn || category == "custom" && t.BuiltIn) continue;
                if (q.Length > 0 && !t.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) && !t.Command.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
                g.Children.Add(Stack(2, Row(ChatLook.Text("/" + t.Command, LeafMetrics.Small + 1, "AccentText", FontWeight.SemiBold), ChatLook.Text(t.Name, LeafMetrics.Body, "Text", FontWeight.SemiBold)),
                    ChatLook.Text(t.Text.ReplaceLineEndings(" "), LeafMetrics.Small, "Muted")));
                var use = ChatLook.Button(Names.TplUse(row), _t("chat.v10.tpl.use") + " /" + t.Command, ChatLook.Text(_t("chat.v10.tpl.use"), LeafMetrics.Small + 1), "chip", () => Pick(t));
                var edit = ChatLook.Button(Names.TplRow(row), _t("chat.v10.tpl.edit") + " /" + t.Command, ChatIcons.Of("gear", 14, "Muted"), "icon", () => ShowTemplates(category, index));
                Grid.SetColumn(use, 1);
                Grid.SetColumn(edit, 2);
                g.Children.AddRange([use, edit]);
                var box = new Border { Child = g, Padding = new Thickness(10, 8), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) };
                box[!Border.BorderBrushProperty] = ChatLook.Res(index == at ? "Accent" : "Line");
                list.Children.Add(box);
                row++;
            }
        }
        search.TextChanged += (_, _) => Fill();
        Fill();
        var cats = Row([.. new[] { "all", "builtin", "custom" }.Select(c =>
        {
            var b = Plain(Names.TplCat(c), "chat.v10.tpl.cat." + c, () => ShowTemplates(c));
            if (c == category) b[!Button.BackgroundProperty] = ChatLook.Res("AccentSoft");
            return (Control)b;
        })]);
        bool builtIn = editing?.BuiltIn == true;
        var command = Box(Names.TplCommand, _t("chat.v10.tpl.command"), editing?.Command ?? "", max: 24);
        var name = Box(Names.TplName, _t("chat.v10.tpl.name"), editing?.Name ?? "", max: 40);
        var text = Box(Names.TplText, _t("chat.v10.tpl.text"), editing?.Text ?? "", true, 8000);
        var vars = ChatLook.Text("", LeafMetrics.Small, "AccentText", wrap: true);
        vars.Name = Names.TplVars;
        void Vars()
        {
            var blanks = new ChatTemplate("x", "x", text.Text ?? "").Blanks();
            vars.Text = blanks.Count == 0 ? _t("chat.v10.tpl.novars") : _t("chat.v10.tpl.vars") + " " + string.Join("、", blanks.Select(b => b.Default.Length > 0 ? b.Name + "（" + b.Default + "）" : b.Name));
        }
        text.TextChanged += (_, _) => Vars();
        Vars();
        foreach (var b in new[] { command, name, text }) b.IsReadOnly = builtIn;
        var save = Primary(Names.TplSave, "chat.v10.tpl.save", () => Run(async () =>
        {
            if (ChatPrefs.Command(command.Text) is not { } c) { Say("chat.v10.tpl.badcommand"); return; }
            if (ChatPrefs.BuiltInTemplates.Any(b => b.Command == c) || p.CustomTemplates.Any(t => t.Command == c && t.Command != editing?.Command)) { Say("chat.v10.tpl.taken"); return; }
            var made = new ChatTemplate(c, (name.Text ?? "").Trim() is { Length: > 0 } n ? n : c, text.Text ?? "");
            int k = editing is null ? -1 : p.CustomTemplates.FindIndex(t => t.Command == editing.Command);
            if (k >= 0) p.CustomTemplates[k] = made;
            else if (p.CustomTemplates.Count < 100) p.CustomTemplates.Add(made);
            if (await SavedStill()) ShowTemplates("custom", p.Templates.ToList().FindIndex(t => t.Command == c));
        }));
        save.IsEnabled = !builtIn;
        var delete = Plain(Names.TplDelete, "chat.v10.tpl.delete", () => Run(async () =>
        {
            if (editing is null || editing.BuiltIn) return;
            p.CustomTemplates.RemoveAll(t => t.Command == editing.Command);
            if (await SavedStill()) ShowTemplates(category);
        }));
        delete.IsEnabled = editing is { BuiltIn: false };
        var fresh = Plain(Names.TplNew, "chat.v10.tpl.new", () => ShowTemplates(category, all.Count));
        var form = Stack(8, ChatLook.Text(_t(editing is null && at < all.Count ? "chat.v10.tpl.pick" : builtIn ? "chat.v10.tpl.builtin" : "chat.v10.tpl.editor"), LeafMetrics.Small, "Muted", wrap: true),
            Field(_t("chat.v10.tpl.command"), command), Field(_t("chat.v10.tpl.name"), name), Field(_t("chat.v10.tpl.text"), text), vars, Row(save, delete, fresh));
        form.IsVisible = true;
        var body = Stack(12, Row(cats), search, list, ChatLook.Rule(), form);
        Window(Names.TemplateSheet, _t("chat.v10.tpl.title"), body, 760);
    }

    // ---------------------------------------------------------------- 技能 (V10's skillsModal)

    internal void ShowSkills()
    {
        var p = _vm.Prefs;
        var list = new StackPanel { Spacing = 6 };
        var skills = p.Skills;
        for (int i = 0; i < skills.Count; i++)
        {
            var s = skills[i];
            var on = new ToggleSwitch { Name = Names.SkillOn(i), IsChecked = p.SkillsOn.Contains(s.Id), OnContent = "", OffContent = "" };
            AutomationProperties.SetName(on, _t("chat.v10.skills.on") + " " + s.Name);
            on.IsCheckedChanged += (_, _) => Run(async () =>
            {
                if (on.IsChecked == true) p.SkillsOn.Add(s.Id); else p.SkillsOn.Remove(s.Id);
                await SavedOrSay();
            });
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
            g.Children.Add(Stack(2, Row(ChatLook.Text(s.Name, LeafMetrics.Body, "Text", FontWeight.SemiBold), s.BuiltIn ? ChatLook.Tag(_t("chat.v10.builtin"), "Hover", "Muted") : new Panel()),
                ChatLook.Text(s.Description.Length > 0 ? s.Description : s.Prompt, LeafMetrics.Small, "Muted", wrap: true)));
            Grid.SetColumn(on, 1);
            g.Children.Add(on);
            if (!s.BuiltIn)
            {
                var del = ChatLook.Button(Names.SkillDelete(i), _t("chat.v10.skills.delete") + " " + s.Name, ChatIcons.Of("x", 14, "Muted"), "icon", () => Run(async () =>
                {
                    p.CustomSkills.RemoveAll(c => c.Id == s.Id);
                    p.SkillsOn.Remove(s.Id);
                    if (await SavedStill()) ShowSkills();
                }));
                Grid.SetColumn(del, 2);
                g.Children.Add(del);
            }
            var box = new Border { Child = g, Padding = new Thickness(12, 9), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) };
            box[!Border.BorderBrushProperty] = ChatLook.Res("Line");
            list.Children.Add(box);
        }
        var name = Box(Names.SkillName, _t("chat.v10.skills.name"), max: 40);
        var desc = Box(Names.SkillDesc, _t("chat.v10.skills.desc"), max: 200);
        var prompt = Box(Names.SkillPrompt, _t("chat.v10.skills.prompt"), "", true, 4000);
        var add = Primary(Names.SkillAdd, "chat.v10.skills.add", () => Run(async () =>
        {
            string n = (name.Text ?? "").Trim(), pr = (prompt.Text ?? "").Trim();
            if (n.Length == 0 || pr.Length == 0) { Say("chat.v10.skills.empty"); return; }
            await AddSkill(n, (desc.Text ?? "").Trim(), pr);
        }));
        var import = Plain(Names.SkillImport, "chat.v10.skills.import", () => Run(ImportSkill));
        var body = Stack(12, ChatLook.Text(_t("chat.v10.skills.about"), LeafMetrics.Small, "Muted", wrap: true), list, ChatLook.Rule(),
            ChatLook.Text(_t("chat.v10.skills.new"), LeafMetrics.Body, "Text", FontWeight.SemiBold), Field(_t("chat.v10.skills.name"), name), Field(_t("chat.v10.skills.desc"), desc),
            Field(_t("chat.v10.skills.prompt"), prompt));
        Window(Names.SkillsSheet, _t("chat.v10.skills.title"), body, 680, Row(add, import));
    }

    internal async Task AddSkill(string name, string description, string prompt)
    {
        var p = _vm.Prefs;
        if (p.CustomSkills.Count >= 50) { Say("chat.v10.skills.full"); return; }
        var s = new ChatSkill("s" + Guid.NewGuid().ToString("N")[..8], name.Length > 40 ? name[..40] : name, description.Length > 200 ? description[..200] : description,
            prompt.Length > ChatPrefs.MaxSkillPrompt ? prompt[..ChatPrefs.MaxSkillPrompt] : prompt);
        p.CustomSkills.Add(s);
        p.SkillsOn.Add(s.Id);
        if (await SavedStill()) ShowSkills();
    }

    /// <summary>A .md or .txt file (at most 64 KB) becomes a skill: its name from the file, its words the prompt.</summary>
    private async Task ImportSkill()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = _t("chat.v10.skills.import"), FileTypeFilter = [new FilePickerFileType("Markdown") { Patterns = ["*.md", "*.txt"] }] });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        await ImportSkill(path);
    }

    /// <summary>agy S6.44 #3: a .md or .txt file of at most 64 KB (checked before it is read); words past a skill's 4000 are cut and
    /// that is said.</summary>
    internal async Task ImportSkill(string path)
    {
        string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        bool small = await Task.Run(() =>
        {
            try { return new FileInfo(path) is { Exists: true } f && f.Length <= ChatPrefs.MaxSkillFile; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
        });
        if (ext is not (".md" or ".txt") || !small) { Say("chat.v10.skills.badfile"); return; }
        var read = await Task.Run(() => HomeChatViewModel.ReadAttachment(path));
        if (read.File is not { Kind: "text" } f || f.Text.Trim().Length == 0) { Say("chat.v10.skills.badfile"); return; }
        string text = f.Text.Trim();
        await AddSkill(System.IO.Path.GetFileNameWithoutExtension(f.Name), "", text);
        if (text.Length > ChatPrefs.MaxSkillPrompt) Say("chat.v10.skills.cut", ChatPrefs.MaxSkillPrompt);
    }

    // ---------------------------------------------------------------- the conversation's ⋯ (V10's convMenu)

    private void ShowConversationMenu(ChatConversation c, Control anchor)
    {
        _selected = c;
        bool pinned = _vm.Pinned(c.Id);
        string title = c.Title.Length > 0 ? c.Title : "…";
        Button Item(string name, string key, string icon, Action act, string token = "Text") =>
            ChatLook.Button(name, _t(key) + "：" + title, ChatLook.IconText(icon, _t(key), LeafMetrics.Small + 1, token), "row", act);
        var body = Stack(2,
            Item(Names.MenuPin, pinned ? "chat.v10.conv.unpin" : "chat.v10.conv.pin", "pin",
                () => Run(async () => { CloseOverlay(); if (!await _vm.TogglePin(c.Id)) Say("settings.chat.savefailed"); ShowFolders(); })),
            Item(Names.MenuMove, "chat.v10.conv.move", "folder", () => { CloseOverlay(); StartEdit(EditKind.Move); }),
            Item(Names.MenuRename, "chat.home.rename", "file", () => { CloseOverlay(); StartEdit(EditKind.Rename); }),
            Item(Names.MenuExport, "chat.v10.conv.export", "export", () =>
            {
                CloseOverlay();
                // S6.47 (P1 A): the whole conversation, as it is now when it is the one shown
                var turns = c.Id == _vm.Id ? _vm.TurnsNow : c.Turns;
                string name = c.Id == _vm.Id && _vm.Title.Length > 0 ? _vm.Title : title;
                ShowExport(name, HomeChatViewModel.ConversationMarkdown(name, turns, _t));
            }),
            Item(Names.MenuDelete, "chat.home.delete", "x", () => { CloseOverlay(); StartEdit(EditKind.Delete); }, "Red"));
        Menu(anchor, Names.ConvMenu, body, 230);
        // the side bar's own 改名/移動/刪除 are not shown beside the menu's
        _actions.IsVisible = false;
    }

    // ---------------------------------------------------------------- Leaf Studio's pill, 說明, ⋯

    private void ShowStudio()
    {
        var page = _page();
        var body = Stack(10, ChatLook.Text(_t("chat.v10.studio.about"), LeafMetrics.Body, "Text", wrap: true),
            ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.v10.studio.page"), page?.Name ?? _t("chat.v10.studio.nopage")), LeafMetrics.Small + 1, "Muted", wrap: true));
        Window(Names.StudioSheet, _t("chat.v10.studio"), body, 520, Primary(Names.LaterOk, "chat.v10.ok", CloseOverlay));
    }

    internal void ShowHelp()
    {
        var body = Stack(8, [.. Enumerable.Range(0, 7).Select(i => (Control)ChatLook.Text(_t("chat.v10.help." + i.ToString(CultureInfo.InvariantCulture)), LeafMetrics.Body, "Text", wrap: true))]);
        Window(Names.HelpSheet, _t("chat.v10.rail.help"), body, 560, Primary(Names.LaterOk, "chat.v10.ok", CloseOverlay));
    }

    /// <summary>The right rail's buttons when the page is too narrow for it.</summary>
    private void ShowMore()
    {
        var items = new (string Icon, string Key, Action Act)[]
        {
            ("canvas", "chat.v10.rail.canvas", () => { CloseOverlay(); ShowCanvas(); }),
            ("compare", "chat.v10.rail.compare", ShowCompare),
            ("help", "chat.v10.rail.help", ShowHelp),
            ("bolt", "chat.v10.rail.hardware", () => ShowHardware()),
            ("search", "chat.v10.rail.find", OpenFind),
            ("globe", "chat.v10.rail.browser", () => ShowWeb()),
            ("terminal", "chat.v10.rail.cli", () => { CloseOverlay(); ShowCli(); }),
            ("focus", "chat.v10.rail.focus", () => { CloseOverlay(); SetFocus(true); }),
            ("theme", "chat.v10.rail.theme", () => { CloseOverlay(); ToggleTheme(); }),
        };
        var body = new StackPanel { Spacing = 2 };
        for (int i = 0; i < items.Length; i++)
        {
            var (icon, key, act) = items[i];
            body.Children.Add(ChatLook.Button(Names.MoreItem(i), _t(key) + " ", ChatLook.IconText(icon, _t(key), LeafMetrics.Small + 1), "row", act));
        }
        Menu(_more, Names.MoreMenu, body, 230);
    }
}
