using System.Numerics;

namespace DuplexScanPDF.Collection;

/// <summary>S4.14a: Python's float behaviour where the Tk answers depend on it (T119 compares to 1e-9).</summary>
internal static class PyMath
{
    /// <summary>math.degrees / math.radians factors as CPython defines them.</summary>
    public const double RadToDeg = 180.0 / Math.PI;

    /// <summary>Python round(x): half to even, as an integer.</summary>
    public static long Round(double x) => (long)Math.Round(x, MidpointRounding.ToEven);

    /// <summary>Python round(x, digits) for digits &gt;= 0: the exact binary value rounded half to even in decimal, then
    /// back to the nearest double (CPython's dtoa path; Math.Round(x, digits) scales and can be off).</summary>
    public static double Round(double x, int digits)
    {
        if (!double.IsFinite(x) || x == 0) return x;
        long bits = BitConverter.DoubleToInt64Bits(x);
        bool negative = bits < 0;
        int exponent = (int)((bits >> 52) & 0x7FF);
        long mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (exponent == 0) exponent++; else mantissa |= 1L << 52;
        exponent -= 1075;
        var scale = BigInteger.Pow(10, digits);
        BigInteger numerator = mantissa * scale, denominator = BigInteger.One;
        if (exponent >= 0) numerator <<= exponent; else denominator <<= -exponent;
        var q = BigInteger.DivRem(numerator, denominator, out var rem);
        int cmp = (rem * 2).CompareTo(denominator);
        if (cmp > 0 || (cmp == 0 && !q.IsEven)) q += 1;
        double result = (double)q / (double)scale;
        return negative ? -result : result;
    }

    /// <summary>Python 3.12 sum() of floats (Neumaier's compensated summation).</summary>
    public static double Sum(IEnumerable<double> values)
    {
        double sum = 0, c = 0;
        foreach (double v in values)
        {
            double t = sum + v;
            if (Math.Abs(sum) >= Math.Abs(v)) c += (sum - t) + v;
            else c += (v - t) + sum;
            sum = t;
        }
        return c != 0 && double.IsFinite(c) ? sum + c : sum;
    }

    public static double Dist((double X, double Y) a, (double X, double Y) b) => double.Hypot(a.X - b.X, a.Y - b.Y);

    /// <summary>Python int(x) for a float: towards zero.</summary>
    public static int Int(double x) => (int)Math.Truncate(x);
}
