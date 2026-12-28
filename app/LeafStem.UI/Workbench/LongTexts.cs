using System.Text.RegularExpressions;
using LeafStem.UI.Controls;

namespace LeafStem.UI.Workbench;

/// <summary>S6.63: texts and comments that go over more than one line: the spaces at the start of their lines belong to them, so 自動縮排 leaves them.
/// Not from the colours: they do not know each language's own long texts.</summary>
internal static class LongTexts
{
    private const string Any = @"\\(?:\r\n|.)";          // a \ before the line end goes on in the next line
    private const string Block = @"/\*.*?(?:\*/|\z)", Remarks = @"//[^\r\n]*|" + Block;
    private const string Short = @"""(?>(?:" + Any + @"|[^""\\\r\n])*)""", Single = @"'(?>(?:" + Any + @"|[^'\\\r\n])*)'", Letter = @"'(?:\\[^'\r\n]+|[^'\\\r\n])'";
    private const string Triple = @"(?<q>""{3,}).*?(?:\k<q>|\z)";

    /// <summary>The parts that go over a line end, in order. Null: it takes too long to tell.</summary>
    public static List<(int Start, int End)>? In(string text, SyntaxLanguage language)
    {
        // the first that begins counts, so a sign in a text does not begin a comment
        string all = language switch
        {
            SyntaxLanguage.CSharp => Remarks + "|" + Triple + @"|(?:@\$?|\$@)""(?>(?:[^""]|"""")*)""|" + Short + "|" + Letter,
            SyntaxLanguage.Java or SyntaxLanguage.Kotlin => Remarks + "|" + Triple + "|" + Short + "|" + Letter,
            SyntaxLanguage.Rust => Remarks + @"|\b[bc]?r(?<h>\#*)"".*?(?:""\k<h>|\z)|""(?>(?:\\.|[^""\\])*)""|" + Letter,
            SyntaxLanguage.Cpp => Remarks + @"|\b(?:u8|[uUL])?R""(?<d>[^()\\\s]{0,16})\(.*?(?:\)\k<d>""|\z)|" + Short + "|" + Letter,
            SyntaxLanguage.Go => Remarks + @"|`[^`]*(?:`|\z)|" + Short + "|" + Letter,
            SyntaxLanguage.JavaScript or SyntaxLanguage.TypeScript => Remarks + @"|`(?>(?:\\.|[^`\\])*)`|" + Short + "|" + Single,
            SyntaxLanguage.Css => Block + "|" + Short + "|" + Single,
            _ => Remarks + "|" + Short,
        };
        var parts = new List<(int, int)>();
        long begun = Environment.TickCount64;
        try
        {
            for (var m = Regex.Match(text, all, RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(0.5)); m.Success; m = m.NextMatch())
            {
                if (m.ValueSpan.IndexOfAny('\r', '\n') >= 0) parts.Add((m.Index, m.Index + m.Length));
                if (Environment.TickCount64 - begun > 800) return null;
            }
        }
        catch (RegexMatchTimeoutException) { return null; }
        return parts;
    }
}
