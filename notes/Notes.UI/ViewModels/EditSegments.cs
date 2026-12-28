using System.Collections.ObjectModel;
using LeafStem.UI.Controls;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>S6.83k (K5 A): a code box of a page being written. Its text and language go back into the page's text
/// between the same ``` lines.</summary>
public sealed class CodeSegmentViewModel : NotesViewModelBase
{
    private FenceSegment _part;

    public CodeSegmentViewModel(FenceSegment part) => _part = part;

    public FenceSegment Part => _part;
    public string Body => _part.Body;
    public string Tag => _part.Tag;

    /// <summary>The code box's text changed.</summary>
    public void SetBody(string body)
    {
        if (body == _part.Body && !(_part.NoBody && body.Length > 0)) return;
        _part = _part with { Body = body, NoBody = false };
        Changed?.Invoke();
    }

    /// <summary>A language from the list ("" 自動).</summary>
    public void SetTag(string tag)
    {
        if (tag == _part.Tag) return;
        _part = _part with { Open = CodeFences.WithTag(_part.Open, tag) };
        Changed?.Invoke();
    }

    public event Action? Changed;
    /// <summary>Backspace at the start of the empty box.</summary>
    public Action? Remove { get; set; }
    /// <summary>↑ on the first line (true) / ↓ on the last (false).</summary>
    public Action<bool>? Leave { get; set; }
    /// <summary>Asks the box to take the keyboard (true: at the end).</summary>
    public event Action<bool>? FocusRequested;
    /// <summary>A focus asked before the box was on the screen (it takes it when it comes).</summary>
    internal bool? PendingFocus { get; set; }
    internal void RequestFocus(bool atEnd)
    {
        PendingFocus = atEnd;
        FocusRequested?.Invoke(atEnd);
    }
}

public sealed partial class EditPageViewModel
{
    private bool _composingParts;
    private EditPageViewModel? _owner;

    /// <summary>S6.83k (K5 A): what the page shows while written: only this page (no ``` in its text), or its text
    /// pieces (each an <see cref="EditPageViewModel"/> with its own [[ list) and code boxes in order.</summary>
    public ObservableCollection<NotesViewModelBase> Segments { get; } = [];
    public bool IsSegmented => Segments.Count != 1 || !ReferenceEquals(Segments[0], this);
    /// <summary>A text piece of a page that has code boxes (it has no heading of its own).</summary>
    public bool IsPart => _owner is not null;

    /// <summary>Asks the text box to take the keyboard (true: at the end).</summary>
    internal void RequestFocus(bool atEnd) => CaretRequestedAt(atEnd ? _text.Length : 0);

    /// <summary>A caret asked before the text box was on the screen (it takes it when it comes).</summary>
    internal int? PendingCaret { get; set; }

    /// <summary>↑ on the first line (true) or ↓ on the last (false) of a text piece: to the code box before or after.</summary>
    public void Leave(bool up) => _owner?.LeaveFrom(this, up);

    private void Rebuild()
    {
        var parts = CodeFences.Split(_text);
        foreach (var old in Segments.OfType<EditPageViewModel>().Where(p => !ReferenceEquals(p, this))) old._owner = null;
        Segments.Clear();
        if (!parts.Any(p => p.IsCode))
        {
            Segments.Add(this);
            Raise(nameof(IsSegmented));
            return;
        }
        foreach (var part in parts)
        {
            if (part.IsCode)
            {
                var code = new CodeSegmentViewModel(part) { Language = Language };
                code.Changed += Compose;
                code.Remove = () => RemoveBox(code);
                code.Leave = up => LeaveFrom(code, up);
                Segments.Add(code);
            }
            else
            {
                var piece = new EditPageViewModel(Number, Name, part.Text, _suggest, _chosen) { Language = Language, _owner = this };
                piece.Changed += Compose;
                Segments.Add(piece);
            }
        }
        Raise(nameof(IsSegmented));
    }

    /// <summary>The page's text from its pieces (the structure stays).</summary>
    private void Compose()
    {
        if (!IsSegmented) return;
        var parts = Segments.Select(s => s switch
        {
            CodeSegmentViewModel c => c.Part,
            EditPageViewModel p => FenceSegment.Plain(p.Text),
            _ => FenceSegment.Plain(""),
        });
        Quietly(this, CodeFences.Join(parts));
    }

    /// <summary>Sets a page's text without treating it as typing.</summary>
    private static void Quietly(EditPageViewModel page, string text)
    {
        bool was = page._composingParts;
        page._composingParts = true;
        try { page.Text = text; }
        finally { page._composingParts = was; }
    }

    /// <summary>Called when the text changed by typing (this page, or a piece of it through its owner). One Enter right
    /// after a ``` line that opens a box starts a new code box (K5 A): ```, the line after, ```, then the rest as text.</summary>
    private void TextEdited(string old, string now)
    {
        if (_owner is { } owner) { owner.PieceEdited(this, old, now); return; }
        if (!IsSegmented && NewBox(old, now) is { } made)
        {
            Quietly(this, made.Text);
            Rebuild();
            FocusBox(made.Box);
            return;
        }
        if (IsSegmented || CodeFences.HasClosedCode(now)) Rebuild();          // pasted or set from outside: the pieces again
    }

    private void PieceEdited(EditPageViewModel piece, string old, string now)
    {
        var made = NewBox(old, now);
        if (made is null && !CodeFences.HasClosedCode(now)) return;          // plain typing (a ``` being typed too): Changed already put it in the page
        int before = Segments.TakeWhile(x => !ReferenceEquals(x, piece)).OfType<CodeSegmentViewModel>().Count();
        if (made is { } m) Quietly(piece, m.Text);
        Compose();
        Rebuild();
        FocusBox(before + (made?.Box ?? 0));
    }

    /// <summary>When <paramref name="now"/> is <paramref name="old"/> with one line end typed right after an opening
    /// ``` line: the text with that box closed, and which box (counted in the text) it is.</summary>
    private static (string Text, int Box)? NewBox(string old, string now)
    {
        if (now.Length != old.Length + 1) return null;
        int p = 0;
        while (p < old.Length && old[p] == now[p]) p++;
        if (now[p] != '\n' || now[(p + 1)..] != old[p..]) return null;
        int lineStart = p == 0 ? 0 : now.LastIndexOf('\n', p - 1) + 1;
        if (!now[lineStart..p].TrimStart().StartsWith("```", StringComparison.Ordinal)) return null;
        var parts = CodeFences.Split(now);
        // the box that starts on this line must have no closing line yet
        int offset = 0, box = -1, boxes = 0;
        FenceSegment? open = null;
        foreach (var part in parts)
        {
            string text = part.ToString();
            if (part.IsCode && offset == lineStart) { open = part; box = boxes; }
            if (part.IsCode) boxes++;
            offset += text.Length + 1;
        }
        if (open is not { Close: null }) return null;
        // ```tag \n <rest of the line> \n ``` \n <the lines after, as text (an empty line when none)>
        string[] after = open.Body.Split('\n');
        string body = after[0];
        string rest = string.Join('\n', after.Skip(1));
        string closed = now[..lineStart] + open.Open + "\n" + body + "\n```\n" + rest;
        return (closed, box);
    }

    private void FocusBox(int box) => Segments.OfType<CodeSegmentViewModel>().Skip(box).FirstOrDefault()?.RequestFocus(false);

    /// <summary>Backspace in an empty box: it goes, and the text before and after it join (K5 A).</summary>
    private void RemoveBox(CodeSegmentViewModel code)
    {
        int at = Segments.IndexOf(code);
        if (at < 0) return;
        var before = at > 0 ? Segments[at - 1] as EditPageViewModel : null;
        var after = at + 1 < Segments.Count ? Segments[at + 1] as EditPageViewModel : null;
        int caret = before?.Text.Length ?? 0;
        var parts = new List<FenceSegment>();
        for (int i = 0; i < Segments.Count; i++)
        {
            if (i == at) continue;
            if (before is not null && after is not null && ReferenceEquals(Segments[i], after))
            {
                parts[^1] = FenceSegment.Plain(before.Text + "\n" + after.Text);
                continue;
            }
            parts.Add(Segments[i] switch { CodeSegmentViewModel c => c.Part, EditPageViewModel p => FenceSegment.Plain(p.Text), _ => FenceSegment.Plain("") });
        }
        Quietly(this, CodeFences.Join(parts.Count == 0 ? [FenceSegment.Plain("")] : parts));
        Rebuild();
        var target = Segments.Take(Math.Max(1, at)).LastOrDefault() as EditPageViewModel ?? Segments.OfType<EditPageViewModel>().FirstOrDefault();
        if (target is not null)
        {
            if (ReferenceEquals(target, this)) CaretRequestedAt(caret);
            else target.CaretRequestedAt(caret);
        }
    }

    private void CaretRequestedAt(int caret)
    {
        PendingCaret = caret;
        CaretRequested?.Invoke(caret);
    }

    private void LeaveFrom(NotesViewModelBase from, bool up)
    {
        int at = Segments.IndexOf(from) + (up ? -1 : 1);
        if (at < 0 || at >= Segments.Count) return;
        switch (Segments[at])
        {
            case EditPageViewModel p: p.RequestFocus(atEnd: up); break;
            case CodeSegmentViewModel c: c.RequestFocus(atEnd: up); break;
        }
    }

    protected override void OnLanguageChanged()
    {
        foreach (var item in Suggestions) item.Language = Language;
        foreach (var s in Segments) if (!ReferenceEquals(s, this)) s.Language = Language;
    }
}
