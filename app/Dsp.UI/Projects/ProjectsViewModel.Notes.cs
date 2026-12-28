extern alias leafcore;

using System.Globalization;
using Avalonia.Media.Imaging;
using DuplexScanPDF.Dsp;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>What the note editor is asking (E4 A): nothing, 未儲存 before leaving the note, a conflict, or that
/// formatting will be dropped.</summary>
public enum NoteAsk { None, Unsaved, Conflict, MarksLost }

/// <summary>One block as the editor holds it (E3 A). An edited kind keeps its fields here and becomes a block again
/// through the <see cref="NoteEditing"/> helpers (same ID); any other block (picture, formula, unknown, a big table)
/// is <see cref="Original"/>, handed back as it was read.</summary>
public sealed class EditBlock
{
    public NoteBlock? Original { get; init; }
    public required string Kind { get; init; }
    public bool Editable { get; init; }
    public string Text { get; set; } = "";
    /// <summary>S6.15 (K6 A): links to notes on spans of <see cref="Text"/>; they move with the text as it is typed.</summary>
    public List<TextLink> Links { get; set; } = [];
    public int Level { get; set; } = 1;
    public bool Ordered { get; set; }
    public string Cite { get; set; } = "";
    public string Language { get; set; } = "";
    public List<string> Columns { get; set; } = [];
    public List<List<string>> Cells { get; set; } = [];
    /// <summary>A picture block's picture (at most 512 px wide), or why it cannot be shown.</summary>
    public Bitmap? Picture { get; set; }
    public string? PictureError { get; set; }
    /// <summary>S6.19: an audio block's file name and length (「會議.mp3，長度 12:34」), whether it plays here (WAV,
    /// MP3), or why it cannot be read.</summary>
    public string? AudioLabel { get; set; }
    public long AudioLengthMs { get; set; }
    public bool AudioPlayable { get; set; }
    public string? AudioError { get; set; }
    /// <summary>S6.83h (H11 A): a link block's file (its name and where it is), or why it cannot be found.</summary>
    public string? SourceLabel { get; set; }
    public string? SourcePath { get; set; }

    /// <summary>E3 A: a table up to this many cells is a grid of cells on the page; a bigger one (still at most 50
    /// columns and 500 rows) is edited as tab-separated text, one row per line.</summary>
    public const int MaxGridCells = 1000;

    public bool AsGrid => Kind == "table" && Columns.Count * Math.Max(1, Cells.Count) <= MaxGridCells;

    public static EditBlock From(NoteBlock b)
    {
        if (!NoteEditing.CanEdit(b)) return new EditBlock { Original = b, Kind = b.Kind };
        var e = new EditBlock { Original = b, Kind = b.Kind, Editable = true, Text = NoteEditing.Text(b, "text"), Links = [.. NoteEditing.Links(b)] };
        switch (b.Kind)
        {
            case "heading":
                e.Level = b.Data["level"] is System.Text.Json.Nodes.JsonValue l ? (l.TryGetValue<long>(out var lv) ? (int)lv : l.TryGetValue<int>(out var iv) ? iv : 1) : 1;
                break;
            case "list":
                e.Ordered = b.Data["ordered"]?.GetValue<bool>() == true;
                e.Text = string.Join("\n", (b.Data["items"]?.AsArray() ?? []).Select(n => n?.GetValue<string>() ?? ""));
                break;
            case "quote":
                e.Cite = NoteEditing.Text(b, "cite");
                break;
            case "code":
                e.Language = NoteEditing.Text(b, "language");
                break;
            case "table":
                e.Columns = (b.Data["columns"]?.AsArray() ?? []).Select(c => c?["name"]?.GetValue<string>() ?? "").ToList();
                e.Cells = (b.Data["rows"]?.AsArray() ?? []).Select(r => (r?.AsArray() ?? []).Select(c => c?.GetValue<string>() ?? "").ToList()).ToList();
                break;
        }
        return e;
    }

    /// <summary>A new, empty block of an edited kind.</summary>
    public static EditBlock New(string kind) => kind switch
    {
        "heading" => new EditBlock { Kind = kind, Editable = true, Text = "", Level = 2 },
        "table" => new EditBlock { Kind = kind, Editable = true, Columns = ["A", "B"], Cells = [["", ""]] },
        _ => new EditBlock { Kind = kind, Editable = true },
    };

    public NoteBlock ToBlock() => !Editable ? Original! : Kind switch
    {
        "paragraph" => NoteEditing.WithLinks(NoteEditing.Paragraph(Original, Text), Text, Links),
        "heading" => NoteEditing.WithLinks(NoteEditing.Heading(Original, Text, Level), Text, Links),
        "list" => NoteEditing.WithLinks(NoteEditing.List(Original, Ordered, Text), Text, Links),
        "quote" => NoteEditing.WithLinks(NoteEditing.Quote(Original, Text, Cite), Text, Links),
        "code" => NoteEditing.Code(Original, Text, Language),
        _ => NoteEditing.Table(Original, Columns, Cells.Select(r => (IReadOnlyList<string>)r).ToList()),
    };

    /// <summary>The text typed: the links move with it (S6.15).</summary>
    public void SetText(string text)
    {
        Links = [.. NoteEditing.Shift(Text, text ?? "", Links)];
        Text = text ?? "";
    }

    public EditBlock Clone() => new()
    {
        Original = Original, Kind = Kind, Editable = Editable, Text = Text, Links = [.. Links], Level = Level, Ordered = Ordered, Cite = Cite, Language = Language,
        Columns = [.. Columns], Cells = Cells.Select(r => r.ToList()).ToList(), Picture = Picture, PictureError = PictureError,
        AudioLabel = AudioLabel, AudioLengthMs = AudioLengthMs, AudioPlayable = AudioPlayable, AudioError = AudioError,
    };

    /// <summary>The table as tab-separated text: the column names, then one line per row.</summary>
    public string Tsv => string.Join("\n", new[] { string.Join("\t", Columns) }.Concat(Cells.Select(r => string.Join("\t", r))));

    /// <summary>Reads tab-separated text back: the first line is the column names; every row as wide as they are.</summary>
    public void SetTsv(string text)
    {
        var lines = (text ?? "").Replace("\r\n", "\n").Split('\n').ToList();
        while (lines.Count > 1 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        Columns = lines[0].Split('\t').ToList();
        Cells = lines.Skip(1).Select(l => l.Split('\t').Concat(Enumerable.Repeat("", Columns.Count)).Take(Columns.Count).ToList()).ToList();
    }
}

/// <summary>S6.11 (E1-E8 A, ADR-0030): the 專案 page's block note editor. The blocks are edited here, on the UI thread;
/// only 儲存 and the other commands call the core (on a pool thread). Nothing is saved without 儲存 (E4 A): a save from
/// an old version is a conflict, never an overwrite.</summary>
public sealed partial class ProjectsViewModel
{
    /// <summary>E3 A: block-level 復原 keeps at most this many steps, only while the note is open.</summary>
    public const int MaxUndo = 100;

    private readonly List<List<EditBlock>> _undo = [], _redo = [];
    private EditBlock? _lastTouched;
    private Func<Task>? _afterUnsaved;
    private bool _marksConfirmed;

    /// <summary>The open note as it was last read or saved; null = none open.</summary>
    public NoteInfo? OpenNote { get; private set; }
    public List<EditBlock> NoteBlocks { get; private set; } = [];
    public bool NoteDirty { get; private set; }
    /// <summary>Changes whenever the blocks are added, removed, moved or replaced (the page builds its rows again).</summary>
    public int NoteStructure { get; private set; }
    public NoteAsk Ask { get; private set; }
    /// <summary>A conflict: the version now stored and the blocks it changed since the one opened.</summary>
    public int ConflictRevision { get; private set; }
    public IReadOnlyList<BlockChange> ConflictChanges { get; private set; } = [];
    /// <summary>歷史: the versions, and the one being looked at with what differs from the current version.</summary>
    public IReadOnlyList<RevisionInfo>? NoteHistory { get; private set; }
    public int? ViewingRevision { get; private set; }
    public BlockDocument? ViewingDocument { get; private set; }
    public IReadOnlySet<Guid> ViewingChanged { get; private set; } = new HashSet<Guid>();
    /// <summary>提案: the proposals waiting; the one being looked at.</summary>
    public IReadOnlyList<ProposalInfo>? NoteProposals { get; private set; }
    public ProposalInfo? ViewingProposal { get; private set; }
    /// <summary>插入圖片: where the picture goes (the block index after which), while choosing it.</summary>
    public int? InsertingImageAt { get; private set; }
    /// <summary>The paragraphs whose formatting a save would drop (the page says so first).</summary>
    public IReadOnlyList<int> MarksLostAt { get; private set; } = [];
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public NoteLock NoteLock => OpenNote is { } n ? NoteEditing.LockOf(n) : NoteLock.None;
    public bool NoteEditable => OpenNote is not null && !ProjectArchived && NoteLock == NoteLock.None;

    /// <summary>Raised on the UI thread when a block's text changed (the editor shows 未儲存, 復原): lighter than <see cref="Changed"/>.</summary>
    public event Action? NoteEdited;

    /// <summary>Copies text to the clipboard; the page sets the system clipboard, tests a fake one.</summary>
    public Func<string, Task>? CopyText { get; set; }
    /// <summary>Copies a picture (its stored bytes) to the clipboard as a picture.</summary>
    public Func<byte[], Task>? CopyImage { get; set; }

    /// <summary>The image files of the folder open in 檔案 (插入圖片 chooses from them, E7 A).</summary>
    public IReadOnlyList<FileEntry> ImageFiles =>
        Listing?.Entries.Where(e => !e.IsFolder && NoteEditing.ImageExtensions.Contains(Path.GetExtension(e.Name).ToLowerInvariant())).ToList() ?? [];

    // ------------------------------------------------------------------ opening (E2 A)

    /// <summary>打開 a note. With unsaved changes in another note, asks first (E4 A).</summary>
    public Task OpenNoteAsync(NoteInfo? note)
    {
        if (note is null || note.Id == OpenNote?.Id) return Task.CompletedTask;
        return Guarded(() => LoadNote(note.Id));
    }

    /// <summary>S6.83h check (the user saw the old revision): 加到筆記 in 檔案總管 changed a note. If it is the open one and nothing is
    /// changed here, it is read again; with changes not saved it is left alone (saving then asks as any conflict does).</summary>
    public Task NoteChangedElsewhere(Guid note)
    {
        if (OpenNote is not { } open || open.Id.Value != note || NoteDirty) return Task.CompletedTask;
        return LoadNote(open.Id);
    }

    /// <summary>新增筆記 (E5 A): temp, 30 days, opened at once.</summary>
    public Task NewNote(string title)
    {
        if (Project is not { } p) return Say("projects.need.project");
        string name = (title ?? "").Trim();
        if (name.Length == 0) return Say("projects.need.note_title");
        return Guarded(async () =>
        {
            if (_service is not { } s) return;
            var made = await Call(() => s.Notes.Create(p.Id, name));
            if (made is null) { Notify(); return; }
            SetMessage(_t("projects.done.note"));
            await LoadSelected();
            Show(made);
            Notify();
        });
    }

    private async Task LoadNote(NoteId id)
    {
        if (_service is not { } s) return;
        var note = await Call(() => s.Notes.Open(id));
        if (note is null) { Notify(); return; }
        Show(note);
        Notify();
    }

    /// <summary>Shows <paramref name="note"/> as stored: its blocks, nothing unsaved, no history open.</summary>
    private void Show(NoteInfo note)
    {
        StopAudio();
        if (OpenNote?.Id != note.Id)
        {
            _fromNotes = null;
            Opened?.Invoke("note", note.ProjectId.Value, note.Id.Value);
        }
        OpenNote = note;
        NoteBlocks = note.Document.Blocks.Select(EditBlock.From).ToList();
        NoteDirty = false;
        _undo.Clear();
        _redo.Clear();
        _lastTouched = null;
        _marksConfirmed = false;
        Ask = NoteAsk.None;
        NoteHistory = null;
        ViewingRevision = null;
        ViewingDocument = null;
        NoteProposals = null;
        ViewingProposal = null;
        InsertingImageAt = null;
        MarksLostAt = [];
        ClearLinkState();
        ClearImportState();
        NoteStructure++;
        _ = LoadPictures(NoteBlocks);
        _ = LoadLinkInfo();
    }

    private void CloseNote()
    {
        StopAudio();
        OpenNote = null;
        _fromNotes = null;
        NoteBlocks = [];
        NoteDirty = false;
        _undo.Clear();
        _redo.Clear();
        Ask = NoteAsk.None;
        NoteHistory = null;
        NoteProposals = null;
        InsertingImageAt = null;
        ClearLinkState();
        ClearImportState();
        NoteStructure++;
    }

    /// <summary>Runs <paramref name="next"/> now, or after 儲存／放棄 when the open note has unsaved changes.</summary>
    private Task Guarded(Func<Task> next)
    {
        if (!NoteDirty) return next();
        _afterUnsaved = next;
        Ask = NoteAsk.Unsaved;
        Notify();
        return Task.CompletedTask;
    }

    /// <summary>The 未儲存 question: 0 = 儲存 (then go on), 1 = 放棄 (then go on), 2 = 取消 (stay).</summary>
    public async Task AnswerUnsaved(int choice)
    {
        var next = _afterUnsaved;
        _afterUnsaved = null;
        Ask = NoteAsk.None;
        if (choice == 2 || next is null)
        {
            Notify();
            return;
        }
        if (choice == 0)
        {
            await SaveNote();
            if (NoteDirty) return;          // not saved (a conflict, an error): stay on this note
        }
        else
        {
            NoteDirty = false;
        }
        await next();
    }

    // ------------------------------------------------------------------ editing (E3 A)

    /// <summary>The page changes a block's text or fields: 未儲存, and one 復原 step per block typed in. The step is
    /// taken before <paramref name="change"/>, so 復原 also takes back the first change in a block.</summary>
    public void Touched(EditBlock block, Action? change = null)
    {
        if (NoteEditable && !ReferenceEquals(_lastTouched, block)) Snapshot();
        change?.Invoke();
        if (!NoteEditable) return;
        _lastTouched = block;
        NoteDirty = true;
        _marksConfirmed = false;
        NoteEdited?.Invoke();
    }

    /// <summary>Adds an empty block of an edited kind after <paramref name="index"/> (-1 = at the top).</summary>
    public void AddBlock(int index, string kind)
    {
        if (!NoteEditable || !NoteEditing.EditableKinds.Contains(kind)) return;
        Structural(() => NoteBlocks.Insert(Math.Clamp(index + 1, 0, NoteBlocks.Count), EditBlock.New(kind)));
    }

    public void RemoveBlock(int index)
    {
        if (!NoteEditable || index < 0 || index >= NoteBlocks.Count) return;
        Structural(() => NoteBlocks.RemoveAt(index));
    }

    /// <summary>上移 (-1) or 下移 (+1).</summary>
    public void MoveBlock(int index, int delta)
    {
        int to = index + delta;
        if (!NoteEditable || index < 0 || index >= NoteBlocks.Count || to < 0 || to >= NoteBlocks.Count) return;
        Structural(() => (NoteBlocks[index], NoteBlocks[to]) = (NoteBlocks[to], NoteBlocks[index]));
    }

    /// <summary>A table's rows and columns: add or remove the last one (at least one column stays).</summary>
    public void TableRows(int index, int delta) => TableChange(index, b =>
    {
        if (delta > 0 && b.Cells.Count < NoteEditing.MaxEditRows) b.Cells.Add(Enumerable.Repeat("", b.Columns.Count).ToList());
        else if (delta < 0 && b.Cells.Count > 0) b.Cells.RemoveAt(b.Cells.Count - 1);
    });

    public void TableColumns(int index, int delta) => TableChange(index, b =>
    {
        if (delta > 0 && b.Columns.Count < NoteEditing.MaxEditColumns)
        {
            b.Columns.Add(((char)('A' + b.Columns.Count % 26)).ToString() + (b.Columns.Count >= 26 ? (b.Columns.Count / 26).ToString(CultureInfo.InvariantCulture) : ""));
            foreach (var r in b.Cells) r.Add("");
        }
        else if (delta < 0 && b.Columns.Count > 1)
        {
            b.Columns.RemoveAt(b.Columns.Count - 1);
            foreach (var r in b.Cells) r.RemoveAt(r.Count - 1);
        }
    });

    private void TableChange(int index, Action<EditBlock> change)
    {
        if (!NoteEditable || index < 0 || index >= NoteBlocks.Count || NoteBlocks[index] is not { Kind: "table", Editable: true } b) return;
        Structural(() =>
        {
            var copy = b.Clone();
            change(copy);
            NoteBlocks[index] = copy;
        });
    }

    private void Structural(Action change)
    {
        Snapshot();
        _lastTouched = null;
        change();
        NoteDirty = true;
        _marksConfirmed = false;
        NoteStructure++;
        Notify();
    }

    private void Snapshot()
    {
        _undo.Add(NoteBlocks.Select(b => b.Clone()).ToList());
        if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
        _redo.Clear();
    }

    /// <summary>復原: the blocks as they were before the last step (this session only, E3 A).</summary>
    public void Undo()
    {
        if (!NoteEditable || _undo.Count == 0) return;
        _redo.Add(NoteBlocks.Select(b => b.Clone()).ToList());
        NoteBlocks = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _lastTouched = null;
        NoteDirty = true;
        NoteStructure++;
        Notify();
    }

    public void Redo()
    {
        if (!NoteEditable || _redo.Count == 0) return;
        _undo.Add(NoteBlocks.Select(b => b.Clone()).ToList());
        NoteBlocks = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _lastTouched = null;
        NoteDirty = true;
        NoteStructure++;
        Notify();
    }

    /// <summary>The code language the page shows: the one picked, or the guess and where it came from (S6.5 CodeLanguage).</summary>
    public static LanguageGuess CodeGuess(EditBlock b) => CodeLanguage.Detect(b.Text, string.IsNullOrWhiteSpace(b.Language) ? null : b.Language.Trim().ToLowerInvariant());

    // ------------------------------------------------------------------ saving (E4 A)

    /// <summary>儲存: the next version from the one opened. Formatting about to be dropped is said first (press 儲存
    /// again); a newer version is a conflict, nothing overwritten.</summary>
    public async Task SaveNote()
    {
        if (_service is not { } s || OpenNote is not { } note || !NoteEditable) return;
        var lost = NoteBlocks.Select((b, i) => (b, i)).Where(x => x.b is { Editable: true, Kind: "paragraph" } && NoteEditing.LosesMarks(x.b.Original, x.b.Text))
            .Select(x => x.i).ToList();
        if (lost.Count > 0 && !_marksConfirmed)
        {
            MarksLostAt = lost;
            Ask = NoteAsk.MarksLost;
            _marksConfirmed = true;
            Notify();
            return;
        }
        var blocks = NoteBlocks.Select(b => b.ToBlock()).ToList();
        int baseRevision = note.Revision;
        ChangeBusy(+1);
        Result<NoteInfo> r;
        try { r = await Task.Run(() => s.Notes.Save(note.Id, baseRevision, blocks)); }
        finally { ChangeBusy(-1); }
        if (OpenNote?.Id != note.Id) return;
        if (r.Ok)
        {
            SetMessage(_t("projects.done.note_saved"));
            OpenNote = r.Value;
            // the saved blocks are the ones now stored: keep the editor's rows, with their new originals
            NoteBlocks = r.Value.Document.Blocks.Select((b, i) => i < NoteBlocks.Count && (NoteBlocks[i].Picture is not null || NoteBlocks[i].Kind == "audio")
                ? WithPicture(EditBlock.From(b), NoteBlocks[i]) : EditBlock.From(b)).ToList();
            NoteDirty = false;
            Ask = NoteAsk.None;
            MarksLostAt = [];
            _marksConfirmed = false;
            _lastTouched = null;
            NoteStructure++;
            // S6.15: the rows are built from the saved blocks at once; text typed into the old rows while the list was
            // read again went into blocks that were no longer the note's, and was lost
            Notify();
            await RefreshNoteList();
            _ = LoadLinkInfo();
            Notify();
            return;
        }
        if (ReferenceEquals(r.Failure!.Error, LeafErrors.RevisionConflict))
        {
            var now = await Call(() => s.Notes.Open(note.Id), quiet: true);
            ConflictRevision = now?.Revision ?? 0;
            ConflictChanges = now is null ? [] : await Call(() => s.Notes.Compare(note.Id, baseRevision, now.Revision), quiet: true) ?? [];
            Ask = NoteAsk.Conflict;
            SetMessage(ErrorText(r.Failure));
            Notify();
            return;
        }
        Ask = NoteAsk.None;
        _marksConfirmed = false;
        SetMessage(ErrorText(r.Failure));
        Notify();
    }

    private static EditBlock WithPicture(EditBlock e, EditBlock had)
    {
        e.Picture = had.Picture;
        e.PictureError = had.PictureError;
        if (e.Kind == "audio" && had.Kind == "audio") CopyAudioFacts(e, had);
        return e;
    }

    /// <summary>After a conflict: 載入最新版 (true: my changes are dropped) or 另存成新筆記 (false: mine become another note).</summary>
    public async Task ResolveNoteConflict(bool reload)
    {
        if (_service is not { } s || OpenNote is not { } note || Ask != NoteAsk.Conflict) return;
        Ask = NoteAsk.None;
        if (reload)
        {
            NoteDirty = false;
            SetMessage(_t("projects.done.note_reloaded"));
            await LoadNote(note.Id);
            return;
        }
        var blocks = NoteBlocks.Select(b => b.ToBlock()).ToList();
        string title = string.Format(CultureInfo.InvariantCulture, _t("projects.note.copy_title"), note.Title);
        if (title.Length > NoteStore.MaxTitle) title = title[..NoteStore.MaxTitle];
        var made = await Call(() => s.Notes.Create(note.ProjectId, title, blocks));
        if (made is null) { Ask = NoteAsk.Conflict; Notify(); return; }
        SetMessage(_t("projects.done.note_copy"));
        NoteDirty = false;
        await RefreshNoteList();
        Show(made);
        Notify();
    }

    /// <summary>格式會拿掉: 取消 keeps editing (the formatting stays until the text is changed back or saved).</summary>
    public void CancelAsk()
    {
        if (Ask == NoteAsk.MarksLost) _marksConfirmed = false;
        Ask = NoteAsk.None;
        MarksLostAt = [];
        Notify();
    }

    // ------------------------------------------------------------------ pinned and temp (E5 A)

    public Task PinNote() => SetNoteLifecycle(pin: true);

    public Task UnpinNote() => SetNoteLifecycle(pin: false);

    private async Task SetNoteLifecycle(bool pin)
    {
        if (_service is not { } s || OpenNote is not { } note) return;
        if (NoteDirty) { await Say("projects.need.saved"); return; }
        var r = await Call(() => pin ? s.Notes.Pin(note.Id) : s.Notes.Unpin(note.Id));
        if (r is not null)
        {
            SetMessage(_t(pin ? "projects.done.pinned" : "projects.done.unpinned"));
            OpenNote = r;
            await RefreshNoteList();
            Decided?.Invoke();
        }
        Notify();
    }

    // ------------------------------------------------------------------ S6.35 (Q3 A): the drafts of Leaf Chat

    /// <summary>The person decided about a draft or a proposal.</summary>
    public Action? Decided { get; init; }

    /// <summary>The open note is a draft of Leaf Chat (S6.83: or of an AI program) the person has not decided.</summary>
    public bool ChatDraft => OpenNote is { Archived: false, Lifecycle: Lifecycle.GeneratedDraft } n && leafcore::Leaf.Workspace.Extraction.ByAi(n.GeneratedBy) && !ProjectArchived;

    /// <summary>S6.83: the name of a paired AI program, by its pairing (null: not paired now).</summary>
    public Func<Guid, string?>? AiProgramName { get; init; }

    /// <summary>Who made it, as the note's head says it: an AI program by its name.</summary>
    public string Maker(string actor) => leafcore::Leaf.Workspace.Extraction.ProgramOf(actor) is { } pairing ? AiProgramName?.Invoke(pairing) ?? _t("ai.program.gone") : actor;

    /// <summary>不採用: out of the list; 等你決定 can bring it back.</summary>
    public async Task RefuseDraft()
    {
        if (_service is not { } s || OpenNote is not { } note || !ChatDraft) return;
        if (NoteDirty) { await Say("projects.need.saved"); return; }
        if (await Call(() => s.Notes.Refuse(note.Id)) is not null)
        {
            if (OpenNote?.Id == note.Id && !NoteDirty) CloseNote();
            SetMessage(_t("projects.done.draft_refused"));
            await RefreshNoteList();
            Decided?.Invoke();
        }
        Notify();
    }

    /// <summary>Leaf Chat wrote or took back something: the open project's list is read again, and nothing else changes.</summary>
    public async Task ChatWrote()
    {
        _worker?.Nudge();          // S6.36: perhaps an extraction
        if (_service is not { } s || !_polling || Project is not { } p) return;
        var id = p.Id;
        var content = await Call(() => s.Content(id), quiet: true);
        if (content is null || Project?.Id != id) return;
        Content = content;
        Notify();
    }

    // ------------------------------------------------------------------ history and proposals (E6 A)

    public async Task ShowHistory()
    {
        if (_service is not { } s || OpenNote is not { } note) return;
        NoteProposals = null;
        ViewingProposal = null;
        NoteHistory = await Call(() => s.Notes.History(note.Id)) ?? [];
        ViewingRevision = null;
        ViewingDocument = null;
        Notify();
    }

    /// <summary>Looks at version <paramref name="number"/>: its blocks, and which differ from the current version.</summary>
    public async Task ViewRevision(int number)
    {
        if (_service is not { } s || OpenNote is not { } note) return;
        var doc = await Call(() => s.Notes.Revision(note.Id, number));
        if (doc is null) return;
        var changes = await Call(() => s.Notes.Compare(note.Id, number, note.Revision)) ?? [];
        ViewingRevision = number;
        ViewingDocument = doc;
        ViewingChanged = changes.Where(c => c.Kind != ChangeKind.Moved).Select(c => c.BlockId).ToHashSet();
        Notify();
    }

    /// <summary>還原成這個版本: a new version with the old content (no version is removed). Unsaved changes are saved or dropped first.</summary>
    public Task RestoreRevision()
    {
        if (_service is not { } s || OpenNote is not { } note || ViewingRevision is not { } number || !NoteEditable) return Task.CompletedTask;
        if (NoteDirty) return Say("projects.need.saved");
        return RunNote(() => s.Notes.Restore(note.Id, number, note.Revision), "projects.done.restored");
    }

    public void CloseHistory()
    {
        NoteHistory = null;
        ViewingRevision = null;
        ViewingDocument = null;
        NoteProposals = null;
        ViewingProposal = null;
        Notify();
    }

    public async Task ShowProposals()
    {
        if (_service is not { } s || OpenNote is not { } note) return;
        NoteHistory = null;
        ViewingRevision = null;
        NoteProposals = await Call(() => s.Notes.Proposals(note.Id)) ?? [];
        ViewingProposal = null;
        Notify();
    }

    /// <summary>Looks at a proposal, beside the note it changes.</summary>
    public async Task ViewProposal(ProposalInfo? proposal)
    {
        var all = NoteProposals;
        int turn = ++_viewTurn;
        IReadOnlyList<CompareRow> rows = [];
        if (proposal is not null && _service is { } s && OpenNote is { } note)
        {
            // one that can no longer be accepted is compared with the version it was made for
            var old = proposal.BaseRevision == note.Revision ? note.Document : await Call(() => s.Notes.Revision(note.Id, proposal.BaseRevision)) ?? note.Document;
            rows = await Task.Run(() => ProposalCompare.Rows(old, proposal.Document, _t));
            if (turn != _viewTurn || all != NoteProposals) return;            // another one, or another note, meanwhile
        }
        (ViewingProposal, ViewingCompare) = (proposal, rows);
        Notify();
    }

    private int _viewTurn;

    /// <summary>S6.35 (Q4 A): 原來 and 改成 of the proposal looked at.</summary>
    internal IReadOnlyList<CompareRow> ViewingCompare { get; private set; } = [];

    /// <summary>The note changed after the proposal: it can only be rejected.</summary>
    public bool ProposalOutdated => ViewingProposal is { } p && OpenNote is { } n && p.BaseRevision != n.Revision;

    public Task AcceptProposal()
    {
        if (_service is not { } s || ViewingProposal is not { } p) return Task.CompletedTask;
        if (NoteDirty) return Say("projects.need.saved");
        return RunNote(() => s.Notes.Accept(p.Id), "projects.done.accepted");
    }

    public async Task RejectProposal()
    {
        if (_service is not { } s || ViewingProposal is not { } p) return;
        var r = await Call(() => s.Notes.Reject(p.Id));
        if (r is not null)
        {
            SetMessage(_t("projects.done.rejected_proposal"));
            Decided?.Invoke();
        }
        await ShowProposals();
    }

    /// <summary>A command that makes a new version: the note is shown as stored afterwards.</summary>
    private async Task RunNote(Func<Result<NoteInfo>> command, string doneKey)
    {
        var r = await Call(command);
        if (r is not null)
        {
            SetMessage(_t(doneKey));
            await RefreshNoteList();
            Show(r);
            Decided?.Invoke();
        }
        Notify();
    }

    private async Task RefreshNoteList()
    {
        if (_service is not { } s || Selected?.Project is not { } p) return;
        var id = p.Id;
        Content = await Call(() => s.Content(id), quiet: true) ?? Content;
    }

    // ------------------------------------------------------------------ pictures (E7 A)

    /// <summary>插入圖片 after block <paramref name="index"/>: the page lists the pictures of the folder open in 檔案.</summary>
    public Task StartInsertImage(int index)
    {
        if (!NoteEditable) return Task.CompletedTask;
        if (Listing is null) return Say("projects.need.image_folder");
        InsertingImageAt = index;
        Notify();
        return Task.CompletedTask;
    }

    public void CancelInsertImage()
    {
        InsertingImageAt = null;
        Notify();
    }

    /// <summary>The chosen picture becomes an artifact of the project, and a picture block (its description required).</summary>
    public async Task InsertImage(FileEntry? file, string alt)
    {
        if (_service is not { } s || OpenNote is not { } note || InsertingImageAt is not { } at || Root is not { } root || file is null) return;
        string text = string.IsNullOrWhiteSpace(alt) ? Path.GetFileNameWithoutExtension(file.Name) : alt.Trim();
        var art = await Call(() => s.Notes.InsertImage(note.ProjectId, root.Id, file));
        if (art is null) { Notify(); return; }
        if (OpenNote?.Id != note.Id) return;
        var block = new EditBlock { Original = NoteEditing.Image(art.Id, text), Kind = "image" };
        InsertingImageAt = null;
        Structural(() => NoteBlocks.Insert(Math.Clamp(at + 1, 0, NoteBlocks.Count), block));
        SetMessage(_t("projects.done.image"));
        await LoadPictures([block]);
        await RefreshNoteList();
        Notify();
    }

    /// <summary>Reads each picture block's picture off the UI thread, at most 512 px wide; one that cannot be read says so.</summary>
    private async Task LoadPictures(IReadOnlyList<EditBlock> blocks)
    {
        if (_service is not { } s) return;
        foreach (var b in blocks)
        {
            // S6.16: an SVG block's picture, drawn from its source (checked safe again on reading)
            if (b.Kind == "svg" && b.Original is { IsUnknown: false } svgBlock)
            {
                bool notHere = false;
                var drawn = await Task.Run(() =>
                {
                    var source = s.Notes.SvgSource(svgBlock);
                    if (!source.Ok) { notHere = NotHere(source.Failure); return (Bitmap?)null; }
                    try { return SvgPreview.Render(source.Value, PreviewWidth); }
                    catch (Exception e) when (e is not OutOfMemoryException) { return null; }
                });
                b.Picture = drawn;
                b.PictureError = drawn is null ? _t(notHere ? "projects.note.not_here" : "projects.note.image_error") : null;
                NoteEdited?.Invoke();
                continue;
            }
            // S6.83h (H11 A): a link block's file
            if (b.Kind == "source_embed" && b.Original is { IsUnknown: false } link)
            {
                var at = NoteEditing.Text(link, "source_ref") is { Length: > 7 } sref && LeafIds.TryParse<SourceId>(sref["source:".Length..], out var sid)
                    ? await Task.Run(() => (Result<string>?)s.SourcePath(sid)) : null;
                b.SourcePath = at is { Ok: true } found ? found.Value : null;
                b.SourceLabel = b.SourcePath is { } p ? Path.GetFileName(p) + "  ·  " + p : _t("projects.note.file.missing");
                NoteEdited?.Invoke();
                continue;
            }
            // S6.19: an audio block's file name, format and length (its header only)
            if (b.Kind == "audio")
            {
                await LoadAudio(b);
                continue;
            }
            if (b.Kind != "image" || b.Original is null || ArtifactOf(b.Original) is not { } id) continue;
            var r = await Task.Run(() =>
            {
                var bytes = s.Notes.ReadImage(id);
                return bytes.Ok ? (Decode(bytes.Value), (Failure?)null) : ((Bitmap?)null, bytes.Failure);
            });
            b.Picture = r.Item1;
            b.PictureError = r.Item1 is null ? _t(NotHere(r.Item2) ? "projects.note.not_here" : "projects.note.image_error") : null;
            NoteEdited?.Invoke();
        }
    }

    /// <summary>S6.83w (Q2 A): what the block points at is not on this computer (a note from another computer): 「這台電腦沒有這個檔案」.</summary>
    private static bool NotHere(Failure? f) => f?.Error == LeafErrors.RegistryNotFound || f is { Detail: "svg.ref" } && f.Error == LeafErrors.BlockInvalid;

    internal static ArtifactId? ArtifactOf(NoteBlock b) =>
        NoteEditing.Text(b, "artifact_ref") is { Length: > 9 } r && LeafIds.TryParse<ArtifactId>(r["artifact:".Length..], out var id) ? id : null;

    // ------------------------------------------------------------------ copying (E8 A)

    /// <summary>The block's copy formats: available, or not yet with the reason (V5.5 6.2).</summary>
    public static IReadOnlyList<CopyCapability> CopyFormats(EditBlock b) =>
        b.Kind == "image" ? [new CopyCapability(CopyFormat.Png, true, null)] : BlockCopy.Capabilities(b.ToBlock());

    /// <summary>複製: text kinds as plain text, a table as TSV (NOTE-02), code as its source, a picture as a picture.</summary>
    public static CopyFormat DefaultFormat(EditBlock b) => b.Kind switch
    {
        "table" => CopyFormat.Tsv,
        "formula" => CopyFormat.Latex,
        "graph" => CopyFormat.GraphJson,
        "svg" => CopyFormat.SvgSource,
        "image" => CopyFormat.Png,
        _ => CopyFormat.PlainText,
    };

    /// <summary>複製 or 複製為… block <paramref name="index"/>.</summary>
    public async Task CopyBlock(int index, CopyFormat? format = null)
    {
        if (index < 0 || index >= NoteBlocks.Count) return;
        var b = NoteBlocks[index];
        var f = format ?? DefaultFormat(b);
        if (b.Kind == "image")
        {
            if (_service is not { } s || b.Original is null || ArtifactOf(b.Original) is not { } id || CopyImage is null) return;
            var bytes = await Call(() => s.Notes.ReadImage(id));
            if (bytes is null) { Notify(); return; }
            await CopyImage(bytes);
            await Say("projects.done.copied");
            return;
        }
        // S6.16 (U7 A): an SVG is copied as its source, read from its artifact
        var r = f == CopyFormat.SvgSource && b.Original is { } svg && _service is { } store
            ? await Task.Run(() => store.Notes.SvgSource(svg))
            : BlockCopy.CopyAs(b.ToBlock(), f);
        if (!r.Ok)
        {
            SetMessage(ErrorText(r.Failure!));
            Notify();
            return;
        }
        if (CopyText is not null) await CopyText(r.Value);
        await Say("projects.done.copied");
    }
}
