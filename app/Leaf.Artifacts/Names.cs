using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Leaf.Contracts;

namespace Leaf.Artifacts;

/// <summary>Checks for file names, paths inside a project folder, media types and file signatures (Z6 A).</summary>
internal static partial class Names
{
    public const int MaxFileName = 200;
    public const int MaxRelative = 1024;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    [GeneratedRegex("^[a-z0-9][a-z0-9.+-]{0,63}/[a-z0-9][a-z0-9.+-]{0,63}$")]
    private static partial Regex MediaTypePattern();

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,128}$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex ShaPattern();

    [GeneratedRegex("^[0-9a-f]{32}\\.part$")]
    private static partial Regex StagingPattern();

    public static bool IsMediaType(string? value) => value is not null && MediaTypePattern().IsMatch(value);

    public static bool IsKey(string? value) => value is not null && KeyPattern().IsMatch(value);

    public static bool IsSha(string? value) => value is not null && ShaPattern().IsMatch(value);

    /// <summary>A staging file name Leaf made: 32 hex digits and ".part".</summary>
    public static bool IsStagingName(string? value) => value is not null && StagingPattern().IsMatch(value);

    /// <summary>One file name: not empty, no spaces at either end, at most 200 characters, none of Windows' invalid
    /// characters, not ending with a dot, not "." or "..", not a device name such as CON or LPT1.</summary>
    public static bool IsFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxFileName || name != name.Trim()) return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || name is "." or "..") return false;
        int dot = name.IndexOf('.');
        return !Reserved.Contains(dot < 0 ? name : name[..dot]);
    }

    /// <summary>A path inside a project folder, as "a\b\c": relative, no drive, no "..", every part a valid
    /// <see cref="IsFileName"/>.</summary>
    public static Result<string> Relative(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > MaxRelative || Path.IsPathRooted(path) || path.Contains(':'))
            return Result<string>.Fail(LeafErrors.SourceOutsideRoot, "path");
        var parts = path.Split('\\', '/');
        if (parts.Any(p => !IsFileName(p))) return Result<string>.Fail(LeafErrors.SourceOutsideRoot, "path");
        return Result<string>.Success(string.Join('\\', parts));
    }

    /// <summary>The full path of <paramref name="relative"/> under <paramref name="root"/>, when it stays inside it and
    /// no folder between them (nor the target itself) is a symbolic link or junction.</summary>
    public static Result<string> Inside(string root, string relative)
    {
        string full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            return Result<string>.Fail(LeafErrors.SourceOutsideRoot, "outside");
        for (string? at = full; at is not null && at.Length > root.TrimEnd('\\').Length; at = Path.GetDirectoryName(at))
        {
            if (!File.Exists(at) && !Directory.Exists(at)) continue;
            if ((File.GetAttributes(at) & FileAttributes.ReparsePoint) != 0)
                return Result<string>.Fail(LeafErrors.RootReparsePoint, at == full ? "target" : "folder_between");
        }
        return Result<string>.Success(full);
    }

    private static readonly Dictionary<string, string> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf", [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".zip"] = "application/zip",
    };

    private static readonly Dictionary<string, byte[]> Signatures = new(StringComparer.Ordinal)
    {
        ["application/pdf"] = "%PDF-"u8.ToArray(),
        ["image/png"] = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A],
        ["image/jpeg"] = [0xFF, 0xD8, 0xFF],
        ["application/zip"] = [0x50, 0x4B, 0x03, 0x04],
    };

    /// <summary>Z6 A: only the file's first bytes. A known extension must match the media type, and a known media type
    /// must have its signature. Anything else is checked only by its hash and size.</summary>
    public static Failure? Sniff(string mediaType, string fileName, string path)
    {
        if (ByExtension.TryGetValue(Path.GetExtension(fileName), out var expected) && expected != mediaType)
            return new Failure(LeafErrors.ArtifactFormat, "extension");
        if (!Signatures.TryGetValue(mediaType, out var signature)) return null;
        var head = new byte[signature.Length];
        int read;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) read = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return read == signature.Length && head.AsSpan().SequenceEqual(signature) ? null : new Failure(LeafErrors.ArtifactFormat, "signature");
    }

    /// <summary>SHA-256 (lower-case hex) and length of a file, opened for reading only.</summary>
    public static (string Sha, long Length) HashFile(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 16];
        long length = 0;
        int n;
        while ((n = fs.Read(buffer, 0, buffer.Length)) > 0)
        {
            hash.AppendData(buffer, 0, n);
            length += n;
        }
        return (Convert.ToHexStringLower(hash.GetHashAndReset()), length);
    }
}
