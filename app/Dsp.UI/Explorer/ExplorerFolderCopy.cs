namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>S6.25 (C2 A, ADR-0042): one folder copied under a temporary name. It remembers every file and folder it made,
/// so that <see cref="Remove"/> can take away a copy that was not finished: only what this copy made itself, one by one,
/// and a folder only when it is empty. Something another program put there meanwhile stays (and the folders holding it).</summary>
internal sealed class ExplorerFolderCopy(string root)
{
    private readonly List<string> _files = [], _from = [], _folders = [];

    public string Root { get; } = root;

    /// <summary>Links inside the folder: skipped and counted, never followed (E9 A).</summary>
    public int Links { get; private set; }

    public void Copy(string from, CancellationToken cancel) => Copy(from, Root, cancel);

    private void Copy(string from, string to, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (Directory.Exists(to) || File.Exists(to)) throw new IOException("taken");   // never into something it did not make
        Directory.CreateDirectory(to);
        _folders.Add(to);
        foreach (var e in new DirectoryInfo(from).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
        {
            cancel.ThrowIfCancellationRequested();
            string target = Path.Combine(to, e.Name);
            if (ExplorerPaths.IsLink(e)) Links++;
            else if ((e.Attributes & FileAttributes.Directory) != 0) Copy(e.FullName, target, cancel);
            else
            {
                File.Copy(e.FullName, target, overwrite: false);
                _files.Add(target);
                _from.Add(e.FullName);
                File.SetAttributes(target, File.GetAttributes(target) & ~FileAttributes.ReadOnly);
            }
        }
    }

    /// <summary>Every file with the one it was copied from (S6.28: compared in a project folder).</summary>
    public IEnumerable<(string From, string To)> Files => _from.Zip(_files);

    /// <summary>True when nothing of the copy is left.</summary>
    public bool Remove()
    {
        foreach (string f in _files) Try(() => File.Delete(f));
        for (int i = _folders.Count - 1; i >= 0; i--)
        {
            string folder = _folders[i];
            Try(() => Directory.Delete(folder, recursive: false));
        }
        return !Directory.Exists(Root);
    }

    private static void Try(Action remove)
    {
        try { remove(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
