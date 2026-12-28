using System.Text.RegularExpressions;

namespace Leaf.Tools;

/// <summary>SEC-04: what looks like a password, token, key or credential in a tool's log or a person's note on a
/// failure is replaced with [已遮蔽] before it is kept. A guard, not a proof: tools are still not given secrets.</summary>
public static partial class Scrub
{
    public const string Mask = "[已遮蔽]";

    [GeneratedRegex(@"(?i)\b(password|passwd|pwd|secret|token|api[_-]?key|access[_-]?key|private[_-]?key|client[_-]?secret|authorization|cookie|credentials?)(\s*[:=]\s*)(""[^""]*""|'[^']*'|\S+)")]
    private static partial Regex Named();

    [GeneratedRegex(@"(?i)\b(bearer|basic)\s+[A-Za-z0-9._~+/=-]{8,}")]
    private static partial Regex Scheme();

    /// <summary>As <see cref="Named"/>, but a value may be quoted with \" (as inside a JSON string), and a bare value ends at a quote, a
    /// backslash, a comma or a brace (a value inside JSON).</summary>
    [GeneratedRegex(@"(?i)\b(password|passwd|pwd|secret|token|api[_-]?key|access[_-]?key|private[_-]?key|client[_-]?secret|authorization|cookie|credentials?)(\s*[:=]\s*)(\\""[^""\\]*\\""|'[^'\\]*'|[^\s""\\,}\]]+)")]
    private static partial Regex NamedInJson();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{4,}")]
    private static partial Regex Jwt();

    // S6.LH1 (H7 A): Google API keys (AIza…) too
    [GeneratedRegex(@"\b(sk-[A-Za-z0-9_-]{16,}|gh[pousr]_[A-Za-z0-9]{20,}|xox[abprs]-[A-Za-z0-9-]{10,}|AKIA[0-9A-Z]{16})\b|\bAIza[0-9A-Za-z_-]{35}(?![0-9A-Za-z_-])")]
    private static partial Regex Prefixed();

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?(-----END [A-Z ]*PRIVATE KEY-----|\z)")]
    private static partial Regex Pem();

    public static string Text(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        // The scheme first: "Authorization: Bearer x" would otherwise mask only the word Bearer and keep x.
        string s = Pem().Replace(text, Mask);
        s = Scheme().Replace(s, m => m.Groups[1].Value + " " + Mask);
        s = Named().Replace(s, m => m.Groups[1].Value + m.Groups[2].Value + Mask);
        s = Jwt().Replace(s, Mask);
        return Prefixed().Replace(s, Mask);
    }

    /// <summary>S6.LH1 (H7 A): a tool's result before it goes to a cloud model. The same as <see cref="Text"/>, except that a value
    /// after "password=" and the like ends where a JSON string would, so a result written as JSON stays JSON.</summary>
    public static string ForModel(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string s = Pem().Replace(text, Mask);
        s = Scheme().Replace(s, m => m.Groups[1].Value + " " + Mask);
        s = NamedInJson().Replace(s, m => m.Groups[1].Value + m.Groups[2].Value + Mask);
        s = Jwt().Replace(s, Mask);
        return Prefixed().Replace(s, Mask);
    }
}
