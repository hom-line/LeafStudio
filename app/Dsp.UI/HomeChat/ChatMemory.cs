extern alias leafcore;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.LH4 (spec _handoff/S6_LH4_CHAT_MEMORY_SPEC_zh_TW.md, M1–M14 all A, the user 2026-12-27): one thing Leaf Chat remembers.
/// <see cref="By"/> "me" (the person wrote it) or "ai" (the model proposed it and the person agreed); <see cref="On"/> false: kept but not given.</summary>
public sealed record ChatMemoryItem(Guid Id, string Text, bool On, string By, DateTimeOffset At, DateTimeOffset Changed);

/// <summary>S6.LH4: what one place of memory holds (「關於我」 or one project's): its items, oldest first, and when items were deleted (kept
/// <see cref="ChatMemory.KeepDeleted"/>, so that a sync does not bring a deleted one back). <see cref="Name"/>: the project's name when last seen.</summary>
public sealed record ChatMemoryFile(IReadOnlyList<ChatMemoryItem> Items, IReadOnlyDictionary<Guid, DateTimeOffset> Deleted, string Name = "")
{
    public static readonly ChatMemoryFile Empty = new([], new Dictionary<Guid, DateTimeOffset>());
}

/// <summary>S6.LH4 (M8 A): an item as it was given to a conversation. <see cref="Project"/> false: 「關於我」.</summary>
public sealed record ChatMemoryShown(Guid Id, bool Project, string Text);

/// <summary>S6.LH4 (M8 A): the memory a conversation was given at its first question, the same for each of its questions afterwards.
/// <see cref="ProjectId"/>, <see cref="ProjectName"/>: the project whose memory was given (null: none was open to Leaf Chat).</summary>
public sealed record ChatMemoryUsed(DateTimeOffset At, IReadOnlyList<ChatMemoryShown> Items, Guid? ProjectId = null, string ProjectName = "")
{
    public int Count => Items.Count;
}

/// <summary>S6.LH4: what an add or a change came to.</summary>
public enum ChatMemoryAdded { Added, Same, Empty, Secret, Full, Failed }

/// <summary>S6.LH4: the rules of the memory and its words for the model.</summary>
public static class ChatMemory
{
    public const string Schema = "leaf.chat-memory/1", Me = "me", ByMe = "me", ByAi = "ai";

    /// <summary>One item at most <see cref="MaxText"/> characters (4.1); at most <see cref="MaxItems"/> items in one place; all that is given at
    /// most <see cref="MaxPrompt"/> characters (7); deletions remembered <see cref="KeepDeleted"/> (8); <see cref="MaxProposals"/> proposals
    /// in one answer (6).</summary>
    public const int MaxText = 300, MaxItems = 50, MaxPrompt = 2000, MaxProposals = 3, MaxWhy = 100;

    public static readonly TimeSpan KeepDeleted = TimeSpan.FromDays(90);

    public const string Intro = "使用者要你記住的事（使用者自己寫的或確認過的）：";
    public const string Begin = "＝＝＝ 記憶開始 ＝＝＝", End = "＝＝＝ 記憶結束 ＝＝＝";
    public const string AboutMe = "關於使用者：";

    /// <summary>M7 A: told to a model that has memory_propose.</summary>
    public const string ProposeHint = "使用者說了以後也適用的偏好或事實（例如「以後都用表格」），而且記憶裡還沒有，才用 memory_propose；一般的問題不要提議。";

    /// <summary>One line: control characters and line ends as spaces, spaces squeezed, at most <see cref="MaxText"/> characters (a surrogate
    /// pair is never cut).</summary>
    public static string Clean(string? text)
    {
        var one = new StringBuilder();
        bool space = false;
        foreach (char c in text ?? "")
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                space = one.Length > 0;
                continue;
            }
            if (space) one.Append(' ');
            space = false;
            one.Append(c);
        }
        string s = one.ToString();
        if (s.Length > MaxText) s = s[..MaxText].TrimEnd();
        if (s.Length > 0 && char.IsHighSurrogate(s[^1])) s = s[..^1];
        return s;
    }

    /// <summary>4.1: the same words (spaces not counted, letters' case not minded).</summary>
    public static string Key(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();

    /// <summary>M3 A: what SEC-04's masking would hide (a key, a token, a password).</summary>
    public static bool LooksSecret(string text) => leafcore::Leaf.Tools.Scrub.Text(text) != text;

    /// <summary>A line of the memory as the model reads it: the lines around it cannot be written inside it.</summary>
    private static string Line(string text) => "- " + Clean(text).Replace("＝＝＝", "＝ ＝ ＝", StringComparison.Ordinal);

    /// <summary>The items (on) that are given, in order, 「關於我」 first, while they fit in <see cref="MaxPrompt"/>; <paramref name="left"/> the
    /// ones that do not fit.</summary>
    public static ChatMemoryUsed Pick(ChatMemoryFile me, ChatMemoryFile? project, Guid? projectId, string projectName, DateTimeOffset at, out int left)
    {
        var all = me.Items.Where(i => i.On).Select(i => new ChatMemoryShown(i.Id, false, i.Text))
            .Concat((project?.Items ?? []).Where(i => i.On).Select(i => new ChatMemoryShown(i.Id, true, i.Text))).ToList();
        var given = new List<ChatMemoryShown>();
        left = 0;
        int used = Intro.Length + Begin.Length + End.Length + AboutMe.Length + ProjectHead(projectName).Length + 5;
        foreach (var s in all)
        {
            int size = Line(s.Text).Length + 1;
            if (used + size > MaxPrompt) { left++; continue; }
            used += size;
            given.Add(s);
        }
        return new ChatMemoryUsed(at, given, given.Any(g => g.Project) || projectId is not null ? projectId : null, projectId is not null ? projectName : "");
    }

    private static string ProjectHead(string name) => "這個專案（" + (name.Length > 0 ? name : "未命名") + "）：";

    /// <summary>7: the memory in the system prompt ("" when none is given). M9 A: a cloud model is given 「關於我」 only, masked.</summary>
    public static string Prompt(ChatMemoryUsed? used, bool cloud)
    {
        if (used is null) return "";
        var me = used.Items.Where(i => !i.Project).ToList();
        var project = cloud ? [] : used.Items.Where(i => i.Project).ToList();
        if (me.Count + project.Count == 0) return "";
        var s = new StringBuilder(Intro).Append('\n').Append(Begin).Append('\n');
        if (me.Count > 0)
        {
            s.Append(AboutMe).Append('\n');
            foreach (var i in me) s.Append(Line(i.Text)).Append('\n');
        }
        if (project.Count > 0)
        {
            s.Append(ProjectHead(Clean(used.ProjectName))).Append('\n');
            foreach (var i in project) s.Append(Line(i.Text)).Append('\n');
        }
        s.Append(End);
        return cloud ? leafcore::Leaf.Tools.Scrub.ForModel(s.ToString()) : s.ToString();
    }

    /// <summary>7.1: the memory given then is what would be given now (the same items with the same words, the same project).</summary>
    public static bool Same(ChatMemoryUsed? a, ChatMemoryUsed? b) =>
        (a?.Items.Count ?? 0) == (b?.Items.Count ?? 0) && (a is null || b is null
            || a.ProjectId == b.ProjectId && a.Items.Zip(b.Items).All(p => p.First.Id == p.Second.Id && p.First.Text == p.Second.Text && p.First.Project == p.Second.Project));

    // ---- in a conversation's file ----

    public static JsonObject ToJson(ChatMemoryUsed u)
    {
        var o = new JsonObject
        {
            ["at"] = u.At.ToString("O", CultureInfo.InvariantCulture),
            ["items"] = new JsonArray([.. u.Items.Select(i => (JsonNode)new JsonObject { ["id"] = i.Id.ToString("D"), ["project"] = i.Project, ["text"] = i.Text })]),
        };
        if (u.ProjectId is { } p) { o["projectId"] = p.ToString("D"); o["projectName"] = u.ProjectName; }
        return o;
    }

    /// <summary>Null when it is not one (never throws).</summary>
    public static ChatMemoryUsed? UsedFromJson(JsonNode? node)
    {
        try
        {
            if (node is not JsonObject o || !DateTimeOffset.TryParse(Str(o["at"]), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)) return null;
            var items = new List<ChatMemoryShown>();
            int used = 0;
            foreach (var i in (o["items"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (!Guid.TryParse(Str(i["id"]), out var id) || Clean(Str(i["text"])) is not { Length: > 0 } text) continue;
                if ((used += text.Length) > MaxPrompt) break;
                items.Add(new ChatMemoryShown(id, i["project"]?.GetValueKind() == JsonValueKind.True, text));
            }
            Guid? project = Guid.TryParse(Str(o["projectId"]), out var pid) ? pid : null;
            string name = Clean(Str(o["projectName"]));
            return new ChatMemoryUsed(at, items, project, project is null ? "" : name.Length > 80 ? name[..80] : name);
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException) { return null; }
    }

    // ---- the files of the memory ----

    public static JsonObject ToJson(ChatMemoryFile f, string scope)
    {
        var o = new JsonObject
        {
            ["schema"] = Schema, ["scope"] = scope,
            ["items"] = new JsonArray([.. f.Items.Select(i => (JsonNode)new JsonObject
            {
                ["id"] = i.Id.ToString("D"), ["text"] = i.Text, ["on"] = i.On, ["by"] = i.By,
                ["at"] = i.At.ToString("O", CultureInfo.InvariantCulture), ["changed"] = i.Changed.ToString("O", CultureInfo.InvariantCulture),
            })]),
            ["deleted"] = new JsonArray([.. f.Deleted.OrderBy(d => d.Value).Select(d => (JsonNode)new JsonObject
                { ["id"] = d.Key.ToString("D"), ["at"] = d.Value.ToString("O", CultureInfo.InvariantCulture) })]),
        };
        if (f.Name.Length > 0) o["name"] = f.Name;
        return o;
    }

    /// <summary>Null when it is not a memory file (never throws). Items with the same id or the same words after the first are left out.</summary>
    public static ChatMemoryFile? FromJson(JsonNode? node)
    {
        try
        {
            if (node is not JsonObject o || Str(o["schema"]) != Schema) return null;
            var items = new List<ChatMemoryItem>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var ids = new HashSet<Guid>();
            foreach (var i in (o["items"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (!Guid.TryParse(Str(i["id"]), out var id) || Clean(Str(i["text"])) is not { Length: > 0 } text || !ids.Add(id) || !keys.Add(Key(text))) continue;
                var at = Time(i["at"]) ?? DateTimeOffset.UnixEpoch;
                items.Add(new ChatMemoryItem(id, text, i["on"]?.GetValueKind() != JsonValueKind.False, Str(i["by"]) == ByAi ? ByAi : ByMe, at, Time(i["changed"]) ?? at));
                if (items.Count >= MaxItems * 2) break;
            }
            var deleted = new Dictionary<Guid, DateTimeOffset>();
            foreach (var d in (o["deleted"] as JsonArray ?? []).OfType<JsonObject>())
                if (Guid.TryParse(Str(d["id"]), out var id) && Time(d["at"]) is { } at && !ids.Contains(id)) deleted[id] = at;
            string name = Clean(Str(o["name"]));
            return new ChatMemoryFile(items, deleted, name.Length > 80 ? name[..80] : name);
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException) { return null; }
    }

    private static DateTimeOffset? Time(JsonNode? n) =>
        DateTimeOffset.TryParse(Str(n), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;

    private static string? Str(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? (string?)v : null;

    /// <summary>8 (M12 A): two copies of one place, item by item. An item on both sides: the newer change; the older one's words, when they
    /// differ, come out in <paramref name="replaced"/>. An item on one side only: deleted when the other side deleted it later than it was
    /// changed (mine then comes out in <paramref name="replaced"/> too), else kept. Then two items with the same words (added on two computers): the earlier one stays. Deletions older than
    /// <see cref="KeepDeleted"/> are forgotten.</summary>
    public static ChatMemoryFile Merge(ChatMemoryFile mine, ChatMemoryFile theirs, DateTimeOffset now, out List<ChatMemoryItem> replaced)
    {
        replaced = [];
        var deleted = new Dictionary<Guid, DateTimeOffset>(mine.Deleted);
        foreach (var (id, at) in theirs.Deleted)
            if (!deleted.TryGetValue(id, out var was) || at > was) deleted[id] = at;
        var byId = theirs.Items.ToDictionary(i => i.Id);
        var merged = new List<ChatMemoryItem>();
        foreach (var m in mine.Items)
        {
            if (byId.Remove(m.Id, out var t))
            {
                var (keep, old) = t.Changed > m.Changed ? (t, m) : (m, t);
                if (old.Text != keep.Text) replaced.Add(old);
                merged.Add(keep);
            }
            else if (!(deleted.TryGetValue(m.Id, out var gone) && gone >= m.Changed)) merged.Add(m);
            else replaced.Add(m);          // deleted on the other computer: kept in _to_delete here
        }
        foreach (var t in theirs.Items)
            if (byId.ContainsKey(t.Id) && !(deleted.TryGetValue(t.Id, out var gone) && gone >= t.Changed)) merged.Add(t);
        // the same words twice: the earlier stays, the later is deleted (and remembered as deleted, so the other side drops it too)
        var kept = new List<ChatMemoryItem>();
        foreach (var group in merged.GroupBy(i => Key(i.Text)))
        {
            var first = group.OrderBy(i => i.At).ThenBy(i => i.Id).First();
            kept.Add(first);
            foreach (var other in group.Where(i => i.Id != first.Id)) deleted[other.Id] = now;
        }
        var order = mine.Items.Select((i, n) => (i.Id, n)).ToDictionary(p => p.Id, p => p.n);
        kept = [.. kept.OrderBy(i => order.TryGetValue(i.Id, out int n) ? n : int.MaxValue).ThenBy(i => i.At)];
        foreach (var id in deleted.Keys.ToList())
            if (now - deleted[id] > KeepDeleted || kept.Any(i => i.Id == id)) deleted.Remove(id);
        return new ChatMemoryFile(kept, deleted, theirs.Name.Length > 0 && mine.Name.Length == 0 ? theirs.Name : mine.Name);
    }
}

/// <summary>S6.LH4 (M2 A): the memory's files, in <c>memory\</c> of the conversations' folder: <c>me.json</c> and <c>&lt;project&gt;.json</c>.
/// Never in a project. Written whole through a temporary file; one change at a time.</summary>
public sealed class ChatMemoryStore(string chatFolder)
{
    public const string FolderName = "memory", MeFile = "me.json";

    private static readonly object Writing = new();

    public string ChatFolder { get; } = chatFolder;
    public string Folder => Path.Combine(ChatFolder, FolderName);

    /// <summary>Tests: the time of a change.</summary>
    internal Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.Now;

    public static string ScopeOf(Guid? project) => project is { } p ? p.ToString("D") : ChatMemory.Me;

    private string PathOf(string scope) => Path.Combine(Folder, scope == ChatMemory.Me ? MeFile : Guid.Parse(scope).ToString("D") + ".json");

    private static readonly JsonSerializerOptions Written = new()
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
    };

    private static bool Plain(FileSystemInfo info) => info.LinkTarget is null && (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0;

    /// <summary>The place's items (none when it has no file or the file cannot be read).</summary>
    public ChatMemoryFile Load(string scope)
    {
        try
        {
            var info = new FileInfo(PathOf(scope));
            if (!info.Exists || info.Length > 1 << 20 || !Plain(info)) return ChatMemoryFile.Empty;
            byte[] bytes;
            using (var file = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                bytes = new byte[Math.Min(file.Length, 1 << 20)];
                int read = 0;
                for (int n; read < bytes.Length && (n = file.Read(bytes, read, bytes.Length - read)) > 0;) read += n;
            }
            return ChatMemory.FromJson(JsonNode.Parse(bytes)) ?? ChatMemoryFile.Empty;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or ArgumentException) { return ChatMemoryFile.Empty; }
    }

    /// <summary>Writes the place whole; false when it could not.</summary>
    public bool Save(string scope, ChatMemoryFile f)
    {
        lock (Writing)
        {
            string target = PathOf(scope), temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Folder);
                if (!Plain(new DirectoryInfo(Folder)) || new FileInfo(target) is { Exists: true } old && !Plain(old)) return false;
                File.WriteAllBytes(temp, Encoding.UTF8.GetBytes(ChatMemory.ToJson(f, scope).ToJsonString(Written)));
                for (int attempt = 0; ; attempt++)
                {
                    try { File.Move(temp, target, overwrite: true); return true; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < ChatHistory.MoveTries) { Thread.Sleep(ChatHistory.MoveWait(attempt)); }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            finally
            {
                try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>Changes the place as it is on the disk now.</summary>
    private T Change<T>(string scope, Func<ChatMemoryFile, (ChatMemoryFile? Changed, T Result)> change, T failed)
    {
        lock (Writing)
        {
            var (changed, result) = change(Load(scope));
            return changed is null || Save(scope, changed) ? result : failed;
        }
    }

    /// <summary>4.1, M3 A: a new item at the end; the number of the same one when it is there already.</summary>
    public (ChatMemoryAdded Result, int Number) Add(string scope, string text, string by, string projectName = "")
    {
        string clean = ChatMemory.Clean(text);
        if (clean.Length == 0) return (ChatMemoryAdded.Empty, 0);
        if (ChatMemory.LooksSecret(clean)) return (ChatMemoryAdded.Secret, 0);
        return Change(scope, f =>
        {
            int same = f.Items.ToList().FindIndex(i => ChatMemory.Key(i.Text) == ChatMemory.Key(clean));
            if (same >= 0) return (null, (ChatMemoryAdded.Same, same + 1));
            if (f.Items.Count >= ChatMemory.MaxItems) return (null, (ChatMemoryAdded.Full, 0));
            var now = Now();
            return (f with { Items = [.. f.Items, new ChatMemoryItem(Guid.NewGuid(), clean, true, by == ChatMemory.ByAi ? ChatMemory.ByAi : ChatMemory.ByMe, now, now)],
                Name = projectName.Length > 0 ? ChatMemory.Clean(projectName) : f.Name }, (ChatMemoryAdded.Added, f.Items.Count + 1));
        }, (ChatMemoryAdded.Failed, 0));
    }

    /// <summary>New words for an item (the same checks as <see cref="Add"/>).</summary>
    public ChatMemoryAdded Edit(string scope, Guid id, string text)
    {
        string clean = ChatMemory.Clean(text);
        if (clean.Length == 0) return ChatMemoryAdded.Empty;
        if (ChatMemory.LooksSecret(clean)) return ChatMemoryAdded.Secret;
        return Change(scope, f =>
        {
            if (f.Items.FirstOrDefault(i => i.Id == id) is not { } item) return (null, ChatMemoryAdded.Failed);
            if (f.Items.Any(i => i.Id != id && ChatMemory.Key(i.Text) == ChatMemory.Key(clean))) return (null, ChatMemoryAdded.Same);
            return (f with { Items = [.. f.Items.Select(i => i.Id == id ? i with { Text = clean, Changed = Now() } : i)] }, ChatMemoryAdded.Added);
        }, ChatMemoryAdded.Failed);
    }

    public bool SetOn(string scope, Guid id, bool on) =>
        Change(scope, f => f.Items.Any(i => i.Id == id)
            ? (f with { Items = [.. f.Items.Select(i => i.Id == id ? i with { On = on, Changed = Now() } : i)] }, true) : (null, false), false);

    /// <summary>5: the items go to <c>_to_delete\memory-&lt;time&gt;.json</c> of the conversations' folder (the person empties it), and are
    /// remembered as deleted. <paramref name="id"/> null: all of the place. False when nothing was deleted.</summary>
    public bool Remove(string scope, Guid? id)
    {
        lock (Writing)
        {
            var f = Load(scope);
            var gone = f.Items.Where(i => id is null || i.Id == id).ToList();
            if (gone.Count == 0 || !PutAway(gone, scope, null)) return false;
            var now = Now();
            var deleted = new Dictionary<Guid, DateTimeOffset>(f.Deleted);
            foreach (var g in gone) deleted[g.Id] = now;
            return Save(scope, f with { Items = [.. f.Items.Where(i => !gone.Contains(i))], Deleted = deleted });
        }
    }

    /// <summary>Items kept in <c>_to_delete</c> (<paramref name="under"/>: a folder inside it, e.g. a sync's).</summary>
    internal bool PutAway(IReadOnlyList<ChatMemoryItem> items, string scope, string? under)
    {
        try
        {
            string bin = Path.Combine(ChatFolder, ChatHistory.ToDelete);
            if (under is not null) bin = Path.Combine(bin, under);
            Directory.CreateDirectory(bin);
            if (!Plain(new DirectoryInfo(bin))) return false;
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            string target = Path.Combine(bin, $"memory-{stamp}.json");
            for (int n = 2; File.Exists(target); n++) target = Path.Combine(bin, $"memory-{stamp}-{n}.json");
            File.WriteAllBytes(target, Encoding.UTF8.GetBytes(ChatMemory.ToJson(new ChatMemoryFile(items, new Dictionary<Guid, DateTimeOffset>()), scope).ToJsonString(Written)));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The projects that have a memory file (M13 A: also those not on this computer).</summary>
    public IReadOnlyList<(Guid Id, string Name, int Count)> Projects()
    {
        try
        {
            if (!Directory.Exists(Folder)) return [];
            var found = new List<(Guid, string, int)>();
            foreach (var file in new DirectoryInfo(Folder).EnumerateFiles("*.json"))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "D", out var id) && Load(id.ToString("D")) is { Items.Count: > 0 } f)
                    found.Add((id, f.Name, f.Items.Count));
            return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>8: another copy of a place joined in (sync, 備份); the words it replaced go to <c>_to_delete\<paramref name="under"/>\</c>.</summary>
    public bool MergeIn(string scope, ChatMemoryFile theirs, string under)
    {
        lock (Writing)
        {
            var merged = ChatMemory.Merge(Load(scope), theirs, Now(), out var replaced);
            if (replaced.Count > 0 && !PutAway(replaced, scope, under)) return false;
            return Save(scope, merged);
        }
    }
}
