using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Links;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>S6.83j J8 A: 改名 and 加連結到… from the graph's right-click menu. Both go through the notes centre's own
/// writer (restore point, read back), as the note page's 編輯文字 does; a rename also rewrites the [[links]] in the
/// other notes (as 一起改). Background thread; returns a text key for the result.</summary>
public static class GraphNoteEdits
{
    public static (bool Ok, string Key, object?[] Args) Rename(NotesEnvironment env, IReadOnlyList<NoteIndexEntry> entries, NoteIndexEntry entry, string newTitle)
    {
        string title = WikiLinks.NormalizeTitle(newTitle);
        if (title.Length == 0) return (false, "detail.title.empty", []);
        if (string.Equals(title, WikiLinks.NormalizeTitle(entry.Title), StringComparison.Ordinal)) return (false, "graph.edit.unchanged", []);
        var plan = RenamePlanner.Plan(entries, entry.DocumentId, title);
        if (plan.Problems.Contains("NEW_TITLE_TAKEN")) return (false, "detail.title.taken", [title]);
        if (plan.Problems.Contains("NEW_TITLE_NOT_LINKABLE")) return (false, "detail.title.unusable", []);
        if (plan.Problems.Contains("NEW_TITLE_NOT_FILE")) return (false, "md.title.not_file", []);
        if (plan.Problems.Contains("NEW_FILE_EXISTS")) return (false, "md.title.file_exists", [title]);
        if (entry.IsMarkdownNote)
        {
            // LN2 (E11 A): the .md file gets the new name; the links in the other notes follow
            try
            {
                var r = MdRenameApplier.Apply(new RestorePointStore(env.RestoreDirectory), plan, entries, entry, null);
                return Outcome(r.Result, "graph.edit.renamed", title, plan.Notes.Count);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                DuplexScanPDF.Dsp.Diagnostics.Record(ex);
                return (false, "graph.edit.failed", [ex.Message]);
            }
        }
        try
        {
            var snapshot = FlowTextEditor.ReadSnapshot(entry);
            var flows = snapshot.Document.Pages.Select(p => p.FlowText ?? "").ToList();
            var job = FlowTextEditor.Job(entry, title, flows, snapshot);
            var store = new RestorePointStore(env.RestoreDirectory);
            var result = plan.Notes.Count > 0
                ? RenameApplier.Apply(store, plan, entries, job)
                : NoteTextWriter.Apply(store, $"rename: {plan.OldTitle} → {plan.NewTitle}", [job]);
            return Outcome(result, "graph.edit.renamed", title, plan.Notes.Count);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            return (false, "graph.edit.failed", [ex.Message]);
        }
    }

    /// <summary>Adds <paramref name="line"/> on a new line at the end of the note's last page text.</summary>
    public static (bool Ok, string Key, object?[] Args) AppendLine(NotesEnvironment env, NoteIndexEntry entry, string line)
    {
        if (entry.IsMarkdownNote)
        {
            // LN2 (E11 A): a line at the end of the .md file
            try
            {
                string text = File.ReadAllText(entry.Path);
                string eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                string next = text.Length == 0 ? line + eol : text.TrimEnd('\r', '\n') + eol + line + eol;
                var r = Markdown.MdNoteWriter.Apply(new RestorePointStore(env.RestoreDirectory), "link: " + Path.GetFileName(entry.Path), [Markdown.MdEdits.WholeTextJob(entry, next)]);
                return Outcome(r, "graph.edit.linked", line, entry.Title);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                DuplexScanPDF.Dsp.Diagnostics.Record(ex);
                return (false, "graph.edit.failed", [ex.Message]);
            }
        }
        try
        {
            var snapshot = FlowTextEditor.ReadSnapshot(entry);
            var flows = snapshot.Document.Pages.Select(p => p.FlowText ?? "").ToList();
            if (flows.Count == 0) return (false, "graph.edit.no_pages", []);
            string last = flows[^1].Replace("\r\n", "\n");
            flows[^1] = last.Length == 0 ? line : last.TrimEnd('\n') + "\n" + line;
            var job = FlowTextEditor.Job(entry, snapshot.Document.Title, flows, snapshot);
            var result = NoteTextWriter.Apply(new RestorePointStore(env.RestoreDirectory), "link: " + Path.GetFileName(entry.Path), [job]);
            return Outcome(result, "graph.edit.linked", line, entry.Title);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            return (false, "graph.edit.failed", [ex.Message]);
        }
    }

    private static (bool, string, object?[]) Outcome(NoteWriteResult result, string okKey, params object?[] args)
    {
        if (result.Completed) return (true, okKey, args);
        string why = result.Refused.FirstOrDefault() ?? result.Items.FirstOrDefault(i => i.Error is not null)?.Error ?? "";
        return (false, "graph.edit.failed", [why]);
    }
}
