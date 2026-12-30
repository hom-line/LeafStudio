using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;

namespace DuplexScanPDF.Notes.Markdown;

/// <summary>What to do to one Markdown note: <paramref name="Change"/> gets the decoded text and returns the new text
/// (null or the same text = nothing to do). <paramref name="Verify"/> (old, new) must say the change touched only what
/// it may; without one the job is refused.</summary>
public sealed record MdTextJob(NoteIndexEntry Entry, Func<string, string?> Change, Func<string, string, bool> Verify);

/// <summary>LN1: the only place the notes centre changes an existing .md (as <see cref="NoteTextWriter"/> for .tnote).
/// The file must still be what the index saw (SHA-256) and not open in another program; batch writes copy every file
/// into one restore point first; each file is written to a temp file, checked, and put in place with File.Replace
/// (keeping a .bak), then read back byte for byte. The byte order mark and the line breaks stay as they were (M6 A);
/// a file that is not strict UTF-8 is refused. Writes go one by one and the first failure stops the rest.</summary>
public static class MdNoteWriter
{
    internal static Action<string>? AfterFinalCheckBeforeReplace;

    private sealed class ConflictBeforeCommit : Exception { }

    private sealed record Outcome(string Status, string? NewSha256, string? ConflictCopyPath = null, string? Error = null);

    public static IReadOnlyList<NoteMessage> Precheck(IEnumerable<NoteIndexEntry> entries)
    {
        var refused = new List<NoteMessage>();
        foreach (var e in entries)
        {
            string name = Path.GetFileName(e.Path);
            if (!e.IsMarkdownNote) { refused.Add(NoteMessage.Of("core.write.md_not_note", name + "：不是可以寫入的 Markdown 筆記", name)); continue; }
            if (!File.Exists(e.Path)) { refused.Add(NoteMessage.Of("core.write.missing", name + "：找不到檔案", name)); continue; }
            if (InUseAfterRetries(e.Path)) { refused.Add(NoteMessage.Of("core.write.in_use", name + "：檔案正在被其他程式使用（例如 test_notes 開著），請先關掉", name)); continue; }
            if (!string.Equals(SafeFiles.Sha256Hex(e.Path), e.Sha256, StringComparison.OrdinalIgnoreCase))
                refused.Add(NoteTextWriter.ChangedSinceScan(name));
        }
        return refused;
    }

    /// <summary>Write Markdown notes with their own restore point. A note changed or open elsewhere before writing is
    /// skipped (SKIPPED_CONFLICT); one changed in the moment between the last check and the replace keeps the other
    /// version as a conflict copy (SAVED_OTHER_VERSION_AS_COPY), or for a single job the new text (SAVED_AS_CONFLICT_COPY).</summary>
    public static NoteWriteResult Apply(RestorePointStore store, string reason, IReadOnlyList<MdTextJob> jobs,
        IProgress<int>? progress = null, CancellationToken cancel = default, Action<int>? beforeFile = null)
    {
        if (jobs.Count == 0) return new NoteWriteResult(null, [], []);
        var (refused, skipped) = Sort(jobs);
        if (refused.Count > 0) return Refuse(refused);
        var toCopy = jobs.Where(j => !skipped.Contains(j.Entry.Path)).Select(j => (j.Entry.Path, j.Entry.Sha256)).ToList();
        RestorePoint? point = toCopy.Count > 0 ? store.Create(reason, toCopy) : null;
        var items = new List<NoteWriteItem>();
        WriteInto(point, jobs, skipped, items, 0, single: jobs.Count == 1, progress, cancel, beforeFile);
        point?.Save();
        return new NoteWriteResult(point, items, []);
    }

    /// <summary>Refusals (the whole batch stops) and notes changed or open elsewhere (skipped).</summary>
    internal static (List<NoteMessage> Refused, HashSet<string> Skipped) Sort(IEnumerable<MdTextJob> jobs)
    {
        var refused = new List<NoteMessage>();
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var job in jobs)
        {
            var e = job.Entry;
            string name = Path.GetFileName(e.Path);
            if (!e.IsMarkdownNote) { refused.Add(NoteMessage.Of("core.write.md_not_note", name + "：不是可以寫入的 Markdown 筆記", name)); continue; }
            if (!File.Exists(e.Path)) { refused.Add(NoteMessage.Of("core.write.missing", name + "：找不到檔案", name)); continue; }
            if (InUseAfterRetries(e.Path) || !string.Equals(SafeFiles.Sha256Hex(e.Path), e.Sha256, StringComparison.OrdinalIgnoreCase)) skipped.Add(e.Path);
        }
        return (refused, skipped);
    }

    /// <summary>Write the jobs whose copies are already in <paramref name="point"/> (shared with .tnote jobs in a rename).
    /// Returns false when it stopped at a failure.</summary>
    internal static bool WriteInto(RestorePoint? point, IReadOnlyList<MdTextJob> jobs, IReadOnlySet<string> skipped, List<NoteWriteItem> items,
        int firstIndex, bool single, IProgress<int>? progress, CancellationToken cancel, Action<int>? beforeFile)
    {
        bool stop = false;
        for (int i = 0; i < jobs.Count; i++)
        {
            var job = jobs[i];
            if (skipped.Contains(job.Entry.Path))
            {
                items.Add(new NoteWriteItem(job.Entry.Path, job.Entry.Title, "SKIPPED_CONFLICT", "在別的程式被改過，已跳過；請重新掃描後再試一次"));
                progress?.Report(firstIndex + i + 1);
                continue;
            }
            var record = point?.Manifest.Items.FirstOrDefault(m => string.Equals(m.Path, Path.GetFullPath(job.Entry.Path), StringComparison.OrdinalIgnoreCase));
            if (stop || cancel.IsCancellationRequested)
            {
                if (record is not null) record.Status = "NOT_WRITTEN";
                items.Add(new NoteWriteItem(job.Entry.Path, job.Entry.Title, "NOT_WRITTEN", null));
                continue;
            }
            try
            {
                beforeFile?.Invoke(firstIndex + i);
                string copy = record is not null && point is not null ? Path.Combine(point.Directory, record.Copy) : job.Entry.Path;
                var outcome = WriteOne(job, copy, single);
                if (record is not null) { record.Status = outcome.Status; record.NewSha256 = outcome.NewSha256; record.Error = outcome.Error; }
                // LN4 H1 A: a write that changed the note keeps the text from before it as a version
                if (record is not null && point is not null && outcome.Status is "WRITTEN" or "SAVED_OTHER_VERSION_AS_COPY")
                    History.NoteHistory.RecordFromPoint(point, record);
                items.Add(new NoteWriteItem(job.Entry.Path, job.Entry.Title, outcome.Status, outcome.Error, outcome.ConflictCopyPath));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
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
            progress?.Report(firstIndex + i + 1);
        }
        return !stop;
    }

    private static (string Old, string New, bool Bom)? Prepare(MdTextJob job, byte[] original)
    {
        if (!MdParser.TryDecode(original, out string text, out bool bom)) throw new InvalidDataException("MD_NOT_UTF8");
        string? changed = job.Change(text);
        if (changed is null || string.Equals(changed, text, StringComparison.Ordinal)) return null;
        if (!job.Verify(text, changed)) throw new InvalidOperationException("EDIT_TOUCHED_OTHER_TEXT");
        return (text, changed, bom);
    }

    private static Outcome WriteOne(MdTextJob job, string copy, bool single)
    {
        var entry = job.Entry;
        byte[] original = SafeFiles.ReadBounded(copy, MdParser.MaxBytes);
        if (!string.Equals(SafeFiles.Sha256Hex(original), entry.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("NOTE_CHANGED_SINCE_SCAN");
        if (Prepare(job, original) is not { } p) return new Outcome("UNCHANGED", null);
        byte[] bytes = MdParser.Encode(p.New, p.Bom);
        string tempBackup = entry.Path + "." + Guid.NewGuid().ToString("N") + ".bak";
        try
        {
            SafeFiles.WriteAtomic(entry.Path, s => s.Write(bytes), tmp =>
            {
                if (!File.ReadAllBytes(tmp).AsSpan().SequenceEqual(bytes)) throw new InvalidDataException("VERIFY_TEMP_DIFFERS");
                // LN3: a program that only glances at the file (antivirus, the search indexer) is waited out, as in Sort;
                // a single check here made a stray conflict copy (T1154, T1158)
                if (!string.Equals(SafeFiles.Sha256Hex(entry.Path), entry.Sha256, StringComparison.OrdinalIgnoreCase) || InUseAfterRetries(entry.Path))
                    throw new ConflictBeforeCommit();
                AfterFinalCheckBeforeReplace?.Invoke(entry.Path);
            }, backupPath: tempBackup);
        }
        catch (ConflictBeforeCommit)
        {
            if (!single) return new Outcome("SKIPPED_CONFLICT", null, null, "在別的程式被改過，已跳過；請重新掃描後再試一次");
            string conflict = WriteConflictCopy(entry.Path, bytes);
            return new Outcome("SAVED_AS_CONFLICT_COPY", null, conflict);
        }
        if (!File.ReadAllBytes(entry.Path).AsSpan().SequenceEqual(bytes)) throw new InvalidDataException("VERIFY_TEXT_DIFFERS");
        if (File.Exists(tempBackup))
        {
            if (string.Equals(SafeFiles.Sha256Hex(tempBackup), entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(tempBackup, entry.Path + ".bak", overwrite: true);
                return new Outcome("WRITTEN", SafeFiles.Sha256Hex(entry.Path));
            }
            string other = NoteTextWriter.MoveToConflictCopy(tempBackup, entry.Path);
            return new Outcome("SAVED_OTHER_VERSION_AS_COPY", SafeFiles.Sha256Hex(entry.Path), other);
        }
        return new Outcome("WRITTEN", SafeFiles.Sha256Hex(entry.Path));
    }

    /// <summary>A new file next to the note: 名字（衝突副本 yyyyMMdd-HHmmss）.md, with " (2)" and so on; never overwrites.</summary>
    internal static string WriteConflictCopy(string notePath, byte[] bytes)
    {
        for (int attempt = 0; ; attempt++)
        {
            string candidate = NoteTextWriter.ConflictCopyPath(notePath);
            try { SafeFiles.WriteNewAtomic(candidate, s => s.Write(bytes)); return candidate; }
            catch (IOException) when (File.Exists(candidate) && attempt < 100) { }
        }
    }

    private static NoteWriteResult Refuse(IReadOnlyList<NoteMessage> refused) =>
        new(null, [], refused.Select(m => m.Zh).ToList()) { RefusedText = refused };

    private static bool InUseAfterRetries(string path)
    {
        for (int i = 0; ; i++)
        {
            if (!NoteTextWriter.InUse(path)) return false;
            if (i >= 10) return true;
            Thread.Sleep(50);
        }
    }
}
