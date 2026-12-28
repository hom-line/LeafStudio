extern alias leafcore;

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.20 T409-T414 (spec _handoff/S6_20_LEAF_STUDIO_RENAME_SPEC_zh_TW.md R3, R4, R5, R6, R9 A): the program is
/// Leaf Studio.exe, the screen says Leaf Studio, and the first run COPIES the old data folders to the Leaf Studio ones
/// (only when the new one is missing; all or nothing; the old ones never changed; the database by SQLite's backup).
/// Every folder here is a throw-away one under the test's own temporary folder.</summary>
internal static partial class Program
{
    private sealed class S620Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static readonly DateTimeOffset S620Now = new(2026, 12, 6, 8, 30, 0, TimeSpan.Zero);

    /// <summary>Every file under <paramref name="root"/> with its SHA-256, except SQLite's own -wal / -shm index files
    /// (SQLite may update them when it reads the database; the database file itself is compared).</summary>
    private static SortedDictionary<string, string> S620Files(string root)
    {
        var all = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root)) return all;
        foreach (string f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (f.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) || f.EndsWith("-shm", StringComparison.OrdinalIgnoreCase)) continue;
            using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            all[Path.GetRelativePath(root, f)] = Convert.ToHexString(SHA256.HashData(s));
        }
        return all;
    }

    private static T S620Ok<T>(Result<T> result, string what)
    {
        True(result.Ok, what + ": " + result.Failure);
        return result.Value!;
    }

    private static string S620Json(string path) => path.Replace(@"\", @"\\");

    private static void S620ResetSwitches()
    {
        AppContext.SetSwitch(DataFolders.UseOldRoamingSwitch, false);
        AppContext.SetSwitch(DataFolders.UseOldLocalSwitch, false);
    }

    /// <summary>The three old folders of a person who used Leaf before S6.20, under a throw-away root.</summary>
    private static (string Roaming, string Local) S620OldData(string name, string workspace = "搬家測試")
    {
        string root = NewDir(name);
        string roaming = Path.Combine(root, "roaming"), local = Path.Combine(root, "local");
        string tk = Path.Combine(roaming, "DuplexScanPDF");
        Directory.CreateDirectory(Path.Combine(tk, "logs"));
        File.WriteAllText(Path.Combine(tk, "community_preferences.json"), """{"accepted_notice_version":"x","language":"zh-TW"}""");
        File.WriteAllText(Path.Combine(tk, "usage_stats.json"), "{}");
        File.WriteAllBytes(Path.Combine(tk, "glyphsense_v79.sqlite3"), [1, 2, 3, 4]);
        File.WriteAllText(Path.Combine(tk, "logs", "手寫.log"), "一行");
        string dsp = Path.Combine(local, "DuplexScanPDF");
        Directory.CreateDirectory(Path.Combine(dsp, "notes"));
        Directory.CreateDirectory(Path.Combine(dsp, "shell"));
        File.WriteAllText(Path.Combine(dsp, "notes", "index.json"), """{"notes":[]}""");
        // R6: a JSON that names the old folder's full path gets the new one; "DuplexScanPDF2" is another folder
        File.WriteAllText(Path.Combine(dsp, "shell", "settings.json"),
            "{\"last\":\"" + S620Json(Path.Combine(dsp, "notes", "a.pdf")) + "\",\"other\":\"" + S620Json(dsp + "2") + "\",\"self\":\"" + S620Json(dsp) + "\"}");
        string leaf = Path.Combine(local, "Leaf");
        using (var service = WorkspaceService.Open(leaf, NewDir(name + "-temp")).Value)
            service.CreateWorkspace(workspace);
        string blob = Path.Combine(leaf, "blobs", "ab", "ab12");
        Directory.CreateDirectory(Path.GetDirectoryName(blob)!);
        File.WriteAllBytes(blob, [9, 9, 9]);
        File.SetAttributes(blob, FileAttributes.ReadOnly);
        Directory.CreateDirectory(Path.Combine(leaf, "session"));
        File.WriteAllText(Path.Combine(leaf, "session", "workspace.json"), "{\"blobs\":\"" + S620Json(Path.Combine(leaf, "blobs")) + "\"}");
        return (roaming, local);
    }

    // ------------------------------------------------------------------ T409 the program's name (R3 A)

    private static void T409ExeName()
    {
        string csproj = File.ReadAllText(Path.Combine(_repo, "app", "Shell.Desktop", "Shell.Desktop.csproj"));
        True(csproj.Contains("<AssemblyName>Leaf Studio</AssemblyName>", StringComparison.Ordinal), "AssemblyName is Leaf Studio");
        True(csproj.Contains("<RootNamespace>DuplexScanPDF.Shell.Desktop</RootNamespace>", StringComparison.Ordinal), "the inside names are kept");
        string built = Path.Combine(_repo, "app", "Shell.Desktop", "bin", "Release", "net10.0");
        True(File.Exists(Path.Combine(built, "Leaf Studio.exe")), "Leaf Studio.exe is built");
        string dist = File.ReadAllText(Path.Combine(_repo, "tools", "make_dist.py"));
        True(dist.Contains("'Leaf Studio.bat'", StringComparison.Ordinal) && dist.Contains("Leaf Studio.exe\" %*", StringComparison.Ordinal),
            "make_dist: Leaf Studio.bat starts Leaf Studio.exe");
        True(dist.Contains("'dist/Leaf Studio'", StringComparison.Ordinal), "make_dist: dist\\Leaf Studio");
        // no script starts DuplexScanPDF.exe any more (a remark "was DuplexScanPDF.exe" is fine)
        foreach (string script in new[] { Path.Combine("tools", "make_dist.py"), Path.Combine("tools", "run_suite.py"), "run_shell.bat",
                     Path.Combine("tools", "make_manual_kit.py"), Path.Combine("tools", "smoke_shell.py"), Path.Combine("app", "Shell.Tests", "Program.cs") })
            True(!System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(Path.Combine(_repo, script)), @"[\\/'""0]DuplexScanPDF\.exe"),
                script + " does not start DuplexScanPDF.exe");
        True(File.ReadAllText(Path.Combine(_repo, "run_shell.bat")).Contains(@"net10.0\Leaf Studio.exe""", StringComparison.Ordinal), "run_shell.bat starts Leaf Studio.exe");
    }

    // ------------------------------------------------------------------ T410 the name on screen (R4 A)

    private static void T410ScreenName()
    {
        foreach (var (lang, table) in new[] { (ShellText.Zh, ShellText.ZhTable), (ShellText.En, ShellText.EnTable) })
        {
            Eq("Leaf Studio", ShellText.Get(lang, "app.title"), lang + ": the title");
            foreach (var (key, text) in table)
                if (key != "about.name") True(!text.Contains("Leaf 葉", StringComparison.Ordinal), $"{lang} {key}: no Leaf 葉 outside about: {text}");
            True(ShellText.Get(lang, "component.name.engine").StartsWith("Leaf Studio", StringComparison.Ordinal), lang + ": the engine's row");
            True(ShellText.Get(lang, "migration.copied").Contains("{0}", StringComparison.Ordinal) && ShellText.Get(lang, "migration.failed").Contains("{0}", StringComparison.Ordinal),
                lang + ": the copy notices name the folder");
        }
        Eq("Leaf Studio（原名 Leaf 葉、DuplexScanPDF）", ShellText.Get(ShellText.Zh, "about.name"), "about (zh)");
        Eq("Leaf Studio (formerly Leaf and DuplexScanPDF)", ShellText.Get(ShellText.En, "about.name"), "about (en)");
        Eq("給 Leaf Studio 的說明", AppInfo.OnScreen("給 DuplexScanPDF 的說明", false), "Tk's words: the product is Leaf Studio on screen");
    }

    // ------------------------------------------------------------------ T411 the copy (R5, R6 A)

    private static void T411MigrationCopies()
    {
        var (roaming, local) = S620OldData("s620-copy");
        string oldTk = Path.Combine(roaming, "DuplexScanPDF"), oldDsp = Path.Combine(local, "DuplexScanPDF"), oldLeaf = Path.Combine(local, "Leaf");
        var before = (S620Files(oldTk), S620Files(oldDsp), S620Files(oldLeaf));
        try
        {
            var done = DataMigration.Run(roaming, local, new S620Clock(S620Now));
            Eq("roaming:copied,local:copied", string.Join(",", done.Select(d => d.Folder + ":" + d.Outcome)), "both copied");
            string newRoaming = Path.Combine(roaming, "Leaf Studio"), newLocal = Path.Combine(local, "Leaf Studio");
            Eq(newRoaming, done[0].Target, "the roaming target");
            Eq(newLocal, done[1].Target, "the local target");
            Eq(4, done[0].Files, "four roaming files");

            // every old file is in the new folder with the same bytes (the local ones: projects\ for the old Leaf folder)
            var roamingCopy = S620Files(newRoaming);
            True(roamingCopy.Remove(DataMigration.RecordFile), "migrated_from.json in the roaming folder");
            Eq(string.Join("|", before.Item1), string.Join("|", roamingCopy), "the roaming files, byte for byte");
            Eq(before.Item2["notes\\index.json"], S620Files(newLocal)["notes\\index.json"], "the notes index");
            True(File.Exists(Path.Combine(newLocal, "projects", "blobs", "ab", "ab12")), "the blob under projects");
            True(new FileInfo(Path.Combine(newLocal, "projects", "blobs", "ab", "ab12")).IsReadOnly, "a blob stays read-only");
            True(!File.Exists(Path.Combine(newLocal, "projects", "catalog", "leaf.sqlite-wal")) && !File.Exists(Path.Combine(newLocal, "projects", "catalog", "leaf.sqlite-shm")),
                "no -wal / -shm copied (the backup holds them)");
            using (var service = WorkspaceService.Open(DataFolders.Projects(local), NewDir("s620-copy-open")).Value)
                Eq("搬家測試", S620Ok(service.Tree(), "the copied database opens").Single().Workspace.Name, "the workspace is in the copy");

            // R6: the old full paths in JSON became the new ones; another folder's path did not
            var settings = JsonNode.Parse(File.ReadAllText(Path.Combine(newLocal, "shell", "settings.json")))!;
            Eq(Path.Combine(newLocal, "notes", "a.pdf"), (string?)settings["last"], "a path inside the old folder");
            Eq(newLocal, (string?)settings["self"], "the old folder itself");
            Eq(oldDsp + "2", (string?)settings["other"], "DuplexScanPDF2 is another folder");
            Eq(Path.Combine(newLocal, "projects", "blobs"), (string?)JsonNode.Parse(File.ReadAllText(Path.Combine(newLocal, "projects", "session", "workspace.json")))!["blobs"],
                "the old Leaf folder's path became projects\\");

            // migrated_from.json
            var record = JsonNode.Parse(File.ReadAllText(Path.Combine(newLocal, DataMigration.RecordFile)))!;
            Eq(oldDsp + "|.," + oldLeaf + "|projects", string.Join(",", record["from"]!.AsArray().Select(f => (string?)f!["folder"] + "|" + (string?)f["into"])), "from where");
            Eq(newLocal, (string?)record["to"], "to where");
            Eq("2026-12-06T08:30:00Z", (string?)record["at"], "when");
            Eq(done[1].Files, (int)record["files"]!, "how many files");
            Eq(done[1].Bytes, (long)record["bytes"]!, "how many bytes");
            Eq(@"projects\catalog\leaf.sqlite", string.Join(",", record["sqlite_backup"]!.AsArray().Select(b => (string?)b)), "the database by SQLite's backup");
            Eq(@"projects\session\workspace.json,shell\settings.json", string.Join(",", record["paths_rewritten"]!.AsArray().Select(b => (string?)b)), "the files whose paths changed (sorted, each once)");
            True((bool)record["old_folders_kept"]!, "the old folders are kept");

            // the old folders: not one file changed, none removed
            Eq(string.Join("|", before.Item1), string.Join("|", S620Files(oldTk)), "old roaming folder unchanged");
            Eq(string.Join("|", before.Item2), string.Join("|", S620Files(oldDsp)), "old local folder unchanged");
            Eq(string.Join("|", before.Item3), string.Join("|", S620Files(oldLeaf)), "old Leaf folder unchanged");
            True(!DataFolders.UseOldRoaming && !DataFolders.UseOldLocal, "the new folders are used");
            Eq(Path.Combine(local, "Leaf Studio", "projects"), DataFolders.Projects(local), "projects under Leaf Studio");
            Eq("Leaf Studio", NotesEnvironment.LocalFolderName, "the notes centre uses the new folder");
            True(ShellViewModel.MigrationText(done, k => ShellText.Get(ShellText.Zh, k))!.StartsWith("已把舊的資料複製到 " + newRoaming, StringComparison.Ordinal),
                "the notice after a copy");
        }
        finally { S620ResetSwitches(); }
    }

    // ------------------------------------------------------------------ T412 only when the new folder is missing (R5 A)

    private static void T412MigrationOnlyOnce()
    {
        var (roaming, local) = S620OldData("s620-once");
        string newRoaming = Path.Combine(roaming, "Leaf Studio");
        Directory.CreateDirectory(newRoaming);
        File.WriteAllText(Path.Combine(newRoaming, "mine.json"), "{}");
        var first = DataMigration.Run(roaming, null);
        Eq("roaming:none", string.Join(",", first.Select(d => d.Folder + ":" + d.Outcome)), "the new roaming folder exists: nothing copied; local skipped");
        Eq("mine.json", string.Join(",", Directory.GetFiles(newRoaming).Select(Path.GetFileName)), "the existing new folder is not changed");
        True(!Directory.Exists(Path.Combine(local, "Leaf Studio")), "a skipped base folder is not touched");
        var second = DataMigration.Run(null, local);
        Eq("local:copied", string.Join(",", second.Select(d => d.Folder + ":" + d.Outcome)), "the local one copied");
        var third = DataMigration.Run(roaming, local);
        Eq("roaming:none,local:none", string.Join(",", third.Select(d => d.Folder + ":" + d.Outcome)), "the second run copies nothing");

        string empty = NewDir("s620-empty");
        var none = DataMigration.Run(Path.Combine(empty, "r"), Path.Combine(empty, "l"));
        Eq("roaming:none,local:none", string.Join(",", none.Select(d => d.Folder + ":" + d.Outcome)), "no old folder: nothing to copy");
        True(!Directory.Exists(Path.Combine(empty, "r")) && !Directory.Exists(Path.Combine(empty, "l")), "and nothing is made");
        Eq(0, DataMigration.Run("relative", "  ").Count, "a relative or blank base folder is skipped");
        Eq(null, ShellViewModel.MigrationText(third, k => ShellText.Get(ShellText.Zh, k)), "no notice when nothing was copied");

        // agy's review: a file under the new name counts as taken; an old migrated_from.json is not copied; an old folder
        // that is itself a junction is not followed; ~\.duplexscanpdf goes to ~\.leafstudio
        string odd = NewDir("s620-odd");
        Directory.CreateDirectory(Path.Combine(odd, "r", "DuplexScanPDF"));
        File.WriteAllText(Path.Combine(odd, "r", "Leaf Studio"), "a file");
        Eq("roaming:none", string.Join(",", DataMigration.Run(Path.Combine(odd, "r"), null).Select(d => d.Folder + ":" + d.Outcome)), "a file under the new name: nothing copied");
        string oldRecord = Path.Combine(odd, "r2", "DuplexScanPDF");
        Directory.CreateDirectory(oldRecord);
        File.WriteAllText(Path.Combine(oldRecord, DataMigration.RecordFile), "{\"old\":true}");
        File.SetAttributes(Path.Combine(oldRecord, DataMigration.RecordFile), FileAttributes.ReadOnly);
        File.WriteAllText(Path.Combine(oldRecord, "a.json"), "{}");
        var withRecord = DataMigration.Run(Path.Combine(odd, "r2"), null).Single();
        Eq("copied", withRecord.Outcome, "an old folder holding a read-only migrated_from.json copies");
        Eq(1, withRecord.Files, "the old record is not copied or counted");
        Eq(1, (int)JsonNode.Parse(File.ReadAllText(Path.Combine(odd, "r2", "Leaf Studio", DataMigration.RecordFile)))!["version"]!, "the new folder has its own record");
        Directory.CreateDirectory(Path.Combine(odd, "real"));
        File.WriteAllText(Path.Combine(odd, "real", "x.json"), "{}");
        Directory.CreateDirectory(Path.Combine(odd, "r3"));
        var junction = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(odd, "r3", "DuplexScanPDF")}\" \"{Path.Combine(odd, "real")}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        junction.WaitForExit(10000);
        True(Directory.Exists(Path.Combine(odd, "r3", "DuplexScanPDF")), "a junction made for the test");
        Eq("roaming:none", string.Join(",", DataMigration.Run(Path.Combine(odd, "r3"), null).Select(d => d.Folder + ":" + d.Outcome)), "an old folder that is a junction is not followed");
        True(!Directory.Exists(Path.Combine(odd, "r3", "Leaf Studio")), "and nothing is made");
        Directory.Delete(Path.Combine(odd, "r3", "DuplexScanPDF"));   // the junction only (the test's own)
        Directory.CreateDirectory(Path.Combine(odd, "home", ".duplexscanpdf"));
        File.WriteAllText(Path.Combine(odd, "home", ".duplexscanpdf", "usage_stats.json"), "{}");
        Eq("profile:copied", string.Join(",", DataMigration.Run(null, null, userProfile: Path.Combine(odd, "home")).Select(d => d.Folder + ":" + d.Outcome)), "~\\.duplexscanpdf copied");
        True(File.Exists(Path.Combine(odd, "home", ".leafstudio", "usage_stats.json")), "to ~\\.leafstudio");

        string? kit = Environment.GetEnvironmentVariable("DSP_SHELL_DATA");
        try
        {
            Environment.SetEnvironmentVariable("DSP_SHELL_DATA", NewDir("s620-kit"));
            Eq(0, DataMigration.RunForProgram().Count, "a kit folder (tests, smoke runs, demos): nothing is copied");
        }
        finally { Environment.SetEnvironmentVariable("DSP_SHELL_DATA", kit); }
    }

    // ------------------------------------------------------------------ T413 a failure half way (R5 A)

    private static void T413MigrationFailure()
    {
        var (roaming, local) = S620OldData("s620-fail");
        string oldLeaf = Path.Combine(local, "Leaf");
        File.WriteAllText(Path.Combine(oldLeaf, "session", "boom.txt"), "x");
        var before = (S620Files(Path.Combine(local, "DuplexScanPDF")), S620Files(oldLeaf));
        try
        {
            var done = DataMigration.Run(roaming, local, onFile: f =>
            {
                if (Path.GetFileName(f) == "boom.txt") throw new IOException("disk full (test)");
            });
            Eq("roaming:copied,local:failed", string.Join(",", done.Select(d => d.Folder + ":" + d.Outcome)), "the local copy failed half way");
            True(done[1].Files > 0, "some files had been copied before it failed: " + done[1].Files);
            Eq("IOException: disk full (test)", done[1].Error, "why");
            True(!Directory.Exists(Path.Combine(local, "Leaf Studio")), "no half copy under the new name");
            Eq("", string.Join(",", Directory.GetDirectories(local, DataMigration.TempPrefix + "*")), "the temporary folder is removed");
            Eq(string.Join("|", before.Item1), string.Join("|", S620Files(Path.Combine(local, "DuplexScanPDF"))), "old local folder unchanged");
            Eq(string.Join("|", before.Item2), string.Join("|", S620Files(oldLeaf)), "old Leaf folder unchanged");

            // this run keeps using the old local folders; the roaming copy is used
            True(DataFolders.UseOldLocal && !DataFolders.UseOldRoaming, "only the local folders fall back");
            Eq(oldLeaf, DataFolders.Projects(local), "projects: the old Leaf folder");
            Eq(Path.Combine(local, "DuplexScanPDF"), DataFolders.Local(local), "local: the old DuplexScanPDF folder");
            Eq("DuplexScanPDF", NotesEnvironment.LocalFolderName, "the notes centre too (read by the switch's name)");
            Eq(Path.Combine(roaming, "Leaf Studio"), DataFolders.Roaming(roaming), "roaming: the new folder");
            string notice = ShellViewModel.MigrationText(done, k => ShellText.Get(ShellText.Zh, k))!;
            True(notice.StartsWith("沒辦法把舊的資料複製到新的資料夾（" + Path.Combine(local, "Leaf Studio"), StringComparison.Ordinal) && notice.Contains("disk full (test)", StringComparison.Ordinal),
                "the notice says why: " + notice);
            True(notice.EndsWith("這次照舊用舊的資料夾。", StringComparison.Ordinal), "and that the old folders are used");
            True(ShellViewModel.MigrationText(done, k => ShellText.Get(ShellText.En, k))!.StartsWith("Your data could not be copied", StringComparison.Ordinal), "in English too");
        }
        finally { S620ResetSwitches(); }

        // agy's review: while another Leaf Studio copies (it holds the mutex), this one does not touch the folders and uses
        // the old ones this time
        using (var holding = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            var other = new Thread(() =>
            {
                using var m = new Mutex(false, DataMigration.MutexName);
                m.WaitOne();
                holding.Set();
                release.Wait();
                m.ReleaseMutex();
            });
            other.Start();
            holding.Wait();
            try
            {
                var busy = DataMigration.Run(null, local, wait: TimeSpan.FromMilliseconds(200));
                Eq("local:failed", string.Join(",", busy.Select(d => d.Folder + ":" + d.Outcome)), "another program is copying");
                Eq("another Leaf Studio is copying the data", busy[0].Error, "why");
                True(!Directory.Exists(Path.Combine(local, "Leaf Studio")) && DataFolders.UseOldLocal, "nothing touched; the old folders this time");
            }
            finally { release.Set(); other.Join(); S620ResetSwitches(); }
        }

        // the next start tries again; a temporary folder left by a stopped run is removed, a folder of the person's is not
        string leftover = Path.Combine(local, DataMigration.TempPrefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(leftover);
        File.WriteAllText(Path.Combine(leftover, "half.json"), "{");
        File.SetAttributes(Path.Combine(leftover, "half.json"), FileAttributes.ReadOnly);
        string mine = Path.Combine(local, DataMigration.TempPrefix + "mine");
        Directory.CreateDirectory(mine);
        try
        {
            var again = DataMigration.Run(null, local);
            Eq("local:copied", string.Join(",", again.Select(d => d.Folder + ":" + d.Outcome)), "copied on the next start");
            True(!Directory.Exists(leftover), "the stopped run's temporary folder is removed");
            True(Directory.Exists(mine), "a folder that is not the program's own is kept");
            True(File.Exists(Path.Combine(local, "Leaf Studio", "projects", "session", "boom.txt")), "everything is there now");
        }
        finally { S620ResetSwitches(); }
    }

    // ------------------------------------------------------------------ T414 the database by SQLite's backup (R5 A)

    private static void T414MigrationSqliteBackup()
    {
        var (_, local) = S620OldData("s620-sqlite", "第一個");
        string oldLeaf = Path.Combine(local, "Leaf");
        // the old database is still open (another Leaf left running): its newest rows are only in the -wal file
        var open = WorkspaceService.Open(oldLeaf, NewDir("s620-sqlite-open")).Value;
        try
        {
            S620Ok(open.CreateWorkspace("還開著"), "a row written while open");
            True(new FileInfo(Path.Combine(oldLeaf, "catalog", "leaf.sqlite-wal")).Length > 0, "the newest row is in the -wal file");
            var done = DataMigration.Run(null, local);
            Eq("local:copied", string.Join(",", done.Select(d => d.Folder + ":" + d.Outcome)), "copied while the old database is open");
        }
        finally { open.Dispose(); }
        string catalog = Path.Combine(local, "Leaf Studio", "projects", "catalog");
        Eq("leaf.sqlite", string.Join(",", Directory.GetFiles(catalog).Select(Path.GetFileName)), "one database file, no -wal / -shm");
        using (var service = WorkspaceService.Open(Path.Combine(local, "Leaf Studio", "projects"), NewDir("s620-sqlite-new")).Value)
            Eq("第一個,還開著", string.Join(",", S620Ok(service.Tree(), "the copy opens").Select(t => t.Workspace.Name).Order(StringComparer.Ordinal)),
                "the copy has the row that was only in the -wal file (a plain file copy would lose it)");

        // the backup writes a new file only
        string target = Path.Combine(NewDir("s620-backup"), "x.sqlite");
        File.WriteAllText(target, "mine");
        try { DataMigration.SqliteBackup(Path.Combine(catalog, "leaf.sqlite"), target); True(false, "an existing file is refused"); }
        catch (IOException) { Eq("mine", File.ReadAllText(target), "the existing file is not changed"); }
    }
}
