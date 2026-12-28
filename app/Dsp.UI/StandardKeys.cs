using Avalonia.Input;

namespace DuplexScanPDF.Shell.UI;

/// <summary>S6.83g (G3 A): the keys that do the same on every page.</summary>
public enum StandardKey { SelectAll, Copy, Cut, Paste, Undo, Redo, Delete, Rename, Refresh, Find, Close, Cancel }

/// <summary>S6.83g (G3 A): a page that does the <see cref="StandardKey"/>s it can itself (the shell says so for the others).</summary>
public interface IStandardKeys
{
    bool Can(StandardKey key);

    /// <summary>Does it; what to say in the line that fades away (null: nothing).</summary>
    string? Press(StandardKey key);
}

public static class StandardKeys
{
    /// <summary>The keys as written in the 快捷鍵 list.</summary>
    public static readonly IReadOnlyList<(StandardKey Key, string Keys)> All =
    [
        (StandardKey.SelectAll, "Ctrl+A"), (StandardKey.Copy, "Ctrl+C"), (StandardKey.Cut, "Ctrl+X"), (StandardKey.Paste, "Ctrl+V"),
        (StandardKey.Undo, "Ctrl+Z"), (StandardKey.Redo, "Ctrl+Y"), (StandardKey.Delete, "Del"), (StandardKey.Rename, "F2"),
        (StandardKey.Refresh, "F5"), (StandardKey.Find, "Ctrl+F"), (StandardKey.Close, "Ctrl+W"), (StandardKey.Cancel, "Esc"),
    ];

    /// <summary>The standard key pressed (null: another one), only with exactly these modifiers.</summary>
    public static StandardKey? Of(Key key, KeyModifiers with) => (key, with) switch
    {
        (Key.A, KeyModifiers.Control) => StandardKey.SelectAll,
        (Key.C, KeyModifiers.Control) => StandardKey.Copy,
        (Key.X, KeyModifiers.Control) => StandardKey.Cut,
        (Key.V, KeyModifiers.Control) => StandardKey.Paste,
        (Key.Z, KeyModifiers.Control) => StandardKey.Undo,
        (Key.Y, KeyModifiers.Control) => StandardKey.Redo,
        (Key.Delete, KeyModifiers.None) => StandardKey.Delete,
        (Key.F2, KeyModifiers.None) => StandardKey.Rename,
        (Key.F5, KeyModifiers.None) => StandardKey.Refresh,
        (Key.F, KeyModifiers.Control) => StandardKey.Find,
        (Key.W, KeyModifiers.Control) => StandardKey.Close,
        (Key.Escape, KeyModifiers.None) => StandardKey.Cancel,
        _ => null,
    };

    public static string Label(StandardKey key) => All.First(k => k.Key == key).Keys;

    /// <summary>The text key of what it does ("keys.copy"…).</summary>
    public static string TextKey(StandardKey key) => "keys." + key.ToString().ToLowerInvariant();
}
