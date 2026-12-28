using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Dsp;

/// <summary>What one folder's first-run copy did.</summary>
/// <param name="Folder">"roaming" or "local".</param>
/// <param name="Outcome">"none" (nothing to copy, or the new folder is already there), "copied" or "failed".</param>
/// <param name="Target">The new folder.</param>
/// <param name="Sources">The old folders that were copied (only those that existed).</param>
/// <param name="Files">Files copied (migrated_from.json not counted).</param>
/// <param name="Bytes">Their total size.</param>
/// <param name="Error">For "failed": the exception's type and message.</param>
public sealed record FolderMigration(string Folder, string Outcome, string Target, IReadOnlyList<string> Sources, int Files, long Bytes, string? Error);

/// <summary>S6.20 (spec _handoff/S6_20_LEAF_STUDIO_RENAME_SPEC_zh_TW.md, R5, R6 A, ADR-0039): the first run of Leaf Studio
/// COPIES the old data folders to the new ones (<see cref="DataFolders"/>), before anything in the program opens them.
/// <list type="bullet">
/// <item>Only when the new folder is missing and an old one exists.</item>
/// <item>Into a temporary folder next to the new one; renamed to the new name only when everything was copied. On any
/// failure the temporary folder is removed, nothing is left half copied, and this run keeps using the old folders
/// (<see cref="DataFolders.UseOldRoamingSwitch"/>, <see cref="DataFolders.UseOldLocalSwitch"/>).</item>
/// <item>The old folders are only read: never changed, never deleted (the person deletes them after checking).</item>
/// <item>A SQLite database (*.sqlite) is copied with SQLite's own backup (a consistent copy even if another program has
/// it open); its -wal, -shm and -journal files are not copied (the backup holds their content).</item>
/// <item>R6: the databases keep no path of the data folders (blobs are named by their SHA-256; Claude checked the schema
/// and the real catalog on 2026-12-06). JSON files of the copy that name an old folder's full path get the new path.</item>
/// <item>migrated_from.json in the new folder says from where, when, how many files and how many bytes.</item>
/// <item>Links and junctions inside the old folders are not followed (skipped, and listed in migrated_from.json).</item>
/// </list></summary>
public static class DataMigration
{
    public const string RecordFile = "migrated_from.json";
    /// <summary>The temporary folder's name starts with this (".Leaf Studio.copying-" + a new id).</summary>
    public const string TempPrefix = "." + DataFolders.Name + ".copying-";
    private static readonly string[] SqliteSidecars = ["-wal", "-shm", "-journal"];

    /// <summary>The named mutex that lets only one Leaf Studio copy at a time (agy's review: two programs started at once
    /// must not remove each other's temporary folder).</summary>
    public const string MutexName = @"Local\LeafStudio.DataMigration";

    /// <summary>Copies the folders if needed and sets the switches of the ones that failed. <paramref name="appData"/>
    /// and <paramref name="localAppData"/> are the base folders (blank or relative = that folder is skipped);
    /// <paramref name="userProfile"/>, when given, also copies ~\.duplexscanpdf to ~\.leafstudio (the data folder when
    /// APPDATA is blank). <paramref name="onFile"/> is called before each file is copied (tests make it throw).
    /// <paramref name="wait"/>: how long to wait for another Leaf Studio's copy (default 2 minutes; then every folder
    /// that still needs copying fails, and this run uses the old folders).</summary>
    public static IReadOnlyList<FolderMigration> Run(string? appData, string? localAppData, TimeProvider? clock = null, Action<string>? onFile = null,
        string? userProfile = null, TimeSpan? wait = null)
    {
        clock ??= TimeProvider.System;
        appData = Full(appData);
        localAppData = Full(localAppData);
        userProfile = Full(userProfile);
        using var mutex = new Mutex(false, MutexName);
        bool owned;
        try { owned = mutex.WaitOne(wait ?? TimeSpan.FromMinutes(2)); }
        catch (AbandonedMutexException) { owned = true; }   // the other program stopped half way: its temporary folder is a leftover now
        try
        {
            return RunLocked(appData, localAppData, userProfile, clock, onFile, owned);
        }
        finally
        {
            if (owned) mutex.ReleaseMutex();
        }
    }

    private static string? Full(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path.Trim()) ? Path.GetFullPath(path.Trim()).TrimEnd('\\') : null;

    private static IReadOnlyList<FolderMigration> RunLocked(string? appData, string? localAppData, string? userProfile, TimeProvider clock,
        Action<string>? onFile, bool owned)
    {
        var done = new List<FolderMigration>();
        FolderMigration Copy(string folder, string target, IReadOnlyList<(string Source, string Into)> sources) => owned
            ? DataMigration.Copy(folder, target, sources, clock, onFile)
            : NeedsCopy(target, sources)
                ? new(folder, "failed", target, [.. sources.Where(s => Directory.Exists(s.Source)).Select(s => s.Source)], 0, 0, "another Leaf Studio is copying the data")
                : new(folder, "none", target, [], 0, 0, null);
        if (appData is not null)
        {
            var roaming = Copy("roaming", Path.Combine(appData, DataFolders.Name),
                [(Path.Combine(appData, DataFolders.OldRoamingName), "")]);
            if (roaming.Outcome == "failed") AppContext.SetSwitch(DataFolders.UseOldRoamingSwitch, true);
            done.Add(roaming);
        }
        if (userProfile is not null)
        {
            var profile = Copy("profile", Path.Combine(userProfile, DataFolders.ProfileName),
                [(Path.Combine(userProfile, DataFolders.OldProfileName), "")]);
            if (profile.Outcome == "failed") AppContext.SetSwitch(DataFolders.UseOldRoamingSwitch, true);
            done.Add(profile);
        }
        if (localAppData is not null)
        {
            var local = Copy("local", Path.Combine(localAppData, DataFolders.Name),
                [(Path.Combine(localAppData, DataFolders.OldLocalName), ""),
                 (Path.Combine(localAppData, DataFolders.OldProjectsName), DataFolders.ProjectsName)]);
            if (local.Outcome == "failed") AppContext.SetSwitch(DataFolders.UseOldLocalSwitch, true);
            done.Add(local);
        }
        return done;
    }

    /// <summary>Something is there under the name (a folder, a file, or a link, even a broken one).</summary>
    private static bool Taken(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    /// <summary>An old folder that is a real folder (agy: an old folder that is itself a link or junction is not followed).</summary>
    private static bool RealFolder(string path) =>
        Directory.Exists(path) && !new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint);

    private static bool NeedsCopy(string target, IReadOnlyList<(string Source, string Into)> sources) =>
        !Taken(target) && sources.Any(s => RealFolder(s.Source));

    /// <summary>The program's own start: the APPDATA and LOCALAPPDATA variables (as <see cref="AppStore.DefaultDataDir"/>;
    /// the test suite points them at throw-away folders), else the known folders. Nothing is copied when the program
    /// runs on a kit folder (DSP_SHELL_DATA: tests, smoke runs, demos).</summary>
    public static IReadOnlyList<FolderMigration> RunForProgram()
    {
        if (Environment.GetEnvironmentVariable("DSP_SHELL_DATA") is { Length: > 0 }) return [];
        // APPDATA blank: AppStore keeps its data in ~\.leafstudio (was ~\.duplexscanpdf), so that is copied too
        string? profile = (Environment.GetEnvironmentVariable("APPDATA") ?? "").Trim().Length == 0
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : null;
        return Run(DataFolders.AppData(), DataFolders.LocalAppData(),
            userProfile: profile);
    }

    private static FolderMigration Copy(string folder, string target, IReadOnlyList<(string Source, string Into)> sources, TimeProvider clock, Action<string>? onFile)
    {
        var present = sources.Where(s => RealFolder(s.Source)).ToList();
        var skipped = sources.Where(s => Directory.Exists(s.Source) && !RealFolder(s.Source)).Select(s => s.Source).ToList();
        if (Taken(target) || present.Count == 0)
            return new(folder, "none", target, [.. present.Select(s => s.Source)], 0, 0, null);
        string parent = Path.GetDirectoryName(target)!;
        RemoveOwnLeftovers(parent);
        string temp = Path.Combine(parent, TempPrefix + Guid.NewGuid().ToString("N"));
        int files = 0;
        long bytes = 0;
        var backups = new List<string>();
        var rewritten = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            Directory.CreateDirectory(temp);
            foreach (var (source, into) in present)
            {
                string root = into.Length > 0 ? Path.Combine(temp, into) : temp;
                Directory.CreateDirectory(root);
                CopyTree(source, root, temp, onFile, backups, skipped, ref files, ref bytes, top: true);
            }
            foreach (var (source, into) in present)
                RewritePaths(temp, source, into.Length > 0 ? Path.Combine(target, into) : target, rewritten);
            // agy: the size after the paths were rewritten
            bytes = Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            var record = new JsonObject
            {
                ["version"] = 1,
                ["from"] = new JsonArray([.. present.Select(s => (JsonNode)new JsonObject { ["folder"] = s.Source, ["into"] = s.Into.Length > 0 ? s.Into : "." })]),
                ["to"] = target,
                ["at"] = clock.GetUtcNow().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
                ["files"] = files,
                ["bytes"] = bytes,
                ["sqlite_backup"] = new JsonArray([.. backups.Select(b => (JsonNode)b)]),
                ["paths_rewritten"] = new JsonArray([.. rewritten.Select(r => (JsonNode)r)]),
                ["links_skipped"] = new JsonArray([.. skipped.Select(k => (JsonNode)k)]),
                ["old_folders_kept"] = true,
            };
            File.WriteAllText(Path.Combine(temp, RecordFile), record.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            Directory.Move(temp, target);
            return new(folder, "copied", target, [.. present.Select(s => s.Source)], files, bytes, null);
        }
        catch (Exception ex)
        {
            RemoveTemp(temp);
            return new(folder, "failed", target, [.. present.Select(s => s.Source)], files, bytes, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static void CopyTree(string source, string destination, string temp, Action<string>? onFile, List<string> backups,
        List<string> skipped, ref int files, ref long bytes, bool top = false)
    {
        var dbs = Directory.GetFiles(source, "*.sqlite").Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.GetFiles(source))
        {
            var info = new FileInfo(file);
            string name = info.Name;
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) { skipped.Add(file); continue; }
            if (top && name.Equals(RecordFile, StringComparison.OrdinalIgnoreCase)) continue;    // the new folder gets its own
            if (SqliteSidecars.Any(s => name.EndsWith(s, StringComparison.OrdinalIgnoreCase) && dbs.Contains(name[..^s.Length]))) continue;
            onFile?.Invoke(file);
            string target = Path.Combine(destination, name);
            if (name.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase))
            {
                SqliteBackup(file, target);
                backups.Add(Path.GetRelativePath(temp, target));
            }
            else
            {
                File.Copy(file, target, overwrite: false);
                if (new FileInfo(target).Length != info.Length) throw new IOException("copied size differs: " + file);
                // a read-only file (a blob) stays read-only; the old one is not touched
            }
            files++;
            bytes += new FileInfo(target).Length;
        }
        foreach (string dir in Directory.GetDirectories(source))
        {
            if (new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint)) { skipped.Add(dir); continue; }
            string sub = Path.Combine(destination, Path.GetFileName(dir));
            Directory.CreateDirectory(sub);
            CopyTree(dir, sub, temp, onFile, backups, skipped, ref files, ref bytes);
        }
    }

    /// <summary>R6: a JSON file of the copy that names <paramref name="oldRoot"/> (written as JSON writes a path, with
    /// doubled backslashes) gets <paramref name="newRoot"/> instead. Read-only files are left as they are: they are blobs,
    /// named by their SHA-256, and must keep their bytes. Paths of the other data folder (a roaming file naming a local
    /// folder) are not changed: the two folders are copied on their own, and the real data has no such path.</summary>
    private static void RewritePaths(string temp, string oldRoot, string newRoot, ISet<string> rewritten)
    {
        // the folder's full path as JSON writes it (backslashes doubled), then a backslash or the end of the string
        // ("...\Leaf" must not match "...\Leaf2")
        var pattern = new Regex(Regex.Escape(oldRoot.TrimEnd('\\').Replace(@"\", @"\\")) + @"(?=\\\\|"")",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        string replacement = newRoot.TrimEnd('\\').Replace(@"\", @"\\").Replace("$", "$$");
        foreach (string file in Directory.EnumerateFiles(temp, "*.json", SearchOption.AllDirectories))
        {
            var info = new FileInfo(file);
            if (info.IsReadOnly || info.Length > 16 << 20 || info.Name == RecordFile) continue;
            string text = File.ReadAllText(file);
            if (!pattern.IsMatch(text)) continue;
            File.WriteAllText(file, pattern.Replace(text, replacement));
            rewritten.Add(Path.GetRelativePath(temp, file));
        }
    }

    /// <summary>A temporary folder of an earlier run that stopped half way (the program's own, never the person's).</summary>
    private static void RemoveOwnLeftovers(string parent)
    {
        if (!Directory.Exists(parent)) return;
        foreach (string dir in Directory.GetDirectories(parent, TempPrefix + "*"))
            if (Path.GetFileName(dir).Length == TempPrefix.Length + 32) RemoveTemp(dir);
    }

    private static void RemoveTemp(string temp)
    {
        try
        {
            if (!Directory.Exists(temp)) return;
            foreach (string f in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(temp, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>sqlite3_backup of <paramref name="source"/> (opened read-only) into a new <paramref name="target"/>.</summary>
    internal static void SqliteBackup(string source, string target)
    {
        if (File.Exists(target)) throw new IOException("target exists: " + target);
        IntPtr from = IntPtr.Zero, to = IntPtr.Zero;
        try
        {
            Check(Native.Open(source, out from, 0x01, IntPtr.Zero), from, "open " + source);          // SQLITE_OPEN_READONLY
            Native.BusyTimeout(from, 5000);
            Check(Native.Open(target, out to, 0x02 | 0x04, IntPtr.Zero), to, "create " + target);     // READWRITE | CREATE
            IntPtr backup = Native.BackupInit(to, "main", from, "main");
            if (backup == IntPtr.Zero) throw new IOException("sqlite backup_init: " + Native.ErrCode(to));
            int step = 0, finish;
            try
            {
                int tries = 0;
                do
                {
                    step = Native.BackupStep(backup, -1);
                    if (step is 5 or 6) { if (++tries > 50) break; Thread.Sleep(100); }                // BUSY, LOCKED
                }
                while (step is 5 or 6);
            }
            finally { finish = Native.BackupFinish(backup); }
            if (step != 101 || finish != 0) throw new IOException($"sqlite backup: step {step}, finish {finish}");  // SQLITE_DONE
        }
        finally
        {
            if (to != IntPtr.Zero) Native.Close(to);
            if (from != IntPtr.Zero) Native.Close(from);
        }
    }

    private static void Check(int rc, IntPtr db, string what)
    {
        if (rc != 0) throw new IOException("sqlite " + what + ": " + rc + (db != IntPtr.Zero ? " / " + Native.ErrCode(db) : ""));
    }

    private static class Native
    {
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_close", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int Close(IntPtr db);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_busy_timeout", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int BusyTimeout(IntPtr db, int milliseconds);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_extended_errcode", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int ErrCode(IntPtr db);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_backup_init", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern IntPtr BackupInit(IntPtr destination, [MarshalAs(UnmanagedType.LPUTF8Str)] string destinationName,
            IntPtr source, [MarshalAs(UnmanagedType.LPUTF8Str)] string sourceName);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_backup_step", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int BackupStep(IntPtr backup, int pages);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_backup_finish", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int BackupFinish(IntPtr backup);
    }
}
