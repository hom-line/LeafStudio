using System.Collections.ObjectModel;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Links;
using DuplexScanPDF.Notes.Markdown;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>One line of the source editor's list: what it shows and what replaces the typed part
/// (<see cref="Caret"/> is where the cursor goes in <see cref="Insert"/>).</summary>
public sealed class MdCompletionItem : NotesViewModelBase
{
    private bool _selected;
    public required string Label { get; init; }
    public string HintText { get; init; } = "";
    public bool HasHint => HintText.Length > 0;
    public required string Insert { get; init; }
    public int Caret { get; init; } = -1;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
}

public enum MdCompletionKind { None, Link, Heading, Block, Tag, Command }

/// <summary>LN2 (E5 A): what is being typed at the cursor of the source editor and the list for it:
/// <c>[[</c> notes and aliases (.md and .tnote), <c>[[X#</c> X's headings, <c>[[X^</c> X's blocks (.md), <c>#</c> the tags
/// there are, <c>/</c> at a line start or after a space the insert commands. At most 8 lines.</summary>
public sealed class MdCompletion : NotesViewModelBase
{
    public const int Max = 8;
    private readonly Func<IReadOnlyList<NoteIndexEntry>> _entries;
    private readonly Func<NoteIndexEntry?> _self;
    private readonly Func<string, string> _tx;
    private int _selected;

    public MdCompletion(Func<IReadOnlyList<NoteIndexEntry>> entries, Func<NoteIndexEntry?> self, Func<string, string> tx)
    {
        _entries = entries;
        _self = self;
        _tx = tx;
    }

    public ObservableCollection<MdCompletionItem> Items { get; } = [];
    public bool IsOpen => Items.Count > 0;
    public MdCompletionKind Kind { get; private set; }
    /// <summary>Start and length of the typed part the chosen line replaces.</summary>
    public int ReplaceStart { get; private set; }
    public int ReplaceLength { get; private set; }

    /// <summary>The commands of <c>/</c>: name, text (| is where the cursor goes).</summary>
    public static readonly IReadOnlyList<(string Name, string Text)> Commands =
    [
        ("h1", "# |"), ("h2", "## |"), ("h3", "### |"), ("todo", "- [ ] |"), ("callout", "> [!note] |\n> "),
        ("tip", "> [!tip] |\n> "), ("warning", "> [!warning] |\n> "), ("table", "| | |\n| --- | --- |\n| | |"),
        ("code", "```\n|\n```"), ("math", "$$\n|\n$$"), ("mermaid", "```mermaid\n|\n```"), ("date", "{date}|"), ("divider", "---\n|"),
    ];

    /// <summary>Look at the text before the cursor; fills or empties <see cref="Items"/>.</summary>
    public void Update(string text, int caret, DateTimeOffset now)
    {
        Items.Clear();
        Kind = MdCompletionKind.None;
        if (caret < 0 || caret > text.Length) { Done(); return; }
        int lineStart = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        string before = text[lineStart..caret];
        if (InsideCode(text, caret)) { Done(); return; }
        int open = before.LastIndexOf("[[", StringComparison.Ordinal);
        if (open >= 0 && before.IndexOf("]]", open, StringComparison.Ordinal) < 0)
        {
            string typed = before[(open + 2)..];
            if (typed.Length <= 100 && typed.IndexOfAny(['[', ']']) < 0)
            {
                ReplaceStart = lineStart + open + 2;
                ReplaceLength = typed.Length;
                bool closed = text.AsSpan(caret).StartsWith("]]");
                FillLinks(typed, closed);
                Done();
                return;
            }
        }
        int hash = before.LastIndexOf('#');
        if (hash >= 0 && (hash == 0 || char.IsWhiteSpace(before[hash - 1])))
        {
            string typed = before[(hash + 1)..];
            if (typed.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '/'))
            {
                ReplaceStart = lineStart + hash + 1;
                ReplaceLength = typed.Length;
                FillTags(typed);
                Done();
                return;
            }
        }
        int slash = before.LastIndexOf('/');
        if (slash >= 0 && (slash == 0 || char.IsWhiteSpace(before[slash - 1])))
        {
            string typed = before[(slash + 1)..];
            if (typed.Length <= 10 && typed.All(char.IsAsciiLetterOrDigit))
            {
                ReplaceStart = lineStart + slash;
                ReplaceLength = typed.Length + 1;
                Kind = MdCompletionKind.Command;
                foreach (var (name, body) in Commands.Where(c => c.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).Take(Max))
                {
                    string insert = body.Replace("{date}", now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
                    int at = insert.IndexOf('|', StringComparison.Ordinal);
                    Items.Add(new MdCompletionItem { Label = "/" + name, HintText = _tx("md.command." + name), Insert = insert.Remove(at, 1), Caret = at, Language = Language });
                }
            }
        }
        Done();
    }

    private void FillLinks(string typed, bool closed)
    {
        string end = closed ? "" : "]]";
        var entries = _entries();
        var self = _self();
        int hash = typed.IndexOf('#'), caret = typed.IndexOf('^');
        if (hash > 0 || caret > 0)
        {
            bool heading = hash > 0 && (caret < 0 || hash < caret);
            int at = heading ? hash : caret;
            string target = typed[..at], query = typed[(at + 1)..];
            var note = Find(entries, target);
            if (note is null || (!heading && !note.IsMarkdownNote)) return;
            Kind = heading ? MdCompletionKind.Heading : MdCompletionKind.Block;
            IReadOnlyList<string> names;
            try
            {
                if (!note.IsMarkdownNote) names = [];
                else
                {
                    var doc = MdParser.Load(note.Path);
                    names = heading ? doc.Headings.Select(h => h.Text).ToList() : doc.Blocks;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { names = []; }
            foreach (string n in names.Where(n => n.Contains(query, StringComparison.OrdinalIgnoreCase)).Distinct().Take(Max))
            {
                string insert = target + (heading ? "#" : "^") + n + end;
                Items.Add(new MdCompletionItem { Label = (heading ? "# " : "^") + n, HintText = note.Title, Insert = insert, Caret = insert.Length + (closed ? 2 : 0), Language = Language });
            }
            return;
        }
        Kind = MdCompletionKind.Link;
        var found = TitleSuggestions.Find(entries.Where(e => self is null || e.Path != self.Path), typed, Max);
        var seen = new HashSet<string>(WikiLinks.TitleComparer);
        foreach (var s in found)
        {
            if (!seen.Add(s.Title)) continue;
            string hint = s.Ambiguous ? Path.GetFileName(s.Path) : Path.GetExtension(s.Path) == ".md" ? "Markdown" : "";
            string insert = s.Title + end;
            Items.Add(new MdCompletionItem { Label = s.Title, HintText = hint, Insert = insert, Caret = insert.Length + (closed ? 2 : 0), Language = Language });
        }
        if (Items.Count >= Max || typed.Length == 0) return;
        foreach (var e in entries.Where(e => e.IsLinkedNote && (self is null || e.Path != self.Path)))
            foreach (string a in e.Aliases.Where(a => a.Contains(typed, StringComparison.OrdinalIgnoreCase)))
            {
                if (Items.Count >= Max || !seen.Add(a)) continue;
                string insert = a + end;
                Items.Add(new MdCompletionItem { Label = a, HintText = _tx("md.complete.alias_of") + e.Title, Insert = insert, Caret = insert.Length + (closed ? 2 : 0), Language = Language });
            }
    }

    private static NoteIndexEntry? Find(IReadOnlyList<NoteIndexEntry> entries, string target)
    {
        string t = WikiLinks.NormalizeTitle(target);
        return entries.FirstOrDefault(e => e.IsLinkedNote && (WikiLinks.TitleComparer.Equals(WikiLinks.NormalizeTitle(e.Title), t) || e.Aliases.Any(a => WikiLinks.TitleComparer.Equals(a, t))));
    }

    private void FillTags(string typed)
    {
        Kind = MdCompletionKind.Tag;
        var tags = _entries().Where(e => e.IsLinkedNote).SelectMany(e => e.Tags)
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase).Select(g => (Tag: g.Key, Count: g.Count()))
            .Where(t => t.Tag.Contains(typed, StringComparison.OrdinalIgnoreCase) && !string.Equals(t.Tag, typed, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.Tag.StartsWith(typed, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenByDescending(t => t.Count).ThenBy(t => t.Tag, StringComparer.OrdinalIgnoreCase)
            .Take(Max);
        foreach (var (tag, count) in tags)
            Items.Add(new MdCompletionItem { Label = "#" + tag, HintText = count.ToString(System.Globalization.CultureInfo.InvariantCulture), Insert = tag + " ", Caret = tag.Length + 1, Language = Language });
    }

    private static bool InsideCode(string text, int caret)
    {
        foreach (var (s, e) in MdText.CodeRanges(text)) if (caret > s && caret <= e && !(caret == e && e > 0 && text[e - 1] == '`')) return true;
        return false;
    }

    private void Done()
    {
        _selected = 0;
        for (int i = 0; i < Items.Count; i++) Items[i].IsSelected = i == 0;
        Raise(nameof(IsOpen));
    }

    public void Close() { if (Items.Count == 0) return; Items.Clear(); Kind = MdCompletionKind.None; Raise(nameof(IsOpen)); }

    public void Move(int by)
    {
        if (Items.Count == 0) return;
        _selected = (_selected + by + Items.Count) % Items.Count;
        for (int i = 0; i < Items.Count; i++) Items[i].IsSelected = i == _selected;
    }

    public MdCompletionItem? Selected => Items.Count == 0 ? null : Items[Math.Clamp(_selected, 0, Items.Count - 1)];

    /// <summary>The new text and cursor after choosing <paramref name="item"/>.</summary>
    public (string Text, int Caret) Apply(string text, MdCompletionItem item)
    {
        int start = Math.Clamp(ReplaceStart, 0, text.Length), length = Math.Clamp(ReplaceLength, 0, text.Length - start);
        string result = text[..start] + item.Insert + text[(start + length)..];
        int caret = start + (item.Caret >= 0 ? Math.Min(item.Caret, item.Insert.Length + 2) : item.Insert.Length);
        Close();
        return (result, Math.Min(caret, result.Length));
    }

    protected override void OnLanguageChanged() { foreach (var i in Items) i.Language = Language; }
}
