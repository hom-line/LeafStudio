// From Leaf Stem v5.4.0 (3cade0c), S6.61: the tokens go into a sink, so that a large file needs no list of strings.
using System.Text;
using System.Text.RegularExpressions;

namespace LeafStem.UI.Controls;

public static partial class LightweightSyntaxHighlighter
{
    private static readonly Regex JsonTokenRegex = new(
        @"(?<key>""(?:\\.|[^""\\\n])*""(?=\s*:))|(?<string>""(?:\\.|[^""\\\n])*"")|(?<bool>\b(?:true|false|null)\b)|(?<number>-?\b\d+(?:\.\d+)?(?:[eE][+-]?\d+)?\b)",
        RegexOptions.Compiled, Patience);

    private static readonly Regex XmlTokenRegex = new(
        @"(?<comment><!--[\s\S]*?-->)|(?<string>""[^""\n]*""|'[^'\n]*')|(?<tag></?[A-Za-z_][A-Za-z0-9_.:-]*)|(?<attr>\b[A-Za-z_][A-Za-z0-9_.:-]*(?=\s*=))",
        RegexOptions.Compiled, Patience);

    private static readonly Regex CssTokenRegex = new(
        @"(?<comment>/\*[\s\S]*?\*/|//[^\n]*)|(?<string>""[^""\n]*""|'[^'\n]*')|(?<prop>[A-Za-z-][A-Za-z0-9-]*(?=\s*:))|(?<number>-?\b\d+(?:\.\d+)?(?:px|em|rem|%|vh|vw|s|ms|deg)?\b|#[0-9A-Fa-f]{3,8}\b)|(?<tag>[.#@][A-Za-z_-][A-Za-z0-9_-]*)",
        RegexOptions.Compiled, Patience);

    private static readonly Regex MarkdownInlineRegex = new(
        @"(?<code>`[^`\n]+`)|(?<bold>\*\*[^*\n]+\*\*)",
        RegexOptions.Compiled, Patience);

    private static void TokenizeMatlab(string text, LanguageDefinition def, TokenSink tokens)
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

            // %{ ... %} block comment
            if (ch == '%' && i + 1 < n && text[i + 1] == '{')
            {
                FlushPlain();
                int end = text.IndexOf("%}", i + 2, StringComparison.Ordinal);
                end = end < 0 ? n : end + 2;
                tokens.Add(new SyntaxToken(SyntaxTokenKind.Comment, text[i..end]));
                i = end;
                continue;
            }

            // % line comment or %% bold section header
            if (ch == '%')
            {
                FlushPlain();
                int lineEnd = text.IndexOf('\n', i);
                if (lineEnd < 0) lineEnd = n;
                string commentText = text[i..lineEnd];
                bool isSection = commentText.StartsWith("%%", StringComparison.Ordinal);
                tokens.Add(new SyntaxToken(isSection ? SyntaxTokenKind.SectionHeader : SyntaxTokenKind.Comment, commentText));
                i = lineEnd;
                continue;
            }

            // Double-quoted MATLAB string ("...")
            if (ch == '"')
            {
                FlushPlain();
                int start = i++;
                while (i < n && text[i] != '\n')
                {
                    if (text[i] == '"')
                    {
                        if (i + 1 < n && text[i + 1] == '"') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                tokens.Add(new SyntaxToken(SyntaxTokenKind.MatlabString, text[start..i]));
                continue;
            }

            // Single quote: transpose operator vs MATLAB char vector ('...')
            if (ch == '\'')
            {
                bool isTranspose = i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] is '_' or ')' or ']' or '}' or '.');
                if (isTranspose)
                {
                    plainBuf.Append(ch);
                    i++;
                    continue;
                }

                FlushPlain();
                int start = i++;
                while (i < n && text[i] != '\n')
                {
                    if (text[i] == '\'')
                    {
                        if (i + 1 < n && text[i + 1] == '\'') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                tokens.Add(new SyntaxToken(SyntaxTokenKind.MatlabString, text[start..i]));
                continue;
            }

            if (char.IsDigit(ch) && (i == 0 || !char.IsLetterOrDigit(text[i - 1]) && text[i - 1] != '_'))
            {
                FlushPlain();
                int start = i++;
                while (i < n && (char.IsDigit(text[i]) || text[i] is '.' or 'e' or 'E' or 'i' or 'j')) i++;
                tokens.Add(new SyntaxToken(SyntaxTokenKind.Number, text[start..i]));
                continue;
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                FlushPlain();
                int start = i++;
                while (i < n && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                string word = text[start..i];

                if (def.ControlKeywords.Contains(word) || def.Keywords.Contains(word))
                {
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.Keyword, word));
                }
                else if (def.BuiltInFunctions.Contains(word))
                {
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.FunctionName, word));
                }
                else if (def.BuiltInTypes.Contains(word))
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

    private static void TokenizeJson(string text, TokenSink tokens)
    {
        int cursor = 0;
        foreach (Match m in JsonTokenRegex.Matches(text))
        {
            if (m.Index > cursor) tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, text[cursor..m.Index]));
            if (m.Groups["key"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.PropertyKey, m.Value));
            else if (m.Groups["string"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.String, m.Value));
            else if (m.Groups["bool"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.Keyword, m.Value));
            else if (m.Groups["number"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.Number, m.Value));
            cursor = m.Index + m.Length;
        }
        if (cursor < text.Length) tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, text[cursor..]));
    }

    private static void TokenizeXml(string text, TokenSink tokens)
    {
        int cursor = 0;
        foreach (Match m in XmlTokenRegex.Matches(text))
        {
            if (m.Index > cursor) tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, text[cursor..m.Index]));
            if (m.Groups["comment"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.Comment, m.Value));
            else if (m.Groups["string"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.String, m.Value));
            else if (m.Groups["tag"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.TagName, m.Value));
            else if (m.Groups["attr"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.AttributeName, m.Value));
            cursor = m.Index + m.Length;
        }
        if (cursor < text.Length) tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, text[cursor..]));
    }

    private static void TokenizeCss(string text, TokenSink tokens)
    {
        int cursor = 0;
        foreach (Match m in CssTokenRegex.Matches(text))
        {
            if (m.Index > cursor) tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, text[cursor..m.Index]));
            if (m.Groups["comment"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.Comment, m.Value));
            else if (m.Groups["string"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.String, m.Value));
            else if (m.Groups["prop"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.PropertyKey, m.Value));
            else if (m.Groups["number"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.Number, m.Value));
            else if (m.Groups["tag"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.TagName, m.Value));
            cursor = m.Index + m.Length;
        }
        if (cursor < text.Length) tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, text[cursor..]));
    }

    private static void TokenizeYaml(string text, TokenSink tokens)
    {
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            int commentIdx = line.IndexOf('#');
            string codePart = commentIdx >= 0 ? line[..commentIdx] : line;

            int colonIdx = codePart.IndexOf(':');
            if (colonIdx > 0)
            {
                tokens.Add(new SyntaxToken(SyntaxTokenKind.PropertyKey, codePart[..colonIdx]));
                tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, ":"));
                string val = codePart[(colonIdx + 1)..];
                string trimmedVal = val.Trim();
                if (trimmedVal is "true" or "false" or "null")
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.Keyword, val));
                else if (double.TryParse(trimmedVal, out _))
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.Number, val));
                else          // S6.61: also when it is only blanks, or every colour after it is in the wrong place
                    tokens.Add(new SyntaxToken(trimmedVal.Length > 0 ? SyntaxTokenKind.String : SyntaxTokenKind.Plain, val));
            }
            else if (codePart.Length > 0)
            {
                tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, codePart));
            }

            if (commentIdx >= 0) tokens.Add(new SyntaxToken(SyntaxTokenKind.Comment, line[commentIdx..]));
            if (i < lines.Length - 1) tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, "\n"));
        }
    }

    private static void TokenizeToml(string text, TokenSink tokens)
    {
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith('#'))
            {
                tokens.Add(new SyntaxToken(SyntaxTokenKind.Comment, line));
            }
            else if (trimmed.StartsWith('[') && trimmed.TrimEnd().EndsWith(']'))
            {
                tokens.Add(new SyntaxToken(SyntaxTokenKind.TagName, line));
            }
            else
            {
                int eq = line.IndexOf('=');
                if (eq > 0)
                {
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.PropertyKey, line[..eq]));
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, "="));
                    string rhs = line[(eq + 1)..];
                    string rhsTrim = rhs.Trim();
                    if (rhsTrim is "true" or "false") tokens.Add(new SyntaxToken(SyntaxTokenKind.Keyword, rhs));
                    else if (double.TryParse(rhsTrim, out _)) tokens.Add(new SyntaxToken(SyntaxTokenKind.Number, rhs));
                    else tokens.Add(new SyntaxToken(SyntaxTokenKind.String, rhs));
                }
                else
                {
                    tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, line));
                }
            }

            if (i < lines.Length - 1) tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, "\n"));
        }
    }

    private static void TokenizeMarkdown(string text, TokenSink tokens)
    {
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("# ", StringComparison.Ordinal) ||
                trimmed.StartsWith("## ", StringComparison.Ordinal) ||
                trimmed.StartsWith("### ", StringComparison.Ordinal))
            {
                tokens.Add(new SyntaxToken(SyntaxTokenKind.Heading, line));
            }
            else
            {
                int cursor = 0;
                foreach (Match m in MarkdownInlineRegex.Matches(line))
                {
                    if (m.Index > cursor) tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, line[cursor..m.Index]));
                    if (m.Groups["code"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.InlineCode, m.Value));
                    else if (m.Groups["bold"].Success) tokens.Add(new SyntaxToken(SyntaxTokenKind.Bold, m.Value));
                    cursor = m.Index + m.Length;
                }
                if (cursor < line.Length) tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, line[cursor..]));
            }
            if (i < lines.Length - 1) tokens.Add(new SyntaxToken(SyntaxTokenKind.Plain, "\n"));
        }
    }

    private static bool StartsWithAt(string text, int index, string prefix) =>
        index + prefix.Length <= text.Length &&
        string.Compare(text, index, prefix, 0, prefix.Length, StringComparison.Ordinal) == 0;

    private static bool IsLineStartAllowingWhitespace(string text, int index)
    {
        int p = index - 1;
        while (p >= 0 && text[p] != '\n')
        {
            if (text[p] is not (' ' or '\t')) return false;
            p--;
        }

        return true;
    }
}
