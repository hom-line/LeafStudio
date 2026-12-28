using System.IO.Compression;
using System.Text.Json;
using DuplexScanPDF.Notes.Index;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Edit;

/// <summary>What to do to one note: <paramref name="Change"/> edits the loaded document and returns true if it
/// changed anything. It may change only the title, page FlowText and TextElement.Text: anything else is
/// caught by the structure check and the file is reported FAILED.</summary>
public sealed record NoteTextJob(NoteIndexEntry Entry, Func<NoteDocument, bool> Change, NoteTextSnapshot? Snapshot = null)
{
    /// <summary>The user's own edit inside a batch (the renamed note in a rename): if it conflicts, the batch stops
    /// instead of skipping it, so other notes are never rewritten to a title that was not saved. Its edit is kept as a
    /// conflict copy (from <see cref="Snapshot"/> before writing starts, or from the restore copy during writing).</summary>
    public bool StopBatchOnConflict { get; init; }
}

public sealed class NoteTextSnapshot
{
    public required NoteDocument Document { get; init; }
    public required IReadOnlyDictionary<string, byte[]> Assets { get; init; }
}

public sealed record NoteWriteItem(string Path, string Title, string Status, string? Error, string? ConflictCopyPath = null);

public sealed record NoteWriteResult(RestorePoint? Point, IReadOnlyList<NoteWriteItem> Items, IReadOnlyList<string> Refused)
{
    /// <summary>S4.10 R6: <see cref="Refused"/> with text keys (same order), for the English interface.</summary>
    public IReadOnlyList<NoteMessage> RefusedText { get; init; } = [];

    public bool Completed => Refused.Count == 0 && Items.All(i => i.Status is "WRITTEN" or "UNCHANGED" or "SAVED_OTHER_VERSION_AS_COPY");
    public int Written => Items.Count(i => i.Status is "WRITTEN" or "SAVED_OTHER_VERSION_AS_COPY");
}

/// <summary>N3 (NC-D13 A, NC-D4): the only place the notes centre changes an existing .tnote.
/// For every job: the file must still be what the index saw (SHA-256) and must not be open elsewhere; a
/// restore point holds copies of all files before the first write; each file is saved with test_notes'
/// own NoteArchive.Save (temp file, verify, File.Replace with .bak), then read back and compared: same ZIP
/// entries, same assets, same document apart from title / FlowText / TextElement.Text / ModifiedUtc.
/// Files are written one by one and the first failure stops the rest (listed NOT_WRITTEN). Nothing is
/// rolled back automatically: <see cref="RestorePointStore.Restore"/> puts the copies back.</summary>
public static class NoteTextWriter
{
    private static readonly JsonSerializerOptions Json = new();

    /// <summary>Checks before writing anything. Returns one message per refused file (empty = all fine).</summary>
    public static IReadOnlyList<string> Precheck(IEnumerable<NoteIndexEntry> entries) => PrecheckText(entries).Select(m => m.Zh).ToList();

    /// <summary>S4.10 R6: <see cref="Precheck"/> with text keys.</summary>
    public static IReadOnlyList<NoteMessage> PrecheckText(IEnumerable<NoteIndexEntry> entries)
    {
        var refused = new List<NoteMessage>();
        foreach (var e in entries)
        {
            string name = Path.GetFileName(e.Path);
            if (!e.IsVerifiedNote) { refused.Add(NotVerified(name)); continue; }
            if (!File.Exists(e.Path)) { refused.Add(Missing(name)); continue; }
            if (InUseAfterRetries(e.Path)) { refused.Add(NoteMessage.Of("core.write.in_use", name + "：檔案正在被其他程式使用（例如 test_notes 開著），請先關掉", name)); continue; }
            if (!string.Equals(SafeFiles.Sha256Hex(e.Path), e.Sha256, StringComparison.OrdinalIgnoreCase))
                refused.Add(ChangedSinceScan(name));
        }
        return refused;
    }

    private static NoteMessage NotVerified(string name) => NoteMessage.Of("core.write.not_verified", name + "：不是已驗證的筆記", name);
    private static NoteMessage Missing(string name) => NoteMessage.Of("core.write.missing", name + "：找不到檔案", name);
    internal static NoteMessage ChangedSinceScan(string name) => NoteMessage.Of("core.write.changed", name + "：掃描後被改過，請先重新掃描", name);

    /// <summary>S4.10 R6: a result that refuses before writing, with both the Chinese lines and their keys.</summary>
    internal static NoteWriteResult Refuse(IReadOnlyList<NoteMessage> refused) =>
        new(null, [], refused.Select(m => m.Zh).ToList()) { RefusedText = refused };

    /// <summary>The notes centre's own preview and index readers open notes briefly (shared read), so a busy file is
    /// tried again for up to about half a second before it counts as open in another program.</summary>
    private static bool InUseAfterRetries(string path)
    {
        for (int i = 0; ; i++)
        {
            if (!InUse(path)) return false;
            if (i >= 10) return true;
            Thread.Sleep(50);
        }
    }

    /// <summary>True when another program holds the file open (an exclusive open fails).</summary>
    public static bool InUse(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    /// <summary>Generates a conflict copy path: &lt;name&gt;（衝突副本 yyyyMMdd-HHmmss）.tnote or with &quot; (2)&quot;, etc.</summary>
    public static string ConflictCopyPath(string targetPath, DateTime? timestamp = null)
    {
        string full = Path.GetFullPath(targetPath);
        string dir = Path.GetDirectoryName(full) ?? throw new ArgumentException("No parent directory.", nameof(targetPath));
        string nameWithoutExt = Path.GetFileNameWithoutExtension(full);
        string stamp = (timestamp ?? DateTime.Now).ToString("yyyyMMdd-HHmmss");
        string ext = ConflictExtension(full);
        string candidate = Path.Combine(dir, $"{nameWithoutExt}（衝突副本 {stamp}）{ext}");
        if (!File.Exists(candidate)) return candidate;
        for (int i = 2; ; i++)
        {
            candidate = Path.Combine(dir, $"{nameWithoutExt}（衝突副本 {stamp}） ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    /// <summary>LN1: a conflict copy keeps the note's own kind (.md stays .md); everything else is named .tnote as before.</summary>
    private static string ConflictExtension(string path) =>
        string.Equals(Path.GetExtension(path), ".md", StringComparison.OrdinalIgnoreCase) ? ".md" : ".tnote";

    /// <summary>Moves sourceBackupPath to a new non-colliding conflict copy file. Never deletes source on failure.</summary>
    public static string MoveToConflictCopy(string sourceBackupPath, string targetNotePath, DateTime? timestamp = null)
    {
        FaultOnConflictCopyMove?.Invoke();
        string full = Path.GetFullPath(targetNotePath);
        string dir = Path.GetDirectoryName(full) ?? throw new ArgumentException("No parent directory.", nameof(targetNotePath));
        string nameWithoutExt = Path.GetFileNameWithoutExtension(full);
        string stamp = (timestamp ?? DateTime.Now).ToString("yyyyMMdd-HHmmss");
        int index = 1;
        while (true)
        {
            string ext = ConflictExtension(full);
            string candidate = index == 1
                ? Path.Combine(dir, $"{nameWithoutExt}（衝突副本 {stamp}）{ext}")
                : Path.Combine(dir, $"{nameWithoutExt}（衝突副本 {stamp}） ({index}){ext}");
            try
            {
                File.Move(sourceBackupPath, candidate, overwrite: false);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate))
            {
                index++;
            }
        }
    }

    /// <summary>Test hook: invoked after the final BeforeCommit check succeeds, just before File.Replace.</summary>
    internal static Action<string>? AfterFinalCheckBeforeReplace = null;

    /// <summary>Test hook: invoked inside MoveToConflictCopy before the move attempt.</summary>
    internal static Action? FaultOnConflictCopyMove = null;

    private sealed class ConflictDetectedBeforeCommitException : Exception { }

    private sealed record WriteOutcome(string Status, string? NewSha256, string? ConflictCopyPath = null, string? Error = null);

    private static NoteDocument CloneDocument(NoteDocument document) =>
        JsonSerializer.Deserialize<NoteDocument>(JsonSerializer.SerializeToUtf8Bytes(document, Json), Json)
        ?? throw new InvalidDataException("NOTE_SNAPSHOT_INVALID");

    private static NoteTextSnapshot CloneSnapshot(NoteTextSnapshot snapshot) =>
        new()
        {
            Document = CloneDocument(snapshot.Document),
            Assets = snapshot.Assets.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.Ordinal),
        };

    /// <summary>
    /// Atomically creates a conflict copy of doc and assets next to targetNotePath.
    /// Assigns a new DocumentId, appends "（衝突副本）" to the title, updates ModifiedUtc,
    /// writes to an isolated temporary file, verifies it, and moves it to a candidate conflict copy
    /// name using atomic exclusive move. On collision, retries with incremented index.
    /// Never overwrites any existing file. On failure, preserves the temporary file and throws.
    /// </summary>
    public static string SaveConflictCopyAtomic(NoteDocument doc, string targetNotePath, IReadOnlyDictionary<string, byte[]>? assets = null, DateTime? timestamp = null)
    {
        string full = Path.GetFullPath(targetNotePath);
        string dir = Path.GetDirectoryName(full) ?? throw new ArgumentException("No parent directory.", nameof(targetNotePath));
        string nameWithoutExt = Path.GetFileNameWithoutExtension(full);

        // Assign fresh DocumentId, mark title, update timestamp
        doc.Id = Guid.NewGuid();
        doc.Title = (doc.Title ?? "") + "（衝突副本）";
        doc.ModifiedUtc = DateTimeOffset.UtcNow;

        string tempConflictFile = Path.Combine(dir, $".{nameWithoutExt}.conflict.{Guid.NewGuid():N}.tnote");
        try
        {
            NoteArchive.Save(doc, tempConflictFile, assets);
            return MoveToConflictCopy(tempConflictFile, targetNotePath, timestamp);
        }
        catch (Exception ex)
        {
            if (File.Exists(tempConflictFile))
            {
                string tmpName = Path.GetFileName(tempConflictFile);
                throw new IOException($"衝突副本建立失敗，暫存檔保留在「{tmpName}」: {ex.Message}", ex);
            }
            throw;
        }
    }

    private static NoteWriteItem SavePrecheckConflictCopy(NoteTextJob job)
    {
        if (job.Snapshot is null || job.Snapshot.Document.Id != job.Entry.DocumentId)
            throw new InvalidDataException("EDIT_SNAPSHOT_UNAVAILABLE");

        var snapshot = CloneSnapshot(job.Snapshot);
        string shapeBefore = Shape(snapshot.Document);
        bool changed = job.Change(snapshot.Document);
        if (!changed) return new NoteWriteItem(job.Entry.Path, job.Entry.Title, "UNCHANGED", null);
        if (Shape(snapshot.Document) != shapeBefore)
            throw new InvalidOperationException("EDIT_TOUCHED_STRUCTURE");

        string conflictPath = SaveConflictCopyAtomic(snapshot.Document, job.Entry.Path, snapshot.Assets);
        return new NoteWriteItem(job.Entry.Path, job.Entry.Title, "SAVED_AS_CONFLICT_COPY", null, conflictPath);
    }

    /// <param name="beforeFile">Test hook: called with the 0-based job number just before that file is written.</param>
    /// <param name="extraCopies">LN1: other files (Markdown notes of the same rename) copied into the same restore point.</param>
    /// <param name="afterJobs">LN1: runs after the .tnote jobs, before the restore point is saved the last time, with the
    /// point, the items so far and whether the .tnote jobs stopped (a failure or cancel). Not run when the batch was refused.</param>
    public static NoteWriteResult Apply(RestorePointStore store, string reason, IReadOnlyList<NoteTextJob> jobs,
        IProgress<int>? progress = null, CancellationToken cancel = default, Action<int>? beforeFile = null,
        IReadOnlyList<(string Path, string Sha256)>? extraCopies = null, Action<RestorePoint?, List<NoteWriteItem>, bool>? afterJobs = null)
    {
        var jobsList = jobs.ToList();
        if (jobsList.Count == 0) return new NoteWriteResult(null, [], []);

        // 單篇編輯的 SHA 衝突使用編輯開始時的快照另存副本；其他拒絕原因維持原行為。
        if (jobsList.Count == 1)
        {
            var singleJob = jobsList[0];
            var singleRefused = PrecheckText([singleJob.Entry]);
            if (singleRefused.Count > 0)
            {
                bool shaConflict = singleJob.Entry.IsVerifiedNote &&
                    File.Exists(singleJob.Entry.Path) &&
                    !InUseAfterRetries(singleJob.Entry.Path) &&
                    !string.Equals(SafeFiles.Sha256Hex(singleJob.Entry.Path), singleJob.Entry.Sha256, StringComparison.OrdinalIgnoreCase);
                if (!shaConflict || singleJob.Snapshot is null)
                    return Refuse(singleRefused);

                try
                {
                    return new NoteWriteResult(null, [SavePrecheckConflictCopy(singleJob)], []);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
                {
                    return new NoteWriteResult(null,
                        [new NoteWriteItem(singleJob.Entry.Path, singleJob.Entry.Title, "FAILED",
                            ex.GetType().Name + ": " + ex.Message)], []);
                }
            }
        }

        // 多篇編輯時：若有檔案被改過或被占用，不整批拒絕，而是標記為 SKIPPED_CONFLICT
        var refused = new List<NoteMessage>();
        var preSkipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        NoteTextJob? primaryConflict = null;

        for (int i = 0; i < jobsList.Count; i++)
        {
            var e = jobsList[i].Entry;
            string name = Path.GetFileName(e.Path);
            if (!e.IsVerifiedNote) { refused.Add(NotVerified(name)); continue; }
            if (!File.Exists(e.Path)) { refused.Add(Missing(name)); continue; }

            bool conflict = !string.Equals(SafeFiles.Sha256Hex(e.Path), e.Sha256, StringComparison.OrdinalIgnoreCase) || InUseAfterRetries(e.Path);
            if (conflict)
            {
                if (jobsList[i].StopBatchOnConflict)
                {
                    primaryConflict ??= jobsList[i];
                }
                else if (jobsList.Count > 1)
                {
                    preSkipped.Add(e.Path);
                }
                else
                {
                    refused.Add(ChangedSinceScan(name));
                }
            }
        }

        if (refused.Count > 0) return Refuse(refused);

        // The user's own edit in a batch was changed elsewhere: keep the edit as a conflict copy and write nothing
        // else (rewriting links to a title that was not saved would break them). No snapshot: refuse as before.
        if (primaryConflict is not null)
        {
            if (primaryConflict.Snapshot is null)
                return Refuse([ChangedSinceScan(Path.GetFileName(primaryConflict.Entry.Path))]);
            NoteWriteItem primaryItem;
            try { primaryItem = SavePrecheckConflictCopy(primaryConflict); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            {
                primaryItem = new NoteWriteItem(primaryConflict.Entry.Path, primaryConflict.Entry.Title, "FAILED", ex.GetType().Name + ": " + ex.Message);
            }
            return new NoteWriteResult(null, jobsList.Select(j => ReferenceEquals(j, primaryConflict)
                ? primaryItem
                : new NoteWriteItem(j.Entry.Path, j.Entry.Title, "NOT_WRITTEN", null)).ToList(), []);
        }

        var toCopy = jobsList.Where(j => !preSkipped.Contains(j.Entry.Path)).Select(j => (j.Entry.Path, j.Entry.Sha256)).ToList();
        if (extraCopies is not null) toCopy.AddRange(extraCopies);
        RestorePoint? point = toCopy.Count > 0 ? store.Create(reason, toCopy) : null;
        var items = new List<NoteWriteItem>();
        bool stop = false;

        for (int i = 0; i < jobsList.Count; i++)
        {
            var job = jobsList[i];
            if (preSkipped.Contains(job.Entry.Path))
            {
                items.Add(new NoteWriteItem(job.Entry.Path, job.Entry.Title, "SKIPPED_CONFLICT", "在別的程式被改過，已跳過；請重新掃描後再試一次"));
                progress?.Report(i + 1);
                continue;
            }

            var record = point?.Manifest.Items.FirstOrDefault(m => string.Equals(m.Path, job.Entry.Path, StringComparison.OrdinalIgnoreCase));
            if (stop || cancel.IsCancellationRequested)
            {
                if (record is not null) record.Status = "NOT_WRITTEN";
                items.Add(new NoteWriteItem(job.Entry.Path, job.Entry.Title, "NOT_WRITTEN", null));
                continue;
            }

            try
            {
                beforeFile?.Invoke(i);
                string copyPath = record is not null && point is not null ? Path.Combine(point.Directory, record.Copy) : job.Entry.Path;
                var outcome = WriteOne(job, copyPath, isSingleJob: jobsList.Count == 1 || job.StopBatchOnConflict);
                if (job.StopBatchOnConflict && outcome.Status is "SAVED_AS_CONFLICT_COPY" or "SKIPPED_CONFLICT") stop = true;
                if (record is not null)
                {
                    record.Status = outcome.Status;
                    record.NewSha256 = outcome.NewSha256;
                    record.Error = outcome.Error;
                }
                items.Add(new NoteWriteItem(job.Entry.Path, job.Entry.Title, outcome.Status, outcome.Error, outcome.ConflictCopyPath));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            {
                string now = File.Exists(job.Entry.Path) ? SafeFiles.Sha256Hex(job.Entry.Path) : "";
                if (record is not null)
                {
                    record.Status = "FAILED";
                    record.Error = ex.GetType().Name + ": " + ex.Message;
                    record.NewSha256 = string.Equals(now, record.OldSha256, StringComparison.OrdinalIgnoreCase) ? null : now;
                }
                items.Add(new NoteWriteItem(job.Entry.Path, job.Entry.Title, "FAILED", ex.GetType().Name + ": " + ex.Message));
                stop = true;
            }
            point?.Save();
            progress?.Report(i + 1);
        }
        afterJobs?.Invoke(point, items, stop || cancel.IsCancellationRequested);
        point?.Save();
        return new NoteWriteResult(point, items, []);
    }

    /// <summary>Performs write of one note with conflict detection (Case A BeforeCommit and Case B TOCTOU).</summary>
    private static WriteOutcome WriteOne(NoteTextJob job, string copy, bool isSingleJob)
    {
        var entry = job.Entry;
        var loaded = NoteArchive.Load(copy);   // read from the restore copy, whose hash was checked
        if (loaded.Document.Id != entry.DocumentId) throw new InvalidDataException("NOTE_CHANGED_SINCE_SCAN");
        string shapeBefore = Shape(loaded.Document);
        string textBefore = Texts(loaded.Document);
        if (!job.Change(loaded.Document) || Texts(loaded.Document) == textBefore) return new WriteOutcome("UNCHANGED", null);
        if (Shape(loaded.Document) != shapeBefore) throw new InvalidOperationException("EDIT_TOUCHED_STRUCTURE");
        loaded.Document.ModifiedUtc = DateTimeOffset.UtcNow;
        string intended = Texts(loaded.Document);
        var entriesBefore = ZipNames(entry.Path);

        string tempBackup = entry.Path + "." + Guid.NewGuid().ToString("N") + ".bak";
        try
        {
            NoteArchive.Save(loaded.Document, entry.Path, loaded.Assets, stage =>
            {
                if (stage == NoteArchiveSaveStage.BeforeCommit)
                {
                    if (!string.Equals(SafeFiles.Sha256Hex(entry.Path), entry.Sha256, StringComparison.OrdinalIgnoreCase) || InUse(entry.Path))
                        throw new ConflictDetectedBeforeCommitException();
                    AfterFinalCheckBeforeReplace?.Invoke(entry.Path);
                }
            }, backupPath: tempBackup);
        }
        catch (ConflictDetectedBeforeCommitException)
        {
            // Case A: pre-replace conflict detected
            if (isSingleJob)
            {
                string conflictCopy = SaveConflictCopyAtomic(loaded.Document, entry.Path, loaded.Assets);
                return new WriteOutcome("SAVED_AS_CONFLICT_COPY", null, conflictCopy);
            }
            else
            {
                return new WriteOutcome("SKIPPED_CONFLICT", null, null, "在別的程式被改過，已跳過；請重新掃描後再試一次");
            }
        }

        var back = NoteArchive.Load(entry.Path);
        if (Shape(back.Document) != shapeBefore) throw new InvalidDataException("VERIFY_STRUCTURE_DIFFERS");
        if (Texts(back.Document) != intended) throw new InvalidDataException("VERIFY_TEXT_DIFFERS");
        if (!ZipNames(entry.Path).SequenceEqual(entriesBefore)) throw new InvalidDataException("VERIFY_ZIP_ENTRIES_DIFFER");
        if (!back.Assets.Keys.Order(StringComparer.Ordinal).SequenceEqual(loaded.Assets.Keys.Order(StringComparer.Ordinal)) ||
            back.Assets.Any(a => !a.Value.AsSpan().SequenceEqual(loaded.Assets[a.Key])))
            throw new InvalidDataException("VERIFY_ASSETS_DIFFER");

        // Case B check: verify whether tempBackup has our expected pre-save hash
        if (File.Exists(tempBackup))
        {
            string backupSha = SafeFiles.Sha256Hex(tempBackup);
            if (string.Equals(backupSha, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                // No conflict: move tempBackup to standard .bak (overwriting previous .bak)
                File.Move(tempBackup, entry.Path + ".bak", overwrite: true);
                return new WriteOutcome("WRITTEN", SafeFiles.Sha256Hex(entry.Path));
            }
            else
            {
                // Case B conflict: someone committed right after our final check and before File.Replace!
                // Rename tempBackup to a conflict copy file without changing any bytes.
                try
                {
                    string conflictCopy = MoveToConflictCopy(tempBackup, entry.Path);
                    return new WriteOutcome("SAVED_OTHER_VERSION_AS_COPY", SafeFiles.Sha256Hex(entry.Path), conflictCopy);
                }
                catch (Exception moveEx)
                {
                    // Backup file MUST NOT be deleted on failure.
                    string backupName = Path.GetFileName(tempBackup);
                    throw new IOException($"衝突副本改名失敗，備份檔保留在「{backupName}」: {moveEx.Message}", moveEx);
                }
            }
        }

        return new WriteOutcome("WRITTEN", SafeFiles.Sha256Hex(entry.Path));
    }

    /// <summary>The document as JSON with every editable field blanked: equal before and after = only text changed.</summary>
    internal static string Shape(NoteDocument doc)
    {
        var copy = JsonSerializer.Deserialize<NoteDocument>(JsonSerializer.SerializeToUtf8Bytes(doc, Json), Json)!;
        copy.Title = "";
        copy.ModifiedUtc = default;
        foreach (var p in copy.Pages)
        {
            p.FlowText = null;
            foreach (var t in p.Layers.SelectMany(l => l.Elements).OfType<TextElement>()) t.Text = "";
        }
        return JsonSerializer.Serialize(copy, Json);
    }

    internal static string Texts(NoteDocument doc) => JsonSerializer.Serialize(new
    {
        doc.Title,
        Pages = doc.Pages.Select(p => new { p.FlowText, Texts = p.Layers.SelectMany(l => l.Elements).OfType<TextElement>().Select(t => t.Text) }),
    }, Json);

    internal static IReadOnlyList<string> ZipNames(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal).ToList();
    }
}

/// <summary>NC-D13 A: the simple editor changes only the title and each page's continuous text (FlowText).
/// Handwriting, shapes, PDF pages stay as they are and are still edited in test_notes.</summary>
public static class FlowTextEditor
{
    /// <summary>Title and FlowText per page as the editor shows them (null FlowText → "").</summary>
    public static (string Title, IReadOnlyList<string> FlowTexts) Read(NoteIndexEntry entry)
    {
        var loaded = NoteFiles.LoadVerified(entry);
        return (loaded.Document.Title, loaded.Document.Pages.Select(p => p.FlowText ?? "").ToList());
    }

    public static NoteTextSnapshot ReadSnapshot(NoteIndexEntry entry)
    {
        var loaded = NoteFiles.LoadVerified(entry);
        return new NoteTextSnapshot { Document = loaded.Document, Assets = loaded.Assets };
    }

    public static NoteTextJob Job(NoteIndexEntry entry, string title, IReadOnlyList<string> flowTexts,
        NoteTextSnapshot? snapshot = null) =>
        new(entry, doc =>
        {
            if (doc.Pages.Count != flowTexts.Count) throw new InvalidDataException("PAGE_COUNT_CHANGED");
            bool changed = false;
            string t = title.Trim();
            if (t.Length == 0) throw new InvalidDataException("TITLE_EMPTY");
            if (!string.Equals(doc.Title, t, StringComparison.Ordinal)) { doc.Title = t; changed = true; }
            for (int i = 0; i < flowTexts.Count; i++)
                changed |= FlowTextService.Set(doc, doc.Pages[i].Id, flowTexts[i] ?? "");
            return changed;
        }, snapshot);

    public static NoteWriteResult Save(RestorePointStore store, NoteIndexEntry entry, string title, IReadOnlyList<string> flowTexts) =>
        NoteTextWriter.Apply(store, "edit: " + Path.GetFileName(entry.Path), [Job(entry, title, flowTexts)]);
}
