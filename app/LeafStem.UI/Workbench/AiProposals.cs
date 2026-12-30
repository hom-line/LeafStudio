namespace LeafStem.UI.Workbench;

/// <summary>S6.83b: a change of a file that an AI program proposed, waiting for the person. <see cref="BaseStamp"/>: the file's SHA-256
/// (hex) it was made for; null: a new file. <see cref="Text"/>: the whole file as it would be.</summary>
public sealed record AiProposal(Guid Id, string Program, string Path, string? BaseStamp, string Why, DateTimeOffset Made);

/// <summary>S6.83b (spec 5, I4 A): what the AI programs proposed, as the 工作台 sees it. Leaf Studio gives it; the 工作台 shows the changes
/// under its folder and writes one only when the person presses 同意.</summary>
public interface IAiProposals
{
    /// <summary>The waiting changes of files under <paramref name="root"/>, oldest first. Not on the window's thread is fine.</summary>
    IReadOnlyList<AiProposal> Waiting(string root);

    /// <summary>The whole new text; null: it is gone (decided meanwhile, or lost).</summary>
    string? Text(Guid id);

    /// <summary>It was written (同意). False: it no longer waited.</summary>
    bool Accepted(Guid id);

    /// <summary>不同意. False: it no longer waited.</summary>
    bool Refused(Guid id);

    /// <summary>It cannot be written any more: the file is not what it was made for.</summary>
    void Void(Guid id, string why);

    /// <summary>S6.LH5 (G6 A): what the file was right after 同意 wrote it (SHA-256, hex).</summary>
    void Written(Guid id, string stamp) { }

    /// <summary>Something was proposed or decided (on any thread).</summary>
    event Action? Changed;
}
