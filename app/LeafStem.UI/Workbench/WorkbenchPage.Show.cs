using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LeafStem.UI.Controls;

namespace LeafStem.UI.Workbench;

/// <summary>Puts what the view model says on the page.</summary>
public sealed partial class WorkbenchPage
{
    private void OnChanged(WorkbenchChange what)
    {
        switch (what)
        {
            case WorkbenchChange.Colours: _code.Redraw(); _peer.Redraw(); ShowOutline(); break;
            case WorkbenchChange.Message: ShowMessage(); break;
            case WorkbenchChange.Dirty: ShowDirty(); ShowColumns(); break;
            case WorkbenchChange.Columns: ShowColumns(); break;
            case WorkbenchChange.Ask: ShowAsk(); break;
            case WorkbenchChange.Terminal: ShowTerminal(); break;
            case WorkbenchChange.Git: ShowGit(); break;
            case WorkbenchChange.Tests: ShowTests(); break;
            case WorkbenchChange.Problems: ShowProblems(); break;          // S6.75
            case WorkbenchChange.Proposals: ShowProposals(); break;          // S6.83b
            case WorkbenchChange.Compare:
                _versions.Show(_vm.Comparing);
                if (_vm.Comparing is null && _code.IsEffectivelyVisible) _code.FocusText();
                break;
            case WorkbenchChange.Tabs: ShowTabs(); ShowDocument(); ShowColumns(); ShowSide(); break;
            case WorkbenchChange.Folder: _back.Clear(); ShowFolder(); ShowDocument(); ShowColumns(); ShowSide(); break;          // S6.75: Ctrl+- does not go to the last folder
            default: ShowDocument(); ShowColumns(); ShowSide(); break;
        }
    }

    /// <summary>S6.72: the 終端機 shown or hidden (its row keeps the height it was given).</summary>
    private void ShowTerminal()
    {
        bool open = _vm.TerminalOpen, python = _vm.PythonShown;
        _terminal.IsVisible = open && !python;          // S6.76: one of the two tabs
        _python.IsVisible = open && python;
        if (_bottom.IsVisible == open) { if (open && !python) _terminal.Show(); return; }
        _bottom.IsVisible = _terminalSplit.IsVisible = open;
        if (open)
        {
            _terminalRow.MinHeight = 90;
            _terminalRow.Height = _terminalHeight;
            if (!python) _terminal.Show();
        }
        else
        {
            if (_terminalRow.Height.IsAbsolute) _terminalHeight = _terminalRow.Height;
            _terminalRow.MinHeight = 0;
            _terminalRow.Height = new GridLength(0);
        }
    }

    private GridLength _terminalHeight = new(220);

    private void ShowAsk()
    {
        var ask = _vm.Asking;
        if (ask is not null && _under.IsEnabled)
        {
            Asks?.Invoke();
            _beforeAsk = _window?.FocusManager?.GetFocusedElement();
            _quick.Close(back: false);
        }
        _under.IsEnabled = ask is null;          // nothing can be typed or clicked under the question
        _ask.Show(ask);
        if (ask is not null || _beforeAsk is not { } before) return;
        _beforeAsk = null;
        Dispatcher.UIThread.Post(() => { if (_vm.Asking is null && before is Visual { IsEffectivelyVisible: true }) before.Focus(); });
    }

    /// <summary>● before the name, and 存檔: something is not saved.</summary>
    private void ShowDirty()
    {
        foreach (var item in _tabs.Items.OfType<ListBoxItem>())
            if (item is { Tag: DocumentTab tab, Content: StackPanel { Children: [TextBlock name, ..] } })
            {
                name.Text = (tab.Dirty ? "● " : "") + tab.FileName;
                AutomationProperties.SetName(item, tab.FileName + (tab.Dirty ? ", " + _vm.T("workbench.unsaved") : ""));
            }
        _save.IsEnabled = _vm.Active is { Dirty: true, Saving: false };
        _unsaved.Text = _vm.T("workbench.unsaved");
        bool unsaved = _vm.Active is { Dirty: true };
        if (_size.Parent is Panel line && unsaved != line.Children.Contains(_unsaved))
        {
            if (unsaved) line.Children.Add(_unsaved);
            else line.Children.Remove(_unsaved);
        }
        _versions.State();
        _proposals.State();
    }

    /// <summary>S6.83b: AI 提案 N on the bar while one waits, and the panel.</summary>
    private void ShowProposals()
    {
        int n = _vm.Proposals.Count;
        _aiButton.IsVisible = n > 0;
        if (n > 0) _aiButton.SetText(string.Format(CultureInfo.CurrentCulture, _vm.T("workbench.ai.button"), n), _english);
        _proposals.Show();
        if (!_vm.ShowingProposals && _code.IsEffectivelyVisible && _proposals.IsKeyboardFocusWithin) _code.FocusText();
    }

    private void ShowMessage()
    {
        _message.Text = _vm.Message;
        _message.IsVisible = !string.IsNullOrEmpty(_vm.Message);
    }

    private void ShowFolder()
    {
        bool other = _folder.Text != (_vm.Root ?? "");
        _folder.Text = _vm.Root ?? "";
        ToolTip.SetTip(_folder, PathTip(_vm.Root));
        _quickButton.IsEnabled = _vm.Root is not null;
        if (other) _quick.Close();          // it lists the files of the last folder
        ShowWelcome();
    }

    private void ShowWelcome()
    {
        _welcome.IsVisible = _vm.Root is null && _vm.Tabs.Count == 0;
        _main.IsVisible = !_welcome.IsVisible;
    }

    private void ShowTabs()
    {
        _syncing = true;
        _tabs.Items.Clear();
        foreach (var tab in _vm.Tabs)
        {
            var close = new Button { Name = Names.CloseTab, Content = "×", Padding = new Thickness(6, 0), MinHeight = 24, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, Focusable = false };
            string text = string.Format(CultureInfo.InvariantCulture, _vm.T("workbench.tab.close"), tab.FileName);
            AutomationProperties.SetName(close, text);
            ToolTip.SetTip(close, text + " (Ctrl+W)");
            close.Click += (_, _) => _ = _vm.Close(tab);
            var name = new TextBlock { Text = tab.FileName, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis };
            var item = new ListBoxItem
            {
                Tag = tab, Padding = new Thickness(10, 4, 4, 4), Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { name, close } },
            };
            item.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Middle) _ = _vm.Close(tab); };
            ToolTip.SetTip(item, PathTip(tab.FullPath));
            _tabs.Items.Add(item);
            if (ReferenceEquals(tab, _vm.Active)) _tabs.SelectedItem = item;
        }
        _tabs.IsVisible = _vm.Tabs.Count > 0;
        _syncing = false;
        ShowDirty();
        if (_tabs.SelectedItem is Control shown) Dispatcher.UIThread.Post(() => shown.BringIntoView());
        ShowWelcome();
    }

    private void ShowDocument()
    {
        var tab = _vm.Active;
        var file = tab?.File;
        if (_vm.Comparing is { } shown && !ReferenceEquals(shown.Tab, tab)) _vm.Compare(null);
        bool editing = tab is { Editing: true };
        _edit.IsVisible = _historyButton.IsVisible = _save.IsVisible = tab is { Document: not null, Hex: false } && _vm.HasHistory;
        _edit.SetText(_vm.T(editing ? "workbench.edit.off" : "workbench.edit"), _english);
        _mode.Text = _vm.T(editing ? "workbench.editing" : "workbench.readonly");
        ToolTip.SetTip(_mode, _vm.T(editing ? "workbench.editing.tip" : "workbench.readonly.tip"));
        ShowDirty();
        bool text = tab is { Document: not null, Hex: false } && file is not null;
        // S6.80: no text (or 用 Hex 看): its viewer, or its bytes
        bool viewer = file is { Look: not (FileLook.Missing or FileLook.Unreadable) } && (tab!.Hex || !text && (file.Look == FileLook.NotText || file.Bytes));
        _viewer.IsVisible = viewer;
        if (viewer) _viewer.Show(tab!);
        else if (_viewer.Path is not null) _viewer.Clear();
        ShowHexButton();
        // S6.79: a notebook shows its cells, or its text (看原始文字, or when it cannot be read)
        var nb = text && WorkbenchViewModel.IsNotebook(tab!) ? _vm.Notebook(tab!) : null;
        bool wide = nb is not null && file!.Longest > WorkbenchFile.LineLimit;          // codex679 #11: a picture on one line: the cells only
        bool notebook = nb is { Bad: false } && (!tab!.Raw || wide);
        bool can = text && (nb is null ? CanPreview(tab!) : !nb.Bad && !wide), preview = nb is null && can && tab!.Preview;
        _preview.IsVisible = can;
        _preview.SetText(_vm.T(nb is not null ? (notebook ? "workbench.nb.raw" : "workbench.nb.show") : preview ? "workbench.preview.off" : "workbench.preview"), _english);
        _findButton.IsEnabled = text && !notebook;
        _code.IsVisible = text && !preview && !notebook;
        _notebook.IsVisible = notebook;
        if (notebook) _notebook.Show(tab!, nb!);
        else if (_notebook.Tab is not null) _notebook.Clear();
        _previewScroll.IsVisible = preview;
        if (preview) ShowPreview(tab!, file!);
        else
        {
            _previewed = null;
            _previewHost.Content = null;
        }
        if (text)
        {
            bool other = !ReferenceEquals(_code.Editor.Document, tab!.Document);
            _code.Show(tab);
            _find.Writing();
            if (preview) _find.Close();
            else if (other) _find.TextChanged();
        }
        else
        {
            _find.Close();
            _code.Clear();
        }
        _other.IsVisible = !text && !viewer;
        _outside.IsVisible = file is { Look: not FileLook.Missing };
        if (tab is not null) _outside.SetText(_vm.T(_vm.Services.OpensSafely(tab.FullPath) ? "workbench.outside" : "workbench.outside.folder"), _english);
        _otherText.Text = tab is null ? _vm.T("workbench.nofile") : file is null ? _vm.T("workbench.reading")
            : string.Format(CultureInfo.InvariantCulture, _vm.T("workbench.look." + file.Look.ToString().ToLowerInvariant()), tab.FileName);
        bool alone = tab is not null && !WorkbenchFile.In(tab.FullPath, _vm.Root);
        bool conflict = tab is { Dirty: true } && (tab.Outside is not null || tab.Gone);
        _folderOfFile.IsVisible = alone;
        _resolve.IsVisible = conflict;
        _notice.Text = string.Join("  ", new[]
        {
            conflict ? string.Format(CultureInfo.InvariantCulture, _vm.T(tab!.Gone ? "workbench.conflict.gone" : "workbench.conflict"), tab.FileName) : null,
            tab is { Gone: true } && !conflict ? _vm.T("workbench.gone") : null, tab is { Old: true } ? _vm.T("workbench.old") : null, alone ? _vm.T("workbench.alone") : null,
            file is { Look: FileLook.Plain } ? _vm.T("workbench.look.plain") : null,
            text && file is { Encoding: "?" } ? _vm.T("workbench.encoding.unknown") : null,
            nb is { Bad: true } ? _vm.T("workbench.nb.bad") : null,
        }.OfType<string>());
        _notice.IsVisible = _notice.Text.Length > 0;
        _noticeRow.IsVisible = _notice.IsVisible || alone || conflict;
        _status.IsVisible = text;
        if (!text) return;
        _language.Text = tab!.Language.Language == SyntaxLanguage.Plain ? _vm.T("workbench.plain") : tab.Language.DisplayName.Split(" (.")[0];
        _encoding.Text = (file!.Encoding == "?" ? _vm.T("workbench.encoding.none") : file.Encoding)
            + (file.LineEnds.Length == 0 ? "" : "   " + (file.LineEnds == "mixed" ? _vm.T("workbench.ends.mixed") : file.LineEnds));
        _size.Text = Size(file.Size);
        ShowPlace();
        ShowProblems();          // S6.75
    }

    /// <summary>S6.80 (F1 A): 用 Hex 看 for a text and for what has its own viewer (not when that fell back to the bytes already).</summary>
    private void ShowHexButton()
    {
        var tab = _vm.Active;
        bool can = tab is { File: { Look: not (FileLook.Missing or FileLook.Unreadable) } file } && _vm.Comparing is null
            && (tab.Hex || tab.Document is not null || file.Look is FileLook.TooLarge or FileLook.LongLine or FileLook.ManyLines && !file.Bytes
                || FileViewers.KindOf(tab.FullPath) != ViewerKind.None && !_viewer.FellBack(tab.FullPath));
        _hexToggle.IsVisible = can;
        if (can) _hexToggle.SetText(_vm.T(tab!.Hex ? "workbench.hex.off" : "workbench.hex.on"), _english);
    }

    private static string Size(long bytes) => bytes < 1024 ? bytes.ToString(CultureInfo.CurrentCulture) + " B" : bytes < 1 << 20
        ? (bytes / 1024.0).ToString("N1", CultureInfo.CurrentCulture) + " KB" : (bytes / 1048576.0).ToString("N1", CultureInfo.CurrentCulture) + " MB";

    private bool CanPreview(DocumentTab tab) => tab.IsMarkdown && _vm.Services.Markdown is not null && tab.Document is { TextLength: <= PreviewLimit };

    private void ShowPreview(DocumentTab tab, WorkbenchFile file)
    {
        string text = tab.Dirty || file.Text is null ? tab.Document!.Text : file.Text;
        if (_previewed is { } shown && ReferenceEquals(shown.Tab, tab) && shown.Text == text) return;
        _previewed = (tab, text);
        _previewHost.Content = new Border { Padding = new Thickness(24, 16), MaxWidth = 900, Child = _vm.Services.Markdown!(text) };
    }

    private void ShowPlace()
    {
        _place.Text = string.Format(CultureInfo.CurrentCulture, _vm.T("workbench.place"), _code.Line, _code.Column);
        ShowProblemHere();          // S6.75
    }
}
