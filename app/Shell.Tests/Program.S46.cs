using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Ink;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.6a T130-T132, T134: the handwriting editor (spec `_handoff/S4_6_NOTES_INK_SPEC_zh_TW.md`). The stored
/// values follow test_notes (ExportInk, EraseAlongPath, RequireSupported); the comparison side is test_notes' own
/// code, vendored byte for byte in Notes.Core (hash-checked by the vendor-hashes test).</summary>
internal static partial class Program
{
    private const string Png46 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    private static InkElement Line46(double x0, double y0, double x1, double y1, string style = "ballpoint", int steps = 20)
    {
        var samples = Enumerable.Range(0, steps + 1)
            .Select(i => new InkSample { X = x0 + (x1 - x0) * i / steps, Y = y0 + (y1 - y0) * i / steps, Pressure = .5 }).ToList();
        var box = InkOutline.Bounds(samples, style, 2.8);
        return new InkElement { X = box.X, Y = box.Y, Width = box.Width, Height = box.Height, Samples = samples, Thickness = 2.8, PenStyle = style, Color = "#1976D2" };
    }

    /// <summary>A two-page note: page 1 has a text box, an image and one stroke; page 2 a stroke.</summary>
    private static string InkNote46(string dir, string title, Action<NoteDocument>? change = null)
    {
        byte[] png = Convert.FromBase64String(Png46);
        string asset = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png)).ToLowerInvariant();
        var doc = new NoteDocument
        {
            Title = title,
            Pages =
            [
                new NotePage { Name = "1", Layers = [new NoteLayer { Elements =
                [
                    new TextElement { X = 400, Y = 600, Width = 200, Height = 40, Text = "keep me" },
                    new ImageElement { X = 400, Y = 700, Width = 50, Height = 50, AssetId = asset },
                    Line46(100, 100, 300, 100),
                ] }] },
                new NotePage { Name = "2", Layers = [new NoteLayer { Elements = [Line46(100, 500, 300, 500)] }] },
            ],
        };
        change?.Invoke(doc);
        string path = Path.Combine(dir, title + ".tnote");
        NoteArchive.Save(doc, path, change is null || doc.Pages.SelectMany(p => p.Layers).SelectMany(l => l.Elements).OfType<ImageElement>().Any()
            ? new Dictionary<string, byte[]> { [asset] = png } : null);
        return path;
    }

    private static NoteIndexEntry Entry46(string path)
    {
        var entry = NotesIndexer.Refresh([Path.GetDirectoryName(path)!], null).Entries
            .Single(e => string.Equals(e.Path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
        True(entry.IsVerifiedNote, "the index verified " + Path.GetFileName(path));
        return entry;
    }

    private static StrokeInput Stroke46(double x0, double y0, double x1, double y1, string style = "ballpoint", string color = "#1976d2",
        double thickness = 2.8, double opacity = 1, int ms = 300) =>
        new(Line46(x0, y0, x1, y1, style).Samples, style, color, thickness, opacity, DateTimeOffset.UtcNow, ms);

    private static string Sha46(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));

    private static string Json46(object o) => JsonSerializer.Serialize(o);

    /// <summary>T130: a new stroke is stored as test_notes' ExportInk stores it (box = drawn bounds, upper-case RGB,
    /// opacity in 1/255 steps and at least 0.05, replay timing 1-600000 ms); saving writes only ink (text, image,
    /// the other page, assets and ZIP entries stay), the file passes test_notes' own loader and validator, a restore
    /// point holds the old file; an unchanged save writes nothing; notes test_notes could not edit are not opened.</summary>
    private static void T130InkFormat()
    {
        string dir = NewDir("ink130");
        string path = InkNote46(dir, "Ink note");
        var entry = Entry46(path);
        string before = Sha46(path);
        var original = NoteArchive.Load(path);
        var session = InkEditSession.Open(entry, out string? why) ?? throw new InvalidOperationException("not opened: " + why);
        True(session.PageCount == 2 && session.Ink(0).Count() == 1 && session.Elements(0).Count == 3, "the session holds the pages as read");
        True(!session.IsDirty && session.Edits() is null && !session.HasChanges, "nothing changed yet");

        var a = session.AddStroke(0, Stroke46(120, 200, 320, 260, "fountain", "#1976d2", 3.4, 1, 0)) ?? throw new InvalidOperationException("stroke refused");
        var box = InkOutline.Bounds(a.Samples, "fountain", 3.4);
        True(a.X == box.X && a.Y == box.Y && a.Width == box.Width && a.Height == box.Height, "the box is the drawn bounds");
        True(a.Color == "#1976D2" && a.PenStyle == "fountain" && a.Thickness == 3.4 && a.Opacity == 1, $"colour, style, width, opacity stored ({a.Color} {a.PenStyle} {a.Thickness} {a.Opacity})");
        True(a.Replay is { DurationMilliseconds: 1 }, "a 0 ms stroke is stored as 1 ms (test_notes' range 1-600000)");
        var h = session.AddStroke(0, Stroke46(120, 300, 320, 300, "highlighter", "#FBC02D", 14, .5, 900000))!;
        True(Math.Abs(h.Opacity - 128 / 255.0) < 1e-12 && h.Replay!.DurationMilliseconds == 600000, $"highlighter opacity in 1/255 steps ({h.Opacity}), long stroke capped");
        var faint = session.AddStroke(1, Stroke46(100, 700, 200, 700, "pencil", "#607D8B", 1.8, .01))!;
        True(faint.Opacity == .05, "opacity at least 0.05");
        var edit = session.Edits() ?? throw new InvalidOperationException("no edit");
        True(session.IsDirty && edit.Pages.Count == 2 && edit.Pages.Select((pg, i) => !ReferenceEquals(pg, original.Document.Pages[i])).All(x => x),
            "two pages edited");
        session.AddStroke(0, Stroke46(500, 900, 600, 900));
        True(edit.Pages[0].Layers[0].Elements.Count == 5 && session.Elements(0).Count == 6,
            "an edit taken earlier does not change when the page is edited again (a background save never reads the lists being edited)");
        session.Undo();

        var store = new RestorePointStore(NewDir("ink130-restore"));
        var result = session.Save(store);
        True(result.Completed && result.Items.Single().Status == "WRITTEN", "saved: " + Json46(result.Items));
        var point = result.Point ?? throw new InvalidOperationException("no restore point");
        True(Sha46(Path.Combine(point.Directory, point.Manifest.Items[0].Copy)) == before, "the restore point holds the file as it was");
        True(point.Manifest.Items[0].Status == "WRITTEN" && File.Exists(path + ".bak"), "restore point says WRITTEN; test_notes' .bak kept");

        var back = NoteArchive.Load(path);   // test_notes' own loader validates the document and the assets
        DocumentValidator.Validate(back.Document);
        True(back.Document.Pages[0].Layers[0].Elements.OfType<InkElement>().Count() == 3 && back.Document.Pages[1].Layers[0].Elements.OfType<InkElement>().Count() == 2, "the strokes are in the file");
        True(Json46(back.Document.Pages[0].Layers[0].Elements.Where(e => e is not InkElement).ToList()) ==
             Json46(original.Document.Pages[0].Layers[0].Elements.Where(e => e is not InkElement).ToList()), "text and image unchanged");
        var saved = back.Document.Pages[0].Layers[0].Elements.OfType<InkElement>().Single(i => i.Id == a.Id);
        True(Json46(saved) == Json46(a), "the stroke reads back as stored");
        True(back.Assets.Count == 1 && back.Assets.Values.Single().AsSpan().SequenceEqual(original.Assets.Values.Single()), "assets unchanged");
        True(back.Document.Title == "Ink note" && back.Document.Id == original.Document.Id, "title and id unchanged");

        var again = session.Reopen(out why) ?? throw new InvalidOperationException("reopen: " + why);
        True(!again.IsDirty && again.Edits() is null && again.Ink(0).Count() == 3, "reopened from the saved file");
        string now = Sha46(path);
        var none = again.Save(store);
        True(none.Items.Count == 0 && Sha46(path) == now, "an unchanged save writes nothing");
        again.AddStroke(0, Stroke46(10, 10, 20, 20));
        again.Undo();
        True(again.IsDirty && again.Edits() is null && !again.HasChanges, "undone back: still marked changed (as test_notes) but no page differs");

        foreach (var (name, change, key) in new (string, Action<NoteDocument>, string)[]
        {
            ("two layers", d => d.Pages[0].Layers.Add(new NoteLayer { Name = "second" }), "ink.unsupported.layers"),
            ("locked", d => d.Pages[1].Layers[0].IsLocked = true, "ink.unsupported.layers"),
            ("hidden", d => d.Pages[1].Layers[0].IsVisible = false, "ink.unsupported.layers"),
            ("shape", d => d.Pages[1].Layers[0].Elements.Add(new ShapeElement()), "ink.unsupported.elements"),
        })
        {
            string p = InkNote46(dir, "Unsupported " + name, change);
            string sha = Sha46(p);
            var s = InkEditSession.Open(Entry46(p), out string? reason);
            True(s is null && reason == key, $"{name}: not opened ({reason})");
            True(Sha46(p) == sha, name + ": file untouched");
        }
    }

    /// <summary>T131: 整筆擦除 removes every stroke the eraser touches, a whole drag is one undo step and a drag that
    /// touches nothing leaves none; 局部擦除 gives exactly test_notes' EraseAlongPath pieces and is one undo step;
    /// a path test_notes refuses leaves the page as it was; undo and redo restore the same elements.</summary>
    private static void T131InkErase()
    {
        string dir = NewDir("ink131");
        string path = InkNote46(dir, "Erase", d => d.Pages[0].Layers[0].Elements =
            [Line46(100, 100, 300, 100), Line46(100, 200, 300, 200), Line46(100, 300, 300, 300), new TextElement { X = 100, Y = 400, Text = "t" }]);
        var session = InkEditSession.Open(Entry46(path), out string? why) ?? throw new InvalidOperationException(why);
        var ids = session.Ink(0).Select(i => i.Id).ToList();

        session.BeginGesture(0);
        True(session.EraseWholeAt(0, 600, 600, 12) == 0, "nothing under the eraser");
        session.EndGesture();
        True(!session.CanUndo && !session.IsDirty, "an empty drag leaves no undo step");

        session.BeginGesture(0);
        True(session.EraseWholeAt(0, 200, 103, 12) == 1, "first stroke hit (3 units off the line, eraser 12)");
        True(session.EraseWholeAt(0, 150, 199, 12) == 1, "second stroke hit in the same drag");
        True(session.EraseWholeAt(0, 200, 330, 12) == 0, "30 units away is not hit");
        session.EndGesture();
        True(session.Ink(0).Select(i => i.Id).SequenceEqual([ids[2]]) && session.Elements(0).OfType<TextElement>().Count() == 1, "two strokes gone, text stays");
        True(session.Undo() == 0 && session.Ink(0).Select(i => i.Id).SequenceEqual(ids), "one undo brings both back, in order");
        True(!session.CanUndo && session.CanRedo, "it was one step");
        True(session.Redo() == 0 && session.Ink(0).Count() == 1, "redo erases both again");
        session.Undo();

        var target = session.Ink(0).Single(i => i.Id == ids[2]);
        var cut = Enumerable.Range(0, 11).Select(i => new InkSample { X = 200, Y = 280 + i * 4, Pressure = .5 }).ToList();
        var expected = InkEditingOperations.EraseAlongPath(target, cut, 12);
        True(session.ErasePartial(0, cut, 12) is null, "partial erase worked");
        var pieces = session.Ink(0).Where(i => !ids.Take(2).Contains(i.Id)).ToList();
        True(expected.Count == 2 && pieces.Count == 2, $"the stroke is split in two ({expected.Count} / {pieces.Count})");
        for (int i = 0; i < 2; i++)
            True(Json46(pieces[i].Samples) == Json46(expected[i].Samples) && pieces[i].Width == expected[i].Width && pieces[i].Color == expected[i].Color,
                $"piece {i + 1} matches test_notes' EraseAlongPath");
        True(session.Undo() == 0 && session.Ink(0).Select(i => i.Id).SequenceEqual(ids), "undo restores the uncut stroke");

        var tooLong = Enumerable.Range(0, 501).Select(i => new InkSample { X = 100 + i * .4, Y = 300, Pressure = .5 }).ToList();
        string list = Json46(session.Elements(0));
        True(session.ErasePartial(0, tooLong, 12) == "ink.erase.failed", "a path of 501 points is refused, as test_notes refuses it");
        True(Json46(session.Elements(0)) == list, "the page is as it was");
        True(session.ErasePartial(0, [new InkSample { X = 700, Y = 900 }], 12) is null && Json46(session.Elements(0)) == list, "touching nothing changes nothing");
        True(session.ErasePartial(0, cut, 400) is null && session.Ink(0).Count() == 4, "the eraser size is held to 5-50 as the slider is");
    }

    /// <summary>T132: changed elsewhere while editing: the file is not touched and the handwriting is kept as a
    /// conflict copy; in use: refused, untouched; an edit that would touch what the editor never changes (S4.6b,
    /// D209: page size, tags (S4.6b2: flowing text is allowed, D215 A), layers, other element kinds, new assets, anchors) is refused before writing;
    /// the restore point records what happened.</summary>
    private static void T132InkSaveProtection()
    {
        string dir = NewDir("ink132");
        string path = InkNote46(dir, "Guarded");
        var store = new RestorePointStore(NewDir("ink132-restore"));

        var session = InkEditSession.Open(Entry46(path), out string? why) ?? throw new InvalidOperationException(why);
        var stroke = session.AddStroke(0, Stroke46(100, 800, 300, 820))!;
        var other = NoteArchive.Load(path);
        other.Document.Title = "Changed in test_notes";
        NoteArchive.Save(other.Document, path, other.Assets);
        string theirs = Sha46(path);
        var result = session.Save(store);
        var item = result.Items.Single();
        True(item.Status == "SAVED_AS_CONFLICT_COPY" && item.ConflictCopyPath is { } c && File.Exists(c), "conflict copy: " + Json46(item));
        True(Sha46(path) == theirs && result.Point is null, "the other program's version is untouched, no restore point");
        var copy = NoteArchive.Load(item.ConflictCopyPath!);
        True(copy.Document.Pages[0].Layers[0].Elements.OfType<InkElement>().Any(i => i.Id == stroke.Id) && copy.Document.Title == "Guarded（衝突副本）",
            "the copy is the note as the editor read it, with the new stroke");

        string path2 = InkNote46(dir, "Busy");
        var busy = InkEditSession.Open(Entry46(path2), out why) ?? throw new InvalidOperationException(why);
        busy.AddStroke(0, Stroke46(100, 800, 300, 820));
        string sha2 = Sha46(path2);
        using (new FileStream(path2, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var refused = busy.Save(store);
            True(refused.Refused.Count > 0 && refused.Point is null && refused.Items.Count == 0, "open elsewhere: refused (" + string.Join(" / ", refused.Refused) + ")");
        }
        True(Sha46(path2) == sha2 && !Directory.EnumerateFiles(dir, "Busy*").Any(f => f.Contains("衝突") || f.Contains("conflict", StringComparison.OrdinalIgnoreCase)), "untouched, no copy");

        string path3 = InkNote46(dir, "Structure");
        var entry3 = Entry46(path3);
        var s3 = InkEditSession.Open(entry3, out why) ?? throw new InvalidOperationException(why);
        string sha3 = Sha46(path3);
        // S4.6b (D209 A): moving or deleting a text box is now allowed (T137); what the editor never changes is refused
        foreach (var (what, change, code) in new (string, Action<List<NotePage>>, string)[]
        {
            // S4.6b2 (D215 A): the page's flowing text may now change (T140); its tags still may not
            ("the page's tags", pg => pg[0].Tags = ["typed elsewhere"], "EDIT_TOUCHED_STRUCTURE"),
            ("the page size", pg => pg[1].Width = 500, "EDIT_TOUCHED_STRUCTURE"),
            ("the layer's name", pg => pg[0].Layers[0].Name = "other", "EDIT_TOUCHED_STRUCTURE"),
            ("a second layer", pg => pg[0].Layers.Add(new NoteLayer()), "EDIT_TOUCHED_STRUCTURE"),
            ("a shape element", pg => pg[1].Layers[0].Elements.Add(new ShapeElement()), "EDIT_TOUCHED_STRUCTURE"),
            ("a picture not in the note", pg => pg[1].Layers[0].Elements.Add(new ImageElement { AssetId = new string('a', 64), Width = 10, Height = 10 }), "EDIT_NEW_ASSET"),
            ("no page left", pg => pg.Clear(), "EDIT_TOUCHED_STRUCTURE"),
        })
        {
            var pages = s3.Document.Pages.Select(pg => JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(pg))!).ToList();
            change(pages);
            var r = NotePageWriter.Save(store, entry3, s3.Snapshot, new NotePagesEdit(pages, null));
            True(r.Items.Single() is { Status: "FAILED", Error: { } err } && err.Contains(code), what + " is refused: " + Json46(r.Items));
            True(Sha46(path3) == sha3 && r.Point!.Manifest.Items[0].Status == "FAILED" && r.Point.Manifest.Items[0].NewSha256 is null, what + ": file untouched; the restore point says FAILED");
        }
        var titled = s3.Document.Pages.Select(pg => JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(pg))!).ToList();
        var anchors = new List<TextAudioAnchor> { new() { PageId = titled[0].Id } };
        var ra = NotePageWriter.Save(store, entry3, s3.Snapshot, new NotePagesEdit(titled, anchors));
        True(ra.Items.Single() is { Status: "FAILED", Error: { } errA } && errA.Contains("EDIT_ANCHORS") && Sha46(path3) == sha3, "adding an audio anchor is refused: " + Json46(ra.Items));
    }

    /// <summary>S4.6e: the notes environment of the last <see cref="OpenInk46"/> (its isolated test_notes folders).</summary>
    private static DuplexScanPDF.Notes.UI.NotesEnvironment? _env46;

    private static (Window Window, ShellViewModel Vm, NoteDetailViewModel Detail, InkEditorView View, InkEditorViewModel Ink) OpenInk46(string tag, string language, double width = 1280,
        Func<string, string>? note = null, DuplexScanPDF.Notes.Engine.IPdfEngine? engine = null)
    {
        string root = NewDir(tag);
        SaveNote(root, "Note 1", "Body 1");
        SaveNote(root, "Note 2", "Body 2");
        string title = note?.Invoke(root) ?? "Note 1";
        int count = note is null ? 2 : 3;
        string shell = NewDir(tag + "-shell");
        new ShellSettings { DataDirectory = shell }.SaveLanguageChoice(language);
        var env = NotesEnv([root], out _);
        _env46 = env;
        // S4.6c: a real engine for PDF pages (the host disposes it with the window)
        if (engine is not null)
            env = new DuplexScanPDF.Notes.UI.NotesEnvironment
            {
                DataDirectory = env.DataDirectory, Engine = DuplexScanPDF.Notes.UI.EngineHost.FromEngine(engine), Recordings = env.Recordings,
                LegacyRootsFile = null, DefaultRoot = env.DefaultRoot, AudioDirectory = env.AudioDirectory, LegacyReviewPath = env.LegacyReviewPath,
                LegacySessionRoots = env.LegacySessionRoots, Audio = env.Audio,
            };
        _env46 = env;
        var (window, vm, view) = Open(Services(env, shell));
        window.Width = width;
        vm.Prefs.Animations = ShellSettings.AnimationsOff;
        vm.Navigate("notes");
        var notes = vm.Notes!;
        Pump(() => !notes.IsLoading && notes.Entries.Count == count, 10);
        notes.OpenCardCommand.Execute(notes.VisibleCards.First(c => c.Title == title));
        Pump(() => notes.Detail is { Loading: false }, 10);
        var detail = notes.Detail!;
        Pump(() => true);
        var detailView = window.GetVisualDescendants().OfType<NoteDetailView>().First();
        Click46(window, detailView, NotesNames.EditInk);
        try { Pump(() => detail.InkEditor is { IsReady: true } || detail.InkEditor is { HasProblem: true }, 10); }
        catch (TimeoutException) { throw new InvalidOperationException($"editor: {detail.InkEditor is not null} loading={detail.InkEditor?.Loading} canEdit={detail.CanEdit} problem={detail.InkEditor?.Problem}"); }
        var ink = detail.InkEditor ?? throw new InvalidOperationException("the handwriting editor did not open");
        True(ink.IsReady, "editor ready: " + ink.Problem);
        Pump(() => window.GetVisualDescendants().OfType<InkEditorView>().Any(), 5);
        var inkView = window.GetVisualDescendants().OfType<InkEditorView>().First();
        Pump(() => inkView.GetVisualDescendants().OfType<InkPageCanvas>().Any(c => c.Bounds.Width > 0), 5);
        return (window, vm, detail, inkView, ink);
    }

    /// <summary>Canvas points of a line in page units.</summary>
    private static List<Point> Page46(InkPageCanvas canvas, InkEditorViewModel ink, double x0, double y0, double x1, double y1, int steps = 16) =>
        Enumerable.Range(0, steps + 1).Select(i => new Point((x0 + (x1 - x0) * i / steps) * ink.Zoom, (y0 + (y1 - y0) * i / steps) * ink.Zoom)).ToList();

    /// <summary>T134: 編輯手寫 on the note page opens the editor in place; mouse strokes become ink with the chosen
    /// style and colour (pressure 0.5 as WPF's mouse); the stroke eraser, the partial eraser, undo and redo work from
    /// the toolbar; 完成 with unsaved ink asks first (取消 stays), 儲存 writes the file and the note page shows it;
    /// English has no Chinese left; at 1024 wide every control is inside the window.</summary>
    private static void T134InkScreen()
    {
        var (window, vm, detail, view, ink) = OpenInk46("ink134", ShellText.Zh);
        try
        {
            var canvas = Named<InkPageCanvas>(view, InkNames.Canvas);
            var session = ink.Session!;
            Stroke(window, canvas, Page46(canvas, ink, 80, 120, 400, 140));
            True(session.Ink(0).Count() == 1, "a mouse stroke became one ink element");
            var first = session.Ink(0).Single();
            True(first.PenStyle == ink.Style && first.Color == ink.Color.ToUpperInvariant() && first.Samples.Count >= 8 && first.Samples.All(s => s.Pressure == .5),
                $"style {first.PenStyle}, colour {first.Color}, {first.Samples.Count} samples at pressure 0.5");
            True(Math.Abs(first.Samples[0].X - 80) < 2 && Math.Abs(first.Samples[^1].Y - 140) < 2, "page coordinates (zoom taken out)");
            True(ink.Status == Text46(ink, "ink.status.dirty"), "status says not saved");

            // while a stroke is being drawn, saving and leaving wait (Copilot review: a save during a drag could lose it)
            var mid = InWindow(canvas, Page46(canvas, ink, 80, 200, 80, 200)[0], window);
            window.MouseMove(mid, RawInputModifiers.None);
            window.MouseDown(mid, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(InWindow(canvas, new Point(200 * ink.Zoom, 220 * ink.Zoom), window), RawInputModifiers.LeftMouseButton);
            Pump(() => true);
            True(ink.GestureActive && !ink.SaveCommand.CanExecute(null) && !ink.DoneCommand.CanExecute(null), "saving and leaving wait for the drag");
            Wait(ink.SaveAsync());
            True(!ink.IsSaving && session.Ink(0).Count() == 1, "a save asked for during the drag did nothing");
            window.MouseUp(InWindow(canvas, new Point(200 * ink.Zoom, 220 * ink.Zoom), window), MouseButton.Left, RawInputModifiers.None);
            Pump(() => true);
            True(!ink.GestureActive && ink.SaveCommand.CanExecute(null) && session.Ink(0).Count() == 2, "after the drag: one stroke added, saving possible");
            Click46(window, view, InkNames.Undo);
            True(session.Ink(0).Count() == 1, "undo removes it again");

            Click46(window, view, InkNames.Style("highlighter"));
            Click46(window, view, InkNames.Color("red"));
            Stroke(window, canvas, Page46(canvas, ink, 80, 300, 400, 300));
            var hl = session.Ink(0).Last();
            True(hl.PenStyle == "highlighter" && hl.Color == "#E53935" && Math.Abs(hl.Opacity - 128 / 255.0) < 1e-9, $"highlighter, red, half opacity ({hl.PenStyle} {hl.Color} {hl.Opacity})");

            Click46(window, view, InkNames.EraseWhole);
            True(ink.IsEraseWhole, "stroke eraser chosen");
            Stroke(window, canvas, Page46(canvas, ink, 200, 100, 200, 160));
            True(session.Ink(0).Count() == 1 && session.Ink(0).Single().Id == hl.Id, "the stroke eraser removed the first stroke");
            Click46(window, view, InkNames.Undo);
            True(session.Ink(0).Count() == 2, "undo brings it back");
            Click46(window, view, InkNames.Redo);
            Click46(window, view, InkNames.Undo);

            Click46(window, view, InkNames.ErasePoint);
            Stroke(window, canvas, Page46(canvas, ink, 240, 260, 240, 340));
            True(session.Ink(0).Count() == 3 && session.Ink(0).Count(i => i.PenStyle == "highlighter") == 2, "the partial eraser split the highlighter stroke in two");

            Click46(window, view, InkNames.Done);
            True(ink.AskingToLeave && Named<Control>(view, InkNames.Leave).IsVisible, "完成 with unsaved ink asks first");
            True(Named<TextBlock>(view, "InkLeaveText").Text == "目前文件有未儲存的變更。要先儲存嗎？", "the question is test_notes' text");
            Click46(window, view, InkNames.LeaveCancel);
            True(!ink.AskingToLeave && detail.InkEditor == ink, "取消 stays in the editor");

            // closing Leaf with unsaved handwriting asks first; 取消 keeps the window and the ink
            var shell = (ShellView)window.Content!;
            var asked = new List<string>();
            shell.ConfirmClose = q => { asked.Add(q); return Task.FromResult(false); };
            True(detail.HasUnsavedInk, "the note page knows about the unsaved ink");
            window.Close();
            Pump(() => asked.Count == 1, 5);
            Pump(() => true);
            True(asked[0] == vm.T("notes.ink_leave") && window.IsVisible && detail.InkEditor == ink && session.Ink(0).Count() == 3,
                "closing asks (" + asked[0] + "); cancelled: still open, ink kept");

            string path = ink.Entry.Path;
            Click46(window, view, InkNames.Save);
            Pump(() => !ink.IsSaving && ink.Status == Text46(ink, "ink.status.saved"), 10);
            var back = NoteArchive.Load(path);
            True(back.Document.Pages[0].Layers[0].Elements.OfType<InkElement>().Count() == 3, "saved: the file has the three strokes");
            True(!detail.HasUnsavedInk, "after saving, closing would not ask");
            True(ink.Message.StartsWith("已儲存", StringComparison.Ordinal), "message: " + ink.Message);

            Click46(window, view, InkNames.Done);
            Pump(() => detail.InkEditor is null || vm.Notes!.Detail != detail, 10);
            Pump(() => vm.Notes!.Detail is { Loading: false }, 10);
            True(vm.Notes!.Detail is { HasInkEditor: false }, "完成 goes back to the note page");
        }
        finally { Close(window, vm); }

        var (w2, vm2, _, view2, _) = OpenInk46("ink134-en", ShellText.En, 1024);
        try
        {
            var leftovers = new List<string>();
            NoChinese(view2, "ink editor", leftovers);
            True(leftovers.Count == 0, "English: " + string.Join("; ", leftovers.Take(5)));
            foreach (string name in new[] { InkNames.Done, InkNames.Save, InkNames.Undo, InkNames.Redo, InkNames.EraseWhole,
                         InkNames.ErasePoint, InkNames.Zoom, InkNames.Style("pencil"), InkNames.Color("bluegrey") })
            {
                var c = Named<Control>(view2, name);
                var r = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), w2);
                True(c.IsEffectivelyVisible && r is { } p && p.X <= 1024.5 && p.Y <= w2.Height + .5, $"1024 wide: {name} inside the window ({r})");
            }
        }
        finally { Close(w2, vm2); }

        InkEditPauses46();
    }

    /// <summary>A mouse drag through the headless window; returns the longest single UI-thread pause (each mouse event
    /// handled synchronously, and each pump slice after it).</summary>
    private static double TimedStroke46(Window window, Control control, IReadOnlyList<Point> points)
    {
        double worst = 0;
        void Timed(Action a)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            a();
            worst = Math.Max(worst, sw.Elapsed.TotalSeconds);
            double before = _maxUiSlice;
            _maxUiSlice = 0;
            Pump(() => true);
            worst = Math.Max(worst, _maxUiSlice);
            _maxUiSlice = Math.Max(before, _maxUiSlice);
        }
        var first = InWindow(control, points[0], window);
        Timed(() => { window.MouseMove(first, RawInputModifiers.None); window.MouseDown(first, MouseButton.Left, RawInputModifiers.None); });
        foreach (var p in points.Skip(1))
            Timed(() => window.MouseMove(InWindow(control, p, window), RawInputModifiers.LeftMouseButton));
        Timed(() => window.MouseUp(InWindow(control, points[^1], window), MouseButton.Left, RawInputModifiers.None));
        return worst;
    }

    /// <summary>Spec scenario `ink-edit`: a page with 2,000 strokes; open the editor, draw 20 strokes, erase 5 times
    /// (partial eraser), save. The longest UI-thread pause stays under the project's gate (1.5 s).</summary>
    private static void InkEditPauses46()
    {
        var crowd = new List<NoteElement>();
        for (int i = 0; i < 2000; i++)
        {
            double x = 40 + (i % 40) * 18, y = 40 + (i / 40) * 20;
            crowd.Add(Line46(x, y, x + 14, y + 8, (i % 4) switch { 0 => "ballpoint", 1 => "fountain", 2 => "highlighter", _ => "pencil" }, 30));
        }
        double before = _maxUiSlice;
        _maxUiSlice = 0;
        var open = System.Diagnostics.Stopwatch.StartNew();
        var (window, vm, detail, view, ink) = OpenInk46("ink134-pause", ShellText.Zh, 1280, root =>
        {
            NoteArchive.Save(new NoteDocument { Title = "Crowded", Pages = [new NotePage { Name = "1", Layers = [new NoteLayer { Elements = crowd }] }] },
                Path.Combine(root, "Crowded.tnote"));
            return "Crowded";
        });
        double openSeconds = open.Elapsed.TotalSeconds, openSlice = _maxUiSlice;
        _maxUiSlice = Math.Max(before, _maxUiSlice);
        double draw = 0, erase = 0, save = 0;
        try
        {
            var canvas = Named<InkPageCanvas>(view, InkNames.Canvas);
            var session = ink.Session!;
            for (int i = 0; i < 20; i++)
                draw = Math.Max(draw, TimedStroke46(window, canvas, Page46(canvas, ink, 60 + i * 12, 100, 120 + i * 12, 600, 40)));
            True(session.Ink(0).Count() == 2020, "20 strokes drawn on the crowded page (" + session.Ink(0).Count() + ")");
            Click46(window, view, InkNames.ErasePoint);
            int beforeErase = session.Ink(0).Count();
            for (int i = 0; i < 5; i++)
                erase = Math.Max(erase, TimedStroke46(window, canvas, Page46(canvas, ink, 50, 120 + i * 60, 700, 130 + i * 60, 60)));
            True(session.Ink(0).Count() != beforeErase, "the partial eraser changed the page (" + beforeErase + " -> " + session.Ink(0).Count() + ")");
            double keep = _maxUiSlice;
            _maxUiSlice = 0;
            Click46(window, view, InkNames.Save);
            Pump(() => !ink.IsSaving && !ink.HasUnsaved, 60);
            save = _maxUiSlice;
            _maxUiSlice = Math.Max(keep, _maxUiSlice);
            True(ink.Message.StartsWith("已儲存", StringComparison.Ordinal), "saved: " + ink.Message);
        }
        finally { Close(window, vm); }
        Measurements["ink_edit_open_s"] = Math.Round(openSeconds, 3);
        Measurements["ink_edit_max_pause_open_s"] = Math.Round(openSlice, 3);
        Measurements["ink_edit_max_pause_draw_s"] = Math.Round(draw, 3);
        Measurements["ink_edit_max_pause_erase_s"] = Math.Round(erase, 3);
        Measurements["ink_edit_max_pause_save_s"] = Math.Round(save, 3);
        Console.WriteLine($"  ink-edit: open {openSeconds:0.000}s; longest pause open {openSlice:0.000}s, draw {draw:0.000}s, erase {erase:0.000}s, save {save:0.000}s");
        double worst = new[] { openSlice, draw, erase, save }.Max();
        True(worst < 1.5, $"ink-edit longest UI pause {worst:0.000}s < 1.5s");
    }

    /// <summary>Presses a button through its accessibility Invoke action (runs its command, as T129 does).</summary>
    private static void Click46(Window window, Control root, string name)
    {
        var b = Named<Button>(root, name);
        b.BringIntoView();
        Pump(() => true);
        True(b.IsEffectivelyEnabled && b.IsEffectivelyVisible, name + " can be pressed");
        var peer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(b);
        if (peer.GetProvider<Avalonia.Automation.Provider.IInvokeProvider>() is { } invoke) invoke.Invoke();
        else if (peer.GetProvider<Avalonia.Automation.Provider.IToggleProvider>() is { } toggle) toggle.Toggle();   // the tool and pen buttons
        else throw new InvalidOperationException(name + " has no Invoke or Toggle");
        Pump(() => true);
    }

    private static string Text46(InkEditorViewModel ink, string key) =>
        DuplexScanPDF.Notes.UI.NotesText.Get(ink.Language, key);
}
