using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Leaf.Bridge;

/// <summary>S6.82: the paired AI programs (names, what each may read, dates; no key) in ai-link.json, and the record of every call
/// (time, which program, tool, path; never what was read) in ai-link-log.txt, kept under 1 MB (the older half goes to .old).</summary>
public sealed class AiLinkStore(string folder)
{
    public const long MaxLog = 1 << 20;
    /// <summary>S6.83b: a line of what the person did (同意, 不同意 of a change), not a call.</summary>
    public const string PersonTool = "person.";
    private readonly object _gate = new();
    private string List => Path.Combine(folder, "ai-link.json");
    public string LogFile => Path.Combine(folder, "ai-link-log.txt");

    /// <summary>When the list was last written (another Leaf Studio may have changed it).</summary>
    public DateTime Stamp
    {
        get
        {
            try { return File.GetLastWriteTimeUtc(List); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return DateTime.MinValue; }
        }
    }

    public IReadOnlyList<AiPairing> Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(List) || JsonNode.Parse(File.ReadAllText(List, Encoding.UTF8)) is not JsonObject root || root["pairings"] is not JsonArray all) return [];
                var found = new List<AiPairing>();
                // Codex review: a field of the wrong kind (a number for a name) drops that pairing only, never Leaf Studio's start
                static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                foreach (var p in all.OfType<JsonObject>())
                {
                    if (!Guid.TryParse(Text(p["id"]), out var id) || AiLinkContract.CleanName(Text(p["name"])) is not { } name) continue;
                    var folders = (p["folders"] as JsonArray ?? []).Select(Text).Where(f => f is { Length: > 0 } && Path.IsPathFullyQualified(f)).Select(f => f!).ToList();
                    var made = DateTimeOffset.TryParse(Text(p["made"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out var m) ? m : DateTimeOffset.MinValue;
                    DateTimeOffset? seen = DateTimeOffset.TryParse(Text(p["seen"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out var s) ? s : null;
                    // S6.83b: where it may propose changes, each until when; only its own folders
                    var edit = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
                    if (p["edit"] is JsonObject e)
                        foreach (var (f, until) in e)
                            if (folders.Contains(f, StringComparer.OrdinalIgnoreCase) && DateTimeOffset.TryParse(Text(until), CultureInfo.InvariantCulture, DateTimeStyles.None, out var u)) edit[f] = u;
                    found.Add(new AiPairing(id, name, new AiScope(folders) { Edit = edit }, made, seen, p["paused"] is JsonValue pv && pv.TryGetValue<bool>(out var paused) && paused));
                }
                return found.Take(AiLinkContract.MostLinks * 4).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return []; }
        }
    }

    public void Save(IReadOnlyList<AiPairing> pairings)
    {
        var all = new JsonArray();
        foreach (var p in pairings)
            all.Add(new JsonObject
            {
                ["id"] = p.Id.ToString("D"), ["name"] = p.Name,
                ["folders"] = new JsonArray([.. p.Scope.Folders.Select(f => (JsonNode)f)]),
                ["made"] = p.Made.ToString("O", CultureInfo.InvariantCulture), ["seen"] = p.Seen?.ToString("O", CultureInfo.InvariantCulture), ["paused"] = p.Paused,
                ["edit"] = new JsonObject([.. p.Scope.Edit.Select(e => KeyValuePair.Create(e.Key, (JsonNode?)e.Value.ToString("O", CultureInfo.InvariantCulture)))]),
            });
        lock (_gate)
        {
            Directory.CreateDirectory(folder);
            string temp = List + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, new JsonObject { ["version"] = 1, ["pairings"] = all }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                File.Move(temp, List, overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    /// <summary>One line: time, program, tool, what it named, how it ended. Tabs and line breaks in them become spaces.</summary>
    public void Record(DateTimeOffset at, string who, string tool, string target, string outcome)
    {
        static string Clean(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        string line = string.Join('\t', at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture), Clean(who), Clean(tool), Clean(target), Clean(outcome)) + "\n";
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(folder);
                var info = new FileInfo(LogFile);
                if (info.Exists && info.Length > MaxLog) File.Move(LogFile, LogFile + ".old", overwrite: true);
                File.AppendAllText(LogFile, line, new UTF8Encoding(false));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }          // a lost line does not stop the call
        }
    }

    private (long, long, DateTime, string)? _dayStamp;
    private AiLinkDay _day = new(new Dictionary<string, AiLinkUse>(), false);

    /// <summary>S6.82c: each program's calls today (this computer's date), counted from the record and the one before it. Read again only
    /// when they changed. Not on the window's thread.</summary>
    public AiLinkDay Today(DateTimeOffset now)
    {
        string day = now.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        lock (_gate)
        {
            try
            {
                var log = new FileInfo(LogFile);
                var old = new FileInfo(LogFile + ".old");
                var stamp = (log.Exists ? log.Length : -1, old.Exists ? old.Length : -1, log.Exists ? log.LastWriteTimeUtc : default, day);
                if (_dayStamp == stamp) return _day;
                var found = new Dictionary<string, AiLinkUse>(StringComparer.OrdinalIgnoreCase);
                bool first = true, part = false;
                foreach (var file in new[] { old, log })
                {
                    if (!file.Exists) continue;
                    using var f = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var r = new StreamReader(f, Encoding.UTF8);
                    while (r.ReadLine() is { } line)
                    {
                        bool today = line.StartsWith(day, StringComparison.Ordinal);
                        // the older record begins today: something before it may be lost
                        if (first && today && ReferenceEquals(file, old)) part = true;
                        first = false;
                        // S6.83b: what the person decided is no call of the program's
                        if (!today || line.Split('\t') is not { Length: >= 5 } c || c[2] == "pair" || c[2].StartsWith(PersonTool, StringComparison.Ordinal)) continue;
                        bool ok = c[4] == "ok";
                        var was = found.GetValueOrDefault(c[1]);
                        found[c[1]] = new((was?.Calls ?? 0) + 1, (was?.Refused ?? 0) + (c[4].StartsWith("refused", StringComparison.Ordinal) ? 1 : 0),
                            c[0].Length >= 19 ? c[0][11..19] : "", c[2], c[3], ok);
                    }
                }
                (_dayStamp, _day) = (stamp, new(found, part));
                return _day;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return _day; }
        }
    }

    /// <summary>The last lines of the record, newest last.</summary>
    public IReadOnlyList<string> Recent(int most)
    {
        lock (_gate)
        {
            // only the file's end is read (Codex review: the page is refreshed after every call)
            try
            {
                if (!File.Exists(LogFile)) return [];
                using var f = new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long from = Math.Max(0, f.Length - most * 600L);
                f.Position = from;
                using var r = new StreamReader(f, Encoding.UTF8);
                var lines = r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(from > 0 ? 1 : 0).Select(l => l.Length > 400 ? l[..400] : l);
                return lines.TakeLast(most).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        }
    }
}

/// <summary>S6.82c: what one program did today: how many calls, how many refused, the last one (its time as HH:mm:ss).</summary>
public sealed record AiLinkUse(int Calls, int Refused, string LastTime, string LastTool, string LastTarget, bool LastOk);

/// <summary><see cref="Partial"/>: the record was cut today, so there may have been more.</summary>
public sealed record AiLinkDay(IReadOnlyDictionary<string, AiLinkUse> Programs, bool Partial);
