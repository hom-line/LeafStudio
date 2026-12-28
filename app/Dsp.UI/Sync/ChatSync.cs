using System.Text;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.HomeChat;

namespace DuplexScanPDF.Shell.UI.Sync;

/// <summary>S6.83t (spec _handoff/S6_83t_CHAT_SYNC_SPEC_zh_TW.md, C1–C7 all A, the user 2026-12-26): Leaf Chat's conversations travel like the
/// notes (one file each, only what changed, deletions to chat\_to_delete, the first sync asks). What is particular to a conversation: one that
/// only goes on from the other is the two as one, the newer title and folder kept (C2, C3); a real conflict's other version is a new
/// conversation of its own, its title ending 「（另一台電腦的版本 日期）」.</summary>
public static class ChatSync
{
    public const string Root = "~chat", StateFile = "chat_sync.json", ListFile = "chats.json", BlobPrefix = "c-";
    /// <summary>S6.LH4 (8, M12 A): the memory travels with the conversations, from chat\memory\ (me.json, &lt;project&gt;.json).</summary>
    public const string MemoryRoot = "~chatmem";

    /// <summary>The chat sync over <paramref name="folder"/> (the conversations' folder).</summary>
    public static NotesSync Create(string dataDir, string? folder, Func<string, string> copyTitle) => new(dataDir)
    {
        StateFile = StateFile, List = ListFile, BlobPrefix = BlobPrefix, Roots = () => [], Documents = "", Recursive = false,
        Fixed = folder is null ? [] : [(Root, folder), (MemoryRoot, Path.Combine(folder, ChatMemoryStore.FolderName))],
        Accept = rel => !rel.Contains('/') && rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            && (Guid.TryParse(rel[..^5], out _) || rel.Equals(ChatMemoryStore.MeFile, StringComparison.OrdinalIgnoreCase)),
        // S6.LH4 (M12 A): two copies of the memory are always joined item by item (never a conflict copy)
        Join = (mine, mineTime, theirs, theirTime) => (folder is null ? null : JoinMemory(mine, theirs, folder)) ?? Join(mine, mineTime, theirs, theirTime),
        ShownKeeps = true,          // CHAT_RISKS R3 (Q2 A)
        CopyOf = (path, data, mtime) => CopyOf(path, data, mtime, copyTitle),
        MoveAwayTo = path => folder is not null && (InMemory(path, folder) ? MemoryAway(path, folder)
            : Guid.TryParse(Path.GetFileNameWithoutExtension(path), out var id) && new ChatHistory(folder).Delete(id)),
    };

    private static bool InMemory(string path, string folder) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(Path.Combine(folder, ChatMemoryStore.FolderName)), StringComparison.OrdinalIgnoreCase);

    /// <summary>S6.LH4: a memory file deleted on the other computer goes to chat\_to_delete\ here (as the conversations do).</summary>
    private static bool MemoryAway(string path, string folder)
    {
        try
        {
            string bin = Path.Combine(folder, ChatHistory.ToDelete);
            Directory.CreateDirectory(bin);
            string target = Path.Combine(bin, "memory-" + Path.GetFileName(path));
            for (int n = 2; File.Exists(target); n++) target = Path.Combine(bin, "memory-" + Path.GetFileNameWithoutExtension(path) + "-" + n + ".json");
            File.Move(path, target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>S6.LH4 (8, M12 A): two memory files joined (null when these are not memory files); the words the join replaced go to
    /// chat\_to_delete\sync-&lt;time&gt;\memory\.</summary>
    public static byte[]? JoinMemory(byte[] mine, byte[] theirs, string folder)
    {
        JsonObject? mo, to;
        try { (mo, to) = (JsonNode.Parse(mine) as JsonObject, JsonNode.Parse(theirs) as JsonObject); }
        catch (System.Text.Json.JsonException) { return null; }
        if (ChatMemory.FromJson(mo) is not { } m || ChatMemory.FromJson(to) is not { } t || (string?)mo!["scope"] is not { } scope || (string?)to!["scope"] != scope) return null;
        if (scope != ChatMemory.Me && !Guid.TryParseExact(scope, "D", out _)) return null;
        var merged = ChatMemory.Merge(m, t, DateTimeOffset.Now, out var replaced);
        if (replaced.Count > 0)
            new ChatMemoryStore(folder).PutAway(replaced, scope, Path.Combine("sync-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture), "memory"));
        return Encoding.UTF8.GetBytes(ChatMemory.ToJson(merged, scope).ToJsonString());
    }

    private static ChatConversation? Read(byte[] data, out JsonObject? o)
    {
        o = null;
        try { o = JsonNode.Parse(data) as JsonObject; }
        catch (System.Text.Json.JsonException) { return null; }
        if (o is null || !Guid.TryParse((string?)o["id"], out var id)) return null;
        return ChatHistory.FromJson(id, o);
    }

    private static byte[] Bytes(ChatConversation c) => Encoding.UTF8.GetBytes(ChatHistory.ToJson(c).ToJsonString());

    /// <summary>C2, C3 A: when one's turns begin the other's (the same turns, then more), the longer, with the newer's title and folder;
    /// otherwise null (a conflict). CHAT_RISKS R3 (Q4 A): an answer is the same whichever of its versions is shown (as long as one is the
    /// longer, or the newer when as long). Q3 A: both answered the last answer again: one turn, both sides' versions.</summary>
    public static byte[]? Join(byte[] mine, double mineTime, byte[] theirs, double theirTime)
    {
        if (Read(mine, out var mo) is not { } m || Read(theirs, out var to) is not { } t || m.Id != t.Id) return null;
        var mt = (mo!["turns"] as JsonArray ?? []).Select(Key).ToList();
        var tt = (to!["turns"] as JsonArray ?? []).Select(Key).ToList();
        var (shortT, longT) = mt.Count <= tt.Count ? (mt, tt) : (tt, mt);
        var newer = mineTime >= theirTime ? m : t;
        ChatConversation longer;
        if (shortT.SequenceEqual(longT.Take(shortT.Count), StringComparer.Ordinal))
            longer = mt.Count > tt.Count ? m : mt.Count < tt.Count ? t : newer;
        else if (Merged(m, t, mt, tt) is { } merged) longer = merged;
        else return null;
        if (ReferenceEquals(longer, m) || ReferenceEquals(longer, t))
            if (ReferenceEquals(longer, newer) || longer.Title == newer.Title && longer.Folder == newer.Folder && longer.Named == newer.Named)
                return ReferenceEquals(longer, m) ? mine : theirs;
        return Bytes(longer with { Title = newer.Title, Folder = newer.Folder, Named = newer.Named, Updated = newer.Updated > longer.Updated ? newer.Updated : longer.Updated });
    }

    /// <summary>Q4 A: a turn as compared: one with versions by its versions alone (not which is shown, nor the shown one's words outside).</summary>
    private static string Key(JsonNode? turn)
    {
        if (turn is not JsonObject o || !o.ContainsKey("versions")) return turn?.ToJsonString() ?? "";
        var k = (JsonObject)o.DeepClone();
        foreach (var name in new[] { "shown", "text", "stopped", "broke", "done", "citations", "todos" }) k.Remove(name);
        return k.ToJsonString();
    }

    /// <summary>Q3 A: as many turns, the same but the last, an answer on both sides: one conversation whose last answer has both sides'
    /// versions (one of each, by its time, the newest shown; at most <see cref="ChatVersion.Max"/>, the oldest go). Otherwise null.</summary>
    private static ChatConversation? Merged(ChatConversation m, ChatConversation t, List<string> mt, List<string> tt)
    {
        int n = mt.Count;
        if (n == 0 || n != tt.Count || m.Turns.Count != n || t.Turns.Count != n || !mt.Take(n - 1).SequenceEqual(tt.Take(n - 1), StringComparer.Ordinal)) return null;
        ChatTurn a = m.Turns[^1], b = t.Turns[^1];
        if (a.Role != "assistant" || b.Role != "assistant" || a.Side is not null || b.Side is not null) return null;
        var all = new List<ChatVersion>();
        foreach (var v in VersionsOf(a).Concat(VersionsOf(b)))
            if (!all.Any(x => x.Text == v.Text && x.At == v.At)) all.Add(v);
        all = [.. all.Select((v, i) => (v, i)).OrderBy(x => x.v.At ?? DateTimeOffset.MinValue).ThenBy(x => x.i).Select(x => x.v)];
        if (all.Count > ChatVersion.Max) all.RemoveRange(0, all.Count - ChatVersion.Max);
        if (all.Count < 2) return null;
        var shown = all[^1];
        var turn = a with { Text = shown.Text, Stopped = shown.Stopped, Broke = shown.Broke, Done = shown.Done, Citations = shown.Citations, Todos = shown.Todos,
            Versions = all, Shown = all.Count - 1 };
        var basis = m.Updated >= t.Updated ? m : t;
        return basis with { Turns = [.. basis.Turns.Take(n - 1), turn] };
    }

    private static IEnumerable<ChatVersion> VersionsOf(ChatTurn turn) =>
        turn.Versions is { Count: >= 2 } v ? v : [new ChatVersion(turn.Text, turn.Stopped, turn.Broke, turn.Done, turn.Citations, Todos: turn.Todos)];

    /// <summary>A conflict's other version as a new conversation (a new id), its title ending 「（另一台電腦的版本 日期）」 (named: the title stays).</summary>
    public static (string Path, byte[] Data) CopyOf(string path, byte[] data, double mtime, Func<string, string> copyTitle)
    {
        string dir = Path.GetDirectoryName(path)!;
        var id = Guid.NewGuid();
        string date = DateTimeOffset.FromUnixTimeMilliseconds((long)(Math.Max(mtime, 0) * 1000)).ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        if (Read(data, out _) is not { } c) return (Path.Combine(dir, id.ToString("D") + ".json"), data);
        var copy = c with { Id = id, Title = c.Title + copyTitle(date), Named = true };
        return (Path.Combine(dir, id.ToString("D") + ".json"), Bytes(copy));
    }
}
