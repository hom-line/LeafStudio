// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LeafStem.Core.Security;

namespace LeafStem.Engine.History;

public sealed record LocalHistoryEntry(
    string SnapshotId,
    string SourceFilePath,
    DateTimeOffset TimestampUtc,
    long FileSizeBytes,
    string Label,
    string SnapshotFilePath)
{
    public string FormattedLocalTime => TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    public string FormattedSize => FileSizeBytes switch
    {
        < 1024 => $"{FileSizeBytes} B",
        < 1024 * 1024 => $"{FileSizeBytes / 1024.0:F1} KB",
        _ => $"{FileSizeBytes / (1024.0 * 1024.0):F2} MB"
    };
}

/// <summary>
/// PyCharm-style Local History service completely independent of Git.
/// Stores all file snapshots centrally under (stem)\local-history\&lt;pathHash&gt;\
/// (retaining up to 30 snapshots per file by default) and NEVER writes any history files into the target project folder.
/// S6.60: a snapshot's name and contents are checked before anything is deleted or given back; a list that is damaged is kept
/// beside the new one, which is made again from the snapshots that are there.
/// </summary>
public sealed partial class LocalHistoryService
{
    public const int DefaultMaxSnapshotsPerFile = 30;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly object _gate = new();
    private readonly string _storageRoot, _turn;
    private readonly int _maxSnapshotsPerFile;

    public LocalHistoryService(string storageRoot, int maxSnapshotsPerFile = DefaultMaxSnapshotsPerFile)
    {
        _storageRoot = StemFiles.Given(storageRoot, nameof(storageRoot));

        _turn = @"Global\LeafStem.History." + ComputePathHash(_storageRoot);
        _maxSnapshotsPerFile = Math.Max(1, maxSnapshotsPerFile);
    }

    public string StorageRoot => _storageRoot;
    public int MaxSnapshotsPerFile => _maxSnapshotsPerFile;

    public static string ComputePathHash(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path must not be empty.", nameof(filePath));
        }

        string full = Path.GetFullPath(filePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string canonical = OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(hash)[..24].ToLowerInvariant();
    }

    public string GetBucketDirectory(string sourceFilePath) =>
        Path.Combine(_storageRoot, ComputePathHash(sourceFilePath));

    /// <summary>
    /// Records a UTF-8 snapshot of <paramref name="sourceFilePath"/> inside (stem)\local-history\
    /// and prunes oldest entries beyond <see cref="MaxSnapshotsPerFile"/>.
    /// </summary>
    public LocalHistoryEntry RecordSnapshot(string sourceFilePath, string content, string label = "Human Save") =>
        RecordSnapshot(sourceFilePath, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content ?? string.Empty), label);

    /// <summary>S6.60: the bytes as they are in the file, so a byte order mark comes back too. With <paramref name="prune"/> false
    /// nothing old is deleted until <see cref="Prune"/>, and what the newest snapshot already holds is not kept twice: a save that
    /// fails again and again then costs no history.</summary>
    public LocalHistoryEntry RecordSnapshot(string sourceFilePath, byte[] payload, string label, bool prune = true)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (string.IsNullOrWhiteSpace(sourceFilePath))
        {
            throw new ArgumentException("Source file path must not be empty.", nameof(sourceFilePath));
        }

        string normalizedSource = Path.GetFullPath(sourceFilePath);
        string safeLabel = string.IsNullOrWhiteSpace(label) ? "Human Save" : label.Trim();
        string sha = Convert.ToHexString(SHA256.HashData(payload));

        using (Enter())
        {
            string bucketDir = GetBucketDirectory(normalizedSource);
            var manifest = LoadManifestLocked(bucketDir, normalizedSource, out bool damaged);
            if (!prune && !damaged && manifest.Entries is [.., var newest] && newest.Sha256 == sha && Holds(SnapPath(bucketDir, newest.SnapshotId), payload))
            {
                return Entry(bucketDir, normalizedSource, newest);
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            var dto = new EntryDto($"{now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid().ToString("N")[..8]}", now, payload.LongLength, safeLabel, sha);
            StemFiles.Write(_storageRoot, SnapPath(bucketDir, dto.SnapshotId), payload);
            manifest.Entries.Add(dto);
            if (damaged) KeepDamagedLocked(bucketDir);
            SaveManifestLocked(bucketDir, manifest);
            if (prune) PruneLocked(bucketDir, manifest);
            return Entry(bucketDir, normalizedSource, dto);
        }
    }

    /// <summary>S6.62: is it really there, whole?</summary>
    private static bool Holds(string snap, byte[] payload)
    {
        try { return File.Exists(snap) && new FileInfo(snap).Length == payload.LongLength && File.ReadAllBytes(snap).AsSpan().SequenceEqual(payload); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>S6.62: one after the other, also when another object or another running program uses the same folder.</summary>
    private Turn Enter() => new(_gate, _turn);

    private sealed class Turn : IDisposable
    {
        private readonly object _gate;
        private readonly Mutex _mutex;

        public Turn(object gate, string name)
        {
            _gate = gate;
            Monitor.Enter(gate);
            bool mine = false;
            Mutex? mutex = null;
            try
            {
                mutex = new Mutex(false, name);
                try { mine = mutex.WaitOne(TimeSpan.FromSeconds(10)); }
                catch (AbandonedMutexException) { mine = true; }          // the other program has ended in the middle: the lists are written whole or not at all
                _mutex = mutex;
                if (!mine) throw new IOException("另一個程式正在使用本機歷史。");
            }
            finally
            {
                if (!mine)
                {
                    mutex?.Dispose();
                    Monitor.Exit(gate);
                }
            }
        }

        public void Dispose()
        {
            try
            {
                _mutex.ReleaseMutex();
                _mutex.Dispose();
            }
            finally { Monitor.Exit(_gate); }
        }
    }

    /// <summary>Deletes the oldest snapshots beyond <see cref="MaxSnapshotsPerFile"/>.</summary>
    public void Prune(string sourceFilePath)
    {
        string normalizedSource = Path.GetFullPath(sourceFilePath);
        using (Enter())
        {
            string bucketDir = GetBucketDirectory(normalizedSource);
            var manifest = LoadManifestLocked(bucketDir, normalizedSource, out bool damaged);
            if (!damaged) PruneLocked(bucketDir, manifest);
        }
    }

    private void PruneLocked(string bucketDir, ManifestDto manifest)
    {
        // in the order they were made, not by the clock: set back, it would make the new one the oldest and delete it
        int many = manifest.Entries.Count - _maxSnapshotsPerFile;
        if (many <= 0) return;
        var pruned = manifest.Entries.GetRange(0, many);
        manifest.Entries.RemoveRange(0, many);
        SaveManifestLocked(bucketDir, manifest);
        foreach (var old in pruned) TryDeleteFile(SnapPath(bucketDir, old.SnapshotId));          // only when the list no longer names them
    }

    private static string SnapPath(string bucketDir, string snapshotId) => Path.Combine(bucketDir, snapshotId + ".snap");

    private static LocalHistoryEntry Entry(string bucketDir, string source, EntryDto dto) =>
        new(dto.SnapshotId, source, dto.TimestampUtc, dto.FileSizeBytes, dto.Label, SnapPath(bucketDir, dto.SnapshotId));

    /// <summary>
    /// Lists recorded snapshots for <paramref name="sourceFilePath"/> ordered newest-first.
    /// </summary>
    public IReadOnlyList<LocalHistoryEntry> GetSnapshots(string sourceFilePath)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath))
        {
            return Array.Empty<LocalHistoryEntry>();
        }

        string normalizedSource = Path.GetFullPath(sourceFilePath);
        using (Enter())
        {
            string bucketDir = GetBucketDirectory(normalizedSource);
            if (!Directory.Exists(bucketDir))
            {
                return Array.Empty<LocalHistoryEntry>();
            }

            var manifest = LoadManifestLocked(bucketDir, normalizedSource, out _);
            return [.. manifest.Entries.AsEnumerable().Reverse().Select(dto => Entry(bucketDir, normalizedSource, dto)).Where(e => File.Exists(e.SnapshotFilePath))];
        }
    }

    public string ReadSnapshotContent(string sourceFilePath, string snapshotId)
    {
        using var reader = new StreamReader(new MemoryStream(ReadSnapshotBytes(sourceFilePath, snapshotId)), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>What the snapshot holds. Throws <see cref="InvalidDataException"/> when it is not what was put there.</summary>
    public byte[] ReadSnapshotBytes(string sourceFilePath, string snapshotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotId);

        using (Enter())
        {
            string normalizedSource = Path.GetFullPath(sourceFilePath), bucketDir = GetBucketDirectory(normalizedSource);
            var dto = LoadManifestLocked(bucketDir, normalizedSource, out _).Entries.Find(e => e.SnapshotId == snapshotId);
            if (dto is null || !File.Exists(SnapPath(bucketDir, dto.SnapshotId)))
            {
                throw new FileNotFoundException($"找不到本機歷史快照：{snapshotId}");
            }

            byte[] bytes = File.ReadAllBytes(SnapPath(bucketDir, dto.SnapshotId));
            return bytes.LongLength == dto.FileSizeBytes && Convert.ToHexString(SHA256.HashData(bytes)) == dto.Sha256
                ? bytes
                : throw new InvalidDataException($"這份本機歷史快照已損壞，不能使用：{snapshotId}");
        }
    }

    public string ReadSnapshotContent(LocalHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return ReadSnapshotContent(entry.SourceFilePath, entry.SnapshotId);
    }

    [GeneratedRegex(@"\A[0-9]{8}_[0-9]{6}_[0-9]{3}_[0-9a-f]{8}\z")]
    private static partial Regex SnapshotIdRegex();

    /// <summary>The list, or with <paramref name="damaged"/> a new one made from the snapshots that are there. A list that cannot be
    /// opened throws: it would be replaced by an empty one.</summary>
    private static ManifestDto LoadManifestLocked(string bucketDir, string normalizedSource, out bool damaged)
    {
        string manifestPath = Path.Combine(bucketDir, "manifest.json");
        damaged = false;
        if (File.Exists(manifestPath))
        {
            ManifestDto? parsed = null;
            try { parsed = JsonSerializer.Deserialize<ManifestDto>(File.ReadAllText(manifestPath, Encoding.UTF8), JsonOptions); }
            catch (JsonException) { }
            if (parsed?.Entries is { } entries && !string.IsNullOrEmpty(parsed.SourceFilePath)
                && entries.All(e => e is { SnapshotId: not null, Sha256.Length: 64, FileSizeBytes: >= 0 } && SnapshotIdRegex().IsMatch(e.SnapshotId))
                && entries.DistinctBy(e => e.SnapshotId).Count() == entries.Count)
            {
                if (SameFile(parsed.SourceFilePath, normalizedSource)) return parsed;
                throw new InvalidDataException("本機歷史屬於另一個檔案：" + Path.GetFileName(parsed.SourceFilePath));
            }
            damaged = true;
        }

        var made = new ManifestDto { SourceFilePath = normalizedSource };
        if (!Directory.Exists(bucketDir)) return made;
        foreach (string id in Directory.EnumerateFiles(bucketDir, "*.snap").Select(f => Path.GetFileNameWithoutExtension(f)!).Where(id => SnapshotIdRegex().IsMatch(id)).Order(StringComparer.Ordinal))
        {
            if (!DateTimeOffset.TryParseExact(id[..19], "yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)) continue;
            byte[] bytes = File.ReadAllBytes(SnapPath(bucketDir, id));
            made.Entries.Add(new EntryDto(id, time, bytes.LongLength, "Recovered", Convert.ToHexString(SHA256.HashData(bytes))));
        }
        return made;
    }

    /// <summary>The place of a file's history does not tell case apart; in a folder that does, two files would share it.</summary>
    private static bool SameFile(string a, string b) =>
        a.Equals(b, StringComparison.Ordinal)
        || a.Equals(b, StringComparison.OrdinalIgnoreCase) && StemFiles.RealPath(a).Equals(StemFiles.RealPath(b), StringComparison.Ordinal);

    private void KeepDamagedLocked(string bucketDir) => StemFiles.Write(_storageRoot,
        Path.Combine(bucketDir, $"manifest.damaged-{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.json"), File.ReadAllBytes(Path.Combine(bucketDir, "manifest.json")));

    private void SaveManifestLocked(string bucketDir, ManifestDto manifest)
    {
        string manifestPath = Path.Combine(bucketDir, "manifest.json");
        string json = JsonSerializer.Serialize(manifest, JsonOptions);
        StemFiles.Write(_storageRoot, manifestPath, json);
    }

    /// <summary>S6.62: a file or folder has another name now: its snapshots go along. What the new name had before stays, as the older ones.
    /// Throws <see cref="InvalidDataException"/> at the end when some did not: they stay where they were.</summary>
    public void Renamed(string oldPath, string newPath)
    {
        string from = Path.GetFullPath(oldPath), to = Path.GetFullPath(newPath);
        if (!Directory.Exists(_storageRoot)) return;
        bool all = true;
        using (Enter())
        {
            foreach (string bucket in Directory.GetDirectories(_storageRoot))
            {
                string? source = SourceOf(bucket);
                if (source is null && bucket.Equals(GetBucketDirectory(from), StringComparison.OrdinalIgnoreCase) && Directory.EnumerateFiles(bucket, "*.snap").Any()) all = false;
                if (source is null || !StemFiles.Inside(source, from)) continue;
                string target = source.Length == from.Length ? to : to + source[from.Length..], newBucket = GetBucketDirectory(target);
                var old = LoadManifestLocked(bucket, source, out bool damaged);
                if (damaged)
                {
                    all = false;
                    continue;
                }
                if (newBucket.Equals(bucket, StringComparison.OrdinalIgnoreCase))          // only the case is another
                {
                    old.SourceFilePath = target;
                    SaveManifestLocked(bucket, old);
                    continue;
                }
                var made = LoadManifestLocked(newBucket, target, out damaged);
                if (damaged)
                {
                    all = false;
                    continue;
                }
                var moved = old.Entries.Where(e => File.Exists(SnapPath(bucket, e.SnapshotId)) && made.Entries.All(m => m.SnapshotId != e.SnapshotId)).ToList();
                foreach (var entry in moved) StemFiles.Write(_storageRoot, SnapPath(newBucket, entry.SnapshotId), File.ReadAllBytes(SnapPath(bucket, entry.SnapshotId)));
                made.Entries.AddRange(moved);
                SaveManifestLocked(newBucket, made);
                PruneLocked(newBucket, made);
                // only now: until here the old place has all of it
                old.Entries.Clear();
                SaveManifestLocked(bucket, old);
                foreach (var entry in moved) TryDeleteFile(SnapPath(bucket, entry.SnapshotId));
            }
        }
        if (!all) throw new InvalidDataException("有些本機歷史沒有跟著改名。");
    }

    private static string? SourceOf(string bucket)
    {
        try { return JsonSerializer.Deserialize<ManifestDto>(File.ReadAllText(Path.Combine(bucket, "manifest.json"), Encoding.UTF8), JsonOptions)?.SourceFilePath is { Length: > 0 } source ? Path.GetFullPath(source) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    /// <summary>S6.62: deletes all snapshots of all files. The empty folders stay.</summary>
    public void Clear()
    {
        if (!Directory.Exists(_storageRoot)) return;
        using (Enter())
        {
            foreach (string bucket in Directory.GetDirectories(_storageRoot))
            {
                foreach (string file in Directory.GetFiles(bucket, "manifest*.json")) TryDeleteFile(file);          // first: no list names what is gone
                foreach (string file in Directory.GetFiles(bucket, "*.snap")) TryDeleteFile(file);
                foreach (string file in Directory.GetFiles(bucket, "*.tmp")) TryDeleteFile(file);          // a program that ended in the middle of writing
            }
        }
    }

    private void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path) && StemFiles.ReallyInside(path, _storageRoot))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup failure.
        }
    }

    private sealed class ManifestDto
    {
        public string SourceFilePath { get; set; } = string.Empty;
        public List<EntryDto> Entries { get; set; } = new();
    }

    private sealed record EntryDto(
        string SnapshotId,
        DateTimeOffset TimestampUtc,
        long FileSizeBytes,
        string Label,
        string Sha256);
}
