using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Translate;

internal static class Py
{
    internal static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    internal static int Length(string s) => s.EnumerateRunes().Count();
    /// <summary>Python str.splitlines(): \n, \r, \r\n, \v, \f, \x1c-\x1e, \x85, U+2028, U+2029; no empty last line.</summary>
    internal static List<string> SplitLines(string s)
    {
        var lines = new List<string>(); int start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is not ('\n' or '\r' or '\v' or '\f' or '\x1c' or '\x1d' or '\x1e' or '\x85' or (char)0x2028 or (char)0x2029)) continue;
            lines.Add(s[start..i]);
            if (c == '\r' && i + 1 < s.Length && s[i + 1] == '\n') i++;
            start = i + 1;
        }
        if (start < s.Length) lines.Add(s[start..]);
        return lines;
    }
    internal static string Slice(string s, int start, int end) => string.Concat(s.EnumerateRunes().Skip(start).Take(Math.Max(0, end - start)).Select(r => r.ToString()));
    internal static bool Alpha(Rune r) => Rune.IsLetter(r);
    internal static bool Lower(Rune r) => Rune.IsLower(r);
    internal static bool Digit(Rune r) => Rune.GetUnicodeCategory(r) == UnicodeCategory.DecimalDigitNumber;
    internal static int Letters(string s) => s.EnumerateRunes().Count(Alpha);
    internal static double Round(double n, int digits)
    {
        if (!double.IsFinite(n) || n == 0) return n;
        ulong bits = BitConverter.DoubleToUInt64Bits(Math.Abs(n));
        int storedExponent = (int)((bits >> 52) & 0x7ff);
        BigInteger numerator = new(bits & 0x000f_ffff_ffff_ffffUL);
        int exponent;
        if (storedExponent == 0) exponent = -1022 - 52;
        else { numerator += BigInteger.One << 52; exponent = storedExponent - 1023 - 52; }
        BigInteger denominator = BigInteger.One;
        if (exponent >= 0) numerator <<= exponent; else denominator <<= -exponent;
        if (digits >= 0) numerator *= BigInteger.Pow(10, digits);
        else denominator *= BigInteger.Pow(10, -digits);
        BigInteger quotient = BigInteger.DivRem(numerator, denominator, out var remainder);
        int comparison = (remainder * 2).CompareTo(denominator);
        if (comparison > 0 || (comparison == 0 && !quotient.IsEven)) quotient++;
        double result = digits >= 0 ? (double)quotient / Math.Pow(10, digits) : (double)quotient * Math.Pow(10, -digits);
        return Math.CopySign(result, n);
    }
    internal static double Median(IEnumerable<double> values)
    {
        var a = values.Order().ToArray();
        return a.Length == 0 ? 10 : a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2;
    }
    internal static string Space(string s) => string.Join(" ", Regex.Split(s.Trim(), @"\s+").Where(x => x.Length != 0));
    internal static string Str(JsonNode? n, string fallback = "") => n is null ? fallback : n is JsonValue v ? v.ToString() : n.ToJsonString();
    internal static double Num(JsonNode? n, double fallback = 0) => n is null ? fallback : double.Parse(Str(n), Invariant);
    internal static int Int(JsonNode? n, int fallback = 0) => n is null ? fallback : (int)Num(n);
    internal static bool Bool(JsonNode? n, bool fallback = false) => n is null ? fallback : bool.Parse(Str(n));
    internal static JsonArray Arr(JsonNode? n) => n as JsonArray ?? [];
    internal static double[] Box(JsonNode? n) => Arr(n).Select(x => Num(x)).ToArray();
    internal static JsonArray JArray(IEnumerable<double> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
    internal static JsonArray JStrings(IEnumerable<string> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
    internal static string Timestamp(DateTimeOffset now) => now.ToString("yyyy-MM-ddTHH:mm:ss", Invariant) + now.ToString("zzz", Invariant).Replace(":", "", StringComparison.Ordinal);
    internal static JsonObject Pairs(IEnumerable<KeyValuePair<string, string>> pairs)
    {
        var o = new JsonObject();
        foreach (var (k, v) in pairs) o[k] = v;
        return o;
    }
    internal static List<KeyValuePair<string, string>> ReadPairs(JsonNode? n) => n is JsonObject o ? o.Select(kv => new KeyValuePair<string, string>(kv.Key, Str(kv.Value))).ToList() : [];
}
