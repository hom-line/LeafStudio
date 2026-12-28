// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text;
using System.Text.Json;
using LeafStem.Core.Security;

namespace LeafStem.Engine.CodeIntel;

public sealed class EditorPreferencesModel
{
    public bool AutoDetectLanguageEnabled { get; set; } = true;
    public bool CleanFormatOnPaste { get; set; } = true;
    public bool AutoFullFormatOnPaste { get; set; }
    public bool PrivacySecretShieldEnabled { get; set; } = true;
    public List<string> CustomPrivacyMaskTerms { get; set; } = new();

    /// <summary>
    /// v4.22: Global master switch for mouse-selection auto quick-popup toolbar across all Leaf Stem panes.
    /// </summary>
    public bool EnableSelectionAutoPopup { get; set; } = true;

    /// <summary>
    /// v4.22: When true, Ctrl+W performs PyCharm-style semantic Expand Selection (and Ctrl+F4 closes tab).
    /// When false, Ctrl+W reverts to closing the active tab.
    /// </summary>
    public bool UsePyCharmCtrlWExpandSelection { get; set; } = true;

    /// <summary>
    /// v4.22: Pins up to 4 enclosing scope headers (class / def / method) at the top of the code editor while scrolling.
    /// </summary>
    public bool EnableStickyScroll { get; set; } = true;

    /// <summary>
    /// v5.3.3: When true, pressing number keys 1-9 on LeafGuidanceCard immediately submits the selected option.
    /// Default is false (selects the option first; press Enter or double-tap the same number to confirm safely).
    /// </summary>
    public bool GuidanceNumberKeyDirectSubmit { get; set; }

    /// <summary>
    /// v5.4.0-B: Enables the offline local LSP client bridge (hover / completion / definition / references / diagnostics).
    /// Only locally installed language servers are ever launched; nothing is downloaded.
    /// </summary>
    public bool EnableLocalLspBridge { get; set; } = true;
}

/// <summary>
/// Persists Leaf Stem editor preferences (Auto-Detect default, Paste Full Format toggle,
/// AI Privacy Secret Shield, Selection Quick-Popup master switch, Ctrl+W Smart Selection, and Sticky Scroll)
/// to <c>(stem)\editor-preferences.json</c> and broadcasts live changes via <see cref="PreferencesChanged"/>.
/// </summary>
public sealed class EditorPreferencesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    /// <summary>The program's one store; null until the program sets it (S6.60, F4 A: no default folder).</summary>
    public static EditorPreferencesStore? Shared { get; set; }

    /// <summary>
    /// Global broadcast event fired whenever the shared preferences instance saves or updates settings.
    /// </summary>
    public static event EventHandler<EditorPreferencesModel>? GlobalPreferencesChanged;

    /// <summary>
    /// Instance-level event fired whenever this store saves or updates settings.
    /// </summary>
    public event EventHandler<EditorPreferencesModel>? PreferencesChanged;

    private readonly string _filePath;

    public EditorPreferencesStore(string explicitFilePath)
    {
        _filePath = StemFiles.Given(explicitFilePath, nameof(explicitFilePath));
        Current = Load();
    }

    public string FilePath => _filePath;
    public EditorPreferencesModel Current { get; private set; }

    public EditorPreferencesModel Load()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (File.Exists(_filePath))
                {
                    string json = File.ReadAllText(_filePath, Encoding.UTF8);
                    var parsed = JsonSerializer.Deserialize<EditorPreferencesModel>(json, JsonOptions);
                    if (parsed is not null)
                    {
                        Current = parsed;
                        return parsed;
                    }
                }
                break;
            }
            catch (IOException)
            {
                Thread.Sleep(20 * (attempt + 1));
            }
            catch
            {
                // Fall back to safe defaults on malformed JSON.
                break;
            }
        }

        Current = new EditorPreferencesModel();
        return Current;
    }

    public void Update(Action<EditorPreferencesModel> mutator, bool save = true)
    {
        ArgumentNullException.ThrowIfNull(mutator);
        mutator(Current);
        if (save)
        {
            Save();
        }
        else
        {
            NotifyChanged();
        }
    }

    public void NotifyChanged()
    {
        PreferencesChanged?.Invoke(this, Current);
        if (ReferenceEquals(this, Shared))
        {
            GlobalPreferencesChanged?.Invoke(this, Current);
        }
    }

    public void Save()
    {
        string json = JsonSerializer.Serialize(Current, JsonOptions);
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                StemFiles.Write(Path.GetDirectoryName(_filePath)!, _filePath, json);
                break;
            }
            catch (IOException)
            {
                Thread.Sleep(20 * (attempt + 1));          // another window is writing it
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(20 * (attempt + 1));
            }
        }

        NotifyChanged();
    }
}
