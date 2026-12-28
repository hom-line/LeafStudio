using System.Text;

namespace TestNotes.DocumentCore;

/// <summary>Local-only readable TXT export of native text fields; no OCR or image/PDF conversion.</summary>
public static class PlainTextNoteExport
{
    public const int MaxTextBytes = 4 * 1024 * 1024;

    public static string Compose(NoteDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        DocumentValidator.Validate(document);
        var output = new StringBuilder();
        output.AppendLine(document.Title);
        output.AppendLine(new string('=', Math.Min(document.Title.Length, 60)));
        for (int pageIndex = 0; pageIndex < document.Pages.Count; pageIndex++)
        {
            var page = document.Pages[pageIndex];
            output.AppendLine();
            output.Append("第 ").Append(pageIndex + 1).Append(" 頁");
            if (!string.IsNullOrWhiteSpace(page.Name)) output.Append("：").Append(page.Name);
            output.AppendLine();
            if (!string.IsNullOrEmpty(page.FlowText)) output.AppendLine(page.FlowText);
            if (page.Tags is { Count: > 0 })
                output.Append("標籤：").AppendLine(string.Join("、", page.Tags));
            foreach (var item in page.Layers.Where(layer => layer.IsVisible)
                .SelectMany(layer => layer.Elements).OfType<TextElement>())
                output.AppendLine(item.Text);
        }
        var result = output.ToString();
        if (Encoding.UTF8.GetByteCount(result) > MaxTextBytes)
            throw new InvalidDataException("Text export exceeds 4 MiB limit.");
        return result;
    }

    public static void Save(NoteDocument document, string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) ||
            !string.Equals(Path.GetExtension(filePath), ".txt", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Only .txt export is supported.", nameof(filePath));
        var data = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetBytes(Compose(document));
        string target = Path.GetFullPath(filePath);
        string folder = Path.GetDirectoryName(target) ?? throw new InvalidDataException("Invalid export path.");
        Directory.CreateDirectory(folder);
        string tmp = Path.Combine(folder, ".export-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { file.Write(data); file.Flush(flushToDisk: true); }
            if (File.Exists(target)) File.Replace(tmp, target, target + ".bak");
            else File.Move(tmp, target);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
