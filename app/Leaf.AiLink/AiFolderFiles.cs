using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Leaf.Bridge;

/// <summary>S6.LH5 (G2-G4 A): what the AI programs (S6.82, S6.83b) and Leaf Chat both do with the files of a folder they were given:
/// the checked path, a text file's lines, a folder's names, the version read and a change made of edits. Moved here as it was from
/// <see cref="AiLinkHost"/>, so that Leaf Chat keeps the same rules (no link, no secret's name, no forbidden folder, keys hidden). The
/// tool names in the messages are the AI programs'; Leaf Chat gives its own.</summary>
public static class AiFolderFiles
{
    /// <summary>Why it is not done; the message is for the program (or model).</summary>
    public sealed class Refused(string why) : Exception(why);

    /// <summary>The tool names a message names.</summary>
    public sealed record Names(string Scope = "leaf_scope", string Read = "leaf_read_file", string Summary = "leaf_file_summary");

    public static readonly Names Programs = new();

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Folders the 工作台 never writes in (as HumanWorkspaceFileService): the change could never be accepted.</summary>
    public static readonly IReadOnlySet<string> NotWritten = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", "bin", "obj" };

    public const string Secret = "Leaf Studio never gives this file (keys, passwords, .env, .git, its own folders).";

    /// <summary>A name never given: a secret's (keys, .env, .git), or one Windows would read without its trailing dot or space.</summary>
    public static bool Bad(string part) => AiLinkContract.Secret(part) || part.EndsWith(' ') || part.EndsWith('.') && part is not ("." or "..");

    private static IEnumerable<string> Parts(string full) => full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Skip(1);

    public static bool Under(string path, string folder, StringComparison how = StringComparison.OrdinalIgnoreCase)
    {
        string f = Path.TrimEndingDirectorySeparator(folder);
        if (string.Equals(path, f, how)) return true;
        return path.StartsWith(f.EndsWith(Path.DirectorySeparatorChar) ? f : f + Path.DirectorySeparatorChar, how);          // D:\ as a folder too
    }

    /// <summary>The folders never read, as given and as the disk names them.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static (IReadOnlyList<string> Given, IReadOnlyList<string> Real) Forbid(IEnumerable<string> forbidden)
    {
        IReadOnlyList<string> given = [.. forbidden.Where(f => f.Length > 0).Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f)))];
        return (given, [.. given.Select(f => AiRealPath.Of(f) ?? f)]);
    }

    /// <summary>A path git names (it may be gone already): inside one of the folders, no secret's name in it, not forbidden.</summary>
    public static bool Listed(string path, IReadOnlyList<string> folders, IReadOnlyList<string> forbidden)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return folders.Any(f => Under(full, f)) && !forbidden.Any(f => Under(full, f)) && !Parts(full).Any(Bad);
    }

    /// <summary>The path as the disk names it, when it is inside one of the folders, through no link, no secret's name and no forbidden
    /// folder. Codex, Copilot review: checked on the name as given and again on the disk's own name (8.3 names such as ENV~1, trailing
    /// dots, the real case), every part from the drive down.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static string Inside(string path, IReadOnlyList<string> folders, IReadOnlyList<string> forbidden, IReadOnlyList<string> forbiddenReal, bool file = false, Names? names = null)
    {
        names ??= Programs;
        if (path.Length > 1024 || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.IndexOf(':', 2) >= 0)
            throw new Refused("Give a full path inside a folder you may read (" + names.Scope + ").");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string? root = folders.FirstOrDefault(f => Under(full, f));
        if (root is null) throw new Refused("Not yours to read: " + path + ". Ask " + names.Scope + " what you may read.");
        if (forbidden.Any(f => Under(full, f)))
            throw new Refused("Leaf Studio never gives this folder.");
        if (path.Split('\\', '/').Any(p => p is ".." or ".") || Parts(full).Any(Bad)) throw new Refused(Secret);
        // no link from the given folder down (a link could lead anywhere)
        string rest = Path.GetRelativePath(root, full), at = root;
        if (new DirectoryInfo(root) is { Exists: true } top && top.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new Refused("The folder is a link: Leaf Studio does not follow links.");
        if (rest != ".")
            foreach (string part in rest.Split(Path.DirectorySeparatorChar))
            {
                at = Path.Combine(at, part);
                if ((File.Exists(at) || Directory.Exists(at)) && File.GetAttributes(at).HasFlag(FileAttributes.ReparsePoint)) throw new Refused("A link: Leaf Studio does not follow links.");
            }
        if (file && !File.Exists(full)) throw new Refused("No such file: " + path);
        if (!File.Exists(full) && !Directory.Exists(full)) throw new Refused("No such file or folder: " + path);
        // the disk's own names, compared with case: a folder may be set to tell "Work" from "work"
        string real = AiRealPath.Of(full) ?? throw new Refused("Leaf Studio could not open it.");
        string realRoot = AiRealPath.Of(root) ?? throw new Refused("Leaf Studio could not open the folder you were given.");
        if (!Under(real, realRoot, StringComparison.Ordinal)) throw new Refused("Not yours to read: " + path + ". Ask " + names.Scope + " what you may read.");
        if (forbiddenReal.Any(f => Under(real, f)) || Parts(real).Any(Bad)) throw new Refused(Secret);
        return real;
    }

    /// <summary>The checked path still leads where it led (not swapped for a link while it was read).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static void Same(string real)
    {
        if (!string.Equals(AiRealPath.Of(real), real, StringComparison.Ordinal)) throw new Refused("It changed while Leaf Studio read it: try again.");
    }

    /// <summary>What a piece of text costs in the answer: its UTF-8 bytes, and more for what JSON writes as an escape (Codex review:
    /// the limits are bytes, and the answer must stay under the pipe's line limit).</summary>
    public static int Cost(char c) => c < 0x80 ? (c is '"' or '\\' || c < 0x20 ? 6 : 1) : c is >= '\ud800' and <= '\udfff' ? 2 : c < 0x800 ? 2 : 3;

    public static int Cost(string s)
    {
        int n = 0;
        foreach (char c in s) n += Cost(c);
        return n;
    }

    public static string Cut(string text, int most)
    {
        int n = 0;
        for (int i = 0; i < text.Length; i++)
            if ((n += Cost(text[i])) > most)
            {
                if (i > 0 && char.IsHighSurrogate(text[i - 1])) i--;
                return text[..i] + "\n(cut: more than " + most + " bytes)";
            }
        return text;
    }

    /// <summary>A folder's names (folders first), at most <paramref name="most"/>: no secret's name, no link, nothing forbidden;
    /// <paramref name="skip"/>: names left out as well.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static string List(string folder, IReadOnlyList<string> forbidden, int most = AiLinkContract.MostListed, IReadOnlySet<string>? skip = null)
    {
        var sb = new StringBuilder(folder).AppendLine();
        int n = 0;
        foreach (var e in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }).OrderBy(e => e is FileInfo).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (Bad(e.Name) || e.Attributes.HasFlag(FileAttributes.ReparsePoint) || forbidden.Any(f => Under(e.FullName, f))) continue;
            if (skip is not null && e is DirectoryInfo && skip.Contains(e.Name)) continue;
            if (++n > most)
            {
                sb.AppendLine("(more not listed)");
                break;
            }
            sb.Append(e is DirectoryInfo ? "  [folder] " : "  ").Append(e.Name);
            if (e is FileInfo fi) sb.Append("  ").Append(fi.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(" bytes");
            sb.AppendLine();
        }
        Same(folder);          // the folder was not swapped for a link while it was listed
        return sb.ToString();
    }

    /// <summary>Lines of a text file. Private keys are hidden over the whole file (a block that started before the first line asked
    /// stays hidden); a line longer than the limit is cut, not skipped for ever. <paramref name="largest"/>: the file's size limit;
    /// <paramref name="most"/>: the answer's.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static string ReadText(string file, int start, int? lines, Names? names = null, long largest = AiLinkContract.MaxFileToRead, int most = AiLinkContract.MaxRead)
    {
        names ??= Programs;
        var info = new FileInfo(file);
        if (info.Length > largest) throw new Refused("Too large to read as text (" + info.Length + " bytes): use " + names.Summary + ".");
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (!string.Equals(AiRealPath.Of(stream.SafeFileHandle), file, StringComparison.Ordinal)) throw new Refused("It changed while Leaf Studio read it: try again.");
        byte[] head = new byte[(int)Math.Min(info.Length, 8192)];
        int got = stream.Read(head, 0, head.Length);
        if (!AiLinkContract.Utf16(head.AsSpan(0, got)) && Array.IndexOf(head, (byte)0, 0, got) >= 0) throw new Refused("Not a text file: use " + names.Summary + ".");
        stream.Position = 0;
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var sb = new StringBuilder();
        int n = 0, shown = 0, cost = 0, from = Math.Max(1, start), count = Math.Clamp(lines ?? int.MaxValue, 1, 20000);
        bool cut = false, inKey = false;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            bool begins = AiLinkContract.KeyBegins(line), ends = AiLinkContract.KeyEnds(line);
            string said = inKey || begins || ends ? AiLinkContract.Hidden : line;
            if (begins) inKey = true;
            if (ends) inKey = false;
            if (++n < from) continue;
            if (shown >= count) { cut = true; break; }
            int c = Cost(said) + 1;
            if (cost + c > most)
            {
                cut = true;
                if (shown == 0)
                {
                    sb.Append(Cut(said, most - 200)).Append(" (this line is longer than " + most + " bytes: only its start)\n");
                    shown = 1;
                }
                break;
            }
            sb.Append(said).Append('\n');
            cost += c;
            shown++;
        }
        // S6.83b: what a proposal needs to know which version was read
        stream.Position = 0;
        string sha = Convert.ToHexString(SHA256.HashData(stream));
        string head2 = file + " (lines " + from + "–" + (from + shown - 1) + (cut ? "; more: use startLine " + (from + shown) : "; the end") + "; sha256 " + sha + ")\n";
        return head2 + sb;
    }

    /// <summary>A file as it is now, for a change: UTF-8 text, its line ends and its version (SHA-256, hex), which must be
    /// <paramref name="baseStamp"/> (the version read). <paramref name="largest"/>: what a changed file may be.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static (string Text, string Eol, string Stamp) Current(string real, string? baseStamp, Names? names = null, int largest = AiLinkContract.MaxProposed)
    {
        names ??= Programs;
        var info = new FileInfo(real);
        if (info.Length > 4L * largest) throw new Refused("Too large: Leaf Studio takes changes of files up to " + largest / 1024 + " KB.");
        byte[] bytes = File.ReadAllBytes(real);
        Same(real);
        string stamp = Convert.ToHexString(SHA256.HashData(bytes));
        if (baseStamp is null || !string.Equals(baseStamp, stamp, StringComparison.OrdinalIgnoreCase))
            throw new Refused("The file is not as you read it" + (baseStamp is null ? " (base_sha256 is missing)" : "") + ": read it again with " + names.Read + " and give its sha256.");
        if (Array.IndexOf(bytes, (byte)0) >= 0) throw new Refused("Leaf Studio only changes UTF-8 text files.");
        int skip = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
        string text;
        try { text = StrictUtf8.GetString(bytes, skip, bytes.Length - skip); }
        catch (DecoderFallbackException) { throw new Refused("Leaf Studio only changes UTF-8 text files."); }
        return (text, text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n", stamp);
    }

    /// <summary>The file after the change: the whole of it (<paramref name="content"/>) or <paramref name="edits"/> (old once, new),
    /// in the file's line ends. <paramref name="text"/>: the file now ("" for a new one).</summary>
    public static string After(string text, string eol, bool exists, string? content, JsonArray? edits, Names? names = null, int largest = AiLinkContract.MaxProposed)
    {
        names ??= Programs;
        string Norm(string s)
        {
            s = s.Replace("\r\n", "\n", StringComparison.Ordinal);
            return eol == "\r\n" ? s.Replace("\n", "\r\n", StringComparison.Ordinal) : s;
        }
        string after;
        if (content is not null)
        {
            // Leaf Studio hid parts of it from the program: the whole file from the program would lose them
            if (exists && AiLinkContract.Mask(text) != text) throw new Refused("Leaf Studio hid parts of this file from you: propose edits, not the whole file.");
            after = Norm(content);
        }
        else
        {
            after = text;
            int n = 0;
            foreach (var e in edits!)
            {
                n++;
                if (e is not JsonObject o || o["old"] is not JsonValue ov || !ov.TryGetValue<string>(out var old) || o["new"] is not JsonValue nv || !nv.TryGetValue<string>(out var @new))
                    throw new Refused("Edit " + n + ": give old and new.");
                if (old.Length == 0) throw new Refused("Edit " + n + ": old is empty.");
                string from = Norm(old), to = Norm(@new);
                int at = after.IndexOf(from, StringComparison.Ordinal);
                if (at < 0) throw new Refused("Edit " + n + ": old is not in the file" + (old.Contains(AiLinkContract.Hidden, StringComparison.Ordinal) ? " (" + AiLinkContract.Hidden + " stands for something hidden: leave it out)" : "") + ". Read it again.");
                if (after.IndexOf(from, at + 1, StringComparison.Ordinal) >= 0) throw new Refused("Edit " + n + ": old is in the file more than once: give more of the text around it.");
                after = after[..at] + to + after[(at + from.Length)..];
            }
        }
        // what was hidden from it cannot come back as the word that hid it
        if (CountOf(after, AiLinkContract.Hidden) > CountOf(text, AiLinkContract.Hidden))
            throw new Refused(AiLinkContract.Hidden + " stands for something Leaf Studio hid from you: it cannot be written. Leave it out of your change.");
        if (exists && after == text) throw new Refused("This changes nothing.");
        int size;
        try { size = StrictUtf8.GetByteCount(after); }
        catch (EncoderFallbackException) { throw new Refused("The text has letters that cannot be written as UTF-8."); }
        if (size > largest) throw new Refused("Too large: a changed file may have at most " + largest / 1024 + " KB.");
        return after;
    }

    private static int CountOf(string text, string word)
    {
        int n = 0;
        for (int at = text.IndexOf(word, StringComparison.Ordinal); at >= 0; at = text.IndexOf(word, at + word.Length, StringComparison.Ordinal)) n++;
        return n;
    }
}
