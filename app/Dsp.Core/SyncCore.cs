using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Dsp;

/// <summary>S4.15 (D195 A): sync_core.SyncError. <see cref="Code"/> is one of <see cref="SyncCore.Messages"/>' keys.</summary>
public sealed class SyncError(string code, string detail = "") : Exception(code + (detail.Length > 0 ? ": " + detail : ""))
{
    public string Code { get; } = code;
    public string Detail { get; } = detail;
}

/// <summary>A place the sync file lives: sync_core.FolderProvider or google_sync.GoogleDriveProvider.</summary>
public interface ISyncProvider
{
    string Name { get; }
    /// <summary>The remote payload (checked by <see cref="SyncCore.Validate"/>), or null when there is none yet.</summary>
    JsonObject? Read();
    void Write(JsonObject payload);
    void DeleteRemote();
}

/// <summary>sync_core.SyncSettings on <c>sync_settings.json</c> (shared with the Tk version, D196 A): provider
/// none / folder / google, folder, categories (settings and statistics on, history off by default), account (the
/// Google e-mail shown in the panel, not a secret), last_sync, last_error, device_id, consent_at.</summary>
public sealed class SyncSettings
{
    public string FilePath { get; }
    public string Provider { get; set; } = "none";
    public string Folder { get; set; } = "";
    public Dictionary<string, bool> Categories { get; } = new(SyncCore.DefaultCategories, StringComparer.Ordinal);
    public string Account { get; set; } = "";
    public double LastSync { get; set; }
    public string LastError { get; set; } = "";
    public string DeviceId { get; set; } = Guid.NewGuid().ToString("N");
    public double ConsentAt { get; set; }

    public SyncSettings(string? path = null)
    {
        FilePath = path ?? Path.Combine(AppStore.DefaultDataDir(), "sync_settings.json");
        var d = AppStore.ReadObject(FilePath, out _) ?? [];
        string p = d["provider"] is JsonValue pv && pv.GetValueKind() == JsonValueKind.String ? (string)pv! : "";
        Provider = p is "none" or "folder" or "google" ? p : "none";
        Folder = d["folder"] is null ? "" : AppStore.Str(d["folder"]);
        if (d["categories"] is JsonObject cats)
            foreach (var (k, v) in cats)
                if (SyncCore.CategoryKeys.Contains(k)) Categories[k] = AppStore.Truthy(v, false);
        Account = d["account"] is null ? "" : AppStore.Str(d["account"]);
        LastSync = SyncCore.Float(d["last_sync"]);
        LastError = d["last_error"] is null ? "" : AppStore.Str(d["last_error"]);
        if (AppStore.Truthy(d["device_id"], false)) DeviceId = AppStore.Str(d["device_id"]);
        ConsentAt = SyncCore.Float(d["consent_at"]);
    }

    public bool Category(string key) => Categories.TryGetValue(key, out bool on) && on;

    public void Save()
    {
        var cats = new JsonObject();
        foreach (var (k, v) in Categories) cats[k] = v;
        lock (AppStore.WriteLock)
            AppStore.WriteObject(FilePath, new JsonObject
            {
                ["provider"] = Provider, ["folder"] = Folder, ["categories"] = cats, ["account"] = Account,
                ["last_sync"] = AppStore.NumberNode(LastSync, asFloat: true), ["last_error"] = LastError, ["device_id"] = DeviceId,
                ["consent_at"] = AppStore.NumberNode(ConsentAt, asFloat: true), ["uploaded"] = false,
            });
    }

    /// <summary>codex677 #5: only the last sync and its error, over what the file has now (what was changed meanwhile stays).</summary>
    public void SaveStatus()
    {
        lock (AppStore.WriteLock)
        {
            if (!File.Exists(FilePath)) { Save(); return; }
            AppStore.ChangeObject(FilePath, o =>
            {
                o["last_sync"] = AppStore.NumberNode(LastSync, asFloat: true);
                o["last_error"] = LastError;
            });
        }
    }

    /// <summary>codex677 #5: read, changed and written under the settings lock (a change made meanwhile is not written over).</summary>
    public static void Edit(string path, Action<SyncSettings> change)
    {
        lock (AppStore.WriteLock)
        {
            var s = new SyncSettings(path);
            change(s);
            s.Save();
        }
    }
}

/// <summary>sync_core.sync_once's result.</summary>
public sealed record SyncReport(IReadOnlyList<string> Changed, int Devices, int HistoryItems, bool RemoteExisted);

/// <summary>S6.83r (S4 A): how the first sync after 訪客模式 goes: both kept (合併), only the other side's (只用雲端的), only this computer's (只用這台的).</summary>
public enum SyncStart { Merge, Cloud, This }

/// <summary>S6.83r: what the other side holds before the first sync (and this computer's history), to choose with.</summary>
public sealed record SyncPeek(bool HasData, int HistoryItems, int OtherDevices, double SettingsUpdated, int LocalHistoryItems, NotesPeek? Notes = null, NotesPeek? Chats = null,
    ProjectsPeek? Projects = null);

/// <summary>S6.83w (P7 A): how many projects, project notes and files each side has before the first project sync.</summary>
public sealed record ProjectsPeek(int RemoteProjects, int RemoteNotes, int RemoteFiles, int LocalProjects, int LocalNotes, int LocalFiles, bool Started)
{
    /// <summary>Both sides have projects and none were synced yet: the person is asked first.</summary>
    public bool NeedsAsk => !Started && RemoteProjects > 0 && LocalProjects > 0;
}

/// <summary>S4.15 (D195 A, D196 A): the Tk version's sync_core in C#. Only interface language and translation
/// settings, usage counters per computer and (off by default) history travel. Never: documents, PDFs, OCR text,
/// translations, handwriting and its memory, passwords, sign-in tokens.
/// <para>Leaf deviation (D196 A): the interface language Leaf shows is its own setting (ShellSettings), so the
/// panel passes <see cref="ReadLanguage"/> / <see cref="ApplyLanguage"/> and <see cref="ExtraSettingsFiles"/>; with
/// none of them set this behaves exactly as the Tk version (community_preferences.json only), which T127 checks.</para></summary>
public sealed class SyncCore
{
    public const string Schema = "dsp.sync/1", SyncFile = "DuplexScanPDF_sync.json";
    public static readonly IReadOnlyList<string> CategoryKeys = ["settings", "statistics", "history"];
    public static readonly IReadOnlyDictionary<string, bool> DefaultCategories =
        new Dictionary<string, bool>(StringComparer.Ordinal) { ["settings"] = true, ["statistics"] = true, ["history"] = false };
    /// <summary>What never travels. S6.83v (H5 A, the user 2026-12-27): Tk's 「手寫筆跡與筆跡記憶」 left the list, the handwriting memory is
    /// ticked in 同步內容 now (the ink inside notes always went with the notes).</summary>
    public static readonly IReadOnlyList<string> NeverSynced = ["文件與 PDF", "OCR 文字", "譯文", "密碼與登入憑證"];
    public static readonly IReadOnlyList<string> LanguageChoices = ["system", .. UiLanguages.All.Select(l => l.Code)];   // S6.58: the 55 interface languages
    private static readonly string[] TranslateKeys = ["target_lang", "kind", "url", "model", "grow"];
    private static readonly HashSet<string> LocalHosts = new(StringComparer.Ordinal) { "127.0.0.1", "localhost", "::1" };

    /// <summary>sync_core.SYNC_MESSAGES (Chinese; the English is in ShellText "sync.code.*").</summary>
    public static readonly IReadOnlyDictionary<string, string> Messages = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["FOLDER_MISSING"] = "同步資料夾不存在或無法寫入。",
        ["BAD_REMOTE"] = "同步檔不是 DuplexScanPDF 的格式，沒有覆蓋它。",
        ["NOT_CONFIGURED"] = "尚未設定同步。",
        ["GOOGLE_CLIENT_MISSING"] = "尚未設定 Google OAuth 用戶端（google_oauth_client.json）。請看 SYNC_GUIDE。",
        ["GOOGLE_AUTH_FAILED"] = "Google 登入沒有完成。",
        ["GOOGLE_TOKEN_MISSING"] = "尚未登入 Google，或登入已過期，請重新連結。",
        ["GOOGLE_HTTP"] = "Google 回應錯誤。",
        ["GOOGLE_NETWORK"] = "連不到 Google（請確認網路）。",
        ["TOKEN_STORE_UNAVAILABLE"] = "這台電腦無法安全保存登入憑證（需要 Windows DPAPI），只能在這次開啟期間使用。",
    };

    public string DataDir { get; }
    /// <summary>Leaf: the interface language to send (null = community_preferences.json's ui_language, as Tk).</summary>
    public Func<string?>? ReadLanguage { get; init; }
    /// <summary>Leaf: also called with a language that arrived from another computer (after Tk's file is written).</summary>
    public Action<string>? ApplyLanguage { get; init; }
    /// <summary>Leaf: more files whose time counts as "settings changed" (Leaf's own settings.json).</summary>
    public IReadOnlyList<string> ExtraSettingsFiles { get; init; } = [];
    /// <summary>app_store.device_name.</summary>
    public string DeviceName { get; init; } = AppStore.DeviceName();

    public SyncCore(string? dataDir = null) => DataDir = dataDir ?? AppStore.DefaultDataDir();

    private string F(string name) => Path.Combine(DataDir, name);

    // ------------------------------------------------------------------ local settings that may travel
    /// <summary>read_local_settings: ui_language and translate.{target_lang, kind, url, model, grow}.</summary>
    public JsonObject ReadLocalSettings()
    {
        var prefs = AppStore.ReadObject(F("community_preferences.json"), out _) ?? [];
        var engine = AppStore.ReadObject(F("translate_engine.json"), out _) ?? [];
        var values = new JsonObject();
        if (ReadLanguage is not null)
        {
            if (ReadLanguage() is { Length: > 0 } lang) values["ui_language"] = lang;
        }
        else if (AppStore.Truthy(prefs["ui_language"], false)) values["ui_language"] = prefs["ui_language"]!.DeepClone();
        foreach (string k in TranslateKeys)
            if (engine.ContainsKey(k)) values["translate." + k] = engine[k]?.DeepClone();
        return values;
    }

    /// <summary>apply_local_settings. A "local" translation engine from another computer is taken only when its
    /// address is on this computer (translate_core.check_local_url).</summary>
    public void ApplyLocalSettings(JsonObject values)
    {
        if (values["ui_language"] is JsonValue lv && lv.GetValueKind() == JsonValueKind.String && ShellText.NormalizeChoice((string)lv!) is { } lang)
        {   // S6.58: "en" from V10 or a newer computer reads as English
            AppStore.ChangeObject(F("community_preferences.json"), prefs => prefs["ui_language"] = lang);          // S6.77 (Q1 A #5)
            ApplyLanguage?.Invoke(lang);
        }
        var ev = new JsonObject();
        foreach (var (k, v) in values)
            if (k.StartsWith("translate.", StringComparison.Ordinal)) ev[k["translate.".Length..]] = v?.DeepClone();
        if (ev.Count == 0) return;
        if (ev["kind"] is JsonValue kv && kv.GetValueKind() == JsonValueKind.String && (string)kv! == "local"
            && !IsLocalUrl(ev.ContainsKey("url") ? ev["url"] : JsonValue.Create("")))
        {
            ev.Remove("kind");
            ev.Remove("url");
        }
        AppStore.ChangeObject(F("translate_engine.json"), engine =>          // S6.77 (Q1 A #5)
        {
            foreach (var (k, v) in ev) engine[k] = v?.DeepClone();
            engine["uploaded"] = false;
        });
    }

    /// <summary>translate_core.check_local_url: http(s) and a host in 127.0.0.1 / localhost / ::1.</summary>
    public static bool IsLocalUrl(JsonNode? url)
    {
        string s = (url is JsonValue v && v.GetValueKind() == JsonValueKind.String ? (string)v! : url?.ToJsonString() ?? "None").Trim();
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return false;
        return LocalHosts.Contains(u.Host.Trim('[', ']').ToLowerInvariant());
    }

    // ------------------------------------------------------------------ payload
    public static JsonObject EmptyPayload() => new()
    {
        ["schema"] = Schema, ["updated"] = 0, ["devices"] = new JsonObject(),
        ["settings"] = new JsonObject { ["updated"] = 0, ["values"] = new JsonObject() },
        ["history"] = new JsonObject { ["items"] = new JsonArray() },
    };

    /// <summary>build_local.</summary>
    public JsonObject BuildLocal(SyncSettings settings, History? history, UsageStats? stats, double? settingsUpdated, double now)
    {
        history?.Reload();
        stats?.Reload();
        var p = EmptyPayload();
        p["updated"] = Num(now);
        if (settings.Category("settings"))
            p["settings"] = new JsonObject { ["updated"] = Num(settingsUpdated ?? now), ["values"] = ReadLocalSettings() };
        if (settings.Category("statistics") && stats is not null && stats.Enabled)
            ((JsonObject)p["devices"]!)[settings.DeviceId] = new JsonObject
            {
                ["name"] = DeviceName, ["updated"] = Num(now), ["counters"] = stats.RawCounters(),
            };
        if (settings.Category("history") && history is not null)
            p["history"] = new JsonObject { ["items"] = history.RawItems() };
        return p;
    }

    /// <summary>validate: an object whose schema is dsp.sync/1, otherwise BAD_REMOTE.</summary>
    public static JsonObject Validate(JsonNode? payload)
    {
        if (payload is not JsonObject o || !(o["schema"] is JsonValue s && s.GetValueKind() == JsonValueKind.String && (string)s! == Schema))
            throw new SyncError("BAD_REMOTE", payload is JsonObject ob ? (ob["schema"] is null ? "None" : AppStore.Str(ob["schema"])) : payload?.GetValueKind().ToString() ?? "None");
        return o;
    }

    /// <summary>merge (pure): settings - newer wins (equal: this computer); devices - per device, newer wins;
    /// history - union by id, newer record wins, newest first, at most 500.</summary>
    public static JsonObject Merge(JsonObject? remote, JsonObject local)
    {
        var o = EmptyPayload();
        remote ??= EmptyPayload();
        o["updated"] = Num(Math.Max(Float(remote["updated"]), Float(local["updated"])));
        var rs = remote["settings"] as JsonObject ?? [];
        var ls = local["settings"] as JsonObject ?? [];
        var chosen = Float(ls["updated"]) >= Float(rs["updated"]) && AppStore.Truthy(ls["values"], false) ? ls : rs;
        if (!AppStore.Truthy(chosen["values"], false)) chosen = AppStore.Truthy(rs["values"], false) ? rs : ls;
        o["settings"] = chosen.DeepClone();

        var devices = remote["devices"] is JsonObject rd ? (JsonObject)rd.DeepClone() : [];
        if (local["devices"] is JsonObject ld)
            foreach (var (dev, d) in ld)
                if (Float(d?["updated"]) >= Float(devices[dev]?["updated"])) devices[dev] = d?.DeepClone();
        o["devices"] = devices;

        var order = new List<string>();
        var items = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var src in new[] { remote, local })
            if (src["history"]?["items"] is JsonArray arr)
                foreach (var n in arr)
                {
                    if (n is not JsonObject i || !AppStore.Truthy(i["id"], false)) continue;
                    string id = AppStore.Str(i["id"]);
                    if (!items.TryGetValue(id, out var have)) { order.Add(id); items[id] = i; }
                    else if (Float(i["recorded_at"]) > Float(have["recorded_at"])) items[id] = i;
                }
        var sorted = order.Select(id => items[id]).OrderBy(i => -Float(i["recorded_at"])).Take(AppStore.MaxHistory);
        o["history"] = new JsonObject { ["items"] = new JsonArray(sorted.Select(i => (JsonNode?)i.DeepClone()).ToArray()) };
        return o;
    }

    /// <summary>apply_merged: brings the merged result back into this computer; returns what changed.</summary>
    public IReadOnlyList<string> ApplyMerged(JsonObject merged, SyncSettings settings, History? history, UsageStats? stats, double localSettingsUpdated)
    {
        var changed = new List<string>();
        if (settings.Category("settings") && merged["settings"] is JsonObject s && s["values"] is JsonObject values
            && values.Count > 0 && Float(s["updated"]) > localSettingsUpdated && !PyEquals(values, ReadLocalSettings()))
        {
            ApplyLocalSettings(values);
            changed.Add("settings");
        }
        if (settings.Category("history") && history is not null)
        {
            history.Reload();
            if (history.Enabled)
            {
                int before = history.Items.Count;
                history.Merge(merged["history"]?["items"] as JsonArray ?? []);
                if (history.Items.Count != before) changed.Add("history");
            }
        }
        if (settings.Category("statistics") && stats is not null)
        {
            var others = new JsonObject();
            if (merged["devices"] is JsonObject devs)
                foreach (var (k, v) in devs)
                    if (k != settings.DeviceId) others[k] = v?.DeepClone();
            stats.SetOtherDevices(others);
        }
        return changed;
    }

    /// <summary>sync_once: read the remote, merge with this computer, write it back, apply. The settings file
    /// records last_sync (and clears last_error). codex677 #5: <paramref name="statusOnly"/> (Leaf's own sync in the background): only those two
    /// are written, over what the file has now, so that a change made during the sync is not written over; without it the whole object (as Tk).</summary>
    public SyncReport SyncOnce(ISyncProvider provider, SyncSettings settings, History? history, UsageStats? stats, double? now = null, bool statusOnly = false)
    {
        double t = now ?? AppStore.UnixNow();
        double localUpdated = settings.LastSync;
        var local = BuildLocal(settings, history, stats, SettingsMtime(), t);
        var remote = provider.Read();
        var merged = Merge(remote, local);
        provider.Write(merged);
        var ls = local["settings"] as JsonObject;
        double lu = ls is not null && ls.ContainsKey("updated") ? Float(ls["updated"]) : localUpdated;
        var changed = ApplyMerged(merged, settings, history, stats, lu);
        settings.LastSync = t;
        settings.LastError = "";
        if (statusOnly) settings.SaveStatus();
        else settings.Save();
        return new SyncReport(changed, (merged["devices"] as JsonObject)?.Count ?? 0,
            (merged["history"]?["items"] as JsonArray)?.Count ?? 0, remote is not null);
    }

    /// <summary>_settings_mtime: the newest of community_preferences.json and translate_engine.json (and Leaf's
    /// <see cref="ExtraSettingsFiles"/>), 0 when none exists.</summary>
    public double SettingsMtime()
    {
        double best = 0;
        bool any = false;
        foreach (string p in new[] { F("community_preferences.json"), F("translate_engine.json") }.Concat(ExtraSettingsFiles))
        {
            try
            {
                if (!File.Exists(p)) continue;
                double t = AppStore.ToUnix(File.GetLastWriteTimeUtc(p));
                best = any ? Math.Max(best, t) : t;
                any = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return best;
    }

    /// <summary>guess_google_drive_folders: the usual places of Google Drive for desktop (read only).</summary>
    public static IReadOnlyList<string> GuessGoogleDriveFolders(Func<string, bool>? isDir = null)
    {
        isDir ??= Directory.Exists;
        string home = System.Environment.GetEnvironmentVariable("USERPROFILE") is { Length: > 0 } h ? h : System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        var c = new List<string> { Path.Combine(home, "Google Drive"), Path.Combine(home, "My Drive"), Path.Combine(home, "我的雲端硬碟") };
        foreach (char letter in "GHIJKLMNOPQRSTUVWXYZ")
        {
            c.Add(letter + @":\My Drive");
            c.Add(letter + @":\我的雲端硬碟");
        }
        var o = new List<string>();
        foreach (string p in c)
        {
            try { if (isDir(p)) o.Add(p); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return o;
    }

    // ------------------------------------------------------------------ Python helpers
    /// <summary>Python's float(x) of a JSON value (number, bool, numeric text); a missing value is 0. Other values
    /// make the Tk version stop with an error; here they are a BAD_REMOTE.</summary>
    public static double Float(JsonNode? n)
    {
        if (n is null) return 0;
        if (n is JsonValue v)
        {
            switch (v.GetValueKind())
            {
                case JsonValueKind.Number:
                case JsonValueKind.True:
                case JsonValueKind.False:
                    return AppStore.Num(v);
                case JsonValueKind.String:
                    string s = ((string)v!).Trim().Replace("_", "", StringComparison.Ordinal);
                    if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
                    if (s.Equals("inf", StringComparison.OrdinalIgnoreCase) || s.Equals("infinity", StringComparison.OrdinalIgnoreCase)) return double.PositiveInfinity;
                    if (s.Equals("-inf", StringComparison.OrdinalIgnoreCase) || s.Equals("-infinity", StringComparison.OrdinalIgnoreCase)) return double.NegativeInfinity;
                    break;
            }
        }
        throw new SyncError("BAD_REMOTE", "not a number: " + n.ToJsonString());
    }

    /// <summary>A number as Python writes it: whole floats keep ".0" (they came from time.time()).</summary>
    internal static JsonNode Num(double v) => AppStore.NumberNode(v, asFloat: true);

    /// <summary>Python's == on JSON values (dict order does not matter; 1 == 1.0 == True).</summary>
    public static bool PyEquals(JsonNode? a, JsonNode? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a is JsonObject oa)
        {
            if (b is not JsonObject ob || oa.Count != ob.Count) return false;
            foreach (var (k, v) in oa)
                if (!ob.TryGetPropertyValue(k, out var w) || !PyEquals(v, w)) return false;
            return true;
        }
        if (a is JsonArray aa)
        {
            if (b is not JsonArray ab || aa.Count != ab.Count) return false;
            for (int i = 0; i < aa.Count; i++)
                if (!PyEquals(aa[i], ab[i])) return false;
            return true;
        }
        if (b is not JsonValue vb || a is not JsonValue va) return false;
        if (AppStore.IsNumber(va) && AppStore.IsNumber(vb)) return AppStore.Num(va) == AppStore.Num(vb);
        if (va.GetValueKind() == JsonValueKind.String && vb.GetValueKind() == JsonValueKind.String) return (string)va! == (string)vb!;
        return va.GetValueKind() == vb.GetValueKind();
    }

    /// <summary>json.dumps(x, ensure_ascii=False, indent=1) is how Tk writes the sync file; Leaf writes indented
    /// UTF-8 JSON, which both read.</summary>
    internal static readonly JsonSerializerOptions FileJson = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // ------------------------------------------------------------------ S6.83r (S4 A): the first sync after 訪客模式
    /// <summary>What is on the other side before the first sync: history items, other computers, whether it holds settings (and when they
    /// changed); and this computer's history items. <see cref="HasData"/> false: nothing to choose between (the first sync just merges).</summary>
    public SyncPeek Peek(ISyncProvider provider, SyncSettings settings, History? history)
    {
        var remote = provider.Read();
        history?.Reload();
        int localItems = history?.Items.Count ?? 0;
        if (remote is null) return new SyncPeek(false, 0, 0, 0, localItems);
        int items = (remote["history"]?["items"] as JsonArray)?.Count ?? 0;
        int others = (remote["devices"] as JsonObject)?.Count(d => d.Key != settings.DeviceId) ?? 0;
        double updated = remote["settings"] is JsonObject rs && AppStore.Truthy(rs["values"], false) ? Float(rs["updated"]) : 0;
        return new SyncPeek(items > 0 || others > 0 || updated > 0, items, others, updated, localItems);
    }

    /// <summary>The first sync after 訪客模式, the way the person chose. <see cref="SyncStart.Merge"/>: <see cref="SyncOnce"/>.
    /// <see cref="SyncStart.Cloud"/>: this computer's settings files and history are first copied to <paramref name="backup"/>, then the
    /// history is emptied and the other side's settings and history are taken. <see cref="SyncStart.This"/>: what the other side has is first
    /// saved to <paramref name="backup"/> (cloud-before.json), then written over with this computer's only. Nothing is deleted without its copy.</summary>
    public SyncReport SyncFirst(ISyncProvider provider, SyncSettings settings, History? history, UsageStats? stats, SyncStart how, string backup, double? now = null)
    {
        if (how == SyncStart.Merge) return SyncOnce(provider, settings, history, stats, now, statusOnly: true);
        double t = now ?? AppStore.UnixNow();
        var remote = provider.Read();
        Directory.CreateDirectory(backup);
        IReadOnlyList<string> changed = [];
        JsonObject merged;
        if (how == SyncStart.This)
        {
            if (remote is not null) File.WriteAllText(Path.Combine(backup, "cloud-before.json"), remote.ToJsonString(FileJson));
            var local = BuildLocal(settings, history, stats, SettingsMtime(), t);
            merged = Merge(null, local);
            provider.Write(merged);
        }
        else
        {
            foreach (string f in new[] { F("community_preferences.json"), F("translate_engine.json") }.Concat(ExtraSettingsFiles).Append(history?.FilePath ?? ""))
                if (f.Length > 0 && File.Exists(f)) File.Copy(f, Path.Combine(backup, Path.GetFileName(f)), overwrite: true);
            if (settings.Category("history") && history is not null) history.Clear();
            var local = BuildLocal(settings, history, stats, SettingsMtime(), t);
            if (local["settings"] is JsonObject ls && remote?["settings"] is JsonObject rs && AppStore.Truthy(rs["values"], false)) ls["updated"] = Num(0);          // the other side's win
            merged = Merge(remote, local);
            provider.Write(merged);
            changed = ApplyMerged(merged, settings, history, stats, -1);
        }
        settings.LastSync = t;
        settings.LastError = "";
        settings.SaveStatus();
        return new SyncReport(changed, (merged["devices"] as JsonObject)?.Count ?? 0, (merged["history"]?["items"] as JsonArray)?.Count ?? 0, remote is not null);
    }
}

/// <summary>sync_core.FolderProvider: one file, DuplexScanPDF_sync.json, in a folder another program keeps in sync
/// (Google Drive for desktop, OneDrive, a USB stick). Written as ".tmp" first, then replacing the file.</summary>
public sealed class FolderProvider(string folder) : ISyncProvider, ISyncFiles
{
    // ------------------------------------------------------------------ S6.83s: the notes, in a folder next to the sync file
    public const string NotesFolder = "LeafStudio_notes";
    public string NotesPath => Path.Combine(Folder, NotesFolder);

    private string Named(string name) => Path.Combine(NotesPath, Path.GetFileName(name));

    public byte[]? Get(string name)
    {
        if (!Directory.Exists(Folder)) throw new SyncError("FOLDER_MISSING", Folder);
        try { return File.Exists(Named(name)) ? File.ReadAllBytes(Named(name)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new SyncError("FOLDER_MISSING", e.Message); }
    }

    public void Put(string name, byte[] data)
    {
        if (!Directory.Exists(Folder)) throw new SyncError("FOLDER_MISSING", Folder);
        try
        {
            Directory.CreateDirectory(NotesPath);
            string tmp = Named(name) + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, Named(name), overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new SyncError("FOLDER_MISSING", e.Message); }
    }

    public void Remove(string name)
    {
        try { File.Delete(Named(name)); }
        catch (DirectoryNotFoundException) { }
    }

    public void RemoveAll()
    {
        if (Directory.Exists(NotesPath)) Directory.Delete(NotesPath, recursive: true);
    }

    public string Name => "folder";
    public string Folder { get; } = folder;
    public string FilePath => Path.Combine(Folder, SyncCore.SyncFile);

    public JsonObject? Read()
    {
        if (!Directory.Exists(Folder)) throw new SyncError("FOLDER_MISSING", Folder);
        if (!File.Exists(FilePath)) return null;
        JsonNode? n;
        try { n = JsonNode.Parse(File.ReadAllText(FilePath, Encoding.UTF8)); }
        catch (JsonException e) { throw new SyncError("BAD_REMOTE", e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new SyncError("FOLDER_MISSING", e.Message); }
        return SyncCore.Validate(n);
    }

    public void Write(JsonObject payload)
    {
        if (!Directory.Exists(Folder)) throw new SyncError("FOLDER_MISSING", Folder);
        string tmp = FilePath + ".tmp";
        try
        {
            File.WriteAllText(tmp, payload.ToJsonString(SyncCore.FileJson), new UTF8Encoding(false));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new SyncError("FOLDER_MISSING", e.Message); }
    }

    public void DeleteRemote()
    {
        try { File.Delete(FilePath); }
        catch (DirectoryNotFoundException) { }
    }
}
