using System.Globalization;
using System.Text;
using LeafStem.Core.Models;
using LeafStem.Engine.CodeIntel;
using LeafStem.Engine.Git;
using LeafStem.Engine.Processes;
using LeafStem.UI.Workbench;

namespace LeafStem.UI.Companion;

/// <summary>S6.82 (K4 A): what an AI program's leaf_file_summary, leaf_code_outline and leaf_git read, the way the 工作台 reads
/// them (S6.80, S6.81 viewers; S6.63 outline; S6.73 Git). Only reading; no window. Slow: never on the window's thread.</summary>
public static class AiReading
{
    public const int MostChars = 64 * 1024, MostZipItems = 500, PdfPages = 50, HexBytes = 512;

    /// <summary>A summary of a file the viewers read; null when it is plain text (read it as text) or none can.</summary>
    public static string? Summary(string path, Func<string, string> t, Func<IPdfSource?>? pdf, CancellationToken cancel = default)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return null;
        var kind = FileViewers.KindOf(path);
        var sb = new StringBuilder();
        sb.Append(path).Append(" (").Append(info.Length.ToString(CultureInfo.InvariantCulture)).AppendLine(" bytes)");
        if (FileViewers.LimitOf(kind) is { } limit && info.Length > limit) kind = ViewerKind.Hex;          // too large for its viewer: its first bytes
        try
        {
            switch (kind)
            {
                case ViewerKind.Gguf: Parts(sb, FileViewers.Gguf(path, t)); break;
                case ViewerKind.Mat: Parts(sb, FileViewers.Mat(path, t)); break;
                case ViewerKind.Office: Parts(sb, FileViewers.Office(path, t)); break;
                case ViewerKind.Zip:
                {
                    var list = FileViewers.Zip(path, cancel);
                    sb.Append("A .zip of ").Append(list.Total).AppendLine(" items:");
                    foreach (var item in list.Items.Take(MostZipItems))
                        sb.Append("  ").Append(item.Name).Append(item.Folder ? "/" : "  " + item.Size.ToString(CultureInfo.InvariantCulture) + " bytes").AppendLine();
                    if (list.Total > MostZipItems) sb.AppendLine("  (more not listed)");
                    break;
                }
                case ViewerKind.Image:
                {
                    byte[] head = Head(path, 64 * 1024);
                    sb.AppendLine(FileViewers.ImageSize(head) is { } s ? "A picture: " + s.Format + ", " + s.Width + " × " + s.Height + " pixels." : "A picture Leaf Studio cannot read.");
                    break;
                }
                case ViewerKind.Media: sb.AppendLine("A sound or video file: Leaf Studio does not give its content."); break;
                case ViewerKind.Pdf:
                {
                    using var source = pdf?.Invoke();
                    if (source is null) { sb.AppendLine("A PDF: Leaf Studio's PDF engine is not here."); break; }
                    var facts = source.Open(path);
                    if (facts.Password) { sb.AppendLine("A PDF with a password: Leaf Studio does not open it."); break; }
                    sb.Append("A PDF of ").Append(facts.Pages).AppendLine(" pages.");
                    for (int i = 0; i < Math.Min(facts.Pages, PdfPages) && sb.Length < MostChars; i++)
                    {
                        cancel.ThrowIfCancellationRequested();
                        sb.Append("--- page ").Append(i + 1).AppendLine(" ---").AppendLine(source.Text(path, i).Trim());
                    }
                    if (facts.Pages > PdfPages) sb.Append("(only the first ").Append(PdfPages).AppendLine(" pages)");
                    break;
                }
                default:
                {
                    byte[] head = Head(path, HexBytes);
                    if (Array.IndexOf(head, (byte)0) < 0 && head.Length > 0) return null;          // text: read it as text
                    // Codex review: UTF-16 text has zero bytes but is text (shown as bytes, a key in it would not be masked)
                    if (head.Length >= 2 && (head[0] == 0xFF && head[1] == 0xFE || head[0] == 0xFE && head[1] == 0xFF)) return null;
                    sb.AppendLine("Its first bytes:");
                    for (int i = 0; i < head.Length; i += 16)
                        sb.Append(i.ToString("X8", CultureInfo.InvariantCulture)).Append("  ").AppendLine(Convert.ToHexString(head, i, Math.Min(16, head.Length - i)));
                    break;
                }
            }
        }
        catch (ViewerProblem p) { sb.Append("Leaf Studio could not read it: ").AppendLine(p.Key); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or FormatException or ArgumentException or InvalidOperationException)
        {
            sb.AppendLine("Leaf Studio could not read it.");
        }
        return sb.Length > MostChars ? sb.ToString(0, MostChars) : sb.ToString();
    }

    private static void Parts(StringBuilder sb, ViewerParts parts)
    {
        if (parts.Note is { } note) sb.AppendLine(note);
        foreach (var p in parts.Parts)
        {
            if (sb.Length > MostChars) break;
            sb.Append("--- ").Append(p.Title).AppendLine(" ---").AppendLine(p.Text);
        }
    }

    private static byte[] Head(string path, int most)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] b = new byte[(int)Math.Min(most, f.Length)];
        f.ReadExactly(b);
        return b;
    }

    /// <summary>Classes, functions, methods with their lines; null when the language is not known. No program is started.</summary>
    public static async Task<string?> Outline(string path, CancellationToken cancel = default)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > 4L << 20) return null;
        string text = await File.ReadAllTextAsync(path, cancel).ConfigureAwait(false);
        var found = await new CodeStructureService().AnalyzeDocumentAsync(path, text, cancellationToken: cancel).ConfigureAwait(false);
        if (found.Symbols.Count == 0) return null;
        var sb = new StringBuilder(path).AppendLine();
        void Add(IReadOnlyList<CodeSymbolNode> nodes, int depth)
        {
            foreach (var n in nodes)
            {
                if (sb.Length > MostChars) return;
                sb.Append(' ', depth * 2 + 2).Append(n.Kind).Append(' ').Append(n.Name).Append("  line ").Append(n.Line).AppendLine();
                Add(n.Children, depth + 1);
            }
        }
        Add(found.Symbols, 0);
        return sb.ToString();
    }

    public const int MostDiffFiles = 50, MostDiffLines = 400;

    /// <summary>git status, and the changes against HEAD with <paramref name="diff"/>, of the files <paramref name="may"/> lets through
    /// (Codex, Copilot review: never the rest of the repository, never a secret's name or lines). Git runs only when the 工作台's
    /// programs are allowed.</summary>
    public static async Task<string> Git(string folder, bool diff, Func<string, bool> may, CancellationToken cancel = default)
    {
        if (!StemProcess.Allowed) return "Leaf Studio does not run programs now (the person has not allowed them in the workbench), so git was not run.";
        var git = new LocalGitService();
        var top = await git.GetTopLevelAsync(folder, cancel).ConfigureAwait(false);
        if (!top.Started) return "git is not installed, or could not start.";
        if (top.TopLevel is not { Length: > 0 } t) return "Not a Git repository: " + folder;
        string root = Path.GetFullPath(t);
        var status = await git.GetStatusAsync(root, cancel).ConfigureAwait(false);
        if (!status.IsGitRepository) return "Not a Git repository: " + folder;
        string? Old(GitFileChange c) => c.OldPath is { } o && Path.GetFullPath(Path.Combine(root, o.Replace('/', Path.DirectorySeparatorChar))) is var full && may(full) ? o : null;
        var shown = status.Changes.Where(c => may(c.FullPath)).ToList();
        var sb = new StringBuilder("Branch ").Append(status.BranchName);
        if (status.UpstreamTracking is { } up) sb.Append(" (").Append(up).Append(')');
        sb.AppendLine().Append(shown.Count).AppendLine(" changed (only in what you may read):");
        foreach (var c in shown.Take(500))
        {
            sb.Append("  ").Append(c.StatusCode).Append(' ').Append(c.FullPath);
            if (Old(c) is { } was) sb.Append("  (was ").Append(was).Append(')');
            sb.AppendLine(c.IsStaged ? "  (staged)" : "");
        }
        if (!diff) return sb.ToString();
        int lines = 0;
        foreach (var c in shown.Where(c => File.Exists(c.FullPath)).Take(MostDiffFiles))
        {
            var hunks = await git.GetWorkingFileLineDiffAsync(root, c.FullPath, cancel, againstHead: true, renamedFrom: Old(c)).ConfigureAwait(false);
            if (hunks.Count == 0) continue;
            sb.AppendLine().Append("--- ").AppendLine(c.FullPath);
            foreach (var h in hunks)
            {
                sb.Append("@@ -").Append(h.OldStartLine).Append(',').Append(h.OldCount).Append(" +").Append(h.NewStartLine).Append(',').Append(h.NewCount).AppendLine(" @@");
                foreach (string l in h.OriginalLines) sb.Append('-').AppendLine(l);
                foreach (string l in h.AddedLines) sb.Append('+').AppendLine(l);
                if ((lines += h.OriginalLines.Count + h.AddedLines.Count) > MostDiffLines) return sb.AppendLine("(more changes not shown)").ToString();
            }
        }
        return sb.ToString();
    }
}
