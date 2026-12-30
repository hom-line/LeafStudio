using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Dsp;

/// <summary>S4.13a (spec `_handoff/S4_13_PERIPHERAL_SPEC_zh_TW.md` 2.1, D168 A): the C# version of app_store.py:
/// the history (歷史紀錄) and the usage statistics (使用統計), in the SAME files and format as the Tk version, so both
/// see one history until the Tk version retires. Only this computer; atomic writes (".tmp" then replace); "uploaded"
/// is always false; nothing here talks to the network.</summary>
public static class AppStore
{
    /// <summary>app_store: HISTORY_SCHEMA, STATS_SCHEMA, MAX_HISTORY.</summary>
    public const string HistorySchema = "dsp.history/1", StatsSchema = "dsp.usage-stats/1";
    public const int MaxHistory = 500;
    /// <summary>The support prompt (app_store constants): one document worked on 5 minutes, or 3 exports within 5
    /// minutes; at most once a day; "do not remind me" = 7 days.</summary>
    public const double DocSeconds = 5 * 60, ExportWindow = 5 * 60, PromptCooldown = 24 * 3600;
    public const int ExportsInWindow = 3, SnoozeDays = 7;
    /// <summary>community_ui.LICENSE_NOTICE_VERSION: the first-launch notice the user must have accepted.</summary>
    public const string NoticeVersion = "draft-0.7.6-1";

    /// <summary>dsp_core.paths.data_dir: %APPDATA%\Leaf Studio (S6.20 R5 A; was %APPDATA%\DuplexScanPDF), where APPDATA
    /// is the ENVIRONMENT VARIABLE (trimmed) as in the Tk version (.NET's known-folder lookup ignores it, and the test
    /// suite and kits point it at throw-away folders); empty or blank = ~\.leafstudio (was ~\.duplexscanpdf).</summary>
    public static string DefaultDataDir()
    {
        string appData = (Environment.GetEnvironmentVariable("APPDATA") ?? "").Trim();
        return appData.Length > 0
            ? DataFolders.Roaming(appData)
            : DataFolders.Profile(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    /// <summary>crash_log.log_dir: DataDir\logs.</summary>
    public static string LogDir(string dataDir) => Path.Combine(dataDir, "logs");

    /// <summary>app_store.iso: local time "yyyy-MM-dd HH:mm:ss" of seconds since 1970 (UTC); "" for 0.</summary>
    public static string Iso(double seconds)
    {
        if (seconds == 0 || double.IsNaN(seconds)) return "";
        try
        {
            return DateTime.UnixEpoch.AddTicks((long)Math.Floor(seconds) * TimeSpan.TicksPerSecond).ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
        catch (ArgumentOutOfRangeException) { return ""; }
    }

    /// <summary>history_ui.human_size: "%d B" below 1024, else "%.1f KB" / "MB" / "GB" (GB is the last unit), with a
    /// dot as the decimal mark; the same digits as Python's formatting (T107 compares).</summary>
    public static string HumanSize(double bytes)
    {
        double n = bytes;
        string[] units = ["B", "KB", "MB", "GB"];
        foreach (string unit in units)
        {
            if (n < 1024 || unit == "GB")
                return unit == "B"
                    ? ((long)Math.Truncate(n)).ToString(CultureInfo.InvariantCulture) + " B"
                    : n.ToString("F1", CultureInfo.InvariantCulture) + " " + unit;
            n /= 1024;
        }
        return "";
    }

    /// <summary>app_store.format_duration: "%d 小時 %d 分" from one hour, else "%d 分" (whole minutes, truncated);
    /// English as the Tk version's i18n_en ("%d h %d min", "%d min").</summary>
    public static string FormatDuration(double seconds, bool english = false)
    {
        long s = double.IsNaN(seconds) ? 0 : (long)Math.Truncate(seconds);
        long h = FloorDiv(s, 3600), m = FloorDiv(s - h * 3600, 60);
        if (h != 0) return string.Format(CultureInfo.InvariantCulture, ShellText.Pick(english, HoursMinutes), h, m);
        return string.Format(CultureInfo.InvariantCulture, ShellText.Pick(english, Minutes), m);
    }

    /// <summary>S6.59 (M3 A): the duration texts, for the language files.</summary>
    internal static readonly (string Zh, string En) HoursMinutes = ("{0} 小時 {1} 分", "{0} h {1} min"), Minutes = ("{0} 分", "{0} min");

    public static IEnumerable<(string Zh, string En)> Phrases() => [HoursMinutes, Minutes];

    private static long FloorDiv(long a, long b) => (long)Math.Floor((double)a / b);

    /// <summary>app_store.support_reason: "long_document", "many_exports" or null (see the constants above).</summary>
    public static string? SupportReason(double docSeconds, IReadOnlyList<double> exportTimes, double now, double lastPrompt = 0, double snoozeUntil = 0)
    {
        if (now < snoozeUntil || (lastPrompt != 0 && now - lastPrompt < PromptCooldown)) return null;
        if (docSeconds >= DocSeconds) return "long_document";
        int recent = exportTimes.Count(t => now - t <= ExportWindow);
        return recent >= ExportsInWindow ? "many_exports" : null;
    }

    /// <summary>home_recent.recent_pdfs: newest first (by recorded_at), "open" and "export" records whose path ends in
    /// ".pdf" (any case) and exists, one per path (compared case-insensitively on the full path), at most
    /// <paramref name="n"/>. Empty when the history is null or turned off.</summary>
    public static IReadOnlyList<HistoryItem> RecentPdfs(History? history, int n = 5, Func<string, bool>? exists = null)
    {
        if (history is null || !history.Enabled) return [];
        exists ??= File.Exists;
        var output = new List<HistoryItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in history.Items.Where(i => i.Kind is "open" or "export").OrderByDescending(i => i.RecordedAt))
        {
            string path = item.Path;
            string key;
            try { key = path.Length > 0 ? Path.GetFullPath(path).ToLowerInvariant() : ""; }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { key = path.ToLowerInvariant(); }
            if (!path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || seen.Contains(key) || !exists(path)) continue;
            seen.Add(key);
            output.Add(item);
            if (output.Count >= n) break;
        }
        return output;
    }

    // ------------------------------------------------------------------ shared helpers
    /// <summary>app_store.device_name: platform.node() or "PC".</summary>
    public static string DeviceName()
    {
        try { return Environment.MachineName is { Length: > 0 } n ? n : "PC"; }
        catch (InvalidOperationException) { return "PC"; }
    }

    internal static double UnixNow() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    internal static double ToUnix(DateTime utc) => (utc - DateTime.UnixEpoch).TotalSeconds;

    /// <summary>app_store.file_times: (created, modified, size) of a file or folder (size 0 for a folder); null when
    /// it cannot be read (Python's OSError).</summary>
    internal static (double Created, double Modified, long Size)? FileTimes(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var f = new FileInfo(path);
                return (ToUnix(f.CreationTimeUtc), ToUnix(f.LastWriteTimeUtc), f.Length);
            }
            if (Directory.Exists(path))
            {
                var d = new DirectoryInfo(path);
                return (ToUnix(d.CreationTimeUtc), ToUnix(d.LastWriteTimeUtc), 0);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    /// <summary>S6.77 (Q1 A #5): one lock for every settings file of the program: a read, change and write is never mixed with another
    /// (two changes at the same time each kept, not one lost). <see cref="ShellSettings"/> takes it too.</summary>
    internal static readonly object WriteLock = new();

    /// <summary>S6.77 (Q1 A #5): reads the object (none or unreadable: empty), changes it and writes it, all under <see cref="WriteLock"/>.</summary>
    internal static void ChangeObject(string path, Action<JsonObject> change)
    {
        lock (WriteLock)
        {
            var d = ReadObject(path, out _) ?? [];
            change(d);
            WriteObject(path, d);
        }
    }

    /// <summary>app_store._load: the object in the file; <paramref name="missing"/> when there is no file; null when it
    /// cannot be read or is not a JSON object.</summary>
    internal static JsonObject? ReadObject(string path, out bool missing)
    {
        missing = false;
        try
        {
            if (!File.Exists(path)) { missing = true; return null; }
            return JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
    }

    /// <summary>app_store._save: the folder made, the JSON written to "name.tmp", then replacing the file.</summary>
    internal static void WriteObject(string path, JsonObject data)
    {
        lock (WriteLock)
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, data.ToJsonString(WriteOptions), new UTF8Encoding(false));
            Replace(tmp, path);
        }
    }

    /// <summary>The waits between tries of <see cref="Replace"/> (ms); about 0.3 s in all. Tests may change them.</summary>
    internal static int[] ReplaceWaits = [10, 20, 30, 40, 50, 60, 70];

    /// <summary>Account-menu T129 fix (user: 「修存檔」, 2026-12-29): moves <paramref name="tmp"/> over <paramref name="path"/>.
    /// Windows refuses to replace a file another program is reading at that moment (an anti-virus, a backup, or a
    /// test reading the settings), so a refused replace waits a little and tries again; the last refusal is thrown.</summary>
    internal static void Replace(string tmp, string path)
    {
        var waits = ReplaceWaits;
        for (int i = 0; ; i++)
        {
            try { File.Move(tmp, path, overwrite: true); return; }
            catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && i < waits.Length && File.Exists(tmp))
            {
                Thread.Sleep(waits[i]);
            }
        }
    }

    /// <summary>Python's bool(x) of a JSON value; <paramref name="otherwise"/> when it is missing.</summary>
    internal static bool Truthy(JsonNode? n, bool otherwise) => n switch
    {
        null => otherwise,
        JsonValue v when v.GetValueKind() == JsonValueKind.True => true,
        JsonValue v when v.GetValueKind() == JsonValueKind.False => false,
        JsonValue v when v.GetValueKind() == JsonValueKind.Number => Num(v) != 0,
        JsonValue v when v.GetValueKind() == JsonValueKind.String => ((string)v!).Length > 0,
        JsonArray a => a.Count > 0,
        JsonObject o => o.Count > 0,
        _ => false,
    };

    internal static double Num(JsonNode? n, double otherwise = 0)
    {
        if (n is JsonValue v)
        {
            switch (v.GetValueKind())
            {
                case JsonValueKind.Number:
                    return double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : otherwise;
                case JsonValueKind.True: return 1;
                case JsonValueKind.False: return 0;
            }
        }
        return otherwise;
    }

    internal static bool IsNumber(JsonNode? n) => n is JsonValue v && v.GetValueKind() is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False;

    internal static string Str(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? (string)v! : n is null ? "" : n.ToJsonString();

    internal static int? IntOrNull(JsonNode? n) => IsNumber(n) ? (int)Num(n) : null;

    /// <summary>A whole number as a JSON integer (as Python's int), anything else as a float.</summary>
    internal static JsonNode NumberNode(double v, bool asFloat = false) =>
        !asFloat && v == Math.Floor(v) && Math.Abs(v) < 1e15 ? JsonValue.Create((long)v) : JsonValue.Create(v);
}

/// <summary>One history record (app_store.History.add). Times are seconds since 1970 (UTC), as the Tk version
/// stores them. <see cref="Exists"/> is set only on copies made by <see cref="History.Refresh"/>. Fields this version
/// does not know (from a newer Tk version or sync) are kept when the file is written again.</summary>
public sealed record HistoryItem
{
    public required string Id { get; init; }
    /// <summary>"export", "open" or "translate".</summary>
    public required string Kind { get; init; }
    public required string Name { get; init; }
    public required string Folder { get; init; }
    public required string Path { get; init; }
    public bool IsFolder { get; init; }
    public double Created { get; init; }
    public double Modified { get; init; }
    public long Size { get; init; }
    public int? Pages { get; init; }
    public int? Sources { get; init; }
    public string Mode { get; init; } = "";
    public string AppVersion { get; init; } = "";
    public string Device { get; init; } = "";
    public double RecordedAt { get; init; }
    /// <summary>Null on stored records; true / false on <see cref="History.Refresh"/>'s copies.</summary>
    public bool? Exists { get; init; }
}

/// <summary>app_store.History on <c>history.json</c>: { "schema", "enabled", "items", "uploaded": false }. D168 A: the
/// Tk version may write the same file while Leaf runs, so every change reads the file again first, applies itself
/// and writes (the last writer of one record wins, as between the Tk version's own windows). Thread: one thread
/// changes it at a time (the UI thread); <see cref="Items"/> and <see cref="Refresh"/> may be read from others.</summary>
public sealed class History
{
    public static readonly IReadOnlyList<string> Kinds = ["export", "open", "translate"];
    private static readonly string[] Known = ["schema", "enabled", "items", "uploaded"];

    private readonly string _path;
    private readonly object _gate = new();
    /// <summary>Held across Reload, the change and Save, so a sync thread and the UI never lose each other's change (S4.15).</summary>
    private readonly object _io = new();
    private bool _enabled = true;
    private List<JsonObject> _items = [];
    private JsonObject _extra = [];
    private IReadOnlyList<HistoryItem>? _view;

    /// <summary>Reads <paramref name="path"/> (default DataDir\history.json); a missing or broken file is an empty,
    /// enabled history. Items without a path are dropped (as the Tk version).</summary>
    public History(string? path = null)
    {
        _path = path ?? Path.Combine(AppStore.DefaultDataDir(), "history.json");
        Load(initial: true);
    }

    public string FilePath => _path;
    public bool Enabled { get { lock (_gate) return _enabled; } }

    /// <summary>Newest first, as stored.</summary>
    public IReadOnlyList<HistoryItem> Items
    {
        get
        {
            lock (_gate)
                return _view ??= _items.Select(ToItem).ToList();
        }
    }

    /// <summary>Reads the file again (D168).</summary>
    public void Reload() { lock (_io) Load(initial: false); }

    private void Load(bool initial)
    {
        var data = AppStore.ReadObject(_path, out bool missing);
        lock (_gate)
        {
            if (data is null)
            {
                // a missing file is empty; a file that cannot be read now (locked, half written by the other
                // program) keeps what this one knows, so a change never wipes the history
                if (!missing && !initial) return;
                data = [];
            }
            _enabled = AppStore.Truthy(data["enabled"], true);
            _items = (data["items"] as JsonArray ?? [])
                .OfType<JsonObject>()
                .Where(i => AppStore.Truthy(i["path"], false))
                .Select(i => (JsonObject)i.DeepClone())
                .ToList();
            _extra = [];
            foreach (var (k, v) in data)
                if (!Known.Contains(k)) _extra[k] = v?.DeepClone();
            _view = null;
        }
    }

    private void Save()
    {
        JsonObject data;
        lock (_gate)
        {
            data = new JsonObject
            {
                ["schema"] = AppStore.HistorySchema,
                ["enabled"] = _enabled,
                ["items"] = new JsonArray(_items.Take(AppStore.MaxHistory).Select(i => (JsonNode?)i.DeepClone()).ToArray()),
                ["uploaded"] = false,
            };
            foreach (var (k, v) in _extra) data[k] = v?.DeepClone();
        }
        AppStore.WriteObject(_path, data);
    }

    public void SetEnabled(bool on)
    {
        lock (_io)
        {
            Reload();
            lock (_gate) { _enabled = on; }
            Save();
        }
    }

    /// <summary>History.add: records one file or folder (the times and size read from the disk; an unreadable one
    /// gets now, now, 0); the same path and kind keeps its id and moves to the top; at most <see
    /// cref="AppStore.MaxHistory"/>. Null when turned off or the kind is unknown. Device = this computer's name.</summary>
    public HistoryItem? Add(string kind, string path, int? pages = null, int? sources = null, string mode = "", string appVersion = "", double? now = null)
    {
        lock (_io)
        {
            Reload();
            if (!Enabled || !Kinds.Contains(kind)) return null;
            double t = now ?? AppStore.UnixNow();
            string p = PyPath(path);
            var times = AppStore.FileTimes(p) ?? (t, t, 0);
            string folder = Path.GetDirectoryName(p) is { Length: > 0 } d ? d : (Path.IsPathRooted(p) ? p : ".");
            var item = new JsonObject
            {
                ["id"] = Guid.NewGuid().ToString("N"),
                ["kind"] = kind,
                ["name"] = Path.GetFileName(p),
                ["folder"] = folder,
                ["path"] = p,
                ["is_folder"] = Directory.Exists(p),
                ["created"] = times.Created,
                ["modified"] = times.Modified,
                ["size"] = times.Size,
                ["pages"] = pages,
                ["sources"] = sources,
                ["mode"] = mode,
                ["app_version"] = appVersion,
                ["device"] = AppStore.DeviceName(),
                ["recorded_at"] = t,
            };
            lock (_gate)
            {
                bool Same(JsonObject i) => AppStore.Str(i["path"]) == p && AppStore.Str(i["kind"]) == kind;
                var old = _items.FirstOrDefault(Same);
                if (old is not null) item["id"] = AppStore.Str(old["id"]);
                _items = [item, .. _items.Where(i => !Same(i))];
                if (_items.Count > AppStore.MaxHistory) _items.RemoveRange(AppStore.MaxHistory, _items.Count - AppStore.MaxHistory);
                _view = null;
            }
            Save();
            return ToItem(item);
        }
    }

    /// <summary>History.refresh: a copy with the current created / modified / size and Exists (the original when
    /// gone, Exists false). Reads the disk: call it off the UI thread for many items.</summary>
    public HistoryItem Refresh(HistoryItem item) =>
        AppStore.FileTimes(item.Path) is { } t
            ? item with { Exists = true, Created = t.Created, Modified = t.Modified, Size = t.Size }
            : item with { Exists = false };

    /// <summary>History.search: items whose name or folder contains <paramref name="text"/> (trimmed, any case), of
    /// <paramref name="kind"/> when given; stored order.</summary>
    public IReadOnlyList<HistoryItem> Search(string text = "", string? kind = null)
    {
        string t = (text ?? "").Trim().ToLowerInvariant();
        return Items.Where(i => (string.IsNullOrEmpty(kind) || i.Kind == kind)
                                && (t.Length == 0 || i.Name.ToLowerInvariant().Contains(t, StringComparison.Ordinal) || i.Folder.ToLowerInvariant().Contains(t, StringComparison.Ordinal)))
            .ToList();
    }

    /// <summary>S4.15: the stored items as JSON (with fields this version does not know), newest first.</summary>
    public JsonArray RawItems()
    {
        lock (_gate) return new JsonArray(_items.Select(i => (JsonNode?)i.DeepClone()).ToArray());
    }

    /// <summary>History.merge (S4.15 sync): union with items from another computer; an item needs an id and a path;
    /// the newer record (recorded_at) wins per id; newest first, at most <see cref="AppStore.MaxHistory"/>; always
    /// saved. Reads the file again first (D168).</summary>
    public void Merge(JsonArray items)
    {
        lock (_io)
        {
            Reload();
            lock (_gate)
            {
                var order = new List<string>();
                var byId = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
                foreach (var i in _items)
                {
                    string id = AppStore.Str(i["id"]);
                    if (!byId.ContainsKey(id)) order.Add(id);
                    byId[id] = i;
                }
                foreach (var n in items)
                {
                    if (n is not JsonObject i || !AppStore.Truthy(i["id"], false) || !AppStore.Truthy(i["path"], false)) continue;
                    string id = AppStore.Str(i["id"]);
                    if (!byId.TryGetValue(id, out var mine)) { order.Add(id); byId[id] = (JsonObject)i.DeepClone(); }
                    else if (SyncCore.Float(i["recorded_at"]) > SyncCore.Float(mine["recorded_at"])) byId[id] = (JsonObject)i.DeepClone();
                }
                _items = order.Select(id => byId[id]).OrderBy(i => -SyncCore.Float(i["recorded_at"])).Take(AppStore.MaxHistory).ToList();
                _view = null;
            }
            Save();
        }
    }

    public void Remove(string id)
    {
        lock (_io)
        {
            Reload();
            lock (_gate)
            {
                _items = _items.Where(i => AppStore.Str(i["id"]) != id).ToList();
                _view = null;
            }
            Save();
        }
    }

    public void Clear()
    {
        lock (_io)
        {
            Reload();
            lock (_gate)
            {
                _items = [];
                _view = null;
            }
            Save();
        }
    }

    /// <summary>str(Path(path)) on Windows: forward slashes turned around, no trailing separator (except a root).</summary>
    private static string PyPath(string path)
    {
        string p = path.Replace('/', '\\');
        while (p.Length > 1 && p.EndsWith('\\') && !(p.Length == 3 && p[1] == ':')) p = p[..^1];
        return p;
    }


    private static HistoryItem ToItem(JsonObject o) => new()
    {
        Id = AppStore.Str(o["id"]),
        Kind = AppStore.Str(o["kind"]),
        Name = AppStore.Str(o["name"]),
        Folder = AppStore.Str(o["folder"]),
        Path = AppStore.Str(o["path"]),
        IsFolder = AppStore.Truthy(o["is_folder"], false),
        Created = AppStore.Num(o["created"]),
        Modified = AppStore.Num(o["modified"]),
        Size = (long)AppStore.Num(o["size"]),
        Pages = AppStore.IntOrNull(o["pages"]),
        Sources = AppStore.IntOrNull(o["sources"]),
        Mode = o["mode"] is null ? "" : AppStore.Str(o["mode"]),
        AppVersion = o["app_version"] is null ? "" : AppStore.Str(o["app_version"]),
        Device = o["device"] is null ? "" : AppStore.Str(o["device"]),
        RecordedAt = AppStore.Num(o["recorded_at"]),
    };
}

/// <summary>app_store.companion: the numbers of the support page.</summary>
public sealed record Companion(int Days, double FirstUsed, int Launches, double ActiveSeconds, int Documents, int Exports, int Pages,
    int Translations, int Computers, bool Enabled);

/// <summary>app_store.UsageStats on <c>usage_stats.json</c>: { "schema", "enabled", "device_id", "counters",
/// "prompt", "other_devices", "uploaded": false }. Counters: first_used, last_used, launches, active_seconds, exports,
/// pages_exported, translation_exports, documents_opened (plus any the file has). Prompt: export_times, last_prompt,
/// snooze_until, shown, enabled. Off = nothing is counted (the prompt rules still run, as the Tk version). Every
/// change reads the file again first (D168); "other_devices" and unknown fields are written back unchanged.</summary>
public sealed class UsageStats
{
    private static readonly string[] Known = ["schema", "enabled", "device_id", "counters", "prompt", "other_devices", "uploaded"];
    private static readonly string[] TimeKeys = ["first_used", "last_used", "active_seconds"];
    private static readonly string[] SummedKeys = ["launches", "active_seconds", "exports", "pages_exported", "translation_exports", "documents_opened"];

    private readonly string _path;
    private readonly object _gate = new();
    /// <summary>Held across Reload, the change and Save, so a sync thread and the UI never lose each other's change (S4.15).</summary>
    private readonly object _io = new();
    private bool _enabled = true;
    private string _deviceId = Guid.NewGuid().ToString("N");
    private JsonObject _c = [];
    private JsonObject _prompt = [];
    private JsonObject _other = [];
    private JsonObject _extra = [];
    private double? _sessionStarted;
    private double? _docStarted;

    public UsageStats(string? path = null)
    {
        _path = path ?? Path.Combine(AppStore.DefaultDataDir(), "usage_stats.json");
        Load(initial: true);
    }

    public string FilePath => _path;
    public bool Enabled { get { lock (_gate) return _enabled; } }
    public string DeviceId { get { lock (_gate) return _deviceId; } }

    /// <summary>This computer's counters.</summary>
    public IReadOnlyDictionary<string, double> Counters
    {
        get
        {
            lock (_gate)
                return _c.Where(kv => AppStore.IsNumber(kv.Value)).ToDictionary(kv => kv.Key, kv => AppStore.Num(kv.Value));
        }
    }

    /// <summary>prompt["enabled"]: whether the support prompt may be shown (使用統計 page switch).</summary>
    public bool PromptEnabled { get { lock (_gate) return AppStore.Truthy(_prompt["enabled"], true); } }

    /// <summary>S4.15: this computer's counters as stored (dict(stats.c)).</summary>
    public JsonObject RawCounters()
    {
        lock (_gate) return (JsonObject)_c.DeepClone();
    }

    /// <summary>S4.15 sync (apply_merged): replaces "other_devices" and saves (even when counting is off, as Tk).
    /// Reads the file again first (D168).</summary>
    public void SetOtherDevices(JsonObject others)
    {
        lock (_io)
        {
            Reload();
            lock (_gate) _other = (JsonObject)others.DeepClone();
            Save();
        }
    }

    /// <summary>The number of other computers in "other_devices" (sync, S4.15).</summary>
    public int OtherDevices { get { lock (_gate) return _other.Count; } }

    public void Reload() { lock (_io) Load(initial: false); }

    private void Load(bool initial)
    {
        var data = AppStore.ReadObject(_path, out bool missing);
        lock (_gate)
        {
            if (data is null)
            {
                if (!missing && !initial) return;
                data = [];
            }
            _enabled = AppStore.Truthy(data["enabled"], true);
            if (data["device_id"] is JsonValue id && id.GetValueKind() == JsonValueKind.String && ((string)id!).Length > 0) _deviceId = (string)id!;
            _c = new JsonObject
            {
                ["first_used"] = 0, ["last_used"] = 0, ["launches"] = 0, ["active_seconds"] = 0.0, ["exports"] = 0,
                ["pages_exported"] = 0, ["translation_exports"] = 0, ["documents_opened"] = 0,
            };
            if (data["counters"] is JsonObject counters)
                foreach (var (k, v) in counters) _c[k] = v?.DeepClone();
            _prompt = new JsonObject { ["export_times"] = new JsonArray(), ["last_prompt"] = 0, ["snooze_until"] = 0, ["shown"] = 0, ["enabled"] = true };
            if (data["prompt"] is JsonObject prompt)
                foreach (var (k, v) in prompt) _prompt[k] = v?.DeepClone();
            _other = data["other_devices"] is JsonObject other ? (JsonObject)other.DeepClone() : [];
            _extra = [];
            foreach (var (k, v) in data)
                if (!Known.Contains(k)) _extra[k] = v?.DeepClone();
        }
    }

    private void Save()
    {
        JsonObject data;
        lock (_gate)
        {
            data = new JsonObject
            {
                ["schema"] = AppStore.StatsSchema,
                ["enabled"] = _enabled,
                ["device_id"] = _deviceId,
                ["counters"] = _c.DeepClone(),
                ["prompt"] = _prompt.DeepClone(),
                ["other_devices"] = _other.DeepClone(),
                ["uploaded"] = false,
            };
            foreach (var (k, v) in _extra) data[k] = v?.DeepClone();
        }
        AppStore.WriteObject(_path, data);
    }

    private double C(string key) => AppStore.Num(_c[key]);
    private void SetC(string key, double value) => _c[key] = AppStore.NumberNode(value, TimeKeys.Contains(key));
    private double P(string key) => AppStore.Num(_prompt[key]);

    public void SetEnabled(bool on)
    {
        lock (_io)
        {
            Reload();
            lock (_gate) _enabled = on;
            Save();
        }
    }

    public void SetPromptEnabled(bool on)
    {
        lock (_io)
        {
            Reload();
            lock (_gate) _prompt["enabled"] = on;
            Save();
        }
    }

    /// <summary>Every counter to 0 and the other computers forgotten (UsageStats.reset).</summary>
    public void Reset()
    {
        lock (_io)
        {
            Reload();
            lock (_gate)
            {
                foreach (string k in _c.Select(kv => kv.Key).ToList()) _c[k] = 0;
                _other = [];
            }
            Save();
        }
    }

    public void StartSession(double? now = null)
    {
        lock (_io)
        {
            double t = now ?? AppStore.UnixNow();
            Reload();
            bool save;
            lock (_gate)
            {
                _sessionStarted = t;
                save = _enabled;
                if (save)
                {
                    SetC("launches", C("launches") + 1);
                    SetC("first_used", C("first_used") != 0 ? C("first_used") : t);
                    SetC("last_used", t);
                }
            }
            if (save) Save();
        }
    }

    /// <summary>Adds the session's time (at most 24 hours) when counting.</summary>
    public void EndSession(double? now = null)
    {
        lock (_io)
        {
            double t = now ?? AppStore.UnixNow();
            Reload();
            bool save;
            lock (_gate)
            {
                save = _sessionStarted is { } started && started != 0 && _enabled;
                if (save)
                {
                    SetC("active_seconds", C("active_seconds") + Math.Max(0.0, Math.Min(t - _sessionStarted!.Value, 24 * 3600)));
                    SetC("last_used", t);
                }
                _sessionStarted = null;
            }
            if (save) Save();
        }
    }

    public void DocumentOpened(double? now = null)
    {
        lock (_io)
        {
            double t = now ?? AppStore.UnixNow();
            Reload();
            bool save;
            lock (_gate)
            {
                _docStarted = t;
                save = _enabled;
                if (save) SetC("documents_opened", C("documents_opened") + 1);
            }
            if (save) Save();
        }
    }

    public double DocumentSeconds(double? now = null)
    {
        lock (_gate)
            return _docStarted is { } started ? Math.Max(0.0, (now ?? AppStore.UnixNow()) - started) : 0.0;
    }

    /// <summary>UsageStats.record_export: counts (kind "pdf": exports and pages; otherwise translation_exports),
    /// remembers the export time (last 10 within the window) and returns the prompt reason or null.</summary>
    public string? RecordExport(int pages = 0, string kind = "pdf", double? now = null)
    {
        lock (_io)
        {
            double t = now ?? AppStore.UnixNow();
            Reload();
            string? reason;
            lock (_gate)
            {
                if (_enabled)
                {
                    string key = kind == "pdf" ? "exports" : "translation_exports";
                    SetC(key, C(key) + 1);
                    if (kind == "pdf") SetC("pages_exported", C("pages_exported") + pages);
                    SetC("last_used", t);
                }
                var times = (_prompt["export_times"] as JsonArray ?? []).Where(AppStore.IsNumber).Select(x => AppStore.Num(x)).Where(x => t - x <= AppStore.ExportWindow).ToList();
                times.Add(t);
                if (times.Count > 10) times = times[^10..];
                _prompt["export_times"] = new JsonArray(times.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
                reason = AppStore.SupportReason(DocumentSeconds(t), times, t, P("last_prompt"), P("snooze_until"));
            }
            Save();
            return reason;
        }
    }

    public void PromptShown(double? now = null)
    {
        lock (_io)
        {
            double t = now ?? AppStore.UnixNow();
            Reload();
            lock (_gate)
            {
                _prompt["last_prompt"] = t;
                _prompt["shown"] = (long)P("shown") + 1;
            }
            Save();
        }
    }

    public void Snooze(int days = AppStore.SnoozeDays, double? now = null)
    {
        lock (_io)
        {
            double t = now ?? AppStore.UnixNow();
            Reload();
            lock (_gate) _prompt["snooze_until"] = t + days * 86400.0;
            Save();
        }
    }

    /// <summary>UsageStats.summary: this computer's counters plus the other computers'.</summary>
    public IReadOnlyDictionary<string, double> Summary()
    {
        lock (_gate)
        {
            var total = _c.Where(kv => AppStore.IsNumber(kv.Value)).ToDictionary(kv => kv.Key, kv => AppStore.Num(kv.Value));
            foreach (var (_, dev) in _other)
            {
                var counters = dev?["counters"] as JsonObject;
                foreach (string k in SummedKeys)
                    total[k] = (total.TryGetValue(k, out double v) ? v : 0) + AppStore.Num(counters?[k]);
            }
            return total;
        }
    }

    /// <summary>app_store.companion.</summary>
    public Companion Companion(double? now = null)
    {
        double t = now ?? AppStore.UnixNow();
        var s = Summary();
        lock (_gate)
        {
            double first = C("first_used");
            foreach (var (_, dev) in _other)
            {
                double f = AppStore.Num((dev?["counters"] as JsonObject)?["first_used"]);
                if (f != 0 && (first == 0 || f < first)) first = f;
            }
            int days = first != 0 ? Math.Max(1, (int)Math.Floor((t - first) / 86400) + 1) : 0;
            double Get(string k) => s.TryGetValue(k, out double v) ? v : 0;
            return new Companion(days, first, (int)Get("launches"), Get("active_seconds"), (int)Get("documents_opened"), (int)Get("exports"),
                (int)Get("pages_exported"), (int)Get("translation_exports"), 1 + _other.Count, _enabled);
        }
    }
}

/// <summary>community_preferences.json (community_ui._community_store_path: %APPDATA%\DuplexScanPDF, the environment
/// variable as <see cref="AppStore.DefaultDataDir"/>): the first-launch notice (D171 A). Other keys of the file (the
/// Tk version's ui_language and more) are kept.</summary>
public sealed class CommunityPreferences
{
    private readonly string _path;

    public CommunityPreferences(string? path = null)
    {
        if (path is not null) { _path = path; return; }
        // community_ui._community_store_path: APPDATA or ~\AppData\Roaming (not ~\.leafstudio); S6.20: \Leaf Studio
        string appData = Environment.GetEnvironmentVariable("APPDATA") ?? "";
        if (appData.Length == 0) appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Roaming");
        _path = Path.Combine(DataFolders.Roaming(appData), "community_preferences.json");
    }

    public string FilePath => _path;

    /// <summary>accepted_notice_version == <see cref="AppStore.NoticeVersion"/> (read from the file each time).</summary>
    public bool NoticeAccepted => AppStore.ReadObject(_path, out _) is { } d && AppStore.Str(d["accepted_notice_version"]) == AppStore.NoticeVersion;

    /// <summary>Writes accepted_notice_version and accepted_notice_utc (ISO 8601 with offset, as Python's
    /// datetime.now(timezone.utc).isoformat()); false when the file cannot be written.</summary>
    public bool AcceptNotice(DateTimeOffset utcNow)
    {
        try
        {
            var u = utcNow.ToUniversalTime();
            string iso = u.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
            int micro = (int)(u.Ticks % TimeSpan.TicksPerSecond / 10);
            if (micro != 0) iso += "." + micro.ToString("000000", CultureInfo.InvariantCulture);
            AppStore.ChangeObject(_path, d =>
            {
                d["accepted_notice_version"] = AppStore.NoticeVersion;
                d["accepted_notice_utc"] = iso + "+00:00";
            });
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }
}

/// <summary>Spec 2.7: the text of 複製診斷資訊: versions and environment only. Never a path, a user or computer name,
/// a document, a password or a token (T110 scans for them).</summary>
public static class Diagnostics
{
    private const int ErrorLimit = 12;
    private static readonly Queue<string> RecentErrors = new();

    /// <summary>Record the exception type, or the original message from an operation that only used filesystem APIs.</summary>
    public static void Record(Exception error, bool fileSystemOperation = false)
    {
        string detail = error.GetType().Name;
        if (fileSystemOperation && error is IOException or UnauthorizedAccessException)
            detail += ": " + error.Message.ReplaceLineEndings(" ");
        if (detail.Length > 512) detail = detail[..512];
        lock (RecentErrors)
        {
            if (RecentErrors.Count >= ErrorLimit) RecentErrors.Dequeue();
            RecentErrors.Enqueue(detail);
        }
    }

    public static string IncludeErrors(string summary)
    {
        lock (RecentErrors)
            return RecentErrors.Count == 0 ? summary : summary + "\n\n" + string.Join("\n", RecentErrors);
    }

    /// <summary>Lines: "Leaf {version} (build {build})", ".NET {version}", "OS {RuntimeInformation.OSDescription}",
    /// "UI language {ui} (system {system})", "Engine {code or OK}", "algorithms built in".</summary>
    public static string Text(string version, string build, string uiLanguage, string systemLanguage, string? engineStatus, string? algoStatus) =>
        string.Join("\n",
            $"Leaf {version} (build {build})",
            $".NET {Environment.Version}",
            $"OS {RuntimeInformation.OSDescription.Trim()}",
            $"UI language {uiLanguage} (system {systemLanguage})",
            $"Engine {engineStatus ?? "OK"}",
            "algorithms built in");
}
