using Avalonia.Threading;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.49 (spec 3.2, W4-W6 A): two models side by side (A, then B: one model in memory at a time) and Beam (A fuses both answers).</summary>
public sealed partial class HomeChatViewModel
{
    internal static readonly string[] SideOrder = ["A", "B", "beam"];
    private int _group;

    /// <summary>Model B (a local model's id or a cloud model's); null: not side by side.</summary>
    public string? CompareWith { get; private set; }

    public bool Comparing => CompareWith is not null;

    /// <summary>Side by side on with model B, or off (null). Not while answering; B never the same as A.</summary>
    public bool SetCompare(string? model)
    {
        if (Answering || _disposed) return false;
        CompareWith = model is { Length: > 0 } && model != Prefs.Model ? model : null;
        // S6.66: no voice conversation side by side
        if (Comparing) StopTalk("chat.talk.compare");
        Raise(false);
        return model is null || CompareWith is not null;
    }

    /// <summary>⇄: A becomes B and B becomes A (A is the model chosen for the conversation).</summary>
    public Task<bool> SwapCompare()
    {
        if (CompareWith is not { } b || Answering || _disposed) return Task.FromResult(false);
        CompareWith = Prefs.Model;
        Prefs.Model = b;
        Raise(false);
        return SavePrefs();
    }

    /// <summary>agy649 #10: model A changed (or a cloud model removed): side by side ends when B is now A or both are cloud models.</summary>
    private void KeepCompare()
    {
        if (CompareWith is not { } b) return;
        bool both = b.StartsWith(ChatNetwork.CloudPrefix, StringComparison.Ordinal) && Prefs.Model.StartsWith(ChatNetwork.CloudPrefix, StringComparison.Ordinal);
        if (b == Prefs.Model || both) CompareWith = null;
    }

    public CloudModel? CompareCloud => CompareWith is { } b ? Network.Cloud(b) : null;

    /// <summary>A model's name as shown: ☁ and the cloud's name, or the file's name without .gguf.</summary>
    public string ModelLabel(string id) =>
        Network.Cloud(id) is { } c ? "☁ " + c.Name : id.Length == 0 ? "leaf" : Path.GetFileNameWithoutExtension(id);

    /// <summary>Why side by side cannot answer now (a text key); null: it can. The cloud's agreement is asked by the window first.</summary>
    public string? CompareBlocked
    {
        get
        {
            if (CompareWith is not { } b) return "chat.compare.off";
            if (b == Prefs.Model) return "chat.compare.same";
            bool aCloud = Prefs.Model.StartsWith(ChatNetwork.CloudPrefix, StringComparison.Ordinal), bCloud = b.StartsWith(ChatNetwork.CloudPrefix, StringComparison.Ordinal);
            if (aCloud && bCloud) return "chat.compare.twocloud";
            if (aCloud && CloudNow is null || bCloud && CompareCloud is null) return "chat.cloud.gone";
            if ((aCloud || bCloud) && !Network.Allowed) return "chat.web.off";
            return null;
        }
    }

    /// <summary>The cloud side (A or B) of this conversation was not agreed to yet.</summary>
    public CloudModel? CompareConsent => (CloudNow ?? CompareCloud) is { } c && CloudUsed?.Host != c.Host ? c : null;

    /// <summary>The person agreed for the cloud side of the side-by-side turn.</summary>
    public void AgreeCompareCloud()
    {
        if ((CloudNow ?? CompareCloud) is not { } c) return;
        CloudUsed = new ChatCloud(c.Name, c.Host);
        if (Lines.Count > 0 && !Answering) Save();
        Raise(false);
    }

    /// <summary>A question to both: A answers, then B (with the same 停止). No tools (W6 A); 📖 only for a local side.</summary>
    public bool SendCompare(string text)
    {
        text = text.Trim();
        if (_disposed || Answering || text.Length == 0 || CompareBlocked is not null || CompareConsent is not null || CompareWith is not { } b) return false;
        if (text.Length > MaxInput) text = text[..MaxInput];
        bool readOnly = ReadOnlyNext;
        ReadOnlyNext = false;          // copilot674b #8: this question was sent (with no tools: W6 A)
        var cloudA = CloudNow;
        var cloudB = CompareCloud;
        Lines.Add(new ChatLine("user", text) { Attachments = readOnly ? [] : [.. Pending], NoTools = readOnly });          // codex674c #3: alone
        if (!readOnly) Pending.Clear();
        int group = ++_group;
        var a = new ChatLine("assistant", "") { Streaming = true, Side = "A", SideModel = ModelLabel(Prefs.Model), Chosen = true, Group = group };
        var bLine = new ChatLine("assistant", "") { Streaming = true, Side = "B", SideModel = ModelLabel(b), Group = group, SideState = "waiting" };
        Lines.Add(a);
        Lines.Add(bLine);
        OldBack = false;
        var ask = new ChatAsk(AskTurns(), Prefs.Extra(), Prefs.TemperatureNow, Thinking, Prefs.MaxTokens, Prefs.RepeatPenalty, Prefs.HistoryTurns);
        var memory = TakeMemory();          // S6.LH4 (M11 A): both sides the same memory (a cloud side 「關於我」 only)
        Usage = null;
        var stop = _answering = new CancellationTokenSource();
        var kA = Prefs.Knowledge && cloudA is null ? KnowledgeNow(text) : null;
        var kB = Prefs.Knowledge && cloudB is null ? KnowledgeNow(text) : null;
        string? localB = cloudB is null ? b : null;
        Save();          // CHAT_RISKS R4a A: the question is on the disk at once
        Raise(false);
        _ = Both();
        return true;

        async Task Both()
        {
            await Run(a, ask with { Memory = ChatMemory.Prompt(memory, cloudA is not null) }, stop, kA, cloudA, null, last: false).ConfigureAwait(false);
            bool going = !stop.IsCancellationRequested;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_disposed || !Lines.Contains(bLine)) return;
                // two local models: the runtime starts again with B (換成 B…)
                bLine.SideState = going && localB is not null ? "loading" : "";
                Raise(false);
            });
            await Run(bLine, ask with { Memory = ChatMemory.Prompt(memory, cloudB is not null) }, stop, kB, cloudB, localB).ConfigureAwait(false);
        }
    }

    /// <summary>用這個繼續: only this answer of its turn goes on to the next questions (and 匯出).</summary>
    public bool Choose(ChatLine line)
    {
        if (line.Side.Length == 0 || Answering || _disposed || line.Text.Length == 0 || line.Problem is not null || !Lines.Contains(line)) return false;
        foreach (var other in Lines.Where(l => l.Group == line.Group && l.Side.Length > 0)) other.Chosen = ReferenceEquals(other, line);
        Save();
        Raise(false);
        return true;
    }

    /// <summary>The words that ask model A to fuse two answers (W5 A).</summary>
    public static string BeamAsk(string question, string first, string second) =>
        "下面是兩個模型對同一個問題的回答。請比較它們，取各自正確、有用的部分，寫成一個更好的完整回答。不要提到「回答一」「回答二」，直接回答問題。\n\n"
        + "問題：\n" + question + "\n\n回答一：\n" + first + "\n\n回答二：\n" + second;

    /// <summary>✦ 融合: model A writes one answer from both (a third column, chosen only when the person picks it). False when it cannot now.</summary>
    public bool Beam(int group)
    {
        if (_disposed || Answering) return false;
        var sides = Lines.Where(l => l.Group == group && l.Side.Length > 0).ToList();
        if (sides.FirstOrDefault(l => l.Side == "A") is not { Text.Length: > 0, Problem: null } a || sides.FirstOrDefault(l => l.Side == "B") is not { Text.Length: > 0, Problem: null } b
            || sides.Any(l => l.Side == "beam")) return false;
        bool aCloud = Prefs.Model.StartsWith(ChatNetwork.CloudPrefix, StringComparison.Ordinal);
        var cloud = CloudNow;
        if (aCloud && (cloud is null || !Network.Allowed || CloudNeedsConsent)) return false;
        int user = Lines.IndexOf(a);
        while (user >= 0 && Lines[user].Role != "user") user--;
        if (user < 0) return false;
        var turns = AskTurns(Lines.Take(user + 1));
        if (turns.Count == 0 || turns[^1].Role != "user") return false;
        turns[^1] = turns[^1] with { Text = BeamAsk(turns[^1].Text, a.Text, b.Text), Attachments = null };
        var beam = new ChatLine("assistant", "") { Streaming = true, Side = "beam", SideModel = ModelLabel(Prefs.Model), Group = group };
        Lines.Insert(Lines.IndexOf(sides[^1]) + 1, beam);
        StopTalk();   // S6.66
        var ask = new ChatAsk(turns, Prefs.Extra(), Prefs.TemperatureNow, Thinking, Prefs.MaxTokens, Prefs.RepeatPenalty, -1)
            { Memory = ChatMemory.Prompt(TakeMemory(), cloud is not null) };          // S6.LH4 (M11 A)
        var stop = _answering = new CancellationTokenSource();
        Raise(false);
        _ = Run(beam, ask, stop, null, cloud);
        return true;
    }
}
