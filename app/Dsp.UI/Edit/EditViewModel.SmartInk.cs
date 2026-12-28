using System.ComponentModel;
using DuplexScanPDF.Collection;

namespace DuplexScanPDF.Shell.UI.Edit;

// S4.14a (S4_14_SMART_INK_SPEC 2.1, D187 A): smart ink in mode ③. Contract by Claude (the signatures and what they
// do); bodies by Claude too (Codex was out of quota; the user chose "Claude does it"). Shell.Tests T120-T122 call
// these. Every change of the document is ONE undo step (DocumentModel.AddObject / Apply). Statuses use the ShellText
// keys named below with "edit." in front ("group.none" is "edit.group.none"; zh texts are the Tk version's where Tk
// has one).
public sealed partial class EditViewModel
{
    private bool _smartHold = true, _axisSnap = true, _referenceSnap = true, _autoGroup = true, _marqueeMode;
    private int _groupPauseMs = InkGroups.DefaultPauseMs;
    private List<string> _selected = [];
    private bool _syncingSelection;
    // the previous free pen / pencil stroke (Tk _ink_recent): a new stroke may join its group
    private string? _recentStroke;

    // ---- options (the brush menu's check items; Tk defaults; not saved, as Tk)
    /// <summary>智慧長按校準（停住約 0.7 秒）, default on.</summary>
    public bool SmartHold { get => _smartHold; set => Set(ref _smartHold, value); }
    /// <summary>智慧直線：靠近水平／垂直時輕微吸附, default on.</summary>
    public bool AxisSnap { get => _axisSnap; set => Set(ref _axisSnap, value); }
    /// <summary>智慧直線：吸附初次校準線（方向／端點）, default on.</summary>
    public bool ReferenceSnap { get => _referenceSnap; set => Set(ref _referenceSnap, value); }
    /// <summary>連續筆畫智慧分組（不自動改寫）, default on. Off: new strokes get no group (Tk: _ink_recent cleared).</summary>
    public bool AutoGroup
    {
        get => _autoGroup;
        set
        {
            if (!value) _recentStroke = null;
            Set(ref _autoGroup, value);
        }
    }
    /// <summary>筆畫間隔（毫秒）: the longest pause that still joins (InkGroups.DefaultPauseMs; Tk's dialog accepts 300..5000).</summary>
    public int GroupPauseMs { get => _groupPauseMs; set => Set(ref _groupPauseMs, Math.Clamp(value, 300, 5000)); }

    /// <summary>Unix milliseconds now; a test replaces it to control the pause between strokes.</summary>
    public Func<long> Clock { get; set; } = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    // ---- selection (S4.14a adds several selected objects: Ctrl+click and the marquee)
    /// <summary>The selected objects of the current page, in document order. Repair.SelectedObject (② and ③'s single
    /// selection) is always the first of them, or null; selecting one object there makes this list that one.</summary>
    public IReadOnlyList<string> SelectedIds => _selected;

    private void InitSmartInk() => Repair.PropertyChanged += OnRepairChanged;

    private void OnRepairChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_syncingSelection || e.PropertyName != nameof(Repair.SelectedObject)) return;
        string? id = Repair.SelectedObject;
        if (id is null ? _selected.Count == 0 : _selected.Count > 0 && _selected[0] == id) return;
        _selected = id is null ? [] : [id];
        Raise(nameof(SelectedIds));
    }

    /// <summary>The selection without objects that are gone or not on the current page (after a document change).</summary>
    private void PruneSelection()
    {
        var kept = Ordered(_selected);
        if (kept.SequenceEqual(_selected)) return;
        _selected = kept;
        SyncRepair();
        Raise(nameof(SelectedIds));
    }

    private List<string> Ordered(IEnumerable<string> ids)
    {
        var wanted = ids.ToHashSet(StringComparer.Ordinal);
        string? uid = CurrentPage?.Uid;
        return Document.Objects.Where(o => o.PageUid == uid && wanted.Contains(o.Id)).Select(o => o.Id).ToList();
    }

    private void SyncRepair()
    {
        string? first = _selected.Count > 0 ? _selected[0] : null;
        if (Repair.SelectedObject == first) return;
        _syncingSelection = true;
        try { Repair.SelectObject(first); }
        finally { _syncingSelection = false; }
    }

    /// <summary>Selects exactly these objects (unknown ids or other pages are left out).</summary>
    public void SelectObjects(IReadOnlyList<string> ids)
    {
        _selected = Ordered(ids);
        SyncRepair();
        Raise(nameof(SelectedIds));
    }

    /// <summary>Ctrl+click: adds the object to, or takes it out of, the selection.</summary>
    public void ToggleSelected(string id)
    {
        if (_selected.Contains(id)) SelectObjects(_selected.Where(s => s != id).ToList());
        else SelectObjects([.. _selected, id]);
    }

    /// <summary>The marquee released (page fractions, any corner order), Tk's marquee release and
    /// _annot_selection_from_region: when width x .75 + height x .25 &gt; .009, the current page's objects whose box
    /// intersects it are selected (<paramref name="append"/> (Ctrl): added to the selection) and the count returned
    /// (status "marquee.selected" / "marquee.empty"); a smaller drag returns -1 and clears the selection unless
    /// appending. The marquee is the "▧ 框選／校準" mode of the toolbar, or Ctrl+drag on an empty spot in select.</summary>
    public int SelectInRect(double x0, double y0, double x1, double y1, bool append = false)
    {
        double l = Math.Min(x0, x1), r = Math.Max(x0, x1), t = Math.Min(y0, y1), b = Math.Max(y0, y1);
        if ((r - l) * .75 + (b - t) * .25 <= .009)
        {
            ClearMarquee();
            if (!append) SelectObjects([]);
            return -1;
        }
        string? uid = CurrentPage?.Uid;
        SetMarquee(uid is null ? null : (l, t, r, b), uid);
        var hit = Document.Objects.Where(o => o.PageUid == uid && o.X - o.W / 2 <= r && o.X + o.W / 2 >= l
            && o.Y - o.H / 2 <= b && o.Y + o.H / 2 >= t).Select(o => o.Id).ToList();
        SelectObjects(append ? [.. _selected, .. hit] : hit);
        int n = _selected.Count;
        Status = n > 0 ? string.Format(_t("edit.marquee.selected"), n) : _t("edit.marquee.empty");
        return n;
    }

    /// <summary>The marquee mode (the toolbar's ▧ button toggles it; Esc and choosing a brush end it).</summary>
    public bool MarqueeMode
    {
        get => _marqueeMode;
        set
        {
            Set(ref _marqueeMode, value);
            if (!value) ClearMarquee();
        }
    }

    // ---- draw and hold
    /// <summary>A hold gesture for a stroke starting now on a page picture of <paramref name="pageWidth"/> x
    /// <paramref name="pageHeight"/> pixels; enabled when <see cref="SmartHold"/> is on, the tool is pen, pencil or
    /// highlighter and the brush mode is free.</summary>
    public HoldGesture BeginHold(double pageWidth, double pageHeight) =>
        new(pageWidth, pageHeight, SmartHold && (_tool is "pen" or "pencil" or "highlighter") && Brush.Mode == "free", AxisSnap, ReferenceSnap);

    /// <summary>Pointer up for a stroke with a hold gesture: <see cref="HoldGesture.Release"/> decides. "free":
    /// <see cref="EndStroke"/>; "line": a straight stroke of the brush through the candidate's ends (no group, and the
    /// next stroke does not join it); "shape": SmartInk.ShapeOf. The new object's id, or null. Status "smart.line" /
    /// "smart.shape".</summary>
    public string? EndHold(HoldGesture hold, StrokeRecorder stroke, (double X, double Y) cursor, bool shift, double renderWidth, double renderHeight)
    {
        string decision = hold.Release(cursor, shift);
        if (decision == "free" || hold.Candidate is not { } candidate || _tool == "select" || CurrentPage is not { } page)
            return EndStroke(stroke, renderWidth, renderHeight);
        string id = Guid.NewGuid().ToString("N");
        long now = Clock();
        long duration = stroke.Samples.Count > 0 ? stroke.Samples[^1].Time ?? 0 : 0;
        PageObject? made;
        if (decision == "line")
        {
            var (p0, p1) = (candidate.Points[0], candidate.Points[1]);
            made = InkOps.Stroke(id, page.Uid, Brush with { Mode = "straight" },
                [new ObjectPoint(p0.X, p0.Y), new ObjectPoint(p1.X, p1.Y)], renderWidth, renderHeight);
        }
        else
        {
            made = SmartInk.ShapeOf(candidate, id, page.Uid, Brush);
        }
        if (made is null) return EndStroke(stroke, renderWidth, renderHeight);
        if (made.Kind == "ink") made = made with { InkStartedMs = now - duration, InkFinishedMs = now };
        _recentStroke = null;
        Document.AddObject(made);
        Status = decision == "line" ? _t("edit.smart.line") : string.Format(_t("edit.smart.shape"), _t("edit.smart.shape." + candidate.Shape));
        return made.Id;
    }

    /// <summary>S4.14a part of EndStroke: the times and the group of a new stroke (before it is added).</summary>
    private PageObject Grouped(PageObject made, StrokeRecorder stroke, double renderWidth, double renderHeight)
    {
        long now = Clock();
        long duration = stroke.Samples.Count > 0 ? stroke.Samples[^1].Time ?? 0 : 0;
        made = made with { InkStartedMs = now - duration, InkFinishedMs = now };
        bool groupable = made.Kind == "ink" && (made.Brush is "pen" or "pencil") && Brush.Mode == "free" && AutoGroup;
        if (!groupable)
        {
            _recentStroke = null;
            return made;
        }
        string gid = Guid.NewGuid().ToString("N");
        if (_recentStroke is { } recentId && Document.Objects.FirstOrDefault(o => o.Id == recentId) is { InkGroupId.Length: > 0 } previous
            && InkGroups.ShouldJoin(InkGroups.Envelope(previous), InkGroups.Envelope(made), InkGroups.ReferencePageSize(renderWidth, renderHeight), GroupPauseMs))
            gid = previous.InkGroupId;
        _recentStroke = made.Id;
        return made with { InkGroupId = gid };
    }

    /// <summary>After the stroke is added: the joined group's box and status.</summary>
    private void AnnounceGroup(PageObject made)
    {
        if (made.InkGroupId.Length == 0) return;
        var group = Document.Objects.Where(o => o.PageUid == made.PageUid && o.Kind == "ink" && o.InkGroupId == made.InkGroupId).ToList();
        if (group.Count < 2) return;
        Status = string.Format(_t("edit.group.joined"), group.Count);
        GroupJoined?.Invoke(group.Select(o => o.Id).ToList());
    }

    // ---- groups
    /// <summary>Raised when a new stroke joins a group of two or more (the ids): the page draws the dashed
    /// InkGroups.HighlightColor box for InkGroups.HighlightMs. Status "group.joined" with the count.</summary>
    public event Action<IReadOnlyList<string>>? GroupJoined;

    /// <summary>InkGroups.Members of the current page and <see cref="SelectedIds"/>.</summary>
    public IReadOnlyList<PageObject> GroupMembers() =>
        CurrentPage is { } page ? InkGroups.Members(Document.Objects, page.Uid, _selected) : [];

    /// <summary>選取最近／目前群組: selects <see cref="GroupMembers"/>; their count (0: status "group.none").</summary>
    public int SelectCurrentGroup()
    {
        var members = GroupMembers();
        if (members.Count == 0)
        {
            Status = _t("edit.group.none");
            return 0;
        }
        SelectObjects(members.Select(o => o.Id).ToList());
        Status = string.Format(_t("edit.group.selected"), members.Count);
        return members.Count;
    }

    /// <summary>← 上一個／→ 下一個手寫群組: selects the group InkGroups.Navigate gives; its count (0: status "group.none_page").</summary>
    public int NavigateGroup(int delta)
    {
        if (CurrentPage is not { } page || InkGroups.Navigate(Document.Objects, page.Uid, _selected, delta) is not { } index)
        {
            Status = _t("edit.group.none_page");
            return 0;
        }
        var groups = InkGroups.PageGroups(Document.Objects, page.Uid);
        var group = groups[index];
        SelectObjects(group.Select(o => o.Id).ToList());
        Status = string.Format(_t("edit.group.navigated"), index + 1, groups.Count, group.Count);
        return group.Count;
    }

    private List<PageObject> SelectedInk()
    {
        var wanted = _selected.ToHashSet(StringComparer.Ordinal);
        return Document.Objects.Where(o => o.Kind == "ink" && wanted.Contains(o.Id)).ToList();
    }

    /// <summary>合併所選筆跡為同一組: two or more selected ink objects get one new group id (one undo step); false
    /// (status "group.merge_need_two") otherwise.</summary>
    public bool MergeSelected()
    {
        var ink = SelectedInk();
        if (ink.Count < 2)
        {
            Status = _t("edit.group.merge_need_two");
            return false;
        }
        string gid = Guid.NewGuid().ToString("N");
        Document.Apply([], ink.Select(o => o with { InkGroupId = gid }).ToList(), []);
        Status = string.Format(_t("edit.group.merged"), ink.Count);
        return true;
    }

    /// <summary>依筆畫位置拆成前／後兩組: the strokes of the one group of <see cref="GroupMembers"/> (document order; it
    /// must be one non-empty group id, else null and status "group.split_one"); the dialog previews
    /// InkGroups.Split of them.</summary>
    public IReadOnlyList<PageObject>? SplitCandidates()
    {
        var members = GroupMembers();
        var gids = members.Select(o => o.InkGroupId).Distinct().ToList();
        if (members.Count == 0 || gids.Count != 1 || gids[0].Length == 0)
        {
            Status = _t("edit.group.split_one");
            return null;
        }
        if (members.Count < 2)
        {
            Status = _t("edit.group.split_need_two");
            return null;
        }
        return members;
    }

    /// <summary>The dialog's confirm: <paramref name="strokeIds"/> are what <see cref="SplitCandidates"/> gave; the first
    /// <paramref name="count"/> get one new group id and the rest another (one undo step) and the first part is
    /// selected. False with status "group.changed" when the page, the strokes or their group changed meanwhile (Tk's
    /// three checks), or count is not 1 .. n-1.</summary>
    public bool SplitGroupAt(IReadOnlyList<string> strokeIds, int count)
    {
        var strokes = strokeIds.Select(id => Document.Objects.FirstOrDefault(o => o.Id == id)).ToList();
        string? uid = CurrentPage?.Uid;
        bool unchanged = strokes.Count > 0 && strokes.All(o => o is not null && o.Kind == "ink" && o.PageUid == uid)
            && strokes.Select(o => o!.InkGroupId).Distinct().Count() == 1 && strokes[0]!.InkGroupId.Length > 0
            && Document.Objects.Count(o => o.PageUid == uid && o.Kind == "ink" && o.InkGroupId == strokes[0]!.InkGroupId) == strokes.Count;
        if (!unchanged || InkGroups.Split(strokes.Select(o => o!).ToList(), count) is not { } parts)
        {
            Status = _t("edit.group.changed");
            return false;
        }
        string g1 = Guid.NewGuid().ToString("N"), g2 = Guid.NewGuid().ToString("N");
        Document.Apply([], [.. parts.First.Select(o => o with { InkGroupId = g1 }), .. parts.Second.Select(o => o with { InkGroupId = g2 })], []);
        SelectObjects(parts.First.Select(o => o.Id).ToList());
        Status = string.Format(_t("edit.group.split_done"), parts.First.Count, parts.Second.Count);
        return true;
    }

    /// <summary>全部拆成獨立筆畫: each stroke of a group of two or more gets its own new id (one undo step) and they stay
    /// selected; false (status "group.split_none") otherwise.</summary>
    public bool SplitAll()
    {
        var members = GroupMembers();
        if (members.Count < 2)
        {
            Status = _t("edit.group.split_none");
            return false;
        }
        Document.Apply([], members.Select(o => o with { InkGroupId = Guid.NewGuid().ToString("N") }).ToList(), []);
        SelectObjects(members.Select(o => o.Id).ToList());
        Status = _t("edit.group.split_all_done");
        return true;
    }

    /// <summary>轉成可編輯文字: the confirmed text becomes a text object (InkGroups.TextPlacement of the group box,
    /// font 18, Microsoft JhengHei, black; <paramref name="replace"/> also removes the strokes), one undo step, and is
    /// selected. Null when the text is blank, the page changed, or a stroke is gone (status "group.changed").</summary>
    public string? GroupToText(IReadOnlyList<string> strokeIds, string pageUid, string text, bool replace)
    {
        string value = (text ?? "").Trim();
        if (value.Length == 0)
        {
            Status = _t("edit.group.text.empty");
            return null;
        }
        var strokes = strokeIds.Select(id => Document.Objects.FirstOrDefault(o => o.Id == id)).ToList();
        if (CurrentPage?.Uid != pageUid || strokes.Count == 0 || strokes.Any(o => o is null || o.PageUid != pageUid)
            || InkGroups.GroupBox(strokes.Select(o => InkGroups.Envelope(o!))) is not { } box)
        {
            Status = _t("edit.group.changed");
            return null;
        }
        var (x, y, w, h) = InkGroups.TextPlacement(box, value, replace);
        var o = new PageObject(Guid.NewGuid().ToString("N"), pageUid, "text", X: x, Y: y, W: w, H: h, Text: value,
            FontFamily: "Microsoft JhengHei", FontSize: 18, TextColor: "#000000");
        Document.Apply(replace ? strokeIds : [], [], [o]);
        SelectObjects([o.Id]);
        Status = _t(replace ? "edit.group.text.done_replace" : "edit.group.text.done");
        return o.Id;
    }

    // ---- calibration
    /// <summary>筆跡校準 on the selected ink objects (InkCalibration.Calibrate each; several are one undo step).
    /// "auto" on two or more strokes that FormulaOps.FractionParts finds a fraction in changes nothing and returns -1
    /// (status "calibrate.fraction"). Otherwise the number changed (status "calibrate.done"; "auto" that finds nothing
    /// on one stroke: status "calibrate.none", 0). <paramref name="physicalWidth"/> x <paramref name="physicalHeight"/>:
    /// the page's size in points (a picture: its pixels).</summary>
    public int CalibrateSelected(string kind, double renderWidth, double renderHeight, double physicalWidth, double physicalHeight)
    {
        var ink = SelectedInk();
        if (kind == "auto" && ink.Count >= 2 && FormulaOps.FractionParts(ink, physicalWidth, physicalHeight) is not null)
        {
            Status = _t("edit.calibrate.fraction");
            return -1;
        }
        var changed = new List<PageObject>();
        foreach (var o in ink)
            if (InkCalibration.Calibrate(o, kind, renderWidth, renderHeight, physicalWidth, physicalHeight).Result is { } result)
                changed.Add(result);
        if (changed.Count == 0)
        {
            Status = _t("edit.calibrate.none");
            return 0;
        }
        Document.Apply([], changed, []);
        Status = string.Format(_t("edit.calibrate.done"), changed.Count);
        return changed.Count;
    }

    // ---- formula (manual; automatic recognition is S4.14b)
    /// <summary>The strokes a formula dialog works on: one right-clicked stroke gathers FormulaOps.Cluster; else the
    /// selected ink objects; else <see cref="GroupMembers"/>.</summary>
    public IReadOnlyList<PageObject> FormulaTargets(string? clickedId)
    {
        string? uid = CurrentPage?.Uid;
        var onPage = Document.Objects.Where(o => o.PageUid == uid).ToList();
        if (clickedId is not null && onPage.Any(o => o.Id == clickedId && o.Kind == "ink"))
            return FormulaOps.Cluster(onPage, clickedId);
        var ink = SelectedInk();
        return ink.Count > 0 ? ink : GroupMembers();
    }

    /// <summary>確認公式: FormulaOps.Clean of the text; <paramref name="formulaId"/> an existing formula object: its text
    /// changes; else the strokes are removed and a formula object (FormulaOps.Placement, FontSize, Color) is added, one
    /// undo step, and selected. Returns (id, null) or (null, the error: "formula.error." + code, or status
    /// "group.changed" when a stroke is gone).</summary>
    public (string? Id, FormulaError? Error) ApplyFormula(string text, IReadOnlyList<string> strokeIds, string? formulaId)
    {
        var (value, error) = FormulaOps.Clean(text);
        if (error is not null || value is null)
        {
            Status = _t("edit.formula.error." + error!.Code);
            return (null, error);
        }
        if (formulaId is not null && Document.Objects.FirstOrDefault(o => o.Id == formulaId && o.Kind == "formula") is { } existing)
        {
            Document.UpdateObject(existing with { Text = value });
            SelectObjects([existing.Id]);
            Status = _t("edit.formula.done");
            return (existing.Id, null);
        }
        var strokes = strokeIds.Select(id => Document.Objects.FirstOrDefault(o => o.Id == id)).ToList();
        if (CurrentPage is not { } page || strokes.Count == 0 || strokes.Any(o => o is null || o.PageUid != page.Uid))
        {
            Status = _t("edit.group.changed");
            return (null, null);
        }
        var (x, y, w, h) = FormulaOps.Placement(strokes.Select(o => o!).ToList(), value);
        var f = new PageObject(Guid.NewGuid().ToString("N"), page.Uid, "formula", X: x, Y: y, W: w, H: h, Text: value,
            FontSize: FormulaOps.FontSize, TextColor: FormulaOps.Color, Stroke: FormulaOps.Color);
        Document.Apply(strokeIds, [], [f]);
        SelectObjects([f.Id]);
        Status = _t("edit.formula.done");
        return (f.Id, null);
    }
}
