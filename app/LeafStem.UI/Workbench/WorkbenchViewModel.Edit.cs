using System.Globalization;
using System.Text;
using AvaloniaEdit.Document;
using LeafStem.Engine.History;
using LeafStem.Orchestrator.Workspace;
using LeafStem.UI.Controls;

namespace LeafStem.UI.Workbench;

/// <summary>Something the page asks the person. The last choice changes nothing. With <see cref="Input"/> a name can be typed.</summary>
public sealed class WorkbenchAsk(Func<string> text, IReadOnlyList<string> choices, string? input)
{
    private readonly TaskCompletionSource<int> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>In the language that is shown now.</summary>
    public Func<string> Text { get; } = text;
    /// <summary>Keys of texts.</summary>
    public IReadOnlyList<string> Choices { get; } = choices;
    public string? Input { get; set; } = input;
    internal Task<int> Answered => _answer.Task;
    public void Answer(int choice) => _answer.TrySetResult(choice);
}

/// <summary>Two texts to look at side by side: the one on the disk or an older one, and the one that is open.</summary>
/// <summary>S6.73: <paramref name="Title"/> and <paramref name="Note"/> are text keys; null: those of 比較 with the disk.</summary>
public sealed record WorkbenchCompare(DocumentTab Tab, string Before, string After, bool History, string? Title = null, string? Note = null);

/// <summary>S6.62: 編輯 and 存檔. Only HumanWorkspaceFileService writes, and only what the person has told it to.</summary>
public sealed partial class WorkbenchViewModel
{
    private readonly LocalHistoryService? _history;
    private readonly HumanWorkspaceFileService? _person;
    private readonly SemaphoreSlim _writing = new(1, 1);          // saving, making, renaming: one after the other

    public WorkbenchAsk? Asking { get; private set; }
    public WorkbenchCompare? Comparing { get; private set; }
    public bool HasUnsaved => Tabs.Any(t => t.Dirty || t.Saving);
    /// <summary>It asks something or is writing: Leaf Chat 對接 waits.</summary>
    public bool Holds => Asking is not null || Tabs.Any(t => t.Saving);

    // ------------------------------------------------------------------ asking
    private async Task<(int Choice, string Text)> Ask(Func<string> text, string[] choices, string? input = null)
    {
        int none = choices.Length - 1;
        if (Asking is not null || _ending.IsCancellationRequested) return (none, "");
        var ask = Asking = new WorkbenchAsk(text, choices, input);
        Raise(WorkbenchChange.Ask);
        int choice = await ask.Answered;
        Asking = null;
        Raise(WorkbenchChange.Ask);
        return (choice, ask.Input ?? "");
    }

    private string Names(IEnumerable<string> names)
    {
        var all = names.ToList();
        // S6.64: a path keeps its own direction, also right to left
        return string.Join("\n", all.Take(8).Select(n => "• \u2068" + n + "\u2069")) + (all.Count > 8 ? "\n" + string.Format(CultureInfo.CurrentCulture, T("workbench.ask.more"), all.Count - 8) : "");
    }

    /// <summary>Asks for what is not saved: false, the person wants to stay (or it could not be saved). After true the tabs may go.</summary>
    private async Task<bool> Settle(Func<IEnumerable<DocumentTab>> tabs)
    {
        var lost = new Dictionary<DocumentTab, ITextSourceVersion>();
        while (true)          // until nothing is left: more may be typed while it asks or saves
        {
            foreach (var tab in tabs().ToList()) FlushNotebook(tab);          // S6.79: what the cells show is in the text
            if (tabs().Any(t => t.Saving))          // first see how that ends
            {
                await _writing.WaitAsync(_ending.Token);
                _writing.Release();
            }
            var open = tabs().Where(t => t.Dirty && Tabs.Contains(t) && !Same(t, lost.GetValueOrDefault(t))).ToList();
            if (open.Count == 0)
            {
                if (tabs().Any(t => t.Saving)) continue;
                _discarded |= lost.Count > 0;
                return true;
            }
            var seen = open.ToDictionary(t => t, t => t.Document!.Version);          // what the person sees now may go, nothing later
            var (choice, _) = await Ask(() => T("workbench.ask.unsaved") + "\n" + Names(open.Select(t => t.FileName)), ["workbench.save", "workbench.ask.discard", "workbench.ask.cancel"]);
            if (choice == 1)
            {
                foreach (var tab in open) lost[tab] = seen[tab];
            }
            else if (choice != 0) return false;
            else
            {
                foreach (var tab in open)
                    if (!await SaveNow(tab)) return false;
            }
        }
    }

    /// <summary>Is the text still the one of then?</summary>
    private static bool Same(DocumentTab tab, ITextSourceVersion? then) => then is not null && tab.Document?.Version is { } now && now.BelongsToSameDocumentAs(then) && now.CompareAge(then) == 0;

    private bool _discarded;
    /// <summary>It asks because the window closes.</summary>
    internal bool Leaving { get; private set; }

    /// <summary>The window is closing. False: it must stay.</summary>
    public async Task<bool> MayLeave()
    {
        if (Asking is not null) return false;
        _discarded = false;
        Leaving = true;
        bool go;
        try { go = await Settle(() => Tabs); }
        // S6.83m (T763): the 工作台 ended while this waited for a save (Leaf Studio is closing): nothing more can be saved
        // or asked here, and the window may go; before, the cancelled wait came out of the window's closing as an exception
        catch (OperationCanceledException) when (_ending.IsCancellationRequested) { go = true; }
        finally { Leaving = false; }
        _leaving = go && _discarded;
        return go;
    }

    // ------------------------------------------------------------------ editing
    /// <summary>Why the file can only be looked at (the key of a text), or null.</summary>
    public string? EditProblem(DocumentTab tab) => tab.File is not { } file || tab.Document is null ? "workbench.edit.notext"
        : _person is null ? "workbench.edit.nodata"
        : file.Look != FileLook.Full ? "workbench.edit.large"
        : file.Encoding is not ("UTF-8" or "UTF-8 BOM") ? "workbench.edit.encoding"
        : !WorkbenchFile.In(tab.FullPath, Root) ? "workbench.edit.alone" : null;

    /// <summary>唯讀 or 編輯, for one file.</summary>
    public Task SetEditing(DocumentTab tab, bool on) => Work(async () =>
    {
        if (tab.Editing == on) return;
        Say("");
        if (!on) FlushNotebook(tab);          // codex679 #3: a cell's change of a moment ago, before 唯讀 (then it is asked about as unsaved)
        if (on)
        {
            if (EditProblem(tab) is { } problem)
            {
                Say(T(problem));
                return;
            }
            string root = Root!;
            try { tab.Secret = await Task.Run(() => WorkbenchSecrets.Leads(HumanWorkspaceFileService.AssertInsideWorkspaceRoot(root, tab.FullPath))); }
            catch (UnauthorizedAccessException)          // .git, bin, obj, or a link that leads out of the folder
            {
                Say(T("workbench.edit.system"));
                return;
            }
            if (!await Warn(tab)) return;
            if (!Tabs.Contains(tab) || EditProblem(tab) is not null) return;
            tab.Preview = false;
        }
        else if (tab.Dirty)
        {
            var seen = tab.Document!.Version;
            var (choice, _) = await Ask(() => T("workbench.ask.unsaved") + "\n" + Names([tab.FileName]), ["workbench.save", "workbench.ask.discard", "workbench.ask.cancel"]);
            if (choice == 0 && !await SaveNow(tab) || choice == 2) return;
            if (choice == 1) await Discard(tab, seen);
            if (tab.Dirty) return;
        }
        tab.Editing = on;
        if (on) FlushNotebook(tab);          // S6.79: what was run in 唯讀 goes into the file now
        Raise(WorkbenchChange.Document);
    });

    /// <summary>A file with secrets: says once what is kept of it, before the first older version.</summary>
    private async Task<bool> Warn(DocumentTab tab)
    {
        if (!tab.Secret || tab.Warned) return true;
        return tab.Warned = (await Ask(() => Say("workbench.edit.secret", tab.FileName), ["workbench.edit.anyway", "workbench.ask.cancel"])).Choice == 0;
    }

    /// <summary>The file's text again, unless something was typed after the person saw what would go.</summary>
    private async Task Discard(DocumentTab tab, ITextSourceVersion seen)
    {
        if ((tab.Outside ?? tab.File) is not { } file) return;
        NotebookForget(tab);          // S6.79: the cells' change not written yet goes too
        await Put(tab, file, ++tab.Reading, lose: seen);
        await CheckFiles();
    }

    /// <summary>The text of a tab: each change moves the colours, and a while after the last one they are made again.</summary>
    private void Follow(DocumentTab tab, TextDocument document)
    {
        document.Changed += (_, e) =>
        {
            if (!ReferenceEquals(tab.Document, document)) return;
            if (++tab.Changes > 20) tab.Colours = SyntaxSpans.Empty;          // very many places in one step: moving them for each would take too long
            else tab.Colours.Edited(e.Offset, e.RemovalLength, e.InsertionLength);
            _leaving = false;
            if (tab.Changes > 1) return;
            PaintSoon(tab, document);
            KeepSoon();
        };
        document.UpdateFinished += (_, _) => tab.Changes = 0;
        document.UndoStack.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(UndoStack.IsOriginalFile) || !ReferenceEquals(tab.Document, document)) return;
            Raise(WorkbenchChange.Dirty);
            KeepSoon();
        };
    }

    private async void PaintSoon(DocumentTab tab, TextDocument document)
    {
        int mine = ++tab.Painting;
        await Task.Delay(300);
        if (mine != tab.Painting || _ending.IsCancellationRequested || tab.File?.Look != FileLook.Full) return;
        var text = document.CreateSnapshot();
        string all = await Task.Run(() => text.Text);
        if (mine == tab.Painting) await Paint(tab, document, all);
    }

    /// <summary>The file was read while there is something here that is not saved: that stays, whatever the file is now.</summary>
    private void ReadBesideEdits(DocumentTab tab, WorkbenchFile file)
    {
        (tab.Gone, tab.Old) = (file.Look == FileLook.Missing, file.Look == FileLook.Unreadable);
        if (!tab.Gone && !tab.Old)
        {
            if (file.Text is not null && file.Stamp == tab.File!.Stamp) (tab.File, tab.Outside) = (file, null);
            else if (file.Text is { } text && file.Encoding == tab.File!.Encoding && tab.Document!.TextLength == text.Length && tab.Document.Text == text)
            {
                (tab.File, tab.Outside) = (file, null);
                tab.Document.UndoStack.MarkAsOriginalFile();
            }
            else tab.Outside = file;
        }
        Raise(WorkbenchChange.Document);
    }

    // ------------------------------------------------------------------ saving
    private static readonly UTF8Encoding Strict = new(false, true);

    private static bool CanBeUtf8(string text)
    {
        if (text.Contains('\0')) return false;          // it could not be opened again
        try { _ = Strict.GetByteCount(text); }
        catch (EncoderFallbackException) { return false; }
        return true;
    }

    /// <summary>With the byte order mark that the file has. (Its text can begin with one more.)</summary>
    private static string Marked(string text, string encoding) => encoding == "UTF-8 BOM" ? "\uFEFF" + text : text;

    private static (string Text, WorkbenchFile File) Written(string path, string text, string encoding, string stamp)
    {
        var info = new FileInfo(path);
        var (ends, longest, _) = WorkbenchFile.Lines(text);
        return (text, new WorkbenchFile(path, FileLook.Full, text, encoding, ends, info.Length, info.LastWriteTimeUtc) { Stamp = stamp, Longest = longest });
    }

    /// <summary>What went wrong, in the person's language; the service's own words are Chinese.</summary>
    private string Wrong(Exception e) => e switch
    {
        FormatException => T("workbench.save.letters"), InvalidDataException => T("workbench.save.history"),
        ArgumentException => T("workbench.name.bad"), UnauthorizedAccessException => T("workbench.save.denied"), _ => T("workbench.save.failed"),
    };

    private static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or FormatException or ArgumentException or InvalidDataException or NotSupportedException;

    public async Task<bool> Save(DocumentTab tab)
    {
        bool saved = false;
        await Work(async () => saved = await SaveNow(tab));
        return saved;
    }

    public async Task<bool> SaveAll()
    {
        bool saved = true;
        await Work(async () =>
        {
            foreach (var tab in Tabs.ToList()) FlushNotebook(tab);          // S6.79
            foreach (var tab in Tabs.Where(t => t.Dirty).ToList()) saved &= await SaveNow(tab);
        });
        return saved;
    }

    private async Task<bool> SaveNow(DocumentTab tab)
    {
        FlushNotebook(tab);          // S6.79
        if (Asking is not null || tab.Dirty && !await Warn(tab)) return false;          // it may have got such a name after 編輯 was chosen
        bool changed = false;
        await _writing.WaitAsync(_ending.Token);
        try
        {
            if (!tab.Dirty || !Tabs.Contains(tab)) return true;          // closed while this waited: the person has let it go
            Say("");
            if (EditProblem(tab) is { } problem)
            {
                Say(T(problem));
                return false;
            }
            changed = tab.Outside is not null || tab.Gone;
            if (!changed)
            {
                var document = tab.Document!;
                var text = document.CreateSnapshot();
                var version = document.Version;
                var (root, path, file) = (Root!, tab.FullPath, tab.File!);
                tab.Saving = true;
                try
                {
                    var (_, saved) = await Task.Run(async () =>
                    {
                        string all = text.Text;
                        if (!CanBeUtf8(all)) throw new FormatException();
                        return Written(path, all, file.Encoding, await _person!.SaveFileAsync(root, path, Marked(all, file.Encoding), file.Stamp).ConfigureAwait(false));
                    });
                    tab.File = saved;
                    if (_lsp is { } lsp && lsp.Has(path)) _ = Task.Run(() => lsp.SaveDocumentAsync(path, text.Text));          // S6.75 (codex675 #15): the server is told
                    tab.Reading++;          // what was being read is from before
                    tab.Told = true;          // and looked at once more: another program may have written right after
                    if (version.CompareAge(document.Version) == 0) document.UndoStack.MarkAsOriginalFile();
                    else document.UndoStack.DiscardOriginalFileMarker();          // typed while it was saved
                }
                catch (Exception e) when (e is FileChangedOutsideException or NotUtf8Exception) { changed = true; }
                catch (Exception e) when (Expected(e))
                {
                    Say(Wrong(e));
                    return false;
                }
                finally
                {
                    tab.Saving = false;
                    Raise(WorkbenchChange.Document);
                }
            }
        }
        finally { _writing.Release(); }
        if (!changed)
        {
            _ = CheckFiles();
            TestsSaved([tab.FullPath]);          // codex674b #14: the file that was written (not only the one shown)
            return true;
        }
        await Read(tab);          // what is it now
        if (!tab.Dirty) return true;
        if (tab.Outside is null && !tab.Gone)          // it cannot be read, or it is as it was again
        {
            Say(T("workbench.save.failed"));
            return false;
        }
        return await Conflict(tab);
    }

    /// <summary>The notice's button: what to do with a file that is another one now.</summary>
    public Task Resolve(DocumentTab tab) => Work(async () => { if (tab.Dirty && (tab.Outside is not null || tab.Gone)) await Conflict(tab); });

    /// <summary>Another program has changed or deleted the file: there is no choice that writes over it.</summary>
    private async Task<bool> Conflict(DocumentTab tab)
    {
        bool text = tab.Outside?.Text is not null;
        var seen = tab.Document!.Version;
        string[] choices = tab.Gone ? ["workbench.saveas", "workbench.ask.cancel"]
            : text ? ["workbench.compare", "workbench.reload", "workbench.saveas", "workbench.ask.cancel"] : ["workbench.reload", "workbench.saveas", "workbench.ask.cancel"];
        var (choice, _) = await Ask(() => Say(tab.Gone ? "workbench.conflict.gone" : "workbench.conflict", tab.FileName), choices);
        switch (choices[choice])
        {
            case "workbench.compare" when tab is { Outside.Text: { } disk, Document: { } mine }:
                Compare(new WorkbenchCompare(tab, disk, mine.Text, History: false));
                return false;
            case "workbench.reload":
                await Discard(tab, seen);
                return !tab.Dirty;
            case "workbench.saveas": return await SaveAs(tab);
            default: return false;
        }
    }

    public void Compare(WorkbenchCompare? what)
    {
        if (what is not null && ShowingProposals) ShowProposals(false);          // S6.83b: one of the two in the same place
        Comparing = what;
        Raise(WorkbenchChange.Compare);
    }

    /// <summary>另存新檔: what was typed goes into a new file in the same folder; the old one is shown as it is on the disk.</summary>
    private async Task<bool> SaveAs(DocumentTab tab)
    {
        if (EditProblem(tab) is { } problem)
        {
            Say(T(problem));
            return false;
        }
        string folder = Path.GetDirectoryName(tab.FullPath)!, name = tab.Gone ? tab.FileName : await Task.Run(() => FreeName(folder, tab.FileName)), why = "";
        while (true)
        {
            string said = why;
            (int choice, name) = await Ask(() => (said.Length > 0 ? T(said) + "\n" : "") + T("workbench.saveas.name"), ["workbench.save", "workbench.ask.cancel"], name);
            if (choice != 0 || Root is not { } root || tab.Document is not { } document) return false;
            if (NameProblem(name) is { } bad)
            {
                why = bad;
                continue;
            }
            string path = Path.Combine(folder, name.Trim());
            var text = document.CreateSnapshot();
            var version = document.Version;
            string encoding = tab.File!.Encoding;
            await _writing.WaitAsync(_ending.Token);
            WorkbenchFile made;
            try
            {
                tab.Saving = true;
                made = (await Task.Run(async () =>
                {
                    string all = text.Text;
                    if (!CanBeUtf8(all)) throw new FormatException();
                    string full = HumanWorkspaceFileService.AssertInsideWorkspaceRoot(root, path);
                    return Written(full, all, encoding, await _person!.SaveFileAsync(root, full, Marked(all, encoding), openedStamp: null).ConfigureAwait(false));
                })).File;
            }
            catch (FileChangedOutsideException)
            {
                why = "workbench.name.exists";
                continue;
            }
            catch (Exception e) when (Expected(e))
            {
                Say(Wrong(e));
                return false;
            }
            finally
            {
                tab.Saving = false;
                _writing.Release();
            }
            bool typed = version.CompareAge(document.Version) != 0;
            if (made.Path.Equals(tab.FullPath, StringComparison.OrdinalIgnoreCase))
            {
                (tab.File, tab.Gone, tab.Outside) = (made, false, null);
                tab.Reading++;
                if (typed) document.UndoStack.DiscardOriginalFileMarker();
                else document.UndoStack.MarkAsOriginalFile();
                Raise(WorkbenchChange.Document);
            }
            else
            {
                if (!typed)
                {
                    if (tab.Gone) Drop(tab);
                    else await Discard(tab, version);
                }
                await OpenFile(made.Path);
                if (Active is { } now && now.FullPath.Equals(made.Path, StringComparison.OrdinalIgnoreCase) && EditProblem(now) is null) (now.Editing, now.Secret) = (true, WorkbenchSecrets.Is(now.FullPath) || tab.Secret);
                Raise(WorkbenchChange.Tabs);
            }
            _ = RefreshTree();
            return !typed;
        }
    }

    private static string FreeName(string folder, string name)
    {
        for (int i = 2; ; i++)
        {
            string free = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
            if (!Path.Exists(Path.Combine(folder, free))) return free;
        }
    }

    private static string? NameProblem(string name)
    {
        try { HumanWorkspaceFileService.ValidateSingleSegmentName(name); }
        catch (ArgumentException) { return "workbench.name.bad"; }
        return name.Trim().EndsWith('.') ? "workbench.name.bad" : null;          // Windows would leave the dot out
    }
}

/// <summary>S6.62 (G6 A): files that hold passwords or keys. What is typed in them is not kept for after a crash.</summary>
public static class WorkbenchSecrets
{
    private static readonly HashSet<string> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ".env", ".pem", ".key", ".pfx", ".p12", ".ppk", ".jks", ".keystore", ".kdbx", ".p8", ".asc", ".gpg", ".ovpn",
    };
    private static readonly HashSet<string> NamesOf = new(StringComparer.OrdinalIgnoreCase)
    {
        ".npmrc", ".pypirc", ".netrc", "_netrc", ".pgpass", ".git-credentials", "credentials", "credentials.json", "secrets.json", "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519", ".htpasswd",
    };

    /// <summary>The same, also for the file that a link leads to; when that cannot be told: yes.</summary>
    internal static bool Leads(string path)
    {
        try { return Is(path) || Is(LeafStem.Core.Security.StemFiles.RealPath(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    public static bool Is(string path)
    {
        string name = Path.GetFileName(path);
        return Kinds.Contains(Path.GetExtension(name)) || NamesOf.Contains(name) || name.StartsWith(".env", StringComparison.OrdinalIgnoreCase);
    }
}
