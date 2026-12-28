// From Leaf Stem v5.4.0 (3cade0c), S6.61.

namespace LeafStem.UI.Controls;

public enum SyntaxLanguage
{
    Plain,
    Python,
    Matlab,
    CSharp,
    Cpp,
    TypeScript,
    JavaScript,
    Java,
    Kotlin,
    Go,
    Rust,
    Html,
    Css,
    XmlAxaml,
    Sql,
    PowerShell,
    Bash,
    Yaml,
    Toml,
    Json,
    Markdown
}

public enum SyntaxTokenKind
{
    Plain,
    Keyword,
    ControlKeyword,
    TypeName,
    FunctionName,
    BuiltinFunction,
    Decorator,
    Preprocessor,
    InterpolationDelimiter,
    String,
    MatlabString,
    Comment,
    SectionHeader,
    Number,
    PropertyKey,
    TagName,
    AttributeName,
    Variable,
    Heading,
    Bold,
    InlineCode
}

public sealed record SyntaxToken(SyntaxTokenKind Kind, string Text);

public sealed record SyntaxHighlightResult(
    SyntaxLanguage Language,
    IReadOnlyList<SyntaxToken> Tokens,
    bool IsDegradedToPlainText,
    int LineCount);

internal enum GrammarTokenizerMode
{
    Plain,
    Standard,
    Matlab,
    Json,
    XmlHtml,
    Css,
    Yaml,
    Toml,
    Markdown
}
