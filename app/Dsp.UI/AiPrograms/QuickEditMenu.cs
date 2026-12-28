using Microsoft.Win32;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

internal enum QuickEditState { Off, On, Outdated, Foreign, Failed }

/// <summary>S6.82b (K7 A, E3 A): "用 Leaf Studio 快速編輯" in the right-click menu of every file, for this Windows account only
/// (HKCU\Software\Classes\*\shell\LeafStudio.QuickEdit; no administrator). Leaf's key carries a mark of its own: a key of that
/// name without it is somebody else's and is never changed or removed. Tests give another place under HKCU.</summary>
internal sealed class QuickEditMenu(string leafExe, string keyPath = QuickEditMenu.RealKey)
{
    public const string RealKey = @"Software\Classes\*\shell\LeafStudio.QuickEdit";
    public const string Mark = "LeafStudio.QuickEdit";

    public string KeyPath => keyPath;

    /// <summary>What the menu item runs: Leaf Studio with the file.</summary>
    public string Command => "\"" + leafExe + "\" --quick-edit \"%1\"";

    public QuickEditState State()
    {
        if (!OperatingSystem.IsWindows()) return QuickEditState.Failed;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath);
            if (key is null) return QuickEditState.Off;
            if (key.GetValue(Mark) is not string) return QuickEditState.Foreign;
            using var command = key.OpenSubKey("command");
            return string.Equals(command?.GetValue(null) as string, Command, StringComparison.OrdinalIgnoreCase) ? QuickEditState.On : QuickEditState.Outdated;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return QuickEditState.Failed;
        }
    }

    /// <summary>Adds (or points again at this Leaf Studio.exe) the menu item; false when the key is somebody else's or cannot be written.</summary>
    public bool Add(string text)
    {
        if (!OperatingSystem.IsWindows() || State() is QuickEditState.Foreign or QuickEditState.Failed) return false;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(keyPath, writable: true);
            key.SetValue(null, text, RegistryValueKind.String);
            key.SetValue("Icon", "\"" + leafExe + "\",0", RegistryValueKind.String);
            key.SetValue(Mark, "1", RegistryValueKind.String);
            using var command = key.CreateSubKey("command", writable: true);
            command.SetValue(null, Command, RegistryValueKind.String);
            return State() == QuickEditState.On;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>Removes Leaf's whole key (nothing else); false when it is somebody else's or cannot be removed.</summary>
    public bool Remove()
    {
        var state = State();
        if (state == QuickEditState.Off) return true;
        if (!OperatingSystem.IsWindows() || state is QuickEditState.Foreign or QuickEditState.Failed) return false;
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
            return State() == QuickEditState.Off;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            return false;
        }
    }
}
