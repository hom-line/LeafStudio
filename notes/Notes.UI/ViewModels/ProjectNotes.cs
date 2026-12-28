using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>S6.29: a 文件筆記 of a project, as the list shows it. <see cref="Text"/> is what the search looks in.</summary>
public sealed record ProjectNote(Guid Id, Guid ProjectId, string Project, string Title, DateTimeOffset Modified, string Preview, string Text, bool Draft);

/// <summary>A project a new 文件筆記 can go to.</summary>
public sealed record ProjectChoice(Guid Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary><see cref="Failed"/>: there is a project database and it could not be read.</summary>
public sealed record ProjectNoteList(IReadOnlyList<ProjectNote> Notes, IReadOnlyList<ProjectChoice> Projects, bool Failed);

/// <summary>The projects' notes, given by Leaf Studio (the notes program has none). <see cref="Read"/> and
/// <see cref="Create"/> run off the UI thread; <see cref="Open"/> on it.</summary>
public interface IProjectNotes
{
    ProjectNoteList Read();
    /// <summary>The new note, or why there is none.</summary>
    (Guid? Id, string Problem) Create(Guid project, string title);
    void Open(Guid project, Guid note);
}

/// <summary>S6.29 (F1-F6 A): the 文件筆記 in 所有筆記, and 新增….</summary>
public sealed partial class AllNotesViewModel
{
    private IProjectNotes? _projectNotes;
    private ProjectNoteList _documents = new([], [], false);
    private List<NoteCardViewModel> _documentCards = [];
    private int _reading;

    /// <summary>Set once, by Leaf Studio. Null: no 文件筆記, no 新增…, as before.</summary>
    public IProjectNotes? ProjectNotes
    {
        get => _projectNotes;
        set { if (Set(ref _projectNotes, value)) Raise(nameof(HasProjectNotes)); }
    }
    public bool HasProjectNotes => _projectNotes is not null;
    public bool FilterHandwritten => _filter == NotesFilter.Handwritten;
    public bool FilterDocument => _filter == NotesFilter.Document;
    public bool DocumentsFailed => _documents.Failed;
    /// <summary>How many times the 文件筆記 were read (tests).</summary>
    public int DocumentReads { get; private set; }

    /// <summary>Reads the 文件筆記 again (each time the page is shown). The list changes only when they did.</summary>
    public async Task LoadDocumentsAsync()
    {
        if (_projectNotes is not { } source) return;
        int reading = ++_reading;
        ProjectNoteList now;
        try { now = await Task.Run(source.Read, _life.Token); }
        catch (OperationCanceledException) { return; }
        catch (ObjectDisposedException) { return; }          // the program is closing
        if (_life.IsCancellationRequested || reading != _reading) return;
        // a database that cannot be read just now: what was shown stays, with the message
        if (now.Failed) now = _documents with { Failed = true };
        bool same = now.Notes.SequenceEqual(_documents.Notes);
        _documents = now;
        DocumentReads++;
        Raise(nameof(DocumentsFailed));
        SetNewProjects();
        if (same) return;
        var old = _documentCards.ToDictionary(c => c.Document!);
        var time = _env.Now();
        _documentCards = now.Notes.Select(n => old.GetValueOrDefault(n) ?? new NoteCardViewModel(n, time) { Language = Language }).ToList();
        ApplyView();
    }

    private static bool Matches(ProjectNote note, string q) => NoteSearch.MatchesText(note.Title, q) || NoteSearch.MatchesText(note.Text, q);

    // ------------------------------------------------------------ 新增… (F5 A)
    private bool _newOpen, _newDocument, _making;
    private string _newTitle = "", _newProblem = "";
    private IReadOnlyList<ProjectChoice> _newProjects = [];
    private ProjectChoice? _newProject;

    public bool IsNewOpen { get => _newOpen; private set => Set(ref _newOpen, value); }
    public bool NewIsDocument
    {
        get => _newDocument;
        set { if (Set(ref _newDocument, value)) { NewProblem = ""; RaiseNew(); } }
    }
    public string NewTitle { get => _newTitle; set { if (Set(ref _newTitle, value ?? "")) NewProblem = ""; } }
    public IReadOnlyList<ProjectChoice> NewProjects { get => _newProjects; private set => Set(ref _newProjects, value); }
    public ProjectChoice? NewProject { get => _newProject; set { if (value is not null && Set(ref _newProject, value)) RaiseNew(); } }
    public string NewProblem { get => _newProblem; private set { if (Set(ref _newProblem, value)) Raise(nameof(HasNewProblem)); } }
    public bool HasNewProblem => _newProblem.Length > 0;
    public bool ShowNewProject => _newDocument && _newProjects.Count > 0;
    public bool CanMakeNew => !_making && (!_newDocument || _newProject is not null);
    /// <summary>Where it goes, or what is missing.</summary>
    public string NewHint => !_newDocument ? Tx("notes.new.folder", ImportTargetFolder)
        : Tx(_newProjects.Count > 0 ? "notes.new.temp" : "notes.new.no_project");

    private void RaiseNew()
    {
        Raise(nameof(NewHint));
        Raise(nameof(ShowNewProject));
        Raise(nameof(CanMakeNew));
    }

    private void SetNewProjects()
    {
        if (_documents.Projects.SequenceEqual(_newProjects)) return;
        var keep = _newProject;
        NewProjects = _documents.Projects;
        _newProject = _newProjects.FirstOrDefault(p => p.Id == keep?.Id) ?? _newProjects.FirstOrDefault();
        Raise(nameof(NewProject));
        RaiseNew();
    }

    public void OpenNew()
    {
        if (!HasProjectNotes) return;
        NewProblem = "";
        IsNewOpen = true;
        RaiseNew();
        _ = LoadDocumentsAsync();
    }

    public void CloseNew()
    {
        IsNewOpen = false;
        NewTitle = "";
        NewProblem = "";
    }

    /// <summary>建立, then opens the new note. A file that is there is never written over (<see cref="NewNote"/>).</summary>
    public async Task MakeNewAsync()
    {
        if (!CanMakeNew || !IsNewOpen) return;
        string title = NewTitle.Trim();
        if (title.Length == 0)
        {
            NewProblem = Tx("notes.new.need_title");
            return;
        }
        _making = true;
        RaiseNew();
        try
        {
            if (_newDocument)
            {
                var (source, project) = (_projectNotes!, _newProject!.Id);
                var (id, problem) = await Task.Run(() => source.Create(project, title));
                if (_life.IsCancellationRequested) return;
                if (id is not { } note)
                {
                    NewProblem = problem;
                    return;
                }
                bool here = IsNewOpen && IsGridOpen;          // went elsewhere meanwhile: it is in the list
                CloseNew();
                if (here) source.Open(project, note);
                else await LoadDocumentsAsync();
                return;
            }
            string folder = ImportTargetFolder;
            var made = await Task.Run(() => NewNote.Create(folder, title));
            if (_life.IsCancellationRequested) return;
            if (!made.Ok)
            {
                NewProblem = TxMessage(made.Text, made.Message);
                return;
            }
            CloseNew();
            await RescanAsync();
            if (IsGridOpen && _entries.FirstOrDefault(e => e.IsVerifiedNote && e.DocumentId == made.DocumentId) is { } entry) OpenEntry(entry);
            RaiseNoteCreated(made);
        }
        finally
        {
            _making = false;
            RaiseNew();
        }
    }
}
