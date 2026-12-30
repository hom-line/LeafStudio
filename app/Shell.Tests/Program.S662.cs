using System.Text;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.Engine.History;
using LeafStem.UI.Controls;
using LeafStem.UI.Workbench;
using WN = LeafStem.UI.Workbench.WorkbenchPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.62 T612-T623 (spec _handoff/S6_61_WORKBENCH_SPEC_zh_TW.md, G1-G8 A): 工作台, 編輯 and 存檔.</summary>
internal static partial class Program
{
    private sealed record S662Bench(Window Window, ShellViewModel Vm, ShellView View, WorkbenchPage Page, WorkbenchViewModel W, string Root, string Stem)
    {
        public AvaloniaEdit.TextEditor Editor => ((WorkbenchPage)View.CurrentPage!).Code.Editor;
        public string Path(string name) => System.IO.Path.Combine(Root, name);
    }

    private static S662Bench S662Open(string root, string? stem = null, Func<DuplexScanPDF.Notes.Engine.IPdfEngine?>? pdf = null, Func<DuplexScanPDF.Shell.UI.HomeChat.IChatRuntime?>? runtime = null)
    {
        stem ??= Path.Combine(NewDir("s662-data"), "stem");
        var (window, vm, view) = S661Shell(stem, pdf: pdf, chat: runtime is null ? null : NewDir("s662-chat"), runtime: runtime);
        var page = S661Page(vm, view);
        var w = vm.Workbench!;
        w.KeepPause = TimeSpan.FromMilliseconds(300);
        S661Do(w, w.OpenFolder(root));
        return new(window, vm, view, page, w, root, stem);
    }

    /// <summary>Opens a file and chooses 編輯.</summary>
    private static DocumentTab S662Edit(S662Bench b, string name)
    {
        S661Do(b.W, b.W.OpenFile(b.Path(name)));
        S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
        True(b.W.Active!.Editing && !b.Editor.IsReadOnly, name + " can be written in");
        return b.W.Active;
    }

    private static void S662Type(S662Bench b, string text, int? at = null)
    {
        if (at is { } place) b.Editor.Select(place, 0);
        b.Editor.TextArea.PerformTextInput(text);
        Pump(() => true);
    }

    /// <summary>A real key, so that the component's own commands run.</summary>
    private static void S662Press(S662Bench b, PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None)
    {
        b.Editor.TextArea.Focus();
        Pump(() => b.Editor.TextArea.IsKeyboardFocusWithin);
        b.Window.KeyPressQwerty(key, mods);
        b.Window.KeyReleaseQwerty(key, mods);
        Pump(() => true);
    }

    /// <summary>Answers what the page asks, with its buttons.</summary>
    private static string S662Answer(S662Bench b, int choice, string? name = null)
    {
        Pump(() => b.W.Asking is not null);
        Pump(() => true);
        var ask = b.W.Asking!;
        var page = (WorkbenchPage)b.View.CurrentPage!;
        string text = Named<TextBlock>(page, AskPanel.TextName).Text!;
        if (name is not null) Named<TextBox>(page, AskPanel.BoxName).Text = name;
        S621Click(page, AskPanel.ChoiceName + choice);
        Pump(() => !ReferenceEquals(b.W.Asking, ask));
        Pump(() => true);
        return text;
    }

    private static void S662Idle(S662Bench b) => Pump(() => b.W.Working == 0 && b.W.Asking is null);

    private static void S662Close(S662Bench b)
    {
        b.Vm.Dispose();
        b.Window.Close();
        Pump(() => true);
    }

    private static string S662Notice(S662Bench b) => Named<TextBlock>(b.View, WN.Notice).Text ?? "";

    /// <summary>T612 (G4 A; spec 6): one line is changed, every other byte stays: CRLF, LF, CR, mixed, no end at the end, a byte order mark; a new
    /// line gets the ends of the file; before each save the version before is kept as it was; nothing is left beside the file.</summary>
    private static void T612Bytes()
    {
        string root = NewDir("s662-bytes");
        byte[] bom = [0xEF, 0xBB, 0xBF];
        var cases = new (string Name, byte[] Bytes, string End)[]
        {
            ("crlf.cs", "a 一\r\nb\r\nc\r\n"u8.ToArray(), "\r\n"), ("lf.cs", "a 一\nb\nc\n"u8.ToArray(), "\n"), ("cr.txt", "a 一\rb\rc\r"u8.ToArray(), "\r"), ("mixed.cs", "a 一\nb\r\nc\rd\n"u8.ToArray(), "\r\n"),
            ("open.py", "a 一\nb\nc"u8.ToArray(), "\n"), ("bom.cs", [.. bom, .. "a 一\r\nb\r\nc"u8], "\r\n"),
        };
        foreach (var c in cases) File.WriteAllBytes(Path.Combine(root, c.Name), c.Bytes);
        var b = S662Open(root);
        try
        {
            foreach (var (name, bytes, end) in cases)
            {
                var tab = S662Edit(b, name);
                var line = b.Editor.Document.GetLineByNumber(2);
                S662Type(b, "X", line.EndOffset);
                True(tab.Dirty && Named<ListBox>(b.Page, WN.Tabs).Items.OfType<ListBoxItem>().Any(i => ReferenceEquals(i.Tag, tab) && ((i.Content as StackPanel)!.Children[0] as TextBlock)!.Text == "● " + name), name + ": ● not saved");
                Eq(Convert.ToHexString(bytes), Convert.ToHexString(File.ReadAllBytes(b.Path(name))), name + ": typing writes nothing");
                S621Key(b.Editor.TextArea, Avalonia.Input.Key.S, KeyModifiers.Control);
                S662Idle(b);
                string text = Encoding.UTF8.GetString(bytes), wanted = text.Replace("b", "bX");
                Eq(Convert.ToHexString(Encoding.UTF8.GetBytes(wanted)), Convert.ToHexString(File.ReadAllBytes(b.Path(name))), name + ": only this line");
                True(!tab.Dirty && tab.Editing, name + ": saved, still 編輯");
                var history = new LocalHistoryService(WorkbenchStorage.HistoryIn(b.Stem));
                var versions = history.GetSnapshots(b.Path(name));
                Eq((1, Convert.ToHexString(bytes)), (versions.Count, Convert.ToHexString(history.ReadSnapshotBytes(b.Path(name), versions[0].SnapshotId))), name + ": the version before, with every byte");
                b.Editor.CaretOffset = b.Editor.Document.GetLineByNumber(2).EndOffset;
                S662Press(b, PhysicalKey.Enter);
                S662Type(b, "new");
                S661Do(b.W, b.W.Save(tab));
                Eq(Convert.ToHexString(Encoding.UTF8.GetBytes(wanted.Replace("bX", "bX" + end + "new"))), Convert.ToHexString(File.ReadAllBytes(b.Path(name))), name + ": a new line ends like its neighbour");
                b.Editor.Undo();
                b.Editor.Undo();
                True(tab.Dirty, name + ": undone after saving");
                b.Editor.Redo();
                b.Editor.Redo();
                Pump(() => true);
                True(!tab.Dirty, name + ": as it was saved again");
            }
            Eq(cases.Length, Directory.GetFileSystemEntries(root).Length, "nothing beside the files");
            var last = b.W.Active!;
            S662Type(b, "\ud800", 0);
            S661Do(b.W, b.W.Save(last));
            Eq((true, b.Vm.T("workbench.save.letters")), (last.Dirty, b.W.Message), "half a character cannot be saved, and it says so");
            b.Editor.Undo();
            // 全部存檔
            S662Type(b, "1", 0);
            var other = S662Edit(b, "lf.cs");
            S662Type(b, "2", 0);
            S621Key(b.Editor.TextArea, Avalonia.Input.Key.S, KeyModifiers.Control | KeyModifiers.Shift);
            S662Idle(b);
            True(!other.Dirty && !b.W.HasUnsaved && File.ReadAllText(b.Path("lf.cs")).StartsWith('2') && File.ReadAllText(b.Path("bom.cs")).StartsWith('1'), "Ctrl+Shift+S saves both");
        }
        finally { S662Close(b); }
    }

    /// <summary>T613 (spec 3): 唯讀 until 編輯 is chosen, also for 復原; what can only be read says why; secrets are warned of once; going back
    /// to 唯讀 asks for what is not saved.</summary>
    private static void T613ReadOnlyFirst()
    {
        string root = NewDir("s662-mode"), far = Path.Combine(NewDir("s662-far"), "far.txt");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        S621Write(Path.Combine(root, "a.txt"), "one\n");
        File.WriteAllText(Path.Combine(root, "big5.txt"), "繁體中文", Encoding.GetEncoding(950));
        File.WriteAllText(Path.Combine(root, "wide.txt"), "wide", Encoding.Unicode);
        File.WriteAllText(Path.Combine(root, "large.txt"), string.Concat(Enumerable.Repeat("0123456789abcde\n", (int)(WorkbenchFile.FullLimit / 16) + 1)));
        S621Write(Path.Combine(root, "obj", "o.txt"), "o");
        S621Write(Path.Combine(root, ".env"), "KEY=1\n");
        S621Write(far, "far");
        Junction258(Path.GetDirectoryName(far)!, Path.Combine(root, "link"));
        var b = S662Open(root);
        try
        {
            S661Do(b.W, b.W.OpenFile(b.Path("a.txt")));
            var tab = b.W.Active!;
            True(!tab.Editing && b.Editor.IsReadOnly && b.Page.GetVisualDescendants().OfType<LeafPill>().Any(p => p.Text == b.Vm.T("workbench.readonly")), "唯讀 first");
            S662Type(b, "x", 0);
            S662Press(b, PhysicalKey.Delete);
            S662Press(b, PhysicalKey.Enter);
            S662Press(b, PhysicalKey.X, RawInputModifiers.Control);
            Eq(("one\n", false), (b.Editor.Text, tab.Dirty), "nothing can be typed");
            S621Key(b.Editor.TextArea, Avalonia.Input.Key.E, KeyModifiers.Control);
            S662Idle(b);
            True(tab.Editing && !b.Editor.IsReadOnly, "Ctrl+E");
            S662Type(b, "x", 0);
            S621Key(b.Editor.TextArea, Avalonia.Input.Key.E, KeyModifiers.Control);
            True(S662Answer(b, 2).Contains("a.txt", StringComparison.Ordinal) && tab is { Editing: true, Dirty: true }, "取消: as it was");
            S621Key(b.Editor.TextArea, Avalonia.Input.Key.E, KeyModifiers.Control);
            S662Answer(b, 0);
            S662Idle(b);
            Eq((false, false, "xone\n"), (tab.Editing, tab.Dirty, File.ReadAllText(b.Path("a.txt"))), "saved, then 唯讀");
            S662Press(b, PhysicalKey.Z, RawInputModifiers.Control);
            Eq("xone\n", b.Editor.Text, "復原 does nothing while it is only read");
            S661Do(b.W, b.W.SetEditing(tab, true));
            S662Type(b, "y", 0);
            S621Key(b.Editor.TextArea, Avalonia.Input.Key.E, KeyModifiers.Control);
            S662Answer(b, 1);
            S662Idle(b);
            Eq((false, "xone\n", "xone\n"), (tab.Editing, b.Editor.Text, File.ReadAllText(b.Path("a.txt"))), "放棄: the file's text again");

            foreach (var (path, why) in new[] { (b.Path("big5.txt"), "encoding"), (b.Path("wide.txt"), "encoding"), (b.Path("large.txt"), "large"), (b.Path(@"obj\o.txt"), "system"), (b.Path(@"link\far.txt"), "system"), (far, "alone") })
            {
                S661Do(b.W, b.W.OpenFile(path));
                S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
                Eq((false, b.Vm.T("workbench.edit." + why)), (b.W.Active!.Editing, b.W.Message), path);
            }
            S661Do(b.W, b.W.OpenFile(b.Path(".env")));
            var env = b.W.Active!;
            _ = b.W.SetEditing(env, true);
            S662Answer(b, 1);
            True(!env.Editing, "not after the warning");
            _ = b.W.SetEditing(env, true);
            S662Answer(b, 0);
            S662Idle(b);
            True(env.Editing, "after it was read");
            S661Do(b.W, b.W.SetEditing(env, false));
            S661Do(b.W, b.W.SetEditing(env, true));
            True(env.Editing, "once is enough");
            // without a place for older versions nothing can be edited
            var (window, vm, view) = S661Shell(null);
            try
            {
                var page = S661Page(vm, view);
                S661Do(vm.Workbench!, vm.Workbench!.OpenFolder(root));
                S661Do(vm.Workbench!, vm.Workbench!.OpenFile(b.Path("a.txt")));
                S661Do(vm.Workbench!, vm.Workbench!.SetEditing(vm.Workbench!.Active!, true));
                True(!vm.Workbench!.Active!.Editing && !S621Has(page, WN.Edit), "no 編輯 without a data folder");
            }
            finally { Close(window, vm); }
        }
        finally
        {
            S662Close(b);
            Directory.Delete(Path.Combine(root, "link"));
        }
    }

    /// <summary>T614 (spec 6): changed, deleted, read-only or locked by another program: never written over, and what was typed is never lost.
    /// There is no choice to write over it.</summary>
    private static void T614Conflicts()
    {
        string root = NewDir("s662-conflict");
        foreach (string f in new[] { "a.txt", "b.txt", "c.txt", "d.txt", "e.txt", "same.txt" }) S621Write(Path.Combine(root, f), "one\ntwo\nthree\n");
        var b = S662Open(root);
        try
        {
            // changed while it is being edited: it says so; 看差異, then 另存新檔
            var tab = S662Edit(b, "a.txt");
            S662Type(b, "MINE ", 0);
            File.WriteAllText(b.Path("a.txt"), "one\nTHEIRS\nthree\n");
            S661Do(b.W, b.W.CheckFiles());
            Eq(("MINE one\ntwo\nthree\n", true), (b.Editor.Text, S662Notice(b).Contains(string.Format(b.Vm.T("workbench.conflict"), "a.txt"), StringComparison.Ordinal)), "what was typed stays, and it says so");
            S621Key(b.Editor.TextArea, Avalonia.Input.Key.S, KeyModifiers.Control);
            Pump(() => b.W.Asking is not null);
            True(b.W.Asking!.Choices.All(c => c is "workbench.compare" or "workbench.reload" or "workbench.saveas" or "workbench.ask.cancel"), "no choice writes over it");
            S662Answer(b, 0);
            Pump(() => !b.Page.Versions.Busy && b.Page.Versions.IsVisible);
            string diff = b.Page.Versions.DiffText;
            True(diff.Contains("- THEIRS", StringComparison.Ordinal) && diff.Contains("+ MINE one", StringComparison.Ordinal) && diff.Contains("+ two", StringComparison.Ordinal), diff);
            S621Key(b.Page.Versions, Avalonia.Input.Key.Escape);
            True(!b.Page.Versions.IsVisible && File.ReadAllText(b.Path("a.txt")) == "one\nTHEIRS\nthree\n", "only looked at");
            S621Click(b.Page, WN.Resolve);
            S662Answer(b, 2);
            True(S662Answer(b, 0, "b.txt").Length > 0 && S662Answer(b, 0, "x/y").Contains(b.Vm.T("workbench.name.exists"), StringComparison.Ordinal), "a name that is there is refused");
            True(S662Answer(b, 0, "mine.txt").Contains(b.Vm.T("workbench.name.bad"), StringComparison.Ordinal), "and one that is no name");
            S662Idle(b);
            Eq(("MINE one\ntwo\nthree\n", "one\nTHEIRS\nthree\n", "one\ntwo\nthree\n"), (File.ReadAllText(b.Path("mine.txt")), File.ReadAllText(b.Path("a.txt")), File.ReadAllText(b.Path("b.txt"))), "另存新檔");
            Eq((false, "one\nTHEIRS\nthree\n", "mine.txt"), (tab.Dirty, tab.Document!.Text, b.W.Active!.FileName), "the old one shows the file");

            // changed right before saving, without a notice: 重新載入
            tab = S662Edit(b, "b.txt");
            S662Type(b, "MINE ", 0);
            var time = File.GetLastWriteTimeUtc(b.Path("b.txt"));
            File.WriteAllText(b.Path("b.txt"), "one\nTWO\nthree\n");
            File.SetLastWriteTimeUtc(b.Path("b.txt"), time);
            _ = b.W.Save(tab);
            S662Answer(b, 1);
            S662Idle(b);
            Eq(("one\nTWO\nthree\n", false, "one\nTWO\nthree\n"), (tab.Document!.Text, tab.Dirty, File.ReadAllText(b.Path("b.txt"))), "重新載入");

            // deleted: 另存新檔 with the same name
            tab = S662Edit(b, "c.txt");
            S662Type(b, "MINE ", 0);
            File.Delete(b.Path("c.txt"));
            S661Do(b.W, b.W.CheckFiles());
            True(tab is { Gone: true, Dirty: true } && b.Editor.Text.StartsWith("MINE", StringComparison.Ordinal), "deleted: the text stays");
            _ = b.W.Save(tab);
            S662Answer(b, 0);
            S662Answer(b, 0);
            S662Idle(b);
            Eq(("MINE one\ntwo\nthree\n", false, false), (File.ReadAllText(b.Path("c.txt")), tab.Dirty, tab.Gone), "made again");

            // read-only, and held by another program
            tab = S662Edit(b, "d.txt");
            S662Type(b, "MINE ", 0);
            File.SetAttributes(b.Path("d.txt"), FileAttributes.ReadOnly);
            S661Do(b.W, b.W.Save(tab));
            Eq((true, b.Vm.T("workbench.save.denied"), "one\ntwo\nthree\n"), (tab.Dirty, b.W.Message, File.ReadAllText(b.Path("d.txt"))), "a read-only file");
            File.SetAttributes(b.Path("d.txt"), FileAttributes.Normal);
            using (new FileStream(b.Path("d.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                S661Do(b.W, b.W.Save(tab));
                True(tab.Dirty && b.W.Message.Length > 0 && b.Editor.Text.StartsWith("MINE", StringComparison.Ordinal), "held: " + b.W.Message);
            }
            S661Do(b.W, b.W.Save(tab));
            Eq((false, "MINE one\ntwo\nthree\n"), (tab.Dirty, File.ReadAllText(b.Path("d.txt"))), "free again: saved");
            S662Type(b, "AGAIN ", 0);
            var reader = new FileStream(b.Path("d.txt"), FileMode.Open, FileAccess.Read, FileShare.Read);
            _ = Task.Delay(150).ContinueWith(_ => reader.Dispose(), TaskScheduler.Default);
            S661Do(b.W, b.W.Save(tab));
            Eq((false, "AGAIN MINE one\ntwo\nthree\n"), (tab.Dirty, File.ReadAllText(b.Path("d.txt"))), "held only for a moment: saved");

            // another program writes just what is here: nothing to ask
            tab = S662Edit(b, "same.txt");
            S662Type(b, "x", 0);
            File.WriteAllText(b.Path("same.txt"), "xone\ntwo\nthree\n");
            S661Do(b.W, b.W.CheckFiles());
            True(!tab.Dirty && tab.Outside is null, "the same text");
            // typed while it is being saved
            tab = S662Edit(b, "e.txt");
            S662Type(b, "1", 0);
            var saving = b.W.Save(tab);
            b.Editor.TextArea.PerformTextInput("2");
            S661Do(b.W, saving);
            True(tab.Dirty && b.Editor.Text.StartsWith("12one", StringComparison.Ordinal) && File.ReadAllText(b.Path("e.txt")) is "1one\ntwo\nthree\n" or "12one\ntwo\nthree\n", "typed meanwhile: still not saved");
            S661Do(b.W, b.W.Save(tab));
            Eq((false, "12one\ntwo\nthree\n"), (tab.Dirty, File.ReadAllText(b.Path("e.txt"))), "now it is");
            Eq(7, Directory.GetFiles(root).Length, "nothing left beside them");
        }
        finally { S662Close(b); }
    }

    /// <summary>T615 (spec 3): 取代: one, all, with a rule, as one step back; after typing the old places are not used; not while 唯讀.</summary>
    private static void T615Replace()
    {
        string root = NewDir("s662-replace");
        S621Write(Path.Combine(root, "a.txt"), "cat dog cat\r\ncat1 cat2\r\n");
        S621Write(Path.Combine(root, "many.txt"), string.Concat(Enumerable.Repeat("aa b\r\n", 60_000)));
        var b = S662Open(root);
        try
        {
            S661Do(b.W, b.W.OpenFile(b.Path("a.txt")));
            S621Key(b.Editor, Avalonia.Input.Key.H, KeyModifiers.Control);
            True(S621Has(b.Page, FindBar.BoxName) && !S621Has(b.Page, FindBar.NewName) && b.W.Message == b.Vm.T("workbench.replace.readonly"), "唯讀: only 尋找, and it says why");
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            True(S621Has(b.Page, FindBar.NewName), "編輯: 取代");
            var (box, with, count) = (Named<TextBox>(b.Page, FindBar.BoxName), Named<TextBox>(b.Page, FindBar.NewName), Named<TextBlock>(b.Page, FindBar.CountName));
            void Found() { Pump(() => !b.Page.Find.Searching); Pump(() => true); }
            box.Text = "cat";
            Found();
            with.Text = "$1bird";
            S621Click(b.Page, FindBar.OneName);
            Pump(() => b.Editor.Text.StartsWith("$1bird dog cat", StringComparison.Ordinal));
            Found();
            Eq("1 / 3", count.Text, "the next one");
            S662Type(b, "cat ", 0);
            Pump(() => b.Page.Find.Matches.Count == 4);
            S621Click(b.Page, FindBar.AllName);
            Pump(() => count.Text == string.Format(b.Vm.T("workbench.replace.done"), 4));
            Eq("$1bird $1bird dog $1bird\r\n$1bird1 $1bird2\r\n", b.Editor.Text, "all, the words as they are");
            b.Editor.Undo();
            Eq("cat $1bird dog cat\r\ncat1 cat2\r\n", b.Editor.Text, "one step back");
            Named<Avalonia.Controls.Primitives.ToggleButton>(b.Page, FindBar.RegexName).IsChecked = true;
            box.Text = @"(?<=\n)cat(\d)";
            Found();
            with.Text = "<$1>";
            S621Click(b.Page, FindBar.OneName);
            Pump(() => b.Editor.Text.EndsWith("<1> cat2\r\n", StringComparison.Ordinal));
            Found();
            S661Do(b.W, b.W.OpenFile(b.Path("many.txt")));
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            S621Key(b.Editor, Avalonia.Input.Key.H, KeyModifiers.Control);          // another file closes the bar
            Named<Avalonia.Controls.Primitives.ToggleButton>(b.Page, FindBar.RegexName).IsChecked = false;
            box.Text = "a";
            Found();
            with.Text = "xyz";
            double before = _maxUiSlice;
            _maxUiSlice = 0;
            S621Click(b.Page, FindBar.AllName);
            Pump(() => count.Text == string.Format(b.Vm.T("workbench.replace.done"), 120_000));
            Eq(string.Concat(Enumerable.Repeat("xyzxyz b\r\n", 60_000)), b.Editor.Text, "120,000 of them");
            True(_maxUiSlice < 1.5, $"pause {_maxUiSlice:0.000} s");
            _maxUiSlice = Math.Max(before, _maxUiSlice);
            b.Editor.Undo();
            Pump(() => true);
            True(!b.W.Active!.Dirty, "and back in one step");
            S661Do(b.W, b.W.SetEditing(b.W.Active, false));
            True(!S621Has(b.Page, FindBar.NewName), "唯讀: gone");
        }
        finally { S662Close(b); }
    }

    /// <summary>T616 (G6 A; spec 6): what is not saved is kept 3 seconds after the last key; after a crash it can be taken back, also when the file is
    /// another one now or gone; .env is not kept; a normal end leaves nothing; a running workbench's is never offered.</summary>
    private static void T616Recovery()
    {
        string root = NewDir("s662-crash"), stem = Path.Combine(NewDir("s662-crash-data"), "stem"), recovery = Path.Combine(stem, "recovery");
        foreach (string f in new[] { "a.txt", "b.txt", "c.txt", ".env" }) S621Write(Path.Combine(root, f), "old\n");
        string[] Kept() => Directory.Exists(recovery) ? Directory.GetFiles(recovery) : [];
        var b = S662Open(root, stem);
        True(new WorkbenchViewModel(s => s, new WorkbenchServices { OpenInSystem = _ => { } }).KeepPause == TimeSpan.FromSeconds(3), "three seconds");
        byte[] crashed;
        try
        {
            foreach (string f in new[] { "a.txt", "b.txt", "c.txt" })
            {
                S662Edit(b, f);
                S662Type(b, "沒存 " + f + " ", 0);
            }
            S661Do(b.W, b.W.OpenFile(b.Path(".env")));
            _ = b.W.SetEditing(b.W.Active!, true);
            S662Answer(b, 0);
            S662Idle(b);
            S662Type(b, "SECRET-42", 0);
            Pump(() => Kept().Length == 1 && File.ReadAllText(Kept()[0]) is var t && t.Contains("沒存 c.txt", StringComparison.Ordinal));
            Thread.Sleep(400);
            Pump(() => true);
            string text = File.ReadAllText(Kept()[0]);
            True(!text.Contains("SECRET", StringComparison.Ordinal) && !text.Contains(".env", StringComparison.Ordinal), ".env is not in it");
            // another window of the program: it runs, so nothing is offered
            var second = S662Open(root, stem);
            Pump(() => second.W.Working == 0);
            True(second.W.Asking is null, "what a running workbench keeps is not offered");
            S662Close(second);
            True(Kept().Length == 1, "and not deleted");
            crashed = File.ReadAllBytes(Kept()[0]);
            foreach (var tab in b.W.Tabs.ToList())
            {
                b.W.Select(tab);
                S661Do(b.W, b.W.Save(tab));
            }
            Pump(() => Kept().Length == 0);          // all saved: nothing to keep
        }
        finally { S662Close(b); }

        // the crash: the file of a workbench that does not run any more; meanwhile b was changed and c deleted
        foreach (string f in new[] { "a.txt", "b.txt", "c.txt" }) S621Write(Path.Combine(root, f), "old\n");
        File.WriteAllText(Path.Combine(root, "b.txt"), "theirs\n");
        File.Delete(Path.Combine(root, "c.txt"));
        string lost = Path.Combine(recovery, "session_1-dead.json");
        File.WriteAllBytes(lost, crashed);
        S662Bench Start()
        {
            var (window, vm, view) = S661Shell(stem);
            var page = S661Page(vm, view);
            vm.Workbench!.KeepPause = TimeSpan.FromMilliseconds(300);
            return new(window, vm, view, page, vm.Workbench!, root, stem);
        }
        b = Start();
        True(S662Answer(b, 2).Contains("a.txt", StringComparison.Ordinal), "it asks, with the names");
        S662Idle(b);
        S662Close(b);
        True(File.Exists(lost), "下次再問: kept");
        b = Start();
        try
        {
            S662Answer(b, 0);
            S662Idle(b);
            Eq((root, 3, true), (b.W.Root, b.W.Tabs.Count, b.W.Tabs.All(t => t is { Dirty: true, Editing: true })), "找回");
            foreach (var tab in b.W.Tabs) Eq("沒存 " + tab.FileName + " old\n", tab.Document!.Text, tab.FileName);
            Pump(() => !File.Exists(lost) && Kept().Length == 1);          // kept again for this time, then the old one goes
            var a = b.W.Tabs.Single(t => t.FileName == "a.txt");
            b.W.Select(a);
            S661Do(b.W, b.W.Save(a));
            Eq((false, "沒存 a.txt old\n"), (a.Dirty, File.ReadAllText(b.Path("a.txt"))), "saved");
            var other = b.W.Tabs.Single(t => t.FileName == "b.txt");
            b.W.Select(other);
            _ = b.W.Save(other);
            S662Answer(b, 3);
            S662Idle(b);
            Eq("theirs\n", File.ReadAllText(b.Path("b.txt")), "changed meanwhile: not written over");
            True(b.W.Tabs.Single(t => t.FileName == "c.txt").Gone, "deleted meanwhile: it says so");
        }
        finally { S662Close(b); }          // the program ends without asking, like a shutdown of Windows
        Eq(1, Kept().Length, "then it is kept for the next time");
        b = Start();
        True(S662Answer(b, 1).Contains("b.txt", StringComparison.Ordinal), "asked again");
        S662Idle(b);
        Pump(() => Kept().Length == 0);          // 放棄
        Eq("theirs\n", File.ReadAllText(b.Path("b.txt")), "the file stays");
        File.WriteAllText(Path.Combine(recovery, "session_2-dead.json"), "{ broken");
        S662Close(b);
        b = Start();
        S662Idle(b);
        True(b.W.Asking is null, "a broken one does not stop it");
        S662Close(b);
    }

    /// <summary>T617 (spec 6): another page, language, theme: what is not saved stays. Another folder, closing a tab, the folder or the window asks.</summary>
    private static void T617NothingIsLost()
    {
        string root = NewDir("s662-leave"), second = NewDir("s662-leave2"), stem = Path.Combine(NewDir("s662-leave-data"), "stem");
        foreach (string f in new[] { "a.txt", "b.txt" }) S621Write(Path.Combine(root, f), "old\n");
        S621Write(Path.Combine(second, "z.txt"), "z");
        var b = S662Open(root, stem);
        try
        {
            var tab = S662Edit(b, "a.txt");
            S662Type(b, "new ", 0);
            string Text() => b.Editor.Text;
            foreach (var n in b.Vm.Nav.Take(4))
            {
                b.Vm.Navigate(n.Key);
                Pump(() => true);
            }
            b.Vm.Navigate(ShellViewModel.WorkbenchKey);
            Pump(() => true);
            Eq(("new old\n", true, false), (Text(), tab.Dirty, b.Editor.IsReadOnly), "another page");
            foreach (string language in new[] { "en", "ar", "zh-TW" })
            {
                b.Vm.SetLanguage(language);
                Pump(() => true);
                Eq(("new old\n", true, false), (Text(), tab.Dirty, b.Editor.IsReadOnly), language);
            }
            foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            {
                b.Window.RequestedThemeVariant = theme;
                Pump(() => true);
                Eq("new old\n", Text(), "theme");
            }
            b.Editor.Undo();
            True(Text() == "old\n" && !tab.Dirty, "復原 still works");
            b.Editor.Redo();

            _ = b.W.OpenFolder(second);
            S662Answer(b, 2);
            S662Idle(b);
            Eq((root, "new old\n"), (b.W.Root, Text()), "another folder: 取消");
            _ = b.W.CloseFolder();
            S662Answer(b, 2);
            S662Idle(b);
            Eq((root, "new old\n"), (b.W.Root, Text()), "closing the folder: 取消");
            S621Key(b.Editor.TextArea, Avalonia.Input.Key.W, KeyModifiers.Control);
            // while it asks nothing under it takes a key, and the language may change
            Pump(() => b.W.Asking is not null);
            True(!b.Editor.IsEffectivelyEnabled, "nothing can be typed under the question");
            b.Vm.SetLanguage("en");
            Pump(() => true);
            True(Named<TextBlock>(b.View, AskPanel.TextName).Text!.StartsWith(b.Vm.T("workbench.ask.unsaved"), StringComparison.Ordinal), "asked in the new language");
            b.Vm.SetLanguage("zh-TW");
            Pump(() => true);
            S662Answer(b, 2);
            S662Idle(b);
            Eq("*a.txt", S661Tabs(b.W), "the tab: 取消");

            // the window
            b.Vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            b.Window.Close();
            S662Answer(b, 2);
            S662Idle(b);
            True(b.Window.IsVisible && b.Vm.CurrentKey == ShellViewModel.WorkbenchKey && tab.Dirty, "the window: 取消, and the page is shown");
            b.Window.Close();
            S662Answer(b, 0);
            Pump(() => !b.Window.IsVisible);
            Eq("new old\n", File.ReadAllText(b.Path("a.txt")), "存檔, then it closes");
        }
        finally { S662Close(b); }
        b = S662Open(root, stem);
        try
        {
            var tab = S662Edit(b, "b.txt");
            S662Type(b, "new ", 0);
            _ = b.W.OpenFolder(second);
            S662Answer(b, 0);
            S662Idle(b);
            Eq((second, "new old\n", 0), (b.W.Root, File.ReadAllText(b.Path("b.txt")), b.W.Tabs.Count), "saved, then the other folder");
            S661Do(b.W, b.W.OpenFolder(root));
            S662Edit(b, "b.txt");
            S662Type(b, "lost ", 0);
            Pump(() => Directory.Exists(Path.Combine(stem, "recovery")) && Directory.GetFiles(Path.Combine(stem, "recovery")).Length == 1);
            b.Window.Close();
            S662Answer(b, 1);
            Pump(() => !b.Window.IsVisible);
        }
        finally { S662Close(b); }
        Eq(("new old\n", 0), (File.ReadAllText(Path.Combine(root, "b.txt")), Directory.GetFiles(Path.Combine(stem, "recovery")).Length), "放棄: not written, and not kept");
    }

    /// <summary>T618 (spec 3): new files and folders, other names; the open file, what is not saved and the older versions go along; names that
    /// cannot be; .git, bin and obj; nothing can be deleted here.</summary>
    private static void T618Items()
    {
        string root = NewDir("s662-items");
        S621Write(Path.Combine(root, "src", "a.txt"), "one\n");
        S621Write(Path.Combine(root, "obj", "o.txt"), "o");
        var b = S662Open(root);
        try
        {
            S661Do(b.W, b.W.Toggle(b.W.Rows[0]));
            TreeRow Row(string name) => b.W.Rows.Single(r => r.Entry.Name == name);
            var tree = Named<ListBox>(b.Page, TreePane.TreeName);
            tree.SelectedItem = Row("a.txt");
            S621Click(b.Page, TreePane.NewFileName);
            S662Answer(b, 0, "a.txt");
            True(S662Answer(b, 0, "new.py").Contains(b.Vm.T("workbench.name.taken"), StringComparison.Ordinal), "a name that is there");
            S662Idle(b);
            Eq(("src .a.txt .new.py", "*new.py", true), (S661Rows(b.W), S661Tabs(b.W), b.W.Active!.Editing), "beside the chosen file, open and ready");
            S621Click(b.Page, TreePane.NewFolderName);
            foreach (string bad in new[] { "", " ", "..", "a/b", @"a\b", "con", "x:", "end." }) S662Answer(b, 0, bad);
            S662Answer(b, 0, "deep");
            S662Idle(b);
            True(Directory.Exists(b.Path(@"src\deep")) && Directory.GetFileSystemEntries(Path.GetDirectoryName(root)!, "b").Length == 0, "only the good name");
            _ = b.W.NewFolder(null);
            S662Answer(b, 0, "bin");
            S662Idle(b);
            Eq((b.Vm.T("workbench.item.denied"), false), (b.W.Message, Directory.Exists(b.Path("bin"))), "protected");

            // a version, then something that is not saved, then other names for the file and its folder
            var tab = S662Edit(b, @"src\a.txt");
            S662Type(b, "1", 0);
            S661Do(b.W, b.W.Save(tab));
            S662Type(b, "2", 0);
            tree.SelectedItem = Row("a.txt");
            S621Key(tree, Avalonia.Input.Key.F2);
            S662Answer(b, 0, "A.cs");
            S662Idle(b);
            Eq((b.Path(@"src\A.cs"), true, "21one\n", SyntaxLanguage.CSharp), (tab.FullPath, tab.Dirty, b.Editor.Text, tab.Language.Language), "the tab goes along, with what is not saved");
            _ = b.W.Rename(Row("A.cs"));
            S662Answer(b, 0, "a.cs");
            S662Idle(b);
            Eq("a.cs", Path.GetFileName(Directory.GetFiles(b.Path("src"), "a.cs").Single()), "only the case");
            _ = b.W.Rename(Row("src"));
            S662Answer(b, 0, "code");
            S662Idle(b);
            Eq((b.Path(@"code\a.cs"), "code .deep .a.cs .new.py"), (tab.FullPath, S661Rows(b.W)), "the folder, still open");
            S661Do(b.W, b.W.Save(tab));
            Eq((false, "21one\n"), (tab.Dirty, File.ReadAllText(b.Path(@"code\a.cs"))), "saved under the new name");
            var versions = b.W.Versions(tab);
            Wait(versions);
            Eq(2, versions.Result.Count, "the older versions came along");
            Eq(0, new LocalHistoryService(WorkbenchStorage.HistoryIn(b.Stem)).GetSnapshots(b.Path(@"src\a.txt")).Count, "and are not at the old name");
            True(!S661Do2(b, () => b.W.Rename(new TreeRow(new FolderEntry("o.txt", b.Path(@"obj\o.txt"), IsFolder: false, IsLink: false), 0)), "p.txt") && File.Exists(b.Path(@"obj\o.txt")), "obj is protected");
            Eq(b.Vm.T("workbench.item.denied"), b.W.Message, "and it says so");
            foreach (string text in new[] { "workbench.delete", "workbench.remove" }) True(!DuplexScanPDF.Dsp.ShellText.English.ContainsKey(text), "no deleting");
        }
        finally { S662Close(b); }
    }

    private static bool S661Do2(S662Bench b, Func<Task> what, string name)
    {
        _ = what();
        S662Answer(b, 0, name);
        S662Idle(b);
        return b.W.Message.Length == 0;
    }

    /// <summary>T619 (spec 3): 本機歷史: the versions, what is different, 還原 only while editing, nothing unsaved and after a yes; a damaged one.</summary>
    private static void T619History()
    {
        string root = NewDir("s662-history");
        S621Write(Path.Combine(root, "a.txt"), "v0\r\nsame\r\n");
        var b = S662Open(root);
        try
        {
            S661Do(b.W, b.W.OpenFile(b.Path("a.txt")));
            S621Click(b.Page, WN.History);
            Pump(() => !b.Page.Versions.Busy);
            True(Named<TextBlock>(b.Page, VersionsPanel.NoteName).Text!.Contains(b.Vm.T("workbench.history.none"), StringComparison.Ordinal), "none yet");
            S621Click(b.Page, VersionsPanel.CloseName);
            var tab = S662Edit(b, "a.txt");
            foreach (string v in new[] { "1", "2" })
            {
                b.Editor.Document.Replace(1, 1, v);
                S661Do(b.W, b.W.Save(tab));
            }
            S621Click(b.Page, WN.History);
            Pump(() => !b.Page.Versions.Busy && Named<ListBox>(b.Page, VersionsPanel.ListName).ItemCount == 2);
            var list = Named<ListBox>(b.Page, VersionsPanel.ListName);
            True(b.Page.Versions.DiffText.Contains("- v1", StringComparison.Ordinal) && b.Page.Versions.DiffText.Contains("+ v2", StringComparison.Ordinal), "the newest against now");
            list.SelectedIndex = 1;
            Pump(() => !b.Page.Versions.Busy && b.Page.Versions.DiffText.Contains("- v0", StringComparison.Ordinal));
            var restore = Named<LeafButton>(b.Page, VersionsPanel.RestoreName);
            True(restore.IsEnabled, "還原");
            b.Editor.Document.Insert(0, "x");
            Pump(() => true);
            True(!restore.IsEnabled, "not with something unsaved");
            b.Editor.Undo();
            Pump(() => true);
            S621Click(b.Page, VersionsPanel.RestoreName);
            S662Answer(b, 1);
            S662Idle(b);
            Eq("v2\r\nsame\r\n", File.ReadAllText(b.Path("a.txt")), "取消");
            S621Click(b.Page, VersionsPanel.RestoreName);
            S662Answer(b, 0);
            S662Idle(b);
            Eq(("v0\r\nsame\r\n", "v0\r\nsame\r\n", false), (File.ReadAllText(b.Path("a.txt")), b.Editor.Text, b.Page.Versions.IsVisible), "back");
            var versions = b.W.Versions(tab);
            Wait(versions);
            Eq(3, versions.Result.Count, "what was there is a version now");
            S661Do(b.W, b.W.SetEditing(tab, false));
            File.WriteAllText(versions.Result[0].SnapshotFilePath, "damaged");
            S621Click(b.Page, WN.History);
            Pump(() => !b.Page.Versions.Busy && list.ItemCount == 3);
            True(!restore.IsEnabled && Named<TextBlock>(b.Page, VersionsPanel.NoteName).Text!.Contains(b.Vm.T("workbench.history.damaged"), StringComparison.Ordinal), "a damaged one is said");
            list.SelectedIndex = 1;
            Pump(() => !b.Page.Versions.Busy);
            True(!restore.IsEnabled, "唯讀: only to look at");
        }
        finally { S662Close(b); }
    }

    /// <summary>T620: the differences are right: from the rows both texts can be made again; long and quite different texts do not take long.</summary>
    private static void T620Differences()
    {
        var random = new Random(662);
        for (int n = 0; n < 400; n++)
        {
            string[] ends = ["\n", "\r\n", "\r", ""];
            string Text(int lines) => string.Concat(Enumerable.Range(0, lines).Select(_ => "l" + random.Next(6) + ends[random.Next(n % 5 == 0 ? 4 : 1)]));
            string before = Text(random.Next(14)), after = random.Next(3) == 0 ? before : Text(random.Next(14));
            var diff = LineDiff.Make(before, after);
            var (old, now) = (LineDiff.Split(before), LineDiff.Split(after));
            var steps = LineDiff.Steps(old, now);
            Eq(before, string.Concat(steps.Where(s => s.Kind != '+').Select(s => old[s.Before])), "the text before, made again");
            Eq(after, string.Concat(steps.Where(s => s.Kind != '-').Select(s => now[s.After])), "the text after, made again");
            True(steps.All(s => s.Kind != ' ' || old[s.Before] == now[s.After]), "what is the same is the same");
            Eq((steps.Count(s => s.Kind == '+'), steps.Count(s => s.Kind == '-')), (diff.Added, diff.Removed), "all are counted");
            Eq(now.Count - old.Count, diff.Added - diff.Removed, "the count");
            Eq(before == after, diff.Added + diff.Removed == 0, "the same or not");
            var rows = diff.Text.Split('\n');
            for (int i = 0; i < rows.Length; i++)
            {
                if (i >= diff.Kinds.Count || diff.Kinds[i] == '…') continue;
                int number = int.Parse(rows[i][..6], System.Globalization.CultureInfo.InvariantCulture);
                string said = rows[i][9..].Replace(" ␍␊", "").Replace(" ␊", "");
                said = said.Replace(" ␍", "");
                Eq((diff.Kinds[i] == '-' ? old : now)[number - 1].TrimEnd('\r', '\n'), said, "line " + number);
            }
        }
        True(LineDiff.Make("a\r\nb\r\n", "a\nb\n").Text.Contains("␍␊", StringComparison.Ordinal) && LineDiff.Make("a\nb\n", "a\nb").Text.Contains("␊", StringComparison.Ordinal), "only the line ends: they are shown");
        string big = string.Concat(Enumerable.Range(0, 100_000).Select(i => "line " + i + "\n"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var one = LineDiff.Make(big, big.Replace("line 50000\n", "other\n"));
        Eq((1, 1, 9), (one.Added, one.Removed, one.Kinds.Count), "one line of 100,000");
        var all = LineDiff.Make(big, big.Replace("line", "LINE"));
        True(all.Cut && all is { Added: 100_000, Removed: 100_000 }, "all different");
        True(watch.Elapsed.TotalSeconds < 10, $"{watch.Elapsed.TotalSeconds:0.0} s");
    }

    /// <summary>T621 (spec 6): typing in the middle of 100,000 lines with everything on: each key under 50 ms, no pause of 1.5 s; the colours move along and
    /// are then as if made anew; what is folded stays folded.</summary>
    private static void T621TypingSpeed()
    {
        string root = NewDir("s662-speed");
        File.WriteAllText(Path.Combine(root, "a.cs"), "class A\n{\n" + string.Concat(Enumerable.Range(0, 99_996).Select(i => i % 10 == 0 ? "    void M" + i + "() {\n" : i % 10 == 9 ? "    }\n" : "        int value = " + i + ";   // 註\n")) + "}\n");
        var b = S662Open(root);
        try
        {
            double before = _maxUiSlice;
            _maxUiSlice = 0;
            var tab = S662Edit(b, "a.cs");
            b.Editor.ScrollToLine(50_000);
            Pump(() => true);
            b.Page.Code.Folding!.AllFoldings.Last().IsFolded = true;
            b.Editor.CaretOffset = b.Editor.Document.GetLineByNumber(50_005).EndOffset;
            var times = new List<double>();
            for (int i = 0; i < 60; i++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                b.Editor.TextArea.PerformTextInput(i % 20 == 19 ? "\n" : "1");
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            Measurements["s662_type_median_ms"] = Math.Round(times[30], 1);
            Measurements["s662_type_longest_ms"] = Math.Round(times[^1], 1);
            True(times[30] < 50, $"typing: {times[30]:0.0} ms in the middle");
            string Parts(SyntaxSpans all, string text, int from, int to) => string.Join("|", all.In(from, to).Where(s => s.End > s.Start).Select(s => s.Kind + ":" + text[s.Start..s.End]));
            string now = b.Editor.Text;
            var fresh = LightweightSyntaxHighlighter.Spans(now, "a.cs");
            int far = b.Editor.Document.GetLineByNumber(60_000).Offset;
            Eq(Parts(fresh, now, far, far + 500), Parts(tab.Colours, now, far, far + 500), "below, the colours moved along");
            int painting = tab.Painting;
            Pump(() => tab.Colours.Count == fresh.Count && Parts(fresh, now, 0, now.Length) == Parts(tab.Colours, now, 0, now.Length), 30);
            Pump(() => b.Page.Code.Folding!.AllFoldings.Count(f => f.IsFolded) == 1);
            Eq(painting, tab.Painting, "made once");
            Pump(() => Directory.Exists(Path.Combine(b.Stem, "recovery")) && Directory.GetFiles(Path.Combine(b.Stem, "recovery"), "*.json").Length == 1, 30);
            S661Do(b.W, b.W.Save(tab));
            Eq((false, now), (tab.Dirty, File.ReadAllText(b.Path("a.cs"))), "saved");
            // all lines one step in, and back
            foreach (int lines in new[] { 1_000, 100_000 })
            {
                var part = System.Diagnostics.Stopwatch.StartNew();
                b.Editor.Select(0, b.Editor.Document.GetLineByNumber(lines).EndOffset);
                S662Press(b, PhysicalKey.Tab);
                Measurements["s662_indent_" + lines + "_lines_s"] = Math.Round(part.Elapsed.TotalSeconds, 2);
                True(part.Elapsed.TotalSeconds < 1.5, $"{lines} lines: {part.Elapsed.TotalSeconds:0.00} s");
                Eq(now.Length + 4 * lines, b.Editor.Document.TextLength, "every line");
                S662Press(b, PhysicalKey.Tab, RawInputModifiers.Shift);
                Eq(now, b.Editor.Text, "Shift+Tab");
                b.Editor.Undo();
                part.Restart();
                b.Editor.Undo();
                Pump(() => true);
                True(part.Elapsed.TotalSeconds < 1.5, $"back: {part.Elapsed.TotalSeconds:0.00} s");
                Eq(now, b.Editor.Text, "back");
            }
            Measurements["s662_longest_pause_s"] = Math.Round(_maxUiSlice, 3);
            _maxUiSlice = Math.Max(Math.Max(before, _maxUiSlice), times[^1] / 1000);
            True(_maxUiSlice < 1.5, $"the longest pause: {_maxUiSlice:0.000} s");
        }
        finally { S662Close(b); }
        // the moving itself, against spans made anew from simple words
        var random = new Random(3);
        string text2 = string.Concat(Enumerable.Range(0, 200).Select(i => "word" + i + " = " + i + ";\n"));
        var moved = LightweightSyntaxHighlighter.Spans(text2, "a.cs");
        for (int n = 0; n < 200; n++)
        {
            int at = random.Next(text2.Length), cut = Math.Min(random.Next(8), text2.Length - at);
            string put = new(' ', random.Next(6));
            text2 = text2.Remove(at, cut).Insert(at, put);
            moved.Edited(at, cut, put.Length);
            int last = 0;
            foreach (var (start, end, _) in moved.In(0, text2.Length))
            {
                True(start >= last && end >= start && end <= text2.Length, "in order and inside the text");
                last = end;
            }
        }
    }

    /// <summary>T622 (G6 A; spec 4): 設定 shows how much is kept and deletes it after a yes, but not what is being typed now; nothing of a file's text
    /// is in what Leaf Chat gets, and chat code cannot save.</summary>
    private static void T622SettingsAndChat()
    {
        string root = NewDir("s662-kept"), stem = Path.Combine(NewDir("s662-kept-data"), "stem");
        S621Write(Path.Combine(root, "a.txt"), "old\n");
        var b = S662Open(root, stem);
        try
        {
            var tab = S662Edit(b, "a.txt");
            S662Type(b, "new ", 0);
            S661Do(b.W, b.W.Save(tab));
            S662Type(b, "UNSAVED-WORD ", 0);
            Pump(() => Directory.Exists(Path.Combine(stem, "recovery")) && Directory.GetFiles(Path.Combine(stem, "recovery")).Length == 1);
            True(!b.Vm.EditorHolds, "only typed: Leaf Chat 對接 does not wait");
            File.WriteAllText(Path.Combine(stem, "recovery", "session_9-dead.json"), "{}");
            b.Vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => S621Has(b.View, "WorkbenchKeptClear") && Named<LeafButton>(b.View, "WorkbenchKeptClear").IsEnabled);
            int asked = 0;
            b.View.ConfirmClose = _ => Task.FromResult(++asked > 1);
            S621Click(b.View, "WorkbenchKeptClear");
            string snaps() => string.Join(" ", Directory.GetFiles(Path.Combine(stem, "local-history"), "*", SearchOption.AllDirectories).Select(Path.GetExtension).Order());
            Eq(".json .snap", snaps(), "not without a yes");
            S621Click(b.View, "WorkbenchKeptClear");
            Pump(() => snaps().Length == 0);
            Eq((2, 1), (asked, Directory.GetFiles(Path.Combine(stem, "recovery")).Length), "what is typed now is still kept");
            Eq("new old\n", File.ReadAllText(b.Path("a.txt")), "the file stays");
            b.Vm.Navigate(ShellViewModel.WorkbenchKey);
            Pump(() => true);
            S661Do(b.W, b.W.Save(tab));
            Eq((false, "UNSAVED-WORD new old\n"), (tab.Dirty, File.ReadAllText(b.Path("a.txt"))), "saving goes on");
            _ = b.W.Close(tab);
            string app = Path.Combine(_repo, "app");
            foreach (string folder in new[] { "Dsp.UI/Chat", "Dsp.UI/HomeChat", "Leaf.Tools", "Leaf.Agents", "Leaf.Bridge" })
                foreach (string file in Directory.GetFiles(Path.Combine(app, folder), "*.cs", SearchOption.AllDirectories))
                    if (!file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                        True(!File.ReadAllText(file).Contains("HumanWorkspaceFileService", StringComparison.Ordinal), file + " cannot save the person's files");
            // S6.LH5 (user 2026-12-28:「T622、T674 照建議改」): Leaf Chat may name the 工作台 (LH5 G1-G13 A: it reads the folder, proposes, puts back
            // what the person agreed to); what it may not do is save a file by itself or read the text of an open tab. Before: any of
            // .Workbench, WorkbenchViewModel, WorkbenchPage, DocumentTab.
            foreach (string file in Directory.GetFiles(Path.Combine(app, "Dsp.UI"), "*.cs", SearchOption.AllDirectories).Where(f => Path.GetRelativePath(app, f).Contains("Chat", StringComparison.OrdinalIgnoreCase)))          // CHAT_RISKS: only the path under app\ (user 2026-12-27)
                True(!System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(file), @"DocumentTab|WorkbenchPage|\.Tabs\b|RestoreSnapshotAsync|HumanWorkspaceFileService|\b(w|Workbench|vm\.Workbench!?)\.Save(All|As)?\("),
                    file + " does not save a file by itself, nor read an open tab's text");
        }
        finally { S662Close(b); }
    }

    /// <summary>T623: Enter keeps the indentation and goes one step in after ":" and "{"; Tab writes what the file uses; pasted lines get the file's
    /// ends; a screen reader knows that it can be written in.</summary>
    private static void T623Indentation()
    {
        string root = NewDir("s662-indent");
        S621Write(Path.Combine(root, "a.py"), "def f():\r\n    x = 1\r\n");
        S621Write(Path.Combine(root, "b.cs"), "class A\n{\n\tvoid M() {\n\t}\n}\n");
        var b = S662Open(root);
        try
        {
            S662Edit(b, "a.py");
            void Enter(int line)
            {
                b.Editor.CaretOffset = b.Editor.Document.GetLineByNumber(line).EndOffset;
                S662Press(b, PhysicalKey.Enter);
                S662Type(b, "y");
            }
            Enter(1);
            Eq("def f():\r\n    y\r\n    x = 1\r\n", b.Editor.Text, "one step in after :");
            Enter(3);
            Eq("def f():\r\n    y\r\n    x = 1\r\n    y\r\n", b.Editor.Text, "the same as before");
            S662Press(b, PhysicalKey.Tab);
            Eq("    y   ", b.Editor.Document.GetText(b.Editor.Document.GetLineByNumber(4)), "Tab writes spaces here");
            var peer = ControlAutomationPeer.CreatePeerForElement(b.Editor.TextArea).GetProvider<IValueProvider>()!;
            True(!peer.IsReadOnly, "a screen reader is told");
            peer.SetValue("spoken");
            Eq("spoken", b.Editor.Document.GetText(b.Editor.Document.GetLineByNumber(4)), "and can write the line");
            S662Edit(b, "b.cs");
            Enter(3);
            Eq("class A\n{\n\tvoid M() {\n\t\ty\n\t}\n}\n", b.Editor.Text, "a file with tabs gets tabs");
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            foreach (var tab in b.W.Tabs) Wait(b.W.Save(tab));
        }
        finally { S662Close(b); }
    }

    private static void S662Shots(string dir)
    {
        Directory.CreateDirectory(dir);
        string root = NewDir("s662-shots");
        S621Write(Path.Combine(root, "src", "main.py"), "import os\n\n\ndef run(name):\n    print(\"你好\", name)\n\n\nif __name__ == \"__main__\":\n    run(\"Leaf\")\n");
        S621Write(Path.Combine(root, "README.md"), "# Leaf\n");
        var b = S662Open(root);
        try
        {
            void Shot(string name)
            {
                for (int i = 0; i < 4; i++) Pump(() => true);
                using var frame = b.Window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            (b.Window.Width, b.Window.Height) = (1280, 800);
            S661Do(b.W, b.W.Toggle(b.W.Rows[0]));
            var tab = S662Edit(b, @"src\main.py");
            foreach (string v in new[] { "# 第一版\n", "# 第二版\n" })
            {
                S662Type(b, v, 0);
                S661Do(b.W, b.W.Save(tab));
            }
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                string t = theme == ThemeVariant.Dark ? "dark" : "light";
                b.Window.RequestedThemeVariant = theme;
                S662Type(b, "x", 0);
                S621Key(b.Editor, Avalonia.Input.Key.H, KeyModifiers.Control);
                Shot(t + "-edit");
                b.Page.Find.Close();
                _ = b.W.Close(tab);
                Pump(() => b.W.Asking is not null);
                Shot(t + "-ask");
                S662Answer(b, 2);
                b.Editor.Undo();
                S621Click(b.Page, WN.History);
                Pump(() => !b.Page.Versions.Busy);
                Shot(t + "-history");
                b.W.Compare(null);
            }
            b.Vm.SetLanguage("ar");
            S662Type(b, "x", 0);
            Shot("dark-edit-ar");
            b.Vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            Named<LeafButton>(b.View, "WorkbenchKeptClear").BringIntoView();
            b.Vm.SetLanguage("zh-TW");
            Pump(() => true);
            Named<LeafButton>(b.View, "WorkbenchKeptClear").BringIntoView();
            Shot("dark-settings");
        }
        finally { S662Close(b); }
    }
}
