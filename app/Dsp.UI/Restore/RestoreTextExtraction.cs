using System.Text;
using Avalonia.Threading;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;

namespace DuplexScanPDF.Shell.UI.Restore;

internal sealed record RestoreTextResult(RestoreDoc Document, long Version, string Languages, string Text);

public sealed partial class RestoreViewModel
{
    internal const int OcrMaxSide = 2000, OcrRetrySide = 1600;

    private sealed class Recognition(IRestoreOcr ocr, RestoreDoc doc, string languages, RestoreComposite input)
    {
        public IRestoreOcr Ocr { get; } = ocr;
        public RestoreDoc Document { get; } = doc;
        public long Version { get; } = doc.Retouch.Version;
        public string Languages { get; } = languages;
        public RestoreComposite? Input { get; private set; } = input;
        public CancellationTokenSource BeforeSend { get; } = new();
        public long CancelStatusRevision { get; set; }

        public void ReleaseSnapshot() => Input = null;
    }

    private sealed record RecognitionReply(string Text, string? Code = null, IReadOnlyList<string>? Missing = null);

    private Recognition? _recognition;
    private IRestoreOcr? _presetSource;
    private Task? _presetLoad;
    private bool _chosenPreset;
    private string _recognitionPreset = OcrSettings.LeafDefaultPreset;

    internal static IReadOnlyList<OcrPreset> RecognitionPresets { get; } = [.. OcrSettings.Presets.Where(OcrSettings.RunsInLeaf)];
    internal OcrPreset RecognitionPreset => OcrSettings.Find(_recognitionPreset)!;
    internal bool RecognitionActive => _recognition is { BeforeSend.IsCancellationRequested: false };
    internal bool CanRecognize => !Busy && !_away && !_disposed && Ocr is not null && _recognition is null;
    internal RestoreTextResult? RecognizedText => Ocr is not null && SelectedDoc is { UpToDate: true, TextResult: { } result } doc &&
        result.Version == doc.Retouch.Version && result.Languages == RecognitionPreset.Languages ? result : null;
    internal bool CanOutputText => !Busy && !_away && RecognizedText is not null;

    // Test seams for bounded encoding and cancellation during a staged file write.
    internal Action<RestoreComposite, Stream, int, CancellationToken>? WriteRecognitionPng { get; set; }
    internal Action<string, Stream, CancellationToken>? WriteTextFile { get; set; }
    internal Action? RecognitionCommitQueued { get; set; }

    internal async Task<bool> LoadRecognitionPreset()
    {
        if (Ocr is not { } ocr) return true;
        if (_presetSource != ocr || _presetLoad is null)
        {
            _presetSource = ocr;
            _presetLoad = ReadPreset(ocr);
        }
        var load = _presetLoad;
        try
        {
            await load;
            return true;
        }
        catch (Exception)
        {
            if (_presetLoad == load)
            {
                _presetLoad = null;
                if (!_disposed && !_away && Ocr == ocr) Status = T("restore.ocr.failed");
            }
            return false;
        }
    }

    private async Task ReadPreset(IRestoreOcr ocr)
    {
        string? label = await Task.Run(() => ocr.DefaultPreset).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!_disposed && Ocr == ocr && !_chosenPreset) SetRecognitionPreset(label);
        });
    }

    internal void ChooseRecognitionPreset(string label)
    {
        _chosenPreset = true;
        SetRecognitionPreset(label);
    }

    private void SetRecognitionPreset(string? label)
    {
        var preset = OcrSettings.Find(label);
        string next = preset is not null && OcrSettings.RunsInLeaf(preset) ? preset.Label : OcrSettings.LeafDefaultPreset;
        if (next == _recognitionPreset) return;
        CancelRecognition();
        _recognitionPreset = next;
        Raise(nameof(RecognitionPreset));
    }

    internal async Task RecognizeText()
    {
        if (!CanRecognize || Ocr is not { } ocr) return;
        long selection = _selectionVersion;
        if (!await LoadRecognitionPreset()) return;
        if (selection != _selectionVersion || !CanRecognize || Ocr != ocr) return;
        if (!CheckRegionTool() || !CheckExportReady()) return;
        var doc = SelectedDoc!;
        var history = doc.Retouch.History;
        var write = WriteRecognitionPng ?? ImageIo.EncodeOcrPng;
        var queued = RecognitionCommitQueued;
        var job = new Recognition(ocr, doc, RecognitionPreset.Languages!, new(doc.Result!, history));
        bool previous = RecognizedText is not null;
        _recognition = job;
        Busy = true;
        Status = T(previous ? "restore.ocr.rerunning" : "restore.ocr.running");

        var reply = await Task.Run(() => RunRecognition(job, write)).ConfigureAwait(false);
        var commit = Dispatcher.UIThread.InvokeAsync(() => FinishRecognition(job, reply));
        queued?.Invoke();
        await commit;
    }

    private RecognitionReply RunRecognition(Recognition job, Action<RestoreComposite, Stream, int, CancellationToken> write)
    {
        var cancel = job.BeforeSend.Token;
        try
        {
            using var png = PrepareRecognitionPng(job, write, cancel);
            // Allow for the work-folder file stream while the service reads the staged PNG.
            using var serviceWork = RetouchBudget.ReserveOcr(64 * 1024);
            cancel.ThrowIfCancellationRequested();
            var reply = job.Ocr.Recognize(png.Bytes, job.Languages, cancel);
            cancel.ThrowIfCancellationRequested();
            string text = string.Join('\n', reply.Lines.SelectMany(line => line.Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                .Where(line => !string.IsNullOrWhiteSpace(line)));
            return new(text);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return new(""); }
        catch (Exception ex) when (ex is RestoreBudgetException or RestoreOcrPngLimitException)
        {
            return new("", "RESTORE_MEMORY_LIMIT");
        }
        catch (AlgoException ex)
        {
            if (ex.Code != "OCR_LANGUAGE_MISSING" || cancel.IsCancellationRequested) return new("", ex.Code);
            IReadOnlyList<string>? missing;
            try { missing = job.Ocr.MissingLanguages(job.Languages); }
            catch (Exception) { missing = null; }
            return new("", ex.Code, missing);
        }
        catch (Exception) { return new("", "OCR_FAILED"); }
    }

    private sealed record RecognitionPng(byte[] Bytes, IDisposable Lease) : IDisposable
    {
        public void Dispose() => Lease.Dispose();
    }

    private RecognitionPng PrepareRecognitionPng(Recognition job,
        Action<RestoreComposite, Stream, int, CancellationToken> write, CancellationToken cancel)
    {
        var input = job.Input!;
        try
        {
            try { return Encode(OcrMaxSide); }
            catch (Exception ex) when (ex is RestoreOcrPngLimitException or RestoreBudgetException)
            {
                return Encode(OcrRetrySide);
            }
        }
        finally { job.ReleaseSnapshot(); }

        RecognitionPng Encode(int side)
        {
            cancel.ThrowIfCancellationRequested();
            var (width, height) = RestoreComposite.ScaledSize(input.Width, input.Height, side);
            int raw = checked((3 * width + 1) * height);
            // Reserve room for uncompressed rows plus deflate and PNG overhead, capped so the exact byte[]
            // needed by IRestoreOcr can coexist with the stream buffer within the 16 MiB allowance.
            int capacity = (int)Math.Min(RestoreRetouchBudget.OcrPngLimit / 2, raw + raw / 32 + 4096L);
            using var bufferLease = RetouchBudget.ReserveOcr(capacity, png: true);
            using var output = new RecognitionPngBuffer(capacity);
            using (RetouchBudget.ReserveOcr(7L * width + 1024 * 1024)) write(input, output, side, cancel);
            cancel.ThrowIfCancellationRequested();
            var payloadLease = RetouchBudget.ReserveOcr(output.Length, png: true);
            try { return new(output.ToArray(), payloadLease); }
            catch { payloadLease.Dispose(); throw; }
        }
    }

    private sealed class RecognitionPngBuffer : MemoryStream
    {
        public RecognitionPngBuffer(int capacity) : base(new byte[capacity], 0, capacity, writable: true, publiclyVisible: true) => SetLength(0);

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.Length > Capacity - Position) throw new RestoreOcrPngLimitException();
            // Calling the span overload on a derived MemoryStream uses Stream's pooling fallback.
            int start = (int)Position;
            long end = Position + buffer.Length;
            if (end > Length) SetLength(end);
            buffer.CopyTo(GetBuffer().AsSpan(start));
            Position = end;
        }
    }

    private bool CancelRecognition()
    {
        if (!RecognitionActive) return false;
        var job = _recognition!;
        job.BeforeSend.Cancel();
        Busy = false;
        Status = T("restore.ocr.cancelWaiting");
        job.CancelStatusRevision = _statusRevision;
        return true;
    }

    private void FinishRecognition(Recognition job, RecognitionReply reply)
    {
        if (_recognition != job) return;
        bool cancelled = job.BeforeSend.IsCancellationRequested;
        _recognition = null;
        job.BeforeSend.Dispose();
        if (_disposed) return;
        if (cancelled)
        {
            if (_statusRevision == job.CancelStatusRevision) Status = T("restore.ocr.ready");
            Raise(nameof(CanRecognize));
            return;
        }

        string? message = null;
        var doc = job.Document;
        if (!_away && doc == SelectedDoc && doc.UpToDate && doc.Retouch.Version == job.Version &&
            RecognitionPreset.Languages == job.Languages && Ocr == job.Ocr)
        {
            if (reply.Code is null)
            {
                doc.TextResult = reply.Text.Length == 0 ? null : new(doc, job.Version, job.Languages, reply.Text);
                message = T(reply.Text.Length == 0 ? "restore.ocr.empty" : "restore.ocr.done");
            }
            else message = RecognitionError(reply, job.Languages);
        }
        Busy = false;
        if (message is not null) Status = message;
        if (_previewRefreshPending) EnsureRetouchPreview();
    }

    private string RecognitionError(RecognitionReply reply, string languages) => reply.Code switch
    {
        "ALGO_NOT_RUNNING" or "ALGO_NOT_INSTALLED" or "ALGO_DEPENDENCY_MISSING" => T("restore.ocr.unavailable"),
        "OCR_UNAVAILABLE" => T("restore.ocr.tesseract"),
        "OCR_LANGUAGE_MISSING" when reply.Missing is { Count: > 0 } missing => F("restore.ocr.missing", string.Join(", ", missing)),
        "OCR_LANGUAGE_MISSING" => F("restore.ocr.checkLanguages", languages),
        "WORKER_TIMEOUT" => T("restore.ocr.timeout"),
        "RESTORE_MEMORY_LIMIT" => T("restore.err.RESTORE_MEMORY_LIMIT"),
        _ => T("restore.ocr.failed"),
    };

    internal void ReportTextCopyFailure() => Status = T("restore.ocr.copyFailed");
    internal void ReportTextSaveFailure() => Status = T("restore.ocr.saveFailed");

    internal Task SaveRecognizedText(string folder, RestoreTextResult result)
    {
        if (!CanOutputText || !ReferenceEquals(result, RecognizedText)) return Task.CompletedTask;
        var doc = result.Document;
        string stem = $"{doc.Source.Stem}_doc{doc.Number}";
        var write = WriteTextFile ?? WritePlainText;
        return Background("restore.status.exporting", cancel =>
        {
            try
            {
                string path = SafeOutput.FreeName(folder, stem, ".txt");
                SafeOutput.WriteNew(path, stream =>
                {
                    cancel.ThrowIfCancellationRequested();
                    write(result.Text, stream, cancel);
                    cancel.ThrowIfCancellationRequested();
                });
                return "restore.ocr.saved";
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return "restore.status.cancelled"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { return "restore.ocr.saveFailed"; }
        }, key => Status = T(key), acceptAfterCancel: true);
    }

    private static void WritePlainText(string text, Stream stream, CancellationToken cancel)
    {
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true);
        const int chunk = 4096;
        for (int i = 0; i < text.Length; i += chunk)
        {
            cancel.ThrowIfCancellationRequested();
            writer.Write(text.AsSpan(i, Math.Min(chunk, text.Length - i)));
        }
    }
}
