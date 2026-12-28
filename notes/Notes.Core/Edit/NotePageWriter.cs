using System.Text.Json;
using DuplexScanPDF.Notes.Index;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Edit;

/// <summary>What the editor saves: the note's whole page list after the edit, and the text–audio anchors (test_notes'
/// page delete drops the anchors of a deleted page), and (S4.6b2) the bytes of pictures added in the editor, by asset
/// id. Pages, elements and bytes are not changed after they are handed over.</summary>
/// <summary>The editor's pages and anchors. <paramref name="RecordedAnchors"/> (S4.6d1): the anchors the editor
/// added from its own recordings, the only new anchors the writer accepts.</summary>
public sealed record NotePagesEdit(IReadOnlyList<NotePage> Pages, IReadOnlyList<TextAudioAnchor>? Anchors,
    IReadOnlyDictionary<string, byte[]>? NewAssets = null, IReadOnlyList<TextAudioAnchor>? RecordedAnchors = null);

/// <summary>S4.6b (D209 A; was S4.6a's NoteInkWriter, D204 A): the only place the notes centre saves edits made in
/// the handwriting editor. The same protection as <see cref="NoteTextWriter"/>: the file must still be what the index
/// saw (SHA-256) and not open elsewhere; a restore point holds a copy before writing; the file is saved with
/// test_notes' own NoteArchive.Save (temp file, verify, File.Replace with .bak) and read back in full.
///
/// What may change: on a page, its ink, text boxes and pictures (moved, resized, rotated, grouped, pasted, deleted;
/// S4.6b2: calibrated shapes, new text boxes, new pictures), its name, its paper and (S4.6b2, D215 A) its flowing
/// text; pages may be added, duplicated, deleted and reordered; the anchors of a deleted page go,
/// as test_notes' NotePageOperations.Delete does (S4.6d1: and those of a deleted text box, as DeleteText does;
/// anchors the editor added from its own recordings follow, in order, after the old ones); assets no page uses any more are dropped (test_notes ActiveAssets).
/// What must stay exactly as it was: everything else in the document (title, notebook data, …), on every page that
/// was there before its size, tags, PDF background and layer settings, every remaining anchor, and the bytes of
/// every asset kept. A new asset (S4.6b2, D211 A) must be a picture an element uses, PNG or JPEG by its signature,
/// at most 16 MiB, named by the lowercase SHA-256 of its bytes. Anything else is refused
/// (EDIT_TOUCHED_STRUCTURE / EDIT_ANCHORS / EDIT_NEW_ASSET / VERIFY_*). Changed elsewhere since the editor read it:
/// the edit is kept as a conflict copy, the file is not touched.</summary>
public static class NotePageWriter
{
    private static readonly JsonSerializerOptions Json = new();

    public static NoteWriteResult Save(RestorePointStore store, NoteIndexEntry entry, NoteTextSnapshot snapshot, NotePagesEdit? edit)
    {
        if (edit is null) return new NoteWriteResult(null, [], []);
        var refused = NoteTextWriter.PrecheckText([entry]);
        if (refused.Count > 0)
        {
            bool shaConflict = entry.IsVerifiedNote && File.Exists(entry.Path) && !NoteTextWriter.InUse(entry.Path)
                               && !string.Equals(SafeFiles.Sha256Hex(entry.Path), entry.Sha256, StringComparison.OrdinalIgnoreCase);
            if (!shaConflict) return NoteTextWriter.Refuse(refused);
            try { return new NoteWriteResult(null, [ConflictCopy(entry, snapshot, edit)], []); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            {
                return new NoteWriteResult(null, [new NoteWriteItem(entry.Path, entry.Title, "FAILED", ex.GetType().Name + ": " + ex.Message)], []);
            }
        }

        var point = store.Create("ink: " + Path.GetFileName(entry.Path), [(entry.Path, entry.Sha256)]);
        var record = point.Manifest.Items[0];
        NoteWriteItem item;
        try
        {
            var outcome = WriteOne(entry, snapshot, edit, Path.Combine(point.Directory, record.Copy));
            record.Status = outcome.Status;
            record.NewSha256 = outcome.NewSha256;
            item = new NoteWriteItem(entry.Path, entry.Title, outcome.Status, null, outcome.ConflictCopyPath);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            string now = File.Exists(entry.Path) ? SafeFiles.Sha256Hex(entry.Path) : "";
            record.Status = "FAILED";
            record.Error = ex.GetType().Name + ": " + ex.Message;
            record.NewSha256 = string.Equals(now, record.OldSha256, StringComparison.OrdinalIgnoreCase) ? null : now;
            item = new NoteWriteItem(entry.Path, entry.Title, "FAILED", record.Error);
        }
        point.Save();
        return new NoteWriteResult(point, [item], []);
    }

    private sealed record Outcome(string Status, string? NewSha256, string? ConflictCopyPath = null);

    private sealed class ConflictBeforeCommit : Exception { }

    private static Outcome WriteOne(NoteIndexEntry entry, NoteTextSnapshot snapshot, NotePagesEdit edit, string copy)
    {
        var loaded = NoteArchive.Load(copy);   // the restore copy, whose hash was checked
        if (loaded.Document.Id != entry.DocumentId) throw new InvalidDataException("NOTE_CHANGED_SINCE_SCAN");
        var before = Clone(loaded.Document);
        var doc = loaded.Document;
        Apply(doc, edit);
        Check(before, doc, edit.RecordedAnchors);
        var assets = Kept(doc, loaded.Assets, edit.NewAssets);
        string intended = Text(doc);
        if (intended == Text(before)) return new Outcome("UNCHANGED", null);
        doc.ModifiedUtc = DateTimeOffset.UtcNow;
        var dropped = loaded.Assets.Keys.Where(k => !assets.ContainsKey(k)).Select(k => "assets/" + k).ToHashSet(StringComparer.Ordinal);
        var added = assets.Keys.Where(k => !loaded.Assets.ContainsKey(k)).Select(k => "assets/" + k);
        var entriesExpected = NoteTextWriter.ZipNames(entry.Path).Where(n => !dropped.Contains(n)).Concat(added).Order(StringComparer.Ordinal).ToList();

        string tempBackup = entry.Path + "." + Guid.NewGuid().ToString("N") + ".bak";
        try
        {
            NoteArchive.Save(doc, entry.Path, assets, stage =>
            {
                if (stage != NoteArchiveSaveStage.BeforeCommit) return;
                if (!string.Equals(SafeFiles.Sha256Hex(entry.Path), entry.Sha256, StringComparison.OrdinalIgnoreCase) || NoteTextWriter.InUse(entry.Path))
                    throw new ConflictBeforeCommit();
                BeforeReplace?.Invoke(entry.Path);
            }, backupPath: tempBackup);
        }
        catch (ConflictBeforeCommit)
        {
            return new Outcome("SAVED_AS_CONFLICT_COPY", null, ConflictCopy(entry, snapshot, edit).ConflictCopyPath);
        }

        var back = NoteArchive.Load(entry.Path);
        if (Text(back.Document) != intended) throw new InvalidDataException("VERIFY_DOCUMENT_DIFFERS");
        if (!NoteTextWriter.ZipNames(entry.Path).Order(StringComparer.Ordinal).SequenceEqual(entriesExpected)) throw new InvalidDataException("VERIFY_ZIP_ENTRIES_DIFFER");
        if (!back.Assets.Keys.Order(StringComparer.Ordinal).SequenceEqual(assets.Keys.Order(StringComparer.Ordinal)) ||
            back.Assets.Any(a => !a.Value.AsSpan().SequenceEqual(assets[a.Key])))
            throw new InvalidDataException("VERIFY_ASSETS_DIFFER");

        if (File.Exists(tempBackup))
        {
            if (string.Equals(SafeFiles.Sha256Hex(tempBackup), entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(tempBackup, entry.Path + ".bak", overwrite: true);
                return new Outcome("WRITTEN", SafeFiles.Sha256Hex(entry.Path));
            }
            // someone saved right after the final check and before File.Replace: keep their version as a copy
            try { return new Outcome("SAVED_OTHER_VERSION_AS_COPY", SafeFiles.Sha256Hex(entry.Path), NoteTextWriter.MoveToConflictCopy(tempBackup, entry.Path)); }
            catch (Exception moveEx) { throw new IOException("衝突副本改名失敗，備份檔保留在「" + Path.GetFileName(tempBackup) + "」: " + moveEx.Message, moveEx); }
        }
        return new Outcome("WRITTEN", SafeFiles.Sha256Hex(entry.Path));
    }

    /// <summary>The editor's snapshot with the edit, saved next to the note as a conflict copy (never overwrites).</summary>
    private static NoteWriteItem ConflictCopy(NoteIndexEntry entry, NoteTextSnapshot snapshot, NotePagesEdit edit)
    {
        var before = Clone(snapshot.Document);
        var doc = Clone(snapshot.Document);
        Apply(doc, edit);
        Check(before, doc, edit.RecordedAnchors);
        var assets = Kept(doc, snapshot.Assets.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.Ordinal), edit.NewAssets);
        string path = NoteTextWriter.SaveConflictCopyAtomic(doc, entry.Path, assets);
        return new NoteWriteItem(entry.Path, entry.Title, "SAVED_AS_CONFLICT_COPY", null, path);
    }

    /// <summary>Puts the edited page list and anchors in place (deep copies).</summary>
    internal static void Apply(NoteDocument doc, NotePagesEdit edit)
    {
        doc.Pages = edit.Pages.Select(ClonePage).ToList();
        doc.TextAudioAnchors = edit.Anchors is null ? null : JsonSerializer.Deserialize<List<TextAudioAnchor>>(JsonSerializer.SerializeToUtf8Bytes(edit.Anchors, Json), Json);
    }

    /// <summary>Refuses anything outside what the editor may change (see the class summary).</summary>
    internal static void Check(NoteDocument before, NoteDocument after, IReadOnlyList<TextAudioAnchor>? recorded = null)
    {
        if (Shell(before) != Shell(after)) throw new InvalidOperationException("EDIT_TOUCHED_STRUCTURE");
        if (after.Pages.Count == 0 || after.Pages.Select(p => p.Id).Distinct().Count() != after.Pages.Count) throw new InvalidOperationException("EDIT_TOUCHED_STRUCTURE");
        var old = before.Pages.ToDictionary(p => p.Id);
        foreach (var page in after.Pages)
            if (old.TryGetValue(page.Id, out var was) && PageShell(was) != PageShell(page)) throw new InvalidOperationException("EDIT_TOUCHED_STRUCTURE");
        if (Ink.InkEditSession.Unsupported(after) is not null) throw new InvalidOperationException("EDIT_TOUCHED_STRUCTURE");
        var ids = after.Pages.Select(p => p.Id).ToHashSet();
        var textPage = new Dictionary<Guid, Guid>();
        foreach (var p in after.Pages)
            foreach (var t in p.Layers.SelectMany(l => l.Elements).OfType<TextElement>()) textPage.TryAdd(t.Id, p.Id);
        // an old anchor stays while its page stays, unless its text box was deleted; a recorded one needs its text box on its page
        bool Stays(TextAudioAnchor a) => ids.Contains(a.PageId) && (textPage.ContainsKey(a.TextItemId) || !TextWasThere(before, a));
        var oldIds = before.TextAudioAnchors?.Select(a => a.AnchorId).ToHashSet() ?? [];
        var present = after.TextAudioAnchors?.Select(a => a.AnchorId).ToHashSet() ?? [];   // a recorded one undone is simply gone
        var anchors = (before.TextAudioAnchors ?? []).Where(Stays)
            .Concat((recorded ?? []).Where(a => !oldIds.Contains(a.AnchorId) && present.Contains(a.AnchorId) && a.DocumentId == after.Id
                                                && textPage.TryGetValue(a.TextItemId, out var on) && on == a.PageId))
            .ToList();
        if (anchors is { Count: 0 }) anchors = null;
        if (JsonSerializer.Serialize(anchors, Json) != JsonSerializer.Serialize(after.TextAudioAnchors, Json)) throw new InvalidOperationException("EDIT_ANCHORS");
    }

    /// <summary>The anchor's text box was in the note before the edit (so a missing one now was deleted).</summary>
    private static bool TextWasThere(NoteDocument before, TextAudioAnchor a) =>
        before.Pages.Any(p => p.Layers.Any(l => l.Elements.OfType<TextElement>().Any(t => t.Id == a.TextItemId)));

    /// <summary>The assets the edited document uses: those already in the note, and new pictures that pass
    /// <see cref="NewPicture"/> (only an ImageElement may use a new one). Anything else: EDIT_NEW_ASSET.</summary>
    internal static Dictionary<string, byte[]> Kept(NoteDocument doc, IReadOnlyDictionary<string, byte[]> assets,
        IReadOnlyDictionary<string, byte[]>? added = null)
    {
        var used = doc.Pages.Where(p => p.PdfBackground is not null).Select(p => p.PdfBackground!.AssetId)
            .Concat(doc.Pages.SelectMany(p => p.Layers).SelectMany(l => l.Elements).OfType<ImageElement>().Select(i => i.AssetId))
            .Concat(doc.Pages.SelectMany(p => p.Layers).SelectMany(l => l.Elements).OfType<PdfPageReferenceElement>().Select(i => i.AssetId))
            .Distinct(StringComparer.Ordinal);
        var kept = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var pictures = doc.Pages.SelectMany(p => p.Layers).SelectMany(l => l.Elements).OfType<ImageElement>().ToList();
        foreach (var id in used)
        {
            if (assets.TryGetValue(id, out var bytes)) { kept[id] = bytes; continue; }
            if (added is null || !added.TryGetValue(id, out var fresh) || NewPicture(id, fresh) is not null ||
                pictures.Any(i => i.AssetId == id && i.MediaType is not ("image/png" or "image/jpeg")) ||
                doc.Pages.Any(p => p.PdfBackground?.AssetId == id))
                throw new InvalidOperationException("EDIT_NEW_ASSET");
            kept[id] = fresh.ToArray();
        }
        return kept;
    }

    /// <summary>Most bytes a new picture may have (test_notes AddImage_Click: 16 MiB).</summary>
    public const int MaxPictureBytes = 16 * 1024 * 1024;

    /// <summary>Why <paramref name="bytes"/> cannot be a new picture named <paramref name="id"/>, or null when it can:
    /// at most 16 MiB, a PNG or JPEG signature, and the id is the lowercase SHA-256 of the bytes.</summary>
    public static string? NewPicture(string id, byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MaxPictureBytes) return "size";
        bool png = bytes.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        bool jpeg = bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xD8, 0xFF });
        if (!png && !jpeg) return "format";
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        return string.Equals(hash, id, StringComparison.Ordinal) ? null : "hash";
    }

    /// <summary>The document without its pages, anchors and ModifiedUtc (must not change).</summary>
    private static string Shell(NoteDocument doc)
    {
        var copy = Clone(doc);
        copy.ModifiedUtc = default;
        copy.Pages = [];
        copy.TextAudioAnchors = null;
        return JsonSerializer.Serialize(copy, Json);
    }

    /// <summary>A page without what may change: its elements, name, paper and flowing text.</summary>
    private static string PageShell(NotePage page)
    {
        var copy = ClonePage(page);
        copy.Name = "";
        copy.Template = null;
        copy.FlowText = null;
        foreach (var layer in copy.Layers) layer.Elements = [];
        return JsonSerializer.Serialize(copy, Json);
    }

    /// <summary>The whole document without ModifiedUtc (what is written and read back).</summary>
    internal static string Text(NoteDocument doc)
    {
        var stamp = doc.ModifiedUtc;
        doc.ModifiedUtc = default;
        try { return JsonSerializer.Serialize(doc, Json); }
        finally { doc.ModifiedUtc = stamp; }
    }

    private static NoteDocument Clone(NoteDocument doc) =>
        JsonSerializer.Deserialize<NoteDocument>(JsonSerializer.SerializeToUtf8Bytes(doc, Json), Json) ?? throw new InvalidDataException("NOTE_SNAPSHOT_INVALID");

    internal static NotePage ClonePage(NotePage page) =>
        JsonSerializer.Deserialize<NotePage>(JsonSerializer.SerializeToUtf8Bytes(page, Json), Json) ?? throw new InvalidDataException("PAGE_INVALID");

    internal static NoteElement CloneElement(NoteElement e) =>
        JsonSerializer.Deserialize<NoteElement>(JsonSerializer.SerializeToUtf8Bytes(e, Json), Json) ?? throw new InvalidDataException("ELEMENT_INVALID");

    /// <summary>Test hook: after the final check, just before File.Replace.</summary>
    internal static Action<string>? BeforeReplace;
}
