namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S6.28 (P2 A): the sections the user opened or closed by hand, of the details column (S6.27) and of the left
/// pane, shared by the files view and the project view.</summary>
public sealed class SectionStore(IReadOnlyDictionary<string, bool>? saved = null, Action<IReadOnlyDictionary<string, bool>>? save = null)
{
    public IReadOnlyDictionary<string, bool> Values { get; private set; } = saved ?? new Dictionary<string, bool>();

    /// <summary>The user's choice, or <paramref name="otherwise"/>.</summary>
    public bool IsOpen(string section, bool otherwise = true) => Values.TryGetValue(section, out bool open) ? open : otherwise;

    public void Set(string section, bool open)
    {
        Values = new Dictionary<string, bool>(Values) { [section] = open };
        save?.Invoke(Values);
    }
}
