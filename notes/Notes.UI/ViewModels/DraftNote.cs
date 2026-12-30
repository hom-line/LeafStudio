using System.Globalization;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Links;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>S6.83l (K11, K12 A): a new text note that is written in before it is a file. One click opens it with the
/// caret in the text; its title is 「未命名筆記 12-26 16:30」 and then the first line typed, until the title is changed by
/// hand. Nothing is written while nothing is typed; leaving it (返回, another page, closing the window) with something
/// typed saves it without asking (into the folder 新增… uses), and a save that fails keeps it here with the reason.</summary>
public sealed class DraftNoteViewModel : NotesViewModelBase
{
    private readonly AllNotesViewModel _owner;
    private readonly DateTimeOffset _started;
    private string _title;
    private bool _titleByHand, _saving;
    private string _problem = "";
    private Task<bool>? _save;

    internal DraftNoteViewModel(AllNotesViewModel owner, DateTimeOffset started)
    {
        _owner = owner;
        _started = started;
        Language = owner.Language;
        _title = AutoTitle;
        Body = new EditPageViewModel(1, "", "", Suggest, _ => { }) { Language = Language };
        Body.Changed += BodyChanged;
        BackCommand = new RelayCommand(() => _ = _owner.LeaveDraftAsync());
        HandwriteCommand = new RelayCommand(() => _ = _owner.DraftToInkAsync(), () => !_saving && !_markdown);
        _markdown = owner.DraftKindIsMarkdown();
        KindNoteCommand = new RelayCommand(() => IsMarkdown = false);
        KindMarkdownCommand = new RelayCommand(() => IsMarkdown = true);
    }

    private bool _markdown;
    /// <summary>LN2 (E10 A): the new note is a Markdown file (.md) instead of a 手寫筆記 (.tnote); the choice is remembered.</summary>
    public bool IsMarkdown
    {
        get => _markdown;
        set
        {
            if (_markdown == value || Saved is not null) return;
            _markdown = value;
            _owner.RememberDraftKind(value);
            Raise(nameof(IsMarkdown)); Raise(nameof(IsNoteKind));
            HandwriteCommand.NotifyCanExecuteChanged();
        }
    }
    public bool IsNoteKind => !_markdown;
    public RelayCommand KindNoteCommand { get; }
    public RelayCommand KindMarkdownCommand { get; }

    /// <summary>The page's text, with the same [[ completion and code boxes as editing a note.</summary>
    public EditPageViewModel Body { get; }
    public RelayCommand BackCommand { get; }
    public RelayCommand HandwriteCommand { get; }
    public string Folder => _owner.ImportTargetFolder;
    public string FolderText => Tx("draft.folder", Folder);

    /// <summary>「未命名筆記 MM-dd HH:mm」 at the time it was opened.</summary>
    public string AutoTitle => Tx("draft.title.auto", _started.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture));

    /// <summary>Set from the title box: from then on the first line no longer changes it.</summary>
    public string Title
    {
        get => _title;
        set
        {
            value ??= "";
            if (value == _title) return;
            _titleByHand = true;
            _title = value;
            Raise(nameof(Title)); Raise(nameof(HasText)); Raise(nameof(TitleByHand));
        }
    }
    public bool TitleByHand => _titleByHand;

    /// <summary>Something was typed (text, or a title of its own): leaving keeps it.</summary>
    public bool HasText => Body.Text.Trim().Length > 0 || _titleByHand && _title.Trim().Length > 0;
    public bool IsSaving { get => _saving; private set { if (Set(ref _saving, value)) HandwriteCommand.NotifyCanExecuteChanged(); } }
    public string Problem { get => _problem; private set { if (Set(ref _problem, value)) Raise(nameof(HasProblem)); } }
    public bool HasProblem => _problem.Length > 0;
    /// <summary>What the save made (null until it is saved).</summary>
    public NewNoteResult? Saved { get; private set; }

    private void BodyChanged()
    {
        Problem = "";
        if (!_titleByHand)
        {
            string first = FirstLine(Body.Text);
            string now = first.Length > 0 ? first : AutoTitle;
            if (now != _title) { _title = now; Raise(nameof(Title)); }
        }
        Raise(nameof(HasText));
    }

    /// <summary>The first line with words, as a title a [[link]] can use (no [ ] | and not a ``` line), at most 80 characters.</summary>
    public static string FirstLine(string text)
    {
        bool code = false;
        foreach (string raw in text.Replace("\r", "").Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("```", StringComparison.Ordinal)) { code = !code; continue; }          // a code box is not a title
            if (code) continue;
            line = line.TrimStart('#', ' ', '\t', '-', '*', '>').Trim();
            line = string.Concat(line.Select(ch => ch is '[' or ']' or '|' ? ' ' : ch));
            line = WikiLinks.NormalizeTitle(line);
            if (line.Length == 0) continue;
            return line.Length > 80 ? line[..80].TrimEnd() : line;
        }
        return "";
    }

    /// <summary>The title the file gets: the one shown, made usable; else 「未命名筆記 …」.</summary>
    internal string TitleToSave()
    {
        string t = WikiLinks.NormalizeTitle(string.Concat(_title.Select(ch => ch is '[' or ']' or '|' or '\n' or '\r' ? ' ' : ch)));
        return t.Length > 0 && WikiLinks.IsLinkableTitle(t) ? t : AutoTitle;
    }

    /// <summary>Writes the note once (again after a failure); true when it is saved or there is nothing to keep.
    /// <paramref name="evenEmpty"/>: also when nothing is typed (手寫 needs a file).</summary>
    internal Task<bool> SaveAsync(bool evenEmpty = false)
    {
        if (Saved is { Ok: true }) return Task.FromResult(true);
        if (!evenEmpty && !HasText) return Task.FromResult(true);
        return _save ??= Write();
    }

    private async Task<bool> Write()
    {
        IsSaving = true;
        Problem = "";
        try
        {
            string folder = Folder, title = TitleToSave(), text = Body.Text;
            bool md = _markdown;
            var made = await Task.Run(() => md ? Markdown.MdNoteFiles.Create(folder, Markdown.MdNoteFiles.FileTitle(title), text) : NewNote.Create(folder, title, text));
            if (!made.Ok)
            {
                Problem = Tx("draft.failed", TxMessage(made.Text, made.Message));
                return false;
            }
            Saved = made;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            Problem = Tx("draft.failed", ex.Message);
            return false;
        }
        finally
        {
            _save = null;
            IsSaving = false;
        }
    }

    /// <summary>The [[ list: titles of the notes there are (the new note has none yet to link to).</summary>
    private IReadOnlyList<CompletionItem> Suggest(string typed) =>
        TitleSuggestions.Find(_owner.Entries, typed, 8).Select(s => new CompletionItem
        {
            LabelValue = s.Title,
            HintKey = s.Ambiguous ? "detail.suggest.same_title" : null,
            HintArgs = s.Ambiguous ? [WikiLinks.ShortId(s.DocumentId), Path.GetFileName(s.Path)] : [],
            Insert = (s.Ambiguous ? WikiLinks.Format(s.Title, null, s.DocumentId) : null) ?? WikiLinks.Format(s.Title)!,
            Language = Language,
        }).ToList();

    protected override void OnLanguageChanged()
    {
        Body.Language = Language;
        if (!_titleByHand && FirstLine(Body.Text).Length == 0) { _title = AutoTitle; Raise(nameof(Title)); }
        Raise(nameof(FolderText)); Raise(nameof(AutoTitle));
    }
}

public sealed partial class AllNotesViewModel
{
    private DraftNoteViewModel? _draft;

    /// <summary>S6.83l (K11 A): the new note being written (shown over everything else of the notes centre).</summary>
    public DraftNoteViewModel? Draft
    {
        get => _draft;
        private set { if (Set(ref _draft, value)) { Raise(nameof(IsDraftOpen)); Raise(nameof(IsGridOpen)); RaiseKnowledgeFlags(); } }
    }
    public bool IsDraftOpen => _draft is not null;

    private string DraftKindFile => Path.Combine(_env.DataDirectory, "draft_kind.txt");

    /// <summary>LN2 (E10 A): the kind the last new note was (a small file in the notes centre's own folder).</summary>
    internal bool DraftKindIsMarkdown()
    {
        try { return File.Exists(DraftKindFile) && File.ReadAllText(DraftKindFile).Trim() == "md"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal void RememberDraftKind(bool markdown)
    {
        try { Directory.CreateDirectory(_env.DataDirectory); File.WriteAllText(DraftKindFile, markdown ? "md" : "tnote"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { DuplexScanPDF.Dsp.Diagnostics.Record(ex); }
    }

    /// <summary>The floating 新筆記 and Ctrl+Shift+M: opens a blank note (the one open already, if there is one).</summary>
    public DraftNoteViewModel StartDraft()
    {
        if (_draft is { } open) return open;
        CloseNew();
        return Draft = new DraftNoteViewModel(this, _env.Now());
    }

    /// <summary>K12 A: leaving the new note. Nothing typed: nothing is kept. Typed: saved without asking, then it is an
    /// ordinary note in the list (opened, with <paramref name="open"/>). A save that fails keeps it open: false.</summary>
    public async Task<bool> LeaveDraftAsync(bool open = false)
    {
        if (_draft is not { } d) return true;
        if (!await d.SaveAsync()) return false;
        if (_draft == d) Draft = null;
        if (d.Saved is { } made)
        {
            await RescanAsync();
            if (open && _entries.FirstOrDefault(e => e.IsLinkedNote && e.DocumentId == made.DocumentId) is { } entry) OpenEntry(entry);
            RaiseNoteCreated(made);
        }
        return true;
    }

    /// <summary>手寫 on the new note: it is saved (even empty), opened, and its first page goes to handwriting.</summary>
    public async Task DraftToInkAsync()
    {
        if (_draft is not { } d || !await d.SaveAsync(evenEmpty: true)) return;
        if (_draft == d) Draft = null;
        await RescanAsync();
        if (d.Saved is { } made && _entries.FirstOrDefault(e => e.IsLinkedNote && e.DocumentId == made.DocumentId) is { } entry)
        {
            OpenEntry(entry);
            RaiseNoteCreated(made);
            Detail?.OpenInk(0);
        }
    }

    /// <summary>The notes centre's 返回 (Alt+←, the mouse's back button): the new note is left first.</summary>
    public bool TryLeaveDraft()
    {
        if (_draft is null) return false;
        _ = LeaveDraftAsync();
        return true;
    }
}
