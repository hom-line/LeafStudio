using LeafStem.UI.Controls;

namespace Leaf.Blocks;

/// <summary>S6.5 B8 A (V5.5 section 6.3, NOTE-04): which programming language a code block is, tried in this order:
/// the language a person chose (1.0), the file name's extension (0.95), a Markdown fence's tag (0.9), then features
/// of the text (at most 0.8). Nothing found is plaintext (0). It only reads the text: it never runs, compiles or
/// changes the code. S6.83k (K1 A): the rules moved to Leaf.Syntax (CodeGuesser), shared with the notes centre.</summary>
public static class CodeLanguage
{
    public const string PlainText = CodeGuesser.PlainText;

    /// <summary>The language of <paramref name="code"/>. A person's choice (also "plaintext") always wins; then the
    /// file name; then a fence tag on the first line; then the text's features.</summary>
    public static LanguageGuess Detect(string code, string? manual = null, string? fileName = null)
    {
        var g = CodeGuesser.Detect(code, manual, fileName);
        return new LanguageGuess(g.Language, (LanguageSource)(int)g.Source, g.Confidence);
    }
}
