using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Leaf.Blocks;

namespace Leaf.Search;

/// <summary>S6.6 G2 A (ADR-0017): how text is made searchable. Pure.
/// <list type="bullet">
/// <item><see cref="Normalize"/>: NFKC (full-width letters become half-width), lower case, every run of white space one
/// space. The exact check compares normalised text with normalised text.</item>
/// <item><see cref="Tokens"/>: a run of CJK characters is cut into overlapping pairs ("精確查詢" → 精確 確查 查詢;
/// a lone character stays one token); any other run of letters and digits is one word; everything else separates.
/// FTS4's simple tokenizer then keeps each token as it is, so a phrase of tokens means the characters were next to
/// each other.</item>
/// </list></summary>
public static class SearchText
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string n = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var sb = new StringBuilder(n.Length);
        bool space = false;
        foreach (char c in n)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                space = sb.Length > 0;
                continue;
            }
            if (space) sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Chinese, Japanese and Korean letters. The rarer Han characters outside the basic plane (two UTF-16
    /// halves) are not tokens: a pair must never be cut in half. They are still found by the exact check.</summary>
    internal static bool IsCjk(char c) =>
        !char.IsSurrogate(c)
        && (c is >= '぀' and <= 'ヿ'        // hiragana, katakana
              or >= '㐀' and <= '䶿'        // Han extension A
              or >= '一' and <= '鿿'        // Han
              or >= '가' and <= '힯'        // Hangul syllables
              or >= '豈' and <= '﫿'        // Han compatibility
            || (c >= '　' && CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.OtherLetter));

    private static bool IsWord(char c) => !IsCjk(c) && char.IsLetterOrDigit(c);

    /// <summary>The tokens of normalised text, in order. With <paramref name="loneCjk"/> false (a query), a CJK run of
    /// one character at either end gives no token: in the text it may be part of a longer run, and the exact check finds
    /// it. Inside ("3月5日": 月) it stands alone in the text too, so it is a token there and here.</summary>
    public static List<string> Tokens(string norm, bool loneCjk = true)
    {
        var list = new List<string>();
        int i = 0;
        while (i < norm.Length)
        {
            char c = norm[i];
            if (IsCjk(c))
            {
                int start = i;
                while (i < norm.Length && IsCjk(norm[i])) i++;
                int len = i - start;
                if (len == 1) { if (loneCjk || start > 0 && i < norm.Length) list.Add(norm.Substring(start, 1)); }
                else for (int k = start; k + 1 < i; k++) list.Add(norm.Substring(k, 2));
            }
            else if (IsWord(c))
            {
                int start = i;
                while (i < norm.Length && IsWord(norm[i])) i++;
                list.Add(norm[start..i]);
            }
            else i++;
        }
        return list;
    }

    /// <summary>The words a block shows, for the index: text, list items, table cells, code, the LaTeX of a formula,
    /// image and SVG descriptions, graph labels. An unknown block shows nothing (it is not understood).</summary>
    public static string BlockText(NoteBlock b)
    {
        if (b.IsUnknown) return "";
        var d = b.Data;
        var parts = new List<string?>();
        switch (b.Kind)
        {
            case "paragraph" or "heading" or "code":
                parts.Add(Str(d["text"]));
                parts.Add(Str(d["filename"]));
                break;
            case "quote":
                parts.Add(Str(d["text"]));
                parts.Add(Str(d["cite"]));
                break;
            case "list":
                foreach (var item in d["items"] as JsonArray ?? []) parts.Add(Str(item));
                break;
            case "table":
                foreach (var col in d["columns"] as JsonArray ?? []) parts.Add(Str(col?["name"]));
                foreach (var row in d["rows"] as JsonArray ?? [])
                    foreach (var cell in row as JsonArray ?? []) parts.Add(Str(cell));
                break;
            case "formula":
                parts.Add(Str(d["latex"]));
                break;
            case "image" or "svg":
                parts.Add(Str(d["alt"]));
                break;
            case "graph":
                foreach (var n in d["nodes"] as JsonArray ?? []) parts.Add(Str(n?["label"]));
                foreach (var e in d["edges"] as JsonArray ?? []) parts.Add(Str(e?["label"]));
                break;
        }
        return string.Join("\n", parts.Where(p => !string.IsNullOrEmpty(p)));
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>How many times <paramref name="term"/> occurs in <paramref name="norm"/> (not overlapping).</summary>
    internal static int Count(string norm, string term)
    {
        int n = 0;
        for (int at = norm.IndexOf(term, StringComparison.Ordinal); at >= 0; at = norm.IndexOf(term, at + term.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    /// <summary>Up to <paramref name="around"/> characters either side of the first match, from the normalised text.</summary>
    internal static string Snippet(string norm, string term, int around = 40)
    {
        int at = norm.IndexOf(term, StringComparison.Ordinal);
        if (at < 0) return norm.Length <= around * 2 ? norm : norm[..(around * 2)];
        int start = Math.Max(0, at - around), end = Math.Min(norm.Length, at + term.Length + around);
        return (start > 0 ? "…" : "") + norm[start..end] + (end < norm.Length ? "…" : "");
    }
}
