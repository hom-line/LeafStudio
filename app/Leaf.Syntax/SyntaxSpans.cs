namespace LeafStem.UI.Controls;

/// <summary>S6.61: takes the tokens one after another; together they are the whole text.</summary>
internal sealed class TokenSink(Action<SyntaxToken> take)
{
    public int Depth { get; set; }
    public void Add(SyntaxToken token) => take(token);
}

/// <summary>S6.61: the coloured parts of a text, in order and not overlapping. Never changed after it is made, so it can be made
/// on another thread. S6.62: except by <see cref="Edited"/>, on the thread that shows it.</summary>
public sealed class SyntaxSpans(int[] starts, int[] ends, SyntaxTokenKind[] kinds)
{
    public static SyntaxSpans Empty { get; } = new([], [], []);

    public int Count => starts.Length;

    /// <summary>The text was changed here: what comes after moves along, so that the colours stay right until they are made again.</summary>
    internal void Edited(int offset, int removed, int inserted)
    {
        int i = First(offset), by = inserted - removed, end = offset + removed;
        for (; i < starts.Length; i++)
        {
            starts[i] = starts[i] >= end ? starts[i] + by : Math.Min(starts[i], offset);
            ends[i] = ends[i] >= end ? ends[i] + by : Math.Min(ends[i], offset);
        }
    }

    /// <summary>The first part that ends at this place or after it. (Parts that were deleted can end at the same place.)</summary>
    private int First(int place)
    {
        int low = 0, high = ends.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (ends[middle] < place) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    /// <summary>The parts that touch [from, to), cut to it.</summary>
    public IEnumerable<(int Start, int End, SyntaxTokenKind Kind)> In(int from, int to)
    {
        for (int i = First(from + 1); i < starts.Length && starts[i] < to; i++)
            if (ends[i] > starts[i]) yield return (Math.Max(from, starts[i]), Math.Min(to, ends[i]), kinds[i]);
    }
}
