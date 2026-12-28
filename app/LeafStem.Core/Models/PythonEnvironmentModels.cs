// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Core.Models;

public enum PythonEnvKind
{
    ProjectVenv,
    CondaEnv,
    CondaBase,
    SystemPython,
    PyenvWin,
    PoetryVenv,
    PyCharmSynced,
    Custom
}

public sealed record PythonEnvironmentInfo(
    string Id,
    string DisplayName,
    string EnvName,
    PythonEnvKind Kind,
    string PythonExecutablePath,
    string RootDirectory,
    string Version,
    string? CondaExecutablePath = null,
    string? BaseInterpreterPath = null,
    bool IsValid = true,
    bool IsProjectLocal = false,
    string SourceHint = "")
{
    public string ShortVersion
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Version)) return string.Empty;
            var parts = Version.Split('.', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 ? $"{parts[0]}.{parts[1]}" : Version;
        }
    }

    public string GetStatusBarLabel()
    {
        string ver = string.IsNullOrWhiteSpace(ShortVersion) ? string.Empty : $" ({ShortVersion})";
        return Kind switch
        {
            PythonEnvKind.CondaEnv => $"Conda: {EnvName}{ver}",
            PythonEnvKind.CondaBase => $"Conda: base{ver}",
            PythonEnvKind.ProjectVenv => $"({EnvName}) Python{(string.IsNullOrWhiteSpace(ShortVersion) ? string.Empty : " " + ShortVersion)}",
            PythonEnvKind.PoetryVenv => $"Poetry: {EnvName}{ver}",
            PythonEnvKind.PyenvWin => $"pyenv: {EnvName}",
            PythonEnvKind.PyCharmSynced => $"PyCharm: {EnvName}{ver}",
            PythonEnvKind.Custom => $"Python: {EnvName}{ver}",
            _ => $"Python {(string.IsNullOrWhiteSpace(Version) ? EnvName : Version)}"
        };
    }

    public string GetTerminalPromptPrefix() => $"{GetTerminalEnvTag(this)} ";

    public static string GetTerminalEnvTag(PythonEnvironmentInfo? env)
    {
        if (env is null || !env.IsValid)
        {
            return "[no-py]";
        }

        string verOrName = !string.IsNullOrWhiteSpace(env.ShortVersion)
            ? env.ShortVersion
            : (!string.IsNullOrWhiteSpace(env.Version) ? env.Version : env.EnvName);

        return env.Kind switch
        {
            PythonEnvKind.CondaBase => "[conda:base]",
            PythonEnvKind.CondaEnv => $"[conda:{(string.IsNullOrWhiteSpace(env.EnvName) ? "env" : env.EnvName)}]",
            PythonEnvKind.ProjectVenv or PythonEnvKind.PoetryVenv => $"[venv:{(string.IsNullOrWhiteSpace(env.EnvName) ? ".venv" : env.EnvName)}]",
            _ => $"[py:{(string.IsNullOrWhiteSpace(verOrName) ? "python" : verOrName)}]"
        };
    }

    public static string FormatTerminalPrompt(PythonEnvironmentInfo? env, string? workspaceFolder)
    {
        string tag = GetTerminalEnvTag(env);
        string folderName = string.Empty;
        if (!string.IsNullOrWhiteSpace(workspaceFolder))
        {
            string trimmed = workspaceFolder.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            folderName = Path.GetFileName(trimmed);
            if (string.IsNullOrWhiteSpace(folderName))
            {
                folderName = trimmed;
            }
        }

        if (string.IsNullOrWhiteSpace(folderName))
        {
            folderName = "workspace";
        }

        return $"{tag} PS {folderName}>";
    }

    public static string FormatRunEnvironmentBanner(PythonEnvironmentInfo? env, string? fallbackPythonExe = null)
    {
        if (env is not null && env.IsValid)
        {
            string ver = !string.IsNullOrWhiteSpace(env.ShortVersion)
                ? env.ShortVersion
                : (!string.IsNullOrWhiteSpace(env.Version) ? env.Version : string.Empty);
            string verSuffix = string.IsNullOrWhiteSpace(ver) ? string.Empty : $" {ver}";

            string label = env.Kind switch
            {
                PythonEnvKind.CondaBase => $"Conda (base) · Python{verSuffix}",
                PythonEnvKind.CondaEnv => $"Conda ({env.EnvName}) · Python{verSuffix}",
                PythonEnvKind.ProjectVenv => $"Venv ({env.EnvName}) · Python{verSuffix}",
                PythonEnvKind.PoetryVenv => $"Poetry ({env.EnvName}) · Python{verSuffix}",
                _ => $"Python{(string.IsNullOrWhiteSpace(verSuffix) ? " " + env.EnvName : verSuffix)}"
            };

            return $"▶ 執行環境：{label.Trim()} ({env.PythonExecutablePath})";
        }

        if (!string.IsNullOrWhiteSpace(fallbackPythonExe))
        {
            return $"▶ 執行環境：Python ({fallbackPythonExe})";
        }

        return "▶ 執行環境：本機預設執行器（未指定 Python 解譯器）";
    }

    public int PriorityRank => Kind switch
    {
        PythonEnvKind.ProjectVenv => 0,
        PythonEnvKind.CondaEnv => 1,
        PythonEnvKind.CondaBase => 2,
        PythonEnvKind.PoetryVenv => 3,
        PythonEnvKind.PyenvWin => 4,
        PythonEnvKind.SystemPython => 5,
        PythonEnvKind.PyCharmSynced => 6,
        _ => 7
    };
}

public sealed record PythonPackageInfo(
    string Name,
    string Version,
    string Summary,
    string Location);

public sealed record DetectedIdeToolInfo(
    string Name,
    string Version,
    string ExecutablePath,
    bool IsInstallerOnly,
    string SourceHint);

public sealed record PythonDiscoveryReport(
    IReadOnlyList<PythonEnvironmentInfo> Environments,
    IReadOnlyList<DetectedIdeToolInfo> DetectedIdeTools,
    string? PrimaryCondaExecutablePath);
