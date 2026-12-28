using SkiaSharp;

namespace DuplexScanPDF.Collection.Tests;

internal static partial class Program
{
    /// <summary>C19 (S4.8b2 part B contract, D251 A, D249 A): patches in the document. A patch must be a picture with a
    /// file and a correction a real box (BAD_ARGUMENT, nothing changed). A page's patches stay below its other objects,
    /// oldest first, whatever is added, applied or reordered; other pages keep their places. ReferencedPatchAssets
    /// counts the objects now, the reset state and every undo / redo step, and drops a step that left the history.
    /// Duplicate shares the asset; undo restores the correction with its objects.</summary>
    private static void C19()
    {
        var m = new DocumentModel();
        m.Load([new PageItem("A", "image", "a.png"), new PageItem("B", "image", "b.png")], []);
        PageObject Patch(string id, string page, string asset) =>
            new(id, page, Kind: "image", Path: "p-" + asset + ".png") { PatchAsset = asset };

        Eq("BAD_ARGUMENT", Code(() => m.AddObject(new PageObject("x", "A", Kind: "shape") { PatchAsset = "P" })), "a patch must be a picture");
        Eq("BAD_ARGUMENT", Code(() => m.AddObject(new PageObject("x", "A", Kind: "image") { PatchAsset = "P" })), "a patch needs a file");
        Eq("BAD_ARGUMENT", Code(() => m.AddObject(new PageObject("x", "A", Kind: "text") { PatchAsset = null! })), "null asset");
        Eq("BAD_ARGUMENT", Code(() => m.AddObject(new PageObject("x", "A", Kind: "text")
            { Correction = new OcrCorrection("k", "old", 0.5, 0.2, 0.4, 0.3) })), "a correction box must have a size");
        Eq("BAD_ARGUMENT", Code(() => m.AddObject(new PageObject("x", "A", Kind: "text")
            { Correction = new OcrCorrection("", "old", 0.1, 0.2, 0.4, 0.3) })), "a correction needs a line key");
        Eq("BAD_ARGUMENT", Code(() => m.AddObject(new PageObject("x", "A", Kind: "text")
            { Correction = new OcrCorrection("k", "old", 0.1, double.NaN, 0.4, 0.3) })), "NaN correction box");
        True(m.Objects.Count == 0 && !m.CanUndo, "refusals change nothing");

        m.AddObjects([new PageObject("a1", "A", Kind: "text"), new PageObject("b1", "B"), new PageObject("a2", "A")]);
        m.AddObject(Patch("p1", "A", "P1"));
        Eq("p1,b1,a1,a2", Ids(m), "an added patch goes below the page's objects; B keeps its slot");
        var corr = new OcrCorrection("line-3", "OLD", 0.1, 0.2, 0.4, 0.3);
        var text = new PageObject("t1", "A", Kind: "text", Text: "NEW") { Correction = corr };
        True(m.Apply([], [], [Patch("p2", "A", "P2") with { Correction = corr }, text]), "patch and text in one step");
        Eq("p1,b1,p2,a1,a2,t1", Ids(m), "patches oldest first, then the rest in order");
        True(!m.Reorder("A", ["a1"], "back"), "a normal object cannot go below a patch");
        True(m.Reorder("A", ["p1"], "front") && Ids(m) == "p2,b1,p1,a1,a2,t1", "patches reorder among themselves only");
        m.Undo();
        Eq("p1,b1,p2,a1,a2,t1", Ids(m), "undo of the reorder");
        m.UpdateObject(m.Objects.Single(o => o.Id == "a2") with { Kind = "image", Path = "late.png", PatchAsset = "P3" });
        Eq("p1,b1,p2,a2,a1,t1", Ids(m), "an object turned into a patch moves below");
        m.Undo();
        Eq(corr, m.Objects.Single(o => o.Id == "t1").Correction, "the correction is part of the object");

        Eq("P1,P2,P3", Refs(m), "referenced now and by the redo step (P3)");
        var copies = m.Duplicate(["A"]);
        True(m.Objects.Count(o => o.PatchAsset == "P1") == 2 && Refs(m) == "P1,P2", "a copy shares the asset (the new step cleared redo)");
        m.Undo();
        m.Delete(["A"]);
        True(m.Objects.All(o => !o.IsPatch) && Refs(m) == "P1,P2", "deleted patches still count while undo can bring them back");
        m.Undo();

        // a step that leaves the history no longer counts: P9 is only in the oldest kept step, then rotated out
        var h = new DocumentModel();
        h.Load([new PageItem("A", "image", "a.png")], []);
        h.AddObject(Patch("q", "A", "P9"));
        h.RemoveObject("q");
        Eq("P9", Refs(h), "in the undo step");
        for (int i = 0; i < DocumentModel.HistoryLimit; i++) h.AddObject(new PageObject("n" + i, "A"));
        Eq("", Refs(h), "rotated out of the 30-step history");
        h.Load([new PageItem("A", "image", "a.png")], []);
        h.AddObject(Patch("r", "A", "P8"));
        h.Undo();
        Eq("P8", Refs(h), "in the redo step");
        h.AddObject(new PageObject("s", "A"));
        Eq("", Refs(h), "a new step clears redo");
        h.Load([new PageItem("A", "image", "a.png")], []);
        Eq("", Refs(h), "a new document");

        // the corrected line's box turns with the page, as the objects do (90° clockwise: (x, y) -> (1 - y, x))
        var t = new DocumentModel();
        t.Load([new PageItem("A", "image", "a.png")], []);
        t.AddObject(new PageObject("c", "A", Kind: "text", X: 0.25, Y: 0.25, W: 0.3, H: 0.1)
            { Correction = new OcrCorrection("k", "OLD", 0.1, 0.2, 0.4, 0.3) });
        t.Transform(["A"], 90);
        var turned = t.Objects.Single().Correction!;
        True(Math.Abs(turned.Left - 0.7) < 1e-9 && Math.Abs(turned.Top - 0.1) < 1e-9
             && Math.Abs(turned.Right - 0.8) < 1e-9 && Math.Abs(turned.Bottom - 0.4) < 1e-9, "rotated correction box");
        t.Transform(["A"], 0, "h");
        var mirrored = t.Objects.Single().Correction!;
        True(Math.Abs(mirrored.Left - 0.2) < 1e-9 && Math.Abs(mirrored.Right - 0.3) < 1e-9 && mirrored.LineKey == "k"
             && mirrored.OriginalText == "OLD", "mirrored correction box keeps key and text");
        t.Undo();
        t.Undo();
        Eq(new OcrCorrection("k", "OLD", 0.1, 0.2, 0.4, 0.3), t.Objects.Single().Correction, "undo restores the box");
    }

    /// <summary>C20 (S4.8b2 part B contract, D251 A, spec 2.5 and T175): PatchStore. The same bytes are one asset
    /// (one file, counted once); exactly 32 MiB fits, 4 bytes more is PATCH_LIMIT with nothing written; held assets
    /// count and survive Collect; unreferenced ones are deleted; the size must be the PNG's; Dispose removes the folder.</summary>
    private static void C20()
    {
        string root = Path.Combine(_temp, "patches-" + Guid.NewGuid().ToString("N")[..8]);
        var store = new PatchStore(root);
        try
        {
            byte[] small = Png(10, 20, SKColors.Red);
            var a = store.Put(small, 10, 20, []);
            Eq(PatchStore.CostOf(10, 20), a.Cost, "cost w×h×4");
            True(File.Exists(a.Path) && Path.GetDirectoryName(a.Path) == store.Root, "written in the folder");
            Eq(a, store.Put([.. small], 10, 20, []), "the same bytes are the same asset");
            Eq(1, Directory.GetFiles(root).Length, "one file");
            Eq("BAD_ARGUMENT", Code(() => store.Put(small, 11, 20, [])), "size not the PNG's");
            Eq("BAD_ARGUMENT", Code(() => store.Put([1, 2, 3], 1, 1, [])), "not a PNG");
            Eq(a.Cost, store.Cost([a.Id, a.Id, "unknown"]), "an id counts once; unknown ids nothing");

            // exactly the limit: a + extra fills 32 MiB; 4 bytes more is refused before anything is written
            long rest = PatchStore.Limit - a.Cost - PatchStore.CostOf(1, 1);
            True(store.Fits([a.Id], [(1, 1, rest)]) && !store.Fits([a.Id], [(1, 1, rest + 4)]), "Fits at and past the limit");
            var b = store.Put(Png(1, 1, SKColors.Blue), 1, 1, [a.Id], extra: rest);
            Eq(PatchStore.Limit, store.Cost([a.Id, b.Id]), "exactly 32 MiB kept");
            int files = Directory.GetFiles(root).Length;
            Eq("PATCH_LIMIT", Code(() => store.Put(Png(1, 1, SKColors.Green), 1, 1, [a.Id, b.Id])), "one more is refused");
            Eq(files, Directory.GetFiles(root).Length, "nothing written when refused");
            Eq(b, store.Put(Png(1, 1, SKColors.Blue), 1, 1, [a.Id, b.Id]), "storing a kept asset again costs nothing");

            // held assets count and are not collected; unreferenced ones go
            var hold = store.Hold([b.Id, b.Id]);
            Eq("PATCH_LIMIT", Code(() => store.Put(Png(2, 1, SKColors.Green), 2, 1, [a.Id])), "held asset still counts");
            Eq(0, store.Collect([a.Id]), "held and referenced kept");
            hold.Dispose();
            hold.Dispose();
            Eq(1, store.Collect([a.Id]), "released: collected");
            True(store.Find(b.Id) is null && !File.Exists(b.Path) && File.Exists(a.Path), "its file is deleted");
            var c = store.Put(Png(1, 1, SKColors.Blue), 1, 1, [a.Id], extra: rest);
            True(c.Id == b.Id && File.Exists(c.Path), "collected bytes can be stored again");
            Eq(2, store.Collect([]), "nothing referenced: all go");
            Eq(0, Directory.GetFiles(root).Length, "folder empty");
        }
        finally
        {
            store.Dispose();
        }
        True(!Directory.Exists(root), "Dispose removes the folder");
    }

    private static string Ids(DocumentModel m) => string.Join(",", m.Objects.Select(o => o.Id));

    private static string Refs(DocumentModel m) => string.Join(",", m.ReferencedPatchAssets().Order(StringComparer.Ordinal));

    private static byte[] Png(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
