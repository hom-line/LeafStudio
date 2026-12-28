using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.UI.Workbench;
using CN = LeafStem.UI.Workbench.WorkbenchPage.ColumnNames;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.64 T655-T659 (spec _handoff/S6_61_WORKBENCH_SPEC_zh_TW.md 3, 6; G7 A, D4 A): two columns, the second window, 葉紙／苔蘚, right to left.</summary>
internal static partial class Program
{
    private static Control S664Column(WorkbenchPage page, string name) => Named<Control>(page, name);

    private static void S664Click(Window window, Control control, Point inside)
    {
        var at = control.TranslatePoint(inside, window) ?? throw new InvalidOperationException("not on the window");
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Pump(() => true);
    }

    /// <summary>T655 (spec 3): Ctrl+\ makes two columns with the same text; typed in one, it is in the other; each column has its own place; a click in
    /// the other column makes it the one that is written in, where it was on the screen; closing its file, and Ctrl+\ again.</summary>
    private static void T655Columns()
    {
        string root = NewDir("s664-columns");
        S621Write(Path.Combine(root, "a.cs"), string.Concat(Enumerable.Range(0, 300).Select(i => $"int x{i} = {i};\n")));
        S621Write(Path.Combine(root, "b.txt"), "bee\nline two\n");
        var b = S662Open(root);
        try
        {
            var a = S662Edit(b, "a.cs");
            var page = b.Page;
            var peer = page.Peer;
            True(!S664Column(page, CN.Other).IsVisible && Grid.GetColumnSpan(S664Column(page, CN.Main)) == 3, "one column at first");
            b.Editor.CaretOffset = 30;
            True(b.Vm.Actions.Run("workbench.columns"), "two columns can be chosen");
            Pump(() => true);
            True(ReferenceEquals(b.W.Other, a) && ReferenceEquals(b.W.Active, a) && b.W.RightActive, "both show a.cs; the right one is written in");
            True(ReferenceEquals(peer.Editor.Document, b.Editor.Document), "one text for both");
            Eq((2, 0, true), (Grid.GetColumn(S664Column(page, CN.Main)), Grid.GetColumn(S664Column(page, CN.Other)), S664Column(page, CN.Other).IsEffectivelyVisible), "the columns");
            True(peer.Editor.IsReadOnly && !peer.Editor.TextArea.Focusable && !b.Editor.IsReadOnly, "only the one that is written in takes keys");
            Eq(30, peer.Editor.CaretOffset, "the new column begins where the reader was");
            S662Type(b, "NEW", 0);
            True(peer.Editor.Document.Text.StartsWith("NEWint x0", StringComparison.Ordinal), "typed in one, it is in the other");
            True(Named<TextBlock>(page, CN.OtherHead).Text!.Contains("● a.cs", StringComparison.Ordinal), "the other column says that it is not saved");

            S661Do(b.W, b.W.OpenFile(b.Path("b.txt")));
            True(b.W.Active!.FileName == "b.txt" && ReferenceEquals(b.W.Other, a) && ReferenceEquals(peer.Editor.Document, a.Document), "another file in one column; the other keeps its own");
            b.Editor.CaretOffset = 5;
            S664Click(b.Window, peer, new Point(140, 8));
            Eq(("a.cs", "b.txt", false), (b.W.Active!.FileName, b.W.Other!.FileName, b.W.RightActive), "a click: that column is written in");
            Eq((0, 2), (Grid.GetColumn(S664Column(page, CN.Main)), Grid.GetColumn(S664Column(page, CN.Other))), "and the files stay where they were on the screen");
            True(b.Editor.TextArea.IsKeyboardFocusWithin && !b.Editor.IsReadOnly, "the cursor is in it, and it can be written in");
            True(b.Editor.CaretOffset <= b.Editor.Document.GetLineByNumber(1).EndOffset, "at the line that was clicked: " + b.Editor.CaretOffset);
            Eq(5, peer.Editor.CaretOffset, "b.txt is where it was");
            True(b.Vm.Actions.Run("workbench.column.other"), "also with 指令");
            Eq(("b.txt", "a.cs"), (b.W.Active!.FileName, b.W.Other!.FileName), "back");
            b.W.Compare(new WorkbenchCompare(b.W.Active!, "", "", History: true));
            Pump(() => true);
            S664Click(b.Window, peer, new Point(140, 8));
            True(b.W.Active!.FileName == "b.txt" && !b.Vm.Actions.All.Single(x => x.Id == "workbench.column.other").IsOffered, "under the history the columns stay");
            S664Click(b.Window, Named<TextBlock>(page, CN.OtherHead), new Point(10, 5));
            Eq("b.txt", b.W.Active!.FileName, "also by its name");
            b.W.Compare(null);
            Pump(() => true);
            // the same file in both, at two places: each keeps its own
            S661Do(b.W, b.W.OpenFile(b.Path("a.cs")));
            b.Vm.Actions.Run("workbench.column.other");
            Pump(() => true);
            True(ReferenceEquals(b.W.Active, b.W.Other), "a.cs in both");
            b.Editor.CaretOffset = 40;
            peer.Editor.CaretOffset = 2_000;
            b.Vm.Actions.Run("workbench.column.other");
            Pump(() => true);
            Eq((2_000, 40), (b.Editor.CaretOffset, peer.Editor.CaretOffset), "the places went with the columns");
            S661Do(b.W, b.W.OpenFile(b.Path("b.txt")));

            // 尋找 still follows the text after another page was shown
            b.Page.Find.Open(false);
            Named<TextBox>(b.Page, FindBar.BoxName).Text = "QQQ";
            b.Vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            b.Vm.Navigate(ShellViewModel.WorkbenchKey);
            Pump(() => true);
            b.Editor.Document.Insert(0, "QQQ ");
            Pump(() => b.Page.Find.Matches.Count == 1);
            b.Editor.Document.UndoStack.Undo();
            Pump(() => b.Page.Find.Matches.Count == 0);
            b.Page.Find.Close();
            S661Do(b.W, b.W.Save(a));
            S661Do(b.W, b.W.Close(a));
            True(ReferenceEquals(b.W.Other, b.W.Active) && b.W.Active!.FileName == "b.txt", "the other column's file closed: it shows the one that is written in");
            S662Press(b, PhysicalKey.Backslash, RawInputModifiers.Control);
            True(b.W.Other is null && !S664Column(page, CN.Other).IsVisible && Grid.GetColumnSpan(S664Column(page, CN.Main)) == 3, "Ctrl+\\: one column again");
            S662Press(b, PhysicalKey.Backslash, RawInputModifiers.Control);
            True(b.W.Other is not null, "Ctrl+\\: two");
            S661Do(b.W, b.W.Close(b.W.Active!));
            True(b.W.Other is null && b.W.Tabs.Count == 0 && !S664Column(page, CN.Other).IsVisible, "no file: one column");
            b.W.Compare(null);
            Eq("", string.Join(" ", b.Vm.Actions.All.Where(x => x.Id.StartsWith("workbench.column", StringComparison.Ordinal) && x.IsOffered).Select(x => x.Id)), "nothing to show in two columns");
        }
        finally { S662Close(b); }
    }

    /// <summary>T656 (spec 6): 100,000 lines in both columns: typing stays fast; the colours come to both.</summary>
    private static void T656ColumnsSpeed()
    {
        string root = NewDir("s664-speed");
        S621Write(Path.Combine(root, "big.cs"), string.Concat(Enumerable.Range(0, 100_000).Select(i => $"int x{i} = {i}; // line\n")));
        double before = _maxUiSlice;
        _maxUiSlice = 0;
        var b = S662Open(root);
        try
        {
            var tab = S662Edit(b, "big.cs");
            Pump(() => tab.Colours.Count > 0, 60);
            b.Editor.CaretOffset = b.Editor.Document.GetLineByNumber(50_005).EndOffset;
            b.Editor.ScrollToLine(50_000);
            True(b.Vm.Actions.Run("workbench.columns"), "two columns");
            Pump(() => true);
            b.Page.Peer.Editor.ScrollToLine(50_000);
            var times = new List<double>();
            for (int i = 0; i < 60; i++)
            {
                var watch = Stopwatch.StartNew();
                b.Editor.TextArea.PerformTextInput(i % 20 == 19 ? "\n" : "1");
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            Measurements["s664_type_median_ms"] = Math.Round(times[30], 1);
            Measurements["s664_type_longest_ms"] = Math.Round(times[^1], 1);
            True(times[30] < 50, $"typing in two columns: {times[30]:0.0} ms in the middle");
            True(b.Page.Peer.Editor.Document.Text.Contains("// line1111", StringComparison.Ordinal), "the other column has what was typed");
            Measurements["s664_longest_pause_s"] = Math.Round(_maxUiSlice, 3);
            True(_maxUiSlice < 1.5, $"longest pause {_maxUiSlice:0.000} s");
            b.Editor.Undo();
            while (b.Editor.CanUndo) b.Editor.Undo();
        }
        finally
        {
            S662Close(b);
            _maxUiSlice = Math.Max(before, _maxUiSlice);
        }
    }

    /// <summary>T657 (G7 A, spec 6): Ctrl+Shift+N opens one more window with its own 工作台; the same last folders; its own keys; the same file saved in
    /// both: the later save is held and nothing is overwritten; it asks before closing, also when the main window closes; another language;
    /// no program is started.</summary>
    private static void T657SecondWindow()
    {
        string root = NewDir("s664-window"), other = NewDir("s664-window-2");
        S621Write(Path.Combine(root, "x.txt"), "one\n");
        S621Write(Path.Combine(other, "y.txt"), "why\n");
        var running = S663Children();
        var b = S662Open(root);
        WorkbenchWindow? second = null;
        try
        {
            True(b.Vm.Actions.All.Single(x => x.Id == "workbench.window").Keys.SequenceEqual(["Ctrl+Shift+N"]), "Ctrl+Shift+N");
            True(b.Vm.Actions.Run("workbench.window"), "a new window can be opened");
            Pump(() => b.View.SecondWindow is { IsVisible: true });
            second = b.View.SecondWindow!;
            var w2 = second.Vm;
            True(!ReferenceEquals(w2, b.W) && ReferenceEquals(w2.Settings, b.W.Settings) && w2.Services.OpenWindow is not null && w2.Asking is null, "its own 工作台; the same last folders; it can open more (S6.83g G1 A, the user agreed 2026-12-25)");
            Eq(b.Vm.T("workbench.window.title"), second.Title, "its name");
            b.Vm.Actions.Run("workbench.window");
            Pump(() => b.View.WorkbenchWindows.Count == 2);
            var third = b.View.WorkbenchWindows[1];
            True(ReferenceEquals(b.View.SecondWindow, second) && !ReferenceEquals(third, second) && !ReferenceEquals(third.Vm, w2), "the second time: one more window (S6.83g G1 A)");
            third.Close();
            Pump(() => b.View.WorkbenchWindows.Count == 1);
            S661Do(w2, w2.OpenFolder(other));
            Eq((root, other), (b.W.Root, w2.Root), "another folder in each");
            second.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
            second.KeyReleaseQwerty(PhysicalKey.P, RawInputModifiers.Control);
            Pump(() => true);
            True(second.Page.Quick.IsVisible && !b.Page.Quick.IsVisible, "Ctrl+P is this window's");
            second.Page.Quick.Close();

            var quiet = Stopwatch.StartNew();
            Pump(() => quiet.ElapsedMilliseconds > 2100);
            True(!b.View.PersonBusy(), "the second window is no dialog: Leaf Chat 對接 does not wait for it");
            second.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.None);
            second.KeyReleaseQwerty(PhysicalKey.A, RawInputModifiers.None);
            True(b.View.PersonBusy(), "what is typed there counts as typing");

            S661Do(w2, w2.OpenFolder(root));
            var mine = S662Edit(b, "x.txt");
            S662Type(b, "MAIN ", 0);
            S661Do(w2, w2.OpenFile(b.Path("x.txt")));
            S661Do(w2, w2.SetEditing(w2.Active!, true));
            var theirs = w2.Active!;
            theirs.Document!.Insert(0, "SECOND ");
            Pump(() => theirs.Dirty);
            True(S661Do2(w2, w2.Save(theirs)), "the second window saves");
            Eq("SECOND one\n", File.ReadAllText(b.Path("x.txt")), "its text is in the file");
            var saving = b.W.Save(mine);
            Pump(() => b.W.Asking is not null || saving.IsCompleted, 30);
            Eq("SECOND one\n", File.ReadAllText(b.Path("x.txt")), "the later save does not write over it");
            True(b.W.Asking is not null, "it says so and asks");
            True(b.Vm.EditorHolds, "while it asks, Leaf Chat 對接 waits");
            S662Answer(b, b.W.Asking!.Choices.ToList().IndexOf("workbench.reload"));
            S662Idle(b);
            Pump(() => saving.IsCompleted);
            Eq(("SECOND one\n", false), (b.Editor.Text, mine.Dirty), "read again: nothing of the file was lost");
            // both at the same time: only one is written; the other one is held
            S662Type(b, "A ", 0);
            theirs.Document!.Insert(0, "B ");
            Pump(() => mine.Dirty && theirs.Dirty);
            var one = b.W.Save(mine);
            var two = w2.Save(theirs);
            Pump(() => (one.IsCompleted || b.W.Asking is not null) && (two.IsCompleted || w2.Asking is not null), 30);
            string now = File.ReadAllText(b.Path("x.txt"));
            True(now is "A SECOND one\n" or "B SECOND one\n" && (b.W.Asking is null) != (w2.Asking is null), "one is saved, the other asks: " + now);
            if (b.W.Asking is not null) S662Answer(b, b.W.Asking.Choices.ToList().IndexOf("workbench.reload"));
            else S621Click(second.Page, AskPanel.ChoiceName + w2.Asking!.Choices.ToList().IndexOf("workbench.reload"));
            Pump(() => b.W.Asking is null && w2.Asking is null && one.IsCompleted && two.IsCompleted && !mine.Dirty && !theirs.Dirty, 30);
            Eq((now, now), (b.Editor.Text, theirs.Document!.Text), "both show what is in the file");
            S661Do(b.W, b.W.SetShowAll(true));
            True(b.W.ShowAll && !w2.ShowAll, "全部顯示 is each window's own");
            S661Do(b.W, b.W.SetShowAll(false));

            b.Vm.SetLanguage("en");
            Pump(() => true);
            Eq("Workbench - Leaf Studio", second.Title, "another language there too");
            True(second.Page.IsAttachedToVisualTree() && ReferenceEquals(second.Page.Code.Editor.Document, theirs.Document), "the page is made again; the tabs stay");
            b.Vm.SetLanguage("ar");
            Pump(() => true);
            True(second.FlowDirection == FlowDirection.RightToLeft && second.Page.Code.Editor.FlowDirection == FlowDirection.LeftToRight, "right to left; the code left to right");
            b.Vm.SetLanguage(ShellText.Zh);
            Pump(() => true);

            theirs.Document!.Insert(0, "MORE ");
            Pump(() => theirs.Dirty);
            second.Close();
            Pump(() => w2.Asking is not null);
            True(Named<TextBlock>(second.Page, AskPanel.TextName).Text!.Contains("\u2068x.txt\u2069", StringComparison.Ordinal), "a name keeps its own direction");
            S621Click(second.Page, AskPanel.ChoiceName + (w2.Asking!.Choices.Count - 1));
            Pump(() => w2.Asking is null);
            True(second.IsVisible, "cancelled: the window stays");

            S662Type(b, "Z ", 0);
            b.Window.Close();
            Pump(() => b.W.Asking is not null);
            S662Answer(b, b.W.Asking!.Choices.ToList().IndexOf("workbench.ask.discard"));
            Pump(() => w2.Asking is not null);
            True(b.Window.IsVisible && !b.View.IsEnabled, "the main window waits for the answer in the second one; nothing is typed there meanwhile");
            S621Click(second.Page, AskPanel.ChoiceName + w2.Asking!.Choices.ToList().IndexOf("workbench.ask.discard"));
            Pump(() => !b.Window.IsVisible && !second.IsVisible);
            Eq(theirs.Document!.Text[5..], File.ReadAllText(b.Path("x.txt")), "thrown away, as chosen");
            Eq("", string.Join(" ", S663Children().Except(running)), "no program was started");
        }
        finally
        {
            if (second is { IsVisible: true }) second.CloseNow();
            if (b.Window.IsVisible) S662Close(b);
            else b.Vm.Dispose();
            Pump(() => true);
        }
    }

    private static bool S661Do2(WorkbenchViewModel w, Task<bool> task)
    {
        Pump(() => task.IsCompleted && w.Working == 0, 60);
        Pump(() => true);
        return task.GetAwaiter().GetResult();
    }

    /// <summary>T658 (spec 6, G7 A): Leaf Chat 對接 works while the second window is open.</summary>
    private static void T658BridgeWithWindow()
    {
        var (leaf, _, _, _, _) = S634World();
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            using var chat = S634Paired(vm, view, pipe);
            vm.Navigate(ShellViewModel.WorkbenchKey);
            Pump(() => true);
            True(vm.Actions.Run("workbench.window"), "the second window");
            Pump(() => view.SecondWindow is { IsVisible: true });
            var quiet = Stopwatch.StartNew();
            Pump(() => quiet.ElapsedMilliseconds > 2100);
            JsonObject Page(string page) => chat.Invoke("view.open", null, new JsonObject { ["page"] = page });
            Eq("succeeded", (string?)Page("help")["status"], "a request is done while it is open");
            Eq(ShellViewModel.HelpKey, vm.CurrentKey, "it is shown");
            view.SecondWindow!.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.None);
            Eq("BRIDGE_BUSY", S634Error(Page("home")), "but not while the person types in it");
            view.SecondWindow!.CloseNow();
            Pump(() => view.SecondWindow is null);
        }
        finally { Close(window, vm); }
    }

    /// <summary>T659 (D4 A, spec 6): 葉紙／苔蘚 keeps every contrast rule in light and dark, also the colours of code; it is chosen in 設定 and saved;
    /// the notes' names follow; Leaf Studio's colours come back; the new actions keep the rules of the keys; new files are short.</summary>
    private static void T659Palette()
    {
        var bad = new List<string>();
        foreach (var (variant, table) in new[] { (ThemeVariant.Light, LeafColors.StemLight), (ThemeVariant.Dark, LeafColors.StemDark) })
        {
            foreach (var (fore, back, min) in LeafColors.Rules)
                if (LeafColors.Contrast(table[fore], table[back]) is var c && c < min) bad.Add($"{variant} {fore} on {back} {c:0.00}");
            foreach (var (kind, brush) in LeafStem.UI.Workbench.EditorColours.For(variant))
                foreach (string back in new[] { "Card", "AccentSoft" })
                    if (LeafColors.Contrast(((ISolidColorBrush)brush).Color, table[back]) is var c && c < 4.5) bad.Add($"{variant} {kind} on {back} {c:0.00}");
        }
        Eq("", string.Join("; ", bad), "contrast of 葉紙／苔蘚");

        string shell = NewDir("s664-palette");
        var (window, vm, view) = Open(Services(NotesEnv([], out _), shell));
        try
        {
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            var page = view.CurrentPage!;
            RadioButton R(string name) => page.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == name);
            True(R("Palette_leaf").IsChecked == true, "Leaf Studio's colours first");
            MouseClick(window, R("Palette_stem"));
            Eq(ShellSettings.PaletteStem, vm.Prefs.Palette, "chosen by a click");
            Eq("stem", (string?)JsonNode.Parse(File.ReadAllText(Path.Combine(shell, "settings.json")))!["UiPalette"], "saved");
            Eq(ShellSettings.PaletteStem, new ShellSettings { DataDirectory = shell }.LoadUiPalette(), "read back");
            foreach (string theme in new[] { ShellSettings.ThemeLight, ShellSettings.ThemeDark })
            {
                vm.Prefs.Theme = theme;
                Pump(() => true);
                var variant = theme == ShellSettings.ThemeDark ? ThemeVariant.Dark : ThemeVariant.Light;
                var table = LeafColors.For(variant, ShellSettings.PaletteStem);
                foreach (var (nc, token) in LeafColors.NotesNames)
                {
                    Eq(table[token], ResourceColor(view, LeafColors.Key(token)), $"{token} ({theme})");
                    Eq(table[token], ResourceColor(view, nc), $"{nc} ({theme})");
                }
                True(view.Background is ISolidColorBrush shown && shown.Color == table["Page"], "the window's own colour " + theme);
            }
            True(Application.Current!.Resources.TryGetResource("SystemAccentColor", null, out object? accent) && accent is Color green && green == Color.Parse("#3F6B0C"), "the checks and sliders are green");
            vm.Navigate(ShellViewModel.WorkbenchKey);
            Pump(() => true);
            True(view.CurrentPage is WorkbenchPage, "the 工作台 in 苔蘚");
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            MouseClick(window, view.CurrentPage!.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "Palette_leaf"));
            Eq(LeafColors.Dark["Page"], ResourceColor(view, "LeafPage"), "Leaf Studio's colours again");
            Eq(LeafColors.Dark["Accent"], ResourceColor(view, "NcAccent"), "also for the notes");
            True(Application.Current!.Resources.TryGetResource("SystemAccentColor", null, out object? teal) && teal is Color back && back == Color.Parse("#0E7490"), "the teal again");
        }
        finally
        {
            vm.Prefs.Palette = ShellSettings.PaletteLeaf;
            LeafColors.UsePalette(Application.Current!.Resources, ShellSettings.PaletteLeaf);
            Close(window, vm);
        }

        foreach (var action in LeafStem.UI.Workbench.WorkbenchPage.Actions(s => s, "workbench", "", () => null).Where(x => x.Id is "workbench.columns" or "workbench.column.other" or "workbench.window"))
            True(!action.Keys.Any(k => k.Contains("Ctrl+Alt", StringComparison.Ordinal)) && !action.IsOffered, action.Id + ": no Ctrl+Alt; nothing without the page");
        string app = Path.Combine(_repo, "app");
        foreach (string file in new[] { "WorkbenchPage.Columns.cs", "WorkbenchViewModel.Columns.cs", "WorkbenchWindow.cs" })
            True(File.ReadAllText(Path.Combine(app, "LeafStem.UI", "Workbench", file)).Count(c => c == '\n') <= 600, file + " is short");
        foreach (string file in Directory.GetFiles(Path.Combine(app, "Dsp.UI"), "*.cs", SearchOption.AllDirectories).Where(f => Path.GetRelativePath(app, f).Contains("Chat", StringComparison.OrdinalIgnoreCase)))          // CHAT_RISKS: only the path under app\ (user 2026-12-27)
            True(!File.ReadAllText(file).Contains("SecondWindow", StringComparison.Ordinal) && !File.ReadAllText(file).Contains("WorkbenchWindow", StringComparison.Ordinal), file + " cannot reach the second window");
    }

    /// <summary>--workbench-columns-shots: two columns in both colour sets, light and dark, Chinese and the four right-to-left languages; and the second window.</summary>
    private static void S664Shots(string dir)
    {
        string root = NewDir("s664-shots");
        S621Write(Path.Combine(root, "src", "main.py"), "import os\n\n\nclass Scanner:\n    def open(self, name):\n        print(\"你好\", name)\n\n    def close(self):\n        pass\n\n\ndef run(name):\n    Scanner().open(name)\n");
        S621Write(Path.Combine(root, "src", "helper.cs"), "class Helper\n{\n    void Open() { }\n}\n");
        S621Write(Path.Combine(root, "README.md"), "# Leaf\n\nopen the scanner\n");
        var b = S662Open(root);
        try
        {
            void Shot(Window w, string name)
            {
                for (int i = 0; i < 6; i++)
                {
                    Pump(() => true);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                }
                using var frame = w.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            (b.Window.Width, b.Window.Height) = (1280, 800);
            S661Do(b.W, b.W.OpenFile(b.Path(@"src\helper.cs")));
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            b.Editor.Document.Insert(0, "// ");
            b.Vm.Actions.Run("workbench.columns");
            S661Do(b.W, b.W.OpenFile(b.Path(@"src\main.py")));
            foreach (string palette in ShellSettings.PaletteChoices)
            {
                b.Vm.Prefs.Palette = palette;
                foreach (var (theme, variant) in new[] { ("light", ThemeVariant.Light), ("dark", ThemeVariant.Dark) })
                {
                    b.Window.RequestedThemeVariant = variant;
                    foreach (string language in new[] { ShellText.Zh, "ar", "he", "fa", "ur" })
                    {
                        b.Vm.SetLanguage(language);
                        Pump(() => b.View.CurrentPage is WorkbenchPage { IsArrangeValid: true } && b.View.NavChips.Any(c => c.Key == ShellViewModel.WorkbenchKey && c.Label == b.Vm.T("nav.workbench")));
                        Shot(b.Window, $"{palette}-{theme}-{(language == ShellText.Zh ? "zh" : language)}");
                    }
                }
            }
            b.Vm.SetLanguage(ShellText.Zh);
            Pump(() => b.View.NavChips.Any(c => c.Key == ShellViewModel.WorkbenchKey && c.Label == b.Vm.T("nav.workbench")));
            b.Vm.Actions.Run("workbench.window");
            Pump(() => b.View.SecondWindow is { IsVisible: true });
            var second = b.View.SecondWindow!;
            (second.Width, second.Height) = (1100, 700);
            second.RequestedThemeVariant = ThemeVariant.Dark;
            S661Do(second.Vm, second.Vm.OpenFolder(root));
            S661Do(second.Vm, second.Vm.OpenFile(b.Path("README.md")));
            Shot(second, "stem-dark-second-window");
            second.CloseNow();
            b.Vm.Prefs.Palette = ShellSettings.PaletteLeaf;
            Pump(() => true);
            b.Editor.Undo();
        }
        finally
        {
            b.Vm.Prefs.Palette = ShellSettings.PaletteLeaf;
            S662Close(b);
        }
    }
}
