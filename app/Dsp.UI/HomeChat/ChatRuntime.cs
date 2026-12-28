using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>A model ready to answer, or why there is none (a text key: chat.home.problem.*).</summary>
public sealed record ChatStart(IChatModel? Model, string? Problem, string Detail = "");

/// <summary>S6.42 (Z3 A): gets the model going, the first time it is needed.</summary>
public interface IChatRuntime : IDisposable
{
    Task<ChatStart> Start(CancellationToken cancel);

    /// <summary>S6.44 (V10's 釋放顯存): stops the model; the next question starts it again.</summary>
    void Release() { }
}

/// <summary>The files the runtime may use. <see cref="ManifestSha256"/>: the SHA-256 of models\runtime\RUNTIME.json, which
/// lists every file of the runtime with its SHA-256; null = no runtime is accepted yet.</summary>
public sealed record ChatRuntimePins(string? ManifestSha256, string ModelFile, string ModelSha256, long ModelSize)
{
    /// <summary>The runtime (S6.44, the user 2026-12-10): llama.cpp b13132 Windows x64 (Vulkan), downloaded with the user's agreement; the SHA-256
    /// of its RUNTIME.json. Before: b13098 win-cpu-x64 (S6.42 Z3 A).</summary>
    public const string RuntimeSha256 = "1cbfd5f25e0ee38506b391294546b7d5b7ca4c2d364d1d4838d49f2ac74e8914";

    /// <summary>S6.43 (spec 4.6): the models Leaf Chat may run; settings can only pick one of these. S6.65: the program's own list (models.json).</summary>
    public static readonly IReadOnlyList<ChatRuntimePins> Registered =
        [.. ModelCatalog.BuiltIn.Models.Select(m => new ChatRuntimePins(RuntimeSha256, m.Filename, m.Sha256, m.SizeBytes))];

    /// <summary>The recommended one: Leaf-S1-2B Q8_0 (S6.65; before: Leaf-M1-V8.0-2B, S6.42).</summary>
    public static readonly ChatRuntimePins Default = Registered[ModelCatalog.BuiltIn.Models.ToList().FindIndex(m => m.IsRecommended)];

    public static ChatRuntimePins For(string modelFile) => Registered.FirstOrDefault(p => p.ModelFile == modelFile) ?? Default;
}

/// <summary>S6.43 (spec 4.6): from Leaf Chat's settings; only the listed values (<see cref="ChatPrefs.Contexts"/>,
/// <see cref="ChatPrefs.ThreadChoices"/>) are used. S6.44 (V4, V6 A): <see cref="Model"/> may be an added model's whole path;
/// <see cref="GpuLayers"/> -1 = not given.</summary>
public sealed record ChatRuntimeOptions(string Model, int Context = 8192, int Threads = 0, int GpuLayers = -1)
{
    /// <summary>S6.49 (W4 A): side B of a side-by-side turn: its model for that answer only (flows with the answer's work).</summary>
    public static readonly AsyncLocal<string?> Use = new();

    public static ChatRuntimeOptions From(ChatPrefs prefs) => new(Use.Value ?? prefs.Model,
        ChatPrefs.Contexts.Contains(prefs.Context) ? prefs.Context : 8192, ChatPrefs.ThreadChoices.Contains(prefs.Threads) ? prefs.Threads : 0,
        Math.Clamp(prefs.GpuLayers, -1, 99));

    /// <summary>A model the person added (a whole path), not one of models\chat.</summary>
    public bool AddedModel => ChatPrefs.LocalPath(Model) && Model.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) && ChatRuntimePins.Registered.All(p => p.ModelFile != Model);
}

/// <summary>S6.42 (Z3 A): llama.cpp's llama-server.exe from models\runtime with the pinned model from models\chat. The runtime
/// folder holds exactly the files RUNTIME.json lists (whose own SHA-256 is pinned), no other file and no folder; no folder on
/// the way is a link. Every file is checked from a handle that stays open, sharing reading only, until the program ends, so
/// that what was checked is what runs. Started once, with fixed arguments, listening on 127.0.0.1 only; in a Windows job, so
/// that it ends with Leaf Studio. The model is hashed in full once; then while its size and time stay.</summary>
public sealed class LlamaRuntime : IChatRuntime
{
    public const string Exe = "llama-server.exe", Manifest = "RUNTIME.json";
    internal static readonly TimeSpan ReadyTime = TimeSpan.FromMinutes(3);

    private readonly string _models, _cache;
    private readonly ChatRuntimePins? _fixedPins;
    private readonly Func<ChatRuntimeOptions>? _options;
    private ChatRuntimePins _pins;
    private ChatRuntimeOptions? _running;
    private ChatRuntimeOptions _options0 = new(ChatRuntimePins.Default.ModelFile);
    private readonly SemaphoreSlim _once = new(1, 1);
    private readonly object _gate = new();
    private Process? _process;
    private WorkerJob? _job;
    private List<FileStream> _held = [];
    private ChatStart? _started;
    private bool _disposed;

    /// <param name="models">The models folder (models\runtime and models\chat under it).</param>
    /// <param name="cache">Where the model's check is remembered (the chat folder).</param>
    /// <param name="options">Read before each start (off the window's thread); a change starts the model anew.</param>
    public LlamaRuntime(string models, string cache, ChatRuntimePins? pins = null, Func<ChatRuntimeOptions>? options = null)
    {
        _models = models;
        _cache = cache;
        _fixedPins = pins;
        _pins = pins ?? ChatRuntimePins.Default;
        _options = options;
    }

    /// <summary>DSPDF_MODELS when it is a whole local path; else models beside the program; else the source tree's (the folder
    /// with suite_components.json). Never some other models folder further up.</summary>
    public static string LocateModels()
    {
        if (Environment.GetEnvironmentVariable("DSPDF_MODELS") is { Length: > 0 } path && Path.IsPathFullyQualified(path)
            && !path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith("//", StringComparison.Ordinal))
            return path;
        string beside = Path.Combine(AppContext.BaseDirectory, "models");
        if (Directory.Exists(Path.Combine(beside, "chat"))) return beside;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "suite_components.json"))) return Path.Combine(dir.FullName, "models");
        return beside;
    }

    public async Task<ChatStart> Start(CancellationToken cancel)
    {
        await _once.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var options = await Task.Run(() => _options?.Invoke(), cancel).ConfigureAwait(false) ?? new ChatRuntimeOptions(_pins.ModelFile);
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_started is { Model: not null } ready && _process is { HasExited: false } && options == _running) return ready;
            }
            var started = await Task.Run(() => StartNow(options, cancel), cancel).ConfigureAwait(false);
            lock (_gate) { if (!_disposed && started.Model is not null) _started = started; }
            return started;
        }
        finally { _once.Release(); }
    }

    private async Task<ChatStart> StartNow(ChatRuntimeOptions options, CancellationToken cancel)
    {
        Stop();
        _pins = _fixedPins ?? ChatRuntimePins.For(options.Model);
        _options0 = options;
        var held = new List<FileStream>();
        bool kept = false;
        try
        {
            if (Check(cancel, held) is { } problem) return problem;
            if (!OperatingSystem.IsWindows()) return new ChatStart(null, "runtime");
            int port = LoopbackChat.FreePort();
            string runtime = Path.Combine(_models, "runtime");
            var info = new ProcessStartInfo(Path.Combine(runtime, Exe))
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = runtime,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            };
            string modelPath = options.AddedModel && _fixedPins is null ? options.Model : Path.Combine(_models, "chat", _pins.ModelFile);
            foreach (string a in Arguments(modelPath, port, options.Context, options.Threads, options.GpuLayers)) info.ArgumentList.Add(a);
            lock (_gate)
            {
                // a window that closed meanwhile starts nothing
                if (_disposed || cancel.IsCancellationRequested) return new ChatStart(null, "start", "stopped");
                try
                {
                    _process = Process.Start(info) ?? throw new InvalidOperationException("start");
                    _job = new WorkerJob(_process, 12L << 30);
                    _process.OutputDataReceived += (_, _) => { };
                    _process.ErrorDataReceived += (_, _) => { };
                    _process.BeginOutputReadLine();
                    _process.BeginErrorReadLine();
                    _held = held;
                    _running = options;
                    kept = true;
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AlgoException)
                {
                    StopLocked();
                    return new ChatStart(null, "start", e.Message);
                }
            }
            string url = $"http://127.0.0.1:{port}";
            var limit = Stopwatch.StartNew();
            while (limit.Elapsed < ReadyTime)
            {
                cancel.ThrowIfCancellationRequested();
                lock (_gate) { if (_disposed || _process is not { HasExited: false }) { StopLocked(); return new ChatStart(null, "start", "exit"); } }
                if (await LoopbackChat.Healthy(url, cancel).ConfigureAwait(false)) return new ChatStart(new ChatModelClient(url + "/v1"), null);
                await Task.Delay(500, cancel).ConfigureAwait(false);
            }
            Stop();
            return new ChatStart(null, "start", "time");
        }
        catch
        {
            // cancelled or failed while it was starting: it does not stay behind
            Stop();
            throw;
        }
        finally
        {
            if (!kept) foreach (var h in held) h.Dispose();
        }
    }

    /// <summary>Fixed: the model, this computer only, the port, the context length. Nothing from settings or the conversation.</summary>
    internal static IReadOnlyList<string> Arguments(string model, int port) => Arguments(model, port, 8192, 0);

    /// <summary>S6.43: the context length and threads from the settings, only the listed values; threads 0 = not given.</summary>
    internal static IReadOnlyList<string> Arguments(string model, int port, int context, int threads) => Arguments(model, port, context, threads, -1);

    /// <summary>S6.44 (V6 A): and -ngl when it is 0-99.</summary>
    internal static IReadOnlyList<string> Arguments(string model, int port, int context, int threads, int gpuLayers)
    {
        static string N(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!ChatPrefs.Contexts.Contains(context)) context = 8192;
        List<string> args = ["-m", model, "--host", "127.0.0.1", "--port", N(port), "-c", N(context)];
        if (threads > 0 && ChatPrefs.ThreadChoices.Contains(threads)) args.AddRange(["-t", N(threads)]);
        if (gpuLayers is >= 0 and <= 99) args.AddRange(["-ngl", N(gpuLayers)]);
        return args;
    }

    /// <summary>Null: the runtime and the model are the pinned ones. Otherwise why not (no file is changed).</summary>
    internal ChatStart? Check(CancellationToken cancel)
    {
        var held = new List<FileStream>();
        try { return Check(cancel, held); }
        finally { foreach (var h in held) h.Dispose(); }
    }

    /// <summary>As <see cref="Check(CancellationToken)"/>; every file checked stays open in <paramref name="held"/>.</summary>
    private ChatStart? Check(CancellationToken cancel, List<FileStream> held)
    {
        string runtime = Path.Combine(_models, "runtime"), chat = Path.Combine(_models, "chat");
        if (_pins.ManifestSha256 is not { } pinned || !File.Exists(Path.Combine(runtime, Manifest)) || !File.Exists(Path.Combine(runtime, Exe)))
            return new ChatStart(null, "runtime");
        try
        {
            bool addedModel = _options0.AddedModel && _fixedPins is null;
            // agy S6.44 #5: models\chat is needed only for a registered model
            // codex665 #11: no models\chat yet (a new installation): there is no model, which the page has a button for
            if (PlainFolder(_models) && PlainFolder(runtime) && !addedModel && !Path.Exists(chat)) return new ChatStart(null, "model");
            if (!PlainFolder(_models) || !PlainFolder(runtime) || (!addedModel && !PlainFolder(chat))) return new ChatStart(null, "runtime", "link");
            // the model first (the long one), so that the runtime's files are checked just before the start
            if (addedModel)
            {
                // S6.44 (V4 A): a model the person added: a .gguf on a drive of this computer; opened first (so neither it nor a folder
                // above it can be moved or replaced while it is open), then no folder on the way is a link and the handle is that very
                // file (agy S6.44 #1, #2); it starts with "GGUF" (no pinned SHA-256)
                string added = _options0.Model;
                if (!added.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) || !ChatModels.LocalDrive(added)) return new ChatStart(null, "model", "link");
                if (Open(added) is not { } addedFile) return new ChatStart(null, "model");
                held.Add(addedFile);
                if (Path.GetDirectoryName(added) is not { } folder || !ChatModels.PlainChain(folder)
                    || !string.Equals(ChatModels.FinalPath(addedFile.SafeFileHandle), Path.GetFullPath(added), StringComparison.OrdinalIgnoreCase))
                    return new ChatStart(null, "model", "link");
                Span<byte> head = stackalloc byte[4];
                if (addedFile.Read(head) != 4 || !head.SequenceEqual("GGUF"u8)) return new ChatStart(null, "model", "gguf");
                addedFile.Position = 0;
            }
            else
            {
                string model = Path.Combine(chat, _pins.ModelFile);
                if (Open(model) is not { } modelFile) return new ChatStart(null, "model");
                held.Add(modelFile);
                var info = new FileInfo(model);
                if (modelFile.Length != _pins.ModelSize) return new ChatStart(null, "model", "size");
                if (!ModelChecks.Has(_cache, _pins.ModelSha256, info))
                {
                    if (!Same(Hash(modelFile, cancel), _pins.ModelSha256)) return new ChatStart(null, "model", "sha256");
                    ModelChecks.Keep(_cache, _pins.ModelSha256, info);
                }
            }

            if (Open(Path.Combine(runtime, Manifest)) is not { } manifestFile) return new ChatStart(null, "runtime", "manifest");
            held.Add(manifestFile);
            if (manifestFile.Length > 1 << 20) return new ChatStart(null, "runtime", "manifest");
            byte[] manifest = new byte[manifestFile.Length];
            manifestFile.ReadExactly(manifest);
            if (!Same(Convert.ToHexStringLower(SHA256.HashData(manifest)), pinned)) return new ChatStart(null, "runtime", "manifest");
            using var doc = JsonDocument.Parse(manifest);
            var files = doc.RootElement.GetProperty("files").EnumerateObject().ToDictionary(f => f.Name, f => f.Value.GetString() ?? "", StringComparer.OrdinalIgnoreCase);
            if (!files.ContainsKey(Exe) || files.ContainsKey(Manifest)) return new ChatStart(null, "runtime", "manifest");
            // exactly these files: nothing else that the program could load, and no folder
            if (Directory.EnumerateDirectories(runtime).Any()) return new ChatStart(null, "runtime", "folder");
            foreach (string path in Directory.EnumerateFiles(runtime))
            {
                string name = Path.GetFileName(path);
                if (!name.Equals(Manifest, StringComparison.OrdinalIgnoreCase) && !files.ContainsKey(name)) return new ChatStart(null, "runtime", name);
            }
            foreach (var (name, sha) in files)
            {
                if (name.Contains('\\') || name.Contains('/') || name.Contains(':') || name.Contains("..", StringComparison.Ordinal)) return new ChatStart(null, "runtime", "manifest");
                if (Open(Path.Combine(runtime, name)) is not { } file) return new ChatStart(null, "runtime", name);
                held.Add(file);
                if (!Same(Hash(file, cancel), sha)) return new ChatStart(null, "runtime", name);
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            return new ChatStart(null, "runtime", "read");
        }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool PlainFolder(string path)
    {
        var info = new DirectoryInfo(path);
        return info.Exists && info.LinkTarget is null && (info.Attributes & FileAttributes.ReparsePoint) == 0;
    }

    /// <summary>A file that is there, not a link and not only in the cloud; open, others may read it but not change, move or
    /// delete it. Null otherwise.</summary>
    private static FileStream? Open(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget is not null || (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return null;
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
    }

    private static string Hash(FileStream stream, CancellationToken cancel)
    {
        stream.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1 << 20];
        for (int n; (n = stream.Read(buffer)) > 0;)
        {
            cancel.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, n);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    public void Release() => Stop();

    private void Stop()
    {
        lock (_gate) StopLocked();
    }

    private void StopLocked()
    {
        try { if (_process is { HasExited: false } p) p.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _process?.Dispose();
        _process = null;
        _job?.Dispose();
        _job = null;
        foreach (var h in _held) h.Dispose();
        _held = [];
        _started = null;
        _running = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            StopLocked();
        }
    }
}
