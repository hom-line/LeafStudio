using AvaloniaEdit.Document;
using LeafStem.Core.Security;
using LeafStem.Engine.CodeIntel;
using LeafStem.UI.Controls;

namespace LeafStem.UI.Workbench;

/// <summary>One open file. It outlives the page: the page is made again when the language changes.</summary>
public sealed class DocumentTab(string path)
{
    public string FullPath { get; private set; } = path;
    public string FileName => Path.GetFileName(FullPath);
    public LanguageDefinition Language { get; private set; } = LanguageGrammarRegistry.Resolve(path);
    public bool IsMarkdown => Language.Language == SyntaxLanguage.Markdown;

    /// <summary>Null while it is being read.</summary>
    public WorkbenchFile? File { get; internal set; }
    public TextDocument? Document { get; internal set; }
    public SyntaxSpans Colours { get; internal set; } = SyntaxSpans.Empty;
    public IReadOnlyList<FoldableRegion> Folds { get; internal set; } = [];
    /// <summary>The file was deleted after it was opened; its text stays here.</summary>
    public bool Gone { get; internal set; }

    /// <summary>It was changed, but could not be read again; the text is the one from before.</summary>
    public bool Old { get; internal set; }
    /// <summary>Windows said that it was changed: read it again, whatever its time and size are.</summary>
    internal bool Told { get; set; }

    // S6.62
    /// <summary>The person has chosen 編輯. Only then there can be something that is not saved.</summary>
    public bool Editing { get; internal set; }
    public bool Dirty => Pending || Document is { } document && !document.UndoStack.IsOriginalFile;
    /// <summary>S6.79 (codex679 #1-#4): a notebook's cells were changed and are written into the document a moment later: unsaved already.</summary>
    public bool Pending { get; internal set; }
    /// <summary>What another program made of the file while there is something here that is not saved.</summary>
    public WorkbenchFile? Outside { get; internal set; }
    internal bool Saving { get; set; }
    /// <summary>Its name, or that of the file a link leads to, says that it holds passwords or keys.</summary>
    internal bool Secret { get; set; }
    /// <summary>The person has read what is kept of a file with secrets.</summary>
    internal bool Warned { get; set; }
    /// <summary>A newer number: older colours are not used.</summary>
    internal int Painting { get; set; }
    /// <summary>How many places were changed in this one step.</summary>
    internal int Changes { get; set; }

    internal void Renamed(string path)
    {
        FullPath = path;
        Language = LanguageGrammarRegistry.Resolve(path);
        if (File is not null) File = File with { Path = path };
        if (Outside is not null) Outside = Outside with { Path = path };
        Reading++;          // what is being read is the old name's
    }

    // where the reader was
    /// <summary>S6.64: in the column that shows it; the other column has its own.</summary>
    public TabPlace Place { get; } = new();
    public int Caret { get => Place.Caret; set => Place.Caret = value; }
    public double ScrollY { get => Place.ScrollY; set => Place.ScrollY = value; }
    public double ScrollX { get => Place.ScrollX; set => Place.ScrollX = value; }
    public HashSet<int> Folded => Place.Folded;
    public bool Preview { get; set; }
    /// <summary>S6.79: a notebook shown as its text (看原始文字).</summary>
    public bool Raw { get; set; }
    /// <summary>S6.80: shown as its bytes (用 Hex 看), whatever it is.</summary>
    public bool Hex { get; set; }
    internal int Reading { get; set; }
}

/// <summary>Where the reader was in a file: the cursor, how far it was scrolled, what was folded.</summary>
public sealed class TabPlace
{
    public int Caret { get; set; }
    public double ScrollY { get; set; }
    public double ScrollX { get; set; }
    public HashSet<int> Folded { get; } = [];

    public TabPlace Copy()
    {
        var copy = new TabPlace();
        copy.Take(this);
        return copy;
    }

    public void Take(TabPlace other)
    {
        (Caret, ScrollY, ScrollX) = (other.Caret, other.ScrollY, other.ScrollX);
        Folded.Clear();
        Folded.UnionWith(other.Folded);
    }
}

/// <summary>The open tabs: one for each file, and which one is shown.</summary>
public sealed class DocumentTabStateManager(ReadOnlySourceGuard guard)
{
    private readonly List<DocumentTab> _tabs = [];

    public IReadOnlyList<DocumentTab> Tabs => _tabs;
    public DocumentTab? ActiveTab { get; private set; }

    public DocumentTab? Find(string path) => _tabs.FirstOrDefault(t => t.FullPath.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));

    /// <summary>The file's tab, made when there is none; it becomes the one that is shown.</summary>
    public DocumentTab OpenOrSelect(string path)
    {
        var tab = Find(path);
        if (tab is null)
        {
            tab = new DocumentTab(guard.RegisterProtectedSource(path));
            _tabs.Insert(ActiveTab is null ? _tabs.Count : _tabs.IndexOf(ActiveTab) + 1, tab);
        }
        ActiveTab = tab;
        return tab;
    }

    public void Select(DocumentTab tab)
    {
        if (_tabs.Contains(tab)) ActiveTab = tab;
    }

    /// <summary>Closes a tab; the one to its right is shown, or else the one to its left.</summary>
    public bool Close(string path) => Find(path) is { } tab && Close(tab);

    public bool Close(DocumentTab tab)
    {
        int at = _tabs.IndexOf(tab);
        if (at < 0) return false;
        _tabs.RemoveAt(at);
        if (ReferenceEquals(ActiveTab, tab)) ActiveTab = _tabs.Count == 0 ? null : _tabs[Math.Min(at, _tabs.Count - 1)];
        return true;
    }
}
