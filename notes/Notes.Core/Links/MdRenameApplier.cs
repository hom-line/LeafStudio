using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Markdown;

namespace DuplexScanPDF.Notes.Links;

/// <summary>What a Markdown rename did: the write result, and where the note's file went (for 復原: the restore point
/// puts the old text into the new name; <see cref="UndoName"/> then gives the file its old name back).</summary>
public sealed record MdRenameResult(NoteWriteResult Result, string OldPath, string? NewPath);

/// <summary>LN2 (E11 A): rename a Markdown note. Same list and order as <see cref="RenameApplier"/> (NC-D4): one restore
/// point for every file; the other .tnote notes first, then the note itself (its own typed text, when there is one),
/// its file renamed in the same folder, then the other .md notes; the first failure stops the rest.</summary>
public static class MdRenameApplier
{
    public static MdRenameResult Apply(RestorePointStore store, RenamePlan plan, IEnumerable<NoteIndexEntry> entries, NoteIndexEntry self,
        string? ownText = null, IProgress<int>? progress = null, CancellationToken cancel = default, Action<int>? beforeFile = null)
    {
        string newPath = MdNoteFiles.RenamedPath(self, plan.NewTitle);
        if (!plan.CanApply) return new(new NoteWriteResult(null, [], plan.Problems.ToList()), self.Path, null);
        var byPath = entries.Where(e => e.IsLinkedNote).ToDictionary(e => e.Path, StringComparer.OrdinalIgnoreCase);
        var tnoteJobs = new List<NoteTextJob>();
        var mdJobs = new List<MdTextJob>();
        foreach (var t in plan.Notes)
        {
            if (!byPath.TryGetValue(t.Path, out var entry))
                return new(NoteTextWriter.Refuse([NoteMessage.Of("core.write.not_indexed", Path.GetFileName(t.Path) + "：不在索引裡，請重新掃描", Path.GetFileName(t.Path))]), self.Path, null);
            if (entry.IsMarkdownNote) mdJobs.Add(RenameApplier.MdJob(entry, plan.OldTitle, plan.NewTitle));
            else tnoteJobs.Add(new NoteTextJob(entry, doc => RenameApplier.RewriteLinks(doc, plan.OldTitle, plan.NewTitle) > 0));
        }
        var selfJob = ownText is null ? new MdTextJob(self, _ => null, (_, _) => true) : MdEdits.WholeTextJob(self, ownText);
        var (refused, skipped) = MdNoteWriter.Sort([selfJob, .. mdJobs]);
        if (refused.Count > 0) return new(NoteTextWriter.Refuse(refused), self.Path, null);
        string name = Path.GetFileName(self.Path);
        if (skipped.Contains(self.Path)) return new(NoteTextWriter.Refuse([NoteTextWriter.ChangedSinceScan(name)]), self.Path, null);
        bool sameFile = string.Equals(Path.GetFullPath(newPath), Path.GetFullPath(self.Path), StringComparison.OrdinalIgnoreCase);
        if (!sameFile && (File.Exists(newPath) || Directory.Exists(newPath)))
            return new(NoteTextWriter.Refuse([NoteMessage.Of("core.md.exists", $"「{Path.GetFileName(newPath)}」已經有了，沒有寫入。", Path.GetFileName(newPath))]), self.Path, null);

        string reason = $"rename: {plan.OldTitle} → {plan.NewTitle}";
        var copies = new List<(string Path, string Sha256)> { (self.Path, self.Sha256) };
        copies.AddRange(mdJobs.Where(j => !skipped.Contains(j.Entry.Path)).Select(j => (j.Entry.Path, j.Entry.Sha256)));
        string? moved = null;

        void Rest(RestorePoint? point, List<NoteWriteItem> items, bool stopped)
        {
            if (stopped || cancel.IsCancellationRequested)
            {
                foreach (var j in mdJobs.Prepend(selfJob)) NotWritten(point, items, j.Entry);
                return;
            }
            // the note itself: its text (when typed), then its new name
            if (ownText is not null && !MdNoteWriter.WriteInto(point, [selfJob], new HashSet<string>(), items, tnoteJobs.Count, single: false, progress, cancel, beforeFile))
            {
                foreach (var j in mdJobs) NotWritten(point, items, j.Entry);
                return;
            }
            var record = Record(point, self.Path);
            try
            {
                if (!sameFile || !string.Equals(Path.GetFileName(newPath), name, StringComparison.Ordinal))
                {
                    File.Move(self.Path, newPath, overwrite: false);
                    moved = newPath;
                    // LN4: the note's versions follow its new name
                    try { History.NoteHistory.ForRestoreStore(store).Move(self.Path, newPath); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
                }
                if (record is not null)
                {
                    // the restore point now names the new file: 復原 puts the old text there, UndoName the old name back
                    record.Path = Path.GetFullPath(newPath);
                    if (record.Status is "UNCHANGED" or "COPIED") record.Status = "WRITTEN";
                    record.NewSha256 = SafeFiles.Sha256Hex(newPath);
                }
                items.Add(new NoteWriteItem(newPath, plan.NewTitle, "WRITTEN", null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                items.Add(new NoteWriteItem(self.Path, plan.NewTitle, "FAILED", ex.GetType().Name + ": " + ex.Message));
                foreach (var j in mdJobs) NotWritten(point, items, j.Entry);
                return;
            }
            point?.Save();
            MdNoteWriter.WriteInto(point, mdJobs, skipped, items, tnoteJobs.Count + 1, single: false, progress, cancel, beforeFile);
        }

        NoteWriteResult result;
        if (tnoteJobs.Count == 0)
        {
            var point = store.Create(reason, copies);
            var items = new List<NoteWriteItem>();
            Rest(point, items, stopped: false);
            point.Save();
            result = new NoteWriteResult(point, items, []);
        }
        else
        {
            bool ran = false;
            result = NoteTextWriter.Apply(store, reason, tnoteJobs, progress, cancel, beforeFile, copies, (point, items, stopped) => { ran = true; Rest(point, items, stopped); });
            if (!ran && result.Refused.Count == 0)
                result = result with { Items = [.. result.Items, .. mdJobs.Prepend(selfJob).Select(j => new NoteWriteItem(j.Entry.Path, j.Entry.Title, "NOT_WRITTEN", null))] };
        }
        return new(result, self.Path, moved);
    }

    /// <summary>After <see cref="RestorePointStore.Restore"/> of a rename: the note's file gets its old name back when that
    /// name is free. Returns false when it stays under the new name.</summary>
    public static bool UndoName(MdRenameResult rename)
    {
        if (rename.NewPath is not { } now || !File.Exists(now) || File.Exists(rename.OldPath)) return false;
        try { File.Move(now, rename.OldPath, overwrite: false); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static RestoreItem? Record(RestorePoint? point, string path) =>
        point?.Manifest.Items.FirstOrDefault(m => string.Equals(m.Path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));

    private static void NotWritten(RestorePoint? point, List<NoteWriteItem> items, NoteIndexEntry e)
    {
        if (Record(point, e.Path) is { } record) record.Status = "NOT_WRITTEN";
        items.Add(new NoteWriteItem(e.Path, e.Title, "NOT_WRITTEN", null));
    }
}
