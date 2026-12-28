using Avalonia.Controls;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Dsp.Handwriting;
using DuplexScanPDF.Shell.UI.Sync;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83v (spec _handoff/SYNC_S3_SPEC_zh_TW.md, H1–H6 all A, the user 2026-12-27): the handwriting memory travels row by row,
/// this computer's files keeping the Tk format (D196); 清除 asks the other computer; 本機記憶 off means nothing goes; the calibration and the
/// board's settings never go. Only the tests' own folders and a sync folder; nothing reaches the network.</summary>
internal static partial class Program
{
    private sealed record S683vPc(string Root, HandwritingSync Sync)
    {
        public HandwritingMemoryStore Store => new(Root);
        public string Backup => Path.Combine(Root, "_to_delete", "sync-test");
        public HandwritingReport Run(ISyncFiles files, HandwritingClear answer = HandwritingClear.Ask) => Sync.Sync(files, Backup, answer);
        public List<string> Labels() => Store.GlyphRows().Select(r => r.Label).Order(StringComparer.Ordinal).ToList();
    }

    private static S683vPc S683vComputer(string tag, bool on = true)
    {
        string root = NewDir(tag);
        var sync = new HandwritingSync(root, root) { DeviceName = tag };
        var st = sync.Load();
        st.On = on;
        sync.Save(st);
        return new(root, sync);
    }

    private static void S683vWrite(S683vPc pc, string label, double x = 0.1) =>
        True(pc.Store.RememberGlyph([new List<(double X, double Y)> { (x, 0.2), (0.5, 0.6), (0.7, 0.9) }], label), "wrote " + label);

    private static void S683vConfirm(S683vPc pc, string ch, double bend)
    {
        var entry = ConfirmedStore.ItemFromInk(ch, [new List<(double X, double Y)> { (0.2, 0.2), (0.5, bend), (0.8, 0.8) }, new List<(double X, double Y)> { (0.2, 0.8), (0.8, 0.2) }], (300, 300));
        True(entry is not null, "an item for " + ch);
        ConfirmedStore.Add([entry], pc.Root);
    }

    private static string S683vFile(S683vPc pc, string name) => Path.Combine(pc.Root, name);

    /// <summary>T924 (H2, H3 A): two computers wrote other characters (one the same, with the same strokes): after syncing both have all of
    /// them, the same one once. A phrase keeps the larger use count, never added up: back and forth leaves the counts and sends nothing.</summary>
    private static void T924SyncHandwritingMerge()
    {
        var files = new FolderProvider(NewDir("t924-remote"));
        var a = S683vComputer("t924a");
        var b = S683vComputer("t924b");
        S683vWrite(a, "甲");
        S683vWrite(a, "乙", 0.2);
        S683vWrite(b, "丙", 0.3);
        S683vWrite(b, "甲");
        foreach (var _ in Enumerable.Range(0, 3)) True(a.Store.RememberPhrase("你好嗎"), "a phrase");
        True(b.Store.RememberPhrase("你好嗎"), "the same phrase once");
        True(b.Store.RememberPhrase("謝謝你"), "another phrase");

        var ra = a.Run(files);
        Eq("0|0|True", $"{ra.Glyphs}|{ra.Phrases}|{ra.Sent}", "the first: nothing came, everything went");
        var rb = b.Run(files);
        Eq("1|0", $"{rb.Glyphs}|{rb.Phrases}", "乙 came (甲 is the same example); no new phrase");
        var ra2 = a.Run(files);
        Eq("1|1", $"{ra2.Glyphs}|{ra2.Phrases}", "丙 and 謝謝你 came");
        Eq("丙,乙,甲", string.Join(",", a.Labels()), "this computer: all, once each");
        Eq("丙,乙,甲", string.Join(",", b.Labels()), "the other: all, once each");
        int Uses(S683vPc pc, string p) => pc.Store.PhraseRows().Single(r => r.Phrase == p).Uses;
        Eq("3|3|1|1", $"{Uses(a, "你好嗎")}|{Uses(b, "你好嗎")}|{Uses(a, "謝謝你")}|{Uses(b, "謝謝你")}", "the larger count on both");
        foreach (var _ in Enumerable.Range(0, 3))
        {
            var x = a.Run(files);
            var y = b.Run(files);
            Eq("0|0|False|0|0|False", $"{x.Glyphs}|{x.Phrases}|{x.Sent}|{y.Glyphs}|{y.Phrases}|{y.Sent}", "back and forth: nothing comes, nothing goes");
        }
        Eq("3|3|3|3", $"{Uses(a, "你好嗎")}|{Uses(b, "你好嗎")}|{a.Store.GlyphCount()}|{b.Store.GlyphCount()}", "the counts did not grow");
        Eq(2, a.Store.PhraseCount(), "two phrases");
    }

    /// <summary>T925 (H1 A): this computer's 本機記憶 off: nothing goes and nothing comes (the report says so); the sync off: nothing at all.</summary>
    private static void T925SyncHandwritingMemoryOff()
    {
        string remote = NewDir("t925-remote");
        var files = new FolderProvider(remote);
        var a = S683vComputer("t925a");
        S683vWrite(a, "甲");
        False(a.Store.SetEnabled(false), "本機記憶 off");
        False(a.Sync.MemoryOn(), "known as off");
        var r = a.Run(files);
        True(r.Off, "the report says it is off");
        False(File.Exists(Path.Combine(remote, FolderProvider.NotesFolder, HandwritingSync.ListFile)), "nothing went");
        var b = S683vComputer("t925b");
        S683vWrite(b, "乙");
        b.Run(files);
        True(a.Run(files).Off, "still off");
        Eq("甲", string.Join(",", a.Labels()), "nothing came");
        True(a.Store.SetEnabled(true), "on again");
        Eq(1, a.Run(files).Glyphs, "now 乙 comes");
        var off = S683vComputer("t925c", on: false);
        False(off.Sync.Load().On, "the handwriting not ticked (H5 A: off by default)");
        Eq(false, new HandwritingSync(NewDir("t925d"), NewDir("t925e")).Load().On, "a new computer: off");
    }

    /// <summary>T926 (H4 A): 清除 on one computer is asked about on the other: 保留 sends this one's memory up again (the first gets it back
    /// next time); 清除 backs this one's files up to _to_delete first, then clears. Asked once.</summary>
    private static void T926SyncHandwritingClear()
    {
        var files = new FolderProvider(NewDir("t926-remote"));
        var a = S683vComputer("t926a");
        var b = S683vComputer("t926b");
        S683vWrite(a, "甲");
        S683vWrite(b, "乙", 0.3);
        True(a.Store.RememberPhrase("早安你好"), "a phrase");
        a.Run(files);
        b.Run(files);
        a.Run(files);
        Eq("2|2", $"{a.Store.GlyphCount()}|{b.Store.GlyphCount()}", "both have both");

        // 清除 here (as 清除本機筆跡記憶… does)
        a.Store.ClearGlyphs();
        a.Sync.NoteCleared(HandwritingSync.GlyphKinds);
        a.Run(files);
        Eq(0, a.Store.GlyphCount(), "the other side's characters not taken back in");
        Eq(1, a.Store.PhraseCount(), "the phrases were not cleared");
        var ask = b.Run(files);
        True(ask.ClearWait, "the other computer is asked first");
        Eq(2, b.Store.GlyphCount(), "nothing cleared before the answer");
        var keep = b.Run(files, HandwritingClear.Keep);
        False(keep.ClearWait || keep.Cleared, "保留");
        True(keep.Sent, "this computer's memory goes up again");
        False(b.Run(files).ClearWait, "asked once");
        Eq(2, a.Run(files).Glyphs, "the first computer gets them back");

        a.Store.ClearGlyphs();
        a.Sync.NoteCleared(HandwritingSync.GlyphKinds);
        a.Run(files);
        True(b.Run(files).ClearWait, "a new 清除: asked again");
        var clear = b.Run(files, HandwritingClear.Clear);
        True(clear.Cleared, "清除");
        Eq(0, b.Store.GlyphCount(), "cleared here too");
        Eq(1, b.Store.PhraseCount(), "the phrases stay (清除 was of the characters)");
        True(clear.Backup is { } dir && File.Exists(Path.Combine(dir, "glyphsense_v79.sqlite3")), "the old file in _to_delete first");
        True(clear.Backup!.StartsWith(Path.Combine(b.Root, "_to_delete"), StringComparison.OrdinalIgnoreCase), "under _to_delete");
        False(b.Run(files).ClearWait, "not asked again");
        Eq("0|0", $"{a.Store.GlyphCount()}|{b.Store.GlyphCount()}", "both empty");
        a.Sync.Forget();
        Eq("", a.Sync.Load().PendingId, "signed out: nothing waiting");
    }

    /// <summary>T927 (D196, H2 A): what the sync writes is in the Tk format: the same tables as the board makes, the strokes as written,
    /// 「我的字」 and the confirmed characters as the Tk JSON (the bytes the board's own code writes).</summary>
    private static void T927SyncHandwritingTkFormat()
    {
        var files = new FolderProvider(NewDir("t927-remote"));
        var a = S683vComputer("t927a");
        var b = S683vComputer("t927b");
        S683vWrite(a, "甲");
        True(a.Store.RememberPhrase("一路平安"), "a phrase");
        Eq("甲乙", MyCharsStore.Add("甲乙", a.Root), "my characters");
        S683vConfirm(a, "永", 0.5);
        S683vWrite(b, "丙", 0.4);
        Eq("丙", MyCharsStore.Add("丙", b.Root), "b's character");
        a.Run(files);
        b.Run(files);

        string Schema(string db, string table)
        {
            using var s = new NativeSqlite(db, "SELECT 1");
            return s.Query("SELECT sql FROM sqlite_master WHERE type='table' AND name=?", table).Single()[0] ?? "";
        }
        var fresh = S683vComputer("t927fresh");
        S683vWrite(fresh, "丁");
        True(fresh.Store.RememberPhrase("新年快樂"), "a phrase");
        Eq(Schema(S683vFile(fresh, "glyphsense_v79.sqlite3"), "examples"), Schema(S683vFile(b, "glyphsense_v79.sqlite3"), "examples"), "the examples table as the board makes it");
        Eq(Schema(S683vFile(fresh, "glyphsense_phrases_v797.sqlite3"), "phrases"), Schema(S683vFile(b, "glyphsense_phrases_v797.sqlite3"), "phrases"), "the phrases table");
        Eq(a.Store.GlyphRows().Single(r => r.Label == "甲").Strokes, b.Store.GlyphRows().Single(r => r.Label == "甲").Strokes, "the strokes exactly as written");
        Eq(a.Store.GlyphRows().Single(r => r.Label == "甲").Created, b.Store.GlyphRows().Single(r => r.Label == "甲").Created, "the time kept");
        var tk = S683vComputer("t927tk");
        MyCharsStore.Add("丙乙甲", tk.Root);
        Eq(File.ReadAllText(S683vFile(tk, MyCharsStore.FileName)), File.ReadAllText(S683vFile(b, MyCharsStore.FileName)), "我的字: the Tk JSON");
        Eq(File.ReadAllText(S683vFile(a, ConfirmedStore.FileName)), File.ReadAllText(S683vFile(b, ConfirmedStore.FileName)), "確認過的字樣: the same Tk JSON");
        True(File.ReadAllText(S683vFile(b, ConfirmedStore.FileName)).StartsWith("{\"schema\": \"duplexscanpdf.glyphsense.confirmed-templates.gs07\", \"uploaded\": false", StringComparison.Ordinal), "the Tk writer's JSON");
        Eq("永", string.Concat(ConfirmedStore.Load(b.Root).Items.Select(e => e.Item.Char)), "read back by the board's code");
    }

    /// <summary>T928 (H1 A): the calibration, the board's settings and the 本機記憶 switch never go; the other side holds only the list and
    /// one file per kind.</summary>
    private static void T928SyncHandwritingWhatGoes()
    {
        string remote = NewDir("t928-remote");
        var a = S683vComputer("t928a");
        S683vWrite(a, "甲");
        File.WriteAllText(S683vFile(a, "glyphsense_calibration_v7910.json"), "{\"t928_calibration\": 1.2345}");
        a.Store.SaveBoardSetting("t928_board", false);
        True(a.Store.SetEnabled(true), "本機記憶 on (written to its file)");
        a.Run(new FolderProvider(remote));
        string there = Path.Combine(remote, FolderProvider.NotesFolder);
        Eq("h-chars.json,h-confirmed.json,h-glyphs.json,h-phrases.json,handwriting.json",
            string.Join(",", Directory.GetFiles(there).Select(Path.GetFileName).Order(StringComparer.Ordinal)), "only the list and the four kinds");
        string all = string.Concat(Directory.GetFiles(there).Select(File.ReadAllText));
        foreach (string never in new[] { "t928_calibration", "1.2345", "t928_board", "local_memory", "community_upload" })
            False(all.Contains(never, StringComparison.Ordinal), "not sent: " + never);
        Eq("甲", AppStore.Str(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(there, "h-glyphs.json")))?["items"]?[0]?[0]), "the character went");
    }

    /// <summary>T929 (H2, H3 A): a confirmed character both sides have in other shapes keeps the newer side's, this computer's old file in
    /// _to_delete first; one only one side has goes to the other. Then both are the same and nothing goes back and forth.</summary>
    private static void T929SyncHandwritingConfirmed()
    {
        var files = new FolderProvider(NewDir("t929-remote"));
        var a = S683vComputer("t929a");
        var b = S683vComputer("t929b");
        S683vConfirm(a, "永", 0.3);
        S683vConfirm(a, "和", 0.5);
        File.SetLastWriteTimeUtc(S683vFile(a, ConfirmedStore.FileName), DateTime.UtcNow.AddHours(-2));
        string oldA = File.ReadAllText(S683vFile(a, ConfirmedStore.FileName));
        a.Run(files);
        S683vConfirm(b, "永", 0.7);
        var rb = b.Run(files);
        Eq(1, rb.Confirmed, "和 came; 永 is newer here and stays");
        Eq(null, rb.Backup, "nothing of b's replaced");
        var ra = a.Run(files);
        Eq(1, ra.Confirmed, "the newer 永 came");
        True(ra.Backup is { } dir && File.ReadAllText(Path.Combine(dir, ConfirmedStore.FileName)) == oldA, "the old file in _to_delete first");
        string Shape(S683vPc pc, string ch) => string.Join("|", ConfirmedStore.Load(pc.Root).Items.Where(e => e.Item.Char == ch).Select(e => PythonJson.Dumps(e.Raw)));
        Eq(Shape(b, "永"), Shape(a, "永"), "the same 永 on both");
        Eq("和,永", string.Join(",", ConfirmedStore.Load(a.Root).Items.Select(e => e.Item.Char).Order(StringComparer.Ordinal)), "both characters");
        var x = a.Run(files);
        var y = b.Run(files);
        Eq("0|False|0|False", $"{x.Confirmed}|{x.Sent}|{y.Confirmed}|{y.Sent}", "then nothing goes back and forth");
    }

    /// <summary>T930 (H5, H6, H4 A, on screen): 手寫記憶 is off in 同步內容 until ticked; ticked, the first sync asks nothing and says what came;
    /// another computer's 清除 is asked about after 立即同步, and 清除 clears with the old files in _to_delete. No network.</summary>
    private static void T930SyncHandwritingScreen()
    {
        var w = S683rOpen("t930", otherSide: false);
        try
        {
            var other = S683vComputer("t930other");
            S683vWrite(other, "甲");
            True(other.Store.RememberPhrase("生日快樂"), "a phrase there");
            other.Run(new FolderProvider(w.Remote));
            var mine = new HandwritingSync(w.Tk, w.Tk);
            S683vWrite(new S683vPc(w.Tk, mine), "乙", 0.4);

            Click415(w.Panel, SyncNames.Folder);
            var consent = Wait415(w.Panel, SyncNames.ContentsWindow);
            var hw = Need415<CheckBox>(consent, SyncNames.Handwriting);
            Eq(false, hw.IsChecked, "手寫記憶 off by default");
            Eq(null, Find413b<TextBlock>(consent, SyncNames.HandwritingOff), "本機記憶 on: no note");
            hw.IsChecked = true;
            Click415(consent, SyncNames.Agree);
            string said = Message415(w.Panel);
            True(said.Contains("手寫記憶：收到 1 個字、1 個詞。", StringComparison.Ordinal), "the first sync just merged and says what came: " + said);
            True(mine.Load().On, "ticked");
            Eq("乙,甲", string.Join(",", new HandwritingMemoryStore(w.Tk).GlyphRows().Select(r => r.Label).Order(StringComparer.Ordinal)), "both here");

            other.Run(new FolderProvider(w.Remote));
            other.Store.ClearGlyphs();
            other.Sync.NoteCleared(HandwritingSync.GlyphKinds);
            other.Run(new FolderProvider(w.Remote));
            Click415(w.Panel, SyncNames.Now);
            string first = Message415(w.Panel);
            False(first.Contains("手寫記憶：", StringComparison.Ordinal), "the handwriting waits for the answer: " + first);
            var ask = Wait415(w.Panel, SyncNames.ClearWindow);
            True(Need415<Button>(ask, SyncNames.ClearKeep).IsDefault, "保留 is the default");
            Click415(ask, SyncNames.ClearYes);
            string done = Message415(w.Panel);
            True(done.Contains("手寫記憶：已照另一台電腦清除，原本的檔案在 " + Path.Combine(w.Tk, "_to_delete"), StringComparison.Ordinal), "cleared, where the old files are: " + done);
            Eq(0, new HandwritingMemoryStore(w.Tk).GlyphCount(), "cleared here");
            Eq(0, w.Hooks.Http.Calls.Count, "no network");
        }
        finally { Close(w.Window, w.Vm); }
    }
}
