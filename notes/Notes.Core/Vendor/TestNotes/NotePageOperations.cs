using System.Text.Json;

namespace TestNotes.DocumentCore;

/// <summary>
/// Page-level changes for the original test_notes document model.
/// Operations do not write files; the caller must capture any live editor page first.
/// </summary>
public static class NotePageOperations
{
    public static bool MoveBefore(NoteDocument document, Guid pageId, Guid beforeId)
    {
        ArgumentNullException.ThrowIfNull(document);
        int from = document.Pages.FindIndex(p => p.Id == pageId);
        int target = document.Pages.FindIndex(p => p.Id == beforeId);
        if (from < 0 || target < 0) throw new ArgumentException("Unknown page ID.");
        if (from == target || from + 1 == target) return false;
        var page = document.Pages[from];
        document.Pages.RemoveAt(from);
        if (from < target) target--;
        document.Pages.Insert(target, page);
        return true;
    }

    public static bool MoveToIndex(NoteDocument document, Guid pageId, int destinationIndex)
    {
        ArgumentNullException.ThrowIfNull(document);
        int source = document.Pages.FindIndex(p => p.Id == pageId);
        if (source < 0 || destinationIndex < 0 || destinationIndex >= document.Pages.Count)
            throw new ArgumentOutOfRangeException(nameof(destinationIndex));
        if (source == destinationIndex) return false;
        var page = document.Pages[source];
        document.Pages.RemoveAt(source);
        document.Pages.Insert(destinationIndex, page);
        return true;
    }

    public static NotePage DuplicateAfter(NoteDocument document, Guid pageId)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Pages.Count >= DocumentValidator.MaxPages)
            throw new InvalidDataException("Page count limit reached.");
        int pos = document.Pages.FindIndex(p => p.Id == pageId);
        if (pos < 0) throw new ArgumentException("Unknown page ID.");
        var source = document.Pages[pos];
        // Polymorphic NoteElement kind discriminators are preserved by System.Text.Json.
        var copy = JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(source))
            ?? throw new InvalidDataException("Cannot duplicate page.");
        copy.Id = Guid.NewGuid();
        copy.Name = string.IsNullOrWhiteSpace(source.Name) ? "副本" : source.Name + "（副本）";
        if (copy.Name.Length > 80) copy.Name = copy.Name[..80];
        // Independent copies must never share group identity with source pages.
        var remapGroups = new Dictionary<Guid, Guid>();
        foreach (var layer in copy.Layers)
        {
            layer.Id = Guid.NewGuid();
            foreach (var element in layer.Elements)
            {
                element.Id = Guid.NewGuid();
                if (element is InkElement inkElement && inkElement.GroupId is Guid sourceGroup)
                {
                    if (!remapGroups.TryGetValue(sourceGroup, out Guid freshGroup))
                        remapGroups[sourceGroup] = freshGroup = Guid.NewGuid();
                    inkElement.GroupId = freshGroup;
                }
            }
        }
        document.Pages.Insert(pos+1, copy);
        return copy;
    }

    public static NotePage AddAfter(NoteDocument document, Guid pageId)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Pages.Count >= DocumentValidator.MaxPages)
            throw new InvalidDataException("Page count limit reached.");
        int pos = document.Pages.FindIndex(p => p.Id == pageId);
        if (pos < 0) throw new ArgumentException("Unknown page ID.");
        var page = new NotePage { Layers = new List<NoteLayer> { new() } };
        document.Pages.Insert(pos + 1, page);
        return page;
    }

    public static bool Delete(NoteDocument document, Guid pageId)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Pages.Count < 2) return false;
        int pos = document.Pages.FindIndex(p => p.Id == pageId);
        if (pos < 0) throw new ArgumentException("Unknown page ID.");
        document.Pages.RemoveAt(pos);
        TextAudioAnchorService.RemoveForDeletedPage(document, pageId);
        return true;
    }

    public static void Rename(NoteDocument document, Guid pageId, string name)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(name);
        name = name.Trim();
        if (name.Length > 80) throw new ArgumentException("Page title exceeds 80 characters.",nameof(name));
        var page = document.Pages.FirstOrDefault(p => p.Id == pageId)
            ?? throw new ArgumentException("Unknown page ID.");
        page.Name = name;
    }
}
