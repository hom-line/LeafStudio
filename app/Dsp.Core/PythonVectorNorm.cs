namespace DuplexScanPDF.Dsp;

/// <summary>Two-dimensional vector norm with CPython 3.12 compatible rounding.</summary>
public static class PythonVectorNorm
{
    private const double Splitter = 134217729.0;

    public static double Hypot(double first, double second)
    {
        if (double.IsInfinity(first) || double.IsInfinity(second)) return double.PositiveInfinity;
        if (double.IsNaN(first) || double.IsNaN(second))
            return BitConverter.Int64BitsToDouble(0x7ff8000000000000);
        double maximum = Math.Max(Math.Abs(first), Math.Abs(second));
        if (maximum == 0.0) return 0.0;
        int exponent = Math.ILogB(maximum);
        double x = Math.ScaleB(first, -exponent);
        double y = Math.ScaleB(second, -exponent);
        double rounded = RoundedNorm(x, y);
        return Math.ScaleB(rounded, exponent);
    }

    public static double Dist(double x1, double y1, double x2, double y2) =>
        Hypot(x1 - x2, y1 - y2);

    private static double RoundedNorm(double x, double y)
    {
        var squared = Add(Product(x, x), Product(y, y));
        double root = Math.Sqrt(x * x + y * y);
        if (root == 0.0) return root;
        int position = Compare(squared, Product(root, root));
        if (position == 0) return root;
        double lower = position > 0 ? root : Math.BitDecrement(root);
        double upper = position > 0 ? Math.BitIncrement(root) : root;
        double gap = upper - lower;
        var midpointSquared = Add(Product(lower, lower), Product(lower, gap));
        midpointSquared = Add(midpointSquared, Product(gap / 2.0, gap / 2.0));
        int midpointPosition = Compare(squared, midpointSquared);
        if (midpointPosition < 0) return lower;
        if (midpointPosition > 0) return upper;
        return (BitConverter.DoubleToInt64Bits(lower) & 1) == 0 ? lower : upper;
    }

    private static (double High, double Low) Product(double left, double right)
    {
        double product = left * right;
        var (leftHigh, leftLow) = Split(left);
        var (rightHigh, rightLow) = Split(right);
        double error = ((leftHigh * rightHigh - product) + leftHigh * rightLow
                        + leftLow * rightHigh) + leftLow * rightLow;
        return (product, error);
    }

    private static (double High, double Low) Split(double value)
    {
        double product = value * Splitter;
        double high = product - (product - value);
        return (high, value - high);
    }

    private static (double High, double Low) Sum(double left, double right)
    {
        double total = left + right;
        double temporary = total - left;
        return (total, (left - (total - temporary)) + (right - temporary));
    }

    private static (double High, double Low) Add(
        (double High, double Low) left, (double High, double Low) right)
    {
        var (high, error) = Sum(left.High, right.High);
        return Sum(high, error + left.Low + right.Low);
    }

    private static int Compare((double High, double Low) left, (double High, double Low) right)
    {
        int high = left.High.CompareTo(right.High);
        return high != 0 ? high : left.Low.CompareTo(right.Low);
    }
}
