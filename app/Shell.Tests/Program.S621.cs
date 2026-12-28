using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Explorer;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.21 T415-T424 (spec _handoff/S6_21_FILE_EXPLORER_SPEC_zh_TW.md E1-E10 A): the 檔案總管. Every folder is a
/// throw-away one under the test's own temporary folder, laid out like a computer (Windows, Program Files, Users\me with
/// its 桌面／下載／文件／圖片, Users\other, Leaf Studio's own folder). 刪除 goes to a test 資源回收筒 (a folder), never
/// to Windows' real one.</summary>
internal static partial class Program
{
    /// <summary>The test 資源回收筒: things are moved into a folder of its own and can be counted.</summary>
    private sealed class S621Bin(string folder, bool available = true) : IRecycleBin
    {
        public List<string> Recycled { get; } = [];
        public bool Available(string fullPath) => available;

        public string? Recycle(string fullPath)
        {
            Directory.CreateDirectory(folder);
            string to = Path.Combine(folder, Guid.NewGuid().ToString("N")[..8] + "-" + Path.GetFileName(fullPath));
            if (Directory.Exists(fullPath)) Directory.Move(fullPath, to);
            else File.Move(fullPath, to);
            Recycled.Add(fullPath);
            return null;
        }
    }

    private sealed record S621World(string Root, ExplorerPlaces Places, string Data, S621Bin Bin, string Me, string Free);

    /// <summary>A pretend computer under a new folder.</summary>
    private static S621World S621Make(string name, bool binAvailable = true)
    {
        string root = NewDir(name);
        string users = Path.Combine(root, "Users"), me = Path.Combine(users, "me");
        string Make(string p) { Directory.CreateDirectory(p); return p; }
        var places = new ExplorerPlaces(me, users, Make(Path.Combine(me, "Desktop")), Make(Path.Combine(me, "Downloads")), Make(Path.Combine(me, "Documents")),
            Make(Path.Combine(me, "Pictures")), Make(Path.Combine(me, "Music")), Make(Path.Combine(me, "Videos")),
            [Make(Path.Combine(root, "Windows")), Make(Path.Combine(root, "Program Files")), Make(Path.Combine(root, "ProgramData"))],
            [Make(Path.Combine(root, "appdata", "Leaf Studio")), Make(Path.Combine(root, "local", "Leaf Studio"))], Make(Path.Combine(root, "sysroot")));
        Make(Path.Combine(users, "other", "Documents"));
        Make(Path.Combine(users, "Public", "Documents"));
        string free = Make(Path.Combine(root, "work"));
        string data = Path.Combine(root, "local", "explorer-data");
        return new S621World(root, places, data, new S621Bin(Path.Combine(root, "bin"), binAvailable), me, free);
    }

    private static ExplorerViewModel S621Vm(S621World w, Action<string>? open = null, Action<string, string>? openWith = null, TimeProvider? clock = null) =>
        new(k => ShellText.Get(ShellText.Zh, k), new ExplorerServices
        {
            DataFolder = w.Data, Places = w.Places, RecycleBin = w.Bin, OpenInSystem = open ?? (_ => { }), OpenWith = openWith,
            Clock = clock ?? TimeProvider.System,
        });

    private static (Window Window, ExplorerViewModel Vm, ExplorerPage Page) S621Open(S621World w, Action<string>? open = null, Action<string, string>? openWith = null)
    {
        var vm = S621Vm(w, open, openWith);
        var page = new ExplorerPage(vm);
        var window = new Window { Width = 1280, Height = 820, Content = page };
        window.Show();
        Pump(() => true);
        return (window, vm, page);
    }

    private static void S621Close(Window window, ExplorerViewModel vm)
    {
        window.Close();
        vm.Dispose();
        Pump(() => true);
    }

    private static void S621Go(ExplorerViewModel vm, string? path)
    {
        var t = vm.Go(path);
        Pump(() => t.IsCompleted && !vm.Loading, 60);
    }

    private static void S621Key(Control target, Avalonia.Input.Key key, KeyModifiers mods = KeyModifiers.None)
    {
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods, Source = target });
        Pump(() => true);
    }

    private static void S621Click(Control root, string name)
    {
        var b = root.GetVisualDescendants().OfType<Button>().FirstOrDefault(x => x.Name == name && x.IsEffectivelyVisible)
                ?? throw new InvalidOperationException("no visible button " + name);
        True(b.IsEffectivelyEnabled, name + " is enabled");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(() => true);
    }

    private static bool S621Has(Control root, string name) =>
        root.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name && c.IsEffectivelyVisible);

    private static ExplorerItem S621Item(string path) => ExplorerLister.ItemAt(path) ?? throw new InvalidOperationException("no item " + path);

    private static void S621Write(string path, string text = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>T415 (E2, E9 A): what may be looked at and what may be changed. Local paths only (\\server, //server, a
    /// mapped network drive, a device path are refused); Windows, the program folders, ProgramData, other people's
    /// folders and Leaf Studio's own are blocked and can never be allowed; the whole system drive cannot be allowed;
    /// a folder becomes changeable after 「允許在這裡修改」 (with everything under it), until it is taken back; a project
    /// folder set to 可以寫入 is changeable; the allowed folders are kept in grants.json.</summary>
    private static void T415ExplorerPolicy()
    {
        var w = S621Make("s621-policy");
        Eq(null, ExplorerPaths.Normalize(@"\\server\share"), "a network path is refused");
        Eq(null, ExplorerPaths.Normalize("//server/share"), "also with forward slashes");
        Eq(null, ExplorerPaths.Normalize(@"\\?\C:\Windows"), "a device path is refused");
        Eq(null, ExplorerPaths.Normalize(@"Z:\docs", _ => DriveType.Network), "a mapped network drive is refused");
        Eq(null, ExplorerPaths.Normalize(@"relative\path"), "a relative path is refused");
        Eq(@"C:\", ExplorerPaths.Normalize("C:", _ => DriveType.Fixed), "a drive alone is its root");
        Eq(@"C:\a\b", ExplorerPaths.Normalize(@"C:\a\b\", _ => DriveType.Fixed), "no backslash at the end");
        Eq(w.Free, ExplorerPaths.Normalize("\"" + w.Free + "\""), "quotes around a pasted path are taken off");
        True(ExplorerPaths.Within(@"C:\a\b", @"C:\A") && !ExplorerPaths.Within(@"C:\ab", @"C:\a"), "inside a folder, not just the same start");
        Eq("C:|a|b", string.Join("|", ExplorerPaths.Crumbs(@"C:\a\b").Select(c => c.Name)), "breadcrumb parts (the drive as C:)");

        var grants = new GrantStore(w.Data);
        bool projectWritable = true;
        string project = Path.Combine(w.Root, "project");
        Directory.CreateDirectory(project);
        var policy = new ExplorerPolicy(w.Places, grants, () => [(project, projectWritable)]);
        foreach (string blocked in new[] { Path.Combine(w.Root, "Windows", "System32"), Path.Combine(w.Root, "Program Files"), Path.Combine(w.Root, "ProgramData", "x"),
                     Path.Combine(w.Root, "Users", "other", "Documents"), Path.Combine(w.Root, "appdata", "Leaf Studio"), Path.Combine(w.Root, "local", "Leaf Studio", "projects") })
        {
            Directory.CreateDirectory(blocked);
            Eq(FolderAccess.Blocked, policy.Access(blocked), "blocked: " + blocked);
            Eq("blocked", policy.WhyNotGrant(blocked), "cannot be allowed: " + blocked);
        }
        Eq(FolderAccess.ReadOnly, policy.Access(Path.Combine(w.Root, "Users", "Public", "Documents")), "Public is shared: not blocked");
        Eq(FolderAccess.ReadOnly, policy.Access(w.Places.Documents), "my own 文件: look only until allowed");
        Eq("system_drive", policy.WhyNotGrant(w.Places.SystemDriveRoot), "the whole system drive cannot be allowed");
        Eq("missing", policy.WhyNotGrant(Path.Combine(w.Root, "nope")), "a missing folder cannot be allowed");
        Eq(FolderAccess.Project, policy.Access(Path.Combine(project, "sub")), "a writable project folder (and below)");
        projectWritable = false;
        Eq(FolderAccess.ReadOnly, policy.Access(project), "a read-only project folder: look only");

        Eq(null, policy.Grant(w.Places.Documents), "allowed after the confirmation");
        Eq(FolderAccess.Granted, policy.Access(Path.Combine(w.Places.Documents, "deep", "er")), "and everything under it");
        Eq("allowed", policy.WhyNotGrant(w.Places.Documents), "already allowed");
        True(File.Exists(grants.FilePath), "kept in grants.json");
        var again = new GrantStore(w.Data);
        Eq(w.Places.Documents, again.Folders.Single(), "read back after a restart");
        True(again.Remove(w.Places.Documents), "taken back");
        Eq(0, new GrantStore(w.Data).Folders.Count, "gone from the file");
        True(policy.CanWrite(w.Places.Documents), "the first store still had it (one store per page)");
        grants.Remove(w.Places.Documents);
        Eq(FolderAccess.ReadOnly, policy.Access(w.Places.Documents), "look only again");
        True(ExplorerKinds.IsProgram("setup.EXE") && ExplorerKinds.IsProgram("a.ps1") && ExplorerKinds.IsProgram("x.lnk") && !ExplorerKinds.IsProgram("a.pdf"), "programs (E9 A)");
        True(ExplorerKinds.IsFileName("報告 (2).pdf") && !ExplorerKinds.IsFileName("CON.txt") && !ExplorerKinds.IsFileName("a:b") && !ExplorerKinds.IsFileName(" a")
             && !ExplorerKinds.IsFileName("a.") && !ExplorerKinds.IsFileName(new string('a', 201)), "S6.3's name rule");
    }

    /// <summary>T416 (E2, E4, E9 A): changes are checked first. A read-only folder: NOT_ALLOWED, a blocked one: BLOCKED,
    /// nothing changed; a bad name: NAME_INVALID; a file changed since it was listed: FILE_CHANGED; a registered source:
    /// SOURCE_IN_USE; a folder into itself: INTO_ITSELF; a link is never followed when copying (the copy skips it and
    /// says so); the same name: 保留兩者 makes "名稱 (2)"; copying into the same folder keeps both; every attempt is one
    /// line of operations.jsonl and, but for deletes, goes to the project record callback.</summary>
    private static void T416ExplorerChecks()
    {
        var w = S621Make("s621-checks");
        var grants = new GrantStore(w.Data);
        var policy = new ExplorerPolicy(w.Places, grants);
        var inUse = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recorded = new List<string>();
        var ops = new ExplorerOps(policy, w.Bin, w.Data, inUse.Contains, (a, p, t, r) => recorded.Add(a + ":" + r));
        string docs = w.Places.Documents;
        S621Write(Path.Combine(docs, "a.txt"), "aaa");
        var a = S621Item(Path.Combine(docs, "a.txt"));
        Eq("NOT_ALLOWED", ops.CreateFolder(docs, "new").Code, "read-only: no new folder");
        Eq("NOT_ALLOWED", ops.Rename(a, "b.txt").Code, "read-only: no rename");
        Eq("NOT_ALLOWED", ops.Delete([a])[0].Code, "read-only: no delete");
        string win = Path.Combine(w.Root, "Windows");
        Eq("BLOCKED", ops.Copy([a], win, ExplorerConflict.KeepBoth)[0].Code, "nothing goes into Windows");
        Eq("a.txt", string.Join(",", Directory.GetFileSystemEntries(docs).Select(Path.GetFileName)), "nothing changed");
        Eq(0, Directory.GetFileSystemEntries(win).Length, "Windows untouched");

        policy.Grant(docs);
        Eq(ExplorerCodes.NameInvalid, ops.CreateFolder(docs, "CON").Code, "a device name");
        Eq(ExplorerCodes.NameInvalid, ops.CreateFolder(docs, "a?b").Code, "an invalid character");
        Eq(ExplorerCodes.NameInvalid, ops.Rename(a, "x.").Code, "ends with a dot");
        var made = ops.CreateFolder(docs, "新資料夾");
        True(made.Ok && Directory.Exists(Path.Combine(docs, "新資料夾")), "a new folder");
        Eq(ExplorerCodes.FileExists, ops.CreateFolder(docs, "新資料夾").Code, "not twice");
        var renamed = ops.Rename(a, "A.TXT");
        True(renamed.Ok && File.Exists(Path.Combine(docs, "A.TXT")), "changing only the case is allowed");
        a = S621Item(Path.Combine(docs, "A.TXT"));
        File.AppendAllText(a.FullPath, "changed by another program");
        Eq(ExplorerCodes.FileChanged, ops.Rename(a, "b.txt").Code, "changed since it was listed");
        Eq(ExplorerCodes.FileChanged, ops.Delete([a])[0].Code, "not deleted either");
        a = S621Item(a.FullPath);
        inUse.Add(a.FullPath);
        Eq(ExplorerCodes.SourceInUse, ops.Rename(a, "b.txt").Code, "a project source is not renamed");
        Eq(ExplorerCodes.SourceInUse, ops.Delete([a])[0].Code, "nor deleted");
        Eq(ExplorerCodes.SourceInUse, ops.Move([a], Path.Combine(docs, "新資料夾"), ExplorerConflict.Ask)[0].Code, "nor moved");
        inUse.Clear();
        var folder = S621Item(Path.Combine(docs, "新資料夾"));
        Eq("INTO_ITSELF", ops.Copy([folder], folder.FullPath, ExplorerConflict.KeepBoth)[0].Code, "a folder cannot go into itself");

        var copy = ops.Copy([a], docs, ExplorerConflict.Ask)[0];
        True(copy.Ok && copy.Target == Path.Combine(docs, "A (2).TXT"), "copying into the same folder keeps both: " + copy.Target);
        S621Write(Path.Combine(w.Free, "A.TXT"), "other");
        var exists = ops.Copy([a], w.Free, ExplorerConflict.Ask);
        Eq("NOT_ALLOWED", exists[0].Code, "the target must allow changes too");
        policy.Grant(w.Free);
        exists = ops.Copy([a], w.Free, ExplorerConflict.Ask);
        Eq("exists", exists[0].Outcome, "the name is taken: ask");
        Eq("skipped", ops.Copy([a], w.Free, ExplorerConflict.Skip)[0].Outcome, "略過");
        var both = ops.Copy([a], w.Free, ExplorerConflict.KeepBoth)[0];
        Eq(Path.Combine(w.Free, "A (2).TXT"), both.Target, "保留兩者 → 名稱 (2)");
        Eq("other", File.ReadAllText(Path.Combine(w.Free, "A.TXT")), "the one there was not overwritten");

        // links (E9 A): a junction inside a folder is skipped when the folder is copied, and its target is untouched
        string withLink = Path.Combine(docs, "with-link");
        S621Write(Path.Combine(withLink, "real.txt"), "real");
        string target = Path.Combine(w.Root, "link-target");
        S621Write(Path.Combine(target, "secret.txt"), "secret");
        var mk = Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "mklink", "/J", Path.Combine(withLink, "jump"), target }, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        mk.WaitForExit(10_000);
        bool junction = Directory.Exists(Path.Combine(withLink, "jump"));
        if (junction)
        {
            True(S621Item(Path.Combine(withLink, "jump")).IsLink, "the junction is marked as a link");
            Eq((uint?)0xA0000003, ExplorerPaths.ReparseTag(Path.Combine(withLink, "jump")), "its tag is read (a junction's)");
            ops.Policy.Grant(withLink);
            Eq("LINK", ops.CreateFolder(Path.Combine(withLink, "jump"), "x").Code, "no changes through a junction");
            True(!Directory.Exists(Path.Combine(target, "x")), "nothing was made behind it");
            var c = ops.Copy([S621Item(withLink)], w.Free, ExplorerConflict.Ask)[0];
            True(c.Ok, "copied");
            Eq(1, c.LinksSkipped, "the link was skipped");
            True(File.Exists(Path.Combine(w.Free, "with-link", "real.txt")) && !Directory.Exists(Path.Combine(w.Free, "with-link", "jump")), "only the real file came along");
            Eq("skipped", ops.Copy([S621Item(Path.Combine(withLink, "jump"))], w.Free, ExplorerConflict.KeepBoth)[0].Outcome, "a link itself is not copied");
        }
        Measurements["t416_junction_made"] = junction;
        var lines = File.ReadAllLines(ops.LogPath);
        True(lines.Length >= 20, "every attempt is one line: " + lines.Length);
        var last = JsonNode.Parse(lines[^1])!;
        True(last["op"] is not null && last["path"] is not null && last["result"] is not null && last["at"] is not null, "op, path, result, time");
        True(lines.Any(l => l.Contains("\"NOT_ALLOWED\"", StringComparison.Ordinal)) && lines.Any(l => l.Contains("\"FILE_CHANGED\"", StringComparison.Ordinal)), "refusals are recorded too");
        True(recorded.Contains("mkdir:ok") && recorded.Contains("copy:ok") && !recorded.Any(r => r.StartsWith("delete", StringComparison.Ordinal)), "the project record gets the changes, not deletes");
    }

    /// <summary>T417 (E4 A): 刪除 sends things to the 資源回收筒 (here the test one), files and folders, after the check;
    /// a drive without one deletes nothing (NO_RECYCLE_BIN); 取代 sends the one that was there to the 資源回收筒 first and
    /// then puts the new one in its place; moving within a drive moves; nothing is ever deleted for good.</summary>
    private static void T417ExplorerRecycle()
    {
        var w = S621Make("s621-recycle");
        var policy = new ExplorerPolicy(w.Places, new GrantStore(w.Data));
        policy.Grant(w.Free);
        var ops = new ExplorerOps(policy, w.Bin, w.Data);
        S621Write(Path.Combine(w.Free, "one.txt"), "1");
        S621Write(Path.Combine(w.Free, "folder", "inside.txt"), "in");
        var results = ops.Delete([S621Item(Path.Combine(w.Free, "one.txt")), S621Item(Path.Combine(w.Free, "folder"))]);
        True(results.All(r => r.Ok), "both deleted");
        Eq(2, w.Bin.Recycled.Count, "both went to the 資源回收筒");
        True(!File.Exists(Path.Combine(w.Free, "one.txt")) && !Directory.Exists(Path.Combine(w.Free, "folder")), "gone from the folder");
        True(Directory.GetFiles(Path.Combine(w.Root, "bin"), "inside.txt", SearchOption.AllDirectories).Length == 1, "and can be put back (still in the bin)");

        var noBin = new S621Bin(Path.Combine(w.Root, "bin2"), available: false);
        var ops2 = new ExplorerOps(policy, noBin, w.Data);
        S621Write(Path.Combine(w.Free, "usb.txt"), "u");
        Eq("NO_RECYCLE_BIN", ops2.Delete([S621Item(Path.Combine(w.Free, "usb.txt"))])[0].Code, "no 資源回收筒: not deleted");
        True(File.Exists(Path.Combine(w.Free, "usb.txt")) && noBin.Recycled.Count == 0, "still there");

        string target = Path.Combine(w.Free, "target");
        S621Write(Path.Combine(target, "same.txt"), "old");
        S621Write(Path.Combine(w.Free, "same.txt"), "new");
        var r = ops.Move([S621Item(Path.Combine(w.Free, "same.txt"))], target, ExplorerConflict.Replace)[0];
        True(r.Ok, "取代");
        Eq("new", File.ReadAllText(Path.Combine(target, "same.txt")), "the new one is there");
        True(w.Bin.Recycled.Contains(Path.Combine(target, "same.txt")), "the old one went to the 資源回收筒 first");
        True(!File.Exists(Path.Combine(w.Free, "same.txt")), "moved, not copied");
        S621Write(Path.Combine(w.Free, "same.txt"), "again");
        Eq("NO_RECYCLE_BIN", ops2.Copy([S621Item(Path.Combine(w.Free, "same.txt"))], target, ExplorerConflict.Replace)[0].Code, "取代 without a bin: refused");
        Eq("new", File.ReadAllText(Path.Combine(target, "same.txt")), "nothing replaced");

        // agy review: a blocked folder itself (or one holding it) is never removed, renamed, moved or replaced, even
        // when its parent was allowed; C:\Users itself cannot be allowed.
        string local = Path.Combine(w.Root, "local");
        Eq(null, policy.Grant(local), "the folder above Leaf Studio's own folder can be allowed");
        var own = S621Item(Path.Combine(local, "Leaf Studio"));
        Eq("BLOCKED", ops.Delete([own])[0].Code, "Leaf Studio's own folder: not deleted");
        Eq("BLOCKED", ops.Rename(own, "x").Code, "not renamed");
        Eq("BLOCKED", ops.Move([own], w.Free, ExplorerConflict.Ask)[0].Code, "not moved");
        True(policy.IsProtectedItem(local) && policy.IsProtectedItem(w.Places.Profile), "nor a folder holding it (or a home folder)");
        True(Directory.Exists(Path.Combine(local, "Leaf Studio")), "still there");
        Eq("blocked", policy.WhyNotGrant(w.Places.UsersRoot), "C:\\Users itself cannot be allowed");
        S621Write(Path.Combine(local, "Leaf Studio", "keep.txt"), "k");
        S621Write(Path.Combine(w.Free, "Leaf Studio"), "file with the same name");
        Eq("BLOCKED", ops.Move([S621Item(Path.Combine(w.Free, "Leaf Studio"))], Path.Combine(local, "Leaf Studio"), ExplorerConflict.Replace)[0].Code, "into the blocked folder: refused");
        policy.Grants.Remove(local);

        string inner = Path.Combine(w.Free, "nest", "nest");
        S621Write(Path.Combine(inner, "keep.txt"), "k");
        Eq("INTO_ITSELF", ops.Move([S621Item(inner)], w.Free, ExplorerConflict.Replace)[0].Code, "取代 a folder that holds the source: refused");
        True(File.Exists(Path.Combine(inner, "keep.txt")), "nothing was recycled");
        True(ExplorerPaths.IsLinkTag(0xA0000003) && ExplorerPaths.IsLinkTag(0xA000000C), "junctions and symbolic links are links");
        True(!ExplorerPaths.IsLinkTag(0x9000001A) && !ExplorerPaths.IsLinkTag(0x9000701A), "OneDrive's files are not");

        // a file moved to another drive is copied, then the original goes to the 資源回收筒 (never deleted for good):
        // only the checks can run here (one drive); the code path is the folder one's.
        Eq("SAME_FOLDER", ops.Move([S621Item(Path.Combine(target, "same.txt"))], target + "\\", ExplorerConflict.Ask)[0].Code, "same folder, written with a backslash at the end");
        string source = File.ReadAllText(Path.Combine(_repo, "app", "Dsp.UI", "Explorer", "ExplorerOps.cs"));
        True(!source.Contains("Directory.Delete", StringComparison.Ordinal) && !source.Contains("overwrite: true", StringComparison.Ordinal), "no deleting for good, no overwriting");
        Eq(1, System.Text.RegularExpressions.Regex.Matches(source, @"File\.Delete\(").Count, "one File.Delete: the half-made copy's temporary file");
        // S6.83e (the user's OK, 2026-12-25): 永久刪除 deletes for good, only in ExplorerForever.cs, and only the
        // ExplorerViewModel's second confirmation calls it (T773/T774 check the two steps).
        string explorerDir = Path.Combine(_repo, "app", "Dsp.UI", "Explorer");
        var deleting = Directory.GetFiles(explorerDir, "*.cs").Where(f => File.ReadAllText(f).Contains("recursive: true", StringComparison.Ordinal))
            .Select(Path.GetFileName).ToList();
        Eq("ExplorerForever.cs", string.Join(",", deleting), "deleting a whole folder: only in ExplorerForever.cs (ExplorerFolderCopy removes only empty folders it made; T441)");
        var callers = Directory.GetFiles(Path.Combine(_repo, "app"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}Shell.Tests{Path.DirectorySeparatorChar}"))
            .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), @"\.DeleteForever\(").Select(_ => Path.GetFileName(f))).ToList();
        Eq("ExplorerViewModel.cs", string.Join(",", callers), "DeleteForever: called only by the ExplorerViewModel");
        string vmSource = File.ReadAllText(Path.Combine(explorerDir, "ExplorerViewModel.cs"));
        int call = vmSource.IndexOf(".DeleteForever(", StringComparison.Ordinal), counted = vmSource.LastIndexOf("if (ask.Size is null) return;", call, StringComparison.Ordinal),
            stepOne = vmSource.LastIndexOf("ask.Step == 1", call, StringComparison.Ordinal);
        True(stepOne > 0 && counted > stepOne && call - counted < 300, "DeleteForever: only after step 1 is past and the size is counted");
        True(source.Contains("if (File.Exists(temp)) File.Delete(temp)", StringComparison.Ordinal), "and it is the temporary file's");
    }

    /// <summary>T418 (E3 A): 快速存取. First time: 桌面, 下載, 文件, 圖片 pinned. Pin, unpin, move; 常用資料夾 counts
    /// folders opened (pinned ones left out, at most 10); 最近使用的檔案 at most 20, newest first, grouped 今天／昨天／
    /// 這週／更早; remove one, clear all; recording off clears and stops; all in quick.json, read back after a restart.</summary>
    private static void T418QuickAccess()
    {
        var w = S621Make("s621-quick");
        var now = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.FromHours(8));
        var clock = new S620Clock(now);
        var pins = new[] { w.Places.Desktop, w.Places.Downloads, w.Places.Documents, w.Places.Pictures };
        var q = new QuickAccessStore(w.Data, pins, clock);
        Eq(string.Join("|", pins), string.Join("|", q.Pinned), "the four default pins");
        q.Pin(w.Free);
        q.Pin(w.Free);
        Eq(5, q.Pinned.Count, "pinned once");
        q.MovePinned(w.Free, 0);
        Eq(w.Free, q.Pinned[0], "dragged to the top");
        q.Unpin(w.Places.Pictures);
        True(!q.IsPinned(w.Places.Pictures), "unpinned");
        for (int i = 0; i < 12; i++)
        {
            string f = Path.Combine(w.Root, "f" + i);
            for (int n = 0; n <= i; n++) q.NoteFolder(f);
        }
        q.NoteFolder(w.Free);
        Eq(10, q.Frequent.Count, "at most 10 frequent folders");
        Eq(Path.Combine(w.Root, "f11"), q.Frequent[0].Path, "the most opened first");
        True(q.Frequent.All(f => f.Path != w.Free), "pinned folders are not repeated under 常用");
        for (int i = 0; i < 25; i++) q.NoteFile(Path.Combine(w.Root, "file" + i + ".pdf"));
        Eq(20, q.Recent.Count, "at most 20 recent files");
        q.NoteFile("relative.pdf");
        Eq(20, q.Recent.Count, "a path that is not full is not recorded");
        Eq("today", QuickAccessStore.Group(now, now), "今天");
        Eq("yesterday", QuickAccessStore.Group(now.AddDays(-1), now), "昨天");
        Eq("week", QuickAccessStore.Group(now.AddDays(-4), now), "這週");
        Eq("earlier", QuickAccessStore.Group(now.AddDays(-30), now), "更早");
        q.RemoveRecent(q.Recent[0].Path);
        Eq(19, q.Recent.Count, "從清單移除");

        var back = new QuickAccessStore(w.Data, ["ignored"], clock);
        Eq(w.Free, back.Pinned[0], "pins read back (the defaults are only for the first time)");
        Eq(19, back.Recent.Count, "recent read back");
        Eq(10, back.Frequent.Count, "frequent read back");
        back.ClearHistory();
        True(back.Recent.Count == 0 && back.Frequent.Count == 0 && back.Pinned.Count == 4, "清除全部紀錄 keeps the pins");
        back.NoteFile(Path.Combine(w.Root, "a.pdf"));
        back.SetRecording(false);
        True(!back.Recording && back.Recent.Count == 0, "turning recording off clears it");
        back.NoteFile(Path.Combine(w.Root, "b.pdf"));
        back.NoteFolder(w.Root);
        True(back.Recent.Count == 0 && back.Frequent.Count == 0, "and nothing more is recorded");
        True(!new QuickAccessStore(w.Data, [], clock).Recording, "off is kept");
        var json = JsonNode.Parse(File.ReadAllText(back.FilePath))!.AsObject();
        Eq("version,record,pinned,frequent,recent", string.Join(",", json.Select(p => p.Key)), "quick.json's fields");
        File.WriteAllText(back.FilePath, "{ broken");
        var broken = new QuickAccessStore(w.Data, pins, clock);
        True(broken.Pinned.Count == 0 && broken.Recording, "a broken file reads as empty (and is not the first time)");
    }

    /// <summary>T419 (E1, E6 A): the page in the program: 檔案總管 next to the notes with its own glyph; back, forward,
    /// up, refresh; the breadcrumb (快速存取 and one part per folder, each opens; ▸ beside each); Ctrl+L makes it a path
    /// to type, Enter goes there, a network path is refused with a message; the left pane has 快速存取 (pinned), 本機
    /// with the person's own folders; Alt+←／→ and Backspace move around.</summary>
    private static void T419ExplorerPage()
    {
        var (window, vm, view) = Open(Services(NotesEnv([], out _), NewDir("s621-shell")));
        try
        {
            True(ShellViewModel.TabPages[ShellViewModel.WorkspaceKey].Contains(ShellViewModel.ExplorerKey), "a tab of 工作區 (S6.26 U2 A)");
            Eq("explorer", LeafNavChip.GlyphFor(ShellViewModel.ExplorerKey), "its own glyph");
            Eq("檔案總管", vm.Nav.Single(n => n.Key == ShellViewModel.ExplorerKey).Label, "its name");
            vm.Navigate(ShellViewModel.ExplorerKey);
            Pump(() => view.CurrentPage is ExplorerPage);
            var page = (ExplorerPage)view.CurrentPage!;
            Pump(() => S621Has(page, ExplorerPage.Names.Quick));
            True(vm.Explorer!.IsHome, "starts on 快速存取");
            foreach (string name in new[] { ExplorerPage.Names.Back, ExplorerPage.Names.Forward, ExplorerPage.Names.Up, ExplorerPage.Names.Refresh, ExplorerPage.Names.Address,
                         ExplorerPage.Names.SearchBox, ExplorerPage.Names.Nav, ExplorerPage.Names.Status })
                True(page.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name), "has " + name);
            True(!page.GetVisualDescendants().OfType<Control>().Any(c => c.GetType().Name.Contains("Ribbon", StringComparison.Ordinal)), "no ribbon");
            True(vm.Explorer.Places.Desktop.Length > 0 && !vm.Explorer.Policy.CanWrite(vm.Explorer.Places.Desktop), "the real desktop is look only (nothing allowed in a test run)");
            True(vm.Explorer.Grants.FilePath.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase), "a test run keeps its files under the temp folder: " + vm.Explorer.Grants.FilePath);
        }
        finally { Close(window, vm); }

        var w = S621Make("s621-page");
        string deep = Path.Combine(w.Free, "a", "b");
        Directory.CreateDirectory(deep);
        var (win, evm, epage) = S621Open(w);
        try
        {
            S621Go(evm, deep);
            var crumbs = Named<StackPanel>(epage, ExplorerPage.Names.Crumbs).Children.OfType<Button>().Where(b => (string?)b.Content != "▸").ToList();
            Eq("快速存取", (string?)crumbs[0].Content, "the breadcrumb starts at 快速存取");
            Eq("a|b", string.Join("|", crumbs.TakeLast(2).Select(b => (string?)b.Content)), "the last parts");
            Eq(ExplorerPaths.Crumbs(deep).Count + 1, crumbs.Count, "one part per folder");
            crumbs[^2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => evm.Folder == Path.Combine(w.Free, "a") && !evm.Loading);
            True(evm.CanBack && !evm.CanForward, "back is possible");
            S621Key(epage, Avalonia.Input.Key.Left, KeyModifiers.Alt);
            Pump(() => evm.Folder == deep && !evm.Loading);
            True(evm.CanForward, "Alt+← went back");
            S621Key(epage, Avalonia.Input.Key.Right, KeyModifiers.Alt);
            Pump(() => evm.Folder == Path.Combine(w.Free, "a") && !evm.Loading);
            S621Key(epage, Avalonia.Input.Key.Back);
            Pump(() => evm.Folder == w.Free && !evm.Loading);
            Eq(Path.Combine(w.Free, "a"), evm.Selected.Single().FullPath, "Backspace: up one level, the folder we came from selected");
            S621Click(epage, ExplorerPage.Names.Up);
            Pump(() => evm.Folder == w.Root && !evm.Loading);
            S621Key(epage, Avalonia.Input.Key.L, KeyModifiers.Control);
            True(epage.EditingAddress && Named<TextBox>(epage, ExplorerPage.Names.AddressBox).IsVisible, "Ctrl+L: the address can be typed");
            var box = Named<TextBox>(epage, ExplorerPage.Names.AddressBox);
            box.Text = deep;
            S621Key(box, Avalonia.Input.Key.Enter);
            Pump(() => evm.Folder == deep && !evm.Loading);
            True(!epage.EditingAddress, "Enter went there and the breadcrumb is back");
            S621Go(evm, @"\\server\share");
            Eq(deep, evm.Folder, "a network path: stays");
            True(evm.MessageIsError && evm.Message.Contains("網路", StringComparison.Ordinal), "and says why: " + evm.Message);
            S621Go(evm, Path.Combine(w.Root, "nothing-here"));
            Eq(deep, evm.Folder, "a missing folder: stays");
            var nav = Named<StackPanel>(epage, ExplorerPage.Names.Nav);
            var rows = nav.Children.OfType<Button>().Select(b => b.Tag as string).ToList();
            True(rows.Contains(w.Places.Desktop) && rows.Contains(w.Places.Documents), "pinned and own folders in the left pane");
            True(rows.Count(r => r == w.Places.Music) == 1, "本機 lists 音樂 too");
            nav.Children.OfType<Button>().First(b => (string?)b.Tag == w.Places.Downloads).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => evm.Folder == w.Places.Downloads && !evm.Loading);
            S621Click(epage, ExplorerPage.Names.Quick);
            Pump(() => evm.IsHome);
            True(Named<ListBox>(epage, ExplorerPage.Names.HomeList).IsVisible, "the start view");
            True(evm.Quick.Frequent.Any(f => f.Path == deep), "the folders opened are 常用資料夾");
        }
        finally { S621Close(win, evm); }
    }

    /// <summary>T420 (E5 A): the list. Folders first, sorted by name; 修改日期／類型／大小 sort (again: the other way);
    /// the chips filter (folders stay); typing in the search box filters names at once; hidden items are left out unless
    /// asked for; 大圖示 is remembered for that folder only (views.json); the status bar says
    /// 「N 個項目，選了 k 個，共 x」.</summary>
    private static void T420ExplorerList()
    {
        var w = S621Make("s621-list");
        string f = w.Free;
        S621Write(Path.Combine(f, "b-report.pdf"), new string('p', 3000));
        S621Write(Path.Combine(f, "a-photo.png"), "png");
        S621Write(Path.Combine(f, "c-song.mp3"), new string('m', 10));
        S621Write(Path.Combine(f, "d-notes.md"), "# hi");
        S621Write(Path.Combine(f, "e-sheet.xlsx"), "x");
        S621Write(Path.Combine(f, "f-thing.xyz"), "z");
        Directory.CreateDirectory(Path.Combine(f, "zz-folder"));
        string hidden = Path.Combine(f, "hidden.txt");
        S621Write(hidden, "h");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        File.SetLastWriteTimeUtc(Path.Combine(f, "b-report.pdf"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var (win, vm, page) = S621Open(w);
        try
        {
            S621Go(vm, f);
            Eq("zz-folder,a-photo.png,b-report.pdf,c-song.mp3,d-notes.md,e-sheet.xlsx,f-thing.xyz", string.Join(",", vm.Items.Select(i => i.Name)), "folders first, then by name; hidden left out");
            Eq(1, vm.HiddenCount, "one hidden");
            S621Click(page, ExplorerPage.Names.Sort("name"));
            Eq("f-thing.xyz", vm.Items[1].Name, "name again: the other way (folders still first)");
            S621Click(page, ExplorerPage.Names.Sort("size"));
            Eq("b-report.pdf", vm.Items[^1].Name, "by size: the biggest last");
            S621Click(page, ExplorerPage.Names.Sort("date"));
            Eq("b-report.pdf", vm.Items[1].Name, "by date: the oldest first");
            Eq("PDF 文件", vm.TypeText(S621Item(Path.Combine(f, "b-report.pdf"))), "type column");
            Eq("資料夾", vm.TypeText(S621Item(Path.Combine(f, "zz-folder"))), "folder type");
            var chip = Named<RadioButton>(page, ExplorerPage.Names.Filter(ExplorerFilter.Pdf));
            chip.IsChecked = true;
            Pump(() => true);
            Eq("zz-folder,b-report.pdf", string.Join(",", vm.Items.Select(i => i.Name)), "PDF chip (folders stay)");
            foreach (var (filter, name) in new[] { (ExplorerFilter.Image, "a-photo.png"), (ExplorerFilter.Audio, "c-song.mp3"), (ExplorerFilter.Note, "d-notes.md"),
                         (ExplorerFilter.Office, "e-sheet.xlsx"), (ExplorerFilter.Other, "f-thing.xyz") })
            {
                Named<RadioButton>(page, ExplorerPage.Names.Filter(filter)).IsChecked = true;
                Pump(() => true);
                Eq(name, vm.Items.Single(i => !i.IsFolder).Name, filter + " chip");
            }
            Named<RadioButton>(page, ExplorerPage.Names.Filter(ExplorerFilter.All)).IsChecked = true;
            Named<TextBox>(page, ExplorerPage.Names.SearchBox).Text = "SONG";
            Pump(() => true);
            Eq("c-song.mp3", vm.Items.Single().Name, "search filters names at once (case ignored)");
            Named<TextBox>(page, ExplorerPage.Names.SearchBox).Text = "";
            S683hBarItem(page, "options", "opt_hidden");          // S6.83h (H1 A, the user's OK 2026-12-25): from 檢視選項 ▾ (it was: the box below the command bar)
            Pump(() => true);
            True(vm.ShowHidden, "the box turned it on");
            try { Pump(() => !vm.Loading && vm.Items.Any(i => i.Name == "hidden.txt"), 10); }
            catch (TimeoutException) { throw new InvalidOperationException($"hidden not shown: loading={vm.Loading} items={vm.Items.Count} all={vm.AllItems.Count} filter={vm.Filter} search='{vm.Search}' list={ExplorerLister.List(f, true).Items.Count}"); }
            True(vm.Items.Single(i => i.Name == "hidden.txt").IsHidden, "hidden shown when asked");
            vm.Select(vm.Items.Where(i => i.Name is "b-report.pdf" or "c-song.mp3" or "zz-folder"));
            Pump(() => true);
            Eq("8 個項目，選了 3 個，共 2.9 KB", Named<TextBlock>(page, ExplorerPage.Names.Status).Text, "the status bar");
            S683hBarItem(page, "view", "view_icons");          // S6.83h (H1 A, the user's OK): from 檢視 ▾ (it was: the choice below the command bar)
            Pump(() => Named<ListBox>(page, ExplorerPage.Names.Icons).IsVisible);
            Eq("icons", vm.ViewMode, "大圖示");
            S621Go(vm, w.Places.Documents);
            Eq("details", vm.ViewMode, "another folder keeps its own view");
            S621Go(vm, f);
            Eq("icons", vm.ViewMode, "remembered for that folder");
            True(File.ReadAllText(Path.Combine(w.Data, "views.json")).Contains("icons", StringComparison.Ordinal), "in views.json");
        }
        finally { S621Close(win, vm); }
    }

    /// <summary>T421 (E2, E4, E6, E9 A): the action rail shows only what works now. A look-only folder says
    /// 「這個資料夾只能看」 with 「允許在這裡修改…」 (asked once, then the rail has 新資料夾); 新資料夾 then the name to
    /// type; copy and paste with the same name asks 取代／略過／保留兩者; 刪除 asks once and goes to the 資源回收筒; a
    /// program asks 「這是程式，確定要執行嗎？」 before it is opened; 用 Leaf Studio 開啟 offers ①-⑤ for a PDF.</summary>
    private static void T421ExplorerActions()
    {
        var w = S621Make("s621-actions");
        string f = w.Free;
        S621Write(Path.Combine(f, "doc.pdf"), "%PDF-1.4");
        S621Write(Path.Combine(f, "setup.exe"), "MZ");
        var opened = new List<string>();
        var with = new List<string>();
        var (win, vm, page) = S621Open(w, open: opened.Add, openWith: (a, p) => with.Add(a + ":" + p));
        try
        {
            S621Go(vm, f);
            True(S621Has(page, ExplorerPage.Names.ReadOnly) && S621Has(page, ExplorerPage.Names.Action("grant")), "look only, said in the rail, with the way to allow");
            // S6.83f (Q7 A, the user's OK 2026-12-25): the command bar keeps 新增 ▾ in its place, greyed out (it was: not there)
            True(S621Has(page, ExplorerPage.Names.Action("new")) && !Named<Button>(page, ExplorerPage.Names.Action("new")).IsEffectivelyEnabled, "新增 ▾ greyed out");
            S621Click(page, ExplorerPage.Names.Action("grant"));
            True(S621Has(page, ExplorerPage.Names.AskPanel) && vm.AskingGrant == f, "asked once");
            S621Click(page, ExplorerPage.Names.Action("grant_yes"));
            True(vm.CanChange && Named<Button>(page, ExplorerPage.Names.Action("new")).IsEffectivelyEnabled && S621Has(page, ExplorerPage.Names.Action("revoke")), "now changes work here");
            ((MenuFlyout)Named<Button>(page, ExplorerPage.Names.Action("new")).Flyout!).Items.OfType<MenuItem>().Single(m => m.Name == ExplorerPage.Names.MenuItem("new_folder"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => vm.Renaming is not null && S621Has(page, ExplorerPage.Names.RenameBox));
            Eq("新資料夾", vm.Renaming!.Name, "a new folder, its name ready to type");
            var box = Named<TextBox>(page, ExplorerPage.Names.RenameBox);
            box.Text = "專題";
            S621Key(box, Avalonia.Input.Key.Enter);
            Pump(() => Directory.Exists(Path.Combine(f, "專題")) && !vm.Loading && vm.Working == 0);
            Eq("專題", vm.Selected.Single().Name, "renamed and selected");

            vm.Select([vm.Items.Single(i => i.Name == "doc.pdf")]);
            Pump(() => true);
            Eq("collection,repair,edit,translate,report", string.Join(",", vm.OpenWithChoices()), "用 Leaf Studio 開啟 a PDF");
            vm.OpenWith("report");
            Eq("report:" + Path.Combine(f, "doc.pdf"), with.Single(), "to ⑤");
            True(vm.Quick.Recent.Any(r => r.Path == Path.Combine(f, "doc.pdf")), "and it is a recent file");
            S621Click(page, ExplorerPage.Names.Action("copy"));
            S621Click(page, ExplorerPage.Names.Action("paste"));
            Pump(() => vm.Working == 0 && !vm.Loading && vm.Items.Any(i => i.Name == "doc (2).pdf"));
            vm.Select([vm.Items.Single(i => i.Name == "專題")]);
            Pump(() => true);
            var t = vm.Open(vm.Selected[0]);
            Pump(() => t.IsCompleted && vm.Folder == Path.Combine(f, "專題") && !vm.Loading);
            S621Write(Path.Combine(f, "專題", "doc.pdf"), "other");
            S621Go(vm, Path.Combine(f, "專題"));
            S621Click(page, ExplorerPage.Names.Action("paste"));
            Pump(() => vm.AskingConflict is not null && vm.Working == 0);
            True(S621Has(page, ExplorerPage.Names.Action("keep_both")) && S621Has(page, ExplorerPage.Names.Action("replace")) && S621Has(page, ExplorerPage.Names.Action("skip")), "取代／略過／保留兩者");
            S621Click(page, ExplorerPage.Names.Action("keep_both"));
            Pump(() => vm.Working == 0 && !vm.Loading && vm.Items.Any(i => i.Name == "doc (2).pdf"));
            Eq("other", File.ReadAllText(Path.Combine(f, "專題", "doc.pdf")), "保留兩者 kept the one there");

            vm.Select([vm.Items.Single(i => i.Name == "doc (2).pdf")]);
            Pump(() => true);
            S621Click(page, ExplorerPage.Names.Action("delete"));
            True(vm.AskingDelete is { Count: 1 } && File.Exists(Path.Combine(f, "專題", "doc (2).pdf")), "asked first, nothing deleted yet");
            S621Click(page, ExplorerPage.Names.Action("delete_yes"));
            Pump(() => vm.Working == 0 && !vm.Loading && !File.Exists(Path.Combine(f, "專題", "doc (2).pdf")));
            Eq(Path.Combine(f, "專題", "doc (2).pdf"), w.Bin.Recycled.Single(), "to the 資源回收筒");

            S621Go(vm, f);
            var exe = vm.Items.Single(i => i.Name == "setup.exe");
            var o = vm.Open(exe);
            Pump(() => o.IsCompleted);
            True(vm.AskingRun == exe && opened.Count == 0, "a program asks first");
            True(page.GetVisualDescendants().OfType<TextBlock>().Any(b => b.Text?.Contains("是程式，確定要執行嗎", StringComparison.Ordinal) == true), "in words");
            S621Click(page, ExplorerPage.Names.Action("run_no"));
            True(opened.Count == 0 && vm.AskingRun is null, "取消: nothing run");
            var p = vm.Open(vm.Items.Single(i => i.Name == "doc.pdf"));
            Pump(() => p.IsCompleted);
            Eq(Path.Combine(f, "doc.pdf"), opened.Single(), "a PDF opens with Windows' program at once");
            S621Click(page, ExplorerPage.Names.Action("revoke"));
            True(!vm.CanChange && S621Has(page, ExplorerPage.Names.ReadOnly), "taken back: look only again");
        }
        finally { S621Close(win, vm); }
    }

    /// <summary>T422 (E6 A): the keys. F2 renames, Delete asks, Esc closes the question, Ctrl+A selects all, Enter opens
    /// the selected folder, Ctrl+C／Ctrl+V copy, Ctrl+F puts the cursor in the search box; typing in a text box keeps
    /// Backspace and Delete for the text.</summary>
    private static void T422ExplorerKeys()
    {
        var w = S621Make("s621-keys");
        S621Write(Path.Combine(w.Free, "one.txt"), "1");
        Directory.CreateDirectory(Path.Combine(w.Free, "sub"));
        new ExplorerPolicy(w.Places, new GrantStore(w.Data)).Grant(w.Free);
        var (win, vm, page) = S621Open(w);
        try
        {
            S621Go(vm, w.Free);
            True(vm.CanChange, "allowed (kept in grants.json)");
            S621Key(page, Avalonia.Input.Key.A, KeyModifiers.Control);
            Eq(2, vm.Selected.Count, "Ctrl+A");
            vm.Select([vm.Items.Single(i => i.Name == "one.txt")]);
            S621Key(page, Avalonia.Input.Key.F2);
            Eq("one.txt", vm.Renaming?.Name, "F2");
            S621Key(page, Avalonia.Input.Key.Escape);
            True(vm.Renaming is null, "Esc closes it");
            S621Key(page, Avalonia.Input.Key.Delete);
            True(vm.AskingDelete is { Count: 1 }, "Delete asks");
            S621Key(page, Avalonia.Input.Key.Escape);
            True(vm.AskingDelete is null && File.Exists(Path.Combine(w.Free, "one.txt")), "Esc: nothing deleted");
            S621Key(page, Avalonia.Input.Key.C, KeyModifiers.Control);
            S621Key(page, Avalonia.Input.Key.V, KeyModifiers.Control);
            Pump(() => vm.Working == 0 && !vm.Loading && File.Exists(Path.Combine(w.Free, "one (2).txt")));
            var search = Named<TextBox>(page, ExplorerPage.Names.SearchBox);
            S621Key(search, Avalonia.Input.Key.Back);
            Eq(w.Free, vm.Folder, "Backspace in a text box stays in the text box");
            S621Key(search, Avalonia.Input.Key.Delete);
            True(vm.AskingDelete is null, "Delete in a text box is the text's");
            vm.Select([vm.Items.Single(i => i.Name == "sub")]);
            S621Key(page, Avalonia.Input.Key.Enter);
            Pump(() => vm.Folder == Path.Combine(w.Free, "sub") && !vm.Loading);
            S621Key(page, Avalonia.Input.Key.F, KeyModifiers.Control);
            True(search.IsFocused || page.GetVisualDescendants().OfType<TextBox>().Any(b => b.Name == ExplorerPage.Names.SearchBox && b.IsFocused) || TopLevel.GetTopLevel(page)?.FocusManager?.GetFocusedElement() == search,
                "Ctrl+F: the search box");
        }
        finally { S621Close(win, vm); }
    }

    /// <summary>T423 (E7 A): a file added or removed by another program shows up by itself about 0.5 s later, and the
    /// selection is kept.</summary>
    private static void T423ExplorerWatch()
    {
        var w = S621Make("s621-watch");
        S621Write(Path.Combine(w.Free, "kept.txt"), "k");
        var (win, vm, page) = S621Open(w);
        try
        {
            S621Go(vm, w.Free);
            Pump(() => vm.Watching);
            vm.Select([vm.Items.Single()]);
            S621Write(Path.Combine(w.Free, "new.txt"), "n");
            var sw = Stopwatch.StartNew();
            Pump(() => vm.Items.Any(i => i.Name == "new.txt"), 10);
            Measurements["t423_watch_s"] = Math.Round(sw.Elapsed.TotalSeconds, 3);
            Eq("kept.txt", vm.Selected.Single().Name, "the selection is kept");
            File.Delete(Path.Combine(w.Free, "new.txt"));
            Pump(() => vm.Items.All(i => i.Name != "new.txt"), 10);
            vm.Deactivate();
            True(!vm.Watching, "not watched when the page is left");
        }
        finally { S621Close(win, vm); }
    }

    /// <summary>T424 (E8 A): a folder with 10,000 files. The first 500 can be shown before the rest is read, the list
    /// makes rows only for what is on screen, and the UI thread never stops for 1.5 s or more (the threshold of every
    /// GUI test). Also 大圖示 on it.</summary>
    private static void T424ExplorerTenThousand()
    {
        var w = S621Make("s621-10000");
        string big = Path.Combine(w.Free, "big");
        Directory.CreateDirectory(big);
        for (int i = 0; i < 10_000; i++) File.WriteAllBytes(Path.Combine(big, "file" + i.ToString("D5") + ".txt"), [(byte)'x']);
        int firstPart = 0;
        var listed = ExplorerLister.List(big, false, default, first => firstPart = first.Count);
        Eq(10_000, listed.Items.Count, "all listed");
        Eq(ExplorerLister.FirstChunk, firstPart, "the first 500 handed over first");
        var (win, vm, page) = S621Open(w);
        try
        {
            double old = _maxUiSlice;
            _maxUiSlice = 0;
            var sw = Stopwatch.StartNew();
            S621Go(vm, big);
            double shown = sw.Elapsed.TotalSeconds;
            Eq(10_000, vm.Items.Count, "10,000 rows");
            var list = Named<ListBox>(page, ExplorerPage.Names.List);
            Pump(() => list.GetVisualDescendants().OfType<ListBoxItem>().Any());
            int made = list.GetVisualDescendants().OfType<ListBoxItem>().Count();
            True(made < 200, "rows made only for the screen: " + made);
            vm.Sort("size");
            Pump(() => true);
            vm.SetViewMode("icons");
            Pump(() => Named<ListBox>(page, ExplorerPage.Names.Icons).IsVisible);
            Pump(() => true);
            vm.SelectAll();
            Pump(() => true);
            double slice = _maxUiSlice;
            _maxUiSlice = Math.Max(old, slice);
            Measurements["t424_10000_shown_s"] = Math.Round(shown, 3);
            Measurements["t424_max_ui_slice_s"] = Math.Round(slice, 3);
            True(slice < 1.5, $"longest UI slice {slice:0.000} s (< 1.5 s)");
            Eq("10000 個項目，選了 10000 個，共 9.8 KB", Named<TextBlock>(page, ExplorerPage.Names.Status).Text, "status bar");
        }
        finally { S621Close(win, vm); }
    }
}
