using DuplexScanPDF.Notes.Links;
using DuplexScanPDF.Notes.Pdf;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Edit;

public sealed record NewNoteResult(bool Ok, string Message, string? Path, Guid DocumentId)
{
    /// <summary>S4.10 R6: <see cref="Message"/> with its text key, for the English interface.</summary>
    public NoteMessage? Text { get; init; }
}

/// <summary>N3: "建立新筆記「…」" from a <c>[[link]]</c> to a title no note has yet. A one-page empty note in the
/// current SchemaVersion 1 format, named after the title with " (2)"… when taken (NC-D9); never overwrites
/// (NoteArchive.Save moves a new file into place without replacing), read back after writing.</summary>
public static class NewNote
{
    /// <param name="flowText">S6.83l (K11, K12 A): the first page's text, for a new note that was typed before it was
    /// saved; null for an empty note as before.</param>
    public static NewNoteResult Create(string folder, string title, string? flowText = null)
    {
        if (!WikiLinks.IsLinkableTitle(title)) return new(false, "這個標題不能當作連結（不能有 [ ] | 或換行）。", null, default) { Text = NoteMessage.Of("core.new.bad_title", "這個標題不能當作連結（不能有 [ ] | 或換行）。") };
        if (string.IsNullOrWhiteSpace(folder) || !System.IO.Path.IsPathFullyQualified(folder))
            return new(false, "沒有可以存放新筆記的資料夾。", null, default) { Text = NoteMessage.Of("core.new.no_folder", "沒有可以存放新筆記的資料夾。") };
        var doc = new NoteDocument
        {
            Title = WikiLinks.NormalizeTitle(title),
            ModifiedUtc = DateTimeOffset.UtcNow,
            Pages = [new NotePage { Name = "", Layers = [new NoteLayer()] }],
        };
        if (!string.IsNullOrEmpty(flowText)) FlowTextService.Set(doc, doc.Pages[0].Id, flowText);
        for (int attempt = 0; ; attempt++)
        {
            string target;
            try
            {
                Directory.CreateDirectory(folder);
                target = PdfImportPreflight.NewNotePath(folder, doc.Title + ".tnote");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return new(false, "無法在筆記資料夾建立新檔案。", null, default) { Text = NoteMessage.Of("core.new.cannot_create", "無法在筆記資料夾建立新檔案。") }; }
            try { NoteArchive.Save(doc, target); }
            catch (IOException) when (File.Exists(target) && attempt < 3) { continue; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { return new(false, "新筆記沒有存成功，沒有留下檔案。", null, default) { Text = NoteMessage.Of("core.new.not_saved", "新筆記沒有存成功，沒有留下檔案。") }; }
            try
            {
                if (NoteArchive.Load(target).Document.Id != doc.Id)
                    return new(false, "新筆記存好後讀回不一致：" + System.IO.Path.GetFileName(target), target, doc.Id) { Text = NoteMessage.Of("core.new.verify_mismatch", "新筆記存好後讀回不一致：" + System.IO.Path.GetFileName(target), System.IO.Path.GetFileName(target)) };
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            { return new(false, "新筆記存好後讀不回來：" + System.IO.Path.GetFileName(target), target, doc.Id) { Text = NoteMessage.Of("core.new.verify_unreadable", "新筆記存好後讀不回來：" + System.IO.Path.GetFileName(target), System.IO.Path.GetFileName(target)) }; }
            return new(true, $"已建立新筆記「{System.IO.Path.GetFileName(target)}」。", target, doc.Id) { Text = NoteMessage.Of("core.new.created", $"已建立新筆記「{System.IO.Path.GetFileName(target)}」。", System.IO.Path.GetFileName(target)) };
        }
    }
}
