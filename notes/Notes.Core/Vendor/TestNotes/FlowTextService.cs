namespace TestNotes.DocumentCore;

/// <summary>R5-J page-owned continuous text. Independent of fixed-position TextElement objects.</summary>
public static class FlowTextService
{
    public const int MaxCharsPerPage = 150_000;
    public static void Validate(string? value)
    {
        if (value is null) return; // Backward compatibility for all existing .tnote files.
        if (value.Length > MaxCharsPerPage || value.Any(c => c == '\0' ||
            (char.IsControl(c) && c is not ('\r' or '\n' or '\t'))))
            throw new InvalidDataException("Invalid continuous page text.");
    }

    public static bool Set(NoteDocument document, Guid pageId, string text)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(text);
        Validate(text);
        var page = document.Pages.Single(p => p.Id == pageId);
        string? normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (normalized.Length == 0) normalized = null;
        if (string.Equals(page.FlowText, normalized, StringComparison.Ordinal)) return false;
        page.FlowText = normalized;
        DocumentValidator.Validate(document);
        return true;
    }

    public static IReadOnlyList<string> Paragraphs(string? text)
    {
        Validate(text);
        return (text ?? "").Replace("\r\n", "\n").Split('\n');
    }
}
