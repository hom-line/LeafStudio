using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Dsp.Handwriting;
using P = (double X, double Y);

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S5.3a: test_glyphsense_handfont on Leaf's HandFont. Leaf ported only the neat layout used for page ink
/// (one style, no seed, no per-glyph boxes, no render or beautify); the rows for those parts retire in the map.</summary>
internal static partial class Program
{
    private static HandFont S53aHandFont(string path)
    {
        var ctor = typeof(HandFont).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, [typeof(string)])!;
        try { return (HandFont)ctor.Invoke([path]); }
        catch (TargetInvocationException e) when (e.InnerException is not null) { throw e.InnerException; }
    }

    private static bool S53aHas(HandFont font, string ch) =>
        ((IDictionary)typeof(HandFont).GetField("_glyphs", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(font)!).Contains(ch);

    private static (List<P[]> Strokes, List<string> Missing) S53aLayout(HandFont font, string text, double size, double maxWidth = 0)
    {
        object layout = S53aCallOn(font, "MakeLayout", text, size, maxWidth)!;
        var t = layout.GetType();
        return ((List<P[]>)t.GetField("Strokes")!.GetValue(layout)!, (List<string>)t.GetField("Missing")!.GetValue(layout)!);
    }

    /// <summary>T299 (test_glyphsense_handfont): only an author-owned bank, parts are not text, missing characters are
    /// reported, wrapping and new lines, and a pen sample set never replaces the main set.</summary>
    private static void T299HandFont()
    {
        // Python HandFont() had no imitated glyphs; Leaf adds them, so the imitated file points at nothing here.
        string dir = NewDir("s53a-handfont");
        string? oldImitated = Environment.GetEnvironmentVariable("LEAF_HANDFONT_IMITATED_PATH");
        Environment.SetEnvironmentVariable("LEAF_HANDFONT_IMITATED_PATH", Path.Combine(dir, "none.json"));
        HandFont.Forget();
        try
        {
            string bankPath = AuthorBank.BankPath() ?? throw new InvalidOperationException("author bank missing");
            var hf = S53aHandFont(bankPath);
            // test_only_author_owned_bank
            var data = JsonNode.Parse(File.ReadAllText(bankPath))!;
            data["license"] = "unknown";
            string unknown = Path.Combine(dir, "bank.json");
            File.WriteAllText(unknown, data.ToJsonString());
            S53aThrows<InvalidDataException>(() => S53aHandFont(unknown), "a bank that is not author-owned");
            // test_parts_and_strokes_are_not_text
            True(!S53aHas(hf, "亻"), "亻 is only a component");
            True(S53aHas(hf, "好") && S53aHas(hf, "a") && S53aHas(hf, "A"), "好, a, A are text");
            // test_missing_characters_reported_not_substituted (Leaf's layout keeps no placeholder or glyph list;
            // HandFont.Create draws nothing when a character is missing, T291)
            var (_, missing) = S53aLayout(hf, "我寫a", 40);
            Eq("寫", string.Join(",", missing), "missing character reported");
            // test_wrapping_and_newlines (Leaf's layout has no per-glyph boxes: the ink's lines and width are checked)
            var (wrapped, _) = S53aLayout(hf, "我是學生我是學生", 40, 200);
            var (one, _) = S53aLayout(hf, "我是學生我是學生", 40);
            var wrapBox = S53aInkBox(wrapped);
            True(wrapBox.X1 <= 200 + 1, "wrapped inside the width: " + wrapBox.X1);
            True(wrapBox.Y1 - wrapBox.Y0 > 1.55 * 40 * .9, "wrapped onto two lines");
            True(S53aInkBox(one).Y1 - S53aInkBox(one).Y0 < 1.55 * 40 * .9, "one line without a width");
            var (two, _) = S53aLayout(hf, "ab\ncd", 40);
            var (first, _) = S53aLayout(hf, "ab", 40);
            True(S53aInkBox(two).Y1 > S53aInkBox(first).Y1 + 40, "a new line starts below");
            // test_pen_sample_set_never_replaces_main
            JsonObject Item(string ch, string set, double[][] stroke) => new()
            {
                ["char"] = ch, ["category"] = "upper", ["variant"] = "standard", ["box"] = new JsonArray(0, 0, 1, 1),
                ["sample_set"] = set, ["strokes"] = new JsonArray(new JsonArray(stroke.Select(p => (JsonNode)new JsonArray(p[0], p[1])).ToArray())),
            };
            string Bank(params JsonObject[] items)
            {
                string p = Path.Combine(dir, "bank" + Guid.NewGuid().ToString("N") + ".json");
                File.WriteAllText(p, new JsonObject { ["license"] = "author-owned", ["items"] = new JsonArray(items) }.ToJsonString());
                return p;
            }
            var mixed = S53aHandFont(Bank(Item("A", "pen", [[0, 0], [1, 1]]), Item("A", "main", [[0, 1], [1, 0]])));
            var glyphs = (IDictionary)typeof(HandFont).GetField("_glyphs", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(mixed)!;
            object chosen = ((IDictionary)glyphs["A"]!)["standard"]!;
            Eq("main", (string)chosen.GetType().GetField("SampleSet")!.GetValue(chosen)!, "main set wins");
            True(S53aHas(S53aHandFont(Bank(Item("B", "pen", [[0, 0], [1, 1]]))), "B"), "a pen set fills characters main lacks");
        }
        finally
        {
            Environment.SetEnvironmentVariable("LEAF_HANDFONT_IMITATED_PATH", oldImitated);
            HandFont.Forget();
        }
    }
}
