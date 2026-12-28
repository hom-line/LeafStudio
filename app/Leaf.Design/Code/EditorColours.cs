using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using LeafStem.UI.Controls;

// S6.83k (K1 A): moved here from LeafStem.UI/Workbench/EditorColours.cs, so the notes centre and project notes colour code
// the same way; the namespace stays.
namespace LeafStem.UI.Workbench;

/// <summary>S6.61: the colour of each kind of word, in light and dark. From Leaf Stem; changed where the contrast on the card was
/// under 4.5 (test T602 checks all).</summary>
public static class EditorColours
{
    private static readonly IReadOnlyDictionary<SyntaxTokenKind, (string Light, string Dark)> Table = new Dictionary<SyntaxTokenKind, (string, string)>
    {
        [SyntaxTokenKind.ControlKeyword] = ("#AF00DB", "#D19ACC"), [SyntaxTokenKind.Keyword] = ("#0000FF", "#6FAFE3"),
        [SyntaxTokenKind.TypeName] = ("#1F6F87", "#4EC9B0"), [SyntaxTokenKind.FunctionName] = ("#795E26", "#DCDCAA"),
        [SyntaxTokenKind.BuiltinFunction] = ("#795E26", "#DCDCAA"), [SyntaxTokenKind.Decorator] = ("#800080", "#D19ACC"),
        [SyntaxTokenKind.Preprocessor] = ("#800080", "#D19ACC"), [SyntaxTokenKind.InterpolationDelimiter] = ("#0000FF", "#6FAFE3"),
        [SyntaxTokenKind.String] = ("#A31515", "#CE9178"), [SyntaxTokenKind.MatlabString] = ("#9415E0", "#D19ACC"),
        [SyntaxTokenKind.Comment] = ("#007A00", "#7CB668"), [SyntaxTokenKind.SectionHeader] = ("#1B701B", "#7CB668"),
        [SyntaxTokenKind.Number] = ("#087A50", "#B5CEA8"), [SyntaxTokenKind.PropertyKey] = ("#0451A5", "#9CDCFE"),
        [SyntaxTokenKind.TagName] = ("#800000", "#6FAFE3"), [SyntaxTokenKind.AttributeName] = ("#0451A5", "#9CDCFE"),
        [SyntaxTokenKind.Variable] = ("#001080", "#9CDCFE"), [SyntaxTokenKind.Heading] = ("#42690D", "#86EFAC"),
        [SyntaxTokenKind.Bold] = ("#92400E", "#FDE68A"), [SyntaxTokenKind.InlineCode] = ("#0369A1", "#7DD3FC"),
    };

    private static readonly Dictionary<SyntaxTokenKind, IBrush> Light = Table.ToDictionary(p => p.Key, p => Brush(p.Value.Light)), Dark = Table.ToDictionary(p => p.Key, p => Brush(p.Value.Dark));

    private static IBrush Brush(string colour) => new ImmutableSolidColorBrush(Color.Parse(colour));

    public static IReadOnlyDictionary<SyntaxTokenKind, IBrush> For(ThemeVariant theme) => theme == ThemeVariant.Dark ? s_dark : s_light;

    // ------------------------------------------------------------ S6.83k K7 A: 程式碼顏色 (the workbench and notes alike)
    /// <summary>The 8 groups 設定 → 外觀 → 程式碼顏色 shows; a group's colour is used for each of its kinds.</summary>
    public static readonly (string Key, SyntaxTokenKind[] Kinds)[] Groups =
    [
        ("keyword", [SyntaxTokenKind.Keyword, SyntaxTokenKind.InterpolationDelimiter]),
        ("control", [SyntaxTokenKind.ControlKeyword]),
        ("type", [SyntaxTokenKind.TypeName, SyntaxTokenKind.TagName]),
        ("function", [SyntaxTokenKind.FunctionName, SyntaxTokenKind.BuiltinFunction, SyntaxTokenKind.Decorator, SyntaxTokenKind.Preprocessor]),
        ("string", [SyntaxTokenKind.String, SyntaxTokenKind.MatlabString]),
        ("comment", [SyntaxTokenKind.Comment, SyntaxTokenKind.SectionHeader]),
        ("number", [SyntaxTokenKind.Number]),
        ("other", [SyntaxTokenKind.PropertyKey, SyntaxTokenKind.AttributeName, SyntaxTokenKind.Variable, SyntaxTokenKind.Heading, SyntaxTokenKind.Bold, SyntaxTokenKind.InlineCode]),
    ];

    private static IReadOnlyDictionary<SyntaxTokenKind, IBrush> s_light = Light, s_dark = Dark;
    private static IReadOnlyDictionary<string, string> s_custom = new Dictionary<string, string>();

    /// <summary>Raised after <see cref="Apply"/> changed a colour: open code boxes draw again.</summary>
    public static event Action? Changed;

    /// <summary>The chosen colours, "light.keyword" / "dark.string" → #RRGGBB.</summary>
    public static IReadOnlyDictionary<string, string> Custom => s_custom;

    /// <summary>The colours offered for a group: the built-in ones of this theme (all readable on the card, T602), 12 at most.</summary>
    public static IReadOnlyList<string> Offered(bool dark) => Table.Values.Select(v => dark ? v.Dark : v.Light).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();

    /// <summary>The built-in colour of a group (its first kind), #RRGGBB.</summary>
    public static string Default(string group, bool dark)
    {
        var kind = Groups.First(g => g.Key == group).Kinds[0];
        return dark ? Table[kind].Dark : Table[kind].Light;
    }

    /// <summary>The colour shown for a group now, #RRGGBB.</summary>
    public static string Current(string group, bool dark) =>
        s_custom.TryGetValue((dark ? "dark." : "light.") + group, out var c) ? c : Default(group, dark);

    /// <summary>Uses <paramref name="custom"/> ("light.keyword" → #RRGGBB; what is missing or wrong is the built-in colour).</summary>
    public static void Apply(IReadOnlyDictionary<string, string>? custom)
    {
        var next = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in custom ?? new Dictionary<string, string>())
            if (Color.TryParse(value, out _) && Groups.Any(g => key == "light." + g.Key || key == "dark." + g.Key)) next[key] = value;
        if (next.Count == s_custom.Count && next.All(p => s_custom.TryGetValue(p.Key, out var v) && v == p.Value)) return;
        s_custom = next;
        s_light = Build(false);
        s_dark = Build(true);
        Changed?.Invoke();
    }

    private static Dictionary<SyntaxTokenKind, IBrush> Build(bool dark)
    {
        var map = (dark ? Dark : Light).ToDictionary(p => p.Key, p => p.Value);
        foreach (var (key, kinds) in Groups)
            if (s_custom.TryGetValue((dark ? "dark." : "light.") + key, out var c))
                foreach (var kind in kinds) map[kind] = Brush(c);
        return map;
    }
}

/// <summary>Colours the lines on the screen, and only those.</summary>
public sealed class SpanColourizer(Func<SyntaxSpans> spans, Func<ThemeVariant> theme) : DocumentColorizingTransformer
{
    /// <summary>A longer line stays plain: it would be cut into too many pieces.</summary>
    public const int LineLimit = 20_000;

    protected override void ColorizeLine(DocumentLine line)
    {
        if (line.Length is 0 or > LineLimit) return;
        var brushes = EditorColours.For(theme());
        foreach (var (start, end, kind) in spans().In(line.Offset, line.EndOffset))
            if (brushes.TryGetValue(kind, out var brush)) ChangeLinePart(start, end, part => part.TextRunProperties.SetForegroundBrush(brush));
    }
}

