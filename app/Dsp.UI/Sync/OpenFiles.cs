using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI.Sync;

/// <summary>S6.83u (spec _handoff/SYNC_S3_SPEC_zh_TW.md, W2 A, the user 2026-12-27): what each part of the program has open, told by that
/// part itself, so a sync asks all of them at once instead of only the notes centre. A part adds itself (<see cref="Add"/>) and is gone when
/// the returned handle is disposed; <paramref name="arrived"/> is called after a sync brought that kind of file from another computer.
/// UI thread only.</summary>
public sealed class OpenFiles
{
    public const string NotesKind = "notes";

    private sealed record Part(string Kind, Func<IEnumerable<(string Path, NoteOpen State)>> Files, Action? Arrived);
    private readonly List<Part> _parts = [];

    public IDisposable Add(string kind, Func<IEnumerable<(string Path, NoteOpen State)>> files, Action? arrived = null)
    {
        var part = new Part(kind, files, arrived);
        _parts.Add(part);
        return new Gone(() => _parts.Remove(part));
    }

    /// <summary>The files of <paramref name="kind"/> open now; one open in two places: the one with most to keep
    /// (<see cref="NoteOpen.Unsaved"/>, then <see cref="NoteOpen.Open"/>, then <see cref="NoteOpen.Shown"/>).</summary>
    public void Into(string kind, Dictionary<string, NoteOpen> open)
    {
        foreach (var part in _parts.ToList())
        {
            if (part.Kind != kind) continue;
            foreach (var (path, state) in part.Files())
            {
                string full;
                try { full = Path.GetFullPath(path); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
                if (!open.TryGetValue(full, out var had) || Rank(state) > Rank(had)) open[full] = state;
            }
        }
    }

    public static int Rank(NoteOpen state) => state switch { NoteOpen.Unsaved => 3, NoteOpen.Open => 2, NoteOpen.Shown => 1, _ => 0 };

    /// <summary>Files of <paramref name="kind"/> came from another computer: each part looks again.</summary>
    public void Arrived(string kind)
    {
        foreach (var part in _parts.ToList())
            if (part.Kind == kind) part.Arrived?.Invoke();
    }

    /// <summary>How many parts of <paramref name="kind"/> are there (tests).</summary>
    public int Count(string kind) => _parts.Count(p => p.Kind == kind);

    private sealed class Gone(Action gone) : IDisposable
    {
        private Action? _gone = gone;
        public void Dispose()
        {
            _gone?.Invoke();
            _gone = null;
        }
    }
}
