namespace DuplexScanPDF.Notes.Links;

/// <summary>Positions of the graph's nodes, in the same order as <see cref="GraphLayout.Nodes"/>.</summary>
public sealed record GraphPositions(IReadOnlyList<Guid> Ids, double[] X, double[] Y, int Iteration, bool Final);

/// <summary>NC N4: force-directed layout (Fruchterman–Reingold style) for the relationship graph.
/// Same notes and links → same picture: nodes are ordered by ID and start from a fixed-seed spiral, and the
/// arithmetic is single-threaded. From <see cref="BarnesHutFrom"/> nodes on, repulsion uses a Barnes–Hut
/// quadtree (θ = 0.8) instead of all pairs. Runs on the caller's (background) thread, can be cancelled, and
/// reports intermediate positions so the screen can show the picture settling. Read only; nothing is saved.</summary>
public sealed class GraphLayout
{
    public const int BarnesHutFrom = 500;
    public const int DefaultIterations = 300;
    public const int Seed = 20261111;
    private const double Theta = 0.8;

    private readonly int[] _from, _to;
    public IReadOnlyList<Guid> Nodes { get; }

    public GraphLayout(IEnumerable<Guid> nodes, IEnumerable<(Guid From, Guid To)> edges)
    {
        var ordered = nodes.Distinct().OrderBy(g => g).ToList();
        Nodes = ordered;
        var index = new Dictionary<Guid, int>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++) index[ordered[i]] = i;
        var pairs = new HashSet<(int, int)>();
        foreach (var (f, t) in edges)
        {
            if (!index.TryGetValue(f, out int a) || !index.TryGetValue(t, out int b) || a == b) continue;
            pairs.Add(a < b ? (a, b) : (b, a));   // undirected for layout; one spring per pair
        }
        var list = pairs.OrderBy(p => p.Item1).ThenBy(p => p.Item2).ToList();
        _from = list.Select(p => p.Item1).ToArray();
        _to = list.Select(p => p.Item2).ToArray();
    }

    public int EdgeCount => _from.Length;

    /// <summary>Lays the nodes out. <paramref name="progress"/> gets a copy every <paramref name="reportEvery"/>
    /// iterations and once at the end (Final = true). Throws OperationCanceledException when cancelled.</summary>
    public GraphPositions Run(CancellationToken cancel = default, Action<GraphPositions>? progress = null,
                              int iterations = DefaultIterations, int reportEvery = 15)
    {
        int n = Nodes.Count;
        var x = new double[n];
        var y = new double[n];
        if (n == 0) return new GraphPositions(Nodes, x, y, 0, true);
        // ideal distance between nodes; the area grows with the node count so density stays the same
        const double k = 60;
        double radius = k * Math.Sqrt(n) / 2;
        var rnd = new Random(Seed);
        for (int i = 0; i < n; i++)
        {
            double a = i * 2.399963229728653;          // golden angle spiral, then a small fixed-seed jitter
            double r = radius * Math.Sqrt((i + 0.5) / n);
            x[i] = r * Math.Cos(a) + (rnd.NextDouble() - 0.5);
            y[i] = r * Math.Sin(a) + (rnd.NextDouble() - 0.5);
        }
        var dx = new double[n];
        var dy = new double[n];
        double temperature = radius / 4;
        double cooling = Math.Pow(1.0 / 200, 1.0 / Math.Max(1, iterations));   // ends at 1/200 of the start
        bool barnesHut = n >= BarnesHutFrom;
        var tree = barnesHut ? new QuadTree(n) : null;
        for (int it = 1; it <= iterations; it++)
        {
            cancel.ThrowIfCancellationRequested();
            Array.Clear(dx);
            Array.Clear(dy);
            if (tree is not null)
            {
                tree.Build(x, y);
                for (int i = 0; i < n; i++) tree.Repel(i, x[i], y[i], k * k, Theta, ref dx[i], ref dy[i]);
            }
            else
            {
                for (int i = 0; i < n; i++)
                    for (int j = i + 1; j < n; j++)
                    {
                        double ex = x[i] - x[j], ey = y[i] - y[j];
                        double d2 = Math.Max(ex * ex + ey * ey, 0.01);
                        double f = k * k / d2;                     // = k²/d along the unit vector
                        dx[i] += ex * f; dy[i] += ey * f;
                        dx[j] -= ex * f; dy[j] -= ey * f;
                    }
            }
            for (int e = 0; e < _from.Length; e++)
            {
                int a = _from[e], b = _to[e];
                double ex = x[a] - x[b], ey = y[a] - y[b];
                double d = Math.Max(Math.Sqrt(ex * ex + ey * ey), 0.1);
                double f = d / k;                                  // = d²/k along the unit vector
                dx[a] -= ex * f; dy[a] -= ey * f;
                dx[b] += ex * f; dy[b] += ey * f;
            }
            for (int i = 0; i < n; i++)
            {
                dx[i] -= x[i] * 0.02;                              // weak pull to the middle keeps islands near
                dy[i] -= y[i] * 0.02;
                double len = Math.Sqrt(dx[i] * dx[i] + dy[i] * dy[i]);
                if (len < 1e-9) continue;
                double step = Math.Min(len, temperature);
                x[i] += dx[i] / len * step;
                y[i] += dy[i] / len * step;
            }
            temperature *= cooling;
            if (progress is not null && it % reportEvery == 0 && it < iterations)
            {
                double[] px = (double[])x.Clone(), py = (double[])y.Clone();
                Pack(px, py, k);
                progress(new GraphPositions(Nodes, px, py, it, false));
            }
        }
        Pack(x, y, k);
        var done = new GraphPositions(Nodes, x, y, iterations, true);
        progress?.Invoke(done);
        return done;
    }

    /// <summary>Groups of notes linked to each other (and lone notes) are laid side by side in rows, largest
    /// first, so one far-away lone note does not shrink the rest of the picture. Deterministic.</summary>
    private void Pack(double[] x, double[] y, double k)
    {
        int n = x.Length;
        if (n == 0) return;
        var parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;
        int Find(int a) { while (parent[a] != a) a = parent[a] = parent[parent[a]]; return a; }
        for (int e = 0; e < _from.Length; e++)
        {
            int a = Find(_from[e]), b = Find(_to[e]);
            if (a != b) parent[Math.Max(a, b)] = Math.Min(a, b);
        }
        var groups = new Dictionary<int, List<int>>();
        for (int i = 0; i < n; i++)
        {
            int r = Find(i);
            if (!groups.TryGetValue(r, out var l)) groups[r] = l = [];
            l.Add(i);
        }
        if (groups.Count == 1) return;
        var boxes = groups.Values
            .Select(g => (Members: g, MinX: g.Min(i => x[i]), MinY: g.Min(i => y[i]), MaxX: g.Max(i => x[i]), MaxY: g.Max(i => y[i])))
            .OrderByDescending(b => b.Members.Count).ThenBy(b => b.Members[0]).ToList();
        double gap = k;
        double area = boxes.Sum(b => (b.MaxX - b.MinX + gap) * (b.MaxY - b.MinY + gap));
        double rowWidth = Math.Max(Math.Sqrt(area) * 1.3, boxes[0].MaxX - boxes[0].MinX + gap);
        double cx = 0, cy = 0, rowHeight = 0;
        foreach (var b in boxes)
        {
            double w = b.MaxX - b.MinX + gap, h = b.MaxY - b.MinY + gap;
            if (cx > 0 && cx + w > rowWidth) { cx = 0; cy += rowHeight; rowHeight = 0; }
            foreach (int i in b.Members) { x[i] = x[i] - b.MinX + cx; y[i] = y[i] - b.MinY + cy; }
            cx += w;
            rowHeight = Math.Max(rowHeight, h);
        }
    }

    /// <summary>Barnes–Hut quadtree over arrays (no per-node allocation after the first build).</summary>
    private sealed class QuadTree(int capacity)
    {
        // cell arrays; children[c*4 + q] = child cell or -1; body = node index for a leaf with one body, else -1
        private double[] _cx = new double[capacity * 4 + 4], _cy = new double[capacity * 4 + 4], _half = new double[capacity * 4 + 4];
        private double[] _mx = new double[capacity * 4 + 4], _my = new double[capacity * 4 + 4], _mass = new double[capacity * 4 + 4];
        private int[] _children = new int[(capacity * 4 + 4) * 4], _body = new int[capacity * 4 + 4];
        private int _count;
        private double[] _x = [], _y = [];

        public void Build(double[] x, double[] y)
        {
            _x = x; _y = y;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            for (int i = 0; i < x.Length; i++)
            {
                minX = Math.Min(minX, x[i]); maxX = Math.Max(maxX, x[i]);
                minY = Math.Min(minY, y[i]); maxY = Math.Max(maxY, y[i]);
            }
            _count = 0;
            int root = NewCell((minX + maxX) / 2, (minY + maxY) / 2, Math.Max(maxX - minX, maxY - minY) / 2 + 1);
            for (int i = 0; i < x.Length; i++) Insert(root, i, 0);
            Summarize(root);
        }

        private int NewCell(double cx, double cy, double half)
        {
            if (_count == _body.Length) Grow();
            int c = _count++;
            _cx[c] = cx; _cy[c] = cy; _half[c] = half;
            _mx[c] = _my[c] = _mass[c] = 0;
            _body[c] = -1;
            for (int q = 0; q < 4; q++) _children[c * 4 + q] = -1;
            return c;
        }

        private void Grow()
        {
            int size = _body.Length * 2;
            Array.Resize(ref _cx, size); Array.Resize(ref _cy, size); Array.Resize(ref _half, size);
            Array.Resize(ref _mx, size); Array.Resize(ref _my, size); Array.Resize(ref _mass, size);
            Array.Resize(ref _body, size); Array.Resize(ref _children, size * 4);
        }

        private bool IsLeaf(int c) => _children[c * 4] < 0 && _children[c * 4 + 1] < 0 && _children[c * 4 + 2] < 0 && _children[c * 4 + 3] < 0;

        private void Insert(int c, int i, int depth)
        {
            while (true)
            {
                if (IsLeaf(c))
                {
                    if (_body[c] < 0 && _mass[c] == 0) { _body[c] = i; _mass[c] = 1; return; }
                    if (depth > 40)                       // same spot: keep them together in this leaf
                    {
                        _mass[c] += 1; return;
                    }
                    int old = _body[c];
                    _body[c] = -1; _mass[c] = 0;
                    if (old >= 0) Place(c, old, depth);
                }
                int q = Quadrant(c, _x[i], _y[i]);
                int child = _children[c * 4 + q];
                if (child < 0)
                {
                    child = Child(c, q);
                    _body[child] = i; _mass[child] = 1;
                    return;
                }
                c = child; depth++;
            }
        }

        private void Place(int c, int i, int depth)
        {
            int q = Quadrant(c, _x[i], _y[i]);
            int child = _children[c * 4 + q] >= 0 ? _children[c * 4 + q] : Child(c, q);
            Insert(child, i, depth + 1);
        }

        private int Child(int c, int q)
        {
            double h = _half[c] / 2;
            int child = NewCell(_cx[c] + ((q & 1) == 0 ? -h : h), _cy[c] + ((q & 2) == 0 ? -h : h), h);
            _children[c * 4 + q] = child;
            return child;
        }

        private int Quadrant(int c, double px, double py) => (px >= _cx[c] ? 1 : 0) | (py >= _cy[c] ? 2 : 0);

        private void Summarize(int c)
        {
            if (IsLeaf(c))
            {
                if (_body[c] >= 0) { _mx[c] = _x[_body[c]]; _my[c] = _y[_body[c]]; }
                return;
            }
            double m = 0, sx = 0, sy = 0;
            for (int q = 0; q < 4; q++)
            {
                int ch = _children[c * 4 + q];
                if (ch < 0) continue;
                Summarize(ch);
                m += _mass[ch]; sx += _mx[ch] * _mass[ch]; sy += _my[ch] * _mass[ch];
            }
            _mass[c] = m;
            if (m > 0) { _mx[c] = sx / m; _my[c] = sy / m; }
        }

        public void Repel(int self, double px, double py, double k2, double theta, ref double fx, ref double fy)
        {
            Span<int> stack = stackalloc int[512];
            int top = 0;
            stack[top++] = 0;
            while (top > 0)
            {
                int c = stack[--top];
                if (_mass[c] == 0) continue;
                bool leaf = IsLeaf(c);
                if (leaf && _body[c] == self && _mass[c] == 1) continue;
                double ex = px - _mx[c], ey = py - _my[c];
                double d2 = ex * ex + ey * ey;
                double size = _half[c] * 2;
                if (leaf || size * size < theta * theta * d2)
                {
                    double m = leaf && _body[c] == self ? _mass[c] - 1 : _mass[c];
                    if (m <= 0) continue;
                    d2 = Math.Max(d2, 0.01);
                    double f = k2 * m / d2;
                    fx += ex * f; fy += ey * f;
                    continue;
                }
                for (int q = 0; q < 4; q++)
                {
                    int ch = _children[c * 4 + q];
                    if (ch >= 0 && top < stack.Length) stack[top++] = ch;
                }
            }
        }
    }
}
