using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Projects;
using DuplexScanPDF.Shell.UI.Search;
using EN = DuplexScanPDF.Shell.UI.Explorer.ExplorerPage.Names;
using SN = DuplexScanPDF.Shell.UI.Search.SearchPanel.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.31 T472-T476 (spec _handoff/S6_31_TEXT_ICONS_SPEC_zh_TW.md, D2-D5 and H1-H4 A): one family of list pictures,
/// grey second lines, long paths, the note editor's icon buttons and 字的大小.</summary>
internal static partial class Program
{
    private static string S631Glyph(Control root) => root.GetVisualDescendants().OfType<LeafIcon>().First().Glyph;

    private static Color S631Colour(TextBlock t) => ((ISolidColorBrush)t.Foreground!).Color;

    // ------------------------------------------------------------------ T472 字的大小 (D5, H3 A)

    private static void T472TextSize()
    {
        string folder = NewDir("s631-settings");
        var saved = new ShellSettings { DataDirectory = folder };
        True(!saved.LoadLargeText(), "標準 when nothing is saved");
        var w = S611Open();
        try
        {
            S611New(w, "字級");
            S611Type(w, S611Row(0, "Text"), "還沒存的字");
            var box = Named<TextBox>(w.Page, S611Row(0, "Text"));
            var head = Named<TextBlock>(w.Page, NoteEditorView.Names.Head);
            var small = Named<TextBlock>(w.Page, ProjectsPage.Names.Overview);
            Eq((14.0, 12.0, 14.0), (head.FontSize, small.FontSize, box.FontSize), "標準: as before");
            int revision = w.Pvm.OpenNote!.Revision;
            w.Vm.Prefs.LargeText = true;
            Pump(() => head.FontSize == 16);
            Eq((16.0, 14.0, 16.0), (head.FontSize, small.FontSize, box.FontSize), "大: 2 more, at once");
            True(ReferenceEquals(box, Named<TextBox>(w.Page, S611Row(0, "Text"))) && box.Text == "還沒存的字" && w.Pvm.NoteDirty && w.Pvm.OpenNote!.Revision == revision,
                "the same page, what was typed is still there and not saved");
            foreach (var chip in ((ShellView)w.Window.Content!).NavChips.Where(c => c.LabelShown))
            {
                Pump(() => !chip.TimerRunning);
                var label = chip.GetVisualDescendants().OfType<TextBlock>().Single();
                True(chip.LabelWidthNow >= label.DesiredSize.Width - 1, "the bar makes room for " + chip.Label);
            }
            w.Vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => S621Has(((ShellView)w.Window.Content!), "Text_normal"));
            True(Named<RadioButton>(((ShellView)w.Window.Content!), "Text_large").IsChecked == true, "the settings show 大");
            Named<RadioButton>(((ShellView)w.Window.Content!), "Text_normal").IsChecked = true;
            Pump(() => !w.Vm.Prefs.LargeText);
            True(!w.Vm.Prefs.LargeText, "標準 chosen in the settings");
        }
        finally
        {
            w.Vm.Prefs.LargeText = false;
            S611Close(w);
        }
        var prefs = new UiPrefs(saved, () => false);
        prefs.LargeText = true;
        True(new UiPrefs(new ShellSettings { DataDirectory = folder }, () => false).LargeText, "kept for the next start");
        prefs.LargeText = false;
        True(!new ShellSettings { DataDirectory = folder }.LoadLargeText(), "and 標準 again");
    }

    // ------------------------------------------------------------------ T473 the pictures of the lists (D2, H1 A)

    private static void T473ListIcons()
    {
        string leaf = NewDir("s631-leaf"), files = NewDir("s631-files"), root = NewDir("s631-notes");
        var want = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["a.pdf"] = "file-pdf", ["b.png"] = "picture", ["c.mp3"] = "file-audio", ["d.docx"] = "file-office", ["e.tnote"] = "notes", ["f.exe"] = "program", ["g.xyz"] = "file", ["h.txt"] = "file-text",
        };
        foreach (string name in want.Keys) S621Write(Path.Combine(files, name));
        Directory.CreateDirectory(Path.Combine(files, "sub"));
        want["sub"] = "open";
        string work = NewDir("s631-project");
        S621Write(Path.Combine(work, "訪談錄音.txt"));
        S630Seed(leaf, work);
        var (window, vm, view) = OpenS69(leaf);
        S630Only(vm, root, files);
        try
        {
            vm.Navigate(ShellViewModel.ExplorerKey);
            Pump(() => vm.Explorer is { Loading: false });
            var go = vm.Explorer!.Go(files);
            Pump(() => go.IsCompleted && !vm.Explorer.Loading && vm.Explorer.Items.Count == want.Count, 30);
            foreach (string mode in new[] { "details", "icons" })
            {
                vm.Explorer.SetViewMode(mode);
                List<Control> Rows() => view.GetVisualDescendants().OfType<Control>().Where(c => c.Tag is ExplorerItem && c.IsEffectivelyVisible).ToList();
                Pump(() => Rows().Count == want.Count, 30);
                Eq(want.Count, Rows().Count, mode + ": every file has a row");
                foreach (var row in Rows()) Eq(want[((ExplorerItem)row.Tag!).Name], S631Glyph(row), mode + ": " + ((ExplorerItem)row.Tag!).Name);
            }
            vm.Explorer.SetViewMode("details");
            Eq(("star", "pin"), (S631Glyph(Named<Control>(view, EN.Quick)), S631Glyph(Named<Control>(view, EN.NavRow("pinned", 0)))), "快速存取 and a pinned folder");
            Eq(Path.GetFileName(files) + ", " + vm.T("explorer.quick"), AutomationProperties.GetName(Named<Control>(view, EN.NavRow("pinned", 0))), "read out with its section, without a symbol");
            Eq("projects", S631Glyph(Named<Control>(view, EN.NavRow("project", 1))), "a project");
            foreach (var icon in view.GetVisualDescendants().OfType<LeafIcon>().Where(i => i.FindAncestorOfType<ExplorerPage>() is not null && i.FindAncestorOfType<LeafButton>() is null))
                True(!icon.IsHitTestVisible, "a list picture never takes the click: " + icon.Glyph);
            Eq(("projects", "doc-note", "notes", "file-pdf"), (SearchPanel.Glyph(new FoundItem(FoundKind.Project, "x", "")), SearchPanel.Glyph(new FoundItem(FoundKind.Document, "x", "")),
                SearchPanel.Glyph(new FoundItem(FoundKind.Handwritten, "x", "")), SearchPanel.Glyph(new FoundItem(FoundKind.Source, "x.pdf", ""))), "what the search finds");
        }
        finally { Close(window, vm); }
    }

    // ------------------------------------------------------------------ T474 grey second lines and long paths (D3 A)

    private static void T474TextLevels()
    {
        string leaf = NewDir("s631-leaf"), root = NewDir("s631-notes"), files = NewDir("s631-files");
        string deep = Path.Combine(files, new string('a', 60), new string('b', 60), "最後一層");
        S621Write(Path.Combine(deep, "訪談.txt"));
        foreach (string theme in new[] { ShellSettings.ThemeLight, ShellSettings.ThemeDark })
        {
            var (window, vm, view) = OpenS69(leaf);
            S630Only(vm, root, files);
            try
            {
                vm.Prefs.Theme = theme;
                var muted = (theme == ShellSettings.ThemeDark ? LeafColors.Dark : LeafColors.Light)["Muted"];
                S630Find(vm, "訪談");
                Pump(() => S621Has(view, SN.RowPrefix + "0"));
                Pump(() => true);
                var row = Named<Button>(view, SN.RowPrefix + "0");
                var texts = row.GetVisualDescendants().OfType<TextBlock>().ToList();
                Eq("訪談.txt", texts[0].Text, "the title first");
                True(S631Colour(texts[0]) != muted && texts.Skip(1).All(t => S631Colour(t) == muted), theme + ": the title stands out, the rest is grey");
                var path = texts[^1];
                Eq(deep, path.Text, "the whole folder is the text");
                var line = path.TextLayout.TextLines.Single();
                True(line.HasCollapsed && path.Bounds.Width <= row.Bounds.Width, "too long for the row: shortened");
                True(ReferenceEquals(TextTrimming.LeadingCharacterEllipsis, path.TextTrimming), "from the front, so the last folders stay");
                Eq(Path.Combine(deep, "訪談.txt"), ToolTip.GetTip(row) as string, "the tip has all of it");
                vm.Search.Close();
            }
            finally { Close(window, vm); }
        }
    }

    // ------------------------------------------------------------------ T475 the note editor's buttons (D4, H2 A)

    private static void T475EditorButtons()
    {
        var w = S611Open();
        try
        {
            S611New(w, "按鈕");
            string[] icons = [NoteEditorView.Names.Undo, NoteEditorView.Names.Redo, NoteEditorView.Names.Pin, NoteEditorView.Names.History, NoteEditorView.Names.Proposals,
                NoteEditorView.Names.Rename, S611Row(0, "Copy"), S611Row(0, "Up"), S611Row(0, "Down"), S611Row(0, "Remove")];
            foreach (bool labels in new[] { false, true })
            {
                w.Vm.Prefs.ShowLabels = labels;
                Pump(() => Named<LeafButton>(w.Page, icons[0]).LabelShown == labels);
                Pump(() => true);
                foreach (string name in icons)
                {
                    var b = Named<LeafButton>(w.Page, name);
                    Eq(labels, b.LabelShown, name + ": its text only with 文字標籤");
                    True(b.IsEffectivelyVisible && b.Bounds.Width >= 40 && b.Bounds.Height >= 40 && b.Focusable, $"{name} is big enough: {b.Bounds}");
                    True(ToolTip.GetTip(b) is string { Length: > 0 } && AutomationProperties.GetName(b) is { Length: > 0 }, name + " has a tip and a name");
                }
                True(Named<LeafButton>(w.Page, NoteEditorView.Names.Save).LabelShown, "儲存 always has its text");
            }
            w.Vm.Prefs.ShowLabels = false;
            S611Type(w, S611Row(0, "Text"), "改過");
            S611Menu(w, S611Row(0, "Add"), "quote");
            S69Click(w.Page, NoteEditorView.Names.Undo);
            Eq(1, w.Pvm.NoteBlocks.Count, "the 復原 icon works");
            S69Click(w.Page, NoteEditorView.Names.Redo);
            Eq(2, w.Pvm.NoteBlocks.Count, "and 重做");
            S69Click(w.Page, S611Row(0, "Down"));
            Eq("改過", w.Pvm.NoteBlocks[1].Text, "下移");
            S69Click(w.Page, S611Row(0, "Remove"));
            Eq("改過", w.Pvm.NoteBlocks.Single().Text, "刪除區塊");
            S69Click(w.Page, NoteEditorView.Names.Save);
            S69Click(w.Page, NoteEditorView.Names.Pin);
            Pump(() => S627Seen(w.Page, NoteEditorView.Names.Unpin), 30);
            True(S627Seen(w.Page, NoteEditorView.Names.Unpin) && !S627Seen(w.Page, NoteEditorView.Names.Pin), "固定 becomes 改回暫存");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T476 both sizes, themes, languages and widths (H4 A)

    private static void T476TextLook()
    {
        string leaf = NewDir("s631-leaf"), files = NewDir("s631-files"), root = NewDir("s631-notes");
        S621Write(Path.Combine(files, "訪談錄音.txt"));
        SaveNote(root, "訪談手寫", "x");
        var project = S630Seed(leaf, files);
        foreach (string theme in new[] { ShellSettings.ThemeLight, ShellSettings.ThemeDark })
        {
            var (window, vm, view) = OpenS69(leaf);
            S630Only(vm, root);
            try
            {
                vm.Prefs.Theme = theme;
                foreach (string language in new[] { ShellText.Zh, ShellText.En })
                {
                    vm.SetLanguage(language);
                    foreach (bool large in new[] { false, true })
                    {
                        vm.Prefs.LargeText = large;
                        foreach (int width in new[] { 1280, 900 })
                        {
                            window.Width = width;
                            window.Height = width == 900 ? 620 : 820;
                            Pump(() => Math.Abs(view.Bounds.Width - width) < 2);
                            foreach (string key in new[] { ShellViewModel.Home, ShellViewModel.ExplorerKey, ShellViewModel.ProjectsKey, ShellViewModel.NotesKey, ShellViewModel.SettingsKey })
                            {
                                string at = $"{theme}/{language}/{(large ? "large" : "normal")}/{width}/{key}";
                                vm.Navigate(key);
                                if (key == ShellViewModel.ProjectsKey)
                                {
                                    Pump(() => vm.Projects is { Busy: false, TreeRead: true }, 30);
                                    var pvm = vm.Projects!;
                                    if (pvm.Project is null) S624Await(pvm, pvm.Select(pvm.Rows.Single(r => r.Project?.Id.Value == project)));
                                    if (pvm.OpenNote is null) S624Await(pvm, pvm.OpenNoteAsync(pvm.Content!.Notes.Single(n => n.Title == "整理")));
                                    pvm.SetTab(2);
                                }
                                Pump(() => true);
                                Pump(() => true);
                                foreach (var b in view.GetVisualDescendants().OfType<LeafButton>().Where(b => b.IsEffectivelyVisible && b.LabelShown))
                                {
                                    var text = b.GetVisualDescendants().OfType<TextBlock>().First();
                                    var box = BoxIn(b, view);
                                    True(box.X >= -1 && box.Right <= width + 1, $"{at}: {b.Name} {text.Text} is inside: {box}");
                                    var inside = BoxIn(text, b);
                                    True(inside.X >= -1 && inside.Right <= b.Bounds.Width + 1 && inside.Y >= -1 && inside.Bottom <= b.Bounds.Height + 1, $"{at}: the text of {b.Name} {text.Text} is not cut: {inside} in {b.Bounds}");
                                }
                                var bad = ContrastFailures(view, at, out int n, out _);
                                True(n > 0 && bad.Count == 0, string.Join("; ", bad));
                            }
                        }
                    }
                }
            }
            finally
            {
                vm.Prefs.LargeText = false;
                Close(window, vm);
            }
        }
    }

    // ------------------------------------------------------------------ T477 復原 takes back the first change in a block

    private static void T477FirstUndo()
    {
        var w = S611Open();
        try
        {
            S611New(w, "復原");
            void Step(string what, Action change, Func<EditBlock, string> read, string before, string after)
            {
                Eq(before, read(w.Pvm.NoteBlocks[0]), what + ": before");
                change();
                Pump(() => !w.Pvm.Busy);
                Eq(after, read(w.Pvm.NoteBlocks[0]), what + ": changed");
                S69Click(w.Page, NoteEditorView.Names.Undo);
                Eq(before, read(w.Pvm.NoteBlocks[0]), what + ": 復原 once takes it back");
                S69Click(w.Page, NoteEditorView.Names.Redo);
                Eq(after, read(w.Pvm.NoteBlocks[0]), what + ": 重做 brings it again");
            }
            void Type(string what, string box, string text, Func<EditBlock, string> read, string before) =>
                Step(what, () => S611Type(w, S611Row(0, box), text), read, before, text);
            void New(string kind) { w.Pvm.AddBlock(-1, kind); Pump(() => !w.Pvm.Busy); }

            Type("paragraph", "Text", "第一次貼上", b => b.Text, "");
            Eq("第一次貼上", Named<TextBox>(w.Page, S611Row(0, "Text")).Text, "the page shows it");
            // typing on in one block is one step
            S611Type(w, S611Row(0, "Text"), "甲");
            S611Type(w, S611Row(0, "Text"), "甲乙");
            S69Click(w.Page, NoteEditorView.Names.Undo);
            Eq("第一次貼上", Named<TextBox>(w.Page, S611Row(0, "Text")).Text, "both changes are one step");

            New("heading");
            Step("heading level", () => Named<ComboBox>(w.Page, S611Row(0, "Level")).SelectedIndex = 2, b => b.Level.ToString(CultureInfo.InvariantCulture), "2", "3");
            New("list");
            Step("numbered", () => Named<CheckBox>(w.Page, S611Row(0, "Ordered")).IsChecked = true, b => b.Ordered.ToString(), "False", "True");
            New("quote");
            Type("cite", "Cite", "某人", b => b.Cite, "");
            New("code");
            // S6.83k (K8 A, the user 2026-12-26 「測試改成從清單選」): picked from the code box's list (was typed in a box)
            Step("language", () => S611PickLanguage(w, S611Row(0, "Text"), "python"), b => b.Language, "", "python");
            New("table");
            Type("cell", "Cell0_0", "筆", b => b.Cells[0][0], "");
        }
        finally { S611Close(w); }
    }
}
