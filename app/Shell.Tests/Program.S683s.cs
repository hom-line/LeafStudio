using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Sync;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83s (spec _handoff/S6_83s_NOTES_SYNC_SPEC_zh_TW.md, N1–N8 all A, the user 2026-12-26): the notes sync. Two fake computers
/// (their own data, notes and Documents folders) share one throw-away sync folder; the Google files go to a fake HTTP handler. Nothing
/// reaches the network or a real folder.</summary>
internal static partial class Program
{
    /// <summary>A sync folder that counts what is written.</summary>
    private sealed class S683sFiles(ISyncFiles inner) : ISyncFiles
    {
        public List<string> Puts { get; } = [];
        public byte[]? Get(string name) => inner.Get(name);
        public void Put(string name, byte[] data) { Puts.Add(name); inner.Put(name, data); }
        public void Remove(string name) => inner.Remove(name);
        public void RemoveAll() => inner.RemoveAll();
    }

    private sealed class S683sComputer
    {
        public required NotesSync Sync;
        public required string Root, Data, Documents;
        public Dictionary<string, NoteOpen> Open = new(StringComparer.OrdinalIgnoreCase);
        public DateTimeOffset Now = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);
        public List<string> Roots = [];
        public string Note(string name) => Path.Combine(Root, name);
        public string Backup() => Path.Combine(Data, "_to_delete", "sync-" + Guid.NewGuid().ToString("N")[..6]);
        public NotesReport Run(ISyncFiles files, SyncStart how = SyncStart.Merge) => Sync.Sync(files, Backup(), how);
    }

    /// <summary>One computer: its notes folder named <paramref name="folderName"/> (the same name on both: they match), sync on.</summary>
    private static S683sComputer S683sPc(string tag, string folderName = "課堂筆記")
    {
        string top = NewDir(tag);
        var pc = new S683sComputer { Root = Path.Combine(top, "where-" + tag, folderName), Data = Path.Combine(top, "data"), Documents = Path.Combine(top, "docs"), Sync = null! };
        Directory.CreateDirectory(pc.Root);
        pc.Roots.Add(pc.Root);
        pc.Sync = new NotesSync(pc.Data)
        {
            Roots = () => pc.Roots, ReviewDir = Path.Combine(top, "review"), Documents = pc.Documents, AddRoot = r => pc.Roots.Add(r),
            Now = () => pc.Now, DeviceName = tag,
        };
        pc.Sync.Open = p => pc.Open.TryGetValue(p, out var o) ? o : NoteOpen.Closed;
        var st = pc.Sync.Load();
        st.On = true;
        pc.Sync.Save(st);
        return pc;
    }

    private static void S683sWrite(string path, string text, int minutesAgo)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-minutesAgo));
    }

    private static string[] S683sCopies(string root) =>
        Directory.GetFiles(root, "*（另一台電腦的版本 *", SearchOption.AllDirectories);

    /// <summary>T842 (N1, N2 A): a note goes to the other computer, whose folder of the same name is elsewhere; a folder it does not
    /// have goes to Documents\Leaf Studio 同步的筆記 and is added to the notes centre; 文字核對 files go too; only what changed is sent
    /// again; an unticked folder stays.</summary>
    private static void T842NotesTravel()
    {
        var files = new S683sFiles(new FolderProvider(NewDir("t842-remote")));
        var a = S683sPc("t842a");
        var b = S683sPc("t842b");
        S683sWrite(a.Note("week1.tnote"), "one", 30);
        S683sWrite(a.Note(Path.Combine("sub", "week2.tncanvas")), "two", 30);
        S683sWrite(a.Note("readme.txt"), "not a note", 30);
        string other = Path.Combine(NewDir("t842-other"), "研究");
        S683sWrite(Path.Combine(other, "idea.tnote"), "idea", 30);
        a.Roots.Add(other);
        S683sWrite(Path.Combine(a.Data, "..", "review", "r1.json"), "{}", 30);
        var r = a.Run(files);
        Eq(4, r.Uploaded, "three notes and one 文字核對 file");
        r = b.Run(files);
        Eq(4, r.Downloaded, "all four arrived");
        Eq("one", File.ReadAllText(b.Note("week1.tnote")), "in b's folder of the same name");
        Eq("two", File.ReadAllText(b.Note(Path.Combine("sub", "week2.tncanvas"))), "with its sub-folder");
        False(File.Exists(b.Note("readme.txt")), "only notes");
        string placed = Path.Combine(b.Documents, NotesSync.OwnFolder, "研究");
        Eq("idea", File.ReadAllText(Path.Combine(placed, "idea.tnote")), "a folder b does not have: Documents\\Leaf Studio 同步的筆記");
        True(b.Roots.Contains(placed), "and added to the notes centre");
        True(File.Exists(Path.Combine(b.Data, "..", "review", "r1.json")), "文字核對 too");

        files.Puts.Clear();
        S683sWrite(a.Note("week1.tnote"), "one, more", 5);
        r = a.Run(files);
        Eq(1, r.Uploaded, "only the changed note");
        Eq(2, files.Puts.Count, "its content and the list");
        Eq(0, a.Run(files).Uploaded, "nothing changed: nothing sent");

        var st = b.Sync.Load();
        st.Folders["研究"] = false;
        b.Sync.Save(st);
        S683sWrite(Path.Combine(placed, "idea.tnote"), "idea changed on b", 1);
        b.Run(files);
        a.Run(files);
        Eq("idea", File.ReadAllText(Path.Combine(other, "idea.tnote")), "an unticked folder is not synced");
        Eq("one, more", File.ReadAllText(b.Note("week1.tnote")), "the rest is");
    }

    /// <summary>T843 (N6 A): both changed since the last sync: the newer stays, the other beside it as 「（另一台電腦的版本 日期）」, both
    /// contents kept on both computers; only one side changed is no conflict.</summary>
    private static void T843NotesConflict()
    {
        var files = new FolderProvider(NewDir("t843-remote"));
        var a = S683sPc("t843a");
        var b = S683sPc("t843b");
        S683sWrite(a.Note("n.tnote"), "start", 60);
        a.Run(files);
        b.Run(files);
        S683sWrite(b.Note("n.tnote"), "b only", 30);
        Eq(0, b.Run(files).Conflicts, "one side changed: no conflict");
        Eq(0, a.Run(files).Conflicts, "and none here");
        Eq("b only", File.ReadAllText(a.Note("n.tnote")), "simply arrived");

        S683sWrite(a.Note("n.tnote"), "a newer", 2);
        S683sWrite(b.Note("n.tnote"), "b older", 20);
        Eq(0, a.Run(files).Conflicts, "a first: nothing on the other side changed yet");
        var r = b.Run(files);
        Eq(1, r.Conflicts, "b changed it too: a conflict");
        Eq("a newer", File.ReadAllText(b.Note("n.tnote")), "the newer stays");
        var copy = S683sCopies(b.Root).Single();
        Eq("b older", File.ReadAllText(copy), "the other beside it");
        True(Path.GetFileName(copy).StartsWith("n（另一台電腦的版本 ", StringComparison.Ordinal) && copy.EndsWith("）.tnote", StringComparison.Ordinal), "named: " + Path.GetFileName(copy));
        a.Run(files);
        Eq("b older", File.ReadAllText(S683sCopies(a.Root).Single()), "the copy reached a too");
        Eq(0, a.Run(files).Conflicts + b.Run(files).Conflicts, "settled");
    }

    /// <summary>T844 (N5 A): deleted on one computer, moved to _to_delete on the other (never deleted); the mark goes after 90 days;
    /// deleted here but changed there: the change wins.</summary>
    private static void T844NotesDelete()
    {
        var remote = NewDir("t844-remote");
        var files = new FolderProvider(remote);
        var a = S683sPc("t844a");
        var b = S683sPc("t844b");
        S683sWrite(a.Note("gone.tnote"), "bye", 60);
        S683sWrite(a.Note("kept.tnote"), "kept", 60);
        a.Run(files);
        b.Run(files);
        File.Delete(a.Note("gone.tnote"));
        Eq(1, a.Run(files).Removed, "the deletion is marked");
        var r = b.Run(files);
        Eq(1, r.Removed, "b moves it away");
        False(File.Exists(b.Note("gone.tnote")), "not in b's folder");
        True(Directory.GetFiles(Path.Combine(b.Data, "_to_delete"), "gone.tnote", SearchOption.AllDirectories).Length == 1, "but in b's _to_delete");
        string list = File.ReadAllText(Path.Combine(remote, FolderProvider.NotesFolder, NotesSync.ListFile));
        True(list.Contains("\"deleted\"", StringComparison.Ordinal), "the mark is kept");
        a.Now = a.Now.AddDays(91);
        S683sWrite(a.Note("kept.tnote"), "kept, changed", 1);
        a.Run(files);
        list = File.ReadAllText(Path.Combine(remote, FolderProvider.NotesFolder, NotesSync.ListFile));
        False(list.Contains("gone.tnote", StringComparison.Ordinal), "90 days later the mark is gone");

        File.Delete(b.Note("kept.tnote"));
        S683sWrite(a.Note("kept.tnote"), "kept, changed again", 0);
        a.Run(files);
        b.Run(files);
        Eq("kept, changed again", File.ReadAllText(b.Note("kept.tnote")), "deleted on b, changed on a: the change wins");
    }

    /// <summary>T845 (N3 A): a note over 50 MB stays and is listed.</summary>
    private static void T845NotesTooBig()
    {
        var files = new S683sFiles(new FolderProvider(NewDir("t845-remote")));
        var a = S683sPc("t845a");
        using (var f = File.Create(a.Note("huge.tnote"))) f.SetLength(NotesSync.MaxBytes + 1);
        S683sWrite(a.Note("small.tnote"), "small", 10);
        var r = a.Run(files);
        Eq("課堂筆記/huge.tnote", string.Join("|", r.TooBig), "listed");
        Eq(1, r.Uploaded, "only the small one went");
        True(files.Puts.All(p => p == NotesSync.ListFile || p.StartsWith("n-", StringComparison.Ordinal)) && files.Puts.Count == 2, "nothing big was written");
        Eq("課堂筆記/huge.tnote", string.Join("|", a.Sync.Load().TooBig), "kept for the panel");
    }

    /// <summary>T846 (N7 A): a note open with unsaved changes waits for the next sync; one open is never written over (what came is
    /// saved as the other computer's version); once closed it syncs.</summary>
    private static void T846NotesOpen()
    {
        var files = new FolderProvider(NewDir("t846-remote"));
        var a = S683sPc("t846a");
        var b = S683sPc("t846b");
        S683sWrite(a.Note("n.tnote"), "start", 60);
        a.Run(files);
        b.Run(files);
        S683sWrite(a.Note("n.tnote"), "a editing", 5);
        a.Open[a.Note("n.tnote")] = NoteOpen.Unsaved;
        var r = a.Run(files);
        Eq(1, r.Skipped, "unsaved: waits");
        Eq(0, r.Uploaded, "nothing sent");
        a.Open.Clear();
        Eq(1, a.Run(files).Uploaded, "closed: sent");

        b.Open[b.Note("n.tnote")] = NoteOpen.Open;
        r = b.Run(files);
        Eq("start", File.ReadAllText(b.Note("n.tnote")), "the open note is not written over");
        Eq("a editing", File.ReadAllText(S683sCopies(b.Root).Single()), "what came is beside it");
        Eq(1, r.Conflicts, "said as a conflict copy");
        Eq(0, b.Run(files).Conflicts, "still open: not copied again");
        b.Open.Clear();
        b.Run(files);
        Eq("a editing", File.ReadAllText(b.Note("n.tnote")), "closed: it arrives");
        a.Run(files);
        Eq("a editing", File.ReadAllText(a.Note("n.tnote")), "and a's own note was never turned back");
    }

    /// <summary>T847 (N8 A, core): the first notes sync with notes on both sides: 合併 keeps both (a note different on the two is a
    /// conflict copy); 只用另一邊的 moves this computer's to _to_delete; 只用這台的 keeps the other side's copy in _to_delete.</summary>
    private static void T847NotesFirst()
    {
        foreach (var how in new[] { SyncStart.Merge, SyncStart.Cloud, SyncStart.This })
        {
            var files = new FolderProvider(NewDir("t847-remote"));
            var a = S683sPc("t847a");
            var b = S683sPc("t847b");
            S683sWrite(a.Note("both.tnote"), "a's", 30);
            S683sWrite(a.Note("only-a.tnote"), "a only", 30);
            a.Run(files);
            S683sWrite(b.Note("both.tnote"), "b's", 20);
            S683sWrite(b.Note("only-b.tnote"), "b only", 20);
            var peek = b.Sync.Peek(files);
            True(NotesSync.NeedsAsk(peek) && peek.Remote == 2 && peek.Local == 2, how + ": asked, with 2 and 2");
            string backup = Path.Combine(b.Data, "_to_delete", "sync-first");
            b.Sync.Sync(files, backup, how);
            False(NotesSync.NeedsAsk(b.Sync.Peek(files)), how + ": asked once");
            string[] names = [.. Directory.GetFiles(b.Root).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];
            switch (how)
            {
                case SyncStart.Merge:
                    Eq(4, names.Length, "合併: both, the one different twice: " + string.Join("|", names));
                    Eq("b's", File.ReadAllText(b.Note("both.tnote")), "the newer stays");
                    Eq("a's", File.ReadAllText(S683sCopies(b.Root).Single()), "the other beside it");
                    True(File.Exists(b.Note("only-a.tnote")) && File.Exists(b.Note("only-b.tnote")), "both sides' notes");
                    break;
                case SyncStart.Cloud:
                    Eq("both.tnote|only-a.tnote", string.Join("|", names), "只用另一邊的: only the other side's");
                    Eq("a's", File.ReadAllText(b.Note("both.tnote")), "its content");
                    Eq("b's", File.ReadAllText(Path.Combine(backup, "課堂筆記", "both.tnote")), "this computer's kept in _to_delete");
                    True(File.Exists(Path.Combine(backup, "課堂筆記", "only-b.tnote")), "and the one only here");
                    break;
                default:
                    Eq("both.tnote|only-b.tnote", string.Join("|", names), "只用這台的: this computer's as they were");
                    a.Run(files);
                    Eq("b's", File.ReadAllText(a.Note("both.tnote")), "the other side now has this computer's");
                    False(File.Exists(a.Note("only-a.tnote")), "the one only there is moved away there");
                    Eq("a's", File.ReadAllText(Path.Combine(backup, "cloud", "課堂筆記", "both.tnote")), "the other side's kept in _to_delete");
                    break;
            }
        }
    }

    /// <summary>T848 (N2 A): the Google files: appdata files named LeafStudio_notes_*, only www.googleapis.com, the token only in the
    /// header (never in a body); 刪除雲端上的 Leaf 資料 removes them all.</summary>
    private static void T848NotesGoogle()
    {
        string list = "{\"files\": []}", one = "{\"files\": [{\"id\": \"f1\", \"name\": \"LeafStudio_notes_n-x\"}]}";
        var http = new FakeHttp415([(200, list), (200, "{\"id\": \"f1\"}"), (200, one), (200, "hello"), (200, one), (200, ""), (200, one + ""), (200, "")]);
        var token = new MemoryTokenStore(new JsonObject { ["access_token"] = "acc", ["refresh_token"] = "ref", ["expires_at"] = 4.0e9 });
        using var client = GoogleSync.Http(() => http);
        var g = new GoogleDriveProvider(new GoogleClient("id", "secret"), token, client, boundary: () => "b");
        g.Put("n-x", Encoding.UTF8.GetBytes("hello"));
        Eq("hello", Encoding.UTF8.GetString(g.Get("n-x")!), "read back");
        g.Remove("n-x");
        g.RemoveAll();
        var calls = http.Calls;
        Eq(8, calls.Count, "eight requests");
        True(calls.All(c => AppStore.Str(c["url"]).StartsWith("https://www.googleapis.com/", StringComparison.Ordinal)), "only Google's address");
        True(calls.All(c => AppStore.Str(c["headers"]!["authorization"]) == "Bearer acc"), "the token in the header");
        True(calls.All(c => !AppStore.Str(c["body"]).Contains("acc", StringComparison.Ordinal) && !AppStore.Str(c["url"]).Contains("acc", StringComparison.Ordinal)), "never in a body or the address");
        True(AppStore.Str(calls[1]["body"]).Contains("\"name\": \"LeafStudio_notes_n-x\", \"parents\": [\"appDataFolder\"]", StringComparison.Ordinal), "a hidden appdata file");
        Eq("DELETE", AppStore.Str(calls[5]["method"]), "removed");
        True(Uri.UnescapeDataString(AppStore.Str(calls[6]["url"]).Replace('+', ' ')).Contains("name contains 'LeafStudio_notes_'", StringComparison.Ordinal), "all of Leaf's notes files are found");
        Eq("DELETE", AppStore.Str(calls[7]["method"]), "and deleted");
        try { g.Put("../x", [1]); throw new InvalidOperationException("an odd name was written"); }
        catch (ArgumentException) { }
    }

    /// <summary>T849 (N1, N8 A, screen): 同步內容 has 筆記 (off by default) and the notes folders (ticked); a first sync with notes on both
    /// sides says how many each has and 合併 keeps both; the message says what the notes sync did; 刪除雲端上的 Leaf 資料 removes the
    /// notes too.</summary>
    private static void T849NotesScreen()
    {
        string remote = NewDir("t849-remote");
        // another computer already sent a note of the same name to the sync folder
        var other = S683sPc("t849other");
        S683sWrite(other.Note("shared.tnote"), "other's", 30);
        other.Run(new FolderProvider(remote));
        string tk = NewDir("t849-tk");
        var records = new Shell.UI.Records.AppRecords(tk);
        string mine = Path.Combine(NewDir("t849-mine"), "課堂筆記");
        Directory.CreateDirectory(mine);
        var hooks = new SyncHooks415 { Folder = remote, Roots = [mine] };
        var (window, vm, view) = Open415(RealEngine(), tk, records, hooks);
        try
        {
            S683sWrite(Path.Combine(hooks.NotesRoot, "shared.tnote"), "mine", 10);
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => Find413b<Control>(view.CurrentPage!, UI.Components.ComponentNames.Card) is not null, 10);
            var card = Find413b<Control>(view.CurrentPage!, UI.Components.ComponentNames.Card)!;
            var set = card.GetVisualDescendants().OfType<Control>().First(x => x.Name == UI.Components.ComponentNames.RowPrefix + "sync").GetVisualDescendants().OfType<Button>().First(b => b.Name == UI.Components.ComponentNames.Set);
            set.BringIntoView();
            Pump(() => true);
            MouseClick(window, set);
            var panel = Wait415(window, SyncNames.Window);
            Click415(panel, SyncNames.Folder);
            var consent = Wait415(panel, SyncNames.ContentsWindow);
            var notes = Need415<CheckBox>(consent, SyncNames.Notes);
            Eq(false, notes.IsChecked, "筆記 off by default");
            var folder = Need415<CheckBox>(consent, SyncNames.NotesFolderPrefix + "課堂筆記");
            Eq(true, folder.IsChecked, "the notes folder ticked by default");
            notes.IsChecked = true;
            Click415(consent, SyncNames.Agree);
            var ask = Wait415(panel, SyncNames.StartWindow);
            string text = Need415<TextBlock>(ask, SyncNames.StartText).Text ?? "";
            True(text.EndsWith("筆記：另一邊 1 篇，這台電腦 1 篇。", StringComparison.Ordinal), "the notes counts: " + text);
            Click415(ask, SyncNames.StartMerge);
            string said = Message415(panel);
            True(said.Contains("筆記：上傳 1 篇、下載 0 篇、衝突副本 1 篇、刪除 0 篇", StringComparison.Ordinal), "what the notes sync did: " + said);
            Eq("mine", File.ReadAllText(Path.Combine(hooks.NotesRoot, "shared.tnote")), "the newer stays");
            Eq("other's", File.ReadAllText(S683sCopies(hooks.NotesRoot).Single()), "the other beside it");
            True(Directory.Exists(Path.Combine(remote, FolderProvider.NotesFolder)), "the notes are in the sync folder");

            Click415(panel, SyncNames.Delete);
            var sure = Wait415(panel, SyncNames.DeleteWindow);
            Pump(() => Need415<Button>(sure, SyncNames.DeleteYes).IsEnabled, 10); // S6.83u: 刪除 waits for the count
            Click415(sure, SyncNames.DeleteYes);
            Pump(() => !Directory.Exists(Path.Combine(remote, FolderProvider.NotesFolder)), 10);
            True(File.Exists(Path.Combine(hooks.NotesRoot, "shared.tnote")), "this computer's notes stay");
            False(vm.Sync!.Notes.Load().Started, "signing in again is a first notes sync again");
            Eq(0, hooks.Http.Calls.Count, "no network");
        }
        finally { Close(window, vm); }
    }
}
