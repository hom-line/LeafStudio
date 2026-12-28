using System.Diagnostics;
using LeafStem.Core.Security;
using LeafStem.Engine.Git;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Python;
using LeafStem.Engine.Terminal;

namespace LeafStem.Tests;

/// <summary>ST2-ST5: the one process runner (F2 A).</summary>
internal static class ProcessTests
{
    private static ProcessStartInfo Sleeper(string folder) => new("ping.exe", "-n 120 127.0.0.1") { WorkingDirectory = folder, RedirectStandardOutput = true };

    /// <summary>The program this test starts itself as. "parent file": starts a shell that starts ping, writes both ids and waits.</summary>
    public static async Task<int> Helper(string[] args)
    {
        if (args[0] == "switch")
        {
            Console.WriteLine(StemProcess.Allowed);
            return 0;
        }
        StemProcess.Allowed = true;
        string file = args[1];
        var info = new ProcessStartInfo("powershell.exe") { WorkingDirectory = Path.GetDirectoryName(file), RedirectStandardInput = true };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add($"$p = Start-Process ping.exe -ArgumentList '-n 120 127.0.0.1' -PassThru -WindowStyle Hidden; [IO.File]::WriteAllText('{file}', \"$PID $($p.Id)\"); Start-Sleep 120");
        using var child = StemProcess.Start(info);
        await Task.Delay(TimeSpan.FromMinutes(2));
        return 0;
    }

    private static Process Self(params string[] args)
    {
        var info = new ProcessStartInfo(Path.ChangeExtension(typeof(ProcessTests).Assembly.Location, ".exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        info.ArgumentList.Add("--helper");
        foreach (string a in args) info.ArgumentList.Add(a);
        return Process.Start(info)!;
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

    private static async Task<bool> Until(Func<bool> done, double seconds = 15)
    {
        for (var watch = Stopwatch.StartNew(); watch.Elapsed.TotalSeconds < seconds; await Task.Delay(50))
            if (done()) return true;
        return done();
    }

    public static async Task KilledParent()
    {
        using var temp = new TempFolder();
        string file = Path.Combine(temp.Root, "ids.txt");
        using var parent = Self("parent", file);
        int[] ids = [];
        try
        {
            Assert.True(await Until(() =>
            {
                try { ids = [.. File.ReadAllText(file).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)]; }
                catch (IOException) { }
                return ids.Length == 2;
            }, 40), "the helper did not start its programs");
            Assert.True(ids.All(Runs), "both programs run before");
        }
        finally { parent.Kill(entireProcessTree: false); }          // as if Leaf Studio had crashed: nothing of its own runs any more
        Assert.True(await Until(() => !ids.Any(Runs)), "left running: " + string.Join(", ", ids.Where(Runs)));
    }

    public static async Task Switch()
    {
        using (var fresh = Self("switch"))
        {
            Assert.Equal("False", (await fresh.StandardOutput.ReadToEndAsync()).Trim());
            await fresh.WaitForExitAsync();
        }

        using var temp = new TempFolder();
        using (var running = StemProcess.Start(Sleeper(temp.Root)))
        {
            StemProcess.Allowed = false;
            Assert.True(running.Process.WaitForExit(5000), "turning the switch off ends what runs");
        }
        Assert.Equal("off", Assert.Throws<StemProcessException>(() => { StemProcess.Start(Sleeper(temp.Root)); }).Code);
        Assert.Empty(StemProcess.Running);
        await using (var kernel = new PersistentPythonKernelService(temp.Folder("plots")))
            Assert.Equal("off", (await Assert.ThrowsAsync<StemProcessException>(() => kernel.EnsureStartedAsync(null, temp.Root))).Code);
        temp.Folder(".git");
        Assert.Contains("沒有開啟", (await new LocalGitService().StageAllAsync(temp.Root)).Output);

        StemProcess.Allowed = true;
        int id = 0;
        try
        {
            StemProcess.BeforeJob = p =>
            {
                id = p.Id;
                throw new InvalidOperationException("no job");
            };
            Assert.Equal("job-failed", Assert.Throws<StemProcessException>(() => { StemProcess.Start(Sleeper(temp.Root)); }).Code);
        }
        finally { StemProcess.BeforeJob = null; }
        Assert.NotEqual(0, id);
        Assert.True(await Until(() => !Runs(id), 5), "a program without a job must not run on");
        Assert.Empty(StemProcess.Running);
    }

    /// <summary>ST15 (S6.77 Q1 A #3): when the job is set the program has not run yet (every thread suspended), so what it
    /// starts is always in the job; quoting, the environment and the three streams are as Process makes them.</summary>
    public static async Task HeldStill()
    {
        using var temp = new TempFolder();
        bool still = false;
        try
        {
            StemProcess.BeforeJob = p => still = p.Threads.Cast<ProcessThread>().All(t => t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == ThreadWaitReason.Suspended);
            var info = new ProcessStartInfo("cmd.exe") { WorkingDirectory = temp.Root, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            info.ArgumentList.Add("/d");
            info.ArgumentList.Add("/c");
            info.ArgumentList.Add("more");
            info.Environment["LEAF_S677"] = "值 1";
            using var held = StemProcess.Start(info);
            Assert.True(still, "every thread was suspended when the job was set");
            await held.StandardInput!.WriteLineAsync("一 two");
            held.StandardInput.Close();
            string said = await held.StandardOutput!.ReadToEndAsync();
            Assert.Equal("一 two", said.Trim());
            Assert.True(held.Process.WaitForExit(10000), "it ends");
            Assert.Equal(0, held.Process.ExitCode);
        }
        finally { StemProcess.BeforeJob = null; }

        // arguments with spaces, quotes and backslashes arrive as they were given; the environment too
        var echo = new ProcessStartInfo(Python()) { WorkingDirectory = temp.Root, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        foreach (string a in (string[])["-I", "-X", "utf8", "-c", "import sys, os; print(repr(sys.argv[1:]), os.environ.get('LEAF_S677'))", "a b", "x\\\"y", "c:\\d\\", "", "中文"]) echo.ArgumentList.Add(a);
        echo.Environment["LEAF_S677"] = "值 2";
        using (var held = StemProcess.Start(echo))
        {
            string line = (await held.StandardOutput!.ReadToEndAsync()).Trim();
            Assert.Equal("['a b', 'x\\\\\"y', 'c:\\\\d\\\\', '', '中文'] 值 2", line);
        }

        // a program that starts another right away and leaves: stopping its workspace ends the other one too
        var before = Process.GetProcessesByName("PING").Select(p => p.Id).ToHashSet();
        var parent = new ProcessStartInfo("cmd.exe", "/d /c start \"\" /b ping -n 120 127.0.0.1 >nul") { WorkingDirectory = temp.Root };          // cmd's own quoting
        using var gone = StemProcess.Start(parent);
        Assert.True(gone.Process.WaitForExit(10000), "cmd leaves at once");
        // codex677 #19: the ping it started is really there, and really ended
        Process? ping = null;
        for (int i = 0; i < 100 && ping is null; i++)
        {
            ping = Process.GetProcessesByName("PING").FirstOrDefault(p => !before.Contains(p.Id));
            if (ping is null) Thread.Sleep(50);
        }
        Assert.True(ping is not null, "the ping started");
        using (ping)
        {
            Assert.False(ping!.HasExited, "it runs on after cmd left");
            Assert.Single(StemProcess.Running);
            Assert.Equal(1, StemProcess.StopWorkspace(temp.Root));
            Assert.Empty(StemProcess.Running);
            Assert.True(ping.WaitForExit(5000), "the ping was ended with it");
        }
    }

    private static string Python()
    {
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string file = Path.Combine(folder.Trim('"'), "python.exe");
            if (File.Exists(file) && !file.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) return file;
        }
        throw new InvalidOperationException("ST15 needs python.exe on the PATH");
    }

    public static async Task StopOne()
    {
        using var temp = new TempFolder();
        string a = temp.Folder("work"), inA = temp.Folder("work", "inner"), b = temp.Folder("work2");
        using var one = StemProcess.Start(Sleeper(a));
        using var inner = StemProcess.Start(Sleeper(inA));
        using var other = StemProcess.Start(Sleeper(b));
        Assert.Equal(3, StemProcess.Running.Count);
        Assert.Equal(2, StemProcess.StopWorkspace(a));
        Assert.True(one.Process.WaitForExit(5000) && inner.Process.WaitForExit(5000), "the workspace's programs end");
        await Task.Delay(300);
        Assert.False(other.Process.HasExited, "another workspace's program runs on");
        Assert.Same(other, Assert.Single(StemProcess.Running));
        Assert.Equal(1, StemProcess.StopAll());
        Assert.True(other.Process.WaitForExit(5000));

        // a program that is stopped while its output is read does not hold the reader
        using var runner = new LocalProcessRunnerService();
        var run = runner.RunCommandAsync(a, "ping -n 120 127.0.0.1");
        Assert.True(await Until(() => StemProcess.Running.Count == 1), "the terminal did not start");
        await Task.Delay(1000);
        Assert.False(run.IsCompleted, "ping runs for two minutes");
        Assert.Equal(1, StemProcess.StopWorkspace(a));
        await run.WaitAsync(TimeSpan.FromSeconds(10));
    }

    public static async Task FullPath()
    {
        using var temp = new TempFolder();
        string work = temp.Folder("work"), elsewhere = temp.Folder("elsewhere"), venv = temp.Folder("work", ".venv", "Scripts");
        string ping = Path.Combine(Environment.SystemDirectory, "PING.EXE");
        foreach (string place in (string[])[Path.Combine(work, "git.exe"), Path.Combine(elsewhere, "tool.exe"), Path.Combine(venv, "tool.exe")]) File.Copy(ping, place);

        string Code(string file, string path) => Assert.Throws<StemProcessException>(() => { StemProcess.Resolve(file, path, work, null); }).Code;
        Assert.Equal("not-found", Code("git", work));
        Assert.Equal("not-found", Code("git", "."));
        Assert.Equal("not-found", Code(@".\git.exe", work));
        Assert.Equal("in-workspace", Code(Path.Combine(work, "git.exe"), ""));
        Assert.Equal("in-workspace", Code(Path.Combine(venv, "tool.exe"), ""));
        Assert.Equal(Path.Combine(elsewhere, "tool.exe"), StemProcess.Resolve("tool", work + ";" + venv + ";" + elsewhere, work, null), ignoreCase: true);
        Assert.Equal(Path.Combine(venv, "tool.exe"), StemProcess.Resolve(Path.Combine(venv, "tool.exe"), "", work, Path.Combine(work, ".venv")), ignoreCase: true);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), StemProcess.Resolve("cmd.exe", work, work, null), ignoreCase: true);
        string link = Path.Combine(temp.Root, "link");
        await Link(link, work);
        Assert.Equal("not-found", Code("git", link));

        try { StemProcess.Resolve("git", Environment.GetEnvironmentVariable("PATH"), work, null); }
        catch (StemProcessException) { throw new Xunit.NotRunException("no Git: the rest passed, looking at a repository was not tested"); }

        // with the real Git: the fake in the workspace is not used, and looking does not start what the repository's settings name
        string? path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            async Task Git(params string[] args)
            {
                var info = new ProcessStartInfo("git") { WorkingDirectory = work };
                foreach (string a in args) info.ArgumentList.Add(a);
                using var git = StemProcess.Start(info);
                await git.Process.WaitForExitAsync();
                Assert.Equal(0, git.Process.ExitCode);
            }
            await Git("init", "-q");
            string marker = Path.Combine(temp.Root, "ran.txt").Replace('\\', '/');
            await Git("config", "core.fsmonitor", $"echo ran > '{marker}'; false");
            await Git("config", "diff.external", $"echo ran > '{marker}'; false");
            await File.WriteAllTextAsync(Path.Combine(work, "a.txt"), "one\n");
            await Git("-c", "core.fsmonitor=false", "add", "a.txt");
            await File.WriteAllTextAsync(Path.Combine(work, "a.txt"), "two\n");
            Environment.SetEnvironmentVariable("PATH", work + ";" + path);
            var service = new LocalGitService();
            var status = await service.GetStatusAsync(work);
            Assert.True(status.IsGitRepository);
            Assert.NotEmpty(status.Changes);
            _ = await service.GetWorkingFileLineDiffAsync(work, Path.Combine(work, "a.txt"));
            Assert.False(File.Exists(marker), "a program named in the repository's settings ran");
        }
        finally { Environment.SetEnvironmentVariable("PATH", path); }
    }

    /// <summary>A junction: needs no rights.</summary>
    public static async Task Link(string link, string target)
    {
        using var make = StemProcess.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"") { RedirectStandardOutput = true, WorkingDirectory = Path.GetDirectoryName(link) });
        await make.Process.WaitForExitAsync();
        Assert.True(Directory.Exists(link) && !StemFiles.RealPath(link).Equals(link, StringComparison.OrdinalIgnoreCase), "mklink /J");
    }
}
