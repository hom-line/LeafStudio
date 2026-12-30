using System.Globalization;
using Avalonia.Threading;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>S6.83h: 檢視選項 ▾ (H1-H5 A), the 詳細資料窗格 and its 計算大小 (H2, H12 A), 複製路徑 in four ways (H8 A),
/// 在新視窗開啟 (H7 A), 在終端機開啟 (H9 A) and 問 AI (H10 A).</summary>
public sealed partial class ExplorerViewModel
{
    public ExplorerOptionsStore Options { get; }

    /// <summary>詳細資料窗格 (H2 A: or 預覽窗格, never both); not on the 專案 page.</summary>
    public bool DetailsOpen => !InProject && Options["details"];
    /// <summary>項目核取方塊 (H3 A).</summary>
    public bool ShowChecks => Options["checks"];
    /// <summary>副檔名 (H4 A: shown unless turned off).</summary>
    public bool ShowExtensions => Options["extensions"];

    /// <summary>Turns a switch of 檢視選項 ▾ on or off; every window follows.</summary>
    public void SetOption(string key, bool on) => Options.Set(key, on);

    private void OnOptionChanged(string key)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnOptionChanged(key));
            return;
        }
        if (_disposed) return;
        if (key == "hidden")
        {
            _ = Refresh();
            return;
        }
        if (key == "preview") _ = LoadPreview();
        Notify();
    }

    // ------------------------------------------------------------------ 副檔名 (H4 A)

    /// <summary>The name as shown: without its extension when 副檔名 is off (a folder, or a name that is only an extension, stays whole).</summary>
    public string DisplayName(ExplorerItem item)
    {
        if (ShowExtensions || item.IsFolder) return item.Name;
        string stem = Path.GetFileNameWithoutExtension(item.Name);
        return stem.Length > 0 ? stem : item.Name;
    }

    /// <summary>What the name box starts with when renaming.</summary>
    public string RenameText(ExplorerItem item) => DisplayName(item);

    /// <summary>副檔名 off: only the name before it is typed, so the extension is kept.</summary>
    private string WithExtension(ExplorerItem item, string typed) =>
        !ShowExtensions && !item.IsFolder && DisplayName(item) != item.Name && typed.Trim().Length > 0 ? typed + item.Extension : typed;

    /// <summary>The rename that waits for 「改了副檔名…」 to be answered.</summary>
    public (ExplorerItem Item, string Name)? AskingExtension { get; private set; }

    private string? _extensionAgreed;

    /// <summary>副檔名 shown and changed: asks first (H4 A). True when it asked.</summary>
    private bool AskExtension(ExplorerItem item, string name)
    {
        if (item.IsFolder || item.Extension.Length == 0 || name.Trim().Length == 0) return false;
        if (string.Equals(Path.GetExtension(name), item.Extension, StringComparison.OrdinalIgnoreCase)) return false;
        if (_extensionAgreed == item.FullPath + "|" + name) return false;
        Renaming = null;
        AskingExtension = (item, name);
        Notify();
        return true;
    }

    public async Task ConfirmExtension(bool yes)
    {
        if (AskingExtension is not { } ask) return;
        AskingExtension = null;
        if (!yes)
        {
            Notify();
            return;
        }
        _extensionAgreed = ask.Item.FullPath + "|" + ask.Name;
        Renaming = ask.Item;
        try { await Rename(ask.Name); }
        finally { _extensionAgreed = null; }
    }

    // ------------------------------------------------------------------ 詳細資料窗格 (H2, H12 A)

    private CancellationTokenSource? _count;
    private readonly Dictionary<string, (DateTime Modified, long Bytes, int Files, int Folders)> _sizes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A folder's size is being counted (計算大小).</summary>
    public bool SizeCounting => _count is not null;

    /// <summary>The folder 計算大小 would count: the one selected, or the one open when nothing is.</summary>
    public ExplorerItem? SizeTarget => Selected.Count == 1 ? (Selected[0].IsFolder ? Selected[0] : null)
        : Selected.Count == 0 && Folder is { } f ? ExplorerLister.ItemAt(f) : null;

    /// <summary>Whether its size is known (counted, and the folder has not changed since).</summary>
    public bool SizeKnown => SizeTarget is { } t && KnownSize(t) is not null;

    private (long Bytes, int Files, int Folders)? KnownSize(ExplorerItem folder) =>
        _sizes.TryGetValue(folder.FullPath, out var s) && s.Modified == folder.ModifiedUtc ? (s.Bytes, s.Files, s.Folders) : null;

    /// <summary>What the 詳細資料窗格 says: one item's facts, several items' count and size, or the open folder's.</summary>
    public string DetailsText
    {
        get
        {
            if (IsHome) return T("explorer.details.none");
            if (Selected.Count > 1)
            {
                long bytes = Selected.Where(s => !s.IsFolder).Sum(s => s.Length);
                return Selected.Any(s => !s.IsFolder)
                    ? string.Format(CultureInfo.CurrentCulture, T("explorer.details.many"), Selected.Count, ExplorerLister.Size(bytes))
                    : string.Format(CultureInfo.CurrentCulture, T("explorer.details.many_folders"), Selected.Count);
            }
            var item = Selected.Count == 1 ? Selected[0] : Folder is { } f ? ExplorerLister.ItemAt(f) : null;
            if (item is null) return T("explorer.details.none");
            var lines = new List<string> { Facts(item) };
            if (Created(item) is { } made)
                lines.Insert(1, T("explorer.details.created") + "：" + made.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            if (Selected.Count == 0) lines.Add(string.Format(CultureInfo.CurrentCulture, T("explorer.details.here"), Items.Count));
            if (_s.Projects?.ProjectOf(item.FullPath) is { } project)
                lines.Add(string.Format(CultureInfo.CurrentCulture, T("explorer.details.project"), project.Name,
                    T(Policy.CanWrite(item.FullPath) ? "explorer.project.writable" : "explorer.project.read_only")));
            if (item.IsFolder && KnownSize(item) is { } size)
                lines.Add(string.Format(CultureInfo.CurrentCulture, T("explorer.props.folder"), ExplorerLister.Size(size.Bytes), size.Files, size.Folders));
            else if (item.IsFolder && SizeCounting) lines.Add(T("explorer.details.counting"));
            return string.Join("\n", lines);
        }
    }

    private static DateTime? Created(ExplorerItem item)
    {
        try { return item.IsFolder ? Directory.GetCreationTimeUtc(item.FullPath) : File.GetCreationTimeUtc(item.FullPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>計算大小 (H12 A): counted in the background, can be stopped; kept until the folder changes.</summary>
    public async Task CountSize()
    {
        if (SizeTarget is not { } folder) return;
        _count?.Cancel();
        var cts = _count = new CancellationTokenSource();
        Notify();
        try
        {
            var (bytes, files, folders) = await Task.Run(() => ExplorerLister.FolderSize(folder.FullPath, cts.Token), cts.Token);
            if (!ReferenceEquals(_count, cts)) return;
            _sizes[folder.FullPath] = (folder.ModifiedUtc, bytes, files, folders);
            if (_sizes.Count > 200) _sizes.Remove(_sizes.Keys.First());
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_count, cts)) _count = null;
            if (!_disposed) Notify();
        }
    }

    public void CancelCount()
    {
        if (_count is not { } c) return;
        _count = null;
        c.Cancel();
        Notify();
    }

    // ------------------------------------------------------------------ 複製路徑 (H8 A)

    public static readonly IReadOnlyList<string> PathFormats = ["full", "name", "quoted", "folder"];

    /// <summary>The selection's paths in one of <see cref="PathFormats"/>, one a line.</summary>
    public string PathText(string format) => string.Join(Environment.NewLine, Selected.Select(s => format switch
    {
        "name" => s.Name,
        "quoted" => "\"" + s.FullPath + "\"",
        "folder" => Path.GetDirectoryName(s.FullPath) ?? s.FullPath,
        _ => s.FullPath,
    }));

    // ------------------------------------------------------------------ 在新視窗開啟 (H7 A), 在終端機開啟 (H9 A)

    public bool CanNewWindow => _s.OpenInNewWindow is not null;

    public void OpenInNewWindow(string folder) => _s.OpenInNewWindow?.Invoke(folder);

    public bool CanOpenTerminal => _s.OpenTerminalAt is not null && !InProject;

    /// <summary>The folder selected, or the one open.</summary>
    public string? TerminalFolder => Selected.Count == 1 && Selected[0].IsFolder ? Selected[0].FullPath : Selected.Count == 0 ? Folder : null;

    public void OpenTerminal(string? folder = null)
    {
        if ((folder ?? TerminalFolder) is { } f) _s.OpenTerminalAt?.Invoke(f);
    }

    // ------------------------------------------------------------------ 加到筆記 (H11 A)

    /// <summary>The project the selected files are all in (folders and files elsewhere: none), with its 文件筆記.</summary>
    public (ExplorerProject Project, IReadOnlyList<(Guid Id, string Title)> Notes)? NoteTargets()
    {
        if (InProject || _s.Projects is not { } projects || Selected.Count == 0 || Selected.Any(s => s.IsFolder)) return null;
        var of = Selected.Select(s => projects.ProjectOf(s.FullPath)).ToList();
        if (of[0] is not { } project || of.Any(p => p?.Id != project.Id)) return null;
        return (project, projects.NotesOf(project.Id));
    }

    /// <summary>Each selected file: a source of the project if not yet, and a link at the end of the note.</summary>
    public async Task AddToNote(Guid project, Guid note, string title)
    {
        if (_s.Projects is not { } projects) return;
        var files = Selected.Where(s => !s.IsFolder).Select(s => s.FullPath).ToList();
        if (files.Count == 0) return;
        string? code = await Task.Run(() => projects.AddToNote(project, note, files));
        if (code is null)
        {
            _s.NoteChanged?.Invoke(note);
            Say(string.Format(CultureInfo.CurrentCulture, T("explorer.done.added_note"), files.Count, title));
        }
        else Say(string.Format(CultureInfo.CurrentCulture, T("explorer.error.add_note"), Error(code)), error: true);
    }

    // ------------------------------------------------------------------ 在畫布中顯示 (VW1 C9 A)

    /// <summary>The project whose 畫布 has the one chosen file or folder (null: not offered: off in 實驗功能, not in a project).</summary>
    public Guid? CanvasProjectOf()
    {
        if (_s.ShowInCanvas is null || _s.CanvasOn?.Invoke() != true || Selected.Count != 1) return null;
        string path = Selected[0].FullPath;
        return Scope is { } s && s.RootOf(path) is not null ? s.Project : _s.Projects?.ProjectOf(path)?.Id;
    }

    public void ShowInCanvas()
    {
        if (CanvasProjectOf() is { } project) _s.ShowInCanvas!(project, Selected[0].FullPath);
    }

    // ------------------------------------------------------------------ 問 AI (H10 A)

    public bool CanAskAi => _s.AskAi is not null && Selected.Count > 0;

    /// <summary>The selected files go to Leaf Chat as attachments, with a line in its box; nothing is sent.</summary>
    public async Task AskAi()
    {
        if (_s.AskAi is not { } ask || Selected.Count == 0) return;
        var files = Selected.Where(s => !s.IsFolder).Select(s => s.FullPath).ToList();
        if (files.Count == 0)
        {
            Say(T("explorer.ask_ai.folder"), error: true);
            return;
        }
        var problems = await ask(files);
        int done = files.Count - problems.Count;
        if (problems.Count > 0)
            Say(string.Join("\n", problems.Select(p => string.Format(CultureInfo.CurrentCulture, T("explorer.ask_ai.failed"), Path.GetFileName(p.Path), T(p.Problem)))), error: true);
        else Say(string.Format(CultureInfo.CurrentCulture, T("explorer.ask_ai.done"), done));
    }
}
