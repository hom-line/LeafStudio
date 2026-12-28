using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Dsp;

/// <summary>S6.83s (N2 A): named files next to the sync file: the notes list and one file per note's content.</summary>
public interface ISyncFiles
{
    byte[]? Get(string name);
    void Put(string name, byte[] data);
    void Remove(string name);
    /// <summary>Every notes file (刪除雲端上的 Leaf 資料).</summary>
    void RemoveAll();
}

/// <summary>S6.83s: whether a note is open in this program, and whether it has changes not saved yet. S6.83u (W1 A): <see cref="Shown"/>,
/// shown where it cannot be changed (a note in a window of its own): written like a closed one, then that window reads it again.</summary>
public enum NoteOpen { Closed, Open, Unsaved, Shown }

/// <summary>What one notes sync did.</summary>
public sealed record NotesReport(int Uploaded, int Downloaded, int Conflicts, int Removed, int Skipped, IReadOnlyList<string> TooBig, IReadOnlyList<string> ConflictFiles,
    IReadOnlyList<string>? ConflictFrom = null,          // CHAT_RISKS R3 (Q2 A): the files each copy was made beside
    int Joined = 0)          // R3 check fix: joined here and sent (the file here changed, but not a download)
{
    /// <summary>R3 check fix: a file here was written (downloaded, copied beside, moved away or joined): what shows it looks again.</summary>
    public bool Wrote => Downloaded + Conflicts + Removed + Joined > 0;
}

/// <summary>How many notes each side has (the first sync's question).</summary>
public sealed record NotesPeek(int Remote, int Local, bool Started);

/// <summary>S6.83s (spec _handoff/S6_83s_NOTES_SYNC_SPEC_zh_TW.md, N1–N8 all A, the user 2026-12-26): the notes in the ticked notes folders
/// (.tnote, .tncanvas) and the 文字核對 files travel, one file per content (named by its SHA-256) and one list (notes.json) of where each
/// belongs: "&lt;folder name&gt;/&lt;path inside it&gt;", so two computers with other paths still match (N1). Only what changed goes (N2).
/// A note over 50 MB stays (N3). Recordings, thumbnails, the index and restore points never travel (N4).
/// <para>A note deleted on one computer is moved to <c>_to_delete\</c> on the other, never deleted; the mark stays 90 days (N5). Both sides
/// changed since the last sync: the newer stays, the other is saved beside it as 「（另一台電腦的版本 日期）」 (N6); only one side changed is
/// no conflict (the SHA-256 of the last sync tells). A note open with unsaved changes waits for the next sync; one open in this program is
/// never written over: what came is saved as the other computer's version (N7).</para></summary>
public sealed class NotesSync
{
    public const string ListFile = "notes.json", Schema = "leaf.notes/1", ReviewRoot = "~review", OwnFolder = "Leaf Studio 同步的筆記";
    public const long MaxBytes = 50L * 1024 * 1024;
    public static readonly TimeSpan KeepDeleted = TimeSpan.FromDays(90);
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".tnote", ".tncanvas" };

    public string DataDir { get; }
    public string StatePath => Path.Combine(DataDir, StateFile);

    // ------------------------------------------------------------------ S6.83t: the same sync for other kinds of files (Leaf Chat's conversations)
    /// <summary>This computer's choice and last sync.</summary>
    public string StateFile { get; init; } = "notes_sync.json";
    /// <summary>The other side's list.</summary>
    public string List { get; init; } = ListFile;
    /// <summary>The start of a content file's name.</summary>
    public string BlobPrefix { get; init; } = "n-";
    /// <summary>Fixed folders instead of the notes centre's (a name the other side has and this one does not is left alone).</summary>
    public IReadOnlyList<(string Name, string Path)>? Fixed { get; init; }
    /// <summary>Which files of a folder (its path inside it, with "/"); default: notes, and every 文字核對 file.</summary>
    public Func<string, bool>? Accept { get; init; }
    public bool Recursive { get; init; } = true;
    /// <summary>Both sides changed: one that only goes on from the other (mine, its time, theirs, its time) → the two as one; null: a conflict.</summary>
    public Func<byte[], double, byte[], double, byte[]?>? Join { get; init; }
    /// <summary>The loser of a conflict, as a file of its own: where and what (default: 「（另一台電腦的版本 日期）」 beside it).</summary>
    public Func<string, byte[], double, (string Path, byte[] Data)>? CopyOf { get; init; }
    /// <summary>A file deleted on the other side, moved away here (true when done); default: to the backup folder.</summary>
    public Func<string, bool>? MoveAwayTo { get; init; }
    /// <summary>The notes centre's folders now.</summary>
    public required Func<IReadOnlyList<string>> Roots { get; init; }
    /// <summary>The notes centre's 文字核對 folder (null: none).</summary>
    public string? ReviewDir { get; init; }
    /// <summary>Where a folder this computer does not have goes (Documents).</summary>
    public required string Documents { get; init; }
    /// <summary>Adds such a folder to the notes centre.</summary>
    public Action<string>? AddRoot { get; init; }
    public Func<string, NoteOpen> Open { get; set; } = _ => NoteOpen.Closed;
    /// <summary>CHAT_RISKS R3 (Q2 A): one <see cref="NoteOpen.Shown"/> takes what only goes on from it (and what is joined), but a real
    /// conflict or a deletion on the other computer leaves it as it is (as <see cref="NoteOpen.Open"/>). Leaf Chat's conversations only;
    /// notes keep S6.83u W1 A.</summary>
    public bool ShownKeeps { get; init; }
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;
    public string DeviceName { get; init; } = AppStore.DeviceName();

    public NotesSync(string dataDir) => DataDir = dataDir;

    // ------------------------------------------------------------------ this computer's choice and the last sync
    public sealed class State
    {
        public bool On;
        /// <summary>Folder name → ticked (a folder not listed is ticked: N1 A, all by default).</summary>
        public Dictionary<string, bool> Folders = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Key → the SHA-256 both sides had at the last sync.</summary>
        public Dictionary<string, string> Base = new(StringComparer.Ordinal);
        /// <summary>The first notes sync was made (N8: until then the person is asked when both sides have notes).</summary>
        public bool Started;
        public List<string> TooBig = [];
        /// <summary>Path → (size, time, SHA-256): a file not changed is not read again.</summary>
        public Dictionary<string, (long Size, double Mtime, string Sha)> Seen = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>"key|sha" of what was already saved beside an open file (not again at the next sync).</summary>
        public HashSet<string> Copied = new(StringComparer.Ordinal);
    }

    public State Load()
    {
        var o = AppStore.ReadObject(StatePath, out _) ?? [];
        var s = new State { On = AppStore.Truthy(o["on"], false), Started = AppStore.Truthy(o["started"], false) };
        if (o["folders"] is JsonObject f) foreach (var (k, v) in f) s.Folders[k] = AppStore.Truthy(v, true);
        if (o["base"] is JsonObject b) foreach (var (k, v) in b) if (v is JsonValue) s.Base[k] = AppStore.Str(v);
        if (o["too_big"] is JsonArray t) s.TooBig.AddRange(t.Select(AppStore.Str));
        if (o["copied"] is JsonArray copied) foreach (var c in copied) s.Copied.Add(AppStore.Str(c));
        if (o["seen"] is JsonObject seen)
            foreach (var (k, v) in seen)
                if (v is JsonArray a && a.Count == 3) s.Seen[k] = ((long)SyncCore.Float(a[0]), SyncCore.Float(a[1]), AppStore.Str(a[2]));
        return s;
    }

    public void Save(State s)
    {
        var f = new JsonObject();
        foreach (var (k, v) in s.Folders) f[k] = v;
        var b = new JsonObject();
        foreach (var (k, v) in s.Base.OrderBy(p => p.Key, StringComparer.Ordinal)) b[k] = v;
        lock (AppStore.WriteLock)
            AppStore.WriteObject(StatePath, new JsonObject
            {
                ["on"] = s.On, ["started"] = s.Started, ["folders"] = f, ["base"] = b,
                ["too_big"] = new JsonArray(s.TooBig.Select(x => (JsonNode?)x).ToArray()),
                ["seen"] = Seen(s),
                ["copied"] = new JsonArray(s.Copied.Order(StringComparer.Ordinal).Select(x => (JsonNode?)x).ToArray()),
            });
    }

    private static JsonObject Seen(State s)
    {
        var o = new JsonObject();
        foreach (var (k, v) in s.Seen) o[k] = new JsonArray(v.Size, AppStore.NumberNode(v.Mtime, asFloat: true), v.Sha);
        return o;
    }

    /// <summary>Signed out or the other side deleted: the next sync is a first one again (the choice of folders stays).</summary>
    public void Forget()
    {
        var s = Load();
        s.Base.Clear();
        s.Started = false;
        s.TooBig.Clear();
        Save(s);
    }

    /// <summary>The notes folders by name (a second folder of the same name gets " (2)").</summary>
    public IReadOnlyList<(string Name, string Path)> Folders()
    {
        var list = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in Roots())
        {
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
            if (name.Length == 0) name = "notes";
            string unique = name;
            for (int i = 2; !seen.Add(unique); i++) unique = $"{name} ({i})";
            list.Add((unique, root));
        }
        return list;
    }

    // ------------------------------------------------------------------ this computer's notes
    private sealed record LocalNote(string Path, string Sha, long Size, double Mtime);

    private Dictionary<string, LocalNote> Scan(State state, out Dictionary<string, string> places, bool hash = true)
    {
        var seen = new Dictionary<string, (long, double, string)>(StringComparer.OrdinalIgnoreCase);
        var notes = new Dictionary<string, LocalNote>(StringComparer.Ordinal);
        places = new(StringComparer.OrdinalIgnoreCase);
        var folders = Fixed is { } fixedOnes ? [.. fixedOnes] : Folders().Where(f => !state.Folders.TryGetValue(f.Name, out bool on) || on).ToList();
        if (Fixed is null && ReviewDir is { } review) folders.Add((ReviewRoot, review));
        foreach (var (name, root) in folders)
        {
            places[name] = root;
            if (!Directory.Exists(root)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = Recursive, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System }).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (string file in files)
            {
                string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (rel.Split('/').Any(p => p.Equals("_to_delete", StringComparison.OrdinalIgnoreCase) || p.StartsWith('.'))) continue;
                if (Accept is { } accept ? !accept(rel) : name != ReviewRoot && !Kinds.Contains(Path.GetExtension(file))) continue;
                if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var info = new FileInfo(file);
                    double mtime = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds() / 1000.0;
                    string sha = !hash || info.Length > MaxBytes ? ""
                        : state.Seen.TryGetValue(file, out var was) && was.Size == info.Length && was.Mtime == mtime ? was.Sha
                        : Sha(File.ReadAllBytes(file));
                    if (sha.Length > 0) seen[file] = (info.Length, mtime, sha);
                    notes[name + "/" + rel] = new LocalNote(file, sha, info.Length, mtime);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        if (hash) state.Seen = seen;
        return notes;
    }

    public static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private string Blob(string sha) => BlobPrefix + sha;

    // ------------------------------------------------------------------ the other side's list
    private JsonObject ReadList(ISyncFiles files)
    {
        var data = files.Get(List);
        if (data is null) return new JsonObject { ["schema"] = Schema, ["notes"] = new JsonObject() };
        JsonNode? n;
        try { n = JsonNode.Parse(data); }
        catch (JsonException e) { throw new SyncError("BAD_REMOTE", e.Message); }
        if (n is not JsonObject o || AppStore.Str(o["schema"]) != Schema || o["notes"] is not JsonObject) throw new SyncError("BAD_REMOTE", List);
        return o;
    }

    private static int Count(JsonObject list) => ((JsonObject)list["notes"]!).Count(p => p.Value is JsonObject e && !e.ContainsKey("deleted"));

    /// <summary>S6.83u (G2 A): how many the other side holds (whether or not this computer syncs them).</summary>
    public int RemoteCount(ISyncFiles files) => Count(ReadList(files));

    public NotesPeek Peek(ISyncFiles files)
    {
        var state = Load();
        var list = ReadList(files);
        return new NotesPeek(Count(list), Scan(state, out _, hash: false).Count, state.Started);
    }

    /// <summary>N8: a first notes sync where both sides have notes waits for the person's choice.</summary>
    public static bool NeedsAsk(NotesPeek p) => !p.Started && p.Remote > 0 && p.Local > 0;

    // ------------------------------------------------------------------ the sync
    /// <summary>One notes sync. <paramref name="backup"/>: where what is replaced or deleted is moved (a new _to_delete folder).</summary>
    public NotesReport Sync(ISyncFiles files, string backup, SyncStart how = SyncStart.Merge)
    {
        var state = Load();
        var list = ReadList(files);
        var remote = (JsonObject)list["notes"]!;
        var local = Scan(state, out var places);
        var now = Now();
        double t = now.ToUnixTimeMilliseconds() / 1000.0;
        int up = 0, down = 0, conflicts = 0, removed = 0, skipped = 0, joinedHere = 0;
        var tooBig = new List<string>();
        var copies = new List<string>();
        var copiedFrom = new List<string>();
        var oldShas = remote.Select(p => p.Value is JsonObject e && !e.ContainsKey("deleted") ? AppStore.Str(e["sha"]) : "").Where(s => s.Length > 0).ToHashSet(StringComparer.Ordinal);
        bool listChanged = false;
        var keys = local.Keys.Union(remote.Select(p => p.Key)).Union(state.Base.Keys).OrderBy(k => k, StringComparer.Ordinal).ToList();

        void Upload(string key, LocalNote l)
        {
            if (l.Size > MaxBytes) { tooBig.Add(key); return; }
            byte[] data = File.ReadAllBytes(l.Path);
            string sha = Sha(data);
            if (!oldShas.Contains(sha)) files.Put(Blob(sha), data);
            remote[key] = new JsonObject { ["sha"] = sha, ["size"] = data.Length, ["mtime"] = AppStore.NumberNode(l.Mtime, asFloat: true), ["device"] = DeviceName };
            state.Base[key] = sha;
            oldShas.Add(sha);
            listChanged = true;
            up++;
        }

        byte[] Fetch(string sha)
        {
            var data = files.Get(Blob(sha)) ?? throw new SyncError("BAD_REMOTE", Blob(sha));
            if (Sha(data) != sha) throw new SyncError("BAD_REMOTE", Blob(sha));
            return data;
        }

        string? PathOf(string key)
        {
            int slash = key.IndexOf('/');
            if (slash <= 0) return null;
            string name = key[..slash], rel = key[(slash + 1)..];
            if (rel.Split('/').Any(p => p is "" or "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) return null;
            if (!places.TryGetValue(name, out string? root))
            {
                if (name == ReviewRoot || Fixed is not null) return null;
                if (state.Folders.TryGetValue(name, out bool on) && !on) return null;
                root = Path.Combine(Documents, OwnFolder, name);
                Directory.CreateDirectory(root);
                AddRoot?.Invoke(root);
                places[name] = root;
            }
            return Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        }

        void Write(string path, byte[] data, double mtime)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, overwrite: true);
            if (mtime > 0) File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeMilliseconds((long)(mtime * 1000)).UtcDateTime);
        }

        void Backup(string key, string path)
        {
            string to = Path.Combine(backup, key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(path, to, overwrite: true);
        }

        void MoveAway(string key, string path)
        {
            if (MoveAwayTo?.Invoke(path) == true) return;
            Backup(key, path);
            File.Delete(path);
        }

        // the loser saved beside the note as 「（另一台電腦的版本 日期）」, and sent as a note of its own
        void Copy(string key, string path, byte[] data, double mtime)
        {
            string dir = Path.GetDirectoryName(path)!, stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
            string sha = Sha(data);
            if (!state.Copied.Add(key + "|" + sha)) return;          // already beside it
            if (Directory.Exists(dir) && Directory.EnumerateFiles(dir, stem + "（另一台電腦的版本 *" + ext).Any(f => Sha(File.ReadAllBytes(f)) == sha)) return;
            string target;
            if (CopyOf is { } copyOf) (target, data) = copyOf(path, data, mtime);
            else
            {
                string date = DateTimeOffset.FromUnixTimeMilliseconds((long)(Math.Max(mtime, 0) * 1000)).ToLocalTime().ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture);
                string name = $"{stem}（另一台電腦的版本 {date}）";
                target = Path.Combine(dir, name + ext);
                for (int i = 2; File.Exists(target); i++) target = Path.Combine(dir, $"{name} ({i}){ext}");
            }
            Write(target, data, mtime);
            string copyKey = key[..(key.LastIndexOf('/') + 1)] + Path.GetFileName(target);
            Upload(copyKey, new LocalNote(target, Sha(data), data.Length, mtime));
            up--;
            copies.Add(target);
            copiedFrom.Add(path);
            conflicts++;
        }

        foreach (string key in keys)
        {
            local.TryGetValue(key, out var l);
            var r = remote[key] as JsonObject;
            bool rDeleted = r?.ContainsKey("deleted") == true;
            string? rSha = r is null || rDeleted ? null : AppStore.Str(r["sha"]);
            string? lSha = l?.Sha;
            state.Base.TryGetValue(key, out string? b);
            if (l is { Size: > MaxBytes }) { tooBig.Add(key); continue; }
            // a folder unticked here, or one this computer no longer has (removed from the notes centre, not there): left alone, never
            // read as deleted
            string folder = key[..Math.Max(key.IndexOf('/'), 0)];
            if (state.Folders.TryGetValue(folder, out bool ticked) && !ticked) continue;
            bool here = places.TryGetValue(folder, out string? at) && Directory.Exists(at);
            if (!here && (b is not null || l is not null)) continue;
            var open = l is null ? NoteOpen.Closed : Open(l.Path);
            bool keeps = open == NoteOpen.Shown && ShownKeeps;          // CHAT_RISKS R3 (Q2 A)
            if (open == NoteOpen.Shown) open = NoteOpen.Closed;          // S6.83u (W1 A): nothing there to keep: written, then shown again
            if (open == NoteOpen.Unsaved) { skipped++; continue; }          // N7: the next sync
            if (lSha == rSha)
            {
                if (lSha is null) state.Base.Remove(key);
                else state.Base[key] = lSha;
                continue;
            }
            bool lChanged = lSha != b, rChanged = rSha != b;
            if (how == SyncStart.Cloud) lChanged = false;
            if (how == SyncStart.This) rChanged = false;
            if (how == SyncStart.This && !lChanged && rSha is not null && l is null && b is null) lChanged = true;          // only on the other side: away
            if (how == SyncStart.Cloud && !rChanged && lSha is not null && r is null && b is null) rChanged = true;
            if (lChanged && !rChanged)
            {
                if (how == SyncStart.This && rSha is not null)
                {   // 只用這台的: the other side's copy kept in _to_delete first
                    string to = Path.Combine(backup, "cloud", key.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.WriteAllBytes(to, Fetch(rSha));
                }
                if (l is not null) Upload(key, l);
                else
                {
                    remote[key] = new JsonObject { ["deleted"] = AppStore.NumberNode(t, asFloat: true), ["device"] = DeviceName };
                    state.Base.Remove(key);
                    listChanged = true;
                    removed++;
                }
            }
            else if (rChanged && !lChanged)
            {
                string? path = l?.Path ?? (rSha is null ? null : PathOf(key));
                if (path is null) continue;
                if (rSha is null)
                {   // deleted on the other computer: moved to _to_delete here (N5); one open here stays
                    if (open != NoteOpen.Closed || keeps) { Upload(key, l!); continue; }
                    MoveAway(key, path);
                    state.Base.Remove(key);
                    removed++;
                }
                else if (open != NoteOpen.Closed)
                {   // N7: what is open is never written over: what came is beside it (once); the note itself waits until it is closed
                    Copy(key, path, Fetch(rSha), SyncCore.Float(r!["mtime"]));
                }
                else
                {
                    if (l is not null && how == SyncStart.Cloud) Backup(key, l.Path);          // 只用另一邊的: this computer's kept
                    Write(path, Fetch(rSha), SyncCore.Float(r!["mtime"]));
                    state.Base[key] = rSha;
                    down++;
                }
            }
            else if (lSha is null)
            {   // deleted here, changed there: the change wins
                string? path = PathOf(key);
                if (path is null) continue;
                Write(path, Fetch(rSha!), SyncCore.Float(r!["mtime"]));
                state.Base[key] = rSha!;
                down++;
            }
            else if (rSha is null) Upload(key, l!);          // deleted there, changed here: the change wins
            else
            {   // N6: both changed: the newer stays, the other beside it
                double rm = SyncCore.Float(r!["mtime"]);
                // S6.83t (C2 A): one only goes on from the other: the two as one, no conflict
                if (open == NoteOpen.Closed && Join is { } join && join(File.ReadAllBytes(l!.Path), l.Mtime, Fetch(rSha), rm) is { } joined)
                {
                    string js = Sha(joined);
                    if (js == rSha)
                    {
                        Write(l.Path, joined, rm);
                        state.Base[key] = rSha;
                        down++;
                    }
                    else
                    {
                        Write(l.Path, joined, Math.Max(l.Mtime, rm));
                        Upload(key, new LocalNote(l.Path, js, joined.Length, Math.Max(l.Mtime, rm)));
                        joinedHere++;          // R3 check fix: the file here changed too
                    }
                }
                else if (open != NoteOpen.Closed || keeps || l!.Mtime >= rm)
                {
                    Copy(key, l!.Path, Fetch(rSha), rm);
                    Upload(key, l);
                }
                else
                {
                    var mine = File.ReadAllBytes(l.Path);
                    Write(l.Path, Fetch(rSha), rm);
                    state.Base[key] = rSha;
                    down++;
                    Copy(key, l.Path, mine, l.Mtime);
                }
            }
        }

        // N5: marks older than 90 days go
        foreach (var (key, e) in remote.ToList())
            if (e is JsonObject o && o.ContainsKey("deleted") && t - SyncCore.Float(o["deleted"]) > KeepDeleted.TotalSeconds)
            {
                remote.Remove(key);
                listChanged = true;
            }
        if (listChanged || files.Get(List) is null)
        {
            list["updated"] = AppStore.NumberNode(t, asFloat: true);
            files.Put(List, Encoding.UTF8.GetBytes(list.ToJsonString()));
            // contents no note uses any more
            var used = remote.Select(p => p.Value is JsonObject e && !e.ContainsKey("deleted") ? AppStore.Str(e["sha"]) : "").ToHashSet(StringComparer.Ordinal);
            foreach (string sha in oldShas.Where(s => !used.Contains(s)))
                files.Remove(Blob(sha));
        }
        state.Started = true;
        state.TooBig = tooBig;
        Save(state);
        return new NotesReport(up, down, conflicts, removed, skipped, tooBig, copies, copiedFrom, joinedHere);
    }
}
