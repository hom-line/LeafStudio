using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.Pdf;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.Preview;
using SkiaSharp;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>S4.6c 匯出 PDF (test_notes ExportPdfUnified_Click): first the choice — 高品質原生 (the PDF pages, with the ink
/// as PDF Ink annotations, D219 A), 相容模式 (every page as a picture) or 取消 —, then where to save it (an existing
/// file is never replaced), then the export in the background; the note and its PDFs are only read. The page being
/// edited is exported as it is now, unsaved changes included (test_notes CaptureCurrentPage).</summary>
public sealed partial class InkEditorViewModel : IInkPageLook
{
    private bool _askingExport, _exporting;

    IReadOnlyList<TextAudioAnchor>? IInkPageLook.Anchors => _session?.Anchors;

    /// <summary>The choice of 匯出 PDF is shown.</summary>
    public bool AskingExport { get => _askingExport; private set => Set(ref _askingExport, value); }

    public bool IsExporting
    {
        get => _exporting;
        private set { if (Set(ref _exporting, value)) Commands(); }
    }

    /// <summary>The view's save dialog: a suggested file name in, the chosen path (or null) out. It never asks to
    /// replace a file: the export refuses one that exists.</summary>
    public Func<string, bool, Task<string?>>? PickPdfTarget { get; set; }

    /// <summary>The last finished export (tests and the manual check read it).</summary>
    public NotePdfExportResult? LastExport { get; private set; }

    /// <summary>The last export that stopped: its code and detail.</summary>
    public NotePdfExportException? LastExportProblem { get; private set; }

    private void AskExport()
    {
        if (_session is null || _gesture || _exporting) return;
        if (IsRecordingActive) { SetMessage("ink.audio.export_wait"); return; }
        CommitTyping();
        EndTextEdit();
        AskingExport = true;
    }

    /// <summary>A file name from the note's title: characters Windows does not allow become "_".</summary>
    private string SuggestedName(bool native)
    {
        string title = string.IsNullOrWhiteSpace(Entry.Title) ? "note" : Entry.Title.Trim();
        foreach (char c in Path.GetInvalidFileNameChars()) title = title.Replace(c, '_');
        if (title.Length > 80) title = title[..80];
        return title + (native ? "" : Tx("ink.export.compatible_suffix")) + ".pdf";
    }

    private async Task ExportAsync(bool native)
    {
        AskingExport = false;
        if (_session is null || _exporting) return;
        if (PickPdfTarget is null) return;
        string? target = await PickPdfTarget(SuggestedName(native), native);
        if (target is null) return;
        await ExportToAsync(target, native);
    }

    /// <summary>Exports to <paramref name="target"/> (the picker calls this; tests call it directly).</summary>
    public async Task<NotePdfExportResult?> ExportToAsync(string target, bool native, CancellationToken cancel = default)
    {
        if (_session is null || _exporting) return null;
        CommitTyping();
        EndTextEdit();
        var (doc, assets) = _session.ExportCopy();
        var engine = _env.Engine.Get();
        LastExport = null;
        LastExportProblem = null;
        if (engine is null)
        {
            LastExportProblem = new NotePdfExportException("ENGINE_UNAVAILABLE", _env.Engine.Problem ?? "");
            SetMessage("ink.export.failed", Tx("ink.export.no_engine"));
            return null;
        }
        IsExporting = true;
        SetMessage("ink.export.running");
        string work = Path.Combine(_env.DataDirectory, "tmp");
        try
        {
            Directory.CreateDirectory(work);
            var result = native
                ? await Task.Run(() => NotePdfExport.ExportNative(doc, assets, engine, target, work, cancel), cancel)
                : await ExportCompatibleAsync(doc, assets, engine, target, work, cancel);
            LastExport = result;
            SetMessage(result.Kind switch
            {
                NotePdfExportKind.NativePages => "ink.export.done_pages",
                NotePdfExportKind.NativeInk => "ink.export.done_ink",
                _ => "ink.export.done_compatible",
            }, Path.GetFileName(result.Path));
            return result;
        }
        catch (Exception ex) when (ex is NotePdfExportException or NotSupportedException or InvalidDataException or IOException
                                       or UnauthorizedAccessException or OperationCanceledException or ArgumentException or InvalidOperationException)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            LastExportProblem = ex as NotePdfExportException ?? new NotePdfExportException(ex.GetType().Name, ex.Message);
            SetMessage("ink.export.failed", Reason(LastExportProblem));
            return null;
        }
        finally { IsExporting = false; }
    }

    /// <summary>The localized reason shown under 「PDF 未匯出」.</summary>
    private string Reason(NotePdfExportException p) => p.Code switch
    {
        "DESTINATION_EXISTS" => Tx("ink.export.exists", p.Detail),
        "EXPORT_ROTATED_PAGE" => Tx("ink.export.rotated", p.Detail),
        "EXPORT_ANNOTATION_LIMIT" => Tx("ink.export.annotation_limit", p.Detail),
        "WM_32_PAGE_LIMIT" => Tx("ink.export.wm_pages"),
        "ENGINE_UNAVAILABLE" => Tx("ink.export.no_engine"),
        "OperationCanceledException" or "TaskCanceledException" => Tx("ink.export.cancelled"),
        _ => DuplexScanPDF.Dsp.ShellText.Get(Language, "error.write"),
    };

    /// <summary>相容模式: the PDF under each page is rendered by the engine at the page's picture size (in the background),
    /// the page is drawn on the UI thread, encoded as JPEG 94 in the background, one page at a time. The JPEGs are kept until pdf-build takes them all
    /// in one call (test_notes keeps them in its PDFium document the same way); 1.66 MB for 100 measured pages.</summary>
    private async Task<NotePdfExportResult> ExportCompatibleAsync(NoteDocument doc, IReadOnlyDictionary<string, byte[]> assets, IPdfEngine engine,
        string target, string work, CancellationToken cancel)
    {
        NotePdfExport.CheckCompatible(doc, assets);
        var look = new ExportLook(this, assets);
        var jpegs = new List<byte[]>(doc.Pages.Count);
        for (int i = 0; i < doc.Pages.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var (w, h) = NotePdfExport.CompatiblePixels(doc.Pages[i]);
            byte[] bgra = await CompatiblePage(doc, assets, engine, i, look, work, cancel);
            jpegs.Add(await Task.Run(() => Jpeg(bgra, w, h), cancel));
            SetMessage("ink.export.page", i + 1, doc.Pages.Count);
        }
        return await Task.Run(() => NotePdfExport.ExportCompatible(doc, assets, i => jpegs[i], engine, target, cancel), cancel);
    }

    /// <summary>Page <paramref name="index"/> of <paramref name="doc"/> as 相容模式 draws it (BGRA rows of
    /// <see cref="NotePdfExport.CompatiblePixels"/>): the PDF under it rendered by the engine at that size in the
    /// background, the page drawn on the UI thread as the editor draws it (tests compare the PDF with this).</summary>
    public Task<byte[]> CompatiblePage(NoteDocument doc, IReadOnlyDictionary<string, byte[]> assets, IPdfEngine engine, int index, CancellationToken cancel = default) =>
        CompatiblePage(doc, assets, engine, index, new ExportLook(this, assets), Path.Combine(_env.DataDirectory, "tmp"), cancel);

    private async Task<byte[]> CompatiblePage(NoteDocument doc, IReadOnlyDictionary<string, byte[]> assets, IPdfEngine engine, int index, ExportLook look,
        string work, CancellationToken cancel)
    {
        var page = doc.Pages[index];
        var (w, h) = NotePdfExport.CompatiblePixels(page);
        Bitmap? pdf = null;
        if (page.PdfBackground is not null)
        {
            Directory.CreateDirectory(work);
            var model = await Task.Run(() =>
            {
                var only = new NotePage { Id = page.Id, Width = page.Width, Height = page.Height, PdfBackground = page.PdfBackground, Layers = [new NoteLayer()] };
                var single = new LoadedNote { Document = new NoteDocument { Id = doc.Id, Pages = [only] }, Assets = assets };
                return PagePreviewModel.Build(single, 0, engine, _env.Engine.Problem, null, work, pixelBox: Math.Max(w, h));
            }, cancel);
            pdf = model.PdfBitmap() ?? throw new InvalidDataException("PDF background is absent: export aborted." + (model.PdfProblem is { } why ? " " + why : ""));
        }
        await look.LoadPictures(page);
        return InkPageCanvas.RenderPage(page, pdf, look, w, h);
    }

    /// <summary>test_notes JpegBitmapEncoder { QualityLevel = 94 } (the page is opaque: white first).</summary>
    internal static byte[] Jpeg(byte[] bgra, int w, int h)
    {
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var image = SKImage.FromPixelCopy(info, bgra, w * 4) ?? throw new InvalidDataException("Page picture could not be made.");
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, NotePdfExport.JpegQuality) ?? throw new InvalidDataException("Page picture could not be encoded.");
        return data.ToArray();
    }

    /// <summary>Pictures for 相容模式: the editor's decoded ones, and the others decoded the same way (1200 wide) for
    /// the export only.</summary>
    private sealed class ExportLook(InkEditorViewModel vm, IReadOnlyDictionary<string, byte[]> assets) : IInkPageLook
    {
        private readonly Dictionary<string, Bitmap?> _own = new(StringComparer.Ordinal);

        public string Words(string key, params object?[] args) => vm.Words(key, args);
        public Bitmap? Picture(string assetId) => vm.Picture(assetId) ?? _own.GetValueOrDefault(assetId);
        public IReadOnlyList<TextAudioAnchor>? Anchors => vm._session?.Anchors;

        public async Task LoadPictures(NotePage page)
        {
            foreach (var img in page.Layers.SelectMany(l => l.Elements).OfType<ImageElement>())
            {
                string id = img.AssetId;
                if (vm.Picture(id) is not null || _own.ContainsKey(id) || !assets.TryGetValue(id, out var bytes)) continue;
                _own[id] = await Task.Run(() =>
                {
                    try { using var ms = new MemoryStream(bytes, writable: false); return Bitmap.DecodeToWidth(ms, Ink.InkEditSession.DecodeWidth); }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or NotSupportedException)
                    {
                        // test_notes DrawItem: a picture that cannot be decoded stops the export (never a grey box).
                        throw new InvalidDataException("Image asset cannot be decoded: export aborted.", ex);
                    }
                });
            }
        }
    }
}
