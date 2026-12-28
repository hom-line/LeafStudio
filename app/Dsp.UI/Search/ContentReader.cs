extern alias leafcore;

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI.Explorer;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Search;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Search;

/// <summary>How far the reading is: <see cref="Read"/> of <see cref="All"/> files, how many could not be read to the end, and
/// whether it is over.</summary>
public sealed record ContentProgress(int Read, int All, int Unread, bool Done);

/// <summary>S6.33 (F2-F4 A): reads the words inside the projects' artifacts and sources for 搜尋全部, one file at a time on one
/// thread of its own, and keeps them in search-text.sqlite in the Leaf folder. It begins with a search and goes on when the
/// panel is closed; what was read is not read again. The person's files are only read. What is not safe or not certain is
/// left out and only found by name: encrypted files, files that are only in the cloud, network folders, links, and sources
/// that are not the registered version any more.</summary>
public sealed partial class ContentReader(string leafBase, Func<WorkspaceService?> service, Func<IPdfEngine?> newEngine, Func<bool> enabled) : IDisposable
{
    public const string FileName = "search-text.sqlite";

    private readonly object _gate = new(), _opening = new();
    private readonly Dictionary<Guid, long> _notNow = [];
    private CancellationTokenSource _stop = new();
    private Thread? _thread;
    private TextCache? _cache;
    private bool _again, _disposed;
    private ContentProgress _progress = new(0, 0, 0, true);

    /// <summary>The limits (tests make them smaller).</summary>
    public TimeSpan MaxTime { get; set; } = TimeSpan.FromSeconds(60);
    public long MaxCacheBytes { get; set; } = 1L << 30;
    /// <summary>Tests: called before each file is read.</summary>
    internal Action<string>? Reading { get; set; }
    internal Func<string, FileAttributes> Attributes { get; set; } = File.GetAttributes;

    public string CachePath { get; } = Path.Combine(leafBase, FileName);
    private string WorkFolder => Path.Combine(leafBase, "work", "search");
    private string ChatFolder => Path.Combine(leafBase, "work", "chat");

    /// <summary>The setting 搜尋檔案內容.</summary>
    public bool On => enabled();

    public ContentProgress Progress
    {
        get { lock (_gate) return _progress; }
    }

    // ------------------------------------------------------------------ the cache

    /// <summary>The cache, when there is one and the setting is on.</summary>
    public TextCache? Cache
    {
        get { lock (_opening) return File.Exists(CachePath) ? Open() : null; }
    }

    private TextCache? Open()
    {
        lock (_opening)
        {
            if (_disposed || !enabled()) return null;
            if (_cache is not null) return _cache;
            try { return _cache = TextCache.Open(CachePath); }
            catch (InvalidOperationException e) { Diagnostics.Record(e); }
            // it cannot be used as it is, and everything in it can be read again
            return Delete() ? _cache = TextCache.Open(CachePath) : null;
        }
    }

    private void Close()
    {
        _cache?.Dispose();
        _cache = null;
    }

    private bool Delete()
    {
        try
        {
            if (Directory.Exists(leafBase))
                foreach (string end in new[] { "-wal", "-shm", "-journal", "" }) File.Delete(CachePath + end);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Record(e);
            return false;
        }
    }

    /// <summary>Begins to read what is not read yet; a search during the reading: the list is looked at once more after it. With
    /// the setting off, a cache that could not be deleted then is deleted now. Call off the UI thread.</summary>
    public void Start()
    {
        if (!enabled())
        {
            if (File.Exists(CachePath)) TurnOff();
            return;
        }
        lock (_gate)
        {
            if (_disposed) return;
            _again = true;
            _progress = _progress with { Done = false };
            if (_thread is not null) return;
            var stop = _stop.Token;
            _thread = new Thread(() => Work(stop)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "search-text" };
            _thread.Start();
        }
    }

    /// <summary>The setting was turned off: stops reading and deletes the cache. False: it could not be deleted. Call off the
    /// UI thread.</summary>
    public bool TurnOff()
    {
        Stop(Timeout.InfiniteTimeSpan);
        lock (_opening)
        {
            if (enabled()) return true;
            Close();
            return Delete();
        }
    }

    private void Stop(TimeSpan wait)
    {
        Thread? thread;
        lock (_gate)
        {
            _stop.Cancel();
            _stop = new CancellationTokenSource();
            thread = _thread;
        }
        thread?.Join(wait);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop(TimeSpan.FromSeconds(1));
        // a long write ends by itself; closing the window does not wait for it
        _ = Task.Run(() => { lock (_opening) Close(); }).Wait(TimeSpan.FromSeconds(1));
    }

    // ------------------------------------------------------------------ reading

    private void Work(CancellationToken stop)
    {
        while (true)
        {
            lock (_gate)
            {
                if (!_again || stop.IsCancellationRequested)
                {
                    _thread = null;
                    _progress = _progress with { Done = true };
                    return;
                }
                _again = false;
            }
            try { ReadAll(stop); }
            catch (OperationCanceledException) { }
            // the cache or the project database cannot be used now: the next search tries again. Whatever it is, it must not
            // end the program from this thread.
            catch (Exception e) { if (!stop.IsCancellationRequested) Diagnostics.Record(e); }
        }
    }

    private void ReadAll(CancellationToken stop)
    {
        if (service()?.Search.AllContent() is not { Ok: true } all) return;
        // the same content is read once, from whichever can be read
        var files = all.Value.Where(f => ContentText.MaxBytes(f.Name) > 0 && ContentText.EngineMayRead(f)).GroupBy(f => f.Sha256).ToList();
        if (files.Count == 0 && !File.Exists(CachePath)) return;
        if (Open() is not { } cache) return;
        cache.Keep(files.Select(f => f.Key).ToHashSet(StringComparer.Ordinal));
        var known = cache.States();
        int read = 0, unread = 0;
        foreach (string state in files.Select(f => known.GetValueOrDefault(f.Key)).OfType<string>())
        {
            read++;
            if (state != TextCache.Done) unread++;
        }
        void Say()
        {
            lock (_gate) _progress = new ContentProgress(read, files.Count, unread, false);
        }
        Say();
        IPdfEngine? engine = null;
        try
        {
            if (Directory.Exists(WorkFolder)) foreach (string left in Directory.GetFiles(WorkFolder, "*.pdf")) Remove(left);
            foreach (var same in files.Where(f => !known.ContainsKey(f.Key)))
            {
                string? state = null;
                foreach (var file in same)
                {
                    stop.ThrowIfCancellationRequested();
                    if (cache.Size() >= MaxCacheBytes || (state = ReadOne(file, cache, ref engine, stop)) is not null) break;
                }
                read++;
                if (state != TextCache.Done) unread++;
                Say();
            }
        }
        finally { (engine as IDisposable)?.Dispose(); }
    }

    /// <summary>Reads one file into the cache and returns what the cache now says of it; null: nothing, it cannot be read here
    /// or now.</summary>
    private string? ReadOne(ContentItem file, TextCache cache, ref IPdfEngine? engine, CancellationToken stop) => ReadOne(file, (state, parts) =>
    {
        cache.Put(file.Sha256, state, parts);
        return state;
    }, _notNow, WorkFolder, ref engine, stop);

    private readonly object _chat = new();
    private readonly List<(Guid Id, long Mark, string Text, bool Whole)> _lastRead = [];

    /// <summary>S6.34 (H4 A): the words of one file for Leaf Chat, by the same rules and with an engine of its own that ends with the
    /// reading; nothing is kept on the disk. The last few are kept in memory, so that the next part is not read anew. Null: it
    /// cannot be read here or now. Call off the UI thread.</summary>
    internal (string Text, bool Whole)? ReadText(ContentItem file, CancellationToken stop)
    {
        try { lock (_chat) return ReadTextNow(file, stop); }
        catch (ObjectDisposedException) { return null; }          // the program is closing
    }

    private (string Text, bool Whole)? ReadTextNow(ContentItem file, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        long mark = 0;
        try
        {
            if (file.Kind == SearchKind.Source)
            {
                if (SourcePath(file) is not { } path) return null;
                mark = File.GetLastWriteTimeUtc(path).Ticks;
            }
            if (_lastRead.FindIndex(r => r.Id == file.Id && r.Mark == mark) is >= 0 and var at) return (_lastRead[at].Text, _lastRead[at].Whole);
            if (Directory.Exists(ChatFolder)) foreach (string left in Directory.GetFiles(ChatFolder, "*.pdf")) Remove(left);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        (string Text, bool Whole)? read = null;
        IPdfEngine? engine = null;
        try
        {
            ReadOne(file, (state, parts) =>
            {
                if (state != TextCache.Skipped) read = (string.Join("\n\n", parts.Select(p => p.Text)), state == TextCache.Done);
                return state;
            }, [], ChatFolder, ref engine, stop);
        }
        finally { (engine as IDisposable)?.Dispose(); }
        if (read is not { } text) return null;
        if (_lastRead.Count == 4) _lastRead.RemoveAt(0);
        _lastRead.Add((file.Id, mark, text.Text, text.Whole));
        return text;
    }

    private string? ReadOne(ContentItem file, Func<string, IReadOnlyList<TextPart>, string> put, Dictionary<Guid, long> notNow, string work, ref IPdfEngine? engine,
        CancellationToken stop)
    {
        if (file.Length > ContentText.MaxBytes(file.Name) || !ContentText.EngineMayRead(file)) return null;
        string? temp = null;
        long mark = 0;
        try
        {
            string? path = null;
            if (file.Kind == SearchKind.Source)
            {
                if ((path = SourcePath(file)) is null) return null;
                mark = File.GetLastWriteTimeUtc(path).Ticks;
            }
            // not tried again before the program starts anew, or the file changes
            if (notNow.TryGetValue(file.Id, out long tried) && tried == mark) return null;
            Reading?.Invoke(file.Name);
            var watch = Stopwatch.StartNew();
            bool More() => !stop.IsCancellationRequested && watch.Elapsed < MaxTime;
            // other programs can go on changing, moving or deleting the file meanwhile
            using var input = path is not null ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
                : service()?.Search.OpenContent(file) is { Ok: true } open ? open.Value : null;
            if (input is null || input.Length != file.Length) return NotNow();
            if (!ContentText.IsPdf(file.Name))
            {
                byte[] bytes = new byte[file.Length];
                input.ReadExactly(bytes);
                if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != file.Sha256) return NotNow();
                var text = ContentText.Read(file.Name, bytes, More);
                stop.ThrowIfCancellationRequested();
                return text.Ok ? Put(text.Value.Whole ? TextCache.Done : TextCache.Partial, [new TextPart(0, text.Value.Text)]) : Put(TextCache.Skipped, []);
            }
            if ((engine ??= newEngine()) is not { } pdf) return null;
            Directory.CreateDirectory(work);
            temp = Path.Combine(work, Guid.NewGuid().ToString("N") + ".pdf");
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) input.CopyTo(output);
            stop.ThrowIfCancellationRequested();
            var facts = pdf.Inspect(temp);
            if (!string.Equals(facts.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase)) return NotNow();
            if (facts.Encrypted || facts.NeedsPassword) return Put(TextCache.Skipped, []);
            var parts = new List<TextPart>();
            int chars = 0, pages = 0;
            pdf.PagesText(temp, Math.Min(facts.Pages, ContentText.MaxPages), (page, words) =>
            {
                string text = Joined(words);
                int room = ContentText.MaxChars - chars;
                parts.Add(new TextPart(page + 1, text.Length > room ? text[..room] : text));
                if (text.Length > room) return false;
                chars += text.Length;
                pages++;
                return More();
            });
            stop.ThrowIfCancellationRequested();
            return Put(pages == facts.Pages ? TextCache.Done : TextCache.Partial, parts);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EngineException or System.Security.SecurityException or ArgumentException
                                      or NotSupportedException or OutOfMemoryException)
        {
            // one file that cannot be read leaves the others; an engine that stopped starts again for the next one
            return NotNow();
        }
        finally { if (temp is not null) Remove(temp); }

        string? NotNow()
        {
            notNow[file.Id] = mark;
            return null;
        }
        string Put(string state, IReadOnlyList<TextPart> parts) => put(state, parts);
    }

    /// <summary>Deletes a copy made here.</summary>
    private static void Remove(string temp)
    {
        try { File.Delete(temp); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Windows' "recall on open" and "recall on data access": opening the file would download it.</summary>
    private const FileAttributes OnlyInCloud = FileAttributes.Offline | (FileAttributes)0x00040000 | (FileAttributes)0x00400000;

    /// <summary>The source's file, when it is on this computer, as long as it was, and no link leads to it.</summary>
    /// <summary>S6.41 (T2 A): a source's file for ④, when it is the one registered (where it was, not a link, not only in the cloud, the same
    /// length and SHA-256); null otherwise. Reads the whole file: call off the UI thread.</summary>
    internal string? CheckedSource(ContentItem source, CancellationToken stop)
    {
        try
        {
            if (source.Kind != SearchKind.Source || SourcePath(source) is not { } path) return null;
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            if (input.Length != source.Length) return null;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[1 << 16];
            for (int n; (n = input.Read(buffer)) > 0;)
            {
                stop.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, n);
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset()) == source.Sha256 ? path : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException) { return null; }
    }

    private string? SourcePath(ContentItem source)
    {
        if (service()?.SourcePath(new SourceId(source.Id)) is not { Ok: true } found || ExplorerPaths.Local(found.Value) is not { } path) return null;
        var info = new FileInfo(path);
        return info.Exists && (Attributes(path) & OnlyInCloud) == 0 && info.Length == source.Length && !ExplorerPaths.IsLink(info)
            && !ExplorerPaths.ThroughLink(info.DirectoryName!) ? path : null;
    }

    // a line end between Han, kana or the signs used with them; or after the engine's mark of a parted word
    [GeneratedRegex(@"(?<=[　-ヿ㐀-鿿豈-﫿！-･])[ \t]*\r?\n[ \t]*(?=[　-ヿ㐀-鿿豈-﫿！-･])|￾\s*")]
    private static partial Regex LineEnd();

    /// <summary>A line of a PDF ends in the middle of a sentence: Chinese and Japanese go on without a space, and a word that
    /// was parted is put together.</summary>
    internal static string Joined(string page) => LineEnd().Replace(page, "");
}
