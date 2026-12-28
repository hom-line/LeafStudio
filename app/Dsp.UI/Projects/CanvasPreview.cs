namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>One thing on the 專案畫布 preview: "project", "root" (a project folder), "folder", "file", "notes" (the group
/// of the project's notes) or "note". <see cref="More"/>: a folder whose contents are not drawn (還有 N 個).</summary>
public sealed record CanvasPreviewItem(Guid Id, string Kind, string Name, string? Path, Guid? Note, int Parent, int Depth, int More = 0)
{
    public bool IsFolder => Kind is "root" or "folder";
}

/// <summary>What the preview draws: the items, where they are, and the lines from each item to the one it is in.
/// <see cref="Focus"/>: the folder drawn alone (null: the whole project).</summary>
public sealed record CanvasPreviewTree(IReadOnlyList<CanvasPreviewItem> Items, double[] X, double[] Y, (int From, int To)[] Edges, string? Focus, bool Cut)
{
    public int NotDrawn => Items.Sum(i => i.More);
}

/// <summary>Spec _handoff/CANVAS_PREVIEW_SPEC_zh_TW.md (P1-P5 A): the 專案畫布 preview of V1.0.0. Read only: it lists the
/// project's folders and reads its notes' titles; it writes nothing and saves nothing.
/// <para>P3 A: at most <see cref="MaxItems"/> items, added one level at a time from the top; the folders whose contents do
/// not fit say how many are left (<see cref="CanvasPreviewItem.More"/>). Hidden and system files are left out (as in
/// the 檔案總管); links are listed, not followed.</para>
/// <para>P2 A: a tree from the top down, the same each time: an item's subfolders side by side under it, its files in a
/// grid of <see cref="GridColumns"/> next to them, so that no two blocks overlap.</para></summary>
public static class CanvasPreview
{
    public const int MaxItems = 2000;
    public const int GridColumns = 6;
    public const double Unit = 120, Level = 150, Row = 60;

    private static readonly EnumerationOptions Listing = new()
    {
        IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    /// <summary>The tree of a project (<paramref name="focus"/> null) or of one folder. Call off the UI thread.</summary>
    public static CanvasPreviewTree Build(string project, IReadOnlyList<string> roots, IReadOnlyList<(Guid Id, string Title)> notes, string? focus,
        string notesLabel, CancellationToken cancel = default, int max = MaxItems)
    {
        var items = new List<CanvasPreviewItem>();
        var folders = new Queue<int>();
        int Add(string kind, string name, string? path, Guid? note, int parent)
        {
            items.Add(new CanvasPreviewItem(Guid.NewGuid(), kind, name, path, note, parent, parent < 0 ? 0 : items[parent].Depth + 1));
            return items.Count - 1;
        }

        if (focus is not null)
            folders.Enqueue(Add("folder", Path.GetFileName(focus.TrimEnd('\\')) is { Length: > 0 } n ? n : focus, focus, null, -1));
        else
        {
            int top = Add("project", project, null, null, -1);
            foreach (var r in roots.Take(max - 1))
                folders.Enqueue(Add("root", Path.GetFileName(r.TrimEnd('\\')) is { Length: > 0 } n ? n : r, r, null, top));
            if (notes.Count > 0 && items.Count < max)
            {
                int group = Add("notes", notesLabel, null, null, top);
                int room = max - items.Count;
                foreach (var (id, title) in notes.Take(room)) Add("note", title, null, id, group);
                if (notes.Count > room) items[group] = items[group] with { More = notes.Count - room };
            }
        }

        bool cut = items.Any(i => i.More > 0);
        while (folders.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            int at = folders.Dequeue();
            var inside = List(items[at].Path!);
            if (cut || items.Count + inside.Count > max)
            {
                cut = true;
                if (inside.Count > 0) items[at] = items[at] with { More = inside.Count };
                continue;
            }
            foreach (var info in inside)
            {
                bool folder = (info.Attributes & FileAttributes.Directory) != 0;
                int i = Add(folder ? "folder" : "file", info.Name, info.FullName, null, at);
                if (folder && (info.Attributes & FileAttributes.ReparsePoint) == 0) folders.Enqueue(i);
            }
        }

        var (x, y) = Place(items);
        var edges = items.Select((item, i) => (item.Parent, i)).Where(e => e.Parent >= 0).Select(e => (e.Parent, e.i)).ToArray();
        return new CanvasPreviewTree(items, x, y, edges, focus, cut);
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

    /// <summary>P2 A: where each item goes. Each item is a block: the children that have children of their own side by side
    /// (each its own block), the others in a grid next to them. A block is as wide as its parts; the item sits over the
    /// middle of its block.</summary>
    private static (double[] X, double[] Y) Place(List<CanvasPreviewItem> items)
    {
        int n = items.Count;
        var children = new List<int>[n];
        for (int i = 0; i < n; i++) children[i] = [];
        for (int i = 0; i < n; i++)
            if (items[i].Parent >= 0) children[items[i].Parent].Add(i);
        double[] x = new double[n], y = new double[n];
        var width = new double[n];

        // widths, deepest first (children always come after their parent in the list)
        for (int i = n - 1; i >= 0; i--)
        {
            var (branches, leaves) = Split(children[i], children);
            double w = branches.Sum(b => width[b]) + Math.Min(leaves.Count, GridColumns);
            width[i] = Math.Max(1, w);
        }

        foreach (int top in Enumerable.Range(0, n).Where(i => items[i].Parent < 0))
        {
            double left = 0;
            var todo = new Stack<(int Item, double Left, double Top)>();
            todo.Push((top, left, 0));
            while (todo.Count > 0)
            {
                var (i, l, t) = todo.Pop();
                x[i] = (l + width[i] / 2) * Unit;
                y[i] = t;
                var (branches, leaves) = Split(children[i], children);
                double at = l;
                foreach (int b in branches)
                {
                    todo.Push((b, at, t + Level));
                    at += width[b];
                }
                for (int k = 0; k < leaves.Count; k++)
                {
                    int leaf = leaves[k];
                    x[leaf] = (at + k % GridColumns + 0.5) * Unit;
                    y[leaf] = t + Level + k / GridColumns * Row;
                }
            }
        }
        return (x, y);
    }

    private static (List<int> Branches, List<int> Leaves) Split(List<int> kids, List<int>[] children)
    {
        var branches = kids.Where(k => children[k].Count > 0).ToList();
        var leaves = kids.Where(k => children[k].Count == 0).ToList();
        return (branches, leaves);
    }
}
