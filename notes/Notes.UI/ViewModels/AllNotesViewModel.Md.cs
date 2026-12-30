using System.Collections.ObjectModel;
using System.Globalization;
using DuplexScanPDF.Notes;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Markdown;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>LN2 (E9 A): 插入範本 / 用範本新增: the .md files of <c>Templates\</c>; 建立範例範本 when there are none.</summary>
public sealed class MdTemplatePickerViewModel : NotesViewModelBase
{
    private readonly AllNotesViewModel _owner;
    private string _title = "", _message = "";
    public MdTemplatePickerViewModel(AllNotesViewModel owner, string root, NoteDetailViewModel? into)
    {
        _owner = owner;
        Root = root;
        Into = into;
        ChooseCommand = new RelayCommand(p => { if (p is MdTemplate t) _ = owner.UseTemplateAsync(this, t); });
        StartersCommand = new RelayCommand(() => _ = owner.CreateStartersAsync(this));
        CloseCommand = new RelayCommand(owner.CloseTemplates);
        Reload();
    }
    public string Root { get; }
    /// <summary>The note being edited (insert at its cursor); null: a new note is made from the template.</summary>
    public NoteDetailViewModel? Into { get; }
    public bool MakesNewNote => Into is null;
    public ObservableCollection<MdTemplate> Items { get; } = [];
    public bool IsEmpty => Items.Count == 0;
    public string Heading => Tx(Into is null ? "md.templates.new" : "md.templates.insert");
    public string FolderText => Tx("md.templates.folder", MdTemplates.FolderOf(Root));
    /// <summary>The new note's title (用範本新增).</summary>
    public string NewTitle { get => _title; set => Set(ref _title, value ?? ""); }
    public string Message { get => _message; set { if (Set(ref _message, value ?? "")) Raise(nameof(HasMessage)); } }
    public bool HasMessage => _message.Length > 0;
    public RelayCommand ChooseCommand { get; }
    public RelayCommand StartersCommand { get; }
    public RelayCommand CloseCommand { get; }
    public void Reload()
    {
        Items.Clear();
        foreach (var t in MdTemplates.List(Root)) Items.Add(t);
        Raise(nameof(IsEmpty));
    }
    protected override void OnLanguageChanged() { Raise(nameof(Heading)); Raise(nameof(FolderText)); }
}

public sealed partial class AllNotesViewModel
{
    /// <summary>E1 A: 在工作台打開 (set by the shell; null where there is no 工作台).</summary>
    public Func<string, Task>? OpenInWorkbench { get; set; }

    /// <summary>E2 A: run <paramref name="then"/> now, or after the open Markdown note's 儲存／不儲存 when it has typed text
    /// not saved (取消 never runs it). True when it ran now.</summary>
    public bool Leave(Action then)
    {
        if (Detail is { } d && !d.MayLeave(then)) return false;
        then();
        return true;
    }

    /// <summary>The notes folder <paramref name="path"/> is in (the deepest one); else the folder new notes go to.</summary>
    public string RootOf(string path)
    {
        string full = Path.GetFullPath(path);
        return Roots.Where(r => full.StartsWith(Path.GetFullPath(r).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Length).FirstOrDefault() ?? ImportTargetFolder;
    }

    /// <summary>E4 A: a #tag of a note: back to the notes, searching for it.</summary>
    public void SearchTag(string tag) => Leave(() =>
    {
        CloseDetailNow();
        IsSearchOpen = true;
        SearchText = "#" + tag.TrimStart('#');
    });

    /// <summary>E9 A: cards of notes in a notes folder's Templates\ say 範本.</summary>
    internal bool IsTemplatePath(string path) => MdTemplates.IsTemplate(path, Roots);

    // ------------------------------------------------------------ E8 A: 今日筆記 (Alt+D)
    public RelayCommand DailyCommand => _daily ??= new RelayCommand(() => Leave(() => _ = OpenDailyAsync()));
    private RelayCommand? _daily, _templatesNew;
    /// <summary>Tests wait for this.</summary>
    public Task? DailyTask { get; private set; }

    public Task OpenDailyAsync()
    {
        string folder = ImportTargetFolder;
        var now = _env.Now();
        var culture = Culture();
        return DailyTask = Run();
        async Task Run()
        {
            var (path, created, problem) = await Task.Run(() => MdTemplates.OpenOrCreateDaily(folder, now, culture));
            if (path is null) { if (problem?.Text is { } t) StatusMessage(t, problem.Message); else if (problem is not null) StatusText = problem.Message; return; }
            await OpenPathAsync(path, edit: created);
        }
    }

    /// <summary>Rescan, then open the note at <paramref name="path"/> (in the editor when <paramref name="edit"/>).</summary>
    internal async Task OpenPathAsync(string path, bool edit)
    {
        await RescanAsync();
        if (_entries.FirstOrDefault(e => e.IsLinkedNote && string.Equals(Path.GetFullPath(e.Path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) is not { } entry) return;
        Draft = null;
        Graph = null; Import = null; Exchange = null;
        OpenEntry(entry);
        if (edit && Detail is { } d && d.Entry.Path == entry.Path) await d.EditWhenLoadedAsync();
    }

    private CultureInfo Culture()
    {
        try { return CultureInfo.GetCultureInfo(Language == DuplexScanPDF.Dsp.ShellText.Zh ? "zh-TW" : Language); }
        catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
    }

    // ------------------------------------------------------------ E9 A: templates (Alt+T)
    private MdTemplatePickerViewModel? _templates;
    public MdTemplatePickerViewModel? Templates { get => _templates; private set { if (Set(ref _templates, value)) Raise(nameof(IsTemplatesOpen)); } }
    public bool IsTemplatesOpen => _templates is not null;
    public RelayCommand NewFromTemplateCommand => _templatesNew ??= new RelayCommand(() => OpenTemplates(Detail is { IsEditing: true, IsMarkdown: true } d ? d : null));

    /// <summary>Alt+T / 插入範本: into the Markdown note being edited, else a new note from a template.</summary>
    public void OpenTemplates(NoteDetailViewModel? into)
    {
        string root = into is not null ? RootOf(into.Entry.Path) : ImportTargetFolder;
        Templates = new MdTemplatePickerViewModel(this, root, into) { Language = Language, NewTitle = Tx("md.templates.untitled", _env.Now().ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture)) };
    }

    public void CloseTemplates() => Templates = null;

    internal async Task UseTemplateAsync(MdTemplatePickerViewModel picker, MdTemplate t)
    {
        var now = _env.Now();
        var culture = Culture();
        string? text = await Task.Run(() => MdTemplates.Read(t.Path));
        if (text is null) { picker.Message = Tx("md.templates.unreadable", t.Name); return; }
        if (picker.Into is { } d)
        {
            Templates = null;
            d.InsertAtCursor(MdTemplates.Expand(text, d.Entry.Title, now, culture));
            return;
        }
        string title = MdNoteFiles.FileTitle(picker.NewTitle);
        if (title.Length == 0) { picker.Message = Tx("detail.title.empty"); return; }
        string folder = ImportTargetFolder;
        var made = await Task.Run(() => MdNoteFiles.Create(folder, title, MdTemplates.Expand(text, title, now, culture)));
        if (!made.Ok) { picker.Message = TxMessage(made.Text, made.Message); return; }
        Templates = null;
        await OpenPathAsync(made.Path!, edit: true);
        RaiseNoteCreated(made);
    }

    internal async Task CreateStartersAsync(MdTemplatePickerViewModel picker)
    {
        bool english = DuplexScanPDF.Dsp.ShellText.EnglishBase(Language);
        var made = await Task.Run(() => MdTemplates.CreateStarters(picker.Root, english));
        picker.Reload();
        picker.Message = TxCount("md.templates.made", made.Count);
        await RescanAsync();
    }

    // ------------------------------------------------------------ E12 A, E2 risk
    internal async Task AfterMdDeletedAsync(NoteIndexEntry entry, string movedTo)
    {
        CloseDetailNow();
        await RescanAsync();
        SetStatus("md.delete.done", Path.GetFileName(entry.Path), movedTo);
    }

    private void StatusMessage(NoteMessage message, string fallback)
    {
        _statusKey = null; _statusMessage = message; _statusFallback = fallback;
        Raise(nameof(StatusText)); Raise(nameof(HasStatus));
    }

    /// <summary>After a rescan: the open Markdown note changed by another program. Editing: it says so (保存 then keeps
    /// what was typed as a copy). Reading: the page is shown again from the new scan.</summary>
    private void CheckOpenNote()
    {
        if (Detail is not { IsMarkdown: true } d || d.IsSaving || d.IsMdBusy) return;
        var now = _entries.FirstOrDefault(e => string.Equals(e.Path, d.Entry.Path, StringComparison.OrdinalIgnoreCase));
        if (now is null || string.Equals(now.Sha256, d.Entry.Sha256, StringComparison.OrdinalIgnoreCase)) return;
        if (d.IsEditing) d.NoteChangedOutside();
        else if (now.IsMarkdownNote && !d.DeleteAsking && !d.IsLeaveAsking) Detail = new NoteDetailViewModel(now, this, _env, _thumbs) { Language = Language };
    }
}
