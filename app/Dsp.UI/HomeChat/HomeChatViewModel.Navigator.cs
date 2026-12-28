namespace DuplexScanPDF.Shell.UI.HomeChat;

// S6.67 (spec 3.1): the conversation shown is renamed from the title bar above it.
public sealed partial class HomeChatViewModel
{
    /// <summary>The title of the conversation shown; empty: the first question again. A saved one gets only its name changed in its file
    /// (codex667 #2, #3: as 改名 in the list, also while an answer comes); one not saved yet keeps it for its first save.</summary>
    public async Task RenameCurrent(string title)
    {
        if (_disposed) return;
        title = title.ReplaceLineEndings(" ").Trim();
        if (title.Length > 80) title = title[..80];
        bool named = title.Length > 0;
        Guid id = Id;
        (Title, Named) = (named ? title : ChatHistory.TitleOf(Turns()), named);
        Raise(false);
        if (await Write(id, d => d with { Title = named ? title : ChatHistory.TitleOf(d.Turns), Named = named }, trim: false)) return;
        // codex667 2nd #1: only one that is not on the disk yet is saved whole (not one that could not be written, nor another one shown meanwhile)
        if (_history is not { } history || _disposed || Id != id || Answering || Turns().Count == 0) return;
        if (await Task.Run(() => history.Load(id)) is null && Id == id && !Answering) Save();
        else
        {
            SaveFailed = true;
            Raise(false);
        }
    }
}
