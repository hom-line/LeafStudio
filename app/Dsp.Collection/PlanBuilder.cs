using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using SkiaSharp;

namespace DuplexScanPDF.Collection;

public sealed partial class PlanBuilder
{
    private const double OcrDpi = 200.0;
    private const double OcrMaxPixels = 14_000_000.0;

    public BuiltPlan Build(
        IReadOnlyList<PageItem> items,
        ExportOptions options,
        Action<int, int>? progress = null,
        CancellationToken cancel = default) =>
        Build(items, [], options, progress, cancel);

    /// <summary>S4.2: <see cref="Build(IReadOnlyList{PageItem}, ExportOptions, Action{int, int}?, CancellationToken)"/>
    /// with the objects drawn on the pages. A page's operations are, in this order: the searchable-text operations,
    /// then its objects in the order of <paramref name="objects"/> (first drawn is underneath).
    /// A shape gives <see cref="ShapeOps.For"/>'s operations (a shape that cannot be drawn is left out).
    /// A picture (D73) gives one {"Kind": "image", "Item", "Rect": [x0, y0, x1, y1], "PixelWidth", "PixelHeight"}
    /// operation: the picture stretched to the object's box, turned by its angle (the Rect is then the turned
    /// picture's bounding box and the item has a transparent background) and with its opacity applied.
    /// The picture file is read with the same checks as a source picture (format by content, pixel limit,
    /// cut-off or forged files refused); a missing file is CollectionException SOURCE_NOT_FOUND with its name.
    /// Objects whose page is not in <paramref name="items"/> are ignored.</summary>
    public BuiltPlan Build(
        IReadOnlyList<PageItem> items,
        IReadOnlyList<PageObject> objects,
        ExportOptions options,
        Action<int, int>? progress = null,
        CancellationToken cancel = default)
    {
        if (!ExportOptions.Qualities.Contains(options.Quality))
        {
            throw new CollectionException("BAD_ARGUMENT", options.Quality);
        }
        if (objects.Any(o => !o.HasFiniteNumbers()))
        {
            throw new CollectionException("BAD_ARGUMENT", "object");
        }
        objects = objects.Select(o => o.Clamped()).ToList();
        var decodedPictures = new Dictionary<string, DecodedImage>(StringComparer.OrdinalIgnoreCase);
        var pictureItems = new Dictionary<string, (int Item, int Width, int Height)>(StringComparer.Ordinal);
        long pictureBytes = 0;

        foreach (var item in items)
        {
            int r = (item.PageRotation % 360 + 360) % 360;
            if (r is not (0 or 90 or 180 or 270))
            {
                throw new CollectionException("BAD_ROTATION");
            }
        }

        if (options.Quality != "off" && Algo is null)
        {
            throw new AlgoException("ALGO_NOT_INSTALLED");
        }

        if (options.SearchableOcr && Ocr is null)
        {
            throw new AlgoException("ALGO_NOT_INSTALLED");
        }

        var planItems = new List<PdfPlanItem>();
        var fileItemMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var planPages = new JsonArray();
        int ocrPages = 0;
        int ocrLines = 0;
        var skippedOcr = new List<string>();

        // S4.3c1: the watermark (one stamp per page size, as the Tk version's image key ('wm', W, H)) and the header /
        // footer, drawn on top of everything else (build_plan's order: OCR text, watermark, objects, header / footer)
        var watermark = options.Watermark is { } wmc && wmc.Active ? wmc.Normalized() : null;
        if (watermark is not null && !File.Exists(watermark.ImagePath))
            throw new CollectionException("WATERMARK_IMAGE_MISSING", Path.GetFileName(watermark.ImagePath));
        var stamps = new Dictionary<(double, double), (WatermarkStamp? Stamp, int Item)>();
        var headerFooter = options.HeaderFooter is { } hfc && hfc.Active ? hfc.Normalized() : null;
        string hfDate = string.IsNullOrEmpty(options.Date) ? HeaderFooter.Today() : options.Date;
        int headerFooterPages = 0;
        var pdfFactsCache = new Dictionary<string, PdfFacts>(StringComparer.OrdinalIgnoreCase);

        int GetOrAddFileItem(string kind, string path)
        {
            string full = Path.GetFullPath(path);
            string key = $"file:{kind}:{full}";
            if (fileItemMap.TryGetValue(key, out int existing))
            {
                return existing;
            }
            int idx = planItems.Count;
            fileItemMap[key] = idx;
            planItems.Add(new PdfPlanItem(kind, Path: full));
            return idx;
        }

        for (int i = 0; i < items.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(i, items.Count);

            var item = items[i];
            int rotation = (item.PageRotation % 360 + 360) % 360;
            var pageJson = new JsonObject();
            double sw, sh;
            bool hasText = false;
            OcrResult? accepted = options.AcceptedOcr is { } acceptedMap && acceptedMap.TryGetValue(item.Uid, out var a) ? a : null;
            Func<double, SKBitmap> getDisplayPicture;

            if (item.Kind == "pdf")
            {
                if (!pdfFactsCache.TryGetValue(item.Path, out var facts))
                {
                    facts = pdfFactsCache[item.Path] = Engine.Inspect(item.Path);
                }

                if (facts.Signed)
                {
                    throw new CollectionException("SOURCE_SIGNED", Path.GetFileName(item.Path));
                }

                if (item.PdfPage < 0 || item.PdfPage >= facts.PageSizes.Count)
                {
                    // the PDF changed since it was listed, or the item was made by hand
                    throw new CollectionException("SOURCE_CHANGED", Path.GetFileName(item.Path));
                }
                sw = facts.PageSizes[item.PdfPage].Width;
                sh = facts.PageSizes[item.PdfPage].Height;

                bool scan = false;
                if (options.Quality != "off" && options.RasterScans)
                {
                    string text = Engine.PageText(item.Path, item.PdfPage);
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        var objs = Engine.PageObjects(item.Path, item.PdfPage);
                        scan = objs.TextObjects == 0 && objs.LargestImageCoverage >= 0.75;
                    }
                }

                if (scan)
                {
                    int dpi = options.Quality switch
                    {
                        "light" => 200,
                        "standard" => 300,
                        "high" => 400,
                        _ => 200
                    };

                    double qscale = Math.Min(dpi / 72.0, 6200.0 / Math.Max(1.0, Math.Max(sw, sh)));
                    int rw = Math.Max(1, (int)Math.Ceiling(sw * qscale - 0.001));
                    int rh = Math.Max(1, (int)Math.Ceiling(sh * qscale - 0.001));

                    if ((long)rw * rh > 16_000_000)
                    {
                        double f = Math.Sqrt(16_000_000.0 / ((double)rw * rh));
                        rw = Math.Max(1, (int)(rw * f));
                        rh = Math.Max(1, (int)(rh * f));
                    }

                    var rendered = Engine.Render(item.Path, item.PdfPage, rw, rh);
                    byte[] rgb = new byte[rw * rh * 3];
                    for (int p = 0; p < rw * rh; p++)
                    {
                        rgb[p * 3] = rendered.Bgra[p * 4 + 2];     // R
                        rgb[p * 3 + 1] = rendered.Bgra[p * 4 + 1]; // G
                        rgb[p * 3 + 2] = rendered.Bgra[p * 4];     // B
                    }

                    byte[] png = ImageDecoder.EncodeRgbPng(rgb, rw, rh);
                    byte[] enhancedJpeg = Algo!.Enhance(png, sw, sh, options.Quality);

                    int idx = planItems.Count;
                    planItems.Add(new PdfPlanItem("jpeg", Data: enhancedJpeg));
                    pageJson["Item"] = idx;
                    pageJson["Width"] = sw;
                    pageJson["Height"] = sh;

                    byte[] cachedJpeg = enhancedJpeg;
                    getDisplayPicture = _ => SKBitmap.Decode(cachedJpeg);
                }
                else
                {
                    int idx = GetOrAddFileItem("pdf", item.Path);
                    pageJson["Item"] = idx;
                    pageJson["Page"] = item.PdfPage;

                    if (options.SearchableOcr || accepted is not null)
                    {
                        string text = Engine.PageText(item.Path, item.PdfPage);
                        hasText = !string.IsNullOrWhiteSpace(text);
                        // S4.8b2: a checked layer also needs no text objects (a page whose text extracts as blank)
                        if (accepted is not null && !hasText && Engine.PageObjects(item.Path, item.PdfPage).TextObjects > 0) hasText = true;
                    }

                    getDisplayPicture = zoom =>
                    {
                        int rw = Math.Max(1, (int)Math.Ceiling(sw * zoom - 0.001));
                        int rh = Math.Max(1, (int)Math.Ceiling(sh * zoom - 0.001));
                        var rendered = Engine.Render(item.Path, item.PdfPage, rw, rh);
                        var info = new SKImageInfo(rw, rh, SKColorType.Bgra8888, SKAlphaType.Opaque);
                        var bmp = new SKBitmap(info);
                        Marshal.Copy(rendered.Bgra, 0, bmp.GetPixels(), rendered.Bgra.Length);
                        return bmp;
                    };
                }
            }
            else
            {
                var facts = ImageFactsReader.Read(item.Path, Algo);
                sw = facts.WidthPt;
                sh = facts.HeightPt;

                if (options.Quality != "off")
                {
                    byte[] enhancedJpeg = Algo!.Enhance(item.Path, sw, sh, options.Quality);
                    int idx = planItems.Count;
                    planItems.Add(new PdfPlanItem("jpeg", Data: enhancedJpeg));
                    pageJson["Item"] = idx;
                    pageJson["Width"] = sw;
                    pageJson["Height"] = sh;

                    byte[] cachedJpeg = enhancedJpeg;
                    getDisplayPicture = _ => SKBitmap.Decode(cachedJpeg);
                }
                else if (facts.JpegAsIs)
                {
                    int idx = GetOrAddFileItem("jpeg", item.Path);
                    pageJson["Item"] = idx;
                    pageJson["Width"] = sw;
                    pageJson["Height"] = sh;
                    pageJson["Orientation"] = facts.Orientation;

                    string cachedPath = item.Path;
                    getDisplayPicture = _ =>
                    {
                        var decoded = ImageDecoder.Decode(cachedPath, Algo);
                        return ToBitmap(decoded);
                    };
                }
                else
                {
                    var decoded = ImageDecoder.Decode(item.Path, Algo);
                    int idx = planItems.Count;
                    planItems.Add(new PdfPlanItem(decoded.Kind, Data: decoded.Pixels));
                    pageJson["Item"] = idx;
                    pageJson["Width"] = sw;
                    pageJson["Height"] = sh;
                    pageJson["PixelWidth"] = decoded.Width;
                    pageJson["PixelHeight"] = decoded.Height;

                    var cachedDecoded = decoded;
                    getDisplayPicture = _ => ToBitmap(cachedDecoded);
                }
            }

            pageJson["Rotation"] = rotation;
            pageJson["MirrorH"] = item.MirrorH;
            pageJson["MirrorV"] = item.MirrorV;

            double W = (rotation % 180 == 90) ? sh : sw;
            double H = (rotation % 180 == 90) ? sw : sh;

            var pageOps = new JsonArray();

            if (accepted is not null)
            {
                if (hasText) skippedOcr.Add(item.Uid);
                else
                {
                    var ops = BuildOcrOps(accepted.Lines, W, H, accepted.Width, accepted.Height);
                    foreach (var op in ops)
                        if (op is not null) pageOps.Add(op.DeepClone());
                    if (ops.Count > 0) { ocrPages++; ocrLines += ops.Count; }
                }
            }
            else if (options.SearchableOcr && !hasText)
            {
                double zoom = Math.Max(0.25, OcrDpi / 72.0);
                if (W * H * zoom * zoom > OcrMaxPixels)
                {
                    zoom *= Math.Sqrt(OcrMaxPixels / (W * H * zoom * zoom));
                }

                int targetW = Math.Max(1, (int)Math.Round(W * zoom, MidpointRounding.ToEven));
                int targetH = Math.Max(1, (int)Math.Round(H * zoom, MidpointRounding.ToEven));

                using var basePicture = getDisplayPicture(zoom);
                using var transformed = ApplyDisplayTransform(basePicture, rotation, item.MirrorH, item.MirrorV);
                using var ocrBitmap = ResizeToTarget(transformed, targetW, targetH);
                using var ocrImage = SKImage.FromBitmap(ocrBitmap);
                using var pngData = ocrImage.Encode(SKEncodedImageFormat.Png, 100);
                byte[] pngBytes = pngData.ToArray();

                var ocrResult = Ocr!.Recognize(pngBytes, options.OcrLanguages);
                var ops = BuildOcrOps(ocrResult.Lines, W, H, ocrResult.Width, ocrResult.Height);
                if (ops.Count > 0)
                {
                    foreach (var op in ops)
                    {
                        if (op is not null) pageOps.Add(op.DeepClone());
                    }
                    ocrPages++;
                    ocrLines += ops.Count;
                }
            }

            WatermarkStamp? stamp = null;
            if (watermark is not null)
            {
                var key = (Math.Round(W, 2, MidpointRounding.ToEven), Math.Round(H, 2, MidpointRounding.ToEven));
                if (!stamps.TryGetValue(key, out var made))
                {
                    var s = Watermark.ForPage(watermark, W, H);
                    int itemIndex = -1;
                    if (s is not null)
                    {
                        itemIndex = planItems.Count;
                        planItems.Add(s.Opaque ? new PdfPlanItem("bgr", Data: BgraToBgr(s.Bgra)) : new PdfPlanItem("bgra", Data: s.Bgra));
                    }
                    stamps[key] = made = (s, itemIndex);
                }
                // the rect is worked out for this page (the item is shared by pages of the same size)
                stamp = made.Stamp is null ? null : Watermark.ForPageRect(made.Stamp, W, H);
                if (stamp is not null)
                {
                    pageOps.Add(new JsonObject
                    {
                        ["Kind"] = "image",
                        ["Item"] = made.Item,
                        ["Rect"] = new JsonArray { stamp.X0, stamp.Y0, stamp.X1, stamp.Y1 },
                        ["PixelWidth"] = stamp.PixelWidth,
                        ["PixelHeight"] = stamp.PixelHeight,
                    });
                }
            }

            SKBitmap? under = null;
            try
            {
                foreach (var obj in objects)
                {
                    if (obj.PageUid != item.Uid) continue;

                    if (obj.Kind == "shape")
                    {
                        var shapeOps = ShapeOps.For(obj, W, H);
                        if (shapeOps is not null)
                        {
                            foreach (var op in shapeOps)
                            {
                                if (op is not null) pageOps.Add(op.DeepClone());
                            }
                        }
                    }
                    else if (obj.Kind == "image")
                    {
                        AddPicture(obj, W, H, planItems, pageOps, decodedPictures, pictureItems, ref pictureBytes);
                    }
                    else if (obj.Kind == "ink")
                    {
                        if (InkOps.For(obj, W, H) is { } inkOps)
                            foreach (var op in inkOps) if (op is not null) pageOps.Add(op.DeepClone());
                    }
                    else if (obj.Kind == "text")
                    {
                        if (TextOps.For(obj, W, H) is { } textOps)
                        {
                            foreach (var op in textOps) if (op is not null) pageOps.Add(op.DeepClone());
                        }
                        else
                        {
                            // E-D3 A: a picture of the text (cropped to its pixels) plus invisible text (D38, D42)
                            if (TextOps.Stamp(obj, W, H) is { } textStamp)
                                AddPixels(textStamp.Bgra, textStamp.PixelWidth, textStamp.PixelHeight, textStamp.X0, textStamp.Y0, textStamp.X1, textStamp.Y1, planItems, pageOps, ref pictureBytes);
                            foreach (var op in TextOps.Invisible(obj, W, H)) if (op is not null) pageOps.Add(op.DeepClone());
                        }
                    }
                    else if (obj.Kind == "formula")
                    {
                        // S4.14a (D185 A): a picture of the formula, no invisible text (Tk's export puts none)
                        if (FormulaOps.Stamp(obj, W, H) is { } formulaStamp)
                            AddPixels(formulaStamp.Bgra, formulaStamp.PixelWidth, formulaStamp.PixelHeight, formulaStamp.X0, formulaStamp.Y0, formulaStamp.X1, formulaStamp.Y1, planItems, pageOps, ref pictureBytes);
                    }
                    else if (obj.Kind == "mosaic")
                    {
                        // E-D2 A: each mosaic is its own picture of the page under it; the page as displayed is drawn
                        // once, at the Tk version's overlay scale
                        if (under is null)
                        {
                            double scale = TextOps.OverlayScale(W, H);
                            using var raw = getDisplayPicture(scale);
                            using var turned = ApplyDisplayTransform(raw, rotation, item.MirrorH, item.MirrorV);
                            under = ResizeToTarget(turned, Math.Max(1, (int)Math.Round(W * scale, MidpointRounding.ToEven)),
                                Math.Max(1, (int)Math.Round(H * scale, MidpointRounding.ToEven)));
                            // the page under the objects carries the watermark (build_plan's under())
                            if (stamp is not null) Watermark.DrawOnto(under, stamp, scale);
                        }
                        if (MosaicOps.Patch(obj, under, W, H) is { } patch)
                            AddPixels(patch.Bgra, patch.PixelWidth, patch.PixelHeight, patch.X0, patch.Y0, patch.X1, patch.Y1, planItems, pageOps, ref pictureBytes);
                    }
                }
            }
            finally
            {
                under?.Dispose();
            }

            if (headerFooter is not null)
            {
                long budget = pictureBytes;
                var marks = HeaderFooter.PageOps(headerFooter, i + 1, items.Count, W, H, (bgra, pw, ph, rect) =>
                {
                    budget += bgra.LongLength;
                    if (budget > PictureByteBudget) throw new CollectionException("BUILD_LIMIT", "header / footer");
                    var op = new JsonObject
                    {
                        ["Kind"] = "image",
                        ["Item"] = planItems.Count,
                        ["Rect"] = new JsonArray { rect[0], rect[1], rect[2], rect[3] },
                        ["PixelWidth"] = pw,
                        ["PixelHeight"] = ph,
                    };
                    planItems.Add(new PdfPlanItem("bgra", Data: bgra));
                    return op;
                }, options.FileName ?? "", hfDate);
                pictureBytes = budget;
                if (marks.Count > 0)
                {
                    foreach (var op in marks) pageOps.Add(op!.DeepClone());
                    headerFooterPages++;
                }
            }

            if (pageOps.Count > 0)
            {
                pageJson["Ops"] = pageOps;
            }

            planPages.Add(pageJson);
        }

        return new BuiltPlan(new PdfPlan(planItems, planPages), new PlanMetrics(ocrPages, ocrLines, headerFooterPages) { SkippedOcrPages = skippedOcr });
    }

    private static byte[] BgraToBgr(byte[] bgra)
    {
        var bgr = new byte[bgra.Length / 4 * 3];
        for (int p = 0, q = 0; p < bgra.Length; p += 4, q += 3)
        {
            bgr[q] = bgra[p];
            bgr[q + 1] = bgra[p + 1];
            bgr[q + 2] = bgra[p + 2];
        }
        return bgr;
    }

    /// <summary>Raw bytes of picture objects one plan may carry (the engine holds them all in memory).</summary>
    internal const long PictureByteBudget = 256L * 1024 * 1024;
    /// <summary>Longest side, in pixels, of a picture object as it is put into the PDF.</summary>
    internal const int PictureMaxSide = 3000;

    /// <summary>One picture object as an "image" operation (D73). The file is decoded once per plan; the same
    /// picture with the same box, angle and opacity is one plan item however often it is used. A picture that is not
    /// turned and is no finer than 300 dpi in its box goes in as it is; otherwise it is drawn (scaled to the box,
    /// turned) into a bitmap of at most <see cref="PictureMaxSide"/> pixels. More than
    /// <see cref="PictureByteBudget"/> of picture bytes in one plan is refused (BUILD_LIMIT) before the engine is asked.</summary>
    private void AddPicture(PageObject obj, double W, double H, List<PdfPlanItem> planItems, JsonArray pageOps,
        Dictionary<string, DecodedImage> decodedPictures, Dictionary<string, (int Item, int Width, int Height)> pictureItems, ref long pictureBytes)
    {
        if (!File.Exists(obj.Path))
        {
            throw new CollectionException("SOURCE_NOT_FOUND", Path.GetFileName(obj.Path));
        }
        string full = Path.GetFullPath(obj.Path);
        double cx = obj.X * W, cy = obj.Y * H, bw = obj.W * W, bh = obj.H * H;
        int angle = (obj.Angle % 360 + 360) % 360;
        double rad = angle * Math.PI / 180.0;
        double cos = Math.Abs(Math.Cos(rad)), sin = Math.Abs(Math.Sin(rad));
        double rotW = angle == 0 ? bw : bw * cos + bh * sin;
        double rotH = angle == 0 ? bh : bw * sin + bh * cos;

        string key = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{full.ToUpperInvariant()}|{angle}|{obj.Opacity}|{bw:0.##}|{bh:0.##}");
        if (!pictureItems.TryGetValue(key, out var made))
        {
            if (!decodedPictures.TryGetValue(full, out var decoded))
            {
                decoded = decodedPictures[full] = ImageDecoder.Decode(full, Algo);
            }
            string kind;
            byte[] data;
            int pixelW, pixelH;
            bool fine = decoded.Width > bw / 72.0 * 300.0 + 1 || decoded.Height > bh / 72.0 * 300.0 + 1
                || Math.Max(decoded.Width, decoded.Height) > PictureMaxSide;
            if (angle == 0 && !fine)
            {
                pixelW = decoded.Width;
                pixelH = decoded.Height;
                if (obj.Opacity < 100)
                {
                    kind = "bgra";
                    double factor = obj.Opacity / 100.0;
                    data = new byte[pixelW * pixelH * 4];
                    bool hadAlpha = decoded.Kind == "bgra";
                    int step = hadAlpha ? 4 : 3;
                    for (int px = 0; px < pixelW * pixelH; px++)
                    {
                        data[px * 4] = decoded.Pixels[px * step];
                        data[px * 4 + 1] = decoded.Pixels[px * step + 1];
                        data[px * 4 + 2] = decoded.Pixels[px * step + 2];
                        data[px * 4 + 3] = (byte)Math.Round((hadAlpha ? decoded.Pixels[px * 4 + 3] : 255) * factor);
                    }
                }
                else
                {
                    kind = decoded.Kind;
                    data = decoded.Pixels;
                }
            }
            else
            {
                // pixels per point: 300 dpi for a picture that is only made smaller, 144 dpi for a turned one
                double scale = angle == 0 ? 300.0 / 72.0 : 2.0;
                if (Math.Max(rotW, rotH) * scale > PictureMaxSide)
                {
                    scale = PictureMaxSide / Math.Max(rotW, rotH);
                }
                pixelW = Math.Max(1, (int)Math.Round(rotW * scale));
                pixelH = Math.Max(1, (int)Math.Round(rotH * scale));
                float drawW = (float)(bw * scale), drawH = (float)(bh * scale);

                using var source = ToBitmap(decoded);
                var surfaceInfo = new SKImageInfo(pixelW, pixelH, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var surface = SKSurface.Create(surfaceInfo) ?? throw new CollectionException("IMAGE_DATA_INVALID", Path.GetFileName(full));
                var canvas = surface.Canvas;
                canvas.Clear(SKColors.Transparent);
                canvas.Translate(pixelW / 2.0f, pixelH / 2.0f);
                canvas.RotateDegrees(angle);
                using var paint = new SKPaint { IsAntialias = true };
                using var sourceImage = SKImage.FromBitmap(source);
                canvas.DrawImage(sourceImage, new SKRect(-drawW / 2.0f, -drawH / 2.0f, drawW / 2.0f, drawH / 2.0f),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
                canvas.Flush();

                using var snapshot = surface.Snapshot();
                var plainInfo = new SKImageInfo(pixelW, pixelH, SKColorType.Bgra8888, SKAlphaType.Unpremul);
                using var plain = new SKBitmap(plainInfo);
                snapshot.ReadPixels(plainInfo, plain.GetPixels());
                kind = "bgra";
                data = new byte[pixelW * pixelH * 4];
                Marshal.Copy(plain.GetPixels(), data, 0, data.Length);
                if (obj.Opacity < 100)
                {
                    double factor = obj.Opacity / 100.0;
                    for (int px = 0; px < pixelW * pixelH; px++)
                    {
                        data[px * 4 + 3] = (byte)Math.Round(data[px * 4 + 3] * factor);
                    }
                }
            }
            pictureBytes += data.LongLength;
            if (pictureBytes > PictureByteBudget)
            {
                throw new CollectionException("BUILD_LIMIT", Path.GetFileName(full));
            }
            made = pictureItems[key] = (planItems.Count, pixelW, pixelH);
            planItems.Add(new PdfPlanItem(kind, Data: data));
        }
        pageOps.Add(new JsonObject
        {
            ["Kind"] = "image",
            ["Item"] = made.Item,
            ["Rect"] = new JsonArray { cx - rotW / 2.0, cy - rotH / 2.0, cx + rotW / 2.0, cy + rotH / 2.0 },
            ["PixelWidth"] = made.Width,
            ["PixelHeight"] = made.Height,
        });
    }

    /// <summary>S4.3a: a text picture or a mosaic (BGRA, unpremultiplied) as an "image" operation on the rectangle
    /// (<paramref name="x0"/>, <paramref name="y0"/>)-(<paramref name="x1"/>, <paramref name="y1"/>) points; it counts
    /// against <see cref="PictureByteBudget"/> as picture objects do.</summary>
    private static void AddPixels(byte[] bgra, int width, int height, double x0, double y0, double x1, double y1,
        List<PdfPlanItem> planItems, JsonArray pageOps, ref long pictureBytes)
    {
        pictureBytes += bgra.LongLength;
        if (pictureBytes > PictureByteBudget) throw new CollectionException("BUILD_LIMIT", "objects");
        pageOps.Add(new JsonObject
        {
            ["Kind"] = "image",
            ["Item"] = planItems.Count,
            ["Rect"] = new JsonArray { x0, y0, x1, y1 },
            ["PixelWidth"] = width,
            ["PixelHeight"] = height,
        });
        planItems.Add(new PdfPlanItem("bgra", Data: bgra));
    }

    private static SKBitmap ToBitmap(DecodedImage image)
    {
        var info = new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var bitmap = new SKBitmap(info);

        if (image.Kind == "bgra")
        {
            Marshal.Copy(image.Pixels, 0, bitmap.GetPixels(), image.Pixels.Length);
        }
        else
        {
            int total = image.Width * image.Height;
            byte[] bgra = new byte[total * 4];
            for (int i = 0; i < total; i++)
            {
                bgra[i * 4] = image.Pixels[i * 3];         // B
                bgra[i * 4 + 1] = image.Pixels[i * 3 + 1]; // G
                bgra[i * 4 + 2] = image.Pixels[i * 3 + 2]; // R
                bgra[i * 4 + 3] = 255;
            }
            Marshal.Copy(bgra, 0, bitmap.GetPixels(), bgra.Length);
        }
        return bitmap;
    }

    private static SKBitmap ApplyDisplayTransform(SKBitmap src, int rotation, bool mirrorH, bool mirrorV)
    {
        int sw = src.Width;
        int sh = src.Height;

        bool swap = rotation % 180 == 90;
        int dw = swap ? sh : sw;
        int dh = swap ? sw : sh;

        var dst = new SKBitmap(new SKImageInfo(dw, dh, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        int totalSrc = sw * sh;
        byte[] srcBytes = new byte[totalSrc * 4];
        Marshal.Copy(src.GetPixels(), srcBytes, 0, srcBytes.Length);

        byte[] dstBytes = new byte[dw * dh * 4];

        for (int y = 0; y < dh; y++)
        for (int x = 0; x < dw; x++)
        {
            // Map (x, y) in dst back to (sx, sy) in transformed
            int rx, ry;
            switch (rotation)
            {
                case 90:
                    rx = y;
                    ry = sh - 1 - x;
                    break;
                case 180:
                    rx = sw - 1 - x;
                    ry = sh - 1 - y;
                    break;
                case 270:
                    rx = sw - 1 - y;
                    ry = x;
                    break;
                default:
                    rx = x;
                    ry = y;
                    break;
            }

            int mx = mirrorH ? (sw - 1 - rx) : rx;
            int my = mirrorV ? (sh - 1 - ry) : ry;

            int srcIdx = (my * sw + mx) * 4;
            int dstIdx = (y * dw + x) * 4;
            Buffer.BlockCopy(srcBytes, srcIdx, dstBytes, dstIdx, 4);
        }

        Marshal.Copy(dstBytes, 0, dst.GetPixels(), dstBytes.Length);
        return dst;
    }

    private static SKBitmap ResizeToTarget(SKBitmap src, int targetW, int targetH)
    {
        if (src.Width == targetW && src.Height == targetH)
        {
            return src.Copy();
        }

        var resized = new SKBitmap(new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        src.ScalePixels(resized, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return resized;
    }

    private static JsonArray BuildOcrOps(IReadOnlyList<OcrLine> lines, double W, double H, int imgW, int imgH)
    {
        double sx = W / Math.Max(1.0, imgW);
        double sy = H / Math.Max(1.0, imgH);
        var ops = new JsonArray();

        foreach (var line in lines)
        {
            string text = (line.Text ?? "").Trim();
            if (text.Length == 0) continue;
            if (line.X.Count < 2 || line.Y.Count < 2) continue;

            double minX = line.X.Min();
            double maxX = line.X.Max();
            double minY = line.Y.Min();
            double maxY = line.Y.Max();

            double x0 = Math.Max(0.0, minX * sx);
            double x1 = Math.Min(W, maxX * sx);
            double y0 = Math.Max(0.0, minY * sy);
            double y1 = Math.Min(H, maxY * sy);

            if (x1 - x0 < 2.0 || y1 - y0 < 2.0) continue;

            double size = Math.Max(4.0, Math.Min(y1 - y0, 48.0));
            var op = new JsonObject
            {
                ["Kind"] = "invisible",
                ["Text"] = text,
                ["X"] = x0,
                ["Y"] = y1 - (y1 - y0) * 0.12,
                ["Size"] = size,
                ["Width"] = x1 - x0
            };
            ops.Add(op);
        }

        return ops;
    }
}
