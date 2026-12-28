// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Core.Models;

/// <summary>
/// Metadata for an isolated Leaf Stem project workspace ("專案葉片").
/// Each workspace has its own SOUL.md, MEMORY.md, BATON.md, PROJECT_CHAT.jsonl, and quotas.json.
/// </summary>
public sealed record WorkspaceProfile(
    string Id,
    string Name,
    string Description,
    string AccentHexLight,
    string AccentHexDark,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset LastOpenedAtUtc);
