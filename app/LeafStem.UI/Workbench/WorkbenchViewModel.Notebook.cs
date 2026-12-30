using System.Collections.Concurrent;
using System.Text;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using LeafStem.Core.Models;
using LeafStem.Engine.Notebook;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Python;

namespace LeafStem.UI.Workbench;

/// <summary>S6.79: an open .ipynb as cells. Its text stays in the tab's document: what is changed here is written into it (while 編輯 is
/// on), so 存檔, the ● and what is kept after a crash work as for any file.</summary>
public sealed class NotebookState
{
    /// <summary>Null while it is read, or when it could not be read (<see cref="Bad"/>).</summary>
    public NotebookDocument? Model { get; internal set; }
    public bool Bad { get; internal set; }
    /// <summary>What is shown differs from the document (a run in 唯讀, a change not written yet).</summary>
    public bool Changed { get; internal set; }
    public NotebookCell? Running { get; internal set; }
    public bool Busy => Running is not null || RunningAll;
    public bool RunningAll { get; internal set; }
    /// <summary>Its Python is running (its variables are there).</summary>
    public bool HasPython => Kernel is not null;
    /// <summary>Text keys of each cell's notes (separated by a space).</summary>
    internal Dictionary<NotebookCell, string> Notes { get; } = [];
    internal Dictionary<NotebookCell, int> Sizes { get; } = [];
    internal TextDocument? From;
    internal ITextSourceVersion? Seen;
    internal int Reading;
    internal PersistentPythonKernelService? Kernel;
    internal int Number;          // the last [n]
    internal int Serial;
    internal bool AskedAll;
    internal int Writing;
    internal readonly ConcurrentQueue<(NotebookCell Cell, string Stream, string Text)> Incoming = new();
    internal int Posted;
    internal int Queued;          // characters waiting (at most about 1 MB: more is left out)
    internal int Overflow;
    internal string CellId = "";
    internal DocumentTab? Tab;

    public string NoteOf(NotebookCell cell) => Notes.GetValueOrDefault(cell, "");
}

public sealed partial class WorkbenchViewModel
{
    /// <summary>Pictures of one cell kept (N3 A, as in the panel).</summary>
    public const int MaxNotebookPlots = 20;

    private static readonly NotebookDocumentService _notebooks = new();
    private readonly Dictionary<DocumentTab, NotebookState> _nb = [];
    private int _nbSerial;

    /// <summary>A cell, or all of a notebook (null), changed: the page draws it again.</summary>
    public event Action<DocumentTab, NotebookCell?>? NotebookChanged;

    public static bool IsNotebook(DocumentTab tab) => tab.FullPath.EndsWith(".ipynb", StringComparison.OrdinalIgnoreCase);

    private void NotebookRaise(DocumentTab tab, NotebookCell? cell) => NotebookChanged?.Invoke(tab, cell);

    /// <summary>看原始文字 or the cells.</summary>
    public void SetRaw(DocumentTab tab, bool raw)
    {
        if (raw) FlushNotebook(tab);
        tab.Raw = raw;
        Raise(WorkbenchChange.Document);
    }

    /// <summary>V1.0.1 (U5 A): work goes on here: a command in the 終端機, a notebook's cell, a file being saved.</summary>
    public bool Busy => Running || _nb.Values.Any(n => n.Busy) || Tabs.Any(t => t.Saving);

    /// <summary>The cells of a notebook tab; read again (beside the window) when its document is another one or was changed elsewhere.</summary>
    public NotebookState? Notebook(DocumentTab tab)
    {
        if (!IsNotebook(tab) || tab.Document is not { } document) return null;
        if (!_nb.TryGetValue(tab, out var state)) _nb[tab] = state = new NotebookState { Serial = ++_nbSerial };
        bool fresh = ReferenceEquals(state.From, document) && state.Seen is { } seen && seen.BelongsToSameDocumentAs(document.Version) && seen.CompareAge(document.Version) == 0;
        if (!fresh && state.Writing == 0) _ = ParseNotebook(tab, state, document);
        return state;
    }

    private async Task ParseNotebook(DocumentTab tab, NotebookState state, TextDocument document)
    {
        var version = document.Version;
        if (state.Reading > 0 && ReferenceEquals(state.From, document) && state.Seen is { } seen && seen.BelongsToSameDocumentAs(version) && seen.CompareAge(version) == 0) return;
        int mine = ++state.Reading;
        (state.From, state.Seen) = (document, version);          // asked once for this text
        var text = document.CreateSnapshot();
        var (model, bad) = await Task.Run(() =>
        {
            try { return (_notebooks.Parse(text.Text), false); }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException or ArgumentException) { return ((NotebookDocument?)null, true); }
        });
        if (mine != state.Reading || !ReferenceEquals(tab.Document, document)) return;
        state.Reading = 0;
        if (tab.Pending) { tab.Pending = false; Raise(WorkbenchChange.Dirty); }
        if (state.Running is not null) state.Running = null;          // its cell is not shown any more; the run goes on, its output goes nowhere
        state.Model = model;
        state.Bad = bad;
        state.Changed = false;
        state.Notes.Clear();
        state.Sizes.Clear();
        NotebookRaise(tab, null);
        Raise(WorkbenchChange.Document);          // the page shows the cells, or the text when it could not be read
    }

    /// <summary>The person (or a run) changed what is shown: written into the document a little later, while 編輯 is on.</summary>
    internal void NotebookEdited(DocumentTab tab, bool soon = true)
    {
        if (!_nb.TryGetValue(tab, out var state)) return;
        state.Changed = true;
        if (!tab.Editing) return;
        if (!tab.Pending)
        {
            tab.Pending = true;          // ● and 存檔 at once; closing asks
            Raise(WorkbenchChange.Dirty);
        }
        if (!soon)
        {
            FlushNotebook(tab);
            return;
        }
        int mine = ++state.Writing;
        DispatcherTimer.RunOnce(() =>
        {
            if (mine == state.Writing) FlushNotebook(tab);
        }, TimeSpan.FromMilliseconds(300));
    }

    /// <summary>What is shown goes into the document (before 存檔, closing, 看原始文字, and a while after a change).</summary>
    internal void FlushNotebook(DocumentTab tab)
    {
        if (!_nb.TryGetValue(tab, out var state)) return;
        state.Writing = 0;
        bool pending = tab.Pending;
        try
        {
            if (!state.Changed || state.Model is not { } model || tab.Document is not { } document || !tab.Editing || EditProblem(tab) is not null) return;
            if (!ReferenceEquals(state.From, document)) return;          // the file was read again meanwhile
            // codex679 #5: the text was changed since it was read (看原始文字): that text wins; the cells are read again from it
            if (state.Seen is not { } seen || !seen.BelongsToSameDocumentAs(document.Version) || seen.CompareAge(document.Version) != 0)
            {
                state.Changed = false;
                return;
            }
            string json = _notebooks.Serialize(model);
            state.Changed = false;
            string had = document.Text;
            if (had != json)
            {
                // only the part that differs: undo keeps that, not the whole notebook twice
                int head = 0, most = Math.Min(had.Length, json.Length);
                while (head < most && had[head] == json[head]) head++;
                int tail = 0;
                while (tail < most - head && had[had.Length - 1 - tail] == json[json.Length - 1 - tail]) tail++;
                document.Replace(head, had.Length - head - tail, json.Substring(head, json.Length - head - tail));
            }
            state.Seen = document.Version;
        }
        finally
        {
            tab.Pending = false;
            if (pending) Raise(WorkbenchChange.Dirty);
        }
    }

    /// <summary>Its change not written yet is let go (放棄修改): the cells are read again from the file's text.</summary>
    private void NotebookForget(DocumentTab tab)
    {
        if (_nb.TryGetValue(tab, out var state))
        {
            state.Writing = 0;
            state.Changed = false;
            state.Seen = null;
        }
        if (!tab.Pending) return;
        tab.Pending = false;
        Raise(WorkbenchChange.Dirty);
    }

    private void NotebookDropped(DocumentTab tab)
    {
        if (!_nb.Remove(tab, out var state)) return;
        EndNotebook(state);
    }

    /// <summary>Its Python ends; a run of it still going on is not taken any more.</summary>
    private void EndNotebook(NotebookState state)
    {
        state.Serial = ++_nbSerial;          // never the number of another notebook
        state.Incoming.Clear();          // codex679 #15: what the ended run said goes nowhere
        state.Number = 0;          // S6.79b: a new Python counts from [1] (as Jupyter after a restart)
        var kernel = state.Kernel;
        state.Kernel = null;
        if (state.Running is { } cell) AddNote(state, cell, "workbench.python.stopped");
        state.Running = null;
        state.RunningAll = false;
        if (kernel is null) return;
        _ = Task.Run(kernel.Dispose);          // waiting for it to end can take a second
    }

    /// <summary>Another folder, the switch off, another python, the window closed: every notebook's Python ends.</summary>
    private void NotebooksEnd()
    {
        foreach (var (tab, state) in _nb.ToList())
        {
            bool was = state.Kernel is not null || state.Busy;
            EndNotebook(state);
            if (was) NotebookRaise(tab, null);
        }
    }

    internal static void AddNote(NotebookState state, NotebookCell cell, string key)
    {
        string had = state.NoteOf(cell);
        if (had.Length == 0) state.Notes[cell] = key;
        else if (!had.Split(' ').Contains(key)) state.Notes[cell] = had + " " + key;
    }

    // ------------------------------------------------------------------ changing the cells (only while 編輯 is on)
    /// <summary>The key of why the cells cannot be changed, or null.</summary>
    public string? NotebookEditProblem(DocumentTab tab) => !tab.Editing ? "workbench.nb.readonly" : EditProblem(tab);

    /// <summary>codex679 #6: the cells are being read again (the text was changed): the old ones are not changed or run.</summary>
    private bool Reading(DocumentTab tab) => Notebook(tab) is not { } state || state.Reading > 0 || state.Model is null;

    public NotebookCell? AddCell(DocumentTab tab, int at, NotebookCellKind kind)
    {
        if (NotebookEditProblem(tab) is { } problem) { Say(T(problem)); return null; }
        if (Reading(tab) || Notebook(tab)?.Model is not { } model) return null;
        var cell = new NotebookCell { CellKind = kind };
        model.Cells.Insert(Math.Clamp(at, 0, model.Cells.Count), cell);
        NotebookRaise(tab, null);
        NotebookEdited(tab, soon: false);
        return cell;
    }

    public void DeleteCell(DocumentTab tab, NotebookCell cell)
    {
        if (NotebookEditProblem(tab) is { } problem) { Say(T(problem)); return; }
        if (Reading(tab) || Notebook(tab) is not { Model: { } model } state || ReferenceEquals(state.Running, cell) || !model.Cells.Remove(cell)) return;
        state.Notes.Remove(cell);
        NotebookRaise(tab, null);
        NotebookEdited(tab, soon: false);
    }

    public void MoveCell(DocumentTab tab, NotebookCell cell, int by)
    {
        if (NotebookEditProblem(tab) is { } problem) { Say(T(problem)); return; }
        if (Reading(tab) || Notebook(tab)?.Model is not { } model) return;
        int at = model.Cells.IndexOf(cell), to = at + by;
        if (at < 0 || to < 0 || to >= model.Cells.Count) return;
        model.Cells.RemoveAt(at);
        model.Cells.Insert(to, cell);
        NotebookRaise(tab, null);
        NotebookEdited(tab, soon: false);
    }

    /// <summary>程式 ↔ 說明. A cell that becomes 說明 has no output.</summary>
    public void SetCellKind(DocumentTab tab, NotebookCell cell, NotebookCellKind kind)
    {
        if (NotebookEditProblem(tab) is { } problem) { Say(T(problem)); return; }
        if (Reading(tab) || Notebook(tab) is not { Model: { } model } state || !model.Cells.Contains(cell) || cell.CellKind == kind || ReferenceEquals(state.Running, cell)) return;
        cell.CellKind = kind;
        if (kind != NotebookCellKind.Code)
        {
            cell.Outputs.Clear();
            cell.ExecutionCount = null;
            state.Notes.Remove(cell);
        }
        NotebookRaise(tab, cell);
        NotebookEdited(tab, soon: false);
    }

    /// <summary>What was typed in a cell.</summary>
    public void SetCellSource(DocumentTab tab, NotebookCell cell, string text)
    {
        if (!tab.Editing || cell.Source == text || Reading(tab) || Notebook(tab)?.Model?.Cells.Contains(cell) != true) return;
        cell.Source = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        NotebookEdited(tab);
    }

    /// <summary>清除全部輸出 (in 唯讀 too: then only what is shown).</summary>
    public void ClearOutputs(DocumentTab tab)
    {
        if (Reading(tab) || Notebook(tab) is not { Model: { } model } state || state.Busy) return;
        foreach (var cell in model.Cells)
        {
            cell.Outputs.Clear();
            cell.ExecutionCount = null;
        }
        state.Notes.Clear();
        NotebookRaise(tab, null);
        NotebookEdited(tab, soon: false);
    }
}
