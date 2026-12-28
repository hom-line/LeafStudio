// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Engine.CodeIntel;

/// <summary>
/// Represents a 0-based character span in a document with its semantic expansion level label.
/// </summary>
public readonly record struct TextSelectionSpan(int Start, int Length, string SemanticLabel = "")
{
    public int End => Start + Length;
}

/// <summary>
/// Pure C# PyCharm-style semantic Expand/Shrink Selection engine (Ctrl+W / Ctrl+Shift+W, Alt+Up / Alt+Down).
/// Builds a strictly monotonic hierarchy from caret position:
/// Identifier -> String Content -> Full String / Bracket Inner -> Bracketed / Call Expression
/// -> Line Trimmed -> Full Line -> Indentation / Brace Block -> Function / Method -> Class -> Full Document.
/// </summary>
public static class SmartSelectionEngine
{
    public static IReadOnlyList<TextSelectionSpan> BuildSelectionHierarchy(
        string? source,
        int caretOffset,
        string? languageExtension = null)
    {
        if (string.IsNullOrEmpty(source))
        {
            return Array.Empty<TextSelectionSpan>();
        }

        int clampedCaret = Math.Clamp(caretOffset, 0, source.Length);
        var rawCandidates = new List<TextSelectionSpan>();

        // 1. Word / Identifier at caret
        if (TryGetIdentifierSpan(source, clampedCaret, out var wordSpan))
        {
            rawCandidates.Add(wordSpan);
        }

        // 2. String literal (inner content, then full quotes)
        if (TryGetEnclosingStringSpans(source, clampedCaret, out var strInner, out var strOuter))
        {
            if (strInner.Length > 0)
            {
                rawCandidates.Add(strInner);
            }
            rawCandidates.Add(strOuter);
        }

        // 3. Enclosing brackets (), [], {} (from innermost to outermost)
        foreach (var (inner, outer, withPrefix) in GetEnclosingBracketSpans(source, clampedCaret))
        {
            if (inner.Length > 0)
            {
                rawCandidates.Add(inner);
            }
            rawCandidates.Add(outer);
            if (withPrefix.HasValue)
            {
                rawCandidates.Add(withPrefix.Value);
            }
        }

        // 4. Current line trimmed content & full line
        var (lineTrimmed, lineFull) = GetLineSpans(source, clampedCaret);
        if (lineTrimmed.Length > 0)
        {
            rawCandidates.Add(lineTrimmed);
        }
        if (lineFull.Length > 0)
        {
            rawCandidates.Add(lineFull);
        }

        // 5. Enclosing foldable / structural blocks (indentation blocks, brace blocks, functions, classes)
        string ext = string.IsNullOrWhiteSpace(languageExtension) ? ".txt" : languageExtension;
        var lineStarts = ComputeLineStartOffsets(source);
        int caretLine1 = OffsetToLine1(lineStarts, clampedCaret);

        var regions = CodeFoldingEngine.ComputeFoldableRegions(source, ext);
        var enclosingRegions = regions
            .Where(r => r.StartLine <= caretLine1 && caretLine1 <= r.EndLine)
            .OrderBy(r => r.LineCount)
            .ThenByDescending(r => r.StartLine)
            .ToList();

        foreach (var reg in enclosingRegions)
        {
            int startIdx = Line1ToStartOffset(lineStarts, reg.StartLine);
            int endIdx = Line1ToEndOffset(source, lineStarts, reg.EndLine);
            if (endIdx > startIdx)
            {
                string label = reg.Kind switch
                {
                    FoldRegionKind.Class => "類別",
                    FoldRegionKind.Function => "函式/方法",
                    FoldRegionKind.Section => "區段",
                    FoldRegionKind.Comment => "註解區塊",
                    _ => "程式碼區塊"
                };
                rawCandidates.Add(new TextSelectionSpan(startIdx, endIdx - startIdx, label));
            }
        }

        // 6. Full document
        rawCandidates.Add(new TextSelectionSpan(0, source.Length, "全文"));

        // Build strictly monotonic nested chain containing clampedCaret
        var valid = rawCandidates
            .Where(s => s.Start >= 0 && s.Length > 0 && s.End <= source.Length &&
                        s.Start <= clampedCaret && clampedCaret <= s.End)
            .OrderBy(s => s.Length)
            .ThenByDescending(s => s.Start)
            .ToList();

        var chain = new List<TextSelectionSpan>();
        foreach (var cand in valid)
        {
            if (chain.Count == 0)
            {
                chain.Add(cand);
                continue;
            }

            var prev = chain[^1];
            if (cand.Start == prev.Start && cand.Length == prev.Length)
            {
                continue;
            }

            // Ensure strictly enclosing previous span
            if (cand.Start <= prev.Start && cand.End >= prev.End && cand.Length > prev.Length)
            {
                chain.Add(cand);
            }
        }

        // Ensure full document is always the final fallback
        if (chain.Count == 0 || chain[^1].Start != 0 || chain[^1].Length != source.Length)
        {
            chain.Add(new TextSelectionSpan(0, source.Length, "全文"));
        }

        return chain;
    }

    public static TextSelectionSpan ExpandOnce(
        string? source,
        int selectionStart,
        int selectionLength,
        string? languageExtension = null)
    {
        if (string.IsNullOrEmpty(source))
        {
            return new TextSelectionSpan(0, 0, string.Empty);
        }

        int start = Math.Clamp(selectionStart, 0, source.Length);
        int end = Math.Clamp(selectionStart + Math.Max(0, selectionLength), start, source.Length);
        int len = end - start;

        int anchor = len > 0 ? start + (len / 2) : start;
        var hierarchy = BuildSelectionHierarchy(source, anchor, languageExtension);

        foreach (var span in hierarchy)
        {
            if (span.Start <= start && span.End >= end && span.Length > len)
            {
                return span;
            }
        }

        // Also check hierarchy anchored at start in case midpoint fell in a different sub-expression
        if (anchor != start)
        {
            var startHierarchy = BuildSelectionHierarchy(source, start, languageExtension);
            foreach (var span in startHierarchy)
            {
                if (span.Start <= start && span.End >= end && span.Length > len)
                {
                    return span;
                }
            }
        }

        return new TextSelectionSpan(0, source.Length, "全文");
    }

    private static bool TryGetIdentifierSpan(string source, int caret, out TextSelectionSpan span)
    {
        int idx = caret;
        if (idx >= source.Length || !IsWordChar(source[idx]))
        {
            if (idx > 0 && IsWordChar(source[idx - 1]))
            {
                idx--;
            }
            else
            {
                span = default;
                return false;
            }
        }

        int start = idx;
        while (start > 0 && IsWordChar(source[start - 1])) start--;
        int end = idx + 1;
        while (end < source.Length && IsWordChar(source[end])) end++;

        span = new TextSelectionSpan(start, end - start, "識別字詞");
        return true;
    }

    private static bool TryGetEnclosingStringSpans(
        string source,
        int caret,
        out TextSelectionSpan inner,
        out TextSelectionSpan outer)
    {
        inner = default;
        outer = default;

        // Scan the current line (and handle triple-quoted strings if present)
        int lineStart = caret > 0 ? source.LastIndexOf('\n', Math.Min(caret - 1, source.Length - 1)) + 1 : 0;
        int lineEnd = source.IndexOf('\n', Math.Min(caret, source.Length));
        if (lineEnd < 0) lineEnd = source.Length;

        int i = lineStart;
        while (i < lineEnd)
        {
            char c = source[i];
            if (c is '"' or '\'' or '`')
            {
                char quote = c;
                int openPos = i;
                i++;
                while (i < lineEnd)
                {
                    if (source[i] == '\\' && i + 1 < lineEnd)
                    {
                        i += 2;
                        continue;
                    }
                    if (source[i] == quote)
                    {
                        int closePos = i;
                        if (caret >= openPos && caret <= closePos + 1)
                        {
                            int innerStart = openPos + 1;
                            int innerLen = Math.Max(0, closePos - innerStart);
                            inner = new TextSelectionSpan(innerStart, innerLen, "字串內容");
                            outer = new TextSelectionSpan(openPos, (closePos - openPos) + 1, "完整字串");
                            return true;
                        }
                        i++;
                        break;
                    }
                    i++;
                }
            }
            else
            {
                i++;
            }
        }

        return false;
    }

    private static List<(TextSelectionSpan Inner, TextSelectionSpan Outer, TextSelectionSpan? WithPrefix)> GetEnclosingBracketSpans(
        string source,
        int caret)
    {
        var results = new List<(TextSelectionSpan, TextSelectionSpan, TextSelectionSpan?)>();
        var stack = new Stack<(char OpenChar, int Position)>();

        bool inSingle = false;
        bool inDouble = false;
        bool inBacktick = false;
        bool inLineComment = false;
        bool inBlockComment = false;

        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            if (inLineComment)
            {
                if (c == '\n') inLineComment = false;
                continue;
            }
            if (inBlockComment)
            {
                if (c == '*' && i + 1 < source.Length && source[i + 1] == '/')
                {
                    inBlockComment = false;
                    i++;
                }
                continue;
            }

            if (inSingle || inDouble || inBacktick)
            {
                if (c == '\\' && i + 1 < source.Length)
                {
                    i++;
                    continue;
                }
                if (inSingle && c == '\'') inSingle = false;
                else if (inDouble && c == '"') inDouble = false;
                else if (inBacktick && c == '`') inBacktick = false;
                continue;
            }

            if (c == '/' && i + 1 < source.Length)
            {
                if (source[i + 1] == '/') { inLineComment = true; i++; continue; }
                if (source[i + 1] == '*') { inBlockComment = true; i++; continue; }
            }

            if (c == '\'') { inSingle = true; continue; }
            if (c == '"') { inDouble = true; continue; }
            if (c == '`') { inBacktick = true; continue; }

            if (c is '(' or '[' or '{')
            {
                stack.Push((c, i));
            }
            else if (c is ')' or ']' or '}')
            {
                char expected = c switch { ')' => '(', ']' => '[', _ => '{' };
                if (stack.Count > 0 && stack.Peek().OpenChar == expected)
                {
                    var (openChar, openPos) = stack.Pop();
                    int closePos = i;
                    if (caret >= openPos && caret <= closePos + 1)
                    {
                        var inner = new TextSelectionSpan(openPos + 1, Math.Max(0, closePos - openPos - 1), "括號內容");
                        var outer = new TextSelectionSpan(openPos, closePos - openPos + 1, "含括號運算式");

                        TextSelectionSpan? withPrefix = null;
                        if (openChar is '(' or '[')
                        {
                            int p = openPos - 1;
                            while (p >= 0 && (IsWordChar(source[p]) || source[p] == '.'))
                            {
                                p--;
                            }
                            int prefStart = p + 1;
                            if (prefStart < openPos && IsWordChar(source[prefStart]))
                            {
                                withPrefix = new TextSelectionSpan(prefStart, (closePos - prefStart) + 1, "呼叫/索引運算式");
                            }
                        }

                        results.Add((inner, outer, withPrefix));
                    }
                }
            }
        }

        return results;
    }

    private static (TextSelectionSpan Trimmed, TextSelectionSpan Full) GetLineSpans(string source, int caret)
    {
        int searchFrom = Math.Clamp(caret, 0, source.Length);
        int lineStart = searchFrom > 0 ? source.LastIndexOf('\n', searchFrom - 1) + 1 : 0;
        int lineEnd = source.IndexOf('\n', searchFrom);
        if (lineEnd < 0) lineEnd = source.Length;

        int contentEnd = lineEnd;
        if (contentEnd > lineStart && source[contentEnd - 1] == '\r')
        {
            contentEnd--;
        }

        int trimStart = lineStart;
        while (trimStart < contentEnd && (source[trimStart] == ' ' || source[trimStart] == '\t'))
        {
            trimStart++;
        }

        int trimEnd = contentEnd;
        while (trimEnd > trimStart && (source[trimEnd - 1] == ' ' || source[trimEnd - 1] == '\t'))
        {
            trimEnd--;
        }

        var trimmed = new TextSelectionSpan(trimStart, Math.Max(0, trimEnd - trimStart), "整行有效內容");
        var full = new TextSelectionSpan(lineStart, Math.Max(0, contentEnd - lineStart), "整行");
        return (trimmed, full);
    }

    private static List<int> ComputeLineStartOffsets(string source)
    {
        var starts = new List<int> { 0 };
        for (int i = 0; i < source.Length; i++)
        {
            if (source[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }
        return starts;
    }

    private static int OffsetToLine1(List<int> lineStarts, int offset)
    {
        int lo = 0;
        int hi = lineStarts.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (lineStarts[mid] <= offset)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return Math.Max(1, hi + 1);
    }

    private static int Line1ToStartOffset(List<int> lineStarts, int line1)
    {
        int idx = Math.Clamp(line1 - 1, 0, lineStarts.Count - 1);
        return lineStarts[idx];
    }

    private static int Line1ToEndOffset(string source, List<int> lineStarts, int line1)
    {
        int idx = Math.Clamp(line1 - 1, 0, lineStarts.Count - 1);
        int end = (idx + 1 < lineStarts.Count) ? lineStarts[idx + 1] - 1 : source.Length;
        if (end > lineStarts[idx] && end <= source.Length && source[end - 1] == '\r')
        {
            end--;
        }
        return Math.Clamp(end, lineStarts[idx], source.Length);
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}

/// <summary>
/// Stateful selection expansion/shrink stack tracker per editor session.
/// </summary>
public sealed class SmartSelectionTracker
{
    private readonly Stack<TextSelectionSpan> _history = new();
    private TextSelectionSpan? _lastApplied;

    public int StackDepth => _history.Count;

    public void Reset()
    {
        _history.Clear();
        _lastApplied = null;
    }

    public TextSelectionSpan Expand(string source, int currentStart, int currentLength, string? languageExtension = null)
    {
        if (_lastApplied is null ||
            _lastApplied.Value.Start != currentStart ||
            _lastApplied.Value.Length != currentLength)
        {
            _history.Clear();
        }

        _history.Push(new TextSelectionSpan(currentStart, currentLength, "先前選取"));
        var next = SmartSelectionEngine.ExpandOnce(source, currentStart, currentLength, languageExtension);
        _lastApplied = next;
        return next;
    }

    public TextSelectionSpan? Shrink(int currentStart, int currentLength)
    {
        if (_history.Count == 0)
        {
            return null;
        }

        if (_lastApplied is not null &&
            (_lastApplied.Value.Start != currentStart || _lastApplied.Value.Length != currentLength))
        {
            _history.Clear();
            _lastApplied = null;
            return null;
        }

        var prev = _history.Pop();
        _lastApplied = _history.Count > 0 ? prev : null;
        return prev;
    }
}
