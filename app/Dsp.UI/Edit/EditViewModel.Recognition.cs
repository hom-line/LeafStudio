using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.UI.Edit;

/// <summary>The marquee region's result of an OCR: the text, or a code (REGION_TOO_SMALL, OCR_LANGUAGE_MISSING,
/// OCR_UNAVAILABLE, ALGO_NOT_RUNNING, CANCELLED, or another AlgoException code).</summary>
public sealed record RegionOcrResult(string? Text, string? Code)
{
    internal RegionTextDraft? Draft { get; init; }
}

/// <summary>An automatic formula proposal (Tk _annot_formula_dialog's recognize(), legacy engine): the reviewed
/// proposal ("" when there is none), the reason when the review refused it, the info line, or a code.</summary>
public sealed record FormulaProposal(string Proposal, FormulaError? Reason, string Info, string? Code);

/// <summary>S4.14b: what ③ adds for recognition (spec 2.2): the marquee region (局部 OCR, 建立可編輯文字), inserting the
/// board's text, the automatic formula. Contract by Claude; bodies are the implementing branch's unless written here.
/// The services are set by the shell (null in a test that builds the view model alone: the actions then report
/// ALGO_NOT_RUNNING).</summary>
public sealed partial class EditViewModel
{
    /// <summary>The first background service while it runs (ocr-region, formula-propose).</summary>
    public Func<AlgoHost?>? RecognitionAlgo { get; set; }

    /// <summary>S4.8b2 (spec 2.3, 2.5; D194 A): ③'s whole-page OCR, the same contract and global preset as ⑥
    /// (send-time cancel, 150 s reply timeout, missing-language check). Set by the shell; null in tests that do not
    /// need it (the page OCR entry is then disabled).</summary>
    public DuplexScanPDF.Shell.UI.Restore.IRestoreOcr? PageOcr { get; set; }
    /// <summary>The OCR preset chosen in Settings → OCR (S4.13b; an ocr_multilang.LANGUAGE_PRESETS name).</summary>
    public Func<string>? OcrPreset { get; set; }
    /// <summary>The second service (D192), started on first use off the UI thread; the task fails with an AlgoException
    /// (its code) when it cannot start.</summary>
    public Func<CancellationToken, Task<HandwritingOps>>? HandwritingService { get; set; }

    private bool _handwritingRequested;

    /// <summary>Asks the page to open the handwriting board (the component card's GlyphSense 設定). The page may not
    /// exist yet: it calls <see cref="TakeHandwritingRequest"/> when it is attached and on
    /// <see cref="HandwritingRequested"/>, and opens the board when that returns true (as a click on ✍ 手寫文字).
    /// Written by Claude.</summary>
    public void RequestHandwriting()
    {
        _handwritingRequested = true;
        HandwritingRequested?.Invoke();
    }

    public event Action? HandwritingRequested;

    /// <summary>True once per request.</summary>
    public bool TakeHandwritingRequest()
    {
        bool r = _handwritingRequested;
        _handwritingRequested = false;
        return r;
    }

    // ---- the marquee region (Tk _marquee_area, _annot_region_text_info)
    /// <summary>The last marquee drag that selected (SelectInRect's rectangle, sorted: left, top, right, bottom, page
    /// fractions) and its page; null after a drag that was too small, a page change, leaving the marquee mode
    /// (MarqueeMode off, Esc, a brush) and after 建立可編輯文字 / a region text is applied (Tk _annot_clear_marquee).</summary>
    public (double Left, double Top, double Right, double Bottom)? MarqueeArea { get => _marqueeArea; }
    public string? MarqueePageUid { get => _marqueePageUid; }

    private (double Left, double Top, double Right, double Bottom)? _marqueeArea;
    private string? _marqueePageUid;

    private void SetMarquee((double Left, double Top, double Right, double Bottom)? area, string? uid)
    {
        if (_marqueeArea == area && _marqueePageUid == uid) return;
        _marqueeArea = area;
        _marqueePageUid = uid;
        _selectionRevision++;
        if (_recognition?.Selection is not null) CancelRecognition();
        CancelEditRepair();
        Raise(nameof(MarqueeArea));
        Raise(nameof(MarqueePageUid));
        Raise(nameof(CanRecognizeRegion));
    }

    internal void ClearMarquee() => SetMarquee(null, null);
    internal void ReportNoHandwritingPage() => Status = _t("edit.hw.no_page");
    internal void ReportEmptyRegionText() => Status = _t("edit.group.text.empty");

    /// <summary>The centre and size of the current selection in page fractions.</summary>
    public (double X, double Y, double W, double H)? RegionTextInfo() =>
        MarqueeArea is { } a && MarqueePageUid == CurrentPage?.Uid
            ? ((a.Left + a.Right) / 2, (a.Top + a.Bottom) / 2, a.Right - a.Left, a.Bottom - a.Top) : null;

    /// <summary>The text dialog's apply when it was opened from the region (Tk _annot_text_dialog with ocr_info): a text
    /// object at <see cref="RegionTextInfo"/>'s box (not TextBox's size), family / size / colour as given;
    /// <paramref name="cover"/> (the dialog's checkbox, on by default for a region) gives the white background (E-D4;
    /// Tk's soft background patch is D188's). One undo step, selected, the marquee cleared. Null for blank text, no
    /// region or another page.</summary>
    public string? AddRegionText(string text, string family, int size, string colour, bool cover)
        => AddRegionText(text, family, size, colour, cover, null);

    internal string? AddRegionText(string text, string family, int size, string colour, bool cover, OcrBounds? position)
    {
        if (string.IsNullOrWhiteSpace(text) || CurrentPage is not { } page || RegionTextInfo() is not { } box) return null;
        if (position is { } bounds) box = bounds.Centered;
        var obj = new PageObject(Guid.NewGuid().ToString("N"), page.Uid, "text", X: box.X, Y: box.Y, W: box.W, H: box.H,
            Text: text, FontFamily: family, FontSize: Math.Clamp(size, 6, 144), TextColor: colour, Background: cover ? "#FFFFFF" : "");
        Document.AddObject(obj);
        MarqueeMode = false;
        SetTool("select");
        SelectObjects([obj.Id]);
        return obj.Id;
    }

    // ---- the board's insert (Tk _annot_handwriting_dialog.insert_confirmed)
    /// <summary>The board's insert, bound to <paramref name="pageUid"/> (the page shown when the board opened). Another
    /// page now: false (the board shows "edit.hw.page_changed"). <paramref name="ink"/> with strokes: one group of pen
    /// ink objects (stroke #1f2a3a, width clamp(size / 14, .8, 3), opacity 100, the given boxes and points, one new
    /// InkGroupId, InkStartedMs = InkFinishedMs = Clock()), all selected, status "edit.hw.inserted_ink"; otherwise a
    /// text object at (.5, .5) with <see cref="HandwritingTextBox"/>'s size, Microsoft JhengHei, the size, #000000, no
    /// background, selected, status "edit.hw.inserted". One undo step either way; the next stroke does not join a
    /// group (Tk _ink_recent = None).</summary>
    public bool InsertHandwriting(string pageUid, string value, int fontSize, HwFont? ink)
    {
        if (CurrentPage?.Uid != pageUid || string.IsNullOrWhiteSpace(value)) return false;
        _recentStroke = null;
        MarqueeMode = false;
        SetTool("select");
        if (ink is { Missing.Length: 0, Strokes.Count: > 0 })
        {
            string group = Guid.NewGuid().ToString("N");
            long now = Clock();
            double width = Math.Clamp(fontSize / 14.0, .8, 3);
            var objects = ink.Strokes.Select(s => new PageObject(Guid.NewGuid().ToString("N"), pageUid, "ink",
                X: s.X, Y: s.Y, W: s.W, H: s.H, Stroke: "#1f2a3a", StrokeWidth: width, Opacity: 100, Brush: "pen",
                Points: s.Points.Select(p => new ObjectPoint(p.X, p.Y)).ToList(), InkGroupId: group,
                InkStartedMs: now, InkFinishedMs: now)).ToList();
            Document.AddObjects(objects);
            SelectObjects(objects.Select(o => o.Id).ToList());
            Status = _t("edit.hw.inserted_ink");
        }
        else
        {
            var (w, h) = HandwritingTextBox(value, fontSize);
            var obj = new PageObject(Guid.NewGuid().ToString("N"), pageUid, "text", X: .5, Y: .5, W: w, H: h,
                Text: value, FontFamily: "Microsoft JhengHei", FontSize: fontSize, TextColor: "#000000");
            Document.AddObject(obj);
            SelectObjects([obj.Id]);
            Status = _t("edit.hw.inserted");
        }
        return true;
    }

    /// <summary>handwriting_core.text_box_size: units = 1.0 per character above U+00FF, else .55 (code points);
    /// width = max(.08, min(.86, units x size / 595 x 1.32 + .035)); height = max(.038, min(.12, size / 842 x 2.7)).
    /// Written by Claude.</summary>
    public static (double W, double H) HandwritingTextBox(string text, int fontSize)
    {
        double units = 0;
        foreach (var rune in text.EnumerateRunes()) units += rune.Value > 255 ? 1.0 : 0.55;
        double width = Math.Max(.08, Math.Min(.86, units * fontSize / 595 * 1.32 + .035));
        double height = Math.Max(.038, Math.Min(.12, fontSize / 842.0 * 2.7));
        return (width, height);
    }

    // ---- the automatic formula (Tk _annot_formula_dialog, mode 'auto')
    /// <summary>The automatic dialog's strokes (Tk): FormulaTargets, then, when there are more than three and
    /// FormulaOps.FractionParts finds a fraction, only its parts (above, bar, below).</summary>
    public IReadOnlyList<PageObject> AutoFormulaTargets(string? clickedId)
    {
        var strokes = FormulaTargets(clickedId);
        if (strokes.Count <= 3 || FormulaOps.FractionParts(strokes) is not { } parts) return strokes;
        var ids = parts.Above.Append(parts.Bar).Concat(parts.Below).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        return strokes.Where(s => ids.Contains(s.Id)).ToList();
    }

    /// <summary>One attempt of the legacy engine (the AI engine is disabled, D186), off the UI thread:
    /// AlgoOps.FormulaPropose(FormulaOps.TkInk of the strokes) → (guess, detected); then, as Tk's poll, a non-empty guess
    /// goes through FormulaOps.Review(guess, fractionExpected) (fractionExpected: FractionParts of the strokes is not
    /// null). Info "edit.formula.auto.legacy_info". Codes: OCR_UNAVAILABLE (no Tesseract), ALGO_NOT_RUNNING, or the
    /// AlgoException's. <paramref name="variant"/> "normal" or "contrast" (Tk passes it to the AI engine only; the
    /// legacy engine ignores it).</summary>
    public async Task<FormulaProposal> ProposeFormula(IReadOnlyList<string> strokeIds, string variant, CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested) return new("", null, "", "CANCELLED");
        var host = RecognitionAlgo?.Invoke();
        if (host is null) return new("", null, "", "ALGO_NOT_RUNNING");
        string? uid = CurrentPage?.Uid;
        var onPage = Document.Objects.Where(o => o.PageUid == uid && o.Kind == "ink").ToDictionary(o => o.Id);
        var strokes = strokeIds.Where(onPage.ContainsKey).Select(id => onPage[id]).ToList();
        string info = _t("edit.formula.auto.legacy_info");
        if (strokes.Count == 0) return new("", null, info, null);
        try
        {
            return await Task.Run(() =>
            {
                // Tk's legacy engine ignores the contrast variant.
                var (guess, _) = new AlgoOps(host).FormulaPropose(strokes.Select(FormulaOps.TkInk));
                var (proposal, reason) = guess.Length == 0 ? ("", null) : FormulaOps.Review(guess, FormulaOps.FractionParts(strokes) is not null);
                return new FormulaProposal(proposal, reason, info, null);
            }, cancel).WaitAsync(cancel);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return new("", null, "", "CANCELLED"); }
        catch (AlgoException e) { return new("", null, "", e.Code); }
    }
}
