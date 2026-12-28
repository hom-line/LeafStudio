// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LeafStem.Engine.CodeIntel;

public sealed record LanguageDetectionResult(
    string LanguageId,
    string DisplayName,
    string PrimaryExtension,
    double Confidence,
    IReadOnlyList<string> MatchedSignals)
{
    public bool IsDetected =>
        !string.Equals(LanguageId, "plain", StringComparison.OrdinalIgnoreCase) &&
        Confidence >= CodeLanguageDetectorService.DefaultConfidenceThreshold;
}

/// <summary>
/// 100% offline pure-C# heuristic language scoring engine covering all 21+ mainstream languages
/// in Leaf Stem's <c>LanguageGrammarRegistry</c>, with strict confidence gating to prevent false positives on short prose.
/// </summary>
public sealed class CodeLanguageDetectorService
{
    public const double DefaultConfidenceThreshold = 0.55;

    private sealed record LanguageMeta(string Id, string DisplayName, string Ext);

    private static readonly Dictionary<string, LanguageMeta> Catalog = new(StringComparer.OrdinalIgnoreCase)
    {
        ["python"] = new("python", "Python (.py)", ".py"),
        ["matlab"] = new("matlab", "MATLAB (.m)", ".m"),
        ["csharp"] = new("csharp", "C# (.cs)", ".cs"),
        ["cpp"] = new("cpp", "C / C++ (.cpp)", ".cpp"),
        ["typescript"] = new("typescript", "TypeScript (.ts)", ".ts"),
        ["javascript"] = new("javascript", "JavaScript (.js)", ".js"),
        ["java"] = new("java", "Java (.java)", ".java"),
        ["kotlin"] = new("kotlin", "Kotlin (.kt)", ".kt"),
        ["go"] = new("go", "Go (.go)", ".go"),
        ["rust"] = new("rust", "Rust (.rs)", ".rs"),
        ["html"] = new("html", "HTML (.html)", ".html"),
        ["css"] = new("css", "CSS / SCSS (.css)", ".css"),
        ["xml"] = new("xml", "XML / AXAML (.axaml)", ".axaml"),
        ["sql"] = new("sql", "SQL (.sql)", ".sql"),
        ["powershell"] = new("powershell", "PowerShell (.ps1)", ".ps1"),
        ["bash"] = new("bash", "Bash / Shell (.sh)", ".sh"),
        ["yaml"] = new("yaml", "YAML (.yml)", ".yml"),
        ["toml"] = new("toml", "TOML (.toml)", ".toml"),
        ["json"] = new("json", "JSON (.json)", ".json"),
        ["markdown"] = new("markdown", "Markdown (.md)", ".md"),
        ["plain"] = new("plain", "純文字 (.txt)", ".txt")
    };

    public static LanguageDetectionResult PlainResult =>
        new("plain", "純文字 (.txt)", ".txt", 0.0, Array.Empty<string>());

    public LanguageDetectionResult Detect(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return PlainResult;
        }

        string text = StripInvisibleControlChars(rawText).Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (text.Length < 10)
        {
            return PlainResult;
        }

        // 1. Exact JSON structural verification (highest precision, zero ambiguity)
        if ((text.StartsWith('{') && text.EndsWith('}')) || (text.StartsWith('[') && text.EndsWith(']')))
        {
            if (TryValidateJsonObjectOrArray(text))
            {
                return new LanguageDetectionResult(
                    "json",
                    Catalog["json"].DisplayName,
                    ".json",
                    0.96,
                    ["Valid JSON root object/array"]);
            }
        }

        var scores = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var signals = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        void AddScore(string langId, double weight, string signal)
        {
            scores[langId] = scores.TryGetValue(langId, out double cur) ? cur + weight : weight;
            if (!signals.TryGetValue(langId, out var list))
            {
                list = new List<string>();
                signals[langId] = list;
            }
            list.Add(signal);
        }

        void Match(string langId, string pattern, double weight, string label, RegexOptions opts = RegexOptions.Multiline)
        {
            if (Regex.IsMatch(text, pattern, opts))
            {
                AddScore(langId, weight, label);
            }
        }

        // --- Python ---
        Match("python", @"^\s*(async\s+)?def\s+[A-Za-z_]\w*\s*\([^)]*\)\s*(->\s*[^:\n]+)?:", 0.55, "def ...:");
        Match("python", @"^\s*class\s+[A-Za-z_]\w*(\([^)]*\))?\s*:", 0.48, "class ...:");
        Match("python", @"^\s*from\s+[A-Za-z0-9_\.]+\s+import\s+", 0.45, "from ... import");
        Match("python", @"^\s*import\s+[A-Za-z_][\w\.,\s]+$", 0.35, "import ...");
        Match("python", @"\bself\.[A-Za-z_]\w*", 0.38, "self.attr");
        Match("python", @"^\s*elif\s+.+:", 0.42, "elif ...:");
        Match("python", @"if\s+__name__\s*==\s*[""']__main__[""']\s*:", 0.70, "__main__ guard");
        Match("python", @"\bf[""'][^""'\n]*\{[^}]+\}", 0.32, "f-string");
        Match("python", @"^\s*@[A-Za-z_][\w\.]*(\([^)]*\))?\s*$", 0.22, "@decorator");
        Match("python", @"\b(print|len|range|enumerate|isinstance)\s*\(", 0.20, "python builtin");

        // --- MATLAB ---
        Match("matlab", @"^\s*function\s+(?:\[[^\]]+\]|[A-Za-z_]\w*)\s*=\s*[A-Za-z_]\w*\s*\(", 0.72, "function out = name(...)");
        Match("matlab", @"^\s*function\s+[A-Za-z_]\w*\s*\([^)]*\)\s*$", 0.45, "function name(...)");
        Match("matlab", @"^\s*%%\s+\S+", 0.45, "%% section");
        Match("matlab", @"^\s*classdef\s+[A-Za-z_]\w*", 0.65, "classdef");
        Match("matlab", @"\b(linspace|meshgrid|subplot|xlabel|ylabel|fprintf|disp|zeros|ones|eye|figure|clc|clear)\s*\(", 0.40, "MATLAB builtin");
        Match("matlab", @"^\s*%\s+\S+", 0.22, "% comment");
        Match("matlab", @"^\s*end\s*;?\s*$", 0.18, "end");
        Match("matlab", @"^\s*elseif\s+", 0.35, "elseif");

        // --- C# ---
        Match("csharp", @"^\s*using\s+System(\.[A-Za-z0-9_]+)*\s*;", 0.65, "using System;");
        Match("csharp", @"^\s*namespace\s+[A-Za-z_][\w\.]*\s*[;{]", 0.55, "namespace");
        Match("csharp", @"\b(public|internal|private)\s+(sealed\s+|static\s+|partial\s+|abstract\s+)?(class|record|struct|interface)\s+[A-Za-z_]\w*", 0.52, "C# type decl");
        Match("csharp", @"\basync\s+Task(<[^>]+>)?\b", 0.55, "async Task");
        Match("csharp", @"\bConsole\.(WriteLine|Write)\s*\(", 0.50, "Console.WriteLine");
        Match("csharp", @"\{\s*get;\s*(set;|init;)\s*\}", 0.52, "{ get; set; }");
        Match("csharp", @"\b(IEnumerable|IReadOnlyList|Dictionary|StringComparison|CancellationToken)\b", 0.42, "BCL type");
        Match("csharp", @"^\s*#region\b", 0.35, "#region");

        // --- C / C++ ---
        Match("cpp", @"^\s*#include\s+[<""][^"">\n]+[>""]", 0.72, "#include");
        Match("cpp", @"\bstd::[A-Za-z_]\w*", 0.60, "std::");
        Match("cpp", @"\bint\s+main\s*\(", 0.58, "int main(");
        Match("cpp", @"\b(nullptr|constexpr|template\s*<|unique_ptr|shared_ptr|printf\s*\(|malloc\s*\()", 0.48, "C/C++ idiom");
        Match("cpp", @"^\s*#(define|ifdef|ifndef|pragma\s+once)\b", 0.45, "C preprocessor");

        // --- TypeScript ---
        Match("typescript", @"^\s*(export\s+)?interface\s+[A-Za-z_]\w*(\s+extends\s+[^{]+)?\s*\{", 0.62, "interface");
        Match("typescript", @"^\s*(export\s+)?type\s+[A-Za-z_]\w*(<[^>]+>)?\s*=", 0.58, "type alias");
        Match("typescript", @"\b(const|let)\s+[A-Za-z_]\w*\s*:\s*(string|number|boolean|Record<|Array<|Promise<|[A-Z]\w*)", 0.52, "TS type annotation");
        Match("typescript", @"\)\s*:\s*(Promise<|void|string|number|boolean|unknown|never|[A-Z]\w*)\s*(\{|=>)", 0.48, "TS return type");
        Match("typescript", @"\b(readonly|keyof|as\s+const|implements)\b", 0.32, "TS keyword");

        // --- JavaScript ---
        Match("javascript", @"\bconsole\.(log|warn|error|info)\s*\(", 0.46, "console.log");
        Match("javascript", @"\b(const|let|var)\s+[A-Za-z_$]\w*\s*=\s*", 0.30, "const/let decl");
        Match("javascript", @"^\s*(export\s+(default\s+)?)?(async\s+)?function\s+[A-Za-z_$]\w*\s*\(", 0.45, "function decl");
        Match("javascript", @"^\s*import\s+.*\s+from\s+[""'][^""']+[""']", 0.42, "ES import");
        Match("javascript", @"\b(module\.exports|require\s*\(|document\.querySelector|window\.)", 0.55, "JS runtime API");
        Match("javascript", @"=>\s*\{", 0.25, "arrow function");

        // --- Java ---
        Match("java", @"^\s*package\s+[a-z][\w\.]*\s*;", 0.50, "java package");
        Match("java", @"^\s*import\s+java\.[A-Za-z0-9_\.\*]+\s*;", 0.68, "import java.*");
        Match("java", @"\bpublic\s+static\s+void\s+main\s*\(\s*String", 0.78, "Java main");
        Match("java", @"\bSystem\.out\.println\s*\(", 0.68, "System.out.println");
        Match("java", @"^\s*@Override\b", 0.35, "@Override");

        // --- Kotlin ---
        Match("kotlin", @"^\s*(suspend\s+|override\s+|private\s+|public\s+)?fun\s+[A-Za-z_]\w*\s*\(", 0.62, "fun decl");
        Match("kotlin", @"\bdata\s+class\s+[A-Za-z_]\w*\s*\(", 0.72, "data class");
        Match("kotlin", @"\b(val|var)\s+[A-Za-z_]\w*\s*:\s*(String|Int|Double|Boolean|List<)", 0.45, "val/var typed");
        Match("kotlin", @"\b(listOf|mutableListOf|mapOf|println)\s*\(", 0.35, "Kotlin stdlib");

        // --- Go ---
        Match("go", @"^\s*package\s+[a-z_][a-z0-9_]*\s*$", 0.55, "package");
        Match("go", @"^\s*func\s+(\([^)]+\)\s+)?[A-Za-z_]\w*\s*\(", 0.65, "func decl");
        Match("go", @"\bfmt\.(Println|Printf|Sprintf|Errorf)\s*\(", 0.65, "fmt.*");
        Match("go", @":=", 0.32, ":= short var");
        Match("go", @"^\s*type\s+[A-Za-z_]\w*\s+(struct|interface)\s*\{", 0.60, "Go struct/interface");

        // --- Rust ---
        Match("rust", @"^\s*(pub(\([^)]*\))?\s+)?(async\s+)?fn\s+[A-Za-z_]\w*\s*(<[^>]+>)?\s*\(", 0.68, "fn decl");
        Match("rust", @"\blet\s+mut\s+[A-Za-z_]\w*", 0.58, "let mut");
        Match("rust", @"\b(println!|format!|vec!|eprintln!)\s*\(", 0.65, "Rust macro!");
        Match("rust", @"^\s*(pub\s+)?(struct|enum|trait|impl)\s+[A-Za-z_]\w*", 0.55, "struct/impl");
        Match("rust", @"^\s*use\s+[a-z_]\w*::", 0.58, "use crate::");

        // --- SQL ---
        Match("sql", @"\bSELECT\b.+\bFROM\b", 0.68, "SELECT ... FROM", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        Match("sql", @"\b(CREATE\s+TABLE|ALTER\s+TABLE|DROP\s+TABLE|INSERT\s+INTO|DELETE\s+FROM)\b", 0.72, "SQL DDL/DML", RegexOptions.IgnoreCase);
        Match("sql", @"\b(INNER\s+JOIN|LEFT\s+JOIN|GROUP\s+BY|ORDER\s+BY|PRIMARY\s+KEY)\b", 0.45, "SQL clause", RegexOptions.IgnoreCase);

        // --- XML / AXAML vs HTML ---
        Match("xml", @"xmlns=""https://github\.com/avaloniaui""", 0.85, "Avalonia AXAML");
        Match("xml", @"^\s*<\?xml\b", 0.80, "<?xml");
        Match("xml", @"<(UserControl|Window|Project|PropertyGroup|ItemGroup)\b", 0.68, "XAML/MSBuild tag");
        Match("xml", @"\bxmlns:[a-z]+\s*=", 0.52, "xmlns prefix");

        Match("html", @"<!DOCTYPE\s+html>", 0.88, "<!DOCTYPE html>", RegexOptions.IgnoreCase);
        Match("html", @"<(html|head|body|div|span|section|article|script|style|table|form)\b[^>]*>", 0.62, "HTML tags", RegexOptions.IgnoreCase);
        Match("html", @"</(html|head|body|div|span|section|script|style)>", 0.42, "HTML closing tags", RegexOptions.IgnoreCase);

        // --- CSS ---
        Match("css", @"[.#a-zA-Z0-9_\-\s,\[\]=:]+\{\s*[a-z\-]+\s*:\s*[^;{}]+;", 0.65, "CSS rule block", RegexOptions.Singleline);
        Match("css", @"\b(display\s*:\s*(flex|grid|block|inline)|background-color\s*:|font-size\s*:|border-radius\s*:)", 0.52, "CSS properties");
        Match("css", @"@media\s*\(", 0.45, "@media");

        // --- PowerShell ---
        Match("powershell", @"\b(Write-Host|Write-Output|Get-ChildItem|Get-Content|Set-Content|ForEach-Object|Where-Object|Select-Object|Start-Process)\b", 0.72, "PowerShell cmdlet", RegexOptions.IgnoreCase);
        Match("powershell", @"\$env:[A-Za-z_]\w*", 0.65, "$env:");
        Match("powershell", @"\b-(eq|ne|gt|lt|ge|le|match|like|contains)\b", 0.42, "PS operator", RegexOptions.IgnoreCase);

        // --- Bash / Shell ---
        Match("bash", @"^#!\s*/(usr/)?bin/(env\s+)?(bash|sh|zsh)\b", 0.88, "shebang");
        Match("bash", @"^\s*(if\s+\[\[|fi\s*$|esac\s*$|export\s+[A-Z_][A-Z0-9_]*=)", 0.58, "bash syntax");
        Match("bash", @"\becho\s+[""'$]", 0.28, "echo");

        // --- TOML ---
        Match("toml", @"^\s*\[[A-Za-z0-9_\.\-]+\]\s*$", 0.45, "[toml-table]");
        Match("toml", @"^\s*[A-Za-z0-9_\-]+\s*=\s*(""|'|\[|true\b|false\b|\d+)", 0.35, "key = value");

        // --- YAML ---
        int yamlKeyLines = Regex.Matches(text, @"^[ \t]*[A-Za-z_][A-Za-z0-9_\-]*\s*:\s*(\S.*)?$", RegexOptions.Multiline).Count;
        int yamlListLines = Regex.Matches(text, @"^[ \t]*-\s+\S+", RegexOptions.Multiline).Count;
        if (yamlKeyLines >= 2 && !text.Contains('{') && !text.Contains(';'))
        {
            AddScore("yaml", Math.Min(0.68, 0.25 + yamlKeyLines * 0.14 + (yamlListLines > 0 ? 0.18 : 0)), $"{yamlKeyLines} YAML mappings");
        }

        // --- Markdown ---
        int mdHeadings = Regex.Matches(text, @"^#{1,4}\s+\S+", RegexOptions.Multiline).Count;
        bool hasFence = text.Contains("```", StringComparison.Ordinal);
        bool hasMdLink = Regex.IsMatch(text, @"\[[^\]]+\]\(https?://[^)]+\)");
        if (mdHeadings >= 1 && (hasFence || hasMdLink || mdHeadings >= 2))
        {
            AddScore("markdown", 0.62, "Markdown headings/fences");
        }

        // Disambiguation: TypeScript is a superset of JS — if TS signals exist, prefer TS over JS
        if (scores.TryGetValue("typescript", out double tsScore) && tsScore >= 0.45 && scores.ContainsKey("javascript"))
        {
            scores["typescript"] = tsScore + 0.15;
        }

        // Disambiguation: AXAML/XML vs HTML
        if (scores.TryGetValue("xml", out double xmlScore) && xmlScore >= 0.65 && scores.ContainsKey("html"))
        {
            scores["xml"] = xmlScore + 0.15;
        }

        if (scores.Count == 0)
        {
            return PlainResult;
        }

        var best = scores.OrderByDescending(kv => kv.Value).First();
        double confidence = Math.Clamp(best.Value, 0.0, 0.99);

        if (confidence < DefaultConfidenceThreshold || !Catalog.TryGetValue(best.Key, out var meta))
        {
            return new LanguageDetectionResult(
                "plain",
                Catalog["plain"].DisplayName,
                ".txt",
                confidence,
                signals.TryGetValue(best.Key, out var lowSig) ? lowSig : Array.Empty<string>());
        }

        return new LanguageDetectionResult(
            meta.Id,
            meta.DisplayName,
            meta.Ext,
            Math.Round(confidence, 2),
            signals.TryGetValue(meta.Id, out var matched) ? matched : Array.Empty<string>());
    }

    /// <summary>
    /// Non-destructive smart paste cleanup:
    /// normalizes CRLF/CR to LF, removes UTF-8 BOM and zero-width invisible characters,
    /// normalizes mixed leading tab/space indentation, and pretty-prints compact single-line JSON.
    /// </summary>
    public static string CleanPastedCodeNonDestructive(
        string rawPasted,
        string detectedExtension,
        out bool wasModified)
    {
        string input = rawPasted ?? string.Empty;
        if (input.Length == 0)
        {
            wasModified = false;
            return string.Empty;
        }

        string stripped = StripInvisibleControlChars(input)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

        string ext = string.IsNullOrWhiteSpace(detectedExtension)
            ? ".txt"
            : (detectedExtension.StartsWith('.') ? detectedExtension.ToLowerInvariant() : "." + detectedExtension.ToLowerInvariant());

        // Compact single-line JSON -> auto pretty-print preserving Chinese characters!
        if (ext == ".json")
        {
            string trimmed = stripped.Trim();
            int nlCount = trimmed.Count(c => c == '\n');
            if (nlCount <= 1 && trimmed.Length >= 20 && TryValidateJsonObjectOrArray(trimmed))
            {
                var fmt = CodeFormatterService.FormatJsonPureCSharp(trimmed);
                if (fmt.Succeeded)
                {
                    wasModified = !string.Equals(input, fmt.FormattedText, StringComparison.Ordinal);
                    return fmt.FormattedText;
                }
            }
        }

        // Normalize mixed leading indentation (tabs -> spaces) without damaging code semantics
        int tabWidth = ext is ".js" or ".jsx" or ".ts" or ".tsx" or ".json" or ".html" or ".css" or ".yml" or ".yaml" ? 2 : 4;
        string[] lines = stripped.Split('\n');
        var sb = new StringBuilder(stripped.Length + 16);

        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) sb.Append('\n');
            string line = lines[i].TrimEnd(' ', '\t');
            int leadingEnd = 0;
            int spaces = 0;
            while (leadingEnd < line.Length && (line[leadingEnd] == ' ' || line[leadingEnd] == '\t'))
            {
                if (line[leadingEnd] == ' ') spaces++;
                else spaces += tabWidth - (spaces % tabWidth);
                leadingEnd++;
            }

            if (leadingEnd > 0)
            {
                sb.Append(' ', spaces);
                sb.Append(line.AsSpan(leadingEnd));
            }
            else
            {
                sb.Append(line);
            }
        }

        string cleaned = sb.ToString();
        wasModified = !string.Equals(input, cleaned, StringComparison.Ordinal);
        return cleaned;
    }

    private static string StripInvisibleControlChars(string text)
    {
        if (text.IndexOfAny(['\uFEFF', '\u200B', '\u200C', '\u200D', '\u2060']) < 0)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is not ('\uFEFF' or '\u200B' or '\u200C' or '\u200D' or '\u2060'))
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    private static bool TryValidateJsonObjectOrArray(string trimmed)
    {
        try
        {
            using var doc = JsonDocument.Parse(trimmed, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            return doc.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
        }
        catch
        {
            return false;
        }
    }
}
