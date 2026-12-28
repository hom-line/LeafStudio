using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Notes.Engine;

/// <summary>Error from the engine or the bridge to it; <see cref="Code"/> is a fixed code such as WORKER_TIMEOUT.</summary>
public sealed class EngineException(string code, string detail = "") : Exception(code + (detail.Length > 0 ? ": " + detail : ""))
{
    public string Code { get; } = code;
    /// <summary>S4.3b: the engine's issue codes (kept only when they are codes), or a short detail of the bridge.</summary>
    public string Detail { get; } = detail;
}

/// <summary>NC N2: the page's CropBox (MediaBox when absent) in unrotated PDF space, as test_notes stores it
/// (PdfPageGeometry). Null from an engine older than 0.9.2.</summary>
public sealed record PdfCropBox(double Left, double Bottom, double Width, double Height);
public sealed record PdfPageSize(double Width, double Height, int Rotation, PdfCropBox? Crop = null);
/// <param name="Signed">S4.1: has a digital signature, by the rule of dsp_core.pdf_backend.facts (signature count, /SigFlags,
/// or a form the engine could not read in an unencrypted file: fail closed).</param>
public sealed record PdfFacts(string Sha256, bool NeedsPassword, bool Encrypted, int Pages, IReadOnlyList<PdfPageSize> PageSizes, bool Signed = false);
public sealed record RenderedPage(int Width, int Height, int Stride, byte[] Bgra);
/// <summary>S4.8a: one page of a new PDF, a JPEG (placed as is, not re-encoded) filling a page of
/// <paramref name="WidthPt"/> x <paramref name="HeightPt"/> points.</summary>
public sealed record PdfBuildImage(byte[] Jpeg, double WidthPt, double HeightPt);
public sealed record PdfBuildResult(string Sha256, long Size, int Pages);
/// <summary>S4.1: one input of a page plan, as engine_client.pdf_build's items. Either a file the user owns
/// (<paramref name="Path"/>; kind "pdf" or "jpeg"; copied and hash-checked, never written) or prepared bytes
/// (<paramref name="Data"/>; kind "jpeg", "bgr" or "bgra").</summary>
public sealed record PdfPlanItem(string Kind, string? Path = null, byte[]? Data = null);
/// <summary>S4.1: a page plan for the engine's pdf-build, the same shape dsp_core.export_plan.build_plan makes:
/// <paramref name="Pages"/> is the plan's page list (Item indexes <paramref name="Items"/>; Page, Width, Height,
/// Orientation, PixelWidth, PixelHeight, Rotation, MirrorH, MirrorV, Ops). S4.11: <paramref name="Info"/> = Title,
/// Creator, Subject written by the engine (engine_client.pdf_build info, D45); empty values are left out.</summary>
public sealed record PdfPlan(IReadOnlyList<PdfPlanItem> Items, JsonArray Pages, JsonObject? Info = null);
/// <summary>S4.1: summary of a page's top-level objects (engine page-objects).</summary>
public sealed record PdfPageObjects(int TextObjects, double LargestImageCoverage);

/// <summary>What the notes centre needs from the DuplexScanPDF engine (the backbone for every PDF operation).</summary>
public interface IPdfEngine
{
    PdfFacts Inspect(string pdfPath);
    RenderedPage Render(string pdfPath, int page, int width, int height);
    /// <summary>S4.8a: a new PDF at <paramref name="output"/> (which must not exist), one page per image.</summary>
    PdfBuildResult Build(IReadOnlyList<PdfBuildImage> pages, string output) => throw new EngineException("BUILD_UNSUPPORTED");
    /// <summary>S4.1: a new PDF at <paramref name="output"/> (which must not exist) from a full page plan.</summary>
    PdfBuildResult BuildPlan(PdfPlan plan, string output) => throw new EngineException("BUILD_UNSUPPORTED");
    /// <summary>S4.1: plain text of one page (0-based).</summary>
    string PageText(string pdfPath, int page) => throw new EngineException("TEXT_UNSUPPORTED");
    /// <summary>S6.33: the plain text of the pages from the first on, until <paramref name="next"/> says no.</summary>
    void PagesText(string pdfPath, int pages, Func<int, string, bool> next)
    {
        for (int i = 0; i < pages && next(i, PageText(pdfPath, i)); i++) { }
    }
    /// <summary>S4.1: top-level object summary of one page (0-based).</summary>
    PdfPageObjects PageObjects(string pdfPath, int page) => throw new EngineException("OBJECTS_UNSUPPORTED");
    /// <summary>S4.13b: the engine's whole "inspect" result for 文件資訊 (DocFactsRules.FromInspect reads it): the same
    /// call and SHA-256 check as <see cref="Inspect"/>, nothing dropped.</summary>
    System.Text.Json.Nodes.JsonObject InspectReply(string pdfPath) => throw new EngineException("INSPECT_UNSUPPORTED");
    /// <summary>S4.13b: the engine's read-only "outline" result ({"items": [{level, title, page}]}), as
    /// engine_client.outline (fields Path and Password only).</summary>
    System.Text.Json.Nodes.JsonObject Outline(string pdfPath) => throw new EngineException("OUTLINE_UNSUPPORTED");
}

/// <summary>Result of checking the installed engine against <c>engine/engine.lock.json</c>.</summary>
public sealed record EngineCheck(string Code, string Detail, string EngineVersion, string PdfiumSha256)
{
    public bool Verified => Code == EngineLock.Verified;
}

/// <summary>C# version of DuplexScanPDF's engine_component.check (pinned mode): every listed file present with
/// its size and SHA-256, no unlisted .exe/.dll, protocol 2, self-contained, PDFium on the reviewed list.</summary>
public static class EngineLock
{
    public const string Verified = "ENGINE_VERIFIED";
    public const string WorkerExe = "DspEngine.Worker.exe";
    public const int Protocol = 2;
    /// <summary>Same list as engine_component.ENGINE_REVIEWED_PDFIUM_SHA256 (PDFium 158.0.8125 win-x64, D20).</summary>
    public static readonly IReadOnlySet<string> ReviewedPdfium = new HashSet<string>(StringComparer.Ordinal)
    {
        "4B0DEC92555D69437BEF0DF37BE630181AB3E83A6823CA264EDE355A4F2EF994",
    };

    public static EngineCheck Check(string workerPath, string lockPath)
    {
        if (!string.Equals(Path.GetFileName(workerPath), WorkerExe, StringComparison.OrdinalIgnoreCase) || !File.Exists(workerPath))
            return new("ENGINE_NOT_FOUND", workerPath, "", "");
        JsonNode? lockJson;
        try { lockJson = JsonNode.Parse(SafeFiles.ReadBounded(lockPath, 4 * 1024 * 1024)); }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        { return new("ENGINE_INCOMPATIBLE", "lock: " + ex.GetType().Name, "", ""); }
        string version = (string?)lockJson?["engineVersion"] ?? "";
        string pdfiumSha = ((string?)lockJson?["pdfiumSha256"] ?? "").ToUpperInvariant();
        if ((int?)lockJson?["protocol"] != Protocol || (bool?)lockJson?["selfContained"] != true)
            return new("ENGINE_INCOMPATIBLE", "protocol/selfContained", version, pdfiumSha);
        var files = new Dictionary<string, (long Size, string Sha)>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in lockJson?["files"]?.AsArray() ?? [])
        {
            string rel = ((string?)f?["path"] ?? "").Replace('\\', '/');
            if (rel.Length == 0 || rel.StartsWith('/') || rel.Split('/').Contains("..")) return new("ENGINE_INCOMPATIBLE", "bad path in lock", version, pdfiumSha);
            files[rel] = ((long?)f?["size"] ?? -1, ((string?)f?["sha256"] ?? "").ToUpperInvariant());
        }
        if (!files.ContainsKey(WorkerExe) || !files.ContainsKey("pdfium.dll"))
            return new("ENGINE_FILES_MISSING", "list has no Worker / pdfium.dll", version, pdfiumSha);
        string folder = Path.GetDirectoryName(Path.GetFullPath(workerPath))!;
        var present = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(folder, p).Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = files.Keys.Where(k => !present.Contains(k)).Take(3).ToList();
        var unknown = present.Where(p => !files.ContainsKey(p) &&
            (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))).Take(3).ToList();
        if (missing.Count > 0 || unknown.Count > 0)
            return new("ENGINE_FILES_MISSING", $"missing {string.Join(',', missing)}; unlisted {string.Join(',', unknown)}", version, pdfiumSha);
        foreach (var (rel, want) in files)
        {
            string p = Path.Combine(folder, rel);
            if (new FileInfo(p).Length != want.Size || SafeFiles.Sha256Hex(p) != want.Sha)
                return new("ENGINE_HASH_MISMATCH", rel, version, pdfiumSha);
        }
        string pdfium = files["pdfium.dll"].Sha;
        if (!ReviewedPdfium.Contains(pdfium) || pdfium != pdfiumSha)
            return new("ENGINE_PDFIUM_NOT_REVIEWED", pdfium[..Math.Min(16, pdfium.Length)], version, pdfiumSha);
        return new(Verified, $"engine.lock.json ({files.Count} files)", version, pdfiumSha);
    }
}

/// <summary>The DspEngine Worker as a child process: <c>DspEngine.Worker.exe --root &lt;session folder&gt;</c>,
/// protocol 2 (4-byte little-endian length + UTF-8 JSON), PDFs staged as copies with SHA-256 checked before
/// and after (the user's file is never opened by the engine), a Windows Job Object that kills the Worker
/// with this process and caps it at 512 MiB. Same model as DuplexScanPDF's engine_client / worker_ipc.
/// Only <see cref="Commands"/> are ever sent. Calls are serialised.</summary>
public sealed partial class DspEngineWorker : IPdfEngine, IDisposable
{
    public static readonly IReadOnlySet<string> Commands = new HashSet<string>(StringComparer.Ordinal) { "ping", "inspect", "render", "pdf-build", "text", "page-objects", "close", "exit",
        // S4.11: the text layer with positions for mode 4 (engine_client.text_spans, read only)
        "text-spans",
        // S4.3b: read-only lists and WM (a modified copy as a new file; D48-D53)
        "ann-inspect", "form-fields", "review-inspect", "review-apply", "form-apply", "text-edit",
        // S4.3c2: signing (A6, D54-D56), the signature list and the trust anchors (A2), read only except sign-apply
        "sign-apply", "cert-list", "sig-inspect", "trust-inspect",
        // S4.13b: the bookmarks for 文件資訊 (read only; engine_client.outline)
        "outline" };
    private static readonly System.Text.RegularExpressions.Regex DetailCodes = new(@"^[A-Z0-9_,:.\-]{1,400}$");
    public const int MaxRequest = 4 * 1024 * 1024;
    public const int MaxResponse = 24 * 1024 * 1024;
    public const long StageLimit = 1024L * 1024 * 1024;
    public const int PagePixels = 16_000_000;
    public const int TilePixels = 4_000_000;
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(60);
    private readonly object _lock = new();
    private readonly string _worker;
    private readonly EngineCheck _check;
    private readonly string _sessionBase;
    private readonly Dictionary<string, (string Copy, string Sha)> _staged = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>S6.81: the size and time of each original when it was copied (only used with <see cref="TrustUnchanged"/>).</summary>
    private readonly Dictionary<string, (long Length, DateTime Written)> _stagedAs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>S6.81 (the workbench's PDF viewer, its own engine): a file whose size and time are as when it was copied is not
    /// hashed again for every page drawn (a large file would take seconds a page). Its copy was checked when it was made; a
    /// changed file is copied and checked again. Off for everything that writes. Inspect (opening a PDF, or opening it again
    /// after a change was seen) always hashes it: a file changed with the same size and time is copied again then.</summary>
    public bool TrustUnchanged { get; init; }
    private Process? _process;
    private JobObject? _job;
    private string? _root;
    private long _id;

    public JsonObject? Handshake { get; private set; }
    public List<string> SentCommands { get; } = [];

    /// <param name="workerPath">DspEngine.Worker.exe</param>
    /// <param name="lockPath">engine/engine.lock.json of DuplexScanPDF; the folder must match it exactly.</param>
    /// <param name="sessionBase">where per-session work folders go (default %LOCALAPPDATA%\Leaf Studio\engine-ws-notes;
    /// S6.20, was \DuplexScanPDF; the old name when the first-run copy failed)</param>
    public DspEngineWorker(string workerPath, string lockPath, string? sessionBase = null)
    {
        _worker = Path.GetFullPath(workerPath);
        _check = EngineLock.Check(_worker, lockPath);
        if (!_check.Verified) throw new EngineException(_check.Code, _check.Detail);
        _sessionBase = sessionBase ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppContext.TryGetSwitch("LeafStudio.UseOldLocalFolder", out bool old) && old ? "DuplexScanPDF" : "Leaf Studio", "engine-ws-notes");
    }

    public EngineCheck Check => _check;

    public bool IsHealthy
    {
        get
        {
            var process = _process;
            try { return Handshake is not null && process is not null && !process.HasExited; }
            catch (InvalidOperationException) { return false; }
        }
    }

    public void CheckConnection()
    {
        lock (_lock)
        {
            if (!IsHealthy) { Kill(); Start(); }
            else CallLocked("ping", new JsonObject(), OpenTimeout);
        }
    }

    private void Start()
    {
        Handshake = null;
        _root = Path.Combine(_sessionBase, "S-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        var psi = new ProcessStartInfo(_worker)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
        };
        psi.ArgumentList.Add("--root");
        psi.ArgumentList.Add(_root);
        try { _process = Process.Start(psi) ?? throw new EngineException("WORKER_START_FAILED"); }
        catch (System.ComponentModel.Win32Exception ex) { RemoveRoot(); throw new EngineException("WORKER_START_FAILED", ex.NativeErrorCode.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        if (OperatingSystem.IsWindows())
        {
            try { _job = new JobObject(_process, 512L * 1024 * 1024); }
            catch (EngineException) { Kill(); throw; }
        }
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginErrorReadLine();
        var r = CallLocked("ping", new JsonObject(), OpenTimeout);
        var problems = new List<string>();
        if ((int?)r["protocol"] != EngineLock.Protocol) problems.Add("protocol");
        var cmds = (r["commands"] as JsonArray)?.Select(c => (string?)c ?? "").ToHashSet(StringComparer.Ordinal) ?? [];
        if (!Commands.IsSubsetOf(cmds)) problems.Add("commands");
        if ((string?)r["engineVersion"] != _check.EngineVersion) problems.Add("engineVersion");
        string pdfium = ((string?)r["pdfiumSha256"] ?? "").ToUpperInvariant();
        if (!EngineLock.ReviewedPdfium.Contains(pdfium) || pdfium != _check.PdfiumSha256) problems.Add("pdfium");
        if (problems.Count > 0) { Kill(); throw new EngineException("ENGINE_INCOMPATIBLE", string.Join(';', problems)); }
        Handshake = r;
    }

    private JsonObject Call(string command, JsonObject fields, TimeSpan? timeout = null)
    {
        lock (_lock)
        {
            if (_process is null || _process.HasExited) { _staged.Clear(); Start(); }
            return CallLocked(command, fields, timeout ?? TimeSpan.FromSeconds(30));
        }
    }

    private JsonObject CallLocked(string command, JsonObject fields, TimeSpan timeout)
    {
        if (!Commands.Contains(command)) throw new EngineException("IPC_COMMAND_REFUSED", command);
        var p = _process ?? throw new EngineException("WORKER_CRASHED");
        long id = ++_id;
        var request = new JsonObject { ["Version"] = EngineLock.Protocol, ["Id"] = id, ["Command"] = command };
        foreach (var (k, v) in fields) if (v is not null) request[k] = v.DeepClone();
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(request);
        // S4.3c2: a Sign field may hold a certificate password; this call's copies of it are dropped as soon as the
        // request is serialised and the bytes are zeroed once written (the caller clears its own; spec 5)
        if (request["Sign"] is JsonObject signCopy) signCopy.Clear();
        request.Clear();
        try
        {
            if (body.Length > MaxRequest) throw new EngineException("IPC_REQUEST_LIMIT");
            byte[] head = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(head, body.Length);
            try
            {
                var stdin = p.StandardInput.BaseStream;
                stdin.Write(head);
                stdin.Write(body);
                stdin.Flush();
            }
            catch (IOException ex) { Kill(); throw new EngineException("WORKER_CRASHED", ex.GetType().Name); }
        }
        finally { Array.Clear(body); }
        SentCommands.Add(command);
        var read = Task.Run(() => ReadFrame(p.StandardOutput.BaseStream));
        if (!read.Wait(timeout)) { Kill(); throw new EngineException("WORKER_TIMEOUT", command); }
        byte[]? frame;
        try { frame = read.Result; }
        catch (AggregateException ex) when (ex.InnerException is EngineException ee) { Kill(); throw ee; }
        if (frame is null) { Kill(); throw new EngineException("WORKER_CRASHED", "exit"); }
        JsonObject data;
        try { data = JsonNode.Parse(frame) as JsonObject ?? throw new EngineException("IPC_PARSE"); }
        catch (JsonException) { Kill(); throw new EngineException("IPC_PARSE"); }
        if ((int?)data["version"] != EngineLock.Protocol || (long?)data["id"] != id) { Kill(); throw new EngineException("IPC_ID_VERSION_MISMATCH"); }
        if ((string?)data["status"] != "OK")
        {
            // S4.3b (as worker_ipc, A5a): a Worker detail is kept only when it is codes (e.g. REVIEW_WRITE_BLOCKED's issues)
            string detail = data["detail"] is JsonValue dv && dv.TryGetValue<string>(out var d) && DetailCodes.IsMatch(d) ? d : "";
            throw new EngineException((string?)data["code"] ?? "WORKER_ERROR", detail);
        }
        return data;
    }

    private static byte[]? ReadFrame(Stream s)
    {
        byte[] head = new byte[4];
        if (!ReadAll(s, head)) return null;
        int n = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (n <= 0 || n > MaxResponse) throw new EngineException("IPC_RESPONSE_LIMIT", n.ToString(System.Globalization.CultureInfo.InvariantCulture));
        byte[] body = new byte[n];
        return ReadAll(s, body) ? body : null;
    }

    private static bool ReadAll(Stream s, byte[] buf)
    {
        int off = 0;
        while (off < buf.Length)
        {
            int got = s.Read(buf, off, buf.Length - off);
            if (got == 0) return false;
            off += got;
        }
        return true;
    }

    /// <summary>Copy the user's PDF into the session folder (SHA-256 of original and copy must agree before and after).</summary>
    private (string Copy, string Sha) Stage(string original, bool trust = true)
    {
        string full = Path.GetFullPath(original);
        if (!string.Equals(Path.GetExtension(full), ".pdf", StringComparison.OrdinalIgnoreCase)) throw new EngineException("FORMAT_UNSUPPORTED");
        var info = new FileInfo(full);
        if (!info.Exists) throw new EngineException("SOURCE_NOT_FOUND", info.Name);
        if (info.Length > StageLimit) throw new EngineException("INPUT_BUDGET", info.Name);
        if (trust && TrustUnchanged && _staged.TryGetValue(full, out var same) && _stagedAs.TryGetValue(full, out var was)
            && was == (info.Length, info.LastWriteTimeUtc) && File.Exists(same.Copy) && _process is { HasExited: false })
            return same;
        string before = SafeFiles.Sha256Hex(full);
        if (_staged.TryGetValue(full, out var hit) && hit.Sha == before && File.Exists(hit.Copy)) return hit;
        if (_process is null || _process.HasExited) { _staged.Clear(); Start(); }
        string copy = Path.Combine(_root!, Guid.NewGuid().ToString("N") + ".pdf");
        using (var src = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var dst = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            src.CopyTo(dst, 1024 * 1024);
            dst.Flush(flushToDisk: true);
        }
        if (SafeFiles.Sha256Hex(copy) != before || SafeFiles.Sha256Hex(full) != before)
        {
            File.Delete(copy);
            throw new EngineException("SOURCE_CHANGED", info.Name);
        }
        while (_staged.Count >= 8)
        {
            var oldest = _staged.First();
            _staged.Remove(oldest.Key);
            _stagedAs.Remove(oldest.Key);
            try { File.Delete(oldest.Value.Copy); } catch (IOException) { }
        }
        if (_staged.TryGetValue(full, out var superseded) && superseded.Copy != copy)          // S6.81: the copy of the file as it was
        {
            try { File.Delete(superseded.Copy); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        _staged[full] = (copy, before);
        _stagedAs[full] = (info.Length, info.LastWriteTimeUtc);
        return (copy, before);
    }

    public PdfFacts Inspect(string pdfPath)
    {
        lock (_lock)
        {
            var r = InspectReply(pdfPath);
            string sha = ((string?)r["sha256"] ?? "").ToUpperInvariant();
            var sizes = (r["pageSizes"] as JsonArray ?? []).Select(s => new PdfPageSize(
                (double?)s?["width"] ?? 0, (double?)s?["height"] ?? 0, (int?)s?["rotation"] ?? 0,
                s?["cropBox"] is JsonObject c
                    ? new PdfCropBox((double?)c["left"] ?? 0, (double?)c["bottom"] ?? 0, (double?)c["width"] ?? 0, (double?)c["height"] ?? 0)
                    : null)).ToList();
            bool encrypted = (bool?)r["encrypted"] ?? false;
            var acro = r["acroForm"] as JsonObject;
            bool known = (string?)acro?["source"] == "MODEL";
            bool signed = ((int?)r["signatures"] ?? 0) > 0 || ((int?)acro?["sigFlags"] ?? -1) > 0
                || (!known && ((int?)r["formType"] ?? 0) > 0 && !encrypted);
            return new PdfFacts(sha, (bool?)r["needsPassword"] ?? false, encrypted, (int?)r["pages"] ?? 0, sizes, signed);
        }
    }

    /// <summary>S4.13b: see <see cref="IPdfEngine.InspectReply"/>.</summary>
    public JsonObject InspectReply(string pdfPath)
    {
        lock (_lock)
        {
            var (copy, sha) = Stage(pdfPath, trust: false);
            var reply = Call("inspect", new JsonObject { ["Path"] = copy }, OpenTimeout);
            if (!string.Equals((string?)reply["sha256"], sha, StringComparison.OrdinalIgnoreCase))
                throw new EngineException("WORK_COPY_CHANGED", Path.GetFileName(pdfPath));
            return reply;
        }
    }

    /// <summary>S4.13b: see <see cref="IPdfEngine.Outline"/>.</summary>
    public JsonObject Outline(string pdfPath)
    {
        lock (_lock)
        {
            var (copy, _) = Stage(pdfPath);
            return Call("outline", new JsonObject { ["Path"] = copy, ["Password"] = null }, OpenTimeout);
        }
    }

    private JsonObject PageItem(string pdfPath, int page)
    {
        var (copy, sha) = Stage(pdfPath);
        return new JsonObject { ["Path"] = copy, ["Kind"] = "pdf", ["Page"] = page, ["Rotation"] = 0, ["Sha256"] = sha };
    }

    /// <summary>S4.1: plain text of one page (engine_client.text).</summary>
    public string PageText(string pdfPath, int page)
    {
        lock (_lock)
        {
            var r = Call("text", new JsonObject { ["Item"] = PageItem(pdfPath, page) }, OpenTimeout);
            return (string?)r["text"] ?? "";
        }
    }

    /// <summary>S6.33: as <see cref="PageText"/>, but the file is copied and hashed once, not again for every page (a large
    /// file with many pages would take hours). All the text is from that one copy.</summary>
    public void PagesText(string pdfPath, int pages, Func<int, string, bool> next)
    {
        lock (_lock)
        {
            var (copy, sha) = Stage(pdfPath);
            for (int i = 0; i < pages; i++)
            {
                // the copy belongs to the session: a worker that ended takes it along
                if (_process is null || _process.HasExited) throw new EngineException("WORKER_CRASHED");
                var item = new JsonObject { ["Path"] = copy, ["Kind"] = "pdf", ["Page"] = i, ["Rotation"] = 0, ["Sha256"] = sha };
                if (!next(i, (string?)Call("text", new JsonObject { ["Item"] = item }, OpenTimeout)["text"] ?? "")) return;
            }
        }
    }

    /// <summary>S4.11: engine_client.text_spans: every span of one page with its line, font, size, colour, bold,
    /// italic, origin and box, plus the page size, rotation and picture boxes ({width, height, rotation, chars,
    /// spans[], images[]}). Fetched in batches of 5000 spans like the Tk version; read only.</summary>
    public JsonObject TextSpans(string pdfPath, int page)
    {
        const int batch = 5000;
        lock (_lock)
        {
            var item = PageItem(pdfPath, page);
            var first = Call("text-spans", new JsonObject { ["Item"] = item.DeepClone(), ["Offset"] = 0, ["Limit"] = batch }, OpenTimeout);
            var spans = new JsonArray();
            foreach (var s in first["spans"] as JsonArray ?? []) spans.Add(s?.DeepClone());
            int total = (int?)first["total"] ?? spans.Count;
            while (spans.Count < total)
            {
                var r = Call("text-spans", new JsonObject { ["Item"] = item.DeepClone(), ["Offset"] = spans.Count, ["Limit"] = batch }, OpenTimeout);
                var more = r["spans"] as JsonArray;
                if (more is null || more.Count == 0) throw new EngineException("IPC_SPANS_SHORT");
                foreach (var s in more) spans.Add(s?.DeepClone());
            }
            var result = (JsonObject)first.DeepClone();
            result["spans"] = spans;
            return result;
        }
    }

    /// <summary>S4.1: engine_client.page_objects (Offset 0, Limit 1: the summary only).</summary>
    public PdfPageObjects PageObjects(string pdfPath, int page)
    {
        lock (_lock)
        {
            var r = Call("page-objects", new JsonObject { ["Item"] = PageItem(pdfPath, page), ["Offset"] = 0, ["Limit"] = 1 }, OpenTimeout);
            var result = r["result"] as JsonObject;
            return new PdfPageObjects((int?)result?["TextObjects"] ?? 0, (double?)result?["LargestImageCoverage"] ?? 0);
        }
    }

    /// <summary>Whole page as BGRA, <paramref name="width"/> x <paramref name="height"/>, fetched in tiles of at most 4 M pixels.</summary>
    public RenderedPage Render(string pdfPath, int page, int width, int height)
    {
        if (width < 1 || height < 1 || (long)width * height > PagePixels) throw new EngineException("PIXEL_BUDGET");
        lock (_lock)
        {
            var (copy, sha) = Stage(pdfPath);
            var item = new JsonObject { ["Path"] = copy, ["Kind"] = "pdf", ["Page"] = page, ["Rotation"] = 0, ["Sha256"] = sha };
            int stride = width * 4;
            byte[] output = new byte[(long)stride * height];
            int tileW = width <= 4000 ? width : 2000, tileH = Math.Max(1, TilePixels / tileW);
            for (int y = 0; y < height; y += tileH)
            for (int x = 0; x < width; x += tileW)
            {
                int cw = Math.Min(tileW, width - x), ch = Math.Min(tileH, height - y);
                var fields = new JsonObject { ["Item"] = item.DeepClone(), ["Width"] = width, ["Height"] = height };
                if (cw != width || ch != height) fields["Clip"] = new JsonObject { ["X"] = x, ["Y"] = y, ["Width"] = cw, ["Height"] = ch };
                var r = Call("render", fields, OpenTimeout);
                if (((string?)r["sha256"] ?? "").ToUpperInvariant() != sha) throw new EngineException("WORK_COPY_CHANGED");
                if ((int?)r["width"] != cw || (int?)r["height"] != ch) throw new EngineException("IPC_RENDER_SIZE");
                byte[] tile = Convert.FromBase64String((string?)r["bgra"] ?? "");
                int tileStride = (int?)r["stride"] ?? cw * 4;
                if (tileStride < cw * 4 || tile.Length < (long)tileStride * (ch - 1) + cw * 4) throw new EngineException("IPC_RENDER_SIZE");
                for (int row = 0; row < ch; row++)
                    Buffer.BlockCopy(tile, row * tileStride, output, (y + row) * stride + x * 4, cw * 4);
            }
            return new RenderedPage(width, height, stride, output);
        }
    }

    /// <summary>S4.8a: one JPEG per page (placed as is). See <see cref="BuildPlan"/>.</summary>
    public PdfBuildResult Build(IReadOnlyList<PdfBuildImage> pages, string output)
    {
        if (pages.Count < 1 || pages.Count > 10_000) throw new EngineException("BUILD_LIMIT");
        var items = new List<PdfPlanItem>();
        var plan = new JsonArray();
        foreach (var page in pages)
        {
            if (page.Jpeg.Length < 4 || page.Jpeg[0] != 0xFF || page.Jpeg[1] != 0xD8) throw new EngineException("BUILD_ITEM_KIND", "jpeg");
            if (!(page.WidthPt > 0 && page.HeightPt > 0 && page.WidthPt <= 14_400 && page.HeightPt <= 14_400)) throw new EngineException("BUILD_LIMIT");
            items.Add(new PdfPlanItem("jpeg", Data: page.Jpeg));
            plan.Add(new JsonObject { ["Item"] = items.Count - 1, ["Width"] = page.WidthPt, ["Height"] = page.HeightPt, ["Orientation"] = 1 });
        }
        return BuildPlan(new PdfPlan(items, plan), output);
    }

    private static readonly string[] BuildKinds = ["pdf", "jpeg", "bgr", "bgra"];

    /// <summary>S4.1: the engine's pdf-build (WN: a new file in the session folder), as engine_client.pdf_build.
    /// Every input is copied into the session folder and hash-checked; the user's files must still have the same
    /// SHA-256 afterwards (SOURCE_CHANGED). The result is copied to <paramref name="output"/> through a temporary
    /// file in the same folder and a rename that never replaces an existing file; its SHA-256 must be the one the
    /// engine reported. Nothing is left behind on failure.</summary>
    public PdfBuildResult BuildPlan(PdfPlan plan, string output)
    {
        if (plan.Pages.Count < 1 || plan.Pages.Count > 10_000) throw new EngineException("BUILD_LIMIT");
        string target = Path.GetFullPath(output);
        if (!string.Equals(Path.GetExtension(target), ".pdf", StringComparison.OrdinalIgnoreCase)) throw new EngineException("FORMAT_UNSUPPORTED");
        if (File.Exists(target)) throw new EngineException("DESTINATION_EXISTS", Path.GetFileName(target));
        lock (_lock)
        {
            if (_process is null || _process.HasExited) { _staged.Clear(); Start(); }
            var made = new List<string>();
            var originals = new List<(string Path, string Sha)>();
            string? temp = null;
            try
            {
                var items = new JsonArray();
                foreach (var item in plan.Items)
                {
                    if (Array.IndexOf(BuildKinds, item.Kind) < 0) throw new EngineException("BUILD_ITEM_KIND", item.Kind);
                    if ((item.Path is null) == (item.Data is null)) throw new EngineException("BUILD_ITEM_KIND", item.Kind);
                    string copy = Path.Combine(_root!, "b-" + Guid.NewGuid().ToString("N") + "." + item.Kind);
                    string sha;
                    if (item.Path is not null)
                    {
                        if (item.Kind is not ("pdf" or "jpeg")) throw new EngineException("BUILD_ITEM_KIND", item.Kind);
                        string full = Path.GetFullPath(item.Path);
                        var info = new FileInfo(full);
                        if (!info.Exists) throw new EngineException("SOURCE_NOT_FOUND", info.Name);
                        if (info.Length > StageLimit) throw new EngineException("INPUT_BUDGET", info.Name);
                        string before = SafeFiles.Sha256Hex(full);
                        made.Add(copy);
                        using (var src = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read))
                        using (var dst = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            src.CopyTo(dst, 1024 * 1024);
                            dst.Flush(flushToDisk: true);
                        }
                        sha = SafeFiles.Sha256Hex(copy);
                        if (sha != before) throw new EngineException("SOURCE_CHANGED", info.Name);
                        originals.Add((full, before));
                    }
                    else
                    {
                        if (item.Kind == "pdf") throw new EngineException("BUILD_ITEM_KIND", item.Kind);
                        made.Add(copy);
                        WriteNew(copy, item.Data!);
                        sha = SafeFiles.Sha256Hex(copy);
                    }
                    items.Add(new JsonObject { ["Path"] = copy, ["Kind"] = item.Kind, ["Sha256"] = sha });
                }
                // engine_client.plan_version: 2 when the plan uses /Info, a blank page (Item -1) or a "page" operation
                var planInfo = new JsonObject();
                foreach (var (key, value) in plan.Info ?? [])
                    if (value is JsonValue v && v.TryGetValue(out string? text) && text.Length > 0) planInfo[key] = text;
                bool v2 = planInfo.Count > 0 || plan.Pages.Any(p => ((int?)p?["Item"] ?? 0) < 0
                    || (p?["Ops"] as JsonArray)?.Any(op => (string?)op?["Kind"] == "page") == true);
                string planPath = Path.Combine(_root!, "b-" + Guid.NewGuid().ToString("N") + ".json");
                made.Add(planPath);
                var planBody = new JsonObject { ["Version"] = v2 ? 2 : 1, ["Pages"] = plan.Pages.DeepClone() };
                if (planInfo.Count > 0) planBody["Info"] = planInfo;
                WriteNew(planPath, JsonSerializer.SerializeToUtf8Bytes(planBody));
                string built = Path.Combine(_root!, "b-" + Guid.NewGuid().ToString("N") + ".pdf");
                made.Add(built);
                var r = CallLocked("pdf-build", new JsonObject
                {
                    ["Items"] = items,
                    ["Build"] = new JsonObject { ["Plan"] = planPath, ["PlanSha256"] = SafeFiles.Sha256Hex(planPath), ["Output"] = built },
                }, OpenTimeout + TimeSpan.FromSeconds(0.5 * plan.Pages.Count));
                string sha256 = ((string?)r["sha256"] ?? "").ToUpperInvariant();
                int count = (r["pages"] as JsonArray)?.Count ?? 0;
                if (count != plan.Pages.Count) throw new EngineException("BUILD_VERIFY_FAILED");
                temp = Path.Combine(Path.GetDirectoryName(target)!, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
                using (var src = new FileStream(built, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var dst = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    src.CopyTo(dst, 1024 * 1024);
                    dst.Flush(flushToDisk: true);
                }
                if (SafeFiles.Sha256Hex(temp) != sha256) throw new EngineException("OUTPUT_CHANGED", Path.GetFileName(target));
                foreach (var (path, before) in originals)
                    if (SafeFiles.Sha256Hex(path) != before) throw new EngineException("SOURCE_CHANGED", Path.GetFileName(path));
                try { File.Move(temp, target, overwrite: false); }
                catch (IOException) when (File.Exists(target)) { throw new EngineException("DESTINATION_EXISTS", Path.GetFileName(target)); }
                temp = null;
                return new PdfBuildResult(sha256, new FileInfo(target).Length, count);
            }
            finally
            {
                if (temp is not null) try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                foreach (var f in made) try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static void WriteNew(string path, byte[] data)
    {
        using var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        f.Write(data);
        f.Flush(flushToDisk: true);
    }

    private void Kill()
    {
        try { if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        _process?.Dispose();
        _process = null;
        _job?.Dispose();
        _job = null;
        RemoveRoot();
        _staged.Clear();
    }

    private void RemoveRoot()
    {
        if (_root is null) return;
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        _root = null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_process is { HasExited: false })
            {
                try { CallLocked("exit", new JsonObject(), TimeSpan.FromSeconds(5)); _process.WaitForExit(5000); }
                catch (EngineException) { }
            }
            Kill();
        }
    }

    /// <summary>Kill-on-close Job Object with a per-process memory cap (as worker_ipc._JobObject).</summary>
    private sealed class JobObject : IDisposable
    {
        private IntPtr _handle;

        public JobObject(Process process, long memoryBytes)
        {
            _handle = Native.CreateJobObjectW(IntPtr.Zero, null);
            if (_handle == IntPtr.Zero) throw new EngineException("JOB_OBJECT_FAILED", "create");
            var info = new Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = Native.KillOnJobClose | Native.ProcessMemory;
            info.ProcessMemoryLimit = (UIntPtr)(ulong)memoryBytes;
            int size = Marshal.SizeOf<Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, buf, false);
                if (!Native.SetInformationJobObject(_handle, 9, buf, (uint)size)) throw new EngineException("JOB_OBJECT_FAILED", "limit");
            }
            finally { Marshal.FreeHGlobal(buf); }
            if (!Native.AssignProcessToJobObject(_handle, process.Handle)) throw new EngineException("JOB_OBJECT_FAILED", "assign");
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero) { Native.CloseHandle(_handle); _handle = IntPtr.Zero; }
        }
    }

    private static class Native
    {
        public const uint ProcessMemory = 0x100, KillOnJobClose = 0x2000;

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct IO_COUNTERS { public ulong A, B, C, D, E, F; }

        [StructLayout(LayoutKind.Sequential)]
        public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr handle);
    }
}
