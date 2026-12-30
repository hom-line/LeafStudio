namespace DuplexScanPDF.Update;

/// <summary>V1.0.1 (U7 A): what LeafUpdate's window shows: the title, the version from and to (「V1.0.0 → V1.1.0」), the steps (each
/// done, now or still to come), how far in all (0-100), and the last line (what it does now, why it failed, that it went back).</summary>
public sealed record UpdateScreen(string Title, string? From, string? To, IReadOnlyList<string> Steps, int At, int Percent, string Line, bool Ended, bool Failed, bool Rtl)
{
    /// <summary>「V1.0.0 → V1.1.0」, or one of them alone, or "" (written as Leaf writes versions everywhere else).</summary>
    public string Versions => (Shown(From), Shown(To)) switch
    {
        ({ } a, { } b) => a + " \u2192 " + b,
        ({ } a, null) => a,
        (null, { } b) => b,
        _ => "",
    };

    /// <summary>A version as it is shown: 「V1.0.0」 (with one V, whether it had one or not).</summary>
    public static string? Shown(string? version) => string.IsNullOrWhiteSpace(version) ? null : "V" + version.Trim().TrimStart('V', 'v');

    /// <summary>Done (-1), now (0) or to come (1), for the step at <paramref name="i"/>.</summary>
    public int StateOf(int i) => Ended && !Failed || i < At ? -1 : i == At ? 0 : 1;
}

/// <summary>The steps of one run, as the window shows them; each change goes to the host.</summary>
internal sealed class ScreenSteps(UpdateRequest r, IUpdateHost host, string? from, string? to, IReadOnlyList<string> keys)
{
    private readonly string[] _steps = [.. keys.Select(k => r.Text(k))];
    private int _at = -1;
    private string _line = "";

    public UpdateScreen Now(bool ended = false, bool failed = false) => new(r.Text("title"), from, to, _steps, Math.Max(0, _at),
        ended && !failed ? 100 : Math.Max(0, _at) * 100 / _steps.Length, _line, ended, failed, r.Rtl);

    /// <summary>The step at <paramref name="i"/> begins.</summary>
    public void At(int i, string? line = null)
    {
        _at = Math.Clamp(i, 0, _steps.Length - 1);
        if (line is not null) _line = line;
        host.Show(Now());
    }

    public void End(string line, bool failed)
    {
        _line = line;
        host.Show(Now(ended: true, failed: failed));
    }
}
