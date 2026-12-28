namespace DuplexScanPDF.Dsp;

/// <summary>S6.20 (spec _handoff/S6_20_LEAF_STUDIO_RENAME_SPEC_zh_TW.md, R5 A, ADR-0039): the names of the user's data
/// folders. Each caller keeps finding the base folder as before (the APPDATA variable, or the known folder); only the
/// last part is named here.
/// <list type="bullet">
/// <item>Roaming: <c>%APPDATA%\Leaf Studio</c> (was <c>%APPDATA%\DuplexScanPDF</c>).</item>
/// <item>Local: <c>%LOCALAPPDATA%\Leaf Studio</c> (was <c>%LOCALAPPDATA%\DuplexScanPDF</c>: notes, shell, algo-ws,
/// engine-ws-notes).</item>
/// <item>Projects: <c>%LOCALAPPDATA%\Leaf Studio\projects</c> (was <c>%LOCALAPPDATA%\Leaf</c>: catalog, blobs, staging,
/// work, session, ocr).</item>
/// </list>
/// When a first-run copy (<see cref="DataMigration"/>) fails, it turns on the process-wide switch of that folder
/// (<see cref="UseOldRoamingSwitch"/>, <see cref="UseOldLocalSwitch"/>) and the program keeps using the old folders for
/// that run (R5 A: 照舊用舊資料夾).</summary>
public static class DataFolders
{
    public const string Name = "Leaf Studio";
    public const string OldRoamingName = "DuplexScanPDF";
    public const string OldLocalName = "DuplexScanPDF";
    public const string OldProjectsName = "Leaf";
    public const string ProjectsName = "projects";
    /// <summary>The data folder when APPDATA is blank (was <c>~\.duplexscanpdf</c>).</summary>
    public const string ProfileName = ".leafstudio", OldProfileName = ".duplexscanpdf";
    /// <summary>An <see cref="AppContext"/> switch, so that every assembly of the process sees the same choice
    /// (Notes.UI and Notes.Core read the local one by this name without referring to Dsp.Core).</summary>
    public const string UseOldRoamingSwitch = "LeafStudio.UseOldRoamingFolder", UseOldLocalSwitch = "LeafStudio.UseOldLocalFolder";

    /// <summary>True when this run uses the old roaming folder (its copy failed).</summary>
    public static bool UseOldRoaming => AppContext.TryGetSwitch(UseOldRoamingSwitch, out bool old) && old;
    /// <summary>True when this run uses the old local folders (their copy failed).</summary>
    public static bool UseOldLocal => AppContext.TryGetSwitch(UseOldLocalSwitch, out bool old) && old;

    /// <summary>The roaming folder's own name ("Leaf Studio", or "DuplexScanPDF" when <see cref="UseOldRoaming"/>).</summary>
    public static string RoamingName => UseOldRoaming ? OldRoamingName : Name;
    /// <summary>The local folder's own name ("Leaf Studio", or "DuplexScanPDF" when <see cref="UseOldLocal"/>).</summary>
    public static string LocalName => UseOldLocal ? OldLocalName : Name;

    /// <summary><paramref name="appData"/>\Leaf Studio.</summary>
    public static string Roaming(string appData) => Path.Combine(appData, RoamingName);
    /// <summary><paramref name="localAppData"/>\Leaf Studio.</summary>
    public static string Local(string localAppData) => Path.Combine(localAppData, LocalName);
    /// <summary><paramref name="localAppData"/>\Leaf Studio\projects (or <paramref name="localAppData"/>\Leaf).</summary>
    public static string Projects(string localAppData) =>
        UseOldLocal ? Path.Combine(localAppData, OldProjectsName) : Path.Combine(localAppData, Name, ProjectsName);
    /// <summary>~\.leafstudio (or ~\.duplexscanpdf), when APPDATA is blank.</summary>
    public static string Profile(string userProfile) => Path.Combine(userProfile, UseOldRoaming ? OldProfileName : ProfileName);

    /// <summary>S6.71 (I2 A): the variables that point Leaf Studio at a test kit's folders instead of the person's.</summary>
    public const string KitVariable = "DSP_SHELL_DATA", NotesVariable = "DSP_NOTES_DATA";
    /// <summary>S6.82b (E5 A): where the AI programs' own settings are looked for instead of the user's folder (a test kit sets it).</summary>
    public const string AiHomeVariable = "DSP_AI_HOME";
    public static readonly IReadOnlyList<string> FolderVariables = ["APPDATA", "LOCALAPPDATA", KitVariable, NotesVariable, AiHomeVariable];

    /// <summary>S6.71 (I3 A): the base of the local folders: the LOCALAPPDATA variable (a test kit sets it), else the
    /// known folder (Environment.GetFolderPath does not read the variable on Windows).</summary>
    public static string LocalAppData() => Base("LOCALAPPDATA", Environment.SpecialFolder.LocalApplicationData);
    /// <summary>S6.71 (I3 A): the base of the roaming folders: the APPDATA variable, else the known folder.</summary>
    public static string AppData() => Base("APPDATA", Environment.SpecialFolder.ApplicationData);

    /// <summary>S6.82: Windows' own folders, whatever the variables say: what an AI program is never given (a test kit's variables
    /// must not open the person's real folders to it).</summary>
    public static string KnownLocalAppData() => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string KnownAppData() => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    /// <summary>S6.82b: the user's folder as the AI programs have it (~\.cursor, ~\.codex ...): DSP_AI_HOME when a test kit sets it,
    /// else USERPROFILE (what those programs read), else Windows' own.</summary>
    public static string AiHome() =>
        (Environment.GetEnvironmentVariable(AiHomeVariable) ?? "").Trim() is { Length: > 0 } kit ? Path.GetFullPath(kit)
        : (Environment.GetEnvironmentVariable("USERPROFILE") ?? "").Trim() is { Length: > 0 } v && Path.IsPathFullyQualified(v) ? Path.GetFullPath(v)
        : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>S6.82b: a test kit's AI home is set (the AI programs' commands then get it as their home too).</summary>
    public static bool AiHomeIsKit => (Environment.GetEnvironmentVariable(AiHomeVariable) ?? "").Trim().Length > 0;

    private static string Base(string variable, Environment.SpecialFolder known) =>
        (Environment.GetEnvironmentVariable(variable) ?? "").Trim() is { Length: > 0 } v
            ? Path.GetFullPath(v)                        // never the known folder when the variable is set (I2: refused at start)
            : Environment.GetFolderPath(known);

    /// <summary>S6.71 (I2 A): the test kit's own folder (DSP_SHELL_DATA), null when it is not set. A folder that is not a
    /// full path is an error, never "not set": that silently used the person's own folders (2026-12-21).</summary>
    public static string? Kit()
    {
        string v = (Environment.GetEnvironmentVariable(KitVariable) ?? "").Trim();
        if (v.Length == 0) return null;
        if (!Path.IsPathFullyQualified(v))
            throw new InvalidOperationException(KitVariable + " is not a full path: " + v);
        return v;
    }

    /// <summary>S6.71 (I2 A): the folder variables that are set but are not full paths (empty: nothing wrong).
    /// The program does not start with any of them.</summary>
    public static IReadOnlyList<string> RelativeFolderVariables(Func<string, string?>? env = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        return FolderVariables.Where(v => (env(v) ?? "").Trim() is { Length: > 0 } value && !Path.IsPathFullyQualified(value)).ToList();
    }
}
