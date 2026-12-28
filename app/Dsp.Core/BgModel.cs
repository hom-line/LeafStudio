using System.Security.Cryptography;
using System.Text.Json;

namespace DuplexScanPDF.Dsp;

/// <summary>D264: local model discovery and verification. The application never writes to the model folder.</summary>
public sealed class BgModel
{
    private const string FileName = "BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx";
    private const string Sha256 = "5600024376F572A557870A5EB0AFB1E5961636BEF4E1E22132025467D0F03333";
    private const long FileSize = 224_005_088;
    private readonly string _directory, _fileName, _sha256;
    private readonly long _fileSize;

    public BgModel(string directory) : this(directory, FileName, Sha256, FileSize) { }

    internal BgModel(string directory, string fileName, string sha256, long fileSize)
    {
        _directory = directory;
        _fileName = fileName;
        _sha256 = sha256;
        _fileSize = fileSize;
    }

    public static string LocateDirectory()
    {
        if (Environment.GetEnvironmentVariable("DSPDF_MODELS") is { Length: > 0 } path)
            return Path.Combine(path, "bg");
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "models", "bg");
            if (Directory.Exists(candidate)) return candidate;
            // Binaries from the source tree live several directories below the program root. S5.3a: the root was
            // recognised by algo/algo_worker.py, which left the repository; suite_components.json is only at the root.
            if (File.Exists(Path.Combine(dir.FullName, "suite_components.json"))) return candidate;
        }
        return Path.Combine(AppContext.BaseDirectory, "models", "bg");
    }

    /// <summary>Returns a read lock on the verified file, or null when installation or verification fails.</summary>
    public VerifiedModel? Verify(CancellationToken cancellation = default)
    {
        try
        {
            cancellation.ThrowIfCancellationRequested();
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(_directory, "MODEL.json")));
            string? file = manifest.RootElement.GetProperty("file").GetString();
            string? declaredHash = manifest.RootElement.GetProperty("sha256").GetString();
            if (file != _fileName || !string.Equals(declaredHash, _sha256, StringComparison.OrdinalIgnoreCase)) return null;

            string path = Path.GetFullPath(Path.Combine(_directory, _fileName));
            FileStream? stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
            try
            {
                if (stream.Length != _fileSize) return null;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[1024 * 1024];
                int n;
                while ((n = stream.Read(buffer)) != 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, n);
                }
                cancellation.ThrowIfCancellationRequested();
                if (!string.Equals(Convert.ToHexString(hash.GetHashAndReset()), _sha256, StringComparison.OrdinalIgnoreCase))
                    return null;
                var verified = new VerifiedModel(path, stream);
                stream = null;
                return verified;
            }
            finally { stream?.Dispose(); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or ArgumentException or KeyNotFoundException) { return null; }
    }

    public sealed class VerifiedModel : IDisposable
    {
        private readonly FileStream _lock;

        internal VerifiedModel(string path, FileStream file)
        {
            Path = path;
            _lock = file;
        }

        public string Path { get; }
        public void Dispose() => _lock.Dispose();
    }
}
