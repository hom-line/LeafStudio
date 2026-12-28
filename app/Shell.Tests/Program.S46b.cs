using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Ink;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.6b1 T135-T138 (spec `_handoff/S4_6B_NOTES_EDIT_SPEC_zh_TW.md`, D208-D213): selecting and changing what
/// is on a page, page management, what the writer now accepts, and the screen. The comparison side is test_notes'
/// own code (NotePageOperations, SmartAlignment, InkEditingOperations), vendored byte for byte.</summary>
internal static partial class Program
{
    private static string NoIds46(string json) =>
        Regex.Replace(json, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", "G");

    private static List<NotePage> Pages46(InkEditSession s) => Enumerable.Range(0, s.PageCount).Select(s.Page).ToList();

    private static NoteDocument Working46(InkEditSession s) => new()
    {
        Id = s.Document.Id,
        Pages = Pages46(s).Select(p => JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(p))!).ToList(),
    };

    private static bool Near46(double a, double b, double tolerance = 1e-9) => Math.Abs(a - b) <= tolerance;

    private static bool SamplesMoved46(InkElement before, InkElement after, Func<double, double, (double X, double Y)> map, double tolerance = 1e-9) =>
        before.Samples.Count == after.Samples.Count && before.Samples.Zip(after.Samples).All(z =>
        {
            var (x, y) = map(z.First.X, z.First.Y);
            return Near46(z.Second.X, x, tolerance) && Near46(z.Second.Y, y, tolerance) && z.Second.Pressure == z.First.Pressure;
        });

    /// <summary>A two-page note whose second page has a text box with one text–audio anchor.</summary>
    private static string AnchoredNote46(string dir, string title) => InkNote46(dir, title, doc =>
    {
        var said = new TextElement { X = 100, Y = 600, Width = 200, Height = 40, Text = "said" };
        doc.Pages[1].Layers[0].Elements.Add(said);
        doc.TextAudioAnchors =
        [
            new TextAudioAnchor { DocumentId = doc.Id, RecordingId = Guid.NewGuid(), PageId = doc.Pages[1].Id, TextItemId = said.Id, MediaTimeMs = 1200 },
        ];
    });

    /// <summary>T135: 統一框選 as test_notes: a box selects what it touches and whole groups; a move is exact without
    /// snapping, stays on the page, and snaps to the other items' edges; a stroke group scales uniformly around the
    /// opposite handle (at least 15 %, never off the page); a text box keeps 100 × 70; ±15° and Shift-rotation turn
    /// around the right centre; group, ungroup, copy and paste (new ids, new groups, 16-unit steps up to 8), delete,
    /// cancel, undo and redo; the saved file passes test_notes' loader and validator.</summary>
    private static void T135InkSelect()
    {
        string dir = NewDir("ink135");
        string path = InkNote46(dir, "Select");
        var s = InkEditSession.Open(Entry46(path), out string? why) ?? throw new InvalidOperationException(why);
        var text = s.Elements(0).OfType<TextElement>().Single();
        var image = s.Elements(0).OfType<ImageElement>().Single();
        var a = s.Ink(0).Single();
        var b = s.AddStroke(0, Stroke46(100, 200, 300, 200))!;
        var c = s.AddStroke(0, Stroke46(100, 300, 300, 300))!;

        True(s.SelectIn(0, new PageRect(90, 90, 2, 2)).Count == 0, "a box under 3×3 selects nothing");
        True(s.SelectIn(0, PageRect.FromPoints(90, 90, 310, 105)).SequenceEqual([a.Id]), "a box over the first stroke selects it");
        True(s.SelectIn(0, PageRect.FromPoints(450, 610, 460, 620)).SequenceEqual([text.Id]), "a box inside the text box selects it");
        var edge = InkEditSession.BoundsOf(image);
        True(s.SelectIn(0, new PageRect(edge.Right, edge.Bottom, 5, 5)).SequenceEqual([image.Id]), "touching the picture's corner selects it (inclusive)");

        True(s.Group(0, [b.Id, c.Id]) == 2, "two strokes grouped");
        b = s.Ink(0).Single(i => i.Id == b.Id);
        c = s.Ink(0).Single(i => i.Id == c.Id);
        True(b.GroupId is Guid g && c.GroupId == g, "both strokes carry the group");
        True(s.SelectIn(0, PageRect.FromPoints(90, 190, 310, 205)).ToHashSet().SetEquals([b.Id, c.Id]), "touching one grouped stroke selects the whole group");

        // move: exact without snapping, one undo step
        var t = s.BeginTransform(0, [a.Id]) ?? throw new InvalidOperationException("no transform");
        var r = s.Move(t, 10, 20, false, 7);
        True(r.Dx == 10 && r.Dy == 20 && t.InkMatrix.IsTranslation, "moving without snapping goes exactly where asked");
        var listBefore = s.Elements(0);
        True(ReferenceEquals(listBefore, s.Elements(0)) && s.Ink(0).Single(i => i.Id == a.Id) == a, "nothing on the page changes during the drag");
        True(s.EndTransform(t).SequenceEqual([a.Id]), "the moved stroke stays selected");
        var moved = s.Ink(0).Single(i => i.Id == a.Id);
        True(moved.X == a.X + 10 && moved.Y == a.Y + 20 && moved.Width == a.Width && moved.Height == a.Height && moved.Thickness == a.Thickness
             && SamplesMoved46(a, moved, (x, y) => (x + 10, y + 20)), "the stroke moved by (10, 20), box shifted exactly, width kept");
        True(s.Undo() == 0 && Json46(s.Ink(0).Single(i => i.Id == a.Id)) == Json46(a), "undo puts it back");
        s.Redo();
        True(Json46(s.Ink(0).Single(i => i.Id == a.Id)) == Json46(moved), "redo moves it again");
        s.Undo();

        // kept on the page; cancel leaves the page as it was
        var t2 = s.BeginTransform(0, [a.Id])!;
        s.Move(t2, -1000, -1000, false, 7);
        True(Near46(t2.Bounds.X, 0) && Near46(t2.Bounds.Y, 0), $"a move past the corner stops at the page edge ({t2.Bounds.X}, {t2.Bounds.Y})");
        var keep = s.Elements(0);
        s.EndTransform(t2, cancel: true);
        True(ReferenceEquals(keep, s.Elements(0)), "a cancelled drag changes nothing");

        // snapping to another item's edge or centre (test_notes SmartAlignment with threshold 7)
        var t3 = s.BeginTransform(0, [a.Id])!;
        double raw = 597 - t3.Bounds.Y;
        var snapped = s.Move(t3, 0, raw, true, 7);
        var nb = t3.Bounds;
        True(snapped.Dy != raw && snapped.GuideY is double gy && new[] { nb.Y, nb.CenterY, nb.Bottom }.Any(v => Near46(v, gy, 1e-6)),
            $"near the text box's top the move snaps (asked {raw:0.###}, moved {snapped.Dy:0.###}, guide {snapped.GuideY})");
        s.EndTransform(t3, cancel: true);
        var t3b = s.BeginTransform(0, [a.Id])!;
        True(s.Move(t3b, 0, raw, false, 7).Dy == raw, "with snapping paused (Alt) the same move is exact");
        s.EndTransform(t3b, cancel: true);

        // the stroke group: uniform scale around the opposite handle, at least 15 %, never off the page
        var t4 = s.BeginTransform(0, [b.Id, c.Id])!;
        True(t4.InkOnlyGroup, "two strokes alone form an ink group");
        var gb = t4.Bounds;
        True(s.Resize(t4, ResizeAnchor.SE, gb.Width * .5, 0), "the corner handle scales the group");
        s.EndTransform(t4);
        var b2 = s.Ink(0).Single(i => i.Id == b.Id);
        var c2 = s.Ink(0).Single(i => i.Id == c.Id);
        True(SamplesMoved46(b, b2, (x, y) => (gb.X + 1.5 * (x - gb.X), gb.Y + 1.5 * (y - gb.Y))) && SamplesMoved46(c, c2, (x, y) => (gb.X + 1.5 * (x - gb.X), gb.Y + 1.5 * (y - gb.Y)))
             && b2.Thickness == b.Thickness, "scaled 1.5× around the top-left corner (opposite the handle); the pen's width kept");
        var box2 = InkOutline.Bounds(b2.Samples, b2.PenStyle, b2.Thickness);
        True(b2.X == box2.X && b2.Width == box2.Width, "the box is the new drawn bounds");
        s.Undo();
        var t5 = s.BeginTransform(0, [b.Id, c.Id])!;
        True(!s.Resize(t5, ResizeAnchor.SE, 5000, 0) && !t5.Changed && t5.InkMatrix.IsIdentity, "a scale that would leave the page is refused");
        True(s.Resize(t5, ResizeAnchor.SE, -gb.Width * 10, 0) && Near46(t5.InkMatrix.M11, .15) && Near46(t5.InkMatrix.M22, .15), "never below 15 %");
        s.EndTransform(t5, cancel: true);

        // a text box keeps test_notes' minimum 100 × 70
        var t6 = s.BeginTransform(0, [text.Id])!;
        True(!t6.InkOnlyGroup && s.Resize(t6, ResizeAnchor.SE, -500, -500), "the text box resizes");
        True(t6.Boxes[text.Id] is { Width: 100, Height: 70 }, "at least 100 × 70: " + t6.Boxes[text.Id]);
        s.EndTransform(t6);
        var small = s.Elements(0).OfType<TextElement>().Single();
        True(small.Width == 100 && small.Height == 70 && small.Text == text.Text && small.X == text.X && small.Y == text.Y, "the smaller text box is on the page");
        s.Undo();

        // ±15°: a box turns about its own centre; a stroke about the selection's centre
        True(s.RotateSelection(0, [text.Id], 15), "+15° on the text box");
        var turned = s.Elements(0).OfType<TextElement>().Single();
        True(turned.RotationDegrees == 15 && Near46(turned.X, text.X, 1e-9) && Near46(turned.Y, text.Y, 1e-9) && turned.Width == text.Width, "turned 15°, same place and size");
        s.Undo();
        var ab = s.BeginTransform(0, [a.Id])!.Bounds;
        True(s.RotateSelection(0, [a.Id], -15), "−15° on the stroke");
        var spin = Affine.RotateAt(-15, ab.CenterX, ab.CenterY);
        True(SamplesMoved46(a, s.Ink(0).Single(i => i.Id == a.Id), spin.Apply), "the stroke turned −15° about its box centre");
        s.Undo();
        True(Near46(InkEditSession.NormalizeAngle(190), -170) && Near46(InkEditSession.NormalizeAngle(-190), 170), "angles kept in −180…180");

        // the rotation handle with Shift: 20° becomes 15°, around the centre fixed at the start
        var t7 = s.BeginTransform(0, [b.Id, c.Id])!;
        double cx = t7.Bounds.CenterX, cy = t7.Bounds.CenterY;
        s.BeginRotate(t7, cx + 100, cy);
        True(s.RotateTo(t7, cx + 100 * Math.Cos(20 * Math.PI / 180), cy + 100 * Math.Sin(20 * Math.PI / 180), snap15: true), "the handle turned");
        var want = Affine.RotateAt(15, cx, cy);
        var (wx, wy) = want.Apply(123, 456);
        var (hx, hy) = t7.InkMatrix.Apply(123, 456);
        True(Near46(wx, hx) && Near46(wy, hy), "Shift rounded 20° to 15°");
        s.EndTransform(t7, cancel: true);

        // copy and paste: new ids, a new group, 16 units per paste (at most 8 steps); the clipboard is not changed
        var clip = s.Copy(0, [a.Id, b.Id, c.Id]);
        string clipJson = Json46(clip);
        var p1 = s.Paste(0, clip, 1) ?? throw new InvalidOperationException("paste refused");
        True(p1.Count == 3 && !p1.Intersect([a.Id, b.Id, c.Id]).Any(), "three new elements with new ids");
        var pasted = p1.Select(id => s.Ink(0).Single(i => i.Id == id)).ToList();
        True(pasted[0].X == a.X + 16 && pasted[0].Y == a.Y + 16 && SamplesMoved46(a, pasted[0], (x, y) => (x + 16, y + 16)), "first paste 16 units down and right");
        True(pasted[1].GroupId is Guid ng && pasted[2].GroupId == ng && ng != b.GroupId, "the pasted strokes share a new group");
        var p9 = s.Paste(0, clip, 9)!;
        True(s.Ink(0).Single(i => i.Id == p9[0]).X == a.X + 128, "the ninth paste stops at 8 steps (128 units)");
        True(Json46(clip) == clipJson, "the clipboard is unchanged");
        True(s.Delete(0, [.. p1, .. p9]) == 6 && s.Ink(0).Count() == 3, "deleting the pasted strokes");
        True(s.Undo() == 0 && s.Ink(0).Count() == 9, "undo brings them back");
        s.Redo();
        True(s.Ink(0).Count() == 3, "redo deletes them again");

        // ungroup on copies: the old element keeps its group (the undo stack holds it)
        var beforeUngroup = s.Ink(0).Single(i => i.Id == b.Id);
        True(s.Ungroup(0, [b.Id]) == 2 && s.Ink(0).All(i => i.GroupId is null), "ungrouping one member frees the whole group");
        True(beforeUngroup.GroupId is not null, "the element before ungrouping is not changed (undo keeps it)");

        // move the text box and the stroke together, then save
        var t8 = s.BeginTransform(0, [a.Id, text.Id])!;
        s.Move(t8, 20, 30, false, 7);
        s.EndTransform(t8);
        var store = new RestorePointStore(NewDir("ink135-restore"));
        var result = s.Save(store);
        True(result.Completed && result.Items.Single().Status == "WRITTEN", "saved: " + Json46(result.Items));
        var back = NoteArchive.Load(path);
        DocumentValidator.Validate(back.Document);
        True(Json46(back.Document.Pages[0].Layers[0].Elements) == Json46(s.Elements(0)), "the file holds the page as edited");
        var tb = back.Document.Pages[0].Layers[0].Elements.OfType<TextElement>().Single();
        True(tb.X == text.X + 20 && tb.Y == text.Y + 30 && back.Assets.Count == 1, "the text box moved; the picture's asset kept");
    }

    /// <summary>T136: 頁面管理 as test_notes' NotePageOperations (compared with the vendored code): add, duplicate (new
    /// ids, its own groups), delete (the page's audio anchors go with it), the last page stays, move, rename (80
    /// characters), paper; undo goes back to the page it changed; saving drops a picture no page uses any more.</summary>
    private static void T136InkPages()
    {
        string dir = NewDir("ink136");
        string path = AnchoredNote46(dir, "Pages");
        var s = InkEditSession.Open(Entry46(path), out string? why) ?? throw new InvalidOperationException(why);
        True(s.PageCount == 2 && s.Anchors?.Count == 1, "two pages, one anchor");

        var expectAdd = Working46(s);
        var added = NotePageOperations.AddAfter(expectAdd, expectAdd.Pages[0].Id);
        True(s.AddPage(0) == 1 && s.PageCount == 3, "a page added after the first");
        True(NoIds46(Json46(s.Page(1))) == NoIds46(Json46(added)), "the new page is NotePageOperations.AddAfter's");
        True(s.Undo() == 0 && s.PageCount == 2, "undo removes it and shows the first page");

        // a grouped pair on the first page, to check that the copy gets its own group
        var g1 = s.AddStroke(0, Stroke46(100, 900, 200, 900))!;
        var g2 = s.AddStroke(0, Stroke46(100, 950, 200, 950))!;
        s.Group(0, [g1.Id, g2.Id]);
        var expectDup = Working46(s);
        var dup = NotePageOperations.DuplicateAfter(expectDup, expectDup.Pages[0].Id);
        True(s.DuplicatePage(0) == 1 && s.PageCount == 3, "the first page duplicated");
        var copy = s.Page(1);
        True(NoIds46(Json46(copy)) == NoIds46(Json46(dup)) && copy.Name == "1（副本）", "the copy is NotePageOperations.DuplicateAfter's (" + copy.Name + ")");
        True(copy.Id != s.Page(0).Id && !copy.Layers[0].Elements.Select(e => e.Id).Intersect(s.Elements(0).Select(e => e.Id)).Any(), "new ids");
        var groups = copy.Layers[0].Elements.OfType<InkElement>().Where(i => i.GroupId is not null).Select(i => i.GroupId).Distinct().ToList();
        True(groups.Count == 1 && groups[0] != s.Ink(0).First(i => i.Id == g1.Id).GroupId, "the copy's strokes have their own group");
        s.Undo();
        s.Undo();
        s.Undo();
        s.Undo();
        True(s.PageCount == 2 && s.Ink(0).Count() == 1, "undone back to the note as read");

        // deleting the page with the anchor takes the anchor with it; undo brings both back
        True(s.PageHasAnchorsOrPdf(1) && !s.PageHasAnchorsOrPdf(0), "the second page has an audio mark (the question says so)");
        True(s.DeletePage(1) == 0 && s.PageCount == 1 && (s.Anchors?.Count ?? 0) == 0, "deleted with its anchor");
        True(s.DeletePage(0) == -1 && s.PageCount == 1, "the last page stays");
        True(s.Undo() == 1 && s.PageCount == 2 && s.Anchors?.Count == 1, "undo brings the page and the anchor back and shows it");

        // move, rename, paper
        var first = s.Page(0);
        True(s.MovePage(1, 0) == 0 && s.Page(0).Name == "2" && s.Page(1).Name == "1", "the second page moved up");
        True(s.MovePage(0, 0) == 0 && s.Page(0).Name == "2", "moving to the same place does nothing");
        True(s.Undo() == 1 && ReferenceEquals(s.Page(0), first), "undo puts the order back");
        True(s.RenamePage(0, "  封面  ") && s.Page(0).Name == "封面", "renamed (trimmed)");
        True(!s.RenamePage(0, "封面") && !s.RenamePage(0, new string('x', 81)) && s.Page(0).Name == "封面", "the same name or 81 characters: no change");
        True(first.Name == "1", "the page before renaming is not changed (undo keeps it)");
        True(s.SetPaper(1, "grid") && s.Page(1).Template?.Kind == "grid", "the second page gets grid paper");
        True(!s.SetPaper(1, "grid") && !s.SetPaper(1, "bogus"), "the same paper or an unknown kind: no change");
        True(s.Undo() == 1 && s.Page(1).Template is null, "undo shows the page it changed");
        True(!s.SetPaper(1, "blank"), "blank on a blank page: no change");

        // saving after deleting the page with the picture: the picture's asset is dropped; the other anchor stays
        True(s.DeletePage(0) == 0 && s.PageCount == 1, "the first page (with the picture) deleted");
        var result = s.Save(new RestorePointStore(NewDir("ink136-restore")));
        True(result.Completed && result.Items.Single().Status == "WRITTEN", "saved: " + Json46(result.Items));
        var back = NoteArchive.Load(path);
        DocumentValidator.Validate(back.Document);
        True(back.Document.Pages.Count == 1 && back.Document.Pages[0].Name == "2" && back.Assets.Count == 0, "one page, no asset left");
        True(back.Document.TextAudioAnchors?.Count == 1 && back.Document.TextAudioAnchors[0].PageId == back.Document.Pages[0].Id, "the second page's anchor kept");

        string one = InkNote46(dir, "Single", doc => doc.Pages.RemoveAt(1));
        var single = InkEditSession.Open(Entry46(one), out why) ?? throw new InvalidOperationException(why);
        True(single.DeletePage(0) == -1 && !single.CanUndo, "a one-page note: deleting is refused, nothing to undo");
    }

    /// <summary>T137: what the writer now accepts (D209 A): moving a text box, deleting a picture, adding, renaming and
    /// moving pages are written and read back as edited, with a restore point; anchors that do not follow the pages
    /// are refused; a note changed elsewhere gets a conflict copy holding the page changes.</summary>
    private static void T137InkWriter()
    {
        string dir = NewDir("ink137");
        string path = InkNote46(dir, "Allowed");
        string before = Sha46(path);
        var original = NoteArchive.Load(path);
        var s = InkEditSession.Open(Entry46(path), out string? why) ?? throw new InvalidOperationException(why);
        var text = s.Elements(0).OfType<TextElement>().Single();
        var image = s.Elements(0).OfType<ImageElement>().Single();
        var t = s.BeginTransform(0, [text.Id])!;
        s.Move(t, 50, -100, false, 7);
        s.EndTransform(t);
        True(s.Delete(0, [image.Id]) == 1, "the picture deleted");
        int at = s.AddPage(1);
        True(at == 2 && s.RenamePage(2, "新頁") && s.MovePage(2, 0) == 0, "a page added, renamed and moved to the front");
        var store = new RestorePointStore(NewDir("ink137-restore"));
        var result = s.Save(store);
        True(result.Completed && result.Items.Single().Status == "WRITTEN", "saved: " + Json46(result.Items));
        var point = result.Point ?? throw new InvalidOperationException("no restore point");
        True(Sha46(Path.Combine(point.Directory, point.Manifest.Items[0].Copy)) == before && point.Manifest.Items[0].Status == "WRITTEN", "the restore point holds the old file");
        var back = NoteArchive.Load(path);
        DocumentValidator.Validate(back.Document);
        True(Json46(back.Document.Pages) == Json46(Pages46(s)), "the file holds the pages as edited");
        True(back.Document.Pages.Select(p => p.Name).SequenceEqual(["新頁", "1", "2"]) && back.Assets.Count == 0, "order and names; the unused picture dropped");
        var moved = back.Document.Pages[1].Layers[0].Elements.OfType<TextElement>().Single();
        True(moved.X == text.X + 50 && moved.Y == text.Y - 100 && moved.Text == "keep me", "the text box moved, its text kept");
        True(back.Document.Title == original.Document.Title && back.Document.Id == original.Document.Id, "title and id unchanged");

        // anchors must follow the pages: an anchor removed for a page that stays, or kept for a deleted page, is refused
        string apath = AnchoredNote46(dir, "Anchored");
        var entry = Entry46(apath);
        var a = InkEditSession.Open(entry, out why) ?? throw new InvalidOperationException(why);
        string asha = Sha46(apath);
        var all = Pages46(a);
        var dropped = NotePageWriter.Save(store, entry, a.Snapshot, new NotePagesEdit(all, []));
        True(dropped.Items.Single() is { Status: "FAILED", Error: { } e1 } && e1.Contains("EDIT_ANCHORS") && Sha46(apath) == asha, "an anchor dropped for a page that stays is refused");
        var kept = NotePageWriter.Save(store, entry, a.Snapshot, new NotePagesEdit([all[0]], a.Anchors));
        True(kept.Items.Single() is { Status: "FAILED", Error: { } e2 } && e2.Contains("EDIT_ANCHORS") && Sha46(apath) == asha, "an anchor kept for a deleted page is refused");
        True(a.DeletePage(1) == 0 && a.Save(store).Items.Single().Status == "WRITTEN", "deleting the page through the editor drops its anchor and saves");
        var aback = NoteArchive.Load(apath);
        True(aback.Document.Pages.Count == 1 && (aback.Document.TextAudioAnchors?.Count ?? 0) == 0, "the file has no anchor left");

        // changed elsewhere: a conflict copy with the page changes; the other version untouched
        string cpath = InkNote46(dir, "Clash");
        var c = InkEditSession.Open(Entry46(cpath), out why) ?? throw new InvalidOperationException(why);
        c.AddPage(0);
        c.RenamePage(1, "mine");
        var other = NoteArchive.Load(cpath);
        other.Document.Title = "Changed in test_notes";
        NoteArchive.Save(other.Document, cpath, other.Assets);
        string theirs = Sha46(cpath);
        var clash = c.Save(store);
        var item = clash.Items.Single();
        True(item.Status == "SAVED_AS_CONFLICT_COPY" && item.ConflictCopyPath is { } cc && File.Exists(cc) && Sha46(cpath) == theirs, "conflict copy: " + Json46(item));
        var cdoc = NoteArchive.Load(item.ConflictCopyPath!).Document;
        DocumentValidator.Validate(cdoc);
        True(cdoc.Pages.Count == 3 && cdoc.Pages[1].Name == "mine", "the copy has the added page");
    }

    /// <summary>A mouse drag in page units (the canvas's zoom applied).</summary>
    private static void Drag46(Window window, InkPageCanvas canvas, InkEditorViewModel ink, double x0, double y0, double x1, double y1, int steps = 8) =>
        Stroke(window, canvas, Page46(canvas, ink, x0, y0, x1, y1, steps));

    /// <summary>T138: the screen. 統一框選 with the mouse selects, drags and changes the selection from the selection
    /// row; 頁面管理 adds, renames, moves, deletes (asking first, 取消 keeps it) and changes the paper; saved; English has
    /// no Chinese left and at 1024 wide every new control is inside the window; the `page-edit` scenario (2,000
    /// strokes: select all, move, rotate, save) stays under the 1.5 s pause gate.</summary>
    private static void T138InkEditScreen()
    {
        var (window, vm, _, view, ink) = OpenInk46("ink138", ShellText.Zh, 1280, root => { InkNote46(root, "Ink 138"); return "Ink 138"; });
        try
        {
            var canvas = Named<InkPageCanvas>(view, InkNames.Canvas);
            var session = ink.Session!;
            var a = session.Ink(0).Single();
            True(!Named<Control>(view, InkNames.SelectionBar).IsVisible, "the selection row is hidden while drawing");
            Click46(window, view, InkNames.Select);
            True(ink.IsSelect && Named<Control>(view, InkNames.SelectionBar).IsEffectivelyVisible, "統一框選 chosen; the selection row shows");
            True(ink.HelpText == Text46(ink, "ink.help.select"), "the help line explains selecting");

            Drag46(window, canvas, ink, 90, 90, 310, 108);
            True(ink.Selection.SequenceEqual([a.Id]), "a mouse box selected the stroke (" + ink.Selection.Count + ")");
            ink.Snap = false;
            Drag46(window, canvas, ink, 150, 100, 180, 140);
            var moved = session.Ink(0).Single(i => i.Id == a.Id);
            True(Near46(moved.X, a.X + 30, 1e-6) && Near46(moved.Y, a.Y + 40, 1e-6) && ink.Selection.SequenceEqual([a.Id]), $"dragged inside the box: moved by (30, 40) ({moved.X - a.X:0.###}, {moved.Y - a.Y:0.###})");
            True(ink.Status == Text46(ink, "ink.status.dirty") && ink.HasUnsaved, "not saved yet");

            Click46(window, view, InkNames.RotateRight);
            True(Json46(session.Ink(0).Single(i => i.Id == a.Id).Samples) != Json46(moved.Samples), "+15° turned the stroke");
            Click46(window, view, InkNames.Undo);
            True(Json46(session.Ink(0).Single(i => i.Id == a.Id)) == Json46(moved) && !ink.HasSelection, "undo turns it back (and clears the selection)");
            Drag46(window, canvas, ink, 120, 120, 340, 160);
            True(ink.Selection.SequenceEqual([a.Id]), "selected again with a box");

            Click46(window, view, InkNames.Copy);
            Click46(window, view, InkNames.Paste);
            True(session.Ink(0).Count() == 2 && ink.Selection.Count == 1 && ink.Selection[0] != a.Id, "copy and paste: a new stroke, selected");
            Click46(window, view, InkNames.Delete);
            True(session.Ink(0).Count() == 1 && !ink.HasSelection, "刪除 removed the pasted stroke");
            ink.SelectIn(PageRect.FromPoints(90, 90, 400, 200));
            Click46(window, view, InkNames.Group);
            True(ink.Message == Text46(ink, "ink.sel.group.need"), "grouping one stroke explains it needs two: " + ink.Message);

            // page management
            True(Named<Control>(view, InkNames.Pages).IsEffectivelyVisible && ink.Pages.Count == 2, "頁面管理 lists two pages");
            Click46(window, view, InkNames.AddPage);
            True(ink.PageCount == 3 && ink.PageIndex == 1 && ink.Pages.Count == 3 && Named<ListBox>(view, InkNames.PageList).SelectedIndex == 1,
                $"新增頁面 adds a page after and shows it ({ink.PageCount} pages, at {ink.PageIndex}, {ink.Pages.Count} rows, list at {Named<ListBox>(view, InkNames.PageList).SelectedIndex})");
            Click46(window, view, InkNames.Rename);
            True(ink.Renaming && Named<TextBox>(view, InkNames.RenameBox).IsEffectivelyVisible, "重新命名 asks for the name");
            ink.RenameText = "封面";
            Click46(window, view, InkNames.RenameOk);
            True(!ink.Renaming && session.Page(1).Name == "封面" && ink.Pages[1].Text.Contains("封面"), "renamed: " + ink.Pages[1].Text);
            Click46(window, view, InkNames.MoveUp);
            True(ink.PageIndex == 0 && session.Page(0).Name == "封面", "上移 moved it to the front");
            Named<ComboBox>(view, InkNames.Paper).SelectedIndex = 2;
            Pump(() => true);
            True(session.Page(0).Template?.Kind == PageTemplateService.Kinds[2], "the paper list changed the page's paper");
            Click46(window, view, InkNames.DeletePage);
            True(ink.AskingDeletePage && Named<Control>(view, InkNames.DeleteAsk).IsVisible, "刪除頁面 asks first");
            True(Named<TextBlock>(view, "InkDeleteText").Text == Text46(ink, "ink.pages.delete.question"), "the question is test_notes' text");
            Click46(window, view, InkNames.DeleteNo);
            True(!ink.AskingDeletePage && ink.PageCount == 3, "取消 keeps the page");
            Click46(window, view, InkNames.DeletePage);
            Click46(window, view, InkNames.DeleteYes);
            True(ink.PageCount == 2 && ink.PageIndex == 0 && session.Page(0).Name == "1", "deleted; the next page shows");
            Named<ListBox>(view, InkNames.PageList).SelectedIndex = 1;
            Pump(() => true);
            True(ink.PageIndex == 1, "choosing a row in the list shows that page");

            string path = ink.Entry.Path;
            Click46(window, view, InkNames.Save);
            Pump(() => !ink.IsSaving && !ink.HasUnsaved, 10);
            var back = NoteArchive.Load(path);
            DocumentValidator.Validate(back.Document);
            var saved = back.Document.Pages[0].Layers[0].Elements.OfType<InkElement>().Single();
            True(back.Document.Pages.Count == 2 && Near46(saved.X, a.X + 30, 1e-6) && ink.Message.StartsWith("已儲存", StringComparison.Ordinal), "saved: " + ink.Message);
        }
        finally { Close(window, vm); }

        var (w2, vm2, _, view2, ink2) = OpenInk46("ink138-en", ShellText.En, 1024);
        try
        {
            Click46(w2, view2, InkNames.Select);
            var leftovers = new List<string>();
            NoChinese(view2, "ink editor", leftovers);
            True(leftovers.Count == 0, "English: " + string.Join("; ", leftovers.Take(5)));
            True(ink2.PaperNames.All(n => !n.Any(ch => ch >= 0x4E00 && ch <= 0x9FFF)), "paper names in English: " + string.Join(", ", ink2.PaperNames));
            foreach (string name in new[] { InkNames.Select, InkNames.Delete, InkNames.Copy, InkNames.Paste, InkNames.RotateLeft, InkNames.RotateRight, InkNames.Group,
                         InkNames.Ungroup, InkNames.Snap, InkNames.AddPage, InkNames.DuplicatePage, InkNames.DeletePage, InkNames.MoveUp, InkNames.MoveDown,
                         InkNames.Rename, InkNames.Paper, InkNames.PageList })
            {
                var c = Named<Control>(view2, name);
                var r = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), w2);
                True(c.IsEffectivelyVisible && r is { } p && p.X <= 1024.5 && p.Y <= w2.Height + .5, $"1024 wide: {name} inside the window ({r})");
            }
        }
        finally { Close(w2, vm2); }

        PageEditPauses46();
    }

    /// <summary>Spec scenario `page-edit`: a page with 2,000 strokes; select all with a mouse box, drag them, turn them
    /// +15°, save. The longest UI-thread pause stays under the project's gate (1.5 s).</summary>
    private static void PageEditPauses46()
    {
        var crowd = new List<NoteElement>();
        for (int i = 0; i < 2000; i++)
        {
            double x = 140 + (i % 40) * 12, y = 200 + (i / 40) * 12;
            crowd.Add(Line46(x, y, x + 9, y + 6, (i % 4) switch { 0 => "ballpoint", 1 => "fountain", 2 => "highlighter", _ => "pencil" }, 20));
        }
        var (window, vm, _, view, ink) = OpenInk46("ink138-pause", ShellText.Zh, 1280, root =>
        {
            NoteArchive.Save(new NoteDocument { Title = "Crowd", Pages = [new NotePage { Name = "1", Layers = [new NoteLayer { Elements = crowd }] }] },
                Path.Combine(root, "Crowd.tnote"));
            return "Crowd";
        });
        double select = 0, move = 0, rotate = 0, save = 0;
        try
        {
            var canvas = Named<InkPageCanvas>(view, InkNames.Canvas);
            var session = ink.Session!;
            Click46(window, view, InkNames.Select);
            select = TimedStroke46(window, canvas, Page46(canvas, ink, 60, 60, 760, 1000, 30));
            True(ink.Selection.Count == 2000, "the mouse box selected all 2,000 strokes (" + ink.Selection.Count + ")");
            ink.Snap = false;
            move = TimedStroke46(window, canvas, Page46(canvas, ink, 300, 400, 340, 460, 30));
            var first = session.Ink(0).First();
            True(Near46(first.X, ((InkElement)crowd[0]).X + 40, 1e-6), "all moved by (40, 60)");

            double keep = _maxUiSlice;
            _maxUiSlice = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Click46(window, view, InkNames.RotateRight);
            rotate = Math.Max(sw.Elapsed.TotalSeconds, _maxUiSlice);
            True(Json46(session.Ink(0).First().Samples) != Json46(first.Samples), "+15° turned them");
            _maxUiSlice = 0;
            Click46(window, view, InkNames.Save);
            Pump(() => !ink.IsSaving && !ink.HasUnsaved, 60);
            save = _maxUiSlice;
            _maxUiSlice = Math.Max(keep, Math.Max(rotate, save));
            True(ink.Message.StartsWith("已儲存", StringComparison.Ordinal), "saved: " + ink.Message);
        }
        finally { Close(window, vm); }
        Measurements["page_edit_max_pause_select_s"] = Math.Round(select, 3);
        Measurements["page_edit_max_pause_move_s"] = Math.Round(move, 3);
        Measurements["page_edit_max_pause_rotate_s"] = Math.Round(rotate, 3);
        Measurements["page_edit_max_pause_save_s"] = Math.Round(save, 3);
        Console.WriteLine($"  page-edit: longest pause select {select:0.000}s, move {move:0.000}s, rotate {rotate:0.000}s, save {save:0.000}s");
        double worst = new[] { select, move, rotate, save }.Max();
        True(worst < 1.5, $"page-edit longest UI pause {worst:0.000}s < 1.5s");
    }
}
