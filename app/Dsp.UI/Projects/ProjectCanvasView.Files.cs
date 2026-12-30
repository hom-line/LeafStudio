using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>VW2b (_handoff/VW2_CANVAS_CARDS_SPEC_zh_TW.md, D9-D14 A): what the canvas page adds to change files and keep topics
/// and references: the questions (改副檔名, 移到資源回收筒, 刪掉主題, 複製或引用), the line that says what was done (with 復原),
/// the box a name is typed in (F2, a new card), drags from outside (lit folder cards with 放開就…), and the new menu items
/// (重新命名, 新建 ▸, 加到主題 ▸, 移到資源回收筒, 知道了, 重新指定…).</summary>
public sealed partial class ProjectCanvasView
{
    public static class FileNames
    {
        public const string Ask = "ProjectsCanvasAsk", AskText = "ProjectsCanvasAskText", AskYes = "ProjectsCanvasAskYes", AskOther = "ProjectsCanvasAskOther",
            AskNo = "ProjectsCanvasAskNo", Toast = "ProjectsCanvasToast", ToastText = "ProjectsCanvasToastText", ToastUndo = "ProjectsCanvasToastUndo",
            Rename = "ProjectsCanvasRename", Stale = "ProjectsCanvasStale";
    }

    /// <summary>The topic colours offered (D13 A).</summary>
    public static readonly string[] TopicColors = ["#2F7FD8", "#3FA36B", "#D9A032", "#C2508A", "#7E62C8", "#E07A3A"];

    private Border _ask = null!, _toast = null!;
    private TextBlock _askText = null!, _toastText = null!, _stale = null!;
    private LeafButton _askYes = null!, _askOther = null!, _askNo = null!, _toastUndo = null!;
    private TextBox _rename = null!;
    private string? _renamingKey;
    private DispatcherTimer? _toastTimer;
    private bool _activatedHooked;

    /// <summary>Asks Windows for files or a folder to reference (新建 ▸ 引用別處的…, 重新指定…); tests give their own.</summary>
    public Func<bool, bool, Task<IReadOnlyList<string>>>? PickPaths { get; set; }

    private bool _english;

    private void BuildFiles(Panel stack, StackPanel foot, UiPrefs? prefs, bool english)
    {
        _english = english;
        // the questions, over the canvas (row 1, with the C5 A question)
        _askText = RecordsUi.Label(FileNames.AskText, "", LeafMetrics.Small, wrap: true);
        _askYes = RecordsUi.Button(FileNames.AskYes, "", LeafButtonKind.Primary, prefs, english, () => _ = Answer("yes"));
        _askOther = RecordsUi.Button(FileNames.AskOther, "", LeafButtonKind.Secondary, prefs, english, () => _ = Answer("other"));
        _askNo = RecordsUi.Button(FileNames.AskNo, T("projects.canvas.ask.cancel"), LeafButtonKind.Secondary, prefs, english, () => _ = Answer("no"));
        _ask = new Border
        {
            Name = FileNames.Ask, IsVisible = false, Padding = new Thickness(8, 6), Margin = new Thickness(0, 4), CornerRadius = new CornerRadius(6),
            Child = new StackPanel { Spacing = 6, Children = { _askText, RecordsUi.Wrap(_askYes, _askOther, _askNo) } },
        };
        _ask[!Border.BackgroundProperty] = Leaf.Res("WarnSoft");
        _stale = RecordsUi.Label(FileNames.Stale, "", LeafMetrics.Small, token: "Accent");
        _stale.IsVisible = false;
        var top = new StackPanel { Children = { _stale, _ask } };
        Children.Remove(_room);
        top.Children.Insert(0, _room);
        SetRow(top, 1);
        Children.Add(top);

        // the box a name is typed in
        _rename = new TextBox { Name = FileNames.Rename, IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, MinWidth = 120 };
        AutomationProperties.SetName(_rename, T("projects.canvas.menu.rename"));
        _rename.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) { CommitRename(); e.Handled = true; }
            else if (e.Key == Avalonia.Input.Key.Escape) { _renamingKey = null; _rename.IsVisible = false; _vm.StopCanvasRename(); _surface.Focus(); e.Handled = true; }
        };
        _rename.LostFocus += (_, _) => { if (_rename.IsVisible) CommitRename(); };
        stack.Children.Add(_rename);

        // what was just done, with 復原
        _toastText = RecordsUi.Label(FileNames.ToastText, "", LeafMetrics.Small, wrap: true);
        _toastText.VerticalAlignment = VerticalAlignment.Center;
        _toastUndo = RecordsUi.Button(FileNames.ToastUndo, T("projects.canvas.toast.undo"), LeafButtonKind.Secondary, prefs, english, () => { _toast.IsVisible = false; _ = _vm.UndoCanvas(); });
        _toast = new Border
        {
            Name = FileNames.Toast, IsVisible = false, Padding = new Thickness(8, 4), Margin = new Thickness(0, 4, 0, 0), CornerRadius = new CornerRadius(6),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _toastText, _toastUndo } },
        };
        _toast[!Border.BackgroundProperty] = Leaf.Res("Bar");
        foot.Children.Insert(0, _toast);

        // the surface
        _surface.DropText = (on, dragged) => Key(on) is { } k ? _vm.CanvasDropText(k, outside: false, dragged.Select(Key).OfType<string>().ToList()) : null;
        _surface.HasDot = i => Key(i) is { } k && _vm.CanvasCanTakeNew(k);
        _surface.RefBadge = T("projects.canvas.ref.badge");
        _surface.StaleMark = T("projects.canvas.ref.stale");
        _surface.MovedOnto += (cards, on) => { if (Key(on) is { } k) _ = _vm.DropCardsOn(cards.Select(Key).OfType<string>().ToList(), k); };
        _surface.DotPulled += i => { if (Key(i) is { } k) _ = _vm.NewOnCanvas(k, "folder"); };
        _surface.RenameAsked += i => { if (Key(i) is { } k) _vm.StartCanvasRename(k); };
        _surface.DeleteAsked += forever =>
        {
            if (forever) { if (Key(_surface.Selected) is { } k) _ = _vm.ForeverFromCanvas(k); }
            else _ = _vm.DeleteOnCanvas(ChosenKeys(_surface.Selected));
        };

        // D9 A: dragged in from Leaf's 檔案總管 or from Windows
        DragDrop.SetAllowDrop(_surface, true);
        DragDrop.AddDragOverHandler(_surface, (_, e) => Over(e));
        DragDrop.AddDragLeaveHandler(_surface, (_, _) => _surface.ShowDrop(null, _ => null));
        DragDrop.AddDropHandler(_surface, (_, e) =>
        {
            int on = Over(e);
            _surface.ShowDrop(null, _ => null);
            var paths = DroppedPaths(e.DataTransfer);
            if (paths.Count > 0) _ = _vm.DropOnCanvas(paths, Key(on));
        });
    }

    private static IReadOnlyList<string> DroppedPaths(IDataTransfer data) =>
        ExplorerDragOut.Read(data) is { Count: > 0 } leaf ? leaf.Select(f => f.Path).ToList()
        : (data.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().ToList();

    /// <summary>A drag over the canvas: the card under it that takes it is lit with 放開就…; the effect Windows shows.</summary>
    private int Over(DragEventArgs e)
    {
        var paths = DroppedPaths(e.DataTransfer);
        e.Handled = true;
        if (paths.Count == 0)
        {
            e.DragEffects = DragDropEffects.None;
            return _surface.ShowDrop(null, _ => null);
        }
        bool outside = !_vm.CanvasHolds(paths[0]);
        int on = _surface.ShowDrop(e.GetPosition(_surface), i => Key(i) is { } k ? _vm.CanvasDropText(k, outside) : null);
        e.DragEffects = DragDropEffects.Copy;
        return on;
    }

    /// <summary>A drop as a drag would make it (tests).</summary>
    public Task DropForTest(IReadOnlyList<string> paths, int on) => _vm.DropOnCanvas(paths, Key(on));

    private List<string> ChosenKeys(int card) =>
        _surface.Chosen.Contains(card) ? _surface.Chosen.Select(Key).OfType<string>().ToList() : Key(card) is { } k ? [k] : [];

    private void SyncFiles()
    {
        // the questions
        string? text = null, yes = null, other = null;
        if (_vm.CanvasAskingExtension is { } x && !x.Key.EndsWith("|ok", StringComparison.Ordinal))
        {
            text = string.Format(CultureInfo.CurrentCulture, T("explorer.ask.extension"), x.Name);
            yes = T("explorer.ask.extension.yes");
        }
        else if (_vm.CanvasAskingDelete is { } del)
        {
            text = del.Count == 1 && _shown?.IndexOf(del[0]) is >= 0 and var at
                ? string.Format(CultureInfo.CurrentCulture, T("projects.canvas.ask.delete.one"), _shown.Cards[at].Name)
                : string.Format(CultureInfo.CurrentCulture, T("projects.canvas.ask.delete.some"), del.Count);
            yes = T("projects.canvas.ask.delete.yes");
        }
        else if (_vm.CanvasAskingTopic is { } topic)
        {
            text = string.Format(CultureInfo.CurrentCulture, T("projects.canvas.ask.topic"), _vm.TopicName(topic));
            yes = T("projects.canvas.ask.topic.yes");
        }
        else if (_vm.CanvasAskingDrop is { } drop && _shown?.IndexOf(drop.Target) is >= 0 and var t)
        {
            text = string.Format(CultureInfo.CurrentCulture, T("projects.canvas.ask.drop"), drop.Paths.Count, _shown.Cards[t].Name);
            yes = T("projects.canvas.ask.drop.copy");
            other = T("projects.canvas.ask.drop.ref");
        }
        _ask.IsVisible = text is not null;
        _askText.Text = text ?? "";
        if (_askYes.Text != (yes ?? "")) _askYes.SetText(yes ?? "", _english);
        if (_askOther.Text != (other ?? "")) _askOther.SetText(other ?? "", _english);
        _askOther.IsVisible = other is not null;

        // what was just done
        if (_vm.TakeCanvasToast() is { } toast)
        {
            _toastText.Text = toast.Text;
            _toastText[!TextBlock.ForegroundProperty] = Leaf.Res(toast.Error ? "Danger" : "Text");
            _toastUndo.IsVisible = toast.Undo;
            _toast.IsVisible = true;
            _toastTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _toastTimer.Tick -= HideToast;
            _toastTimer.Tick += HideToast;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        // D14 A: 1 份引用的資料更新了
        int stale = _vm.CanvasStaleRefs;
        _stale.IsVisible = stale > 0;
        _stale.Text = stale > 0 ? string.Format(CultureInfo.CurrentCulture, T("projects.canvas.ref.stale_count"), stale) : "";

        // the box a name is typed in
        string? key = _vm.CanvasRenamingKey;
        if (key is null)
        {
            if (_rename.IsVisible && _vm.CanvasRenaming is null) _rename.IsVisible = false;
            _renamingKey = null;
            return;
        }
        if (_renamingKey == key || _shown?.IndexOf(key) is not (>= 0 and var card)) return;
        _renamingKey = key;
        if (!_surface.IsFlashing) _surface.Flash(card);
        Dispatcher.UIThread.Post(() => PlaceRename(card), DispatcherPriority.Background);
    }

    private void HideToast(object? sender, EventArgs e)
    {
        _toastTimer?.Stop();
        _toast.IsVisible = false;
    }

    /// <summary>The toast's text (tests).</summary>
    public string ToastText => _toast.IsVisible ? _toastText.Text ?? "" : "";
    public bool ToastHasUndo => _toast.IsVisible && _toastUndo.IsVisible;
    public TextBox RenameBox => _rename;
    public Border AskPanel => _ask;
    public string StaleText => _stale.IsVisible ? _stale.Text ?? "" : "";

    private void PlaceRename(int card)
    {
        if (_shown is not { } l || card >= l.Cards.Count || _surface.ScreenBoxOf(card) is not { } box) return;
        var c = l.Cards[card];
        _rename.Margin = new Thickness(Math.Max(0, box.X + 30), Math.Max(0, box.Y + 2), 0, 0);
        _rename.Width = Math.Max(140, box.Width - 36);
        _rename.Text = c.Name;
        _rename.IsVisible = true;
        _rename.Focus();
        // as in the 檔案總管: the name without its 副檔名 is chosen
        int dot = c.Kind == "file" ? c.Name.LastIndexOf('.') : -1;
        _rename.SelectionStart = 0;
        _rename.SelectionEnd = dot > 0 ? dot : c.Name.Length;
    }

    private void CommitRename()
    {
        if (_renamingKey is not { } key) return;
        _renamingKey = null;
        _rename.IsVisible = false;
        _ = _vm.RenameOnCanvas(key, _rename.Text ?? "");
        _surface.Focus();
    }

    private async Task Answer(string which)
    {
        if (_vm.CanvasAskingExtension is not null) await _vm.AnswerCanvasExtension(which == "yes");
        else if (_vm.CanvasAskingDelete is not null) await _vm.AnswerCanvasDelete(which == "yes");
        else if (_vm.CanvasAskingTopic is not null) await _vm.AnswerCanvasTopic(which == "yes");
        else if (_vm.CanvasAskingDrop is not null) await _vm.AnswerCanvasDrop(which switch { "yes" => "copy", "other" => "ref", _ => "" });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) CopyText ??= new Func<string, Task>(text => clipboard.SetTextAsync(text));
        // D14 A: when Leaf's window comes back to the front, the references are looked at again
        if (!_activatedHooked && TopLevel.GetTopLevel(this) is Window w)
        {
            w.Activated += (_, _) => _ = _vm.CanvasWindowBack();
            _activatedHooked = true;
        }
        PickPaths ??= async (folder, many) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return [];
            IEnumerable<IStorageItem> picked = folder
                ? await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = many })
                : await storage.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = many });
            return picked.Select(p => p.TryGetLocalPath()).OfType<string>().ToList();
        };
    }

    // ------------------------------------------------------------------ the menu (spec 3)

    private void FileMenu(ContextMenu menu, Func<string, string, Func<Task>, MenuItem> add, int card, CanvasCard c)
    {
        string key = c.Key;
        var chosen = ChosenKeys(card);
        bool mine = c is { IsProjectItem: true, Kind: not "root" } && _vm.CanvasWhyNot(key) is null;          // what would not work is not offered
        if (c.Kind == "project")
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            add("new_topic", "projects.canvas.menu.new_topic", _vm.NewCanvasTopic);
            add("ref_file", "projects.canvas.menu.ref_file", () => PickRefs(null, folder: false));
            add("ref_folder", "projects.canvas.menu.ref_folder", () => PickRefs(null, folder: true));
            return;
        }
        if (mine)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            add("rename", "projects.canvas.menu.rename", () => { _vm.StartCanvasRename(key); return Task.CompletedTask; }).InputGesture = new KeyGesture(Avalonia.Input.Key.F2);
        }
        if (c.Kind is "root" or "folder" && !c.Ref && _vm.CanvasCanTakeNew(key))
        {
            var sub = add("new", "projects.canvas.menu.new", () => Task.CompletedTask);
            void Sub(string name, string header, Func<Task> action)
            {
                var m = new MenuItem { Name = Names.MenuItem(name), Header = header };
                AutomationProperties.SetName(m, header);
                m.Click += (_, _) => _ = action();
                sub.Items.Add(m);
            }
            Sub("new_folder", T("explorer.new.folder"), () => _vm.NewOnCanvas(key, "folder"));
            foreach (var k in ExplorerViewModel.NewKinds) Sub("new_" + k.Kind, T("explorer.new." + k.Kind), () => _vm.NewOnCanvas(key, k.Kind));
            foreach (var k in _vm.Files.ShellNewKinds) Sub("new_shell_" + k.Extension.TrimStart('.'), k.Name, () => _vm.NewShellOnCanvas(key, k));
            sub.Items.Add(new Separator());
            Sub("ref_file", T("projects.canvas.menu.ref_file"), () => PickRefs(key, folder: false));
            Sub("ref_folder", T("projects.canvas.menu.ref_folder"), () => PickRefs(key, folder: true));
            Sub("new_topic", T("projects.canvas.menu.new_topic"), _vm.NewCanvasTopic);
        }
        if (c.Kind is "file" or "folder" or "note" && !c.Missing && _vm.CanvasTopics.Count > 0)
        {
            var sub = add("to_topic", "projects.canvas.menu.to_topic", () => Task.CompletedTask);
            foreach (var t in _vm.CanvasTopics)
            {
                string id = t.Id, name = _vm.TopicName(t.Id);
                var m = new MenuItem { Name = Names.MenuItem("to_topic_" + id), Header = name };
                AutomationProperties.SetName(m, name);
                m.Click += (_, _) => _ = _vm.AddToCanvasTopic(id, chosen);
                sub.Items.Add(m);
            }
            foreach (var t in _vm.CanvasTopics.Where(t => t.Members.Contains(key)))
            {
                string id = t.Id;
                var m = add("from_topic_" + id, "projects.canvas.menu.from_topic", () => _vm.RemoveFromCanvasTopic(id, key));
                m.Header = string.Format(CultureInfo.CurrentCulture, T("projects.canvas.menu.from_topic"), _vm.TopicName(id));
                AutomationProperties.SetName(m, (string)m.Header);
            }
        }
        if (mine)
        {
            menu.Items.Add(new Separator());
            add("delete", "projects.canvas.menu.delete", () => _vm.DeleteOnCanvas(chosen)).InputGesture = new KeyGesture(Avalonia.Input.Key.Delete);
        }
        else if (c.RefId is not null)
        {
            menu.Items.Add(new Separator());
            add("remove_ref", "projects.canvas.menu.remove", () => _vm.DeleteOnCanvas([key])).InputGesture = new KeyGesture(Avalonia.Input.Key.Delete);
        }
    }

    private void TopicMenu(ContextMenu menu, Func<string, string, Func<Task>, MenuItem> add, CanvasCard c)
    {
        string key = c.Key;
        add("new_topic", "projects.canvas.menu.new_topic", _vm.NewCanvasTopic);
        if (c.Kind != "topic") return;
        if (key == "inbox")
        {
            add("ref_file", "projects.canvas.menu.ref_file", () => PickRefs(null, folder: false));
            add("ref_folder", "projects.canvas.menu.ref_folder", () => PickRefs(null, folder: true));
            return;
        }
        add("rename", "projects.canvas.menu.rename", () => { _vm.StartCanvasRename(key); return Task.CompletedTask; }).InputGesture = new KeyGesture(Avalonia.Input.Key.F2);
        var colors = add("color", "projects.canvas.menu.color", () => Task.CompletedTask);
        for (int i = 0; i < TopicColors.Length; i++)
        {
            string color = TopicColors[i];
            var m = new MenuItem { Name = Names.MenuItem("color_" + i), Header = "■ " + string.Format(CultureInfo.CurrentCulture, T("projects.canvas.menu.color.n"), i + 1) };
            m.Click += (_, _) => _ = _vm.ColorCanvasTopic(key, color);
            colors.Items.Add(m);
        }
        var none = new MenuItem { Name = Names.MenuItem("color_none"), Header = T("projects.canvas.menu.color.none") };
        none.Click += (_, _) => _ = _vm.ColorCanvasTopic(key, null);
        colors.Items.Add(none);
        menu.Items.Add(new Separator());
        add("delete_topic", "projects.canvas.menu.delete_topic", () => _vm.DeleteOnCanvas([key])).InputGesture = new KeyGesture(Avalonia.Input.Key.Delete);
    }

    private async Task PickRefs(string? under, bool folder)
    {
        if (PickPaths is not { } pick) return;
        var paths = await pick(folder, true);
        if (paths.Count > 0) await _vm.AddCanvasRefs(paths, under);
    }

    private async Task Repoint(string key, bool folder)
    {
        if (PickPaths is not { } pick) return;
        var paths = await pick(folder, false);
        if (paths.Count > 0) await _vm.RepointCanvasRef(key, paths[0]);
    }
}
