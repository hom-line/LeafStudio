using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Shell.UI.Update;
using DuplexScanPDF.Update;
using UN = DuplexScanPDF.Shell.UI.ShellView.UpdateNames;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83q (spec _handoff/S6_83q_UPDATE_INSTALL_SPEC_zh_TW.md, Q1-Q12 all A, the user 2026-12-27): installing, going back,
/// 立即安裝. Nothing goes out (the version lists are the tests' own, the fake handler of S6.83p answers); every folder is the test's
/// own (a fake program folder, fake data folders beside it); the key is made by the test; LeafUpdate.exe runs once for real.</summary>
internal static partial class Program
{
    /// <summary>A fake Windows for LeafUpdate: no window, no process, no registry.</summary>
    private sealed class S683qHost : IUpdateHost
    {
        public DateTimeOffset Now { get; set; } = new(2027, 2, 1, 9, 0, 0, TimeSpan.FromHours(8));
        public readonly List<string> Lines = [], Asked = [], Checked = [], Started = [], Versions = [], Steps = [];
        public readonly List<UpdateScreen> Screens = [];          // V1.0.1 (U7 A)
        public string? Finished;
        public bool LeafEnds = true;
        public Queue<IReadOnlyList<string>> HolderAnswers = new();
        public Queue<bool> Retries = new();
        public Func<string, bool> Check = _ => true;
        public Action<string>? OnStep;

        public void Sleep(TimeSpan time) => Now += time;
        public void Status(string text) => Lines.Add(text);
        public void Finish(string text) => Finished = text;
        public bool WaitExit(int pid, TimeSpan timeout) => LeafEnds;
        public IReadOnlyList<string> Holders(string folder) => HolderAnswers.Count > 0 ? HolderAnswers.Dequeue() : [];
        public bool AskRetry(string text)
        {
            Asked.Add(text);
            return Retries.Count > 0 && Retries.Dequeue();
        }
        public bool RunCheck(string exe, string answer, TimeSpan timeout)
        {
            Checked.Add(exe);
            return Check(exe);
        }
        public void Start(string exe) => Started.Add(exe);
        public void SetDisplayVersion(string version) => Versions.Add(version);
        public void Show(UpdateScreen screen) => Screens.Add(screen);
        public void Step(string name)
        {
            Steps.Add(name);
            OnStep?.Invoke(name);
        }
    }

    /// <summary>A packaged program folder of the test's own: Leaf Studio.exe, two libraries, version.json, install-kind.json, MANIFEST.json.</summary>
    private static string S683qMakeApp(string folder, string version, string kind = AppFolder.Portable, string? extra = null)
    {
        Directory.CreateDirectory(Path.Combine(folder, "lib"));
        File.WriteAllText(Path.Combine(folder, AppFolder.Exe), "Leaf Studio " + version);
        File.WriteAllText(Path.Combine(folder, "Leaf Studio.dll"), "dll " + version);
        File.WriteAllText(Path.Combine(folder, "lib", "Shared.dll"), "shared " + version);
        if (extra is not null) File.WriteAllText(Path.Combine(folder, extra), "shipped " + version);
        File.WriteAllText(Path.Combine(folder, AppFolder.VersionFile), new JsonObject { ["version"] = version }.ToJsonString());
        File.WriteAllText(Path.Combine(folder, AppFolder.KindFile), new JsonObject { ["kind"] = kind }.ToJsonString());
        S683qManifest(folder);
        return folder;
    }

    private static void S683qManifest(string folder)
    {
        var files = new JsonArray();
        foreach (string f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string rel = AppFolder.Relative(folder, f);
            if (rel == AppFolder.Manifest) continue;
            var (sha, size) = UpdateSignature.Hash(f);
            files.Add(new JsonObject { ["path"] = rel, ["size"] = size, ["sha256"] = sha });
        }
        File.WriteAllText(Path.Combine(folder, AppFolder.Manifest), new JsonObject { ["files"] = files }.ToJsonString());
    }

    /// <summary>The new version's Portable.zip ("Leaf Studio/..." inside); <paramref name="tamper"/> changes the zip afterwards.</summary>
    private static string S683qZip(string dir, string version, Action<ZipArchive>? tamper = null, string? extra = null)
    {
        string staged = S683qMakeApp(Path.Combine(dir, "staged-" + version, "Leaf Studio"), version, extra: extra);
        string zip = Path.Combine(dir, "Leaf-Studio-" + version + "-Portable.zip");
        File.Delete(zip);
        ZipFile.CreateFromDirectory(staged, zip, CompressionLevel.Fastest, includeBaseDirectory: true);
        if (tamper is not null)
            using (var a = ZipFile.Open(zip, ZipArchiveMode.Update)) tamper(a);
        return zip;
    }

    private sealed class S683qKey
    {
        public readonly ECDsa Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public string Public => Convert.ToBase64String(Key.ExportSubjectPublicKeyInfo());

        public string Sign(string version, string file, long size, string sha, bool dataChange) =>
            Convert.ToBase64String(Key.SignData(UpdateSignature.Bytes(version, file, size, sha, dataChange), HashAlgorithmName.SHA256));
    }

    private static UpdateRequest S683qInstall(string app, string state, string zip, string version, S683qKey key, bool dataChange = false, bool restart = false)
    {
        var (sha, size) = UpdateSignature.Hash(zip);
        string file = "https://leaf-updates.test/" + Path.GetFileName(zip);
        return new UpdateRequest
        {
            Mode = UpdateRequest.InstallMode, App = app, State = state, Package = zip, Version = version, File = file, Size = size, Sha256 = sha,
            Signature = key.Sign(version, file, size, sha, dataChange), DataChange = dataChange, PublicKey = key.Public, WaitPid = 0, Restart = restart,
        };
    }

    /// <summary>Every file of a folder: its SHA-256 and when it was written.</summary>
    private static Dictionary<string, string> S683qFiles(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(f => AppFolder.Relative(folder, f),
            f => UpdateSignature.Hash(f).Sha256 + "@" + File.GetLastWriteTimeUtc(f).Ticks);

    private static void S683qSame(Dictionary<string, string> before, string folder, string what)
    {
        var now = S683qFiles(folder);
        True(before.Count == now.Count && before.All(kv => now.TryGetValue(kv.Key, out var v) && v == kv.Value), what + ": " + string.Join(", ", before.Keys.Except(now.Keys).Concat(now.Keys.Except(before.Keys))));
    }

    /// <summary>The fake data folders beside the program (as %APPDATA%\Leaf Studio, %LOCALAPPDATA%\Leaf Studio): never to change.</summary>
    private static string S683qData(string root)
    {
        string data = Path.Combine(root, "data");
        foreach (string d in new[] { "Roaming\\Leaf Studio", "Local\\Leaf Studio\\chat", "Local\\Leaf Studio\\projects" })
        {
            Directory.CreateDirectory(Path.Combine(data, d));
            File.WriteAllText(Path.Combine(data, d, "kept.json"), "{\"mine\": \"" + d.Replace("\\", "/", StringComparison.Ordinal) + "\"}");
        }
        return data;
    }

    private sealed record S683qWorld(string Root, string App, string State, string Data, S683qKey Key, S683qHost Host);

    private static S683qWorld S683qNew(string kind = AppFolder.Portable)
    {
        string root = NewDir("s683q");
        string app = S683qMakeApp(Path.Combine(root, "Leaf Studio"), "V1.0.0", kind);
        return new(root, app, Path.Combine(root, "updates"), S683qData(root), new S683qKey(), new S683qHost());
    }

    /// <summary>T950 (spec 5, Q3 A, Q5 A): installing puts the new version in the program folder and the old one hidden beside it, the
    /// check runs on the new Leaf Studio.exe, the result is written and the version watched; the data folders do not change.</summary>
    private static void T950UpdateInstallSwap()
    {
        var w = S683qNew();
        var data = S683qFiles(w.Data);
        var old = S683qFiles(w.App);
        string zip = S683qZip(w.Root, "V1.0.1");
        var r = Installer.Run(S683qInstall(w.App, w.State, zip, "V1.0.1", w.Key, restart: true), w.Host);
        Eq(UpdateResult.Installed, r.Kind, "installed: " + r.Reason);
        Eq("V1.0.1", AppFolder.Version(w.App), "the new version in the program folder");
        Eq("Leaf Studio V1.0.1", File.ReadAllText(Path.Combine(w.App, AppFolder.Exe)), "its files");
        string previous = AppFolder.Previous(w.App);
        S683qSame(old, previous, "the old version kept unchanged beside it");
        True(new DirectoryInfo(previous).Attributes.HasFlag(FileAttributes.Hidden), "hidden");
        Eq("V1.0.0", AppFolder.PreviousVersion(w.App), "one previous version");
        False(Directory.Exists(AppFolder.Beside(w.App, AppFolder.NewSuffix)), "nothing left half way");
        Eq(Path.Combine(w.App, AppFolder.Exe), w.Host.Checked.Single(), "the check ran on the new Leaf Studio.exe");
        Eq(Path.Combine(w.App, AppFolder.Exe), w.Host.Started.Single(), "立即安裝 starts it again");
        True(w.Host.Finished?.Contains("V1.0.1", StringComparison.Ordinal) == true, "its window says so");
        Eq(0, w.Host.Versions.Count, "portable: no registry");
        var said = UpdateResult.Take(w.State)!;
        Eq((UpdateResult.Installed, "V1.0.1", "V1.0.0"), (said.Kind, said.Version, said.From), "result.json");
        Eq(null, UpdateResult.Take(w.State), "said once");
        Eq("V1.0.1", UpdateHealth.Read(w.State)?.Watch, "the new version is watched (Q9 A)");
        S683qSame(data, w.Data, "the data folders did not change");
        // a second update: still only one previous version, the one before
        var r2 = Installer.Run(S683qInstall(w.App, w.State, S683qZip(w.Root, "V1.0.2"), "V1.0.2", w.Key), new S683qHost());
        Eq(UpdateResult.Installed, r2.Kind, "again");
        Eq("V1.0.1", AppFolder.PreviousVersion(w.App), "only the one before is kept");
        Eq(1, Directory.GetDirectories(w.Root).Count(d => Path.GetFileName(d).StartsWith("Leaf Studio.", StringComparison.Ordinal)), "one folder beside it");
    }

    /// <summary>T951 (spec 4, Q1 A): what the person put in the program folder goes along unchanged (models, the uninstaller, a folder of
    /// their own); a path the new version ships is the new one (theirs stays in the previous version); the installer's kind stays and
    /// its entry in 程式和功能 gets the new version; a portable one has no registry.</summary>
    private static void T951UpdateCarriesYours()
    {
        var w = S683qNew(AppFolder.Setup);
        Directory.CreateDirectory(Path.Combine(w.App, "models", "chat"));
        Directory.CreateDirectory(Path.Combine(w.App, "models", "bg", "mine"));
        File.WriteAllText(Path.Combine(w.App, "models", "chat", "my.gguf"), "a model of mine");
        File.WriteAllText(Path.Combine(w.App, "models", "bg", "mine", "bg.onnx"), "background");
        File.WriteAllText(Path.Combine(w.App, "unins000.exe"), "uninstaller");
        File.WriteAllText(Path.Combine(w.App, "unins000.dat"), "its list");
        File.WriteAllText(Path.Combine(w.App, "lib", "notes.txt"), "beside a shipped file");
        File.WriteAllText(Path.Combine(w.App, "README_mine.md"), "mine, but the new version ships it too");
        var yours = new[] { "models/chat/my.gguf", "models/bg/mine/bg.onnx", "unins000.exe", "unins000.dat", "lib/notes.txt" }
            .ToDictionary(p => p, p => UpdateSignature.Hash(Path.Combine(w.App, p)).Sha256);
        var r = Installer.Run(S683qInstall(w.App, w.State, S683qZip(w.Root, "V1.0.1", extra: "README_mine.md"), "V1.0.1", w.Key), w.Host);
        Eq(UpdateResult.Installed, r.Kind, "installed: " + r.Reason);
        foreach (var (p, sha) in yours) Eq(sha, UpdateSignature.Hash(Path.Combine(w.App, p)).Sha256, "went along unchanged: " + p);
        Eq("shipped V1.0.1", File.ReadAllText(Path.Combine(w.App, "README_mine.md")), "the new version's file is used");
        Eq("mine, but the new version ships it too", File.ReadAllText(Path.Combine(AppFolder.Previous(w.App), "README_mine.md")), "theirs stays in the previous version");
        Eq(AppFolder.Setup, AppFolder.Kind(w.App), "still the installer's");
        Eq("V1.0.1", w.Host.Versions.Single(), "程式和功能 says the new version");
        // and back: their files go back with it
        var back = Installer.Run(new UpdateRequest { Mode = UpdateRequest.RollbackMode, App = w.App, State = w.State }, w.Host);
        Eq(UpdateResult.RolledBack, back.Kind, "back: " + back.Reason);
        foreach (var (p, sha) in yours) Eq(sha, UpdateSignature.Hash(Path.Combine(w.App, p)).Sha256, "back too: " + p);
        Eq("V1.0.0", w.Host.Versions.Last(), "程式和功能 says the version gone back to");
    }

    /// <summary>T952 (spec 5): a zip that leaves the folder, has a link, a file the list does not have, a file that differs, another
    /// version, no room: nothing installed, the program folder exactly as it was, nothing left beside it, the reason said.</summary>
    private static void T952UpdateBadZips()
    {
        var cases = new (string Why, Action<ZipArchive> Tamper, string? Version)[]
        {
            ("update.install.problem.path", a => Write683q(a, "Leaf Studio/../escape.txt", "out"), null),
            ("update.install.problem.link", a => { var e = a.CreateEntry("Leaf Studio/link"); e.ExternalAttributes = unchecked((int)0xA1FF0000); using var s = e.Open(); s.Write("x"u8); }, null),
            ("update.install.problem.manifest", a => Write683q(a, "Leaf Studio/extra.dll", "not listed"), null),
            ("update.install.problem.manifest", a => { a.GetEntry("Leaf Studio/lib/Shared.dll")!.Delete(); Write683q(a, "Leaf Studio/lib/Shared.dll", "changed"); }, null),
            ("update.install.problem.version", _ => { }, "V1.0.2"),
            ("update.install.problem.zip", _ => { }, "garbage"),
        };
        foreach (var (why, tamper, version) in cases)
        {
            var w = S683qNew();
            var before = S683qFiles(w.App);
            string zip = version == "garbage" ? Path.Combine(w.Root, "bad.zip") : S683qZip(w.Root, "V1.0.1", tamper);
            if (version == "garbage") File.WriteAllText(zip, "not a zip");
            var r = Installer.Run(S683qInstall(w.App, w.State, zip, version == "V1.0.2" ? "V1.0.2" : "V1.0.1", w.Key), w.Host);
            Eq((UpdateResult.Failed, why), (r.Kind, r.Reason), "refused: " + why);
            S683qSame(before, w.App, "unchanged (" + why + ")");
            False(Directory.Exists(AppFolder.Beside(w.App, AppFolder.NewSuffix)) || Directory.Exists(AppFolder.Previous(w.App)), "nothing beside it (" + why + ")");
            False(File.Exists(Path.Combine(w.Root, "escape.txt")), "nothing outside");
            Eq(0, w.Host.Checked.Count, "nothing to check");
        }
        var room = S683qNew();
        Eq("update.install.problem.space", PackageCheck.Extract(S683qZip(room.Root, "V1.0.1"), Path.Combine(room.Root, "x"), "V1.0.1", _ => 1000), "no room");
    }

    private static void Write683q(ZipArchive a, string name, string text)
    {
        using var s = a.CreateEntry(name).Open();
        s.Write(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>T953 (spec 3, 5, Q10 A): the file is checked again just before: a changed file, a wrong signature (also when dataChange is
    /// changed: it is signed), an older or the same version: nothing installed; a build folder (no install-kind.json) is never changed.</summary>
    private static void T953UpdateCheckedAgain()
    {
        var w = S683qNew();
        var before = S683qFiles(w.App);
        string zip = S683qZip(w.Root, "V1.0.1");
        var good = S683qInstall(w.App, w.State, zip, "V1.0.1", w.Key);
        Eq("update.install.problem.signature", Installer.Run(good with { DataChange = true }, w.Host).Reason, "dataChange is under the signature");
        Eq("update.install.problem.signature", Installer.Run(good with { PublicKey = new S683qKey().Public }, w.Host).Reason, "another key");
        File.AppendAllText(zip, "!");
        Eq("update.install.problem.package", Installer.Run(good, w.Host).Reason, "changed after it was downloaded");
        Eq("update.install.problem.older", Installer.Run(S683qInstall(w.App, w.State, S683qZip(w.Root, "V0.9.0"), "V0.9.0", w.Key), w.Host).Reason, "older");
        Eq("update.install.problem.older", Installer.Run(S683qInstall(w.App, w.State, S683qZip(w.Root, "V1.0.0"), "V1.0.0", w.Key), w.Host).Reason, "the same");
        S683qSame(before, w.App, "unchanged");
        string build = Path.Combine(w.Root, "bin");
        Directory.CreateDirectory(build);
        File.WriteAllText(Path.Combine(build, AppFolder.Exe), "a build");
        Eq("update.install.problem.notpackaged", Installer.Run(S683qInstall(build, w.State, S683qZip(w.Root, "V1.0.1"), "V1.0.1", w.Key), w.Host).Reason, "a build folder");
        Eq(1, Directory.GetFiles(build).Length, "not touched");
        Eq(0, w.Host.Checked.Count, "nothing checked");
        // the signed lines are v2: the version list of S6.83p and LeafUpdate sign the same
        Eq("leaf-update-v2", AutoUpdater.SignedHead, "v2");
        True(AutoUpdater.SignedBytes("V1", "https://a.test/f", 3, "00", false).SequenceEqual(UpdateSignature.Bytes("V1", "https://a.test/f", 3, "00", false)), "the same bytes");
    }

    /// <summary>T954 (Q4 A): while programs use the folder's files it waits, then names them and asks; 取消 changes nothing; 再試一次 goes on
    /// once they are gone. Leaf still there asks too. Nothing is ended by force (the host has no way to).</summary>
    private static void T954UpdateHolders()
    {
        var w = S683qNew();
        var before = S683qFiles(w.App);
        string zip = S683qZip(w.Root, "V1.0.1");
        for (int i = 0; i < 40; i++) w.Host.HolderAnswers.Enqueue(["llama-server (4242)"]);
        w.Host.Retries.Enqueue(false);
        var start = w.Host.Now;
        var r = Installer.Run(S683qInstall(w.App, w.State, zip, "V1.0.1", w.Key, restart: true), w.Host);
        Eq(UpdateResult.Cancelled, r.Kind, "取消");
        True(w.Host.Now - start >= Installer.FreeWait, "it waited 30 s first");
        True(w.Host.Asked.Single().Contains("llama-server (4242)", StringComparison.Ordinal), "named: " + w.Host.Asked.Single());
        S683qSame(before, w.App, "nothing changed");
        Eq(1, w.Host.Started.Count, "立即安裝: the same version opens again");

        var h = new S683qHost();
        for (int i = 0; i < 31; i++) h.HolderAnswers.Enqueue(["Editor (77)"]);
        h.Retries.Enqueue(true);
        Eq(UpdateResult.Installed, Installer.Run(S683qInstall(w.App, w.State, zip, "V1.0.1", w.Key), h).Kind, "再試一次 after they closed");

        var w2 = S683qNew();
        var h2 = new S683qHost { LeafEnds = false };
        h2.Retries.Enqueue(false);
        Eq(UpdateResult.Cancelled, Installer.Run(S683qInstall(w2.App, w2.State, S683qZip(w2.Root, "V1.0.1"), "V1.0.1", w2.Key) with { WaitPid = 1 }, h2).Kind, "Leaf still running: asked, 取消");
        True(h2.Asked.Single().Contains("Leaf Studio", StringComparison.Ordinal), "it says Leaf Studio");
    }

    /// <summary>T955 (spec 5): the second rename fails (a file of the new version held open): the old version is put back with the
    /// person's files; the first rename fails (a file of the program folder held): nothing changed.</summary>
    private static void T955UpdateHalfWay()
    {
        var w = S683qNew();
        File.WriteAllText(Path.Combine(w.App, "mine.txt"), "mine");
        var before = S683qFiles(w.App);
        FileStream? held = null;
        w.Host.OnStep = step =>
        {
            if (step == "moved-old") held = new FileStream(Path.Combine(AppFolder.Beside(w.App, AppFolder.NewSuffix), "Leaf Studio.dll"), FileMode.Open, FileAccess.Read, FileShare.None);
        };
        try
        {
            var r = Installer.Run(S683qInstall(w.App, w.State, S683qZip(w.Root, "V1.0.1"), "V1.0.1", w.Key), w.Host);
            Eq((UpdateResult.Failed, "update.install.problem.busy"), (r.Kind, r.Reason), "the second rename failed");
        }
        finally { held?.Dispose(); }
        S683qSame(before, w.App, "the old version back, the person's file with it");
        False(Directory.Exists(AppFolder.Previous(w.App)), "no previous left");

        var w2 = S683qNew();
        var before2 = S683qFiles(w2.App);
        using (new FileStream(Path.Combine(w2.App, "lib", "Shared.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var r2 = Installer.Run(S683qInstall(w2.App, w2.State, S683qZip(w2.Root, "V1.0.1"), "V1.0.1", w2.Key), w2.Host);
            Eq((UpdateResult.Failed, "update.install.problem.busy"), (r2.Kind, r2.Reason), "the first rename failed");
        }
        S683qSame(before2, w2.App, "nothing changed");
        False(Directory.Exists(AppFolder.Beside(w2.App, AppFolder.NewSuffix)), "the unpacked copy deleted");
    }

    /// <summary>T956 (Q9 A): the new version's check fails: the old one is put back (with the person's files) and it says why. A new
    /// version is watched: a start that neither stayed nor ended normally counts; two in a row and the next start goes back; a normal
    /// end or a start that stayed does not count; another version is not watched.</summary>
    private static void T956UpdateStartCheck()
    {
        var w = S683qNew();
        File.WriteAllText(Path.Combine(w.App, "mine.txt"), "mine");
        var before = S683qFiles(w.App);
        w.Host.Check = _ => false;
        var r = Installer.Run(S683qInstall(w.App, w.State, S683qZip(w.Root, "V1.0.1"), "V1.0.1", w.Key, restart: true), w.Host);
        Eq((UpdateResult.Failed, "update.install.problem.check"), (r.Kind, r.Reason), "the check failed");
        S683qSame(before, w.App, "the old version back, with the person's file");
        False(Directory.Exists(AppFolder.Beside(w.App, AppFolder.NewSuffix)), "the new one removed");
        Eq(null, UpdateHealth.Read(w.State), "nothing watched");
        Eq(Path.Combine(w.App, AppFolder.Exe), w.Host.Started.Single(), "the old version opens again");

        string s = w.State;
        UpdateHealth.Watch(s, "V1.0.1");
        Eq(UpdateHealth.Start.Watching, UpdateHealth.OnStart(s, "V1.0.1"), "first start");
        UpdateHealth.Ended(s, "V1.0.1");
        Eq(UpdateHealth.Start.Watching, UpdateHealth.OnStart(s, "V1.0.1"), "a normal end does not count");
        Eq(0, UpdateHealth.Read(s)!.Value.Crashes, "no crash");
        Eq(UpdateHealth.Start.Watching, UpdateHealth.OnStart(s, "V1.0.1"), "one start that did not stay");
        Eq(1, UpdateHealth.Read(s)!.Value.Crashes, "one");
        Eq(UpdateHealth.Start.GoBack, UpdateHealth.OnStart(s, "V1.0.1"), "two in a row: go back");
        UpdateHealth.Watch(s, "V1.0.1");
        UpdateHealth.OnStart(s, "V1.0.1");
        UpdateHealth.Healthy(s, "V1.0.1");
        Eq(null, UpdateHealth.Read(s), "it stayed 60 s: no longer watched");
        UpdateHealth.Watch(s, "V1.0.1");
        Eq(UpdateHealth.Start.Nothing, UpdateHealth.OnStart(s, "V1.0.0"), "another version: not watched");
        Eq(null, UpdateHealth.Read(s), "and forgotten");
        // Leaf's own side: a build folder never goes back (no install-kind.json)
        UpdateHealth.Watch(s, "V1.0.1");
        UpdateHealth.OnStart(s, "V1.0.1");
        UpdateHealth.OnStart(s, "V1.0.1");
        False(UpdateInstaller.BeforeWindow(s, AppContext.BaseDirectory, "V1.0.1"), "not packaged: nothing started");
        False(UpdateInstaller.BeforeWindow(s, w.App, "V1.0.1", watch: false), "快速編輯 or a self-test: not counted");
    }

    /// <summary>T957 (spec 6, U6 A): 回到上一版 swaps the two folders (the previous one now holds the newer version, so going back again
    /// returns to it); without a previous version it says so; the data folders do not change.</summary>
    private static void T957UpdateRollback()
    {
        var w = S683qNew();
        var data = S683qFiles(w.Data);
        Eq(UpdateResult.Installed, Installer.Run(S683qInstall(w.App, w.State, S683qZip(w.Root, "V1.0.1"), "V1.0.1", w.Key), w.Host).Kind, "installed");
        UpdateResult.Take(w.State);
        var h = new S683qHost();
        var back = Installer.Run(new UpdateRequest { Mode = UpdateRequest.RollbackMode, App = w.App, State = w.State, Restart = true, Auto = true }, h);
        Eq((UpdateResult.RolledBack, "V1.0.0", "V1.0.1", true), (back.Kind, back.Version, back.From, back.Auto), "back");
        Eq("V1.0.0", AppFolder.Version(w.App), "the previous version in place");
        Eq("V1.0.1", AppFolder.PreviousVersion(w.App), "the newer one beside it");
        False(new DirectoryInfo(w.App).Attributes.HasFlag(FileAttributes.Hidden), "the program folder not hidden");
        Eq(Path.Combine(w.App, AppFolder.Exe), h.Started.Single(), "opened again");
        Eq(0, h.Checked.Count, "a known version: no check");
        Eq(UpdateResult.RolledBack, Installer.Run(new UpdateRequest { Mode = UpdateRequest.RollbackMode, App = w.App, State = w.State }, new S683qHost()).Kind, "and again");
        Eq("V1.0.1", AppFolder.Version(w.App), "the newer one again");
        S683qSame(data, w.Data, "the data folders did not change");
        var none = S683qNew();
        Eq("update.install.problem.noprevious", Installer.Run(new UpdateRequest { Mode = UpdateRequest.RollbackMode, App = none.App, State = none.State, Restart = true, Auto = true }, none.Host).Reason, "no previous version");
        Eq(0, none.Host.Started.Count, "an automatic going back that failed does not start the version that did not start");
    }

    // ------------------------------------------------------------------ the shell's side

    private sealed record S683qShell(Window Window, ShellViewModel Vm, ShellView View, S683pClock Clock, S683pRelease Release, S683qWorld World, List<UpdateRequest> Launched)
    {
        public AutoUpdater Up => Vm.Updates!;
    }

    /// <summary>The shell with 自動更新 over the fake handler, its program folder a packaged fake one, LeafUpdate not run (recorded).</summary>
    private static S683qShell S683qOpen(S683qWorld? world = null, bool packaged = true, string? stem = null)
    {
        world ??= S683qNew();
        var release = new S683pRelease { Version = "V1.0.1", FileUrl = "https://leaf-updates.test/Leaf-Studio-V1.0.1-Portable.zip" };
        var clock = new S683pClock();
        var net = new S648Handler((u, _) => release.Answer(u));
        var launched = new List<UpdateRequest>();
        var s = Services(NotesEnv([], out _), NewDir("s683q-shell"));
        var (window, vm, view) = Open(new ShellServices
        {
            Records = s.Records, OpenInSystem = s.OpenInSystem, Notes = s.Notes, Camera = s.Camera, RestoreCameraTempRoot = s.RestoreCameraTempRoot, Settings = s.Settings,
            LocateAlgo = s.LocateAlgo, AlgoSessionBase = s.AlgoSessionBase, AlgoStartDelay = null, HandwritingUserData = s.HandwritingUserData, CreateNotes = s.CreateNotes,
            EngineStatus = s.EngineStatus, TempRoot = NewDir("s683q-temp"), StemData = stem, WorkbenchEngine = () => null,          // V1.0.1: a 工作台 when asked
            UpdateData = world.State, UpdateWeb = () => new WebAccess(net), UpdateClock = () => clock.Now, UpdateKey = release.Public, UpdateStartDelay = null,
            UpdateApp = packaged ? world.App : Path.Combine(world.Root, "no-such-build"),
            UpdateLaunch = r => { launched.Add(r); return true; }, UpdateHealthyAfter = TimeSpan.FromMilliseconds(200),
        });
        return new(window, vm, view, clock, release, world, launched);
    }

    private static void S683qFound(S683qShell w)
    {
        w.Up.SetUrl(S683pList);
        Eq("update.found", S683pDo(w.Up.Check()).Key, "found and downloaded");
    }

    private static Control S683qSettings(S683qShell w)
    {
        w.Vm.Navigate(ShellViewModel.SettingsKey);
        Pump(() => w.View.GetVisualDescendants().Any(c => c.Name == UN.Card), 5);
        return w.View.GetVisualDescendants().OfType<Control>().First(c => c.Name == UN.Card);
    }

    /// <summary>T958 (Q6 A): 立即安裝 can be pressed as soon as a checked download is there (inside the delay); it asks first (取消: nothing);
    /// 確定 closes the window the usual way and LeafUpdate gets the install request (start again); a closing that is turned down
    /// installs nothing; a version that changes the data says so (Q10 A); not packaged: grey, with the reason.</summary>
    private static void T958UpdateInstallNow()
    {
        var w = S683qOpen();
        bool closed = false;
        try
        {
            var card = S683qSettings(w);
            var install = Named<Button>(card, UN.Install);
            False(install.IsEnabled, "nothing downloaded: grey");
            S683qFound(w);
            Pump(() => install.IsEnabled, 5);
            True(w.Up.InstallOn > w.Clock.Now, "inside the delay, and it can be pressed");
            var ask = card.GetVisualDescendants().OfType<Border>().First(b => b.Name == UN.Ask);
            Click(install);
            Pump(() => ask.IsVisible, 5);
            Eq("Leaf 會關閉，裝好 V1.0.1 後自動重新開啟。沒存的東西會先問你。", S683pText(card, UN.AskText), "it asks first");
            Click(Named<Button>(card, UN.AskCancel));
            Pump(() => !ask.IsVisible, 5);
            Eq(0, w.Launched.Count, "取消: nothing");
            // a closing turned down (as when something is not saved and the person stays): nothing is installed
            EventHandler<WindowClosingEventArgs> stay = (_, e) => e.Cancel = true;
            w.Window.Closing += stay;
            Click(install);
            Click(Named<Button>(card, UN.AskOk));
            Pump(() => w.Vm.LeaveWith is null, 5);
            True(w.Window.IsVisible, "it stayed");
            w.Window.Closing -= stay;
            Eq(0, w.Launched.Count, "turned down: nothing");
            Click(install);
            Click(Named<Button>(card, UN.AskOk));
            Pump(() => !w.Window.IsVisible, 5);
            closed = true;
            var r = w.Launched.Single();
            Eq((UpdateRequest.InstallMode, "V1.0.1", true, w.World.App), (r.Mode, r.Version, r.Restart, r.App), "the install request, to start again");
            Eq(w.Up.Found!.Downloaded, r.Package, "the checked download");
            Eq(Environment.ProcessId, r.WaitPid, "it waits for this Leaf");
            Eq("正在更新 Leaf Studio，請稍候…", r.Texts["working"], "the texts in Leaf's language");
            True(UpdateSignature.Verify(r.PublicKey, r.Signature, r.Version!, r.File!, r.Size, r.Sha256!, r.DataChange), "LeafUpdate can check the signature again");
        }
        finally
        {
            if (closed) { w.Vm.Dispose(); Pump(() => true); }
            else Close(w.Window, w.Vm);
        }

        var d = S683qOpen();
        try
        {
            d.Release.DataChange = true;
            S683qFound(d);
            var card = S683qSettings(d);
            Click(Named<Button>(card, UN.Install));
            True(S683pText(card, UN.AskText).Contains("注意：V1.0.1 會改變資料的存法", StringComparison.Ordinal), "a data change is said (Q10 A)");
        }
        finally { Close(d.Window, d.Vm); }

        var b = S683qOpen(packaged: false);
        try
        {
            S683qFound(b);
            var card = S683qSettings(b);
            False(Named<Button>(card, UN.Install).IsEnabled, "not packaged: grey");
            True(S683pText(card, UN.Why).StartsWith("這不是打包好的 Leaf Studio", StringComparison.Ordinal), "with the reason");
            False(Named<Button>(card, UN.Back).IsVisible, "no 回到上一版");
        }
        finally { Close(b.Window, b.Vm); }
    }

    /// <summary>T959 (U5 A, Q7 A, Q8 A): the card comes only when the day has come; 再延後 puts it off a day; 關閉後安裝 installs when the
    /// window is next closed (not to start again) and is kept; never closes Leaf by itself; a skipped version is not offered.</summary>
    private static void T959UpdateWhenDue()
    {
        var w = S683qOpen();
        bool closed = false;
        try
        {
            S683qFound(w);
            w.View.ShowUpdateDue();
            Pump(() => true);
            Border? Due() => w.View.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == UN.Due && b.IsVisible);
            Eq(null, Due(), "inside the delay: no card");
            w.Clock.Now = w.Up.InstallOn!.Value.AddMinutes(1);
            w.View.ShowUpdateDue();
            Pump(() => Due() is not null, 5);
            Eq("新版本 V1.0.1 可以安裝了。", Named<TextBlock>(Due()!, UN.DueText).Text, "the card");
            Click(Named<Button>(Due()!, UN.DueLater));
            Pump(() => Due() is null, 5);
            w.Clock.Now = w.Clock.Now.AddHours(23);
            w.View.ShowUpdateDue();
            Pump(() => true);
            Eq(null, Due(), "再延後: not again the same day");
            w.Clock.Now = w.Clock.Now.AddHours(2);
            w.View.ShowUpdateDue();
            Pump(() => Due() is not null, 5);
            Click(Named<Button>(Due()!, UN.DueOnClose));
            Pump(() => Due() is null && w.Up.InstallOnClose, 5);
            True(w.Window.IsVisible, "Leaf stays open");
            Eq(0, w.Launched.Count, "nothing yet");
            True(new AutoUpdater(w.World.State, AppInfo.ProductVersion, () => new WebAccess(new S648Handler((_, _) => new(System.Net.HttpStatusCode.NotFound))), () => w.Clock.Now, w.Release.Public).InstallOnClose, "kept");
            w.Window.Close();
            Pump(() => !w.Window.IsVisible, 5);
            closed = true;
            var r = w.Launched.Single();
            Eq((UpdateRequest.InstallMode, false), (r.Mode, r.Restart), "installed at closing, not started again");
        }
        finally
        {
            if (closed) { w.Vm.Dispose(); Pump(() => true); }
            else Close(w.Window, w.Vm);
        }

        var s = S683qOpen();
        try
        {
            S683qFound(s);
            s.Up.Skip("V1.0.1");
            s.Clock.Now = s.Up.InstallOn!.Value.AddDays(1);
            False(s.Up.AskInstall, "a version gone back from is not offered");
            True(Named<Button>(S683qSettings(s), UN.Install).IsEnabled, "立即安裝 still works");
        }
        finally { Close(s.Window, s.Vm); }
    }

    /// <summary>T960 (spec 5, 6): what LeafUpdate did is said once at the next start; going back marks that version skipped and stops
    /// 關閉後安裝; 回到上一版 is offered with the previous version, asks first (a data change is said) and sends the request.</summary>
    private static void T960UpdateResultsAndBack()
    {
        var world = S683qNew();
        Eq(UpdateResult.Installed, Installer.Run(S683qInstall(world.App, world.State, S683qZip(world.Root, "V1.0.1"), "V1.0.1", world.Key), world.Host).Kind, "installed");
        UpdateHealth.Watch(world.State, AppInfo.ProductVersion);
        Eq(UpdateHealth.Start.Watching, UpdateHealth.OnStart(world.State, AppInfo.ProductVersion), "watched at this start");
        var w = S683qOpen(world);
        bool closed = false;
        try
        {
            Pump(() => UpdateHealth.Read(world.State) is null, 5);          // the window stayed (here 0.2 s): it works
            Eq("已更新到 V1.0.1。", w.Vm.UpdateMessage, "said at the start");
            Pump(() => w.View.ToastText == "已更新到 V1.0.1。", 5);
            Eq(null, UpdateResult.Take(world.State), "once");
            w.Up.MarkDataChange(AppInfo.ProductVersion);
            var card = S683qSettings(w);
            var back = Named<Button>(card, UN.Back);
            True(back.IsVisible && back.IsEnabled, "回到上一版 offered");
            Eq("回到上一版（V1.0.0）", back.Content as string, "with its version");
            Click(back);
            True(S683pText(card, UN.AskText).StartsWith("Leaf 會關閉，換回 V1.0.0 後重新開啟。你的資料不會跟著退回。", StringComparison.Ordinal), "asks first");
            True(S683pText(card, UN.AskText).Contains("改過資料的存法", StringComparison.Ordinal), "a data change is said");
            Click(Named<Button>(card, UN.AskOk));
            Pump(() => !w.Window.IsVisible, 5);
            closed = true;
            var r = w.Launched.Single();
            Eq((UpdateRequest.RollbackMode, true, false), (r.Mode, r.Restart, r.Auto), "the request to go back");
        }
        finally
        {
            if (closed) { w.Vm.Dispose(); Pump(() => true); }
            else Close(w.Window, w.Vm);
        }

        new UpdateResult(UpdateResult.RolledBack, "V1.0.0", "V1.0.1", null, true).Write(world.State);
        var a = S683qOpen(world);
        try
        {
            a.Up.SetInstallOnClose(true);
            Eq("V1.0.1 開不起來，已經回到 V1.0.0。", a.Vm.UpdateMessage, "the automatic going back is said");
            Eq("V1.0.1", a.Up.Skipped, "that version skipped");
        }
        finally { Close(a.Window, a.Vm); }
        new UpdateResult(UpdateResult.Failed, "V1.0.0", "V1.0.1", "update.install.problem.space", false).Write(world.State);
        var f = S683qOpen(world);
        try
        {
            True(f.Vm.UpdateMessage?.EndsWith("磁碟空間不夠。", StringComparison.Ordinal) == true, "a failure with its reason: " + f.Vm.UpdateMessage);
            False(f.Up.InstallOnClose, "not tried again at every closing");
        }
        finally { Close(f.Window, f.Vm); }
    }

    /// <summary>T961 (Q3 A, Q9 A): the real LeafUpdate.exe (beside the tests) with a request: the new version's check fails (its
    /// Leaf Studio.exe is a copy of LeafUpdate, which does not know --update-check), so the old version is put back and result.json
    /// says why; the request file is gone; a bad request does nothing. Its own window shows for a few seconds; no Leaf is started.</summary>
    private static void T961UpdateRealProcess()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "LeafUpdate.exe");
        True(File.Exists(exe) && File.Exists(Path.Combine(AppContext.BaseDirectory, "LeafUpdate.dll")), "LeafUpdate.exe is beside Leaf");
        var w = S683qNew();
        string staged = Path.Combine(w.Root, "staged-real", "Leaf Studio");
        S683qMakeApp(staged, "V1.0.1");
        File.Copy(exe, Path.Combine(staged, AppFolder.Exe), overwrite: true);
        foreach (string n in new[] { "LeafUpdate.dll", "LeafUpdate.runtimeconfig.json" }) File.Copy(Path.Combine(AppContext.BaseDirectory, n), Path.Combine(staged, n));
        S683qManifest(staged);
        string zip = Path.Combine(w.Root, "real.zip");
        ZipFile.CreateFromDirectory(staged, zip, CompressionLevel.Fastest, includeBaseDirectory: true);
        var before = S683qFiles(w.App);
        string run = Path.Combine(w.Root, "run");
        Directory.CreateDirectory(run);
        foreach (string n in new[] { "LeafUpdate.exe", "LeafUpdate.dll", "LeafUpdate.runtimeconfig.json" }) File.Copy(Path.Combine(AppContext.BaseDirectory, n), Path.Combine(run, n));
        string request = Path.Combine(run, "request.json");
        File.WriteAllText(request, S683qInstall(w.App, w.State, zip, "V1.0.1", w.Key).ToJson());
        int code = S683qRun(Path.Combine(run, "LeafUpdate.exe"), "--request", request);
        Eq(1, code, "it did not install");
        var said = UpdateResult.Take(w.State);
        Eq((UpdateResult.Failed, "update.install.problem.check"), (said?.Kind, said?.Reason), "the check failed and it says so");
        S683qSame(before, w.App, "the old version back");
        False(Directory.Exists(AppFolder.Beside(w.App, AppFolder.NewSuffix)), "nothing left");
        False(File.Exists(request), "the request is gone");
        File.WriteAllText(request, "{}");
        Eq(2, S683qRun(Path.Combine(run, "LeafUpdate.exe"), "--request", request), "a bad request: nothing");
        Eq(2, S683qRun(Path.Combine(run, "LeafUpdate.exe")), "no request: nothing");
        S683qSame(before, w.App, "still the same");
    }

    private static int S683qRun(string exe, params string[] args)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        if (!p.WaitForExit(120_000))
        {
            p.Kill(entireProcessTree: true);
            throw new TimeoutException("LeafUpdate did not end");
        }
        return p.ExitCode;
    }

    /// <summary>T962 (Q1 A, Q2 A, Q12 A): the packaging: make_dist writes version.json and install-kind.json and needs LeafUpdate; the
    /// installer script is for this user only, in %LOCALAPPDATA%\Programs, with LeafUpdate's AppId, writes the kind "setup" and removes
    /// only the program folders when uninstalled; the version list tool signs nothing itself.</summary>
    private static void T962UpdatePackaging()
    {
        string dist = File.ReadAllText(Path.Combine(_repo, "tools", "make_dist.py"));
        True(dist.Contains("write_update_files(stage)", StringComparison.Ordinal) && dist.Contains("'LeafUpdate.exe'", StringComparison.Ordinal), "make_dist: version.json, install-kind.json, LeafUpdate");
        string iss = File.ReadAllText(Path.Combine(_repo, "tools", "installer", "LeafStudio.iss"));
        True(iss.Contains("PrivilegesRequired=lowest", StringComparison.Ordinal), "no administrator (Q1 A)");
        True(iss.Contains(@"DefaultDirName={localappdata}\Programs\Leaf Studio", StringComparison.Ordinal), "%LOCALAPPDATA%\\Programs\\Leaf Studio");
        True(iss.Contains("AppId={" + AppFolder.SetupAppId, StringComparison.Ordinal), "the AppId LeafUpdate uses");
        True(iss.Contains("{\"kind\": \"setup\"}", StringComparison.Ordinal), "the kind");
        var removed = iss.Split('\n').Where(l => l.StartsWith("Type: filesandordirs", StringComparison.Ordinal)).ToList();
        True(removed.Count == 2 && removed.All(l => l.Contains("Name: \"{app}", StringComparison.Ordinal)), "uninstalling removes only the program folders: " + string.Join(" | ", removed));
        False(iss.Contains("{userappdata}", StringComparison.Ordinal) || iss.Contains("{localappdata}\\Leaf Studio", StringComparison.Ordinal), "never the data folders");
        string list = File.ReadAllText(Path.Combine(_repo, "tools", "make_update_list.py"));
        True(list.Contains("HEAD = 'leaf-update-v2'", StringComparison.Ordinal) && !list.Contains("SignData", StringComparison.Ordinal), "the list tool: the same lines, no signing");
        // Leaf Studio.exe --update-check (Q9 A): the build of this run loads all its libraries, no window, no data folder
        string leaf = Path.Combine(_repo, "app", "Shell.Desktop", "bin", "Release", "net10.0", AppFolder.Exe);
        True(File.Exists(leaf), "Leaf Studio.exe built: " + leaf);
        string answer = Path.Combine(NewDir("s683q-check"), "check.json");
        Eq(0, S683qRun(leaf, "--update-check", answer), "the check passes");
        Eq(true, JsonNode.Parse(File.ReadAllText(answer))?["ok"]?.GetValue<bool>(), "ok");
        string csproj = File.ReadAllText(Path.Combine(_repo, "app", "LeafUpdate", "LeafUpdate.csproj"));
        False(csproj.Contains("PackageReference", StringComparison.Ordinal) || csproj.Contains("ProjectReference", StringComparison.Ordinal), "LeafUpdate needs nothing else");
    }
}
