using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection;

/// <summary>S4.13b: why 文件資訊 could not check a PDF: <see cref="Code"/> is SOURCE_CHANGED (the file changed while it
/// was read), the engine's code (EngineException.Code), or the exception's type name.</summary>
public sealed class DocInfoException(string code, string detail = "") : Exception(code + (detail.Length > 0 ? ": " + detail : ""))
{
    public string Code { get; } = code;
    public string Detail { get; } = detail;
}

/// <summary>S4.13b (spec 2.1): pdf_docinfo.DocInfoCache with the built-in check only (D152). One PDF is checked once
/// per SHA-256 whatever its name (at most <see cref="Limit"/> remembered, the oldest dropped first); SHA-256, size and
/// modification time are compared before and after every check (<see cref="DocInfoException"/> SOURCE_CHANGED
/// otherwise, and the entry is forgotten). Thread-safe: callers run it on a worker thread; two callers asking for
/// the same PDF at once cause one check. Nothing is ever written.</summary>
public sealed class DocInfoCache(Func<IPdfEngine?> engine, Func<TrustStore>? trust = null, int limit = DocInfoCache.DefaultLimit)
{
    /// <summary>pdf_docinfo.LIMIT.</summary>
    public const int DefaultLimit = 32;

    public int Limit { get; } = limit;

    // the engine factory (called on the worker thread; null = no engine). Kept as a field so the contract compiles.
    private readonly Func<IPdfEngine?> _engine = engine;

    // the user's trust store for sig-inspect (TrustStore.Default() when null; tests pass an isolated one)
    private readonly Func<TrustStore> _trust = trust ?? (() => TrustStore.Default());

    /// <summary>How many PDFs were really inspected (tests: a second ask for the same content costs nothing).</summary>
    private readonly object _gate = new();
    private readonly Dictionary<string, DocInfo> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _order = new();
    private int _checks;
    public int Checks => Volatile.Read(ref _checks);

    /// <summary>pdf_docinfo.DocInfoCache.summary: the engine's inspect reply and outline through
    /// <see cref="DocFactsRules"/>; a PDF that needs a password gives a DocInfo with NeedsPassword and no bookmarks.
    /// No engine → <see cref="DocInfoException"/> ENGINE_UNAVAILABLE.</summary>
    public DocInfo Summary(string path)
    {
        try
        {
            var before = Stamp(path);
            lock (_gate)
            {
                if (!_entries.TryGetValue(before.Hash, out var info))
                {
                    var pdf = _engine() ?? throw new DocInfoException("ENGINE_UNAVAILABLE");
                    Interlocked.Increment(ref _checks);
                    try
                    {
                        var raw = pdf.InspectReply(path);
                        var facts = DocFactsRules.FromInspect(raw, []);
                        var bookmarks = facts.NeedsPassword ? [] : DocFactsRules.Outline(pdf.Outline(path));
                        info = new(path, before.Hash, DocFactsRules.Security(path, facts), facts.Annotations, bookmarks);
                    }
                    catch
                    {
                        Verify(path, before);
                        throw;
                    }
                }
                Verify(path, before);
                if (Limit > 0 && _entries.TryAdd(before.Hash, info))
                {
                    _order.Enqueue(before.Hash);
                    while (_entries.Count > Limit) _entries.Remove(_order.Dequeue());
                }
                return info with { Path = path, Security = info.Security with { Path = path } };
            }
        }
        catch (DocInfoException) { throw; }
        catch (EngineException ex) { throw new DocInfoException(ex.Code, ex.Detail); }
        catch (Exception ex) { throw new DocInfoException(ex.GetType().Name, ex.Message); }
    }

    /// <summary>docinfo_ui._docinfo_fetch(signatures=True): (signatures, valid) from the engine's sig-inspect with the
    /// trust store's Job() (the constructor's <c>trust</c>), only for a signed PDF and a working engine; null when it was not checked or failed (the
    /// line then says 是).</summary>
    public (int Signatures, int Valid)? SignatureSummary(string path, DocInfo info)
    {
        if (info.Security.Signatures == 0) return null;
        try
        {
            var before = Stamp(path);
            if (!string.Equals(before.Hash, info.Sha256, StringComparison.OrdinalIgnoreCase)) return null;
            if (_engine() is not IPdfWmEngine pdf) return null;
            var result = DocInfoText.SignatureSummary(pdf.SigInspect(path, _trust().Job()));
            Verify(path, before);
            return result;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Forgets one PDF (by SHA-256) or, with null, all of them.</summary>
    public void Invalidate(string? sha256 = null)
    {
        lock (_gate)
        {
            if (sha256 is null)
            {
                _entries.Clear();
                _order.Clear();
                return;
            }
            if (!_entries.ContainsKey(sha256) && File.Exists(sha256)) sha256 = Stamp(sha256).Hash;
            if (!_entries.Remove(sha256)) return;
            int count = _order.Count;
            for (int i = 0; i < count; i++)
            {
                string hash = _order.Dequeue();
                if (!string.Equals(hash, sha256, StringComparison.OrdinalIgnoreCase)) _order.Enqueue(hash);
            }
        }
    }

    private static (string Hash, long Length, DateTime Modified) Stamp(string path)
    {
        var file = new FileInfo(path);
        long length = file.Length;
        DateTime modified = file.LastWriteTimeUtc;
        using var stream = File.OpenRead(path);
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
        file.Refresh();
        if (!file.Exists || file.Length != length || file.LastWriteTimeUtc != modified)
            throw new DocInfoException("SOURCE_CHANGED");
        return (hash, length, modified);
    }

    private void Verify(string path, (string Hash, long Length, DateTime Modified) before)
    {
        try
        {
            if (Stamp(path) == before) return;
        }
        catch (IOException) { }
        Invalidate(before.Hash);
        throw new DocInfoException("SOURCE_CHANGED");
    }
}
