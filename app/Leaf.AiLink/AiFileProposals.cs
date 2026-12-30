using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Leaf.Bridge;

/// <summary>S6.83b: where a proposed change of a file stands. Only <see cref="Waiting"/> can be decided.</summary>
public enum AiProposalState { Waiting, Accepted, Refused, Void }

/// <summary>S6.83b: a change of a file an AI program proposed. <see cref="Folder"/>: the folder it was given that the file is in.
/// <see cref="BaseStamp"/>: the file's SHA-256 (hex) when it was proposed; null: a new file. <see cref="Note"/>: why it became void.
/// <see cref="Written"/> (S6.LH5, G6 A): the file's SHA-256 right after 同意 wrote it.</summary>
public sealed record AiFileProposal(Guid Id, Guid Pairing, string Program, string Folder, string Path, string? BaseStamp, string Why, DateTimeOffset Made,
    AiProposalState State = AiProposalState.Waiting, string? Note = null, DateTimeOffset? Decided = null, string? Written = null);

/// <summary>S6.83b (spec 7, I6, I7 A): the proposed changes, in a folder of their own: index.json (without the texts) and one .txt for
/// each waiting change (its whole new text). At most <see cref="MostWaiting"/> wait in one given folder; the last <see cref="MostKept"/>
/// decided ones are kept, without their texts, so that the program can see what was decided. Another Leaf Studio may write it too:
/// read again when the index changed.</summary>
public sealed class AiFileProposalStore(string folder)
{
    public const int MostWaiting = 20, MostKept = 200;
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly object _gate = new();
    private List<AiFileProposal> _all = [];
    private DateTime _stamp = DateTime.MinValue;
    private string Index => System.IO.Path.Combine(folder, "index.json");
    private string TextOf(Guid id) => System.IO.Path.Combine(folder, id.ToString("N") + ".txt");

    /// <summary>Something was added or decided (on any thread).</summary>
    public event Action? Changed;

    public IReadOnlyList<AiFileProposal> All()
    {
        lock (_gate) return [.. Fresh()];
    }

    /// <summary>The changes waiting for the person under <paramref name="root"/> (a folder the 工作台 shows), oldest first.</summary>
    public IReadOnlyList<AiFileProposal> Waiting(string root) => [.. All().Where(p => p.State == AiProposalState.Waiting && Under(p.Path, root)).OrderBy(p => p.Made)];

    /// <summary>The whole new text of a waiting change; null when it is not there (decided, or its file lost).</summary>
    public string? Text(Guid id)
    {
        try { return File.Exists(TextOf(id)) ? File.ReadAllText(TextOf(id), Utf8) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Adds a waiting change; false: <see cref="MostWaiting"/> already wait in its folder.</summary>
    public bool Add(AiFileProposal p, string text)
    {
        lock (_gate)
        {
            var all = Fresh();
            if (all.Count(x => x.State == AiProposalState.Waiting && string.Equals(x.Folder, p.Folder, StringComparison.OrdinalIgnoreCase)) >= MostWaiting) return false;
            Directory.CreateDirectory(folder);
            File.WriteAllText(TextOf(p.Id), text, Utf8);
            Save([.. all, p with { State = AiProposalState.Waiting, Note = null, Decided = null }]);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>同意 (I7 A: then every other change of that file waiting is void: it was made for what the file was), 不同意, or void.
    /// False: it no longer waits.</summary>
    public bool Decide(Guid id, AiProposalState to, string? note, DateTimeOffset now)
    {
        lock (_gate)
        {
            var all = Fresh();
            var p = all.FirstOrDefault(x => x.Id == id);
            if (p is not { State: AiProposalState.Waiting } || to == AiProposalState.Waiting) return false;
            var next = all.Select(x => x.Id == id ? x with { State = to, Note = note, Decided = now }
                : to == AiProposalState.Accepted && x.State == AiProposalState.Waiting && string.Equals(x.Path, p.Path, StringComparison.OrdinalIgnoreCase)
                    ? x with { State = AiProposalState.Void, Note = "another change of this file was accepted", Decided = now } : x).ToList();
            Save(next);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>S6.LH5 (G6 A): what the file was right after 同意 wrote it (还原 puts it back only while it is still that). False: not accepted.</summary>
    public bool SetWritten(Guid id, string stamp)
    {
        lock (_gate)
        {
            var all = Fresh();
            if (all.FirstOrDefault(x => x.Id == id) is not { State: AiProposalState.Accepted }) return false;
            Save([.. all.Select(x => x.Id == id ? x with { Written = stamp } : x)]);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Every waiting change <paramref name="which"/> takes becomes void (the folder was taken back, the pairing revoked).</summary>
    public int Void(Func<AiFileProposal, bool> which, string note, DateTimeOffset now)
    {
        int n;
        lock (_gate)
        {
            var all = Fresh();
            n = all.Count(x => x.State == AiProposalState.Waiting && which(x));
            if (n == 0) return 0;
            Save([.. all.Select(x => x.State == AiProposalState.Waiting && which(x) ? x with { State = AiProposalState.Void, Note = note, Decided = now } : x)]);
        }
        Changed?.Invoke();
        return n;
    }

    // ------------------------------------------------------------------ the files

    /// <summary>Under _gate.</summary>
    private List<AiFileProposal> Fresh()
    {
        DateTime stamp;
        try { stamp = File.Exists(Index) ? File.GetLastWriteTimeUtc(Index) : DateTime.MinValue; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return _all; }
        if (stamp == _stamp && stamp != DateTime.MinValue) return _all;
        _stamp = stamp;
        _all = Load();
        return _all;
    }

    private List<AiFileProposal> Load()
    {
        try
        {
            if (!File.Exists(Index) || JsonNode.Parse(File.ReadAllText(Index, Utf8)) is not JsonObject root || root["proposals"] is not JsonArray list) return [];
            static string? S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            static DateTimeOffset? D(JsonNode? n) => DateTimeOffset.TryParse(S(n), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
            var found = new List<AiFileProposal>();
            foreach (var o in list.OfType<JsonObject>())
            {
                if (!Guid.TryParse(S(o["id"]), out var id) || !Guid.TryParse(S(o["pairing"]), out var pairing) || S(o["folder"]) is not { Length: > 0 } f || S(o["path"]) is not { Length: > 0 } path
                    || !Enum.TryParse<AiProposalState>(S(o["state"]), true, out var state) || D(o["made"]) is not { } made) continue;
                found.Add(new(id, pairing, S(o["program"]) ?? "", f, path, S(o["base"]), S(o["why"]) ?? "", made, state, S(o["note"]), D(o["decided"]), S(o["written"])));
            }
            return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return []; }
    }

    /// <summary>Under _gate. The newest decided ones are kept; a decided one's text goes.</summary>
    private void Save(List<AiFileProposal> all)
    {
        var kept = all.Where(p => p.State == AiProposalState.Waiting).Concat(all.Where(p => p.State != AiProposalState.Waiting).OrderByDescending(p => p.Decided ?? p.Made).Take(MostKept))
            .OrderBy(p => p.Made).ToList();
        var list = new JsonArray();
        foreach (var p in kept)
            list.Add(new JsonObject
            {
                ["id"] = p.Id.ToString("D"), ["pairing"] = p.Pairing.ToString("D"), ["program"] = p.Program, ["folder"] = p.Folder, ["path"] = p.Path, ["base"] = p.BaseStamp,
                ["why"] = p.Why, ["made"] = p.Made.ToString("O", CultureInfo.InvariantCulture), ["state"] = p.State.ToString().ToLowerInvariant(), ["note"] = p.Note,
                ["decided"] = p.Decided?.ToString("O", CultureInfo.InvariantCulture),
            });
        // S6.LH5: only when there is one (an older Leaf Studio reads the file as it did)
        foreach (var (o, p) in list.OfType<JsonObject>().Zip(kept)) if (p.Written is { } w) o["written"] = w;
        Directory.CreateDirectory(folder);
        string temp = Index + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, new JsonObject { ["version"] = 1, ["proposals"] = list }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), Utf8);
            File.Move(temp, Index, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        _all = kept;
        _stamp = File.GetLastWriteTimeUtc(Index);
        foreach (var p in all.Where(p => p.State != AiProposalState.Waiting))
            try { File.Delete(TextOf(p.Id)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static bool Under(string path, string root)
    {
        string f = System.IO.Path.TrimEndingDirectorySeparator(root);
        return string.Equals(path, f, StringComparison.OrdinalIgnoreCase) || path.StartsWith(f.EndsWith(System.IO.Path.DirectorySeparatorChar) ? f : f + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
