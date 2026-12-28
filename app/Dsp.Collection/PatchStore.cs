using System.Security.Cryptography;

namespace DuplexScanPDF.Collection;

/// <summary>S4.8b2 (D251 A, spec 2.5): one stored patch picture. <see cref="Id"/> is the SHA-256 (upper-case hex) of
/// the PNG bytes, <see cref="Path"/> the file under <see cref="PatchStore.Root"/>, <see cref="Cost"/> the bytes counted
/// against <see cref="PatchStore.Limit"/> (width × height × 4 plus any extra resident bytes given when stored).</summary>
public sealed record PatchAssetInfo(string Id, string Path, int Width, int Height, long Cost);

/// <summary>S4.8b2 (D251 A, spec 2.5 「儲存與復原」「記憶體與資產生命週期」): the session's background-repair patches.
/// Each patch is an immutable transparent PNG in an application-managed folder, placed on a page as a
/// <see cref="PageObject"/> with <see cref="PageObject.PatchAsset"/>. A file is written once and never changed; the same
/// bytes are the same asset.
/// <para>Budget: the patches referenced by the document, its initial state, the undo and redo steps
/// (<see cref="DocumentModel.ReferencedPatchAssets"/>) and the snapshots being read (<see cref="Hold"/>) count once each
/// by id; together they may not pass <see cref="Limit"/>. <see cref="Put"/> checks before anything is written.</para>
/// <para>Lifetime: <see cref="Collect"/> forgets and deletes the files of assets that are neither referenced nor held.
/// Call it after history rotates, redo is cleared, a new document is loaded or a read ends (the caller passes what is
/// referenced then). <see cref="Dispose"/> deletes the whole folder. Only files this store wrote are deleted.</para>
/// Thread-safe.</summary>
public sealed class PatchStore : IDisposable
{
    /// <summary>32 MiB for all kept patch versions (spec 2.5).</summary>
    public const long Limit = 32L * 1024 * 1024;

    private readonly object _lock = new();
    private readonly Dictionary<string, PatchAssetInfo> _assets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _holds = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>The folder the patches are written to; made when missing. Use a new folder per session (for example
    /// under the temp folder): <see cref="Dispose"/> deletes it.</summary>
    public PatchStore(string root)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        Root = System.IO.Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    /// <summary>The bytes one asset counts: width × height × 4, plus <paramref name="extra"/> resident bytes (a mask, an
    /// encoded copy or another decoded copy kept with it).</summary>
    public static long CostOf(int width, int height, long extra = 0) => 4L * width * height + Math.Max(0, extra);

    /// <summary>The asset with this id, or null when this store has none (never stored, or collected).</summary>
    public PatchAssetInfo? Find(string id)
    {
        lock (_lock) return _assets.TryGetValue(id, out var a) ? a : null;
    }

    /// <summary>Number of assets kept.</summary>
    public int Count { get { lock (_lock) return _assets.Count; } }

    /// <summary>Bytes counted for these ids together with the held ones, each id once; ids this store does not know
    /// count nothing.</summary>
    public long Cost(IEnumerable<string> referenced)
    {
        lock (_lock) return CostLocked(Kept(referenced));
    }

    /// <summary>Whether new assets of these sizes would fit next to <paramref name="referenced"/> and the held ones.
    /// The pre-check before a candidate becomes resident; <see cref="Put"/> checks again.</summary>
    public bool Fits(IEnumerable<string> referenced, IEnumerable<(int Width, int Height, long Extra)> candidates)
    {
        lock (_lock)
        {
            long total = CostLocked(Kept(referenced));
            foreach (var (w, h, extra) in candidates)
            {
                if (w <= 0 || h <= 0) return false;
                total += CostOf(w, h, extra);
            }
            return total <= Limit;
        }
    }

    /// <summary>Stores a patch PNG of <paramref name="width"/> × <paramref name="height"/> pixels (checked against the
    /// PNG header) and returns it. Bytes already stored give the existing asset without writing or counting it
    /// again. PATCH_LIMIT (nothing written) when it would pass <see cref="Limit"/> next to
    /// <paramref name="referenced"/> and the held assets; BAD_ARGUMENT for a size that is not the PNG's.</summary>
    public PatchAssetInfo Put(byte[] png, int width, int height, IEnumerable<string> referenced, long extra = 0)
    {
        ArgumentNullException.ThrowIfNull(png);
        if (width <= 0 || height <= 0 || PngSize(png) != (width, height)) throw new CollectionException("BAD_ARGUMENT", "patch");
        string id = Convert.ToHexString(SHA256.HashData(png));
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_assets.TryGetValue(id, out var known)) return known;
            var kept = Kept(referenced);
            if (CostLocked(kept) + CostOf(width, height, extra) > Limit) throw new CollectionException("PATCH_LIMIT");
            string path = System.IO.Path.Combine(Root, id + ".png");
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, png);
                File.Move(temp, path, overwrite: false);
            }
            catch (IOException) when (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(png))
            {
                // the same bytes are already there (an asset collected earlier and stored again)
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            var info = new PatchAssetInfo(id, path, width, height, CostOf(width, height, extra));
            _assets[id] = info;
            return info;
        }
    }

    /// <summary>Keeps these assets (a snapshot being exported or previewed) until the returned handle is disposed;
    /// held assets count against the limit and are never collected. Holding the same id twice needs two disposals.</summary>
    public IDisposable Hold(IEnumerable<string> ids)
    {
        var list = ids.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToArray();
        lock (_lock)
            foreach (string id in list) _holds[id] = _holds.GetValueOrDefault(id) + 1;
        return new Release(this, list);
    }

    /// <summary>Forgets every asset that is neither in <paramref name="referenced"/> nor held, and deletes its file.
    /// Returns how many were removed.</summary>
    public int Collect(IEnumerable<string> referenced)
    {
        lock (_lock)
        {
            var keep = Kept(referenced);
            var gone = _assets.Keys.Where(id => !keep.Contains(id)).ToList();
            foreach (string id in gone)
            {
                try { File.Delete(_assets[id].Path); }
                catch (IOException) { continue; }          // still open somewhere: try again at the next collection
                catch (UnauthorizedAccessException) { continue; }
                _assets.Remove(id);
            }
            return gone.Count(id => !_assets.ContainsKey(id));
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _assets.Clear();
            _holds.Clear();
        }
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private HashSet<string> Kept(IEnumerable<string> referenced)
    {
        var set = new HashSet<string>(referenced.Where(id => !string.IsNullOrEmpty(id)), StringComparer.Ordinal);
        set.UnionWith(_holds.Keys);
        return set;
    }

    private long CostLocked(HashSet<string> ids) => ids.Sum(id => _assets.TryGetValue(id, out var a) ? a.Cost : 0);

    private void Unhold(IReadOnlyList<string> ids)
    {
        lock (_lock)
            foreach (string id in ids)
                if (_holds.TryGetValue(id, out int n)) { if (n <= 1) _holds.Remove(id); else _holds[id] = n - 1; }
    }

    private sealed class Release(PatchStore store, IReadOnlyList<string> ids) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) store.Unhold(ids); }
    }

    /// <summary>The width and height of a PNG's IHDR, or null when it is not a PNG.</summary>
    private static (int, int)? PngSize(byte[] png)
    {
        ReadOnlySpan<byte> sig = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        if (png.Length < 24 || !png.AsSpan(0, 8).SequenceEqual(sig) || !png.AsSpan(12, 4).SequenceEqual("IHDR"u8)) return null;
        int w = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
        int h = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
        return (w, h);
    }
}
