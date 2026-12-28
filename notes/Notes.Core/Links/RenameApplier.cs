using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Markdown;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Links;

/// <summary>NC-D4 (CONFIRMED: list, confirm, then change): after the user confirms the list of a
/// <see cref="RenamePlan"/>, rewrite <c>[[old]]</c> → <c>[[new]]</c> (alias and short ID kept) in the
/// FlowText and text boxes of each listed note, through <see cref="NoteTextWriter"/>: one restore point for
/// all files, one file at a time, stop at the first failure.</summary>
public static class RenameApplier
{
    /// <param name="ownEdit">The renamed note's own save (title and text), written first in the same restore point.</param>
    public static NoteWriteResult Apply(RestorePointStore store, RenamePlan plan, IEnumerable<NoteIndexEntry> entries,
        NoteTextJob? ownEdit = null, IProgress<int>? progress = null, CancellationToken cancel = default, Action<int>? beforeFile = null)
    {
        if (!plan.CanApply) return new NoteWriteResult(null, [], plan.Problems.ToList());
        var byPath = entries.Where(e => e.IsLinkedNote).ToDictionary(e => e.Path, StringComparer.OrdinalIgnoreCase);
        var jobs = new List<NoteTextJob>();
        var mdJobs = new List<MdTextJob>();
        if (ownEdit is not null) jobs.Add(ownEdit with { StopBatchOnConflict = true });
        foreach (var t in plan.Notes)
        {
            if (!byPath.TryGetValue(t.Path, out var entry)) return NoteTextWriter.Refuse([NoteMessage.Of("core.write.not_indexed", System.IO.Path.GetFileName(t.Path) + "：不在索引裡，請重新掃描", System.IO.Path.GetFileName(t.Path))]);
            if (entry.IsMarkdownNote) mdJobs.Add(MdJob(entry, plan.OldTitle, plan.NewTitle));
            else jobs.Add(new NoteTextJob(entry, doc => RewriteLinks(doc, plan.OldTitle, plan.NewTitle) > 0));
        }
        string reason = $"rename: {plan.OldTitle} → {plan.NewTitle}";
        if (mdJobs.Count == 0) return NoteTextWriter.Apply(store, reason, jobs, progress, cancel, beforeFile);
        if (jobs.Count == 0) return MdNoteWriter.Apply(store, reason, mdJobs, progress, cancel, beforeFile);

        // LN1 M4 A: .tnote first, then the .md notes, all copied into one restore point; the first failure stops the rest.
        var (refused, skipped) = MdNoteWriter.Sort(mdJobs);
        if (refused.Count > 0) return NoteTextWriter.Refuse(refused);
        var extra = mdJobs.Where(j => !skipped.Contains(j.Entry.Path)).Select(j => (j.Entry.Path, j.Entry.Sha256)).ToList();
        bool ran = false;
        var result = NoteTextWriter.Apply(store, reason, jobs, progress, cancel, beforeFile, extra, (point, items, stopped) =>
        {
            ran = true;
            if (stopped)
            {
                foreach (var j in mdJobs)
                {
                    var record = point?.Manifest.Items.FirstOrDefault(m => string.Equals(m.Path, System.IO.Path.GetFullPath(j.Entry.Path), StringComparison.OrdinalIgnoreCase));
                    if (record is not null) record.Status = "NOT_WRITTEN";
                    items.Add(new NoteWriteItem(j.Entry.Path, j.Entry.Title, "NOT_WRITTEN", null));
                }
                return;
            }
            MdNoteWriter.WriteInto(point, mdJobs, skipped, items, jobs.Count, single: false, progress, cancel, beforeFile);
        });
        if (ran || result.Refused.Count > 0) return result;
        return result with { Items = [.. result.Items, .. mdJobs.Select(j => new NoteWriteItem(j.Entry.Path, j.Entry.Title, "NOT_WRITTEN", null))] };
    }

    /// <summary>LN1: the rename job of one Markdown note; its check allows only the renamed link names to change.</summary>
    public static MdTextJob MdJob(NoteIndexEntry entry, string oldTitle, string newTitle) =>
        new(entry, text => MdLinks.RewriteTarget(text, oldTitle, newTitle) is { Count: > 0 } r ? r.Text : null,
            (before, after) => MdLinks.OnlyRenamed(before, after, oldTitle, newTitle));

    /// <summary>Rewrite links in every page's FlowText and every text box. Returns how many links changed.</summary>
    public static int RewriteLinks(NoteDocument doc, string oldTitle, string newTitle)
    {
        int count = 0;
        foreach (var page in doc.Pages)
        {
            if (page.FlowText is not null)
            {
                var (text, n) = WikiLinks.RewriteTarget(page.FlowText, oldTitle, newTitle);
                if (n > 0) { page.FlowText = text; count += n; }
            }
            foreach (var box in page.Layers.SelectMany(l => l.Elements).OfType<TextElement>())
            {
                var (text, n) = WikiLinks.RewriteTarget(box.Text ?? "", oldTitle, newTitle);
                if (n > 0) { box.Text = text; count += n; }
            }
        }
        return count;
    }
}
