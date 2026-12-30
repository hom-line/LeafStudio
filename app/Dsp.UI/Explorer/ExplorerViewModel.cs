using System.Globalization;
using Avalonia.Threading;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>What the 檔案總管 page needs from the rest of the program (tests give their own).</summary>
public sealed class ExplorerServices
{
    /// <summary><c>%LOCALAPPDATA%\Leaf Studio\explorer</c> (the test kit's own folder in tests).</summary>
    public required string DataFolder { get; init; }
    public required ExplorerPlaces Places { get; init; }
    public IRecycleBin RecycleBin { get; init; } = new WindowsRecycleBin();
    public Action<string> OpenInSystem { get; init; } = _ => { };
    /// <summary>用 Leaf Studio 開啟: (where, path); where is a mode key ("collection", "repair", "edit", "translate",
    /// "report", "restore") or "notes".</summary>
    public Action<string, string>? OpenWith { get; init; }
    /// <summary>S6.83e (Q1 A): shows a file in the 工作台 (null: everything opens in Windows).</summary>
    public Action<string>? OpenInEditor { get; init; }
    /// <summary>Which files besides text the 工作台's viewers show.</summary>
    public Func<string, bool>? EditorViews { get; init; }
    /// <summary>S6.83e (Q8 A): 在工作台打開這個資料夾.</summary>
    public Action<string>? OpenFolderInEditor { get; init; }
    public ExplorerProjects? Projects { get; init; }
    /// <summary>S6.23 (H1, H2 A): shows a project in the 專案 page, with the hit (null: its 檔案 tab).</summary>
    public Action<Guid, ExplorerHit?>? OpenProject { get; init; }
    /// <summary>S6.23 (H3 A): Windows' clipboard (null: 剪下／複製／貼上 only inside the 檔案總管).</summary>
    public IFileClipboard? Clipboard { get; init; }
    /// <summary>快速存取's record when the program already has one (null: the 檔案總管 makes its own).</summary>
    public QuickAccessStore? Quick { get; init; }
    /// <summary>「允許在這裡修改」's record and the view of each folder, when shared (null: the 檔案總管 makes its own).</summary>
    public GrantStore? Grants { get; init; }
    public ViewModeStore? Views { get; init; }
    /// <summary>S6.83h (H5 A): the switches of 檢視選項 ▾, shared by every window.</summary>
    public ExplorerOptionsStore? Options { get; init; }
    /// <summary>S6.83h (H7 A): 在新視窗開啟.</summary>
    public Action<string>? OpenInNewWindow { get; init; }
    /// <summary>S6.83h (H9 A): 在終端機開啟: the 工作台 with this folder, its terminal open.</summary>
    public Action<string>? OpenTerminalAt { get; init; }
    /// <summary>S6.83h (H10 A): 問 AI: the files attached in Leaf Chat (never sent); what could not be attached, with why (a text key).</summary>
    public Func<IReadOnlyList<string>, Task<IReadOnlyList<(string Path, string Problem)>>>? AskAi { get; init; }
    /// <summary>S6.83h check: 加到筆記 changed this note (the 專案 page reads it again if it has it open).</summary>
    public Action<Guid>? NoteChanged { get; init; }
    /// <summary>S6.28 (P3 A): set for the 檔案 tab of an open project: shows a folder outside the project (null: 快速存取),
    /// with an item to select, in the ordinary files view.</summary>
    public Action<string?, string?>? Leave { get; init; }
    /// <summary>What was cut or copied here: one for both views, so that a cut in a project is moved elsewhere (S6.28).</summary>
    public ExplorerHeld Held { get; init; } = new();
    /// <summary>S6.28 (P2 A): which headings of the left pane are open.</summary>
    public Design.SectionStore Sections { get; init; } = new();
    /// <summary>新增… and 顯示封存的 in the files view's 專案 section.</summary>
    public Action? NewProject { get; init; }
    public Action<bool>? ShowArchived { get; init; }
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    /// <summary>S6.83f (F2 A): Windows' 新增 list, read only (null: only the 檔案總管's own kinds; tests give a pretend one).</summary>
    public IShellNewRegistry? ShellNew { get; init; }
    /// <summary>The picture Windows shows for an extension (null: Leaf's own glyphs).</summary>
    public Func<string, Avalonia.Media.IImage?>? FileIcon { get; init; }
    /// <summary>VW0a (W6 A): the program's one 復原 list (null: this window keeps its own; tests).</summary>
    public ExplorerHistory? History { get; init; }
    /// <summary>VW0a (W3 A): watches a project's folders while its 檔案 tab is open (null: not watched).</summary>
    public ProjectWatchers? Watchers { get; init; }

    /// <summary>VW0a (W1-W5 A): the projects' file IDs, one for the program.</summary>
    public FileIdKeeper? FileIds { get; init; }

    /// <summary>VW0b (W9 A, B3 A): the pictures of the preview pane, the 詳細資料窗格 and 大圖示 (null: icons only; tests).</summary>
    public Preview.PreviewService? Previews { get; init; }

    /// <summary>VW1 (C9 A): 在畫布中顯示: a project's 畫布 tab, with the card of this file or folder (null: not offered).</summary>
    public Action<Guid, string>? ShowInCanvas { get; init; }

    /// <summary>VW1 (C1 A): 設定 › 實驗功能 has the 專案畫布 on (null: off).</summary>
    public Func<bool>? CanvasOn { get; init; }
}

/// <summary>The files last cut or copied in Leaf Studio, and the mark they carry on Windows' clipboard.</summary>
public sealed class ExplorerHeld
{
    /// <summary>From: the project whose view they were cut in.</summary>
    public (IReadOnlyList<ExplorerItem> Items, bool Cut, ExplorerScope? From)? Files { get; set; }
    public string? Marker { get; set; }
    /// <summary>The last 剪下 or 複製, which may still be on its way to the clipboard.</summary>
    public Task Last { get; set; } = Task.CompletedTask;
}

/// <summary>S6.83e (R2-R4 A): 永久刪除 asks twice. Step 2 shows the names and, for folders, what is in them (null while counted);
/// Enter works there only a second after it appeared (<see cref="Since"/>).</summary>
public sealed record ExplorerForeverAsk(IReadOnlyList<ExplorerItem> Items, int Step, DateTimeOffset Since, (long Bytes, int Files, int Folders)? Size);

/// <summary>A choice the page has to ask about before anything happens.</summary>
public sealed record ExplorerConflictAsk(bool Move, IReadOnlyList<ExplorerItem> Items, string Target, string? Note = null, ExplorerProjectFolder? Source = null,
    ExplorerScope? From = null);

/// <summary>What the preview pane shows: "text", "image" (Bytes), "pdf" (the page draws the first page), "folder" or
/// "info".</summary>
public sealed record ExplorerPreview(string Kind, ExplorerItem Item, string Info, string? Text = null, byte[]? Bytes = null,
    Avalonia.Media.Imaging.Bitmap? Picture = null);

/// <summary>S6.21 (E1-E9 A): the 檔案總管 page's state. Listing, sizes, previews and changes run off the UI thread;
/// results come back on it and raise <see cref="Changed"/>.</summary>
public sealed partial class ExplorerViewModel : IDisposable
{
    public const string HomeKey = "";
    public const long MaxPreviewImage = 20L << 20;
    public const int MaxPreviewText = 64 * 1024, MaxPreviewLines = 200;

    private readonly Func<string, string> _t;
    private readonly ExplorerServices _s;
    private readonly Stack<string?> _back = new(), _forward = new();
    private CancellationTokenSource? _listing, _preview, _size;
    private FileSystemWatcher? _watcher;
    private readonly Timer _debounce;
    private bool _active, _disposed;
    private IReadOnlyList<ExplorerItem> _all = [];

    public ExplorerViewModel(Func<string, string> text, ExplorerServices services)
    {
        _t = text;
        _s = services;
        Directory.CreateDirectory(services.DataFolder);
        Grants = services.Grants ?? new GrantStore(services.DataFolder);
        Quick = services.Quick ?? new QuickAccessStore(services.DataFolder,
            [services.Places.Desktop, services.Places.Downloads, services.Places.Documents, services.Places.Pictures], services.Clock);
        Views = services.Views ?? new ViewModeStore(services.DataFolder);
        Options = services.Options ?? new ExplorerOptionsStore(services.DataFolder);
        Options.Changed += OnOptionChanged;
        Changes = new LeafFileChanges(services.Places, Grants, services.Projects, services.RecycleBin, services.DataFolder, services.History, services.Clock)
        {
            Previews = services.Previews,          // VW0b (B2 A)
        };
        Changes.History.Changed += OnHistoryChanged;
        if (_s.FileIds is { } ids) ids.Found += OnFound;          // VW0a (W2 A)
        Ops = OpsFor(null);
        // a pool timer that posts to the UI thread (the headless test platform does not run DispatcherTimer)
        _debounce = new Timer(_ => Dispatcher.UIThread.Post(() => { if (_active && !_disposed) _ = Refresh(); }), null, Timeout.Infinite, Timeout.Infinite);
        Quick.Changed += () => Dispatcher.UIThread.Post(Notify);
    }

    /// <summary>Raised on the UI thread after anything shown has changed.</summary>
    public event Action? Changed;
    /// <summary>Asks the page to put the cursor in the address bar (Ctrl+L) or the search box (Ctrl+F).</summary>
    public event Action<string>? FocusRequested;

    public GrantStore Grants { get; }
    /// <summary>VW0a: where this window's changes are made (shared checks, records and 復原 list).</summary>
    public LeafFileChanges Changes { get; }
    public QuickAccessStore Quick { get; }
    public ViewModeStore Views { get; }
    public ExplorerPolicy Policy => Ops.Policy;
    public ExplorerOps Ops { get; private set; }
    public ExplorerPlaces Places => _s.Places;

    /// <summary>The folder shown; null = 快速存取 (the start view).</summary>
    public string? Folder { get; private set; }
    public bool IsHome => Folder is null;
    public bool CanBack => _back.Count > 0;
    public bool CanForward => _forward.Count > 0;
    public bool CanUp => Folder is not null;

    public bool Loading { get; private set; }
    /// <summary>The listing is not finished yet but its first part is shown (E8 A).</summary>
    public bool Partial { get; private set; }
    public string? ListError { get; private set; }
    public int HiddenCount { get; private set; }
    public int Working { get; private set; }
    /// <summary>S6.32 (N3 A): how many file actions ended without an error.</summary>
    public int Finished { get; private set; }

    /// <summary>The rows as shown: filtered, searched, sorted (folders first).</summary>
    public IReadOnlyList<ExplorerItem> Items { get; private set; } = [];
    public IReadOnlyList<ExplorerItem> AllItems => _all;
    public IReadOnlyList<ExplorerItem> Selected { get; private set; } = [];

    public ExplorerFilter Filter { get; private set; } = ExplorerFilter.All;
    public string Search { get; private set; } = "";
    public string SortBy { get; private set; } = "name";
    public bool SortDescending { get; private set; }
    /// <summary>S6.83h (H1, H5 A): 隱藏的項目, kept for every folder and window.</summary>
    public bool ShowHidden => Options["hidden"];
    /// <summary>預覽窗格 (H2 A: or 詳細資料窗格, never both). The 專案 page's 檔案 tab keeps its own (its section open or folded).</summary>
    public bool PreviewOpen => InProject ? _projectPreview : Options["preview"];

    private bool _projectPreview = true;
    public string ViewMode { get; private set; } = "details";

    public ExplorerPreview? Preview { get; private set; }
    /// <summary>內容 (E4 A): the selected item's facts; a folder's total size is added when counted.</summary>
    public string? PropertiesText { get; private set; }

    public string Message { get; private set; } = "";
    public bool MessageIsError { get; private set; }

    // ---- questions the page shows in place (never a blocking Windows box)
    public IReadOnlyList<ExplorerItem>? AskingDelete { get; private set; }
    public ExplorerConflictAsk? AskingConflict { get; private set; }
    public string? AskingGrant { get; private set; }
    public ExplorerItem? AskingRun { get; private set; }
    public ExplorerItem? Renaming { get; private set; }

    public IReadOnlyList<ExplorerHit> Hits { get; private set; } = [];
    public bool CanSearchProject => Folder is { } f && (InProject ? Scope is not null : _s.Projects?.ProjectOf(f) is not null);
    public IReadOnlyList<ExplorerProjectFolder> ProjectFolders => _s.Projects?.Folders ?? [];
    public bool ClipboardIsCut => _s.Held.Files?.Cut == true;

    public FolderAccess Access => Folder is { } f ? Policy.Access(f) : FolderAccess.Blocked;
    public bool CanChange => Folder is not null && Policy.CanWrite(Folder);
    public string? GrantedFolder => Folder is { } f ? Grants.Folders.Where(g => ExplorerPaths.Within(f, g)).OrderByDescending(g => g.Length).FirstOrDefault() : null;

    /// <summary>Local drives for 本機 (network drives are never listed, E2 A).</summary>
    public IReadOnlyList<(string Root, string Label)> Drives
    {
        get
        {
            try
            {
                return DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.CDRom)
                    .Select(d => (d.Name, Label(d))).ToList();
            }
            catch (IOException) { return []; }
        }
    }

    private static string Label(DriveInfo d)
    {
        try { return d.IsReady && d.VolumeLabel.Length > 0 ? d.VolumeLabel + " (" + d.Name.TrimEnd('\\') + ")" : d.Name.TrimEnd('\\'); }
        catch (IOException) { return d.Name.TrimEnd('\\'); }
        catch (UnauthorizedAccessException) { return d.Name.TrimEnd('\\'); }
    }

    // ------------------------------------------------------------------ page life

    /// <summary>The page is shown: the project folders are read and the folder is watched again.</summary>
    public async Task Activate()
    {
        _ = LoadShellNew();
        _active = true;
        if (_s.Projects is { } p) await Task.Run(p.Reload);
        await Refresh();          // 快速存取 too: its list was empty on the first visit
    }

    /// <summary>The page was left: no watching, nothing running.</summary>
    public void Deactivate()
    {
        _active = false;
        StopWatch();
        _listing?.Cancel();
        _size?.Cancel();
    }

    // ------------------------------------------------------------------ going places

    /// <summary>Opens <paramref name="path"/> (typed in the address bar or picked). A path that is not local, or a folder
    /// that does not exist, says so and stays where it was.</summary>
    public async Task Go(string? path, bool remember = true)
    {
        if (path is null || path == HomeKey)
        {
            await Show(null, remember);
            return;
        }
        string? full = ExplorerPaths.Normalize(path);
        if (full is null)
        {
            Say(T("explorer.error.not_local"), error: true);
            return;
        }
        if (File.Exists(full) && !Directory.Exists(full))
        {
            await Show(Path.GetDirectoryName(full), remember, select: full);
            return;
        }
        if (!Directory.Exists(full))
        {
            Say(string.Format(CultureInfo.CurrentCulture, T("explorer.error.no_folder"), full), error: true);
            return;
        }
        await Show(full, remember);
    }

    /// <summary>Opens <paramref name="folder"/> with <paramref name="select"/> selected in it.</summary>
    public Task GoSelect(string? folder, string select) => Show(folder, remember: true, select);

    public Task Home() => Show(null, true);

    public async Task Back()
    {
        if (_back.Count == 0) return;
        _forward.Push(Folder);
        await Show(_back.Pop(), remember: false);
    }

    public async Task Forward()
    {
        if (_forward.Count == 0) return;
        _back.Push(Folder);
        await Show(_forward.Pop(), remember: false);
    }

    public Task Up() => Folder is { } f ? Show(ExplorerPaths.Parent(f), true, select: f) : Task.CompletedTask;

    private Task Show(string? folder, bool remember, string? select = null)
    {
        if (!Outside(folder)) return Place(folder, remember, select);
        _s.Leave!(folder, select);
        return Task.CompletedTask;
    }

    private async Task Place(string? folder, bool remember, string? select = null, bool visit = true)
    {
        if (remember && !string.Equals(folder, Folder, StringComparison.OrdinalIgnoreCase))
        {
            _back.Push(Folder);
            _forward.Clear();
        }
        bool moved = !string.Equals(folder, Folder, StringComparison.OrdinalIgnoreCase);
        Folder = folder;
        if (moved)
        {
            Search = "";
            Hits = [];
            Selected = [];
            Preview = null;
            PropertiesText = null;
            CancelQuestions();
            Message = "";
        }
        if (folder is not null)
        {
            ViewMode = Views.For(folder);
            if (visit) Quick.NoteFolder(folder);
        }
        await Load(select is null ? null : [select]);
    }

    /// <summary>Lists the folder again, keeping the selection (E7 A: also after a change by another program).</summary>
    public Task Refresh() => Load(Loading ? _keep : Selected.Select(s => s.FullPath).ToList());

    /// <summary>What is selected once the listing that is running is shown.</summary>
    private IReadOnlyList<string>? _keep;

    private async Task Load(IReadOnlyList<string>? keep)
    {
        _keep = keep;
        _listing?.Cancel();
        StopWatch();
        if (Folder is not { } folder)
        {
            _all = InProject ? [] : HomeItems();
            ListError = null;
            Loading = Partial = false;
            HiddenCount = 0;
            Apply(keep);
            return;
        }
        var cts = _listing = new CancellationTokenSource();
        var token = cts.Token;
        Loading = true;
        Partial = false;
        _all = [];
        Apply(keep);
        bool showHidden = ShowHidden;
        ExplorerListing listing;
        try
        {
            listing = await Task.Run(() => ExplorerLister.List(folder, showHidden, token, first => Dispatcher.UIThread.Post(() =>
            {
                // not Loading: the whole listing was shown before this came through (it has a higher priority)
                if (token.IsCancellationRequested || !ReferenceEquals(_listing, cts) || !Loading) return;
                _all = first;
                Partial = true;
                Apply(keep);
            })), token);
        }
        catch (OperationCanceledException) { return; }
        if (token.IsCancellationRequested || !ReferenceEquals(_listing, cts)) return;
        _all = listing.Items;
        ListError = listing.Error;
        HiddenCount = listing.HiddenCount;
        Loading = Partial = false;
        Apply(keep);
        if (_active && listing.Error is null) Watch(folder);
        Listed?.Invoke();
    }

    /// <summary>快速存取's start view: the pinned and frequent folders and the recent files that still exist.</summary>
    private IReadOnlyList<ExplorerItem> HomeItems()
    {
        var list = new List<ExplorerItem>();
        foreach (string p in Quick.Pinned.Concat(Quick.Frequent.Select(f => f.Path)).Distinct(StringComparer.OrdinalIgnoreCase))
            if (ExplorerLister.ItemAt(p) is { IsFolder: true } item) list.Add(item);
        foreach (var r in Quick.Recent)
            if (ExplorerLister.ItemAt(r.Path) is { IsFolder: false } item) list.Add(item);
        return list;
    }

    /// <summary>The start view's sections: "pinned", "frequent", "recent" (the page draws them under headings).</summary>
    public string SectionOf(ExplorerItem item) =>
        !item.IsFolder ? "recent" : Quick.IsPinned(item.FullPath) ? "pinned" : "frequent";

    // ------------------------------------------------------------------ the list as shown

    public void SetFilter(ExplorerFilter filter)
    {
        Filter = filter;
        Apply(Selected.Select(s => s.FullPath).ToList());
    }

    public void SetSearch(string text)
    {
        // the text box also reports what the page itself put there (coming back to the page keeps the hits, H2 A)
        if ((text ?? "") == Search) return;
        Search = text ?? "";
        Hits = [];
        Apply(Selected.Select(s => s.FullPath).ToList());
    }

    /// <summary>Sorts by "name", "date", "type" or "size"; the same column again turns the order around.</summary>
    public void Sort(string by)
    {
        if (by is not ("name" or "date" or "type" or "size")) return;
        SortDescending = SortBy == by && !SortDescending;
        SortBy = by;
        Apply(Selected.Select(s => s.FullPath).ToList());
    }

    public Task SetShowHidden(bool on)
    {
        Options.Set("hidden", on);
        return Task.CompletedTask;
    }

    /// <summary>S6.83f (F4 A): 大圖示 ("icons"), 中圖示, 小圖示 and 詳細資料.</summary>
    public static readonly IReadOnlyList<string> ViewModes = ["icons", "medium", "small", "details"];

    /// <summary>Whether the view is one of the three 圖示 views.</summary>
    public bool IconView => ViewMode is "icons" or "medium" or "small";

    public void SetViewMode(string mode)
    {
        if (!ViewModes.Contains(mode)) return;
        ViewMode = mode;
        if (Folder is { } f) Views.Set(f, mode);
        Notify();
    }

    public void SetPreview(bool open)
    {
        if (open != PreviewOpen) TogglePreview();
    }

    public void TogglePreview()
    {
        if (!InProject)
        {
            Options.Set("preview", !Options["preview"]);
            return;
        }
        _projectPreview = !_projectPreview;
        if (_projectPreview) _ = LoadPreview();
        Notify();
    }

    private void Apply(IReadOnlyList<string>? keep)
    {
        IEnumerable<ExplorerItem> rows = _all.Where(i => ExplorerKinds.Passes(i, Filter));
        if (Search.Trim().Length > 0) rows = rows.Where(i => i.Name.Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase));
        if (!IsHome)
        {
            var cmp = StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true);
            IOrderedEnumerable<ExplorerItem> ordered = rows.OrderBy(i => i.IsFolder ? 0 : 1);
            ordered = SortBy switch
            {
                "date" => SortDescending ? ordered.ThenByDescending(i => i.ModifiedUtc) : ordered.ThenBy(i => i.ModifiedUtc),
                "type" => SortDescending ? ordered.ThenByDescending(i => TypeText(i), cmp) : ordered.ThenBy(i => TypeText(i), cmp),
                "size" => SortDescending ? ordered.ThenByDescending(i => i.Length) : ordered.ThenBy(i => i.Length),
                _ => ordered,
            };
            rows = SortBy == "name" ? (SortDescending ? ordered.ThenByDescending(i => i.Name, cmp) : ordered.ThenBy(i => i.Name, cmp))
                : ordered.ThenBy(i => i.Name, cmp);
        }
        Items = rows.ToList();
        if (keep is not null)
        {
            var set = new HashSet<string>(keep, StringComparer.OrdinalIgnoreCase);
            Selected = Items.Where(i => set.Contains(i.FullPath)).ToList();
        }
        else Selected = [];
        _ = LoadPreview();
        Notify();
    }

    /// <summary>The type column: 資料夾, or the kind and extension ("PDF 文件", "PNG 圖片", "XYZ 檔案").</summary>
    public string TypeText(ExplorerItem item)
    {
        if (item.IsFolder) return T("explorer.type.folder");
        string ext = item.Extension.TrimStart('.').ToUpperInvariant();
        string kind = T("explorer.type." + item.Kind.ToString().ToLowerInvariant());
        return ext.Length == 0 ? T("explorer.type.other") : string.Format(CultureInfo.CurrentCulture, kind, ext);
    }

    // ------------------------------------------------------------------ selection, status bar

    public void Select(IEnumerable<ExplorerItem> items)
    {
        var list = items.ToList();
        if (list.Count == Selected.Count && list.Select(i => i.FullPath).SequenceEqual(Selected.Select(i => i.FullPath), StringComparer.OrdinalIgnoreCase)) return;
        Selected = list;
        PropertiesText = null;
        _size?.Cancel();
        if (Renaming is { } r && !list.Any(i => string.Equals(i.FullPath, r.FullPath, StringComparison.OrdinalIgnoreCase))) Renaming = null;
        _ = LoadPreview();
        Notify();
    }

    public void SelectAll() => Select(Items);

    /// <summary>「32 個項目，選了 3 個，共 12.4 MB」.</summary>
    public string StatusText
    {
        get
        {
            string text = string.Format(CultureInfo.CurrentCulture, T("explorer.status.items"), Items.Count);
            if (Partial) text += T("explorer.status.more");
            if (Selected.Count > 0)
            {
                text += string.Format(CultureInfo.CurrentCulture, T("explorer.status.selected"), Selected.Count);
                long bytes = Selected.Where(s => !s.IsFolder).Sum(s => s.Length);
                if (Selected.Any(s => !s.IsFolder)) text += string.Format(CultureInfo.CurrentCulture, T("explorer.status.size"), ExplorerLister.Size(bytes));
            }
            if (HiddenCount > 0 && !ShowHidden) text += string.Format(CultureInfo.CurrentCulture, T("explorer.status.hidden"), HiddenCount);
            return text;
        }
    }

    // ------------------------------------------------------------------ preview and 內容

    private async Task LoadPreview()
    {
        _preview?.Cancel();
        if (!PreviewOpen || Selected.Count != 1)
        {
            if (Preview is not null)
            {
                Preview = null;
                Notify();
            }
            return;
        }
        var item = Selected[0];
        var cts = _preview = new CancellationTokenSource();
        string info = Facts(item);
        ExplorerPreview result;
        try
        {
            var scope = Scope;
            result = await Task.Run(() => scope?.RootOf(item.FullPath) is { } root && !item.IsFolder
                ? ProjectPreview(root, item, info, cts.Token) : MakePreview(item, info, cts.Token), cts.Token);
        }
        catch (OperationCanceledException) { return; }
        if (cts.IsCancellationRequested || !ReferenceEquals(_preview, cts)) return;
        if (result.Picture is null && result.Kind is "image" or "pdf" && HasPreviews)
        {
            // VW0b (B3 A): the picture from the preview service; the pane is shown once, with it
            var picture = await Picture(item, global::DuplexScanPDF.Shell.UI.Preview.PreviewService.Pane, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(_preview, cts)) return;
            // a PDF stays a PDF (its info is shown when no page could be drawn); a project's picture that cannot be read says why
            result = picture is not null ? result with { Picture = picture }
                : result.Kind == "image" && Scope?.RootOf(item.FullPath) is not null
                    ? result with { Kind = "info", Info = result.Info + "\n" + T("projects.preview.reason.format") }
                    : result;
        }
        Preview = result;
        Notify();
    }

    private static ExplorerPreview MakePreview(ExplorerItem item, string info, CancellationToken cancel)
    {
        if (item.IsFolder) return new ExplorerPreview("folder", item, info);
        try
        {
            switch (item.Kind)
            {
                case ExplorerKind.Image:          // VW0b (W9 A): the picture is made small by the preview service, never read whole here
                    return new ExplorerPreview("image", item, info);
                case ExplorerKind.Pdf:
                    return new ExplorerPreview("pdf", item, info);
                case ExplorerKind.Note:
                    using (var f = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        var buffer = new byte[(int)Math.Min(MaxPreviewText, f.Length)];
                        int read = f.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                        cancel.ThrowIfCancellationRequested();
                        string text = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
                        var lines = text.Split('\n');
                        if (lines.Length > MaxPreviewLines) text = string.Join('\n', lines.Take(MaxPreviewLines));
                        return new ExplorerPreview("text", item, info, Text: text);
                    }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new ExplorerPreview("info", item, info);
    }

    /// <summary>The facts of one item: type, size, modified (and link).</summary>
    public string Facts(ExplorerItem item)
    {
        var lines = new List<string>
        {
            item.Name,
            T("explorer.col.type") + "：" + TypeText(item),
            T("explorer.col.modified") + "：" + item.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        };
        if (!item.IsFolder) lines.Add(T("explorer.col.size") + "：" + ExplorerLister.Size(item.Length) + " (" + item.Length.ToString("N0", CultureInfo.InvariantCulture) + " B)");
        if (item.IsLink) lines.Add(T("explorer.link"));
        lines.Add(item.FullPath);
        return string.Join("\n", lines);
    }

    /// <summary>內容: the facts; a folder's size, files and folders are counted in the background.</summary>
    /// <summary>內容 of the one selected item, or of <paramref name="of"/> (S6.83e Q8 A: the folder that is open).</summary>
    public async Task ShowProperties(ExplorerItem? of = null)
    {
        if (of is null && Selected.Count != 1) return;
        var item = of ?? Selected[0];
        if (!InProject) Options.Set("details", true);          // S6.83h (H2 A): 內容 opens the 詳細資料窗格
        PropertiesText = Facts(item);
        Notify();
        if (!item.IsFolder) return;
        _size?.Cancel();
        var cts = _size = new CancellationTokenSource();
        PropertiesText += "\n" + T("explorer.props.counting");
        Notify();
        try
        {
            var (bytes, files, folders) = await Task.Run(() => ExplorerLister.FolderSize(item.FullPath, cts.Token), cts.Token);
            if (!ReferenceEquals(_size, cts)) return;
            PropertiesText = Facts(item) + "\n" + string.Format(CultureInfo.CurrentCulture, T("explorer.props.folder"), ExplorerLister.Size(bytes), files, folders);
        }
        catch (OperationCanceledException) { return; }
        Notify();
    }

    public void CloseProperties()
    {
        _size?.Cancel();
        PropertiesText = null;
        Notify();
    }

    // ------------------------------------------------------------------ opening

    /// <summary>Enter or a double click: a folder opens here; a program asks first (E9 A); anything else opens with
    /// Windows' default program.</summary>
    public Task Open(ExplorerItem? item)
    {
        if (item is null) return Task.CompletedTask;
        if (item.IsFolder) return Go(item.FullPath);
        if (ExplorerKinds.IsProgram(item.FullPath))
        {
            CancelQuestions();
            AskingRun = item;
            Notify();
            return Task.CompletedTask;
        }
        if (_s.OpenInEditor is { } bench && ExplorerKinds.OpensInEditor(item.FullPath, _s.EditorViews))
        {
            try
            {
                bench(item.FullPath);
                Quick.NoteFile(item.FullPath);
            }
            catch (Exception e) when (e is IOException or InvalidOperationException) { Say(T("explorer.error.workbench"), error: true); }
            return Task.CompletedTask;
        }
        OpenFile(item.FullPath);
        return Task.CompletedTask;
    }

    /// <summary>S6.83e (Q8 A): 在工作台打開這個資料夾 (null: not offered).</summary>
    public bool CanOpenFolderInEditor => _s.OpenFolderInEditor is not null && Folder is not null && !IsHome;

    public void OpenFolderInEditor()
    {
        if (CanOpenFolderInEditor) _s.OpenFolderInEditor!(Folder!);
    }

    /// <summary>S6.83e (Q6 A): 新增 ▸ on a folder of the list makes it in that folder: it is opened first.</summary>
    public async Task NewFileIn(string folder, string kind)
    {
        if (!string.Equals(folder, Folder, StringComparison.OrdinalIgnoreCase)) await Go(folder);
        if (kind == "folder") await NewFolder();
        else await NewFile(kind);
    }

    /// <summary>S6.83e (Q1 A): 用 Windows 預設程式開啟, for a file a double click shows in the 工作台.</summary>
    public bool CanOpenInWindows => Selected.Count == 1 && !Selected[0].IsFolder && _s.OpenInEditor is not null && ExplorerKinds.OpensInEditor(Selected[0].FullPath, _s.EditorViews);

    public void OpenInWindows()
    {
        if (!CanOpenInWindows) return;
        OpenFile(Selected[0].FullPath);
    }

    /// <summary>S6.83e (Q2, Q3 A): what 新增 makes: (kind, the key of its name, its extension).</summary>
    public static readonly IReadOnlyList<(string Kind, string Name, string Extension)> NewKinds =
    [
        ("text", "explorer.new.text.name", ".txt"),
        ("md", "explorer.new.md.name", ".md"),
        ("py", "explorer.new.py.name", ".py"),
        ("ipynb", "explorer.new.ipynb.name", ".ipynb"),
    ];

    /// <summary>A Notebook with one empty code cell (nbformat 4.5).</summary>
    internal static byte[] Blank(string kind) => kind == "ipynb"
        ? System.Text.Encoding.UTF8.GetBytes("{\n \"cells\": [\n  {\n   \"cell_type\": \"code\",\n   \"execution_count\": null,\n   \"id\": \""
            + Guid.NewGuid().ToString("N")[..8] + "\",\n   \"metadata\": {},\n   \"outputs\": [],\n   \"source\": []\n  }\n ],\n \"metadata\": {},\n \"nbformat\": 4,\n \"nbformat_minor\": 5\n}\n")
        : [];

    private string? _openAfterRename;

    private Task<IReadOnlyList<ShellNewKind>>? _shellNew;

    /// <summary>S6.83f (F2 A): Windows' 新增 kinds, read once on a pool thread (empty while read, or without one).</summary>
    public IReadOnlyList<ShellNewKind> ShellNewKinds => _shellNew is { IsCompletedSuccessfully: true } t ? t.Result : [];

    /// <summary>Starts reading Windows' 新增 list (once); the task ends when it is read.</summary>
    public Task<IReadOnlyList<ShellNewKind>> LoadShellNew() => _shellNew ??= _s.ShellNew is { } reg
        ? Task.Run(() => ExplorerShellNew.Kinds(reg))
        : Task.FromResult<IReadOnlyList<ShellNewKind>>([]);

    public Avalonia.Media.IImage? FileIcon(string extension) => _s.FileIcon?.Invoke(extension);

    /// <summary>A new file of one of Windows' kinds here: named 新增 Microsoft Word 文件.docx and so on, not taken; then
    /// renamed first, as the 檔案總管's own kinds.</summary>
    public async Task NewShellFile(ShellNewKind kind)
    {
        if (Folder is not { } folder) return;
        if (!CanChange)
        {
            Say(WhyReadOnly(null), error: true);
            return;
        }
        string stem = ExplorerKinds.IsFileName(string.Format(CultureInfo.CurrentCulture, T("explorer.new.shell.name"), kind.Name) + kind.Extension)
            ? string.Format(CultureInfo.CurrentCulture, T("explorer.new.shell.name"), kind.Name) : T("explorer.new.text.name");
        string name = stem + kind.Extension;
        for (int n = 2; Directory.Exists(Path.Combine(folder, name)) || File.Exists(Path.Combine(folder, name)); n++)
            name = stem + " (" + n.ToString(CultureInfo.InvariantCulture) + ")" + kind.Extension;
        var content = await Task.Run(() => ExplorerShellNew.Content(kind));
        if (content is null)
        {
            Say(T("explorer.error.template"), error: true);
            return;
        }
        var r = await Change(ops => ops.CreateFile(folder, name, content));
        if (!r.Ok)
        {
            Say(Error(r.Code), error: true);
            return;
        }
        await Remember("new", [(null, r.Target!)]);
        await Load([r.Target!]);
        Renaming = Selected.FirstOrDefault();
        Notify();
    }

    /// <summary>新增 ▸ on a folder of the list with one of Windows' kinds: that folder is opened first.</summary>
    public async Task NewShellFileIn(string folder, ShellNewKind kind)
    {
        if (!string.Equals(folder, Folder, StringComparison.OrdinalIgnoreCase)) await Go(folder);
        await NewShellFile(kind);
    }

    /// <summary>S6.83e (Q2-Q4 A): a new file here, its name not taken; then it is renamed, and Enter opens it in the 工作台.</summary>
    public async Task NewFile(string kind)
    {
        if (Folder is not { } folder || NewKinds.FirstOrDefault(k => k.Kind == kind) is not { Kind: not null } what) return;
        if (!CanChange)
        {
            Say(WhyReadOnly(null), error: true);
            return;
        }
        string stem = T(what.Name), name = stem + what.Extension;
        for (int n = 2; Directory.Exists(Path.Combine(folder, name)) || File.Exists(Path.Combine(folder, name)); n++)
            name = stem + " (" + n.ToString(CultureInfo.InvariantCulture) + ")" + what.Extension;
        byte[] content = Blank(kind);
        var r = await Change(ops => ops.CreateFile(folder, name, content));
        if (!r.Ok)
        {
            Say(Error(r.Code), error: true);
            return;
        }
        await Remember("new", [(null, r.Target!)]);
        await Load([r.Target!]);
        Renaming = Selected.FirstOrDefault();
        _openAfterRename = Renaming?.FullPath;
        Notify();
    }

    public void ConfirmRun(bool yes)
    {
        var item = AskingRun;
        AskingRun = null;
        if (yes && item is not null) OpenFile(item.FullPath);
        Notify();
    }

    private void OpenFile(string path)
    {
        try
        {
            _s.OpenInSystem(path);
            Quick.NoteFile(path);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Say(T("explorer.error.open"), error: true);
        }
    }

    /// <summary>用 Leaf Studio 開啟 choices for the selection (E4 A): a PDF to ①②③④⑤, pictures to ⑥ or the notes,
    /// sound to the notes.</summary>
    public IReadOnlyList<string> OpenWithChoices()
    {
        if (Selected.Count != 1 || Selected[0].IsFolder || _s.OpenWith is null) return [];
        return Selected[0].Kind switch
        {
            ExplorerKind.Pdf => ["collection", "repair", "edit", "translate", "report"],
            ExplorerKind.Image => ["restore", "collection", "notes"],
            ExplorerKind.Audio => ["notes"],
            _ => [],
        };
    }

    public void OpenWith(string where)
    {
        if (Selected.Count != 1 || !OpenWithChoices().Contains(where)) return;
        string path = Selected[0].FullPath;
        Quick.NoteFile(path);
        _s.OpenWith!(where, path);
    }

    // ------------------------------------------------------------------ 剪下, 複製, 貼上, 拖曳

    /// <summary>Dragging items onto a folder: moves them (copies with Ctrl, or from another drive like Windows).</summary>
    public Task Drop(IReadOnlyList<ExplorerItem> items, string target, bool copy)
    {
        if (items.Count == 0) return Task.CompletedTask;
        if (items.Any(i => string.Equals(i.FullPath, target, StringComparison.OrdinalIgnoreCase))) return Task.CompletedTask;
        bool otherDrive = items.Any(i => !string.Equals(Path.GetPathRoot(i.FullPath), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase));
        return Transfer(items, target, move: !copy && !otherDrive, ExplorerConflict.Ask);
    }

    /// <summary><paramref name="note"/> is said after a copy that worked; <paramref name="refused"/> are items that were
    /// already turned away.</summary>
    private async Task<IReadOnlyList<ExplorerOpResult>> Transfer(IReadOnlyList<ExplorerItem> items, string target, bool move, ExplorerConflict choice,
        string? note = null, IReadOnlyList<ExplorerOpResult>? refused = null, ExplorerScope? from = null)
    {
        if (!Writable(target)) return [];
        var results = await Change(ops => move ? ops.Move(items, target, choice) : ops.Copy(items, target, choice), from);
        var worked = results.Where(r => r.Ok && r.Target is not null).ToList();
        bool otherDrive = move && worked.Any(r => !string.Equals(Path.GetPathRoot(r.Source), Path.GetPathRoot(r.Target), StringComparison.OrdinalIgnoreCase));
        if (worked.Count > 0) await Remember(otherDrive ? "moved_other" : move ? "move" : "copy", worked.Select(r => ((string?)(move ? r.Source : null), r.Target!)));
        var exists = results.Where(r => r.Outcome == "exists").Select(r => items.First(i => i.FullPath == r.Source)).ToList();
        Report([.. results, .. refused ?? []], move ? "explorer.done.moved" : "explorer.done.copy", note);
        if (exists.Count > 0)
        {
            CancelQuestions();
            AskingConflict = new ExplorerConflictAsk(move, exists, target, note, From: from);
        }
        await Refresh();
        return results;
    }

    /// <summary>取代／略過／保留兩者 for the items whose name was taken (<see cref="ExplorerConflict.Ask"/> = cancel).</summary>
    public async Task ResolveConflict(ExplorerConflict choice)
    {
        var ask = AskingConflict;
        AskingConflict = null;
        if (ask is null || choice == ExplorerConflict.Ask)
        {
            Notify();
            return;
        }
        // the items as they were listed: if another program changed one meanwhile, FILE_CHANGED stops it
        if (ask.Source is { } source) await CopyAsSources(ask.Items, source, choice);
        else await Transfer(ask.Items, ask.Target, ask.Move, choice, ask.Note, from: ask.From);
    }

    // ------------------------------------------------------------------ 新資料夾, 改名, 刪除

    public async Task NewFolder()
    {
        if (Folder is not { } folder) return;
        if (!CanChange)
        {
            Say(WhyReadOnly(null), error: true);
            return;
        }
        string name = T("explorer.new_folder.name");
        for (int n = 2; Directory.Exists(Path.Combine(folder, name)) || File.Exists(Path.Combine(folder, name)); n++)
            name = T("explorer.new_folder.name") + " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
        var r = await Change(ops => ops.CreateFolder(folder, name));
        if (!r.Ok)
        {
            Say(Error(r.Code), error: true);
            return;
        }
        await Remember("new", [(null, r.Target!)]);
        await Load([r.Target!]);
        Renaming = Selected.FirstOrDefault();
        Notify();
    }

    /// <summary>F2: the selected item's name becomes editable.</summary>
    public void StartRename()
    {
        if (Selected.Count != 1 || IsHome) return;
        if (!CanChange)
        {
            Say(WhyReadOnly(null), error: true);
            return;
        }
        CancelQuestions();
        Renaming = Selected[0];
        _openAfterRename = null;
        Notify();
    }

    public void CancelRename()
    {
        Renaming = null;
        _openAfterRename = null;
        Notify();
    }

    public async Task Rename(string newName)
    {
        if (Renaming is not { } item) return;
        newName = WithExtension(item, newName);          // S6.83h (H4 A)
        if (AskExtension(item, newName)) return;
        Renaming = null;
        bool open = string.Equals(_openAfterRename, item.FullPath, StringComparison.OrdinalIgnoreCase);
        _openAfterRename = null;
        if (newName == item.Name)
        {
            Notify();
            if (open) await Open(item);
            return;
        }
        var r = await Change(ops => ops.Rename(item, newName));
        if (r.Ok)
        {
            Say(string.Format(CultureInfo.CurrentCulture, T("explorer.done.renamed"), newName));
            await Remember("rename", [(item.FullPath, r.Target!)]);
            await Load([r.Target!]);
            if (open && Selected.FirstOrDefault(i => string.Equals(i.FullPath, r.Target, StringComparison.OrdinalIgnoreCase)) is { } made) await Open(made);
        }
        else
        {
            Say(Error(r.Code), error: true);
            await Refresh();
        }
    }

    /// <summary>Delete: asks once (E4 A: to the 資源回收筒, which can put things back).</summary>
    public void AskDelete()
    {
        if (Selected.Count == 0 || IsHome) return;
        if (!CanChange)
        {
            Say(WhyReadOnly(null), error: true);
            return;
        }
        CancelQuestions();
        AskingDelete = Selected.ToList();
        Notify();
    }

    /// <summary>S6.83e (R3 A): Enter does nothing in step 2 for this long.</summary>
    public static readonly TimeSpan ForeverEnterWait = TimeSpan.FromSeconds(1);

    public ExplorerForeverAsk? AskingForever { get; private set; }
    private CancellationTokenSource? _foreverSize;

    public bool CanDeleteForever => Selected.Count > 0 && !IsHome && CanChange;

    /// <summary>Shift+Delete, or 永久刪除 in the menu or the rail: step 1 of the two questions.</summary>
    public void AskForever()
    {
        if (Selected.Count == 0 || IsHome) return;
        if (!CanChange)
        {
            Say(WhyReadOnly(null), error: true);
            return;
        }
        CancelQuestions();
        AskingForever = new ExplorerForeverAsk(Selected.ToList(), 1, _s.Clock.GetUtcNow(), null);
        Notify();
    }

    /// <summary>A button: step 1 goes to step 2; step 2 deletes, once what is in it was counted. No: nothing is deleted.</summary>
    public async Task ConfirmForever(bool yes)
    {
        var ask = AskingForever;
        if (ask is null) return;
        if (!yes)
        {
            CancelForever();
            return;
        }
        if (ask.Step == 1)
        {
            var items = ask.Items;
            bool folders = items.Any(i => i.IsFolder);
            AskingForever = ask with { Step = 2, Since = _s.Clock.GetUtcNow(), Size = folders ? null : (items.Sum(i => i.Length), items.Count, 0) };
            Notify();
            if (!folders) return;
            _foreverSize?.Cancel();
            var cts = _foreverSize = new CancellationTokenSource();
            try
            {
                var size = await Task.Run(() =>
                {
                    long bytes = 0;
                    int files = 0, dirs = 0;
                    foreach (var i in items)
                    {
                        if (!i.IsFolder) { bytes += i.Length; files++; continue; }
                        var (b, f, d) = ExplorerLister.FolderSize(i.FullPath, cts.Token);
                        bytes += b; files += f; dirs += d + 1;
                    }
                    return (bytes, files, dirs);
                }, cts.Token);
                if (ReferenceEquals(_foreverSize, cts) && AskingForever is { Step: 2 } now && ReferenceEquals(now.Items, items)) AskingForever = now with { Size = size };
            }
            catch (OperationCanceledException) { return; }
            Notify();
            return;
        }
        if (ask.Size is null) return;          // R4 A: not before it was counted
        AskingForever = null;
        _foreverSize?.Cancel();
        Notify();
        var results = await Change(ops => ops.DeleteForever(ask.Items));
        await Remember("forever", results.Where(r => r.Ok).Select(r => ((string?)null, r.Source)));
        Report(results, "explorer.done.deleted_forever");
        await Refresh();
    }

    /// <summary>Enter while asking: as the button of the step, but not in step 2's first second (R3 A).</summary>
    public Task EnterForever()
    {
        if (AskingForever is not { } ask) return Task.CompletedTask;
        if (ask.Step == 2 && _s.Clock.GetUtcNow() - ask.Since < ForeverEnterWait) return Task.CompletedTask;
        return ConfirmForever(true);
    }

    private void CancelForever()
    {
        _foreverSize?.Cancel();
        AskingForever = null;
        Notify();
    }

    public async Task ConfirmDelete(bool yes)
    {
        var items = AskingDelete;
        AskingDelete = null;
        if (!yes || items is null)
        {
            Notify();
            return;
        }
        var results = await Change(ops => ops.Delete(items));
        await Remember("delete", results.Where(r => r.Ok).Select(r => ((string?)null, r.Source)));
        Report(results, "explorer.done.deleted");
        await Refresh();
    }

    // ------------------------------------------------------------------ 允許在這裡修改 (E2 A)

    public void AskGrant()
    {
        if (Folder is not { } f || InProject) return;          // the project view follows the project's own setting
        if (Policy.WhyNotGrant(f) is { } why)
        {
            Say(T("explorer.grant.no." + why), error: why != "allowed");
            return;
        }
        CancelQuestions();
        AskingGrant = f;
        Notify();
    }

    public void ConfirmGrant(bool yes)
    {
        string? f = AskingGrant;
        AskingGrant = null;
        if (yes && f is not null)
        {
            if (Policy.Grant(f) is { } why) Say(T("explorer.grant.no." + why), error: true);
            else Say(T("explorer.grant.done"));
        }
        Notify();
    }

    /// <summary>收回: changes are no longer allowed in the allowed folder that holds the current one.</summary>
    public void Revoke()
    {
        if (GrantedFolder is { } g && Grants.Remove(g)) Say(string.Format(CultureInfo.CurrentCulture, T("explorer.grant.revoked"), g));
        Notify();
    }

    // ------------------------------------------------------------------ 快速存取

    public void Pin(string path)
    {
        Quick.Pin(path);
        Say(T("explorer.done.pinned"));
    }

    public void Unpin(string path) => Quick.Unpin(path);

    public async Task ClearHistory()
    {
        Quick.ClearHistory();
        if (IsHome) await Refresh();
    }

    public async Task SetRecording(bool on)
    {
        Quick.SetRecording(on);
        if (IsHome) await Refresh();
    }

    public async Task RemoveFromQuick(ExplorerItem item)
    {
        if (item.IsFolder) Quick.RemoveFrequent(item.FullPath);
        else Quick.RemoveRecent(item.FullPath);
        if (IsHome) await Refresh();
    }

    // ------------------------------------------------------------------ 搜尋專案內容

    public async Task SearchProject()
    {
        if (Folder is not { } f || _s.Projects is not { } p || Search.Trim().Length == 0) return;
        string q = Search;
        var scope = Scope;
        var hits = await Busy(() => scope is null ? p.Search(f, q) : p.Search(scope.Project, q));
        if (Search != q) return;
        Hits = hits;
        if (hits.Count == 0) Say(T("explorer.search.none"));
        Notify();
    }

    public void ClearHits()
    {
        Hits = [];
        Notify();
    }

    // ------------------------------------------------------------------ keyboard (E6 A)

    public void RequestFocus(string where) => FocusRequested?.Invoke(where);

    // ------------------------------------------------------------------ watching (E7 A)

    private void Watch(string folder)
    {
        StopWatch();
        try
        {
            var w = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
            };
            FileSystemEventHandler changed = (_, _) => RefreshSoon();
            w.Created += changed;
            w.Deleted += changed;
            w.Changed += changed;
            w.Renamed += (_, _) => RefreshSoon();
            w.Error += (_, _) => RefreshSoon();
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException) { _watcher = null; }
    }

    /// <summary>On the watcher's thread, maybe still once after the page was closed.</summary>
    private void RefreshSoon()
    {
        try { _debounce.Change(500, Timeout.Infinite); }
        catch (ObjectDisposedException) { }
    }

    private void StopWatch()
    {
        _debounce.Change(Timeout.Infinite, Timeout.Infinite);
        if (_watcher is { } w)
        {
            w.EnableRaisingEvents = false;
            w.Dispose();
            _watcher = null;
        }
    }

    /// <summary>Whether the current folder is watched (tests).</summary>
    public bool Watching => _watcher is not null;

    // ------------------------------------------------------------------ helpers

    private async Task<TResult> Busy<TResult>(Func<TResult> work)
    {
        Working++;
        Notify();
        try { return await Task.Run(work); }
        finally
        {
            Working--;
            Notify();
        }
    }

    private void Report(IReadOnlyList<ExplorerOpResult> results, string doneKey, string? note = null)
    {
        int done = results.Count(r => r.Ok), links = results.Sum(r => r.LinksSkipped);
        var failed = results.Where(r => r.Outcome == "failed").ToList();
        string text = done > 0 ? string.Format(CultureInfo.CurrentCulture, T(doneKey), done) + note : "";
        if (links > 0) text += string.Format(CultureInfo.CurrentCulture, T("explorer.done.links"), links);
        if (failed.Count > 0)
        {
            string why = string.Join("；", failed.Take(3).Select(f => Path.GetFileName(f.Source) + "：" + Error(f.Code)));
            text += (text.Length > 0 ? " " : "") + string.Format(CultureInfo.CurrentCulture, T("explorer.error.some"), failed.Count, why);
        }
        if (done > 0 && failed.Count == 0) Finished++;
        if (text.Length > 0) Say(text, error: failed.Count > 0);
    }

    /// <summary>The words for an error code (FILE_CHANGED, SOURCE_IN_USE…).</summary>
    public string Error(string? code)
    {
        string key = "explorer.code." + (code ?? "failed").Split(':')[0].ToLowerInvariant();
        string text = T(key);
        return text == key ? (code ?? "") : string.Format(CultureInfo.CurrentCulture, text, code?.Split(':', 2) is [_, var name] ? name : "");
    }

    private void CancelQuestions()
    {
        AskingDelete = null;
        AskingConflict = null;
        AskingGrant = null;
        AskingRun = null;
        AskingSource = null;
        AskingUnsource = null;
        Renaming = null;
        _openAfterRename = null;
        _foreverSize?.Cancel();
        AskingForever = null;
        AskingExtension = null;          // S6.83h (H4 A)
    }

    /// <summary>Esc: closes whatever question is open.</summary>
    public void Escape()
    {
        CancelQuestions();
        Hits = [];
        Notify();
    }

    private void Say(string text, bool error = false)
    {
        Message = text;
        MessageIsError = error;
        Notify();
        if (!_disposed) Toasted?.Invoke(text, error);
    }

    /// <summary>S6.83g (G7 A): what was just said, for the line that fades away (the message line keeps it too).</summary>
    public event Action<string, bool>? Toasted;

    private void Notify()
    {
        if (!_disposed) Changed?.Invoke();
    }

    public string T(string key) => _t(key);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopWatch();
        _debounce.Dispose();
        _listing?.Cancel();
        _preview?.Cancel();
        _size?.Cancel();
        _count?.Cancel();
        Options.Changed -= OnOptionChanged;
        Changes.History.Changed -= OnHistoryChanged;
        if (_s.FileIds is { } ids) ids.Found -= OnFound;
        StopProjectWatch();
    }
}
