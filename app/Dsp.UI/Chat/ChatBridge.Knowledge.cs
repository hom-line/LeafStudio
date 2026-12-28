extern alias leafcore;

using leafcore::Leaf.Artifacts;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Search;
using leafcore::Leaf.Workspace;
using DuplexScanPDF.Shell.UI.HomeChat;

namespace DuplexScanPDF.Shell.UI.Chat;

/// <summary>S6.46: what the home page's 知識庫 needs from the 專案 page's database, read only.</summary>
public sealed partial class ChatBridge
{
    /// <summary>K5 A: a card's passage now. "gone": the project is no longer open to Leaf Chat, or the note, artifact or source was taken out
    /// (archived, cancelled, refused); "changed": the note's block no longer has the words, a newer version of the source, an artifact no longer
    /// approved; "": as it was.</summary>
    internal async Task<string> CitationState(ChatCitation card)
    {
        // agy S6.46 #7: the grant as it is now, not as the settings page last read it
        if (_store is not { } store || !await Task.Run(() => store.MayRead(ProjectId.FromGuid(card.Project))).ConfigureAwait(false)) return "gone";
        var content = await Content(card.Project).ConfigureAwait(false);
        if (content is null) return "gone";
        var c = content;
        switch (card.Kind)
        {
            case "note":
                if (c.Notes.FirstOrDefault(n => n.Id.Value == card.Id) is not { Archived: false } note) return "gone";
                if (card.Block is not { } block || note.Document.Blocks.FirstOrDefault(b => b.Id == block) is not { } found) return "changed";
                return Squeeze(SearchText.BlockText(found)).Contains(Squeeze(card.Text), StringComparison.Ordinal) ? "" : "changed";
            case "artifact":
                return c.Artifacts.FirstOrDefault(a => a.Id.Value == card.Id) is not { } artifact ? "gone" : artifact.State == ArtifactState.Approved ? "" : "changed";
            default:
                if (c.Cancelled.Any(s => s.Id.Value == card.Id)) return "gone";
                return c.Sources.Any(s => s.Source.Id.Value == card.Id) ? "" : "changed";
        }
    }

    private (Guid Project, DateTime At, ProjectContent Content)? _cited;

    /// <summary>A project's content, read once for all the cards of a conversation (kept 10 seconds).</summary>
    private async Task<ProjectContent?> Content(Guid project)
    {
        if (_cited is { } was && was.Project == project && DateTime.UtcNow - was.At < TimeSpan.FromSeconds(10)) return was.Content;
        var content = await Ask(s => s.Content(ProjectId.FromGuid(project))).ConfigureAwait(false);
        if (!content.Ok) return null;
        _cited = (project, DateTime.UtcNow, content.Value);
        return content.Value;
    }

    private static string Squeeze(string text) => string.Concat(text.Where(ch => !char.IsWhiteSpace(ch)));

    /// <summary>K7 A: what counts in the knowledge base of a project open to Leaf Chat; null when it cannot be told.</summary>
    internal async Task<KnowledgeCount?> CountKnowledge(Guid project)
    {
        if (_store is not { } store) return null;
        var count = await Task.Run(() => store.CountKnowledge(ProjectId.FromGuid(project))).ConfigureAwait(false);
        return count.Ok ? count.Value : null;
    }

    /// <summary>K8 A: 重建索引, off the window's thread.</summary>
    internal async Task<bool> RebuildKnowledge() => (await Ask(s => s.Search.Rebuild()).ConfigureAwait(false)).Ok;
}
