using System.Globalization;
using Avalonia.Threading;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.LH2 (C1 A): what 壓縮 is asked to write short (the model's question) and how many turns the summary stands for.</summary>
internal sealed record CompactAsk(ChatAsk Ask, int Keep)
{
    /// <summary>The characters of the turns it writes short.</summary>
    public int Chars { get; init; }
}

/// <summary>S6.LH2: how long a question is before it is sent. <see cref="Full"/>: more than <see cref="ChatContext.Full"/> of the context;
/// <see cref="Compact"/>: what 壓縮 would write short now (null: nothing can be); <see cref="Dropped"/>: questions left out;
/// <see cref="Budget"/>: the characters the tools of this answer may take (C7 A).</summary>
internal sealed record ContextPlan(bool Full, CompactAsk? Compact, int Dropped, int Budget);

public sealed partial class HomeChatViewModel
{
    /// <summary>S6.LH2 (C3 A): whose characters per token: a cloud model by its id, a local one by its file.</summary>
    private string ContextKey(CloudModel? cloud, string? model = null) => cloud is { } c ? "cloud:" + c.Id : "local:" + (model ?? Prefs.Model);

    /// <summary>S6.LH2 (C4 A): the tokens the model reads: a cloud one as set for it, a local one as the settings start it.</summary>
    private int ContextOf(CloudModel? cloud) => cloud?.Context ?? Prefs.Context;

    /// <summary>S6.LH2: read on the window's thread before a question is sent.</summary>
    private ContextPlan PlanContext(ChatAsk ask, CloudModel? cloud)
    {
        int context = ContextOf(cloud);
        string key = ContextKey(cloud);
        int chars = ChatContext.Chars(ChatModelClient.Request(ask, cloud?.Model));
        ChatModelClient.KeptTurns(ask, out int dropped);
        bool full = ChatContext.Tokens(chars, key) > ChatContext.Full * context;
        int budget = (int)Math.Clamp(ChatContext.ExchangeShare * context * ChatContext.Ratio(key), 2000, ChatModelClient.MaxExchangeChars);
        var compact = full || dropped > 0 ? CompactPlan() : null;
        // full only when the turns that can be written short are a good part of it (a long question or many tools: writing short does not help)
        full &= compact is { } c && ChatContext.Tokens(c.Chars, key) >= ChatContext.WorthIt * context;
        return new ContextPlan(full, compact, Math.Max(0, dropped), budget);
    }

    /// <summary>S6.LH2 (C2, C8 A): under the answer: a cloud model's conversation is long (壓縮 only when asked); questions not sent.</summary>
    private void Note(ChatLine answer, ContextPlan plan, CloudModel? cloud)
    {
        var said = new List<string>();
        if (plan.Full && cloud is not null && plan.Compact is not null) said.Add(Words("chat.context.full.cloud"));
        if (plan.Dropped > 0) said.Add(string.Format(CultureInfo.CurrentCulture, Words("chat.context.dropped"), plan.Dropped));
        answer.ContextNote = string.Join("\n", said);
        answer.ContextCompact = said.Count > 0 && plan.Compact is not null;
    }

    /// <summary>S6.LH2 (C1, C5 A): the earlier turns written short (as 壓縮 does, marked as Leaf Chat's own) before the question is asked:
    /// the question as it is asked then. Not written: as it was, and the answer says so. 停止 stops it.</summary>
    private async Task<ChatAsk> CompactFirst(ChatLine answer, ChatAsk ask, CompactAsk? compact, CancellationToken stop)
    {
        if (compact is null) return ask;
        Dispatcher.UIThread.Post(() => ShowNote(answer, Words("chat.context.compacting")));
        var (text, problem) = await Summarize(compact.Ask, stop, null).ConfigureAwait(false);
        stop.ThrowIfCancellationRequested();
        text = text.Trim();
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ShowNote(answer, "");
            if (_disposed || !Lines.Contains(answer)) return ask;
            if (problem.Length > 0 || text.Length == 0 || compact.Keep <= (Summary?.Turns ?? 0))
            {
                answer.ContextNote = Words("chat.context.compactfailed");
                Raise(false);
                return ask;
            }
            Summary = new ChatSummary(text.Length > ChatSummary.MaxText ? text[..ChatSummary.MaxText] : text, compact.Keep) { Auto = true };
            Eval?.Sink(new ChatEvalEvent.Compacted());          // S6.LH6
            Save();
            var before = Lines.TakeWhile(l => !ReferenceEquals(l, answer)).ToList();
            Raise(false);
            return ask with { Turns = AskTurns(before) };
        });
    }

    /// <summary>S6.LH2: what the answer says while it is not begun (as the wait of S6.LH1); "": nothing.</summary>
    private void ShowNote(ChatLine answer, string now)
    {
        if (_disposed || !answer.Streaming || !Lines.Contains(answer) || answer.Waiting == now) return;
        answer.Waiting = now;
        Raise(ReferenceEquals(answer, Lines[^1]));
    }
}
