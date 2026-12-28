using System.Diagnostics;
using System.Text;
using DuplexScanPDF.Dsp;
using LeafStem.Core.Security;

namespace LeafStem.Engine.Processes;

/// <summary>Why a program was not started. <see cref="Code"/> is one of <c>off</c>, <c>not-found</c>, <c>in-workspace</c>,
/// <c>start-failed</c>, <c>job-failed</c>, <c>stopped</c> (while it was starting), <c>output-limit</c>.</summary>
public sealed class StemProcessException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;
}

/// <summary>S6.60 (F2 A): the one place where LeafStem.* starts a program (language servers, Git, terminal, Python, formatters,
/// sandbox; test ST3 checks that there is no other). Off until the person turns it on. Each program is in a Windows Job Object
/// of its own (<see cref="WorkerJob"/>), so it and what it starts end with Leaf Studio, however Leaf Studio ends; when the job
/// cannot be made the program is stopped. The program's own file is always a full path and, unless the person chose that
/// folder (a virtual environment), never one inside the workspace.
/// The owner disposes it; <see cref="StopWorkspace"/>, <see cref="StopAll"/> and turning the switch off only end the program.</summary>
public sealed class StemProcess : IDisposable
{
    /// <summary>Characters kept of one output stream of a program that is read to its end.</summary>
    public const int MaxOutput = 16 << 20;

    private static readonly Lock Gate = new();
    private static readonly List<StemProcess> Alive = [];
    private static readonly List<Coming> Starting = [];
    private static bool _allowed;

    /// <summary>A program that is being started: whoever stops programs meanwhile marks it and waits until it is gone.</summary>
    private sealed class Coming(string? workspace)
    {
        public string? Workspace { get; } = workspace;
        public volatile bool Stopped;
        public TaskCompletionSource Over { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>For the tests: runs right before the job is made; what it throws counts as a failure of the job.</summary>
    internal static Action<Process>? BeforeJob { get; set; }

    /// <summary>For the tests: while this says true for a program, it counts as not having ended.</summary>
    internal static Func<StemProcess, bool>? Stuck { get; set; }

    private WorkerJob? _job;
    private readonly Lock _ending = new();
    private bool _ended;

    private StemProcess(Process process, string name, string? workspace)
    {
        Process = process;
        Name = name;
        Workspace = workspace;
    }

    public Process Process { get; }

    /// <summary>S6.77: the redirected streams (Process's own are not set: HeldStart starts the program, held still).</summary>
    public StreamWriter? StandardInput { get; private init; }

    public StreamReader? StandardOutput { get; private init; }

    public StreamReader? StandardError { get; private init; }

    /// <summary>The program's file name (no path), for the list of running programs.</summary>
    public string Name { get; }

    /// <summary>The folder it was started for (full path), or null.</summary>
    public string? Workspace { get; }

    /// <summary>The main switch. Off at first; turning it off ends everything that runs.</summary>
    public static bool Allowed
    {
        get { lock (Gate) return _allowed; }
        set
        {
            lock (Gate) _allowed = value;
            if (!value) StopAll();
        }
    }

    /// <summary>S6.75 (codex675 #6): no program starts from now on; ending those that run is left to <see cref="Allowed"/> (it can take seconds).</summary>
    public static void Refuse()
    {
        lock (Gate) _allowed = false;
    }

    public static IReadOnlyList<StemProcess> Running
    {
        get { lock (Gate) return [.. Alive]; }
    }

    /// <summary>Starts the program or throws <see cref="StemProcessException"/>. <paramref name="workspace"/>: the folder it works
    /// for (none: the start folder). <paramref name="chosenRoot"/>: a folder the person chose a program from, such as a virtual
    /// environment; only there may the file be inside the workspace.</summary>
    public static StemProcess Start(ProcessStartInfo info, string? workspace = null, string? chosenRoot = null)
    {
        ArgumentNullException.ThrowIfNull(info);
        workspace ??= info.WorkingDirectory;
        string? root = string.IsNullOrWhiteSpace(workspace) ? null : Path.GetFullPath(workspace);
        var coming = new Coming(root);
        lock (Gate)
        {
            if (!_allowed) throw Off();
            Starting.Add(coming);
        }
        try { return Start(info, root, chosenRoot, coming); }
        finally
        {
            lock (Gate) Starting.Remove(coming);
            coming.Over.SetResult();
        }
    }

    private static StemProcess Start(ProcessStartInfo info, string? root, string? chosenRoot, Coming coming)
    {
        info.FileName = Resolve(info.FileName, info.Environment.TryGetValue("PATH", out string? path) ? path : null, root, chosenRoot);
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        // cmd.exe and CreateProcess then do not look in the current folder (the workspace) for a program without a path
        info.Environment["NoDefaultCurrentDirectoryInExePath"] = "1";
        if (coming.Stopped) throw Off(coming);
        // S6.77 (Q1 A #3): started held still; it runs only once it is in its job, so nothing it starts can be outside the job
        HeldStart launch;
        Process process;
        try
        {
            launch = HeldStart.Start(info);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            throw new StemProcessException("start-failed", "無法啟動程式：" + e.Message, e);
        }
        try { process = Process.GetProcessById(launch.Id); }          // it is held still, so it is there
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            launch.Dispose(kill: true);
            throw new StemProcessException("start-failed", "無法啟動程式：" + e.Message, e);
        }
        var held = new StemProcess(process, Path.GetFileName(info.FileName), root)
        {
            StandardInput = launch.Input, StandardOutput = launch.Output, StandardError = launch.Error,
        };
        bool running;
        try
        {
            process.EnableRaisingEvents = true;          // codex677 #6: in here, so that a failure ends it too
            BeforeJob?.Invoke(process);
            held._job = new WorkerJob(process, 0, 0);
            // codex677 #7: stopped or turned off before it runs: it never runs (checked with the stopping, under one lock)
            lock (Gate)
            {
                running = !coming.Stopped;
                if (running)
                {
                    launch.Resume();
                    Alive.Add(held);
                }
            }
        }
        catch (Exception e)
        {
            launch.Dispose(kill: true);          // it never ran
            held.Dispose();
            throw new StemProcessException("job-failed", "無法確保程式會跟著 Leaf Studio 結束，所以已停止它。", e);
        }
        launch.Dispose(kill: !running);
        if (running) return held;
        held.Dispose();
        throw Off(coming);
    }

    private static StemProcessException Off(Coming _) => Allowed ? new("stopped", "程式在啟動時被停止了。") : Off();

    private static StemProcessException Off() => new("off", "執行程式的功能沒有開啟。");

    /// <summary>The full path of a program. A name alone: Windows' own folder for its shells, else the PATH; relative PATH entries
    /// and entries in the workspace are left out.</summary>
    internal static string Resolve(string file, string? path, string? workspace, string? chosenRoot)
    {
        if (string.IsNullOrWhiteSpace(file)) throw NotFound(file);
        if (Path.IsPathFullyQualified(file))
        {
            string full = Path.GetFullPath(file);
            if (!File.Exists(full)) throw NotFound(file);
            if (InWorkspace(full, workspace) && !StemFiles.Inside(full, chosenRoot))
                throw new StemProcessException("in-workspace", "不執行工作區資料夾裡的程式：" + Path.GetFileName(full));
            return full;
        }
        if (file.AsSpan().IndexOfAny('\\', '/', ':') >= 0) throw NotFound(file);
        string name = Path.HasExtension(file) ? file : file + ".exe";
        string system = Environment.SystemDirectory;
        if (name.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase)) return Path.Combine(system, "cmd.exe");
        if (name.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase)) return Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe");
        foreach (string part in (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string folder = part.Trim('"');
            if (!Path.IsPathFullyQualified(folder)) continue;
            string full;
            try { full = Path.GetFullPath(Path.Combine(folder, name)); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (!File.Exists(full) || InWorkspace(full, workspace) && !StemFiles.Inside(full, chosenRoot)) continue;
            return full;
        }
        throw NotFound(file);
    }

    private static StemProcessException NotFound(string file) => new("not-found", "找不到程式：" + Path.GetFileName(file));

    /// <summary>By its path or by where it really is (a linked folder in the PATH may lead into the workspace).</summary>
    private static bool InWorkspace(string file, string? workspace) => workspace is not null
        && (StemFiles.Inside(file, workspace) || Directory.Exists(workspace) && StemFiles.Inside(StemFiles.RealPath(file), StemFiles.RealPath(workspace)));

    /// <summary>Reads one of the program's streams to its end. More than <see cref="MaxOutput"/>: the program is ended and this throws.</summary>
    public async Task<string> ReadToEnd(StreamReader reader, CancellationToken cancel)
    {
        var all = new StringBuilder();
        var buffer = new char[8192];
        while (true)
        {
            int n = await reader.ReadAsync(buffer.AsMemory(), cancel).ConfigureAwait(false);
            if (n == 0) return all.ToString();
            if (all.Length + n > MaxOutput)
            {
                End();
                throw new StemProcessException("output-limit", "輸出太多，已停止程式：" + Name);
            }
            all.Append(buffer, 0, n);
        }
    }

    /// <summary>Ends the programs started for this folder or one inside it. Returns how many.</summary>
    public static int StopWorkspace(string workspace) => Stop(w => w is not null && StemFiles.Inside(w, workspace));

    public static int StopAll() => Stop(_ => true);

    private static int Stop(Func<string?, bool> which)
    {
        List<StemProcess> some;
        List<Coming> coming;
        lock (Gate)
        {
            some = Alive.Where(p => which(p.Workspace)).ToList();
            coming = Starting.Where(c => which(c.Workspace)).ToList();
            foreach (var c in coming) c.Stopped = true;
        }
        foreach (var p in some) p.End();
        foreach (var c in coming) c.Over.Task.Wait(5000);          // who is starting it ends it
        return some.Count + coming.Count;
    }

    /// <summary>Ends the program and everything it started, and waits for that (seconds at most; usually a few milliseconds):
    /// until then their folder is in use. False: Windows has not ended them all yet; the program then stays in
    /// <see cref="Running"/> and the next call tries again. The owner still disposes this object.</summary>
    public bool End()
    {
        lock (_ending)          // a second caller waits for the first
        {
            if (_ended) return true;
            bool over = false;
            try
            {
                over = _job?.EndAll(2000) ?? Process.HasExited;
                if (!over)
                {
                    if (!Process.HasExited) Process.Kill(entireProcessTree: true);
                    over = Process.WaitForExit(1000) && _job?.EndAll(0) != false;
                }
                else Process.WaitForExit(1000);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or AggregateException) { }
            if (!over || Stuck?.Invoke(this) == true) return false;
            _ended = true;
            _job?.Dispose();
        }
        lock (Gate) Alive.Remove(this);
        return true;
    }

    /// <summary>Ends the program. When Windows has not ended it yet, this goes on trying for a minute and keeps it in
    /// <see cref="Running"/> so long; its job ends it with Leaf Studio in any case.</summary>
    public void Dispose()
    {
        if (End())
        {
            Close();
            return;
        }
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 60; i++)
            {
                await Task.Delay(1000).ConfigureAwait(false);
                if (!End()) continue;
                Close();
                return;
            }
        });
    }

    private void Close()
    {
        Process.Dispose();
        try { StandardInput?.Dispose(); }
        catch (IOException) { }          // the program is gone: what was left to write goes nowhere
        StandardOutput?.Dispose();
        StandardError?.Dispose();
    }
}
