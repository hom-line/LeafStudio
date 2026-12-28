using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.43 (LC5 A): Markdown as Leaf Studio's own controls: headings, bold, italic, code, lists, quotes, tables, rules,
/// code blocks (複製, 存成檔案: LC8 A). Links are shown as text with their address and never opened. Nothing is run or loaded.
/// A text without Markdown is one <see cref="SelectableTextBlock"/> whose Text is the text.</summary>
public static partial class MarkdownView
{
    public const string CodeName = "MarkdownCode", CopyName = "MarkdownCopy", SaveName = "MarkdownSave", CanvasName = "MarkdownCanvas", InsertName = "MarkdownInsert";

    /// <summary>S6.83o (P8 A): while set, each code block gets 插入 (only that block's text).</summary>
    [ThreadStatic] private static Action<string>? _insert;

    public static T WithInsert<T>(Action<string>? insert, Func<T> render)
    {
        var before = _insert;
        _insert = insert;
        try { return render(); }
        finally { _insert = before; }
    }

    /// <summary>S6.49 (spec 3.1): while set, HTML, SVG and Markdown code blocks get ▶ 在 Canvas 打開 (language, text).</summary>
    [ThreadStatic] private static Action<string, string>? _canvasOpen;

    public static T WithCanvas<T>(Action<string, string>? open, Func<T> render)
    {
        var before = _canvasOpen;
        _canvasOpen = open;
        try { return render(); }
        finally { _canvasOpen = before; }
    }
    private const int MaxBlocks = 2000, MaxRuns = 1000, MaxQuoteDepth = 8, MaxTableRows = 200;
    // agy S6.43 #2: no backtracking (time linear in the line), and headings and rules without a regular expression
    private const RegexOptions Linear = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Ordered = new(@"^(\s*)(\d{1,3})[.)]\s+(.*)$", Linear);
    private static readonly Regex Bullet = new(@"^(\s*)[-*+]\s+(.*)$", Linear);
    private static readonly Regex TableRule = new(@"^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$", Linear);

    /// <summary>"# title": its level (1-6) and words; 0 when the line is not a heading.</summary>
    internal static (int Level, string Words) HeadingOf(string line)
    {
        int n = 0;
        while (n < line.Length && line[n] == '#') n++;
        if (n is < 1 or > 6 || n >= line.Length || !char.IsWhiteSpace(line[n])) return (0, "");
        string words = line[n..].Trim().TrimEnd('#').TrimEnd();
        return (n, words);
    }

    /// <summary>---, ***, ___ (three or more of one of them, spaces allowed).</summary>
    internal static bool IsRule(string line)
    {
        char mark = '\0';
        int count = 0;
        foreach (char c in line)
        {
            if (char.IsWhiteSpace(c)) continue;
            if (c is not ('-' or '*' or '_') || mark != '\0' && c != mark) return false;
            mark = c;
            count++;
        }
        return count >= 3;
    }

    /// <param name="copy">Puts a code block on the clipboard.</param>
    /// <param name="save">Saves a code block as a file (its language, its text).</param>
    public static Control Render(string markdown, Func<string, string> t, Action<string>? copy = null, Action<string, string>? save = null) =>
        Render(markdown, t, copy, save, 0);

    /// <summary>S6.46 (K5 A): as <see cref="Render(string, Func{string, string}, Action{string}?, Action{string, string}?)"/>, and each [n] that
    /// <paramref name="cite"/> knows (it gives a name and what a click does) is a small button; the others stay text.</summary>
    public static Control Render(string markdown, Func<string, string> t, Action<string>? copy, Action<string, string>? save, Func<int, (string Name, Action Click)?> cite)
    {
        var (before, count) = (_cite, _citeButtons);
        (_cite, _citeButtons) = (cite, new Dictionary<int, int>());
        try { return Render(markdown, t, copy, save, 0); }
        finally { (_cite, _citeButtons) = (before, count); }
    }

    /// <summary>agy S6.46 #8: at most this many [n] buttons in one answer; the rest stay text.</summary>
    public const int MaxCiteButtons = 200;

    [ThreadStatic] private static Func<int, (string Name, Action Click)?>? _cite;
    [ThreadStatic] private static Dictionary<int, int>? _citeButtons;

    [GeneratedRegex(@"\[([1-9]\d?)\]")]
    private static partial Regex CiteMark();

    /// <summary>A run of text with each known [n] as a button.</summary>
    private static void Cited(InlineCollection inlines, string part, Func<Run> run)
    {
        int at = 0;
        foreach (Match m in CiteMark().Matches(part))
        {
            int n = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (_citeButtons!.Values.Sum() >= MaxCiteButtons || _cite!(n) is not { } c) continue;
            // the first [n] keeps the card's name; the others get _2, _3... (names stay unique)
            int k = _citeButtons[n] = _citeButtons.GetValueOrDefault(n) + 1;
            if (k > 1) c = (c.Name + "_" + k.ToString(System.Globalization.CultureInfo.InvariantCulture), c.Click);
            if (m.Index > at) { var r = run(); r.Text = part[at..m.Index]; inlines.Add(r); }
            var b = new Button { Name = c.Name, Content = m.Value, Padding = new Thickness(3, 0), MinHeight = 0, Margin = new Thickness(1, 0), VerticalAlignment = VerticalAlignment.Center,
                [!Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
            b[!Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty] = Leaf.Res("Accent");
            b.Click += (_, _) => c.Click();
            inlines.Add(new InlineUIContainer(b) { BaselineAlignment = BaselineAlignment.Center });
            at = m.Index + m.Length;
        }
        if (at < part.Length) { var r = run(); r.Text = part[at..]; inlines.Add(r); }
    }

    private static Control Render(string markdown, Func<string, string> t, Action<string>? copy, Action<string, string>? save, int depth)
    {
        var lines = markdown.ReplaceLineEndings("\n").Split('\n');
        var blocks = new List<Control>();
        bool plain = true;
        var paragraph = new List<string>();

        void EndParagraph()
        {
            if (paragraph.Count == 0) return;
            blocks.Add(Text(string.Join("\n", paragraph), LeafMetrics.Body, false, ref plain));
            paragraph.Clear();
        }

        int at = 0;
        // one block is kept for the rest (past MaxBlocks)
        for (; at < lines.Length && blocks.Count < MaxBlocks - 1; at++)
        {
            ref int i = ref at;
            string line = lines[i];
            // agy S6.43 #11: ```code``` on one line is not the start of a block
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal) && !line.TrimStart()[3..].Contains('`'))
            {
                EndParagraph();
                plain = false;
                string lang = line.Trim()[3..].Trim();
                var code = new StringBuilder();
                for (i++; i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal); i++) code.Append(lines[i]).Append('\n');
                blocks.Add(Code(code.ToString().TrimEnd('\n'), lang, t, copy, save));
                continue;
            }
            if (line.Trim().Length == 0) { EndParagraph(); continue; }
            if (HeadingOf(line) is { Level: > 0 } h)
            {
                EndParagraph();
                plain = false;
                double size = h.Level switch { 1 => LeafMetrics.Hero - 4, 2 => LeafMetrics.Title + 2, 3 => LeafMetrics.Title, _ => LeafMetrics.Body };
                var block = Text(h.Words, size, true, ref plain);
                block.Margin = new Thickness(0, 6, 0, 0);
                blocks.Add(block);
                continue;
            }
            if (IsRule(line))
            {
                EndParagraph();
                plain = false;
                var rule = new Border { Height = 1, Margin = new Thickness(0, 6) };
                rule[!Border.BackgroundProperty] = Leaf.Res("Border");
                blocks.Add(rule);
                continue;
            }
            if (line.TrimStart().StartsWith('|') && i + 1 < lines.Length && TableRule.IsMatch(lines[i + 1]))
            {
                EndParagraph();
                plain = false;
                var rows = new List<string> { line };
                for (i += 2; i < lines.Length && lines[i].TrimStart().StartsWith('|'); i++) rows.Add(lines[i]);
                i--;
                blocks.Add(Table(rows));
                continue;
            }
            if (line.TrimStart().StartsWith('>'))
            {
                EndParagraph();
                plain = false;
                var quoted = new List<string>();
                for (; i < lines.Length && lines[i].TrimStart().StartsWith('>'); i++) quoted.Add(lines[i].TrimStart()[1..].TrimStart());
                i--;
                // agy S6.43 #1: quotes in quotes go at most MaxQuoteDepth deep; deeper ones are shown as text
                bool plainQuote = false;
                Control inner = depth < MaxQuoteDepth ? Render(string.Join("\n", quoted), t, copy, save, depth + 1) : Text(string.Join("\n", quoted), LeafMetrics.Body, false, ref plainQuote);
                var quote = new Border { BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(10, 2, 0, 2), Child = inner };
                quote[!Border.BorderBrushProperty] = Leaf.Res("Border");
                blocks.Add(quote);
                continue;
            }
            if (Bullet.Match(line) is { Success: true } b)
            {
                EndParagraph();
                plain = false;
                blocks.Add(Item("•", b.Groups[2].Value, b.Groups[1].Value.Length));
                continue;
            }
            if (Ordered.Match(line) is { Success: true } o)
            {
                EndParagraph();
                plain = false;
                blocks.Add(Item(o.Groups[2].Value + ".", o.Groups[3].Value, o.Groups[1].Value.Length));
                continue;
            }
            paragraph.Add(line);
        }
        EndParagraph();
        // agy S6.43 #11: past MaxBlocks the rest is one plain text, not dropped
        if (at < lines.Length)
        {
            plain = false;
            var rest = new SelectableTextBlock { Text = string.Join("\n", lines[at..]), TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body) };
            rest[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
            blocks.Add(rest);
        }
        if (plain && blocks.Count == 1) return blocks[0];
        if (blocks.Count == 0) return Text("", LeafMetrics.Body, false, ref plain);
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.AddRange(blocks);
        return panel;
    }

    /// <summary>The words without Markdown marks (for reading aloud, names and tests).</summary>
    public static string PlainText(string markdown)
    {
        var all = new StringBuilder();
        foreach (var (text, _) in Spans(markdown)) all.Append(text);
        return all.ToString();
    }

    private static Control Item(string mark, string text, int indent)
    {
        bool plain = false;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6, Margin = new Thickness(8 + Math.Min(indent, 12) * 6, 0, 0, 0) };
        var dot = new TextBlock { Text = mark, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body) };
        dot[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        var body = Text(text, LeafMetrics.Body, false, ref plain);
        Grid.SetColumn(body, 1);
        grid.Children.AddRange([dot, body]);
        return grid;
    }

    private static Control Table(List<string> rows)
    {
        static string[] Cells(string row)
        {
            string r = row.Trim();
            if (r.StartsWith('|')) r = r[1..];
            if (r.EndsWith('|')) r = r[..^1];
            return r.Split('|').Select(c => c.Trim()).ToArray();
        }
        var cells = rows.Take(MaxTableRows).Select(Cells).ToList();
        int columns = Math.Min(12, cells.Max(c => c.Length));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("Auto", columns))) };
        for (int r = 0; r < cells.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int c = 0; c < columns; c++)
            {
                bool plain = false;
                var text = Text(c < cells[r].Length ? cells[r][c] : "", LeafMetrics.Small + 1, r == 0, ref plain);
                text.MaxWidth = 320;
                var cell = new Border { Child = text, Padding = new Thickness(8, 4), BorderThickness = new Thickness(0, 0, 1, 1) };
                cell[!Border.BorderBrushProperty] = Leaf.Res("Border");
                if (r == 0) cell[!Border.BackgroundProperty] = Leaf.Res("AccentSoft");
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        var frame = new Border { Child = grid, BorderThickness = new Thickness(1, 1, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        frame[!Border.BorderBrushProperty] = Leaf.Res("Border");
        var scroll = new ScrollViewer { Content = frame, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        if (rows.Count <= MaxTableRows) return scroll;
        // agy S6.43 #11: the rows past MaxTableRows are shown as they are, not dropped
        var more = new SelectableTextBlock { Text = string.Join('\n', rows.Skip(MaxTableRows)), TextWrapping = TextWrapping.Wrap };
        more[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        return new StackPanel { Spacing = 4, Children = { scroll, more } };
    }

    private static Control Code(string code, string lang, Func<string, string> t, Action<string>? copy, Action<string, string>? save)
    {
        var text = new SelectableTextBlock { Name = CodeName, Text = code, FlowDirection = FlowDirection.LeftToRight, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"), TextWrapping = TextWrapping.NoWrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small + 1) };
        text[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        if (lang.Length > 0) bar.Children.Add(RecordsUi.Label("", lang, LeafMetrics.Label, token: "Muted"));
        if (copy is not null) bar.Children.Add(Small(CopyName, t("chat.home.code.copy"), () => copy(code)));
        if (save is not null) bar.Children.Add(Small(SaveName, t("chat.home.code.save"), () => save(lang, code)));
        if (_insert is { } insert) bar.Children.Add(Small(InsertName, t("chat.float.insert"), () => insert(code)));          // S6.83o
        if (_canvasOpen is { } canvas && ChatCanvas.KindOf(lang) is not null) bar.Children.Add(Small(CanvasName, "▶ " + t("chat.canvas.open"), () => canvas(lang, code)));
        var box = new Border
        {
            Padding = new Thickness(10, 6, 10, 10), CornerRadius = new CornerRadius(LeafMetrics.RowRadius),
            Child = new StackPanel { Spacing = 4, Children = { bar, new ScrollViewer { Content = text, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } } },
        };
        box[!Border.BackgroundProperty] = Leaf.Res("Page");
        return box;
    }

    private static Button Small(string name, string text, Action action)
    {
        var b = new Button { Name = name, Content = text, Padding = new Thickness(8, 2), [!Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty] = LeafType.Of(LeafMetrics.Label) };
        b.Click += (_, _) => action();
        return b;
    }

    [Flags]
    private enum Style { None = 0, Bold = 1, Italic = 2, Code = 4, Link = 8 }

    private static SelectableTextBlock Text(string text, double size, bool bold, ref bool plain)
    {
        var block = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(size) };
        block[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        if (bold) block.FontWeight = FontWeight.SemiBold;
        var spans = Spans(text).Take(MaxRuns + 1).ToList();
        // a paragraph of very many marks is shown as it is (laying out thousands of runs would stop the window)
        if (spans.Count > MaxRuns)
        {
            block.Text = text;
            return block;
        }
        bool cites = _cite is not null && spans.Any(s => !s.Style.HasFlag(Style.Code) && CiteMark().IsMatch(s.Text));
        if (!cites && spans.All(s => s.Style == Style.None))
        {
            block.Text = string.Concat(spans.Select(s => s.Text));
            return block;
        }
        plain = false;
        foreach (var (part, style) in spans)
        {
            Run Make()
            {
                var run = new Run(part);
                if (style.HasFlag(Style.Bold)) run.FontWeight = FontWeight.Bold;
                if (style.HasFlag(Style.Italic)) run.FontStyle = FontStyle.Italic;
                if (style.HasFlag(Style.Code)) run.FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace");
                if (style.HasFlag(Style.Code) || style.HasFlag(Style.Link)) run[!TextElement.ForegroundProperty] = Leaf.Res("Accent");
                return run;
            }
            if (cites && !style.HasFlag(Style.Code)) Cited(block.Inlines!, part, Make);
            else block.Inlines!.Add(Make());
        }
        return block;
    }

    /// <summary>How far a closing mark is looked for (a hostile text of many marks stays linear).</summary>
    private const int Reach = 400;

    private static int Find(string text, char c, int from) =>
        from >= text.Length ? -1 : text.IndexOf(c, from, Math.Min(Reach, text.Length - from));

    private static int Find(string text, string s, int from) =>
        from >= text.Length ? -1 : text.IndexOf(s, from, Math.Min(Reach, text.Length - from), StringComparison.Ordinal);

    /// <summary>**bold**, __bold__, *italic*, `code`, [text](address) → the address in brackets.</summary>
    private static IEnumerable<(string Text, Style Style)> Spans(string text)
    {
        var plain = new StringBuilder();
        var style = Style.None;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '`' && Find(text, '`', i + 1) is var end and > 0)
            {
                if (plain.Length > 0) { yield return (plain.ToString(), style); plain.Clear(); }
                yield return (text[(i + 1)..end], style | Style.Code);
                i = end;
                continue;
            }
            // agy S6.43 #11: ** opens only when it closes again (else the marks stay as they are)
            if ((c == '*' || c == '_') && i + 1 < text.Length && text[i + 1] == c
                && (style.HasFlag(Style.Bold) || Find(text, new string(c, 2), i + 2) > 0))
            {
                if (plain.Length > 0) { yield return (plain.ToString(), style); plain.Clear(); }
                style ^= Style.Bold;
                i++;
                continue;
            }
            if (c == '*' && (style.HasFlag(Style.Italic) || i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && text[i + 1] != '*' && (i == 0 || text[i - 1] != '*')
                && Find(text, '*', i + 1) > 0))
            {
                if (plain.Length > 0) { yield return (plain.ToString(), style); plain.Clear(); }
                style ^= Style.Italic;
                continue;
            }
            if (c == '[' && Find(text, "](", i) is var mid and > 0 && Find(text, ')', mid) is var close and > 0
                && text.IndexOfAny(['[', ']'], i + 1, mid - i - 1) < 0 && text.IndexOf('\n', mid, close - mid) < 0
                && text.IndexOf('\n', i, mid - i) < 0)
            {
                if (plain.Length > 0) { yield return (plain.ToString(), style); plain.Clear(); }
                yield return (text[(i + 1)..mid], style);
                yield return (" (" + text[(mid + 2)..close] + ")", style | Style.Link);
                i = close;
                continue;
            }
            plain.Append(c);
        }
        if (plain.Length > 0) yield return (plain.ToString(), style);
    }
}
