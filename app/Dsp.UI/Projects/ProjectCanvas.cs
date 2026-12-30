using System.Security.Cryptography;
using System.Text;
using DuplexScanPDF.Notes.Canvas;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>One card on the 專案畫布 (spec _handoff/VW1_CANVAS_SKELETON_SPEC_zh_TW.md, C1-C10 A). <see cref="Kind"/>: "project",
/// "root" (a project folder), "folder", "file", "notes" (the group of the project's notes) or "note". <see cref="Key"/> names it
/// in what is saved (<see cref="ProjectCanvas.KeyOf"/>). <see cref="Inside"/>: how many things are in a folder (or the notes
/// group); <see cref="Folded"/>: they are not drawn; <see cref="ForRoom"/>: folded because 5,000 cards were reached (C5 A).
/// <see cref="Missing"/>: a file that is gone (a grey card). <see cref="Root"/>: which project folder it is in (its colour;
/// -1 for the project and the notes).</summary>
/// <para>VW2b (D13, D14 A): "topics" (the group of 主題), "topic" (a 主題, or the 收集箱: key <c>inbox</c>). <see cref="Ref"/>: a
/// file or folder outside the project folders (引用, key <c>ref:</c>), or what is in a referenced folder: only looked at, never
/// changed here. <see cref="Stale"/>: a reference whose original changed since it was last looked at (原件已更新).
/// <see cref="Color"/>: a topic's colour.</para></summary>
public sealed record CanvasCard(string Key, string Kind, string Name, string? Path, Guid? Note, Guid? Asset, int Parent, int Depth, int Root,
    long Size = -1, DateTime Modified = default, int Inside = 0, bool Folded = false, bool ForRoom = false, bool Missing = false,
    bool Ref = false, bool Stale = false, string? Color = null)
{
    public bool IsFolder => Kind is "root" or "folder";
    /// <summary>A card that can fold: a folder, the project's notes, the topics, a topic (the 收集箱 holds references).</summary>
    public bool CanFold => Kind is "root" or "folder" or "notes" or "topics" or "topic";
    /// <summary>A file or folder of the project that may be changed from the canvas (VW2b, V21 A): not a reference, not gone.</summary>
    public bool IsProjectItem => Kind is "file" or "folder" && !Ref && !Missing && Path is not null;
    /// <summary>The reference's ID (a <c>ref:</c> card), else null.</summary>
    public string? RefId => Key.StartsWith("ref:", StringComparison.Ordinal) ? Key[4..] : null;
    /// <summary>The topic's ID (the 收集箱: "inbox"), else null.</summary>
    public string? TopicId => Kind == "topic" ? Key == "inbox" ? "inbox" : Key[6..] : null;
}

/// <summary>What the 畫布 draws: the cards, their top left corners (board units; each card is <see cref="ProjectCanvas.CardW"/> ×
/// <see cref="ProjectCanvas.CardH"/>), and the line from each card to the one it is in. <see cref="FoldedForRoom"/>: how many folders
/// were folded because 5,000 cards were reached.
/// <para>VW2b (D13 A): <see cref="TopicLines"/> from a topic to what is in it (dashed, drawn as the lines are).</para>
/// <para>VW2a: <see cref="H"/> each card's height (a big card, 顯示成卡片 or 縮略圖, is <see cref="ProjectCanvas.BigH"/>; null: all
/// <see cref="ProjectCanvas.CardH"/>); <see cref="Shape"/> how it was placed (the tree or 縮略圖).</para></summary>
public sealed record CanvasLayout(IReadOnlyList<CanvasCard> Cards, double[] X, double[] Y, (int From, int To)[] Edges, int FoldedForRoom,
    double[]? H = null, CanvasShape? Shape = null, (int From, int To)[]? TopicLines = null)
{
    public double HeightOf(int i) => H is { } h ? h[i] : ProjectCanvas.CardH;
    public bool Grid => Shape?.Grid == true;

    public int IndexOf(string key)
    {
        for (int i = 0; i < Cards.Count; i++)
            if (Cards[i].Key == key) return i;
        return -1;
    }

    /// <summary>The card and everything drawn under it.</summary>
    public HashSet<int> Below(int top)
    {
        var all = new HashSet<int> { top };
        for (int i = top + 1; i < Cards.Count; i++)
            if (Cards[i].Parent >= 0 && all.Contains(Cards[i].Parent)) all.Add(i);
        return all;
    }

    /// <summary>What moves with a card when it is dragged: in the tree, everything under it; in 縮略圖, a folder's own area (the
    /// files right in it, not the folders in it, which have their own areas).</summary>
    public HashSet<int> MovesWith(int top)
    {
        if (!Grid) return Below(top);
        var all = new HashSet<int> { top };
        for (int i = top + 1; i < Cards.Count; i++)
            if (Cards[i].Parent == top && !Cards[i].CanFold) all.Add(i);
        return all;
    }

    /// <summary>The folders a card is in (nearest first).</summary>
    public IEnumerable<int> Above(int card)
    {
        for (int i = card >= 0 && card < Cards.Count ? Cards[card].Parent : -1; i >= 0; i = Cards[i].Parent) yield return i;
    }

    public (double Left, double Top, double Right, double Bottom) Extent() => Extent(Enumerable.Range(0, Cards.Count));

    public (double Left, double Top, double Right, double Bottom) Extent(IEnumerable<int> cards)
    {
        double l = double.MaxValue, t = double.MaxValue, r = double.MinValue, b = double.MinValue;
        foreach (int i in cards)
        {
            l = Math.Min(l, X[i]);
            t = Math.Min(t, Y[i]);
            r = Math.Max(r, X[i] + ProjectCanvas.CardW);
            b = Math.Max(b, Y[i] + HeightOf(i));
        }
        return l == double.MaxValue ? (0, 0, 0, 0) : (l, t, r, b);
    }
}

/// <summary>VW2a (D4 A): how the cards are placed. <see cref="Grid"/>: 縮略圖, one area per folder with its files in rows of
/// <see cref="Columns"/> big cards; <see cref="Sort"/> in an area: null by name, "date" newest first, "kind" by type.</summary>
public sealed record CanvasShape(bool Grid = false, string? Sort = null, int Columns = 6)
{
    public static readonly CanvasShape Tree = new();
}

/// <summary>What the 畫布 is worked out from: the project, its folders (id, path), its notes, the file IDs it has
/// (<c>file_assets</c>, by full path), the files with an ID that are gone, and what the user changed. <see cref="Known"/>: the
/// cards drawn last time (spec 3: what is new in a folder goes at the end of its column, so that the cards above stay).</summary>
/// <para>VW2b (D13, D14 A): the topics (the 收集箱 first) and the references, as the user made them.</para>
public sealed record CanvasInput(string Project, IReadOnlyList<(Guid Id, string Path)> Roots, IReadOnlyList<(Guid Id, string Title)> Notes,
    IReadOnlyDictionary<string, Guid> Assets, IReadOnlyList<(Guid Asset, string Path, bool Folder)> Gone, IReadOnlyDictionary<string, CanvasOverride> Changes,
    string NotesLabel, IReadOnlySet<string>? Known = null, IReadOnlyList<CanvasTopic>? Topics = null, IReadOnlyList<CanvasReference>? Refs = null,
    string TopicsLabel = "主題", string InboxLabel = "收集箱");

/// <summary>VW2b (D13 A): a 主題 (<see cref="Id"/> 32 hex digits; the 收集箱 is "inbox"), and the keys of what is in it. Nothing is
/// moved or copied: a topic only points at cards.</summary>
public sealed record CanvasTopic(string Id, string Name, string? Color, IReadOnlyList<string> Members)
{
    public string Key => Id == CanvasArchive.InboxId ? "inbox" : "topic:" + Id;
}

/// <summary>VW2b (D14 A): a file or folder outside the project folders, kept in the canvas file (never the project's database or
/// the original's folder): its full path, its size and time when last looked at, what Windows calls it (to find it after 改名 or
/// 搬移 on the same drive), and the card it is under (null: the 收集箱).</summary>
public sealed record CanvasReference(string Id, string Path, bool Folder, long Size, DateTimeOffset? Modified, string? Volume, string? Index, string? Parent)
{
    public string Key => "ref:" + Id;
}

/// <summary>VW1 (C3-C6 A): the 專案畫布 of a project, worked out from its folders each time; only what the user changed is saved
/// (V5 A). Read only: it lists folders and never changes a file.
/// <para>C3 A: a tree from left to right, the same each time. Each card is a block: what is in a folder goes in the next column,
/// one under the other, folders first, then by name (the 檔案總管's order); the folder sits beside the middle of its block, so
/// that no two blocks overlap. A card the user moved takes what is under it along (<see cref="CanvasOverride.Dx"/>).</para>
/// <para>C5 A: a folder with more than <see cref="FoldOver"/> things is folded until it is opened; at most <see cref="MaxCards"/>
/// cards, added one level at a time from the left, so that the deepest folders are folded first. Hidden and system files are
/// left out (as in the 檔案總管); links are listed, not followed.</para></summary>
public static class ProjectCanvas
{
    public const int MaxCards = 5000;
    public const int FoldOver = 200;
    public const double CardW = 200, CardH = 40, Column = 260, Row = 52;
    /// <summary>VW2a (D2 A): a big card (顯示成卡片, and every file in 縮略圖), 200 × 150.</summary>
    public const double BigH = 150;
    /// <summary>VW2a (D4 A): 縮略圖: the room between cards, an area's indent per level, and the room under an area.</summary>
    public const double GridGap = 16, GridIndent = 24, AreaGap = 28;
    /// <summary>D4 A: at least 4 cards in a row of 縮略圖.</summary>
    public const int MinColumns = 4, MaxColumns = 12;

    /// <summary>D4 A: how many big cards fit in a row of a view <paramref name="width"/> wide (at 100%).</summary>
    public static int ColumnsFor(double width) => Math.Clamp((int)Math.Floor((width - 2 * GridIndent) / (CardW + GridGap)), MinColumns, MaxColumns);

    private static readonly EnumerationOptions Listing = new()
    {
        IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    public static string AssetKey(Guid asset) => "asset:" + asset.ToString("N");
    public static string NoteKey(Guid note) => "note:" + note.ToString("N");
    public static string RootKey(Guid root) => "root:" + root.ToString("N");

    /// <summary>A file or folder without a file ID yet: named by its path (a hash, so that no path is written in the canvas file).</summary>
    public static string PathKey(string fullPath) =>
        "path:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(fullPath).TrimEnd('\\').ToUpperInvariant())))[..32];

    public static string NormalPath(string path) => Path.GetFullPath(path).TrimEnd('\\').ToUpperInvariant();

    /// <summary>The key of a file or folder: its file ID when it has one, else its path.</summary>
    public static string KeyOf(string fullPath, IReadOnlyDictionary<string, Guid> assets) =>
        assets.TryGetValue(NormalPath(fullPath), out var id) ? AssetKey(id) : PathKey(fullPath);

    /// <summary>What the user changed about a card: by its key, or (a file that got its ID since) by its path.</summary>
    public static CanvasOverride? Change(IReadOnlyDictionary<string, CanvasOverride> changes, string key, string? path) =>
        changes.TryGetValue(key, out var c) ? c : path is not null && key.StartsWith("asset:", StringComparison.Ordinal)
            && changes.TryGetValue(PathKey(path), out var p) ? p : null;

    /// <summary>Works out the canvas. Call off the UI thread.</summary>
    public static CanvasLayout Build(CanvasInput input, CancellationToken cancel = default, int max = MaxCards, CanvasShape? shape = null)
    {
        var cards = new List<CanvasCard>();
        var open = new Queue<(int At, List<FileSystemInfo>? Inside)>();
        var gone = input.Gone.GroupBy(g => NormalPath(System.IO.Path.GetDirectoryName(g.Path) ?? g.Path))
            .ToDictionary(g => g.Key, g => g.OrderBy(x => System.IO.Path.GetFileName(x.Path), StringComparer.CurrentCultureIgnoreCase).ToList());
        int forRoom = 0;

        int Add(CanvasCard card)
        {
            cards.Add(card);
            return cards.Count - 1;
        }
        bool Opens(CanvasOverride? change, int inside) => change?.Open ?? inside <= FoldOver;

        int top = Add(new CanvasCard("project", "project", input.Project, null, null, null, -1, 0, -1));
        for (int r = 0; r < input.Roots.Count && cards.Count < max; r++)
        {
            var (id, path) = input.Roots[r];
            string key = RootKey(id);
            var inside = List(path);
            int count = inside.Count + (gone.TryGetValue(NormalPath(path), out var g) ? g.Count : 0);
            bool opens = Opens(Change(input.Changes, key, null), count);
            int at = Add(new CanvasCard(key, "root", System.IO.Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path, path, null, null,
                top, 1, r, Inside: count, Folded: !opens || count == 0));
            if (opens && count > 0) open.Enqueue((at, inside));
        }
        if (input.Notes.Count > 0 && cards.Count < max)
        {
            var change = Change(input.Changes, "notes", null);
            bool opens = Opens(change, input.Notes.Count);
            int group = Add(new CanvasCard("notes", "notes", input.NotesLabel, null, null, null, top, 1, -1, Inside: input.Notes.Count, Folded: !opens));
            if (opens) open.Enqueue((group, null));
        }

        // VW2b (D13, D14 A): the topics, the 收集箱 first; the references under the card they were put under (else the 收集箱)
        var topics = input.Topics is { Count: > 0 } ts ? ts : [new CanvasTopic(CanvasArchive.InboxId, "", null, [])];
        var refs = (input.Refs ?? []).ToList();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        int inbox = -1;
        // the group is drawn once there is a topic or a reference (an empty 收集箱 alone is not drawn; 新主題 and 引用 are in the
        // project's and the folders' menus)
        if (cards.Count < max && (topics.Count > 1 || refs.Count > 0))
        {
            bool opens = Change(input.Changes, "topics", null)?.Open ?? true;
            int group = Add(new CanvasCard("topics", "topics", input.TopicsLabel, null, null, null, top, 1, -1, Inside: topics.Count, Folded: !opens));
            if (opens)
                foreach (var t in topics)
                {
                    if (cards.Count >= max) break;
                    bool isInbox = t.Id == CanvasArchive.InboxId;
                    // the 收集箱 holds references (its count is set once they are placed); a topic only points (no cards in it)
                    int at = Add(new CanvasCard(t.Key, "topic", isInbox ? input.InboxLabel : t.Name, null, null, null, group, 2, -1,
                        Folded: isInbox && Change(input.Changes, t.Key, null)?.Open == false, Color: t.Color));
                    if (isInbox) inbox = at;
                }
        }

        void AddRefsUnder(int at, IEnumerable<CanvasReference> under)
        {
            var parent = cards[at];
            foreach (var r in under)
            {
                if (!placed.Add(r.Id)) continue;
                if (cards.Count >= max) { forRoom++; continue; }
                bool exists = r.Folder ? Directory.Exists(r.Path) : File.Exists(r.Path);
                long size = -1;
                DateTime modified = default;
                bool stale = false;
                if (exists && !r.Folder)
                {
                    try
                    {
                        var info = new FileInfo(r.Path);
                        size = info.Length;
                        modified = info.LastWriteTime;
                        stale = info.Length != r.Size || r.Modified is { } m && Math.Abs((info.LastWriteTimeUtc - m.UtcDateTime).TotalSeconds) >= 2;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
                var sub = exists && r.Folder ? List(r.Path) : [];
                bool opens = exists && r.Folder && Opens(Change(input.Changes, r.Key, null), sub.Count);
                int i = Add(new CanvasCard(r.Key, r.Folder ? "folder" : "file", System.IO.Path.GetFileName(r.Path.TrimEnd('\\')) is { Length: > 0 } n ? n : r.Path,
                    r.Path, null, null, at, parent.Depth + 1, -1, size, modified, Inside: sub.Count, Folded: r.Folder && (!opens || sub.Count == 0),
                    Missing: !exists, Ref: true, Stale: stale));
                if (opens && sub.Count > 0) open.Enqueue((i, sub));
            }
        }
        var refsUnder = refs.Where(r => r.Parent is not null).GroupBy(r => r.Parent!).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        if (inbox >= 0 && !cards[inbox].Folded) AddRefsUnder(inbox, refs.Where(r => r.Parent is null));

        void Drain()
        {
        while (open.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var (at, inside) = open.Dequeue();
            var card = cards[at];
            if (card.Ref)
            {
                // what is in a referenced folder: only looked at (D14 A)
                inside ??= List(card.Path!);
                if (cards.Count + inside.Count > max) { cards[at] = card with { Folded = true, ForRoom = true }; forRoom++; continue; }
                foreach (var info in inside)
                {
                    bool folder = (info.Attributes & FileAttributes.Directory) != 0;
                    bool link = (info.Attributes & FileAttributes.ReparsePoint) != 0;
                    var sub = folder && !link ? List(info.FullName) : [];
                    string key = PathKey(info.FullName);
                    bool opens = folder && !link && Opens(Change(input.Changes, key, info.FullName), sub.Count);
                    int i = Add(new CanvasCard(key, folder ? "folder" : "file", info.Name, info.FullName, null, null, at, card.Depth + 1, -1,
                        info is FileInfo f ? f.Length : -1, info.LastWriteTime, Inside: sub.Count, Folded: folder && (!opens || sub.Count == 0), Ref: true));
                    if (opens && sub.Count > 0) open.Enqueue((i, sub));
                }
                continue;
            }
            if (card.Kind == "notes")
            {
                if (cards.Count + input.Notes.Count > max) { cards[at] = card with { Folded = true, ForRoom = true }; forRoom++; continue; }
                foreach (var (id, title) in input.Notes) Add(new CanvasCard(NoteKey(id), "note", title, null, id, null, at, card.Depth + 1, -1));
                continue;
            }
            var missing = gone.TryGetValue(NormalPath(card.Path!), out var gl)
                ? gl.Where(x => Change(input.Changes, AssetKey(x.Asset), null)?.Hidden != true).ToList() : [];
            inside ??= List(card.Path!);
            if (cards.Count + inside.Count + missing.Count > max) { cards[at] = card with { Folded = true, ForRoom = true }; forRoom++; continue; }
            var named = inside.Select(info => (Info: info, Asset: input.Assets.TryGetValue(NormalPath(info.FullName), out var a) ? a : (Guid?)null))
                .Select(x => (x.Info, x.Asset, Key: x.Asset is { } aid ? AssetKey(aid) : PathKey(x.Info.FullName))).ToList();
            if (input.Known is { Count: > 0 } known && named.Any(x => known.Contains(x.Key)))
                named = [.. named.Where(x => known.Contains(x.Key)), .. named.Where(x => !known.Contains(x.Key))];          // new ones last
            foreach (var (info, asset, key) in named)
            {
                bool folder = (info.Attributes & FileAttributes.Directory) != 0;
                if (!folder)
                {
                    Add(new CanvasCard(key, "file", info.Name, info.FullName, null, asset, at, card.Depth + 1, card.Root,
                        info is FileInfo f ? f.Length : -1, info.LastWriteTime));
                    continue;
                }
                bool link = (info.Attributes & FileAttributes.ReparsePoint) != 0;
                var sub = link ? [] : List(info.FullName);
                int count = sub.Count + (gone.TryGetValue(NormalPath(info.FullName), out var sg) ? sg.Count : 0);
                bool opens = !link && Opens(Change(input.Changes, key, info.FullName), count);
                int i = Add(new CanvasCard(key, "folder", info.Name, info.FullName, null, asset, at, card.Depth + 1, card.Root,
                    Modified: info.LastWriteTime, Inside: count, Folded: !opens || count == 0));
                if (opens && count > 0) open.Enqueue((i, sub));
            }
            foreach (var x in missing)
                Add(new CanvasCard(AssetKey(x.Asset), x.Folder ? "folder" : "file", System.IO.Path.GetFileName(x.Path), x.Path, null, x.Asset, at,
                    card.Depth + 1, card.Root, Missing: true, Folded: x.Folder));
            if (refsUnder.TryGetValue(card.Key, out var here)) AddRefsUnder(at, here);          // VW2b (D14 A): put under this folder
        }
        }
        Drain();
        // references whose card is not drawn (folded, gone): in the 收集箱
        var left = refs.Where(r => !placed.Contains(r.Id)).ToList();
        if (left.Count > 0 && inbox >= 0 && !cards[inbox].Folded)
        {
            AddRefsUnder(inbox, left);
            Drain();
        }

        if (inbox >= 0)
        {
            int inInbox = cards.Count(c => c.Parent == inbox);
            int waiting = cards[inbox].Folded ? refs.Count(r => !placed.Contains(r.Id)) : 0;
            cards[inbox] = cards[inbox] with { Inside = inInbox + waiting };
        }

        // VW2b (D13 A): the lines from each topic to what is in it, where both are drawn
        var lines = new List<(int, int)>();
        if (topics.Any(t => t.Members.Count > 0))
        {
            var at = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < cards.Count; i++) at.TryAdd(cards[i].Key, i);
            foreach (var t in topics)
                if (at.TryGetValue(t.Key, out int from))
                    foreach (string m in t.Members)
                        if (at.TryGetValue(m, out int to) && to != from) lines.Add((from, to));
        }

        return Arrange(new CanvasLayout(cards, [], [], [], forRoom, TopicLines: [.. lines]), input.Changes, shape);
    }

    /// <summary>Folders first, then by name (the 檔案總管's order).</summary>
    private static List<FileSystemInfo> List(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Listing)
                .OrderBy(i => (i.Attributes & FileAttributes.Directory) == 0)
                .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
    }

    /// <summary>The same cards placed again after a move, 復原, 重新排列 or a change of <paramref name="shape"/> (nothing is read
    /// from the folders). Null <paramref name="shape"/>: as the layout was.</summary>
    public static CanvasLayout Arrange(CanvasLayout layout, IReadOnlyDictionary<string, CanvasOverride> changes, CanvasShape? shape = null)
    {
        shape ??= layout.Shape ?? CanvasShape.Tree;
        var cards = layout.Cards;
        var h = new double[cards.Count];
        for (int i = 0; i < cards.Count; i++)
            h[i] = cards[i].CanFold || cards[i].Kind is "project" ? CardH
                : shape.Grid || Change(changes, cards[i].Key, cards[i].Path)?.Card == true ? BigH : CardH;
        var (xs, ys) = shape.Grid ? PlaceGrid(cards, changes, h, shape) : Place(cards, changes, h);
        var edges = shape.Grid ? [] : cards.Select((c, i) => (c.Parent, i)).Where(e => e.Parent >= 0).ToArray();
        return layout with { X = xs, Y = ys, Edges = edges, H = h, Shape = shape };
    }

    /// <summary>C3 A: where each card goes in the tree. Children always come after their parent in the list. A big card (D2 A)
    /// takes more room, so what is below it moves down.</summary>
    private static (double[] X, double[] Y) Place(IReadOnlyList<CanvasCard> cards, IReadOnlyDictionary<string, CanvasOverride> changes, double[] h)
    {
        int n = cards.Count;
        var children = new List<int>[n];
        for (int i = 0; i < n; i++) children[i] = [];
        for (int i = 0; i < n; i++)
            if (cards[i].Parent >= 0) children[cards[i].Parent].Add(i);
        double RowOf(int i) => h[i] + (Row - CardH);
        var height = new double[n];
        for (int i = n - 1; i >= 0; i--)
            height[i] = Math.Max(RowOf(i), children[i].Sum(c => height[c]));

        double[] x = new double[n], y = new double[n];
        var dx = new double[n];
        var dy = new double[n];
        double topOf = 0;
        for (int t = 0; t < n; t++)
        {
            if (cards[t].Parent >= 0) continue;
            var todo = new Stack<(int Card, double Top)>();
            todo.Push((t, topOf));
            topOf += height[t] + Row;
            while (todo.Count > 0)
            {
                var (i, blockTop) = todo.Pop();
                var change = Change(changes, cards[i].Key, cards[i].Path);
                int parent = cards[i].Parent;
                dx[i] = (parent >= 0 ? dx[parent] : 0) + (change?.Dx ?? 0);
                dy[i] = (parent >= 0 ? dy[parent] : 0) + (change?.Dy ?? 0);
                x[i] = cards[i].Depth * Column + dx[i];
                y[i] = blockTop + (height[i] - RowOf(i)) / 2 + dy[i];
                double at = blockTop;
                foreach (int c in children[i])
                {
                    todo.Push((c, at));
                    at += height[c];
                }
            }
        }
        return (x, y);
    }

    /// <summary>D4 A: 縮略圖. One area per folder (and the project, and the notes), in the tree's order going down: the folder's card
    /// on top, then its files as big cards, <see cref="CanvasShape.Columns"/> to a row, sorted by <see cref="CanvasShape.Sort"/>.
    /// An area is set in by its level. A moved area (<see cref="CanvasOverride.Gx"/>) takes its files along; the areas below stay.</summary>
    private static (double[] X, double[] Y) PlaceGrid(IReadOnlyList<CanvasCard> cards, IReadOnlyDictionary<string, CanvasOverride> changes,
        double[] h, CanvasShape shape)
    {
        int n = cards.Count;
        var children = new List<int>[n];
        for (int i = 0; i < n; i++) children[i] = [];
        for (int i = 0; i < n; i++)
            if (cards[i].Parent >= 0) children[cards[i].Parent].Add(i);
        double[] x = new double[n], y = new double[n];
        double down = 0;
        (double X, double Y) Own(int i) => Change(changes, cards[i].Key, cards[i].Path) is { } c ? (c.Gx ?? 0, c.Gy ?? 0) : (0, 0);
        var todo = new Stack<int>();
        for (int t = n - 1; t >= 0; t--)
            if (cards[t].Parent < 0) todo.Push(t);
        while (todo.Count > 0)
        {
            int a = todo.Pop();
            var (ax, ay) = Own(a);
            double left = cards[a].Depth * GridIndent;
            x[a] = left + ax;
            y[a] = down + ay;
            down += CardH + GridGap;
            var files = children[a].Where(c => !cards[c].CanFold).ToList();
            files = shape.Sort switch
            {
                "date" => [.. files.OrderByDescending(c => cards[c].Modified).ThenBy(c => c)],
                "kind" => [.. files.OrderBy(c => Path.GetExtension(cards[c].Name), StringComparer.OrdinalIgnoreCase).ThenBy(c => c)],
                _ => files,
            };
            int cols = Math.Max(1, shape.Columns);
            for (int k = 0; k < files.Count; k++)
            {
                int c = files[k];
                var (cx, cy) = Own(c);
                x[c] = left + k % cols * (CardW + GridGap) + ax + cx;
                y[c] = down + k / cols * (BigH + GridGap) + ay + cy;
            }
            int rows = (files.Count + cols - 1) / cols;
            down += rows * (BigH + GridGap) + (rows > 0 ? AreaGap : AreaGap / 2);
            var folders = children[a].Where(c => cards[c].CanFold).ToList();
            for (int k = folders.Count - 1; k >= 0; k--) todo.Push(folders[k]);
        }
        return (x, y);
    }
}

/// <summary>VW1 (C6 A): what the user changed on a project's 畫布 (moved, folded or opened, taken off), with 100 steps of 復原 and
/// the view. Only the changes are kept; <see cref="Document"/> is what is saved (<c>dsp.canvas/2</c>, C7 A).
/// <para>VW2b (D13, D14 A): the topics and the references are kept here too, in the same steps of 復原. <see cref="Steps"/> counts
/// the steps done (復原 takes one away), so the page can tell whether a file change came after the last layout step (D12 A).</para></summary>
public sealed class CanvasChanges
{
    public const int MaxUndo = 100;

    private sealed record State(Dictionary<string, CanvasOverride> Now, List<CanvasTopic> Topics, List<CanvasReference> Refs);

    private Dictionary<string, CanvasOverride> _now = new(StringComparer.Ordinal);
    private List<CanvasTopic> _topics = [Inbox()];
    private List<CanvasReference> _refs = [];
    private readonly Stack<State> _undo = new(), _redo = new();

    public Guid Id { get; private set; } = Guid.NewGuid();
    public IReadOnlyDictionary<string, CanvasOverride> Now => _now;
    /// <summary>VW2b (D13 A): the topics, the 收集箱 first.</summary>
    public IReadOnlyList<CanvasTopic> Topics => _topics;
    /// <summary>VW2b (D14 A): the references.</summary>
    public IReadOnlyList<CanvasReference> Refs => _refs;
    public CanvasView View { get; set; } = new();
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    /// <summary>Changed since the last save.</summary>
    public bool Dirty { get; set; }
    /// <summary>How many steps are done now (a new step or 取消復原: one more; 復原: one less).</summary>
    public long Steps { get; private set; }
    /// <summary>How many new steps were ever made (not 復原 or 取消復原): a 取消復原 kept from before a new step is not current.</summary>
    public long Made { get; private set; }

    /// <summary>VW2b (D12 A): a file change was made: what was undone of the layout is not done again.</summary>
    public void ClearRedo()
    {
        _redo.Clear();
        Made++;
    }

    private static CanvasTopic Inbox() => new(CanvasArchive.InboxId, "", null, []);

    public static CanvasChanges From(CanvasDocument doc)
    {
        var c = new CanvasChanges { Id = doc.Id, View = doc.View ?? new CanvasView() };
        foreach (var o in doc.Overrides ?? []) c._now[o.Key] = Copy(o);
        var members = doc.Edges.Where(e => e.Kind == "topic").GroupBy(e => e.From).ToDictionary(g => g.Key, g => g.Select(e => e.To).ToList(), StringComparer.Ordinal);
        var topics = doc.Nodes.Where(n => n.Kind == "topic")
            .Select(n => new CanvasTopic(n.Id, n.Id == CanvasArchive.InboxId ? "" : n.Label!, n.Color, members.TryGetValue(n.Id, out var m) ? m : [])).ToList();
        c._topics = [topics.FirstOrDefault(t => t.Id == CanvasArchive.InboxId) ?? Inbox(), .. topics.Where(t => t.Id != CanvasArchive.InboxId)];
        c._refs = doc.Nodes.Where(n => n.Kind == "ref")
            .Select(n => new CanvasReference(n.Id, n.PathHint!, n.Folder == true, n.Size ?? -1, n.Modified, n.Volume, n.Index, n.Parent)).ToList();
        return c;
    }

    public CanvasDocument Document(string title)
    {
        var doc = new CanvasDocument
        {
            Format = CanvasArchive.FormatV2,
            Id = Id,
            Title = title.Length is > 0 and <= 200 ? title : "canvas",
            Overrides = _now.Values.Where(o => !Empty(o)).OrderBy(o => o.Key, StringComparer.Ordinal).Select(Copy).ToList(),
            View = new CanvasView { Zoom = View.Zoom, X = View.X, Y = View.Y, Lines = View.Lines, Mode = View.Mode, Sort = View.Sort, Map = View.Map },
        };
        int line = 0;
        foreach (var t in _topics)
        {
            if (t.Id == CanvasArchive.InboxId && t.Members.Count == 0 && t.Color is null) continue;          // an empty 收集箱 is not written (it is always there)
            doc.Nodes.Add(new CanvasNode { Id = t.Id, Kind = "topic", Label = t.Id == CanvasArchive.InboxId ? "inbox" : t.Name, Color = t.Color, W = 200, H = 40 });
            foreach (string m in t.Members.Distinct(StringComparer.Ordinal))
                doc.Edges.Add(new CanvasEdge { Id = "t" + (++line).ToString(System.Globalization.CultureInfo.InvariantCulture), From = t.Id, To = m, Arrow = "none", Kind = "topic" });
        }
        foreach (var r in _refs)
            doc.Nodes.Add(new CanvasNode
            {
                Id = r.Id, Kind = "ref", PathHint = r.Path, Size = r.Size, Modified = r.Modified, Volume = r.Volume, Index = r.Index,
                Folder = r.Folder ? true : null, Parent = r.Parent, W = 200, H = 40,
            });
        return doc;
    }

    private static CanvasOverride Copy(CanvasOverride o) =>
        new() { Key = o.Key, Dx = o.Dx, Dy = o.Dy, Open = o.Open, Hidden = o.Hidden, Card = o.Card, Gx = o.Gx, Gy = o.Gy };
    private static bool Empty(CanvasOverride o) => o.Dx is null or 0 && o.Dy is null or 0 && o.Open is null && o.Hidden is null
        && o.Card is null or false && o.Gx is null or 0 && o.Gy is null or 0;

    private State Snapshot() => new(_now.ToDictionary(k => k.Key, k => Copy(k.Value), StringComparer.Ordinal), [.. _topics], [.. _refs]);

    private void Restore(State s)
    {
        _now = s.Now;
        _topics = s.Topics;
        _refs = s.Refs;
    }

    private void Step(Action<Dictionary<string, CanvasOverride>> change)
    {
        _undo.Push(Snapshot());
        while (_undo.Count > MaxUndo)
        {
            var keep = _undo.Reverse().Skip(1).ToList();
            _undo.Clear();
            foreach (var s in keep) _undo.Push(s);
        }
        _redo.Clear();
        change(_now);
        foreach (var k in _now.Where(k => Empty(k.Value)).Select(k => k.Key).ToList()) _now.Remove(k);
        Dirty = true;
        Steps++;
        Made++;
    }

    private static CanvasOverride Of(Dictionary<string, CanvasOverride> d, string key) =>
        d.TryGetValue(key, out var o) ? o : d[key] = new CanvasOverride { Key = key };

    /// <summary>Moves cards (and what is under them) by board units: one step. <paramref name="grid"/>: in 縮略圖 (VW2a D4 A, kept
    /// apart from the tree).</summary>
    public void Move(IReadOnlyCollection<string> keys, double dx, double dy, bool grid = false)
    {
        if (keys.Count == 0 || dx == 0 && dy == 0) return;
        Step(d =>
        {
            foreach (string k in keys)
            {
                var o = Of(d, k);
                if (grid)
                {
                    o.Gx = Math.Round((o.Gx ?? 0) + dx, 1);
                    o.Gy = Math.Round((o.Gy ?? 0) + dy, 1);
                }
                else
                {
                    o.Dx = Math.Round((o.Dx ?? 0) + dx, 1);
                    o.Dy = Math.Round((o.Dy ?? 0) + dy, 1);
                }
            }
        });
    }

    /// <summary>VW2a (D2 A): 顯示成卡片 on (true) or off for some cards: one step.</summary>
    public void SetCard(IReadOnlyCollection<string> keys, bool on)
    {
        if (keys.Count == 0 || keys.All(k => (_now.TryGetValue(k, out var o) && o.Card == true) == on)) return;
        Step(d =>
        {
            foreach (string k in keys) Of(d, k).Card = on ? true : null;
        });
    }

    /// <summary>Folds (false) or opens (true) one or more cards: one step.</summary>
    public void SetOpen(IReadOnlyDictionary<string, bool> open)
    {
        if (open.Count == 0) return;
        Step(d =>
        {
            foreach (var (k, v) in open) Of(d, k).Open = v;
        });
    }

    /// <summary>A card that is gone, taken off the canvas: one step. No file is touched.</summary>
    public void Hide(string key) => Step(d => Of(d, key).Hidden = true);

    /// <summary>重新排列: the cards go back to where they were worked out to be: one step.</summary>
    public void Rearrange(IReadOnlyCollection<string> keys, bool grid = false)
    {
        bool Moved(CanvasOverride o) => grid ? o.Gx is { } a && a != 0 || o.Gy is { } b && b != 0 : o.Dx is { } x && x != 0 || o.Dy is { } y && y != 0;
        if (!keys.Any(k => _now.TryGetValue(k, out var o) && Moved(o))) return;
        Step(d =>
        {
            foreach (string k in keys)
                if (d.TryGetValue(k, out var o))
                {
                    if (grid) { o.Gx = null; o.Gy = null; }
                    else { o.Dx = null; o.Dy = null; }
                }
        });
    }

    /// <summary>A file got its ID, or (VW2b) a file without one was renamed or moved on the canvas: what was changed about it, and
    /// the topics it is in, follow it to its new key (not a step).</summary>
    public void Rename(IReadOnlyDictionary<string, string> fromTo)
    {
        foreach (var (from, to) in fromTo)
        {
            if (_now.Remove(from, out var o) && !_now.ContainsKey(to))
            {
                o.Key = to;
                _now[to] = o;
                Dirty = true;
            }
            for (int i = 0; i < _topics.Count; i++)
                if (_topics[i].Members.Contains(from))
                {
                    _topics[i] = _topics[i] with { Members = [.. _topics[i].Members.Select(m => m == from ? to : m).Distinct(StringComparer.Ordinal)] };
                    Dirty = true;
                }
        }
    }

    // ------------------------------------------------------------------ VW2b (D13 A): topics

    public CanvasTopic? Topic(string id) => _topics.FirstOrDefault(t => t.Id == id);

    /// <summary>The topics a card is in (停在卡片上：也在…).</summary>
    public IEnumerable<CanvasTopic> TopicsOf(string key) => _topics.Where(t => t.Members.Contains(key));

    /// <summary>新主題: one step; its ID.</summary>
    public string? AddTopic(string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 200 || _topics.Count >= CanvasArchive.MaxTopics) return null;
        string id = Guid.NewGuid().ToString("N");
        Step(_ => _topics = [.. _topics, new CanvasTopic(id, name, null, [])]);
        return id;
    }

    /// <summary>改名 or 改顏色 of a topic (not the 收集箱's name): one step.</summary>
    public bool EditTopic(string id, string? name = null, string? color = null, bool clearColor = false)
    {
        if (Topic(id) is not { } t) return false;
        string newName = name?.Trim() ?? t.Name;
        string? newColor = clearColor ? null : color ?? t.Color;
        if (id == CanvasArchive.InboxId && name is not null || newName.Length is 0 or > 200) return false;
        if (newName == t.Name && newColor == t.Color) return false;
        Step(_ => _topics = [.. _topics.Select(x => x.Id == id ? x with { Name = newName, Color = newColor } : x)]);
        return true;
    }

    /// <summary>刪掉主題 (never the 收集箱): one step. No file is touched.</summary>
    public bool RemoveTopic(string id)
    {
        if (id == CanvasArchive.InboxId || Topic(id) is null) return false;
        Step(d =>
        {
            _topics = [.. _topics.Where(t => t.Id != id)];
            d.Remove("topic:" + id);
        });
        return true;
    }

    /// <summary>加到主題: the cards' keys (not topics) are put in it, once each: one step. How many were added.</summary>
    public int AddToTopic(string id, IEnumerable<string> keys)
    {
        if (Topic(id) is not { } t) return 0;
        var add = keys.Where(k => k is not ("project" or "topics" or "inbox") && !k.StartsWith("topic:", StringComparison.Ordinal) && !t.Members.Contains(k))
            .Distinct(StringComparer.Ordinal).ToList();
        if (add.Count == 0) return 0;
        Step(_ => _topics = [.. _topics.Select(x => x.Id == id ? x with { Members = [.. x.Members, .. add] } : x)]);
        return add.Count;
    }

    /// <summary>從主題拿掉: one step. No file is touched.</summary>
    public bool RemoveFromTopic(string id, string key)
    {
        if (Topic(id) is not { } t || !t.Members.Contains(key)) return false;
        Step(_ => _topics = [.. _topics.Select(x => x.Id == id ? x with { Members = [.. x.Members.Where(m => m != key)] } : x)]);
        return true;
    }

    // ------------------------------------------------------------------ VW2b (D14 A): references

    public CanvasReference? Ref(string id) => _refs.FirstOrDefault(r => r.Id == id);

    /// <summary>引用別處的檔案／資料夾: one step (those already referenced are not added again). What was added.</summary>
    public IReadOnlyList<CanvasReference> AddRefs(IEnumerable<CanvasReference> refs)
    {
        var have = _refs.Select(r => ProjectCanvas.NormalPath(r.Path)).ToHashSet(StringComparer.Ordinal);
        var add = refs.Where(r => have.Add(ProjectCanvas.NormalPath(r.Path))).ToList();
        if (add.Count == 0 || _refs.Count + add.Count > CanvasArchive.MaxNodes - CanvasArchive.MaxTopics) return [];
        Step(_ => _refs = [.. _refs, .. add]);
        return add;
    }

    /// <summary>從畫布拿掉 a reference (the original is not touched), and from the topics it was in: one step.</summary>
    public bool RemoveRef(string id)
    {
        if (Ref(id) is not { } r) return false;
        Step(d =>
        {
            _refs = [.. _refs.Where(x => x.Id != id)];
            _topics = [.. _topics.Select(t => t.Members.Contains(r.Key) ? t with { Members = [.. t.Members.Where(m => m != r.Key)] } : t)];
            d.Remove(r.Key);
        });
        return true;
    }

    /// <summary>A reference changed: 知道了 (its new size and time, not a step), or found again after 改名／搬移 or 重新指定
    /// (<paramref name="step"/>: one step, so it can be turned back).</summary>
    public void UpdateRef(CanvasReference changed, bool step)
    {
        if (Ref(changed.Id) is null) return;
        if (step) Step(_ => _refs = [.. _refs.Select(r => r.Id == changed.Id ? changed : r)]);
        else
        {
            _refs = [.. _refs.Select(r => r.Id == changed.Id ? changed : r)];
            Dirty = true;
        }
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        _redo.Push(Snapshot());
        Restore(_undo.Pop());
        Dirty = true;
        Steps--;
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        _undo.Push(Snapshot());
        Restore(_redo.Pop());
        Dirty = true;
        Steps++;
        return true;
    }
}
