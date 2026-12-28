using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TestNotes.DocumentCore;

/// <summary>
/// R5-G: open-format, read-only, best-effort export of a verified test_notes document.
/// No Obsidian executable or proprietary implementation is used.
/// Markdown/Canvas do not preserve test_notes ink, geometry, audio sync or editability.
/// </summary>
public sealed record MarkdownVaultExportResult(
    string DirectoryPath, Guid DocumentId, int PageCount, int LinkCount,
    int ImageCount, int OmittedNonTextElements, string SourceSha256);

public static class MarkdownKnowledgeExport
{
    private static readonly JsonSerializerOptions JsonSettings = new() { WriteIndented = true };
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static MarkdownVaultExportResult ExportVault(
        string verifiedNotePath, string newDestinationDirectory,
        bool includeCanvas = true, string? enrichmentPath = null)
    {
        if (string.IsNullOrWhiteSpace(verifiedNotePath) ||
            string.IsNullOrWhiteSpace(newDestinationDirectory))
            throw new ArgumentException("Source and destination are required.");
        string source = Path.GetFullPath(verifiedNotePath);
        string output = Path.GetFullPath(newDestinationDirectory);
        if (!File.Exists(source)) throw new FileNotFoundException("Missing source note.", source);
        if (File.Exists(output) || Directory.Exists(output))
            throw new IOException("Destination must be a new, nonexistent folder; no overwrites.");
        if (output.StartsWith(Path.GetDirectoryName(source)! + Path.DirectorySeparatorChar +
            Path.GetFileNameWithoutExtension(source) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a separate destination folder.");
        var loaded = NoteArchive.Load(source);
        var doc = loaded.Document;
        var index = NoteEnrichmentStore.Load(enrichmentPath ?? NoteEnrichmentStore.DefaultPath(doc.Id), doc);
        NoteEnrichmentStore.Validate(index, doc);
        byte[] sourceHash = SHA256.HashData(File.ReadAllBytes(source));
        string hex = Convert.ToHexString(sourceHash).ToLowerInvariant();
        var names = doc.Pages.Select((p, i) => new
        {
            PageId = p.Id,
            File = $"P{i + 1:000}_{p.Id:N}.md",
            Display = string.IsNullOrWhiteSpace(p.Name) ? $"第 {i + 1} 頁" : p.Name.Trim()
        }).ToDictionary(x => x.PageId);
        int omitted = 0, images = 0;
        var parent = Path.GetDirectoryName(output) ?? throw new ArgumentException("Invalid destination.");
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, ".tnvault-" + Guid.NewGuid().ToString("N") + ".tmp");
        Directory.CreateDirectory(staging);
        try
        {
            string pagesDir = Path.Combine(staging, "Pages");
            string assetDir = Path.Combine(staging, "Assets");
            string originalDir = Path.Combine(staging, "Original");
            Directory.CreateDirectory(pagesDir);
            Directory.CreateDirectory(assetDir);
            Directory.CreateDirectory(originalDir);
            foreach (var page in doc.Pages)
            {
                var pageName = names[page.Id];
                var markdown = new StringBuilder();
                markdown.AppendLine("---");
                markdown.AppendLine("title: " + JsonSerializer.Serialize(pageName.Display));
                markdown.AppendLine("test_notes_document_id: " + JsonSerializer.Serialize(doc.Id.ToString("D")));
                markdown.AppendLine("test_notes_page_id: " + JsonSerializer.Serialize(page.Id.ToString("D")));
                markdown.AppendLine("test_notes_page_number: " + (doc.Pages.IndexOf(page) + 1));
                markdown.AppendLine("---");
                markdown.AppendLine();
                markdown.AppendLine("# " + CleanInline(pageName.Display));
                markdown.AppendLine();
                if (page.Tags is { Count: > 0 })
                    markdown.AppendLine("標籤：" + string.Join("、", page.Tags.Select(CleanInline)) + "\n");
                if (!string.IsNullOrWhiteSpace(page.FlowText))
                {
                    markdown.AppendLine(page.FlowText);
                    markdown.AppendLine();
                }
                foreach (var element in page.Layers.Where(l => l.IsVisible).SelectMany(l => l.Elements))
                {
                    switch (element)
                    {
                        case TextElement text:
                            markdown.AppendLine(text.Text);
                            markdown.AppendLine();
                            break;
                        case ImageElement img:
                        {
                            if (!loaded.Assets.TryGetValue(img.AssetId, out var bytes))
                                throw new InvalidDataException("Missing referenced image asset.");
                            string ext = img.MediaType == "image/jpeg" ? ".jpg" : ".png";
                            string filename = img.AssetId + ext;
                            string target = Path.Combine(assetDir, filename);
                            if (!File.Exists(target))
                            {
                                File.WriteAllBytes(target, bytes);
                                images++;
                            }
                            markdown.AppendLine("![[Assets/" + filename + "]]\n");
                            break;
                        }
                        default:
                            omitted++;
                            break;
                    }
                }
                var verified = index.TextReviews.Where(r => r.PageId == page.Id && r.HumanVerified).ToArray();
                if (verified.Length > 0)
                {
                    markdown.AppendLine("## 人工核對的來源文字\n");
                    foreach (var review in verified)
                    {
                        markdown.AppendLine("來源：" + review.SourceType + "（已人工核對）\n");
                        markdown.AppendLine(review.Text);
                        markdown.AppendLine();
                    }
                }
                var outgoing = index.Links.Where(l => l.FromPageId == page.Id).ToArray();
                if (outgoing.Length > 0)
                {
                    markdown.AppendLine("## 頁面連結\n");
                    foreach (var link in outgoing)
                    {
                        var target = names[link.ToPageId];
                        markdown.AppendLine("- [[Pages/" + Path.GetFileNameWithoutExtension(target.File) +
                            "|" + CleanWiki(link.Label) + "]]");
                    }
                    markdown.AppendLine();
                }
                File.WriteAllText(Path.Combine(pagesDir, pageName.File), markdown.ToString(), Utf8);
            }
            // A landing note makes every page discoverable by Obsidian's native links/graph.
            var landing = new StringBuilder();
            landing.AppendLine("# " + CleanInline(doc.Title) + "\n");
            landing.AppendLine("來源 DocumentId：`" + doc.Id + "`\n");
            landing.AppendLine("此 Vault 是唯讀資料交換副本；手寫、向量圖形及音訊同步無法完整轉成 Markdown。\n");
            foreach (var page in doc.Pages)
            {
                var row = names[page.Id];
                landing.AppendLine("- [[Pages/" + Path.GetFileNameWithoutExtension(row.File) + "|" + CleanWiki(row.Display) + "]]");
            }
            File.WriteAllText(Path.Combine(staging, "首頁.md"), landing.ToString(), Utf8);
            if (includeCanvas) ExportCanvas(Path.Combine(staging, "知識關係.canvas"), doc, index, names
                .ToDictionary(x => x.Key, x => x.Value.File));
            string copy = Path.Combine(originalDir, "original.tnote");
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var target = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { input.CopyTo(target); target.Flush(true); }
            string copiedHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(copy))).ToLowerInvariant();
            if (!string.Equals(copiedHash, hex, StringComparison.Ordinal))
                throw new InvalidDataException("Original note copy mismatch.");
            var report = new
            {
                Format = "test_notes Markdown Vault Export 1", DocumentId = doc.Id,
                OriginalNoteSha256 = hex, Pages = doc.Pages.Count, ExplicitLinks = index.Links.Count,
                Images = images, OmittedInkShapeOrPdfObjects = omitted,
                Limitations = new[] {
                    "This is NOT a lossless editable .tnote conversion.",
                    "Recorded audio WAV/JSON and synchronization sidecars are not packed.",
                    "Ink/shape/PDF background are not rendered into Markdown.",
                    "Only human-verified review text is exported; unchecked OCR candidates are omitted."
                }
            };
            File.WriteAllText(Path.Combine(staging, "export_report.json"),
                JsonSerializer.Serialize(report, JsonSettings), Utf8);
            // Fail closed if the source changed during export.
            if (!SHA256.HashData(File.ReadAllBytes(source)).AsSpan().SequenceEqual(sourceHash))
                throw new IOException("Source changed during export; retry from a stable saved note.");
            Directory.Move(staging, output);
            return new MarkdownVaultExportResult(output, doc.Id, doc.Pages.Count,
                index.Links.Count, images, omitted, hex);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }

    private static void ExportCanvas(string path, NoteDocument doc, NoteEnrichmentIndex index,
        Dictionary<Guid, string> names)
    {
        var nodes = doc.Pages.Select((p, i) => new
        {
            id = "n" + p.Id.ToString("N"), type = "file", x = (i % 4) * 380,
            y = (i / 4) * 290, width = 330, height = 220,
            file = "Pages/" + names[p.Id]
        }).ToArray();
        var edges = index.Links.Select(l => new
        {
            id = "e" + l.Id.ToString("N"),
            fromNode = "n" + l.FromPageId.ToString("N"),
            toNode = "n" + l.ToPageId.ToString("N")
        }).ToArray();
        File.WriteAllText(path, JsonSerializer.Serialize(new { nodes, edges }, JsonSettings), Utf8);
    }
    private static string CleanInline(string value) =>
        (value ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace('#', '＃').Trim();
    private static string CleanWiki(string value) =>
        CleanInline(value).Replace("|", "｜").Replace("[[", "〔〔").Replace("]]", "〕〕");
}

public static class SingleMarkdownExport
{
    public static void Save(string verifiedNotePath, string destinationFile)
    {
        if (!string.Equals(Path.GetExtension(destinationFile), ".md", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Only .md export is supported.");
        string output = Path.GetFullPath(destinationFile);
        if (File.Exists(output) || Directory.Exists(output)) throw new IOException("Target already exists.");
        var loaded = NoteArchive.Load(verifiedNotePath);
        var doc = loaded.Document;
        var sb = new StringBuilder();
        sb.AppendLine("# " + doc.Title.Replace('\r',' ').Replace('\n',' '));
        foreach (var page in doc.Pages.Select((x,i) => (Page:x, Index:i)))
        {
            sb.AppendLine();
            sb.AppendLine("## " + (page.Index+1) + ". " +
                (string.IsNullOrWhiteSpace(page.Page.Name) ? "頁面" : page.Page.Name.Replace('\n',' ')));
            if (!string.IsNullOrWhiteSpace(page.Page.FlowText)) sb.AppendLine(page.Page.FlowText + "\n");
            foreach (var text in page.Page.Layers.Where(l=>l.IsVisible)
                .SelectMany(l=>l.Elements).OfType<TextElement>()) sb.AppendLine(text.Text + "\n");
        }
        sb.AppendLine("\n> 注意：這是文字交換版，圖片、PDF、手寫、音訊時間軸不包含於單一 Markdown。請保留原始 .tnote。 ");
        byte[] bytes = new UTF8Encoding(false).GetBytes(sb.ToString());
        if (bytes.Length > PlainTextNoteExport.MaxTextBytes) throw new InvalidDataException("Markdown too large.");
        using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
        file.Flush(true);
    }
}
