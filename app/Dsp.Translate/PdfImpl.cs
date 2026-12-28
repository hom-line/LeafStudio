using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Notes.Engine;
using SkiaSharp;

namespace DuplexScanPDF.Translate;

internal static class PdfImpl
{
    internal static (int Width, int Height) Pixmap(double w, double h, double scale)
    {
        int x = Math.Max(1, (int)Math.Ceiling(w * scale - .001)), y = Math.Max(1, (int)Math.Ceiling(h * scale - .001));
        if ((long)x * y > DspEngineWorker.PagePixels)
        {
            double factor = Math.Sqrt((double)DspEngineWorker.PagePixels / x / y);
            x = Math.Max(1, (int)(x * factor)); y = Math.Max(1, (int)(y * factor));
        }
        return (x, y);
    }
    internal static RgbaImage FromBgra(RenderedPage p)
    {
        var result = new RgbaImage(p.Width, p.Height);
        for (int y = 0; y < p.Height; y++) for (int x = 0; x < p.Width; x++)
        {
            int s = y * p.Stride + x * 4, d = (y * p.Width + x) * 4;
            result.Data[d] = p.Bgra[s + 2]; result.Data[d + 1] = p.Bgra[s + 1];
            result.Data[d + 2] = p.Bgra[s]; result.Data[d + 3] = p.Bgra[s + 3];
        }
        return result;
    }
    private static SKBitmap Bitmap(RgbaImage im)
    {
        var bitmap = new SKBitmap(new SKImageInfo(im.Width, im.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Marshal.Copy(im.Data, 0, bitmap.GetPixels(), im.Data.Length);
        return bitmap;
    }
    private static byte[] Encode(RgbaImage im, SKEncodedImageFormat format, int quality)
    {
        // Copilot review B: the Tk version saves img.convert('RGB'): the alpha channel is dropped, not blended
        var rgb = im.Clone();
        for (int i = 3; i < rgb.Data.Length; i += 4) rgb.Data[i] = 255;
        using var bitmap = Bitmap(rgb);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, quality);
        return data.ToArray();
    }
    private static RgbaImage Resize(RgbaImage im, int width, int height)
    {
        using var bitmap = Bitmap(im);
        using var output = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        using var canvas = new SKCanvas(output);
        using var paint = new SKPaint();
        using var source = SKImage.FromBitmap(bitmap);
        canvas.DrawImage(source, new SKRect(0, 0, width, height), new SKSamplingOptions(SKFilterMode.Linear), paint);
        canvas.Flush();
        var data = new byte[width * height * 4];
        Marshal.Copy(output.GetPixels(), data, 0, data.Length);
        return new(width, height, data);
    }
    internal static double[] RegionColor(RgbaImage image, double[] box)
    {
        int x0 = Math.Max(0, (int)Py.Round(box[0], 0)), y0 = Math.Max(0, (int)Py.Round(box[1], 0));
        int x1 = Math.Min(image.Width, (int)Py.Round(box[2], 0)), y1 = Math.Min(image.Height, (int)Py.Round(box[3], 0));
        if (x1 <= x0 || y1 <= y0) return [1, 1, 1];
        int w = Math.Max(1, (x1 - x0) / 4), h = Math.Max(1, (y1 - y0) / 4);
        var cropped = new RgbaImage(x1 - x0, y1 - y0);
        for (int y = y0; y < y1; y++) Array.Copy(image.Data, (y * image.Width + x0) * 4, cropped.Data, ((y - y0) * cropped.Width) * 4, cropped.Width * 4);
        var small = Resize(cropped, w, h);
        var rgb = new byte[w * h * 3];
        for (int i = 0, j = 0; i < small.Data.Length; i += 4) { rgb[j++] = small.Data[i]; rgb[j++] = small.Data[i + 1]; rgb[j++] = small.Data[i + 2]; }
        return PageLayout.DominantColor(rgb);
    }
    private static JsonArray A(params double[] v) => Py.JArray(v);
    private static JsonArray Points(double[] b) => new(A(b[0], b[1]), A(b[2], b[1]), A(b[2], b[3]), A(b[0], b[3]));
    private static JsonArray Log(params JsonNode?[] values) => new(values);
    private static int Item(TranslatedLayout lp, string kind, string? path = null, byte[]? data = null)
    {
        if (path is not null)
        {
            path = Path.GetFullPath(path);
            for (int i = 0; i < lp.Items.Count; i++) if (lp.Items[i].Kind == kind && string.Equals(lp.Items[i].Path, path, StringComparison.OrdinalIgnoreCase)) return i;
        }
        lp.Items.Add(new(kind, path, data)); return lp.Items.Count - 1;
    }
    private static JsonObject Picture(TranslatedLayout lp, byte[] bgra, int w, int h, double[] rect) =>
        new() { ["Kind"] = "image", ["Item"] = Item(lp, "bgra", data: bgra), ["Rect"] = A(rect), ["PixelWidth"] = w, ["PixelHeight"] = h };
    private static void Stamp(TranslatedLayout lp, JsonArray ops, List<(string Text, double Y)> lines, double x, double size, double[] colour, TextStyle style)
    {
        double[] widths = lines.Select(l => style.Measure(l.Text, size)).ToArray();
        double top = lines.Min(l => l.Y) - size * 1.2, bottom = lines.Max(l => l.Y) + size * .45;
        double left = x - size * .15, right = x + widths.Max() + size * .3;
        double k = PageLayout.StampDpi / 72.0, area = (right - left) * (bottom - top) * k * k;
        if (area > PageLayout.MaxStampPixels) k *= Math.Sqrt(PageLayout.MaxStampPixels / area);
        int w = Math.Max(1, (int)Math.Ceiling((right - left) * k)), h = Math.Max(1, (int)Math.Ceiling((bottom - top) * k));
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is not null)
        {
            var canvas = surface.Canvas; canvas.Clear(SKColors.Transparent);
            using var font = new SKFont(LayoutImpl.Face(style.FontPath), Math.Max(1, (int)Py.Round(size * k, 0))) { Edging = SKFontEdging.Antialias, Hinting = SKFontHinting.Normal };
            using var paint = new SKPaint { IsAntialias = true, Color = new SKColor((byte)Py.Round(colour[0] * 255, 0), (byte)Py.Round(colour[1] * 255, 0), (byte)Py.Round(colour[2] * 255, 0)) };
            foreach (var (t, y) in lines) canvas.DrawText(t, (float)((x - left) * k), (float)((y - top) * k), SKTextAlign.Left, font, paint);
            canvas.Flush();
            using var image = surface.Snapshot();
            var pixels = new byte[w * h * 4];
            var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try { image.ReadPixels(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul), pin.AddrOfPinnedObject(), w * 4, 0, 0); }
            finally { pin.Free(); }
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int yy = 0; yy < h; yy++) for (int xx = 0; xx < w; xx++) if (pixels[(yy * w + xx) * 4 + 3] != 0)
            { x0 = Math.Min(x0, xx); y0 = Math.Min(y0, yy); x1 = Math.Max(x1, xx); y1 = Math.Max(y1, yy); }
            if (x1 >= x0)
            {
                int cw = x1 - x0 + 1, ch = y1 - y0 + 1;
                var crop = new byte[cw * ch * 4];
                for (int yy = 0; yy < ch; yy++) Array.Copy(pixels, ((yy + y0) * w + x0) * 4, crop, yy * cw * 4, cw * 4);
                ops.Add(Picture(lp, crop, cw, ch, [left + x0 / k, top + y0 / k, left + (x1 + 1) / k, top + (y1 + 1) / k]));
            }
        }
        for (int i = 0; i < lines.Count; i++) if (!string.IsNullOrWhiteSpace(lines[i].Text) && widths[i] > 0)
            ops.Add(new JsonObject { ["Kind"] = "invisible", ["Text"] = lines[i].Text, ["X"] = x, ["Y"] = lines[i].Y, ["Size"] = size, ["Width"] = widths[i] });
    }
    private static JsonObject? Place(TranslatedLayout lp, JsonArray ops, double[] box, Block block, TextStyle style, double scale,
        List<string> notes, IEnumerable<double[]> obstacles, double pageHeight, double[] background, bool allowGrow)
    {
        string text = block.Translation.Trim(); if (text.Length == 0) return null;
        var basis = block.Baselines.Select(y => y * scale).ToArray();
        var plan = PageLayout.Calibrate(text, box, Math.Max(block.Size * scale, PageLayout.MinFont), basis, style.Measure);
        bool moved = false;
        if (allowGrow && plan.Scale < PageLayout.KeepRatio && pageHeight != 0)
        {
            var grown = PageLayout.ExpandDown(box, obstacles, pageHeight);
            if (grown[3] > box[3] + .5)
            {
                var alt = PageLayout.Calibrate(text, grown, Math.Max(block.Size * scale, PageLayout.MinFont), basis, style.Measure);
                if (alt.Scale > plan.Scale)
                {
                    plan = alt; moved = true;
                    box = [box[0], box[1], box[2], Math.Max(box[3], alt.Baselines[^1] + PageLayout.Descent * alt.Size + PageLayout.Pad)];
                }
            }
        }
        var cover = new[] { box[0] - PageLayout.Pad, box[1] - PageLayout.Pad, box[2] + PageLayout.Pad, box[3] + PageLayout.Pad };
        ops.Add(new JsonObject { ["Kind"] = "path", ["Points"] = Points(cover), ["Closed"] = true,
            ["Fill"] = A(background[0], background[1], background[2], 1) });
        lp.Log.Add(Log("cover", Py.Round(cover[0], 1), Py.Round(cover[1], 1)));
        var colour = PageLayout.TextColor(block.Color, background);
        var lines = plan.Lines.Zip(plan.Baselines, (t, y) => (Text: t, Y: y)).Where(v => !string.IsNullOrWhiteSpace(v.Text)).ToList();
        bool vector = style.Lang == "en" && lines.All(l => TextOps.IsAscii(l.Text));
        if (vector)
        {
            foreach (var (t, y) in lines)
            {
                ops.Add(new JsonObject { ["Kind"] = "text", ["Text"] = t, ["X"] = box[0], ["Y"] = y, ["Size"] = plan.Size,
                    ["Color"] = A(colour[0], colour[1], colour[2], 1) });
                lp.Log.Add(Log("text", t, "helvetica"));
            }
        }
        else if (lines.Count > 0)
        {
            Stamp(lp, ops, lines, box[0], plan.Size, colour, style);
            foreach (var (t, _) in lines) lp.Log.Add(Log("text", t, "picture"));
        }
        if (plan.Status == "overflow") notes.Add($"{block.Id}：譯文太長，最小字級 {PageLayout.MinFont:0} pt 仍超出原段落");
        else if (plan.Size < PageLayout.SmallFont) notes.Add($"{block.Id}：字級只有 {plan.Size:0.0} pt，建議縮短譯文");
        return new JsonObject { ["id"] = block.Id, ["size"] = plan.Size, ["scale"] = plan.Scale, ["status"] = plan.Status,
            ["moved"] = moved, ["lines"] = plan.Lines.Count, ["orig_lines"] = block.Baselines.Count, ["mode"] = vector ? "vector" : "picture" };
    }
    internal static TranslatedLayout Build(TranslationWork work, IReadOnlyList<int> indices, string layout, Func<PageWork, RgbaImage>? renderPage,
        bool allowGrow, ITranslateSources sources, TextStyle? style)
    {
        if (layout is not (PageLayout.Translated or PageLayout.Mirror)) throw new TranslatePdfException("BAD_LAYOUT", layout);
        style ??= new TextStyle(work.TargetLang);
        var lp = new TranslatedLayout(); var notes = new List<string>(); var results = new List<JsonObject?>();
        if (style.FontPath is null)
        {
            string label = TextStyle.FontLabels.FirstOrDefault(kv => kv.Key == work.TargetLang).Value ?? work.TargetLang;
            notes.Add($"找不到 {label} 字型：字寬用估計值，譯文圖片可能缺字");
        }
        bool mirror = layout == PageLayout.Mirror;
        foreach (int index in indices)
        {
            if (index < 0 || index >= work.Pages.Count) throw new TranslatePdfException("BAD_PAGE", index.ToString());
            var pw = work.Pages[index]; int label = index + 1;
            var blocks = pw.Translatable().Where(b => !string.IsNullOrWhiteSpace(b.Translation)).ToList();
            bool vector = pw.Kind == "pdf" && pw.Origin == "text_layer" && pw.Rotation % 4 == 0 && !pw.Mirrored;
            double w = 0, h = 0, k = 1; RgbaImage? img = null;
            if (vector) { var p = sources.Page(pw.Path, pw.PdfPage); w = p.Width; h = p.Height; if (p.Rotation % 360 != 0) vector = false; }
            var ops = new JsonArray(); int item;
            if (vector)
            {
                item = Item(lp, "pdf", pw.Path); double dx = mirror ? w : 0;
                foreach (double x in mirror ? new[] { 0.0, dx } : [dx])
                {
                    ops.Add(new JsonObject { ["Kind"] = "page", ["Item"] = item, ["Page"] = pw.PdfPage, ["Rect"] = A(x, 0, x + w, h) });
                    lp.Log.Add(Log("show", x, pw.PdfPage));
                }
                Put(1, dx, b => sources.Colour(pw.Path, pw.PdfPage, b.Bbox));
            }
            else
            {
                if (renderPage is null) throw new TranslatePdfException("NEEDS_RENDERER", $"第 {label} 頁需要影像轉換器");
                img = renderPage(pw);
                if (pw.Kind == "pdf") { var p = sources.Page(pw.Path, pw.PdfPage); k = Math.Max(p.Width, p.Height) / Math.Max(img.Width, img.Height); }
                else k = 72.0 / 150.0;
                w = img.Width * k; h = img.Height * k;
                item = Item(lp, "jpeg", data: Encode(img, SKEncodedImageFormat.Jpeg, PageLayout.RasterJpegQuality));
                double dx = mirror ? w : 0;
                foreach (double x in mirror ? new[] { 0.0, dx } : [dx])
                {
                    ops.Add(new JsonObject { ["Kind"] = "image", ["Item"] = item, ["Rect"] = A(x, 0, x + w, h) });
                    lp.Log.Add(Log("image", x));
                }
                if (pw.Origin == "ocr" && pw.Width != 0)
                {
                    double toImage = (double)img.Width / pw.Width;
                    Put(w / pw.Width, dx, b => RegionColor(img, b.Bbox.Select(v => v * toImage).ToArray()));
                }
                else if (blocks.Count > 0) notes.Add($"第 {label} 頁已旋轉或鏡像：這版只放原頁，譯文請看工作稿");
            }
            double pageWidth = w * (mirror ? 2 : 1);
            if (mirror)
            {
                ops.Add(new JsonObject { ["Stroke"] = A(TranslatedPdf.DividerStroke), ["LineWidth"] = TranslatedPdf.DividerWidth,
                    ["Kind"] = "path", ["Points"] = new JsonArray(A(pageWidth / 2, 0), A(pageWidth / 2, h)) });
                lp.Log.Add(Log("line"));
            }
            lp.Pages.Add(new JsonObject { ["Item"] = -1, ["Width"] = pageWidth, ["Height"] = h, ["Ops"] = ops });

            void Put(double scale, double dx, Func<Block, double[]> colour)
            {
                var others = pw.Blocks.Select(b => b.Bbox.Select(v => v * scale).ToArray()).Concat(pw.Obstacles.Select(o => o.Select(v => v * scale).ToArray())).ToList();
                foreach (var b in blocks)
                {
                    var orig = b.Bbox.Select(v => v * scale).ToArray();
                    var box = new[] { orig[0] + dx, orig[1], orig[2] + dx, orig[3] };
                    var obstacles = others.Where(o => !o.SequenceEqual(orig)).Select(o => new[] { o[0] + dx, o[1], o[2] + dx, o[3] }).ToList();
                    results.Add(Place(lp, ops, box, b, style, scale, notes, obstacles, h, colour(b), allowGrow));
                }
            }
        }
        lp.Info = new JsonObject { ["Title"] = work.Title + (mirror ? "（翻譯對照）" : "（翻譯）"),
            ["Creator"] = "DuplexScanPDF 全文翻譯",
            ["Subject"] = "Translated copy made on this computer. Boxes in the paragraph background colour only cover the original paragraphs; the original text layer remains underneath (not a redaction)." };
        lp.Report = PageLayout.Summarize(results);
        lp.Report["notes"] = Py.JStrings(notes); lp.Report["layout"] = layout;
        lp.Report["blocks"] = new JsonArray(results.Where(r => r is not null).Select(r => (JsonNode?)r!.DeepClone()).ToArray());
        lp.Report["pictures"] = results.Count(r => r is not null && Py.Str(r["mode"]) == "picture");
        return lp;
    }

    internal static JsonObject Export(TranslationWork work, string outPath, IPdfEngine engine, string layout,
        Func<PageWork, RgbaImage>? renderPage, bool allowGrow, ITranslateSources? sources)
    {
        if (File.Exists(outPath) || Directory.Exists(outPath)) throw new TranslatePdfException("DESTINATION_EXISTS", outPath);
        string full = Path.GetFullPath(outPath);
        if (work.Sources.Any(s => string.Equals(Path.GetFullPath(s.Key), full, StringComparison.OrdinalIgnoreCase))) throw new TranslatePdfException("SOURCE_OVERWRITE");
        if (work.ChangedSources(Translator.Sha256File).Count > 0) throw new TranslatePdfException("SOURCES_CHANGED", "來源已改變，不能匯出翻譯 PDF");
        var gate = Check(work.Sources.Select(s => Inspect(engine, s.Key)));
        if (!gate.Allow) throw new TranslatePdfException("GATE_DENIED", string.Join("\n", gate.Reasons));
        var lp = Build(work, Enumerable.Range(0, work.Pages.Count).ToArray(), layout, renderPage, allowGrow, sources ?? new EngineSources(engine), null);
        string tmp = outPath + ".tmp.pdf";
        try
        {
            if (File.Exists(tmp)) File.Delete(tmp);
            var reply = engine.BuildPlan(lp.ToPlan(), tmp);
            if (!File.Exists(tmp) || reply.Pages != work.Pages.Count || !string.Equals(Translator.Sha256File(tmp), reply.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new TranslatePdfException("BUILD_VERIFY_FAILED", $"輸出驗證失敗：{reply.Pages} 頁，應為 {work.Pages.Count} 頁");
            File.Move(tmp, outPath, false);
            var report = (JsonObject)lp.Report.DeepClone(); report["path"] = outPath; report["pages"] = reply.Pages; return report;
        }
        finally { RemoveQuietly(tmp); }
    }
    internal static (RgbaImage Image, JsonObject Report) Preview(TranslationWork work, int index, IPdfEngine engine, string layout,
        Func<PageWork, RgbaImage>? renderPage, double zoom, bool allowGrow, bool frames, ITranslateSources? sources)
    {
        var lp = Build(work, [index], layout, renderPage, allowGrow, sources ?? new EngineSources(engine), null);
        string folder = Path.Combine(Path.GetTempPath(), "dsp_translate_preview_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string file = Path.Combine(folder, "preview.pdf");
            engine.BuildPlan(lp.ToPlan(), file);
            double w = Py.Num(lp.Pages[0]!["Width"]), h = Py.Num(lp.Pages[0]!["Height"]);
            var (rw, rh) = Pixmap(w, h, zoom);
            var im = FromBgra(engine.Render(file, 0, rw, rh));
            if (frames) DrawFrames(im, PageLayout.FrameBoxes(work.Pages[index], layout, w), zoom);
            return (im, lp.Report);
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
    private static void DrawFrames(RgbaImage im, IReadOnlyList<double[]> boxes, double zoom)
    {
        void Pixel(int x, int y)
        {
            if (x < 0 || y < 0 || x >= im.Width || y >= im.Height) return;
            int p = (y * im.Width + x) * 4; im.Data[p] = 229; im.Data[p + 1] = 57; im.Data[p + 2] = 53; im.Data[p + 3] = 255;
        }
        foreach (var box in boxes)
        {
            int x0 = (int)Py.Round(box[0] * zoom, 0), y0 = (int)Py.Round(box[1] * zoom, 0);
            int x1 = (int)Py.Round(box[2] * zoom, 0), y1 = (int)Py.Round(box[3] * zoom, 0);
            for (int x = x0; x <= x1; x++) { Pixel(x, y0); Pixel(x, y1); }
            for (int y = y0; y <= y1; y++) { Pixel(x0, y); Pixel(x1, y); }
        }
    }
    internal static JsonObject ExportNotePackage(TranslationWork work, string path, DateTimeOffset now,
        Func<PageWork, RgbaImage>? renderPage, int imageSide)
    {
        if (File.Exists(path) || Directory.Exists(path)) throw new TranslatePdfException("DESTINATION_EXISTS", path);
        var manifest = NotePackage.Manifest(work, now);
        var pictures = new List<(string Name, byte[] Data)>();
        for (int i = 0; i < work.Pages.Count; i++)
        {
            var page = manifest["pages"]![i]!.AsObject();
            if (renderPage is null) { page["image"] = null; continue; }
            var im = renderPage(work.Pages[i]); double k = Math.Min(1, (double)imageSide / Math.Max(im.Width, im.Height));
            if (k < 1) im = Resize(im, Math.Max(1, (int)(im.Width * k)), Math.Max(1, (int)(im.Height * k)));
            string name = Py.Str(page["image"]);
            pictures.Add((name, Encode(im, SKEncodedImageFormat.Png, 100)));
            page["image_size"] = new JsonArray(im.Width, im.Height);
        }
        string tmp = path + ".tmp";
        try
        {
            if (File.Exists(tmp)) File.Delete(tmp);
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                void Write(string name, byte[] bytes)
                {
                    var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                    using var stream = entry.Open(); stream.Write(bytes);
                }
                Write("manifest.json", Encoding.UTF8.GetBytes(manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true, IndentSize = 1, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));
                Write("notes.md", Encoding.UTF8.GetBytes(work.ToMarkdown(now)));
                foreach (var (name, data) in pictures) Write(name, data);
            }
            File.Move(tmp, path, false);
            return new JsonObject { ["path"] = path, ["pages"] = work.Pages.Count, ["images"] = pictures.Count };
        }
        finally { RemoveQuietly(tmp); }
    }
    /// <summary>Copilot review B: a temporary file that cannot be removed must not hide the original error.</summary>
    private static void RemoveQuietly(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static TextCopyGate.Source Inspect(IPdfEngine engine, string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)) return new(path, "image");
        try
        {
            var facts = engine.Inspect(path);
            return new(path, "pdf", facts.Encrypted, facts.NeedsPassword, facts.Signed ? 1 : 0);
        }
        catch (Exception ex) { return new(path, "pdf", Error: ex.GetType().Name + ": " + ex.Message[..Math.Min(120, ex.Message.Length)]); }
    }
    internal static TextCopyGate.Decision Check(IEnumerable<TextCopyGate.Source> sources)
    {
        var reasons = new List<string>(); var warnings = new List<string>(); string code = "OK";
        foreach (var s in sources)
        {
            if (s.Kind != "pdf") continue;
            string name = Path.GetFileName(s.Path), next = "", message = "";
            if (s.Error.Length > 0) { next = "INSPECTION_FAILED"; message = $"無法檢查此 PDF 的安全屬性，為安全起見停止：{name}（{s.Error}）"; }
            else if (s.NeedsPassword) { next = "ENCRYPTED_NEEDS_PASSWORD"; message = $"此 PDF 需要開啟密碼；DuplexScanPDF 不處理加密文件：{name}"; }
            else if (s.Encrypted) { next = "PERMISSION_RESTRICTED"; message = $"此 PDF 已加密或設有權限限制，只能閱讀，不能重新匯出成新檔（避免產生無限制的副本）：{name}"; }
            else if (s.Signatures > 0) { next = "SIGNED_DOCUMENT"; message = $"此 PDF 含數位簽章，重新匯出會使簽章失效，因此不能匯出：{name}"; }
            else if (s.FormType > 0) warnings.Add($"此 PDF 含表單欄位；匯出時會把欄位平面化（外觀保留，但不能再填寫）：{name}");
            if (next.Length > 0) { if (code == "OK") code = next; reasons.Add(message); }
        }
        return new(code == "OK", code, reasons, warnings);
    }
}
