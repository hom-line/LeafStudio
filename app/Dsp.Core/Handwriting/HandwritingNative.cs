using P = (double X, double Y);

namespace DuplexScanPDF.Dsp.Handwriting;

/// <summary>S5.1e2: algo/handwriting_ops.py's recognize, _learn_line, imitated-add and warm in C# (the Tk board's
/// handwriting_dialog logic, copied there line for line). Arguments are checked by HandwritingOps first.</summary>
internal static class HandwritingNative
{
    private const string WordSource = "GS-0.2 單詞";
    private static readonly object LinesLock = new();
    private static (string Token, LineGs02.Analysis Analysis)? _line;   // the last line analysis only


    /// <summary>_imitated_chars: my characters plus the Hanzi of the remembered phrases, sorted.</summary>
    public static List<string> ImitatedChars(HandwritingMemoryStore store)
    {
        var chars = new HashSet<string>(StringComparer.Ordinal);
        try { chars.UnionWith(Py.Chars(MyCharsStore.Load(store.Root))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try
        {
            if (store.Enabled())
                foreach (string phrase in store.Phrases(2000))
                    chars.UnionWith(Py.Chars(phrase).Where(Py.InHanziRange));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or AlgoException) { }
        return chars.Order(Py.Order).ToList();
    }

    private static (string Key, IReadOnlyList<BankItem> Items)? Confirmed(HandwritingMemoryStore store)
    {
        var (key, items) = ConfirmedStore.Load(store.Root);
        return key is not null && items.Count > 0 ? (key, items.Select(e => e.Item).ToList()) : null;
    }

    private static (IReadOnlyList<IReadOnlyList<P>> Strokes, bool Applied) Steady(IReadOnlyList<IReadOnlyList<P>> strokes, (int W, int H) board, string mode)
    {
        double k = (double)board.W / Math.Max(1, board.H);
        var square = strokes.Select(s => (IReadOnlyList<P>)s.Select(p => (p.X * k, p.Y)).ToArray()).ToList();
        double? size = null;
        if (mode != "single")
        {
            var ys = square.SelectMany(s => s).Select(p => p.Y).ToList();
            size = ys.Count > 0 ? Py.Max(ys.Max() - ys.Min(), .05) : null;
        }
        var (output, applied) = InputFilter.Steady(square, size, 1.0 / Math.Max(1, board.H));
        if (!applied) return (strokes, false);
        return (output.Select(s => (IReadOnlyList<P>)s.Select(p => (p.X / k, p.Y)).ToArray()).ToList(), true);
    }

    public static HwRecognition Recognize(HandwritingMemoryStore store, string? userData, IReadOnlyList<IReadOnlyList<P>> strokes,
        (int W, int H) board, HwOptions o)
    {
        string mode = o.Mode, language = o.Scope;
        bool useMemory = o.Memory, useV799 = o.V799, useV7910 = o.V7910 && useV799, useGs01 = o.Gs01 && useV7910;
        string engine = useGs01 ? "gs01" : useV7910 ? "v7910" : useV799 ? "v799" : "v798";
        if (engine == "gs01" && !AuthorBank.AvailableNoWait()) engine = "v7910";
        string steadyNote = "";
        if (o.Steady)
        {
            (strokes, bool applied) = Steady(strokes, board, mode);
            if (applied) steadyNote = "；已套用防手抖（只影響辨識，不改筆跡）";
        }
        var allYs = strokes.SelectMany(s => s).Select(p => p.Y).ToList();
        (double, double)? placement = o.Guides && allYs.Count > 0 ? (allYs.Min(), allYs.Max()) : null;
        var imitated = o.Imitated && engine == "gs01" ? ImitatedChars(store) : [];
        bool useImitated = imitated.Count > 0;
        var confirmed = useMemory && engine == "gs01" ? Confirmed(store) : null;
        var lexiconExtra = new List<string>();
        if (mode != "single")
        {
            try { lexiconExtra = useMemory ? store.Phrases(2000) : []; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or AlgoException) { lexiconExtra = []; }
        }
        AuthorBank? singleBank = null;
        if (useImitated || confirmed is not null) singleBank = AuthorBank.Shared(imitated: imitated, confirmed: confirmed);
        var recognizer = new GlyphRecognizer(store, engine,
            engine is "v7910" or "gs01" ? GlyphRecognizer.LoadCalibration(userData) : null, singleBank);
        string note = "GlyphSense 實驗版：" + engine switch
        {
            "gs01" => "GS-0.1 作者手寫模板＋V7.9.10 結構證據（可回退）",
            "v7910" => "V7.9.10 結構特徵＋漢字部件證據（可回退）",
            "v799" => "已回退 V7.9.9 多語結構排序",
            _ => "已回退 V7.9.8 排序",
        } + (placement is not null ? "；四線格位置已使用" : "") + (useImitated ? "；含模仿字形（你沒寫過的字）" : "")
          + (confirmed is { } cf ? $"；含你確認過的字 {cf.Items.Count} 個" : "") + steadyNote + "；分數非機率";
        var merged = new List<(string Text, string Source, double? Score)>();
        int groups = 1;
        LineGs02.Analysis? analysis = null;
        if (mode != "single") groups = LineGs02.StrokeGroups(strokes, (double)board.W / Math.Max(1, board.H)).Count;
        if (mode == "line" || (mode == "auto" && groups > 1))
        {
            var lineRecognizer = recognizer;
            if (engine == "gs01")
            {
                var realBank = AuthorBank.Shared(synthetic: 0, imitated: imitated, confirmed: confirmed);
                if (realBank is not null) lineRecognizer = new GlyphRecognizer(store, engine, recognizer.Calibration, realBank);
            }
            var reader = new LineGs02(lineRecognizer, LineGs02.LoadLexicon(lexiconExtra));
            analysis = reader.Analyze(strokes, board, language, useMemory, o.Guides);
            var line = reader.Decode(analysis, 5);
            merged = line.Texts.Select(t => (t.Text, WordSource + (t.InLexicon ? "・詞庫" : ""), (double?)t.Score)).ToList();
            var parts = line.Segments.Select(seg =>
            {
                var alts = seg.Alternatives.Where(a => a != seg.Text).Take(3).ToList();
                return seg.Text + (alts.Count > 0 ? "（" + string.Join("、", alts) + "）" : "");
            });
            note = $"GS-0.2 單詞模式：{line.Segments.Count} 個字｜逐字候選：" + string.Join("｜", parts) + "｜可在下方欄位修改單一字；分數非機率";
        }
        if (mode == "single" || (mode == "auto" && groups <= 1))
            merged.AddRange(recognizer.Recognize(strokes, language, 5, useMemory, board, placement).Select(c => (c.Text, c.Source, (double?)c.Score)));
        // _poll: the list lines and the status line
        var candidates = new List<HwCandidate>();
        foreach (var (text, source, score) in merged)
        {
            string detail = " · " + source + (score is double s ? " · 相似度 " + Py.F2(s) : "");
            candidates.Add(new HwCandidate(text, source, score, text + detail, text + HandwritingTranslations.En(detail)));
        }
        bool hasValues = merged.Any(c => c.Text.Length > 0);
        bool wordMode = merged.Count > 0 && merged[0].Source.StartsWith(WordSource, StringComparison.Ordinal);
        string status;
        if (hasValues && merged.Count >= 2 && !wordMode)
        {
            var (first, second) = (merged[0], merged[1]);
            status = first.Score is double a && second.Score is double b && a - b <= .035
                ? $"候選歧義：「{first.Text}」／「{second.Text}」分數接近；請依文字或公式情境人工確認，相似度不是正確機率。"
                : note;
        }
        else status = hasValues ? note : "辨識引擎沒有找到文字；可人工輸入（結果不是模型成功的證據）";
        string? token = null;
        if (analysis is not null)
        {
            token = Guid.NewGuid().ToString("N");
            lock (LinesLock) _line = (token, analysis);
        }
        return new HwRecognition(engine, candidates, note, HandwritingTranslations.En(note), status, HandwritingTranslations.En(status), token);
    }

    /// <summary>The line analysis kept under <paramref name="token"/> (null when it is not the last one).</summary>
    public static LineGs02.Analysis? Line(string? token)
    {
        lock (LinesLock) return token is not null && _line is { } l && l.Token == token ? l.Analysis : null;
    }

    /// <summary>_learn_line after the analysis was found and the ink checked: the confirmed characters learned.</summary>
    public static string LearnLine(HandwritingMemoryStore store, LineGs02.Analysis analysis, string text,
        IReadOnlyList<IReadOnlyList<P>> ink, (int W, int H) dims)
    {
        List<(string Ch, (int I, int J) Cut, bool Ok)>? cuts;
        try { cuts = new LineGs02(null, LineGs02.LoadLexicon()).Align(analysis, text); }
        catch (Exception e) when (e is ArgumentException or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException) { return ""; }
        if (cuts is null || cuts.Count == 0) return "";
        var groups = analysis.Groups;
        var items = new List<ConfirmedStore.Entry?>();
        try
        {
            foreach (var (ch, (i, j), ok) in cuts)
            {
                if (!ok || LineGs02.ScriptOf(ch) != "hanzi") continue;
                var idx = groups.Skip(i).Take(Math.Max(0, j - i)).SelectMany(g => g.Strokes).Order().ToList();
                if (idx.Count == 0 || idx[^1] >= ink.Count) return "";
                var item = ConfirmedStore.ItemFromInk(ch, idx.Select(k => ink[k]).ToList(), dims);
                if (item is not null) items.Add(item);
            }
            return ConfirmedStore.Add(items, store.Root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
    }

    /// <summary>handwriting-memory imitated-add.</summary>
    public static HwImitated AddImitated(HandwritingMemoryStore store, string text)
    {
        string added = MyCharsStore.Add(text, store.Root);
        var have = AuthorBank.LoadImitated().Select(it => it.Char).ToHashSet(StringComparer.Ordinal);
        var real = AuthorBank.Shared(synthetic: 0);
        var written = real is not null ? real.CategoryOf.Keys.ToHashSet(StringComparer.Ordinal) : [];
        var chars = Py.Chars(text).Distinct(StringComparer.Ordinal).Where(Py.InHanziRange).ToList();
        return new HwImitated(added, string.Concat(chars.Where(have.Contains)), string.Concat(chars.Where(written.Contains)),
            string.Concat(chars.Where(c => !have.Contains(c) && !written.Contains(c))));
    }

    /// <summary>handwriting-memory warm (the board's warm-up thread, imitated switch on).</summary>
    public static bool Warm(HandwritingMemoryStore store)
    {
        try
        {
            GlyphRecognizer.Warm();
            var imitated = ImitatedChars(store);
            bool ready = false;
            foreach (int? n in new int?[] { null, 0 })
            {
                var bank = AuthorBank.Shared(synthetic: n, imitated: imitated);
                if (bank is not null) { bank.BuildVectors(); ready = true; }
            }
            return ready;
        }
        catch (Exception) { return false; }
    }
}
