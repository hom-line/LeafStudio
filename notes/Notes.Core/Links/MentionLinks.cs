using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Markdown;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Links;

/// <summary>LN2 (E11 A): 轉成連結 for the 未連結提及 the user ticked. In each listed note the first place the name stands
/// as a word (outside links, and for .md outside code and the frontmatter) becomes <c>[[title]]</c> (or
/// <c>[[title|as written]]</c>); nothing else changes. One restore point; .tnote notes first, then .md; the first
/// failure stops the rest (as <see cref="RenameApplier"/>).</summary>
public static class MentionLinks
{
    public static NoteWriteResult Apply(RestorePointStore store, string title, IReadOnlyList<UnlinkedMention> mentions,
        IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        var tnoteJobs = new List<NoteTextJob>();
        var mdJobs = new List<MdTextJob>();
        foreach (var m in mentions)
        {
            if (m.Source.IsMarkdownNote) mdJobs.Add(MdEdits.LinkMentionJob(m.Source, m.Name, title));
            else if (m.Source.IsVerifiedNote) tnoteJobs.Add(new NoteTextJob(m.Source, doc => LinkFirst(doc, m.Name, title)));
        }
        string reason = "link: " + title;
        if (tnoteJobs.Count == 0) return MdNoteWriter.Apply(store, reason, mdJobs, progress, cancel);
        if (mdJobs.Count == 0) return NoteTextWriter.Apply(store, reason, tnoteJobs, progress, cancel);
        var (refused, skipped) = MdNoteWriter.Sort(mdJobs);
        if (refused.Count > 0) return NoteTextWriter.Refuse(refused);
        var extra = mdJobs.Where(j => !skipped.Contains(j.Entry.Path)).Select(j => (j.Entry.Path, j.Entry.Sha256)).ToList();
        return NoteTextWriter.Apply(store, reason, tnoteJobs, progress, cancel, null, extra, (point, items, stopped) =>
        {
            if (stopped)
            {
                foreach (var j in mdJobs) items.Add(new NoteWriteItem(j.Entry.Path, j.Entry.Title, "NOT_WRITTEN", null));
                return;
            }
            MdNoteWriter.WriteInto(point, mdJobs, skipped, items, tnoteJobs.Count, single: false, progress, cancel, null);
        });
    }

    /// <summary>The first mention in the page texts, then the text boxes, made a link. False when there is none.</summary>
    public static bool LinkFirst(NoteDocument doc, string name, string title)
    {
        foreach (var page in doc.Pages)
        {
            if (page.FlowText is { } flow && Link(flow, name, title) is { } changed) { page.FlowText = changed; return true; }
            foreach (var box in page.Layers.SelectMany(l => l.Elements).OfType<TextElement>())
                if (box.Text is { } t && Link(t, name, title) is { } c) { box.Text = c; return true; }
        }
        return false;
    }

    private static string? Link(string text, string name, string title)
    {
        var chars = text.ToCharArray();
        foreach (var m in WikiLinks.Parse(text))
            for (int i = m.Index; i < Math.Min(chars.Length, m.Index + m.Length); i++) if (chars[i] is not ('\n' or '\r')) chars[i] = ' ';
        int at = UnlinkedMentions.IndexOfName(new string(chars), name);
        return at < 0 ? null : MdEdits.LinkAt(text, at, name.Length, title);
    }
}
