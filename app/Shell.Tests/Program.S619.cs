extern alias leafcore;

using System.Buffers.Binary;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Audio;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Tools;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.19 T401-T408 (spec _handoff/S6_19_AUDIO_SPEC_zh_TW.md A1-A9 A): audio in the 專案 page's notes. An audio
/// file of the folder open in 檔案 is put in with 插入檔案…, played (one at a time, only when pressed) through a fake
/// player (no sound device is opened), its clip set, the times in the text used, and the system's program used for the
/// formats Windows' player does not play here.</summary>
internal static partial class Program
{
    private sealed record S619World(S611World W, FakeAudio Audio, List<string> Launched);

    /// <summary>A note open in the editor, with tone.wav (2 s), short.wav (1 s) and song.flac (10 s) in 檔案.</summary>
    private static S619World S619Open(IAudioDevices? devices = null)
    {
        string folder = NewDir("s619-files");
        FakeAudio.Wave(Path.Combine(folder, "tone.wav"), 2000);
        FakeAudio.Wave(Path.Combine(folder, "short.wav"), 1000);
        File.WriteAllBytes(Path.Combine(folder, "song.flac"), S619Flac());
        var launched = new List<string>();
        string leaf = NewDir("s619-leaf");
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, folder, writable: false, openInSystem: launched.Add);
        Named<RadioButton>(page, ProjectsPage.Names.TabNotes).IsChecked = true;
        Pump(() => !pvm.Busy && pvm.Tab == 2);
        var audio = new FakeAudio();
        pvm.AudioDevices = devices ?? audio;
        var w = new S611World(window, vm, page, pvm, seed, p, page.Editor, NoteStore.Create(seed.Reg, seed.Art, seed.Tasks).Value);
        S611New(w, "音訊");
        return new S619World(w, audio, launched);
    }

    /// <summary>A FLAC header: 48 kHz stereo, 10 s.</summary>
    private static byte[] S619Flac()
    {
        byte[] data = new byte[42];
        "fLaC"u8.CopyTo(data);
        data[4] = 0x80;
        data[7] = 34;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(8), 4096);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(10), 4096);
        BinaryPrimitives.WriteUInt64BigEndian(data.AsSpan(18), (48000UL << 44) | (1UL << 41) | (15UL << 36) | 480000UL);
        return data;
    }

    /// <summary>Puts <paramref name="name"/> in after block <paramref name="after"/> and waits for its facts.</summary>
    private static void S619Insert(S619World a, string name, int after = -1)
    {
        S616Pick(a.W, name, after);
        S616Insert(a.W);
        Pump(() => a.W.Pvm.NoteBlocks.Where(b => b.Kind == "audio").All(b => b.AudioLabel is not null || b.AudioError is not null), 10);
    }

    private static void S619Wait(S619World a, Func<bool> done) => Pump(() => done() && !a.W.Pvm.Busy, 10);

    private static void S619Tick(S619World a)
    {
        var t = a.W.Pvm.AudioTick();
        Pump(() => t.IsCompleted, 5);
    }

    private static string S619Zh(string key) => ShellText.Get(ShellText.Zh, key);

    // ------------------------------------------------------------------ T401 插入 an audio file (A1-A4 A)

    private static void T401AudioInsert()
    {
        var a = S619Open();
        var w = a.W;
        try
        {
            True(w.Pvm.ImportFiles.Any(f => f.Name == "tone.wav") && w.Pvm.ImportFiles.Any(f => f.Name == "song.flac"), "audio files are offered");
            S616Pick(w, "tone.wav");
            string summary = S69Text(w.Page, NoteEditorView.Names.ImportSummary);
            Eq(string.Format(CultureInfo.InvariantCulture, S619Zh("projects.import.audio"), "WAV", "0:02", "63 KB"), summary, "format, length and size");
            True(!Named<Control>(w.Page, NoteEditorView.Names.ImportAlt).IsVisible, "no description box for audio");
            S616Insert(w);
            Pump(() => w.Pvm.NoteBlocks[0].AudioLabel is not null, 10);
            Eq("audio,paragraph", string.Join(",", w.Pvm.NoteBlocks.Select(b => b.Kind)), "one audio block at the top");
            Eq("〔音訊：tone.wav，長度 0:02〕", S69Text(w.Page, S611Row(0, "Text")), "the block says the file and its length");
            True(Named<Button>(w.Page, S611Row(0, "Play")).IsEnabled && !Named<Control>(w.Page, S611Row(0, "OpenAudio")).IsVisible, "WAV plays here");
            Eq(0, a.Audio.PlayersOpened, "nothing plays by itself (A5 A)");
            // found in the real-window walk-through: the clip's buttons show, and the row is not 只能看
            True(Named<Control>(w.Page, S611Row(0, "ClipStart")).IsVisible && Named<Control>(w.Page, S611Row(0, "ClipClear")).IsVisible, "the clip's buttons are shown");
            True(w.Page.Editor.GetLogicalDescendants().OfType<TextBlock>().All(t => t.Text?.Contains(S619Zh("projects.note.shown_only"), StringComparison.Ordinal) != true), "not 只能看");
            S69Click(w.Page, NoteEditorView.Names.Save);
            Pump(() => !w.Pvm.NoteDirty);
            var block = S611Stored(w, w.Pvm.OpenNote!.Id).Document.Blocks[0];
            True(NoteEditing.Text(block, "artifact_ref").StartsWith("artifact:", StringComparison.Ordinal) && block.Data["start_ms"] is null && block.Data["end_ms"] is null,
                "stored: the artifact, no clip");
            True(block.ProvenanceRefs is null or { Count: 0 }, "the file was not added as a source: no provenance, as a picture (S6.16): " + string.Join(",", block.ProvenanceRefs ?? []));
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T402 播放, 暫停, the slider (A5 A)

    private static void T402AudioPlay()
    {
        var a = S619Open();
        var w = a.W;
        try
        {
            S619Insert(a, "tone.wav");
            S69Click(w.Page, NoteEditorView.Names.Save);
            Pump(() => !w.Pvm.NoteDirty);
            S69Click(w.Page, S611Row(0, "Play"));
            S619Wait(a, () => w.Pvm.AudioPlaying);
            Eq(1, a.Audio.PlayersOpened, "one player");
            string played = a.Audio.LastPlayer!.Path!;
            True(played.Contains("Leaf-open", StringComparison.Ordinal) && played.EndsWith("tone.wav", StringComparison.Ordinal), "plays the temporary copy: " + played);
            True(Named<Control>(w.Page, S611Row(0, "Pause")).IsVisible && !Named<Control>(w.Page, S611Row(0, "Play")).IsVisible, "暫停 is shown while playing");
            a.Audio.Clock += 700;
            S619Tick(a);
            Eq(700L, w.Pvm.AudioPosition, "the position is read");
            Eq("0:00 / 0:02", S69Text(w.Page, S611Row(0, "Time")), "the time");
            Named<Slider>(w.Page, S611Row(0, "Seek")).Value = 1500;
            S619Wait(a, () => w.Pvm.AudioPosition == 1500);
            Eq(1500L, a.Audio.LastPlayer.Seeks[^1], "the slider moves the player");
            Eq("0:01 / 0:02", S69Text(w.Page, S611Row(0, "Time")), "the time follows");
            S69Click(w.Page, S611Row(0, "Pause"));
            S619Wait(a, () => !w.Pvm.AudioPlaying);
            True(a.Audio.Calls.Contains("pause") && Named<Control>(w.Page, S611Row(0, "Play")).IsVisible, "paused");
            a.Audio.Clock += 5000;
            S619Tick(a);
            Eq(1500L, w.Pvm.AudioPosition, "paused: the position stays");
            True(!w.Pvm.NoteDirty, "playing changes nothing in the note");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T403 one at a time (A5 A)

    private static void T403AudioOneAtATime()
    {
        var a = S619Open();
        var w = a.W;
        try
        {
            S619Insert(a, "tone.wav");
            S619Insert(a, "short.wav", after: 0);
            Eq("audio,audio,paragraph", string.Join(",", w.Pvm.NoteBlocks.Select(b => b.Kind)), "two audio blocks");
            S69Click(w.Page, S611Row(0, "Play"));
            S619Wait(a, () => w.Pvm.AudioPlaying);
            var first = a.Audio.LastPlayer!;
            S69Click(w.Page, S611Row(1, "Play"));
            S619Wait(a, () => w.Pvm.AudioPlaying && w.Pvm.AudioIndex == 1);
            Pump(() => a.Audio.Calls.Contains("stop"), 5);
            Eq(2, a.Audio.PlayersOpened, "the second has its own player");
            True(!ReferenceEquals(first, a.Audio.LastPlayer) && a.Audio.LastPlayer!.Path!.EndsWith("short.wav", StringComparison.Ordinal), "the second file plays");
            Eq(1000L, w.Pvm.AudioLength, "its length");
            True(!Named<Control>(w.Page, S611Row(0, "Pause")).IsVisible && Named<Control>(w.Page, S611Row(1, "Pause")).IsVisible, "only the second shows 暫停");
            True(!Named<Slider>(w.Page, S611Row(0, "Seek")).IsEnabled, "the first one's slider rests");
            // removing the block that plays stops it
            S69Click(w.Page, S611Row(1, "Remove"));
            S619Tick(a);
            Eq(null, w.Pvm.AudioBlock, "removed: stopped");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T404 stops on another note and leaving the page (A5 A)

    private static void T404AudioStops()
    {
        var a = S619Open();
        var w = a.W;
        try
        {
            S619Insert(a, "tone.wav");
            S69Click(w.Page, NoteEditorView.Names.Save);
            Pump(() => !w.Pvm.NoteDirty);
            S69Click(w.Page, S611Row(0, "Play"));
            S619Wait(a, () => w.Pvm.AudioPlaying);
            S611New(w, "另一則");
            Eq(null, w.Pvm.AudioBlock, "another note: stopped");
            True(!w.Pvm.AudioPlaying, "not playing");
            Pump(() => a.Audio.Calls.Count(c => c == "stop") == 1, 5);
            S611Pick(w, "音訊");
            Pump(() => !w.Pvm.Busy && w.Pvm.OpenNote?.Title == "音訊");
            Pump(() => w.Pvm.NoteBlocks[0].AudioLabel is not null, 10);
            S69Click(w.Page, S611Row(0, "Play"));
            S619Wait(a, () => w.Pvm.AudioPlaying);
            w.Pvm.Deactivate();
            Eq(null, w.Pvm.AudioBlock, "the page left: stopped");
            Pump(() => a.Audio.Calls.Count(c => c == "stop") == 2, 5);
            Eq(2, a.Audio.PlayersOpened, "each play was the person's");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T405 設為開始／設為結束／清除片段 (A6 A)

    private static void T405AudioClip()
    {
        var a = S619Open();
        var w = a.W;
        try
        {
            S619Insert(a, "tone.wav");
            w.Pvm.SetClipStart(0);
            Pump(() => !w.Pvm.Busy);
            Eq(S619Zh("projects.audio.play_first"), S611Message(w), "play first");
            True(!Named<Button>(w.Page, S611Row(0, "ClipStart")).IsEnabled, "not before it plays");
            S69Click(w.Page, S611Row(0, "Play"));
            S619Wait(a, () => w.Pvm.AudioPlaying);
            a.Audio.Clock += 500;
            S619Tick(a);
            S69Click(w.Page, S611Row(0, "ClipStart"));
            a.Audio.Clock += 1000;
            S619Tick(a);
            S69Click(w.Page, S611Row(0, "ClipEnd"));
            Pump(() => !w.Pvm.Busy);
            var clip = AudioText.Clip(w.Pvm.NoteBlocks[0].Original!);
            Eq(500L, clip.Start, "start");
            Eq(1500L, clip.End, "end");
            Eq("〔音訊：tone.wav，長度 0:02，片段 0:00～0:01〕", S69Text(w.Page, S611Row(0, "Text")), "the clip is shown");
            True(w.Pvm.NoteDirty && w.Pvm.AudioIndex == 0, "unsaved; still the playing block");
            // the clip's end pauses
            a.Audio.Clock += 400;
            S619Tick(a);
            True(!w.Pvm.AudioPlaying && w.Pvm.AudioPosition == 1500, "paused at the clip's end");
            // 播放 at the end starts the clip again
            S69Click(w.Page, S611Row(0, "Play"));
            S619Wait(a, () => w.Pvm.AudioPlaying);
            Eq(500L, a.Audio.LastPlayer!.Seeks[^1], "from the clip's start");
            S69Click(w.Page, NoteEditorView.Names.Undo);
            Pump(() => !w.Pvm.Busy);
            Eq((long?)null, AudioText.Clip(w.Pvm.NoteBlocks[0].Original!).End, "復原 takes the end back");
            S69Click(w.Page, NoteEditorView.Names.Redo);
            S69Click(w.Page, NoteEditorView.Names.Save);
            Pump(() => !w.Pvm.NoteDirty);
            var stored = S611Stored(w, w.Pvm.OpenNote!.Id).Document.Blocks[0];
            Eq("500|1500", stored.Data["start_ms"]!.GetValue<long>() + "|" + stored.Data["end_ms"]!.GetValue<long>(), "saved");
            Eq("〔音訊：tone.wav，長度 0:02，片段 0:00～0:01〕", S69Text(w.Page, S611Row(0, "Text")), "the label is kept after saving");
            S69Click(w.Page, S611Row(0, "ClipClear"));
            Pump(() => !w.Pvm.Busy);
            Eq(((long?)null, (long?)null), AudioText.Clip(w.Pvm.NoteBlocks[0].Original!), "清除片段");
            True(!Named<Button>(w.Page, S611Row(0, "ClipClear")).IsEnabled, "nothing more to clear");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T406 the times in the text (A6 A)

    private static void T406AudioStamps()
    {
        var a = S619Open();
        var w = a.W;
        try
        {
            S611Type(w, S611Row(0, "Text"), "開頭 [0:01] 中間 [1:99] 不算");
            True(w.Page.GetLogicalDescendants().OfType<Control>().All(c => c.Name?.Contains("Stamp", StringComparison.Ordinal) != true),
                "no audio: no time buttons");
            S619Insert(a, "tone.wav");
            int p = w.Pvm.NoteBlocks.FindIndex(b => b.Kind == "paragraph");
            Eq("▶ 從 0:01", S615Button(w, S611Row(p, "Stamp0")), "one button for [0:01]; [1:99] is not a time");
            True(w.Page.GetLogicalDescendants().OfType<Control>().All(c => c.Name != S611Row(p, "Stamp1")), "only one");
            S69Click(w.Page, S611Row(p, "Stamp0"));
            S619Wait(a, () => w.Pvm.AudioPlaying);
            Eq(1000L, a.Audio.LastPlayer!.Seeks[^1], "the first audio plays from 0:01");
            Eq(0, w.Pvm.AudioIndex, "the first audio block");
            S611Type(w, S611Row(p, "Text"), "改成 [0:00] 和 [0:02]");
            True(w.Page.GetLogicalDescendants().OfType<Control>().Any(c => c.Name == S611Row(p, "Stamp1")), "typing changes the buttons");
            Eq(1, a.Audio.PlayersOpened, "typing plays nothing");
            Eq(0, AudioText.Stamps(string.Concat(Enumerable.Repeat("[0:01]", 60))).Count - AudioText.MaxStamps, "at most 50 times a block");
            Eq(3_723_000L, AudioText.Stamps("[1:02:03]")[0].Milliseconds, "hours");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T407 the system's program (A2 A)

    private sealed class S619Refusing : IAudioDevices
    {
        public int Opened;
        public IAudioRecorder NewRecorder() => throw new InvalidOperationException();
        public IAudioPlayer NewPlayer() { Opened++; return new Player(); }
        public long NowMilliseconds() => 0;

        private sealed class Player : IAudioPlayer
        {
            public Task<long> OpenAsync(string path) => Task.FromException<long>(new IOException("MCI refused"));
            public Task PlayAsync() => Task.CompletedTask;
            public Task PauseAsync() => Task.CompletedTask;
            public Task StopAsync() => Task.CompletedTask;
            public Task SeekAsync(long ms) => Task.CompletedTask;
            public Task<AudioPlayerStatus> StatusAsync() => Task.FromResult(new AudioPlayerStatus(0, false));
            public bool SupportsSpeed => false;
            public Task<bool> SetSpeedAsync(double ratio) => Task.FromResult(false);
            public void Dispose() { }
        }
    }

    private static void T407AudioSystemProgram()
    {
        var a = S619Open();
        var w = a.W;
        try
        {
            S616Pick(w, "song.flac");
            True(S69Text(w.Page, NoteEditorView.Names.ImportSummary).Contains(S619Zh("projects.import.audio_system"), StringComparison.Ordinal), "says it opens in the system's program");
            S616Insert(w);
            Pump(() => w.Pvm.NoteBlocks[0].AudioLabel is not null, 10);
            Eq("〔音訊：song.flac，長度 0:10〕", S69Text(w.Page, S611Row(0, "Text")), "FLAC's length from its header");
            True(!Named<Button>(w.Page, S611Row(0, "Play")).IsEnabled && Named<Control>(w.Page, S611Row(0, "OpenAudio")).IsVisible, "no 播放; 用系統程式開啟");
            S69Click(w.Page, S611Row(0, "OpenAudio"));
            Pump(() => a.Launched.Count == 1 && !w.Pvm.Busy, 10);
            True(a.Launched[0].EndsWith("song.flac", StringComparison.Ordinal) && a.Launched[0].Contains("Leaf-open", StringComparison.Ordinal), "the checked copy opens: " + a.Launched[0]);
            Eq(0, a.Audio.PlayersOpened, "Leaf's player is not used");
        }
        finally { S611Close(w); }

        var refusing = new S619Refusing();
        var b = S619Open(refusing);
        try
        {
            S619Insert(b, "tone.wav");
            S69Click(b.W.Page, S611Row(0, "Play"));
            Pump(() => refusing.Opened == 1 && !b.W.Pvm.Busy && S611Message(b.W).Length > 0, 10);
            Eq(S619Zh("projects.audio.cannot_play"), S611Message(b.W), "says the player refused");
            True(!b.W.Pvm.AudioPlaying && b.W.Pvm.AudioBlock is null, "nothing plays");
            True(Named<Control>(b.W.Page, S611Row(0, "OpenAudio")).IsVisible, "用系統程式開啟 is offered");
        }
        finally { S611Close(b.W); }
    }

    // ------------------------------------------------------------------ T408 speed, and the words (A5, A8 A)

    private static void T408AudioSpeedAndText()
    {
        var a = S619Open();
        var w = a.W;
        try
        {
            S619Insert(a, "tone.wav");
            S69Click(w.Page, S611Row(0, "Play"));
            S619Wait(a, () => w.Pvm.AudioPlaying);
            var speed = Named<ComboBox>(w.Page, S611Row(0, "Speed"));
            Eq("0.5×|0.75×|1×|1.25×|1.5×|2×", string.Join("|", speed.ItemsSource!.Cast<string>()), "0.5–2×");
            Eq(2, speed.SelectedIndex, "1× at first");
            speed.SelectedIndex = 4;
            S619Wait(a, () => w.Pvm.AudioSpeed == 1.5);
            Eq(1.5, a.Audio.LastPlayer!.Speed, "the player took 1.5×");
            a.Audio.SupportsSpeed = false;
            speed.SelectedIndex = 5;
            Pump(() => !w.Pvm.Busy && S611Message(w).Length > 0, 5);
            Eq(S619Zh("projects.audio.no_speed"), S611Message(w), "a player that cannot change speed says so");
            Eq(1.0, w.Pvm.AudioSpeed, "back to 1×");
        }
        finally { S611Close(w); }

        foreach (string key in new[] { "projects.import.audio", "projects.import.audio_estimated", "projects.import.audio_system", "projects.audio.play",
                     "projects.audio.pause", "projects.audio.seek", "projects.audio.speed", "projects.audio.clip_start", "projects.audio.clip_end",
                     "projects.audio.clip_clear", "projects.audio.open", "projects.audio.stamp", "projects.audio.none", "projects.audio.play_first",
                     "projects.audio.no_speed", "projects.audio.cannot_play", "projects.audio.missing" })
        {
            string zh = ShellText.Get(ShellText.Zh, key), en = ShellText.Get(ShellText.En, key);
            True(zh != key && en != key && zh != en, key + " has Chinese and English");
        }
        var block = NoteEditing.WithClip(NoteEditing.Audio(leafcore::Leaf.Contracts.ArtifactId.FromGuid(Guid.NewGuid())), 60_000, null);
        Eq("〔音訊：會議.mp3，長度 1:02:03，片段 1:00～結束〕", AudioText.Line(block, AudioText.Label("會議.mp3", 3_723_000)), "the export line (A8 A)");
        Eq("〔音訊〕", AudioText.Line(NoteEditing.Audio(leafcore::Leaf.Contracts.ArtifactId.FromGuid(Guid.NewGuid())), null), "a file that cannot be seen");
    }
}
