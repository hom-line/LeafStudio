// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Core.Models;

/// <summary>
/// Supported local inference compute backends.
/// </summary>
public enum EngineBackend
{
    Vulkan,
    Cuda,
    Cpu
}

/// <summary>
/// Metadata for an installed local llama-server engine release.
/// </summary>
public sealed record EngineRelease(
    string Id,
    EngineBackend Backend,
    string Version,
    string BinaryPath,
    string Sha256,
    bool SelfTestPassed,
    bool IsActive,
    string? RollbackTargetId = null);

/// <summary>
/// Live inference telemetry snapshot for the compact monitor bar.
/// </summary>
public sealed record LiveTelemetry(
    string ModelName,
    string EndpointUrl,
    double TokensPerSec,
    double TtftMs,
    int ContextUsedTokens,
    int ContextMaxTokens,
    double VramUsedMb,
    double RamUsedMb)
{
    public double ContextUsageRatio =>
        ContextMaxTokens > 0
            ? Math.Clamp((double)ContextUsedTokens / ContextMaxTokens, 0.0, 1.0)
            : 0.0;

    public static string BuildLoopbackEndpoint(int port) => $"http://127.0.0.1:{port}/v1";
}

/// <summary>
/// Result of an on-device local inference benchmark run.
/// </summary>
public sealed record BenchmarkResult(
    string ModelName,
    string EndpointUrl,
    int PromptTokens,
    int GeneratedTokens,
    double TtftMs,
    double TokensPerSec,
    double TotalDurationMs,
    bool Succeeded,
    string? ErrorMessage = null);
