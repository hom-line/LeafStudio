using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Shell.UI.Components;

// S4.13b (spec 2.2, D175 A): the components card in 設定, the C# version of components/* and components_ui. Contract
// written by Claude; bodies are the implementer's (D181 A). Checked by Shell.Tests T115 against
// tools/s413b_reference.py. There is no PDF Studio row (D152). Nothing here downloads, connects to a network or
// decides that a component passes: each row shows only what that component can prove.

/// <summary>components.status.ComponentStatus. <see cref="Level"/> is the component's own code; <see cref="Light"/>
/// is "ok" (proved usable), "partial" (found, not proven) or "off" (missing / not set up). <see cref="Reason"/> and
/// <see cref="NextStep"/> are the Tk version's Chinese texts (the screen shows ShellText "component.*" instead);
/// <see cref="Details"/> are paths and facts shown under the row (never a secret).</summary>
public sealed record ComponentStatus(string Key, string Name, string Level, string Light, string Version, string Fingerprint,
    string Reason, string NextStep, IReadOnlyList<string> Details)
{
    public bool Ok => Light == "ok";
    /// <summary>components.status.short_fingerprint: the first 8 characters.</summary>
    public string ShortFingerprint => Fingerprint.Length > 8 ? Fingerprint[..8] : Fingerprint;
}

/// <summary>What a row offers (components_ui._components_actions, without PDF Studio): engine test; algo test;
/// ocr set (choose tesseract.exe) and test; glyphsense set and test; test_notes set, test (re-read) and clear; sync set
/// (S4.15: opens 帳號與同步).</summary>
public sealed record ComponentActions(bool Set, bool Test, bool Clear);

/// <summary>Everything the components read, replaceable by tests. Every process start goes through
/// <see cref="RunProcess"/> so a test can count them (the cheap checks must start none).</summary>
public sealed class ComponentEnvironment
{
    /// <summary>%APPDATA%\DuplexScanPDF (the Tk version's data folder: settings_v0_6.json, test_notes_bridge.json,
    /// sync_settings.json, google_oauth_client.json).</summary>
    public required string DataDir { get; init; }

    /// <summary>(Worker path, lock path) as ShellServices.DefaultEngineStatus finds them; null when not found.</summary>
    public Func<(string Worker, string Lock)?> LocateEngine { get; init; } = () => null;

    /// <summary>The last engine check result this process already has (EngineLock.Check from an earlier read), or
    /// null; the cheap check never computes it.</summary>
    public Func<EngineCheck?> LastEngineCheck { get; init; } = () => null;

    /// <summary>Whether the shared engine Worker is running and passed its handshake.</summary>
    public Func<bool> EngineHealthy { get; init; } = () => false;

    /// <summary>The full engine test after the file check passed: starts (or reuses) the Worker and pings it;
    /// null on success, else the engine's error code and detail.</summary>
    public Func<string?> EngineHandshake { get; init; } = () => "ENGINE_UNAVAILABLE";

    /// <summary>The Python service's state as ShellViewModel shows it: (code, detail). Codes ALGO_RUNNING,
    /// ALGO_STARTING, ALGO_NOT_INSTALLED, ALGO_FAILED.</summary>
    public Func<(string Code, string Detail)> AlgoState { get; init; } = () => ("ALGO_STARTING", "");
    internal Func<string> AlgoVersion { get; init; } = () => "";

    /// <summary>The Python service test: one ping; null on success (ms in <c>Detail</c>), else the problem.</summary>
    public Func<string?> AlgoPing { get; init; } = () => "ALGO_UNAVAILABLE";

    /// <summary>Environment variables (TESSERACT_CMD, DUPLEX_TESSERACT_EXE, ProgramFiles…) and PATH lookup.</summary>
    public Func<string, string?> Env { get; init; } = Environment.GetEnvironmentVariable;
    public Func<string, string?> Which { get; init; } = _ => null;
    public bool Windows { get; init; } = OperatingSystem.IsWindows();

    /// <summary>glyphsense_data\author_templates_gs01.json next to the program (null = not shipped).</summary>
    public string? GlyphBankPath { get; init; }

    /// <summary>google_sync.bundled_client_paths in order (DSP_GOOGLE_CLIENT, DataDir\google_oauth_client.json, the
    /// program folder and its assets): only checked for a usable "installed" client, never shown.</summary>
    public IReadOnlyList<string> GoogleClientPaths { get; init; } = [];

    /// <summary>Starts a program (no shell, no window) and returns (exit code, standard output + error); throws on
    /// time-out or start failure. The only way the components run anything.</summary>
    public required Func<string, IReadOnlyList<string>, TimeSpan, (int Exit, string Output)> RunProcess { get; init; }
}

/// <summary>components.collect_cheap / each module's cheap() and full(), for the six Leaf rows.</summary>
public sealed class ComponentCenter(ComponentEnvironment env)
{
    /// <summary>The rows in screen order (no "pdfstudio").</summary>
    public static readonly IReadOnlyList<string> Keys = ["engine", "algo", "ocr", "glyphsense", "test_notes", "sync"];

    /// <summary>components/glyphsense.VERSION.</summary>
    public const string GlyphSenseVersion = "GS-0.7";

    /// <summary>glyphsense_authorbank_gs01.BANK_SCHEMA.</summary>
    public const string GlyphBankSchema = "duplexscanpdf.glyphsense.author-bank.gs01";

    /// <summary>The Chinese names (components/*.NAME; the engine and algo rows are Leaf's).</summary>
    public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["engine"] = "Leaf Studio 引擎", ["algo"] = "內建演算法", ["ocr"] = "OCR（Tesseract）",
        ["glyphsense"] = "GlyphSense", ["test_notes"] = "test_notes", ["sync"] = "同步（資料夾／Google）",
    };

    /// <summary>The Tk reasons by key then level (components/*.REASON(S), engine_component.message_zh for the engine's
    /// failure codes, notes_bridge.MESSAGES_ZH for test_notes' detection codes), filled by the implementer from the
    /// Tk modules; T115 compares them with tools/s413b_reference.py.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Reasons { get; } =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
    {
        ["ocr"] = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["NOT_FOUND"] = "找不到 tesseract.exe",
            ["TESSERACT_FOUND"] = "已找到 Tesseract（語言資料尚未檢查）",
            ["TESSERACT_READY"] = "Tesseract 可以執行，已讀到語言資料",
            ["LANGUAGES_MISSING"] = "Tesseract 可以執行，但缺少繁體中文 chi_tra",
            ["TESSERACT_FAILED"] = "Tesseract 無法執行或讀不到語言資料",
        },
        ["glyphsense"] = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BANK_MISSING"] = "找不到作者手寫模板檔；GlyphSense 改用 V7.9.10 內建模板",
            ["BANK_FOUND"] = "作者手寫模板檔存在（尚未載入）",
            ["BANK_READY"] = "作者手寫模板檔格式正確，可以載入",
            ["BANK_INVALID"] = "作者手寫模板檔無法載入；GlyphSense 改用 V7.9.10 內建模板",
        },
        ["test_notes"] = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["NO_CAPABILITIES"] = "已偵測到 test_notes，但沒有能力檔（bridge.capabilities.json）；交給筆記會使用剪貼簿流程",
            ["INCOMPATIBLE"] = "test_notes 的能力檔格式不符（需要 dsp.capabilities/1）",
            ["CAPABILITIES_DECLARED"] = "test_notes 已宣告交接能力",
        }.Concat(NotesBridge.Messages).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
        ["sync"] = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["OFF"] = "同步未開啟（預設）",
            ["FOLDER_SET"] = "已設定同步資料夾",
            ["FOLDER_MISSING"] = "設定的同步資料夾不存在",
            ["GOOGLE_SET"] = "已連結 Google 帳號",
            ["GOOGLE_CLIENT_MISSING"] = "已選 Google 同步，但缺少 Google 用戶端設定檔",
            ["LAST_SYNC_FAILED"] = "上次同步失敗",
        },
        ["engine"] = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ENGINE_FILES_FOUND"] = "找到引擎，尚未核對（第一次讀 PDF 時核對，或按「測試」）。",
            ["ENGINE_HEALTHY"] = "引擎已核對並通過唯讀連線測試。",
            ["ENGINE_NOT_FOUND"] = "找不到 DuplexScanPDF 引擎（DspEngine.Worker.exe）。",
            ["ENGINE_FILES_MISSING"] = "引擎資料夾缺少必要檔案，或多了不明的程式檔，為安全起見不啟動。",
            ["ENGINE_HASH_MISMATCH"] = "引擎檔案和核准清單不符（可能損毀或被改動），為安全起見不啟動。",
            ["ENGINE_PDFIUM_NOT_REVIEWED"] = "引擎的 pdfium.dll 不在已審查的清單內，為安全起見不啟動。",
            ["ENGINE_INCOMPATIBLE"] = "這個引擎版本和 DuplexScanPDF 不相容（協定或建置方式不同），不啟動。",
            ["ENGINE_VERIFIED"] = "引擎檔案已核對。",
            ["WORKER_START_FAILED"] = "引擎無法啟動。",
            ["WORKER_CRASHED"] = "引擎意外結束。",
            ["WORKER_TIMEOUT"] = "引擎沒有在時限內回應，已強制結束。",
            ["WORKER_JOB_LIMITS_UNAVAILABLE"] = "無法建立 Windows 資源限制（Job Object），為安全起見不啟動引擎。",
            ["IPC_ID_VERSION_MISMATCH"] = "引擎回應的協定版本或序號不符。",
        },
    };

    /// <summary>The Tk next steps by key then level (components/*.NEXT), as <see cref="Reasons"/>.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> NextSteps { get; } =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal)
    {
        ["ocr"] = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["NOT_FOUND"] = "安裝 Tesseract，或按「設定」指定 tesseract.exe",
            ["TESSERACT_FOUND"] = "按「測試」檢查語言資料",
            ["LANGUAGES_MISSING"] = "用 Tesseract 安裝程式補上 chi_tra",
            ["TESSERACT_FAILED"] = "重新安裝 Tesseract，或指定另一個 tesseract.exe",
            ["TESSERACT_READY"] = "",
        },
        ["glyphsense"] = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BANK_MISSING"] = "重新解壓完整的程式資料夾（glyphsense_data）",
            ["BANK_FOUND"] = "按「測試」檢查模板檔",
            ["BANK_INVALID"] = "重新解壓完整的程式資料夾（glyphsense_data）",
            ["BANK_READY"] = "",
        },
        ["test_notes"] = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["NOT_CONFIGURED"] = "按「設定」選擇 test_notes.exe",
            ["NOT_FOUND"] = "重新選擇 test_notes.exe 的位置",
            ["WRONG_NAME"] = "選擇名為 test_notes.exe 的檔案",
            ["INCOMPLETE_BUILD"] = "使用完整的 test_notes Release 資料夾",
            ["NO_CAPABILITIES"] = "等 test_notes R5-K（會附能力檔）；目前仍可用剪貼簿流程",
            ["INCOMPATIBLE"] = "更新 test_notes，或回報這個能力檔",
            ["CAPABILITIES_DECLARED"] = "",
        },
        ["sync"] = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["OFF"] = "需要時從「帳號 ▾」開啟",
            ["FOLDER_MISSING"] = "從「帳號 ▾」重新選擇同步資料夾",
            ["GOOGLE_CLIENT_MISSING"] = "從「帳號 ▾」安裝 Google 用戶端設定檔",
            ["LAST_SYNC_FAILED"] = "從「帳號 ▾」再同步一次，或看錯誤原因",
            ["FOLDER_SET"] = "",
            ["GOOGLE_SET"] = "",
        },
        ["engine"] = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ENGINE_NOT_FOUND"] = "用 tools\\install_engine.py 安裝引擎",
            ["ENGINE_FILES_MISSING"] = "重新安裝引擎（檔案不完整，或多了不明的程式檔）",
            ["ENGINE_HASH_MISMATCH"] = "重新安裝引擎（檔案損毀或被改動）",
            ["ENGINE_PDFIUM_NOT_REVIEWED"] = "使用已審查的引擎建置",
            ["ENGINE_INCOMPATIBLE"] = "安裝和這個版本相容的引擎",
            ["ENGINE_VERIFIED"] = "按「測試」做唯讀連線測試",
            ["ENGINE_FILES_FOUND"] = "按「測試」核對檔案並做唯讀連線測試",
            ["ENGINE_HEALTHY"] = "",
        },
    };

    private static readonly IReadOnlyDictionary<string, string> SyncErrors = new Dictionary<string, string>(StringComparer.Ordinal)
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

    public ComponentEnvironment Environment { get; } = env;

    // S4.14b (D187 A, D190 A): glyphsense's 設定 opens the handwriting board (its memory switch and clear).
    public static ComponentActions Actions(string key) => new(key is "ocr" or "test_notes" or "glyphsense" or "sync",
        key is "engine" or "algo" or "ocr" or "glyphsense" or "test_notes", key == "test_notes");

    /// <summary>The quick check of one row (safe on the UI thread): no process started, no file hashed except a
    /// small one already cached by size and time (components.status.cached_sha256), nothing written.</summary>
    public ComponentStatus Cheap(string key) => key switch
    {
        "engine" => Engine(false),
        "algo" => Algo(false),
        "ocr" => Ocr(false),
        "glyphsense" => Glyph(false),
        "test_notes" => TestNotes(false),
        "sync" => Sync(),
        _ => throw new ArgumentException("Unknown component.", nameof(key)),
    };

    /// <summary>All six cheap rows, in <see cref="Keys"/> order.</summary>
    public IReadOnlyList<ComponentStatus> CheapAll() => Keys.Select(Cheap).ToArray();

    /// <summary>The row's 測試 (worker thread only): engine file check + handshake; algo ping; ocr
    /// "tesseract --list-langs" through <see cref="ComponentEnvironment.RunProcess"/> (TESSERACT_READY with chi_tra,
    /// else LANGUAGES_MISSING; failure TESSERACT_FAILED); glyphsense reads and validates the bank (schema, licence
    /// "author-owned", items); test_notes re-reads detection and capabilities; sync = cheap.</summary>
    public ComponentStatus Full(string key) => key switch
    {
        "engine" => Engine(true),
        "algo" => Algo(true),
        "ocr" => Ocr(true),
        "glyphsense" => Glyph(true),
        "test_notes" => TestNotes(true),
        _ => Cheap(key),
    };

    /// <summary>The row's 清除, after the screen asked (only test_notes: NotesBridge.SaveConfig(exe: "") — the location
    /// setting only; nothing of test_notes itself). Other keys → <see cref="InvalidOperationException"/>.</summary>
    public void Clear(string key)
    {
        if (key != "test_notes" || Environment.DataDir.Length == 0) throw new InvalidOperationException();
        new NotesBridge(Environment.DataDir).SaveConfig(exe: "");
    }

    private readonly ConcurrentDictionary<string, (long Length, DateTime Modified, string Hash)> _fingerprints = new(StringComparer.OrdinalIgnoreCase);
    private EngineCheck? _lastEngineCheck;

    private static ComponentStatus Status(string key, string level, string light, string version = "", string hash = "", IReadOnlyList<string>? details = null) =>
        new(key, Names[key], level, light, version, hash,
            Reasons.GetValueOrDefault(key)?.GetValueOrDefault(level) ?? level,
            NextSteps.GetValueOrDefault(key)?.GetValueOrDefault(level) ?? "", details ?? []);

    private ComponentStatus Engine(bool full)
    {
        var location = Environment.LocateEngine();
        var check = Volatile.Read(ref _lastEngineCheck) ?? Environment.LastEngineCheck();
        string level = check?.Code ?? "ENGINE_FILES_FOUND";
        string detail = check?.Detail ?? "";
        if (location is null && check is null) return Status("engine", "ENGINE_NOT_FOUND", "off");
        if (full && location is { } found)
        {
            check = EngineLock.Check(found.Worker, found.Lock);
            Volatile.Write(ref _lastEngineCheck, check);
            level = check.Code;
            detail = check.Detail;
            if (check.Verified)
            {
                string? failure = Environment.EngineHandshake();
                level = failure?.Split(' ', ':')[0] ?? "ENGINE_HEALTHY";
                detail = failure ?? detail;
            }
        }
        else if (check?.Verified == true && Environment.EngineHealthy()) level = "ENGINE_HEALTHY";
        string light = level switch { "ENGINE_HEALTHY" => "ok", "ENGINE_FILES_FOUND" or "ENGINE_VERIFIED" => "partial", _ => "off" };
        return Status("engine", level, light, check?.EngineVersion ?? "", check?.PdfiumSha256 ?? "",
            new[] { location?.Worker ?? "", detail }.Where(s => s.Length > 0).ToArray());
    }

    private ComponentStatus Algo(bool full)
    {
        return Status("algo", "ALGO_BUILT_IN", "ok");
    }

    internal string? TesseractPath() => Environment.DataDir.Length == 0 ? null
        : OcrSettings.LocateTesseract("", Environment.DataDir, Environment.Env, Environment.Which, Environment.Windows);

    internal IReadOnlySet<string> OcrLanguages(string exe) =>
        OcrSettings.ListLanguages(exe, TimeSpan.FromSeconds(12), Environment.RunProcess);

    private ComponentStatus Ocr(bool full)
    {
        if (TesseractPath() is not { } exe) return Status("ocr", "NOT_FOUND", "off");
        string hash = Fingerprint(exe, full);
        if (!full) return Status("ocr", "TESSERACT_FOUND", "partial", hash: hash, details: [exe]);
        try
        {
            var languages = OcrLanguages(exe);
            bool ready = languages.Contains("chi_tra");
            return Status("ocr", ready ? "TESSERACT_READY" : "LANGUAGES_MISSING", ready ? "ok" : "partial",
                hash: hash, details: [exe, "languages: " + string.Join(", ", languages.Order(StringComparer.Ordinal))]);
        }
        catch (InvalidOperationException ex)
        {
            return Status("ocr", "TESSERACT_FAILED", "partial", hash: hash, details: [exe, ex.GetType().Name]);
        }
    }

    private ComponentStatus Glyph(bool full)
    {
        const string key = "glyphsense";
        if (Environment.GlyphBankPath is not { } path || !File.Exists(path))
            return Status(key, "BANK_MISSING", "off", GlyphSenseVersion);
        string hash = Fingerprint(path, full);
        if (!full) return Status(key, "BANK_FOUND", "partial", GlyphSenseVersion, hash, [path]);
        var bank = ReadObject(path);
        if (String(bank?["schema"]) != GlyphBankSchema || String(bank?["license"]) != "author-owned"
            || bank?["items"] is not JsonArray { Count: > 0 } items || !items.All(ValidTemplate))
            return Status(key, "BANK_INVALID", "off", GlyphSenseVersion, hash, [path]);
        return Status(key, "BANK_READY", "ok", GlyphSenseVersion, hash, [path, $"templates: {items.Count}"]);
    }

    private static bool ValidTemplate(JsonNode? node)
    {
        if (node is not JsonObject item || !item.ContainsKey("char") || !item.ContainsKey("variant") || !item.ContainsKey("category"))
            return false;
        return String(item["guide"]) != "latin"
            || String(item["category"]) is not ("upper" or "lower" or "digit" or "math" or "punct" or "hanzi")
            || String(item["provenance"]) is "synthetic-from-author" or "imitated-from-author"
            || item["box"] is JsonArray { Count: >= 4 };
    }

    private ComponentStatus TestNotes(bool full)
    {
        const string key = "test_notes";
        if (Environment.DataDir.Length == 0) return Status(key, "NOT_CONFIGURED", "off");
        var bridge = new NotesBridge(Environment.DataDir);
        var detected = bridge.Detect();
        if (!detected.Ok) return Status(key, detected.Code, "off", details: detected.Exe.Length == 0 ? [] : [detected.Exe]);
        var capabilities = NotesBridge.ReadCapabilities(detected.Exe);
        var data = capabilities.Data;
        string version = String(data?["version"]);
        var details = new List<string> { detected.Exe };
        if (capabilities.Detail.Length > 0) details.Add(capabilities.Detail);
        details.Add("handoff: " + (data is not null && NotesBridge.AcceptsImport(data) ? "bridge (dsp.handoff/1 import_pdf)" : "clipboard (V0.9.14)"));
        var limits = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var pair in NotesHandoff.DefaultLimits) limits[pair.Key] = pair.Value;
        if (data?["limits"] is JsonObject declared)
            foreach (var pair in declared) limits[pair.Key] = (long)pair.Value!;
        details.Add("limits: " + string.Join(", ", limits.Select(p => $"{p.Key}={p.Value}")));
        return Status(key, capabilities.Level, data is null ? "partial" : "ok", version.Length > 0 ? version : detected.Framework,
            Fingerprint(detected.Exe, full), details);
    }

    private ComponentStatus Sync()
    {
        const string key = "sync";
        if (Environment.DataDir.Length == 0) return Status(key, "OFF", "off");
        var settings = ReadObject(Path.Combine(Environment.DataDir, "sync_settings.json"));
        var details = new List<string>();
        string level;
        switch (String(settings?["provider"]))
        {
            case "folder":
                string folder = String(settings?["folder"]);
                level = Directory.Exists(folder) ? "FOLDER_SET" : "FOLDER_MISSING";
                details.Add(folder);
                break;
            case "google":
                level = Environment.GoogleClientPaths.Any(path => ReadObject(path)?["installed"] is JsonObject installed
                    && String(installed["client_id"]).Length > 0) ? "GOOGLE_SET" : "GOOGLE_CLIENT_MISSING";
                if (String(settings?["account"]) is { Length: > 0 } account) details.Add(account);
                break;
            default: return Status(key, "OFF", "off");
        }
        if (level is "FOLDER_SET" or "GOOGLE_SET" && String(settings?["last_error"]) is { Length: > 0 } error)
        {
            level = "LAST_SYNC_FAILED";
            details.Add(SyncErrors.GetValueOrDefault(error, error));
        }
        return Status(key, level, level is "FOLDER_SET" or "GOOGLE_SET" ? "ok" : "partial", details: details);
    }

    private string Fingerprint(string path, bool full)
    {
        try
        {
            var file = new FileInfo(path);
            long length = file.Length;
            DateTime modified = file.LastWriteTimeUtc;
            if (_fingerprints.TryGetValue(path, out var hit) && hit.Length == length && hit.Modified == modified) return hit.Hash;
            if (!full && length > 64 * 1024) return "";
            using var stream = File.OpenRead(path);
            if (!full && stream.Length > 64 * 1024) return "";
            string hash = Convert.ToHexString(SHA256.HashData(stream));
            _fingerprints[path] = (length, modified, hash);
            return hash;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static JsonObject? ReadObject(string path)
    {
        try { return TkJson.Read(path) as JsonObject; }
        catch (Exception ex) when (TkJson.IsReadError(ex)) { return null; }
    }

    private static string String(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? text) ? text : "";
}
