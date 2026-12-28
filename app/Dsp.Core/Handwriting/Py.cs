using System.Globalization;
using System.Numerics;

namespace DuplexScanPDF.Dsp.Handwriting;

/// <summary>S5.1e2 (E4 A): Python 3.12 float behaviour GlyphSense's answers depend on, bit for bit.</summary>
internal static class Py
{
    /// <summary>sum() of floats: Neumaier compensation, as CPython 3.12 builtin_sum_impl.</summary>
    public static double Sum(IEnumerable<double> values)
    {
        double f = 0, c = 0;
        foreach (double x in values)
        {
            double t = f + x;
            if (Math.Abs(f) >= Math.Abs(x)) c += (f - t) + x;
            else c += (x - t) + f;
            f = t;
        }
        return c != 0 && double.IsFinite(c) ? f + c : f;
    }

    public static double Sum(ReadOnlySpan<double> values)
    {
        double f = 0, c = 0;
        foreach (double x in values)
        {
            double t = f + x;
            if (Math.Abs(f) >= Math.Abs(x)) c += (f - t) + x;
            else c += (x - t) + f;
            f = t;
        }
        return c != 0 && double.IsFinite(c) ? f + c : f;
    }

    /// <summary>max(a, b): a unless b &gt; a (keeps the first on ties, as Python).</summary>
    public static double Max(double a, double b) => b > a ? b : a;
    public static double Min(double a, double b) => b < a ? b : a;
    public static double Max(double a, double b, double c) => Max(Max(a, b), c);
    public static double Min(double a, double b, double c) => Min(Min(a, b), c);

    /// <summary>Python float % (floor semantics, CPython float_rem).</summary>
    public static double Mod(double vx, double wx)
    {
        double mod = vx % wx;   // C fmod
        if (mod != 0)
        {
            if ((wx < 0) != (mod < 0)) mod += wx;
        }
        else mod = Math.CopySign(0.0, wx);
        return mod;
    }

    public static double Degrees(double x) => x * (180.0 / Math.PI);
    public static double Radians(double x) => x * (Math.PI / 180.0);

    public static double Hypot(double x, double y) => PythonVectorNorm.Hypot(x, y);
    public static double Dist((double X, double Y) a, (double X, double Y) b) => PythonVectorNorm.Dist(a.X, a.Y, b.X, b.Y);

    /// <summary>round(x): half to even, as a float value.</summary>
    public static double Round0(double x) => Math.Round(x, MidpointRounding.ToEven);

    /// <summary>round(x, digits) for digits &gt;= 0: the exact binary value rounded half to even in decimal, then the
    /// nearest double (CPython's dtoa path).</summary>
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
        // the decimal q / 10^digits read back correctly rounded (Python parses its own repr)
        string text = q.ToString(CultureInfo.InvariantCulture);
        if (digits > 0)
        {
            text = text.PadLeft(digits + 1, '0');
            text = text[..^digits] + "." + text[^digits..];
        }
        double result = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        return negative ? -result : result;
    }

    /// <summary>'%.2f' % x: the exact binary value rounded half to even at two decimals.</summary>
    public static string F2(double x)
    {
        if (!double.IsFinite(x)) return x.ToString(CultureInfo.InvariantCulture);
        bool negative = x < 0 || (x == 0 && double.IsNegative(x));
        double a = Math.Abs(x);
        long bits = BitConverter.DoubleToInt64Bits(a);
        int exponent = (int)((bits >> 52) & 0x7FF);
        long mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (exponent == 0) exponent++; else mantissa |= 1L << 52;
        exponent -= 1075;
        BigInteger numerator = mantissa * new BigInteger(100), denominator = BigInteger.One;
        if (exponent >= 0) numerator <<= exponent; else denominator <<= -exponent;
        var q = BigInteger.DivRem(numerator, denominator, out var rem);
        int cmp = (rem * 2).CompareTo(denominator);
        if (cmp > 0 || (cmp == 0 && !q.IsEven)) q += 1;
        string text = q.ToString(CultureInfo.InvariantCulture).PadLeft(3, '0');
        return (negative ? "-" : "") + text[..^2] + "." + text[^2..];
    }

    /// <summary>repr(float) for the rare places a float becomes text.</summary>
    public static string Repr(double x) => x.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>Python string order: code points (UTF-16 ordinal differs only for surrogates).</summary>
    public static int Compare(string? a, string? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a is null) return -1;
        if (b is null) return 1;
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            int ca = CodePoint(a, i, out int la), cb = CodePoint(b, j, out int lb);
            if (ca != cb) return ca < cb ? -1 : 1;
            i += la; j += lb;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

    private static int CodePoint(string s, int index, out int length)
    {
        if (char.IsHighSurrogate(s[index]) && index + 1 < s.Length && char.IsLowSurrogate(s[index + 1]))
        {
            length = 2;
            return char.ConvertToUtf32(s[index], s[index + 1]);
        }
        length = 1;
        return s[index];
    }

    public static readonly IComparer<string> Order = Comparer<string>.Create(Compare);

    /// <summary>len(text): code points.</summary>
    public static int Len(string text)
    {
        int n = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) i++;
            n++;
        }
        return n;
    }

    /// <summary>The characters of a string as Python iterates it (code points as strings).</summary>
    public static IEnumerable<string> Chars(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                yield return text.Substring(i, 2);
                i++;
            }
            else yield return text[i].ToString();
        }
    }

    public static bool IsAscii(string s) { foreach (char c in s) if (c > 127) return false; return true; }
    /// <summary>For ASCII strings only (every caller checks isascii first or the text is one ASCII character).</summary>
    public static bool IsAsciiAlpha(string s) => s.Length > 0 && s.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z');
    public static bool IsAsciiDigit(string s) => s.Length > 0 && s.All(c => c is >= '0' and <= '9');
    public static bool IsAsciiAlnum(string s) => s.Length > 0 && s.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9');
    /// <summary>str.isupper / islower for an ASCII string: at least one cased character and none of the other case.</summary>
    public static bool IsUpperAscii(string s) => s.Any(c => c is >= 'A' and <= 'Z') && !s.Any(c => c is >= 'a' and <= 'z');
    public static bool IsLowerAscii(string s) => s.Any(c => c is >= 'a' and <= 'z') && !s.Any(c => c is >= 'A' and <= 'Z');

    /// <summary>'㐀' &lt;= ch &lt;= '鿿' for a one-character string (Python compares strings).</summary>
    public static bool InHanziRange(string ch) => Compare(ch, "㐀") >= 0 && Compare(ch, "鿿") <= 0;
    public static bool IsHanziChar(string ch) => Len(ch) == 1 && InHanziRange(ch);
}
