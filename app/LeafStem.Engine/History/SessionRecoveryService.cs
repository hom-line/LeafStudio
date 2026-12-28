// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text;
using System.Text.Json;
using LeafStem.Core.Security;

namespace LeafStem.Engine.History;

/// <summary>
/// Snapshot of a single open editor tab for crash-safe session recovery.
/// Stored exclusively under <c>(stem)\recovery\</c> (never writes to target workspace directories).
/// </summary>
public sealed class RecoveredTabSnapshot
{
    public string TabKey { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsUntitled { get; set; }
    public bool IsDirty { get; set; }
    public string? UnsavedContent { get; set; }
    /// <summary>S6.62: what the file was when it was opened; saving compares it.</summary>
    public string? OpenedStamp { get; set; }
    /// <summary>S6.62: "UTF-8" or "UTF-8 BOM".</summary>
    public string? Encoding { get; set; }
    public string LanguageExtension { get; set; } = ".txt";
    public bool IsAutoDetectMode { get; set; } = true;
    public bool IsEditMode { get; set; }
    public int CaretOffset { get; set; }
    public int CaretLine { get; set; } = 1;
    public int CaretColumn { get; set; } = 1;
    public double ScrollOffsetY { get; set; }
}

/// <summary>
/// Persisted session manifest capturing all open tabs, unsaved buffers, active tab, and clean-shutdown state.
/// </summary>
public sealed class SessionRecoveryManifest
{
    public int Version { get; set; } = 1;
    public DateTimeOffset SavedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? WorkspaceRoot { get; set; }
    public string? ActiveTabKey { get; set; }
    public bool CleanShutdown { get; set; }
    public int ProcessId { get; set; } = Environment.ProcessId;
    public List<RecoveredTabSnapshot> Tabs { get; set; } = new();

    public int UnsavedTabCount => Tabs.Count(t => t.IsDirty || t.IsUntitled);
}

public sealed record SessionRecoveryLoadResult(
    SessionRecoveryManifest? Manifest,
    bool WasAbnormalCrash,
    int UnsavedTabCount);

/// <summary>
/// Crash-safe session recovery service with 3-second debounced background persistence and atomic file replacement.
/// Strictly writes only to <c>(stem)\recovery\session.json</c> (100% zero writes to user workspaces).
/// </summary>
public sealed class SessionRecoveryService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly string _recoveryDirectory;
    private readonly string _manifestPath;
    private readonly object _syncLock = new();
    private CancellationTokenSource? _debounceCts;
    private bool _disposed;

    public SessionRecoveryService(string explicitRecoveryDirectory, string? windowSlotId = null)
    {
        _recoveryDirectory = StemFiles.Given(explicitRecoveryDirectory, nameof(explicitRecoveryDirectory));
        string fileName = string.IsNullOrWhiteSpace(windowSlotId) || string.Equals(windowSlotId, "primary", StringComparison.OrdinalIgnoreCase)
            ? "session.json"
            : $"session_{SanitizeSlot(windowSlotId)}.json";
        _manifestPath = Path.Combine(_recoveryDirectory, fileName);
    }

    private static string SanitizeSlot(string slot)
    {
        var sb = new StringBuilder(slot.Length);
        foreach (char c in slot)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
        }
        return sb.Length > 0 ? sb.ToString() : "secondary";
    }

    public string RecoveryDirectory => _recoveryDirectory;
    public string ManifestPath => _manifestPath;

    /// <summary>
    /// Schedules a debounced background save (default 3 seconds). Multiple calls within the window reset the timer.
    /// </summary>
    public void ScheduleDebouncedSave(Func<SessionRecoveryManifest> snapshotProvider, int debounceMilliseconds = 3000)
    {
        ArgumentNullException.ThrowIfNull(snapshotProvider);
        if (_disposed) return;

        CancellationToken token;
        lock (_syncLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = new CancellationTokenSource();
            token = _debounceCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(Math.Max(50, debounceMilliseconds), token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _disposed) return;

                var manifest = snapshotProvider();
                manifest.CleanShutdown = false;
                SaveSnapshot(manifest);
            }
            catch (OperationCanceledException)
            {
                // Expected when superseded by a newer edit.
            }
            catch
            {
                // Never crash the app from background recovery persistence.
            }
        }, token);
    }

    /// <summary>
    /// Atomically writes the recovery manifest to <c>(stem)\recovery\session.json</c>.
    /// </summary>
    /// <returns>False: it could not be written.</returns>
    public bool SaveSnapshot(SessionRecoveryManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        lock (_syncLock)
        {
            manifest.SavedAtUtc = DateTimeOffset.UtcNow;
            manifest.ProcessId = Environment.ProcessId;
            string json = JsonSerializer.Serialize(manifest, JsonOptions);

            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    StemFiles.Write(_recoveryDirectory, _manifestPath, json);
                    return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(20 * (attempt + 1));          // another window is writing it
                }
            }
            return false;
        }
    }

    /// <summary>
    /// Marks a graceful application exit, retaining unsaved tab buffers so they seamlessly restore on next launch
    /// without triggering the abnormal crash recovery banner.
    /// </summary>
    public void MarkCleanShutdown(SessionRecoveryManifest? finalManifest = null)
    {
        lock (_syncLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }

        if (finalManifest is not null)
        {
            finalManifest.CleanShutdown = true;
            SaveSnapshot(finalManifest);
            return;
        }

        var existing = LoadRecoverySession().Manifest;
        if (existing is not null)
        {
            existing.CleanShutdown = true;
            SaveSnapshot(existing);
        }
    }

    /// <summary>
    /// Reads the persisted recovery manifest (if any) and determines whether the previous session ended abnormally.
    /// </summary>
    public SessionRecoveryLoadResult LoadRecoverySession()
    {
        lock (_syncLock)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (!File.Exists(_manifestPath))
                    {
                        return new SessionRecoveryLoadResult(null, WasAbnormalCrash: false, UnsavedTabCount: 0);
                    }

                    string json = File.ReadAllText(_manifestPath, Encoding.UTF8);
                    var manifest = JsonSerializer.Deserialize<SessionRecoveryManifest>(json, JsonOptions);
                    if (manifest is null)
                    {
                        return new SessionRecoveryLoadResult(null, WasAbnormalCrash: false, UnsavedTabCount: 0);
                    }

                    int unsavedCount = manifest.UnsavedTabCount;
                    bool abnormalCrash = !manifest.CleanShutdown && unsavedCount > 0;
                    return new SessionRecoveryLoadResult(manifest, abnormalCrash, unsavedCount);
                }
                catch (IOException)
                {
                    Thread.Sleep(20 * (attempt + 1));
                }
                catch
                {
                    return new SessionRecoveryLoadResult(null, WasAbnormalCrash: false, UnsavedTabCount: 0);
                }
            }

            return new SessionRecoveryLoadResult(null, WasAbnormalCrash: false, UnsavedTabCount: 0);
        }
    }

    /// <summary>
    /// Clears the recovery manifest (e.g., when user chooses to discard unsaved recovered drafts).
    /// </summary>
    public void ClearRecovery()
    {
        lock (_syncLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;

            try
            {
                if (File.Exists(_manifestPath))
                {
                    File.Delete(_manifestPath);
                }
                if (!Directory.Exists(_recoveryDirectory)) return;
                foreach (string left in Directory.GetFiles(_recoveryDirectory, Path.GetFileName(_manifestPath) + ".*.tmp")) File.Delete(left);          // S6.62: ended in the middle of writing
            }
            catch
            {
                // Ignore IO cleanup errors.
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_syncLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }
    }
}
