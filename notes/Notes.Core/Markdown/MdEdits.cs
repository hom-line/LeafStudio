using System.Text.RegularExpressions;
using DuplexScanPDF.Notes.Index;

namespace DuplexScanPDF.Notes.Markdown;

/// <summary>LN2: the small changes the Markdown screens make, each as a <see cref="MdTextJob"/> whose check allows only
/// that change (a task box, frontmatter fields, one mention made a link). They go through <see cref="MdNoteWriter"/>.</summary>
public static partial class MdEdits
{
    [GeneratedRegex(@"^(\s*(?:[-*+]|\d{1,9}[.)])\s+\[)([ xX])(\])", RegexOptions.CultureInvariant)]
    private static partial Regex TaskBox();

    /// <summary>Line <paramref name="line"/> (0-based) is a task (<c>- [ ]</c>, <c>1. [x]</c>…): true when it is done.</summary>
    public static bool? TaskState(string text, int line)
    {
        var lines = MdText.Lines(text);
        if (line < 0 || line >= lines.Count) return null;
        var m = TaskBox().Match(lines[line].Text);
        return m.Success ? m.Groups[2].Value != " " : null;
    }

    /// <summary>E4 A: tick or clear the task on line <paramref name="line"/>; null when that line is not a task. Only the
    /// one character between the brackets changes.</summary>
    public static string? ToggleTask(string text, int line)
    {
        var lines = MdText.Lines(text);
        if (line < 0 || line >= lines.Count) return null;
        var m = TaskBox().Match(lines[line].Text);
        if (!m.Success) return null;
        int at = lines[line].Start + m.Groups[2].Index;
        char now = text[at] == ' ' ? 'x' : ' ';
        return text[..at] + now + text[(at + 1)..];
    }

    /// <summary>The two texts differ in exactly one character, and it is a task box of that line.</summary>
    public static bool OnlyTaskToggled(string before, string after, int line)
    {
        if (before.Length != after.Length) return false;
        int diff = -1;
        for (int i = 0; i < before.Length; i++)
        {
            if (before[i] == after[i]) continue;
            if (diff >= 0) return false;
            diff = i;
        }
        if (diff < 0) return false;
        var lines = MdText.Lines(before);
        if (line < 0 || line >= lines.Count) return false;
        var m = TaskBox().Match(lines[line].Text);
        return m.Success && lines[line].Start + m.Groups[2].Index == diff && after[diff] is ' ' or 'x' or 'X';
    }

    public static MdTextJob ToggleTaskJob(NoteIndexEntry entry, int line) =>
        new(entry, text => ToggleTask(text, line), (before, after) => OnlyTaskToggled(before, after, line));

    /// <summary>LN3: as <see cref="ToggleTaskJob(NoteIndexEntry, int)"/>, but line <paramref name="line"/> must still read
    /// <paramref name="expected"/> (the line the 待辦 list showed); otherwise nothing is written (MD_TASK_MOVED).</summary>
    public static MdTextJob ToggleTaskJob(NoteIndexEntry entry, int line, string expected) =>
        new(entry, text =>
        {
            var lines = MdText.Lines(text);
            if (line < 0 || line >= lines.Count || !string.Equals(lines[line].Text, expected, StringComparison.Ordinal))
                throw new InvalidOperationException(TaskMoved);
            return ToggleTask(text, line);
        }, (before, after) => OnlyTaskToggled(before, after, line));

    public const string TaskMoved = "MD_TASK_MOVED";

    /// <summary>LN3 (T5 A): <paramref name="line"/> added as the last line (after a line break when the text does not
    /// end with one; the file's own line break).</summary>
    public static string AppendLine(string text, string line)
    {
        if (line.IndexOfAny(['\r', '\n']) >= 0) throw new ArgumentException("One line only.", nameof(line));
        string eol = MdText.LineEnding(text);
        string sep = text.Length == 0 || text.EndsWith('\n') ? "" : eol;
        return text + sep + line + eol;
    }

    public static bool OnlyLineAppended(string before, string after, string line) =>
        string.Equals(AppendLine(before, line), after, StringComparison.Ordinal);

    public static MdTextJob AppendLineJob(NoteIndexEntry entry, string line) =>
        new(entry, text => AppendLine(text, line), (before, after) => OnlyLineAppended(before, after, line));

    /// <summary>LN3 (T7, T9 A): the note's <c>status:</c>; "" (未分類) removes the key.</summary>
    public static MdTextJob SetStatusJob(NoteIndexEntry entry, string status) =>
        status.Trim().Length == 0 ? RemoveFieldJob(entry, "status") : SetFieldJob(entry, "status", status.Trim());

    /// <summary>E7 A: set a simple field.</summary>
    public static MdTextJob SetFieldJob(NoteIndexEntry entry, string key, string value) =>
        new(entry, text => MdFrontmatter.SetField(text, key, value), MdFrontmatter.OnlyFrontmatterChanged);

    /// <summary>E7 A: set a list field (tags, aliases…).</summary>
    public static MdTextJob SetListJob(NoteIndexEntry entry, string key, IReadOnlyList<string> values) =>
        new(entry, text => MdFrontmatter.SetList(text, key, values), MdFrontmatter.OnlyFrontmatterChanged);

    /// <summary>E7 A: remove a field.</summary>
    public static MdTextJob RemoveFieldJob(NoteIndexEntry entry, string key) =>
        new(entry, text => MdFrontmatter.RemoveField(text, key), MdFrontmatter.OnlyFrontmatterChanged);

    /// <summary>E11 A: the first place outside links, code and the frontmatter where <paramref name="name"/> stands as a
    /// word; -1 when there is none.</summary>
    public static int FindMention(string text, string name)
    {
        var doc = MdParser.Parse(text);
        var chars = text.ToCharArray();
        Blank(chars, 0, doc.BodyStart);
        foreach (var (s, e) in MdText.CodeRanges(text, doc.BodyStart)) Blank(chars, s, e);
        foreach (var l in doc.Links) Blank(chars, l.Index, l.Index + l.Length);
        return Links.UnlinkedMentions.IndexOfName(new string(chars), name);
    }

    /// <summary>E11 A: the mention at <paramref name="at"/> made a link: <c>[[title]]</c>, or <c>[[title|as written]]</c>
    /// when the text there is not the title itself (another case, an alias).</summary>
    public static string LinkAt(string text, int at, int length, string title)
    {
        string written = text.Substring(at, length);
        string link = string.Equals(written, title, StringComparison.Ordinal) ? "[[" + title + "]]" : "[[" + title + "|" + written + "]]";
        return text[..at] + link + text[(at + length)..];
    }

    /// <summary>Before and after are the same except that <paramref name="name"/> at one place became a link to
    /// <paramref name="title"/>.</summary>
    public static bool OnlyMentionLinked(string before, string after, string name, string title)
    {
        int at = FindMention(before, name);
        if (at < 0) return false;
        return string.Equals(LinkAt(before, at, name.Length, title), after, StringComparison.Ordinal);
    }

    public static MdTextJob LinkMentionJob(NoteIndexEntry entry, string name, string title) =>
        new(entry, text => FindMention(text, name) is var at and >= 0 ? LinkAt(text, at, name.Length, title) : null,
            (before, after) => OnlyMentionLinked(before, after, name, title));

    /// <summary>The note's own whole new text (the editor's 儲存): any change is the user's.</summary>
    public static MdTextJob WholeTextJob(NoteIndexEntry entry, string newText) =>
        new(entry, text => MatchLineEndings(newText, MdText.LineEnding(text)), (_, _) => true);

    /// <summary>M6 A: the line breaks of the file stay: in a CRLF file a lone LF typed in the editor becomes CRLF; line
    /// breaks that were already in the text are left as they are.</summary>
    public static string MatchLineEndings(string text, string eol)
    {
        if (eol != "\r\n" || !text.Contains('\n')) return text;
        var sb = new System.Text.StringBuilder(text.Length + 16);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' && (i == 0 || text[i - 1] != '\r')) sb.Append('\r');
            sb.Append(text[i]);
        }
        return sb.ToString();
    }

    private static void Blank(char[] chars, int from, int to)
    {
        for (int i = Math.Max(0, from); i < Math.Min(chars.Length, to); i++) if (chars[i] is not ('\n' or '\r')) chars[i] = ' ';
    }
}
