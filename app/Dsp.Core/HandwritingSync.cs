using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp.Handwriting;

namespace DuplexScanPDF.Dsp;

/// <summary>What one handwriting sync did. <paramref name="Off"/>: this computer's 本機記憶 is off, nothing synced (H1 A).
/// <paramref name="ClearWait"/>: the other computer cleared its handwriting memory and this one was not asked yet (H4 A).
/// <paramref name="Glyphs"/>, <paramref name="Phrases"/>, <paramref name="Chars"/>, <paramref name="Confirmed"/>: what came in.</summary>
public sealed record HandwritingReport(bool Off, int Glyphs, int Phrases, int Chars, int Confirmed, bool ClearWait = false, bool Cleared = false,
    bool Sent = false, string? Backup = null);

/// <summary>The answer to 「另一台電腦清除了手寫記憶，這台也要清除嗎？」 (H4 A).</summary>
public enum HandwritingClear { Ask, Clear, Keep }

/// <summary>S6.83v (spec _handoff/SYNC_S3_SPEC_zh_TW.md H1–H6 all A, the user 2026-12-27): what the handwriting board learned travels:
/// the examples, the phrases, 「我的字」 and the confirmed characters; the 本機記憶 switch, the board's settings and the calibration never (H1).
/// The other side holds a list (<c>handwriting.json</c>) and one file per kind; what arrives is put in row by row through the code that
/// writes these files anyway, so this computer's files keep the Tk tables and the Tk JSON (D196, H2). Nothing is written over: the same
/// example (label and strokes) is one, a phrase keeps the larger use count and the newer time, 「我的字」 are put together; only a confirmed
/// character both sides have in other shapes keeps the newer side's, this computer's file then backed up first to <c>_to_delete</c>
/// (H2, H3). 清除 travels as a mark the other computer is asked about (H4). Off by default (H5); the first sync just merges (H6).</summary>
public sealed class HandwritingSync
{
    public const string StateFile = "handwriting_sync.json", ListFile = "handwriting.json", Schema = "leaf.handwriting/1";
    /// <summary>The kinds, and the kinds 清除手寫記憶 / 清除常用詞 clear.</summary>
    public static readonly IReadOnlyList<string> Kinds = ["glyphs", "phrases", "chars", "confirmed"];
    public static readonly IReadOnlyList<string> GlyphKinds = ["glyphs", "chars", "confirmed"], PhraseKinds = ["phrases"];

    public string DataDir { get; }
    /// <summary>The folder of the glyphsense_* files.</summary>
    public string MemoryRoot { get; }
    public string StatePath => Path.Combine(DataDir, StateFile);
    public string DeviceName { get; init; } = AppStore.DeviceName();

    public HandwritingSync(string dataDir, string memoryRoot) => (DataDir, MemoryRoot) = (dataDir, memoryRoot);

    /// <summary>Whether this computer's 本機記憶 is on (H1 A: off, nothing travels).</summary>
    public bool MemoryOn()
    {
        try { return new HandwritingMemoryStore(MemoryRoot).Enabled(); }
        catch (AlgoException) { return false; }
    }

    /// <summary>The file holding a kind on the other side.</summary>
    public static string FileOf(string kind) => "h-" + kind + ".json";

    // ------------------------------------------------------------------ this computer's choice
    public sealed class State
    {
        public bool On;
        public bool Started;
        /// <summary>The other side's 清除 mark already answered (or made here).</summary>
        public string ClearSeen = "";
        /// <summary>清除 made here and not sent yet: its mark and the kinds.</summary>
        public string PendingId = "";
        public List<string> PendingKinds = [];
    }

    public State Load()
    {
        var o = AppStore.ReadObject(StatePath, out _) ?? [];
        var s = new State
        {
            On = AppStore.Truthy(o["on"], false), Started = AppStore.Truthy(o["started"], false),
            ClearSeen = o["clear_seen"] is JsonValue ? AppStore.Str(o["clear_seen"]) : "",
            PendingId = o["pending_clear"] is JsonValue ? AppStore.Str(o["pending_clear"]) : "",
        };
        if (o["pending_kinds"] is JsonArray k) s.PendingKinds.AddRange(k.Select(AppStore.Str).Where(Kinds.Contains));
        return s;
    }

    public void Save(State s)
    {
        lock (AppStore.WriteLock)
            AppStore.WriteObject(StatePath, new JsonObject
            {
                ["on"] = s.On, ["started"] = s.Started, ["clear_seen"] = s.ClearSeen, ["pending_clear"] = s.PendingId,
                ["pending_kinds"] = new JsonArray(s.PendingKinds.Distinct(StringComparer.Ordinal).Select(x => (JsonNode?)x).ToArray()),
            });
    }

    /// <summary>Signed out or the other side deleted: the next sync is a first one again (the choice stays).</summary>
    public void Forget()
    {
        var s = Load();
        s.Started = false;
        s.ClearSeen = "";
        s.PendingId = "";
        s.PendingKinds.Clear();
        Save(s);
    }

    /// <summary>H4 A: 清除 made on this computer (<see cref="GlyphKinds"/> or <see cref="PhraseKinds"/>): the next sync sends it as a mark,
    /// and the other side's rows of these kinds are not taken back in. Nothing when the handwriting is not synced.</summary>
    public void NoteCleared(IEnumerable<string> kinds)
    {
        var s = Load();
        if (!s.On) return;
        s.PendingId = Guid.NewGuid().ToString("N");
        s.PendingKinds.AddRange(kinds.Where(Kinds.Contains));
        Save(s);
    }

    /// <summary>Whether the other side holds handwriting memory (刪除雲端上的 Leaf 資料 says so).</summary>
    public static bool RemoteHas(ISyncFiles files) => ReadList(files) is not null;

    /// <summary>The other side's list (null: none or not Leaf's).</summary>
    private static JsonObject? ReadList(ISyncFiles files)
    {
        var data = files.Get(ListFile);
        if (data is null) return null;
        try { return JsonNode.Parse(data) is JsonObject o && AppStore.Str(o["schema"]) == Schema ? o : null; }
        catch (JsonException) { return null; }
    }

    private static JsonObject? ReadKind(ISyncFiles files, JsonObject? list, string kind)
    {
        if (list?["files"]?[kind] is null) return null;
        var data = files.Get(FileOf(kind));
        if (data is null) return null;
        try { return JsonNode.Parse(data) as JsonObject; }
        catch (JsonException) { return null; }
    }

    // ------------------------------------------------------------------ the sync
    /// <summary>One handwriting sync (the caller checks <see cref="State.On"/>). <paramref name="backup"/>: where what is replaced goes.</summary>
    public HandwritingReport Sync(ISyncFiles files, string backup, HandwritingClear answer = HandwritingClear.Ask)
    {
        var st = Load();
        var store = new HandwritingMemoryStore(MemoryRoot);
        if (!store.Enabled()) return new HandwritingReport(true, 0, 0, 0, 0);
        var list = ReadList(files);
        string clearId = list?["clear"] is JsonObject c0 ? AppStore.Str(c0["id"]) : "";
        bool pending = st.PendingId.Length > 0;
        var skip = new HashSet<string>(pending ? st.PendingKinds : [], StringComparer.Ordinal);
        bool cleared = false;
        string? backedUp = null;
        if (!pending && clearId.Length > 0 && clearId != st.ClearSeen)
        {
            if (answer == HandwritingClear.Ask) return new HandwritingReport(false, 0, 0, 0, 0, ClearWait: true);
            if (answer == HandwritingClear.Clear)
            {
                var kinds = (list!["clear"]!["kinds"] as JsonArray ?? []).Select(AppStore.Str).ToHashSet(StringComparer.Ordinal);
                backedUp = Backup(store, backup);
                if (kinds.Overlaps(GlyphKinds))
                {
                    store.ClearGlyphs();
                    ConfirmedStore.Forget();
                    AuthorBank.ClearShared();
                    HandFont.Forget();
                }
                if (kinds.Contains("phrases")) store.ClearPhrases();
                cleared = true;
            }
            st.ClearSeen = clearId;
        }

        // what came in (row by row; nothing written over)
        int glyphs = 0, phrases = 0, chars = 0, confirmed = 0;
        if (!skip.Contains("glyphs") && ReadKind(files, list, "glyphs")?["items"] is JsonArray g)
            glyphs = store.AddGlyphRows(g.OfType<JsonArray>().Where(r => r.Count == 3).Select(r => (AppStore.Str(r[0]), AppStore.Str(r[1]), AppStore.Str(r[2]))));
        if (!skip.Contains("phrases") && ReadKind(files, list, "phrases")?["items"] is JsonArray p)
            phrases = store.MergePhrases(p.OfType<JsonArray>().Where(r => r.Count == 3)
                .Select(r => (AppStore.Str(r[0]), (int)Math.Clamp(SyncCore.Float(r[1]), 1, int.MaxValue), AppStore.Str(r[2]))));
        if (!skip.Contains("chars") && ReadKind(files, list, "chars")?["characters"] is JsonValue cv)
            chars = Py.Len(MyCharsStore.Add(AppStore.Str(cv), MemoryRoot));
        if (!skip.Contains("confirmed") && ReadKind(files, list, "confirmed") is { } co)
        {
            double theirTime = SyncCore.Float(list!["files"]!["confirmed"]!["at"]);
            confirmed = MergeConfirmed(co["items"] as JsonArray ?? [], theirTime, backup, ref backedUp, store);
        }

        // what goes (only what changed)
        var outFiles = list?["files"] as JsonObject ?? [];
        var newFiles = new JsonObject();
        bool sent = false;
        foreach (string kind in Kinds)
        {
            byte[] data = Encoding.UTF8.GetBytes(Content(store, kind).ToJsonString());
            // the same example written on both computers has two times: what counts is the label and the strokes (else each would send its own forever)
            string sha = kind == "glyphs"
                ? NotesSync.Sha(Encoding.UTF8.GetBytes(string.Join("\n\n", store.GlyphRows().Select(r => r.Label + "\n" + r.Strokes).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))))
                : NotesSync.Sha(data);
            var old = outFiles[kind] as JsonObject;
            if (old is not null && AppStore.Str(old["sha"]) == sha) { newFiles[kind] = old.DeepClone(); continue; }
            files.Put(FileOf(kind), data);
            newFiles[kind] = new JsonObject { ["sha"] = sha, ["at"] = AppStore.NumberNode(TimeOf(kind), asFloat: true), ["device"] = DeviceName };
            sent = true;
        }
        JsonNode? clear = list?["clear"]?.DeepClone();
        if (pending)
        {
            clear = new JsonObject
            {
                ["id"] = st.PendingId, ["at"] = AppStore.NumberNode(AppStore.UnixNow(), asFloat: true), ["device"] = DeviceName,
                ["kinds"] = new JsonArray(st.PendingKinds.Distinct(StringComparer.Ordinal).Select(x => (JsonNode?)x).ToArray()),
            };
            st.ClearSeen = st.PendingId;
            st.PendingId = "";
            st.PendingKinds.Clear();
        }
        if (sent || pending || list is null)
            files.Put(ListFile, Encoding.UTF8.GetBytes(new JsonObject { ["schema"] = Schema, ["files"] = newFiles, ["clear"] = clear }.ToJsonString()));
        st.Started = true;
        Save(st);
        return new HandwritingReport(false, glyphs, phrases, chars, confirmed, Cleared: cleared, Sent: sent || pending, Backup: backedUp);
    }

    /// <summary>The kind as it goes to the other side: sorted, so two computers with the same memory send the same bytes (no ping-pong).</summary>
    private JsonObject Content(HandwritingMemoryStore store, string kind) => kind switch
    {
        "glyphs" => new JsonObject
        {
            ["items"] = new JsonArray(store.GlyphRows().OrderBy(r => r.Created, StringComparer.Ordinal).ThenBy(r => r.Label, StringComparer.Ordinal)
                .ThenBy(r => r.Strokes, StringComparer.Ordinal).Select(r => (JsonNode?)new JsonArray(r.Label, r.Strokes, r.Created)).ToArray()),
        },
        "phrases" => new JsonObject
        {
            ["items"] = new JsonArray(store.PhraseRows().Select(r => (JsonNode?)new JsonArray(r.Phrase, r.Uses, r.Updated)).ToArray()),
        },
        "chars" => new JsonObject { ["characters"] = string.Concat(Py.Chars(MyCharsStore.Load(MemoryRoot)).Order(StringComparer.Ordinal)) },
        _ => new JsonObject
        {
            ["items"] = new JsonArray(ConfirmedStore.Load(MemoryRoot).Items.Select((e, i) => (e, i)).OrderBy(x => x.e.Item.Char, StringComparer.Ordinal)
                .ThenBy(x => x.i).Select(x => JsonNode.Parse(PythonJson.Dumps(x.e.Raw))).ToArray()),
        },
    };

    /// <summary>When the kind last changed here (a confirmed character both sides have keeps the newer side's).</summary>
    private double TimeOf(string kind)
    {
        string path = Path.Combine(MemoryRoot, kind == "confirmed" ? ConfirmedStore.FileName : kind == "chars" ? MyCharsStore.FileName :
            kind == "glyphs" ? "glyphsense_v79.sqlite3" : "glyphsense_phrases_v797.sqlite3");
        return File.Exists(path) ? new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds() / 1000.0 : AppStore.UnixNow();
    }

    /// <summary>H2, H3 A: the confirmed characters put together; one both sides have in other shapes keeps the newer side's (this computer's
    /// file backed up first when it loses one). The characters taken from the other side.</summary>
    private int MergeConfirmed(JsonArray items, double theirTime, string backup, ref string? backedUp, HandwritingMemoryStore store)
    {
        var theirs = new List<ConfirmedStore.Entry>();
        foreach (var it in items)
        {
            if (it is null) continue;
            using var doc = JsonDocument.Parse(it.ToJsonString());
            if (ConfirmedStore.FromRaw(doc.RootElement) is { } e) theirs.Add(e);
        }
        if (theirs.Count == 0) return 0;
        var mine = ConfirmedStore.Load(MemoryRoot).Items;
        double myTime = File.Exists(Path.Combine(MemoryRoot, ConfirmedStore.FileName)) ? TimeOf("confirmed") : 0;
        static string Shape(IEnumerable<ConfirmedStore.Entry> es) => string.Join("\n", es.Select(e => PythonJson.Dumps(e.Raw)));
        var mineBy = mine.GroupBy(e => e.Item.Char, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.ToList(), StringComparer.Ordinal);
        var theirBy = theirs.GroupBy(e => e.Item.Char, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.ToList(), StringComparer.Ordinal);
        var take = new HashSet<string>(StringComparer.Ordinal);
        bool lost = false;
        foreach (var (ch, their) in theirBy)
        {
            if (!mineBy.TryGetValue(ch, out var my)) { take.Add(ch); continue; }
            if (Shape(my) == Shape(their)) continue;
            if (theirTime > myTime) { take.Add(ch); lost = true; }
        }
        if (take.Count == 0) return 0;
        if (lost) backedUp ??= Backup(store, backup);
        var output = new List<Dictionary<string, object?>>();
        foreach (var e in mine) if (!take.Contains(e.Item.Char)) output.Add(e.Raw);
        foreach (var e in theirs) if (take.Contains(e.Item.Char)) output.Add(e.Raw);
        ConfirmedStore.Write(MemoryRoot, output);
        ConfirmedStore.Forget();
        return take.Count;
    }

    /// <summary>The memory files copied to <paramref name="backup"/>\handwriting before something is cleared or replaced (never deleted).</summary>
    private static string Backup(HandwritingMemoryStore store, string backup)
    {
        string dir = Path.Combine(backup, "handwriting");
        Directory.CreateDirectory(dir);
        foreach (string f in store.MemoryFiles()) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), overwrite: true);
        return dir;
    }
}
