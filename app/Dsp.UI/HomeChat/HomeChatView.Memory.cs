using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

// S6.LH4 (spec _handoff/S6_LH4_CHAT_MEMORY_SPEC_zh_TW.md, M1–M14 all A): the memory window (5), 記住 (M4 A), /記住 and /記憶 (M5 A), and the
// title bar's 記憶 (7.1, M10 A).
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public const string MemorySheet = "HomeChatMemory", MemoryAddBox = "HomeChatMemoryAddBox", MemoryAdd = "HomeChatMemoryAdd", MemoryCount = "HomeChatMemoryCount",
            MemoryClear = "HomeChatMemoryClear", MemoryClearYes = "HomeChatMemoryClearYes", MemoryOthers = "HomeChatMemoryOthers", MemoryNoProject = "HomeChatMemoryNoProject",
            MemoryChip = "HomeChatMemoryChip", MemoryMenu = "HomeChatMemoryMenu", MemoryLatest = "HomeChatMemoryLatest", MemoryOff = "HomeChatMemoryOff",
            MemoryManage = "HomeChatMemoryManage", MemoryUsedList = "HomeChatMemoryUsedList", RememberSheet = "HomeChatRemember", RememberBox = "HomeChatRememberBox",
            RememberMe = "HomeChatRememberMe", RememberProject = "HomeChatRememberProject", RememberSave = "HomeChatRememberSave", SetMemory = "HomeChatSetMemory",
            SlashRemember = "HomeChatSlashRemember", SlashMemory = "HomeChatSlashMemory";

        public static string MemoryTab(string t) => "HomeChatMemoryTab_" + t;
        public static string MemoryRow(int i) => "HomeChatMemoryRow" + N(i);
        public static string MemoryOn(int i) => "HomeChatMemoryOn" + N(i);
        public static string MemoryEdit(int i) => "HomeChatMemoryEdit" + N(i);
        public static string MemoryEditBox(int i) => "HomeChatMemoryEditBox" + N(i);
        public static string MemorySave(int i) => "HomeChatMemorySave" + N(i);
        public static string MemoryDelete(int i) => "HomeChatMemoryDelete" + N(i);
        public static string MemoryDeleteYes(int i) => "HomeChatMemoryDeleteYes" + N(i);
        public static string MemoryOther(int i) => "HomeChatMemoryOther" + N(i);
        public static string LineRemember(int i) => "HomeChatLineRemember" + N(i);
    }

    private Button _memoryChip = null!;

    /// <summary>7.1: the title bar's 記憶 (how many items this conversation is given, or will be).</summary>
    private Button MemoryChip()
    {
        _memoryChip = ChatLook.Button(Names.MemoryChip, _t("chat.mem.chip.tip"), ChatLook.IconText("idea", "", LeafMetrics.Small, "Muted"), "chip", () => ShowMemoryMenu(_memoryChip));
        _memoryChip.Padding = new Thickness(8, 3);
        _memoryChip.VerticalAlignment = VerticalAlignment.Center;
        return _memoryChip;
    }

    private void ShowMemoryChip()
    {
        if (_memoryChip is null) return;
        _memoryChip.IsVisible = _vm.Memory is not null;
        if (!_memoryChip.IsVisible) return;
        string said;
        if (_vm.NoMemory) said = _t("chat.mem.chip.off");
        else
        {
            int n = (_vm.MemoryUsed ?? _vm.MemoryNow(out _))?.Count ?? 0;
            said = string.Format(CultureInfo.CurrentCulture, _t("chat.mem.chip"), n) + (_vm.MemoryNewer ? " •" : "");
        }
        _memoryChip.Content = ChatLook.IconText("idea", said, LeafMetrics.Small, _vm.MemoryNewer ? "AccentText" : "Muted");
        AutomationProperties.SetName(_memoryChip, _t("chat.mem.chip.tip") + "：" + said);
    }

    /// <summary>7.1, M10 A: what this conversation is given, 用最新的記憶, 這個對話不用記憶, 管理記憶….</summary>
    private void ShowMemoryMenu(Control anchor)
    {
        var used = _vm.MemoryUsed;
        var now = _vm.MemoryNow(out _);
        var shown = used ?? now;
        var body = new StackPanel { Spacing = 6 };
        if (!_vm.NoMemory && shown is not null)
        {
            body.Children.Add(ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t(used is not null ? "chat.mem.used" : "chat.mem.will"), shown.Count), LeafMetrics.Small + 1, "Text", FontWeight.SemiBold, wrap: true));
            var list = new StackPanel { Name = Names.MemoryUsedList, Spacing = 2 };
            foreach (var item in shown.Items)
                list.Children.Add(ChatLook.Text((item.Project ? "◆ " : "• ") + item.Text, LeafMetrics.Small, "Muted", wrap: true));
            body.Children.Add(list);
            if (_vm.CloudNow is not null) body.Children.Add(ChatLook.Text(_t("chat.mem.cloud"), LeafMetrics.Small, "Muted", wrap: true));
            if (_vm.MemoryNewer)
            {
                body.Children.Add(ChatLook.Text(_t("chat.mem.newer") + " " + _t("chat.mem.latest.slow"), LeafMetrics.Small, "AccentText", wrap: true));
                var latest = Plain(Names.MemoryLatest, "chat.mem.latest", () =>
                {
                    CloseOverlay();
                    if (!_vm.UseLatestMemory()) Say("chat.tool.form.busy");
                });
                latest.IsEnabled = !_vm.Answering;
                body.Children.Add(latest);
            }
        }
        var off = new CheckBox { Name = Names.MemoryOff, IsChecked = _vm.NoMemory, IsEnabled = !_vm.Answering, Content = ChatLook.Text(_t("chat.mem.nomem"), LeafMetrics.Small + 1, "Text", wrap: true) };
        off.IsCheckedChanged += (_, _) => { if (_vm.SetNoMemory(off.IsChecked == true)) ShowMemoryChip(); };
        body.Children.AddRange([off, Plain(Names.MemoryManage, "chat.mem.manage", () => ShowMemory())]);
        Menu(anchor, Names.MemoryMenu, body, 340);
    }

    /// <summary>5: the memory window, on 「關於我」 or 「這個專案」.</summary>
    internal void ShowMemory(bool project = false)
    {
        if (_vm.Memory is not { } store) { Say("chat.mem.r.failed"); return; }
        var (projectId, projectName) = _vm.MemoryProject;
        string name = projectName.Length > 0 ? projectName : _t("chat.mem.unnamed");
        var tabs = Row(
            MemoryTabButton(Names.MemoryTab("me"), _t("chat.mem.tab.me"), !project, () => ShowMemory(false)),
            MemoryTabButton(Names.MemoryTab("project"), projectId is null ? _t("chat.mem.tab.noproject") : string.Format(CultureInfo.CurrentCulture, _t("chat.mem.tab.project"), name), project, () => ShowMemory(true)));
        var body = Stack(10, tabs, ChatLook.Text(_t("chat.mem.about"), LeafMetrics.Small, "Muted", wrap: true));
        string? scope = project ? (projectId is { } p ? ChatMemoryStore.ScopeOf(p) : null) : ChatMemory.Me;
        if (scope is null)
        {
            var none = ChatLook.Text(_t("chat.mem.noproject"), LeafMetrics.Small + 1, "Text", wrap: true);
            none.Name = Names.MemoryNoProject;
            body.Children.Add(none);
        }
        else
        {
            var file = store.Load(scope);
            void Changed()
            {
                HomeChatViewModel.RaiseMemoryChanged();
                ShowMemory(project);
            }
            // add
            var add = Box(Names.MemoryAddBox, _t("chat.mem.add.hint"), max: ChatMemory.MaxText);
            add.PlaceholderText = _t("chat.mem.add.hint");
            add.MinWidth = 300;
            var addButton = Primary(Names.MemoryAdd, "chat.mem.add", () =>
            {
                var (result, number) = store.Add(scope, add.Text ?? "", ChatMemory.ByMe, project ? projectName : "");
                if (result == ChatMemoryAdded.Same) Say("chat.mem.r.sameat", number);
                else Say(HomeChatViewModel.MemorySaid(result));
                if (result == ChatMemoryAdded.Added) Changed();
            });
            body.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { add, InColumn(addButton, 1) } });
            // the items
            if (file.Items.Count == 0) body.Children.Add(ChatLook.Text(_t("chat.mem.empty"), LeafMetrics.Small + 1, "Muted"));
            for (int i = 0; i < file.Items.Count; i++) body.Children.Add(MemoryRow(i, file.Items[i], store, scope, Changed));
            // what is given (7)
            var now = _vm.MemoryNow(out int left);
            int given = now?.Items.Count(it => it.Project == project) ?? 0;
            int chars = now?.Items.Where(it => it.Project == project).Sum(it => it.Text.Length + 3) ?? 0;
            var count = ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.mem.count"), given, chars)
                + (left > 0 ? "　" + string.Format(CultureInfo.CurrentCulture, _t("chat.mem.left"), left) : ""), LeafMetrics.Small, left > 0 ? "Red" : "Muted", wrap: true);
            count.Name = Names.MemoryCount;
            body.Children.Add(count);
            if (file.Items.Count > 0)
            {
                var sure = Plain(Names.MemoryClearYes, "chat.mem.clear", () => { if (store.Remove(scope, null)) Changed(); else Say("chat.mem.r.failed"); });
                sure.IsVisible = false;
                var ask = ChatLook.Text(_t("chat.mem.clear.ask"), LeafMetrics.Small, "Red", wrap: true);
                ask.IsVisible = false;
                var clear = Plain(Names.MemoryClear, "chat.mem.clear", () => { ask.IsVisible = sure.IsVisible = true; });
                body.Children.Add(Stack(4, clear, ask, sure));
            }
        }
        // M13 A: the memory of projects this computer does not have (shown with 「這個專案」)
        if (project)
        {
            var others = store.Projects().Where(o => o.Id != projectId).ToList();
            if (others.Count > 0)
            {
                var list = Stack(4, ChatLook.Text(_t("chat.mem.others"), LeafMetrics.Small + 1, "Text", FontWeight.SemiBold));
                list.Name = Names.MemoryOthers;
                for (int i = 0; i < others.Count; i++)
                {
                    var (id, other, n) = others[i];
                    var delete = ChatLook.Button(Names.MemoryOther(i), _t("chat.mem.delete"), ChatIcons.Of("x", 13, "Muted"), "icon", () =>
                    {
                        if (store.Remove(ChatMemoryStore.ScopeOf(id), null)) { HomeChatViewModel.RaiseMemoryChanged(); ShowMemory(true); }
                    });
                    list.Children.Add(Row(ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.mem.others.item"), other.Length > 0 ? other : id.ToString("D")[..8], n), LeafMetrics.Small, "Muted"), delete));
                }
                body.Children.Add(list);
            }
        }
        Window(Names.MemorySheet, _t("chat.mem.title"), body, 620, Primary(Names.LaterOk, "chat.v10.ok", CloseOverlay));
    }

    private static Control InColumn(Control c, int column)
    {
        Avalonia.Controls.Grid.SetColumn(c, column);
        return c;
    }

    private Button MemoryTabButton(string name, string label, bool on, Action act)
    {
        var b = ChatLook.Button(name, label, ChatLook.Text(label, LeafMetrics.Small + 1, on ? "AccentText" : "Text", on ? FontWeight.SemiBold : FontWeight.Normal), "chip", act);
        if (on) b[!Button.BorderBrushProperty] = ChatLook.Res("Accent");
        return b;
    }

    /// <summary>One item: its words (模型提議的 when the model proposed it), 使用, 修改, 刪除 (asked first).</summary>
    private Control MemoryRow(int i, ChatMemoryItem item, ChatMemoryStore store, string scope, Action changed)
    {
        var words = ChatLook.Text(item.Text, LeafMetrics.Small + 1, item.On ? "Text" : "Muted", wrap: true);
        var top = new StackPanel { Spacing = 2, Children = { words } };
        if (item.By == ChatMemory.ByAi) top.Children.Add(ChatLook.Text(_t("chat.mem.by.ai"), LeafMetrics.Label, "AccentText"));
        var on = new CheckBox { Name = Names.MemoryOn(i), IsChecked = item.On, Content = ChatLook.Text(_t("chat.mem.on"), LeafMetrics.Small, "Muted") };
        AutomationProperties.SetName(on, _t("chat.mem.on") + "：" + item.Text);
        on.IsCheckedChanged += (_, _) => { if (store.SetOn(scope, item.Id, on.IsChecked == true)) changed(); };
        var editBox = Box(Names.MemoryEditBox(i), _t("chat.mem.edit"), item.Text, max: ChatMemory.MaxText);
        editBox.IsVisible = false;
        var save = Plain(Names.MemorySave(i), "chat.mem.save", () =>
        {
            var result = store.Edit(scope, item.Id, editBox.Text ?? "");
            if (result == ChatMemoryAdded.Added) changed();
            else Say(HomeChatViewModel.MemorySaid(result));
        });
        save.IsVisible = false;
        var edit = ChatLook.Button(Names.MemoryEdit(i), _t("chat.mem.edit") + "：" + item.Text, ChatIcons.Of("pen", 14, "Muted"), "icon", () =>
        {
            words.IsVisible = false;
            editBox.IsVisible = save.IsVisible = true;
            editBox.Focus();
        });
        var sure = Plain(Names.MemoryDeleteYes(i), "chat.mem.delete", () => { if (store.Remove(scope, item.Id)) changed(); else Say("chat.mem.r.failed"); });
        sure.IsVisible = false;
        var ask = ChatLook.Text(_t("chat.mem.delete.ask"), LeafMetrics.Small, "Red", wrap: true);
        ask.IsVisible = false;
        var delete = ChatLook.Button(Names.MemoryDelete(i), _t("chat.mem.delete") + "：" + item.Text, ChatIcons.Of("x", 14, "Muted"), "icon", () => { ask.IsVisible = sure.IsVisible = true; });
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), ColumnSpacing = 6 };
        grid.Children.AddRange([new StackPanel { Spacing = 4, Children = { top, editBox, save, ask, sure } }, InColumn(on, 1), InColumn(edit, 2), InColumn(delete, 3)]);
        var box = new Border { Name = Names.MemoryRow(i), Child = grid, Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        box[!Border.BorderBrushProperty] = ChatLook.Res("Line");
        return box;
    }

    /// <summary>M4 A: 記住 on a line: the first <see cref="ChatMemory.MaxText"/> characters, changed before 記住; 「關於我」 or 「這個專案」.</summary>
    private void ShowRemember(string text)
    {
        if (_vm.Memory is null) { Say("chat.mem.r.failed"); return; }
        var (projectId, projectName) = _vm.MemoryProject;
        var box = Box(Names.RememberBox, _t("chat.mem.add.hint"), ChatMemory.Clean(MarkdownView.PlainText(text)), true, ChatMemory.MaxText);
        var me = new RadioButton { Name = Names.RememberMe, GroupName = "lc-remember", IsChecked = true, Content = _t("chat.mem.tab.me"), Margin = new Thickness(0, 0, 14, 0) };
        var proj = new RadioButton
        {
            Name = Names.RememberProject, GroupName = "lc-remember", IsEnabled = projectId is not null, Margin = new Thickness(0, 0, 14, 0),
            Content = projectId is null ? _t("chat.mem.tab.noproject") : string.Format(CultureInfo.CurrentCulture, _t("chat.mem.tab.project"), projectName.Length > 0 ? projectName : _t("chat.mem.unnamed")),
        };
        var body = Stack(10, box, Field(_t("chat.mem.remember.where"), Row(me, proj)), ChatLook.Text(_t("chat.mem.about"), LeafMetrics.Small, "Muted", wrap: true));
        Window(Names.RememberSheet, _t("chat.mem.remember.title"), body, 560, Row(Primary(Names.RememberSave, "chat.mem.remember", () =>
        {
            var (result, number) = _vm.Remember(box.Text ?? "", proj.IsChecked == true);
            if (result == ChatMemoryAdded.Same) Say("chat.mem.r.sameat", number);
            else Say(HomeChatViewModel.MemorySaid(result));
            if (result is ChatMemoryAdded.Added or ChatMemoryAdded.Same) CloseOverlay();
        }), Plain(Names.LaterOk, "chat.home.cancel", CloseOverlay)));
        box.Focus();
    }

    /// <summary>M4 A: the 記住 button under an answer, or beside a question.</summary>
    private Button RememberButton(int i, string text, double size) =>
        ChatLook.Button(Names.LineRemember(i), _t("chat.mem.remember") + " " + N(i), ChatIcons.Of("idea", size, "Muted"), "icon", () => ShowRemember(text));

    /// <summary>M5 A: /記住 … (or /remember …) keeps it in 「關於我」; /記憶 (or /memory) opens the window. True when it was one.</summary>
    private bool MemoryCommand(string typed)
    {
        if (!typed.StartsWith('/')) return false;
        int space = typed.IndexOfAny([' ', '　', '\t']);
        string word = (space < 0 ? typed[1..] : typed[1..space]).ToLowerInvariant();
        if (word is "記憶" or "memory" && space < 0)
        {
            _input.Text = "";
            _slash.IsVisible = false;
            ShowMemory();
            return true;
        }
        if (word is not ("記住" or "remember")) return false;
        string what = space < 0 ? "" : typed[(space + 1)..].Trim();
        _slash.IsVisible = false;
        if (what.Length == 0) { ShowRemember(""); _input.Text = ""; return true; }
        var (result, number) = _vm.Remember(what, false);
        if (result == ChatMemoryAdded.Same) Say("chat.mem.r.sameat", number);
        else Say(HomeChatViewModel.MemorySaid(result));
        if (result is ChatMemoryAdded.Added or ChatMemoryAdded.Same) _input.Text = "";
        return true;
    }

    /// <summary>M5 A: /記住 and /記憶 in the list of commands when what is typed begins them.</summary>
    private void MemorySlash(string typed)
    {
        if (!typed.StartsWith('/') || typed.Any(char.IsWhiteSpace)) return;
        string w = typed[1..].ToLowerInvariant();
        foreach (var (command, alias, key, open) in new[] { ("記住", "remember", "chat.mem.cmd", false), ("記憶", "memory", "chat.mem.cmd.open", true) })
        {
            if (!(command.StartsWith(w, StringComparison.Ordinal) || alias.StartsWith(w, StringComparison.Ordinal))) continue;
            _slash.Children.Add(ChatLook.Button(open ? Names.SlashMemory : Names.SlashRemember, _t(key), new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 10,
                Children = { ChatLook.Text("/" + command, LeafMetrics.Small + 1, "AccentText", FontWeight.SemiBold), ChatLook.Text(_t(key), LeafMetrics.Small + 1) },
            }, "row", () =>
            {
                if (open) { _input.Text = ""; _slash.IsVisible = false; ShowMemory(); }
                else { _input.Text = "/" + command + " "; _input.CaretIndex = _input.Text.Length; _slash.IsVisible = false; _input.Focus(); }
            }));
        }
    }

    /// <summary>The settings' 一般: 記憶….</summary>
    private Control MemoryRowInSettings() => Field(_t("chat.mem.set"), Stack(6, ChatLook.Text(_t("chat.mem.set.about"), LeafMetrics.Small, "Muted", wrap: true),
        Row(Plain(Names.SetMemory, "chat.mem.set.open", () => ShowMemory()))));
}
