using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI.Restore;

/// <summary>S4.8b (S4_8B_RESTORE_B_SPEC 2.2) contract between ⑥ and the shell for text extraction. The shell owns the
/// algorithm service, the OCR settings and the Tesseract path; ⑥ only sees this. Tests give ⑥ a fake (slow, failing,
/// gated) instead. Every member may block: call it on a worker thread, never on the UI thread.</summary>
public interface IRestoreOcr
{
    /// <summary>The preset label (<see cref="OcrPreset.Label"/>) ⑥ starts with: the saved one, or Leaf's default when
    /// it is missing, unknown or not supported in Leaf (<c>ShellSettings.LoadOcrPreset</c>).</summary>
    string DefaultPreset { get; }

    /// <summary>Runs <c>AlgoOps.Ocr</c> on <paramref name="png"/> with <paramref name="languages"/> (a Tesseract code
    /// such as <c>chi_tra+eng</c>), 150 s reply timeout. Throws <see cref="OperationCanceledException"/> when
    /// <paramref name="beforeSend"/> was cancelled before the command reached the service (nothing was sent), and
    /// <see cref="AlgoException"/> with the service's code otherwise (ALGO_NOT_RUNNING when the service is not running,
    /// OCR_UNAVAILABLE, OCR_LANGUAGE_MISSING, OCR_FAILED, WORKER_TIMEOUT, ...). Once sent, it returns only when the
    /// service answers or times out.</summary>
    OcrResult Recognize(byte[] png, string languages, CancellationToken beforeSend);

    /// <summary>S4.8b2: <see cref="Recognize(byte[], string, CancellationToken)"/> with a Tesseract page layout
    /// (<see cref="AlgoOps.Ocr"/>'s <c>layout</c>: null = psm 3, <c>"column"</c> = psm 4). ③ asks for "column";
    /// ⑥ keeps the three-argument call. A fake that does not override this ignores the layout.</summary>
    OcrResult Recognize(byte[] png, string languages, CancellationToken beforeSend, string? layout) =>
        Recognize(png, languages, beforeSend);

    /// <summary>The parts of <paramref name="languages"/> the Tesseract the service uses has no data for; empty when
    /// all are there; <c>null</c> when that cannot be told (no executable found, the language list cannot be read).</summary>
    IReadOnlyList<string>? MissingLanguages(string languages);
}

/// <summary>The shell's <see cref="IRestoreOcr"/>: the running algorithm service, the saved preset, and the executable
/// the service actually started with (else the component center's choice).</summary>
internal sealed class ShellRestoreOcr(Func<AlgoHost?> host, Func<string> savedPreset, Func<string?> componentTesseract,
    Func<string, IReadOnlySet<string>> languagesOf) : IRestoreOcr
{
    /// <summary>How long one sent OCR command may wait for its reply (AlgoOps.Ocr's default; spec 2.2).</summary>
    public static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(150);

    /// <summary>Test seam: the call that reaches the service (defaults to <see cref="AlgoOps.Ocr"/>), so a test can see
    /// the timeout, languages and layout actually passed without a running service.</summary>
    internal Func<AlgoHost, byte[], string, TimeSpan, CancellationToken, string?, OcrResult> Send { get; init; } =
        (h, png, languages, timeout, beforeSend, layout) => new AlgoOps(h).Ocr(png, languages, timeout, beforeSend, layout);

    public string DefaultPreset => savedPreset();

    public OcrResult Recognize(byte[] png, string languages, CancellationToken beforeSend) =>
        Recognize(png, languages, beforeSend, null);

    public OcrResult Recognize(byte[] png, string languages, CancellationToken beforeSend, string? layout)
    {
        beforeSend.ThrowIfCancellationRequested();
        if (host() is not { } h) throw new AlgoException("ALGO_NOT_RUNNING");
        return Send(h, png, languages, ReplyTimeout, beforeSend, layout);
    }

    public IReadOnlyList<string>? MissingLanguages(string languages)
    {
        if ((host()?.ActiveTesseractPath ?? componentTesseract()) is not { } exe) return null;
        try { return OcrSettings.MissingLanguages(languages, languagesOf(exe)); }
        catch (InvalidOperationException) { return null; }
    }
}
