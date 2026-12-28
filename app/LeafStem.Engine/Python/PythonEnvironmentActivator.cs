// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using LeafStem.Core.Models;
using LeafStem.Engine.Terminal;

namespace LeafStem.Engine.Python;

/// <summary>
/// Full Windows Conda / Virtualenv activation environment builder matching PyCharm's activation semantics.
/// Prevents NumPy / PyTorch / SciPy / OpenSSL DLL load failures by prepending Library\bin &amp; mingw-w64\bin.
/// </summary>
public static class PythonEnvironmentActivator
{
    /// <summary>This program's own environment variables.</summary>
    public static Dictionary<string, string> CurrentEnvironment() => Copy(new System.Diagnostics.ProcessStartInfo());

    /// <summary>Gives the program to be started the variables of an activated environment; null: nothing changes.</summary>
    public static void Apply(System.Diagnostics.ProcessStartInfo info, PythonEnvironmentInfo? env)
    {
        if (env is null) return;
        var activated = BuildActivatedEnvironmentVariables(env, Copy(info));
        info.Environment.Clear();
        foreach (var (name, value) in activated) info.Environment[name] = value;
    }

    private static Dictionary<string, string> Copy(System.Diagnostics.ProcessStartInfo info) =>
        info.Environment.Where(v => v.Value is not null).ToDictionary(v => v.Key, v => v.Value!, StringComparer.OrdinalIgnoreCase);

    public static Dictionary<string, string> BuildActivatedEnvironmentVariables(
        PythonEnvironmentInfo env,
        IDictionary<string, string> baseEnv,
        bool checkDirectoryExists = true)
    {
        ArgumentNullException.ThrowIfNull(env);

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (baseEnv is not null)
        {
            foreach (var kv in baseEnv)
            {
                result[kv.Key] = kv.Value;
            }
        }

        string root = env.RootDirectory;
        var prependDirs = new List<string>();

        void AddIfApplicable(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            if (!checkDirectoryExists || Directory.Exists(dir))
            {
                prependDirs.Add(dir);
            }
        }

        // Always strip conflicting PYTHONHOME
        result.Remove("PYTHONHOME");

        switch (env.Kind)
        {
            case PythonEnvKind.CondaBase:
            case PythonEnvKind.CondaEnv:
                AddIfApplicable(root);
                AddIfApplicable(Path.Combine(root, "Library", "mingw-w64", "bin"));
                AddIfApplicable(Path.Combine(root, "Library", "usr", "bin"));
                AddIfApplicable(Path.Combine(root, "Library", "bin"));
                AddIfApplicable(Path.Combine(root, "Scripts"));
                AddIfApplicable(Path.Combine(root, "bin"));

                if (!string.IsNullOrWhiteSpace(env.CondaExecutablePath))
                {
                    string? condaExeDir = Path.GetDirectoryName(env.CondaExecutablePath);
                    string? condaRoot = condaExeDir is not null &&
                        (Path.GetFileName(condaExeDir).Equals("Scripts", StringComparison.OrdinalIgnoreCase) ||
                         Path.GetFileName(condaExeDir).Equals("condabin", StringComparison.OrdinalIgnoreCase))
                        ? Path.GetDirectoryName(condaExeDir)
                        : condaExeDir;
                    if (!string.IsNullOrWhiteSpace(condaRoot))
                    {
                        AddIfApplicable(Path.Combine(condaRoot, "condabin"));
                    }
                }

                result["CONDA_PREFIX"] = root;
                result["CONDA_DEFAULT_ENV"] = env.EnvName;
                result["CONDA_SHLVL"] = "1";
                result["CONDA_PROMPT_MODIFIER"] = $"({env.EnvName}) ";
                result.Remove("VIRTUAL_ENV");
                break;

            case PythonEnvKind.ProjectVenv:
            case PythonEnvKind.PoetryVenv:
                AddIfApplicable(Path.Combine(root, "Scripts"));
                AddIfApplicable(Path.Combine(root, "bin"));
                AddIfApplicable(root);

                result["VIRTUAL_ENV"] = root;
                result.Remove("CONDA_PREFIX");
                result.Remove("CONDA_DEFAULT_ENV");
                result.Remove("CONDA_SHLVL");
                result.Remove("CONDA_PROMPT_MODIFIER");
                break;

            default:
                string exeDir = Path.GetDirectoryName(env.PythonExecutablePath) ?? root;
                AddIfApplicable(exeDir);
                AddIfApplicable(Path.Combine(exeDir, "Scripts"));
                AddIfApplicable(Path.Combine(exeDir, "bin"));
                break;
        }

        // Rebuild PATH preserving activated directories at the very front, WindowsApps shims at the end
        result.TryGetValue("PATH", out string? existingPath);
        result["PATH"] = BuildActivatedPath(prependDirs, existingPath);
        result["PYTHONUTF8"] = "1";
        result["PYTHONIOENCODING"] = "utf-8";

        return result;
    }

    private static string BuildActivatedPath(IReadOnlyList<string> prependDirs, string? existingPath)
    {
        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddUnique(string? entry)
        {
            if (string.IsNullOrWhiteSpace(entry)) return;
            string clean = entry.Trim().Trim('"');
            if (clean.Length > 0 && seen.Add(clean))
            {
                ordered.Add(clean);
            }
        }

        foreach (string dir in prependDirs) AddUnique(dir);

        var deferredShims = new List<string>();
        if (!string.IsNullOrWhiteSpace(existingPath))
        {
            foreach (string part in existingPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (LocalProcessRunnerService.IsWindowsAppsShimPath(part))
                {
                    deferredShims.Add(part);
                }
                else
                {
                    AddUnique(part);
                }
            }
        }

        foreach (string shim in deferredShims) AddUnique(shim);
        return string.Join(Path.PathSeparator, ordered);
    }
}
