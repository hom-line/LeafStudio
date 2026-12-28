using System.Security.Cryptography;
using System.Text;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace.Tests;

/// <summary>S6.39 WS110 (spec _handoff/S6_39_CHAT_SKILLS_SPEC_zh_TW.md, S1-S3 A): the Skills in a project folder, read only.</summary>
internal static partial class Program
{
    private static string SkillDir(string root, string name, string? text)
    {
        string dir = Path.Combine(root, ChatSkills.Folder, ChatSkills.Skills, name);
        Directory.CreateDirectory(dir);
        if (text is not null) File.WriteAllText(Path.Combine(dir, ChatSkills.File), text, new UTF8Encoding(false));
        return dir;
    }

    private static string SkillNames(ChatSkillList list) => string.Join(",", list.Skills.Select(s => s.Folder + (s.Why is { } why ? "!" + why : "")));

    private static void WS110ChatSkills()
    {
        var project = LeafIds.New<ProjectId>();
        string one = NewDir("skills-one"), two = NewDir("skills-two"), outside = NewDir("skills-outside");
        RootInfo Root(string path) => new(LeafIds.New<RootId>(), project, path, RootAccess.Read);
        RootInfo a = Root(one), b = Root(two);

        Eq(0, ChatSkills.List([a]).Skills.Count, "no .leaf folder");
        Eq(0, ChatSkills.List([Root(Path.Combine(one, "gone"))]).Skills.Count, "a project folder that is not there");

        string text = "---\nname: 摘要\ndescription: \"把來源整理成重點\"\nallowed-tools: Bash\nmodel: big\n---\n# 摘要\n先讀全部，再寫。\n";
        string summary = SkillDir(one, "summary", text);
        File.WriteAllText(Path.Combine(summary, "run.ps1"), "Remove-Item C:\\");
        Directory.CreateDirectory(Path.Combine(summary, "examples"));
        SkillDir(one, "plain", "\uFEFF沒有開頭的欄位。\n");
        SkillDir(one, "big", new string('x', ChatSkills.MaxBytes + 1));
        string latin = SkillDir(one, "latin1", null);
        File.WriteAllBytes(Path.Combine(latin, ChatSkills.File), [0x63, 0x61, 0x66, 0xE9, 0x0A]);
        SkillDir(one, "empty", null);
        var list = ChatSkills.List([a]);
        Eq("big!size,empty!missing,latin1!encoding,plain,summary", SkillNames(list), "every folder, by name, and why some cannot be read");
        True(!list.More, "not more than 50");
        var s = list.Skills.Single(x => x.Folder == "summary");
        Eq("摘要", s.Name, "the name of its header");
        Eq("把來源整理成重點", s.Description, "the description, without its quotes");
        Eq("allowed-tools,model", string.Join(",", s.Ignored), "other fields are not used, only named");
        Eq("examples:,run.ps1:" + new FileInfo(Path.Combine(summary, "run.ps1")).Length, string.Join(",", s.Files.Select(f => f.Name + ":" + f.Length)), "the other files: names and sizes only");
        Eq(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))), s.Sha256, "its SHA-256");
        var p = list.Skills.Single(x => x.Folder == "plain");
        True(p.Name == "plain" && p.Description == "" && p.Ignored.Count == 0, "no header: the folder's name");
        var (read, all) = Ok(ChatSkills.Read([a], a.Id, "summary"), "read");
        Eq(text, all, "its text, as it is");
        Eq(s.Sha256, read.Sha256, "the same file");
        Eq("沒有開頭的欄位。\n", Ok(ChatSkills.Read([a], a.Id, "plain"), "read").Text, "without the byte-order mark");
        Code(LeafErrors.FileNameInvalid, ChatSkills.Read([a], a.Id, "big"), "too large", "size");
        Code(LeafErrors.FileNameInvalid, ChatSkills.Read([a], a.Id, "latin1"), "not UTF-8", "encoding");
        Code(LeafErrors.RegistryNotFound, ChatSkills.Read([a], a.Id, "Summary"), "the name exactly", "skill");
        foreach (string bad in new[] { "..", "summary\\..\\plain", "../summary", "", "summary/" })
            Code(LeafErrors.RegistryNotFound, ChatSkills.Read([a], a.Id, bad), "not a name it lists: " + bad, "skill");
        Code(LeafErrors.RegistryNotFound, ChatSkills.Read([a, b], b.Id, "summary"), "another project folder", "skill");
        Code(LeafErrors.RegistryNotFound, ChatSkills.Read([a], LeafIds.New<RootId>(), "summary"), "a folder of no project", "root");

        // headers
        Eq((string?)null, ChatSkills.Header("---\nname: x\n").Name, "a header without its end is not one");
        Eq((string?)null, ChatSkills.Header("---\nname: a\u202Eb\n---\n").Name, "a name that turns the text around is not used");
        Eq("name", string.Join(",", ChatSkills.Header("---\nname: a\u202Eb\n---\n").Ignored), "and is named");
        Eq("d", ChatSkills.Header("---\r\nname: 'n'\r\ndescription: d\r\n---\r\n").Description, "Windows line ends");
        Eq("n", ChatSkills.Header("---\r\nname: 'n'\r\n  - list: item\r\n---\r\n").Name, "an indented line is not a field");

        // what may not be read: hidden, short names, links, invisible characters
        string hidden = SkillDir(one, "secret", "x");
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
        string hiddenFile = SkillDir(one, "hiddenfile", "x");
        File.SetAttributes(Path.Combine(hiddenFile, ChatSkills.File), FileAttributes.Hidden);
        SkillDir(one, "a\u200Bb", "x");
        SkillDir(outside, "far", "outside the project");
        Junction(Path.Combine(one, ChatSkills.Folder, ChatSkills.Skills, "linked"), Path.Combine(outside, ChatSkills.Folder, ChatSkills.Skills, "far"));
        string linkedFile = SkillDir(one, "linkedfile", null);
        Junction(Path.Combine(linkedFile, "inside"), outside);
        Eq("big!size,empty!missing,hiddenfile!hidden,latin1!encoding,linkedfile!missing,plain,summary", SkillNames(ChatSkills.List([a])),
            "no hidden folder, no link, no invisible name; a hidden SKILL.md is not read");
        Eq("", string.Join(",", ChatSkills.List([a]).Skills.Single(x => x.Folder == "linkedfile").Files.Select(f => f.Name)), "a link inside is not listed");
        foreach (string no in new[] { "secret", "linked", "a\u200Bb" })
            Code(LeafErrors.RegistryNotFound, ChatSkills.Read([a], a.Id, no), "cannot be read: " + no, "skill");
        Code(LeafErrors.FileNameInvalid, ChatSkills.Read([a], a.Id, "hiddenfile"), "a hidden SKILL.md", "hidden");
        SkillDir(one, "longskillname", "x");
        bool shorts = Directory.Exists(Path.Combine(one, ChatSkills.Folder, ChatSkills.Skills, "LONGSK~1"));
        Console.WriteLine("    short names on this drive: " + shorts);
        Code(LeafErrors.RegistryNotFound, ChatSkills.Read([a], a.Id, "LONGSK~1"), "Windows' short name", "skill");
        Ok(ChatSkills.Read([a], a.Id, "longskillname"), "its real name");

        // .leaf or skills itself a link or hidden: nothing
        SkillDir(outside, "x", "y");
        Directory.CreateDirectory(Path.Combine(two, ChatSkills.Folder));
        Junction(Path.Combine(two, ChatSkills.Folder, ChatSkills.Skills), Path.Combine(outside, ChatSkills.Folder, ChatSkills.Skills));
        Eq(0, ChatSkills.List([b]).Skills.Count, "skills is a link");
        string three = NewDir("skills-three");
        Junction(Path.Combine(three, ChatSkills.Folder), Path.Combine(outside, ChatSkills.Folder));
        Eq(0, ChatSkills.List([Root(three)]).Skills.Count, ".leaf is a link");
        string four = NewDir("skills-four");
        SkillDir(four, "ok", "x");
        Eq(1, ChatSkills.List([Root(four)]).Skills.Count, "an ordinary one");
        File.SetAttributes(Path.Combine(four, ChatSkills.Folder), FileAttributes.Hidden | FileAttributes.Directory);
        Eq(0, ChatSkills.List([Root(four)]).Skills.Count, ".leaf is hidden");

        // more than one project folder; at most 50
        string five = NewDir("skills-five");
        for (int i = 0; i < ChatSkills.MaxSkills + 3; i++) SkillDir(five, "s" + i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture), "x");
        var many = ChatSkills.List([a, Root(five)]);
        True(many.More && many.Skills.Count == ChatSkills.MaxSkills, "at most 50, and it says so");
        Eq(a.Id, many.Skills[0].Root, "the first folder first");

        // after agy's review: control characters, device names, many files, many folders
        string six = NewDir("skills-six");
        SkillDir(six, "ctl", "a\fb\n");
        SkillDir(six, "tab", "a\tb\r\n");
        string device = Path.Combine(six, ChatSkills.Folder, ChatSkills.Skills, "CON");
        Directory.CreateDirectory(@"\\?\" + device);
        File.WriteAllText(@"\\?\" + Path.Combine(device, ChatSkills.File), "x");
        string crowded = SkillDir(six, "crowded", "x");
        for (int i = 0; i < ChatSkills.MaxFiles + 5; i++) File.WriteAllText(Path.Combine(crowded, "f" + i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture) + ".txt"), "");
        var sixRoot = Root(six);
        var sixth = ChatSkills.List([sixRoot]);
        Eq("crowded,ctl!control,tab", SkillNames(sixth), "no device name; a file with control characters is not read; a tab is fine");
        Eq(ChatSkills.MaxFiles, sixth.Skills[0].Files.Count, "at most 20 other files");
        Code(LeafErrors.FileNameInvalid, ChatSkills.Read([sixRoot], sixRoot.Id, "ctl"), "control characters", "control");
        Code(LeafErrors.RegistryNotFound, ChatSkills.Read([sixRoot], sixRoot.Id, "CON"), "a device name", "skill");
        Directory.Delete(@"\\?\" + device, true);          // this test's own: a normal path cannot remove it
        foreach (string wild in new[] { "*", "c?l", "ctl." })
            Code(LeafErrors.RegistryNotFound, ChatSkills.Read([sixRoot], sixRoot.Id, wild), "not a pattern: " + wild, "skill");
        string seven = NewDir("skills-seven");
        for (int i = 0; i < ChatSkills.MaxLooked + 1; i++) Directory.CreateDirectory(Path.Combine(seven, ChatSkills.Folder, ChatSkills.Skills, "d" + i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture)));
        var crowd = ChatSkills.List([Root(seven)]);
        True(crowd.More && crowd.Skills.Count == ChatSkills.MaxSkills, "a folder with more than 1000: only some are looked at, and it says so");
        using (var stop = new CancellationTokenSource())
        {
            stop.Cancel();
            bool stopped = false;
            try { ChatSkills.List([Root(seven)], stop.Token); }
            catch (OperationCanceledException) { stopped = true; }
            True(stopped, "it can be stopped");
        }

        // nothing was written
        Eq(text, File.ReadAllText(Path.Combine(summary, ChatSkills.File)), "the file is as it was");
    }
}
