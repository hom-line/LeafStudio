using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI;

/// <summary>S6.83g (G1 A): Ctrl+N opens one more window of the page shown: the 檔案總管 in the same folder, another 工作台,
/// another 歷史. A page that can only be one (home, notes, projects, the modes, settings, help) opens a new 檔案總管 and says
/// why (the user's choice, 2026-12-25). G3 A: the standard keys on every page.</summary>
public sealed partial class ShellView
{
    /// <summary>The 檔案總管 and 歷史 windows.</summary>
    private readonly List<ExtraWindow> _extras = [];

    private sealed record ExtraWindow(Window Window, Panel Holder, Func<Control> Make, string TitleKey, FadeToast Toast);

    /// <summary>The 檔案總管 and 歷史 windows (tests).</summary>
    internal IReadOnlyList<Window> OtherWindows => [.. _extras.Select(x => x.Window)];

    /// <summary>The page of another window (tests).</summary>
    internal static Control? PageOf(Window w) => (w.Content as Panel)?.Children.FirstOrDefault();

    /// <summary>The line that fades away in another window (tests).</summary>
    internal FadeToast? ToastOf(Window w) => _extras.FirstOrDefault(x => x.Window == w)?.Toast;

    /// <summary>Ctrl+N (G1 A).</summary>
    internal void OpenNewWindow()
    {
        if (OnBench)
        {
            OpenSecondWindow();
            return;
        }
        switch (_vm.CurrentKey)
        {
            case ShellViewModel.ExplorerKey: _ = OpenExplorerWindow(_vm.Explorer?.Folder); break;
            case ShellViewModel.HistoryKey: OpenHistoryWindow(); break;
            default:
                string page = _vm.CurrentItem.Label;
                _ = OpenExplorerWindow(_vm.Explorer?.Folder, string.Format(CultureInfo.CurrentCulture, _vm.T("window.only_one"), page));
                break;
        }
    }

    /// <summary>One more 檔案總管, in <paramref name="folder"/> (null: its start, 快速存取); <paramref name="say"/> fades away in it.</summary>
    internal async Task<Window> OpenExplorerWindow(string? folder, string? say = null)
    {
        var vm = _vm.NewExplorerWindow();
        if (folder is not null) await vm.Go(folder);          // before the page: it shows this folder from the start
        var x = Extra("window.explorer", () => new Explorer.ExplorerPage(vm, _vm.Prefs, ShellText.EnglishBase(_vm.Language), _vm.ExplorerThumbnails),
            again: () => _ = OpenExplorerWindow(vm.Folder), closed: vm.Dispose);
        if (say is not null) x.Toast.Show(say);
        return x.Window;
    }

    /// <summary>One more 歷史.</summary>
    internal Window OpenHistoryWindow()
    {
        var vm = _vm.NewHistoryWindow();
        return Extra("window.history", () => new Records.HistoryPage(vm, _vm.T, _vm.Prefs, ShellText.EnglishBase(_vm.Language))
        {
            ReuseRequested = (mode, path) => { _vm.StartFrom(mode, path); _window?.Activate(); },
        }, again: () => OpenHistoryWindow(), closed: null).Window;
    }

    /// <summary>S6.83j J8: a note in a window of its own (read only), from the graph's right-click menu. S6.83u (W1 A): the sync knows it is
    /// shown; when another computer's version came, the window reads the note again.</summary>
    internal Window? OpenNoteWindow(DuplexScanPDF.Notes.Index.NoteIndexEntry entry)
    {
        if (_vm.Notes is not { } notes) return null;
        Window? window = null;
        var current = entry;
        DuplexScanPDF.Notes.UI.ViewModels.NoteDetailViewModel? detail = null;
        Control Make()
        {
            detail?.Dispose();
            detail = notes.DetailForWindow(current, () => window?.Close());
            return new DuplexScanPDF.Notes.UI.Views.NoteDetailView { DataContext = detail };
        }
        IDisposable? told = null;
        var x = Extra("nav.notes", Make, again: () => OpenNoteWindow(current), closed: () => { told?.Dispose(); detail?.Dispose(); });
        window = x.Window;
        told = _vm.OpenFiles.Add(DuplexScanPDF.Shell.UI.Sync.OpenFiles.NotesKind, () => [(current.Path, DuplexScanPDF.Dsp.NoteOpen.Shown)], arrived: () =>
        {
            var now = notes.Entries.FirstOrDefault(e => string.Equals(e.Path, current.Path, StringComparison.OrdinalIgnoreCase));
            if (now is null || now.Size == current.Size && now.ModifiedUtc == current.ModifiedUtc) return;
            current = now;
            x.Holder.Children[0] = Make();
        });
        return window;
    }

    private ExtraWindow Extra(string titleKey, Func<Control> make, Action again, Action? closed)
    {
        var toast = new FadeToast("WindowToast", _vm.Prefs);
        var holder = new Panel { Children = { make(), toast } };
        var w = new Window
        {
            Title = DuplexScanPDF.Dsp.TestTitle.Of(_vm.T(titleKey) + " - " + _vm.T("app.title")), Width = 1100, Height = 720, MinWidth = 360, MinHeight = 480, Content = holder, Icon = _window?.Icon,
        };
        var x = new ExtraWindow(w, holder, make, titleKey, toast);
        w.AddHandler(KeyDownEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(TextInputEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(PointerPressedEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(PointerReleasedEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(PointerWheelChangedEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!e.Handled && e.Key == Key.L && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)) { e.Handled = true; ToggleFloatingChatIn(x); return; }          // S6.83n (P4 A)
            if (e.Handled || e.KeyModifiers != KeyModifiers.Control) return;
            if (e.Key == Key.N) { e.Handled = true; again(); }
            else if (e.Key == Key.W) { e.Handled = true; w.Close(); }          // G3 A: Ctrl+W closes this window
        }, RoutingStrategies.Tunnel);
        w.AddHandler(KeyDownEvent, (_, e) => Standard(e, PageOf(w), (text, error) => toast.Show(text, error), main: false), RoutingStrategies.Bubble);
        w.Closed += (_, _) =>
        {
            _extras.Remove(x);
            _pressed = false;
            closed?.Invoke();
        };
        _extras.Add(x);
        w.Show();
        return x;
    }

    private void RebuildExtras()
    {
        foreach (var x in _extras)
        {
            x.Window.Title = DuplexScanPDF.Dsp.TestTitle.Of(_vm.T(x.TitleKey) + " - " + _vm.T("app.title"));
            x.Holder.Children[0] = x.Make();
        }
    }

    private void CloseExtras()
    {
        CloseBenches();
        foreach (var x in _extras.ToList()) x.Window.Close();
    }

    // ------------------------------------------------------------------ G3 A: the standard keys

    /// <summary>A standard key no page took: the page's own (<see cref="IStandardKeys"/>), else a line that it does nothing here.
    /// In a text box the box keeps its own use; the 工作台 has its own keys.</summary>
    private void OnStandardKey(object? sender, KeyEventArgs e)
    {
        if (_splash is not null || _closePending || _card is not null || Covered || _searchPanel is not null) return;
        Standard(e, CurrentPage, (text, error) => ShowToast(text, error ? FadeToast.ErrorMs : FadeToast.ShortMs, error), main: true);
    }

    private void Standard(KeyEventArgs e, Control? page, Action<string, bool> say, bool main)
    {
        if (e.Handled || StandardKeys.Of(e.Key, e.KeyModifiers) is not { } key) return;
        if (e.Source is TextBox || (e.Source as Visual)?.FindAncestorOfType<TextBox>() is not null) return;
        if (page is null || HasOwnKeys(page)) return;
        var keys = page as IStandardKeys ?? (ReferenceEquals(page, _vm.NotesView) ? new NotesKeys(_vm) : null);
        if (key == StandardKey.Cancel && keys?.Can(key) != true) return;          // Esc: nothing to say
        e.Handled = true;
        if (keys is not null && keys.Can(key))
        {
            if (keys.Press(key) is { } said) say(said, false);
            return;
        }
        if (key == StandardKey.Close && main) say(_vm.T("keys.close_main"), false);
        else say(string.Format(CultureInfo.CurrentCulture, _vm.T("keys.not_here"), StandardKeys.Label(key)), false);
    }

    /// <summary>The notes page is another project's: 重新整理 and 搜尋 through its model.</summary>
    private sealed class NotesKeys(ShellViewModel vm) : IStandardKeys
    {
        public bool Can(StandardKey key) => vm.Notes is not null && key is StandardKey.Refresh or StandardKey.Find;

        public string? Press(StandardKey key)
        {
            if (vm.Notes is not { } notes) return null;
            if (key == StandardKey.Refresh) notes.RefreshCommand.Execute(null);
            else notes.IsSearchOpen = true;
            return null;
        }
    }

    /// <summary>What 快捷鍵 (F1) lists: the actions and (G3 A) the standard keys, which the pages take themselves (only listed, not
    /// among the actions: a key is one action's there).</summary>
    internal IReadOnlyList<LeafAction> SheetActions() => [.. _vm.Actions.All, .. StandardActions()];

    /// <summary>G3 A: the standard keys in the 快捷鍵 list (F1), as the pages' own keys.</summary>
    private IEnumerable<LeafAction> StandardActions()
    {
        string group = _vm.T("workbench.everywhere");
        foreach (var (key, keys) in StandardKeys.All)
            yield return new LeafAction("keys." + key.ToString().ToLowerInvariant(), LeafAction.Everywhere, group, _vm.T(StandardKeys.TextKey(key))) { Keys = [keys], Own = true };
    }
}
