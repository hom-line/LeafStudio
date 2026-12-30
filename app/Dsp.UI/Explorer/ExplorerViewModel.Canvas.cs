using System.Globalization;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>VW2b (spec _handoff/VW2_CANVAS_CARDS_SPEC_zh_TW.md, V21 A, D10-D12 A): the 專案畫布 changes files through the 檔案總管 of
/// its project (the 檔案 tab's), so it has the same checks (a folder must allow changes, FILE_CHANGED, SOURCE_IN_USE, names, links
/// not followed, 刪除 to the 資源回收筒), the same records (written as made "canvas") and the program's one 復原 list. Each call says
/// what happened in <see cref="ExplorerCanvasResult.Message"/> (the canvas shows it; the 檔案總管's own line is left alone) and
/// <see cref="ExplorerCanvasResult.Step"/> is the change 復原 would turn back (null: nothing to turn back).</summary>
public sealed record ExplorerCanvasResult(bool Ok, string Message, IReadOnlyList<string> Made, ExplorerUndo? Step = null);

public sealed partial class ExplorerViewModel
{
    private const string ByCanvas = LeafFileChanges.ByCanvas;
    /// <summary>復原 asked on the canvas: what it changes is written as made "canvas".</summary>
    private bool _forCanvas;

    /// <summary>Why nothing may be changed in <paramref name="folder"/> from the canvas (null: it may).</summary>
    public string? CanvasWhyNot(string folder)
    {
        if (Policy.CanWrite(folder)) return null;
        return Policy.IsBlocked(folder) ? T("explorer.error.blocked") : WhyReadOnly(folder);
    }

    /// <summary>Why <paramref name="path"/> may not be renamed, moved or deleted from the canvas (null: it may): its folder must allow
    /// changes and it may not be a registered source (SOURCE_IN_USE).</summary>
    public string? CanvasWhyNotItem(string path)
    {
        if (Path.GetDirectoryName(path.TrimEnd('\\')) is not { } parent) return T("explorer.error.read_only");
        if (CanvasWhyNot(parent) is { } why) return why;
        return Changes.Projects?.InUse(path) == true ? Error(ExplorerCodes.SourceInUse) : null;
    }

    private ExplorerCanvasResult Fail(string message) => new(false, message, []);

    private async Task<ExplorerCanvasResult> Made(string kind, IReadOnlyList<(string? From, string Made)> done, string message)
    {
        var before = Changes.History.Last;
        await Remember(kind, done);
        var step = Changes.History.Last is { } last && !ReferenceEquals(last, before) ? last : null;
        Did?.Invoke();
        return new ExplorerCanvasResult(true, message, done.Select(d => d.Made).ToList(), step);
    }

    /// <summary>新建 ▸ 資料夾 (kind "folder"), or one of the 檔案總管's own kinds (純文字文件…), in <paramref name="parent"/>, named so
    /// that no name is taken. The canvas then lets its name be typed (D10 A).</summary>
    public async Task<ExplorerCanvasResult> CanvasNew(string parent, string kind)
    {
        if (CanvasWhyNot(parent) is { } why) return Fail(why);
        string stem, extension = "";
        byte[]? content = null;
        if (kind == "folder") stem = T("explorer.new_folder.name");
        else if (NewKinds.FirstOrDefault(k => k.Kind == kind) is { Kind: not null } what)
        {
            stem = T(what.Name);
            extension = what.Extension;
            content = Blank(kind);
        }
        else return Fail(T("explorer.error.template"));
        string name = Free(parent, stem, extension);
        var r = await Change(ops => content is null ? ops.CreateFolder(parent, name) : ops.CreateFile(parent, name, content), by: ByCanvas);
        if (!r.Ok) return Fail(Error(r.Code));
        return await Made("new", [(null, r.Target!)], string.Format(CultureInfo.CurrentCulture, T("explorer.done.new"), Path.GetFileName(r.Target!)));
    }

    /// <summary>新建 ▸ one of Windows' 新增 kinds in <paramref name="parent"/>.</summary>
    public async Task<ExplorerCanvasResult> CanvasNewShell(string parent, ShellNewKind kind)
    {
        if (CanvasWhyNot(parent) is { } why) return Fail(why);
        string stem = ExplorerKinds.IsFileName(string.Format(CultureInfo.CurrentCulture, T("explorer.new.shell.name"), kind.Name) + kind.Extension)
            ? string.Format(CultureInfo.CurrentCulture, T("explorer.new.shell.name"), kind.Name) : T("explorer.new.text.name");
        string name = Free(parent, stem, kind.Extension);
        var content = await Task.Run(() => ExplorerShellNew.Content(kind));
        if (content is null) return Fail(T("explorer.error.template"));
        var r = await Change(ops => ops.CreateFile(parent, name, content), by: ByCanvas);
        if (!r.Ok) return Fail(Error(r.Code));
        return await Made("new", [(null, r.Target!)], string.Format(CultureInfo.CurrentCulture, T("explorer.done.new"), Path.GetFileName(r.Target!)));
    }

    private static string Free(string parent, string stem, string extension)
    {
        string name = stem + extension;
        for (int n = 2; Directory.Exists(Path.Combine(parent, name)) || File.Exists(Path.Combine(parent, name)); n++)
            name = stem + " (" + n.ToString(CultureInfo.InvariantCulture) + ")" + extension;
        return name;
    }

    /// <summary>D11 A: 重新命名 (F2). The rules of the 檔案總管 (no \ / : * ? " &lt; &gt; |, no name taken). The canvas asks before a
    /// 副檔名 is changed (<see cref="CanvasChangesExtension"/>).</summary>
    public async Task<ExplorerCanvasResult> CanvasRename(string path, string newName)
    {
        newName = newName.Trim();
        if (ExplorerLister.ItemAt(path) is not { } item) return Fail(Error("NOT_FOUND"));
        if (newName == item.Name) return new ExplorerCanvasResult(true, "", [path]);
        if (CanvasWhyNotItem(path) is { } why) return Fail(why);
        var r = await Change(ops => ops.Rename(item, newName), by: ByCanvas);
        if (!r.Ok) return Fail(Error(r.Code));
        return await Made("rename", [(item.FullPath, r.Target!)], string.Format(CultureInfo.CurrentCulture, T("explorer.done.renamed"), newName));
    }

    /// <summary>Whether renaming <paramref name="path"/> to <paramref name="newName"/> changes its 副檔名 (the canvas asks first, H4 A).</summary>
    public static bool CanvasChangesExtension(string path, string newName) =>
        File.Exists(path) && Path.GetExtension(path).Length > 0 && newName.Trim().Length > 0
        && !string.Equals(Path.GetExtension(newName.Trim()), Path.GetExtension(path), StringComparison.OrdinalIgnoreCase);

    /// <summary>D11 A: cards dropped on a folder card: moved there (to another drive: copied, the originals to the 資源回收筒, as
    /// the 檔案總管 does). A name already taken there is not replaced: that item stays and is named.</summary>
    public async Task<ExplorerCanvasResult> CanvasMove(IReadOnlyList<string> paths, string target)
    {
        if (CanvasWhyNot(target) is { } why) return Fail(why);
        var (items, refused) = await Task.Run(() => CanvasItems(paths, target));
        if (items.Count == 0) return Fail(Join(refused));
        var results = await Change(ops => ops.Move(items, target, ExplorerConflict.Ask), by: ByCanvas);
        var worked = results.Where(r => r.Ok && r.Target is not null).ToList();
        bool otherDrive = worked.Any(r => !string.Equals(Path.GetPathRoot(r.Source), Path.GetPathRoot(r.Target), StringComparison.OrdinalIgnoreCase));
        string text = CanvasReport([.. results, .. refused], "explorer.done.moved");
        if (worked.Count == 0) return Fail(text);
        return await Made(otherDrive ? "moved_other" : "move", worked.Select(r => ((string?)r.Source, r.Target!)).ToList(), text);
    }

    /// <summary>D9 A: files from outside the project dropped on a folder card, 複製到這裡: copied (the originals stay).</summary>
    public async Task<ExplorerCanvasResult> CanvasCopyIn(IReadOnlyList<string> paths, string target)
    {
        if (CanvasWhyNot(target) is { } why) return Fail(why);
        var (items, refused) = await Task.Run(() => CanvasItems(paths, target));
        if (items.Count == 0) return Fail(Join(refused));
        var results = await Change(ops => ops.Copy(items, target, ExplorerConflict.Ask), by: ByCanvas);
        var worked = results.Where(r => r.Ok && r.Target is not null).ToList();
        string text = CanvasReport([.. results, .. refused], "explorer.done.copy");
        if (worked.Count == 0) return Fail(text);
        return await Made("copy", worked.Select(r => ((string?)null, r.Target!)).ToList(), text);
    }

    /// <summary>V25 A: Delete on the canvas: to the 資源回收筒 (the canvas asked once).</summary>
    public async Task<ExplorerCanvasResult> CanvasDelete(IReadOnlyList<string> paths)
    {
        var (items, refused) = await Task.Run(() => CanvasItems(paths, null));
        if (items.Count == 0) return Fail(Join(refused));
        var results = await Change(ops => ops.Delete(items), by: ByCanvas);
        var worked = results.Where(r => r.Ok).ToList();
        string text = CanvasReport([.. results, .. refused], "explorer.done.deleted");
        if (worked.Count == 0) return Fail(text);
        return await Made("delete", worked.Select(r => ((string?)null, r.Source)).ToList(), text);
    }

    /// <summary>The items that are there (not the folder they would go into, nor one it is in), and those that are not.</summary>
    private static (List<ExplorerItem> Items, List<ExplorerOpResult> Refused) CanvasItems(IReadOnlyList<string> paths, string? target)
    {
        var good = new List<ExplorerItem>();
        var bad = new List<ExplorerOpResult>();
        foreach (string p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (ExplorerPaths.Local(p) is not { } full) bad.Add(new ExplorerOpResult(p, "failed", null, "NOT_LOCAL"));
            else if (ExplorerLister.ItemAt(full) is not { } item) bad.Add(new ExplorerOpResult(p, "failed", null, "NOT_FOUND"));
            else if (target is not null && (string.Equals(full, target, StringComparison.OrdinalIgnoreCase) || ExplorerPaths.Within(target, full)))
                bad.Add(new ExplorerOpResult(p, "failed", null, "INTO_ITSELF"));
            else if (target is not null && string.Equals(Path.GetDirectoryName(full), target.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                continue;          // already there
            else good.Add(item);
        }
        return (good, bad);
    }

    private string Join(IReadOnlyList<ExplorerOpResult> refused) => refused.Count == 0 ? T("explorer.undo.nothing")
        : string.Join("；", refused.Take(3).Select(f => Path.GetFileName(f.Source) + "：" + Error(f.Code)));

    /// <summary>What a change did, in words (as <c>Report</c> says it on the 檔案總管's line): how many, and why some did not.</summary>
    private string CanvasReport(IReadOnlyList<ExplorerOpResult> results, string doneKey)
    {
        int done = results.Count(r => r.Ok), links = results.Sum(r => r.LinksSkipped);
        var failed = results.Where(r => r.Outcome is "failed" or "exists").ToList();
        string text = done > 0 ? string.Format(CultureInfo.CurrentCulture, T(doneKey), done) : "";
        if (links > 0) text += string.Format(CultureInfo.CurrentCulture, T("explorer.done.links"), links);
        if (failed.Count > 0)
        {
            string why = string.Join("；", failed.Take(3).Select(f => Path.GetFileName(f.Source) + "：" + Error(f.Outcome == "exists" ? ExplorerCodes.FileExists : f.Code)));
            text += (text.Length > 0 ? " " : "") + string.Format(CultureInfo.CurrentCulture, T("explorer.error.some"), failed.Count, why);
        }
        return text;
    }

    /// <summary>D12 A: 復原 on the canvas of a file change it made: the same 復原 as the 檔案總管's, said in the canvas's words.</summary>
    public async Task<string> CanvasUndo(bool redo)
    {
        _forCanvas = true;
        try
        {
            if (redo) await Redo();
            else await Undo();
        }
        finally { _forCanvas = false; }
        return Message;
    }
}
