using System.Globalization;
using DuplexScanPDF.Notes.Edit;

namespace DuplexScanPDF.Notes.Markdown;

public sealed record MdTemplate(string Name, string Path);

/// <summary>LN2 (E8, E9 A): templates are the .md files in a notes folder's <c>Templates\</c>; the daily note is
/// <c>Daily\yyyy-MM-dd.md</c>. Variables as Leafnote's: <c>{{title}}</c>, <c>{{date}}</c> (yyyy-MM-dd), <c>{{time}}</c>
/// (HH:mm), <c>{{weekday}}</c> (the interface language's day name). Nothing is written unless the user asks.</summary>
public static class MdTemplates
{
    public const string Folder = "Templates", DailyFolder = "Daily", DailyTemplate = "每日筆記範本", DailyTemplateEn = "Daily note template";
    public const int MaxTemplates = 200;
    public const long MaxTemplateBytes = 1024 * 1024;

    public static string FolderOf(string root) => System.IO.Path.Combine(root, Folder);

    /// <summary>True when <paramref name="path"/> is inside a <c>Templates\</c> folder right under one of the roots.</summary>
    public static bool IsTemplate(string path, IEnumerable<string> roots)
    {
        string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) ?? "";
        return roots.Any(r => string.Equals(dir.TrimEnd('\\', '/'), System.IO.Path.GetFullPath(FolderOf(r)).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The templates of one notes folder, by name (at most <see cref="MaxTemplates"/>).</summary>
    public static IReadOnlyList<MdTemplate> List(string root)
    {
        string folder = FolderOf(root);
        if (!Directory.Exists(folder)) return [];
        try
        {
            return Directory.EnumerateFiles(folder, "*.md", SearchOption.TopDirectoryOnly)
                .Where(p => !System.IO.Path.GetFileName(p).StartsWith('.'))
                .Select(p => new MdTemplate(System.IO.Path.GetFileNameWithoutExtension(p), p))
                .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Take(MaxTemplates).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The template's text (UTF-8, at most 1 MB); null when it cannot be read as one.</summary>
    public static string? Read(string path)
    {
        try
        {
            byte[] bytes = SafeFiles.ReadBounded(path, MaxTemplateBytes);
            return MdParser.TryDecode(bytes, out string text, out _) ? text.Replace("\r\n", "\n", StringComparison.Ordinal) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    public static string Expand(string template, string title, DateTimeOffset now, CultureInfo culture) => template
        .Replace("{{title}}", title, StringComparison.OrdinalIgnoreCase)
        .Replace("{{date}}", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
        .Replace("{{time}}", now.ToString("HH:mm", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
        .Replace("{{weekday}}", culture.DateTimeFormat.GetDayName(now.DayOfWeek), StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------ E9 A: 建立範例範本 (only when the user presses it)
    /// <summary>Leaf's own starter templates (name, text): written by Leaf, not copied from Leafnote.</summary>
    public static IReadOnlyList<(string Name, string Text)> Starters(bool english) => english
        ?
        [
            (DailyTemplateEn, "---\ntags: [daily]\n---\n# {{date}} {{weekday}}\n\n## Today\n- [ ] \n\n## Notes\n\n"),
            ("Meeting template", "---\ntags: [meeting]\ndate: {{date}}\n---\n# {{title}}\n\n- Time: {{date}} {{time}}\n- People: \n\n## Points\n\n## To do\n- [ ] \n"),
            ("Reading template", "---\ntags: [reading]\n---\n# {{title}}\n\n- Source: \n- Read on: {{date}}\n\n## In short\n\n## Quotes\n> \n\n## My thoughts\n"),
        ]
        :
        [
            (DailyTemplate, "---\ntags: [每日]\n---\n# {{date}} {{weekday}}\n\n## 今天要做\n- [ ] \n\n## 記下來\n\n"),
            ("會議紀錄範本", "---\ntags: [會議]\ndate: {{date}}\n---\n# {{title}}\n\n- 時間：{{date}} {{time}}\n- 參加：\n\n## 重點\n\n## 待辦\n- [ ] \n"),
            ("閱讀筆記範本", "---\ntags: [閱讀]\n---\n# {{title}}\n\n- 來源：\n- 讀完：{{date}}\n\n## 一句話\n\n## 摘錄\n> \n\n## 我的想法\n"),
        ];

    /// <summary>Writes the starter templates that are not there yet (never replaces a file). Returns the files made.</summary>
    public static IReadOnlyList<string> CreateStarters(string root, bool english)
    {
        var made = new List<string>();
        foreach (var (name, text) in Starters(english))
        {
            var r = MdNoteFiles.Create(FolderOf(root), name, text);
            if (r.Ok && r.Path is not null) made.Add(r.Path);
        }
        return made;
    }

    // ------------------------------------------------------------ E8 A: 今日筆記
    public static string DailyPath(string folder, DateTimeOffset now) =>
        System.IO.Path.Combine(folder, DailyFolder, now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".md");

    /// <summary>Today's note: the one there is, or a new one from <c>Templates\每日筆記範本.md</c> (or <c>Daily note template.md</c>) (else only the date as
    /// its heading). Returns its path and whether it was made now; a failure returns the reason.</summary>
    public static (string? Path, bool Created, NewNoteResult? Problem) OpenOrCreateDaily(string folder, DateTimeOffset now, CultureInfo culture)
    {
        string path = DailyPath(folder, now);
        if (File.Exists(path)) return (path, false, null);
        string date = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string? template = Read(System.IO.Path.Combine(FolderOf(folder), DailyTemplate + ".md")) ?? Read(System.IO.Path.Combine(FolderOf(folder), DailyTemplateEn + ".md"));
        string text = template is not null ? Expand(template, date, now, culture) : "# " + date + "\n\n";
        var r = MdNoteFiles.Create(System.IO.Path.Combine(folder, DailyFolder), date, text);
        if (r.Ok) return (r.Path, true, null);
        return File.Exists(path) ? (path, false, null) : (null, false, r);
    }
}
