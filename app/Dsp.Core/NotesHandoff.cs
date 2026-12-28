using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Dsp;

// S4.13b (spec 2.4, D177 A, D178 B): the test_notes hand-off, the C# version of notes_handoff (bridge spec v2) and
// notes_bridge. Contract written by Claude; bodies are the implementer's (D181 A). Checked by Shell.Tests T117
// against tools/s413b_reference.py. Leaf never writes launcher.json and never deletes old hand-off copies (D178 B:
// the Tk version keeps doing both until S4.7). Nothing here runs a command read from a file.

/// <summary>A notes_handoff / notes_bridge failure: <see cref="Code"/> is one of <see cref="NotesHandoff.Messages"/>'
/// or <see cref="NotesBridge.Messages"/>' keys.</summary>
public sealed class NotesHandoffException(string code, string detail = "") : Exception(code + (detail.Length > 0 ? ": " + detail : ""))
{
    public string Code { get; } = code;
    public string Detail { get; } = detail;
}

/// <summary>notes_handoff.validate_request's answer: status (one of <see cref="NotesHandoff.Statuses"/>), code, detail,
/// and the request when it could be read (null otherwise).</summary>
public sealed record HandoffCheck(string Status, string Code, string Detail, JsonObject? Request);

/// <summary>notes_handoff.preflight's facts: bytes, pages, the largest page side in WPF units, the limits used.</summary>
public sealed record HandoffFacts(long Bytes, int Pages, int MaxWpf, IReadOnlyDictionary<string, long> Limits);

/// <summary>What preflight needs from the engine for one PDF: needs a password, page count, page sizes in points
/// (as displayed, D22). The caller wraps the engine; a missing engine throws <see cref="NotesHandoffException"/>
/// ENGINE_UNAVAILABLE, an unreadable PDF any other exception.</summary>
public sealed record HandoffPdf(bool NeedsPassword, int Pages, IReadOnlyList<(double Width, double Height)> PageSizes);

/// <summary>notes_handoff (TESTNOTES_BRIDGE_SPEC_v2): requests, validation, results, pre-check. Times are UTC
/// "yyyy-MM-ddTHH:mm:ssZ" (seconds); JSON is written UTF-8, indented by one space, non-ASCII kept.</summary>
public static class NotesHandoff
{
    public const string Schema = "dsp.handoff/1", ResultSchema = "dsp.handoff-result/1";
    public const string ToTestNotes = "to_test_notes", FromTestNotes = "from_test_notes", LogName = "handoff_log.jsonl";
    public const int ValidMinutes = 10, MaxJsonBytes = 64 * 1024;
    public const double WpfPerPt = 96.0 / 72.0;

    /// <summary>notes_handoff.DEFAULT_LIMITS.</summary>
    public static readonly IReadOnlyDictionary<string, long> DefaultLimits = new Dictionary<string, long>(StringComparer.Ordinal)
    {
        ["max_pdf_bytes"] = 16L * 1024 * 1024, ["max_pages"] = 100, ["max_page_wpf_units"] = 4096,
    };

    public static readonly IReadOnlyList<string> Statuses = ["SUCCESS", "CANCELLED", "REJECTED", "SOURCE_CHANGED", "FAILED", "TARGET_UNAVAILABLE"];

    /// <summary>notes_handoff.LIMIT_CODES: the only codes the sender's pre-check refuses with.</summary>
    public static readonly IReadOnlyList<string> LimitCodes = ["E_SIZE_LIMIT", "E_PAGE_LIMIT", "E_PAGE_GEOMETRY"];

    /// <summary>notes_handoff.MESSAGES_ZH (Chinese; the screen shows ShellText "handoff.code.*").</summary>
    public static readonly IReadOnlyDictionary<string, string> Messages = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["OK"] = "已在 test_notes 開啟", ["E_USER_CANCELLED"] = "已取消", ["E_PATH"] = "交接檔位置不正確",
        ["E_REPARSE"] = "交接資料夾包含連結", ["E_SCHEMA"] = "版本不相容，請更新", ["E_EXPIRED"] = "交接已過期",
        ["E_REPLAY"] = "交接已過期", ["E_HASH_MISMATCH"] = "檔案在交接途中被改動", ["E_SIZE_LIMIT"] = "PDF 超過大小上限",
        ["E_PAGE_LIMIT"] = "PDF 頁數超過上限", ["E_PAGE_GEOMETRY"] = "PDF 頁面尺寸超過上限", ["E_PDF_INVALID"] = "無法開啟這份 PDF",
        ["E_EXPORT"] = "匯出失敗", ["E_INTERNAL"] = "發生錯誤", ["E_NOT_FOUND"] = "沒有收到回覆（找不到 test_notes）",
        ["E_LAUNCH"] = "沒有收到回覆（test_notes 無法啟動）", ["E_TIMEOUT"] = "沒有收到 test_notes 回覆",
    };

    public static string ToDir(string dataDir) => Path.Combine(dataDir, ToTestNotes);
    public static string FromDir(string dataDir) => Path.Combine(dataDir, FromTestNotes);
    public static string RequestPath(string folder, string handoffId) => Path.Combine(folder, handoffId + ".handoff.json");
    public static string ResultPath(string folder, string handoffId) => Path.Combine(folder, handoffId + ".result.json");

    /// <summary>notes_handoff.iso.</summary>
    public static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>notes_handoff.pure_pdf_name: a plain, trimmed name ending in .pdf, no "..", no \ / : * ? " &lt; &gt; |
    /// or control characters, and not a reserved device name (CON, PRN, AUX, NUL, COM1-9, LPT1-9) before the first dot.</summary>
    public static bool PurePdfName(string? name) => !string.IsNullOrEmpty(name)
        && name == name.Trim() && !name.Contains("..", StringComparison.Ordinal)
        && name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
        && !name.Any(c => c < ' ' || "\\/:*?\"<>|".Contains(c))
        && !Regex.IsMatch(name.Split('.')[0], @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>notes_handoff.make_request (producer app "DuplexScanPDF": the protocol name, not the screen name;
    /// display_name cut to 200 characters; SHA-256 upper-case; options {}).</summary>
    public static JsonObject MakeRequest(string action, string pdfName, long bytes, string sha256, int pages, string displayName,
        string version, DateTimeOffset now, string handoffId) => new()
    {
        ["schema"] = Schema, ["handoff_id"] = handoffId.Length == 0 ? Guid.NewGuid().ToString("N") : handoffId, ["action"] = action,
        ["created_utc"] = Iso(now), ["expires_utc"] = Iso(now.AddMinutes(ValidMinutes)),
        ["producer"] = new JsonObject { ["app"] = "DuplexScanPDF", ["version"] = version },
        ["file"] = new JsonObject { ["name"] = pdfName, ["bytes"] = bytes, ["sha256"] = sha256.ToUpperInvariant(), ["pages"] = pages },
        ["display_name"] = TkJson.Truncate(displayName, 200), ["options"] = new JsonObject(),
    };

    /// <summary>notes_handoff.validate_request, steps 1-6 in the same order with the same status, code and detail
    /// texts; <paramref name="limits"/> are merged over <see cref="DefaultLimits"/>. Reparse points (links,
    /// junctions) are refused on the folder, every parent and the request, and on the PDF.</summary>
    public static HandoffCheck ValidateRequest(string inbox, string requestPath, IReadOnlySet<string> actions,
        IReadOnlyDictionary<string, long>? limits, DateTimeOffset now)
    {
        string full;
        try
        {
            full = Path.GetFullPath(requestPath);
            inbox = Path.TrimEndingDirectorySeparator(Path.GetFullPath(inbox));
            if (!string.Equals(Path.GetDirectoryName(full), inbox, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                || !full.EndsWith(".handoff.json", StringComparison.OrdinalIgnoreCase))
                return Reject("E_PATH", "request outside the hand-off folder");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return Reject("E_PATH", "request outside the hand-off folder");
        }

        for (string? path = full; path is not null; path = Path.GetDirectoryName(path))
            if (IsReparse(path)) return Reject("E_REPARSE", "reparse point in the path");

        JsonObject? data;
        try { data = TkJson.Read(full, limit: MaxJsonBytes) as JsonObject; }
        catch (InvalidDataException) { return Reject("E_SCHEMA", "request over 64 KiB"); }
        catch (Exception ex) when (TkJson.IsReadError(ex))
        {
            string error = ex switch
            {
                DecoderFallbackException => "UnicodeDecodeError",
                JsonException => "JSONDecodeError",
                FileNotFoundException or DirectoryNotFoundException => "FileNotFoundError",
                UnauthorizedAccessException => "PermissionError",
                _ => "OSError",
            };
            return Reject("E_SCHEMA", "unreadable request: " + error);
        }
        if (data is null || TkJson.String(data["schema"]) != Schema) return Reject("E_SCHEMA", "schema");
        if (!actions.Contains(TkJson.String(data["action"]))) return Reject("E_SCHEMA", "action");
        string id = TkJson.String(data["handoff_id"]);
        if (!IsId(id) || data["producer"] is not JsonObject || data["file"] is not JsonObject file
            || file["bytes"] is not JsonValue length || !length.TryGetValue(out long expectedBytes)
            || TkJson.String(file["sha256"]).EnumerateRunes().Count() != 64
            || !data.ContainsKey("created_utc") || !data.ContainsKey("expires_utc"))
            return Reject("E_SCHEMA", "missing or wrong field");
        if (data.ContainsKey("options") && data["options"] is not JsonObject { Count: 0 })
            return Reject("E_SCHEMA", "options must be empty in /1");
        if (Path.GetFileName(full) != id + ".handoff.json") return Reject("E_SCHEMA", "file name does not match handoff_id");
        if (!ParseTime(data["expires_utc"], out var expiry) || !ParseTime(data["created_utc"], out _))
            return Reject("E_SCHEMA", "time format");
        if (now > expiry) return Reject("E_EXPIRED", "expired", data);
        if (File.Exists(ResultPath(inbox, id)) || Directory.Exists(ResultPath(inbox, id)))
            return Reject("E_REPLAY", "already answered", data);
        string name = TkJson.String(file["name"]);
        if (!PurePdfName(name)) return Reject("E_PATH", "file name", data);
        string pdf = Path.Combine(inbox, name);
        if (IsReparse(pdf)) return Reject("E_REPARSE", "PDF is a reparse point", data);
        long maxBytes = MergeLimits(limits)["max_pdf_bytes"];
        try
        {
            using var stream = File.OpenRead(pdf);
            if (stream.Length > maxBytes) return new("FAILED", "E_SIZE_LIMIT", $"over {maxBytes} bytes", data);
            if (stream.Length != expectedBytes || !Convert.ToHexString(SHA256.HashData(stream))
                .Equals(TkJson.String(file["sha256"]), StringComparison.OrdinalIgnoreCase))
                return new("SOURCE_CHANGED", "E_HASH_MISMATCH", "size or SHA-256 differs", data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new("SOURCE_CHANGED", "E_HASH_MISMATCH", "PDF missing", data);
        }
        return new("SUCCESS", "OK", "", data);

        static HandoffCheck Reject(string code, string detail, JsonObject? request = null) => new("REJECTED", code, detail, request);
        static bool ParseTime(JsonNode? node, out DateTimeOffset time) =>
            DateTimeOffset.TryParseExact(TkJson.String(node), "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out time);
    }

    /// <summary>notes_handoff.make_result (detail cut to 200 characters; consumer app "DuplexScanPDF").</summary>
    public static JsonObject MakeResult(string handoffId, string status, string code, string detail, string version, DateTimeOffset now)
        => new()
        {
            ["schema"] = ResultSchema, ["handoff_id"] = handoffId, ["status"] = status, ["code"] = code,
            ["detail"] = TkJson.Truncate(detail, 200), ["finished_utc"] = Iso(now),
            ["consumer"] = new JsonObject { ["app"] = "DuplexScanPDF", ["version"] = version, ["build_sha256"] = "" },
        };

    /// <summary>notes_handoff.write_json_atomic: over 64 KiB → <see cref="InvalidOperationException"/>; an existing
    /// target → <see cref="IOException"/> (never overwritten); a temporary "&lt;name&gt;.&lt;8 hex&gt;.tmp" in the same
    /// folder, flushed, then renamed.</summary>
    public static void WriteJsonAtomic(string path, JsonObject data) =>
        TkJson.Write(path, TkJson.Format(data, 1), overwrite: false, limit: MaxJsonBytes);

    /// <summary>notes_handoff.read_result: null while there is no valid result (missing, over 64 KiB, broken JSON,
    /// wrong schema, wrong id, unknown status).</summary>
    public static JsonObject? ReadResult(string folder, string handoffId)
    {
        if (!IsId(handoffId)) return null;
        try
        {
            string path = ResultPath(folder, handoffId);
            if (IsReparse(path)) return null;
            return TkJson.Read(path, limit: MaxJsonBytes) is JsonObject data && TkJson.String(data["schema"]) == ResultSchema
                && TkJson.String(data["handoff_id"]) == handoffId && Statuses.Contains(TkJson.String(data["status"])) ? data : null;
        }
        catch (Exception ex) when (TkJson.IsReadError(ex)) { return null; }
    }

    /// <summary>notes_handoff.preflight: (null or a limit code / E_PDF_INVALID, facts). The size is checked before the
    /// engine is asked; <paramref name="read"/> gives the engine's facts.</summary>
    public static (string? Code, HandoffFacts Facts) Preflight(string pdf, IReadOnlyDictionary<string, long>? limits, Func<string, HandoffPdf> read)
    {
        var merged = MergeLimits(limits);
        var facts = new HandoffFacts(new FileInfo(pdf).Length, 0, 0, merged);
        if (facts.Bytes > merged["max_pdf_bytes"]) return ("E_SIZE_LIMIT", facts);
        HandoffPdf document;
        try { document = read(pdf); }
        catch (NotesHandoffException ex) when (ex.Code == "ENGINE_UNAVAILABLE") { throw; }
        catch (Exception) { return ("E_PDF_INVALID", facts); }
        if (document.NeedsPassword) return ("E_PDF_INVALID", facts);
        int maxWpf = 0;
        foreach (var (width, height) in document.PageSizes)
            maxWpf = Math.Max(maxWpf, (int)Math.Clamp(Math.Round(Math.Max(width, height) * WpfPerPt, MidpointRounding.ToEven), 0, int.MaxValue));
        facts = facts with { Pages = document.Pages, MaxWpf = maxWpf };
        if (facts.Pages > merged["max_pages"]) return ("E_PAGE_LIMIT", facts);
        if (facts.MaxWpf > merged["max_page_wpf_units"]) return ("E_PAGE_GEOMETRY", facts);
        return (null, facts);
    }

    /// <summary>notes_handoff.log: one JSON line {time_utc, uploaded: false, …fields} appended to
    /// <see cref="LogName"/> in <paramref name="folder"/>; never throws.</summary>
    public static void Log(string folder, DateTimeOffset now, IReadOnlyDictionary<string, string> fields)
    {
        var line = new JsonObject { ["time_utc"] = Iso(now), ["uploaded"] = false };
        foreach (var (key, value) in fields)
            if (!line.ContainsKey(key)) line[key] = value;
        AppendLog(folder, line);
    }

    private static readonly object LogLock = new();
    internal static void AppendLog(string folder, JsonObject line)
    {
        try
        {
            Directory.CreateDirectory(folder);
            lock (LogLock) File.AppendAllText(Path.Combine(folder, LogName), TkJson.Format(line) + "\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }

    private static Dictionary<string, long> MergeLimits(IReadOnlyDictionary<string, long>? limits)
    {
        var merged = new Dictionary<string, long>(DefaultLimits, StringComparer.Ordinal);
        if (limits is not null)
            foreach (var (key, value) in limits) merged[key] = value;
        return merged;
    }

    internal static bool IsId(string id) => id.Length == 32 && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static bool IsReparse(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}

/// <summary>notes_bridge.Detection.</summary>
public sealed record TestNotesDetection(bool Ok, string Code, string Exe = "", string Framework = "");

/// <summary>components/test_notes.read_capabilities: level (CAPABILITIES_DECLARED, NO_CAPABILITIES, INCOMPATIBLE), the
/// file's JSON when declared, detail.</summary>
public sealed record TestNotesCapabilities(string Level, JsonObject? Data, string Detail);

/// <summary>notes_bridge.Handoff: the copy in the hand-off folder.</summary>
public sealed record StagedPdf(string Source, string Copy, string Sha256, long Bytes);

/// <summary>notes_bridge.Import: mode "bridge" (request written, test_notes started with --dsp-handoff), "clipboard"
/// (V0.9.14 flow: the copy's path goes on the clipboard), "refused" (over a limit: nothing copied, nothing started),
/// "unavailable" (bridge copy and request written, test_notes could not start: code E_LAUNCH).</summary>
public sealed record HandoffImport(string Mode, string Code, HandoffFacts Facts, StagedPdf? Item, string HandoffId, string Folder, string Capabilities);

/// <summary>notes_bridge: the test_notes location (test_notes_bridge.json, shared with the Tk version), detection,
/// staging and flow A. <paramref name="dataDir"/> is %APPDATA%\DuplexScanPDF (tests pass their own).</summary>
public sealed class NotesBridge(string dataDir)
{
    public const string ExeName = "test_notes.exe", SettingsName = "test_notes_bridge.json", HandoffDirName = "to_test_notes";
    public const string CapabilitiesFile = "bridge.capabilities.json", CapabilitiesSchema = "dsp.capabilities/1";
    public const long MaxPdfBytes = 1024L * 1024 * 1024;

    /// <summary>notes_bridge.MESSAGES_ZH (Chinese; the screen shows ShellText "bridge.code.*").</summary>
    public static readonly IReadOnlyDictionary<string, string> Messages = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["OK"] = "已偵測到 test_notes", ["NOT_CONFIGURED"] = "尚未設定 test_notes 位置", ["NOT_FOUND"] = "找不到設定的 test_notes.exe",
        ["WRONG_NAME"] = "選擇的檔案不是 test_notes.exe",
        ["INCOMPLETE_BUILD"] = "test_notes.exe 旁缺少 test_notes.dll 或 test_notes.runtimeconfig.json（請先完成 Release 建置）",
        ["NOT_WINDOWS"] = "test_notes 是 Windows 程式，這台電腦無法啟動", ["START_FAILED"] = "test_notes 無法啟動（可能缺少 .NET 10 Desktop Runtime）",
        ["NOT_PDF"] = "只能交給 test_notes PDF 檔", ["SOURCE_MISSING"] = "找不到要交給 test_notes 的 PDF", ["TOO_LARGE"] = "PDF 超過 1 GiB，沒有複製",
        ["SOURCE_CHANGED"] = "PDF 在複製期間被改動，已停止並刪除不完整的副本", ["COPY_FAILED"] = "複製 PDF 失敗（磁碟已滿或沒有權限？）",
        ["TARGET_EXISTS"] = "交接資料夾內同名檔案太多，沒有複製",
        ["ENGINE_UNAVAILABLE"] = "DuplexScanPDF 引擎無法使用，無法先檢查這個 PDF；請到「元件 ▾ → 元件中心」查看",
    };

    public string DataDir { get; } = dataDir;

    /// <summary>notes_bridge.load_config: {exe, handoff_dir} ("" when missing or unreadable).</summary>
    public (string Exe, string HandoffDir) LoadConfig()
    {
        var settings = ReadConfig();
        return (ConfigValue(settings["exe"]), ConfigValue(settings["handoff_dir"]));
    }

    /// <summary>notes_bridge.save_config: changes only the given values, keeps the other, writes uploaded: false.</summary>
    public void SaveConfig(string? exe = null, string? handoffDir = null)
    {
        lock (TkJson.SettingsLock)
        {
            var settings = ReadConfig();
            if (exe is not null || !settings.ContainsKey("exe")) settings["exe"] = exe ?? "";
            if (handoffDir is not null || !settings.ContainsKey("handoff_dir")) settings["handoff_dir"] = handoffDir ?? "";
            settings["uploaded"] = false;
            TkJson.Write(Path.Combine(DataDir, SettingsName), TkJson.Format(settings, 1), overwrite: true);
        }
    }

    private JsonObject ReadConfig()
    {
        try { return TkJson.Read(Path.Combine(DataDir, SettingsName)) as JsonObject ?? new(); }
        catch (Exception ex) when (TkJson.IsReadError(ex)) { return new(); }
    }

    private static string ConfigValue(JsonNode? node) => node switch
    {
        null or JsonObject { Count: 0 } or JsonArray { Count: 0 } => "",
        JsonValue val when val.TryGetValue(out string? text) => text,
        JsonValue val when val.TryGetValue(out bool flag) => flag ? "True" : "",
        JsonValue val when val.TryGetValue(out double number) && number == 0 => "",
        _ => TkJson.Format(node),
    };

    /// <summary>notes_bridge.handoff_dir: the configured folder, else DataDir\to_test_notes.</summary>
    public string HandoffDir() => LoadConfig().HandoffDir is { Length: > 0 } folder ? folder : NotesHandoff.ToDir(DataDir);

    /// <summary>notes_bridge.detect (the work-tree phase is not read: Leaf shows the capability file's version).</summary>
    public TestNotesDetection Detect(string? exe = null)
    {
        exe ??= LoadConfig().Exe;
        if (exe.Length == 0) return new(false, "NOT_CONFIGURED");
        exe = exe.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        if (!Path.GetFileName(exe).Equals(ExeName, StringComparison.OrdinalIgnoreCase)) return new(false, "WRONG_NAME", exe);
        if (!File.Exists(exe)) return new(false, "NOT_FOUND", exe);
        string folder = Path.GetDirectoryName(exe) ?? "";
        string runtimeConfig = Path.Combine(folder, "test_notes.runtimeconfig.json");
        if (!File.Exists(Path.Combine(folder, "test_notes.dll")) || !File.Exists(runtimeConfig))
            return new(false, "INCOMPLETE_BUILD", exe);
        string framework = "";
        try
        {
            if (TkJson.Read(runtimeConfig, allowBom: true) is JsonObject config && config["runtimeOptions"] is JsonObject runtime)
            {
                var frameworks = runtime["frameworks"] as JsonArray;
                IEnumerable<JsonObject> entries = frameworks is { Count: > 0 } ? frameworks.OfType<JsonObject>()
                    : runtime["framework"] is JsonObject entry ? [entry] : [];
                foreach (var item in entries)
                {
                    string name = TkJson.String(item["name"]);
                    if (name.Contains("WindowsDesktop", StringComparison.Ordinal)) framework = name + " " + TkJson.String(item["version"]);
                }
            }
        }
        catch (Exception ex) when (TkJson.IsReadError(ex)) { }
        return new(true, "OK", exe, framework);
    }

    /// <summary>components/test_notes.read_capabilities on bridge.capabilities.json next to <paramref name="exe"/>
    /// (UTF-8 with or without BOM): schema dsp.capabilities/1, app test_notes, accepts an object, limits all positive
    /// integers; never throws.</summary>
    public static TestNotesCapabilities ReadCapabilities(string exe)
    {
        try
        {
            string path = Path.Combine(Path.GetDirectoryName(exe) ?? "", CapabilitiesFile);
            if (TkJson.Read(path, allowBom: true) is not JsonObject data || TkJson.String(data["schema"]) != CapabilitiesSchema
                || TkJson.String(data["app"]) != "test_notes")
                return new("INCOMPATIBLE", null, "schema / app");
            if (data["accepts"] is not JsonObject || data["limits"] is not JsonObject limits
                || limits.Any(p => p.Value is not JsonValue v || !v.TryGetValue(out long n) || n <= 0))
                return new("INCOMPATIBLE", null, "accepts / limits");
            return new("CAPABILITIES_DECLARED", data, "");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new("NO_CAPABILITIES", null, "");
        }
        catch (Exception ex) when (TkJson.IsReadError(ex) || ex is ArgumentException or NotSupportedException)
        {
            return new("INCOMPATIBLE", null, ex is JsonException ? "JSON: " + ex.Message : ex.GetType().Name);
        }
    }

    /// <summary>notes_bridge.bridge_capabilities: (level, data) with data only when test_notes declared import_pdf
    /// under accepts["dsp.handoff/1"]; a declared file without it → level NO_IMPORT_PDF.</summary>
    public (string Level, JsonObject? Data) BridgeCapabilities(TestNotesDetection det)
    {
        if (!det.Ok) return (det.Code, null);
        var capabilities = ReadCapabilities(det.Exe);
        if (capabilities.Data is not { } data) return (capabilities.Level, null);
        return AcceptsImport(data) ? (capabilities.Level, data) : ("NO_IMPORT_PDF", null);
    }

    internal static bool AcceptsImport(JsonObject data) => data["accepts"]?[NotesHandoff.Schema] switch
    {
        JsonArray actions => actions.Any(action => TkJson.String(action) == "import_pdf"),
        JsonObject actions => actions.ContainsKey("import_pdf"),
        JsonValue action => TkJson.String(action).Contains("import_pdf", StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>notes_bridge.stage_pdf: copies <paramref name="source"/> into <paramref name="folder"/> (default
    /// <see cref="HandoffDir"/>) as "&lt;stem[:80]&gt;_&lt;local yyyyMMdd_HHmmss&gt;[_n].pdf", never overwriting; SHA-256 of
    /// the original before and after and of the copy must agree (else the copy is removed and SOURCE_CHANGED); appends
    /// the hand-off log line. Codes NOT_PDF, SOURCE_MISSING, TOO_LARGE, TARGET_EXISTS, SOURCE_CHANGED.</summary>
    public StagedPdf StagePdf(string source, string? folder, DateTimeOffset now)
    {
        if (!IsPdf(source)) throw new NotesHandoffException("NOT_PDF", source);
        if (!File.Exists(source)) throw new NotesHandoffException("SOURCE_MISSING", source);
        folder = string.IsNullOrEmpty(folder) ? HandoffDir() : folder;
        try
        {
            long bytes = new FileInfo(source).Length;
            if (bytes > MaxPdfBytes) throw new NotesHandoffException("TOO_LARGE", source);
            Directory.CreateDirectory(folder);
            string before = NotesHandoff.Sha256(source);
            string stem = TkJson.Truncate(Path.GetFileNameWithoutExtension(source), 80);
            string prefix = (stem.Length == 0 ? "document" : stem) + "_" + now.LocalDateTime.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            for (int i = 0; i < 1000; i++)
            {
                string target = Path.Combine(folder, prefix + (i == 0 ? "" : "_" + (i + 1).ToString(CultureInfo.InvariantCulture)) + ".pdf");
                if (File.Exists(target) || Directory.Exists(target)) continue;
                FileStream output;
                try { output = new(target, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
                catch (IOException) when (File.Exists(target) || Directory.Exists(target)) { continue; }
                try
                {
                    using (output)
                    using (var input = File.OpenRead(source)) input.CopyTo(output);
                    if (NotesHandoff.Sha256(source) != before || NotesHandoff.Sha256(target) != before || new FileInfo(target).Length != bytes)
                        throw new NotesHandoffException("SOURCE_CHANGED", source);
                }
                catch
                {
                    try { File.Delete(target); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    throw;
                }
                var log = new JsonObject
                {
                    ["time_utc"] = NotesHandoff.Iso(now), ["uploaded"] = false,
                    ["source"] = source, ["copy"] = target, ["sha256"] = before, ["bytes"] = bytes,
                };
                NotesHandoff.AppendLog(folder, log);
                return new(source, target, before, bytes);
            }
            throw new NotesHandoffException("TARGET_EXISTS", folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new NotesHandoffException("COPY_FAILED", ex.Message); }
    }

    private static bool IsPdf(string path) => Path.GetFileName(path).Length > 4 && Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>notes_bridge.start_import (flow A): detection, capabilities, preflight with the declared limits over
    /// the defaults; over a limit → refused; no capability → clipboard (staged in <see cref="HandoffDir"/>); else
    /// stage in DataDir\to_test_notes, write the request, log it, and start test_notes through
    /// <paramref name="launch"/>(exe, ["--dsp-handoff", request]) — a launch failure → unavailable / E_LAUNCH.
    /// Runs on a worker thread.</summary>
    public HandoffImport StartImport(string pdf, string version, Func<string, HandoffPdf> read, Action<string, IReadOnlyList<string>> launch,
        DateTimeOffset now, string handoffId)
    {
        var detected = Detect();
        var (level, caps) = BridgeCapabilities(detected);
        var limits = (caps?["limits"] as JsonObject)?.ToDictionary(pair => pair.Key, pair => (long)pair.Value!);
        if (!File.Exists(pdf)) throw new NotesHandoffException("SOURCE_MISSING", pdf);
        var (code, facts) = NotesHandoff.Preflight(pdf, limits, read);
        if (code is not null && NotesHandoff.LimitCodes.Contains(code)) return new("refused", code, facts, null, "", "", level);
        if (caps is null) return new("clipboard", "", facts, StagePdf(pdf, null, now), "", "", level);

        string folder = NotesHandoff.ToDir(DataDir);
        var item = StagePdf(pdf, folder, now);
        var request = NotesHandoff.MakeRequest("import_pdf", Path.GetFileName(item.Copy), item.Bytes, item.Sha256, facts.Pages,
            Path.GetFileName(pdf), version, now, handoffId);
        handoffId = (string)request["handoff_id"]!;
        if (!NotesHandoff.IsId(handoffId)) throw new ArgumentException("Invalid hand-off id.", nameof(handoffId));
        string path = NotesHandoff.RequestPath(folder, handoffId);
        NotesHandoff.WriteJsonAtomic(path, request);
        NotesHandoff.Log(folder, now, new Dictionary<string, string>
        {
            ["event"] = "request", ["handoff_id"] = handoffId, ["copy_name"] = Path.GetFileName(item.Copy),
            ["request"] = Path.GetFileName(path), ["capabilities"] = TkJson.String(caps["version"]),
        });
        try { launch(detected.Exe, ["--dsp-handoff", path]); }
        catch (Exception)
        {
            RecordResult(folder, handoffId, "TARGET_UNAVAILABLE", "E_LAUNCH", now, "START_FAILED");
            return new("unavailable", "E_LAUNCH", facts, item, handoffId, folder, level);
        }
        return new("bridge", "", facts, item, handoffId, folder, level);
    }

    /// <summary>notes_bridge.poll_result: the result test_notes wrote, or null after <paramref name="timeout"/> (then
    /// TARGET_UNAVAILABLE / E_TIMEOUT goes to the log, never into a result file). <paramref name="clock"/> and
    /// <paramref name="sleep"/> are replaceable for tests.</summary>
    public static JsonObject? PollResult(HandoffImport import, TimeSpan timeout, TimeSpan interval, Func<TimeSpan> clock, Action<TimeSpan> sleep,
        Func<DateTimeOffset> now)
    {
        var end = clock() + TimeSpan.FromTicks(Math.Min(timeout.Ticks, TimeSpan.FromMinutes(2).Ticks));
        while (true)
        {
            if (NotesHandoff.ReadResult(import.Folder, import.HandoffId) is { } result)
            {
                RecordResult(import.Folder, import.HandoffId, TkJson.String(result["status"]), TkJson.String(result["code"]), now());
                return result;
            }
            var remaining = end - clock();
            if (remaining <= TimeSpan.Zero)
            {
                RecordResult(import.Folder, import.HandoffId, "TARGET_UNAVAILABLE", "E_TIMEOUT", now());
                return null;
            }
            sleep(interval < remaining ? interval : remaining);
        }
    }

    private static void RecordResult(string folder, string id, string status, string code, DateTimeOffset now, string? detail = null)
    {
        var fields = new Dictionary<string, string> { ["event"] = "result", ["handoff_id"] = id, ["status"] = status, ["code"] = code };
        if (detail is not null) fields["detail"] = detail;
        NotesHandoff.Log(folder, now, fields);
    }
}
