extern alias leafcore;

using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Explorer;
using leafcore::Leaf.Contracts;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.29 (F2, F5, F6 A): the projects' 文件筆記 for the 筆記 page. Reads the catalog through
/// <see cref="ExplorerProjects"/>: it is never made here, and the local worker is not started. Only 新增 writes.</summary>
public sealed class ProjectNotes(ExplorerProjects projects, Func<string, string> text, Action<Guid, Guid> open) : IProjectNotes
{
    private const int PreviewLength = 240;
    private readonly object _gate = new();
    /// <summary>The words of each note at the version they were read from.</summary>
    private Dictionary<Guid, (int Revision, string Text)> _texts = [];

    public ProjectNoteList Read()
    {
        if (projects.Service() is not { } s) return new ProjectNoteList([], [], projects.HasCatalog);
        var tree = s.Tree(false);
        var all = s.Notes.AllNotes();
        if (!tree.Ok || !all.Ok) return new ProjectNoteList([], [], Failed: true);
        var choices = tree.Value.SelectMany(w => w.Projects.Select(p => new ProjectChoice(p.Project.Id.Value, w.Workspace.Name + "／" + p.Project.Name))).ToList();
        lock (_gate)
        {
            var texts = new Dictionary<Guid, (int Revision, string Text)>();
            var notes = new List<ProjectNote>();
            foreach (var n in all.Value)
            {
                if (_texts.TryGetValue(n.Id.Value, out var known) && known.Revision == n.Revision) texts[n.Id.Value] = known;
                // a note that cannot be read is listed by its title
                else if (s.Notes.TextOf(n.Id) is { Ok: true } read) texts[n.Id.Value] = known = (n.Revision, read.Value);
                else known = (0, "");
                string start = known.Text.Length <= PreviewLength ? known.Text : known.Text[..PreviewLength];
                notes.Add(new ProjectNote(n.Id.Value, n.ProjectId.Value, n.Project, n.Title, n.UpdatedAt, start, known.Text, n.Draft));
            }
            _texts = texts;
            return new ProjectNoteList(notes, choices, Failed: false);
        }
    }

    public (Guid? Id, string Problem) Create(Guid project, string title)
    {
        if (projects.Service() is not { } s) return (null, text("error.operation"));
        var made = s.Notes.Create(new ProjectId(project), title);
        if (made.Ok) return (made.Value.Id.Value, "");
        string key = "projects.error." + made.Failure!.Error.Code.ToLowerInvariant(), words = text(key);
        return (null, words == key ? text("error.operation") : words);
    }

    public void Open(Guid project, Guid note) => open(project, note);
}
