using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.Orchestrator.Search;

namespace LeafStem.UI.Workbench;

/// <summary>S6.61: 尋找 in the open file; S6.62: 取代. Searching is done beside the interface.</summary>
internal sealed class FindBar : Border
{
    public const string BarName = "WorkbenchFind", BoxName = "WorkbenchFindBox", CountName = "WorkbenchFindCount", NextName = "WorkbenchFindNext", PreviousName = "WorkbenchFindPrevious",
        CloseName = "WorkbenchFindClose", CaseName = "WorkbenchFindCase", WordName = "WorkbenchFindWord", RegexName = "WorkbenchFindRegex",
        NewName = "WorkbenchReplaceBox", OneName = "WorkbenchReplaceOne", AllName = "WorkbenchReplaceAll";
    /// <summary>More are not marked; the count then says "+".</summary>
    public const int Most = 20_000;

    private readonly Func<string, string> _t;
    private readonly CodeView _view;
    private readonly TextBox _box, _new;
    private readonly Control _replace;
    private AvaloniaEdit.Document.TextDocument? _followed;
    private readonly TextBlock _count;
    private readonly ToggleButton _case, _word, _regex;
    private IReadOnlyList<MatchSpan> _matches = [];
    private CancellationTokenSource? _typing;
    private AvaloniaEdit.Document.TextDocument? _searched;          // the positions are places in this text
    private int _search, _at = -1;

    public FindBar(Func<string, string> t, CodeView view, UiPrefs? prefs, bool english)
    {
        (_t, _view) = (t, view);
        Name = BarName;
        DetachedFromVisualTree += (_, _) =>          // S6.64: the page was made again; this one follows no text any more
        {
            if (_followed is not null) _followed.Changed -= OnTyped;
            _followed = null;
            _typing?.Cancel();
            _search++;
        };
        AttachedToVisualTree += (_, _) => TextChanged();          // back again: it follows the text and looks again
        IsVisible = false;
        Padding = new Thickness(8, 4);
        BorderThickness = new Thickness(0, 0, 0, 1);
        this[!BorderBrushProperty] = Leaf.Res("Border");
        this[!BackgroundProperty] = Leaf.Res("Bar");
        _box = new TextBox { Name = BoxName, MinWidth = 220, MaxLength = 1000, PlaceholderText = t("workbench.find.hint"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_box, t("workbench.find.hint"));
        _count = new TextBlock { Name = CountName, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small), MinWidth = 70 };
        _count[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        AutomationProperties.SetLiveSetting(_count, AutomationLiveSetting.Polite);
        ToggleButton Choice(string name, string sign, string key)
        {
            var b = new ToggleButton { Name = name, Content = sign, MinWidth = LeafMetrics.MinTarget, MinHeight = LeafMetrics.MinTarget, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(b, t(key));
            ToolTip.SetTip(b, t(key));
            b.IsCheckedChanged += (_, _) => _ = Search(keep: true);
            return b;
        }
        _case = Choice(CaseName, "Aa", "workbench.find.case");
        _word = Choice(WordName, "ab", "workbench.find.word");
        _regex = Choice(RegexName, ".*", "workbench.find.regex");
        LeafButton Button(string name, string key, string glyph, Action click)
        {
            var b = new LeafButton(LeafButtonKind.Icon, t(key), glyph, prefs, english) { Name = name };
            b.Click += (_, _) => click();
            return b;
        }
        _new = new TextBox { Name = NewName, MinWidth = 220, MaxLength = 1000, PlaceholderText = t("workbench.replace.hint"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_new, t("workbench.replace.hint"));
        LeafButton Word(string name, string key, Action click)
        {
            var b = new LeafButton(LeafButtonKind.Secondary, t(key), prefs: prefs, english: english) { Name = name };
            b.Click += (_, _) => click();
            return b;
        }
        _replace = new WrapPanel
        {
            ItemSpacing = 6, LineSpacing = 4, IsVisible = false,
            Children = { _new, Word(OneName, "workbench.replace.one", () => _ = ReplaceOne()), Word(AllName, "workbench.replace.all", () => _ = ReplaceAll()) },
        };
        _new.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            _ = ReplaceOne();
        };
        var find = new WrapPanel
        {
            ItemSpacing = 6, LineSpacing = 4,
            Children =
            {
                _box, _case, _word, _regex, Button(PreviousName, "workbench.find.previous", "up", () => Step(-1)), Button(NextName, "workbench.find.next", "down", () => Step(1)),
                _count, Button(CloseName, "workbench.find.close", "close", Close),
            },
        };
        Child = new StackPanel { Spacing = 4, Children = { find, _replace } };
        _box.TextChanged += (_, _) => _ = Search(keep: false);
        _box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Step(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        });
    }

    internal bool Searching { get; private set; }
    internal IReadOnlyList<MatchSpan> Matches => _matches;

    /// <summary>Can the file be written in? The row for 取代 is only then there.</summary>
    public Func<bool> CanReplace { get; set; } = () => false;
    private bool _wantsReplace;

    public void Writing() => _replace.IsVisible = _wantsReplace && CanReplace();

    public void Open(bool replace = false)
    {
        IsVisible = true;
        _wantsReplace |= replace;
        Writing();
        if (_view.SelectedText is { Length: > 0 } selected) _box.Text = selected;
        _box.Focus();
        _box.SelectAll();
        _ = Search(keep: true);
    }

    public void Close()
    {
        if (!IsVisible) return;
        IsVisible = _wantsReplace = false;
        _search++;
        _typing?.Cancel();
        Searching = false;
        Found(null, null, jump: false);
        _view.FocusText();
    }

    /// <summary>Another file is shown, or the file was read again.</summary>
    public void TextChanged()
    {
        if (IsVisible) _ = Search(keep: true);
    }

    /// <summary>Typed in the text: the places are other ones now.</summary>
    private void OnTyped(object? sender, AvaloniaEdit.Document.DocumentChangeEventArgs e)
    {
        if (!IsVisible || !ReferenceEquals(sender, _view.Editor.Document)) return;
        if (_matches.Count > 0)
        {
            _matches = [];
            _view.SetMatches(_matches);
        }
        _search++;          // what is being searched has the old places
        if (_replacing) _again = true;
        else _ = Search(keep: true, wait: 250);
    }

    private bool _replacing, _again;

    private void Replaced()
    {
        _replacing = false;
        if (_again) _ = Search(keep: true);
        _again = false;
    }

    private FindReplaceOptions How => new(_case.IsChecked == true, _word.IsChecked == true, _regex.IsChecked == true);

    /// <summary>The match that is shown gets the new text, then the next one is shown.</summary>
    private async Task ReplaceOne()
    {
        if (!CanReplace() || _replacing || _matches.Count == 0 || _view.Editor.Document is not { } doc || !ReferenceEquals(doc, _searched)) return;
        if (_at < 0)
        {
            Step(1);
            return;
        }
        var match = _matches[_at];
        var (text, version, words, with, how) = (doc.CreateSnapshot(), doc.Version, _box.Text ?? "", _new.Text ?? "", How);
        _replacing = true;
        try
        {
            string? put = await Task.Run(() => DocumentFindReplaceEngine.ReplacementFor(text.Text, match, words, with, how));
            if (put is null || !ReferenceEquals(doc, _view.Editor.Document) || version.CompareAge(doc.Version) != 0 || !CanReplace()) return;
            doc.Replace(match.StartIndex, match.Length, put);
            _view.Editor.Select(match.StartIndex + put.Length, 0);
            _again = false;          // it is searched below
        }
        finally { Replaced(); }
        await Search(keep: true);
        if (_matches.Count > 0) Go(Nearest(_view.SelectionStart, forward: true));
    }

    /// <summary>All of them, as one step for 復原.</summary>
    private async Task ReplaceAll()
    {
        if (!CanReplace() || _replacing || (_box.Text ?? "").Length == 0 || _view.Editor.Document is not { } doc) return;
        var (text, version, words, with, how) = (doc.CreateSnapshot(), doc.Version, _box.Text!, _new.Text ?? "", How);
        DocumentReplaceResult done;
        bool put = false;
        _replacing = true;
        try
        {
            int from = 0, before = 0;
            string middle = "";
            done = await Task.Run(() =>
            {
                string old = text.Text;
                var result = DocumentFindReplaceEngine.ReplaceAll(old, words, with, how);
                if (result.ReplacedCount == 0) return result;
                string made = result.NewContent;
                int most = Math.Min(old.Length, made.Length), tail = 0;
                while (from < most && old[from] == made[from]) from++;
                while (tail < most - from && old[^(tail + 1)] == made[^(tail + 1)]) tail++;
                (before, middle) = (old.Length - from - tail, made[from..(made.Length - tail)]);
                return result;
            });
            if (!ReferenceEquals(doc, _view.Editor.Document) || version.CompareAge(doc.Version) != 0 || !CanReplace()) return;
            if (done.ReplacedCount > 0 && (before > 0 || middle.Length > 0)) doc.Replace(from, before, middle);
            put = true;
            _again = false;
        }
        finally { Replaced(); }
        await Search(keep: true);
        if (put) _count.Text = done.ErrorMessage is not null ? _t("workbench.find.slow") : string.Format(CultureInfo.CurrentCulture, _t("workbench.replace.done"), done.ReplacedCount);
    }

    private async Task Search(bool keep, int wait = 0)
    {
        if (!IsVisible) return;
        if (!ReferenceEquals(_followed, _view.Editor.Document))
        {
            if (_followed is not null) _followed.Changed -= OnTyped;
            if ((_followed = _view.Editor.Document) is not null) _followed.Changed += OnTyped;
        }
        int mine = ++_search;
        _typing?.Cancel();
        var token = (_typing = new CancellationTokenSource()).Token;
        string words = _box.Text ?? "";
        var how = How;
        if (words.Length == 0 || _view.Editor.Document is not { } doc)
        {
            Searching = false;
            Found(null, null, jump: false);
            return;
        }
        if (!ReferenceEquals(doc, _searched)) Found(null, null, jump: false);
        Searching = true;
        try
        {
            await Task.Delay(keep ? wait : 150, token);
            var text = doc.CreateSnapshot();
            var result = await Task.Run(() => DocumentFindReplaceEngine.FindAll(text.Text, words, how, Most, token), token);
            if (mine == _search) Found(result, doc, jump: !keep);
        }
        catch (OperationCanceledException) { }
        finally { if (mine == _search) Searching = false; }
    }

    private void Found(DocumentFindResult? result, AvaloniaEdit.Document.TextDocument? doc, bool jump)
    {
        var matches = _matches = result?.Matches ?? [];
        _searched = doc;
        string? error = result?.ErrorMessage;
        _at = -1;
        _view.SetMatches(matches);
        _count[!TextBlock.ForegroundProperty] = Leaf.Res(error is null ? "Muted" : "Warn");
        _count.Text = error is not null ? _t(result!.TimedOut ? "workbench.find.slow" : "workbench.find.bad") : result is null ? "" : matches.Count == 0 ? _t("workbench.find.none") : Number(matches.Count);
        if (jump && matches.Count > 0) Go(Nearest(_view.SelectionStart, forward: true));
    }

    private static string Number(int n) => n.ToString("N0", CultureInfo.CurrentCulture) + (n >= Most ? "+" : "");

    private int Nearest(int offset, bool forward)
    {
        int i = 0;
        while (i < _matches.Count && _matches[i].StartIndex < offset) i++;
        return forward ? i % _matches.Count : (i + _matches.Count - 1) % _matches.Count;
    }

    public void Step(int by)
    {
        if (_matches.Count == 0 || !ReferenceEquals(_searched, _view.Editor.Document)) return;
        Go(_at >= 0 ? (_at + by + _matches.Count) % _matches.Count : Nearest(_view.SelectionStart, by > 0));
    }

    private void Go(int i)
    {
        _at = i;
        _view.Reveal(_matches[i].StartIndex, _matches[i].Length);
        _count.Text = (i + 1).ToString("N0", CultureInfo.CurrentCulture) + " / " + Number(_matches.Count);
    }
}
