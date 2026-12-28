using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Sync;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83u (spec _handoff/SYNC_S3_SPEC_zh_TW.md, W1, W2, G2 all A, the user 2026-12-27): a note in a window of its own is known to
/// the sync and reads the note again when another computer's version came (no copy); each part tells what it has open; 刪除雲端上的
/// Leaf 資料 says what is there and deletes every kind. Only the tests' own folders; nothing reaches the network.</summary>
internal static partial class Program
{
    /// <summary>T921 (W1, W2 A): the parts' open files together, the one with most to keep winning (未存 over 開著 over 只能看); a part gone
    /// is no longer asked. A note only shown (只能看) is written like a closed one: another computer's version is taken, no copy; the same
    /// note not saved elsewhere still waits for the next sync.</summary>
    private static void T921SyncOpenParts()
    {
        var parts = new OpenFiles();
        string root = NewDir("t921-parts");
        string a = Path.Combine(root, "a.tnote"), b = Path.Combine(root, "b.tnote");
        int arrived = 0;
        var window = parts.Add(OpenFiles.NotesKind, () => [(a, NoteOpen.Shown), (b, NoteOpen.Shown)], () => arrived++);
        var other = parts.Add("chats", () => [(a, NoteOpen.Unsaved)]);
        var open = new Dictionary<string, NoteOpen>(StringComparer.OrdinalIgnoreCase) { [a] = NoteOpen.Unsaved };
        parts.Into(OpenFiles.NotesKind, open);
        Eq(NoteOpen.Unsaved, open[a], "not saved in the notes centre: stays so");
        Eq(NoteOpen.Shown, open[b], "only shown in a window");
        parts.Arrived(OpenFiles.NotesKind);
        Eq(1, arrived, "told once (another kind is not told)");
        window.Dispose();
        window.Dispose();
        var after = new Dictionary<string, NoteOpen>(StringComparer.OrdinalIgnoreCase);
        parts.Into(OpenFiles.NotesKind, after);
        Eq(0, after.Count, "the window closed: nothing open");
        Eq(0, parts.Count(OpenFiles.NotesKind), "gone");
        other.Dispose();

        // the sync: shown → written, no copy; not saved → waits
        var files = new FolderProvider(NewDir("t921-remote"));
        var x = S683sPc("t921x");
        var y = S683sPc("t921y");
        S683sWrite(x.Note("n.tnote"), "first", 60);
        x.Run(files);
        y.Run(files);
        S683sWrite(x.Note("n.tnote"), "newer", 10);
        x.Run(files);
        y.Open[y.Note("n.tnote")] = NoteOpen.Shown;
        var r = y.Run(files);
        Eq("1|0|0", $"{r.Downloaded}|{r.Conflicts}|{r.Skipped}", "taken, no conflict, not skipped");
        Eq("newer", File.ReadAllText(y.Note("n.tnote")), "the other computer's version");
        Eq(0, S683sCopies(y.Root).Length, "no copy beside it");
        S683sWrite(x.Note("n.tnote"), "newest", 5);
        x.Run(files);
        y.Open[y.Note("n.tnote")] = NoteOpen.Unsaved;
        Eq(1, y.Run(files).Skipped, "not saved: the next sync");
        Eq("newer", File.ReadAllText(y.Note("n.tnote")), "not written over");
    }

    /// <summary>T922 (W1 A, screen): a note opened in a window of its own is known to the sync as shown; another computer's version comes:
    /// the file is written (no copy) and the window reads the note again; closed, it is no longer known.</summary>
    private static void T922SyncNoteWindow()
    {
        string root = Path.Combine(NewDir("t922"), "課堂筆記");
        Directory.CreateDirectory(root);
        SaveNote(root, "Week 1", "first words");
        File.SetLastWriteTimeUtc(Path.Combine(root, "Week 1.tnote"), DateTime.UtcNow.AddMinutes(-60));
        string shell = NewDir("t922-shell");
        new ShellSettings { DataDirectory = shell }.SaveLanguageChoice("zh-TW");
        var (window, vm, view) = Open(Services(NotesEnv([root], out _), shell));
        try
        {
            vm.Prefs.Animations = ShellSettings.AnimationsOff;
            vm.Navigate("notes");
            var notes = vm.Notes!;
            Pump(() => !notes.IsLoading && notes.Entries.Count == 1, 10);
            string path = Path.GetFullPath(notes.Entries[0].Path);
            False(vm.OpenNotes().ContainsKey(path), "not open yet");
            var extra = view.OpenNoteWindow(notes.Entries[0])!;
            NoteDetailViewModel Shown() => (NoteDetailViewModel)extra.GetVisualDescendants().OfType<NoteDetailView>().First().DataContext!;
            var first = Shown();
            Pump(() => !first.Loading, 10);
            True(first.Pages.Single().FlowText.Contains("first words", StringComparison.Ordinal), "the note as it was");
            Eq(NoteOpen.Shown, vm.OpenNotes()[path], "known to the sync: shown");

            // this computer and another one share a sync folder; the other one changes the note
            var files = new FolderProvider(NewDir("t922-remote"));
            var here = new NotesSync(NewDir("t922-syncdata")) { Roots = () => [root], Documents = NewDir("t922-docs"), DeviceName = "here" };
            here.Open = p => vm.OpenNotes().TryGetValue(Path.GetFullPath(p), out var o) ? o : NoteOpen.Closed;
            var st = here.Load();
            st.On = true;
            here.Save(st);
            var other = S683sPc("t922other");
            here.Sync(files, Path.Combine(NewDir("t922-bk"), "a"));
            other.Run(files);
            SaveNote(other.Root, "Week 1", "words from the other computer");
            other.Run(files);
            var r = here.Sync(files, Path.Combine(NewDir("t922-bk"), "b"));
            Eq("1|0|0", $"{r.Downloaded}|{r.Conflicts}|{r.Skipped}", "written, no copy");
            Eq(0, S683sCopies(root).Length, "no copy beside it");
            vm.NotesArrived();
            Pump(() => !ReferenceEquals(Shown(), first) && !Shown().Loading, 10);
            True(Shown().Pages.Single().FlowText.Contains("words from the other computer", StringComparison.Ordinal), "the window read it again");
            True(first.IsWindowCopy && Shown().IsWindowCopy && !Shown().CanEdit, "still for reading");

            extra.Close();
            Pump(() => !extra.IsVisible, 5);
            False(vm.OpenNotes().ContainsKey(path), "closed: no longer known");
            Eq(0, vm.OpenFiles.Count(OpenFiles.NotesKind), "the window told it was gone");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T923 (G2 A, screen): 刪除雲端上的 Leaf 資料 first says what is there (the sync file, history, notes and conversations
    /// another computer sent, though this one syncs neither); 刪除 waits for the count; 刪除 removes every kind; no network.</summary>
    private static void T923SyncDeleteAll()
    {
        var w = S683rOpen("t923", otherSide: true);
        try
        {
            S683rStart(w);
            Click415(Wait415(w.Panel, SyncNames.StartWindow), SyncNames.StartMerge);
            Message415(w.Panel);
            // another computer sent notes and a conversation (this one ticked neither)
            var notesPc = S683sPc("t923notes");
            S683sWrite(notesPc.Note("a.tnote"), "a", 10);
            S683sWrite(notesPc.Note("b.tnote"), "b", 10);
            notesPc.Run(new FolderProvider(w.Remote));
            var chatPc = S683tComputer("t923chat");
            S683tSay(chatPc, S683tNew("問題", "你好", "你好！"), 10);
            chatPc.Run(new FolderProvider(w.Remote));
            var hwPc = S683vComputer("t923hw");          // S6.83v: and handwriting memory
            S683vWrite(hwPc, "甲");
            hwPc.Run(new FolderProvider(w.Remote));
            var pjPc = S683wComputer("t923pj");          // S6.83w: and a project
            S683wProject(pjPc, "專案");
            pjPc.Run(new FolderProvider(w.Remote));
            string kept = Path.Combine(w.Remote, FolderProvider.NotesFolder);
            True(Directory.Exists(kept), "the notes and conversations are in the sync folder");
            False(w.Vm.Sync!.Notes.Load().On || w.Vm.Sync.Chats.Load().On, "this computer syncs neither");

            Click415(w.Panel, SyncNames.Delete);
            var ask = Wait415(w.Panel, SyncNames.DeleteWindow);
            var counts = Need415<TextBlock>(ask, SyncNames.DeleteCounts);
            Pump(() => counts.Text != "正在數雲端上有哪些資料…", 10);
            // S6.83w (G2 A, the user 2026-12-27: the projects too): was "…、1 個 Leaf Chat 對話、手寫記憶（有）。"
            Eq("會刪掉全部：設定和使用統計（有）、3 筆歷史紀錄、2 篇筆記、1 個 Leaf Chat 對話、1 個專案、手寫記憶（有）。", counts.Text, "what is there");
            True(Need415<Button>(ask, SyncNames.DeleteYes).IsEnabled, "刪除 once counted");
            True(Need415<Button>(ask, SyncNames.DeleteCancel).IsDefault, "取消 still the default");
            Click415(ask, SyncNames.DeleteYes);
            Pump(() => !File.Exists(S683rFile(w)) && !Directory.Exists(kept) && S683rProvider(w) == "none", 10);
            Pump(() => Need415<TextBlock>(w.Panel, SyncNames.Mode).Text == "目前：訪客模式，資料只在這台電腦。", 5);
            Eq("a", File.ReadAllText(notesPc.Note("a.tnote")), "the other computer's notes stay there");
            Eq(0, w.Hooks.Http.Calls.Count, "no network");
        }
        finally { Close(w.Window, w.Vm); }
    }
}
