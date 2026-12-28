using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Notes.Engine;

/// <summary>S4.3b: a picture the engine places in a FreeText annotation (D50): unpremultiplied BGRA,
/// <paramref name="Width"/> x <paramref name="Height"/> pixels.</summary>
public sealed record WmPicture(byte[] Bgra, int Width, int Height);

/// <summary>S4.3b (S4_3B_PDF_TOOLS_SPEC 3): the engine's read-only lists and WM commands (a modified copy of a PDF
/// as a new file), as engine_client.annotations / page_object_list / form_fields / review_list / wm_apply.</summary>
public interface IPdfWmEngine : IPdfEngine
{
    /// <summary>ann-inspect: one batch (at most 100) of a page's annotations -> the engine's "inspection".</summary>
    JsonObject AnnotationPage(string pdfPath, int page, int offset = 0, int limit = 100);
    /// <summary>page-objects: one batch (at most 100) of a page's top-level objects -> the engine's "result".</summary>
    JsonObject PageObjectBatch(string pdfPath, int page, int offset = 0, int limit = 100);
    /// <summary>form-fields of pages 0 .. <paramref name="pages"/>-1, every widget (batches of 100).</summary>
    IReadOnlyList<JsonObject> FormFields(string pdfPath, int pages);
    /// <summary>review-inspect with <paramref name="job"/> (Action Inspect, Page, Offset, Limit, Search, Author, Replies, Sort) -> "document".</summary>
    JsonObject ReviewInspect(string pdfPath, JsonObject job);
    /// <summary>A WM command (review-apply, form-apply, text-edit) on a copy of <paramref name="original"/>; the engine's
    /// new file is copied to <paramref name="output"/>, which must not exist. Returns the engine's reply.</summary>
    JsonObject WmApply(string command, string original, string output, JsonObject payload,
        IReadOnlyDictionary<string, WmPicture>? pictures = null, CancellationToken cancel = default);

    /// <summary>S4.3c2 cert-list (engine_client.cert_list): the certificates of a PFX (<c>Source</c> pfx, <c>PfxBase64</c>,
    /// <c>Password</c>) or of the personal store (<c>Source</c> store) -> the engine's "certificates". Private keys are not
    /// used. The caller clears <paramref name="sign"/> afterwards.</summary>
    JsonArray CertList(JsonObject sign) => throw new EngineException("SIGN_UNSUPPORTED");
    /// <summary>S4.3c2 sig-inspect (engine_client.sig_inspect): {signatures[], unsignedFields, trust{}} of a PDF, checked
    /// against <paramref name="trust"/> ({Roots: [base64 DER], UseWindowsRoots}). Offline, read only.</summary>
    JsonObject SigInspect(string pdfPath, JsonObject? trust) => throw new EngineException("SIGN_UNSUPPORTED");
    /// <summary>S4.3c2 trust-inspect (engine_client.trust_inspect): {roots[], windowsRoots}, no document.</summary>
    JsonObject TrustInspect(JsonObject? trust) => throw new EngineException("SIGN_UNSUPPORTED");
}

public sealed partial class DspEngineWorker : IPdfWmEngine
{
    /// <summary>The WM commands this shell sends (sign-apply: S4.3c2).</summary>
    public static readonly IReadOnlySet<string> WmCommands = new HashSet<string>(StringComparer.Ordinal) { "review-apply", "form-apply", "text-edit", "sign-apply" };
    private const int FormBatch = 100, ReviewLimit = 100, AnnotationLimit = 100;
    private static readonly TimeSpan WmTimeout = TimeSpan.FromSeconds(120);

    public JsonObject AnnotationPage(string pdfPath, int page, int offset = 0, int limit = AnnotationLimit)
    {
        lock (_lock)
        {
            var (copy, sha) = Stage(pdfPath);
            var item = new JsonObject { ["Path"] = copy, ["Kind"] = "pdf", ["Page"] = page, ["Sha256"] = sha };
            var r = Call("ann-inspect", new JsonObject
            {
                ["Item"] = item, ["Offset"] = Math.Max(0, offset), ["Limit"] = Math.Clamp(limit, 1, AnnotationLimit),
            }, OpenTimeout);
            return r["inspection"] as JsonObject ?? [];
        }
    }

    public JsonObject PageObjectBatch(string pdfPath, int page, int offset = 0, int limit = 100)
    {
        lock (_lock)
        {
            var r = Call("page-objects", new JsonObject
            {
                ["Item"] = PageItem(pdfPath, page), ["Offset"] = Math.Max(0, offset), ["Limit"] = Math.Clamp(limit, 1, 100),
            }, OpenTimeout);
            return r["result"] as JsonObject ?? [];
        }
    }

    public IReadOnlyList<JsonObject> FormFields(string pdfPath, int pages)
    {
        var rows = new List<JsonObject>();
        lock (_lock)
        {
            for (int page = 0; page < pages; page++)
            {
                var item = PageItem(pdfPath, page);
                int offset = 0;
                while (true)
                {
                    var r = Call("form-fields", new JsonObject { ["Item"] = item.DeepClone(), ["Offset"] = offset, ["Limit"] = FormBatch }, OpenTimeout);
                    foreach (var f in r["fields"] as JsonArray ?? []) if (f is JsonObject o) rows.Add((JsonObject)o.DeepClone());
                    int next = (int?)r["next"] ?? 0, total = (int?)r["annotations"] ?? 0;
                    if (next >= total || next <= offset) break;
                    offset = next;
                }
            }
        }
        return rows;
    }

    public JsonArray CertList(JsonObject sign)
    {
        var job = (JsonObject)sign.DeepClone();
        try
        {
            lock (_lock)
            {
                var r = Call("cert-list", new JsonObject { ["Sign"] = job }, OpenTimeout);
                return (JsonArray)(r["certificates"]?.DeepClone() ?? new JsonArray());
            }
        }
        finally { job.Clear(); }
    }

    public JsonObject SigInspect(string pdfPath, JsonObject? trust)
    {
        lock (_lock)
        {
            var r = Call("sig-inspect", new JsonObject { ["Item"] = PageItem(pdfPath, 0), ["Trust"] = trust?.DeepClone() }, OpenTimeout);
            return r["result"] as JsonObject ?? [];
        }
    }

    public JsonObject TrustInspect(JsonObject? trust)
    {
        lock (_lock)
        {
            var r = Call("trust-inspect", new JsonObject { ["Trust"] = trust?.DeepClone() }, OpenTimeout);
            return new JsonObject { ["roots"] = r["roots"]?.DeepClone() ?? new JsonArray(), ["windowsRoots"] = (int?)r["windowsRoots"] ?? 0 };
        }
    }

    public JsonObject ReviewInspect(string pdfPath, JsonObject job)
    {
        if (((string?)job["Search"])?.Length > 512) throw new EngineException("REVIEW_QUERY_BUDGET", "search");
        var review = new JsonObject();
        foreach (var (k, v) in job) if (v is not null) review[k] = v.DeepClone();
        review["Action"] = "Inspect";
        review["Limit"] = Math.Clamp((int?)job["Limit"] ?? ReviewLimit, 1, ReviewLimit);
        review["Offset"] = Math.Max(0, (int?)job["Offset"] ?? 0);
        lock (_lock)
        {
            var r = Call("review-inspect", new JsonObject { ["Item"] = PageItem(pdfPath, 0), ["Review"] = review }, OpenTimeout);
            return r["document"] as JsonObject ?? [];
        }
    }

    /// <summary>engine_client.wm_apply: the original is copied into the session folder and hash-checked; pictures are
    /// written there as .bgra files; the engine writes its new file there too, which is copied to
    /// <paramref name="output"/> (created here, so ours to remove on failure). Then: the original still has its
    /// SHA-256 (SOURCE_CHANGED), the output has the engine's SHA-256 (OUTPUT_CHANGED) and starts with every byte of
    /// the original (WM_PREFIX_CHANGED: an incremental revision, D49). Work files are always removed.</summary>
    public JsonObject WmApply(string command, string original, string output, JsonObject payload,
        IReadOnlyDictionary<string, WmPicture>? pictures = null, CancellationToken cancel = default)
    {
        if (!WmCommands.Contains(command)) throw new EngineException("IPC_COMMAND", command);
        string src = Path.GetFullPath(original), dst = Path.GetFullPath(output);
        if (File.Exists(dst) || string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
            throw new EngineException("DESTINATION_EXISTS", Path.GetFileName(dst));
        if (!File.Exists(src)) throw new EngineException("SOURCE_NOT_FOUND", Path.GetFileName(src));
        if (new FileInfo(src).Length > StageLimit) throw new EngineException("INPUT_BUDGET", Path.GetFileName(src));
        lock (_lock)
        {
            if (_process is null || _process.HasExited) { _staged.Clear(); Start(); }
            var made = new List<string>();
            bool ok = false;
            JsonObject? fields = null;
            try
            {
                string before = SafeFiles.Sha256Hex(src);
                string copy = Path.Combine(_root!, "w-" + Guid.NewGuid().ToString("N") + ".pdf");
                made.Add(copy);
                using (var a = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var b = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    a.CopyTo(b, 1024 * 1024);
                    b.Flush(flushToDisk: true);
                }
                if (SafeFiles.Sha256Hex(copy) != before) throw new EngineException("SOURCE_CHANGED", Path.GetFileName(src));
                JsonArray? wire = null;
                foreach (var (id, pic) in pictures ?? new Dictionary<string, WmPicture>())
                {
                    if (pic.Width < 1 || pic.Height < 1 || pic.Bgra.Length != (long)pic.Width * pic.Height * 4)
                        throw new EngineException("WM_PICTURE_SIZE", id);
                    string path = Path.Combine(_root!, "w-" + Guid.NewGuid().ToString("N") + ".bgra");
                    made.Add(path);
                    WriteNew(path, pic.Bgra);
                    (wire ??= []).Add(new JsonObject
                    {
                        ["Id"] = id, ["Path"] = path, ["Sha256"] = SafeFiles.Sha256Hex(path),
                        ["PixelWidth"] = pic.Width, ["PixelHeight"] = pic.Height,
                    });
                }
                string built = Path.Combine(_root!, "w-" + Guid.NewGuid().ToString("N") + ".pdf");
                made.Add(built);
                fields = new JsonObject
                {
                    ["Item"] = new JsonObject { ["Path"] = copy, ["Kind"] = "pdf", ["Sha256"] = before },
                    ["Wm"] = new JsonObject { ["Output"] = built, ["Pictures"] = wire },
                };
                foreach (var (k, v) in payload) fields[k] = v?.DeepClone();
                cancel.ThrowIfCancellationRequested();
                var r = CallLocked(command, fields, WmTimeout);
                cancel.ThrowIfCancellationRequested();
                using (var a = new FileStream(built, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var b = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    made.Add(dst);          // created by this call: ours to remove when a check below fails
                    a.CopyTo(b, 1024 * 1024);
                    b.Flush(flushToDisk: true);
                }
                if (SafeFiles.Sha256Hex(dst) != ((string?)r["sha256"] ?? "").ToUpperInvariant()) throw new EngineException("OUTPUT_CHANGED", Path.GetFileName(dst));
                // the prefix is checked against this call's private copy (its SHA-256 is the original's "before"), so a
                // file swapped in at the original's path afterwards cannot stand in for it; the original's own SHA-256
                // is checked last
                if (!StartsWith(dst, copy) || SafeFiles.Sha256Hex(copy) != before) throw new EngineException("WM_PREFIX_CHANGED", Path.GetFileName(dst));
                if (SafeFiles.Sha256Hex(src) != before) throw new EngineException("SOURCE_CHANGED", Path.GetFileName(src));
                cancel.ThrowIfCancellationRequested();
                ok = true;
                return r;
            }
            finally
            {
                if (fields?["Sign"] is JsonObject sign) sign.Clear();       // S4.3c2: this call's copy of a password
                foreach (var f in made)
                {
                    if (ok && f == dst) continue;
                    try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }
    }

    /// <summary>True when <paramref name="path"/> begins with every byte of <paramref name="prefix"/>.</summary>
    internal static bool StartsWith(string path, string prefix)
    {
        using var a = new FileStream(prefix, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var b = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (b.Length < a.Length) return false;
        byte[] x = new byte[1 << 16], y = new byte[1 << 16];
        while (true)
        {
            int n = a.Read(x, 0, x.Length);
            if (n == 0) return true;
            int got = 0;
            while (got < n) { int m = b.Read(y, got, n - got); if (m == 0) return false; got += m; }
            if (!x.AsSpan(0, n).SequenceEqual(y.AsSpan(0, n))) return false;
        }
    }
}
