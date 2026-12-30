using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Edit;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Repair;
using DuplexScanPDF.Shell.UI.Report;
using DuplexScanPDF.Shell.UI.Restore;
using DuplexScanPDF.Shell.UI.Search;
using DuplexScanPDF.Shell.UI.Translate;

namespace DuplexScanPDF.Shell.UI;

/// <summary>S6.63: the actions of all pages, 指令 (Ctrl+Shift+P) and 快捷鍵 (F1).</summary>
public sealed partial class ShellView
{
    private ActionCard? _card;
    private IInputElement? _beforeCard;

    /// <summary>指令 or 快捷鍵 while it is shown (tests).</summary>
    internal ActionCard? OpenCard => _card;

    /// <summary>What lies over a page has its own keys, and what is typed in it would be lost.</summary>
    private bool Covered => _vm.Search.IsOpen || CurrentPage is HomeChat.HomeChatView { OverlayOpen: true };

    private void FillActions()
    {
        CloseCard();
        _vm.Actions.Fill([.. Everywhere(), .. HomeActions(), .. ExplorerActions(), .. EditorActions(), .. ModeActions(), .. NotesActions()]);
    }

    private string LabelOf(string page) => _vm.Nav.First(n => n.Key == page).Label;

    private IEnumerable<LeafAction> Everywhere()
    {
        var t = _vm.T;
        string group = t("workbench.everywhere");
        LeafAction New(string id, string title, Action run, Func<bool>? can = null) => new(id, LeafAction.Everywhere, group, title) { Run = run, Can = can };
        // closed first: from 指令 itself it would only open again
        yield return New("commands", t("workbench.commands"), ShowCommands, () => false) with { Keys = ["Ctrl+Shift+P"], When = () => !Covered };
        yield return New("search", t("search.all"), OpenSearch) with { Keys = ["Ctrl+K"] };
        yield return New("quick", t("workbench.quick"), QuickOpen) with { Keys = ["Ctrl+P"], When = () => !Covered };
        yield return New("shortcuts", t("workbench.shortcuts"), ShowShortcuts) with { Keys = ["F1"], When = () => !Covered };
        yield return New("window.new", t("window.new"), OpenNewWindow, () => !_closePending) with { Keys = ["Ctrl+N"], When = () => !Covered };          // S6.83g (G1 A)
        yield return New("notes.new", t("notes.new.quick"), _vm.StartNewNote, () => !_closePending) with { Keys = ["Ctrl+Shift+M"], When = () => !Covered };
        yield return New("chat.float", t("chat.float.open"), ToggleFloatingChat, () => !_closePending && _vm.CurrentKey != ShellViewModel.Home) with { Keys = ["Ctrl+Shift+L"], When = () => !Covered };          // S6.83n (P2 A)          // S6.83l (K10 A; Ctrl+Shift+M, the user 2026-12-26: Ctrl+Alt is AltGr on some keyboards)
        // S6.69 (spec 2.4, K4 A): Alt+←／→ are taken by OnNavKey (檔案總管 keeps them for its folders, so they are not listed here)
        yield return New("back", t("shell.back") + " (Alt+←)", _vm.GoBack, () => _vm.CanGoBack && !_closePending && !_barLocked);
        yield return New("forward", t("shell.forward") + " (Alt+→)", _vm.GoForward, () => _vm.CanGoForward && !_closePending && !_barLocked);
        foreach (var page in _vm.Nav)
            yield return New("go." + page.Key, string.Format(System.Globalization.CultureInfo.InvariantCulture, t("workbench.go"), page.Label), () => _vm.Navigate(page.Key), () => _vm.CurrentKey != page.Key && !_closePending);
        yield return New("support", t("about.support.button"), ShowSupport, () => !_closePending);          // V1.0.0 (D1 A)
        foreach (string theme in ShellSettings.ThemeChoices)
            yield return New("theme." + theme, t("settings.theme") + "：" + t(theme == ShellSettings.ThemeSystem ? "settings.choice.system" : "settings.theme." + theme), () => _vm.Prefs.Theme = theme, () => _vm.Prefs.Theme != theme);
    }

    private IEnumerable<LeafAction> HomeActions()
    {
        var t = _vm.T;
        HomeChat.HomeChatView? Chat() => CurrentPage as HomeChat.HomeChatView;
        LeafAction New(string id, string text, params string[] keys) => new("home." + id, ShellViewModel.Home, LabelOf(ShellViewModel.Home), t(text)) { Keys = keys, Own = true };
        yield return New("new", "chat.home.new") with { Run = () => Chat()?.NewConversation(), Can = () => Chat() is not null };
        yield return New("find", "chat.v10.find", "Ctrl+F") with { Run = () => Chat()?.OpenFind(), Can = () => Chat() is not null };
        yield return New("side", "chat.home.side.toggle", "Ctrl+\\") with { Run = () => Chat()?.ToggleSide(), Can = () => Chat() is not null };
        yield return New("send", "chat.home.send", "Enter");
        // S6.67: no keys of their own; the box takes the arrows
        yield return New("rename", "chat.crumb.rename") with { Run = () => Chat()?.StartCrumbEdit(), Can = () => Chat() is not null && _vm.HomeChat.Active };
        yield return New("turn.up", "chat.nodes.up") with { Run = () => Chat()?.Step(up: true), Can = () => Chat() is not null && _vm.HomeChat.Active };
        yield return New("turn.down", "chat.nodes.down") with { Run = () => Chat()?.Step(up: false), Can = () => Chat() is not null && _vm.HomeChat.Active };
    }

    private IEnumerable<LeafAction> ExplorerActions()
    {
        var t = _vm.T;
        bool Here() => CurrentPage is ExplorerPage;
        LeafAction New(string id, string text, string keys, Action? run = null, Func<bool>? can = null) =>
            new("explorer." + id, ShellViewModel.ExplorerKey, LabelOf(ShellViewModel.ExplorerKey), t(text)) { Keys = [keys], Own = true, Run = run, Can = () => Here() && can?.Invoke() != false };
        yield return New("back", "explorer.back", "Alt+←", () => _ = _vm.Explorer?.Back(), () => _vm.Explorer?.CanBack == true);
        // VW0a (W1 A): until the 專案畫布 (VW1) builds them, only test and acceptance kits have 建立檔案 ID: for the project open
        // in 專案, through its 檔案 tab
        if (DataFolders.Kit() is not null)
            yield return new LeafAction("projects.ids.build", ShellViewModel.ProjectsKey, LabelOf(ShellViewModel.ProjectsKey), t("explorer.ids.build"))
            {
                Run = () => _ = _vm.Projects?.Files.BuildFileIds(),
                Can = () => _vm.CurrentKey == ShellViewModel.ProjectsKey && _vm.Projects?.Project is not null,
            };
        yield return New("forward", "explorer.forward", "Alt+→", () => _ = _vm.Explorer?.Forward(), () => _vm.Explorer?.CanForward == true);
        yield return New("up", "explorer.up", "Alt+↑", () => _ = _vm.Explorer?.Up());
        yield return New("refresh", "explorer.refresh", "F5", () => _ = _vm.Explorer?.Refresh());
        yield return New("address", "explorer.address", "Ctrl+L");
        yield return New("search", "explorer.search", "Ctrl+F");
        yield return New("folder", "workbench.new.folder", "Ctrl+Shift+N");
        yield return New("rename", "explorer.act.rename", "F2");
        yield return New("cut", "explorer.act.cut", "Ctrl+X");
        yield return New("copy", "explorer.act.copy", "Ctrl+C");
        yield return New("paste", "explorer.act.paste", "Ctrl+V");
        yield return New("delete", "explorer.act.delete", "Del");
        yield return new LeafAction("note.save", ShellViewModel.ProjectsKey, LabelOf(ShellViewModel.ProjectsKey), t("projects.note.save")) { Keys = ["Ctrl+S"], Own = true };
    }

    /// <summary>①-⑥: the buttons that are on the page now. An action presses its button, so it does the same, and asks the same.</summary>
    /// <summary>LN4 (H13 A): 筆記健檢, 備份成 ZIP and 版本歷史 can be found in 指令 (no keys of their own).</summary>
    private IEnumerable<LeafAction> NotesActions()
    {
        string lang = _vm.Language;
        string N(string key) => DuplexScanPDF.Notes.UI.NotesText.Get(lang, key).TrimEnd('…');
        string group = LabelOf(ShellViewModel.NotesKey);
        void Go(Action<DuplexScanPDF.Notes.UI.ViewModels.AllNotesViewModel> then)
        {
            if (_vm.CurrentKey != ShellViewModel.NotesKey) _vm.Navigate(ShellViewModel.NotesKey);
            if (_vm.Notes is { } notes) then(notes);
        }
        // V1.0.0 (T629): 筆記健檢 and 備份成 ZIP go to 筆記 themselves, so they are offered on every page (版本歷史 only on 筆記)
        yield return new LeafAction("notes.doctor", LeafAction.Everywhere, group, N("notes.tools.doctor"))
        { Run = () => Go(n => n.OpenDoctorCommand.Execute(null)), Can = () => !_closePending && _vm.Notes is not null };
        yield return new LeafAction("notes.backup", LeafAction.Everywhere, group, N("notes.tools.backup"))
        { Run = () => Go(n => n.OpenBackup()), Can = () => !_closePending && _vm.Notes is { Roots.Count: > 0 } };
        yield return new LeafAction("notes.history", ShellViewModel.NotesKey, group, N("md.history"))
        {
            Run = () => Go(n => n.Detail?.OpenHistory()),
            Can = () => !_closePending && _vm.CurrentKey == ShellViewModel.NotesKey && _vm.Notes?.Detail is { ShowMdHistory: true },
        };
    }

    private IEnumerable<LeafAction> ModeActions()
    {
        (string Page, string Button, string Text, string[] Keys)[] all =
        [
            (ShellViewModel.CollectionKey, CollectionPage.Names.ChooseFolder, "collection.choose_folder", []),
            (ShellViewModel.CollectionKey, CollectionPage.Names.AddFiles, "collection.add_files", []),
            (ShellViewModel.CollectionKey, CollectionPage.Names.Export, "collection.export", []),
            (ShellViewModel.RepairKey, RepairPage.Names.ChooseFolder, "collection.choose_folder", []),
            (ShellViewModel.RepairKey, RepairPage.Names.AddFiles, "repair.r4.add_files", []),
            (ShellViewModel.RepairKey, RepairPage.Names.ChooseSupplement, "repair.choose_supplement", []),
            (ShellViewModel.RepairKey, RepairPage.Names.Undo, "repair.undo", []),
            (ShellViewModel.RepairKey, RepairPage.Names.Redo, "repair.redo", []),
            (ShellViewModel.RepairKey, RepairPage.Names.Export, "collection.export", []),
            (ShellViewModel.EditKey, EditPage.Names.Undo, "edit.undo", []),
            (ShellViewModel.EditKey, EditPage.Names.Redo, "edit.redo", []),
            (ShellViewModel.EditKey, EditPage.Names.TurnRight, "edit.turn_right", ["Ctrl+R"]),
            (ShellViewModel.EditKey, EditPage.Names.TurnLeft, "edit.turn_left", ["Ctrl+Shift+R"]),
            (ShellViewModel.EditKey, EditPage.Names.AddText, "edit.add_text", []),
            (ShellViewModel.EditKey, EditPage.Names.AddPicture, "edit.add_picture", []),
            (ShellViewModel.EditKey, EditPage.Names.Export, "edit.export", []),
            (ShellViewModel.TranslateKey, TranslatePage.Names.Open, "translate.open", []),
            (ShellViewModel.TranslateKey, TranslatePage.Names.OpenWork, "translate.openwork", []),
            (ShellViewModel.TranslateKey, TranslatePage.Names.TranslatePage, "translate.page", []),
            (ShellViewModel.TranslateKey, TranslatePage.Names.TranslateAll, "translate.all", []),
            (ShellViewModel.ReportKey, ReportPage.Names.Open, "report.open", []),
            (ShellViewModel.ReportKey, ReportPage.Names.FromCollection, "report.fromCollection", []),
            (ShellViewModel.RestoreKey, RestorePage.Names.Add, "restore.add", []),
            (ShellViewModel.RestoreKey, RestorePage.Names.Pdf, "restore.pdf", []),
            (ShellViewModel.RestoreKey, RestorePage.Names.Detect, "restore.detect", []),
            (ShellViewModel.RestoreKey, RestorePage.Names.Rectify, "restore.rectify", []),
            (ShellViewModel.RestoreKey, RestorePage.Names.Export, "restore.export", []),
            (ShellViewModel.RestoreKey, RestorePage.Names.BgUndo, "restore.bg.undo", ["Ctrl+Z"]),
            (ShellViewModel.RestoreKey, RestorePage.Names.BgRedo, "restore.bg.redo", ["Ctrl+Y"]),
        ];
        foreach (var (page, name, text, keys) in all)
            yield return new LeafAction(page + "." + name, page, LabelOf(page), _vm.T(text))
            {
                Keys = keys, Own = true, Can = () => _vm.CurrentKey == page && OnPage(name) is not null, Run = () => OnPage(name)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),
            };
    }

    private Button? OnPage(string name) => CurrentPage?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == name && b is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true });

    /// <summary>The keys that work on every page. While the question before closing is there, only that counts.</summary>
    private void OnActionKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _splash is not null) return;
        if (LeafActions.Pressed(_vm.Actions.All.Where(a => a.Place == LeafAction.Everywhere), e) is not { } action)
        {
            PageKey(e);
            return;
        }
        e.Handled = true;
        if (_closePending) return;
        bool same = _card is CommandPalette && action.Id == "commands" || _card is ShortcutSheet && action.Id == "shortcuts";
        CloseCard();
        if (!same) action.Run!();
    }

    /// <summary>A page was just chosen in the bar and nothing in it has the focus yet: its keys work all the same.</summary>
    private void PageKey(KeyEventArgs e)
    {
        if (_card is not null || _closePending || Covered) return;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        if (focused is not (null or TopLevel) && !_nav.IsVisualAncestorOf(focused) && focused != _nav) return;
        if (LeafActions.Pressed(_vm.Actions.All.Where(a => a.Place == _vm.CurrentKey && a.IsOffered), e) is not { } action) return;
        e.Handled = true;
        action.Run!();
    }

    private void ShowCommands()
    {
        if (_closePending) return;
        var palette = new CommandPalette(_vm.T, words => _vm.Actions.Find(GlobalSearch.Terms(words), _vm.CurrentKey));
        palette.Chosen += action =>
        {
            CloseCard();
            _vm.Actions.Run(action.Id);
        };
        ShowCard(palette);
    }

    private void ShowShortcuts()
    {
        if (!_closePending) ShowCard(new ShortcutSheet(_vm.T, SheetActions(), _vm.CurrentKey, _vm.Prefs, ShellText.EnglishBase(_vm.Language)));
    }

    private void ShowCard(ActionCard card)
    {
        CloseCard();
        _vm.EndTalk();          // as 搜尋全部: it would hide that the microphone is on
        _beforeCard = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        _card = card;
        card.Closing += CloseCard;
        _root.Children.Insert(1, card);
    }

    /// <summary>A question comes: nothing may lie over it, and what is pressed is not for something above.</summary>
    private void Uncover()
    {
        CloseCard();
        _vm.Search.Close();
    }

    private void CloseCard()
    {
        if (_card is not { } card) return;
        _card = null;
        _root.Children.Remove(card);
        _beforeCard?.Focus();
        _beforeCard = null;
    }

    /// <summary>The commands in 搜尋全部, by their names only. Not 前往: the pages are always in the bar, and what is looked for here has the same words.</summary>
    private IReadOnlyList<FoundItem> FindCommands(string words) => [.. _vm.Actions.Find(GlobalSearch.Terms(words), _vm.CurrentKey)
        .Where(a => a.Id != "search" && !a.Id.StartsWith("go.", StringComparison.Ordinal) && GlobalSearch.Terms(words).All(w => a.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
        .Select(a => new FoundItem(FoundKind.Command, a.Title, a.KeysText.Length > 0 ? a.Group + "　" + a.KeysText : a.Group, Command: a.Id))];
}
