extern alias leafcore;

using System.Globalization;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.16 (U1-U9 A, ADR-0035): 插入檔案… in the note editor. A file of the folder open in 檔案 (TXT, Markdown,
/// CSV, SVG, a picture) is read off the UI thread and shown as what it would become; 插入 makes it an artifact and puts
/// its blocks after the chosen block, as one step 復原 takes back. Nothing is saved until 儲存.</summary>
public sealed partial class ProjectsViewModel
{
    /// <summary>插入檔案…: the block index after which the blocks go, while choosing the file.</summary>
    public int? ImportingAt { get; private set; }
    /// <summary>The file chosen, read and turned into blocks (shown before 插入).</summary>
    public ImportPreview? ImportShown { get; private set; }

    /// <summary>The files of the folder open in 檔案 that 插入檔案… can put in.</summary>
    public IReadOnlyList<FileEntry> ImportFiles =>
        Listing?.Entries.Where(e => !e.IsFolder && NoteEditing.ImportExtensions.Contains(Path.GetExtension(e.Name).ToLowerInvariant())).ToList() ?? [];

    public Task StartImport(int index)
    {
        if (!NoteEditable) return Task.CompletedTask;
        if (Listing is null) return Say("projects.need.import_folder");
        ImportingAt = index;
        ImportShown = null;
        Notify();
        return Task.CompletedTask;
    }

    /// <summary>Reads <paramref name="file"/> and shows what it would become (U9 A); for an Excel file, sheet
    /// <paramref name="sheet"/> (S6.17 O4, O8 A).</summary>
    public async Task PreviewImport(FileEntry? file, int sheet = 0)
    {
        if (_service is not { } s || ImportingAt is null || Root is not { } root || Project is not { } p || file is null) return;
        ImportShown = null;
        Notify();
        var shown = await Call(() => s.Notes.PrepareImport(p.Id, root.Id, file, default, sheet));
        if (ImportingAt is null) return;
        ImportShown = shown;
        Notify();
    }

    /// <summary>What the file shown would become, and what to look out for, in words.</summary>
    public string ImportSummary
    {
        get
        {
            if (ImportShown is not { } x) return "";
            if (x.Kind == ImportKind.Svg) return _t("projects.import.svg");
            if (x.Kind == ImportKind.Image) return _t("projects.import.image");
            // S6.19: what the audio file is: its format, length and size
            var picked = x.File;
            if (x.Kind == ImportKind.Audio && x.Audio is { } a)
                return string.Format(CultureInfo.InvariantCulture, _t("projects.import.audio"), a.Format.ToUpperInvariant(),
                           leafcore::Leaf.Tools.AudioText.Clock(a.DurationMs), FileSize(picked.Length))
                       + (a.Estimated ? "\n" + _t("projects.import.audio_estimated") : "")
                       + (PlayableAudio.Contains(a.Format) ? "" : "\n" + _t("projects.import.audio_system"));
            if (x.Blocks.Count == 0) return _t(x.Kind == ImportKind.Excel ? "projects.import.empty_sheet" : "projects.import.empty");
            var parts = new List<string>();
            void Part(int n, string key)
            {
                if (n > 0) parts.Add(string.Format(CultureInfo.InvariantCulture, _t(key), n));
            }
            Part(x.Stats.Headings, "projects.import.headings");
            Part(x.Stats.Paragraphs, "projects.import.paragraphs");
            Part(x.Stats.Lists, "projects.import.lists");
            Part(x.Stats.Quotes, "projects.import.quotes");
            Part(x.Stats.Code, "projects.import.code");
            Part(x.Stats.Tables, "projects.import.tables");
            Part(x.Images?.Count ?? 0, "projects.import.images");
            string text = string.Format(CultureInfo.InvariantCulture, _t("projects.import.will"), string.Join("、", parts));
            foreach (var note in x.Notes)
            {
                string key = "projects.import.note." + note.Code;
                string line = _t(key);
                text += "\n" + (line == key ? note.Code : string.Format(CultureInfo.InvariantCulture, line, note.Count));
            }
            return text;
        }
    }

    /// <summary>插入: the file becomes an artifact and its blocks go in after the chosen block (one 復原 step).</summary>
    public async Task ConfirmImport(string? alt)
    {
        if (_service is not { } s || ImportShown is not { } x || ImportingAt is not { } at || OpenNote is not { } note || !NoteEditable) return;
        if (x.Kind is not (ImportKind.Svg or ImportKind.Image or ImportKind.Audio) && x.Blocks.Count == 0) { await Say("projects.import.empty"); return; }
        var blocks = await Call(() => s.Notes.CommitImport(x, alt));
        if (blocks is null) { Notify(); return; }
        if (OpenNote?.Id != note.Id) return;
        var rows = blocks.Select(EditBlock.From).ToList();
        ImportingAt = null;
        ImportShown = null;
        Structural(() => NoteBlocks.InsertRange(Math.Clamp(at + 1, 0, NoteBlocks.Count), rows));
        SetMessage(string.Format(CultureInfo.InvariantCulture, _t("projects.done.imported"), rows.Count));
        await LoadPictures(rows);
        await RefreshNoteList();
        Notify();
    }

    public void CancelImport()
    {
        ImportingAt = null;
        ImportShown = null;
        Notify();
    }

    /// <summary>打開 SVG (U7 A): the block's artifact in the system's program (there is no preview on the page yet).</summary>
    public Task OpenBlockArtifact(int index) => Working(async () =>
    {
        if (index >= 0 && index < NoteBlocks.Count && NoteBlocks[index].Original is { } b && ArtifactOf(b) is { } id) await OpenOrView(id);
    });

    /// <summary>S6.83h (H11 A): a link block's file opens in Leaf (as a double click in 檔案 does).</summary>
    public Task OpenBlockSource(int index) => Working(async () =>
    {
        if (index < 0 || index >= NoteBlocks.Count || NoteBlocks[index].SourcePath is not { } path) return;
        if (await Task.Run(() => Explorer.ExplorerLister.ItemAt(path)) is { } item && Files is { } files) await files.Open(item);
        else Launch(path);
    });

    private static string FileSize(long bytes) => bytes >= 1 << 20
        ? (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB"
        : Math.Max(1, (bytes + 1023) / 1024).ToString(CultureInfo.InvariantCulture) + " KB";

    private void ClearImportState()
    {
        ImportingAt = null;
        ImportShown = null;
    }
}
