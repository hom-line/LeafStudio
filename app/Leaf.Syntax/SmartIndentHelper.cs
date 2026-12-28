// From Leaf Stem v5.4.0 (3cade0c), S6.61.
using System.Text;
using System.Text.RegularExpressions;

namespace LeafStem.UI.Controls;

/// <summary>
/// Pure C# smart indentation helper for Edit Mode (Tab = 4 spaces, Shift+Tab = outdent, Enter = auto-indent).
/// Supports Python (:), brace languages ({), and MATLAB block starters (function/if/for/while/switch/try).
/// </summary>
public static class SmartIndentHelper
{
    public const string IndentUnit = "    ";

    private static readonly Regex MatlabBlockStarterRegex = new(
        @"^(?:function|if|elseif|else|for|parfor|while|switch|case|otherwise|try|catch|classdef|properties|methods)\b",
        RegexOptions.Compiled);

    public static (string NewText, int NewCaret) InsertTabSpaces(string text, int caretIndex)
    {
        text ??= string.Empty;
        int pos = Math.Clamp(caretIndex, 0, text.Length);
        return (text.Insert(pos, IndentUnit), pos + IndentUnit.Length);
    }

    public static (string NewText, int NewCaret) OutdentCurrentLine(string text, int caretIndex)
    {
        text ??= string.Empty;
        int pos = Math.Clamp(caretIndex, 0, text.Length);
        int lineStart = pos > 0 ? text.LastIndexOf('\n', pos - 1) + 1 : 0;

        int spacesToRemove = 0;
        while (spacesToRemove < 4 && lineStart + spacesToRemove < text.Length && text[lineStart + spacesToRemove] == ' ')
        {
            spacesToRemove++;
        }

        if (spacesToRemove == 0 && lineStart < text.Length && text[lineStart] == '\t')
        {
            spacesToRemove = 1;
        }

        if (spacesToRemove == 0)
        {
            return (text, pos);
        }

        string updated = text.Remove(lineStart, spacesToRemove);
        int newCaret = Math.Max(lineStart, pos - spacesToRemove);
        return (updated, newCaret);
    }

    public static (string NewText, int NewCaret) InsertSmartNewLine(string text, int caretIndex, SyntaxLanguage language = SyntaxLanguage.Plain)
    {
        text ??= string.Empty;
        int pos = Math.Clamp(caretIndex, 0, text.Length);
        int lineStart = pos > 0 ? text.LastIndexOf('\n', pos - 1) + 1 : 0;
        string beforeCaretOnLine = text[lineStart..pos];

        int indentLen = 0;
        while (indentLen < beforeCaretOnLine.Length && (beforeCaretOnLine[indentLen] == ' ' || beforeCaretOnLine[indentLen] == '\t'))
        {
            indentLen++;
        }

        string baseIndent = beforeCaretOnLine[..indentLen];
        string trimmedBefore = beforeCaretOnLine.Trim();
        bool increaseIndent = trimmedBefore.EndsWith(':') ||
                              trimmedBefore.EndsWith('{') ||
                              (language == SyntaxLanguage.Matlab && MatlabBlockStarterRegex.IsMatch(trimmedBefore));
        string insertion = "\n" + baseIndent + (increaseIndent ? IndentUnit : string.Empty);

        return (text.Insert(pos, insertion), pos + insertion.Length);
    }

    public static (string NewText, int NewCaret) ToggleLineComment(string text, int selStart, int selEnd, string? lineCommentPrefix)
    {
        text ??= string.Empty;
        string prefix = string.IsNullOrWhiteSpace(lineCommentPrefix) ? "//" : lineCommentPrefix;
        int start = Math.Clamp(Math.Min(selStart, selEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(selStart, selEnd), 0, text.Length);

        int blockLineStart = start > 0 ? text.LastIndexOf('\n', start - 1) + 1 : 0;
        int blockLineEnd = text.IndexOf('\n', end);
        if (blockLineEnd < 0) blockLineEnd = text.Length;

        string segment = text[blockLineStart..blockLineEnd];
        string[] lines = segment.Split('\n');

        bool allCommented = lines
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .DefaultIfEmpty(lines[0])
            .All(l => l.TrimStart().StartsWith(prefix, StringComparison.Ordinal));

        var transformed = new string[lines.Length];
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (allCommented)
            {
                int idx = line.IndexOf(prefix, StringComparison.Ordinal);
                if (idx >= 0)
                {
                    int removeLen = prefix.Length;
                    if (idx + removeLen < line.Length && line[idx + removeLen] == ' ')
                    {
                        removeLen++;
                    }

                    transformed[i] = line.Remove(idx, removeLen);
                }
                else
                {
                    transformed[i] = line;
                }
            }
            else
            {
                int indent = 0;
                while (indent < line.Length && (line[indent] == ' ' || line[indent] == '\t')) indent++;
                transformed[i] = line.Insert(indent, prefix + " ");
            }
        }

        string replacement = string.Join('\n', transformed);
        string updated = text[..blockLineStart] + replacement + text[blockLineEnd..];
        int newCaret = Math.Clamp(blockLineStart + replacement.Length, 0, updated.Length);
        return (updated, newCaret);
    }

    public static (string NewText, int NewCaret) DuplicateCurrentLine(string text, int caretIndex)
    {
        text ??= string.Empty;
        int pos = Math.Clamp(caretIndex, 0, text.Length);
        int lineStart = pos > 0 ? text.LastIndexOf('\n', pos - 1) + 1 : 0;
        int lineEnd = text.IndexOf('\n', pos);
        if (lineEnd < 0) lineEnd = text.Length;

        string currentLine = text[lineStart..lineEnd];
        int colOffset = pos - lineStart;
        string updated = text.Insert(lineEnd, "\n" + currentLine);
        int newCaret = Math.Clamp(lineEnd + 1 + colOffset, 0, updated.Length);
        return (updated, newCaret);
    }

    public static (string NewText, int NewCaret) AutoIndentRange(string text, int selStart, int selEnd, SyntaxLanguage language)
    {
        text ??= string.Empty;
        int start = Math.Clamp(Math.Min(selStart, selEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(selStart, selEnd), 0, text.Length);
        if (start == end)
        {
            start = 0;
            end = text.Length;
        }

        int blockLineStart = start > 0 ? text.LastIndexOf('\n', start - 1) + 1 : 0;
        int blockLineEnd = text.IndexOf('\n', end);
        if (blockLineEnd < 0) blockLineEnd = text.Length;

        string[] lines = text[blockLineStart..blockLineEnd].Split('\n');
        int depth = 0;
        if (blockLineStart > 0)
        {
            int prevLineStart = blockLineStart > 1 ? text.LastIndexOf('\n', blockLineStart - 2) + 1 : 0;
            string prevLine = text[prevLineStart..(blockLineStart - 1)];
            int spaces = 0;
            while (spaces < prevLine.Length && prevLine[spaces] == ' ') spaces++;
            depth = spaces / 4;
        }

        var formatted = new string[lines.Length];
        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.Length == 0)
            {
                formatted[i] = string.Empty;
                continue;
            }

            bool closesBefore = trimmed.StartsWith('}') ||
                                (language == SyntaxLanguage.Matlab && (trimmed == "end" || trimmed.StartsWith("end ", StringComparison.Ordinal) || trimmed.StartsWith("else", StringComparison.Ordinal) || trimmed.StartsWith("case ", StringComparison.Ordinal) || trimmed.StartsWith("catch", StringComparison.Ordinal)));
            if (closesBefore && depth > 0)
            {
                depth--;
            }

            formatted[i] = new string(' ', depth * 4) + trimmed;

            bool opensAfter = trimmed.EndsWith('{') ||
                              (language == SyntaxLanguage.Python && trimmed.EndsWith(':')) ||
                              (language == SyntaxLanguage.Matlab && MatlabBlockStarterRegex.IsMatch(trimmed) && !trimmed.EndsWith("end", StringComparison.Ordinal));
            if (opensAfter)
            {
                depth++;
            }
        }

        string replacement = string.Join('\n', formatted);
        string updated = text[..blockLineStart] + replacement + text[blockLineEnd..];
        return (updated, Math.Clamp(blockLineStart + replacement.Length, 0, updated.Length));
    }
}
