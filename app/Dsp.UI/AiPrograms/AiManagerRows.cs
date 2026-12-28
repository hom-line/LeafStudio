extern alias leafcore;

using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

public enum AiManagerGroup
{
    Apps,
    Cli,
    /// <summary>Paired, but no program on this computer is known by its name.</summary>
    Others,
}

/// <summary>In the order they are sorted.</summary>
public enum AiManagerState
{
    Waiting,
    Running,
    Idle,
    /// <summary>S6.83 (H6 A): the person pressed 暫停.</summary>
    Paused,
    Offline,
}

/// <summary>S6.83: a project an AI program may use: by its own grant until <see cref="Until"/>, or (null) by one above it.</summary>
internal sealed record AiProjectLine(string Name, AiProjectAccess Access, DateTimeOffset? Until);

/// <summary>S6.83: the projects of a pairing and how much it added that waits for the person. S6.83b: <see cref="Files"/>: its changes of
/// files that wait (in the 工作台).</summary>
internal sealed record AiProjectsOf(IReadOnlyList<AiProjectLine> Lines, int Decide, int Files = 0)
{
    /// <summary>S6.83b-fix: the names of the projects it may see, by id ("D"), so 最後一次 says a project's name, not its id.</summary>
    public IReadOnlyDictionary<string, string> Names { get; init; } = new Dictionary<string, string>();

    public static readonly AiProjectsOf None = new([], 0);
}

/// <summary>One row (spec 1). <see cref="ByCall"/>: 執行中 because it called Leaf Studio in the last 10 seconds, not from the processor.</summary>
internal sealed record AiManagerRow(string Key, AiManagerGroup Group, AiSeenProgram Program, AiManagerState State, bool ByCall, AiPairing? Pairing, bool Connected, AiLinkUse? Today,
    AiProjectsOf? Projects = null);

/// <summary>S6.82c (spec 2-4): the programs on the computer and the ones paired with Leaf Studio, as one list. A connection belongs to
/// the program that started it (Windows says which process that is); one whose process is not
/// known is not guessed (a row of its own); one that is not connected stays with the
/// program it last belonged to (<c>known</c>: its row does not jump when it is disconnected), else it is found by its name.</summary>
internal sealed record AiManagerRows(IReadOnlyList<AiManagerRow> Rows, bool TodayPartial)
{
    public static readonly TimeSpan Recent = TimeSpan.FromSeconds(10);
    public const double Busy = 1;          // % of the whole computer

    public static AiManagerRows Of(AiSeen seen, IReadOnlyList<AiPairing> pairings, IReadOnlySet<Guid> connected, IReadOnlyList<(Guid Pairing, int Process)> processes,
        IReadOnlyDictionary<Guid, DateTimeOffset> last, AiLinkDay today, IReadOnlyList<string> waiting, DateTimeOffset now, IDictionary<Guid, string>? known = null,
        IReadOnlyDictionary<Guid, AiProjectsOf>? projects = null)
    {
        var of = new Dictionary<string, AiPairing>();
        var left = new List<AiPairing>();
        foreach (var p in pairings.OrderByDescending(p => connected.Contains(p.Id)).ThenByDescending(p => p.Seen ?? p.Made))
        {
            string? id = processes.Where(c => c.Pairing == p.Id).Select(c => seen.OwnerOf(c.Process)).FirstOrDefault(o => o is not null);
            if (id is not null && known is not null) known[p.Id] = id;
            id ??= connected.Contains(p.Id) ? null
                : known?.TryGetValue(p.Id, out string? was) == true && !of.ContainsKey(was) ? was
                : seen.Programs.Where(s => Named(s, p.Name) && !of.ContainsKey(s.Id)).OrderByDescending(s => s.Count > 0).ThenByDescending(s => s.Cli).FirstOrDefault()?.Id;
            if (id is null || !seen.Programs.Any(s => s.Id == id) || !of.TryAdd(id, p)) left.Add(p);
        }
        // who waits: the pairing of that name; else the program of that name that runs, a CLI first; else a row of its own
        var asked = new HashSet<string>();
        var unknown = new List<string>();
        foreach (string w in waiting)
        {
            string? key = of.Where(o => Same(o.Value.Name, w)).Select(o => o.Key).FirstOrDefault() ?? left.Where(p => Same(p.Name, w)).Select(p => p.Id.ToString("N")).FirstOrDefault()
                ?? seen.Programs.Where(s => Named(s, w) && !of.ContainsKey(s.Id)).OrderByDescending(s => s.Count > 0).ThenByDescending(s => s.Cli).FirstOrDefault()?.Id;
            if (key is null) unknown.Add(w);
            else asked.Add(key);
        }
        var rows = new List<AiManagerRow>();
        foreach (var s in seen.Programs) rows.Add(Row(s.Id, s.Cli ? AiManagerGroup.Cli : AiManagerGroup.Apps, s, of.GetValueOrDefault(s.Id), asked.Contains(s.Id)));
        foreach (var p in left) rows.Add(Row(p.Id.ToString("N"), AiManagerGroup.Others, Only(p.Name), p, asked.Contains(p.Id.ToString("N"))));
        foreach (string w in unknown) rows.Add(Row("asks:" + w, AiManagerGroup.Others, Only(w), null, true));
        return new(rows, today.Partial);

        AiManagerRow Row(string key, AiManagerGroup group, AiSeenProgram s, AiPairing? p, bool waits)
        {
            bool on = p is not null && connected.Contains(p.Id);
            bool called = on && last.TryGetValue(p!.Id, out var at) && (now - at).Duration() < Recent;
            var state = waits ? AiManagerState.Waiting : p is { Paused: true } ? AiManagerState.Paused
                : called || s.Cpu > Busy ? AiManagerState.Running : on || s.Count > 0 ? AiManagerState.Idle : AiManagerState.Offline;
            return new(key, group, s, state, called, p, on, p is null ? null : today.Programs.GetValueOrDefault(p.Name), p is null ? null : projects?.GetValueOrDefault(p.Id));
        }
    }

    private static AiSeenProgram Only(string name) => new("", name, false, false, "", 0, null, null, null, false, [name], null);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool Named(AiSeenProgram s, string name) => s.PairNames.Any(n => Same(n, name));
}
