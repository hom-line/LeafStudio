// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Engine.CodeIntel;

public sealed record BracketMatchResult(
    bool HasBracketAtCaret,
    bool IsMatched,
    int AnchorIndex,
    int MatchingIndex);

/// <summary>
/// Pure C# bracket-matching, auto-closing, selection wrapping, smart over-type, and empty-pair backspace helper.
/// </summary>
public static class BracketHelper
{
    public static BracketMatchResult FindMatchingBracket(string? text, int caretIndex)
    {
        if (string.IsNullOrEmpty(text))
        {
            return new BracketMatchResult(false, false, -1, -1);
        }

        int len = text.Length;
        int pos = Math.Clamp(caretIndex, 0, len);

        // Prefer bracket immediately before caret, then bracket immediately at caret
        int anchor = -1;
        if (pos > 0 && IsBracket(text[pos - 1]))
        {
            anchor = pos - 1;
        }
        else if (pos < len && IsBracket(text[pos]))
        {
            anchor = pos;
        }

        if (anchor < 0)
        {
            return new BracketMatchResult(false, false, -1, -1);
        }

        char ch = text[anchor];
        bool forward = ch is '(' or '[' or '{';
        char target = GetCounterpart(ch);
        int depth = 0;

        if (forward)
        {
            for (int i = anchor; i < len; i++)
            {
                if (text[i] == ch) depth++;
                else if (text[i] == target)
                {
                    depth--;
                    if (depth == 0)
                    {
                        return new BracketMatchResult(true, true, anchor, i);
                    }
                }
            }
        }
        else
        {
            for (int i = anchor; i >= 0; i--)
            {
                if (text[i] == ch) depth++;
                else if (text[i] == target)
                {
                    depth--;
                    if (depth == 0)
                    {
                        return new BracketMatchResult(true, true, anchor, i);
                    }
                }
            }
        }

        return new BracketMatchResult(true, false, anchor, -1);
    }

    public static (bool Handled, string UpdatedText, int NewSelectionStart, int NewSelectionEnd) TryHandleAutoCloseInput(
        string text,
        int selectionStart,
        int selectionEnd,
        char typedChar)
    {
        string safe = text ?? string.Empty;
        int start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, safe.Length);
        int end = Math.Clamp(Math.Max(selectionStart, selectionEnd), start, safe.Length);
        bool hasSelection = end > start;

        // 1. Selection wrapping: typing (, [, {, ", ' wraps selected text!
        if (hasSelection && TryGetClosingChar(typedChar, out char wrapClose))
        {
            string selected = safe.Substring(start, end - start);
            string updated = $"{safe[..start]}{typedChar}{selected}{wrapClose}{safe[end..]}";
            return (true, updated, start + 1, end + 1);
        }

        // 2. Smart over-type: typing ), ], }, ", ' when next char is already that same char -> skip over it!
        if (!hasSelection && IsOvertypeableCloser(typedChar) && start < safe.Length && safe[start] == typedChar)
        {
            // For quotes, avoid over-typing if preceded by backslash escape
            if ((typedChar is '"' or '\'') && start > 0 && safe[start - 1] == '\\')
            {
                return (false, safe, start, start);
            }

            return (true, safe, start + 1, start + 1);
        }

        // 3. Auto-close pair insertion when no selection
        if (!hasSelection && TryGetClosingChar(typedChar, out char autoClose))
        {
            // Only auto-close when next character is EOF, whitespace, or a delimiter/closer
            bool nextAllowsAutoClose = start == safe.Length ||
                                       char.IsWhiteSpace(safe[start]) ||
                                       safe[start] is ')' or ']' or '}' or ',' or ';' or ':';

            // For quotes, also avoid auto-closing right after an identifier char (e.g. English contraction don't or MATLAB transpose A')
            if (typedChar is '"' or '\'')
            {
                if (start > 0 && (char.IsLetterOrDigit(safe[start - 1]) || safe[start - 1] is '_' or ')' or ']'))
                {
                    nextAllowsAutoClose = false;
                }
            }

            if (nextAllowsAutoClose)
            {
                string updated = string.Concat(safe.AsSpan(0, start), typedChar.ToString(), autoClose.ToString(), safe.AsSpan(start));
                return (true, updated, start + 1, start + 1);
            }
        }

        return (false, safe, start, end);
    }

    public static (bool Handled, string UpdatedText, int NewCaretIndex) TryHandlePairBackspace(string text, int caretIndex)
    {
        if (string.IsNullOrEmpty(text) || caretIndex <= 0 || caretIndex >= text.Length)
        {
            return (false, text ?? string.Empty, Math.Max(0, caretIndex));
        }

        char left = text[caretIndex - 1];
        char right = text[caretIndex];
        if (TryGetClosingChar(left, out char expectedClose) && right == expectedClose)
        {
            string updated = string.Concat(text.AsSpan(0, caretIndex - 1), text.AsSpan(caretIndex + 1));
            return (true, updated, caretIndex - 1);
        }

        return (false, text, caretIndex);
    }

    private static bool IsBracket(char c) => c is '(' or ')' or '[' or ']' or '{' or '}';

    private static bool IsOvertypeableCloser(char c) => c is ')' or ']' or '}' or '"' or '\'';

    private static bool TryGetClosingChar(char open, out char close)
    {
        switch (open)
        {
            case '(': close = ')'; return true;
            case '[': close = ']'; return true;
            case '{': close = '}'; return true;
            case '"': close = '"'; return true;
            case '\'': close = '\''; return true;
            default: close = '\0'; return false;
        }
    }

    private static char GetCounterpart(char c) => c switch
    {
        '(' => ')',
        ')' => '(',
        '[' => ']',
        ']' => '[',
        '{' => '}',
        '}' => '{',
        _ => '\0'
    };
}
