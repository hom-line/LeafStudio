namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>CHAT_VERSIONS (spec _handoff/CHAT_VERSIONS_SPEC_zh_TW.md, V1-V14 A): 重新回答 keeps the answer it replaces as a version;
/// ‹ › shows another (the one shown is the turn's answer: saved, asked on, exported, branched).</summary>
public sealed partial class HomeChatViewModel
{
    /// <summary>A line as a version (the to-do list with it, V14 A).</summary>
    private static ChatVersion Version(ChatLine l) =>
        new(l.Text, l.Stopped, l.Broke, l.Done.Length > 0 ? l.Done : null, l.Citations.Count > 0 ? l.Citations : null, l.Model, l.At, l.Todos, l.Changes);

    /// <summary>The versions with the one shown as the line is now.</summary>
    private static List<ChatVersion> VersionsNow(ChatLine l)
    {
        var all = l.Versions.ToList();
        if (l.Shown >= 0 && l.Shown < all.Count) all[l.Shown] = Version(l);
        return all;
    }

    /// <summary>An answer worth keeping as a version: no problem, and words or what its tools did.</summary>
    private static bool Answered(ChatLine l) => l.Role == "assistant" && l.Problem is null && l.Side.Length == 0 && (l.Text.Length > 0 || l.Done.Length > 0 || l.Changes is { Count: > 0 });

    /// <summary>The new answer of 重新回答 stays: the versions before it, then it (shown); the oldest go past <see cref="ChatVersion.Max"/> (V2 A).</summary>
    private static void KeepVersions(ChatLine answer, IReadOnlyList<ChatVersion>? prior)
    {
        if (prior is not { Count: > 0 }) return;
        var all = prior.Append(Version(answer)).ToList();
        if (all.Count > ChatVersion.Max) all.RemoveRange(0, all.Count - ChatVersion.Max);
        (answer.Versions, answer.Shown) = (all, all.Count - 1);
    }

    /// <summary>‹ (−1) or › (+1): the answer shown is another of its versions, its to-do card with it (V6, V14 A); saved. False while an
    /// answer comes, or when there is none that way.</summary>
    public bool ShowVersion(ChatLine line, int step)
    {
        if (_disposed || Answering || line.Versions.Count < 2 || Lines.IndexOf(line) is not (>= 0 and var i)) return false;
        int to = line.Shown + step;
        if (to < 0 || to >= line.Versions.Count) return false;
        var all = VersionsNow(line);
        var v = all[to];
        (line.Versions, line.Shown) = (all, to);
        (line.Text, line.Stopped, line.Broke, line.Done, line.Citations, line.Model, line.At, line.Todos) = (v.Text, v.Stopped, v.Broke, v.Done ?? "", v.Citations ?? [], v.Model, v.At, v.Todos);
        (line.Changes, line.TurnTests, line.UndoAsking) = (v.Changes, null, false);          // S6.LH5 (G12 A): the turn card goes with its version
        (line.Problem, line.Detail, line.Thought, line.KnowledgeNote) = (null, "", "", "");
        bool card = i > 0 && Lines[i - 1].Role == ChatTodos.Role;
        if (v.Todos is { Count: > 0 } todos)
        {
            if (card) Lines[i - 1].Todos = todos;
            else Lines.Insert(i, new ChatLine(ChatTodos.Role, "") { Todos = todos });
        }
        else if (card) Lines.RemoveAt(i - 1);
        Save();
        Raise(false);
        return true;
    }
}
