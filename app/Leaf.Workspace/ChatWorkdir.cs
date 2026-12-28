using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace;

/// <summary>S6.40 (spec _handoff/S6_40_CHAT_WORKDIR_SPEC_zh_TW.md, W1 A): a folder of a project that the person hands to Leaf Chat for its
/// terminal. <see cref="Path"/> is the folder's full path; <see cref="Relative"/> its path in the project folder, with every name as the
/// folder lists it ("" for the project folder itself).</summary>
public sealed record ChatWorkdirFolder(string Path, string Relative);

/// <summary>S6.40: the checks before a folder's full path leaves, the same as S6.39's for Skills: every part an ordinary folder (not hidden,
/// not a link, which could lead out of the project folder), every name the one the folder lists (no short name, no "..", no device name).
/// The project folder itself is the caller's, checked as the registry checks it. Nothing is written.</summary>
public static class ChatWorkdir
{
    public const int MaxRelative = 1000, MaxDepth = 64;

    public static Result<ChatWorkdirFolder> Check(RootInfo root, string relative)
    {
        if (relative.Length > MaxRelative) return Result<ChatWorkdirFolder>.Fail(LeafErrors.FileNameInvalid, "too_long");
        if (relative.Length == 0) return Directory.Exists(root.Path) ? Result<ChatWorkdirFolder>.Success(new(root.Path, ""))
            : Result<ChatWorkdirFolder>.Fail(LeafErrors.RegistryNotFound, "folder");
        string[] parts = relative.Split('\\');
        if (parts.Length > MaxDepth) return Result<ChatWorkdirFolder>.Fail(LeafErrors.FileNameInvalid, "too_deep");
        string at = root.Path;
        var real = new List<string>();
        try
        {
            foreach (string part in parts)
            {
                if (!ChatSkills.Shown(part)) return Result<ChatWorkdirFolder>.Fail(LeafErrors.FileNameInvalid, "name");
                if (ChatSkills.Entry(at, part, StringComparison.OrdinalIgnoreCase) is not { IsFolder: true } entry)
                    return Result<ChatWorkdirFolder>.Fail(LeafErrors.RegistryNotFound, "folder");
                at = entry.Info.FullName;
                real.Add(entry.Info.Name);
            }
        }
        catch (Exception e) when (ChatSkills.Unreadable(e)) { return Result<ChatWorkdirFolder>.Fail(LeafErrors.RegistryNotFound, "folder"); }
        return Result<ChatWorkdirFolder>.Success(new(at, string.Join('\\', real)));
    }
}
