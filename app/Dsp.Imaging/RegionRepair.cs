namespace DuplexScanPDF.Imaging;

public readonly record struct RepairRect(int X, int Y, int Width, int Height);
public enum RepairOutcome { Applied, NoChange, TooSmall, OverLimit, TooFewSamples, QualityRejected, Cancelled }
public sealed record RepairPatch(int X, int Y, int Width, int Height, byte[] Rgba, byte[] Mask);
public sealed record RepairResult(RepairOutcome Outcome, IReadOnlyList<RepairPatch> Patches);

public static class RegionRepair
{
    public const int MaxRects = 8;
    public const long MaxPixels = 1_000_000;
    public const double MaxFraction = 0.20;
    public const int MinSide = 3;
    private const int Band = 8;

    public static RepairRect Normalize(RepairRect rect, int width, int height)
    {
        long x2 = (long)rect.X + rect.Width, y2 = (long)rect.Y + rect.Height;
        int x = (int)Math.Clamp(Math.Min(rect.X, x2), 0, width);
        int y = (int)Math.Clamp(Math.Min(rect.Y, y2), 0, height);
        return new(x, y, (int)Math.Clamp(Math.Max(rect.X, x2), 0, width) - x,
                         (int)Math.Clamp(Math.Max(rect.Y, y2), 0, height) - y);
    }

    public static bool Fits(long pixels, RgbaImage image) =>
        pixels >= 0 && pixels <= PixelLimit(image);

    private static long PixelLimit(RgbaImage image) => Math.Min(MaxPixels, (long)image.Width * image.Height / 5);

    /// <summary>Upper bound for the solver's managed allocations, using normalized boxes and their geometric union.</summary>
    public static long EstimateWorkingBytes(int rectCount, int maxWidth, long unionArea)
    {
        const int header = 64; // Covers array, list and small object headers on the supported runtime.
        int edges = 2 * rectCount;
        int gridCells = (edges - 1) * (edges - 1);
        long activeCells = Math.Min(gridCells, unionArea);
        long grid = 8 * header + 16L * rectCount + 2L * edges * sizeof(int)
            + gridCells * (2L + 2 * sizeof(int)) // active, visited and the shared (x, y) queue
            + rectCount * (2L * header + sizeof(long)) + activeCells * 8 * sizeof(int); // lists and inline Cells
        long patches = 2L * header + activeCells * (3 * header + sizeof(long)) + 5 * unionArea;
        long samples = 2L * header + 2L * maxWidth * 32; // nullable RGB/position samples
        // Per component: four RGB histograms, four fallback samples, a hash set growing to 17
        // entries (capacities 3, 7, 17), and the per-side callbacks with their captured state.
        long perComponent = 4L * (header + 3 * 256 * sizeof(int)) + header + 4 * 32
            + 7L * header + (3 + 7 + 17) * (4L * sizeof(int)) + 16L * header;
        return grid + patches + samples + rectCount * perComponent + 4L * header;
    }

    public static RepairResult Repair(RgbaImage image, IReadOnlyList<RepairRect> rects, Func<int, int, bool>? blocked,
        bool binary, CancellationToken cancel) => Repair(image, rects, blocked, binary, cancel, null);

    /// <summary>The optional comparison checks the candidate against the current composite instead of its light base.</summary>
    public static RepairResult Repair(RgbaImage image, IReadOnlyList<RepairRect> rects, Func<int, int, bool>? blocked,
        bool binary, CancellationToken cancel, Func<RepairPatch, bool>? differs)
    {
        try
        {
            cancel.ThrowIfCancellationRequested();
            if (rects.Count > MaxRects) return Rejected(RepairOutcome.OverLimit);
            var boxes = new RepairRect[rects.Count];
            int count = 0;
            foreach (var rect in rects)
            {
                var box = Normalize(rect, image.Width, image.Height);
                if (box.Width >= MinSide && box.Height >= MinSide) boxes[count++] = box;
            }
            if (count == 0) return Rejected(RepairOutcome.TooSmall);
            var grid = new MaskGrid(boxes.AsSpan(0, count));
            if (!grid.Fits(image, cancel)) return Rejected(RepairOutcome.OverLimit);
            var repair = new Solver(image, grid, blocked, binary, cancel);
            repair.Prepare();
            var patches = new List<RepairPatch>(grid.CellCount);
            bool changed = false;
            foreach (var component in grid.Components)
            {
                var outcome = repair.Make(component, patches, ref changed, differs);
                if (outcome != RepairOutcome.Applied) return Rejected(outcome);
            }
            cancel.ThrowIfCancellationRequested();
            return changed ? new(RepairOutcome.Applied, patches) : Rejected(RepairOutcome.NoChange);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return Rejected(RepairOutcome.Cancelled);
        }
    }

    private static RepairResult Rejected(RepairOutcome outcome) => new(outcome, []);

    // Rectangle edges partition the union into disjoint cells. This bounds storage by the union
    // even for an L shape or small boxes at opposite ends of a very large image.
    private sealed class MaskGrid
    {
        private readonly int[] _xs, _ys;
        private readonly int _columns, _rows;
        private readonly bool[] _on;
        private readonly long _area;
        public int WidestCell { get; }
        public int CellCount { get; }
        public List<Cell[]> Components { get; }

        public MaskGrid(ReadOnlySpan<RepairRect> boxes)
        {
            Span<int> xs = stackalloc int[boxes.Length * 2];
            Span<int> ys = stackalloc int[boxes.Length * 2];
            for (int i = 0; i < boxes.Length; i++)
            {
                var b = boxes[i];
                xs[i * 2] = b.X;
                xs[i * 2 + 1] = b.X + b.Width;
                ys[i * 2] = b.Y;
                ys[i * 2 + 1] = b.Y + b.Height;
            }
            _xs = UniqueEdges(xs);
            _ys = UniqueEdges(ys);
            _columns = _xs.Length - 1;
            _rows = _ys.Length - 1;
            _on = new bool[_columns * _rows];
            foreach (var b in boxes)
            {
                int right = Array.BinarySearch(_xs, b.X + b.Width);
                int bottom = Array.BinarySearch(_ys, b.Y + b.Height);
                for (int y = Array.BinarySearch(_ys, b.Y); y < bottom; y++)
                    for (int x = Array.BinarySearch(_xs, b.X); x < right; x++)
                        _on[y * _columns + x] = true;
            }

            var seen = new bool[_on.Length];
            var queue = new (int X, int Y)[_on.Length];
            Components = new(boxes.Length);
            for (int y = 0; y < _rows; y++)
            for (int x = 0; x < _columns; x++)
            {
                int count = 0;
                if (!Visit(x, y)) continue;
                for (int head = 0; head < count; head++)
                {
                    var (cx, cy) = queue[head];
                    Visit(cx - 1, cy); Visit(cx + 1, cy);
                    Visit(cx, cy - 1); Visit(cx, cy + 1);
                }
                var group = new Cell[count];
                for (int i = 0; i < count; i++)
                {
                    var p = queue[i];
                    int l = p.X, r = p.X, t = p.Y, b = p.Y;
                    while (On(l - 1, p.Y)) l--;
                    while (On(r + 1, p.Y)) r++;
                    while (On(p.X, t - 1)) t--;
                    while (On(p.X, b + 1)) b++;
                    var cell = new Cell(_xs[p.X], _ys[p.Y], _xs[p.X + 1], _ys[p.Y + 1],
                        _xs[l] - 1, _xs[r + 1], _ys[t] - 1, _ys[b + 1]);
                    group[i] = cell;
                    _area += (long)cell.Width * cell.Height;
                    WidestCell = Math.Max(WidestCell, cell.Width);
                }
                CellCount += count;
                Components.Add(group);

                bool Visit(int cx, int cy)
                {
                    if (!On(cx, cy)) return false;
                    int index = cy * _columns + cx;
                    if (seen[index]) return false;
                    seen[index] = true;
                    queue[count++] = (cx, cy);
                    return true;
                }
            }
        }

        public bool Fits(RgbaImage image, CancellationToken cancel)
        {
            long remaining = PixelLimit(image);
            if (_area <= remaining) return true;
            foreach (var group in Components)
            foreach (var cell in group)
            for (int y = cell.Y; y < cell.Bottom; y++)
            {
                cancel.ThrowIfCancellationRequested();
                int start = (y * image.Width + cell.X) * 4 + 3;
                for (int i = start, end = start + cell.Width * 4; i < end; i += 4)
                    if (image.Data[i] != 0 && --remaining < 0) return false;
            }
            return true;
        }

        private static int[] UniqueEdges(Span<int> edges)
        {
            edges.Sort();
            int count = 1;
            for (int i = 1; i < edges.Length; i++)
                if (edges[i] != edges[count - 1]) edges[count++] = edges[i];
            return edges[..count].ToArray();
        }

        private bool On(int x, int y) => (uint)x < _columns && (uint)y < _rows && _on[y * _columns + x];

        public bool Contains(int x, int y) => On(Index(_xs, x), Index(_ys, y));

        private static int Index(int[] edges, int v)
        {
            int i = Array.BinarySearch(edges, v);
            return i >= 0 ? i : ~i - 1;
        }
    }

    private readonly record struct Cell(int X, int Y, int Right, int Bottom, int LeftSample, int RightSample,
        int TopSample, int BottomSample)
    {
        public int Width => Right - X;
        public int Height => Bottom - Y;
    }

    private readonly record struct Rgb(float R, float G, float B)
    {
        public float Distance(Rgb other) =>
            Math.Max(Math.Abs(R - other.R), Math.Max(Math.Abs(G - other.G), Math.Abs(B - other.B)));
    }

    private readonly record struct Sample(Rgb Color, double Position);

    private sealed class Solver(RgbaImage image, MaskGrid grid, Func<int, int, bool>? blocked, bool binary, CancellationToken cancel)
    {
        private readonly record struct Direction(int Dx, int Dy);
        private static readonly Direction[] Directions = [new(-1, 0), new(1, 0), new(0, -1), new(0, 1)];
        private Sample?[] _top = [], _bottom = [];

        public void Prepare() => (_top, _bottom) = (new Sample?[grid.WidestCell], new Sample?[grid.WidestCell]);

        public RepairOutcome Make(Cell[] component, List<RepairPatch> patches, ref bool changed,
            Func<RepairPatch, bool>? differs)
        {
            var fallback = new Sample?[4];
            var distinct = new HashSet<int>();
            for (int side = 0; side < 4; side++)
            {
                var rgb = new int[3, 256];
                int count = 0;
                long positions = 0;
                int direction = side;
                VisitBand(component, side, (i, position) =>
                {
                    for (int c = 0; c < 3; c++) rgb[c, image.Data[i + c]]++;
                    count++;
                    positions += position;
                });
                if (count < 4) continue;
                var median = new Rgb(Median(rgb, 0, count), Median(rgb, 1, count), Median(rgb, 2, count));
                int distant = 0;
                VisitBand(component, side, (i, _) =>
                {
                    if (distinct.Count < 16) distinct.Add(i);
                    if (Read(i).Distance(median) > 24) distant++;
                });
                if (Exceeds(count, distant, 90)) return RepairOutcome.QualityRejected;
                fallback[direction] = new(median, (double)positions / count);
            }
            if (distinct.Count < 16 || fallback.Count(s => s.HasValue) < 2) return RepairOutcome.TooFewSamples;

            int pairs = 0, bad = 0, opaqueOrTranslucent = 0;
            foreach (var cell in component)
            {
                cancel.ThrowIfCancellationRequested();
                int n = cell.Width * cell.Height;
                var rgba = new byte[n * 4];
                var mask = new byte[n];
                for (int x = cell.X; x < cell.Right; x++)
                {
                    if ((x & 255) == 0) cancel.ThrowIfCancellationRequested();
                    _top[x - cell.X] = Local(2, x, cell.TopSample, fallback[2]);
                    _bottom[x - cell.X] = Local(3, x, cell.BottomSample, fallback[3]);
                }
                bool baseChanged = false;
                for (int y = cell.Y; y < cell.Bottom; y++)
                {
                    cancel.ThrowIfCancellationRequested();
                    var left = Local(0, cell.LeftSample, y, fallback[0]);
                    var right = Local(1, cell.RightSample, y, fallback[1]);
                    for (int x = cell.X; x < cell.Right; x++)
                    {
                        int k = (y - cell.Y) * cell.Width + x - cell.X;
                        int i = (y * image.Width + x) * 4;
                        byte alpha = image.Data[i + 3];
                        if (alpha == 0) continue;
                        int col = x - cell.X;
                        var color = Blend(left, right, _top[col], _bottom[col], x, y, binary);
                        rgba[k * 4] = (byte)color.R;
                        rgba[k * 4 + 1] = (byte)color.G;
                        rgba[k * 4 + 2] = (byte)color.B;
                        rgba[k * 4 + 3] = alpha;
                        mask[k] = 1;
                        opaqueOrTranslucent++;
                        baseChanged |= color.Distance(Read(i)) != 0;
                        if (x == cell.LeftSample + 1) CheckPair(cell.LeftSample, y, color, ref pairs, ref bad);
                        if (x == cell.RightSample - 1) CheckPair(cell.RightSample, y, color, ref pairs, ref bad);
                        if (y == cell.TopSample + 1) CheckPair(x, cell.TopSample, color, ref pairs, ref bad);
                        if (y == cell.BottomSample - 1) CheckPair(x, cell.BottomSample, color, ref pairs, ref bad);
                    }
                }
                var patch = new RepairPatch(cell.X, cell.Y, cell.Width, cell.Height, rgba, mask);
                patches.Add(patch);
                changed |= differs?.Invoke(patch) ?? baseChanged;
            }
            if (opaqueOrTranslucent == 0) return RepairOutcome.TooFewSamples;
            return pairs == 0 || Exceeds(pairs, bad, 95) ? RepairOutcome.QualityRejected : RepairOutcome.Applied;
        }

        // Each outward ray ends at the image or the next masked pixel, so a direction counts
        // a pixel at most once even when several cells share an edge.
        private void VisitBand(Cell[] component, int side, Action<int, int> accept)
        {
            var d = Directions[side];
            foreach (var c in component)
            {
                if (side == 0 && c.X != c.LeftSample + 1 || side == 1 && c.Right != c.RightSample ||
                    side == 2 && c.Y != c.TopSample + 1 || side == 3 && c.Bottom != c.BottomSample) continue;
                bool horizontal = side < 2;
                int start = horizontal ? c.Y : c.X, end = horizontal ? c.Bottom : c.Right;
                for (int k = start; k < end; k++)
                {
                    if ((k & 255) == 0) cancel.ThrowIfCancellationRequested();
                    int x = horizontal ? (side == 0 ? c.LeftSample : c.RightSample) : k;
                    int y = horizontal ? k : (side == 2 ? c.TopSample : c.BottomSample);
                    for (int j = 0; j < Band && Inside(x, y) && !grid.Contains(x, y); j++, x += d.Dx, y += d.Dy)
                        if (Usable(x, y, out int i)) accept(i, horizontal ? x : y);
                }
            }
        }

        private Sample? Local(int side, int x, int y, Sample? fallback)
        {
            if (!Inside(x, y) || fallback is null) return null;
            Span<int> r = stackalloc int[Band], g = stackalloc int[Band], b = stackalloc int[Band];
            var d = Directions[side];
            int count = 0;
            double position = 0;
            for (int j = 0; j < Band && Inside(x, y) && !grid.Contains(x, y); j++, x += d.Dx, y += d.Dy)
            {
                if (!Usable(x, y, out int i)) continue;
                r[count] = image.Data[i]; g[count] = image.Data[i + 1]; b[count++] = image.Data[i + 2];
                position += side < 2 ? x : y;
            }
            if (count == 0) return fallback;
            r[..count].Sort(); g[..count].Sort(); b[..count].Sort();
            int lo = (count - 1) / 2, hi = count / 2;
            var median = new Rgb((r[lo] + r[hi]) / 2f, (g[lo] + g[hi]) / 2f, (b[lo] + b[hi]) / 2f);
            if (median.Distance(fallback.Value.Color) > 24) median = fallback.Value.Color;
            return new(median, position / count);
        }

        private static Rgb Blend(Sample? left, Sample? right, Sample? top, Sample? bottom, int x, int y, bool binary)
        {
            double sum = 0, r = 0, g = 0, b = 0;
            Add(left, x); Add(right, x); Add(top, y); Add(bottom, y);
            if (sum == 0) return default;
            if (binary)
            {
                int value = 0.299 * r + 0.587 * g + 0.114 * b >= 127.5 * sum ? 255 : 0;
                return new(value, value, value);
            }
            return new((int)Math.Round(r / sum), (int)Math.Round(g / sum), (int)Math.Round(b / sum));

            void Add(Sample? sample, int position)
            {
                if (sample is not { } s) return;
                double weight = 1 / Math.Max(1, Math.Abs(s.Position - position));
                sum += weight;
                r += s.Color.R * weight; g += s.Color.G * weight; b += s.Color.B * weight;
            }
        }

        private void CheckPair(int x, int y, Rgb color, ref int count, ref int bad)
        {
            if (!Inside(x, y) || !Usable(x, y, out int i)) return;
            count++;
            if (color.Distance(Read(i)) > 32) bad++;
        }

        private bool Inside(int x, int y) => (uint)x < image.Width && (uint)y < image.Height;

        private bool Usable(int x, int y, out int i)
        {
            i = (y * image.Width + x) * 4;
            return image.Data[i + 3] == 255 && blocked?.Invoke(x, y) != true;
        }

        private Rgb Read(int i) => new(image.Data[i], image.Data[i + 1], image.Data[i + 2]);

        private static float Median(int[,] histogram, int channel, int count)
        {
            int lo = (count + 1) / 2, hi = count / 2 + 1;
            int cumulative = 0, lower = -1;
            for (int value = 0; value < 256; value++)
            {
                cumulative += histogram[channel, value];
                if (lower < 0 && cumulative >= lo) lower = value;
                if (cumulative >= hi) return (lower + value) / 2f;
            }
            return 255;
        }

        private static bool Exceeds(int count, int distant, int percentile) =>
            count - distant < (count * (long)percentile + 99) / 100;
    }
}
