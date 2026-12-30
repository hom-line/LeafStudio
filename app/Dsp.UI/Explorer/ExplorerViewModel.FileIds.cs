extern alias leafcore;

using System.Globalization;
using Avalonia.Threading;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>VW0a (W1, W2 A): what the file IDs tell the 檔案總管 of a project. A file changed outside Leaf that was found again
/// is said in the line that fades away: 〈舊名〉被移動過，已更新位置，現在叫〈新名〉, with 不是這個. Several at once are said as a
/// count, without 不是這個 (which one would it be?).</summary>
public sealed partial class ExplorerViewModel
{
    /// <summary>The one file just found again that 不是這個 would undo (null: none).</summary>
    public AssetFound? Found { get; private set; }

    /// <summary>W2 A: the text to show and the button's (null: no button).</summary>
    public event Action<string, string?>? FoundToast;

    private void OnFound(Guid project, IReadOnlyList<AssetFound> found) => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed || _projectWatched?.Item1 != project || found.Count == 0) return;
        string text;
        if (found.Count == 1)
        {
            Found = found[0];
            text = string.Format(CultureInfo.CurrentCulture, T("explorer.found"), Path.GetFileName(found[0].OldPath), Path.GetFileName(found[0].NewPath));
        }
        else
        {
            Found = null;
            text = string.Format(CultureInfo.CurrentCulture, T("explorer.found.many"), found.Count);
        }
        Message = text;
        MessageIsError = false;
        Notify();
        FoundToast?.Invoke(text, Found is null ? null : T("explorer.found.not_this"));
    });

    /// <summary>不是這個 (W2 A): the file goes back to 找不到 where it was; what is at the new place is a file of its own.</summary>
    public async Task NotThis()
    {
        if (Found is not { } f || _s.FileIds is not { } ids) return;
        Found = null;
        var r = await ids.NotThis(f.Asset);
        Say(r is { Ok: true } ? string.Format(CultureInfo.CurrentCulture, T("explorer.found.undone"), Path.GetFileName(f.OldPath)) : T("explorer.found.cannot"),
            error: r is not { Ok: true });
    }

    /// <summary>W1 A until VW1: 建立檔案 ID for the project shown (a hidden command of test and acceptance kits).</summary>
    public async Task BuildFileIds()
    {
        if (_s.FileIds is not { } ids || Scope is not { } scope)
        {
            Say(T("explorer.ids.no_project"), error: true);
            return;
        }
        var r = await ids.Build(scope.Project);
        if (r is not { Ok: true } done)
        {
            Say(T("explorer.ids.cannot"), error: true);
            return;
        }
        Say(done.Value.Cut
            ? string.Format(CultureInfo.CurrentCulture, T("explorer.ids.cut"), done.Value.Added + done.Value.Known, done.Value.NotDone)
            : string.Format(CultureInfo.CurrentCulture, T("explorer.ids.done"), done.Value.Added + done.Value.Known));
    }
}
