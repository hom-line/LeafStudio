using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Audio;
using DuplexScanPDF.Notes.Ink;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI;
using TestNotes.D4B.Core;
using TestNotes.D4C.Core;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.6d2 (spec _handoff/S4_6D2_NOTES_AUDIO_SESSIONS_SPEC_zh_TW.md, D236–D241 A): 錄音管理 and 進階錄音 from the
/// bottom timeline. The work is test_notes' vendored cores; these tests use the fake microphone and made-up WAV files,
/// and check that test_notes' folders (isolated copies here) are never written.</summary>
internal static partial class Program
{
    private static string N46(Guid id) => id.ToString("N");

    /// <summary>Opens 錄音管理 from the timeline and waits for the list.</summary>
    private static void OpenSessions46(Window window, InkEditorView view, InkEditorViewModel ink, int rows)
    {
        if (!ink.TimelineOpen) { Click46(window, view, InkAudioNames.Timeline); Pump(() => ink.TimelineOpen && ink.AudioRefreshCommand.CanExecute(null), 10); }
        Click46(window, view, InkSessionNames.Open);
        Pump(() => ink.SessionsOpen && !ink.SessionsBusy && ink.SessionRows.Count == rows, 15);
        True(Named<Border>(view, InkSessionNames.Panel).IsEffectivelyVisible, "錄音管理 shows");
    }

    private static void Select46(InkEditorViewModel ink, string id)
    {
        int i = ink.SessionItems.ToList().FindIndex(r => r.RecordingId == id);
        True(i >= 0, "row " + id + " listed");
        ink.SessionRow = i;
        Pump(() => !ink.SessionsBusy && ink.SelectedSession?.RecordingId == id, 10);
    }

    private static void Run46(Action act, InkEditorViewModel ink)
    {
        act();
        Pump(() => !ink.SessionsBusy, 15);
    }

    private static void Yes46(Window window, InkEditorView view, InkEditorViewModel ink)
    {
        Pump(() => ink.AskingSessions, 5);
        Click46(window, view, InkSessionNames.Yes);
        Pump(() => !ink.AskingSessions && !ink.SessionsBusy, 15);
    }

    /// <summary>A take with one stroke at 1 s (6 s long), recorded with the toolbar.</summary>
    private static Guid Take46d2(Window window, InkEditorView view, InkEditorViewModel ink, InkPageCanvas canvas, FakeAudio fake)
    {
        fake.Clock = 0;
        Click46(window, view, InkAudioNames.Record);
        Pump(() => ink.IsRecordingActive, 5);
        fake.Clock = 1_000;
        Stroke(window, canvas, Page46(canvas, ink, 100, 200, 300, 220));
        fake.Clock = 6_000;
        Wait(ink.StopRecordingAsync());
        Wait(ink.SaveAsync());
        Pump(() => !ink.IsSaving && !ink.HasUnsaved, 10);
        var dir = _env46!.LeafAudioDirectory(ink.Session!.Document.Id);
        return Directory.EnumerateFiles(dir, "*.json").Select(f => AudioTimelineSidecarStore.Load(f)).Single(m => m.InkAnchors.Count == 1).RecordingId;
    }

    /// <summary>test_notes' own names and recycle marks (written here as test_notes would, into the isolated copy).</summary>
    private static void LegacyState46(DuplexScanPDF.Notes.UI.NotesEnvironment env, Guid doc, Guid named, string name, Guid recycled)
    {
        var meta = new DocumentUiMetadata { DocumentId = N46(doc) };
        meta.Renames[N46(named)] = name;
        new SessionMetadataStore(env.LegacySessionRoots.Metadata).Save(meta, null);
        var bin = new RecycleDocument { DocumentId = N46(doc) };
        bin.Entries[N46(recycled)] = new RecycleEntry { RecordingId = N46(recycled), OriginalUtcTicks = DateTime.UtcNow.Ticks, DurationTicks = TimeSpan.FromSeconds(1).Ticks, RecycledUtc = DateTimeOffset.UtcNow };
        new SessionRecycleStore(env.LegacySessionRoots.Recycle).Save(bin, null);
    }

    // ------------------------------------------------------------------ T152 錄音管理
    /// <summary>T152: 錄音管理 lists Leaf's recordings, test_notes' (its own names and recycle marks, read only) and a kept
    /// take; rename and sort go to Leaf's folder; recycle and restore; the timeline follows (recycled ones not listed or
    /// played, a jump to one says why); test_notes' rows refuse changes; test_notes' folders are not written.</summary>
    private static void T152Sessions()
    {
        var (window, vm, _, view, ink) = OpenInk46("ink152", ShellText.Zh, 1280, root => { InkNote46(root, "Ink 152"); return "Ink 152"; });
        var env = _env46!;
        var fake = Fake46d();
        try
        {
            Consent46d(env);
            var canvas = Named<InkPageCanvas>(view, InkNames.Canvas);
            Guid doc = ink.Session!.Document.Id;
            Guid a = Take46d2(window, view, ink, canvas, fake);
            string leafDir = env.LeafAudioDirectory(doc);
            Guid b = Recording46e(doc, leafDir);
            string legacy = env.AudioDirectory(doc);
            Directory.CreateDirectory(legacy);
            Guid l1 = Recording46e(doc, legacy), l2 = Recording46e(doc, legacy);
            LegacyState46(env, doc, l1, "舊的錄音", l2);
            string keptDir = env.LeafUnverifiedAudioDirectory(doc);
            Directory.CreateDirectory(keptDir);
            string kept = Path.Combine(keptDir, "20261123_120000_" + N46(Guid.NewGuid()) + ".wav");
            FakeAudio.Wave(kept, 2_000);
            string tnRoot = Path.GetDirectoryName(env.LegacySessionRoots.Metadata)!;
            var tnBefore = Hashes46e(tnRoot);
            string notePath = ink.Entry.Path, noteSha = Sha(notePath);

            _maxUiSlice = 0;
            Click46(window, view, InkAudioNames.Timeline);
            Pump(() => ink.TimelineOpen && ink.AudioSessions.Count == 3, 10);
            True(ink.TimelineStatus.Contains("另有 1 段在回收區（不列出）", StringComparison.Ordinal), "test_notes' recycled take is not in the timeline: " + ink.TimelineStatus);
            True(ink.AudioSessions.Any(s => s.Contains("舊的錄音", StringComparison.Ordinal) && s.Contains("test_notes", StringComparison.Ordinal)), "test_notes' name in the timeline: " + string.Join(" | ", ink.AudioSessions));

            OpenSessions46(window, view, ink, 4);
            var rows = ink.SessionItems;
            Eq("A,B,K,L1", string.Join(",", rows.Select(r => r.RecordingId == N46(a) ? "A" : r.RecordingId == N46(b) ? "B" : r.RecordingId == N46(l1) ? "L1" : r.KeptPath == kept ? "K" : "?").Order(StringComparer.Ordinal)), "the valid list: Leaf's two, test_notes' named one, the kept take");
            True(rows.Single(r => r.RecordingId == N46(a)).DisplayName.StartsWith("錄音 ", StringComparison.Ordinal), "test_notes' default name");
            True(ink.SessionRows[rows.ToList().FindIndex(r => r.RecordingId == N46(l1))].Contains("舊的錄音", StringComparison.Ordinal) &&
                 ink.SessionRows[rows.ToList().FindIndex(r => r.RecordingId == N46(l1))].Contains("test_notes（唯讀）", StringComparison.Ordinal), "test_notes' row");
            True(ink.SessionRows[^1].StartsWith("沒通過檢查（保留）：", StringComparison.Ordinal), "the kept take last: " + ink.SessionRows[^1]);
            Eq("有效清單 3 筆，回收區總數 0，已排除 0 筆異常資產；沒通過檢查而保留的 1 段。", ink.SessionsStatus, "test_notes' status line");

            // test_notes' row: play and clip only
            Select46(ink, N46(l1));
            True(!ink.SessionsRecycleCommand.CanExecute(null) && !ink.SessionsSaveNameCommand.CanExecute(null) && !ink.RenameEnabled, "test_notes' row: no rename, no recycle");
            True(ink.SessionsPlayCommand.CanExecute(null) && ink.SessionsClipCommand.CanExecute(null), "test_notes' row: play and clip");
            Select46(ink, Path.GetFileNameWithoutExtension(kept));
            True(ink.SessionsImportKeptCommand.CanExecute(null) && !ink.SessionsPlayCommand.CanExecute(null) && !ink.SessionsRecycleCommand.CanExecute(null), "the kept take: import only");

            // rename (Leaf's folder)
            Select46(ink, N46(a));
            Named<TextBox>(view, InkSessionNames.Name).Text = "第一段";
            Click46(window, view, InkSessionNames.SaveName);
            Pump(() => !ink.SessionsBusy && ink.SessionRows.Any(s => s.StartsWith("第一段", StringComparison.Ordinal)), 10);
            Eq("第一段", AudioSessionManager.StoredName(env.LeafSessionRoots, doc, a), "the name is in Leaf's folder");
            Pump(() => ink.AudioSessions.Any(s => s.Contains("第一段", StringComparison.Ordinal)), 10);
            Named<TextBox>(view, InkSessionNames.Name).Text = "   ";
            Click46(window, view, InkSessionNames.SaveName);
            Pump(() => !ink.SessionsBusy, 10);
            Refused46e(ink.SessionsStatus, "操作未完成，資料未更新：", "", "an empty name");

            // sort: test_notes' modes, kept in Leaf's folder; both sides follow
            ink.SessionSort = 2;   // 錄音長度
            Pump(() => !ink.SessionsBusy && ink.SessionItems[0].RecordingId == N46(a), 10);
            Eq(SessionSortMode.DurationDescending, new SessionMetadataStore(env.LeafSessionRoots.Metadata).Load(N46(doc)).Metadata.SortMode, "the sort is kept");
            ink.SessionSort = 0;
            Pump(() => !ink.SessionsBusy, 10);

            // recycle A (asked first); the timeline drops it; a jump to it says why
            Select46(ink, N46(a));
            Click46(window, view, InkSessionNames.Recycle);
            Pump(() => ink.AskingSessions, 5);
            True(ink.SessionsQuestion.Contains("原始 WAV、JSON、筆記與錨點仍保留在磁碟上", StringComparison.Ordinal), "test_notes' question");
            Click46(window, view, InkSessionNames.No);
            Pump(() => !ink.AskingSessions, 5);
            Eq(4, ink.SessionRows.Count, "不 keeps it");
            Click46(window, view, InkSessionNames.Recycle);
            Yes46(window, view, ink);
            Pump(() => ink.SessionRows.Count == 3 && ink.AudioSessions.Count == 2, 10);
            True(AudioSessionManager.IsRecycled(env.LeafSessionRoots, doc, a), "the mark is in Leaf's recycle folder");
            True(File.Exists(Path.Combine(leafDir, N46(a) + ".wav")), "the WAV stays");
            Click46(window, view, InkSessionNames.Close);
            Pump(() => !ink.SessionsOpen, 5);
            var on = Visible46d(window, canvas, ink, 200, 210);
            window.MouseMove(on);
            window.MouseDown(on, MouseButton.Right, RawInputModifiers.Control);
            window.MouseUp(on, MouseButton.Right, RawInputModifiers.Control);
            Pump(() => ink.Message.Contains("回收區", StringComparison.Ordinal), 10);
            Eq("這段錄音在回收區，不能播放。到「錄音管理」的回收區還原以後才能跳過去。", ink.Message, "a jump to a recycled take");
            Eq(false, ink.AudioReady, "nothing opened");

            // the recycle bin: A (Leaf's, can be restored) and test_notes' L2 (read only)
            OpenSessions46(window, view, ink, 3);
            Click46(window, view, InkSessionNames.View);
            Pump(() => !ink.SessionsBusy && ink.ShowRecycled && ink.SessionRows.Count == 2, 10);
            Eq("回收區 2 筆，回收區總數 1，已排除 0 筆異常資產。", ink.SessionsStatus, "the bin's status");
            Select46(ink, N46(l2));
            True(!ink.SessionsRestoreCommand.CanExecute(null) && !ink.SessionsSnapshotCommand.CanExecute(null), "test_notes' recycled take: read only");
            Select46(ink, N46(a));
            Click46(window, view, InkSessionNames.Restore);
            Pump(() => !ink.SessionsBusy && ink.SessionRows.Count == 1, 10);
            Click46(window, view, InkSessionNames.View);
            Pump(() => !ink.SessionsBusy && !ink.ShowRecycled && ink.SessionRows.Count == 4, 10);
            Pump(() => ink.AudioSessions.Count == 3, 10);
            Eq(false, AudioSessionManager.IsRecycled(env.LeafSessionRoots, doc, a), "restored");

            // 開啟錄音: the timeline opens it
            Select46(ink, N46(a));
            Click46(window, view, InkSessionNames.Play);
            Pump(() => !ink.SessionsOpen && ink.AudioReady && !ink.LoadedFromTestNotes && ink.AudioDuration == 6_000, 10);
            Eq(1, ink.Cues.Count, "its stroke marker");

            Measurements["s46d2_sessions_max_pause_s"] = Math.Round(_maxUiSlice, 3);
            True(_maxUiSlice < 1.5, $"錄音管理 UI pause {_maxUiSlice:0.000} s < 1.5 s");
            var tnAfter = Hashes46e(tnRoot);
            Eq(string.Join(",", tnBefore.Keys.Order(StringComparer.Ordinal)), string.Join(",", tnAfter.Keys.Order(StringComparer.Ordinal)), "test_notes' folders: no file added");
            foreach (var (k, v) in tnBefore) Eq(v, tnAfter[k], "test_notes' file unchanged: " + k);
            Eq(noteSha, Sha(notePath), "the note file was not written by 錄音管理");
        }
        finally { Close46d(window, vm, ink); }
    }

    // ------------------------------------------------------------------ T153 隔離
    /// <summary>T153: a recycled take gets a verified quarantine copy (the original unchanged, test_notes' words); restore
    /// verifies the copy; a damaged copy refuses the restore and changes nothing; interrupted transactions are inspected.</summary>
    private static void T153Quarantine()
    {
        var (window, vm, _, view, ink) = OpenInk46("ink153", ShellText.Zh, 1280, root => { InkNote46(root, "Ink 153"); return "Ink 153"; });
        var env = _env46!;
        try
        {
            Guid doc = ink.Session!.Document.Id;
            string leafDir = env.LeafAudioDirectory(doc);
            Guid q = Recording46e(doc, leafDir);
            string wav = Path.Combine(leafDir, N46(q) + ".wav"), wavSha = Sha(wav), json = Path.Combine(leafDir, N46(q) + ".json"), jsonSha = Sha(json);
            _maxUiSlice = 0;
            OpenSessions46(window, view, ink, 1);
            Select46(ink, N46(q));
            Click46(window, view, InkSessionNames.Recycle);
            Yes46(window, view, ink);
            Click46(window, view, InkSessionNames.View);
            Pump(() => !ink.SessionsBusy && ink.ShowRecycled && ink.SessionRows.Count == 1, 10);
            Select46(ink, N46(q));

            // 建立隔離副本
            Click46(window, view, InkSessionNames.Snapshot);
            Pump(() => ink.AskingSessions, 5);
            True(ink.SessionsQuestion.Contains("原始錄音不會移動、修改或刪除", StringComparison.Ordinal), "test_notes' question");
            Click46(window, view, InkSessionNames.Yes);
            Pump(() => !ink.AskingSessions && !ink.SessionsBusy, 15);
            Refused46e(ink.SessionsStatus, "已建立完整隔離副本：", "SHA-256 驗證完成", "the copy");
            var copies = Directory.EnumerateFiles(env.LeafSessionRoots.Quarantine, "*", SearchOption.AllDirectories).ToList();
            True(copies.Any(f => f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) && Sha(f) == wavSha), "a verified WAV copy in Leaf's quarantine folder");
            Eq(wavSha, Sha(wav), "the original WAV unchanged");
            Eq(jsonSha, Sha(json), "the original sidecar unchanged");
            True(ink.SessionRows[0].Contains("已有隔離副本", StringComparison.Ordinal), "the row says so: " + ink.SessionRows[0]);

            // 檢查中斷交易, 手動續接 (nothing interrupted)
            Run46(() => ink.SessionsInspectCommand.Execute(null), ink);
            Refused46e(ink.SessionsStatus, "交易檢查：", "", "inspect");
            Run46(() => ink.SessionsRecoverCommand.Execute(null), ink);
            Refused46e(ink.SessionsStatus, "不可恢復：", "", "recover with nothing to recover");
            Eq(false, ink.AskingSessions, "nothing asked");

            // restore checks the copy: intact → restored
            Run46(() => ink.SessionsRestoreCommand.Execute(null), ink);
            Pump(() => ink.SessionRows.Count == 0, 10);
            Click46(window, view, InkSessionNames.View);
            Pump(() => !ink.SessionsBusy && !ink.ShowRecycled && ink.SessionRows.Count == 1, 10);

            // recycled again, the copy damaged: restore refused, nothing changed
            Select46(ink, N46(q));
            Click46(window, view, InkSessionNames.Recycle);
            Yes46(window, view, ink);
            string copy = copies.First(f => f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) && Sha(f) == wavSha);
            var bytes = File.ReadAllBytes(copy);
            bytes[^1] ^= 0x5A;
            File.WriteAllBytes(copy, bytes);
            Click46(window, view, InkSessionNames.View);
            Pump(() => !ink.SessionsBusy && ink.ShowRecycled && ink.SessionRows.Count == 1, 10);
            Select46(ink, N46(q));
            Run46(() => ink.SessionsRestoreCommand.Execute(null), ink);
            Refused46e(ink.SessionsStatus, "操作未完成，資料未更新：", "", "a damaged copy");
            Eq(1, ink.SessionRows.Count, "still in the recycle bin");
            True(AudioSessionManager.IsRecycled(env.LeafSessionRoots, doc, q), "still marked");
            Eq(wavSha, Sha(wav), "the original WAV still unchanged");
            Eq(jsonSha, Sha(json), "the original sidecar still unchanged");

            Measurements["s46d2_quarantine_max_pause_s"] = Math.Round(_maxUiSlice, 3);
            True(_maxUiSlice < 1.5, $"隔離 UI pause {_maxUiSlice:0.000} s < 1.5 s");
        }
        finally { Close46d(window, vm, ink); }
    }

    // ------------------------------------------------------------------ T154 進階錄音
    /// <summary>T154: a compatible WAV becomes a new recording (an incompatible one is refused in test_notes' words); a part
    /// is saved as a new WAV with a receipt (the original unchanged), also from test_notes' recordings; a kept take is
    /// imported (the kept file stays); while recording, import and changes wait.</summary>
    private static void T154Advanced()
    {
        var (window, vm, _, view, ink) = OpenInk46("ink154", ShellText.Zh, 1280, root => { InkNote46(root, "Ink 154"); return "Ink 154"; });
        var env = _env46!;
        var fake = Fake46d();
        try
        {
            Consent46d(env);
            Guid doc = ink.Session!.Document.Id;
            string legacy = env.AudioDirectory(doc);
            Directory.CreateDirectory(legacy);
            Guid l1 = Recording46e(doc, legacy);
            var legacyBefore = Hashes46e(legacy);
            string keptDir = env.LeafUnverifiedAudioDirectory(doc);
            Directory.CreateDirectory(keptDir);
            string kept = Path.Combine(keptDir, "20261123_120000_" + N46(Guid.NewGuid()) + ".wav");
            FakeAudio.Wave(kept, 2_000);
            string keptSha = Sha(kept);
            string outside = NewDir("ext154");
            string good = Path.Combine(outside, "good.wav");
            FakeAudio.Wave(good, 3_000);
            string goodSha = Sha(good);
            string bad = Path.Combine(outside, "stereo.wav");
            using (var w = new BinaryWriter(File.Create(bad)))
            {
                w.Write("RIFF"u8); w.Write(36 + 4000); w.Write("WAVE"u8);
                w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(44100); w.Write(176400); w.Write((short)4); w.Write((short)16);
                w.Write("data"u8); w.Write(4000); w.Write(new byte[4000]);
            }
            string leafDir = env.LeafAudioDirectory(doc);
            _maxUiSlice = 0;
            OpenSessions46(window, view, ink, 2);

            // 匯入相容 WAV
            Wait(ink.ImportWaveAsync(good));
            Refused46e(ink.SessionsStatus, "匯入完成，新的一段：", "", "import");
            Pump(() => ink.SessionRows.Count == 3, 10);
            var imported = ink.SessionItems.Single(r => r.Source == AudioSessionSource.Leaf);
            Eq(TimeSpan.FromSeconds(3), imported.Duration, "3 s");
            Eq(goodSha, Sha(good), "the external WAV unchanged");
            Pump(() => ink.AudioSessions.Count == 2, 10);
            Wait(ink.ImportWaveAsync(bad));
            Refused46e(ink.SessionsStatus, "匯入拒絕／失敗：", "", "an incompatible WAV");
            Eq(3, ink.SessionRows.Count, "nothing added");

            // 剪一段: from Leaf's and from test_notes' recordings
            Select46(ink, imported.RecordingId);
            ink.ClipBegin = "abc";
            Wait(ink.ExportClipAsync(Path.Combine(outside, "x.wav")));
            Eq("匯出拒絕／失敗：請輸入非負整數毫秒。", ink.SessionsStatus, "numbers only");
            ink.ClipBegin = "100";
            ink.ClipEnd = "600";
            string part = Path.Combine(outside, "part.wav");
            string src = Path.Combine(leafDir, imported.RecordingId + ".wav"), srcSha = Sha(src);
            Wait(ink.ExportClipAsync(part));
            Eq("已另存 500 ms 的新 WAV 與 .clip.json 收據。", ink.SessionsStatus, "the part");
            True(File.Exists(part) && File.Exists(part + ".clip.json"), "the WAV and its receipt");
            Eq(500L, AudioTimelineSidecarStore.ValidateWave(part), "500 ms");
            Eq(srcSha, Sha(src), "the recording unchanged");
            Wait(ink.ExportClipAsync(part));
            Refused46e(ink.SessionsStatus, "匯出拒絕／失敗：", "", "an existing file is not replaced");
            Wait(ink.ExportClipAsync(Path.Combine(Path.GetDirectoryName(legacy)!, "into test_notes.wav")));
            Eq("匯出拒絕／失敗：分段輸出必須存到 Leaf 與 test_notes 的錄音資料夾之外。", ink.SessionsStatus, "not into test_notes' folders");
            Wait(ink.ExportClipAsync(Path.Combine(env.LeafSessionRoots.Quarantine, "x.wav")));
            Eq("匯出拒絕／失敗：分段輸出必須存到 Leaf 與 test_notes 的錄音資料夾之外。", ink.SessionsStatus, "not into Leaf's folders");
            Select46(ink, N46(l1));
            Wait(ink.ExportClipAsync(Path.Combine(outside, "old part.wav")));
            Eq("已另存 500 ms 的新 WAV 與 .clip.json 收據。", ink.SessionsStatus, "a part of test_notes' take");

            // D241 A: the kept take imported
            Select46(ink, Path.GetFileNameWithoutExtension(kept));
            Run46(() => ink.SessionsImportKeptCommand.Execute(null), ink);
            Refused46e(ink.SessionsStatus, "匯入完成，新的一段：", "", "the kept take");
            Pump(() => ink.SessionItems.Count(r => r.Source == AudioSessionSource.Leaf) == 2, 10);
            Eq(keptSha, Sha(kept), "the kept file stays as it was");

            // while recording: import waits, changes are refused (test_notes' words)
            ink.RecordCommand.Execute(null);
            Pump(() => ink.IsRecordingActive, 5);
            Wait(ink.ImportWaveAsync(good));
            Eq("請先停止錄音，再使用匯入／分段功能。", ink.SessionsStatus, "import waits for the recording");
            Select46(ink, imported.RecordingId);
            ink.SessionsRecycleCommand.Execute(null);
            Yes46(window, view, ink);
            Refused46e(ink.SessionsStatus, "操作未完成，資料未更新：", "請先停止錄音或播放，再移到回收區。", "recycle while recording");
            fake.Clock += 1_000;
            Wait(ink.StopRecordingAsync());

            Measurements["s46d2_advanced_max_pause_s"] = Math.Round(_maxUiSlice, 3);
            True(_maxUiSlice < 1.5, $"進階錄音 UI pause {_maxUiSlice:0.000} s < 1.5 s");
            var legacyAfter = Hashes46e(legacy);
            Eq(legacyBefore.Count, legacyAfter.Count, "test_notes' folder: no file added");
            foreach (var (k, v) in legacyBefore) Eq(v, legacyAfter[k], "test_notes' take unchanged: " + k);
        }
        finally { Close46d(window, vm, ink); }
    }
}
