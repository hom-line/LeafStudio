using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.UI.Preview;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>One card of "所有筆記".</summary>
public sealed class NoteCardViewModel : NotesViewModelBase
{
    private PagePreviewModel? _preview;
    private string? _problem;
    private string? _problemKey;
    private object?[] _problemArgs = [];
    private readonly DateTimeOffset _now;

    public NoteCardViewModel(NoteIndexEntry entry, DateTimeOffset now)
    {
        Entry = entry;
        _now = now;
    }

    /// <summary>S6.29 (F1 A): a 文件筆記. Its entry only holds what the card shows; it is in no index.</summary>
    public NoteCardViewModel(ProjectNote note, DateTimeOffset now) : this(new NoteIndexEntry
    {
        Path = "document:" + note.Id.ToString("N"), Kind = DocumentKind, Root = "", Title = note.Title, ModifiedUtc = note.Modified,
        PreviewText = note.Preview, Status = DocumentKind,
    }, now) => Document = note;

    public const string DocumentKind = "document";
    public ProjectNote? Document { get; }
    private bool _mixed;
    /// <summary>There are 文件筆記 in the list too, so a handwritten one says what it is.</summary>
    public bool Mixed
    {
        get => _mixed;
        set { if (Set(ref _mixed, value)) { Raise(nameof(KindLabel)); Raise(nameof(HasKindLabel)); Raise(nameof(StatusLabel)); Raise(nameof(AccessibleName)); } }
    }

    public NoteIndexEntry Entry { get; }
    public string Title => Entry.Title.Length > 0 ? Entry.Title : Tx("card.title.empty");
    public string TimeText => NotesText.Time(Language, Entry.ModifiedUtc, _now);
    public bool HasRecording => Entry.HasRecording;
    public bool HasPdf => Entry.HasPdf;
    public bool IsInvalid => Entry.Status.StartsWith("INVALID", StringComparison.Ordinal);
    public bool IsNote => Entry.IsVerifiedNote;
    public string KindLabel => Entry.Kind switch
    {
        ".tnote" => IsInvalid ? Tx("card.kind.invalid") : _mixed ? Tx("notes.filter.handwritten") : "",
        DocumentKind => Tx(Document!.Draft ? "card.kind.draft" : "notes.filter.document"),
        ".tncanvas" => Tx("card.kind.board"),
        ".canvas" => Tx("card.kind.external_board"),
        ".md" => IsTemplate ? Tx("card.kind.template") : Tx("card.kind.markdown"),          // LN2 (E9 A)
        ".txt" => Tx("card.kind.text"),
        ".tnpack" => Tx("card.kind.pack"),
        _ => Entry.Kind,
    };
    public bool HasKindLabel => KindLabel.Length > 0;
    /// <summary>LN2 (E9 A): a Markdown note in a notes folder's Templates\.</summary>
    public bool IsTemplate => Entry.Kind == ".md" && Entry.Root.Length > 0 && Markdown.MdTemplates.IsTemplate(Entry.Path, [Entry.Root]);
    public int LinkCount => Entry.Links.Count;
    public bool HasLinks => LinkCount > 0;
    public string LinkCountText => LinkCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string LinkText => LinkCount > 0 ? $"🔗 {LinkCount}" : "";
    public string PreviewText => IsInvalid ? Tx("card.preview.invalid") : Entry.BoardCards is { } cards && Entry.BoardLinks is { } links && IsEnglish
        ? TxCount("core.index.board_preview", cards, links) : Entry.IsMarkdownNote && Entry.Tags.Count > 0 ? MdPreview() : Entry.PreviewText;
    /// <summary>LN1: a Markdown note's preview with its first tags on the last line.</summary>
    private string MdPreview()
    {
        string tags = string.Join(" ", Entry.Tags.Take(5).Select(t => "#" + t)) + (Entry.Tags.Count > 5 ? " …" : "");
        return Entry.PreviewText.Length > 0 ? Entry.PreviewText + "\n" + tags : tags;
    }
    public bool HasPreviewText => PreviewText.Length > 0;
    /// <summary>Plain words for the list view; the raw index status stays in the tooltip.</summary>
    public string StatusLabel => IsInvalid ? Tx("card.status.invalid") : IsNote && !_mixed ? Tx("card.status.normal") : KindLabel.Length > 0 ? KindLabel : Tx("card.status.listed");
    public string PagesText => Entry.Pages > 0 ? TxCount("card.pages", Entry.Pages) : "";
    public string ProjectText => Document is { } d ? Tx("card.project", d.Project) : "";
    /// <summary>The card's lower right corner.</summary>
    public string PlaceText => Document is null ? PagesText : ProjectText;
    public string FolderText => Document is not null ? ProjectText : Path.GetDirectoryName(Entry.Path) ?? "";
    public string AccessibleName => Tx("card.accessible.base", Title, TimeText) + (HasRecording ? Tx("card.accessible.recording") : "") + (LinkCount > 0 ? TxCount("card.accessible.links", LinkCount) : "")
        + (Document is not null || _mixed && HasKindLabel ? Separator + KindLabel : "") + (Document is not null ? Separator + ProjectText : "");
    private string Separator => IsEnglish ? ", " : "，";

    // ------------------------------------------------------------ S6.83l (K9 A): the graph's group colour, details in ⋯
    private GraphCategoryInfo? _category;
    /// <summary>The note's group in the notes graph (its colour is the strip on the card's left); null for files that are
    /// not notes and for 文件筆記, which the graph does not show.</summary>
    public GraphCategoryInfo? Category
    {
        get => _category;
        set
        {
            if (Equals(_category?.Key, value?.Key) && _category?.Color == value?.Color && _category?.Label == value?.Label) return;
            _category = value;
            Raise(nameof(Category)); Raise(nameof(CategoryBrush)); Raise(nameof(HasCategory)); Raise(nameof(CategoryText)); Raise(nameof(DetailsTip));
        }
    }
    public bool HasCategory => _category is not null;
    public Avalonia.Media.IBrush CategoryBrush => _category is { } c ? new Avalonia.Media.SolidColorBrush(c.Color) : Avalonia.Media.Brushes.Transparent;
    public string CategoryText => _category is { } c ? Tx("card.category", c.Label) : "";
    public string LinksText => LinkCount > 0 ? TxCount("card.links", LinkCount) : "";
    /// <summary>The lines of ⋯ and of the card's tooltip: group, pages, links, where it is.</summary>
    public IReadOnlyList<string> DetailLines => new[] { CategoryText, PagesText, LinksText, Document is not null ? ProjectText : Tx("card.place", FolderText) }
        .Where(t => t.Length > 0).ToList();
    public string DetailsTip => string.Join("\n", DetailLines);

    /// <summary>First-page picture, filled in later by the background loader (only when the page has ink, pictures or a PDF).</summary>
    public PagePreviewModel? Preview
    {
        get => _preview;
        set { if (Set(ref _preview, value)) { Raise(nameof(ShowPicture)); Raise(nameof(ShowText)); } }
    }

    public bool ShowPicture => _preview?.HasVisuals == true;
    public bool ShowText => !ShowPicture && HasPreviewText;

    /// <summary>Set when the file changed after the scan (hash differs) or could not be loaded for the preview.</summary>
    public string? Problem
    {
        get => _problemKey is null ? _problem : Tx(_problemKey, _problemArgs);
        set { _problemKey = null; if (Set(ref _problem, value)) Raise(nameof(HasProblem)); }
    }
    public void SetProblem(string key, params object?[] args)
    {
        _problemKey = key; _problemArgs = args; _problem = Tx(key, args);
        Raise(nameof(Problem)); Raise(nameof(HasProblem));
    }
    public bool HasProblem => _problem is not null;

    internal static string FormatTime(DateTimeOffset? utc, DateTimeOffset now) => NotesText.Time(DuplexScanPDF.Dsp.ShellText.Zh, utc, now);
}

/// <summary>One row of the card grid (rows are virtualised; a row holds <c>Columns</c> cards).</summary>
public sealed class CardRow(IReadOnlyList<NoteCardViewModel> cards, int columns)
{
    public IReadOnlyList<NoteCardViewModel> Cards { get; } = cards;
    public int Columns { get; } = columns;
}
