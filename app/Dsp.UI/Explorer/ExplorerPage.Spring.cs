using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>V1.0.0 X3 (spec _handoff/V100_X3X4_SPEC_zh_TW.md, the user 2026-12-29 「全部 A」): a drag held over a folder it can
/// go into opens that folder, so the drag goes on inside it. 700 ms (X3-1 A); every place a drag can be dropped on: the list's
/// folders and cards, the address's folders and the left pane's (X3-2 A); only a drag inside Leaf Studio, not one from Windows
/// (X3-3 A); the folder flashes before it opens (X3-4 A). Opening is not a drop: nothing is moved.</summary>
public sealed partial class ExplorerPage
{
    internal static readonly TimeSpan SpringDelay = TimeSpan.FromMilliseconds(700);          // X3-1 A
    internal static readonly TimeSpan SpringFlash = TimeSpan.FromMilliseconds(150);          // X3-4 A

    private DispatcherTimer? _spring;
    private (Control Target, string Folder)? _springOn;
    private bool _springFlashing;
    private IPointer? _dragPointer;
    private Control? _dragList;

    /// <summary>The drag is over <paramref name="target"/> (the folder <paramref name="folder"/>): the wait starts when it is a
    /// new folder that can take the drop, and ends when it is none.</summary>
    private void Spring(Control? target, string? folder, bool can)
    {
        if (target is null || folder is null || !can || string.Equals(folder, _vm.Folder, StringComparison.OrdinalIgnoreCase))
        {
            StopSpring();
            return;
        }
        if (_springOn is { } on && ReferenceEquals(on.Target, target)) return;
        StopSpring();
        _springOn = (target, folder);
        _spring = new DispatcherTimer { Interval = SpringDelay };
        _spring.Tick += (_, _) => SpringStep();
        _spring.Start();
    }

    private void StopSpring()
    {
        _spring?.Stop();
        _spring = null;
        _springOn = null;
        _springFlashing = false;
    }

    /// <summary>First the flash (the folder in the strong colour), then the folder opens.</summary>
    private void SpringStep()
    {
        if (_springOn is not { } on || !_dragging || _press is null) { StopSpring(); return; }
        if (!_springFlashing)
        {
            _springFlashing = true;
            if (_spring is { } t) t.Interval = SpringFlash;
            if ((this.FindResource(LeafColors.Key("Accent")) as IBrush ?? Brushes.SteelBlue) is { } strong)
                switch (on.Target)
                {
                    case Panel p: p.Background = strong; break;
                    case Border b: b.Background = strong; break;
                    case TemplatedControl c: c.Background = strong; break;
                }
            return;
        }
        StopSpring();
        Light(null);          // the light (and the flash) go with the folder that was lit
        // the row the pointer was pressed on goes away with the old list: the list itself keeps the pointer, so the drag goes on
        if (_dragPointer is { } pointer && _dragList is { } list) pointer.Capture(list);
        _ = _vm.Go(on.Folder);
    }

    /// <summary>Tests: a drag held over <paramref name="target"/>, as <see cref="DragOver"/> has it; returns the words shown.</summary>
    internal string? SpringOverForTest(IReadOnlyList<ExplorerItem> items, Control target, bool ctrl)
    {
        string? words = DragOverForTest(items, target, ctrl);
        string? folder = DropFolder(target);
        Spring(target, folder, folder is not null && CanDropOn(items, folder, ctrl || items.Any(i =>
            !string.Equals(Path.GetPathRoot(i.FullPath), Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase))));
        return words;
    }

    /// <summary>Tests: the folder that opens when the wait is over (null: none is waited for).</summary>
    internal string? SpringPending => _springOn?.Folder;

    internal TimeSpan? SpringInterval => _spring?.Interval;

    /// <summary>Tests: the wait is over now (the flash, then the opening), with no real waiting.</summary>
    internal void SpringElapseForTest()
    {
        if (_springOn is null) return;
        if (!_springFlashing) SpringStep();
        SpringStep();
    }
}
