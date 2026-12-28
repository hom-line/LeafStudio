using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Ink;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using SkiaSharp;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.6b2 T139-T142 (D214 B, D215 A, D211 A, D212 A): calibrated shapes and their handles, text boxes, page
/// typing, pictures, how they look next to test_notes' WPF drawing, and the screen. The comparison side is test_notes'
/// own code (GeometryRecognition, GeometryPrecisionEditing, InkEditingOperations, FlowTextService, vendored byte for
/// byte) and WPF itself (tools/s46_wpf_reference).</summary>
internal static partial class Program
{
    // ------------------------------------------------------------------ fixtures
    /// <summary>A hand-drawn-looking trace of a shape: corners joined by many points, with a little wobble.</summary>
    private static List<InkSample> Trace46(string kind, double x, double y, double w, double h)
    {
        var corners = kind switch
        {
            "line" => new List<(double, double)> { (x, y), (x + w, y + h) },
            "rectangle" => [(x, y), (x + w, y), (x + w, y + h), (x, y + h), (x, y + 2)],
            "triangle" => [(x + w / 2, y), (x + w, y + h), (x, y + h), (x + w / 2 - 2, y + 2)],
            "diamond" => [(x + w / 2, y), (x + w, y + h / 2), (x + w / 2, y + h), (x, y + h / 2), (x + w / 2 - 2, y + 2)],
            "arrow" => [(x, y + h), (x + w, y), (x + w - 20, y + 4), (x + w, y), (x + w - 6, y + 19)],
            _ => Enumerable.Range(0, 49).Select(i => (x + w / 2 + Math.Cos(2 * Math.PI * i / 48) * w / 2, y + h / 2 + Math.Sin(2 * Math.PI * i / 48) * h / 2)).ToList(),
        };
        var list = new List<InkSample>();
        for (int c = 0; c + 1 < corners.Count; c++)
        {
            var (ax, ay) = corners[c];
            var (bx, by) = corners[c + 1];
            int steps = kind == "ellipse" ? 2 : 14;
            for (int i = 0; i < steps; i++)
            {
                double t = i / (double)steps, wobble = Math.Sin((c * steps + i) * 1.7) * .6;
                list.Add(new InkSample { X = ax + (bx - ax) * t + wobble, Y = ay + (by - ay) * t - wobble, Pressure = .5 });
            }
        }
        list.Add(new InkSample { X = corners[^1].Item1, Y = corners[^1].Item2, Pressure = .5 });
        return list;
    }

    private static StrokeInput Drawn46(List<InkSample> samples, string style = "ballpoint") =>
        new(samples, style, "#1976d2", 2.8, 1, DateTimeOffset.UtcNow, 900);

    /// <summary>A PNG (or JPEG) picture of w × h with a colour gradient (SkiaSharp).</summary>
    private static byte[] Picture46(int w, int h, bool jpeg = false)
    {
        using var bmp = new SKBitmap(w, h);
        if ((long)w * h > 1_000_000) bmp.Erase(new SKColor(90, 140, 200));
        else for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                bmp.SetPixel(x, y, new SKColor((byte)(x * 255 / Math.Max(1, w - 1)), (byte)(y * 255 / Math.Max(1, h - 1)), 160));
        using var data = bmp.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 92);
        return data.ToArray();
    }

    /// <summary>The element as test_notes would store it after one of its shape edits: the vendored function's
    /// result, the pressure as WPF's float, the box from the drawn outline.</summary>
    private static string Expected46(InkElement vendored)
    {
        foreach (var s in vendored.Samples) s.Pressure = (float)s.Pressure;
        (vendored.X, vendored.Y, vendored.Width, vendored.Height) = InkOutline.Bounds(vendored.Samples, vendored.PenStyle, vendored.Thickness, shape: true);
        return Json46(vendored);
    }

    /// <summary>A grey RGB PNG of any size, written row by row (a large one stays small on disk and in memory).</summary>
    private static byte[] BlankPng46(int w, int h)
    {
        using var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] body)
        {
            var head = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head, body.Length);
            file.Write(head);
            byte[] typed = [.. System.Text.Encoding.ASCII.GetBytes(type), .. body];
            file.Write(typed);
            uint crc = 0xFFFFFFFF;
            foreach (byte b in typed)
            {
                crc ^= b;
                for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(head, ~crc);
            file.Write(head);
        }
        var ihdr = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr, w);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = 8; ihdr[9] = 2;
        Chunk("IHDR", ihdr);
        using (var idat = new MemoryStream())
        {
            using (var z = new ZLibStream(idat, CompressionLevel.Fastest, leaveOpen: true))
            {
                var row = new byte[1 + w * 3];
                Array.Fill(row, (byte)200);
                row[0] = 0;
                for (int y = 0; y < h; y++) z.Write(row);
            }
            Chunk("IDAT", idat.ToArray());
        }
        Chunk("IEND", []);
        return file.ToArray();
    }

    private static HashSet<string> Zip46(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.Entries.Select(z => z.FullName).ToHashSet();
    }

    private static InkElement Clone46(InkElement e) => JsonSerializer.Deserialize<InkElement>(JsonSerializer.Serialize(e))!;

    // ------------------------------------------------------------------ T139
    /// <summary>T139: a held stroke is stored as test_notes stores it (the fitted points from GeometryRecognition.TryFit,
    /// GeometryKind, the drawn points in OriginalSamples, the stroke's timing, a box without the curve fit), for every
    /// kind and for 自動; one undo step. Precision handles, line ends and arrow wings give exactly what
    /// GeometryPrecisionEditing / InkEditingOperations give; refused or still drags change nothing and leave no undo
    /// step; a drag is one undo step; Esc puts the shape back.</summary>
    private static void T139InkShapes()
    {
        string dir = NewDir("ink139");
        string path = InkNote46(dir, "Shapes");
        var s = InkEditSession.Open(Entry46(path), out string? why) ?? throw new InvalidOperationException(why);
        var stored = new Dictionary<string, InkElement>();
        double slot = 0;
        foreach (string kind in GeometryRecognition.Kinds)
        {
            double x = 60 + slot % 3 * 230, y = 160 + Math.Floor(slot / 3) * 220;
            slot++;
            var trace = Trace46(kind, x, y, kind == "line" ? 180 : 160, kind == "line" ? 60 : 120);
            var fit = GeometryRecognition.TryFit(trace, kind) ?? throw new InvalidOperationException("test_notes found no " + kind + " in the trace");
            int undo = 0;
            while (s.CanUndo) { s.Undo(); undo++; }
            for (int i = 0; i < undo; i++) s.Redo();
            var ink = s.AddShape(0, Drawn46(trace), fit) ?? throw new InvalidOperationException("page full");
            stored[kind] = ink;
            True(ink.GeometryKind == fit.Kind && ink.GeometryKind == kind, kind + ": GeometryKind " + ink.GeometryKind);
            True(ink.Samples.Count == fit.Samples.Count && ink.Samples.Zip(fit.Samples).All(z => z.First.X == z.Second.X && z.First.Y == z.Second.Y && z.First.Pressure == (float)z.Second.Pressure),
                kind + ": the fitted points as test_notes commits them (StylusPoint pressure is a float)");
            True(Json46(ink.OriginalSamples!) == Json46(trace), kind + ": the drawn points kept in OriginalSamples");
            var box = InkOutline.Bounds(ink.Samples, "ballpoint", 2.8, shape: true);
            True(ink.X == box.X && ink.Y == box.Y && ink.Width == box.Width && ink.Height == box.Height, kind + ": the box is the shape's outline without the curve fit");
            True(ink.Replay is { DurationMilliseconds: 900 } && ink.Color == "#1976D2" && ink.PenStyle == "ballpoint", kind + ": timing, colour and pen kept");
            True(s.Ink(0).Last().Id == ink.Id, kind + ": added to the page");
        }
        var autoTrace = Trace46("rectangle", 520, 700, 200, 150);
        var autoFit = GeometryRecognition.TryFit(autoTrace);
        True(autoFit?.Kind == "rectangle", "自動 finds the rectangle (" + autoFit?.Kind + ")");
        int count = s.Ink(0).Count();
        var auto = s.AddShape(0, Drawn46(autoTrace), autoFit!)!;
        True(s.Undo() == 0 && s.Ink(0).Count() == count && s.Redo() == 0 && s.Ink(0).Last().Id == auto.Id, "one shape is one undo step");
        True(GeometryRecognition.TryFit([new InkSample { X = 1, Y = 1 }, new InkSample { X = 2, Y = 1.5 }]) is null, "a tiny scribble finds no shape");
        True(InkOutline.Pieces(stored["rectangle"]).Count == stored["rectangle"].Samples.Count - 1 && InkOutline.CentreLine(stored["rectangle"].Samples, "ballpoint", shape: true).Count == stored["rectangle"].Samples.Count,
            "a calibrated shape is drawn through its corners (no curve fit)");

        // precision handles: the same result as test_notes' own functions
        double pw = s.Page(0).Width, ph = s.Page(0).Height;
        foreach (var (kind, key, dx, dy, ratio) in new[]
                 {
                     ("rectangle", "SE", 30.0, 20.0, false), ("rectangle", "N", 0.0, -15.0, false), ("rectangle", "NE", 25.0, -10.0, true),
                     ("ellipse", "E", 40.0, 0.0, false), ("ellipse", "S", 0.0, 25.0, true),
                     ("triangle", "v0", -20.0, -10.0, false), ("diamond", "v1", 25.0, 5.0, true),
                 })
        {
            var now = (InkElement)s.Elements(0).Single(e => e.Id == stored[kind].Id);
            var controls = InkEditSession.Controls(now);
            True(Json46(controls) == Json46(GeometryPrecisionEditing.GetControls(now)), kind + ": the handles are test_notes' GetControls");
            var c = controls.Single(k => k.Key == key);
            int depth = 0;
            while (s.CanUndo) { s.Undo(); depth++; }
            for (int i = 0; i < depth; i++) s.Redo();
            s.BeginGesture(0);
            True(s.MoveControl(0, now.Id, key, c.X + dx / 2, c.Y + dy / 2, ratio) && s.MoveControl(0, now.Id, key, c.X + dx, c.Y + dy, ratio), kind + " " + key + ": dragged");
            s.EndGesture();
            var after = (InkElement)s.Elements(0).Single(e => e.Id == now.Id);
            // the drag goes through the half-way point, as the mouse does; test_notes applies each move to the shape as it is then
            string viaHalf = Expected46(GeometryPrecisionEditing.MoveControl(
                GeometryPrecisionEditing.MoveControl(Clone46(now), key, c.X + dx / 2, c.Y + dy / 2, pw, ph, ratio), key, c.X + dx, c.Y + dy, pw, ph, ratio));
            True(Json46(after) == viaHalf, kind + " " + key + (ratio ? " (Shift)" : "") + ": the same as test_notes' MoveControl, step by step");
            True(after.Replay is null && after.OriginalSamples is not null && Json46(after.OriginalSamples) == Json46(now.OriginalSamples!), kind + ": MoveControl drops the replay data and keeps the sketch, as test_notes does");
            s.Undo();
            True(Json46(s.Elements(0).Single(e => e.Id == now.Id)) == Json46(now), kind + " " + key + ": the whole drag is one undo step");
            s.Redo();
        }
        var rect = (InkElement)s.Elements(0).Single(e => e.Id == stored["rectangle"].Id);
        int undoDepth = 0;
        while (s.CanUndo) { s.Undo(); undoDepth++; }
        for (int i = 0; i < undoDepth; i++) s.Redo();
        string before = Json46(s.Elements(0));
        s.BeginGesture(0);
        True(!s.MoveControl(0, rect.Id, "SE", pw + 20, ph + 20, false), "a handle off the page is refused (test_notes rejects, never clamps)");
        var se = InkEditSession.Controls(rect).Single(k => k.Key == "SE");
        True(!s.MoveControl(0, rect.Id, "SE", se.X, se.Y, false), "a drag that moves nothing changes nothing");
        s.EndGesture();
        True(Json46(s.Elements(0)) == before, "refused and still drags leave the page as it was");
        int depthNow = 0;
        while (s.CanUndo) { s.Undo(); depthNow++; }
        for (int i = 0; i < depthNow; i++) s.Redo();
        True(depthNow == undoDepth, "and leave no undo step");
        s.BeginGesture(0);
        True(s.MoveControl(0, rect.Id, "SE", se.X + 40, se.Y + 40, false), "dragged before Esc");
        s.CancelGesture();
        True(Json46(s.Elements(0)) == before, "Esc puts the shape back");

        // line ends and arrow ends and wings
        var line = (InkElement)s.Elements(0).Single(e => e.Id == stored["line"].Id);
        var ends = InkEditSession.LineHandles(line)!.Value;
        True(ends.Start.X == line.Samples[0].X && ends.End.X == line.Samples[^1].X && ends.Wing1 is null, "a line's handles are its two ends");
        foreach (var (start, x, y, snap) in new[] { (false, ends.End.X + 30, ends.End.Y + 3, true), (true, ends.Start.X - 20, ends.Start.Y + 50, false) })
        {
            var now = (InkElement)s.Elements(0).Single(e => e.Id == line.Id);
            string expected = Expected46(InkEditingOperations.MoveLineEndpoint(Clone46(now), start, x, y, pw, ph, snap));
            True(s.MoveLineEnd(0, line.Id, start, x, y, snap, false), "line end dragged");
            True(Json46(s.Elements(0).Single(e => e.Id == line.Id)) == expected, $"line {(start ? "start" : "end")}{(snap ? " (axis snap)" : " (Alt)")}: the same as MoveLineEndpoint");
        }
        var fixedEnd = ((InkElement)s.Elements(0).Single(e => e.Id == line.Id)).Samples[0];
        True(!s.MoveLineEnd(0, line.Id, false, fixedEnd.X + 3, fixedEnd.Y + 3, true, false), "a line under 8 units is refused");

        var arrow = (InkElement)s.Elements(0).Single(e => e.Id == stored["arrow"].Id);
        var ah = InkEditSession.LineHandles(arrow)!.Value;
        True(ah.End.X == arrow.Samples[1].X && ah.Wing1!.X == arrow.Samples[2].X && ah.Wing2!.X == arrow.Samples[4].X, "an arrow's handles: tail, tip (point 1), wings (points 2 and 4)");
        foreach (var (tail, x, y, axis, diagonal) in new[] { (false, ah.End.X + 25, ah.End.Y - 12, true, false), (true, ah.Start.X - 10, ah.Start.Y + 30, true, true), (false, ah.End.X + 5, ah.End.Y + 40, false, false) })
        {
            var now = (InkElement)s.Elements(0).Single(e => e.Id == arrow.Id);
            string expected = Expected46(InkEditingOperations.MoveArrowEndpoint(Clone46(now), tail, x, y, pw, ph, axis, diagonal));
            True(s.MoveLineEnd(0, arrow.Id, tail, x, y, axis, diagonal), "arrow end dragged");
            True(Json46(s.Elements(0).Single(e => e.Id == arrow.Id)) == expected, $"arrow {(tail ? "tail" : "tip")} (axis {axis}, diagonal {diagonal}): the same as MoveArrowEndpoint");
        }
        {
            var now = (InkElement)s.Elements(0).Single(e => e.Id == arrow.Id);
            var tip = now.Samples[1]; var w1 = now.Samples[2];
            double wx = tip.X + (w1.X - tip.X) * 1.2, wy = tip.Y + (w1.Y - tip.Y) * 1.2;
            string expected = Expected46(InkEditingOperations.MoveArrowWing(Clone46(now), 1, wx, wy, pw, ph));
            True(s.MoveArrowWing(0, arrow.Id, 1, wx, wy) && Json46(s.Elements(0).Single(e => e.Id == arrow.Id)) == expected, "arrow wing 1: the same as MoveArrowWing");
            var w2 = now.Samples[4];
            string keep = Json46(s.Elements(0));
            True(!s.MoveArrowWing(0, arrow.Id, 1, w2.X, w2.Y) && Json46(s.Elements(0)) == keep, "a wing on the other wing's side is refused, nothing changes");
        }
        True(!s.MoveControl(0, line.Id, "SE", 10, 10, false) && InkEditSession.Controls(line).Count == 0 && InkEditSession.LineHandles(rect) is null,
            "a line has no precision handles, a rectangle no end handles");
        var plain = s.Ink(0).First(i => i.GeometryKind.Length == 0);
        True(!s.MoveLineEnd(0, plain.Id, true, 50, 50, true, false) && InkEditSession.Controls(plain).Count == 0, "a freehand stroke has no shape handles");

        var store = new RestorePointStore(NewDir("ink139-restore"));
        var saved = s.Save(store);
        True(saved.Items.Single().Status == "WRITTEN", "saved: " + Json46(saved.Items));
        var back = NoteArchive.Load(path);
        DocumentValidator.Validate(back.Document);
        var shapes = back.Document.Pages[0].Layers[0].Elements.OfType<InkElement>().Where(i => i.GeometryKind.Length > 0).ToList();
        True(shapes.Count == GeometryRecognition.Kinds.Length + 1 && shapes.All(i => i.OriginalSamples is { Count: > 0 }), "the file has every shape with its sketch (" + shapes.Count + ")");
    }

    // ------------------------------------------------------------------ T140
    /// <summary>T140: 文字框 ＋ stores test_notes' defaults; editing is one undo step per editing session; 頁面打字 stores
    /// FlowText as test_notes (line ends "\n", empty is null, over the limit refused) and groups typing; pictures: the
    /// lowercase SHA-256 asset, the media type from the extension, 440 wide at (80, 150) and the height WPF decodes;
    /// over 16 MiB, not PNG/JPEG and over 25,000,000 decoded pixels refused; saved, the file passes test_notes' loader
    /// and validator with the asset's bytes; the writer refuses a new asset whose name is not its hash, one too large,
    /// one that is not a picture, and drops one no element uses.</summary>
    private static void T140InkTextPictures()
    {
        string dir = NewDir("ink140");
        string path = InkNote46(dir, "Content");
        var s = InkEditSession.Open(Entry46(path), out string? why) ?? throw new InvalidOperationException(why);

        var box = s.AddTextBox(0)!;
        True(box is { Text: "輸入文字…", X: 80, Y: 100, Width: 280, Height: 135, FontSize: 14, Color: "#202124", PdfAnnotation: null, RotationDegrees: 0 },
            "文字框 ＋: test_notes AddTextCore's box: " + Json46(box));
        True(s.Elements(0).Last().Id == box.Id, "added after the page's other items");
        s.BeginGesture(0);
        True(s.SetText(0, box.Id, "第一") && s.SetText(0, box.Id, "第一行\n第二行") && !s.SetText(0, box.Id, "第一行\n第二行"), "typed (the same text twice is no change)");
        s.EndGesture();
        True(((TextElement)s.Elements(0).Single(e => e.Id == box.Id)).Text == "第一行\n第二行", "the box holds the text");
        s.Undo();
        True(((TextElement)s.Elements(0).Single(e => e.Id == box.Id)).Text == "輸入文字…", "one editing session is one undo step");
        s.Redo();
        True(!s.SetText(0, box.Id, new string('a', InkEditSession.MaxTextBoxChars + 1)), "over 1,000,000 characters is refused (DocumentValidator)");
        // test_notes clears Redo only when a change is recorded (CommitInkGesture, CommitPendingInlineFlowUndo)
        string BoxText() => ((TextElement)s.Elements(0).Single(e => e.Id == box.Id)).Text;
        s.BeginGesture(0);
        s.SetText(0, box.Id, "redo-a");
        s.EndGesture();
        s.Undo();
        s.BeginGesture(0);
        s.SetText(0, box.Id, "dragged, then Esc");
        s.CancelGesture();
        True(s.CanRedo && BoxText() == "第一行\n第二行", "Esc on an edit puts it back and the redo step stays");
        s.BeginGesture(0);
        s.SetFlowText(0, "zz");
        s.SetFlowText(0, "");
        s.EndTyping();
        True(s.CanRedo && s.Page(0).FlowText is null, "typed and taken back keeps the redo step too");
        s.Redo();
        True(BoxText() == "redo-a", "and redo still works");
        s.BeginGesture(0);
        s.SetText(0, box.Id, "第一行\n第二行");
        s.EndGesture();
        True(!s.CanRedo, "a real change clears redo, as before");

        // 頁面打字
        s.BeginGesture(0);
        True(s.SetFlowText(0, "a\r\nb\rc") == "saved" && s.Page(0).FlowText == "a\nb\nc", "line ends stored as \\n (test_notes)");
        True(s.SetFlowText(0, "a\nb\nc") == "same", "the same text is no change");
        True(s.SetFlowText(0, "a\nb\nc\nd") == "saved", "more typing in the same group");
        s.EndTyping();
        s.Undo();
        True(s.Page(0).FlowText is null, "a typing group is one undo step");
        s.Redo();
        int depth = 0;
        while (s.CanUndo) { s.Undo(); depth++; }
        for (int i = 0; i < depth; i++) s.Redo();
        s.BeginGesture(0);
        s.SetFlowText(0, "a\nb\nc\ndX");
        s.SetFlowText(0, "a\nb\nc\nd");
        s.EndTyping();
        int depth2 = 0;
        while (s.CanUndo) { s.Undo(); depth2++; }
        for (int i = 0; i < depth2; i++) s.Redo();
        True(depth2 == depth, "typed and taken back in one group leaves no undo step (test_notes CommitPendingInlineFlowUndo)");
        True(s.SetFlowText(0, "bad\u0001") == "invalid" && s.SetFlowText(0, new string('x', FlowTextService.MaxCharsPerPage + 1)) == "invalid" && s.Page(0).FlowText == "a\nb\nc\nd",
            "a control character or over 150,000 characters is refused (FlowTextService.Validate); the page keeps its text");
        s.BeginGesture(0);
        True(s.SetFlowText(1, "") == "same", "an empty page stays without text");
        s.EndTyping();

        // pictures
        byte[] png = Picture46(640, 480);
        string id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png)).ToLowerInvariant();
        var img = s.AddPicture(0, png, ".PNG", 640, 480, out string? refused)!;
        True(refused is null && img is { X: 80, Y: 150, Width: 440, MediaType: "image/png" } && img.AssetId == id && Near46(img.Height, 440.0 * 900 / 1200),
            "a picture as test_notes adds it (asset = SHA-256, 440 wide at 80,150; 640×480 decodes to 1200×900): " + Json46(img));
        byte[] jpg = Picture46(300, 1001, jpeg: true);
        var img2 = s.AddPicture(0, jpg, ".jpg", 300, 1001, out _)!;
        True(img2.MediaType == "image/jpeg" && Near46(img2.Height, 440.0 * 4004 / 1200), "a JPEG: image/jpeg; 300×1001 decodes to 1200×4004: " + img2.Height);
        True(s.Asset(id) is { } kept && kept.AsSpan().SequenceEqual(png) && s.Asset(new string('0', 64)) is null, "the new picture's bytes are kept for drawing");
        True(PictureHeader.TrySize(png, out int hw, out int hh) && (hw, hh) == (640, 480) && PictureHeader.TrySize(jpg, out hw, out hh) && (hw, hh) == (300, 1001)
             && PictureHeader.TrySize(BlankPng46(8000, 6000), out hw, out hh) && (hw, hh) == (8000, 6000)
             && !PictureHeader.TrySize("GIF89a"u8, out _, out _) && !PictureHeader.TrySize(png.AsSpan(0, 20), out _, out _) && !PictureHeader.TrySize(jpg.AsSpan(0, 4), out _, out _),
            "the size is read from the PNG IHDR / JPEG SOF header without decoding; other or cut-off bytes have none");
        var big = new byte[NotePageWriter.MaxPictureBytes + 1];
        png.CopyTo(big, 0);
        True(s.AddPicture(0, big, ".png", 640, 480, out refused) is null && refused == "size", "over 16 MiB is refused (" + refused + ")");
        True(s.AddPicture(0, "GIF89a-not-a-picture"u8.ToArray(), ".png", 10, 10, out refused) is null && refused == "format", "not PNG or JPEG is refused (" + refused + ")");
        True(s.AddPicture(0, Picture46(1, 1), ".png", 1200, 20834, out refused) is null && refused == "pixels", "1200 × 20,834 is over 25,000,000 decoded pixels: refused (" + refused + ")");
        True(s.AddPicture(0, Picture46(1, 1), ".png", 1200, 20833, out refused) is not null, "1200 × 20,833 is still allowed (" + refused + ")");
        s.Undo();
        True(InkEditSession.DecodedHeight(7, 3) == 514 && InkEditSession.DecodedHeight(1000, 333) == 399 && InkEditSession.DecodedHeight(2400, 1) == 1,
            "the decoded height rounds down, at least 1 (as measured from WPF)");
        // a picture added and removed again is not written
        var gone = s.AddPicture(0, Picture46(20, 10), ".png", 20, 10, out _)!;
        s.Delete(0, [gone.Id]);

        var store = new RestorePointStore(NewDir("ink140-restore"));
        var r = s.Save(store);
        True(r.Items.Single().Status == "WRITTEN", "saved: " + Json46(r.Items));
        var back = NoteArchive.Load(path);
        DocumentValidator.Validate(back.Document);
        var page = back.Document.Pages[0];
        True(page.FlowText == "a\nb\nc\nd" && page.Layers[0].Elements.OfType<TextElement>().Any(t => t.Text == "第一行\n第二行"), "the file has the typed text and the text box");
        True(back.Assets.TryGetValue(id, out var bytes) && bytes.AsSpan().SequenceEqual(png) && back.Assets.ContainsKey(img2.AssetId), "the file has both new pictures, byte for byte");
        True(!back.Assets.ContainsKey(gone.AssetId), "a picture deleted before saving is not written");
        var names = Zip46(path);
        True(names.Contains("assets/" + id) && names.Contains("assets/" + img2.AssetId) && !names.Contains("assets/" + gone.AssetId), "the ZIP holds assets/<id> for each picture");

        // the writer on its own
        string path2 = InkNote46(dir, "Writer");
        var entry2 = Entry46(path2);
        var w = InkEditSession.Open(entry2, out why) ?? throw new InvalidOperationException(why);
        string sha2 = Sha46(path2);
        byte[] pic = Picture46(30, 20);
        string picId = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pic)).ToLowerInvariant();
        foreach (var (what, assetId, assetBytes, media) in new (string, string, byte[], string)[]
                 {
                     ("a new asset whose name is not its hash", new string('b', 64), pic, "image/png"),
                     ("a new asset over 16 MiB", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(big)).ToLowerInvariant(), big, "image/png"),
                     ("a new asset that is not a picture", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("%PDF-1.7"u8.ToArray())).ToLowerInvariant(), "%PDF-1.7"u8.ToArray(), "image/png"),
                     ("a picture with another media type", picId, pic, "image/gif"),
                 })
        {
            var pages = Pages46(w).Select(pg => JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(pg))!).ToList();
            pages[0].Layers[0].Elements.Add(new ImageElement { AssetId = assetId, MediaType = media, X = 10, Y = 10, Width = 30, Height = 20 });
            var res = NotePageWriter.Save(store, entry2, w.Snapshot, new NotePagesEdit(pages, null, new Dictionary<string, byte[]> { [assetId] = assetBytes }));
            True(res.Items.Single() is { Status: "FAILED", Error: { } err } && err.Contains("EDIT_NEW_ASSET") && Sha46(path2) == sha2, what + " is refused: " + Json46(res.Items));
        }
        var longPages = Pages46(w).Select(pg => JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(pg))!).ToList();
        longPages[0].FlowText = new string('x', FlowTextService.MaxCharsPerPage + 1);
        var longRes = NotePageWriter.Save(store, entry2, w.Snapshot, new NotePagesEdit(longPages, null));
        True(longRes.Items.Single().Status == "FAILED" && Sha46(path2) == sha2,
            "page text over 150,000 characters is refused by the writer too (test_notes' NoteArchive.Save validates the file): " + Json46(longRes.Items));
        var unused = NotePageWriter.Save(store, entry2, w.Snapshot, new NotePagesEdit(
            Pages46(w).Select(pg => JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(pg))!).Select((pg, i) => { if (i == 0) pg.FlowText = "x"; return pg; }).ToList(),
            null, new Dictionary<string, byte[]> { [picId] = pic }));
        True(unused.Items.Single().Status == "WRITTEN" && !NoteArchive.Load(path2).Assets.ContainsKey(picId), "a new asset no element uses is not written: " + Json46(unused.Items));
    }

    // ------------------------------------------------------------------ T141
    private sealed record LookBox46(string Name, double X, double Y, double W, double H, bool Ink);

    private const string T141Name = "T141-s46b2-ink-content-look-vs-wpf";

    private static void T141InkContentIsolated()
    {
        // The WPF bitmaps are identical across runs, but prior headless screens change Leaf's text rasters.
        // Give both renderers a fresh process while keeping the same page, screenshots and comparisons.
        if (string.Equals(_only, T141Name, StringComparison.Ordinal))
        {
            T141InkContentLook();
            return;
        }

        string output = _evidence is null ? NewDir("t141-isolated") : Path.Combine(_evidence, "t141-isolated");
        var run = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (string arg in new[] { typeof(Program).Assembly.Location, "--only", T141Name, "--evidence", output })
            run.ArgumentList.Add(arg);
        using var child = Process.Start(run)!;
        var stdout = child.StandardOutput.ReadToEndAsync();
        var stderr = child.StandardError.ReadToEndAsync();
        if (!child.WaitForExit(300_000))
        {
            child.Kill(entireProcessTree: true);
            throw new TimeoutException("T141 isolated rendering did not finish.");
        }
        Console.WriteLine("  T141 isolated process:");
        foreach (string line in (stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult()).TrimEnd().Split('\n'))
            Console.WriteLine("    " + line.TrimEnd('\r'));
        if (File.Exists(Path.Combine(output, "measurements.json")))
        {
            using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "measurements.json")));
            foreach (var item in data.RootElement.EnumerateObject())
                if (item.Name.StartsWith("t141_", StringComparison.Ordinal))
                    Measurements[item.Name] = item.Value.Clone();
            _maxUiSlice = Math.Max(_maxUiSlice, data.RootElement.GetProperty("max_ui_slice_s").GetDouble());
        }
        Eq(0, child.ExitCode, "T141 in an isolated render process");
    }

    /// <summary>T141: what Leaf stores is what test_notes stores (the text box's place and size; the picture's height
    /// from WPF's own decoder for many sizes), and the page (calibrated shapes, text boxes, a picture, typed text) is
    /// drawn next to test_notes' WPF drawing at 100% and 150%. The look is measured per item, reported and
    /// checked against the thresholds the user accepted (D212 A, 2026-11-22).</summary>
    private static void T141InkContentLook()
    {
        string exe = ReferenceExe46();
        string outDir = NewDir("ink141");

        // the picture's height: Leaf's rule against WPF's decoder (tools/s46_wpf_reference decode)
        var sizes = new (int W, int H)[] { (1, 1), (3, 7), (7, 3), (100, 33), (1000, 333), (1201, 3), (2400, 1), (999, 1000), (13, 17), (300, 1001), (640, 480), (3, 1000), (7, 5), (1, 20834), (1200, 20833), (1200, 20834) };
        var decodeReport = new List<string>();
        foreach (var (pw, ph) in sizes)
        {
            string f = Path.Combine(outDir, $"p{pw}x{ph}.png");
            File.WriteAllBytes(f, Picture46(pw, ph));
            var run = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            run.ArgumentList.Add("decode");
            run.ArgumentList.Add(f);
            string said;
            using (var p = Process.Start(run)!) { said = p.StandardOutput.ReadToEnd().Trim(); p.WaitForExit(60_000); }
            int leafH = InkEditSession.DecodedHeight(pw, ph);
            bool leafRefuses = (long)InkEditSession.DecodeWidth * leafH > 25_000_000;
            string leaf = leafRefuses ? "refused" : $"{InkEditSession.DecodeWidth} {leafH}";
            decodeReport.Add($"{pw}x{ph}: WPF {said} / Leaf {leaf}");
            True(said.StartsWith("refused", StringComparison.Ordinal) ? leafRefuses : said == leaf, $"picture {pw}×{ph}: WPF decodes {said}, Leaf {leaf}");
        }
        Console.WriteLine("  T141 decode: " + string.Join("; ", decodeReport));

        // the page
        var looks = new List<LookBox46>();
        string notePath = "";
        byte[] pic = Picture46(160, 90);
        string picId = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pic)).ToLowerInvariant();
        var (window, vm, _, view, ink) = OpenInk46("ink141", ShellText.Zh, 1600, root =>
        {
            notePath = Path.Combine(root, "Look141.tnote");
            var elements = new List<NoteElement>();
            int n = 0;
            foreach (string kind in GeometryRecognition.Kinds)
            {
                double x = 40 + n % 3 * 250, y = 420 + n / 3 * 190;
                n++;
                var trace = Trace46(kind, x, y, kind == "line" ? 190 : 170, kind == "line" ? 60 : 120);
                var fit = GeometryRecognition.TryFit(trace, kind)!;
                var samples = fit.Samples.Select(p => new InkSample { X = p.X, Y = p.Y, Pressure = (float)p.Pressure }).ToList();
                var b = InkOutline.Bounds(samples, "ballpoint", 3, shape: true);
                elements.Add(new InkElement { X = b.X, Y = b.Y, Width = b.Width, Height = b.Height, Samples = samples, GeometryKind = kind, OriginalSamples = trace, PenStyle = "ballpoint", Color = "#202124", Thickness = 3 });
                looks.Add(new LookBox46("shape-" + kind, b.X - 6, b.Y - 6, b.Width + 12, b.Height + 12, true));
            }
            elements.Add(new TextElement { Text = "輸入文字…", X = 80, Y = 100, Width = 280, Height = 135 });
            looks.Add(new LookBox46("text-default", 80, 100, 280, 135, false));
            elements.Add(new TextElement { Text = "第一行 Leaf\n第二行 test_notes 文字框", X = 420, Y = 100, Width = 300, Height = 120, FontSize = 18, Color = "#1976D2" });
            looks.Add(new LookBox46("text-typed", 420, 100, 300, 120, false));
            elements.Add(new ImageElement { AssetId = picId, MediaType = "image/png", X = 80, Y = 250, Width = 320, Height = 320.0 * InkEditSession.DecodedHeight(160, 90) / 1200 + 0 });
            looks.Add(new LookBox46("picture", 80, 250, 320, 320.0 * InkEditSession.DecodedHeight(160, 90) / 1200, false));
            NoteArchive.Save(new NoteDocument
            {
                Title = "Look141",
                Pages = [new NotePage { Name = "1", FlowText = "頁面打字第一行\nSecond line of typed text that is long enough to wrap across the page width once or twice.", Layers = [new NoteLayer { Elements = elements }] }],
            }, notePath, new Dictionary<string, byte[]> { [picId] = pic });
            return "Look141";
        });
        looks.Add(new LookBox46("flow-text", 50, 40, 694, 90, false));
        var report = new List<Dictionary<string, object>>();
        try
        {
            var canvas = Named<InkPageCanvas>(view, InkNames.Canvas);
            Pump(() => ink.Picture(picId) is not null, 10);
            foreach (double zoom in new[] { 1.0, 1.5 })
            {
                ink.Zoom = zoom;
                Pump(() => Math.Abs(canvas.Bounds.Width - 794 * zoom) < 1 && ink.IsReady, 10);
                var size = new PixelSize((int)Math.Round(794 * zoom), (int)Math.Round(1123 * zoom));
                string leafPng = Path.Combine(outDir, $"leaf-{zoom * 100:0}.png"), wpfPng = Path.Combine(outDir, $"wpf-{zoom * 100:0}.png");
                using (var shot = new RenderTargetBitmap(size, new Vector(96, 96)))
                {
                    shot.Render(canvas);
                    shot.Save(leafPng, PngBitmapEncoderOptions.Default);
                }
                var run = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                foreach (string a in new[] { notePath, "0", zoom.ToString(CultureInfo.InvariantCulture), wpfPng, "full" }) run.ArgumentList.Add(a);
                using (var p = Process.Start(run)!)
                {
                    string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                    True(p.WaitForExit(60_000) && p.ExitCode == 0, "WPF reference: " + output);
                }
                using var leaf = SKBitmap.Decode(leafPng);
                using var wpf = SKBitmap.Decode(wpfPng);
                True(leaf.Width == wpf.Width && leaf.Height == wpf.Height, $"same size ({leaf.Width}x{leaf.Height} / {wpf.Width}x{wpf.Height})");
                foreach (var l in looks)
                {
                    int x0 = Math.Max(0, (int)(l.X * zoom)), y0 = Math.Max(0, (int)(l.Y * zoom));
                    int x1 = Math.Min(leaf.Width, (int)Math.Ceiling((l.X + l.W) * zoom)), y1 = Math.Min(leaf.Height, (int)Math.Ceiling((l.Y + l.H) * zoom));
                    long both = 0, either = 0, inkLeaf = 0, inkWpf = 0, diffSum = 0, pixels = 0;
                    for (int y = y0; y < y1; y++)
                        for (int x = x0; x < x1; x++)
                        {
                            SKColor a = leaf.GetPixel(x, y), b = wpf.GetPixel(x, y);
                            int ia = InkAt46(a), ib = InkAt46(b);
                            inkLeaf += ia;
                            inkWpf += ib;
                            bool ma = ia >= 24, mb = ib >= 24;
                            if (ma || mb) either++;
                            if (ma && mb) both++;
                            diffSum += Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));
                            pixels++;
                        }
                    report.Add(new Dictionary<string, object>
                    {
                        ["zoom"] = zoom, ["item"] = l.Name,
                        ["iou"] = either == 0 ? 1.0 : Math.Round((double)both / either, 3),
                        ["ink_ratio"] = inkWpf == 0 ? (inkLeaf == 0 ? 1.0 : 99.0) : Math.Round((double)inkLeaf / inkWpf, 3),
                        ["mean_diff"] = pixels == 0 ? 0.0 : Math.Round((double)diffSum / pixels, 1),
                    });
                }
            }
        }
        finally { Close(window, vm); }

        File.WriteAllText(Path.Combine(outDir, "t141.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        foreach (var r in report)
            Console.WriteLine($"  T141 {r["zoom"],4} {r["item"],-18} IoU {r["iou"],5}  ink {r["ink_ratio"],6}  mean diff {r["mean_diff"],5}");
        if (_evidence is not null)
        {
            string keep = Path.Combine(_evidence, "t141");
            Directory.CreateDirectory(keep);
            foreach (string f in Directory.EnumerateFiles(outDir, "*.png").Where(f => Path.GetFileName(f).StartsWith("leaf", StringComparison.Ordinal) || Path.GetFileName(f).StartsWith("wpf", StringComparison.Ordinal))
                         .Append(Path.Combine(outDir, "t141.json")))
                File.Copy(f, Path.Combine(keep, Path.GetFileName(f)), overwrite: true);
            outDir = keep;
        }
        Console.WriteLine("  T141 pictures: " + outDir);
        Measurements["t141_min_iou"] = report.Min(r => (double)r["iou"]);
        Measurements["t141_ink_ratio_range"] = $"{report.Min(r => (double)r["ink_ratio"])}-{report.Max(r => (double)r["ink_ratio"])}";
        Measurements["t141_max_mean_diff"] = report.Max(r => (double)r["mean_diff"]);
        // D212 A: the thresholds the user accepted on 2026-11-22 after seeing these numbers and pictures (「Accept
        // thresholds」): shapes and the picture IoU >= 0.85, ink 0.9-1.1, mean diff <= 5; text boxes IoU >= 0.55,
        // ink 0.9-1.15, mean diff <= 8; the page's typed text IoU >= 0.5, ink 0.9-1.15, mean diff <= 15.
        foreach (var r in report)
        {
            string item = (string)r["item"];
            (double iou, double inkLow, double inkHigh, double diff) limit = item.StartsWith("text-", StringComparison.Ordinal) ? (.55, .9, 1.15, 8)
                : item == "flow-text" ? (.5, .9, 1.15, 15) : (.85, .9, 1.1, 5);
            double iouV = (double)r["iou"], inkV = (double)r["ink_ratio"], diffV = (double)r["mean_diff"];
            True(iouV >= limit.iou && inkV >= limit.inkLow && inkV <= limit.inkHigh && diffV <= limit.diff,
                $"{item} at {r["zoom"]}: IoU {iouV} (>= {limit.iou}), ink {inkV} ({limit.inkLow}-{limit.inkHigh}), mean diff {diffV} (<= {limit.diff})");
        }
    }

    // ------------------------------------------------------------------ T142
    /// <summary>A held mouse stroke: press, the points, then hold still until the shape preview shows (the canvas's
    /// own 90 ms timer and 650 ms rule), and optionally Esc before letting go.</summary>
    private static (bool Previewed, double HeldSeconds) HeldStroke46(Window window, InkPageCanvas canvas, InkEditorViewModel ink, List<InkSample> trace, bool esc = false, double hold = 1.2)
    {
        var points = trace.Select(p => new Point(p.X * ink.Zoom, p.Y * ink.Zoom)).ToList();
        var a = InWindow(canvas, points[0], window);
        window.MouseMove(a, RawInputModifiers.None);
        window.MouseDown(a, MouseButton.Left, RawInputModifiers.None);
        foreach (var p in points.Skip(1))
        {
            window.MouseMove(InWindow(canvas, p, window), RawInputModifiers.LeftMouseButton);
            Pump(() => true);
        }
        var sw = Stopwatch.StartNew();
        bool previewed = false;
        try { Pump(() => canvas.ShapePreview is not null || sw.Elapsed.TotalSeconds > hold, hold + 5); previewed = canvas.ShapePreview is not null; }
        catch (TimeoutException) { }
        double held = sw.Elapsed.TotalSeconds;
        if (esc)
        {
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Pump(() => true);
        }
        window.MouseUp(InWindow(canvas, points[^1], window), MouseButton.Left, RawInputModifiers.None);
        Pump(() => true);
        return (previewed, held);
    }

    /// <summary>T142: the screen. The toolbar has 長按圖形校準 (checked), the shape mode (test_notes' seven), 文字框 ＋,
    /// 圖片 ＋ and 頁面打字; a mouse stroke held still for 650 ms shows the blue preview and becomes the shape when let go
    /// (the ghost shows, test_notes' message); moving on before 650 ms shows nothing; Esc keeps the stroke freehand;
    /// the highlighter never calibrates; a precision handle drags with the mouse; 文字框 ＋ edits the new box at once,
    /// the pen clicks into a box, 統一框選 double-clicks into one; 頁面打字 types into the page; a picture is added from
    /// a file and a broken one is refused; saved. English has no Chinese left, and at 1024 wide the new controls are
    /// inside the window; the `shape-edit` scenario (a page of 2,000 strokes) stays under the 1.5 s pause gate.</summary>
    private static void T142InkContentScreen()
    {
        var (window, vm, _, view, ink) = OpenInk46("ink142", ShellText.Zh, 1280, root => { InkNote46(root, "Ink 142"); return "Ink 142"; });
        try
        {
            var canvas = Named<InkPageCanvas>(view, InkNames.Canvas);
            var session = ink.Session!;
            var calibrate = Named<CheckBox>(view, InkNames.Calibrate);
            var mode = Named<ComboBox>(view, InkNames.ShapeMode);
            True(calibrate.IsChecked == true && ink.Calibrate, "長按圖形校準 is checked by default (test_notes)");
            True(mode.ItemCount == 7 && ink.ShapeModeNames.SequenceEqual(["自動", "直線", "矩形", "橢圓", "三角形", "菱形", "箭頭"]) && mode.SelectedIndex == 0,
                "the shape mode lists test_notes' seven, 自動 first: " + string.Join(",", ink.ShapeModeNames));
            foreach (string name in new[] { InkNames.AddText, InkNames.AddPicture, InkNames.Type })
                True(Named<Control>(view, name).IsEffectivelyVisible, name + " shows");

            // held stroke → shape
            int before = session.Ink(0).Count();
            var (previewed, held) = HeldStroke46(window, canvas, ink, Trace46("rectangle", 120, 250, 220, 140));
            True(previewed && held >= InkEditorViewModel.HoldMilliseconds / 1000.0 - .1, $"held still: the preview showed after {held:0.00}s (message: {ink.Message}; ink {session.Ink(0).Count()} last {session.Ink(0).Last().GeometryKind})");
            var shape = session.Ink(0).Last();
            True(session.Ink(0).Count() == before + 1 && shape.GeometryKind == "rectangle" && shape.OriginalSamples is { Count: > 2 } && shape.Samples.Count == 5,
                "let go: the stroke became a rectangle (" + shape.GeometryKind + ", " + shape.Samples.Count + " points)");
            True(canvas.Ghost is { Count: > 2 } && ink.Message == Text46(ink, "ink.shape.done").Replace("{0}", "矩形"), "the ghost shows and test_notes' message: " + ink.Message);
            Pump(() => canvas.Ghost is null, 5);
            True(canvas.Ghost is null, "the ghost goes after 1.7 s");

            // not held: stays freehand
            var points = Trace46("ellipse", 420, 300, 160, 100).Select(p => new Point(p.X * ink.Zoom, p.Y * ink.Zoom)).ToList();
            Stroke(window, canvas, points);
            True(session.Ink(0).Last().GeometryKind == "", "a stroke let go at once stays freehand");

            // Esc while previewing
            var esc = HeldStroke46(window, canvas, ink, Trace46("triangle", 420, 520, 160, 120), esc: true);
            True(esc.Previewed && session.Ink(0).Last().GeometryKind == "" && ink.Message == Text46(ink, "ink.shape.cancelled"), "Esc: the stroke stays freehand, test_notes' message: " + ink.Message);

            // a jitter under 6 units does not restart the hold; moving on clears the preview
            var jitter = Trace46("diamond", 150, 520, 160, 140);
            var last = jitter[^1];
            jitter.Add(new InkSample { X = last.X + 3, Y = last.Y + 2, Pressure = .5 });
            var jit = HeldStroke46(window, canvas, ink, jitter);
            True(jit.Previewed && session.Ink(0).Last().GeometryKind == "diamond", "a 3-unit jitter does not restart the hold (diamond)");

            // highlighter: never
            ink.StyleCommand.Execute("highlighter");
            True(!ink.CanCalibrate, "the highlighter never calibrates");
            var hl = HeldStroke46(window, canvas, ink, Trace46("rectangle", 610, 110, 150, 100), hold: .9);
            True(!hl.Previewed && session.Ink(0).Last().GeometryKind == "" && session.Ink(0).Last().PenStyle == "highlighter", $"a held highlighter stroke stays a highlighter stroke (previewed {hl.Previewed}, last {session.Ink(0).Last().GeometryKind}/{session.Ink(0).Last().PenStyle}, style {ink.Style}, message {ink.Message})");
            ink.StyleCommand.Execute("ballpoint");
            calibrate.IsChecked = false;
            Pump(() => true);
            var off = HeldStroke46(window, canvas, ink, Trace46("rectangle", 610, 420, 150, 80), hold: .9);
            True(!ink.Calibrate && !off.Previewed && session.Ink(0).Last().GeometryKind == "", "長按圖形校準 off: no preview");
            calibrate.IsChecked = true;
            Pump(() => true);

            // a precision handle with the mouse
            Click46(window, view, InkNames.Select);
            ink.SelectIn(new PageRect(shape.X + shape.Width / 2 - 3, shape.Y - 1, 6, 6));
            True(ink.SelectedShape?.Id == shape.Id, $"the rectangle is selected alone ({ink.Selection.Count}: {string.Join(",", ink.Selection.Select(id => session.Elements(0).First(e => e.Id == id).GetType().Name))}; shape box {shape.X:0},{shape.Y:0} {shape.Width:0}x{shape.Height:0}; select {ink.IsSelect})");
            var se = InkEditSession.Controls(shape).Single(c => c.Key == "SE");
            Drag46(window, canvas, ink, se.X, se.Y, se.X + 40, se.Y + 30, 6);
            var dragged = (InkElement)session.Elements(0).Single(e => e.Id == shape.Id);
            True(Near46(dragged.Samples[2].X, se.X + 40, 1e-6) && Near46(dragged.Samples[2].Y, se.Y + 30, 1e-6), $"dragging the corner handle moved the corner ({dragged.Samples[2].X:0.##}, {dragged.Samples[2].Y:0.##})");
            Click46(window, view, InkNames.Undo);
            True(Json46(((InkElement)session.Elements(0).Single(e => e.Id == shape.Id)).Samples) == Json46(shape.Samples), "one undo puts the corner back");

            // text boxes
            Click46(window, view, InkNames.AddText);
            var box = session.Elements(0).OfType<TextElement>().Last();
            True(box is { Text: "輸入文字…", X: 80, Y: 100, Width: 280, Height: 135 } && ink.EditingText == box.Id && ink.IsPen, "文字框 ＋ adds test_notes' box, edited at once, with the pen tool");
            Pump(() => canvas.TextEditor.IsFocused, 5);
            True(canvas.TextEditor.IsEffectivelyVisible && canvas.TextEditor.SelectedText == "輸入文字…", "the editor shows on the box with its text selected");
            canvas.TextEditor.Text = "會議重點";
            Pump(() => true);
            True(((TextElement)session.Elements(0).Single(e => e.Id == box.Id)).Text == "會議重點", "typing changes the box");
            Click46(window, view, InkNames.Undo);
            True(((TextElement)session.Elements(0).Single(e => e.Id == box.Id)).Text == "輸入文字…" && ink.EditingText is null, "undo takes the typing back (one step) and ends the editing");
            var clickAt = InWindow(canvas, new Point((box.X + 100) * ink.Zoom, (box.Y + 70) * ink.Zoom), window);
            window.MouseDown(clickAt, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(clickAt, MouseButton.Left, RawInputModifiers.None);
            Pump(() => true);
            True(ink.EditingText == box.Id, "the pen clicks into a text box (test_notes' boxes lie over the ink)");
            canvas.TextEditor.Text = "第二次";
            Pump(() => true);
            canvas.TextEditor.Text = new string('長', InkEditSession.MaxTextBoxChars + 1);
            Pump(() => true);
            True(canvas.TextEditor.Text == "第二次" && ((TextElement)session.Elements(0).Single(e => e.Id == box.Id)).Text == "第二次" && ink.Message == Text46(ink, "ink.text.too_long"),
                "over 1,000,000 characters: refused, and the editor shows the box's text again: " + ink.Message);
            Click46(window, view, InkNames.Select);
            True(ink.EditingText is null && ((TextElement)session.Elements(0).Single(e => e.Id == box.Id)).Text == "第二次", "another tool ends the editing; the text stays");
            window.MouseDown(clickAt, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(clickAt, MouseButton.Left, RawInputModifiers.None);
            window.MouseDown(clickAt, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(clickAt, MouseButton.Left, RawInputModifiers.None);
            Pump(() => true);
            True(ink.EditingText == box.Id, "統一框選: a double-click edits the box");
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Pump(() => true);
            True(ink.EditingText is null, "Esc ends the editing");

            // 頁面打字
            Click46(window, view, InkNames.Type);
            True(ink.IsTyping && canvas.FlowEditor.IsEffectivelyVisible && ink.HelpText == Text46(ink, "ink.help.type"), "頁面打字 shows the page editor and test_notes' help line");
            canvas.FlowEditor.Text = "第一行\n第二行";
            Pump(() => true);
            True(session.Page(0).FlowText == "第一行\n第二行", "typed onto the page");
            Pump(() => !session.CanRedo && session.CanUndo, 3);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Pump(() => true);
            True(!ink.IsTyping && ink.IsPen && !canvas.FlowEditor.IsVisible, "Esc leaves page typing for the pen");
            Click46(window, view, InkNames.Undo);
            True(session.Page(0).FlowText is null, "the typing is one undo step");
            Click46(window, view, InkNames.Redo);

            // pictures
            string dir = NewDir("ink142-pictures");
            string good = Path.Combine(dir, "photo.jpg"), broken = Path.Combine(dir, "broken.png");
            File.WriteAllBytes(good, Picture46(320, 200, jpeg: true));
            File.WriteAllBytes(broken, "\u0089PNG not really"u8.ToArray());
            var add = ink.AddPictureFile(good);
            Pump(() => add.IsCompleted, 10);
            var pic = session.Elements(0).OfType<ImageElement>().Last();
            True(add.Result && pic is { X: 80, Y: 150, Width: 440, MediaType: "image/jpeg" } && Near46(pic.Height, 440.0 * 750 / 1200) && ink.Picture(pic.AssetId) is not null,
                "a picture from a file: test_notes' place and size (320×200 decodes to 1200×750): " + Json46(pic));
            string huge = Path.Combine(dir, "huge.png");
            File.WriteAllBytes(huge, BlankPng46(8000, 6000));
            using (var me = Process.GetCurrentProcess())
            {
                me.Refresh();
                long peakBefore = me.PeakWorkingSet64;
                var sw = Stopwatch.StartNew();
                var addHuge = ink.AddPictureFile(huge);
                Pump(() => addHuge.IsCompleted, 60);
                sw.Stop();
                me.Refresh();
                var hp = session.Elements(0).OfType<ImageElement>().Last();
                True(addHuge.Result && Near46(hp.Height, 440.0 * 900 / 1200) && ink.Picture(hp.AssetId) is { PixelSize.Width: > 0 and <= 880 },
                    $"an 8000×6000 picture (48,000,000 pixels) is added (decodes to 1200×900) and drawn ({sw.Elapsed.TotalSeconds:0.0} s, peak memory +{(me.PeakWorkingSet64 - peakBefore) / 1048576} MB, reported only; result {addHuge.Result}, message {ink.Message})");
                Click46(window, view, InkNames.Undo);
            }
            var bad = ink.AddPictureFile(broken);
            Pump(() => bad.IsCompleted, 10);
            True(!bad.Result && ink.Message == Text46(ink, "ink.picture.failed").Replace("{0}", Text46(ink, "ink.picture.format")), "a broken picture is refused: " + ink.Message);

            string path = ink.Entry.Path;
            Click46(window, view, InkNames.Save);
            Pump(() => !ink.IsSaving && !ink.HasUnsaved, 10);
            var back = NoteArchive.Load(path);
            DocumentValidator.Validate(back.Document);
            True(back.Document.Pages[0].FlowText == "第一行\n第二行" && back.Assets.ContainsKey(pic.AssetId) && ink.Message.StartsWith("已儲存", StringComparison.Ordinal), "saved: " + ink.Message);
        }
        finally { Close(window, vm); }

        var (w2, vm2, _, view2, ink2) = OpenInk46("ink142-en", ShellText.En, 1024);
        try
        {
            var leftovers = new List<string>();
            NoChinese(view2, "ink editor", leftovers);
            True(leftovers.Count == 0, "English: " + string.Join("; ", leftovers.Take(5)));
            True(ink2.ShapeModeNames.All(n => !n.Any(ch => ch >= 0x4E00 && ch <= 0x9FFF)), "shape modes in English: " + string.Join(", ", ink2.ShapeModeNames));
            Click46(w2, view2, InkNames.Type);
            True(ink2.HelpText.All(ch => ch < 0x4E00 || ch > 0x9FFF), "page typing help in English: " + ink2.HelpText);
            foreach (string name in new[] { InkNames.Calibrate, InkNames.ShapeMode, InkNames.AddText, InkNames.AddPicture, InkNames.Type })
            {
                var c = Named<Control>(view2, name);
                var r = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), w2);
                True(c.IsEffectivelyVisible && r is { } p && p.X <= 1024.5 && p.Y <= w2.Height + .5, $"1024 wide: {name} inside the window ({r})");
            }
        }
        finally { Close(w2, vm2); }

        ShapeEditPauses46();
    }

    /// <summary>Spec scenario `shape-edit`: a page with 2,000 strokes and a calibrated rectangle; select the rectangle,
    /// drag its corner handle, hold a new stroke into a shape, save. The longest UI-thread pause stays under 1.5 s.</summary>
    private static void ShapeEditPauses46()
    {
        var crowd = new List<NoteElement>();
        for (int i = 0; i < 2000; i++)
        {
            double x = 140 + (i % 40) * 12, y = 200 + (i / 40) * 12;
            crowd.Add(Line46(x, y, x + 9, y + 6, (i % 4) switch { 0 => "ballpoint", 1 => "fountain", 2 => "highlighter", _ => "pencil" }, 20));
        }
        var trace = Trace46("rectangle", 620, 40, 150, 110);
        var fit = GeometryRecognition.TryFit(trace, "rectangle")!;
        var b = InkOutline.Bounds(fit.Samples, "ballpoint", 2.8, shape: true);
        var rect = new InkElement { X = b.X, Y = b.Y, Width = b.Width, Height = b.Height, Samples = fit.Samples, GeometryKind = "rectangle", OriginalSamples = trace, Thickness = 2.8, Color = "#1976D2" };
        crowd.Add(rect);
        var (window, vm, _, view, ink) = OpenInk46("ink142-pause", ShellText.Zh, 1280, root =>
        {
            NoteArchive.Save(new NoteDocument { Title = "Shapes", Pages = [new NotePage { Name = "1", Layers = [new NoteLayer { Elements = crowd }] }] },
                Path.Combine(root, "Shapes.tnote"));
            return "Shapes";
        });
        double drag = 0, shape = 0, save = 0;
        try
        {
            var canvas = Named<InkPageCanvas>(view, InkNames.Canvas);
            var session = ink.Session!;
            Click46(window, view, InkNames.Select);
            ink.SelectIn(new PageRect(b.X + b.Width / 2 - 3, b.Y - 1, 6, 6));
            True(ink.SelectedShape is not null, "the rectangle is selected");
            var se = InkEditSession.Controls(ink.SelectedShape!).Single(c => c.Key == "SE");
            drag = TimedStroke46(window, canvas, Page46(canvas, ink, se.X, se.Y, se.X + 15, se.Y + 20, 30));
            var moved = (InkElement)session.Elements(0).Single(e => e.Id == rect.Id);
            True(Near46(moved.Samples[2].X, se.X + 15, 1e-6) && Near46(moved.Samples[2].Y, se.Y + 20, 1e-6), "the corner handle moved the corner on the crowded page");
            Click46(window, view, InkNames.ErasePoint);
            ink.Tool = "pen";
            double keep = _maxUiSlice;
            _maxUiSlice = 0;
            var held = HeldStroke46(window, canvas, ink, Trace46("ellipse", 20, 40, 110, 100));
            shape = _maxUiSlice;
            True(held.Previewed && session.Ink(0).Last().GeometryKind == "ellipse", "a held ellipse on the crowded page");
            _maxUiSlice = 0;
            Click46(window, view, InkNames.Save);
            Pump(() => !ink.IsSaving && !ink.HasUnsaved, 60);
            save = _maxUiSlice;
            _maxUiSlice = Math.Max(keep, Math.Max(shape, save));
            True(ink.Message.StartsWith("已儲存", StringComparison.Ordinal), "saved: " + ink.Message);
        }
        finally { Close(window, vm); }
        Measurements["shape_edit_max_pause_drag_s"] = Math.Round(drag, 3);
        Measurements["shape_edit_max_pause_hold_s"] = Math.Round(shape, 3);
        Measurements["shape_edit_max_pause_save_s"] = Math.Round(save, 3);
        Console.WriteLine($"  shape-edit: longest pause handle drag {drag:0.000}s, held shape {shape:0.000}s, save {save:0.000}s");
        double worst = new[] { drag, shape, save }.Max();
        True(worst < 1.5, $"shape-edit longest UI pause {worst:0.000}s < 1.5s");
    }
}
