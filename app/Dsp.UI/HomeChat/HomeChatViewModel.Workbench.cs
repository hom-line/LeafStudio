extern alias leafcore;

using System.Globalization;
using Avalonia.Threading;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.LH5 (spec _handoff/S6_LH5_CHAT_TURN_CHANGES_SPEC_zh_TW.md, G1-G13 all A; from LeafHarness v3's snapshots.py and run_verify):
/// Leaf Chat reads the 工作台's folder and proposes changes of its files; the answer's turn card says what it proposed, and from it the
/// person agrees, refuses, undoes the turn and runs the tests.</summary>
public sealed partial class HomeChatViewModel
{
    /// <summary>The 工作台 (Leaf Studio's; a test's own); null: none.</summary>
    public IChatWorkbench? Workbench { get; internal set; }

    /// <summary>G11 A: the conversations whose files a cloud model may be given (asked once in each).</summary>
    private readonly HashSet<Guid> _cloudReads = [];

    /// <summary>The 工作台's folder for this question, when its tools are given (G2, G13 A).</summary>
    private string? WorkbenchFor(string question) =>
        Eval is { } e ? (e.Files ? Workbench?.Root : null)          // S6.LH6: a case's own folder, whatever the words
        : Prefs.WorkbenchFiles && Workbench?.Root is { } root && ChatWorkbenchTools.Asked(question) ? root : null;

    private AiFileProposalStore? _watched;

    /// <summary>The proposals' list, watched so that a card follows what was decided in the 工作台 (G12 A).</summary>
    private AiFileProposalStore? Proposals()
    {
        var store = Workbench?.Store;
        if (!ReferenceEquals(store, _watched))
        {
            if (_watched is not null) _watched.Changed -= OnProposals;
            _watched = store;
            if (store is not null) store.Changed += OnProposals;
        }
        return store;
    }

    private void StopWatchingProposals()
    {
        if (_watched is not null) _watched.Changed -= OnProposals;
        _watched = null;
    }

    private int _proposalsPosted;

    private void OnProposals()
    {
        if (Interlocked.Exchange(ref _proposalsPosted, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _proposalsPosted, 0);
            if (!_disposed) Raise(false);
        });
    }

    /// <summary>What became of each change (null: gone from the list, or there is no list).</summary>
    public IReadOnlyDictionary<Guid, AiFileProposal> ChangeStates(ChatLine line)
    {
        if (line.Changes is not { Count: > 0 } changes || Proposals() is not { } store) return new Dictionary<Guid, AiFileProposal>();
        var ids = changes.Select(c => c.Id).ToHashSet();
        return store.All().Where(p => ids.Contains(p.Id)).ToDictionary(p => p.Id);
    }

    /// <summary>workbench_file_read: a cloud model first asks (G11 A, once in a conversation).</summary>
    private async Task<(string Result, bool Wrong)> ReadWorkbench(ChatCall call, ChatLine answer, string root, CloudModel? cloud, CancellationToken stop)
    {
        var bench = Workbench;
        if (bench is null) return (ChatWorkbenchTools.Data("工作台不能用。"), false);
        if (cloud is not null)
        {
            Guid conversation = await Dispatcher.UIThread.InvokeAsync(() => Id);
            if (!_cloudReads.Contains(conversation))
            {
                string host = Uri.TryCreate(cloud.Url, UriKind.Absolute, out var u) ? u.Host : cloud.Name;
                var line = new ChatLine("tool", "")
                {
                    Tool = ChatWorkbenchTools.ReadAction, Risk = "R1", ToolState = "asking",
                    ToolInput = string.Format(CultureInfo.CurrentCulture, Words("chat.wb.cloud.ask"), host),
                    Decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously),
                };
                if (!await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    int at = Lines.IndexOf(answer);
                    if (_disposed || at < 0) return false;
                    Lines.Insert(at, line);
                    Raise(false);
                    return true;
                })) return (ChatWorkbenchTools.Data("使用者按了停止"), false);
                using var late = CancellationTokenSource.CreateLinkedTokenSource(stop);
                var waited = await Task.WhenAny(line.Decision!.Task, Task.Delay(ToolConfirmTime, late.Token)).ConfigureAwait(false);
                await late.CancelAsync().ConfigureAwait(false);
                bool yes = waited == line.Decision.Task && line.Decision.Task.Result;
                line.Decision.TrySetResult(false);
                Dispatcher.UIThread.Post(() =>
                {
                    line.ToolState = stop.IsCancellationRequested ? "stopped" : yes ? "done" : "denied";
                    if (!_disposed) Raise(false);
                });
                if (stop.IsCancellationRequested) return (ChatWorkbenchTools.Data("使用者按了停止"), false);
                if (!yes) return (ChatWorkbenchTools.Data("使用者不讓工作台的檔案送到外部服務，什麼都沒讀。請不用檔案內容回答，或請使用者改用本機模型。"), false);
                await Dispatcher.UIThread.InvokeAsync(() => _cloudReads.Add(conversation));
            }
        }
        var forbidden = bench.Forbidden;
        return await Task.Run(() => OperatingSystem.IsWindows() ? ChatWorkbenchTools.Read(root, forbidden, call.Arguments) : (ChatWorkbenchTools.Data("工作台不能用。"), false), stop).ConfigureAwait(false);
    }

    /// <summary>workbench_file_propose: it waits in the 工作台's list; the answer's card has it (G1, G3, G5, G10 A).</summary>
    private async Task<(string Result, bool Wrong)> ProposeWorkbench(ChatCall call, ChatLine answer, string root, CancellationToken stop)
    {
        var bench = Workbench;
        var store = await Dispatcher.UIThread.InvokeAsync(Proposals);
        if (bench is null || store is null) return (ChatWorkbenchTools.Data("工作台的提議清單現在不能用，什麼都沒送出。"), false);
        int proposed = await Dispatcher.UIThread.InvokeAsync(() => answer.Changes?.Count(c => !c.Command) ?? 0);          // S6.LH7: a command's files are not proposals
        var forbidden = bench.Forbidden;
        var (result, wrong, made) = await Task.Run(() => OperatingSystem.IsWindows() ? ChatWorkbenchTools.Propose(root, forbidden, store, call.Arguments, proposed, DateTimeOffset.UtcNow)
            : (ChatWorkbenchTools.Data("工作台不能用。"), false, null), stop).ConfigureAwait(false);
        if (made is not null)
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                answer.Changes = [.. answer.Changes ?? [], made.Change];
                if (!_disposed) Raise(false);
            });
        return (result, wrong);
    }

    // ------------------------------------------------------------------ the turn card (G5-G9 A)

    private static bool Waits(IReadOnlyDictionary<Guid, AiFileProposal> states, ChatChange c) => states.TryGetValue(c.Id, out var p) && p.State == AiProposalState.Waiting;

    private static bool Written(IReadOnlyDictionary<Guid, AiFileProposal> states, ChatChange c) =>
        !c.Undone && states.TryGetValue(c.Id, out var p) && p.State == AiProposalState.Accepted && p.Written is not null;

    /// <summary>S6.LH7 (X11 A): a file a command changed that 還原這一回合 can put back.</summary>
    private static bool CommandUndoable(ChatChange c) => c is { Command: true, Undone: false, Undoable: true };

    /// <summary>What the card can do now.</summary>
    public (bool Accept, bool Undo, bool Tests) TurnCan(ChatLine line)
    {
        var states = ChangeStates(line);
        var changes = line.Changes ?? [];
        return (changes.Any(c => Waits(states, c)), changes.Any(c => Written(states, c) || CommandUndoable(c)), changes.Any(c => Written(states, c)));
    }

    /// <summary>The turn card's work: one at a time, and said when it ends.</summary>
    private async Task<string> TurnWork(ChatLine line, Func<Task<string>> work)
    {
        if (line.TurnBusy) return "";
        line.TurnBusy = true;
        Raise(false);
        try { return await work(); }
        finally
        {
            line.TurnBusy = false;
            if (!_disposed) Raise(false);
        }
    }

    private string Said(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, Words(key), args);

    /// <summary>全部同意: each waiting change, written as the 工作台 writes it.</summary>
    public Task<string> AcceptAll(ChatLine line) => TurnWork(line, async () =>
    {
        if (Workbench is not { } bench) return Words("chat.turn.nowb");
        var states = ChangeStates(line);
        int done = 0;
        var kept = new List<string>();
        foreach (var c in (line.Changes ?? []).Where(c => Waits(states, c)))
        {
            if (await bench.Accept(c.Id) is { } problem) kept.Add(Path.GetFileName(c.Path) + "（" + Words(problem) + "）");
            else done++;
        }
        return kept.Count == 0 ? Said("chat.turn.accept.done", done) : Said("chat.turn.accept.some", done, kept.Count, string.Join("、", kept));
    });

    /// <summary>全部不同意: nothing is written.</summary>
    public string RefuseAll(ChatLine line)
    {
        if (Workbench is not { } bench) return Words("chat.turn.nowb");
        var states = ChangeStates(line);
        int n = 0;
        foreach (var c in (line.Changes ?? []).Where(c => Waits(states, c)))
        {
            bench.Refuse(c.Id);
            n++;
        }
        Raise(false);
        return Said("chat.turn.refuse.done", n);
    }

    /// <summary>The 工作台 with one change's differences (a waiting one).</summary>
    public string? ShowChange(ChatChange c) => Workbench is { } bench && bench.Show(c.Id) ? null : Words(Workbench is null ? "chat.turn.nowb" : "chat.turn.notwaiting");

    /// <summary>還原這一回合 (G6, G7 A; asked first on the card): each written file back as it was; one changed since is left, and said.</summary>
    public Task<string> UndoTurn(ChatLine line) => TurnWork(line, async () =>
    {
        line.UndoAsking = false;
        if (Workbench is not { } bench) return Words("chat.turn.nowb");
        var states = ChangeStates(line);
        var changes = (line.Changes ?? []).ToList();
        int done = 0;
        var kept = new List<string>();
        // S6.LH7: the last change first (a file a proposal wrote and a command changed after comes back step by step)
        for (int i = changes.Count - 1; i >= 0; i--)
        {
            var c = changes[i];
            string? problem;
            if (CommandUndoable(c)) problem = await bench.UndoCommand(c.Path, c.Before, c.After);
            else if (Written(states, c)) problem = await bench.Undo(c.Path, states[c.Id].BaseStamp, states[c.Id].Written!);
            else continue;
            if (problem is not null) kept.Add(Said(problem, Path.GetFileName(c.Path)));
            else
            {
                changes[i] = c with { Undone = true };
                done++;
            }
        }
        kept.Reverse();
        line.Changes = changes;
        Save();
        return kept.Count == 0 ? Said("chat.turn.undo.done", done) : Said("chat.turn.undo.some", done, kept.Count, string.Join("；", kept));
    });

    /// <summary>跑測試 (G8 A): the tests of the files written; the result on the card.</summary>
    public Task<string> RunTurnTests(ChatLine line) => TurnWork(line, async () =>
    {
        if (Workbench is not { } bench) return Words("chat.turn.nowb");
        var states = ChangeStates(line);
        var paths = (line.Changes ?? []).Where(c => Written(states, c)).Select(c => c.Path).ToList();
        var run = await bench.RunTests(paths);
        line.TurnTests = run;
        return TestsSaid(run);
    });

    /// <summary>What the card says of a run of the tests.</summary>
    public string TestsSaid(ChatTestRun run) =>
        run.Problem is { } p ? Said("chat.turn.tests.problem", Words(p)) : run.Found == 0 ? Words("chat.turn.tests.none") : Said("chat.turn.tests.result", run.Passed, run.Failed);

    /// <summary>把失敗告訴 Leaf Chat (G9 A): the failures in the input box, not sent.</summary>
    public bool TellFailures(ChatLine line)
    {
        if (line.TurnTests is not { Failed: > 0 } run) return false;
        Offer(Said("chat.turn.tell.text", run.Failures), readOnly: false);
        return true;
    }
}

/// <summary>S6.LH5 (G9 A): the failed tests as they go into the input box: each one's name and message, at most <see cref="Most"/>.</summary>
public static class ChatTurnTests
{
    public const int Most = 4000;

    public static string Failures(IEnumerable<(string Name, string Message)> failed)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var (name, message) in failed)
        {
            string one = "- " + name + (message.Trim().Length > 0 ? "：" + message.Trim().Replace("\r\n", "\n", StringComparison.Ordinal) : "") + "\n";
            if (sb.Length + one.Length > Most)
            {
                sb.Append(one.AsSpan(0, Math.Max(0, Most - sb.Length))).Append('…');
                break;
            }
            sb.Append(one);
        }
        return sb.ToString().TrimEnd();
    }
}
