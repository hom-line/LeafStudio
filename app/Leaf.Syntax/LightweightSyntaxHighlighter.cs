// From Leaf Stem v5.4.0 (3cade0c), S6.61: the tokens go into a sink, so that a large file needs no list of strings.
using System.Text;
using System.Text.RegularExpressions;

namespace LeafStem.UI.Controls;

/// <summary>
/// Declarative multi-language syntax highlighter backed by <see cref="LanguageGrammarRegistry"/>.
/// Supports 20+ mainstream languages. <see cref="Tokenize"/> gives the tokens of a short text (plain above 2,000 lines);
/// the editor uses <see cref="Spans"/>, which has no such limit and runs off the interface thread.
/// </summary>
public static partial class LightweightSyntaxHighlighter
{
    public const int MaxHighlightLines = 2000;

    /// <summary>S6.61: {{{ in {{{ … a file can nest without end; deeper than this the rest is plain.</summary>
    private const int MaxDepth = 12;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    public static SyntaxLanguage DetectLanguage(string? filePathOrExt) =>
        LanguageGrammarRegistry.Resolve(filePathOrExt).Language;

    public static SyntaxHighlightResult Tokenize(string? content, string? filePathOrExt)
    {
        string text = (content ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        int lineCount = string.IsNullOrEmpty(text) ? 0 : text.Count(c => c == '\n') + 1;
        var def = LanguageGrammarRegistry.Resolve(filePathOrExt);

        if (def.Mode == GrammarTokenizerMode.Plain || lineCount > MaxHighlightLines)
        {
            return new SyntaxHighlightResult(
                Language: def.Language,
                Tokens: string.IsNullOrEmpty(text) ? Array.Empty<SyntaxToken>() : [new SyntaxToken(SyntaxTokenKind.Plain, text)],
                IsDegradedToPlainText: lineCount > MaxHighlightLines,
                LineCount: lineCount);
        }

        var tokens = new List<SyntaxToken>();
        Run(text, def, new TokenSink(tokens.Add));
        return new SyntaxHighlightResult(def.Language, tokens, IsDegradedToPlainText: false, LineCount: lineCount);
    }

    /// <summary>S6.61: what to colour, with positions in <paramref name="text"/> as it is (line ends are not changed).
    /// Empty for a language without rules, or when the rules take too long on this text.</summary>
    public static SyntaxSpans Spans(string text, string? filePathOrExt)
    {
        var def = LanguageGrammarRegistry.Resolve(filePathOrExt);
        if (def.Mode == GrammarTokenizerMode.Plain || text.Length == 0) return SyntaxSpans.Empty;
        var starts = new List<int>();
        var ends = new List<int>();
        var kinds = new List<SyntaxTokenKind>();
        int at = 0;
        var sink = new TokenSink(token =>
        {
            if (token.Kind != SyntaxTokenKind.Plain && token.Text.Length > 0)
            {
                starts.Add(at);
                ends.Add(at + token.Text.Length);
                kinds.Add(token.Kind);
            }
            at += token.Text.Length;
        });
        try { Run(SameLengthLines(text), def, sink); }
        catch (RegexMatchTimeoutException) { return SyntaxSpans.Empty; }
        return at == text.Length ? new SyntaxSpans([.. starts], [.. ends], [.. kinds]) : SyntaxSpans.Empty;
    }

    /// <summary>The rules look for \n; a lone \r (old files) ends a line too. The length stays.</summary>
    private static string SameLengthLines(string text)
    {
        bool lone = false;
        for (int i = text.IndexOf('\r'); i >= 0 && !lone; i = i + 1 < text.Length ? text.IndexOf('\r', i + 1) : -1) lone = i + 1 >= text.Length || text[i + 1] != '\n';
        return !lone ? text : string.Create(text.Length, text, static (to, from) =>
        {
            for (int i = 0; i < from.Length; i++) to[i] = from[i] == '\r' && (i + 1 >= from.Length || from[i + 1] != '\n') ? '\n' : from[i];
        });
    }

    private static void Run(string text, LanguageDefinition def, TokenSink tokens)
    {
        switch (def.Mode)
        {
            case GrammarTokenizerMode.Standard: TokenizeStandard(text, def, tokens); break;
            case GrammarTokenizerMode.Matlab: TokenizeMatlab(text, def, tokens); break;
            case GrammarTokenizerMode.Json: TokenizeJson(text, tokens); break;
            case GrammarTokenizerMode.XmlHtml: TokenizeXml(text, tokens); break;
            case GrammarTokenizerMode.Css: TokenizeCss(text, tokens); break;
            case GrammarTokenizerMode.Yaml: TokenizeYaml(text, tokens); break;
            case GrammarTokenizerMode.Toml: TokenizeToml(text, tokens); break;
            case GrammarTokenizerMode.Markdown: TokenizeMarkdown(text, tokens); break;
            default: tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, text)); break;
        }
    }

    private static void Inner(string text, LanguageDefinition def, TokenSink tokens)
    {
        if (tokens.Depth >= MaxDepth)
        {
            tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, text));
            return;
        }
        tokens.Depth++;
        TokenizeStandard(text, def, tokens);
        tokens.Depth--;
    }

    private static void TokenizeStandard(string text, LanguageDefinition def, TokenSink tokens)
    {
        var plainBuf = new StringBuilder();

        void FlushPlain()
        {
            if (plainBuf.Length > 0)
            {
                tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, plainBuf.ToString()));
                plainBuf.Clear();
            }
        }

        int i = 0;
        int n = text.Length;

        while (i < n)
        {
            char ch = text[i];

            // 1. Block comments (/* ... */ or <# ... #>)
            if (!string.IsNullOrEmpty(def.BlockCommentStart) &&
                !string.IsNullOrEmpty(def.BlockCommentEnd) &&
                StartsWithAt(text, i, def.BlockCommentStart))
            {
                FlushPlain();
                int end = text.IndexOf(def.BlockCommentEnd, i + def.BlockCommentStart.Length, StringComparison.Ordinal);
                end = end < 0 ? n : end + def.BlockCommentEnd.Length;
                tokens.Add(new SyntaxToken(SyntaxTokenKind.Comment, text[i..end]));
                i = end;
                continue;
            }

            // 2. Hash Preprocessor (#include, #define, #region, #pragma)
            if (def.SupportsHashPreprocessor && ch == '#' && IsLineStartAllowingWhitespace(text, i))
            {
                FlushPlain();
                int end = i + 1;
                while (end < n && (char.IsLetterOrDigit(text[end]) || text[end] == '_')) end++;
                tokens.Add(new SyntaxToken(SyntaxTokenKind.Preprocessor, text[i..end]));
                i = end;
                continue;
            }

            // 3. Line comments (//, #, --)
            if (!string.IsNullOrEmpty(def.LineCommentPrefix) && StartsWithAt(text, i, def.LineCommentPrefix))
            {
                FlushPlain();
                int lineEnd = text.IndexOf('\n', i);
                if (lineEnd < 0) lineEnd = n;
                tokens.Add(new SyntaxToken(SyntaxTokenKind.Comment, text[i..lineEnd]));
                i = lineEnd;
                continue;
            }

            // 4. Decorators / Annotations (@decorator)
            if (def.SupportsDecorators && ch == '@' && i + 1 < n && (char.IsLetter(text[i + 1]) || text[i + 1] == '_'))
            {
                FlushPlain();
                int end = i + 1;
                while (end < n && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '.')) end++;
                tokens.Add(new SyntaxToken(SyntaxTokenKind.Decorator, text[i..end]));
                i = end;
                continue;
            }

            // 5. Python f-string / r-string / triple-quoted strings
            if (def.SupportsPythonFString && IsPythonStringStart(text, i, out int pyPrefixLen, out bool isFString))
            {
                FlushPlain();
                i = ConsumePythonString(text, i, pyPrefixLen, isFString, def, tokens);
                continue;
            }

            // 6. C# interpolated strings ($"..." / $@"...")
            if (def.SupportsCSharpInterpolation && ch == '$' &&
                ((i + 1 < n && text[i + 1] == '"') || (i + 2 < n && text[i + 1] == '@' && text[i + 2] == '"')))
            {
                FlushPlain();
                int prefixLen = text[i + 1] == '@' ? 2 : 1;
                tokens.Add(new SyntaxToken(SyntaxTokenKind.InterpolationDelimiter, text[i..(i + prefixLen)]));
                i = ConsumeInterpolatedBraceString(text, i + prefixLen, '"', def, tokens, allowEscapes: prefixLen == 1);
                continue;
            }

            // 7. JS/TS template literal (`...${expr}...`)
            if (def.SupportsBacktickTemplate && ch == '`')
            {
                FlushPlain();
                i = ConsumeBacktickTemplate(text, i, def, tokens);
                continue;
            }

            // 8. Standard double-quoted string
            if (ch == '"')
            {
                FlushPlain();
                int end = ConsumeQuotedString(text, i, '"', allowMultiLine: false);
                tokens.Add(new SyntaxToken(SyntaxTokenKind.String, text[i..end]));
                i = end;
                continue;
            }

            // 9. Single-quoted string (disabled for Rust lifetimes like 'a)
            if (ch == '\'' && def.TreatSingleQuoteAsString)
            {
                FlushPlain();
                int end = ConsumeQuotedString(text, i, '\'', allowMultiLine: false);
                tokens.Add(new SyntaxToken(SyntaxTokenKind.String, text[i..end]));
                i = end;
                continue;
            }

            // 10. Dollar Variables ($var / ${var}) in PowerShell & Bash
            if (def.SupportsDollarVariables && ch == '$' && i + 1 < n && (char.IsLetter(text[i + 1]) || text[i + 1] is '_' or '{'))
            {
                FlushPlain();
                int end = i + 1;
                if (text[end] == '{')
                {
                    int close = text.IndexOf('}', end + 1);
                    end = close >= 0 ? close + 1 : n;
                }
                else
                {
                    while (end < n && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or ':')) end++;
                }

                tokens.Add(new SyntaxToken(SyntaxTokenKind.Variable, text[i..end]));
                i = end;
                continue;
            }

            // 11. Numbers (decimal & hex 0x...)
            if (char.IsDigit(ch) && (i == 0 || !char.IsLetterOrDigit(text[i - 1]) && text[i - 1] != '_'))
            {
                FlushPlain();
                int start = i++;
                if (ch == '0' && i < n && text[i] is 'x' or 'X')
                {
                    i++;
                    while (i < n && (Uri.IsHexDigit(text[i]) || text[i] == '_')) i++;
                }
                else
                {
                    while (i < n && (char.IsDigit(text[i]) || text[i] is '.' or '_' or 'e' or 'E' or 'f' or 'F' or 'd' or 'D' or 'm' or 'M' or 'l' or 'L' or 'u' or 'U' or 'j')) i++;
                }

                tokens.Add(new SyntaxToken(SyntaxTokenKind.Number, text[start..i]));
                continue;
            }

            // 12. Identifiers / Keywords / Types / Functions / Rust Macros
            if (char.IsLetter(ch) || ch == '_')
            {
                FlushPlain();
                int start = i++;
                while (i < n && (char.IsLetterOrDigit(text[i]) || text[i] == '_' || (def.Language == SyntaxLanguage.PowerShell && text[i] == '-')))
                {
                    i++;
                }

                // Rust macro invocation (e.g. println!, vec!)
                if (def.SupportsRustMacros && i < n && text[i] == '!')
                {
                    i++;
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.FunctionName, text[start..i]));
                    continue;
                }

                string word = text[start..i];
                bool followedByParen = i < n && text[i] == '(';

                if (def.ControlKeywords.Contains(word))
                {
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.ControlKeyword, word));
                }
                else if (def.Keywords.Contains(word))
                {
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.Keyword, word));
                }
                else if (def.BuiltInTypes.Contains(word))
                {
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.TypeName, word));
                }
                else if (def.BuiltInFunctions.Contains(word) || followedByParen)
                {
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.FunctionName, word));
                }
                else if (!def.CaseInsensitiveKeywords && word.Length > 1 && char.IsUpper(word[0]) && word.Any(char.IsLower))
                {
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.TypeName, word));
                }
                else
                {
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, word));
                }

                continue;
            }

            plainBuf.Append(ch);
            i++;
        }

        FlushPlain();
    }

    private static bool IsPythonStringStart(string text, int idx, out int prefixLen, out bool isFString)
    {
        prefixLen = 0;
        isFString = false;
        int n = text.Length;
        int p = idx;
        while (p < n && p - idx < 2 && text[p] is 'f' or 'F' or 'r' or 'R' or 'b' or 'B' or 'u' or 'U')
        {
            if (text[p] is 'f' or 'F') isFString = true;
            p++;
        }

        if (p < n && (text[p] == '"' || text[p] == '\''))
        {
            prefixLen = p - idx;
            return true;
        }

        return false;
    }

    private static int ConsumePythonString(
        string text,
        int startIdx,
        int prefixLen,
        bool isFString,
        LanguageDefinition def,
        TokenSink tokens)
    {
        int quoteIdx = startIdx + prefixLen;
        char quote = text[quoteIdx];
        bool isTriple = quoteIdx + 2 < text.Length && text[quoteIdx + 1] == quote && text[quoteIdx + 2] == quote;

        if (isFString && !isTriple)
        {
            if (prefixLen > 0)
            {
                tokens.Add(new SyntaxToken(SyntaxTokenKind.InterpolationDelimiter, text[startIdx..quoteIdx]));
            }

            return ConsumeInterpolatedBraceString(text, quoteIdx, quote, def, tokens, allowEscapes: true);
        }

        int i = quoteIdx + (isTriple ? 3 : 1);
        int n = text.Length;
        while (i < n)
        {
            if (!isTriple && text[i] == '\n') break;
            if (text[i] == '\\' && i + 1 < n) { i += 2; continue; }
            if (isTriple)
            {
                if (i + 2 < n && text[i] == quote && text[i + 1] == quote && text[i + 2] == quote)
                {
                    i += 3;
                    break;
                }
            }
            else if (text[i] == quote)
            {
                i++;
                break;
            }

            i++;
        }

        tokens.Add(new SyntaxToken(SyntaxTokenKind.String, text[startIdx..i]));
        return i;
    }

    private static int ConsumeInterpolatedBraceString(
        string text,
        int quoteStart,
        char quote,
        LanguageDefinition def,
        TokenSink tokens,
        bool allowEscapes)
    {
        int n = text.Length;
        int segStart = quoteStart;
        int i = quoteStart + 1;

        while (i < n && text[i] != '\n')
        {
            if (allowEscapes && text[i] == '\\' && i + 1 < n) { i += 2; continue; }

            if (text[i] == '{')
            {
                if (i + 1 < n && text[i + 1] == '{') { i += 2; continue; } // Escaped {{
                if (i > segStart) tokens.Add(new SyntaxToken(SyntaxTokenKind.String, text[segStart..i]));
                tokens.Add(new SyntaxToken(SyntaxTokenKind.InterpolationDelimiter, "{"));
                i++;

                int exprStart = i;
                int depth = 1;
                while (i < n && text[i] != '\n' && depth > 0)
                {
                    if (text[i] == '{') depth++;
                    else if (text[i] == '}') depth--;
                    if (depth > 0) i++;
                }

                if (i > exprStart)
                {
                    Inner(text[exprStart..i], def, tokens);
                }

                if (i < n && text[i] == '}')
                {
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.InterpolationDelimiter, "}"));
                    i++;
                }

                segStart = i;
                continue;
            }

            if (text[i] == quote)
            {
                i++;
                break;
            }

            i++;
        }

        if (i > segStart)
        {
            tokens.Add(new SyntaxToken(SyntaxTokenKind.String, text[segStart..i]));
        }

        return i;
    }

    private static int ConsumeBacktickTemplate(string text, int startIdx, LanguageDefinition def, TokenSink tokens)
    {
        int n = text.Length;
        int segStart = startIdx;
        int i = startIdx + 1;

        while (i < n)
        {
            if (text[i] == '\\' && i + 1 < n) { i += 2; continue; }
            if (text[i] == '$' && i + 1 < n && text[i + 1] == '{')
            {
                if (i > segStart) tokens.Add(new SyntaxToken(SyntaxTokenKind.String, text[segStart..i]));
                tokens.Add(new SyntaxToken(SyntaxTokenKind.InterpolationDelimiter, "${"));
                i += 2;

                int exprStart = i;
                int depth = 1;
                while (i < n && depth > 0)
                {
                    if (text[i] == '{') depth++;
                    else if (text[i] == '}') depth--;
                    if (depth > 0) i++;
                }

                if (i > exprStart)
                {
                    Inner(text[exprStart..i], def, tokens);
                }

                if (i < n && text[i] == '}')
                {
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.InterpolationDelimiter, "}"));
                    i++;
                }

                segStart = i;
                continue;
            }

            if (text[i] == '`')
            {
                i++;
                break;
            }

            i++;
        }

        if (i > segStart)
        {
            tokens.Add(new SyntaxToken(SyntaxTokenKind.String, text[segStart..i]));
        }

        return i;
    }

    private static int ConsumeQuotedString(string text, int startIdx, char quote, bool allowMultiLine)
    {
        int i = startIdx + 1;
        int n = text.Length;
        while (i < n)
        {
            if (!allowMultiLine && text[i] == '\n') break;
            if (text[i] == '\\' && i + 1 < n) { i += 2; continue; }
            if (text[i] == quote) { i++; break; }
            i++;
        }

        return i;
    }
}
