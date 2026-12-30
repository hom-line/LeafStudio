namespace Leaf.Workspace.Tests;

internal static partial class Program
{
    /// <summary>WS140 (VW2b, D14 A): a file found again by Windows' file number after 改名 and 搬移 on the same drive (a folder too);
    /// gone, or another number: not found; nothing is found on a network path; the tests' own answer is used when given.</summary>
    private static void WS140FindByNumber()
    {
        string dir = NewDir("ws140");
        string a = Path.Combine(dir, "a.txt");
        File.WriteAllText(a, "alpha");
        var id = FileIdentity.Of(a);
        True(id is not null, "NTFS: a file number");
        string b = Path.Combine(dir, "b.txt");
        File.Move(a, b);
        Eq(b, FileIdentity.Find(a, id!), "renamed: found");
        Directory.CreateDirectory(Path.Combine(dir, "in"));
        string c = Path.Combine(dir, "in", "c.txt");
        File.Move(b, c);
        Eq(c, FileIdentity.Find(a, id!), "moved: found");
        string folder = Path.Combine(dir, "f");
        Directory.CreateDirectory(folder);
        var fid = FileIdentity.Of(folder)!;
        Directory.Move(folder, Path.Combine(dir, "g"));
        Eq(Path.Combine(dir, "g"), FileIdentity.Find(folder, fid), "a folder too");
        File.Delete(c);
        Eq(null, FileIdentity.Find(a, id!), "gone: not found");
        Eq(null, FileIdentity.Find(a, id! with { Volume = "00000001" }), "another drive: not found");
        Eq(null, FileIdentity.Find(@"\\server\share\a.txt", id!), "a network path: not looked for");
        FileIdentity.PretendFind = (_, _) => @"C:\pretend.txt";
        try { Eq(@"C:\pretend.txt", FileIdentity.Find(a, id!), "the tests' own answer"); }
        finally { FileIdentity.PretendFind = null; }
    }
}
