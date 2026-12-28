using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace DuplexScanPDF.Notes.Audio;

/// <summary>S4.6d1 (D230 A): the microphone. Nothing is recorded before <see cref="StartAsync"/>; the WAV is written
/// only by <see cref="StopToAsync"/> to a name the editor makes (never user input). Format: test_notes'
/// 16 kHz, mono, 16-bit PCM.</summary>
public interface IAudioRecorder : IDisposable
{
    Task StartAsync();
    Task PauseAsync();
    Task ResumeAsync();
    /// <summary>Stops and writes the WAV to <paramref name="destination"/> (refuses an existing file).</summary>
    Task StopToAsync(string destination);
}

/// <summary>Where playback is: media milliseconds and whether it is playing.</summary>
public readonly record struct AudioPlayerStatus(long PositionMilliseconds, bool Playing);

/// <summary>S4.6d1 (D230 A): plays one verified WAV. Playback is always started by the user.</summary>
public interface IAudioPlayer : IDisposable
{
    /// <summary>Opens the WAV; returns its length in milliseconds.</summary>
    Task<long> OpenAsync(string wavePath);
    Task PlayAsync();
    Task PauseAsync();
    /// <summary>Stops and goes back to the start.</summary>
    Task StopAsync();
    /// <summary>Goes to <paramref name="milliseconds"/>, playing on when it was playing.</summary>
    Task SeekAsync(long milliseconds);
    Task<AudioPlayerStatus> StatusAsync();
    /// <summary>The opened device can change the speed (MCI mpegvideo; the waveaudio fallback cannot).</summary>
    bool SupportsSpeed { get; }
    /// <summary>True when the player took the speed and reads it back.</summary>
    Task<bool> SetSpeedAsync(double ratio);
}

/// <summary>The recorder, the player and the clock the editor uses (tests give fakes, D232 A: no microphone).</summary>
public interface IAudioDevices
{
    IAudioRecorder NewRecorder();
    IAudioPlayer NewPlayer();
    /// <summary>A monotonic clock in milliseconds (the recording clock of test_notes' AudioTimelineClock).</summary>
    long NowMilliseconds();
}

/// <summary>Windows' own MCI (winmm.dll), as test_notes' LocalMciAudioRecorder. All commands run on one thread that
/// pumps window messages (MCI's drivers post to hidden windows), so the UI never waits on the driver.</summary>
public sealed class MciAudioDevices : IAudioDevices
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    public IAudioRecorder NewRecorder() => new MciRecorder();
    public IAudioPlayer NewPlayer() => new MciPlayer();
    public long NowMilliseconds() => Clock.ElapsedMilliseconds;
}

/// <summary>M32 diagnostics: a local text log of the recording steps (MCI command names, Windows' result codes and
/// messages, file sizes). No sound, no note content; never sent anywhere. Off until the editor sets the folder.</summary>
public static class AudioLog
{
    private static readonly object Gate = new();

    /// <summary>The log file (the editor sets it to &lt;data&gt;\audio_diagnostics.log).</summary>
    public static string? FilePath { get; set; }

    public static void Write(string line)
    {
        string? path = FilePath;
        if (path is null) return;
        try
        {
            lock (Gate)
            {
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 1024 * 1024) return;   // bounded
                File.AppendAllText(path, DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + line + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A file's size, or "missing".</summary>
    public static string Size(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length.ToString(CultureInfo.InvariantCulture) + " bytes" : "missing"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "unreadable"; }
    }
}

internal static class Mci
{
    [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "mciSendStringW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint Send(string command, StringBuilder? result, uint resultSize, IntPtr callback);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "mciGetErrorStringW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ErrorString(uint code, StringBuilder buffer, uint length);

    /// <summary>One MCI command (on the MCI thread). Throws IOException with Windows' message on failure.</summary>
    public static string Command(string command)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows microphone/waveaudio is only available on Windows.");
        var result = new StringBuilder(256);
        uint code = Send(command, result, (uint)result.Capacity, IntPtr.Zero);
        // the status polls while playing are not logged (every 120 ms)
        bool quiet = command.StartsWith("status ", StringComparison.Ordinal);
        if (code == 0)
        {
            if (!quiet) AudioLog.Write("MCI ok: " + command + (result.Length > 0 ? " -> " + result : ""));
            return result.ToString();
        }
        var message = new StringBuilder(512);
        if (!ErrorString(code, message, (uint)message.Capacity)) message.Append("Native error ").Append(code.ToString(CultureInfo.InvariantCulture));
        AudioLog.Write("MCI FAILED (" + code.ToString(CultureInfo.InvariantCulture) + "): " + command + " -> " + message);
        throw new IOException("Windows microphone/waveaudio command failed (" + code.ToString(CultureInfo.InvariantCulture) + "): " + message);
    }

    /// <summary>Best effort (cleanup): never throws.</summary>
    public static void Quiet(string command)
    {
        try { _ = Command(command); }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or DllNotFoundException or EntryPointNotFoundException) { }
    }

    public static string Alias() => "leaf" + Guid.NewGuid().ToString("N")[..12];

    /// <summary>A path MCI can take inside double quotes (made by the editor; a quote is refused).</summary>
    public static string Quoted(string path)
    {
        string full = Path.GetFullPath(path);
        if (full.Contains('"', StringComparison.Ordinal)) throw new IOException("Unsupported character in audio path.");
        return "\"" + full + "\"";
    }

    public static string N(long value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>M32 run 2: MCI's string commands refuse long file names (error 304, "檔案名稱無效"): the kit's
/// 179-character staging path failed, and the user's real data folder is about 130 characters too. MCI therefore only
/// ever sees a short path: the path itself when short enough, else its 8.3 short form, else a file in TEMP.</summary>
internal static class MciPath
{
    /// <summary>Longest path handed to MCI (the old interface's limit is about 128).</summary>
    public const int Limit = 120;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetShortPathNameW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ShortPathName(string longPath, StringBuilder? shortPath, uint length);

    public static bool Fits(string path) => path.Length <= Limit;

    /// <summary>The 8.3 form of an existing file or folder, or null (no short names on this volume, or an error).</summary>
    public static string? Short(string existing)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var buffer = new StringBuilder(1024);
        uint n = ShortPathName(existing, buffer, (uint)buffer.Capacity);
        return n == 0 || n >= buffer.Capacity ? null : buffer.ToString();
    }

    /// <summary>Where MCI saves a new recording that belongs at <paramref name="destination"/>: the destination
    /// itself, else a short name in the folder's short form, else a short name in <paramref name="temp"/>.
    /// The caller moves the file to the destination afterwards.</summary>
    public static string SaveTarget(string destination, Func<string, string?> shortOf, string temp, string stem)
    {
        string full = Path.GetFullPath(destination);
        if (Fits(full)) return full;
        string name = stem + ".wav";
        string? dir = shortOf(Path.GetDirectoryName(full)!);
        if (dir is not null && Fits(Path.Combine(dir, name))) return Path.Combine(dir, name);
        string? tempDir = Fits(Path.Combine(temp, name)) ? temp : shortOf(temp);
        if (tempDir is not null && Fits(Path.Combine(tempDir, name))) return Path.Combine(tempDir, name);
        throw new IOException("No path short enough for the Windows recorder (MCI).");
    }

    /// <summary>A short name for <paramref name="existing"/> MCI can open, or null when only a copy would do.</summary>
    public static string? OpenName(string existing, Func<string, string?> shortOf)
    {
        string full = Path.GetFullPath(existing);
        if (Fits(full)) return full;
        string? s = shortOf(full);
        return s is not null && Fits(s) ? s : null;
    }
}

/// <summary>The MCI thread: runs queued work and pumps window messages in between.</summary>
internal sealed class MciThread
{
    public static readonly MciThread Shared = new();

    private readonly ConcurrentQueue<Action> _work = new();
    private readonly AutoResetEvent _signal = new(false);

    private MciThread()
    {
        var thread = new Thread(Loop) { IsBackground = true, Name = "Leaf MCI audio" };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public Task<T> Run<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Enqueue(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception ex) { done.SetException(ex); }
        });
        _signal.Set();
        return done.Task;
    }

    public Task Run(Action work) => Run(() => { work(); return true; });

    private void Loop()
    {
        var handles = new[] { _signal.SafeWaitHandle.DangerousGetHandle() };
        while (true)
        {
            if (OperatingSystem.IsWindows())
            {
                _ = Native.MsgWaitForMultipleObjects(1, handles, false, 250, Native.QS_ALLINPUT);
                while (Native.PeekMessage(out var msg, IntPtr.Zero, 0, 0, Native.PM_REMOVE))
                {
                    _ = Native.TranslateMessage(ref msg);
                    _ = Native.DispatchMessage(ref msg);
                }
            }
            else _signal.WaitOne(250);
            while (_work.TryDequeue(out var job)) job();
        }
    }

    private static class Native
    {
        public const uint QS_ALLINPUT = 0x04FF, PM_REMOVE = 1;

        [StructLayout(LayoutKind.Sequential)]
        public struct Msg
        {
            public IntPtr Hwnd;
            public uint Message;
            public IntPtr WParam, LParam;
            public uint Time;
            public int X, Y;
        }

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint MsgWaitForMultipleObjects(uint count, IntPtr[] handles, [MarshalAs(UnmanagedType.Bool)] bool waitAll, uint milliseconds, uint wakeMask);

        [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PeekMessage(out Msg msg, IntPtr hwnd, uint min, uint max, uint remove);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool TranslateMessage(ref Msg msg);

        [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr DispatchMessage(ref Msg msg);
    }
}

/// <summary>test_notes LocalMciAudioRecorder's commands (waveaudio, 16 kHz mono 16-bit), on the MCI thread.</summary>
internal sealed class MciRecorder : IAudioRecorder
{
    private readonly string _alias = Mci.Alias();
    private bool _opened, _recording, _paused;

    public Task StartAsync() => MciThread.Shared.Run(() =>
    {
        if (_opened) throw new InvalidOperationException("Recorder is already open.");
        try
        {
            Mci.Command("open new type waveaudio alias " + _alias); _opened = true;
            Mci.Command("set " + _alias + " time format ms");
            Mci.Command("set " + _alias + " format tag pcm bitspersample 16 channels 1 samplespersec 16000 bytespersec 32000 alignment 2");
            Mci.Command("record " + _alias); _recording = true;
        }
        catch { Close(); throw; }
    });

    public Task PauseAsync() => MciThread.Shared.Run(() =>
    {
        if (!_recording || _paused) throw new InvalidOperationException("Audio is not actively recording.");
        Mci.Command("pause " + _alias); _paused = true;
    });

    public Task ResumeAsync() => MciThread.Shared.Run(() =>
    {
        if (!_recording || !_paused) throw new InvalidOperationException("Audio is not paused.");
        Mci.Command("resume " + _alias); _paused = false;
    });

    public Task StopToAsync(string destination) => MciThread.Shared.Run(() =>
    {
        if (!_recording) throw new InvalidOperationException("No active recording.");
        if (File.Exists(destination)) throw new IOException("Refusing to overwrite existing audio file.");
        Mci.Command("stop " + _alias); _recording = false;
        // the name is made by the editor (a GUID under Leaf's own folder), never user input; MCI gets a short
        // path (M32 run 2: error 304 on a long one) and the file is moved to the destination afterwards
        string target = MciPath.SaveTarget(destination, MciPath.Short, Path.GetTempPath(), "lf" + Guid.NewGuid().ToString("N")[..10]);
        if (!string.Equals(target, Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase) && File.Exists(target))
            throw new IOException("Refusing to overwrite existing audio file.");
        Mci.Command("save " + _alias + " " + Mci.Quoted(target));
        AudioLog.Write("after save: " + target + " " + AudioLog.Size(target));
        // Copilot review: the WAV is saved; a failing close must not throw it away.
        // M32 run 3: MCI keeps the saved file open until the device is closed, so close before moving it.
        Mci.Quiet("close " + _alias); _opened = false;
        if (!string.Equals(target, Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase)) MoveSaved(target, destination);
    });

    /// <summary>Moves MCI's saved file to the staging name; a short wait if Windows still holds it for a moment.
    /// The recording is never deleted here: if the move fails the error names where it is.</summary>
    private static void MoveSaved(string target, string destination)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(target, destination);
                AudioLog.Write("moved to: " + destination + " " + AudioLog.Size(destination) + (attempt > 1 ? " (attempt " + Mci.N(attempt) + ")" : ""));
                return;
            }
            catch (IOException ex) when (attempt < 10 && File.Exists(target) && !File.Exists(destination))
            {
                AudioLog.Write("move retry " + Mci.N(attempt) + ": " + ex.Message);
                Thread.Sleep(100);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AudioLog.Write("move FAILED: " + target + " -> " + destination + ": " + ex.Message);
                throw new IOException("The recording was saved to " + target + " but could not be moved: " + ex.Message, ex);
            }
        }
    }

    private void Close()
    {
        if (!_opened) return;
        // best effort for a cancelled or failed recording; never saves
        if (_recording) Mci.Quiet("stop " + _alias);
        Mci.Quiet("close " + _alias);
        _opened = _recording = _paused = false;
    }

    public void Dispose() => _ = MciThread.Shared.Run(Close);
}

/// <summary>Plays a WAV through MCI: mpegvideo (DirectShow, can change speed), else waveaudio (1× only).</summary>
internal sealed class MciPlayer : IAudioPlayer
{
    private readonly string _alias = Mci.Alias();
    private bool _opened;
    private long _length;
    private string? _copy;   // Leaf's own temporary copy when even the short name is too long for MCI

    public bool SupportsSpeed { get; private set; }

    public Task<long> OpenAsync(string wavePath) => MciThread.Shared.Run(() =>
    {
        Close();
        // M32 run 2: MCI refuses long file names; use the short form, else a temporary copy deleted on close
        string? name = MciPath.OpenName(wavePath, MciPath.Short);
        if (name is null)
        {
            string temp = Path.GetTempPath();
            string copy = Path.Combine(MciPath.Fits(Path.Combine(temp, "lfp0000000000.wav")) ? temp : MciPath.Short(temp) ?? temp,
                "lfp" + Guid.NewGuid().ToString("N")[..10] + ".wav");
            if (!MciPath.Fits(copy)) throw new IOException("No path short enough for the Windows player (MCI).");
            File.Copy(wavePath, copy, overwrite: false);
            _copy = name = copy;
            AudioLog.Write("playing a temporary copy: " + copy);
        }
        string file = Mci.Quoted(name);
        try { Mci.Command("open " + file + " type mpegvideo alias " + _alias); SupportsSpeed = true; }
        catch (IOException)
        {
            try { Mci.Command("open " + file + " type waveaudio alias " + _alias); }
            catch { DeleteCopy(); throw; }
            SupportsSpeed = false;
        }
        _opened = true;
        try
        {
            Mci.Command("set " + _alias + " time format milliseconds");
            _length = long.Parse(Mci.Command("status " + _alias + " length").Trim(), CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is IOException or FormatException or OverflowException) { Close(); throw new IOException("Cannot read the audio length: " + ex.Message, ex); }
        return _length;
    });

    private string Mode() => Mci.Command("status " + _alias + " mode").Trim();

    private long Position() => long.TryParse(Mci.Command("status " + _alias + " position").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long p) ? p : 0;

    public Task PlayAsync() => MciThread.Shared.Run(() =>
    {
        Require();
        // at the end, play again from the start (MCI would play nothing)
        if (Position() >= _length - 1) Mci.Command("play " + _alias + " from 0");
        else Mci.Command("play " + _alias);
    });

    public Task PauseAsync() => MciThread.Shared.Run(() => { Require(); if (Mode() == "playing") Mci.Command("pause " + _alias); });

    public Task StopAsync() => MciThread.Shared.Run(() =>
    {
        Require();
        Mci.Command("stop " + _alias);
        Mci.Command("seek " + _alias + " to start");
    });

    public Task SeekAsync(long milliseconds) => MciThread.Shared.Run(() =>
    {
        Require();
        long to = Math.Clamp(milliseconds, 0, _length);
        if (Mode() == "playing") Mci.Command("play " + _alias + " from " + Mci.N(to));
        else Mci.Command("seek " + _alias + " to " + Mci.N(to));
    });

    public Task<AudioPlayerStatus> StatusAsync() => MciThread.Shared.Run(() =>
    {
        if (!_opened) return new AudioPlayerStatus(0, false);
        return new AudioPlayerStatus(Math.Clamp(Position(), 0, _length), Mode() == "playing");
    });

    public Task<bool> SetSpeedAsync(double ratio) => MciThread.Shared.Run(() =>
    {
        Require();
        long thousandths = (long)Math.Round(ratio * 1000);
        if (!SupportsSpeed) return thousandths == 1000;
        try
        {
            Mci.Command("set " + _alias + " speed " + Mci.N(thousandths));
            return long.TryParse(Mci.Command("status " + _alias + " speed").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long back) && back == thousandths;
        }
        catch (IOException) { return false; }
    });

    private void Require()
    {
        if (!_opened) throw new InvalidOperationException("No audio is open.");
    }

    private void Close()
    {
        if (!_opened) return;
        Mci.Quiet("stop " + _alias);
        Mci.Quiet("close " + _alias);
        _opened = false;
        SupportsSpeed = false;
        DeleteCopy();
    }

    private void DeleteCopy()
    {
        if (_copy is null) return;
        // only Leaf's own temporary copy of a recording that stays in its folder
        try { File.Delete(_copy); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AudioLog.Write("temporary copy left: " + _copy + ": " + ex.Message); }
        _copy = null;
    }

    public void Dispose() => _ = MciThread.Shared.Run(Close);
}
