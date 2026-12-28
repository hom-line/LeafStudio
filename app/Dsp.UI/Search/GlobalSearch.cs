extern alias leafcore;

using System.Diagnostics;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Explorer;
using leafcore::Leaf.Search;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Search;

/// <summary>The groups of 搜尋全部, in the order shown (G2 A).</summary>
public enum FoundGroup { Projects, Notes, Content, Files, Commands }

public enum FoundKind { Project, Document, Handwritten, Source, Artifact, File, Command }

/// <summary>Something found, or opened lately. <see cref="Place"/> is the project or folder it is in, <see cref="Page"/> the PDF page
/// of <see cref="Snippet"/> (0: none).</summary>
public sealed record FoundItem(FoundKind Kind, string Title, string Place, string Snippet = "", string? Path = null, Guid Project = default, Guid Item = default,
    int Page = 0, string? Command = null);

/// <summary>What one group has so far. <see cref="Failed"/>: a part could not be read. <see cref="Partial"/>: stopped at a limit.
/// <see cref="Reading"/>: how far the files themselves are read (S6.33).</summary>
public sealed record FoundList(IReadOnlyList<FoundItem> Items, bool Done, bool Failed = false, bool Partial = false, ContentProgress? Reading = null);

/// <summary>S6.30 (G2, G3, G6 A): looks for words in the projects, both kinds of notes, the projects' artifacts and
/// sources (S6.33: their text too), and file names. Nothing is made, changed or started by it, except the text cache beside an
/// existing project database. Everything here runs off the UI thread.</summary>
public sealed class GlobalSearch(ExplorerProjects projects, IProjectNotes documents, HandwrittenSearch handwritten, NotesEnvironment notes,
    QuickAccessStore quick, History? history)
{
    public const int MaxHits = 200, MaxQuery = 200, SnippetLength = 80;
    /// <summary>S6.33: the text inside the artifacts and sources (null: only their names).</summary>
    public ContentReader? Texts { get; init; }
    /// <summary>The limits of one search for file names (tests make them smaller).</summary>
    public int MaxFiles { get; set; } = 100_000;
    public TimeSpan MaxTime { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The words, parted by spaces; every one must be there.</summary>
    public static IReadOnlyList<string> Terms(string? query) =>
        (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();

    /// <summary>One character: names only.</summary>
    public static bool NamesOnly(IReadOnlyList<string> terms) => terms.Sum(t => t.Length) < 2;

    private static bool Has(string text, IReadOnlyList<string> terms) => terms.All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));

    /// <summary>Searches every group at the same time and reports each as it fills. Ends early when cancelled.</summary>
    public Task Run(string query, Action<FoundGroup, FoundList> report, CancellationToken cancel)
    {
        var terms = Terms(query);
        if (terms.Count == 0) return Task.CompletedTask;
        Task Group(FoundGroup group, Func<Action<FoundList>, FoundList> find) => Task.Run(() =>
        {
            void Say(FoundList list) { if (!cancel.IsCancellationRequested) report(group, list); }
            try { Say(find(Say)); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                          or System.Security.SecurityException or ArgumentException)
            {
                Diagnostics.Record(e);
                Say(new FoundList([], true, Failed: true));
            }
        }, CancellationToken.None);
        return Task.WhenAll(
            Group(FoundGroup.Projects, _ => Projects(terms)),
            Group(FoundGroup.Notes, say => Notes(terms, say, cancel)),
            Group(FoundGroup.Content, say => Content(terms, say, cancel)),
            Group(FoundGroup.Files, say => Files(terms, say, cancel)));
    }

    private FoundList Projects(IReadOnlyList<string> terms)
    {
        if (projects.Service() is not { } s) return new FoundList([], true, Failed: projects.HasCatalog);
        var tree = s.Tree(false);
        if (!tree.Ok) return new FoundList([], true, Failed: true);
        return new FoundList(tree.Value.SelectMany(w => w.Projects.Where(p => Has(p.Project.Name, terms))
            .Select(p => new FoundItem(FoundKind.Project, p.Project.Name, w.Workspace.Name, Project: p.Project.Id.Value, Item: p.Project.Id.Value))).ToList(), true);
    }

    private FoundList Notes(IReadOnlyList<string> terms, Action<FoundList> say, CancellationToken cancel)
    {
        bool names = NamesOnly(terms);
        var read = documents.Read();
        var typed = read.Notes.Where(n => terms.All(t => n.Title.Contains(t, StringComparison.OrdinalIgnoreCase)
                || !names && n.Text.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .Select(n => (At: n.Modified, Item: new FoundItem(FoundKind.Document, n.Title, n.Project, names ? "" : Snippet(n.Text, terms), Project: n.ProjectId, Item: n.Id))).ToList();
        FoundList List(IReadOnlyList<NoteIndexEntry> written, bool done, bool failed = false)
        {
            var all = written.Select(e => (At: e.ModifiedUtc ?? DateTimeOffset.MinValue, Item: new FoundItem(FoundKind.Handwritten, e.Title,
                System.IO.Path.GetDirectoryName(e.Path) ?? "", names ? "" : Snippet(e.PreviewText, terms), e.Path))).Concat(typed).OrderByDescending(x => x.At).Select(x => x.Item).ToList();
            return new FoundList(all.Take(MaxHits).ToList(), done, read.Failed || failed, all.Count > MaxHits);
        }
        say(List([], false));
        try { return List(handwritten.Find(terms, !names, found => say(List(found, false)), cancel), true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return List([], true, failed: true); }
    }

    /// <summary>S6.33 (F5 A): every word is in the name or in the text; one character looks in names only. Names first. While
    /// files are still being read, what they add comes in.</summary>
    private FoundList Content(IReadOnlyList<string> terms, Action<FoundList> say, CancellationToken cancel)
    {
        if (projects.Service() is not { } s) return new FoundList([], true, Failed: projects.HasCatalog);
        var words = terms.Select(t => TextCache.Norm(t.Replace("\"", "", StringComparison.Ordinal))).Where(t => t.Any(char.IsLetterOrDigit)).Distinct().ToList();
        if (words.Count == 0) return new FoundList([], true);
        if (!NamesOnly(terms)) Texts?.Start();
        var texts = NamesOnly(terms) || Texts is not { On: true } ? null : Texts;
        while (true)
        {
            // before looking: what is read after this is looked at in the next round
            var now = texts?.Progress;
            var all = s.Search.AllContent();
            if (!all.Ok) return new FoundList([], true, Failed: true);
            var (found, partial, failed) = Look(all.Value, words, terms, texts);
            var list = new FoundList(found, now is not { Done: false }, failed, partial, now);
            if (list.Done) return list;
            say(list);
            do
            {
                if (cancel.WaitHandle.WaitOne(300)) throw new OperationCanceledException();
            } while (texts!.Progress == now);
        }
    }

    private static (IReadOnlyList<FoundItem> Items, bool Partial, bool Failed) Look(IReadOnlyList<ContentItem> all, List<string> words, IReadOnlyList<string> terms, ContentReader? texts)
    {
        bool partial = false, failed = false;
        TextCache? cache = null;
        var inText = words.ToDictionary(w => w, _ => new Dictionary<string, long>(StringComparer.Ordinal));
        try
        {
            if ((cache = texts?.Cache) is not null)
                foreach (string w in words)
                    if (cache.Find(w) is { } at) inText[w] = at.ToDictionary(m => m.Sha256, m => m.Part, StringComparer.Ordinal);
                    else partial = true;
        }
        catch (InvalidOperationException e)
        {
            // turned off while looking, or the cache cannot be read: the names are still there
            (cache, failed) = (null, e is not ObjectDisposedException);
            if (failed) Diagnostics.Record(e);
        }
        var hits = new List<(ContentItem Item, string? Word)>();
        foreach (var item in all)
        {
            string name = TextCache.Norm(item.Name + "\n" + item.MediaType);
            var rest = words.Where(w => !name.Contains(w, StringComparison.Ordinal)).ToList();
            if (rest.All(w => inText[w].ContainsKey(item.Sha256))) hits.Add((item, rest.FirstOrDefault()));
        }
        // a source and its copy among the artifacts have the same text: found by it, only the source is listed
        var sources = hits.Where(h => h.Item.Kind == SearchKind.Source).Select(h => (h.Item.Project, h.Item.Sha256)).ToHashSet();
        hits.RemoveAll(h => h.Word is not null && h.Item.Kind == SearchKind.Artifact && sources.Contains((h.Item.Project, h.Item.Sha256)));
        var items = hits.OrderBy(h => h.Word is not null).ThenByDescending(h => h.Item.Approved).ThenByDescending(h => h.Item.Updated, StringComparer.Ordinal)
            .ThenBy(h => h.Item.Id).Take(MaxHits).Select(h =>
            {
                // found by its name: the text is shown when the first word is there too
                TextPart? part = null;
                try { part = inText[h.Word ?? words[0]].TryGetValue(h.Item.Sha256, out long at) ? cache?.Part(at) : null; }
                catch (InvalidOperationException) { }
                string snippet = part is null ? "" : Snippet(part.Text, terms) is { Length: > 0 } written ? written : Snippet(TextCache.Norm(part.Text), words);
                return new FoundItem(h.Item.Kind == SearchKind.Source ? FoundKind.Source : FoundKind.Artifact, h.Item.Name, h.Item.ProjectName, snippet,
                    Project: h.Item.Project.Value, Item: h.Item.Id, Page: snippet.Length > 0 ? part!.Page : 0);
            }).ToList();
        return (items, partial || hits.Count > MaxHits, failed);
    }

    // ------------------------------------------------------------------ file names

    /// <summary>The folders looked in, with what is under them: the projects' folders and the pinned ones, on this computer's
    /// own drives, none that is reached through a link, and none twice.</summary>
    internal IReadOnlyList<string> Folders()
    {
        var all = (projects.Service()?.FileOps.AllFolders() is { Ok: true } r ? r.Value.Select(f => f.Path) : []).Concat(quick.Pinned)
            .Select(p => ExplorerPaths.Local(p)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(p => Directory.Exists(p) && !ExplorerPaths.ThroughLink(p)).ToList();
        return all.Where(p => !all.Any(o => !string.Equals(o, p, StringComparison.OrdinalIgnoreCase) && ExplorerPaths.Within(p, o))).ToList();
    }

    private FoundList Files(IReadOnlyList<string> terms, Action<FoundList> say, CancellationToken cancel)
    {
        var watch = Stopwatch.StartNew();
        // a note in a notes folder is in the notes group
        var noteFolders = notes.LoadRoots();
        bool IsNote(string path) => NotesIndexer.Kinds.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant()) && noteFolders.Any(f => ExplorerPaths.Within(path, f));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<FoundItem>();
        void Add(string path)
        {
            if (Has(System.IO.Path.GetFileName(path), terms) && !IsNote(path) && seen.Add(path))
                found.Add(new FoundItem(FoundKind.File, System.IO.Path.GetFileName(path), System.IO.Path.GetDirectoryName(path) ?? "", Path: path));
        }
        // the files known already, when they are still there
        foreach (string known in quick.Recent.Select(x => x.Path).Concat(history is { Enabled: true } h ? h.Items.Select(i => i.Path) : []))
        {
            cancel.ThrowIfCancellationRequested();
            if (ExplorerPaths.Local(known) is { } path && Has(System.IO.Path.GetFileName(path), terms) && File.Exists(path)) Add(path);
        }
        say(new FoundList(found.Take(MaxHits).ToList(), false));
        int looked = 0, told = found.Count;
        var last = watch.Elapsed;
        var pending = new Queue<string>(Folders());          // the folders above first
        while (pending.TryDequeue(out string? folder))
        {
            try
            {
                foreach (var e in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", All))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (found.Count > MaxHits || ++looked > MaxFiles || watch.Elapsed > MaxTime) return new FoundList(found.Take(MaxHits).ToList(), true, Partial: true);
                    if ((e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    if ((e.Attributes & FileAttributes.Directory) == 0) Add(e.FullName);
                    else if (!ExplorerPaths.IsLink(e)) pending.Enqueue(e.FullName);
                }
            }
            // gone or closed to this person: the others go on
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            if (found.Count > told && watch.Elapsed - last > TimeSpan.FromMilliseconds(200))
            {
                (told, last) = (found.Count, watch.Elapsed);
                say(new FoundList(found.Take(MaxHits).ToList(), false));
            }
        }
        return new FoundList(found.Take(MaxHits).ToList(), true, Partial: found.Count > MaxHits);
    }

    private static readonly EnumerationOptions All = new() { IgnoreInaccessible = true, AttributesToSkip = 0, ReturnSpecialDirectories = false };

    /// <summary>The words around the first term that is in <paramref name="text"/>, on one line.</summary>
    internal static string Snippet(string text, IReadOnlyList<string> terms)
    {
        int at = terms.Select(t => text.IndexOf(t, StringComparison.OrdinalIgnoreCase)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
        if (at < 0) return "";
        int from = Math.Max(0, at - 20), to = Math.Min(text.Length, from + SnippetLength);
        if (from > 0 && char.IsLowSurrogate(text[from])) from--;
        if (to < text.Length && char.IsLowSurrogate(text[to])) to--;
        string part = string.Join(" ", text[from..to].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return (from > 0 ? "…" : "") + part + (to < text.Length ? "…" : "");
    }

    // ------------------------------------------------------------------ 最近 (G5 A)

    private static readonly HashSet<string> NoteKinds = new(StringComparer.OrdinalIgnoreCase) { ".tnote", ".tncanvas" };

    /// <summary>What was opened last, newest first: files that are still there, and 文件筆記 and projects that are not
    /// archived. The project database is read only when one of those is in the record.</summary>
    public IReadOnlyList<FoundItem> Recent(int max)
    {
        var items = quick.RecentItems;
        var projectNames = new Dictionary<Guid, (string Name, string Workspace)>();
        var titles = new Dictionary<Guid, (string Title, string Project)>();
        if (items.Count > 0 && projects.Service() is { } s && s.Tree(false) is { Ok: true } tree)
        {
            foreach (var w in tree.Value)
                foreach (var p in w.Projects) projectNames[p.Project.Id.Value] = (p.Project.Name, w.Workspace.Name);
            if (s.Notes.AllNotes() is { Ok: true } all)
                foreach (var n in all.Value) titles[n.Id.Value] = (n.Title, n.Project);
        }
        FoundItem? Of(QuickItem i) => i.Kind == "project"
            ? projectNames.TryGetValue(i.Project, out var p) ? new FoundItem(FoundKind.Project, p.Name, p.Workspace, Project: i.Project, Item: i.Item) : null
            : titles.TryGetValue(i.Item, out var n) ? new FoundItem(FoundKind.Document, n.Title, n.Project, Project: i.Project, Item: i.Item) : null;
        FoundItem? At(string path) => !File.Exists(path) ? null
            : new FoundItem(NoteKinds.Contains(System.IO.Path.GetExtension(path)) ? FoundKind.Handwritten : FoundKind.File, System.IO.Path.GetFileName(path),
                System.IO.Path.GetDirectoryName(path) ?? "", Path: path);
        return items.Select(i => (i.Last, Find: (Func<FoundItem?>)(() => Of(i)))).Concat(quick.Recent.Select(f => (f.Last, Find: (Func<FoundItem?>)(() => At(f.Path)))))
            .OrderByDescending(x => x.Last).Select(x => x.Find()).OfType<FoundItem>().Take(max).ToList();
    }
}
