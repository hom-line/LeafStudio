using System.Diagnostics;
using System.Text;
using LeafStem.Core.Models;
using LeafStem.Core.Security;
using LeafStem.Engine.Binary;
using LeafStem.Engine.CodeIntel;
using LeafStem.Engine.History;
using LeafStem.Engine.Lsp;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Python;
using LeafStem.Engine.Sandbox;
using LeafStem.Engine.Terminal;
using LeafStem.Engine.Testing;
using LeafStem.Orchestrator.Workspace;

namespace LeafStem.Tests;

/// <summary>ST11-ST13: what the review of 2026-12-20 found (_handoff\S6_60_CODEX_REVIEW_zh_TW.md).</summary>
internal static class ReviewTests
{
    private static async Task<bool> Until(Func<bool> done, double seconds = 15)
    {
        for (var watch = Stopwatch.StartNew(); watch.Elapsed.TotalSeconds < seconds; await Task.Delay(50))
            if (done()) return true;
        return done();
    }

    // ---- ST11: history, saving, workspaces

    public static async Task Files()
    {
        using var temp = new TempFolder();
        await DamagedHistory(temp);
        await Pruning(temp);
        await FolderBecomesLink(temp);
        Case(temp);
        Workspaces(temp);
    }

    private static async Task DamagedHistory(TempFolder temp)
    {
        string work = temp.Folder("h", "work"), file = Path.Combine(work, "a.txt"), victim = Path.Combine(temp.Root, "victim.snap");
        await File.WriteAllTextAsync(file, "now");
        await File.WriteAllTextAsync(victim, "not a snapshot");
        var history = new LocalHistoryService(temp.Folder("h", "history"), 2);
        var one = history.RecordSnapshot(file, "one"u8.ToArray(), "x");
        var two = history.RecordSnapshot(file, "two"u8.ToArray(), "x");
        string bucket = history.GetBucketDirectory(file), list = Path.Combine(bucket, "manifest.json"), good = await File.ReadAllTextAsync(list);

        // a name in the list that leads out of the folder: nothing there is deleted, the list is made again and the damaged one kept
        await File.WriteAllTextAsync(list, good.Replace(one.SnapshotId, victim[..^5].Replace("\\", "\\\\")));
        Assert.Equal(2, history.GetSnapshots(file).Count);
        history.RecordSnapshot(file, "three"u8.ToArray(), "x");
        Assert.Equal("not a snapshot", await File.ReadAllTextAsync(victim));
        Assert.Single(Directory.GetFiles(bucket, "manifest.damaged-*.json"));
        Assert.Equal<string>(["three", "two"], history.GetSnapshots(file).Select(history.ReadSnapshotContent));
        Assert.False(File.Exists(one.SnapshotFilePath));

        // cut off, without entries, or gone: the snapshots are still there
        foreach (string? text in (string?[])[good[..(good.Length / 2)], "{\"SourceFilePath\":\"x\",\"Entries\":null}", null])
        {
            if (text is null) File.Delete(list);
            else await File.WriteAllTextAsync(list, text);
            Assert.Equal<string>(["three", "two"], history.GetSnapshots(file).Select(history.ReadSnapshotContent));
        }

        // changed or cut off: not given back, and the file stays
        history.Prune(file);
        var service = new HumanWorkspaceFileService(null, history);
        string? stamp = (await HumanWorkspaceFileService.OpenFileAsync(work, file)).Stamp;
        stamp = await service.SaveFileAsync(work, file, "later", stamp);
        var kept = history.GetSnapshots(file)[0];
        Assert.Equal("now", history.ReadSnapshotContent(kept));
        foreach (string text in (string[])["no", "noo", ""])
        {
            await File.WriteAllTextAsync(kept.SnapshotFilePath, text);
            await Assert.ThrowsAsync<InvalidDataException>(() => service.RestoreSnapshotAsync(work, file, kept.SnapshotId, true, stamp));
        }
        var binary = history.RecordSnapshot(file, [0xA4, 0xA4, 0x00], "x");
        await Assert.ThrowsAsync<InvalidDataException>(() => service.RestoreSnapshotAsync(work, file, binary.SnapshotId, true, stamp));
        await Assert.ThrowsAsync<FileNotFoundException>(() => service.RestoreSnapshotAsync(work, file, @"..\" + Path.GetFileName(bucket) + @"\" + binary.SnapshotId, true, stamp));
        Assert.Equal("later", await File.ReadAllTextAsync(file));
    }

    private static async Task Pruning(TempFolder temp)
    {
        string work = temp.Folder("p", "work"), file = Path.Combine(work, "a.txt");
        await File.WriteAllTextAsync(file, "now");
        var history = new LocalHistoryService(temp.Folder("p", "history"), 2);
        string[] old = [history.RecordSnapshot(file, "one"u8.ToArray(), "x").SnapshotId, history.RecordSnapshot(file, "two"u8.ToArray(), "x").SnapshotId];
        var service = new HumanWorkspaceFileService(null, history) { BeforeReplace = () => throw new InvalidDataException("no") };
        string? stamp = (await HumanWorkspaceFileService.OpenFileAsync(work, file)).Stamp;
        for (int i = 0; i < 5; i++) await Assert.ThrowsAsync<InvalidDataException>(() => service.SaveFileAsync(work, file, "new", stamp));
        var ids = history.GetSnapshots(file).Select(s => s.SnapshotId).ToList();
        Assert.True(ids.Count == 3 && old.All(ids.Contains), "failed saves cost history: " + ids.Count);
        service.BeforeReplace = null;
        await service.SaveFileAsync(work, file, "new", stamp);
        Assert.Equal<string>(["now", "two"], history.GetSnapshots(file).Select(history.ReadSnapshotContent));
    }

    private static async Task FolderBecomesLink(TempFolder temp)
    {
        string work = temp.Folder("l", "work"), sub = temp.Folder("l", "work", "sub"), outside = temp.Folder("l", "outside"), first = Path.Combine(work, "a.txt");
        var service = new HumanWorkspaceFileService(null, new LocalHistoryService(temp.Folder("l", "history")));
        using var go = new ManualResetEventSlim();
        using var there = new ManualResetEventSlim();
        service.BeforeReplace = () =>
        {
            service.BeforeReplace = null;
            there.Set();
            go.Wait(20000);
        };
        var one = Task.Run(() => service.SaveFileAsync(work, first, "a", null));
        Assert.True(there.Wait(10000), "the first save did not start");
        var two = service.SaveFileAsync(work, Path.Combine(sub, "new.txt"), "b", null);          // waits for the first
        Directory.Delete(sub);
        await ProcessTests.Link(sub, outside);
        go.Set();
        await one;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => two);
        Assert.Empty(Directory.GetFileSystemEntries(outside));

        // while it is written its folder cannot be moved away, nor the one above it
        string deep = temp.Folder("l", "work", "deep", "er"), refused = "";
        service.BeforeReplace = () =>
        {
            foreach (string folder in (string[])[deep, Path.GetDirectoryName(deep)!])
            {
                try { Directory.Move(folder, folder + "2"); }
                catch (IOException) { refused += "x"; }
                catch (UnauthorizedAccessException) { refused += "x"; }
            }
        };
        await service.SaveFileAsync(work, Path.Combine(deep, "new.txt"), "c", null);
        Assert.Equal("xx", refused);
        Assert.Equal("c", await File.ReadAllTextAsync(Path.Combine(deep, "new.txt")));
    }

    private static void Case(TempFolder temp)
    {
        Assert.True(StemFiles.InsideReal(@"C:\Work\a", @"C:\Work") && StemFiles.InsideReal(@"C:\a", @"C:\") && StemFiles.InsideReal(@"C:\Work", @"C:\Work\"));
        Assert.False(StemFiles.InsideReal(@"C:\work\a", @"C:\Work") || StemFiles.InsideReal(@"C:\Work2", @"C:\Work"));
        string folder = temp.Folder("case", "Work");
        Assert.True(StemFiles.ReallyInside(Path.Combine(temp.Root, "CASE", "wORK", "new.txt"), folder), "another way to write the same folder");

        // Windows can make a folder tell case apart only with a feature of its own; without it there is nothing more to test
        string both = temp.Folder("both");
        using var set = StemProcess.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "fsutil.exe"), $"file setCaseSensitiveInfo \"{both}\" enable") { RedirectStandardOutput = true, RedirectStandardError = true });
        set.Process.WaitForExit(10000);
        string big = Directory.CreateDirectory(Path.Combine(both, "Work")).FullName, small = Directory.CreateDirectory(Path.Combine(both, "work")).FullName;
        if (Directory.GetDirectories(both).Length != 2)
        {
            Console.WriteLine("     no folders that tell case apart here: only the rule was tested");
            return;
        }
        Assert.Throws<UnauthorizedAccessException>(() => { HumanWorkspaceFileService.AssertInsideWorkspaceRoot(big, Path.Combine(small, "a.txt")); });
        File.WriteAllText(Path.Combine(both, "a.txt"), "small");
        File.WriteAllText(Path.Combine(both, "A.txt"), "big");
        var history = new LocalHistoryService(temp.Folder("both-history"));
        history.RecordSnapshot(Path.Combine(both, "a.txt"), "x"u8.ToArray(), "x");
        Assert.Throws<InvalidDataException>(() => { history.RecordSnapshot(Path.Combine(both, "A.txt"), "y"u8.ToArray(), "x"); });
    }

    private static void Workspaces(TempFolder temp)
    {
        string root = temp.Folder("w", "workspaces"), index = Path.Combine(root, "workspaces.json"), outside = Path.Combine(temp.Root, "w", "evil");
        string Item(string id, int year) => $$"""{"Id":"{{id.Replace("\\", "\\\\")}}","Name":"n","Description":"","AccentHexLight":"#639922","AccentHexDark":"#84BD3F","CreatedAtUtc":"2026-01-01T00:00:00+00:00","LastOpenedAtUtc":"{{year}}-01-01T00:00:00+00:00"}""";
        File.WriteAllText(index, "[" + string.Join(",", Item(outside, 2029), Item(@"..\evil", 2028), Item("CON", 2027), Item("ws-1", 2026), Item("default", 2025), "null") + "]");
        var manager = new WorkspaceManagerService(root);
        Assert.Equal<string>(["ws-1", "default"], manager.Workspaces.Select(w => w.Id));
        Assert.Equal("ws-1", manager.ActiveWorkspace.Id);
        Assert.False(Directory.Exists(outside));
        Assert.Contains("evil", File.ReadAllText(Assert.Single(Directory.GetFiles(root, "workspaces.damaged-*.json"))));
        Assert.Throws<ArgumentException>(() => { manager.GetWorkspaceDirectory(@"..\evil"); });

        File.WriteAllText(index, "[{\"Id\":");
        Assert.Equal("default", new WorkspaceManagerService(root).ActiveWorkspace.Id);
        Assert.Equal(2, Directory.GetFiles(root, "workspaces.damaged-*.json").Length);
    }

    // ---- ST12: programs

    public static async Task Programs()
    {
        using var temp = new TempFolder();
        string work = temp.Folder("work");
        await StopWhileStarting(work);
        NotEndedYet(work);

        using (var runner = new LocalProcessRunnerService())
        {
            var run = await runner.RunCommandAsync(work, "ping -n 120 127.0.0.1", timeLimit: TimeSpan.FromSeconds(2)).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(run is { TimedOut: true, WasCancelled: false, ExitCode: -1 } && run.Elapsed.TotalSeconds < 25, "the time limit");
            Assert.False((await runner.RunCommandAsync(work, "echo a")).TimedOut);
        }
        Assert.Empty(StemProcess.Running);

        string python = LocalProcessRunnerService.AutoDiscoverPythonDirectories().Select(d => Path.Combine(d, "python.exe")).FirstOrDefault(File.Exists)
            ?? throw new Xunit.NotRunException("no Python: the test runner, language server and kernel were not tested");
        await TestRunnerLimits(temp);
        await ServerThatGoesSilent(temp, python);
        await Kernel(temp);
    }

    private static async Task StopWhileStarting(string work)
    {
        foreach (bool off in (bool[])[false, true])
        {
            int id = 0;
            Task? stopping = null;
            bool early = false;
            try
            {
                StemProcess.BeforeJob = p =>
                {
                    id = p.Id;
                    stopping = Task.Run(() =>
                    {
                        if (off) StemProcess.Allowed = false;
                        else Assert.Equal(1, StemProcess.StopWorkspace(work));
                    });
                    early = stopping.Wait(500);
                };
                Assert.Equal(off ? "off" : "stopped", Assert.Throws<StemProcessException>(() => { StemProcess.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { WorkingDirectory = work }); }).Code);
            }
            finally { StemProcess.BeforeJob = null; }
            Assert.False(early, "stopping returned while a program was still being started");
            await stopping!.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(await Until(() => !Runs(id), 5));
            Assert.Empty(StemProcess.Running);
            StemProcess.Allowed = true;
        }
    }

    private static bool Runs(int id)
    {
        try
        {
            using var p = Process.GetProcessById(id);
            return !p.HasExited;
        }
        catch (ArgumentException) { return false; }
    }

    private static void NotEndedYet(string work)
    {
        using var held = StemProcess.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { WorkingDirectory = work });
        try
        {
            StemProcess.Stuck = p => ReferenceEquals(p, held);
            Assert.False(held.End());
            Assert.Same(held, Assert.Single(StemProcess.Running));
        }
        finally { StemProcess.Stuck = null; }
        Assert.Equal(1, StemProcess.StopAll());
        Assert.True(held.End());
        Assert.Empty(StemProcess.Running);
    }

    private static async Task TestRunnerLimits(TempFolder temp)
    {
        string root = temp.Folder("tests");
        async Task<DiscoveredTestCase> Only(string body, LocalTestRunnerService runner)
        {
            await File.WriteAllTextAsync(Path.Combine(root, "test_one.py"), "import time\nimport unittest\n\nclass TestOne(unittest.TestCase):\n    def test_it(self):\n        " + body + "\n");
            return Assert.Single(await runner.RunAsync(new LocalTestDiscoveryService().DiscoverWorkspace(root)).WaitAsync(TimeSpan.FromSeconds(60)));
        }
        using (var slow = new LocalTestRunnerService { TimeLimit = TimeSpan.FromSeconds(4) })
        {
            var t = await Only("time.sleep(100)", slow);
            Assert.True(t.Status == TestRunStatus.Failed && t.ErrorMessage.Contains("時間上限", StringComparison.Ordinal), t.Status + " " + t.ErrorMessage);
        }
        using (var loud = new LocalTestRunnerService { MaxOutput = 50_000 })
        {
            var t = await Only("[print('x' * 100, flush=True) for _ in range(10_000_000)]", loud);
            Assert.True(t.Status == TestRunStatus.Failed && t.ErrorMessage.Contains("輸出太多", StringComparison.Ordinal), t.Status + " " + t.ErrorMessage);
        }
        Assert.Empty(StemProcess.Running);
    }

    private static async Task ServerThatGoesSilent(TempFolder temp, string python)
    {
        string folder = temp.Folder("lsp"), server = Path.Combine(folder, "server.py"), document = Path.Combine(folder, "a.py");
        // answers "initialize", takes "initialized", says a lot without a line end, then closes its output and stays
        await File.WriteAllTextAsync(server, """
            import json, os, sys, time
            def read():
                n = 0
                while True:
                    line = sys.stdin.buffer.readline().strip()
                    if not line: break
                    if line.lower().startswith(b'content-length:'): n = int(line.split(b':')[1])
                return json.loads(sys.stdin.buffer.read(n))
            ask = read()
            body = json.dumps({'jsonrpc': '2.0', 'id': ask['id'], 'result': {'capabilities': {}}}).encode()
            sys.stdout.buffer.write(b'Content-Length: %d\r\n\r\n' % len(body) + body)
            sys.stdout.buffer.flush()
            read()
            for _ in range(64): sys.stderr.write('x' * 65536)
            sys.stderr.flush()
            os.close(1)
            time.sleep(100)
            """);
        await File.WriteAllTextAsync(document, "a = 1\n");
        var overrides = new LspServerOverrideStore(Path.Combine(folder, "servers.json"));
        overrides.SetOverride("python", python, [server]);
        await using var manager = new LocalLspClientManager(overrides);
        await manager.EnsureStartedAsync(document, folder, null);
        Assert.True(await Until(() => StemProcess.Running.Count == 0 && manager.ActiveSessionCount == 0), "the server runs on and nobody knows of it");
    }

    private static async Task Kernel(TempFolder temp)
    {
        await using var kernel = new PersistentPythonKernelService(temp.Folder("plots")) { HandshakeLimit = TimeSpan.FromMilliseconds(1) };
        Assert.Equal("start-failed", (await Assert.ThrowsAsync<StemProcessException>(() => kernel.EnsureStartedAsync(null, temp.Root))).Code);
        Assert.Empty(StemProcess.Running);
        Assert.Equal(PythonKernelState.Error, kernel.State);
        kernel.HandshakeLimit = TimeSpan.FromSeconds(20);

        // the reader of the old program does not disturb the new one
        for (int i = 0; i < 5; i++)
        {
            await kernel.RestartKernelAsync(null, temp.Root);
            var two = await kernel.ExecuteCodeAsync("1 + 1");
            Assert.True(two is { Succeeded: true, ExecuteResultText: "2" }, two.Stderr);
        }
        Assert.Single(StemProcess.Running);

        // pictures are limited in number and size
        var many = await kernel.ExecuteCodeAsync("""
            import json, sys
            for i in range(300):
                sys.__stdout__.write('__LEAF_KERNEL_JSON__:' + json.dumps({'type': 'plot', 'id': '', 'filePath': 'p', 'pngBase64': 'x' * (1 << 20)}) + '\n')
            sys.__stdout__.flush()
            """);
        Assert.True(many.Succeeded, many.Stderr);
        Assert.True(many.Plots.Count == 200 && many.Plots.Sum(p => (long)p.PngBase64.Length) <= 64 << 20, $"{many.Plots.Count} pictures");
    }

    // ---- ST13: formatter, Conda, sandbox, GGUF

    public static async Task Services()
    {
        using var temp = new TempFolder();
        string work = temp.Folder("work"), elsewhere = temp.Folder("else where"), ping = Path.Combine(Environment.SystemDirectory, "PING.EXE");
        string venv = temp.Folder("work", ".venv"), inVenv = Path.Combine(temp.Folder("work", ".venv", "Scripts"), "black.exe");
        File.Copy(ping, Path.Combine(work, "ruff.exe"));
        File.Copy(ping, inVenv);
        Assert.Null(CodeFormatterService.FindToolExecutable("ruff", work, null, work));
        File.Copy(ping, Path.Combine(elsewhere, "ruff.exe"));
        Assert.Equal(Path.Combine(elsewhere, "ruff.exe"), CodeFormatterService.FindToolExecutable("ruff", work + ";" + elsewhere, null, work), ignoreCase: true);
        Assert.Null(CodeFormatterService.FindToolExecutable("black", Path.GetDirectoryName(inVenv), null, work));
        var chosen = new PythonEnvironmentInfo(Id: "x", DisplayName: "x", EnvName: "x", PythonExecutablePath: Path.Combine(venv, "Scripts", "python.exe"), Kind: PythonEnvKind.Custom, RootDirectory: venv, Version: "3.12", CondaExecutablePath: null, IsValid: true, IsProjectLocal: true, SourceHint: "x");
        Assert.Equal(inVenv, CodeFormatterService.FindToolExecutable("black", "", chosen, work), ignoreCase: true);

        // Conda's batch file: from elsewhere it runs, from the workspace it does not
        foreach (string folder in (string[])[work, elsewhere])
        {
            string marker = Path.Combine(temp.Root, "conda-ran.txt"), conda = Path.Combine(folder, "conda.bat");
            await File.WriteAllTextAsync(conda, $"@echo %1 %2 %3> \"{marker}\"\r\n@echo {{\"envs\": []}}\r\n");
            await PythonEnvironmentDiscoveryService.DeepScanCondaJsonAsync(conda, work, [], _ => { }, CancellationToken.None);
            Assert.Equal(folder == elsewhere, File.Exists(marker));
            if (folder == elsewhere) Assert.Equal("info --envs --json", (await File.ReadAllTextAsync(marker)).Trim());
        }

        await Sandbox(temp);
        Gguf(temp);
    }

    private static async Task Sandbox(TempFolder temp)
    {
        string work = temp.Folder("project"), boxes = temp.Folder("boxes");
        await File.WriteAllTextAsync(Path.Combine(work, ".git"), "gitdir: C:/real/.git/worktrees/x");
        await File.WriteAllTextAsync(Path.Combine(work, "a.txt"), "old\n");
        await ProcessTests.Link(Path.Combine(work, "linked"), temp.Folder("outside"));
        bool fileLink = true;
        try { File.CreateSymbolicLink(Path.Combine(work, "secret.txt"), Path.Combine(temp.Root, "outside", "secret.txt")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { fileLink = false; }          // needs rights
        if (fileLink) await File.WriteAllTextAsync(Path.Combine(temp.Root, "outside", "secret.txt"), "secret");

        Task<ShadowPatchReport> Verify(string file, string? command) => new ShadowPatchSandboxService().VerifyPatchInSandboxAsync(
            new ShadowPatchRequest(work, [new ShadowPatchFileEntry(file, FullReplacementContent: "new\n")], command, ExplicitSandboxRoot: boxes));

        // no tests: the change fits, and that is all that is known
        var none = await Verify("a.txt", null);
        Assert.True(none is { PatchAppliedSuccessfully: true, TestsPassed: false, Checked: ShadowCheck.NotRun }, none.SummaryNote);
        Assert.Contains("NOT_RUN", none.SummaryNote);

        var seen = await Verify("a.txt", "Get-ChildItem -Force -Name");
        Assert.True(seen is { TestsPassed: true, Checked: ShadowCheck.Tests }, seen.Stderr);
        Assert.Equal("a.txt", seen.Stdout.Trim());          // not .git, not the links
        Assert.Contains("linked", seen.SummaryNote);
        Assert.Equal("old\n", await File.ReadAllTextAsync(Path.Combine(work, "a.txt")));
        Assert.Empty(Directory.GetFileSystemEntries(boxes));
    }

    private static void Gguf(TempFolder temp)
    {
        GgufInspectionReport Read(string magic, uint version)
        {
            string file = Path.Combine(temp.Root, "m.gguf");
            using (var w = new BinaryWriter(File.Create(file)))
            {
                w.Write(Encoding.ASCII.GetBytes(magic));
                w.Write(version);
                w.Write(0UL);          // tensors
                w.Write(0UL);          // metadata
            }
            return GgufMetadataReader.ReadHeader(file);
        }
        Assert.True(Read("GGUF", 2) is { IsValidGguf: true, Version: 2 });
        Assert.True(Read("GGUF", 3) is { IsValidGguf: true, Version: 3 });
        Assert.Contains("Magic", Read("GGML", 3).ErrorMessage);
        Assert.Contains("v9", Read("GGUF", 9).ErrorMessage);
        Assert.False(Read("GGUF", 1).IsValidGguf || Read("GGML", 3).IsValidGguf);
    }
}
