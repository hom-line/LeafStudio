using System.Globalization;
using System.Security.Cryptography;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.65 (spec _handoff/S6_65_MODEL_DOWNLOAD_SPEC_zh_TW.md 4.2): Leaf's own models, into models\chat. Written to a .part of its own, which
/// stays when it is stopped (暫停, the connection, the program closing) and is gone on with; read again in full and renamed only when its size
/// and SHA-256 are the registered ones, otherwise deleted. The file is held open (nobody else writes it) until it is renamed. A file of that
/// name that is another one is replaced only when the person said so.</summary>
public sealed partial class ChatDownloads
{
    public const long ModelSpare = 1L << 30;

    /// <summary>A model that sends nothing for this long is stopped (tests make it short).</summary>
    public TimeSpan ModelIdle { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>The free bytes of a path's disk; null when it cannot be read (tests give their own).</summary>
    internal Func<string, long?> FreeOf { get; set; } = Free;
    /// <summary>A model's SHA-256 was read and is right: its SHA-256 and its path.</summary>
    internal Action<string, string>? Verified { get; set; }

    /// <summary>codex665 #9: whether the person still allows the network, asked just before connecting.</summary>
    internal Func<bool> Allowed { get; set; } = () => true;

    public static string ModelPath(CatalogModel m, string models) => System.IO.Path.Combine(models, "chat", m.Filename);

    /// <summary>Where an unfinished one is: a name with the model's SHA-256 in it (codex665 #4, #5), so that neither the ordinary downloader's
    /// "name.part" nor anybody else's file is taken for it, or it for theirs.</summary>
    public static string PartPath(CatalogModel m, string models) => ModelPath(m, models) + "." + m.Sha256[..8] + ".part";

    /// <summary>Downloads a model, or goes on with one. Null when it started, else the key of why not. <paramref name="check"/>: only reads the file
    /// that is there. <paramref name="replace"/>: the person agreed that a file of that name goes. Looks at the disk: not on the window's thread.</summary>
    public string? StartModel(CatalogModel m, string models, bool check = false, bool replace = false)
    {
        if (m.DownloadUrl is not { } url && !check) return "chat.web.badurl";
        string path = ModelPath(m, models);
        if (!ChatPrefs.LocalPath(path) || !ChatModels.LocalDrive(path)) return "chat.official.write";
        try { if (!check) Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "chat.official.write"; }
        if (!ChatModels.PlainChain(System.IO.Path.GetDirectoryName(path)!) || Target(path) is not null) return "chat.official.write";
        ChatDownload d;
        lock (_all)
        {
            if (_all.Any(x => x.Active && string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase))) return "chat.download.same";
            if (_all.Count(x => x.Active) >= MaxRunning) return "chat.download.busy";
            _all.RemoveAll(x => x.Model is not null && string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
            d = new ChatDownload { Id = ++_next, Url = m.DownloadUrl ?? ModelCatalog.RemoteUrl, Path = path, Model = m, Total = m.SizeBytes };
            _all.Insert(0, d);
        }
        Changed?.Invoke();
        _ = Task.Run(() => RunModel(d, m, PartPath(m, models), check, replace));
        return null;
    }

    /// <summary>清除未完成的檔案. False when it is being written or could not be deleted.</summary>
    public bool ClearPart(CatalogModel m, string models)
    {
        string path = ModelPath(m, models);
        lock (_all)
        {
            if (_all.Any(x => x.Active && string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase)) || Target(path) is not null) return false;
            // codex665 #3: one that another window is writing cannot be deleted
            try { File.Delete(PartPath(m, models)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            _all.RemoveAll(x => x.Model is not null && string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
        }
        Changed?.Invoke();
        return true;
    }

    private async Task RunModel(ChatDownload d, CatalogModel m, string part, bool check, bool replace)
    {
        string state = "failed", detail = "";
        string? problem = null;
        bool drop = false, named = false;
        FileStream? file = null;
        var cancel = d.Stop.Token;
        // codex665 #2: the file the person agreed to replace; another one that came meanwhile is not
        (long, DateTime, DateTime)? agreed = null;
        static (long, DateTime, DateTime)? Now(string path) => new FileInfo(path) is { Exists: true } f ? (f.Length, f.LastWriteTimeUtc, f.CreationTimeUtc) : null;
        try
        {
            // the file that is there: the right one needs no download; another one is the person's
            if (new FileInfo(d.Path) is { Exists: true } there)
            {
                if (there.Length == m.SizeBytes)
                {
                    State(d, "verifying");
                    using var old = new FileStream(d.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
                    if (Right(await Hash(d, old, cancel).ConfigureAwait(false), m))
                    {
                        // noted while nobody can change it (codex665 #7)
                        Done(d, m);
                        state = "done";
                        return;
                    }
                }
                if (check || !replace) throw new WebProblem("chat.official.other");
                d.Checked = 0;
                agreed = Now(d.Path);
            }
            else if (check) throw new WebProblem("chat.official.other");

            try
            {
                file = OwnedFile.Open(part);
                if (m.DownloadUrl is { } from)
                {
                    // marked now (it stays when it is renamed): nothing can be written beside it while it is held
                    await file.DisposeAsync().ConfigureAwait(false);
                    file = null;
                    MarkFromInternet(part, from);
                    file = OwnedFile.Open(part);
                }
            }
            // another window of Leaf Studio writes it
            catch (IOException e) when ((e.HResult & 0xFFFF) == 32) { throw new WebProblem("chat.download.same"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new WebProblem("chat.official.write"); }
            if (file.Length > m.SizeBytes) file.SetLength(0);
            d.Done = file.Length;
            if (file.Length < m.SizeBytes)
            {
                State(d, "running");
                if (!Allowed()) throw new WebProblem("chat.web.off");
                if (Room(d.Path, m.SizeBytes - file.Length) is { } full) throw full;
                using var access = web();
                var speed = new Meter(d, () => Changed?.Invoke(), () => Room(d.Path, m.SizeBytes - d.Done) is { } low ? throw low : 0);
                await access.Resume(m.DownloadUrl!, file, m.SizeBytes, ModelIdle, left => Room(d.Path, left), speed.Report, HuggingFace.HostOk, cancel).ConfigureAwait(false);
            }
            await file.FlushAsync(cancel).ConfigureAwait(false);
            file.Flush(flushToDisk: true);
            State(d, "verifying");
            if (!Right(await Hash(d, file, cancel).ConfigureAwait(false), m)) throw new WebProblem("chat.official.hash");
            cancel.ThrowIfCancellationRequested();
            if (!ChatModels.PlainChain(System.IO.Path.GetDirectoryName(d.Path)!) || Target(d.Path) is not null) throw new WebProblem("chat.official.write");
            // one that came meanwhile is not replaced without asking
            if (Now(d.Path) is { } now && now != agreed) throw new WebProblem("chat.official.other");
            // renamed while it is still ours: what was read is what gets the name, and what is noted as checked
            if (!OwnedFile.Rename(file.SafeFileHandle, d.Path, replace: agreed is not null)) throw new WebProblem(File.Exists(d.Path) ? "chat.official.inuse" : "chat.official.write");
            named = true;
            File.SetLastWriteTimeUtc(file.SafeFileHandle, DateTime.UtcNow);
            Done(d, m);
            state = "done";
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { state = "paused"; }
        catch (WebProblem p)
        {
            drop = p.Key == "chat.official.hash";
            (problem, detail) = p switch
            {
                { Key: "chat.web.http", Detail: "401" or "403" or "404" } => ("chat.official.private", ""),
                { Key: "chat.web.unreachable" or "chat.web.timeout" or "chat.web.short" } => ("chat.official.offline", ""),
                _ => (p.Key, p.Detail),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problem = "chat.official.write"; }
        // anything else still ends it (it never stays 下載中)
        catch (Exception e) when (e is not OutOfMemoryException) { problem = "chat.web.failed"; }
        finally
        {
            try
            {
                if (file is not null)
                {
                    bool empty = file.Length == 0;
                    await file.DisposeAsync().ConfigureAwait(false);
                    if (!named && (drop || empty)) File.Delete(part);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (drop) d.Done = 0;
            lock (_all) (d.State, d.Problem, d.Detail, d.Speed) = (state, problem, detail, 0);
            Changed?.Invoke();
        }
    }

    private static bool Right(string sha, CatalogModel m) => string.Equals(sha, m.Sha256, StringComparison.OrdinalIgnoreCase);

    private void Done(ChatDownload d, CatalogModel m)
    {
        (d.Done, d.Sha256) = (m.SizeBytes, m.Sha256);
        Verified?.Invoke(m.Sha256, d.Path);
    }

    private void State(ChatDownload d, string state)
    {
        lock (_all) d.State = state;
        Changed?.Invoke();
    }

    /// <summary>The whole file, read again from the disk.</summary>
    private async Task<string> Hash(ChatDownload d, FileStream file, CancellationToken cancel)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var chunk = new byte[1 << 20];
        long told = Environment.TickCount64;
        file.Position = 0;
        d.Checked = 0;
        for (int n; (n = await file.ReadAsync(chunk, cancel).ConfigureAwait(false)) > 0;)
        {
            hash.AppendData(chunk, 0, n);
            d.Checked += n;
            if (Environment.TickCount64 - told < 250) continue;
            told = Environment.TickCount64;
            Changed?.Invoke();
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>Null when the disk has room for <paramref name="left"/> more bytes and <see cref="ModelSpare"/>.</summary>
    private WebProblem? Room(string path, long left) => FreeOf(path) is { } free && free < left + ModelSpare ? Missing(left + ModelSpare - free) : null;

    /// <summary>How many GB are missing, rounded up.</summary>
    private static WebProblem Missing(long bytes) => new("chat.official.disk", (Math.Ceiling(bytes / 1e8) / 10).ToString("0.0", CultureInfo.InvariantCulture));

    /// <summary>How far and how fast (over the last few seconds), told at most four times a second; the disk looked at again every 16 MB (still the
    /// rest and <see cref="ModelSpare"/>, codex665 #14).</summary>
    private sealed class Meter(ChatDownload d, Action tell, Func<int> disk)
    {
        private readonly Queue<(long At, long Done)> _last = new();
        private long _told, _looked = -1;

        public void Report(long done)
        {
            d.Done = done;
            if (_looked < 0) _looked = done;
            if (done - _looked >= 16L << 20)
            {
                _looked = done;
                disk();
            }
            long now = Environment.TickCount64;
            if (now - _told < 250 && _last.Count > 0) return;
            _told = now;
            _last.Enqueue((now, done));
            while (_last.Count > 2 && now - _last.Peek().At > 5000) _last.Dequeue();
            var first = _last.Peek();
            if (now - first.At > 200) d.Speed = (done - first.Done) * 1000.0 / (now - first.At);
            tell();
        }
    }
}
