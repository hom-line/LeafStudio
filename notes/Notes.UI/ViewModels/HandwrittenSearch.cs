using DuplexScanPDF.Notes.Index;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>S6.30 (G2, G3 A): looks for words in the notes folders without the notes page. It starts from the notes' index
/// file and reads what changed since; nothing is written. One search at a time, off the UI thread.</summary>
public sealed class HandwrittenSearch(NotesEnvironment env)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(5);
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);          // sha -> searchable text
    private IReadOnlyList<NoteIndexEntry>? _entries;
    private string _roots = "";
    private long _read;

    /// <summary>The notes that have every term: first (<paramref name="found"/> is called) those whose title or preview has
    /// them, then, with <paramref name="content"/>, those whose text has. Newest first.</summary>
    public IReadOnlyList<NoteIndexEntry> Find(IReadOnlyList<string> terms, bool content, Action<IReadOnlyList<NoteIndexEntry>> found, CancellationToken cancel)
    {
        lock (_gate)
        {
            cancel.ThrowIfCancellationRequested();
            var entries = Entries(cancel);
            var hits = entries.Where(e => terms.All(t => content ? NoteSearch.MatchesEntry(e, t) : e.Title.Contains(t, StringComparison.OrdinalIgnoreCase)))
                .ToHashSet();
            IReadOnlyList<NoteIndexEntry> Now() => entries.Where(hits.Contains).ToList();
            if (!content) return Now();
            found(Now());
            foreach (var e in entries)
            {
                cancel.ThrowIfCancellationRequested();
                if (e.IsVerifiedNote && !hits.Contains(e) && TextOf(e) is { } text && terms.All(t => NoteSearch.MatchesText(text, t))) hits.Add(e);
            }
            return Now();
        }
    }

    private IReadOnlyList<NoteIndexEntry> Entries(CancellationToken cancel)
    {
        var roots = env.LoadRoots();
        string key = string.Join("|", roots);
        if (_entries is { } known && key == _roots && TimeProvider.System.GetElapsedTime(_read) < Fresh) return known;
        _entries = NotesIndexer.Refresh(roots, _entries ?? NotesIndexStore.LoadOrEmpty(env.IndexPath, out _), null, cancel).Entries;
        _roots = key;
        _read = TimeProvider.System.GetTimestamp();
        return _entries;
    }

    private string? TextOf(NoteIndexEntry e)
    {
        if (_texts.TryGetValue(e.Sha256, out string? text)) return text;
        try { return _texts[e.Sha256] = NoteSearch.SearchableText(NoteFiles.LoadVerified(e).Document); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>What <see cref="AllNotesViewModel.OpenPathAsync"/> did. Held: something open there is not saved, or still runs;
/// it was left as it is, with its own question where it has one.</summary>
public enum NoteOpening { Opened, Held, Missing }

/// <summary>S6.30 (G4 A): opening a note from outside the notes page.</summary>
public sealed partial class AllNotesViewModel
{
    /// <summary>True when the open note, import or export must not be closed now: it asks (handwriting), says to stop the
    /// recording first, or is being edited.</summary>
    public bool HoldsOpen()
    {
        if (Import is { IsBusy: true } || Exchange is { IsBusy: true }) return true;
        if (Detail is not { } d) return false;
        if (d.IsRecording || d.HasUnsavedInk)
        {
            d.InkEditor!.Done();
            return true;
        }
        return d.IsEditing || d.IsSaving || d.InkEditor is { IsSaving: true };
    }

    /// <summary>Opens the note or board at <paramref name="path"/>, reading the folders again when it is not known yet.</summary>
    public async Task<NoteOpening> OpenPathAsync(string path)
    {
        if (Detail is { } open && Same(open.Entry.Path, path)) return NoteOpening.Opened;
        if (HoldsOpen()) return NoteOpening.Held;
        var before = Detail;
        NoteIndexEntry? Find() => _entries.FirstOrDefault(e => Same(e.Path, path));
        while (IsLoading) await Task.Delay(30);
        // as the file is now: an entry of an older scan would not open
        if (Find() is not { } known || !Current(known)) await RescanAsync();
        if (_life.IsCancellationRequested) return NoteOpening.Held;
        if (Find() is not { } entry) return NoteOpening.Missing;
        if (!ReferenceEquals(before, Detail) || HoldsOpen()) return NoteOpening.Held;          // something else was opened meanwhile
        bool board = entry.Kind is ".tncanvas" or ".canvas";
        if (board && Canvas is { } canvas)
        {
            if (Same(canvas.Path, path))
            {
                Detail = null;
                return NoteOpening.Opened;
            }
            if (canvas.Session.IsDirty && !canvas.IsReadOnly)
            {
                Detail = null;
                canvas.BackCommand.Execute(null);
                return NoteOpening.Held;
            }
        }
        Graph = null;
        Import = null;
        Exchange = null;
        if (board) await OpenBoardAsync(entry);
        else OpenEntry(entry);
        return NoteOpening.Opened;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool Current(NoteIndexEntry e)
    {
        var file = new FileInfo(e.Path);
        return file.Exists && file.Length == e.Size && file.LastWriteTimeUtc.Ticks == e.MtimeUtcTicks;
    }
}
