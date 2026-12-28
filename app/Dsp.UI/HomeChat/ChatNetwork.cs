using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.48 (N6 A): a cloud model the person filled in: an OpenAI-compatible address, the model's name there. The key is kept apart
/// (<see cref="ChatNetwork.Key"/>), never here.</summary>
public sealed record CloudModel(string Id, string Name, string Url, string Model)
{
    /// <summary>S6.LH2 (C4 A): how many tokens the service's model reads (the person sets it; the service does not always say).</summary>
    public int Context { get; init; } = ChatContext.CloudDefault;

    public string Host => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host : "";

    /// <summary>The address of the chat (…/chat/completions under the base, or the address itself when it already is one).</summary>
    public Uri? Chat => WebAccess.Check(Url, httpsOnly: !Local) is { } u
        ? new Uri(u.AbsoluteUri.TrimEnd('/').EndsWith("/chat/completions", StringComparison.Ordinal) ? u.AbsoluteUri.TrimEnd('/') : u.AbsoluteUri.TrimEnd('/') + "/chat/completions") : null;

    /// <summary>The address 測試連線 asks (…/models under the base).</summary>
    public Uri? Models => Chat is { } c ? new Uri(c.AbsoluteUri[..^"/chat/completions".Length] + "/models") : null;

    /// <summary>A service on this computer itself (127.0.0.1 or ::1): http is allowed, and only this computer may be connected to.</summary>
    public bool Local => Uri.TryCreate(Url, UriKind.Absolute, out var u) && System.Net.IPAddress.TryParse(u.Host.Trim('[', ']'), out var ip) && System.Net.IPAddress.IsLoopback(ip);

    /// <summary>The id the model menu uses (<see cref="ChatPrefs.Model"/>).</summary>
    public string ModelId => ChatNetwork.CloudPrefix + Id;
}

public sealed record WebBookmark(string Title, string Url);

public sealed record WebVisit(string Title, string Url, DateTimeOffset At);

/// <summary>S6.48: the network's own settings, in network.json beside the conversations (not in the settings file, so a backup never turns
/// the network on or carries a cloud address): the master switch (N7 A, off), which first-use notes were read, the browser's bookmarks and
/// history, the cloud models. The cloud keys are in cloud_keys.bin, with DPAPI for this Windows user.</summary>
public sealed class ChatNetwork
{
    public const string FileName = "network.json", KeysFile = "cloud_keys.bin", Schema = "leaf.chat-network/1", CloudPrefix = "cloud:";
    public const int MaxClouds = 5, MaxBookmarks = 200, MaxHistory = 200, MaxName = 60, MaxUrl = 2000;

    /// <summary>The features that explain themselves the first time (N7 A).</summary>
    public static readonly IReadOnlyList<string> Features = ["browser", "fetch", "download", "hf", "cloud", "model"];

    public bool Allowed { get; set; }
    public HashSet<string> Explained { get; } = new(StringComparer.Ordinal);
    public List<WebBookmark> Bookmarks { get; } = [];
    public List<WebVisit> History { get; } = [];
    public List<CloudModel> Clouds { get; } = [];

    public CloudModel? Cloud(string? modelId) =>
        modelId is { } m && m.StartsWith(CloudPrefix, StringComparison.Ordinal) ? Clouds.FirstOrDefault(c => c.Id == m[CloudPrefix.Length..]) : null;

    public static string PathIn(string folder) => Path.Combine(folder, FileName);

    /// <summary>Read; anything odd is left out (never throws). No folder or no file: all off.</summary>
    public static ChatNetwork Load(string? folder)
    {
        var n = new ChatNetwork();
        if (folder is null) return n;
        try
        {
            string path = PathIn(folder);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 2 << 20) return n;
            byte[] bytes;
            // reading never stops a new copy from replacing the file (FileShare.Delete)
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bytes = new byte[file.Length];
                file.ReadExactly(bytes);
            }
            if (JsonNode.Parse(bytes) is not JsonObject o || Str(o["schema"]) != Schema) return n;
            n.Allowed = o["allowed"] is JsonValue a && a.GetValueKind() == JsonValueKind.True;
            foreach (var e in Items(o["explained"])) if (Str(e) is { } f && Features.Contains(f)) n.Explained.Add(f);
            foreach (var b in Items(o["bookmarks"]).OfType<JsonObject>().Take(MaxBookmarks))
                if (Url(b["url"]) is { } u) n.Bookmarks.Add(new WebBookmark(Name(b["title"], u), u));
            foreach (var h in Items(o["history"]).OfType<JsonObject>().Take(MaxHistory))
                if (Url(h["url"]) is { } u && Str(h["at"]) is { } at && DateTimeOffset.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var when))
                    n.History.Add(new WebVisit(Name(h["title"], u), u, when));
            foreach (var c in Items(o["clouds"]).OfType<JsonObject>().Take(MaxClouds))
                if (Str(c["id"]) is { Length: > 0 and <= 40 } id && Str(c["url"]) is { } url && CheckCloud(url) is null && Str(c["model"]) is { Length: > 0 and <= 200 } model
                    && n.Clouds.All(x => x.Id != id))
                    n.Clouds.Add(new CloudModel(id, Name(c["name"], model), url, model)
                    {
                        Context = c["context"] is JsonValue cv && cv.TryGetValue(out int ctx) ? Math.Clamp(ctx, ChatContext.CloudMin, ChatContext.CloudMax) : ChatContext.CloudDefault,
                    });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException) { }
        return n;
    }

    public JsonObject ToJson() => new()
    {
        ["schema"] = Schema, ["allowed"] = Allowed,
        ["explained"] = new JsonArray([.. Features.Where(Explained.Contains).Select(f => (JsonNode)f)]),
        ["bookmarks"] = new JsonArray([.. Bookmarks.Take(MaxBookmarks).Select(b => (JsonNode)new JsonObject { ["title"] = b.Title, ["url"] = b.Url })]),
        ["history"] = new JsonArray([.. History.Take(MaxHistory).Select(h => (JsonNode)new JsonObject
        {
            ["title"] = h.Title, ["url"] = h.Url, ["at"] = h.At.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        })]),
        ["clouds"] = new JsonArray([.. Clouds.Take(MaxClouds).Select(c => (JsonNode)new JsonObject { ["id"] = c.Id, ["name"] = c.Name, ["url"] = c.Url, ["model"] = c.Model, ["context"] = c.Context })]),
    };

    public ChatNetwork Copy()
    {
        var n = new ChatNetwork { Allowed = Allowed };
        n.Explained.UnionWith(Explained);
        n.Bookmarks.AddRange(Bookmarks);
        n.History.AddRange(History);
        n.Clouds.AddRange(Clouds);
        return n;
    }

    /// <summary>Written whole (a temporary file, then moved). False when it could not be.</summary>
    public static bool Write(string? folder, string json)
    {
        if (folder is null) return false;
        try { Directory.CreateDirectory(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
        return WriteFile(PathIn(folder), json);
    }

    /// <summary>S6.49: any small settings file written whole (also commands.json).</summary>
    internal static bool WriteFile(string path, string json)
    {
        try
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, json);
            // the file may be open for reading for a moment (another reader, a virus scanner): tried a few times
            for (int i = 0; ; i++)
            {
                try
                {
                    File.Move(temp, path, overwrite: true);
                    return true;
                }
                // S6.49: a busy computer (a virus scanner, a reader) may hold it longer: about 3 s in all, waiting longer each time
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < ChatHistory.MoveTries) { Thread.Sleep(ChatHistory.MoveWait(i)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    try { File.Delete(temp); }
                    catch (Exception d) when (d is IOException or UnauthorizedAccessException) { }
                    return false;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>A visit at the top of the history (the same address only once), at most <see cref="MaxHistory"/>. Only the address without
    /// its query string is kept (it can hold tokens).</summary>
    public void Visit(string title, Uri url, DateTimeOffset at)
    {
        string u = WebAccess.Shown(url);
        History.RemoveAll(h => h.Url == u);
        History.Insert(0, new WebVisit(Trim(title, u), u, at));
        if (History.Count > MaxHistory) History.RemoveRange(MaxHistory, History.Count - MaxHistory);
    }

    /// <summary>A bookmark (the same address only once, without its query string, as in the history); false when there are already
    /// <see cref="MaxBookmarks"/>.</summary>
    public bool Bookmark(string title, Uri url)
    {
        string u = WebAccess.Shown(url);
        if (Bookmarks.Any(b => b.Url == u)) return true;
        if (Bookmarks.Count >= MaxBookmarks) return false;
        Bookmarks.Add(new WebBookmark(Trim(title, u), u));
        return true;
    }

    /// <summary>Why a cloud address cannot be used (a key of the words), or null: https, or http on this computer itself.</summary>
    public static string? CheckCloud(string url)
    {
        if (url.Length > MaxUrl || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u)) return "chat.cloud.badurl";
        bool local = System.Net.IPAddress.TryParse(u.Host.Trim('[', ']'), out var ip) && System.Net.IPAddress.IsLoopback(ip);
        if (WebAccess.Check(url) is null) return "chat.cloud.badurl";
        if (WebAccess.Check(url, httpsOnly: !local) is null) return "chat.cloud.https";
        if (u.Query.Length > 0 || u.Fragment.Length > 0) return "chat.cloud.badurl";
        return null;
    }

    // ---------------------------------------------------------------- the keys (DPAPI, this Windows user)

    private static DpapiTokenStore Store(string folder) => new(Path.Combine(folder, KeysFile));

    /// <summary>The key of a cloud model; null when there is none (or it cannot be read).</summary>
    /// <summary>agy648 #13: the keys file is read and written one at a time.</summary>
    private static readonly Lock KeysLock = new();

    public static string? Key(string? folder, string id)
    {
        if (folder is null) return null;
        lock (KeysLock) return Str(Store(folder).Load()?[id]);
    }

    /// <summary>Keeps (or, with an empty key, forgets) a cloud model's key. False when DPAPI cannot keep it.</summary>
    public static bool SetKey(string? folder, string id, string? key)
    {
        if (folder is null) return false;
        lock (KeysLock)
            try
            {
                var store = Store(folder);
                var all = store.Load() ?? new JsonObject();
                if (string.IsNullOrEmpty(key)) all.Remove(id); else all[id] = key;
                if (all.Count == 0) store.Delete(); else store.Save(all);
                return true;
            }
            catch (Exception e) when (e is SyncError or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { return false; }
    }

    /// <summary>What is shown of a key: "••••" and its last 4 characters.</summary>
    public static string Tail(string? key) => string.IsNullOrEmpty(key) ? "" : "••••" + (key.Length > 4 ? key[^4..] : "");

    private static IEnumerable<JsonNode?> Items(JsonNode? n) => n is JsonArray a ? a : [];

    private static string? Str(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? (string?)v : null;

    private static string? Url(JsonNode? n) => Str(n) is { Length: <= MaxUrl } s && WebAccess.Check(s) is { } u ? u.AbsoluteUri : null;

    private static string Name(JsonNode? n, string fallback) => Trim(Str(n) ?? "", fallback);

    private static string Trim(string s, string fallback)
    {
        s = new string([.. s.Where(c => !char.IsControl(c))]).Trim();
        if (s.Length == 0) s = fallback;
        return s.Length > 300 ? s[..300] : s;
    }
}
