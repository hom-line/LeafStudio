using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.47 (P6 A): what a backup file holds, as read (nothing has been changed yet).</summary>
public sealed record ChatBackupContent(DateTimeOffset Created, ChatPrefs Settings, IReadOnlyList<ChatConversation> Conversations)
{
    public int Presets => Settings.CustomPresets.Count;
    public int Templates => Settings.CustomTemplates.Count;
    public int Skills => Settings.CustomSkills.Count;
    /// <summary>S6.LH4 (8): the memory's places (「關於我」 is <see cref="ChatMemory.Me"/>, a project its id); none in an older backup.</summary>
    public IReadOnlyList<(string Scope, ChatMemoryFile File)> Memory { get; init; } = [];
}

/// <summary>S6.47 (P6 A): what was imported.</summary>
public sealed record ChatBackupResult(int Added, int Same, int Copied, int Failed, int Presets, int Templates, int Skills, bool Settings);

/// <summary>S6.47 (P6 A): Leaf Chat's settings and conversations in one file (schema leaf.chat-backup/1): not the models, not the projects, not
/// Leaf Chat 對接's grants and log, not attached files (only their names and words as kept in the conversations).</summary>
public static class ChatBackup
{
    public const string Schema = "leaf.chat-backup/1";
    public const long MaxBytes = 200L << 20;
    public const int MaxConversations = 100_000;

    private static readonly JsonSerializerOptions Written = new()
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
    };

    public static byte[] Make(ChatPrefs prefs, IReadOnlyList<ChatConversation> conversations, DateTimeOffset now) => Make(prefs, conversations, now, []);

    /// <summary>S6.LH4 (8): with the memory.</summary>
    public static byte[] Make(ChatPrefs prefs, IReadOnlyList<ChatConversation> conversations, DateTimeOffset now, IReadOnlyList<(string Scope, ChatMemoryFile File)> memory)
    {
        var o = new JsonObject
        {
            ["schema"] = Schema, ["created"] = now.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["counts"] = new JsonObject
            {
                ["conversations"] = conversations.Count, ["presets"] = prefs.CustomPresets.Count, ["templates"] = prefs.CustomTemplates.Count, ["skills"] = prefs.CustomSkills.Count,
            },
            ["settings"] = JsonNode.Parse(prefs.ToJson()),
            ["conversations"] = new JsonArray([.. conversations.Select(c => (JsonNode)ChatHistory.ToJson(c))]),
        };
        if (memory.Count > 0) o["memory"] = new JsonArray([.. memory.Select(m => (JsonNode)ChatMemory.ToJson(m.File, m.Scope))]);
        return Encoding.UTF8.GetBytes(o.ToJsonString(Written));
    }

    /// <summary>The backup in a file; null with the key of why not (too big, not a backup, a schema not known). Never changes anything.</summary>
    public static (ChatBackupContent? Content, string? Problem) Read(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return (null, "chat.backup.bad");
            if (info.Length > MaxBytes) return (null, "chat.backup.toobig");
            byte[] bytes;
            using (var file = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (file.Length > MaxBytes) return (null, "chat.backup.toobig");
                bytes = new byte[file.Length];
                file.ReadExactly(bytes);
            }
            return Parse(bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return (null, "chat.backup.bad");
        }
    }

    public static (ChatBackupContent? Content, string? Problem) Parse(byte[] bytes)
    {
        if (bytes.LongLength > MaxBytes) return (null, "chat.backup.toobig");
        try
        {
            if (JsonNode.Parse(bytes) is not JsonObject o) return (null, "chat.backup.bad");
            if (o["schema"] is not JsonValue sv || sv.GetValueKind() != JsonValueKind.String) return (null, "chat.backup.bad");
            if ((string?)sv != Schema) return (null, "chat.backup.schema");
            if (o["settings"] is not JsonObject settings || o["conversations"] is not JsonArray list) return (null, "chat.backup.bad");
            // settings that are not Leaf Chat's would read as all defaults (agy647 #2)
            if (settings["schema"] is not JsonValue ss || ss.GetValueKind() != JsonValueKind.String || (string?)ss is not (ChatPrefs.Schema or ChatPrefs.SchemaV1))
                return (null, "chat.backup.bad");
            var created = o["created"] is JsonValue cv && cv.GetValueKind() == JsonValueKind.String
                && DateTimeOffset.TryParse((string?)cv, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at) ? at : DateTimeOffset.MinValue;
            var conversations = new List<ChatConversation>();
            var seen = new HashSet<Guid>();
            foreach (var c in list.OfType<JsonObject>().Take(MaxConversations))
                if (c["id"] is JsonValue iv && iv.GetValueKind() == JsonValueKind.String && Guid.TryParse((string?)iv, out var id) && seen.Add(id)
                    && ChatHistory.FromJson(id, c) is { } conversation)
                    conversations.Add(conversation);
            // S6.LH4 (8): the memory's places, each once
            var memory = new List<(string, ChatMemoryFile)>();
            foreach (var m in (o["memory"] as JsonArray ?? []).OfType<JsonObject>())
                if (m["scope"] is JsonValue scv && scv.GetValueKind() == JsonValueKind.String && (string?)scv is { } scope
                    && (scope == ChatMemory.Me || Guid.TryParseExact(scope, "D", out _)) && memory.All(x => x.Item1 != scope) && ChatMemory.FromJson(m) is { } file)
                    memory.Add((scope, file));
            return (new ChatBackupContent(created, ChatPrefs.Parse(settings.ToJsonString()), conversations) { Memory = memory }, null);
        }
        catch (JsonException) { return (null, "chat.backup.bad"); }
    }

    public const int MaxPresets = 50, MaxTemplates = 100, MaxSkills = 50, MaxPinned = 200;

    /// <summary>S6.LH4 (8): the memory of a backup joined in item by item; words it replaced go to _to_delete\backup-…\. How many places failed.</summary>
    public static int ImportMemory(ChatBackupContent content, ChatMemoryStore store)
    {
        string under = "backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        return content.Memory.Count(m => !store.MergeIn(m.Scope, m.File, under));
    }

    /// <summary>S6.LH4 (8): every place of the memory that has items (for a backup).</summary>
    public static IReadOnlyList<(string Scope, ChatMemoryFile File)> MemoryOf(ChatMemoryStore store)
    {
        var all = new List<(string, ChatMemoryFile)>();
        if (store.Load(ChatMemory.Me) is { Items.Count: > 0 } me) all.Add((ChatMemory.Me, me));
        foreach (var (id, _, _) in store.Projects()) all.Add((ChatMemoryStore.ScopeOf(id), store.Load(ChatMemoryStore.ScopeOf(id))));
        return all;
    }

    /// <summary>The conversations, merged into <paramref name="history"/> (on a background thread): one not there is added; the same one is left;
    /// one with the same id but other words is added as a new one ("（備份）"). The agreement to send a conversation to a cloud model is never imported
    /// (the user, 2026-12-20): it is asked again here; one already here keeps its own. Gives the counts and which saved ids the backup had pinned.</summary>
    public static (int Added, int Same, int Copied, int Failed, List<Guid> Pinned) ImportConversations(ChatBackupContent content, ChatHistory history)
    {
        int added = 0, same = 0, copied = 0, failed = 0;
        var pinned = new List<Guid>();
        foreach (var given in content.Conversations)
        {
            var c = given with { Cloud = null };
            var now = history.Load(c.Id);
            var keep = c;
            if (now is not null)
            {
                if (ChatHistory.ToJson(now with { Cloud = null }).ToJsonString() == ChatHistory.ToJson(c).ToJsonString())
                {
                    same++;
                    if (content.Settings.Pinned.Contains(c.Id)) pinned.Add(c.Id);
                    continue;
                }
                string title = c.Title + "（備份）";
                keep = c with { Id = Guid.NewGuid(), Title = title.Length > 80 ? title[..80] : title, Named = true };
            }
            if (!history.Save(keep)) { failed++; continue; }
            if (now is null) added++; else copied++;
            if (content.Settings.Pinned.Contains(c.Id)) pinned.Add(keep.Id);
        }
        return (added, same, copied, failed, pinned);
    }

    /// <summary>The settings, merged into <paramref name="prefs"/> (the live ones, on the window's thread). The person's own presets, templates,
    /// Skills (and which are on) and pinned conversations always stay as they are, first; the backup's are added where they do not clash, up to
    /// the limits. The other settings change only with <paramref name="settings"/> (agy647 #2). Gives how many presets, templates, Skills were added.</summary>
    public static (int Presets, int Templates, int Skills) MergePrefs(ChatBackupContent content, ChatPrefs prefs, bool settings, IEnumerable<Guid> pinned)
    {
        var b = content.Settings;
        List<ChatPreset> ownPresets = [.. prefs.CustomPresets];
        List<ChatTemplate> ownTemplates = [.. prefs.CustomTemplates];
        var ownSkills = prefs.CustomSkills.ToList();
        var ownOn = prefs.SkillsOn.ToHashSet();
        List<Guid> ownPinned = [.. prefs.Pinned];
        if (settings)
        {
            prefs.CopyFrom(b);
            prefs.CustomPresets.Clear(); prefs.CustomPresets.AddRange(ownPresets);
            prefs.CustomTemplates.Clear(); prefs.CustomTemplates.AddRange(ownTemplates);
            prefs.CustomSkills.Clear(); prefs.CustomSkills.AddRange(ownSkills);
            prefs.SkillsOn.Clear();
            prefs.Pinned.Clear(); prefs.Pinned.AddRange(ownPinned);
        }
        int presets = 0, templates = 0, skills = 0;
        foreach (var p in b.CustomPresets)
            if (prefs.Presets.All(x => x.Id != p.Id) && prefs.CustomPresets.Count < MaxPresets) { prefs.CustomPresets.Add(p); presets++; }
        foreach (var t in b.CustomTemplates)
            if (prefs.Templates.All(x => x.Command != t.Command) && prefs.CustomTemplates.Count < MaxTemplates) { prefs.CustomTemplates.Add(t); templates++; }
        var addedSkills = new HashSet<string>(StringComparer.Ordinal);
        foreach (var k in b.CustomSkills)
            if (prefs.Skills.All(x => x.Id != k.Id) && prefs.CustomSkills.Count < MaxSkills) { prefs.CustomSkills.Add(k); addedSkills.Add(k.Id); skills++; }
        // which Skills are on: the person's own as they were; with the settings also those the backup had on (that exist here)
        if (settings)
        {
            var known = prefs.Skills.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var id in ownOn.Concat(b.SkillsOn)) if (known.Contains(id)) prefs.SkillsOn.Add(id);
        }
        foreach (var id in pinned) if (!prefs.Pinned.Contains(id) && prefs.Pinned.Count < MaxPinned) prefs.Pinned.Add(id);
        return (presets, templates, skills);
    }
}
