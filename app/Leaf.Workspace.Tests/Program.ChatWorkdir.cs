using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace.Tests;

/// <summary>S6.40 WS111 (spec _handoff/S6_40_CHAT_WORKDIR_SPEC_zh_TW.md, W1 A): the folder handed to Leaf Chat's terminal, checked.</summary>
internal static partial class Program
{
    private static void WS111ChatWorkdir()
    {
        string dir = NewDir("workdir"), outside = NewDir("workdir-outside");
        var root = new RootInfo(LeafIds.New<RootId>(), LeafIds.New<ProjectId>(), dir, RootAccess.Read);
        Directory.CreateDirectory(Path.Combine(dir, "Reports", "2026"));
        Directory.CreateDirectory(Path.Combine(dir, "a long folder name"));
        File.WriteAllText(Path.Combine(dir, "Reports", "note.txt"), "x");
        string hidden = Path.Combine(dir, "hidden");
        Directory.CreateDirectory(hidden);
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
        Junction(Path.Combine(dir, "link"), outside);

        var self = Ok(ChatWorkdir.Check(root, ""), "the project folder");
        True(self.Path == dir && self.Relative == "", "itself");
        var deep = Ok(ChatWorkdir.Check(root, @"reports\2026"), "a folder in it");
        True(deep.Path == Path.Combine(dir, "Reports", "2026") && deep.Relative == @"Reports\2026", "by the names the folder lists: " + deep.Relative);

        Code(LeafErrors.RegistryNotFound, ChatWorkdir.Check(root, "hidden"), "hidden", "folder");
        Code(LeafErrors.RegistryNotFound, ChatWorkdir.Check(root, "link"), "a junction out of the project", "folder");
        Code(LeafErrors.RegistryNotFound, ChatWorkdir.Check(root, @"Reports\note.txt"), "a file", "folder");
        Code(LeafErrors.RegistryNotFound, ChatWorkdir.Check(root, "missing"), "not there", "folder");
        foreach (string bad in new[] { "..", @"Reports\..", ".", @"Reports\", @"\Reports", @"C:\Windows", "*", "Rep?rts", "CON", "Reports ", "a\u200Bb" })
            Code(LeafErrors.FileNameInvalid, ChatWorkdir.Check(root, bad), "not a name: " + bad, "name");
        Code(LeafErrors.FileNameInvalid, ChatWorkdir.Check(root, new string('a', ChatWorkdir.MaxRelative + 1)), "too long", "too_long");
        Code(LeafErrors.FileNameInvalid, ChatWorkdir.Check(root, string.Join('\\', Enumerable.Repeat("a", ChatWorkdir.MaxDepth + 1))), "too deep", "too_deep");
        if (Directory.Exists(Path.Combine(dir, "ALONGF~1")))           // when this drive makes short names
            Code(LeafErrors.RegistryNotFound, ChatWorkdir.Check(root, "ALONGF~1"), "Windows' short name", "folder");
        Eq(0, Directory.GetFiles(outside).Length + Directory.GetDirectories(outside).Length, "nothing written");
    }
}
