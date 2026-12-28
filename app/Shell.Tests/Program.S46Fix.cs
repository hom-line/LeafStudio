using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Audio;
using DuplexScanPDF.Notes.UI.Views;
using TestNotes.D4B.Core;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static void T155AnchorCounts()
    {
        var stale = new AudioTimelineRecording();
        var live = new AudioTimelineRecording();
        var legacy = new AudioTimelineRecording();
        var (window, vm, _, view, ink) = OpenInk46("ink155", ShellText.Zh, note: root =>
        {
            InkNote46(root, "Ink 155", doc =>
            {
                var page = doc.Pages[0];
                var stroke = page.Layers[0].Elements.OfType<InkElement>().Single();
                var text = page.Layers[0].Elements.OfType<TextElement>().Single();
                foreach (var take in new[] { stale, live, legacy })
                {
                    take.DocumentId = doc.Id;
                    take.StartedUtc = DateTimeOffset.UtcNow;
                    take.DurationMilliseconds = 2000;
                }
                AudioInkAnchor Mark(Guid strokeId, long ms) => new() { PageId = page.Id, StrokeId = strokeId, OffsetMilliseconds = ms };
                stale.InkAnchors = [Mark(Guid.NewGuid(), 500), Mark(Guid.NewGuid(), 1000)];
                live.InkAnchors = [Mark(stroke.Id, 500)];
                legacy.InkAnchors = [Mark(Guid.NewGuid(), 500)];
                doc.TextAudioAnchors =
                [
                    new() { DocumentId = doc.Id, RecordingId = live.RecordingId, PageId = page.Id, TextItemId = text.Id, MediaTimeMs = 750 },
                    new() { DocumentId = doc.Id, RecordingId = legacy.RecordingId, PageId = page.Id, TextItemId = text.Id, MediaTimeMs = 750, AnchorStatus = "disabled" },
                ];
            });
            return "Ink 155";
        });
        try
        {
            var env = _env46!;
            string leaf = env.LeafAudioDirectory(live.DocumentId);
            string old = env.AudioDirectory(legacy.DocumentId);
            string wav = Path.Combine(NewDir("rec155"), "take.wav");
            FakeAudio.Wave(wav, 2000);
            AudioTimelineSidecarStore.Publish(stale, wav, leaf);
            AudioTimelineSidecarStore.Publish(live, wav, leaf);
            AudioTimelineSidecarStore.Publish(legacy, wav, old);
            OpenSessions46(window, view, ink, 3);

            string Row(Guid id) => ink.SessionRows[ink.SessionItems.ToList().FindIndex(r => r.RecordingId == N46(id))];
            True(Row(stale.RecordingId).Contains("文字 0／0　·　筆跡 0／2", StringComparison.Ordinal),
                "Leaf row distinguishes stale strokes from the two original markers");
            True(ink.AudioSessions.Any(s => s.EndsWith("2 筆", StringComparison.Ordinal)), "timeline shows the two original markers");
            True(Row(live.RecordingId).Contains("文字 1／1　·　筆跡 1／1", StringComparison.Ordinal),
                "Leaf row includes the active text and ink markers");
            True(Row(legacy.RecordingId).Contains("文字 0／1　·　筆跡 0／1 · test_notes（唯讀）", StringComparison.Ordinal) &&
                 ink.SessionItems.Single(r => r.Source == AudioSessionSource.TestNotes).ReadOnly,
                "legacy row counts disabled text and missing ink separately and remains read only");
        }
        finally { Close46d(window, vm, ink); }
    }

    private static void T156LanguageLive()
    {
        var (window, vm, detail, view, ink) = OpenInk46("ink156", ShellText.Zh, note: root =>
        {
            InkNote46(root, "Ink 156");
            return "Ink 156";
        });
        var fake = Fake46d();
        try
        {
            var notes = vm.Notes!;
            var env = _env46!;
            var session = ink.Session!;
            Guid doc = session.Document.Id;
            var leaf = Recording46e(doc, env.LeafAudioDirectory(doc));
            var legacy = Recording46e(doc, env.AudioDirectory(doc));

            ink.SelectedPageIndex = 1;
            ink.AddStroke(Line46(150, 260, 310, 275).Samples, DateTimeOffset.UtcNow, 250);
            Guid page = ink.CurrentPage!.Id;
            Guid[] strokes = session.Ink(1).Select(s => s.Id).ToArray();
            string savedNoteHash = Sha(ink.Entry.Path);
            True(ink.HasUnsaved, "a stroke is unsaved before changing the language");

            ink.TimelineCommand.Execute(null);
            Pump(() => ink.AudioSessions.Count == 2, 10);
            int timelineRow = 1;
            ink.SessionIndex = timelineRow;
            Pump(() => ink.AudioReady && ink.LoadedFromTestNotes, 10);
            var player = fake.LastPlayer ?? throw new InvalidOperationException("playback was not opened");
            Eq(N46(legacy) + ".wav", Path.GetFileName(player.Path), "the expected recording is open");
            Wait(ink.PlayAsync());
            fake.Clock += 250;
            Pump(() => ink.Position == 250, 5);

            OpenSessions46(window, view, ink, 2);
            ink.SessionSort = 2;
            Pump(() => !ink.SessionsBusy, 10);
            Select46(ink, N46(leaf));
            Run46(() => ink.SessionsRefreshCommand.Execute(null), ink);
            int managerRow = ink.SessionRow;
            string metadata = new SessionMetadataStore(env.LeafSessionRoots.Metadata).FilePath(N46(doc));
            string metadataHash = Sha(metadata);
            string typedName = "draft name";
            Named<TextBox>(view, InkSessionNames.Name).Text = typedName;
            Wait(ink.StartRecordingAsync());
            True(ink.IsRecordingActive && ink.IsPlaying, "both fake devices are active");
            int opened = fake.PlayersOpened;
            int seeks = player.Seeks.Count;
            string[] deviceCalls = fake.Calls.ToArray();

            var record = Named<Button>(view, InkAudioNames.Record);
            var managerList = Named<ListBox>(view, InkSessionNames.List);
            var timelineList = Named<ComboBox>(view, InkAudioNames.Sessions);
            var sortList = Named<ComboBox>(view, InkSessionNames.Sort);
            var pageList = Named<ListBox>(view, InkNames.PageList);

            void Check(string lang, string row, string summary, string strokesLabel, string sort, string recording, string timeline, string button)
            {
                Eq(lang, ink.Language, "language reached the existing editor");
                True(ReferenceEquals(ink, detail.InkEditor) && window.GetVisualDescendants().OfType<InkEditorView>().Single() == view,
                    "the same editor and view stayed open");
                True(ink.SessionRows.All(s => s.Contains(row, StringComparison.Ordinal)), "the manager rows changed language");
                True(ink.SessionsStatus.Contains(summary, StringComparison.Ordinal), "the manager summary changed language");
                True(ink.AudioSessions.All(s => s.Contains(strokesLabel, StringComparison.Ordinal)), "the timeline labels changed language");
                Eq(sort, ink.SortNames[2], "the sort names changed language");
                True(ink.RecordStatus.Contains(recording, StringComparison.Ordinal), "an active recording's status changed language");
                True(ink.TimelineStatus.Contains(timeline, StringComparison.Ordinal), "the timeline status changed language");
                Eq(button, record.Content as string, "the record button changed language");
                Eq(sort, sortList.SelectedItem as string, "the selected sort label is translated");
                Eq(ink.SessionRows[managerRow], managerList.SelectedItem as string, "the manager selection is still visible");
                Eq(ink.AudioSessions[timelineRow], timelineList.SelectedItem as string, "the timeline selection is still visible");
                Eq(1, pageList.SelectedIndex, "the selected page is still visible");
                True(ink.SessionsOpen && ink.TimelineOpen && ink.AudioReady && ink.IsPlaying && ink.IsRecordingActive,
                    "the panels and devices stayed open");
                Eq(opened, fake.PlayersOpened, "playback was never reopened");
                Eq(seeks, player.Seeks.Count, "playback was never repositioned");
                Eq(250L, ink.Position, "the playback position stayed");
                True(fake.Calls.SequenceEqual(deviceCalls), "the switch sent no commands to the recorder or player");
                Eq(timelineRow, ink.SessionIndex, "the timeline selection stayed");
                Eq(N46(leaf), ink.SelectedSession?.RecordingId, "the manager selection stayed");
                Eq(typedName, ink.SessionName, "the in-progress name edit stayed");
                Eq(page, ink.CurrentPage!.Id, "the current page stayed");
                True(ink.HasUnsaved && session.Ink(1).Select(s => s.Id).SequenceEqual(strokes), "the unsaved stroke stayed");
                Eq(savedNoteHash, Sha(ink.Entry.Path), "the note on disk stayed unchanged");
                Eq(metadataHash, Sha(metadata), "the manager did not persist a selection or sort change");
            }

            Check(ShellText.Zh, "本地時間", "有效清單 2 筆", "0 筆", "錄音長度", "錄音中", "錄音已載入", "錄音");
            notes.Language = ShellText.En;
            Pump(() => true);
            Check(ShellText.En, "local time", "2 valid", "0 strokes", "Length", "Recording", "Recording loaded", "Record");
            notes.Language = ShellText.Zh;
            Pump(() => true);
            Check(ShellText.Zh, "本地時間", "有效清單 2 筆", "0 筆", "錄音長度", "錄音中", "錄音已載入", "錄音");
        }
        finally
        {
            fake.Clock += 1000;
            Close46d(window, vm, ink);
        }
    }
}
