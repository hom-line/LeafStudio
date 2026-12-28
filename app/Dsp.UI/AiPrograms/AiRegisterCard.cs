using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

/// <summary>S6.82b (K6 A, K7 A, E1 A, E3 A): under 設定 → AI 程式: Leaf written into each AI program's settings (登記, 更新,
/// 移除登記, 要貼的那段), and the right-click menu's 快速編輯 (加, 移除). Every change is shown first and made only on the
/// person's 寫入 / 執行 / 是.</summary>
internal sealed class AiRegisterCard : UserControl
{
    public static class Names
    {
        public const string Rows = "AiRegRows", Menu = "AiMenuState", MenuAdd = "AiMenuAdd", MenuRemove = "AiMenuRemove", Said = "AiRegSaid",
            Dialog = "AiRegDialog", Before = "AiRegBefore", After = "AiRegAfter", Write = "AiRegWrite", Copy = "AiRegCopy", Cancel = "AiRegCancel";
        public static string Row(string id) => "AiReg_" + id;
        public static string Add(string id) => "AiRegAdd_" + id;
        public static string Update(string id) => "AiRegUpdate_" + id;
        public static string Remove(string id) => "AiRegRemove_" + id;
        public static string Paste(string id) => "AiRegPaste_" + id;
    }

    private readonly AiRegistrar _reg;
    private readonly QuickEditMenu? _menu;
    private readonly Func<string, string> _t;
    private readonly UiPrefs _prefs;
    private readonly bool _english;
    private readonly StackPanel _rows = new() { Name = Names.Rows, Spacing = 6 }, _menuRow = new() { Spacing = 6 };
    private readonly TextBlock _said;
    private bool _busy;

    public AiRegisterCard(AiRegistrar registrar, QuickEditMenu? menu, Func<string, string> text, UiPrefs prefs, bool english)
    {
        (_reg, _menu, _t, _prefs, _english) = (registrar, menu, text, prefs, english);
        _said = RecordsUi.Label(Names.Said, "", LeafMetrics.Small, wrap: true, token: "Muted");
        _said.IsVisible = false;
        Confirm = q => RecordsUi.Ask(this, text("ai.card"), q, text, prefs, english);
        Show = ShowDialog;
        var panel = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                RecordsUi.Label("", text("ai.reg.title"), wrap: true),
                RecordsUi.Label("", text("ai.reg.about"), LeafMetrics.Small, wrap: true, token: "Muted"),
                _rows, _said,
            },
        };
        if (menu is not null)
        {
            panel.Children.Add(RecordsUi.Label("", text("ai.menu.title"), wrap: true));
            panel.Children.Add(RecordsUi.Label("", text("ai.menu.about"), LeafMetrics.Small, wrap: true, token: "Muted"));
            panel.Children.Add(_menuRow);
        }
        Content = panel;
        _ = Refresh();
    }

    /// <summary>Asks a yes / no question; tests replace it.</summary>
    public Func<string, Task<bool>> Confirm { get; set; }

    /// <summary>Shows a change (title, text, before, after, the button that makes it; null: only 複製) and gives true when the
    /// person pressed that button; tests replace it.</summary>
    public Func<AiRegView, Task<bool>> Show { get; set; }

    /// <summary>Puts text on the clipboard; tests replace it.</summary>
    public Func<string, Task>? Copy { get; set; }

    private string F(string key, params object?[] values) => string.Format(CultureInfo.InvariantCulture, _t(key), values);

    private LeafButton Button(string name, string key, Action action, LeafButtonKind kind = LeafButtonKind.Secondary) =>
        RecordsUi.Button(name, _t(key), kind, _prefs, _english, action);

    private void Say(string? text)
    {
        _said.Text = text ?? "";
        _said.IsVisible = !string.IsNullOrEmpty(text);
    }

    /// <summary>Reads every program's settings again (only reads; beside the interface: ~\.claude.json can be large) and the menu's key.</summary>
    public async Task Refresh()
    {
        var (statuses, menu) = await Task.Run(() => (AiRegistrar.Targets.Select(_reg.Status).ToList(), _menu?.State()));
        Build(statuses, menu);
    }

    private void Build(IReadOnlyList<AiRegStatus> statuses, QuickEditState? menu)
    {
        _rows.Children.Clear();
        foreach (var status in statuses)
        {
            var target = status.Target;
            string key = "ai.reg.state." + status.State.ToString().ToLowerInvariant();
            var label = RecordsUi.Label(Names.Row(target.Id), F(key, target.Name), wrap: true);
            ToolTip.SetTip(label, status.Path + (status.Reason.Length > 0 ? "\n" + status.Reason : ""));
            var buttons = new List<Control>();
            switch (status.State)
            {
                case AiRegState.NotRegistered:
                    buttons.Add(Button(Names.Add(target.Id), "ai.reg.add", () => _ = Change(target, AiRegAction.Add)));
                    break;
                case AiRegState.Registered:
                    buttons.Add(Button(Names.Remove(target.Id), "ai.reg.remove", () => _ = Change(target, AiRegAction.Remove)));
                    break;
                case AiRegState.Outdated:
                    buttons.Add(Button(Names.Update(target.Id), "ai.reg.update", () => _ = Change(target, AiRegAction.Update)));
                    buttons.Add(Button(Names.Remove(target.Id), "ai.reg.remove", () => _ = Change(target, AiRegAction.Remove)));
                    break;
            }
            if (status.State is not AiRegState.Registered)
                buttons.Add(Button(Names.Paste(target.Id), "ai.reg.paste", () => _ = Paste(target, "")));
            _rows.Children.Add(new StackPanel { Spacing = 4, Children = { label, RecordsUi.Wrap([.. buttons]) } });
        }
        if (menu is { } m) BuildMenu(m);
    }

    private void BuildMenu(QuickEditState state)
    {
        _menuRow.Children.Clear();
        _menuRow.Children.Add(RecordsUi.Label(Names.Menu, _t("ai.menu.state." + state.ToString().ToLowerInvariant()), wrap: true));
        var buttons = new List<Control>();
        if (state == QuickEditState.Off) buttons.Add(Button(Names.MenuAdd, "ai.menu.add", () => _ = MenuAdd()));
        if (state == QuickEditState.Outdated) buttons.Add(Button(Names.MenuAdd, "ai.menu.update", () => _ = MenuAdd()));
        if (state is QuickEditState.On or QuickEditState.Outdated) buttons.Add(Button(Names.MenuRemove, "ai.menu.remove", () => _ = MenuRemove()));
        if (buttons.Count > 0) _menuRow.Children.Add(RecordsUi.Wrap([.. buttons]));
    }

    private async Task MenuAdd()
    {
        if (_menu is null || _busy) return;
        if (!await Confirm(F("ai.menu.ask.add", _t("ai.menu.text"), @"HKEY_CURRENT_USER\" + _menu.KeyPath, _menu.Command))) return;
        Say(_menu.Add(_t("ai.menu.text")) ? _t("ai.menu.added") : _t("ai.menu.failed"));
        BuildMenu(_menu.State());
    }

    private async Task MenuRemove()
    {
        if (_menu is null || _busy) return;
        if (!await Confirm(F("ai.menu.ask.remove", _t("ai.menu.text"), @"HKEY_CURRENT_USER\" + _menu.KeyPath))) return;
        Say(_menu.Remove() ? _t("ai.menu.removed") : _t("ai.menu.failed"));
        BuildMenu(_menu.State());
    }

    /// <summary>Shows the change; makes it when the person agrees; says what happened; reads the settings again.</summary>
    public async Task Change(AiTarget target, AiRegAction action)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var (plan, reason) = await Task.Run(() => _reg.Plan(target, action));
            if (plan is null)
            {
                if (action == AiRegAction.Remove || reason is "already" or "missing") { Say(F("ai.reg.why." + Why(reason), target.Name)); return; }
                await Paste(target, reason);
                return;
            }
            bool command = target.Kind == AiTargetKind.Command;
            var view = new AiRegView(F("ai.reg.dialog.title", target.Name),
                command ? F("ai.reg.command.about", target.Name, plan.Path, plan.Program) : F("ai.reg.file", plan.Path),
                plan.Before, plan.After, _t(command ? "ai.reg.run" : "ai.reg.write"), plan.After);
            if (!await Show(view)) return;
            var result = command ? await _reg.Run(plan) : await Task.Run(() => _reg.Write(plan));
            Say(result.Outcome switch
            {
                AiRegOutcome.Done => (result.Backup is { } b ? F("ai.reg.done", target.Name, b) : F("ai.reg.done.nobackup", target.Name))
                    + (result.Detail.Length > 0 ? "\n" + result.Detail : ""),
                AiRegOutcome.ChangedSince => _t("ai.reg.changed"),
                _ => F("ai.reg.failed", result.Detail),
            });
        }
        finally
        {
            _busy = false;
            await Refresh();
        }
    }

    private static string Why(string reason) => reason switch
    {
        "already" => "already",
        "missing" => "missing",
        "foreign" => "foreign",
        "noprogram" => "noprogram",
        "notfound" => "notfound",
        _ when reason.StartsWith("unreadable", StringComparison.Ordinal) => "unreadable",
        _ => "check",
    };

    /// <summary>The text to paste (and why Leaf did not write it, when it was asked to).</summary>
    private async Task Paste(AiTarget target, string reason)
    {
        string why = reason.Length == 0 ? "" : F("ai.reg.why." + Why(reason), target.Name) + "\n";
        string where = _reg.Where(target.File);
        var view = new AiRegView(F("ai.reg.dialog.title", target.Name), why + F(target.Kind == AiTargetKind.Command ? "ai.reg.paste.command" : "ai.reg.paste.about", target.Name, where),
            "", _reg.Snippet(target), null, _reg.Snippet(target));
        await Show(view);
    }

    private async Task<bool> ShowDialog(AiRegView view)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        var dialog = new Window
        {
            Name = Names.Dialog, Title = view.Title, Width = 860, Height = 560, MinWidth = 480, MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Icon = owner.Icon,
        };
        dialog[!BackgroundProperty] = Leaf.Res("Page");
        bool chosen = false;
        TextBox Box(string name, string text) => new()
        {
            Name = name, Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono,Consolas,monospace"), FontSize = LeafMetrics.Small,
        };
        var after = Box(Names.After, view.After);
        Control texts = after;
        if (view.Before.Length > 0 || view.Action is not null)
        {
            var before = Box(Names.Before, view.Before.Length > 0 ? view.Before : _t("ai.reg.nofile"));
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*"), RowDefinitions = new RowDefinitions("Auto,*") };
            void Put(Control c, int col, int row) { Grid.SetColumn(c, col); Grid.SetRow(c, row); grid.Children.Add(c); }
            Put(RecordsUi.Label("", _t("ai.reg.before"), LeafMetrics.Small, token: "Muted"), 0, 0);
            Put(RecordsUi.Label("", _t("ai.reg.after"), LeafMetrics.Small, token: "Muted"), 2, 0);
            Put(before, 0, 1);
            Put(after, 2, 1);
            texts = grid;
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(RecordsUi.Button(Names.Copy, _t("ai.reg.copy"), LeafButtonKind.Secondary, _prefs, _english, () =>
            _ = Copy?.Invoke(view.Copy) ?? (dialog.Clipboard is { } clipboard ? clipboard.SetTextAsync(view.Copy) : Task.CompletedTask)));
        buttons.Children.Add(RecordsUi.Button(Names.Cancel, _t(view.Action is null ? "ai.reg.close" : "ai.reg.cancel"), LeafButtonKind.Secondary, _prefs, _english, dialog.Close));
        if (view.Action is { } act)
            buttons.Children.Add(RecordsUi.Button(Names.Write, act, LeafButtonKind.Primary, _prefs, _english, () => { chosen = true; dialog.Close(); }));
        var top = RecordsUi.Label("", view.Text, wrap: true);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        dialog.Content = new DockPanel { Margin = new Thickness(16), LastChildFill = true, Children = { top, buttons, new Border { Margin = new Thickness(0, 12), Child = texts } } };
        await dialog.ShowDialog(owner);
        return chosen;
    }
}

/// <summary>What the dialog shows: <see cref="Action"/> is the button that makes the change (null: only 複製 and 關閉).</summary>
internal sealed record AiRegView(string Title, string Text, string Before, string After, string? Action, string Copy);
