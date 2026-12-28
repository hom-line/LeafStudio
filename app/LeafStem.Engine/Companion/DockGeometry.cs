namespace LeafStem.Engine.Companion;

// S6.82 (K2 A): from Leaf Stem v5.4.0 CompanionDockGeometry and SmartWorkspaceMatcher (CompanionWindowDockService.cs).
// Only arithmetic and folder names here: no window is moved by this file.

public enum DockSide
{
    Right,
    Left,
}

/// <summary>A rectangle in screen pixels.</summary>
public readonly record struct DockRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
    public bool IsValid => Width > 0 && Height > 0;
}

/// <summary>The invisible border Windows draws around a window (DWM), in pixels.</summary>
public readonly record struct FrameInsets(int Left, int Top, int Right, int Bottom);

/// <summary>Where the other program goes and where Leaf Studio goes.</summary>
public sealed record CompanionDockLayout(DockRect TargetRect, DockRect CompanionRect);

/// <summary>Leaf Studio beside another program: its share of the screen's work area (24% to 45%; never more than 48%, never less than
/// 420 pixels at 100%), the taskbar left out, the invisible frame made up for.</summary>
public static class CompanionDockGeometry
{
    public const double MinWidthRatio = 0.24;
    public const double MaxWidthRatio = 0.45;
    public const double HardMaxCompanionRatio = 0.48;
    public const int MinCompanionWidthPx = 420;
    public const double DefaultRatio = 0.30;

    public static CompanionDockLayout ComputeSideBySideLayout(DockRect monitorWorkArea, DockSide side, double companionWidthRatio = DefaultRatio,
        FrameInsets targetFrameInsets = default, FrameInsets companionFrameInsets = default, double dpiScale = 1.0)
    {
        double safeDpi = Math.Clamp(double.IsFinite(dpiScale) ? dpiScale : 1.0, 1.0, 2.5);
        double clampedRatio = Math.Clamp(double.IsFinite(companionWidthRatio) ? companionWidthRatio : DefaultRatio, MinWidthRatio, MaxWidthRatio);
        int hardMax = Math.Max(1, (int)Math.Round(monitorWorkArea.Width * HardMaxCompanionRatio));
        int dpiMin = (int)Math.Round(MinCompanionWidthPx * safeDpi);
        int byRatio = (int)Math.Round(monitorWorkArea.Width * clampedRatio);
        int companionW = Math.Clamp(Math.Max(dpiMin, byRatio), Math.Min(dpiMin, hardMax), hardMax);
        int targetW = Math.Max(1, monitorWorkArea.Width - companionW);

        DockRect target, companion;
        if (side == DockSide.Right)
        {
            target = new DockRect(monitorWorkArea.Left, monitorWorkArea.Top, targetW, monitorWorkArea.Height);
            companion = new DockRect(monitorWorkArea.Left + targetW, monitorWorkArea.Top, companionW, monitorWorkArea.Height);
        }
        else
        {
            companion = new DockRect(monitorWorkArea.Left, monitorWorkArea.Top, companionW, monitorWorkArea.Height);
            target = new DockRect(monitorWorkArea.Left + companionW, monitorWorkArea.Top, targetW, monitorWorkArea.Height);
        }
        return new CompanionDockLayout(Expand(target, targetFrameInsets), Expand(companion, companionFrameInsets));
    }

    /// <summary>Where Leaf Studio goes when the other program moved: beside it, inside the work area.</summary>
    public static DockRect ComputeMagneticFollowRect(DockRect targetVisibleRect, DockRect monitorWorkArea, DockSide side, int companionVisibleWidth,
        FrameInsets companionFrameInsets = default)
    {
        int width = Math.Clamp(companionVisibleWidth, Math.Min(MinCompanionWidthPx, monitorWorkArea.Width), Math.Max(1, monitorWorkArea.Width));
        int height = Math.Clamp(targetVisibleRect.Height, Math.Min(300, monitorWorkArea.Height), Math.Max(1, monitorWorkArea.Height));
        int top = Math.Clamp(targetVisibleRect.Top, monitorWorkArea.Top, Math.Max(monitorWorkArea.Top, monitorWorkArea.Bottom - height));
        int left = side == DockSide.Right ? targetVisibleRect.Right : targetVisibleRect.Left - width;
        left = Math.Clamp(left, monitorWorkArea.Left, Math.Max(monitorWorkArea.Left, monitorWorkArea.Right - width));
        return Expand(new DockRect(left, top, width, height), companionFrameInsets);
    }

    private static DockRect Expand(DockRect visible, FrameInsets insets) =>
        new(visible.Left - insets.Left, visible.Top - insets.Top, visible.Width + insets.Left + insets.Right, visible.Height + insets.Top + insets.Bottom);
}

/// <summary>A project's folder name from another program's window title ("main.py - MyProject - Visual Studio Code"), and the folder
/// of that name among the folders given. Only a suggestion: nothing is added to what an AI program may read (S6.82 6.3).</summary>
public static class SmartWorkspaceMatcher
{
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "Google", "Antigravity", "Cursor", "Claude", "ChatGPT", "Visual Studio Code", "VS Code", "PyCharm", "Windsurf", "Zed", "LM Studio",
        "Chrome", "Edge", "Firefox", "Untitled", "New Tab", "Leaf Studio",
    };

    private static readonly string[] Separators = [" / ", " — ", " – ", " - ", " | "];

    public static string? ExtractProjectNameFromWindowTitle(string? windowTitle)
    {
        if (string.IsNullOrWhiteSpace(windowTitle)) return null;
        string[] parts = windowTitle.Trim().Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;
        foreach (string part in parts)
        {
            if (part.Length < 2 || part.Length > 64 || Generic.Contains(part)) continue;
            if (part.Contains('.')) continue;          // a file's name ("app.py")
            if (part.Contains(' ') && parts.Length > 1) continue;
            if (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
            return part;
        }
        string first = parts[0];
        return !Generic.Contains(first) && first.Length <= 64 && first.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 ? first : null;
    }

    /// <summary>The first of <paramref name="folders"/> whose own name is the project's name; null when none is.</summary>
    public static string? ResolveMatchingWorkspacePath(string? windowTitle, IReadOnlyList<string>? folders)
    {
        string? name = ExtractProjectNameFromWindowTitle(windowTitle);
        if (name is null || folders is null) return null;
        foreach (string folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder)) continue;
            string own = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.Equals(own, name, StringComparison.OrdinalIgnoreCase) && Directory.Exists(folder)) return Path.GetFullPath(folder);
        }
        return null;
    }
}
