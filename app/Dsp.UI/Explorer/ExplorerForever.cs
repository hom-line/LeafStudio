namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>S6.83e: 永久刪除 lives apart from <see cref="ExplorerOps"/>'s own file, so that file keeps no deleting for
/// good (T417 checks both). The only caller is <see cref="ExplorerViewModel"/> after the second confirmation.</summary>
public sealed partial class ExplorerOps
{
    /// <summary>S6.83e (R1-R5 A): 永久刪除: not to the 資源回收筒; the same checks as <see cref="Delete"/>, and an item that is
    /// itself a link is refused (its target is not ours). A folder goes with all in it; links inside it are removed, never
    /// followed.</summary>
    public IReadOnlyList<ExplorerOpResult> DeleteForever(IReadOnlyList<ExplorerItem> items) => items.Select(item =>
    {
        string parent = Path.GetDirectoryName(item.FullPath) ?? item.FullPath;
        var r = Check(parent) ?? Guard(item) ?? Unchanged(item)
            ?? (_inUse(item.FullPath) ? Fail(item.FullPath, ExplorerCodes.SourceInUse)
            : IsLink(item.FullPath) ? Fail(item.FullPath, "LINK") : null);
        if (r is null)
        {
            try
            {
                if (item.IsFolder) Directory.Delete(item.FullPath, recursive: true);
                else File.Delete(item.FullPath);
                r = new ExplorerOpResult(item.FullPath, "done");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { r = Fail(item.FullPath, "CANNOT_WRITE"); }
        }
        return Log("delete_forever", r);
    }).ToList();

    private static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
