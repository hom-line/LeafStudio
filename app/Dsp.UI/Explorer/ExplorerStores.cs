using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>Reading and writing the 檔案總管's small JSON files: a broken or missing file reads as empty, and a write
/// goes to a new file first and then replaces the old one, so a crash never leaves half a file.</summary>
internal static class ExplorerJson
{
    public static JsonObject Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return new JsonObject();
            return JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new JsonObject(); }
    }

    public static bool Write(string path, JsonObject node)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static List<string> Strings(JsonNode? node) =>
        node is JsonArray a ? a.Select(n => n?.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : null)
            .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList() : [];
}

/// <summary>S6.21 (E2 A): the folders where the person allowed changes from the 檔案總管
/// (<c>%LOCALAPPDATA%\Leaf Studio\explorer\grants.json</c>). They can be taken back at any time.</summary>
public sealed class GrantStore
{
    private readonly string _path;
    private readonly object _gate = new();
    private List<string> _folders;

    public GrantStore(string folder)
    {
        _path = Path.Combine(folder, "grants.json");
        _folders = ExplorerJson.Strings(ExplorerJson.Read(_path)["folders"]).Where(Usable).ToList();
    }

    public string FilePath => _path;

    /// <summary>Only local folders written in full (no network or device paths, no "..", not a whole drive) are kept
    /// from grants.json.</summary>
    private static bool Usable(string f) =>
        !string.IsNullOrWhiteSpace(f) && !f.StartsWith(@"\\", StringComparison.Ordinal) && !f.StartsWith("//", StringComparison.Ordinal)
        && Path.IsPathFullyQualified(f) && string.Equals(Path.GetFullPath(f).TrimEnd('\\'), f.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
        && f.TrimEnd('\\').Length > 2 && ExplorerPaths.DriveTypeOf(Path.GetPathRoot(f)!) != DriveType.Network;

    public IReadOnlyList<string> Folders { get { lock (_gate) return _folders.ToList(); } }

    internal void Add(string folder)
    {
        lock (_gate)
        {
            if (_folders.Any(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase))) return;
            _folders.Add(folder);
            Save();
        }
    }

    /// <summary>Takes back the allowance of <paramref name="folder"/>. Returns whether it was there.</summary>
    public bool Remove(string folder)
    {
        lock (_gate)
        {
            int removed = _folders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
            if (removed > 0) Save();
            return removed > 0;
        }
    }

    private void Save() => ExplorerJson.Write(_path, new JsonObject
    {
        ["version"] = 1,
        ["folders"] = new JsonArray(_folders.Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()),
    });
}

/// <summary>One 最近使用的檔案 or 常用資料夾 entry.</summary>
public sealed record QuickEntry(string Path, int Count, DateTimeOffset Last);

/// <summary>S6.30 (G5 A): a 文件筆記 ("note") or project ("project") that was opened: only its ids and the time.</summary>
public sealed record QuickItem(string Kind, Guid Project, Guid Item, DateTimeOffset Last);

/// <summary>S6.21 (E3 A): 快速存取, kept by Leaf Studio itself in <c>%LOCALAPPDATA%\Leaf Studio\explorer\quick.json</c>
/// (Windows' own history is never read). 已釘選 (first time: 桌面, 下載, 文件, 圖片), 常用資料夾 (how often a folder
/// was opened in the 檔案總管; at most 10 shown) and 最近使用的檔案 (opened or loaded in Leaf Studio; at most 20).
/// Recording can be turned off; entries can be removed one by one or all at once.</summary>
public sealed class QuickAccessStore
{
    public const int MaxFrequent = 10, MaxRecent = 20, MaxItems = 20, KeepFrequent = 50;

    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly List<string> _pinned;
    private readonly List<QuickEntry> _frequent;
    private readonly List<QuickEntry> _recent;
    private readonly List<QuickItem> _items;
    private bool _record;

    public QuickAccessStore(string folder, IEnumerable<string> defaultPins, TimeProvider? clock = null)
    {
        _path = Path.Combine(folder, "quick.json");
        _clock = clock ?? TimeProvider.System;
        bool fresh = !File.Exists(_path);
        var node = ExplorerJson.Read(_path);
        _pinned = fresh ? defaultPins.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : ExplorerJson.Strings(node["pinned"]);
        _frequent = Entries(node["frequent"]);
        _recent = Entries(node["recent"]);
        _items = Items(node["items"]);
        _record = node["record"] is JsonValue v && v.GetValueKind() == JsonValueKind.False ? false : true;
        if (fresh) Save();
    }

    public event Action? Changed;

    public string FilePath => _path;

    public bool Recording { get { lock (_gate) return _record; } }

    public IReadOnlyList<string> Pinned { get { lock (_gate) return _pinned.ToList(); } }

    /// <summary>常用資料夾: the most opened folders that are not pinned, most first (at most <see cref="MaxFrequent"/>).</summary>
    public IReadOnlyList<QuickEntry> Frequent
    {
        get
        {
            lock (_gate)
                return _frequent.Where(f => !_pinned.Contains(f.Path, StringComparer.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.Count).ThenByDescending(f => f.Last).Take(MaxFrequent).ToList();
        }
    }

    /// <summary>最近使用的檔案, newest first.</summary>
    public IReadOnlyList<QuickEntry> Recent { get { lock (_gate) return _recent.OrderByDescending(r => r.Last).ToList(); } }

    /// <summary>S6.30: the 文件筆記 and projects opened last, newest first.</summary>
    public IReadOnlyList<QuickItem> RecentItems { get { lock (_gate) return _items.OrderByDescending(r => r.Last).ToList(); } }

    public bool IsPinned(string path) { lock (_gate) return _pinned.Contains(path, StringComparer.OrdinalIgnoreCase); }

    public void Pin(string path) => Change(() =>
    {
        if (_pinned.Contains(path, StringComparer.OrdinalIgnoreCase)) return false;
        _pinned.Add(path);
        return true;
    });

    public void Unpin(string path) => Change(() => _pinned.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) > 0);

    /// <summary>Moves a pinned folder to position <paramref name="index"/> (dragging in the left pane).</summary>
    public void MovePinned(string path, int index) => Change(() =>
    {
        int at = _pinned.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return false;
        string item = _pinned[at];
        _pinned.RemoveAt(at);
        _pinned.Insert(Math.Clamp(index, 0, _pinned.Count), item);
        return at != index;
    });

    /// <summary>A folder was opened in the 檔案總管 (nothing when recording is off).</summary>
    public void NoteFolder(string path) => Change(() =>
    {
        if (!_record) return false;
        Bump(_frequent, path, KeepFrequent);
        return true;
    });

    /// <summary>A file was opened or loaded in Leaf Studio (nothing when recording is off).</summary>
    public void NoteFile(string path) => Change(() =>
    {
        if (!_record || string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        Bump(_recent, path, MaxRecent);
        return true;
    });

    /// <summary>A 文件筆記 or a project was opened (nothing when recording is off).</summary>
    public void NoteItem(string kind, Guid project, Guid item) => Change(() =>
    {
        if (!_record) return false;
        _items.RemoveAll(i => i.Kind == kind && i.Project == project && i.Item == item);
        _items.Add(new QuickItem(kind, project, item, _clock.GetUtcNow()));
        if (_items.Count > MaxItems) _items.Remove(_items.MinBy(i => i.Last)!);
        return true;
    });

    public void RemoveFrequent(string path) => Change(() => _frequent.RemoveAll(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)) > 0);

    public void RemoveRecent(string path) => Change(() => _recent.RemoveAll(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)) > 0);

    /// <summary>清除全部紀錄: 常用資料夾 and 最近使用的檔案 (the pins stay).</summary>
    public void ClearHistory() => Change(() =>
    {
        bool any = _frequent.Count + _recent.Count + _items.Count > 0;
        _frequent.Clear();
        _recent.Clear();
        _items.Clear();
        return any;
    });

    /// <summary>Turns recording on or off. Turning it off also clears what was recorded.</summary>
    public void SetRecording(bool on) => Change(() =>
    {
        if (_record == on) return false;
        _record = on;
        if (!on)
        {
            _frequent.Clear();
            _recent.Clear();
            _items.Clear();
        }
        return true;
    });

    /// <summary>The group a recent file is shown under: "today", "yesterday", "week" (the last 7 days) or "earlier".</summary>
    public static string Group(DateTimeOffset at, DateTimeOffset now)
    {
        var day = at.ToLocalTime().Date;
        var today = now.ToLocalTime().Date;
        if (day >= today) return "today";
        if (day == today.AddDays(-1)) return "yesterday";
        if (day > today.AddDays(-7)) return "week";
        return "earlier";
    }

    private void Bump(List<QuickEntry> list, string path, int keep)
    {
        var now = _clock.GetUtcNow();
        int at = list.FindIndex(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        if (at >= 0) list[at] = list[at] with { Count = list[at].Count + 1, Last = now };
        else list.Add(new QuickEntry(path, 1, now));
        if (list.Count > keep)
        {
            var drop = list.OrderBy(e => e.Last).Take(list.Count - keep).ToList();
            foreach (var d in drop) list.Remove(d);
        }
    }

    private void Change(Func<bool> body)
    {
        bool changed;
        lock (_gate)
        {
            changed = body();
            if (changed) Save();
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>"items" is written only when a 文件筆記 or a project is in 最近: without one the file is the same as before S6.30.</summary>
    private void Save()
    {
        var node = new JsonObject
        {
            ["version"] = 1,
            ["record"] = _record,
            ["pinned"] = new JsonArray(_pinned.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
            ["frequent"] = Array(_frequent),
            ["recent"] = Array(_recent),
        };
        if (_items.Count > 0)
            node["items"] = new JsonArray(_items.Select(i => (JsonNode?)new JsonObject
            {
                ["kind"] = i.Kind,
                ["project"] = i.Project.ToString("D"),
                ["item"] = i.Item.ToString("D"),
                ["last"] = i.Last.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            }).ToArray());
        ExplorerJson.Write(_path, node);
    }

    private static List<QuickItem> Items(JsonNode? node)
    {
        var list = new List<QuickItem>();
        foreach (var n in (node as JsonArray ?? []).OfType<JsonObject>())
        {
            string Text(string key) => n[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
            if (Text("kind") is "note" or "project" && Guid.TryParse(Text("project"), out var project) && Guid.TryParse(Text("item"), out var item)
                && DateTimeOffset.TryParse(Text("last"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var last))
                list.Add(new QuickItem(Text("kind"), project, item, last));
        }
        return list;
    }

    private static JsonArray Array(List<QuickEntry> list) => new(list.Select(e => (JsonNode?)new JsonObject
    {
        ["path"] = e.Path,
        ["count"] = e.Count,
        ["last"] = e.Last.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
    }).ToArray());

    private static List<QuickEntry> Entries(JsonNode? node)
    {
        var list = new List<QuickEntry>();
        if (node is not JsonArray a) return list;
        foreach (var n in a.OfType<JsonObject>())
        {
            try
            {
                string? path = n["path"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) continue;
                int count = n["count"] is JsonValue c && c.TryGetValue<int>(out int ci) ? Math.Max(1, ci) : 1;
                var last = n["last"] is JsonValue l && l.TryGetValue<string>(out var ls)
                    && DateTimeOffset.TryParse(ls, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var lt) ? lt : DateTimeOffset.UnixEpoch;
                list.Add(new QuickEntry(path, count, last));
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException) { }
        }
        return list;
    }
}

/// <summary>S6.21 (E5 A): which view each folder was last shown in ("details", "icons", and since S6.83f "medium" and "small"), in
/// <c>explorer\views.json</c>; the newest 500 folders are kept.</summary>
public sealed class ViewModeStore
{
    public const int Keep = 500;
    private readonly string _path;
    private readonly object _gate = new();
    private readonly List<KeyValuePair<string, string>> _modes = [];

    public ViewModeStore(string folder)
    {
        _path = Path.Combine(folder, "views.json");
        if (ExplorerJson.Read(_path)["folders"] is JsonObject o)
            foreach (var (k, v) in o)
                if (v is JsonValue jv && jv.TryGetValue<string>(out var s) && ExplorerViewModel.ViewModes.Contains(s)) _modes.Add(new(k, s));
    }

    public string For(string folder)
    {
        lock (_gate) return _modes.FirstOrDefault(m => string.Equals(m.Key, folder, StringComparison.OrdinalIgnoreCase)).Value ?? "details";
    }

    public void Set(string folder, string mode)
    {
        if (!ExplorerViewModel.ViewModes.Contains(mode)) return;
        lock (_gate)
        {
            _modes.RemoveAll(m => string.Equals(m.Key, folder, StringComparison.OrdinalIgnoreCase));
            _modes.Add(new(folder, mode));
            if (_modes.Count > Keep) _modes.RemoveRange(0, _modes.Count - Keep);
            var o = new JsonObject();
            foreach (var m in _modes) o[m.Key] = m.Value;
            ExplorerJson.Write(_path, new JsonObject { ["version"] = 1, ["folders"] = o });
        }
    }
}

/// <summary>S6.83h (H1, H5 A): the switches of 檢視選項 ▾, one set for every folder and every 檔案總管 window, in
/// <c>explorer\options.json</c>. 預覽窗格 and 詳細資料窗格 are never both on (H2 A).</summary>
public sealed class ExplorerOptionsStore
{
    public static readonly IReadOnlyList<string> Keys = ["preview", "details", "checks", "extensions", "hidden"];
    private static readonly Dictionary<string, bool> Defaults = new() { ["preview"] = true, ["details"] = false, ["checks"] = false, ["extensions"] = true, ["hidden"] = false };
    private readonly string _path;
    private readonly object _gate = new();
    private readonly Dictionary<string, bool> _on = new(Defaults);

    public ExplorerOptionsStore(string folder)
    {
        _path = Path.Combine(folder, "options.json");
        var o = ExplorerJson.Read(_path);
        foreach (string k in Keys)
            if (o[k] is JsonValue v && v.TryGetValue<bool>(out bool b)) _on[k] = b;
        if (_on["preview"] && _on["details"]) _on["details"] = false;
    }

    /// <summary>Raised after a switch changed (on the thread that changed it).</summary>
    public event Action<string>? Changed;

    public bool this[string key]
    {
        get { lock (_gate) return _on.TryGetValue(key, out bool b) && b; }
    }

    public void Set(string key, bool on)
    {
        if (!Keys.Contains(key)) return;
        var changed = new List<string>();
        lock (_gate)
        {
            if (_on[key] == on) return;
            _on[key] = on;
            changed.Add(key);
            string other = key == "preview" ? "details" : key == "details" ? "preview" : "";
            if (on && other.Length > 0 && _on[other])
            {
                _on[other] = false;
                changed.Add(other);
            }
            var o = new JsonObject { ["version"] = 1 };
            foreach (string k in Keys) o[k] = _on[k];
            ExplorerJson.Write(_path, o);
        }
        foreach (string k in changed) Changed?.Invoke(k);
    }
}
