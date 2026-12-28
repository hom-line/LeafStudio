using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Restore;

public sealed partial class RestorePage
{
    public static partial class Names
    {
        public const string RemoveRegion = "RestoreRemoveRegion", UndoRemoval = "RestoreUndoRemoval", RedoRemoval = "RestoreRedoRemoval";
        public const string RegionEditor = "RestoreRegionEditor", Pending = "RestorePending", RetouchIcon = "RestoreRetouchIcon";
        public const string ApplyRemoval = "RestoreApplyRemoval", DeleteRegion = "RestoreDeleteRegion", ClearPending = "RestoreClearPending";
        public const string ClearApplied = "RestoreClearApplied", Saved = "RestoreSaved";
        public const string Confirmation = "RestoreConfirmation", Keep = "RestoreKeep", Confirm = "RestoreConfirm";
        public const string StatusText = "RestoreStatusText";
    }

    private RestoreRegionEditor _regionEditor = null!;
    private LeafButton _remove = null!, _undo = null!, _redo = null!;
    private LeafButton _apply = null!, _deleteRegion = null!, _clearPending = null!, _clearApplied = null!;
    private ListBox _pending = null!, _saved = null!;
    private Control _retouchDetails = null!;
    private RestoreDoc? _regionDoc;
    private bool _selectionTool, _reopenRetouch;
    private IPointer? _cornerPointer;
    private RepairRect[] _listedRegions = [];
    private IReadOnlyList<string>? _listedFiles;
    internal Window? ActiveConfirmation { get; private set; }
    internal Button CancelButton => _cancel;

    private Control RetouchTools()
    {
        _remove = Action(Names.RemoveRegion, "restore.retouch.remove", "delete-box", LeafButtonKind.Icon, () =>
        {
            if (!_vm.CheckRegionTool()) return Task.CompletedTask;
            _vm.CloseBackgroundEdit();
            if (_vm.View != RestoreViewKind.Result) _vm.SetView(RestoreViewKind.Result);
            _selectionTool = !_selectionTool || !_regionEditor.IsVisible;
            if (_selectionTool)
            {
                _rail.Select(Names.RailRetouch);
                if (_rail.ExpandedIndex != Names.RailRetouch) _rail.Expand(Names.RailRetouch);
            }
            else _regionEditor.Abandon();
            RefreshRetouch();
            if (_selectionTool) _regionEditor.Focus(NavigationMethod.Tab);
            return Task.CompletedTask;
        });
        _undo = Action(Names.UndoRemoval, "restore.retouch.undo", "undo", LeafButtonKind.Icon, _vm.UndoRemoval);
        _redo = Action(Names.RedoRemoval, "restore.retouch.redo", "redo", LeafButtonKind.Icon, _vm.RedoRemoval);
        _remove.TabIndex = 20;
        _undo.TabIndex = 21;
        _redo.TabIndex = 22;
        var tools = new WrapPanel { ItemSpacing = 4, Children = { _remove, _undo, _redo } };
        AddExtractTool(tools);
        AddBackgroundTools(tools);
        return tools;
    }

    private RestoreRegionEditor CreateRegionEditor()
    {
        _regionEditor = new RestoreRegionEditor(_vm, _result, _t) { Name = Names.RegionEditor, TabIndex = 40 };
        AutomationProperties.SetName(_regionEditor, _t("restore.retouch.canvas"));
        return _regionEditor;
    }

    private void AddRetouchDetails(Grid body)
    {
        var keys = new (string Name, string Key, Func<Task> Run)[]
        {
            (Names.ApplyRemoval, "apply", _vm.ApplyRemoval),
            (Names.DeleteRegion, "delete", () => { DeletePending(); return Task.CompletedTask; }),
            (Names.ClearPending, "clearPending", () => { _vm.ClearPending(); return Task.CompletedTask; }),
            (Names.ClearApplied, "clearApplied", _vm.ClearApplied),
        };
        var buttons = new WrapPanel { ItemSpacing = 6, LineSpacing = 4 };
        for (int i = 0; i < keys.Length; i++)
        {
            var (name, key, run) = keys[i];
            var button = new LeafButton(i == 0 ? LeafButtonKind.Primary : LeafButtonKind.Secondary,
                _t("restore.retouch." + key), prefs: Prefs, english: English) { Name = name, TabIndex = 61 + i };
            button.Click += async (_, _) => await run();
            buttons.Children.Add(button);
        }
        (_apply, _deleteRegion, _clearPending, _clearApplied) = ((LeafButton)buttons.Children[0], (LeafButton)buttons.Children[1],
            (LeafButton)buttons.Children[2], (LeafButton)buttons.Children[3]);

        _pending = new ListBox { Name = Names.Pending, TabIndex = 60, MaxHeight = 80 };
        AutomationProperties.SetName(_pending, _t("restore.retouch.pending"));
        _pending.SelectionChanged += (_, _) =>
        {
            _regionEditor.Highlighted = _pending.SelectedIndex;
            _regionEditor.InvalidateVisual();
            _deleteRegion.IsEnabled = !_vm.Busy && _pending.SelectedIndex >= 0;
        };
        _pending.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Delete) return;
            DeletePending();
            e.Handled = true;
        };
        _retouchDetails = new StackPanel { Spacing = 5, Margin = new Thickness(0, 8, 0, 0), Children = { _pending, buttons } };
        Grid.SetRow(_retouchDetails, 2);
        Grid.SetColumnSpan(_retouchDetails, 2);
        body.Children.Add(_retouchDetails);

        _saved = new ListBox { Name = Names.Saved, TabIndex = 81, MaxHeight = 82, IsVisible = false };
        AutomationProperties.SetName(_saved, _t("restore.retouch.saved"));
        int position = body.Children.IndexOf(_status);
        body.Children.RemoveAt(position);
        var savedPanel = new StackPanel { Name = Names.Status, Children = { _status, _saved } };
        Grid.SetRow(savedPanel, 4);
        Grid.SetColumnSpan(savedPanel, 2);
        body.Children.Insert(position, savedPanel);

        AutomationProperties.SetName(_cancel, _t("restore.retouch.cancel"));
        AutomationProperties.SetName(savedPanel, _t("restore.retouch.status"));
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _rail.ExpandedChanged += RefreshRetouch;
        AddHandler(KeyDownEvent, OnRestoreKey, RoutingStrategies.Tunnel);
        _editor.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (e.Pointer.Captured != _editor || !e.GetCurrentPoint(_editor).Properties.IsLeftButtonPressed)
                e.Handled = true;
            else _cornerPointer = e.Pointer;
        }, RoutingStrategies.Tunnel);
    }

    private void ResetRegionEditor()
    {
        _regionDoc = _vm.SelectedDoc;
        _selectionTool = false;
        _regionEditor.ResetGesture();
    }

    private void RefreshRetouch()
    {
        var doc = _vm.SelectedDoc;
        var pending = doc?.Retouch.Pending ?? [];
        bool result = doc?.UpToDate == true && _vm.View == RestoreViewKind.Result;
        _regionEditor.IsVisible = _result.Source is not null && result && (_selectionTool || pending.Count > 0);
        _regionEditor.IsHitTestVisible = _selectionTool;
        _regionEditor.Focusable = _selectionTool;
        _regionEditor.IsTabStop = _selectionTool;
        _regionEditor.InvalidateVisual();
        AutomationProperties.SetItemStatus(_remove, _selectionTool ? _t("restore.retouch.on") : "");
        _undo.IsEnabled = !_vm.Busy && doc?.Retouch.CanUndo == true;
        _redo.IsEnabled = !_vm.Busy && doc?.Retouch.CanRedo == true;
        _retouchDetails.IsVisible = !_vm.BackgroundVisible && (_rail.ExpandedIndex == Names.RailRetouch || _reopenRetouch);
        if (!_listedRegions.SequenceEqual(pending))
        {
            int previous = _pending.SelectedIndex;
            _listedRegions = pending.ToArray();
            // Reuse existing containers so removing one entry retains a focusable row.
            while (_pending.Items.Count > pending.Count) _pending.Items.RemoveAt(_pending.Items.Count - 1);
            for (int i = 0; i < pending.Count; i++)
            {
                var r = pending[i];
                string label = string.Format(CultureInfo.InvariantCulture, _t("restore.retouch.region"), i + 1, r.X, r.Y, r.Width, r.Height);
                var item = i < _pending.Items.Count ? (ListBoxItem)_pending.Items[i]! : new ListBoxItem();
                item.Content = label;
                AutomationProperties.SetName(item, label);
                if (i == _pending.Items.Count) _pending.Items.Add(item);
            }
            if (pending.Count > 0) _pending.SelectedIndex = Math.Clamp(previous, 0, pending.Count - 1);
        }
        _pending.IsVisible = pending.Count != 0;
        _apply.IsEnabled = _clearPending.IsEnabled = !_vm.Busy && pending.Count > 0;
        _deleteRegion.IsEnabled = _apply.IsEnabled && _pending.SelectedIndex >= 0;
        _clearApplied.IsEnabled = !_vm.Busy && doc?.Retouch.HasHistory == true;
        if (!ReferenceEquals(_listedFiles, _vm.ExportedFiles))
        {
            _listedFiles = _vm.ExportedFiles;
            _saved.ItemsSource = _listedFiles.Select((path, i) =>
            {
                string filename = Path.GetFileName(path);
                var item = new ListBoxItem { Content = filename };
                AutomationProperties.SetName(item, string.Format(CultureInfo.InvariantCulture,
                    _t("restore.retouch.savedItem"), i + 1, _listedFiles.Count, filename));
                return item;
            }).ToArray();
        }
        _saved.IsVisible = _vm.ExportInterruption is not null && _listedFiles?.Count > 0;
    }

    private void DeletePending()
    {
        int index = _pending.SelectedIndex;
        if (index < 0 || _vm.Busy) return;
        _vm.RemoveRegion(index);
        if (_pending.Items.Count == 0) FocusRegionCanvas();
        else if (_pending.SelectedItem is ListBoxItem item) item.Focus(NavigationMethod.Tab);
    }

    private void FocusRegionCanvas()
    {
        if (_vm.View == RestoreViewKind.Result && _result.Source is not null)
        {
            _selectionTool = true;
            RefreshRetouch();
            _regionEditor.Focus(NavigationMethod.Tab);
        }
        else _remove.Focus(NavigationMethod.Tab);
    }

    private void OnRestoreKey(object? sender, KeyEventArgs e)
    {
        if (BackgroundKey(e))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (_recognitionLanguage?.IsDropDownOpen == true) return;
            bool restoreRecognitionFocus = _vm.RecognitionActive && IsRecognitionFocused;
            if (_vm.CancelCurrent())
            {
                if (restoreRecognitionFocus) FocusRecognitionTrigger();
            }
            else if (_vm.CloseBackgroundEdit()) _bgOpen.Focus(NavigationMethod.Tab);
            else if (_regionEditor.Abandon()) { }
            else if (_vm.SelectedDoc?.Retouch.Pending.Count > 0)
            {
                bool fromPending = _pending.IsKeyboardFocusWithin;
                _vm.ClearPending();
                if (fromPending) FocusRegionCanvas();
            }
            else if (CloseTextPane()) { }
            else if (_rail.ExpandedIndex >= 0)
            {
                _rail.Collapse();
                _rail.Focus(NavigationMethod.Tab);
            }
            else return;
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && _vm.View == RestoreViewKind.Frame && _vm.SelectedDoc is { } doc &&
                 (_list.IsKeyboardFocusWithin || _viewButtons[RestoreViewKind.Frame].IsKeyboardFocusWithin))
        {
            _vm.Delete(doc);
            e.Handled = true;
        }
    }

    private async Task<bool> ConfirmChange(RestoreConfirmation change)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        var focused = owner.FocusManager?.GetFocusedElement() as Control;
        if (change.Kind == RestoreConfirmationKind.Geometry && _cornerPointer?.Captured == _editor)
            _cornerPointer.Capture(null);
        _cornerPointer = null;
        string key = "restore.retouch." + change.Kind.ToString().ToLowerInvariant();
        string title = _t(key + ".title");
        string question = string.Format(CultureInfo.InvariantCulture, _t(key + ".question"), change.Document);
        if (change.Kind == RestoreConfirmationKind.Delete && change.HasHistory)
            question += " " + _t("restore.retouch.delete.history");
        var dialog = new Window
        {
            Name = Names.Confirmation, Title = title, Width = 440, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        AutomationProperties.SetName(dialog, title);
        dialog[!Window.BackgroundProperty] = Leaf.Res("Page");
        var keep = new LeafButton(LeafButtonKind.Secondary, _t(key + ".keep"), prefs: Prefs, english: English)
        {
            Name = Names.Keep, IsDefault = true, IsCancel = true,
        };
        var yes = new LeafButton(LeafButtonKind.Primary, _t(key + ".yes"), prefs: Prefs, english: English) { Name = Names.Confirm };
        keep.Click += (_, _) => dialog.Close(false);
        yes.Click += (_, _) => dialog.Close(true);
        dialog.Opened += (_, _) => keep.Focus(NavigationMethod.Tab);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 16,
            Children =
            {
                Leaf.Text(question),
                new WrapPanel { ItemSpacing = 8, LineSpacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Children = { keep, yes } },
            },
        };
        ActiveConfirmation = dialog;
        try { return await dialog.ShowDialog<bool>(owner); }
        finally
        {
            ActiveConfirmation = null;
            if (focused is not null)
                Dispatcher.UIThread.Post(() => { if (focused.IsEffectivelyVisible) focused.Focus(NavigationMethod.Tab); });
        }
    }
}

/// <summary>Send one name change with the actual message to the UI Automation live region.</summary>
internal sealed class RestoreStatusRegion : TextBlock
{
    private StatusPeer? _peer;
    protected override AutomationPeer OnCreateAutomationPeer() => _peer = new(this);

    public void Show(string message, bool announceRepeat)
    {
        if (Text == message)
        {
            // Avalonia 12.1.4 exposes LiveSetting but no live-region event. Send a single
            // Name change with an empty previous value for a distinct occurrence of the same status.
            if (announceRepeat) _peer?.Announce("", message);
            return;
        }
        string before = Text ?? "";
        Text = message;
        _peer?.Announce(before, message);
    }

    private sealed class StatusPeer(RestoreStatusRegion owner) : ControlAutomationPeer(owner)
    {
        protected override string GetNameCore() => owner.Text ?? "";
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
        public void Announce(string before, string message) =>
            RaisePropertyChangedEvent(AutomationElementIdentifiers.NameProperty, before, message);
    }
}
