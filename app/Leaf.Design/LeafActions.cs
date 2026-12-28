using Avalonia.Input;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S6.63: something the person can do, as 指令 (Ctrl+Shift+P), Ctrl+K and 快捷鍵 (F1) list it. The keys in <see cref="Keys"/> are the ones that
/// are really used: the pages look the pressed key up here.</summary>
public sealed record LeafAction(string Id, string Place, string Group, string Title)
{
    /// <summary>Works on every page.</summary>
    public const string Everywhere = "";

    /// <summary>As written on the keys: "Ctrl+Shift+[", "F3".</summary>
    public IReadOnlyList<string> Keys { get; init; } = [];
    /// <summary>Null: only a key of the page, which is listed but cannot be chosen.</summary>
    public Action? Run { get; init; }
    /// <summary>Could it do something now? What could not is not offered.</summary>
    public Func<bool>? Can { get; init; }
    /// <summary>Is the key meant for this now? (For example only while the cursor is in the text.)</summary>
    public Func<bool>? When { get; init; }
    /// <summary>The control itself takes the key; here it is only listed.</summary>
    public bool Own { get; init; }
    public bool IsOffered => Run is not null && Can?.Invoke() != false;
    public string KeysText => string.Join(" / ", Keys);

    private IReadOnlyList<(Key Key, KeyModifiers With)>? _parsed;
    public IReadOnlyList<(Key Key, KeyModifiers With)> Parsed => _parsed ??= [.. Keys.SelectMany(LeafActions.Parse)];
}

/// <summary>S6.63: all actions of the program. Used on the interface thread.</summary>
public sealed class LeafActions
{
    private static readonly Dictionary<string, Key[]> Signs = new(StringComparer.Ordinal)
    {
        ["["] = [Key.OemOpenBrackets], ["]"] = [Key.OemCloseBrackets], ["\\"] = [Key.OemPipe, Key.OemBackslash], ["/"] = [Key.OemQuestion],
        ["←"] = [Key.Left], ["→"] = [Key.Right], ["↑"] = [Key.Up], ["↓"] = [Key.Down], ["Enter"] = [Key.Enter], ["Esc"] = [Key.Escape], ["Del"] = [Key.Delete],
        ["Backspace"] = [Key.Back], ["Tab"] = [Key.Tab], ["-"] = [Key.OemMinus, Key.Subtract],
    };

    private IReadOnlyList<LeafAction> _all = [];
    public IReadOnlyList<LeafAction> All => _all;

    /// <summary>Takes the place of all there were (another language).</summary>
    public void Fill(IEnumerable<LeafAction> actions)
    {
        var all = actions.ToList();
        if (all.GroupBy(a => a.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new ArgumentException("twice: " + twice.Key, nameof(actions));
        _all = all;
    }

    /// <summary>"Ctrl+Shift+[" as the key and what is held with it (two for a sign that is on two keys).</summary>
    public static IEnumerable<(Key Key, KeyModifiers With)> Parse(string keys)
    {
        var parts = keys.Split('+');
        var with = KeyModifiers.None;
        foreach (string part in parts[..^1]) with |= part switch { "Ctrl" => KeyModifiers.Control, "Shift" => KeyModifiers.Shift, "Alt" => KeyModifiers.Alt, _ => throw new ArgumentException(keys, nameof(keys)) };
        string last = parts[^1];
        if (Signs.TryGetValue(last, out var signs)) return signs.Select(k => (k, with));
        return [(Enum.Parse<Key>(last.Length == 1 && char.IsAsciiDigit(last[0]) ? "D" + last : last), with)];
    }

    /// <summary>The action this key is for, or null. While an input method is choosing words the keys are not these (Key.ImeProcessed), and AltGr is
    /// Ctrl and Alt together, which no action uses.</summary>
    public static LeafAction? Pressed(IEnumerable<LeafAction> among, KeyEventArgs e) => e.Key is Key.None or Key.ImeProcessed ? null
        : among.FirstOrDefault(a => !a.Own && a.Parsed.Any(k => k.Key == e.Key && k.With == e.KeyModifiers) && a.When?.Invoke() != false);

    /// <summary>What can be done now and has all these words in its name or group; names that begin with them first, then the page that is shown.</summary>
    public IReadOnlyList<LeafAction> Find(IReadOnlyList<string> words, string page) => [.. _all.Where(a => a.IsOffered && words.All(w =>
            a.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase) || a.Group.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
        .OrderBy(a => words.Count > 0 && a.Title.StartsWith(words[0], StringComparison.CurrentCultureIgnoreCase) ? 0 : words.All(w => a.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase)) ? 1 : 2)
        .ThenBy(a => a.Place == page ? 0 : 1)];

    public bool Run(string id)
    {
        if (_all.FirstOrDefault(a => a.Id == id) is not { IsOffered: true } action) return false;
        action.Run!();
        return true;
    }
}
