namespace LeafStem.UI.Workbench;

/// <summary>S6.81 (V2 A): what the workbench's PDF viewer asks of the PDF engine (DspEngine, closed). Leaf Studio's window gives one
/// (WorkbenchServices.Pdf); without it a PDF is shown as its bytes, with the reason. Every call reads only; they are made off the
/// window's thread, one at a time. A problem is a <see cref="ViewerProblem"/> with a text key.</summary>
public interface IPdfSource : IDisposable
{
    /// <summary>Its pages and their sizes as shown (the page's own rotation applied), in points.</summary>
    PdfViewFacts Open(string path);

    /// <summary>One page (0-based) drawn at <paramref name="width"/> × <paramref name="height"/> pixels: BGRA, top row first.</summary>
    PdfPicture Render(string path, int page, int width, int height);

    /// <summary>The plain text of one page.</summary>
    string Text(string path, int page);

    /// <summary>The runs of text of one page with their boxes, as parts of the page shown (0..1, from its top left).</summary>
    IReadOnlyList<PdfRun> Runs(string path, int page);

    /// <summary>Its bookmarks (P4 A); none: empty.</summary>
    IReadOnlyList<PdfMark> Outline(string path);
}

public sealed record PdfViewFacts(int Pages, IReadOnlyList<PdfSize> Sizes, bool Password);

public readonly record struct PdfSize(double Width, double Height);

public sealed record PdfPicture(int Width, int Height, int Stride, byte[] Bgra);

public sealed record PdfRun(string Text, double X, double Y, double Width, double Height);

public sealed record PdfMark(int Level, string Title, int Page);
