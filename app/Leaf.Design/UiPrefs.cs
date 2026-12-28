using Avalonia.Styling;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S4.10 R0: the two interface-wide choices of the design language, kept in the shell's settings file:
/// "interface animation" system / on / off (D95: system follows Windows' animation effects) and "show text labels"
/// (D101). R1 adds the appearance choice (D112 A) and puts all three on the settings page.</summary>
public sealed class UiPrefs
{
    private readonly ShellSettings? _settings;
    private readonly Func<bool> _reducedMotion;
    private string _animations, _theme, _language, _palette;
    private bool _labels, _large;
    private readonly HashSet<string> _folded;

    public UiPrefs(ShellSettings? settings, Func<bool> reducedMotion)
    {
        _settings = settings;
        _reducedMotion = reducedMotion;
        _animations = settings?.LoadUiAnimations() ?? ShellSettings.AnimationsSystem;
        _labels = settings?.LoadShowLabels() ?? false;
        _large = settings?.LoadLargeText() ?? false;
        _theme = settings?.LoadUiTheme() ?? ShellSettings.ThemeSystem;
        _palette = settings?.LoadUiPalette() ?? ShellSettings.PaletteLeaf;
        _folded = new HashSet<string>(settings?.LoadFolded() ?? new HashSet<string>(), StringComparer.Ordinal);
        _language = InitialLanguage(settings);
        _codeAuto = settings?.LoadCodeAutoDetect() ?? true;
        _canvas = settings?.LoadCanvasPreview() ?? false;
        LeafStem.UI.Workbench.EditorColours.Apply(settings?.LoadCodeColours());          // S6.83k (K7 A)
    }

    private bool _codeAuto, _canvas;

    /// <summary>Canvas preview (P1 A): 設定 › 實驗功能 › 專案畫布（預覽）. Off unless turned on; the 專案 page shows the 畫布（預覽） tab only then.</summary>
    public bool CanvasPreview
    {
        get => _canvas;
        set
        {
            if (_canvas == value) return;
            try { _settings?.SaveCanvasPreview(value); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            _canvas = value;
            Changed?.Invoke();
        }
    }

    /// <summary>S6.83k (K7 A): a code box with no language written guesses it from the text.</summary>
    public bool CodeAutoDetect
    {
        get => _codeAuto;
        set
        {
            if (_codeAuto == value) return;
            try { _settings?.SaveCodeAutoDetect(value); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            _codeAuto = value;
            Changed?.Invoke();
        }
    }

    /// <summary>S6.83k (K7 A): one group's colour in light or dark (null: the built-in colour). Used by the workbench and notes alike.</summary>
    public bool SetCodeColour(string group, bool dark, string? hex)
    {
        var next = new Dictionary<string, string>(LeafStem.UI.Workbench.EditorColours.Custom, StringComparer.Ordinal);
        string key = (dark ? "dark." : "light.") + group;
        if (hex is null) next.Remove(key);
        else if (!Avalonia.Media.Color.TryParse(hex.Trim(), out var c)) return false;
        else next[key] = "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
        try { _settings?.SaveCodeColours(next); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        LeafStem.UI.Workbench.EditorColours.Apply(next);
        Changed?.Invoke();
        return true;
    }

    /// <summary>S6.83k (K7 A): 恢復預設 for every code colour.</summary>
    public void ResetCodeColours()
    {
        try { _settings?.SaveCodeColours(new Dictionary<string, string>()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        LeafStem.UI.Workbench.EditorColours.Apply(null);
        Changed?.Invoke();
    }

    /// <summary>S4.10 R6 (D147 A): the interface language at start - DSP_UI_LANGUAGE first, then the shell's saved
    /// choice; Chinese when there is no shell settings file (as before R6, and for the notes tests).</summary>
    public static string InitialLanguage(ShellSettings? settings)
    {
        if (ShellText.EnvChoice() is not null) return ShellText.Resolve(null);
        if (settings is null || !File.Exists(settings.SettingsPath)) return ShellText.Zh;
        return ShellText.Resolve(settings.LoadLanguageChoice());
    }

    /// <summary>S4.10 R6 (D146 A): the resolved interface language (S6.58: one of the 55 in <see cref="UiLanguages"/>). The shell sets it when the user picks a language (the shell saves the choice itself);
    /// the notes centre re-labels in place on <see cref="Changed"/>.</summary>
    public string Language
    {
        get => _language;
        set
        {
            string lang = UiLanguages.Normalize(value) ?? throw new ArgumentException("unknown language", nameof(value));   // S6.58: the 55, "en" too
            if (_language == lang) return;
            _language = lang;
            Changed?.Invoke();
        }
    }

    public bool English => ShellText.EnglishBase(_language);

    /// <summary>S4.10 R1 (D112 A): "system", "light" or "dark".</summary>
    public string Theme
    {
        get => _theme;
        set
        {
            if (!ShellSettings.ThemeChoices.Contains(value)) throw new ArgumentException("unknown theme choice", nameof(value));
            if (_theme == value) return;
            _theme = value;
            _settings?.SaveUiTheme(value);
            Changed?.Invoke();
        }
    }

    /// <summary>The theme variant the application should request for <see cref="Theme"/> (Default follows Windows).</summary>
    public ThemeVariant ThemeVariant => _theme switch
    {
        ShellSettings.ThemeLight => ThemeVariant.Light,
        ShellSettings.ThemeDark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    /// <summary>S6.64 (D4 A): "leaf" (Leaf Studio's colours) or "stem" (葉紙／苔蘚).</summary>
    public string Palette
    {
        get => _palette;
        set
        {
            if (!ShellSettings.PaletteChoices.Contains(value)) throw new ArgumentException("unknown palette", nameof(value));
            if (_palette == value) return;
            try { _settings?.SaveUiPalette(value); }          // first: what could not be saved is not shown either
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            _palette = value;
            Changed?.Invoke();
        }
    }

    /// <summary>"system", "on" or "off".</summary>
    public string Animations
    {
        get => _animations;
        set
        {
            if (!ShellSettings.AnimationChoices.Contains(value)) throw new ArgumentException("unknown animation choice", nameof(value));
            if (_animations == value) return;
            _animations = value;
            _settings?.SaveUiAnimations(value);
            Changed?.Invoke();
        }
    }

    public bool ShowLabels
    {
        get => _labels;
        set
        {
            if (_labels == value) return;
            _labels = value;
            _settings?.SaveShowLabels(value);
            Changed?.Invoke();
        }
    }

    /// <summary>S6.31 (D5 A): 字的大小 is 大 (see <see cref="LeafType"/>).</summary>
    public bool LargeText
    {
        get => _large;
        set
        {
            if (_large == value) return;
            _large = value;
            _settings?.SaveLargeText(value);
            Changed?.Invoke();
        }
    }

    /// <summary>S6.69 (K7 A): whether a part of the screen is folded away (kept in the settings; nothing else is drawn again).</summary>
    public bool IsFolded(string key) => _folded.Contains(key);

    /// <returns>S6.77 (Q3 A #9): false when it could not be kept in the settings (it is shown folded all the same).</returns>
    public bool Fold(string key, bool folded)
    {
        if (!(folded ? _folded.Add(key) : _folded.Remove(key))) return true;
        try { _settings?.SaveFolded(_folded); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Whether state changes animate: "on", or "system" while Windows' animation effects are on.</summary>
    public bool AnimationsEnabled => _animations == ShellSettings.AnimationsOn || (_animations == ShellSettings.AnimationsSystem && !_reducedMotion());

    public event Action? Changed;
}
