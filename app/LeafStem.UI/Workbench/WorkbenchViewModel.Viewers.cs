namespace LeafStem.UI.Workbench;

/// <summary>S6.80: the viewers only read; the one thing that writes is taking one file out of a .zip, and that goes through
/// HumanWorkspaceFileService like every other new file, only inside the folder that is open.</summary>
public sealed partial class WorkbenchViewModel
{
    /// <summary>用 Hex 看, or back to how it is shown otherwise. A text with something not saved stays as it is.</summary>
    public void SetHex(DocumentTab tab, bool on)
    {
        if (tab.Hex == on) return;
        if (on && tab.Dirty)
        {
            Say(T("workbench.hex.dirty"));
            return;
        }
        if (on && tab.Editing) _ = SetEditing(tab, false);
        tab.Hex = on;
        Raise(WorkbenchChange.Document);
    }

    private Lazy<IPdfSource?>? _pdf;

    /// <summary>S6.81: the PDF engine of this 工作台 (made the first time; null: none here).</summary>
    internal IPdfSource? Pdf
    {
        get
        {
            var made = (_pdf ??= new Lazy<IPdfSource?>(() => _services.Pdf?.Invoke(), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
            if (!_pdfClosed) return made;
            made?.Dispose();          // made while the window closed: closed too (Codex review)
            return null;
        }
    }

    private volatile bool _pdfClosed;

    /// <summary>For the tests and the page: where the last one was put, or null.</summary>
    public string? Unzipped { get; private set; }

    /// <summary>One file of the .zip into <paramref name="folder"/>, which must be in the open folder. Never over a file that is there:
    /// "a (2).txt" then. Returns where it went, or null with the reason said.</summary>
    public async Task<string?> Unzip(string zipPath, ZipItem item, string folder)
    {
        Unzipped = null;
        if (FileViewers.ZipRefusal(item) is { } no)
        {
            Say(Say(no, item.Name));
            return null;
        }
        if (Root is not { } root || _person is null || !WorkbenchFile.In(Path.GetFullPath(folder), root))
        {
            Say(T("workbench.zip.outside"));
            return null;
        }
        string name = FileViewers.ZipFileName(item), stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
        try
        {
            string made = await Task.Run(async () =>
            {
                for (int n = 1; ; n++)
                {
                    if (n > 10_000) throw new IOException(name);
                    string candidate = n == 1 ? name : $"{stem} ({n}){ext}";
                    string target = Path.Combine(folder, candidate);
                    if (File.Exists(target) || Directory.Exists(target)) continue;
                    // codex680 #5: the row chosen, read from its place; a .zip changed since it was listed is refused there
                    await using var source = ZipReader.Open(zipPath, item);
                    try { return await _person.CreateFileFromAsync(root, folder, candidate, source, item.Size, exact: true).ConfigureAwait(false); }
                    catch (IOException) when (File.Exists(target)) { }          // made by another meanwhile: the next name
                }
            });
            Unzipped = made;
            _alsoOpen.Add(folder);
            await RefreshTree();
            Say(Say("workbench.zip.done", Path.GetRelativePath(root, made)));
            return made;
        }
        catch (ViewerProblem e)
        {
            Say(Say(e.Key, item.Name));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException
            or LeafStem.Core.Security.SourceReadOnlyViolationException or ArgumentException)
        {
            Say(Say("workbench.zip.failed", e.Message));
        }
        return null;
    }
}
