namespace LeafStem.Engine.Python;

public sealed partial class PythonEnvironmentDiscoveryService
{
    /// <summary>S6.79 (codex679 #17): a shared folder of another computer (\\server\share, a network drive): not looked at, so that finding
    /// the Pythons never goes to the network.</summary>
    internal static bool Remote(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) return true;
        try { return Path.GetPathRoot(path) is { Length: >= 2 } root && root[1] == ':' && new DriveInfo(root[..2]).DriveType is DriveType.Network or DriveType.NoRootDirectory; }
        catch (Exception e) when (e is ArgumentException or IOException) { return true; }
    }
}
