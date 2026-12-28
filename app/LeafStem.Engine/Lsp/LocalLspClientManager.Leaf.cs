// S6.75 (spec _handoff/S6_75_LSP_SPEC_zh_TW.md): what the workbench asks of the manager beside Stem's own.
using System.Collections.Concurrent;

namespace LeafStem.Engine.Lsp;

public sealed partial class LocalLspClientManager
{
    /// <summary>A server that ended by itself this often is not started again (spec 3).</summary>
    public const int MostCrashes = 3;

    /// <summary>S6.77 (Q3 A #7): a request given up after this long without an answer counts as missed; this many in a row end the server.</summary>
    internal static readonly TimeSpan NoAnswer = TimeSpan.FromSeconds(1.5);
    internal const int MostMissed = 3;
    /// <summary>At most this many problems of a file are read from one message, each at most <see cref="MostMessage"/> characters.</summary>
    public const int MostDiagnostics = 2000, MostMessage = 2000;

    private volatile bool _closed;          // put away: nothing is started again

    private static string Short(string message) => message.Length <= MostMessage ? message : message[..MostMessage] + "…";

    private readonly ConcurrentDictionary<string, string> _problems = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _crashes = new(StringComparer.Ordinal);
    private int _refused;

    /// <summary>A server asked to change files and was told no (L8 A).</summary>
    public event EventHandler? EditRefused;

    /// <summary>How often a server asked to change files.</summary>
    public int RefusedEdits => Volatile.Read(ref _refused);

    /// <summary>Why the group has no server (<see cref="LspProblem"/>), or null.</summary>
    public string? ProblemOf(string group) => _problems.TryGetValue(group, out string? p) ? p : null;

    /// <summary>The name of the group's running server, or null.</summary>
    public string? ServerOf(string group) => _ready.TryGetValue(group, out var s) ? s.ServerName : null;

    /// <summary>Whether the group's server was opened this file.</summary>
    public bool Has(string filePath)
    {
        var session = SessionFor(filePath);
        return session is not null && session.OpenDocs.ContainsKey(Path.GetFullPath(filePath));
    }

    private void Crashed(string group)
    {
        if (_crashes.AddOrUpdate(group, 1, (_, n) => n + 1) >= MostCrashes) MarkFailed(group, LspProblem.Crashed);
    }

    private void Refused(string group)
    {
        Interlocked.Increment(ref _refused);
        EditRefused?.Invoke(this, EventArgs.Empty);
    }
}
