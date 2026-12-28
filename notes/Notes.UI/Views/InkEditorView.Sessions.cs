using DuplexScanPDF.Shell.UI.Design;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Notes.UI.Views;

/// <summary>S4.6d2 control names (tests find the controls by these).</summary>
public static class InkSessionNames
{
    public const string Open = "InkAudioManage", Panel = "InkSessions", List = "InkSessionList", Sort = "InkSessionSort", Filter = "InkSessionFilter",
        Refresh = "InkSessionRefresh", Name = "InkSessionName", SaveName = "InkSessionSaveName", CancelName = "InkSessionCancelName",
        Play = "InkSessionPlay", Recycle = "InkSessionRecycle", Restore = "InkSessionRestore", Snapshot = "InkSessionSnapshot",
        Inspect = "InkSessionInspect", Recover = "InkSessionRecover", View = "InkSessionView", ImportKept = "InkSessionImportKept",
        Import = "InkSessionImport", Begin = "InkSessionBegin", End = "InkSessionEnd", Clip = "InkSessionClip", Status = "InkSessionStatus",
        Close = "InkSessionClose", Ask = "InkSessionAsk", Yes = "InkSessionYes", No = "InkSessionNo";
}

public sealed partial class InkEditorView
{
    private static Button TipBtn(string name, string textKey, string command, string? visible = null)
    {
        var b = Btn(name, textKey, command);
        b.Bind(ToolTip.TipProperty, new Binding("T[" + textKey + ".tip]"));
        if (visible is not null) b.Bind(IsVisibleProperty, new Binding(visible));
        return b;
    }

    private static TextBox Field(string name, string path, string nameKey, double width)
    {
        var t = new TextBox { Name = name, Width = width };
        t.Bind(TextBox.TextProperty, new Binding(path) { Mode = BindingMode.TwoWay });
        t.Bind(AutomationProperties.NameProperty, new Binding("T[" + nameKey + "]"));
        return t;
    }

    private static TextBlock Caption(string key)
    {
        var t = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        t.Bind(TextBlock.TextProperty, new Binding("T[" + key + "]"));
        return t;
    }

    /// <summary>錄音管理 (D239 A): the list and its buttons (test_notes RecordingSessionsPanel), then 進階錄音.</summary>
    private static IEnumerable<Control> SessionPanels(InkEditorViewModel vm)
    {
        var heading = Wrapped("InkSessionHeading", new Binding("T[ink.sess.heading]"));
        heading[!TextBlock.FontSizeProperty] = LeafType.Of(18);
        heading.FontWeight = FontWeight.SemiBold;
        var sort = Combo(InkSessionNames.Sort, nameof(vm.SortNames), nameof(vm.SessionSort), "ink.sess.sort");
        RestoreSelectionOnRelabel(vm, sort, () => vm.SessionSort);
        sort.Bind(IsEnabledProperty, new Binding(nameof(vm.SortEnabled)));
        var filter = Field(InkSessionNames.Filter, nameof(vm.SessionFilter), "ink.sess.filter", 180);
        var top = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        top.Children.Add(Caption("ink.sess.sort"));
        top.Children.Add(sort);
        top.Children.Add(Caption("ink.sess.filter"));
        top.Children.Add(filter);
        top.Children.Add(Btn(InkSessionNames.Refresh, "ink.sess.refresh", nameof(vm.SessionsRefreshCommand)));

        var list = new ListBox { Name = InkSessionNames.List, MaxHeight = 200, MinHeight = 90 };
        list.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.SessionRows)));
        list.Bind(SelectingItemsControl.SelectedIndexProperty, new Binding(nameof(vm.SessionRow)) { Mode = BindingMode.TwoWay });
        RestoreSelectionOnRelabel(vm, list, () => vm.SessionRow);
        list.Bind(AutomationProperties.NameProperty, new Binding("T[ink.sess.list]"));

        var name = Field(InkSessionNames.Name, nameof(vm.SessionName), "ink.sess.rename", 300);
        name.Bind(IsEnabledProperty, new Binding(nameof(vm.RenameEnabled)));
        name.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { vm.SessionsSaveNameCommand.Execute(null); e.Handled = true; }
            if (e.Key == Key.Escape) { vm.SessionsCancelNameCommand.Execute(null); e.Handled = true; }
        };
        var rename = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        rename.Children.Add(Caption("ink.sess.rename"));
        rename.Children.Add(name);
        rename.Children.Add(Btn(InkSessionNames.SaveName, "ink.sess.save_name", nameof(vm.SessionsSaveNameCommand)));
        rename.Children.Add(Btn(InkSessionNames.CancelName, "ink.sess.cancel_name", nameof(vm.SessionsCancelNameCommand)));
        rename.Bind(IsVisibleProperty, new Binding(nameof(vm.ShowValid)));

        var actions = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        actions.Children.Add(TipBtn(InkSessionNames.Play, "ink.sess.play", nameof(vm.SessionsPlayCommand), nameof(vm.ShowValid)));
        actions.Children.Add(TipBtn(InkSessionNames.Recycle, "ink.sess.recycle", nameof(vm.SessionsRecycleCommand), nameof(vm.ShowValid)));
        actions.Children.Add(TipBtn(InkSessionNames.ImportKept, "ink.sess.import_kept", nameof(vm.SessionsImportKeptCommand), nameof(vm.ShowValid)));
        actions.Children.Add(TipBtn(InkSessionNames.Restore, "ink.sess.restore", nameof(vm.SessionsRestoreCommand), nameof(vm.ShowRecycled)));
        actions.Children.Add(TipBtn(InkSessionNames.Snapshot, "ink.sess.snapshot", nameof(vm.SessionsSnapshotCommand), nameof(vm.ShowRecycled)));
        actions.Children.Add(TipBtn(InkSessionNames.Inspect, "ink.sess.inspect", nameof(vm.SessionsInspectCommand), nameof(vm.ShowRecycled)));
        actions.Children.Add(TipBtn(InkSessionNames.Recover, "ink.sess.recover", nameof(vm.SessionsRecoverCommand), nameof(vm.ShowRecycled)));
        var view = new Button { Name = InkSessionNames.View, Padding = new Thickness(10, 4) };
        view.Bind(ContentProperty, new Binding(nameof(vm.ViewText)));
        view.Bind(AutomationProperties.NameProperty, new Binding(nameof(vm.ViewText)));
        view.Bind(Button.CommandProperty, new Binding(nameof(vm.SessionsViewCommand)));
        actions.Children.Add(view);

        var advancedHeading = Wrapped("InkSessionAdvanced", new Binding("T[ink.sess.advanced]"));
        advancedHeading.FontWeight = FontWeight.SemiBold;
        var clip = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        clip.Children.Add(Caption("ink.sess.begin"));
        clip.Children.Add(Field(InkSessionNames.Begin, nameof(vm.ClipBegin), "ink.sess.begin", 100));
        clip.Children.Add(Caption("ink.sess.end"));
        clip.Children.Add(Field(InkSessionNames.End, nameof(vm.ClipEnd), "ink.sess.end", 100));
        clip.Children.Add(Btn(InkSessionNames.Clip, "ink.sess.clip", nameof(vm.SessionsClipCommand)));
        var advanced = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                advancedHeading,
                Wrapped("InkSessionAdvancedAbout", new Binding("T[ink.sess.advanced_about]"), muted: true),
                new StackPanel { Orientation = Orientation.Horizontal, Children = { Btn(InkSessionNames.Import, "ink.sess.import", nameof(vm.SessionsImportCommand)) } },
                clip,
            },
        };
        advanced.Bind(IsVisibleProperty, new Binding(nameof(vm.ShowValid)));

        var content = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                heading,
                Wrapped("InkSessionAbout", new Binding("T[ink.sess.about]"), muted: true),
                top, list, rename, actions,
                new Border { Height = 1, Margin = new Thickness(0, 4), Background = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)) },
                advanced,
                new ScrollViewer { MaxHeight = 120, Content = Wrapped(InkSessionNames.Status, new Binding(nameof(vm.SessionsStatus))) },
            },
        };
        var panel = Ask(InkSessionNames.Panel, new ScrollViewer { Content = content },
            Btn(InkSessionNames.Close, "ink.sess.close", nameof(vm.SessionsCloseCommand)));
        ((Border)panel.Child!).MaxWidth = 860;
        panel.Bind(IsVisibleProperty, new Binding(nameof(vm.SessionsOpen)));
        yield return panel;

        var ask = Ask(InkSessionNames.Ask, Wrapped("InkSessionAskText", new Binding(nameof(vm.SessionsQuestion))),
            Btn(InkSessionNames.Yes, "ink.xchg.yes", nameof(vm.SessionsYesCommand)),
            Btn(InkSessionNames.No, "ink.xchg.no", nameof(vm.SessionsNoCommand)));
        ask.Bind(IsVisibleProperty, new Binding(nameof(vm.AskingSessions)));
        yield return ask;
    }

    /// <summary>進階錄音's open dialog for a WAV.</summary>
    private void SessionPickers(InkEditorViewModel vm)
    {
        vm.PickWave = async () =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
            var current = ViewContinuation.Capture(this, () => vm.Entry);
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = vm.Words("ink.sess.pick_wave"), AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("PCM WAV (*.wav)") { Patterns = ["*.wav"] }],
            });
            return current() && files.Count == 1 ? files[0].TryGetLocalPath() : null;
        };
    }
}
