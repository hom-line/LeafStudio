// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Collections.Concurrent;

namespace LeafStem.Core.Security;

/// <summary>
/// Thrown when any component attempts to overwrite a registered read-only original source file.
/// </summary>
public sealed class SourceReadOnlyViolationException : InvalidOperationException
{
    public SourceReadOnlyViolationException(string attemptedPath)
        : base($"Write denied: '{attemptedPath}' is a protected read-only source file. Save to a separate target path or review queue instead.")
    {
        AttemptedPath = attemptedPath;
    }

    public string AttemptedPath { get; }
}

/// <summary>
/// Enforces Leaf Stem's "original source files are always read-only" invariant.
/// S6.60 (F3 A): writing is denied unless the target is really inside one of the folders given here (the program's own data and
/// temporary folders), and never to a registered source file, also there.
/// </summary>
public sealed class ReadOnlySourceGuard
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly ConcurrentDictionary<string, byte> _protectedPaths = new(PathComparer);
    private readonly string[] _writableFolders;

    public ReadOnlySourceGuard(params string[] writableFolders) =>
        _writableFolders = [.. writableFolders.Select(f => StemFiles.Given(f, nameof(writableFolders)))];

    /// <summary>
    /// Registers an original source file path as strictly read-only.
    /// </summary>
    public string RegisterProtectedSource(string sourcePath)
    {
        string normalized = NormalizePath(sourcePath);
        _protectedPaths[normalized] = 0;
        return normalized;
    }

    /// <summary>
    /// Returns true if the given path resolves to a protected original source file.
    /// </summary>
    public bool IsProtected(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return _protectedPaths.ContainsKey(NormalizePath(path));
    }

    /// <summary>
    /// Verifies that writing to <paramref name="targetPath"/> will not overwrite any protected source file.
    /// Throws <see cref="SourceReadOnlyViolationException"/> if violated.
    /// </summary>
    public void EnsureWriteAllowed(string targetPath)
    {
        string normalized = NormalizePath(targetPath);
        if (_protectedPaths.ContainsKey(normalized) || !_writableFolders.Any(f => IsReallyInside(normalized, f)))
        {
            throw new SourceReadOnlyViolationException(normalized);
        }
    }

    private static bool IsReallyInside(string path, string folder)
    {
        try { return StemFiles.Inside(path, folder) && StemFiles.ReallyInside(path, folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public IReadOnlyCollection<string> ProtectedPaths => _protectedPaths.Keys.ToArray();

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("File path must not be empty.", nameof(path));
        }

        return Path.GetFullPath(path.Trim())
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
