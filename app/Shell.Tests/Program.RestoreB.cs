using System.Diagnostics;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using InputKey = Avalonia.Input.Key;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Restore;
using R = DuplexScanPDF.Shell.UI.Restore.RestorePage.Names;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static RestoreDoc RetouchDocument(RestoreViewModel vm, RgbaImage image, string stem, RestoreSource? source = null)
    {
        if (source is null)
        {
            var thumb = RestoreViewModel.PreviewOf(RgbaImage.Filled(160, 115, 240, 235, 225)).Bitmap;
            source = new RestoreSource(stem + ".png", stem, image, thumb, image.Width / 160.0);
            vm.Sources.Add(source);
        }
        var corners = DocumentDetector.FullFrame(image.Width, image.Height);
        var doc = new RestoreDoc(source, corners, 1, LightMode.Original)
        {
            Geometry = image, Result = image, GeometryCorners = corners, ResultLight = LightMode.Original,
            GeometryBitmap = RestoreViewModel.PreviewOf(RgbaImage.Filled(160, 115, 240, 235, 225)).Bitmap,
            BaseResultBitmap = RestoreViewModel.PreviewOf(RgbaImage.Filled(160, 115, 240, 235, 225)).Bitmap,
        };
        source.Docs.Add(doc);
        return doc;
    }

    private static void ChooseResult(RestoreViewModel vm, RestoreDoc doc)
    {
        vm.Select(doc);
        vm.SetView(RestoreViewKind.Result);
        Pump(() => !vm.Busy);
    }

    private static void FillRetouch(RgbaImage image, RepairRect rect, byte value)
    {
        for (int y = rect.Y; y < rect.Y + rect.Height; y++)
        for (int x = rect.X; x < rect.X + rect.Width; x++)
        {
            int i = (y * image.Width + x) * 4;
            image.Data[i] = image.Data[i + 1] = image.Data[i + 2] = value;
        }
    }

    private static RgbaImage RetouchPixels(RestoreDoc doc)
    {
        var snapshot = new RestoreComposite(doc.Result!, doc.Retouch.History);
        var image = new RgbaImage(snapshot.Width, snapshot.Height);
        for (int y = 0; y < image.Height; y++)
            snapshot.CopyRow(y, 0, image.Data.AsSpan(y * image.Width * 4, image.Width * 4));
        return image;
    }

    private static string PixelHash(RestoreDoc doc) => Convert.ToHexString(SHA256.HashData(RetouchPixels(doc).Data));

    private static void ApplyRegions(RestoreViewModel vm, params RepairRect[] regions)
    {
        foreach (var box in regions) True(vm.AddRegion(box), "draft accepted: " + vm.Status);
        Wait(vm.ApplyRemoval());
    }

    private static void Respond(RestorePage page, bool yes)
    {
        Pump(() => page.ActiveConfirmation is not null, 5);
        var dialog = page.ActiveConfirmation!;
        var button = Named<Button>(dialog, yes ? R.Confirm : R.Keep);
        MouseClick(dialog, button);
        Pump(() => page.ActiveConfirmation is null && !page.ViewModel.Busy, 15);
    }

    private static void T160RetouchAccessibility()
    {
        foreach (bool english in new[] { false, true })
        foreach (var (width, height) in new[] { (1024, 768), (1280, 820) })
        {
            var (window, shell, shellView, _) = OpenRestore();
            try
            {
                window.Width = width;
                window.Height = height;
                shell.SetLanguage(english ? ShellText.En : ShellText.Zh);
                Pump(() => shellView.CurrentPage is RestorePage rp && rp.English == english);
                var page = (RestorePage)shellView.CurrentPage!;
                var vm = page.ViewModel;
                var img = RgbaImage.Filled(320, 110, 236, 234, 223);
                FillRetouch(img, new(83, 28, 7, 6), 22);
                FillRetouch(img, new(133, 28, 7, 6), 22);
                var doc = RetouchDocument(vm, img, "accessibility");
                ChooseResult(vm, doc);
                page.RebuildList();
                ApplyRegions(vm, new RepairRect(79, 24, 16, 15));
                ApplyRegions(vm, new RepairRect(129, 24, 16, 15));
                Wait(vm.UndoRemoval());
                var hash = PixelHash(doc);
                var tool = Named<Button>(page, R.RemoveRegion);
                tool.Focus(NavigationMethod.Tab);
                Press(window, InputKey.Space, PhysicalKey.Space);
                var canvas = Named<RestoreRegionEditor>(page, R.RegionEditor);
                Pump(() => ReferenceEquals(Focused(window), canvas));
                True(canvas.ImageRect().Height < canvas.Bounds.Height, "letterboxed image");
                var status = Named<RestoreStatusRegion>(page, R.StatusText);
                var live = ControlAutomationPeer.CreatePeerForElement(status)!;
                var canvasPeer = ControlAutomationPeer.CreatePeerForElement(canvas)!;
                Eq(AutomationLiveSetting.Polite, live.GetLiveSetting(), "polite live region");
                var announcements = new List<string>();
                live.PropertyChanged += (_, e) =>
                {
                    if (e.Property == AutomationElementIdentifiers.NameProperty && e.NewValue is string message) announcements.Add(message);
                };

                string language = english ? ShellText.En : ShellText.Zh;
                string Text(string key) => ShellText.Get(language, "restore.retouch." + key);
                void CheckCursor(string zh, string en) => Eq((english ? en : zh) + " " + Text("keyboard"),
                    canvasPeer.GetHelpText(), "canvas peer describes cursor and anchor in image pixels");
                void Shift(InputKey key, PhysicalKey physical) => Press(window, key, physical, RawInputModifiers.Shift);
                Shift(InputKey.Right, PhysicalKey.ArrowRight);
                Shift(InputKey.Down, PhysicalKey.ArrowDown);
                CheckCursor("游標 x 10、y 10，尚未定起點。", "Cursor x 10, y 10. Start point unset.");
                Press(window, InputKey.Enter, PhysicalKey.Enter);
                Shift(InputKey.Right, PhysicalKey.ArrowRight);
                Shift(InputKey.Down, PhysicalKey.ArrowDown);
                Press(window, InputKey.Right, PhysicalKey.ArrowRight);
                CheckCursor("游標 x 21、y 20，已定起點 x 10、y 10。", "Cursor x 21, y 20. Start point set at x 10, y 10.");
                Eq(0, announcements.Count, "cursor and anchor changes stay off the status live region");
                Press(window, InputKey.Enter, PhysicalKey.Enter);
                var expected = new RepairRect(10, 10, 11, 10);
                Eq(expected, doc.Retouch.Pending.Single(), "keyboard places region using image pixels");
                Eq(1, announcements.Count, "exactly one live announcement for selection count");
                Eq(vm.Status, announcements[0], "actual live message, not a static label");
                True(ReferenceEquals(Focused(window), canvas), "live region preserves canvas focus");
                var pending = Named<ListBox>(page, R.Pending);
                var regionName = english ? "Region 1, left 10, top 10, width 11, height 10" : "選區 1：左 10、上 10、寬 11、高 10";
                Eq(regionName, ControlAutomationPeer.CreatePeerForElement((ListBoxItem)pending.Items[0]!)!.GetName(), "region name");

                var a = canvas.TranslatePoint(canvas.ToView(new(10, 10)), window)!.Value;
                var b = canvas.TranslatePoint(canvas.ToView(new(21, 20)), window)!.Value;
                void Drag(Point from, Point to)
                {
                    window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
                    if (from != to) window.MouseMove(to, RawInputModifiers.LeftMouseButton);
                    window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
                }
                string beforeClick = vm.Status;
                Drag(a, a);
                Eq(beforeClick, vm.Status, "pointer click preserves status");
                Eq(1, doc.Retouch.Pending.Count, "pointer click submits no region");
                Eq(1, announcements.Count, "pointer click makes no status announcement");
                var near = canvas.TranslatePoint(canvas.ToView(new(12, 11)), window)!.Value;
                announcements.Clear();
                Drag(a, near);
                Drag(a, near);
                Eq(1, doc.Retouch.Pending.Count, "short drags do not add regions");
                Eq(Text("tooSmall"), vm.Status, "a 2-by-1-pixel drag is rejected explicitly");
                Eq(string.Join("|", Text("tooSmall"), Text("tooSmall")), string.Join("|", announcements),
                    "two consecutive identical rejections each announce once");
                Drag(b, a);
                Pump(() => doc.Retouch.Pending.Count == 2);
                Eq(expected, doc.Retouch.Pending[1], "reverse pointer selection matches keyboard");

                var names = new (string Id, string Zh, string En)[]
                {
                    (R.RemoveRegion, "框選移除", "Remove region"), (R.UndoRemoval, "復原移除", "Undo removal"),
                    (R.RedoRemoval, "重做移除", "Redo removal"), (R.RegionEditor, "修補選區畫布", "Retouch selection canvas"),
                    (R.Pending, "待套用選區", "Pending regions"), (R.ApplyRemoval, "套用移除", "Apply removal"),
                    (R.DeleteRegion, "刪除選區", "Delete region"), (R.ClearPending, "清除選區", "Clear selection"),
                    (R.ClearApplied, "清除已套用修補", "Clear applied retouch"), (R.Status, "修復調整狀態", "Restore status"),
                    (R.Cancel, "取消目前作業", "Cancel current operation"), (R.Saved, "已儲存檔案", "Saved files"),
                };
                foreach (var (id, zh, en) in names)
                {
                    var control = id == R.Cancel ? page.CancelButton : Named<Control>(page, id);
                    string label = english ? en : zh;
                    Eq(label, ControlAutomationPeer.CreatePeerForElement(control)!.GetName(), id + " UIA name");
                    if (id is R.RemoveRegion or R.UndoRemoval or R.RedoRemoval) Eq(label, ToolTip.GetTip(control), id + " tooltip");
                }

                TabRetouch(window, page, [R.Add, R.Pdf, R.ViewFrame, R.ViewResult, R.ViewCompare,
                    R.RemoveRegion, R.UndoRemoval, R.RedoRemoval, R.ExtractText, R.Sources,
                    R.RegionEditor, R.Rail, R.Pending, R.ApplyRemoval, R.DeleteRegion, R.ClearPending, R.ClearApplied, R.Rectify, R.Export]);

                pending.SelectedIndex = 0;
                ((ListBoxItem)pending.SelectedItem!).Focus(NavigationMethod.Tab);
                Press(window, InputKey.Delete, PhysicalKey.Delete);
                Eq(1, doc.Retouch.Pending.Count, "Delete removes one pending region");
                Eq(pending.SelectedItem, Focused(window), "focus goes to the next pending region");
                Press(window, InputKey.Delete, PhysicalKey.Delete);
                Eq(0, doc.Retouch.Pending.Count, "second Delete clears list");
                True(ReferenceEquals(Focused(window), canvas), "empty list returns focus to canvas");
                Eq(hash, PixelHash(doc), "pending deletion preserves applied pixels");

                Eq(1, doc.Source.Docs.Count, "pending deletion preserves the document box");

                announcements.Clear();
                ApplyRegions(vm, new RepairRect(129, 24, 16, 15));
                Eq(string.Join("|", string.Format(Text("count"), 1), Text("applying"), string.Format(Text("applied"), 1)),
                    string.Join("|", announcements), "count, start and completion each announce once");
                True(ReferenceEquals(Focused(window), canvas), "applying and publishing a patch preserves canvas focus");
                Wait(vm.UndoRemoval());
                Eq(hash, PixelHash(doc), "undo restores the accessibility fixture");

                using (var entered = new ManualResetEventSlim())
                using (var release = new ManualResetEventSlim())
                {
                    vm.BeforeRetouchCommit = _ => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException(); };
                    True(vm.AddRegion(new(129, 24, 16, 15)), "busy cancellation draft accepted");
                    var running = vm.ApplyRemoval();
                    try
                    {
                        Pump(() => entered.IsSet && page.CancelButton.GetVisualAncestors().Contains(page));
                        TabRetouch(window, page, [R.RegionEditor, R.Cancel]);
                        vm.Cancel();
                    }
                    finally
                    {
                        release.Set();
                        Wait(running);
                        vm.BeforeRetouchCommit = null;
                    }
                    Eq(hash, PixelHash(doc), "busy cancellation preserves applied pixels");
                    vm.ClearPending();
                }

                RetouchDocument(vm, img, "accessibility-next");
                vm.AfterExportPublication = _ => vm.Cancel();
                try { Wait(vm.Export(NewDir("retouch160-partial"), RestoreOutput.Png)); }
                finally { vm.AfterExportPublication = null; }
                True(vm.ExportInterruption is not null, "fixture has an interrupted export");
                Eq("accessibility_doc1.png", Path.GetFileName(vm.ExportedFiles.Single()), "first export was published");
                var saved = Named<ListBox>(page, R.Saved);
                True(saved.IsEffectivelyVisible, "saved files available after partial export");
                var savedPeer = ControlAutomationPeer.CreatePeerForElement((ListBoxItem)saved.Items[0]!)!;
                Eq(english ? "Saved 1 of 1: accessibility_doc1.png" : "已儲存 1／1：accessibility_doc1.png", savedPeer.GetName(),
                    "saved file item has its own indexed automation name");
                TabRetouch(window, page, [R.Export, R.Saved]);

                var rail = Named<ActionRail>(page, R.Rail);
                rail.Expand(R.RailRetouch);
                var clear = Named<Button>(page, R.ClearApplied);
                clear.Focus(NavigationMethod.Tab);
                Press(window, InputKey.Enter, PhysicalKey.Enter);
                CheckDialog(page, english ? "Clear applied retouch" : "清除已套用修補", english ? "Keep retouch" : "保留修補",
                    english ? "Clear applied retouch" : "清除已套用修補", clear);
                vm.SetView(RestoreViewKind.Frame);
                rail.Expand(R.RailBoxes);
                var delete = Named<Button>(page, R.Delete);
                delete.Focus(NavigationMethod.Tab);
                Press(window, InputKey.Enter, PhysicalKey.Enter);
                CheckDialog(page, english ? "Delete document box" : "刪除文件框", english ? "Keep document box" : "保留文件框",
                    english ? "Delete document box" : "刪除文件框", delete);
                var detect = Named<Button>(page, R.Detect);
                detect.Focus(NavigationMethod.Tab);
                Press(window, InputKey.Enter, PhysicalKey.Enter);
                CheckDialog(page, english ? "Clear retouch on affected documents" : "清除受影響文件的修補", english ? "Go back" : "返回",
                    english ? "Continue" : "繼續", detect);
                Eq(hash, PixelHash(doc), "all cancelled confirmations preserve pixels");
                TextAccessibility(window, page, doc, english);
            }
            finally { Close(window, shell); }
        }

        foreach (var colors in new[] { LeafColors.Light, LeafColors.Dark })
        {
            True(LeafColors.Contrast(colors["Text"], colors["Page"]) >= 4.5 &&
                 LeafColors.Contrast(colors["OnPrimary"], colors["PrimaryFill"]) >= 4.5, "text contrast");
            True(LeafColors.Contrast(colors["Accent"], colors["Bar"]) >= 3, "button focus contrast");
        }
        foreach (var background in new[] { Color.Parse("#F7F5EB"), Color.Parse("#202020"), Color.Parse("#777777") })
            True(Math.Max(LeafColors.Contrast(Colors.Black, background), LeafColors.Contrast(Colors.White, background)) >= 3, "canvas dual stroke contrast");

        static void CheckDialog(RestorePage page, string title, string keep, string confirm, Control origin)
        {
            Pump(() => page.ActiveConfirmation is not null);
            var dialog = page.ActiveConfirmation!;
            Eq(title, ControlAutomationPeer.CreatePeerForElement(dialog)!.GetName(), "dialog name");
            var no = Named<Button>(dialog, R.Keep);
            Eq(keep, ControlAutomationPeer.CreatePeerForElement(no)!.GetName(), "dialog keep name");
            Eq(confirm, ControlAutomationPeer.CreatePeerForElement(Named<Button>(dialog, R.Confirm))!.GetName(), "dialog confirm name");
            True(no.IsDefault && no.IsCancel && ReferenceEquals(Focused(dialog), no), "default focus is keep");
            // The modal closes on key-down, so the key-up would be delivered to its owner.
            dialog.KeyPress(InputKey.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(() => page.ActiveConfirmation is null && origin.IsFocused, 5);
        }
    }

    private static void TabRetouch(Window window, RestorePage page, string[] expected)
    {
        Named<Control>(page, expected[0]).Focus(NavigationMethod.Tab);
        string[] Walk(bool back)
        {
            var wanted = (back ? expected.Reverse() : expected).ToArray();
            var seen = new List<string>();
            for (int i = 0; i < 55; i++)
            {
                var focused = Focused(window) as Control;
                string? name = focused?.Name;
                if (focused is ListBoxItem && focused.GetVisualAncestors().OfType<ListBox>().FirstOrDefault() is { } list) name = list.Name;
                if (name is not null && expected.Contains(name) && seen.LastOrDefault() != name) seen.Add(name);
                if (seen.LastOrDefault() == wanted[^1]) break;
                Press(window, InputKey.Tab, PhysicalKey.Tab, back ? RawInputModifiers.Shift : RawInputModifiers.None);
            }
            return seen.ToArray();
        }
        Eq(string.Join(",", expected), string.Join(",", Walk(false)), "forward Tab order");
        Eq(string.Join(",", expected.Reverse()), string.Join(",", Walk(true)), "reverse Tab order");
    }

    private static void T161RetouchHistory()
    {
        var (window, shell, _, page) = OpenRestore();
        try
        {
            var vm = page.ViewModel;
            var img = RgbaImage.Filled(420, 340, 236, 234, 224);
            var grid = Enumerable.Range(0, 66).Select(i => new RepairRect(20 + (i % 9) * 43, 70 + (i / 9) * 32, 9, 9)).ToArray();
            foreach (var box in grid) FillRetouch(img, new(box.X + 2, box.Y + 2, 5, 5), 32);
            var one = new RepairRect(55, 27, 16, 16);
            var two = new RepairRect(104, 27, 16, 16);
            var overlap = new RepairRect(65, 27, 23, 16);
            FillRetouch(img, new(58, 30, 5, 5), 23);
            FillRetouch(img, new(109, 30, 5, 5), 23);
            FillRetouch(img, new(78, 30, 5, 5), 23);
            for (int x = 180; x < 200; x += 2) FillRetouch(img, new(x, 20, 1, 8), 0);
            var a = RetouchDocument(vm, img, "history-a");
            var b = RetouchDocument(vm, RgbaImage.Filled(420, 340, 160, 210, 180), "history-b", a.Source);
            ChooseResult(vm, a);
            string original = PixelHash(a), untouched = PixelHash(b);
            ApplyRegions(vm, one, two);
            string first = PixelHash(a);
            True(first != original && a.Retouch.CanUndo, "two regions applied as a single step");
            Wait(vm.UndoRemoval());
            Eq(original, PixelHash(a), "one undo restores both regions");
            Wait(vm.RedoRemoval());
            Eq(first, PixelHash(a), "one redo restores both regions");
            ApplyRegions(vm, overlap);
            string second = PixelHash(a);
            True(second != first, "overlap includes a new edit");
            Wait(vm.UndoRemoval());
            Eq(first, PixelHash(a), "overlap undo restores the initial patch");

            ApplyRegions(vm, new RepairRect(300, 25, 14, 14));
            True(a.Retouch.CanRedo && a.Retouch.Pending.Count == 1 && PixelHash(a) == first, "no change preserves redo and draft");
            vm.ClearPending();
            ApplyRegions(vm, new RepairRect(180, 28, 20, 17));
            True(a.Retouch.CanRedo && a.Retouch.Pending.Count == 1 && PixelHash(a) == first, "quality failure preserves redo");
            vm.ClearPending();

            foreach (bool switchDoc in new[] { false, true })
            {
                using var candidate = new ManualResetEventSlim();
                using var release = new ManualResetEventSlim();
                vm.BeforeRetouchCommit = _ => { candidate.Set(); if (!release.Wait(TimeSpan.FromSeconds(12))) throw new TimeoutException(); };
                True(vm.AddRegion(grid[0]), "region for cancellation");
                var task = vm.ApplyRemoval();
                try
                {
                    Pump(() => candidate.IsSet);
                    if (switchDoc) vm.Select(b);
                    else
                    {
                        Named<ActionRail>(page, R.Rail).Focus();
                        Press(window, InputKey.Escape, PhysicalKey.Escape);
                    }
                }
                finally { release.Set(); }
                Wait(task);
                vm.BeforeRetouchCommit = null;
                True(a.Retouch.CanRedo && PixelHash(a) == first, "late candidate is discarded");
                Eq(untouched, PixelHash(b), "second document independent");
                True(!b.Retouch.HasHistory, "second document history unchanged");
                ChooseResult(vm, a);
                vm.ClearPending();
            }
            ApplyRegions(vm, grid[0]);
            True(!a.Retouch.CanRedo, "successful change discards previous redo branch");
            var outDir = NewDir("retouch161-output");
            Wait(vm.SetLight(LightMode.Gray));
            True(a.Light == LightMode.Gray && a.Retouch.CanUndo, "relight replays the history");
            Wait(vm.Export(outDir, RestoreOutput.Png));
            string saved = vm.LastExport[0], savedHash = Sha(saved);
            Wait(vm.UndoRemoval());
            True(a.Retouch.CanRedo, "undo still works following export");
            Eq(savedHash, Sha(saved), "published file stays unchanged after undo");
            Wait(vm.RedoRemoval());

            var clear = vm.ClearApplied();
            Respond(page, false);
            Wait(clear);
            True(a.Retouch.HasHistory, "clear keep preserves history");
            clear = vm.ClearApplied();
            Respond(page, true);
            Wait(clear);
            True(!a.Retouch.HasHistory && a.Light == LightMode.Gray, "clear keeps the same light");
            Wait(vm.SetLight(LightMode.Original));
            string baseHash = "";
            for (int i = 0; i < 17; i++)
            {
                ApplyRegions(vm, grid[i]);
                if (i == 0) baseHash = PixelHash(a);
            }
            for (int i = 0; i < 16; i++) Wait(vm.UndoRemoval());
            True(!a.Retouch.CanUndo && a.Retouch.CanRedo, "16 undo steps; then stop at the retained base");
            Eq(baseHash, PixelHash(a), "17th before undo remains in base");
            for (int i = 0; i < 16; i++) Wait(vm.RedoRemoval());
            for (int i = 17; i < 64; i++) ApplyRegions(vm, grid[i]);
            Eq(64, a.Retouch.History.Batches.Length, "64 successful batches");
            string at64 = PixelHash(a);
            ApplyRegions(vm, grid[64]);
            Eq(at64, PixelHash(a), "65th batch preserves the result");
            Eq(64, a.Retouch.History.Batches.Length, "65th adds no history");
            vm.ClearPending();

            vm.SetView(RestoreViewKind.Frame);
            var previous = a.Corners;
            var p = previous.Corners[0];
            vm.MoveCorner(a, 0, p);
            True(page.ActiveConfirmation is null, "unchanged corner has no confirmation");
            vm.MoveCorner(a, 0, new(p.X + 4, p.Y + 4));
            Respond(page, false);
            Eq(previous, a.Corners, "keep corner");
            True(a.Retouch.HasHistory, "keep corner preserves history");
            vm.MoveCorner(a, 0, new(p.X + 4, p.Y + 4));
            Respond(page, true);
            True(previous != a.Corners && !a.Retouch.HasHistory && !a.UpToDate, "real corner change clears only its history");
            True(!b.Retouch.HasHistory && PixelHash(b) == untouched, "neighbor remains unchanged");

            VerifyDeleteEntries(window, page, vm, b);

            var detectDoc = RetouchDocument(vm, img, "redetect");
            ChooseResult(vm, detectDoc);
            ApplyRegions(vm, one);
            var detect = vm.DetectAgain();
            Respond(page, false);
            Wait(detect);
            True(detectDoc.Source.Docs.Contains(detectDoc) && detectDoc.Retouch.HasHistory, "keep detect leaves both");
            detect = vm.DetectAgain();
            Respond(page, true);
            Wait(detect);
            True(!detectDoc.Source.Docs.Contains(detectDoc) && !detectDoc.Retouch.HasHistory, "successful redetect replaces old documents");
        }
        finally { Close(window, shell); }
    }

    private static void VerifyDeleteEntries(Window window, RestorePage page, RestoreViewModel vm, RestoreDoc untouched)
    {
        var rail = Named<ActionRail>(page, R.Rail);
        for (int route = 0; route < 3; route++)
        foreach (bool withHistory in new[] { false, true })
        {
            var paper = RgbaImage.Filled(340, 210, 232, 228, 219);
            FillRetouch(paper, new(56, 51, 6, 6), 15);
            var doc = RetouchDocument(vm, paper, $"delete-{route}-{withHistory}");
            ChooseResult(vm, doc);
            if (withHistory) ApplyRegions(vm, new RepairRect(50, 46, 20, 18));
            vm.SetView(RestoreViewKind.Frame);
            rail.Expand(R.RailBoxes);
            Pump(() => rail.OptionsWidth(R.RailBoxes) >= Named<Button>(page, R.Delete).Bounds.Right - 1 &&
                !rail.TimerRunning, 5);
            void Fire()
            {
                if (route == 0) MouseClick(window, Named<Button>(page, R.Delete));
                else if (route == 1)
                {
                    var p = page.Editor.TranslatePoint(page.Editor.ToView(new Pt(160, 90)), window)!.Value;
                    window.MouseDown(p, MouseButton.Right, RawInputModifiers.None);
                    window.MouseUp(p, MouseButton.Right, RawInputModifiers.None);
                }
                else
                {
                    page.Editor.Focus(NavigationMethod.Tab);
                    Press(window, InputKey.Delete, PhysicalKey.Delete);
                }
            }
            Fire();
            Respond(page, false);
            True(doc.Source.Docs.Contains(doc) && doc.Retouch.HasHistory == withHistory, $"route {route}: keep retains document");
            Fire();
            Respond(page, true);
            True(!doc.Source.Docs.Contains(doc) && !doc.Retouch.HasHistory && untouched.Source.Docs.Contains(untouched), $"route {route}: delete only confirmed target");
        }
    }

    private static void T164RetouchExports()
    {
        using var engine = RealEngine();
        var worker = engine.Get() ?? throw new InvalidOperationException(engine.Problem);
        string input = NewDir("retouch164-input");
        string output = NewDir("retouch164-output");
        var pictures = new[] { Paper(320, 240, 231, 221, 203), Paper(360, 200, 183, 216, 235), Paper(220, 300, 215, 181, 225) };
        string photo = Path.Combine(input, "synthetic.png");
        SafeOutput.WriteNew(photo, stream => ImageIo.EncodePng(pictures[0], stream));
        string pdf = RestoreExport.SavePdf(worker, pictures[1..], input, "synthetic").Path;
        string photoHash = Sha(photo), pdfHash = Sha(pdf);
        var (window, shell, _, page) = OpenRestore(engine);
        try
        {
            var vm = page.ViewModel;
            Wait(vm.AddImages([photo]));
            Wait(vm.ImportPdf(pdf));
            Eq(3, vm.Sources.Count, "one photo and two PDF pages imported");
            var docs = vm.Sources.Select(s => s.Docs.Single()).ToArray();
            foreach (var d in docs)
            {
                var corners = DocumentDetector.FullFrame(d.Source.Image.Width, d.Source.Image.Height).Corners;
                for (int i = 0; i < 4; i++) vm.MoveCorner(d, i, corners[i]);
                vm.Select(d);
                Wait(vm.SetLight(LightMode.Original));
            }
            Wait(vm.Rectify());
            foreach (var d in docs)
            {
                ChooseResult(vm, d);
                var image = d.Result!;
                ApplyRegions(vm, new RepairRect(image.Width / 2 - 24, image.Height / 2 - 24, 48, 48));
                True(d.Retouch.HasHistory, "imported page repaired: " + vm.Status);
            }
            var expected = docs.Select(RetouchPixels).ToArray();
            Wait(vm.Export(output, RestoreOutput.Png));
            Eq(3, vm.LastExport.Count, vm.Status);
            for (int i = 0; i < expected.Length; i++)
                True(ImageIo.Decode(vm.LastExport[i]).Data.AsSpan().SequenceEqual(expected[i].Data), "PNG exact " + i);

            var errors = new List<double>();
            Wait(vm.Export(output, RestoreOutput.Jpeg));
            Eq(3, vm.LastExport.Count, vm.Status);
            for (int i = 0; i < expected.Length; i++)
            {
                var decoded = ImageIo.Decode(vm.LastExport[i]);
                Eq(expected[i].Width, decoded.Width, "JPEG width");
                Eq(expected[i].Height, decoded.Height, "JPEG height");
                errors.Add(CentreError(expected[i], (x, y, c) => decoded.Data[(y * decoded.Width + x) * 4 + c]));
            }

            foreach (var format in new[] { RestoreOutput.PdfAll, RestoreOutput.PdfEach })
            {
                Wait(vm.Export(output, format));
                Eq(format == RestoreOutput.PdfAll ? 1 : 3, vm.LastExport.Count, vm.Status);
                int index = 0;
                foreach (string path in vm.LastExport)
                {
                    var info = worker.Inspect(path);
                    Eq(format == RestoreOutput.PdfAll ? 3 : 1, info.Pages, "PDF pages");
                    for (int i = 0; i < info.Pages; i++)
                    {
                        var expect = expected[index++];
                        var size = info.PageSizes[i];
                        True(Math.Abs(expect.Width * 72 / 200.0 - size.Width) < 0.01 &&
                            Math.Abs(expect.Height * 72 / 200.0 - size.Height) < 0.01, "PDF page order and size");
                        var rendered = worker.Render(path, i, expect.Width, expect.Height);
                        errors.Add(CentreError(expect, (x, y, c) => rendered.Bgra[y * rendered.Stride + x * 4 + 2 - c]));
                    }
                }
                Eq(3, index, "all repaired documents exported");
            }
            True(errors.All(e => e <= 12), "JPEG/PDF mean RGB error: " + string.Join(", ", errors));
            Eq(photoHash, Sha(photo), "source photo unchanged");
            Eq(pdfHash, Sha(pdf), "source PDF unchanged");
            Measurements["t164_jpeg_pdf_mae"] = errors;
        }
        finally { Close(window, shell); }

        static RgbaImage Paper(int width, int height, byte r, byte g, byte b)
        {
            var paper = RgbaImage.Filled(width, height, r, g, b);
            FillRetouch(paper, new(width / 2 - 12, height / 2 - 12, 24, 24), 27);
            return paper;
        }

        static double CentreError(RgbaImage expected, Func<int, int, int, byte> actual)
        {
            long total = 0;
            for (int y = expected.Height / 2 - 8; y < expected.Height / 2 + 8; y++)
            for (int x = expected.Width / 2 - 8; x < expected.Width / 2 + 8; x++)
            for (int c = 0; c < 3; c++)
                total += Math.Abs(expected.Data[(y * expected.Width + x) * 4 + c] - actual(x, y, c));
            return total / (16.0 * 16 * 3);
        }
    }

    private sealed class RestoreHeartbeat
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _last, _gap, _delay;
        private int _queued, _stopped;

        public RestoreHeartbeat() => _ = Probe();

        private async Task Probe()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
            while (await timer.WaitForNextTickAsync().ConfigureAwait(false) && Volatile.Read(ref _stopped) == 0)
            {
                if (Interlocked.Exchange(ref _queued, 1) != 0) continue;
                double sent = _clock.Elapsed.TotalMilliseconds;
                Dispatcher.UIThread.Post(() =>
                {
                    Sample(sent);
                    Volatile.Write(ref _queued, 0);
                });
            }
        }

        private void Sample(double queued)
        {
            double time = _clock.Elapsed.TotalMilliseconds;
            _gap = Math.Max(_gap, time - _last);
            _delay = Math.Max(_delay, time - queued);
            _last = time;
        }

        public (double Gap, double Delay) Stop()
        {
            Volatile.Write(ref _stopped, 1);
            Sample(_clock.Elapsed.TotalMilliseconds);
            return (_gap, _delay);
        }
    }

    private static void T165RetouchBudget()
    {
        var (window, shell, _, page) = OpenRestore();
        try
        {
            var vm = page.ViewModel;
            var small = RgbaImage.Filled(4000, 3000, 231, 231, 229);
            var huge = RgbaImage.Filled(9950, 10000, 231, 231, 229);
            var boxes = Enumerable.Range(0, 8).Select(i => new RepairRect(120 + i % 4 * 900, 120 + i / 4 * 1100, 500, 250)).ToArray();
            foreach (var b in boxes)
            {
                FillRetouch(small, b, 20);
                FillRetouch(huge, b, 20);
            }
            var docs = Enumerable.Range(0, 8).Select(i => RetouchDocument(vm, i % 2 == 0 ? small : huge, "budget-" + i)).ToArray();
            var timings = new List<(double EndToEnd, double Gap, double Delay)>();
            var successes = new List<(RestoreDoc Doc, RetouchHistory History, long Version)>();
            RestoreDoc? rejected = null;
            foreach (var doc in docs)
            {
                ChooseResult(vm, doc);
                var heartbeat = new RestoreHeartbeat();
                var elapsed = Stopwatch.StartNew();
                try { ApplyRegions(vm, boxes); }
                finally
                {
                    var sample = heartbeat.Stop();
                    timings.Add((elapsed.Elapsed.TotalMilliseconds, sample.Gap, sample.Delay));
                }
                var usage = vm.RetouchBudget.Usage;
                True(usage.Resident <= RestoreRetouchBudget.ResidentLimit && usage.Work == 0 &&
                    usage.PeakWork <= RestoreRetouchBudget.WorkLimit && usage.PeakResident <= RestoreRetouchBudget.ResidentLimit, "bounded allocations after each apply");
                if (!doc.Retouch.HasHistory)
                {
                    rejected = doc;
                    Eq(Ui("restore.err.RESTORE_MEMORY_LIMIT"), vm.Status, "budget refusal explains memory limit");
                    break;
                }
                True(doc.RetouchPreview is not null, "document preview rendered");
                successes.Add((doc, doc.Retouch.History, doc.Retouch.Version));
            }
            True(rejected is not null && successes.Count >= 5, "shared resident allocation is exhausted after multiple documents");
            foreach (var (doc, history, version) in successes)
                True(ReferenceEquals(history, doc.Retouch.History) && version == doc.Retouch.Version, "rejected allocation retains every prior version");
            vm.ClearPending();
            ChooseResult(vm, successes[0].Doc);
            var clear = vm.ClearApplied();
            Respond(page, true);
            Wait(clear);
            ChooseResult(vm, rejected!);
            ApplyRegions(vm, boxes);
            True(rejected!.Retouch.HasHistory, "freed resident budget lets same request succeed");


            ApplyRegions(vm, new RepairRect(3800, 1850, 16, 16));
            Eq(Ui("restore.retouch.overLimit"), vm.Status, "the current one-million-pixel union cannot grow");
            Eq(1, rejected.Retouch.History.Cursor, "union rejection retains the current batch");
            vm.ClearPending();

            var timedDoc = successes.First(x => x.Doc != docs[0] && x.Doc.Result!.Width == 4000).Doc;
            ChooseResult(vm, timedDoc);
            Wait(vm.UndoRemoval());
            ApplyRegions(vm, boxes); // Warm up the same operation before the timed 12 MP runs.
            True(timedDoc.Retouch.CanUndo, "12 MP warm-up completed");
            var measured12Mp = new List<double>();
            for (int trial = 0; trial < 5; trial++)
            {
                Wait(vm.UndoRemoval());
                var freshProbe = new RestoreHeartbeat();
                var time = Stopwatch.StartNew();
                ApplyRegions(vm, boxes);
                True(timedDoc.RetouchPreview is not null && Named<Image>(page, R.Result).Source == timedDoc.RetouchPreview,
                    "12 MP patch is visible at the endpoint");
                var sample = freshProbe.Stop();
                measured12Mp.Add(time.Elapsed.TotalMilliseconds);
                timings.Add((time.Elapsed.TotalMilliseconds, sample.Gap, sample.Delay));
            }
            Measurements["t165_apply_12mp_five_runs_ms"] = measured12Mp.ToArray();
            Measurements["t165_apply_12mp_median_ms"] = measured12Mp.Order().ElementAt(2);
            ChooseResult(vm, rejected);

            var beforeExport = vm.RetouchBudget.Usage;
            var exportProbe = new RestoreHeartbeat();
            string exportFolder = NewDir("retouch165-oversize");
            Wait(vm.Export(exportFolder, RestoreOutput.Jpeg));
            var exportTiming = exportProbe.Stop();
            Eq(Ui("restore.err.RESTORE_MEMORY_LIMIT"), vm.ExportInterruption, "large JPEG pixel buffer is refused before encoding");
            // Source order starts with the 12 MP document, then a patched 99.5 MP document
            // whose contiguous RGBA buffer exceeds 64 MiB. Only the first JPEG is published.
            Eq(1, vm.ExportedFiles.Count, "exactly the first of the ordered documents is published");
            string publishedFile = Path.Combine(exportFolder, "budget-0_doc1.jpg");
            Eq(publishedFile, vm.ExportedFiles.Single(), "published file path matches the first document");
            Eq(publishedFile, Directory.GetFiles(exportFolder).Single(), "published file list matches files on disk");
            Eq(beforeExport.Work, vm.RetouchBudget.Usage.Work, "export failure releases work");

            using var candidate = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            vm.BeforeRetouchCommit = _ => { candidate.Set(); if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException(); };
            var cancelProbe = new RestoreHeartbeat();
            var undo = vm.UndoRemoval();
            try { Pump(() => candidate.IsSet); vm.Cancel(); }
            finally { release.Set(); }
            Wait(undo);
            var cancelTiming = cancelProbe.Stop();
            Eq(beforeExport.Work, vm.RetouchBudget.Usage.Work, "cancel releases all work");
            True(rejected.Retouch.CanUndo, "cancelled undo keeps result");
            CheckOcrBudget(vm, timedDoc, rejected);
            var budget = vm.RetouchBudget.Usage;
            Measurements["t165_apply_ms"] = timings.Select(t => t.EndToEnd).ToArray();
            Measurements["t165_ui_max_gap_ms"] = timings.Select(t => t.Gap).Append(exportTiming.Gap).Append(cancelTiming.Gap).ToArray();
            Measurements["t165_ui_post_delay_ms"] = timings.Select(t => t.Delay).Append(exportTiming.Delay).Append(cancelTiming.Delay).ToArray();
            Measurements["t165_peak_resident_bytes"] = budget.PeakResident;
            Measurements["t165_peak_work_bytes"] = budget.PeakWork;
            using var process = Process.GetCurrentProcess();
            Measurements["t165_process_peak_working_set_bytes"] = process.PeakWorkingSet64;
            True(timings.All(t => t.Gap < 1500 && t.Delay < 1500) && exportTiming.Gap < 1500 && exportTiming.Delay < 1500 &&
                cancelTiming.Gap < 1500 && cancelTiming.Delay < 1500, "every GUI response interval and dispatcher delay < 1.5s");
        }
        finally { Close(window, shell); }
    }

    private sealed class RetouchPdfGate(IPdfEngine worker, Action<int> enter) : IPdfEngine
    {
        public int BuildCalls { get; private set; }
        public PdfFacts Inspect(string path) => worker.Inspect(path);
        public RenderedPage Render(string path, int page, int width, int height) => worker.Render(path, page, width, height);
        public PdfBuildResult Build(IReadOnlyList<PdfBuildImage> pages, string path)
        {
            enter(++BuildCalls);
            return worker.Build(pages, path);
        }
    }

    private static void T166RetouchPartialExports()
    {
        using var engine = RealEngine();
        var worker = engine.Get() ?? throw new InvalidOperationException(engine.Problem);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        void Hold()
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(12))) throw new TimeoutException();
        }
        var pdf = new RetouchPdfGate(worker, n => { if (n == 2) Hold(); });
        using var vm = new RestoreViewModel(Ui, () => pdf, () => null);
        var paper = RgbaImage.Filled(160, 110, 240, 235, 223);
        for (int i = 1; i <= 3; i++) ChooseResult(vm, RetouchDocument(vm, paper, "part" + i));
        vm.Select(vm.Sources[0].Docs[0]);

        foreach (string scenario in new[] { "cancel-before-publish", "io-failure", "cancel-after-publish" })
        {
            string dir = NewDir(scenario);
            string taken = Path.Combine(dir, "part1_doc1.png");
            SafeOutput.WriteNew(taken, stream => ImageIo.EncodePng(paper, stream));
            string takenHash = Sha(taken);
            entered.Reset();
            release.Reset();
            int writes = 0;
            vm.WriteExportImage = (image, stream, format, cancel) =>
            {
                if (++writes == 2 && scenario != "cancel-after-publish")
                {
                    stream.Write(new byte[128]);
                    Hold();
                    if (scenario == "io-failure") throw new IOException("synthetic I/O failure");
                    return;
                }
                ImageIo.Encode(image, stream, format, image.Width, image.Height, vm.RetouchBudget, cancel);
            };
            vm.AfterExportPublication = path =>
            {
                if (scenario == "cancel-after-publish" && Path.GetFileName(path) == "part2_doc1.png") Hold();
            };
            var probe = new RestoreHeartbeat();
            var task = vm.Export(dir, RestoreOutput.Png);
            try
            {
                Pump(() => entered.IsSet);
                True(File.Exists(Path.Combine(dir, "part1_doc1 (2).png")), "first file published before second is handled");
                if (scenario != "cancel-after-publish") True(Directory.EnumerateFiles(dir, "*.tmp").Any(), "second output in the same-directory temp");
                if (scenario != "io-failure") vm.Cancel();
            }
            finally { release.Set(); }
            Wait(task);
            var timing = probe.Stop();
            True(timing.Gap < 1500 && timing.Delay < 1500, "responsive through partial export");
            int count = scenario == "cancel-after-publish" ? 2 : 1;
            Eq(count, vm.ExportedFiles.Count, vm.Status);
            True(vm.ExportInterruption is not null && vm.LastExport.Count == 0, "partial batch keeps prior LastExport and reports reason");
            Eq("part1_doc1 (2).png", Path.GetFileName(vm.ExportedFiles[0]), "collision gets suffix");
            Eq(paper.Width, ImageIo.Decode(vm.ExportedFiles[0]).Width, "first result opens");
            Eq(takenHash, Sha(taken), "existing collision preserved");
            True(File.Exists(Path.Combine(dir, "part2_doc1.png")) == (count == 2), "second file appears iff published");
            True(!Directory.EnumerateFiles(dir, "*.tmp").Any() && !File.Exists(Path.Combine(dir, "part3_doc1.png")), "temp and third output absent");
            Eq(2, writes, "third file never starts");
            Eq(0L, vm.RetouchBudget.Usage.Work, "workspace returned after write stops");
        }

        entered.Reset();
        release.Reset();
        vm.WriteExportImage = null;
        vm.AfterExportPublication = null;
        string pdfDir = NewDir("retouch166-pdf");
        var export = vm.Export(pdfDir, RestoreOutput.PdfEach);
        try
        {
            Pump(() => entered.IsSet);
            vm.Cancel();
        }
        finally { release.Set(); }
        Wait(export);
        Eq(2, pdf.BuildCalls, "third build is never issued");
        Eq(2, vm.ExportedFiles.Count, "cancel while Build runs records its completed publication");
        True(vm.ExportedFiles.All(file => worker.Inspect(file).Pages == 1), "both PDFs open");
        True(!File.Exists(Path.Combine(pdfDir, "part3_restored.pdf")), "third PDF absent");
        Eq(0L, vm.RetouchBudget.Usage.Work, "PDF workspace returned");
        CheckTextPartialExport(vm);
    }

    private sealed class RestoreOcrFake(string preset = OcrSettings.LeafDefaultPreset) : IRestoreOcr
    {
        public string DefaultPreset => ReadPreset();
        public Func<string> ReadPreset { get; set; } = () => preset;
        public Func<byte[], string, CancellationToken, OcrResult> Run { get; set; } = (_, _, _) => OcrLines("SCAN 2026");
        public Func<string, IReadOnlyList<string>?> Diagnose { get; set; } = _ => null;
        public int Calls;
        public OcrResult Recognize(byte[] png, string languages, CancellationToken beforeSend)
        {
            beforeSend.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Calls);
            return Run(png, languages, beforeSend);
        }
        public IReadOnlyList<string>? MissingLanguages(string languages) => Diagnose(languages);
    }

    private static OcrResult OcrLines(params string[] lines) => new(0, 0, lines.Select(s => new OcrLine(s, [], [], 1)).ToArray());
    private static string OcrLabel(string languages) => RestoreViewModel.RecognitionPresets.Single(p => p.Languages == languages).Label;
    private static void HoldOcrGate(ManualResetEventSlim entered, ManualResetEventSlim release)
    {
        entered.Set();
        if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("test gate timed out");
    }

    private static void TextAccessibility(Window window, RestorePage page, RestoreDoc doc, bool english)
    {
        var vm = page.ViewModel;
        vm.Ocr = new RestoreOcrFake();
        Wait(vm.LoadRecognitionPreset());
        ChooseResult(vm, doc);
        var tool = Named<Button>(page, R.ExtractText);
        tool.Focus(NavigationMethod.Tab);
        Press(window, InputKey.Space, PhysicalKey.Space);
        var rail = Named<ActionRail>(page, R.Rail);
        Eq(R.RailText, rail.ExpandedIndex, "extract tool opens the text segment");
        var names = new (string Id, string Zh, string En)[]
        {
            (R.ExtractText, "文字提取", "Extract text"), (R.RecognitionLanguage, "辨識語言", "Recognition language"),
            (R.Recognize, "開始辨識", "Recognize text"), (R.RecognizedText, "辨識結果", "Recognized text"),
            (R.CopyText, "複製文字", "Copy text"), (R.SaveText, "儲存文字檔", "Save text file"),
            (R.CloseText, "關閉辨識結果", "Close recognized text"),
        };
        foreach (var (id, zh, en) in names)
        {
            var control = Named<Control>(page, id);
            string label = english ? en : zh;
            Eq(label, ControlAutomationPeer.CreatePeerForElement(control)!.GetName(), id + " UIA name");
            if (id is R.ExtractText or R.CloseText) Eq(label, ToolTip.GetTip(control), id + " tooltip");
        }
        var language = Named<ComboBox>(page, R.RecognitionLanguage);
        var recognize = Named<Button>(page, R.Recognize);
        Pump(() => rail.OptionsWidth(R.RailText) >= rail.Segments[R.RailText].Options.DesiredSize.Width - 1);
        True(BoxIn(rail, page).Right <= page.Bounds.Width && BoxIn(recognize, page).Right <= page.Bounds.Width,
            "text options fit at the test viewport width");

        var live = ControlAutomationPeer.CreatePeerForElement(Named<RestoreStatusRegion>(page, R.StatusText))!;
        var announcements = new List<string>();
        live.PropertyChanged += (_, e) =>
        {
            if (e.Property == AutomationElementIdentifiers.NameProperty && e.NewValue is string message) announcements.Add(message);
        };
        recognize.Focus(NavigationMethod.Tab);
        Press(window, InputKey.Enter, PhysicalKey.Enter);
        Pump(() => vm.RecognizedText is not null && !vm.Busy);
        var result = Named<TextBox>(page, R.RecognizedText);
        True(result.IsReadOnly && result.IsEffectivelyVisible, "recognized text pane opens and is read only");
        Eq(english ? "Traditional Chinese + English" : OcrSettings.LeafDefaultPreset,
            ControlAutomationPeer.CreatePeerForElement(result)!.GetHelpText(), "pane identifies language");
        Eq(english ? "Recognizing text.|Text recognition complete." : "正在辨識文字。|文字辨識完成。",
            string.Join("|", announcements), "each OCR state announces once");
        True(ReferenceEquals(Focused(window), recognize), "announcements leave the recognize button focused");
        TabRetouch(window, page, [R.Rail, R.RecognitionLanguage, R.Recognize, R.RecognizedText, R.CopyText, R.SaveText, R.CloseText, R.Rectify, R.Export]);
        result.Focus(NavigationMethod.Tab);
        Press(window, InputKey.Escape, PhysicalKey.Escape);
        True(!result.IsEffectivelyVisible && tool.IsFocused, "Esc closes the text pane and returns to extract tool");
        True(language.IsEffectivelyVisible, "closing the pane leaves the segment open");
        Press(window, InputKey.Escape, PhysicalKey.Escape);
        Eq(-1, rail.ExpandedIndex, "next Esc collapses the rail");

        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var fake = (RestoreOcrFake)vm.Ocr!;
        fake.Run = (_, _, _) => { HoldOcrGate(entered, release); return OcrLines("late reply"); };
        announcements.Clear();
        OpenRecognition(page, window);
        Press(window, InputKey.Enter, PhysicalKey.Enter);
        try
        {
            Pump(() => entered.IsSet && page.CancelButton.IsEffectivelyVisible);
            True(!recognize.IsEffectivelyEnabled && page.CancelButton.IsFocused,
                "starting OCR disables Recognize and moves focus to Cancel within Restore");
            TabRetouch(window, page, [R.RecognizedText, R.CloseText, R.Cancel]);
            result.Focus(NavigationMethod.Tab);
            Press(window, InputKey.Escape, PhysicalKey.Escape);
            True(result.IsEffectivelyVisible && vm.CanOutputText && !vm.CanRecognize, "first Esc cancels while keeping the old pane available");
            True(!recognize.IsEffectivelyEnabled && language.IsFocused,
                "Esc from the pane keeps Recognize disabled and returns focus to the text options while the call drains");
            Press(window, InputKey.Escape, PhysicalKey.Escape);
            True(!result.IsEffectivelyVisible && tool.IsFocused, "second Esc closes the pane while the cancelled call drains");
        }
        finally { release.Set(); }
        Pump(() => vm.CanRecognize);
        True(recognize.IsEffectivelyEnabled, "Recognize is enabled after the cancelled call drains");
        Eq(english ? "Previous result. Recognizing again.|Recognition cancelled. Waiting for the service.|Ready to recognize again."
            : "上次結果，正在重新辨識。|辨識已取消，等待服務完成。|可以重新辨識。", string.Join("|", announcements),
            "rerun, cancellation and retry each announce once");

        entered.Reset();
        release.Reset();
        OpenRecognition(page, window);
        Press(window, InputKey.Enter, PhysicalKey.Enter);
        try
        {
            Pump(() => entered.IsSet);
            var outside = Named<ActionRail>(page, R.Rail);
            outside.Select(R.RailLight);
            True(outside.Focus(NavigationMethod.Tab), "focus outside the text segment before cancelling");
            Press(window, InputKey.Escape, PhysicalKey.Escape);
            True(!recognize.IsEffectivelyEnabled && outside.IsFocused && !vm.RecognitionActive,
                "Esc outside the text controls cancels without moving focus");
        }
        finally { release.Set(); }
        Pump(() => vm.CanRecognize);

        using var unavailable = new RestoreViewModel(Ui, () => null, () => null);
        var absent = new RestorePage(unavailable, Ui, "Restore");
        var content = (Control)absent.Content!;
        True(!content.GetVisualDescendants().OfType<Control>().Any(c => c.Name == R.ExtractText || c.Name == R.RecognizedText) &&
            !Named<ActionRail>(content, R.Rail).Segments.Any(s => s.Id == "text"), "null OCR removes the feature");
    }

    private static void T162RestoreText()
    {
        var (window, shell, view, page) = OpenRestore();
        try
        {
            var vm = page.ViewModel;
            foreach (string preset in new[] { "", "unknown" }.Concat(OcrSettings.Presets.Where(p => !OcrSettings.RunsInLeaf(p)).Select(p => p.Label)))
            {
                using var fallback = new RestoreViewModel(Ui, () => null, () => null) { Ocr = new RestoreOcrFake(preset) };
                Wait(fallback.LoadRecognitionPreset());
                Eq("chi_tra+eng", fallback.RecognitionPreset.Languages, "Leaf fallback for unsupported setting");
            }
            using (var saved = new RestoreViewModel(Ui, () => null, () => null) { Ocr = new RestoreOcrFake(OcrLabel("eng")) })
            {
                Wait(saved.LoadRecognitionPreset());
                Eq("eng", saved.RecognitionPreset.Languages, "supported saved preset used");
            }
            using (var retry = new RestoreViewModel(Ui, () => null, () => null))
            {
                int presetReads = 0;
                var intermittent = new RestoreOcrFake
                {
                    ReadPreset = () => Interlocked.Increment(ref presetReads) == 1
                        ? throw new IOException("test preset read failed") : OcrLabel("eng"),
                    Run = (_, language, _) => language == "eng" ? OcrLines("PAGE 42") : throw new AlgoException("OCR_FAILED"),
                };
                retry.Ocr = intermittent;
                ChooseResult(retry, RetouchDocument(retry, RgbaImage.Filled(64, 48, 255, 255, 255), "ocr-preset-retry"));
                Wait(retry.RecognizeText());
                Eq(Ui("restore.ocr.failed"), retry.Status, "failed preset read reports an error");
                Eq(0, intermittent.Calls, "failed preset read sends no OCR command");
                Wait(retry.RecognizeText());
                Eq(2, presetReads, "next recognition reads the preset again");
                Eq(1, intermittent.Calls, "successful retry sends one OCR command");
                Eq("PAGE 42", retry.RecognizedText?.Text, "retry uses the loaded preset and commits text");
            }

            const string expected = " 繁體中文\n  English  words ";
            var fake = new RestoreOcrFake();
            vm.Ocr = fake;
            Wait(vm.LoadRecognitionPreset());
            Wait(vm.RecognizeText());
            Eq(Ui("restore.retouch.correctFirst"), vm.Status, "a corrected image is required");
            var image = RgbaImage.Filled(2600, 1040, 224, 229, 236);
            FillRetouch(image, new(500, 500, 20, 20), 44);
            image.Data[3] = 0;
            image.Data[7] = 127;
            var doc = RetouchDocument(vm, image, "ocr-pixels");
            var other = RetouchDocument(vm, RgbaImage.Filled(64, 48, 220, 223, 228), "ocr-other");
            ChooseResult(vm, doc);
            Wait(vm.SetLight(LightMode.Gray));
            True(vm.AddRegion(new(498, 498, 24, 24)), "draft selection");
            Wait(vm.RecognizeText());
            Eq(Ui("restore.retouch.pendingFirst"), vm.Status, "pending regions must be applied or cleared");
            Eq(0, fake.Calls, "preconditions prevent a request");
            Wait(vm.ApplyRemoval());
            True(doc.Retouch.CanUndo && doc.Light == LightMode.Gray, "OCR fixture uses a patched and relit image");
            var reference = RetouchPixels(doc);
            byte[]? png = null;
            string? languages = null;
            fake.Run = (bytes, code, _) =>
            {
                png = bytes;
                languages = code;
                return OcrLines(" 繁體中文", "　 \t", "  English  words ");
            };
            OpenRecognition(page, window);
            Press(window, InputKey.Enter, PhysicalKey.Enter);
            Pump(() => vm.CanOutputText);
            Eq("chi_tra+eng", languages, "send service languages, not display label");
            var decoded = ImageIo.Decode(png!);
            Eq((2000, 800), (decoded.Width, decoded.Height), "OCR cap and aspect ratio");
            var pixels = new byte[decoded.Data.Length];
            for (int y = 0; y < decoded.Height; y++)
            for (int x = 0; x < decoded.Width; x++)
            {
                int from = ((int)((y + 0.5) * 1.3) * reference.Width + (int)((x + 0.5) * 1.3)) * 4;
                int to = (y * decoded.Width + x) * 4;
                int alpha = reference.Data[from + 3];
                for (int c = 0; c < 3; c++) pixels[to + c] = (byte)((reference.Data[from + c] * alpha + 255 * (255 - alpha) + 127) / 255);
                pixels[to + 3] = 255;
            }
            True(decoded.Data.AsSpan().SequenceEqual(pixels), "OCR PNG matches every patched/lightened pixel over white");
            Eq(expected, Named<TextBox>(page, R.RecognizedText).Text, "pane keeps LF and original spaces");
            CheckOcrClipboard(window, page, expected);
            var original = vm.RecognizedText!;
            string folder = NewDir("ocr-text-bytes");
            string first = Path.Combine(folder, "ocr-pixels_doc1.txt");
            File.WriteAllBytes(first, [0x31, 0x32, 0x33]);
            Wait(vm.SaveRecognizedText(folder, original));
            True(File.ReadAllBytes(first).SequenceEqual(new byte[] { 0x31, 0x32, 0x33 }), "existing text file is retained");
            True(File.ReadAllBytes(Path.Combine(folder, "ocr-pixels_doc1 (2).txt")).SequenceEqual(Encoding.UTF8.GetBytes(expected)),
                "published text is byte-exact UTF-8 without BOM with LF");

            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            foreach (string outcome in new[] { "error", "cancel", "empty" })
            {
                entered.Reset();
                release.Reset();
                fake.Run = (_, _, _) =>
                {
                    HoldOcrGate(entered, release);
                    return outcome == "error" ? throw new AlgoException("OCR_FAILED") : OcrLines(" \t ", "　");
                };
                var rerun = vm.RecognizeText();
                try
                {
                    Pump(() => entered.IsSet);
                    Eq(expected, Named<TextBox>(page, R.RecognizedText).Text, "old matching text stays visible during rerun");
                    Eq(Ui("restore.ocr.rerunning"), vm.Status, "rerun status");
                    True(!Named<Button>(page, R.CopyText).IsEnabled && !Named<Button>(page, R.SaveText).IsEnabled, "rerun disables both outputs");
                    if (outcome == "error")
                    {
                        var pane = Named<TextBox>(page, R.RecognizedText);
                        var clipboard = window.Clipboard!;
                        Wait(clipboard.SetTextAsync("sentinel"));
                        pane.Focus(NavigationMethod.Tab);
                        pane.SelectAll();
                        Press(window, InputKey.C, PhysicalKey.C, RawInputModifiers.Control);
                        var read = clipboard.TryGetTextAsync();
                        Wait(read);
                        Eq("sentinel", read.GetAwaiter().GetResult(), "selection copy also waits for the rerun");
                    }
                    if (outcome == "cancel") vm.Cancel();
                }
                finally { release.Set(); }
                Wait(rerun);
                if (outcome == "empty")
                {
                    True(vm.RecognizedText is null && !vm.CanOutputText, "blank success clears prior text");
                    Eq(Ui("restore.ocr.empty"), vm.Status, "blank success status");
                }
                else True(ReferenceEquals(original, vm.RecognizedText) && vm.CanOutputText, "cancel/failure retains old text and restores output");
            }

            fake.Run = (bytes, code, _) => { png = bytes; languages = code; return OcrLines(expected); };
            Wait(vm.RecognizeText());
            original = vm.RecognizedText!;
            ChooseResult(vm, other);
            True(vm.RecognizedText is null && !vm.CanOutputText, "different document cannot output prior text");
            Wait(vm.SaveRecognizedText(folder, original));
            Eq(2, Directory.GetFiles(folder).Length, "changed document invalidates pending picker output");
            Wait(vm.RecognizeText());
            decoded = ImageIo.Decode(png!);
            Eq((64, 48), (decoded.Width, decoded.Height), "small image is not enlarged");
            ChooseResult(vm, doc);
            Eq(expected, vm.RecognizedText?.Text, "returning to same document and key restores its result");
            vm.ChooseRecognitionPreset(OcrLabel("eng"));
            True(!vm.CanOutputText && vm.RecognizedText is null, "changed language hides prior text");
            shell.SetLanguage(ShellText.En);
            Pump(() => view.CurrentPage is RestorePage { English: true });
            Eq("eng", vm.RecognitionPreset.Languages, "interface language keeps OCR choice");
            Wait(vm.RecognizeText());
            Eq("eng", languages, "English code remains unchanged by localization");
            vm.ChooseRecognitionPreset(OcrSettings.LeafDefaultPreset);
            True(vm.RecognizedText is null, "document retains only the latest successful result");
            Wait(vm.RecognizeText());
            Wait(vm.UndoRemoval());
            True(!vm.CanOutputText && doc.TextResult is null, "undo invalidates the version");
            Wait(vm.RecognizeText());
            Wait(vm.RedoRemoval());
            True(!vm.CanOutputText, "redo cannot revive prior text");
            Wait(vm.RecognizeText());
            Wait(vm.SetLight(LightMode.Original));
            True(!vm.CanOutputText, "relighting invalidates text immediately");
        }
        finally { Close(window, shell); }
    }

    private static void OpenRecognition(RestorePage page, Window window)
    {
        Named<Button>(page, R.ExtractText).Focus(NavigationMethod.Tab);
        Press(window, InputKey.Space, PhysicalKey.Space);
        Named<Button>(page, R.Recognize).Focus(NavigationMethod.Tab);
    }

    private static void CheckOcrClipboard(Window window, RestorePage page, string expected)
    {
        Named<Button>(page, R.CopyText).Focus(NavigationMethod.Tab);
        Press(window, InputKey.Space, PhysicalKey.Space);
        var read = window.Clipboard!.TryGetTextAsync();
        Wait(read);
        Eq(expected, read.GetAwaiter().GetResult(), "clipboard holds full LF result");
    }

    private static void T163RestoreOcrCancellation()
    {
        var (window, shell, view, page) = OpenRestore();
        try
        {
            var vm = page.ViewModel;
            var image = RgbaImage.Filled(120, 90, 239, 238, 232);
            var doc = RetouchDocument(vm, image, "cancel-ocr");
            var other = RetouchDocument(vm, image, "cancel-ocr-other");
            ChooseResult(vm, doc);
            var fake = new RestoreOcrFake();
            vm.Ocr = fake;
            Wait(vm.RecognizeText());
            var old = vm.RecognizedText;
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var queued = new ManualResetEventSlim();

            vm.WriteRecognitionPng = (_, _, _, _) => HoldOcrGate(entered, release);
            var preparing = vm.RecognizeText();
            try
            {
                Pump(() => entered.IsSet);
                vm.Cancel();
                True(!vm.Busy && !vm.CanRecognize && vm.CanOutputText, "cancel promptly restores output while work drains");
            }
            finally { release.Set(); }
            Wait(preparing);
            Eq(1, fake.Calls, "preparation cancellation sent zero requests beyond the seed request");
            vm.WriteRecognitionPng = null;

            entered.Reset();
            release.Reset();
            vm.RecognitionCommitQueued = queued.Set;
            fake.Run = (_, _, _) => { HoldOcrGate(entered, release); return OcrLines("discard this queued reply"); };
            var preCommit = vm.RecognizeText();
            Pump(() => entered.IsSet);
            release.Set();
            True(queued.Wait(TimeSpan.FromSeconds(5)), "reply queued before the dispatcher resumes");
            vm.Cancel();
            Eq(Ui("restore.ocr.cancelWaiting"), vm.Status, "cancel before UI publication has immediate feedback");
            Wait(preCommit);
            True(ReferenceEquals(old, vm.RecognizedText), "reply already queued cannot commit after cancel");
            Eq(Ui("restore.ocr.ready"), vm.Status, "discarded reply only releases retry");
            vm.RecognitionCommitQueued = null;

            foreach (string late in new[] { "success", "OCR_FAILED", "WORKER_TIMEOUT" })
            {
                entered.Reset();
                release.Reset();
                fake.Run = (_, _, _) =>
                {
                    HoldOcrGate(entered, release);
                    return late == "success" ? OcrLines("late") : throw new AlgoException(late);
                };
                var sent = vm.RecognizeText();
                try
                {
                    Pump(() => entered.IsSet);
                    if (late == "success") vm.Select(other);
                    else shell.Navigate("home");
                    Eq(Ui("restore.ocr.cancelWaiting"), vm.Status, "changing document or leaving cancels immediately");
                    True(!vm.Busy && !vm.CanRecognize, "no second recognition while the first service call runs");
                    Wait(vm.RecognizeText());
                }
                finally { release.Set(); }
                Wait(sent);
                True(ReferenceEquals(doc.TextResult, old), "late success, error and timeout preserve prior result");
                Eq(Ui("restore.ocr.ready"), vm.Status, "late reply cannot show its own outcome");
                if (late == "success") True(ReferenceEquals(vm.SelectedDoc, other) && vm.RecognizedText is null, "reply cannot select old document");
                else
                {
                    True(view.CurrentPage is not RestorePage, "reply cannot navigate back to restore");
                    shell.Navigate(ShellViewModel.RestoreKey);
                    Pump(() => view.CurrentPage is RestorePage);
                }
                ChooseResult(vm, doc);
            }
            Eq(5, fake.Calls, "cancelled recognition commands each reached the fake at most once");

            var errors = new (string Code, string Key, IReadOnlyList<string>? Missing, string? Arg)[]
            {
                ("ALGO_NOT_RUNNING", "unavailable", null, null), ("ALGO_NOT_INSTALLED", "unavailable", null, null),
                ("ALGO_DEPENDENCY_MISSING", "unavailable", null, null), ("OCR_UNAVAILABLE", "tesseract", null, null),
                ("OCR_LANGUAGE_MISSING", "missing", new[] { "chi_tra" }, "chi_tra"),
                ("OCR_LANGUAGE_MISSING", "checkLanguages", null, "chi_tra+eng"),
                ("OCR_LANGUAGE_MISSING", "checkLanguages", [], "chi_tra+eng"),
                ("OCR_FAILED", "failed", null, null), ("WORKER_TIMEOUT", "timeout", null, null),
            };
            foreach (string lang in new[] { ShellText.Zh, ShellText.En })
            {
                shell.SetLanguage(lang);
                Pump(() => view.CurrentPage is RestorePage current && current.English == (lang == ShellText.En));
                foreach (var (code, key, missing, arg) in errors)
                {
                    int diagnostics = 0;
                    fake.Run = (_, _, _) => throw new AlgoException(code);
                    fake.Diagnose = languages =>
                    {
                        Eq("chi_tra+eng", languages, "diagnose the sent language code");
                        diagnostics++;
                        return missing;
                    };
                    Wait(vm.RecognizeText());
                    string wording = ShellText.Get(lang, "restore.ocr." + key);
                    Eq(arg is null ? wording : string.Format(wording, arg), vm.Status, "localized message for " + code);
                    Eq(code == "OCR_LANGUAGE_MISSING" ? 1 : 0, diagnostics, "only language errors probe packs");
                    Eq("chi_tra+eng", vm.RecognitionPreset.Languages, "error leaves preset alone");
                }
            }

            CheckSharedRestoreService(vm);
        }
        finally { Close(window, shell); }
    }

    private static void CheckSharedRestoreService(RestoreViewModel vm)
    {
        Eq(TimeSpan.FromSeconds(150), ShellRestoreOcr.ReplyTimeout, "Restore OCR reply timeout");
        string gates = NewDir("restore-ocr-gates");
        string appHost = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
        string? previous = Environment.GetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES");
        Environment.SetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES", gates);
        FakeOcrAnswer(gates);
        try
        {
        using var host = new PythonService([appHost, "--restore-ocr-worker", gates], NewDir("restore-fake-service"), TimeSpan.FromSeconds(1));
        host.EnsureStarted();
        var adapter = new ShellRestoreOcr(() => host, () => OcrSettings.LeafDefaultPreset, () => null, _ => new HashSet<string>())
        {
            Send = (h, png, languages, timeout, cancel, layout) =>
                new AlgoOps(h).Ocr(png, languages, timeout, cancel, layout, appHost),
        };
        using var ready = new ManualResetEventSlim();
        var observed = new RestoreOcrFake { Run = (png, languages, cancel) => { ready.Set(); return adapter.Recognize(png, languages, cancel); } };
        vm.Ocr = observed;
        Wait(vm.LoadRecognitionPreset());
        bool Reached(string name) => File.Exists(Path.Combine(gates, name + ".entered"));
        void Release(string name) => File.WriteAllText(Path.Combine(gates, name + ".release"), "release");

        var occupying = Task.Run(() => host.Call("ping", new JsonObject { ["Gate"] = "occupying" }, TimeSpan.FromSeconds(15)));
        Pump(() => Reached("occupying"));
        var waiting = vm.RecognizeText();
        try
        {
            Pump(() => ready.IsSet);
            var entering = Stopwatch.StartNew();
            Pump(() => entering.ElapsedMilliseconds >= 100);
            vm.Cancel();
            True(!vm.CanRecognize && !waiting.IsCompleted, "prepared payload is queued behind the shared lock");
        }
        finally { Release("occupying"); }
        Wait(Task.WhenAll(waiting, occupying));
        occupying.GetAwaiter().GetResult();
        Eq(0, FakeOcrCalls(gates), "cancelled queued OCR never reached Tesseract");
        True(!host.SentCommands.Contains("ocr") && !host.SentCommands.Contains("ocr-region"), "cancelled queued OCR never reached the service");
        Eq(0, NativeOcrStagedFiles(), "cancelled queue cleans isolated payload");
        vm.Ocr = adapter;
        Wait(vm.LoadRecognitionPreset());

        int? initialPid = host.ProcessId;
        File.WriteAllText(Path.Combine(gates, "hold-ocr"), "hold");
        File.WriteAllText(Path.Combine(gates, "mark-120x100"), "peer-1.entered");
        File.WriteAllText(Path.Combine(gates, "mark-300x140"), "peer-2.entered");
        byte[] regionPng = TestPng(240, 200, "region peer");
        byte[] pagePng = TestPng(300, 140, "page peer");
        var inFlight = vm.RecognizeText();
        var peers = Array.Empty<Task>();
        try
        {
            Pump(() => File.Exists(Path.Combine(gates, "ocr-entered")));
            Eq("chi_tra+eng", File.ReadAllText(Path.Combine(gates, "ocr-entered")), "Tesseract receives the preset code");
            vm.Cancel();
            var commands = new[] { "enhance", "ocr-region", "ocr" };
            peers = commands.Select((command, index) => Task.Run(() =>
            {
                File.WriteAllText(Path.Combine(gates, "peer-start-" + index), "started");
                if (command == "enhance")
                    host.Call(command, new JsonObject { ["Peer"] = index }, TimeSpan.FromSeconds(10));
                else if (command == "ocr-region")
                    new AlgoOps(host).OcrRegionLines(regionPng, (0.5, 0.5, 0.5, 0.5),
                        OcrSettings.LeafDefaultPreset, TimeSpan.FromSeconds(10), tesseractPath: appHost);
                else
                    new AlgoOps(host).Ocr(pagePng, "chi_tra+eng", TimeSpan.FromSeconds(10), tesseractPath: appHost);
            })).ToArray();
            var elapsed = Stopwatch.StartNew();
            var heartbeat = new RestoreHeartbeat();
            Pump(() => elapsed.ElapsedMilliseconds >= 1200 && Directory.GetFiles(gates, "peer-start-*").Length == 3);
            var sample = heartbeat.Stop();
            True(sample.Gap < 1500 && sample.Delay < 1500, "UI stays responsive while peers share a gated OCR call");
            True(!inFlight.IsCompleted && !vm.CanRecognize, "Restore OCR uses a longer timeout than the host's one-second default");
            True(!commands.Select((_, index) => Reached("peer-" + index)).Any(x => x), "①③④ commands wait outside the service until ⑥ replies");
        }
        finally { File.WriteAllText(Path.Combine(gates, "ocr-release"), "release"); }
        Wait(Task.WhenAll(peers.Append(inFlight)));
        foreach (var peer in peers) peer.GetAwaiter().GetResult();
        True(Enumerable.Range(0, 3).All(i => Reached("peer-" + i)), "each waiting peer finishes");
        Eq(2, FakeOcrCalls(gates) - FakeOcrCalls(gates, "120x100"), "exactly one ⑥ and one ④ OCR reached Tesseract");
        Eq(1, host.SentCommands.Count(c => c == "enhance"), "① sent once");
        Eq(1, FakeOcrCalls(gates, "120x100"), "③ reached Tesseract once");
        Eq(0, host.SentCommands.Count(c => c == "ocr" || c == "ocr-region"), "service received no OCR commands");
        Eq(initialPid, host.ProcessId, "cancel does not kill or replace the service");
        Eq(0, NativeOcrStagedFiles(), "after the reply the staged PNG is gone");
        }
        finally { Environment.SetEnvironmentVariable("LEAF_FAKE_TESSERACT_GATES", previous); }
    }

    // Isolated stand-in using the real AlgoHost framing and job. Files gate replies without changing the host contract.
    private static int RestoreOcrWorker(string root, string gates)
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        var header = new byte[4];
        while (input.ReadAtLeast(header, 4, throwOnEndOfStream: false) == 4)
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (size is <= 0 or > AlgoHost.MaxRequest) return 2;
            var body = new byte[size];
            input.ReadExactly(body);
            var request = JsonNode.Parse(body)!;
            var reply = new JsonObject { ["version"] = 2, ["id"] = (long)request["Id"]!, ["status"] = "OK" };
            string? gate = (string?)request["Gate"];
            switch ((string?)request["Command"])
            {
                case "version": reply["worker"] = "algo"; reply["protocol"] = 2; break;
                case "ping": reply["pong"] = true; break;
                case "ocr" when request["Peer"] is null:
                    gate = "restore";
                    string image = Path.Combine(root, (string)request["Image"]!);
                    if (!File.Exists(image)) return 3;
                    break;
            }
            if (request["Peer"] is { } peer)
                File.WriteAllText(Path.Combine(gates, "peer-" + (int)peer + ".entered"), "received");
            if (gate is not null)
            {
                File.WriteAllText(Path.Combine(gates, gate + ".entered"), (string?)request["Languages"] ?? "received");
                var timeout = Stopwatch.StartNew();
                while (!File.Exists(Path.Combine(gates, gate + ".release")))
                {
                    if (timeout.Elapsed.TotalSeconds > 15) return 4;
                    Thread.Sleep(10);
                }
            }
            var response = JsonSerializer.SerializeToUtf8Bytes(reply);
            BinaryPrimitives.WriteInt32LittleEndian(header, response.Length);
            output.Write(header);
            output.Write(response);
            output.Flush();
        }
        return 0;
    }

    private static void CheckOcrBudget(RestoreViewModel vm, RestoreDoc twelveMp, RestoreDoc huge)
    {
        var fake = new RestoreOcrFake();
        vm.Ocr = fake;
        var runs = new List<(double Gap, double Delay)>();
        foreach (var doc in new[] { twelveMp, huge })
        {
            ChooseResult(vm, doc);
            int longSide = 0;
            fake.Run = (png, _, _) =>
            {
                var decoded = ImageIo.Decode(png);
                longSide = Math.Max(decoded.Width, decoded.Height);
                return OcrLines("budget fixture");
            };
            for (int trial = 0; trial < 5; trial++)
            {
                longSide = 0;
                var heartbeat = new RestoreHeartbeat();
                Wait(vm.RecognizeText());
                runs.Add(heartbeat.Stop());
                Eq(2000, longSide, "large document reaches service with bounded resolution");
                Eq(0L, vm.RetouchBudget.OcrUsage.Work, "OCR workspace returned after success");
            }
        }

        var noise = new RgbaImage(2000, 2000);
        new Random(48).NextBytes(noise.Data);
        for (int i = 3; i < noise.Data.Length; i += 4) noise.Data[i] = 255;
        var noiseDoc = RetouchDocument(vm, noise, "ocr-noise");
        ChooseResult(vm, noiseDoc);
        var sides = new List<int>();
        int receivedSide = 0;
        fake.Run = (png, _, _) => { receivedSide = ImageIo.Decode(png).Width; return OcrLines("retry fixture"); };
        vm.WriteRecognitionPng = (image, stream, side, cancel) =>
        {
            sides.Add(side);
            ImageIo.EncodeOcrPng(image, stream, side, cancel);
        };
        int calls = fake.Calls;
        Wait(vm.RecognizeText());
        Eq("2000,1600", string.Join(",", sides), "oversized PNG retries once at 1600 px");
        Eq(calls + 1, fake.Calls, "only successful retry reaches OCR: " + vm.Status);
        Eq(1600, receivedSide, "service got the smaller image");

        sides.Clear();
        var block = new byte[128 * 1024];
        vm.WriteRecognitionPng = (_, stream, side, _) =>
        {
            sides.Add(side);
            for (int i = 0; i <= 64; i++) stream.Write(block);
        };
        Wait(vm.RecognizeText());
        Eq("2000,1600", string.Join(",", sides), "second overflow leaves no third attempt");
        Eq(calls + 1, fake.Calls, "double overflow sends zero commands");
        Eq(Ui("restore.err.RESTORE_MEMORY_LIMIT"), vm.Status, "double overflow explains memory limit");
        Eq((0L, 0L), (vm.RetouchBudget.OcrUsage.Work, vm.RetouchBudget.OcrUsage.Png), "both workspace counters return on refusal");

        vm.WriteRecognitionPng = null;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        fake.Run = (_, _, _) => { HoldOcrGate(entered, release); throw new AlgoException("OCR_FAILED"); };
        var pending = vm.RecognizeText();
        try
        {
            Pump(() => entered.IsSet);
            True(vm.RetouchBudget.OcrUsage.Png > 0, "sent call retains tracked PNG bytes");
            vm.Cancel();
        }
        finally { release.Set(); }
        Wait(pending);
        Eq((0L, 0L), (vm.RetouchBudget.OcrUsage.Work, vm.RetouchBudget.OcrUsage.Png), "cancelled late failure releases both budgets");
        var usage = vm.RetouchBudget.OcrUsage;

        var budget = vm.RetouchBudget;
        ChooseResult(vm, twelveMp);
        long resident = budget.Usage.Resident;
        True(resident >= RestoreRetouchBudget.ResidentLimit * 9 / 10, $"resident usage is close to its limit ({resident} bytes)");
        True(twelveMp.Retouch.History.Bytes > 4 * 1024 * 1024, "fixture has resident patch history");
        fake.Run = (png, _, _) => { receivedSide = ImageIo.Decode(png).Width; return OcrLines("resident fixture"); };
        using (budget.ReserveOcr(RestoreRetouchBudget.OcrLimit - 12 * 1024 * 1024))
        {
            var before = budget.OcrUsage;
            calls = fake.Calls;
            Wait(vm.RecognizeText());
            Eq(calls + 1, fake.Calls, "OCR completes without reserving resident history again");
            Eq(2000, receivedSide, "resident history does not force a smaller encoding");
            Eq("resident fixture", vm.RecognizedText?.Text, "new text is committed at near-limit resident usage");
            Eq((before.Work, before.Png), (budget.OcrUsage.Work, budget.OcrUsage.Png), "OCR returns to the prior reservation");
            Eq(resident, budget.Usage.Resident, "resident usage stays constant");
        }

        ChooseResult(vm, noiseDoc);
        foreach (bool failRetry in new[] { false, true })
        {
            sides.Clear();
            calls = fake.Calls;
            vm.WriteRecognitionPng = (image, stream, side, cancel) =>
            {
                sides.Add(side);
                if (side == RestoreViewModel.OcrMaxSide || failRetry)
                {
                    // The encoder already holds a lease, so this request exceeds the OCR workspace.
                    using var pressure = budget.ReserveOcr(RestoreRetouchBudget.OcrLimit);
                }
                ImageIo.EncodeOcrPng(image, stream, side, cancel);
            };
            Wait(vm.RecognizeText());
            Eq("2000,1600", string.Join(",", sides), "workspace exhaustion retries once at 1600 px");
            Eq(calls + (failRetry ? 0 : 1), fake.Calls, "only a successful workspace retry reaches the service");
            if (failRetry) Eq(Ui("restore.err.RESTORE_MEMORY_LIMIT"), vm.Status, "two workspace refusals explain the memory limit");
            else Eq(1600, receivedSide, "service got the smaller image after workspace refusal");
            Eq((0L, 0L), (budget.OcrUsage.Work, budget.OcrUsage.Png), "workspace retry releases both budgets");
        }
        vm.WriteRecognitionPng = null;

        True(usage.PeakWork <= RestoreRetouchBudget.OcrLimit && usage.PeakPng <= RestoreRetouchBudget.OcrPngLimit, "both OCR limits enforced");
        True(budget.OcrUsage.PeakWork <= RestoreRetouchBudget.OcrLimit &&
            budget.OcrUsage.PeakPng <= RestoreRetouchBudget.OcrPngLimit, "OCR limits hold under workspace pressure");
        True(runs.All(t => t.Gap < 1500 && t.Delay < 1500), "both large OCR images keep UI response intervals below 1.5s");
        Measurements["t165_ocr_peak_bytes"] = usage.PeakWork;
        Measurements["t165_ocr_png_peak_bytes"] = usage.PeakPng;
        Measurements["t165_ocr_ui_gap_ms"] = runs.Select(t => t.Gap).ToArray();
        Measurements["t165_ocr_ui_delay_ms"] = runs.Select(t => t.Delay).ToArray();
    }

    private static void CheckTextPartialExport(RestoreViewModel vm)
    {
        vm.Ocr = new RestoreOcrFake { Run = (_, _, _) => OcrLines("第一行", " second line ") };
        Wait(vm.RecognizeText());
        var result = vm.RecognizedText ?? throw new InvalidOperationException("text export fixture");
        string folder = NewDir("restore-partial-text");
        string existing = Path.Combine(folder, "part1_doc1.txt");
        File.WriteAllText(existing, "existing file");
        string hash = Sha(existing);
        foreach (bool cancel in new[] { true, false })
        {
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            vm.WriteTextFile = (_, stream, _) =>
            {
                stream.Write("staged"u8);
                HoldOcrGate(entered, release);
                if (!cancel) throw new IOException("synthetic text I/O failure");
            };
            var save = vm.SaveRecognizedText(folder, result);
            try
            {
                Pump(() => entered.IsSet);
                Eq(1, Directory.GetFiles(folder, "*.tmp").Length, "partial text is staged beside the destination");
                if (cancel) vm.Cancel();
            }
            finally { release.Set(); }
            Wait(save);
            Eq(existing, Directory.GetFiles(folder).Single(), "only existing file remains after a partial write");
            Eq(hash, Sha(existing), "existing text hash survives cancellation and failure");
            Eq(Ui(cancel ? "restore.status.cancelled" : "restore.ocr.saveFailed"), vm.Status, "save reports actual interruption");
        }
        vm.WriteTextFile = null;
        Wait(vm.SaveRecognizedText(folder, result));
        Eq("第一行\n second line ", File.ReadAllText(Path.Combine(folder, "part1_doc1 (2).txt")), "retry publishes under the free name");
        Eq(hash, Sha(existing), "retry leaves existing file intact");
    }

    private static void T167RestoreRealOcr()
    {
        bool measurePerf = Environment.GetEnvironmentVariable("DSP_S48B_OCR_PERF") == "1";
        const string bilingual = "chi_tra+eng";
        if (!measurePerf)
        {
            Measurements["t167_perf_12mp"] = "NOT_RUN";
            Console.WriteLine("T167 12 MP OCR performance NOT_RUN (set DSP_S48B_OCR_PERF=1)");
        }
        // Use the same local resolver as Leaf, with an empty classic settings directory. PATH alone omits
        // standard Windows installations that the real service can use.
        string? executable = OcrSettings.LocateTesseract("", NewDir("restore-real-ocr-settings"), Environment.GetEnvironmentVariable,
            name => OcrProbe("where.exe", name)?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault());
        if (executable is null || OcrProbe(executable, "--version") is not { } version)
        {
            Blocked("eng", "Tesseract executable unavailable");
            Blocked(bilingual, "Tesseract executable unavailable");
            return;
        }
        Measurements["t167_tesseract_version"] = version.Split('\n')[0].Trim();
        if (OcrProbe(executable, "--list-langs") is not { } listed)
        {
            Blocked("eng", "Tesseract language list unavailable");
            Blocked(bilingual, "Tesseract language list unavailable");
            return;
        }
        var installed = listed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '/' or '-')).ToHashSet(StringComparer.Ordinal);
        Measurements["t167_installed_languages"] = installed.Order().ToArray();

        var cases = new[]
        {
            (Language: "eng", First: "SCAN 2026", Second: "PAGE 42", Family: "Arial", FontSize: 94),
            (Language: bilingual, First: "繁體中文", Second: "SCAN 2026", Family: "Microsoft JhengHei", FontSize: 104),
        };
        var ready = cases.Where(c =>
        {
            var missing = OcrSettings.MissingLanguages(c.Language, installed);
            if (missing.Count == 0) return true;
            Blocked(c.Language, "missing language data: " + string.Join(", ", missing));
            return false;
        }).ToArray();
        if (ready.Length == 0) return;
        var command = FakeAlgoCommand(fullProtocol: true);
        using var host = new PythonService(command, NewDir("restore-real-ocr-service"), processes: AlgoHost.ProcessesWithOcr)
        {
            TesseractPath = () => executable,
        };
        var startup = Stopwatch.StartNew();
        host.EnsureStarted();
        if (measurePerf) Measurements["t167_service_cold_start_ms"] = startup.Elapsed.TotalMilliseconds;
        var (window, shell, _, page) = OpenRestore();
        try
        {
            var vm = page.ViewModel;
            var sends = new List<(string Language, TimeSpan Timeout)>();
            vm.Ocr = new ShellRestoreOcr(() => host, () => OcrSettings.LeafDefaultPreset, () => null, _ => installed)
            {
                Send = (service, png, language, timeout, beforeSend, layout) =>
                {
                    sends.Add((language, timeout));
                    Eq<string?>(null, layout, "⑥ keeps the Tk page layout (psm 3)");
                    return new AlgoOps(service).Ocr(png, language, timeout, beforeSend, layout);
                },
            };
            Wait(vm.LoadRecognitionPreset());
            foreach (var (language, first, second, family, fontSize) in ready)
            {
                var image = PrintedRestorePage(first, second, family, fontSize);
                ChooseResult(vm, RetouchDocument(vm, image, "ocr-printed"));
                vm.ChooseRecognitionPreset(OcrLabel(language));
                string expected = first + "\n" + second;
                double elapsed = RecognizePrinted(language);
                Eq(expected, vm.RecognizedText?.Text, "two synthesized lines recognized in order: " + language + " / " + vm.Status);
                Eq(expected, Named<TextBox>(page, R.RecognizedText).Text, "real reply appears in Restore pane");
                CheckOcrClipboard(window, page, expected);
                string folder = NewDir("restore-real-ocr-text");
                Wait(vm.SaveRecognizedText(folder, vm.RecognizedText!));
                True(File.ReadAllBytes(Directory.GetFiles(folder, "*.txt").Single()).SequenceEqual(Encoding.UTF8.GetBytes(expected)), "real reply saved with LF and no BOM");
                Eq(0, Directory.GetFiles(host.SessionRoot!).Length, "real service's private work folder left empty");
                Measurements["t167_ocr_" + language] = "AUTOMATED_PASS_ONLY";
                Measurements["t167_ocr_ms_" + language] = elapsed;
            }

            if (measurePerf && ready.Any(c => c.Language == bilingual))
            {
                var (_, first, second, family, fontSize) = cases.Single(c => c.Language == bilingual);
                var image = PrintedRestorePage(first, second, family, fontSize, twelveMp: true);
                ChooseResult(vm, RetouchDocument(vm, image, "ocr-perf-12mp"));
                vm.ChooseRecognitionPreset(OcrLabel(bilingual));
                Measurements["t167_perf_12mp_warmup_ms"] = RecognizePrinted(bilingual);
                var times = new double[5];
                var texts = new string[times.Length];
                for (int i = 0; i < times.Length; i++)
                {
                    times[i] = RecognizePrinted(bilingual);
                    texts[i] = vm.RecognizedText!.Text;
                }
                Measurements["t167_perf_12mp"] = "AUTOMATED_PASS_ONLY";
                Measurements["t167_perf_12mp_five_runs_ms"] = times;
                Measurements["t167_perf_12mp_median_ms"] = times.Order().ElementAt(times.Length / 2);
                Measurements["t167_perf_12mp_recognized_text"] = texts;
            }

            double RecognizePrinted(string language)
            {
                OpenRecognition(page, window);
                int before = sends.Count;
                var previous = vm.RecognizedText;
                var timed = Stopwatch.StartNew();
                Press(window, InputKey.Enter, PhysicalKey.Enter);
                Pump(() => !vm.Busy, 180);
                double elapsed = timed.Elapsed.TotalMilliseconds;
                Eq(before + 1, sends.Count, "one actual send per recognition");
                Eq((language, TimeSpan.FromSeconds(150)), sends[before], "language and timeout forwarded to the real service");
                Eq(Ui("restore.ocr.done"), vm.Status, "real recognition completes: " + language);
                var result = vm.RecognizedText;
                True(result is not null && !ReferenceEquals(result, previous), "real recognition commits a new result");
                Eq(result!.Text, Named<TextBox>(page, R.RecognizedText).Text, "new text is available in the pane");
                return elapsed;
            }
        }
        finally { Close(window, shell); }

        void Blocked(string language, string reason)
        {
            string message = "BLOCKED_DEPENDENCY: " + reason;
            Measurements["t167_ocr_" + language] = message;
            Console.WriteLine("T167 " + language + " " + message);
            if (measurePerf && language == bilingual)
            {
                Measurements["t167_perf_12mp"] = message;
                Console.WriteLine("T167 12 MP OCR performance " + message);
            }
        }
    }

    private static string? OcrProbe(string program, string argument)
    {
        var info = new ProcessStartInfo(program)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            return process.WaitForExit(5000) && process.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    private static RgbaImage PrintedRestorePage(string first, string second, string family, int size, bool twelveMp = false)
    {
        using var bitmap = new SkiaSharp.SKBitmap(1000, 480);
        using (var canvas = new SkiaSharp.SKCanvas(bitmap))
        using (var typeface = SkiaSharp.SKTypeface.FromFamilyName(family))
        using (var font = new SkiaSharp.SKFont(typeface, size))
        using (var paint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Black, IsAntialias = true })
        {
            canvas.Clear(SkiaSharp.SKColors.White);
            canvas.DrawText(first, 80, 178, font, paint);
            canvas.DrawText(second, 80, 312, font, paint);
        }
        if (!twelveMp) return Decode(bitmap);

        // Copy the same glyph raster at twice its dimensions so Restore's 2:1 downsampling preserves the glyph pixels.
        using var sheet = new SkiaSharp.SKBitmap(4000, 3000);
        using var content = SkiaSharp.SKImage.FromBitmap(bitmap);
        using (var canvas = new SkiaSharp.SKCanvas(sheet))
        {
            canvas.Clear(SkiaSharp.SKColors.White);
            canvas.DrawImage(content, SkiaSharp.SKRect.Create(1000, 1020, 2000, 960),
                new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Nearest));
        }
        return Decode(sheet);

        static RgbaImage Decode(SkiaSharp.SKBitmap rendered)
        {
            using var data = rendered.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            return ImageIo.Decode(data.ToArray());
        }
    }
}
