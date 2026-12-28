using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Audio;
using DuplexScanPDF.Notes.Ink;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.6d1 (spec _handoff/S4_6D_NOTES_AUDIO_SPEC_zh_TW.md, D228–D234 A): 錄音、底部時間軸、播放. The work is
/// test_notes' vendored code; these tests drive Leaf's editor with a fake microphone, player and clock (D232 A: the
/// real microphone is only used in the manual check M32) and check what is written against test_notes' own readers.</summary>
internal static partial class Program
{
    /// <summary>D232 A: the microphone, the player and the clock for the tests. Nothing here opens a device.</summary>
    internal sealed class FakeAudio : IAudioDevices
    {
        public long Clock;
        public bool SupportsSpeed = true;
        /// <summary>M32 (VMware): the microphone delivered only part of the sound; 1 = all of it.</summary>
        public double CaptureRatio = 1;
        public bool CancelOnStop;
        public int RecordersStarted, PlayersOpened;
        public readonly List<string> Calls = [];
        public FakePlayer? LastPlayer;

        public long NowMilliseconds() => Clock;
        public IAudioRecorder NewRecorder() => new FakeRecorder(this);
        public IAudioPlayer NewPlayer() => LastPlayer = new FakePlayer(this);

        /// <summary>A 16-kHz mono 16-bit WAV (test_notes' format) of the recorded time.</summary>
        internal static void Wave(string path, long ms)
        {
            int data = checked((int)Math.Max(32, ms * 32));
            var bytes = new byte[44 + data];
            using (var w = new BinaryWriter(new MemoryStream(bytes)))
            {
                w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVE"u8);
                w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(16000); w.Write(32000); w.Write((short)2); w.Write((short)16);
                w.Write("data"u8); w.Write(data);
                // a tone that rises and falls each second, so the waveform has shape
                for (int i = 0; i < data / 2; i++) w.Write((short)(Math.Sin(i / 9.0) * (2000 + 6000 * Math.Abs(Math.Sin(i / 16000.0 * Math.PI)))));
            }
            File.WriteAllBytes(path, bytes);
        }

        internal sealed class FakeRecorder(FakeAudio owner) : IAudioRecorder
        {
            private long _since = -1, _total;
            public Task StartAsync() { owner.RecordersStarted++; owner.Calls.Add("rec.start"); _since = owner.Clock; return Task.CompletedTask; }
            public Task PauseAsync() { owner.Calls.Add("rec.pause"); _total += owner.Clock - _since; _since = -1; return Task.CompletedTask; }
            public Task ResumeAsync() { owner.Calls.Add("rec.resume"); _since = owner.Clock; return Task.CompletedTask; }
            public Task StopToAsync(string path)
            {
                owner.Calls.Add("rec.stop");
                if (owner.CancelOnStop) return Task.FromCanceled(new CancellationToken(canceled: true));
                if (_since >= 0) _total += owner.Clock - _since;
                _since = -1;
                Wave(path, (long)(_total * owner.CaptureRatio));
                return Task.CompletedTask;
            }
            public void Dispose() { }
        }

        internal sealed class FakePlayer(FakeAudio owner) : IAudioPlayer
        {
            private long _length, _base, _from;
            private bool _playing;
            public double Speed = 1;
            public readonly List<long> Seeks = [];
            public string? Path;

            public Task<long> OpenAsync(string path)
            {
                owner.PlayersOpened++;
                Path = path;
                _length = (new FileInfo(path).Length - 44) / 32;
                return Task.FromResult(_length);
            }

            private long Now() => _playing ? Math.Min(_length, _base + (long)((owner.Clock - _from) * Speed)) : _base;

            public Task PlayAsync()
            {
                if (_base >= _length) _base = 0;
                _from = owner.Clock;
                _playing = true;
                owner.Calls.Add("play");
                return Task.CompletedTask;
            }

            public Task PauseAsync() { _base = Now(); _playing = false; owner.Calls.Add("pause"); return Task.CompletedTask; }
            public Task StopAsync() { _base = 0; _playing = false; owner.Calls.Add("stop"); return Task.CompletedTask; }

            public Task SeekAsync(long ms)
            {
                Seeks.Add(ms);
                _base = Math.Clamp(ms, 0, _length);
                _from = owner.Clock;
                return Task.CompletedTask;
            }

            public Task<AudioPlayerStatus> StatusAsync()
            {
                long now = Now();
                if (_playing && now >= _length) { _base = _length; _playing = false; }
                return Task.FromResult(new AudioPlayerStatus(now, _playing));
            }

            public bool SupportsSpeed => owner.SupportsSpeed;

            public Task<bool> SetSpeedAsync(double ratio)
            {
                if (!owner.SupportsSpeed && ratio != 1.0) return Task.FromResult(false);
                _base = Now();
                _from = owner.Clock;
                Speed = ratio;
                return Task.FromResult(true);
            }

            public void Dispose() { }
        }
    }

    private static FakeAudio Fake46d() => (FakeAudio)_env46!.Audio;

    /// <summary>A page point in window coordinates, scrolled into view first (the open timeline leaves a small page area).</summary>
    private static Point Visible46d(Window window, InkPageCanvas canvas, InkEditorViewModel ink, double x, double y)
    {
        var at = new Point(x * ink.Zoom, y * ink.Zoom);
        canvas.BringIntoView(new Rect(at.X - 30, at.Y - 30, 60, 60));
        Pump(() => true);
        var w = InWindow(canvas, at, window);
        True(window.InputHitTest(w) is Visual v && (ReferenceEquals(v, canvas) || v.GetVisualAncestors().Contains(canvas)), $"page point {x},{y} is on the page");
        return w;
    }

    /// <summary>Records one take with the toolbar (consent already given): strokes at the given clock times.</summary>
    private static void Consent46d(DuplexScanPDF.Notes.UI.NotesEnvironment env) =>
        File.WriteAllText(env.AudioConsentPath, "{\"dont_ask\":true}");

    private static void Close46d(Window window, ShellViewModel vm, InkEditorViewModel ink)
    {
        if (ink.IsRecordingActive) Wait(ink.StopRecordingAsync());
        if (window.Content is ShellView shell) shell.ConfirmClose = _ => Task.FromResult(true);
        Close(window, vm);
    }

    // ------------------------------------------------------------------ T149 錄音
    /// <summary>T149: 錄音 asks first (D233 A: nothing records before 開始錄音; 不再詢問 is remembered); start, pause,
    /// resume and stop with the fake microphone; strokes get their times only while recording; the take is written
    /// to Leaf's own folder (never test_notes'), a second take is a new file and the first is unchanged; leaving the
    /// note, the PDF export and 匯出與備份 wait for the recording; the 10-minute limit stops and saves; closing Leaf
    /// stops and saves the recording first.</summary>
    private static void T149Recording()
    {
        var (window, vm, detail, view, ink) = OpenInk46("ink149", ShellText.Zh, 1280, root => { InkNote46(root, "Ink 149"); return "Ink 149"; });
        var env = _env46!;
        var fake = Fake46d();
        try
        {
            var canvas = Named<InkPageCanvas>(view, InkNames.Canvas);
            var session = ink.Session!;
            Guid doc = session.Document.Id;
            string leaf = env.LeafAudioDirectory(doc), legacy = env.AudioDirectory(doc);
            Directory.CreateDirectory(legacy);
            Guid old = Recording46e(doc, legacy);
            var legacyBefore = Hashes46e(legacy);
            True(leaf.StartsWith(env.DataDirectory, StringComparison.OrdinalIgnoreCase) && leaf.EndsWith(doc.ToString("N"), StringComparison.Ordinal),
                "Leaf's folder is <data>\\audio\\<DocumentId N>: " + leaf);

            // D233 A: the first time asks; 取消 opens no microphone
            True(!Named<Button>(view, InkAudioNames.RecordPause).IsVisible && !Named<Button>(view, InkAudioNames.RecordStop).IsVisible,
                "pause and stop show only while recording");
            Click46(window, view, InkAudioNames.Record);
            True(ink.AskingRecordConsent && Named<Border>(view, InkAudioNames.ConsentAsk).IsVisible, "the first recording asks first");
            Eq("錄音只存在這台電腦，不會上傳。開始錄音？", Named<TextBlock>(view, "InkRecordConsentText").Text, "the question (D233 A)");
            Eq(0, fake.RecordersStarted, "no microphone before the answer");
            Click46(window, view, InkAudioNames.ConsentNo);
            True(!ink.AskingRecordConsent && !ink.IsRecordingActive && fake.RecordersStarted == 0, "取消: nothing recorded");
            True(!File.Exists(env.AudioConsentPath), "取消 remembers nothing");

            // 開始錄音 with 不再詢問
            fake.Clock = 10_000;
            Click46(window, view, InkAudioNames.Record);
            True(ink.AskingRecordConsent, "asks again");
            ink.NeverAskAgain = true;
            Click46(window, view, InkAudioNames.ConsentYes);
            Pump(() => ink.IsRecordingActive, 5);
            Eq(1, fake.RecordersStarted, "開始錄音 opens the microphone once");
            True(File.Exists(env.AudioConsentPath), "不再詢問 is remembered in Leaf's data folder");
            True(Named<Button>(view, InkAudioNames.RecordPause).IsVisible && Named<Button>(view, InkAudioNames.RecordStop).IsVisible, "pause and stop shown");
            True(!ink.RecordCommand.CanExecute(null), "錄音 waits while a take is open");

            // a stroke at 1.2 s is anchored; while paused a stroke is only counted
            fake.Clock = 11_200;
            Stroke(window, canvas, Page46(canvas, ink, 100, 200, 300, 220));
            fake.Clock = 12_000;
            Click46(window, view, InkAudioNames.RecordPause);
            Pump(() => ink.IsRecordingPaused, 5);
            Eq("繼續錄音", Named<Button>(view, InkAudioNames.RecordPause).Content as string, "the button says 繼續錄音 while paused");
            fake.Clock = 20_000;
            Stroke(window, canvas, Page46(canvas, ink, 100, 260, 300, 280));
            Click46(window, view, InkAudioNames.RecordPause);
            Pump(() => !ink.IsRecordingPaused && ink.IsRecordingActive, 5);
            fake.Clock = 20_500;   // 2.5 s of recording before this stroke (8 s paused)
            Stroke(window, canvas, Page46(canvas, ink, 100, 320, 300, 340));
            Pump(() => ink.RecordStatus.Contains("錨點 2", StringComparison.Ordinal), 5);
            True(ink.RecordStatus.StartsWith("錄音中 · 00:02", StringComparison.Ordinal) && ink.RecordStatus.Contains("收到筆畫 3（暫停時 1）", StringComparison.Ordinal),
                "the recording line: " + ink.RecordStatus);

            // waiting for the recording: leaving, the PDF export, 匯出與備份
            Click46(window, view, InkNames.Done);
            True(detail.InkEditor == ink && !ink.AskingToLeave && ink.Message == "請先停止並儲存目前錄音，再切換筆記。", "完成 waits: " + ink.Message);
            ink.ExportPdfCommand.Execute(null);
            True(!ink.AskingExport && ink.Message.StartsWith("錄音進行中", StringComparison.Ordinal), "the PDF export waits: " + ink.Message);
            string pack = Path.Combine(NewDir("p149"), "x.tnpack");
            Wait(ink.ExportFormatAsync("tnpack", pack));
            True(!File.Exists(pack) && ink.ExchangeReport.StartsWith("錄音進行中", StringComparison.Ordinal), "匯出與備份 waits: " + ink.ExchangeReport);

            // 停止並安全儲存
            fake.Clock = 23_000;
            Click46(window, view, InkAudioNames.RecordStop);
            Pump(() => !ink.IsRecordingActive, 10);
            var takes = Directory.GetFiles(leaf, "*.json");
            Eq(1, takes.Length, "one take in Leaf's folder");
            var first = AudioTimelineSidecarStore.Load(takes[0]);
            Eq(5_000L, first.DurationMilliseconds, "5 s recorded (pause excluded)");
            Eq(8_000L, first.PausedMilliseconds, "8 s paused");
            Eq(2, first.InkAnchors.Count, "two strokes anchored (not the one while paused)");
            Eq(1_200L, first.InkAnchors[0].OffsetMilliseconds, "the first stroke at 1.2 s");
            Eq(2_500L, first.InkAnchors[1].OffsetMilliseconds, "the third stroke at 2.5 s");
            var strokes = session.Ink(0).ToList();
            True(first.InkAnchors.All(a => a.PageId == session.Page(0).Id && strokes.Any(s => s.Id == a.StrokeId)), "anchors name the page and the strokes");
            Eq(1, AudioSessionCatalog.Scan(doc, [session.Page(0).Id, session.Page(1).Id], leaf).Count(e => e.IsValid), "test_notes' catalogue verifies the take");
            True(!Directory.EnumerateFiles(leaf, ".capture-*").Any(), "no staging file left");
            True(ink.RecordStatus.StartsWith("已安全儲存：", StringComparison.Ordinal) && ink.RecordStatus.Contains(first.RecordingId.ToString(), StringComparison.Ordinal),
                "saved message: " + ink.RecordStatus);
            True(fake.Calls.SequenceEqual(["rec.start", "rec.pause", "rec.resume", "rec.stop"]), "the microphone calls: " + string.Join(",", fake.Calls));

            // a second take is a new file; the first is not changed
            var firstFiles = Hashes46e(leaf);
            fake.Clock = 30_000;
            Click46(window, view, InkAudioNames.Record);
            Pump(() => ink.IsRecordingActive, 5);
            True(!ink.AskingRecordConsent, "不再詢問: no question the second time");
            fake.Clock = 31_000;
            Wait(ink.StopRecordingAsync());
            Eq(2, Directory.GetFiles(leaf, "*.json").Length, "a second take");
            var after = Hashes46e(leaf);
            foreach (var (k, v) in firstFiles) Eq(v, after[k], "the first take is unchanged: " + k);
            var legacyAfter = Hashes46e(legacy);
            Eq(legacyBefore.Count, legacyAfter.Count, "test_notes' folder: nothing added");
            foreach (var (k, v) in legacyBefore) Eq(v, legacyAfter[k], "test_notes' recording unchanged: " + k);
            True(old != Guid.Empty && legacyAfter.Keys.Any(k => k.Contains(old.ToString("N"), StringComparison.OrdinalIgnoreCase) || k.Contains(old.ToString(), StringComparison.OrdinalIgnoreCase)),
                "test_notes' take is still there");

            // the 10-minute limit
            fake.Clock = 100_000;
            Click46(window, view, InkAudioNames.Record);
            Pump(() => ink.IsRecordingActive, 5);
            fake.Clock = 100_000 + AudioTake.MaxActiveMilliseconds + 50;
            Pump(() => !ink.IsRecordingActive, 20);
            True(ink.RecordStatus.StartsWith("已達單次錄音上限 10 分鐘", StringComparison.Ordinal), "the limit message: " + ink.RecordStatus);
            Eq(3, Directory.GetFiles(leaf, "*.json").Length, "the limited take was saved");

            // D235 A (M32, VMware): only 60 % of 13 s captured -> test_notes' check refuses it; the WAV is kept apart
            string unverified = env.LeafUnverifiedAudioDirectory(doc);
            fake.CaptureRatio = 0.6;
            fake.Clock = 700_000;
            Click46(window, view, InkAudioNames.Record);
            Pump(() => ink.IsRecordingActive, 5);
            fake.Clock = 713_000;
            var refused = ink.StopRecordingAsync();
            Wait(refused);
            True(!refused.Result, "a refused take reports not saved");
            fake.CaptureRatio = 1;
            True(!ink.IsRecordingActive, "the take is over");
            var keptFiles = Directory.Exists(unverified) ? Directory.GetFiles(unverified) : [];
            True(keptFiles.Length == 1 && keptFiles[0].EndsWith(".wav", StringComparison.Ordinal) && new FileInfo(keptFiles[0]).Length > 7_000 * 32,
                "the sound is kept: " + string.Join(", ", keptFiles));
            True(ink.RecordStatus.StartsWith("錄音沒有通過檢查", StringComparison.Ordinal) && ink.RecordStatus.Contains(keptFiles[0], StringComparison.Ordinal),
                "the message names it: " + ink.RecordStatus);
            Eq(3, Directory.GetFiles(leaf, "*.json").Length, "no sidecar for it");
            Eq(3, Directory.GetFiles(leaf, "*.wav").Length, "not among the recordings");
            True(!Directory.GetFiles(leaf).Any(f => Path.GetFileName(f).StartsWith('.')), "no staging file left");

            // closing Leaf while recording: asks, stops and saves, then asks about the unsaved ink
            fake.Clock = 800_000;
            Click46(window, view, InkAudioNames.Record);
            Pump(() => ink.IsRecordingActive, 5);
            fake.Clock = 801_000;
            var shell = (ShellView)window.Content!;
            var asked = new List<string>();
            shell.ConfirmClose = q => { asked.Add(q); return Task.FromResult(asked.Count == 1); };
            window.Close();
            Pump(() => asked.Count == 2, 10);
            Pump(() => true);
            Eq(vm.T("notes.audio_leave"), asked[0], "closing while recording asks to stop and save");
            Eq(vm.T("notes.ink_leave"), asked[1], "then the unsaved handwriting question");
            True(!ink.IsRecordingActive && window.IsVisible, "the recording stopped; 取消 on the second question keeps the window");
            Eq(4, Directory.GetFiles(leaf, "*.json").Length, "the take was saved before closing");

            // saved, so closing at the end asks nothing
            Wait(ink.SaveAsync());
        }
        finally { Close46d(window, vm, ink); }
    }

    // ------------------------------------------------------------------ T150 時間標記
    /// <summary>T150: a text box changed while recording gets its time in the .tnote (test_notes' TextAudioAnchors, one
    /// undo step); pen points are traced to ink_event_traces_v1; after saving, test_notes' own readers load the note,
    /// the sidecar, the catalogue, the anchor index and the progressive plan; a .tnpack packs Leaf's take.</summary>
    private static void T150TimeMarks()
    {
        var (window, vm, _, view, ink) = OpenInk46("ink150", ShellText.Zh, 1280, root => { InkNote46(root, "Ink 150"); return "Ink 150"; });
        var env = _env46!;
        var fake = Fake46d();
        try
        {
            Consent46d(env);
            var session = ink.Session!;
            Guid doc = session.Document.Id;
            string leaf = env.LeafAudioDirectory(doc);
            var text = session.Elements(0).OfType<TextElement>().Single();

            fake.Clock = 5_000;
            Click46(window, view, InkAudioNames.Record);
            Pump(() => ink.IsRecordingActive, 5);
            // a pen stroke: its points traced (the canvas calls these for the pen; the test calls them directly)
            fake.Clock = 5_400;
            ink.AudioTraceBegin();
            var samples = Enumerable.Range(0, 12).Select(i => new InkSample { X = 120 + i * 10, Y = 400, Pressure = .6 }).ToList();
            foreach (var s in samples) { ink.AudioTraceSample(s.X, s.Y, s.Pressure); fake.Clock += 20; }
            ink.AddStroke(samples, DateTimeOffset.UtcNow, 240);
            var pen = session.Ink(0).Last();
            // the text box: its first change while recording gets the time
            fake.Clock = 6_700;
            ink.BeginTextEdit(text.Id);
            True(ink.EditText("keep me, said at 1.7 s"), "text edited");
            fake.Clock = 6_900;
            True(ink.EditText("keep me, said at 1.7 s!"), "edited again");
            ink.EndTextEdit();
            True(ink.RecordStatus.Contains("已記下文字時間：1 個文字框", StringComparison.Ordinal), "the text time is noted: " + ink.RecordStatus);
            // M32 run 4: the line must survive the recording line's 150 ms refresh
            var ticks = System.Diagnostics.Stopwatch.StartNew();
            Pump(() => ticks.ElapsedMilliseconds > 600, 5);
            True(ink.RecordStatus.Contains("已記下文字時間：1 個文字框", StringComparison.Ordinal) && ink.RecordStatus.Contains("錄音中", StringComparison.Ordinal),
                 "the text line stays after the refresh: " + ink.RecordStatus);
            fake.Clock = 8_000;
            Wait(ink.StopRecordingAsync());
            True(!ink.IsRecordingActive, "stopped");

            var take = AudioTimelineSidecarStore.Load(Directory.GetFiles(leaf, "*.json").Single());
            Eq(3_000L, take.DurationMilliseconds, "3 s");
            var anchor = session.Anchors?.SingleOrDefault(a => a.TextItemId == text.Id);
            True(anchor is not null && anchor.RecordingId == take.RecordingId && anchor.MediaTimeMs == 1_700 && anchor.PageId == session.Page(0).Id
                 && anchor.DocumentId == doc && anchor.AnchorStatus == "active", "the text anchor: " + System.Text.Json.JsonSerializer.Serialize(anchor));
            Eq(pen.Id, take.InkAnchors.Single().StrokeId, "the pen stroke anchored");
            Eq(640L, take.InkAnchors.Single().OffsetMilliseconds, "anchored when the stroke ended, at 0.64 s (test_notes OfferStroke)");
            string traceFile = Path.Combine(leaf, "ink_event_traces_v1", take.RecordingId.ToString("N") + ".ink-events.json");
            True(File.Exists(traceFile), "the pen event trace is published under test_notes' name: " + traceFile);
            var trace = System.Text.Json.JsonSerializer.Deserialize<InkEventTraceFile>(File.ReadAllBytes(traceFile))!;
            True(trace.RecordingId == take.RecordingId && trace.DocumentId == doc && trace.AudioSha256 == take.AudioSha256 && trace.Samples.Count == 12
                 && trace.Samples.All(s => s.StrokeId == pen.Id && s.PageId == session.Page(0).Id), $"the trace: {trace.Samples.Count} points of the pen stroke");
            True(ink.RecordStatus.Contains("筆跡事件時間：12 點", StringComparison.Ordinal), "12 pen points: " + ink.RecordStatus);

            // one undo step takes the text anchor away, redo puts it back
            ink.UndoCommand.Execute(null);
            True(session.Anchors is null || !session.Anchors.Any(a => a.TextItemId == text.Id), "undo removes the text anchor");
            ink.RedoCommand.Execute(null);
            True(session.Anchors?.Any(a => a.TextItemId == text.Id) == true, "redo puts it back");

            // saved: test_notes' readers
            Wait(ink.SaveAsync());
            Pump(() => !ink.IsSaving && !ink.HasUnsaved, 10);
            var back = NoteArchive.Load(ink.Entry.Path).Document;
            var saved = back.TextAudioAnchors?.SingleOrDefault(a => a.TextItemId == text.Id);
            True(saved is not null && saved.MediaTimeMs == 1_700 && saved.RecordingId == take.RecordingId, "the .tnote keeps the text anchor (test_notes' NoteArchive)");
            var unified = UnifiedAudioAnchorIndex.Create(take, back);
            Eq(2, unified.Anchors.Count, "test_notes' index: one text and one ink marker");
            True(unified.Anchors.Any(a => a.Kind == LinkedAudioAnchorKind.Text && a.MediaTimeMs == 1_700) && unified.Anchors.Any(a => a.Kind == LinkedAudioAnchorKind.Ink && a.MediaTimeMs == 640),
                "marker times");
            var plan = AudioInkProgressPlan.Create(AudioInkPlaybackPlan.Create(take, back));
            var frame = plan.FrameAt(600);
            True(frame.VisibleInk.Count == 1 && frame.VisibleInk[0].VisibleSamples is > 0 and <= 12, $"progressive ink at 0.6 s: {frame.VisibleInk.FirstOrDefault()?.VisibleSamples} points");
            var catalog = AudioSessionCatalog.Scan(doc, back.Pages.Select(p => p.Id), leaf);
            True(catalog.Single().IsValid && catalog.Single().InkAnchorCount == 1, "test_notes' catalogue verifies the take");

            // .tnpack: Leaf's take is packed (and test_notes' folder still read)
            string pack = Path.Combine(NewDir("p150"), "x.tnpack");
            Wait(ink.ExportFormatAsync("tnpack", pack));
            var info = PortableNotebookPackage.Inspect(pack);
            Eq(take.RecordingId, info.Manifest.Recordings.Single().RecordingId, "the .tnpack packs Leaf's take");
            True(!Directory.EnumerateDirectories(Path.GetDirectoryName(leaf)!, ".pack-*", SearchOption.AllDirectories).Any(), "the packing copy is removed");
        }
        finally { Close46d(window, vm, ink); }
    }

    // ------------------------------------------------------------------ T151 時間軸
    /// <summary>T151: 時間軸 lists Leaf's and test_notes' recordings (test_notes' read only); play, pause, stop, drag,
    /// speed (1.5× accepted; a player without speed goes back to 1×), zoom and scroll, markers and the marker list
    /// with its filter, previous and next marker (page and outline), the waveform click and keys, Ctrl + right-click
    /// on a stroke and the text box's 「▶ 音訊」 open the recording at that marker, 筆跡跟著播放 shows the ink as
    /// written; the longest UI pause stays under 1.5 s; nothing is written to the note or test_notes' folder.</summary>
    private static void T151Timeline()
    {
        var (window, vm, _, view, ink) = OpenInk46("ink151", ShellText.Zh, 1280, root => { InkNote46(root, "Ink 151"); return "Ink 151"; });
        var env = _env46!;
        var fake = Fake46d();
        try
        {
            Consent46d(env);
            var canvas = Named<InkPageCanvas>(view, InkNames.Canvas);
            var session = ink.Session!;
            Guid doc = session.Document.Id;
            string legacy = env.AudioDirectory(doc);
            Directory.CreateDirectory(legacy);
            Guid old = Recording46e(doc, legacy);
            var legacyBefore = Hashes46e(legacy);
            var text = session.Elements(0).OfType<TextElement>().Single();

            // a take: a stroke on page 1 at 1 s, the text box at 2 s, a stroke on page 2 at 4 s; 6 s long
            fake.Clock = 0;
            Click46(window, view, InkAudioNames.Record);
            Pump(() => ink.IsRecordingActive, 5);
            fake.Clock = 1_000;
            Stroke(window, canvas, Page46(canvas, ink, 100, 200, 300, 220));
            var s1 = session.Ink(0).Last();
            fake.Clock = 2_000;
            ink.BeginTextEdit(text.Id);
            ink.EditText("timed");
            ink.EndTextEdit();
            ink.NextCommand.Execute(null);
            Pump(() => ink.PageIndex == 1, 5);
            fake.Clock = 4_000;
            Stroke(window, canvas, Page46(canvas, ink, 100, 300, 300, 330));
            var s2 = session.Ink(1).Last();
            fake.Clock = 6_000;
            Wait(ink.StopRecordingAsync());
            Wait(ink.SaveAsync());
            Pump(() => !ink.IsSaving && !ink.HasUnsaved, 10);
            session = ink.Session!;
            string notePath = ink.Entry.Path, noteSha = Sha(notePath);
            ink.PrevCommand.Execute(null);
            Pump(() => ink.PageIndex == 0, 5);

            _maxUiSlice = 0;
            Click46(window, view, InkAudioNames.Timeline);
            Pump(() => ink.TimelineOpen && ink.AudioSessions.Count == 2, 10);
            True(Named<Border>(view, InkAudioNames.Dock).IsEffectivelyVisible, "the bottom timeline shows");
            True(ink.AudioSessions[0].StartsWith("✓ ", StringComparison.Ordinal) && !ink.AudioSessions[0].Contains("test_notes", StringComparison.Ordinal), "Leaf's take first: " + ink.AudioSessions[0]);
            True(ink.AudioSessions[1].Contains("test_notes（只播放）", StringComparison.Ordinal), "test_notes' take marked: " + ink.AudioSessions[1]);
            Eq("找到 2 段已驗證錄音；0 段無法驗證。", ink.TimelineStatus, "the list status");
            Eq(0, fake.PlayersOpened, "nothing is opened before a recording is chosen");

            // test_notes' take plays (read only)
            ink.SessionIndex = 1;
            Pump(() => ink.AudioReady, 10);
            True(ink.LoadedFromTestNotes && fake.LastPlayer!.Path!.StartsWith(legacy, StringComparison.OrdinalIgnoreCase), "test_notes' take is played from its folder");
            Eq("錄音已載入；沒有手寫或文字錨點。", ink.TimelineStatus, "an empty take");

            // Leaf's take: markers
            ink.SessionIndex = 0;
            Pump(() => ink.AudioReady && !ink.LoadedFromTestNotes, 10);
            Eq(6_000L, ink.AudioDuration, "6 s");
            Pump(() => ink.Clusters.Count == 3, 5);
            True(ink.Cues.Count == 3 && ink.Cues[0].Label.StartsWith("手寫 · 00:01 · 第 1 頁", StringComparison.Ordinal) && ink.Cues[1].Label.StartsWith("文字 · 00:02 · 第 1 頁", StringComparison.Ordinal),
                "the marker list: " + string.Join(" | ", ink.Cues.Select(c => c.Label)));
            ink.FilterIndex = 1;
            Pump(() => ink.Cues.Count == 1, 5);
            True(ink.Cues[0].Label.StartsWith("文字", StringComparison.Ordinal), "filter 文字");
            ink.FilterIndex = 2;
            Pump(() => ink.Cues.Count == 2, 5);
            ink.FilterIndex = 0;
            Pump(() => ink.Cues.Count == 3, 5);

            // play / pause / stop with the fake clock
            long t0 = fake.Clock = 50_000;
            Click46(window, view, InkAudioNames.Play);
            Pump(() => ink.IsPlaying, 5);
            fake.Clock = t0 + 1_500;
            Pump(() => ink.Position == 1_500, 5);
            Eq("00:01 / 00:06", ink.TimeText, "the time");
            Click46(window, view, InkAudioNames.Pause);
            Pump(() => !ink.IsPlaying, 5);
            fake.Clock += 3_000;
            Pump(() => true);
            Eq(1_500L, ink.Position, "paused: the position stays");
            Click46(window, view, InkAudioNames.Stop);
            Pump(() => ink.Position == 0 && !ink.IsPlaying, 5);
            // played to the end: stops by itself
            Click46(window, view, InkAudioNames.Play);
            fake.Clock += 7_000;
            Pump(() => !ink.IsPlaying && ink.Position == 6_000, 5);

            // the slider (snapping on: 1.05 s goes to the stroke at 1 s)
            Pump(() => ink.WaveWidth > 100, 5);
            ink.SliderValue = 1_050;
            Pump(() => fake.LastPlayer!.Seeks.Count > 0 && fake.LastPlayer.Seeks[^1] == 1_000, 5);
            True(ink.SnapNotice.StartsWith("已吸附到 00:01 的手寫錨點", StringComparison.Ordinal), "snapped: " + ink.SnapNotice);
            ink.AnchorSnap = false;
            ink.SliderValue = 3_210;
            Pump(() => fake.LastPlayer!.Seeks[^1] == 3_210, 5);
            ink.AnchorSnap = true;

            // speed
            ink.SpeedIndex = 3;   // 1.5×
            Pump(() => fake.LastPlayer!.Speed == 1.5, 5);
            Eq(3, ink.SpeedIndex, "1.5× kept");
            Eq("播放速度：1.5×", ink.SpeedInfo, "the speed line");

            // previous / next marker: the page and the outline
            ink.RequestSeek(0);
            ink.NextAnchorCommand.Execute(null);
            Pump(() => ink.Highlight is not null && ink.Position == 1_000, 5);
            True(ink.PageIndex == 0 && Math.Abs(ink.Highlight!.Value.X - Math.Max(0, s1.X - 5)) < .01, "next marker: stroke 1 outlined on page 1");
            ink.NextAnchorCommand.Execute(null);
            Pump(() => ink.Position == 2_000, 5);
            ink.NextAnchorCommand.Execute(null);
            Pump(() => ink.Position == 4_000 && ink.PageIndex == 1, 5);
            True(ink.Message.StartsWith("已跳到第 2 頁的手寫", StringComparison.Ordinal), "the message: " + ink.Message);
            ink.NextAnchorCommand.Execute(null);
            Eq("後面沒有標記。", ink.SnapNotice, "no later marker");
            Pump(() => ink.Highlight is null, 5);   // the outline goes after 1.4 s
            ink.PreviousAnchorCommand.Execute(null);
            Pump(() => ink.Position == 2_000 && ink.PageIndex == 0, 5);

            // the waveform: keys and a click
            var wave = Named<AudioWaveformControl>(view, InkAudioNames.Wave);
            True(ink.WaveKey(AudioTimelineKey.Home, false, false, false) && ink.Position == 0, "Home");
            True(ink.WaveKey(AudioTimelineKey.Right, false, false, false) && ink.Position == 5_000, "→ 5 s");
            True(ink.WaveKey(AudioTimelineKey.End, false, false, false) && ink.Position == 6_000, "End");
            True(ink.WaveKey(AudioTimelineKey.Right, true, false, false) && ink.SnapNotice == "後面沒有標記。", "Ctrl+→ at the end: " + ink.SnapNotice);
            True(ink.WaveKey(AudioTimelineKey.S, false, false, false) && !ink.AnchorSnap && ink.SnapNotice == "錨點吸附：關", "S toggles snapping");
            True(ink.WaveKey(AudioTimelineKey.Left, false, true, false) && ink.Position == 5_000, "Shift+← 1 s");
            ink.WaveKey(AudioTimelineKey.S, false, false, false);
            Eq(AudioTimelineKey.Space, AudioWaveformControl.KeyOf(Avalonia.Input.Key.Space), "Space maps to the waveform's key");
            // The waveform shares the scrollable timeline. Reveal the specific point the pointer will use.
            var click = new Point(wave.Bounds.Width / 2, wave.Bounds.Height - 10);
            wave.BringIntoView(new Rect(click.X - 1, click.Y - 1, 2, 2));
            Pump(() => true);
            var mid = InWindow(wave, click, window);
            window.MouseDown(mid, MouseButton.Left);
            window.MouseUp(mid, MouseButton.Left);
            Pump(() => Math.Abs(ink.Position - 3_000) <= 60 || ink.SnapNotice.StartsWith("附近沒有錨點", StringComparison.Ordinal), 5);
            True(Math.Abs(ink.Position - 3_000) <= 60, "a click in the middle goes to 3 s: " + ink.Position);

            // zoom and scroll
            Click46(window, view, InkAudioNames.ZoomIn);
            Click46(window, view, InkAudioNames.ZoomIn);
            True(ink.Viewport!.Zoom == 3 && ink.CanScrollView && Named<Avalonia.Controls.Primitives.ScrollBar>(view, InkAudioNames.Scroll).IsVisible, "zoom 3× with a scroll bar");
            ink.ViewStart = 0;
            True(ink.WindowText.StartsWith("3× · 00:00–00:02", StringComparison.Ordinal), "the window: " + ink.WindowText);
            Pump(() => ink.Clusters.Count == 2, 5);
            Click46(window, view, InkAudioNames.ZoomFit);
            True(ink.Viewport.Zoom == 1, "全部");

            // jumps from the note: Ctrl + right-click on stroke 1, the text box's 「▶ 音訊」
            ink.RequestSeek(5_500);
            Pump(() => ink.Position == 5_500, 5);
            var on = Visible46d(window, canvas, ink, 200, 210);
            window.MouseMove(on);
            window.MouseDown(on, MouseButton.Right, RawInputModifiers.Control);
            window.MouseUp(on, MouseButton.Right, RawInputModifiers.Control);
            Pump(() => ink.Position == 1_000 && ink.Highlight is not null, 10);
            True(ink.Message == "已開啟這個筆畫的錄音。" || ink.Message.StartsWith("已跳到", StringComparison.Ordinal), "Ctrl + right-click: " + ink.Message);
            var t = session.Elements(0).OfType<TextElement>().Single();
            double bw = 55;
            var head = Visible46d(window, canvas, ink, t.X + t.Width - 1 - bw / 2, t.Y + 1 + 12);
            window.MouseMove(head);
            window.MouseDown(head, MouseButton.Left);
            window.MouseUp(head, MouseButton.Left);
            Pump(() => ink.Position == 2_000, 10);
            True(session.Elements(0).OfType<TextElement>().Single().Text == "timed" && ink.EditingText is null, "the header button jumps, the box is not edited");

            // 筆跡跟著播放
            ink.Replay = true;
            ink.RequestSeek(1_000);
            Pump(() => ink.ReplayFrame is { Count: 1 } && ink.PageIndex == 0, 5);
            ink.RequestSeek(4_500);
            Pump(() => ink.ReplayFrame is { Count: 1 } f && f[0].Ink.Id == s2.Id && ink.PageIndex == 1, 5);
            int strokes = session.Ink(1).Count();
            _ = Visible46d(window, canvas, ink, 200, 510);
            Stroke(window, canvas, Page46(canvas, ink, 100, 500, 300, 520));
            Eq(strokes, session.Ink(1).Count(), "the page is not edited during the replay");
            ink.Replay = false;
            Pump(() => ink.ReplayFrame is null, 5);

            // a player without speed: back to 1×
            fake.SupportsSpeed = false;
            ink.SessionIndex = 1;
            Pump(() => ink.AudioReady && ink.LoadedFromTestNotes, 10);
            True(!ink.SpeedEnabled && !Named<ComboBox>(view, InkAudioNames.Speed).IsEnabled, "the speed list is off when the player has no speed");
            Measurements["s46d_timeline_max_pause_s"] = Math.Round(_maxUiSlice, 3);
            True(_maxUiSlice < 1.5, $"timeline UI pause {_maxUiSlice:0.000} s < 1.5 s");

            // hiding closes playback; nothing written
            Click46(window, view, InkAudioNames.Timeline);
            Pump(() => !ink.TimelineOpen && !ink.AudioReady, 5);
            Eq(noteSha, Sha(notePath), "the note file was not written by the timeline");
            Eq(false, ink.HasUnsaved, "no change in the editor");
            var legacyAfter = Hashes46e(legacy);
            Eq(legacyBefore.Count, legacyAfter.Count, "test_notes' folder: no file added");
            foreach (var (k, v) in legacyBefore) Eq(v, legacyAfter[k], "test_notes' take unchanged: " + k);
            _ = old;
        }
        finally { Close46d(window, vm, ink); }
    }
}
