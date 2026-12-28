using System.Text.RegularExpressions;
using P = (double X, double Y);

namespace DuplexScanPDF.Dsp.Handwriting;

/// <summary>glyphsense_line_gs02: word / line mode (over-segmentation, per-span recognition, beam search) and the
/// alignment of a confirmed line (V0.9.2). Default LineRecognizer settings, as handwriting_ops uses them.</summary>
internal sealed class LineGs02
{
    private const double AlignMissing = .55, HanziRefScale = 1.1, AlignSpaceBonus = .3;
    private static readonly (double, double) AlignHanziRatio = (.5, 1.6);
    private const int MaxSpan = 3, TopK = 8, Beam = 128, SecondPassK = 6;
    private const double MaxGap = .24, MaxWidth = 1.05, JoinTolerance = .015, MaxMergedAspect = 2.0, TinyPenalty = .15;
    private const double SecondDiscount = .02, SecondMaxWidth = 1.2, LexiconBonus = .05, ScriptPenalty = .04;
    private const double NarrowPenalty = .18, WidePenalty = .2, GapSwitch = .5;
    private const double GuideXh = .42, GuideBase = .74, WordGap = 2.0, WordGapMin = .7;
    private static readonly HashSet<string> DotMarks = Set(".,·、。'`’:;，．");
    private static readonly HashSet<string> DashMarks = Set("-_−一~—");
    private static readonly HashSet<string> NeutralPunct = Set(".,:;!?'\"`_-/()[]{}@#&*%~，。、；：？！「」（）．");
    private static readonly Regex[] Patterns =
    [
        new(@"[Vv]?\d+(?:\.\d+){1,3}", RegexOptions.CultureInvariant),
        new(@"[A-Za-z0-9_\-.]+\.(?:bat|exe|pdf|txt|zip|png|jpg|jpeg|py|md|json|csv|docx|xlsx|pptx|html)\b", RegexOptions.CultureInvariant),
    ];
    private const string CaseFree = "oOsSzZ";
    private static readonly Dictionary<char, string> DigitTwins = new() { ['0'] = "oO", ['1'] = "lI", ['5'] = "sS", ['8'] = "B", ['2'] = "zZ", ['6'] = "b", ['9'] = "g" };

    private static HashSet<string> Set(string chars) => Py.Chars(chars).ToHashSet(StringComparer.Ordinal);

    // ------------------------------------------------------------------ data
    public sealed class Group
    {
        public double X0, Y0, X1, Y1;
        public List<int> Strokes = [];
    }

    public sealed class Span
    {
        public required int Start, End;
        public required (double X0, double Y0, double X1, double Y1) Box;
        public required List<(string Text, double Score)> Candidates;
        public required List<(string Text, double Score)> Second;   // dict(...) in insertion order
    }

    /// <summary>The line analysis kept for _learn_line: (groups, spans in insertion order, line height).</summary>
    public sealed record Analysis(List<Group> Groups, List<((int I, int J) Key, Span Span)> Spans, double LineH)
    {
        public Span? Get(int i, int j)
        {
            foreach (var (key, span) in Spans) if (key.I == i && key.J == j) return span;
            return null;
        }
    }

    public sealed record LineResult(List<(string Text, double Score, bool InLexicon)> Texts, List<Segment> Segments);
    public sealed class Segment
    {
        public required string Text;
        public required List<string> Alternatives;
    }

    public sealed class Lexicon
    {
        private readonly HashSet<string> _words = new(StringComparer.Ordinal), _prefixes = new(StringComparer.Ordinal);
        public Lexicon(IEnumerable<string> words)
        {
            foreach (string w in words)
            {
                string key = w.ToLowerInvariant();
                if (Py.Len(key) < 2) continue;
                _words.Add(key);
                for (int i = 1; i <= key.Length; i++) _prefixes.Add(key[..i]);
            }
        }

        public bool Match(string text)
        {
            if (!_words.Contains(text.ToLowerInvariant())) return false;
            var letters = text.Where(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z').ToList();
            if (letters.Count == 0) return true;
            return letters.Skip(1).All(c => c is >= 'a' and <= 'z') || letters.All(c => c is >= 'A' and <= 'Z');
        }

        public bool IsPrefix(string text) => _prefixes.Contains(text.ToLowerInvariant());
    }

    public static Lexicon LoadLexicon(IEnumerable<string>? extra = null)
    {
        var words = new List<string>();
        try
        {
            if (AuthorBank.DataFolder() is { } folder)
                foreach (string raw in File.ReadAllText(Path.Combine(folder, "lexicon_gs02.txt")).Split('\n'))
                {
                    string line = raw.TrimEnd('\r').Trim();
                    if (line.Length > 0 && !line.StartsWith('#')) words.Add(line);
                }
        }
        catch (IOException) { }
        if (extra is not null) words.AddRange(extra.Select(w => w.Trim()).Where(w => w.Length > 0));
        return new Lexicon(words);
    }

    public static string ScriptOf(string ch)
    {
        if (Py.IsAscii(ch) && Py.IsAsciiAlpha(ch)) return "latin";
        if (Py.IsAscii(ch) && Py.IsAsciiDigit(ch)) return "digit";
        if (Py.InHanziRange(ch)) return "hanzi";
        return "symbol";
    }

    public static List<Group> StrokeGroups(IReadOnlyList<IReadOnlyList<P>> strokes, double aspect)
    {
        var boxes = new List<Group>();
        for (int i = 0; i < strokes.Count; i++)
        {
            var s = strokes[i];
            double x0 = s[0].X * aspect, x1 = x0, y0 = s[0].Y, y1 = y0;
            foreach (var (px, py) in s)
            {
                double x = px * aspect;
                if (x < x0) x0 = x;
                if (x > x1) x1 = x;
                if (py < y0) y0 = py;
                if (py > y1) y1 = py;
            }
            boxes.Add(new Group { X0 = x0, Y0 = y0, X1 = x1, Y1 = y1, Strokes = [i] });
        }
        var groups = new List<Group>();
        foreach (var b in boxes.OrderBy(b => (b.X0 + b.X1) / 2))
        {
            if (groups.Count > 0)
            {
                var g = groups[^1];
                double overlap = Py.Min(g.X1, b.X1) - Py.Max(g.X0, b.X0) + 2 * JoinTolerance;
                double narrow = Py.Min(g.X1 - g.X0, b.X1 - b.X0) + 2 * JoinTolerance;
                if (overlap >= .5 * narrow)
                {
                    g.X0 = Py.Min(g.X0, b.X0); g.Y0 = Py.Min(g.Y0, b.Y0); g.X1 = Py.Max(g.X1, b.X1); g.Y1 = Py.Max(g.Y1, b.Y1);
                    g.Strokes.AddRange(b.Strokes);
                    continue;
                }
            }
            groups.Add(b);
        }
        return groups;
    }

    private static List<string> TextRuns(string text)
    {
        var runs = new List<string>(); string cur = ""; string? kind = null;
        foreach (string ch in Py.Chars(text))
        {
            string? k = Py.IsAscii(ch) && Py.IsAsciiAlpha(ch) ? "latin" : ScriptOf(ch) == "hanzi" ? "hanzi" : null;
            if (k is not null && k == kind) { cur += ch; continue; }
            if (cur.Length > 0) runs.Add(cur);
            cur = ch; kind = k;
            if (k is null) { runs.Add(cur); cur = ""; kind = null; }
        }
        if (cur.Length > 0) runs.Add(cur);
        return runs;
    }

    private static (double Baseline, double Xh)? GuideMetrics(List<Group> groups)
    {
        if (groups.Count < 3) return null;
        var hs = groups.Select(g => g.Y1 - g.Y0).Order().ToList();
        double med = hs[hs.Count / 2];
        if (med <= 0) return null;
        var body = groups.Where(g => g.Y1 - g.Y0 >= .4 * med).ToList();
        if (body.Count < 3) return null;
        var bh = body.Select(g => g.Y1 - g.Y0).Order().ToList();
        if (bh[^1] / Py.Max(bh[0], 1e-6) < 1.3) return null;
        var bottoms = body.Select(g => g.Y1).Order().ToList();
        double baseline = bottoms[bottoms.Count / 2];
        double tol = .2 * bh[bh.Count / 2];
        var sitting = body.Where(g => Math.Abs(g.Y1 - baseline) <= tol).Select(g => g.Y1 - g.Y0).Order().ToList();
        if (sitting.Count < 2) return null;
        double xh = sitting[sitting.Count / 3];
        return (baseline, Py.Max(xh, 1e-3));
    }

    private static bool FollowsGuides((double Baseline, double Xh) m)
    {
        double boardXh = GuideBase - GuideXh;
        return .6 * boardXh <= m.Xh && m.Xh <= 1.6 * boardXh && Math.Abs(m.Baseline - GuideBase) <= .1;
    }

    private static (double, double) RemapPlacement(double y0, double y1, (double Baseline, double Xh) m)
    {
        double k = (GuideBase - GuideXh) / m.Xh;
        double F(double y) => GuideBase - (m.Baseline - y) * k;
        return (F(y0), F(y1));
    }

    private static HashSet<int> WordGaps(List<Group> groups, double? typicalH)
    {
        if (groups.Count < 3 || typicalH is not double t || t == 0) return [];
        var gaps = Enumerable.Range(0, groups.Count - 1).Select(k => groups[k + 1].X0 - groups[k].X1).ToList();
        double med = gaps.Order().ToList()[gaps.Count / 2];
        double limit = Py.Max(WordGap * Py.Max(med, 0.0), WordGapMin * t);
        return Enumerable.Range(0, gaps.Count).Where(k => gaps[k] > limit).Select(k => k + 1).ToHashSet();
    }

    private static string LatinWordFix(List<Segment> segments)
    {
        var chars = segments.Select(s => s.Text).ToList();
        var alts = segments.Select(s => s.Alternatives).ToList();
        var output = chars.ToList();
        int i = 0, n = chars.Count;
        static bool AsciiAlnum(string c) => Py.IsAscii(c) && Py.IsAsciiAlnum(c);
        static string SwapCase(string c) => new(c.Select(x => char.IsAsciiLetterUpper(x) ? char.ToLowerInvariant(x) : char.IsAsciiLetterLower(x) ? char.ToUpperInvariant(x) : x).ToArray());
        while (i < n)
        {
            if (!AsciiAlnum(chars[i])) { i++; continue; }
            int j = i;
            while (j < n && AsciiAlnum(chars[j])) j++;
            var word = chars.GetRange(i, j - i);
            var letters = word.Where(Py.IsAsciiAlpha).ToList();
            var digits = Enumerable.Range(i, j - i).Where(k => Py.IsAsciiDigit(chars[k])).ToList();
            string tail = string.Concat(word.Skip(Math.Max(0, word.Count - 2))).ToLowerInvariant();
            bool ordinal = digits.Count == 1 && digits[0] == i && tail is "st" or "nd" or "rd" or "th";
            if (letters.Count >= 2 && digits.Count == 1 && !ordinal)
            {
                bool upper = letters.Count(Py.IsUpperAscii) > letters.Count / 2.0;
                foreach (int k in digits)
                {
                    if (k == j - 1 && chars[k] == "1" && alts[k].Contains("!") && (j == n || !Py.IsAscii(chars[j])))
                    {
                        output[k] = "!";
                        continue;
                    }
                    string twinsOf = chars[k].Length == 1 && DigitTwins.TryGetValue(chars[k][0], out var tw) ? tw : "";
                    var twins = twinsOf.Select(c => c.ToString()).Where(t => alts[k].Contains(t)).ToList();
                    if (twins.Count > 0)
                    {
                        var pick = twins.Where(t => Py.IsUpperAscii(t) == upper).ToList();
                        if (pick.Count == 0) pick = twins;
                        string ch = pick[0];
                        if (CaseFree.Contains(ch, StringComparison.Ordinal) && Py.IsUpperAscii(ch) != upper) ch = SwapCase(ch);
                        output[k] = ch;
                    }
                }
                if (letters.Count >= 3)
                    for (int k = i; k < j; k++)
                    {
                        string ch = output[k];
                        if (ch.Length > 0 && CaseFree.Contains(ch, StringComparison.Ordinal) && Py.IsUpperAscii(ch) != upper && k > i)
                            output[k] = SwapCase(ch);
                    }
            }
            i = j;
        }
        return string.Concat(output);
    }

    // ------------------------------------------------------------------ the recognizer
    private readonly GlyphRecognizer? _recognizer;
    private readonly Lexicon _lexicon;
    private double? _typicalH;
    private HashSet<int> _wordGaps = [];
    private double _tiny = TinyPenalty;

    public LineGs02(GlyphRecognizer? recognizer, Lexicon lexicon) { _recognizer = recognizer; _lexicon = lexicon; }

    private static bool TooWide(List<Group> groups, int i, int j)
    {
        if (j - i < 2) return false;
        double width = groups[j - 1].X1 - groups[i].X0;
        double top = groups[i].Y0, bottom = groups[i].Y1;
        for (int k = i; k < j; k++) { top = Py.Min(top, groups[k].Y0); bottom = Py.Max(bottom, groups[k].Y1); }
        return width > MaxMergedAspect * Py.Max(bottom - top, 1e-3);
    }

    private static List<(int, int)> Spans(List<Group> groups)
    {
        var output = new List<(int, int)>();
        for (int i = 0; i < groups.Count; i++)
            for (int j = i + 1; j <= Math.Min(groups.Count, i + MaxSpan); j++)
            {
                if (j - i > 1)
                {
                    double maxGap = double.NegativeInfinity;
                    for (int k = i; k + 1 < j; k++) maxGap = Py.Max(maxGap, groups[k + 1].X0 - groups[k].X1);
                    if (maxGap > MaxGap || groups[j - 1].X1 - groups[i].X0 > MaxWidth) break;
                    if (TooWide(groups, i, j)) continue;
                }
                output.Add((i, j));
            }
        return output;
    }

    public Analysis Analyze(IReadOnlyList<IReadOnlyList<P>> strokes, (int W, int H) canvas, string mode, bool useMemory, bool guides)
    {
        double aspect = (double)canvas.W / Math.Max(1, canvas.H);
        var groups = StrokeGroups(strokes, aspect);
        double top = groups[0].Y0, bottom = groups[0].Y1;
        foreach (var g in groups) { bottom = Py.Max(bottom, g.Y1); top = Py.Min(top, g.Y0); }
        double lineH = Py.Max(.2, bottom - top);
        var spans = new List<((int, int), Span)>();
        var metrics = guides ? GuideMetrics(groups) : null;
        if (metrics is { } mm && FollowsGuides(mm)) metrics = null;
        string? second = mode is "auto" or "bilingual" ? "en" : null;
        foreach (var (i, j) in Spans(groups))
        {
            var idx = new List<int>();
            for (int k = i; k < j; k++) idx.AddRange(groups[k].Strokes);
            var part = idx.Order().Select(k => strokes[k]).ToList();
            double x0 = groups[i].X0, x1 = groups[i].X1, y0 = groups[i].Y0, y1 = groups[i].Y1;
            for (int k = i; k < j; k++)
            {
                x0 = Py.Min(x0, groups[k].X0); x1 = Py.Max(x1, groups[k].X1);
                y0 = Py.Min(y0, groups[k].Y0); y1 = Py.Max(y1, groups[k].Y1);
            }
            (double, double)? placement = null;
            if (guides) placement = metrics is { } m ? RemapPlacement(y0, y1, m) : (y0, y1);
            var cands = Recognise(part, canvas, mode, useMemory, placement, TopK);
            var sec = second is null ? [] : Recognise(part, canvas, second, useMemory, placement, SecondPassK);
            var secDict = new List<(string, double)>();
            foreach (var (t, s) in sec)
            {
                int at = secDict.FindIndex(e => e.Item1 == t);
                if (at >= 0) secDict[at] = (t, s); else secDict.Add((t, s));
            }
            spans.Add(((i, j), new Span { Start = i, End = j, Box = (x0, y0, x1, y1), Candidates = cands, Second = secDict }));
        }
        return new Analysis(groups, spans, lineH);
    }

    private List<(string, double)> Recognise(List<IReadOnlyList<P>> part, (int W, int H) canvas, string mode, bool useMemory,
        (double, double)? placement, int limit) =>
        _recognizer!.Recognize(part, mode, limit, useMemory, canvas, placement).Select(c => (c.Text, c.Score)).ToList();

    private List<(string Text, double Score)> Candidates(Span span)
    {
        if (span.Second.Count == 0) return span.Candidates;
        double width = span.Box.X1 - span.Box.X0;
        if (_typicalH is double r && r != 0 && width > SecondMaxWidth * r) return span.Candidates;
        var merged = new List<(string Text, double Score)>();
        foreach (var (t, s) in span.Candidates)
        {
            int at = merged.FindIndex(e => e.Text == t);
            if (at >= 0) merged[at] = (t, s); else merged.Add((t, s));
        }
        foreach (var (ch, sc0) in span.Second)
        {
            double sc = sc0 - SecondDiscount;
            int at = merged.FindIndex(e => e.Text == ch);
            if (sc > (at >= 0 ? merged[at].Score : -1.0))
            {
                if (at >= 0) merged[at] = (ch, sc); else merged.Add((ch, sc));
            }
        }
        return merged.OrderBy(kv => -kv.Score).ThenBy(kv => kv.Text, Py.Order).ToList();
    }

    private static double? Found(List<(string Text, double Score)> candidates, string ch)
    {
        double? found = null;
        foreach (var (t, s) in candidates) if (t == ch) found = s;   // dict(...): the last one wins
        return found;
    }

    private string? InkClass(Span span)
    {
        if (_typicalH is not double r || r == 0) return null;
        double width = span.Box.X1 - span.Box.X0, height = span.Box.Y1 - span.Box.Y0;
        if (height < .35 * r && width < .35 * r) return "dot";
        if (height < .25 * r) return "dash";
        return null;
    }

    private (double S, double Width) SpanScore(Span span, string text, double score, double lineH)
    {
        double width = span.Box.X1 - span.Box.X0;
        double s = score;
        if (_tiny != 0)
        {
            string? cls = InkClass(span);
            if (cls == "dot") s -= DotMarks.Contains(text) ? 0.0 : _tiny;
            else if (cls == "dash") s -= DashMarks.Contains(text) ? 0.0 : _tiny;
        }
        if (ScriptOf(text) == "hanzi")
        {
            double rf = lineH;
            if (_typicalH is double t && t != 0) rf = Py.Min(lineH, t * HanziRefScale);
            double ratio = width / rf;
            s -= NarrowPenalty * Py.Max(0.0, .62 - ratio) + WidePenalty * Py.Max(0.0, ratio - 1.25);
        }
        return (s, Py.Max(width, .05));
    }

    private void Prepare(List<Group> groups)
    {
        var hs = groups.Select(g => g.Y1 - g.Y0).Order().ToList();
        _typicalH = hs.Count >= 3 ? hs[hs.Count * 2 / 3] : null;
        _wordGaps = WordGaps(groups, _typicalH);
    }

    private List<int> Cuts(IReadOnlyList<(int I, int J, string Ch)> path)
    {
        if (_wordGaps.Count == 0) return [];
        return Enumerable.Range(0, path.Count).Where(c => c != 0 && _wordGaps.Contains(path[c].I)).ToList();
    }

    private double Coverage(string text, bool partial = false, IReadOnlyList<int>? cuts = null)
    {
        if (text.Length == 0) return 0.0;
        cuts ??= [];
        if (cuts.Count == 0 && _lexicon.Match(text)) return 1.0;
        var bounds = new List<int> { 0 };
        bounds.AddRange(cuts.Where(c => 0 < c && c < text.Length));
        bounds.Add(text.Length);
        double got = 0;
        for (int k = 0; k + 1 < bounds.Count; k++)
            got += CoverChunk(text[bounds[k]..bounds[k + 1]], partial && bounds[k + 1] == text.Length);
        return got / text.Length;
    }

    private double CoverChunk(string text, bool partial)
    {
        if (text.Length == 0) return 0.0;
        if (text.Length >= 2 && _lexicon.Match(text)) return text.Length;
        var covered = new double[text.Length];
        int pos = 0;
        var runs = TextRuns(text);
        for (int k = 0; k < runs.Count; k++)
        {
            string run = runs[k]; bool last = k == runs.Count - 1;
            if (run.Length >= 2)
            {
                if (_lexicon.Match(run)) for (int q = pos; q < pos + run.Length; q++) covered[q] = 1.0;
                else if (partial && last && _lexicon.IsPrefix(run)) for (int q = pos; q < pos + run.Length; q++) covered[q] = .5;
            }
            pos += run.Length;
        }
        foreach (var rx in Patterns)
            foreach (Match m in rx.Matches(text))
                if (m.Length >= 3)
                    for (int q = m.Index; q < m.Index + m.Length; q++) covered[q] = 1.0;
        return Py.Sum(covered);
    }

    private sealed record State(string Text, double Ws, double Wt, double Sw, string? Last, List<(int I, int J, string Ch)> Path);

    private double Partial(State st)
    {
        double b = st.Wt != 0 ? st.Ws / st.Wt : 0.0;
        return b + LexiconBonus * Coverage(st.Text, true, Cuts(st.Path)) - ScriptPenalty * st.Sw;
    }

    private double Final(State st)
    {
        double b = st.Wt != 0 ? st.Ws / st.Wt : 0.0;
        return b + LexiconBonus * Coverage(st.Text, false, Cuts(st.Path)) - ScriptPenalty * st.Sw;
    }

    public LineResult Decode(Analysis analysis, int limit = 5)
    {
        var groups = analysis.Groups; int n = groups.Count;
        Prepare(groups);
        var beams = new Dictionary<int, List<State>> { [0] = [new State("", 0.0, 0.0, 0, null, [])] };
        var beamOrder = new List<int> { 0 };
        for (int pos = 0; pos < n; pos++)
        {
            if (beams.TryGetValue(pos, out var current))
                foreach (var st in current.ToList())
                    foreach (var ((i, j), span) in analysis.Spans)
                    {
                        if (i != pos || TooWide(groups, i, j)) continue;
                        foreach (var (ch, score) in Candidates(span))
                        {
                            var (s, width) = SpanScore(span, ch, score, analysis.LineH);
                            string? scr; double addSw;
                            if (NeutralPunct.Contains(ch) && InkClass(span) is not null) { scr = st.Last; addSw = 0; }
                            else
                            {
                                scr = ScriptOf(ch);
                                bool both = (scr is "latin" or "digit") && (st.Last is "latin" or "digit");
                                addSw = st.Last is not null && scr != st.Last && !both ? 1 : 0;
                                if (addSw != 0 && _wordGaps.Contains(i)) addSw = GapSwitch;
                            }
                            var path = new List<(int, int, string)>(st.Path) { (i, j, ch) };
                            var next = new State(st.Text + ch, st.Ws + s * width, st.Wt + width, st.Sw + addSw, scr, path);
                            if (!beams.TryGetValue(j, out var list)) { beams[j] = list = []; beamOrder.Add(j); }
                            list.Add(next);
                        }
                    }
            foreach (int k in beamOrder.ToList())
                if (k > pos && beams[k].Count > Beam)
                {
                    var keyed = beams[k].Select(st => (st, key: Partial(st))).ToList();
                    beams[k] = keyed.OrderByDescending(e => e.key).Take(Beam).Select(e => e.st).ToList();
                }
        }
        var finals = new List<(string Text, double Total, List<(int I, int J, string Ch)> Path)>();
        foreach (var st in beams.GetValueOrDefault(n) ?? [])
        {
            double total = Final(st);
            int at = finals.FindIndex(f => f.Text == st.Text);
            if (at < 0) finals.Add((st.Text, total, st.Path));
            else if (total > finals[at].Total) finals[at] = (st.Text, total, st.Path);
        }
        var ranked = finals.OrderBy(f => -f.Total).Take(Math.Max(1, limit)).ToList();
        var texts = ranked.Select(f => (f.Text, Py.Round(f.Total, 4), Coverage(f.Text, false, Cuts(f.Path)) > 0)).ToList();
        var segments = new List<Segment>();
        if (ranked.Count > 0)
        {
            foreach (var (i, j, ch) in ranked[0].Path)
                segments.Add(new Segment { Text = ch, Alternatives = Candidates(analysis.Get(i, j)!).Select(c => c.Text).ToList() });
            string fixedText = LatinWordFix(segments);
            if (fixedText != texts[0].Item1)
            {
                var fixedChars = Py.Chars(fixedText).ToList();
                for (int k = 0; k < Math.Min(segments.Count, fixedChars.Count); k++) segments[k].Text = fixedChars[k];
                texts.Insert(0, (fixedText, texts[0].Item2, Coverage(fixedText) > 0));
                texts = texts.Take(Math.Max(1, limit)).ToList();
            }
        }
        return new LineResult(texts, segments);
    }

    // ------------------------------------------------------------------ alignment of a confirmed line
    public List<(string Ch, (int I, int J) Cut, bool Ok)>? Align(Analysis analysis, string text)
    {
        var groups = analysis.Groups;
        var chars = new List<string>(); var afterSpace = new List<bool>(); bool pending = false;
        foreach (string c in Py.Chars(text.Trim()))
        {
            if (c.Length == 1 && char.IsWhiteSpace(c[0])) { pending = true; continue; }
            chars.Add(c); afterSpace.Add(pending); pending = false;
        }
        int n = groups.Count;
        if (chars.Count == 0 || n == 0 || chars.Count > n) return null;
        Prepare(groups);
        double saved = _tiny; _tiny = 0;
        List<(int, int)>? got;
        try { got = AlignPath(analysis, chars, afterSpace); }
        finally { _tiny = saved; }
        if (got is null) return null;
        return AlignFinish(analysis, chars, got);
    }

    private List<(int, int)>? AlignPath(Analysis analysis, List<string> chars, List<bool> afterSpace)
    {
        var groups = analysis.Groups; int n = groups.Count;
        var best = new Dictionary<(int, int), (double Total, List<(int, int)> Path)> { [(0, 0)] = (0.0, []) };
        for (int pos = 0; pos < n; pos++)
            for (int k = 0; k < chars.Count; k++)
            {
                if (!best.TryGetValue((pos, k), out var cur)) continue;
                string ch = chars[k];
                foreach (var ((i, j), span) in analysis.Spans)
                {
                    if (i != pos || TooWide(groups, i, j)) continue;
                    if (n - j < chars.Count - k - 1) continue;
                    double? found = Found(Candidates(span), ch);
                    var (s, _) = SpanScore(span, ch, found is null ? AlignMissing : Py.Max(found.Value, AlignMissing), analysis.LineH);
                    double total = cur.Total + s;
                    if (afterSpace[k] && _wordGaps.Contains(i)) total += AlignSpaceBonus;
                    var key = (j, k + 1);
                    if (!best.TryGetValue(key, out var old) || total > old.Total)
                        best[key] = (total, [.. cur.Path, (i, j)]);
                }
            }
        return best.TryGetValue((n, chars.Count), out var g) ? g.Path : null;
    }

    private List<(int, int)>? SplitRun(Analysis analysis, int a, int b, List<string> chars)
    {
        var groups = analysis.Groups;
        int k = chars.Count;
        if (b - a < k) return null;
        if (k == 1) return [(a, b)];
        double x0 = groups[a].X0, x1 = groups[a].X1;
        for (int q = a; q < b; q++) { x0 = Py.Min(x0, groups[q].X0); x1 = Py.Max(x1, groups[q].X1); }
        double mean = (x1 - x0) / k;
        if (mean <= 0) return null;
        double Cost(int i, int j, string ch)
        {
            double hi = groups[i].X1, lo = groups[i].X0;
            for (int q = i; q < j; q++) { hi = Py.Max(hi, groups[q].X1); lo = Py.Min(lo, groups[q].X0); }
            double w = hi - lo;
            double c = Math.Pow((w - mean) / mean, 2);
            if (j < b)
            {
                double right = groups[a].X1;
                for (int q = a; q < j; q++) right = Py.Max(right, groups[q].X1);
                double gap = groups[j].X0 - right;
                c -= 1.0 * Py.Max(-.2, Py.Min(.5, gap / mean));
            }
            var span = analysis.Get(i, j);
            if (span is not null && Found(Candidates(span), ch) is double found) c -= 1.0 * found;
            return c;
        }
        var best = new Dictionary<(int, int), (double Total, List<(int, int)> Path)> { [(a, 0)] = (0.0, []) };
        for (int pos = a; pos < b; pos++)
            for (int q = 0; q < k; q++)
            {
                if (!best.TryGetValue((pos, q), out var cur)) continue;
                for (int j = pos + 1; j <= b; j++)
                {
                    if (b - j < k - q - 1 || (j == b) != (q == k - 1)) continue;
                    var key = (j, q + 1);
                    double total = cur.Total + Cost(pos, j, chars[q]);
                    if (!best.TryGetValue(key, out var old) || total < old.Total) best[key] = (total, [.. cur.Path, (pos, j)]);
                }
            }
        return best.TryGetValue((b, k), out var got) ? got.Path : null;
    }

    private List<(string, (int, int), bool)> AlignFinish(Analysis analysis, List<string> chars, List<(int I, int J)> cuts)
    {
        var groups = analysis.Groups;
        int k = 0;
        while (k < chars.Count)
        {
            if (ScriptOf(chars[k]) != "hanzi") { k++; continue; }
            int e = k;
            while (e < chars.Count && ScriptOf(chars[e]) == "hanzi") e++;
            int a = cuts[k].I, b = cuts[e - 1].J;
            var run = SplitRun(analysis, a, b, chars.GetRange(k, e - k));
            if (run is { Count: > 0 })
            {
                cuts.RemoveRange(k, e - k);
                cuts.InsertRange(k, run.Select(r => (r.Item1, r.Item2)));
            }
            k = e;
        }
        double Width((int I, int J) c)
        {
            double hi = groups[c.I].X1, lo = groups[c.I].X0;
            for (int q = c.I; q < c.J; q++) { hi = Py.Max(hi, groups[q].X1); lo = Py.Min(lo, groups[q].X0); }
            return hi - lo;
        }
        var widths = cuts.Select(Width).ToList();
        var hanziW = widths.Where((w, i) => ScriptOf(chars[i]) == "hanzi").Order().ToList();
        double? mid = hanziW.Count > 0 ? hanziW[hanziW.Count / 2] : null;
        var output = new List<(string, (int, int), bool)>();
        for (int i = 0; i < Math.Min(chars.Count, cuts.Count); i++)
        {
            string ch = chars[i]; var cut = cuts[i]; double w = widths[i];
            bool ok = true;
            string script = ScriptOf(ch);
            if (script == "hanzi")
            {
                double r = w / Py.Max(mid ?? double.NaN, 1e-6);
                ok = AlignHanziRatio.Item1 <= r && r <= AlignHanziRatio.Item2;
            }
            else if (script is "latin" or "digit")
            {
                var span = analysis.Get(cut.I, cut.J);
                ok = span is not null && InkClass(span) is null;
            }
            output.Add((ch, (cut.I, cut.J), ok));
        }
        return output;
    }
}
