using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Dsp;

/// <summary>The shell's own settings file, <c>%LOCALAPPDATA%\DuplexScanPDF\shell\settings.json</c> (or
/// <c>DSP_SHELL_DATA</c>): <c>{ "Version": 1, "UiLanguage": "system" | one of the 55 codes in UiLanguages (zh-TW, en-US, zh-CN, ja…), "Splash": true | false }</c>.
/// <c>Splash</c> (S4.0b) is optional: missing or not a boolean reads as true; every save writes both fields.
/// S4.10 R0 adds two optional fields: <c>"UiAnimations": "system" | "on" | "off"</c> (missing or unknown reads as
/// system) and <c>"ShowLabels": true | false</c> (missing or not a boolean reads as false). A save keeps the other
/// fields of a valid file as they are.
/// A broken file reads as the defaults and reading never changes it. Before a save replaces a broken file, the
/// broken one is kept next to it (settings.broken-yyyyMMdd-HHmmss.json). With no file yet, the Tk version's
/// community_preferences.json is read (read only, never written) for its ui_language.</summary>
public sealed class ShellSettings
{
    public required string DataDirectory { get; init; }
    public string? LegacyPreferencesFile { get; init; }
    public string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public const string AnimationsSystem = "system", AnimationsOn = "on", AnimationsOff = "off";
    public static readonly IReadOnlyList<string> AnimationChoices = [AnimationsSystem, AnimationsOn, AnimationsOff];
    /// <summary>S4.10 R1 (D112 A): <c>"UiTheme": "system" | "light" | "dark"</c>; missing or unknown reads as system.</summary>
    public const string ThemeSystem = "system", ThemeLight = "light", ThemeDark = "dark";
    public static readonly IReadOnlyList<string> ThemeChoices = [ThemeSystem, ThemeLight, ThemeDark];

    public static ShellSettings Default()
    {
        // S6.71 (I2, I3 A): a kit folder that is not a full path throws; the bases read the variables first
        string data = DataFolders.Kit() ?? Path.Combine(DataFolders.Local(DataFolders.LocalAppData()), "shell");
        string roaming = DataFolders.AppData();
        return new ShellSettings
        {
            DataDirectory = data,
            LegacyPreferencesFile = roaming.Length > 0 ? Path.Combine(DataFolders.Roaming(roaming), "community_preferences.json") : null,
        };
    }

    /// <summary>The saved language choice ("system" when nothing valid is saved).</summary>
    public string LoadLanguageChoice()
    {
        if (File.Exists(SettingsPath)) return ReadOwn(out string? choice) ? choice! : ShellText.System;
        return ReadLegacy() ?? ShellText.System;
    }

    public void SaveLanguageChoice(string choice)
    {
        string saved = ShellText.NormalizeChoice(choice) ?? throw new ArgumentException("unknown language choice", nameof(choice));
        Write(o => { o["UiLanguage"] = saved; o["Splash"] = LoadSplash(); });
    }

    /// <summary>S4.0b: whether the start-up animation plays (true when nothing valid is saved).</summary>
    public bool LoadSplash() => !File.Exists(SettingsPath) || !ReadOwn(out _) || ReadSplash();

    public void SaveSplash(bool on) => Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = on; });

    /// <summary>S4.10 R0: the interface animation choice ("system" when nothing valid is saved).</summary>
    public string LoadUiAnimations() =>
        ReadField("UiAnimations") is JsonValue v && v.TryGetValue(out string? a) && AnimationChoices.Contains(a) ? a : AnimationsSystem;

    public void SaveUiAnimations(string choice)
    {
        if (!AnimationChoices.Contains(choice)) throw new ArgumentException("unknown animation choice", nameof(choice));
        Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash(); o["UiAnimations"] = choice; });
    }

    /// <summary>S6.64 (D4 A): <c>"UiPalette"</c>, Leaf Studio's colours ("leaf") or 葉紙／苔蘚 ("stem"); "leaf" when nothing valid is saved.</summary>
    public const string PaletteLeaf = "leaf", PaletteStem = "stem";
    public static readonly IReadOnlyList<string> PaletteChoices = [PaletteLeaf, PaletteStem];

    public string LoadUiPalette() =>
        ReadField("UiPalette") is JsonValue v && v.TryGetValue(out string? p) && PaletteChoices.Contains(p) ? p : PaletteLeaf;

    public void SaveUiPalette(string choice)
    {
        if (!PaletteChoices.Contains(choice)) throw new ArgumentException("unknown palette", nameof(choice));
        Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash(); o["UiPalette"] = choice; });
    }

    /// <summary>S4.10 R0: whether icon buttons show their text next to the icon (false when nothing valid is saved).</summary>
    public string LoadUiTheme() =>
        ReadField("UiTheme") is JsonValue v && v.TryGetValue(out string? t) && ThemeChoices.Contains(t) ? t : ThemeSystem;

    public void SaveUiTheme(string choice)
    {
        if (!ThemeChoices.Contains(choice)) throw new ArgumentException("unknown theme choice", nameof(choice));
        Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash(); o["UiTheme"] = choice; });
    }

    public bool LoadShowLabels() => ReadField("ShowLabels") is JsonValue v && v.TryGetValue(out bool on) && on;

    public void SaveShowLabels(bool on) =>
        Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash(); o["ShowLabels"] = on; });

    /// <summary>S6.31 (D5 A): <c>"LargeText"</c> (false when nothing valid is saved).</summary>
    public bool LoadLargeText() => ReadField("LargeText") is JsonValue v && v.TryGetValue(out bool on) && on;

    public void SaveLargeText(bool on) =>
        Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash(); o["LargeText"] = on; });

    /// <summary>S6.69 (K7 A): <c>"Folded"</c>, the parts of the screen folded away (keys such as "chat.tools"; at most 20 of 40 characters).</summary>
    public IReadOnlySet<string> LoadFolded() => ReadField("Folded") is JsonArray a
        ? a.Select(n => n is JsonValue v && v.TryGetValue(out string? k) ? k : null).OfType<string>().Where(k => k.Length is > 0 and <= 40).Take(20).ToHashSet(StringComparer.Ordinal)
        : new HashSet<string>(StringComparer.Ordinal);

    public void SaveFolded(IEnumerable<string> keys) =>
        Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash(); o["Folded"] = new JsonArray([.. keys.Where(k => k.Length is > 0 and <= 40).Distinct().Order(StringComparer.Ordinal).Take(20).Select(k => (JsonNode)k)]); });

    /// <summary>S6.83k (K7 A): <c>"CodeColours"</c>, the chosen code colours ("light.keyword" → #RRGGBB; at most 32).</summary>
    public IReadOnlyDictionary<string, string> LoadCodeColours() => ReadField("CodeColours") is JsonObject o
        ? o.Where(p => p.Key.Length <= 24 && p.Value is JsonValue v && v.TryGetValue(out string? c) && c.Length is 7 or 9 && c[0] == '#')
            .Take(32).ToDictionary(p => p.Key, p => (string)p.Value!, StringComparer.Ordinal)
        : new Dictionary<string, string>(StringComparer.Ordinal);

    public void SaveCodeColours(IReadOnlyDictionary<string, string> colours) =>
        Write(o =>
        {
            o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash();
            var c = new JsonObject();
            foreach (var (k, v) in colours.Take(32)) c[k] = v;
            o["CodeColours"] = c;
        });

    /// <summary>S6.83k (K7 A): <c>"CodeAutoDetect"</c>, whether a code box with no language written guesses it (true when nothing valid is saved).</summary>
    public bool LoadCodeAutoDetect() => !(ReadField("CodeAutoDetect") is JsonValue v && v.TryGetValue(out bool on) && !on);

    public void SaveCodeAutoDetect(bool on) =>
        Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash(); o["CodeAutoDetect"] = on; });

    /// <summary>Canvas preview (spec CANVAS_PREVIEW, P1 A): <c>"CanvasPreview"</c>, the 實驗功能 switch of the 專案畫布 preview
    /// (false when nothing valid is saved: off unless turned on).</summary>
    public bool LoadCanvasPreview() => ReadField("CanvasPreview") is JsonValue v && v.TryGetValue(out bool on) && on;

    public void SaveCanvasPreview(bool on) =>
        Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash(); o["CanvasPreview"] = on; });

    /// <summary>S6.33 (F3 A): <c>"SearchText"</c>, whether 搜尋全部 looks inside files (true when nothing valid is saved).</summary>
    public bool LoadSearchText() => !(ReadField("SearchText") is JsonValue v && v.TryGetValue(out bool on) && !on);

    public void SaveSearchText(bool on) =>
        Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash(); o["SearchText"] = on; });

    /// <summary>S6.34 (H1 A): <c>"ChatBridge"</c>, whether Leaf Chat may connect (null: never turned on).</summary>
    public bool? LoadChatBridge() => ReadField("ChatBridge") is JsonValue v && v.TryGetValue(out bool on) ? on : null;

    public void SaveChatBridge(bool on) =>
        Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash(); o["ChatBridge"] = on; });

    /// <summary>S6.82 (K5 A): <c>"AiPrograms"</c>, whether other AI programs may connect (off when missing).</summary>
    public bool LoadAiPrograms() => ReadField("AiPrograms") is JsonValue v && v.TryGetValue(out bool on) && on;

    public void SaveAiPrograms(bool on) =>
        Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash(); o["AiPrograms"] = on; });

    private bool Flag(string field, bool missing) => ReadField(field) is JsonValue v && v.TryGetValue(out bool on) ? on : missing;

    private void Keep(string field, JsonNode? value) =>
        Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash(); o[field] = value; });

    /// <summary>S6.82c (spec 9.1): <c>"AiProgramsAllowed"</c>, whether the person has allowed AI access once in the small window (one who
    /// had turned it on before S6.82c has).</summary>
    public bool LoadAiProgramsAllowed() => Flag("AiProgramsAllowed", LoadAiPrograms());

    public void SaveAiProgramsAllowed() => Keep("AiProgramsAllowed", true);

    /// <summary>S6.82c (spec 9.1): <c>"AiManager"</c>, whether the AI task manager may look at the AI programs that run (off when missing).</summary>
    public bool LoadAiManager() => Flag("AiManager", false);

    public void SaveAiManager(bool on) => Keep("AiManager", on);

    /// <summary>S6.82c (G1 A): <c>"AiBell"</c>, whether a program may ask to be let in while AI access is off (on when missing).</summary>
    public bool LoadAiBell() => Flag("AiBell", true);

    public void SaveAiBell(bool on) => Keep("AiBell", on);

    /// <summary>S6.82c (G2 A): <c>"AiNeverAsk"</c>, the names 「不要再問這個程式」 was pressed for (at most 50).</summary>
    public IReadOnlyList<string> LoadAiNeverAsk() => ReadField("AiNeverAsk") is JsonArray a
        ? [.. a.Select(n => n is JsonValue v && v.TryGetValue(out string? k) ? k : null).OfType<string>().Where(k => k.Length is > 0 and <= 40).Take(50)] : [];

    public void SaveAiNeverAsk(IEnumerable<string> names) => Keep("AiNeverAsk", new JsonArray([.. names.Distinct(StringComparer.OrdinalIgnoreCase).TakeLast(50).Select(n => (JsonNode)n)]));

    /// <summary>S6.82c (spec 1): <c>"AiManagerWindow"</c>, the AI task manager's place: left, top, width, height, then 1 when maximized and 1
    /// when 較少詳細資料. Null when nothing valid is saved.</summary>
    public IReadOnlyList<int>? LoadAiManagerWindow() => ReadField("AiManagerWindow") is JsonArray { Count: 6 } a
        && a.Select(n => n is JsonValue v && v.TryGetValue(out int i) && Math.Abs((long)i) < 100000 ? i : (int?)null).ToList() is var all && all.All(i => i is not null)
        ? [.. all.Select(i => i!.Value)] : null;

    public void SaveAiManagerWindow(IReadOnlyList<int> place) => Keep("AiManagerWindow", new JsonArray([.. place.Select(i => (JsonNode)i)]));

    /// <summary>S4.13b (D176 A): <c>"OcrPreset"</c>, the Tk label of the chosen OCR language preset. Missing, unknown,
    /// or a preset Leaf cannot run (<see cref="OcrSettings.RunsInLeaf"/>) reads as
    /// <see cref="OcrSettings.LeafDefaultPreset"/>. Contract (Claude); body is the implementer's.</summary>
    public string LoadOcrPreset() =>
        ReadField("OcrPreset") is JsonValue value && value.TryGetValue(out string? label)
        && OcrSettings.Find(label) is { } preset && OcrSettings.RunsInLeaf(preset) ? preset.Label : OcrSettings.LeafDefaultPreset;

    /// <summary>S4.13b: saves the preset (keeps the other fields, like the other savers). An unknown label or one Leaf
    /// cannot run → <see cref="ArgumentException"/>.</summary>
    public void SaveOcrPreset(string label)
    {
        if (OcrSettings.Find(label) is not { } preset || !OcrSettings.RunsInLeaf(preset))
            throw new ArgumentException("Unsupported OCR preset.", nameof(label));
        Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash(); o["OcrPreset"] = label; });
    }

    /// <summary>S6.26 (U3 A): <c>"WorkspacePage"</c>, the workspace page used last (null: none saved).</summary>
    public string? LoadWorkspacePage() => ReadField("WorkspacePage") is JsonValue v && v.TryGetValue(out string? page) ? page : null;

    /// <summary>S6.26: changing pages saves this by itself, so unlike the other savers it leaves a broken file alone.</summary>
    public void SaveWorkspacePage(string page)
    {
        if (File.Exists(SettingsPath) && !ReadOwn(out _)) return;
        Write(o => { o["UiLanguage"] = LoadLanguageChoice(); o["Splash"] = LoadSplash(); o["WorkspacePage"] = page; });
    }

    /// <summary>S6.27 (V2 A): <c>"ProjectsSections"</c>, the 專案 page's details sections opened or closed by hand.</summary>
    public IReadOnlyDictionary<string, bool> LoadProjectsSections()
    {
        var sections = new Dictionary<string, bool>();
        if (ReadField("ProjectsSections") is JsonObject o)
            foreach (var (name, value) in o)
                if (value is JsonValue v && v.TryGetValue(out bool open)) sections[name] = open;
        return sections;
    }

    /// <summary>S6.27: like <see cref="SaveWorkspacePage"/>, leaves a broken file alone.</summary>
    public void SaveProjectsSections(IReadOnlyDictionary<string, bool> sections)
    {
        if (File.Exists(SettingsPath) && !ReadOwn(out _)) return;
        Write(o =>
        {
            o["UiLanguage"] = LoadLanguageChoice();
            o["Splash"] = LoadSplash();
            var all = new JsonObject();
            foreach (var (name, open) in sections) all[name] = open;
            o["ProjectsSections"] = all;
        });
    }

    /// <summary>A field of a valid settings file, else null.</summary>
    private JsonNode? ReadField(string name)
    {
        if (!File.Exists(SettingsPath) || !ReadOwn(out _)) return null;
        try { return JsonNode.Parse(File.ReadAllBytes(SettingsPath)) is JsonObject o ? o[name] : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Writes the file: the fields of the current valid file (none when it is missing or broken; a broken one is
    /// kept next to it first), changed by <paramref name="change"/>, with Version 1.</summary>
    /// <summary>S6.77 (Q1 A #5): the read, the change and the write under the program's one settings lock (two saves at the same time,
    /// from two windows or the window and a background task, each keep their change).</summary>
    private void Write(Action<JsonObject> change)
    {
        lock (AppStore.WriteLock) WriteLocked(change);
    }

    private void WriteLocked(Action<JsonObject> change)
    {
        Directory.CreateDirectory(DataDirectory);
        var o = new JsonObject();
        if (File.Exists(SettingsPath))
        {
            if (!ReadOwn(out _))
                File.Copy(SettingsPath, Path.Combine(DataDirectory, $"settings.broken-{DateTime.Now:yyyyMMdd-HHmmss}.json"), overwrite: false);
            else
            {
                try { o = JsonNode.Parse(File.ReadAllBytes(SettingsPath)) as JsonObject ?? new JsonObject(); }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { o = new JsonObject(); }
            }
        }
        o["Version"] = 1;
        change(o);
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(o, new JsonSerializerOptions { WriteIndented = true });
        string temp = Path.Combine(DataDirectory, "settings.json." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(body);
                fs.Flush(flushToDisk: true);
            }
            File.Move(temp, SettingsPath, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    /// <summary>True when settings.json is a valid version-1 file; <paramref name="choice"/> is its language.</summary>
    private bool ReadOwn(out string? choice)
    {
        choice = null;
        try
        {
            if (JsonNode.Parse(File.ReadAllBytes(SettingsPath)) is not JsonObject o) return false;
            if (o["Version"] is not JsonValue v || !v.TryGetValue(out int version) || version != 1) return false;
            if (o["UiLanguage"] is not JsonValue l || !l.TryGetValue(out string? lang) || ShellText.NormalizeChoice(lang) is not { } known) return false;
            choice = known;   // S6.58: "en" (V10's code) reads as English
            return true;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return false; }
    }

    private bool ReadSplash()
    {
        try
        {
            return JsonNode.Parse(File.ReadAllBytes(SettingsPath)) is not JsonObject o
                || o["Splash"] is not JsonValue v || !v.TryGetValue(out bool on) || on;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return true; }
    }

    private string? ReadLegacy()
    {
        if (LegacyPreferencesFile is null || !File.Exists(LegacyPreferencesFile)) return null;
        try
        {
            using var fs = new FileStream(LegacyPreferencesFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (JsonNode.Parse(fs) is not JsonObject o || o["ui_language"] is not JsonValue l || !l.TryGetValue(out string? lang)) return null;
            return ShellText.NormalizeChoice(lang);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}
