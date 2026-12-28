// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text.RegularExpressions;

namespace LeafStem.Core.Security;

public sealed record RedactionResult(
    string RedactedText,
    int RedactedCount,
    IReadOnlyList<string> MatchedCategories)
{
    public bool HasRedactions => RedactedCount > 0;
}

/// <summary>
/// Pure in-memory AI privacy &amp; secret redaction shield.
/// Detects API keys (OpenAI/Anthropic sk-*, GitHub ghp_*, Google AIza*, AWS AKIA*, Bearer tokens),
/// database/service connection string passwords, and custom user mask terms — replacing them with
/// <c>[REDACTED_SECRET]</c> before external CLI handoff or Companion clipboard copy (never modifying disk files).
/// </summary>
public static class SensitiveDataRedactor
{
    public const string RedactedPlaceholder = "[REDACTED_SECRET]";

    private static readonly (string Category, Regex Pattern, string Replacement)[] BuiltInRules =
    [
        // OpenAI / Anthropic / Stripe sk- keys
        ("API Key (sk-*)", new Regex(@"\bsk-(?:proj-|ant-[a-z0-9]+-|live-|test-)?[A-Za-z0-9_\-]{16,}\b", RegexOptions.Compiled), RedactedPlaceholder),
        // GitHub personal access tokens
        ("GitHub Token", new Regex(@"\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}\b|\bgithub_pat_[A-Za-z0-9_]{22,}\b", RegexOptions.Compiled), RedactedPlaceholder),
        // Google API keys
        ("Google API Key", new Regex(@"\bAIza[0-9A-Za-z\-_]{24,}\b", RegexOptions.Compiled), RedactedPlaceholder),
        // AWS Access Key IDs
        ("AWS Key", new Regex(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b", RegexOptions.Compiled), RedactedPlaceholder),
        // Slack tokens
        ("Slack Token", new Regex(@"\bxox[baprs]-[0-9A-Za-z\-]{16,}\b", RegexOptions.Compiled), RedactedPlaceholder),
        // HTTP Bearer tokens
        ("Bearer Token", new Regex(@"(\bBearer\s+)[A-Za-z0-9\-._~+/]{16,}=*", RegexOptions.IgnoreCase | RegexOptions.Compiled), $"$1{RedactedPlaceholder}"),
        // Connection string passwords (Password=..., Pwd=...)
        ("Connection Password", new Regex(@"(\b(?:Password|Pwd)\s*=\s*)([^;\r\n""'\s]{4,})", RegexOptions.IgnoreCase | RegexOptions.Compiled), $"$1{RedactedPlaceholder}"),
        // URI embedded credentials (scheme://user:password@host)
        ("URI Credential", new Regex(@"([a-zA-Z][a-zA-Z0-9+\-.]*://[^:\s/@]+:)([^@\s/]{4,})(@)", RegexOptions.Compiled), $"$1{RedactedPlaceholder}$3"),
        // Generic secret assignment (API_KEY="...", SECRET_TOKEN='...')
        ("Secret Assignment", new Regex(@"(\b[A-Z0-9_]*(?:API_KEY|SECRET_KEY|ACCESS_TOKEN|PRIVATE_KEY|CLIENT_SECRET)\s*[:=]\s*[""'])([^""'\r\n]{10,})([""'])", RegexOptions.IgnoreCase | RegexOptions.Compiled), $"$1{RedactedPlaceholder}$3")
    ];

    public static RedactionResult Redact(string? input, IEnumerable<string>? customMaskTerms = null)
    {
        if (string.IsNullOrEmpty(input))
        {
            return new RedactionResult(input ?? string.Empty, 0, Array.Empty<string>());
        }

        string current = input;
        int totalCount = 0;
        var categories = new List<string>();

        foreach (var (category, pattern, replacement) in BuiltInRules)
        {
            int hits = 0;
            current = pattern.Replace(current, m =>
            {
                hits++;
                return m.Result(replacement);
            });

            if (hits > 0)
            {
                totalCount += hits;
                categories.Add(category);
            }
        }

        if (customMaskTerms is not null)
        {
            int customHits = 0;
            foreach (string rawTerm in customMaskTerms)
            {
                string term = rawTerm?.Trim() ?? string.Empty;
                if (term.Length < 3) continue;

                int idx = 0;
                while ((idx = current.IndexOf(term, idx, StringComparison.Ordinal)) >= 0)
                {
                    current = string.Concat(current.AsSpan(0, idx), RedactedPlaceholder, current.AsSpan(idx + term.Length));
                    idx += RedactedPlaceholder.Length;
                    customHits++;
                }
            }

            if (customHits > 0)
            {
                totalCount += customHits;
                categories.Add("自訂遮罩詞");
            }
        }

        return new RedactionResult(current, totalCount, categories);
    }
}
