extern alias leafcore;

using leafcore::Leaf.Blocks;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.15 (K4-K6 A, ADR-0034): links between notes in the editor. A link is put on the text selected in a
/// paragraph, heading, list or quote, to another note of the same project; it moves with the text as it is typed and
/// is kept by 儲存 like any other change. 反向連結 lists the notes that link to the open one. 重新命名 changes only the
/// title (links show the new one).</summary>
public sealed partial class ProjectsViewModel
{
    /// <summary>連結到筆記…: the block and the text span being linked, while a note is chosen.</summary>
    public (int Block, int Start, int End)? LinkingAt { get; private set; }
    public IReadOnlyList<NoteInfo> LinkChoices { get; private set; } = [];
    /// <summary>What the open note's links point at now (K5 A): title, archived or missing.</summary>
    public IReadOnlyDictionary<NoteId, LinkTargetInfo> LinkTargets { get; private set; } = new Dictionary<NoteId, LinkTargetInfo>();
    /// <summary>The notes linking to the open one (their current versions).</summary>
    public IReadOnlyList<BacklinkInfo> Backlinks { get; private set; } = [];
    public bool Renaming { get; private set; }

    /// <summary>The text a link is on (the editor's text of block <paramref name="block"/>).</summary>
    public string LinkText(int block, TextLink link)
    {
        if (block < 0 || block >= NoteBlocks.Count) return "";
        string text = NoteBlocks[block].Text;
        return link.Start >= 0 && link.End <= text.Length && link.Start < link.End ? text[link.Start..link.End] : "";
    }

    /// <summary>Starts 連結到筆記… on the text from <paramref name="start"/> to <paramref name="end"/> of block
    /// <paramref name="block"/>: lists the project's other notes.</summary>
    public async Task StartLink(int block, int start, int end)
    {
        if (_service is not { } s || OpenNote is not { } note || !NoteEditable) return;
        if (block < 0 || block >= NoteBlocks.Count || NoteBlocks[block] is not { Editable: true } b || !NoteEditing.LinkKinds.Contains(b.Kind)) { await Say("projects.need.link_text"); return; }
        (start, end) = (Math.Min(start, end), Math.Max(start, end));
        if (start < 0 || end > b.Text.Length || start == end || b.Text[start..end].Trim().Length == 0) { await Say("projects.need.link_text"); return; }
        if (b.Kind == "list" && b.Text[start..end].Contains('\n')) { await Say("projects.need.link_line"); return; }
        LinkingAt = (block, start, end);
        LinkChoices = await Call(() => s.Notes.LinkTargets(note.ProjectId, note.Id, null)) ?? [];
        Notify();
    }

    /// <summary>The choices again, whose title holds <paramref name="query"/>.</summary>
    public async Task SearchLinks(string? query)
    {
        if (_service is not { } s || OpenNote is not { } note || LinkingAt is null) return;
        var found = await Call(() => s.Notes.LinkTargets(note.ProjectId, note.Id, query), quiet: true);
        if (LinkingAt is null) return;
        LinkChoices = found ?? [];
        Notify();
    }

    /// <summary>連結: the span links to <paramref name="target"/> (links it overlapped are replaced). Saved with 儲存.</summary>
    public void ConfirmLink(NoteInfo? target)
    {
        if (target is null || LinkingAt is not { } at || !NoteEditable || at.Block >= NoteBlocks.Count) return;
        var b = NoteBlocks[at.Block];
        LinkingAt = null;
        LinkChoices = [];
        var targets = new Dictionary<NoteId, LinkTargetInfo>(LinkTargets) { [target.Id] = new LinkTargetInfo(target.Id, target.Title, target.Archived ? LinkState.Archived : LinkState.Ok) };
        LinkTargets = targets;
        Structural(() =>
        {
            var copy = b.Clone();
            copy.Links = [.. copy.Links.Where(l => l.End <= at.Start || l.Start >= at.End), new TextLink(at.Start, at.End, target.Id)];
            copy.Links.Sort((x, y) => x.Start.CompareTo(y.Start));
            NoteBlocks[at.Block] = copy;
        });
        SetMessage(_t("projects.done.linked"));
        Notify();
    }

    public void CancelLink()
    {
        LinkingAt = null;
        LinkChoices = [];
        Notify();
    }

    /// <summary>移除連結: block <paramref name="block"/>'s link number <paramref name="index"/>; the text stays.</summary>
    public void RemoveLink(int block, int index)
    {
        if (!NoteEditable || block < 0 || block >= NoteBlocks.Count || index < 0 || index >= NoteBlocks[block].Links.Count) return;
        var b = NoteBlocks[block];
        Structural(() =>
        {
            var copy = b.Clone();
            copy.Links.RemoveAt(index);
            NoteBlocks[block] = copy;
        });
        SetMessage(_t("projects.done.unlinked"));
        Notify();
    }

    /// <summary>Opens a linked note (or one in 反向連結); unsaved changes are asked about first. A missing one says so.</summary>
    public Task OpenLinked(NoteId note)
    {
        if (LinkTargets.TryGetValue(note, out var t) && t.State == LinkState.Missing) return Say("projects.need.link_missing");
        if (note == OpenNote?.Id) return Task.CompletedTask;
        return Guarded(() => LoadNote(note));
    }

    /// <summary>Reads what the open note's links point at and its 反向連結 (after it is opened, saved or renamed).</summary>
    private async Task LoadLinkInfo()
    {
        if (_service is not { } s || OpenNote is not { } note) return;
        var ids = NoteBlocks.SelectMany(b => b.Links).Select(l => l.Note).Distinct().ToList();
        var (targets, back) = await Task.Run(() => (s.Notes.LinkStates(ids), s.Notes.Backlinks(note.Id)));
        if (OpenNote?.Id != note.Id) return;
        var merged = new Dictionary<NoteId, LinkTargetInfo>(LinkTargets);
        bool changed = false;
        foreach (var (k, v) in targets)
        {
            changed |= !merged.TryGetValue(k, out var had) || had != v;
            merged[k] = v;
        }
        LinkTargets = merged;
        Backlinks = back.Ok ? back.Value : [];
        if (changed) NoteStructure++;        // the rows show the links' titles
        Notify();
    }

    // ------------------------------------------------------------------ 重新命名 (K5 A)

    public void StartRename()
    {
        if (OpenNote is null || !NoteEditable) return;
        Renaming = true;
        Notify();
    }

    public void CancelRename()
    {
        Renaming = false;
        Notify();
    }

    public async Task ConfirmRename(string? title)
    {
        if (_service is not { } s || OpenNote is not { } note || !Renaming) return;
        var r = await Call(() => s.Notes.Rename(note.Id, title ?? ""));
        if (r is null) { Notify(); return; }
        Renaming = false;
        if (OpenNote?.Id == note.Id) OpenNote = r;
        SetMessage(_t("projects.done.renamed"));
        await RefreshNoteList();
        Notify();
    }

    private void ClearLinkState()
    {
        LinkingAt = null;
        LinkChoices = [];
        LinkTargets = new Dictionary<NoteId, LinkTargetInfo>();
        Backlinks = [];
        Renaming = false;
    }
}
