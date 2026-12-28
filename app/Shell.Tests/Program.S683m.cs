using System.Reflection;
using Avalonia.Controls;
using DuplexScanPDF.Shell.UI;
using LeafStem.UI.Workbench;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83m (the user 2026-12-26 「修 T763」): closing while the 工作台 is saving, and the 工作台 ends meanwhile.
/// Only the tests' own temp folders are written.</summary>
internal static partial class Program
{
    /// <summary>Holds a save as if it were still writing: the 工作台's write lock is taken and the tab says 存檔中.</summary>
    private static (SemaphoreSlim Lock, DocumentTab Tab) S683mHoldSave(S662Bench b)
    {
        var tab = S662Edit(b, "a.txt");
        S662Type(b, "x");
        var writing = (SemaphoreSlim)typeof(WorkbenchViewModel).GetField("_writing", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(b.W)!;
        writing.Wait();
        tab.Saving = true;
        return (writing, tab);
    }

    /// <summary>T818: MayLeave waits for a save that is still writing; when the 工作台 ends meanwhile (Leaf Studio closing)
    /// it says the window may close instead of failing with TaskCanceledException; closing the window then (what T763 met
    /// once in the full suite) throws nothing.</summary>
    private static void T818LeaveWhileSaving()
    {
        string root = NewDir("t818");
        File.WriteAllText(Path.Combine(root, "a.txt"), "abc\n");
        var b = S662Open(root);
        var (writing, tab) = S683mHoldSave(b);
        try
        {
            var leave = b.W.MayLeave();
            Pump(() => true);
            False(leave.IsCompleted, "it waits for the save");
            b.W.Dispose();
            Pump(() => leave.IsCompleted, 5);
            True(leave.IsCompletedSuccessfully, "no exception: " + leave.Status);
            True(leave.Result, "the 工作台 is gone: the window may close");
        }
        finally { tab.Saving = false; writing.Release(); Close(b.Window, b.Vm); }

        // the shell's own closing: the window is closed while it saves, then everything ends
        string root2 = NewDir("t818-shell");
        File.WriteAllText(Path.Combine(root2, "a.txt"), "abc\n");
        var b2 = S662Open(root2);
        var (writing2, tab2) = S683mHoldSave(b2);
        try
        {
            b2.Window.Close();
            Pump(() => true);
            True(b2.Window.IsVisible, "it waits for the save before closing");
            b2.Vm.Dispose();
            Pump(() => !b2.Window.IsVisible, 5);          // an exception from the closing would come out of here
        }
        finally { tab2.Saving = false; writing2.Release(); if (b2.Window.IsVisible) b2.Window.Close(); Pump(() => true); }
    }
}
