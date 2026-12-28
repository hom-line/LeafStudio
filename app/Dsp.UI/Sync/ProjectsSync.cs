extern alias leafcore;

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Sync;

/// <summary>What one project sync did. <see cref="Projects"/>: projects that changed here; <see cref="Notes"/>, <see cref="Files"/>:
/// project notes and finished files that came in; <see cref="Copies"/>: notes both computers changed, the older version kept as a note
/// of its own; <see cref="Busy"/>: projects with a running task, left for next time (P6 A); <see cref="Skipped"/>: notes open with
/// changes not saved, or what could not be written; <see cref="Sent"/>: projects sent; <see cref="PutAway"/>: this computer's projects
/// archived by 只用另一邊的 (P7 A).</summary>
public sealed record ProjectsReport(int Projects, int Notes, int Files, int Copies, int Busy, int Skipped, int Sent, int PutAway = 0, string? Backup = null,
    string? Error = null);

/// <summary>S6.83w (spec _handoff/SYNC_S3_SPEC_zh_TW.md P1–P7 all A, questions _handoff/S6_83w_QUESTIONS_zh_TW.md Q1–Q6 all A, the user
/// 2026-12-27): the 專案 page's projects. The other side holds a list (<c>projects.json</c>), one file per project
/// (<c>p-&lt;id&gt;.json</c>, <see cref="ProjectTransfer"/>'s package) and one file per artifact content (<c>b-&lt;SHA-256&gt;</c>, sent once
/// however many projects use it). A project is sent when it changed here since the last sync and is not what the other side has;
/// one is read when the other side's changed since this computer last saw it. Everything is written through the core's own import
/// (it checks who asks). Off by default (P7 A).</summary>
public sealed class ProjectsSync
{
    public const string StateFile = "projects_sync.json", ListFile = "projects.json", Schema = "leaf.projects/1";

    public string DataDir { get; }
    public string StatePath => Path.Combine(DataDir, StateFile);
    public string DeviceName { get; init; } = AppStore.DeviceName();
    /// <summary>Opens the projects (null: this computer has none and none may be made, e.g. no catalog when nothing came).</summary>
    public Func<bool, Result<WorkspaceService>?> Open { get; init; } = _ => null;
    /// <summary>The project notes not to write now: open in the 專案 page with changes not saved (read on the UI thread before a sync).</summary>
    public Func<ISet<Guid>> Unsaved { get; set; } = () => new HashSet<Guid>();
    /// <summary>(title, time) → the title of the older version's own note.</summary>
    public Func<string, string, string> CopyTitle { get; init; } = (title, _) => title;

    public ProjectsSync(string dataDir) => DataDir = dataDir;

    public static string FileOf(ProjectId id) => "p-" + LeafIds.Format(id) + ".json";

    public static string BlobOf(string sha256) => "b-" + sha256;

    // ------------------------------------------------------------------ this computer's choice
    public sealed class State
    {
        public bool On;
        public bool Started;
        /// <summary>The other side's package of each project this computer has read (its SHA-256).</summary>
        public Dictionary<string, string> Seen = new(StringComparer.Ordinal);
        /// <summary>This computer's package of each project after the last sync (its SHA-256).</summary>
        public Dictionary<string, string> Mine = new(StringComparer.Ordinal);
        /// <summary>Projects not to send (只用另一邊的 put them away) or not to take (只用這台的 left the other side's).</summary>
        public HashSet<string> NotSent = new(StringComparer.Ordinal), NotTaken = new(StringComparer.Ordinal);
    }

    public State Load()
    {
        var o = AppStore.ReadObject(StatePath, out _) ?? [];
        var s = new State { On = AppStore.Truthy(o["on"], false), Started = AppStore.Truthy(o["started"], false) };
        static void Map(JsonNode? n, Dictionary<string, string> to)
        {
            if (n is JsonObject m) foreach (var (k, v) in m) if (v is JsonValue) to[k] = AppStore.Str(v);
        }
        static void Set(JsonNode? n, HashSet<string> to)
        {
            if (n is JsonArray a) foreach (var v in a) if (v is JsonValue) to.Add(AppStore.Str(v));
        }
        Map(o["seen"], s.Seen);
        Map(o["mine"], s.Mine);
        Set(o["not_sent"], s.NotSent);
        Set(o["not_taken"], s.NotTaken);
        return s;
    }

    public void Save(State s)
    {
        static JsonObject Map(Dictionary<string, string> m) => new(m.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => KeyValuePair.Create(x.Key, (JsonNode?)x.Value)));
        static JsonArray Set(HashSet<string> m) => new(m.Order(StringComparer.Ordinal).Select(x => (JsonNode?)x).ToArray());
        lock (AppStore.WriteLock)
            AppStore.WriteObject(StatePath, new JsonObject
            {
                ["on"] = s.On, ["started"] = s.Started, ["seen"] = Map(s.Seen), ["mine"] = Map(s.Mine), ["not_sent"] = Set(s.NotSent), ["not_taken"] = Set(s.NotTaken),
            });
    }

    /// <summary>Signed out or the other side deleted: the next sync is a first one again (the choice stays).</summary>
    public void Forget()
    {
        var s = Load();
        s.Started = false;
        s.Seen.Clear();
        s.Mine.Clear();
        s.NotTaken.Clear();
        Save(s);
    }

    // ------------------------------------------------------------------ the other side
    private static JsonObject? ReadList(ISyncFiles files)
    {
        var data = files.Get(ListFile);
        if (data is null) return null;
        try { return JsonNode.Parse(data) is JsonObject o && AppStore.Str(o["schema"]) == Schema ? o : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>Whether the other side holds projects (刪除雲端上的 Leaf 資料 counts them).</summary>
    public static int RemoteCount(ISyncFiles files) => ReadList(files)?["projects"] is JsonObject p ? p.Count : 0;

    /// <summary>P7 A: how many projects, project notes and files each side has, before the first sync.</summary>
    public ProjectsPeek Peek(ISyncFiles files)
    {
        var list = ReadList(files)?["projects"] as JsonObject ?? [];
        int Sum(string key) => list.Sum(p => p.Value?[key] is JsonValue v && v.TryGetValue<int>(out int n) ? n : 0);
        var totals = WithService(false, s => s.Transfer.Totals());
        return new ProjectsPeek(list.Count, Sum("notes"), Sum("files"), totals?.Projects ?? 0, totals?.Notes ?? 0, totals?.Files ?? 0, Load().Started);
    }

    private T? WithService<T>(bool create, Func<WorkspaceService, Result<T>> body) where T : class
    {
        if (Open(create) is not { Ok: true } opened) return null;
        using var s = opened.Value;
        var r = body(s);
        return r.Ok ? r.Value : null;
    }

    // ------------------------------------------------------------------ the sync
    /// <summary>One project sync. <paramref name="how"/>: the first sync's choice (P7 A; null: just put together).
    /// <paramref name="backup"/>: where 只用另一邊的 copies this computer's projects first (a new _to_delete folder).</summary>
    public ProjectsReport Sync(ISyncFiles files, SyncStart? how, string backup)
    {
        var state = Load();
        var listObj = ReadList(files);
        var list = listObj?["projects"] as JsonObject ?? [];
        var blobs = new HashSet<string>((listObj?["blobs"] as JsonArray ?? []).Select(AppStore.Str), StringComparer.Ordinal);
        bool needCatalog = list.Count > 0;
        if (Open(needCatalog) is not { } opened) return new ProjectsReport(0, 0, 0, 0, 0, 0, 0);
        if (!opened.Ok) return new ProjectsReport(0, 0, 0, 0, 0, 0, 0, Error: opened.Failure!.Error.Code);
        using var service = opened.Value;
        var t = service.Transfer;
        var before = t.ExportAll();
        if (!before.Ok) return new ProjectsReport(0, 0, 0, 0, 0, 0, 0, Error: before.Failure!.Error.Code);
        var mineNow = before.Value.ToDictionary(p => LeafIds.Format(p.Id));
        int putAway = 0;
        string? backupDone = null;
        bool first = !state.Started;
        if (first && how is SyncStart.Cloud && mineNow.Count > 0)
        {   // 只用另一邊的: this computer's projects are copied first, then the ones the other side does not have are put away
            backupDone = Path.Combine(backup, "projects");
            var copied = service.Transfer.BackupTo(backupDone);
            if (!copied.Ok) return new ProjectsReport(0, 0, 0, 0, 0, 0, 0, Error: copied.Failure!.Error.Code);
            foreach (var id in mineNow.Keys.Where(id => list[id] is null))
            {
                if (LeafIds.TryParse<ProjectId>(id, out var pid) && t.PutAway(pid).Ok) putAway++;
                state.NotSent.Add(id);
            }
        }
        bool removed = false;
        if (first && how is SyncStart.This)
        {   // 只用這台的: the other side's projects are not taken; the ones this computer does not have are taken off it
            foreach (var (id, _) in list.ToList())
            {
                state.NotTaken.Add(id);
                if (!mineNow.ContainsKey(id) && LeafIds.TryParse<ProjectId>(id, out ProjectId pid))
                {
                    files.Remove(FileOf(pid));
                    list.Remove(id);
                    removed = true;
                }
            }
        }

        // read what changed on the other side, parents first
        var unsaved = Unsaved();
        int projects = 0, notes = 0, filesIn = 0, copies = 0, busy = 0, skipped = 0;
        foreach (var (id, entry) in list.OrderBy(e => e.Value?["depth"] is JsonValue d && d.TryGetValue<int>(out int n) ? n : 0).ThenBy(e => e.Key, StringComparer.Ordinal).ToList())
        {
            if (state.NotTaken.Contains(id) || entry is not JsonObject e || !LeafIds.TryParse<ProjectId>(id, out var pid)) continue;
            string sha = AppStore.Str(e["sha256"]);
            if (state.Seen.TryGetValue(id, out var seen) && seen == sha) continue;
            var data = files.Get(FileOf(pid));
            if (data is null) { skipped++; continue; }
            var r = t.Import(data, (blobSha, _) => files.Get(BlobOf(blobSha)), CopyTitle, unsaved);
            if (r.Busy) { busy++; continue; }
            if (r.Error is not null) { skipped++; continue; }
            if (r.Changed) projects++;
            notes += r.Notes;
            filesIn += r.Files;
            copies += r.Copies;
            skipped += r.Skipped + r.MissingBlobs;
            if (r.Skipped + r.MissingBlobs == 0) state.Seen[id] = sha;          // what was left out is read again next time
        }

        // send what changed here and is not what the other side has
        var after = t.ExportAll();
        if (!after.Ok) return new ProjectsReport(projects, notes, filesIn, copies, busy, skipped, 0, putAway, backupDone, after.Failure!.Error.Code);
        int sent = 0;
        bool listChanged = removed;
        foreach (var p in after.Value)
        {
            string id = LeafIds.Format(p.Id);
            if (state.NotSent.Contains(id)) continue;
            string remote = list[id] is JsonObject re ? AppStore.Str(re["sha256"]) : "";
            bool changedHere = !state.Mine.TryGetValue(id, out var last) || last != p.Sha256;
            if (remote != p.Sha256 && (changedHere || remote.Length == 0) && !(first && how is SyncStart.Cloud && remote.Length > 0))
            {
                foreach (string sha in p.Blobs.Select(b => b.Sha256).Where(b => !blobs.Contains(b)))
                {
                    if (t.Blob(sha) is not { } content) continue;
                    files.Put(BlobOf(sha), content);
                    blobs.Add(sha);
                }
                files.Put(FileOf(p.Id), p.Json);
                list[id] = new JsonObject
                {
                    ["sha256"] = p.Sha256, ["depth"] = p.Depth, ["notes"] = p.Notes, ["files"] = p.Files,
                    ["at"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), ["device"] = DeviceName,
                };
                state.Seen[id] = p.Sha256;
                sent++;
                listChanged = true;
            }
            state.Mine[id] = p.Sha256;
        }
        if (listChanged || listObj is null && after.Value.Count > 0)
            files.Put(ListFile, System.Text.Encoding.UTF8.GetBytes(new JsonObject
            {
                ["schema"] = Schema, ["projects"] = list.DeepClone(), ["blobs"] = new JsonArray(blobs.Order(StringComparer.Ordinal).Select(b => (JsonNode?)b).ToArray()),
            }.ToJsonString()));
        state.Started = true;
        Save(state);
        return new ProjectsReport(projects, notes, filesIn, copies, busy, skipped, sent, putAway, backupDone);
    }
}
