namespace DuplexScanPDF.Imaging;

/// <summary>An 8-bit mask with one undo entry per brush stroke. The source image is never edited.</summary>
public sealed class BackgroundMask
{
    public const int HistoryLimit = 30;
    private const int TileSide = 32;
    private readonly byte[] _alpha;
    private readonly List<Stroke> _history = [];
    private Stroke? _stroke;
    private int _cursor;

    private sealed class Stroke
    {
        internal readonly Dictionary<(int X, int Y), byte[]> Tiles = [];
        internal RepairRect Dirty;
    }

    public BackgroundMask(int width, int height, byte[] alpha)
    {
        if (width <= 0 || height <= 0 || (long)width * height != alpha.Length)
            throw new ArgumentException("Mask dimensions differ from its pixel data.");
        Width = width;
        Height = height;
        _alpha = (byte[])alpha.Clone();
    }

    public int Width { get; }
    public int Height { get; }
    public bool CanUndo => _cursor > 0;
    public bool CanRedo => _cursor < _history.Count;
    internal byte RawAlpha(int x, int y) => _alpha[y * Width + x];

    /// <summary>One-pixel feather using a 3×3 binomial kernel. Flat areas retain the exact mask value.</summary>
    public byte FeatheredAlpha(int x, int y)
    {
        int left = Math.Max(0, x - 1), right = Math.Min(Width - 1, x + 1);
        int above = Math.Max(0, y - 1) * Width, mid = y * Width, below = Math.Min(Height - 1, y + 1) * Width;
        int TopOrBottom(int row) => _alpha[row + left] + 2 * _alpha[row + x] + _alpha[row + right];
        return (byte)((TopOrBottom(above) + 2 * TopOrBottom(mid) + TopOrBottom(below) + 8) / 16);
    }

    /// <summary>Copy an RGBA row with straight alpha, retaining the RGB bytes even at zero alpha.</summary>
    public void ComposeRow(RgbaImage source, int y, Span<byte> target)
    {
        if (source.Width != Width || source.Height != Height) throw new ArgumentException("Mask and source sizes differ.");
        source.Data.AsSpan(y * Width * 4, Width * 4).CopyTo(target);
        for (int x = 0; x < Width; x++) target[x * 4 + 3] = FeatheredAlpha(x, y);
    }

    public void BeginStroke() => _stroke ??= new();

    public RepairRect Paint(int x, int y, int radius, bool keep)
    {
        if (_stroke is not { } stroke) throw new InvalidOperationException("Begin a brush stroke first.");
        if (radius is < 1 or > 128) throw new ArgumentOutOfRangeException(nameof(radius));
        byte value = keep ? (byte)255 : (byte)0;
        RepairRect dirty = default;
        for (int row = Math.Max(0, y - radius); row <= Math.Min(Height - 1, y + radius); row++)
        {
            int dy = row - y, half = (int)Math.Sqrt(radius * radius - dy * dy);
            int end = Math.Min(Width, x + half + 1);
            for (int col = Math.Max(0, x - half); col < end;)
            {
                int tx = col / TileSide * TileSide, ty = row / TileSide * TileSide;
                int next = Math.Min(end, tx + TileSide);
                var span = _alpha.AsSpan(row * Width + col, next - col);
                if (span.ContainsAnyExcept(value))
                {
                    var tile = (tx, ty);
                    if (!stroke.Tiles.ContainsKey(tile))
                    {
                        int w = Math.Min(TileSide, Width - tx), h = Math.Min(TileSide, Height - ty);
                        var saved = new byte[w * h];
                        for (int i = 0; i < h; i++) _alpha.AsSpan((ty + i) * Width + tx, w).CopyTo(saved.AsSpan(i * w, w));
                        stroke.Tiles.Add(tile, saved);
                    }
                    span.Fill(value);
                    dirty = Union(dirty, new(col, row, next - col, 1));
                }
                col = next;
            }
        }
        stroke.Dirty = Union(stroke.Dirty, dirty);
        return dirty;
    }

    public void EndStroke()
    {
        var stroke = _stroke;
        _stroke = null;
        if (stroke is null || stroke.Tiles.Count == 0) return;
        _history.RemoveRange(_cursor, _history.Count - _cursor);
        _history.Add(stroke);
        if (_history.Count > HistoryLimit) _history.RemoveAt(0);
        _cursor = _history.Count;
    }

    public RepairRect Undo()
    {
        EndStroke();
        return CanUndo ? Swap(_history[--_cursor]) : default;
    }

    public RepairRect Redo()
    {
        EndStroke();
        return CanRedo ? Swap(_history[_cursor++]) : default;
    }

    private RepairRect Swap(Stroke change)
    {
        Span<byte> scratch = stackalloc byte[TileSide];
        foreach (var ((x, y), saved) in change.Tiles)
        {
            int w = Math.Min(TileSide, Width - x), h = saved.Length / w;
            for (int row = 0; row < h; row++)
            {
                var live = _alpha.AsSpan((y + row) * Width + x, w);
                var previous = saved.AsSpan(row * w, w);
                live.CopyTo(scratch);
                previous.CopyTo(live);
                scratch[..w].CopyTo(previous);
            }
        }
        return change.Dirty;
    }

    public static RepairRect Union(RepairRect a, RepairRect b)
    {
        if (a.Width == 0) return b;
        if (b.Width == 0) return a;
        int x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new(x, y, Math.Max(a.X + a.Width, b.X + b.Width) - x, Math.Max(a.Y + a.Height, b.Y + b.Height) - y);
    }
}
