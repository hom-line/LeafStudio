namespace DuplexScanPDF.Update;

/// <summary>What LeafUpdate needs from Windows (tests: a fake one: no window, no process, no registry).</summary>
public interface IUpdateHost
{
    DateTimeOffset Now { get; }
    void Sleep(TimeSpan time);
    /// <summary>The small window's line.</summary>
    void Status(string text);
    /// <summary>The last line, shown a few seconds (Q8 A), then the window closes.</summary>
    void Finish(string text);
    /// <summary>Waits for Leaf's process to end; false when it is still there.</summary>
    bool WaitExit(int pid, TimeSpan timeout);
    /// <summary>The programs that use files of the folder (Windows' Restart Manager), not this one.</summary>
    IReadOnlyList<string> Holders(string folder);
    /// <summary>再試一次 (true) or 取消.</summary>
    bool AskRetry(string text);
    /// <summary>Runs Leaf Studio.exe --update-check &lt;answer&gt;: true when it answered "ok" in time.</summary>
    bool RunCheck(string exe, string answer, TimeSpan timeout);
    void Start(string exe);
    /// <summary>The installer's entry in 程式和功能 (only for the "setup" kind).</summary>
    void SetDisplayVersion(string version);
    /// <summary>A step was reached: "unpacked", "moved-old" (between the two renames). Tests make the next step fail here.</summary>
    void Step(string name);
    /// <summary>V1.0.1 (U7 A): what the window shows now.</summary>
    void Show(UpdateScreen screen);
}

/// <summary>S6.83q (spec 5, 6; Q3-Q5, Q8, Q9 A): swaps the program folder for the new version, or back for the previous one, while
/// Leaf is closed. The person's data folders are never opened: only the program folder, the folders beside it and Leaf's updates
/// folder. Any step that fails puts back what was there.</summary>
public static class Installer
{
    public static readonly TimeSpan LeafExit = TimeSpan.FromMinutes(2), FreeWait = TimeSpan.FromSeconds(30), CheckTime = TimeSpan.FromSeconds(60);
    public const string CheckAnswer = "check.json";

    public static UpdateResult Run(UpdateRequest r, IUpdateHost host)
    {
        UpdateResult result;
        bool install = r.Mode == UpdateRequest.InstallMode;
        string? from = AppFolder.Version(r.App), to = install ? r.Version : AppFolder.PreviousVersion(r.App);
        string last = r.Restart ? "step.restart" : "step.finish";
        var steps = new ScreenSteps(r, host, from, to, install ? ["step.check", "step.wait", "step.backup", "step.swap", last] : ["step.wait", "step.back", last]);
        try { result = install ? Install(r, host, steps) : Rollback(r, host, steps); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            result = new UpdateResult(UpdateResult.Failed, AppFolder.Version(r.App), r.Version, "update.install.problem.io", r.Auto);
        }
        try { result.Write(r.State); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        string? why = result.Reason is { } k ? r.Text("why." + k.Replace("update.install.problem.", "", StringComparison.Ordinal)) : null;
        string said = result.Kind switch
        {
            UpdateResult.Installed => r.Text("done", result.Version ?? ""),
            UpdateResult.RolledBack => r.Text("back", result.Version ?? ""),
            UpdateResult.Cancelled => r.Text("cancelled"),
            _ => r.Text("failed", why ?? ""),
        };
        bool done = result.Kind is UpdateResult.Installed or UpdateResult.RolledBack;
        // U7 A: a failure, when the program folder is the version it was before (every failed step puts back what was there): that
        // it did not finish and the version you still have, then why (each said once)
        string? now = AppFolder.Version(r.App);
        bool kept = result.Kind == UpdateResult.Failed && now is not null && now == from;
        steps.End(kept ? r.Text("kept", UpdateScreen.Shown(now)!) + (why is null ? "" : "\n" + why) : said, failed: !done);
        host.Finish(said);
        // an automatic going back that did not happen does not start the version that did not start (it would go round and round)
        bool start = r.Restart && !(r.Auto && result.Kind != UpdateResult.RolledBack);
        if (start && File.Exists(Path.Combine(r.App, AppFolder.Exe))) host.Start(Path.Combine(AppFolder.Normal(r.App), AppFolder.Exe));
        return result;
    }

    private static UpdateResult Fail(UpdateRequest r, string app, string reason) => new(UpdateResult.Failed, AppFolder.Version(app), r.Version, reason, r.Auto);

    /// <summary>Leaf has ended and nothing uses the folder's files any more (Q4 A: asked, never ended by force); false: 取消.</summary>
    private static bool Settle(UpdateRequest r, IUpdateHost host, string app)
    {
        if (r.WaitPid > 0 && !host.WaitExit(r.WaitPid, LeafExit)) return host.AskRetry(r.Text("holders", "Leaf Studio")) && Settle(r, host, app);
        var until = host.Now + FreeWait;
        while (true)
        {
            var holders = host.Holders(app);
            if (holders.Count == 0) return true;
            if (host.Now < until)
            {
                host.Sleep(TimeSpan.FromSeconds(1));
                continue;
            }
            if (!host.AskRetry(r.Text("holders", string.Join("\n", holders)))) return false;
            until = host.Now + FreeWait;
        }
    }

    private static UpdateResult Install(UpdateRequest r, IUpdateHost host, ScreenSteps steps)
    {
        string app = AppFolder.Normal(r.App), fresh = AppFolder.Beside(app, AppFolder.NewSuffix), previous = AppFolder.Previous(app);
        string? from = AppFolder.Version(app), kind = AppFolder.Kind(app);
        host.Status(r.Text("working"));
        steps.At(0, r.Text("working"));
        if (kind is null || AppFolder.Listed(app) is null) return Fail(r, app, "update.install.problem.notpackaged");
        if (r.Version is null || r.Package is null || r.File is null || r.Sha256 is null) return Fail(r, app, "update.install.problem.package");
        if (from is not null && !Newer(r.Version, from)) return Fail(r, app, "update.install.problem.older");
        steps.At(1);
        if (!Settle(r, host, app)) return new UpdateResult(UpdateResult.Cancelled, from, r.Version, null, false);
        // the file again, now: it may have been changed since it was downloaded
        if (!File.Exists(r.Package)) return Fail(r, app, "update.install.problem.package");
        var (sha, size) = UpdateSignature.Hash(r.Package);
        if (size != r.Size || sha != r.Sha256) return Fail(r, app, "update.install.problem.package");
        if (!UpdateSignature.Verify(r.PublicKey, r.Signature, r.Version, r.File, r.Size, r.Sha256, r.DataChange)) return Fail(r, app, "update.install.problem.signature");
        if (AppFolder.NotWritable(app) is { } readOnly) return Fail(r, app, readOnly);
        steps.At(2);
        if (!Delete(fresh)) return Fail(r, app, "update.install.problem.io");
        if (PackageCheck.Extract(r.Package, fresh, r.Version) is { } problem)
        {
            Delete(fresh);
            return Fail(r, app, problem);
        }
        host.Step("unpacked");
        var carried = new Carried();
        try { Carry(app, fresh, carried); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            carried.Back(fresh, app);
            Delete(fresh);
            return Fail(r, app, "update.install.problem.io");
        }
        if (!Delete(previous) || !Rename(app, previous))
        {
            carried.Back(fresh, app);
            Delete(fresh);
            return Fail(r, app, "update.install.problem.busy");
        }
        host.Step("moved-old");
        steps.At(3);
        if (!Rename(fresh, app))
        {
            Rename(previous, app);
            carried.Back(fresh, app);
            Delete(fresh);
            return Fail(r, app, "update.install.problem.busy");
        }
        Hide(previous, true);
        // Q9 A, the first check: the new version loads without a window and without the person's data
        string answer = Path.Combine(r.State, CheckAnswer);
        Delete(answer);
        bool ok = host.RunCheck(Path.Combine(app, AppFolder.Exe), answer, CheckTime);
        Delete(answer);
        if (!ok)
        {
            if (Rename(app, fresh) && Rename(previous, app))
            {
                Hide(app, false);
                carried.Back(fresh, app);
                Delete(fresh);
            }
            return Fail(r, app, "update.install.problem.check");
        }
        if (kind == AppFolder.Setup) host.SetDisplayVersion(r.Version);
        steps.At(4);
        UpdateHealth.Watch(r.State, r.Version);
        return new UpdateResult(UpdateResult.Installed, r.Version, from, null, false);
    }

    private static UpdateResult Rollback(UpdateRequest r, IUpdateHost host, ScreenSteps steps)
    {
        string app = AppFolder.Normal(r.App), previous = AppFolder.Previous(app), swap = AppFolder.Beside(app, AppFolder.SwapSuffix);
        string? from = AppFolder.Version(app), to = AppFolder.PreviousVersion(app), kind = AppFolder.Kind(app);
        host.Status(r.Text("working"));
        steps.At(0, r.Text("working"));
        if (kind is null || AppFolder.Listed(app) is null) return Fail(r, app, "update.install.problem.notpackaged");
        if (to is null) return Fail(r, app, "update.install.problem.noprevious");
        if (!Settle(r, host, app)) return new UpdateResult(UpdateResult.Cancelled, from, to, null, r.Auto);
        steps.At(1);
        if (AppFolder.NotWritable(app) is { } readOnly) return Fail(r, app, readOnly);
        if (!Delete(swap)) return Fail(r, app, "update.install.problem.io");
        var carried = new Carried();
        try { Carry(app, previous, carried); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            carried.Back(previous, app);
            return Fail(r, app, "update.install.problem.io");
        }
        if (!Rename(app, swap))
        {
            carried.Back(previous, app);
            return Fail(r, app, "update.install.problem.busy");
        }
        host.Step("moved-old");
        if (!Rename(previous, app))
        {
            Rename(swap, app);
            carried.Back(previous, app);
            return Fail(r, app, "update.install.problem.busy");
        }
        Hide(app, false);
        if (Rename(swap, previous)) Hide(previous, true);
        if (kind == AppFolder.Setup) host.SetDisplayVersion(to);
        steps.At(2);
        UpdateHealth.Clear(r.State);
        return new UpdateResult(UpdateResult.RolledBack, to, from, null, r.Auto);
    }

    /// <summary>a newer than b.</summary>
    public static bool Newer(string a, string b) => Parse(a) is { } x && Parse(b) is { } y && x > y;

    private static Version? Parse(string text) => System.Version.TryParse(text.Trim().TrimStart('V', 'v'), out var v) ? v : null;

    /// <summary>What was moved from the program folder (relative paths), to be moved back.</summary>
    private sealed class Carried
    {
        public readonly List<(string Path, bool Folder)> Moved = [];

        /// <summary>From where they are now (<paramref name="holder"/>) back to <paramref name="origin"/>.</summary>
        public void Back(string holder, string origin)
        {
            for (int i = Moved.Count - 1; i >= 0; i--)
            {
                var (rel, folder) = Moved[i];
                string at = Path.Combine(holder, rel), to = Path.Combine(origin, rel);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    if (folder) Directory.Move(at, to);
                    else File.Move(at, to);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>Spec 4: what the person put in the program folder (what its MANIFEST.json does not list: models, the uninstaller,
    /// links of their own) goes along, unchanged. A path the other version has too stays where it is (that version's file is
    /// used), but the kind of installation always goes along.</summary>
    private static void Carry(string from, string to, Carried carried)
    {
        var listed = AppFolder.Listed(from) ?? throw new IOException("no MANIFEST.json");
        var below = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string p in listed)
            for (int i = p.IndexOf('/', StringComparison.Ordinal); i > 0; i = p.IndexOf('/', i + 1)) below.Add(p[..i]);
        Walk(from, from, to, listed, below, carried);
        string kind = Path.Combine(from, AppFolder.KindFile);
        if (File.Exists(kind)) File.Copy(kind, Path.Combine(to, AppFolder.KindFile), overwrite: true);
    }

    private static void Walk(string root, string dir, string to, HashSet<string> listed, HashSet<string> below, Carried carried)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(dir))
        {
            string rel = AppFolder.Relative(root, entry);
            var attributes = File.GetAttributes(entry);
            bool folder = attributes.HasFlag(FileAttributes.Directory);
            if (folder && !attributes.HasFlag(FileAttributes.ReparsePoint) && below.Contains(rel))
            {
                Walk(root, entry, to, listed, below, carried);
                continue;
            }
            if (rel.Equals(AppFolder.Manifest, StringComparison.OrdinalIgnoreCase) || rel.Equals(AppFolder.KindFile, StringComparison.OrdinalIgnoreCase) || listed.Contains(rel)) continue;
            string target = Path.Combine(to, rel);
            if (File.Exists(target) || Directory.Exists(target))
            {
                if (folder && !attributes.HasFlag(FileAttributes.ReparsePoint)) Walk(root, entry, to, listed, below, carried);          // its files one by one
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (folder) Directory.Move(entry, target);
            else File.Move(entry, target);
            carried.Moved.Add((rel, folder));
        }
    }

    private static bool Rename(string from, string to)
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                Directory.Move(from, to);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(200 * (i + 1)); }
        }
        return false;
    }

    private static bool Delete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                foreach (string f in Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                    File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(path, recursive: true);
            }
            else if (File.Exists(path)) File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void Hide(string folder, bool hidden)
    {
        try
        {
            var a = File.GetAttributes(folder);
            File.SetAttributes(folder, hidden ? a | FileAttributes.Hidden : a & ~FileAttributes.Hidden);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
