using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Search;

namespace Leaf.Workspace;

/// <summary>S6.33 (F1, F4 A): which files 搜尋全部 looks into, and the words of text and Office files (with the limits of the
/// import, S6.16 and S6.17). PDF text comes from the engine, not from here. Nothing is written.</summary>
public static class ContentText
{
    public const long MaxPdfBytes = 200L << 20;
    public const int MaxPages = 2000, MaxChars = 2_000_000;

    private static readonly string[] Texts = [".txt", ".md", ".markdown", ".csv", ".json", ".srt", ".vtt"], Office = [".docx", ".xlsx", ".pptx"];

    private static string Kind(string name) => Path.GetExtension(name).ToLowerInvariant();

    public static bool IsPdf(string name) => Kind(name) == ".pdf";

    /// <summary>S6.38 (U3 A, after agy's review): a PDF Leaf Chat sent is checked only at its first and last bytes, so the PDF engine never
    /// reads it, not for Leaf Chat and not for 搜尋全部; the person opens it in another program, after a question.</summary>
    public static bool EngineMayRead(ContentItem item) => !(item.FromChat && IsPdf(item.Name));

    /// <summary>The largest file of this kind that is read; 0: only its name is searched.</summary>
    public static long MaxBytes(string name) =>
        IsPdf(name) ? MaxPdfBytes : Texts.Contains(Kind(name)) ? FileImport.MaxTextBytes : Office.Contains(Kind(name)) ? OfficeImport.MaxFileBytes : 0;

    /// <summary>The words in <paramref name="bytes"/>. <paramref name="more"/> is asked between the sheets of a workbook.</summary>
    public static Result<(string Text, bool Whole)> Read(string name, byte[] bytes, Func<bool> more)
    {
        switch (Kind(name))
        {
            case ".docx": return Words(OfficeImport.Docx(bytes));
            case ".pptx": return Words(OfficeImport.Pptx(bytes));
            case ".xlsx":
                var sheets = OfficeImport.XlsxSheets(bytes);
                if (!sheets.Ok) return Result<(string, bool)>.Fail(sheets.Failure!);
                var all = new List<string>();
                bool whole = true;
                Failure? failed = null;
                for (int i = 0; i < sheets.Value.Count; i++)
                {
                    if (!more() || all.Sum(t => (long)t.Length) > MaxChars)
                    {
                        whole = false;
                        break;
                    }
                    all.Add(sheets.Value[i]);
                    var sheet = Words(OfficeImport.Xlsx(bytes, i));
                    // one sheet that cannot be read leaves the others
                    if (sheet.Ok) all.Add(sheet.Value.Text);
                    else (whole, failed) = (false, sheet.Failure);
                }
                return failed is not null && all.Count == sheets.Value.Count ? Result<(string, bool)>.Fail(failed) : Cut(string.Join("\n", all), whole);
            default:
                var text = FileImport.Decode(bytes);
                return text.Ok ? Cut(text.Value, true) : Result<(string, bool)>.Fail(text.Failure!);
        }
    }

    private static Result<(string Text, bool Whole)> Words(Result<OfficeResult> read) =>
        read.Ok ? Cut(string.Join("\n", read.Value.Blocks.Select(SearchText.BlockText)), true) : Result<(string, bool)>.Fail(read.Failure!);

    private static Result<(string Text, bool Whole)> Cut(string text, bool whole) =>
        Result<(string, bool)>.Success(text.Length > MaxChars ? (text[..MaxChars], false) : (text, whole));
}
