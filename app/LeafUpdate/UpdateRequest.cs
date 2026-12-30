using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Update;

/// <summary>S6.83q: what Leaf asks LeafUpdate.exe to do (a JSON file in Leaf's updates folder): install a downloaded version, or go
/// back to the previous one. The texts are in the language Leaf shows (LeafUpdate has none of its own).</summary>
public sealed record UpdateRequest
{
    public const string InstallMode = "install", RollbackMode = "rollback";

    public required string Mode { get; init; }
    /// <summary>The program folder (where Leaf Studio.exe is).</summary>
    public required string App { get; init; }
    /// <summary>Leaf's updates folder: result.json, health.json, the check's answer.</summary>
    public required string State { get; init; }
    public string? Package { get; init; }
    public string? Version { get; init; }
    public string? File { get; init; }
    public long Size { get; init; }
    public string? Sha256 { get; init; }
    public string? Signature { get; init; }
    public bool DataChange { get; init; }
    public string? PublicKey { get; init; }
    /// <summary>Leaf's process: waited for until it has ended.</summary>
    public int WaitPid { get; init; }
    /// <summary>Start Leaf again when done (立即安裝, 回到上一版; Q8 A: not 關閉後安裝).</summary>
    public bool Restart { get; init; }
    /// <summary>Going back because the new version did not start (U6 A, Q9 A).</summary>
    public bool Auto { get; init; }
    public IReadOnlyDictionary<string, string> Texts { get; init; } = new Dictionary<string, string>();

    /// <summary>V1.0.1 (U7 A): the window is laid out right to left (Leaf's language is; texts["dir"] = "rtl").</summary>
    public bool Rtl => Texts.TryGetValue("dir", out var dir) && dir == "rtl";

    /// <summary>Texts: working, holders ({0}: the programs), done ({0}: the version), back ({0}), failed ({0}: why), why.* (the reasons);
    /// V1.0.1 (U7 A): title, step.* (the window's steps), kept ({0}: the version it stays at), dir.</summary>
    public string Text(string key, params object[] args)
    {
        string text = Texts.TryGetValue(key, out var t) ? t : Fallback(key);
        return args.Length == 0 ? text : string.Format(CultureInfo.CurrentCulture, text, args);
    }

    private static string Fallback(string key) => key switch
    {
        "working" => "正在更新 Leaf Studio… / Updating Leaf Studio…",
        "holders" => "這些程式還在用 Leaf Studio 的檔案：\n{0}\n\nThese programs still use Leaf Studio's files.",
        "done" => "已更新到 {0}。/ Updated to {0}.",
        "back" => "已回到 {0}。/ Back to {0}.",
        "failed" => "更新沒有完成：{0} / The update did not finish: {0}",
        "cancelled" => "沒有更新。/ Not updated.",
        "title" => "Leaf Studio 更新 / Update",
        "step.check" => "確認更新包 / Check the package",
        "step.wait" => "等 Leaf 關閉 / Wait for Leaf to close",
        "step.backup" => "備份上一版 / Keep the previous version",
        "step.swap" => "換檔案 / Replace the files",
        "step.restart" => "重新開啟 / Start again",
        "step.finish" => "完成 / Finish",
        "step.back" => "換回上一版 / Put the previous version back",
        "kept" => "更新沒有完成，還是原本的版本 {0}。/ The update did not finish; you still have {0}.",
        _ => key,
    };

    public string ToJson() => new JsonObject
    {
        ["mode"] = Mode, ["app"] = App, ["state"] = State, ["package"] = Package, ["version"] = Version, ["file"] = File, ["size"] = Size,
        ["sha256"] = Sha256, ["signature"] = Signature, ["dataChange"] = DataChange, ["publicKey"] = PublicKey, ["waitPid"] = WaitPid,
        ["restart"] = Restart, ["auto"] = Auto, ["texts"] = new JsonObject(Texts.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    public static UpdateRequest? Parse(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o) return null;
            string? S(string n) => o[n]?.GetValue<string>();
            var texts = new Dictionary<string, string>();
            if (o["texts"] is JsonObject t)
                foreach (var kv in t)
                    if (kv.Value?.GetValue<string>() is { } v) texts[kv.Key] = v;
            string mode = S("mode") ?? "", app = S("app") ?? "", state = S("state") ?? "";
            if (mode is not (InstallMode or RollbackMode) || app.Length == 0 || state.Length == 0) return null;
            return new UpdateRequest
            {
                Mode = mode, App = app, State = state, Package = S("package"), Version = S("version"), File = S("file"), Size = o["size"]?.GetValue<long>() ?? 0,
                Sha256 = S("sha256"), Signature = S("signature"), DataChange = o["dataChange"]?.GetValue<bool>() == true, PublicKey = S("publicKey"),
                WaitPid = o["waitPid"]?.GetValue<int>() ?? 0, Restart = o["restart"]?.GetValue<bool>() == true, Auto = o["auto"]?.GetValue<bool>() == true, Texts = texts,
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return null; }
    }
}

/// <summary>What LeafUpdate did (result.json in the updates folder); Leaf says it once at its next start and deletes it.</summary>
public sealed record UpdateResult(string Kind, string? Version, string? From, string? Reason, bool Auto)
{
    public const string Installed = "installed", Failed = "failed", RolledBack = "rolledback", Cancelled = "cancelled";
    public const string FileName = "result.json";

    public void Write(string state)
    {
        Directory.CreateDirectory(state);
        string file = Path.Combine(state, FileName), temp = file + ".tmp";
        System.IO.File.WriteAllText(temp, new JsonObject { ["kind"] = Kind, ["version"] = Version, ["from"] = From, ["reason"] = Reason, ["auto"] = Auto }.ToJsonString());
        System.IO.File.Move(temp, file, overwrite: true);
    }

    /// <summary>Reads it and deletes it (said once), or null.</summary>
    public static UpdateResult? Take(string state)
    {
        string file = Path.Combine(state, FileName);
        try
        {
            if (!System.IO.File.Exists(file)) return null;
            string text = System.IO.File.ReadAllText(file);
            System.IO.File.Delete(file);
            if (JsonNode.Parse(text) is not JsonObject o || o["kind"]?.GetValue<string>() is not { } kind) return null;
            return new UpdateResult(kind, o["version"]?.GetValue<string>(), o["from"]?.GetValue<string>(), o["reason"]?.GetValue<string>(), o["auto"]?.GetValue<bool>() == true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }
}

/// <summary>S6.83q (Q9 A, second check): a version just installed is watched. A start that neither reached 60 s with the main window
/// nor ended normally counts; after two of them in a row, the next start goes back to the previous version. health.json in the
/// updates folder; nothing else is read or written.</summary>
public static class UpdateHealth
{
    public const string FileName = "health.json";
    public const int CrashesBeforeBack = 2;

    public enum Start { Nothing, Watching, GoBack }

    public static void Watch(string state, string version) => Write(state, version, 0, false);

    public static Start OnStart(string state, string version)
    {
        if (Read(state) is not { } h) return Start.Nothing;
        if (!AppFolder.SameVersion(h.Watch, version))
        {
            Clear(state);
            return Start.Nothing;
        }
        int crashes = h.Running ? h.Crashes + 1 : h.Crashes;
        if (crashes >= CrashesBeforeBack)
        {
            Write(state, h.Watch, crashes, false);
            return Start.GoBack;
        }
        Write(state, h.Watch, crashes, true);
        return Start.Watching;
    }

    /// <summary>60 s with the main window: it works; no longer watched.</summary>
    public static void Healthy(string state, string version)
    {
        if (Read(state) is { } h && AppFolder.SameVersion(h.Watch, version)) Clear(state);
    }

    /// <summary>Closed normally: this start does not count.</summary>
    public static void Ended(string state, string version)
    {
        if (Read(state) is { } h && AppFolder.SameVersion(h.Watch, version)) Write(state, h.Watch, h.Crashes, false);
    }

    public static void Clear(string state)
    {
        try { System.IO.File.Delete(Path.Combine(state, FileName)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static (string Watch, int Crashes, bool Running)? Read(string state)
    {
        try
        {
            string file = Path.Combine(state, FileName);
            if (!System.IO.File.Exists(file) || JsonNode.Parse(System.IO.File.ReadAllText(file)) is not JsonObject o || o["watch"]?.GetValue<string>() is not { } w) return null;
            return (w, o["crashes"]?.GetValue<int>() ?? 0, o["running"]?.GetValue<bool>() == true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    private static void Write(string state, string version, int crashes, bool running)
    {
        try
        {
            Directory.CreateDirectory(state);
            string file = Path.Combine(state, FileName), temp = file + ".tmp";
            System.IO.File.WriteAllText(temp, new JsonObject { ["watch"] = version, ["crashes"] = crashes, ["running"] = running }.ToJsonString());
            System.IO.File.Move(temp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>Held by LeafUpdate.exe while it works; a Leaf that starts meanwhile waits (spec 5).</summary>
public static class UpdateLock
{
    public const string Name = @"Local\LeafStudio.Update";

    /// <summary>LeafUpdate is working now.</summary>
    public static bool Held()
    {
        if (!Mutex.TryOpenExisting(Name, out var m)) return false;
        using (m)
        {
            try
            {
                if (!m.WaitOne(0)) return true;
                m.ReleaseMutex();
                return false;
            }
            catch (AbandonedMutexException)
            {
                m.ReleaseMutex();
                return false;
            }
        }
    }
}
