using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI;

/// <summary>S6.59 (M3 A): every small table that keeps its Chinese and English side by side instead of in
/// <see cref="ShellText"/>: signatures, watermark messages, the trust list, document info, OCR choices, header and
/// footer, the help page and the support prompt, durations, icon names. Each language file has their translations in
/// its <c>phrases</c> section, keyed by the English (<see cref="ShellText.Pick(string?, string, string)"/>).
/// tools\s658_export_texts writes them for the translators; T596 checks every translated language has them all.</summary>
public static class UiPhrases
{
    /// <summary>(Chinese, English) pairs, each English once; a blank English is left out.</summary>
    public static IReadOnlyList<(string Zh, string En)> All() =>
        global::DuplexScanPDF.Collection.Signatures.Phrases()
            .Concat(global::DuplexScanPDF.Collection.WmMessages.Phrases())
            .Concat(global::DuplexScanPDF.Collection.TrustStore.Phrases())
            .Concat(global::DuplexScanPDF.Collection.HeaderFooter.Phrases())
            .Concat(DocInfoText.Phrases())
            .Concat(OcrSettings.Phrases())
            .Concat(AppInfo.Phrases())
            .Concat(AppStore.Phrases())
            .Concat(Design.LeafGlyphs.Phrases())
            .Where(p => !string.IsNullOrWhiteSpace(p.En))
            .DistinctBy(p => p.En)
            .ToList();
}
