using System.Text;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace;

/// <summary>S6.36 (spec _handoff/S6_36_CHAT_ARTIFACTS_SPEC_zh_TW.md, K3, K4 A): the person looks at an artifact Leaf Chat made, and decides.</summary>
public sealed class ChatArtifacts
{
    private readonly WorkspaceService _s;

    internal ChatArtifacts(WorkspaceService service) => _s = service;

    private static ActorContext Me => WorkspaceService.LocalUser;

    public Result<ArtifactInfo> Get(ArtifactId artifact) => _s.Locked(() => _s.Artifacts.GetArtifact(Me, artifact));

    /// <summary>Made by Leaf Chat or (S6.83) by an AI program: looked at and decided the same way.</summary>
    public static bool IsChats(ArtifactInfo artifact) => Extraction.ByAi(artifact.CreatedBy);

    /// <summary>K3 A: its program may go online (a page, a picture with scripts) or run formulas (a table): asked every time.</summary>
    public static bool AsksToOpen(ArtifactInfo artifact) =>
        IsChats(artifact) && Path.GetExtension(artifact.FileName).ToLowerInvariant() is not (".md" or ".txt" or ".json");

    /// <summary>S6.38 (U4 A): a picture is shown here; a PDF only by its name, size and SHA-256.</summary>
    public static bool IsPicture(ArtifactInfo artifact) => artifact.MediaType is "image/png" or "image/jpeg";

    public static bool IsPdf(ArtifactInfo artifact) => artifact.MediaType == "application/pdf";

    /// <summary>The bytes of a picture of Leaf Chat, to be shown; at most <see cref="ChatUploads.MaxBytes"/>.</summary>
    public Result<byte[]> Picture(ArtifactId artifact) => _s.Locked(() =>
    {
        var info = _s.Artifacts.GetArtifact(Me, artifact);
        if (!info.Ok) return Result<byte[]>.Fail(info.Failure!);
        if (!IsPicture(info.Value) || info.Value.Length > ChatUploads.MaxBytes) return Result<byte[]>.Fail(LeafErrors.ArtifactFormat, "picture");
        var stream = _s.Artifacts.OpenRead(Me, artifact);
        if (!stream.Ok) return Result<byte[]>.Fail(stream.Failure!);
        try
        {
            using var s = stream.Value;
            var all = new byte[info.Value.Length];
            s.ReadExactly(all);
            return s.ReadByte() < 0 ? Result<byte[]>.Success(all) : Result<byte[]>.Fail(LeafErrors.HashMismatch, "length");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<byte[]>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
    });

    /// <summary>採用 or 不採用.</summary>
    public Result<ArtifactInfo> Decide(ArtifactId artifact, bool keep) =>
        _s.Locked(() => keep ? _s.Artifacts.ApproveArtifact(Me, artifact) : _s.Artifacts.RefuseArtifact(Me, artifact));

    /// <summary>The text as it is stored; no other program is started.</summary>
    public Result<string> Text(ArtifactId artifact) => _s.Locked(() =>
    {
        var stream = _s.Artifacts.OpenRead(Me, artifact);
        if (!stream.Ok) return Result<string>.Fail(stream.Failure!);
        try
        {
            using var text = new StreamReader(stream.Value, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
            return Result<string>.Success(text.ReadToEnd());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<string>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
    });
}
