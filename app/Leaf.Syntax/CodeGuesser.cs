using System.Text.RegularExpressions;

namespace LeafStem.UI.Controls;

// S6.83k (K1 A): moved here from Leaf.Blocks (which keeps CodeLanguage as a forwarder); here it is CodeGuesser, outside
// the Leaf.* namespaces, which the older projects only see through the leafcore alias. Leaf.Blocks compiles this same
// file in, as internal types (LEAF_BLOCKS_COPY), so it needs no reference to Leaf.Syntax (BC12).
#if LEAF_BLOCKS_COPY
#pragma warning disable CA1050
internal enum CodeGuessSource { Manual, Extension, Fence, Content, None }
internal sealed record CodeGuess(string Language, CodeGuessSource Source, double Confidence);
internal static partial class CodeGuesser
#else
/// <summary>Where a code language came from, in the order they are tried (the same order as Leaf.Blocks.LanguageSource).</summary>
public enum CodeGuessSource { Manual, Extension, Fence, Content, None }

public sealed record CodeGuess(string Language, CodeGuessSource Source, double Confidence);

/// <summary>S6.5 B8 A (V5.5 section 6.3, NOTE-04): which programming language a code block is, tried in this order:
/// the language a person chose (1.0), the file name's extension (0.95), a Markdown fence's tag (0.9), then features
/// of the text (at most 0.8). Nothing found is plaintext (0). It only reads the text: it never runs, compiles or
/// changes the code.</summary>
public static partial class CodeGuesser
#endif
{
    public const string PlainText = "plaintext";

    private static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "csharp", [".py"] = "python", [".js"] = "javascript", [".mjs"] = "javascript", [".ts"] = "typescript",
        [".tsx"] = "typescript", [".jsx"] = "javascript", [".java"] = "java", [".c"] = "c", [".h"] = "c", [".cpp"] = "cpp",
        [".hpp"] = "cpp", [".cc"] = "cpp", [".go"] = "go", [".rs"] = "rust", [".rb"] = "ruby", [".php"] = "php",
        [".sql"] = "sql", [".sh"] = "bash", [".bash"] = "bash", [".ps1"] = "powershell", [".bat"] = "batch", [".cmd"] = "batch",
        [".json"] = "json", [".xml"] = "xml", [".xaml"] = "xml", [".axaml"] = "xml", [".csproj"] = "xml", [".svg"] = "xml",
        [".html"] = "html", [".htm"] = "html", [".css"] = "css", [".md"] = "markdown", [".yaml"] = "yaml", [".yml"] = "yaml",
        [".toml"] = "toml", [".ini"] = "ini", [".tex"] = "latex", [".kt"] = "kotlin", [".swift"] = "swift", [".lua"] = "lua",
        [".r"] = "r", [".m"] = "matlab", [".txt"] = PlainText,
    };

    /// <summary>The fence tags that mean another name for a language.</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cs"] = "csharp", ["c#"] = "csharp", ["py"] = "python", ["js"] = "javascript", ["ts"] = "typescript", ["sh"] = "bash",
        ["shell"] = "bash", ["ps"] = "powershell", ["ps1"] = "powershell", ["c++"] = "cpp", ["yml"] = "yaml", ["text"] = PlainText,
        ["txt"] = PlainText, ["md"] = "markdown", ["tex"] = "latex",
    };

    [GeneratedRegex(@"^\s*(`{3,}|~{3,})\s*([^\s`]+)")]
    private static partial Regex FenceTag();

    /// <summary>One feature: the language, how sure it makes us, and the pattern (multiline).</summary>
    private static readonly (string Language, double Confidence, Regex Pattern)[] Features =
    [
        ("csharp", 0.8, new Regex(@"^\s*(using\s+System|namespace\s+[\w.]+\s*[;{]|public\s+(sealed\s+|static\s+)*(class|record|interface)\s)", RegexOptions.Multiline)),
        ("python", 0.75, new Regex(@"^\s*(def\s+\w+\(.*\)\s*(->\s*[\w\[\], .]+)?:\s*$|import\s+\w+$|from\s+[\w.]+\s+import\s)", RegexOptions.Multiline)),
        ("json", 0.7, new Regex(@"\A\s*[\{\[]\s*(""[^""]*""\s*:|[\{\[""\d])", RegexOptions.None)),
        ("html", 0.7, new Regex(@"\A\s*<(!doctype\s+html|html[\s>])", RegexOptions.IgnoreCase)),
        ("xml", 0.65, new Regex(@"\A\s*<\?xml\s", RegexOptions.None)),
        ("sql", 0.65, new Regex(@"^\s*(SELECT\s.+\sFROM\s|CREATE\s+TABLE\s|INSERT\s+INTO\s)", RegexOptions.Multiline | RegexOptions.IgnoreCase)),
        ("bash", 0.7, new Regex(@"\A#!\s*/(usr/)?bin/(env\s+)?(ba)?sh", RegexOptions.None)),
        ("python", 0.7, new Regex(@"\A#!\s*/(usr/)?bin/(env\s+)?python", RegexOptions.None)),
        ("powershell", 0.6, new Regex(@"^\s*(param\s*\(|\$\w+\s*=\s*Get-\w+|Write-(Host|Output)\s)", RegexOptions.Multiline | RegexOptions.IgnoreCase)),
        ("javascript", 0.55, new Regex(@"^\s*(const|let)\s+\w+\s*=\s*(require\(|\(.*\)\s*=>|function\b)|^\s*console\.log\(", RegexOptions.Multiline)),
        ("cpp", 0.6, new Regex(@"^\s*#include\s*<(iostream|vector|string|memory)>", RegexOptions.Multiline)),
        ("c", 0.55, new Regex(@"^\s*#include\s*<(stdio|stdlib|string)\.h>", RegexOptions.Multiline)),
    ];

    /// <summary>The language of <paramref name="code"/>. A person's choice (also "plaintext") always wins; then the
    /// file name; then a fence tag on the first line; then the text's features.</summary>
    public static CodeGuess Detect(string code, string? manual = null, string? fileName = null)
    {
        if (manual is { } m && LanguageId().IsMatch(m)) return new CodeGuess(Normal(m), CodeGuessSource.Manual, 1.0);
        if (fileName is not null)
        {
            string ext = Path.GetExtension(fileName);
            if (ext.Length > 0 && Extensions.TryGetValue(ext, out var byExt)) return new CodeGuess(byExt, CodeGuessSource.Extension, 0.95);
        }
        code ??= "";
        if (FenceTag().Match(code) is { Success: true } fence)
        {
            string tag = Normal(fence.Groups[2].Value);
            if (LanguageId().IsMatch(tag)) return new CodeGuess(tag, CodeGuessSource.Fence, 0.9);
        }
        string sample = code.Length > 20_000 ? code[..20_000] : code;
        foreach (var (language, confidence, pattern) in Features)
            if (pattern.IsMatch(sample)) return new CodeGuess(language, CodeGuessSource.Content, confidence);
        return new CodeGuess(PlainText, CodeGuessSource.None, 0);
    }

    private static string Normal(string tag)
    {
        string t = tag.Trim().ToLowerInvariant();
        return Aliases.TryGetValue(t, out var real) ? real : t;
    }

    /// <summary>S6.83k (K1 A): the same rule as BlockKinds' language field (a copy, since this assembly does not know Leaf.Blocks).</summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9+#._-]{0,31}$")]
    internal static partial Regex LanguageId();
}
