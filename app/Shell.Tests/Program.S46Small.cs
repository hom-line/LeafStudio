using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Audio;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.Views;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static void T157KeptImportOnce()
    {
        var (window, vm, _, view, ink) = OpenInk46("ink157", ShellText.Zh);
        var env = _env46!;
        try
        {
            Guid noteId = ink.Session!.Document.Id;
            string keptDir = env.LeafUnverifiedAudioDirectory(noteId);
            Directory.CreateDirectory(keptDir);
            string original = Path.Combine(keptDir, "original.wav");
            string alias = Path.Combine(keptDir, "same-bytes.wav");
            FakeAudio.Wave(original, 2_000);
            File.Copy(original, alias);
            string hash = Sha(original);

            OpenSessions46(window, view, ink, 2);
            Select46(ink, "original");
            Run46(() => ink.SessionsImportKeptCommand.Execute(null), ink);
            var imported = ink.SessionItems.Single(r => r.Source == AudioSessionSource.Leaf);
            True(ink.SessionsStatus.StartsWith("匯入完成，新的一段：", StringComparison.Ordinal), "first import succeeds");
            True(ink.SessionRows.Count(r => r.EndsWith("已匯入", StringComparison.Ordinal)) == 2, "both kept rows with the same bytes are marked");

            void Refuse(string id, string message)
            {
                Select46(ink, id);
                string[] rows = ink.SessionRows.ToArray();
                Run46(() => ink.SessionsImportKeptCommand.Execute(null), ink);
                Eq(message, ink.SessionsStatus, "duplicate refusal");
                True(rows.SequenceEqual(ink.SessionRows), "the list stays the same");
                Eq(1, Directory.GetFiles(env.LeafAudioDirectory(noteId), "*.wav").Length, "one imported recording on disk");
            }
            Refuse("original", "這段保留的錄音已經匯入過，沒有再匯入。");

            Select46(ink, imported.RecordingId);
            ink.SessionsRecycleCommand.Execute(null);
            Yes46(window, view, ink);
            Run46(() => ink.SessionsViewCommand.Execute(null), ink);
            Select46(ink, imported.RecordingId);
            ink.SessionsSnapshotCommand.Execute(null);
            Yes46(window, view, ink);
            True(ink.SelectedSession is { Recycled: true, HasSnapshot: true }, "the imported session is recycled and has a quarantine copy");
            ink.SessionsCloseCommand.Execute(null);
            vm.SetLanguage(ShellText.En);
            OpenSessions46(window, view, ink, 2);
            True(ink.SessionRows.All(r => r.EndsWith("Already imported", StringComparison.Ordinal)), "marked in English after reopening");
            Refuse("same-bytes", "This kept recording was already imported. No new recording was added.");
            Eq(hash, Sha(original), "the kept original is unchanged");
            Eq(hash, Sha(alias), "the duplicate kept file is unchanged");

            string receipts = Path.Combine(env.DataDirectory, "audio_kept_imports", N46(noteId));
            string receipt = Directory.GetFiles(receipts, "*.json").Single();
            File.WriteAllText(receipt, "{ incomplete");
            string damagedHash = Sha(receipt);
            ink.SessionsCloseCommand.Execute(null);
            OpenSessions46(window, view, ink, 2);
            True(ink.SessionsStatus.Contains("Warning: a kept recording’s import receipt is damaged or unreadable.", StringComparison.Ordinal),
                "a damaged receipt is reported when opening the panel");
            True(ink.SessionItems.All(r => !r.KeptImported), "a damaged receipt does not mark either kept row");

            string audio = env.LeafAudioDirectory(noteId);
            string[] audioFiles = Directory.GetFiles(audio).Order(StringComparer.Ordinal).ToArray();
            string[] receiptFiles = Directory.GetFiles(receipts).Order(StringComparer.Ordinal).ToArray();
            string[] keptRows = ink.SessionRows.ToArray();
            Select46(ink, "original");
            Run46(() => Click46(window, view, InkSessionNames.ImportKept), ink);
            Eq("The import receipt is damaged or unreadable, so the recording was not imported to avoid a duplicate: " + receipt,
                ink.SessionsStatus, "the import is refused with the receipt path");
            True(keptRows.SequenceEqual(ink.SessionRows), "refusing the import leaves the kept rows unmarked");
            True(audioFiles.SequenceEqual(Directory.GetFiles(audio).Order(StringComparer.Ordinal)), "no recording or sidecar was added");
            True(receiptFiles.SequenceEqual(Directory.GetFiles(receipts).Order(StringComparer.Ordinal)), "no receipt or backup was added");
            Eq(damagedHash, Sha(receipt), "the damaged receipt is unchanged");
            Eq(hash, Sha(original), "the kept original is unchanged after the refusal");
            Eq(hash, Sha(alias), "the duplicate kept file is unchanged after the refusal");
            vm.SetLanguage(ShellText.Zh);
            Eq("匯入紀錄損壞或無法讀取，為了避免重複匯入，沒有匯入：" + receipt,
                ink.SessionsStatus, "the refusal and receipt path are also shown in Chinese");
        }
        finally { Close46d(window, vm, ink); }
    }

    private static void T158RecordingExportReminder()
    {
        var (window, vm, _, view, ink) = OpenInk46("ink158", ShellText.Zh);
        var fake = Fake46d();
        string target = Path.Combine(NewDir("export158"), "note.txt");
        const string reminder = "錄音進行中：請先停止並儲存錄音，再匯出。";
        try
        {
            Consent46d(_env46!);
            foreach (var (ratio, canceled, status) in new[]
                     {
                         (1.0, false, "已安全儲存"),
                         (0.25, false, "聲音檔保留在"),
                         (1.0, true, "TaskCanceledException"),
                     })
            {
                fake.CaptureRatio = ratio;
                fake.CancelOnStop = canceled;
                Click46(window, view, InkAudioNames.Record);
                Pump(() => ink.IsRecordingActive, 5);
                ink.ExportPdfCommand.Execute(null);
                Wait(ink.ExportFormatAsync("txt", target));
                Eq(reminder, ink.Message, "PDF export waits during recording");
                Eq(reminder, ink.ExchangeReport, "export and backup wait during recording");
                True(!File.Exists(target), "no export was written");
                fake.Clock += 8_000;
                var stop = ink.StopRecordingAsync();
                Wait(stop);
                Eq(ratio == 1 && !canceled, stop.GetAwaiter().GetResult(), "recording verification result");
                True(ink.RecordStatus.Contains(status, StringComparison.Ordinal), "the recording outcome is shown: " + ink.RecordStatus);
                Eq("", ink.Message, "the PDF export reminder is cleared");
                Eq("", ink.ExchangeReport, "the export and backup reminder is cleared");
            }

            Wait(ink.ExportFormatAsync("txt", target));
            string report = ink.ExchangeReport;
            True(File.Exists(target) && report.Length > 0, "an unrelated export result is shown");
            fake.CaptureRatio = 1;
            fake.CancelOnStop = false;
            Click46(window, view, InkAudioNames.Record);
            Pump(() => ink.IsRecordingActive, 5);
            ink.ShowSnapHint(equalSpacing: true);
            string message = ink.Message;
            True(message.Length > 0 && message != reminder, "an unrelated editor message is shown");
            fake.Clock += 2_000;
            Wait(ink.StopRecordingAsync());
            Eq(message, ink.Message, "the unrelated editor message remains");
            Eq(report, ink.ExchangeReport, "the unrelated export result remains");
        }
        finally { Close46d(window, vm, ink); }
    }

    private static void T159TimelineLayout()
    {
        var failures = new List<string>();
        foreach (string language in new[] { ShellText.Zh, ShellText.En })
        {
            var (window, vm, _, view, ink) = OpenInk46("ink159", language);
            try
            {
                Guid id = ink.Session!.Document.Id;
                string audio = _env46!.LeafAudioDirectory(id);
                Directory.CreateDirectory(audio);
                Recording46e(id, audio);
                var canvas = Named<InkPageCanvas>(view, InkNames.Canvas);
                var page = canvas.GetVisualAncestors().OfType<ScrollViewer>().First();
                Click46(window, view, InkAudioNames.Timeline);
                var dock = Named<Border>(view, InkAudioNames.Dock);
                Pump(() => ink.TimelineOpen && ink.AudioSessions.Count == 1 && ink.AudioRefreshCommand.CanExecute(null), 10);
                Named<ComboBox>(dock, InkAudioNames.Sessions).SelectedIndex = 0;
                Pump(() => ink.AudioReady, 10);
                var sizes = new[] { (1280, 820, 360), (1024, 768, 280), (1920, 1080, 360) };
                foreach (var (width, height, minimum) in sizes)
                {
                    window.Width = width;
                    window.Height = height;
                    Pump(() => window.ClientSize == new Size(width, height), 5);
                    var size = $"{width}x{height}";
                    string dimensions = $"{language} {size}: page {page.Viewport.Height:0.0} px, timeline {dock.Bounds.Height:0.0} px, editor {view.Bounds.Height:0.0} px";
                    Console.WriteLine("  T159 " + dimensions);
                    Measurements[$"t159_{language}_{size}_page_px"] = page.Viewport.Height;
                    Measurements[$"t159_{language}_{size}_timeline_px"] = dock.Bounds.Height;
                    if (page.Viewport.Height < minimum) failures.Add(dimensions + $" (page >= {minimum})");
                    if (width == 1920 && dock.Child is ScrollViewer timeline &&
                        (dock.Bounds.Height < 263 || timeline.Extent.Height > timeline.Viewport.Height))
                        failures.Add(dimensions + " (full timeline at desktop size)");
                    foreach (string name in new[] { InkAudioNames.Sessions, InkAudioNames.Play, InkAudioNames.Speed, InkAudioNames.Filter, InkSessionNames.Open })
                    {
                        var control = Named<Control>(dock, name);
                        control.BringIntoView();
                        Pump(() => true);
                        var center = InWindow(control, new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window);
                        if (!control.IsEffectivelyEnabled || window.InputHitTest(center) is not Visual hit ||
                            !(ReferenceEquals(hit, control) || hit.GetVisualAncestors().Contains(control)))
                            failures.Add($"{language} {size}: {name} is reachable");
                    }
                }
            }
            finally { Close46d(window, vm, ink); }
        }
        True(failures.Count == 0, string.Join("; ", failures));
    }
}
