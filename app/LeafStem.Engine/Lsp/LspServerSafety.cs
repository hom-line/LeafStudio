// S6.75 (spec _handoff/S6_75_LSP_SPEC_zh_TW.md, L2 A, L3 A): which language server may be started.
using LeafStem.Core.Models;
using LeafStem.Core.Security;

namespace LeafStem.Engine.Lsp;

/// <summary>A server that was found: <see cref="Chosen"/> when the person chose the program in the settings (K5 A).</summary>
public sealed record LspServerFound(LspServerCandidate Candidate, string Path, bool Chosen);

/// <summary>Why a group has no server: none found, a .cmd with signs cmd.exe reads, it ended by itself too often, it did not start.</summary>
public static class LspProblem
{
    public const string None = "none", Cmd = "cmd", Crashed = "crashed", Failed = "failed";
}

public static class LspServerSafety
{
    /// <summary>cmd.exe reads these itself, also inside quotes (% and !); a path or argument with one of them is not given to it (L3 A).</summary>
    public const string CmdSigns = "&|<>^%!\"()\r\n";

    /// <summary>A .cmd or .bat that would be started through cmd.exe with a sign it reads in its path or arguments.</summary>
    /// <summary>The PATH a server is started with: no folder of the open folder (nor one a link leads there to), no relative one;
    /// the folder of a server the person chose stays.</summary>
    public static string CleanPath(string? path, string workspace, string? chosenRoot)
    {
        var kept = new List<string>();
        string? chosen = chosenRoot is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(chosenRoot));
        foreach (string part in (path ?? "").Split(Path.PathSeparator))
        {
            string folder = part.Trim().Trim('"');
            if (folder.Length == 0 || !Path.IsPathFullyQualified(folder)) continue;
            bool mine = chosen is not null && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), chosen, StringComparison.OrdinalIgnoreCase);
            if (!mine && (StemFiles.Inside(folder, workspace) || Leads(folder, workspace))) continue;
            if (!kept.Contains(folder, StringComparer.OrdinalIgnoreCase)) kept.Add(folder);
        }
        return string.Join(Path.PathSeparator, kept);
    }

    private static bool Leads(string folder, string workspace)
    {
        try { return StemFiles.ReallyInside(folder, workspace); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { return true; }
    }

    public static bool CmdUnsafe(string path, IEnumerable<string> arguments)
    {
        string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".cmd" or ".bat")) return false;
        return path.AsSpan().IndexOfAny(CmdSigns) >= 0 || arguments.Any(a => a.AsSpan().IndexOfAny(CmdSigns) >= 0);
    }

    /// <summary>The server for a group. The one chosen in the settings first; else the known ones on the PATH, but none in the open
    /// folder (<paramref name="refuseUnder"/>), by its path or where a link leads (L2 A): a folder could bring its own "pyright".</summary>
    public static LspServerFound? Find(string group, PythonEnvironmentInfo? env, LspServerOverrideStore? overrides, string? refuseUnder)
    {
        var dirs = new List<string>();
        if (group == "python" && env is not null)
        {
            if (!string.IsNullOrWhiteSpace(env.RootDirectory))
            {
                dirs.Add(System.IO.Path.Combine(env.RootDirectory, "Scripts"));
                dirs.Add(System.IO.Path.Combine(env.RootDirectory, "bin"));
                dirs.Add(env.RootDirectory);
            }
            if (System.IO.Path.GetDirectoryName(env.PythonExecutablePath) is { Length: > 0 } exeDir) dirs.Add(exeDir);
        }
        dirs.AddRange(LspServerProbe.MergedPathDirectories());

        if (overrides is not null && overrides.Load().TryGetValue(group, out var ov) && !string.IsNullOrWhiteSpace(ov.Command))
        {
            // the person chose it: also one in the folder; a name alone is still looked for outside it
            string? chosen = System.IO.Path.IsPathRooted(ov.Command) ? LspServerProbe.Resolve(ov.Command, dirs) : LspServerProbe.Resolve(ov.Command, Outside(dirs, refuseUnder));
            if (chosen is not null && (System.IO.Path.IsPathRooted(ov.Command) || !Inside(chosen, refuseUnder)))
                return new LspServerFound(new LspServerCandidate(System.IO.Path.GetFileNameWithoutExtension(chosen), ov.Command, [.. ov.Args]), chosen, true);
        }

        if (!LspServerProbe.Catalog.TryGetValue(group, out var candidates)) return null;
        var outside = Outside(dirs, refuseUnder);
        foreach (var cand in candidates)
        {
            string? found = LspServerProbe.Resolve(cand.Executable, outside);
            if (found is not null && !Inside(found, refuseUnder)) return new LspServerFound(cand, found, false);
        }
        return null;
    }

    private static List<string> Outside(IEnumerable<string> dirs, string? folder) =>
        [.. dirs.Where(d => System.IO.Path.IsPathFullyQualified(d) && (folder is null || !StemFiles.Inside(d, folder)))];

    /// <summary>In the folder by its path or by where it really is; one that cannot be followed counts as in it.</summary>
    private static bool Inside(string file, string? folder)
    {
        if (folder is null) return false;
        try { return StemFiles.Inside(file, folder) || StemFiles.ReallyInside(file, folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { return true; }
    }
}
