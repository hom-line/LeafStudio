// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Core.Models;

/// <summary>
/// GGUF v2/v3 metadata value types defined by the GGML GGUF specification.
/// </summary>
public enum GgufMetadataValueType : uint
{
    Uint8 = 0,
    Int8 = 1,
    Uint16 = 2,
    Int16 = 3,
    Uint32 = 4,
    Int32 = 5,
    Float32 = 6,
    Bool = 7,
    String = 8,
    Array = 9,
    Uint64 = 10,
    Int64 = 11,
    Float64 = 12
}

/// <summary>
/// Parsed header metadata from a GGUF v2 or v3 file.
/// </summary>
public sealed record GgufHeaderInfo(
    uint Version,
    ulong TensorCount,
    ulong MetadataKvCount,
    string? Architecture,
    string? ModelName,
    uint? ContextLength,
    uint? EmbeddingLength,
    uint? BlockCount,
    uint? AttentionHeadCount,
    uint? AttentionHeadCountKv,
    uint? FileType,
    string? QuantizationLabel,
    long? TotalFileSizeBytes,
    IReadOnlyDictionary<string, object?> Metadata);

/// <summary>
/// Snapshot of local machine memory and compute capabilities.
/// </summary>
public sealed record HardwareProfile(
    long TotalRamBytes,
    long AvailableRamBytes,
    long DedicatedVramBytes,
    bool HasGpu,
    int CpuCoreCount);

/// <summary>
/// Qualitative fit classification for running a GGUF model on a given hardware profile.
/// </summary>
public enum HardwareFitLevel
{
    /// <summary>Comfortably fits in memory with headroom for OS and KV cache.</summary>
    Optimal,
    /// <summary>Fits, but leaves limited headroom; may require reduced context length.</summary>
    Tight,
    /// <summary>Exceeds safe memory budget; likely to cause heavy swapping or OOM.</summary>
    Insufficient
}

/// <summary>
/// Result of estimating whether a GGUF model fits on the target hardware.
/// </summary>
public sealed record HardwareFitEstimate(
    HardwareFitLevel Level,
    long EstimatedTotalMemoryBytes,
    long EstimatedWeightsBytes,
    long EstimatedKvCacheBytes,
    long EstimatedOverheadBytes,
    uint RecommendedContextLength,
    bool CanOffloadToGpu,
    string Summary);

/// <summary>
/// Progress update emitted during a safe model download.
/// </summary>
public sealed record DownloadProgress(
    long BytesDownloaded,
    long? TotalBytes,
    double BytesPerSecond,
    double? PercentComplete);

/// <summary>
/// Final outcome of a safe model download operation.
/// </summary>
public sealed record ModelDownloadResult(
    bool Succeeded,
    string? FinalPath,
    string? QuarantinePath,
    string? ActualSha256,
    string? ExpectedSha256,
    long ResumedFromByteOffset,
    string? FailureReason);
