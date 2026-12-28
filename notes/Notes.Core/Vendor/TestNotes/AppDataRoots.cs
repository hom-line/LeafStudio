namespace TestNotes.DocumentCore;

/// <summary>
/// R5-K: the one place that decides the roaming and local application-data roots.
/// For automated tests only, <c>TESTNOTES_TEST_PROFILE</c> (a fully qualified path to an
/// existing folder) moves them to &lt;value&gt;\roaming and &lt;value&gt;\local. Unset or invalid,
/// both are exactly <see cref="Environment.GetFolderPath(Environment.SpecialFolder)"/> as before.
/// Decided once per process, so a process never writes to two places.
/// </summary>
public static class AppDataRoots
{
    public const string TestProfileVariable = "TESTNOTES_TEST_PROFILE";

    private static readonly Lazy<string?> Profile =
        new(() => ResolveTestProfile(Environment.GetEnvironmentVariable(TestProfileVariable)));

    /// <summary>The active test profile folder, or null for normal use.</summary>
    public static string? TestProfile => Profile.Value;

    public static string Roaming => TestProfile is { } profile
        ? RoamingFor(profile) : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public static string Local => TestProfile is { } profile
        ? LocalFor(profile) : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string RoamingFor(string profile) => Path.Combine(profile, "roaming");
    public static string LocalFor(string profile) => Path.Combine(profile, "local");

    /// <summary>The normalized folder when <paramref name="value"/> is a fully qualified path to an existing folder; otherwise null.</summary>
    public static string? ResolveTestProfile(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value)) return null;
        try
        {
            string full = Path.GetFullPath(value).TrimEnd('\\', '/');
            if (full.Length == 0 || Path.GetPathRoot(full) is { } root && root.TrimEnd('\\', '/') == full) return null;
            return Directory.Exists(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
