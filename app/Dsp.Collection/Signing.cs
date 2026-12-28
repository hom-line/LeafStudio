using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using SkiaSharp;

namespace DuplexScanPDF.Collection;

/// <summary>Who signs (wm._sign_job's ``signer``): a certificate file (<see cref="Source"/> "pfx", <see cref="PfxPath"/>,
/// <see cref="Password"/>, optionally the <see cref="Thumbprint"/> of the certificate to use) or a certificate of the
/// Windows personal store ("store", <see cref="Thumbprint"/>). The password is kept only here, in memory; callers drop
/// it with <see cref="ClearPassword"/> as soon as the signing or the certificate check has been sent.</summary>
public sealed class SignSigner
{
    public string Source { get; init; } = Signing.SourcePfx;
    public string? PfxPath { get; init; }
    public string? Password { get; private set; }
    public string? Thumbprint { get; init; }

    public static SignSigner Pfx(string? path, string? password, string? thumbprint = null) =>
        new() { Source = Signing.SourcePfx, PfxPath = path, Password = password, Thumbprint = thumbprint };
    public static SignSigner Store(string? thumbprint) => new() { Source = Signing.SourceStore, Thumbprint = thumbprint };

    public void ClearPassword() => Password = null;

    /// <summary>Never shows the password (a signer that ends up in a message or a log has none).</summary>
    public override string ToString() => $"{Source}:{(PfxPath is null ? Thumbprint : Path.GetFileName(PfxPath))}";
}

/// <summary>S4.3c2 (S4_3C_WM_SIGN_SPEC 3.3): dsp_core.wm's signing and dsp_core.wm_plan's signature box, through the
/// engine's A6 (D54-D56): one adbe.pkcs7.detached signature appended to a copy of the PDF as an incremental revision.
/// <list type="number">
/// <item>Checks: reason / location / field at most 200 characters without control characters; a certificate file at
/// most 64 KB; a store certificate chosen by thumbprint.</item>
/// <item>A text box (optional): inspect -> <see cref="SignRect"/> in a corner -> cert-list finds the certificate (it
/// must have its private key) -> <see cref="SignaturePicture"/>.</item>
/// <item>sign-apply through <see cref="IPdfWmEngine.WmApply"/> (a private copy, hashes, the prefix check). The
/// payload's password is cleared right after the call, whatever happened.</item>
/// <item>Read back with sig-inspect and the user's trust store: exactly one signature, INTACT, signed by the receipt's
/// certificate (SHA-256), else the output is removed (SIGN_NOT_SIGNED, SIGN_VERIFY_FAILED).</item>
/// <item>The original's SHA-256 is unchanged (SOURCE_CHANGED).</item>
/// </list>
/// Callers write through <see cref="PdfTools.WriteNew"/> (temporary name, renamed after the read-back). The report keeps
/// the signer's name, issuer, validity and fingerprints, never the password, the key or the certificate file.
/// app/Collection.Tests X6-X8 and X11 compare with tools/s43c2_reference.py.</summary>
public sealed class Signing(IPdfWmEngine engine, TrustStore trust)
{
    public const string SourcePfx = "pfx", SourceStore = "store";
    public const int TextMax = 200;                                  // wm.SIGN_TEXT_MAX
    public const int PfxMax = 64 * 1024;                             // wm.PFX_MAX
    public const double BoxWidth = 180.0, BoxHeight = 54.0;          // wm_plan.SIGN_BOX, points
    public const double Margin = 24.0;                               // wm_plan.SIGN_MARGIN, points from the page edges
    public const int PxPerPt = 3;                                    // wm_plan.SIGN_PX_PER_PT
    public const string PictureId = "sig-look";                      // wm.SIGN_PICTURE_ID
    public static readonly IReadOnlyList<string> Corners = ["bottom-right", "bottom-left", "top-right", "top-left"];

    public IPdfWmEngine Engine { get; } = engine;
    public TrustStore Trust { get; } = trust;
    /// <summary>The time written in the text box (this computer's clock, minutes; the engine records the exact time).</summary>
    public Func<DateTime> Clock { get; init; } = () => DateTime.Now;

    // ------------------------------------------------------------------------------------------------ checks
    /// <summary>wm.sign_text_ok: at most 200 characters (code points, as Python's len), no C0 / DEL / C1 control
    /// characters.</summary>
    public static bool TextOk(string? text) =>
        CodePoints(text ?? "") <= TextMax && !(text ?? "").Any(c => c < 0x20 || (c >= 0x7F && c <= 0x9F));

    /// <summary>wm_plan.page_supported: a text box only on a page without rotation.</summary>
    public static bool PageSupported(int rotation) => ((rotation % 360) + 360) % 360 == 0;

    /// <summary>wm_plan.sign_rect: [x0, y0, x1, y1] of the 180 x 54 pt box 24 pt from the edges in <paramref name="corner"/>
    /// (points, origin at the visible page's bottom-left corner; the engine adds the CropBox origin), or null when it
    /// does not fit or the corner is unknown.</summary>
    public static double[]? SignRect(double width, double height, string? corner)
    {
        if (corner is null || !Corners.Contains(corner) || !double.IsFinite(width) || !double.IsFinite(height)
            || width < BoxWidth + 2 * Margin || height < BoxHeight + 2 * Margin) return null;
        double x0 = corner.EndsWith("right", StringComparison.Ordinal) ? width - Margin - BoxWidth : Margin;
        double y0 = corner.StartsWith("bottom", StringComparison.Ordinal) ? Margin : height - Margin - BoxHeight;
        return [Math.Round(x0, 2), Math.Round(y0, 2), Math.Round(x0 + BoxWidth, 2), Math.Round(y0 + BoxHeight, 2)];
    }

    /// <summary>wm.SIGN_LABELS, or their i18n_en.</summary>
    public static (string Signer, string Time, string Reason) Labels(string lang) => ShellText.EnglishBase(lang)
        ? ("Signer: {0}", "Time: {0}", "Reason: {0}") : ("簽署人：{0}", "時間：{0}", "原因：{0}");

    // ------------------------------------------------------------------------------------------------ the text box
    /// <summary>wm_plan.signature_picture: text lines -> an unpremultiplied BGRA picture of <paramref name="widthPt"/> x
    /// <paramref name="heightPt"/> points at 3 px per point: a light box (white, alpha 235) with a 3 px border
    /// (40, 70, 140) and the lines in Microsoft JhengHei, shrunk until they fit; a line that still does not fit ends in
    /// '…'. Drawn as PIL does on an RGBA image: the glyph coverage mixes every channel, alpha included.</summary>
    public static WmPicture SignaturePicture(IReadOnlyList<string> lines, double widthPt, double heightPt)
    {
        int k = PxPerPt;
        int pw = (int)Math.Round(widthPt * k, MidpointRounding.ToEven), ph = (int)Math.Round(heightPt * k, MidpointRounding.ToEven);
        if (pw < 1 || ph < 1) throw new WmException("SIGN_APPEARANCE_INVALID");
        var rgba = new byte[pw * ph * 4];
        for (int y = 0; y < ph; y++)
            for (int x = 0; x < pw; x++)
            {
                bool edge = x < k || x >= pw - k || y < k || y >= ph - k;
                int o = (y * pw + x) * 4;
                if (edge) { rgba[o] = 40; rgba[o + 1] = 70; rgba[o + 2] = 140; rgba[o + 3] = 255; }
                else { rgba[o] = 255; rgba[o + 1] = 255; rgba[o + 2] = 255; rgba[o + 3] = 235; }
            }
        double pad = 4 * k, room = pw - 8 * k;
        double size = (ph - 2 * pad) / Math.Max(1, lines.Count) / 1.25;
        var face = HeaderFooter.Face();
        SKFont FontOf(double s) => new(face, Math.Max(6, (int)s)) { Edging = SKFontEdging.Antialias, Hinting = SKFontHinting.Normal, Subpixel = true, LinearMetrics = true };
        var font = FontOf(size);
        try
        {
            while (size > 7 * k && lines.Any(t => Length(font, t) > room))
            {
                size -= k / 2.0;
                font.Dispose();
                font = FontOf(size);
            }
            using var mask = new SKBitmap(new SKImageInfo(pw, ph, SKColorType.Alpha8, SKAlphaType.Premul));
            mask.Erase(SKColors.Transparent);
            using (var canvas = new SKCanvas(mask))
            using (var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true })
            {
                double ascent = Ascender(face, Math.Max(6, (int)size));
                double y = pad;
                foreach (string line in lines)
                {
                    string t = line;
                    while (CodePoints(t) > 1 && Length(font, t) > room) t = DropLast(t, 2) + "…";
                    var (glyphs, xs) = Layout(font, t);
                    if (glyphs.Length > 0)
                    {
                        using var builder = new SKTextBlobBuilder();
                        var run = builder.AllocatePositionedRun(font, glyphs.Length);
                        var gs = run.Glyphs;
                        var ps = run.Positions;
                        for (int i = 0; i < glyphs.Length; i++) { gs[i] = glyphs[i]; ps[i] = new SKPoint((float)(pad + xs[i]), 0); }
                        using var blob = builder.Build();
                        if (blob is not null) canvas.DrawText(blob, 0, (float)(y + ascent), paint);
                    }
                    y += size * 1.25;
                }
            }
            byte[] ink = [20, 20, 20, 255];
            var cover = mask.Bytes;
            int stride = mask.RowBytes;
            for (int y = 0; y < ph; y++)
                for (int x = 0; x < pw; x++)
                {
                    int m = cover[y * stride + x];
                    if (m == 0) continue;
                    int o = (y * pw + x) * 4;
                    for (int c = 0; c < 4; c++)
                    {
                        // PIL's BLEND / DIV255: (out * (255 - m) + ink * m) / 255, rounded
                        int tmp = rgba[o + c] * (255 - m) + ink[c] * m + 128;
                        rgba[o + c] = (byte)(((tmp >> 8) + tmp) >> 8);
                    }
                }
        }
        finally { font.Dispose(); }
        var bgra = new byte[rgba.Length];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            bgra[i] = rgba[i + 2]; bgra[i + 1] = rgba[i + 1]; bgra[i + 2] = rgba[i]; bgra[i + 3] = rgba[i + 3];
        }
        return new WmPicture(bgra, pw, ph);
    }

    private static int CodePoints(string s) => s.EnumerateRunes().Count();

    /// <summary>Python's s[:-n]: the string without its last <paramref name="n"/> code points.</summary>
    private static string DropLast(string s, int n)
    {
        int end = s.Length;
        for (int i = 0; i < n && end > 0; i++) end -= end >= 2 && char.IsLowSurrogate(s[end - 1]) && char.IsHighSurrogate(s[end - 2]) ? 2 : 1;
        return s[..end];
    }

    /// <summary>PIL's basic layout: each glyph advances by its hinted advance, a whole number of pixels (FreeType rounds
    /// the font's advance at this size) -> the glyphs and their pen positions.</summary>
    private static (ushort[] Glyphs, double[] Xs) Layout(SKFont font, string text)
    {
        var glyphs = font.GetGlyphs(text);
        var widths = font.GetGlyphWidths(glyphs);
        var xs = new double[glyphs.Length];
        double x = 0;
        for (int i = 0; i < glyphs.Length; i++) { xs[i] = x; x += Math.Floor(widths[i] + 0.5); }
        return (glyphs, xs);
    }

    /// <summary>PIL's ImageDraw.textlength: the sum of the rounded advances.</summary>
    private static double Length(SKFont font, string text) =>
        font.GetGlyphWidths(font.GetGlyphs(text)).Sum(w => Math.Floor(w + 0.5));

    /// <summary>FreeType's ascender at <paramref name="pixels"/> per em, rounded up (where PIL puts the top of a line): the
    /// font's hhea ascender.</summary>
    private static double Ascender(SKTypeface face, int pixels)
    {
        uint hhea = ('h' << 24) | ('h' << 16) | ('e' << 8) | 'a';
        if (face.TryGetTableData(hhea, out var table) && table.Length >= 6 && face.UnitsPerEm > 0)
        {
            int units = (short)((table[4] << 8) | table[5]);
            return Math.Ceiling(units * (double)pixels / face.UnitsPerEm);
        }
        using var f = new SKFont(face, pixels);
        return Math.Ceiling(-f.Metrics.Ascent);
    }

    // ------------------------------------------------------------------------------------------------ certificates
    /// <summary>wm._sign_job: the engine's Sign fields for <paramref name="signer"/> (no page or text yet). It holds the
    /// password: callers clear it after the call.</summary>
    public static JsonObject SignJob(SignSigner? signer)
    {
        switch (signer?.Source)
        {
            case SourcePfx:
                if (string.IsNullOrEmpty(signer.PfxPath)) throw new WmException("SIGN_PFX_REQUIRED");
                var job = new JsonObject { ["Source"] = SourcePfx, ["PfxBase64"] = PfxBase64(signer.PfxPath), ["Password"] = signer.Password ?? "" };
                if (!string.IsNullOrEmpty(signer.Thumbprint)) job["Thumbprint"] = signer.Thumbprint;
                return job;
            case SourceStore:
                if (string.IsNullOrEmpty(signer.Thumbprint)) throw new WmException("SIGN_THUMBPRINT_REQUIRED");
                return new JsonObject { ["Source"] = SourceStore, ["Thumbprint"] = signer.Thumbprint };
            default:
                throw new WmException("SIGN_SOURCE");
        }
    }

    /// <summary>wm._pfx_b64: the certificate file as base64; empty or unreadable SIGN_PFX_UNREADABLE, over 64 KB
    /// SIGN_PFX_TOO_LARGE. The file is only read.</summary>
    private static string PfxBase64(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (f.Length > PfxMax) throw new WmException("SIGN_PFX_TOO_LARGE");
            if (f.Length == 0) throw new WmException("SIGN_PFX_UNREADABLE");
            var data = new byte[f.Length];
            f.ReadExactly(data);
            try { return Convert.ToBase64String(data); }
            finally { Array.Clear(data); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new WmException("SIGN_PFX_UNREADABLE");
        }
    }

    private T Call<T>(Func<T> f)
    {
        try { return f(); }
        catch (EngineException ex) { throw new WmException(ex.Code, ex.Detail); }
    }

    /// <summary>wm.cert_list: the certificates of the certificate file (thumbprint ignored) or of the personal store ->
    /// [{subject, commonName, issuer, notBefore, notAfter, thumbprint, sha256, hasPrivateKey, keyAlgorithm, problems[]}].
    /// Private keys are not used.</summary>
    public IReadOnlyList<JsonObject> CertList(SignSigner signer)
    {
        JsonObject job = signer.Source == SourceStore
            ? new JsonObject { ["Source"] = SourceStore }
            : SignJob(SignSigner.Pfx(signer.PfxPath, signer.Password));
        try
        {
            job.Remove("Thumbprint");
            return Call(() => Engine.CertList(job)).OfType<JsonObject>().ToList();
        }
        finally { job.Clear(); }
    }

    /// <summary>Thumbprints compared without case or white space (wm._thumbprint_key).</summary>
    private static string ThumbprintKey(string? value) => string.Concat((value ?? "").Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    private static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    /// <summary>wm._sign_appearance: (rect, picture, lines) of a text box in <paramref name="corner"/> of page
    /// <paramref name="page"/>: the certificate's name, this computer's time (minutes) and the reason.</summary>
    public (double[] Rect, WmPicture Picture, IReadOnlyList<string> Lines) Appearance(string original, SignSigner signer, int page,
        string reason, string corner, string lang)
    {
        var facts = Call(() => Engine.Inspect(original));
        if (facts.NeedsPassword) throw new WmException("PDF_LOAD_ERROR_4");
        if (page < 0 || page >= facts.PageSizes.Count) throw new WmException("SIGN_PAGE");
        var size = facts.PageSizes[page];
        if (!PageSupported(size.Rotation)) throw new WmException("SIGN_VISIBLE_PAGE_UNSUPPORTED");
        var rect = SignRect(size.Width, size.Height, corner) ?? throw new WmException("SIGN_RECT_INVALID");
        var rows = CertList(signer);
        JsonObject? row;
        string want = ThumbprintKey(signer.Thumbprint);
        if (signer.Source == SourceStore)
        {
            row = rows.FirstOrDefault(r => ThumbprintKey(S(r["thumbprint"])) == want) ?? throw new WmException("SIGN_CERT_NOT_FOUND");
        }
        else
        {
            row = want.Length > 0 ? rows.FirstOrDefault(r => ThumbprintKey(S(r["thumbprint"])) == want)
                : rows.FirstOrDefault(r => (bool?)r["hasPrivateKey"] == true);
            if (row is null) throw new WmException(want.Length > 0 ? "SIGN_CERT_NOT_FOUND" : "SIGN_NO_PRIVATE_KEY");
            if ((bool?)row["hasPrivateKey"] != true) throw new WmException("SIGN_NO_PRIVATE_KEY");
        }
        var labels = Labels(lang);
        string name = S(row["commonName"]) is { Length: > 0 } cn ? cn : S(row["subject"]);
        var lines = new List<string>
        {
            string.Format(System.Globalization.CultureInfo.InvariantCulture, labels.Signer, name),
            string.Format(System.Globalization.CultureInfo.InvariantCulture, labels.Time, Clock().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)),
        };
        if (!string.IsNullOrEmpty(reason)) lines.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture, labels.Reason, reason));
        return (rect, SignaturePicture(lines, rect[2] - rect[0], rect[3] - rect[1]), lines);
    }

    // ------------------------------------------------------------------------------------------------ signing
    /// <summary>wm.sign_document: sign <paramref name="original"/> into the new file <paramref name="output"/> (which must
    /// not exist; callers pass PdfTools.WriteNew's temporary name). <paramref name="corner"/> null = invisible, else a
    /// text box there. Read back with sig-inspect (the trust store's roots): exactly one signature, INTACT, by the chosen
    /// certificate. The report never holds the password.</summary>
    public JsonObject SignDocument(string original, string output, SignSigner signer, int page = 0, string reason = "",
        string location = "", string field = "", string? corner = null, string lang = ShellText.Zh, CancellationToken cancel = default)
    {
        foreach (var text in new[] { reason, location, field })
            if (!TextOk(text)) throw new WmException("SIGN_TEXT_INVALID");
        double[]? rect = null;
        Dictionary<string, WmPicture>? pictures = null;
        IReadOnlyList<string> lines = [];
        if (!string.IsNullOrEmpty(corner))
        {
            var look = Appearance(original, signer, page, reason, corner, lang);
            rect = look.Rect;
            lines = look.Lines;
            pictures = new() { [PictureId] = look.Picture };
        }
        cancel.ThrowIfCancellationRequested();
        var sign = SignJob(signer);
        JsonObject reply;
        string before;
        try
        {
            sign["Page"] = page;
            sign["Reason"] = string.IsNullOrEmpty(reason) ? null : reason;
            sign["Location"] = string.IsNullOrEmpty(location) ? null : location;
            sign["FieldName"] = string.IsNullOrEmpty(field) ? null : field;
            if (rect is not null)
            {
                sign["Rect"] = new JsonArray(rect.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
                sign["AppearanceId"] = PictureId;
            }
            before = SafeFilesProxy.Sha256(original);
            var payload = new JsonObject { ["Sign"] = sign };
            try { reply = Call(() => Engine.WmApply("sign-apply", original, output, payload, pictures, cancel)); }
            finally { payload.Remove("Sign"); }
        }
        finally { sign.Clear(); }                                       // the password goes with it
        var receipt = reply["receipt"] as JsonObject ?? [];
        JsonObject row;
        string after;
        try
        {
            var result = Call(() => Engine.SigInspect(output, Trust.Job()));
            var rows = (result["signatures"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            if (rows.Count != 1) throw new WmException("SIGN_NOT_SIGNED");
            row = rows[0];
            // stricter than wm.sign_document: a receipt without the signer's SHA-256 is a failure ('' == '' passed there)
            string want = S((receipt["signer"] as JsonObject)?["sha256"]).ToUpperInvariant();
            if (want.Length == 0 || S(row["integrity"]) != "INTACT" || S((row["signer"] as JsonObject)?["sha256"]).ToUpperInvariant() != want)
                throw new WmException("SIGN_VERIFY_FAILED", S(row["integrity"]));
            cancel.ThrowIfCancellationRequested();                     // cancelled meanwhile: nothing is left either
            // the original's SHA-256 last (Copilot review: inside this block, so a direct caller is left nothing either)
            after = SafeFilesProxy.Sha256(original);
            if (after != before) throw new WmException("SOURCE_CHANGED");
            cancel.ThrowIfCancellationRequested();
        }
        catch
        {
            try { File.Delete(output); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
        var info = receipt["signer"] as JsonObject ?? [];
        var signerReport = new JsonObject();
        foreach (var key in new[] { "subject", "commonName", "issuer", "notAfter", "thumbprint", "sha256" }) signerReport[key] = info[key]?.DeepClone();
        return new JsonObject
        {
            ["command"] = "sign-apply", ["original"] = original, ["originalSha256Before"] = before, ["originalSha256After"] = after,
            ["output"] = output, ["outputSha256"] = S(reply["sha256"]).ToUpperInvariant(), ["source"] = receipt["source"]?.DeepClone(),
            ["signer"] = signerReport, ["signingTime"] = receipt["signingTime"]?.DeepClone(), ["timestamp"] = "NONE",
            ["visible"] = rect is not null, ["page"] = page,
            ["rect"] = rect is null ? null : new JsonArray(rect.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()),
            ["corner"] = string.IsNullOrEmpty(corner) ? null : corner,
            ["appearanceText"] = new JsonArray(lines.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()),
            ["readBack"] = new JsonArray(new JsonObject
            {
                ["integrity"] = row["integrity"]?.DeepClone(), ["trust"] = row["trust"]?.DeepClone(), ["field"] = row["field"]?.DeepClone(),
                ["coversWholeFile"] = row["coversWholeFile"]?.DeepClone(), ["ok"] = true,
            }),
        };
    }

    /// <summary>The default output (S4_3C 4): &lt;folder&gt;\&lt;name&gt;_已簽署.pdf (English: _signed), " (2)", " (3)" ... when
    /// taken.</summary>
    public static string OutputPath(string original, string? folder = null, string lang = ShellText.Zh)
    {
        folder ??= Path.GetDirectoryName(Path.GetFullPath(original))!;
        string stem = Path.GetFileNameWithoutExtension(original) + (ShellText.EnglishBase(lang) ? "_signed" : "_已簽署");
        string path = Path.Combine(folder, stem + ".pdf");
        for (int n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{stem} ({n}).pdf");
        return path;
    }
}
