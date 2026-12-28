using System.IO;

namespace TestNotes.DocumentCore;

/// <summary>
/// Non-destructive, operator-confirmed exchange of immutable .tnpack versions.
/// No live .tnote/recording mutation, version selection or automatic conflict merge.
/// A crash between two folder copies can leave a partial exchange; rerunning is idempotent.
/// </summary>
public static class OfflineSnapshotExchange
{
    private const int MaxVersionsPerSide = 32;
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase; // Windows destinations

    public sealed class Plan
    {
        public required Guid DocumentId { get; init; }
        public required string LeftRoot { get; init; }
        public required string RightRoot { get; init; }
        public required string[] OnlyOnLeft { get; init; }
        public required string[] OnlyOnRight { get; init; }
        public required string[] OnBoth { get; init; }
        public int ToLeft => OnlyOnRight.Length;
        public int ToRight => OnlyOnLeft.Length;
        public int ConflictingVersions => OnlyOnLeft.Length > 0 && OnlyOnRight.Length > 0 ? 1 : 0;
    }

    public sealed class Result
    {
        public required int CopiedToLeft { get; init; }
        public required int CopiedToRight { get; init; }
        public required Plan FinalPlan { get; init; }
    }

    private static string CanonicalRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Folder path required.");
        var absolute = Path.GetFullPath(path);
        if (Paths.Equals(absolute, Path.GetPathRoot(absolute) ?? string.Empty))
            throw new InvalidDataException("Volume root cannot be a snapshot store.");
        var full = absolute.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        // Reject symbolic links/junctions in every existing parent (not just the final folder).
        for (DirectoryInfo? d = new DirectoryInfo(full); d is not null; d = d.Parent)
        {
            if (d.Exists && (d.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Snapshot path contains reparse-point directory.");
        }
        return full;
    }

    private static void ValidateDistinct(string left, string right)
    {
        if (Paths.Equals(left, right) ||
            left.StartsWith(right + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            right.StartsWith(left + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Snapshot roots must be distinct and non-nested.");
    }

    private static string[] Hashes(string root, Guid id)
    {
        string folder = Path.Combine(root, id.ToString("N"));
        if (Directory.Exists(folder))
        {
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Reparse-point snapshot document folder.");
            // Limit work before the expensive package validation loop.
            if (Directory.EnumerateFiles(folder, "*.tnpack", SearchOption.TopDirectoryOnly).Take(MaxVersionsPerSide + 1).Count() > MaxVersionsPerSide)
                throw new InvalidDataException("Too many snapshot versions for this exchange.");
        }
        return PortableNotebookPackage.ListVerifiedSnapshots(root, id)
            .Select(x => x.PackageSha256).OrderBy(x => x, StringComparer.Ordinal).ToArray();
    }

    public static Plan Preview(string leftStore, string rightStore, Guid documentId)
    {
        if (documentId == Guid.Empty) throw new ArgumentException("DocumentId required.");
        string left = CanonicalRoot(leftStore), right = CanonicalRoot(rightStore);
        ValidateDistinct(left, right);
        string[] l = Hashes(left, documentId), r = Hashes(right, documentId);
        var ls = l.ToHashSet(StringComparer.Ordinal);
        var rs = r.ToHashSet(StringComparer.Ordinal);
        return new Plan {
            DocumentId = documentId, LeftRoot = left, RightRoot = right,
            OnlyOnLeft = l.Where(h => !rs.Contains(h)).ToArray(),
            OnlyOnRight = r.Where(h => !ls.Contains(h)).ToArray(),
            OnBoth = l.Where(rs.Contains).ToArray()
        };
    }

    private static bool SameContents(Plan a, Plan b) =>
        a.DocumentId == b.DocumentId && Paths.Equals(a.LeftRoot, b.LeftRoot) &&
        Paths.Equals(a.RightRoot, b.RightRoot) &&
        a.OnlyOnLeft.SequenceEqual(b.OnlyOnLeft, StringComparer.Ordinal) &&
        a.OnlyOnRight.SequenceEqual(b.OnlyOnRight, StringComparer.Ordinal) &&
        a.OnBoth.SequenceEqual(b.OnBoth, StringComparer.Ordinal);

    private static void TransferOne(string rootSource, string rootDest, Guid id, string hash)
    {
        string source = Path.Combine(rootSource, id.ToString("N"), hash + ".tnpack");
        // Validates the nested note, the optional WAV/JSON pairs and original SHA.
        var check = PortableNotebookPackage.Inspect(source);
        if (check.Manifest.DocumentId != id || check.PackageSha256 != hash)
            throw new InvalidDataException("Snapshot changed or has mismatched identity.");
        _ = PortableNotebookPackage.PublishImmutableSnapshot(source, rootDest);
    }

    public static Result Apply(Plan approvedPlan, bool explicitlyConfirmed)
    {
        ArgumentNullException.ThrowIfNull(approvedPlan);
        if (!explicitlyConfirmed) throw new InvalidOperationException("Operator confirmation required.");
        // Never trust a plan that could have been manufactured by the caller.
        var current = Preview(approvedPlan.LeftRoot, approvedPlan.RightRoot, approvedPlan.DocumentId);
        if (!SameContents(approvedPlan, current))
            throw new InvalidDataException("Snapshot list changed since preview; inspect again before exchange.");
        int copiedRight = 0, copiedLeft = 0;
        foreach (var h in current.OnlyOnLeft)
        {
            TransferOne(current.LeftRoot, current.RightRoot, current.DocumentId, h);
            copiedRight++;
        }
        foreach (var h in current.OnlyOnRight)
        {
            TransferOne(current.RightRoot, current.LeftRoot, current.DocumentId, h);
            copiedLeft++;
        }
        var final = Preview(current.LeftRoot, current.RightRoot, current.DocumentId);
        if (final.ToLeft != 0 || final.ToRight != 0)
            throw new IOException("Exchange did not converge; versions were retained for retry.");
        return new Result { CopiedToLeft = copiedLeft, CopiedToRight = copiedRight, FinalPlan = final };
    }
}
