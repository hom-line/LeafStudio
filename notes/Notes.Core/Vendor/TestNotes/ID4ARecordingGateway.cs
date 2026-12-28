using TestNotes.D4B.Core;

namespace TestNotes.D4B.IntegrationBridge;

/// <summary>
/// Must be implemented in the REAL D4-A product using the existing verified
/// recording catalog. Never use the demo's `_ => true` security placeholder.
/// The bridge does not open WAV/JSON or infer RecordingId from filenames.
/// </summary>
public interface ID4ARecordingGateway
{
    string DocumentId { get; }

    /// <summary>
    /// Return the current document's catalog with original stable IDs; source
    /// must have completed D4-A validation. Duplicate/cross-document IDs fail.
    /// </summary>
    IReadOnlyList<SessionInfo> ReadCurrentDocumentSessions();

    /// <summary>
    /// Recheck session identity and D4-A integrity constraints immediately
    /// before rename/selection. No asynchronous cached positive decisions.
    /// </summary>
    bool ValidateSessionIdentityAndIntegrity(SessionInfo session);

    /// <summary>
    /// Recheck immediately before a real recording is opened or played.
    /// Return false if WAV/JSON, hash, anchors or ownership do not match.
    /// </summary>
    bool ValidateBeforeOpen(SessionInfo session);
}

/// <summary>Optional diagnostics without changing the required D4-A security interface.</summary>
public interface ID4ARecordingDiagnostics
{
    int RejectedAssetCount { get; }
}
