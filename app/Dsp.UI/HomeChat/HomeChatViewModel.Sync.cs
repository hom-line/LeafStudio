using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>CHAT_RISKS part 2 (spec _handoff/CHAT_RISKS_R3_SPEC_zh_TW.md, R3 A, Q1-Q6 all A, the user 2026-12-27): the conversation shown is
/// brought up to date by a sync when nothing of it would be lost, instead of a copy 「（另一台電腦的版本 …）」 each time.</summary>
public sealed partial class HomeChatViewModel
{
    /// <summary>Q1 A: what a sync may do with the conversation shown. Answering, or not all written yet: the next sync
    /// (<see cref="NoteOpen.Unsaved"/>). A side-by-side turn last while 並排比較 is on (a side may still be picked): never written over
    /// (<see cref="NoteOpen.Open"/>). Otherwise written, then read again here (<see cref="NoteOpen.Shown"/>); the words being typed and
    /// the files put ready stay.</summary>
    internal NoteOpen SyncState()
    {
        if (Answering || !_saving.IsCompleted) return NoteOpen.Unsaved;
        if (Comparing && Lines.Count > 0 && Lines[^1].Side.Length > 0) return NoteOpen.Open;
        return NoteOpen.Shown;
    }

    /// <summary>Q2 A: the note says the conversation shown was brought up to date from another computer (until it changes).</summary>
    public bool Updated { get; private set; }

    /// <summary>Q2 A: a real conflict: the other computer's version is a new conversation in the list; this one stays as it is.</summary>
    public bool Copied { get; private set; }

    /// <summary>Q2 A: reads the conversation shown again after a sync; only when its file is not what is shown (the reading place stays:
    /// the same conversation is not scrolled). Not while answering, nor when another was opened meanwhile.</summary>
    internal async Task<bool> ReadShownAgain()
    {
        if (_history is not { } history || _disposed || Answering || Lines.Count == 0) return false;
        var id = Id;
        int mine = _opening;
        await _saving;
        var c = await Task.Run(() => history.Load(id));
        if (c is null || _disposed || Answering || id != Id || mine != _opening || !_saving.IsCompleted) return false;
        if (c.Title == Title && c.Folder == Folder && c.Named == Named
            && ChatHistory.ToJson(c, [.. TurnsOf(Lines)])["turns"]!.ToJsonString() == ChatHistory.ToJson(c)["turns"]!.ToJsonString()) return false;
        var pending = Pending.ToList();
        if (!OpenCore(c)) return false;
        foreach (var a in pending) Pending.Add(a);
        Updated = true;
        Raise(false);
        return true;
    }

}
