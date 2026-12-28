extern alias leafcore;

using System.Diagnostics;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.71 T672-T673: the test kit's folders really are the kit's (spec _handoff/S6_71_ISOLATION_SPEC_zh_TW.md,
/// I2, I3, I5 A). On 2026-12-21 a kit with relative paths made Leaf Studio use the person's own folders.</summary>
internal static partial class Program
{
    /// <summary>Runs <paramref name="body"/> with these environment variables, then puts the old values back.</summary>
    private static void S671With(IReadOnlyDictionary<string, string?> values, Action body)
    {
        var old = values.Keys.ToDictionary(k => k, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var (k, v) in values) Environment.SetEnvironmentVariable(k, v);
            body();
        }
        finally
        {
            foreach (var (k, v) in old) Environment.SetEnvironmentVariable(k, v);
        }
    }

    // ------------------------------------------------------------------ T672 a relative kit folder stops the program (I2 A)

    private static void T672RelativeKit()
    {
        // the list of variables
        var env = new Dictionary<string, string?> { ["APPDATA"] = @"C:\x", ["LOCALAPPDATA"] = @"kit\local", ["DSP_SHELL_DATA"] = @"kit\shell", ["DSP_NOTES_DATA"] = "" };
        var relative = DataFolders.RelativeFolderVariables(k => env.GetValueOrDefault(k));
        True(relative.SequenceEqual(["LOCALAPPDATA", "DSP_SHELL_DATA"]), "the relative ones are found: " + string.Join(",", relative));
        True(DataFolders.RelativeFolderVariables(_ => null).Count == 0, "nothing set: nothing wrong");

        // DSP_SHELL_DATA relative: an error, never "not set" (which meant the person's own folders)
        bool threw = false;
        S671With(new Dictionary<string, string?> { ["DSP_SHELL_DATA"] = @"evidence\kit\env\shell" }, () =>
        {
            try { DataFolders.Kit(); } catch (InvalidOperationException) { threw = true; }
        });
        True(threw, "DataFolders.Kit throws on a relative folder");
        threw = false;
        S671With(new Dictionary<string, string?> { ["DSP_SHELL_DATA"] = @"evidence\kit\env\shell" }, () =>
        {
            try { ShellSettings.Default(); } catch (InvalidOperationException) { threw = true; }
        });
        True(threw, "ShellSettings.Default throws on a relative folder");
        string full = NewDir("t672-full");
        S671With(new Dictionary<string, string?> { ["DSP_SHELL_DATA"] = full }, () => True(DataFolders.Kit() == full, "a full path is the kit"));
        S671With(new Dictionary<string, string?> { ["DSP_SHELL_DATA"] = null }, () => True(DataFolders.Kit() is null, "not set: no kit"));

        // the real program: exit code 3, says why, opens and makes nothing
        string exe = Path.Combine(_repo, "app", "Shell.Desktop", "bin", "Release", "net10.0", "Leaf Studio.exe");
        True(File.Exists(exe), "Leaf Studio.exe is built");
        string cwd = NewDir("t672-cwd");
        string safe = NewDir("t672-safe");
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            CreateNoWindow = true,
        };
        // every other folder points at a throw-away one, so that a failure here still cannot reach the person's
        info.Environment["APPDATA"] = Path.Combine(safe, "roaming");
        info.Environment["LOCALAPPDATA"] = Path.Combine(safe, "local");
        info.Environment["DSP_NOTES_DATA"] = Path.Combine(safe, "notes");
        info.Environment["DS_REAL_APPDATA"] = Path.Combine(safe, "roaming");
        info.Environment["DSP_SHELL_DATA"] = @"kit\env\shell";
        info.Environment["DSP_SHELL_SPLASH"] = "0";
        using var p = Process.Start(info)!;
        var errRead = p.StandardError.ReadToEndAsync();
        bool exited = p.WaitForExit(30_000);
        if (!exited) p.Kill(true);
        string err = errRead.Wait(5_000) ? errRead.Result : "";
        True(exited, "the program stops by itself");
        True(p.ExitCode == 3, "exit code 3: " + p.ExitCode);
        True(err.Contains("DSP_SHELL_DATA", StringComparison.Ordinal) && err.Contains("不啟動", StringComparison.Ordinal), "it says why: " + err);
        True(!Directory.EnumerateFileSystemEntries(cwd).Any(), "nothing is made beside it");
        True(!Directory.Exists(Path.Combine(safe, "local")) || !Directory.EnumerateFiles(Path.Combine(safe, "local"), "*", SearchOption.AllDirectories).Any(),
            "nothing is written in the other folders either");
    }

    // ------------------------------------------------------------------ T673 the LOCALAPPDATA / APPDATA variables are read (I3 A)

    private static void T673FolderVariables()
    {
        string local = NewDir("t673-local"), roaming = NewDir("t673-roaming");
        S671With(new Dictionary<string, string?> { ["LOCALAPPDATA"] = local, ["APPDATA"] = roaming, ["DSP_SHELL_DATA"] = null }, () =>
        {
            True(DataFolders.LocalAppData() == local, "DataFolders.LocalAppData reads the variable");
            True(DataFolders.AppData() == roaming, "DataFolders.AppData reads the variable");
            True(leafcore::Leaf.Registry.ProjectRegistry.DefaultPath().StartsWith(local + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                "the project catalog: " + leafcore::Leaf.Registry.ProjectRegistry.DefaultPath());
            True(leafcore::Leaf.Artifacts.ArtifactStore.DefaultDataRoot().StartsWith(local + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                "the artifacts: " + leafcore::Leaf.Artifacts.ArtifactStore.DefaultDataRoot());
            True(ShellSettings.Default().DataDirectory.StartsWith(local + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                "the shell settings: " + ShellSettings.Default().DataDirectory);
        });
        // not set: Windows' own folders, as before
        S671With(new Dictionary<string, string?> { ["LOCALAPPDATA"] = null, ["APPDATA"] = null }, () =>
        {
            True(DataFolders.LocalAppData() == Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "not set: the known local folder");
            True(DataFolders.AppData() == Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "not set: the known roaming folder");
        });
        // no code outside DataFolders / the two Leaf defaults asks Windows for these folders directly any more
        var direct = new List<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(_repo, "app"), "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(Path.Combine(_repo, "app"), file);
            if (rel.Contains(@"\bin\") || rel.Contains(@"\obj\") || rel.Contains("Tests") || rel.StartsWith("LeafStem.", StringComparison.Ordinal)) continue;
            if (rel is @"Dsp.Core\DataFolders.cs" or @"Leaf.Registry\ProjectRegistry.cs") continue;
            string text = File.ReadAllText(file);
            if (text.Contains("SpecialFolder.LocalApplicationData", StringComparison.Ordinal) || text.Contains("SpecialFolder.ApplicationData", StringComparison.Ordinal))
                direct.Add(rel);
        }
        True(direct.Count == 0, "only DataFolders asks Windows for the data folders: " + string.Join(", ", direct));
    }
}
