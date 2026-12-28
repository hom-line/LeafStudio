using System.Security.Cryptography;
using System.Text;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace;

/// <summary>Another file in a Skill's folder: its name and size only (S2 A); <see cref="Length"/> null: a folder.</summary>
public sealed record ChatSkillFile(string Name, long? Length);

/// <summary>One Skill: <c>.leaf\skills\&lt;Folder&gt;\SKILL.md</c> in a project folder. <see cref="Why"/>: why its text cannot be read
/// (<c>missing</c>, <c>size</c>, <c>encoding</c>, <c>control</c>, <c>hidden</c>, <c>cannot_read</c>); null: it can. <see cref="Ignored"/>:
/// the fields of its header that are not name or description.</summary>
public sealed record ChatSkill(RootId Root, string Folder, string Name, string Description, long Length, string? Sha256, string? Why,
    IReadOnlyList<string> Ignored, IReadOnlyList<ChatSkillFile> Files);

/// <summary><see cref="More"/>: there were more than <see cref="ChatSkills.MaxSkills"/>, or a folder had more than Leaf Studio looks at.</summary>
public sealed record ChatSkillList(IReadOnlyList<ChatSkill> Skills, bool More);

/// <summary>S6.39 (spec _handoff/S6_39_CHAT_SKILLS_SPEC_zh_TW.md, S1-S3 A): the Skills of a project, read again every time and never written.
/// What is in them is text from a project folder, for Leaf Chat to read as a reference; nothing in them is run or gives a permission.
/// Read only through real folders: nothing hidden, no link (a folder link or a junction could lead out of the project folder), and every
/// name is the one the folder lists, so a short name ("SKILLS~1"), ".." or a device name cannot be used. The project folders themselves are
/// the caller's, checked as the registry checks them (Roots.Check: a local drive, no link on the way).</summary>
public static class ChatSkills
{
    public const string Folder = ".leaf", Skills = "skills", File = "SKILL.md";
    public const int MaxSkills = 50, MaxBytes = 64 * 1024, MaxFiles = 20, MaxName = 200, MaxDescription = 1000, MaxIgnored = 20;

    /// <summary>After agy's review: at most this many entries of one folder are looked at, so that a folder of a million does not hold the
    /// answer up.</summary>
    public const int MaxLooked = 1000;

    private const FileAttributes NotForChat = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint | FileAttributes.Offline;

    private static readonly EnumerationOptions All = new() { AttributesToSkip = 0, MatchType = MatchType.Simple, RecurseSubdirectories = false };

    private static readonly UTF8Encoding Strict = new(false, true);

    /// <summary>The Skills of these project folders, in the order of the folders, each by its folder name. A folder that is not there or
    /// cannot be read has none.</summary>
    public static ChatSkillList List(IReadOnlyList<RootInfo> roots, CancellationToken cancel = default)
    {
        var list = new List<ChatSkill>();
        bool more = false;
        foreach (var root in roots)
        {
            var (folders, cut) = Folders(root, cancel);
            more |= cut;
            foreach (var (name, path) in folders)
            {
                if (list.Count == MaxSkills) return new ChatSkillList(list, true);
                cancel.ThrowIfCancellationRequested();
                list.Add(Read(root, name, path, cancel).Skill);
            }
        }
        return new ChatSkillList(list, more);
    }

    /// <summary>One Skill's SKILL.md as text. <paramref name="folder"/> must be a name the folder lists, exactly.</summary>
    public static Result<(ChatSkill Skill, string Text)> Read(IReadOnlyList<RootInfo> roots, RootId root, string folder, CancellationToken cancel = default)
    {
        if (roots.FirstOrDefault(r => r.Id == root) is not { } at) return Result<(ChatSkill, string)>.Fail(LeafErrors.RegistryNotFound, "root");
        if (!Shown(folder) || SkillsFolder(at) is not { } skills || Entry(skills, folder, StringComparison.Ordinal) is not { IsFolder: true } entry)
            return Result<(ChatSkill, string)>.Fail(LeafErrors.RegistryNotFound, "skill");
        var (skill, text) = Read(at, folder, entry.Info.FullName, cancel);
        return text is null ? Result<(ChatSkill, string)>.Fail(LeafErrors.FileNameInvalid, skill.Why ?? "cannot_read") : Result<(ChatSkill, string)>.Success((skill, text));
    }

    /// <summary>.leaf\skills of a project folder, when both are ordinary folders.</summary>
    private static string? SkillsFolder(RootInfo root)
    {
        try
        {
            if (Entry(root.Path, Folder, StringComparison.OrdinalIgnoreCase) is not { IsFolder: true } leaf) return null;
            return Entry(leaf.Info.FullName, Skills, StringComparison.OrdinalIgnoreCase) is { IsFolder: true } skills ? skills.Info.FullName : null;
        }
        catch (Exception e) when (Unreadable(e)) { return null; }
    }

    /// <summary>The Skill folders of one project folder, by name; <c>Cut</c>: there were more entries than are looked at.</summary>
    private static (List<(string Name, string Path)> Found, bool Cut) Folders(RootInfo root, CancellationToken cancel)
    {
        var found = new List<(string, string)>();
        bool cut = false;
        if (SkillsFolder(root) is not { } skills) return (found, false);
        try
        {
            int looked = 0;
            foreach (var info in new DirectoryInfo(skills).EnumerateDirectories("*", All))
            {
                if (++looked > MaxLooked)
                {
                    cut = true;
                    break;
                }
                cancel.ThrowIfCancellationRequested();
                if ((info.Attributes & NotForChat) == 0 && Shown(info.Name)) found.Add((info.Name, info.FullName));
            }
        }
        catch (Exception e) when (Unreadable(e)) { return ([], false); }
        found.Sort((a, b) => string.CompareOrdinal(a.Item1, b.Item1));
        return (found, cut);
    }

    internal static bool Unreadable(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException;

    /// <summary>The entry of this name as the folder lists it, when it is an ordinary one (not hidden, not a link). The name has no wildcards
    /// (it was checked, or it is ours).</summary>
    internal static (bool IsFolder, FileSystemInfo Info)? Entry(string parent, string name, StringComparison compare)
    {
        if (!Directory.Exists(parent)) return null;
        foreach (var info in new DirectoryInfo(parent).EnumerateFileSystemInfos(name, All))
            if (string.Equals(info.Name, name, compare))
                return (info.Attributes & NotForChat) != 0 ? null : (info is DirectoryInfo, info);
        return null;
    }

    /// <summary>A name that can be used and shown as it is: a valid file name (no device name, no wildcard, no dot or space at its end),
    /// nothing invisible, not Leaf's own.</summary>
    internal static bool Shown(string name) => name.Length is > 0 and <= MaxName && Names.IsFileName(name) && ChatFiles.Readable(name) && name.IsNormalized()
        && !name.StartsWith(".leaf-", StringComparison.OrdinalIgnoreCase);

    private static (ChatSkill Skill, string? Text) Read(RootInfo root, string folder, string path, CancellationToken cancel)
    {
        var files = new List<ChatSkillFile>();
        (bool IsFolder, FileSystemInfo Info)? skillEntry;
        bool hiddenSkill;
        try
        {
            skillEntry = Entry(path, File, StringComparison.OrdinalIgnoreCase);
            hiddenSkill = skillEntry is null && new DirectoryInfo(path).EnumerateFiles(File, All).Any(f => string.Equals(f.Name, File, StringComparison.OrdinalIgnoreCase));
            int looked = 0;
            foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos("*", All))
            {
                if (++looked > MaxLooked || files.Count == MaxFiles) break;
                cancel.ThrowIfCancellationRequested();
                if (!string.Equals(info.Name, File, StringComparison.OrdinalIgnoreCase) && (info.Attributes & NotForChat) == 0 && Shown(info.Name))
                    files.Add(new ChatSkillFile(info.Name, info is FileInfo other ? other.Length : null));
            }
        }
        catch (Exception e) when (Unreadable(e)) { return (Skill(root, folder, 0, null, "cannot_read", files), null); }
        files.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        if (skillEntry is not { IsFolder: false, Info: FileInfo skillFile }) return (Skill(root, folder, 0, null, hiddenSkill ? "hidden" : "missing", files), null);
        if (skillFile.Length > MaxBytes) return (Skill(root, folder, skillFile.Length, null, "size", files), null);
        byte[] bytes;
        try
        {
            using var s = new FileStream(skillFile.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            // after agy's review: what was opened, not only what was listed; and never more than the limit, whatever its length says now
            if ((System.IO.File.GetAttributes(s.SafeFileHandle) & NotForChat) != 0) return (Skill(root, folder, 0, null, "hidden", files), null);
            var buffer = new byte[MaxBytes + 1];
            int read = 0;
            for (int n; read < buffer.Length && (n = s.Read(buffer, read, buffer.Length - read)) > 0;) read += n;
            if (read > MaxBytes) return (Skill(root, folder, read, null, "size", files), null);
            bytes = buffer[..read];
            // the folders on the way must still be ordinary ones now that it is read (S6.37: the moment between is not closed)
            if (!Ordinary(root, folder)) return (Skill(root, folder, 0, null, "hidden", files), null);
        }
        catch (Exception e) when (Unreadable(e)) { return (Skill(root, folder, 0, null, "cannot_read", files), null); }
        string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        string text;
        try { text = Strict.GetString(bytes); }
        catch (DecoderFallbackException) { return (Skill(root, folder, bytes.Length, sha, "encoding", files), null); }
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        // after agy's review: text, not a file with other control characters in it (the answer could not carry them)
        if (text.Any(ch => char.IsControl(ch) && ch is not ('\n' or '\r' or '\t'))) return (Skill(root, folder, bytes.Length, sha, "control", files), null);
        var (name, description, ignored) = Header(text);
        return (new ChatSkill(root.Id, folder, name ?? folder, description ?? "", bytes.Length, sha, null, ignored, files), text);
    }

    /// <summary>.leaf, skills, the Skill's folder and SKILL.md are still ordinary entries.</summary>
    private static bool Ordinary(RootInfo root, string folder) =>
        SkillsFolder(root) is { } skills && Entry(skills, folder, StringComparison.Ordinal) is { IsFolder: true } f && Entry(f.Info.FullName, File, StringComparison.OrdinalIgnoreCase) is { IsFolder: false };

    private static ChatSkill Skill(RootInfo root, string folder, long length, string? sha, string why, List<ChatSkillFile> files) =>
        new(root.Id, folder, folder, "", length, sha, why, [], files);

    /// <summary>S1 A: the lines between a first line "---" and the next "---", each "key: value". Only name and description are used; the
    /// names of the others are given back. A value that cannot be shown as it is (invisible or control characters) is not used either.
    /// Read line by line, only as far as the header goes.</summary>
    internal static (string? Name, string? Description, IReadOnlyList<string> Ignored) Header(string text)
    {
        int at = 0;
        string? Line()
        {
            if (at >= text.Length) return null;
            int end = text.IndexOf('\n', at);
            string line = end < 0 ? text[at..] : text[at..end];
            at = end < 0 ? text.Length : end + 1;
            return line.TrimEnd('\r');
        }
        if (Line() != "---") return (null, null, []);
        string? name = null, description = null;
        var ignored = new List<string>();
        for (string? line; (line = Line()) is not null;)
        {
            if (line == "---") return (name, description, ignored);
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || char.IsWhiteSpace(line[0])) continue;         // a list item or a continued value: part of the field before
            string key = line[..colon].Trim(), value = Unquote(line[(colon + 1)..].Trim());
            bool fits = ChatFiles.Readable(value);
            if (key == "name" && fits && value.Length is > 0 and <= MaxName) name = value;
            else if (key == "description" && fits && value.Length <= MaxDescription) description = value;
            else if (ignored.Count < MaxIgnored && key.Length <= 64 && ChatFiles.Readable(key) && !ignored.Contains(key)) ignored.Add(key);
        }
        return (null, null, []);            // no end: not a header
    }

    private static string Unquote(string v) => v.Length >= 2 && (v[0] == '"' && v[^1] == '"' || v[0] == '\'' && v[^1] == '\'') ? v[1..^1] : v;
}
