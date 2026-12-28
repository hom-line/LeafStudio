using System.Text.RegularExpressions;
using LeafStem.Core.Models;
using LeafStem.Engine.CodeIntel;
using LeafStem.Engine.Lsp;

namespace LeafStem.UI.Workbench;

/// <summary>One word to complete with.</summary>
public sealed record WorkbenchCompletion(string Label, string Insert, string Detail);

/// <summary>Where a name is defined or used (F12, Alt+F7): <see cref="BuiltIn"/> when no server found them (L7 A: maybe not right).</summary>
public sealed record WorkbenchPlaces(string Name, IReadOnlyList<FolderHit> Hits, bool BuiltIn);

/// <summary>S6.75 (L4, L5, L7 A): hover, completion, F12 and Alt+F7: by the server of the file when there is one, else by the built-in analysis
/// (pure C#: it only reads the files of the open folder, none a link leads out to).</summary>
public sealed partial class WorkbenchViewModel
{
    /// <summary>The built-in analysis reads at most this many files, none larger than <see cref="PlacesFileSize"/>.</summary>
    public const int PlacesFiles = 600, PlacesFileSize = 1 << 20, MostPlaces = 2000, MostCompletions = 500;
    /// <summary>F12 and Alt+F7 wait at most this long for a server; the files they read are at most this many characters in all.</summary>
    private static readonly TimeSpan PlacesWait = TimeSpan.FromSeconds(10);
    private const long PlacesRead = 32L * 1024 * 1024;
    /// <summary>The built-in analysis looks in at most this many folders, and at this many entries in all.</summary>
    private const int PlacesFolders = 5000, PlacesEntries = 100_000;

    private static readonly Regex Words = new(@"[\p{L}_][\p{L}\p{Nd}_]*", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase) { "node_modules", "bin", "obj", "__pycache__", "venv", "env", "dist", "build", "target", "packages" };

    /// <summary>A server has the tab; it is given the text now, so that a request does not get there before the last keys.</summary>
    private bool Served(DocumentTab tab)
    {
        if (!RunAllowed || _lsp is not { } lsp || !lsp.Has(tab.FullPath)) return false;
        if (tab.Document is { } document) lsp.ScheduleChange(tab.FullPath, document.Text);          // the request sends it first; the same text is not sent twice
        return true;
    }

    /// <summary>What a server says of the place, or the line where the built-in analysis found the name.</summary>
    public async Task<string?> HoverAt(DocumentTab tab, int line0, int column0, CancellationToken cancel = default)
    {
        if (tab.Document is not { } document) return null;
        if (Served(tab))
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancel, _ending.Token);
            wait.CancelAfter(LspWait);
            LspHover? said;
            try { said = await _lsp!.HoverAsync(tab.FullPath, line0, column0, wait.Token).WaitAsync(wait.Token); }          // codex675 #10: the sending too
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return null; }
            return said is { Text.Length: > 0 } ? Cut(said.Text, 3000) : null;
        }
        string text = document.Text, path = tab.FullPath;
        var line = await Task.Run(() =>
        {
            var (word, _, _) = CodeStructureService.ExtractIdentifierAt(text, line0 + 1, column0 + 1);
            if (word.Length == 0) return null;
            var symbol = Flat(Structure(path, text)).FirstOrDefault(s => s.Name == word && s.Kind != CodeSymbolKind.Import);
            return symbol is null ? null : LineOf(text, symbol.Line).Trim();
        }, cancel);
        return line is { Length: > 0 } ? Cut(line, 500) + "\n" + T("workbench.lsp.guess") : null;
    }

    /// <summary>Words that may come at the place (L4 A).</summary>
    public async Task<IReadOnlyList<WorkbenchCompletion>> CompleteAt(DocumentTab tab, int line0, int column0, CancellationToken cancel = default)
    {
        if (tab.Document is not { } document) return [];
        if (Served(tab))
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancel, _ending.Token);
            wait.CancelAfter(LspWait);
            IReadOnlyList<LspCompletionItem> items;
            try { items = await _lsp!.CompletionAsync(tab.FullPath, line0, column0, wait.Token).WaitAsync(wait.Token); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return []; }
            return [.. items.Take(MostCompletions).Select(i => new WorkbenchCompletion(i.Label, i.InsertText.Length > 0 ? i.InsertText : i.Label, i.Detail))];
        }
        string text = document.Text;
        var language = tab.Language;
        return await Task.Run(() =>
        {
            var (here, _, _) = CodeStructureService.ExtractIdentifierAt(text, line0 + 1, column0 + 1);
            var seen = new HashSet<string>(StringComparer.Ordinal) { here };
            var all = new List<WorkbenchCompletion>();
            foreach (Match m in Words.Matches(text.Length > PlacesFileSize ? text[..PlacesFileSize] : text))
                if (m.Length > 1 && seen.Add(m.Value) && all.Count < MostCompletions) all.Add(new WorkbenchCompletion(m.Value, m.Value, ""));
            foreach (string key in language.Keywords.Concat(language.ControlKeywords))
                if (seen.Add(key) && all.Count < MostCompletions) all.Add(new WorkbenchCompletion(key, key, T("workbench.lsp.keyword")));
            return (IReadOnlyList<WorkbenchCompletion>)[.. all.OrderBy(c => c.Label, StringComparer.OrdinalIgnoreCase)];
        }, cancel);
    }

    /// <summary>F12 (<paramref name="uses"/> false) or Alt+F7: the places of the name at <paramref name="offset"/>.</summary>
    public async Task<WorkbenchPlaces> PlacesAt(DocumentTab tab, int offset, bool uses, CancellationToken cancel = default)
    {
        if (tab.Document is not { } document) return new("", [], true);
        string text = document.Text, path = tab.FullPath;
        var at = document.GetLocation(Math.Clamp(offset, 0, document.TextLength));
        var (word, _, _) = await Task.Run(() => CodeStructureService.ExtractIdentifierAt(text, at.Line, at.Column), cancel);          // codex675 #12: beside the interface
        var open = Tabs.Where(t => t.Document is { TextLength: <= PlacesFileSize }).ToDictionary(t => t.FullPath, t => t.Document!.Text, StringComparer.OrdinalIgnoreCase);
        if (Served(tab))
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancel, _ending.Token);
            wait.CancelAfter(PlacesWait);
            IReadOnlyList<LspLocation> found;
            try
            {
                found = await (uses ? _lsp!.ReferencesAsync(path, at.Line - 1, at.Column - 1, wait.Token) : _lsp!.DefinitionAsync(path, at.Line - 1, at.Column - 1, wait.Token)).WaitAsync(wait.Token);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { found = []; }
            string? folder = Root;
            var hits = await Task.Run(() => Hits(found, open, folder), cancel);
            return new(word, hits, false);
        }
        if (word.Length == 0) return new("", [], true);
        string? root = Root is { } r && WorkbenchFile.In(path, r) ? r : null;
        var built = await Task.Run(() => uses ? BuiltInUses(word, path, text, root, open, cancel) : BuiltInDefinitions(word, path, text, root, open, cancel), cancel);
        return new(word, built, true);
    }

    /// <summary>The places a server named, with their lines; only those in the open folder (codex675 #1), also when links are followed.
    /// A file that is not open is read (at most <see cref="PlacesFileSize"/>, at most <see cref="PlacesFiles"/> files and <see cref="PlacesRead"/>
    /// characters in all), one at a time.</summary>
    private static List<FolderHit> Hits(IReadOnlyList<LspLocation> found, Dictionary<string, string> open, string? root)
    {
        var hits = new List<FolderHit>();
        if (root is null) return hits;
        int files = 0;
        long left = PlacesRead;
        foreach (var file in found.Take(MostPlaces).GroupBy(p => Full(p.FilePath), StringComparer.OrdinalIgnoreCase))
        {
            if (file.Key is not { } path || path.StartsWith(@"\\", StringComparison.Ordinal) || !Really(path, root)) continue;
            string? text = open.GetValueOrDefault(path);
            if (text is null && files < PlacesFiles && left > 0)
            {
                text = Read(path);
                files++;
                left -= text?.Length ?? 0;
            }
            foreach (var place in file)
            {
                int length = place.EndLine0 == place.Line0 ? Math.Max(0, place.EndColumn0 - place.Column0) : 0;
                hits.Add(text is null ? new FolderHit(path, 0, place.Line0 + 1, "", "", "", "") : Hit(path, text, place.Line0 + 1, place.Column0, length));
            }
        }
        return hits;
    }

    private static string? Full(string path)
    {
        try { return Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : null; }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static string? Read(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists && info.Length <= PlacesFileSize ? File.ReadAllText(file) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>A place in a text: 1-based line, column in UTF-16 units of that line.</summary>
    internal static FolderHit Hit(string path, string text, int line, int column0, int length)
    {
        int start = 0;
        for (int n = 1; n < line; n++)
        {
            int end = text.IndexOf('\n', start);
            if (end < 0) break;
            start = end + 1;
        }
        int stop = text.IndexOf('\n', start);
        if (stop < 0) stop = text.Length;
        if (stop > start && text[stop - 1] == '\r') stop--;
        string all = text[start..stop];
        column0 = Math.Clamp(column0, 0, all.Length);
        length = Math.Clamp(length, 0, all.Length - column0);
        string before = all[..column0], after = all[(column0 + length)..];
        if (before.Length > 60) before = "…" + before[^60..];
        if (after.Length > 120) after = after[..120] + "…";
        return new FolderHit(path, start + column0, line, all.Substring(column0, length), before.TrimStart(), all.Substring(column0, length), after);
    }

    private static IReadOnlyList<CodeSymbolNode> Structure(string path, string text) =>
        Path.GetExtension(path).ToLowerInvariant() is ".py" or ".pyw" ? CodeStructureService.ParsePythonStructurePureCSharp(path, text)
            : CodeStructureService.ParseMultiLanguageStructurePureCSharp(path, text, Path.GetExtension(path));

    private static IEnumerable<CodeSymbolNode> Flat(IEnumerable<CodeSymbolNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flat(node.Children)) yield return child;
        }
    }

    private static string LineOf(string text, int line) => Hit("", text, line, 0, 0) is var hit ? hit.Before + hit.After : "";

    private static List<FolderHit> BuiltInDefinitions(string word, string path, string text, string? root, Dictionary<string, string> open, CancellationToken cancel)
    {
        List<FolderHit> In(string file, string content) => [.. Flat(Structure(file, content)).Where(s => s.Name == word && s.Kind != CodeSymbolKind.Import)
            .Select(s => Definition(file, content, s.Line, word))];
        var here = In(path, text);
        if (here.Count > 0 || root is null) return here;
        var all = new List<FolderHit>();
        foreach (var (file, content) in Others(path, root, word, open, cancel))
        {
            all.AddRange(In(file, content));
            if (all.Count >= MostPlaces) break;
        }
        return all;
    }

    /// <summary>The name in its line (the structure gives the line only).</summary>
    private static FolderHit Definition(string file, string text, int line, string word)
    {
        var whole = Hit(file, text, line, 0, 0);
        string all = whole.After;
        var m = Regex.Match(all, @"(?<![\p{L}\p{Nd}_])" + Regex.Escape(word) + @"(?![\p{L}\p{Nd}_])", RegexOptions.CultureInvariant);
        return m.Success ? Hit(file, text, line, m.Index, word.Length) : whole;
    }

    private static List<FolderHit> BuiltInUses(string word, string path, string text, string? root, Dictionary<string, string> open, CancellationToken cancel)
    {
        var all = new List<FolderHit>();
        void In(string file, string content)
        {
            foreach (var o in CodeStructureService.ScanIdentifierOccurrencesPureCSharp(file, content, word, Path.GetExtension(file)))
                if (all.Count < MostPlaces) all.Add(Hit(file, content, o.Line, o.StartColumn - 1, o.Length));
        }
        In(path, text);
        if (root is not null)
            foreach (var (file, content) in Others(path, root, word, open, cancel))
            {
                In(file, content);
                if (all.Count >= MostPlaces) break;
            }
        return all;
    }

    /// <summary>The other files of the same kind in the folder that have the word: what is typed in an open one, else the disk. No folder
    /// or file a link leads through, no hidden folder, none of the usual built ones.</summary>
    private static IEnumerable<(string File, string Text)> Others(string path, string root, string word, Dictionary<string, string> open, CancellationToken cancel)
    {
        string? group = LspServerProbe.GroupForExtension(Path.GetExtension(path));
        string ext = Path.GetExtension(path);
        bool Same(string file) => group is not null ? LspServerProbe.GroupForExtension(Path.GetExtension(file)) == group : Path.GetExtension(file).Equals(ext, StringComparison.OrdinalIgnoreCase);
        var folders = new Stack<string>([root]);
        int files = 0, looked = 0, seen = 0;
        while (folders.Count > 0 && files < PlacesFiles && ++looked <= PlacesFolders)          // copilot675 #2: folders and entries are counted too
        {
            cancel.ThrowIfCancellationRequested();
            var folder = new DirectoryInfo(folders.Pop());
            List<FileSystemInfo> items;
            try { items = [.. folder.EnumerateFileSystemInfos().Take(PlacesEntries - seen + 1)]; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }
            if ((seen += items.Count) > PlacesEntries) yield break;
            foreach (var item in items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (item is DirectoryInfo dir)
                {
                    if (!dir.Name.StartsWith('.') && !SkippedFolders.Contains(dir.Name)) folders.Push(dir.FullName);
                    continue;
                }
                if (item is not FileInfo file || !Same(file.Name) || file.FullName.Equals(path, StringComparison.OrdinalIgnoreCase)) continue;
                if (++files > PlacesFiles) yield break;
                string? text = open.GetValueOrDefault(file.FullName) ?? (file.Length <= PlacesFileSize ? Read(file.FullName) : null);
                if (text is not null && text.Contains(word, StringComparison.Ordinal)) yield return (file.FullName, text);
            }
        }
    }
}
