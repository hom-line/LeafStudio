using Avalonia.Controls;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>S6.83h (H11 A): 加到筆記 ▸ the project's 文件筆記; the files become a link at the end of the one chosen.</summary>
public sealed partial class ExplorerPage
{
    private List<Control> NoteItems(MakeItem make)
    {
        if (_vm.NoteTargets() is not { } target) return [];
        if (target.Notes.Count == 0)
        {
            var none = make("note_none", "explorer.note.none", () => Task.CompletedTask);
            none.IsEnabled = false;
            return [none];
        }
        return target.Notes.Select((n, i) => (Control)make("note_" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), "=" + n.Title,
            () => _vm.AddToNote(target.Project.Id, n.Id, n.Title))).ToList();
    }
}
