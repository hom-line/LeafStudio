using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Records;
using DuplexScanPDF.Shell.UI.Translate;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.13a T107-T112: history, usage statistics, the help page, the support prompt and the first-launch
/// notice (spec `_handoff/S4_13_PERIPHERAL_SPEC_zh_TW.md`, dispatch `_handoff/S4_13A_CODEX_DISPATCH_zh_TW.md`). Written
/// by Claude before the implementation (contract: app/Dsp.Core/AppStore.cs, AppInfo.cs, app/Dsp.UI/Records). The
/// implementing branch does not change this file. The Tk answers come from tools/s413_reference.py, run with APPDATA,
/// LOCALAPPDATA, TEMP and TMP inside its own throw-away folder (it refuses otherwise), so nothing here touches the
/// user's real %APPDATA%\DuplexScanPDF. Every C# store below is given an explicit folder for the same reason.</summary>
internal static partial class Program
{
    private static JsonObject? _ref413;
    private static string _dir413 = "";

    /// <summary>tools/s413_reference.py's answers (made once per run).</summary>
    private static JsonObject Ref413()
    {
        if (_ref413 is not null) return _ref413;
        string root = TkRef("s413", root =>
        {
        string a = Path.Combine(root, "env", "appdata"), l = Path.Combine(root, "env", "local"), t = Path.Combine(root, "env", "temp");
        foreach (string d in new[] { a, l, t }) Directory.CreateDirectory(d);
        var psi = new ProcessStartInfo(Python()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = TkRoot() };
        foreach (string arg in new[] { "-I", "-X", "utf8", "-W", "ignore", Path.Combine(TkRoot(), "tools", "s413_reference.py"), root }) psi.ArgumentList.Add(arg);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["APPDATA"] = a;
        psi.Environment["LOCALAPPDATA"] = l;
        psi.Environment["TEMP"] = t;
        psi.Environment["TMP"] = t;
        psi.Environment["DS_REAL_APPDATA"] = a;
        using var p = Process.Start(psi)!;
        string o = p.StandardOutput.ReadToEndAsync().Result + p.StandardError.ReadToEnd();
        if (!p.WaitForExit(300_000)) { p.Kill(true); throw new TimeoutException("s413_reference.py"); }
        True(p.ExitCode == 0, "tools/s413_reference.py made the reference: " + o.Trim());
        });
        string a = Path.Combine(root, "env", "appdata");
        True(!Directory.EnumerateFileSystemEntries(a, "*", SearchOption.AllDirectories).Any(), "the reference wrote nothing into its APPDATA");
        _dir413 = root;
        _ref413 = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "reference.json"), Encoding.UTF8))!.AsObject();
        return _ref413;
    }

    // ------------------------------------------------------------------ JSON of the C# answers (Tk keys)
    /// <summary>Normalizes ids to "id0", "id1"... in order of first appearance (as the reference does).</summary>
    private sealed class Ids413
    {
        private readonly Dictionary<string, string> _map = [];
        public string Of(string id) => _map.TryGetValue(id, out var v) ? v : _map[id] = "id" + _map.Count;
    }

    private static JsonObject Item413(HistoryItem i, Ids413 ids, bool refreshed = false)
    {
        var o = new JsonObject
        {
            ["kind"] = i.Kind, ["name"] = i.Name, ["folder"] = i.Folder, ["path"] = i.Path, ["is_folder"] = i.IsFolder, ["size"] = i.Size,
            ["pages"] = i.Pages, ["sources"] = i.Sources, ["mode"] = i.Mode, ["app_version"] = i.AppVersion, ["recorded_at"] = i.RecordedAt,
            ["id"] = ids.Of(i.Id), ["created"] = i.Created, ["modified"] = i.Modified,
        };
        if (refreshed) o["exists"] = i.Exists;
        return o;
    }

    private static JsonArray Items413(IEnumerable<HistoryItem> items, Ids413 ids, bool refreshed = false) =>
        new(items.Select(i => (JsonNode?)Item413(i, ids, refreshed)).ToArray());

    /// <summary>Same as <see cref="Same411"/>, except "created" and "modified" (file times read from the disk; Python
    /// and .NET round them differently) are equal within 0.01 s.</summary>
    private static void Same413(JsonNode? expected, JsonNode? actual, string where)
    {
        var e = expected?.DeepClone();
        var a = actual?.DeepClone();
        Times413(e, a, where);
        Same411(e, a, where);
    }

    private static void Times413(JsonNode? e, JsonNode? a, string where)
    {
        if (e is JsonObject eo && a is JsonObject ao)
        {
            foreach (string k in new[] { "created", "modified" })
                if (eo.ContainsKey(k) && ao.ContainsKey(k) && eo[k] is JsonValue ev && ao[k] is JsonValue av
                    && ev.GetValueKind() == JsonValueKind.Number && av.GetValueKind() == JsonValueKind.Number)
                {
                    double x = Number411(ev), y = Number411(av);
                    True(Math.Abs(x - y) < 0.01, $"{where}.{k}: expected {x}, got {y}");
                    eo.Remove(k);
                    ao.Remove(k);
                }
            foreach (var (k, v) in eo.ToList()) Times413(v, ao[k], where + "." + k);
        }
        else if (e is JsonArray ea && a is JsonArray aa && ea.Count == aa.Count)
        {
            for (int i = 0; i < ea.Count; i++) Times413(ea[i], aa[i], $"{where}[{i}]");
        }
    }

    private static JsonObject Dict413(IReadOnlyDictionary<string, double> d)
    {
        var o = new JsonObject();
        foreach (var (k, v) in d) o[k] = v;
        return o;
    }

    private static JsonObject Companion413(Companion c) => new()
    {
        ["days"] = c.Days, ["first_used"] = c.FirstUsed, ["launches"] = c.Launches, ["active_seconds"] = c.ActiveSeconds, ["documents"] = c.Documents,
        ["exports"] = c.Exports, ["pages"] = c.Pages, ["translations"] = c.Translations, ["computers"] = c.Computers, ["enabled"] = c.Enabled,
    };

    private static Companion CompanionFrom413(JsonNode n) => new((int)Number411(n["days"]!), Number411(n["first_used"]!), (int)Number411(n["launches"]!),
        Number411(n["active_seconds"]!), (int)Number411(n["documents"]!), (int)Number411(n["exports"]!), (int)Number411(n["pages"]!),
        (int)Number411(n["translations"]!), (int)Number411(n["computers"]!), (bool)n["enabled"]!);

    private static JsonObject ReadJson413(string path) => JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8))!.AsObject();

    private static void WriteJson413(string path, JsonNode n) => File.WriteAllText(path, n.ToJsonString(), new UTF8Encoding(false));

    /// <summary>The usage statistics state the reference lists after each step, read from the C# side's file (the Tk
    /// version saves after every change, so its memory and its file agree).</summary>
    private static JsonObject StatsState413(UsageStats s)
    {
        var f = ReadJson413(s.FilePath);
        return new JsonObject
        {
            ["enabled"] = s.Enabled, ["counters"] = Dict413(s.Counters), ["prompt"] = f["prompt"]!.DeepClone(),
            ["other_devices"] = s.OtherDevices,
        };
    }

    // ------------------------------------------------------------------ T107
    /// <summary>T107: the C# stores against the Tk version's own code. The 21 history steps and the 23 statistics steps
    /// are replayed on the same fixture and compared after every step; the files the Tk version wrote are read by C#
    /// (500 records; another computer) and what C# writes keeps the Tk keys, "uploaded": false and fields it does not
    /// know; the pure functions, the constants and the texts copied from the Tk version are equal.</summary>
    private static void T107StoresMatchTk()
    {
        var r = Ref413();
        string fix = (string)r["fixture"]!;
        string py = Path.Combine(_dir413, "py");

        // constants
        var k = r["constants"]!;
        Eq((int)Number411(k["max_history"]!), AppStore.MaxHistory, "MAX_HISTORY");
        Eq((string)k["history_schema"]!, AppStore.HistorySchema, "HISTORY_SCHEMA");
        Eq((string)k["stats_schema"]!, AppStore.StatsSchema, "STATS_SCHEMA");
        Eq(Number411(k["doc_seconds"]!), AppStore.DocSeconds, "DOC_SECONDS");
        Eq((int)Number411(k["exports_in_window"]!), AppStore.ExportsInWindow, "EXPORTS_IN_WINDOW");
        Eq(Number411(k["export_window"]!), AppStore.ExportWindow, "EXPORT_WINDOW");
        Eq(Number411(k["prompt_cooldown"]!), AppStore.PromptCooldown, "PROMPT_COOLDOWN");
        Eq((int)Number411(k["snooze_days"]!), AppStore.SnoozeDays, "SNOOZE_DAYS");
        Eq((string)r["texts"]!["notice_version"]!, AppStore.NoticeVersion, "LICENSE_NOTICE_VERSION");

        // pure functions
        foreach (var c in r["human_size"]!.AsArray())
            Eq((string)c![1]!, AppStore.HumanSize(Number411(c[0]!)), "human_size " + c[0]);
        foreach (var c in r["format_duration"]!.AsArray())
        {
            Eq((string)c![1]!, AppStore.FormatDuration(Number411(c[0]!)), "format_duration " + c[0]);
            Eq((string)c[2]!, AppStore.FormatDuration(Number411(c[0]!), english: true), "format_duration (English) " + c[0]);
        }
        foreach (var c in r["support_reason"]!.AsArray())
        {
            var times = c![1]!.AsArray().Select(x => Number411(x!)).ToList();
            Eq((string?)c[5], AppStore.SupportReason(Number411(c[0]!), times, Number411(c[2]!), Number411(c[3]!), Number411(c[4]!)), "support_reason " + c.ToJsonString());
        }
        foreach (var c in r["iso"]!.AsArray())
            Eq((string)c![1]!, AppStore.Iso(Number411(c[0]!)), "iso " + c[0]);
        Eq(0, AppStore.RecentPdfs(null).Count, "recent of no history");

        // data folder: the APPDATA environment variable, as the Tk version (.NET's own lookup ignores it)
        string? saved = Environment.GetEnvironmentVariable("APPDATA");
        string fake = NewDir("s413-appdata");
        try
        {
            Environment.SetEnvironmentVariable("APPDATA", "  " + fake + "  ");
            Eq(Path.Combine(fake, "Leaf Studio"), AppStore.DefaultDataDir(), "data folder from the APPDATA variable (trimmed; S6.20 R5 A)");
            Environment.SetEnvironmentVariable("APPDATA", "   ");
            Eq(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".leafstudio"), AppStore.DefaultDataDir(), "blank APPDATA: ~\\.leafstudio (S6.20; was ~\\.duplexscanpdf)");
        }
        finally { Environment.SetEnvironmentVariable("APPDATA", saved); }
        Eq(Path.Combine(fake, "logs"), AppStore.LogDir(fake), "log folder");

        // history steps
        string hdir = NewDir("s413-history");
        var h = new History(Path.Combine(hdir, "history.json"));
        True(h.Enabled && h.Items.Count == 0, "a missing file is an empty, enabled history");
        var ids = new Ids413();
        var steps = r["history"]!.AsArray();
        Eq(21, steps.Count, "history steps");
        for (int n = 0; n < steps.Count; n++)
        {
            var step = steps[n]!["step"]!.AsArray();
            var want = steps[n]!["answer"]!.AsObject();
            string op = (string)step[0]!;
            string where = $"history step {n} {step.ToJsonString()}";
            var ans = new JsonObject();
            switch (op)
            {
                case "add":
                    var got = h.Add((string)step[1]!, (string)step[2]!, (int?)step[3], (int?)step[4], (string)step[5]!, "V0.10.1", Number411(step[6]!));
                    ans["result"] = got is null ? null : Item413(got, ids);
                    break;
                case "enable":
                    h.SetEnabled((bool)step[1]!);
                    break;
                case "search":
                    ans["result"] = Items413(h.Search((string)step[1]!, (string?)step[2]), ids);
                    break;
                case "refresh":
                    ans["result"] = Items413(h.Items.Select(h.Refresh).ToList(), ids, refreshed: true);
                    break;
                case "remove":
                    h.Remove(h.Items[(int)Number411(step[1]!)].Id);
                    break;
                case "recent":
                    var names = step[1]!.AsArray().Select(x => (string)x!).ToHashSet(StringComparer.Ordinal);
                    ans["result"] = Items413(AppStore.RecentPdfs(h, exists: p => names.Contains(Path.GetFileName(p))), ids);
                    ans["recent_default_exists"] = Items413(AppStore.RecentPdfs(h), ids);
                    break;
                case "fill":
                    int count = (int)Number411(step[1]!);
                    double t0 = Number411(step[2]!);
                    for (int i = 0; i < count; i++)
                        h.Add("export", Path.Combine(fix, $"many-{i:000}.pdf"), 1, 1, "edit", "V0.10.1", t0 + i);
                    ans["count"] = h.Items.Count;
                    ans["first"] = Item413(h.Items[0], ids);
                    ans["last"] = Item413(h.Items[^1], ids);
                    // the C# file keeps the Tk keys (top level and every record)
                    var mine = ReadJson413(h.FilePath);
                    var theirs = ReadJson413(Path.Combine(py, "history_full.json"));
                    Eq(string.Join(",", theirs.Select(x => x.Key).Order(StringComparer.Ordinal)), string.Join(",", mine.Select(x => x.Key).Order(StringComparer.Ordinal)), "history.json top-level keys");
                    Eq(string.Join(",", theirs["items"]![0]!.AsObject().Select(x => x.Key).Order(StringComparer.Ordinal)),
                        string.Join(",", mine["items"]![0]!.AsObject().Select(x => x.Key).Order(StringComparer.Ordinal)), "history.json record keys");
                    Eq(AppStore.HistorySchema, (string?)mine["schema"], "history.json schema");
                    Eq(false, (bool?)mine["uploaded"], "history.json uploaded false");
                    break;
                case "clear":
                    h.Clear();
                    break;
                default:
                    throw new InvalidOperationException("unknown step " + op);
            }
            if (op != "fill") ans["items"] = Items413(h.Items, ids);
            ans["enabled"] = h.Enabled;
            Same413(want, ans, where);
        }

        // interop: the Tk version's 500-record file, read and changed by C#; unknown fields kept
        string copy = Path.Combine(NewDir("s413-interop"), "history.json");
        var full = ReadJson413(Path.Combine(py, "history_full.json"));
        full["future_top"] = "kept";
        full["items"]![0]!["future_field"] = new JsonObject { ["x"] = 1 };
        WriteJson413(copy, full);
        var h2 = new History(copy);
        Eq(500, h2.Items.Count, "the Tk version's 500 records read");
        Eq((string)full["items"]![0]!["id"]!, h2.Items[0].Id, "first record id as written by Tk");
        Eq((string)full["items"]![499]!["path"]!, h2.Items[499].Path, "last record path as written by Tk");
        Eq(Number411(full["items"]![0]!["recorded_at"]!), h2.Items[0].RecordedAt, "recorded_at read");
        h2.Remove(h2.Items[1].Id);
        var back = ReadJson413(copy);
        Eq(499, back["items"]!.AsArray().Count, "one record removed");
        Eq("kept", (string?)back["future_top"], "unknown top-level field kept");
        Eq(1, (int?)back["items"]![0]!["future_field"]?["x"], "unknown record field kept");
        Eq(false, (bool?)back["uploaded"], "uploaded stays false");
        // D168: a change made by the other program between two C# changes is not lost
        var other = ReadJson413(copy);
        other["items"]![0]!["name"] = "changed-by-tk.pdf";
        WriteJson413(copy, other);
        h2.Remove(h2.Items[^1].Id);
        Eq("changed-by-tk.pdf", (string?)ReadJson413(copy)["items"]![0]!["name"], "C# read the file again before writing (D168)");
        File.WriteAllText(copy, "{ broken", Encoding.UTF8);
        var h3 = new History(copy);
        True(h3.Enabled && h3.Items.Count == 0, "a broken file is an empty, enabled history");

        // statistics steps
        string sdir = NewDir("s413-stats");
        var s = new UsageStats(Path.Combine(sdir, "usage_stats.json"));
        var sSteps = r["stats"]!.AsArray();
        Eq(23, sSteps.Count, "statistics steps");
        for (int n = 0; n < sSteps.Count; n++)
        {
            var step = sSteps[n]!["step"]!.AsArray();
            var want = sSteps[n]!["answer"]!.AsObject();
            string op = (string)step[0]!;
            string where = $"statistics step {n} {step.ToJsonString()}";
            var ans = new JsonObject();
            switch (op)
            {
                case "start_session": s.StartSession(Number411(step[1]!)); break;
                case "end_session": s.EndSession(Number411(step[1]!)); break;
                case "document_opened": s.DocumentOpened(Number411(step[1]!)); break;
                case "prompt_shown": s.PromptShown(Number411(step[1]!)); break;
                case "record_export":
                    ans["result"] = s.RecordExport((int)Number411(step[1]!), (string)step[2]!, Number411(step[3]!));
                    break;
                case "snooze": s.Snooze((int)Number411(step[1]!), Number411(step[2]!)); break;
                case "prompt_enabled": s.SetPromptEnabled((bool)step[1]!); break;
                case "set_enabled": s.SetEnabled((bool)step[1]!); break;
                case "other_device":
                    // sync (S4.15) writes another computer into the file; C# reads it again (D168)
                    var f = ReadJson413(s.FilePath);
                    f["other_devices"] = new JsonObject
                    {
                        ["other-pc"] = new JsonObject
                        {
                            ["name"] = "OTHER",
                            ["counters"] = new JsonObject
                            {
                                ["first_used"] = 500.0, ["launches"] = 4, ["active_seconds"] = 7200.0, ["exports"] = 2, ["pages_exported"] = 9,
                                ["translation_exports"] = 1, ["documents_opened"] = 3,
                            },
                        },
                    };
                    WriteJson413(s.FilePath, f);
                    s.Reload();
                    break;
                case "summary": ans["result"] = Dict413(s.Summary()); break;
                case "companion": ans["result"] = Companion413(s.Companion(Number411(step[1]!))); break;
                case "reset": s.Reset(); break;
                default: throw new InvalidOperationException("unknown step " + op);
            }
            ans["state"] = StatsState413(s);
            Same413(want, ans, where);
        }
        var sf = ReadJson413(s.FilePath);
        Eq(AppStore.StatsSchema, (string?)sf["schema"], "usage_stats.json schema");
        Eq(false, (bool?)sf["uploaded"], "usage_stats.json uploaded false");
        True(sf["device_id"] is JsonValue && ((string)sf["device_id"]!).Length >= 16, "a device id is kept");

        // interop: the Tk version's file with another computer
        string scopy = Path.Combine(NewDir("s413-stats-interop"), "usage_stats.json");
        var sfull = ReadJson413(Path.Combine(py, "usage_full.json"));
        sfull["future_top"] = 7;
        WriteJson413(scopy, sfull);
        var s2 = new UsageStats(scopy);
        Eq((string)sfull["device_id"]!, s2.DeviceId, "device id read from the Tk file");
        Eq(1, s2.OtherDevices, "another computer read");
        Same413(sSteps[19]!["answer"]!["result"], Dict413(s2.Summary()), "summary of the Tk file");
        Same413(sSteps[20]!["answer"]!["result"], Companion413(s2.Companion(Number411(sSteps[20]!["step"]![1]!))), "companion of the Tk file");
        s2.SetPromptEnabled(true);
        var sback = ReadJson413(scopy);
        Eq(7, (int?)sback["future_top"], "unknown field kept");
        Eq("OTHER", (string?)sback["other_devices"]?["other-pc"]?["name"], "other computers written back unchanged");

        // texts copied from the Tk version (zh and the Tk version's English)
        var texts = r["texts"]!;
        foreach (bool en in new[] { false, true })
        {
            string lang = en ? "en" : "zh";
            var notes = AppInfo.ReleaseNotes(en);
            var wantNotes = texts["release_notes"]!.AsArray();
            Eq(wantNotes.Count, notes.Count, "release notes versions " + lang);
            for (int i = 0; i < Math.Min(notes.Count, wantNotes.Count); i++)
            {
                Eq((string)wantNotes[i]!["version"]!, notes[i].Version, $"release notes {i} version");
                Eq(string.Join("\n", wantNotes[i]!["items"]!.AsArray().Select(x => (string)x![lang]!)), string.Join("\n", notes[i].Items), $"release notes {i} items {lang}");
            }
            Eq((string)texts["usage_notice"]![lang]!, AppInfo.TkUsageNotice(en), "usage notice " + lang);   // V1.0.0: the Tk notice is kept as it was; Leaf shows its own (the user 2026-12-28)
            Eq((string)texts["support_ways"]![lang]!, AppInfo.SupportWays(en), "support ways " + lang);
            foreach (var (key, v) in texts["support_reasons"]!.AsObject())
                Eq((string)v![lang]!, AppInfo.SupportReason(key, en), $"support reason {key} {lang}");
            foreach (var c in texts["companion"]!.AsArray())
            {
                var parts = AppInfo.CompanionParts(CompanionFrom413(c!["input"]!), en);
                var want = c["parts"]!.AsArray();
                Eq(string.Join("|", want.Select(x => (string)x![en ? "en" : "text"]! + "#" + (string?)x["tag"])),
                    string.Join("|", parts.Select(x => x.Text + "#" + x.Tag)), $"companion parts {lang} {c["input"]!.ToJsonString()}");
            }
            Eq(string.Join("|", texts["feedback_categories"]!.AsArray().Select(x => (string)x![lang]!)), string.Join("|", AppInfo.FeedbackCategories(en)), "feedback categories " + lang);
        }
    }

    // ------------------------------------------------------------------ fixtures for the screens
    /// <summary>Records in a new folder with a fake clock the test moves.</summary>
    private sealed class Clock413
    {
        public double Now = 1_800_000_000;
    }

    /// <summary>Records in a new folder; the first-launch notice already accepted unless <paramref name="accepted"/>
    /// is false (else the shell would show it over every screen test).</summary>
    private static AppRecords Records413(string tag, Clock413 clock, out string dataDir, bool accepted = true)
    {
        dataDir = NewDir(tag + "-data");
        var c = clock;
        if (accepted)
            File.WriteAllText(Path.Combine(dataDir, "community_preferences.json"),
                "{\"accepted_notice_version\": \"" + AppStore.NoticeVersion + "\", \"accepted_notice_utc\": \"2026-11-20T00:00:00+00:00\"}", new UTF8Encoding(false));
        return new AppRecords(dataDir, () => c.Now);
    }

    private static Control? Find413(Control root, string name) =>
        root.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == name);

    private static string ButtonText413(Control b) => b switch
    {
        ContentControl { Content: string s } => s + "\n" + AllText(b),
        _ => AllText(b),
    };

    private static void SettleHistory413(HistoryViewModel h) => Pump(() => !h.Refreshing, 30);

    /// <summary>A small PDF (the real engine) and a few pictures in a new folder.</summary>
    private static (string Dir, string Pdf, List<string> Pictures) Sources413(string tag, EngineHost engine)
    {
        string dir = NewDir(tag + "-src");
        var made = CollectionSources(dir, engine, pictures: 4, pdf: true, width: 300, height: 420);
        return (dir, made.Single(m => m.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)), made.Where(m => !m.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).ToList());
    }

    // ------------------------------------------------------------------ T108
    /// <summary>T108: the record points of spec 2.2 in the real shell. ① loading a folder records "open" (folder,
    /// pages, sources, mode collection) and counts a document; adding one file records the file, several files the
    /// first one's folder; ① and ② exports record "export" with the page's mode and count pages; 3 exports within 5
    /// minutes raise the support prompt once (then the cooldown); ③ StartFrom with a PDF records "open" with mode edit;
    /// ④ .md and PDF exports record "translate" (the PDF counts a translation export) and the work file nothing, and
    /// only the PDF may raise the prompt; with history off nothing is added but the statistics still count; a locked
    /// history file never stops an export; session start and end count a launch and the time.</summary>
    private static void T108RecordPoints()
    {
        var clock = new Clock413();
        var records = Records413("t108", clock, out string data);
        var engine = RealEngine();
        var (src, pdf, pictures) = Sources413("t108", engine);
        string outDir = NewDir("t108-out");
        var (window, vm, view, page) = OpenCollection(engine, NewDir("t108-shell"), records);
        var reasons = new List<string>();
        vm.SupportPromptRequested += reasons.Add;
        try
        {
            True(ReferenceEquals(records, vm.Records), "the shell keeps the records it was given");
            var c = page.ViewModel;
            Wait(c.SetFolder(src));
            var top = records.History.Items[0];
            Eq("open", top.Kind, "loading a folder records 'open'");
            Eq(src, top.Path, "the folder's path");
            True(top.IsFolder, "a folder record");
            Eq("collection", top.Mode, "mode collection");
            Eq(c.Pages.Count, top.Pages, "pages as listed");
            Eq(c.SourceFiles.Count, top.Sources, "sources as listed");
            Eq(AppInfo.ProductVersion, top.AppVersion, "app version");
            Eq(clock.Now, top.RecordedAt, "recorded at the records' clock");
            Eq(1.0, records.Stats.Counters["documents_opened"], "a document opened");

            clock.Now += 1;
            Wait(c.AddFiles([pictures[0]]));
            Eq(pictures[0], records.History.Items[0].Path, "adding one file records the file");
            True(!records.History.Items[0].IsFolder, "a file record");
            clock.Now += 1;
            string other = NewDir("t108-more");
            var more = CollectionSources(other, engine, pictures: 2, pdf: false, width: 300, height: 420);
            Wait(c.AddFiles(more));
            Eq(other, records.History.Items[0].Path, "adding several files records the first one's folder");
            Eq("open", records.History.Items[0].Kind, "still 'open'");
            Wait(c.SetFolder(src));

            // ① export
            clock.Now += 10;
            c.SetOutput(outDir, "t108");
            Wait(c.Export());
            True(c.LastExport is not null, "exported: " + c.Status);
            var ex = records.History.Items[0];
            Eq("export", ex.Kind, "an export records 'export'");
            Eq(c.LastExport!.Path, ex.Path, "the exported file");
            Eq("collection", ex.Mode, "mode collection");
            Eq(engine.Get()!.Inspect(ex.Path).Pages, ex.Pages, "pages of the PDF");
            Eq(c.SourceFiles.Count, ex.Sources, "sources");
            Eq(1.0, records.Stats.Counters["exports"], "one export counted");
            Eq((double)ex.Pages!, records.Stats.Counters["pages_exported"], "pages counted");
            Eq(0, reasons.Count, "no prompt after one export");

            // ② export (same document, D72): mode repair; the third within 5 minutes raises the prompt once
            vm.Navigate(ShellViewModel.RepairKey);
            Pump(() => true);
            clock.Now += 10;
            Wait(c.Export());
            Eq("repair", records.History.Items[0].Mode, "an export on ② records mode repair");
            Eq(0, reasons.Count, "no prompt after two exports");
            clock.Now += 10;
            Wait(c.Export());
            Pump(() => reasons.Count > 0, 10);
            Eq("many_exports", string.Join(",", reasons), "3 exports within 5 minutes: the prompt, once");
            Eq(3.0, records.Stats.Counters["exports"], "three exports counted");
            view.SupportPrompt?.Close();
            Pump(() => true);
            clock.Now += 10;
            Wait(c.Export());
            Pump(() => true);
            Eq(1, reasons.Count, "within a day: no second prompt (the shown prompt counted)");

            // ③ from a PDF
            clock.Now += 10;
            vm.StartFrom(ShellViewModel.EditKey, pdf);
            Pump(() => c.SourceFiles.Count == 1 && !c.Busy, 60);
            Eq(ShellViewModel.EditKey, vm.CurrentKey, "StartFrom opened ③");
            Eq(pdf, c.SourceFiles.Single(), "③ has the PDF");
            var ed = records.History.Items[0];
            Eq("open", ed.Kind, "③ loading records 'open'");
            Eq(pdf, ed.Path, "③ records the file itself");
            Eq("edit", ed.Mode, "mode edit");
            True(!ed.IsFolder, "a file record");
            Eq(2, ed.Pages, "the PDF's pages");
            Eq(1, ed.Sources, "one source");

            vm.StartFrom(ShellViewModel.CollectionKey, src);
            Pump(() => c.SourceFolder == src && !c.Busy, 60);
            Eq(ShellViewModel.CollectionKey, vm.CurrentKey, "StartFrom opened ①");
            Eq(src, records.History.Items[0].Path, "① records the folder again (moved to the top)");
            Eq(1, records.History.Items.Count(i => i.Kind == "open" && i.Path == src), "one record per path and kind");

            // history off: nothing added, statistics still count
            records.History.SetEnabled(false);
            int before = records.History.Items.Count;
            double exports = records.Stats.Counters["exports"];
            clock.Now += 10;
            Wait(c.Export());
            Eq(before, records.History.Items.Count, "history off: nothing added");
            Eq(exports + 1, records.Stats.Counters["exports"], "history off: the export still counted");
            records.History.SetEnabled(true);

            // a locked history file never stops an export
            string hist = Path.Combine(data, "history.json");
            using (new FileStream(hist, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                clock.Now += 10;
                Wait(c.Export());
                True(c.LastExport is not null && File.Exists(c.LastExport.Path), "export done with the history file locked: " + c.Status);
            }
            True(records.History.Items.Count > 0, "history readable again after the lock");
        }
        finally
        {
            view.SupportPrompt?.Close();
            Close(window, vm);
        }

        // sessions
        var clock2 = new Clock413();
        var r2 = Records413("t108-session", clock2, out _);
        r2.SessionStarted();
        Eq(1.0, r2.Stats.Counters["launches"], "a launch counted");
        clock2.Now += 600;
        r2.SessionEnded();
        Eq(600.0, r2.Stats.Counters["active_seconds"], "the session's time counted");

        // ④: .md and PDF record 'translate', the work file nothing; only the PDF may raise the prompt
        var clock3 = new Clock413();
        var r3 = Records413("t108-tr", clock3, out _);
        string trSrc = NewDir("t108-tr-src"), trOut = NewDir("t108-tr-out");
        string trPdf = "";
        var t = OpenTranslate412("t108tr", () => [trPdf], trOut, () => true, records: r3);
        var reasons3 = new List<string>();
        t.Vm.SupportPromptRequested += reasons3.Add;
        try
        {
            trPdf = BlankPdf412(t.Engine, trSrc, "paper.pdf", 3);
            var tv = t.Page.ViewModel;
            Wait(tv.OpenSources([trPdf]));
            Settle412(t);
            True(tv.Work is not null, "④ opened: " + tv.Status);
            int n0 = r3.History.Items.Count;
            r3.Stats.SetPromptEnabled(true);
            // two PDF exports from ① are not here: make the window full with ④ exports only
            foreach (var (kind, file) in new[] { (TranslateOutput.Markdown, "a.md"), (TranslateOutput.Work, "a.dsptranslate.json"), (TranslateOutput.Markdown, "b.md") })
            {
                clock3.Now += 5;
                Wait(tv.Export(kind, Path.Combine(trOut, file)));
                Settle412(t);
                True(tv.LastExport.Count > 0, $"{kind} written: {tv.Status}");
            }
            var tr = r3.History.Items.Where(i => i.Kind == "translate").ToList();
            Eq(n0 + 2, r3.History.Items.Count, "two .md exports recorded, the work file not");
            True(tr.All(i => i.Path.EndsWith(".md", StringComparison.Ordinal)), "the .md files recorded");
            Eq("translate", tr[0].Mode, "mode translate");
            Eq(0, reasons3.Count, ".md exports never raise the prompt");
            Eq(2.0, r3.Stats.Counters["translation_exports"], "the .md exports counted as translation exports");
            clock3.Now += 5;
            Wait(tv.Export(TranslateOutput.Pdf, Path.Combine(trOut, "t.pdf")));
            Settle412(t, 120);
            True(tv.LastExport.Count > 0, "translated PDF written: " + tv.Status);
            Eq("translate", r3.History.Items[0].Kind, "the translated PDF recorded");
            Eq(tv.LastExport[0], r3.History.Items[0].Path, "its path");
            Pump(() => reasons3.Count > 0, 10);
            Eq("many_exports", string.Join(",", reasons3), "the translated PDF, the third export within 5 minutes, raises the prompt");
            t.View.SupportPrompt?.Close();

            // prompt switch off: never raised
            r3.Stats.SetPromptEnabled(false);
            clock3.Now += 2 * 86400;
            for (int i = 0; i < 3; i++)
            {
                clock3.Now += 5;
                Wait(tv.Export(TranslateOutput.Pdf, Path.Combine(trOut, $"off{i}.pdf")));
                Settle412(t, 120);
            }
            Pump(() => true);
            Eq(1, reasons3.Count, "the prompt switch off: no prompt");
        }
        finally
        {
            t.View.SupportPrompt?.Close();
            Close(t.Window, t.Vm);
        }
    }

    // ------------------------------------------------------------------ T109
    /// <summary>T109: the home page's 最近 row and the history page. 最近: at most 5 PDFs, newest first, one per
    /// path, only existing ones; the name cut at 12 characters (11 + "…"), the full path as the tooltip; the menu's
    /// 開啟 opens ③ with the file and 報告 opens ⑤; a file gone since shows the message and the row refreshes; the
    /// empty and the off texts. History page: the names, search (any case), the kind filter, the switch, the status
    /// line, gone files marked, the buttons' states, 開啟 / 開啟所在資料夾 through the system opener, 用它重新開始,
    /// 從歷史移除, 清除全部歷史 only after yes; English; at 1024 px nothing leaves the page.</summary>
    private static void T109RecentAndHistory()
    {
        var clock = new Clock413();
        var records = Records413("t109", clock, out string data);
        var engine = RealEngine();
        string dir = NewDir("t109-files");
        var pdfs = new List<string>();
        for (int i = 0; i < 7; i++)
            pdfs.Add(BlankPdf412(engine, dir, i == 6 ? "a-very-long-file-name-for-the-row.pdf" : $"doc{i}.pdf", 1 + i % 2));
        string txt = Path.Combine(dir, "plain.txt");
        File.WriteAllText(txt, "x");
        // oldest first: doc0..doc5, then the long name last (newest)
        foreach (string p in pdfs)
        {
            clock.Now += 1;
            records.History.Add("export", p, 1, 1, "collection", AppInfo.ProductVersion, clock.Now);
        }
        clock.Now += 1;
        records.History.Add("open", pdfs[3], 1, 1, "edit", AppInfo.ProductVersion, clock.Now);   // doc3 again: once in 最近
        clock.Now += 1;
        string translated = Path.Combine(dir, "translated.pdf");
        records.History.Add("translate", translated, 1, 1, "translate", AppInfo.ProductVersion, clock.Now);
        records.History.Add("export", txt, null, null, "", AppInfo.ProductVersion, clock.Now + 1);

        var opened = new List<string>();
        var notes = NotesEnv([], out _);
        notes = new NotesEnvironment { DataDirectory = notes.DataDirectory, Engine = engine, Recordings = notes.Recordings, LegacyRootsFile = null, DefaultRoot = notes.DefaultRoot };
        var services = Services(notes, NewDir("t109-shell"), records: records, openInSystem: opened.Add);
        var (window, vm, view) = Open(services);
        try
        {
            // 最近: S6.30 (G5, G7 A) reads 快速存取's record; a translation export and a file that is no PDF are in it too
            var home = view.CurrentPage!;
            string? At(int i) => Find413(home, ShellView.HomeNames.RecentPrefix + i) is { } b ? ToolTip.GetTip(b) as string : null;
            File.WriteAllText(translated, "x");
            foreach (string p in pdfs.Append(pdfs[3]).Append(translated).Append(txt)) vm.Quick.NoteFile(p);
            Pump(() => At(0) == txt && At(1) == translated && At(2) == pdfs[3], 10);
            Eq((txt, translated, pdfs[3]), (At(0), At(1), At(2)), "a translation export and a file that is not a PDF are listed");
            Eq(1, ((MenuFlyout)((Button)Find413(home, ShellView.HomeNames.RecentPrefix + 0)!).Flyout!).Items.OfType<MenuItem>().Count(m => m.IsEnabled), "not a PDF: only 開啟");
            vm.Quick.RemoveRecent(txt);
            vm.Quick.RemoveRecent(translated);
            File.Move(translated, Path.Combine(NewDir("t109-away"), "translated.pdf"));
            Pump(() => At(0) == pdfs[3] && At(4) is not null, 10);
            True(Find413(home, ShellView.HomeNames.Recent) is not null, "最近 row on home");
            Eq(vm.T("recent.label"), (Find413(home, ShellView.HomeNames.RecentLabel) as TextBlock)?.Text, "最近： label");
            var buttons = Enumerable.Range(0, 8).Select(i => Find413(home, ShellView.HomeNames.RecentPrefix + i)).Where(b => b is not null).Cast<Control>().ToList();
            Eq(5, buttons.Count, "at most 5 recent PDFs");
            var expect = new[] { pdfs[3], pdfs[6], pdfs[5], pdfs[4], pdfs[2] };
            for (int i = 0; i < 5; i++)
                Eq(expect[i], ToolTip.GetTip(buttons[i]) as string, $"recent {i}: the full path as the tooltip (newest first, one per path)");
            True(ButtonText413(buttons[1]).Contains("a-very-long…", StringComparison.Ordinal) && !ButtonText413(buttons[1]).Contains("a-very-long-", StringComparison.Ordinal),
                "a long name cut to 11 characters and …: " + ButtonText413(buttons[1]));
            True(ButtonText413(buttons[0]).Contains("doc3.pdf", StringComparison.Ordinal), "a short name whole");
            foreach (var b in buttons)
                True(b is Button { Flyout: MenuFlyout } && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(b)), "each recent PDF is a button with a menu and a name");
            var menu = (MenuFlyout)((Button)buttons[0]).Flyout!;
            var items = menu.Items.OfType<MenuItem>().ToList();
            True(items.Count >= 3 && !items[0].IsEnabled && (items[0].Header as string ?? "").Contains("doc3.pdf", StringComparison.Ordinal), "menu: the file name first, greyed");
            var openItem = items.Single(m => m.Name == ShellView.HomeNames.RecentOpen);
            var reportItem = items.Single(m => m.Name == ShellView.HomeNames.RecentReport);
            Eq(vm.T("recent.open"), openItem.Header as string, "開啟 item");
            Eq(vm.T("recent.report"), reportItem.Header as string, "報告 item");

            // 設定 → 關於 → 說明… (D169 A)
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            var aboutHelp = view.CurrentPage!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AboutHelp");
            aboutHelp.BringIntoView();
            Pump(() => true);
            MouseClick(window, aboutHelp);
            Pump(() => vm.CurrentKey == ShellViewModel.HelpKey, 10);
            Eq(ShellViewModel.HelpKey, vm.CurrentKey, "關於's 說明… opens the help page");
            vm.Navigate(ShellViewModel.Home);
            Pump(() => Find413(view.CurrentPage!, ShellView.HomeNames.RecentPrefix + 0) is not null, 10);
            menu = (MenuFlyout)((Button)Find413(view.CurrentPage!, ShellView.HomeNames.RecentPrefix + 0)!).Flyout!;
            openItem = menu.Items.OfType<MenuItem>().Single(m => m.Name == ShellView.HomeNames.RecentOpen);

            // 開啟: ③ with the file
            openItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => vm.CurrentKey == ShellViewModel.EditKey && vm.Collection is { Busy: false, SourceFiles.Count: 1 }, 60);
            Eq(pdfs[3], vm.Collection!.SourceFiles.Single(), "最近 開啟 opened ③ with the file");

            // 報告: ⑤ with the file
            vm.Navigate(ShellViewModel.Home);
            Pump(() => Find413(view.CurrentPage!, ShellView.HomeNames.RecentPrefix + 0) is not null, 10);
            var rmenu = (MenuFlyout)((Button)Find413(view.CurrentPage!, ShellView.HomeNames.RecentPrefix + 1)!).Flyout!;
            rmenu.Items.OfType<MenuItem>().Single(m => m.Name == ShellView.HomeNames.RecentReport).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => vm.CurrentKey == ShellViewModel.ReportKey && vm.Report is { Busy: false } && vm.Report.Slides.Count > 0, 60);
            Eq(1, vm.Report!.Slides.Count, "最近 報告 opened ⑤ with the file (one page)");
            if (view.CurrentPage is DuplexScanPDF.Shell.UI.Report.ReportPage rp && rp.Window is { } rw) { rw.Close(); Pump(() => true); }

            // a file gone since: the message, then the row refreshes
            vm.Navigate(ShellViewModel.Home);
            Pump(() => Find413(view.CurrentPage!, ShellView.HomeNames.RecentPrefix + 0) is not null, 10);
            Directory.CreateDirectory(Path.Combine(_temp, "_to_delete"));
            File.Move(pdfs[5], Path.Combine(_temp, "_to_delete", "doc5-" + Guid.NewGuid().ToString("N")[..6] + ".pdf"));
            var gone = (Button)Find413(view.CurrentPage!, ShellView.HomeNames.RecentPrefix + 2)!;
            Eq(pdfs[5], ToolTip.GetTip(gone) as string, "the third one is doc5");
            ((MenuFlyout)gone.Flyout!).Items.OfType<MenuItem>().Single(m => m.Name == ShellView.HomeNames.RecentOpen).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => true);
            Eq(ShellViewModel.Home, vm.CurrentKey, "a missing file opens nothing");
            True(AllText(view.CurrentPage!).Contains(string.Format(vm.T("recent.missing"), pdfs[5]), StringComparison.Ordinal)
                 || Find413(view.CurrentPage!, ShellView.HomeNames.RecentMessage) is TextBlock { Text: { } msg } && msg.Contains(pdfs[5], StringComparison.Ordinal),
                "the missing-file message names the path");
            Pump(() => Enumerable.Range(0, 8).All(i => ToolTip.GetTip(Find413(view.CurrentPage!, ShellView.HomeNames.RecentPrefix + i) ?? new Border()) as string != pdfs[5]), 10);
            Eq(pdfs[1], ToolTip.GetTip(Find413(view.CurrentPage!, ShellView.HomeNames.RecentPrefix + 4)!) as string, "the row refreshed (doc1 moves up)");

            // history page
            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => true);
            var hp = view.CurrentPage as HistoryPage ?? throw new InvalidOperationException("history page not shown: " + view.CurrentPage?.Name);
            var h = hp.ViewModel;
            True(ReferenceEquals(h, vm.History), "the shell keeps the page's view model");
            SettleHistory413(h);
            var names = hp.GetVisualDescendants().OfType<Control>().Select(x => x.Name).Where(n => n is not null).ToHashSet();
            foreach (string name in new[]
                     {
                         HistoryPage.Names.Search, HistoryPage.Names.Kind, HistoryPage.Names.Enabled, HistoryPage.Names.Table, HistoryPage.Names.Status,
                         HistoryPage.Names.Open, HistoryPage.Names.Folder, HistoryPage.Names.Reuse, HistoryPage.Names.Remove, HistoryPage.Names.Clear,
                         HistoryPage.Names.Note,
                     })
                True(names.Contains(name), "control " + name);
            True(Named<Control>(hp, HistoryPage.Names.Search) is TextBox && Named<Control>(hp, HistoryPage.Names.Kind) is ComboBox, "search box and kind list");
            Eq(vm.T("history.note"), Named<TextBlock>(hp, HistoryPage.Names.Note).Text, "the note");
            int all = records.History.Items.Count;
            Eq(all, h.Rows.Count, "every record listed");
            int goneCount = h.Rows.Count(x => x.Item.Exists == false);
            Eq(2, goneCount, "doc5 and translated.pdf are gone");
            Eq(string.Format(vm.T("history.count"), all) + string.Format(vm.T("history.count.missing"), 2), h.Status, "status line");
            Eq(h.Status, Named<TextBlock>(hp, HistoryPage.Names.Status).Text, "status shown");
            var goneRow = h.Rows.First(x => x.Item.Path == pdfs[5]);
            True(goneRow.NameText.Contains(vm.T("history.gone"), StringComparison.Ordinal), "a gone file is marked: " + goneRow.NameText);
            var okRow = h.Rows.First(x => x.Item.Path == pdfs[0]);
            Eq(vm.T("history.kind.export"), okRow.KindText, "kind text");
            Eq(AppStore.HumanSize(new FileInfo(pdfs[0]).Length), okRow.SizeText, "size text");
            True(Find413(hp, HistoryPage.Names.RowPrefix + 0) is not null, "rows shown");

            // search and filter
            h.Search = "DOC1";
            Pump(() => true);
            Eq(pdfs[1], h.Rows.Single().Item.Path, "search, any case");
            h.Search = "";
            h.KindIndex = HistoryViewModel.KindFilters.ToList().IndexOf("open");
            Pump(() => true);
            Eq(pdfs[3], h.Rows.Single().Item.Path, "kind filter: open");
            h.KindIndex = 0;
            Pump(() => true);
            SettleHistory413(h);
            Eq(all, h.Rows.Count, "all again");

            // buttons
            h.Selected = null;
            True(!h.CanOpen && !h.CanOpenFolder && !h.CanReuse, "nothing selected: open, folder and reuse off");
            h.Selected = goneRow is null ? null : h.Rows.First(x => x.Item.Path == pdfs[5]);
            True(!h.CanOpen && !h.CanReuse && h.CanRemove, "a gone file: open and reuse off, remove on");
            Eq(string.Format(vm.T("history.missing.file"), pdfs[5]), h.Open(), "opening a gone file: the message");
            h.Selected = h.Rows.First(x => x.Item.Path == pdfs[0]);
            True(h.CanOpen && h.CanOpenFolder && h.CanReuse && h.CanRemove, "an existing file: every button on");
            Pump(() => true);
            True(Named<Control>(hp, HistoryPage.Names.Open).IsEffectivelyEnabled, "開啟 enabled on the page");
            MouseClick(window, Named<Control>(hp, HistoryPage.Names.Open));
            Eq(pdfs[0], opened.LastOrDefault(), "開啟 opens the file with the system program");
            MouseClick(window, Named<Control>(hp, HistoryPage.Names.Folder));
            Eq(dir, opened.LastOrDefault(), "開啟所在資料夾 opens its folder");
            Eq((ShellViewModel.EditKey, pdfs[0]), h.Reuse(), "用它重新開始 with a file: ③");

            // remove, clear (asks first)
            h.Remove();
            Pump(() => true);
            Eq(all - 1, records.History.Items.Count, "removed from history");
            True(File.Exists(pdfs[0]), "the file itself is kept");
            var asked = new List<string>();
            bool yes = false;
            hp.Confirm = q => { asked.Add(q); return Task.FromResult(yes); };
            MouseClick(window, Named<Control>(hp, HistoryPage.Names.Clear));
            Pump(() => true);
            Eq(vm.T("history.clear.ask"), asked.SingleOrDefault(), "清除全部歷史 asks first");
            Eq(all - 1, records.History.Items.Count, "no: nothing cleared");
            yes = true;
            MouseClick(window, Named<Control>(hp, HistoryPage.Names.Clear));
            Pump(() => records.History.Items.Count == 0, 5);
            Eq(0, h.Rows.Count, "yes: cleared");
            True(pdfs.Where((_, i) => i != 5).All(File.Exists), "no file deleted");

            // the switch; folder reuse
            h.Enabled = false;
            Pump(() => true);
            True(!records.History.Enabled, "記錄歷史 off writes the file");
            Eq(string.Format(vm.T("history.count"), 0) + vm.T("history.count.off"), h.Status, "status says nothing is recorded");
            h.Enabled = true;
            records.History.Add("open", dir, 6, 6, "repair", AppInfo.ProductVersion, clock.Now + 5);
            h.Refresh();
            SettleHistory413(h);
            h.Selected = h.Rows.Single();
            Eq((ShellViewModel.RepairKey, dir), h.Reuse(), "用它重新開始 with a folder: the recorded mode");
            hp.ReuseRequested?.Invoke(ShellViewModel.CollectionKey, dir);
            Pump(() => vm.CurrentKey == ShellViewModel.CollectionKey && vm.Collection is { Busy: false } && vm.Collection.SourceFolder == dir, 60);
            Eq(dir, vm.Collection!.SourceFolder, "ReuseRequested starts ① with the folder");

            // home texts: off and empty
            records.History.Clear();
            records.History.SetEnabled(false);
            vm.Navigate(ShellViewModel.Home);
            Pump(() => Find413(view.CurrentPage!, ShellView.HomeNames.RecentEmpty) is TextBlock { Text.Length: > 0 }, 10);
            Eq(vm.T("recent.off"), ((TextBlock)Find413(view.CurrentPage!, ShellView.HomeNames.RecentEmpty)!).Text, "最近 when history is off");
            records.History.SetEnabled(true);
            vm.Quick.ClearHistory();
            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => true);
            vm.Navigate(ShellViewModel.Home);
            Pump(() => Find413(view.CurrentPage!, ShellView.HomeNames.RecentEmpty) is TextBlock { Text: { } t } && t == vm.T("recent.none"), 10);
            Eq(vm.T("recent.none"), ((TextBlock)Find413(view.CurrentPage!, ShellView.HomeNames.RecentEmpty)!).Text, "最近 with nothing yet");
        }
        finally { Close(window, vm); }

        // English, and 1024 px wide
        var clock2 = new Clock413();
        var r2 = Records413("t109-en", clock2, out _);
        for (int i = 0; i < 30; i++) r2.History.Add("export", Path.Combine(dir, $"wide-{i:00}-a-rather-long-name-of-a-file.pdf"), 3, 2, "edit", AppInfo.ProductVersion, clock2.Now + i);
        string shell2 = NewDir("t109-en-shell");
        new ShellSettings { DataDirectory = shell2 }.SaveLanguageChoice(ShellText.En);
        var (w2, vm2, view2) = Open(Services(NotesEnv([], out _), shell2, records: r2));
        try
        {
            w2.Width = 1024;
            w2.Height = 640;
            vm2.Navigate(ShellViewModel.HistoryKey);
            Pump(() => true);
            var hp2 = (HistoryPage)view2.CurrentPage!;
            SettleHistory413(hp2.ViewModel);
            Pump(() => true);
            Eq("History", ShellText.Get(ShellText.En, "nav.history"), "English nav entry");
            Eq(ShellText.Get(ShellText.En, "history.note"), Named<TextBlock>(hp2, HistoryPage.Names.Note).Text, "English note");
            Eq(string.Format(ShellText.Get(ShellText.En, "history.count"), 30) + string.Format(ShellText.Get(ShellText.En, "history.count.missing"), 30), hp2.ViewModel.Status, "English status");
            True(!AllText(hp2).Any(ch => ch >= 0x4E00 && ch <= 0x9FFF), "no Chinese on the English history page");
            InsideWidth(view2, new[] { HistoryPage.Names.Search, HistoryPage.Names.Kind, HistoryPage.Names.Enabled, HistoryPage.Names.Open, HistoryPage.Names.Folder,
                HistoryPage.Names.Reuse, HistoryPage.Names.Remove, HistoryPage.Names.Clear, HistoryPage.Names.Status }.Select(n => Named<Control>(hp2, n)), "history at 1024 px");
            foreach (string n in new[] { HistoryPage.Names.Open, HistoryPage.Names.Clear })
            {
                var b = Named<Control>(hp2, n);
                var box = b.TranslatePoint(new Point(0, b.Bounds.Height), view2);
                True(box is { } p && p.Y <= view2.Bounds.Height + 1, $"{n} not below the window at 640 px");
            }
            vm2.Navigate(ShellViewModel.Home);
            Pump(() => Find413(view2.CurrentPage!, ShellView.HomeNames.RecentLabel) is not null, 10);
            Eq("Recent:", (Find413(view2.CurrentPage!, ShellView.HomeNames.RecentLabel) as TextBlock)?.Text, "English 最近 label");
        }
        finally { Close(w2, vm2); }
    }

    // ------------------------------------------------------------------ T110
    private sealed record Help413(Window Window, HelpPage Page, HelpServices Services, List<string> Copied, List<string> Folders, string Draft);

    private static Help413 OpenHelp413(AppRecords? records, bool english, string tag)
    {
        var copied = new List<string>();
        var folders = new List<string>();
        string draft = Path.Combine(NewDir(tag + "-draft"), "feedback.json");
        var services = new HelpServices
        {
            Text = k => ShellText.Get(english ? ShellText.En : ShellText.Zh, k),
            English = english,
            Records = records,
            Version = AppInfo.ProductVersion,
            UiLanguage = english ? "en-US" : "zh-TW",
            SystemLanguage = "zh-TW",
            EngineStatus = () => "ENGINE_NOT_FOUND",
            AlgoStatus = () => null,
            CopyText = s => { copied.Add(s); return Task.CompletedTask; },
            OpenFolder = folders.Add,
            PickFeedbackFile = () => Task.FromResult<string?>(draft),
        };
        var page = new HelpPage(services);
        var window = new Window { Width = 1024, Height = 640, Content = page };
        window.Show();
        Pump(() => true);
        page.ShowFeedback = w => w.Show();
        return new Help413(window, page, services, copied, folders, draft);
    }

    /// <summary>The text of a named read-only text (TextBlock, SelectableTextBlock or a read-only TextBox).</summary>
    private static string Text413(Control root, string name) => Named<Control>(root, name) switch
    {
        TextBox tb => tb.Text ?? "",
        TextBlock b => b.Text ?? string.Concat(b.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(x => x.Text) ?? []),
        var c => AllText(c),
    };

    /// <summary>T110: the help page. Four tabs; the version tab has the version, build, the Leaf notes and the Tk
    /// version's notes; the licence tab the usage notice, every third-party item and the note; the statistics tab the
    /// nine values from the records, the switches write the file and 重設統計 asks first; the support tab the support
    /// ways; the tools copy diagnostics with no path, user or computer name, and open the log and settings folders;
    /// the feedback window copies and saves a draft with the Tk keys and sends nothing; an English page has no
    /// Chinese; looking at the pages writes nothing.</summary>
    private static void T110HelpPage()
    {
        var clock = new Clock413 { Now = 1_700_000_000 };
        var records = Records413("t110", clock, out string data);
        records.Stats.StartSession(1_700_000_000);
        records.Stats.DocumentOpened(1_700_000_010);
        records.Stats.RecordExport(12, "pdf", 1_700_000_100);
        records.Stats.RecordExport(1, "translation", 1_700_000_200);
        records.Stats.EndSession(1_700_000_000 + 3 * 3600 + 5 * 60);
        var filesBefore = Directory.GetFiles(data).ToDictionary(f => f, Sha);
        foreach (bool en in new[] { false, true })
        {
            var h = OpenHelp413(records, en, "t110" + (en ? "en" : "zh"));
            var page = h.Page;
            string L(string k) => h.Services.Text(k);
            try
            {
                var names = page.GetVisualDescendants().OfType<Control>().Select(x => x.Name).Where(n => n is not null).ToHashSet();
                foreach (string name in new[]
                         {
                             HelpPage.Names.Tabs, HelpPage.Names.TabVersion, HelpPage.Names.TabLicence, HelpPage.Names.TabStats, HelpPage.Names.TabSupport,
                             HelpPage.Names.Feedback, HelpPage.Names.Diagnostics, HelpPage.Names.Logs, HelpPage.Names.Settings,
                         })
                    True(names.Contains(name), "control " + name);
                var tabs = Named<TabControl>(page, HelpPage.Names.Tabs);
                Eq(4, tabs.ItemCount, "four tabs");

                // version
                page.SelectTab(0);
                Pump(() => true);
                string version = Text413(page, HelpPage.Names.VersionText);
                True(version.Contains(AppInfo.ProductVersion, StringComparison.Ordinal) && version.Contains(AppInfo.Build.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), "version and build");
                foreach (var (v, items) in AppInfo.LeafReleaseNotes(en))   // V1.0.0 (R6 A): only V1.0.0's note is shown
                {
                    True(version.Contains(v, StringComparison.Ordinal), "release notes version " + v);
                    foreach (string item in items) True(version.Contains(AppInfo.OnScreen(item, en), StringComparison.Ordinal), "release notes item " + item);
                }

                // licence
                page.SelectTab(1);
                Pump(() => true);
                string licence = Text413(page, HelpPage.Names.LicenceText);
                True(licence.Contains(AppInfo.OnScreen(AppInfo.UsageNotice(en), en), StringComparison.Ordinal), "the usage notice");
                True(!licence.Contains("DuplexScanPDF", StringComparison.Ordinal), "Leaf on screen (D64 A)");
                foreach (var tp in AppInfo.ThirdParty)
                {
                    True(licence.Contains(en ? tp.NameEn : tp.Name, StringComparison.Ordinal) && licence.Contains(en ? tp.LicenceEn : tp.Licence, StringComparison.Ordinal),
                        "third-party item " + tp.NameEn);
                }
                True(licence.Contains(AppInfo.ThirdPartyNote(en), StringComparison.Ordinal), "the third-party note");

                // statistics
                page.SelectTab(2);
                Pump(() => true);
                var comp = records.Stats.Companion(clock.Now);
                var values = Enumerable.Range(0, 9).Select(i => Text413(page, HelpPage.Names.StatPrefix + i)).ToList();
                Eq(AppStore.Iso(1_700_000_000), values[0], "第一次使用");
                Eq("1", values[2], "啟動次數");
                Eq(AppStore.FormatDuration(3 * 3600 + 5 * 60, en), values[3], "使用時間");
                Eq("1", values[4], "開啟的文件");
                Eq("1", values[5], "匯出 PDF");
                Eq("12", values[6], "匯出頁數");
                Eq("1", values[7], "翻譯匯出");
                Eq("0", values[8], "同步的其他電腦");
                Eq(comp.Exports.ToString(System.Globalization.CultureInfo.InvariantCulture), values[5], "values from the records");
                var statsOn = Named<CheckBox>(page, HelpPage.Names.StatsOn);
                var promptOn = Named<CheckBox>(page, HelpPage.Names.PromptOn);
                True(statsOn.IsChecked == true && promptOn.IsChecked == true, "both switches on");
                if (!en)
                {
                    var asked = new List<string>();
                    page.Confirm = q => { asked.Add(q); return Task.FromResult(false); };
                    MouseClick(h.Window, Named<Control>(page, HelpPage.Names.StatsReset));
                    Pump(() => true);
                    Eq(L("stats.reset.ask"), asked.SingleOrDefault(), "重設統計 asks first");
                    Eq(1.0, records.Stats.Counters["exports"], "no: nothing reset");
                    var files = Directory.GetFiles(data).ToDictionary(f => f, Sha);
                    Eq(string.Join(",", filesBefore.Select(kv => kv.Key + kv.Value)), string.Join(",", files.Select(kv => kv.Key + kv.Value)), "looking at the help page wrote nothing");

                    MouseClick(h.Window, promptOn);
                    Pump(() => true);
                    True(!records.Stats.PromptEnabled && ReadJson413(records.Stats.FilePath)["prompt"]!["enabled"]!.GetValue<bool>() == false, "the prompt switch writes the file");
                    MouseClick(h.Window, promptOn);
                    Pump(() => true);
                    True(records.Stats.PromptEnabled, "the prompt switch back on");
                    filesBefore = Directory.GetFiles(data).ToDictionary(f => f, Sha);
                }

                // support
                page.SelectTab(3);
                Pump(() => true);
                True(Text413(page, HelpPage.Names.SupportText).Contains(AppInfo.OnScreen(AppInfo.SupportWays(en), en), StringComparison.Ordinal), "the support ways");
                True(Named<Control>(page, HelpPage.Names.SupportFeedback).IsEffectivelyVisible && Named<Control>(page, HelpPage.Names.SupportStats).IsEffectivelyVisible, "support buttons");
                MouseClick(h.Window, Named<Control>(page, HelpPage.Names.SupportStats));
                Pump(() => true);
                Eq(2, tabs.SelectedIndex, "詳細使用統計 goes to the statistics tab");

                // tools
                MouseClick(h.Window, Named<Control>(page, HelpPage.Names.Diagnostics));
                Pump(() => h.Copied.Count > 0, 5);
                string diag = h.Copied.Last();
                True(diag.Contains(AppInfo.ProductVersion, StringComparison.Ordinal) && diag.Contains("ENGINE_NOT_FOUND", StringComparison.Ordinal), "diagnostics: version and engine status");
                foreach (string bad in new[] { Environment.UserName, Environment.MachineName, data, _temp, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ":\\" })
                    True(!diag.Contains(bad, StringComparison.OrdinalIgnoreCase), "diagnostics free of " + (bad.Length > 3 ? "a private value" : bad));
                MouseClick(h.Window, Named<Control>(page, HelpPage.Names.Logs));
                MouseClick(h.Window, Named<Control>(page, HelpPage.Names.Settings));
                Pump(() => true);
                Eq(AppStore.LogDir(records.DataDir) + "|" + records.DataDir, string.Join("|", h.Folders.TakeLast(2)), "log and settings folders");
                InsideWidth(page, new[] { HelpPage.Names.Feedback, HelpPage.Names.Diagnostics, HelpPage.Names.Logs, HelpPage.Names.Settings }.Select(n => Named<Control>(page, n)), "help tools at 1024 px");
                if (en)
                {
                    foreach (int i in new[] { 0, 2, 3 })
                    {
                        page.SelectTab(i);
                        Pump(() => true);
                        string all = AllText(page) + Text413(page, i == 0 ? HelpPage.Names.VersionText : i == 3 ? HelpPage.Names.SupportText : HelpPage.Names.StatPrefix + 3);
                        True(!all.Any(ch => ch >= 0x4E00 && ch <= 0x9FFF), $"no Chinese on English help tab {i}");
                    }
                }

                // feedback
                MouseClick(h.Window, Named<Control>(page, HelpPage.Names.Feedback));
                Pump(() => page.Feedback is { IsVisible: true }, 5);
                var fw = page.Feedback!;
                var category = Named<ComboBox>(fw, FeedbackWindow.Names.Category);
                Eq(string.Join("|", AppInfo.FeedbackCategories(en)), string.Join("|", category.Items.Select(x => x?.ToString())), "feedback categories");
                True(Named<CheckBox>(fw, FeedbackWindow.Names.Attach).IsChecked == true, "附上診斷資訊 checked");
                int copiedBefore = h.Copied.Count;
                MouseClick(fw, Named<Control>(fw, FeedbackWindow.Names.Copy));
                Pump(() => true);
                Eq(copiedBefore, h.Copied.Count, "empty text: nothing copied");
                True(AllText(fw).Contains(L("feedback.empty"), StringComparison.Ordinal), "asks for text first");
                category.SelectedIndex = 2;
                Named<TextBox>(fw, FeedbackWindow.Names.Body).Text = "測試意見 test";
                MouseClick(fw, Named<Control>(fw, FeedbackWindow.Names.Copy));
                Pump(() => h.Copied.Count > copiedBefore, 5);
                // community_ui copy_feedback: "[category] DuplexScanPDF version\ndescription" + "\n\n---\n" + diagnostics
                string copiedText = h.Copied.Last();
                True(copiedText.StartsWith($"[{AppInfo.FeedbackCategories(en)[2]}] DuplexScanPDF {AppInfo.ProductVersion}\n測試意見 test\n\n---\n", StringComparison.Ordinal)
                     && copiedText.Contains("ENGINE_NOT_FOUND", StringComparison.Ordinal), "copied text as the Tk version, diagnostics attached: " + copiedText);
                True(AllText(fw).Contains(L("feedback.copied"), StringComparison.Ordinal), "copied message");
                MouseClick(fw, Named<Control>(fw, FeedbackWindow.Names.Save));
                Pump(() => File.Exists(h.Draft), 5);
                var saved = ReadJson413(h.Draft);
                Eq("build,category,created_utc,description,diagnostics,version", string.Join(",", saved.Select(kv => kv.Key).Order(StringComparer.Ordinal)), "draft keys (Tk)");
                Eq(AppInfo.FeedbackCategories(en)[2], (string?)saved["category"], "category");
                Eq("測試意見 test", (string?)saved["description"], "description");
                Eq(AppInfo.ProductVersion, (string?)saved["version"], "version");
                Eq(AppInfo.Build, (int?)saved["build"], "build");
                True(DateTimeOffset.TryParse((string?)saved["created_utc"], out var created) && created.Offset == TimeSpan.Zero, "created_utc in UTC");
                File.Delete(h.Draft);
                MouseClick(fw, Named<CheckBox>(fw, FeedbackWindow.Names.Attach));
                MouseClick(fw, Named<Control>(fw, FeedbackWindow.Names.Copy));
                Pump(() => true);
                True(!h.Copied.Last().Contains("---", StringComparison.Ordinal), "unticked: no diagnostics copied");
                MouseClick(fw, Named<Control>(fw, FeedbackWindow.Names.Save));
                Pump(() => File.Exists(h.Draft), 5);
                saved = ReadJson413(h.Draft);
                True(!saved.ContainsKey("diagnostics") && (string?)saved["description"] == "測試意見 test", "saved draft without diagnostics when unticked");
                True(AllText(fw).Contains(L("feedback.saved"), StringComparison.Ordinal), "saved message");
                MouseClick(fw, Named<Control>(fw, FeedbackWindow.Names.Close));
                Pump(() => !fw.IsVisible, 5);
            }
            finally { h.Window.Close(); Pump(() => true); }
        }

        // no records: zeros, switches off
        var h0 = OpenHelp413(null, false, "t110none");
        try
        {
            h0.Page.SelectTab(2);
            Pump(() => true);
            Eq("0", Text413(h0.Page, HelpPage.Names.StatPrefix + 2), "no records: zero launches");
            Eq("—", Text413(h0.Page, HelpPage.Names.StatPrefix + 0), "no records: first use '—' (Tk)");
            True(!Named<Control>(h0.Page, HelpPage.Names.StatsOn).IsEffectivelyEnabled && !Named<Control>(h0.Page, HelpPage.Names.PromptOn).IsEffectivelyEnabled, "no records: switches disabled");
        }
        finally { h0.Window.Close(); Pump(() => true); }

        // Diagnostics.Text itself
        string d = Diagnostics.Text("V0.10.1", "100100", "zh-TW", "en-US", null, "ALGO_NOT_FOUND");
        // S5.1f (R3 A): the Python service line is now "algorithms built in" (no Python status to report)
        foreach (string part in new[] { "V0.10.1", "100100", "zh-TW", "en-US", "algorithms built in", ".NET" })
            True(d.Contains(part, StringComparison.Ordinal), "diagnostics line " + part);
        True(!d.Contains("Python", StringComparison.Ordinal), "diagnostics names no Python service");
        True(!d.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase) && !d.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase), "no user or computer name");
    }

    // ------------------------------------------------------------------ T111
    /// <summary>T111: the support prompt and the first-launch notice in the shell. Three PDF exports within 5 minutes
    /// show the prompt window (reason text, companion line, the buttons) and count it; ticking 7 天內不要再提醒 then 關閉
    /// snoozes 7 days; 了解更多 opens the help page on 支持作者. The notice shows when not accepted (records present),
    /// 同意並開始 is enabled only after ticking, accepting writes the version and the time and keeps the file's other keys;
    /// declining closes Leaf's window; once accepted it is not shown again.</summary>
    private static void T111PromptAndNotice()
    {
        var clock = new Clock413();
        var records = Records413("t111", clock, out string data);
        True(records.Community.NoticeAccepted, "the helper's acceptance is read");
        var (window, vm, view) = Open(Services(NotesEnv([], out _), NewDir("t111-shell"), records: records));
        try
        {
            Pump(() => true);
            True(view.Notice is null, "an accepted notice is not shown");
            records.Stats.StartSession(clock.Now - 1000);
            string pdf = Path.Combine(NewDir("t111-out"), "x.pdf");
            File.WriteAllBytes(pdf, [0x25, 0x50, 0x44, 0x46]);
            for (int i = 0; i < 3; i++)
            {
                clock.Now += 10;
                vm.Record(new ActivityRecord("export", pdf, 4, 2, ShellViewModel.CollectionKey));
            }
            Pump(() => view.SupportPrompt is { IsVisible: true }, 5);
            var w = view.SupportPrompt!;
            Eq(1.0, ReadJson413(records.Stats.FilePath)["prompt"]!["shown"]!.GetValue<double>(), "showing it counts");
            Eq(AppInfo.SupportReason("many_exports", false), Text413(w, SupportPromptWindow.Names.Reason), "reason text");
            True(AllText(w).Contains(string.Format(vm.T("prompt.companion"), 1, 3, 12), StringComparison.Ordinal), "companion line: " + AllText(w));
            foreach (string n in new[] { SupportPromptWindow.Names.Snooze, SupportPromptWindow.Names.More, SupportPromptWindow.Names.Feedback, SupportPromptWindow.Names.Close })
                True(Named<Control>(w, n).IsEffectivelyVisible, "prompt control " + n);
            MouseClick(w, Named<CheckBox>(w, SupportPromptWindow.Names.Snooze));
            MouseClick(w, Named<Control>(w, SupportPromptWindow.Names.Close));
            Pump(() => !w.IsVisible, 5);
            Eq(clock.Now + 7 * 86400, ReadJson413(records.Stats.FilePath)["prompt"]!["snooze_until"]!.GetValue<double>(), "ticked then closed: snoozed 7 days");
            True(view.SupportPrompt is null || !view.SupportPrompt.IsVisible, "prompt gone");

            // 了解更多: a new prompt (after the snooze and the cooldown) opens help on 支持作者
            clock.Now += 8 * 86400;
            for (int i = 0; i < 3; i++)
            {
                clock.Now += 10;
                vm.Record(new ActivityRecord("export", pdf, 1, 1, ShellViewModel.EditKey));
            }
            Pump(() => view.SupportPrompt is { IsVisible: true }, 5);
            var w2 = view.SupportPrompt!;
            MouseClick(w2, Named<Control>(w2, SupportPromptWindow.Names.More));
            Pump(() => vm.CurrentKey == ShellViewModel.HelpKey && !w2.IsVisible, 5);
            var help = view.CurrentPage as HelpPage ?? throw new InvalidOperationException("help page not shown");
            Pump(() => true);
            Eq(3, Named<TabControl>(help, HelpPage.Names.Tabs).SelectedIndex, "了解更多 opens 支持作者");

            // not an export kind that prompts: a 'translate' record with Prompt false never shows it
            clock.Now += 2 * 86400;
            for (int i = 0; i < 3; i++)
            {
                clock.Now += 10;
                vm.Record(new ActivityRecord("translate", pdf, 1, 1, ShellViewModel.TranslateKey, Prompt: false));
            }
            Pump(() => true);
            True(view.SupportPrompt is null || !view.SupportPrompt.IsVisible, "Prompt false: no window");
        }
        finally
        {
            view.SupportPrompt?.Close();
            Close(window, vm);
        }

        // the notice
        var clock2 = new Clock413();
        var r2 = Records413("t111-notice", clock2, out string data2, accepted: false);
        string prefsFile = Path.Combine(data2, "community_preferences.json");
        WriteJson413(prefsFile, new JsonObject { ["ui_language"] = "zh-TW", ["other"] = 5 });
        True(!r2.Community.NoticeAccepted, "not accepted yet");
        var (w3, vm3, view3) = Open(Services(NotesEnv([], out _), NewDir("t111-n-shell"), records: r2));
        try
        {
            Pump(() => view3.Notice is { IsVisible: true }, 5);
            var n = view3.Notice!;
            True(Text413(n, NoticeWindow.Names.Text).Contains(AppInfo.OnScreen(AppInfo.UsageNotice(false), false), StringComparison.Ordinal), "the notice shows the usage notice");
            var accept = Named<Control>(n, NoticeWindow.Names.Accept);
            True(!accept.IsEffectivelyEnabled, "同意並開始 off until ticked");
            MouseClick(n, Named<CheckBox>(n, NoticeWindow.Names.Check));
            Pump(() => true);
            True(accept.IsEffectivelyEnabled, "同意並開始 on after ticking");
            MouseClick(n, accept);
            Pump(() => !n.IsVisible, 5);
            True(n.Accepted && r2.Community.NoticeAccepted, "accepted");
            var prefs = ReadJson413(prefsFile);
            Eq(AppStore.NoticeVersion, (string?)prefs["accepted_notice_version"], "version written");
            True(DateTimeOffset.TryParse((string?)prefs["accepted_notice_utc"], out var when) && when.Offset == TimeSpan.Zero && ((string)prefs["accepted_notice_utc"]!).Contains("+00:00", StringComparison.Ordinal),
                "time written as ISO 8601 with +00:00");
            Eq("zh-TW", (string?)prefs["ui_language"], "other keys kept");
            Eq(5, (int?)prefs["other"], "other keys kept (2)");
            True(w3.IsVisible, "Leaf keeps running after accepting");
        }
        finally { view3.Notice?.Close(); Close(w3, vm3); }

        var (w4, vm4, view4) = Open(Services(NotesEnv([], out _), NewDir("t111-n2-shell"), records: r2));
        try
        {
            Pump(() => true);
            True(view4.Notice is null, "accepted: not shown again");
        }
        finally { Close(w4, vm4); }

        // declining closes Leaf's window
        var r3 = Records413("t111-decline", new Clock413(), out _, accepted: false);
        var vm5 = new ShellViewModel(Services(NotesEnv([], out _), NewDir("t111-d-shell"), records: r3));
        var view5 = new ShellView(vm5);
        var w5 = new Window { Width = 1280, Height = 820, Content = view5 };
        bool closedLeaf = false;
        w5.Closed += (_, _) => closedLeaf = true;
        w5.Show();
        try
        {
            Pump(() => view5.Notice is { IsVisible: true }, 5);
            var n5 = view5.Notice!;
            MouseClick(n5, Named<Control>(n5, NoticeWindow.Names.Decline));
            Pump(() => closedLeaf, 5);
            True(!n5.Accepted && !r3.Community.NoticeAccepted, "declined: nothing written");
            True(!File.Exists(Path.Combine(r3.DataDir, "community_preferences.json")) || !r3.Community.NoticeAccepted, "declined: not accepted");
        }
        finally
        {
            if (!closedLeaf) w5.Close();
            vm5.Dispose();
            Pump(() => true);
        }
        _ = data;
    }

    // ------------------------------------------------------------------ T112
    /// <summary>T112 (spec 3): with 500 records the home page, the history page, a search and a filter never hold the
    /// UI thread 0.1 s or more (the dates are read in the background).</summary>
    private static void T112HistorySpeed()
    {
        double outer = _maxUiSlice;
        var clock = new Clock413();
        var records = Records413("t112", clock, out _);
        string dir = NewDir("t112-files");
        var engine = RealEngine();
        string pdf = BlankPdf412(engine, dir, "real.pdf", 1);
        for (int i = 0; i < 520; i++)
            records.History.Add(i % 3 == 0 ? "open" : "export", i % 50 == 0 ? pdf : Path.Combine(dir, $"f{i:000}.pdf"), 1, 1, "edit", AppInfo.ProductVersion, clock.Now + i);
        Eq(AppStore.MaxHistory, records.History.Items.Count, "500 records");
        var (window, vm, view) = Open(Services(NotesEnv([], out _), NewDir("t112-shell"), records: records));
        try
        {
            vm.Quick.NoteFile(pdf);          // S6.30: 最近 reads 快速存取's record
            // warm-up
            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => true);
            SettleHistory413(vm.History!);
            vm.Navigate(ShellViewModel.Home);
            Pump(() => true);

            var slices = new Dictionary<string, double>();
            void Measure(string what, Action act, Func<bool> done)
            {
                _maxUiSlice = 0;
                var sw = Stopwatch.StartNew();
                act();
                _maxUiSlice = Math.Max(_maxUiSlice, sw.Elapsed.TotalSeconds);
                Pump(done, 30);
                slices[what] = _maxUiSlice;
            }

            Measure("home", () => { vm.Navigate(ShellViewModel.HistoryKey); vm.Navigate(ShellViewModel.Home); },
                () => Find413(view.CurrentPage!, ShellView.HomeNames.RecentPrefix + 0) is not null);
            Measure("history", () => vm.Navigate(ShellViewModel.HistoryKey), () => vm.History is { Refreshing: false } h && h.Rows.Count == 500);
            var hv = vm.History!;
            Measure("search", () => hv.Search = "f1", () => !hv.Refreshing && hv.Rows.Count > 0);
            Measure("filter", () => { hv.Search = ""; hv.KindIndex = 2; }, () => !hv.Refreshing && hv.Rows.All(r => r.Item.Kind == "open"));
            foreach (var (what, s) in slices)
            {
                Measurements["t112_" + what + "_max_slice_s"] = Math.Round(s, 3);
                True(s < 0.1, $"{what}: longest UI slice {s:0.000}s < 0.1 s");
            }
        }
        finally
        {
            Close(window, vm);
            _maxUiSlice = Math.Max(outer, _maxUiSlice);
        }
    }
}
